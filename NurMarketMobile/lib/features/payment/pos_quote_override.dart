import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../sale/cart.dart';

/// 2026-12-18 (аудит 18.12, волна 2): кассир подтвердил итог сервера (pos/quote), который отличался от расчёта телефона. Пока состав чека тот же
/// ([sig] — тело quote), экран оплаты считает «к оплате» по [serverTotal]: сумма «получено», сдача, смешанная оплата и долг — от неё.
/// Изменили чек — подпись другая, итог снова считается по телефону и сверяется с сервером заново.
class PosQuoteOverride {
  final String sig;
  final double serverTotal;
  final double localTotal;
  const PosQuoteOverride({required this.sig, required this.serverTotal, required this.localTotal});
}

/// Чек к оплате с итогом сервера: строки и скидки прежние (они уходят на сервер как есть — он считает сам), «к оплате» — серверная сумма.
class PosQuotedCart extends Cart {
  final double serverTotal;
  final double localTotal;
  PosQuotedCart(Cart base, this.serverTotal, this.localTotal)
    : super(lines: base.lines, orderDiscountPercent: base.orderDiscountPercent, orderDiscountSum: base.orderDiscountSum);

  @override
  double get total => serverTotal;
}

class PosQuoteOverrideController extends Notifier<PosQuoteOverride?> {
  @override
  PosQuoteOverride? build() => null;

  void set(PosQuoteOverride? v) => state = v;
}

/// Живёт, пока открыт экран оплаты (он следит за значением): закрыли экран — подтверждение итога забыто.
final posQuoteOverrideProvider = NotifierProvider.autoDispose<PosQuoteOverrideController, PosQuoteOverride?>(PosQuoteOverrideController.new);
