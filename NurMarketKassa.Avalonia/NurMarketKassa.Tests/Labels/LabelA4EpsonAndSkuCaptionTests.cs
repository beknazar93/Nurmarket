using System.Drawing;
using System.Runtime.Versioning;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Labels;

/// <summary>2026-11-28 (ответы владельца: ценник с «Артикул: 0» напечатан из кассы; принтер на фото 1 — Epson A4): подпись артикула в своём тексте шаблона
/// не печатается у товара без артикула; сетка листа A4 и сетка «Ценники A4» не заходят в непечатные поля Epson (3/3/3/14 мм).</summary>
[Collection("UserPreferences")] // 2026-12-05: меняет общее состояние (настройки, язык, статические подмены) — не параллельно
public sealed class LabelA4EpsonAndSkuCaptionTests
{
    private static readonly PrinterMargins Epson = new(3, 3, 3, 14);

    [Theory]
    [InlineData("Артикул: 0", "0", null)]
    [InlineData("Артикул: 0", null, null)]
    [InlineData("Артикул:", "", null)]
    [InlineData("артикул №", "00", null)]
    [InlineData("Арт. {артикул}", "0", null)]
    [InlineData("SKU: -", "-", null)]
    [InlineData("Артикул: 0", "A-12", "Артикул: A-12")]
    [InlineData("Артикул:", "A-12", "Артикул:")]
    [InlineData("Арт. {артикул}", "A-12", "Арт. A-12")]
    [InlineData("Акция!", "0", "Акция!")]
    [InlineData("Артикул: 123", "0", "Артикул: 123")] // свой постоянный текст владельца — как написан
    public void SkuCaption_InOwnTemplateText_FollowsTheProductArticle(string text, string? sku, string? expected) =>
        LabelExtras.ApplySku(text, sku).Should().Be(expected);

    [Fact]
    public void FreeText_And_ReplaceText_WithArticleCaption_AreNotPrinted_ForZeroArticle()
    {
        var t = LabelTemplate.CreateDefault();
        t.Sku.Enabled = true;
        t.SkuCustomText = "Артикул: 0";
        t.Extras.Add(new LabelCustomElement { Kind = LabelExtraKind.FreeText, Text = "Артикул:", Enabled = true, XMm = 2, YMm = 0, WidthMm = 20, HeightMm = 4 });
        foreach (var sku in new[] { "0", "00", "", null, "-" })
        {
            var scene = BarcodeLabelService.BuildLabelScene("Шампунь", "8683130029459", "349 сом", t, sku);
            scene.Items.OfType<LabelSceneText>().Should().NotContain(x => x.Text.Contains("Артикул"), $"артикул «{sku}»");
            if (OperatingSystem.IsWindows())
            {
                BarcodeLabelService.TextProbe = new List<(string, RectangleF)>();
                try
                {
                    using var bmp = BarcodeLabelService.GenerateLabelBitmap("Шампунь", "8683130029459", "349 сом", t, sku, null, null);
                    BarcodeLabelService.TextProbe.Should().NotContain(p => p.Text.Contains("Артикул"));
                }
                finally
                {
                    BarcodeLabelService.TextProbe = null;
                }
            }
        }
        var withSku = BarcodeLabelService.BuildLabelScene("Шампунь", "8683130029459", "349 сом", t, "EL-400");
        withSku.Items.OfType<LabelSceneText>().Should().Contain(x => x.Text == "Артикул: EL-400");
    }

    [Theory]
    [InlineData(3, 8, false, "")]
    [InlineData(4, 10, false, "")]
    [InlineData(2, 6, true, "")]
    [InlineData(5, 13, false, "Заголовок листа")]
    public void A4Grid_AllCellsInsideTheEpsonPrintableArea(int cols, int rows, bool landscape, string title)
    {
        var o = new A4SheetOptions { Columns = cols, Rows = rows, Landscape = landscape, Title = title };
        var before = A4SheetService.GetGeometry(o);
        var geo = A4SheetService.GetGeometry(o, Epson);
        geo.PerPage.Should().Be(before.PerPage, "ячеек на листе столько же");
        A4SheetService.CellsOutsidePrintable(geo, Epson).Should().BeFalse();
        for (var r = 0; r < geo.Rows; r++)
            for (var c = 0; c < geo.Columns; c++)
            {
                var x = geo.GridLeftMm + c * geo.StepX;
                var y = geo.GridTopMm + r * geo.StepY;
                x.Should().BeGreaterThanOrEqualTo(Epson.LeftMm);
                y.Should().BeGreaterThanOrEqualTo(Epson.TopMm);
                (x + geo.CellWmm).Should().BeLessThanOrEqualTo(geo.PageWmm - Epson.RightMm + 0.01);
                (y + geo.CellHmm).Should().BeLessThanOrEqualTo(geo.PageHmm - Epson.BottomMm + 0.01, $"ряд {r + 1} не в нижнем поле Epson");
            }
        // Без полей принтера (или с полями до 7,5 мм) — раскладка прежняя.
        A4SheetService.GetGeometry(o, new PrinterMargins(4, 4, 4, 4)).Should().Be(before);
        before.GridTopMm.Should().Be(A4SheetService.MarginMm + before.HeaderHeightMm);
    }

    [Fact]
    public void A4Grid_PresetSticker_IntoBottomMargin_IsReported()
    {
        // Готовый формат самоклеящегося листа до самого края — двигать нельзя (вырубка), но предупреждение есть.
        var preset = A4SheetService.Formats.First();
        var o = new A4SheetOptions { Preset = preset.Key };
        var geo = A4SheetService.GetGeometry(o, Epson);
        var bottom = geo.GridTopMm + (geo.Rows - 1) * geo.StepY + geo.CellHmm;
        A4SheetService.CellsOutsidePrintable(geo, Epson).Should().Be(bottom > 297 - 14 + 0.3 || geo.GridTopMm < 3 - 0.3 || geo.GridLeftMm < 3 - 0.3);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void A4Grid_RasterWithEpsonMargins_HasNoInkInTheUnprintableBands()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var o = new A4SheetOptions { Columns = 3, Rows = 8 };
        var items = Enumerable.Range(0, 24).Select(i => new A4SheetItem(new PriceTagData("Товар " + i, "8683130029459", "199 сом"), 1)).ToList();
        const int dpi = 100;
        using var page = A4SheetService.RenderPage(A4SheetService.Expand(items), 0, o, dpi, Epson);
        int Px(double mm) => (int)Math.Round(mm / 25.4 * dpi);
        bool Ink(int x0, int y0, int x1, int y1)
        {
            for (var y = Math.Max(0, y0); y < Math.Min(page.Height, y1); y++)
                for (var x = Math.Max(0, x0); x < Math.Min(page.Width, x1); x++)
                    if (page.GetPixel(x, y).R < 200)
                        return true;
            return false;
        }
        Ink(0, page.Height - Px(14), page.Width, page.Height).Should().BeFalse("в нижнем поле Epson (14 мм) ничего нет");
        Ink(0, 0, page.Width, Px(3)).Should().BeFalse("в верхнем поле ничего нет");
        Ink(0, 0, Px(3), page.Height).Should().BeFalse("в левом поле ничего нет");
        Ink(page.Width - Px(3), 0, page.Width, page.Height).Should().BeFalse("в правом поле ничего нет");
        Ink(Px(10), Px(10), page.Width - Px(10), page.Height - Px(20)).Should().BeTrue("этикетки нарисованы");
    }

    [Fact]
    public void SheetPrinter_HintIsSpecific_AndOnlyForSheetPaper()
    {
        BarcodeLabelService.IsSheetSize(210, 297).Should().BeTrue();
        BarcodeLabelService.IsSheetSize(215.9, 279.4).Should().BeTrue("Letter");
        BarcodeLabelService.IsSheetSize(58, 40).Should().BeFalse();
        BarcodeLabelService.IsSheetSize(80, 297).Should().BeFalse("чековый рулон");
        BarcodeLabelService.SheetPrinterHint.Should().Contain("A4");
    }
}
