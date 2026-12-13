using System.Text.RegularExpressions;

namespace NurMarketKassa.Services.Hardware;

/// <summary>Вид кассового Android-аппарата по производителю и модели.</summary>
public enum PosTerminalKind
{
    /// <summary>Не известен: решает размер экрана.</summary>
    Unknown,
    /// <summary>Настольный терминал (Sunmi T1/T2/T2s/T2 mini/D1/D2/D3/K1/K2, iMin D-серия, Falcon): лента 80 мм, каталог и чек рядом, малый экран покупателя.</summary>
    Desktop,
    /// <summary>Ручной аппарат (Sunmi V1/V2/V3/P1/P2/L2/M2, iMin Swift/Swan): лента 58 мм, каталог и чек вкладками.</summary>
    Handheld,
}

/// <summary>2026-12-10 (аудит Android-кассы, п. 3.1): Sunmi T2 Mini (11,6") определялся как «планшет» — порог диагонали 11,0", а Xdpi/Ydpi у недорогих
/// терминалов часто неверны: встроенный принтер получал ленту 58 мм вместо 80, а малый экран покупателя не включался сам. Теперь настольные терминалы и
/// ручные аппараты распознаются по производителю и модели (чистая функция, тесты), размер экрана — только для неизвестных моделей.</summary>
public static class PosTerminalPolicy
{
    // Sunmi: первая буква модели — серия. T/D/K — настольные (T1, T1mini, T2, T2s, T2mini, T2lite, T3, T5, D1, D2, D2s, D3 Pro, K1, K2, K2mini);
    // V/P/L/M — ручные и мобильные (V1s, V2, V2_PRO, V2s, V3, P1, P2, P2 Lite, P2 Pro, L2, L2s, M2, M2 MAX).
    private static readonly Regex SunmiDesktop = new(@"^(t|d|k)\d", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SunmiHandheld = new(@"^(v|p|l|m)\d", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // iMin: D1/D2/D3/D4 (D4-503 …) и Falcon — настольные; Swift, Swan, M2 — ручные.
    private static readonly Regex IminDesktop = new(@"^(d\d|falcon)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex IminHandheld = new(@"^(swift|swan|m\d)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string Normalize(string? value) =>
        (value ?? "").Trim().Replace(" ", "").Replace("-", "").Replace("_", "");

    public static PosTerminalKind Classify(string? manufacturer, string? model)
    {
        var maker = (manufacturer ?? "").Trim();
        var name = Normalize(model);
        if (name.Length == 0)
            return PosTerminalKind.Unknown;
        // «SUNMI T2mini», «Sunmi_T2» — часть производителя иногда лежит и в модели.
        if (name.StartsWith("sunmi", StringComparison.OrdinalIgnoreCase))
            name = name[5..];
        if (maker.Contains("sunmi", StringComparison.OrdinalIgnoreCase))
        {
            if (SunmiDesktop.IsMatch(name)) return PosTerminalKind.Desktop;
            if (SunmiHandheld.IsMatch(name)) return PosTerminalKind.Handheld;
        }
        else if (maker.Contains("imin", StringComparison.OrdinalIgnoreCase))
        {
            if (IminDesktop.IsMatch(name)) return PosTerminalKind.Desktop;
            if (IminHandheld.IsMatch(name)) return PosTerminalKind.Handheld;
        }
        return PosTerminalKind.Unknown;
    }

    /// <summary>Телефон/планшет ли аппарат. <paramref name="sizeSaysHandheld"/> — вывод по размеру экрана; известная модель его перекрывает.</summary>
    public static bool IsHandheld(string? manufacturer, string? model, bool sizeSaysHandheld) => Classify(manufacturer, model) switch
    {
        PosTerminalKind.Desktop => false,
        PosTerminalKind.Handheld => true,
        _ => sizeSaysHandheld,
    };
}
