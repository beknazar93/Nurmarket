using System.Diagnostics;
using System.Drawing.Printing;
using System.Runtime.Versioning;
using FluentAssertions;
using NurMarketKassa.Services;
using Xunit.Abstractions;

namespace NurMarketKassa.Tests.Labels;

/// <summary>2026-11-28 (Умар: «программа теперь думает дольше обычного над тем, чтобы напечатать этикетку»): замер горячего пути печати этикеток
/// без настоящего принтера — растр этикетки, задание через драйвер Windows (PreviewPrintController: страницы рисуются в память, на принтер ничего
/// не уходит), растр ESC/POS и TSPL для прямой печати. Пороги — с большим запасом (медленный ПК кассы), цель — поймать возврат «секунды на этикетку».
/// Цифры пишутся в вывод теста и в %TEMP%\nurmarket-label-perf.txt.</summary>
public sealed class LabelPrintPerfTests
{
    private readonly ITestOutputHelper _out;

    public LabelPrintPerfTests(ITestOutputHelper output) => _out = output;

    private void Log(string line)
    {
        _out.WriteLine(line);
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "nurmarket-label-perf.txt"), DateTime.Now.ToString("HH:mm:ss ") + line + Environment.NewLine);
        }
        catch (IOException)
        {
        }
    }

    private static LabelTemplate Shelf()
    {
        var t = LabelTemplate.CreateDefault();
        t.WidthMm = 58;
        t.HeightMm = 40;
        t.Sku.Enabled = true;
        LabelAutoLayout.Apply(t, LabelAutoLayout.BarcodeHeightPx(t));
        return t;
    }

    private static LabelPrintRequest Request(int i, int copies, string printer) =>
        new("Шампунь ELSEVA Loreal paris д/тонких волос 400мл №" + i, "8683130029459", "349.00 сом", copies, printer, Shelf(), "0");

    /// <summary>Виртуальный принтер Windows — есть почти везде; печати нет (PreviewPrintController).</summary>
    private static string? VirtualPrinter() =>
        RawPrinterHelper.GetInstalledPrinterNames().FirstOrDefault(n => n.Contains("PDF", StringComparison.OrdinalIgnoreCase))
        ?? RawPrinterHelper.GetInstalledPrinterNames().FirstOrDefault(n => n.Contains("XPS", StringComparison.OrdinalIgnoreCase));

    [Fact]
    [SupportedOSPlatform("windows")]
    public void HotPath_Timings_StayFarBelowASecondPerLabel()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var printer = VirtualPrinter();
        if (printer is null)
            return; // нет виртуального принтера Windows

        // Прогрев (JIT, шрифты, ZXing).
        using (var warm = BarcodeLabelService.GenerateLabelBitmap("x", "8683130029459", "1 сом", Shelf()))
        {
        }

        foreach (var n in new[] { 1, 10, 100, 500 })
        {
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < n; i++)
            {
                var r = Request(i, 1, printer!);
                using var bmp = BarcodeLabelService.GenerateLabelBitmap(r.ProductName, r.Barcode, r.PriceText, r.Template, r.Sku, r.Unit, r.StoreName, 203);
                var raster = BarcodeLabelService.BitmapToEscPosRaster(bmp);
                BarcodeLabelService.BuildTsplJob(raster, 58, 40, 2, 0, 0, 1).Length.Should().BeGreaterThan(100);
            }
            sw.Stop();
            Log($"Прямая печать (растр GDI → TSPL), разных товаров {n}: {sw.ElapsedMilliseconds} мс, {sw.Elapsed.TotalMilliseconds / n:0.0} мс/шт.");
            (sw.Elapsed.TotalMilliseconds / n).Should().BeLessThan(400, "растр одной этикетки 58×40 не должен занимать сотни миллисекунд");
        }

        // Через драйвер Windows: как в окне «Печать выбранных» — один документ на товар, проверка, что принтер установлен.
        foreach (var n in new[] { 1, 10, 100 })
        {
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < n; i++)
            {
                RawPrinterHelper.GetInstalledPrinterNames().Should().Contain(printer);
                using var doc = BarcodeLabelService.CreateSpoolerDocument(Request(i, 1, printer!));
                doc.PrintController = new PreviewPrintController();
                doc.Print();
            }
            sw.Stop();
            Log($"Через драйвер ({printer}), товаров {n} по 1 копии: {sw.ElapsedMilliseconds} мс, {sw.Elapsed.TotalMilliseconds / n:0.0} мс/шт.");
            (sw.Elapsed.TotalMilliseconds / n).Should().BeLessThan(1500);
        }

        // Один товар, много копий — один документ.
        foreach (var copies in new[] { 10, 99 })
        {
            var sw = Stopwatch.StartNew();
            using var doc = BarcodeLabelService.CreateSpoolerDocument(Request(0, copies, printer!));
            doc.PrintController = new PreviewPrintController();
            doc.Print();
            sw.Stop();
            Log($"Через драйвер ({printer}), 1 товар × {copies} копий: {sw.ElapsedMilliseconds} мс, {sw.Elapsed.TotalMilliseconds / copies:0.0} мс/копию.");
            (sw.Elapsed.TotalMilliseconds / copies).Should().BeLessThan(300);
        }

        var swList = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++)
            RawPrinterHelper.GetInstalledPrinterNames();
        Log($"Список принтеров Windows (EnumPrinters) ×20: {swList.ElapsedMilliseconds} мс.");
    }
}
