using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes; // без полного имени — на Android это тип оболочки (Shell)
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>Окно своей клавиатуры: без рамки, поверх всех, не активируется — фокус остаётся в поле ввода.</summary>
public sealed class OwnKeyboardWindow : Window
{
    public OwnKeyboardWindow(OwnKeyboardView view)
    {
        View = view;
        Content = view;
        Title = Tr.T("Клавиатура", "Клавиатура", "Keyboard", "Klavye", "Klaviatura");
        SystemDecorations = SystemDecorations.None;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        CanResize = false;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
    }

    public OwnKeyboardView View { get; }
}

/// <summary>2026-12-03 (живая проверка 1.18.2): окно, которое само встаёт над своей клавиатурой (окно оплаты — прилипшее к кассе).</summary>
internal interface IOwnKeyboardAware
{
    /// <summary>Пересчитать своё место с учётом <see cref="OwnKeyboard.Occupied"/> (null — клавиатуры нет). false — окно с этим не справляется, его подвинет клавиатура.</summary>
    bool ArrangeForKeyboard();
}

/// <summary>2026-12-03 (владелец: «клавиатуру можно» — своя экранная клавиатура, отменяет прежнее решение 15.09 только для неё): включается в Настройки → Экран,
/// по умолчанию выключена, клавиатура Windows остаётся. Набор уходит в поле ввода теми же событиями, что и от физической клавиатуры (TextInput, KeyDown), поэтому
/// фильтры полей работают как обычно, а сканер и физическая клавиатура не затрагиваются. Фокус не забирается; клавиатура стоит у нижнего края экрана, а окно с полем
/// ужимается или поднимается над ней, чтобы кнопки оплаты и подтверждения оставались видны (живая проверка 03.12: на 1920×1080 клавиатура закрывала «Оплатить»).
/// Окно клавиатуры создаётся один раз и потом прячется.</summary>
public static class OwnKeyboard
{
    private static OwnKeyboardWindow? _window;
    private static TextBox? _target;
    private static DispatcherTimer? _watch;
    private static bool _hooked;
    private static int _lostTicks;
    private static OwnKeyboardPage? _letters;
    private static TextBox? _freshBox;
    private static string? _freshText;

    /// <summary>Полоса экрана, занятая клавиатурой (пиксели экрана); null — клавиатура спрятана.</summary>
    public static PixelRect? Occupied { get; private set; }

    /// <summary>Идёт нажатие клавиши своей клавиатуры — окно отличает его от физической клавиатуры.</summary>
    public static bool IsSending { get; private set; }

    /// <summary>Рабочая область экрана для тестов окон (пиксели, масштаб 1); null — настоящий экран.</summary>
    public static PixelRect? WorkingAreaForTests { get; set; }

    /// <summary>Своя клавиатура выбрана в настройках (на Android — клавиатура системы).</summary>
    public static bool Enabled => UserPreferences.Instance.OwnScreenKeyboard && !OperatingSystem.IsAndroid();

    public static bool IsShown => _window is { IsVisible: true };

    public static OwnKeyboardWindow? KeyboardWindow => _window;

    /// <summary>Поле, в которое идёт набор.</summary>
    public static TextBox? Target => _target;

    private static OwnKeyboardPage DefaultLetters => UserPreferences.Instance.Language switch
    {
        AppLanguage.Kyrgyz => OwnKeyboardPage.Kyrgyz,
        AppLanguage.Russian => OwnKeyboardPage.Russian,
        _ => OwnKeyboardPage.English,
    };

    private static bool Usable(TextBox box) => !box.IsReadOnly && box.IsEffectivelyEnabled && box.IsEffectivelyVisible;

    /// <summary>Числовое поле — сразу цифры.</summary>
    internal static bool IsNumeric(TextBox box) => NumericFocus.IsDigitsInput(box); // 2026-12-03: одно правило на все окна

    /// <summary>Показать клавиатуру для поля.</summary>
    public static void Show(TextBox box)
    {
        if (!Usable(box) || TopLevel.GetTopLevel(box) is not Window host || host is OwnKeyboardWindow)
            return;
        try
        {
            Hook();
            if (_window is null)
            {
                var view = new OwnKeyboardView(_letters ?? DefaultLetters) { Typed = TypeText, Pressed = PressKey, HideRequested = Hide };
                _window = new OwnKeyboardWindow(view);
                _window.Closed += (_, _) => { _window = null; _target = null; _watch?.Stop(); ReleaseHosts(); };
                // страховка: если система всё же активировала клавиатуру — сразу возвращаем окно с полем
                _window.Activated += (_, _) => (_target is null ? null : TopLevel.GetTopLevel(_target) as Window)?.Activate();
            }
            _target = box;
            MarkFresh(box);
            _lostTicks = 0;
            _window.View.SetNumeric(IsNumeric(box));
            Place(host, box);
            if (!_window.IsVisible)
            {
                DoNotActivate(_window);
                _window.Show();
                DoNotActivate(_window);
                Place(host, box);
            }
            StartWatch();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Своя клавиатура не открылась: {ex.Message}", "WARNING");
        }
    }

    /// <summary>Кнопка «Клавиатура»: показать для поля в фокусе активного окна (после того как вызывающий поставил фокус).</summary>
    public static void ShowForActiveWindow() => Dispatcher.UIThread.Post(() =>
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return;
        var window = desktop.Windows.LastOrDefault(w => w.IsActive && w is not OwnKeyboardWindow) ?? desktop.MainWindow;
        if (window?.FocusManager?.GetFocusedElement() is TextBox box)
            Show(box);
        else
            PosLogger.Log("Своя клавиатура: нет поля ввода в фокусе.", "UI");
    }, DispatcherPriority.Background);

    public static void Hide()
    {
        _watch?.Stop();
        if (_window is null)
            return;
        _letters = _window.View.CurrentPage is OwnKeyboardPage.Russian or OwnKeyboardPage.Kyrgyz or OwnKeyboardPage.English ? _window.View.CurrentPage : _letters;
        _window.View.StopRepeat();
        _window.Hide();
        _target = null;
        ReleaseHosts();
    }

    /// <summary>Закрыть окно клавиатуры совсем (выход из программы, тесты).</summary>
    public static void Close()
    {
        _watch?.Stop();
        _window?.Close();
        _window = null;
        _target = null;
        ReleaseHosts();
    }

    // ------------------------------------------------------------------ набор

    private static TextBox? Field()
    {
        if (_target is not { } target)
            return null;
        return TopLevel.GetTopLevel(target)?.FocusManager?.GetFocusedElement() as TextBox ?? target;
    }

    private static void TypeText(string text)
    {
        if (Field() is not { } box || !Usable(box))
            return;
        if (!box.IsFocused)
            box.Focus();
        // 2026-12-03 (живая проверка: щелчок по заполненной «Получено» и набор вставляли цифры в середину, 500 → 2500): в числовом поле первый набор после выбора
        // поля заменяет значение. Выделенную часть, стрелки, стирание и текст, поменявшийся физической клавиатурой, не трогаем.
        if (ReferenceEquals(box, _freshBox) && box.Text == _freshText && box.SelectionStart == box.SelectionEnd && IsNumeric(box))
            box.SelectAll();
        _freshBox = null;
        box.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = text, Source = box });
    }

    private static void MarkFresh(TextBox box)
    {
        _freshBox = box;
        _freshText = box.Text;
    }

    private static void PressKey(Key key)
    {
        if (Field() is not { } box || !Usable(box))
            return;
        if (!box.IsFocused)
            box.Focus();
        _freshBox = null; // стирают или двигают курсор — значение правят, а не набирают заново
        IsSending = true;
        try
        {
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = box });
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, Source = box });
        }
        finally
        {
            IsSending = false;
        }
    }

    // ------------------------------------------------------------------ место и жизнь окна

    private static void Place(Window host, TextBox box)
    {
        if (_window is null || !TryArea(host, out var area, out var scale))
            return;
        var height = OwnKeyboardLayout.HeightFor(area.Height / scale);
        var width = Math.Min(area.Width / scale, 1100);
        var heightPx = (int)Math.Round(height * scale);
        var widthPx = (int)Math.Round(width * scale);
        _window.Width = width;
        _window.Height = height;
        _window.Position = new PixelPoint(area.X + (area.Width - widthPx) / 2, area.Y + area.Height - heightPx);
        Occupied = new PixelRect(area.X, area.Y + area.Height - heightPx, area.Width, heightPx);
        KeepRealized(box);
        FitHost(host, area, scale);
        // поле всё ещё под клавиатурой (окно уже ужато) — прокручиваем его внутри окна
        host.UpdateLayout();
        var overlap = (box.PointToScreen(new Point(0, box.Bounds.Height)).Y - Occupied.Value.Y) / scale;
        if (overlap > 0)
            box.BringIntoView(new Rect(0, 0, box.Bounds.Width, box.Bounds.Height + overlap));
        else
            box.BringIntoView();
    }

    /// <summary>2026-12-03: поле в длинном списке (строки приёмки): окно ужимается над клавиатурой, нижняя строка уходит за край списка, и виртуализованный
    /// список убирал её вместе с полем — клавиатура тут же закрывалась. Строку с полем помечаем активной: такую список не убирает.</summary>
    private static void KeepRealized(TextBox box)
    {
        for (Visual child = box; child.GetVisualParent() is { } parent; child = parent)
            if (parent is VirtualizingStackPanel && child is InputElement row && parent.FindAncestorOfType<ItemsControl>() is { } list)
                KeyboardNavigation.SetTabOnceActiveElement(list, row);
    }

    private static bool TryArea(Window host, out PixelRect area, out double scale)
    {
        if (WorkingAreaForTests is { } fake)
        {
            area = fake;
            scale = 1.0;
            return true;
        }
        var screen = host.Screens.ScreenFromWindow(host) ?? host.Screens.Primary;
        area = screen?.WorkingArea ?? default;
        scale = screen is { Scaling: > 0 } ? screen.Scaling : 1.0;
        return screen is not null;
    }

    // ------------------------------------------------------------------ окно с полем — над клавиатурой

    /// <summary>Как было окно до клавиатуры — чтобы вернуть, когда она спрячется.</summary>
    private sealed record HostState(Thickness Padding, PixelPoint Position, SizeToContent SizeToContent, double Width, double Height, double MinHeight, double MaxHeight)
    {
        public bool Padded { get; set; }
        public bool Resized { get; set; }
    }

    private static readonly Dictionary<Window, HostState> Fitted = new();

    /// <summary>2026-12-03: окно на весь экран (касса, раздел) получает нижнее поле на высоту клавиатуры; окно-диалог поднимается, а если не помещается — ужимается
    /// по высоте (шапка и подвал с кнопками остаются, тело прокручивается). Окно оплаты, прилипшее к кассе, пересчитывает место само.</summary>
    private static void FitHost(Window host, PixelRect area, double scale)
    {
#if !NURANDROID
        if (Occupied is not { } keyboard)
            return;
        if (!Fitted.TryGetValue(host, out var state))
            Fitted[host] = state = new HostState(host.Padding, host.Position, host.SizeToContent, host.Width, host.Height, host.MinHeight, host.MaxHeight);
        if (host is IOwnKeyboardAware aware && aware.ArrangeForKeyboard())
            return;
        if (host.WindowState != WindowState.Normal || host.GetType().Name is "MainWindow" or "OwnerShellWindow" || FullscreenHelper.IsEmbedded(host))
        {
            var bottom = host.PointToScreen(default).Y + (int)Math.Round(host.ClientSize.Height * scale);
            var cover = Math.Max(0, bottom - keyboard.Y) / scale;
            state.Padded = true;
            host.Padding = new Thickness(state.Padding.Left, state.Padding.Top, state.Padding.Right, state.Padding.Bottom + cover);
            return;
        }
        var chrome = Views.Dialogs.DialogScreenFit.ChromeSize(host).Height;
        var frame = (int)Math.Round((host.ClientSize.Height + chrome) * scale);
        if (host.Position.Y + frame <= keyboard.Y)
            return;
        var (top, fitted) = OwnKeyboardLayout.FitAbove(host.Position.Y, frame, area.Y, keyboard.Y);
        state.Resized = true;
        if (fitted < frame)
        {
            var client = Math.Max(1, fitted / scale - chrome);
            var width = host.ClientSize.Width;
            host.SizeToContent = SizeToContent.Manual;
            host.Width = width;
            host.MinHeight = Math.Min(host.MinHeight, client);
            host.MaxHeight = client;
            host.Height = client;
        }
        host.Position = new PixelPoint(host.Position.X, top);
#endif
    }

    /// <summary>Клавиатуру спрятали — окна возвращаются как были.</summary>
    private static void ReleaseHosts()
    {
        Occupied = null;
        _freshBox = null;
#if !NURANDROID
        var fitted = Fitted.ToArray();
        Fitted.Clear();
        foreach (var (host, state) in fitted)
        {
            if (!host.IsVisible)
                continue;
            if (host is IOwnKeyboardAware aware && aware.ArrangeForKeyboard())
                continue;
            if (state.Padded)
                host.Padding = state.Padding;
            if (!state.Resized)
                continue;
            host.MaxHeight = state.MaxHeight;
            host.MinHeight = state.MinHeight;
            host.Width = state.Width;
            host.Height = state.Height;
            host.SizeToContent = state.SizeToContent;
            host.Position = state.Position;
        }
#endif
    }

    private static void Hook()
    {
        if (_hooked)
            return;
        _hooked = true;
        // фокус перешёл в другое поле (в том числе в новом диалоге) — клавиатура идёт за ним
        InputElement.GotFocusEvent.AddClassHandler<TextBox>((box, e) =>
        {
            if (!ReferenceEquals(e.Source, box) || !IsShown || ReferenceEquals(box, _target) || !Usable(box) || TopLevel.GetTopLevel(box) is not Window host)
                return;
            _target = box;
            MarkFresh(box);
            _window!.View.SetNumeric(IsNumeric(box));
            Dispatcher.UIThread.Post(() =>
            {
                if (IsShown && ReferenceEquals(_target, box))
                    Place(host, box);
            }, DispatcherPriority.Loaded);
        }, RoutingStrategies.Direct | RoutingStrategies.Bubble);
        // щелчок или касание по тому же полю — поле выбрано заново: следующий набор в числовом поле снова заменяет значение
        InputElement.PointerReleasedEvent.AddClassHandler<TextBox>((box, _) =>
        {
            if (IsShown && ReferenceEquals(box, _target))
                MarkFresh(box);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        // закрылось последнее окно программы — спрятанная клавиатура не должна держать программу запущенной
        Window.WindowClosedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is OwnKeyboardWindow)
                return;
#if !NURANDROID
            Fitted.Remove(window);
#endif
            Dispatcher.UIThread.Post(() =>
            {
                if (_window is not null && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                    && !desktop.Windows.Any(w => w is not OwnKeyboardWindow && w.IsVisible))
                    Close();
            });
        });
    }

    private static void StartWatch()
    {
        if (_watch is null)
        {
            _watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _watch.Tick += (_, _) => Check();
        }
        _watch.Start();
    }

    /// <summary>Поле пропало, окно с ним закрыто или ушло в фон, фокус ушёл с полей ввода — клавиатура прячется (после двух проверок подряд).</summary>
    internal static void Check()
    {
        if (!IsShown)
        {
            _watch?.Stop();
            return;
        }
        var host = _target is null ? null : TopLevel.GetTopLevel(_target) as Window;
        if (host is null || !host.IsVisible || host.WindowState == WindowState.Minimized)
        {
            Hide();
            return;
        }
        var lost = !host.IsActive || host.FocusManager?.GetFocusedElement() is not TextBox;
        _lostTicks = lost ? _lostTicks + 1 : 0;
        if (_lostTicks >= 2)
            Hide();
    }

    private static void DoNotActivate(Window window)
    {
        if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle() is not { } platform || platform.Handle == IntPtr.Zero
            || !string.Equals(platform.HandleDescriptor, "HWND", StringComparison.Ordinal))
            return;
        SetWindowLong(platform.Handle, GwlExStyle, GetWindowLong(platform.Handle, GwlExStyle) | WsExNoActivate | WsExToolWindow);
    }

    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000, WsExToolWindow = 0x00000080;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int index, int value);
}
