using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Services;

/// <summary>2026-12-20 (ТЗ «Мясной отдел», М4): сбор данных для отчёта «Мясо» из того, что у владельца уже есть — каталог, продажи по товарам (серверный отчёт «Товары», <see cref="OwnerProductSales"/>) и туши сервера.
/// Порядок как у «Пополнения»: программа владельца — сначала сервер, локальная история запасной путь; касса — сначала своя история, а если она пуста — сервер.
/// Чеки с мясом известны только из локальной истории (серверный отчёт «Товары» чеки по товарам не отдаёт) — из сервера число чеков не берём и не выдумываем (<see cref="MeatReportInput.Receipts"/> = null).
/// 2026-12-20: проверено — серверная вкладка «Продажи» отдаёт только общее число чеков магазина (cards.transactions, <c>AnalyticsReportData.ServerFigures.ReceiptCount</c>), не «с мясом»; подставлять его в «Чеков» нельзя.
/// Поэтому у владельца (сервер) плитки «Чеков» и «Средний чек» скрыты, а в кассе (локальная история) — показаны.</summary>
public static class MeatReportLoader
{
    /// <summary>Только для тестов: продажи с сервера вместо запроса (null в ответе — сервер не ответил).</summary>
    internal static Func<DateTime, DateTime, CancellationToken, Task<IReadOnlyList<OwnerProductSales.Line>?>>? ServerOverride { get; set; }

    /// <summary>Только для тестов: строки локальной истории за промежуток [sinceUtc; untilUtc).</summary>
    internal static Func<DateTime, DateTime, List<(string SaleId, DateTime SoldAtUtc, string ProductName, double Quantity, double UnitPrice)>>? LocalOverride { get; set; }

    /// <summary>Только для тестов: скидки на чек (и оплата бонусами) по id продаж вместо таблицы ShiftSaleAdjustments.</summary>
    internal static Func<IReadOnlyCollection<string>, IReadOnlyDictionary<string, double>>? DiscountsOverride { get; set; }

    /// <summary>2026-12-23: только для тестов — строки возвратов этой кассы за промежуток [sinceUtc; untilUtc) вместо журнала возвратов.</summary>
    internal static Func<DateTime, DateTime, List<(string ProductName, double Quantity, decimal Amount)>>? ReturnsOverride { get; set; }

    internal static void ResetForTests()
    {
        ServerOverride = null;
        LocalOverride = null;
        DiscountsOverride = null;
        ReturnsOverride = null;
    }

    /// <summary>Снимок каталога для отчёта (вызывать с UI-потока: список каталога меняется там же).</summary>
    public static IReadOnlyList<MeatProductInfo> CatalogSnapshot() =>
        CatalogCacheService.Products.ToArray()
            .Select(p => new MeatProductInfo(p.Id ?? "", p.Title ?? "", (p.Category ?? "").Trim(), p.IsWeighted, (decimal)p.Quantity, (decimal)p.PurchasePrice))
            .ToList();

    public static async Task<MeatReportInput> LoadAsync(IReadOnlyList<MeatProductInfo> products, DateTime fromLocal, DateTime toLocal,
        IReadOnlyCollection<string> meatCategories, bool canSeePurchase, bool ownerFirstServer, CancellationToken ct)
    {
        var categories = new HashSet<string>(meatCategories.Select(MeatReportBuilder.Norm).Where(c => c.Length > 0), StringComparer.CurrentCultureIgnoreCase);
        var meatNames = new HashSet<string>(products.Where(p => categories.Contains(MeatReportBuilder.Norm(p.Category))).Select(p => MeatReportBuilder.Norm(p.Name)),
            StringComparer.CurrentCultureIgnoreCase);

        IReadOnlyList<MeatSaleLine>? sales = null;
        int? receipts = null;

        async Task<bool> TryServerAsync()
        {
            var lines = ServerOverride is { } over
                ? await over(fromLocal, toLocal, ct).ConfigureAwait(false)
                : await OwnerProductSales.LoadServerAsync(PosApp.SalesApi, fromLocal, toLocal, ct).ConfigureAwait(false);
            if (lines is null)
                return false;
            sales = lines.Select(l => new MeatSaleLine(l.ProductId, l.Name, (decimal)l.Quantity, (decimal)l.Revenue, (decimal)l.PurchasePrice, l.Cogs is { } cg ? (decimal)cg : null)).ToList();
            return true;
        }

        bool TryLocal()
        {
            try
            {
                var sinceUtc = fromLocal.Date.ToUniversalTime();
                var untilUtc = toLocal.Date.AddDays(1).ToUniversalTime();
                var rows = LocalOverride is { } over ? over(sinceUtc, untilUtc) : SoldLineItemsStore.LocalLinesBetween(sinceUtc, untilUtc);
                var meatRows = rows.Where(r => meatNames.Contains(MeatReportBuilder.Norm(r.ProductName))).ToList();
                if (meatRows.Count == 0)
                    return false;
                // 2026-12-22 (аудит №2, У-1): цена строки в истории уже без скидки на позицию; скидка на ВЕСЬ чек (и оплата бонусами) лежит отдельно —
                // делим её на строки чека пропорционально сумме строки (как сервер), иначе выручка мяса завышена.
                var factor = OrderDiscountFactors(rows, meatRows.Select(r => r.SaleId));
                var lines = meatRows.Select(r => new MeatSaleLine(null, r.ProductName, (decimal)r.Quantity,
                    (decimal)r.Quantity * (decimal)r.UnitPrice * (factor.TryGetValue(r.SaleId ?? "", out var f) ? f : 1m), 0m)).ToList();
                // 2026-12-23 (аудит №4 кассы, п. 6, Б-6): возвраты покупателей за период вычитаются (строка с минусом по тому же товару): продали 5 кг на 3000 и вернули — не «продано 5 кг».
                // Возвраты — из журнала возвратов этой кассы (как и продажи — её история). Тест с подменой истории без подмены возвратов журнал не читает.
                var returns = ReturnsOverride is { } ro ? ro(sinceUtc, untilUtc)
                    : LocalOverride is null ? SaleReturnLedger.RefundLinesBetween(new DateTimeOffset(sinceUtc, TimeSpan.Zero), new DateTimeOffset(untilUtc, TimeSpan.Zero))
                    : [];
                foreach (var back in returns.Where(b => meatNames.Contains(MeatReportBuilder.Norm(b.ProductName))))
                    lines.Add(new MeatSaleLine(null, back.ProductName, -(decimal)back.Quantity, -back.Amount, 0m));
                sales = lines;
                receipts = meatRows.Select(r => r.SaleId).Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"«Мясной отдел»: локальная история продаж не прочитана ({ex.GetType().Name}).", "WARNING");
                return false;
            }
        }

        // Пустой ответ сервера (не null) — «продаж нет» по-настоящему; null — связи нет, тогда идём по запасному пути.
        if (ownerFirstServer)
        {
            if (!await TryServerAsync().ConfigureAwait(false))
                TryLocal();
        }
        else if (!TryLocal())
            await TryServerAsync().ConfigureAwait(false);

        var carcasses = await MeatCarcassSource.LoadAsync(ct).ConfigureAwait(false);
        return new MeatReportInput(products, sales, receipts, meatCategories, carcasses, canSeePurchase);
    }

    /// <summary>2026-12-22 (аудит №2, У-1): доля, остающаяся у строк чека после скидки на чек: 1 − скидка / сумма строк чека (все строки чека за период, не только мясо).
    /// Скидки нет или не прочиталась — 1 (как раньше).</summary>
    private static Dictionary<string, decimal> OrderDiscountFactors(
        IEnumerable<(string SaleId, DateTime SoldAtUtc, string ProductName, double Quantity, double UnitPrice)> allRows, IEnumerable<string> saleIds)
    {
        var result = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var ids = saleIds.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count == 0)
            return result;
        IReadOnlyDictionary<string, double> discounts;
        try { discounts = DiscountsOverride is { } over ? over(ids) : ClientLoyaltyStore.DiscountsForSales(ids); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"«Мясной отдел»: скидки на чек не прочитаны ({ex.GetType().Name}) — выручка без их учёта.", "WARNING");
            return result;
        }
        var gross = allRows.Where(r => !string.IsNullOrEmpty(r.SaleId))
            .GroupBy(r => r.SaleId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(r => (decimal)r.Quantity * (decimal)r.UnitPrice), StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids)
        {
            if (!discounts.TryGetValue(id, out var d) || d <= 0 || !gross.TryGetValue(id, out var g) || g <= 0m)
                continue;
            result[id] = Math.Clamp(1m - (decimal)d / g, 0m, 1m);
        }
        return result;
    }
}
