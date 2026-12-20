using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NurMarketKassa.Services;

/// <summary>2026-12-19 (аудит программы владельца, п. 1): деньги «Сводки» — decimal на всём пути
/// «ответ сервера → сумма с продажами касс по локальной сети → экран». Раньше везде был double, и сложение
/// 0,1+0,2 или больших сумм давало «хвосты» (0,30000000000000004). Формат и округление на экране не менялись.</summary>
public static class OwnerJsonMoney
{
    /// <summary>Число из свойства объекта ответа сервера (число или строка); нет поля — 0.</summary>
    public static decimal Num(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v))
            return 0m;
        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetDecimal(out var m) => m,
            JsonValueKind.Number => FromDouble(v.GetDouble()),
            JsonValueKind.String when decimal.TryParse(v.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) => d,
            _ => 0m,
        };
    }

    /// <summary>То же для узла JsonNode (сводка, к которой подмешиваются продажи касс).</summary>
    public static decimal NodeNum(JsonNode? node)
    {
        if (node is not JsonValue v)
            return 0m;
        if (v.TryGetValue<decimal>(out var m))
            return m;
        if (v.TryGetValue<double>(out var d))
            return FromDouble(d);
        return v.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var p) ? p : 0m;
    }

    /// <summary>Сумма продажи кассы (в локальной сети она хранится как double) — в деньги сразу: округление до 15 значащих
    /// цифр убирает «хвост» 0,30000000000000004. Число вне диапазона decimal (не бывает для денег) даёт 0, а не исключение.</summary>
    public static decimal FromDouble(double value) =>
        double.IsNaN(value) || Math.Abs(value) > 7.9e27 ? 0m : (decimal)value;
}
