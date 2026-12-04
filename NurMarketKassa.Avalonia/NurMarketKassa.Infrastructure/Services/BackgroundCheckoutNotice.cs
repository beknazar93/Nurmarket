using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-12-03 (владелец: «оплата моментальная, отправка в фоне»): события фоновой отправки чека для окна кассы.
/// <see cref="Rejected"/> — сервер окончательно отказал (цена, акция, ниже закупки, лимит долга, закрытая смена, нулевой чек…): покупатель уже ушёл,
/// кассир должен заметить это сразу (тост под шапкой; чек — «Требует проверки» в «Истории кассы», красная плашка «Отклонено»).
/// <see cref="Sent"/> — чек проведён: id продажи для карточки последнего чека.</summary>
public static class BackgroundCheckoutNotice
{
    /// <summary>(id записи = ключ, текст для кассира).</summary>
    public static event Action<string, string>? Rejected;

    /// <summary>(id записи = ключ, id продажи на сервере или null).</summary>
    public static event Action<string, string?>? Sent;

    public static void RaiseRejected(OfflineSaleEntry entry, string? reason)
    {
        var text = RejectedText(entry, reason);
        PosLogger.Log($"PAY background: сервер не принял чек {entry.Id} — {reason}", "WARNING");
        try { Rejected?.Invoke(entry.Id, text); }
        catch (Exception ex) { PosLogger.Log($"Уведомление об отказе фонового чека не показано: {ex.Message}", "WARNING"); }
    }

    public static void RaiseSent(string entryId, string? saleId)
    {
        try { Sent?.Invoke(entryId, saleId); }
        catch (Exception ex) { PosLogger.Log($"Отметка отправленного фонового чека не обновлена: {ex.Message}", "WARNING"); }
    }

    /// <summary>Текст кассиру: сумма, время, причина и что делать.</summary>
    public static string RejectedText(OfflineSaleEntry entry, string? reason)
    {
        var total = "";
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(entry.CartJson) ? "{}" : entry.CartJson);
            total = CartDisplayHelper.TotalDue(doc.RootElement).ToString("0.##", CultureInfo.InvariantCulture);
        }
        catch
        {
            // сумма в тексте необязательна
        }

        var when = entry.CreatedAt.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);
        var why = string.IsNullOrWhiteSpace(reason) ? "—" : reason!.Trim();
        return Tr.T(
            $"Сервер не принял чек {total} сом от {when}: {why}. Чек не потерян — «История кассы» → «Требует проверки».",
            $"Сервер {when} чегин ({total} сом) кабыл алган жок: {why}. Чек жоголгон жок — «Кассанын тарыхы» → «Текшерүү керек».",
            $"The server did not accept the {total} som receipt from {when}: {why}. The receipt is not lost — “Till history” → “Needs review”.",
            $"Sunucu {when} tarihli {total} som fişi kabul etmedi: {why}. Fiş kaybolmadı — «Kasa geçmişi» → «Kontrol gerekli».",
            $"Server {when} dagi {total} so'mlik chekni qabul qilmadi: {why}. Chek yo'qolmadi — «Kassa tarixi» → «Tekshirish kerak».");
    }
}
