using System;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-10-29, Android: «не отображаются примеры штрихкода» — предпросмотр этикетки/ценника строился через
/// System.Drawing (GDI+), которого на Android и Linux нет (PlatformNotSupportedException, в журнале лишь WARNING),
/// и вместо картинки было пусто. Теперь в Windows картинка строится как раньше, а на остальных системах — сцена
/// (<see cref="LabelScene"/>, Infrastructure) рисуется средствами Avalonia (RenderTargetBitmap). Печать на принтер не затронута.</summary>
internal static class LabelSceneRenderer
{
    /// <summary>Предпросмотр этикетки по шаблону.</summary>
    public static Bitmap LabelPreview(string productName, string barcode, string? priceText, LabelTemplate template,
        string? sku = null, string? unit = null, string? storeName = null, string? variantText = null)
    {
        if (OperatingSystem.IsWindows())
        {
            using var bmp = BarcodeLabelService.GenerateLabelBitmap(productName, barcode, priceText, template, sku, unit, storeName, variantText);
            return FromGdi(bmp);
        }
        return Render(BarcodeLabelService.BuildLabelScene(productName, barcode, priceText, template, sku, unit, storeName, variantText));
    }

    /// <summary>Предпросмотр готового ценника (не «свой шаблон»).</summary>
    public static Bitmap PriceTagPreview(PriceTagKind kind, PriceTagData data, double widthMm, double heightMm)
    {
        if (OperatingSystem.IsWindows())
        {
            using var bmp = PriceTagService.GenerateBitmap(kind, data, widthMm, heightMm);
            return FromGdi(bmp);
        }
        return Render(PriceTagService.BuildScene(kind, data, widthMm, heightMm));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static Bitmap FromGdi(System.Drawing.Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        ms.Position = 0;
        return new Bitmap(ms);
    }

    private const double PtToPx = 96.0 / 72.0;

    public static Bitmap Render(LabelScene scene)
    {
        var target = new RenderTargetBitmap(new PixelSize(scene.WidthPx, scene.HeightPx), new Vector(96, 96));
        using (var ctx = target.CreateDrawingContext())
        {
            ctx.DrawRectangle(Brushes.White, null, new Rect(0, 0, scene.WidthPx, scene.HeightPx));
            foreach (var item in scene.Items)
            {
                switch (item)
                {
                    case LabelSceneRect r:
                        ctx.DrawRectangle(new SolidColorBrush(Color.FromUInt32(r.Argb)), null, new Rect(r.X, r.Y, r.W, r.H));
                        break;
                    case LabelSceneFrame f: // 2026-11-27: скруглённая/пунктирная рамка (LabelFrameSpec)
                        var pen = new Pen(new SolidColorBrush(Color.FromUInt32(f.Argb)), f.StrokePx,
                            f.Dashed ? new DashStyle(new[] { (double)LabelFrameSpec.DashPattern[0], LabelFrameSpec.DashPattern[1] }, 0) : null);
                        ctx.DrawRectangle(null, pen, new Rect(f.X, f.Y, f.W, f.H), f.RadiusPx, f.RadiusPx);
                        break;
                    case LabelSceneBars bars:
                        DrawBars(ctx, bars);
                        break;
                    case LabelSceneText text:
                        DrawText(ctx, text);
                        break;
                }
            }
        }
        // В обычный Bitmap через PNG: RenderTargetBitmap держит ресурсы рисования, а окна хранят и освобождают Bitmap.
        using var ms = new MemoryStream();
        target.Save(ms);
        target.Dispose();
        ms.Position = 0;
        return new Bitmap(ms);
    }

    private static void DrawBars(DrawingContext ctx, LabelSceneBars b)
    {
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
                ctx.DrawRectangle(Brushes.Black, null, new Rect(b.X + start * b.Module, top, (x - start) * b.Module, height));
            }
        }
    }

    private static FormattedText Format(string text, LabelSceneText t, double sizePt)
    {
        var typeface = new Typeface(t.Family, t.Italic ? FontStyle.Italic : FontStyle.Normal, t.Bold ? FontWeight.Bold : FontWeight.Normal);
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, sizePt * PtToPx,
            new SolidColorBrush(Color.FromUInt32(t.Argb)));
        if (t.Strike)
            ft.SetTextDecorations(TextDecorations.Strikethrough);
        return ft;
    }

    private static void DrawText(DrawingContext ctx, LabelSceneText t)
    {
        if (t.Rotation == 0)
        {
            DrawTextFlat(ctx, t);
            return;
        }
        // 2026-11-21: повёрнутый блок — сцена уже дала рамку «высота × ширина» вокруг прежнего центра; поворачиваем рисование вокруг него.
        var cx = t.X + t.W / 2;
        var cy = t.Y + t.H / 2;
        using (ctx.PushTransform(Matrix.CreateTranslation(-cx, -cy) * Matrix.CreateRotation(Math.PI / 180 * t.Rotation) * Matrix.CreateTranslation(cx, cy)))
            DrawTextFlat(ctx, t);
    }

    /// <summary>2026-11-28: замеры Avalonia для общего правила подбора текста (LabelTextFit) — как GDI+ и Skia.</summary>
    private sealed class AvMeasure : LabelTextFit.IMeasure
    {
        private readonly LabelSceneText _t;
        public AvMeasure(LabelSceneText t) => _t = t;
        public float LineWidth(float s) => (float)Format(_t.Text, _t, s).Width;
        public float LineHeight(float s) => (float)Format("Ég", _t, s).Height;

        public (int Lines, float LongestWord) Wrap(float s, float maxWidth)
        {
            var ft = Format(_t.Text, _t, s);
            ft.MaxTextWidth = Math.Max(maxWidth, 1);
            var lines = (int)Math.Max(1, Math.Round(ft.Height / Math.Max(LineHeight(s), 0.01)));
            var longest = 0.0;
            foreach (var w in LabelTextFit.Words(_t.Text))
                longest = Math.Max(longest, Format(w, _t, s).Width);
            return (lines, (float)longest);
        }
    }

    private static void DrawTextFlat(DrawingContext ctx, LabelSceneText t)
    {
        FormattedText ft;
        var m = new AvMeasure(t);
        var fit = t.SizePt > 0
            ? LabelTextFit.Manual(t.SizePt, t.W, t.H, m)
            : LabelTextFit.Auto(t.MaxAutoPt, t.W, t.H, t.MaxH > 0 ? t.MaxH : float.MaxValue, m);
        if (fit.Wrap)
        {
            // Перенос по ширине блока, по центру; 2026-11-28: кегль — по общему правилу (ручной уменьшается, длинное название переносится), не больше fit.MaxLines строк.
            ft = Format(t.Text, t, fit.SizePt);
            ft.MaxTextWidth = t.W;
            ft.MaxLineCount = Math.Max(fit.MaxLines, 1);
            ft.Trimming = TextTrimming.WordEllipsis;
            ft.TextAlignment = t.Align == 0 ? TextAlignment.Left : t.Align == 2 ? TextAlignment.Right : TextAlignment.Center;
            using (ctx.PushClip(new Rect(t.X, t.Y, t.W, t.H)))
                ctx.DrawText(ft, new Point(t.X, t.Y + (t.H - ft.Height) / 2));
            return;
        }

        // Одна строка (как раньше): кегль по общему правилу; не влезла — с многоточием.
        var size = (double)fit.SizePt;
        ft = Format(t.Text, t, size);
        var display = t.Text;
        if (ft.Width > t.W)
        {
            while (display.Length > 1 && Format(display + "…", t, size).Width > t.W)
                display = display[..^1];
            ft = Format(display + "…", t, size);
        }
        ctx.DrawText(ft, new Point(t.X + (t.Align == 0 ? 0 : t.Align == 2 ? Math.Max(0, t.W - ft.Width) : Math.Max(0, (t.W - ft.Width) / 2)), t.Y + Math.Max(0, (t.H - ft.Height) / 2)));
    }
}
