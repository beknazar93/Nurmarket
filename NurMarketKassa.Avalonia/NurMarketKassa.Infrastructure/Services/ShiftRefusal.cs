using NurMarketKassa.Core.Contracts;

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

    /// <summary>2026-12-17 (ответ Умара 16–17.12): код отказа «смена закрыта»; тело несёт <c>data.last_shift</c> (кто, когда и почему закрыл).</summary>
    public const string ShiftClosedCode = "shift_closed";

    /// <summary>Тело ответа сервера с кодом <see cref="ShiftClosedCode"/>.</summary>
    public static bool IsShiftClosedCode(Exception? ex) =>
        string.Equals(ServerErrorCodes.Code(ex), ShiftClosedCode, StringComparison.Ordinal);

    /// <summary>2026-12-17: <c>data.last_shift</c> отказа <c>shift_closed</c>; null — другой отказ или сервер данных не прислал (тогда всё как раньше).</summary>
    public static LastShiftInfo? LastShiftOf(Exception? ex) =>
        IsShiftClosedCode(ex) && ex is ApiException { Payload: { } p } ? LastShiftInfo.TryParse(p) : null;

    /// <summary>2026-12-17: «Смена закрыта в 14:35 (местное время) — автоматически в полночь.» (5 языков). Время UTC → местное; закрыта не сегодня — с датой.
    /// Нет времени — только причина; нет причины — только время; нет ничего — null (окно покажет прежний текст). <paramref name="nowLocal"/> — «сейчас» для проверки «сегодня» (тесты).</summary>
    public static string? ClosedNote(LastShiftInfo? info, DateTime? nowLocal = null)
    {
        if (info is null || !info.HasDetails)
            return null;
        var reason = ReasonText(info);
        string? when = null;
        if (info.ClosedAtUtc is { } utc)
        {
            var local = DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
            var today = (nowLocal ?? DateTime.Now).Date;
            var stamp = local.Date == today
                ? local.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)
                : local.ToString("dd.MM HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            when = Tr.T($"Смена закрыта в {stamp} (местное время)", $"Смена {stamp} жабылды (жергиликтүү убакыт)", $"The shift was closed at {stamp} (local time)",
                $"Vardiya {stamp} saatinde kapandı (yerel saat)", $"Smena {stamp} da yopildi (mahalliy vaqt)");
        }
        if (when is null && reason is null)
            return null;
        if (when is null)
            return Tr.T("Смена закрыта — ", "Смена жабылды — ", "The shift was closed — ", "Vardiya kapandı — ", "Smena yopildi — ") + reason + ".";
        return reason is null ? when + "." : when + " — " + reason + ".";
    }

    /// <summary>2026-12-17: сервер ответил отказом «нет открытой смены» на отправку чека из очереди — это НЕ «смена не найдена» / «чужая смена»: чеки ждут, пока кассир откроет смену.</summary>
    public static bool IsNoOpenShiftRefusal(ApiException ex)
    {
        var code = ServerErrorCodes.Code(ex) ?? ShiftCloseRetry.ServerCode(ex);
        if (code is "shift_not_owned" or "shift_not_found")
            return false;
        if (code is "shift_closed" or ShiftNotOpenCode or "shift_required")
            return true;
        // Без кода — по тексту, но «смена принадлежит другому кассиру» — другой случай.
        return code is null && LooksLikeShiftNotOpen(ex.Message)
               && !ex.Message.Contains("принадлежит", StringComparison.OrdinalIgnoreCase)
               && !ex.Message.Contains("not_owned", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>2026-12-17: текст для кассира, когда очередь чеков получила от сервера «смена закрыта»: что случилось (время и причина из last_shift, если сервер их прислал),
    /// что делать и что чеки не потеряны (5 языков). <paramref name="queued"/> — сколько чеков ждёт в очереди.</summary>
    public static string OpenShiftPrompt(LastShiftInfo? info, int queued)
    {
        var note = ClosedNote(info) ?? Tr.T("Смена закрыта на сервере.", "Смена серверде жабылган.", "The shift is closed on the server.", "Vardiya sunucuda kapalı.", "Smena serverda yopilgan.");
        var waiting = queued > 0
            ? Tr.T($" Чеков в очереди: {queued} — они не потеряны и уйдут на сервер сразу после открытия смены.",
                $" Кезекте чектер: {queued} — алар жоголгон жок, смена ачылары менен серверге жөнөтүлөт.",
                $" Receipts in the queue: {queued} — they are not lost and will be sent to the server as soon as the shift is open.",
                $" Kuyrukta fiş: {queued} — kaybolmadı, vardiya açılır açılmaz sunucuya gönderilecek.",
                $" Navbatda chek: {queued} — yo'qolmagan, smena ochilishi bilan serverga yuboriladi.")
            : "";
        return note + " " + Tr.T("Откройте смену — без неё касса не может проводить чеки на сервере.",
            "Сменаны ачыңыз — ансыз касса чектерди серверде өткөрө албайт.",
            "Open the shift — without it the till cannot record receipts on the server.",
            "Vardiyayı açın — o olmadan kasa fişleri sunucuda işleyemez.",
            "Smenani oching — usiz kassa cheklarni serverda o'tkaza olmaydi.") + waiting;
    }

    public static string OpenShiftButton => Tr.T("Открыть смену", "Сменаны ачуу", "Open shift", "Vardiyayı aç", "Smenani ochish");

    public static string LaterButton => Tr.T("Позже", "Кийинчерээк", "Later", "Sonra", "Keyinroq");

    /// <summary>Причина закрытия словами; для незнакомого кода — по «кем закрыто» (user = вручную); иначе null.</summary>
    private static string? ReasonText(LastShiftInfo info)
    {
        switch (info.CloseReason)
        {
            case LastShiftInfo.Manual:
                return Tr.T("вручную", "кол менен", "manually", "elle", "qo'lda");
            case LastShiftInfo.AutoMidnight:
                return Tr.T("автоматически в полночь", "түн ортосунда автоматтык түрдө", "automatically at midnight", "gece yarısı otomatik olarak", "yarim tunda avtomatik ravishda");
            case LastShiftInfo.Auto24h:
                return Tr.T("автоматически через 24 ч", "24 сааттан кийин автоматтык түрдө", "automatically after 24 h", "24 saat sonra otomatik olarak", "24 soatdan keyin avtomatik ravishda");
            case LastShiftInfo.EmployeeDeleted:
                return Tr.T("сотрудник удалён", "кызматкер өчүрүлдү", "the employee was deleted", "çalışan silindi", "xodim o'chirildi");
        }
        return string.Equals(info.ClosedBy, "user", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(info.CloseReason)
            ? Tr.T("вручную", "кол менен", "manually", "elle", "qo'lda")
            : null;
    }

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
