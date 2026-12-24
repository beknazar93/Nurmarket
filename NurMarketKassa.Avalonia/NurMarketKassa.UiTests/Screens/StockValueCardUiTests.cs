using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Analytics;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-21 («Стоимость остатков» в аналитике программы владельца): настоящая карточка <see cref="StockValueCardView"/> на 1024×600, 800×600 и 1366×768, ru / ky / uz.
/// Проверяется: три плитки (закупка, продажа, прибыль) и строки-подсказки («закупка не указана», «в минусе») не налезают друг на друга и не шире окна; текст не обрезан (TextClipChecker);
/// таблица категорий — топ-5, «Все категории» раскрывает остальные, строки не пересекаются; без права на закупку — «—» и без падения; пустой каталог — нули без падения.</summary>
[Collection("UiScenarios")]
public sealed class StockValueCardUiTests : IDisposable
{
    private List<CatalogProductTileVm>? _savedProducts;

    public StockValueCardUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        if (_savedProducts != null)
        {
            CatalogCacheService.Products.Clear();
            CatalogCacheService.Products.AddRange(_savedProducts);
        }
    }

    private static string Code(AppLanguage l) => l == AppLanguage.Kyrgyz ? "ky" : l == AppLanguage.Uzbek ? "uz" : "ru";

    private void Seed()
    {
        _savedProducts ??= CatalogCacheService.Products.ToList();
        CatalogCacheService.Products.Clear();
        var rnd = new Random(21);
        var categories = new[] { "Бакалея", "Напитки", "Сухофрукты", "Электроника", "Үй тиричилик химиясы, тазалоочу жана жуучу каражаттар (оптом жана чекене)", "Молочные продукты", "Хозтовары", "Канцелярия" };
        for (var i = 0; i < 60; i++)
        {
            var t = new CatalogProductTileVm("sv" + i, "Товар " + i, (20 + rnd.Next(2000)) + ".50 сом", false)
            {
                Category = i % 13 == 0 ? null : categories[i % categories.Length],
                PurchasePrice = i % 7 == 0 ? 0 : 10 + rnd.Next(500), // у части товаров закупка не указана
                Unit = "шт",
            };
            t.Quantity = i % 9 == 0 ? -2 : i % 11 == 0 ? 0 : 10 + rnd.Next(500);
            CatalogCacheService.Products.Add(t);
        }
    }

    public static IEnumerable<object[]> Cases() =>
        new (int W, int H)[] { (1024, 600), (800, 600), (1366, 768) }
            .SelectMany(s => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek }.Select(l => new object[] { s.W, s.H, l }));

    private static Rect Box(Window w, Control c) => new(c.TranslatePoint(default, w) ?? default, c.Bounds.Size);

    private static void NoOverlap(IReadOnlyList<(string Name, Rect Box)> items, string tag, double tolerance = 1.5)
    {
        for (var i = 0; i < items.Count; i++)
            for (var j = i + 1; j < items.Count; j++)
                items[i].Box.Deflate(tolerance).Intersects(items[j].Box.Deflate(tolerance)).Should()
                    .BeFalse($"«{items[i].Name}» {items[i].Box} и «{items[j].Name}» {items[j].Box} не налезают {tag}");
    }

    private static void CheckLayout(Window window, StockValueCardView view, int width, string tag, string code, string shot)
    {
        var tiles = view.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("sec-kpi") && b.IsEffectivelyVisible).ToList();
        tiles.Count.Should().Be(3, $"три плитки: закупка, продажа, прибыль {tag}");
        NoOverlap(tiles.Select((t, i) => ($"плитка {i + 1}", Box(window, t))).ToList(), tag);
        foreach (var t in tiles)
            Box(window, t).Right.Should().BeLessThanOrEqualTo(width + 0.5, $"плитка не шире окна {tag}");

        // все текстовые блоки карточки (подсказки, заголовки, ячейки таблицы) не налезают друг на друга и не выходят за окно
        var texts = view.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text) && t.Bounds.Width > 0 && !t.GetVisualAncestors().OfType<Border>().Any(b => b.Classes.Contains("sec-kpi")))
            .ToList();
        texts.Should().NotBeEmpty(tag);
        NoOverlap(texts.Select(t => (t.Text!, Box(window, t))).ToList(), tag, 1.0);
        foreach (var t in texts)
            Box(window, t).Right.Should().BeLessThanOrEqualTo(width + 0.5, $"«{t.Text}» не шире окна {tag}");

        TextClipChecker.Find(window, shot, code).Should().BeEmpty($"текст не обрезан {tag}");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task Card_NoOverlap_NotClipped_AllCategoriesExpands(int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        Seed();
        var tag = $"({width}x{height} {Code(lang)})";
        var view = new StockValueCardView();
        var window = new Window { Width = width, Height = height, Content = new Border { Padding = new Thickness(16, 8), Child = view } };
        try
        {
            window.Show();
            // с правом на закупку — всё считается и показывается
            view.Show(StockAnalytics.Build(CatalogCacheService.Products.ToArray(), showPurchase: true), CatalogCacheService.Products.Count);
            UiShot.Settle(8);
            CheckLayout(window, view, width, tag, Code(lang), "stock-value");

            var button = view.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.Name == "StockValueToggle");
            var rowsBefore = view.GetVisualDescendants().OfType<Grid>().First(g => g.ColumnDefinitions.Count == 4).Children.Count;
            rowsBefore.Should().Be(4 * (1 + StockValueCardView.TopCategories), $"топ-{StockValueCardView.TopCategories} категорий и шапка {tag}");

            // «Все категории» раскрывает остальные
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(6);
            var rowsAfter = view.GetVisualDescendants().OfType<Grid>().First(g => g.ColumnDefinitions.Count == 4).Children.Count;
            rowsAfter.Should().BeGreaterThan(rowsBefore, $"список категорий раскрылся {tag}");
            CheckLayout(window, view, width, tag, Code(lang), "stock-value-open");

            // без права на закупку: «—» вместо закупки и прибыли, плитки на месте
            view.Show(StockAnalytics.Build(CatalogCacheService.Products.ToArray(), showPurchase: false), CatalogCacheService.Products.Count);
            UiShot.Settle(6);
            CheckLayout(window, view, width, tag, Code(lang), "stock-value-nopurchase");
            view.GetVisualDescendants().OfType<TextBlock>().Count(t => t.Text == "—").Should().BeGreaterThanOrEqualTo(2, $"закупка и прибыль скрыты {tag}");

            // пустой каталог: нули, без падения
            view.Show(StockAnalytics.Build([], showPurchase: true), 0);
            UiShot.Settle(6);
            view.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("sec-kpi") && b.IsEffectivelyVisible).Should().Be(3, tag);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-21 (приёмка Fable, Н-6): товар дешевле закупки — «наценка −20 %», без «+-».</summary>
    [AvaloniaFact]
    public async Task NegativeProfit_MarkupHasNoPlusMinus()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        _savedProducts ??= CatalogCacheService.Products.ToList();
        CatalogCacheService.Products.Clear();
        var loss = new CatalogProductTileVm("sv-loss", "Убыточный", "8.00 сом", false) { Category = "Бакалея", PurchasePrice = 10, Unit = "шт" };
        loss.Quantity = 5;
        CatalogCacheService.Products.Add(loss);
        var view = new StockValueCardView();
        var window = new Window { Width = 1024, Height = 600, Content = view };
        try
        {
            window.Show();
            view.Show(StockAnalytics.Build(CatalogCacheService.Products.ToArray(), showPurchase: true), 1);
            UiShot.Settle(4);
            var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            texts.Should().NotContain(s => s.Contains("+-") || s.Contains("+−"), "наценка в минусе — без «+»");
            texts.Should().Contain(s => s.Contains("наценка -") || s.Contains("наценка −"), "минус виден");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
