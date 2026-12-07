using Avalonia;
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
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-07 (владелец: «добавь сверху как в складе весовые штучные итд» на вкладке «Штрихкоды»): над добавлением товаров в «Печати» и в отборе «Ценников на полки» — те же
/// фильтры «Единица продажи» (Весовые / Штучные / Поштучно из упаковки) и «Наличие» (Заканчивается / Нет в наличии), что сверху «Склада»; правила общие (ProductListFilters).
/// Настоящие окна в Avalonia.Headless; печать подменена.</summary>
[Collection("UiScenarios")]
public sealed class LabelFiltersUiTests : IDisposable
{
    private readonly bool _savedUnlocked = UserPreferences.Instance.BulkPriceTagUnlocked;
    private readonly string? _savedQuick = UserPreferences.Instance.QuickLabelsJson;
    private readonly string? _savedPrinterPath = UserPreferences.Instance.LabelPrinterDevicePath;
    private readonly Func<IReadOnlyList<DiscoveredPrinter>>? _savedPrinters = BarcodePrintView.PrinterListOverride;
    private readonly string? _savedPath = ShelfPriceTracker.PathOverride;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "labelfilters-" + Guid.NewGuid().ToString("N")[..8]);
    private List<CatalogProductTileVm>? _savedProducts;

    public LabelFiltersUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        Directory.CreateDirectory(_dir);
        ShelfPriceTracker.PathOverride = Path.Combine(_dir, ShelfPriceTracker.FileName);
        UserPreferences.Instance.QuickLabelsJson = "{\"TemplateId\":\"quick\"}"; // 2026-12-07: «Быстрая по галочкам»; рабочий шаблон соседнего теста не должен менять умолчание
    }

    public void Dispose()
    {
        UserPreferences.Instance.BulkPriceTagUnlocked = _savedUnlocked;
        UserPreferences.Instance.QuickLabelsJson = _savedQuick;
        UserPreferences.Instance.LabelPrinterDevicePath = _savedPrinterPath;
        BarcodePrintView.PrinterListOverride = _savedPrinters;
        ShelfPriceTracker.PathOverride = _savedPath;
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
        CatalogCacheService.Products.Add(new CatalogProductTileVm("w2", "Сыр весовой", "600.00 сом", false) { Barcode = "2900002000000", Unit = "кг", Quantity = 4 });
        CatalogCacheService.Products.Add(new CatalogProductTileVm("p1", "Печенье штучное", "50.00 сом", false) { Barcode = "4870145100001", Unit = "шт", Quantity = 9 });
        CatalogCacheService.Products.Add(new CatalogProductTileVm("p2", "Вафли штучные", "40.00 сом", false) { Barcode = "4870145100002", Unit = "шт", Quantity = 0 });
        CatalogCacheService.Products.Add(new CatalogProductTileVm("p3", "Конфеты штучные", "30.00 сом", false) { Barcode = "4870145100003", Unit = "шт", Quantity = 2, MinQuantity = 5 });
        CatalogCacheService.Products.Add(new CatalogProductTileVm("k1", "Сигареты пачка", "200.00 сом", false)
        {
            Barcode = "4870145100004", Unit = "шт", Quantity = 6,
            PieceOption = new ProductPackageOption { Name = "Штука", QuantityInPackage = 10, Unit = "шт", PieceUnitPrice = 20 },
        });
        UserPreferences.Instance.BulkPriceTagUnlocked = true;
        BarcodePrintView.PrinterListOverride = () => [new DiscoveredPrinter("Тестовый принтер", "TEST-PRN")];
        UserPreferences.Instance.LabelPrinterDevicePath = "TEST-PRN";
    }

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaTheory]
    [InlineData(1024, 600, AppLanguage.Russian)]
    [InlineData(1366, 768, AppLanguage.Kyrgyz)]
    public async Task Print_FiltersListProductsLikeTheWarehouse_AndAddAllTakesOnlyTheFound(int w, int h, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        Seed();
        var window = new BarcodePrintSectionWindow(LabelsHubMode.Quick) { SizeToContent = SizeToContent.Manual, Width = w, Height = h };
        window.Show();
        try
        {
            UiShot.Settle(8, 40);
            var quick = window.Hub.Quick;
            var bar = quick.KindFilter;
            bar.IsEffectivelyVisible.Should().BeTrue("фильтры стоят над добавлением товаров");
            bar.IsActive.Should().BeFalse();

            // подписи — как в складе (общие источники)
            ((string)bar.UnitButton("weight").Content!).Should().Be(ProductListFilters.SaleUnitText("weight"));
            ((string)bar.StockButton("out").Content!).Should().Be(ProductListFilters.StockText("out"));

            Click(bar.UnitButton("weight"));
            UiShot.Settle(4);
            bar.SaleUnit.Should().Be("weight");
            var addFound = quick.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "QuickAddFound");
            Click(addFound);
            quick.Entries.Select(e => e.Product.Id).Should().BeEquivalentTo(new[] { "w1", "w2" }, "добавлены только весовые");

            Click(bar.UnitButton("weight")); // повторное нажатие снимает фильтр
            bar.SaleUnit.Should().Be("all");
            Click(bar.StockButton("low"));
            UiShot.Settle(4);
            Click(quick.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "QuickAddFound"));
            quick.Entries.Select(e => e.Product.Id).Should().BeEquivalentTo(new[] { "w1", "w2", "p3" }, "«Заканчивается» — только товар ниже своего минимума");

            Click(bar.StockButton("low"));
            Click(bar.StockButton("out"));
            Click(bar.UnitButton("piece"));
            UiShot.Settle(4);
            Click(quick.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "QuickAddFound"));
            quick.Entries.Select(e => e.Product.Id).Should().Contain("p2", "штучный с нулевым остатком");
            quick.Entries.Should().HaveCount(4);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task AllPrintSettingsMode_HasTheSameFilters_ListShrinksToTheFound()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Seed();
        var window = new BarcodePrintSectionWindow(LabelsHubMode.Print) { SizeToContent = SizeToContent.Manual, Width = 1366, Height = 768 };
        window.Show();
        try
        {
            UiShot.Settle(8, 40);
            var view = window.Hub.PrintHost.View!;
            view.FoundCount.Should().Be(6);
            view.KindFilter.IsEffectivelyVisible.Should().BeTrue("во вкладке «Штрихкоды» фильтры стоят сверху, как в складе");
            Click(view.KindFilter.UnitButton("weight"));
            UiShot.Settle(6, 40);
            view.FoundCount.Should().Be(2);
            Click(view.KindFilter.StockButton("low"));
            UiShot.Settle(6, 40);
            view.FoundCount.Should().Be(0, "весовые, которые заканчиваются, в этом каталоге не заданы");
            view.KindFilter.Reset();
            Click(view.KindFilter.UnitButton("piece"));
            Click(view.KindFilter.StockButton("out"));
            UiShot.Settle(6, 40);
            view.FoundCount.Should().Be(1);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task ShelfPicker_HasTheSameFilters_AndFindsWithoutSearchText()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Seed();
        var window = new ShelfTagsWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1100, 720));
            UiShot.Settle(10, 40);
            var picker = window.Picker;
            picker.Found.Should().BeEmpty("пока ничего не выбрано");
            picker.KindFilter.IsEffectivelyVisible.Should().BeTrue();

            Click(picker.KindFilter.UnitButton("piecepackage"));
            UiShot.Settle(4);
            picker.Found.Select(p => p.Id).Should().Equal("k1");
            picker.AddAllButton.IsVisible.Should().BeTrue("найденное можно добавить целиком");

            picker.KindFilter.Reset();
            Click(picker.KindFilter.StockButton("out"));
            UiShot.Settle(4);
            picker.Found.Select(p => p.Id).Should().Equal("p2");

            picker.SearchBox.Text = "Вафли";
            UiShot.Settle(6, 40);
            picker.Found.Select(p => p.Id).Should().Equal(new[] { "p2" }, "поиск и фильтр работают вместе");
            picker.KindFilter.Reset();
            Click(picker.KindFilter.UnitButton("weight"));
            UiShot.Settle(6, 40);
            picker.Found.Should().BeEmpty("«Вафли» не весовые");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
