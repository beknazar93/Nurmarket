using System.Linq;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Labels;

/// <summary>2026-12-07 (владелец: «добавь редактор размера текстов шрифтов короче полный редактор»): свой кегль цифр под штрихкодом и числа «ПЛУ крупно».
/// 0 — как раньше и в файл шаблона не пишется (прежние шаблоны не меняются); заданный — доходит до печати.</summary>
public sealed class LabelFontsTests
{
    [Fact]
    public void Defaults_AreAsBefore_AndNotWrittenToTheFile()
    {
        var t = new LabelTemplate();
        JsonSerializer.Serialize(t).Should().NotContain("BarcodeDigitsFontPx").And.NotContain("PluBandFontPx");
        var (height, font) = BarcodeLabelService.DigitsBand(t, 100f);
        (height, font).Should().Be((16f, 16f * 0.72f));
    }

    [Fact]
    public void OwnSizes_SurviveSaveAndClone()
    {
        var t = new LabelTemplate { BarcodeDigitsFontPx = 18, PluBandFontPx = 40 };
        var back = JsonSerializer.Deserialize<LabelTemplate>(JsonSerializer.Serialize(t))!;
        (back.BarcodeDigitsFontPx, back.PluBandFontPx).Should().Be((18d, 40d));
        (t.Clone().BarcodeDigitsFontPx, t.Clone().PluBandFontPx).Should().Be((18d, 40d));
    }

    [Fact]
    public void DigitsSize_GrowsTheDigitsLine_ButBarsKeepAtLeastHalfOfTheBlock()
    {
        var t = new LabelTemplate { BarcodeDigitsFontPx = 18 };
        BarcodeLabelService.DigitsBand(t, 120f).Should().Be((18f * 1.6f, 18f));
        BarcodeLabelService.DigitsBand(t, 40f).Height.Should().Be(20f);
        t.BarcodeShowDigits = false;
        BarcodeLabelService.DigitsBand(t, 120f).Height.Should().Be(0f);
    }

    [Fact]
    public void DigitsSize_ReachesThePrintedScene()
    {
        static float Size(double px)
        {
            var t = new LabelTemplate { WidthMm = 58, HeightMm = 40, BarcodeDigitsFontPx = px };
            t.Barcode.HeightMm = 20;
            t.Barcode.WidthMm = 50;
            var scene = BarcodeLabelService.BuildLabelScene("Молоко", "4870145004807", "65,00 сом", t);
            return scene.Items.OfType<LabelSceneText>().Single(i => i.Text == "4870145004807").SizePt;
        }

        Size(20).Should().BeGreaterThan(Size(0));
        Size(6).Should().BeLessThan(Size(0));
    }
}
