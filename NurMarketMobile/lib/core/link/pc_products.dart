import 'dart:async';
import 'dart:convert';
import 'dart:math';

import 'package:flutter/foundation.dart';

import 'kassa_link.dart';

// 2026-12-13, владелец: «если интернет пропал, можно подключиться к компьютеру — программе владельца или кассе (в т.ч. на тарифе «Старт») —
// и добавлять товары: вместо отправки на сервер товар уходит на этот ПК в локальную очередь, а касса/программа владельца потом сами
// отправляют изменения на сервер». Канал — тот же, что у «Сканера для кассы» (протокол v1, lib/core/link/kassa_link.dart): две операции
//   product_put    — «создай товар» (тело: op_id, name, price, barcode, alt_barcodes, purchase_price, wholesale_price, unit, is_weight, plu,
//                    category, brand, description, quantity, kind; номер операции op_id делает повтор безопасным — второй товар не создаётся);
//   product_status — «что с моей операцией» (state: queued | sent | failed, product_id, error; not_found — ПК такой не знает).
// Только создание нового товара (товар или услуга); правка существующего, размеры/цвета, фото и приход от поставщика через ПК не идут.

/// Куда сохранять новый товар.
enum ProductSavePath {
  /// Обычный путь: сервер NurCRM.
  server,

  /// Через ПК (программа владельца или касса) в той же Wi-Fi сети.
  pc,
}

/// Правила выбора пути (чистые функции — проверяются тестом без сети).
class ProductSavePolicy {
  const ProductSavePolicy._();

  /// С какого пути начать. [serverKnownOffline] — по последнему запросу сервер не отвечал (плашка «Нет связи»); [pcPaired] — телефон
  /// сопряжён с ПК; [eligible] — товар можно передать через ПК (товар или услуга без размеров/цветов, поставщика, фото и упаковки).
  /// Известно, что сервера нет, и есть ПК — начинаем с ПК (не ждём 10 секунд тайм-аута сервера). Иначе — сервер.
  static ProductSavePath first({required bool serverKnownOffline, required bool pcPaired, required bool eligible}) =>
      serverKnownOffline && pcPaired && eligible ? ProductSavePath.pc : ProductSavePath.server;

  /// Нужно ли после неудачной отправки на сервер попробовать ПК. [status] — HTTP-код ошибки (null — ответа не было вовсе: нет связи,
  /// тайм-аут, страница входа Wi-Fi); 502–504 и 520–524 — шлюз сервера не ответил. [timedOut] — ошибка «сервер не ответил вовремя»:
  /// запрос мог дойти до сервера, и товар на нём уже создан, а ответ потерян — через ПК такой товар безопасно отдать только если у него есть
  /// штрихкод (по нему ПК находит уже созданный). Отказы сервера по существу (400, 403, 409 …) через ПК не обходятся.
  static bool fallbackToPc({required int? status, required bool timedOut, required bool hasBarcode, required bool pcPaired, required bool eligible}) {
    if (!pcPaired || !eligible) return false;
    final noAnswer = status == null || status == 408 || status == 502 || status == 503 || status == 504 || (status >= 520 && status <= 524);
    if (!noAnswer) return false;
    if (timedOut && !hasBarcode) return false;
    return true;
  }
}

/// Товар, который телефон отдаёт ПК. [opId] делается один раз на форму: повтор «Сохранить» шлёт тот же номер — ПК не заведёт второй товар.
class PcProduct {
  final String opId;
  final String name;
  final double price;
  final String barcode;
  final List<({String barcode, String name, double quantity})> altBarcodes;
  final double? purchasePrice;
  final double? wholesalePrice;
  final String unit;
  final bool isWeight;
  final int? plu;
  final String category;
  final String brand;
  final String description;
  final double quantity;
  final String kind;

  const PcProduct({
    required this.opId,
    required this.name,
    required this.price,
    this.barcode = '',
    this.altBarcodes = const [],
    this.purchasePrice,
    this.wholesalePrice,
    this.unit = 'шт',
    this.isWeight = false,
    this.plu,
    this.category = '',
    this.brand = '',
    this.description = '',
    this.quantity = 0,
    this.kind = 'product',
  });

  Map<String, dynamic> toBody() => {
    'op_id': opId,
    'name': name.trim(),
    'price': price,
    if (barcode.trim().isNotEmpty) 'barcode': barcode.trim(),
    if (altBarcodes.isNotEmpty) 'alt_barcodes': [for (final a in altBarcodes) {'barcode': a.barcode, 'name': a.name, 'quantity': a.quantity}],
    if (purchasePrice != null && purchasePrice! > 0) 'purchase_price': purchasePrice,
    if (wholesalePrice != null && wholesalePrice! > 0) 'wholesale_price': wholesalePrice,
    'unit': unit,
    'is_weight': isWeight,
    if (plu != null) 'plu': plu,
    if (category.trim().isNotEmpty) 'category': category.trim(),
    if (brand.trim().isNotEmpty) 'brand': brand.trim(),
    if (description.trim().isNotEmpty) 'description': description.trim(),
    // 2026-12-13: ПК не принимает начальный остаток (bad_request invalid:"1") — остаток возникает только приходом, поэтому всегда 0
    'quantity': 0,
    'kind': kind,
  };
}

/// Состояние операции на ПК.
enum PcOpState {
  /// ПК принял товар и ждёт связи с сервером (или очереди).
  queued,

  /// ПК создал товар на сервере.
  sent,

  /// Сервер не принял товар (причина в [PcProductOp.error]); исправить или убрать — на ПК в «Неотправленном».
  failed,

  /// ПК такой операции не знает (её убрали из «Неотправленного»).
  unknown,
}

PcOpState _stateOf(String? s) => switch (s) {
  'sent' => PcOpState.sent,
  'failed' => PcOpState.failed,
  'unknown' => PcOpState.unknown,
  _ => PcOpState.queued,
};

/// Одна операция «товар через ПК», как её помнит телефон.
class PcProductOp {
  final String opId;
  final String name;
  final String pcName;
  final DateTime createdAt;
  final PcOpState state;
  final String error;
  final String productId;

  /// Когда в последний раз удалось спросить ПК.
  final DateTime? checkedAt;
  const PcProductOp({
    required this.opId,
    required this.name,
    required this.pcName,
    required this.createdAt,
    this.state = PcOpState.queued,
    this.error = '',
    this.productId = '',
    this.checkedAt,
  });

  PcProductOp copyWith({PcOpState? state, String? error, String? productId, DateTime? checkedAt}) =>
      PcProductOp(opId: opId, name: name, pcName: pcName, createdAt: createdAt, state: state ?? this.state, error: error ?? this.error, productId: productId ?? this.productId, checkedAt: checkedAt ?? this.checkedAt);

  /// Дальше состояние не меняется само (отправлено или убрано).
  bool get isFinal => state == PcOpState.sent || state == PcOpState.unknown;

  Map<String, dynamic> toJson() => {
    'o': opId,
    'n': name,
    'p': pcName,
    'c': createdAt.millisecondsSinceEpoch,
    's': state.name,
    if (error.isNotEmpty) 'e': error,
    if (productId.isNotEmpty) 'i': productId,
    if (checkedAt != null) 'k': checkedAt!.millisecondsSinceEpoch,
  };

  static PcProductOp? fromJson(Object? m) {
    if (m is! Map) return null;
    final id = m['o'];
    if (id is! String || id.isEmpty) return null;
    return PcProductOp(
      opId: id,
      name: '${m['n'] ?? ''}',
      pcName: '${m['p'] ?? ''}',
      createdAt: DateTime.fromMillisecondsSinceEpoch((m['c'] as num?)?.toInt() ?? 0),
      state: _stateOf(m['s'] as String?),
      error: '${m['e'] ?? ''}',
      productId: '${m['i'] ?? ''}',
      checkedAt: m['k'] is num ? DateTime.fromMillisecondsSinceEpoch((m['k'] as num).toInt()) : null,
    );
  }
}

/// Чем кончилась отправка товара ПК.
enum PcSendKind {
  /// ПК принял товар в очередь (или уже принимал — повтор).
  accepted,

  /// ПК говорит: такой штрихкод уже есть. [PcSendResult.message] — его текст (с названием товара).
  exists,

  /// ПК отказал по существу (проверка полей, очередь переполнена, ошибка записи) — [PcSendResult.message] объясняет.
  rejected,

  /// ПК недоступен: не сопряжён, не в сети, отключил телефон, старая версия программы. Товар не передан.
  unavailable,
}

class PcSendResult {
  final PcSendKind kind;
  final String message;
  final PcProductOp? op;
  const PcSendResult(this.kind, {this.message = '', this.op});
  bool get accepted => kind == PcSendKind.accepted;
}

/// Операции «товар через ПК»: отправка, хранение (чтобы телефон помнил, что отдал ПК) и опрос статуса. Хранится в том же защищённом
/// хранилище, что и сопряжение; при смене аккаунта забывается вместе с ним ([forgetAccount]).
class PcProductTracker extends ChangeNotifier {
  /// Общий на приложение; тест может подставить свой (с подставной связью и хранилищем).
  static PcProductTracker instance = PcProductTracker();

  /// Не больше стольких операций храним (старые завершённые вытесняются).
  static const maxOps = 40;

  /// Завершённые операции старше этого срока забываются.
  static const keepFinal = Duration(days: 7);
  static const _kOps = 'kassa.link.pcops';

  final KassaLink? _linkOverride;
  final KassaLinkStore _store;
  final DateTime Function() _clock;
  final Random _random;

  PcProductTracker({KassaLink? link, KassaLinkStore? store, DateTime Function()? clock, Random? random})
    : _linkOverride = link,
      _store = store ?? const SecureKassaLinkStore(),
      _clock = clock ?? DateTime.now,
      _random = random ?? Random.secure();

  KassaLink get link => _linkOverride ?? KassaLink.instance;

  List<PcProductOp> _ops = [];
  bool _loaded = false;
  Future<void>? _loading;

  /// Операции, новые сверху.
  List<PcProductOp> get ops => List.unmodifiable(_ops);

  /// Есть ли операции, у которых статус ещё может измениться (ждут отправки или отказаны).
  bool get hasOpen => _ops.any((o) => !o.isFinal);

  Future<void> ensureLoaded() => _loading ??= _load();

  Future<void> _load() async {
    try {
      final raw = await _store.read(_kOps);
      if (raw != null && raw.isNotEmpty) {
        final list = jsonDecode(raw);
        if (list is List) _ops = list.map(PcProductOp.fromJson).whereType<PcProductOp>().toList();
      }
    } catch (_) {
      _ops = []; // повреждённое — начинаем с чистого, товары на ПК от этого не пропадают
    }
    _loaded = true;
    notifyListeners();
  }

  Future<void> _save() async {
    // завершённые старше недели и лишнее сверх лимита забываем
    final now = _clock();
    _ops = _ops.where((o) => !o.isFinal || now.difference(o.createdAt) < keepFinal).take(maxOps).toList();
    try {
      await _store.write(_kOps, jsonEncode(_ops.map((o) => o.toJson()).toList()));
    } catch (_) {
      // не записалось — останется в памяти до закрытия приложения
    }
  }

  /// Новый номер операции: 22 символа base64url (16 случайных байт).
  String newOpId() => KassaProtocol.b64u(List<int>.generate(16, (_) => _random.nextInt(256)));

  /// Отдать товар ПК. Никогда не бросает: итог — в [PcSendResult]. При обрыве связи один раз ищет ПК в сети (адрес мог смениться).
  Future<PcSendResult> send(PcProduct p) async {
    await ensureLoaded();
    final l = link;
    await l.ensureLoaded();
    if (!l.isPaired) return const PcSendResult(PcSendKind.unavailable, message: 'not paired');
    KassaReply? r;
    for (var attempt = 0; attempt < 2 && r == null; attempt++) {
      try {
        r = await l.call('product_put', p.toBody(), replyTimeout: const Duration(seconds: 8));
      } on KassaNetException {
        if (attempt == 0) {
          final st = await l.check(background: true); // ищет ПК в подсети телефона, если адрес из QR не отвечает (не чаще раза в 30 с)
          if (st != KassaLinkStatus.online) break;
        }
      }
    }
    if (r == null) return const PcSendResult(PcSendKind.unavailable, message: 'no answer');
    if (r.ok) {
      final known = _ops.where((o) => o.opId == p.opId).firstOrNull;
      final op = (known ?? PcProductOp(opId: p.opId, name: p.name.trim(), pcName: l.kassaName, createdAt: _clock())).copyWith(
        state: _stateOf(r.raw['state'] as String?),
        error: '${r.raw['error'] ?? ''}',
        productId: '${r.raw['product_id'] ?? ''}',
        checkedAt: _clock(),
      );
      _ops = [op, ..._ops.where((o) => o.opId != p.opId)];
      await _save();
      notifyListeners();
      return PcSendResult(PcSendKind.accepted, op: op);
    }
    switch (r.code) {
      case 'exists':
        return PcSendResult(PcSendKind.exists, message: r.msg);
      case 'bad_request':
        // проверка полей — ответ с признаком invalid; без него это старая версия программы («операция не поддерживается»)
        return r.raw['invalid'] == '1' ? PcSendResult(PcSendKind.rejected, message: r.msg) : const PcSendResult(PcSendKind.unavailable, message: 'unsupported');
      case 'queue_full':
      case 'busy':
        return PcSendResult(PcSendKind.rejected, message: r.msg);
      default:
        return PcSendResult(PcSendKind.unavailable, message: r.code); // revoked, disabled, bad_time, bad_sig …
    }
  }

  /// Спросить ПК о статусе операций, которые ещё не завершены. Возвращает, сколько операций стали «отправлено» (чтобы экран обновил
  /// каталог). ПК не отвечает — статусы остаются прежними, ошибки не бросает.
  Future<int> refresh() async {
    await ensureLoaded();
    final l = link;
    await l.ensureLoaded();
    if (!l.isPaired) return 0;
    var newlySent = 0;
    var changed = false;
    for (final op in List.of(_ops.where((o) => !o.isFinal))) {
      KassaReply r;
      try {
        r = await l.call('product_status', {'op_id': op.opId}, replyTimeout: const Duration(seconds: 6));
      } on KassaNetException {
        break; // ПК не в сети — остальных не опрашиваем
      }
      PcProductOp? next;
      if (r.ok) {
        next = op.copyWith(state: _stateOf(r.raw['state'] as String?), error: '${r.raw['error'] ?? ''}', productId: '${r.raw['product_id'] ?? ''}', checkedAt: _clock());
      } else if (r.code == 'not_found' && r.raw['state'] == 'unknown') {
        next = op.copyWith(state: PcOpState.unknown, checkedAt: _clock());
      }
      if (next == null) continue;
      if (next.state == PcOpState.sent && op.state != PcOpState.sent) newlySent++;
      _ops = [for (final o in _ops) o.opId == op.opId ? next : o];
      changed = true;
    }
    if (changed) {
      await _save();
      notifyListeners();
    }
    return newlySent;
  }

  /// Убрать операцию из списка телефона (на ПК товар остаётся в своей очереди).
  Future<void> dismiss(String opId) async {
    await ensureLoaded();
    _ops = _ops.where((o) => o.opId != opId).toList();
    await _save();
    notifyListeners();
  }

  /// Другой аккаунт — операции прошлого забыты.
  Future<void> forgetAccount() async {
    _ops = [];
    _loaded = true;
    _loading = Future.value();
    try {
      await _store.delete(_kOps);
    } catch (_) {}
    notifyListeners();
  }

  /// Для тестов: прочитано ли хранилище.
  @visibleForTesting
  bool get loadedForTest => _loaded;
}
