import 'dart:async';
import 'dart:convert';

import 'package:drift/drift.dart' hide Column;

import '../../core/api/api_client.dart';
import '../../core/db/database.dart';
import '../../core/modules/func_modules.dart';
import '../../core/sync/outbox_meta.dart';
import '../../core/util/audit.dart';
import '../../core/util/ui.dart' show money, qtyText;
import 'min_order.dart' show orderNeed;

// 2026-12-19 (ТЗ «ИИ-закупщик», этап 1, исполнитель D): расчёт и хранение «ИИ-закупщика» на телефоне — без новых серверных адресов.
// Что заказать — готовая «Рекомендуемая закупка» сайта (GET suppliers/{id}/recommendations/, как у кассы) плюс «до минимума» из карточки товара
// (те же orderNeed / isBelowMin, что в «Заказе по минимуму»). Заказы — только на этом телефоне (таблица настроек, схема базы не меняется).
// Все числа берутся из данных; текста «почему столько» без данных не бывает. Ничего не отправляется само — только по нажатию владельца.

/// Короткая надпись на 5 языках (порядок как у `context.t5`: ru, ky, uz, en, tr).
typedef T5 = String Function(String ru, String ky, String uz, String en, String tr);

/// Код платного модуля Маркетплейса «ИИ-закупщик» (ТЗ 19.12: код предлагаемый, сервер его может ещё не присылать).
const aiProcurementModuleId = 'ai_procurement';

/// Состояние модуля: включён / предлагается, но не подключён / сервер такого модуля не присылает. Открыт только [on]:
/// новая платная функция без записи сервера считается «не подключена» (как закрытые модули, но без «открыто, если сервер молчит»).
enum AiProcurementAccess { on, off, notOffered }

AiProcurementAccess aiProcurementAccess([FuncModulesSnapshot? snap]) {
  final s = snap ?? FuncModules.snapshot;
  if (s?.item(aiProcurementModuleId) == null) return AiProcurementAccess.notOffered;
  return FuncModuleAccess.isOn(s, aiProcurementModuleId) ? AiProcurementAccess.on : AiProcurementAccess.off;
}

bool aiProcurementOn([FuncModulesSnapshot? snap]) => aiProcurementAccess(snap) == AiProcurementAccess.on;

// ------------------------------------------------------------------------------------------------ метка «подорожал»

/// Порог «подорожал»: 10 % к прошлой закупочной цене и не меньше 5 сом (ТЗ 3.3; кассе «Приёмка» — те же числа).
const priceRiseThresholdPercent = 10.0;
const priceRiseMinSom = 5.0;

/// Насколько новая закупочная цена выше прошлой, в процентах. null — не подорожал заметно или прошлая цена неизвестна (≤ 0).
double? priceRisePercent(double oldCost, double newCost, {double thresholdPercent = priceRiseThresholdPercent, double minSom = priceRiseMinSom}) {
  if (oldCost <= 0 || newCost <= oldCost) return null;
  final diff = newCost - oldCost;
  final pct = diff / oldCost * 100;
  if (pct + 1e-9 < thresholdPercent || diff + 1e-9 < minSom) return null;
  return pct;
}

/// Подпись метки: «Подорожал на 15 %» (процент округлён до целого).
String priceRiseLabel(T5 t, double pct) {
  final p = pct.round();
  return t('Подорожал на $p %', 'Баасы $p % өстү', '$p % qimmatlashdi', 'Up $p %', '%$p zamlandı');
}

// ------------------------------------------------------------------------------------------------ строки рекомендации

/// Строка серверной «Рекомендуемой закупки»: товар, остаток, скорость продаж, прогноз, сколько рекомендует сайт.
class ProcRow {
  final String id, name, unit;
  final bool weighted;
  final double stock, purchasePrice, perDay, sold7, sold30, serverQty, lastQty;
  final double? daysLeft;

  /// ok / low / ending / critical (как у сайта); пусто — сервер не прислал.
  final String status;
  final DateTime? lastAt;
  const ProcRow({
    required this.id,
    required this.name,
    this.unit = 'шт',
    this.weighted = false,
    this.stock = 0,
    this.purchasePrice = 0,
    this.perDay = 0,
    this.sold7 = 0,
    this.sold30 = 0,
    this.serverQty = 0,
    this.lastQty = 0,
    this.daysLeft,
    this.status = '',
    this.lastAt,
  });

  /// Разбор ответа `suppliers/{id}/recommendations/` (results[]: product_id, product_name, unit, is_weight, current_stock, purchase_price,
  /// sales{last_7_days, last_30_days, average_per_day}, stock_forecast{days_remaining, status}, last_purchase{date, quantity}, recommended_quantity).
  static List<ProcRow> parse(dynamic data) {
    final out = <ProcRow>[];
    for (final x in asList(data)) {
      final id = str(x, 'product_id');
      if (id == null || id.isEmpty) continue;
      final sales = x['sales'] is Map ? (x['sales'] as Map).cast<String, dynamic>() : null;
      final fc = x['stock_forecast'] is Map ? (x['stock_forecast'] as Map).cast<String, dynamic>() : null;
      final last = x['last_purchase'] is Map ? (x['last_purchase'] as Map).cast<String, dynamic>() : null;
      final w = x['is_weight'];
      out.add(
        ProcRow(
          id: id,
          name: str(x, 'product_name') ?? str(x, 'name') ?? '',
          unit: str(x, 'unit') ?? 'шт',
          weighted: w == true || w == 'true',
          stock: num0(x, 'current_stock'),
          purchasePrice: num0(x, 'purchase_price'),
          perDay: num0(sales, 'average_per_day'),
          sold7: num0(sales, 'last_7_days'),
          sold30: num0(sales, 'last_30_days'),
          serverQty: num0(x, 'recommended_quantity'),
          lastQty: num0(last, 'quantity'),
          daysLeft: fc != null && fc['days_remaining'] != null ? num0(fc, 'days_remaining') : null,
          status: (str(fc, 'status') ?? '').toLowerCase(),
          lastAt: DateTime.tryParse(str(last, 'date') ?? ''),
        ),
      );
    }
    return out;
  }

  Map<String, dynamic> toJson() => {
    'id': id,
    'n': name,
    'u': unit,
    if (weighted) 'w': true,
    's': stock,
    'p': purchasePrice,
    'd': perDay,
    's7': sold7,
    's30': sold30,
    'sq': serverQty,
    'lq': lastQty,
    if (daysLeft != null) 'dl': daysLeft,
    if (status.isNotEmpty) 'st': status,
    if (lastAt != null) 'la': lastAt!.toIso8601String(),
  };

  factory ProcRow.fromJson(Map<String, dynamic> j) => ProcRow(
    id: '${j['id'] ?? ''}',
    name: '${j['n'] ?? ''}',
    unit: '${j['u'] ?? 'шт'}',
    weighted: j['w'] == true,
    stock: num0(j, 's'),
    purchasePrice: num0(j, 'p'),
    perDay: num0(j, 'd'),
    sold7: num0(j, 's7'),
    sold30: num0(j, 's30'),
    serverQty: num0(j, 'sq'),
    lastQty: num0(j, 'lq'),
    daysLeft: j['dl'] == null ? null : num0(j, 'dl'),
    status: '${j['st'] ?? ''}',
    lastAt: DateTime.tryParse('${j['la'] ?? ''}'),
  );
}

double _up(double v, bool weighted) => weighted ? (v * 1000 - 1e-9).ceil() / 1000 : (v - 1e-9).ceilToDouble();

/// Строка заказа: товар сервера + минимальный остаток из карточки на телефоне + количество (его правит владелец).
class ProcLine {
  final ProcRow row;

  /// «Минимальный остаток» карточки (0 — не задан).
  final double minQuantity;

  /// Что предложил расчёт: большее из «рекомендует сайт» и «до минимума», округлено вверх (весовые — до 0,001).
  final double baseQty;
  double qty;
  ProcLine(this.row, {this.minQuantity = 0, double? baseQty, double? qty})
    : baseQty = baseQty ?? _up(_max(row.serverQty, orderNeed(row.stock, minQuantity, weighted: row.weighted)), row.weighted),
      qty = qty ?? baseQty ?? _up(_max(row.serverQty, orderNeed(row.stock, minQuantity, weighted: row.weighted)), row.weighted);

  static double _max(double a, double b) => a > b ? a : b;

  String get id => row.id;

  /// Сколько не хватает до минимума (то же число, что на экране «Заказ по минимуму»).
  double get minNeed => orderNeed(row.stock, minQuantity, weighted: row.weighted);

  /// Кончится сегодня-завтра или уже нет в наличии.
  bool get critical => row.status == 'critical' || row.stock <= 0 || (row.daysLeft != null && row.daysLeft! <= 1);

  /// Закупочная цена известна.
  double? get price => row.purchasePrice > 0 ? row.purchasePrice : null;

  /// Сумма по закупочной цене; null — цены нет.
  double? get sum => price == null ? null : double.parse((qty * price!).toStringAsFixed(2));

  /// Количество поправлено вручную.
  bool get edited => (qty - baseQty).abs() > 0.0005;

  Map<String, dynamic> toJson() => {'r': row.toJson(), 'm': minQuantity, 'b': baseQty, 'q': qty};

  factory ProcLine.fromJson(Map<String, dynamic> j) {
    final r = ProcRow.fromJson(((j['r'] as Map?) ?? const {}).cast<String, dynamic>());
    return ProcLine(r, minQuantity: num0(j, 'm'), baseQty: num0(j, 'b'), qty: num0(j, 'q'));
  }
}

/// Итог по строкам с известной закупочной ценой; null — цен нет ни у одной.
double? procTotal(Iterable<ProcLine> lines) {
  double? total;
  for (final l in lines) {
    final s = l.sum;
    if (s != null) total = (total ?? 0) + s;
  }
  return total == null ? null : double.parse(total.toStringAsFixed(2));
}

/// Строки заказа у поставщика: только где заказывать больше нуля; сначала кончающиеся (по дням запаса), затем по названию.
/// [minById] — «минимальный остаток» из карточек телефона (id товара → минимум).
List<ProcLine> buildProcLines(Iterable<ProcRow> rows, Map<String, double> minById) {
  final out = [for (final r in rows) ProcLine(r, minQuantity: minById[r.id] ?? 0)].where((l) => l.baseQty > 0).toList();
  out.sort((a, b) {
    if (a.critical != b.critical) return a.critical ? -1 : 1;
    final da = a.row.daysLeft ?? double.infinity, db = b.row.daysLeft ?? double.infinity;
    final c = da.compareTo(db);
    return c != 0 ? c : a.row.name.toLowerCase().compareTo(b.row.name.toLowerCase());
  });
  return out;
}

/// План по одному поставщику (то, что показывает карточка).
class ProcPlan {
  final String supplierId, name, phone;
  List<ProcLine> lines;
  bool loading;

  /// Текст ошибки (нет связи / сервер не ответил); null — всё в порядке.
  String? error;

  /// Сервер не знает адрес рекомендаций (404): считать на телефоне нечем, остаётся «до минимума».
  bool unsupported;

  /// 2026-12-19: показаны не все позиции (ответ сервера оборвался или страниц слишком много).
  bool partial;
  ProcPlan({required this.supplierId, required this.name, this.phone = '', this.lines = const [], this.loading = true, this.error, this.unsupported = false, this.partial = false});

  int get critical => lines.where((l) => l.critical).length;
  double? get total => procTotal(lines);
}

// ------------------------------------------------------------------------------------------------ «Почему столько?»

String _num2(double v) => qtyText((v * 100).round() / 100);

/// Короткое объяснение строки: только цифры из данных (продажи, остаток, расчёт сайта, минимум, прошлая закупка). Лишнего не придумывает.
String procReason(T5 t, ProcLine l) {
  final r = l.row;
  final parts = <String>[];
  if (r.perDay > 0) {
    parts.add(t(
      'Продаётся ${_num2(r.perDay)} ${r.unit} в день${r.sold30 > 0 ? ' (за 30 дн. — ${qtyText(r.sold30)})' : ''}.',
      'Күнүнө ${_num2(r.perDay)} ${r.unit} сатылат${r.sold30 > 0 ? ' (30 күндө — ${qtyText(r.sold30)})' : ''}.',
      'Kuniga ${_num2(r.perDay)} ${r.unit} sotiladi${r.sold30 > 0 ? ' (30 kunda — ${qtyText(r.sold30)})' : ''}.',
      'Sells ${_num2(r.perDay)} ${r.unit} per day${r.sold30 > 0 ? ' (30 days: ${qtyText(r.sold30)})' : ''}.',
      'Günde ${_num2(r.perDay)} ${r.unit} satılıyor${r.sold30 > 0 ? ' (30 günde: ${qtyText(r.sold30)})' : ''}.',
    ));
  } else {
    parts.add(t('Продаж за период нет.', 'Мөөнөттө сатуу жок.', 'Davrda sotuv yo‘q.', 'No sales in the period.', 'Dönemde satış yok.'));
  }
  final left = r.daysLeft;
  parts.add(t(
    'Есть ${qtyText(r.stock)} ${r.unit}${left != null ? ', хватит на ${qtyText(left.floorToDouble())} дн.' : ''}.',
    'Бар: ${qtyText(r.stock)} ${r.unit}${left != null ? ', ${qtyText(left.floorToDouble())} күнгө жетет' : ''}.',
    'Bor: ${qtyText(r.stock)} ${r.unit}${left != null ? ', ${qtyText(left.floorToDouble())} kunga yetadi' : ''}.',
    'In stock ${qtyText(r.stock)} ${r.unit}${left != null ? ', lasts ${qtyText(left.floorToDouble())} days' : ''}.',
    'Stokta ${qtyText(r.stock)} ${r.unit}${left != null ? ', ${qtyText(left.floorToDouble())} gün yeter' : ''}.',
  ));
  if (r.serverQty > 0) {
    parts.add(t(
      'Расчёт сайта: ${qtyText(r.serverQty)} ${r.unit}.',
      'Сайттын эсеби: ${qtyText(r.serverQty)} ${r.unit}.',
      'Sayt hisobi: ${qtyText(r.serverQty)} ${r.unit}.',
      'Site estimate: ${qtyText(r.serverQty)} ${r.unit}.',
      'Site hesabı: ${qtyText(r.serverQty)} ${r.unit}.',
    ));
  }
  if (l.minNeed > 0) {
    parts.add(t(
      'До минимума ${qtyText(l.minQuantity)} не хватает ${qtyText(l.minNeed)}.',
      'Минимумга (${qtyText(l.minQuantity)}) ${qtyText(l.minNeed)} жетишпейт.',
      'Minimumgacha (${qtyText(l.minQuantity)}) ${qtyText(l.minNeed)} yetishmaydi.',
      'To reach the minimum ${qtyText(l.minQuantity)} you need ${qtyText(l.minNeed)} more.',
      'Asgariye (${qtyText(l.minQuantity)}) ${qtyText(l.minNeed)} eksik.',
    ));
  }
  if (r.lastAt != null) {
    final d = '${r.lastAt!.day.toString().padLeft(2, '0')}.${r.lastAt!.month.toString().padLeft(2, '0')}.${r.lastAt!.year}';
    parts.add(t(
      'Прошлая закупка: $d${r.lastQty > 0 ? ', ${qtyText(r.lastQty)} ${r.unit}' : ''}.',
      'Акыркы сатып алуу: $d${r.lastQty > 0 ? ', ${qtyText(r.lastQty)} ${r.unit}' : ''}.',
      'Oxirgi xarid: $d${r.lastQty > 0 ? ', ${qtyText(r.lastQty)} ${r.unit}' : ''}.',
      'Last purchase: $d${r.lastQty > 0 ? ', ${qtyText(r.lastQty)} ${r.unit}' : ''}.',
      'Son alış: $d${r.lastQty > 0 ? ', ${qtyText(r.lastQty)} ${r.unit}' : ''}.',
    ));
  }
  parts.add(t(
    'Предложено: ${qtyText(l.baseQty)} ${r.unit}${l.edited ? '; вы поставили ${qtyText(l.qty)}' : ''}.',
    'Сунуш: ${qtyText(l.baseQty)} ${r.unit}${l.edited ? '; сиз ${qtyText(l.qty)} койдуңуз' : ''}.',
    'Taklif: ${qtyText(l.baseQty)} ${r.unit}${l.edited ? '; siz ${qtyText(l.qty)} qo‘ydingiz' : ''}.',
    'Suggested: ${qtyText(l.baseQty)} ${r.unit}${l.edited ? '; you set ${qtyText(l.qty)}' : ''}.',
    'Önerilen: ${qtyText(l.baseQty)} ${r.unit}${l.edited ? '; siz ${qtyText(l.qty)} yaptınız' : ''}.',
  ));
  return parts.join(' ');
}

// ------------------------------------------------------------------------------------------------ заказ на телефоне

/// 2026-12-19: черновик старше часа помечается «Черновик от …» — остатки и продажи за это время могли измениться.
const aiDraftStaleAfter = Duration(hours: 1);

/// Заказ поставщику, сохранённый на этом телефоне. Черновик — один на поставщика (id `draft:<поставщик>`), отправленные — отдельные записи.
class AiOrder {
  final String id, supplierId, supplierName, phone;

  /// draft / sent
  String status;
  final DateTime createdAt;
  DateTime? sentAt;

  /// 2026-12-19: когда строки последний раз брались из расчёта (создание или «Пересчитать»). Нет в старых записях — тогда считаем от createdAt.
  DateTime? calcAt;
  List<ProcLine> lines;
  AiOrder({required this.id, required this.supplierId, required this.supplierName, this.phone = '', this.status = 'draft', DateTime? createdAt, this.sentAt, this.calcAt, this.lines = const []})
    : createdAt = createdAt ?? DateTime.now();

  /// Дата расчёта строк (для пометки «старый черновик»).
  DateTime get calcTime => calcAt ?? createdAt;

  /// Черновик, расчёт которого старше [aiDraftStaleAfter]: остатки могли измениться — стоит «Пересчитать».
  bool isStaleDraft(DateTime now) => isDraft && now.difference(calcTime) > aiDraftStaleAfter;

  static String draftId(String supplierId) => 'draft:$supplierId';

  bool get isDraft => status == 'draft';
  double? get total => procTotal(lines);

  /// Копия «отправлен»: у черновика появляется свой id (черновик поставщика освобождается под новый), у уже отправленного id прежний.
  AiOrder sentCopy(DateTime now) => AiOrder(
    id: isDraft ? 'o${now.microsecondsSinceEpoch}' : id,
    supplierId: supplierId,
    supplierName: supplierName,
    phone: phone,
    status: 'sent',
    createdAt: createdAt,
    sentAt: now,
    calcAt: calcAt,
    lines: lines,
  );

  Map<String, dynamic> toJson() => {
    'id': id,
    'sid': supplierId,
    'sn': supplierName,
    'ph': phone,
    'st': status,
    'at': createdAt.toIso8601String(),
    if (sentAt != null) 'sent': sentAt!.toIso8601String(),
    if (calcAt != null) 'ca': calcAt!.toIso8601String(),
    'l': [for (final x in lines) x.toJson()],
  };

  static AiOrder? fromJson(Map<String, dynamic> j) {
    final id = '${j['id'] ?? ''}';
    if (id.isEmpty) return null;
    return AiOrder(
      id: id,
      supplierId: '${j['sid'] ?? ''}',
      supplierName: '${j['sn'] ?? ''}',
      phone: '${j['ph'] ?? ''}',
      status: '${j['st'] ?? 'draft'}',
      createdAt: DateTime.tryParse('${j['at'] ?? ''}'),
      sentAt: DateTime.tryParse('${j['sent'] ?? ''}'),
      calcAt: DateTime.tryParse('${j['ca'] ?? ''}'),
      lines: [for (final e in (j['l'] as List? ?? const [])) if (e is Map) ProcLine.fromJson(e.cast<String, dynamic>())],
    );
  }
}

class _WriteQueue {
  Future<void>? tail;
  int waiting = 0;
}

/// Хранилище заказов: одна запись в таблице настроек телефона (схема базы не меняется), не больше [maxOrders] последних.
/// Выход из аккаунта стирает настройки — заказы чужого аккаунта не видны.
class AiOrdersStore {
  AiOrdersStore._();
  static const key = 'ai_proc.orders.v1';
  static const maxOrders = 30;

  static Future<List<AiOrder>> load(AppDatabase db) async {
    try {
      final raw = await db.getSetting(key);
      if (raw == null || raw.isEmpty) return [];
      final list = (jsonDecode(raw) as Map)['orders'];
      final out = <AiOrder>[];
      for (final e in (list as List? ?? const [])) {
        if (e is! Map) continue;
        final o = AiOrder.fromJson(e.cast<String, dynamic>());
        if (o != null) out.add(o);
      }
      out.sort((a, b) => (b.sentAt ?? b.createdAt).compareTo(a.sentAt ?? a.createdAt));
      return out;
    } catch (e) {
      Audit.logThrottled('ai_proc.load', 'ИИ-закупщик: заказы не прочитаны: $e');
      return [];
    }
  }

  // 2026-12-19: save/remove шли параллельно и могли затереть друг друга (черновик записывался после remove, правка терялась).
  // Теперь операции одной базы идут строго по очереди; очередь своя у каждой базы (тесты и смена аккаунта не мешают друг другу).
  // Когда очередь пуста, операция стартует сразу (без лишнего звена из чужого потока выполнения).
  static final Expando<_WriteQueue> _queues = Expando<_WriteQueue>('ai_proc.queue');

  static Future<void> _enqueue(AppDatabase db, Future<void> Function() job) {
    final q = _queues[db] ??= _WriteQueue();
    Future<void> run() async {
      try {
        await job();
      } finally {
        if (--q.waiting == 0) q.tail = null;
      }
    }

    q.waiting++;
    final prev = q.tail;
    final next = prev == null ? run() : prev.then((_) => run(), onError: (Object _) => run());
    q.tail = next;
    return next;
  }

  static Future<void> _write(AppDatabase db, List<AiOrder> all) async {
    final keep = all.length > maxOrders ? all.sublist(0, maxOrders) : all;
    await db.setSetting(key, jsonEncode({'v': 1, 'orders': [for (final o in keep) o.toJson()]}));
  }

  /// Записать заказ (по id — заменить). Ошибка записи не мешает работе: пишется в журнал.
  static Future<void> save(AppDatabase db, AiOrder o) => _enqueue(db, () async {
    try {
      final all = await load(db);
      all.removeWhere((x) => x.id == o.id);
      all.insert(0, o);
      await _write(db, all);
    } catch (e) {
      Audit.log('error', 'ИИ-закупщик: заказ не записан: $e');
    }
  });

  static Future<void> remove(AppDatabase db, String id) => _enqueue(db, () async {
    try {
      final all = await load(db);
      all.removeWhere((x) => x.id == id);
      await _write(db, all);
    } catch (e) {
      Audit.log('error', 'ИИ-закупщик: заказ не удалён: $e');
    }
  });
}

// ------------------------------------------------------------------------------------------------ текст заказа

/// Текст заказа поставщику для WhatsApp / «Поделиться». Цены и суммы — только если [withPrices] (владельцу, у кого открыта закупка);
/// без права видеть закупку цены в текст не попадают никогда. Строки с количеством ноль пропускаются.
String aiOrderText(T5 t, Iterable<ProcLine> lines, {String company = '', bool withPrices = false}) {
  final b = StringBuffer(t(
    'Здравствуйте! Заказ${company.isEmpty ? '' : ' от $company'}:',
    'Саламатсызбы! Заказ${company.isEmpty ? '' : ' — $company'}:',
    'Assalomu alaykum! Buyurtma${company.isEmpty ? '' : ' — $company'}:',
    'Hello! Order${company.isEmpty ? '' : ' from $company'}:',
    'Merhaba! Sipariş${company.isEmpty ? '' : ' — $company'}:',
  ));
  b.writeln();
  var i = 0;
  final used = <ProcLine>[];
  for (final l in lines.where((l) => l.qty > 0)) {
    used.add(l);
    final price = withPrices ? l.price : null;
    b.writeln('${++i}. ${l.row.name} — ${qtyText(l.qty)} ${l.row.unit}${price == null ? '' : ' × ${money(price)} = ${money(l.sum!)}'}');
  }
  final total = withPrices ? procTotal(used) : null;
  if (total != null) b.writeln('${t('Итого', 'Жыйынтык', 'Jami', 'Total', 'Toplam')}: ${money(total)}');
  b.write(t('Спасибо!', 'Рахмат!', 'Rahmat!', 'Thank you!', 'Teşekkürler!'));
  return b.toString();
}

// ------------------------------------------------------------------------------------------------ загрузка с сервера

/// Запросы «Рекомендуемой закупки» по поставщикам: не больше [parallel] одновременно, ответ хранится [ttl] — повторное открытие без запросов.
class AiProcurementLoader {
  final ApiClient api;
  AiProcurementLoader(this.api);

  static const parallel = 4;
  static const ttl = Duration(minutes: 10);

  /// Окно анализа 30 дней, запас до закупки 14, страховой 3 — как значения по умолчанию кассы (PlannerSettings).
  static const analysisDays = 30, coverageDays = 14, safetyDays = 3;
  static const maxPages = 5;

  static final Map<String, ({DateTime at, List<ProcRow> rows, bool partial})> _cache = {};

  static void clearCache() => _cache.clear();

  String _key(String supplierId) => '${OutboxMeta.ownerOf(api.session)}|$supplierId';

  /// 2026-12-19: последний ответ по поставщику неполный (упёрлись в [maxPages] или сервер ответил 404 на следующей странице).
  bool isPartial(String supplierId) => _cache[_key(supplierId)]?.partial ?? false;

  /// Строки рекомендаций поставщика. null — сервер не знает этот адрес (404 на первой странице). [force] — минуя копию.
  Future<List<ProcRow>?> rows(String supplierId, {bool force = false}) async {
    final k = _key(supplierId);
    final c = _cache[k];
    if (!force && c != null && DateTime.now().difference(c.at) < ttl) return c.rows;
    final all = <ProcRow>[];
    var partial = false;
    try {
      for (var page = 1; page <= maxPages; page++) {
        final data = await api.get(
          'api/main/suppliers/${Uri.encodeComponent(supplierId)}/recommendations/',
          query: {'analysis_days': analysisDays, 'coverage_days': coverageDays, 'safety_days': safetyDays, 'page_size': 500, 'page': page},
          timeout: const Duration(seconds: 25),
        );
        all.addAll(ProcRow.parse(data));
        if (data is! Map || data['next'] == null) break;
        if (page == maxPages) partial = true;
      }
    } on ApiException catch (e) {
      if (e.status != 404) rethrow;
      // 2026-12-19: 404 на странице больше первой — отдаём уже собранное (раньше терялось всё и поставщик считался «без адреса»)
      if (all.isEmpty) return null;
      partial = true;
    }
    _cache[k] = (at: DateTime.now(), rows: all, partial: partial);
    return all;
  }

  /// «Минимальный остаток» карточек на телефоне: id товара → минимум (только где он задан).
  static Future<Map<String, double>> minimums(AppDatabase db) async {
    final rows = await (db.select(db.products)..where((p) => p.isService.equals(false) & p.minQuantity.isBiggerThanValue(0))).get();
    return {for (final p in rows) p.id: p.minQuantity};
  }
}

/// Выполнить [job] для каждого элемента, не больше [limit] одновременно. Ошибка одной задачи другие не останавливает (её ловит сама [job]).
Future<void> runPool<T>(Iterable<T> items, int limit, Future<void> Function(T) job) async {
  final it = items.iterator;
  Future<void> worker() async {
    while (true) {
      if (!it.moveNext()) return;
      final x = it.current;
      await job(x);
    }
  }

  await Future.wait([for (var i = 0; i < limit; i++) worker()]);
}
