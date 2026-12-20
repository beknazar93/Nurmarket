import 'dart:async' show TimeoutException;
import 'dart:convert';

import 'package:drift/drift.dart' show Value;
import 'package:uuid/uuid.dart';

import '../../core/api/api_client.dart';
import '../../core/api/checkout_device.dart';
import '../../core/api/server_capabilities.dart';
import '../../core/db/database.dart';
import '../../core/sync/outbox_meta.dart';
import '../../core/util/audit.dart';
import '../receipt/receipt.dart';
import '../sale/cart.dart';
import '../sale/variant_service.dart';
import 'receipt_qr.dart';

/// Способ оплаты: как у кассы (cash | transfer | debt). QR и терминал — часть 21 бэкенда, этап 3.
/// 2026-12-13 (пакет Б, режим кассы): [mixed] — часть наличными + часть безналом в одном чеке, как «Смешанная» кассы ПК.
enum PayMethod { cash, card, debt, mixed }

extension PayMethodApi on PayMethod {
  String get api => switch (this) {
    PayMethod.cash => 'cash',
    PayMethod.card => 'transfer',
    PayMethod.debt => 'debt',
    PayMethod.mixed => 'mixed',
  };
}

/// 2026-12-13 (пакет Б): разбивка смешанной оплаты в ЦЕЛЫХ ТЫЙЫНАХ (int) — сумма частей всегда ровно итог, без накопления double.
/// Как у кассы ПК (QuickCheckoutBody: `cash_amount` = наличные, `card_amount` = итог − наличные; обе части > 0; сдачи у смешанной нет).
class MixedSplit {
  final int totalCents;
  final int cashCents;
  const MixedSplit._(this.totalCents, this.cashCents);

  /// Сумма в тыйынах: HALF_UP до 0,01 (`roundMoney` — как округление сервера), без ошибки умножения double.
  static int centsOf(double v) => v.isFinite ? (roundMoney(v) * 100).round() : 0;

  /// Наличная часть задана; безнал = итог − наличные. Наличные вне [0; итог] обрезаются (такая разбивка не `valid`).
  factory MixedSplit.fromCash(double total, double cash) {
    final t = centsOf(total);
    return MixedSplit._(t, centsOf(cash).clamp(0, t < 0 ? 0 : t).toInt());
  }

  /// Безналичная часть задана; наличные = итог − безнал.
  factory MixedSplit.fromCard(double total, double card) {
    final t = centsOf(total);
    return MixedSplit._(t, t - centsOf(card).clamp(0, t < 0 ? 0 : t).toInt());
  }

  int get cardCents => totalCents - cashCents;

  /// Обе части больше нуля (нулевая часть — это обычная наличная или безналичная оплата, а не «смешанная»).
  bool get valid => totalCents >= 2 && cashCents >= 1 && cardCents >= 1;
  double get cash => cashCents / 100;
  double get card => cardCents / 100;

  /// «123.45» — строка суммы в запросе (две цифры, точка), собрана из целых.
  static String textOf(int cents) => '${cents ~/ 100}.${(cents % 100).toString().padLeft(2, '0')}';

  /// «123» или «123.45» — для поля ввода.
  static String fieldOf(int cents) => cents % 100 == 0 ? '${cents ~/ 100}' : textOf(cents);
  String get cashText => textOf(cashCents);
  String get cardText => textOf(cardCents);
}

class Client {
  final String id;
  final String name;
  final String phone;

  /// 2026-10-21: для КП и счёта — компания (поле llc NurCRM) и ИНН покупателя.
  final String company;
  final String inn;

  /// 2026-10-26 (живой аудит, П4): текущий долг клиента (из списка должников) — окно выбора и оплата в долг его показывают.
  final double debt;
  const Client(this.id, this.name, this.phone, {this.company = '', this.inn = '', this.debt = 0});
  String get display => phone.isEmpty ? name : '$name · $phone';
  Client withDebt(double d) => Client(id, name, phone, company: company, inn: inn, debt: d);
}

/// 2026-10-22 (мобилка, деньги): сервер не ответил на продажу, которую нельзя поставить в очередь (долг, бонусы) —
/// она МОГЛА пройти. Ключ попытки сохранён: повтор той же оплаты сервер второй раз не проведёт.
class CheckoutUnknownException extends ApiException {
  final bool debt;
  CheckoutUnknownException(super.message, {this.debt = false});
}

/// 2026-12-10 (скидочные купоны): сервер отказал в продаже из-за купона (код `coupon_*`). Продажа НЕ проведена, ключ забыт.
class CouponRejectedException extends ApiException {
  final String reason;
  CouponRejectedException(super.message, this.reason, {super.status, super.payload});
  @override
  bool get isTransient => false;
}

/// 2026-10-29 (аудит мобилки, п. 8): строка чека, цена которой на сервере другая (было → стало).
class PriceChange {
  final String productId;
  final String name;
  final double oldPrice;
  final double newPrice;

  /// Новые розничная и оптовая цены товара (для обновления строки чека); null — сервер их не прислал.
  final double? retail;
  final double? wholesale;

  /// 2026-10-31 (одежда): цена изменилась у размера (variant) — меняется строка этого размера, а не все строки товара.
  final String? variantId;
  const PriceChange(this.productId, this.name, this.oldPrice, this.newPrice, {this.retail, this.wholesale, this.variantId});
}

/// 2026-10-29 (аудит мобилки, п. 8): сервер отказал в продаже — 409 price_changed (строгая проверка цены,
/// заголовок X-NurMarket-Strict-Price). Продажа НЕ проведена: ключ забыт, цены нужно обновить и оплатить заново.
class PriceChangedException extends ApiException {
  final List<PriceChange> changes;
  PriceChangedException(super.message, {this.changes = const []}) : super(status: 409);
  @override
  bool get isTransient => false;
}

/// 2026-10-29 (аудит мобилки, п. 8): итог сверки цен чека с сервером перед оплатой.
class PriceCheck {
  final List<PriceChange> changes;

  /// Сервер не ответил ни по одному товару — цена в чеке может быть устаревшей.
  final bool offline;

  /// 2026-11-01 (аудит 10 из 10, М-11): товаров, по которым сервер не ответил за отведённое время (остальные сверены).
  final int unchecked;
  const PriceCheck(this.changes, {this.offline = false, this.unchecked = 0});
}

/// 2026-12-18 (аудит 18.12, волна 2): строка ответа pos/quote — название, сумма строки после скидок, скидка.
class PosQuoteLine {
  final String name;
  final double amount;
  final double discount;
  const PosQuoteLine(this.name, this.amount, this.discount);
}

/// 2026-12-18: исход сверки итога с сервером перед оплатой (pos/quote, как PosQuoteService кассы).
/// [skipped] — запрос не нужен (у сервера нет признака pos_quote, чек пуст); [unavailable] — нет связи, тайм-аут, ошибка или ответ не того вида:
/// оплата идёт как раньше. [match] — итоги сошлись (до 0,01). [mismatch] — итог сервера другой: [serverTotal] и [lines] — что он вернул.
enum PosQuoteStatus { match, mismatch, skipped, unavailable }

class PosQuoteResult {
  final PosQuoteStatus status;
  final double localTotal;
  final double? serverTotal;
  final List<PosQuoteLine> lines;

  /// Тело запроса (JSON) — подпись состава чека: подтверждённый итог действует, пока она та же.
  final String sig;
  const PosQuoteResult(this.status, this.localTotal, {this.serverTotal, this.lines = const [], this.sig = ''});
}

/// 2026-10-27 (ревью М-6): расхождение остатка после продажи штуки из упаковки.
class PackStockMismatch {
  final String productId;
  final String name;

  /// Ожидали (остаток телефона до продажи минус доля упаковки) и получили от сервера — в упаковках.
  final double expected;
  final double actual;
  const PackStockMismatch(this.productId, this.name, this.expected, this.actual);
}

class CheckoutResult {
  final bool queued;
  final String key;
  final String? number;
  final double total;

  /// Ссылка на электронный чек, если сервер её выдал (часть 20, раздел 8).
  final String? receiptUrl;

  /// Ответ сервера целиком — для чека: смена, фискальные реквизиты (13.10).
  final Map<String, dynamic>? response;

  /// 2026-10-27 (ревью М-6): товары, у которых остаток на сервере после продажи штуки из пачки не совпал с ожидаемым
  /// (штука должна списать долю пачки, а не пачку). Пусто — совпало или проверить не удалось. Экран «Оплачено» показывает жёлтую плашку.
  final List<PackStockMismatch> stockWarnings;

  /// 2026-10-29 (аудит мобилки, п. 1): сервер ответил 409 idempotency_conflict — продажа с этим ключом у него уже есть,
  /// номер и сумма неизвестны. Это «проведено, сверьте в «Чеки»», а не «не принято».
  final bool reconcile;

  /// 2026-11-05 (сервер ceba67c): сервер склеил одинаковые строки чека в одну (`warnings: lines_merged`) — на экране «Оплачено» тихая подсказка.
  final bool linesMerged;
  const CheckoutResult({required this.queued, required this.key, this.number, required this.total, this.receiptUrl, this.response, this.stockWarnings = const [], this.reconcile = false, this.linesMerged = false});
}

/// 2026-11-05: предупреждение сервера в ответе checkout (`warnings[]`): код и поля как пришли.
class CheckoutWarning {
  final String code;
  final Map<String, dynamic> data;
  const CheckoutWarning(this.code, this.data);
}

/// Продажа одним запросом: POST api/main/pos/checkout/ с заголовком Idempotency-Key.
/// Повтор с тем же ключом сервер не проводит второй раз — поэтому без связи чек встаёт в очередь
/// с этим же ключом и досылается им же (как SyncService.QuickReplay кассы).
class SalesRepository {
  final ApiClient api;
  final AppDatabase db;
  SalesRepository(this.api, this.db);

  /// [promoCode] — 2026-12-10 (скидочные купоны на сервере): код купона уходит полем `promo_code`, а скидка на чек в тело НЕ кладётся —
  /// сервер считает её сам и отбросил бы ручную. [prepayCashless] — предоплата по долгу внесена безналом (`prepayment_method`, карта вместо наличных).
  static Map<String, dynamic> buildBody({required Cart cart, required String shiftId, required PayMethod method, double? received, String? clientId, String? promoCode, bool prepayCashless = false}) {
    // Строки одного товара по одной цене — одной позицией.
    final merged = <String, Map<String, dynamic>>{};
    final items = <Map<String, dynamic>>[];
    for (final l in cart.lines) {
      if (l.custom) {
        items.add({'custom': true, 'name': l.name, 'price': l.price.toStringAsFixed(2), 'qty': _qty(l)});
        continue;
      }
      // 2026-10-27 (М4): штука из упаковки — отдельная позиция (своя упаковка), как PushGroupKey кассы
      final key = l.mergeKey!; // не null: custom обработан выше
      final existing = merged[key];
      if (existing != null) {
        existing['qty'] = (double.parse(existing['qty'] as String) + l.qty).toStringAsFixed(l.isWeight ? 3 : 0);
        if (!l.hasPromo && l.discount > 0) existing['discount'] = ((double.tryParse(existing['discount'] as String? ?? '0') ?? 0) + l.discount).toStringAsFixed(2);
        continue;
      }
      final line = <String, dynamic>{'product': l.productId, 'qty': _qty(l), 'price': l.price.toStringAsFixed(2)};
      // 13.10: строка по оптовой цене — как у кассы (is_wholesale в строке чека).
      if (l.wholesale) line['is_wholesale'] = true;
      // 13.10: размер/цвет одежды — поле variant, как у кассы (QuickCheckoutBody).
      if (l.variantId != null) line['variant'] = l.variantId;
      // 2026-10-27 (М4): штука из упаковки (количество — штуки, цена — цена штуки): sale_package_id, как строка чека кассы
      // (StagingCartService.PushItemsFromSnapshotAsync); price_override — цена строки намеренно не равна цене товара
      // (QuickCheckoutBody.IsIntentionalPrice кассы). Остальные строки не меняются.
      if (l.salePackageId != null) {
        line['sale_package_id'] = l.salePackageId;
        line['price_override'] = true;
      }
      // 18.10: у товара с акцией скидку строки назначает сервер — ручную не отправляем.
      if (!l.hasPromo && l.discount > 0) line['discount'] = l.discount.toStringAsFixed(2);
      merged[key] = line;
      items.add(line);
    }
    final body = <String, dynamic>{'shift': shiftId, 'items': items, 'print_receipt': false};
    if (clientId != null && clientId.isNotEmpty) body['client'] = clientId;
    if (promoCode != null && promoCode.isNotEmpty) {
      body['promo_code'] = promoCode;
    } else if (cart.orderDiscountPercent > 0) {
      body['order_discount_percent'] = cart.orderDiscountPercent.toStringAsFixed(2);
    } else if (cart.orderDiscountSum > 0) {
      // 2026-10-22 (мобилка, деньги): скидка суммой — не больше итога строк (cart.orderDiscount обрезает), как у кассы.
      body['order_discount_total'] = cart.orderDiscount.toStringAsFixed(2);
    }
    final payment = <String, dynamic>{'method': method.api};
    if (method == PayMethod.mixed) {
      // 2026-12-13 (пакет Б): смешанная — как QuickCheckoutBody кассы ПК: received = cash_amount = наличная часть, card_amount = итог − наличные
      // (порядок полей тот же: method, received, cash_amount, card_amount). [received] здесь — наличная часть; сдачи нет.
      final s = MixedSplit.fromCash(cart.total, received ?? 0);
      payment['received'] = s.cashText;
      payment['cash_amount'] = s.cashText;
      payment['card_amount'] = s.cardText;
    } else if (received != null && received > 0) {
      payment['received'] = received.toStringAsFixed(2);
    }
    if (method == PayMethod.debt && received != null && received > 0) {
      if (prepayCashless) {
        // 2026-12-10 (П1, долги; ответ Умара 07.12): предоплата безналом — card_amount и prepayment_method, иначе сервер считает её наличной
        // и завышает наличные смены. Банк кассир не выбирает — как касса, всегда `transfer`.
        payment['cash_amount'] = '0.00';
        payment['card_amount'] = received.toStringAsFixed(2);
        payment['prepayment_method'] = 'transfer';
      } else {
        // Внесённое сразу при продаже в долг — наличными (AN-01).
        payment['cash_amount'] = received.toStringAsFixed(2);
        payment['card_amount'] = '0.00';
      }
    }
    body['payment'] = payment;
    return body;
  }

  static String _qty(CartLine l) => l.isWeight ? l.qty.toStringAsFixed(3) : l.qty.round().toString();

  /// 2026-10-22 (мобилка, деньги, К-2): ключ попытки оплаты — как PendingIdempotencyKey кассы. Пока исход прошлой
  /// попытки с тем же телом неизвестен (тайм-аут, обрыв, 5xx), повтор идёт ТЕМ ЖЕ ключом — сервер не проведёт продажу
  /// второй раз. Раньше ключ был новым при каждом нажатии: двойное нажатие или повтор после «только при связи» давали
  /// две продажи и два долга. Ключ хранится в базе телефона (переживает закрытие экрана и перезапуск) 24 часа.
  static const pendingKeySetting = 'checkout.pendingKey';
  static const _pendingKeyLife = Duration(hours: 24);

  /// 2026-10-29 (аудит мобилки, пп. 1, 9): попытка оплаты — ключ + тело, которое уходило (или уйдёт) под этим ключом, и время продажи.
  /// Раньше ключ считался от всего тела, включая «получено»: другая введённая сумма давала новый ключ и вторую продажу; а первая
  /// попытка онлайн шла без sold_at/cashbox, досылка — с ними (сервер мог ответить 409 на проведённую продажу). Теперь тело, время
  /// и касса запоминаются вместе с ключом, и повтор (и досылка) отправляют ровно то же.
  static String signatureOf(Map<String, dynamic> body, PayMethod method) {
    final c = (jsonDecode(jsonEncode(body)) as Map).cast<String, dynamic>();
    // Наличные/карта: «получено» не меняет продажу (сумма — итог чека) — в подпись не входит. В долг: внесённое — часть продажи.
    if (method != PayMethod.debt && c['payment'] is Map) (c['payment'] as Map).remove('received');
    return jsonEncode(c);
  }

  /// 2026-11-01 (аудит 10 из 10, М-20): отложенные попытки — до 5 штук по подписи. Раньше ключ был один: чек A с неизвестным исходом
  /// отложили и оплатили чек B — ключ A затирался, и вернувшийся из «Отложенных» чек A получал новый ключ (дубль продажи).
  /// Текущая попытка по-прежнему в [pendingKeySetting] (формат тот же), прежние — здесь.
  static const shelvedKeysSetting = 'checkout.pendingKeys';
  static const _shelvedMax = 5;

  static bool _alive(Map<String, dynamic> m) {
    final at = DateTime.tryParse(m['at'] as String? ?? '');
    final sold = DateTime.tryParse(m['sold'] as String? ?? '');
    return m['key'] is String && m['body'] is Map && sold != null && at != null && DateTime.now().difference(at) < _pendingKeyLife;
  }

  Future<Map<String, dynamic>?> _readCurrent() async {
    final raw = await db.getSetting(pendingKeySetting);
    if (raw == null || raw.isEmpty) return null;
    return (jsonDecode(raw) as Map).cast<String, dynamic>();
  }

  Future<List<Map<String, dynamic>>> _readShelved() async {
    try {
      final raw = await db.getSetting(shelvedKeysSetting);
      if (raw == null || raw.isEmpty) return [];
      return [for (final m in (jsonDecode(raw) as List).cast<Map>()) m.cast<String, dynamic>()].where(_alive).toList();
    } catch (e) {
      Audit.log('error', 'sales: _readShelved: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      return [];
    }
  }

  Future<void> _writeShelved(List<Map<String, dynamic>> list) => db.setSetting(shelvedKeysSetting, list.isEmpty ? '' : jsonEncode(list.take(_shelvedMax).toList()));

  /// 2026-11-01 (приёмка Н-1, контрольный аудит М2-04): «зомби-ключ» — продажа проведена (done), чек после этого очищен, а ключ остался
  /// (сбой между очисткой и стиранием). Такой ключ нельзя отдавать следующему чеку того же состава (сервер вернул бы прежнюю продажу,
  /// новая не записалась бы). Признак — время последней очистки чека (`cart.clearedAt`, его пишет CartController при пустом черновике)
  /// позже времени отметки done. Если чек не очищали (падение до очистки), ключ нужен: повтор оплаты вернёт прежнюю продажу.
  static const clearedAtSetting = 'cart.clearedAt';

  /// 2026-11-02 (аудит №2, М3-04): счётчик очисток чека (+1 при каждой очистке, пишется вместе с пустым черновиком одной транзакцией).
  static const clearedSeqSetting = 'cart.clearedSeq';
  Future<int> _clearedSeq() async => int.tryParse(await db.getSetting(clearedSeqSetting) ?? '') ?? 0;

  Future<bool> _isZombie(Map<String, dynamic> m) async {
    if (m['done'] != true) return false;
    // новая запись несёт `doneSeq` — значение счётчика очисток на момент оплаты: очистка после неё = ключ закрыт (часы телефона не нужны)
    final doneSeq = m['doneSeq'];
    if (doneSeq is int) return await _clearedSeq() > doneSeq;
    final doneAt = DateTime.tryParse('${m['doneAt'] ?? ''}');
    final clearedAt = DateTime.tryParse(await db.getSetting(clearedAtSetting) ?? '');
    if (doneAt == null) return true; // отметка без времени (старая запись) — безопаснее считать закрытой
    return clearedAt != null && !clearedAt.isBefore(doneAt);
  }

  /// Подписи живых попыток, исход которых мог быть «проведено» (отправлялись): для плашки «Прошлый чек мог пройти».
  Future<List<String>> liveSentSignatures() async {
    final out = <String>[];
    try {
      final cur = await _readCurrent();
      if (cur != null && _alive(cur) && cur['sent'] == true && !await _isZombie(cur)) out.add('${cur['sig']}');
      for (final m in await _readShelved()) {
        if (m['sent'] == true) out.add('${m['sig']}');
      }
    } catch (e) {
      Audit.log('error', 'sales: liveSentSignatures: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      // плашка — подсказка
    }
    return out;
  }

  /// Живая попытка с такой подписью: текущая или отложенная.
  Future<Map<String, dynamic>?> _findAttempt(String signature) async {
    final cur = await _readCurrent();
    if (cur != null && cur['sig'] == signature && _alive(cur) && !await _isZombie(cur)) return cur;
    for (final m in await _readShelved()) {
      if (m['sig'] == signature) return m;
    }
    return null;
  }

  Future<_Attempt> _attempt(String signature, Map<String, dynamic> body) async {
    try {
      final cur0 = await _readCurrent();
      // зомби-ключ проведённой продажи (Н-1) не используется и не откладывается — просто перезапишется новым
      final cur = cur0 != null && await _isZombie(cur0) ? null : cur0;
      final shelved = await _readShelved();
      Map<String, dynamic>? found = cur != null && cur['sig'] == signature && _alive(cur) ? cur : null;
      if (found == null) {
        // 2026-11-01 (М-20): чек вернули из «Отложенных» — берём его прежний ключ, текущая попытка уходит в отложенные.
        // Проведённая продажа (done) не откладывается: она закончена, её ключ чеку-двойнику не нужен (приёмка, Н-1).
        final i = shelved.indexWhere((m) => m['sig'] == signature);
        if (i >= 0) found = shelved.removeAt(i);
        final shelveCur = cur != null && _alive(cur) && cur['done'] != true;
        if (shelveCur) shelved.insert(0, cur);
        if (found != null || shelveCur) {
          // две записи — одной транзакцией (приёмка, Н-13): сбой между ними не теряет ключ
          final pick = found;
          await db.transaction(() async {
            await _writeShelved(shelved);
            if (pick != null) await db.setSetting(pendingKeySetting, jsonEncode(pick));
          });
        }
      }
      if (found != null) {
        final m = found;
        return _Attempt(m['key'] as String, (m['body'] as Map).cast<String, dynamic>(), DateTime.parse(m['sold'] as String), m['cashbox'] as String?, m['sent'] == true, signature, DateTime.parse(m['at'] as String));
      }
    } catch (e) {
      Audit.log('error', 'sales: _attempt: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      // испорченная запись — новый ключ
    }
    final key = const Uuid().v4().replaceAll('-', '');
    final n = DateTime.now();
    // 2026-11-05 (аудит №4, М6-07): время продажи — по часам сервера, если на телефоне сбилась дата (иначе 400 «старше 7 суток»)
    final sold = ServerClock.fix(n);
    // 2026-11-05 (checkout_branch): device_key/device_name/branch дописываются один раз, при создании попытки, — повторы и досылка уходят с теми же полями
    final att = _Attempt(key, await CheckoutDevice.apply(body, db), DateTime(sold.year, sold.month, sold.day, sold.hour, sold.minute, sold.second), api.session?.cashboxId, false, signature, n);
    await _saveAttempt(att);
    return att;
  }

  Future<void> _saveAttempt(_Attempt a, {bool sent = false}) => db.setSetting(
    pendingKeySetting,
    jsonEncode({'key': a.key, 'sig': a.signature, 'at': a.at.toIso8601String(), 'body': a.body, 'sold': a.soldAt.toIso8601String(), 'cashbox': a.cashbox, 'sent': sent || a.sentBefore}),
  );

  /// Продажа проведена (или в очереди): отметка на текущей попытке — см. [_isZombie].
  Future<void> _markDone(String key) async {
    try {
      final cur = await _readCurrent();
      if (cur != null && cur['key'] == key) await db.setSetting(pendingKeySetting, jsonEncode({...cur, 'done': true, 'doneAt': DateTime.now().toIso8601String(), 'doneSeq': await _clearedSeq()}));
    } catch (e) {
      Audit.log('error', 'sales: _markDone: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      // отметка — страховка
    }
  }

  /// Продажа проведена, встала в очередь или сервер отказал по существу — следующая оплата будет новой.
  Future<void> _forgetKey() => db.setSetting(pendingKeySetting, '');

  /// 2026-11-01 (аудит 10 из 10, М-04): ключ проведённой оплаты забывается ПОСЛЕ очистки черновика чека (вызывает экран оплаты).
  /// Раньше ключ стирался сразу после ответа сервера, а черновик — через секунды (запись очереди, остатки, сверка упаковок):
  /// при падении приложения в этот промежуток чек восстанавливался без ключа и продавался второй раз.
  Future<void> forgetPendingKey() => _forgetKey();

  /// 2026-10-29 (аудит мобилки, п. 9): есть ли живая попытка оплаты именно этого чека (исход неизвестен). Тогда цены чека
  /// сверять и менять нельзя — повтор должен уйти тем же телом и ключом.
  Future<bool> hasLiveAttempt({required Cart cart, required String shiftId, required PayMethod method, double? received, Client? client, String? promoCode, bool prepayCashless = false}) async {
    try {
      final body = buildBody(cart: cart, shiftId: shiftId, method: method, received: received, clientId: client?.id, promoCode: promoCode, prepayCashless: prepayCashless);
      return await _findAttempt(signatureOf(body, method)) != null; // 2026-11-01 (М-20): и среди отложенных
    } catch (e) {
      Audit.log('error', 'sales: hasLiveAttempt: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      return false;
    }
  }

  /// 2026-10-29 (аудит мобилки, п. 8): 409 price_changed — строгая проверка цены отказала (продажа не проведена).
  static bool isPriceChanged(Object? payload) => _payloadHas(payload, 'price_changed');

  /// 2026-10-29 (аудит мобилки, п. 1): 409 idempotency_conflict — продажа с этим ключом у сервера уже есть (тело отличается).
  static bool isKeyConflict(Object? payload) => _payloadHas(payload, 'idempotency_conflict');

  /// 2026-11-01 (аудит 10 из 10, М-08): 400 offline_too_old — офлайн-продажа старше 7 суток (до 90 суток — только с подтверждением владельца).
  static bool isTooOld(Object? payload) => _payloadHas(payload, 'offline_too_old');

  /// 2026-11-05 (сервер ceba67c): 400 duplicate_line — тот же товар в чеке другой ценой/единицей (`duplicate_of` — индекс первой строки).
  static bool isDuplicateLine(Object? payload) => _payloadHas(payload, 'duplicate_line');

  /// 2026-11-05 (сервер ceba67c): `warnings` ответа checkout — не ошибки. `lines_merged {index, into}` — подсказка на экране «Оплачено»;
  /// `below_cost` и `negative_stock` (чек из очереди ниже закупки / без остатка) — в журнал действий. Строки ответа с чеком по номеру НЕ
  /// сопоставляются: сервер склеивает одинаковые строки и меняет порядок (телефон строит чек по своей корзине).
  static List<CheckoutWarning> parseWarnings(Object? resp) {
    if (resp is! Map || resp['warnings'] is! List) return const [];
    return [
      for (final w in resp['warnings'] as List)
        if (w is Map && '${w['code'] ?? ''}'.isNotEmpty) CheckoutWarning('${w['code']}', w.cast<String, dynamic>()),
    ];
  }

  /// Разобрать предупреждения и записать важные в журнал. Возвращает список (для подсказки на экране).
  static List<CheckoutWarning> noteWarnings(Object? resp, {String? number}) {
    final list = parseWarnings(resp);
    for (final w in list) {
      if (w.code == 'below_cost' || w.code == 'negative_stock') {
        Audit.log('sale', 'Чек ${number ?? ''}: ${w.code} · товар ${w.data['product_id'] ?? w.data['product'] ?? '?'} · цена ${w.data['price'] ?? '?'} · закупка ${w.data['purchase_price'] ?? '?'}');
      }
    }
    return list;
  }

  static bool _payloadHas(Object? payload, String code) {
    if (payload == null) return false;
    try {
      return (payload is String ? payload : jsonEncode(payload)).toLowerCase().contains(code);
    } catch (e) {
      Audit.log('error', 'sales: _payloadHas: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      return false;
    }
  }

  /// price_mismatch из ответа сервера (на верхнем уровне или внутри detail/error/errors/data): [{product_id, name, sent, current}].
  static List<PriceChange> parseMismatch(Object? payload, Cart cart) {
    final out = <PriceChange>[];
    List? find(Object? o, int depth) {
      if (o is Map) {
        if (o['price_mismatch'] is List) return o['price_mismatch'] as List;
        if (depth < 2) {
          for (final v in o.values) {
            final r = find(v, depth + 1);
            if (r != null) return r;
          }
        }
      }
      return null;
    }

    for (final r in find(payload, 0) ?? const []) {
      if (r is! Map) continue;
      final row = r.cast<String, dynamic>();
      final id = str(row, 'product_id') ?? str(row, 'product') ?? str(row, 'id');
      final current = num0(row, 'current');
      if (id == null || current <= 0) continue;
      final variantId = str(row, 'variant_id') ?? str(row, 'variant');
      final line = cart.lines.where((l) => l.productId == id && (variantId == null || l.variantId == variantId)).firstOrNull;
      out.add(PriceChange(id, str(row, 'name') ?? line?.name ?? id, row['sent'] == null ? (line?.price ?? 0) : num0(row, 'sent'), current, variantId: variantId));
    }
    return out;
  }

  /// 2026-10-29 (аудит мобилки, п. 8): сверка цен чека с сервером перед оплатой, как SyncPricesBeforePaymentAsync кассы:
  /// карточки товаров (до 2 с на запрос, все сразу). Сервер не ответил ни по одному товару — [PriceCheck.offline].
  Future<PriceCheck> checkPrices(Cart cart, {Duration timeout = const Duration(seconds: 2)}) async {
    final lines = cart.lines.where((l) => !l.custom && l.salePackageId == null).toList();
    final ids = {for (final l in lines) l.productId}.toList();
    if (ids.isEmpty) return const PriceCheck([]);
    final fresh = <String, Map<String, dynamic>>{};
    // 2026-10-31 (одежда): цена размера — из api/main/products/{id}/variants/ (у размера может быть своя цена; иначе — цена товара)
    final freshVariants = <String, Map<String, double?>>{};
    await Future.wait([
      for (final id in ids)
        () async {
          try {
            final m = await api.get('api/main/products/$id/', timeout: timeout).timeout(timeout);
            if (m is Map) fresh[id] = m.cast<String, dynamic>();
          } catch (e) {
            Audit.log('error', 'sales: checkPrices: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
            // нет ответа по этому товару — цену не сверили
          }
          if (lines.any((l) => l.productId == id && l.variantId != null)) {
            try {
              final v = await api.get('api/main/products/$id/variants/', timeout: timeout).timeout(timeout);
              freshVariants[id] = {for (final x in VariantService.parse(v, productId: id)) x.id: x.price};
            } catch (e) {
              Audit.log('error', 'sales: checkPrices: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
              // размеры не получены — цену размера не сверили
            }
          }
        }(),
    ]);
    if (fresh.isEmpty) return const PriceCheck([], offline: true);
    final changes = <PriceChange>[];
    for (final l in lines) {
      final srv = fresh[l.productId];
      if (srv == null) continue;
      final retail = num0(srv, 'price');
      final wholesale = num0(srv, 'wholesale_price');
      if (l.variantId != null) {
        final prices = freshVariants[l.productId];
        if (prices == null || !prices.containsKey(l.variantId)) continue;
        final now = prices[l.variantId] ?? retail;
        if (now <= 0 || (now - l.price).abs() < 0.005) continue;
        changes.add(PriceChange(l.productId, l.name, l.price, now, variantId: l.variantId));
        continue;
      }
      final now = l.wholesale ? wholesale : retail;
      if (now <= 0 || (now - l.price).abs() < 0.005) continue;
      changes.add(PriceChange(l.productId, l.name, l.price, now, retail: retail > 0 ? retail : null, wholesale: wholesale));
    }
    return PriceCheck(changes, unchecked: ids.where((id) => !fresh.containsKey(id)).length);
  }

  /// 2026-12-18 (аудит 18.12, волна 2): тело pos/quote — то же, что у pos/checkout/ (клиент, купон/скидка на чек, позиции как уйдут на сервер), без оплаты,
  /// смены и печати. Сервер ничего не пишет; `total` ответа — ровно то число, которое он проведёт.
  static Map<String, dynamic> quoteBody(Cart cart, {String? clientId, String? promoCode}) {
    final b = buildBody(cart: cart, shiftId: '', method: PayMethod.cash, clientId: clientId, promoCode: promoCode);
    b
      ..remove('payment')
      ..remove('shift')
      ..remove('print_receipt');
    return b;
  }

  /// 2026-12-18 (аудит 18.12, волна 2; как PosQuoteService кассы): перед оплатой спрашиваем итог у сервера (pos/quote, признак `pos_quote`) и сверяем
  /// с итогом телефона. Не блокирует продажу: нет признака, нет связи, тайм-аут ([timeout], по умолчанию 3 с), любой отказ или странный ответ —
  /// [PosQuoteStatus.skipped] / [PosQuoteStatus.unavailable], причина — в журнал действий, оплата идёт как раньше. Расхождение — больше 0,01.
  Future<PosQuoteResult> quote(Cart cart, {String? clientId, String? promoCode, Duration timeout = const Duration(seconds: 3)}) async {
    final local = cart.total;
    if (cart.isEmpty || !ServerCapabilities.has(ServerCapabilities.posQuote)) return PosQuoteResult(PosQuoteStatus.skipped, local);
    if (api.link.value.offline) {
      Audit.log('sale', 'quote: нет связи — итог не сверен с сервером (телефон ${local.toStringAsFixed(2)})');
      return PosQuoteResult(PosQuoteStatus.unavailable, local);
    }
    final body = quoteBody(cart, clientId: clientId, promoCode: promoCode);
    final sig = jsonEncode(body);
    try {
      final resp = await api.post('api/main/pos/quote/', body: body, timeout: timeout).timeout(timeout);
      if (resp is! Map || resp['total'] == null) {
        Audit.log('error', 'quote: ответ без итога — итог не сверен');
        return PosQuoteResult(PosQuoteStatus.unavailable, local, sig: sig);
      }
      final map = resp.cast<String, dynamic>();
      final server = roundMoney(num0(map, 'total'));
      final names = _quoteNames(cart, body);
      final lines = <PosQuoteLine>[];
      if (map['lines'] is List) {
        final raw = map['lines'] as List;
        for (var i = 0; i < raw.length; i++) {
          final m = raw[i];
          if (m is! Map) continue;
          final row = m.cast<String, dynamic>();
          final idx = row['index'] is num ? (row['index'] as num).toInt() : i;
          final amount = row['amount'] != null ? num0(row, 'amount') : (row['line_total'] != null ? num0(row, 'line_total') : num0(row, 'total'));
          lines.add(PosQuoteLine(str(row, 'name') ?? (idx >= 0 && idx < names.length ? names[idx] : '—'), amount, num0(row, 'discount')));
        }
      }
      if (((server - local).abs() * 100).round() <= 1) return PosQuoteResult(PosQuoteStatus.match, local, serverTotal: server, lines: lines, sig: sig);
      Audit.log('sale', 'quote: итог сервера ${server.toStringAsFixed(2)} ≠ итог телефона ${local.toStringAsFixed(2)}');
      return PosQuoteResult(PosQuoteStatus.mismatch, local, serverTotal: server, lines: lines, sig: sig);
    } on TimeoutException {
      Audit.log('sale', 'quote: сервер не ответил за ${timeout.inSeconds} с — итог не сверен');
      return PosQuoteResult(PosQuoteStatus.unavailable, local, sig: sig);
    } on ApiException catch (e) {
      Audit.log(e.status == null ? 'sale' : 'error', 'quote: ${e.status ?? 'нет связи'} — итог не сверен: ${e.message}');
      return PosQuoteResult(PosQuoteStatus.unavailable, local, sig: sig);
    } catch (e) {
      Audit.log('error', 'quote: $e');
      return PosQuoteResult(PosQuoteStatus.unavailable, local, sig: sig);
    }
  }

  /// Названия позиций тела quote по порядку (для строк ответа без `name`).
  static List<String> _quoteNames(Cart cart, Map<String, dynamic> body) {
    final out = <String>[];
    for (final it in (body['items'] as List? ?? const [])) {
      if (it is! Map) continue;
      if (it['custom'] == true) {
        out.add('${it['name'] ?? '—'}');
        continue;
      }
      final line = cart.lines.where((l) => l.productId == '${it['product']}' && (it['variant'] == null || l.variantId == '${it['variant']}')).firstOrNull;
      out.add(line?.name ?? '—');
    }
    return out;
  }

  /// Провести чек. Без связи (или сервер не ответил) — в очередь с тем же ключом; отказ по существу — исключение.
  /// [requireOnline] — бонусы к списанию: без сервера их не списать, такую продажу в очередь не ставим (как долг).
  Future<CheckoutResult> checkout({
    required Cart cart,
    required String shiftId,
    required PayMethod method,
    double? received,
    Client? client,
    bool requireOnline = false,
    bool deferForget = false,
    String? promoCode,
    bool prepayCashless = false,
  }) {
    // 2026-12-13 (пакет Б): смешанная с нулевой частью (или частью больше итога) — не «смешанная»; на сервер такое не уходит и ключ не заводится.
    // Экран проверяет это раньше и сюда не доходит; это страховка денег.
    if (method == PayMethod.mixed && !MixedSplit.fromCash(cart.total, received ?? 0).valid) {
      return Future.error(StateError('mixed payment: обе части должны быть больше нуля'));
    }
    // 2026-10-22: оплаты — по одной: вторая ждёт исход первой и берёт её ключ, если исход неизвестен.
    // 2026-12-10: чек с купоном — только при связи (купон проверяет сервер, в очередь он не встаёт).
    final run = _lock.then(
      (_) => _checkout(
        cart: cart,
        shiftId: shiftId,
        method: method,
        received: received,
        client: client,
        requireOnline: requireOnline || (promoCode != null && promoCode.isNotEmpty),
        deferForget: deferForget,
        promoCode: promoCode,
        prepayCashless: prepayCashless,
      ),
    );
    _lock = run.then((_) {}, onError: (_) {});
    return run;
  }

  Future<void> _lock = Future.value();

  Future<CheckoutResult> _checkout({
    required Cart cart,
    required String shiftId,
    required PayMethod method,
    double? received,
    Client? client,
    bool requireOnline = false,
    bool deferForget = false,
    String? promoCode,
    bool prepayCashless = false,
  }) async {
    // 2026-11-01 (М-04): deferForget — ключ стирает вызывающий (forgetPendingKey) после очистки черновика чека.
    final plain = buildBody(cart: cart, shiftId: shiftId, method: method, received: received, clientId: client?.id, promoCode: promoCode, prepayCashless: prepayCashless);
    // 2026-10-29: тело, время продажи и касса — из запомненной попытки (повтор уходит ровно с теми же полями, что и первая отправка).
    final att = await _attempt(signatureOf(plain, method), plain);
    // при deferForget ключ получает отметку «проведено» (приёмка, Н-1): если стереть его не успели, он не достанется следующему такому же чеку
    Future<void> forgetDone() => deferForget ? _markDone(att.key) : _forgetKey();
    final key = att.key;
    final body = att.body;
    final session = api.session;
    final now = att.soldAt;
    final summary = cart.lines.take(3).map((l) => l.name).join(', ') + (cart.count > 3 ? '…' : '');
    final row = OutboxCompanion.insert(
      id: key,
      kind: 'sale',
      // 2026-10-22: в очереди — кто продал и на какой кассе (cashbox при досылке, привязка к аккаунту, К-6).
      body: jsonEncode(OutboxMeta.attach(body, owner: OutboxMeta.ownerOf(session), cashboxId: att.cashbox, at: now, packs: _packFactors(cart))),
      createdAt: now,
      total: Value(cart.total),
      summary: Value(summary),
      paymentMethod: Value(method.api),
      shiftId: Value(shiftId),
      display: Value(
        jsonEncode([
          for (final l in cart.lines) [l.name, l.qty, l.price, l.total],
        ]),
      ),
    );

    // 2026-10-27 (ревью М-6): остаток товаров со штуками из упаковки ДО продажи (сервер, иначе телефон) — для сверки после неё
    final before = await _packStockBefore(cart);
    Map<String, dynamic> resp;
    try {
      // 2026-10-29: помечаем «уже отправлялось» ДО запроса — 409 price_changed на повтор не доказывает «не проведено».
      await _saveAttempt(att, sent: true);
      resp = await _send(withSale(body, now, att.cashbox), key, strict: true);
    } on ApiException catch (e) {
      // 2026-10-29 (аудит мобилки, п. 8): строгая проверка цены — сервер ничего не создал; верим только первой отправке ключа.
      if (e.status == 409 && !att.sentBefore && isPriceChanged(e.payload)) {
        await _forgetKey();
        throw PriceChangedException(e.message, changes: parseMismatch(e.payload, cart));
      }
      // 2026-10-29 (аудит мобилки, п. 1): 409 idempotency_conflict — продажа с этим ключом уже проведена: «проведено, сверить».
      // 2026-12-10 (скидочные купоны): сервер отказал по купону (уже использован на другой кассе, истёк, чужой клиент…) — продажа НЕ проведена:
      // ключ забывается, экран снимает купон и объясняет причину. Раньше 409 считался «временным» и превращался в «исход неизвестен».
      final couponReason = e.couponReason;
      if (couponReason != null && (e.status == 400 || e.status == 404 || e.status == 409 || e.status == 422)) {
        await _forgetKey();
        throw CouponRejectedException(e.message, couponReason, status: e.status, payload: e.payload);
      }
      if (e.status == 409 && isKeyConflict(e.payload)) {
        await forgetDone();
        await db.enqueue(row);
        await db.markSent(key);
        await _applyStock(cart);
        return CheckoutResult(queued: false, key: key, total: cart.total, reconcile: true);
      }
      if (!e.isTransient) {
        await _forgetKey();
        // 2026-11-05 (сервер ceba67c): тот же товар в чеке по разной цене/единице склеить нельзя — понятный текст вместо сырого ответа
        if (e.status == 400 && isDuplicateLine(e.payload)) throw ApiException(ApiText.saleDuplicateLine, status: 400, payload: e.payload);
        rethrow;
      }
      // Долг без сервера не оформляется: нужна сделка клиента (как у кассы). Ключ остаётся — повтор той же оплаты безопасен.
      if (method == PayMethod.debt || requireOnline) throw CheckoutUnknownException(e.message, debt: method == PayMethod.debt);
      await db.enqueue(row);
      await _applyStock(cart);
      await forgetDone();
      return CheckoutResult(queued: true, key: key, total: cart.total);
    }
    // Сервер ответил — продажа проведена. Ключ забываем (при deferForget — после очистки черновика): сбой или падение ниже
    // не должны вести к новой продаже.
    await forgetDone();
    await db.enqueue(row);
    await db.markSent(key, serverId: str(resp, 'id'), serverNumber: str(resp, 'number'));
    await _applyStock(cart);
    final warnings = before.isEmpty ? const <PackStockMismatch>[] : await verifyPackStock(cart, before);
    final serverWarnings = noteWarnings(resp, number: str(resp, 'number'));
    return CheckoutResult(
      linesMerged: serverWarnings.any((w) => w.code == 'lines_merged'),
      queued: false,
      key: key,
      number: str(resp, 'number'),
      total: num0(resp, 'total') > 0 ? num0(resp, 'total') : cart.total,
      receiptUrl: eReceiptUrl(resp),
      response: resp,
      stockWarnings: warnings,
    );
  }

  /// 2026-10-27 (ревью М-6): остатки до продажи у товаров, которые продаются штукой из упаковки (id → остаток в упаковках):
  /// свежий с сервера (до 3 с), иначе остаток телефона. Без таких строк — пусто, ничего не запрашивается.
  Future<Map<String, double>> _packStockBefore(Cart cart) async {
    final out = <String, double>{};
    try {
      for (final l in cart.lines) {
        if (l.custom || l.salePackageId == null || out.containsKey(l.productId)) continue;
        try {
          const t = Duration(seconds: 3);
          final m = (await api.get('api/main/products/${l.productId}/', timeout: t).timeout(t)) as Map;
          out[l.productId] = num0(m.cast<String, dynamic>(), 'quantity');
          continue;
        } catch (e) {
          Audit.log('error', 'sales: _packStockBefore: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
          // сервер не ответил — берём остаток телефона
        }
        final p = await db.productById(l.productId);
        if (p != null) out[l.productId] = p.quantity;
      }
    } catch (e) {
      Audit.log('error', 'sales: _packStockBefore: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      // без остатка сверять нечего
    }
    return out;
  }

  /// 2026-10-27 (ревью М-6): продажа штуки из упаковки — путь, который касса сама ещё не использует. Если сервер не знает
  /// `sale_package_id`, он спишет упаковки как штуки (3 сигареты → 3 пачки). После продажи сверяем остаток товара на сервере с
  /// ожидаемым (остаток телефона до продажи минус доля упаковки); расхождение — в журнал и жёлтую плашку. Сверка не держит
  /// оплату дольше нескольких секунд; нет связи — молча пропускается. Параллельная продажа того же товара на другой кассе
  /// даст ложное предупреждение — это только подсказка, на деньги не влияет.
  Future<List<PackStockMismatch>> verifyPackStock(Cart cart, Map<String, double> before, {Duration timeout = const Duration(seconds: 4)}) async {
    final out = <PackStockMismatch>[];
    final sold = <String, double>{};
    final names = <String, String>{};
    for (final l in cart.lines) {
      if (l.custom || l.salePackageId == null) continue;
      sold[l.productId] = (sold[l.productId] ?? 0) + l.stockQty;
      names[l.productId] = l.name;
    }
    for (final e in sold.entries) {
      final was = before[e.key];
      if (was == null) continue;
      try {
        final m = (await api.get('api/main/products/${e.key}/', timeout: timeout).timeout(timeout)) as Map;
        final actual = num0(m.cast<String, dynamic>(), 'quantity');
        final expected = was - e.value;
        if ((actual - expected).abs() > 0.011) {
          out.add(PackStockMismatch(e.key, names[e.key] ?? '', expected, actual));
          Audit.log('sale', 'Остаток после штуки из упаковки не сошёлся: ${names[e.key]} · ожидали ${expected.toStringAsFixed(3)}, сервер ${actual.toStringAsFixed(3)}');
        }
      } catch (e) {
        Audit.log('error', 'sales: verifyPackStock: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
        // нет связи или ответ не того вида — сверку пропускаем
      }
    }
    return out;
  }

  /// 2026-10-29: тело для сервера = тело попытки + время продажи и касса (то же делает досылка, [replayBody]).
  static Map<String, dynamic> withSale(Map<String, dynamic> body, DateTime soldAt, String? cashbox) => {
    ...body,
    'sold_at': isoWithOffset(soldAt),
    if (cashbox != null && cashbox.isNotEmpty) 'cashbox': cashbox,
  };

  /// [strict] — онлайн-оплата: заголовок X-NurMarket-Strict-Price: 1, сервер не проведёт чек с устаревшей ценой (409 price_changed).
  /// Сервер без этой проверки заголовок не знает. Досылка из очереди строгой не бывает: покупатель уже заплатил.
  Future<Map<String, dynamic>> _send(Map<String, dynamic> body, String key, {Duration timeout = const Duration(seconds: 15), bool strict = false}) async {
    final resp = await api.post(
      'api/main/pos/checkout/',
      body: body,
      headers: {'Idempotency-Key': key, if (strict) 'X-NurMarket-Strict-Price': '1'},
      timeout: timeout,
    );
    // Ответ не того вида — исход неизвестен (как обрыв): повтор тем же ключом.
    if (resp is! Map) throw ApiException(ApiText.serverError(502), status: 502);
    return resp.cast<String, dynamic>();
  }

  /// 2026-11-06 (аудит №5, М7-06; ответ Умара п. 4): чек из очереди, который сервер отклонил 400 `duplicate_line` (один товар в нескольких строках
  /// по РАЗНЫМ ценам). Строки такого товара сводятся в одну: количество — сумма, цена — наибольшая из них, а разница до суммы покупателя — скидка
  /// строки (итог чека не меняется: деньги взяты по тем ценам, что были на экране). Возвращает новое тело записи очереди (служебные поля на месте)
  /// или null, если разных цен у одного товара нет (сводить нечего).
  static String? mergeDuplicateLines(String rawBody) {
    try {
      final raw = (jsonDecode(rawBody) as Map).cast<String, dynamic>();
      final items = (raw['items'] as List).map((e) => (e as Map).cast<String, dynamic>()).toList();
      final groups = <String, List<int>>{};
      for (var i = 0; i < items.length; i++) {
        final it = items[i];
        if (it['custom'] == true || it['product'] == null) continue;
        (groups['${it['product']}|${it['variant'] ?? ''}|${it['sale_package_id'] ?? ''}'] ??= []).add(i);
      }
      final drop = <int>{};
      var changed = false;
      for (final idx in groups.values) {
        if (idx.length < 2) continue;
        final prices = {for (final i in idx) (double.tryParse('${items[i]['price']}') ?? 0).toStringAsFixed(2)};
        if (prices.length < 2) continue; // одинаковые цены сервер склеивает сам (lines_merged)
        var best = idx.first;
        var qty = 0.0, paid = 0.0;
        for (final i in idx) {
          final q = double.tryParse('${items[i]['qty']}') ?? 0;
          final pr = double.tryParse('${items[i]['price']}') ?? 0;
          qty += q;
          paid += q * pr - (double.tryParse('${items[i]['discount'] ?? '0'}') ?? 0);
          if (pr > (double.tryParse('${items[best]['price']}') ?? 0)) best = i;
        }
        final bestPrice = double.tryParse('${items[best]['price']}') ?? 0;
        final discount = qty * bestPrice - paid;
        final merged = Map<String, dynamic>.from(items[best]);
        final weighed = idx.any((i) => '${items[i]['qty']}'.contains('.'));
        merged['qty'] = qty.toStringAsFixed(weighed ? 3 : 0);
        merged.remove('discount');
        if (discount > 0.004) merged['discount'] = discount.toStringAsFixed(2);
        items[idx.first] = merged;
        drop.addAll(idx.skip(1));
        changed = true;
      }
      if (!changed) return null;
      raw['items'] = [for (var i = 0; i < items.length; i++) if (!drop.contains(i)) items[i]];
      return jsonEncode(raw);
    } catch (e) {
      Audit.log('error', 'sales: mergeDuplicateLines: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      return null;
    }
  }

  /// Досылка чека из очереди тем же ключом (SyncService). 2026-10-22 (мобилка, деньги): как SyncService.QuickReplay кассы —
  /// время продажи (sold_at) и касса: сервер относит чек к смене этой кассы, открытой в момент продажи, даже если она
  /// уже закрыта (раньше чек, досланный после закрытия смены, отклонялся — деньги взяты, продажи нет). Досылка — 45 с.
  Future<Map<String, dynamic>> replay(OutboxData row) => _send(replayBody(row), row.id, timeout: const Duration(seconds: 45));

  static Map<String, dynamic> replayBody(OutboxData row) {
    final raw = (jsonDecode(row.body) as Map).cast<String, dynamic>();
    final meta = OutboxMeta.read(row.body);
    final cashbox = meta?['cashbox'];
    return withSale(OutboxMeta.strip(raw), row.createdAt, cashbox is String ? cashbox : null);
  }

  /// «2026-10-22T14:05:00+06:00» — как у кассы (yyyy-MM-ddTHH:mm:sszzz).
  static String isoWithOffset(DateTime t) {
    final l = t.toLocal();
    String two(int v) => v.toString().padLeft(2, '0');
    final off = l.timeZoneOffset;
    final m = off.inMinutes.abs();
    return '${l.year}-${two(l.month)}-${two(l.day)}T${two(l.hour)}:${two(l.minute)}:${two(l.second)}${off.isNegative ? '-' : '+'}${two(m ~/ 60)}:${two(m % 60)}';
  }

  /// 2026-10-22 (мобилка, деньги): срок долга «Вернуть до» — как DebtDueDateSync кассы. pos/checkout/ срок не принимает
  /// (сервер ставит 30 дней), поэтому после продажи меняем сделку долга: один платёж к дате. false — срок не записан
  /// (продажа уже проведена, срок можно поправить на сайте).
  Future<bool> setDebtDue({required String clientId, required String saleId, required DateTime due}) async {
    final d = '${due.year}-${due.month.toString().padLeft(2, '0')}-${due.day.toString().padLeft(2, '0')}';
    final body = {'first_due_date': d, 'debt_days': 1, 'interval_days': 1, 'debt_months': null};
    try {
      for (var attempt = 1; attempt <= 3; attempt++) {
        final rows = asList(await api.get('api/main/clients/$clientId/deals/', timeout: const Duration(seconds: 20)));
        for (final deal in rows) {
          if (str(deal, 'sale') != saleId && str(deal, 'sale_id') != saleId) continue;
          final dealId = str(deal, 'id');
          if (dealId == null) continue;
          // 2026-11-11 (сводка Умара): виртуальная строка старого долгового чека («sale:<uuid>», is_check_debt) — не сделка, PATCH ей не шлём
          if (isCheckDebtRow(deal)) continue;
          await api.patch('api/main/clients/$clientId/deals/$dealId/', body: body);
          return true;
        }
        if (attempt < 3) await Future.delayed(Duration(seconds: 2 * attempt));
      }
    } catch (e) {
      Audit.log('error', 'sales: setDebtDue: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      // срок не записан — подсказка кассиру
    }
    return false;
  }

  // ------------------------------------------------------------------ бонусы клиента

  /// 2026-11-01 (аудит 10 из 10, М-05): списание/начисление бонусов — отдельный запрос ПОСЛЕ продажи. Раньше без ключа и без повтора:
  /// оборвался — скидка выдана, баланс не уменьшен. Теперь запрос идёт с ключом `bonus-<продажа>-<redeem|earn>`, а при сбое связи/сервера
  /// встаёт в очередь (kind 'bonus') и досылается тем же ключом. Отказ по существу (4xx) — исключение.
  /// Поддерживает ли сервер Idempotency-Key на clients/{id}/bonus/ — вопрос Умару; без этого повтор после обрыва ответа может задвоиться.
  /// 2026-11-01 (приёмка, Н-6): запись в очередь — ДО отправки ([queueBonus]) и до стирания ключа продажи, чтобы падение приложения
  /// не оставило скидку выданной, а баланс клиента нетронутым. Отправка — [sendQueuedBonus].
  Future<String> queueBonus({required String clientId, required double delta, required String reason, String? saleId, required String keyRef, String? afterSale}) async {
    final key = 'bonus-$keyRef-$reason';
    final body = <String, dynamic>{
      'client': clientId,
      'delta': double.parse(delta.toStringAsFixed(2)),
      'reason': reason,
      if (saleId != null && saleId.isNotEmpty) 'sale': saleId,
      // 2026-11-02 (М2-06): бонус офлайн-продажи уходит только после неё (id записи очереди с чеком), с id продажи с сервера
      'after': ?afterSale,
    };
    await db.enqueue(
      OutboxCompanion.insert(
        id: key,
        kind: 'bonus',
        body: jsonEncode(OutboxMeta.attach(body, owner: OutboxMeta.ownerOf(api.session), cashboxId: api.session?.cashboxId)),
        createdAt: DateTime.now(),
        summary: Value('${delta > 0 ? '+' : ''}${delta.toStringAsFixed(2)}'),
      ),
    );
    return key;
  }

  /// Отправить бонус, уже записанный [queueBonus]. true — применён, false — остался в очереди (связь, 5xx; уйдёт сам).
  /// Отказ по существу: запись уходит в «Не принято», исключение пробрасывается.
  Future<bool> sendQueuedBonus(String key) async {
    final row = await (db.select(db.outbox)..where((o) => o.id.equals(key))).getSingleOrNull();
    if (row == null || row.status == 'sent') return true;
    if (row.status != 'pending') return false;
    try {
      await replayBonus(row);
      return true;
    } on ApiException catch (e) {
      if (e.isTransient) return false;
      await db.markAttempt(key, e.message, failed: true);
      rethrow;
    }
  }

  Future<void> _sendBonus(Map<String, dynamic> body, String key, {Duration timeout = const Duration(seconds: 15)}) => api.post(
    'api/main/clients/${body['client']}/bonus/',
    body: {'delta': body['delta'], 'reason': body['reason'], if (body['sale'] != null) 'sale': body['sale']},
    headers: {'Idempotency-Key': key},
    timeout: timeout,
  );

  /// Досылка бонусов из очереди (SyncService) тем же ключом.
  Future<void> replayBonus(OutboxData row) async {
    final body = OutboxMeta.strip((jsonDecode(row.body) as Map).cast<String, dynamic>());
    final after = body['after'];
    if (after is String && after.isNotEmpty) {
      final sale = await (db.select(db.outbox)..where((o) => o.id.equals(after))).getSingleOrNull();
      if (sale == null || sale.status == OutboxMeta.dropped) {
        // чек снят — бонус по нему не начисляется
        await (db.update(db.outbox)..where((o) => o.id.equals(row.id))).write(const OutboxCompanion(status: Value(OutboxMeta.dropped)));
        return;
      }
      if (sale.status != 'sent') return; // чек ещё не принят сервером — бонус ждёт (запись остаётся в очереди)
      if (sale.serverId != null && sale.serverId!.isNotEmpty) body['sale'] = sale.serverId;
    }
    await _sendBonus(body, row.id, timeout: const Duration(seconds: 30));
    await db.markSent(row.id);
  }

  /// 2026-10-27 (М4): {sale_package_id: штук в упаковке} по штукам из упаковки чека — для остатка телефона при снятии и пересчёте
  /// очереди (остаток товара хранится в упаковках). null — таких строк нет, тело очереди прежнее.
  static Map<String, double>? _packFactors(Cart cart) {
    final m = <String, double>{for (final l in cart.lines) if (l.salePackageId != null && l.perPack > 1) l.salePackageId!: l.perPack};
    return m.isEmpty ? null : m;
  }

  Future<void> _applyStock(Cart cart) async {
    for (final l in cart.lines) {
      // 2026-10-27 (М4): штука из упаковки списывает долю упаковки (stockQty = qty / штук в упаковке); у остальных строк = qty
      if (!l.custom) await db.adjustStock(l.productId, -l.stockQty);
      // 2026-10-31 (одежда): и остаток размера — сразу, в том числе когда чек ушёл в очередь без связи
      if (!l.custom && l.variantId != null) await db.adjustVariantStock(l.variantId!, -l.qty);
    }
  }

  // ------------------------------------------------------------------ чеки

  /// Продажи с сервера: api/main/pos/sales/?page=N, по 80, новые первыми.
  Future<List<Map<String, dynamic>>> sales({int page = 1}) async => asList(await api.get('api/main/pos/sales/', query: {'page': page}));

  Future<Map<String, dynamic>> sale(String id) async => ((await api.get('api/main/pos/sales/$id/')) as Map).cast<String, dynamic>();

  /// 2026-11-26: сервер ответил 404/405 на share-link (старый сервер без красивого чека) — до перезапуска больше не спрашиваем, как касса.
  static bool serverLacksShareLink = false;

  /// 2026-11-26: ссылка на страницу чека (https://app.nurcrm.kg/r/{token}): POST pos/sales/{id}/share-link/ создаёт или возвращает ту же
  /// (повтор безопасен). Любой сбой (нет связи, 404/405, ответ без url) — null: чек остаётся без QR, продажа не страдает.
  Future<String?> shareLink(String saleId, {Duration timeout = const Duration(seconds: 6)}) async {
    if (serverLacksShareLink || saleId.isEmpty) return null;
    try {
      final data = await api.post('api/main/pos/sales/$saleId/share-link/', body: const <String, dynamic>{}, timeout: timeout);
      return data is Map ? shareUrlOk(str(data.cast<String, dynamic>(), 'url') ?? str(data.cast<String, dynamic>(), 'share_url')) : null;
    } on ApiException catch (e) {
      if (e.status == 404 || e.status == 405) serverLacksShareLink = true;
      return null;
    } catch (e) {
      Audit.log('error', 'sales: shareLink: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      return null;
    }
  }

  /// Чек с ссылкой: берёт из чека, иначе запрашивает у сервера ([shareLink]); офлайн-чек и чек без id продажи — как есть.
  Future<Receipt> withShareLink(Receipt r) async {
    if (r.eReceiptUrl != null || r.offline || (r.saleId ?? '').isEmpty) return r;
    final url = await shareLink(r.saleId!);
    return url == null ? r : r.withEReceiptUrl(url);
  }

  /// Текст чека для отправки покупателю: GET pos/sales/{id}/receipt/.
  Future<String?> receiptText(String id) async {
    final data = await api.get('api/main/pos/sales/$id/receipt/');
    if (data is String) return data;
    if (data is Map) return (data['text'] ?? data['receipt'] ?? data['content'])?.toString();
    return null;
  }

  // ------------------------------------------------------------------ клиенты (продажа в долг)

  Future<List<Client>> clients(String search) async {
    final rows = await getAllPages(
      api,
      'api/main/clients/',
      query: {if (search.trim().isNotEmpty) 'search': search.trim()},
      maxPages: search.trim().isEmpty ? 30 : 2,
    );
    return rows
        .where((m) => !const {'supplier', 'suppliers'}.contains(str(m, 'type')))
        .map(
          (m) => Client(
            str(m, 'id') ?? '',
            str(m, 'full_name') ?? str(m, 'name') ?? str(m, 'llc') ?? str(m, 'phone') ?? '',
            str(m, 'phone') ?? '',
            company: str(m, 'llc') ?? '',
            inn: str(m, 'inn') ?? '',
          ),
        )
        .where((c) => c.id.isNotEmpty)
        .toList();
  }

  /// 2026-10-21: КП и счёт — новый клиент сразу с компанией (llc) и ИНН, те же поля, что у поставщика на кассе.
  Future<Client> createClient(String name, String phone, {String company = '', String inn = ''}) async {
    final body = {
      'full_name': name.trim(),
      'phone': phone.trim(),
      'type': 'client',
      if (company.trim().isNotEmpty) 'llc': company.trim(),
      if (inn.trim().isNotEmpty) 'inn': inn.trim(),
    };
    final m = ((await api.post('api/main/clients/', body: body)) as Map).cast<String, dynamic>();
    return Client(
      str(m, 'id') ?? '',
      str(m, 'full_name') ?? name.trim(),
      str(m, 'phone') ?? phone.trim(),
      company: str(m, 'llc') ?? company.trim(),
      inn: str(m, 'inn') ?? inn.trim(),
    );
  }
}

/// 2026-10-29: запомненная попытка оплаты (см. [SalesRepository.signatureOf]).
class _Attempt {
  final String key;
  final Map<String, dynamic> body;
  final DateTime soldAt;
  final String? cashbox;
  final bool sentBefore;
  final String signature;
  final DateTime at;
  _Attempt(this.key, this.body, this.soldAt, this.cashbox, this.sentBefore, this.signature, this.at);
}
