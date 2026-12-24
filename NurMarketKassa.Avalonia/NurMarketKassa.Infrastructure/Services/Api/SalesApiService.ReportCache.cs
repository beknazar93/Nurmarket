using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services.Api;

/// <summary>2026-09-29, «увеличь скорость загрузки аналитики»: общий кэш отчётов сервера
/// (analytics/market/?tab=sales|products) на короткое время.
///
/// Один и тот же отчёт за один и тот же период окна запрашивали по нескольку раз подряд: «Финансы»
/// и «Аналитика» — вкладку «Товары» дважды (топ и ABC), «Продажи» — тоже дважды, «Сводка», ABC и
/// выгрузка — ещё раз; у большого магазина вкладка «Товары» за год — 3 МБ и несколько секунд.
/// Теперь одинаковые запросы, идущие одновременно, превращаются в один, а возврат к уже открытому
/// периоду показывает цифры сразу.
///
/// Свежесть: период, в который входит сегодня, — 15 с (меньше, чем «Сводка» обновляется сама — 20 с,
/// поэтому её живое обновление всегда ходит на сервер); прошедшие периоды — 10 мин. Любая продажа,
/// возврат или операция на этой кассе (PosDataEvents.SalesChanged) сбрасывает отчёты периодов по сегодня (2026-12-22: прошедшие остаются),
/// кнопка «Обновить» — весь кэш. Ошибка или отмена в кэше не остаются.</summary>
public sealed partial class SalesApiService
{
    private static readonly ConcurrentDictionary<string, (DateTime AtUtc, Task<JsonElement> Task)> ReportCache = new();
    // 2026-11-05 (аудит №4, Л4-13): было 24 ответа (вкладка «Товары» с limit=10000 — тяжёлая); предел 8, просроченные убираются при каждой записи.
    // 2026-12-22 (повторный аудит 22.12, п. 10): 8 мало — «Месяц» в «Аналитике» кладёт до 31 дневного отчёта товаров (дни небольшие), и каждый следующий
    // вход качал их заново. Теперь 40; прошедшие дни живут 30 минут (они не меняются), период по сегодня — по-прежнему 15 с.
    private const int ReportCacheLimit = 40;
    private static readonly TimeSpan PastReportTtl = TimeSpan.FromMinutes(30);

    static SalesApiService()
    {
        // 2026-12-22 (аудит программы владельца 22.12, «Оптимизация»): продажа сбрасывает только отчёты периодов, в которые входит сегодня; прошедшие периоды
        // от новой продажи не меняются — раньше любая чужая продажа (сигнал раз в 5 с) выбрасывала весь кэш, и тяжёлые отчёты за месяц качались заново.
        PosDataEvents.SalesChanged += () => InvalidateCurrentReports(DateTime.Today);
    }

    /// <summary>Сбросить кэш отчётов — «Обновить» в окнах аналитики.</summary>
    public static void InvalidateReportCache()
    {
        ReportCache.Clear();
        PnlCache.Invalidate(); // 2026-12-23 (аудит владельца №6, п. 2): «Обновить» — и отчёт «Прибыль» (pnl) с сервера заново
    }

    /// <summary>2026-12-22: убрать из кэша отчёты, чей период доходит до <paramref name="today"/> (и записи с непонятным ключом); вернуть, сколько убрано.</summary>
    internal static int InvalidateCurrentReports(DateTime today)
    {
        var removed = 0;
        foreach (var kv in ReportCache.ToList())
        {
            var parts = kv.Key.Split('|');
            var past = parts.Length >= 3 && DateTime.TryParseExact(parts[2], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var to) && to.Date < today.Date;
            if (!past && ReportCache.TryRemove(kv))
                removed++;
        }
        return removed;
    }

    /// <summary>Только для тестов: положить готовый ответ в кэш и проверить, лежит ли он там.</summary>
    internal static void SeedReportCacheForTests(string tab, DateTime from, DateTime to) =>
        ReportCache[string.Create(CultureInfo.InvariantCulture, $"{tab}|{from:yyyy-MM-dd}|{to:yyyy-MM-dd}")] = (DateTime.UtcNow, Task.FromResult(default(JsonElement)));

    internal static bool IsReportCachedForTests(string tab, DateTime from, DateTime to) =>
        ReportCache.ContainsKey(string.Create(CultureInfo.InvariantCulture, $"{tab}|{from:yyyy-MM-dd}|{to:yyyy-MM-dd}"));

    private Task<JsonElement> CachedReportAsync(string tab, DateTime from, DateTime to, CancellationToken ct, bool withoutStock = false)
    {
        var fullKey = string.Create(CultureInfo.InvariantCulture, $"{tab}|{from:yyyy-MM-dd}|{to:yyyy-MM-dd}");
        // 2026-11-26: ответ без остатков (include_stock=0) — отдельная запись кэша; готовый полный ответ за тот же период годится и для него (он шире).
        var key = withoutStock ? fullKey + "|nostock" : fullKey;
        var ttl = to.Date >= DateTime.Today ? TimeSpan.FromSeconds(15) : PastReportTtl;
        var now = DateTime.UtcNow;
        if (withoutStock
            && ReportCache.TryGetValue(fullKey, out var fullHit)
            && now - fullHit.AtUtc < ttl
            && !fullHit.Task.IsFaulted
            && !fullHit.Task.IsCanceled)
            return fullHit.Task.WaitAsync(ct);
        if (ReportCache.TryGetValue(key, out var hit)
            && now - hit.AtUtc < ttl
            && !hit.Task.IsFaulted
            && !hit.Task.IsCanceled)
            return hit.Task.WaitAsync(ct);

        var qs = new Dictionary<string, string>
        {
            ["tab"] = tab,
            ["period_start"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["period_end"] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
        // 2026-10-20, живой аудит владельца: сервер стал отдавать во вкладке «Товары» только 20 строк top_by_revenue —
        // ABC в «Продажах и финансах» и в Word считался по 20 товарам из 47 («все 20»). Сайт для полного списка
        // передаёт limit (фильтр «limit» в аналитике сайта) — просим все проданные товары периода.
        if (tab == "products")
            qs["limit"] = "all"; // 2026-12-20 (ответ Умара): по умолчанию сервер отдаёт 20 строк, полный список — limit=all
        if (withoutStock)
            qs["include_stock"] = "0";
        // Запрос не привязан к токену одного окна: его ждут и другие. Окно, сменившее период, просто
        // перестаёт ждать (WaitAsync), а ответ остаётся в кэше — вернуться к периоду можно мгновенно.
        var task = GetRetryingThrottleAsync("api/main/analytics/market/", qs, CancellationToken.None);
        var entry = (now, task);
        ReportCache[key] = entry;
        _ = task.ContinueWith(
            _ => ReportCache.TryRemove(new KeyValuePair<string, (DateTime, Task<JsonElement>)>(key, entry)),
            CancellationToken.None,
            TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        foreach (var stale in ReportCache.Where(kv => now - kv.Value.AtUtc > PastReportTtl && kv.Value.Task.IsCompleted).ToList())
            ReportCache.TryRemove(stale);
        if (ReportCache.Count > ReportCacheLimit)
        {
            foreach (var old in ReportCache.OrderBy(kv => kv.Value.AtUtc).Take(ReportCache.Count - ReportCacheLimit).ToList())
                ReportCache.TryRemove(old);
        }

        return task.WaitAsync(ct);
    }
}
