#nullable enable
using SkiaSharp;
using ZXing.Common;

namespace NurMarketKassa.Services;

// 2026-12-04 (компактный чек): растр на SkiaSharp. 1) Блок «QR слева + реквизиты справа» для текстового режима — печатается теми же полосами «ESC *»,
// что и QR на дешёвых принтерах (GS ( k XP-A160H печатал текстом). 2) Весь чек картинкой — для графического режима, предпросмотра в редакторе и образцов:
// буквы стоят по клеткам, как у принтера (384 точки / 32 знака = 12 точек на знак).

public static class CompactReceiptRaster
{
    private const int Gap = 4;
    private const int MinColumnDots = 150;
    private const float CellHeight = 24f;

    /// <summary>Блок «QR + реквизиты» шириной <paramref name="paperDots"/> точек. Модуль QR — не меньше 3 точек; реквизиты не помещаются рядом или QR
    /// не строится — null (тогда реквизиты печатаются текстом на всю ширину, а QR — отдельно). Реквизитов нет — один QR по положению из настроек.</summary>
    public static SKBitmap? RenderBlock(IReadOnlyList<(string Label, string Value)> rows, string url, int paperDots, int moduleDots = 4, int align = 1)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 700)
            return null;
        BitMatrix matrix;
        try { matrix = QrPngWriter.Encode(url, 0); }
        catch (Exception ex)
        {
            PosLogger.Log($"QR для ленты не построен: {ex.GetType().Name}", "PRINTER");
            return null;
        }

        var shown = rows.Where(r => r.Label.Length > 0).ToList();
        var wanted = Math.Clamp(moduleDots, 3, 8);
        var scale = Math.Min(wanted, (shown.Count == 0 ? paperDots : paperDots * 47 / 100) / matrix.Width);
        if (scale < 3)
        {
            scale = 3;
            if (matrix.Width * scale + (shown.Count == 0 ? 0 : Gap + MinColumnDots) > paperDots)
                return null;
        }

        var qr = matrix.Width * scale;
        var style = new SkText("Arial", paperDots >= 512 ? 22f : 19f, Alias: true);
        var step = (int)style.Px + 5;
        var column = shown.Count == 0 ? 0 : paperDots - qr - Gap - 2;
        var text = shown.Count == 0 ? new List<(string Text, bool Right, int Row)>() : Layout(shown, column, style);
        var textHeight = text.Count == 0 ? 0 : (text[^1].Row + 1) * step;
        var height = Math.Max(qr, textHeight + 2);

        var bitmap = new SKBitmap(new SKImageInfo(paperDots, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        var left = shown.Count == 0 ? ReceiptQrSizes.Left(qr, align, paperDots) : 0;
        DrawQr(canvas, matrix, scale, left, (height - qr) / 2);

        var top = (height - textHeight) / 2;
        foreach (var (line, right, row) in text)
        {
            var x = qr + Gap + (right ? Math.Max(0, column - SkiaText.Measure(line, style)) : 0);
            SkiaText.Draw(canvas, line, (float)Math.Floor(x), top + row * step, style);
        }
        return bitmap;
    }

    private static void DrawQr(SKCanvas canvas, BitMatrix matrix, int scale, int left, int top)
    {
        using var black = new SKPaint { Color = SKColors.Black, IsAntialias = false };
        for (var y = 0; y < matrix.Height; y++)
            for (var x = 0; x < matrix.Width; x++)
                if (matrix[x, y])
                    canvas.DrawRect(left + x * scale, top + y * scale, scale, scale, black);
    }

    /// <summary>Строки колонки реквизитов: подпись слева, значение справа; не помещаются рядом — значение ниже; длинное переносится, не обрезается.</summary>
    private static List<(string Text, bool Right, int Row)> Layout(IReadOnlyList<(string Label, string Value)> rows, int width, SkText style)
    {
        var result = new List<(string, bool, int)>();
        var row = 0;
        foreach (var (label, value) in rows)
        {
            var head = label + ":";
            if (SkiaText.Measure(head, style) + SkiaText.Measure(value, style) + 8 <= width)
            {
                result.Add((head, false, row));
                result.Add((value, true, row));
                row++;
                continue;
            }
            foreach (var part in Wrap(head, width, style))
                result.Add((part, false, row++));
            foreach (var part in Wrap(value, width, style))
                result.Add((part, true, row++));
        }
        return result;
    }

    private static IEnumerable<string> Wrap(string text, int width, SkText style)
    {
        var rest = text.Trim();
        while (rest.Length > 0)
        {
            var take = rest.Length;
            while (take > 1 && SkiaText.Measure(rest[..take], style) > width)
                take--;
            if (take < rest.Length && rest.LastIndexOf(' ', take) is var space && space > 0)
                take = space;
            yield return rest[..take].TrimEnd();
            rest = rest[take..].TrimStart();
        }
    }

    /// <summary>Весь чек картинкой. <paramref name="text"/> — компактный текст (как из построителя), ширина — <paramref name="charWidth"/> знаков на
    /// <paramref name="paperDots"/> точек. <paramref name="qrUrl"/> — ссылка на чек, <paramref name="shopQrUrl"/> — QR витрины, <paramref name="extraImagePath"/> — свой QR графического режима,
    /// <paramref name="look"/> — размер, положение и подпись QR (черновик редактора); null — из настроек.</summary>
    public static SKBitmap RenderReceipt(string text, int paperDots, int charWidth, string? qrUrl = null, string? shopQrUrl = null,
        string? extraImagePath = null, int extraImageSize = 176, ReceiptTapeLook? look = null)
    {
        var tape = look ?? ReceiptTapeLook.From(UserPreferences.Instance);
        var module = ReceiptQrSizes.ModuleDots(tape.QrSize);
        var cell = paperDots / (float)Math.Max(charWidth, 1);
        var probe = new SkText("Consolas", 100f);
        var px = Math.Min(23f, cell / Math.Max(1f, SkiaText.Measure("0", probe)) * 100f);
        var prepared = ReceiptPrintPipeline.Prepare(text, charWidth);

        var parts = new List<(int Height, Action<SKCanvas, int> Draw)>();
        var images = new List<SKBitmap>();

        void Text(string line, bool bold, int size)
        {
            var wide = size >= 3 ? 2 : 1;
            var tall = size >= 2 ? 2 : 1;
            parts.Add((CompactReceipt.LineDots * tall, (canvas, y) =>
            {
                var style = new SkText("Consolas", px, Bold: bold, Alias: true);
                canvas.Save();
                canvas.Translate(0, y);
                canvas.Scale(wide, tall);
                for (var i = 0; i < line.Length; i++)
                    if (line[i] != ' ')
                        SkiaText.Draw(canvas, line[i].ToString(), (float)Math.Floor(i * cell), (CellHeight - px) / 2f - 1f, style);
                canvas.Restore();
            }));
        }

        void Image(SKBitmap image, int left)
        {
            images.Add(image);
            parts.Add((image.Height + 2, (canvas, y) => canvas.DrawBitmap(image, left, y + 1)));
        }

        void Centered(string caption)
        {
            foreach (var line in ReceiptLineLayout.WrapCenter(caption, charWidth))
                Text(line, false, 1);
        }

        void Qr(string url, string? caption)
        {
            if (!string.IsNullOrEmpty(caption))
                Centered(caption);
            if (RenderBlock(Array.Empty<(string, string)>(), url, paperDots, module, tape.QrAlign) is { } picture)
                Image(picture, 0);
        }

        var rows = new List<(string Label, string Value)>();
        string? fiscalQr = null;
        var inBlock = false;
        var linkDone = false;

        void Block()
        {
            inBlock = false;
            linkDone = true;
            var url = fiscalQr ?? (ReceiptShareLink.IsPrintable(qrUrl) ? qrUrl!.Trim() : null);
            if (url != null)
            {
                var caption = fiscalQr is null ? ReceiptQrSizes.Caption(tape.QrCaption) : "";
                if (RenderBlock(rows, url, paperDots, module, tape.QrAlign) is { } picture)
                {
                    if (caption.Length > 0)
                        Centered(caption);
                    Image(picture, 0);
                    return;
                }
            }
            foreach (var (label, value) in rows)
                foreach (var line in CompactReceipt.RequisiteText(label, value, charWidth))
                    Text(line, false, 1);
            if (url != null)
                Qr(url, null);
        }

        foreach (var raw in prepared.Split('\n'))
        {
            if (CompactReceipt.TryRequisite(raw, out var label, out var value))
            {
                inBlock = true;
                if (label == CompactReceipt.QrLabel)
                    fiscalQr = value;
                else if (label.Length > 0)
                    rows.Add((label, value));
                continue;
            }
            if (inBlock)
                Block();
            var line = ReceiptLineStyle.Parse(raw, out var bold, out var size);
            if (line.Length > 0)
                Text(line, bold, size);
        }
        if (inBlock)
            Block();
        else if (!linkDone && ReceiptShareLink.IsPrintable(qrUrl))
            Qr(qrUrl!.Trim(), ReceiptQrSizes.Caption(tape.QrCaption));
        if (ReceiptShareLink.IsPrintable(shopQrUrl))
            Qr(shopQrUrl!.Trim(), StorefrontLink.Caption);
        if (!string.IsNullOrEmpty(extraImagePath) && File.Exists(extraImagePath))
        {
            using var own = SKBitmap.Decode(extraImagePath);
            var side = Math.Clamp(extraImageSize, 64, paperDots);
            if (own?.Resize(new SKImageInfo(side, side), SKFilterQuality.High) is { } scaled)
                Image(scaled, ReceiptQrSizes.Left(side, tape.QrAlign, paperDots));
        }

        var bitmap = new SKBitmap(new SKImageInfo(paperDots, Math.Max(parts.Sum(p => p.Height) + 4, 64), SKColorType.Rgba8888, SKAlphaType.Opaque));
        using var target = new SKCanvas(bitmap);
        target.Clear(SKColors.White);
        var top = 2;
        foreach (var part in parts)
        {
            part.Draw(target, top);
            top += part.Height;
        }
        foreach (var image in images)
            image.Dispose();
        return bitmap;
    }

    /// <summary>Байты графической печати компактного чека: те же полосы «ESC *», отступы и отрезка, что у обычного графического чека.</summary>
    public static byte[] BuildGraphicPayload(string text, GraphicReceiptSettings settings, string? qrUrl, string? shopQrUrl)
    {
        var paper = settings.PaperWidthPixels > 0 ? settings.PaperWidthPixels : ReceiptLayout.RasterWidthPixels;
        using var bitmap = RenderReceipt(text, paper, ReceiptLayout.CharWidth, qrUrl, shopQrUrl,
            settings.ShowQrCode ? settings.QrCodePath : null, settings.QrSizePx);
        return GraphicReceiptSkia.ConvertToEscPosRaster(bitmap);
    }

    public static byte[] ToPng(SKBitmap bitmap)
    {
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
