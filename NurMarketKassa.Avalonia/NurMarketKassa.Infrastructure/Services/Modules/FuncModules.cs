using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-12-07: коды 11 платных модулей-функций сервера (kind "func"). Это не модули сфер (ModuleIds): labels_scales — не scales_labels.</summary>
public static class FuncModuleIds
{
    public const string StockPro = "stock_pro", Purchasing = "purchasing", Branches = "branches", LabelsScales = "labels_scales", AnalyticsPro = "analytics_pro",
        ClientsLoyalty = "clients_loyalty", DebtsPro = "debts_pro", StaffPay = "staff_pay", AiNur = "ai_nur", OnlineStore = "online_store", KassaPlus = "kassa_plus";

    public static readonly string[] All = { StockPro, Purchasing, Branches, LabelsScales, AnalyticsPro, ClientsLoyalty, DebtsPro, StaffPay, AiNur, OnlineStore, KassaPlus };

    public static bool IsFunc(string? id) => id is not null && All.Contains(id.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Название на языке интерфейса — на случай, когда ответ сервера с названием не получен (сообщения об отказе, группы прав).</summary>
    public static string BuiltInName(string? id) => (id ?? "").Trim().ToLowerInvariant() switch
    {
        StockPro => Tr.T("Склад Pro", "Склад Pro", "Warehouse Pro", "Depo Pro", "Ombor Pro"),
        Purchasing => Tr.T("Закупки", "Сатып алуулар", "Purchasing", "Satın alma", "Xaridlar"),
        Branches => Tr.T("Филиалы", "Филиалдар", "Branches", "Şubeler", "Filiallar"),
        LabelsScales => Tr.T("Этикетки и весы", "Этикеткалар жана тараза", "Labels and scales", "Etiketler ve tartı", "Yorliqlar va tarozi"),
        AnalyticsPro => Tr.T("Аналитика Pro", "Аналитика Pro", "Analytics Pro", "Analitik Pro", "Analitika Pro"),
        ClientsLoyalty => Tr.T("Клиенты и лояльность", "Кардарлар жана ишенимдүүлүк", "Clients and loyalty", "Müşteriler ve sadakat", "Mijozlar va sodiqlik"),
        DebtsPro => Tr.T("Долги Pro", "Карыздар Pro", "Debts Pro", "Borçlar Pro", "Qarzlar Pro"),
        StaffPay => Tr.T("Табель и зарплата", "Табель жана айлык", "Timesheet and salary", "Puantaj ve maaş", "Tabel va ish haqi"),
        AiNur => Tr.T("ИИ Нур", "ЖИ Нур", "Nur AI", "Nur yapay zekâ", "Nur SI"),
        OnlineStore => Tr.T("Интернет-магазин", "Интернет-дүкөн", "Online store", "İnternet mağazası", "Internet-do'kon"),
        KassaPlus => Tr.T("Касса Плюс", "Касса Плюс", "Till Plus", "Kasa Plus", "Kassa Plus"),
        _ => (id ?? "").Trim(),
    };
}

/// <summary>2026-12-07: строка items[] ответа GET users/func-modules/. Названия и описания — как прислал сервер (по языкам); цена только серверная.</summary>
public sealed record FuncModule(string Id, JsonElement Raw, decimal? Monthly, decimal? PriceStart, bool FreeOnPlan, bool Enabled, string Source, DateTimeOffset? Until, IReadOnlyList<string> Permissions)
{
    /// <summary>Название на языке интерфейса; сервер не прислал — наше.</summary>
    public string Name => TariffApi.LocalName(Raw, "name") ?? TariffApi.LocalName(Raw, "names") ?? FuncModuleIds.BuiltInName(Id);

    /// <summary>Описание «что делает» на языке интерфейса; null — сервер не прислал.</summary>
    public string? Description => TariffApi.LocalName(Raw, "description") ?? TariffApi.LocalName(Raw, "descriptions");

    /// <summary>Цена в месяц: monthly сервера, а если он 0 или пуст — price_start («Старт»). null — сервер цену не прислал.</summary>
    public decimal? Price => Monthly is > 0 ? Monthly : PriceStart is > 0 ? PriceStart : null;
}

/// <summary>2026-12-07: разобранный ответ GET users/func-modules/.</summary>
public sealed class FuncModulesSnapshot
{
    public string Plan { get; init; } = "";
    public int LegacyDays { get; init; }
    public IReadOnlyList<FuncModule> Items { get; init; } = Array.Empty<FuncModule>();

    public FuncModule? Item(string id) => Items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>null — это не ответ модулей-функций (нет items[]).</summary>
    public static FuncModulesSnapshot? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        if (!root.TryGetProperty("items", out var items) && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            root = data;
        if (!root.TryGetProperty("items", out items) || items.ValueKind != JsonValueKind.Array)
            return null;

        var list = new List<FuncModule>();
        foreach (var el in items.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
        {
            var id = Str(el, "id") ?? Str(el, "code");
            if (id is null || list.Any(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)))
                continue;
            var permissions = el.TryGetProperty("permissions", out var p) && p.ValueKind == JsonValueKind.Array
                ? p.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.ValueKind == JsonValueKind.Object ? Str(x, "code") : null)
                    .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()).ToList()
                : new List<string>();
            list.Add(new FuncModule(id, el.Clone(), Dec(el, "monthly"), Dec(el, "price_start"), Bool(el, "free_on_plan"), Bool(el, "enabled"),
                (Str(el, "source") ?? "").ToLowerInvariant(),
                Str(el, "until") is { } u && DateTimeOffset.TryParse(u, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var until) ? until : null,
                permissions));
        }

        return new FuncModulesSnapshot
        {
            Plan = Str(root, "plan") ?? "",
            LegacyDays = Dec(root, "legacy_days") is { } days and > 0 and < 1000 ? (int)days : 0,
            Items = list,
        };
    }

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string? Str(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v))
            return null;
        var text = v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null };
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static decimal? Dec(JsonElement e, string name) =>
        Str(e, name) is { } s && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
}

/// <summary>
/// 2026-12-07: модули-функции компании — GET users/func-modules/. Нужны только витрине Маркетплейса: НИЧЕГО в кассе по ним не закрывается и не прячется.
/// Кэш только в памяти и только для текущей компании: старый сервер (404) или ответ ещё не получен — карточек модулей-функций просто нет, всё как раньше.
/// Подключение — тем же PUT users/company/modules/ (<see cref="CompanyModules.EnableAsync"/>).
/// </summary>
public static class FuncModules
{
    private const string Path = "api/users/func-modules/";
    private static readonly TimeSpan MinGap = TimeSpan.FromSeconds(15);

    private static volatile Tuple<string, FuncModulesSnapshot, string>? _cur; // компания, разбор, сырой ответ
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _lastAttemptUtc = DateTime.MinValue;

    /// <summary>Ответ изменился (или получен впервые, или сервер перестал его отдавать). Приходит из любого потока.</summary>
    public static event Action? Changed;

    public static Func<NurMarketApiClient?>? ApiProvider { get; set; }

    private static NurMarketApiClient? Api =>
        (ApiProvider ?? CompanyModules.ApiProvider ?? ServerAddons.ApiProvider ?? ServerLoyalty.ApiProvider)?.Invoke() is { } api && !string.IsNullOrEmpty(api.AccessToken) ? api : null;

    public static FuncModulesSnapshot? Snapshot => _cur is { } c && c.Item1 == ServerCapabilities.AccountKey() ? c.Item2 : null;

    public static void RefreshInBackground(bool force = false)
    {
        if (Api is not { } api)
            return;
        _ = Task.Run(async () =>
        {
            try { await RefreshAsync(api, force).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { PosLogger.Log($"Модули-функции: фоновое обновление: {ex.Message}", "WARNING"); }
        });
    }

    public static Task<bool> RefreshAsync(bool force = false, CancellationToken ct = default) =>
        Api is { } api ? RefreshAsync(api, force, ct) : Task.FromResult(false);

    internal static async Task<bool> RefreshAsync(NurMarketApiClient api, bool force = false, CancellationToken ct = default)
    {
        if (!force && DateTime.UtcNow - _lastAttemptUtc < MinGap)
            return Snapshot is not null;
        if (!await Gate.WaitAsync(force ? Timeout.Infinite : 0, ct).ConfigureAwait(false))
            return false;
        try
        {
            _lastAttemptUtc = DateTime.UtcNow;
            var account = ServerCapabilities.AccountKey();
            if (account.Trim('|').Length == 0)
                return false;
            try
            {
                var body = await api.RequestAsync(HttpMethod.Get, Path, null, null, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                if (FuncModulesSnapshot.Parse(body) is not { } snap)
                    return false;
                var raw = body.GetRawText();
                var changed = _cur is not { } prev || prev.Item1 != account || prev.Item3 != raw;
                _cur = Tuple.Create(account, snap, raw);
                if (changed)
                    RaiseChanged();
                return true;
            }
            catch (ApiException ex) when (ex.StatusCode is 404 or 405 or 501)
            {
                if (_cur is not null)
                {
                    _cur = null;
                    RaiseChanged();
                }
                return false;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Модули-функции не загружены ({(ex is ApiException a ? "HTTP " + a.StatusCode : ex.GetType().Name)}).", "WARNING");
                return false;
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    public static void Reset()
    {
        _cur = null;
        _lastAttemptUtc = DateTime.MinValue;
    }

    private static void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { PosLogger.Log($"Модули-функции: обработчик изменения упал ({ex.Message}).", "WARNING"); }
    }

    /// <summary>Только для тестов: подставить ответ для текущей компании.</summary>
    internal static void SetForTests(FuncModulesSnapshot? snap) =>
        _cur = snap is null ? null : Tuple.Create(ServerCapabilities.AccountKey(), snap, "test");
}
