using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using Avalonia;
using Avalonia.Win32;
using Velopack;

namespace NurMarketKassa.AvaloniaHost;

internal static class Program
{
    // Именованный мьютекс на весь компьютер — второй запуск кассы должен быть невозможен
    // (кассир случайно открывает второй ярлык поверх уже работающего, получаются два
    // процесса с двумя корзинами/сменами одновременно). Поле — иначе GC может собрать
    // и освободить мьютекс до выхода из Main, и проверка перестанет работать.
    private static Mutex? _singleInstanceMutex;

    [STAThread]
    public static void Main(string[] args)
    {
        // 2026-10-29: macOS — данные кассы в ~/Library/Application Support/NurMarketKassa (а не ~/.config и ~/.local/share).
        // Должно быть выполнено до первого обращения к путям данных.
        UseMacApplicationSupportFolder();

        // Must run first, before any other startup logic: on install/update/uninstall,
        // Velopack relaunches the exe with special flags to create/remove shortcuts etc.,
        // and this handles + exits on those without ever reaching the Avalonia UI.
        // Программа владельца ставится вместе с кассой (тот же exe с ключом --owner): её ярлык
        // появляется при установке и при обновлении, уходит при удалении (см. OwnerShortcuts).
        VelopackApp.Build()
            // 2026-09-30: при установке — выбор «обе программы / только касса»; 2026-12-04: решается после первого входа по тарифу (OwnerShortcutFlow).
            .OnAfterInstallFastCallback(_ => NurMarketKassa.AvaloniaHost.Services.OwnerShortcuts.MarkInstallChoicePending())
            .OnAfterUpdateFastCallback(_ => NurMarketKassa.AvaloniaHost.Services.OwnerShortcuts.EnsureCreated(evenIfCreatedBefore: false))
            .OnBeforeUninstallFastCallback(_ => NurMarketKassa.AvaloniaHost.Services.OwnerShortcuts.Remove())
            .Run();

        // Касса или программа владельца — до любых путей к данным и общесистемных имён (AppMode).
        NurMarketKassa.Services.AppMode.Initialize(args);

        // 2026-11-05 (аудит №4, Л4-01): стенд, подменивший APPDATA/LOCALAPPDATA без NURMARKET_DATA_ROOT, писал бы в НАСТОЯЩИЕ данные кассы
        // (.NET подмену не видит). Отказываемся стартовать до любых путей к данным: ничего не читаем и не стираем.
        if (NurMarketKassa.Services.AppPaths.CheckStandIsolation() is { } isolationProblem)
        {
            try { NurMarketKassa.Services.PosLogger.Log("Запуск отменён: " + isolationProblem, "ERROR"); }
            catch { /* журнал недоступен — код выхода 3 и stderr остаются */ }
            // Окно сообщения не показываем: скрипт стенда повис бы на нём; причина — в журнале и в stderr, код выхода 3.
            Console.Error.WriteLine(isolationProblem);
            Environment.ExitCode = 3;
            return;
        }

        // У программы владельца своё имя: на одном компьютере с кассой они не должны мешать друг другу.
        // 2026-11-06 (В11, шаг 22, Н-13): Local\ вместо Global\ — замок на сеанс Windows: второй пользователь ПК (быстрое переключение) не блокирует чужую кассу,
        // обычному пользователю не нужно право на глобальные объекты.
        _singleInstanceMutex = new Mutex(initiallyOwned: true,
            @"Local\NurMarketKassa-SingleInstance" + NurMarketKassa.Services.AppMode.InstanceSuffix, out var createdNew);
        // 2026-11-05 (аудит №3, Р3-02): «--close-quiet» — просьба к работающей программе закрыться БЕЗ вопросов («Смена не закрыта»,
        // «Сохранить и выйти?»); смена остаётся открытой. Для установщика/скрипта обновления вместо CloseMainWindow. Если никто не работает — просто выходим.
        var closeQuiet = Array.Exists(args, a => string.Equals(a, "--close-quiet", StringComparison.OrdinalIgnoreCase));
        if (closeQuiet)
        {
            if (!createdNew)
                TrySignalEvent(QuietCloseEventName);
            return;
        }

        if (!createdNew)
        {
            // Касса уже работает. Раньше здесь показывалось «Касса уже запущена, проверьте
            // панель задач» и всё — а если кассир свернул её на рабочий стол или она ушла в
            // трей, вернуть её было НЕЧЕМ: ярлык каждый раз отвечал тем же сообщением
            // (живой случай владельца 2026-09-22). Теперь второй запуск будит первый и молча
            // закрывается — для кассира ярлык просто возвращает кассу на экран.
            if (TrySignalExistingInstance())
                return;

            ShowAlreadyRunningMessage();
            return;
        }

        StartShowRequestListener();

        // 2026-12-04: до входа (тариф неизвестен) ярлык программы владельца не спрашиваем и не создаём — это делает OwnerShortcutFlow после входа
        // (в том числе досоздаёт не сделанный хуком установки, жалоба 30.09); здесь — только перенос ярлыков со старыми названиями.
        NurMarketKassa.AvaloniaHost.Services.OwnerShortcuts.EnsureOnStartup();

        // 2026-11-11: режим отрисовки Windows (настройка «Режим отрисовки») — до построения окна: решение, маркер аварийного отката, строка в журнал.
        NurMarketKassa.AvaloniaHost.Services.RenderModeSettings.PrepareAtStartup(IsLowPerformanceModeEnabled());

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            _singleInstanceMutex.ReleaseMutex();
        }
    }

    /// <summary>2026-10-29: .NET на macOS даёт ApplicationData=~/.config и LocalApplicationData=~/.local/share (правила XDG).
    /// Подменяем XDG-переменные процесса на ~/Library/Application Support — так весь код кассы, берущий
    /// SpecialFolder.ApplicationData / LocalApplicationData, пишет в привычную для Mac папку без правок в сотне мест.</summary>
    private static void UseMacApplicationSupportFolder()
    {
        if (!OperatingSystem.IsMacOS())
            return;
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(home))
                return;
            var support = Path.Combine(home, "Library", "Application Support");
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")))
                Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", support);
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XDG_DATA_HOME")))
                Environment.SetEnvironmentVariable("XDG_DATA_HOME", support);
        }
        catch
        {
            // останутся стандартные папки .NET
        }
    }

    /// <summary>Имя общесистемного сигнала «покажись». Отдельно от мьютекса: мьютекс отвечает
    /// на вопрос «кто-то уже работает?», а это — способ попросить того, кто работает, показаться.</summary>
    private static string ShowRequestEventName => @"Local\NurMarketKassa-ShowRequest" + NurMarketKassa.Services.AppMode.InstanceSuffix;

    /// <summary>Просит уже работающую кассу показать окно. false — сигнал передать не удалось
    /// (старая версия без слушателя, либо запрет на именованные объекты), тогда вызывающий
    /// показывает прежнее сообщение.</summary>
    private static bool TrySignalExistingInstance() => TrySignalEvent(ShowRequestEventName);

    /// <summary>2026-11-05 (Р3-02): имя сигнала «закройся тихо» (см. --close-quiet).</summary>
    private static string QuietCloseEventName => @"Local\NurMarketKassa-QuietClose" + NurMarketKassa.Services.AppMode.InstanceSuffix;

    private static bool TrySignalEvent(string name)
    {
        try
        {
            using var signal = EventWaitHandle.OpenExisting(name);
            signal.Set();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Фоновый слушатель: пока касса работает, ждёт сигнала от повторного запуска и
    /// поднимает окно. Поток фоновый — он не помешает процессу завершиться.</summary>
    private static void StartShowRequestListener()
    {
        StartQuietCloseListener();
        EventWaitHandle signal;
        try
        {
            signal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowRequestEventName);
        }
        catch (Exception)
        {
            return; // без слушателя просто останется старое поведение с сообщением
        }

        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    signal.WaitOne();
                    // 2026-12-16: падение у клиентов «PlatformNotSupportedException в Dispatcher.MainLoop» через секунду после запуска
                    // (УМАР, Кут, Мадина, САХАБА…): двойной щелчок по ярлыку будил эту кассу раньше, чем поднялась Avalonia, —
                    // первое обращение к Dispatcher.UIThread создавало «пустой» диспетчер, и главный цикл не запускался. Ждём Avalonia.
                    WaitAvaloniaReady();
                    Avalonia.Threading.Dispatcher.UIThread.Post(RestoreMainWindow);
                }
                catch (Exception)
                {
                    return;
                }
            }
        })
        {
            IsBackground = true,
            Name = "NurMarketKassa-ShowRequest",
        };
        thread.Start();
    }

    /// <summary>2026-12-16: ждать, пока Avalonia включит оконную систему (Application.Current есть только после этого).
    /// Обращение к Dispatcher.UIThread раньше — из потока слушателя — создаёт диспетчер без Windows, и касса падает при запуске.</summary>
    private static void WaitAvaloniaReady()
    {
        while (Avalonia.Application.Current is null)
            Thread.Sleep(100);
    }

    /// <summary>2026-11-05 (Р3-02): слушатель «--close-quiet». Ставит признак тихого закрытия и просит программу завершиться штатно
    /// (TryShutdown закрывает окна с причиной ApplicationShutdown — вопросы про смену/несохранённое пропускаются, смена остаётся открытой).</summary>
    private static void StartQuietCloseListener()
    {
        EventWaitHandle signal;
        try
        {
            signal = new EventWaitHandle(false, EventResetMode.AutoReset, QuietCloseEventName);
        }
        catch (Exception)
        {
            return;
        }

        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    signal.WaitOne();
                    NurMarketKassa.AvaloniaHost.Services.QuietShutdown.Requested = true;
                    WaitAvaloniaReady(); // 2026-12-16: см. слушатель показа окна — до Avalonia диспетчер не трогаем
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (Avalonia.Application.Current?.ApplicationLifetime
                            is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                        {
                            desktop.TryShutdown();
                        }
                    });
                }
                catch (Exception)
                {
                    return;
                }
            }
        })
        {
            IsBackground = true,
            Name = "NurMarketKassa-QuietClose",
        };
        thread.Start();
    }

    /// <summary>Возвращает окно кассы на экран: разворачивает свёрнутое, показывает скрытое
    /// и выводит поверх остальных окон.</summary>
    private static void RestoreMainWindow()
    {
        try
        {
            if (Avalonia.Application.Current?.ApplicationLifetime
                is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            {
                return;
            }

            // MainWindow на старте — заставка, потом главное окно; если по какой-то причине
            // оно не выставлено, берём последнее открытое.
            var window = desktop.MainWindow;
            if (window is null)
            {
                var windows = desktop.Windows;
                window = windows.Count > 0 ? windows[windows.Count - 1] : null;
            }

            if (window is null)
                return;

            var platformHandle = OperatingSystem.IsWindows() ? window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero : IntPtr.Zero;
            if (window.WindowState == Avalonia.Controls.WindowState.Minimized
                || (platformHandle != IntPtr.Zero && IsIconic(platformHandle)))
            {
                // 2026-10-27: второй запуск (ярлык) при свёрнутой кассе возвращал её окном (Normal) — «Полный экран» терялся.
                // 2026-11-11 (жалоба «частое сворачивание — программа наполовину»): полный экран ставился ЕЩЁ СВЁРНУТОМУ окну — Avalonia запоминала
                // «прежний размер» свёрнутого окна (160×28 за экраном). Теперь сначала окно разворачивает система (окно на весь экран так и
                // возвращается на весь экран), а режим «Полный экран» проверяется следующим проходом, уже на развёрнутом окне.
                if (platformHandle != IntPtr.Zero)
                    ShowWindow(platformHandle, SW_RESTORE);
                else
                    window.WindowState = Avalonia.Controls.WindowState.Normal;
                if (NurMarketKassa.Services.UserPreferences.Instance.Fullscreen && window.GetType().Name != "SplashWindow")
                    Avalonia.Threading.Dispatcher.UIThread.Post(
                        () => NurMarketKassa.AvaloniaHost.Services.FullscreenHelper.ApplyToMainWindow(window),
                        Avalonia.Threading.DispatcherPriority.Background);
            }

            window.Show();
            window.Activate();

            // Avalonia.Activate() не всегда перетаскивает окно поверх чужих — Windows
            // ограничивает смену активного окна для процесса, который сейчас не на переднем
            // плане. Подстраховываемся прямым вызовом Win32.
            if (platformHandle != IntPtr.Zero)
            {
                // 2026-11-11: SW_RESTORE только свёрнутому окну — развёрнутое (Maximized, «Полный экран» без «настоящего») он делал обычным окном.
                if (IsIconic(platformHandle))
                    ShowWindow(platformHandle, SW_RESTORE);
                SetForegroundWindow(platformHandle);
            }
        }
        catch (Exception)
        {
            // Не смогли показать окно — это не повод ронять работающую кассу.
        }
    }

    private const int SW_RESTORE = 9;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    /// <summary>Прямой Win32 MessageBox — Avalonia на этом этапе ещё не инициализирована.</summary>
    private static void ShowAlreadyRunningMessage()
    {
        const string text = "Касса уже запущена. Проверьте панель задач или системный трей.";
        if (OperatingSystem.IsWindows())
        {
            MessageBox(IntPtr.Zero, text, "NurCRM Kassa", 0x00000030 /* MB_ICONWARNING */);
            return;
        }

        // 2026-10-29: user32.dll на Linux/macOS нет — вызов MessageBox ронял второй запуск (DllNotFoundException).
        // Там именованных сигналов «покажись» нет, поэтому второй запуск сообщает системным способом и выходит.
        try
        {
            var psi = OperatingSystem.IsMacOS()
                ? new System.Diagnostics.ProcessStartInfo("osascript")
                : new System.Diagnostics.ProcessStartInfo("notify-send");
            if (OperatingSystem.IsMacOS())
            {
                psi.ArgumentList.Add("-e");
                psi.ArgumentList.Add("display notification \"" + text + "\" with title \"NurCRM Kassa\"");
            }
            else
            {
                psi.ArgumentList.Add("NurCRM Kassa");
                psi.ArgumentList.Add(text);
            }
            psi.UseShellExecute = false;
            System.Diagnostics.Process.Start(psi);
        }
        catch
        {
            Console.Error.WriteLine(text);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    private static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont();

        // 2026-10-04: на Linux нет шрифта значков Windows — значки из NurIcons (см. IconFontFallback).
        if (!OperatingSystem.IsWindows())
            builder = builder.With(NurMarketKassa.AvaloniaHost.Services.IconFontFallback.Options);

        // 2026-12-02 (отзыв клиента: «режим слабого устройства ухудшает»): «лёгкий интерфейс» (LowPerformanceMode) больше не включает программную отрисовку
        // (раньше здесь был Software для Win32/X11/macOS) — на слабых моноблоках видеокарта быстрее ЦП. Программная — только выбор «Режим отрисовки → Программный».
        // 2026-11-11: выбранный режим отрисовки Windows («Совместимый» / «Программный»); «Авто» — параметры по умолчанию, как было.
        if (OperatingSystem.IsWindows()
                 && NurMarketKassa.AvaloniaHost.Services.RenderModeWin32.BuildOptions(
                     NurMarketKassa.AvaloniaHost.Services.RenderModeSettings.EffectiveMode, lowPerformance: false) is { } win32)
        {
            builder = builder.With(win32);
        }

        return builder;
    }

    /// <summary>
    /// Читает флаг "LowPerformanceMode" из user-settings.json напрямую, в обход
    /// полной инициализации DI/UserPreferences — на этом этапе хост ещё не запущен,
    /// а режим рендеринга нужно выбрать до старта Avalonia.
    /// </summary>
    private static bool IsLowPerformanceModeEnabled()
    {
        try
        {
            var path = Path.Combine(
                NurMarketKassa.Services.AppPaths.Roaming,
                NurMarketKassa.Services.AppMode.DataFolderName, "user-settings.json");
            if (!File.Exists(path))
                return false;

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty("LowPerformanceMode", out var prop)
                && prop.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }
}
