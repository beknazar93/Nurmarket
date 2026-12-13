import '../../l10n/app_localizations.dart';

/// 2026-12-11 (аудит 11.12, удобство): общий словарь «код отказа сервера → понятный текст на 5 языках» (как ServerErrorCodes кассы).
/// Сервер присылает `{"code": "price_below_cost", "detail": "…"}`: раньше кассир видел сырой `detail` (русский, а на других языках — чужой текст) или
/// голый код. Теперь по коду берётся текст из .arb на языке приложения; незнакомый код — прежний текст сервера. Числа и названия сервера в тексты не
/// подставляются (их знает только он), текст описывает причину и что делать.
class ServerCodes {
  ServerCodes._();

  /// Коды, у которых есть свой текст. Остальные (coupon_*, shift_*, plan_limit… — у них свои окна) здесь не переводятся.
  static const known = {
    'price_below_cost',
    'price_zero',
    'barcode_checksum',
    'receipt_duplicate',
    'quantity_below_min',
    'quantity_step_mismatch',
    'sale_unit_conflict',
    'sale_unit_not_found',
    'object_not_found',
    'credit_limit_exceeded',
    'negative_stock',
    'has_returns',
    'debt_already_paid',
    'version_required',
    'read_only',
    'pin_invalid',
    'pin_locked',
    'pin_not_set',
    'serial_already_sold',
    'serial_count_mismatch',
    'serial_duplicate_in_line',
    'serial_too_long',
    'not_enough_stock',
    'insufficient_stock',
    'out_of_stock',
    'client_outdated',
    'billing_unavailable',
    'plan_unknown',
    'too_many_invoices',
    'bank_unavailable',
    'invoice_final',
  };

  /// Код отказа в теле ответа: `code`, иначе `error`; а также первая строка с кодом во вложенных списках (`errors` / `lines` / `items` / `results`),
  /// как ищет касса. Возвращается только код из словаря [known]; иначе null.
  static String? find(dynamic data, {int depth = 0}) {
    if (depth > 3) return null;
    if (data is Map) {
      for (final k in const ['code', 'error']) {
        final v = data[k];
        if (v is String) {
          final c = v.trim().toLowerCase();
          if (known.contains(c)) return c;
        }
      }
      for (final k in const ['errors', 'lines', 'items', 'results', 'data']) {
        final r = find(data[k], depth: depth + 1);
        if (r != null) return r;
      }
    } else if (data is List) {
      for (final e in data.take(50)) {
        final r = find(e, depth: depth + 1);
        if (r != null) return r;
      }
    }
    return null;
  }

  /// Текст по коду на языке приложения; null — кода нет в словаре.
  static String? text(AppLocalizations l, String code) => switch (code) {
    'price_below_cost' => l.srvErrPriceBelowCost,
    'price_zero' => l.srvErrPriceZero,
    'barcode_checksum' => l.srvErrBarcodeChecksum,
    'receipt_duplicate' => l.srvErrReceiptDuplicate,
    'quantity_below_min' => l.srvErrQuantityBelowMin,
    'quantity_step_mismatch' => l.srvErrQuantityStep,
    'sale_unit_conflict' || 'sale_unit_not_found' => l.srvErrSaleUnit,
    'object_not_found' => l.srvErrObjectNotFound,
    'credit_limit_exceeded' => l.srvErrCreditLimit,
    'negative_stock' => l.srvErrNegativeStock,
    'has_returns' => l.srvErrHasReturns,
    'debt_already_paid' => l.srvErrDebtPaid,
    'version_required' => l.srvErrVersionRequired,
    'read_only' => l.srvErrReadOnly,
    'pin_invalid' => l.srvErrPinInvalid,
    'pin_locked' => l.srvErrPinLocked,
    'pin_not_set' => l.srvErrPinNotSet,
    'serial_already_sold' => l.srvErrSerialSold,
    'serial_count_mismatch' => l.srvErrSerialCount,
    'serial_duplicate_in_line' => l.srvErrSerialDup,
    'serial_too_long' => l.srvErrSerialLong,
    'not_enough_stock' || 'insufficient_stock' || 'out_of_stock' => l.srvErrNotEnoughStock,
    'client_outdated' => l.srvErrClientOutdated,
    'billing_unavailable' => l.srvErrBillingUnavailable,
    'plan_unknown' => l.srvErrPlanUnknown,
    'too_many_invoices' => l.srvErrTooManyInvoices,
    'bank_unavailable' => l.srvErrBankUnavailable,
    'invoice_final' => l.srvErrInvoiceFinal,
    _ => null,
  };
}
