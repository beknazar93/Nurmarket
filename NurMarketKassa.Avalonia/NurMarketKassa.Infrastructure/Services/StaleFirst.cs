namespace NurMarketKassa.Services;

/// <summary>2026-12-19 (аудит 19.12, быстродействие программы владельца): «сначала прошлое, потом свежее». Список смен у владельца идёт 5–7 с — всё это время экран пустой.
/// Теперь: если в памяти есть прошлый результат (любого возраста), он показывается сразу (<paramref name="showStale"/>), а свежий грузится и заменяет его.
/// Сбой загрузки при показанном прошлом результате не стирает его — возвращается прошлое с признаком <see cref="Result{T}.Failed"/>; без прошлого — ошибка летит как раньше (окно покажет «не удалось»).</summary>
public static class StaleFirst
{
    /// <param name="FromCache">Значение — прошлое из памяти (свежее не получили).</param>
    /// <param name="Failed">Загрузка свежего не удалась.</param>
    public sealed record Result<T>(T Value, bool FromCache, bool Failed);

    public static async Task<Result<T>> LoadAsync<T>(ReportCache<T> cache, string key, Func<CancellationToken, Task<T>> load, Action<T>? showStale, CancellationToken ct)
    {
        var had = cache.TryGetAny(key, out var stale, out _);
        if (had)
            showStale?.Invoke(stale);
        try
        {
            var fresh = await load(ct).ConfigureAwait(false);
            cache.Set(key, fresh);
            return new Result<T>(fresh, false, false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (had)
        {
            PosLogger.Log($"Свежий список не получен ({ex.Message}) — оставлен прошлый.", "WARNING");
            return new Result<T>(stale, true, true);
        }
    }
}
