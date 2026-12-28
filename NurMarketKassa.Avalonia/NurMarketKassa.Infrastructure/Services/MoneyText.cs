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

    /// <summary>2026-12-20: «1 235 сом» — целые сомы без копеек (как в Сводке владельца) для узких мест экрана, где «,00» только занимает место; точная сумма — в чеках и отчётах.</summary>
    public static string SomWhole(decimal value) => Whole(value) + " " + Currency;

    /// <summary>2026-12-24 (аудит владельца №11, п. 2): «1 235» — целые сомы без валюты. ОДНО правило округления (от нуля: 1 234,50 → 1 235) для «Сводки»,
    /// «Итогов периода», утреннего отчёта и «Долгов» — раньше «Сводка» округляла к чётному (1 234) и расходилась на 1 сом.</summary>
    public static string Whole(decimal value)
    {
        var r = Math.Round(value, MidpointRounding.AwayFromZero);
        return (r == 0 ? 0m : r).ToString("#,0", Format);
    }

    /// <summary>2026-12-24 (аудит владельца №11, п. 2): сумма без «,00» у целых — «414 634» и «414 634,07» (подписи «Сводки»); копейки — от нуля, как у остальных сумм.</summary>
    public static string AmountTrim(decimal value)
    {
        var cents = Math.Round(value, 2, MidpointRounding.AwayFromZero);
        return cents == Math.Round(cents) ? Whole(cents) : Amount(cents);
    }

    /// <summary>2026-12-23 (аудит владельца №5, дизайн): то же для double — вместо «{x:N0} сом» в культуре Windows; не число — «—».</summary>
    public static string SomWhole(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(value) > 7.9e27 ? NotANumber : SomWhole((decimal)value);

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

    /// <summary>2026-12-28 (живая проверка, сезонность): короткая сумма для узких столбиков — до миллиона «102 378», дальше «102,4 млн».</summary>
    public static string Compact(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) ? NotANumber
        : Math.Abs(value) < 1_000_000 ? Count((long)Math.Round(value))
        : (Math.Round(value / 1_000_000, 1)).ToString("#,0.#", Format) + "\u00A0" + Tr.T("млн", "млн", "M", "mn", "mln");

    public static string Currency => Tr.T("сом", "сом", "som", "som", "so'm");

    /// <summary>2026-12-24 (аудит владельца №12, п. 10): доля в процентах по правилу языка — «12 %» (неразрывный пробел), в английском «12%», в турецком «%12»;
    /// число — с запятой интерфейса, округление «от нуля». Было «{x:N0}%» в культуре Windows.</summary>
    public static string Percent(decimal value, int decimals = 0)
    {
        var r = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
        var n = (r == 0 ? 0m : r).ToString(decimals > 0 ? "0." + new string('0', decimals) : "0", Format);
        return Tr.T(n + "\u00A0%", n + "\u00A0%", n + "%", "%" + n, n + "\u00A0%");
    }
}
