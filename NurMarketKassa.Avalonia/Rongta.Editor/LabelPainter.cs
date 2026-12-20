using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Rongta.Scales;

namespace Rongta.Editor;

/// <summary>Рисует этикетку точками 1:1, как головка весов: картинка на экране и то, что уйдёт на весы, один и тот же расчёт.</summary>
public static class LabelPainter
{
    private const int W = RongtaLabel.MaxWidth;
    private static readonly Typeface Bold = new(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);
    // Поля, которые впечатывают весы, на экране — не такой жирный шрифт: в узкой клетке жирные буквы слипаются.
    private static readonly Typeface Medium = new(FontFamily.Default, FontStyle.Normal, FontWeight.Medium);
    private static readonly Dictionary<(string, int), int> Widths = new();

    private static FormattedText Make(string t, int size, IBrush brush) => new(t, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Bold, size, brush);

    /// <summary>Ширину помним: при перетаскивании её спрашивают сотни раз.</summary>
    public static int TextWidth(string t, int size)
    {
        if (Widths.TryGetValue((t, size), out var w))
            return w;
        if (Widths.Count > 500)
            Widths.Clear();
        return Widths[(t, size)] = t.Length == 0 ? 8 : (int)Math.Ceiling(Make(t, size, Brushes.Black).WidthIncludingTrailingWhitespace);
    }

    private static void Text(DrawingContext c, string t, double x, double y, int size, IBrush brush)
    {
        var f = Make(t, size, brush);
        c.DrawText(f, new Point(x, y + Math.Round(size * .73) - f.Baseline));
    }

    /// <summary>Неподвижная часть, 1 бит на точку: линии, рамки, подписи, картинки.</summary>
    public static byte[] Art(LabelDocument d) => Art(d.Project.Items, d.Project.W, d.Project.H);

    private static byte[] Art(IReadOnlyList<LabelItem> items, int width, int h)
    {
        var bits = new byte[h * RongtaLabel.Stride];
        if (!items.Any(i => i.Kind != LabelKind.Field || i.Text.Length > 0))
            return bits;
        using var target = new RenderTargetBitmap(new PixelSize(W, h));
        using (var c = target.CreateDrawingContext())
        {
            foreach (var i in items.Where(i => i is { Kind: LabelKind.Image, Picture: not null }))
            {
                using var picture = new Bitmap(new MemoryStream(i.Picture!));
                using (c.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = i.Fixed ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality }))
                    c.DrawImage(picture, new Rect(i.X, i.Y, i.W, i.H));
            }
            foreach (var i in items)
                switch (i.Kind)
                {
                    case LabelKind.Line:
                        c.FillRectangle(Brushes.Black, new Rect(i.X, i.Y, i.W, i.H));
                        break;
                    case LabelKind.Text:
                        Text(c, i.Text, i.X, i.Y, i.Size, Brushes.Black);
                        break;
                    case LabelKind.Field when i.Text.Length > 0:
                        Text(c, i.Text, i.X, i.Y - 18, 16, Brushes.Black);
                        break;
                    case LabelKind.Box:
                        Box(c, i);
                        break;
                }
        }
        var px = Pixels(target, h);
        for (var n = 0; n < W * h; n++)
        {
            int o = n * 4, a = px[o + 3];
            // Картинка наложена на белое; порог ровно посередине.
            var light = 255 - a + (px[o] * 0.11 + px[o + 1] * 0.59 + px[o + 2] * 0.3);
            if (light < 128 && n % W < width)
                bits[n >> 3] |= (byte)(128 >> (n & 7));
        }
        return bits;
    }

    private static void Box(DrawingContext c, LabelItem i)
    {
        var solid = i.Text.Length > 0 && i.H <= 36;
        var r = new Rect(i.X, i.Y, i.W, i.H);
        c.DrawRectangle(solid ? Brushes.Black : null, new Pen(Brushes.Black, 3), r.Deflate(1.5), 8, 8);
        if (i.Text.Length == 0)
            return;
        var head = solid ? i.H : 26;
        if (!solid)
            using (c.PushClip(new RoundedRect(r, 10)))
                c.FillRectangle(Brushes.Black, new Rect(i.X, i.Y, i.W, head));
        var size = 18;
        while (size > 9 && TextWidth(i.Text, size) > i.W - 16)
            size--;
        Text(c, i.Text, i.X + Math.Round((i.W - TextWidth(i.Text, size)) / 2.0), i.Y + Math.Round((head - size * .73) / 2), size, Brushes.White);
    }

    private static byte[] Pixels(Bitmap b, int h)
    {
        var px = new byte[W * h * 4];
        var pin = GCHandle.Alloc(px, GCHandleType.Pinned);
        try
        {
            b.CopyPixels(new PixelRect(0, 0, W, h), pin.AddrOfPinnedObject(), px.Length, W * 4);
        }
        finally
        {
            pin.Free();
        }
        return px;
    }

    /// <summary>Слой этикетки с прозрачным фоном: выбранные части вместе с тем, что впечатают сами весы.</summary>
    public static WriteableBitmap Layer(LabelDocument d, IReadOnlyList<LabelItem> items)
    {
        var h = d.Project.H;
        var bits = Art(items, d.Project.W, h);
        foreach (var i in items.Where(i => i.Kind == LabelKind.Field))
            Field(bits, d, i, h);
        return ToBitmap(bits, d.Project.W, h, transparent: true);
    }

    public static byte[] ToPng(byte[] bits, int h)
    {
        using var b = ToBitmap(bits, W, h, transparent: false);
        using var m = new MemoryStream();
        b.Save(m);
        return m.ToArray();
    }

    private static WriteableBitmap ToBitmap(byte[] bits, int w, int h, bool transparent)
    {
        var b = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var f = b.Lock();
        var row = new int[w];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
                row[x] = (bits[y * RongtaLabel.Stride + (x >> 3)] >> (7 - (x & 7)) & 1) == 1 ? unchecked((int)0xFF000000) : transparent ? 0 : -1;
            Marshal.Copy(row, 0, f.Address + y * f.RowBytes, w);
        }
        return b;
    }

    // ---------- то, что впечатывают весы ----------

    private static void Field(byte[] bits, LabelDocument d, LabelItem i, int h)
    {
        var t = d.Sample.Text(i.Field);
        if (i.Field == RongtaField.Barcode)
        {
            Barcode(bits, t, i.X, i.Y, h);
            return;
        }
        var (cw, ch) = LabelDocument.FontOf(i);
        double x = i.X, k = 1;
        if (i.Field == RongtaField.Name)
        {
            var max = d.Project.W - 8;
            k = Math.Min(1, (double)max / Math.Max(1, t.Length * cw));
            x = (d.Project.W - t.Length * cw * k) / 2;
        }
        Put(bits, t, x, i.Y, cw * k, ch, i.Size == 3, h);
    }

    /// <summary>Поле, которое впечатают сами весы, на экране. 2026-12-19: растровые шрифты Rongta (16x24.fnt, 24x72.fnt) в кассу НЕ взяты: лицензия на них неясна, а кассу раздают клиентам.
    /// Поэтому буквы рисуются шрифтом кассы в те же клетки (ширина клетки, высота букв, цифры крупного шрифта на всю высоту). Это только показ на экране: на весы уходит
    /// <see cref="Art"/> (картинка и разметка полей), поля печатают сами весы своими шрифтами, поэтому печать от этого не меняется.</summary>
    private static void Put(byte[] bits, string text, double x, int y, double cellW, int cellH, bool big, int h)
    {
        var (top, height) = big ? (y, cellH) : (y + cellH / 8, cellH * 3 / 4);
        if (text.Length == 0 || height <= 0 || cellW <= 0)
            return;
        // Рисуем только прямоугольник под строкой, а не всю этикетку: полей на этикетке много.
        int x0 = (int)Math.Floor(x), rw = (int)Math.Ceiling(text.Length * cellW) + 3, rh = height + 6;
        var baseline = big ? height : height * 0.85; // у мелких букв снизу запас под «у», «р», запятую
        using var target = new RenderTargetBitmap(new PixelSize(rw, rh));
        using (var c = target.CreateDrawingContext())
            for (var n = 0; n < text.Length; n++)
            {
                if (text[n] == ' ')
                    continue;
                // Кегль подбираем так, чтобы заглавная буква (цифра) занимала высоту клетки.
                var f = new FormattedText(text[n].ToString(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Medium, Math.Max(4, (int)Math.Round(baseline / 0.73)), Brushes.Black);
                var scaleX = f.WidthIncludingTrailingWhitespace > cellW ? cellW / f.WidthIncludingTrailingWhitespace : 1;
                var left = x - x0 + n * cellW + (cellW - f.WidthIncludingTrailingWhitespace * scaleX) / 2;
                using (c.PushTransform(Matrix.CreateScale(scaleX, 1) * Matrix.CreateTranslation(left, 0)))
                    c.DrawText(f, new Point(0, baseline - f.Baseline));
            }
        var px = new byte[rw * rh * 4];
        var pin = GCHandle.Alloc(px, GCHandleType.Pinned);
        try
        {
            target.CopyPixels(new PixelRect(0, 0, rw, rh), pin.AddrOfPinnedObject(), px.Length, rw * 4);
        }
        finally
        {
            pin.Free();
        }
        for (var py = 0; py < rh; py++)
            for (var pxl = 0; pxl < rw; pxl++)
                if (px[(py * rw + pxl) * 4 + 3] > 127)
                    Dot(bits, x0 + pxl, top + py, h);
    }

    private static void Dot(byte[] bits, int x, int y, int h)
    {
        if (x >= 0 && x < W && y >= 0 && y < h)
            bits[y * RongtaLabel.Stride + (x >> 3)] |= (byte)(128 >> (x & 7));
    }

    private static readonly string[] Left = "0001101 0011001 0010011 0111101 0100011 0110001 0101111 0111011 0110111 0001011".Split(' ');
    private static readonly string[] Parity = "LLLLLL LLGLGG LLGGLG LLGGGL LGLLGG LGGLLG LGGGLL LGLGLG LGLGGL LGGLGL".Split(' ');

    /// <summary>Настоящий EAN-13: его можно прочитать сканером прямо с экрана.</summary>
    internal static string Bars(string t)
    {
        string R(int d) => new(Left[d].Select(c => c == '1' ? '0' : '1').ToArray());
        string G(int d) => new(R(d).Reverse().ToArray());
        int D(int i) => t[i] - '0';
        return "101" + string.Concat(Enumerable.Range(1, 6).Select(i => Parity[D(0)][i - 1] == 'L' ? Left[D(i)] : G(D(i)))) + "01010"
               + string.Concat(Enumerable.Range(7, 6).Select(i => R(D(i)))) + "101";
    }

    private static void Barcode(byte[] bits, string t, int x, int y, int h)
    {
        var b = Bars(t);
        for (var i = 0; i < b.Length; i++)
            if (b[i] == '1')
            {
                var tall = i < 3 || i > 91 || i is > 45 and < 49;
                for (var py = 0; py < (tall ? 84 : 62); py++)
                {
                    Dot(bits, x + 3 + i * 2, y + py, h);
                    Dot(bits, x + 4 + i * 2, y + py, h);
                }
            }
        Put(bits, t[..7], x + 12, y + 58, 12, 32, false, h);
        Put(bits, t[7..], x + 103, y + 58, 12, 32, false, h);
    }
}
