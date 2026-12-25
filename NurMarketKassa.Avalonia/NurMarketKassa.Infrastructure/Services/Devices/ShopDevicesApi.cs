using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NurMarketKassa.Services.Devices;

/// <summary>2026-12-25 (ответ бэкенда #0027a): одна касса (устройство) из GET api/users/company/devices/. Время — как прислал сервер (UTC); статус «на связи» — с сервера (online).</summary>
public sealed record ShopDevice(string Key, string Kind, string Name, string AppVersion, string? CashboxId, string CashboxName, string User, DateTimeOffset? LastSeenAt, bool Online);

public enum ShopDevicesStatus { Ok, Unsupported, Forbidden, Failed }

public sealed record ShopDevicesResult(ShopDevicesStatus Status, IReadOnlyList<ShopDevice> Devices)
{
    public static ShopDevicesResult Of(ShopDevicesStatus status) => new(status, Array.Empty<ShopDevice>());
}

/// <summary>2026-12-25 (владелец: «да делай список касс и heartbeat»): список касс магазина для программы владельца — GET company/devices/ (владелец и админ),
/// «Забыть устройство» — DELETE company/devices/{device_key}/ (только владелец). Признака в capabilities нет: 404 — «сервер пока не поддерживает».
/// Полей pending_sales/last_sync_at/platform сервер пока не хранит — не разбираем и не показываем.</summary>
public static class ShopDevicesApi
{
    public const string ListPath = "api/users/company/devices/";
    private static readonly Regex VersionHead = new(@"^\s*v?(\d+(?:\.\d+){0,3})", RegexOptions.Compiled);

    public static async Task<ShopDevicesResult> LoadAsync(NurMarketApiClient api, CancellationToken ct = default)
    {
        try
        {
            var body = await api.RequestAsync(HttpMethod.Get, ListPath, null, null, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            return new ShopDevicesResult(ShopDevicesStatus.Ok, Sort(Parse(body)));
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 405 or 501)
        {
            PosLogger.Log("«Кассы магазина»: у сервера нет company/devices/ (404) — показана заглушка.", "SYNC");
            return ShopDevicesResult.Of(ShopDevicesStatus.Unsupported);
        }
        catch (ApiException ex) when (ex.StatusCode == 403)
        {
            return ShopDevicesResult.Of(ShopDevicesStatus.Forbidden);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"«Кассы магазина»: список не загружен ({(ex as ApiException)?.StatusCode?.ToString() ?? ex.GetType().Name}).", "WARNING");
            return ShopDevicesResult.Of(ShopDevicesStatus.Failed);
        }
    }

    /// <summary>Забыть устройство. true — убрано (или его уже нет: 404); false — сервер отказал или нет связи.</summary>
    public static async Task<bool> ForgetAsync(NurMarketApiClient api, string deviceKey, CancellationToken ct = default)
    {
        try
        {
            await api.RequestAsync(HttpMethod.Delete, ListPath + Uri.EscapeDataString(deviceKey) + "/", null, null, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            PosLogger.Log("«Кассы магазина»: устройство забыто.", "SYNC");
            return true;
        }
        catch (ApiException ex) when (ex.StatusCode == 404)
        {
            return true;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"«Кассы магазина»: устройство не забыто ({(ex as ApiException)?.StatusCode?.ToString() ?? ex.GetType().Name}).", "WARNING");
            return false;
        }
    }

    /// <summary>results[] (страница DRF) или сам массив. Строки без device_key пропускаются.</summary>
    public static List<ShopDevice> Parse(JsonElement body)
    {
        var rows = body;
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("results", out var results))
            rows = results;
        var list = new List<ShopDevice>();
        if (rows.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || Text(row, "device_key") is not { Length: > 0 } key)
                continue;
            DateTimeOffset? seen = DateTimeOffset.TryParse(Text(row, "last_seen_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
            var online = row.TryGetProperty("online", out var o) && o.ValueKind == JsonValueKind.True;
            var cashboxId = Text(row, "cashbox");
            list.Add(new ShopDevice(key, Text(row, "kind"), Text(row, "name"), Text(row, "app_version"),
                cashboxId.Length > 0 ? cashboxId : null, Text(row, "cashbox_name"), UserName(row), seen, online));
        }
        return list;
    }

    /// <summary>Сначала те, что на связи, потом по последней связи (свежие выше), потом по имени.</summary>
    public static List<ShopDevice> Sort(IEnumerable<ShopDevice> devices) =>
        devices.OrderByDescending(d => d.Online)
            .ThenByDescending(d => d.LastSeenAt ?? DateTimeOffset.MinValue)
            .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>user — строка, число (id) или объект (full_name / first_name + last_name / email).</summary>
    private static string UserName(JsonElement row)
    {
        if (!row.TryGetProperty("user", out var u))
            return "";
        if (u.ValueKind == JsonValueKind.Object)
        {
            foreach (var k in new[] { "full_name", "display_name", "name" })
                if (Text(u, k) is { Length: > 0 } n)
                    return n;
            var fl = (Text(u, "first_name") + " " + Text(u, "last_name")).Trim();
            return fl.Length > 0 ? fl : Text(u, "email");
        }
        return u.ValueKind switch
        {
            JsonValueKind.String => (u.GetString() ?? "").Trim(),
            JsonValueKind.Number => u.GetRawText(),
            _ => "",
        };
    }

    private static string Text(JsonElement row, string key) =>
        !row.TryGetProperty(key, out var v) ? ""
        : v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim()
        : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "";

    /// <summary>Версия кассы ниже версии этой программы — «устарела, обновите». Непонятную или пустую версию устаревшей не считаем.</summary>
    public static bool IsOutdated(string? deviceVersion, string? currentVersion)
    {
        if (TryVersion(deviceVersion) is not { } device || TryVersion(currentVersion) is not { } current)
            return false;
        return device < current;
    }

    /// <summary>2026-12-26 (аудит владельца, плитка «Кассы»): касса «на связи за последние 7 дней» (по часам сервера) — только такие
    /// участвуют в сравнении версий. Давно выключенная старая касса не должна держать плитку красной.</summary>
    public static readonly TimeSpan RecentWindow = TimeSpan.FromDays(7);

    public static bool IsRecent(ShopDevice d, DateTimeOffset serverNow) =>
        d.Online || (d.LastSeenAt is { } seen && serverNow - seen <= RecentWindow);

    /// <summary>2026-12-26 (аудит владельца: версия касс сравнивалась с версией программы владельца — на тестовом канале владельца
    /// все кассы клиента выглядели «устаревшими»): ключи касс, у которых версия ниже самой новой среди касс того же типа (Kind),
    /// бывших на связи за 7 дней. Непонятная или пустая версия устаревшей не считается.</summary>
    public static HashSet<string> OutdatedKeys(IEnumerable<ShopDevice> devices, DateTimeOffset serverNow)
    {
        var recent = devices.Where(d => IsRecent(d, serverNow)).ToList();
        var latest = recent.GroupBy(d => KindKey(d.Kind))
            .ToDictionary(g => g.Key, g => g.Select(d => TryVersion(d.AppVersion)).Where(v => v is not null).Max());
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in recent)
        {
            if (TryVersion(d.AppVersion) is { } v && latest.TryGetValue(KindKey(d.Kind), out var max) && max is not null && v < max)
                keys.Add(d.Key);
        }
        return keys;
    }

    private static string KindKey(string? kind) => (kind ?? "").Trim().ToLowerInvariant();

    private static Version? TryVersion(string? text)
    {
        var m = VersionHead.Match(text ?? "");
        if (!m.Success)
            return null;
        var parts = m.Groups[1].Value.Split('.').ToList();
        while (parts.Count < 4)
            parts.Add("0");
        return Version.TryParse(string.Join('.', parts), out var v) ? v : null;
    }

    /// <summary>«На связи» (online с сервера) или «Связь была N мин/ч/дн назад» — от часов сервера (<paramref name="serverNow"/>), не ПК.</summary>
    public static string StatusText(ShopDevice d, DateTimeOffset serverNow)
    {
        if (d.Online)
            return Tr.T("На связи", "Байланышта", "Online", "Çevrimiçi", "Aloqada");
        if (d.LastSeenAt is not { } seen)
            return Tr.T("Связи ещё не было", "Байланыш али болгон эмес", "Never connected", "Henüz bağlanmadı", "Hali aloqa bo'lmagan");
        var ago = serverNow - seen;
        if (ago < TimeSpan.FromMinutes(1))
            ago = TimeSpan.FromMinutes(1); // сервер говорит «не на связи», а часы почти совпадают — «1 мин назад», не «0»
        if (ago < TimeSpan.FromHours(1))
        {
            var n = (int)ago.TotalMinutes;
            return Tr.T($"Связь была {n} мин назад", $"Байланыш {n} мүн мурун болгон", $"Last seen {n} min ago", $"Son bağlantı {n} dk önce", $"Oxirgi aloqa {n} daqiqa oldin");
        }
        if (ago < TimeSpan.FromDays(1))
        {
            var n = (int)ago.TotalHours;
            return Tr.T($"Связь была {n} ч назад", $"Байланыш {n} саат мурун болгон", $"Last seen {n} h ago", $"Son bağlantı {n} sa önce", $"Oxirgi aloqa {n} soat oldin");
        }
        var days = (int)ago.TotalDays;
        return Tr.T($"Связь была {days} дн назад", $"Байланыш {days} күн мурун болгон", $"Last seen {days} d ago", $"Son bağlantı {days} gün önce", $"Oxirgi aloqa {days} kun oldin");
    }
}
