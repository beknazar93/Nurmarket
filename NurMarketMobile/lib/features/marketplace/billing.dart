import 'dart:convert';
import 'dart:typed_data';

import '../../core/api/api_client.dart';
import '../../core/util/audit.dart';

// 2026-12-11 (аудит 11.12, функциональность): оплата подписки на срок 1 / 3 / 6 / 12 месяцев со счётом ELQR — те же вызовы и разбор, что у кассы
// (BillingApi / BillingModels): GET users/billing/config/ (plans[].prices {"1","3","6","12"} — готовая цена срока со скидкой БЕЗ комиссии банка,
// period_discounts, gift_months, bank_fee), POST users/billing/invoices/ {months, plan_code} с Idempotency-Key, опрос GET …/invoices/{id}/ раз в 3 с.
// Своих цен и скидок нет: суммы — только то, что прислал сервер. Старый сервер без prices — один месяц по цене тарифа.

String? _str(Object? v) {
  final t = v is String ? v : (v is num ? '$v' : null);
  return t == null || t.trim().isEmpty ? null : t.trim();
}

double? _dec(Object? v) => v is num ? v.toDouble() : double.tryParse((_str(v) ?? '').replaceAll(',', '.'));

int? _int(Object? v) => v is num ? v.toInt() : int.tryParse(_str(v) ?? '');

/// {"1":3600,"3":"10260.00"} → {1: 3600, 3: 10260}; нет объекта или пар — null.
Map<int, double>? _priceMap(Object? v) {
  if (v is! Map) return null;
  final r = <int, double>{};
  v.forEach((k, x) {
    final n = int.tryParse('$k');
    final d = _dec(x);
    if (n != null && n > 0 && d != null) r[n] = d;
  });
  return r.isEmpty ? null : r;
}

/// Название тарифа: строка или {ru, ky, en, tr, uz}.
String? _planName(Object? v, String lang) {
  if (v is String) return _str(v);
  if (v is Map) return _str(v[lang]) ?? _str(v['ru']) ?? _str(v['en']);
  return null;
}

/// 2026-12-11 (живая проверка): сервер в billing/config не присылает название тарифа — чипы показывали коды mini/start/standard.
/// Запасные названия на 5 языках по коду (как в Маркетплейсе); неизвестный код — как есть.
const _planNames = <String, Map<String, String>>{
  'mini': {'ru': 'Мини', 'ky': 'Мини', 'en': 'Mini', 'tr': 'Mini', 'uz': 'Mini'},
  'start': {'ru': 'Старт', 'ky': 'Старт', 'en': 'Start', 'tr': 'Başlangıç', 'uz': 'Start'},
  'standard': {'ru': 'Стандарт', 'ky': 'Стандарт', 'en': 'Standard', 'tr': 'Standart', 'uz': 'Standart'},
};

String planFallbackName(String code, String lang) {
  final m = _planNames[code.trim().toLowerCase()];
  return m == null ? code : (m[lang] ?? m['ru'] ?? code);
}

enum BillingStatus { pending, processing, paid, expired, cancelled, error, unknown }

BillingStatus parseBillingStatus(String? raw) => switch ((raw ?? '').trim().toLowerCase()) {
  'pending' || 'created' || 'new' => BillingStatus.pending,
  'processing' => BillingStatus.processing,
  'paid' || 'success' => BillingStatus.paid,
  'expired' => BillingStatus.expired,
  'cancelled' || 'canceled' => BillingStatus.cancelled,
  'error' || 'failed' => BillingStatus.error,
  _ => BillingStatus.unknown,
};

class BillingPlanOption {
  final String code;
  final String? name;
  final double priceMonth;

  /// Цена срока со скидкой, без комиссии банка; null — сервер prices не прислал.
  final Map<int, double>? prices;
  const BillingPlanOption(this.code, this.name, this.priceMonth, [this.prices]);
}

class BillingConfig {
  final bool available;
  final String mode;
  final double bankFee;
  final List<int> months;
  final String? currentPlan;
  final DateTime? validUntil;
  final List<BillingPlanOption> plans;
  final int qrTtlSeconds;
  final Map<int, double>? periodDiscounts;
  final Map<int, int>? giftMonths;
  const BillingConfig({
    this.available = false,
    this.mode = 'live',
    this.bankFee = 30,
    this.months = const [1, 3, 6, 12],
    this.currentPlan,
    this.validUntil,
    this.plans = const [],
    this.qrTtlSeconds = 1200,
    this.periodDiscounts,
    this.giftMonths,
  });

  bool get hasTermPrices => plans.any((p) => p.prices != null && p.prices!.isNotEmpty);

  BillingPlanOption? plan(String? code) => plans.where((p) => p.code.toLowerCase() == (code ?? '').toLowerCase()).firstOrNull;

  /// Сроки, которые можно выбрать: с ценой от сервера; без prices — только 1 месяц.
  List<int> termsFor(String? planCode) {
    final p = plan(planCode);
    final prices = p?.prices;
    if (!hasTermPrices || prices == null || prices.isEmpty) return const [1];
    final t = months.where(prices.containsKey).toList();
    return t.isEmpty ? const [1] : t;
  }

  /// Цена срока БЕЗ комиссии банка; null — цены нет.
  double? termPrice(String? planCode, int months) {
    final p = plan(planCode);
    if (p == null) return null;
    final x = p.prices?[months];
    if (x != null) return x;
    return months == 1 && p.priceMonth > 0 ? p.priceMonth : null;
  }

  double discountPercent(int months) => periodDiscounts?[months] ?? 0;
  int giftFor(int months) => giftMonths?[months] ?? 0;
  bool get isTest => mode.toLowerCase() == 'test';

  static BillingConfig parse(Object? root, {String lang = 'ru'}) {
    if (root is! Map) return const BillingConfig();
    final months = <int>{
      if (root['months'] is List)
        for (final x in root['months'] as List)
          if (_int(x) != null && _int(x)! > 0) _int(x)!,
    }.toList()..sort();
    final plans = <BillingPlanOption>[
      if (root['plans'] is List)
        for (final e in root['plans'] as List)
          if (e is Map && _str(e['code']) != null)
            BillingPlanOption(_str(e['code'])!, _planName(e['name'] ?? e['plan_name'], lang) ?? planFallbackName(_str(e['code'])!, lang), _dec(e['price_month']) ?? _dec(e['price']) ?? 0, _priceMap(e['prices'])),
    ];
    final cp = root['current_plan'];
    final current = cp is String ? _str(cp) : (cp is Map ? _str(cp['code']) : null);
    final gifts = _priceMap(root['gift_months']);
    return BillingConfig(
      available: root['available'] == true,
      mode: (_str(root['mode']) ?? 'live').toLowerCase(),
      bankFee: _dec(root['bank_fee']) ?? 30,
      months: months.isEmpty ? const [1, 3, 6, 12] : months,
      currentPlan: current,
      validUntil: DateTime.tryParse(_str(root['valid_until']) ?? '')?.toLocal(),
      plans: plans,
      qrTtlSeconds: _int(root['qr_ttl_seconds']) ?? 1200,
      periodDiscounts: _priceMap(root['period_discounts']),
      giftMonths: gifts == null ? null : {for (final e in gifts.entries) e.key: e.value.toInt()},
    );
  }
}

class BillingLine {
  final String title;
  final double amount;
  const BillingLine(this.title, this.amount);
}

class BillingInvoice {
  final String id;
  final BillingStatus status;
  final int months;
  final int? extendMonths;
  final double amount;
  final double? bankFee;
  final List<BillingLine> lines;
  final String? qrImage;
  final String? qrLink;
  final DateTime? expiresAt;
  final DateTime? validUntil;
  final String? error;

  /// 2026-12-13 (оплата модулей): вид счёта — 'modules' у счёта платного модуля, у счёта подписки пусто или 'subscription'; modules — коды модулей счёта; notice — условия сервера.
  final String? kind;
  final List<String> modules;
  final String? notice;
  const BillingInvoice({
    required this.id,
    required this.status,
    this.months = 0,
    this.extendMonths,
    this.amount = 0,
    this.bankFee,
    this.lines = const [],
    this.qrImage,
    this.qrLink,
    this.expiresAt,
    this.validUntil,
    this.error,
    this.kind,
    this.modules = const [],
    this.notice,
  });

  /// Счёт платного модуля (а не подписки).
  bool get isModules => (kind ?? '').toLowerCase() == 'modules';

  bool get isFinal => status == BillingStatus.paid || status == BillingStatus.expired || status == BillingStatus.cancelled || status == BillingStatus.error;

  BillingInvoice copyWith({BillingStatus? status, String? qrImage, String? qrLink}) => BillingInvoice(
    id: id,
    status: status ?? this.status,
    months: months,
    extendMonths: extendMonths,
    amount: amount,
    bankFee: bankFee,
    lines: lines,
    qrImage: qrImage ?? this.qrImage,
    qrLink: qrLink ?? this.qrLink,
    expiresAt: expiresAt,
    validUntil: validUntil,
    error: error,
    kind: kind,
    modules: modules,
    notice: notice,
  );

  /// Картинка QR из base64 (допускается префикс «data:image/png;base64,»); не base64 — null.
  Uint8List? get qrBytes {
    final s = (qrImage ?? '').trim();
    if (s.isEmpty) return null;
    final i = s.indexOf(',');
    final body = s.startsWith('data:') && i > 0 ? s.substring(i + 1) : s;
    try {
      return base64Decode(body);
    } catch (e) {
      Audit.log('error', 'billing: qrBytes: QR не base64: $e'); // 2026-12-11 (аудит раунда 4, О-1)
      return null;
    }
  }

  static BillingInvoice parse(Object? root) {
    final m = root is Map ? root : const {};
    final lines = <BillingLine>[
      if (m['lines'] is List)
        for (final e in m['lines'] as List)
          if (e is Map && (_str(e['title']) ?? _str(e['name']) ?? _str(e['label'])) != null)
            BillingLine((_str(e['title']) ?? _str(e['name']) ?? _str(e['label']))!, _dec(e['amount']) ?? 0),
    ];
    return BillingInvoice(
      id: _str(m['invoice_id']) ?? _str(m['id']) ?? '',
      status: parseBillingStatus(_str(m['status'])),
      months: _int(m['months']) ?? 0,
      extendMonths: _int(m['extend_months']),
      amount: _dec(m['amount']) ?? 0,
      bankFee: _dec(m['bank_fee']),
      lines: lines,
      qrImage: _str(m['qr_image']),
      qrLink: _str(m['qr_link']),
      expiresAt: DateTime.tryParse(_str(m['expires_at']) ?? '')?.toLocal(),
      validUntil: DateTime.tryParse(_str(m['valid_until']) ?? '')?.toLocal(),
      error: _str(m['error']),
      kind: _str(m['kind']),
      modules: [
        if (m['modules'] is List)
          for (final x in m['modules'] as List)
            if (_str(x) != null) _str(x)!,
      ],
      notice: _str(m['notice']),
    );
  }
}

/// 2026-12-13 (оплата модулей): расчёт сервера по платному модулю — `POST billing/invoices/ {kind:modules, modules:[…], preview:true}`.
/// Суммы и срок — только от сервера (days, until, subtotal, bank_fee, amount, lines[], notice); у строки название — строка или {ru, ky, …}.
class ModuleQuote {
  final int days;
  final DateTime? until;
  final double subtotal;
  final double bankFee;
  final double amount;
  final List<BillingLine> lines;
  final String? notice;
  const ModuleQuote({this.days = 0, this.until, this.subtotal = 0, this.bankFee = 0, this.amount = 0, this.lines = const [], this.notice});

  static String? _loc(Object? v, String lang) => v is Map ? (_str(v[lang]) ?? _str(v['ru']) ?? _str(v['en'])) : _str(v);

  static ModuleQuote parse(Object? root, {String lang = 'ru'}) {
    final m = root is Map ? root : const {};
    final lines = <BillingLine>[
      if (m['lines'] is List)
        for (final e in m['lines'] as List)
          if (e is Map && (_loc(e['title'], lang) ?? _loc(e['name'], lang) ?? _loc(e['label'], lang)) != null)
            BillingLine((_loc(e['title'], lang) ?? _loc(e['name'], lang) ?? _loc(e['label'], lang))!, _dec(e['amount']) ?? 0),
    ];
    final amount = _dec(m['amount']) ?? 0;
    return ModuleQuote(
      days: _int(m['days']) ?? 0,
      until: DateTime.tryParse(_str(m['until']) ?? ''),
      subtotal: _dec(m['subtotal']) ?? 0,
      bankFee: _dec(m['bank_fee']) ?? 0,
      amount: amount,
      lines: lines,
      notice: _loc(m['notice'], lang),
    );
  }
}

/// Коды ошибок оплаты подписки (users/billing): billing_unavailable, invalid, plan_unknown, too_many_invoices, bank_unavailable, invoice_final.
enum BillingError { unavailable, invalidTerm, planUnknown, tooMany, bankUnavailable, invoiceFinal, noRights, other }

BillingError classifyBilling(Object e) {
  if (e is! ApiException) return BillingError.other;
  switch (e.code) {
    case 'billing_unavailable':
      return BillingError.unavailable;
    case 'invalid':
      return BillingError.invalidTerm;
    case 'plan_unknown':
      return BillingError.planUnknown;
    case 'too_many_invoices':
      return BillingError.tooMany;
    case 'bank_unavailable':
      return BillingError.bankUnavailable;
    case 'invoice_final':
      return BillingError.invoiceFinal;
  }
  return switch (e.status) {
    403 => BillingError.noRights,
    429 => BillingError.tooMany,
    502 => BillingError.bankUnavailable,
    _ => BillingError.other,
  };
}

/// Клиент оплаты подписки магазином. Права — владелец и администратор (проверяет и сервер).
class BillingRepository {
  final ApiClient _api;
  BillingRepository(this._api);

  static const root = 'api/users/billing/';
  static const _createTimeout = Duration(seconds: 40); // сервер ходит в банк за QR
  static const _timeout = Duration(seconds: 20);

  Future<BillingConfig> config({String lang = 'ru'}) async => BillingConfig.parse(await _api.get('${root}config/', timeout: _timeout), lang: lang);

  /// Счёт: один ключ на попытку — повтор с тем же ключом сервер отдаёт тем же счётом (счёт не задваивается).
  Future<BillingInvoice> createInvoice(int months, String? planCode, String idempotencyKey) async {
    final data = await _api.post(
      '${root}invoices/',
      body: {'months': months, if (planCode != null && planCode.trim().isNotEmpty) 'plan_code': planCode.trim()},
      headers: {'Idempotency-Key': idempotencyKey},
      timeout: _createTimeout,
    );
    return BillingInvoice.parse(data);
  }

  /// 2026-12-13 (оплата модулей): расчёт без счёта (preview) и счёт платного модуля — Idempotency-Key обязателен, повтор с тем же ключом — тот же счёт.
  Future<ModuleQuote> quoteModules(List<String> modules, {String lang = 'ru'}) async =>
      ModuleQuote.parse(await _api.post('${root}invoices/', body: {'kind': 'modules', 'modules': modules, 'preview': true}, timeout: _timeout), lang: lang);

  Future<BillingInvoice> createModulesInvoice(List<String> modules, String idempotencyKey) async {
    final data = await _api.post('${root}invoices/', body: {'kind': 'modules', 'modules': modules}, headers: {'Idempotency-Key': idempotencyKey}, timeout: _createTimeout);
    return BillingInvoice.parse(data);
  }

  Future<BillingInvoice> invoice(String id) async => BillingInvoice.parse(await _api.get('${root}invoices/${Uri.encodeComponent(id)}/', timeout: _timeout));

  /// Отмена неоплаченного счёта; ответ без статуса — null.
  Future<BillingInvoice?> cancel(String id) async {
    final data = await _api.post('${root}invoices/${Uri.encodeComponent(id)}/cancel/', body: const <String, dynamic>{}, headers: {'Idempotency-Key': 'billing-cancel-$id'}, timeout: _timeout);
    return data is Map && _str(data['status']) != null ? BillingInvoice.parse(data) : null;
  }
}

/// Ключ повтора — по паре «тариф + срок» (как касса): другая пара — новый ключ и новый счёт; повторное нажатие или обрыв связи — тот же ключ.
class BillingAttemptKey {
  String? _key;
  String? _for;
  final String Function() _make;
  BillingAttemptKey(this._make);

  String forPair(String? plan, int months) {
    final pair = '${plan ?? ''}|$months';
    if (_key == null || _for != pair) {
      _key = _make();
      _for = pair;
    }
    return _key!;
  }

  /// Сервер ответил определённо — следующая попытка идёт новым счётом.
  void reset() => _key = null;
}
