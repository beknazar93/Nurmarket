using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NurMarketKassa.Services;

/// <summary>2026-12-19 (аудит программы владельца, п. 1): деньги «Сводки» — decimal на всём пути
/// «ответ сервера → сумма с продажами касс по локальной сети → экран». Раньше везде был double, и сложение
/// 0,1+0,2 или больших сумм давало «хвосты» (0,30000000000000004). Формат и округление на экране не менялись.</summary>
public static class OwnerJsonMoney
{
    /// <summary>2026-12-22 (повторный аудит 22.12): число строкой — инвариантно (точка), знак и пробелы по краям; без разделителя тысяч, валюты и скобок (NumberStyles.Any их пропускал).</summary>
    /// 2026-12-24 (аудит владельца №11, п. 7): ОДИН разборщик денег владельца — сюда же ведут ProfitReport.NumM, «Сверка», «По категориям», ABC и «Долги»;
    /// экспонента («1E+3») разрешена, как было у них (NumberStyles.Float), запятая и разделитель тысяч — нет.
    internal const NumberStyles MoneyStyle = (NumberStyles.Number & ~NumberStyles.AllowThousands) | NumberStyles.AllowExponent;

    /// <summary>Число из свойства объекта ответа сервера (число или строка); нет поля — 0.</summary>
    public static decimal Num(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v))
            return 0m;
        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetDecimal(out var m) => m,
            JsonValueKind.Number => FromDouble(v.GetDouble()),
            JsonValueKind.String when decimal.TryParse(v.GetString(), MoneyStyle, CultureInfo.InvariantCulture, out var d) => d, // 2026-12-22 (аудит 22.12): не Any — «1,500» не должно стать 1500 или 1,50
            _ => 0m,
        };
    }

    /// <summary>2026-12-22 (аудит программы владельца 22.12, п. 4 топа): число или null — поля нет, оно null или не число. Для прибыли: сервер без права на закупку
    /// присылает null, а <see cref="Num"/> превращал его в «0 сом» (Сводка), тогда как Финансы и Продажи считали «неизвестно».</summary>
    public static decimal? NumOrNull(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v))
            return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetDecimal(out var m) => m,
            JsonValueKind.Number => FromDouble(v.GetDouble()),
            JsonValueKind.String when decimal.TryParse(v.GetString(), MoneyStyle, CultureInfo.InvariantCulture, out var d) => d,
            _ => null,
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
        return v.TryGetValue<string>(out var s) && decimal.TryParse(s, MoneyStyle, CultureInfo.InvariantCulture, out var p) ? p : 0m; // 2026-12-22: не Any
    }

    /// <summary>2026-12-20: выручка «сегодня» из карточек отчёта — только когда выбранный период ровно один сегодняшний день и карточка выручки есть и больше нуля; иначе null (ничего не выдумываем).</summary>
    public static decimal? TodayRevenueFromCards(JsonElement report, DateTime from, DateTime to, DateTime today)
    {
        if (from.Date != today.Date || to.Date != today.Date)
            return null;
        if (report.ValueKind != JsonValueKind.Object || !report.TryGetProperty("cards", out var cards) || cards.ValueKind != JsonValueKind.Object || !cards.TryGetProperty("revenue", out _))
            return null;
        var revenue = Num(cards, "revenue");
        return revenue > 0m ? revenue : null;
    }

    /// <summary>2026-12-20: столбец «сегодня» на графике «Выручка по дням»: в данных графика сегодняшнего дня нет (или 0), а итог за сегодня известен — дорисовываем его из итога.
    /// Есть своё значение больше нуля — не трогаем; итога нет — не трогаем.</summary>
    public static void FillTodayBar(IDictionary<DateTime, decimal> byDay, decimal? todayRevenue, DateTime today)
    {
        if (todayRevenue is not > 0m)
            return;
        if (byDay.TryGetValue(today.Date, out var existing) && existing > 0m)
            return;
        byDay[today.Date] = todayRevenue.Value;
    }

    /// <summary>Сумма продажи кассы (в локальной сети она хранится как double) — в деньги сразу: округление до 15 значащих
    /// цифр убирает «хвост» 0,30000000000000004. Число вне диапазона decimal (не бывает для денег) даёт 0, а не исключение.</summary>
    public static decimal FromDouble(double value) =>
        double.IsNaN(value) || Math.Abs(value) > 7.9e27 ? 0m : (decimal)value;
}
