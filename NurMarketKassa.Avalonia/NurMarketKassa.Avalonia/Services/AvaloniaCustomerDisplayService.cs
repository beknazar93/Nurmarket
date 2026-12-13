using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views.Customer;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

public sealed record DisplayScreenOption(
    string Id,
    string DisplayName,
    PixelRect Bounds,
    PixelRect WorkingArea,
    bool IsPrimary)
{
    public string Label =>
        $"{DisplayName} — {Bounds.Width}×{Bounds.Height}{(IsPrimary ? Tr.T(" — основной", " — негизги", " — primary", " — ana", " — asosiy") : "")}";
}

public sealed record CustomerDisplayOpenResult(bool IsSuccess, string Message);

/// <summary>Owns the single, non-modal customer display window.</summary>
public sealed class AvaloniaCustomerDisplayService : ICustomerDisplayService, IDisposable
{
    private readonly CustomerDisplayStateService _state;
    private readonly CustomerDisplayViewModel _viewModel;
    private CustomerDisplayWindow? _window;
    private bool _closedManually;
    private bool _closingInternally;
    private bool _requiresSecondaryScreen;
    // 2026-10-27 (приёмка Opus 26.10, Д-5): экран покупателя не открылся при запуске и позже пропал, а журнал молчал.
    // Теперь каждое открытие/скрытие/закрытие пишет причину в журнал (CUSTOMER_DISPLAY), а сторож раз в 30 с возвращает окно,
    // если оно должно быть открыто (включено в настройках, сеанс активен, кассир не закрывал сам), а второй монитор есть.
    private WeakReference<Window>? _owner;
    private bool _sessionActive;
    private bool _userClosing;
    private DispatcherTimer? _watchdog;
    private int _watchdogRestores;
    /// <summary>Для проверки в стенде: подмена списка экранов Windows (в боевой работе null).</summary>
    internal static Func<Window, IReadOnlyList<Screen>?>? ScreensOverride;

    private static IReadOnlyList<Screen>? ScreensOf(Window owner) => ScreensOverride is { } over ? over(owner) : owner.Screens?.All;

    private static void Log(string message) => PosLogger.Log(message, "CUSTOMER_DISPLAY");

    public AvaloniaCustomerDisplayService(
        CustomerDisplayStateService state,
        CustomerDisplayViewModel viewModel)
    {
        _state = state;
        _viewModel = viewModel;
        // 2026-12-10: маленький экран Sunmi T2 mini (LED 128×40) следит за тем же состоянием; без платформенного порта (не Android/Sunmi) ничего не делает.
        NurMarketKassa.Services.Hardware.SunmiLcdService.Attach(state);
        // 2026-11-11 (живой показ 1.17.85, Д-6): в журнал — каким путём закрыли (раньше одна общая строка «Esc, кнопка или настройки»).
        _viewModel.CloseRequested = () => _ = CloseAsync(true, "Esc или ✕ на самом экране покупателя");
    }

    public bool IsOpen => _window?.IsVisible == true;
    public bool IsDisplayVisible => IsOpen;

    /// <summary>2026-12-04 (настройки, этап 1, А5): окно покупателя показали, спрятали или закрыли — кнопка «Показать на мониторе / Скрыть» меняет подпись.</summary>
    public event Action? VisibilityChanged;

    /// <summary>Automatic open. A manual close suppresses it for the current session.</summary>
    public void Show()
    {
        if (_closedManually)
            return;
        if (!CustomerDisplayGate.Active)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (TryGetMainWindow() is { } owner)
                OpenForSession(owner);
        });
    }

    public void Hide()
    {
        _state.Hide();
        Log("Скрыт по запросу программы (Hide).");
        Dispatcher.UIThread.Post(() =>
        {
            CaptureWindowBounds();
            _window?.Hide();
        });
    }

    public void UpdateCart(CustomerDisplayCartSnapshot snapshot) => _state.UpdateCart(snapshot);

    public void SetPaymentStatus(CustomerDisplayPaymentStatus status, string? message = null) =>
        _state.SetPaymentStatus(status, message);

    public void SetSelectedBankQrPath(string? qrPath) => _state.SetSelectedBankQrPath(qrPath);

    public void SetQrAmount(double? amount) => _state.SetQrAmount(amount); // 2026-11-05 (ревью п. 17)

    /// <summary>2026-11-12 (жалоба тестера «не генерируется QR для кассовой стороны, сделать QR побольше для 1 экрана»): QR видит покупатель на своём экране —
    /// окно экрана покупателя видно (не предпросмотр), стоит на НЕосновном мониторе и в нём включён «QR оплаты». Один монитор, «Дублировать» в Windows,
    /// окно покупателя на основном мониторе или закрыто — false: окно оплаты показывает QR крупно у кассира.</summary>
    public bool ShowsPaymentQrToCustomer
    {
        get
        {
            try
            {
                if (OperatingSystem.IsAndroid() || _window is not { IsVisible: true } window
                    || _viewModel.IsPreviewMode || !_viewModel.Settings.ShowPaymentQr)
                    return false;
                var screens = ScreensOf(window);
                var screen = screens?.FirstOrDefault(s => s.Bounds.Contains(window.Position));
                return screen is { IsPrimary: false };
            }
            catch (Exception ex)
            {
                Log($"Проверка «QR на экране покупателя» не удалась: {ex.Message}");
                return false;
            }
        }
    }

    public Task OpenAsync()
    {
        OpenManually();
        return Task.CompletedTask;
    }

    public Task CloseAsync() => CloseAsync(true, "запрос программы (CloseAsync)");

    public Task ApplySettingsAsync()
    {
        ApplySettings(UserPreferences.Instance.CustomerDisplay);
        return Task.CompletedTask;
    }

    public Task MoveToConfiguredScreenAsync()
    {
        if (_window is not null)
            ApplyWindowPlacement(
                _window,
                UserPreferences.Instance.CustomerDisplay,
                _requiresSecondaryScreen);
        return Task.CompletedTask;
    }

    /// <summary>2026-09-26, «у стартов исправить отображение цены на заднем экране»: в магазине
    /// касса писала «Второй монитор не найден». У POS-моноблоков с задним экраном Windows часто
    /// стоит в режиме «Дублировать» — тогда экран для Windows один, и покупатель видит копию экрана
    /// кассира. Это видно по текущей схеме экранов Windows (topology = clone).</summary>
    public static bool IsWindowsDisplayCloned()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            const uint QdcDatabaseCurrent = 0x00000004;
            const int TopologyClone = 0x00000002;
            if (GetDisplayConfigBufferSizes(QdcDatabaseCurrent, out var paths, out var modes) != 0)
                return false;

            // DISPLAYCONFIG_PATH_INFO — 72 байта, DISPLAYCONFIG_MODE_INFO — 64; с запасом.
            var pathBuffer = System.Runtime.InteropServices.Marshal.AllocHGlobal((int)Math.Max(1, paths) * 128);
            var modeBuffer = System.Runtime.InteropServices.Marshal.AllocHGlobal((int)Math.Max(1, modes) * 128);
            try
            {
                return QueryDisplayConfig(QdcDatabaseCurrent, ref paths, pathBuffer, ref modes, modeBuffer, out var topology) == 0
                       && topology == TopologyClone;
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeHGlobal(pathBuffer);
                System.Runtime.InteropServices.Marshal.FreeHGlobal(modeBuffer);
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Проверка режима экранов Windows не удалась: {ex.Message}", "CUSTOMER_DISPLAY");
            return false;
        }
    }

    /// <summary>Переключает Windows в «Расширить эти экраны» (как Win+P → «Расширить»).</summary>
    public static bool TryExtendWindowsDisplays()
    {
        try
        {
            var exe = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "DisplaySwitch.exe");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "/extend") { UseShellExecute = false })?.Dispose();
            PosLogger.Log("Экраны Windows переключены в режим «Расширить» по согласию кассира.", "CUSTOMER_DISPLAY");
            return true;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Не удалось переключить экраны в «Расширить»: {ex.Message}", "CUSTOMER_DISPLAY");
            return false;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, IntPtr pathArray,
        ref uint numModeInfoArrayElements, IntPtr modeInfoArray, out int currentTopologyId);

    /// <summary>2026-10-27: reason — почему открываем («запуск кассы», «смена экранов», «открытие смены»); итог каждого открытия пишется в журнал.</summary>
    public CustomerDisplayOpenResult OpenForSession(Window owner, string reason = "")
    {
        // Сеанс начался: если второго монитора пока нет (Windows поднимает его позже запуска кассы), сторож откроет окно, когда он появится.
        if (CustomerDisplayGate.Active)
        {
            _sessionActive = true;
            _closedManually = false;
        }
        var result = OpenOnSecondaryScreen(owner, respectEnabledSetting: true);
        Log($"Открытие ({(reason.Length == 0 ? "сеанс" : reason)}): {(result.IsSuccess ? "успех" : "не открыт")} — {result.Message}");
        if (CustomerDisplayGate.Active)
            StartWatchdog(owner);
        return result;
    }

    public CustomerDisplayOpenResult TestSecondaryScreen(Window owner) =>
        OpenOnSecondaryScreen(owner, respectEnabledSetting: false);

    private CustomerDisplayOpenResult OpenOnSecondaryScreen(
        Window owner,
        bool respectEnabledSetting)
    {
        var preferences = UserPreferences.Instance;
        if (respectEnabledSetting && !CustomerDisplayGate.Active)
            return new CustomerDisplayOpenResult(false, Tr.T("Экран покупателя отключён в настройках.", "Сатып алуучунун экраны жөндөөлөрдө өчүрүлгөн.", "The customer display is turned off in settings.", "Müşteri ekranı ayarlarda kapalı.", "Xaridor ekrani sozlamalarda o'chirilgan."));

        var secondaryScreens = GetScreens(owner).Where(screen => !screen.IsPrimary).ToList();
        if (secondaryScreens.Count == 0)
        {
            _state.Hide();
            if (_window is { IsVisible: true } && _requiresSecondaryScreen)
            {
                _window.Hide();
                Log("Скрыто: второй монитор пропал (спящий режим монитора или отключение) — вернётся, когда он появится.");
            }
            return new CustomerDisplayOpenResult(
                false,
                IsWindowsDisplayCloned()
                    ? Tr.T("Задний экран повторяет экран кассы (Windows: «Дублировать эти экраны») — покупатель видит экран кассира, а не цену. Нужен режим «Расширить эти экраны».", "Арткы экран кассанын экранын кайталайт (Windows: «Дублировать эти экраны») — сатып алуучу бааны эмес, кассирдин экранын көрөт. «Расширить эти экраны» режими керек.", "The rear screen mirrors the till screen (Windows: “Duplicate these displays”) — the customer sees the cashier's screen instead of the price. “Extend these displays” mode is required.", "Arka ekran kasa ekranını yansıtıyor (Windows: «Bu ekranları çoğalt») — müşteri fiyatı değil, kasiyerin ekranını görüyor. «Bu ekranları genişlet» modu gerekli.", "Orqa ekran kassa ekranini takrorlayapti (Windows: «Bu ekranlarni takrorlash») — xaridor narxni emas, kassir ekranini ko'radi. «Bu ekranlarni kengaytirish» rejimi kerak.")
                    : Tr.T("Второй монитор не найден. Экран покупателя не открыт поверх кассы.", "Экинчи монитор табылган жок. Сатып алуучунун экраны кассанын үстүнө ачылган жок.", "Second monitor not found. The customer display wasn't opened on top of the till.", "İkinci monitör bulunamadı. Müşteri ekranı kasa ekranının üzerinde açılmadı.", "Ikkinchi monitor topilmadi. Xaridor ekrani kassa ustida ochilmadi."));
        }

        var settings = preferences.CustomerDisplay.Clone();
        var target = secondaryScreens.FirstOrDefault(screen => screen.Id == settings.SelectedScreenId)
                     ?? secondaryScreens[0];
        settings.SelectedScreenId = target.Id;

        if (!string.Equals(
                preferences.CustomerDisplay.SelectedScreenId,
                target.Id,
                StringComparison.Ordinal))
        {
            preferences.CustomerDisplay.SelectedScreenId = target.Id;
            preferences.SaveToDisk();
        }

        _closedManually = false;
        _sessionActive = true;
        _state.Show();
        EnsureWindowVisible(false, settings, requireSecondaryScreen: true);
        return IsOpen
            ? new CustomerDisplayOpenResult(
                true,
                Tr.T($"Экран покупателя открыт на «{target.DisplayName}» ({target.Bounds.Width}×{target.Bounds.Height}).", $"Сатып алуучунун экраны «{target.DisplayName}» мониторунда ачылды ({target.Bounds.Width}×{target.Bounds.Height}).", $"Customer display opened on “{target.DisplayName}” ({target.Bounds.Width}×{target.Bounds.Height}).", $"Müşteri ekranı açıldı: «{target.DisplayName}» ({target.Bounds.Width}×{target.Bounds.Height}).", $"Xaridor ekrani ochildi: «{target.DisplayName}» ({target.Bounds.Width}×{target.Bounds.Height})."))
            : new CustomerDisplayOpenResult(false, Tr.T("Не удалось открыть экран покупателя.", "Сатып алуучунун экранын ачуу мүмкүн болгон жок.", "Could not open the customer display.", "Müşteri ekranı açılamadı.", "Xaridor ekranini ochib bo'lmadi."));
    }

    public void CloseForSession()
    {
        // Сеанс закончился (смена закрыта / окно кассы закрыто): сторож окно не возвращает, пока сеанс не откроют снова.
        _sessionActive = false;
        Log("Закрыт: сеанс кассы закончился (смена закрыта или окно кассы закрыто).");
        _ = CloseAsync(false);
    }

    public void OpenManually()
    {
        _closedManually = false;
        _state.Show();
        Dispatcher.UIThread.Post(() => EnsureWindowVisible(false, requireSecondaryScreen: false));
    }

    public void ShowManually()
    {
        _closedManually = false;
        _state.Show();
        Dispatcher.UIThread.Post(() =>
        {
            EnsureWindowVisible(false, requireSecondaryScreen: false);
            if (_window is null)
                return;
            ApplyWindowPlacement(_window, UserPreferences.Instance.CustomerDisplay, false);
            _window.Activate();
        });
    }

    public Task CloseAsync(bool closedManually) => CloseAsync(closedManually, null);

    /// <summary>2026-11-11 (Д-6): <paramref name="how"/> — каким путём закрыто вручную (Ctrl+M/«Экран», Esc на экране покупателя, настройки) — пишется в журнал.</summary>
    public Task CloseAsync(bool closedManually, string? how)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => _ = CloseAsync(closedManually, how));
            return Task.CompletedTask;
        }

        _closedManually = closedManually;
        if (closedManually)
        {
            _sessionActive = false;
            Log($"Закрыт вручную ({how ?? "кнопка «Экран», Esc или настройки"}) — сам не откроется до следующего запуска/смены.");
        }
        _state.Hide();
        CaptureWindowBounds();
        var window = _window;
        if (window is null)
            return Task.CompletedTask;

        _closingInternally = true;
        _window = null;
        window.Close();
        _closingInternally = false;
        return Task.CompletedTask;
    }

    public IReadOnlyList<DisplayScreenOption> GetScreens(Window owner)
    {
        var screens = ScreensOf(owner);
        if (screens is null)
            return [];

        var result = new List<DisplayScreenOption>(screens.Count);
        for (var i = 0; i < screens.Count; i++)
        {
            var screen = screens[i];
            var name = string.IsNullOrWhiteSpace(screen.DisplayName) ? Tr.T($"Монитор {i + 1}", $"Монитор {i + 1}", $"Monitor {i + 1}", $"Monitör {i + 1}", $"Monitor {i + 1}") : screen.DisplayName!;
            result.Add(new DisplayScreenOption(
                BuildScreenId(screen), name, screen.Bounds, screen.WorkingArea, screen.IsPrimary));
        }
        return result;
    }

    public string Preview(CustomerDisplaySettings settings)
    {
        _closedManually = false;
        settings.Normalize();
        EnsureWindowVisible(true, settings, requireSecondaryScreen: false);
        _window?.Activate();
        if (_window is null)
            return Tr.T("Не удалось открыть экран покупателя.", "Сатып алуучунун экранын ачуу мүмкүн болгон жок.", "Could not open the customer display.", "Müşteri ekranı açılamadı.", "Xaridor ekranini ochib bo'lmadi.");
        var target = ResolveTarget(_window, settings, out _, out var warning);
        return target.Label + (string.IsNullOrEmpty(warning) ? "" : $". {warning}");
    }

    /// <summary>2026-12-04 (настройки, этап 1, А5): редактор экрана покупателя закрыт после «Посмотреть на мониторе» — образец чека у покупателя не остаётся:
    /// было открыто — возвращается обычный показ, не было — окно закрывается (не как «закрыт вручную»).</summary>
    public void EndPreview(bool wasOpen)
    {
        if (_window is null || !_viewModel.IsPreviewMode)
            return; // уже закрыли Esc или «Сохранить» вернуло обычный показ
        if (wasOpen)
            EnsureWindowVisible(false, requireSecondaryScreen: false);
        else
            _ = CloseAsync(false);
    }

    public string ApplySettings(CustomerDisplaySettings settings)
    {
        settings.Normalize();
        UserPreferences.Instance.CustomerDisplay = settings.Clone();
        UserPreferences.Instance.SaveToDisk();

        if (!settings.IsEnabled)
        {
            if (_state.CurrentStatus == CustomerDisplayPaymentStatus.Processing)
                return Tr.T("Настройки сохранены. Монитор закроется после завершения оплаты.", "Жөндөөлөр сакталды. Монитор төлөм бүткөндөн кийин жабылат.", "Settings saved. The monitor will close once the payment is complete.", "Ayarlar kaydedildi. Monitör ödeme tamamlandıktan sonra kapanacak.", "Sozlamalar saqlandi. Monitor to'lov tugagandan keyin yopiladi.");
            _ = CloseAsync(false);
            return Tr.T("Монитор покупателя отключён.", "Сатып алуучунун монитору өчүрүлдү.", "Customer monitor turned off.", "Müşteri monitörü kapatıldı.", "Xaridor monitori o'chirildi.");
        }

        if (_window is { IsVisible: true })
        {
            _window.SetPreviewMode(false);
            _window.ApplySettings(settings);
            ApplyWindowPlacement(_window, settings, _requiresSecondaryScreen);
        }
        return Tr.T("Настройки применены.", "Жөндөөлөр колдонулду.", "Settings applied.", "Ayarlar uygulandı.", "Sozlamalar qo'llandi.");
    }

    public void CloseDisplay() => _ = CloseAsync(true, "кнопка «Закрыть» в настройках экрана покупателя");

    /// <summary>Вид кассы или её тема поменялись (2026-09-28): экран покупателя перестраивается
    /// сразу — вид «как у кассы» и цвета «как тема кассы» берутся в момент перерисовки. Если окно
    /// закрыто, модель всё равно обновляется: при открытии оно уже будет в нужном виде.</summary>
    public void RefreshStyle()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RefreshStyle);
            return;
        }

        try
        {
            _viewModel.RefreshPresentation();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Экран покупателя не перестроился: {ex.Message}", "CUSTOMER_DISPLAY");
        }
    }

    private void CaptureWindowBounds()
    {
        if (_window is null ||
            UserPreferences.Instance.CustomerDisplay.WindowMode != CustomerDisplayWindowMode.Windowed)
            return;
        var settings = UserPreferences.Instance.CustomerDisplay;
        settings.WindowX = _window.Position.X;
        settings.WindowY = _window.Position.Y;
        settings.WindowWidth = _window.Width;
        settings.WindowHeight = _window.Height;
        settings.Normalize();
        UserPreferences.Instance.SaveToDisk();
    }

    private void EnsureWindowVisible(
        bool preview,
        CustomerDisplaySettings? suppliedSettings = null,
        bool requireSecondaryScreen = false)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() =>
                EnsureWindowVisible(preview, suppliedSettings, requireSecondaryScreen));
            return;
        }

        try
        {
            _requiresSecondaryScreen = requireSecondaryScreen;
            var settings = (suppliedSettings ?? UserPreferences.Instance.CustomerDisplay).Clone();
            settings.Normalize();
            if (_window is null)
            {
                var window = new CustomerDisplayWindow(_viewModel) { ShowActivated = false }; // 2026-10-30: экран покупателя не отбирает фокус у модалки
                _window = window;
                window.Screens.Changed += OnScreensChanged;
                // 2026-11-11 (живой показ 1.17.85, Д-6: экран покупателя «закрылся сам» через 21 с после запуска, в журнале «Закрыт вручную»; перед этим закрылась
                // модалка кассы): после закрытия модалки Windows мог сделать активным окно экрана покупателя (оно поверх всех на втором мониторе) — и следующий Esc
                // кассира уходил ему и закрывал его. Теперь экран покупателя на втором мониторе активность сразу возвращает окну кассы; Esc на нём закрывает
                // только в режиме предпросмотра (CustomerDisplayWindow.OnKeyDown).
                window.Activated += (_, _) =>
                {
                    if (!_requiresSecondaryScreen || _viewModel.IsPreviewMode)
                        return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (ReferenceEquals(_window, window) && window.IsActive && KassaWindowToActivate(window) is { } kassa)
                        {
                            Log($"Окно экрана покупателя стало активным — активность возвращена окну {kassa.GetType().Name}.");
                            kassa.Activate();
                        }
                    }, DispatcherPriority.Background);
                };
                window.Closing += (_, e) =>
                {
                    // 2026-10-27: причина закрытия в журнал. Кнопка закрытия окна (режим «в окне») — решение кассира;
                    // закрытие системой (выключение, завершение программы) ручным не считаем — сторож вернёт окно.
                    if (_closingInternally)
                        return;
                    _userClosing = e.CloseReason == WindowCloseReason.WindowClosing;
                    Log($"Окно закрывается не программой кассы: причина {e.CloseReason}.");
                };
                window.PropertyChanged += (_, e) =>
                {
                    if (e.Property == Avalonia.Visual.IsVisibleProperty)
                        VisibilityChanged?.Invoke();
                };
                window.Closed += (_, _) =>
                {
                    window.Screens.Changed -= OnScreensChanged;
                    if (ReferenceEquals(_window, window))
                        _window = null;
                    if (!_closingInternally && _userClosing)
                    {
                        _closedManually = true;
                        _sessionActive = false;
                    }
                    _userClosing = false;
                    VisibilityChanged?.Invoke();
                };
            }

            _window.SetPreviewMode(preview);
            _window.ApplySettings(settings);
            ApplyWindowPlacement(_window, settings, requireSecondaryScreen);
            if (!_window.IsVisible)
            {
                _window.Show();
                Log($"Окно показано (экран {settings.SelectedScreenId}, режим {settings.WindowMode}).");
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CustomerDisplay EnsureWindowVisible failed: {ex}", "CUSTOMER_DISPLAY");
        }
    }

    private static void ApplyWindowPlacement(
        Window window,
        CustomerDisplaySettings settings,
        bool requireSecondaryScreen)
    {
        var target = ResolveTarget(
            window,
            settings,
            out var screen,
            out _,
            requireSecondaryScreen);
        settings.SelectedScreenId = target.Id;
        var safePrimaryFallback = target.IsPrimary &&
                                  settings.WindowMode != CustomerDisplayWindowMode.Windowed;
        var mode = safePrimaryFallback
            ? CustomerDisplayWindowMode.Windowed
            : settings.WindowMode;
        var area = mode == CustomerDisplayWindowMode.FullScreen ? screen.Bounds : screen.WorkingArea;

        window.ShowInTaskbar = !requireSecondaryScreen;
        window.Topmost = settings.KeepCustomerDisplayOnTop && !target.IsPrimary;
        window.WindowState = WindowState.Normal;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = area.TopLeft;

        if (mode == CustomerDisplayWindowMode.Windowed)
        {
            window.SystemDecorations = SystemDecorations.Full;
            window.CanResize = true;
            var maxWidth = area.Width / screen.Scaling;
            var maxHeight = area.Height / screen.Scaling;
            var width = Math.Clamp(settings.WindowWidth ?? 1000, Math.Min(640, maxWidth), maxWidth);
            var height = Math.Clamp(settings.WindowHeight ?? 700, Math.Min(480, maxHeight), maxHeight);
            window.Width = width;
            window.Height = height;
            window.Position = !safePrimaryFallback && settings.WindowX.HasValue && settings.WindowY.HasValue
                ? new PixelPoint(settings.WindowX.Value, settings.WindowY.Value)
                : new PixelPoint(
                    area.X + Math.Max(0, (area.Width - (int)(width * screen.Scaling)) / 2),
                    area.Y + Math.Max(0, (area.Height - (int)(height * screen.Scaling)) / 2));
            return;
        }

        // Borderless normal window: avoids exclusive/kiosk-like fullscreen behavior.
        window.SystemDecorations = SystemDecorations.None;
        window.CanResize = false;
        window.Width = area.Width / screen.Scaling;
        window.Height = area.Height / screen.Scaling;
    }

    private static DisplayScreenOption ResolveTarget(
        Window window,
        CustomerDisplaySettings settings,
        out Screen screen,
        out string warning,
        bool requireSecondaryScreen = false)
    {
        var screens = ScreensOf(window) ??
                      throw new InvalidOperationException("Список мониторов недоступен.");
        var options = new List<(DisplayScreenOption option, Screen screen)>(screens.Count);
        for (var i = 0; i < screens.Count; i++)
        {
            var item = screens[i];
            var name = string.IsNullOrWhiteSpace(item.DisplayName) ? Tr.T($"Монитор {i + 1}", $"Монитор {i + 1}", $"Monitor {i + 1}", $"Monitör {i + 1}", $"Monitor {i + 1}") : item.DisplayName!;
            options.Add((new DisplayScreenOption(
                BuildScreenId(item), name, item.Bounds, item.WorkingArea, item.IsPrimary), item));
        }

        var selected = options.FirstOrDefault(x =>
            x.option.Id == settings.SelectedScreenId
            && (!requireSecondaryScreen || !x.option.IsPrimary));
        warning = "";
        if (selected.option is null)
        {
            selected = options.FirstOrDefault(x => !x.option.IsPrimary);
            if (requireSecondaryScreen && selected.option is null)
                throw new InvalidOperationException(
                    "Второй монитор отключён. Экран покупателя закрыт, чтобы не перекрывать кассу.");
            if (selected.option is null)
                selected = options.First();
            if (!string.IsNullOrWhiteSpace(settings.SelectedScreenId))
                warning = Tr.T("Выбранный ранее экран не найден; использован доступный экран", "Мурда тандалган экран табылган жок; жеткиликтүү экран колдонулду", "The previously selected screen was not found; an available screen was used", "Önceden seçilen ekran bulunamadı; mevcut bir ekran kullanıldı", "Avval tanlangan ekran topilmadi; mavjud ekran ishlatildi");
        }

        if (selected.option.IsPrimary && !options.Any(x => !x.option.IsPrimary))
            warning = Tr.T("Внешний монитор не найден. Экран покупателя открыт в безопасном оконном режиме", "Тышкы монитор табылган жок. Сатып алуучунун экраны коопсуз терезе режиминде ачылды", "External monitor not found. The customer display opened in safe windowed mode", "Harici monitör bulunamadı. Müşteri ekranı güvenli pencere modunda açıldı", "Tashqi monitor topilmadi. Xaridor ekrani xavfsiz oyna rejimida ochildi");

        screen = selected.screen;
        return selected.option;
    }

    private static string BuildScreenId(Screen screen)
    {
        var name = string.IsNullOrWhiteSpace(screen.DisplayName) ? "unnamed" : screen.DisplayName!.Trim();
        var bounds = screen.Bounds;
        return $"display:{name}:{bounds.X}:{bounds.Y}:{bounds.Width}x{bounds.Height}";
    }

    private void OnScreensChanged(object? sender, EventArgs e)
    {
        if (_window is not { IsVisible: true })
            return;
        try
        {
            ApplyWindowPlacement(
                _window,
                UserPreferences.Instance.CustomerDisplay,
                _requiresSecondaryScreen);
            UserPreferences.Instance.SaveToDisk();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Customer display screen change fallback failed (окно закрыто, сторож вернёт при появлении монитора): {ex}", "CUSTOMER_DISPLAY");
            _ = CloseAsync(false);
        }
    }

    /// <summary>2026-10-27: сторож. Раз в 30 с: если экран покупателя должен быть открыт, но окна нет (пропало при сне монитора,
    /// не открылось при запуске, закрылось системой) и второй монитор виден — открывает снова и пишет в журнал, что нашёл.</summary>
    private void StartWatchdog(Window owner)
    {
        _owner = new WeakReference<Window>(owner);
        if (_watchdog is not null)
            return;
        // первая проверка через 5 с (запуск с ярлыка: окно кассы ещё разворачивается), дальше раз в 30 с
        _watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _watchdog.Tick += (_, _) =>
        {
            _watchdog.Interval = TimeSpan.FromSeconds(30);
            WatchdogTick();
        };
        _watchdog.Start();
    }

    internal bool WatchdogTick()
    {
        try
        {
            if (!_sessionActive || _closedManually || IsOpen || !CustomerDisplayGate.Active)
                return false;
            if (_owner is null || !_owner.TryGetTarget(out var owner))
                return false;
            if (!GetScreens(owner).Any(screen => !screen.IsPrimary))
                return false;

            var result = OpenOnSecondaryScreen(owner, respectEnabledSetting: true);
            _watchdogRestores++;
            Log($"Сторож вернул окно (раз {_watchdogRestores}): {(result.IsSuccess ? "успех" : "не вышло")} — {result.Message}");
            return result.IsSuccess;
        }
        catch (Exception ex)
        {
            Log($"Сторож экрана покупателя: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        _watchdog?.Stop();
        _watchdog = null;
        _viewModel.CloseRequested = null;
        _ = CloseAsync(false);
    }

    /// <summary>2026-11-11 (Д-6): окно программы, которому вернуть активность вместо экрана покупателя: последнее показанное видимое окно (модалка, если открыта), иначе главное.</summary>
    private static Window? KassaWindowToActivate(Window customerWindow)
    {
#if NURANDROID
        return null;
#else
        if (Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            return null;
        return desktop.Windows.LastOrDefault(w => w.IsVisible && !ReferenceEquals(w, customerWindow) && w is not CustomerDisplayWindow)
               ?? (desktop.MainWindow is { IsVisible: true } main && !ReferenceEquals(main, customerWindow) ? main : null);
#endif
    }

    private static Window? TryGetMainWindow() =>
        (Application.Current?.ApplicationLifetime as
#if NURANDROID
            NurMarketKassa.IClassicDesktopStyleApplicationLifetime) // 2026-10-04: Android-касса, окна-слои
#else
            Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)
#endif
        ?.MainWindow;
}
