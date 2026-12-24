using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NurMarketKassa.Services;

/// <summary>2026-12-23 (выкатка сервера 24.12): список <c>GET pos/sales/?allocations=1</c> отдаёт строки чеков (items[] с allocations и carcass_id) прямо в списке —
/// за составом каждого чека ходить не нужно. Старый сервер параметр не знает и строк в списке не отдаёт — тогда null и прежний путь (по чеку).</summary>
public static class MeatCarcassSalesBulk
{
    public const string AllocationsParam = "allocations";

    /// <summary>Чеки страницы списка → вход «По дням». null — хоть у одного чека нет items[] (сервер параметр не понял). Черновики (status new), отменённые/возвращённые
    /// и чеки вне [from; toExclusive) пропускаются, как в ReceiptHistoryService.LoadRangeAsync.</summary>
    public static List<MeatCarcassSaleInput>? FromRows(IEnumerable<JsonElement> rows, DateTime from, DateTime toExclusive, Func<JsonElement, DateTime?> saleTime)
    {
        var list = new List<MeatCarcassSaleInput>();
        foreach (var row in rows)
        {
            if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return null;
            var status = (row.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String ? st.GetString() ?? "" : "").Trim().ToLowerInvariant();
            if (status is "new" or "canceled" or "cancelled" or "returned" or "refunded")
                continue;
            if (saleTime(row) is not { } at || at < from || at >= toExclusive)
                continue;
            var returnStatus = (row.TryGetProperty("return_status", out var rs) && rs.ValueKind == JsonValueKind.String ? rs.GetString() ?? "" : "").Trim().ToLowerInvariant();
            var method = (row.TryGetProperty("payment_method", out var pm) && pm.ValueKind == JsonValueKind.String ? pm.GetString() ?? "" : "").Trim().ToLowerInvariant();
            list.Add(new MeatCarcassSaleInput(at, row.Clone(), status == "partially_returned" || returnStatus == "partial", method == "debt" || status == "debt"));
        }
        return list;
    }
}

/// <summary>Итог скачивания составов чеков для «По дням»: скачанные чеки (в порядке списка), сколько не загрузилось, прервана ли загрузка.</summary>
public sealed record MeatCarcassDaysFetchResult(IReadOnlyList<MeatCarcassSaleInput> Sales, int Failed, bool Interrupted, int Planned);

/// <summary>2026-12-23 (аудит владельца №6, п. 1): скачивание составов чеков для «По тушам → По дням».
/// Было: Task.WhenAll на все чеки (до 1000) со своим SemaphoreSlim(8) и одним таймаутом 120 с на всю загрузку — общий ApiThrottle всё равно пускает 3 запроса сразу,
/// за месяц загрузка упиралась в 120 с, и при обрыве на экране было «Загрузка прервана» без единого дня.
/// Теперь: столько потоков, сколько пускает общий ограничитель (<c>ApiThrottle.BulkParallel</c>); таймаут — на каждый чек (просроченный чек считается «не загружен»);
/// после каждого чека — прогресс «N из M»; при отмене или обрыве связи (подряд <see cref="BreakAfterFailures"/> неудач) — то, что уже скачано, с признаком «прервано».</summary>
public static class MeatCarcassDaysFetch
{
    /// <summary>Столько неудач подряд — считаем, что связь оборвалась, и показываем уже скачанное.</summary>
    public const int BreakAfterFailures = 12;

    public static async Task<MeatCarcassDaysFetchResult> RunAsync<T>(IReadOnlyList<T> items, Func<T, CancellationToken, Task<MeatCarcassSaleInput?>> fetch,
        int workers, TimeSpan perRequest, IProgress<(int Done, int Total)>? progress, CancellationToken ct, Action<T, Exception>? onError = null)
    {
        var results = new MeatCarcassSaleInput?[items.Count];
        var next = -1;
        var done = 0;
        var failed = 0;
        var streak = 0;
        var broken = 0;
        progress?.Report((0, items.Count));

        async Task Worker()
        {
            while (!ct.IsCancellationRequested && Volatile.Read(ref broken) == 0)
            {
                var i = Interlocked.Increment(ref next);
                if (i >= items.Count)
                    return;
                MeatCarcassSaleInput? sale = null;
                using (var one = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    one.CancelAfter(perRequest);
                    try
                    {
                        sale = await fetch(items[i], one.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        return; // отмена: этот чек не считается ни скачанным, ни «не загружен»
                    }
                    catch (Exception ex)
                    {
                        onError?.Invoke(items[i], ex); // в т. ч. таймаут одного чека
                    }
                }
                results[i] = sale;
                if (sale is null)
                {
                    Interlocked.Increment(ref failed);
                    if (Interlocked.Increment(ref streak) >= BreakAfterFailures)
                        Interlocked.Exchange(ref broken, 1);
                }
                else
                {
                    Interlocked.Exchange(ref streak, 0);
                }
                progress?.Report((Interlocked.Increment(ref done), items.Count));
            }
        }

        var pool = new List<Task>();
        for (var w = 0; w < Math.Max(1, workers); w++)
            pool.Add(Worker());
        await Task.WhenAll(pool).ConfigureAwait(false);

        var sales = new List<MeatCarcassSaleInput>();
        foreach (var s in results)
            if (s is not null)
                sales.Add(s);
        var interrupted = ct.IsCancellationRequested || broken != 0;
        return new MeatCarcassDaysFetchResult(sales, failed, interrupted && Volatile.Read(ref done) < items.Count, items.Count);
    }
}
