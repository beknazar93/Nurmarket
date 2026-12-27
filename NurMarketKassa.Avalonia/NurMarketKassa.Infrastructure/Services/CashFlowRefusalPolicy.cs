namespace NurMarketKassa.Services;

/// <summary>Почему сервер не принял внесение/изъятие (POST construction/cashflows/).</summary>
public enum CashFlowRefusal
{
    /// <summary>Сеть, 5xx, 401, 429 — временно: повторяем, как раньше.</summary>
    None,
    /// <summary>403: у вошедшего нет права «Менять: кассы» (can_edit_cashbox=false).</summary>
    Forbidden,
    /// <summary>400 shift_closed: смена операции на сервере уже закрыта — сервер такую операцию не примет никогда.</summary>
    ShiftClosed,
    /// <summary>Другой постоянный отказ 4xx (400/404/409/422).</summary>
    Rejected,
    /// <summary>2026-12-28 (аудит денег/остатков, п. 6): 400/409 «движение с этим source_id уже есть» — операция УЖЕ записана на сервере (ответ на прошлую попытку потерялся): это успех, не отказ.</summary>
    AlreadyRecorded,
}

/// <summary>2026-12-26 (логи сервера, жалоба бэкенда п. 2): у кассира выключено право «Менять: кассы», POST construction/cashflows/ отвечает 403, а касса повторяла его
/// раз в минуту — в одном магазине около 30 операций висели с 12.12. Правила: операцию НЕ удаляем; после 403 и других постоянных 4xx повторяем всё реже
/// (15 мин, 1 ч, 3 ч, потом не чаще раза в 6 ч) или сразу, если вошёл другой сотрудник; «смена уже закрыта» (shift_closed) сама не повторяется вовсе — ждёт владельца
/// («Повторить» в «Неотправленном»). Сеть/5xx — как раньше. Состояние отказа хранится у операции (cash_history.json), поэтому перезапуск кассы паузу не сбрасывает.</summary>
public static class CashFlowRefusalPolicy
{
    public const string ForbiddenCode = "forbidden";
    public const string ShiftClosedCode = "shift_closed";
    public const string RejectedCode = "rejected";

    /// <summary>Паузы после 1-го, 2-го, 3-го… отказа подряд; последняя — потолок.</summary>
    public static readonly TimeSpan[] Steps =
    {
        TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(3), TimeSpan.FromHours(6),
    };

    public static CashFlowRefusal Classify(Exception ex)
    {
        if (ex is not ApiException api)
            return CashFlowRefusal.None;
        // 2026-12-28 (аудит денег/остатков, п. 6): дубликат по source_id проверяется ПЕРВЫМ — раньше «already exists» в тексте считалось «смена закрыта».
        if (api.StatusCode is 400 or 409 && IsDuplicateSourceId(api))
            return CashFlowRefusal.AlreadyRecorded;
        return api.StatusCode switch
        {
            403 => CashFlowRefusal.Forbidden,
            400 when ShiftCloseRetry.HasClosedMarker(api) => CashFlowRefusal.ShiftClosed,
            400 or 404 or 409 or 422 => CashFlowRefusal.Rejected,
            _ => CashFlowRefusal.None,
        };
    }

    /// <summary>2026-12-28 (аудит денег/остатков, п. 6): сервер сказал, что движение с этим source_id (id операции на кассе) уже есть — DRF «… with this source id already exists»
    /// в поле source_id или в тексте, или коды duplicate / duplicate_source_id / source_id_exists / already_exists. Идемпотентность по source_id — та же, что сверка перед отправкой.</summary>
    public static bool IsDuplicateSourceId(ApiException api)
    {
        var code = ShiftCloseRetry.ServerCode(api);
        if (code is "duplicate" or "duplicate_source_id" or "source_id_exists" or "source_id_duplicate" or "already_exists")
            return true;
        static bool SaysExists(string? text) =>
            !string.IsNullOrWhiteSpace(text)
            && (text.Contains("already exist", StringComparison.OrdinalIgnoreCase) || text.Contains("уже существ", StringComparison.OrdinalIgnoreCase));
        static bool MentionsSource(string? text) =>
            !string.IsNullOrWhiteSpace(text)
            && (text.Contains("source id", StringComparison.OrdinalIgnoreCase) || text.Contains("source_id", StringComparison.OrdinalIgnoreCase));
        try
        {
            if (api.Payload is { ValueKind: System.Text.Json.JsonValueKind.Object } p && p.TryGetProperty("source_id", out var field))
            {
                var raw = field.ValueKind == System.Text.Json.JsonValueKind.String ? field.GetString() : field.GetRawText();
                if (SaysExists(raw))
                    return true;
            }
            var all = api.Payload is { ValueKind: System.Text.Json.JsonValueKind.Object or System.Text.Json.JsonValueKind.Array } body ? body.GetRawText() : null;
            if (MentionsSource(all) && SaysExists(all))
                return true;
        }
        catch (InvalidOperationException)
        {
            // тело не читается — судим по тексту
        }
        return MentionsSource(api.Message) && SaysExists(api.Message);
    }

    public static string? CodeOf(CashFlowRefusal r) => r switch
    {
        CashFlowRefusal.Forbidden => ForbiddenCode,
        CashFlowRefusal.ShiftClosed => ShiftClosedCode,
        CashFlowRefusal.Rejected => RejectedCode,
        _ => null,
    };

    public static TimeSpan PauseAfter(int attempts) => Steps[Math.Clamp(attempts, 1, Steps.Length) - 1];

    /// <summary>Пора ли снова слать операцию с отметкой отказа. <paramref name="manual"/> — «Отправить» в «Неотправленном»: всегда.</summary>
    public static bool ShouldTry(string? code, int attempts, DateTime? refusedAtUtc, string? refusedForUser, string? currentUser, DateTime nowUtc, bool manual = false)
    {
        if (string.IsNullOrEmpty(code) || manual)
            return true;
        if (code == ShiftClosedCode)
            return false; // сервер не примет никогда — только по решению владельца (ручная отправка)
        // Вошёл другой сотрудник — у него могут быть права: пробуем сразу.
        if (code == ForbiddenCode && !string.Equals(refusedForUser ?? "", currentUser ?? "", StringComparison.Ordinal))
            return true;
        return refusedAtUtc is not { } at || nowUtc >= at + PauseAfter(Math.Max(1, attempts));
    }

    /// <summary>Причина для кассира и владельца (окно «Неотправленное», сообщение кассиру).</summary>
    public static string? ReasonText(string? code) => code switch
    {
        ForbiddenCode => ForbiddenText(),
        ShiftClosedCode => ShiftClosedText(),
        RejectedCode => Tr.T(
            "Сервер не принял операцию. Она сохранена на кассе; касса повторит отправку реже (до раза в 6 часов). Покажите владельцу.",
            "Сервер операцияны кабыл алган жок. Ал кассада сакталды; касса жөнөтүүнү сейрек кайталайт (6 саатта бир жолуга чейин). Ээсине көрсөтүңүз.",
            "The server did not accept the operation. It is kept in the till; the till will retry less often (down to once every 6 hours). Show it to the owner.",
            "Sunucu işlemi kabul etmedi. İşlem kasada saklandı; kasa gönderimi daha seyrek deneyecek (6 saatte bire kadar). Sahibine gösterin.",
            "Server amalni qabul qilmadi. U kassada saqlandi; kassa yuborishni kamroq takrorlaydi (6 soatda bir martagacha). Egasiga ko'rsating."),
        _ => null,
    };

    public static string ForbiddenText() => Tr.T(
        "Внесение/изъятие НЕ записано на сервер: у кассира нет права «Менять: кассы». Операция сохранена на кассе. Владелец: включите это право сотруднику (Сотрудники → права), затем «Неотправленное» → «Повторить».",
        "Акча салуу/алуу серверге ЖАЗЫЛГАН ЖОК: кассирде «Өзгөртүү: кассалар» укугу жок. Операция кассада сакталды. Ээси: кызматкерге бул укукту күйгүзүңүз (Кызматкерлер → укуктар), андан кийин «Жөнөтүлбөгөндөр» → «Кайра аракет».",
        "The cash in/out was NOT recorded on the server: the cashier lacks the “Edit: cash registers” right. The operation is kept in the till. Owner: turn this right on for the employee (Employees → rights), then “Unsent” → “Retry”.",
        "Para giriş/çıkışı sunucuya KAYDEDİLMEDİ: kasiyerin «Düzenle: kasalar» yetkisi yok. İşlem kasada saklandı. Sahip: çalışana bu yetkiyi açın (Çalışanlar → yetkiler), sonra «Gönderilmeyenler» → «Tekrar dene».",
        "Kirim/chiqim serverga YOZILMADI: kassirda «O'zgartirish: kassalar» huquqi yo'q. Amal kassada saqlandi. Egasi: xodimga bu huquqni yoqing (Xodimlar → huquqlar), so'ng «Yuborilmaganlar» → «Qayta urinish».");

    public static string ShiftClosedText() => Tr.T(
        "Сервер не принял операцию: её смена уже закрыта. Операция сохранена на кассе, сама больше не отправляется — нужно решение владельца (внести её вручную на сайте).",
        "Сервер операцияны кабыл алган жок: анын сменасы жабылып калган. Операция кассада сакталды, өзү мындан ары жөнөтүлбөйт — ээсинин чечими керек (аны сайтка кол менен киргизүү).",
        "The server did not accept the operation: its shift is already closed. The operation is kept in the till and is no longer sent automatically — the owner must decide (enter it manually on the website).",
        "Sunucu işlemi kabul etmedi: vardiyası zaten kapalı. İşlem kasada saklandı, artık kendiliğinden gönderilmiyor — sahibin kararı gerekli (web sitesine elle girmek).",
        "Server amalni qabul qilmadi: uning smenasi allaqachon yopilgan. Amal kassada saqlandi, endi o'zi yuborilmaydi — egasining qarori kerak (saytga qo'lda kiritish).");
}
