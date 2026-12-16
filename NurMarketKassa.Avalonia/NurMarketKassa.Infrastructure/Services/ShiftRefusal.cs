namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-16 (аудит 16.12, дыра 3): распознавание отказа сервера «смена не открыта» при оплате.
/// Раньше — только по тексту ответа (BasketPanelViewModel.LooksLikeShiftNotOpenError); теперь ещё и по коду <c>shift_not_open</c> в теле ответа
/// (сервер обещал отдавать код; поле <c>code</c> или <c>error</c>). Текстовое распознавание сохранено без изменений плюс код.
/// </summary>
public static class ShiftRefusal
{
    /// <summary>Код ответа сервера «смена не открыта» (поле code / error тела).</summary>
    public const string ShiftNotOpenCode = "shift_not_open";

    /// <summary>Текст для кассира, когда отказ пришёл кодом <see cref="ShiftNotOpenCode"/> (на языке интерфейса).</summary>
    public static string ShiftNotOpenText => Tr.T(
        "Смена не открыта на сервере — продажа не проведена, чек остался в кассе.",
        "Смена серверде ачык эмес — сатуу өткөрүлгөн жок, чек кассада калды.",
        "The shift is not open on the server — the sale was not recorded, the receipt is kept in the till.",
        "Vardiya sunucuda açık değil — satış kaydedilmedi, fiş kasada kaldı.",
        "Smena serverda ochiq emas — sotuv o'tkazilmadi, chek kassada qoldi.");

    /// <summary>Тело ответа сервера с кодом <see cref="ShiftNotOpenCode"/>.</summary>
    public static bool IsShiftNotOpenCode(Exception? ex) =>
        string.Equals(ServerErrorCodes.Code(ex), ShiftNotOpenCode, StringComparison.Ordinal);

    /// <summary>Отличает отказ «смена не открыта / закрыта» от прочих ошибок оплаты (нехватка наличных, сбой сети…) по тексту ответа или по коду в нём.</summary>
    public static bool LooksLikeShiftNotOpen(string? error) =>
        !string.IsNullOrWhiteSpace(error) &&
        // 2026-11-01 (К-14, контрольный аудит): отказы «смена закрыта» / shift_closed / shift_not_owned / shift_required тоже запускают сверку смены с сервером.
        // 2026-12-16: + код shift_not_open и наш собственный текст отказа по коду (он может быть не по-русски).
        (error.Contains(ShiftNotOpenCode, StringComparison.OrdinalIgnoreCase)
         || error.Contains("shift_closed", StringComparison.OrdinalIgnoreCase)
         || error.Contains("shift_not_owned", StringComparison.OrdinalIgnoreCase)
         || error.Contains("shift_required", StringComparison.OrdinalIgnoreCase)
         || string.Equals(error, ShiftNotOpenText, StringComparison.Ordinal)
         || (error.Contains("смен", StringComparison.OrdinalIgnoreCase) &&
             (error.Contains("не открыт", StringComparison.OrdinalIgnoreCase)
              || error.Contains("откройте смену", StringComparison.OrdinalIgnoreCase)
              || error.Contains("закрыта", StringComparison.OrdinalIgnoreCase)
              || error.Contains("принадлежит другому", StringComparison.OrdinalIgnoreCase))));
}
