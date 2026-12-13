using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NurMarketKassa.Services;

/// <summary>2026-12-10: статус клиента по посещаемости (просьба владельца к скидочным купонам): любитель / постоянник / VIP.</summary>
public enum VisitLevel
{
    /// <summary>Чеков за период нет — статуса нет.</summary>
    None = 0,
    Casual = 1,
    Regular = 2,
    Vip = 3,
}

/// <summary>2026-12-10: пороги и ручные отметки статусов клиентов. Хранится в общих настройках компании (<see cref="UserPreferences.ClientVisitStatusJson"/>, ключ
/// <see cref="CloudKey"/>, ≤ 16 КБ), как отметки «прораб» (<see cref="ClientPriceGroups"/>). Статус считает касса сама: число чеков клиента за
/// <see cref="VisitStatusSettings.Days"/> дней (по умолчанию 90) — 1–3 любитель, 4–11 постоянник, 12 и больше VIP (пороги меняются). Ручная отметка владельца
/// перекрывает расчёт. Сервер посещаемость пока не считает (ТЗ Умару — «clients/{id}/stats»).</summary>
public static class ClientVisitStatus
{
    public const string CloudKey = "ClientVisitStatusJson";
    public const int MaxJsonBytes = 16 * 1024;

    public static string Key(VisitLevel level) => level switch
    {
        VisitLevel.Casual => "casual",
        VisitLevel.Regular => "regular",
        VisitLevel.Vip => "vip",
        _ => "",
    };

    public static VisitLevel FromKey(string? key) => (key ?? "").Trim().ToLowerInvariant() switch
    {
        "casual" => VisitLevel.Casual,
        "regular" => VisitLevel.Regular,
        "vip" => VisitLevel.Vip,
        _ => VisitLevel.None,
    };

    /// <summary>Название статуса на языке интерфейса; у «нет статуса» — пустая строка.</summary>
    public static string Name(VisitLevel level) => level switch
    {
        VisitLevel.Casual => Tr.T("Любитель", "Кээде келүүчү", "Casual", "Ara sıra gelen", "Ba'zan keluvchi"),
        VisitLevel.Regular => Tr.T("Постоянник", "Туруктуу кардар", "Regular", "Düzenli müşteri", "Doimiy mijoz"),
        VisitLevel.Vip => "VIP",
        _ => "",
    };

    /// <summary>Расчёт по числу чеков за период.</summary>
    public static VisitLevel Auto(int receipts, VisitStatusSettings settings)
    {
        if (receipts >= settings.VipMin)
            return VisitLevel.Vip;
        if (receipts >= settings.RegularMin)
            return VisitLevel.Regular;
        if (receipts >= settings.CasualMin && receipts > 0)
            return VisitLevel.Casual;
        return VisitLevel.None;
    }

    /// <summary>Итоговый статус: ручная отметка (если есть) перекрывает расчёт.</summary>
    public static VisitLevel Resolve(string? clientId, int receipts, VisitStatusSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(clientId) && settings.Manual.TryGetValue(clientId.Trim(), out var manual) && manual != VisitLevel.None)
            return manual;
        return Auto(receipts, settings);
    }

    public static VisitStatusSettings Parse(string? json)
    {
        var s = new VisitStatusSettings();
        if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > MaxJsonBytes)
            return s;
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root)
                return s;
            if (root["t"] is JsonArray { Count: 3 } t
                && t[0] is JsonValue a && a.TryGetValue<int>(out var casual)
                && t[1] is JsonValue b && b.TryGetValue<int>(out var regular)
                && t[2] is JsonValue c && c.TryGetValue<int>(out var vip))
            {
                // пороги должны идти по возрастанию, иначе остаются умолчания
                if (casual >= 1 && regular > casual && vip > regular && vip <= 10000)
                    s = s with { CasualMin = casual, RegularMin = regular, VipMin = vip };
            }
            if (root["d"] is JsonValue d && d.TryGetValue<int>(out var days) && days is >= 7 and <= 730)
                s = s with { Days = days };
            if (root["m"] is JsonObject m)
                foreach (var (id, node) in m)
                    if (!string.IsNullOrWhiteSpace(id) && id.Length <= 64 && node is JsonValue v && v.TryGetValue<string>(out var key) && FromKey(key) != VisitLevel.None)
                        s.Manual[id.Trim()] = FromKey(key);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return new VisitStatusSettings();
        }
        return s;
    }

    public static string Serialize(VisitStatusSettings s)
    {
        var root = new JsonObject
        {
            ["v"] = 1,
            ["t"] = new JsonArray(s.CasualMin, s.RegularMin, s.VipMin),
            ["d"] = s.Days,
        };
        var m = new JsonObject();
        foreach (var (id, level) in s.Manual.OrderBy(p => p.Key, StringComparer.Ordinal))
            m[id] = Key(level);
        root["m"] = m;
        return root.ToJsonString();
    }

    public static VisitStatusSettings Current => Parse(UserPreferences.Instance.ClientVisitStatusJson);

    /// <summary>Сохранить настройки в общие настройки компании. false — не поместилось в лимит (ничего не записано).</summary>
    public static bool Save(VisitStatusSettings s)
    {
        var text = Serialize(s);
        if (Encoding.UTF8.GetByteCount(text) > MaxJsonBytes)
            return false;
        var prefs = UserPreferences.Instance;
        prefs.ClientVisitStatusJson = text;
        prefs.SaveToDisk();
        return true;
    }

    /// <summary>Поставить ручную отметку клиенту (<see cref="VisitLevel.None"/> — снять, вернуть расчёт). false — не поместилось в лимит.</summary>
    public static bool SetManual(string? clientId, VisitLevel level)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return false;
        var s = Current;
        var id = clientId.Trim();
        if (level == VisitLevel.None)
        {
            if (!s.Manual.Remove(id))
                return true;
        }
        else
            s.Manual[id] = level;
        return Save(s);
    }
}

/// <summary>Пороги и ручные отметки. <see cref="Days"/> — окно подсчёта чеков в днях.</summary>
public sealed record VisitStatusSettings
{
    public int CasualMin { get; init; } = 1;
    public int RegularMin { get; init; } = 4;
    public int VipMin { get; init; } = 12;
    public int Days { get; init; } = 90;
    public Dictionary<string, VisitLevel> Manual { get; init; } = new(StringComparer.Ordinal);
}
