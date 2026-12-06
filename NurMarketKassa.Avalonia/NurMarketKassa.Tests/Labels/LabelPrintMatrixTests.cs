using System.Drawing;
using System.Runtime.Versioning;
using FluentAssertions;
using NurMarketKassa.Services;
using SkiaSharp;
using Xunit.Abstractions;

namespace NurMarketKassa.Tests.Labels;

/// <summary>2026-11-28 (фото владельца: верх названия срезан, «Артикул: 0» срезан нижним краем, содержимое в углу листа): матрица печати этикеток —
/// все встроенные шаблоны и «свои» (в том числе с блоком за краем и огромным ручным шрифтом), размеры 30×20…100×150 и свои, названия от пустого до
/// 120 символов (кириллица, кыргызские буквы, эмодзи, слово без пробелов, «д/»), цены 5 … 1 299 999,00, артикул пустой/«0»/«00»/длинный, штрихкод
/// EAN-13/EAN-8/Code 128/QR/пусто, 203/300/600 dpi. Проверяется: ни одна строка текста и ни один штрих не выходит за этикетку (GDI+ — печать и
/// предпросмотр Windows; сцена Skia — Linux/Android и PDF), артикул «0» не печатается, цена и цифры под штрихкодом не обрезаются «…», длинное
/// название переносится, а не режется. Снимки части матрицы — в %TEMP%\nurmarket-label-matrix (для отчёта).</summary>
[Collection("UserPreferences")] // 2026-12-05: меняет общее состояние (настройки, язык, статические подмены) — не параллельно
public sealed class LabelPrintMatrixTests
{
    private readonly ITestOutputHelper _out;

    public LabelPrintMatrixTests(ITestOutputHelper output) => _out = output;

    public static readonly (double W, double H)[] Sizes =
    {
        (30, 20), (40, 30), (58, 30), (58, 40), (60, 40), (70, 50), (100, 150), (25, 15), (120, 80), (43, 25),
    };

    public static readonly string[] Names =
    {
        "",
        "Хлеб",
        "Молоко Простоквашино",                                               // 20
        "Шампунь ELSEVA Loreal paris д/тонких волос 400мл",                   // фото 2
        "Крем чистящий 500мл",                                                // фото 1
        "Өрүк ңыз үзүм кургатылган жемиш аралашмасы Ысык-Көл 1 кг",           // кыргызские буквы
        "Торт 🎂 шоколадный «Праздник» 1,2 кг",                                // эмодзи
        "Суперкалифраджилистикэкспиалидошесуперсловобезпробелов",             // длинное слово
        new string('Я', 10) + " " + string.Join(" ", Enumerable.Repeat("очень длинное название товара", 4)), // ~120
    };

    public static readonly string[] Prices = { "5 сом", "199.00 сом", "349,90 сом", "1 299 999,00 сом" };
    public static readonly string?[] Skus = { null, "", "0", "00", "ART-1234567890-XL-RED" };
    public static readonly (string Code, LabelBarcodeFormat Format)[] Codes =
    {
        ("8683130029459", LabelBarcodeFormat.Auto), ("96385074", LabelBarcodeFormat.Auto), ("ABC-12345", LabelBarcodeFormat.Code128),
        ("8683130029459", LabelBarcodeFormat.QrCode), ("", LabelBarcodeFormat.Auto),
    };

    /// <summary>Шаблоны: встроенные пресеты + «по умолчанию со всем включённым» + «как на фото 2» (блок артикула за нижним краем, цена 60 пт) + «Быстрая печать».</summary>
    public static IEnumerable<(string Name, Func<LabelTemplate> Build)> Templates()
    {
        foreach (var p in LabelDesignPresets.All)
            yield return (p.Id, p.Build);
        yield return ("all-on", () =>
        {
            var t = LabelTemplate.CreateDefault();
            t.Sku.Enabled = t.Unit.Enabled = t.StoreName.Enabled = true;
            LabelAutoLayout.Apply(t, LabelAutoLayout.BarcodeHeightPx(t));
            return t;
        });
        yield return ("photo2-overflow", () =>
        {
            var t = new LabelTemplate { WidthMm = 58, HeightMm = 40 };
            t.ProductName.XMm = 2; t.ProductName.YMm = 1; t.ProductName.WidthMm = 54; t.ProductName.HeightMm = 8; t.ProductName.FontSizePx = 14;
            t.Price.XMm = 2; t.Price.YMm = 9; t.Price.WidthMm = 54; t.Price.HeightMm = 12; t.Price.FontSizePx = 60;
            t.Barcode.XMm = 4; t.Barcode.YMm = 22; t.Barcode.WidthMm = 50; t.Barcode.HeightMm = 12;
            t.BarcodeShowDigits = false;
            t.Sku.Enabled = true; t.Sku.XMm = 2; t.Sku.YMm = 35.5; t.Sku.WidthMm = 54; t.Sku.HeightMm = 6; // 1,5 мм за нижним краем
            return t;
        });
        yield return ("quick-tag", () => QuickLabelPlan.BuildTemplate(QuickLabelSettings.DefaultTag()));
        yield return ("quick-label", () => QuickLabelPlan.BuildTemplate(QuickLabelSettings.DefaultLabel()));
    }

    private static LabelTemplate Sized(Func<LabelTemplate> build, double w, double h)
    {
        var t = build();
        LabelAutoLayout.ScaleToSize(t, w, h);
        return t;
    }

    private static IEnumerable<(string Tpl, LabelTemplate T, double W, double H, string Name, string Price, string? Sku, string Code)> Cases()
    {
        foreach (var (tplName, build) in Templates())
            foreach (var (w, h) in Sizes)
                for (var i = 0; i < Names.Length; i++)
                {
                    var t = Sized(build, w, h);
                    var (code, format) = Codes[i % Codes.Length];
                    t.BarcodeFormat = format;
                    t.Item = LabelExtras.Sample;
                    yield return (tplName, t, w, h, Names[i], Prices[i % Prices.Length], Skus[(i + tplName.Length) % Skus.Length], code);
                }
    }

    private const float Tol = 1.5f; // точки 203 dpi: сглаживание края буквы

    [Fact]
    public void Scene_NoTextLineAndNoBarLeavesTheLabel_AcrossTheWholeMatrix()
    {
        var failures = new List<string>();
        var count = 0;
        foreach (var c in Cases())
        {
            count++;
            var scene = BarcodeLabelService.BuildLabelScene(c.Name, c.Code, c.Price, c.T, c.Sku, "шт", "Нур Маркет");
            float lw = scene.WidthPx, lh = scene.HeightPx;
            foreach (var item in scene.Items)
            {
                switch (item)
                {
                    case LabelSceneText t when t.Rotation == 0:
                    {
                        var (_, lines, lineH) = LabelSceneSkia.Layout(t);
                        foreach (var (line, x, y, w) in lines)
                        {
                            // Ручной размер обрезается рамкой блока — видимая часть: пересечение с блоком.
                            var top = t.SizePt > 0 ? Math.Max(y, t.Y) : y;
                            var bottom = t.SizePt > 0 ? Math.Min(y + lineH, t.Y + t.H) : y + lineH;
                            if (bottom <= top)
                                continue;
                            if (x < -Tol || x + w > lw + Tol || top < -Tol || bottom > lh + Tol)
                                failures.Add($"{c.Tpl} {c.W}×{c.H} «{line}»: x={x:0.#} w={w:0.#} y={top:0.#}..{bottom:0.#} при этикетке {lw:0}×{lh:0}");
                        }
                        break;
                    }
                    case LabelSceneBars b:
                    {
                        var right = b.X + b.Cells.GetLength(0) * b.Module;
                        var bottom = b.Y + (b.Cells.GetLength(1) == 1 ? b.HeightPx : b.Cells.GetLength(1) * b.Module);
                        if (b.X < 0 || b.Y < 0 || right > lw + Tol || bottom > lh + Tol)
                            failures.Add($"{c.Tpl} {c.W}×{c.H} штрихи {b.X}..{right} × {b.Y}..{bottom} при этикетке {lw:0}×{lh:0}");
                        break;
                    }
                }
            }
        }
        _out.WriteLine($"Сцена: проверено {count} этикеток, нарушений {failures.Count}.");
        count.Should().BeGreaterThan(800);
        failures.Should().BeEmpty(string.Join(Environment.NewLine, failures.Take(30)));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void Gdi_NoTextLeavesTheLabel_AcrossTheWholeMatrix_AndDpi()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var failures = new List<string>();
        var count = 0;
        var probed = 0;
        BarcodeLabelService.TextProbe = new List<(string, RectangleF)>();
        try
        {
            foreach (var c in Cases())
            {
                foreach (var dpi in count % 7 == 0 ? new[] { 203, 300, 600 } : new[] { 203 })
                {
                    count++;
                    BarcodeLabelService.TextProbe.Clear();
                    using var bmp = BarcodeLabelService.GenerateLabelBitmap(c.Name, c.Code, c.Price, c.T, c.Sku, "шт", "Нур Маркет", dpi);
                    var lw = BarcodeLabelService.MmToPx(c.W);
                    var lh = BarcodeLabelService.MmToPx(c.H);
                    probed += BarcodeLabelService.TextProbe.Count;
                    foreach (var (text, box) in BarcodeLabelService.TextProbe)
                    {
                        if (box.Width <= 0 || box.Height <= 0)
                            continue;
                        if (box.Left < -Tol || box.Top < -Tol || box.Right > lw + Tol || box.Bottom > lh + Tol)
                            failures.Add($"{c.Tpl} {c.W}×{c.H} {dpi} dpi «{text}»: {box.Left:0.#},{box.Top:0.#}..{box.Right:0.#},{box.Bottom:0.#} при этикетке {lw:0}×{lh:0}");
                    }
                }
            }
        }
        finally
        {
            BarcodeLabelService.TextProbe = null;
        }
        _out.WriteLine($"GDI+: проверено {count} этикеток, строк текста {probed}, нарушений {failures.Count}.");
        count.Should().BeGreaterThan(1000);
        probed.Should().BeGreaterThan(count * 2, "стенд видит каждую нарисованную строку");
        failures.Should().BeEmpty(string.Join(Environment.NewLine, failures.Take(30)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("00")]
    [InlineData(" 000 ")]
    [InlineData("-")]
    public void EmptyOrZeroSku_IsNotPrintedAtAll(string? sku)
    {
        var t = LabelTemplate.CreateDefault();
        t.Sku.Enabled = true;
        LabelAutoLayout.Apply(t, LabelAutoLayout.BarcodeHeightPx(t));
        BarcodeLabelService.PrintableSku(sku, t).Should().BeNull();
        var scene = BarcodeLabelService.BuildLabelScene("Хлеб", "8683130029459", "30 сом", t, sku);
        scene.Items.OfType<LabelSceneText>().Should().NotContain(x => x.Text.Trim().Length > 0 && x.Text.Trim().All(ch => ch == '0' || ch == '-'));
        if (OperatingSystem.IsWindows())
        {
            BarcodeLabelService.TextProbe = new List<(string, RectangleF)>();
            try
            {
                using var bmp = BarcodeLabelService.GenerateLabelBitmap("Хлеб", "8683130029459", "30 сом", t, sku, null, null);
                BarcodeLabelService.TextProbe.Should().NotContain(p => p.Text.Trim().Length > 0 && p.Text.Trim().All(ch => ch == '0' || ch == '-'));
            }
            finally
            {
                BarcodeLabelService.TextProbe = null;
            }
        }
    }

    [Fact]
    public void RealSku_AndCustomSkuText_StillPrint()
    {
        var t = LabelTemplate.CreateDefault();
        t.Sku.Enabled = true;
        BarcodeLabelService.PrintableSku("A-10", t).Should().Be("A-10");
        BarcodeLabelService.PrintableSku("0100", t).Should().Be("0100");
        t.SkuCustomText = "Сезон 2026";
        BarcodeLabelService.PrintableSku("0", t).Should().Be("Сезон 2026", "свой текст шаблона печатается как раньше");
    }

    [Fact]
    public void LongName_WrapsOntoSeveralLines_InsteadOfTinyEllipsis()
    {
        var t = LabelDesignPresets.ById("shelf")!.Build(); // 58×40, название 54×8 мм
        var scene = BarcodeLabelService.BuildLabelScene(Names[3], "8683130029459", "349 сом", t);
        var name = scene.Items.OfType<LabelSceneText>().First(x => x.Text == Names[3]);
        var (style, lines, _) = LabelSceneSkia.Layout(name);
        lines.Count.Should().BeGreaterThanOrEqualTo(2, "длинное название переносится");
        string.Concat(lines.Select(l => l.Line)).Should().NotContain("…", "и не обрезается");
        (style.Px / SkiaText.PtToPx).Should().BeGreaterThan(LabelTextFit.MinAutoPt);
    }

    [Fact]
    public void ShortName_KeepsTheOldSingleLineLook()
    {
        var t = LabelTemplate.CreateDefault();
        var scene = BarcodeLabelService.BuildLabelScene("Хлеб", "8683130029459", "30 сом", t);
        var name = scene.Items.OfType<LabelSceneText>().First(x => x.Text == "Хлеб");
        var (style, lines, _) = LabelSceneSkia.Layout(name);
        lines.Should().HaveCount(1);
        (style.Px / SkiaText.PtToPx).Should().Be(name.MaxAutoPt, "короткое название — прежний наибольший кегль");
    }

    [Fact]
    public void Price_And_BarcodeDigits_AreNeverCutWithEllipsis()
    {
        var failures = new List<string>();
        foreach (var c in Cases().Where(x => x.Code.Length > 0))
        {
            var scene = BarcodeLabelService.BuildLabelScene(c.Name, c.Code, c.Price, c.T, c.Sku);
            foreach (var t in scene.Items.OfType<LabelSceneText>())
            {
                var isPrice = t.Text == BarcodeLabelService.FormatPriceText(c.Price, c.T);
                var isDigits = t.Text == c.Code && t.Family == "Consolas";
                if (!isPrice && !isDigits)
                    continue;
                var (_, lines, _) = LabelSceneSkia.Layout(t);
                if (string.Concat(lines.Select(l => l.Line)).Contains('…'))
                    failures.Add($"{c.Tpl} {c.W}×{c.H}: «{t.Text}» → «{string.Join(" | ", lines.Select(l => l.Line))}»");
            }
        }
        failures.Should().BeEmpty(string.Join(Environment.NewLine, failures.Take(20)));
    }

    [Fact]
    public void BarcodeDigits_ArePrintedUnderTheBars_ByDefault()
    {
        LabelTemplate.CreateDefault().BarcodeShowDigits.Should().BeTrue("значение по умолчанию — цифры под штрихкодом");
        var scene = BarcodeLabelService.BuildLabelScene("Хлеб", "8683130029459", "30 сом", LabelTemplate.CreateDefault());
        scene.Items.OfType<LabelSceneText>().Should().Contain(x => x.Text == "8683130029459" && x.Family == "Consolas");
    }

    [Fact]
    public void LinearBarcode_KeepsQuietZonesInsideTheLabel()
    {
        foreach (var (w, h) in Sizes)
        {
            var t = LabelTemplate.CreateDefault();
            LabelAutoLayout.ScaleToSize(t, w, h);
            t.Barcode.XMm = 0; // блок вплотную к краю — тихая зона всё равно внутри этикетки
            t.Barcode.WidthMm = w;
            var scene = BarcodeLabelService.BuildLabelScene("Хлеб", "8683130029459", "30 сом", t);
            foreach (var b in scene.Items.OfType<LabelSceneBars>())
            {
                var quiet = t.BarcodeMargin * b.Module;
                b.X.Should().BeGreaterThanOrEqualTo(quiet, $"{w}×{h}: слева тихая зона");
                (scene.WidthPx - (b.X + b.Cells.GetLength(0) * b.Module)).Should().BeGreaterThanOrEqualTo(quiet, $"{w}×{h}: справа тихая зона");
            }
        }
    }

    [Fact]
    public void PageMismatch_IsDetected_AndExplainedInFiveLanguages()
    {
        BarcodeLabelService.CheckPageSize("test-printer-matrix", 210, 297, 58, 40).Should().NotBeNull("лист A4 вместо этикетки 58×40");
        BarcodeLabelService.PageMismatchText(BarcodeLabelService.PageMismatchFor("test-printer-matrix")!)
            .Should().Be(BarcodeLabelService.SheetPrinterHint, "офисный принтер A4 — подсказка про «Печать на A4»");
        BarcodeLabelService.CheckPageSize("test-printer-matrix", 80, 297, 58, 40).Should().NotBeNull("чековый рулон 80 мм вместо этикетки");
        var text = BarcodeLabelService.PageMismatchText(BarcodeLabelService.PageMismatchFor("test-printer-matrix")!);
        text.Should().Contain("80×297").And.Contain("58×40");
        BarcodeLabelService.CheckPageSize("test-printer-matrix", 58.2, 40.1, 58, 40).Should().BeNull("совпадает с точностью до 3 мм");
        BarcodeLabelService.PageMismatchFor("test-printer-matrix").Should().BeNull("совпало — подсказка снимается");
    }

    /// <summary>Снимки части матрицы для отчёта (не проверка): GDI+ и Skia рядом.</summary>
    [Fact]
    [SupportedOSPlatform("windows")]
    public void Snapshots_ForTheReport()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-label-matrix");
        Directory.CreateDirectory(dir);
        var picks = new (string Tpl, double W, double H, int Name, string Price, string? Sku, string Code)[]
        {
            ("photo2-overflow", 58, 40, 3, "349 сом", "0", "8683130029459"),
            ("all-on", 58, 40, 4, "199.00 сом", "0", "8683130029459"),
            ("simple", 40, 30, 3, "199.00 сом", null, "8683130029459"),
            ("mini", 30, 20, 8, "1 299 999,00 сом", null, "96385074"),
            ("shelf", 58, 40, 5, "349,90 сом", "ART-1234567890-XL-RED", "8683130029459"),
            ("promo", 58, 40, 6, "349,90 сом", null, "ABC-12345"),
            ("price58x30", 58, 30, 8, "1 299 999,00 сом", null, ""),
            ("clothes", 40, 30, 7, "5 сом", "00", "8683130029459"),
            ("quick-tag", 57, 38, 3, "349 сом", null, "8683130029459"),
            ("all-on", 100, 150, 8, "1 299 999,00 сом", "ART-1", "8683130029459"),
        };
        var templates = Templates().ToDictionary(x => x.Name, x => x.Build);
        foreach (var p in picks)
        {
            var t = Sized(templates[p.Tpl], p.W, p.H);
            t.Item = LabelExtras.Sample;
            var file = $"{p.Tpl}-{p.W}x{p.H}";
            using (var gdi = BarcodeLabelService.GenerateLabelBitmap(Names[p.Name], p.Code, p.Price, t, p.Sku, "шт", "Нур Маркет", 203))
                gdi.Save(Path.Combine(dir, file + "-gdi.png"), System.Drawing.Imaging.ImageFormat.Png);
            using var sk = LabelSceneSkia.Render(BarcodeLabelService.BuildLabelScene(Names[p.Name], p.Code, p.Price, t, p.Sku, "шт", "Нур Маркет"));
            File.WriteAllBytes(Path.Combine(dir, file + "-skia.png"), SkiaRaster.ToPng(sk));
        }
        _out.WriteLine(dir);
    }
}
