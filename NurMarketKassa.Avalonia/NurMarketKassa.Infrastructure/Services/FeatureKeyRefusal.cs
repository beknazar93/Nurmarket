namespace NurMarketKassa.Services;

/// <summary>2026-12-05: отказ users/company/features/activate/, после которого касса не проверяет ключ сама: ключ уже занят другой компанией
/// (409, key_used, key_already_used) или сервер закрыл перебор (429). «Сервер ключа не знает» (invalid_key) и обрыв связи — как раньше, проверка кассой.</summary>
public static class FeatureKeyRefusal
{
    public static bool IsFinal(Exception? ex)
    {
        if (ex is not ApiException { StatusCode: >= 400 and < 500 } api)
            return false;
        if (api.StatusCode is 409 or 429)
            return true;
        var raw = api.Payload is { } p ? p.GetRawText() : "";
        return raw.Contains("key_used", StringComparison.OrdinalIgnoreCase) || raw.Contains("key_already_used", StringComparison.OrdinalIgnoreCase)
            || raw.Contains("too_many_attempts", StringComparison.OrdinalIgnoreCase);
    }

    public static string Text(Exception ex) => ex is ApiException { StatusCode: 429 }
        ? Tr.T("Слишком много попыток ввода ключа. Подождите час и повторите.", "Ачкычты киргизүү аракеттери өтө көп. Бир саат күтүп, кайталаңыз.",
            "Too many key attempts. Wait an hour and try again.", "Çok fazla anahtar denemesi. Bir saat bekleyip tekrar deneyin.",
            "Kalit kiritishga urinishlar juda ko'p. Bir soat kutib, qayta urinib ko'ring.")
        : Tr.T("Этот ключ уже использован другой компанией — функция не подключена. Обратитесь в поддержку.",
            "Бул ачкычты башка компания колдонуп койгон — функция туташтырылган жок. Колдоо кызматына кайрылыңыз.",
            "This key has already been used by another company — the feature is not connected. Contact support.",
            "Bu anahtar başka bir şirket tarafından kullanılmış — özellik bağlanmadı. Destek ekibine başvurun.",
            "Bu kalitdan boshqa kompaniya foydalangan — funksiya ulanmadi. Qo'llab-quvvatlashga murojaat qiling.");
}
