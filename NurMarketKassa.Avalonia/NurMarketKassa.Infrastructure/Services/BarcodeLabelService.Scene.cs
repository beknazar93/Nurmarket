namespace NurMarketKassa.Services;

// 2026-10-29: Android/Linux — System.Drawing там не работает (PlatformNotSupportedException), поэтому предпросмотр штрихкода,
// этикетки и ценника был пустым. Здесь раскладка этикетки собирается как «сцена» из простых фигур (без System.Drawing),
// а рисует её Avalonia (Views.axaml/Dialogs/LabelSceneRenderer.cs). Правила раскладки те же, что в GenerateLabelBitmap
// (203 dpi, целый модуль штрих-кода, цифры под кодом, автоподбор шрифта); печать по-прежнему идёт старым путём.

/// <summary>Элемент сцены этикетки. Координаты — точки 203 dpi от левого верхнего угла.</summary>
public abstract record LabelSceneItem;

/// <summary>Залитый прямоугольник (фон акционного ценника, плашка скидки). Цвет — ARGB.</summary>
public sealed record LabelSceneRect(float X, float Y, float W, float H, uint Argb) : LabelSceneItem;

/// <summary>2026-11-27: скруглённая или пунктирная рамка этикетки — линия толщиной <paramref name="StrokePx"/> по средней линии X, Y, W, H (LabelFrameSpec).</summary>
public sealed record LabelSceneFrame(float X, float Y, float W, float H, float StrokePx, float RadiusPx, uint Argb, bool Dashed) : LabelSceneItem;

/// <summary>Текст в рамке. <paramref name="SizePt"/> &gt; 0 — ручной размер (пункты, как у System.Drawing.Font): перенос по ширине,
/// обрезка по рамке; 0 — автоподбор от <paramref name="MaxAutoPt"/> вниз до 6 пт в одну строку по центру.</summary>
/// <remarks>2026-11-28: <paramref name="MaxH"/> — сколько места по высоте от верха блока до края этикетки (0 — не ограничено): строка автоподбора не уходит за край.</remarks>
public sealed record LabelSceneText(float X, float Y, float W, float H, string Text, string Family, bool Bold, bool Italic, bool Strike,
    uint Argb, float SizePt, float MaxAutoPt, int Align = 1, int Rotation = 0, float MaxH = 0) : LabelSceneItem;

/// <summary>Штрихи или модули QR: <paramref name="Cells"/>[x, y]; у линейного кода одна строка, растянутая на <paramref name="HeightPx"/>.</summary>
public sealed record LabelSceneBars(int X, int Y, int Module, int HeightPx, bool[,] Cells) : LabelSceneItem;

/// <summary>Готовая сцена этикетки/ценника в точках 203 dpi.</summary>
public sealed record LabelScene(int WidthPx, int HeightPx, IReadOnlyList<LabelSceneItem> Items);

public static partial class BarcodeLabelService
{
    private const uint Black = 0xFF000000;

    /// <summary>Сцена этикетки по шаблону (аналог <c>GenerateLabelBitmap</c> без System.Drawing).</summary>
    public static LabelScene BuildLabelScene(
        string productName, string barcode, string? priceText, LabelTemplate template,
        string? sku = null, string? unit = null, string? storeName = null, string? variantText = null)
    {
        template = PluLabels.WithBand(template); // 2026-12-04: крупный «ПЛУ» весового товара (выключен — шаблон тот же)
        var variantElement = template.Variant;
        if (!string.IsNullOrWhiteSpace(variantText) && variantElement is not { Enabled: true })
            productName = productName + " — " + variantText!.Trim();

        var widthPx = Math.Max((int)(template.WidthMm / 25.4 * Dpi), 10);
        var heightPx = Math.Max((int)(template.HeightMm / 25.4 * Dpi), 10);
        var items = new List<LabelSceneItem>();

        // Штрих-код
        var box = template.Barcode;
        // 2026-11-28: блок штрихкода, вылезающий за этикетку, обрезается по её краю — штрихи и цифры не уходят за край (как в GDI+).
        var rect = ClampToLabel(MmToPx(box.XMm), MmToPx(box.YMm), MmToPx(box.WidthMm), MmToPx(box.HeightMm), MmToPx(template.WidthMm), MmToPx(template.HeightMm));
        if (box.Enabled && rect.W >= 4 && rect.H >= 4 && !string.IsNullOrWhiteSpace(barcode))
        {
            if (template.BarcodeFormat == LabelBarcodeFormat.QrCode)
                AddQrScene(items, rect.X, rect.Y, rect.W, rect.H, barcode, template.BarcodeMargin);
            else
            {
                var digitsHeight = template.BarcodeShowDigits ? Math.Min(rect.H * 0.22f, 16f) : 0f;
                AddLinearScene(items, rect.X, rect.Y, rect.W, rect.H, MmToPx(template.WidthMm), barcode, template.BarcodeFormat,
                    template.BarcodeMargin, digitsHeight, Math.Clamp(digitsHeight * 0.72f, 6f, 14f), template.BarcodeModuleDots);
            }
        }

        AddTextScene(items, template.ProductName, productName, false, template);
        if (!string.IsNullOrWhiteSpace(priceText))
            AddTextScene(items, template.Price, FormatPriceText(priceText!, template), true, template);
        var skuText = PrintableSku(sku, template); // 2026-11-28: «0», «00», «-» — не артикул, строка не печатается
        if (!string.IsNullOrWhiteSpace(skuText))
            AddTextScene(items, template.Sku, skuText!, false, template);
        if (!string.IsNullOrWhiteSpace(unit))
            AddTextScene(items, template.Unit, unit!, false, template);
        if (!string.IsNullOrWhiteSpace(storeName))
            AddTextScene(items, template.StoreName, storeName!, false, template);
        if (!string.IsNullOrWhiteSpace(variantText) && variantElement is { Enabled: true })
            AddTextScene(items, variantElement, variantText!.Trim(), true, template);
        AddExtrasScene(items, template, sku); // 2026-11-21; 2026-11-28: артикул — для «{артикул}» и подписи «Артикул:»: свои элементы «Редактора ценников»
        if (template.Frame) // 2026-11-19: «Рамка» по контуру этикетки; 2026-11-27: толщина, цвет, скругление, отступ, пунктир — LabelFrameSpec (как в GenerateLabelBitmap)
            LabelFrameSpec.From(template).AddScene(items, widthPx, heightPx);
        return new LabelScene(widthPx, heightPx, items);
    }

    /// <summary>2026-11-28 (фото: «Артикул: 0» срезан нижним краем этикетки): часть блока внутри этикетки. Блок, сдвинутый в редакторе за край (или оставшийся
    /// там после смены размера), раньше рисовался как есть — текст и штрихи уходили за край и обрезались принтером.</summary>
    internal static (float X, float Y, float W, float H) ClampToLabel(float x, float y, float w, float h, float labelW, float labelH)
    {
        var l = Math.Max(x, 0f);
        var t = Math.Max(y, 0f);
        var r = Math.Min(x + w, labelW);
        var b = Math.Min(y + h, labelH);
        return (l, t, Math.Max(r - l, 0f), Math.Max(b - t, 0f));
    }

    private static void AddTextScene(List<LabelSceneItem> items, LabelElementLayout box, string text, bool bold, LabelTemplate template, bool strike = false)
    {
        // 2026-11-28: блок, вылезающий за этикетку, обрезается по её краю — текст подбирается в видимую часть (как в GDI+: ClampToLabel).
        var labelW = MmToPx(template.WidthMm);
        var labelH = MmToPx(template.HeightMm);
        var rect = ClampToLabel(MmToPx(box.XMm), MmToPx(box.YMm), MmToPx(box.WidthMm), MmToPx(box.HeightMm), labelW, labelH);
        if (!box.Enabled || rect.W < 4 || rect.H < 4 || string.IsNullOrWhiteSpace(text))
            return;
        var size = ResolveFontSizePx(box, template);
        var rot = ((box.Rotation % 360) + 360) % 360;
        // 2026-11-21 («Редактор ценников»): жирность/курсив/выравнивание/поворот элемента; не заданы — как раньше. Повёрнутый на 90/270 блок
        // раскладывается в рамке «высота × ширина» вокруг того же центра (как в GDI+: DrawTextElement).
        var (x, y, w, h) = rot is 90 or 270
            ? (rect.X + rect.W / 2f - rect.H / 2f, rect.Y + rect.H / 2f - rect.W / 2f, rect.H, rect.W)
            : (rect.X, rect.Y, rect.W, rect.H);
        items.Add(new LabelSceneText(x, y, w, h, text, ResolveFontFamily(box, template), box.Bold ?? bold, box.Italic == true, strike, Black,
            size > 0 ? Math.Max((float)size, 1f) : 0f, Math.Clamp(h * 0.72f, 6f, 40f), box.Align ?? 1, rot, rot == 0 ? labelH - y : h));
    }

    /// <summary>2026-11-21: свои элементы «Редактора ценников» в сцене — тот же порядок и правила, что DrawExtras в GDI+.</summary>
    private static void AddExtrasScene(List<LabelSceneItem> items, LabelTemplate template, string? sku)
    {
        foreach (var e in template.Extras ?? new())
        {
            if (!e.Enabled)
                continue;
            var rect = (X: MmToPx(e.XMm), Y: MmToPx(e.YMm), W: MmToPx(e.WidthMm), H: MmToPx(e.HeightMm));
            switch (e.Kind)
            {
                case LabelExtraKind.Line:
                    items.Add(new LabelSceneRect(rect.X, rect.Y, Math.Max(rect.W, 1f), Math.Max(rect.H, 1f), Black));
                    break;
                case LabelExtraKind.ShopQr:
                {
                    // 2026-11-26 (отчёт «Конкуренты», п. 3): как в GDI+ (DrawExtras) — QR витрины и подпись; адреса нет — не рисуем.
                    var shopUrl = LabelExtras.ShopQrUrl(template);
                    if (shopUrl is null)
                        break;
                    var (qrBox, captionBox) = LabelExtras.ShopQrLayout(e);
                    AddQrScene(items, MmToPx(qrBox.XMm), MmToPx(qrBox.YMm), MmToPx(qrBox.WidthMm), MmToPx(qrBox.HeightMm), shopUrl, 1);
                    if (captionBox is not null)
                        AddTextScene(items, captionBox, StorefrontLink.Caption, false, template);
                    break;
                }
                case LabelExtraKind.Logo:
                {
                    var cells = LabelLogo.Cells(e.ImagePath, (int)rect.W, (int)rect.H, out var ox, out var oy);
                    if (cells is not null)
                        items.Add(new LabelSceneBars((int)rect.X + ox, (int)rect.Y + oy, 1, cells.GetLength(1), cells));
                    break;
                }
                default:
                {
                    var text = LabelExtras.TextFor(e, template, sku);
                    if (!string.IsNullOrWhiteSpace(text))
                        AddTextScene(items, e, text!, LabelExtras.IsBold(e), template, LabelExtras.IsStrike(e));
                    break;
                }
            }
        }
    }

    /// <summary>Линейный штрих-код + цифры (порт DrawLinearBlock при масштабе 1: целый модуль, центр блока).</summary>
    internal static void AddLinearScene(List<LabelSceneItem> items, float rx, float ry, float rw, float rh, float labelW, string? rawCode,
        LabelBarcodeFormat format, int quietModules, float digitsHeight, float digitsFontSize, int maxModuleDots = 0)
    {
        var plan = PlanBarcode(rawCode, format);
        if (plan.Content.Length == 0)
            return;
        var barsHeight = digitsHeight > 0 ? Math.Max(rh - digitsHeight - 2, 8f) : rh;
        var matrix = EncodeModules(plan);
        if (matrix is not null)
        {
            var m = FitLinearModule(matrix.Width, quietModules, rw, labelW);
            if (m > 0 && maxModuleDots > 0)
                m = Math.Max(1, Math.Min(m, maxModuleDots));
            if (m > 0)
            {
                var widthPx = matrix.Width * m;
                var x0 = PlaceLinear(rx + (rw - widthPx) / 2f, widthPx, m, quietModules, 0, labelW); // 2026-11-28: с тихими зонами внутри этикетки
                var cells = new bool[matrix.Width, 1];
                for (var x = 0; x < matrix.Width; x++)
                    cells[x, 0] = matrix[x, 0];
                items.Add(new LabelSceneBars(x0, (int)Math.Round(ry), m, Math.Max((int)Math.Round(barsHeight), 1), cells));
            }
        }
        if (digitsHeight > 0)
            // 2026-11-28: строка цифр — в пределах блока штрихкода (раньше на 1–3 точки ниже: у блока у нижнего края цифры срезались); не помещается — кегль меньше (LabelTextFit.Manual).
            items.Add(new LabelSceneText(rx, ry + barsHeight + 1, rw, Math.Max(rh - barsHeight - 1, 1f), plan.Content, "Consolas", false, false, false, Black,
                digitsFontSize, 0));
    }

    /// <summary>2026-11-06: сколько модулей в стороне QR для этого кода (0 — закодировать нельзя); для проверки «QR слишком мелкий».</summary>
    internal static int EncodeQrModulesForCheck(string? rawCode) =>
        EncodeModules(PlanBarcode(rawCode, LabelBarcodeFormat.QrCode))?.Width ?? 0;

    /// <summary>QR-код по центру блока (порт DrawQrBlock при масштабе 1).</summary>
    internal static void AddQrScene(List<LabelSceneItem> items, float rx, float ry, float rw, float rh, string? rawCode, int quietModules)
    {
        var matrix = EncodeModules(PlanBarcode(rawCode, LabelBarcodeFormat.QrCode));
        if (matrix is null)
            return;
        var cellsCount = matrix.Width + 2 * Math.Max(quietModules, 0);
        var m = (int)(Math.Min(rw, rh) / cellsCount);
        if (m < 1 || Math.Min(rw, rh) < cellsCount)
            return;
        var size = matrix.Width * m;
        var cells = new bool[matrix.Width, matrix.Height];
        for (var y = 0; y < matrix.Height; y++)
            for (var x = 0; x < matrix.Width; x++)
                cells[x, y] = matrix[x, y];
        items.Add(new LabelSceneBars((int)Math.Round(rx + (rw - size) / 2f), (int)Math.Round(ry + (rh - size) / 2f), m, size, cells));
    }
}
