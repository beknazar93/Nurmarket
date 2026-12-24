using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-21 (отзывы клиентов): (1) в поиске «Склад → Штрихкоды → Печать» есть «✕» очистки: виден только при тексте, стирает его, сразу возвращает весь список и оставляет курсор в поле;
/// (2) в карточке товара (✎ из приёмки и «Склад → Товары») у списков «Категория» и «Бренд» есть поиск: набор сужает список по вхождению без учёта регистра (кириллица), выбор ставит значение,
/// «— не указано —» остаётся (категория необязательна). 1024×600, без налезания полей.</summary>
[Collection("UiScenarios")]
public sealed class SearchClearAndCategoryFilterUiTests : IDisposable
{
    private readonly bool _savedUnlocked = UserPreferences.Instance.BulkPriceTagUnlocked;
    private readonly string? _savedQuick = UserPreferences.Instance.QuickLabelsJson;
    private readonly string? _savedPrinterPath = UserPreferences.Instance.LabelPrinterDevicePath;
    private readonly Func<IReadOnlyList<DiscoveredPrinter>>? _savedPrinters = BarcodePrintView.PrinterListOverride;
    private readonly string? _savedPath = ShelfPriceTracker.PathOverride;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "searchclear-" + Guid.NewGuid().ToString("N")[..8]);
    private List<CatalogProductTileVm>? _savedProducts;

    public SearchClearAndCategoryFilterUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        Directory.CreateDirectory(_dir);
        ShelfPriceTracker.PathOverride = Path.Combine(_dir, ShelfPriceTracker.FileName);
        UserPreferences.Instance.QuickLabelsJson = "{\"TemplateId\":\"quick\"}";
    }

    public void Dispose()
    {
        UserPreferences.Instance.BulkPriceTagUnlocked = _savedUnlocked;
        UserPreferences.Instance.QuickLabelsJson = _savedQuick;
        UserPreferences.Instance.LabelPrinterDevicePath = _savedPrinterPath;
        BarcodePrintView.PrinterListOverride = _savedPrinters;
        ShelfPriceTracker.PathOverride = _savedPath;
        ModalShell.WorkingAreaForTests = null;
        if (_savedProducts != null)
        {
            CatalogCacheService.Products.Clear();
            CatalogCacheService.Products.AddRange(_savedProducts);
        }
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private void Seed()
    {
        _savedProducts ??= CatalogCacheService.Products.ToList();
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.Add(new CatalogProductTileVm("w1", "Яблоки весовые", "120.00 сом", false) { Barcode = "2900001000000", Unit = "кг", Quantity = 30 });
        CatalogCacheService.Products.Add(new CatalogProductTileVm("p1", "Печенье штучное", "50.00 сом", false) { Barcode = "4870145100001", Unit = "шт", Quantity = 9 });
        CatalogCacheService.Products.Add(new CatalogProductTileVm("p2", "Вафли штучные", "40.00 сом", false) { Barcode = "4870145100002", Unit = "шт", Quantity = 1 });
        UserPreferences.Instance.BulkPriceTagUnlocked = true;
        BarcodePrintView.PrinterListOverride = () => [new DiscoveredPrinter("Тестовый принтер", "TEST-PRN")];
        UserPreferences.Instance.LabelPrinterDevicePath = "TEST-PRN";
    }

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Button ClearButton(Control root) =>
        root.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "barcode-search-clear");

    // ───────────── «✕» в поиске «Печать» ─────────────

    [AvaloniaTheory]
    [InlineData(1024, 600, AppLanguage.Russian)]
    [InlineData(1024, 600, AppLanguage.Kyrgyz)]
    public async Task PrintSearch_ClearButton_ShowsOnlyWithText_ClearsReappliesFilter_KeepsFocus(int w, int h, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        Seed();
        var window = new BarcodePrintSectionWindow(LabelsHubMode.Print) { SizeToContent = SizeToContent.Manual, Width = w, Height = h };
        window.Show();
        try
        {
            UiShot.Settle(8, 40);
            var view = window.Hub.PrintHost.View!;
            var search = (TextBox)view.SearchBox;
            var clear = ClearButton(view);
            view.FoundCount.Should().Be(3);
            clear.IsEffectivelyVisible.Should().BeFalse("пока в поле пусто, «✕» не показывается");

            view.SearchText = "печ"; // нижний регистр: ищем «Печенье» (SearchText — как набор в поле, без ожидания таймера)
            UiShot.Settle(8, 60);
            clear.IsEffectivelyVisible.Should().BeTrue("с текстом «✕» виден");
            clear.Bounds.Height.Should().BeGreaterThanOrEqualTo(36, "достаточно крупная цель для пальца");
            view.FoundCount.Should().Be(1);
            FormFieldsOverlapUiTests.FindViolations(window, "print-search-clear").Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"поля не налезают ({w}x{h} {lang})");

            Click(clear);
            UiShot.Settle(4, 40);
            search.Text.Should().BeNullOrEmpty("нажатие стирает текст");
            view.FoundCount.Should().Be(3, "фильтр применён сразу, список снова полный");
            clear.IsEffectivelyVisible.Should().BeFalse("после очистки «✕» скрыт");
            window.FocusManager!.GetFocusedElement().Should().BeSameAs(search, "курсор остаётся в поле поиска");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ───────────── поиск категории в карточке товара ─────────────

    private static readonly string[] Categories = ["ВФ", "ВЫЖИМНОЙ", "ГАЗ", "ГАЙКА", "ГЕНЕРАТОР"];

    private static ProductEditDialog OpenCard()
    {
        var dlg = new ProductEditDialog(null!, new CatalogProductTileVm("pe-1", "Гайка М8", "5.00 сом", false) { Barcode = "4870145100009", Unit = "шт", Quantity = 5 });
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        typeof(ProductEditDialog).GetField("_categoryOptions", flags)!.SetValue(dlg, Categories.ToList());
        typeof(ProductEditDialog).GetMethod("BuildCategoryOptions", flags)!.Invoke(dlg, null);
        return dlg;
    }

    private static string[] Shown(ProductEditDialog dlg) =>
        UiDrive.Find<ItemsControl>(dlg, "CategoryOptionsList").Items.OfType<Button>().Select(b => (string)b.Content!).ToArray();

    [AvaloniaTheory]
    [InlineData(1024, 600, AppLanguage.Russian)]
    [InlineData(1024, 600, AppLanguage.Uzbek)]
    public async Task ProductCard_CategorySearch_NarrowsList_SelectionSetsCategory_EmptyMeansNone(int w, int h, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        ModalShell.WorkingAreaForTests = new Avalonia.Size(w, h);
        var dlg = OpenCard();
        try
        {
            using var _ = UiShot.Render(dlg);
            UiShot.Settle(8);
            // Категория и бренд — на вкладке «Дополнительно» (пятая; содержимое вкладки строится при выборе)
            var tabs = UiDrive.Find<TabControl>(dlg, "ProductTabs");
            tabs.SelectedItem = tabs.Items.OfType<TabItem>().ElementAt(4);
            UiShot.Settle(8);
            UiDrive.Click(dlg, UiDrive.Find<Button>(dlg, "CategoryToggleButton"));
            var panel = UiDrive.Find<Border>(dlg, "CategoryOptionsPanel");
            panel.IsVisible.Should().BeTrue("список открылся");
            var filter = UiDrive.Find<TextBox>(dlg, "CategoryFilterBox");
            filter.IsEffectivelyVisible.Should().BeTrue();
            filter.Watermark.Should().NotBeNull();
            Shown(dlg).Should().HaveCount(Categories.Length + 1, "пустой поиск — весь список и «— не указано —»");

            filter.Text = "га"; // нижний регистр, кириллица: «ГАЗ», «ГАЙКА»
            UiShot.Settle(4);
            Shown(dlg).Skip(1).Should().Equal("ГАЗ", "ГАЙКА");
            filter.Text = "ЕНЕР"; // верхний регистр, вхождение в середине слова
            UiShot.Settle(4);
            Shown(dlg).Skip(1).Should().Equal("ГЕНЕРАТОР");
            FormFieldsOverlapUiTests.FindViolations(dlg, "category-search").Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"поля не налезают ({w}x{h} {lang})");

            Click(UiDrive.ButtonByText(dlg, "ГЕНЕРАТОР"));
            dlg.Category.Should().Be("ГЕНЕРАТОР", "выбор из суженного списка ставит категорию");
            panel.IsVisible.Should().BeFalse();

            // категория необязательна: «— не указано —» снимает её
            UiDrive.Click(dlg, UiDrive.Find<Button>(dlg, "CategoryToggleButton"));
            filter.Text.Should().BeNullOrEmpty("при повторном открытии поиск пуст");
            Shown(dlg).Should().HaveCount(Categories.Length + 1);
            Shown(dlg)[0].Should().StartWith("—");
            Click(UiDrive.Find<ItemsControl>(dlg, "CategoryOptionsList").Items.OfType<Button>().First());
            dlg.Category.Should().BeEmpty();

            // ничего не найдено: остаётся «— не указано —» и подсказка
            UiDrive.Click(dlg, UiDrive.Find<Button>(dlg, "CategoryToggleButton"));
            filter.Text = "ёёё";
            UiShot.Settle(4);
            var list = UiDrive.Find<ItemsControl>(dlg, "CategoryOptionsList");
            list.Items.OfType<Button>().Should().HaveCount(1);
            list.Items.OfType<TextBlock>().Should().HaveCount(1, "подсказка «Ничего не найдено»");
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }
    }
}
