using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using ZXing;
using ZXing.Common;
using ZXing.Rendering;
using SkiaSharp;

namespace NurMarketKassa.Services;

/// <summary>Один из готовых шаблонов ценника — аналог набора шаблонов на service-online.su/forms/cenniki.</summary>
public enum PriceTagKind
{
    Simple,
    WithBarcode,
    Promotional,
    PromotionalColored,
    Detailed,
    WithQr,

    /// <summary>Свободно настраиваемый шаблон (2026-09-06) — рисуется НЕ через GenerateBitmap
    /// в этом файле, а через BarcodeLabelService.GenerateLabelBitmap по LabelTemplate,
    /// сохранённому в PriceTagTemplateStore. Значение существует только как пункт выбора в UI —
    /// вызывающий код обязан ветвиться на Custom ДО обращения к GenerateBitmap/GetDefaultSize.</summary>
    Custom,

    /// <summary>2026-11-12 (ХМ7, ТЗ хозмаг 3.5): ценник «Хозтовары» 58×40 — цена за единицу крупно («520 сом/м²») и, если у товара есть упаковка,
    /// цена за упаковку («749 сом/уп 1,44 м²»). ДОБАВЛЕН В КОНЕЦ: числа прежних значений (UserPreferences.BulkPriceTagKind) не меняются.</summary>
    HardwareUnitPack,
}

/// <summary>Целевое устройство печати ценника.</summary>
public enum PriceTagPrintTarget { Thermal, A4 }

/// <summary>Данные товара для отрисовки ценника — независимо от источника (карточка каталога).</summary>
public sealed record PriceTagData(
    string ProductName,
    string? Barcode,
    string PriceText,
    string? OldPriceText = null,
    string? DiscountText = null,
    string? Sku = null,
    string? Unit = null,
    string? Category = null,
    string? StoreName = null,
    // 2026-11-12 (ХМ7): строка «цена за упаковку» и подпись упаковки — только у вида HardwareUnitPack; у остальных null (ценники как раньше).
    string? PackPriceText = null,
    string? PackLabel = null,
    // 2026-12-04: PLU весового товара — крупная полоса «ПЛУ N» внизу ценника; null — ценник как раньше.
    int? Plu = null);

public sealed record PriceTagPrintRequest(
    PriceTagKind Kind,
    PriceTagData Data,
    double WidthMm,
    double HeightMm,
    int Copies,
    string PrinterName,
    PriceTagPrintTarget Target);

/// <summary>
/// Рендерит и печатает ценники по одному из 6 готовых шаблонов (без drag/resize-редактора —
/// в отличие от <see cref="LabelTemplate"/>, пользователь просто выбирает готовый вид).
/// Печать — либо на термопринтер этикеток (через тот же путь, что и BarcodeLabelService:
/// WinUSB/LPT/COM/raw-USB/спулер), либо на обычный офисный принтер A4 сеткой ценников на листе.
/// </summary>
public static partial class PriceTagService
{
    private static readonly Color AccentColor = Color.FromArgb(217, 63, 61);

    public static (double WidthMm, double HeightMm) GetDefaultSize(PriceTagKind kind) => kind switch
    {
        PriceTagKind.Simple => (40, 20),
        PriceTagKind.WithBarcode => (40, 30),
        PriceTagKind.Promotional => (50, 30),
        PriceTagKind.PromotionalColored => (50, 30),
        PriceTagKind.Detailed => (60, 40),
        PriceTagKind.WithQr => (40, 30),
        PriceTagKind.HardwareUnitPack => (58, 40),
        _ => (40, 30),
    };

    public static Bitmap GenerateBitmap(PriceTagKind kind, PriceTagData data, double widthMm, double heightMm) =>
        GenerateBitmap(kind, data, widthMm, heightMm, BarcodeLabelService.Dpi);

    /// <summary>То же в разрешении конкретного принтера (2026-09-28): раскладка по-прежнему в
    /// точках 203 dpi (ScaleTransform), штрих-код — точно по точкам устройства.</summary>
    internal static Bitmap GenerateBitmap(PriceTagKind kind, PriceTagData data, double widthMm, double heightMm, int dpi)
    {
        var widthPx = Math.Max((int)(widthMm / 25.4 * dpi), 10);
        var heightPx = Math.Max((int)(heightMm / 25.4 * dpi), 10);

        var bmp = new Bitmap(widthPx, heightPx);
        BarcodeLabelService.PinTextDpi(bmp); // 2026-11-08: шрифт не зависит от масштаба экрана Windows
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.White);
        if (dpi != BarcodeLabelService.Dpi)
            g.ScaleTransform(dpi / (float)BarcodeLabelService.Dpi, dpi / (float)BarcodeLabelService.Dpi);

        // 2026-12-04: есть ПЛУ — вид рисуется в уменьшенной высоте, внизу крупная полоса «ПЛУ N» (ничего не накладывается).
        var fullHeightMm = heightMm;
        if (data.Plu is > 0)
        {
            heightMm -= PluLabels.BandHeightMm(fullHeightMm);
            if (kind == PriceTagKind.PromotionalColored)
            {
                using var back = new SolidBrush(AccentColor);
                g.FillRectangle(back, 0, 0, BarcodeLabelService.MmToPx(widthMm), BarcodeLabelService.MmToPx(fullHeightMm));
            }
        }

        switch (kind)
        {
            case PriceTagKind.Simple: DrawSimple(g, data, widthMm, heightMm); break;
            case PriceTagKind.WithBarcode: DrawWithBarcode(g, data, widthMm, heightMm); break;
            case PriceTagKind.Promotional: DrawPromotional(g, data, widthMm, heightMm, colored: false); break;
            case PriceTagKind.PromotionalColored: DrawPromotional(g, data, widthMm, heightMm, colored: true); break;
            case PriceTagKind.Detailed: DrawDetailed(g, data, widthMm, heightMm); break;
            case PriceTagKind.WithQr: DrawWithQr(g, data, widthMm, heightMm); break;
            case PriceTagKind.HardwareUnitPack: DrawHardware(g, data, widthMm, heightMm); break;
        }

        if (data.Plu is > 0 and var plu)
        {
            var top = BarcodeLabelService.MmToPx(heightMm);
            var band = new RectangleF(BarcodeLabelService.MmToPx(widthMm) * 0.05f, top, BarcodeLabelService.MmToPx(widthMm) * 0.9f,
                BarcodeLabelService.MmToPx(fullHeightMm) - top);
            DrawText(g, band, PluLabels.Caption(plu), "Arial", FontStyle.Bold, kind == PriceTagKind.PromotionalColored ? Color.White : Color.Black);
        }

        return bmp;
    }

    private static void DrawSimple(Graphics g, PriceTagData data, double w, double h)
    {
        DrawText(g, Frac(w, h, 0.05, 0.06, 0.9, 0.36), data.ProductName, "Arial", FontStyle.Regular, Color.Black);
        DrawText(g, Frac(w, h, 0.05, 0.46, 0.9, 0.48), data.PriceText, "Arial", FontStyle.Bold, Color.Black);
    }

    // Блоки штрих-кода/QR у готовых шаблонов — доли размера ценника (используются и при
    // отрисовке, и в DescribeBarcodeProblem, чтобы предупреждение считалось по тому же блоку).
    private static readonly (double X, double Y, double W, double H) WithBarcodeBox = (0.05, 0.03, 0.9, 0.55);
    private static readonly (double X, double Y, double W, double H) DetailedBox = (0.05, 0.46, 0.9, 0.32);
    private static readonly (double X, double Y, double W, double H) QrBox = (0.05, 0.05, 0.48, 0.62);
    private const int PresetQuietModules = 2;
    private const int PresetQrQuietModules = 1;

    private static void DrawWithBarcode(Graphics g, PriceTagData data, double w, double h)
    {
        DrawBarcode(g, Frac(w, h, WithBarcodeBox.X, WithBarcodeBox.Y, WithBarcodeBox.W, WithBarcodeBox.H), data.Barcode, w, h);
        DrawText(g, Frac(w, h, 0.05, 0.60, 0.9, 0.18), data.ProductName, "Arial", FontStyle.Regular, Color.Black);
        DrawText(g, Frac(w, h, 0.05, 0.80, 0.9, 0.18), data.PriceText, "Arial", FontStyle.Bold, Color.Black);
    }

    private static void DrawPromotional(Graphics g, PriceTagData data, double w, double h, bool colored)
    {
        if (colored)
        {
            using var bg = new SolidBrush(AccentColor);
            g.FillRectangle(bg, 0, 0, BarcodeLabelService.MmToPx(w), BarcodeLabelService.MmToPx(h));
        }

        var textColor = colored ? Color.White : Color.Black;
        var mutedColor = colored ? Color.FromArgb(255, 255, 220, 220) : Color.DimGray;

        DrawText(g, Frac(w, h, 0.05, 0.04, 0.9, 0.20), data.ProductName, "Arial", FontStyle.Regular, textColor);

        if (!string.IsNullOrWhiteSpace(data.OldPriceText))
            DrawText(g, Frac(w, h, 0.05, 0.28, 0.55, 0.18), data.OldPriceText!, "Arial", FontStyle.Strikeout, mutedColor);

        if (!string.IsNullOrWhiteSpace(data.DiscountText))
        {
            var badgeRect = Frac(w, h, 0.62, 0.26, 0.33, 0.22);
            if (!colored)
            {
                using var badgeBrush = new SolidBrush(AccentColor);
                g.FillRectangle(badgeBrush, badgeRect.X, badgeRect.Y, badgeRect.Width, badgeRect.Height);
                DrawText(g, badgeRect, data.DiscountText!, "Arial", FontStyle.Bold, Color.White);
            }
            else
            {
                using var badgeBrush = new SolidBrush(Color.White);
                g.FillRectangle(badgeBrush, badgeRect.X, badgeRect.Y, badgeRect.Width, badgeRect.Height);
                DrawText(g, badgeRect, data.DiscountText!, "Arial", FontStyle.Bold, AccentColor);
            }
        }

        DrawText(g, Frac(w, h, 0.05, 0.52, 0.9, 0.42), data.PriceText, "Arial", FontStyle.Bold, textColor);
    }

    private static void DrawDetailed(Graphics g, PriceTagData data, double w, double h)
    {
        if (!string.IsNullOrWhiteSpace(data.StoreName))
            DrawText(g, Frac(w, h, 0.05, 0.01, 0.9, 0.10), data.StoreName!, "Arial", FontStyle.Regular, Color.DimGray);

        DrawText(g, Frac(w, h, 0.05, 0.12, 0.9, 0.20), data.ProductName, "Arial", FontStyle.Bold, Color.Black);

        if (!string.IsNullOrWhiteSpace(data.Category))
            DrawText(g, Frac(w, h, 0.05, 0.33, 0.9, 0.12), data.Category!, "Arial", FontStyle.Italic, Color.DimGray);

        DrawBarcode(g, Frac(w, h, DetailedBox.X, DetailedBox.Y, DetailedBox.W, DetailedBox.H), data.Barcode, w, h);

        if (!string.IsNullOrWhiteSpace(data.Unit))
            DrawText(g, Frac(w, h, 0.05, 0.80, 0.35, 0.18), data.Unit!, "Arial", FontStyle.Regular, Color.DimGray);

        DrawText(g, Frac(w, h, 0.42, 0.78, 0.53, 0.20), data.PriceText, "Arial", FontStyle.Bold, Color.Black);
    }

    // 2026-11-12 (ХМ7): доли блоков ценника «Хозтовары» — те же в DrawHardware и в сцене (PriceTagService.Scene.cs).
    private static readonly (double X, double Y, double W, double H) HardwareBarcodeBox = (0.05, 0.74, 0.9, 0.24);

    private static void DrawHardware(Graphics g, PriceTagData data, double w, double h)
    {
        DrawText(g, Frac(w, h, 0.05, 0.03, 0.9, 0.20), data.ProductName, "Arial", FontStyle.Bold, Color.Black);
        DrawText(g, Frac(w, h, 0.05, 0.24, 0.9, 0.30), data.PriceText, "Arial", FontStyle.Bold, Color.Black);
        if (!string.IsNullOrWhiteSpace(data.PackPriceText))
            DrawText(g, Frac(w, h, 0.05, 0.55, 0.9, 0.17), data.PackPriceText!, "Arial", FontStyle.Regular, Color.Black);
        DrawBarcode(g, Frac(w, h, HardwareBarcodeBox.X, HardwareBarcodeBox.Y, HardwareBarcodeBox.W, HardwareBarcodeBox.H), data.Barcode, w, h);
    }

    private static void DrawWithQr(Graphics g, PriceTagData data, double w, double h)
    {
        DrawQr(g, Frac(w, h, QrBox.X, QrBox.Y, QrBox.W, QrBox.H), data.Barcode);
        DrawText(g, Frac(w, h, 0.58, 0.08, 0.37, 0.50), data.ProductName, "Arial", FontStyle.Regular, Color.Black);
        DrawText(g, Frac(w, h, 0.05, 0.70, 0.9, 0.26), data.PriceText, "Arial", FontStyle.Bold, Color.Black);
    }

    private static RectangleF Frac(double widthMm, double heightMm, double x, double y, double wFrac, double hFrac)
    {
        var wPx = BarcodeLabelService.MmToPx(widthMm);
        var hPx = BarcodeLabelService.MmToPx(heightMm);
        return new RectangleF((float)(x * wPx), (float)(y * hPx), (float)(wFrac * wPx), (float)(hFrac * hPx));
    }

    private static void DrawText(Graphics g, RectangleF rect, string text, string family, FontStyle style, Color color)
    {
        if (rect.Width < 4 || rect.Height < 4 || string.IsNullOrWhiteSpace(text))
            return;
        // 2026-11-28: то же правило подбора, что у этикеток и сцены (LabelTextFit): длинное название переносится на 2–3 строки вместо «…» мелким кеглем.
        // Наибольший кегль у готовых ценников прежний — до 48 пт (у этикеток 40).
        var maxAuto = Math.Clamp(rect.Height * 0.72f, 6f, 48f);
        BarcodeLabelService.DrawTextInRect(g, rect, text, style, family, 0, 1, float.MaxValue, color, maxAuto);
    }

    /// <summary>Штрих-код и цифры под ним. Раньше — готовая картинка ZXing, вписанная в блок со
    /// сглаживанием (размытые штрихи), а код с неверной контрольной цифрой/кириллицей ронял
    /// весь ценник исключением. Теперь — BarcodeLabelService.DrawLinearBlock (см. там).</summary>
    private static void DrawBarcode(Graphics g, RectangleF rect, string? code, double tagWidthMm, double tagHeightMm)
    {
        if (rect.Width < 4 || rect.Height < 4 || string.IsNullOrWhiteSpace(code))
            return;

        var codeTextHeight = Math.Min(rect.Height * 0.2f, 14f);
        var tagRect = new RectangleF(0, 0, BarcodeLabelService.MmToPx(tagWidthMm), BarcodeLabelService.MmToPx(tagHeightMm));
        BarcodeLabelService.DrawLinearBlock(g, rect, tagRect, code, LabelBarcodeFormat.Auto, PresetQuietModules,
            codeTextHeight, Math.Clamp(codeTextHeight * 0.7f, 6f, 12f));
    }

    private static void DrawQr(Graphics g, RectangleF rect, string? code)
    {
        if (rect.Width < 4 || rect.Height < 4 || string.IsNullOrWhiteSpace(code))
            return;
        BarcodeLabelService.DrawQrBlock(g, rect, code, PresetQrQuietModules);
    }

    /// <summary>Предупреждение для окна печати ценника (null — штрих-код напечатается и
    /// прочитается как есть; у шаблонов без штрих-кода — всегда null).</summary>
    public static string? DescribeBarcodeProblem(PriceTagKind kind, string? barcode, double widthMm, double heightMm) => kind switch
    {
        PriceTagKind.WithBarcode => BarcodeLabelService.DescribeBarcodeProblem(barcode, LabelBarcodeFormat.Auto,
            widthMm * WithBarcodeBox.W, heightMm * WithBarcodeBox.H, widthMm, PresetQuietModules),
        PriceTagKind.Detailed => BarcodeLabelService.DescribeBarcodeProblem(barcode, LabelBarcodeFormat.Auto,
            widthMm * DetailedBox.W, heightMm * DetailedBox.H, widthMm, PresetQuietModules),
        PriceTagKind.WithQr => BarcodeLabelService.DescribeBarcodeProblem(barcode, LabelBarcodeFormat.QrCode,
            widthMm * QrBox.W, heightMm * QrBox.H, widthMm, PresetQrQuietModules),
        PriceTagKind.HardwareUnitPack => BarcodeLabelService.DescribeBarcodeProblem(barcode, LabelBarcodeFormat.Auto,
            widthMm * HardwareBarcodeBox.W, heightMm * HardwareBarcodeBox.H, widthMm, PresetQuietModules),
        _ => null,
    };

    /// <summary>Список принтеров — тот же полный список (спулер + WinUSB + raw-USB + LPT + COM),
    /// что и у этикеток; для печати на A4 имеет смысл выбирать только спулерные принтеры,
    /// но сузить список тут не пытаемся — обычный офисный принтер почти всегда в спулере.</summary>
    public static IReadOnlyList<DiscoveredPrinter> GetAvailablePrinters() => PrinterDiscoveryService.Discover();

    public static LabelPrintResult Print(PriceTagPrintRequest request) => request.Target switch
    {
        // 2026-11-01: очередь принтера этикеток — своя, не общая с чеками.
        PriceTagPrintTarget.Thermal => LabelPrinterSelector.RunQueued(request.PrinterName, () => PrintThermal(request)),
        PriceTagPrintTarget.A4 => PrintA4(request),
        _ => LabelPrintResult.Failed,
    };

    private static LabelPrintResult PrintThermal(PriceTagPrintRequest request)
    {
        // 2026-11-06 (В18, А4-08): на Linux и Android спулера Windows и System.Drawing нет — ценник рисуется Skia и уходит принтеру командами.
        if (BarcodeLabelService.IsRawDevicePath(request.PrinterName) || !OperatingSystem.IsWindows())
        {
            BarcodeLabelService.ClearPartial(request.PrinterName);
            try
            {
                if (OperatingSystem.IsWindows())
                    SendRawTagGdi(request);
                else
                {
                    using var skTag = LabelSceneSkia.Render(BuildScene(request.Kind, request.Data, request.WidthMm, request.HeightMm));
                    BarcodeLabelService.SendRawLabel(request.PrinterName, skTag, request.WidthMm, request.HeightMm, request.Copies);
                }
                return LabelPrintResult.Success;
            }
            catch (LabelSendException ex)
            {
                BarcodeLabelService.ReportPartial(request.PrinterName, ex.Sent, ex.Total);
                PosLogger.Log($"Price tag raw device print interrupted: sent {ex.Sent} of {ex.Total}; no automatic retry.", "ERROR");
                return LabelPrintResult.PartiallySent;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Price tag raw device print failed: {ex}", "ERROR");
                return LabelPrintResult.Failed;
            }
        }

        try
        {
            if (!BarcodeLabelService.IsInstalledPrinter(request.PrinterName)) // 2026-11-28: список принтеров помнится 15 с (пачка ценников)
            {
                PosLogger.Log($"Price tag print: printer not found '{request.PrinterName}'", "WARNING");
                return LabelPrintResult.PrinterNotFound;
            }

            using var doc = CreateThermalDocument(request);
            doc.Print();
            return LabelPrintResult.Success;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Price tag print failed: {ex}", "ERROR");
            return LabelPrintResult.Failed;
        }
    }

    /// <summary>Windows: растр ценника GDI+ (как раньше) → задание принтеру этикеток. Отдельный метод — JIT не трогает System.Drawing на Linux/Android.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void SendRawTagGdi(PriceTagPrintRequest request)
    {
        using var tag = GenerateBitmap(request.Kind, request.Data, request.WidthMm, request.HeightMm);
        // 2026-10-01: язык принтера, зазор и сдвиг — из калибровки этикеток (BarcodeLabelService).
        BarcodeLabelService.SendRawLabel(request.PrinterName, tag, request.WidthMm, request.HeightMm, request.Copies);
    }

    /// <summary>Документ печати ценника на термопринтер через спулер Windows. Вынесен отдельно,
    /// чтобы проверочный стенд мог прогнать ровно этот путь в картинку без настоящей печати.</summary>
    internal static PrintDocument CreateThermalDocument(PriceTagPrintRequest request)
    {
        var copiesRemaining = Math.Clamp(request.Copies, 1, 99);
        Bitmap? tag = null;
        var tagDpi = 0;

        var doc = new PrintDocument();
        doc.Disposed += (_, _) => tag?.Dispose();
        doc.PrinterSettings.PrinterName = request.PrinterName;
        doc.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
        BarcodeLabelService.ApplyLabelPageSize(doc, request.WidthMm, request.HeightMm);
        (float X, float Y) margins = default;
        doc.PrintPage += (_, e) =>
        {
            var g = e.Graphics!;
            // Раньше: DrawImage(tag, 0, 0, tag.Width, tag.Height) — пиксели 203 dpi как единицы
            // страницы (1/100 дюйма), ценник 40 мм выходил шириной 81 мм и обрезался. Теперь —
            // в разрешении принтера и точка-в-точку.
            if (tag is null)
            {
                tagDpi = BarcodeLabelService.RenderDpiFor(g.DpiX);
                tag = GenerateBitmap(request.Kind, request.Data, request.WidthMm, request.HeightMm, tagDpi);
                // 2026-11-28: поля принтера — один раз на задание (каждое чтение HardMarginX/Y открывает контекст драйвера); проверка бумаги драйвера.
                margins = BarcodeLabelService.HardMargins(e); // 2026-11-08: ценник от края бумаги, а не от печатной области драйвера
                BarcodeLabelService.CheckPageSize(e, request.PrinterName, request.WidthMm, request.HeightMm);
            }
            BarcodeLabelService.DrawOnPrinterPage(g, tag, UserPreferences.Instance.LabelOffsetXMm, UserPreferences.Instance.LabelOffsetYMm, tagDpi, margins.X, margins.Y);
            copiesRemaining--;
            e.HasMorePages = copiesRemaining > 0;
        };
        return doc;
    }

    /// <summary>Печать сеткой ценников на обычном листе A4 через спулер Windows — сводится к
    /// пакетной печати одного элемента (см. PrintBatchA4, которую использует и массовая печать
    /// для склада — Warehouse → "🏷 Массовая печать ценников").</summary>
    private static LabelPrintResult PrintA4(PriceTagPrintRequest request) =>
        PrintBatchA4(new[] { (request.Kind, request.Data, request.Copies) }, request.WidthMm, request.HeightMm, request.PrinterName);

    /// <summary>Печать ценников для НЕСКОЛЬКИХ разных товаров за один проход — по одному шаблону
    /// и размеру на всех, но с собственными данными (название/цена/штрих-код) у каждого. На
    /// термопринтере — просто последовательность отдельных этикеток; на A4 — общая сетка на
    /// листах, чтобы не тратить страницу на каждый товар отдельно.</summary>
    public static LabelPrintResult PrintBatch(
        IReadOnlyList<(PriceTagKind Kind, PriceTagData Data, int Copies)> items,
        double widthMm, double heightMm, string printerName, PriceTagPrintTarget target)
    {
        if (items.Count == 0)
            return LabelPrintResult.Failed;

        if (target == PriceTagPrintTarget.A4)
            return PrintBatchA4(items, widthMm, heightMm, printerName);

        foreach (var item in items)
        {
            var result = Print(new PriceTagPrintRequest(item.Kind, item.Data, widthMm, heightMm, item.Copies, printerName, target));
            if (result != LabelPrintResult.Success)
                return result; // печать уже частично прошла — сообщаем причину остановки вызывающему коду
        }
        return LabelPrintResult.Success;
    }

    private static LabelPrintResult PrintBatchA4(
        IReadOnlyList<(PriceTagKind Kind, PriceTagData Data, int Copies)> items,
        double widthMm, double heightMm, string printerName)
    {
        // 2026-11-06 (В18, АЛ-5): Linux/macOS — сетка ценников в PDF (Skia) и печать через CUPS.
        if (!OperatingSystem.IsWindows())
        {
            var scenes = new List<Func<LabelScene>>();
            foreach (var item in items)
            {
                var (kind, data) = (item.Kind, item.Data);
                for (var i = 0; i < Math.Clamp(item.Copies, 1, 99); i++)
                    scenes.Add(() => BuildScene(kind, data, widthMm, heightMm));
            }
            return PrintTagsViaCups(scenes, widthMm, heightMm, printerName);
        }
        if (!RawPrinterHelper.GetInstalledPrinterNames()
                .Any(p => string.Equals(p, printerName, StringComparison.OrdinalIgnoreCase)))
        {
            PosLogger.Log($"Price tag batch A4 print: printer not found '{printerName}'", "WARNING");
            return LabelPrintResult.PrinterNotFound;
        }

        try
        {
            using var doc = CreateBatchA4Document(items, widthMm, heightMm, printerName);
            if (doc is null)
                return LabelPrintResult.Failed;
            doc.Print();
            return LabelPrintResult.Success;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Price tag batch A4 print failed: {ex}", "ERROR");
            return LabelPrintResult.Failed;
        }
    }

    private static LabelPrintResult PrintTagsViaCups(List<Func<LabelScene>> scenes, double widthMm, double heightMm, string printerName)
    {
        try
        {
            if (!CupsPrintService.IsAvailable || scenes.Count == 0)
                return LabelPrintResult.Failed;
            return CupsPrintService.PrintPdf(printerName, PriceTagSheetSkia.CreatePdf(scenes, widthMm, heightMm), 1, "NurCRM price tags");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Price tag A4 print (CUPS) failed: {ex}", "ERROR");
            return LabelPrintResult.Failed;
        }
    }

    internal static PrintDocument? CreateBatchA4Document(
        IReadOnlyList<(PriceTagKind Kind, PriceTagData Data, int Copies)> items,
        double widthMm, double heightMm, string printerName)
    {
        // Каждая печатаемая копия — отдельный элемент сетки (тиражи и данные у товаров разные).
        // Картинка рисуется только в момент печати своей страницы и в разрешении принтера:
        // раньше все ценники заранее лежали в памяти битмапами 203 dpi.
        var tags = new List<Func<int, Bitmap>>();
        foreach (var item in items)
        {
            var copies = Math.Clamp(item.Copies, 1, 99);
            var (kind, data) = (item.Kind, item.Data);
            for (var i = 0; i < copies; i++)
                tags.Add(dpi => GenerateBitmap(kind, data, widthMm, heightMm, dpi));
        }
        return tags.Count == 0 ? null : CreateA4GridDocument(tags, widthMm, heightMm, printerName);
    }

    private static PrintDocument CreateA4GridDocument(List<Func<int, Bitmap>> tags, double widthMm, double heightMm, string printerName)
    {
        const double marginMm = 8;
        const double gapMm = 3;
        const double pageWidthMm = 210;
        const double pageHeightMm = 297;

        var (left, top) = (marginMm, marginMm);
        var columns = 1;
        var rows = 1;
        var perPage = 1;
        void Fit(PrinterMargins? pm)
        {
            // 2026-11-28 (Epson A4: снизу непечатное поле ~14 мм — нижний ряд ценников срезался): поля листа не меньше полей принтера + 0,5 мм;
            // число рядов и столбцов — по печатной области. У принтеров с полями до 7,5 мм раскладка прежняя.
            double M(double v) => Math.Max(marginMm, double.IsFinite(v) && v > 0 ? Math.Min(v, 40) + 0.5 : 0);
            var p = pm ?? default;
            left = M(p.LeftMm);
            top = M(p.TopMm);
            var usableWidthMm = pageWidthMm - left - M(p.RightMm);
            var usableHeightMm = pageHeightMm - top - M(p.BottomMm);
            columns = Math.Max(1, (int)((usableWidthMm + gapMm) / (widthMm + gapMm)));
            rows = Math.Max(1, (int)((usableHeightMm + gapMm) / (heightMm + gapMm)));
            perPage = columns * rows;
        }
        Fit(null);
        var fitted = false;

        var index = 0;
        var doc = new PrintDocument();
        doc.PrinterSettings.PrinterName = printerName;
        doc.DefaultPageSettings.PaperSize = A4SheetService.ResolveA4Paper(doc, (int)(pageWidthMm / 25.4 * 100), (int)(pageHeightMm / 25.4 * 100));
        doc.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);

        doc.PrintPage += (_, e) =>
        {
            var g = e.Graphics!;
            // Раньше координаты считались в точках принтера (g.DpiX, 600 dpi), а страница принтера
            // меряется в 1/100 дюйма — на A4 ценник выходил в 6 раз крупнее и один занимал лист.
            // Теперь позиции в мм, картинка — в разрешении принтера, точка-в-точку.
            var renderDpi = BarcodeLabelService.RenderDpiFor(g.DpiX);
            var (hx, hy) = BarcodeLabelService.HardMargins(e); // 2026-11-08: сетка от края листа, как в предпросмотре
            if (!fitted)
            {
                fitted = true;
                Fit(A4SheetService.MarginsOf(e.PageSettings));
            }
            var onThisPage = Math.Min(tags.Count - index, perPage);
            for (var i = 0; i < onThisPage; i++)
            {
                var col = i % columns;
                var row = i / columns;
                using var tag = tags[index + i](renderDpi);
                BarcodeLabelService.DrawOnPrinterPage(g, tag,
                    left + col * (widthMm + gapMm), top + row * (heightMm + gapMm), renderDpi, hx, hy);
            }

            index += onThisPage;
            e.HasMorePages = index < tags.Count;
        };
        return doc;
    }

    /// <summary>Печать пачки ценников по ОДНОМУ пользовательскому шаблону этикетки (LabelTemplate)
    /// вместо готового PriceTagKind — используется, когда в диалоге печати ценника выбран пункт
    /// "Пользовательский шаблон" (2026-09-06). Category/OldPriceText/DiscountText из PriceTagData
    /// просто не используются — как и остальные поля вне полей самого LabelTemplate.</summary>
    public static LabelPrintResult PrintBatchCustomTemplate(
        IReadOnlyList<(PriceTagData Data, int Copies)> items,
        LabelTemplate template, string printerName, PriceTagPrintTarget target)
    {
        if (items.Count == 0)
            return LabelPrintResult.Failed;

        if (target == PriceTagPrintTarget.A4)
            return PrintBatchA4CustomTemplate(items, template, printerName);

        foreach (var item in items)
        {
            var request = new LabelPrintRequest(
                item.Data.ProductName, item.Data.Barcode ?? "", item.Data.PriceText, item.Copies,
                printerName, TemplateFor(template, item.Data), item.Data.Sku, item.Data.Unit, item.Data.StoreName);
            var result = BarcodeLabelService.Print(request);
            if (result != LabelPrintResult.Success)
                return result; // печать уже частично прошла — сообщаем причину остановки вызывающему коду
        }
        return LabelPrintResult.Success;
    }

    /// <summary>2026-12-04: свой шаблон ценника для товара с ПЛУ — крупная полоса «ПЛУ» (или свой элемент «ПЛУ» шаблона); без ПЛУ шаблон тот же.</summary>
    internal static LabelTemplate TemplateFor(LabelTemplate template, PriceTagData data)
    {
        if (data.Plu is not > 0)
            return template;
        var copy = template.Clone();
        copy.PluBand = true;
        copy.Item = (copy.Item ?? new LabelItemData()) with { Plu = data.Plu };
        return copy;
    }

    /// <summary>Копия <see cref="PrintBatchA4"/> — та же сетка/поля/зазоры/спулерная печать,
    /// только источник битмапа — BarcodeLabelService.GenerateLabelBitmap по шаблону вместо
    /// GenerateBitmap по PriceTagKind. Осознанное дублирование вместо обобщения существующего
    /// стабильного кинд-пути через делегат/enum.</summary>
    private static LabelPrintResult PrintBatchA4CustomTemplate(
        IReadOnlyList<(PriceTagData Data, int Copies)> items, LabelTemplate template, string printerName)
    {
        // 2026-11-06 (В18, АЛ-5): Linux/macOS — сетка этикеток в PDF (Skia) и печать через CUPS.
        if (!OperatingSystem.IsWindows())
        {
            var scenes = new List<Func<LabelScene>>();
            foreach (var item in items)
            {
                var data = item.Data;
                for (var i = 0; i < Math.Clamp(item.Copies, 1, 99); i++)
                    scenes.Add(() => BarcodeLabelService.BuildLabelScene(data.ProductName, data.Barcode ?? "", data.PriceText, TemplateFor(template, data), data.Sku, data.Unit, data.StoreName));
            }
            return PrintTagsViaCups(scenes, template.WidthMm, template.HeightMm, printerName);
        }
        if (!RawPrinterHelper.GetInstalledPrinterNames()
                .Any(p => string.Equals(p, printerName, StringComparison.OrdinalIgnoreCase)))
        {
            PosLogger.Log($"Price tag batch A4 (custom template) print: printer not found '{printerName}'", "WARNING");
            return LabelPrintResult.PrinterNotFound;
        }

        try
        {
            using var doc = CreateBatchA4CustomTemplateDocument(items, template, printerName);
            if (doc is null)
                return LabelPrintResult.Failed;
            doc.Print();
            return LabelPrintResult.Success;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Price tag batch A4 (custom template) print failed: {ex}", "ERROR");
            return LabelPrintResult.Failed;
        }
    }

    internal static PrintDocument? CreateBatchA4CustomTemplateDocument(
        IReadOnlyList<(PriceTagData Data, int Copies)> items, LabelTemplate template, string printerName)
    {
        var tags = new List<Func<int, Bitmap>>();
        foreach (var item in items)
        {
            var copies = Math.Clamp(item.Copies, 1, 99);
            var data = item.Data;
            for (var i = 0; i < copies; i++)
                tags.Add(dpi => BarcodeLabelService.GenerateLabelBitmap(
                    data.ProductName, data.Barcode ?? "", data.PriceText, TemplateFor(template, data),
                    data.Sku, data.Unit, data.StoreName, dpi));
        }
        return tags.Count == 0 ? null : CreateA4GridDocument(tags, template.WidthMm, template.HeightMm, printerName);
    }
}
