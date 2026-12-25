using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-11-19 (склад «10 из 10», К-4/К-5/К-8): запросы к серверу — партии, резервы, срок годности, настройки склада. Клиент — тот же, что у бонусов (ServerLoyalty.ApiProvider);
/// в проверках можно передать свой. Запись настроек (PUT settings/stock/) здесь НЕТ намеренно: включает склад владелец на сервере.
/// 2026-12-25 (аудит владельца №16, п. 3): исключение — PATCH одного поля negative_sale_pin из «Настроек» владельца (SetNegativeSalePinAsync).
/// </summary>
public static class StockServerApi
{
    private static NurMarketApiClient Client(NurMarketApiClient? api) =>
        api ?? (ServerLoyalty.ApiProvider?.Invoke() is { } a && !string.IsNullOrEmpty(a.AccessToken) ? a : throw new ApiException("Нет входа в NurCRM.", 401));

    /// <summary>GET api/main/products/{id}/batches/ (с kind=label — этикеточные партии). 2026-12-21 (ответ Умара): при признаке batch_profit у каждой партии итоги ЗА ВСЁ ВРЕМЯ (sales_qty, revenue, cogs, gross_profit…).</summary>
    public static async Task<List<StockBatch>> BatchesAsync(string productId, bool labels = false, NurMarketApiClient? api = null, CancellationToken ct = default)
    {
        var query = labels ? new Dictionary<string, string> { ["kind"] = "label" } : null;
        var d = await Client(api).RequestAsync(HttpMethod.Get, $"api/main/products/{Uri.EscapeDataString(productId.Trim())}/batches/", null, query, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        return ServerStock.ParseBatches(d);
    }

    /// <summary>Лимит страниц отчёта по партиям (500 строк на страницу): защита от бесконечного цикла.</summary>
    public const int BatchProfitMaxPages = 40;

    /// <summary>Результат отчёта <c>analytics/batches/</c>: все строки (без повторов), итоги сервера по всем строкам и признак «страниц больше лимита».</summary>
    public sealed record BatchProfitFetch(List<BatchProfitServerRow> Rows, BatchProfitServerTotals? Totals, bool Truncated);

    /// <summary>2026-12-21 (ответ Умара): GET api/main/analytics/batches/?date_from&amp;date_to[&amp;product][&amp;category][&amp;supplier] — прибыль по партиям за период, все страницы по 500.
    /// Итоги (totals) считает сервер по всем строкам. 403 приходит исключением ApiException(403) — вызывающий НЕ должен уходить в запасной путь из чеков (право «Аналитика» скрыто).</summary>
    public static Task<BatchProfitFetch> BatchProfitAsync(
        DateTime from, DateTime toInclusive, string? productId = null, string? category = null, string? supplier = null, NurMarketApiClient? api = null, CancellationToken ct = default) =>
        CollectBatchProfitPagesAsync(async page =>
        {
            var query = new Dictionary<string, string>
            {
                ["date_from"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["date_to"] = toInclusive.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["page"] = page.ToString(CultureInfo.InvariantCulture),
                ["page_size"] = "500",
            };
            if (!string.IsNullOrWhiteSpace(productId)) query["product"] = productId.Trim();
            if (!string.IsNullOrWhiteSpace(category)) query["category"] = category.Trim();
            if (!string.IsNullOrWhiteSpace(supplier)) query["supplier"] = supplier.Trim();
            return await Client(api).RequestAsync(HttpMethod.Get, "api/main/analytics/batches/", null, query, ct, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        }, ct);

    /// <summary>Листание страниц (отдельно от сети — для тестов). Пришёл <c>count</c> — листаем до него (короткая страница не всегда конец); повтор той же партии между страницами не складывается — берётся последняя строка.</summary>
    internal static async Task<BatchProfitFetch> CollectBatchProfitPagesAsync(Func<int, Task<JsonElement>> fetchPage, CancellationToken ct = default)
    {
        var byKey = new Dictionary<string, BatchProfitServerRow>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        BatchProfitServerPage? first = null;
        for (var page = 1; page <= BatchProfitMaxPages; page++)
        {
            ct.ThrowIfCancellationRequested();
            var part = ServerStock.ParseBatchProfitPage(await fetchPage(page).ConfigureAwait(false));
            first ??= part;
            foreach (var r in part.Rows)
            {
                var key = r.BatchId is { Length: > 0 } id ? id : "∅:" + r.ProductId;
                if (!byKey.ContainsKey(key))
                    order.Add(key);
                byKey[key] = r;
            }
            var done = part.Rows.Count == 0
                || (first.Count is { } total ? byKey.Count >= total : part.Rows.Count < (part.PageSize > 0 ? part.PageSize : 500));
            if (done)
                return new BatchProfitFetch(order.Select(k => byKey[k]).ToList(), TotalsOf(first), false);
        }
        return new BatchProfitFetch(order.Select(k => byKey[k]).ToList(), TotalsOf(first), true);
    }

    /// <summary>Что делать с ошибкой отчёта сервера: <paramref name="denied"/> — 403 (нет права, показать «Нет права»); true без denied — запасной путь из чеков (сбой связи, 5xx, 404);
    /// false — остальные ошибки (400, 401…) пробрасываются, окно покажет «не загрузилось».</summary>
    public static bool BatchProfitFallbackAllowed(Exception ex, out bool denied)
    {
        denied = false;
        if (ex is ApiException { StatusCode: 403 })
        {
            denied = true;
            return true;
        }
        if (ex is ApiException api)
            return api.StatusCode is null or 404 or >= 500;
        return true; // таймаут, обрыв связи и прочие не-HTTP сбои
    }

    private static BatchProfitServerTotals? TotalsOf(BatchProfitServerPage? p) =>
        p is null || (p.TotalRevenue is null && p.TotalCogs is null && p.TotalProfit is null && p.TotalSalesQty is null)
            ? null
            : new BatchProfitServerTotals(ToDec(p.TotalSalesQty), p.TotalRevenue, p.TotalCogs, p.TotalProfit); // 2026-12-21: деньги итогов уже decimal

    private static decimal? ToDec(double? v) => v is { } d ? (decimal)d : null;

    /// <summary>GET api/main/stock/expiring/ — «Скоро истекает» по партиям. null — форма ответа не распознана.</summary>
    public static async Task<List<StockExpiringRow>?> ExpiringAsync(NurMarketApiClient? api = null, CancellationToken ct = default, int? days = null, string? productId = null) =>
        await ExpiringRowsAsync(api, ct, days, productId).ConfigureAwait(false) is { } rows ? ServerStock.GroupExpiring(rows) : null;

    /// <summary>2026-12-03: те же страницы без склейки по товару — по партиям (колокольчик программы владельца).</summary>
    public static async Task<List<StockExpiringRow>?> ExpiringRowsAsync(NurMarketApiClient? api = null, CancellationToken ct = default, int? days = null, string? productId = null)
    {
        // 2026-11-19 (ответ Умара 19.11, К-4/К-5/К-8 п. 1, 4): настройки «скоро истекает» на сервере нет — days по умолчанию 30 (0–365), касса передаёт своё; ответ постраничный {days, today, count, page, page_size, results[]}.
        var all =new List<StockExpiringRow>();
        for (var page = 1; page <= 20; page++)
        {
            var query = new Dictionary<string, string>
            {
                ["days"] = Math.Clamp(days ?? ServerStock.ExpiringDays, 0, 365).ToString(CultureInfo.InvariantCulture),
                ["page"] = page.ToString(CultureInfo.InvariantCulture),
                ["page_size"] = "200",
            };
            if (!string.IsNullOrWhiteSpace(productId))
                query["product"] = productId.Trim();
            var d = await Client(api).RequestAsync(HttpMethod.Get, "api/main/stock/expiring/", null, query, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            if (ServerStock.ParseExpiringRaw(d, DateTime.Today) is not { } part)
                return page == 1 ? null : all;
            all.AddRange(part);
            var count = ServerStock.Num(d, "count");
            var pageSize = ServerStock.Num(d, "page_size") ?? 200;
            // последняя страница: набралось count или пришло меньше страницы (нет count — обычный массив, одной страницы хватит)
            if (d.ValueKind != JsonValueKind.Object || count is not { } total || all.Count >= total || part.Count == 0 || part.Count < pageSize)
                break;
        }
        return all;
    }

    /// <summary>GET api/main/settings/stock/ — настройки склада (только чтение).</summary>
    public static Task<JsonElement> SettingsAsync(NurMarketApiClient? api = null, CancellationToken ct = default) =>
        Client(api).RequestAsync(HttpMethod.Get, "api/main/settings/stock/", null, null, ct, TimeSpan.FromSeconds(12));

    /// <summary>2026-12-25 (аудит владельца №16, п. 3): тело PATCH settings/stock/ для переключателя «PIN владельца на продажу в минус кассиром» — только это поле,
    /// остальные настройки склада не трогаем.</summary>
    public static Dictionary<string, object?> NegativeSalePinBody(bool on) => new() { ["negative_sale_pin"] = on };

    /// <summary>2026-12-25 (аудит владельца №16, п. 3; ответ бэкенда #0019a): PATCH api/main/settings/stock/ {"negative_sale_pin": bool} — включает/выключает PIN владельца/админа
    /// на продажу кассиром в минус. Включает только владелец по своему решению (по умолчанию выключено). 400 pin_not_set — у владельца/админа PIN не задан (<see cref="IsPinNotSet"/>).
    /// После записи настройки склада перечитываются (GET) и кладутся в память кассы — правило действует без ожидания фонового чтения; ответ PATCH может быть неполным.
    /// Возвращает значение negative_sale_pin, которое сервер сохранил (GET не удался — то, что вернул PATCH, иначе запрошенное).</summary>
    public static async Task<bool> SetNegativeSalePinAsync(bool on, NurMarketApiClient? api = null, CancellationToken ct = default)
    {
        var d = await Client(api).RequestAsync(HttpMethod.Patch, "api/main/settings/stock/", NegativeSalePinBody(on), null, ct, TimeSpan.FromSeconds(12)).ConfigureAwait(false);
        var saved = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("negative_sale_pin", out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.ValueKind == JsonValueKind.True : on;
        try
        {
            if (ServerStock.ParsePolicies(await SettingsAsync(api, ct).ConfigureAwait(false)) is { } p)
            {
                ServerStock.RememberPolicies(p);
                return p.NegativeSalePin;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PosLogger.Log($"Склад: после записи negative_sale_pin настройки не перечитаны ({ex.Message}) — прочитаются в фоне.", "WARNING");
        }
        return saved;
    }

    /// <summary>2026-12-25 (аудит владельца №16, п. 3): отказ включить PIN на продажу в минус — PIN владельца/админа не задан (400 pin_not_set).</summary>
    public static bool IsPinNotSet(Exception? ex) => ex is ApiException { StatusCode: 400 } && (ServerErrorCodes.Is(ex, ServerErrorCodes.PinNotSet)
        || ex is ApiException { Payload: { ValueKind: JsonValueKind.Object or JsonValueKind.Array } p } && p.GetRawText().Contains(ServerErrorCodes.PinNotSet, StringComparison.Ordinal));

    /// <summary>2026-12-25 (аудит владельца №16, п. 3): текст при 400 pin_not_set (5 языков).</summary>
    public static string PinNotSetText() => Tr.T(
        "Сначала задайте PIN владельца или администратора, потом включите эту настройку.",
        "Адегенде ээсинин же администратордун PIN кодун коюңуз, анан бул жөндөөнү күйгүзүңүз.",
        "First set the owner's or administrator's PIN, then turn this setting on.",
        "Önce sahibin veya yöneticinin PIN'ini belirleyin, sonra bu ayarı açın.",
        "Avval egasi yoki administrator PIN kodini o'rnating, keyin bu sozlamani yoqing.");

    /// <summary>GET api/main/reservations/ — список резервов. 2026-11-19 (ответ Умара 19.11, п. 2): выбор резерва для чека — ?product=&amp;source=&amp;source_id=&amp;status=active (по клиенту фильтра нет — по source_id заказа/отложенного чека).</summary>
    public static async Task<List<StockReservation>> ReservationsAsync(NurMarketApiClient? api = null, CancellationToken ct = default, string? product = null, string? source = null, string? sourceId = null, string? status = null)
    {
        var query = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(product)) query["product"] = product.Trim();
        if (!string.IsNullOrWhiteSpace(source)) query["source"] = source.Trim();
        if (!string.IsNullOrWhiteSpace(sourceId)) query["source_id"] = sourceId.Trim();
        if (!string.IsNullOrWhiteSpace(status)) query["status"] = status.Trim();
        var d = await Client(api).RequestAsync(HttpMethod.Get, "api/main/reservations/", null, query.Count > 0 ? query : null, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        return ServerStock.ParseReservations(d);
    }

    /// <summary>POST api/main/reservations/ {product, qty, comment, expires_at?, allow_over?} с Idempotency-Key. Свободного не хватило — ApiException 409
    /// (<see cref="ServerStock.TryParseInsufficient"/>); «Всё равно зарезервировать» — повтор с <paramref name="allowOver"/> и НОВЫМ ключом.</summary>
    public static async Task<JsonElement> ReserveAsync(string productId, double qty, string comment, DateTime? expiresAt, bool allowOver, string idempotencyKey, NurMarketApiClient? api = null, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["product"] = productId.Trim(),
            ["qty"] = Math.Round(qty, 6, MidpointRounding.AwayFromZero),
            ["comment"] = comment ?? "",
        };
        if (expiresAt is { } e)
            body["expires_at"] = e.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (allowOver)
            body["allow_over"] = true;
        var headers = new Dictionary<string, string> { ["Idempotency-Key"] = idempotencyKey.Trim() };
        var (data, _) = await Client(api).RequestWithHeadersAsync(HttpMethod.Post, "api/main/reservations/", body, headers, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        return data;
    }

    /// <summary>DELETE api/main/reservations/{id}/ — снять резерв.</summary>
    public static Task<JsonElement> ReleaseAsync(string reservationId, NurMarketApiClient? api = null, CancellationToken ct = default) =>
        Client(api).RequestAsync(HttpMethod.Delete, $"api/main/reservations/{Uri.EscapeDataString(reservationId.Trim())}/", null, null, ct, TimeSpan.FromSeconds(20));
}
