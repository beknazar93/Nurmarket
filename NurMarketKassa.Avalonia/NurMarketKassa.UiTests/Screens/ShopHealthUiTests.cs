using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04 (1.18.2, задача 8): «Проверка магазина» — кнопка в шапке склада, итог со ссылками, «Показать на складе» оставляет только найденные товары,
/// копия базы по кнопке; раскладка окна на 1920×1080, 1366×768, 1024×768 и сенсоре.</summary>
[Collection("UiScenarios")]
public sealed class ShopHealthUiTests : IDisposable
{
    private readonly List<CatalogProductTileVm> _saved;

    public ShopHealthUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        _saved = CatalogCacheService.Products.ToList();
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(Sample());
    }

    public void Dispose()
    {
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
        ModalShell.WorkingAreaForTests = null;
    }

    private static CatalogProductTileVm Tile(string id, string title, double price, double purchase, double stock, string category, string? barcode) =>
        new(id, title, price.ToString("0.00", CultureInfo.InvariantCulture) + " сом", false) { Unit = "шт", PurchasePrice = purchase, Quantity = stock, Category = category, Barcode = barcode };

    private static List<CatalogProductTileVm> Sample() =>
    [
        Tile("sh-1", "Молоко пастеризованное «Весёлый молочник» 3,2 % в плёнке, 1 литр", 0, 70, 20, "Молочные продукты", "4700000000011"),
        Tile("sh-2", "Хлеб", 40, 55, 30, "Хлеб", null),
        Tile("sh-3", "Вода 0,5", 25, 15, -4, "", "4700000000035"),
    ];

    private static ShopHealthInput Input() =>
        new(CatalogCacheService.Products.ToArray(), true, new Dictionary<string, ProductExpiryIndex.Mark>(), 3, 1, null, DateTime.Now);

    private static void Press(Window w, string name)
    {
        UiDrive.Find<Button>(w, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(6, 20);
    }

    private static async Task Loaded(ShopHealthWindow w)
    {
        for (var i = 0; i < 200 && w.Findings.Count == 0; i++)
        {
            UiShot.Settle(2, 20);
            await Task.Delay(10);
        }
        UiShot.Settle(6, 20);
    }

    [AvaloniaFact]
    public async Task Findings_are_listed_backup_runs_and_products_are_chosen()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var backups = 0;
        var window = new ShopHealthWindow(Input) { Backup = () => { backups++; return "копия.db"; } };
        try
        {
            using var _ = UiShot.Render(window);
            await Loaded(window);
            var text = string.Join("|", UiDrive.AllText(window));
            text.Should().Contain("Товары без цены — 1").And.Contain("Цена продажи ниже закупки — 1").And.Contain("Минусовые остатки — 1")
                .And.Contain("Не отправлено на сервер из-за ошибки — 1").And.Contain("Копий базы кассы на этом компьютере нет").And.Contain("Срочно: 3");
            backups.Should().Be(0, "само ничего не делается");

            Press(window, "HealthFix_backup");
            for (var i = 0; i < 100 && backups == 0; i++) { UiShot.Settle(2, 20); await Task.Delay(10); }
            await Loaded(window);
            backups.Should().Be(1);
            UiDrive.Find<TextBlock>(window, "HealthNotice").Text.Should().Contain("копия.db");

            Press(window, "HealthFix_no_price");
            window.Chosen!.ProductIds.Should().Equal("sh-1");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(1024, 600, UiTheme.Touch, AppLanguage.Kyrgyz)]
    [InlineData(1366, 768, UiTheme.Light, AppLanguage.Russian)]
    public async Task Warehouse_button_and_show_in_warehouse(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            UiShot.Settle(8, 30);
            var button = UiDrive.Find<Button>(window, "ShopHealthButton");
            button.IsEffectivelyVisible.Should().BeTrue();
            button.Bounds.Height.Should().BeGreaterThanOrEqualTo(40);
            var origin = button.TranslatePoint(default, window)!.Value;
            (origin.X + button.Bounds.Width).Should().BeLessThanOrEqualTo(window.Bounds.Width + 0.5);
            ServiceFormsFitUiTests.Save(window, $"new1204-health-button-{lang}-{theme}-{w}x{h}.png");

            window.OpenHealthFinding(ShopHealth.Check(Input()).First(f => f.Key == "negative"));
            UiShot.Settle(10, 30);
            var vm = window.DataContext!;
            var shown = (System.Collections.IEnumerable)vm.GetType().GetProperty("FilteredProducts", BindingFlags.Public | BindingFlags.Instance)!.GetValue(vm)!;
            shown.Cast<CatalogProductTileVm>().Select(p => p.Id).Should().Equal("sh-3");
            string.Join("|", UiDrive.AllText(window)).Should().Contain("—");
            ServiceFormsFitUiTests.Save(window, $"new1204-health-list-{lang}-{theme}-{w}x{h}.png");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    public static IEnumerable<object[]> Matrix() => NewWindowCheck.Matrix();

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Health_window_fits_and_nothing_overlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => new ShopHealthWindow(Input), "health", theme, lang, new UiSize(w, h), after: window => Loaded((ShopHealthWindow)window));
    }
}
