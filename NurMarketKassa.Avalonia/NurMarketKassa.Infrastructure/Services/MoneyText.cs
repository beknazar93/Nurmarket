using System.Globalization;

namespace NurMarketKassa.Services;

/// <summary>2026-10-19, редизайн кассы К1 (аудит 19.10, проблема 1: в чеке и оплате «1517.96», а в шапке «12 450,00»):
/// один вид суммы на экране кассы, как в программе владельца — разряды неразрывным пробелом, копейки через запятую:
/// «1 234,50». Только ПОКАЗ: поля ввода, разбор сумм, печать чека и журналы этим не пользуются (там по-прежнему
/// «0.00» в InvariantCulture).</summary>
public static class MoneyText
{
    // Неразрывный пробел (как ru-RU «N2» у владельца): сумма не рвётся переносом между разрядами.
    private static readonly NumberFormatInfo Format = new()
    {
        NumberDecimalSeparator = ",",
        NumberGroupSeparator = " ",
        NumberGroupSizes = [3],
        NegativeSign = "-",
    };

    /// <summary>«1 234,50» — без валюты.</summary>
    // 2026-10-20, живая проверка: -0,0 и суммы в (-0,005; 0) показывались «-0,00» (экран покупателя: «Скидка -0,00»),
    // NaN и бесконечность — «NaN». Ноль — всегда «0,00» без минуса; не число — прочерк «—».
    public static string Amount(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) ? NotANumber : NoNegativeZero(value.ToString("#,0.00", Format));

    /// <summary>«1 234,50» — без валюты.</summary>
    public static string Amount(decimal value) => NoNegativeZero(value.ToString("#,0.00", Format));

    /// <summary>Прочерк вместо суммы, которую нельзя показать (NaN, бесконечность).</summary>
    public const string NotANumber = "—";

    private static string NoNegativeZero(string text) => text == "-0,00" ? "0,00" : text;

    /// <summary>«1 234,50 сом» — с валютой на языке интерфейса.</summary>
    public static string Som(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) ? NotANumber : Amount(value) + " " + Currency;

    /// <summary>2026-11-01 (закупка до 4 знаков): ЦЕНА единицы для показа — минимум 2 знака, больше только если они есть («0,0412», «12,50», «1 000,00»). Итоги и суммы по-прежнему <see cref="Som(double)"/>.</summary>
    public static string PriceSom(double value) => double.IsNaN(value) || double.IsInfinity(value) ? NotANumber : Price(value) + " " + Currency;

    /// <summary>То же без валюты: «0,0412», «12,50».</summary>
    public static string Price(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return NotANumber;
        return NoNegativeZero(Math.Abs(value) < 1e12 ? ((decimal)value).ToString("#,0.00##", Format) : value.ToString("#,0.00", Format));
    }

    /// <summary>«1 234,50 сом» — с валютой на языке интерфейса.</summary>
    public static string Som(decimal value) => Amount(value) + " " + Currency;

    /// <summary>2026-11-06 (Б2-3): сумма из ячейки таблицы (decimal / double / float / int / long) — «1 234,50 сом»; не число — как было (текст), null — пусто.
    /// Один разбор для колонок «Сумма» (CurrencyAmountConverter), чтобы вид не расходился между серверным, офлайн-, долговым и смешанным чеком.</summary>
    public static string SomOf(object? value) => value switch
    {
        decimal m => Som(m),
        double d => Som(d),
        float f => Som((double)f),
        int i => Som((decimal)i),
        long l => Som((decimal)l),
        _ => value?.ToString() ?? "",
    };

    /// <summary>2026-10-20: цена из данных («3500.00 сом», «20.00») — «3 500,00 сом» для показа; не число — как было.
    /// Сами данные (PriceLine и т.п.) не меняются.</summary>
    public static string SomFromText(string? text)
    {
        var raw = (text ?? "").Trim();
        var number = raw.EndsWith(" сом", StringComparison.OrdinalIgnoreCase) ? raw[..^4].Trim() : raw;
        return number.Length > 0 && !number.Contains(',')
               && decimal.TryParse(number, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? Som(value)
            : raw;
    }

    /// <summary>2026-11-12 (Д-5): вес/количество для показа — запятая вместо точки, без разрядов: «1,25», «0,00», «10». <paramref name="format"/> — .NET-формат числа
    /// (по умолчанию «0.###»: до трёх знаков, целое без запятой; «0.00» — всегда два знака). Только ПОКАЗ и поля ввода, разбор (Replace(',', '.')) — как раньше.</summary>
    public static string Weight(double value, string format = "0.###") =>
        double.IsNaN(value) || double.IsInfinity(value) ? NotANumber : value.ToString(format, Format);

    public static string Weight(decimal value, string format = "0.###") => value.ToString(format, Format);

    /// <summary>2026-11-13 (Д-5, решение координатора): ОДНА функция показа количества (шт, кг, л) вместо шести копий FormatQty в диалогах,
    /// писавших точку (InvariantCulture): целое — без дробной части («3»), дробное — до трёх знаков с запятой («1,25»). Только показ и
    /// заполнение полей ввода (их разбор принимает запятую); в запросы серверу — прежний инвариантный формат.</summary>
    public static string Qty(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) ? NotANumber : Weight(Math.Abs(value - Math.Round(value)) < 1e-6 ? Math.Round(value) : value);

    public static string Qty(decimal value) => Qty((double)value);

    /// <summary>2026-12-05: счётчик (товаров, позиций) для плиток — целое с разрядами: «15 517».</summary>
    public static string Count(long value) => value.ToString("#,0", Format);

    public static string Currency => Tr.T("сом", "сом", "som", "som", "so'm");
}
