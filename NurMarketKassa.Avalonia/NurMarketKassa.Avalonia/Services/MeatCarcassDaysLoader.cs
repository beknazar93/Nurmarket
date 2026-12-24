using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NurMarketKassa.AvaloniaHost;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-12-22 (ТЗ «Туши по описанию владельца», п. 9 «по дням»): чеки периода → состав каждого (<see cref="SaleDetailCache"/>, повторно не качается) → <see cref="MeatCarcassDaysBuilder"/>.
/// Отдельного отчёта по дням у сервера нет, а список чеков (pos/sales/) строк с allocations не отдаёт, поэтому запросов — по одному на чек: загрузка только по кнопке, только за выбранный период и не больше <see cref="MaxReceipts"/> самых свежих чеков
/// (больше — отчёт помечается «учтены последние N чеков»). Офлайн-чеки (ещё не на сервере) не учитываются — партий у них нет.</summary>
public static class MeatCarcassDaysLoader
{
    // 2026-12-23 (аудит владельца №5, п. 8): было 200 чеков (3 страницы) — за неделю-месяц у живого магазина отчёт почти всегда неполный.
    // Теперь страницы листаются до конца периода, потолок — 1000 чеков (13 страниц по 80); больше — та же пометка «по последним N чекам».
    // Состав чека кэшируется (SaleDetailCache): повторная загрузка того же периода сеть почти не трогает.
    public const int MaxReceipts = 1000;
    private const int MaxPages = (MaxReceipts + 79) / 80; // по 80 чеков (ReceiptHistoryService.PageSize)

    /// <summary>2026-12-23 (аудит владельца №6, п. 1): таймаут на один чек (с повторами SaleDetailCache), а не 120 с на всю загрузку.</summary>
    public static readonly TimeSpan PerReceiptTimeout = TimeSpan.FromSeconds(30);

    private const int BulkPageSize = 500;

    /// <summary>2026-12-23 (выкатка сервера 24.12): чеки периода со строками одним списком <c>GET pos/sales/?allocations=1</c> (по 500 на страницу, не больше <see cref="MaxReceipts"/>).
    /// null — сервер строк в списке не отдал (старый сервер), нет связи или ошибка: тогда прежний путь (состав каждого чека отдельно). Сбой не теряет данные — просто медленный путь.</summary>
    private static async Task<(List<MeatCarcassSaleInput> Sales, bool Truncated)?> TryBulkAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        if (NurCrmReportsApi.ClientResolver?.Invoke() is not { AccessToken.Length: > 0 } api)
            return null;
        var toExclusive = to.Date.AddDays(1);
        var all = new List<MeatCarcassSaleInput>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            for (var page = 1; ; page++)
            {
                var query = new Dictionary<string, string>
                {
                    ["page"] = page.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["page_size"] = BulkPageSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["date_from"] = from.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    ["date_to"] = toExclusive.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    [MeatCarcassSalesBulk.AllocationsParam] = "1",
                };
                var data = await api.GetAsync("api/main/pos/sales/", query, ct).ConfigureAwait(false);
                var rows = NurMarketApiClient.UnwrapList(data);
                if (rows.Count == 0)
                    return (all, false);
                if (MeatCarcassSalesBulk.FromRows(rows, from.Date, toExclusive, ReceiptHistoryService.SaleTime) is not { } sales)
                {
                    PosLogger.Log("«По тушам» по дням: сервер не отдал строки чеков в списке (allocations=1) — состав чеков качается по одному.", "INFO");
                    return null;
                }
                var added = 0;
                foreach (var s in sales)
                    if (PosSaleRowFormatter.TrySaleId(s.Sale) is not { Length: > 0 } id || seen.Add(id))
                    {
                        all.Add(s);
                        added++;
                    }
                if (all.Count >= MaxReceipts)
                    return (all.OrderByDescending(s => s.SoldAtLocal).Take(MaxReceipts).ToList(), true);
                if (rows.Count < BulkPageSize || added == 0)
                    return (all, false);
                // страница за последней сервер может отвечать ошибкой — по count видно, что дальше страниц нет
                if (data.ValueKind == System.Text.Json.JsonValueKind.Object && data.TryGetProperty("count", out var countEl) && countEl.ValueKind == System.Text.Json.JsonValueKind.Number && countEl.TryGetInt32(out var count) && page * BulkPageSize >= count)
                    return (all, false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"«По тушам» по дням: список чеков со строками не получен ({ex.GetType().Name}) — состав чеков качается по одному.", "WARNING");
            return null;
        }
    }

    /// <summary>Отмена <paramref name="ct"/> во время скачивания составов не бросает исключение: возвращаются дни по уже скачанным чекам с <see cref="MeatCarcassDays.Interrupted"/>.</summary>
    public static async Task<MeatCarcassDays> LoadAsync(DateTime from, DateTime to, IReadOnlyCollection<string> carcassNumbers, bool canSeePurchase,
        IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        // 2026-12-23 (выкатка сервера 24.12): новый сервер отдаёт строки чеков прямо в списке (pos/sales/?allocations=1) — одна страница на 500 чеков вместо запроса на каждый чек
        if (await TryBulkAsync(from, to, ct).ConfigureAwait(false) is { } bulk)
        {
            progress?.Report((bulk.Sales.Count, bulk.Sales.Count));
            return MeatCarcassDaysBuilder.Build(bulk.Sales, carcassNumbers, canSeePurchase, bulk.Truncated, ServerCarcasses.NumberOf) with { Planned = bulk.Sales.Count };
        }
        var limited = false;
        var entries = await ReceiptHistoryService.LoadRangeAsync(from.Date, to.Date.AddDays(1), MaxPages, ct, () => limited = true).ConfigureAwait(false);
        var live = entries.Where(e => !e.IsLocal && !ReceiptHistoryService.IsReturnedOrCanceled(e)).ToList();
        var take = live.Take(MaxReceipts).ToList();
        var truncated = limited || live.Count > take.Count;

        // 2026-12-23 (аудит владельца №6, п. 1): свой SemaphoreSlim(8) убран — потоков столько, сколько пускает общий ApiThrottle; таймаут — на каждый чек.
        var got = await MeatCarcassDaysFetch.RunAsync(take, async (e, t) =>
            {
                var json = await SaleDetailCache.GetWithRetryAsync(e.Id, t).ConfigureAwait(false);
                var credit = string.Equals(e.PaymentMethod?.Trim(), "debt", StringComparison.OrdinalIgnoreCase) || string.Equals(e.Status, "debt", StringComparison.OrdinalIgnoreCase);
                return new MeatCarcassSaleInput(e.CreatedAt, json, e.IsPartiallyReturned, credit);
            }, ApiThrottle.BulkParallel, PerReceiptTimeout, progress, ct,
            (e, ex) => PosLogger.Log($"«По тушам» по дням: чек {e.Id} пропущен ({SaleDetailCache.Describe(ex)}).", "WARNING")).ConfigureAwait(false);

        // 2026-12-22 (ревью Н-29): пропущенные чеки считаются — экран пишет «не загружено N чеков», а не показывает день как полный
        return MeatCarcassDaysBuilder.Build(got.Sales, carcassNumbers, canSeePurchase, truncated, ServerCarcasses.NumberOf) with { Failed = got.Failed, Interrupted = got.Interrupted, Planned = got.Planned };
    }
}
