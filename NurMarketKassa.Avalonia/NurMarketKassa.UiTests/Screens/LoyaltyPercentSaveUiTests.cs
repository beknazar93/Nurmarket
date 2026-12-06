using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04: процент бонусов, введённый в «Настройки → Операции», сохраняется там же (уход с поля) с проверкой значения —
/// раньше его писала только «Сохранить» вкладки «Печать», и он молча терялся. Не менявшееся поле ничего не переписывает.</summary>
[Collection("UiScenarios")]
public sealed class LoyaltyPercentSaveUiTests : IDisposable
{
    private readonly double _percent = UserPreferences.Instance.LoyaltyEarnPercent;

    public LoyaltyPercentSaveUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        UserPreferences.Instance.LoyaltyEarnPercent = _percent;
        UserPreferences.Instance.SaveToDisk();
    }

    [AvaloniaFact]
    public async Task Percent_is_saved_when_the_field_is_left_and_bad_values_are_refused()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var prefs = UserPreferences.Instance;
        prefs.LoyaltyEarnPercent = 5;
        var settings = TestHost.Services.GetRequiredService<PosSettingsWindow>();
        var sent = new List<double>();
        Func<double, Task> send = p => { sent.Add(p); return Task.CompletedTask; }; // на сервер ничего не уходит
        typeof(PosSettingsWindow).GetProperty("SendLoyaltyPercent", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(settings, send);
        var view = (OperationsSettingsView)typeof(PosSettingsWindow)
            .GetField("_operationsView", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(settings)!;
        var box = view.LoyaltyEarnPercentBox;
        void Leave()
        {
            box.RaiseEvent(new RoutedEventArgs(InputElement.LostFocusEvent));
            UiShot.Pump();
        }

        box.Text.Should().Be("5");

        // не меняли — значение, пришедшее с сервера пока окно открыто, не переписывается
        prefs.LoyaltyEarnPercent = 9;
        Leave();
        prefs.LoyaltyEarnPercent.Should().Be(9);

        box.Text = "7,5";
        Leave();
        prefs.LoyaltyEarnPercent.Should().Be(7.5);
        box.Text.Should().Be("7,5"); // 2026-12-05: числа на экране — с запятой (MoneyText)
        view.LoyaltyEarnPercentStatus.IsVisible.Should().BeTrue();

        foreach (var bad in new[] { "abc", "150", "-1", "" })
        {
            box.Text = bad;
            Leave();
            prefs.LoyaltyEarnPercent.Should().Be(7.5, "«{0}» не сохраняется и не обнуляет", bad);
            box.Text.Should().Be("7,5"); // 2026-12-05: числа на экране — с запятой (MoneyText)
            view.LoyaltyEarnPercentStatus.Text.Should().Contain("не сохранён");
        }

        // закрыли окно, не уходя с поля, — тоже сохраняется
        settings.Show();
        UiShot.Settle(2);
        box.Text = "3";
        settings.Close();
        UiShot.Pump();
        prefs.LoyaltyEarnPercent.Should().Be(3);
        sent.Should().Equal(7.5, 3);
    }
}
