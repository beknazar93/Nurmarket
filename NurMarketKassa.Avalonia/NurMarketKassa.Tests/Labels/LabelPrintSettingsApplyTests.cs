using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.Versioning;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Labels;

/// <summary>2026-11-28 (проверка «Настроек принтера» и фото владельца со срезанным верхом): сдвиг применяется и при прямой печати ESC/POS (раньше — нет),
/// минус в TSPL сдвигает картинку, без сдвига задание прежнее побайтно; этикетка через драйвер не начинается в непечатном поле.</summary>
public sealed class LabelPrintSettingsApplyTests
{
    /// <summary>Растр «GS v 0» 16×4 точки с одной чёрной точкой в (x, y).</summary>
    private static byte[] Raster(int x, int y)
    {
        var r = new byte[8 + 2 * 4];
        r[0] = 0x1D; r[1] = 0x76; r[2] = 0x30; r[3] = 0; r[4] = 2; r[5] = 0; r[6] = 4; r[7] = 0;
        r[8 + y * 2 + x / 8] |= (byte)(0x80 >> (x % 8));
        return r;
    }

    private static (int X, int Y)? Dot(byte[] r)
    {
        for (var y = 0; y < 4; y++)
            for (var x = 0; x < 16; x++)
                if ((r[8 + y * 2 + x / 8] & (0x80 >> (x % 8))) != 0)
                    return (x, y);
        return null;
    }

    [Fact]
    public void ShiftRaster_MovesThePicture_AndCropsWhatLeaves()
    {
        Dot(BarcodeLabelService.ShiftRaster(Raster(3, 1), 5, 2)).Should().Be((8, 3));
        Dot(BarcodeLabelService.ShiftRaster(Raster(3, 1), -3, -1)).Should().Be((0, 0));
        Dot(BarcodeLabelService.ShiftRaster(Raster(3, 1), -4, 0)).Should().BeNull("ушло за левый край — отрезано");
        var same = Raster(3, 1);
        BarcodeLabelService.ShiftRaster(same, 0, 0).Should().BeSameAs(same, "без сдвига растр не трогается");
    }

    [Fact]
    public void TsplJob_WithoutOffsets_IsByteForByteAsBefore()
    {
        var raster = Raster(3, 1);
        var job = BarcodeLabelService.BuildTsplJob(raster, 58, 40, 2, 0, 0, 1);
        System.Text.Encoding.ASCII.GetString(job).Should().StartWith("SIZE 58 mm,40 mm\r\nGAP 2 mm,0 mm\r\nCLS\r\nBITMAP 0,0,2,4,0,");
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void PrinterPage_LabelAtPaperStart_IsNotPushedIntoTheUnprintableMargin()
    {
        if (!OperatingSystem.IsWindows())
            return;
        // Квадрат 100×100 точек 300 dpi; поле принтера 0,2" (5 мм) — раньше этикетка ложилась на −60 точек и верх/левый край срезались.
        using var square = new Bitmap(100, 100);
        using (var sg = Graphics.FromImage(square))
            sg.Clear(Color.Black);
        using var page = new Bitmap(400, 400);
        page.SetResolution(300, 300);
        using (var g = Graphics.FromImage(page))
        {
            g.Clear(Color.White);
            BarcodeLabelService.DrawOnPrinterPage(g, square, 0, 0, 300, 20f, 20f);
        }
        page.GetPixel(1, 1).R.Should().BeLessThan(128, "этикетка целиком в печатной области, с её начала");
        page.GetPixel(98, 98).R.Should().BeLessThan(128, "квадрат не обрезан");
        page.GetPixel(105, 105).R.Should().BeGreaterThan(128);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void PrinterPage_NegativeUserShift_StillMovesTheLabel()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var square = new Bitmap(100, 100);
        using (var sg = Graphics.FromImage(square))
            sg.Clear(Color.Black);
        using var page = new Bitmap(400, 400);
        page.SetResolution(300, 300);
        using (var g = Graphics.FromImage(page))
        {
            g.Clear(Color.White);
            BarcodeLabelService.DrawOnPrinterPage(g, square, -2, 0, 300); // «Сдвиг» −2 мм — осознанный, как раньше
        }
        // −2 мм при 300 dpi ≈ −24 точки: квадрат занимает примерно −24…76.
        page.GetPixel(70, 50).R.Should().BeLessThan(128);
        page.GetPixel(85, 50).R.Should().BeGreaterThan(128, "сдвинут влево примерно на 24 точки");
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void EscPosRaster_FastPath_GivesTheSameBytesAsPixelByPixel()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var t = LabelTemplate.CreateDefault();
        using var bmp = BarcodeLabelService.GenerateLabelBitmap("Молоко 3,2% 1 л", "4600682000130", "95.50 сом", t);
        var fast = BarcodeLabelService.BitmapToEscPosRaster(bmp);
        // Эталон — прежний способ (GetPixel на каждую точку).
        var bytesPerRow = (bmp.Width + 7) / 8;
        var expected = new byte[8 + bytesPerRow * bmp.Height];
        for (var y = 0; y < bmp.Height; y++)
            for (var x = 0; x < bmp.Width; x++)
            {
                var p = bmp.GetPixel(x, y);
                if (p.R * 0.299 + p.G * 0.587 + p.B * 0.114 < 128)
                    expected[8 + y * bytesPerRow + x / 8] |= (byte)(1 << (7 - x % 8));
            }
        fast.Skip(8).Should().Equal(expected.Skip(8));
    }
}
