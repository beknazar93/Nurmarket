using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-18 (владелец: «в Маркетплейс в Функции добавь фильтр»): отбор плиток в списке «Функции» — поиск по названию и описанию, чипы состояния
/// (Все / Установленные / Не установленные / Бесплатные / Платные) и выпадающий список разделов; условия сочетаются; пустой результат — «Ничего не найдено» + «Сбросить фильтр».
/// Логика (<see cref="MarketplaceFeatureFilter"/>) проверяется без окна, панель — в окне Маркетплейса: 1024×640 и 1366×768, светлая и сенсорная тема, ru/ky/uz — без налезаний и обрезки.</summary>
[Collection("UiScenarios")]
public sealed class MarketplaceFeatureFilterUiTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "feature-filter-" + Guid.NewGuid().ToString("N")[..8]);
    private IDisposable? _fixture;
    private readonly bool _savedTmz;

    public MarketplaceFeatureFilterUiTests()
    {
        TestHost.Ensure();
        MarketplaceStoreView.ResetRememberedStatusForTests(); // 2026-12-18: состояние фильтра помнится статически — каждый тест начинает с «Все»
        _savedTmz = UserPreferences.Instance.StockTurnoverInstalled;
        UserPreferences.Instance.StockTurnoverInstalled = false;
    }

    public void Dispose()
    {
        UserPreferences.Instance.StockTurnoverInstalled = _savedTmz;
        MarketplaceStoreView.ResetRememberedStatusForTests();
        _fixture?.Dispose();
        ServerCapabilities.ResetMemoryForTests();
        ModalShell.WorkingAreaForTests = null;
        PublicModules.SetForTests(null);
        TariffDraft.ResetForTests();
    }

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", AppLanguage.English => "en", AppLanguage.Turkish => "tr", _ => "ru" };

    // ------------------------------------------------------------------ логика отбора (без окна)

    private static MarketplaceItem Item(string id, string title, string line = "", MarketplaceGroup group = MarketplaceGroup.Warehouse,
        MarketplaceStatus status = MarketplaceStatus.Available, MarketplacePrice? price = null, MarketplaceKind kind = MarketplaceKind.Feature, bool priceUnknown = false) =>
        new() { Id = id, Title = title, ShortDescription = line, Kind = kind, Group = group, Status = status, Price = price, PriceUnknown = priceUnknown };

    private static List<MarketplaceItem> Sample() =>
    [
        Item("a", "Весы и этикетки", "Печать ценников на весах", MarketplaceGroup.Warehouse, MarketplaceStatus.Installed),
        Item("b", "Отчёт по ТМЗ", "Оборотная ведомость", MarketplaceGroup.Owner),
        Item("c", "Телеграм-бот", "Заказы из мессенджера", MarketplaceGroup.Sales, MarketplaceStatus.Paid, new MarketplacePrice(300m, MarketplacePricePeriod.PerMonth)),
        Item("d", "Торг бота", "Скоро", MarketplaceGroup.Sales, MarketplaceStatus.ComingSoon),
        Item("e", "Новая функция", "Цена уточняется", MarketplaceGroup.Owner, MarketplaceStatus.Available, null, MarketplaceKind.Feature, priceUnknown: true),
        Item("f", "Тёмная тема", "Оформление", MarketplaceGroup.Themes, MarketplaceStatus.Available, null, MarketplaceKind.Theme),
        Item("g", "Услуга настройки", "Подключим за вас", MarketplaceGroup.Packs, MarketplaceStatus.Available, new MarketplacePrice(1000m), MarketplaceKind.Service),
    ];

    private static string[] Ids(IEnumerable<MarketplaceItem> items) => items.Select(i => i.Id).OrderBy(x => x).ToArray();

    [Fact]
    public void Status_chips_split_the_features()
    {
        var s = Sample();
        Ids(MarketplaceFeatureFilter.Apply(s, null, FeatureStatusFilter.All, null)).Should().Equal("a", "b", "c", "d", "e", "g"); // тема в «Функции» не входит
        Ids(MarketplaceFeatureFilter.Apply(s, null, FeatureStatusFilter.Installed, null)).Should().Equal("a");
        Ids(MarketplaceFeatureFilter.Apply(s, null, FeatureStatusFilter.NotInstalled, null)).Should().Equal("b", "c", "d", "e", "g");
        Ids(MarketplaceFeatureFilter.Apply(s, null, FeatureStatusFilter.Paid, null)).Should().Equal("c", "g");
        // «Бесплатные»: без цены, не «Скоро», не «Цена уточняется», не платная
        Ids(MarketplaceFeatureFilter.Apply(s, null, FeatureStatusFilter.Free, null)).Should().Equal("a", "b");
    }

    [Fact]
    public void Group_search_and_status_combine()
    {
        var s = Sample();
        Ids(MarketplaceFeatureFilter.Apply(s, null, FeatureStatusFilter.All, MarketplaceGroup.Sales)).Should().Equal("c", "d");
        Ids(MarketplaceFeatureFilter.Apply(s, null, FeatureStatusFilter.Paid, MarketplaceGroup.Sales)).Should().Equal("c");
        Ids(MarketplaceFeatureFilter.Apply(s, null, FeatureStatusFilter.Installed, MarketplaceGroup.Sales)).Should().BeEmpty();
        Ids(MarketplaceFeatureFilter.Apply(s, "ТМЗ", FeatureStatusFilter.All, null)).Should().Equal("b");
        Ids(MarketplaceFeatureFilter.Apply(s, "тмз", FeatureStatusFilter.Free, MarketplaceGroup.Owner)).Should().Equal("b");
        Ids(MarketplaceFeatureFilter.Apply(s, "тмз", FeatureStatusFilter.Paid, null)).Should().BeEmpty();
    }

    [Fact]
    public void Search_is_case_insensitive_and_looks_in_title_and_description()
    {
        var s = Sample();
        Ids(MarketplaceFeatureFilter.Apply(s, "ВЕСЫ", FeatureStatusFilter.All, null)).Should().Equal("a");
        Ids(MarketplaceFeatureFilter.Apply(s, "ценников", FeatureStatusFilter.All, null)).Should().Equal("a"); // слово только в описании
        Ids(MarketplaceFeatureFilter.Apply(s, "  ", FeatureStatusFilter.All, null)).Should().HaveCount(6, "пустой запрос ничего не отсеивает");
        Ids(MarketplaceFeatureFilter.Apply(s, "яяяяя", FeatureStatusFilter.All, null)).Should().BeEmpty();
    }

    [Fact]
    public void Groups_list_has_only_feature_groups_in_showcase_order()
    {
        MarketplaceFeatureFilter.Groups(Sample()).Should().Equal(MarketplaceGroup.Sales, MarketplaceGroup.Warehouse, MarketplaceGroup.Owner, MarketplaceGroup.Packs); // темы не в списке
    }

    // ------------------------------------------------------------------ окно

    private static MarketplaceItem TmzCard() =>
        new LocalMarketplaceCatalogSource(_ => { }).GetItems().Single(i => i.Id == "module:" + MarketplaceFeatureCards.StockTurnover);

    [AvaloniaFact]
    public async Task Panel_filters_the_grid_and_empty_result_offers_reset()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        _fixture = TariffBuilderFixture.Apply(_dir, "condition", "repair");
        ServerCapabilities.ResetMemoryForTests();
        ModalShell.WorkingAreaForTests = new Size(1366, 768);
        var window = new MarketplaceWindow();
        try
        {
            using (UiShot.Render(window, new UiSize(1366, 768))) { }
            var store = window.GetVisualDescendants().OfType<MarketplaceStoreView>().First();
            store.SetFilter(MarketplaceFilter.Features);
            UiShot.Settle(6);
            store.FeaturePanelForTest.IsVisible.Should().BeTrue("в списке «Функции» панель фильтра видна");
            var tmz = TmzCard().Title;

            UiDrive.AllText(window).Should().Contain(tmz, "«Все»: карточка отчёта по ТМЗ на месте (не установлена)");
            store.SetFeatureFilterForTest(FeatureStatusFilter.Installed, null);
            UiShot.Settle(4);
            UiDrive.AllText(window).Should().NotContain(tmz, "«Установленные»: неустановленный отчёт скрыт");
            store.SetFeatureFilterForTest(FeatureStatusFilter.NotInstalled, null);
            UiShot.Settle(4);
            UiDrive.AllText(window).Should().Contain(tmz, "«Не установленные»: отчёт виден");

            // поиск по названию, без учёта регистра, сразу
            var search = store.GetVisualDescendants().OfType<TextBox>().First();
            store.SetFeatureFilterForTest(FeatureStatusFilter.All, null);
            search.Text = "ОБОРОТНАЯ ВЕДОМОСТЬ";
            UiShot.Settle(4);
            UiDrive.AllText(window).Should().Contain(tmz);

            // пусто: поиск, которого нет
            search.Text = "яяяяяяяя";
            UiShot.Settle(4);
            var all = UiDrive.AllText(window);
            all.Should().Contain("Ничего не найдено");
            all.Should().Contain("Сбросить фильтр");
            var reset = window.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Сбросить фильтр");
            UiDrive.Click(window, reset);
            UiShot.Settle(6);
            UiDrive.AllText(window).Should().Contain(tmz, "«Сбросить фильтр» возвращает весь список");
            (search.Text ?? "").Should().BeEmpty();
            UiDrive.AllText(window).Should().NotContain("Ничего не найдено");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-18: вне «Функций» в панели только «Все / Установленные»; выбранное состояние помнится при переходе между вкладками.</summary>
    [AvaloniaFact]
    public async Task Panel_outside_features_has_only_all_and_installed_and_state_is_remembered()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        _fixture = TariffBuilderFixture.Apply(_dir, "condition", "repair");
        ServerCapabilities.ResetMemoryForTests();
        ModalShell.WorkingAreaForTests = new Size(1000, 820);
        var window = new MarketplaceWindow();
        try
        {
            using (UiShot.Render(window, new UiSize(1000, 820))) { }
            var store = window.GetVisualDescendants().OfType<MarketplaceStoreView>().First();
            string[] Labels() => store.FeaturePanelForTest.Children.OfType<Button>().Select(b => b.Content as string ?? "").ToArray();
            string? Active() => store.FeaturePanelForTest.Children.OfType<Button>().FirstOrDefault(b => b.Classes.Contains("active"))?.Content as string;

            store.SetFilter(MarketplaceFilter.Features);
            UiShot.Settle(6);
            Labels().Should().HaveCount(5, "«Функции»: все пять состояний");
            store.SetFeatureFilterForTest(FeatureStatusFilter.Paid, null);
            Active().Should().Be("Платные");

            foreach (var tab in new[] { MarketplaceFilter.Themes, MarketplaceFilter.Layouts, MarketplaceFilter.All })
            {
                store.SetFilter(tab);
                UiShot.Settle(6);
                store.FeaturePanelForTest.IsVisible.Should().BeTrue(tab.ToString());
                Labels().Should().Equal(new[] { "Все", "Установленные" }, $"{tab}: только «Все / Установленные»");
                store.FeaturePanelForTest.Children.OfType<ComboBox>().Should().BeEmpty($"{tab}: списка разделов нет");
                Active().Should().Be("Все", $"{tab}: «Платные» вне «Функций» читается как «Все»");
            }

            // «Установленные» выбираем на вкладке «Виды» — они же остаются выбранными при возврате и в «Функциях»
            store.SetFilter(MarketplaceFilter.Layouts);
            UiShot.Settle(6);
            UiDrive.Click(window, store.FeaturePanelForTest.Children.OfType<Button>().First(b => b.Content as string == "Установленные"));
            UiShot.Settle(6);
            Active().Should().Be("Установленные");
            store.SetFilter(MarketplaceFilter.Themes);
            UiShot.Settle(6);
            Active().Should().Be("Установленные", "состояние помнится между вкладками");
            store.SetFilter(MarketplaceFilter.Features);
            UiShot.Settle(6);
            Active().Should().Be("Установленные", "и при возврате в «Функции»");
            Labels().Should().HaveCount(5);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(UiTheme.Light, AppLanguage.Russian, 1366, 768)]
    [InlineData(UiTheme.Light, AppLanguage.Kyrgyz, 1366, 768)]
    [InlineData(UiTheme.Light, AppLanguage.Uzbek, 1366, 768)]
    [InlineData(UiTheme.Light, AppLanguage.Russian, 1024, 640)]
    [InlineData(UiTheme.Light, AppLanguage.Kyrgyz, 1024, 640)]
    [InlineData(UiTheme.Light, AppLanguage.Uzbek, 1024, 640)]
    [InlineData(UiTheme.Touch, AppLanguage.Russian, 1366, 768)]
    [InlineData(UiTheme.Touch, AppLanguage.Kyrgyz, 1024, 640)]
    [InlineData(UiTheme.Touch, AppLanguage.Uzbek, 1024, 640)]
    public async Task Filter_panel_and_empty_state_do_not_overlap_or_clip(UiTheme theme, AppLanguage lang, int width, int height)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        _fixture = TariffBuilderFixture.Apply(_dir, "condition", "repair");
        ServerCapabilities.ResetMemoryForTests();
        ModalShell.WorkingAreaForTests = new Size(width, height);
        var window = new MarketplaceWindow();
        var label = $"{theme} {lang} {width}×{height}";
        try
        {
            using (UiShot.Render(window, new UiSize(width, height))) { }
            var store = window.GetVisualDescendants().OfType<MarketplaceStoreView>().First();
            store.SetFilter(MarketplaceFilter.Features);
            UiShot.Settle(6);
            store.FeaturePanelForTest.IsVisible.Should().BeTrue(label);
            store.FeaturePanelForTest.Children.Should().HaveCount(6, "пять чипов состояния и выпадающий список разделов");
            TextClipChecker.Find(window, "feature-filter", Code(lang)).Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{label}: подписи панели не обрезаны");
            FormFieldsOverlapUiTests.FindViolations(window, "feature-filter").Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{label}: поля панели не налезают");
            using (var shot = UiShot.Render(window))
                MarketplaceModuleLinesTests.Save(shot, $"marketplace-feature-filter-{theme.ToString().ToLowerInvariant()}-{Code(lang)}-{width}x{height}");

            // пустой результат: тоже без налезаний
            store.GetVisualDescendants().OfType<TextBox>().First().Text = "яяяяяяяя";
            UiShot.Settle(4);
            UiDrive.AllText(window).Should().Contain(lang switch { AppLanguage.Kyrgyz => "Эч нерсе табылган жок", AppLanguage.Uzbek => "Hech narsa topilmadi", _ => "Ничего не найдено" });
            TextClipChecker.Find(window, "feature-filter-empty", Code(lang)).Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{label}: пустое состояние не обрезано");
            FormFieldsOverlapUiTests.FindViolations(window, "feature-filter-empty").Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{label}: пустое состояние не налезает");
            using (var shot = UiShot.Render(window))
                MarketplaceModuleLinesTests.Save(shot, $"marketplace-feature-filter-empty-{theme.ToString().ToLowerInvariant()}-{Code(lang)}-{width}x{height}");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ 2026-12-18: удобство витрины (чипы, поиск, плитки, ленты, «НОВОЕ»)

    [AvaloniaTheory]
    [InlineData(UiTheme.Light, AppLanguage.Russian, 1000, 820)]
    [InlineData(UiTheme.Light, AppLanguage.Kyrgyz, 1000, 820)]
    [InlineData(UiTheme.Light, AppLanguage.Uzbek, 1000, 820)]
    [InlineData(UiTheme.Light, AppLanguage.Russian, 1024, 640)]
    [InlineData(UiTheme.Light, AppLanguage.Kyrgyz, 1024, 640)]
    [InlineData(UiTheme.Dark, AppLanguage.Russian, 1366, 768)]
    [InlineData(UiTheme.Touch, AppLanguage.Uzbek, 1024, 640)]
    [InlineData(UiTheme.Light, AppLanguage.Russian, 1920, 1080)]
    public async Task Storefront_chips_wrap_and_nothing_is_cut_or_overlapping(UiTheme theme, AppLanguage lang, int width, int height)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        _fixture = TariffBuilderFixture.Apply(_dir, "condition", "repair");
        ServerCapabilities.ResetMemoryForTests();
        ModalShell.WorkingAreaForTests = new Size(width, height);
        var window = new MarketplaceWindow();
        var label = $"{theme} {lang} {width}×{height}";
        try
        {
            using (UiShot.Render(window, new UiSize(width, height))) { }
            var store = window.GetVisualDescendants().OfType<MarketplaceStoreView>().First();
            store.SetFilter(MarketplaceFilter.All);
            UiShot.Settle(6);

            // 1. чипы разделов переносятся: каждый целиком внутри окна и внутри своей панели
            var chips = store.ChipsPanelForTest.Children.OfType<Button>().ToList();
            chips.Count.Should().BeGreaterThanOrEqualTo(6, label);
            foreach (var chip in chips)
            {
                var p = chip.TranslatePoint(default, window);
                p.Should().NotBeNull(label);
                p!.Value.X.Should().BeGreaterThanOrEqualTo(-0.5, $"{label}: чип «{chip.Content}» не уходит влево");
                (p.Value.X + chip.Bounds.Width).Should().BeLessThanOrEqualTo(window.Bounds.Width + 0.5, $"{label}: чип «{chip.Content}» не обрезан справа");
                (chip.Bounds.Right).Should().BeLessThanOrEqualTo(store.ChipsPanelForTest.Bounds.Width + 0.5, $"{label}: чип «{chip.Content}» внутри панели чипов");
            }

            // 2. поле поиска: подсказка помещается (текст не шире поля за вычетом отступов 36+12)
            var search = store.GetVisualDescendants().OfType<TextBox>().First();
            var typeface = new Avalonia.Media.Typeface(search.FontFamily);
            var need = new Avalonia.Media.FormattedText(search.Watermark ?? "", System.Globalization.CultureInfo.CurrentUICulture, Avalonia.Media.FlowDirection.LeftToRight, typeface, search.FontSize, null).Width;
            need.Should().BeLessThanOrEqualTo(search.Bounds.Width - 48 + 1, $"{label}: подсказка поиска «{search.Watermark}» помещается");

            // 3. ленты на «Все» открыты с нуля: первая плитка не обрезана слева
            foreach (var sv in store.GetVisualDescendants().OfType<ScrollViewer>().Where(v => v.HorizontalScrollBarVisibility == Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden))
                sv.Offset.X.Should().BeApproximately(0, 0.5, $"{label}: лента начинается с первой плитки");

            // 4. «НОВОЕ» — не шум: не более шести на всём каталоге и на экране
            new LocalMarketplaceCatalogSource(_ => { }).GetItems().Count(i => i.IsNew).Should().BeLessThanOrEqualTo(6, label);
            store.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("mp-badge-new") && b.IsEffectivelyVisible).Should().BeLessThanOrEqualTo(6, label);

            TextClipChecker.Find(window, "storefront-all", Code(lang)).Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{label}: подписи витрины не обрезаны");
            FormFieldsOverlapUiTests.FindViolations(window, "storefront-all").Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{label}: поля витрины не налезают");
            using (var shot = UiShot.Render(window))
                MarketplaceModuleLinesTests.Save(shot, $"marketplace-storefront-all-{theme.ToString().ToLowerInvariant()}-{Code(lang)}-{width}x{height}");

            // 6. панель состояния в «Функциях» компактна (не выше двух строк по 34 px) и целиком в окне
            store.SetFilter(MarketplaceFilter.Features);
            UiShot.Settle(6);
            store.FeaturePanelForTest.Bounds.Height.Should().BeLessThanOrEqualTo(34 * 2 + 12 + 2 + 0.5, $"{label}: панель состояния не выше двух строк");
            foreach (var child in store.FeaturePanelForTest.Children.OfType<Control>())
            {
                var p = child.TranslatePoint(default, window);
                (p!.Value.X + child.Bounds.Width).Should().BeLessThanOrEqualTo(window.Bounds.Width + 0.5, $"{label}: элемент панели состояния не обрезан справа");
            }
            store.FeaturePanelForTest.Children.OfType<Button>().Select(b => b.Content as string).Should().Contain(
                lang switch { AppLanguage.Kyrgyz => "Кошумча төлөмсүз", AppLanguage.Uzbek => "Qo'shimcha to'lovsiz", _ => "Без доплаты" }, $"{label}: чип «Без доплаты»");
            TextClipChecker.Find(window, "storefront-features", Code(lang)).Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{label}: подписи списка «Функции» не обрезаны");
            FormFieldsOverlapUiTests.FindViolations(window, "storefront-features").Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{label}: поля списка «Функции» не налезают");
            using (var shot = UiShot.Render(window))
                MarketplaceModuleLinesTests.Save(shot, $"marketplace-storefront-features-{theme.ToString().ToLowerInvariant()}-{Code(lang)}-{width}x{height}");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Tile_status_line_with_check_is_one_line_with_tooltip()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var item = new MarketplaceItem { Id = "x", Title = "Тест", Kind = MarketplaceKind.Feature, Status = MarketplaceStatus.Installed, StatusText = "Входит в ваш тариф" };
        // 188 px — ширина плитки минус отступы карточки (≈ 150), и совсем узкая 110 — текст сокращается многоточием, но остаётся одной строкой
        foreach (var w in new[] { 150, 110 })
        {
            var line = MarketplaceStoreView.BuildStatusLine(item);
            var window = new Window { Content = new Border { Width = w, Child = line } };
            try
            {
                using var _ = UiShot.Render(window, new UiSize(300, 120));
                var text = line.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Входит в ваш тариф");
                text.Bounds.Height.Should().BeLessThan(24, $"ширина {w}: статус в одну строку");
                text.TextTrimming.Should().Be(Avalonia.Media.TextTrimming.CharacterEllipsis);
                var mark = line.GetVisualDescendants().OfType<Avalonia.Controls.PathIcon>().First();
                var markY = mark.TranslatePoint(new Point(0, mark.Bounds.Height / 2), window)!.Value.Y;
                var textY = text.TranslatePoint(new Point(0, text.Bounds.Height / 2), window)!.Value.Y;
                Math.Abs(markY - textY).Should().BeLessThan(4, $"ширина {w}: галочка рядом с текстом, на одной линии");
                ToolTip.GetTip(line).Should().Be("Входит в ваш тариф", "полный текст — в подсказке");
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
    }
}
