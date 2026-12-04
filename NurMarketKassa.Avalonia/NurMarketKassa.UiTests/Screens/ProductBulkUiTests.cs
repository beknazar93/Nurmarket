using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04 (1.18.2, задача 5 «массовые действия над товарами склада»): «Действия ▾» у отмеченных товаров, окна категории, цены, архива и выгрузки —
/// ничего не меняется без подтверждения; раскладка на 1920×1080, 1366×768, 1024×768 и сенсоре. Сервер — подставной в памяти.</summary>
[Collection("UiScenarios")]
public sealed class ProductBulkUiTests : IDisposable
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;
    private readonly List<CatalogProductTileVm> _saved;
    private readonly Action<IReadOnlyList<string>> _refresh;
    private readonly List<CatalogProductTileVm> _products;

    public ProductBulkUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        _saved = CatalogCacheService.Products.ToList();
        _refresh = ProductBulk.Refresh;
        ProductBulk.Refresh = _ => { };
        _products =
        [
            Tile("ub-1", "Молоко пастеризованное «Весёлый молочник» 3,2 % в плёнке, 1 литр", 80, 70, 0, "Молочные продукты и яйца"),
            Tile("ub-2", "Хлеб", 40, 25, 12, "Хлеб и выпечка"),
            Tile("ub-3", "Вода 0,5", 25, 15, 0, ""),
        ];
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_products);
    }

    public void Dispose()
    {
        ProductBulk.Refresh = _refresh;
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
        ModalShell.WorkingAreaForTests = null;
    }

    private static CatalogProductTileVm Tile(string id, string title, double price, double purchase, double stock, string category) =>
        new(id, title, price.ToString("0.00", CultureInfo.InvariantCulture) + " сом", false) { Unit = "шт", PurchasePrice = purchase, Quantity = stock, Category = category };

    public class BulkApi : DispatchProxy
    {
        public List<string> Calls = [];
        public Dictionary<string, (double Price, double Stock)> Cards = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case nameof(ICatalogApiService.GetCategoryNamesAsync):
                    return Task.FromResult(new List<string> { "Напитки", "Хлеб и выпечка", "Товары для дома и хозяйства, бытовая химия" });
                case nameof(ICatalogApiService.CreateCategoryAsync):
                    Calls.Add("create " + args![0]);
                    return Task.CompletedTask;
                case nameof(ICatalogApiService.ProductsDetailAsync):
                    var card = Cards[(string)args![0]!];
                    var json = JsonSerializer.Serialize(new { price = card.Price, quantity = card.Stock });
                    return Task.FromResult<JsonElement?>(JsonDocument.Parse(json).RootElement.Clone());
                case nameof(ICatalogApiService.PatchProductFieldsAsync):
                    var fields = (IReadOnlyDictionary<string, object?>)args![1]!;
                    Calls.Add($"patch {args[0]} " + string.Join(";", fields.Select(f => f.Key + "=" + f.Value)));
                    return Task.FromResult(default(JsonElement));
                case nameof(ICatalogApiService.ArchiveProductAsync):
                    Calls.Add("archive " + args![0]);
                    return Task.CompletedTask;
                default:
                    throw new NotSupportedException(targetMethod.Name);
            }
        }
    }

    private (ProductBulkWindow Window, BulkApi Api) Create(ProductBulkWindow.Mode mode, bool archive = true)
    {
        var api = DispatchProxy.Create<ICatalogApiService, BulkApi>();
        var server = (BulkApi)(object)api;
        foreach (var p in _products)
            server.Cards[p.Id] = (p.PriceValue, p.Quantity);
        var window = new ProductBulkWindow(mode, _products, api: api) { ArchiveSupportedOverride = () => Task.FromResult(archive) };
        return (window, server);
    }

    private static Button Apply(Window w) => UiDrive.Find<Button>(w, "BulkApplyButton");

    private static void Press(Button b)
    {
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(4, 20);
    }

    private static RadioButton Radio(Window w, Func<RadioButton, bool> match) => w.GetVisualDescendants().OfType<RadioButton>().First(match);

    private static string TextOf(RadioButton r) => r.Content switch { TextBlock t => t.Text ?? "", string s => s, _ => "" };

    private static async Task Done(ProductBulkWindow w)
    {
        for (var i = 0; i < 100 && !w.Pending.IsCompleted; i++)
        {
            UiShot.Settle(2, 20);
            await Task.Delay(10);
        }
        await w.Pending;
        UiShot.Settle(4, 20);
    }

    [AvaloniaFact]
    public async Task Category_changes_only_after_confirmation_and_can_create_a_new_one()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (window, api) = Create(ProductBulkWindow.Mode.Category);
        var confirm = false;
        window.ConfirmOverride = _ => Task.FromResult(confirm);
        try
        {
            window.Show();
            UiShot.Settle(8, 20);
            Apply(window).IsEnabled.Should().BeFalse("категория не выбрана");
            var box = UiDrive.Find<TextBox>(window, "BulkCategoryBox");
            box.Text = "Заморозка";
            UiShot.Settle(4, 20);
            Radio(window, r => TextOf(r).Contains("Создать «Заморозка»")).IsChecked = true;
            Apply(window).IsEnabled.Should().BeTrue();
            box.Text = "Замороз";
            UiShot.Settle(4, 20);
            Apply(window).IsEnabled.Should().BeFalse("название изменили — прежний выбор «создать» не действует");
            Radio(window, r => TextOf(r).Contains("Создать «Замороз»")).IsChecked = true;

            Press(Apply(window));
            await Done(window);
            api.Calls.Should().BeEmpty("без подтверждения ничего не уходит");

            confirm = true;
            Press(Apply(window));
            await Done(window);
            api.Calls.Should().Equal("create Замороз", "patch ub-1 category_name=Замороз", "patch ub-2 category_name=Замороз", "patch ub-3 category_name=Замороз");
            window.DoneIds.Should().HaveCount(3);
            UiDrive.AllText(window).Should().Contain("Готово: 3");
            Apply(window).IsVisible.Should().BeFalse("второй раз тем же окном не выполняется");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Price_preview_keeps_below_cost_out_until_allowed()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (window, api) = Create(ProductBulkWindow.Mode.Price);
        string? asked = null;
        window.ConfirmOverride = q => { asked = q; return Task.FromResult(true); };
        try
        {
            window.Show();
            UiShot.Settle(8, 20);
            Apply(window).IsEnabled.Should().BeFalse("число не введено");
            Radio(window, r => TextOf(r) == "Снизить").IsChecked = true;
            UiDrive.Find<TextBox>(window, "BulkPriceBox").Text = "30";
            UiShot.Settle(4, 20);
            UiDrive.AllText(window).Should().Contain("80 → 56").And.Contain("ниже закупки").And.Contain("40 → 28").And.Contain("25 → 18");
            var below = UiDrive.Find<CheckBox>(window, "BulkBelowCheck");
            below.IsVisible.Should().BeTrue("80 → 56 при закупке 70");
            ShouldSay(window, "Будет изменено: 2 из 3");

            Press(Apply(window));
            await Done(window);
            asked.Should().Contain("2");
            api.Calls.Should().HaveCount(2).And.NotContain(c => c.StartsWith("patch ub-1"));
            api.Calls.Should().Contain("patch ub-2 price=28");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    private static void ShouldSay(Window w, string text) => UiDrive.AllText(w).Should().Contain(text);

    [AvaloniaFact]
    public async Task Archive_needs_server_support_and_confirmation_and_skips_stock()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (unsupported, none) = Create(ProductBulkWindow.Mode.Archive, archive: false);
        try
        {
            unsupported.Show();
            await Done(unsupported);
            Apply(unsupported).IsEnabled.Should().BeFalse();
            UiDrive.AllText(unsupported).Should().Contain("не поддерживает архив");
            none.Calls.Should().BeEmpty();
        }
        finally
        {
            unsupported.Close();
            UiShot.Pump();
        }

        var (window, api) = Create(ProductBulkWindow.Mode.Archive);
        var confirm = false;
        window.ConfirmOverride = _ => Task.FromResult(confirm);
        try
        {
            window.Show();
            await Done(window);
            ShouldSay(window, "Будет изменено: 2 из 3");
            Press(Apply(window));
            await Done(window);
            api.Calls.Should().BeEmpty();
            confirm = true;
            Press(Apply(window));
            await Done(window);
            api.Calls.Should().Equal("archive ub-1", "archive ub-3");
            UiDrive.AllText(window).Should().Contain("Хлеб — остаток 12");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Export_saves_the_chosen_category()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var path = Path.Combine(Path.GetTempPath(), "bulk-ui-" + Guid.NewGuid().ToString("N")[..8] + ".xlsx");
        var window = new ProductBulkWindow(ProductBulkWindow.Mode.Export, [], "Хлеб и выпечка");
        string? suggested = null;
        window.PickPathOverride = name => { suggested = name; return Task.FromResult<string?>(path); };
        try
        {
            window.Show();
            UiShot.Settle(8, 20);
            ShouldSay(window, "В файле будет товаров: 1");
            ShouldSay(window, "Все товары (3)");
            Press(Apply(window));
            await Done(window);
            suggested.Should().Contain("Хлеб и выпечка").And.EndWith(".xlsx");
            new FileInfo(path).Length.Should().BeGreaterThan(1000);
        }
        finally
        {
            window.Close();
            SuccessToast.CloseAll();
            UiShot.Pump();
            File.Delete(path);
        }
    }

    public static IEnumerable<object[]> BarCases() => NewWindowCheck.Matrix();

    [AvaloniaTheory]
    [MemberData(nameof(BarCases))]
    public async Task Warehouse_bar_has_actions_and_does_not_grow(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            UiShot.Settle(8, 30);
            var row = UiDrive.Find<Grid>(window, "ProductsFilterRow");
            var before = row.Bounds.Height;
            var picked = (HashSet<string>)typeof(WarehouseWindow).GetField("_printPicked", Flags)!.GetValue(window)!;
            picked.Add("ub-1");
            typeof(WarehouseWindow).GetMethod("UpdateBulkBar", Flags)!.Invoke(window, null);
            UiShot.Settle(8, 30);
            var actions = UiDrive.Find<Button>(window, "BulkActionsButton");
            actions.IsEffectivelyVisible.Should().BeTrue();
            var bar = UiDrive.Find<Border>(window, "BulkBar");
            var origin = actions.TranslatePoint(default, bar)!.Value;
            (origin.X + actions.Bounds.Width).Should().BeLessThanOrEqualTo(bar.Bounds.Width + 0.5);
            (origin.Y + actions.Bounds.Height).Should().BeLessThanOrEqualTo(bar.Bounds.Height + 0.5);
            actions.Bounds.Height.Should().BeGreaterThanOrEqualTo(40);
            row.Bounds.Height.Should().BeLessThanOrEqualTo(before + 24, $"панель отмеченных не отнимает строки списка ({w}x{h} {lang} {theme})");
            ((MenuFlyout)actions.Flyout!).Items.OfType<MenuItem>().Select(i => i.Header as string).Should()
                .Equal(ProductBulkWindow.CategoryText, ProductBulkWindow.PriceText, ProductBulkWindow.ExportText, ProductBulkWindow.ArchiveText);
            window.BuildRowMenu(_products[1]).Items.OfType<MenuItem>().Select(i => Avalonia.Automation.AutomationProperties.GetName(i) ?? "").Should().Contain(ProductBulkWindow.ExportText);
            ServiceFormsFitUiTests.Save(window, $"new1204-bulk-bar-{lang}-{theme}-{w}x{h}.png");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    public static IEnumerable<object[]> Matrix() =>
        from m in new[] { ProductBulkWindow.Mode.Category, ProductBulkWindow.Mode.Price, ProductBulkWindow.Mode.Archive, ProductBulkWindow.Mode.Export }
        from row in NewWindowCheck.Matrix()
        select new object[] { m, row[0], row[1], row[2], row[3] };

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Layout_FitsAndNothingOverlaps(ProductBulkWindow.Mode mode, int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => Create(mode).Window, "bulk-" + mode.ToString().ToLowerInvariant(), theme, lang, new UiSize(w, h), async x =>
        {
            var window = (ProductBulkWindow)x;
            UiShot.Settle(6, 20);
            if (mode == ProductBulkWindow.Mode.Price)
            {
                window.GetVisualDescendants().OfType<TextBox>().First(b => b.Name == "BulkPriceBox").Text = "30";
                window.GetVisualDescendants().OfType<RadioButton>().Where(r => r.GroupName == "bulk-price-direction").Last().IsChecked = true;
            }
            await Done(window);
        });
    }
}
