namespace NurMarketKassa.Services;

/// <summary>2026-11-28 (фото владельца: название ценника обрезано, «Артикул» срезан нижним краем этикетки): одно правило подбора текста этикетки для всех
/// рисовальщиков — GDI+ (печать и предпросмотр Windows), Skia (Linux/Android, PDF) и Avalonia (предпросмотр Linux/Android). Каждый передаёт свои замеры,
/// поэтому решение одинаковое, а цифры — того шрифта, которым он рисует.
/// Автоподбор: как раньше — одна строка, кегль от наибольшего вниз; но если строка ужалась сильно (длинное название), текст переносится на 2–3 строки
/// крупнее, а не уходит в «…» мелким кеглем. Ручной размер: перенос по ширине; не помещается в блок — кегль уменьшается (раньше текст обрезался рамкой).</summary>
public static class LabelTextFit
{
    /// <summary>Нижний предел автоподбора (как раньше, 6 пт).</summary>
    public const float MinAutoPt = 6f;

    /// <summary>Нижний предел уменьшения ручного размера, когда текст не помещается в блок.</summary>
    public const float MinManualPt = 4f;

    /// <summary>Перенос выбирается, если с ним кегль крупнее одной строки хотя бы в столько раз.</summary>
    public const float WrapGain = 1.2f;

    /// <summary>Итог подбора: кегль (пункты), переносить ли по словам, сколько строк самое большее (0 — сколько получится).</summary>
    public readonly record struct Fit(float SizePt, bool Wrap, int MaxLines);

    /// <summary>Замеры рисовальщика при кегле s: ширина строки без переноса, высота строки, перенос по ширине блока (число строк и ширина самого длинного слова).</summary>
    public interface IMeasure
    {
        float LineWidth(float sizePt);
        float LineHeight(float sizePt);
        (int Lines, float LongestWord) Wrap(float sizePt, float maxWidth);
    }

    /// <summary>Автоподбор. <paramref name="maxAutoPt"/> — наибольший кегль (как раньше: 0,72 высоты блока, не больше 40), <paramref name="w"/> × <paramref name="h"/> — блок.
    /// <paramref name="maxHeight"/> — сколько места по высоте есть до края этикетки (одна строка не должна уйти за край).</summary>
    public static Fit Auto(float maxAutoPt, float w, float h, float maxHeight, IMeasure m)
    {
        var top = Math.Max(maxAutoPt, MinAutoPt);
        // Одна строка — как раньше: от наибольшего кегля вниз по 1 пт до 6 пт.
        var s1 = top;
        while (s1 > MinAutoPt && m.LineWidth(s1) > w)
            s1 -= 1f;
        // Строка не должна уходить за край этикетки (блок у нижнего края): уменьшаем, пока высота строки не поместится.
        while (s1 > MinAutoPt && m.LineHeight(s1) > maxHeight + 0.5f)
            s1 -= 1f;
        var fits1 = m.LineWidth(s1) <= w + 0.5f;
        if (fits1 && s1 * WrapGain >= top)
            return new Fit(s1, false, 1); // обычный случай — вид прежний

        // Перенос: наибольший кегль, при котором 2+ строки помещаются в высоту блока и ни одно слово не шире блока.
        var lh1 = Math.Max(m.LineHeight(1f), 0.01f);
        var hh = Math.Min(h, maxHeight);
        var start = Math.Min(top, hh / (2f * lh1));
        for (var s = (float)Math.Floor(start * 2f) / 2f; s >= MinAutoPt; s -= 0.5f)
        {
            var (lines, longest) = m.Wrap(s, w);
            if (lines >= 2 && longest <= w + 0.5f && lines * m.LineHeight(s) <= hh + 0.5f)
            {
                if (!fits1 || s >= s1 * WrapGain)
                    return new Fit(s, true, lines);
                break;
            }
        }
        if (fits1)
            return new Fit(s1, false, 1);
        // Ничего не помещается даже в 6 пт (очень длинное название на маленькой этикетке): строки 6 пт, сколько влезает по высоте, на последней «…».
        var maxLines = Math.Max(1, (int)Math.Floor((hh + 0.5f) / Math.Max(m.LineHeight(MinAutoPt), 0.01f)));
        return new Fit(MinAutoPt, maxLines > 1, maxLines);
    }

    /// <summary>Ручной размер: перенос по ширине блока; если строки не помещаются по высоте (или слово шире блока) — кегль уменьшается до <see cref="MinManualPt"/>.</summary>
    public static Fit Manual(float sizePt, float w, float h, IMeasure m)
    {
        var s = Math.Max(sizePt, 1f);
        while (s > MinManualPt)
        {
            var (lines, longest) = m.Wrap(s, w);
            if (longest <= w + 0.5f && lines * m.LineHeight(s) <= h + 0.5f)
                break;
            s = Math.Max(MinManualPt, s - Math.Max(0.5f, s * 0.05f));
        }
        var maxLines = Math.Max(1, (int)Math.Floor((h + 0.5f) / Math.Max(m.LineHeight(s), 0.01f)));
        return new Fit(s, true, maxLines);
    }

    /// <summary>Самое длинное слово строки (для проверки «слово не шире блока»).</summary>
    public static IEnumerable<string> Words(string text) =>
        text.Replace("\r", " ").Replace("\n", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
