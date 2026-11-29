using SkiaSharp;

namespace NurMarketKassa.Services;

// 2026-11-06 (В18, А4-08): растр этикетки/ценника на SkiaSharp. Раскладку не дублируем: рисуется готовая LabelScene (точки 203 dpi) — та же, что
// показывает предпросмотр на Linux/Android (Avalonia, LabelSceneRenderer). Штрихи и модули QR — целые прямоугольники без сглаживания (пиксель-в-пиксель,
// как BlitModules в GDI+), текст — SkiaText (шрифты с запасными для ө ү ң ў қ ғ ҳ). На Windows печать через драйвер по-прежнему идёт GDI+; Skia-растр
// там используется в проверках (сравнение со старым растром) и для тестов.

public static class LabelSceneSkia
{
    /// <summary>Растр сцены: белый фон, размер <see cref="LabelScene.WidthPx"/> × <see cref="LabelScene.HeightPx"/> точек.</summary>
    public static SKBitmap Render(LabelScene scene)
    {
        var bitmap = new SKBitmap(new SKImageInfo(Math.Max(scene.WidthPx, 1), Math.Max(scene.HeightPx, 1), SKColorType.Rgba8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        Draw(canvas, scene);
        return bitmap;
    }

    /// <summary>Рисует сцену на canvas в её точках (203 dpi) от текущего начала координат — для картинки и для страницы PDF (лист ценников).</summary>
    public static void Draw(SKCanvas canvas, LabelScene scene)
    {
        foreach (var item in scene.Items)
        {
            switch (item)
            {
                case LabelSceneRect r:
                    using (var paint = new SKPaint { Color = new SKColor(r.Argb), IsAntialias = false })
                        canvas.DrawRect(new SKRect(r.X, r.Y, r.X + r.W, r.Y + r.H), paint);
                    break;
                case LabelSceneFrame frame: // 2026-11-27: скруглённая/пунктирная рамка
                    LabelFrameSpec.DrawSkiaItem(canvas, frame);
                    break;
                case LabelSceneBars bars:
                    DrawBars(canvas, bars);
                    break;
                case LabelSceneText text:
                    DrawText(canvas, text);
                    break;
            }
        }
    }

    private static void DrawBars(SKCanvas canvas, LabelSceneBars b)
    {
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = false };
        var width = b.Cells.GetLength(0);
        var rows = b.Cells.GetLength(1);
        var oneRow = rows == 1;
        for (var y = 0; y < rows; y++)
        {
            var x = 0;
            while (x < width)
            {
                if (!b.Cells[x, y])
                {
                    x++;
                    continue;
                }
                var start = x;
                while (x < width && b.Cells[x, y])
                    x++;
                var top = oneRow ? b.Y : b.Y + y * b.Module;
                var height = oneRow ? b.HeightPx : b.Module;
                var left = b.X + start * b.Module;
                canvas.DrawRect(new SKRect(left, top, left + (x - start) * b.Module, top + height), paint);
            }
        }
    }

    private static SkText Style(LabelSceneText t, float sizePt) =>
        new(t.Family, sizePt * SkiaText.PtToPx, t.Bold, t.Italic, t.Strike, false, t.Argb);

    private static void DrawText(SKCanvas canvas, LabelSceneText t)
    {
        if (t.Rotation == 0)
        {
            DrawTextFlat(canvas, t);
            return;
        }
        // 2026-11-21: повёрнутый блок — рамка уже «высота × ширина» вокруг прежнего центра; поворачиваем рисование вокруг него.
        canvas.Save();
        canvas.RotateDegrees(t.Rotation, t.X + t.W / 2f, t.Y + t.H / 2f);
        DrawTextFlat(canvas, t);
        canvas.Restore();
    }

    /// <summary>2026-11-28: замеры Skia для общего правила подбора текста (<see cref="LabelTextFit"/>).</summary>
    private sealed class SkMeasure : LabelTextFit.IMeasure
    {
        private readonly LabelSceneText _t;
        public SkMeasure(LabelSceneText t) => _t = t;
        public float LineWidth(float s) => SkiaText.Measure(_t.Text, Style(_t, s));
        public float LineHeight(float s) => SkiaText.LineHeight(Style(_t, s));

        public (int Lines, float LongestWord) Wrap(float s, float maxWidth)
        {
            var st = Style(_t, s);
            var words = LabelTextFit.Words(_t.Text).ToList();
            return (SkiaText.Wrap(_t.Text, maxWidth, st).Count, words.Count == 0 ? 0 : words.Max(x => SkiaText.Measure(x, st)));
        }
    }

    /// <summary>2026-11-28: как будет нарисован текст сцены — кегль, строки и левый верхний угол каждой строки (для рисования и для проверки «ничего за краем»).</summary>
    internal static (SkText Style, List<(string Line, float X, float Y, float W)> Lines, float LineH) Layout(LabelSceneText t)
    {
        var m = new SkMeasure(t);
        var fit = t.SizePt > 0
            ? LabelTextFit.Manual(t.SizePt, t.W, t.H, m)
            : LabelTextFit.Auto(t.MaxAutoPt, t.W, t.H, t.MaxH > 0 ? t.MaxH : float.MaxValue, m);
        var st = Style(t, fit.SizePt);
        var lineH = SkiaText.LineHeight(st);
        var lines = fit.Wrap
            ? SkiaText.Wrap(t.Text, t.W, st, fit.MaxLines)
            : new List<string> { SkiaText.Truncate(t.Text, t.W, st) };
        var blockH = lineH * lines.Count;
        // Ручной размер и перенос — по центру блока (как раньше у ручного размера); одна строка автоподбора — как раньше: не выше верха блока.
        var y = t.SizePt > 0 || fit.Wrap ? t.Y + (t.H - blockH) / 2f : t.Y + Math.Max(0, (t.H - lineH) / 2f);
        var result = new List<(string, float, float, float)>(lines.Count);
        foreach (var line in lines)
        {
            var w = SkiaText.Measure(line, st);
            var x = t.X + (t.Align == 0 ? 0 : t.Align == 2 ? Math.Max(0, t.W - w) : Math.Max(0, (t.W - w) / 2f));
            result.Add((line, x, y, w));
            y += lineH;
        }
        return (st, result, lineH);
    }

    private static void DrawTextFlat(SKCanvas canvas, LabelSceneText t)
    {
        // 2026-11-28: подбор кегля и перенос — общее правило LabelTextFit (как GDI+ и предпросмотр Avalonia). Ручной размер по-прежнему обрезается рамкой блока
        // (на случай, когда и наименьший кегль не помещается).
        var (st, lines, _) = Layout(t);
        canvas.Save();
        if (t.SizePt > 0)
            canvas.ClipRect(new SKRect(t.X, t.Y, t.X + t.W, t.Y + t.H));
        foreach (var (line, x, y, _) in lines)
            SkiaText.Draw(canvas, line, x, y, st);
        canvas.Restore();
    }
}

/// <summary>Кодирование SKBitmap для принтера и для файла: PNG, растровая команда ESC/POS «GS v 0» (как <c>BitmapToEscPosRaster</c>).</summary>
public static class SkiaRaster
{
    public static byte[] ToPng(SKBitmap bitmap)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Яркость пикселя по тем же весам, что в GDI-версии (0,299 R + 0,587 G + 0,114 B).</summary>
    public static double Luminance(SKColor c) => c.Red * 0.299 + c.Green * 0.587 + c.Blue * 0.114;
}
