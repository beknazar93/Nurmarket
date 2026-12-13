using FluentAssertions;
using NurMarketKassa.Services;
using ZXing;
using ZXing.Common;

namespace NurMarketKassa.Tests.Hardware;

/// <summary>2026-12-12 (владелец: «веб- и встроенная камера как сканер штрихкодов и QR-кодов» для Windows): разбор кадра камеры (CameraBarcodeDecoder, ZXing).
/// Кадры собираются здесь же: ZXing рисует код (BarcodeWriterGeneric → матрица), код кладётся на серый «стол» кадра 800×600 как в окне сканера, дальше — поворот на 90°,
/// уменьшение, светлый код на тёмном. Страница сканера шлёт в C# серый кадр (1 байт на пиксель) — ровно этот вид и проверяется.</summary>
public sealed class CameraBarcodeDecoderTests
{
    private const int FrameW = 800, FrameH = 600;

    /// <summary>Нарисовать код: яркость 0 (чёрный) / 255 (белый); размер задаёт writer (ширина/высота в пикселях, поле 10).</summary>
    private static (byte[] Luma, int W, int H) Draw(string text, BarcodeFormat format, int width, int height, bool invert = false)
    {
        var writer = new BarcodeWriterGeneric { Format = format, Options = new EncodingOptions { Width = width, Height = height, Margin = 10 } };
        var matrix = writer.Encode(text);
        var luma = new byte[matrix.Width * matrix.Height];
        for (var y = 0; y < matrix.Height; y++)
            for (var x = 0; x < matrix.Width; x++)
                luma[y * matrix.Width + x] = (byte)(matrix[x, y] ^ invert ? 0 : 255);
        return (luma, matrix.Width, matrix.Height);
    }

    /// <summary>Положить картинку на серый кадр камеры 800×600 (смещение — «код не по центру»).</summary>
    private static (byte[] Luma, int W, int H) OnTable((byte[] Luma, int W, int H) code, int left = 120, int top = 150, byte table = 150)
    {
        var frame = new byte[FrameW * FrameH];
        Array.Fill(frame, table);
        for (var y = 0; y < code.H && top + y < FrameH; y++)
            for (var x = 0; x < code.W && left + x < FrameW; x++)
                frame[(top + y) * FrameW + left + x] = code.Luma[y * code.W + x];
        return (frame, FrameW, FrameH);
    }

    private static (byte[] Luma, int W, int H) Rotate90((byte[] Luma, int W, int H) src)
    {
        var dst = new byte[src.W * src.H];
        for (var y = 0; y < src.H; y++)
            for (var x = 0; x < src.W; x++)
                dst[x * src.H + (src.H - 1 - y)] = src.Luma[y * src.W + x];
        return (dst, src.H, src.W);
    }

    /// <summary>Уменьшить в <paramref name="k"/> раз усреднением блоков (как камера на расстоянии / сжатие кадра).</summary>
    private static (byte[] Luma, int W, int H) Shrink((byte[] Luma, int W, int H) src, int k)
    {
        var w = src.W / k;
        var h = src.H / k;
        var dst = new byte[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var sum = 0;
                for (var dy = 0; dy < k; dy++)
                    for (var dx = 0; dx < k; dx++)
                        sum += src.Luma[(y * k + dy) * src.W + x * k + dx];
                dst[y * w + x] = (byte)(sum / (k * k));
            }
        return (dst, w, h);
    }

    private static CameraBarcodeDecoder.Hit? Decode((byte[] Luma, int W, int H) frame) => new CameraBarcodeDecoder().Decode(frame.Luma, frame.W, frame.H);

    [Fact]
    public void Ean13_OnCameraFrame_IsRead()
    {
        var hit = Decode(OnTable(Draw("4006381333931", BarcodeFormat.EAN_13, 420, 160)));
        hit.Should().NotBeNull();
        hit!.Value.Text.Should().Be("4006381333931");
        hit.Value.Format.Should().Be(BarcodeFormat.EAN_13);
    }

    [Fact]
    public void Code128_OnCameraFrame_IsRead()
    {
        var hit = Decode(OnTable(Draw("NUR-12345", BarcodeFormat.CODE_128, 460, 150)));
        hit.Should().NotBeNull();
        hit!.Value.Text.Should().Be("NUR-12345");
        hit.Value.Format.Should().Be(BarcodeFormat.CODE_128);
    }

    [Fact]
    public void QrCode_OnCameraFrame_IsRead()
    {
        var hit = Decode(OnTable(Draw("https://nurcrm.kg/p/42?x=1", BarcodeFormat.QR_CODE, 300, 300), left: 250, top: 150));
        hit.Should().NotBeNull();
        hit!.Value.Text.Should().Be("https://nurcrm.kg/p/42?x=1");
        hit.Value.Format.Should().Be(BarcodeFormat.QR_CODE);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Frame_InALongerPoolBuffer_IsReadByItsWidthAndHeightOnly(bool rotated)
    {
        // 2026-12-13 (аудит К-2): кадры берутся из ArrayPool — массив длиннее кадра и с «мусором» в хвосте; значимы только первые Width×Height байт.
        var frame = OnTable(Draw("4006381333931", BarcodeFormat.EAN_13, 420, 160));
        if (rotated)
            frame = Rotate90(frame);
        var pooled = new byte[frame.Luma.Length + 4096];
        Array.Fill(pooled, (byte)37);
        Array.Copy(frame.Luma, pooled, frame.Luma.Length);

        var hit = new CameraBarcodeDecoder().Decode(pooled, frame.W, frame.H);

        hit.Should().NotBeNull();
        hit!.Value.Text.Should().Be("4006381333931");
    }

    [Fact]
    public void Ean13_RotatedBy90Degrees_IsRead()
    {
        // Штрихкод держат вдоль кадра по вертикали.
        var hit = Decode(Rotate90(OnTable(Draw("4006381333931", BarcodeFormat.EAN_13, 420, 160))));
        hit.Should().NotBeNull();
        hit!.Value.Text.Should().Be("4006381333931");
    }

    [Fact]
    public void QrCode_RotatedBy90Degrees_IsRead()
    {
        var hit = Decode(Rotate90(OnTable(Draw("NUR-QR-90", BarcodeFormat.QR_CODE, 300, 300), left: 250, top: 150)));
        hit.Should().NotBeNull();
        hit!.Value.Text.Should().Be("NUR-QR-90");
    }

    [Fact]
    public void Ean13_ShrunkFarFromCamera_IsRead()
    {
        // Код на кадре мельче: модуль штрихкода (там 5–6 px) уменьшен до 2–2,5 px — камера на расстоянии.
        var big = Draw("4006381333931", BarcodeFormat.EAN_13, 690, 240);
        var hit = Decode(OnTable(Shrink(big, 3), left: 300, top: 250));
        hit.Should().NotBeNull("модуль 2 px");
        hit!.Value.Text.Should().Be("4006381333931");

        var half = Decode(OnTable(Shrink(Draw("4006381333931", BarcodeFormat.EAN_13, 575, 240), 2), left: 300, top: 250));
        half.Should().NotBeNull("модуль 2,5 px");
        half!.Value.Text.Should().Be("4006381333931");
    }

    [Fact]
    public void Ean13_LightOnDark_IsRead()
    {
        var hit = Decode(OnTable(Draw("4006381333931", BarcodeFormat.EAN_13, 420, 160, invert: true), table: 40));
        hit.Should().NotBeNull();
        hit!.Value.Text.Should().Be("4006381333931");
    }

    [Theory]
    [InlineData("96385074", BarcodeFormat.EAN_8)]
    [InlineData("036000291452", BarcodeFormat.UPC_A)]
    [InlineData("ABC-123", BarcodeFormat.CODE_39)]
    [InlineData("12345678", BarcodeFormat.ITF)]
    public void OtherLinearFormats_AreRead(string text, BarcodeFormat format)
    {
        var hit = Decode(OnTable(Draw(text, format, 460, 150)));
        hit.Should().NotBeNull($"{format} должен читаться");
        hit!.Value.Text.Should().Be(text);
        hit.Value.Format.Should().Be(format);
    }

    [Fact]
    public void DataMatrix_OnCameraFrame_IsRead()
    {
        var hit = Decode(OnTable(Draw("NUR-DM-777", BarcodeFormat.DATA_MATRIX, 260, 260), left: 270, top: 170));
        hit.Should().NotBeNull();
        hit!.Value.Text.Should().Be("NUR-DM-777");
        hit.Value.Format.Should().Be(BarcodeFormat.DATA_MATRIX);
    }

    [Fact]
    public void EmptyTable_GivesNothing_AndBadInputDoesNotThrow()
    {
        var decoder = new CameraBarcodeDecoder();
        var empty = new byte[FrameW * FrameH];
        Array.Fill(empty, (byte)128);
        decoder.Decode(empty, FrameW, FrameH).Should().BeNull();
        decoder.Decode(new byte[10], FrameW, FrameH).Should().BeNull("кадр короче, чем сказано");
        decoder.Decode(empty, 4, 4).Should().BeNull("слишком маленький кадр");
    }

    [Fact]
    public void Confirm_LinearCode_NeedsTwoSameFramesInARow()
    {
        var decoder = new CameraBarcodeDecoder();
        var t0 = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var ean = new CameraBarcodeDecoder.Hit("4006381333931", BarcodeFormat.EAN_13);
        decoder.Confirm(ean, t0).Should().BeFalse("первый кадр линейного кода — ещё не результат");
        decoder.Confirm(ean, t0.AddMilliseconds(200)).Should().BeTrue("второй такой же — засчитан");
    }

    [Fact]
    public void Confirm_DifferentCodeBetweenFrames_StartsOver()
    {
        // Смазанный кадр дал соседний верный по контрольной цифре код (баг 2026-10-04 у Android-сканера): один кадр не должен пройти.
        var decoder = new CameraBarcodeDecoder();
        var t0 = DateTime.UtcNow;
        decoder.Confirm(new("1726000161518", BarcodeFormat.EAN_13), t0).Should().BeFalse();
        decoder.Confirm(new("4700000161515", BarcodeFormat.EAN_13), t0.AddMilliseconds(150)).Should().BeFalse();
        decoder.Confirm(new("4700000161515", BarcodeFormat.EAN_13), t0.AddMilliseconds(300)).Should().BeTrue();
    }

    [Fact]
    public void Confirm_SameCodeAfterLongPause_StartsOver_AndQrIsImmediate()
    {
        var decoder = new CameraBarcodeDecoder();
        var t0 = DateTime.UtcNow;
        var ean = new CameraBarcodeDecoder.Hit("96385074", BarcodeFormat.EAN_8);
        decoder.Confirm(ean, t0).Should().BeFalse();
        decoder.Confirm(ean, t0.AddSeconds(5)).Should().BeFalse("между кадрами больше 1,5 с — считается заново");
        decoder.Confirm(new("NUR-QR", BarcodeFormat.QR_CODE), t0.AddSeconds(5)).Should().BeTrue("QR с коррекцией ошибок — сразу");
        decoder.Confirm(new("NUR-DM", BarcodeFormat.DATA_MATRIX), t0.AddSeconds(5)).Should().BeTrue();
    }

    [Fact]
    public void ToLuma_MatchesPageFormula()
    {
        // Те же веса, что в странице сканера: (77 R + 150 G + 29 B) >> 8.
        var rgba = new byte[] { 255, 255, 255, 255, 0, 0, 0, 255, 255, 0, 0, 255 };
        var luma = CameraBarcodeDecoder.ToLuma(rgba, 3, 1);
        luma[0].Should().Be(255);
        luma[1].Should().Be(0);
        luma[2].Should().Be((byte)((255 * 77) >> 8));
    }
}
