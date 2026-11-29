using FluentAssertions;
using NurMarketKassa.Services;
using SkiaSharp;
using Xunit.Abstractions;

namespace NurMarketKassa.Tests.Labels;

/// <summary>2026-11-27 (владелец, фото листа A4 «Ценники и штрихкоды» → «Печать на A4», 1.17.98): названия резались многоточием при свободном месте, цена
/// касалась рамки, третий столбец «своего формата» уходил за край листа, внутренние линии рамки были вдвое толще внешних.</summary>
public sealed class A4SheetFitTests
{
    private readonly ITestOutputHelper _out;
    public A4SheetFitTests(ITestOutputHelper output) => _out = output;

    private static readonly string[] Names =
    [
        "Торт Балкаймак малый вариант", "Торт Балкаймак большой", "Торт Каймактуу классический", "Торт Каймактуу",
        "Торт Медовый домашний", "Торт Творожный с ягодами", "Торт Творожный", "Торт клубничный нежный", "Торт сливочный"
    ];

    private static List<A4SheetItem> Items() => Names.Select((n, i) =>
        new A4SheetItem(new PriceTagData(n, "47000034713" + (60 + i), i % 2 == 0 ? "1125 сом" : "800 сом"), 1)).ToList();

    /// <summary>Сценарий с фото: свой формат 70×37, поля 10/10, крупные шрифты (название 24, цена 30), рамка.</summary>
    private static A4SheetOptions Photo(Action<A4SheetOptions>? tune = null)
    {
        var o = new A4SheetOptions
        {
            Preset = A4SheetService.CustomPreset, Columns = 3, Rows = 8, MarginTopMm = 10, MarginLeftMm = 10, CellWmm = 70, CellHmm = 37, PitchXmm = 70, PitchYmm = 37,
            Name = new A4TextStyle { SizePt = 24, Bold = true }, Price = new A4TextStyle { SizePt = 30, Bold = true }, Frame = true,
        };
        tune?.Invoke(o);
        return o;
    }

    private static bool IsDark(SKBitmap b, int x, int y) => SkiaRaster.Luminance(b.GetPixel(x, y)) < 128;

    [Fact]
    public void LongNames_AreWrapped_NotCut_WithBigFonts()
    {
        var o = Photo();
        foreach (var it in Items())
        {
            var fit = A4SheetSkia.FitCellScale(it, o, 70, 37);
            var k = fit.Name;
            k.Should().BeGreaterThan(A4SheetService.MinFitScale + 0.01, "шрифт подбирается, а не падает до минимума: " + it.Data.ProductName);
            fit.Price.Should().Be(1.0, "цену сначала не трогаем: уменьшается название");
            var innerW = (float)((70 - 2 * o.ContentPadMm) / 25.4 * 203);
            var style = new SkText("Arial", (float)(24 * k * 203 / 72.0), true);
            var lines = SkiaText.Wrap(it.Data.ProductName, innerW, style);
            lines.Count.Should().BeLessThanOrEqualTo(A4SheetService.MaxNameLines);
            string.Join(" ", lines).Should().Be(it.Data.ProductName, "название выводится целиком");
            _out.WriteLine($"{it.Data.ProductName}: k={k:0.00}, строк {lines.Count}");
        }
    }

    [Fact]
    public void Fonts_NotShrunk_WhenTheyFit()
    {
        var o = new A4SheetOptions { Columns = 3, Rows = 8 };
        var it = new A4SheetItem(new PriceTagData("Молоко 1 л", "4600682000130", "95 сом"), 1);
        var g = A4SheetService.GetGeometry(o);
        A4SheetSkia.FitCellScale(it, o, g.CellWmm, g.CellHmm).Should().Be(new A4SheetService.FitScales(1.0, 1.0));
    }

    [Fact]
    public void Content_DoesNotTouchFrame_OnAllSides()
    {
        var o = Photo();
        var geo = A4SheetService.GetGeometry(o);
        var pad = (int)Math.Round(o.ContentPadMm / 25.4 * 203);
        pad.Should().BeGreaterThanOrEqualTo(15, "с рамкой отступ содержимого от края ячейки — 2 мм");
        foreach (var it in Items())
        {
            using var bmp = A4SheetSkia.RenderCell(it, o, geo, 203);
            var stroke = (int)LabelFrameSpec.From(o).StrokePx;
            var gapPx = pad - 4; // рамка занимает stroke точек от края; между рамкой и содержимым — не меньше 4 точек пустого поля
            int Dark(int x0, int y0, int x1, int y1)
            {
                var n = 0;
                for (var y = y0; y < y1; y++)
                    for (var x = x0; x < x1; x++)
                        if (IsDark(bmp, x, y))
                            n++;
                return n;
            }
            Dark(stroke, stroke, bmp.Width - stroke, gapPx).Should().Be(0, "сверху: " + it.Data.ProductName);
            Dark(stroke, bmp.Height - gapPx, bmp.Width - stroke, bmp.Height - stroke).Should().Be(0, "снизу: " + it.Data.ProductName);
            Dark(stroke, stroke, gapPx, bmp.Height - stroke).Should().Be(0, "слева: " + it.Data.ProductName);
            Dark(bmp.Width - gapPx, stroke, bmp.Width - stroke, bmp.Height - stroke).Should().Be(0, "справа: " + it.Data.ProductName);
        }
    }

    [Fact]
    public void CustomGrid_BeyondPage_IsTrimmed_AndFlagged()
    {
        var o = Photo();
        var geo = A4SheetService.GetGeometry(o);
        geo.Columns.Should().Be(2, "10 + 3×70 = 220 мм на листе 210 мм: третий столбец не помещается");
        geo.Rows.Should().Be(7, "10 + 8×37 = 306 мм на листе 297 мм");
        A4SheetService.CustomGridOverflows(o).Should().BeTrue();
        (geo.GridLeftMm + (geo.Columns - 1) * geo.StepX + geo.CellWmm).Should().BeLessThanOrEqualTo(geo.PageWmm + 0.5);
        (geo.GridTopMm + (geo.Rows - 1) * geo.StepY + geo.CellHmm).Should().BeLessThanOrEqualTo(geo.PageHmm + 0.5);

        var fit = Photo(x => { x.MarginLeftMm = 0; x.MarginTopMm = 0.5; x.Rows = 8; });
        var g2 = A4SheetService.GetGeometry(fit);
        g2.Columns.Should().Be(3);
        g2.Rows.Should().Be(8);
        A4SheetService.CustomGridOverflows(fit).Should().BeFalse();
        A4SheetService.CustomGridOverflows(new A4SheetOptions { Columns = 3, Rows = 8 }).Should().BeFalse("обычный лист и готовые форматы считаются сами");
    }

    [Fact]
    public void Frame_InnerLines_HaveSameThicknessAsOuter()
    {
        // Ячейки встык (шаг = размер): общая граница рисуется один раз, а не двумя рамками подряд.
        var o = Photo(x => { x.MarginLeftMm = 0; x.Columns = 3; x.Rows = 3; });
        var items = A4SheetService.Expand(Items());
        using var page = A4SheetSkia.RenderPage(items, 0, o, 203);
        var geo = A4SheetService.GetGeometry(o);
        float Px(double mm) => (float)(mm / 25.4 * 203);
        // Горизонталь через середину первого ряда: толщина вертикальных линий — внешней слева и внутренней между 1 и 2 столбцом.
        var y = (int)Math.Round(Px(geo.GridTopMm + 1.0) + 2); // у самой верхней кромки ячейки, где текста точно нет
        int Run(int x0)
        {
            var n = 0;
            while (x0 + n < page.Width && IsDark(page, x0 + n, y))
                n++;
            return n;
        }
        var outer = Run(0);
        var boundary = (int)Math.Round(Px(geo.GridLeftMm + geo.StepX));
        int inner = 0;
        for (var x = boundary - 6; x < boundary + 6; x++)
            if (IsDark(page, x, y))
                inner++;
        _out.WriteLine($"внешняя линия {outer} т., внутренняя {inner} т.");
        outer.Should().BeGreaterThan(0);
        inner.Should().Be(outer, "внутренняя граница не толще внешней");
    }

    [Fact]
    public void FrameSides_OnlyOneCellDrawsSharedBorder()
    {
        var geo = A4SheetService.GetGeometry(Photo(x => { x.MarginLeftMm = 0; x.Columns = 2; x.Rows = 3; }));
        A4SheetService.FrameSidesFor(geo, 0, 0, 6).Should().Be(FrameSides.Top | FrameSides.Left);
        A4SheetService.FrameSidesFor(geo, 1, 0, 6).Should().Be(FrameSides.Top | FrameSides.Left | FrameSides.Right);
        A4SheetService.FrameSidesFor(geo, 4, 0, 6).Should().Be(FrameSides.All & ~FrameSides.Right, "последний ряд рисует нижнюю границу");
        // Соседа справа нет (последняя этикетка) — своя правая сторона нужна.
        A4SheetService.FrameSidesFor(geo, 4, 0, 5).Should().Be(FrameSides.All);
        // Лист с промежутком между ячейками: у каждой своя полная рамка.
        var gap = A4SheetService.GetGeometry(new A4SheetOptions { Columns = 3, Rows = 8, Frame = true });
        A4SheetService.FrameSidesFor(gap, 0, 0, 24).Should().Be(FrameSides.All);
    }

    [Fact]
    public void Gdi_And_Skia_FitSameFonts_Wysiwyg()
    {
        if (!OperatingSystem.IsWindows())
            return;
        Compare(_out);

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        static void Compare(ITestOutputHelper o)
        {
            var opt = Photo();
            var geo = A4SheetService.GetGeometry(opt);
            foreach (var it in Items())
            {
                var kg = A4SheetService.FitCellScale(it, opt, geo.CellWmm, geo.CellHmm);
                var ks = A4SheetSkia.FitCellScale(it, opt, geo.CellWmm, geo.CellHmm);
                o.WriteLine($"{it.Data.ProductName}: GDI {kg.Name:0.00}/{kg.Price:0.00}, Skia {ks.Name:0.00}/{ks.Price:0.00}");
                Math.Abs(kg.Name - ks.Name).Should().BeLessThan(0.16, "предпросмотр и PDF/печать подбирают шрифт почти одинаково: " + it.Data.ProductName);
            }
            using var gdi = A4SheetService.RenderPage(A4SheetService.Expand(Items()), 0, opt, 150);
            using var sk = A4SheetSkia.RenderPage(A4SheetService.Expand(Items()), 0, opt, 150);
            gdi.Width.Should().Be(sk.Width);
            gdi.Height.Should().Be(sk.Height);
        }
    }

    [Fact]
    public void Dump_Images_ForEyes()
    {
        var dir = Environment.GetEnvironmentVariable("NURMARKET_FIT_OUT");
        if (string.IsNullOrEmpty(dir))
            return;
        Directory.CreateDirectory(dir);
        var o = Photo();
        var expanded = A4SheetService.Expand(Items());
        using var page = A4SheetSkia.RenderPage(expanded, 0, o, 150);
        File.WriteAllBytes(Path.Combine(dir, "skia-page.png"), SkiaRaster.ToPng(page));
        File.WriteAllBytes(Path.Combine(dir, "photo.pdf"), A4SheetSkia.CreatePdf(Items(), o));
        if (OperatingSystem.IsWindows())
            Gdi(dir, expanded, o);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void Gdi(string dir, IReadOnlyList<A4SheetItem> expanded, A4SheetOptions o)
    {
        using var bmp = A4SheetService.RenderPage(expanded, 0, o, 150);
        bmp.Save(Path.Combine(dir, "gdi-page.png"), System.Drawing.Imaging.ImageFormat.Png);
    }
}
