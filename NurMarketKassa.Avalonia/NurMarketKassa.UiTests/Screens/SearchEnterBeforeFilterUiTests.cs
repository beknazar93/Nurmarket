using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels.Main;
using Xunit;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-03 (живая проверка 1.18.2): «цена-б» и Enter раньше паузы фильтра (220 мс) — товар не добавлялся, курсор уходил на плитку прежнего списка, второй Enter
/// открывал «Оплату покупки». Enter применяет набранный поиск сразу.</summary>
[Collection("UiScenarios")]
public sealed class SearchEnterBeforeFilterUiTests
{
    private static NurMarketKassa.Ui.Shared.IAppSession Session => TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>();

    public SearchEnterBeforeFilterUiTests() => TestHost.Ensure();

    private static void PressEnter(Window w)
    {
        w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        w.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
    }

    private static CatalogProductTileVm Tile(string id, string title, string barcode)
    {
        var tile = new CatalogProductTileVm(id, title, "50.00 сом", false) { Barcode = barcode, Unit = "шт", Quantity = 100 };
        ProductUnitNormalizer.ApplyToTile(tile);
        return tile;
    }

    [AvaloniaFact]
    public async Task EnterBeforeTheFilterIsApplied_AddsTheTypedProduct_KeepsTheSearchFocused_AndNeverOpensPayment()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var prefs = UserPreferences.Instance;
        var savedRemember = prefs.RememberLastSearch;
        var savedSell = prefs.SellWithoutStock;
        var savedShift = PosApp.ActiveShiftId;
        var savedProducts = CatalogCacheService.Products.ToList();
        PosApp.ActiveShiftId = Session.ActiveShiftId = savedShift is { Length: > 0 } open ? open : Guid.NewGuid().ToString();
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        var payments = 0;
        UiRobot.WhenOpened<CheckoutDialog>(d => { payments++; d.Close(); });
        using var guard = UiRobot.Guard();
        using var clock = new VirtualKeyClock();
        try
        {
            prefs.RememberLastSearch = false;
            // 2026-12-27: с 1.18.15 продажа в минус по умолчанию выключена (1e9c0e32), а плитки теста есть только в списке экрана, не в кэше каталога — остаток для кассы 0,
            // и Enter честно открывал «Товара нет в наличии». Проверяется Enter в поиске, не остаток: продажа без остатка на время теста включена.
            prefs.SellWithoutStock = true;
            using var shown = UiShot.Render(main, UiSize.Large);
            main.Activate();
            UiShot.Settle(10, 40);
            var vm = (MainWindowViewModel)main.DataContext!;
            TestHost.Services.GetRequiredService<ICartService>().ResetForNewReceipt();
            vm.Basket.ClearTrainingReceipt();
            // список кассы — ровно этот (фоновая синхронизация окна уже закончилась)
            typeof(CatalogPanelViewModel).GetMethod("PublishProducts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(vm.Catalog, [savedProducts.Append(Tile("enter-a", "Тест цена-а", "4609999000011")).Append(Tile("enter-b", "Тест цена-б", "4609999000028")).ToList(), false]);
            var search = main.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "ProductSearchBox");
            string Lines() => string.Join(" | ", vm.Basket.Lines.Select(l => $"{l.Title} × {l.Quantity}"));
            string State() => $"поле «{search.Text}», фокус в поиске: {search.IsFocused}, плиток {vm.Catalog.Products.Count}, чек: {Lines()}";
            bool InReceipt(string name) => vm.Basket.Lines.Any(l => l.Title.Contains(name, StringComparison.OrdinalIgnoreCase));

            void ShowAll()
            {
                vm.Catalog.SearchText = "";
                UiRobot.WaitFor(() => vm.Catalog.Products.Count >= 3, 4000).Should().BeTrue("без поиска — весь список; " + State());
            }

            // Набрать и нажать Enter сразу: между ними очередь интерфейса не крутится дольше паузы фильтра.
            void TypeAndEnterAtOnce(string text)
            {
                clock.Pause(400);
                search.Focus();
                UiShot.Pump();
                search.SelectAll();
                main.KeyTextInput(text);
                clock.Tick(100);
                PressEnter(main);
            }

            void RepeatEnter()
            {
                clock.Tick(100);
                PressEnter(main);
                UiShot.Settle(12, 40);
            }

            void Clear()
            {
                UiShot.Settle(6, 30);
                vm.Basket.ClearTrainingReceipt();
                TestHost.Services.GetRequiredService<ICartService>().ResetForNewReceipt();
                UiShot.Settle(3, 20);
            }

            // 1. На экране весь каталог, набран один товар, Enter раньше фильтра.
            ShowAll();
            TypeAndEnterAtOnce("цена-б");
            UiRobot.WaitFor(() => InReceipt("цена-б"), 4000).Should().BeTrue("товар добавлен тем же Enter; " + State());
            UiShot.Settle(10, 40);
            search.IsFocused.Should().BeTrue("курсор остался в поиске; " + State());
            (search.Text ?? "").Should().BeEmpty("как после паузы — поиск очищен");
            RepeatEnter();
            payments.Should().Be(0, "быстрый повтор Enter не открывает оплату; " + State());
            Clear();

            // 2. На экране один ДРУГОЙ товар (прежний запрос) — в чек идёт набранный, а не он.
            ShowAll();
            vm.Catalog.SearchText = "цена-а";
            UiRobot.WaitFor(() => vm.Catalog.Products.Count == 1, 4000).Should().BeTrue(State());
            TypeAndEnterAtOnce("цена-б");
            UiRobot.WaitFor(() => InReceipt("цена-б"), 4000).Should().BeTrue("добавлен набранный товар; " + State());
            InReceipt("цена-а").Should().BeFalse("товар прежнего запроса не добавляется; " + State());
            Clear();

            // 3. Подходят несколько: непоказанный список курсор не забирает, быстрый повтор Enter оплату не открывает.
            ShowAll();
            vm.Basket.Lines.Count.Should().Be(0);
            // в чеке уже что-то есть — только тогда Enter вне поиска означает «Оплата»
            TypeAndEnterAtOnce("цена-а");
            UiRobot.WaitFor(() => InReceipt("цена-а"), 4000).Should().BeTrue(State());
            UiShot.Settle(6, 30);
            ShowAll();
            TypeAndEnterAtOnce("тест цена");
            UiShot.Pump();
            vm.Catalog.Products.Count.Should().Be(2, "отбор применён самим Enter; " + State());
            search.IsFocused.Should().BeTrue("список ещё не видели — курсор в поиске; " + State());
            RepeatEnter();
            payments.Should().Be(0, "быстрый повтор Enter не открывает оплату; " + State());
            Clear();

            // 4. После паузы — как раньше: несколько товаров, Enter ставит рамку на первый.
            ShowAll();
            TypeNameAndWait("тест цена", 2);
            PressEnter(main);
            UiShot.Settle(4, 30);
            search.IsFocused.Should().BeFalse("после паузы рамка встаёт на первый товар, как раньше; " + State());

            void TypeNameAndWait(string text, int count)
            {
                clock.Pause(400);
                UiDrive.Type(main, search, text);
                UiRobot.WaitFor(() => vm.Catalog.Products.Count == count, 4000).Should().BeTrue(State());
                clock.Pause(400);
            }
        }
        finally
        {
            prefs.RememberLastSearch = savedRemember;
            prefs.SellWithoutStock = savedSell;
            if (main.DataContext is MainWindowViewModel model)
            {
                model.Catalog.SearchText = "";
                model.Basket.ClearTrainingReceipt();
            }
            TestHost.Services.GetRequiredService<ICartService>().ResetForNewReceipt();
            PosApp.ActiveShiftId = Session.ActiveShiftId = savedShift;
            UiRobot.CloseTill(main);
        }
    }
}
