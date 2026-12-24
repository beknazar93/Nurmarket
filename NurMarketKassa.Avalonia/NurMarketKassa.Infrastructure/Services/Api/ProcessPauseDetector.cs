namespace NurMarketKassa.Services.Api;

/// <summary>
/// 2026-12-20 (журнал клиента, касса 1.18.12): «SLOW GET products/changes 375,3 с (сервер 19 мс)» (04.12) и «345,8 с (сервер 36 мс)» (17.12). Таймауты у запроса есть
/// (CancelAfter 20 с в GetConditionalAsync, Polly 30 с, HTTP/2-пинги 30/30 с), но в обоих случаях в журнале ~6 минут нет НИ ОДНОЙ строки: не вышли пятиминутные
/// «API STATS» и «ПАМЯТЬ», а все остальные запросы после паузы идут одной пачкой за 5–6 с. Значит, стоял весь процесс (сон/заморозка ПК), а не соединение:
/// таймеры в замороженном процессе не тикают, и «таймаута» быть не могло. Запрос, висевший через паузу, раньше писался как «сервер медлит» и портил счётчики API.
/// Этот сторож раз в 5 с сверяет часы и ловит провал (&gt; 60 с): пишет в журнал, будит ленту товаров (опрос возобновляется сразу) и подсказывает обработчику
/// запросов (<see cref="OverlapsPause"/>), что долгий запрос — это пауза процесса, а не медленный сервер.
/// </summary>
internal static class ProcessPauseDetector
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan MinPause = TimeSpan.FromSeconds(60);

    private static readonly object Gate = new();
    private static Timer? _timer;
    private static DateTime _lastTickUtc = DateTime.UtcNow;
    private static DateTime _lastPauseStartUtc = DateTime.MinValue;
    private static DateTime _lastPauseEndUtc = DateTime.MinValue;

    /// <summary>Запустить сторожа (один раз на процесс).</summary>
    internal static void EnsureStarted()
    {
        lock (Gate)
        {
            if (_timer is not null)
                return;
            _lastTickUtc = DateTime.UtcNow;
            _timer = new Timer(_ => NoteTick(DateTime.UtcNow), null, Tick, Tick);
        }
    }

    /// <summary>Такт сторожа. Возвращает длину обнаруженной паузы (0 — паузы не было).</summary>
    internal static TimeSpan NoteTick(DateTime nowUtc)
    {
        TimeSpan gap;
        DateTime previous;
        lock (Gate)
        {
            previous = _lastTickUtc;
            _lastTickUtc = nowUtc;
            gap = nowUtc - previous;
            if (gap < MinPause)
                return TimeSpan.Zero;
            _lastPauseStartUtc = previous;
            _lastPauseEndUtc = nowUtc;
        }

        try
        {
            PosLogger.Log($"SYNC: процесс кассы не работал {gap.TotalSeconds:0} с (сон/заморозка ПК, не обрыв связи): запросы, шедшие через паузу, медленными не считаются; опрос возобновляется.", "SYNC");
            SyncCenter.FeedKick.Kick(); // лента товаров читается сразу, а не по таймеру
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Сторож — помощь журналу: сбой его не должен ронять процесс.
        }

        return gap;
    }

    /// <summary>true — между <paramref name="startedUtc"/> и <paramref name="endedUtc"/> была пауза процесса (запрос шёл через неё).</summary>
    internal static bool OverlapsPause(DateTime startedUtc, DateTime endedUtc)
    {
        lock (Gate)
            return _lastPauseEndUtc != DateTime.MinValue && _lastPauseEndUtc >= startedUtc && _lastPauseStartUtc <= endedUtc;
    }

    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _lastTickUtc = DateTime.UtcNow;
            _lastPauseStartUtc = DateTime.MinValue;
            _lastPauseEndUtc = DateTime.MinValue;
        }
    }
}
