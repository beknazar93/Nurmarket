namespace NurMarketKassa.ViewModels.Main;

/// <summary>2026-12-21 (страховка от петли отказов при оплате): итог серверной корзины, с которым не сошёлся итог окна оплаты («Сумма чека на сервере X, а в окне оплаты было Y» либо 409 total_mismatch).
/// Следующее окно оплаты берёт этот итог вместо нового пересчёта по строкам и показывает его кассиру. Подсказка живёт 10 минут, годится только для той же вкладки чека, пока итог кассы
/// по чеку тот же, что был сразу после отказа (кассир ничего не менял), и если итог сервера действительно другой.</summary>
/// <param name="Fingerprint">2026-12-21 (ревью денег Н-4): отпечаток чека (товар, количество, цена, скидка каждой строки) — замена товара на другой той же цены
/// или правка количества и цены с тем же итогом тоже сбрасывает подсказку. null — не сравнивается.</param>
public sealed record ServerTotalHint(string? SessionId, double ServerTotal, double CalcTotal, DateTime At, string? Fingerprint = null)
{
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(10);

    /// <summary>Итог сервера для окна оплаты или null (подсказка не годится).</summary>
    public double? ForDialog(string? sessionId, double calcTotal, DateTime nowUtc, string? fingerprint = null)
    {
        if (!string.Equals(SessionId, sessionId, StringComparison.Ordinal)
            || !double.IsFinite(ServerTotal) || ServerTotal <= 0.005 // 2026-12-21 (ревью денег Н-3): итог сервера 0 — не подсказка (окно показало бы «0,00»)
            || nowUtc - At > Life
            || Math.Abs(CalcTotal - calcTotal) > 0.005
            || (Fingerprint != null && fingerprint != null && !string.Equals(Fingerprint, fingerprint, StringComparison.Ordinal))
            || Math.Abs(ServerTotal - calcTotal) <= 0.005)
            return null;
        return ServerTotal;
    }

    /// <summary>2026-12-21 (ревью денег Н-4): отпечаток строк чека — товар (или название), количество, цена и скидка строки.</summary>
    public static string CartFingerprint(System.Text.Json.JsonElement cart)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var it in NurMarketKassa.Services.CartDisplayHelper.EnumerateItems(cart))
            sb.Append(NurMarketKassa.Services.CartDisplayHelper.TryProductId(it) ?? NurMarketKassa.Services.CartDisplayHelper.ItemName(it)).Append('|')
                .Append(NurMarketKassa.Services.CartDisplayHelper.LineQuantity(it).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)).Append('|')
                .Append(NurMarketKassa.Services.CartDisplayHelper.UnitPrice(it).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append('|')
                .Append(NurMarketKassa.Services.CartDisplayHelper.EffectiveLineDiscount(it).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append(';');
        return sb.ToString();
    }
}
