using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NurMarketKassa.Services;

// 2026-12-05 (владелец: «По кассирам: 47e1e614-… — все где есть такие отображение номеров сделай нормальными!»): ОДНО место, где служебный id сотрудника
// превращается в имя для показа и печати. Только показ: хранимые поля и то, что уходит на сервер, не меняются, отборы по id работают как раньше.
// Порядок: имя из самого ответа → вошедший кассир → список сотрудников (EmployeeDirectory) → память имён (список api/users/employees/lite/ и пары
// «id — имя» из ответов о сменах; копия на диске — для работы без связи) → «Сотрудник (имя не получено)».

public static class StaffNames
{
    private const string FileName = "staff-names.json";

    private static readonly TimeSpan ListTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(1);

    private static readonly object Gate = new();
    private static readonly SemaphoreSlim LoadGate = new(1, 1);
    private static Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private static string? _company;          // компания, чьи имена в памяти; null — память ещё не читалась
    private static DateTime _loadedAtUtc;
    private static DateTime _failedAtUtc;
    private static bool _dirty;

    /// <summary>Только для проверок: другой путь файла (null — настоящий в папке данных).</summary>
    internal static string? PathOverride { get; set; }

    private static string FilePath => PathOverride ?? Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, FileName);

    /// <summary>Подпись, когда имя получить неоткуда (без номера).</summary>
    public static string Unknown => Tr.T("Сотрудник (имя не получено)", "Кызматкер (аты алынган жок)", "Employee (name unavailable)",
        "Personel (ad alınamadı)", "Xodim (ismi olinmadi)");

    /// <summary>Строка — служебный номер (UUID), а не имя.</summary>
    public static bool IsServiceId(string? value) => !string.IsNullOrWhiteSpace(value) && Guid.TryParse(value.Trim(), out _);

    /// <summary>Строка из ответа, если это имя, а не служебный номер; иначе null.</summary>
    public static string? Clean(string? name) => string.IsNullOrWhiteSpace(name) || IsServiceId(name) ? null : name.Trim();

    /// <summary>Имя по id; null — неизвестно.</summary>
    public static string? TryResolve(string? id)
    {
        var key = (id ?? "").Trim();
        if (key.Length == 0)
            return null;
        if (string.Equals(key, PosApp.CurrentUserId, StringComparison.OrdinalIgnoreCase) && Clean(PosApp.CurrentUserDisplayName) is { } me)
            return me;
        if (Clean(EmployeeDirectory.TryGet(key)?.FullName) is { } listed)
            return listed;
        lock (Gate)
        {
            EnsureMemoryLocked();
            return _names.TryGetValue(key, out var known) ? known : null;
        }
    }

    /// <summary>Что показать вместо значения «имя или id»: служебный номер — имя или подпись; всё остальное (имя, «—», пусто, null) — как есть.</summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static string? Show(string? value) => IsServiceId(value) ? TryResolve(value) ?? Unknown : value;

    /// <summary>Есть и id, и имя из ответа: имя, если это имя; иначе по id; ничего нет — пусто; только неизвестный номер — подпись.</summary>
    public static string Display(string? id, string? name)
    {
        if (Clean(name) is { } given)
            return given;
        var key = !string.IsNullOrWhiteSpace(id) ? id : name;
        if (string.IsNullOrWhiteSpace(key))
            return "";
        return TryResolve(key) ?? (IsServiceId(key) ? Unknown : key.Trim());
    }

    /// <summary>Запомнить пару «id — имя» из ответа сервера (смены, сотрудники).</summary>
    public static void Remember(string? id, string? name)
    {
        var key = (id ?? "").Trim();
        if (!IsServiceId(key) || Clean(name) is not { } given)
            return;
        lock (Gate)
        {
            EnsureMemoryLocked();
            if (_names.TryGetValue(key, out var old) && old == given)
                return;
            _names[key] = given;
            _dirty = true;
        }
    }

    /// <summary>Пары из ответа о смене: cashier (id) + cashier_display / cashier_name.</summary>
    public static void RememberFrom(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object)
            return;
        var name = Text(row, "cashier_display") ?? Text(row, "cashier_name");
        if (name is not null)
            Remember(Text(row, "cashier") ?? Text(row, "cashier_id"), name);
    }

    /// <summary>Перед показом списка: если среди значений есть неизвестные служебные номера — один раз спросить сервер (список сотрудников, затем смены).
    /// Нет связи, нет прав, долго отвечает — молча: показ обойдётся памятью и подписью. Не чаще раза в 10 минут (после неудачи — раза в минуту).</summary>
    public static async Task EnsureAsync(IEnumerable<string?> values, CancellationToken ct = default)
    {
        var wanted = values.Where(IsServiceId).Select(v => v!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.All(v => TryResolve(v) is not null))
        {
            Save();
            return;
        }

        NurMarketApiClient? client = null;
        try { client = Api.NurCrmReportsApi.ClientResolver?.Invoke(); }
        catch (Exception) { /* контейнер служб ещё не готов (тесты, ранний запуск) — без сервера */ }
        if (client is not { AccessToken.Length: > 0 })
            return;

        await LoadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (wanted.All(v => TryResolve(v) is not null))
                return;
            var now = DateTime.UtcNow;
            lock (Gate)
                if (now - _loadedAtUtc < ListTtl || now - _failedAtUtc < RetryAfterFailure)
                    return;

            var failed = false;
            try
            {
                Learn(await client.RequestAsync(HttpMethod.Get, "api/users/employees/lite/", null,
                    new Dictionary<string, string> { ["page_size"] = "500" }, ct, TimeSpan.FromSeconds(6)).ConfigureAwait(false));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                failed = true;
                PosLogger.Log($"Имена сотрудников: список не получен ({ex.Message}).", "API");
            }

            // Уволенных в списке может не быть — их имя остаётся в прошлых сменах (cashier + cashier_display).
            if (wanted.Any(v => TryResolve(v) is null))
            {
                try
                {
                    var shifts = await client.RequestAsync(HttpMethod.Get, "api/construction/shifts/", null,
                        new Dictionary<string, string> { ["page_size"] = "100" }, ct, TimeSpan.FromSeconds(6)).ConfigureAwait(false);
                    foreach (var row in Rows(shifts))
                        RememberFrom(row);
                    failed = false;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    PosLogger.Log($"Имена сотрудников: смены не получены ({ex.Message}).", "API");
                }
            }

            lock (Gate)
            {
                if (failed)
                    _failedAtUtc = now;
                else
                    _loadedAtUtc = now;
            }
        }
        finally
        {
            LoadGate.Release();
            Save();
        }
    }

    /// <summary>Ответ api/users/employees/lite/: [{id, name}] или {"results": [...]} — все, в том числе уволенные (их операции остаются в истории).</summary>
    internal static void Learn(JsonElement data)
    {
        foreach (var row in Rows(data))
            Remember(Text(row, "id"), Text(row, "name") ?? Text(row, "full_name"));
    }

    private static IEnumerable<JsonElement> Rows(JsonElement data)
    {
        var items = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var results) ? results : data;
        return items.ValueKind == JsonValueKind.Array ? items.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object) : [];
    }

    private static string? Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;

    // ------------------------------------------------------------------ копия на диске

    private sealed class FileModel
    {
        [JsonPropertyName("company")] public string Company { get; set; } = "";
        [JsonPropertyName("names")] public Dictionary<string, string> Names { get; set; } = new();
    }

    /// <summary>Память относится к одной компании: сменилась компания (или ещё не читали) — берём копию с диска только своей.</summary>
    private static void EnsureMemoryLocked()
    {
        var company = PurchaseReceivingService.CurrentCompanyId();
        if (_company is not null && string.Equals(_company, company, StringComparison.OrdinalIgnoreCase))
            return;
        _company = company;
        _names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _loadedAtUtc = _failedAtUtc = default;
        _dirty = false;
        try
        {
            if (AtomicFile.ReadAllText(FilePath) is { } text && JsonSerializer.Deserialize<FileModel>(text) is { } file
                && string.Equals(file.Company, company, StringComparison.OrdinalIgnoreCase))
                foreach (var pair in file.Names)
                    _names[pair.Key] = pair.Value;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Имена сотрудников: копия на диске не прочитана ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>Записать новые имена на диск (без новых — ничего не делает).</summary>
    public static void Save()
    {
        try
        {
            string text;
            lock (Gate)
            {
                if (!_dirty || _company is null)
                    return;
                text = JsonSerializer.Serialize(new FileModel { Company = _company, Names = new Dictionary<string, string>(_names) });
                _dirty = false;
            }
            AtomicFile.WriteAllTextWithRetry(FilePath, text);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Имена сотрудников: копия не записана ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>Только для проверок: забыть всё прочитанное.</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            _names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _company = null;
            _loadedAtUtc = _failedAtUtc = default;
            _dirty = false;
        }
    }
}
