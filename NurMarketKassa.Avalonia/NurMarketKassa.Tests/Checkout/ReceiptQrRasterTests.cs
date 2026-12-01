using System.Text;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using Xunit;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-01 (клиент: Xprinter XP-A160H печатал вместо QR текст «1A21C1E0;1P0https://…» — прошивка не знает GS ( k; владелец: «QR невозможно настроить», «очень большой отступ сверху и снизу»):
/// QR на ленте — только картинкой (ESC *), без родной команды и без ссылки/кода открытым текстом; размер/положение настраиваются; отступы сверху/снизу — в мм.</summary>
[Collection("UserPreferences")]
public sealed class ReceiptQrRasterTests : IDisposable
{
    private const string PhotoUrl = "https://app.nurcrm.kg/r/tRVVg2QAfP2Sh94cowMU1Byq-3ID7aKg1Q0"; // ссылка с фото клиента (56 знаков)
    private const string BadgeCode = "NMB-7Q3K9X2A-SECRET";

    private readonly int _mm = UserPreferences.Instance.ReceiptPaperWidthMm;
    private readonly (int size, int align, string? caption, int top, int bottom) _look = (UserPreferences.Instance.ReceiptQrSize, UserPreferences.Instance.ReceiptQrAlign,
        UserPreferences.Instance.ReceiptQrCaption, UserPreferences.Instance.ReceiptTopMarginMm, UserPreferences.Instance.ReceiptBottomMarginMm);

    public void Dispose()
    {
        var p = UserPreferences.Instance;
        p.ReceiptPaperWidthMm = _mm;
        (p.ReceiptQrSize, p.ReceiptQrAlign, p.ReceiptQrCaption, p.ReceiptTopMarginMm, p.ReceiptBottomMarginMm) = _look;
    }

    private static ReceiptPrinterSettings Cfg(string enc) => new() { Enabled = true, DevicePath = "COM1", TextEncoding = enc };

    private static void AssertPictureOnly(byte[] payload, params string[] secrets)
    {
        EscPosQrReader.IndexOf(payload, EscPosQrReader.NativeQr).Should().BeLessThan(0, "родная команда QR (GS ( k) не используется — XP-A160H печатал её как текст");
        EscPosQrReader.IndexOf(payload, EscPosQrReader.EscStar33).Should().BeGreaterThanOrEqualTo(0, "QR — растр ESC * 33");
        foreach (var s in secrets)
            EscPosQrReader.IndexOf(payload, Encoding.ASCII.GetBytes(s)).Should().BeLessThan(0, "ссылка/код в потоке открытым текстом не выходят");
        EscPosQrReader.IndexOf(payload, new byte[] { 0x1B, 0x40 }).Should().Be(0, "принтер сбрасывается один раз, в начале");
        EscPosQrReader.Count(payload, new byte[] { 0x1B, 0x40 }).Should().Be(1, "растр не сбрасывает принтер посреди чека");
        EscPosQrReader.Count(payload, new byte[] { 0x1D, 0x56 }).Should().Be(1, "одна отрезка");
        EscPosQrReader.IndexOf(payload, new byte[] { 0x1D, 0x56, 0x42, 0x00 }).Should().Be(payload.Length - 4, "отрезка — в самом конце");
    }

    [Theory]
    [InlineData("utf8-pos")]
    [InlineData("wpc1251")]
    [InlineData("cp866")]
    public void Receipt_link_qr_is_a_picture_only_and_reads_back(string enc)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        UserPreferences.Instance.ReceiptPaperWidthMm = 80;
        var payload = EscPosTextReceiptPrinter.BuildEscPosPayload(Cfg(enc), "МАГАЗИН\nИТОГО 100", 48, PhotoUrl);
        AssertPictureOnly(payload, PhotoUrl, "r/tRVV");
        EscPosQrReader.Read(payload).Should().ContainSingle().Which.Text.Should().Be(PhotoUrl);
    }

    [Fact]
    public void Fiscal_qr_and_cashier_badge_are_pictures_and_the_badge_code_is_not_readable_text()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        UserPreferences.Instance.ReceiptPaperWidthMm = 80;
        var fiscal = EscPosTextReceiptPrinter.BuildFiscalPayload(Cfg("wpc1251"), "ККМ ФМ 1\nQR\thttps://ekassa.example/check?id=12345678");
        AssertPictureOnly(fiscal, "ekassa.example");
        EscPosQrReader.Read(fiscal).Should().ContainSingle().Which.Text.Should().Be("https://ekassa.example/check?id=12345678");

        var card = new CashierBadgeCard(BadgeCode, "Айгерим", "Кассир", "Магазин", null);
        var ribbon = CashierBadgeSkia.RibbonText(card, 48);
        var badge = EscPosTextReceiptPrinter.BuildFiscalPayload(Cfg("wpc1251"), ribbon);
        AssertPictureOnly(badge, BadgeCode, "SECRET");
        EscPosQrReader.Read(badge).Should().ContainSingle().Which.Text.Should().Be(BadgeCode, "короткий код читается обратно");
    }

    [Fact]
    public void Shop_qr_is_a_picture_too()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        UserPreferences.Instance.ReceiptPaperWidthMm = 80;
        const string shop = "https://market.nurcrm.kg/catalog/my-shop";
        var payload = EscPosTextReceiptPrinter.BuildEscPosPayload(Cfg("wpc1251"), "МАГАЗИН\nИТОГО 100", 48, PhotoUrl, shop);
        AssertPictureOnly(payload, PhotoUrl, shop);
        EscPosQrReader.Read(payload).Select(q => q.Text).Should().Equal(PhotoUrl, shop);
    }

    [Theory]
    [InlineData(80, 576)]
    [InlineData(58, 384)]
    public void Qr_band_fits_the_paper_for_every_size_and_position(int paperMm, int maxDots)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var p = UserPreferences.Instance;
        p.ReceiptPaperWidthMm = paperMm;
        var widths = new List<int>();
        for (var size = 0; size <= 2; size++)
            for (var align = 0; align <= 2; align++)
            {
                p.ReceiptQrSize = size;
                p.ReceiptQrAlign = align;
                var q = EscPosQrReader.Read(EscPosTextReceiptPrinter.BuildEscPosPayload(Cfg("wpc1251"), "МАГАЗИН\nИТОГО 100", 32, PhotoUrl)).Should().ContainSingle().Subject;
                q.Width.Should().BeLessThanOrEqualTo(maxDots);
                q.Text.Should().Be(PhotoUrl, $"размер {size}, положение {align}");
                widths.Add(q.Width);
            }
        // слева — ровно сторона QR, справа — во всю ширину ленты: положения различаются.
        widths[2].Should().BeGreaterThan(widths[0], "справа полоса шире, чем слева");
        widths[8].Should().Be(maxDots, "справа QR прижат к краю ленты");
    }

    [Fact]
    public void Qr_that_does_not_fit_even_with_3_dots_becomes_plain_text_not_a_qr_command()
    {
        UserPreferences.Instance.ReceiptPaperWidthMm = 58;
        ReceiptPaperProfile.Dots58Override = ReceiptPaperProfile.MinDots; // узкая лента 240 точек
        try
        {
            var url = "https://app.nurcrm.kg/r/" + new string('A', 400); // ≥ 101 модуль с полем — при 3 точках шире 240
            using var s = new MemoryStream();
            EscPosTextReceiptPrinter.WriteQr(s, url);
            var bytes = s.ToArray();
            EscPosQrReader.IndexOf(bytes, EscPosQrReader.NativeQr).Should().BeLessThan(0);
            EscPosQrReader.IndexOf(bytes, EscPosQrReader.EscStar33).Should().BeLessThan(0, "картинки нет");
            EscPosQrReader.IndexOf(bytes, Encoding.ASCII.GetBytes(url)).Should().BeGreaterThanOrEqualTo(0, "ссылка — обычным текстом на ленте");
        }
        finally
        {
            ReceiptPaperProfile.Dots58Override = 0;
        }
    }

    [Fact]
    public void Qr_layout_shrinks_the_module_to_fit_and_aligns()
    {
        ReceiptQrSizes.Layout(41, 6, 1, 576).Should().Be((6, (576 - 246) / 2, 246));
        ReceiptQrSizes.Layout(41, 8, 2, 384).Should().Be((8, 384 - 328, 328));
        ReceiptQrSizes.Layout(41, 8, 0, 384).Should().Be((8, 0, 328));
        ReceiptQrSizes.Layout(129, 8, 1, 384).Should().Be((0, 0, 0), "384 / 129 = 2 — меньше трёх, не помещается");
        ReceiptQrSizes.Layout(100, 8, 1, 384).scale.Should().Be(3, "модуль уменьшается до того, что помещается");
    }

    [Fact]
    public void Qr_and_margin_settings_have_defaults_for_a_fresh_or_old_settings_file()
    {
        var fresh = new UserPreferences();
        fresh.ReceiptQrSize.Should().Be(1, "средний");
        fresh.ReceiptQrAlign.Should().Be(1, "по центру");
        fresh.ReceiptQrCaption.Should().BeNull("стандартная подпись");
        fresh.ReceiptTopMarginMm.Should().Be(0);
        fresh.ReceiptBottomMarginMm.Should().Be(8);
        ReceiptQrSizes.ModuleDots(0).Should().Be(4);
        ReceiptQrSizes.ModuleDots(1).Should().Be(6);
        ReceiptQrSizes.ModuleDots(2).Should().Be(8);
        ReceiptQrSizes.Align(7).Should().Be(1);
        ReceiptQrSizes.Caption("  ").Should().BeEmpty("пустая подпись — без подписи");
        ReceiptQrSizes.Caption("Спасибо").Should().Be("Спасибо");
        ReceiptMargins.ClampMm(-3).Should().Be(0);
        ReceiptMargins.ClampMm(99).Should().Be(30);
    }

    private static int FeedDotsBefore(byte[] payload, int end)
    {
        // ESC J n подряд непосредственно перед позицией end
        var sum = 0;
        var i = end;
        while (i >= 3 && payload[i - 3] == 0x1B && payload[i - 2] == 0x4A)
        {
            sum += payload[i - 1];
            i -= 3;
        }
        return sum;
    }

    private static int AllFeedDots(byte[] payload)
    {
        var sum = 0;
        for (var i = 0; i + 2 < payload.Length; i++)
            if (payload[i] == 0x1B && payload[i + 1] == 0x4A)
            {
                sum += payload[i + 2];
                i += 2;
            }
        return sum;
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 5)]
    [InlineData(10, 0)]
    [InlineData(30, 30)]
    [InlineData(0, 10)]
    public void Margins_text_mode_top_and_bottom_in_dots(int topMm, int bottomMm)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        UserPreferences.Instance.ReceiptTopMarginMm = topMm;
        UserPreferences.Instance.ReceiptBottomMarginMm = bottomMm;
        foreach (var payload in new[]
                 {
                     EscPosTextReceiptPrinter.BuildEscPosPayload(Cfg("wpc1251"), "МАГАЗИН\nИТОГО 100", 32),
                     EscPosTextReceiptPrinter.BuildEscPosPayload(Cfg("utf8-pos"), "МАГАЗИН\nИТОГО 100", 32),
                     EscPosTextReceiptPrinter.BuildFiscalPayload(Cfg("wpc1251"), "ФД 1\nФД 2"),
                 })
        {
            var cut = payload.Length - 4;
            payload[cut..].Should().Equal(0x1D, 0x56, 0x42, 0x00);
            FeedDotsBefore(payload, cut).Should().Be(bottomMm * 8, "8 точек = 1 мм при 203 dpi — подача перед отрезкой");
            AllFeedDots(payload).Should().Be((topMm + bottomMm) * 8, "сверху — перед первой строкой");
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 5)]
    [InlineData(10, 10)]
    [InlineData(30, 30)]
    public void Margins_graphic_mode_top_and_bottom_in_dots(int topMm, int bottomMm)
    {
        UserPreferences.Instance.ReceiptTopMarginMm = topMm;
        UserPreferences.Instance.ReceiptBottomMarginMm = bottomMm;
        var bytes = GraphicReceiptSkia.EncodeEscStarBands(48, 48, (_, _) => false);
        var cut = bytes.Length - 4;
        bytes[cut..].Should().Equal(0x1D, 0x56, 0x42, 0x00);
        FeedDotsBefore(bytes, cut).Should().Be(bottomMm * 8);
        AllFeedDots(bytes).Should().Be((topMm + bottomMm) * 8);
        EscPosQrReader.Count(bytes, EscPosQrReader.EscStar33).Should().Be(2, "48 точек — две полосы по 24");
    }

    [Fact]
    public void Margins_dots_round_and_clamp()
    {
        ReceiptMargins.MmToDots(1).Should().Be(8);
        ReceiptMargins.MmToDots(30).Should().Be(240);
        ReceiptMargins.MmToDots(31).Should().Be(240);
        using var s = new MemoryStream();
        ReceiptMargins.WriteFeedDots(s, 300);
        s.ToArray().Should().Equal(0x1B, 0x4A, 255, 0x1B, 0x4A, 45);
    }
}
