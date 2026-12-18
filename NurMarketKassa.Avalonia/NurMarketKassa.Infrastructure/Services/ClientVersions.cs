using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-12-17 («Ваша касса устарела», ответ Умара 17.12): сервер отдаёт последнюю версию программ — GET api/public/client-versions/ (без входа) и блок capabilities.client_versions.
/// Касса сравнивает свою версию с последней; новее — плашка «Вышла новая версия X» (ClientVersionBanner), продажи не блокируются. Сейчас поле пустое — тогда плашки нет.
/// Форму ответа разбираем терпимо: строка, объект {kassa|desktop|owner|…: "1.18.12"}, {latest: …}, список {app, version}. Если блок уже пришёл с capabilities — отдельного запроса нет.</summary>
public static class ClientVersions
{
    /// <summary>Как часто спрашивать сервер (если ответ capabilities свежее — не спрашиваем вовсе).</summary>
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);

    /// <summary>На сколько прячется плашка по «×».</summary>
    public static readonly TimeSpan DismissFor = TimeSpan.FromHours(24);

    private static readonly object Sync = new();
    private static string? _latest;
    private static DateTime _noteAt = DateTime.MinValue; // когда версию узнали в последний раз (capabilities или отдельный запрос)
    private static DateTime _dismissedUntil;
    private static bool _dismissLoaded;

    /// <summary>Часы (для тестов).</summary>
    public static Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>Своя версия (для тестов можно подменить).</summary>
    public static Func<string> CurrentVersion { get; set; } = () => AppVersionInfo.CurrentVersionLabel;

    /// <summary>Папка файла «скрыто на 24 ч» (для тестов; по умолчанию — данные кассы).</summary>
    internal static string? DirOverride { get; set; }

    /// <summary>Версия или статус «скрыто» изменились — плашка перерисовывается (вызывается из любого потока).</summary>
    public static event Action? Changed;

    /// <summary>Последняя версия по ответу сервера; null — сервер ничего не прислал.</summary>
    public static string? Latest
    {
        get { lock (Sync) return _latest; }
    }

    /// <summary>Какую версию показать в плашке: сервер прислал версию новее своей и плашку не скрывали в последние 24 ч. Иначе null (ничего не показываем).</summary>
    public static string? VersionToShow()
    {
        string? latest;
        lock (Sync)
            latest = _latest;
        if (latest is null || !IsNewer(latest, CurrentVersion()))
            return null;
        return IsDismissed() ? null : latest;
    }

    /// <summary>Кассир нажал «×»: плашка скрыта на сутки (запоминается на диске — перезапуск не возвращает её сразу).</summary>
    public static void Dismiss()
    {
        lock (Sync)
        {
            _dismissedUntil = UtcNow() + DismissFor;
            _dismissLoaded = true;
        }
        try
        {
            var dir = DirOverride ?? AppPaths.KassaLocal;
            Directory.CreateDirectory(dir);
            File.WriteAllText(DismissPath(), _dismissedUntil.ToString("O", CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Плашка «новая версия»: скрытие не записано на диск ({ex.GetType().Name}).", "DEBUG");
        }
        RaiseChanged();
    }

    private static string DismissPath() => Path.Combine(DirOverride ?? AppPaths.KassaLocal, "client-version-dismissed.txt");

    private static bool IsDismissed()
    {
        lock (Sync)
        {
            if (!_dismissLoaded)
            {
                _dismissLoaded = true;
                try
                {
                    if (File.Exists(DismissPath())
                        && DateTime.TryParse(File.ReadAllText(DismissPath()).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var until))
                        _dismissedUntil = until.ToUniversalTime();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { /* нет файла или он битый — плашка не скрыта */ }
            }
            return UtcNow() < _dismissedUntil;
        }
    }

    /// <summary>Из ответа capabilities: блок client_versions. Блока нет (старый сервер) — ничего не меняем и считаем, что отдельный запрос ещё нужен.</summary>
    internal static void NoteCapabilities(JsonElement capabilities)
    {
        try
        {
            if (capabilities.ValueKind != JsonValueKind.Object || !capabilities.TryGetProperty("client_versions", out var block))
                return;
            Set(ParseLatest(block));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Плашка «новая версия»: блок client_versions не разобран ({ex.GetType().Name}).", "DEBUG");
        }
    }

    /// <summary>Спросить сервер (GET api/public/client-versions/), если с capabilities версия не приходила последние 6 ч. Ошибка — тихо, прежнее значение остаётся.</summary>
    public static async Task RefreshAsync(NurMarketApiClient api, CancellationToken ct = default)
    {
        lock (Sync)
            if (UtcNow() - _noteAt < CheckEvery)
                return; // capabilities (или прошлый запрос) уже сказали — второй запрос не нужен
        try
        {
            var data = await api.RequestAsync(HttpMethod.Get, "api/public/client-versions/", null, null, ct, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            Set(ParseLatest(data));
        }
        catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Последняя версия программы не получена: {ex.Message}", "DEBUG");
        }
    }

    private static void Set(string? latest)
    {
        bool changed;
        lock (Sync)
        {
            changed = !string.Equals(_latest, latest, StringComparison.Ordinal);
            _latest = latest;
            _noteAt = UtcNow();
        }
        if (changed)
            RaiseChanged();
    }

    private static void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { PosLogger.Log($"Плашка «новая версия»: обработчик: {ex.Message}", "WARNING"); }
    }

    // ===== разбор =====

    private static string[] KeysForThisApp()
    {
        var platform = OperatingSystem.IsWindows() ? new[] { "windows", "win" }
            : OperatingSystem.IsLinux() ? new[] { "linux" }
            : OperatingSystem.IsAndroid() ? new[] { "android" } : Array.Empty<string>();
        var common = new[] { "kassa", "cashier", "pos", "desktop", "app" };
        return (AppMode.IsOwner ? new[] { "owner" } : Array.Empty<string>()).Concat(platform.Select(p => p)).Concat(common).ToArray();
    }

    /// <summary>Последняя версия для ЭТОЙ программы (касса или программа владельца) из ответа сервера. null — пусто / не наша форма. Формы: "1.18.12";
    /// {"kassa":"1.18.12"} (ключи kassa, desktop, owner, pos…); {"latest":"…"} или {"latest":{…}}; {"client_versions":…}; [{"app":"kassa","version":"…"}]. Мобилку (mobile) не берём.</summary>
    internal static string? ParseLatest(JsonElement el) => ParseLatest(el, KeysForThisApp(), 0);

    /// <summary>То же с явным списком ключей (для тестов).</summary>
    internal static string? ParseLatest(JsonElement el, string[] keys, int depth = 0)
    {
        if (depth > 4)
            return null;
        switch (el.ValueKind)
        {
            case JsonValueKind.String:
            case JsonValueKind.Number:
                return Clean(el.ValueKind == JsonValueKind.String ? el.GetString() : el.GetRawText());
            case JsonValueKind.Object:
                foreach (var wrap in new[] { "client_versions", "latest" })
                    if (el.TryGetProperty(wrap, out var inner) && inner.ValueKind is JsonValueKind.Object or JsonValueKind.String or JsonValueKind.Number or JsonValueKind.Array
                        && ParseLatest(inner, keys, depth + 1) is { } viaWrap)
                        return viaWrap;
                foreach (var key in keys)
                    foreach (var p in el.EnumerateObject())
                        if (string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase) && ParseLatest(p.Value, keys, depth + 1) is { } v)
                            return v;
                // объект вида {version: "1.18.12"} (значение под ключом приложения)
                if (el.TryGetProperty("version", out var ver) && ver.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                    return ParseLatest(ver, keys, depth + 1);
                return null;
            case JsonValueKind.Array:
                foreach (var key in keys)
                    foreach (var item in el.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object))
                    {
                        var name = Prop(item, "app") ?? Prop(item, "name") ?? Prop(item, "client") ?? Prop(item, "key") ?? Prop(item, "platform");
                        if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase)
                            && (item.TryGetProperty("latest", out var l) || item.TryGetProperty("version", out l))
                            && ParseLatest(l, keys, depth + 1) is { } v)
                            return v;
                    }
                return null;
            default:
                return null;
        }
    }

    private static string? Prop(JsonElement item, string name) =>
        item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Строка похожа на версию (есть цифра и нет пробелов): "1.18.12", "v1.18.12". Иначе null.</summary>
    private static string? Clean(string? s)
    {
        s = s?.Trim();
        if (string.IsNullOrEmpty(s) || s.Any(char.IsWhiteSpace) || !char.IsDigit(s.TrimStart('v', 'V').FirstOrDefault()))
            return null;
        return s.TrimStart('v', 'V');
    }

    /// <summary>Числовое сравнение версий: 1.18.9 &lt; 1.18.12; хвост «-beta» / «+сборка» отбрасывается, недостающие части = 0. Не разобралась любая — false (не пугаем плашкой зря).</summary>
    public static bool IsNewer(string? latest, string? current)
    {
        if (!TryParse(latest, out var a) || !TryParse(current, out var b))
            return false;
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length ? a[i] : 0;
            var y = i < b.Length ? b[i] : 0;
            if (x != y)
                return x > y;
        }
        return false;
    }

    private static bool TryParse(string? v, out long[] parts)
    {
        parts = Array.Empty<long>();
        v = v?.Trim().TrimStart('v', 'V');
        if (string.IsNullOrEmpty(v))
            return false;
        var cut = v.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut >= 0)
            v = v[..cut];
        var list = new List<long>();
        foreach (var s in v.Split('.'))
        {
            if (!long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                return false;
            list.Add(n);
        }
        parts = list.ToArray();
        return parts.Length > 0;
    }

    /// <summary>Только для тестов.</summary>
    internal static void ResetForTests(string? dir = null)
    {
        lock (Sync)
        {
            _latest = null;
            _noteAt = DateTime.MinValue;
            _dismissedUntil = default;
            _dismissLoaded = false;
        }
        DirOverride = dir;
        UtcNow = () => DateTime.UtcNow;
        CurrentVersion = () => AppVersionInfo.CurrentVersionLabel;
    }

    /// <summary>Только для тестов: как будто сервер прислал версию.</summary>
    internal static void SetForTests(string? latest) => Set(latest);
}
