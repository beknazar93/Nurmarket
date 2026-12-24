using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NurMarketKassa.AvaloniaHost;
using NurMarketKassa.AvaloniaHost.Services;

namespace NurMarketKassa.Services;

/// <summary>2026-12-20 (баг владельца: прибыль по партиям): загружает партии товара и его продажи за период и собирает <see cref="BatchProfitReport"/>.
/// Один общий загрузчик для «Разбора товара» и окна «Партии». Чеки периода — список «История чеков» (кэшируется на 2 минуты, чтобы два окна подряд не листали его заново),
/// состав — <see cref="SaleDetailCache"/> (чеки не перекачиваются). Число чеков ограничено: больше <see cref="MaxReceipts"/> — берутся самые свежие и отчёт помечается «Truncated».</summary>
public static class ProductBatchProfitLoader
{
    public const int MaxReceipts = 400;
    private const int MaxPages = 8; // по 80 чеков (ReceiptHistoryService.PageSize) — с запасом на возвращённые
    private static readonly TimeSpan ListTtl = TimeSpan.FromMinutes(2);
    private static readonly object Gate = new();
    private static (string Company, DateTime From, DateTime To, DateTime At, List<ReceiptHistoryEntry> Entries, bool Limited)? _list;

    /// <summary>Нужен ли вид «По партиям»: партии включены у компании.</summary>
    public static bool Available => ServerStock.BatchesOn;

    /// <summary>Начало «за всё время»: итоги берутся из полей партий товара (products/{id}/batches/), а не из отчёта за период.</summary>
    public static readonly DateTime AllTime = DateTime.MinValue;

    public static async Task<BatchProfitReport> LoadAsync(string productId, DateTime from, DateTime toExclusive, CancellationToken ct)
    {
        // 2026-12-21 (ответ Умара): при признаке batch_profit прибыль по партиям считает сервер (analytics/batches/ за период) — без чеков и без лимита 400
        if (ServerStock.BatchProfitOn)
        {
            // 2026-12-21: тот же запрос партий товара нужен и для поставщика/номера партии в строках — берём его один раз
            var known = await TryBatchesAsync(productId, ct).ConfigureAwait(false);
            if (await FromServerAsync(productId, known, from, toExclusive, ct).ConfigureAwait(false) is { } server)
                return server;
            return await FromReceiptsAsync(productId, known, from, toExclusive, ct).ConfigureAwait(false);
        }
        var batches = await StockServerApi.BatchesAsync(productId, false, null, ct).ConfigureAwait(false);
        return await FromReceiptsAsync(productId, batches, from, toExclusive, ct).ConfigureAwait(false);
    }

    /// <summary>То же, когда партии товара уже загружены (окно «Партии» их показывает) — лишнего запроса партий нет.
    /// <paramref name="from"/> = <see cref="AllTime"/> — «за всё время»: из новых полей самих партий.</summary>
    public static async Task<BatchProfitReport> LoadAsync(string productId, IReadOnlyList<StockBatch> batches, DateTime from, DateTime toExclusive, CancellationToken ct)
    {
        if (ServerStock.BatchProfitOn)
        {
            if (from == AllTime && BatchProfit.HasServerFigures(batches))
                return BatchProfit.FromServerBatches(batches);
            if (from != AllTime && await FromServerAsync(productId, batches, from, toExclusive, ct).ConfigureAwait(false) is { } server)
                return server;
        }
        if (from == AllTime)
            from = DateTime.Today.AddDays(-89); // без серверных итогов «всё время» из чеков не собрать — берём последние 90 дней
        return await FromReceiptsAsync(productId, batches, from, toExclusive, ct).ConfigureAwait(false);
    }

    /// <summary>Партии товара; не пришли (сбой связи) — пустой список: строки отчёта тогда без поставщика, но отчёт показывается.</summary>
    private static async Task<IReadOnlyList<StockBatch>> TryBatchesAsync(string productId, CancellationToken ct)
    {
        try
        {
            return await StockServerApi.BatchesAsync(productId, false, null, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Партии товара для отчёта не получены ({ex.Message}).", "WARNING");
            return Array.Empty<StockBatch>();
        }
    }

    private static async Task<BatchProfitReport?> FromServerAsync(string productId, IReadOnlyList<StockBatch> known, DateTime from, DateTime toExclusive, CancellationToken ct)
    {
        try
        {
            var fetch = await StockServerApi.BatchProfitAsync(from, toExclusive.AddDays(-1), productId, ct: ct).ConfigureAwait(false);
            return BatchProfit.FromAnalyticsRows(fetch.Rows, fetch.Truncated, fetch.Totals, known);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (StockServerApi.BatchProfitFallbackAllowed(ex, out var denied))
        {
            // 2026-12-21 (проверка): 403 — прибыль скрыта сервером намеренно: пустой отчёт «Нет права», запасной путь из чеков НЕ запускается (в чеках она видна)
            if (denied)
                return new BatchProfitReport { FromServer = true, AccessDenied = true };
            PosLogger.Log($"Отчёт сервера «прибыль по партиям» не получен ({ex.Message}) — собираю из чеков.", "WARNING");
            return null;
        }
    }

    private static async Task<BatchProfitReport> FromReceiptsAsync(string productId, IReadOnlyList<StockBatch> batches, DateTime from, DateTime toExclusive, CancellationToken ct)
    {
        var (entries, limited) = await ReceiptsAsync(from, toExclusive, ct).ConfigureAwait(false);

        var live = entries.Where(e => !ReceiptHistoryService.IsReturnedOrCanceled(e)).ToList();
        var truncated = live.Count > MaxReceipts || limited; // 2026-12-20: и когда список чеков упёрся в лимит страниц
        var take = live.Take(MaxReceipts).ToList();
        var pieceOption = LocalProductRepository.Instance.TryGetTileBySku(productId)?.PieceOption; // 2026-12-22 (Н-20): упаковка товара; поиск в фоне безопасен (под замком кэша)

        using var gate = new SemaphoreSlim(6);
        var slices = await Task.WhenAll(take.Select(async e =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var json = await SaleDetailCache.GetWithRetryAsync(e.Id, ct).ConfigureAwait(false);
                return BatchProfit.SlicesOf(json, productId, e.IsPartiallyReturned, IsCredit(e), pieceOption).ToList(); // 2026-12-22 (Н-20): штуки из пачки — в пачках, как партии
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Прибыль по партиям: чек {e.Id} пропущен ({SaleDetailCache.Describe(ex)}).", "WARNING");
                return new List<BatchSaleSlice>();
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);

        return BatchProfit.Build(batches, slices.SelectMany(x => x), truncated, take.Count);
    }

    /// <summary>Продажа в долг: способ оплаты «debt» или статус «debt».</summary>
    private static bool IsCredit(ReceiptHistoryEntry e) =>
        string.Equals(e.PaymentMethod?.Trim(), "debt", StringComparison.OrdinalIgnoreCase) || string.Equals(e.Status, "debt", StringComparison.OrdinalIgnoreCase);

    private static async Task<(List<ReceiptHistoryEntry> Entries, bool Limited)> ReceiptsAsync(DateTime from, DateTime toExclusive, CancellationToken ct)
    {
        // 2026-12-20 (проверка): ключ кэша включает компанию — после смены компании чужой список чеков не подставляется
        var company = CompanyInfoService.LastCompany?.Id ?? "";
        lock (Gate)
        {
            if (_list is { } c && c.Company == company && c.From == from && c.To == toExclusive && DateTime.UtcNow - c.At < ListTtl)
                return (c.Entries, c.Limited);
        }
        var limited = false;
        var fresh = await ReceiptHistoryService.LoadRangeAsync(from, toExclusive, MaxPages, ct, () => limited = true).ConfigureAwait(false);
        lock (Gate)
            _list = (company, from, toExclusive, DateTime.UtcNow, fresh, limited);
        return (fresh, limited);
    }
}
