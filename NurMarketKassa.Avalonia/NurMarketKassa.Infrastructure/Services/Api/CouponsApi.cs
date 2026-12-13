using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace NurMarketKassa.Services.Api;

/// <summary>Ответ сервера на проверку купона до продажи (GET pos/coupons/&lt;код&gt;/?client=).</summary>
public sealed record ServerCouponCheck(
    bool Ok, string? Reason, string? Detail, string? Kind, decimal? Value, int? UsesLeft, int? UsesTotal, DateTimeOffset? EndsAt,
    decimal? MinReceipt, string? ClientId, string? ClientName);

/// <summary>Выданный сервером купон (список promo-codes/ и ответ issue-coupons/). <see cref="Code"/> — полный код — только в ответе выпуска, в списке его нет.</summary>
public sealed record ServerCoupon(
    string Id, string? Code, string Mask, string Kind, decimal Value, int MaxUses, int Used, DateTimeOffset? EndsAt, decimal? MinReceipt,
    string? Status, string? ClientId, string? ClientName, string? ClientPhone, string? VisitStatus);

/// <summary>2026-12-10 (ответ Умара 10.12, скидочные купоны на сервере в бою; признак capabilities.features «coupons»): API купонов. Проверка при скане (pos/coupons/&lt;код&gt;/),
/// выпуск (promo-codes/issue-coupons/ — полный код приходит ТОЛЬКО здесь), список, блокировка, статус клиента (clients/&lt;id&gt;/stats/). Скидку при продаже считает сервер:
/// касса шлёт <c>promo_code</c> в pos/checkout/ (см. <see cref="QuickCheckoutBody"/>). Полный код в журнал не пишется (адрес проверки несёт код — журнал ведёт маску).
/// Локальный реестр (<see cref="CouponRegistry"/>) — запасной путь для старого сервера без признака.</summary>
public sealed class CouponsApi
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly NurMarketApiClient _api;

    public CouponsApi(NurMarketApiClient api) => _api = api;

    /// <summary>Сервер объявил купоны — всё идёт через него.</summary>
    public static bool ServerMode => ServerCapabilities.Has(ServerCapabilities.Coupons);

    /// <summary>Для тестов: свой клиент вместо настоящего.</summary>
    public static Func<CouponsApi?>? FactoryForTests { get; set; }

    public static CouponsApi? Default()
    {
        if (FactoryForTests is { } f)
            return f();
        return SettingsCloudSync.ApiProvider?.Invoke() is { } api && !string.IsNullOrEmpty(api.AccessToken) ? new CouponsApi(api) : null;
    }

    private static string Esc(string s) => Uri.EscapeDataString(s.Trim());

    // ── проверка при скане ─────────────────────────────────────────────────

    /// <summary>Проверка купона до продажи. Ошибки сервера (404/409/429) возвращаются как <see cref="ServerCouponCheck"/> с Ok=false и кодом в Reason; связи нет — исключение (вызывающий уйдёт на запасной путь).</summary>
    public async Task<ServerCouponCheck> CheckAsync(string code, string? clientId, CancellationToken ct = default)
    {
        var query = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(clientId))
            query["client"] = clientId.Trim();
        try
        {
            var data = await _api.RequestAsync(HttpMethod.Get, "api/main/pos/coupons/" + Esc(code) + "/", null, query, ct, Timeout).ConfigureAwait(false);
            return ParseCheck(data);
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 409 or 429 or 400)
        {
            var reason = ErrorCode(ex.Payload) ?? (ex.StatusCode == 404 ? "coupon_not_found" : ex.StatusCode == 429 ? "coupon_too_many_attempts" : null);
            return new ServerCouponCheck(false, reason, DetailOf(ex.Payload), null, null, null, null, null, null, null, null);
        }
    }

    public static ServerCouponCheck ParseCheck(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object)
            return new ServerCouponCheck(false, "bad_response", null, null, null, null, null, null, null, null, null);
        var client = data.TryGetProperty("client", out var c) ? c : default;
        var clientId = client.ValueKind == JsonValueKind.Object ? Str(client, "id") : client.ValueKind == JsonValueKind.String ? client.GetString() : null;
        return new ServerCouponCheck(
            !data.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.False,
            Str(data, "reason"), Str(data, "detail"), Str(data, "kind"), Dec(data, "value"),
            Int(data, "uses_left"), Int(data, "uses_total") ?? Int(data, "max_uses_total"), Date(data, "ends_at"), Dec(data, "min_receipt"),
            clientId, client.ValueKind == JsonValueKind.Object ? Str(client, "name") ?? Str(client, "full_name") : Str(data, "client_name"));
    }

    // ── выпуск, список, блокировка ──────────────────────────────────────────

    /// <summary>Выпуск купонов (по одному на клиента или <paramref name="count"/> на предъявителя). Тело — поля ТЗ: client | clients[], count, kind percent|amount, value, max_uses_total, ends_at, min_receipt, personal, visit_status.</summary>
    public async Task<List<ServerCoupon>> IssueAsync(bool percent, decimal value, int maxUses, DateTimeOffset? endsAt, decimal? minReceipt, string? clientId, bool personal, string? visitStatus, int count,
        string idempotencyKey, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["kind"] = percent ? "percent" : "amount",
            ["value"] = value.ToString("0.00", CultureInfo.InvariantCulture),
            ["max_uses_total"] = maxUses,
            ["count"] = Math.Max(1, count),
            ["personal"] = personal,
        };
        if (!string.IsNullOrWhiteSpace(clientId))
            body["client"] = clientId.Trim();
        if (endsAt is { } e)
            body["ends_at"] = e.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        if (minReceipt is > 0)
            body["min_receipt"] = minReceipt.Value.ToString("0.00", CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(visitStatus))
            body["visit_status"] = visitStatus;
        var headers = new Dictionary<string, string> { ["Idempotency-Key"] = idempotencyKey };
        var data = await _api.RequestAsync(HttpMethod.Post, "api/main/promo-codes/issue-coupons/", body, null, ct, Timeout, headers).ConfigureAwait(false);
        return ParseList(data);
    }

    /// <summary>Список: status = active | blocked | expired | exhausted | not_started (пусто — все).</summary>
    public async Task<List<ServerCoupon>> ListAsync(string? status = null, string? clientId = null, CancellationToken ct = default)
    {
        var q = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(status))
            q["status"] = status;
        if (!string.IsNullOrWhiteSpace(clientId))
            q["client"] = clientId.Trim();
        return ParseList(await _api.RequestAsync(HttpMethod.Get, "api/main/promo-codes/", null, q, ct, Timeout).ConfigureAwait(false));
    }

    public Task BlockAsync(string id, CancellationToken ct = default) =>
        _api.RequestAsync(HttpMethod.Post, "api/main/promo-codes/" + Esc(id) + "/block/", new Dictionary<string, object?>(), null, ct, Timeout);

    public Task UnblockAsync(string id, CancellationToken ct = default) =>
        _api.RequestAsync(HttpMethod.Post, "api/main/promo-codes/" + Esc(id) + "/unblock/", new Dictionary<string, object?>(), null, ct, Timeout);

    public static List<ServerCoupon> ParseList(JsonElement data)
    {
        IEnumerable<JsonElement> items = data.ValueKind == JsonValueKind.Array ? data.EnumerateArray()
            : data.ValueKind == JsonValueKind.Object && (data.TryGetProperty("results", out var r) || data.TryGetProperty("coupons", out r) || data.TryGetProperty("items", out r)) && r.ValueKind == JsonValueKind.Array ? r.EnumerateArray()
            : Array.Empty<JsonElement>();
        var list = new List<ServerCoupon>();
        foreach (var x in items)
        {
            if (x.ValueKind != JsonValueKind.Object || Str(x, "id") is not { Length: > 0 } id)
                continue;
            var code = Str(x, "code");
            var mask = Str(x, "code_mask") ?? Str(x, "mask") ?? (code is { Length: >= 2 } ? "…" + code[^2..] : "…");
            var client = x.TryGetProperty("client", out var c) ? c : default;
            var max = Int(x, "max_uses_total") ?? Int(x, "max_uses") ?? 1;
            var used = Int(x, "used_total") ?? Int(x, "used") ?? (Int(x, "uses_left") is { } left ? Math.Max(0, max - left) : 0);
            list.Add(new ServerCoupon(id, code, mask, Str(x, "kind") ?? "percent", Dec(x, "value") ?? 0m, max, used, Date(x, "ends_at"), Dec(x, "min_receipt"), Str(x, "status"),
                client.ValueKind == JsonValueKind.Object ? Str(client, "id") : client.ValueKind == JsonValueKind.String ? client.GetString() : null,
                client.ValueKind == JsonValueKind.Object ? Str(client, "name") ?? Str(client, "full_name") : Str(x, "client_name"),
                client.ValueKind == JsonValueKind.Object ? Str(client, "phone") : Str(x, "client_phone"), Str(x, "visit_status")));
        }
        return list;
    }

    // ── статус клиента ──────────────────────────────────────────────────────

    /// <summary>clients/&lt;id&gt;/stats/ — число чеков за 90 дней и статус посещаемости с сервера (visit_status: regular | lover | vip). null — сервер статистику не отдал.</summary>
    public async Task<(VisitLevel Level, int? Receipts, bool Locked)?> ClientStatsAsync(string clientId, CancellationToken ct = default)
    {
        try
        {
            var data = await _api.RequestAsync(HttpMethod.Get, "api/main/clients/" + Esc(clientId) + "/stats/", null, null, ct, Timeout).ConfigureAwait(false);
            if (data.ValueKind != JsonValueKind.Object)
                return null;
            var level = ServerLevel(Str(data, "visit_status"));
            return (level, Int(data, "receipts_90d"), data.TryGetProperty("visit_status_locked", out var l) && l.ValueKind == JsonValueKind.True);
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 403)
        {
            return null;
        }
    }

    /// <summary>Ручная отметка статуса на сервере (PATCH clients/&lt;id&gt;/): None — снять отметку.</summary>
    public Task SetClientStatusAsync(string clientId, VisitLevel level, CancellationToken ct = default) =>
        _api.RequestAsync(HttpMethod.Patch, "api/main/clients/" + Esc(clientId) + "/",
            new Dictionary<string, object?> { ["visit_status"] = level == VisitLevel.None ? null : ServerKey(level), ["visit_status_locked"] = level != VisitLevel.None }, null, ct, Timeout);

    /// <summary>Сервер: lover — любитель, regular — постоянник, vip.</summary>
    public static VisitLevel ServerLevel(string? s) => (s ?? "").Trim().ToLowerInvariant() switch
    {
        "lover" => VisitLevel.Casual,
        "regular" => VisitLevel.Regular,
        "vip" => VisitLevel.Vip,
        _ => VisitLevel.None,
    };

    public static string ServerKey(VisitLevel level) => level switch { VisitLevel.Casual => "lover", VisitLevel.Regular => "regular", VisitLevel.Vip => "vip", _ => "" };

    // ── сообщения кассиру ───────────────────────────────────────────────────

    /// <summary>Сообщение по коду ошибки сервера (coupon_not_found, coupon_blocked, coupon_not_started, coupon_expired, coupon_exhausted, coupon_wrong_client, coupon_min_receipt, coupon_too_many_attempts).</summary>
    public static string MessageFor(string? reason, string? detail = null) => reason switch
    {
        "coupon_not_found" => Tr.T("Купон не найден: такого кода нет в системе. Скидка не применена.", "Купон табылган жок: мындай код системада жок. Арзандатуу колдонулган жок.",
            "Coupon not found: there is no such code in the system. The discount was not applied.", "Kupon bulunamadı: sistemde böyle bir kod yok. İndirim uygulanmadı.", "Kupon topilmadi: tizimda bunday kod yo'q. Chegirma qo'llanmadi."),
        "coupon_blocked" => CouponRegistry.StatusText(CouponStatus.Blocked),
        "coupon_expired" => CouponRegistry.StatusText(CouponStatus.Expired),
        "coupon_exhausted" or "coupon_used" => CouponRegistry.StatusText(CouponStatus.Exhausted), // 2026-12-10: сервер отвечает coupon_used, когда купон уже погашен на другой кассе
        "coupon_not_started" => Tr.T("Срок действия купона ещё не начался. Скидка не применена.", "Купондун мөөнөтү азырынча башталган жок. Арзандатуу колдонулган жок.",
            "The coupon is not valid yet. The discount was not applied.", "Kuponun geçerlilik süresi henüz başlamadı. İndirim uygulanmadı.", "Kuponning amal qilish muddati hali boshlanmagan. Chegirma qo'llanmadi."),
        "coupon_wrong_client" => Tr.T("Это именной купон другого клиента. Скидка не применена.", "Бул башка кардардын жеке купону. Арзандатуу колдонулган жок.",
            "This is another customer's personal coupon. The discount was not applied.", "Bu başka bir müşterinin kişisel kuponu. İndirim uygulanmadı.", "Bu boshqa mijozning shaxsiy kuponi. Chegirma qo'llanmadi."),
        "coupon_min_receipt" => Tr.T("Сумма чека меньше минимальной для этого купона. Добавьте товары и отсканируйте купон ещё раз.", "Чектин суммасы бул купон үчүн минималдуудан аз. Товар кошуп, купонду кайра сканерлеңиз.",
            "The receipt total is below this coupon's minimum. Add items and scan the coupon again.", "Fiş tutarı bu kuponun minimumundan az. Ürün ekleyip kuponu yeniden okutun.", "Chek summasi bu kuponning minimalidan kam. Mahsulot qo'shib, kuponni qayta skanerlang."),
        "coupon_too_many_attempts" => Tr.T("Слишком много неверных кодов подряд. Подождите минуту и повторите.", "Катары менен өтө көп туура эмес код. Бир мүнөт күтүп, кайталаңыз.",
            "Too many wrong codes in a row. Wait a minute and try again.", "Art arda çok fazla yanlış kod. Bir dakika bekleyip tekrar deneyin.", "Ketma-ket juda ko'p noto'g'ri kod. Bir daqiqa kutib, qayta urinib ko'ring."),
        _ => string.IsNullOrWhiteSpace(detail)
            ? Tr.T("Купон не принят сервером. Скидка не применена.", "Купонду сервер кабыл алган жок. Арзандатуу колдонулган жок.", "The server did not accept the coupon. The discount was not applied.",
                "Kupon sunucu tarafından kabul edilmedi. İndirim uygulanmadı.", "Kuponni server qabul qilmadi. Chegirma qo'llanmadi.")
            : detail,
    };

    /// <summary>2026-12-10 (аудит 10.12, дыра 1): код отказа сервера по купону (coupon_used, coupon_expired…) из ответа 4xx на оплату; null — отказ не про купон.</summary>
    public static string? CouponReason(ApiException ex) =>
        ErrorCode(ex.Payload) is { } code && code.StartsWith("coupon_", StringComparison.OrdinalIgnoreCase) ? code.ToLowerInvariant()
        : ex.Payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty("promo_code", out _) ? "coupon_rejected" // ошибка поля promo_code без кода — тоже про купон
        : null;

    /// <summary>2026-12-11 (ответ Умара 11.12): кода coupon_used у сервера нет, «применения исчерпаны» — coupon_exhausted (coupon_used оставлен синонимом в тексте MessageFor).
    /// На ПОВТОРЕ ключа, пока первая отправка ещё идёт, сервер отвечает именно coupon_exhausted — «повторите через несколько секунд с тем же ключом».
    /// coupon_used сюда не входит: прежнее поведение для него (сразу «Требует проверки», исход неизвестен) не меняется.</summary>
    public static bool IsExhaustedReason(string? reason) => reason == "coupon_exhausted";

    /// <summary>2026-12-11 (ревью денег): тот же разбор для строки результата пакетной досылки (код на верхнем уровне или во вложенном объекте error/body/data/result/response); null — не про купон.</summary>
    public static string? CouponReason(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object)
            return null;
        if (CouponReasonOf(result) is { } direct)
            return direct;
        foreach (var name in new[] { "error", "body", "data", "result", "response", "detail" })
            if (result.TryGetProperty(name, out var inner) && inner.ValueKind == JsonValueKind.Object && CouponReasonOf(inner) is { } nested)
                return nested;
        return null;
    }

    private static string? CouponReasonOf(JsonElement? payload) =>
        ErrorCode(payload) is { } code && code.StartsWith("coupon_", StringComparison.OrdinalIgnoreCase) ? code.ToLowerInvariant()
        : payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty("promo_code", out _) ? "coupon_rejected"
        : null;

    /// <summary>Статус купона из списка сервера → понятная подпись состояния.</summary>
    public static string StatusOf(ServerCoupon c) => (c.Status ?? "").ToLowerInvariant() switch
    {
        "blocked" => "blocked", "expired" => "expired", "exhausted" => "exhausted", "not_started" => "not_started", _ => "active",
    };

    // ── разбор ──────────────────────────────────────────────────────────────

    private static string? ErrorCode(JsonElement? payload) =>
        payload is { ValueKind: JsonValueKind.Object } p && (Str(p, "code") ?? Str(p, "error")) is { Length: > 0 } code ? code : null;

    private static string? DetailOf(JsonElement? payload) => payload is { ValueKind: JsonValueKind.Object } p ? Str(p, "detail") : null;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.ToString(),
            _ => null,
        } : null;

    private static decimal? Dec(JsonElement e, string name) =>
        Str(e, name) is { } s && decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : null;

    private static int? Int(JsonElement e, string name) =>
        Str(e, name) is { } s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static DateTimeOffset? Date(JsonElement e, string name) =>
        Str(e, name) is { Length: > 0 } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;
}
