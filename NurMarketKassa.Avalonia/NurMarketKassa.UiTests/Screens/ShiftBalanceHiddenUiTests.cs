using System.Reflection;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels.Main;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-29 (владелец: «Убери сумму кассы! Сумма кассы должна быть видна только в отчётах Z и X»): в окне кассира — ни в шапке, ни в строке состояния,
/// ни в меню ☰ (оба вида) нет строки «Касса: N сом» / «В кассе N сом», на всех пяти языках, при открытой и при закрытой смене. Сама сумма по-прежнему считается
/// (CurrentDrawerCash — для защиты изъятия, закрытия смены, Z/X-отчётов) — проверяется отдельно.</summary>
[Collection("UiScenarios")]
public sealed class ShiftBalanceHiddenUiTests : IDisposable
{
    private readonly string? _savedMenuStyle = UserPreferences.Instance.KassaMenuStyle;
    private readonly string? _savedShift = NurMarketKassa.PosApp.ActiveShiftId;

    // «Касса: 1 234,50 сом», «Till: 0,00 сом», «Kasa: …», «Kassa: …» и «В кассе 1 234,50 сом», «Кассада …», «In the till …», «Kasada …», «Kassada …»
    private static readonly Regex TillAmount = new(
        @"(?i)((касса|till|kasa|kassa)\s*:\s*\S*\d|(в кассе|кассада|in the till|kasada|kassada)\s+\S*\d)",
        RegexOptions.CultureInvariant);

    public ShiftBalanceHiddenUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        UserPreferences.Instance.KassaMenuStyle = _savedMenuStyle;
        SetShift(_savedShift);
    }

    private static void SetShift(string? id)
    {
        NurMarketKassa.PosApp.ActiveShiftId = id;
        TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>().ActiveShiftId = id;
    }

    private static List<string> VisibleTexts(Control root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text))
            .Select(t => t.Text!.Trim()).ToList();

    private static void Call(MainWindow main, string method) =>
        typeof(MainWindow).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(main, null);

    private static void SetBalance(MainWindow main, decimal? value) =>
        typeof(MainWindow).GetField("_shiftCashBalance", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(main, value);

    private static decimal? DrawerCash(MainWindow main) =>
        (decimal?)typeof(MainWindow).GetProperty("CurrentDrawerCash", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(main);

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian, KassaMenuStyles.Old, true)]
    [InlineData(AppLanguage.Russian, KassaMenuStyles.New, true)]
    [InlineData(AppLanguage.Kyrgyz, KassaMenuStyles.New, true)]
    [InlineData(AppLanguage.English, KassaMenuStyles.Old, true)]
    [InlineData(AppLanguage.Turkish, KassaMenuStyles.New, true)]
    [InlineData(AppLanguage.Uzbek, KassaMenuStyles.Old, true)]
    [InlineData(AppLanguage.Russian, KassaMenuStyles.Old, false)]
    [InlineData(AppLanguage.Russian, KassaMenuStyles.New, false)]
    [InlineData(AppLanguage.English, KassaMenuStyles.New, false)]
    public async Task Kassa_HasNoTillAmountString_HeaderStatusBarAndMenu(AppLanguage language, string menuStyle, bool shiftOpen)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, language);
        var api = TestHost.Services.GetRequiredService<NurMarketApiClient>();
        await api.LoginAsync("cashier@test.kg", "12345678");
        SetShift(shiftOpen ? Guid.NewGuid().ToString() : null);
        UserPreferences.Instance.KassaMenuStyle = menuStyle == KassaMenuStyles.Old ? null : menuStyle;
        KassaMenuStyles.RaiseChanged();

        var main = TestHost.Services.GetRequiredService<MainWindow>();
        UiRobot.Reset(main);
        using var guard = UiRobot.Guard();
        try
        {
            using (UiShot.Render(main, UiSize.Large)) { }
            main.Activate();
            UiShot.Settle(10, 40);

            // Остаток в ящике известен кассе (как после продаж и закрытия прошлой смены) — но показывать его негде. Пересчёт шапки — тот же код, что после каждой продажи.
            SetBalance(main, 1234.5m);
            Call(main, "UpdateShiftBalanceUi");
            // Сам расчёт жив: защита изъятия, закрытие смены и Z/X-отчёты берут сумму из того же места (проверяем сразу, пока фоновые обновления не вмешались).
            DrawerCash(main).Should().Be(1234.5m, "сумма в ящике по-прежнему считается (смена открыта: " + shiftOpen + ") — только не показывается");
            UiShot.Settle(6, 40);

            var vm = (MainWindowViewModel)main.DataContext!;
            vm.Toolbar.ToggleSideMenuCommand.Execute(null);
            UiShot.Settle(10, 40);

            var texts = VisibleTexts(main);
            texts.Count.Should().BeGreaterThan(10, "окно кассы и меню построены — тексты собраны (иначе проверка ниже ничего не проверяла бы)");
            texts.Should().NotContain(t => TillAmount.IsMatch(t), $"сумма кассы не показывается в окне кассира ({language}, меню «{menuStyle}», смена открыта: {shiftOpen}); тексты: {string.Join(" | ", texts.Where(t => t.Any(char.IsDigit)))}");
            texts.Should().NotContain(t => t.Contains("1 234") || t.Contains("1234") || t.Contains("1 234") || t.Contains("1 234"), "число остатка 1234,50 нигде в окне не выведено");

            var menu = main.GetVisualDescendants().OfType<SideMenuView>().Single();
            menu.FindControl<TextBlock>("NewBalanceText").Should().BeNull("крупной суммы «В кассе» в новом меню нет");
            menu.FindControl<TextBlock>("NewInTillCaption").Should().BeNull("подписи «В кассе» в новом меню нет");

            vm.CloseSideMenu();
            UiShot.Settle(4, 30);
        }
        finally
        {
            SetBalance(main, null);
            UiRobot.CloseAll();
            UiRobot.Main = null;
            main.Hide(); // окно кассы не закрываем: после Close тестовый хост Headless зависает (см. SpeedBudgetUiTests)
            UiShot.Pump();
        }
    }

    /// <summary>Сам «детектор» ловит прежние строки шапки и меню на всех языках и не трогает обычные подписи.</summary>
    [Theory]
    [InlineData("Касса: 1 234,50 сом", true)]
    [InlineData("Касса: 0,00 сом", true)]
    [InlineData("Касса: 500 сом (смена закрыта)", true)]
    [InlineData("Till: 12,00 сом", true)]
    [InlineData("Kasa: 12,00 сом", true)]
    [InlineData("Kassa: 12,00 so'm", true)]
    [InlineData("В кассе 347 581,85 сом", true)]
    [InlineData("Кассада 10,00 сом", true)]
    [InlineData("In the till 10.00 som", true)]
    [InlineData("Смена открыта", false)]
    [InlineData("Касса: скрыто", false)]
    [InlineData("Основная касса", false)]
    [InlineData("Итого 1 234,50 сом", false)]
    public void TillAmountDetector_Works(string text, bool expected) => TillAmount.IsMatch(text).Should().Be(expected);

    /// <summary>Строка состояния (MainStatusBarView) и меню берут текст из моделей: свойства суммы кассы там больше нет (привязки скомпилировались бы с ошибкой, если бы остались).</summary>
    [Fact]
    public void ViewModels_HaveNoShiftBalanceText()
    {
        typeof(MainStatusViewModel).GetProperty("ShiftBalanceText").Should().BeNull("свойство суммы кассы удалено из модели строки состояния");
        typeof(MainStatusViewModel).GetMethod("SetShiftBalance").Should().BeNull();
        typeof(SideMenuViewModel).GetProperty("ShiftBalanceText").Should().BeNull("свойство суммы кассы удалено из модели меню");
    }
}
