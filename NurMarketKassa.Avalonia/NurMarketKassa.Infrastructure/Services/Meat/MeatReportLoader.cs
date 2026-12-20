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

    internal static void ResetForTests()
    {
        ServerOverride = null;
        LocalOverride = null;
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
            sales = lines.Select(l => new MeatSaleLine(l.ProductId, l.Name, (decimal)l.Quantity, (decimal)l.Revenue, (decimal)l.PurchasePrice)).ToList();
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
                sales = meatRows.Select(r => new MeatSaleLine(null, r.ProductName, (decimal)r.Quantity, (decimal)r.Quantity * (decimal)r.UnitPrice, 0m)).ToList();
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
}
