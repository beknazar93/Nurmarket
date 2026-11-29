using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-28 (решение владельца: «в продуктовом закрытие смены в 23:59 по часам ПК»): переключатель автозакрытия смены в Настройки → Операции → «Закрытие смены».
/// Виден только в сфере «Продуктовый»; по умолчанию включён и в файл настроек не пишется, пока его не трогали; выключение сохраняется в необязательное поле
/// UserPreferences.ShiftAutoCloseMidnight; надписи на всех пяти языках не пустые и не обрезаны.</summary>
[Collection("UiScenarios")]
public sealed class ShiftAutoCloseSettingUiTests
{
    private sealed class PrefsScope : IDisposable
    {
        private readonly string _sphere = UserPreferences.Instance.MarketSphere;
        private readonly string? _detail = UserPreferences.Instance.MarketSphereDetail;
        private readonly bool? _autoClose = UserPreferences.Instance.ShiftAutoCloseMidnight;

        public PrefsScope(string sphere, string? detail = null)
        {
            var p = UserPreferences.Instance;
            p.MarketSphere = sphere;
            p.MarketSphereDetail = detail;
            p.ShiftAutoCloseMidnight = null;
        }

        public void Dispose()
        {
            var p = UserPreferences.Instance;
            p.MarketSphere = _sphere;
            p.MarketSphereDetail = _detail;
            p.ShiftAutoCloseMidnight = _autoClose;
        }
    }

    private static (Window Window, OperationsSettingsView View) Open()
    {
        var view = new OperationsSettingsView();
        view.LoadBankQrSettings();
        return (new Window { Content = view, Width = 1100, Height = 800 }, view);
    }

    [AvaloniaFact]
    public async Task Toggle_VisibleOnlyInGrocery_DefaultOn_NotWrittenUntilTouched()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        using (new PrefsScope(MarketSpheres.Grocery))
        {
            var (window, view) = Open();
            try
            {
                window.Show();
                UiShot.Settle(3);
                var box = view.FindControl<StackPanel>("ShiftAutoCloseBox")!;
                var check = view.FindControl<CheckBox>("ShiftAutoCloseCheck")!;
                box.IsVisible.Should().BeTrue("в «Продуктовом» переключатель есть");
                check.IsChecked.Should().BeTrue("по умолчанию автозакрытие включено");
                UserPreferences.Instance.ShiftAutoCloseMidnight.Should().BeNull("показ настройки ничего не записывает — файл настроек остаётся как был");
                check.Content.Should().Be(MidnightShiftTexts.SettingToggle());

                check.IsChecked = false; // как клик владельца
                UiShot.Settle(2);
                UserPreferences.Instance.ShiftAutoCloseMidnight.Should().Be(false);
                MidnightShiftRule.IsEnabled(UserPreferences.Instance.ShiftAutoCloseMidnight, MarketSpheres.IsGroceryShop).Should().BeFalse();
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(MarketSpheres.Clothing, null)]
    [InlineData(MarketSpheres.Services, null)]
    [InlineData(MarketSpheres.Grocery, HardwareProfile.HozmagId)]
    [InlineData(MarketSpheres.Grocery, BazaarProfile.Id)]
    public async Task Toggle_HiddenOutsideGrocery(string sphere, string? detail)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        using (new PrefsScope(sphere, detail))
        {
            var (window, view) = Open();
            try
            {
                window.Show();
                UiShot.Settle(3);
                view.FindControl<StackPanel>("ShiftAutoCloseBox")!.IsVisible.Should().BeFalse($"сфера {sphere}/{detail}: правило не действует, переключателя нет");
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Turkish)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task Texts_AllFiveLanguages_NotEmptyNotClipped(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        using (new PrefsScope(MarketSpheres.Grocery))
        {
            var (window, view) = Open();
            try
            {
                window.Show();
                UiShot.Settle(3);
                var check = view.FindControl<CheckBox>("ShiftAutoCloseCheck")!;
                var desc = view.FindControl<TextBlock>("ShiftAutoCloseDesc")!;
                (check.Content as string).Should().NotBeNullOrWhiteSpace();
                desc.Text.Should().NotBeNullOrWhiteSpace().And.Contain("23:59");
                desc.IsEffectivelyVisible.Should().BeTrue();
                desc.Bounds.Height.Should().BeGreaterThan(10, "описание переносится по строкам и видно целиком");
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
    }
}
