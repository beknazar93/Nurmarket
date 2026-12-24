using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using NurMarketKassa.Models;
using NurMarketKassa.Services.GlobalProducts;

namespace NurMarketKassa.Services.Api;

/// <summary>
/// Реализация каталожных запросов поверх настроенного транспорта <see cref="NurMarketApiClient"/>.
/// </summary>
public sealed partial class CatalogApiService : ICatalogApiService
{
    private readonly NurMarketApiClient _client;

    public CatalogApiService(NurMarketApiClient client) => _client = client;

    /// <summary>2026-10-06, владелец: «касса не видит товары на складе — при сканере, даже если товар есть на складе, говорит
    /// нет». После перемещения в филиал сервер создаёт в филиале копию товара с тем же штрихкодом, и список товаров отдаёт
    /// и её (проверено: 147 товаров вместо 144 основного склада). Касса основного склада показывала копии «нет в наличии»
    /// рядом с настоящими товарами («Батончик Mars» 48 шт. и он же 0 шт.).
    /// Сначала было ?branch=main для всего каталога — но владелец: «главное не трогай продуктовый, чтобы у клиентов потом
    /// проблем не было», а у компании, где товары заведены в филиале, такой запрос дал бы пустой каталог. Теперь точечно:
    /// убираются только копии филиалов, у которых тот же штрихкод есть на основном складе (их перечисляет
    /// products/barcode-duplicates/ с полем branch), — только у пользователя основного склада и не в сфере «Продукты».</summary>
    private async Task<List<JsonElement>> ExcludeBranchCopiesAsync(List<JsonElement> products, CancellationToken ct)
    {
        if (products.Count == 0)
            return products;
        var copies = await LoadBranchCopyIdsAsync(ct).ConfigureAwait(false);
        if (copies is null || copies.Count == 0)
            return products;
        var kept = products.Where(p => !copies.Contains(TryProductIdString(p) ?? "")).ToList();
        if (kept.Count != products.Count)
            PosLogger.Log($"CATALOG: копий товаров филиалов убрано из каталога основного склада: {products.Count - kept.Count}.", "CATALOG");
        return kept;
    }

    /// <summary>2026-11-02 (Н3-01): id копий филиалов (barcode-duplicates) вынесены отдельно — потоковая загрузка каталога спрашивает их ДО страниц и
    /// отбрасывает копии на лету, не собирая весь список. null — исключать нечего (не та сфера/филиал) или список не получен.</summary>
    private async Task<HashSet<string>?> LoadBranchCopyIdsAsync(CancellationToken ct)
    {
        if ((!MarketSpheres.IsClothing && !MarketSpheres.IsServices) || !string.IsNullOrEmpty(_client.ActiveBranchId))
            return null;
        try
        {
            var data = await _client.RequestAsync(HttpMethod.Get, "api/main/products/barcode-duplicates/", null, null, ct, TimeSpan.FromSeconds(20))
                .ConfigureAwait(false);
            var copies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (data.ValueKind == JsonValueKind.Array)
                foreach (var group in data.EnumerateArray())
                {
                    if (!group.TryGetProperty("products", out var ps) || ps.ValueKind != JsonValueKind.Array)
                        continue;
                    var items = ps.EnumerateArray().Select(p => (
                        Id: p.TryGetProperty("id", out var id) ? id.ToString() : "",
                        Branch: p.TryGetProperty("branch", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() ?? "" : "")).ToList();
                    if (!items.Any(i => i.Branch.Length == 0))
                        continue;
                    foreach (var i in items.Where(i => i.Branch.Length > 0 && i.Id.Length > 0))
                        copies.Add(i.Id);
                }
            return copies;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PosLogger.Log($"CATALOG: список копий филиалов не получен ({ex.Message}) — каталог как есть.", "CATALOG");
            return null;
        }
    }

    /// <summary>2026-10-04, отчёт о производительности (п. 5): адреса, которые всегда отвечают 404/405
    /// (products/agent-stock, agents/products; 2026-12-11: catalog-meta, meta, catalog/version, products/version больше не спрашиваются —
    /// проверено на NBS), запоминаются как «нет» до перезапуска программы. Раньше каждая синхронизация
    /// каталога (раз в 2 минуты) тратила на них 6 из 10 запросов.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> MissingPaths = new(StringComparer.Ordinal);

    private static bool IsKnownMissing(string path) => MissingPaths.ContainsKey(path);

    private static void RememberMissing(string path)
    {
        if (MissingPaths.TryAdd(path, 0))
            PosLogger.Log($"CATALOG: адрес {path} на сервере не существует — до перезапуска не спрашиваем.", "CATALOG");
    }

    public async Task<List<JsonElement>> GetAgentProductsAsync(CancellationToken ct = default)
    {
        foreach (var path in new[]
                 {
                     "api/main/agents/me/products/",
                     "api/main/products/agent-stock/",
                     "api/main/agents/products/",
                 })
        {
            if (IsKnownMissing(path))
                continue;
            try
            {
                var data = await _client.RequestAsync(HttpMethod.Get, path, null, null, ct).ConfigureAwait(false);
                var list = NurMarketApiClient.UnwrapList(data);
                if (list.Count > 0)
                    return list;
            }
            catch (ApiException ex) when (ex.StatusCode is 404 or 405)
            {
                RememberMissing(path);
            }
        }

        return new List<JsonElement>();
    }

    public async Task<bool> SetProductFavoriteAsync(string productId, bool isFavorite, CancellationToken ct = default)
    {
        var pid = productId.Trim();
        if (pid.Length == 0)
            return false;

        var escaped = Uri.EscapeDataString(pid);
        var bodyFavorite = new Dictionary<string, string> { ["is_favorite"] = isFavorite ? "true" : "false" };
        var bodyToggle = new Dictionary<string, string>();

        var attempts = new List<(HttpMethod Method, string Path, Dictionary<string, string>? Body)>
        {
            (HttpMethod.Patch, $"api/main/products/{escaped}/", bodyFavorite),
            (HttpMethod.Patch, $"api/main/products/list/{escaped}/", bodyFavorite),
            (HttpMethod.Post, $"api/main/products/{escaped}/favorite/", bodyToggle),
            (HttpMethod.Post, $"api/main/products/list/{escaped}/favorite/", bodyToggle),
            (HttpMethod.Post, $"api/main/products/{escaped}/toggle-favorite/", bodyToggle),
            (HttpMethod.Put, $"api/main/products/{escaped}/favorite/", bodyFavorite),
        };

        foreach (var (method, path, body) in attempts)
        {
            try
            {
                await _client.RequestAsync(method, path, body, null, ct).ConfigureAwait(false);
                return true;
            }
            catch (ApiException ex) when (ex.StatusCode is 404 or 405)
            {
                /* next */
            }
        }

        return false;
    }

    public async Task<List<ProductDto>> ProductsSearchAsync(string query, int limit = 40, CancellationToken ct = default)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0) return new List<ProductDto>();

        limit = Math.Clamp(limit, 1, 20000);
        var list = new List<ProductDto>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var page = 1;
        var hasNext = true;

        while (hasNext && list.Count < limit)
        {
            ct.ThrowIfCancellationRequested();
            var qs = new Dictionary<string, string>
            {
                ["search"] = q,
                ["page"] = page.ToString(CultureInfo.InvariantCulture),
                ["page_size"] = "300",
            };

            var response = await _client.RequestDataAsync<ApiListResponse<ProductDto>>(
                HttpMethod.Get, "api/main/products/list/", null, qs, ct).ConfigureAwait(false);

            if (response?.Results == null || response.Results.Count == 0)
                break;

            foreach (var item in response.Results)
            {
                if (string.IsNullOrEmpty(item.Id) || !seen.Add(item.Id))
                    continue;
                list.Add(item);
                if (list.Count >= limit)
                    break;
            }

            hasNext = response.Results.Count >= 300;
            page++;
            if (page > 100)
                break;
        }

        return list;
    }

    /// <summary>2026-12-11 (ответ Умара 11.12): адрес версии каталога.</summary>
    internal const string CatalogVersionPath = "api/main/products/catalog-version/";

    public async Task<CatalogVersionInfo?> ProductsCatalogVersionAsync(CancellationToken ct = default)
    {
        // 2026-12-11 (ответ Умара 11.12): адресов catalog-meta, meta, catalog/version, products/version на сервере нет — запросы к ним убраны.
        // Версия каталога — GET api/main/products/catalog-version/ (version, updated_at, products_total); пока не выкачено (404) — прежняя проба списка ниже.
        foreach (var path in new[] { CatalogVersionPath })
        {
            if (IsKnownMissing(path))
                continue;
            try
            {
                var data = await _client.RequestAsync(HttpMethod.Get, path, null, null, ct).ConfigureAwait(false);
                var parsed = CatalogVersionParser.TryParseMeta(data);
                if (parsed != null && !parsed.IsEmpty)
                {
                    parsed = new CatalogVersionInfo
                    {
                        CatalogVersion = parsed.CatalogVersion,
                        LastModified = parsed.LastModified,
                        Token = parsed.Token,
                        Source = path,
                    };
                    return parsed;
                }
            }
            catch (ApiException ex) when (ex.StatusCode is 404 or 405)
            {
                RememberMissing(path);
                continue;
            }
        }

        foreach (var path in new[] { "api/main/products/list/", "api/main/products/" })
        {
            if (IsKnownMissing(path))
                continue;
            try
            {
                var qs = new Dictionary<string, string>
                {
                    ["page"] = "1",
                    ["page_size"] = "1",
                    ["ordering"] = "-updated_at",
                };
                var data = await _client.RequestAsync(HttpMethod.Get, path, null, qs, ct).ConfigureAwait(false);
                var parsed = CatalogVersionParser.TryParseListProbe(data);
                if (parsed != null && !parsed.IsEmpty)
                {
                    parsed = new CatalogVersionInfo
                    {
                        CatalogVersion = parsed.CatalogVersion,
                        LastModified = parsed.LastModified,
                        Token = parsed.Token,
                        Source = $"{path} (probe)",
                    };
                    return parsed;
                }
            }
            catch (ApiException ex) when (ex.StatusCode is 404 or 405)
            {
                RememberMissing(path);
                continue;
            }
        }

        return null;
    }

    public async Task<List<JsonElement>> ProductsCatalogAsync(int limit, int maxPages, CancellationToken ct = default)
    {
        var outList = new List<JsonElement>();
        var (_, limitHit, _) = await FetchCatalogPagesAsync(limit, maxPages, batch => outList.AddRange(batch), () => outList.Clear(), null, ct).ConfigureAwait(false);
        // Достигнут лимит — список отдавался сразу, без исключения копий филиалов (как было до 2026-11-02).
        return limitHit ? outList : await ExcludeBranchCopiesAsync(outList, ct).ConfigureAwait(false);
    }

    /// <summary>2026-11-02 (Н3-01, память): то же, что <see cref="ProductsCatalogAsync"/>, но страницы отдаются в <paramref name="onPage"/> по одной и тут же
    /// забываются — весь каталог (15 тыс. JsonElement = десятки МБ документов в куче больших объектов) больше не копится в списке до конца загрузки.
    /// Копии филиалов отбрасываются на лету (их id спрашиваются до первой страницы). Возвращает число переданных товаров.</summary>
    public async Task<int> ProductsCatalogStreamAsync(int limit, int maxPages, Action<List<JsonElement>> onPage, CancellationToken ct = default, CatalogFullResume? resume = null)
    {
        ArgumentNullException.ThrowIfNull(onPage);
        var skip = await LoadBranchCopyIdsAsync(ct).ConfigureAwait(false);
        var (delivered, _, skipped) = await FetchCatalogPagesAsync(limit, maxPages, onPage, null, skip, ct, resume).ConfigureAwait(false);
        if (skipped > 0)
            PosLogger.Log($"CATALOG: копий товаров филиалов убрано из каталога основного склада: {skipped}.", "CATALOG");
        return delivered;
    }

    /// <summary>2026-11-02 (Н3-01): размер страницы каталога. Просим 300, сервер NurCRM отдаёт по 100 (журнал 02.11: 155 страниц на 15 461 товар); раньше
    /// это терялось: «есть ли следующая страница» без ссылки next считалось по 300. Теперь по первой странице запоминаем, сколько сервер реально отдал, и
    /// дальше просим именно столько (сутки; потом снова пробуем 300 — вдруг сервер разрешил больше).</summary>
    // 2026-12-11 (ответ Умара 11.12): сервер разрешает page_size до 500 (пока не выкачено — сколько отдал, столько и берём, см. потолок ниже).
    private const int DefaultCatalogPageSize = 500;
    private static readonly TimeSpan PageCapMemory = TimeSpan.FromHours(24);
    private static int _serverPageCap;
    private static DateTime _serverPageCapUtc = DateTime.MinValue;

    private static int CurrentCatalogPageSize() =>
        Volatile.Read(ref _serverPageCap) is var cap && cap > 0 && DateTime.UtcNow - _serverPageCapUtc < PageCapMemory ? cap : DefaultCatalogPageSize;

    private static bool HasNextLink(JsonElement data) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty("next", out var next) && next.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(next.GetString());

    /// <summary>2026-11-02: пауза между страницами полной загрузки. Идёт оплата или смена — ждём её конца (до 20 с); кассир работает (открытый чек) —
    /// 500 мс между страницами, просто ввод в последние 10 минут — 200 мс; простой — без пауз. Полная загрузка не должна мешать оплате.</summary>
    private static async Task PaceBetweenPagesAsync(CancellationToken ct)
    {
        for (var i = 0; i < 80 && ApiThrottle.CriticalInFlight; i++)
            await Task.Delay(250, ct).ConfigureAwait(false);
        var gapMs = SyncCenter.OpenCheck ? 500 : SyncCenter.IsQuiet() ? 0 : 200;
        if (gapMs > 0)
            await Task.Delay(gapMs, ct).ConfigureAwait(false);
    }

    /// <summary>Исключение, прервавшее загрузку страниц, — одна строка в журнал (вместо строки на каждую страницу): на какой странице и сколько успели.
    /// Всегда false: используется как фильтр catch, само исключение идёт дальше без изменений.</summary>
    private static bool LogFullLoadAbort(Exception ex, int page, int pagesRead, int delivered, System.Diagnostics.Stopwatch watch, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || (ex is OperationCanceledException && ex is not TaskCanceledException))
            return false; // отмена по просьбе — не обрыв
        if (pagesRead == 0 && ex is ApiException { StatusCode: 404 })
            return false; // нет такого адреса — следующий путь, не обрыв
        PosLogger.Log($"CATALOG full: прервана на странице {page} (загружено {delivered} товаров за {watch.Elapsed.TotalSeconds:0} с): {ex.GetType().Name}: {ex.Message}", "CATALOG");
        return false;
    }

    /// <summary>Ядро загрузки страниц каталога. <paramref name="sink"/> получает новые (без повторов) товары каждой страницы; <paramref name="restart"/> —
    /// сброс накопленного при переходе на запасной адрес (null — потоковый режим: после первой переданной страницы запасной адрес не пробуем).
    /// Возвращает (передано, достигнут лимит, отброшено по <paramref name="skipIds"/>).</summary>
    private async Task<(int Delivered, bool LimitHit, int Skipped)> FetchCatalogPagesAsync(
        int limit, int maxPages, Action<List<JsonElement>> sink, Action? restart, HashSet<string>? skipIds, CancellationToken ct, CatalogFullResume? resume = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var paths = new[] { "api/main/products/list/", "api/main/products/" };
        ApiException? last404 = null;
        limit = Math.Max(1, limit);
        maxPages = maxPages <= 0 ? 100 : Math.Max(1, maxPages);
        var delivered = 0;
        var skipped = 0;

        foreach (var path in paths)
        {
            restart?.Invoke();
            seen.Clear();
            delivered = 0;
            skipped = 0;
            var page = 1;
            var pagesRead = 0;
            var pageSize = CurrentCatalogPageSize();
            // 2026-11-06 (Б-9): докачка — идём с сохранённой страницы тем же размером страницы, что в прошлый раз (номера страниц должны совпасть).
            var resumed = false;
            if (resume is { StartPage: > 1 } && path == paths[0])
            {
                page = resume.StartPage;
                if (resume.PageSize > 0)
                    pageSize = resume.PageSize;
                resumed = true;
                PosLogger.Log($"CATALOG full: продолжаю оборванную загрузку со страницы {page} (по {pageSize}), а не с первой.", "CATALOG");
            }

            if (resume is not null)
                resume.FromStart = !resumed;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var lastProgress = TimeSpan.Zero;
            var ahead = new Dictionary<int, (Task<JsonElement> Task, int Size)>(); // 2026-12-11: страницы, запрошенные заранее (две параллельно)

            try
            {
                var hasNext = true;
                int? serverTotal = null; // 2026-11-21: «всего» по ответу сервера (count) — для сверки «загружено N из M»

                while (hasNext && delivered < limit && page <= maxPages)
                {
                    ct.ThrowIfCancellationRequested();
                    if (page > 1)
                        await PaceBetweenPagesAsync(ct).ConfigureAwait(false);
                    var requestedSize = pageSize;
                    var qs = new Dictionary<string, string>
                    {
                        ["page"] = page.ToString(CultureInfo.InvariantCulture),
                        ["page_size"] = requestedSize.ToString(CultureInfo.InvariantCulture),
                    };

                    // 2026-12-11 (ответ Умара 11.12): страница могла быть запрошена заранее тем же размером — берём её ответ, иначе запрос как раньше.
                    var data = ahead.Remove(page, out var early) && early.Size == requestedSize
                        ? await early.Task.ConfigureAwait(false)
                        : await RequestPageResumingAsync(path, qs, page, ct).ConfigureAwait(false);
                    var batch = NurMarketApiClient.UnwrapList(data);
                    if (batch.Count == 0)
                        break;
                    // 2026-11-06 (Б-9): первая страница докачки пришла короче запрошенного, а следующая есть, — сервер теперь режет страницу иначе, номера страниц
                    // прошлой попытки не совпадают с нынешними. Не гадаем: начинаем с первой (то, что уже записано, остаётся).
                    if (resumed && pagesRead == 0 && batch.Count < requestedSize && HasNextLink(data))
                    {
                        PosLogger.Log($"CATALOG full: страница {page} пришла по {batch.Count} вместо {requestedSize} — размер страницы изменился, докачка невозможна, загрузка с первой страницы.", "CATALOG");
                        resumed = false;
                        resume!.FromStart = true;
                        AbandonAhead(ahead);
                        page = 1;
                        pageSize = CurrentCatalogPageSize();
                        seen.Clear();
                        delivered = 0;
                        skipped = 0;
                        continue;
                    }

                    pagesRead++;

                    // 2026-11-02 (Н3-01): сервер отдал меньше, чем просили, а следующая страница есть, — это его потолок на страницу. Запоминаем и дальше
                    // просим ровно столько (номера страниц те же: сервер и так считает по своему размеру).
                    if (page == 1 && batch.Count < requestedSize && HasNextLink(data))
                    {
                        pageSize = batch.Count;
                        if (Volatile.Read(ref _serverPageCap) != pageSize)
                            PosLogger.Log($"CATALOG: сервер отдаёт страницу каталога по {pageSize} товаров (просили {requestedSize}) — дальше просим {pageSize}.", "CATALOG");
                        Volatile.Write(ref _serverPageCap, pageSize);
                        _serverPageCapUtc = DateTime.UtcNow;
                    }

                    // 2026-10-30 (15 тыс. товаров): «Загружено N из M» для Склада — M из поля count ответа сервера (DRF).
                    var expected = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("count", out var cnt) && cnt.ValueKind == JsonValueKind.Number
                        && cnt.TryGetInt32(out var c) ? c : (int?)null;
                    if (expected is not null)
                        serverTotal = expected;
                    FullLoadProgress?.Invoke(delivered + batch.Count, expected);
                    FullLoadPage?.Invoke(batch);
                    PrefetchAhead(ahead, path, page, pageSize, maxPages, limit - delivered - batch.Count, HasNextPage(data, batch.Count, pageSize), expected, ct);

                    var fresh = new List<JsonElement>(batch.Count);
                    var limitHit = false;
                    foreach (var p in batch)
                    {
                        var pid = TryProductIdString(p);
                        if (string.IsNullOrEmpty(pid) || !seen.Add(pid))
                            continue;
                        if (skipIds is not null && skipIds.Contains(pid))
                        {
                            skipped++;
                            continue;
                        }

                        fresh.Add(p);
                        if (delivered + fresh.Count >= limit)
                        {
                            limitHit = true;
                            break;
                        }
                    }

                    if (fresh.Count > 0)
                    {
                        sink(fresh);
                        delivered += fresh.Count;
                    }

                    // 2026-11-02 (Н3-02): строка на каждую страницу (155 на загрузку, 58 % журнала) заменена одним итогом ниже; для долгих загрузок —
                    // «идёт» раз в минуту, чтобы медленная синхронизация не выглядела в журнале зависшей.
                    if (watch.Elapsed - lastProgress >= TimeSpan.FromSeconds(60))
                    {
                        lastProgress = watch.Elapsed;
                        PosLogger.Log($"CATALOG full: идёт — страница {page}, загружено {delivered}{(expected is { } all ? $" из {all}" : "")} товаров за {watch.Elapsed.TotalSeconds:0} с.", "CATALOG");
                    }

                    if (limitHit)
                    {
                        PosLogger.Log($"CATALOG full: {delivered} товаров (достигнут предел) за {watch.Elapsed.TotalSeconds:0} с, страниц {pagesRead}.", "CATALOG");
                        return (delivered, true, skipped);
                    }

                    hasNext = HasNextPage(data, batch.Count, pageSize);
                    page++;
                    // 2026-11-06 (Б-9): страница отдана — вызывающий записывает накопленное в базу и сохраняет ход (следующая страница), чтобы обрыв не вернул нас к первой.
                    if (hasNext && resume?.PageDone is { } pageDone)
                        await pageDone(page, pageSize, delivered).ConfigureAwait(false);
                }

                // Запрос по этому пути отработал без исключения — значит это и есть рабочий
                // эндпоинт для этого аккаунта, даже если товаров 0 (пустой каталог). Раньше
                // здесь стояло "if (outList.Count > 0)", из-за чего пустой, но УСПЕШНЫЙ
                // результат ошибочно считался поводом пробовать запасной путь — а тот у
                // части аккаунтов не существует (404), и этот чужой 404 в итоге выдавался
                // наружу как "не удалось загрузить каталог" вместо честного "каталог пуст".
                PosLogger.Log($"CATALOG full: {delivered} товаров за {watch.Elapsed.TotalSeconds:0} с, страниц {pagesRead} (по {pageSize}).", "CATALOG");
                // 2026-11-21 (жалоба магазина «склад в кассе не загружает все товары»): сверка с числом на сервере. Копии филиалов (skipped) в каталог не идут, но считаются «пришедшими».
                LastFullLoadReport = new FullLoadReport(serverTotal, delivered + skipped, resumed, DateTime.UtcNow);
                if (serverTotal is { } srvTotal && !resumed && delivered + skipped < srvTotal)
                    PosLogger.Log($"CATALOG full: ВНИМАНИЕ — сервер сообщает {srvTotal} товаров, пришло {delivered + skipped} (копий филиалов {skipped}); часть товаров не загружена.", "CATALOG");
                return (delivered, false, skipped);
            }
            catch (Exception ex) when (LogFullLoadAbort(ex, page, pagesRead, delivered, watch, ct))
            {
                throw; // недостижимо: фильтр всегда false, исключение идёт к следующему catch
            }
            catch (ApiException e)
            {
                last404 = e;
                // Потоковый режим: часть страниц уже передана — запасной адрес дал бы повторы, отдаём ошибку.
                if (e.StatusCode != 404 || (restart is null && delivered > 0))
                    throw;
            }
            finally
            {
                AbandonAhead(ahead); // 2026-12-11: лишние заранее запрошенные страницы (предел, обрыв, конец) — их ошибки не остаются ненаблюдаемыми
            }
        }

        if (last404 != null && delivered == 0)
            throw last404;
        return (delivered, false, skipped);
    }

    /// <summary>2026-10-30 (15 тыс. товаров): ход полной загрузки каталога — (загружено, всего по ответу сервера или null). Для надписи
    /// «Загружено N из M» на Складе; вызывается из фонового потока.</summary>
    public static event Action<int, int?>? FullLoadProgress;

    /// <summary>2026-11-21: итог последней полной загрузки по страницам — Total: «count» сервера (null — не прислал), Seen: сколько товаров пришло (с копиями филиалов),
    /// Resumed: загрузка шла с середины (докачка) — тогда Seen неполный и сравнивать его с Total нельзя.</summary>
    public sealed record FullLoadReport(int? Total, int Seen, bool Resumed, DateTime AtUtc);

    public static FullLoadReport? LastFullLoadReport { get; internal set; }

    /// <summary>2026-10-30 (холодный старт на 16 тыс.): очередная страница полной загрузки — при пустой базе кассы её товары сразу пишутся
    /// в базу и показываются (поиск и скан по уже загруженной части), не дожидаясь всех 155 страниц.</summary>
    public static event Action<List<JsonElement>>? FullLoadPage;

    /// <summary>2026-10-30: первая загрузка лентой (AvaloniaCatalogCacheService) сообщает ход тем же событиям, что загрузка по страницам.</summary>
    public static void ReportFullLoad(int loaded, int? total, List<JsonElement> batch)
    {
        FullLoadProgress?.Invoke(loaded, total);
        FullLoadPage?.Invoke(batch);
    }

    /// <summary>2026-12-11 (ответ Умара 11.12: лимит 300 запросов в минуту на пользователя, можно 2 страницы параллельно): пока разбирается страница <paramref name="page"/>,
    /// заранее запрашиваются следующие — всего не больше двух в пути. Вторая вперёд — только если по count сервера известно, что она существует (иначе 404 у DRF).
    /// Идёт оплата / открыт чек / сервер просит паузу (429) — заранее не запрашиваем, страницы идут по одной, как раньше. 429 на странице — пауза и повтор внутри RequestPageResumingAsync.</summary>
    internal const int ParallelCatalogPages = 2;

    private void PrefetchAhead(Dictionary<int, (Task<JsonElement> Task, int Size)> ahead, string path, int page, int pageSize, int maxPages, int remainingLimit,
        bool hasNext, int? serverTotal, CancellationToken ct)
    {
        if (!hasNext || remainingLimit <= 0 || pageSize <= 0 || ApiThrottle.CriticalInFlight || SyncCenter.OpenCheck || ApiThrottle.RemainingBlock > TimeSpan.Zero)
            return;
        var lastKnown = serverTotal is { } total ? (int)Math.Ceiling(total / (double)pageSize) : page + 1;
        for (var next = page + 1; next <= page + ParallelCatalogPages && next <= maxPages && next <= lastKnown; next++)
        {
            if (ahead.ContainsKey(next))
                continue;
            if ((next - page - 1) * pageSize >= remainingLimit)
                break; // предел загрузки наступит раньше — лишнее не просим
            var qs = new Dictionary<string, string>
            {
                ["page"] = next.ToString(CultureInfo.InvariantCulture),
                ["page_size"] = pageSize.ToString(CultureInfo.InvariantCulture),
            };
            ahead[next] = (RequestPageResumingAsync(path, qs, next, ct), pageSize);
        }
    }

    private static void AbandonAhead(Dictionary<int, (Task<JsonElement> Task, int Size)> ahead)
    {
        foreach (var (_, (task, _)) in ahead)
            _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        ahead.Clear();
    }

    /// <summary>2026-10-30: сколько раз подряд одна страница каталога может получить 429, прежде чем загрузка сдастся.</summary>
    internal const int MaxThrottleRetriesPerPage = 10;

    /// <summary>2026-10-30 (15 тыс. товаров, журнал владельца 30.10): у NurMarketApiClient нет повтора при 429, и один отказ на странице 21 из 155
    /// ронял ВСЮ полную загрузку — следующая начиналась со страницы 1 (за 16:03–16:37 — 12 повторов с нуля, ни одной успешной, пока шла массовая
    /// загрузка карточек). Теперь 429 — пауза, которую просит сервер (общий щит ApiThrottle, не меньше 1 с × номер попытки), и повтор ЭТОЙ
    /// же страницы, а не всего каталога с нуля; страницы идут по одной (запрос низкого приоритета, не штурмуем сервер).</summary>
    private async Task<JsonElement> RequestPageResumingAsync(string path, Dictionary<string, string> qs, int page, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // Пауза Retry-After и «фоновые — по одному» уже соблюдаются общим щитом (ApiThrottle.WaitShieldAsync) перед каждым запросом.
                return await _client.RequestAsync(HttpMethod.Get, path, null, qs, ct).ConfigureAwait(false);
            }
            catch (ApiException e) when (e.StatusCode == 429 && attempt < MaxThrottleRetriesPerPage && !ct.IsCancellationRequested)
            {
                var pause = ApiThrottle.RemainingBlock;
                var floor = TimeSpan.FromSeconds(Math.Min(attempt, 20));
                if (pause < floor)
                    pause = floor;
                PosLogger.Log($"CATALOG fetch: страница {page} — сервер занят (429), пауза {pause.TotalSeconds:0} с и повтор этой же страницы (попытка {attempt + 1}).", "CATALOG");
                await Task.Delay(pause, ct).ConfigureAwait(false);
            }
        }
    }

    // ── Варианты товара (2026-10-01, магазин одежды) ─────────────────────────────

    public async Task<List<ProductVariantDto>> GetProductVariantsAsync(string productId, CancellationToken ct = default)
    {
        var result = new List<ProductVariantDto>();
        if (string.IsNullOrWhiteSpace(productId))
            return result;
        var data = await _client.RequestAsync(HttpMethod.Get,
            $"api/main/products/{Uri.EscapeDataString(productId.Trim())}/variants/", null, null, ct).ConfigureAwait(false);
        var rows = data.ValueKind == JsonValueKind.Array
            ? data
            : data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var r) ? r : default;
        if (rows.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var row in rows.EnumerateArray())
            result.Add(ParseVariant(row));
        return result;
    }

    public async Task<ProductVariantDto> SaveProductVariantAsync(string productId, ProductVariantDto variant, CancellationToken ct = default)
    {
        var pid = Uri.EscapeDataString(productId.Trim());
        var body = new Dictionary<string, object?>
        {
            ["size"] = variant.Size.Trim(),
            ["color"] = variant.Color.Trim(),
            ["barcode"] = string.IsNullOrWhiteSpace(variant.Barcode) ? null : variant.Barcode.Trim(),
            ["quantity"] = variant.Quantity.ToString("0.###", CultureInfo.InvariantCulture),
            ["price"] = variant.Price is { } p ? p.ToString("0.00", CultureInfo.InvariantCulture) : null,
            ["is_active"] = variant.IsActive,
        };
        if (!variant.SendQuantity && !string.IsNullOrWhiteSpace(variant.Id))
            body.Remove("quantity"); // 2026-11-01: остаток размера не менялся — не затираем продажи
        var data = string.IsNullOrWhiteSpace(variant.Id)
            ? await _client.RequestAsync(HttpMethod.Post, $"api/main/products/{pid}/variants/", body, null, ct).ConfigureAwait(false)
            : await _client.RequestAsync(HttpMethod.Patch, $"api/main/products/{pid}/variants/{Uri.EscapeDataString(variant.Id!)}/", body, null, ct).ConfigureAwait(false);
        return ParseVariant(data);
    }

    public async Task DeleteProductVariantAsync(string productId, string variantId, CancellationToken ct = default) =>
        await _client.RequestAsync(HttpMethod.Delete,
            $"api/main/products/{Uri.EscapeDataString(productId.Trim())}/variants/{Uri.EscapeDataString(variantId.Trim())}/",
            null, null, ct).ConfigureAwait(false);

    private static ProductVariantDto ParseVariant(JsonElement row)
    {
        string? S(string name) => row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null }
            : null;
        double? D(string name) => double.TryParse(S(name), NumberStyles.Any, CultureInfo.InvariantCulture, out var x) ? x : null;
        return new ProductVariantDto
        {
            Id = S("id"),
            Size = S("size") ?? "",
            Color = S("color") ?? "",
            Barcode = S("barcode"),
            Quantity = D("quantity") ?? 0,
            Price = D("price"),
            IsActive = !(row.ValueKind == JsonValueKind.Object && row.TryGetProperty("is_active", out var a) && a.ValueKind == JsonValueKind.False),
        };
    }

    // 2026-12-23 (вопрос бэкенда №19, нагрузка): какой адрес карточки отвечает на этом сервере — запоминается на процесс. Раньше каждый 404/405/410 первого адреса
    // (в т. ч. 404 удалённого товара) давал второй запрос в products/list/{id}/. 0 — не знаем, 1 — products/{id}/, 2 — только products/list/{id}/.
    // Запоминается по адресу сервера (смена сервера/стенда — узнаём заново).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> DetailPathModes = new(StringComparer.OrdinalIgnoreCase);

    private string DetailModeKey => _client.BaseAddress.GetLeftPart(UriPartial.Authority);

    internal int DetailPathModeForTests => DetailPathModes.TryGetValue(DetailModeKey, out var m) ? m : 0;

    public async Task<JsonElement?> ProductsDetailAsync(string productId, CancellationToken ct = default)
    {
        var pid = Uri.EscapeDataString(productId.Trim());
        if (pid.Length == 0)
            return null;
        var mode = DetailPathModes.TryGetValue(DetailModeKey, out var known) ? known : 0;
        var paths = mode switch
        {
            1 => new[] { $"api/main/products/{pid}/" },
            2 => new[] { $"api/main/products/list/{pid}/" },
            _ => new[] { $"api/main/products/{pid}/", $"api/main/products/list/{pid}/" },
        };
        var firstMissing = false;
        for (var i = 0; i < paths.Length; i++)
        {
            try
            {
                var data = await _client.RequestAsync(HttpMethod.Get, paths[i], null, null, ct).ConfigureAwait(false);
                if (data.ValueKind != JsonValueKind.Object)
                    continue;
                JsonElement? found = null;
                if (data.TryGetProperty("data", out var inner) && inner.ValueKind == JsonValueKind.Object &&
                    inner.TryGetProperty("id", out _))
                    found = inner.Clone();
                else if (data.TryGetProperty("id", out _))
                    found = data.Clone();
                if (found is not null)
                {
                    if (mode == 0 && (i == 0 || firstMissing))
                        DetailPathModes[DetailModeKey] = i == 0 ? 1 : 2;
                    return found;
                }
            }
            catch (ApiException e)
            {
                if (e.StatusCode is 404 or 405 or 410)
                {
                    // Адрес карточки известен и отвечает — 404/410 значит «товара нет» (удалён): второй адрес не спрашиваем.
                    if (mode != 0)
                        return null;
                    // 2026-12-24 (ответ бэкенда к №19): адреса products/list/{id}/ на сервере нет — 404/410 первого адреса значит «товар в архиве или удалён»,
                    // второй запрос не шлём. Запасной путь остаётся только для 405 (очень старый сервер без GET products/{id}/).
                    if (i == 0 && e.StatusCode is 404 or 410)
                        return null;
                    firstMissing = i == 0;
                    continue;
                }
                return null;
            }
        }

        return null;
    }

    public async Task<bool> TrySetProductStockAsync(string productId, double quantity, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return false;

        var escaped = Uri.EscapeDataString(productId.Trim());
        var qtyText = quantity.ToString("0.###", CultureInfo.InvariantCulture);
        var bodies = new[]
        {
            new Dictionary<string, string> { ["stock_quantity"] = qtyText, ["quantity"] = qtyText },
            new Dictionary<string, string> { ["quantity"] = qtyText },
        };

        var paths = new[]
        {
            $"api/main/products/{escaped}/",
            $"api/main/products/list/{escaped}/",
            $"api/main/agents/me/products/{escaped}/",
        };

        foreach (var path in paths)
        {
            foreach (var body in bodies)
            {
                try
                {
                    await _client.RequestAsync(HttpMethod.Patch, path, body, null, ct).ConfigureAwait(false);
                    return true;
                }
                catch (ApiException ex) when (ex.StatusCode is 404 or 405)
                {
                    /* next */
                }
            }
        }

        return false;
    }

    /// <summary>Удаление товара (2026-09-07): DELETE по тем же двум путям карточки, что и
    /// PATCH в TrySetProductStockAsync/UpdateProductAsync — сервер отдаёт карточку то по
    /// "products/{id}/", то по "products/list/{id}/"; 404/405 = путь не тот, пробуем следующий.
    /// Успешный DELETE в DRF отвечает 204 без тела — RequestAsync на пустое тело возвращает
    /// default(JsonElement), это не ошибка.</summary>
    public async Task<bool> DeleteProductAsync(string productId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return false;

        var escaped = Uri.EscapeDataString(productId.Trim());
        foreach (var path in new[] { $"api/main/products/{escaped}/", $"api/main/products/list/{escaped}/" })
        {
            try
            {
                await _client.RequestAsync(HttpMethod.Delete, path, null, null, ct).ConfigureAwait(false);
                return true;
            }
            catch (ApiException ex) when (ex.StatusCode is 404 or 405)
            {
                /* next */
            }
        }

        return false;
    }

    public Task ArchiveProductAsync(string productId, CancellationToken ct = default) => PostArchiveAsync(productId, "archive", ct);

    public Task UnarchiveProductAsync(string productId, CancellationToken ct = default) => PostArchiveAsync(productId, "unarchive", ct);

    public async Task<List<JsonElement>> ListArchivedProductsAsync(IProgress<(int Loaded, int? Total)>? progress = null, CancellationToken ct = default, Action<JsonElement>? onFound = null)
    {
        // 2026-11-02 (аудит №2, С3-12; приёмка круга 3): архив читается постранично ДО КОНЦА (раньше — 10 страниц, и из 15 461 товара видна была часть, а окно писало «архив пуст»).
        // Запрос: include_archived=1 и фильтр is_archived=true (если сервер его знает, придут только архивные; не знает — придут все, и отбираем помеченные is_archived/archived сами).
        // Неожиданный ответ (не список и не объект с results) — исключение, окно скажет «Не удалось загрузить архив», а не «пусто».
        var result = new List<JsonElement>();
        const int pageSize = 300;
        const int maxPages = 400; // до 120 000 товаров — страховка от бесконечного цикла
        int? total = null;
        var scanned = 0;
        for (var page = 1; page <= maxPages; page++)
        {
            ct.ThrowIfCancellationRequested();
            var qs = new Dictionary<string, string>
            {
                ["include_archived"] = "1",
                ["is_archived"] = "true",
                ["page"] = page.ToString(CultureInfo.InvariantCulture),
                ["page_size"] = pageSize.ToString(CultureInfo.InvariantCulture),
            };
            var data = await _client.RequestAsync(HttpMethod.Get, "api/main/products/list/", null, qs, ct).ConfigureAwait(false);
            var isList = data.ValueKind == JsonValueKind.Array
                         || (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var rs) && rs.ValueKind == JsonValueKind.Array);
            if (!isList)
                throw new InvalidOperationException("Неожиданный ответ сервера при загрузке архива товаров.");
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("count", out var countEl) && countEl.TryGetInt32(out var count))
                total = count;
            var batch = NurMarketApiClient.UnwrapList(data);
            scanned += batch.Count;
            foreach (var item in batch)
                if (ProductCatalogMapper.IsArchived(item))
                {
                    var copy = item.Clone();
                    result.Add(copy);
                    onFound?.Invoke(copy); // 2026-11-03 (аудит №3, Т3-04): найденное показывается сразу, не после чтения всех страниц
                }
            progress?.Report((scanned, total));
            var hasNext = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("next", out var next) && next.ValueKind == JsonValueKind.String
                          && !string.IsNullOrWhiteSpace(next.GetString());
            if (!hasNext && (data.ValueKind != JsonValueKind.Array ? true : batch.Count < pageSize))
                break;
            if (batch.Count == 0)
                break;
        }
        return result;
    }

    private async Task PostArchiveAsync(string productId, string action, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(productId))
            throw new ArgumentException("Не указан товар.", nameof(productId));
        await _client.RequestAsync(HttpMethod.Post, $"api/main/products/{Uri.EscapeDataString(productId.Trim())}/{action}/", new Dictionary<string, object?>(), null, ct).ConfigureAwait(false);
    }

    public Task<List<string>> GetCategoryNamesAsync(CancellationToken ct = default) =>
        ObserveFault(FetchReferenceNamesAsync("api/main/categories/", ct));

    public Task<List<string>> GetBrandNamesAsync(CancellationToken ct = default) =>
        ObserveFault(FetchReferenceNamesAsync("api/main/brands/", ct));

    /// <summary>2026-11-06 (баг 3 журнала клиента): карточка товара запускает категории и бренды двумя задачами и ждёт их по очереди — если первая упала
    /// (сессия недействительна, нет сети), вторая падала «ничьей» и уходила в TaskScheduler.UnobservedTaskException (ERROR «Unobserved task exception» в журнале).
    /// Сбой читаем сразу (свойство Exception): тому, кто ждёт задачу, исключение приходит как прежде, а в журнал ничего лишнего не попадает.</summary>
    private static Task<List<string>> ObserveFault(Task<List<string>> task)
    {
        _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    public Task CreateCategoryAsync(string name, CancellationToken ct = default) =>
        _client.RequestAsync(HttpMethod.Post, "api/main/categories/",
            new Dictionary<string, string> { ["name"] = name.Trim() }, null, ct);

    public Task CreateBrandAsync(string name, CancellationToken ct = default) =>
        _client.RequestAsync(HttpMethod.Post, "api/main/brands/",
            new Dictionary<string, string> { ["name"] = name.Trim() }, null, ct);

    /// <summary>Справочники категорий/брендов (2026-09-07): DRF-пагинация
    /// {"count","next","results":[{id,name,parent}]}, как у списка товаров — идём по страницам,
    /// пока "next" не станет null. Наружу только имена: карточка товара отправляет
    /// category_name/brand_name (см. UpdateProductAsync), сервер сопоставляет по имени.</summary>
    private async Task<List<string>> FetchReferenceNamesAsync(string path, CancellationToken ct)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var page = 1; page <= 50; page++)
        {
            ct.ThrowIfCancellationRequested();
            var qs = new Dictionary<string, string>
            {
                ["page"] = page.ToString(CultureInfo.InvariantCulture),
                ["page_size"] = "300",
            };

            var data = await _client.RequestAsync(HttpMethod.Get, path, null, qs, ct).ConfigureAwait(false);
            if (!TryGetReferenceResults(data, out var results))
                break;

            var pageCount = 0;
            foreach (var item in results.EnumerateArray())
            {
                pageCount++;
                if (item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("name", out var nameEl)
                    && nameEl.ValueKind == JsonValueKind.String
                    && nameEl.GetString()?.Trim() is { Length: > 0 } name
                    && seen.Add(name))
                {
                    names.Add(name);
                }
            }

            var hasNext = data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("next", out var next)
                && next.ValueKind == JsonValueKind.String;
            if (pageCount == 0 || !hasNext)
                break;
        }

        names.Sort(StringComparer.CurrentCultureIgnoreCase);
        return names;
    }

    private static bool TryGetReferenceResults(JsonElement data, out JsonElement results)
    {
        if (data.ValueKind == JsonValueKind.Array)
        {
            results = data;
            return true;
        }

        if (data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("results", out results)
            && results.ValueKind == JsonValueKind.Array)
        {
            return true;
        }

        results = default;
        return false;
    }

    public async Task<string?> UploadProductImageAsync(string productId, string localFilePath, bool isPrimary, CancellationToken ct = default)
    {
        var pid = Uri.EscapeDataString(productId.Trim());
        var fields = new Dictionary<string, string> { ["is_primary"] = isPrimary ? "true" : "false" };
        var result = await _client
            .UploadFileAsync($"api/main/products/{pid}/images/", "image", localFilePath, fields, ct)
            .ConfigureAwait(false);

        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("image_url", out var url) &&
            url.ValueKind == JsonValueKind.String)
            return url.GetString();

        return null;
    }

    // 2026-12-04 (удалить фото / сделать главным): работа с уже загруженными фото товара — те же адреса, что у загрузки.
    public Task<JsonElement> ListProductImagesAsync(string productId, CancellationToken ct = default) =>
        _client.RequestAsync(HttpMethod.Get, $"api/main/products/{Uri.EscapeDataString(productId.Trim())}/images/", null, null, ct);

    public Task SetProductImagePrimaryAsync(string productId, string imageId, bool isPrimary, CancellationToken ct = default) =>
        _client.RequestAsync(HttpMethod.Patch, ProductImagePath(productId, imageId), new Dictionary<string, object?> { ["is_primary"] = isPrimary }, null, ct);

    public async Task DeleteProductImageAsync(string productId, string imageId, CancellationToken ct = default)
    {
        try
        {
            await _client.RequestAsync(HttpMethod.Delete, ProductImagePath(productId, imageId), null, null, ct).ConfigureAwait(false);
        }
        catch (ApiException ex) when (ex.StatusCode == 404)
        {
            // фото уже удалили (с сайта или с телефона) — цель достигнута
        }
    }

    private static string ProductImagePath(string productId, string imageId) =>
        $"api/main/products/{Uri.EscapeDataString(productId.Trim())}/images/{Uri.EscapeDataString(imageId.Trim())}/";

    public async Task<int> GetWeightProductCountAsync(CancellationToken ct = default)
    {
        var qs = new Dictionary<string, string> { ["is_weight"] = "true", ["page"] = "1", ["page_size"] = "1" };
        var data = await _client.RequestAsync(HttpMethod.Get, "api/main/products/list/", null, qs, ct).ConfigureAwait(false);
        return data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("count", out var countEl)
            && countEl.ValueKind == JsonValueKind.Number
            && countEl.TryGetInt32(out var count)
            ? count
            : 0;
    }

    public async Task SetProductPluAsync(string productId, int plu, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?> { ["plu"] = plu };
        await _client.RequestAsync(HttpMethod.Patch, $"api/main/products/{Uri.EscapeDataString(productId)}/", body, null, ct)
            .ConfigureAwait(false);
    }

    public async Task<bool> SendProductsToScaleAsync(int pluStart, IReadOnlyList<string> productIds, CancellationToken ct = default)
    {
        var body = new { plu_start = pluStart, product_ids = productIds };
        await _client.RequestAsync(HttpMethod.Post, "api/users/scales/send-products/", body, null, ct)
            .ConfigureAwait(false);
        return true;
    }

    public Task<byte[]?> DownloadScaleExportAsync(bool translit = true, CancellationToken ct = default)
    {
        var qs = new Dictionary<string, string> { ["format"] = "txp", ["translit"] = translit ? "1" : "0" };
        return _client.DownloadAsync("api/main/products/scale-export/", qs, ct);
    }

    /// <summary>Адрес создания товара — подтверждён через DevTools живого сайта (Network,
    /// 2026-09-04): реальный эндпоинт "api/main/products/create-manual/", а не "api/main/products/"
    /// (тот отвечал то 404, то 405 — существует, но POST не принимает). Остальные пути оставлены
    /// как запасной вариант на случай, если у части аккаунтов маршрут всё же другой.</summary>
    public async Task<JsonElement> CreateProductAsync(ProductEditRequest request, CancellationToken ct = default)
    {
        var body = BuildProductBody(request);
        var paths = new[]
        {
            "api/main/products/create-manual/",
            "api/main/products/list/",
            "api/main/products/",
            "api/main/agents/me/products/",
        };

        // 2026-11-01 (аудит 10 из 10, С-03): ключ повтора — заголовком Idempotency-Key (сервер, не знающий заголовка, его игнорирует).
        var keyHeaders = request.IdempotencyKey is { Length: > 0 } idemKey
            ? new Dictionary<string, string> { ["Idempotency-Key"] = idemKey.Trim() }
            : null;

        ApiException? last = null;
        foreach (var path in paths)
        {
            try
            {
                if (keyHeaders is null)
                    return await _client.RequestAsync(HttpMethod.Post, path, body, null, ct).ConfigureAwait(false);
                var (created, _) = await _client.RequestWithHeadersAsync(HttpMethod.Post, path, body, keyHeaders, ct).ConfigureAwait(false);
                return created;
            }
            catch (ApiException ex) when (ex.StatusCode is 404 or 405)
            {
                last = ex;
            }
            catch (ApiException ex) when (ProductRefusals.CodeOf(ex) is not null)
            {
                throw ProductRefusals.Translate(ex); // 2026-12-05: строгий режим сервера
            }
        }

        throw last!;
    }

    /// <summary>2026-12-05 (строгий режим сервера): отказы barcode_checksum / price_zero / price_below_cost — понятным текстом без чисел сервера (<see cref="ProductRefusals"/>).</summary>
    private static async Task<JsonElement> TranslatedRefusalAsync(Task<JsonElement> request)
    {
        try
        {
            return await request.ConfigureAwait(false);
        }
        catch (ApiException ex) when (ProductRefusals.CodeOf(ex) is not null)
        {
            throw ProductRefusals.Translate(ex);
        }
    }

    public async Task<JsonElement> UpdateProductAsync(string productId, ProductEditRequest request, CancellationToken ct = default)
    {
        var path = $"api/main/products/{Uri.EscapeDataString(productId.Trim())}/";
        // 2026-11-20 (ответ Умара 20.11, А.4): PATCH заменяет attributes ЦЕЛИКОМ. Копия карточки в окне могла устареть или не загрузиться (чужие ключи, part_no_norm) —
        // перед записью читаем свежий список с сервера и накладываем на него только то, что менял владелец. Нет такого товара (404) — пишем как есть.
        if (request.Attributes is { } own)
        {
            try
            {
                var card = await _client.RequestAsync(HttpMethod.Get, path, null, null, ct).ConfigureAwait(false);
                request.Attributes = NurMarketKassa.Models.Pos.AutoPartAttrWire.Merge(own, NurMarketKassa.Models.Pos.AutoPartAttrWire.ReadServer(card), request.PharmacyAttributes); // 2026-12-17: + карточка лекарства
            }
            catch (ApiException ex) when (ex.StatusCode == 404)
            {
                request.Attributes = NurMarketKassa.Models.Pos.AutoPartAttrWire.Sanitize(own);
            }
        }
        var saved = await TranslatedRefusalAsync(_client.RequestAsync(HttpMethod.Patch, path, BuildProductBody(request), null, ct)).ConfigureAwait(false);
        request.CategoryNotRemovedWhy = null;
        if (request.RemoveCategory)
        {
            // 2026-12-04: остальные поля уже записаны — отказ по категории не выдаём за «товар не сохранён» (повторное «Сохранить» могло бы дважды применить разницу остатка).
            try
            {
                await ClearProductCategoryAsync([productId], ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                PosLogger.Log($"PRODUCT save: карточка {productId} сохранена, категория не снята ({ex.Message}).", "WARNING");
                request.CategoryNotRemovedWhy = ServerOutageMonitor.FriendlyError(ex, showServerText: true);
            }
        }
        return saved;
    }

    public Task ClearProductCategoryAsync(IReadOnlyList<string> productIds, CancellationToken ct = default) =>
        _client.RequestAsync(HttpMethod.Patch, "api/main/products/bulk-update/",
            new Dictionary<string, object?> { ["ids"] = productIds.Select(i => i.Trim()).ToArray(), ["category"] = null }, null, ct);

    public async Task<JsonElement?> FindWarehouseProductByBarcodeAsync(string barcode, CancellationToken ct = default)
    {
        // 2026-11-11 (ответ Умара): без ?branch=<uuid> сервер ищет по всей компании и может отдать товар ЧУЖОГО филиала. Параметр branch=<uuid филиала кассы> добавляет
        // сам транспорт (NurMarketApiClient.BuildUri — активный филиал из профиля пользователя, закодирован Uri.EscapeDataString); филиала нет/неизвестен — параметра нет.
        // Один штрихкод у двух товаров — сервер отвечает ошибкой «неоднозначный штрихкод»: превращаем в AmbiguousBarcodeException, товар не подставляем.
        try
        {
            var data = await _client.RequestAsync(
                    HttpMethod.Get, $"api/main/products/warehouse-barcode/{Uri.EscapeDataString(barcode.Trim())}/", null, null, ct)
                .ConfigureAwait(false);
            // Ответ — {"product": {...}}; на всякий случай принимаем и голый объект товара.
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("product", out var product)
                && product.ValueKind == JsonValueKind.Object)
                return product.Clone();
            return data.ValueKind == JsonValueKind.Object ? data.Clone() : null;
        }
        catch (ApiException ex) when (ex.StatusCode == 404)
        {
            return null;
        }
        catch (ApiException ex) when (ex is not AmbiguousBarcodeException && AmbiguousBarcodeException.IsAmbiguous(ex))
        {
            PosLogger.Log($"Штрихкод {PurchaseReceivingService.MaskCode(barcode)}: сервер ответил «неоднозначный штрихкод» (код {ex.StatusCode}) — товар не подставляем.", "WARNING");
            throw new AmbiguousBarcodeException(ex.StatusCode, ex.Payload);
        }
    }

    public async Task<JsonElement?> FindGlobalProductByBarcodeAsync(string barcode, CancellationToken ct = default)
    {
        // 2026-10-03, владелец: «очень медленно». Сервер NurCRM отвечал по 40–60 с на запрос. Найденное в общей
        // базе запоминаем на компьютере (общая база — справочник, меняется редко): повторный скан — мгновенно.
        var key = barcode.Trim();
        // 2026-11-11: запись кэша, сделанная раньше под чужим кодом (до сверки), не отдаём.
        if (GlobalBarcodeCache.TryGet(key) is { } cached && PurchaseReceivingService.ServerAnswerHasCode(cached, ProductCodeLookup.Candidates(key), requireField: false))
            return cached;
        // 2026-10-27, владелец: «встрой справочник готовых наименований и обновляй из сервера». Сначала локальная копия справочника
        // (128 тыс. товаров, мгновенно и без интернета), сервер — только если кода там нет и о нём не отвечали «нет» за 24 часа;
        // найденное на сервере дописывается в копию. Все места, где ищут название по штрихкоду (карточка товара, приёмка,
        // массовое добавление), ходят сюда.
        return await GlobalProductCatalog.Instance.FindOrFetchAsync(key, FetchGlobalFromServerAsync, ct).ConfigureAwait(false);
    }

    private async Task<JsonElement?> FetchGlobalFromServerAsync(string key, CancellationToken ct)
    {
        try
        {
            var data = await _client.RequestAsync(
                    HttpMethod.Get, $"api/main/products/global-barcode/{Uri.EscapeDataString(key)}/", null, null, ct)
                .ConfigureAwait(false);
            if (data.ValueKind != JsonValueKind.Object)
                return null;
            var found = data.Clone();
            // 2026-11-11 (разбор «Кыргызстанские штрихкоды», п. 5): под отсканированным кодом кэшируем только ответ ИМЕННО про этот код (поля штрихкода нет — ответ на точный
            // запрос принимаем, как в приёмке); ответ про другой код в кэш не кладём — потребители его отбросят сами (ServerAnswerHasCode).
            if (PurchaseReceivingService.ServerAnswerHasCode(found, ProductCodeLookup.Candidates(key), requireField: false))
                GlobalBarcodeCache.Put(key, found);
            else
                PosLogger.Log($"Общая база: ответ по штрихкоду {PurchaseReceivingService.MaskCode(key)} — про другой код, в кэш не записан.", "CATALOG");
            return found;
        }
        catch (ApiException ex) when (ex.StatusCode == 404)
        {
            return null;
        }
    }

    public Task<JsonElement> CreateProductFromGlobalBarcodeAsync(string barcode, string name, double price, CancellationToken ct = default,
        IReadOnlyDictionary<string, object?>? allow = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["barcode"] = barcode.Trim(),
            ["name"] = name.Trim(),
            ["price"] = price.ToString("0.##", CultureInfo.InvariantCulture),
        };
        foreach (var kv in allow ?? new Dictionary<string, object?>())
            body[kv.Key] = kv.Value; // 2026-12-05: подтверждённые пользователем флаги allow_*
        return TranslatedRefusalAsync(_client.RequestAsync(HttpMethod.Post, "api/main/products/create-by-barcode/", body, null, ct));
    }

    public Task<JsonElement> PatchProductFieldsAsync(string productId, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default)
    {
        // 2026-11-11 (ответ Умара): цена выше предела сервера (продажа/опт 9 999 999,999, закупка 9 999 999 999,9999) — понятный отказ вместо ошибки сервера.
        if (ServerPriceLimits.ProductPriceProblem(FieldNumber(fields, "price"), FieldNumber(fields, "wholesale_price"), FieldNumber(fields, "purchase_price")) is { } priceProblem)
            throw new ApiException(priceProblem, 400);
        return TranslatedRefusalAsync(_client.RequestAsync(
            HttpMethod.Patch, $"api/main/products/{Uri.EscapeDataString(productId.Trim())}/", fields, null, ct));
    }

    private static IReadOnlyDictionary<string, string>? IfMatch(string? version) =>
        string.IsNullOrWhiteSpace(version) ? null : new Dictionary<string, string> { ["If-Match"] = version.Trim() };

    public Task<JsonElement> AddProductBarcodeAsync(string productId, string barcode, string? name, long? quantity, string? version, CancellationToken ct = default)
    {
        // 2026-11-21 (ответ Умара): name не пустое — иначе поле не шлём; quantity — целое > 0 или не шлём (0 и дробное сервер отклоняет); barcode ≤64, name ≤255.
        var code = (barcode ?? "").Trim();
        var body = new Dictionary<string, object?> { ["barcode"] = code.Length > InvoiceBarcodeRules.ServerBarcodeMax ? code[..InvoiceBarcodeRules.ServerBarcodeMax] : code };
        if (!string.IsNullOrWhiteSpace(name))
            body["name"] = name.Trim().Length > InvoiceBarcodeRules.ServerNameMax ? name.Trim()[..InvoiceBarcodeRules.ServerNameMax] : name.Trim();
        if (quantity is > 0)
            body["quantity"] = quantity.Value;
        return _client.RequestAsync(HttpMethod.Post, $"api/main/products/{Uri.EscapeDataString(productId.Trim())}/barcodes/", body, null, ct, null, IfMatch(version));
    }

    public Task<JsonElement> DeleteProductBarcodeAsync(string productId, string barcode, string? version, CancellationToken ct = default) =>
        _client.RequestAsync(HttpMethod.Delete, $"api/main/products/{Uri.EscapeDataString(productId.Trim())}/barcodes/{Uri.EscapeDataString((barcode ?? "").Trim())}/", null, null, ct, null, IfMatch(version));

    /// <summary>2026-11-11: атомарный перевод остатка в упаковки (см. ICatalogApiService). Ключ повтора — и в теле, и заголовком Idempotency-Key (как у прихода):
    /// повтор после обрыва с тем же ключом сервер не выполняет второй раз.</summary>
    public async Task<JsonElement> ConvertToPackagesAsync(string productId, IReadOnlyDictionary<string, object?> body, string idempotencyKey, CancellationToken ct = default)
    {
        var headers = new Dictionary<string, string> { ["Idempotency-Key"] = idempotencyKey.Trim() };
        var (data, _) = await _client.RequestWithHeadersAsync(HttpMethod.Post,
            $"api/main/products/{Uri.EscapeDataString(productId.Trim())}/convert-to-packages/", body, headers, ct).ConfigureAwait(false);
        return data;
    }

    /// <summary>Число из поля PATCH (число или строка «12.5»); нет поля или не число — null.</summary>
    private static double? FieldNumber(IReadOnlyDictionary<string, object?> fields, string key)
    {
        if (!fields.TryGetValue(key, out var value) || value is null)
            return null;
        return value switch
        {
            double d => d,
            decimal m => (double)m,
            int i => i,
            long l => l,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) => p,
            _ => null,
        };
    }

    public Task<JsonElement> ListSuppliersAsync(CancellationToken ct = default) =>
        _client.RequestAsync(
            HttpMethod.Get,
            "api/main/clients/",
            null,
            new Dictionary<string, string> { ["type"] = "suppliers", ["page_size"] = "500" },
            ct);

    // 2026-10-20: тело — как у «+ Создать поставщика» в форме товара сайта (full_name, phone, type=suppliers).
    // 2026-10-20, этап П1 (раздел «Поставщики»): + реквизиты (email, llc, inn, okpo, score, bik, address) — как «Новый поставщик» сайта,
    // только заполненные; без них тело прежнее.
    public Task<JsonElement> CreateSupplierAsync(string fullName, string phone, CancellationToken ct = default,
        IReadOnlyDictionary<string, string>? requisites = null)
    {
        var body = new Dictionary<string, string>
        {
            ["full_name"] = fullName.Trim(),
            ["phone"] = phone.Trim(),
            ["type"] = "suppliers",
        };
        foreach (var (key, value) in requisites ?? new Dictionary<string, string>())
            if (!body.ContainsKey(key) && !string.IsNullOrWhiteSpace(value))
                body[key] = value.Trim();
        return _client.RequestAsync(HttpMethod.Post, "api/main/clients/", body, null, ct);
    }

    public async Task<JsonElement> CreateSupplierReceiptAsync(string supplierId, object body, CancellationToken ct = default)
    {
        var path = $"api/main/suppliers/{Uri.EscapeDataString(supplierId.Trim())}/receipt/";
        // 2026-11-01 (аудит 10 из 10, С-07): ключ повтора прихода уходит и в заголовке Idempotency-Key (как у возврата поставщику) —
        // сервер c8958b4 смотрит заголовок и на повтор отвечает replayed: true. Тело прежнее (idempotency_key остаётся); сервер заголовок
        // игнорирует — вред нулевой. Ключа в теле нет — запрос как раньше.
        if (body is IDictionary<string, object?> dict && dict.TryGetValue("idempotency_key", out var keyObj)
            && keyObj is string key && !string.IsNullOrWhiteSpace(key))
        {
            var headers = new Dictionary<string, string> { ["Idempotency-Key"] = key.Trim() };
            var (data, _) = await _client.RequestWithHeadersAsync(HttpMethod.Post, path, body, headers, ct).ConfigureAwait(false);
            return data;
        }
        return await _client.RequestAsync(HttpMethod.Post, path, body, null, ct).ConfigureAwait(false);
    }

    public Task<JsonElement> ListSupplierReceiptsAsync(int page, int limit, CancellationToken ct = default) =>
        _client.RequestAsync(
            HttpMethod.Get,
            "api/main/suppliers/receipts/",
            null,
            new Dictionary<string, string>
            {
                ["page"] = page.ToString(CultureInfo.InvariantCulture),
                ["limit"] = limit.ToString(CultureInfo.InvariantCulture),
            },
            ct);

    /// <summary>Доп. штрихкоды — сервер теперь (2026-09-21, подтверждено живым запросом к API)
    /// ожидает массив объектов {"barcode","name","quantity"}, а не голые строки, как раньше:
    /// голая строка в этом поле, скорее всего, отклоняется DRF ("Expected a dictionary, but got
    /// str") или как минимум лишает штрихкод названия/количества, заданных на сайте. Для строк,
    /// которые кассир не трогал в многострочном поле, подставляем уже известные название/
    /// количество (KnownAlternateBarcodeVariants, пришли при загрузке карточки) — иначе Save из
    /// кассы молча стирал бы «Название»/«Кол-во в упаковке» варианта, заданные на сайте, даже
    /// если сам штрихкод не менялся. Для новых, вручную вписанных в кассе штрихкодов название
    /// пустое — эта форма пока не умеет его задавать.</summary>
    private static object[] BuildAlternateBarcodes(ProductEditRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.AlternateBarcodes))
            return Array.Empty<object>();

        var known = r.KnownAlternateBarcodeVariants;
        var codes = r.AlternateBarcodes.Split(
            ['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var result = new List<object>(codes.Length);
        foreach (var code in codes)
        {
            var match = known?.FirstOrDefault(v => string.Equals(v.Barcode?.Trim(), code, StringComparison.OrdinalIgnoreCase));
            // 2026-11-21 (ответ Умара): quantity — целое > 0 или null (раньше уходил 0 — сервер отклоняет); name до 255, barcode до 64.
            result.Add(InvoiceBarcodeRules.ToServerItem(code, match?.Name, match?.Quantity ?? 0));
        }
        return result.ToArray();
    }

    /// <summary>2026-11-10: поле packages_input «поштучная продажа из упаковки» — одна упаковка (касса читает и пишет одну: PieceOption), как шлёт окно товара.
    /// Общий для окна товара и приёмки (упаковка у товара склада, PurchaseReceivingService.ConvertExistingToPackSaleAsync). Название пустое — «упаковка», как раньше.</summary>
    public static object[] PackagesInput(string? name, double quantityInPackage, string unit, double piecePrice) => new object[]
    {
        new Dictionary<string, object?>
        {
            ["name"] = string.IsNullOrWhiteSpace(name) ? "упаковка" : name.Trim(),
            ["quantity_in_package"] = quantityInPackage,
            ["unit"] = unit,
            ["piece_unit_price"] = piecePrice.ToString("0.##", CultureInfo.InvariantCulture),
        },
    };

    internal static Dictionary<string, object?> BuildProductBody(ProductEditRequest r)
    {
        // 2026-11-11 (ответ Умара): предел цен сервера — продажа/опт 9 999 999,999, закупка 9 999 999 999,9999. Здесь общий путь окна товара, массового импорта, Нур Советника
        // и приёмки: цену выше предела не отправляем (сервер ответил бы ошибкой) — понятный отказ. Поля, которые не отправляются, не проверяются.
        if (ServerPriceLimits.ProductPriceProblem(
                r.SendPrice ? r.Price : null, r.SendWholesalePrice ? r.WholesalePrice : null, r.SendPurchasePrice ? r.PurchasePrice : null) is { } priceProblem)
            throw new ApiException(priceProblem, 400);
        var body = new Dictionary<string, object?>
        {
            ["name"] = r.Name.Trim(),
            ["unit"] = r.Unit,
            ["is_weight"] = r.IsWeight,
            ["quantity"] = r.Quantity,
            ["kind"] = string.IsNullOrWhiteSpace(r.Kind) ? "product" : r.Kind,
            ["article"] = r.Article?.Trim() ?? "",
            ["barcode"] = string.IsNullOrWhiteSpace(r.Barcode) ? null : r.Barcode.Trim(),
            ["alternate_barcodes"] = BuildAlternateBarcodes(r),
            ["category_name"] = r.CategoryName?.Trim() ?? "",
            ["brand_name"] = r.BrandName?.Trim() ?? "",
            ["description"] = r.Description?.Trim() ?? "",
            ["purchase_price"] = (r.PurchasePrice ?? 0).ToString("0.####", CultureInfo.InvariantCulture), // 2026-11-01: сервер хранит закупку с 4 знаками
            ["markup_percent"] = (r.MarkupPercent ?? 0).ToString("0.##", CultureInfo.InvariantCulture),
            ["price"] = (r.Price ?? 0).ToString("0.###", CultureInfo.InvariantCulture), // 2026-11-11: сервер хранит цену продажи и опт с 3 знаками (было 0.## — молча резало 3-й знак)
            ["wholesale_price"] = (r.WholesalePrice ?? 0).ToString("0.###", CultureInfo.InvariantCulture),
            ["discount_percent"] = (r.DiscountPercent ?? 0).ToString("0.##", CultureInfo.InvariantCulture),
            ["country"] = r.Country?.Trim() ?? "",
            // Заглавными или null — так шлёт веб-форма (см. buildProductPayload в исходниках сайта).
            ["hotkey_group"] = string.IsNullOrWhiteSpace(r.HotkeyGroup) ? null : r.HotkeyGroup.Trim().ToUpperInvariant(),
            // plu — только число или null (не строка), см. buildProductPayload в исходниках сайта.
            ["plu"] = r.IsWeight ? (object?)r.Plu : null,
        };

        var characteristics = BuildCharacteristics(r);
        if (characteristics != null)
            body["characteristics"] = characteristics;
        // 2026-10-11: минимальный остаток — только если окно товара его прочитало или вписали (null — не трогаем на сервере).
        if (r.MinimumQuantity is { } minimum)
            body["minimum_quantity"] = minimum.ToString("0.###", CultureInfo.InvariantCulture);
        // 2026-11-13 (сервер sn1311, «Электроника»): серийные номера и гарантия товара — только то, что владелец менял в карточке (null / не отмечено — поля не шлём).
        if (r.TrackSerials is { } trackSerials)
            body["track_serials"] = trackSerials;
        if (r.SendWarrantyMonths)
            body["warranty_months"] = r.WarrantyMonths is > 0 ? r.WarrantyMonths : null;
        // 2026-11-20 (ТЗ «Автозапчасти», АЗ4): attributes / storage_location / related_input — только если окно товара «Автозапчасть» их заполнило; иначе тело запроса прежнее.
        PartMetaBody.Apply(body, r);
        // 2026-11-14 (П0-1): ставка НДС товара — только если владелец её менял (null = «ставка компании»), строкой «12.00», как остальные десятичные поля.
        if (r.SendVatRate)
            body["vat_rate"] = r.VatRate is { } vatRate ? Fiscal.FiscalFormRules.ToApi(vatRate) : null;
        // 2026-10-20: поставщик товара — «client» (id поставщика или null), как в buildProductPayload сайта; только если выбран в окне.
        if (r.SupplierId is { } supplierId)
            body["client"] = supplierId.Trim().Length == 0 ? null : supplierId.Trim();

        if (r.IsNew)
        {
            // Новый товар: веб-форма всегда шлёт эти поля (пустыми, если акции не заданы) —
            // предположительно сериализатор их ждёт при создании.
            body["stock"] = false;
            body["promotion_rules_input"] = Array.Empty<object>();
        }

        if (r.EnablePieceSale && r.PackageQuantity is > 0)
        {
            // Только когда кассир сам включил галочку в этой сессии — есть что отправлять.
            body["packages_input"] = PackagesInput(r.PackageName, r.PackageQuantity!.Value, r.Unit, r.PackagePiecePrice ?? 0);
        }
        else if (r.IsNew)
        {
            // Новый товар без поштучной продажи — пустой массив, как шлёт веб-форма.
            body["packages_input"] = Array.Empty<object>();
        }
        else if (r.DisablePieceSale && !string.Equals(r.Kind, "bundle", StringComparison.OrdinalIgnoreCase))
        {
            body["packages_input"] = Array.Empty<object>(); // 2026-11-01 (С2-33): кассир выключил существующую поштучную продажу
        }
        // При редактировании без включённой галочки packages_input не шлём вовсе — чтобы не
        // затереть уже настроенную на сайте поштучную продажу, для которой в этой форме нет
        // поля предзаполнения (сам чекбокс всегда стартует выключенным).

        // 2026-09-12: НЕ ПРОВЕРЕНО на реальном сервере (нет подтверждённого примера запроса от
        // веб-формы для создания "Комплекта", в отличие от остальных полей этого метода — те все
        // сверены с buildProductPayload сайта). Единственная имеющаяся зацепка — ProductCatalogMapper
        // при ЧТЕНИИ уже существующего комплекта находит его состав в том же поле "packages", что и
        // поштучную продажу обычного товара (см. её комментарий), только с другой формой записи —
        // поэтому здесь по аналогии используется то же "packages_input", с товар+количество вместо
        // фасовки. Если сервер ждёт другое имя поля/форму — этот блок нужно поправить по реальному
        // запросу с сайта (DevTools → Network → создание комплекта).
        if (string.Equals(r.Kind, "bundle", StringComparison.OrdinalIgnoreCase) && r.BundleItems is { Count: > 0 })
        {
            body["packages_input"] = r.BundleItems
                .Select(item => new Dictionary<string, object?>
                {
                    ["product"] = item.ProductId,
                    ["quantity"] = item.Quantity,
                })
                .ToArray();
        }

        // 2026-12-05 (строгий режим сервера): флаги — только после подтверждения пользователя.
        ProductRefusals.Apply(body, r.AllowInvalidBarcode, r.AllowZeroPrice, r.AllowBelowCost);

        // Убираем поля, которых не было в источнике данных (см. ProductEditRequest.SendQuantity
        // и соседние). Сервер трактует тело как «стало столько», поэтому отправить сюда ноль
        // вместо «не трогать» — значит обнулить остаток или цену живого товара. Для обычной
        // формы редактирования все признаки true, и тело остаётся прежним.
        if (!r.SendQuantity) body.Remove("quantity");
        if (!r.SendAlternateBarcodes) body.Remove("alternate_barcodes"); // 2026-11-01 (С-01, приёмка)
        if (!r.SendDiscountPercent) body.Remove("discount_percent"); // 2026-11-01 (С2-03)
        if (!r.SendWholesalePrice) body.Remove("wholesale_price");
        if (!r.SendDescription) body.Remove("description");
        if (!r.SendCountry) body.Remove("country");
        if (!r.SendCharacteristics) body.Remove("characteristics");
        if (!r.SendPrice) body.Remove("price");
        if (!r.SendPurchasePrice) body.Remove("purchase_price");
        if (!r.SendMarkupPercent) body.Remove("markup_percent");
        if (r.RemoveCategory)
            body.Remove("category_name"); // 2026-12-04: пустое название категорию не снимает — снимает bulk-update после PATCH
        // 2026-11-06 (класс Б, Б-3): поля, которые кассир не менял, PATCH не шлёт (см. ProductEditRequest.UnchangedKeys).
        if (r.UnchangedKeys is { Count: > 0 } unchanged)
            foreach (var key in unchanged)
                body.Remove(key);

        return body;
    }

    private static Dictionary<string, object?>? BuildCharacteristics(ProductEditRequest r)
    {
        if (!r.HeightCm.HasValue && !r.WidthCm.HasValue && !r.DepthCm.HasValue && !r.WeightKg.HasValue)
            return null;

        return new Dictionary<string, object?>
        {
            ["height_cm"] = r.HeightCm?.ToString("0.##", CultureInfo.InvariantCulture),
            ["width_cm"] = r.WidthCm?.ToString("0.##", CultureInfo.InvariantCulture),
            ["depth_cm"] = r.DepthCm?.ToString("0.##", CultureInfo.InvariantCulture),
            ["factual_weight_kg"] = r.WeightKg?.ToString("0.##", CultureInfo.InvariantCulture),
            ["description"] = "",
        };
    }

    private static bool HasNextPage(JsonElement data, int batchCount, int pageSize)
    {
        if (data.ValueKind == JsonValueKind.Object)
        {
            if (data.TryGetProperty("next", out var next) && next.ValueKind == JsonValueKind.String)
            {
                var url = next.GetString();
                return !string.IsNullOrWhiteSpace(url);
            }

            // 2026-11-06 (Б-9): "next": null — сервер прямо говорит «страниц больше нет». Раньше полная последняя страница (каталог кратен размеру страницы)
            // вела к лишнему запросу следующей, а DRF на страницу за концом отвечает 404.
            if (next.ValueKind == JsonValueKind.Null)
                return false;
        }

        return batchCount >= pageSize;
    }

    private static string? TryProductIdString(JsonElement p)
    {
        if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("id", out var id))
            return null;
        return id.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(id.GetString()) ? null : id.GetString(),
            JsonValueKind.Number => id.GetRawText(),
            _ => null,
        };
    }
}
