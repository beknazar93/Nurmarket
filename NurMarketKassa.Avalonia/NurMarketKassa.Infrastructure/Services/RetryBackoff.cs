namespace NurMarketKassa.Services;

/// <summary>2026-12-10 (жалоба бэкенда: касса по 85 раз в минуту и тысячи раз в день повторяет запросы, на которые сервер отвечает 400 — «нет открытой смены» у очереди чеков,
/// «смена уже закрыта» у очереди закрытий): пауза между повторами одной записи очереди. Записи НЕ удаляются — деньги и чеки остаются; касса лишь перестаёт долбить сервер
/// тем же запросом: 30 с, 1, 2, 5, затем не чаще раза в 10 минут. Состояние в памяти (после перезапуска кассы первая попытка идёт сразу — это нормально).
/// <c>context</c> — признак, при смене которого ждать больше не нужно (для чеков — номер открытой смены: смену открыли — повтор сразу).</summary>
internal sealed class RetryBackoff
{
    /// <summary>Паузы по номеру подряд идущего отказа; последняя — потолок.</summary>
    internal static readonly TimeSpan[] DefaultSteps =
    {
        TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10),
    };

    private sealed record State(int Failures, DateTime NextUtc, string? Context);

    private readonly object _gate = new();
    private readonly Dictionary<string, State> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan[] _steps;

    public RetryBackoff(TimeSpan[]? steps = null) => _steps = steps is { Length: > 0 } ? steps : DefaultSteps;

    /// <summary>Записать очередной отказ; возвращает паузу до следующей попытки.</summary>
    public TimeSpan RecordFailure(string key, DateTime nowUtc, string? context = null)
    {
        lock (_gate)
        {
            var failures = _states.TryGetValue(key, out var old) ? old.Failures + 1 : 1;
            var pause = _steps[Math.Min(failures - 1, _steps.Length - 1)];
            _states[key] = new State(failures, nowUtc + pause, context);
            return pause;
        }
    }

    /// <summary>Рано ли ещё пробовать эту запись. Контекст изменился (например, открыли смену) — ждать не нужно.</summary>
    public bool IsWaiting(string key, DateTime nowUtc, string? context = null)
    {
        lock (_gate)
        {
            if (!_states.TryGetValue(key, out var s))
                return false;
            if (!string.Equals(s.Context, context, StringComparison.Ordinal))
            {
                _states.Remove(key);
                return false;
            }

            return nowUtc < s.NextUtc;
        }
    }

    public void Clear(string key)
    {
        lock (_gate)
            _states.Remove(key);
    }

    public void ClearAll()
    {
        lock (_gate)
            _states.Clear();
    }

    /// <summary>Сколько записей сейчас ждут (для тестов и журнала).</summary>
    public int Count
    {
        get
        {
            lock (_gate)
                return _states.Count;
        }
    }
}
