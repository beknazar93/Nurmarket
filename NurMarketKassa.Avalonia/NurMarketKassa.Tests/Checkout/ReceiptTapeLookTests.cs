using System.Text;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using Xunit;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-02 («Редактор чека»: отступы сверху и снизу прямо в редакторе): значения редактора (ReceiptTapeLook) попадают в те же настройки (ReceiptTopMarginMm / ReceiptBottomMarginMm / QR)
/// и в байты печати — 0/5/10/30 мм, текстовый и графический режим; пустое поле не меняет значение; «по умолчанию» = как у новой установки.</summary>
[Collection("UserPreferences")]
public sealed class ReceiptTapeLookTests : IDisposable
{
    private readonly ReceiptTapeLook _keep = ReceiptTapeLook.From(UserPreferences.Instance);
    private readonly string? _caption = UserPreferences.Instance.ReceiptQrCaption;

    public void Dispose()
    {
        _keep.ApplyTo(UserPreferences.Instance);
        UserPreferences.Instance.ReceiptQrCaption = _caption;
    }

    private static ReceiptPrinterSettings Cfg(string enc) => new() { Enabled = true, DevicePath = "COM1", TextEncoding = enc };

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

    private static int FeedDotsBefore(byte[] payload, int end)
    {
        var sum = 0;
        var i = end;
        while (i >= 3 && payload[i - 3] == 0x1B && payload[i - 2] == 0x4A)
        {
            sum += payload[i - 1];
            i -= 3;
        }
        return sum;
    }

    [Fact]
    public void Look_roundtrips_through_preferences_and_defaults_match_a_fresh_install()
    {
        var p = UserPreferences.Instance;
        new ReceiptTapeLook(12, 20, 2, 0, "Спасибо").ApplyTo(p);
        ReceiptTapeLook.From(p).Should().Be(new ReceiptTapeLook(12, 20, 2, 0, "Спасибо"));
        p.ReceiptTopMarginMm.Should().Be(12);
        p.ReceiptBottomMarginMm.Should().Be(20);

        new ReceiptTapeLook(99, -4, 9, 7, null).ApplyTo(p);
        ReceiptTapeLook.From(p).Should().Be(new ReceiptTapeLook(30, 0, 2, 1, null), "значения всегда в допустимых пределах");

        var fresh = ReceiptTapeLook.From(new UserPreferences());
        ReceiptTapeLook.Default.Should().Be(fresh, "«Сбросить к умолчанию» = новая установка");
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(12.4, 12)]
    [InlineData(12.5, 13)]
    [InlineData(99, 30)]
    [InlineData(-5, 0)]
    public void Field_value_is_rounded_and_clamped(double value, int expected) =>
        ReceiptMargins.Pick((decimal)value, 3).Should().Be(expected);

    [Fact]
    public void Empty_or_non_numeric_field_keeps_the_previous_value()
    {
        ReceiptMargins.Pick(null, 12).Should().Be(12);
        ReceiptMargins.Pick(null, 99).Should().Be(30, "прежнее тоже в пределах");
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 5)]
    [InlineData(10, 10)]
    [InlineData(30, 30)]
    public void Editor_values_reach_text_mode_bytes(int topMm, int bottomMm)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        new ReceiptTapeLook(topMm, bottomMm, 1, 1, null).ApplyTo(UserPreferences.Instance);
        foreach (var payload in new[]
                 {
                     EscPosTextReceiptPrinter.BuildEscPosPayload(Cfg("wpc1251"), "МАГАЗИН\nИТОГО 100", 32),
                     EscPosTextReceiptPrinter.BuildEscPosPayload(Cfg("utf8-pos"), "МАГАЗИН\nИТОГО 100", 32),
                 })
        {
            var cut = payload.Length - 4;
            payload[cut..].Should().Equal(0x1D, 0x56, 0x42, 0x00);
            FeedDotsBefore(payload, cut).Should().Be(bottomMm * 8);
            AllFeedDots(payload).Should().Be((topMm + bottomMm) * 8);
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 5)]
    [InlineData(10, 10)]
    [InlineData(30, 30)]
    public void Editor_values_reach_graphic_mode_bytes(int topMm, int bottomMm)
    {
        new ReceiptTapeLook(topMm, bottomMm, 1, 1, null).ApplyTo(UserPreferences.Instance);
        var bytes = GraphicReceiptSkia.EncodeEscStarBands(48, 48, (_, _) => false);
        var cut = bytes.Length - 4;
        bytes[cut..].Should().Equal(0x1D, 0x56, 0x42, 0x00);
        FeedDotsBefore(bytes, cut).Should().Be(bottomMm * 8);
        AllFeedDots(bytes).Should().Be((topMm + bottomMm) * 8);
    }
}
