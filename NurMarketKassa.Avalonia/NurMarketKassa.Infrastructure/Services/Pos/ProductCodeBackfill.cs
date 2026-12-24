using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Ui.Shared;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-11-06, жалоба клиента (магазин одежды, 1.17.71): «Штрих-код и код не показывает» — в Складе колонка «Код / штрихкод» пустая, хотя в карточке товара штрихкод
/// есть (карточка читается с сервера, список — из локальной базы). Причина: база, заполненная сокращённой лентой products/changes (Б-1, см.
/// CatalogFullLoadMarks), и товары, которые пришли в базу только лентой, не имеют ни штрихкода, ни артикула, ни кода до следующей полной загрузки.
/// Здесь — минимальное «досчитывание»: для видимых строк списка без единого кода один раз читается полная карточка (products/{id}/), и в базу и на строку
/// дописываются ТОЛЬКО пустые поля (непустое не трогается, пустым не затирается). Не больше <see cref="MaxPerBatch"/> товаров за раз, по одному, один раз за запуск.
/// </summary>
public static class ProductCodeBackfill
{
    /// <summary>Сколько карточек читаем за один показ страницы списка (страница склада — 50 строк; остальное подтянет полная загрузка).</summary>
    public const int MaxPerBatch = 20;

    private static readonly ConcurrentDictionary<string, byte> Tried = new(StringComparer.OrdinalIgnoreCase);
    private static int _running;

    /// <summary>У строки нет ни штрихкода, ни доп. штрихкодов, ни артикула, ни кода, ни PLU — колонке «Код / штрихкод» нечего показать.</summary>
    public static bool NeedsCodes(CatalogProductTileVm tile) =>
        string.IsNullOrWhiteSpace(tile.Barcode)
        && string.IsNullOrWhiteSpace(tile.Article)
        && string.IsNullOrWhiteSpace(tile.ProductCode)
        && string.IsNullOrWhiteSpace(tile.AlternateBarcodesRaw)
        && tile.Plu is not > 0;

    /// <summary>2026-11-06 (живой прогон 3, P3-54): штрихкод у строки есть (его ввели в карточке), а кода товара, который присваивает сервер, нет — ни артикула, ни кода, ни PLU.
    /// Колонка «Код / штрихкод» показывает только штрихкод. Такие строки в видимой части списка тоже дочитываются (один раз за запуск).</summary>
    public static bool NeedsServerCode(CatalogProductTileVm tile) =>
        !string.IsNullOrWhiteSpace(tile.Barcode)
        && string.IsNullOrWhiteSpace(tile.Article)
        && string.IsNullOrWhiteSpace(tile.ProductCode)
        && tile.Plu is not > 0;

    /// <summary>Дописать в <paramref name="target"/> пустые поля кодов значениями из <paramref name="fresh"/> (полная карточка). true — что-то дописано.</summary>
    public static bool MergeCodes(CatalogProductTileVm target, CatalogProductTileVm fresh)
    {
        var changed = false;
        if (string.IsNullOrWhiteSpace(target.Barcode) && !string.IsNullOrWhiteSpace(fresh.Barcode))
        {
            target.Barcode = fresh.Barcode;
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(target.Article) && !string.IsNullOrWhiteSpace(fresh.Article))
        {
            target.Article = fresh.Article;
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(target.ProductCode) && !string.IsNullOrWhiteSpace(fresh.ProductCode))
        {
            target.ProductCode = fresh.ProductCode;
            changed = true;
        }

        // 2026-11-13: PLU из только что прочитанной карточки сервера главнее (возврат товара из архива даёт новый PLU) — см. FillMissingCodes.
        if (fresh.Plu is > 0 && target.Plu != fresh.Plu)
        {
            target.Plu = fresh.Plu;
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(target.AlternateBarcodesRaw) && !string.IsNullOrWhiteSpace(fresh.AlternateBarcodesRaw))
        {
            target.AlternateBarcodesRaw = fresh.AlternateBarcodesRaw;
            target.AlternateBarcodeVariants = fresh.AlternateBarcodeVariants;
            changed = true;
        }

        if (changed)
            target.RaiseCodesChanged();
        return changed;
    }

    /// <summary>Полная карточка товара пришла: дописать коды в базу и (если передана) в строку списка. true — коды дописаны.</summary>
    public static bool ApplyDetail(CatalogProductTileVm? shown, JsonElement detail, string apiBaseUrl)
    {
        if (detail.ValueKind != JsonValueKind.Object || ProductCatalogMapper.TryTile(detail, apiBaseUrl) is not { } fresh)
            return false;
        var stored = LocalProductRepository.Instance.FillMissingCodes(fresh);
        if (shown is not null && string.Equals(shown.Id, fresh.Id, StringComparison.OrdinalIgnoreCase))
        {
            // Строка списка — объект интерфейса: свойства меняем в потоке интерфейса (Barcode уведомляет привязку).
            UiDispatcherHolder.Post(() => MergeCodes(shown, fresh));
        }

        return stored;
    }

    /// <summary>Видимые строки списка склада: у тех, где нет ни одного кода, один раз (за запуск) читаем полную карточку с сервера. Без связи и без ответа — молча пропускаем.</summary>
    /// <param name="force">2026-11-06 (P3-54): читать карточку, даже если какой-то код уже есть (только что созданный товар: код присвоил сервер).</param>
    public static int ScheduleForRows(IEnumerable<CatalogProductTileVm> rows, bool force = false)
    {
        try
        {
            if (PosApp.CatalogApi is not { } api || OfflineModeHelper.SellLocally)
                return 0;
            var pick = new List<CatalogProductTileVm>();
            foreach (var row in rows)
            {
                if (pick.Count >= MaxPerBatch)
                    break;
                if (string.IsNullOrWhiteSpace(row.Id) || (!force && !NeedsCodes(row) && !NeedsServerCode(row)) || Tried.ContainsKey(row.Id)
                    || (!force && TriedOnDisk(row.Id))) // 2026-12-23 (вопрос бэкенда №19): уже читали в прошлый запуск — у товара на сервере кодов нет
                    continue;
                pick.Add(row);
            }

            if (pick.Count == 0 || Interlocked.CompareExchange(ref _running, 1, 0) != 0)
                return 0;
            if (Tried.Count > 20_000)
                Tried.Clear();
            foreach (var row in pick)
                Tried[row.Id] = 0;
            Task.Run(() => RunAsync(api, pick)).FireAndForget("товары: дозапись кодов"); // 2026-12-17
            return pick.Count;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"CATALOG: коды товаров не досчитаны ({ex.GetType().Name}: {ex.Message}).", "CATALOG");
            return 0;
        }
    }

    // 2026-11-06 (Б-10): строка, у которой карточку не прочитали (нет связи, 5xx), пробуется снова при следующем показе, но не больше трёх раз за запуск.
    private static readonly ConcurrentDictionary<string, int> Failures = new(StringComparer.OrdinalIgnoreCase);

    private static void ForgetTried(string id)
    {
        if (Failures.AddOrUpdate(id, 1, (_, n) => n + 1) < 3)
            Tried.TryRemove(id, out _);
    }

    // Для тестов: состояние фонового дочитывания.
    internal static bool IsMarkedTried(string id) => Tried.ContainsKey(id);

    internal static bool IsRunning => Volatile.Read(ref _running) != 0;

    // ── 2026-12-23 (вопрос бэкенда №19, нагрузка на сервер): «карточку уже читали, кодов нет и на сервере» — на диске (AppPaths), по ключу компании,
    // с updated_at карточки и датой; живёт <see cref="DiskTtl"/>. Раньше отметка жила только в памяти, и после каждого перезапуска касса снова читала
    // карточки всех товаров без кодов (до 400 запросов products/{id}/ за запуск). Изменение товара на сервере приходит лентой (новый updated_at) — его карточку дочитывает лента.
    internal static readonly TimeSpan DiskTtl = TimeSpan.FromDays(7);
    /// <summary>2026-12-24 (аудит №10, О5): отметка «весь каталог пройден лентой с кодами» живёт 30 дней, а не 7: изменённые товары и так приходят лентой
    /// (их карточки дочитываются), а повторный полный проход нужен только для страховки.</summary>
    internal static readonly TimeSpan FullWalkTtl = TimeSpan.FromDays(30);
    private static readonly object DiskGate = new();
    private static Dictionary<string, (string? UpdatedAt, DateTime AtUtc)>? _disk;
    private static string? _diskAccount;
    private static bool _diskDirty;

    internal static string DiskPath => System.IO.Path.Combine(AppPaths.KassaLocal, "code-backfill-tried.json");

    private static string Account() => NurMarketKassa.Services.Api.ServerCapabilities.AccountKey();

    private static Dictionary<string, (string? UpdatedAt, DateTime AtUtc)> Disk()
    {
        var account = Account();
        if (_disk is not null && _diskAccount == account)
            return _disk;
        var map = new Dictionary<string, (string? UpdatedAt, DateTime AtUtc)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (AtomicFile.ReadAllText(DiskPath) is { Length: > 0 } text)
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("accounts", out var accs) && accs.TryGetProperty(account, out var items) && items.ValueKind == JsonValueKind.Object)
                    foreach (var p in items.EnumerateObject())
                        if (p.Value.TryGetProperty("at", out var at) && at.TryGetDateTime(out var when)
                            && DateTime.UtcNow - when.ToUniversalTime() < (p.Name == FullWalkKey ? FullWalkTtl : DiskTtl)) // 2026-12-24 (аудит №10, О5)
                            map[p.Name] = (p.Value.TryGetProperty("u", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null, when.ToUniversalTime());
            }
        }
        catch (Exception ex) when (ex is JsonException or System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            PosLogger.Log($"CATALOG: отметки дозаписи кодов не прочитаны ({ex.GetType().Name}) — начинаем заново.", "CATALOG");
        }
        _disk = map;
        _diskAccount = account;
        return map;
    }

    /// <summary>2026-12-24 (аудит №8, п. 7): лента принесла товар с updated_at — если он не тот, что был у карточки при отметке «кодов нет», отметка снимается
    /// (на сервере товар изменился, может быть, добавили код — при следующем показе карточка дочитается). Тот же updated_at (повтор из запаса курсора) — отметка остаётся.</summary>
    public static void NoteServerUpdatedAt(string id, string? updatedAt)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(updatedAt))
            return;
        lock (DiskGate)
        {
            var map = Disk();
            var key = id.Trim();
            if (!map.TryGetValue(key, out var mark) || string.Equals(mark.UpdatedAt, updatedAt, StringComparison.Ordinal))
                return;
            map.Remove(key);
            _diskDirty = true;
        }
        ScheduleSaveDisk(); // 2026-12-24 (аудит №10, О4): снятие отметки сохраняется и без поштучного дочитывания (раньше SaveDisk звал только RunAsync)
    }

    private static int _saveScheduled;

    /// <summary>2026-12-24 (аудит №10, О4): запись отметок на диск через 5 с после изменения — лента снимает отметки пачкой, файл пишется один раз.</summary>
    internal static TimeSpan SaveDelay { get; set; } = TimeSpan.FromSeconds(5);

    private static void ScheduleSaveDisk()
    {
        if (Interlocked.CompareExchange(ref _saveScheduled, 1, 0) != 0)
            return;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(SaveDelay).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Exchange(ref _saveScheduled, 0);
                SaveDisk();
            }
        }).FireAndForget("товары: отметки кодов на диск");
    }

    internal static bool TriedOnDisk(string id)
    {
        lock (DiskGate)
            return Disk().ContainsKey(id.Trim());
    }

    private static void RememberOnDisk(string id, JsonElement detail)
    {
        var updated = detail.TryGetProperty("updated_at", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
        lock (DiskGate)
        {
            var map = Disk();
            if (map.Count > 20_000)
                map.Clear();
            map[id.Trim()] = (updated, DateTime.UtcNow);
            _diskDirty = true;
        }
    }

    internal static void SaveDisk()
    {
        lock (DiskGate)
        {
            if (!_diskDirty || _disk is null || _diskAccount is null)
                return;
            try
            {
                var root = new System.Text.Json.Nodes.JsonObject();
                var accounts = new System.Text.Json.Nodes.JsonObject();
                // другие компании этого ПК — сохраняем как были
                if (AtomicFile.ReadAllText(DiskPath) is { Length: > 0 } old)
                {
                    try
                    {
                        if (System.Text.Json.Nodes.JsonNode.Parse(old)?["accounts"] is System.Text.Json.Nodes.JsonObject prev)
                            foreach (var (k, v) in prev.ToList())
                                if (k != _diskAccount && v is not null)
                                    accounts[k] = v.DeepClone();
                    }
                    catch (JsonException) { }
                }
                var mine = new System.Text.Json.Nodes.JsonObject();
                foreach (var (id, (upd, at)) in _disk)
                    mine[id] = new System.Text.Json.Nodes.JsonObject { ["u"] = upd, ["at"] = at.ToString("o", System.Globalization.CultureInfo.InvariantCulture) };
                accounts[_diskAccount] = mine;
                root["v"] = 1;
                root["accounts"] = accounts;
                System.IO.Directory.CreateDirectory(AppPaths.KassaLocal);
                AtomicFile.WriteAllText(DiskPath, root.ToJsonString());
                _diskDirty = false;
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                PosLogger.Log($"CATALOG: отметки дозаписи кодов не записаны ({ex.Message}).", "CATALOG");
            }
        }
    }

    internal static void ResetDiskForTests()
    {
        lock (DiskGate)
        {
            _disk = null;
            _diskAccount = null;
            _diskDirty = false;
        }
    }

    internal static void RememberOnDiskForTests(string id, JsonElement detail) => RememberOnDisk(id, detail);

    internal static void ResetForTests()
    {
        ResetDiskForTests();
        Tried.Clear();
        Failures.Clear();
        Interlocked.Exchange(ref _fromStorageScheduled, 0);
        Interlocked.Exchange(ref _lastFromStorageTick, 0);
        Interlocked.Exchange(ref _fullWalkState, 0); // 2026-12-24
        Interlocked.Exchange(ref _walkNeedCheckTick, 0);
    }

    /// <summary>Сколько товаров без кодов берём из хранилища за один запуск программы: у настоящих товаров без штрихкода (услуги, весовые без кода) карточку читать незачем.</summary>
    public const int MaxFromStoragePerRun = 400;

    private static int _fromStorageScheduled;
    private static long _lastFromStorageTick;

    /// <summary>2026-11-06 (класс Б, Б-7): самолечение базы на уровне хранилища, а не страницы списка Склада. Ревизия (и её Excel), сопоставление накладных по штрихкоду
    /// и фильтры печати читают те же плитки; в базе, заполненной сокращённой лентой, у части товаров нет ни одного кода. Раз в 30 секунд (зовёт опрос ленты) берём
    /// до <see cref="MaxPerBatch"/> таких товаров и дописываем пустые коды из полной карточки — не больше <see cref="MaxFromStoragePerRun"/> за запуск.</summary>
    public static void ScheduleFromStorage()
    {
        try
        {
            // 2026-12-24 (ответ бэкенда к №19, признак product_changes_codes): коды всего каталога — один проход ленты products/changes/?extra=codes (по 500 строк),
            // а не карточки products/{id}/ по одной. Пока проход идёт или уже сделан — поштучное дочитывание из хранилища не нужно.
            if (TryStartFullCodesWalk())
                return;
            if (Volatile.Read(ref _fromStorageScheduled) >= MaxFromStoragePerRun)
                return;
            var now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _lastFromStorageTick) < 30_000 && Interlocked.Read(ref _lastFromStorageTick) != 0)
                return;
            if (PosApp.CatalogApi is null || OfflineModeHelper.SellLocally)
                return;
            Interlocked.Exchange(ref _lastFromStorageTick, now);
            var rows = LocalProductRepository.Instance.LoadAllTiles()
                .Where(t => !string.IsNullOrWhiteSpace(t.Id) && NeedsCodes(t) && !Tried.ContainsKey(t.Id) && !TriedOnDisk(t.Id))
                .Take(MaxPerBatch)
                .ToList();
            if (rows.Count > 0)
                Interlocked.Add(ref _fromStorageScheduled, ScheduleForRows(rows));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"CATALOG: коды товаров из хранилища не досчитаны ({ex.GetType().Name}: {ex.Message}).", "CATALOG");
        }
    }

    // ── 2026-12-24 (ответ бэкенда к №19): проход ленты с кодами (product_changes_codes) ──
    // 0 — не начинали, 1 — идёт, 2 — сделан в этом запуске, 3 — не удался (поштучно). Сделанный проход помнится на диске (отметка FullWalkKey, срок DiskTtl) — после перезапуска не повторяется.
    private static int _fullWalkState;
    internal const string FullWalkKey = "__full_codes_walk__";
    internal const int FullWalkPageLimit = 500;
    internal const int FullWalkMaxPages = 400; // до 200 000 товаров — страховка от бесконечного цикла

    /// <summary>true — коды набираются (или уже набраны) проходом ленты с кодами: поштучное дочитывание не нужно.</summary>
    internal static bool TryStartFullCodesWalk()
    {
        var state = Volatile.Read(ref _fullWalkState);
        if (state == 3)
            return false; // проход не удался — поштучно, как раньше
        if (state != 0)
            return true;
        if (!NurMarketKassa.Services.Api.ServerCapabilities.Has(NurMarketKassa.Services.Api.ServerCapabilities.ProductChangesCodes)
            || PosApp.CatalogApi is not NurMarketKassa.Services.Api.ICatalogFeedApi feed || OfflineModeHelper.SellLocally)
            return false;
        if (TriedOnDisk(FullWalkKey))
        {
            Interlocked.Exchange(ref _fullWalkState, 2);
            return true;
        }
        // 2026-12-24 (аудит №10, О5): проход нужен, только если в кассе есть товары без кодов (он дописывает лишь пустые коды). Нет таких — не листаем весь каталог;
        // проверка не чаще раза в 10 минут (каталог мог ещё не загрузиться — тогда проверим позже).
        var now = Environment.TickCount64;
        var lastCheck = Interlocked.Read(ref _walkNeedCheckTick);
        if (lastCheck != 0 && now - lastCheck < (long)WalkNeedCheckEvery.TotalMilliseconds)
            return true;
        Interlocked.Exchange(ref _walkNeedCheckTick, now);
        if (!WalkNeeded())
        {
            PosLogger.Log("CATALOG: у всех товаров кассы коды есть — проход ленты с кодами не нужен.", "CATALOG");
            return true;
        }
        if (Interlocked.CompareExchange(ref _fullWalkState, 1, 0) != 0)
            return true;
        Task.Run(() => FullCodesWalkAsync(feed)).FireAndForget("товары: коды из ленты");
        return true;
    }

    /// <summary>Лента products/changes/?extra=codes без since, страницами по курсору, пока has_more: в базу (и на плитки каталога) дописываются только пустые коды.
    /// Сбой посреди прохода — отметка не ставится, при следующем вызове (через 30 с) — по-старому поштучно, а проход повторится после перезапуска. Возвращает число дописанных товаров.</summary>
    internal static async Task<int> FullCodesWalkAsync(NurMarketKassa.Services.Api.ICatalogFeedApi feed, CancellationToken ct = default)
    {
        var filled = 0;
        var completed = false;
        try
        {
            var apiBase = PosApp.Settings?.ApiBaseUrl ?? "";
            string? cursor = null;
            for (var page = 0; page < FullWalkMaxPages; page++)
            {
                if (OfflineModeHelper.SellLocally)
                    break;
                var result = await NurMarketKassa.Services.Api.ApiThrottle.RunBulkAsync(() => feed.ProductsChangesWithCodesAsync(cursor, FullWalkPageLimit, ct), ct).ConfigureAwait(false);
                if (result.Status != NurMarketKassa.Services.Api.CatalogFeedStatus.Ok)
                    break;
                foreach (var row in result.Items)
                {
                    var id = ProductCatalogMapper.TryId(row);
                    if (string.IsNullOrWhiteSpace(id))
                        continue;
                    if (ApplyDetail(CatalogCacheService.FindProductById(id), row, apiBase))
                        filled++;
                }
                var moved = !string.IsNullOrWhiteSpace(result.NextCursor) && !string.Equals(result.NextCursor, cursor, StringComparison.Ordinal);
                if (!result.HasMore || !moved)
                {
                    completed = true;
                    break;
                }
                cursor = result.NextCursor;
                await Task.Delay(FullWalkPagePause, ct).ConfigureAwait(false); // не нагружаем сервер
            }
            if (completed)
            {
                lock (DiskGate)
                {
                    Disk()[FullWalkKey] = (null, DateTime.UtcNow);
                    _diskDirty = true;
                }
                SaveDisk();
            }
            PosLogger.Log(completed
                ? $"CATALOG: коды товаров набраны лентой с кодами (products/changes/?extra=codes): дописано у {filled} товаров."
                : $"CATALOG: проход ленты с кодами не завершён (дописано у {filled}) — дальше поштучно, повтор после перезапуска.", "CATALOG");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"CATALOG: коды из ленты не набраны ({ex.GetType().Name}: {ex.Message}).", "CATALOG");
        }
        finally
        {
            Interlocked.Exchange(ref _fullWalkState, completed ? 2 : 3); // 3 — не удалось: поштучно, как раньше
        }
        return filled;
    }

    internal static TimeSpan FullWalkPagePause { get; set; } = TimeSpan.FromMilliseconds(300);

    private static long _walkNeedCheckTick;
    internal static TimeSpan WalkNeedCheckEvery { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>2026-12-24 (аудит №10, О5): есть ли в кассе товары без кодов (для проверок — подменяется).</summary>
    internal static Func<bool> WalkNeeded { get; set; } = () => LocalProductRepository.Instance.LoadAllTiles().Any(t => !string.IsNullOrWhiteSpace(t.Id) && NeedsCodes(t));

    internal static void ResetFullWalkForTests()
    {
        Interlocked.Exchange(ref _fullWalkState, 0);
        Interlocked.Exchange(ref _walkNeedCheckTick, 0); // 2026-12-24
    }

    private static async Task RunAsync(NurMarketKassa.Services.Api.ICatalogApiService api, List<CatalogProductTileVm> rows)
    {
        try
        {
            var apiBase = PosApp.Settings?.ApiBaseUrl ?? "";
            var filled = 0;
            // 2026-12-24 (ответ бэкенда к №19, признак products_list_ids): карточки пачкой — одним запросом products/list/?ids=, а не по одной с паузой.
            // Товара нет в ответе — удалён/в архиве/чужой (как 404): повторять не нужно. Пачка не прочиталась (null) — по одной, как раньше.
            if (api is NurMarketKassa.Services.Api.ICatalogFeedApi feed && rows.All(r => Guid.TryParse(r.Id, out _)))
            {
                List<JsonElement>? cards = null;
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    cards = await feed.ProductsByIdsAsync(rows.Select(r => r.Id).ToList(), cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or System.Net.Http.HttpRequestException or ApiException)
                {
                    cards = null;
                }
                if (cards is not null)
                {
                    var byId = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                    foreach (var c in cards)
                        if (ProductCatalogMapper.TryId(c) is { Length: > 0 } cid)
                            byId[cid] = c;
                    foreach (var row in rows)
                    {
                        if (!byId.TryGetValue(row.Id, out var el))
                            continue;
                        if (ApplyDetail(row, el, apiBase))
                            filled++;
                        else if (ProductCatalogMapper.TryTile(el, apiBase) is { } fresh && NeedsCodes(fresh))
                            RememberOnDisk(row.Id, el);
                    }
                    SaveDisk();
                    if (filled > 0)
                        PosLogger.Log($"CATALOG: у {filled} товаров дописаны штрихкод/код из карточек сервера (пачкой).", "CATALOG");
                    return;
                }
            }
            foreach (var row in rows)
            {
                if (OfflineModeHelper.SellLocally)
                    break;
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                JsonElement? detail;
                try { detail = await api.ProductsDetailAsync(row.Id, cts.Token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is OperationCanceledException or System.Net.Http.HttpRequestException or ApiException)
                {
                    ForgetTried(row.Id); // 2026-11-06 (Б-10): не ответили — отметку «пробовали» снимаем, повтор при следующем показе
                    continue;
                }

                if (detail is not { } el)
                    ForgetTried(row.Id); // 5xx/429/404 — ProductsDetailAsync отдаёт null
                else if (ApplyDetail(row, el, apiBase))
                    filled++;
                else if (ProductCatalogMapper.TryTile(el, apiBase) is { } fresh && NeedsCodes(fresh))
                    RememberOnDisk(row.Id, el); // 2026-12-23 (№19): карточка прочитана, кодов нет и на сервере — после перезапуска не перечитываем
                await Task.Delay(150).ConfigureAwait(false); // не нагружаем сервер: по одной карточке
            }

            SaveDisk();
            if (filled > 0)
                PosLogger.Log($"CATALOG: в списке склада у {filled} товаров дописаны штрихкод/код из карточки сервера (в базе их не было).", "CATALOG");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"CATALOG: коды товаров не досчитаны ({ex.GetType().Name}: {ex.Message}).", "CATALOG");
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }
}
