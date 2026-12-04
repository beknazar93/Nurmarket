using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04 (1.18.2, задача 2): «Склад → Списание» — кнопка акта из нескольких товаров, причина «Подарок», окно акта (скан, количество, итог,
/// одно проведение одним документом, черновик после закрытия), период в полном отчёте списаний; раскладка на 1920×1080, 1366×768, 1024×768 и сенсоре.
/// Сервер остатков и документов — подставной в памяти.</summary>
[Collection("UiScenarios")]
public sealed class WriteOffActUiTests : IDisposable
{
    private readonly ICatalogApiService? _catalog;
    private readonly IInventoryApiService? _inventory;
    private readonly List<CatalogProductTileVm> _saved;
    private readonly Inventory _inv = new();

    public WriteOffActUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        _catalog = PosApp.CatalogApi;
        _inventory = ProductActions.InventoryApi;
        _saved = CatalogCacheService.Products.ToList();
        WriteOffAct.Reset();
        WriteOffActWindow.ForgetDraft();
    }

    public void Dispose()
    {
        PosApp.CatalogApi = _catalog!;
        ProductActions.InventoryApi = _inventory;
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
        WriteOffAct.Reset();
        WriteOffActWindow.ForgetDraft();
    }

    public class Stocks : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == nameof(ICatalogApiService.ProductsDetailAsync)
                ? Task.FromResult<JsonElement?>(JsonDocument.Parse("{\"quantity\":50}").RootElement.Clone())
                : throw new NotSupportedException(targetMethod.Name);
    }

    private sealed class Inventory : IInventoryApiService
    {
        public readonly List<(string Note, IReadOnlyList<InventorySessionItem> Items)> Created = [];
        public int Applied;

        public Task<string?> CreateSessionAsync(string note, IReadOnlyList<InventorySessionItem> items, CancellationToken ct = default)
        {
            Created.Add((note, items.ToList()));
            return Task.FromResult<string?>("act" + Created.Count);
        }

        public Task ApplySessionAsync(string sessionId, bool allowNegative, CancellationToken ct = default)
        {
            Applied++;
            return Task.CompletedTask;
        }
    }

    private static CatalogProductTileVm Tile(string id, string title, string barcode) =>
        new(id, title, "100.00 сом", false) { Barcode = barcode, Unit = "шт", PurchasePrice = 40, Quantity = 50 };

    private static readonly CatalogProductTileVm Milk = Tile("act-milk", "Молоко пастеризованное «Весёлый молочник» 3,2 % в плёнке, 1 литр", "4600000990011");
    private static readonly CatalogProductTileVm Bread = Tile("act-bread", "Хлеб бородинский нарезанный в упаковке 400 г", "4600000990028");
    private static readonly CatalogProductTileVm Candy = Tile("act-candy", "Конфеты ассорти подарочные", "4600000990035");

    private async Task PrepareAsync()
    {
        await TestHost.WarmAsync();
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange([Milk, Bread, Candy]);
        PosApp.CatalogApi = DispatchProxy.Create<ICatalogApiService, Stocks>();
        ProductActions.InventoryApi = _inv;
    }

    private static List<TextBox> Quantities(Window w) => w.GetVisualDescendants().OfType<TextBox>().Where(b => Equals(b.Tag, "act-quantity")).ToList();

    private static void Scan(Window w, string code)
    {
        var search = UiDrive.Find<TextBox>(w, "ActSearchBox");
        search.Focus();
        search.Text = code;
        UiShot.Settle(4);
        w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        w.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        UiShot.Settle(6);
    }

    [AvaloniaFact]
    public async Task GiftReason_IsInTheList_AndGoesToTheServerInRussian()
    {
        await TestHost.WarmAsync();
        foreach (var (lang, word) in new[] { (AppLanguage.Russian, "Подарок"), (AppLanguage.Kyrgyz, "Белек"), (AppLanguage.Uzbek, "Sovg'a"), (AppLanguage.English, "Gift"), (AppLanguage.Turkish, "Hediye") })
        {
            UiShot.Setup(UiTheme.Light, lang);
            WarehouseViewModel.WriteOffReasons.Should().Contain(word);
            WarehouseViewModel.WriteOffReasonForServer(word).Should().Be("Подарок");
            WarehouseViewModel.WriteOffReasonForServer(WarehouseViewModel.WriteOffReasons[^1]).Should().Be("Другое", "«Другое» остаётся последней");
        }
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
    }

    [AvaloniaTheory]
    [InlineData(1366, 768, AppLanguage.Russian)]
    [InlineData(1024, 768, AppLanguage.Kyrgyz)]
    [InlineData(800, 600, AppLanguage.Uzbek)]
    public async Task WarehouseWriteOffTab_HasTheActButton(int w, int h, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            UiDrive.Find<TabControl>(window, "WarehouseTabs").SelectedItem = UiDrive.Find<TabItem>(window, "WriteOffTabItem");
            UiShot.Settle(10);
            var button = UiDrive.Find<Button>(window, "WriteOffActButton");
            button.IsEffectivelyVisible.Should().BeTrue();
            Avalonia.Automation.AutomationProperties.GetName(button).Should().Be(WriteOffActWindow.ButtonText);
            button.Bounds.Height.Should().BeGreaterThanOrEqualTo(44);
            FormFieldsOverlapUiTests.FindViolations(window, "writeoff-act-tab").Select(v => v.Key + " — " + v.Detail).Should().BeEmpty();
            TextClipChecker.Find(window, "writeoff-act-tab", "ru").Where(v => v.Key.Contains(WriteOffActWindow.ButtonText)).Should().BeEmpty();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task ScanSeveralProducts_PostOnceAsOneDocument_OnlyAfterConfirmation()
    {
        await PrepareAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = new WriteOffActWindow(Candy, 2);
        var confirm = false;
        var questions = new List<string>();
        window.ConfirmOverride = q =>
        {
            questions.Add(q);
            return Task.FromResult(confirm);
        };
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
            Quantities(window).Select(b => b.Text).Should().Equal("2");
            Scan(window, Milk.Barcode!);
            Scan(window, Milk.Barcode!); // второй скан того же — плюс один
            Scan(window, Bread.Barcode!);
            Quantities(window).Select(b => b.Text).Should().Equal("2", "2", "1");
            Quantities(window).Should().OnlyContain(b => b.Classes.Contains("digits"));
            UiDrive.AllText(window).Should().Contain("Товаров: 3 · всего 5 · по закупке 200,00 сом");

            // пустое количество — не проводим
            Quantities(window)[2].Text = "";
            var post = UiDrive.Find<Button>(window, "ActPostButton");
            UiDrive.Click(window, post);
            await window.Pending;
            questions.Should().BeEmpty();
            Quantities(window)[2].Text = "1,5";

            window.GetVisualDescendants().OfType<RadioButton>().Single(r => Equals(r.Content, "Подарок")).IsChecked = true;
            UiShot.Settle(4);
            UiDrive.Click(window, post);
            await window.Pending;
            questions.Should().ContainSingle().Which.Should().Contain("Подарок").And.Contain("3 товара"); // 2026-12-04: склонение исправлено
            _inv.Created.Should().BeEmpty("без подтверждения ничего не уходит");

            confirm = true;
            UiDrive.Click(window, post);
            await window.Pending;
            UiShot.Settle(6);
            _inv.Created.Should().ContainSingle();
            _inv.Applied.Should().Be(1);
            _inv.Created[0].Note.Should().Be("Списание: Подарок (5,5)");
            _inv.Created[0].Items.Select(i => (i.ProductId, i.QuantityFact)).Should().BeEquivalentTo(new[] { (Candy.Id, 48.0), (Milk.Id, 48.0), (Bread.Id, 48.5) });
            window.Posted.Should().BeTrue();
            window.PostedIds.Should().BeEquivalentTo(Candy.Id, Milk.Id, Bread.Id);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            SuccessToast.CloseAll();
        }
    }

    [AvaloniaFact]
    public async Task ClosingWithoutPosting_KeepsTheLines_AndRemoveDeletesOne()
    {
        await PrepareAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var first = new WriteOffActWindow();
        ServiceFormsFitUiTests.ShowLikeInApp(first, new UiSize(1366, 768));
        UiDrive.Find<Button>(first, "ActPostButton").IsEnabled.Should().BeFalse("пустой акт проводить нечего");
        Scan(first, Milk.Barcode!);
        Scan(first, Bread.Barcode!);
        Quantities(first)[1].Text = "3";
        first.Close();
        UiShot.Pump();

        var second = new WriteOffActWindow();
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(second, new UiSize(1366, 768));
            Quantities(second).Select(b => b.Text).Should().Equal("1", "3");
            UiDrive.Click(second, second.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Tag, "act-remove")));
            UiShot.Settle(4);
            Quantities(second).Select(b => b.Text).Should().Equal("3");
            _inv.Created.Should().BeEmpty();
        }
        finally
        {
            second.Close();
            UiShot.Pump();
        }
    }

    [Fact]
    public void HistoryPeriods()
    {
        var now = new DateTime(2026, 12, 4, 15, 0, 0);
        WriteOffHistoryWindow.InPeriod(new DateTime(2020, 1, 1), 0, now).Should().BeTrue();
        WriteOffHistoryWindow.InPeriod(new DateTime(2026, 12, 4, 0, 5, 0), 1, now).Should().BeTrue();
        WriteOffHistoryWindow.InPeriod(new DateTime(2026, 12, 3, 23, 0, 0), 1, now).Should().BeFalse();
        WriteOffHistoryWindow.InPeriod(new DateTime(2026, 11, 28, 8, 0, 0), 2, now).Should().BeTrue();
        WriteOffHistoryWindow.InPeriod(new DateTime(2026, 11, 27, 23, 0, 0), 2, now).Should().BeFalse();
        WriteOffHistoryWindow.InPeriod(new DateTime(2026, 12, 1), 3, now).Should().BeTrue();
        WriteOffHistoryWindow.InPeriod(new DateTime(2026, 11, 30, 23, 59, 0), 3, now).Should().BeFalse();
        WriteOffHistoryWindow.InPeriod(new DateTime(2026, 11, 30, 23, 59, 0), 4, now).Should().BeTrue();
        WriteOffHistoryWindow.InPeriod(new DateTime(2026, 10, 31), 4, now).Should().BeFalse();
    }

    [AvaloniaTheory]
    [InlineData(1366, 768, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1024, 768, UiTheme.Touch, AppLanguage.Kyrgyz)]
    [InlineData(1024, 768, UiTheme.Touch, AppLanguage.Uzbek)]
    public async Task HistoryWindow_TotalsFollowThePeriod(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        WriteOffHistoryStore.Append("act-hist", "Товар для периода", 2, "Подарок", "Айгуль", 25);
        var window = new WriteOffHistoryWindow();
        try
        {
            ServiceFormsFitUiTests.ApplyKassaScreenLimits(window, new UiSize(w, h));
            using var _ = UiShot.Render(window, new UiSize(w, h));
            var chips = window.GetVisualDescendants().OfType<RadioButton>().Where(r => Equals(r.Tag, "writeoff-period")).ToList();
            chips.Should().HaveCount(5);
            chips[0].IsChecked.Should().BeTrue("по умолчанию всё время, как было");
            var all = UiDrive.Find<TextBlock>(window, "TotalText").Text;
            chips[4].IsChecked = true; // прошлый месяц: сегодняшняя запись выпадает
            UiShot.Settle(6);
            UiDrive.Find<TextBlock>(window, "TotalText").Text.Should().NotBe(all);
            chips[1].IsChecked = true;
            UiShot.Settle(6);
            UiDrive.Find<TextBlock>(window, "SummaryText").Text.Should().NotBeNullOrWhiteSpace();
            ServiceFormsFitUiTests.Save(window, $"new1204-writeoff-history-{lang}-{theme}-{w}.png");
            FormFieldsOverlapUiTests.FindViolations(window, "writeoff-history").Select(v => v.Key + " — " + v.Detail).Should().BeEmpty();
            OverlapProbe.Find(window).Should().BeEmpty();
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
    public async Task ActWindow_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await PrepareAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() =>
        {
            WriteOffActWindow.ForgetDraft();
            return new WriteOffActWindow(Milk, 12.5);
        }, "writeoff-act", theme, lang, new UiSize(w, h), x =>
        {
            Scan(x, Bread.Barcode!);
            Scan(x, Candy.Barcode!);
            UiDrive.Find<TextBox>(x, "ActSearchBox").Text = "46000009900"; // подсказки поиска тоже на экране
            return Task.CompletedTask;
        });
    }
}
