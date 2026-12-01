using SkiaSharp;

namespace NurMarketKassa.Services;

// 2026-11-06 (В18, АЛ-3): графический чек на SkiaSharp — работает на Windows, Linux и Android (раньше только Windows: GDI+). Раскладка та же, что в
// MonospaceReceiptRenderer + GraphicReceiptGenerator: моноширинный шрифт настроек (по умолчанию Courier New 10 пт), чёткий текст без сглаживания, «ИТОГО» жирным
// Arial 14 пт, шаг строк и поля из GraphicReceiptLayout/TestReceiptLineBuilder, QR внизу; в принтер — полосы ESC * по 24 точки. На Windows печать по-прежнему
// идёт через GDI+ (GraphicReceiptGenerator); Skia-версия там используется в проверках.

public static class GraphicReceiptSkia
{
    private const int BitImageBandHeightPx = 24;

    public static byte[] GenerateReceiptImage(string receiptText, GraphicReceiptSettings settings) =>
        ConvertToEscPosRaster(GenerateReceiptBitmap(receiptText, settings));

    public static byte[] GenerateTestReceiptImage(GraphicReceiptSettings settings, string storeName) =>
        ConvertToEscPosRaster(RenderLines(TestReceiptLineBuilder.GetTestTextReceiptLines(settings, storeName), settings));

    public static SKBitmap GenerateReceiptBitmap(string receiptText, GraphicReceiptSettings settings)
    {
        var width = ReceiptPaperProfile.GetCharWidth(
            settings.PaperWidthPixels >= ReceiptPaperProfile.GetRasterWidthPixels(ReceiptPaperProfile.Paper80mm)
                ? ReceiptPaperProfile.Paper80mm
                : ReceiptPaperProfile.Paper58mm);
        var formatted = ReceiptTextFormatter.FormatForPrinter(receiptText ?? string.Empty, width, rightMarginChars: 2).TrimEnd();
        var lines = formatted.Split('\n').ToList();
        if (lines.Count == 0)
            lines.Add("Чек");
        return RenderLines(lines, settings);
    }

    internal static SKBitmap RenderLines(IReadOnlyList<string> lines, GraphicReceiptSettings settings)
    {
        var paperWidth = settings.PaperWidthPixels > 0 ? settings.PaperWidthPixels : TestReceiptLineBuilder.PaperWidthPixels;
        var fontFamily = string.IsNullOrWhiteSpace(settings.FontFamily) ? TestReceiptLineBuilder.FontFamily : settings.FontFamily;
        var fontSize = TestReceiptLineBuilder.ResolveFontSize(settings.FontSize);
        var style = new SkText(fontFamily, fontSize * SkiaText.PtToPx, Alias: true);
        var boldTotal = new SkText("Arial", 14f * SkiaText.PtToPx, Bold: true, Alias: true);

        var lineHeightPx = Math.Max(SkiaText.LineHeight(style) + 2f, TestReceiptLineBuilder.LineStepPx);
        var haveQr = settings.ShowQrCode && !string.IsNullOrEmpty(settings.QrCodePath) && File.Exists(settings.QrCodePath);
        var qrSize = Math.Clamp(settings.QrSizePx, 64, Math.Max(64, paperWidth)); // 2026-12-01: размер и положение QR настраиваются (было жёстко 88 точек по центру)
        var qrBlockHeight = haveQr ? qrSize + 8 : 0;
        var styledLines = lines.Select(l => { var t = ReceiptLineStyle.Parse(l, out var b, out var sz); return (Text: t, Bold: b, Size: sz); }).ToList(); // 2026-11-21 (редактор чека)
        var totalHeight = (int)(GraphicReceiptLayout.ComputeStyledHeightPx(styledLines, lineHeightPx) + qrBlockHeight);

        var bitmap = new SKBitmap(new SKImageInfo(Math.Max(paperWidth, 1), Math.Max(totalHeight, 64), SKColorType.Rgba8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);

        var x = TestReceiptLineBuilder.LeftMarginPx;
        var y = TestReceiptLineBuilder.StartOffsetPx;
        foreach (var (line, bold, size) in styledLines)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                var lineStyle = bold || size > 1
                    ? new SkText(fontFamily, fontSize * GraphicReceiptLayout.SizeScale(size) * SkiaText.PtToPx, Bold: bold, Alias: true)
                    : GraphicReceiptLayout.IsBoldTotalLine(line) ? boldTotal : style;
                SkiaText.Draw(canvas, line, x, y, lineStyle);
            }
            y += GraphicReceiptLayout.GetLineStepPx(line, lineHeightPx) * GraphicReceiptLayout.SizeScale(size);
        }

        if (haveQr)
        {
            using var qr = SKBitmap.Decode(settings.QrCodePath);
            if (qr is not null)
            {
                using var scaled = qr.Resize(new SKImageInfo(qrSize, qrSize), SKFilterQuality.High);
                if (scaled is not null)
                    canvas.DrawBitmap(scaled, ReceiptQrSizes.Left(qrSize, settings.QrAlign, paperWidth), y + 4);
            }
        }
        return bitmap;
    }

    public static byte[] ConvertToEscPosRaster(SKBitmap bitmap) =>
        EncodeEscStarBands(bitmap.Width, bitmap.Height, (x, y) =>
        {
            var p = bitmap.GetPixel(x, y);
            return p.Red + p.Green + p.Blue < 384;
        });

    /// <summary>Растр чека полосами «ESC *» по 24 точки (режим 33), как в GDI-версии: интервал строк равен высоте полосы, в конце подача и отрезка. <paramref name="isBlack"/> — точка чёрная.</summary>
    internal static byte[] EncodeEscStarBands(int width, int height, Func<int, int, bool> isBlack)
    {
        using var ms = new MemoryStream();
        EscPosCommands.WriteInitialize(ms);
        EscPosCommands.WriteLineSpacing(ms, BitImageBandHeightPx);
        ReceiptMargins.WriteTop(ms); // 2026-12-01: отступ сверху настраивается (по умолчанию 0 — как было)
        WriteEscStarBandsCore(ms, width, height, isBlack);

        EscPosCommands.WriteDefaultLineSpacing(ms);
        ReceiptMargins.WriteBottomAndCut(ms); // 2026-12-01: раньше ESC d 2 + ESC d 3 (≈ 21 мм) перед отрезкой
        return ms.ToArray();
    }

    /// <summary>2026-12-01 (XP-A160H печатал текст вместо QR): ядро полос «ESC *» режим 33 по 24 точки — без сброса принтера, подачи и отрезки; интервал строк должен быть уже равен 24.
    /// Тем же ядром QR печатается картинкой внутри текстового чека (EscPosTextReceiptPrinter.WriteQr).</summary>
    internal static void WriteEscStarBandsCore(Stream ms, int width, int height, Func<int, int, bool> isBlack)
    {
        for (var bandStart = 0; bandStart < height; bandStart += BitImageBandHeightPx)
        {
            ms.WriteByte(0x1B); // ESC
            ms.WriteByte(0x2A); // *
            ms.WriteByte(33);   // m = 24-точечная двойная плотность (3 байта на столбец)
            ms.WriteByte((byte)(width % 256));
            ms.WriteByte((byte)(width / 256));

            for (var x = 0; x < width; x++)
            {
                for (var chunk = 0; chunk < 3; chunk++)
                {
                    byte col = 0;
                    for (var bit = 0; bit < 8; bit++)
                    {
                        var y = bandStart + chunk * 8 + bit;
                        if (y >= height)
                            continue;
                        if (isBlack(x, y))
                            col |= (byte)(1 << (7 - bit));
                    }
                    ms.WriteByte(col);
                }
            }
            ms.WriteByte(0x0A); // LF — следующая полоса
        }
    }
}
