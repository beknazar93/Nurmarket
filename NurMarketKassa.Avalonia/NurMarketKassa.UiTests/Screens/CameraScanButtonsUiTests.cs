using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;
using ZXing;
using ZXing.Common;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-13 (владелец: «кнопка „Сканировать камерой“ — везде, где используется сканер штрихкодов»; в кассе и в программе владельца): единая кнопка CameraScanButton.
/// (а) Путь кода: как скан сканера (событие IBarcodeInputService — его ловят чек, склад, карточка товара) или в поле окна + Enter; «подряд» — каждый код.
/// (б) Окно камеры в режиме «подряд» (массовая приёмка): не закрывается после кода, считает, не повторяет тот же код, «Готово».
/// (в) Кнопка есть во всех окнах со сканом (склад: товары/приёмка/массовое добавление/ревизия/списание; закупки: приход; карточка товара; печать ценников; перемещение; чек) —
/// при установленном сканере камеры; не налезает на поля (1024×600 и 1366×768, обычная и сенсорная тема, 5 языков).</summary>
[Collection("UiScenarios")]
public sealed class CameraScanButtonsUiTests : IDisposable
{
    private readonly int _mode = UserPreferences.Instance.CameraScanButtonMode;
    private readonly Func<Task<string?>>? _scanner = CameraScan.Scanner;
    private readonly Func<Action<string>, Task>? _many = CameraScan.ManyScanner;
    private readonly Func<bool>? _probe = CameraScan.DevicePresentProbe;
    private readonly string? _shift = NurMarketKassa.PosApp.ActiveShiftId;

    public CameraScanButtonsUiTests()
    {
        TestHost.Ensure();
        UserPreferences.Instance.CameraScanButtonMode = 1; // «Всегда»: проверка раскладки не зависит от камеры в этом компьютере
        CameraScan.Scanner = () => Task.FromResult<string?>(null);
        CameraScanUi.Instance.SetPresentForTests(true);
    }

    public void Dispose()
    {
        UserPreferences.Instance.CameraScanButtonMode = _mode;
        CameraScan.Scanner = _scanner;
        CameraScan.ManyScanner = _many;
        CameraScan.DevicePresentProbe = _probe;
        CameraScanUi.Instance.SetPresentForTests(true);
        NurMarketKassa.PosApp.ActiveShiftId = _shift;
        TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>().ActiveShiftId = _shift;
    }

    // ------------------------------------------------------------------ путь кода

    [AvaloniaFact]
    public async Task Code_FromCamera_GoesToTheWindowAsAScannerScan()
    {
        await TestHost.WarmAsync();
        var scanner = TestHost.Services.GetRequiredService<IBarcodeInputService>();
        var got = new List<string>();
        void On(string code) => got.Add(code);
        scanner.BarcodeScanned += On;
        try
        {
            CameraScan.Scanner = () => Task.FromResult<string?>("4006381333931");
            var button = new CameraScanButton();
            await button.RunCameraAsync();
            got.Should().Equal("4006381333931");
        }
        finally
        {
            scanner.BarcodeScanned -= On;
        }
    }

    [AvaloniaFact]
    public async Task Code_FromCamera_GoesIntoTheField_AndPressesEnter()
    {
        await TestHost.WarmAsync();
        var box = new TextBox();
        var seen = new List<string>();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                seen.Add(box.Text ?? "");
        };
        var window = new Window { Content = box };
        window.Show();
        try
        {
            CameraScan.Scanner = () => Task.FromResult<string?>("4600051000057");
            await new CameraScanButton(box).RunCameraAsync();
            box.Text.Should().Be("4600051000057");
            seen.Should().Equal("4600051000057");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Continuous_SendsEveryCode_ToTheField()
    {
        await TestHost.WarmAsync();
        var box = new TextBox();
        var seen = new List<string>();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                seen.Add(box.Text ?? "");
                box.Text = "";
            }
        };
        var window = new Window { Content = box };
        window.Show();
        try
        {
            CameraScan.ManyScanner = onCode =>
            {
                onCode("1111111111116");
                onCode("2222222222222");
                return Task.CompletedTask;
            };
            await new CameraScanButton(box, continuous: true).RunCameraAsync();
            seen.Should().Equal("1111111111116", "2222222222222");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Continuous_WithoutManySupport_FallsBackToOneCode()
    {
        await TestHost.WarmAsync();
        CameraScan.ManyScanner = null;
        CameraScan.Scanner = () => Task.FromResult<string?>("777");
        var got = new List<string>();
        await new CameraScanButton(continuous: true) { SinkOverride = got.Add }.RunCameraAsync();
        got.Should().Equal("777");
    }

    [AvaloniaFact]
    public async Task Button_IsHidden_WithoutScanner_AndFollowsTheSetting()
    {
        await TestHost.WarmAsync();
        var button = new CameraScanButton();
        var window = new Window { Content = button };
        window.Show();
        try
        {
            UiShot.Settle(2);
            button.IsVisible.Should().BeTrue("сканер камеры есть, режим «Всегда»");
            UserPreferences.Instance.CameraScanButtonMode = 2;
            CameraScanUi.Instance.Refresh();
            UiShot.Settle(2);
            button.IsVisible.Should().BeFalse("«Никогда»");
            UserPreferences.Instance.CameraScanButtonMode = 1;
            CameraScan.Scanner = null;
            CameraScanUi.Instance.Refresh();
            UiShot.Settle(2);
            button.IsVisible.Should().BeFalse("сканера камеры нет (Linux)");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>2026-12-13 (живая проверка): в окнах без стиля «mdl2» (склад, диалоги) значок камеры рисовался пустым квадратом — шрифт значка задан на самом значке.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Icon_HasItsOwnFont_SoItIsNotAnEmptySquareInWindowsWithoutTheMdl2Style(bool continuous)
    {
        var button = new CameraScanButton(continuous: continuous);
        var glyph = button.GetLogicalDescendants().OfType<TextBlock>().First(t => (t.Text ?? "").Contains('\uE722'));
        glyph.FontFamily.ToString().Should().Contain("Segoe MDL2 Assets");
    }

    [AvaloniaTheory]
    [InlineData("warehouse")]
    [InlineData("product-edit")]
    public async Task Window_CameraGlyphs_NameTheirFont_NotTheMissingMdl2Style(string screen)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = ScreenCatalog.Get(screen).Create();
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
            UiShot.Settle(10, 40);
            var glyphs = window.GetVisualDescendants().OfType<TextBlock>().Where(g => (g.Text ?? "").Contains('\uE722')).ToList();
            glyphs.Should().NotBeEmpty($"в окне «{screen}» есть значок камеры");
            glyphs.Should().OnlyContain(g => g.FontFamily.ToString().Contains("Segoe MDL2 Assets"), "стиль mdl2 в этом окне не подключён — без своего шрифта значок рисуется пустым квадратом");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            ModalShell.WorkingAreaForTests = null;
        }
    }

    // ------------------------------------------------------------------ окно камеры «подряд»

    private sealed class ManySource : ICameraScanSource
    {
        public Control Preview { get; } = new Border { Background = Brushes.Black };
        public event Action<CameraFrame>? FrameReceived;
        public event Action<IReadOnlyList<CameraDeviceInfo>, string?>? DevicesChanged;
        public event Action? Started;
        public event Action<CameraProblem, string?>? Failed;
        public int NextRequests { get; private set; }
        public bool Disposed { get; private set; }
        public void Start(string? deviceId) { }
        public void RequestNextFrame() => NextRequests++;
        public void Dispose() => Disposed = true;
        public void RaiseStarted() => Started?.Invoke();
        public void RaiseFrame(byte[] luma) => FrameReceived?.Invoke(new CameraFrame(luma, 800, 600));
        public void Unused() { DevicesChanged?.Invoke([], null); Failed?.Invoke(CameraProblem.Failed, null); }
    }

    private static byte[] QrFrame(string text)
    {
        var matrix = new BarcodeWriterGeneric { Format = BarcodeFormat.QR_CODE, Options = new EncodingOptions { Width = 300, Height = 300, Margin = 10 } }.Encode(text);
        var frame = new byte[800 * 600];
        Array.Fill(frame, (byte)150);
        for (var y = 0; y < matrix.Height; y++)
            for (var x = 0; x < matrix.Width; x++)
                frame[(150 + y) * 800 + 250 + x] = (byte)(matrix[x, y] ? 0 : 255);
        return frame;
    }

    [AvaloniaFact]
    public async Task ManyWindow_StaysOpen_CountsCodes_AndIgnoresTheSameCodeInView()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var source = new ManySource();
        var got = new List<string>();
        var window = new CameraScannerWindow(source, got.Add);
        ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
        try
        {
            window.CloseButton.Content.Should().Be("Готово", "в режиме «подряд» закрывает кнопка «Готово»");
            source.RaiseStarted();
            source.RaiseFrame(QrFrame("CODE-ONE"));
            UiRobot.WaitFor(() => got.Count == 1).Should().BeTrue();
            window.StatusText.Text.Should().Contain("CODE-ONE").And.Contain("1");

            source.RaiseFrame(QrFrame("CODE-ONE")); // тот же код всё ещё в кадре — второй раз не добавляется
            UiRobot.WaitFor(() => source.NextRequests >= 3).Should().BeTrue();
            got.Should().HaveCount(1);

            source.RaiseFrame(QrFrame("CODE-TWO"));
            UiRobot.WaitFor(() => got.Count == 2).Should().BeTrue();
            got.Should().Equal("CODE-ONE", "CODE-TWO");
            window.IsVisible.Should().BeTrue("окно камеры не закрылось");
            window.IsDone.Should().BeFalse();
            window.StatusText.Text.Should().Contain("2");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            ModalShell.WorkingAreaForTests = null;
        }
        source.Disposed.Should().BeTrue();
    }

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
    public async Task ManyWindow_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var source = new ManySource();
        await NewWindowCheck.Check(() => new CameraScannerWindow(source, _ => { }), "camera-scan-many", theme, lang, new UiSize(w, h), after: window =>
        {
            source.RaiseStarted();
            source.RaiseFrame(QrFrame("CODE-ONE"));
            UiRobot.WaitFor(() => ((CameraScannerWindow)window).StatusText.Text?.Contains("CODE-ONE") == true).Should().BeTrue();
            return Task.CompletedTask;
        });
    }

    // ------------------------------------------------------------------ кнопка в окнах

    /// <summary>Кнопки камеры в окне: новая CameraScanButton и прежние кнопки из разметки (чек, поиск, карточка товара, приёмка) — по имени «Сканировать камерой».</summary>
    private static List<Button> Buttons(Visual root) =>
        root.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0 && (b is CameraScanButton || Avalonia.Automation.AutomationProperties.GetName(b) == CameraScanButton.Title))
            .ToList();

    private static void NoOverlapWithSiblings(Button button, Window window, string where)
    {
        // Кнопка не перекрывает соседние видимые поля ввода и кнопки (по прямоугольникам в окне).
        var rect = new Rect(button.TranslatePoint(default, window) ?? default, button.Bounds.Size);
        foreach (var other in window.GetVisualDescendants().OfType<Control>())
        {
            if (ReferenceEquals(other, button) || !other.IsEffectivelyVisible || other is not (TextBox or Button) || other.Bounds.Width <= 0)
                continue;
            if (other.GetVisualAncestors().Contains(button) || button.GetVisualAncestors().Contains(other))
                continue; // вложенность (кнопка внутри поля) — не наложение
            var r = new Rect(other.TranslatePoint(default, window) ?? default, other.Bounds.Size);
            var inter = r.Intersect(rect);
            (inter.Width > 2 && inter.Height > 2).Should().BeFalse($"{where}: кнопка камеры не налезает на «{other.GetType().Name}» {other.Name}");
        }
    }

    [AvaloniaTheory]
    [InlineData("product-edit")]
    [InlineData("barcode-print")]
    [InlineData("stock-transfer")]
    [InlineData("purchases-receive")]
    public async Task Window_HasCameraButton_NotOverlapping(string screen)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = ScreenCatalog.Get(screen).Create();
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
            UiShot.Settle(10, 40);
            var buttons = Buttons(window);
            buttons.Should().NotBeEmpty($"в окне «{screen}» есть кнопка камеры");
            foreach (var b in buttons)
                NoOverlapWithSiblings(b, window, screen);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            ModalShell.WorkingAreaForTests = null;
        }
    }

    [AvaloniaTheory]
    [InlineData("ProductsTabItem")]
    [InlineData("ReceivingTabItem")]
    [InlineData("RevisionTabItem")]
    [InlineData("WriteOffTabItem")]
    public async Task WarehouseTabs_EachScanTabHasACameraButton(string tabName)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = ScreenCatalog.Get("warehouse").Create();
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
            UiShot.Settle(10, 40);
            var tabs = window.GetVisualDescendants().OfType<TabControl>().First(t => t.Name == "WarehouseTabs");
            var tab = tabs.Items.OfType<TabItem>().First(t => t.Name == tabName);
            tab.IsVisible = true;
            tabs.SelectedItem = tab;
            UiShot.Settle(10, 40);
            if (tabName == "RevisionTabItem")
            {
                // Рабочий экран ревизии скрыт, пока ревизия не начата (сначала экран «Начать»), — проверяем, что кнопка есть в разметке вкладки.
                tab.GetLogicalDescendants().OfType<CameraScanButton>().Should().NotBeEmpty("в рабочем экране ревизии есть кнопка камеры");
                return;
            }
            UiRobot.WaitFor(() => Buttons(window).Count > 0, 6000);
            var buttons = Buttons(window);
            buttons.Should().NotBeEmpty($"на вкладке «{tabName}» есть кнопка камеры");
            if (tabName == "ReceivingTabItem")
                buttons.OfType<CameraScanButton>().Should().Contain(b => b.Continuous, "в приёмке (в ней массовое добавление) — режим «подряд»");
            foreach (var b in buttons)
                NoOverlapWithSiblings(b, window, tabName);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            ModalShell.WorkingAreaForTests = null;
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task CheckoutWindow_HasCameraButtons_NotOverlapping(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiFake.Reset();
        var session = TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>();
        var shift = NurMarketKassa.PosApp.ActiveShiftId is { Length: > 0 } open ? open : Guid.NewGuid().ToString();
        NurMarketKassa.PosApp.ActiveShiftId = shift;
        session.ActiveShiftId = shift;
        UiShot.Setup(theme, lang);
        var main = ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        using (var _ = UiShot.Render(main, new UiSize(w, h))) { }
        main.Activate();
        UiShot.Settle(10, 40);
        using var guard = UiRobot.Guard();
        try
        {
            var buttons = UiRobot.WaitFor(() => Buttons(main).Count > 0, 6000) ? Buttons(main) : [];
            buttons.Should().NotBeEmpty("в кассе: чек и/или поиск товара");
            foreach (var b in buttons)
                NoOverlapWithSiblings(b, main, "main-kassa");
        }
        finally
        {
            UiRobot.CloseTill(main);
            main.Close();
            UiShot.Pump();
        }
    }
}
