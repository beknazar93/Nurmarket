namespace NurMarketKassa.Services;

/// <summary>2026-12-19 (аудит 19.12, быстродействие программы владельца): кэш готовых отчётов в памяти по ключу (период, компания). Свежий (младше срока жизни) — отдаётся сразу без похода
/// на сервер; устаревший остаётся и доступен через <see cref="TryGetAny"/> — чтобы показать прошлый результат, пока грузится новый. Ёмкость ограничена (старые вытесняются). Потокобезопасен.</summary>
public sealed class ReportCache<T>
{
    private readonly object _sync = new();
    private readonly Dictionary<string, (T Value, DateTime At)> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _ttl;
    private readonly int _capacity;
    private readonly Func<DateTime> _utcNow;

    public ReportCache(TimeSpan ttl, int capacity = 24, Func<DateTime>? utcNow = null)
    {
        _ttl = ttl;
        _capacity = Math.Max(1, capacity);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>Свежая запись (младше срока жизни).</summary>
    public bool TryGet(string key, out T value)
    {
        lock (_sync)
        {
            if (_items.TryGetValue(key, out var e) && _utcNow() - e.At <= _ttl)
            {
                value = e.Value;
                return true;
            }
        }
        value = default!;
        return false;
    }

    /// <summary>Запись любого возраста (для показа «прошлого» результата, пока идёт загрузка нового).</summary>
    public bool TryGetAny(string key, out T value, out DateTime atUtc)
    {
        lock (_sync)
        {
            if (_items.TryGetValue(key, out var e))
            {
                value = e.Value;
                atUtc = e.At;
                return true;
            }
        }
        value = default!;
        atUtc = default;
        return false;
    }

    public void Set(string key, T value)
    {
        lock (_sync)
        {
            _items[key] = (value, _utcNow());
            while (_items.Count > _capacity)
            {
                var oldest = _items.MinBy(p => p.Value.At).Key;
                _items.Remove(oldest);
            }
        }
    }

    public void Clear()
    {
        lock (_sync)
            _items.Clear();
    }
}
