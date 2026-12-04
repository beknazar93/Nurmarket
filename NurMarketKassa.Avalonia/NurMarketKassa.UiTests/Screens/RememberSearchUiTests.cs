using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels.Main;
using Xunit;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-03 (просьба владельца «Запомнить последний поиск»): включено — название остаётся в поиске после добавления товара и после закрытия кассы,
/// выделено целиком; скан (быстрый и медленный) не дописывается к нему и не становится запросом; выключено — как раньше.</summary>
[Collection("UiScenarios")]
public sealed class RememberSearchUiTests
{
    private const string BreadCode = "4600000000001";

    private static NurMarketKassa.Ui.Shared.IAppSession Session => TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>();

    public RememberSearchUiTests() => TestHost.Ensure();

    private static void PressEnter(Window w)
    {
        w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        w.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
    }

    /// <summary>Цифры «сканера» как с настоящей клавиатуры: нажатие и, если окно его не забрало, символ в поле. Пауза между знаками — по «часам нажатий».</summary>
    private static void ScanDigits(Window w, string code, VirtualKeyClock clock, int gapMs)
    {
        clock.Pause(400); // перед сканом человек ничего не набирал
        foreach (var ch in code)
        {
            clock.Tick(gapMs);
            var key = PhysicalKey.Digit0 + (ch - '0');
            w.KeyPressQwerty(key, RawInputModifiers.None);
            w.KeyTextInput(ch.ToString());
            w.KeyReleaseQwerty(key, RawInputModifiers.None);
        }
        clock.Tick(gapMs);
        PressEnter(w);
        UiShot.Settle(6, 30);
    }

    private static bool AllSelected(TextBox box) =>
        !string.IsNullOrEmpty(box.Text) && Math.Abs(box.SelectionEnd - box.SelectionStart) == box.Text.Length;

    [AvaloniaFact]
    public async Task Remember_KeepsTheQuery_AndScansNeverReplaceOrExtendIt_OffClearsAsBefore()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var prefs = UserPreferences.Instance;
        var saved = prefs.RememberLastSearch;
        var savedShift = PosApp.ActiveShiftId;
        PosApp.ActiveShiftId = Session.ActiveShiftId = savedShift is { Length: > 0 } open ? open : Guid.NewGuid().ToString();
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        using var guard = UiRobot.Guard();
        using var clock = new VirtualKeyClock();
        var closed = false;
        try
        {
            using var shown = UiShot.Render(main, UiSize.Large);
            main.Activate();
            UiShot.Settle(10, 40);
            var vm = (MainWindowViewModel)main.DataContext!;
            TestHost.Services.GetRequiredService<ICartService>().ResetForNewReceipt();
            vm.Basket.ClearTrainingReceipt();
            vm.Catalog.SearchText = "";
            UiShot.Settle(4, 30);
            var search = main.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "ProductSearchBox");
            double Quantity() => vm.Basket.Lines.Sum(l => (double)l.Quantity);
            // корзина одна на весь прогон, и скан ловят также ещё не освобождённые окна прежних тестов — сверяем, что товар добавился, а не точное количество
            var added = 0d;
            bool Added() { var now = Quantity(); if (now <= added) return false; added = now; return true; }
            string State() => $"поле «{search.Text}», выделено {search.SelectionStart}..{search.SelectionEnd}, строк {vm.Basket.Lines.Count}, количество {Quantity()}";

            void TypeNameAndEnter()
            {
                clock.Pause(400);
                UiDrive.Type(main, search, "Хлеб");
                UiRobot.WaitFor(() => vm.Catalog.Products.Count == 1 && vm.Catalog.IsSearchActive, 4000).Should().BeTrue("по «Хлеб» один товар");
                clock.Pause(400);
                PressEnter(main);
            }

            // Выключено (по умолчанию) — после добавления поле очищается, как раньше.
            prefs.RememberLastSearch = false;
            TypeNameAndEnter();
            UiRobot.WaitFor(Added).Should().BeTrue(State());
            UiRobot.WaitFor(() => string.IsNullOrEmpty(search.Text), 3000).Should().BeTrue("выключено — как раньше; " + State());

            // Включено — название остаётся и выделено целиком.
            prefs.RememberLastSearch = true;
            TypeNameAndEnter();
            UiRobot.WaitFor(Added).Should().BeTrue(State());
            UiShot.Settle(6, 30);
            search.Text.Should().Be("Хлеб");
            UiRobot.WaitFor(() => !search.IsFocused || AllSelected(search), 3000).Should().BeTrue("оставленный запрос выделен; " + State());

            // Быстрый скан с курсором в поиске: товар в чек, в поле — прежнее название.
            search.Focus();
            UiShot.Settle(4, 30);
            AllSelected(search).Should().BeTrue("при возврате в поле текст выделен; " + State());
            ScanDigits(main, BreadCode, clock, 8);
            UiRobot.WaitFor(Added).Should().BeTrue("скан добавил товар; " + State());
            search.Text.Should().Be("Хлеб", "скан не дописался и не заменил запрос");

            // Курсор в конце поля (кассир щёлкнул в конец) и быстрый скан — всё равно прежнее название.
            search.Focus();
            UiShot.Settle(4, 30);
            search.SelectionStart = search.SelectionEnd = search.CaretIndex = 4;
            ScanDigits(main, BreadCode, clock, 8);
            UiRobot.WaitFor(Added).Should().BeTrue(State());
            search.Text.Should().Be("Хлеб");

            // Медленный сканер (окно не распознаёт его как скан): код заменил выделенное название, Enter — товар в чек, название вернулось.
            search.Focus();
            UiShot.Settle(4, 30);
            ScanDigits(main, BreadCode, clock, 120);
            UiRobot.WaitFor(Added).Should().BeTrue("медленный скан тоже добавил товар; " + State());
            search.Text.Should().Be("Хлеб", "штрихкод запросом поиска не сохранился");

            // Щелчок мышью по полю — выделяет всё: новый набор заменяет старый запрос.
            main.Focus();
            UiShot.Settle(3, 20);
            UiDrive.Click(main, search);
            UiShot.Settle(6, 30);
            AllSelected(search).Should().BeTrue("после щелчка текст выделен; " + State());
            main.KeyTextInput("Мол");
            UiShot.Settle(3, 20);
            search.Text.Should().Be("Мол");

            // Esc стирает, как и раньше.
            main.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            main.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            UiShot.Settle(3, 20);
            (search.Text ?? "").Should().BeEmpty();

            // После закрытия кассы запрос сохранён в её состоянии и восстановится при запуске.
            TypeNameAndEnter();
            UiRobot.WaitFor(Added).Should().BeTrue(State());
            UiShot.Settle(6, 30);
            vm.Basket.ClearTrainingReceipt();
            TestHost.Services.GetRequiredService<ICartService>().ResetForNewReceipt();
            // настоящее закрытие окна кассы: оно и записывает состояние
            UiRobot.CloseTill(main);
            closed = true;
            using var stateService = new ApplicationStateService();
            var state = stateService.Load();
            state.Catalog.SearchText.Should().Be("Хлеб");
            vm.Catalog.SearchText = "";
            vm.Catalog.RestoreState(state.Catalog);
            vm.Catalog.SearchText.Should().Be("Хлеб");
        }
        finally
        {
            prefs.RememberLastSearch = saved;
            if (main.DataContext is MainWindowViewModel model)
            {
                model.Catalog.SearchText = "";
                model.Basket.ClearTrainingReceipt();
            }
            TestHost.Services.GetRequiredService<ICartService>().ResetForNewReceipt();
            PosApp.ActiveShiftId = Session.ActiveShiftId = savedShift;
            if (!closed)
                UiRobot.CloseTill(main);
        }
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Turkish)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task SettingsCard_IsOffByDefault_SavesTheChoice_AndFitsNarrowColumn(AppLanguage language)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, language);
        var prefs = UserPreferences.Instance;
        var saved = prefs.RememberLastSearch;
        new UserPreferences().RememberLastSearch.Should().BeFalse("по умолчанию выключено");
        prefs.RememberLastSearch = false;
        var card = new RememberSearchSettingsCard();
        var window = new Window { Content = card, Width = 560, Height = 420 };
        try
        {
            using var shot = UiShot.Render(window, new UiSize(560, 420));
            card.Toggle.IsChecked.Should().BeFalse();
            TextClipChecker.Find(window, "remember-search", language.ToString()).Should().BeEmpty();
            card.Toggle.IsChecked = true;
            UiShot.Pump();
            prefs.RememberLastSearch.Should().BeTrue();
        }
        finally
        {
            prefs.RememberLastSearch = saved;
            prefs.SaveToDisk();
            window.Close();
            UiShot.Pump();
        }
    }
}
