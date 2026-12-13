using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;
using ZXing;
using ZXing.Common;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-12 (владелец: «веб- и встроенная камера как сканер штрихкодов и QR-кодов» для Windows): окно «Сканер камерой» без настоящей камеры (подмена источника кадров).
/// Поля, подписи и кнопки не налезают и не обрезаются: 1024×600 и 1366×768, обычная и сенсорная тема, ru / ky / uz / en / tr; состояния — видео идёт с двумя камерами,
/// «камера не найдена», «нет доступа», «нет WebView2». Поведение: код со второго одинакового кадра (линейный) и сразу (QR), выбор камеры запоминается, «Повторить», «Закрыть» освобождает камеру.
/// Кнопка камеры в чеке — по настройке «Камера как сканер» (Сама / Всегда / Никогда) и по наличию сканера.</summary>
[Collection("UiScenarios")]
public sealed class CameraScannerUiTests : IDisposable
{
    private readonly int _mode = UserPreferences.Instance.CameraScanButtonMode;
    private readonly string _device = UserPreferences.Instance.CameraScanDeviceId;
    private readonly Func<Task<string?>>? _scanner = CameraScan.Scanner;
    private readonly Func<bool>? _probe = CameraScan.DevicePresentProbe;
    private readonly string? _shift = NurMarketKassa.PosApp.ActiveShiftId;

    public CameraScannerUiTests()
    {
        TestHost.Ensure();
        UserPreferences.Instance.CameraScanButtonMode = 0;
        UserPreferences.Instance.CameraScanDeviceId = "";
    }

    public void Dispose()
    {
        UserPreferences.Instance.CameraScanButtonMode = _mode;
        UserPreferences.Instance.CameraScanDeviceId = _device;
        CameraScan.Scanner = _scanner;
        CameraScan.DevicePresentProbe = _probe;
        CameraScanUi.Instance.SetPresentForTests(true);
        NurMarketKassa.PosApp.ActiveShiftId = _shift;
        TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>().ActiveShiftId = _shift;
    }

    // ------------------------------------------------------------------ подмена камеры

    private sealed class FakeCameraSource : ICameraScanSource
    {
        public Control Preview { get; } = new Border
        {
            Background = Brushes.Black,
            Child = new TextBlock { Text = "▶", Foreground = Brushes.White, FontSize = 40, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
        };
        public event Action<CameraFrame>? FrameReceived;
        public event Action<IReadOnlyList<CameraDeviceInfo>, string?>? DevicesChanged;
        public event Action? Started;
        public event Action<CameraProblem, string?>? Failed;
        public List<string?> Starts { get; } = new();
        public int NextRequests { get; private set; }
        public bool Disposed { get; private set; }

        public void Start(string? deviceId) => Starts.Add(deviceId);
        public void RequestNextFrame() => NextRequests++;
        public void Dispose() => Disposed = true;

        public void RaiseStarted() => Started?.Invoke();
        public void RaiseDevices(IReadOnlyList<CameraDeviceInfo> list, string? current) => DevicesChanged?.Invoke(list, current);
        public void RaiseFailed(CameraProblem problem) => Failed?.Invoke(problem, "test");
        public void RaiseFrame(byte[] luma, int w, int h) => FrameReceived?.Invoke(new CameraFrame(luma, w, h));
    }

    private static readonly CameraDeviceInfo[] TwoCameras =
    [
        new("cam-a", "Integrated Camera"),
        new("cam-b", "USB2.0 HD UVC WebCam (13d3:5666)"),
    ];

    /// <summary>Кадр 800×600 с кодом на сером «столе».</summary>
    private static byte[] FrameWith(string text, BarcodeFormat format, int width, int height)
    {
        var matrix = new BarcodeWriterGeneric { Format = format, Options = new EncodingOptions { Width = width, Height = height, Margin = 10 } }.Encode(text);
        var frame = new byte[800 * 600];
        Array.Fill(frame, (byte)150);
        var left = (800 - matrix.Width) / 2;
        var top = (600 - matrix.Height) / 2;
        for (var y = 0; y < matrix.Height; y++)
            for (var x = 0; x < matrix.Width; x++)
                frame[(top + y) * 800 + left + x] = (byte)(matrix[x, y] ? 0 : 255);
        return frame;
    }

    private static T ById<T>(Visual root, string id) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => AutomationProperties.GetAutomationId(c) == id);

    // ------------------------------------------------------------------ раскладка

    public static IEnumerable<object[]> Matrix() =>
        from s in new[] { new UiSize(1024, 600), new UiSize(1366, 768) }
        from v in new (UiTheme Theme, AppLanguage Lang)[]
        {
            (UiTheme.Light, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Kyrgyz), (UiTheme.Touch, AppLanguage.Uzbek),
            (UiTheme.Light, AppLanguage.English), (UiTheme.Light, AppLanguage.Turkish),
        }
        select new object[] { s.Width, s.Height, v.Theme, v.Lang };

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Window_Live_WithTwoCameras_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var source = new FakeCameraSource();
        await NewWindowCheck.Check(() => new CameraScannerWindow(source), "camera-scan-live", theme, lang, new UiSize(w, h), after: window =>
        {
            source.RaiseDevices(TwoCameras, "cam-b");
            source.RaiseStarted();
            var win = (CameraScannerWindow)window;
            win.DevicesBox.IsVisible.Should().BeTrue("камер две — список виден");
            win.DevicesBox.SelectedIndex.Should().Be(1);
            win.StatusText.Text.Should().NotBeNullOrWhiteSpace();
            return Task.CompletedTask;
        });
        source.Disposed.Should().BeTrue("окно закрылось — камера отпущена");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Window_NoCamera_ShowsMessage_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var source = new FakeCameraSource();
        await NewWindowCheck.Check(() => new CameraScannerWindow(source), "camera-scan-nocamera", theme, lang, new UiSize(w, h), after: window =>
        {
            source.RaiseFailed(CameraProblem.NoCamera);
            var win = (CameraScannerWindow)window;
            win.ProblemText.IsVisible.Should().BeTrue();
            win.ProblemText.Text.Should().Be(CameraScannerWindow.MessageFor(CameraProblem.NoCamera, null));
            win.RetryButton.IsVisible.Should().BeTrue();
            return Task.CompletedTask;
        });
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Window_AccessDenied_LongMessage_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var source = new FakeCameraSource();
        await NewWindowCheck.Check(() => new CameraScannerWindow(source), "camera-scan-denied", theme, lang, new UiSize(w, h), after: window =>
        {
            source.RaiseFailed(CameraProblem.Denied);
            ((CameraScannerWindow)window).ProblemText.Text.Should().Contain("Windows");
            return Task.CompletedTask;
        });
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Window_NoWebView2Runtime_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var source = new FakeCameraSource();
        await NewWindowCheck.Check(() => new CameraScannerWindow(source), "camera-scan-noruntime", theme, lang, new UiSize(w, h), after: window =>
        {
            source.RaiseFailed(CameraProblem.NoRuntime);
            var win = (CameraScannerWindow)window;
            win.RetryButton.IsVisible.Should().BeFalse("без WebView2 повтор не поможет");
            win.PreviewFrame.IsVisible.Should().BeFalse("чёрного прямоугольника без видео нет");
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task Messages_AreFilledInAllFiveLanguages()
    {
        await TestHost.WarmAsync();
        var seen = new HashSet<string>();
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UiShot.Setup(UiTheme.Light, lang);
            foreach (var problem in Enum.GetValues<CameraProblem>())
            {
                var text = CameraScannerWindow.MessageFor(problem, null);
                text.Should().NotBeNullOrWhiteSpace($"{problem} {lang}");
                seen.Add(text);
            }
        }
        seen.Count.Should().Be(5 * Enum.GetValues<CameraProblem>().Length, "каждое сообщение на каждом из 5 языков своё");
    }

    // ------------------------------------------------------------------ поведение

    private static (CameraScannerWindow Window, FakeCameraSource Source) Open()
    {
        var source = new FakeCameraSource();
        var window = new CameraScannerWindow(source);
        ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
        return (window, source);
    }

    private static void Close(CameraScannerWindow window)
    {
        window.Close();
        UiShot.Pump();
        NurMarketKassa.AvaloniaHost.Views.Dialogs.ModalShell.WorkingAreaForTests = null;
    }

    [AvaloniaFact]
    public async Task Ean13_NeedsTwoSameFrames_ThenWindowReturnsCode_AndReleasesCamera()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (window, source) = Open();
        try
        {
            source.Starts.Should().HaveCount(1, "при открытии камера запускается");
            source.RaiseStarted();
            source.NextRequests.Should().Be(1, "после запуска просим первый кадр");
            var ean = FrameWith("4006381333931", BarcodeFormat.EAN_13, 420, 160);

            source.RaiseFrame(ean, 800, 600);
            UiRobot.WaitFor(() => source.NextRequests == 2).Should().BeTrue("первый кадр разобран, но линейный код ждёт подтверждения — просим следующий");
            window.IsDone.Should().BeFalse();

            source.RaiseFrame(ean, 800, 600);
            UiRobot.WaitFor(() => window.IsDone).Should().BeTrue("второй такой же кадр — код засчитан");
            window.Result.Should().Be("4006381333931");
            window.StatusText.Text.Should().Contain("4006381333931");
            UiRobot.WaitFor(() => !window.IsVisible, 3000).Should().BeTrue("окно закрылось само");
            source.Disposed.Should().BeTrue("камера отпущена");
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task QrCode_IsAcceptedFromFirstFrame()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Touch, AppLanguage.Kyrgyz);
        var (window, source) = Open();
        try
        {
            source.RaiseStarted();
            source.RaiseFrame(FrameWith("NUR-QR-001", BarcodeFormat.QR_CODE, 300, 300), 800, 600);
            UiRobot.WaitFor(() => window.IsDone).Should().BeTrue();
            window.Result.Should().Be("NUR-QR-001");
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task EmptyFrame_KeepsLooking()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.English);
        var (window, source) = Open();
        try
        {
            source.RaiseStarted();
            var blank = new byte[800 * 600];
            Array.Fill(blank, (byte)128);
            source.RaiseFrame(blank, 800, 600);
            UiRobot.WaitFor(() => source.NextRequests == 2).Should().BeTrue("кадр без кода — просим следующий");
            window.IsDone.Should().BeFalse();
            window.Result.Should().BeNull();
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task PickingAnotherCamera_IsRemembered_AndRestartsTheCamera()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (window, source) = Open();
        try
        {
            source.RaiseDevices(TwoCameras, "cam-a");
            source.RaiseStarted();
            window.DevicesBox.SelectedIndex.Should().Be(0);
            window.DevicesBox.SelectedIndex = 1;
            UiShot.Settle(3);
            UserPreferences.Instance.CameraScanDeviceId.Should().Be("cam-b", "выбор запомнен");
            source.Starts.Last().Should().Be("cam-b", "камера перезапущена с выбранным устройством");
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task RememberedCamera_IsPassedOnStart()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.Instance.CameraScanDeviceId = "cam-b";
        var (window, source) = Open();
        try
        {
            source.Starts.Should().Equal("cam-b");
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task Retry_StartsAgain_AndHidesTheMessage()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (window, source) = Open();
        try
        {
            source.RaiseFailed(CameraProblem.Busy);
            window.ProblemText.IsVisible.Should().BeTrue();
            window.PreviewFrame.IsVisible.Should().BeFalse();
            window.RetryButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(2);
            source.Starts.Should().HaveCount(2);
            window.ProblemText.IsVisible.Should().BeFalse();
            window.PreviewFrame.IsVisible.Should().BeTrue();
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task CloseButton_ClosesWithoutCode_AndReleasesCamera()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (window, source) = Open();
        try
        {
            window.CloseButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(3);
            window.IsVisible.Should().BeFalse();
            window.Result.Should().BeNull();
            source.Disposed.Should().BeTrue();
        }
        finally
        {
            Close(window);
        }
    }

    // ------------------------------------------------------------------ кнопка камеры

    [AvaloniaFact]
    public async Task ButtonVisibility_FollowsScannerSettingAndPresence()
    {
        await TestHost.WarmAsync();
        var ui = CameraScanUi.Instance;
        CameraScan.Scanner = null;
        ui.SetPresentForTests(true);
        foreach (var mode in new[] { 0, 1, 2 })
        {
            UserPreferences.Instance.CameraScanButtonMode = mode;
            ui.IsVisible.Should().BeFalse("сканер не установлен (Linux) — кнопки нет в любом режиме");
        }

        CameraScan.Scanner = () => Task.FromResult<string?>(null);
        UserPreferences.Instance.CameraScanButtonMode = 0;
        ui.SetPresentForTests(true);
        ui.IsVisible.Should().BeTrue("«Сама»: камера найдена — кнопка есть");
        ui.SetPresentForTests(false);
        ui.IsVisible.Should().BeFalse("«Сама»: камеры нет — кнопка кассиру не мешает");
        UserPreferences.Instance.CameraScanButtonMode = 1;
        ui.IsVisible.Should().BeTrue("«Всегда» — даже без найденной камеры");
        UserPreferences.Instance.CameraScanButtonMode = 2;
        ui.SetPresentForTests(true);
        ui.IsVisible.Should().BeFalse("«Никогда»");
    }

    [AvaloniaFact]
    public async Task ProbeAsync_ReadsPresenceFromProbe_AndFailureShowsTheButton()
    {
        await TestHost.WarmAsync();
        var ui = CameraScanUi.Instance;
        CameraScan.Scanner = () => Task.FromResult<string?>(null);
        UserPreferences.Instance.CameraScanButtonMode = 0;

        CameraScan.DevicePresentProbe = () => false;
        ui.ProbeAsync();
        UiRobot.WaitFor(() => !ui.IsVisible).Should().BeTrue("проверка сказала «камеры нет»");

        CameraScan.DevicePresentProbe = () => throw new InvalidOperationException("setupapi");
        ui.ProbeAsync();
        UiRobot.WaitFor(() => ui.IsVisible).Should().BeTrue("проверка упала — лучше показать кнопку, чем спрятать");
    }

    [AvaloniaTheory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task BasketCameraButton_IsShown_ByTheSetting(int mode, bool expected)
    {
        await TestHost.WarmAsync();
        UiFake.Reset();
        var session = TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>();
        var shift = NurMarketKassa.PosApp.ActiveShiftId is { Length: > 0 } open ? open : Guid.NewGuid().ToString();
        NurMarketKassa.PosApp.ActiveShiftId = shift;
        session.ActiveShiftId = shift;
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        CameraScan.Scanner = () => Task.FromResult<string?>(null);
        UserPreferences.Instance.CameraScanButtonMode = mode;
        CameraScanUi.Instance.SetPresentForTests(true);
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        using (var _ = UiShot.Render(main, new UiSize(1366, 768))) { }
        main.Activate();
        UiShot.Settle(10, 40);
        using var guard = UiRobot.Guard();
        try
        {
            var name = "Сканировать камерой"; // csh.cart.cameraScan (ru)
            bool Shown() => main.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == name);
            UiRobot.WaitFor(() => Shown() == expected, 4000).Should().BeTrue($"режим {mode}: кнопка камеры {(expected ? "есть" : "скрыта")}");

            // Переключили настройку при открытой кассе — кнопка меняется сразу.
            UserPreferences.Instance.CameraScanButtonMode = mode == 1 ? 2 : 1;
            CameraScanUi.Instance.Refresh();
            UiRobot.WaitFor(() => Shown() == !expected, 4000).Should().BeTrue("кнопка меняется без перезапуска");
        }
        finally
        {
            UiRobot.CloseTill(main);
            main.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ карточка в настройках

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task SettingsCard_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        CameraScan.Scanner = () => Task.FromResult<string?>(null);
        CameraScan.DevicePresentProbe = () => false;
        await NewWindowCheck.Check(() =>
        {
            var host = new Window { Title = "camera-card", Width = 640, SizeToContent = SizeToContent.Height, Content = new ScrollViewer { Content = new CameraScanSettingsCard { Margin = new Thickness(12) } } };
            return host;
        }, "camera-scan-card", theme, lang, new UiSize(w, h), after: window =>
        {
            var card = window.GetVisualDescendants().OfType<CameraScanSettingsCard>().First();
            card.StateText.IsVisible.Should().BeTrue("камеры нет — строка подсказки видна");
            card.ModeBox.SelectedIndex.Should().Be(0);
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task SettingsCard_SavesTheChoice_AndUpdatesTheButtonAtOnce()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        CameraScan.Scanner = () => Task.FromResult<string?>(null);
        CameraScan.DevicePresentProbe = () => true;
        CameraScanUi.Instance.SetPresentForTests(true);
        var card = new CameraScanSettingsCard();
        var window = new Window { Width = 640, SizeToContent = SizeToContent.Height, Content = card };
        window.Show();
        UiShot.Settle(3);
        try
        {
            card.ModeBox.SelectedIndex = 2;
            UserPreferences.Instance.CameraScanButtonMode.Should().Be(2);
            CameraScanUi.Instance.IsVisible.Should().BeFalse("«Никогда» — кнопка скрыта сразу");
            card.ModeBox.SelectedIndex = 1;
            UserPreferences.Instance.CameraScanButtonMode.Should().Be(1);
            CameraScanUi.Instance.IsVisible.Should().BeTrue();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
