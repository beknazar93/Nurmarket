using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-20 (баг владельца: прибыль по партиям): «Разбор товара» с переключателем «Общая сводка» / «По партиям» и окно «Партии» с колонками продаж —
/// на ru / ky / uz при 1024×600 и 1366×768: кнопки переключателя и подсказка не налезают друг на друга, окно в экране, таблица заполнена, без права на закупку деньги закупки — «—».
/// Сервер не нужен (заглушки загрузки).</summary>
[Collection("UiScenarios")]
public sealed class ProductAnalyticsBatchesUiTests : IDisposable
{
    private const string Product = "Йогурт «Тест партий» 200 г";

    public static IEnumerable<object[]> Cases() =>
        new (int W, int H)[] { (800, 600), (1024, 600), (1366, 768) } // 2026-12-23 (аудит владельца №5): 800×600 — окно 860 px подгоняется по ширине
            .SelectMany(s => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek }.Select(l => new object[] { s.W, s.H, l }));

    public ProductAnalyticsBatchesUiTests()
    {
        TestHost.Ensure();
        ResetRememberedView();
        // локальная история продаж товара — окно «Разбор товара» без неё показывает только «нет истории»
        var at = DateTime.UtcNow.AddDays(-3);
        SoldLineItemsStore.AppendBackfill([("p-batch-ui", Product, 10.0, 40.0, at), ("p-batch-ui", Product, 4.0, 40.0, at.AddHours(1))], "sale-batch-ui-1");
    }

    public void Dispose()
    {
        ModalShell.WorkingAreaForTests = null;
        ResetRememberedView();
    }

    /// <summary>2026-12-23 (аудит владельца №5, быстродействие): история товара читается в фоне — ждём, пока заглушка «Загрузка…» сменится содержимым (до 10 с).</summary>
    internal static void WaitLoaded(Window window)
    {
        for (var i = 0; i < 500 && window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == "ProductLoading"); i++)
            UiShot.Settle(1, 20);
        UiShot.Settle(2);
    }

    private static void ResetRememberedView() =>
        typeof(ProductAnalyticsWindow).GetField("s_lastViewBatches", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.SetValue(null, false);

    private static List<StockBatch> Batches() =>
    [
        new("b1", 20, 8, 20, null, null, "A-1", "Ала-Тоо Сүт", new DateTime(2026, 11, 1), ""),
        new("b2", 20, 20, 35, null, null, "B-2", "Нурсүт", new DateTime(2026, 12, 1), ""),
    ];

    private static BatchProfitReport Report() => BatchProfit.Build(Batches(),
    [
        new BatchSaleSlice(10m, 400m, [new SaleAllocation("b1", 10, 20, null, "A-1")]),
        new BatchSaleSlice(10m, 400m, [new SaleAllocation("b2", 10, 35, null, "B-2")]),
    ]);

    private static ProductAnalyticsWindow.BatchReportLoader Loader(Action? called = null) => (_, _, _, _) =>
    {
        called?.Invoke();
        return Task.FromResult(Report());
    };

    private static void NoOverlap(Window window, params Control[] controls)
    {
        var rects = controls.Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0)
            .Select(c => (c, r: new Rect(c.TranslatePoint(default, window) ?? default, c.Bounds.Size))).ToList();
        for (var i = 0; i < rects.Count; i++)
            for (var j = i + 1; j < rects.Count; j++)
            {
                var inter = rects[i].r.Intersect(rects[j].r);
                (inter.Width > 2 && inter.Height > 2).Should().BeFalse($"«{rects[i].c.Name}» и «{rects[j].c.Name}» не налезают друг на друга");
            }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public void ProductAnalytics_SwitchesBetweenSummaryAndBatches_AndFits(int width, int height, AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var owner = new Window();
        ModalShell.WorkingAreaForTests = new Size(width, height);
        using var shotHost = UiShot.Render(owner, new UiSize(width, height));
        var window = new ProductAnalyticsWindow(Product, DateTime.Today.AddDays(-29), DateTime.Today, Loader(), showCost: true, batchesOn: true, productId: "p-batch-ui");
        try
        {
            window.Show(owner);
            WaitLoaded(window);
            UiShot.Settle(10);
            window.BatchesViewEnabled.Should().BeTrue("партии загружены — «По партиям» доступно");
            window.BatchesViewShown.Should().BeFalse("по умолчанию — «Общая сводка»");

            UiDrive.Click(window, UiDrive.Find<Button>(window, "ViewBatches"));
            UiShot.Settle(6);
            window.BatchesViewShown.Should().BeTrue();
            window.BatchRowsForTests.Should().HaveCount(2, "по строке на партию");
            var text = UiDrive.AllText(window);
            var r1 = Report().Rows.Single(r => r.BatchId == "b1");
            var r2 = Report().Rows.Single(r => r.BatchId == "b2");
            text.Should().Contain(BatchProfitText.Margin(r1, true), "партия по 20 сом: маржа 50 %");
            text.Should().Contain(BatchProfitText.Margin(r2, true), "партия по 35 сом: маржа 12,5 %");
            NoOverlap(window, UiDrive.Find<Button>(window, "ViewSummary"), UiDrive.Find<Button>(window, "ViewBatches"));
            window.Bounds.Width.Should().BeLessThanOrEqualTo(width);

            UiDrive.Click(window, UiDrive.Find<Button>(window, "ViewSummary"));
            UiShot.Settle(4);
            window.BatchesViewShown.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ProductAnalytics_NoBatches_DisablesBatchesView_WithHint()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        using var shotHost = UiShot.Render(owner, new UiSize(1024, 600));
        var called = 0;
        var window = new ProductAnalyticsWindow(Product, DateTime.Today.AddDays(-29), DateTime.Today, Loader(() => called++), showCost: true, batchesOn: false, productId: "p-batch-ui");
        try
        {
            window.Show(owner);
            WaitLoaded(window);
            UiShot.Settle(8);
            window.BatchesViewEnabled.Should().BeFalse();
            UiDrive.AllText(window).Should().Contain("Партии не ведутся");
            called.Should().Be(0, "без признака stock_batches партии не запрашиваются");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ProductAnalytics_WithoutPurchaseRight_HidesCostProfitMargin()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        using var shotHost = UiShot.Render(owner, new UiSize(1366, 768));
        var window = new ProductAnalyticsWindow(Product, DateTime.Today.AddDays(-29), DateTime.Today, Loader(), showCost: false, batchesOn: true, productId: "p-batch-ui");
        try
        {
            window.Show(owner);
            WaitLoaded(window);
            UiShot.Settle(10);
            UiDrive.Click(window, UiDrive.Find<Button>(window, "ViewBatches"));
            UiShot.Settle(6);
            var text = UiDrive.AllText(window);
            var r1 = Report().Rows.Single(r => r.BatchId == "b1");
            text.Should().NotContain(BatchProfitText.Profit(r1, true), "прибыль партии скрыта");
            text.Should().NotContain(BatchProfitText.Margin(r1, true), "маржа скрыта");
            text.Should().NotContain(BatchProfitText.Cost(r1, true), "себестоимость скрыта");
            text.Should().Contain(BatchProfitText.Revenue(r1), "выручка видна");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>2026-12-21 (аудит, А4): высота таблицы «По партиям» зависит от высоты окна — на 1024×600 она меньше прежних 360 px и всё помещается без налезания (остальное — прокруткой окна).</summary>
    [AvaloniaFact]
    public void ProductAnalytics_BatchesTable_HeightFollowsTheWindow_At1024x600()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        ModalShell.WorkingAreaForTests = new Size(1024, 600);
        using var shotHost = UiShot.Render(owner, new UiSize(1024, 600));
        var window = new ProductAnalyticsWindow(Product, DateTime.Today.AddDays(-29), DateTime.Today, Loader(), showCost: true, batchesOn: true, productId: "p-batch-ui") { Height = 600 };
        try
        {
            window.Show(owner);
            WaitLoaded(window);
            UiShot.Settle(10);
            UiDrive.Click(window, UiDrive.Find<Button>(window, "ViewBatches"));
            UiShot.Settle(6);
            var small = window.BatchGridMaxHeightForTests;
            small.Should().BeGreaterThanOrEqualTo(160).And.BeLessThan(360, "на экране 600 px таблица ниже прежних зашитых 360");
            small.Should().BeLessThanOrEqualTo(window.ClientSize.Height - 150, "таблица не выше окна за вычетом шапки");
            NoOverlap(window, UiDrive.Find<Button>(window, "ViewSummary"), UiDrive.Find<Button>(window, "ViewBatches"));

            window.MaxHeight = double.PositiveInfinity; // 2026-12-23: окно подгоняется под рабочую область 600 px (FitToKassaScreen) — «экран выше» снимает предел
            window.Height = 900;
            UiShot.Settle(6);
            window.BatchGridMaxHeightForTests.Should().BeGreaterThan(small, "окно выше — таблица выше");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>2026-12-21 (аудит, Д3): цвет подписей — живая привязка к кисти темы: сменили кисть — подпись перекрасилась.</summary>
    [AvaloniaFact]
    public void ProductAnalytics_CaptionColor_FollowsTheThemeBrush()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        using var shotHost = UiShot.Render(owner, new UiSize(1366, 768));
        var app = Application.Current!;
        var saved = app.Resources["BrushTextSoft"];
        var window = new ProductAnalyticsWindow(Product, DateTime.Today.AddDays(-29), DateTime.Today, Loader(), showCost: true, batchesOn: true, productId: "p-batch-ui");
        try
        {
            window.Show(owner);
            WaitLoaded(window);
            UiShot.Settle(10);
            UiDrive.Click(window, UiDrive.Find<Button>(window, "ViewBatches"));
            UiShot.Settle(6);
            var note = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text is { } s && s.StartsWith("Себестоимость каждой продажи"));
            var marker = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#FF00AA"));
            app.Resources["BrushTextSoft"] = marker;
            UiShot.Settle(4);
            note.Foreground.Should().BeSameAs(marker, "подпись берёт цвет из ресурса темы, а не разовой кисти");
        }
        finally
        {
            app.Resources["BrushTextSoft"] = saved;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ProductAnalytics_RemembersChosenView_ForTheSession()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        using var shotHost = UiShot.Render(owner, new UiSize(1366, 768));
        var first = new ProductAnalyticsWindow(Product, DateTime.Today.AddDays(-29), DateTime.Today, Loader(), showCost: true, batchesOn: true, productId: "p-batch-ui");
        first.Show(owner);
        WaitLoaded(first);
        UiShot.Settle(10);
        UiDrive.Click(first, UiDrive.Find<Button>(first, "ViewBatches"));
        UiShot.Settle(4);
        first.Close();

        var second = new ProductAnalyticsWindow(Product, DateTime.Today.AddDays(-29), DateTime.Today, Loader(), showCost: true, batchesOn: true, productId: "p-batch-ui");
        try
        {
            second.Show(owner);
            WaitLoaded(second);
            UiShot.Settle(10);
            second.BatchesViewShown.Should().BeTrue("выбор «По партиям» запомнен до конца сеанса");
        }
        finally
        {
            second.Close();
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public void ProductBatchesWindow_WithSalesColumns_FillsProfit_AndFits(int width, int height, AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var owner = new Window();
        ModalShell.WorkingAreaForTests = new Size(width, height);
        using var shotHost = UiShot.Render(owner, new UiSize(width, height));
        var dialog = new ProductBatchesWindow("Йогурт «Нурсүт» клубника 200 г", "шт", true, _ => Task.FromResult(Batches()),
            (_, _, _, _) => Task.FromResult(Report()));
        try
        {
            _ = dialog.ShowDialog(owner);
            UiShot.Settle(10);
            dialog.RowsPanel.Children.Should().HaveCount(2);
            var text = UiDrive.AllText(dialog);
            text.Should().Contain(BatchProfitText.Margin(Report().Rows.Single(r => r.BatchId == "b1"), true));
            text.Should().Contain(BatchProfitText.Margin(Report().Rows.Single(r => r.BatchId == "b2"), true));
            dialog.Bounds.Width.Should().BeLessThanOrEqualTo(width, "окно не шире экрана: лишнее — прокрутка таблицы");
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void ProductBatchesWindow_WithoutRight_ShowsDashesInsteadOfMoney()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        using var shotHost = UiShot.Render(owner, new UiSize(1366, 768));
        var dialog = new ProductBatchesWindow("Товар", "шт", false, _ => Task.FromResult(Batches()), (_, _, _, _) => Task.FromResult(Report()));
        try
        {
            _ = dialog.ShowDialog(owner);
            UiShot.Settle(10);
            var r1 = Report().Rows.Single(r => r.BatchId == "b1");
            UiDrive.AllText(dialog).Should().NotContain(BatchProfitText.Profit(r1, true)).And.NotContain(BatchProfitText.Margin(r1, true));
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void ProductAnalytics_ProfitTile_ReplacedByBatchesOnlyWhenReportIsCompleteAndRevenueMatches()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        using var shotHost = UiShot.Render(owner, new UiSize(1366, 768));
        // локальная история товара: 14 шт × 40 = 560 — полный отчёт на ту же выручку заменяет плитку
        var complete = BatchProfit.Build(Batches(),
        [
            new BatchSaleSlice(10m, 400m, [new SaleAllocation("b1", 10, 20, null, "A-1")]),
            new BatchSaleSlice(4m, 160m, [new SaleAllocation("b2", 4, 35, null, "B-2")]),
        ]);
        var w1 = new ProductAnalyticsWindow(Product, DateTime.Today.AddDays(-29), DateTime.Today, (_, _, _, _) => Task.FromResult(complete), showCost: true, batchesOn: true, productId: "p-batch-ui");
        try
        {
            w1.Show(owner);
            WaitLoaded(w1);
            UiShot.Settle(10);
            UiDrive.AllText(w1).Should().Contain("Прибыль (по партиям)").And.NotContain("По партиям: ");
        }
        finally { w1.Close(); }

        // обрезанный отчёт (Truncated) плитку не подменяет — под ней «По партиям: X из Y продаж»
        var cut = BatchProfit.Build(Batches(), [new BatchSaleSlice(14m, 560m, [new SaleAllocation("b1", 10, 20, null, "A-1")])], truncated: true, receipts: 400);
        var w2 = new ProductAnalyticsWindow(Product, DateTime.Today.AddDays(-29), DateTime.Today, (_, _, _, _) => Task.FromResult(cut), showCost: true, batchesOn: true, productId: "p-batch-ui");
        try
        {
            w2.Show(owner);
            WaitLoaded(w2);
            UiShot.Settle(10);
            var text = UiDrive.AllText(w2);
            text.Should().NotContain("Прибыль (по партиям)");
            text.Should().Contain("По партиям: 0 из 1 продаж");
        }
        finally { w2.Close(); }
    }

    [AvaloniaFact]
    public void ProductBatchesWindow_ShowsSoldOutBatchAndNoBatchRow_AndNotes()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        using var shotHost = UiShot.Render(owner, new UiSize(1366, 768));
        // партия "gone" распродана и в списке партий её нет; 2 шт проданы без партии; обрезано по лимиту
        var report = BatchProfit.Build(Batches(),
        [
            new BatchSaleSlice(3m, 120m, [new SaleAllocation("gone", 1, 15, null, "OLD-7")]),
        ], truncated: true, receipts: 400);
        var dialog = new ProductBatchesWindow("Товар", "шт", true, _ => Task.FromResult(Batches()), (_, _, _, _) => Task.FromResult(report));
        try
        {
            _ = dialog.ShowDialog(owner);
            UiShot.Settle(10);
            dialog.RowsPanel.Children.Should().HaveCount(4, "2 партии списка + распроданная + «Без партии»");
            var text = UiDrive.AllText(dialog);
            text.Should().Contain("OLD-7").And.Contain("Без партии").And.Contain("Учтены последние 400");
        }
        finally { dialog.Close(); }
    }

    // ───────────── 2026-12-21 (аудит): прокрутка окна «Партии», «Итого», подсказка ⓘ, поставщик в «По партиям», кнопки 44 ─────────────

    private static List<StockBatch> ManyBatches(int n) =>
        Enumerable.Range(1, n).Select(i => new StockBatch($"m{i}", 10, 5, 20 + i, null, null, $"L-{i}", $"Поставщик {i}", new DateTime(2026, 10, 1).AddDays(i), "")).ToList();

    private static BatchProfitReport ServerReport(IEnumerable<StockBatch> known) => BatchProfit.FromAnalyticsRows(
        known.Take(3).Select(b => new BatchProfitServerRow(b.Id, "p1", "Товар", "Кат", null, null, b.UnitCost is { } bu ? (decimal)bu : null, 10, 5, 5, 200, 100, 100, 50)),
        false, new BatchProfitServerTotals(15m, 600m, 300m, 300m), known);

    [AvaloniaFact]
    public void ProductBatchesWindow_30Batches_At1024x600_RowsScrollInside_CloseAndTotalsStayVisible()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        ModalShell.WorkingAreaForTests = new Size(1024, 600);
        using var shotHost = UiShot.Render(owner, new UiSize(1024, 600));
        var many = ManyBatches(30);
        var report = ServerReport(many);
        var dialog = new ProductBatchesWindow("Товар с 30 партиями", "шт", true, _ => Task.FromResult(many), (_, _, _, _) => Task.FromResult(report));
        try
        {
            _ = dialog.ShowDialog(owner);
            UiShot.Settle(12);
            dialog.RowsPanel.Children.Count.Should().BeGreaterThanOrEqualTo(30);
            dialog.Bounds.Height.Should().BeLessThanOrEqualTo(600, "окно не выше экрана");

            var close = UiDrive.Find<Button>(dialog, "BatchesClose");
            var closeBottom = close.TranslatePoint(new Point(0, close.Bounds.Height), dialog)!.Value.Y;
            closeBottom.Should().BeLessThanOrEqualTo(dialog.Bounds.Height + 1, "кнопка «Закрыть» не обрезана");
            close.IsEffectivelyVisible.Should().BeTrue();

            var scroll = UiDrive.Find<ScrollViewer>(dialog, "BatchesRowsScroll");
            scroll.Extent.Height.Should().BeGreaterThan(scroll.Viewport.Height, "30 строк не помещаются — таблица прокручивается внутри");
            scroll.VerticalScrollBarVisibility.Should().Be(Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);

            // «Итого» закреплена под таблицей и не уезжает вместе со строками
            var totals = UiDrive.Find<Border>(dialog, "BatchesTotals");
            totals.IsEffectivelyVisible.Should().BeTrue();
            var totalsBottom = totals.TranslatePoint(new Point(0, totals.Bounds.Height), dialog)!.Value.Y;
            totalsBottom.Should().BeLessThanOrEqualTo(closeBottom);
            NoOverlap(dialog, close, totals, scroll);

            // прокрутка вниз показывает последнюю строку, не двигая «Закрыть» и «Итого»
            scroll.Offset = new Vector(0, scroll.Extent.Height);
            UiShot.Settle(4);
            scroll.Offset.Y.Should().BeGreaterThan(0);
            close.TranslatePoint(new Point(0, close.Bounds.Height), dialog)!.Value.Y.Should().BeApproximately(closeBottom, 1);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void ProductBatchesWindow_Totals_ShowSoldRevenueCostProfitMargin()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        ModalShell.WorkingAreaForTests = new Size(1366, 768);
        using var shotHost = UiShot.Render(owner, new UiSize(1366, 768));
        var many = ManyBatches(5);
        var report = ServerReport(many);
        var dialog = new ProductBatchesWindow("Товар", "шт", true, _ => Task.FromResult(many), (_, _, _, _) => Task.FromResult(report));
        try
        {
            _ = dialog.ShowDialog(owner);
            UiShot.Settle(10);
            var totals = UiDrive.Find<Border>(dialog, "BatchesTotals");
            totals.IsEffectivelyVisible.Should().BeTrue();
            var text = string.Join(" ", totals.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            text.Should().Contain("Итого").And.Contain("Продано").And.Contain("Выручка").And.Contain("Себестоимость").And.Contain("Прибыль").And.Contain("Маржа");
            text.Should().Contain(BatchProfitText.TotalCost(report, true)).And.Contain(BatchProfitText.TotalProfit(report, true)).And.Contain(BatchProfitText.TotalMargin(report, true));
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void ProductBatchesWindow_Totals_WithoutRight_HidesCostProfitMargin()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        ModalShell.WorkingAreaForTests = new Size(1366, 768);
        using var shotHost = UiShot.Render(owner, new UiSize(1366, 768));
        var many = ManyBatches(5);
        var report = ServerReport(many);
        var dialog = new ProductBatchesWindow("Товар", "шт", false, _ => Task.FromResult(many), (_, _, _, _) => Task.FromResult(report));
        try
        {
            _ = dialog.ShowDialog(owner);
            UiShot.Settle(10);
            var totals = UiDrive.Find<Border>(dialog, "BatchesTotals");
            var text = string.Join(" ", totals.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            text.Should().NotContain(BatchProfitText.TotalCost(report, true)).And.NotContain(BatchProfitText.TotalProfit(report, true)).And.NotContain(BatchProfitText.TotalMargin(report, true));
            text.Should().Contain("—");
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void ProductBatchesWindow_ServerReport_ShowsHintInsteadOfStandingNotes()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        ModalShell.WorkingAreaForTests = new Size(1366, 768);
        using var shotHost = UiShot.Render(owner, new UiSize(1366, 768));
        var many = ManyBatches(4);
        var dialog = new ProductBatchesWindow("Товар", "шт", true, _ => Task.FromResult(many), (_, _, _, _) => Task.FromResult(ServerReport(many)));
        try
        {
            _ = dialog.ShowDialog(owner);
            UiShot.Settle(10);
            var text = UiDrive.AllText(dialog);
            text.Should().NotContain("Комплекты и услуги", "постоянной подписи под таблицей нет");
            text.Should().NotContain("Продажи в долг учтены");
            dialog.HintForTests.Should().Contain("Комплекты и услуги").And.Contain("Продажи в долг учтены");
            UiDrive.Find<TextBlock>(dialog, "BatchesHint").IsEffectivelyVisible.Should().BeTrue();
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void ProductBatchesWindow_AccessDenied_ShowsNoRightText_AndNoTotals()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        ModalShell.WorkingAreaForTests = new Size(1366, 768);
        using var shotHost = UiShot.Render(owner, new UiSize(1366, 768));
        var many = ManyBatches(3);
        var denied = new BatchProfitReport { FromServer = true, AccessDenied = true };
        var dialog = new ProductBatchesWindow("Товар", "шт", true, _ => Task.FromResult(many), (_, _, _, _) => Task.FromResult(denied));
        try
        {
            _ = dialog.ShowDialog(owner);
            UiShot.Settle(10);
            UiDrive.AllText(dialog).Should().Contain(BatchProfitText.NoRightText());
            UiDrive.Find<Border>(dialog, "BatchesTotals").IsVisible.Should().BeFalse();
        }
        finally { dialog.Close(); }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public void ProductAnalytics_Switcher_Buttons_Are44High_AndServerReportShowsSupplierAndLot(int width, int height, AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var owner = new Window();
        using var shotHost = UiShot.Render(owner, new UiSize(width, height));
        var known = new List<StockBatch>
        {
            new("b1", 20, 8, 20, null, null, "A-77", "Ала-Тоо Сүт", new DateTime(2026, 11, 1), ""),
            new("b2", 20, 20, 35, null, null, "B-88", "Нурсүт", new DateTime(2026, 12, 1), ""),
        };
        var report = BatchProfit.FromAnalyticsRows(
        [
            new BatchProfitServerRow("b1", "p-batch-ui", "Т", "К", null, null, 20, 20, 8, 10, 400, 200, 200, 50),
            new BatchProfitServerRow("b2", "p-batch-ui", "Т", "К", null, null, 35, 20, 20, 4, 160, 140, 20, 12.5m),
        ], false, new BatchProfitServerTotals(14m, 560m, 340m, 220m), known);
        var window = new ProductAnalyticsWindow(Product, DateTime.Today.AddDays(-29), DateTime.Today, (_, _, _, _) => Task.FromResult(report), showCost: true, batchesOn: true, productId: "p-batch-ui");
        try
        {
            window.Show(owner);
            WaitLoaded(window);
            UiShot.Settle(10);
            UiDrive.Find<Button>(window, "ViewSummary").Bounds.Height.Should().BeGreaterThanOrEqualTo(44);
            UiDrive.Find<Button>(window, "ViewBatches").Bounds.Height.Should().BeGreaterThanOrEqualTo(44);

            // поставщик и номер партии — из products/{id}/batches/ (в отчёте сервера только supplier_id)
            var vm = window.BatchRowsForTests.Select(r => r.GetType().GetProperty("SupplierText")!.GetValue(r) as string).ToList();
            vm.Should().Contain(x => x!.Contains("Ала-Тоо Сүт") && x.Contains("A-77"));
            vm.Should().Contain(x => x!.Contains("Нурсүт") && x.Contains("B-88"));
        }
        finally { window.Close(); }
    }

    /// <summary>Отчёт сервера на заданную выручку (одна партия). Плитка «Выручка» берётся из локальной истории общей на класс БД (строки накапливаются от теста к тесту),
    /// поэтому отчёт строится под выручку плитки, взятую у самого окна.</summary>
    private static BatchProfitReport ReportWithRevenue(decimal revenue) => BatchProfit.FromAnalyticsRows(
        [new BatchProfitServerRow("b1", "p-batch-ui", "Т", "К", null, null, 20, 20, 8, 14, revenue, revenue / 2, revenue / 2, 50)],
        false, new BatchProfitServerTotals(14m, revenue, revenue / 2, revenue / 2));

    [AvaloniaFact]
    public void ProductAnalytics_ServerReport_EqualRevenue_NoStandingNotes_ButHint()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        using var shotHost = UiShot.Render(owner, new UiSize(1366, 768));
        ProductAnalyticsWindow? window = null;
        window = new ProductAnalyticsWindow(Product, DateTime.Today.AddDays(-29), DateTime.Today,
            (_, _, _, _) => Task.FromResult(ReportWithRevenue((decimal)window!.TileRevenueForTests)), showCost: true, batchesOn: true, productId: "p-batch-ui");
        try
        {
            window.Show(owner);
            WaitLoaded(window);
            UiShot.Settle(10);
            window.BatchNotesForTests.Should().BeEmpty($"выручка совпала с плиткой {window.TileRevenueForTests}");
            window.BatchesHintForTests.Should().NotBeNull().And.Contain("Комплекты и услуги");
            UiDrive.AllText(window).Should().Contain("Прибыль (по партиям)", "выручка совпала — плитка заменена");
        }
        finally { window!.Close(); }
    }

    [AvaloniaFact]
    public void ProductAnalytics_ServerReport_SmallerThanTile_ShowsBundlesNote()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        using var shotHost = UiShot.Render(owner, new UiSize(1366, 768));
        ProductAnalyticsWindow? window = null;
        window = new ProductAnalyticsWindow(Product, DateTime.Today.AddDays(-29), DateTime.Today,
            (_, _, _, _) => Task.FromResult(ReportWithRevenue((decimal)window!.TileRevenueForTests / 2m)), showCost: true, batchesOn: true, productId: "p-batch-ui");
        try
        {
            window.Show(owner);
            WaitLoaded(window);
            UiShot.Settle(10);
            window.BatchNotesForTests.Should().ContainSingle().Which.Should().Be(BatchProfitText.BundlesText());
        }
        finally { window!.Close(); }
    }

    [AvaloniaFact]
    public void ProductAnalytics_ServerReport_BiggerThanTile_ShowsDebtNote()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        using var shotHost = UiShot.Render(owner, new UiSize(1366, 768));
        ProductAnalyticsWindow? window = null;
        window = new ProductAnalyticsWindow(Product, DateTime.Today.AddDays(-29), DateTime.Today,
            (_, _, _, _) => Task.FromResult(ReportWithRevenue((decimal)window!.TileRevenueForTests + 100m)), showCost: true, batchesOn: true, productId: "p-batch-ui");
        try
        {
            window.Show(owner);
            WaitLoaded(window);
            UiShot.Settle(10);
            window.BatchNotesForTests.Should().ContainSingle().Which.Should().Be(BatchProfitText.DebtText());
        }
        finally { window!.Close(); }
    }
}
