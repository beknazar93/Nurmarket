using FluentAssertions;
using NurMarketKassa.Services;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace NurMarketKassa.Tests.Security;

/// <summary>2026-12-01 (1.18.0, печать/PDF бейджа кассира): сцена бейджа — имя, роль, магазин, срок и QR на месте (A4 и лента 58/80 мм), длинное имя не вылезает за лист,
/// PNG читается сканером обратно в тот же код, PDF — настоящий PDF, строки ленты для ESC/POS не содержат ничего лишнего (только QR, имя, роль, магазин, срок).</summary>
public sealed class CashierBadgeSkiaTests
{
    private const string Code = "NMBADGE:v1:a1b2c3d4e5f6:00112233445566778899aabbccddeeff";

    private static CashierBadgeCard Card(string name = "Айгерим Абдыкадырова", string role = "Кассир", string store = "Магазин «Нур»", DateTimeOffset? until = null) =>
        new(Code, name, role, store, until);

    private static string? Decode(byte[] png)
    {
        using var bmp = SKBitmap.Decode(png);
        using var gray = bmp.Copy(SKColorType.Gray8);
        var reader = new BarcodeReaderGeneric { Options = new DecodingOptions { TryHarder = true, PossibleFormats = new[] { BarcodeFormat.QR_CODE } } };
        return reader.Decode(new RGBLuminanceSource(gray.Bytes, gray.Width, gray.Height, RGBLuminanceSource.BitmapFormat.Gray8))?.Text;
    }

    public static IEnumerable<object[]> Formats() =>
    [
        [CashierBadgeFormat.A4, 58],
        [CashierBadgeFormat.Ribbon, 58],
        [CashierBadgeFormat.Ribbon, 80],
    ];

    [Theory]
    [MemberData(nameof(Formats))]
    public void Scene_HasNameRoleStoreAndQr_AllInsideThePage(CashierBadgeFormat format, int mm)
    {
        var s = CashierBadgeSkia.BuildScene(Card(until: new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero)), format, mm);
        var all = string.Join("|", s.Texts.Select(t => t.Text));
        all.Should().Contain("Айгерим").And.Contain("Кассир").And.Contain("Магазин");
        s.Qr.Width.Should().BeGreaterThan(80, "QR крупный");
        ((double)s.Qr.Width).Should().BeApproximately(s.Qr.Height, 0.01);
        foreach (var (text, box) in s.Texts)
        {
            box.Left.Should().BeGreaterThanOrEqualTo(0, text);
            box.Right.Should().BeLessThanOrEqualTo(s.Width + 0.01f, "строка не вылезает за лист: " + text);
            box.Bottom.Should().BeLessThanOrEqualTo(s.Height + 0.01f, text);
        }
        s.Qr.Left.Should().BeGreaterThanOrEqualTo(0);
        s.Qr.Right.Should().BeLessThanOrEqualTo(s.Width + 0.01f);
        s.Qr.Bottom.Should().BeLessThanOrEqualTo(s.Height + 0.01f);
        foreach (var (_, box) in s.Texts)
            box.IntersectsWith(s.Qr).Should().BeFalse("текст не лежит на QR");
        if (format == CashierBadgeFormat.Ribbon)
            ((double)s.Width).Should().BeApproximately(mm * 72.0 / 25.4, 0.1, "ширина ленты — по настройкам чековой печати");
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void LongName_IsWrappedOrCut_AndStaysInsideThePage(CashierBadgeFormat format, int mm)
    {
        var s = CashierBadgeSkia.BuildScene(Card(name: string.Concat(Enumerable.Repeat("Абдурахманов-Кыргызбаев ", 12)), role: new string('Р', 80), store: new string('М', 90)), format, mm);
        foreach (var (text, box) in s.Texts)
            box.Right.Should().BeLessThanOrEqualTo(s.Width + 0.01f, "длинное имя не вылезает: " + text);
        s.Qr.Bottom.Should().BeLessThanOrEqualTo(s.Height);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void Png_QrReadsBack_AsTheSameCode(CashierBadgeFormat format, int mm)
    {
        var png = CashierBadgeSkia.RenderPng(Card(), format, mm, dpi: 200);
        Decode(png).Should().Be(Code);
    }

    [Theory]
    [InlineData(CashierBadgeFormat.A4)]
    [InlineData(CashierBadgeFormat.Ribbon)]
    public void Pdf_IsRealPdf(CashierBadgeFormat format)
    {
        var pdf = CashierBadgeSkia.CreatePdf(Card(), format, 80);
        System.Text.Encoding.ASCII.GetString(pdf, 0, 5).Should().Be("%PDF-");
        pdf.Length.Should().BeGreaterThan(1000);
    }

    [Fact]
    public void RibbonText_HasOnlyBadgeFields_AndNoSecrets()
    {
        var text = CashierBadgeSkia.RibbonText(Card(until: null), 32);
        text.Should().Contain("Магазин").And.Contain("Айгерим").And.Contain("Кассир").And.Contain("QR\t" + Code);
        text.Should().NotContainEquivalentOf("парол").And.NotContainEquivalentOf("password").And.NotContainEquivalentOf("PIN");
        foreach (var line in text.Split('\n').Where(l => !l.StartsWith("QR\t")))
            line.Length.Should().BeLessThanOrEqualTo(32, "строка помещается в ленту 58 мм: " + line);
    }
}
