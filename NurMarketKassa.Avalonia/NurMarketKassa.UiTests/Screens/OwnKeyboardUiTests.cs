using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-03 (владелец: «клавиатуру можно»): своя экранная клавиатура — по умолчанию выключена, раскладки ru/ky/en и цифры, набор в поле в фокусе без потери фокуса,
/// стирание и «Ввод» теми же событиями, что от физической клавиатуры, окно не активируется, место — не поверх поля.</summary>
[Collection("UiScenarios")]
public sealed class OwnKeyboardUiTests : IDisposable
{
    private readonly bool _saved = UserPreferences.Instance.OwnScreenKeyboard;

    public OwnKeyboardUiTests() => TestHost.Ensure();

    public void Dispose()
    {
        OwnKeyboard.Close();
        UserPreferences.Instance.OwnScreenKeyboard = _saved;
        UiShot.Pump();
    }

    [AvaloniaFact]
    public void Layouts_HaveKyrgyzLettersAndControlKeys_OnEveryPage()
    {
        string Keys(OwnKeyboardPage page) => string.Join("", OwnKeyboardLayout.Rows(page).SelectMany(r => r).Select(k => k.Key));
        Keys(OwnKeyboardPage.Kyrgyz).Should().Contain("ө").And.Contain("ү").And.Contain("ң").And.Contain("ё");
        Keys(OwnKeyboardPage.Russian).Should().Contain("й").And.Contain("ъ").And.Contain("ё").And.NotContain("ө");
        Keys(OwnKeyboardPage.English).Should().Contain("q").And.Contain("z").And.Contain("@");
        foreach (var page in Enum.GetValues<OwnKeyboardPage>())
        {
            var keys = Keys(page);
            keys.Should().Contain(OwnKeyboardLayout.Back, page.ToString()).And.Contain(OwnKeyboardLayout.Enter).And.Contain(OwnKeyboardLayout.Hide);
        }
        foreach (var digit in "0123456789")
            Keys(OwnKeyboardPage.Digits).Should().Contain(digit.ToString());
    }

    [AvaloniaTheory]
    [InlineData(100, 300, 100, 300)]   // выше клавиатуры — на месте
    [InlineData(300, 300, 168, 300)]   // нижний край под клавиатурой — поднимается
    [InlineData(40, 700, 0, 468)]      // выше свободной полосы — ужимается до неё
    public void FitAbove_KeepsTheDialogAboveTheKeyboard(int top, int height, int expectedTop, int expectedHeight)
    {
        var (y, h) = OwnKeyboardLayout.FitAbove(top, height, areaTop: 0, keyboardTop: 468);
        (y, h).Should().Be((expectedTop, expectedHeight));
        (y + h).Should().BeLessThanOrEqualTo(468);
    }

    [AvaloniaFact]
    public void Setting_IsOffByDefault() => new UserPreferences().OwnScreenKeyboard.Should().BeFalse();

    [AvaloniaFact]
    public async Task Typing_GoesIntoTheFocusedField_FocusStays_NumericFieldGetsDigits()
    {
        await TestHost.WarmAsync();
        UiRobot.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.Instance.OwnScreenKeyboard = true;
        var name = new TextBox { Width = 300 };
        var qty = new TextBox { Width = 300 };
        qty.Classes.Add(NumericFocus.FieldClass);
        var enters = 0;
        name.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (e.Key == Key.Enter) enters++; }, RoutingStrategies.Tunnel);
        var window = new Window { Width = 800, Height = 600, Content = new StackPanel { Children = { name, qty } } };
        window.Show();
        try
        {
            window.Activate();
            name.Focus();
            UiShot.Pump();
            OwnKeyboard.Show(name);
            UiShot.Pump();
            OwnKeyboard.IsShown.Should().BeTrue();
            var keyboard = OwnKeyboard.KeyboardWindow!;
            keyboard.ShowActivated.Should().BeFalse("клавиатура не забирает фокус");
            keyboard.Topmost.Should().BeTrue();
            name.IsFocused.Should().BeTrue();
            var view = keyboard.View;
            view.CurrentPage.Should().Be(OwnKeyboardPage.Russian);

            view.Tap(OwnKeyboardLayout.Shift);
            view.Tap("с");
            view.Tap("а");
            view.Tap("х");
            view.Tap("х");
            view.Tap(OwnKeyboardLayout.Back);
            view.Tap(OwnKeyboardLayout.Space);
            view.Tap(OwnKeyboardLayout.Language);
            view.CurrentPage.Should().Be(OwnKeyboardPage.Kyrgyz);
            view.Tap("ө");
            view.Tap(OwnKeyboardLayout.Left);
            view.Tap("ң");
            UiShot.Pump();
            name.Text.Should().Be("Сах ңө", "Shift действует на одну букву, стирание и стрелка работают");
            view.Tap(OwnKeyboardLayout.Enter);
            enters.Should().Be(1, "«Ввод» — то же нажатие Enter");
            name.IsFocused.Should().BeTrue("фокус остаётся в поле");

            // настоящее касание по клавише в окне клавиатуры
            UiShot.Settle(2, 20);
            var cap = view.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text == "ү");
            var point = cap.TranslatePoint(new Point(cap.Bounds.Width / 2, cap.Bounds.Height / 2), keyboard)!.Value;
            keyboard.MouseDown(point, MouseButton.Left);
            keyboard.MouseUp(point, MouseButton.Left);
            UiShot.Pump();
            name.Text.Should().Contain("ү");

            qty.Focus();
            UiShot.Pump();
            OwnKeyboard.Target.Should().BeSameAs(qty, "клавиатура идёт за фокусом");
            view.CurrentPage.Should().Be(OwnKeyboardPage.Digits);
            view.Tap("4");
            view.Tap("2");
            UiShot.Pump();
            qty.Text.Should().Be("42");

            view.Tap(OwnKeyboardLayout.Hide);
            UiShot.Pump();
            OwnKeyboard.IsShown.Should().BeFalse();
            OwnKeyboard.Show(name);
            UiShot.Pump();
            OwnKeyboard.KeyboardWindow.Should().BeSameAs(keyboard, "окно не создаётся заново");
            view.CurrentPage.Should().Be(OwnKeyboardPage.Kyrgyz, "буквенное поле — снова выбранный язык");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
