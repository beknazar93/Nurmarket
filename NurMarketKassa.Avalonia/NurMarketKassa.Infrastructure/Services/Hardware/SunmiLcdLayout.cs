namespace NurMarketKassa.Services.Hardware;

/// <summary>Результат подбора одной строки маленького экрана Sunmi: что рисовать и каким размером шрифта.</summary>
public readonly record struct SunmiLcdRowLayout(string Left, string Right, float TextSize, bool Truncated);

/// <summary>2026-12-12, жалоба владельца с настоящего Sunmi T2 Mini («Добро пожаловат» вместо «Добро пожаловать»): подбор размера шрифта под ширину ряда
/// 128×40 — чистая логика без Android (тестируется). Раньше буквы сжимались по ширине только до 60 %, а потом левый текст просто резался без «…»
/// и без запаса по краям. Теперь: сначала подбирается самый крупный размер, при котором слева и справа всё помещается целиком; обрезка — только крайний случай
/// (самый мелкий размер всё равно не помещается), с «…», и сумма справа не режется, пока она одна помещается.
/// <paramref name="measure"/> — ширина текста (точки) при заданном размере шрифта; в Android это Paint.MeasureText.</summary>
public static class SunmiLcdLayout
{
    public const float MaxSize = 16f;
    public const float MinSize = 10f;
    public const float Step = 1f;
    /// <summary>Промежуток между подписью слева и суммой справа, точек.</summary>
    public const float Gap = 4f;
    public const string Ellipsis = "…";

    public static SunmiLcdRowLayout Fit(SunmiLcdRow row, float usableWidth, Func<string, float, float> measure,
        float maxSize = MaxSize, float minSize = MinSize)
    {
        var left = row.Left ?? "";
        var right = row.Right ?? "";
        if (usableWidth <= 0 || (left.Length == 0 && right.Length == 0))
            return new SunmiLcdRowLayout(left, right, maxSize, false);

        float Need(float size)
        {
            var l = left.Length == 0 ? 0f : measure(left, size);
            var r = right.Length == 0 ? 0f : measure(right, size);
            return l + r + (left.Length > 0 && right.Length > 0 ? Gap : 0f);
        }

        for (var size = maxSize; size >= minSize - 0.001f; size -= Step)
            if (Need(size) <= usableWidth)
                return new SunmiLcdRowLayout(left, right, size, false);

        // Крайний случай: даже самым мелким шрифтом не помещается — режем с «…».
        var small = minSize;
        if (right.Length > 0 && measure(right, small) > usableWidth)
            return new SunmiLcdRowLayout("", CutEnd(right, usableWidth, small, measure), small, true); // одна сумма длиннее экрана — слева ничего не оставляем

        var budget = usableWidth - (right.Length == 0 ? 0f : measure(right, small) + Gap);
        if (measure(Ellipsis, small) > budget)
            return new SunmiLcdRowLayout("", right, small, left.Length > 0); // на подпись места нет вовсе — остаётся одна сумма
        return new SunmiLcdRowLayout(CutEnd(left, budget, small, measure), right, small, true);
    }

    /// <summary>Укорачивает текст справа до <paramref name="budget"/> и добавляет «…» (пробелы перед ним убираются).</summary>
    public static string CutEnd(string text, float budget, float size, Func<string, float, float> measure)
    {
        if (measure(text, size) <= budget)
            return text;
        var cut = text;
        while (cut.Length > 1)
        {
            cut = cut[..^1].TrimEnd();
            if (cut.Length > 0 && measure(cut + Ellipsis, size) <= budget)
                return cut + Ellipsis;
        }
        return Ellipsis;
    }
}
