using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-12-23 (аудит владельца №6, п. 2): кэш «один запрос на ключ» — свежий результат (младше срока жизни) отдаётся сразу, а пока запрос идёт,
/// все, кто попросил тот же ключ, ждут ОДИН общий запрос (а не шлют свои). Неудачный запрос в кэше не остаётся. Запрос не привязан к отмене первого
/// попросившего: каждый ждёт со своей отменой, а сам запрос ограничен своим таймаутом. Потокобезопасен.</summary>
public sealed class SharedRequestCache<T>
{
    private readonly object _sync = new();
    private readonly Dictionary<string, (Task<T> Task, DateTime At)> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _ttl;
    private readonly int _capacity;
    private readonly Func<DateTime> _utcNow;
    private long _generation;

    public SharedRequestCache(TimeSpan ttl, int capacity = 32, Func<DateTime>? utcNow = null)
    {
        _ttl = ttl;
        _capacity = Math.Max(1, capacity);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public Task<T> GetAsync(string key, Func<CancellationToken, Task<T>> load, TimeSpan requestTimeout, CancellationToken ct)
    {
        Task<T> task;
        lock (_sync)
        {
            if (!_items.TryGetValue(key, out var e) || (e.Task.IsCompleted && _utcNow() - e.At > _ttl))
            {
                var gen = _generation;
                task = Start(load, requestTimeout);
                _items[key] = (task, _utcNow());
                while (_items.Count > _capacity)
                    _items.Remove(_items.MinBy(p => p.Value.At).Key);
                // неудача (ошибка, таймаут) — убрать, следующий попросивший спросит сервер заново
                _ = task.ContinueWith(t =>
                {
                    lock (_sync)
                        if (_generation == gen && _items.TryGetValue(key, out var cur) && ReferenceEquals(cur.Task, t))
                            _items.Remove(key);
                }, CancellationToken.None, TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            else
            {
                task = e.Task;
            }
        }
        return task.WaitAsync(ct);
    }

    private static async Task<T> Start(Func<CancellationToken, Task<T>> load, TimeSpan requestTimeout)
    {
        using var cts = new CancellationTokenSource(requestTimeout);
        await Task.Yield();
        return await load(cts.Token).ConfigureAwait(false);
    }

    /// <summary>F5 / «Обновить»: следующий запрос — к серверу. Уже идущие запросы доигрывают, но в кэш новым ключом не попадают.</summary>
    public void Clear()
    {
        lock (_sync)
        {
            _generation++;
            _items.Clear();
        }
    }

    public int Count
    {
        get
        {
            lock (_sync)
                return _items.Count;
        }
    }
}

/// <summary>2026-12-23 (аудит владельца №6, п. 2): отчёт сервера «Прибыль» (<c>GET api/main/analytics/pnl/</c>) за один период запрашивали шесть мест
/// («Финансы», «Прибыль и деньги» с прошлым периодом, «Зарплата от прибыли», «По категориям» с прошлым периодом, «Окупаемость», выгрузка) — каждое своим запросом до 60 с.
/// Теперь общий кэш по ключу «период + параметры» на 60 с и один общий запрос на всех, кто попросил одно и то же одновременно.
/// Сброс — F5 и «Обновить» (через <see cref="Api.SalesApiService.InvalidateReportCache"/> и оболочку владельца), смена компании.</summary>
public static class PnlCache
{
    public const string Path = "api/main/analytics/pnl/";
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);
    private static readonly SharedRequestCache<JsonElement> Cache = new(Ttl);

    static PnlCache()
    {
        CompanyInfoService.CompanyChanged += _ => Invalidate();
    }

    public static void Invalidate() => Cache.Clear();

    /// <summary>Стандартные параметры периода: <c>date_from/date_to</c> (как у всех вызовов), без лишних фильтров.</summary>
    public static Dictionary<string, string> Query(DateTime from, DateTime to) => new()
    {
        ["date_from"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["date_to"] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };

    /// <summary>Ключ: компания (по токену — другой вход не видит чужое) + все параметры запроса по порядку имён.
    /// <c>period_start/period_end</c>, равные <c>date_from/date_to</c> («По категориям» шлёт оба набора, см. CategoryAnalyticsData.PnlQuery), — тот же период, в ключ не входят.</summary>
    internal static string Key(string? token, IReadOnlyDictionary<string, string> query)
    {
        bool Same(string a, string b) => query.TryGetValue(a, out var x) && query.TryGetValue(b, out var y) && x == y;
        var parts = query
            .Where(p => !(p.Key == "period_start" && Same("period_start", "date_from")) && !(p.Key == "period_end" && Same("period_end", "date_to")))
            .OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value);
        return (token?.Length > 16 ? token[^16..] : token ?? "") + "|" + string.Join("&", parts);
    }

    public static Task<JsonElement> GetAsync(NurMarketApiClient api, DateTime from, DateTime to, CancellationToken ct) => GetAsync(api, Query(from, to), ct);

    public static Task<JsonElement> GetAsync(NurMarketApiClient api, IReadOnlyDictionary<string, string> query, CancellationToken ct)
    {
        var copy = new Dictionary<string, string>(query);
        return Cache.GetAsync(Key(api.AccessToken, copy), t => api.RequestAsync(HttpMethod.Get, Path, null, copy, t, RequestTimeout), RequestTimeout, ct);
    }
}
