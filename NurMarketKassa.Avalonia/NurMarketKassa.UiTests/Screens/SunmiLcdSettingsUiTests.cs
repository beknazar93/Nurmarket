using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-12 (жалоба владельца с настоящего Sunmi T2 Mini: «касса не видит табло цены» — в «Табло цены» стояло «COM-портов не найдено»):
/// на аппарате Sunmi вверху «Табло цены» — карточка встроенного экрана (состояние, переключатель, «Тест»), COM-блок свёрнут под «Внешнее табло по COM/USB»;
/// не на Sunmi — как раньше. Порт подменён (ISunmiLcdPort), размеры 1024×600 и 1366×768, обычная и Touch тема, 5 языков, без налезания и обрезки.</summary>
[Collection("UiScenarios")]
public sealed class SunmiLcdSettingsUiTests
{
    private sealed class FakePort : ISunmiLcdPort
    {
        private readonly bool _answers;
        public FakePort(bool answers = true) => _answers = answers;
        public List<SunmiLcdFrame> Frames { get; } = [];
        public bool IsSunmiDevice => true;
        public bool DefaultEnabled => true;
        public bool Show(SunmiLcdFrame frame)
        {
            lock (Frames)
                Frames.Add(frame);
            return _answers;
        }
        public int Count { get { lock (Frames) return Frames.Count; } }
    }

    private static async Task<bool> WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 80; i++)
        {
            UiShot.Settle(1, 10);
            if (condition())
                return true;
            await Task.Delay(40);
        }
        return condition();
    }

    private static (Window Host, ScaleSettingsView View) Open(UiSize size)
    {
        var view = new ScaleSettingsView();
        var host = new Window { Content = view };
        UiShot.Render(host, size).Dispose();
        UiShot.Settle(4);
        UiDrive.Find<RadioButton>(host, "TabDisplayButton").IsChecked = true;
        UiShot.Settle(3);
        return (host, view);
    }

    private static void Reset()
    {
        SunmiLcdService.Port = null;
        UserPreferences.Instance.CustomerDisplay.SunmiLcdEnabled = null;
        UserPreferences.Instance.PoleDisplayEnabled = false;
    }

    [AvaloniaFact]
    public async Task OnSunmi_ShowsBuiltInScreen_ConnectedTestAndToggle_ComBlockCollapsed()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Reset();
        var port = new FakePort();
        SunmiLcdService.Port = port;
        var (host, _) = Open(UiSize.Large);
        try
        {
            var card = UiDrive.Find<SunmiLcdSettingsCard>(host, "SunmiCard");
            card.IsVisible.Should().BeTrue();
            UiDrive.Find<Border>(host, "PoleDisplayCard").IsVisible.Should().BeFalse("на Sunmi COM-блок свёрнут, чтобы не пугать «COM-портов не найдено»");

            (await WaitFor(() => card.StatusText.Text?.Contains("подключён") == true)).Should().BeTrue(card.StatusText.Text);
            card.StatusText.Text.Should().Contain("Встроенный экран покупателя Sunmi");
            port.Count.Should().BeGreaterThan(0, "связь проверяется показом текущего содержимого");

            // «Тест»: две строки «Тест экрана» / «Итого» через службу, в фоне
            var before = port.Count;
            card.TestButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            (await WaitFor(() => port.Count > before && card.ResultBlock.IsVisible && card.TestButton.IsEnabled)).Should().BeTrue();
            port.Frames[before].Top.Left.Should().Be("Тест экрана");
            port.Frames[before].Bottom.Left.Should().Be("Итого:");
            card.ResultText.Text.Should().Contain("Отправлено");

            // COM-блок раскрывается кнопкой и сворачивается обратно
            var com = UiDrive.Find<Border>(host, "PoleDisplayCard");
            card.ExternalButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(2);
            com.IsVisible.Should().BeTrue();
            card.ExternalButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(2);
            com.IsVisible.Should().BeFalse();

            // выключатель: сохраняется сразу, надпись «выключен»
            card.Toggle.IsChecked = false;
            UiShot.Settle(2);
            UserPreferences.Instance.CustomerDisplay.SunmiLcdEnabled.Should().BeFalse();
            card.StatusText.Text.Should().Contain("выключен");
            SunmiLcdService.IsEnabled.Should().BeFalse();
            card.Toggle.IsChecked = true;
            UiShot.Settle(2);
            UserPreferences.Instance.CustomerDisplay.SunmiLcdEnabled.Should().BeTrue();
        }
        finally
        {
            host.Close();
            UiShot.Pump();
            Reset();
        }
    }

    [AvaloniaFact]
    public async Task OnSunmi_ServiceNotAnswering_ShowsClearMessage_AndFailedTest()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Reset();
        SunmiLcdService.Port = new FakePort(answers: false);
        var (host, _) = Open(UiSize.Small);
        try
        {
            var card = UiDrive.Find<SunmiLcdSettingsCard>(host, "SunmiCard");
            (await WaitFor(() => card.StatusText.Text?.Contains("не отвечает") == true)).Should().BeTrue(card.StatusText.Text);
            card.TestButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            (await WaitFor(() => card.ResultText.Text?.Contains("не ответил") == true)).Should().BeTrue(card.ResultText.Text);
        }
        finally
        {
            host.Close();
            UiShot.Pump();
            Reset();
        }
    }

    [AvaloniaFact]
    public async Task NotSunmi_CardHidden_ComBlockVisibleAsBefore()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Reset();
        var (host, _) = Open(UiSize.Large);
        try
        {
            UiDrive.Find<SunmiLcdSettingsCard>(host, "SunmiCard").IsVisible.Should().BeFalse();
            UiDrive.Find<Border>(host, "PoleDisplayCard").IsVisible.Should().BeTrue();
        }
        finally
        {
            host.Close();
            UiShot.Pump();
            Reset();
        }
    }

    public static IEnumerable<object[]> Matrix() =>
        from size in new[] { new UiSize(1024, 600), new UiSize(1366, 768) }
        from theme in new[] { UiTheme.Light, UiTheme.Touch }
        from lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek }
        select new object[] { size.Width, size.Height, theme, lang };

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task SunmiCard_NoOverlapNoClip_AllSizesThemesLanguages(int width, int height, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        Reset();
        SunmiLcdService.Port = new FakePort(answers: false); // самая длинная надпись состояния — «не отвечает»
        var (host, _) = Open(new UiSize(width, height));
        try
        {
            var card = UiDrive.Find<SunmiLcdSettingsCard>(host, "SunmiCard");
            await WaitFor(() => SunmiLcdService.LastShowOk == false);
            card.TestButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => card.ResultBlock.IsVisible && card.TestButton.IsEnabled);
            UiDrive.Find<Border>(host, "PoleDisplayCard").IsVisible.Should().BeFalse();
            card.ExternalButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); // с раскрытым COM-блоком тоже без налезания
            UiShot.Settle(4);
            var code = lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", AppLanguage.English => "en", AppLanguage.Turkish => "tr", _ => "ru" };
            var tag = $"sunmi-lcd-{code}-{theme}-{width}x{height}";
            var problems = new List<string>();
            problems.AddRange(OverlapProbe.Find(host));
            problems.AddRange(TextClipChecker.Find(host, "sunmi-lcd", code).Select(v => v.Detail));
            problems.Should().BeEmpty($"{tag}: нет налезания и обрезки\n  " + string.Join("\n  ", problems));
        }
        finally
        {
            host.Close();
            UiShot.Pump();
            Reset();
        }
    }
}
