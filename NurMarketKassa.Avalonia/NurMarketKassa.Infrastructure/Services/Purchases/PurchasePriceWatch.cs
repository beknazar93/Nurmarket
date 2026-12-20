using System.Globalization;

namespace NurMarketKassa.Services;

// 2026-12-19 (ТЗ «ИИ-закупщик», п. 3.3, исполнитель B): контроль закупочных цен. Новая цена сравнивается с прошлой ценой ЭТОГО товара (любой поставщик, по приходам)
// и со средней за 90 дней. Прыжок: рост ≥ порога (10 %) И ≥ 5 сом. «Ползучий» рост: ≥ 3 повышений за 90 дней и всего ≥ 15 %. Приход НЕ блокируется — это метка/сводка.
// Наценка: новая закупка даёт наценку ниже целевой — предлагается цена продажи; сама цена продажи НЕ меняется (её ставит кнопка «Обновить цены продажи» после нажатия владельца).

/// <summary>Подорожание закупки. Before — с чем сравнили (прошлая цена или средняя за 90 дней), Percent — рост к Before; IsJump — прыжок по порогу; IsCreeping — ползучий рост
/// (CreepPercent — суммарно за окно с первой цены, CreepSteps — число повышений).</summary>
public sealed record PriceRiseAlert(string ProductId, string ProductName, string SupplierId, string SupplierName, double Before, double After, double Percent,
    bool BeforeIsAverage, bool IsJump, bool IsCreeping, double CreepPercent, int CreepSteps, DateTime At)
{
    /// <summary>«Было 120 → стало 138 (+15 %)».</summary>
    public string Text => Tr.T($"Было {F(Before)} → стало {F(After)} (+{P(Percent)} %)", $"Болгон {F(Before)} → болду {F(After)} (+{P(Percent)} %)",
        $"Was {F(Before)} → now {F(After)} (+{P(Percent)} %)", $"Önceki {F(Before)} → şimdi {F(After)} (+{P(Percent)} %)", $"Edi {F(Before)} → bo'ldi {F(After)} (+{P(Percent)} %)");

    /// <summary>«Подорожал на 15 %» — для карточки/сводки.</summary>
    public string ShortText => Tr.T($"Подорожал на {P(Percent)} %", $"{P(Percent)} % кымбаттады", $"Price up {P(Percent)} %", $"%{P(Percent)} zamlandı", $"{P(Percent)} % qimmatladi");

    /// <summary>«Ползучий рост +16 %» (пусто, если роста нет).</summary>
    public string CreepText => IsCreeping
        ? Tr.T($"Ползучий рост +{P(CreepPercent)} % (повышений: {CreepSteps})", $"Акырындап өсүү +{P(CreepPercent)} % (жолу: {CreepSteps})", $"Creeping rise +{P(CreepPercent)} % (increases: {CreepSteps})",
            $"Sürekli artış +{P(CreepPercent)} % (artış: {CreepSteps})", $"Sekin o'sish +{P(CreepPercent)} % (marta: {CreepSteps})")
        : "";

    private static string F(double v) => Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture);
    private static string P(double v) => Math.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture);
}

/// <summary>Совет по наценке: после новой закупки наценка упала ниже целевой. SuggestedSale — цена продажи, округлённая «красиво» (<see cref="PriceHints.NiceUp"/>).
/// Это только данные: цену в каталоге меняет кнопка «Поставить {цена}» в окне через «Обновить цены продажи».</summary>
public sealed record MarkupAdvice(double NewPurchase, double CurrentSale, double CurrentMarkup, double TargetMarkup, double SuggestedSale)
{
    public string Text => Tr.T($"Наценка упала до {M(CurrentMarkup)} %. Предлагаем цену продажи {S(SuggestedSale)}", $"Үстөк {M(CurrentMarkup)} % га түштү. Сатуу баасы: {S(SuggestedSale)}",
        $"Markup fell to {M(CurrentMarkup)} %. Suggested sale price: {S(SuggestedSale)}", $"Kâr payı %{M(CurrentMarkup)} seviyesine düştü. Önerilen satış fiyatı: {S(SuggestedSale)}",
        $"Ustama {M(CurrentMarkup)} % ga tushdi. Taklif etilgan sotuv narxi: {S(SuggestedSale)}");

    private static string M(double v) => Math.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture);
    private static string S(double v) => Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture);
}

public static class PurchasePriceWatch
{
    /// <summary>Подорожала ли закупка. <paramref name="history"/> — прежние цены этого товара по приходам (любые поставщики; в окно 90 дней берутся только ≤ даты новой цены), без новой.
    /// null — не подорожала (или цен для сравнения нет).</summary>
    public static PriceRiseAlert? Evaluate(IReadOnlyList<PricePoint> history, string productId, string productName, string supplierId, string supplierName,
        double newPrice, DateTime at, ProcurementSettings settings)
    {
        if (!(newPrice > 0) || !double.IsFinite(newPrice))
            return null;
        var windowFrom = at.Date.AddDays(-Math.Max(settings.CreepDays, 90));
        var prior = history.Where(p => p.At < at && p.At >= windowFrom && p.Price > 0).OrderBy(p => p.At).ToList();
        if (prior.Count == 0)
            return null;

        // прыжок: к прошлой цене и к средней за 90 дней
        var last = prior[^1].Price;
        var avgFrom = at.Date.AddDays(-90);
        var avgList = prior.Where(p => p.At >= avgFrom).Select(p => p.Price).ToList();
        double? avg = avgList.Count > 0 ? avgList.Average() : null;
        bool Jump(double before) => before > 0 && newPrice - before >= settings.RiseMinSum - 1e-9 && (newPrice - before) / before * 100 + 1e-9 >= settings.RisePercent;
        var jump = false;
        var before = last;
        var beforeIsAvg = false;
        if (Jump(last))
            jump = true;
        else if (avg is { } a && Jump(a))
        {
            jump = true;
            before = a;
            beforeIsAvg = true;
        }

        // ползучий рост: цены окна по времени + новая; подряд идущие одинаковые цены схлопываются; повышений ≥ 3 и от первой цены до новой ≥ 15 %
        var creepFrom = at.Date.AddDays(-settings.CreepDays);
        var series = new List<double>();
        foreach (var p in prior.Where(p => p.At >= creepFrom))
            if (series.Count == 0 || Math.Abs(series[^1] - p.Price) > 0.004)
                series.Add(p.Price);
        if (series.Count == 0 || Math.Abs(series[^1] - newPrice) > 0.004)
            series.Add(newPrice);
        var steps = 0;
        for (var i = 1; i < series.Count; i++)
            if (series[i] > series[i - 1] + 0.004)
                steps++;
        var creepPercent = series.Count > 1 && series[0] > 0 ? (series[^1] / series[0] - 1) * 100 : 0;
        var creeping = steps >= settings.CreepCount && creepPercent + 1e-9 >= settings.CreepPercent && series[^1] > series[0];

        if (!jump && !creeping)
            return null;
        var percent = before > 0 ? (newPrice - before) / before * 100 : 0;
        return new PriceRiseAlert(productId, productName, supplierId, supplierName, before, newPrice, percent, beforeIsAvg, jump, creeping,
            creeping ? Math.Round(creepPercent) : 0, creeping ? steps : 0, at);
    }

    /// <summary>То же по книге цен: история берётся из приходов книги (новая цена в книге на момент вызова ещё не лежит — до проведения прихода в приёмке).</summary>
    public static PriceRiseAlert? Evaluate(SupplierPriceBook book, string productId, string productName, string supplierId, string supplierName, double newPrice, DateTime at,
        ProcurementSettings settings) =>
        Evaluate(book.ReceiptHistory(productId, at.Date.AddDays(-Math.Max(settings.CreepDays, 90)), at.AddTicks(-1)), productId, productName, supplierId, supplierName, newPrice, at, settings);

    /// <summary>Подорожания по приходам за период (утренняя сводка и Telegram: «после прихода с другого устройства/сайта»). Каждая цена периода сравнивается с ценами того же
    /// товара ДО неё; по товару остаётся самое позднее подорожание. Сначала самые большие.</summary>
    public static List<PriceRiseAlert> RisesBetween(SupplierPriceBook book, DateTime from, DateTime to, ProcurementSettings settings)
    {
        var result = new Dictionary<string, PriceRiseAlert>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in book.ReceiptsBetween(from, to))
        {
            var history = book.ReceiptHistory(p.ProductId, p.At.Date.AddDays(-Math.Max(settings.CreepDays, 90)), p.At.AddTicks(-1));
            if (Evaluate(history, p.ProductId, p.ProductName, p.SupplierId, p.SupplierName, p.Price, p.At, settings) is { } alert)
                result[p.ProductId] = alert; // ReceiptsBetween отсортирован по времени — остаётся последнее
        }
        return result.Values.OrderByDescending(a => a.Percent).ThenBy(a => a.ProductName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // ------------------------------------------------------------------ наценка

    /// <summary>Целевая наценка, %: настройка категории (ShopAutomation) → наценка категории приёмки → общая «Наценка для всех». null — цели нет (советовать нечего).</summary>
    public static double? TargetMarkup(string? category, ShopAutomationData shop, ReceivingMarkupSettings receiving)
    {
        var cat = (category ?? "").Trim();
        if (cat.Length > 0 && shop.CategoryTargetMarkup.TryGetValue(cat, out var s) && s > 0)
            return s;
        if (cat.Length > 0 && receiving.CategoryPercents.TryGetValue(cat, out var r) && r > 0)
            return r;
        return receiving.DefaultPercent > 0 ? receiving.DefaultPercent : null;
    }

    /// <summary>Совет по наценке: текущая цена продажи при новой закупке даёт наценку ниже целевой, а предлагаемая цена выше текущей. null — совета нет. Цену продажи не меняет.</summary>
    public static MarkupAdvice? Markup(double newPurchase, double currentSale, double? targetMarkup, int niceStep)
    {
        if (!(newPurchase > 0) || !(currentSale > 0) || targetMarkup is not { } target || !(target > 0))
            return null;
        var current = ReceivingPricing.MarkupPercent(newPurchase, currentSale);
        if (current is not { } cur || cur + 0.005 >= target)
            return null;
        var suggested = PriceHints.NiceUp(newPurchase * (1 + target / 100.0), niceStep);
        if (suggested <= currentSale + 0.004)
            return null;
        return new MarkupAdvice(newPurchase, currentSale, cur, target, suggested);
    }
}
