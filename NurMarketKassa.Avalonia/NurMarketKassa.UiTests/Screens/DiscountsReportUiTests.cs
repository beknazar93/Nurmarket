using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;
using static NurMarketKassa.Services.DiscountReport;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-05 (идея из UMAG): раздел «Отчёт по скидкам» — 1024×600 и 1366×768 (и ширина раздела в программе владельца), ru / ky / uz:
/// текст не обрезан и не перекрыт, кегль не ниже 12, кнопки и поля не ниже 44; пока читается и без связи — не нули. Снимки (PNG) пишутся в
/// %TEMP%\nurmarket-tests\discounts для просмотра глазами (эталонов нет).</summary>
[Collection("UiScenarios")]
public sealed class DiscountsReportUiTests
{
    private static readonly DateTime From = new(2026, 11, 28);
    private static readonly DateTime To = new(2026, 12, 4);

    private static (List<Receipt> Receipts, Dictionary<string, ReceiptLines> Lines) Sample(int copies = 1)
    {
        var receipts = new List<Receipt>();
        var lines = new Dictionary<string, ReceiptLines>();
        void Add(string status, string cashier, string client, decimal subtotal, decimal discount, decimal bonus, string items)
        {
            var i = receipts.Count + 1;
            var r = new Receipt("s" + i, (2200 + i).ToString(CultureInfo.InvariantCulture), From.AddDays(i % 6).AddHours(9 + i % 10).AddMinutes(i % 55), status, cashier, client,
                subtotal, subtotal - discount, discount, bonus);
            receipts.Add(r);
            lines[r.Id] = Split(r, JsonDocument.Parse("{\"items\":[" + items + "]}").RootElement)!;
        }
        for (var c = 0; c < copies; c++)
        {
            Add("paid", "Нургуль Иманалиева-Токтогулова", "Азамат Абдырахманов", 2549.90m, 124.90m, 40m,
                "{\"product_name\":\"Смесь сухофруктов и орехов «Восточный базар» подарочная\",\"quantity\":\"1.409\",\"unit_price\":\"1100.00\",\"line_discount\":\"24.90\",\"line_total\":1525.00,\"is_weight\":true,\"unit\":\"кг\"}," +
                "{\"product_name\":\"Чай\",\"quantity\":\"1\",\"unit_price\":\"1000.00\",\"line_discount\":\"0\",\"line_total\":1000.00}");
            Add("debt", "Айгуль Сыдыкова", "+996 555 123 456", 125000m, 12500m, 0m,
                "{\"product_name\":\"Холодильник двухкамерный\",\"quantity\":\"1\",\"unit_price\":\"125000.00\",\"line_discount\":\"12500.00\",\"line_total\":112500.00,\"promotion_id\":\"p1\"}");
            Add("partially_returned", "Бектур", "", 300m, 30m, 0m,
                "{\"product_name\":\"Хлеб\",\"quantity\":\"2\",\"unit_price\":\"100.00\",\"line_discount\":\"10.00\",\"line_total\":190.00,\"returned_qty\":\"1\"}");
            Add("paid", "Бектур", "", 100m, 100m, 0m, "{\"product_name\":\"Сок\",\"quantity\":\"1\",\"unit_price\":\"100.00\",\"line_discount\":\"100.00\",\"line_total\":0}");
        }
        receipts.Add(new Receipt("x", "2999", From.AddHours(10), "canceled", "Бектур", "", 500m, 450m, 50m, 0m));
        return (receipts, lines);
    }

    private static LinesLoad Loaded(Dictionary<string, ReceiptLines> lines, int failed = 0, int over = 0, bool cancelled = false) =>
        new(lines, lines.Count + failed + over, failed, over, cancelled, false);

    private static List<string> Texts(Window w) =>
        w.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text)).Select(t => t.Text!).ToList();

    private static void CheckLayout(Window window, string what, string lang)
    {
        var clipped = TextClipChecker.Find(window, "discounts-" + what, lang);
        clipped.Should().BeEmpty("текст не обрезан: " + string.Join("; ", clipped.Select(v => v.Detail)));
        var overlaps = OverlapProbe.Find(window);
        overlaps.Should().BeEmpty("ничего не налезает: " + string.Join("; ", overlaps.Select(o => o.ToString())));
        window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text) && t.FontSize < 12)
            .Select(t => t.Text + " " + t.FontSize).Should().BeEmpty("кегль не ниже 12");
        var small = window.GetVisualDescendants().OfType<Control>()
            .Where(c => c is Button or TextBox or ComboBox && c.IsEffectivelyVisible && c.TemplatedParent is null && c.Bounds.Height < 43.5)
            .Select(c => $"{c.GetType().Name} {c.Name} {c.Bounds.Height:0}").ToList();
        small.Should().BeEmpty("цель нажатия 44+");
    }

    public static IEnumerable<object[]> Cases() =>
        from size in new[] { (1024, 600), (1366, 768), (784, 560) }
        from lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek }
        select new object[] { size.Item1, size.Item2, lang };

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public void Section_FitsWithoutClippingOrOverlap(int width, int height, AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var window = new DiscountsReportWindow();
        try
        {
            var (receipts, lines) = Sample();
            window.ShowForPreview(receipts, Loaded(lines), From, To, checkedCount: 48);
            using var bmp = UiShot.Render(window, new UiSize(width, height));
            Save(bmp, $"section-{lang}-{width}x{height}");
            var texts = Texts(window);
            texts.Should().Contain("Азамат Абдырахманов").And.Contain("1,409 кг").And.Contain(WholeReceiptText);
            CheckLayout(window, "section", lang.ToString());
            var table = window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Content is StackPanel { Children: [Grid, ..] });
            table.Extent.Width.Should().BeLessThanOrEqualTo(table.Viewport.Width + 1, "таблица помещается по ширине без боковой прокрутки");
            window.CurrentView!.Totals.Discount.Should().Be(254.90m, "124,90 + 30 + 100; долг и отменённый — не в выручке");
            window.CurrentView.Totals.DebtDiscount.Should().Be(12500m);
        }
        finally { window.Close(); UiShot.Pump(); }
    }

    [AvaloniaTheory]
    [InlineData(1024, 600)]
    [InlineData(1366, 768)]
    public void KassaWindow_HasOwnExcelAndClose_AndNotices(int width, int height)
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = new DiscountsReportWindow(From, To);
        try
        {
            var (receipts, lines) = Sample(60);
            lines.Remove("s1");
            window.ShowForPreview(receipts, Loaded(lines, failed: 1), From, To, truncated: true);
            using var bmp = UiShot.Render(window, new UiSize(width, height));
            Save(bmp, $"kassa-{width}x{height}");
            var names = window.GetVisualDescendants().OfType<Button>().Select(b => b.Name).ToList();
            names.Should().Contain(new[] { "ExcelButton", "CloseButton", "RetryLinesButton", "MoreButton" });
            Texts(window).Should().Contain(t => t.StartsWith("Показано не всё: нет строк по чекам — 1"));
            Texts(window).Should().Contain(t => t.StartsWith("Показаны первые 12") && t.Contains("000 чеков периода")); // 2026-12-19: явная надпись «показаны первые N чеков»
            CheckLayout(window, "kassa", "Russian");
            var table = ((IOwnerSectionExcel)window).BuildExportTable()!;
            table.Rows.Count.Should().Be(window.CurrentView!.Rows.Count, "в Excel — все строки, а не только показанные на экране");
            table.Period.Should().Contain("неполный");
        }
        finally { window.Close(); UiShot.Pump(); }
    }

    [AvaloniaFact]
    public void WhileReading_AndWithoutConnection_NoZeros()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = new DiscountsReportWindow();
        try
        {
            var (receipts, _) = Sample();
            window.ShowForPreview(receipts, null, From, To);
            using (var bmp = UiShot.Render(window, new UiSize(1024, 600)))
                Save(bmp, "reading");
            Texts(window).Should().Contain("…").And.NotContain(t => t.StartsWith("0,00"));
            ((IOwnerSectionExcel)window).BuildExportTable().Should().BeNull("пока читаем — выгружать нечего");
            CheckLayout(window, "reading", "Russian");

            // Ни один состав не прочитан: «На товары» и «На весь чек» — прочерк, а не ноль.
            window.ShowForPreview(receipts, new LinesLoad(new Dictionary<string, ReceiptLines>(), 4, 4, 0, false, true), From, To);
            using (var bmp = UiShot.Render(window, new UiSize(1024, 600)))
                Save(bmp, "nothing-read");
            Texts(window).Should().Contain("—").And.NotContain(t => t.StartsWith("0,00"));
            CheckLayout(window, "nothing-read", "Russian");

            window.ShowFailure(new HttpRequestException("no network"));
            using (var bmp = UiShot.Render(window, new UiSize(1024, 600)))
                Save(bmp, "offline");
            Texts(window).Should().Contain("Сервер NurCRM недоступен").And.Contain("Повторить").And.NotContain(t => t.StartsWith("0,00"));
        }
        finally { window.Close(); UiShot.Pump(); }
    }

    [AvaloniaFact]
    public void SalesWindow_DiscountTile_IsClickable_WhenTariffAllows()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        TestHost.Ensure();
        var window = TestHost.Services.GetRequiredService<SalesWindow>();
        try
        {
            var text = window.FindControl<TextBlock>("DiscountsText")!;
            Control tile = text;
            while (tile.Parent is Control parent && parent.GetType().Name != "KpiTileGrid")
                tile = parent;
            (tile.Cursor is not null).Should().Be(TariffGate.CanUseSalesAnalytics && !SectionVisibility.IsHidden("discountreport"));
        }
        finally { window.Close(); UiShot.Pump(); }
    }

    private static void Save(SKBitmap bmp, string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "discounts");
        Directory.CreateDirectory(dir);
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(Path.Combine(dir, name + ".png"));
        data.SaveTo(file);
    }
}
