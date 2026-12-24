using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using NurMarketKassa.Configuration;

namespace NurMarketKassa.Services.Api;

/// <summary>Должник из сводки сервера (GET /api/main/clients/debtors/).</summary>
public sealed record DebtorInfo(
    string ClientId,
    string Name,
    string? Phone,
    string? TelegramChatId,
    double DebtTotal,
    int SalesCount,
    string? OldestDebtAt);

/// <summary>Итог погашения долга одной суммой (POST /api/main/clients/{id}/pay-debt/).
/// 2026-10-21 (ревью денег, мелочь): Left &lt; 0 — сервер не прислал «left», остаток неизвестен (не «погашен полностью»).
/// 2026-10-30: Requests — сколько HTTP-запросов ушло на эту оплату (1; 2 — если сервер просил подождать, 429) — для журнала.
/// 2026-12-24 (просьба исполнителя владельца): деньги — decimal (было double); формат тела для сервера прежний — строка с 2 знаками.</summary>
public sealed record PayDebtResult(decimal Paid, decimal Left, int AppliedCount, bool Replayed, int Requests = 1);

/// <summary>
/// 2026-09-28: новые адреса NurCRM по ТЗ для бэкенда (docs/BACKEND_API.md) — клиенты, долги,
/// остатки и вид магазина. Отдельный файл, а не правка NurMarketApiClient/SalesApiService: те
/// файлы одновременно дорабатывают другие задачи, а здесь всё новое и ничего старого не меняется.
///
/// • BE-03 должники одним запросом — раньше касса складывала их сама из pos/sales/?status=debt;
/// • BE-12 погашение долга одной суммой — раньше по запросу на каждый взнос (~15 с на старых
///   долгах из 30 взносов по 1,30 сом);
/// • BE-04 telegram_chat_id у клиента — связка «чат ↔ клиент» жила только в одной кассе;
/// • BE-05 товары с малым остатком фильтром сервера;
/// • BE-18 вид магазина компании (market_sphere).
///
/// Все методы при отказе сервера бросают <see cref="ApiException"/> с кодом ответа — вызывающий
/// код сам решает, уходить ли на старый путь (<see cref="IsEndpointMissing"/>).
/// </summary>
public sealed class ClientDebtsApiService : IDisposable
{
    private readonly NurMarketApiClient _api;
    private readonly AppSettings _settings;

    public ClientDebtsApiService(NurMarketApiClient api, AppSettings settings)
    {
        _api = api;
        _settings = settings;
    }

    /// <summary>Сервер ещё не знает этот адрес (старая версия NurCRM) — тогда и только тогда
    /// вызывающий уходит на старый путь. На 400/403/500 старый путь НЕ включается: для оплаты это
    /// риск провести деньги дважды, а ошибку проверки сервер и так объяснит текстом.</summary>
    /// <remarks>2026-10-18, десятый круг ревью: 404 — «адреса нет» только БЕЗ JSON-тела (HTML/пусто, как у неизвестного
    /// маршрута Django); 404 с JSON (detail «Not found») — сервер адрес знает, но не нашёл чек/клиента.</remarks>
    public static bool IsEndpointMissing(Exception ex) =>
        ex is ApiException { StatusCode: 405 or 501 } || ex is ApiException { StatusCode: 404, Payload: null };

    // ── BE-03: должники ──────────────────────────────────────────────────────────────

    /// <summary>GET /api/main/clients/debtors/?min_amount=…&amp;ordering=-debt_total — сводка по
    /// клиентам с непогашенным долгом, от большего к меньшему. Сервер отдаёт массив целиком;
    /// на случай постраничного ответа ({results, next}) листаем страницы.</summary>
    public async Task<List<DebtorInfo>> GetDebtorsAsync(double minAmount = 0, CancellationToken ct = default)
    {
        var result = new List<DebtorInfo>();
        for (var page = 1; page <= 50; page++)
        {
            var query = new Dictionary<string, string>
            {
                ["min_amount"] = minAmount.ToString("0.##", CultureInfo.InvariantCulture),
                ["ordering"] = "-debt_total",
            };
            if (page > 1)
                query["page"] = page.ToString(CultureInfo.InvariantCulture);

            var data = await _api
                .RequestAsync(HttpMethod.Get, "api/main/clients/debtors/", null, query, ct)
                .ConfigureAwait(false);

            foreach (var row in NurMarketApiClient.UnwrapList(data))
            {
                var clientId = ReadString(row, "client") ?? ReadString(row, "id");
                if (string.IsNullOrWhiteSpace(clientId))
                    continue;
                result.Add(new DebtorInfo(
                    clientId!,
                    ReadString(row, "full_name") ?? ReadString(row, "client_name") ?? "",
                    ReadString(row, "phone"),
                    ReadString(row, "telegram_chat_id"),
                    ReadDouble(row, "debt_total") ?? 0,
                    (int)(ReadDouble(row, "sales_count") ?? 0),
                    ReadString(row, "oldest_debt_at")));
            }

            var hasNext = data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("next", out var next)
                && next.ValueKind == JsonValueKind.String;
            if (!hasNext)
                break;
        }

        // 2026-10-29: полная сводка должников (без порога) — долги клиентов для «в долг» и оплаты долга без связи (OfflineClientCache).
        if (minAmount <= 0)
            OfflineClientCache.RememberDebtors(result.Select(d => (d.ClientId, d.Name, d.Phone, (decimal)d.DebtTotal)));
        return result;
    }

    // ── BE-12: погашение долга одной суммой ──────────────────────────────────────────

    /// <summary>2026-12-23 (ответ бэкенда к выкатке 24.12, п. 6): какую смену слать в оплате долга. Повтор кассы, когда смена записи уже не текущая (закрыта), — null:
    /// shift_id закрытой смены сервер отклоняет (pay-any → 400 shift_closed), а без смены деньги идут в кассу «долги»/филиала и в ожидаемые наличные смены не входят.
    /// Новая оплата и повтор в той же смене — как было.</summary>
    public static string? SendableShift(string? recordShift, bool isRetry, bool isOwner, string? activeShift) =>
        isRetry && !isOwner && !string.IsNullOrWhiteSpace(recordShift) && !string.Equals(recordShift, activeShift, StringComparison.Ordinal) ? null : recordShift;

    /// <summary>2026-12-23 (аудит №7, Д-5/Д-6): по журналу ключей сервера операция с этим ключом завершилась ОТКАЗОМ — оплата под этим ключом точно не проведена.</summary>
    public sealed class KeyRecordFailedException : InvalidOperationException
    {
        public KeyRecordFailedException(string message, Exception? inner = null) : base(message, inner) { }
    }

    /// <summary>Ответ сервера «смена закрыта» (pay-any / pay-debt → 400 shift_closed).</summary>
    public static bool IsShiftClosed(Exception? ex) =>
        ex is ApiException { StatusCode: >= 400 and < 500 } api
        && (ServerErrorCodes.Is(api, "shift_closed") || (api.Payload?.GetRawText() ?? "").Contains("shift_closed", StringComparison.OrdinalIgnoreCase));

    /// <summary>2026-12-23 (аудит №7, Д-5): ПОВТОР неизвестной оплаты долга тем же Idempotency-Key.
    /// (1) Сервер ответил shift_closed на сохранённую смену (например, у владельца: его программа не знает, открыта ли смена кассира) — тот же ключ без поля shift
    ///     (ответ бэкенда к выкатке 24.12, п. 6: без смены деньги идут в кассу «долги»/филиала).
    /// (2) Тело повтора изменилось (shift убран), а сервер сравнивает тело — 409 idempotency_conflict. Это НЕ «не прошло»: исход выясняется по журналу ключей
    ///     (GET idempotency/{key}/): успех — оплата уже проведена (возвращается как повтор, второй раз не шлётся); отказ — <see cref="KeyRecordFailedException"/>
    ///     (оплата под этим ключом точно не проведена); не узнали — исходная ошибка (исход неизвестен, замок остаётся).
    /// Новая оплата (не повтор) идёт как раньше, без этих шагов.</summary>
    public static async Task<PayDebtResult> PayRetryAwareAsync(
        Func<string?, Task<PayDebtResult>> pay,
        Func<Task<IdempotencyRecord?>> lookup,
        string? sendShift,
        bool isRetry,
        decimal amount,
        Action<string>? log = null)
    {
        if (!isRetry)
            return await pay(sendShift).ConfigureAwait(true);
        try
        {
            try
            {
                return await pay(sendShift).ConfigureAwait(true);
            }
            catch (ApiException ex) when (!string.IsNullOrWhiteSpace(sendShift) && IsShiftClosed(ex))
            {
                log?.Invoke($"смена {sendShift} закрыта (shift_closed) — повтор тем же ключом без поля shift");
                return await pay(null).ConfigureAwait(true);
            }
        }
        catch (ApiException ex) when (CheckoutIdempotency.IsConflict(ex))
        {
            IdempotencyRecord? record = null;
            try
            {
                record = await lookup().ConfigureAwait(true);
            }
            catch (Exception lookupEx) when (lookupEx is not OutOfMemoryException)
            {
                log?.Invoke($"журнал ключей не прочитан после idempotency_conflict: {lookupEx.GetType().Name}");
            }
            if (record is { IsSuccess: true })
            {
                log?.Invoke("idempotency_conflict, по журналу ключей оплата уже проведена — второй раз не шлём");
                return new PayDebtResult(amount, -1, 0, Replayed: true, Requests: 2);
            }
            if (record is { IsFailure: true })
            {
                log?.Invoke($"idempotency_conflict, по журналу ключей операция завершилась отказом ({record.StatusCode} {record.Code ?? "—"}) — оплата не проведена");
                throw new KeyRecordFailedException(Tr.T(
                    "По журналу сервера эта оплата не проведена. Примите оплату заново.",
                    "Сервердин журналы боюнча бул төлөм өткөн жок. Төлөмдү кайра кабыл алыңыз.",
                    "According to the server log this payment was not made. Accept the payment again.",
                    "Sunucu kaydına göre bu ödeme yapılmadı. Ödemeyi yeniden alın.",
                    "Server jurnaliga ko'ra bu to'lov o'tmadi. To'lovni qaytadan qabul qiling."), ex);
            }
            log?.Invoke("idempotency_conflict, исход по журналу ключей не узнан — исход неизвестен");
            throw;
        }
    }

    /// <summary>2026-12-23 (аудит №7, Д-5): запись журнала ключей сервера (GET api/main/idempotency/{key}/), как у продажи. null — не узнали.</summary>
    public async Task<IdempotencyRecord?> IdempotencyRecordAsync(string idempotencyKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            return null;
        try
        {
            var response = await _api.RequestAsync(HttpMethod.Get, "api/main/idempotency/" + Uri.EscapeDataString(idempotencyKey.Trim()) + "/",
                null, null, ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            return SalesApiService.ReadIdempotencyRecord(response);
        }
        catch (ApiException ex) when (ex.StatusCode == 404 && ex.Payload is { ValueKind: JsonValueKind.Object } payload
                                      && payload.TryGetProperty("found", out var f) && f.ValueKind == JsonValueKind.False)
        {
            return new IdempotencyRecord(false, null, null, "idempotency_key_not_found", null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>POST /api/main/clients/{id}/pay-debt/ с заголовком Idempotency-Key. Сервер гасит от
    /// старых долгов к новым (по сроку взноса). Повтор с тем же ключом возвращает прежний итог
    /// ("replayed": true) и второй раз деньги не проводит — поэтому при обрыве связи кассе можно
    /// смело повторить запрос с ТЕМ ЖЕ ключом (проверено вживую 28.09 на тестовом долге).</summary>
    /// <param name="method">Способ оплаты: "cash" (наличные в ящик) — как у старого пути.</param>
    /// <param name="shiftId">Открытая смена кассы: погашение попадает в её итоги на сервере.</param>
    public async Task<PayDebtResult> PayDebtAsync(
        string clientId,
        decimal amount,
        string method,
        string? shiftId,
        string idempotencyKey,
        CancellationToken ct = default)
    {
        var body = new Dictionary<string, string>
        {
            ["amount"] = amount.ToString("0.00", CultureInfo.InvariantCulture),
            ["method"] = string.IsNullOrWhiteSpace(method) ? "cash" : method.Trim(),
        };
        if (!string.IsNullOrWhiteSpace(shiftId)
            && !shiftId.StartsWith("offline-", StringComparison.OrdinalIgnoreCase))
            body["shift"] = shiftId.Trim();

        var id = Uri.EscapeDataString(clientId.Trim());
        var requests = new System.Runtime.CompilerServices.StrongBox<int>(); // 2026-10-30: число HTTP-запросов оплаты — в журнал
        var data = await SendWithIdempotencyKeyAsync(
                HttpMethod.Post, $"api/main/clients/{id}/pay-debt/", body, idempotencyKey, ct, requests: requests)
            .ConfigureAwait(false);

        var applied = data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("applied", out var appliedEl)
            && appliedEl.ValueKind == JsonValueKind.Array
                ? appliedEl.GetArrayLength()
                : 0;
        var replayed = data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("replayed", out var replayedEl)
            && replayedEl.ValueKind == JsonValueKind.True;

        return new PayDebtResult(
            ReadDecimal(data, "paid") ?? amount,
            // 2026-10-21 (ревью денег, мелочь): нет поля «left» — остаток неизвестен (−1), а не 0 «погашен полностью».
            ReadDecimal(data, "left") ?? -1,
            applied,
            replayed,
            Math.Max(1, requests.Value));
    }

    /// <summary>2026-10-05, ТЗ ч.12, п. 2.3 (сервер починил и выложил 05.10): долг ОДНОЙ продажи — POST
    /// api/main/pos/sales/{id}/pay-debt/ с Idempotency-Key, тело {amount, payment_method, shift}, ответ {paid, left}
    /// (+ replayed, sale, cashflows). Можно частями, наличные попадают в смену ровно один раз, повтор с тем же ключом
    /// ничего не создаёт, оплаченная продажа → 400 no_debt. Раньше этот адрес всегда отвечал 500 и касса гасила взносы
    /// сделки по одному (до 30 запросов).</summary>
    public async Task<PayDebtResult> PaySaleDebtAsync(
        string saleId,
        decimal amount,
        string method,
        string? shiftId,
        string idempotencyKey,
        CancellationToken ct = default)
    {
        var body = new Dictionary<string, string>
        {
            ["amount"] = amount.ToString("0.00", CultureInfo.InvariantCulture),
            ["payment_method"] = string.IsNullOrWhiteSpace(method) ? "cash" : method.Trim(),
        };
        if (!string.IsNullOrWhiteSpace(shiftId)
            && !shiftId.StartsWith("offline-", StringComparison.OrdinalIgnoreCase))
            body["shift"] = shiftId.Trim();

        // 2026-11-11 (сводка Умара): id виртуальной строки сделок «sale:<uuid>» — это чек <uuid>; в адрес чека — без префикса
        var trimmed = saleId.Trim();
        if (ClientCheckDebtDeals.IsVirtualId(trimmed))
            trimmed = trimmed[ClientCheckDebtDeals.IdPrefix.Length..].Trim();
        var id = Uri.EscapeDataString(trimmed);
        var data = await SendWithIdempotencyKeyAsync(
                HttpMethod.Post, $"api/main/pos/sales/{id}/pay-debt/", body, idempotencyKey, ct)
            .ConfigureAwait(false);
        var replayed = data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("replayed", out var replayedEl)
            && replayedEl.ValueKind == JsonValueKind.True;
        return new PayDebtResult(ReadDecimal(data, "paid") ?? amount, ReadDecimal(data, "left") ?? -1, 1, replayed); // 2026-10-21: без «left» — неизвестен
    }

    // ── BE-04: telegram_chat_id у клиента ────────────────────────────────────────────

    /// <summary>PATCH /api/main/clients/{id}/ {"telegram_chat_id": …}; null — отвязать.</summary>
    public Task<JsonElement> SetClientTelegramChatIdAsync(string clientId, string? chatId, CancellationToken ct = default)
    {
        var id = Uri.EscapeDataString(clientId.Trim());
        var body = new Dictionary<string, string?>
        {
            ["telegram_chat_id"] = string.IsNullOrWhiteSpace(chatId) ? null : chatId.Trim(),
        };
        return _api.RequestAsync(HttpMethod.Patch, $"api/main/clients/{id}/", body, null, ct);
    }

    /// <summary>telegram_chat_id из карточки клиента (GET /api/main/clients/{id}/), null — не привязан.</summary>
    public async Task<string?> GetClientTelegramChatIdAsync(string clientId, CancellationToken ct = default)
    {
        var id = Uri.EscapeDataString(clientId.Trim());
        var data = await _api.RequestAsync(HttpMethod.Get, $"api/main/clients/{id}/", null, null, ct).ConfigureAwait(false);
        return ReadString(data, "telegram_chat_id");
    }

    // ── BE-05: малый остаток ─────────────────────────────────────────────────────────

    /// <summary>GET /api/main/products/list/?preset=stock_below_min&amp;is_service=false — товары (без услуг)
    /// ниже минимального остатка (2026-12-05: правило сервера; было quantity_lte=10). Возвращает строки как есть и общее число из "count" (если сервер его
    /// прислал). Сортировку по остатку сервер не делает (ordering=quantity проверен 28.09 — без
    /// эффекта), поэтому её делает вызывающий.</summary>
    public async Task<(List<JsonElement> Items, int? Count)> GetLowStockProductsAsync(
        int maxPages = 10,
        CancellationToken ct = default)
    {
        var result = new List<JsonElement>();
        int? count = null;
        for (var page = 1; page <= maxPages; page++)
        {
            var query = new Dictionary<string, string>
            {
                ["preset"] = "stock_below_min",
                ["is_service"] = "false",
                ["page"] = page.ToString(CultureInfo.InvariantCulture),
            };
            var data = await _api
                .RequestAsync(HttpMethod.Get, "api/main/products/list/", null, query, ct)
                .ConfigureAwait(false);

            if (count is null && ReadDouble(data, "count") is { } total)
                count = (int)total;

            var items = NurMarketApiClient.UnwrapList(data);
            if (items.Count == 0)
                break;
            result.AddRange(items);

            var hasNext = data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("next", out var next)
                && next.ValueKind == JsonValueKind.String;
            if (!hasNext)
                break;
        }

        return (result, count);
    }

    // ── BE-18: вид магазина ──────────────────────────────────────────────────────────

    /// <summary>PATCH /api/users/company/ {"market_sphere": …} — только владелец компании; у
    /// остальных сервер отвечает 403 (ApiException со StatusCode 403).</summary>
    public Task<JsonElement> SetCompanyMarketSphereAsync(string sphere, CancellationToken ct = default)
    {
        var body = new Dictionary<string, string> { ["market_sphere"] = MarketSpheres.Normalize(sphere) };
        return _api.RequestAsync(HttpMethod.Patch, "api/users/company/", body, null, ct);
    }

    // ── Транспорт с заголовком Idempotency-Key ───────────────────────────────────────

    // 2026-11-06 (В11, 25.1): запросы с Idempotency-Key идут общей цепочкой обработчиков NurMarketApiClient (NurMarketApiClient.SendRawAsync): общий пул соединений
    // (HTTP/2, срок жизни соединения), щит 429, срок ожидания 55 с, поправка часов, «Сервер медлит». Раньше здесь был СВОЙ HttpClient с обычным HttpClientHandler:
    // отдельный пул соединений (лишние TLS-рукопожатия, +дескрипторы), без щита 429 и без учёта нагрузки. Заголовок Idempotency-Key по-прежнему ставит этот класс.

    private async Task<JsonElement> SendWithIdempotencyKeyAsync(
        HttpMethod method,
        string relativePath,
        object? jsonBody,
        string idempotencyKey,
        CancellationToken ct,
        bool retryThrottle = true,
        System.Runtime.CompilerServices.StrongBox<int>? requests = null)
    {
        if (string.IsNullOrEmpty(_api.AccessToken))
            throw new ApiException(NurMarketApiClient.AuthInvalidHintRu, 401);

        relativePath = ApiPathNormalizer.EnsureTrailingSlash(relativePath, method);
        using var req = new HttpRequestMessage(method, BuildUri(relativePath));
        req.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        if (jsonBody is not null)
            req.Content = new StringContent(JsonSerializer.Serialize(jsonBody), Encoding.UTF8, "application/json");

        if (requests is not null)
            requests.Value++;
        // 2026-11-03 (С-02, Сис-5): + отмена при объявлении аварии, как у RequestAsync — раньше запись долга висела до 55 с при уже объявленной аварии.
        using var outageLinked = CancellationTokenSource.CreateLinkedTokenSource(ct, _api.OutageCancelToken);
        ct = outageLinked.Token;
        using var resp = await _api.SendRawAsync(req, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if ((int)resp.StatusCode == 429)
        {
            // Отказ по частоте — сервер запрос не обрабатывал; повтор с тем же ключом безопасен.
            var wait = ApiThrottle.ReportThrottled(resp, text);
            if (retryThrottle && wait <= TimeSpan.FromSeconds(15))
            {
                await Task.Delay(wait, ct).ConfigureAwait(false);
                return await SendWithIdempotencyKeyAsync(method, relativePath, jsonBody, idempotencyKey, ct, retryThrottle: false, requests: requests)
                    .ConfigureAwait(false);
            }
        }

        if (!resp.IsSuccessStatusCode)
        {
            var msg = resp.StatusCode == System.Net.HttpStatusCode.Unauthorized
                ? NurMarketApiClient.AuthInvalidHintRu
                : ApiErrorParser.Parse(resp, text);
            throw new ApiException(msg, (int)resp.StatusCode, TryParse(text));
        }

        if (string.IsNullOrWhiteSpace(text))
            return default;
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private Uri BuildUri(string relativePath)
    {
        var path = relativePath.TrimStart('/');
        var branch = _api.ActiveBranchId;
        var rel = string.IsNullOrEmpty(branch) ? path : path + "?branch=" + Uri.EscapeDataString(branch);
        return new Uri(_api.BaseAddress, rel);
    }

    private static JsonElement? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static string? ReadString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
            return null;
        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>2026-12-24: деньги ответа оплаты долга (paid/left) — decimal, разбор как у <see cref="ReadDouble"/> (без разделителя тысяч).</summary>
    internal static decimal? ReadDecimal(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDecimal(out var number) => number,
            JsonValueKind.String when decimal.TryParse(
                value.GetString(), OwnerJsonMoney.MoneyStyle, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    internal static double? ReadDouble(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out var number) => number,
            // 2026-12-24 (аудит владельца №9, п. 1): как OwnerJsonMoney — без разделителя тысяч (Any превращал «450,5» в 4505)
            JsonValueKind.String when double.TryParse(
                value.GetString(), OwnerJsonMoney.MoneyStyle, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    /// <summary>2026-11-06 (В11, 25.1): своего HttpClient больше нет — освобождать нечего (общий клиент живёт в NurMarketApiClient). Интерфейс IDisposable оставлен для совместимости.</summary>
    public void Dispose()
    {
    }
}
