using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Analytics;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-22 (независимый аудит программы владельца 22.12): изменённые окна на 1024×600 — «Стоимость остатков» с «на момент» и выгрузкой,
/// «Партии» с колонками продаж помещаются в 1024 без горизонтальной прокрутки и без обрезанных подписей; живой пересчёт «Финансов» и «Сводки» не чаще раза в 30 с / 2 мин.</summary>
[Collection("UiScenarios")]
public sealed class OwnerAudit2212UiTests : IDisposable
{
    public OwnerAudit2212UiTests() => TestHost.Ensure();

    public void Dispose() => ModalShell.WorkingAreaForTests = null;

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", AppLanguage.English => "en", AppLanguage.Turkish => "tr", _ => "ru" };

    public static IEnumerable<object[]> Langs() =>
        new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek }.Select(l => new object[] { l });

    private static StockAnalyticsReport StockReport()
    {
        CatalogProductTileVm P(string id, string title, decimal price, double qty, double buy, string cat) =>
            new(id, title, price.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " сом", false) { Quantity = qty, PurchasePrice = buy, Category = cat };
        return StockAnalytics.Build(
        [
            P("a", "Молоко «Ак-Сут» 3,2 % 1 л", 95m, 120, 78.5, "Молочные продукты и сыры"),
            P("b", "Сахар-песок 1 кг", 110m, 400, 92, "Бакалея"),
            P("c", "Вырезка говяжья", 900m, 12.345, 400, "Мясо"),
        ], showPurchase: true);
    }

    [AvaloniaTheory]
    [MemberData(nameof(Langs))]
    public void StockValueCard_ShowsTheMomentAndExport_AndFits(AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var card = new StockValueCardView();
        var window = new Window { Content = card };
        try
        {
            using (UiShot.Render(window, new UiSize(1024, 600))) { }
            var report = StockReport();
            card.Show(report, 3);
            UiShot.Settle(6);

            var asOf = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "StockValueAsOf");
            asOf.Text.Should().Contain(report.BuiltAt.ToString("dd.MM.yyyy HH:mm"), "«на момент …»");
            asOf.IsEffectivelyVisible.Should().BeTrue();
            var export = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "StockValueExport");
            export.IsEffectivelyVisible.Should().BeTrue();
            export.IsEnabled.Should().BeTrue();

            var scope = "stock-value|1024x600";
            FormFieldsOverlapUiTests.FindViolations(window, scope).Select(v => v.Detail).Should().BeEmpty();
            TextClipChecker.Find(window, scope, Code(lang)).Select(v => v.Detail).Should().BeEmpty();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    private static List<StockBatch> Batches() =>
    [
        new("b1", 20, 8, 20.55, null, null, "A-2026-11-001", "Ала-Тоо Сүт", new DateTime(2026, 11, 1), ""),
        new("b2", 20, 20, 35.75, null, null, "B-2026-12-002", "Нурсүт ЖЧК", new DateTime(2026, 12, 1), ""),
    ];

    private static BatchProfitReport Report() => BatchProfit.Build(Batches(),
    [
        new BatchSaleSlice(10m, 12_400m, [new SaleAllocation("b1", 10, 20.55, null, "A-2026-11-001")]),
        new BatchSaleSlice(10m, 12_400m, [new SaleAllocation("b2", 10, 35.75, null, "B-2026-12-002")]),
    ]);

    /// <summary>Аудит 22.12, п. 7: таблица «Партии» с колонками продаж была шириной 1180 — на 1024 уходила в горизонтальную прокрутку. Теперь помещается, подписи не обрезаны.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Langs))]
    public void ProductBatches_WithSales_FitsIn1024_WithoutClipping(AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var owner = new Window();
        ModalShell.WorkingAreaForTests = new Size(1024, 600);
        using var shotHost = UiShot.Render(owner, new UiSize(1024, 600));
        var dialog = new ProductBatchesWindow("Йогурт «Нурсүт» клубника 200 г", "шт", true, _ => Task.FromResult(Batches()), (_, _, _, _) => Task.FromResult(Report()));
        try
        {
            _ = dialog.ShowDialog(owner);
            UiShot.Settle(10);
            dialog.Bounds.Width.Should().BeLessThanOrEqualTo(1024);
            var scroll = UiDrive.Find<ScrollViewer>(dialog, "BatchesTableScroll");
            scroll.Extent.Width.Should().BeLessThanOrEqualTo(scroll.Viewport.Width + 1, "все колонки видны без горизонтальной прокрутки");
            var scope = "batches-sales|1024x600";
            TextClipChecker.Find(dialog, scope, Code(lang)).Select(v => v.Detail).Should().BeEmpty();
        }
        finally
        {
            dialog.Close();
        }
    }

    [Fact]
    public void FinanceLiveReload_IsNotMoreOftenThanEvery30Seconds()
    {
        var now = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
        FinanceWindow.LiveReloadDelay(DateTime.MinValue, now).Should().Be(TimeSpan.FromMilliseconds(1200), "первый сигнал — почти сразу (сигналы одной продажи сливаются)");
        FinanceWindow.LiveReloadDelay(now.AddSeconds(-5), now).Should().Be(TimeSpan.FromSeconds(25), "прошлый пересчёт был 5 с назад — ждём до 30 с");
        FinanceWindow.LiveReloadDelay(now.AddMinutes(-2), now).Should().Be(TimeSpan.FromMilliseconds(1200));
    }

    [Fact]
    public void OverviewLongPeriod_RefreshesAtMostEveryTwoMinutes()
    {
        var today = new DateTime(2026, 12, 22);
        OwnerShellWindow.LongPeriodRefreshFloor(today, today).Should().Be(TimeSpan.Zero, "«Сегодня» — как раньше");
        OwnerShellWindow.LongPeriodRefreshFloor(today.AddDays(-6), today).Should().Be(TimeSpan.FromMinutes(2), "неделя и больше — полный отчёт не чаще раза в 2 минуты");
        OwnerShellWindow.LongPeriodRefreshFloor(today.AddDays(-30), today).Should().Be(TimeSpan.FromMinutes(2));
    }
}
