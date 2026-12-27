using System.Text.Json;
using NurMarketKassa.Services.Api;

#nullable enable

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-27 (ответ Умара 26–27.12, признак product_changes_adult): какие товары на сервере отмечены «18+» (<c>is_adult</c>). Читаются лентой
/// products/changes/?extra=codes со СВОИМ курсором: впервые — с начала (без since, все товары), дальше — только изменённые. Лента каталога и её курсор не трогаются.
/// Хранение — файл catalog_adult.json в папке данных программы (схема pos_local.db не менялась). Нужны только запретам продажи (<see cref="SaleRestrictions"/>),
/// поэтому без модуля «Касса Плюс» сервер не опрашивается.
/// </summary>
public static class AdultProductFlags
{
    private sealed class StoreDto
    {
        public string? Scope { get; set; }
        public string? Cursor { get; set; }
        public List<string> Ids { get; set; } = new();
    }

    public const int PageLimit = 500;
    private const int MaxPages = 400; // как у прохода кодов: до 200 000 товаров за раз, остальное — следующим вызовом с сохранённого курсора
    public static readonly TimeSpan SyncEvery = TimeSpan.FromSeconds(60);

    /// <summary>Файл отметок (тесты подменяют).</summary>
    internal static string StorePath { get; set; } = Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "catalog_adult.json");

    internal static TimeSpan PagePause { get; set; } = TimeSpan.FromMilliseconds(300);

    private static readonly object Sync = new();
    private static StoreDto? _store;
    private static HashSet<string> _ids = new(StringComparer.OrdinalIgnoreCase);
    private static int _running;
    private static long _lastTick;

    /// <summary>Товар отмечен «18+» на сервере. Сервер прямо сказал, что признака нет, — false (всё как раньше); список признаков не получен (нет связи) — верим сохранённому.</summary>
    public static bool IsAdult(string? productId)
    {
        if (string.IsNullOrWhiteSpace(productId) || ServerCapabilities.Cached(ServerCapabilities.ProductChangesAdult) == false)
            return false;
        lock (Sync)
        {
            Load();
            return _ids.Contains(productId.Trim());
        }
    }

    /// <summary>Зовёт цикл ленты каталога: не чаще <see cref="SyncEvery"/>, фоном, один проход за раз.</summary>
    public static void ScheduleSync(ICatalogFeedApi feed, string apiBaseUrl)
    {
        var last = Interlocked.Read(ref _lastTick);
        var now = Environment.TickCount64;
        if (last != 0 && now - last < (long)SyncEvery.TotalMilliseconds)
            return;
        if (!ServerCapabilities.Has(ServerCapabilities.ProductChangesAdult) || !SaleRestrictionFeature.IsAvailable)
            return;
        if (Interlocked.Exchange(ref _running, 1) != 0)
            return;
        Interlocked.Exchange(ref _lastTick, now);
        _ = Task.Run(async () =>
        {
            try { await SyncAsync(feed, apiBaseUrl).ConfigureAwait(false); }
            finally { Volatile.Write(ref _running, 0); }
        });
    }

    /// <summary>Дочитать отметки с сохранённого курсора (нет курсора — с начала). Курсор и отметки сохраняются после каждой страницы, поэтому прерванное
    /// первое чтение продолжается, а законченное не повторяется. Не бросает (кроме отмены).</summary>
    internal static async Task SyncAsync(ICatalogFeedApi feed, string apiBaseUrl, CancellationToken ct = default)
    {
        if (!ServerCapabilities.Has(ServerCapabilities.ProductChangesAdult) || !SaleRestrictionFeature.IsAvailable || OfflineModeHelper.SellLocally)
            return;
        string Scope() => $"{UserPreferences.Instance.LastCatalogUserKey}|{feed.ScopeKey}|{apiBaseUrl}";
        try
        {
            var scope = Scope();
            string? cursor;
            lock (Sync)
            {
                Load();
                if (_store!.Scope != scope) // другой аккаунт, филиал или сервер — с начала
                {
                    _store = new StoreDto { Scope = scope };
                    _ids.Clear();
                }
                cursor = _store.Cursor;
            }

            var first = cursor is null;
            // запас курсора назад — как у ленты каталога: запись могла зафиксироваться чуть позже ответа сервера
            var since = CatalogFeedSync.ShiftBack(cursor, CatalogFeedSync.Lookback);
            for (var page = 0; page < MaxPages; page++)
            {
                if (ApiThrottle.RemainingBlock > TimeSpan.Zero)
                    return;
                var result = await feed.ProductsChangesWithCodesAsync(since, PageLimit, ct).ConfigureAwait(false);
                if (result.Status != CatalogFeedStatus.Ok || Scope() != scope || string.IsNullOrWhiteSpace(result.NextCursor))
                    return;
                lock (Sync)
                {
                    var changed = false;
                    foreach (var row in result.Items)
                    {
                        if (ProductCatalogMapper.TryId(row) is not { Length: > 0 } id || !row.TryGetProperty("is_adult", out var flag)
                            || flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                            continue;
                        changed |= flag.ValueKind == JsonValueKind.True ? _ids.Add(id) : _ids.Remove(id);
                    }
                    foreach (var id in result.DeletedIds)
                        changed |= _ids.Remove(id);
                    var next = CatalogFeedSync.Newer(_store!.Cursor, result.NextCursor);
                    // пустые опросы файл не переписывают: курсор на диск — вместе с изменениями и по окончании первого чтения
                    var save = changed || result.Items.Count > 0 || first;
                    _store.Cursor = next;
                    if (save)
                        Save();
                }
                if (!result.HasMore || result.NextCursor == since)
                    break;
                since = result.NextCursor;
                await Task.Delay(PagePause, ct).ConfigureAwait(false);
            }

            if (first)
                PosLogger.Log($"CATALOG: отметки «18+» товаров прочитаны с сервера (один раз с начала): {_ids.Count}.", "CATALOG");
        }
        catch (ApiException ex) when (ex.StatusCode is 410 or 403)
        {
            lock (Sync)
            {
                if (_store is not null)
                    _store.Cursor = null; // сервер забыл курсор — в следующий раз с начала
                Save();
            }
            PosLogger.LogThrottled("adult-flags-cursor", $"CATALOG: отметки «18+» — сервер не принял курсор (HTTP {ex.StatusCode}), перечитаем с начала.", "CATALOG");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
        {
            PosLogger.LogThrottled("adult-flags-" + ex.GetType().Name, $"CATALOG: отметки «18+» не прочитаны ({ex.GetType().Name}: {ex.Message}).", "CATALOG");
        }
    }

    private static void Load()
    {
        if (_store is not null)
            return;
        StoreDto? read = null;
        try
        {
            if (File.Exists(StorePath))
                read = JsonSerializer.Deserialize<StoreDto>(AtomicFile.ReadAllText(StorePath) ?? "{}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            PosLogger.Log($"CATALOG: файл отметок «18+» не прочитан ({ex.GetType().Name}) — прочитаем с сервера заново.", "CATALOG");
        }
        _store = read ?? new StoreDto();
        _ids = new HashSet<string>(_store.Ids ?? new(), StringComparer.OrdinalIgnoreCase);
    }

    private static void Save()
    {
        if (_store is null)
            return;
        try
        {
            _store.Ids = _ids.ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            AtomicFile.WriteAllText(StorePath, JsonSerializer.Serialize(_store));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"CATALOG: файл отметок «18+» не записан ({ex.GetType().Name}).", "CATALOG");
        }
    }

    /// <summary>Только для тестов: забыть память (файл остаётся) — как перезапуск.</summary>
    internal static void ResetForTests()
    {
        lock (Sync)
        {
            _store = null;
            _ids = new(StringComparer.OrdinalIgnoreCase);
        }
        Interlocked.Exchange(ref _lastTick, 0);
    }
}
