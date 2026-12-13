import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/providers.dart';
import '../../core/util/audit.dart';
import '../../core/util/ui.dart';
import '../../l10n/app_localizations.dart';
import '../sale/cart.dart';

/// 2026-12-10 (П1 аудита 10.12, купоны на сервере в бою): скидочные купоны NurCRM. Код `NMC` + 10 знаков (base32 без 0/O/1/I).
/// Проверка до продажи — `GET api/main/pos/coupons/<код>/?client=<id>`; в продаже код уходит полем `promo_code` в `pos/checkout/`,
/// а скидку считает СЕРВЕР: ручная скидка на чек в тело не кладётся (сервер её отбрасывает), итог в ответе — серверный.
/// Купон бесплатный (решение владельца). Полный код в журнал и на диск не пишется — только маска `…XA`; в памяти живёт, пока чек открыт.

// 2026-12-11 (аудит 11.12, функциональность; как CouponCode.TryParse кассы): сканер-клавиатура в русской/кыргызской раскладке печатает ЙЦУКЕН — буквы
// переводятся обратно по клавишам; пробелы, «-» и «_» внутри кода игнорируются (код с дефисом раньше уходил в поиск товара).
const _cyrKeys = 'йцукенгшщзхъфывапролджэячсмитьбюё';
const _latKeys = "qwertyuiop[]asdfghjkl;'zxcvbnm,.`";
const _couponAlphabet = '23456789ABCDEFGHJKLMNPQRSTUVWXYZ';

/// Нормальный вид кода («NMC» + 10 знаков) из ввода или скана; null — это не код купона.
String? couponParse(String raw) {
  final t = raw.trim();
  if (t.isEmpty || t.length > 40) return null;
  final sb = StringBuffer();
  for (final ch in t.characters) {
    var c = ch;
    final i = _cyrKeys.indexOf(c.toLowerCase());
    if (i >= 0) {
      final lat = _latKeys[i];
      c = c == c.toUpperCase() && c != c.toLowerCase() ? lat.toUpperCase() : lat;
    }
    if (c == ' ' || c == '-' || c == '_') continue;
    sb.write(c.toUpperCase());
  }
  final text = sb.toString();
  if (text.length != 13 || !text.startsWith('NMC')) return null;
  for (var k = 3; k < text.length; k++) {
    if (!_couponAlphabet.contains(text[k])) return null;
  }
  return text;
}

/// Похоже ли на код купона (по префиксу и длине): такой ввод/скан идёт в купон, а не в поиск товара.
bool looksLikeCoupon(String raw) => couponParse(raw) != null;

/// Нормальный вид кода для запроса.
String couponNormalize(String raw) => couponParse(raw) ?? raw.trim().toUpperCase().replaceAll(' ', '');

/// Маска для экрана и журнала: «…XA» (последние два знака).
String couponMask(String code) => code.length < 2 ? '…' : '…${code.substring(code.length - 2)}';

/// Ответ сервера на проверку купона.
class CouponCheck {
  final bool ok;
  final String? reason;
  final String? detail;
  final bool percent;
  final double value;
  final int? usesLeft;
  final int? usesTotal;
  final double? minReceipt;
  final String? clientId;
  final DateTime? endsAt;
  const CouponCheck({required this.ok, this.reason, this.detail, this.percent = true, this.value = 0, this.usesLeft, this.usesTotal, this.minReceipt, this.clientId, this.endsAt});

  static CouponCheck failed(String? reason, {String? detail}) => CouponCheck(ok: false, reason: reason, detail: detail);

  static CouponCheck parse(Object? data) {
    if (data is! Map) return failed('bad_response');
    final m = data.cast<String, dynamic>();
    final ok = m['ok'] != false;
    final kind = '${m['kind'] ?? ''}'.toLowerCase();
    final client = m['client'];
    return CouponCheck(
      ok: ok,
      reason: str(m, 'reason'),
      detail: str(m, 'detail'),
      percent: kind != 'amount' && kind != 'sum',
      value: num0(m, 'value'),
      usesLeft: m['uses_left'] == null ? null : num0(m, 'uses_left').round(),
      usesTotal: (m['uses_total'] ?? m['max_uses_total']) == null ? null : num0(m, m['uses_total'] != null ? 'uses_total' : 'max_uses_total').round(),
      minReceipt: m['min_receipt'] == null ? null : num0(m, 'min_receipt'),
      clientId: client is Map ? str(client.cast<String, dynamic>(), 'id') : (client is String && client.isNotEmpty ? client : null),
      endsAt: DateTime.tryParse('${m['ends_at'] ?? ''}')?.toLocal(),
    );
  }
}

/// Купон, приложенный к открытому чеку (только в памяти).
class AppliedCoupon {
  final String code;
  final bool percent;
  final double value;
  final int? usesLeft;
  final double? minReceipt;
  const AppliedCoupon({required this.code, required this.percent, required this.value, this.usesLeft, this.minReceipt});

  String get mask => couponMask(code);

  /// Чек с ожидаемой скидкой купона — для итога на экране и сдачи. Ручная скидка на чек купоном заменяется (сервер считает одну).
  /// Скидку по-настоящему считает сервер; расчёт здесь — той же функцией `Cart`, что и для ручной скидки.
  Cart applyTo(Cart base) => Cart(lines: base.lines, orderDiscountPercent: percent ? value : 0, orderDiscountSum: percent ? 0 : value);

  /// Сумма ожидаемой скидки на этом чеке.
  double discountOn(Cart base) => applyTo(base).orderDiscount;

  /// База для минимальной суммы чека: итог без скидки на чек.
  static double baseTotal(Cart c) => Cart(lines: c.lines).total;
}

/// Запросы купонов.
class CouponRepository {
  final ApiClient api;
  CouponRepository(this.api);

  /// Проверка купона. Отказы сервера (404/409/429/400) — [CouponCheck] с кодом; нет связи или другая ошибка — исключение [ApiException].
  Future<CouponCheck> check(String code, {String? clientId}) async {
    try {
      final data = await api.get(
        'api/main/pos/coupons/${Uri.encodeComponent(code)}/',
        query: {if (clientId != null && clientId.isNotEmpty) 'client': clientId},
        timeout: const Duration(seconds: 8),
      );
      return CouponCheck.parse(data);
    } on ApiException catch (e) {
      final s = e.status;
      if (s == 404 || s == 409 || s == 429 || s == 400) {
        final reason = e.couponReason ?? e.code ?? (s == 404 ? 'coupon_not_found' : (s == 429 ? 'coupon_too_many_attempts' : null));
        return CouponCheck.failed(reason, detail: e.payload is Map ? str((e.payload as Map).cast<String, dynamic>(), 'detail') : null);
      }
      rethrow;
    }
  }
}

final couponRepoProvider = Provider((ref) => CouponRepository(ref.watch(apiProvider)));

/// Текст отказа по коду сервера, на языке приложения.
String couponMessage(AppLocalizations l, String? reason, {String? detail}) {
  return switch ((reason ?? '').toLowerCase()) {
    'coupon_not_found' => l.couponNotFound,
    'coupon_blocked' => l.couponBlocked,
    'coupon_expired' => l.couponExpired,
    'coupon_exhausted' || 'coupon_used' => l.couponExhausted,
    'coupon_not_started' => l.couponNotStarted,
    'coupon_wrong_client' => l.couponWrongClient,
    'coupon_min_receipt' => l.couponMinReceipt,
    'coupon_too_many_attempts' => l.couponTooMany,
    _ => l.couponUnknown,
  };
}

/// Купон чека. Меняется скан/ввод, снятие, пустой чек (оплачен, очищен, отложен) или выход из аккаунта.
class CouponController extends Notifier<AppliedCoupon?> {
  @override
  AppliedCoupon? build() {
    ref.listen<Cart>(cartProvider, (prev, next) {
      if (state != null && next.isEmpty) state = null;
    });
    ref.listen(sessionProvider, (prev, next) {
      if (state != null && next == null) state = null;
    });
    return null;
  }

  void drop() {
    if (state == null) return;
    Audit.log('discount', 'Купон ${state!.mask} снят');
    state = null;
  }

  void set(AppliedCoupon c) {
    state = c;
    Audit.log('discount', 'Купон ${c.mask} применён');
  }
}

final couponProvider = NotifierProvider<CouponController, AppliedCoupon?>(CouponController.new);

/// Чек с учётом купона: экраны продажи и оплаты считают итог по нему. Без купона — сам чек.
final effectiveCartProvider = Provider<Cart>((ref) {
  final cart = ref.watch(cartProvider);
  final coupon = ref.watch(couponProvider);
  return coupon == null ? cart : coupon.applyTo(cart);
});

/// Применить код купона к чеку. true — применён. Сообщения (на 5 языках) показываются здесь же.
Future<bool> applyCouponCode(BuildContext context, WidgetRef ref, String raw, {String? clientId}) async {
  final l = context.l;
  final code = couponNormalize(raw);
  final cart = ref.read(cartProvider);
  if (cart.isEmpty) {
    toast(context, l.couponCartEmpty, error: true);
    return false;
  }
  final api = ref.read(apiProvider);
  if (api.link.value.offline) {
    toast(context, l.couponNoLink, error: true);
    return false;
  }
  final repo = ref.read(couponRepoProvider);
  final controller = ref.read(couponProvider.notifier);
  final hadDiscount = cart.orderDiscount > 0;
  final CouponCheck check;
  try {
    check = await repo.check(code, clientId: clientId); // 2026-12-11: клиент выбран — сервер сразу скажет «чужой купон»
  } on ApiException {
    if (context.mounted) toast(context, l.couponNoLink, error: true);
    return false;
  }
  if (!context.mounted) return false;
  Audit.log('discount', 'Скан купона ${couponMask(code)}: ${check.ok ? 'ok' : check.reason ?? 'отказ'}');
  if (!check.ok) {
    toast(context, couponMessage(l, check.reason, detail: check.detail), error: true);
    return false;
  }
  if (check.value <= 0) {
    toast(context, l.couponUnknown, error: true);
    return false;
  }
  final min = check.minReceipt;
  final now = ref.read(cartProvider);
  if (min != null && min > 0 && AppliedCoupon.baseTotal(now) + 0.004 < min) {
    toast(context, l.couponMinReceipt, error: true);
    return false;
  }
  controller.set(AppliedCoupon(code: code, percent: check.percent, value: check.value, usesLeft: check.usesLeft, minReceipt: min));
  if (hadDiscount) toast(context, l.couponReplacedDiscount);
  return true;
}

/// Строка «Купон …XA: −N сом · осталось применений: M» по ожидаемой скидке.
String couponLineText(AppLocalizations l, AppliedCoupon c, Cart base) {
  final sum = money(c.discountOn(base));
  final left = c.usesLeft;
  return left == null ? l.couponLine(c.mask, sum) : l.couponLineLeft(c.mask, sum, left);
}

/// `order_discounts[{kind:"coupon", code_mask, amount, uses_left}]` из ответа `pos/checkout/` — строка для чека. null — купона в ответе нет.
String? couponNoteFrom(AppLocalizations l, Object? response) {
  if (response is! Map) return null;
  var d = response['order_discounts'];
  final sale = response['sale'];
  if (d is! List && sale is Map) d = sale['order_discounts'];
  if (d is! List) return null;
  for (final x in d) {
    if (x is! Map || '${x['kind']}' != 'coupon') continue;
    final m = x.cast<String, dynamic>();
    final mask = str(m, 'code_mask') ?? '…';
    final sum = money(num0(m, 'amount'));
    return m['uses_left'] == null ? l.couponLine(mask, sum) : l.couponLineLeft(mask, sum, num0(m, 'uses_left').round());
  }
  return null;
}

/// Окно ввода кода купона вручную (на случай, когда QR не читается). Возвращает введённый текст или null.
Future<String?> askCouponCode(BuildContext context) {
  final l = context.l;
  return showDialog<String>(
    context: context,
    builder: (c) => _CouponCodeDialog(title: l.couponEnterTitle, hint: l.couponEnterHint, ok: l.couponApply, cancel: l.cancel),
  );
}

class _CouponCodeDialog extends StatefulWidget {
  final String title;
  final String hint;
  final String ok;
  final String cancel;
  const _CouponCodeDialog({required this.title, required this.hint, required this.ok, required this.cancel});
  @override
  State<_CouponCodeDialog> createState() => _CouponCodeDialogState();
}

class _CouponCodeDialogState extends State<_CouponCodeDialog> {
  final _c = TextEditingController();

  @override
  void dispose() {
    _c.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: Text(widget.title),
    content: TextField(
      key: const Key('couponCodeField'),
      controller: _c,
      autofocus: true,
      textCapitalization: TextCapitalization.characters,
      textInputAction: TextInputAction.done,
      onSubmitted: (v) => Navigator.pop(context, v),
      decoration: InputDecoration(hintText: widget.hint),
    ),
    actions: [
      TextButton(onPressed: () => Navigator.pop(context), child: Text(widget.cancel)),
      // 2026-12-11: тема даёт FilledButton ширину «на всю строку» — «Отмена» и «Применить» вставали друг над другом; как в других окнах — рядом
      FilledButton(style: FilledButton.styleFrom(minimumSize: const Size(110, 48)), onPressed: () => Navigator.pop(context, _c.text), child: Text(widget.ok)),
    ],
  );
}
