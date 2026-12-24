using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;

namespace NurMarketKassa.Services.Api;

/// <summary>Реализация ревизии/списания поверх настроенного транспорта <see cref="NurMarketApiClient"/>.</summary>
public sealed class InventoryApiService : IInventoryApiService
{
    private readonly NurMarketApiClient _client;

    public InventoryApiService(NurMarketApiClient client) => _client = client;

    // 2026-12-23 (аудит №3 кассы, п. 9, Б-5): остаток на сервере — 3 знака; списание, «точное количество» и ревизия округляли его до 2 (12,345 − 0,5 уходило как 11,85).
    // Теперь 3 знака. Если сервер всё же откажет «не более 2 цифр после запятой» (так было в сентябре) — акт уходит повторно с 2 знаками, а касса до перезапуска
    // шлёт 2 знака (Decimals), ничего не ломается. Ответ бэкенду ждём (вопрос в отчёте аудита).
    private static volatile int _decimals = 3;

    /// <summary>2026-12-23: сколько знаков остатка принимает сервер (3; 2 — после отказа сервера в этом запуске).</summary>
    public static int Decimals => _decimals;

    /// <summary>Остаток для сервера: <see cref="Decimals"/> знаков (с 2026-12-23 — 3, как хранит сервер).</summary>
    public static double RoundForServer(double quantity) => Math.Round(quantity, _decimals, MidpointRounding.AwayFromZero);

    /// <summary>2026-10-31: пояснение, если при отправке остатка потеряются знаки; null — потерь нет. Операцию не блокирует.</summary>
    public static string? RoundingNote(double quantity)
    {
        var rounded = RoundForServer(quantity);
        if (Math.Abs(quantity - rounded) <= 0.00005) return null;
        var d = _decimals;
        var n = rounded.ToString(d >= 3 ? "0.###" : "0.##", CultureInfo.InvariantCulture);
        return Tr.T($"Сервер хранит остаток с {d} знаками — округлено до {n}.",
            $"Сервер калдыкты үтүрдөн кийин {d} белги менен сактайт — {n} чейин тегеректелди.",
            $"The server stores stock with {d} decimals — rounded to {n}.",
            $"Sunucu stoğu {d} ondalıkla saklar — {n} olarak yuvarlandı.",
            $"Server qoldiqni {d} xonali saqlaydi — {n} gacha yaxlitlandi.");
    }

    /// <summary>2026-12-23: отказ сервера «не более 2 цифр после запятой» в количестве акта.</summary>
    internal static bool IsTwoDecimalsRefusal(Exception ex) =>
        ex is ApiException { StatusCode: 400 } api
        && ((api.Message + " " + (api.Payload?.ToString() ?? "")) is var text)
        && (text.Contains("2 цифр", StringComparison.OrdinalIgnoreCase) || text.Contains("2 decimal", StringComparison.OrdinalIgnoreCase)
            || text.Contains("decimal places", StringComparison.OrdinalIgnoreCase));

    public async Task<string?> CreateSessionAsync(
        string note, IReadOnlyList<InventorySessionItem> items, CancellationToken ct = default)
    {
        var decimals = _decimals;
        JsonElement response;
        try
        {
            response = await PostSessionAsync(note, items, decimals, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (decimals > 2 && IsTwoDecimalsRefusal(ex) && items.Any(i => Math.Abs(i.QuantityFact - Math.Round(i.QuantityFact, 2)) > 0.00005))
        {
            // 2026-12-23: сервер не принял 3 знака — акт не создан (400), повторяем с 2 знаками; дальше в этом запуске — сразу 2.
            PosLogger.Log("Акт остатка: сервер не принял 3 знака количества (400) — повтор с 2 знаками; до перезапуска касса шлёт 2 знака.", "WARNING");
            _decimals = 2;
            response = await PostSessionAsync(note, items, 2, ct).ConfigureAwait(false);
        }

        if (response.ValueKind == JsonValueKind.Object &&
            response.TryGetProperty("id", out var idEl) &&
            idEl.ValueKind == JsonValueKind.String)
            return idEl.GetString();

        return null;
    }

    private Task<JsonElement> PostSessionAsync(string note, IReadOnlyList<InventorySessionItem> items, int decimals, CancellationToken ct)
    {
        var format = decimals >= 3 ? "0.###" : "0.##";
        var body = new
        {
            note = note ?? "",
            items = items.Select(i => new
            {
                product_id = i.ProductId,
                // 2026-09-12: было "0.###" — сервер отвечал «не более 2 цифр после запятой»; 2026-10-31: "0.##".
                // 2026-12-23 (аудит №3 кассы, Б-5): снова "0.###" (3 знака, как остаток на сервере); отказ 400 — повтор с "0.##" (CreateSessionAsync).
                quantity_fact = Math.Round(i.QuantityFact, decimals, MidpointRounding.AwayFromZero).ToString(format, CultureInfo.InvariantCulture),
            }).ToList(),
        };

        return _client.RequestAsync(HttpMethod.Post, "api/main/inventory/sessions/", body, null, ct);
    }

    public Task ApplySessionAsync(string sessionId, bool allowNegative, CancellationToken ct = default)
    {
        var escaped = Uri.EscapeDataString(sessionId.Trim());
        var body = new { allow_negative = allowNegative };
        return _client.RequestAsync(HttpMethod.Post, $"api/main/inventory/sessions/{escaped}/apply/", body, null, ct);
    }

    // 2026-10-24 (ТЗ «Склад», Р1): состояние акта — как у мобилки (_sessionApplied): проведён, если is_applied / applied_at / статус «проведён».
    public async Task<InventorySessionInfo?> GetSessionAsync(string sessionId, CancellationToken ct = default)
    {
        var escaped = Uri.EscapeDataString(sessionId.Trim());
        JsonElement s;
        try
        {
            s = await _client.RequestAsync(HttpMethod.Get, $"api/main/inventory/sessions/{escaped}/", null, null, ct).ConfigureAwait(false);
        }
        catch (ApiException ex) when (ex.StatusCode == 404)
        {
            return null;
        }

        if (s.ValueKind != JsonValueKind.Object)
            return null;
        var status = s.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String ? st.GetString() ?? "" : "";
        var applied = (s.TryGetProperty("is_applied", out var ia) && ia.ValueKind == JsonValueKind.True)
            || (s.TryGetProperty("applied_at", out var at) && at.ValueKind != JsonValueKind.Null && at.ValueKind != JsonValueKind.Undefined)
            || status.ToLowerInvariant() is "applied" or "done" or "completed" or "closed" or "posted" or "voided"; // 2026-12-07
        return new InventorySessionInfo(sessionId, status, applied);
    }

    // 2026-12-07: отмена акта самим сервером. Ключ повтора ставится сам (путь inventory/sessions, MoneyRequestKeys): повтор после обрыва остатки второй раз не вернёт.
    public async Task<InventoryVoidResult?> VoidSessionAsync(string sessionId, string reason, CancellationToken ct = default)
    {
        var escaped = Uri.EscapeDataString(sessionId.Trim());
        JsonElement s;
        try
        {
            s = await _client.RequestAsync(HttpMethod.Post, $"api/main/inventory/sessions/{escaped}/void/", new { reason }, null, ct).ConfigureAwait(false);
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 405)
        {
            return null; // сервер без этого адреса — прежний путь (обратный акт)
        }
        finally
        {
            InvalidateActsCache();
        }

        var replayed = false;
        var reverted = new List<string>();
        if (s.ValueKind == JsonValueKind.Object)
        {
            replayed = s.TryGetProperty("replayed", out var rp) && rp.ValueKind == JsonValueKind.True;
            if (s.TryGetProperty("reverted", out var rv) && rv.ValueKind == JsonValueKind.Array)
                foreach (var line in rv.EnumerateArray())
                    if (line.ValueKind == JsonValueKind.Object && Str(line, "product") is { Length: > 0 } id)
                        reverted.Add(id);
        }
        return new InventoryVoidResult(replayed, reverted);
    }

    // 2026-10-27, аудит владельца В-2: акты всех касс (раньше «История списаний» и «Прошлые ревизии» владельца показывали только этот ПК).
    // Ответ — массив актов или {results:[…], next}; кэш 60 с, чтобы вкладки не дёргали сервер при каждом открытии.
    private static readonly SemaphoreSlim ActsGate = new(1, 1);
    private static IReadOnlyList<InventoryAct>? _actsCache;
    private static DateTime _actsCacheUtc = DateTime.MinValue;
    private static string? _actsCacheKey;

    /// <summary>Сбросить кэш актов (после своего списания/ревизии — чтобы список показал новый акт сразу).</summary>
    public static void InvalidateActsCache() => _actsCacheUtc = DateTime.MinValue;

    public async Task<IReadOnlyList<InventoryAct>?> ListActsAsync(CancellationToken ct = default)
    {
        await ActsGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var key = _client.AccessToken ?? "";
            if (_actsCache is not null && _actsCacheKey == key && DateTime.UtcNow - _actsCacheUtc < TimeSpan.FromSeconds(60))
                return _actsCache;
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var e in await _client.GetEmployeesAsync(ct).ConfigureAwait(false) ?? new List<NurMarketKassa.Models.EmployeeInfoDto>())
                    if (!string.IsNullOrWhiteSpace(e.Id))
                        names[e.Id!] = !string.IsNullOrWhiteSpace(e.FullName) ? e.FullName! : e.Email ?? "";
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) // 2026-11-03 (С-15): таймаут сервера (TaskCanceledException) — не отмена пользователем
            {
                PosLogger.Log($"Акты склада: имена сотрудников не получены ({ex.Message}).", "WARNING");
            }

            var acts = new List<InventoryAct>();
            string? path = "api/main/inventory/sessions/?page_size=200";
            for (var page = 0; page < 6 && path is not null; page++)
            {
                JsonElement data;
                try
                {
                    data = await _client.RequestAsync(HttpMethod.Get, path, null, null, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) // 2026-11-03 (С-15): таймаут сервера — не отмена пользователем
                {
                    PosLogger.Log($"Акты склада: список не получен ({ex.Message}).", "WARNING");
                    return acts.Count > 0 ? acts : null;
                }

                JsonElement list;
                path = null;
                if (data.ValueKind == JsonValueKind.Array)
                    list = data;
                else if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array)
                {
                    list = r;
                    if (data.TryGetProperty("next", out var nx) && nx.ValueKind == JsonValueKind.String && Uri.TryCreate(nx.GetString(), UriKind.Absolute, out var nu))
                        path = nu.PathAndQuery.TrimStart('/');
                }
                else
                    return null;

                foreach (var s in list.EnumerateArray())
                {
                    if (s.ValueKind != JsonValueKind.Object)
                        continue;
                    var status = Str(s, "status");
                    var appliedAt = Str(s, "applied_at");
                    var isApplied = appliedAt.Length > 0 || status.ToLowerInvariant() is "applied" or "done" or "completed" or "closed" or "posted" or "voided"; // 2026-12-07: отменить можно только проведённый
                    var whenText = appliedAt.Length > 0 ? appliedAt : Str(s, "created_at");
                    var when = DateTimeOffset.TryParse(whenText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var w) ? w.UtcDateTime : DateTime.MinValue;
                    var by = Str(s, "created_by");
                    var lines = new List<InventoryActLine>();
                    if (s.TryGetProperty("lines", out var ls) && ls.ValueKind == JsonValueKind.Array)
                        foreach (var l in ls.EnumerateArray())
                            if (l.ValueKind == JsonValueKind.Object)
                                lines.Add(new InventoryActLine(Str(l, "product"), Str(l, "product_name"), Num(l, "quantity_before"), Num(l, "quantity_fact"), Num(l, "quantity_delta")));
                    var voidedBy = Str(s, "voided_by");
                    acts.Add(new InventoryAct(Str(s, "id"), Str(s, "note"), status, isApplied, when, by,
                        names.TryGetValue(by, out var nm) ? nm : "", lines)
                    {
                        // 2026-12-07: отмена на сервере (void) — когда и кто.
                        VoidedUtc = DateTimeOffset.TryParse(Str(s, "voided_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var vw) ? vw.UtcDateTime : null,
                        VoidedByName = names.TryGetValue(voidedBy, out var vn) ? vn : "",
                    });
                }
            }

            _actsCache = acts.OrderByDescending(a => a.CreatedUtc).ToList();
            _actsCacheKey = key;
            _actsCacheUtc = DateTime.UtcNow;
            return _actsCache;
        }
        finally
        {
            ActsGate.Release();
        }
    }

    private static string Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static double Num(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v))
            return 0;
        if (v.ValueKind == JsonValueKind.Number)
            return v.GetDouble();
        return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
    }
}
