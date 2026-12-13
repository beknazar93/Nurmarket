using Android.App;
using Android.Content;
using Avalonia.Controls.ApplicationLifetimes;
using NurMarketKassa.Services;

namespace NurMarketKassa.Droid;

/// <summary>2026-10-04: запуск кассы на Android — всё, что в Windows делают Program.Main и
/// «настольное» время жизни Avalonia.</summary>
internal static class AndroidBootstrap
{
    /// <summary>Текущая активность (для разрешений, USB, второго экрана).</summary>
    public static Activity? CurrentActivity { get; private set; }

    public static Context AppContext => Android.App.Application.Context;

    private static bool _platformInstalled;

    /// <summary>2026-12-11 (п. 6.2 повтора аудита Android 11.12): есть ли среди устройств ввода настоящая клавиатура — не виртуальная, алфавитная, с клавишей Ctrl, не сканер штрихкодов
    /// (по названию, <see cref="NurMarketKassa.AvaloniaHost.Services.DeviceForm.LooksLikeBarcodeScanner"/>). Не удалось опросить устройства — считаем, что клавиатура есть
    /// (решение по <c>Configuration.Keyboard</c> уже принято), чтобы не прятать подсказки у настоящей клавиатуры.</summary>
    private static bool DetectHardwareKeyboard()
    {
        try
        {
            var ids = Android.Views.InputDevice.GetDeviceIds();
            if (ids is null)
                return true;
            foreach (var id in ids)
            {
                var device = Android.Views.InputDevice.GetDevice(id);
                if (device is null || device.IsVirtual || device.KeyboardType != Android.Views.InputKeyboardType.Alphabetic)
                    continue;
                if ((device.Sources & Android.Views.InputSourceType.Keyboard) != Android.Views.InputSourceType.Keyboard)
                    continue;
                if (NurMarketKassa.AvaloniaHost.Services.DeviceForm.LooksLikeBarcodeScanner(device.Name))
                    continue;
                return true;
            }
            return false;
        }
        catch { return true; }
    }

    /// <summary>2026-10-04: телефон или планшет (экран до 11") — да; стационарный кассовый терминал (CaravPOS и
    /// т. п., 15") — нет. По физической диагонали; если аппарат сообщает неверную плотность (бывает у дешёвых
    /// терминалов) — по наименьшей стороне экрана в точках.</summary>
    private static bool DetectHandheld(Activity activity)
    {
        try
        {
            var metrics = new Android.Util.DisplayMetrics();
#pragma warning disable CA1422, CS0618 // GetRealMetrics устарел с Android 11, но работает на всех версиях от 7.0
            activity.WindowManager?.DefaultDisplay?.GetRealMetrics(metrics);
#pragma warning restore CA1422, CS0618
            var widthInches = metrics.WidthPixels / (double)metrics.Xdpi;
            var heightInches = metrics.HeightPixels / (double)metrics.Ydpi;
            var inches = Math.Sqrt(widthInches * widthInches + heightInches * heightInches);
            var smallestDp = Math.Min(metrics.WidthPixels, metrics.HeightPixels) / (double)Math.Max(0.5f, metrics.Density);
            var sizeSaysHandheld = inches is > 3 and < 40 ? inches < 11.0 : smallestDp < 720;
            // 2026-12-10 (аудит Android, п. 3.1): Sunmi T2 Mini (11,6") с неверной плотностью экрана считался планшетом — лента 58 мм вместо 80, малый экран
            // покупателя не включался. Известная модель (Sunmi T/D/K — настольные, V/P/L/M — ручные; iMin D/Falcon — настольные) решает сама; размер — для остальных.
            var kind = NurMarketKassa.Services.Hardware.PosTerminalPolicy.Classify(Android.OS.Build.Manufacturer, Android.OS.Build.Model);
            var handheld = NurMarketKassa.Services.Hardware.PosTerminalPolicy.IsHandheld(Android.OS.Build.Manufacturer, Android.OS.Build.Model, sizeSaysHandheld);
            // 2026-12-10: размеры экрана в dp — по ним каталог и чек на альбомном планшете встают рядом (DeviceForm.HandheldUsesTabs).
            var largestDp = Math.Max(metrics.WidthPixels, metrics.HeightPixels) / (double)Math.Max(0.5f, metrics.Density);
            NurMarketKassa.AvaloniaHost.Services.DeviceForm.ScreenShortDp = smallestDp;
            NurMarketKassa.AvaloniaHost.Services.DeviceForm.ScreenLongDp = largestDp;
            PosLogger.Log(
                $"Android: {Android.OS.Build.Manufacturer} {Android.OS.Build.Model}, экран {inches:0.0}\" (наименьшая сторона {smallestDp:0} точек), вид по модели: {kind} — " +
                (handheld ? "телефон/планшет: каталог и чек отдельными экранами." : "кассовый терминал: каталог и чек рядом."),
                "INFO");
            return handheld;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>До запуска Avalonia: платформенные замены Windows-функций.</summary>
    public static void BeforeAvalonia(Activity activity)
    {
        CurrentActivity = activity;
        if (_platformInstalled)
            return;
        _platformInstalled = true;

        try { System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance); }
        catch { /* уже зарегистрирован */ }

        // 2026-10-04: журнал кассы — ещё и в журнал Android (adb logcat -s NurMarket), см. PosLogger.Mirror.
        PosLogger.Mirror = (category, message) =>
        {
            var text = $"[{category}] {message}";
            if (category.Contains("ERROR", StringComparison.OrdinalIgnoreCase) || category.Contains("CRITICAL", StringComparison.OrdinalIgnoreCase))
                Android.Util.Log.Error("NurMarket", text);
            else if (category.Contains("WARN", StringComparison.OrdinalIgnoreCase))
                Android.Util.Log.Warn("NurMarket", text);
            else
                Android.Util.Log.Info("NurMarket", text);
        };

        // 2026-10-04, владелец: «раздели каталог и корзину для всех мобильных устройств» — телефон/планшет
        // или кассовый терминал (DeviceForm).
        NurMarketKassa.AvaloniaHost.Services.DeviceForm.IsHandheld = DetectHandheld(activity);
        // 2026-12-11 (аудит Android 11.12, п. 1.2): есть ли физическая клавиатура — без неё подсказки «Ctrl+K» не показываем.
        // 2026-12-11 (п. 6.2 повтора): USB-сканер — тоже HID-клавиатура, Configuration.Keyboard его не отличает; смотрим на сами устройства ввода (DetectHardwareKeyboard).
        try
        {
            var config = activity.Resources?.Configuration;
            NurMarketKassa.AvaloniaHost.Services.DeviceForm.HasHardwareKeyboard =
                config is not null && config.Keyboard != Android.Content.Res.KeyboardType.Nokeys && DetectHardwareKeyboard();
        }
        catch { NurMarketKassa.AvaloniaHost.Services.DeviceForm.HasHardwareKeyboard = false; }
        // 2026-10-05, владелец: «при смене страницы каталога жёстко тормозит» — на телефоне видно ~6 плиток,
        // а страница создавала все 50. Телефон/планшет — 12 товаров на страницу (два экрана; замер 05.10 на Redmi 12:
        // 20 плиток — 0,9–1,7 с, почти всё — создание плиток), терминал — как было (50).
        if (NurMarketKassa.AvaloniaHost.Services.DeviceForm.IsHandheld)
            NurMarketKassa.ViewModels.Main.CatalogPanelViewModel.PageSizeOverride = 12;
        // 2026-10-05, владелец (снимок с планшета): «баг» — «Проверка обновлений не настроена»: на Android свои
        // обновления — APK с GitHub (AndroidApkUpdateService), а не Velopack Windows-кассы.
        NurMarketKassa.AvaloniaHost.Services.AvaloniaHostServiceRegistration.PlatformAppUpdateService = () => new AndroidApkUpdateService();
        // 2026-10-05: «Скопировать информацию об устройстве» (окно «Удалённая поддержка») — сведения Android.
        NurMarketKassa.AvaloniaHost.Services.DeviceInfoReport.PlatformDetails = AndroidDeviceInfo.Collect;

        // 2026-10-04: время жизни кассы — до RegisterServices, иначе Avalonia бросает исключение (см. InstallLifetime).
        NurMarketKassa.AvaloniaHost.App.BeforeRegisterServices = InstallLifetime;

        // Host.CreateDefaultBuilder (App.axaml.cs) берёт папку содержимого из текущей папки и следит
        // за appsettings.json. На Android текущая папка — «/», следить за ней нельзя: ставим папку
        // программы и выключаем слежение (настройки на Android всё равно не меняются на ходу).
        try
        {
            if (activity.FilesDir?.AbsolutePath is { Length: > 0 } filesDir)
                Directory.SetCurrentDirectory(filesDir);
        }
        catch { /* останется как есть */ }
        Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");

        // 2026-11-05 (аудит №4, А4-03): время нажатия клавиши для HID-сканера (см. AndroidKeyClock).
        AndroidKeyClock.Install();
        // 2026-11-05 (аудит №4, А4-10): MulticastLock для поиска соседних касс по Wi-Fi.
        AndroidMulticast.Install();
        // 2026-11-06: В4 А5-05 — ссылки и файлы из общего кода кассы (WhatsApp, Telegram, сайт, документы) открываются Intent'ом.
        AndroidLauncher.Install();
        // 2026-11-06: В4 А5-11 — удалить скачанные ранее APK обновлений, которые уже не новее установленной версии (по ~120 МБ).
        _ = Task.Run(AndroidApkUpdateService.CleanupDownloads);
        // Звук (сигналы, голосовые подсказки) — через MediaPlayer Android.
        NurMarketKassa.AvaloniaHost.Portable.PortablePlatform.WavPlayer = AndroidSound.PlayWav;
        // Печать чека: USB host, Bluetooth, сеть (TCP 9100) — см. AndroidPrinterTransport.
        PrinterPortService.PlatformTransport = new AndroidPrinterTransport();
        // 2026-10-04: камера аппарата как сканер штрихкодов (CameraScan, кнопка «камера» в чеке, карточке товара, приёмке).
        AndroidCameraScanner.Install();
        AndroidGpuInfo.Install(); // 2026-12-13: видеокарта в журнале (строка «Отрисовка»)
        // 2026-10-05: встроенный сканер POS-терминала (рассылки Sunmi, iMin, Urovo, Newland, iData…) — AndroidHardwareScanner.
        AndroidHardwareScanner.Install(Android.App.Application.Context);
        // 2026-10-05: встроенный принтер POS-терминала (Sunmi, iMin…) — выбирается сам, если принтер не настроен.
        // Только после чтения файла настроек (до него в UserPreferences значения по умолчанию).
        UserPreferences.AfterLoadedFromDisk = () =>
        {
            AndroidBuiltInPrinter.ApplyDefaults(Android.App.Application.Context);
            AndroidLowRam.ApplyOnce(Android.App.Application.Context); // 2026-11-06: В4 А4-28
        };
        AndroidPlatformHooks.FinishApplication = code =>
        {
            try { CurrentActivity?.FinishAffinity(); } catch { /* активность уже закрыта */ }
            Java.Lang.JavaSystem.Exit(code);
        };
        AndroidPlatformHooks.MoveToBackground = () =>
        {
            try { CurrentActivity?.MoveTaskToBack(true); } catch { /* активность уже закрыта */ }
        };
        // 2026-12-10: значок «NurCRM Владелец» по тарифу («Старт», «Мини», «Своё» — всё в кассе), как ярлык в Windows (OwnerIconHost).
        if (!AppMode.IsOwner)
        {
            NurMarketKassa.AvaloniaHost.Services.OwnerShortcuts.IconPlatform = new AndroidOwnerIcon(Android.App.Application.Context);
            NurMarketKassa.Services.OwnerDataProbe.AndroidOwnerRunning = () => AndroidOwnerIcon.OwnerProcessRunning(Android.App.Application.Context);
        }

        // Запасной выключатель вложенного цикла синхронных диалогов (AndroidNestedLoop): если на
        // каком-то аппарате он поведёт себя плохо, достаточно создать пустой файл
        // «android-no-nested-loop» в папке данных программы — диалоги станут «показать и не ждать».
        try
        {
            var flag = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                AppMode.DataFolderName, "android-no-nested-loop");
            if (File.Exists(flag))
            {
                AndroidNestedLoop.Enabled = false;
                PosLogger.Log("Android: вложенный цикл диалогов выключен файлом android-no-nested-loop.", "WARNING");
            }
        }
        catch { /* нет папки данных — оставляем по умолчанию */ }
        AndroidMemoryTuning.Apply(Android.App.Application.Context); // 2026-12-10: кэши картинок и Skia — по объёму ОЗУ аппарата
        AndroidMemoryProbe.StartIfRequested(activity); // 2026-12-10: замер памяти по файлу mem-probe (диагностика, обычно выключена)
        PosLogger.Log($"Android: запуск {(AppMode.IsOwner ? "программы владельца" : "кассы")}, " +
                      $"Android {Android.OS.Build.VERSION.Release} (API {(int)Android.OS.Build.VERSION.SdkInt}), " +
                      $"{Android.OS.Build.Manufacturer} {Android.OS.Build.Model}.", "INFO");
    }

    /// <summary>2026-10-04: до Application.RegisterServices (App.BeforeRegisterServices) — время жизни
    /// «настольное» для кода кассы. Позже Avalonia менять его не даёт (живое падение на телефоне:
    /// «It's not possible to change ApplicationLifetime after Application was initialized»).</summary>
    public static void InstallLifetime(Avalonia.Application app)
    {
        if (app.ApplicationLifetime is AndroidDesktopLifetime)
            return;
        if (app.ApplicationLifetime is not ISingleViewApplicationLifetime single)
            throw new InvalidOperationException("Android: неожиданное время жизни приложения " + app.ApplicationLifetime?.GetType().Name);
        app.ApplicationLifetime = new AndroidDesktopLifetime(single);
    }

    /// <summary>После настройки Avalonia и до App.OnFrameworkInitializationCompleted: вид программы
    /// — стопка окон кассы (время жизни уже поставлено в <see cref="InstallLifetime"/>).</summary>
    public static void InstallShell(Activity activity)
    {
        var app = Avalonia.Application.Current
                  ?? throw new InvalidOperationException("Avalonia не запущена.");
        if (app.ApplicationLifetime is not AndroidDesktopLifetime lifetime)
            throw new InvalidOperationException("Android: время жизни кассы не поставлено, а стоит " + app.ApplicationLifetime?.GetType().Name);
        if (lifetime.Host is not null)
            return;

        var host = new WindowLayerHost();
        lifetime.AttachHost(host);
        // 2026-10-04: вид кассы — подогнанный под экран аппарата (ScreenFitHost).
        // 2026-10-29: вокруг — безопасные поля (панели, вырез, жесты) и отступ справа не меньше 20 dp (SafeAreaHost).
        lifetime.MainView = new SafeAreaHost(new ScreenFitHost(host));
        AndroidSoftKeyboardGuard.Install(); // 2026-12-13: курсор, поставленный программой, не выдвигает экранную клавиатуру (только касание поля)
        AndroidCustomerDisplay.Initialize(activity);
        // 2026-12-10: LED-экран покупателя Sunmi T2 mini (128×40) — через службу принтера Sunmi; на других аппаратах порт не ставится.
        if (!AppMode.IsOwner)
            AndroidSunmiLcd.Initialize(activity);
    }

    public static void OnEnteredBackground()
    {
        AndroidMulticast.ReleaseLater();
        AndroidDesktopLifetime.Instance?.OnEnteredBackground();
    }

    public static void OnUsbDeviceAttached(Intent? intent) => AndroidPrinterTransport.OnDeviceAttached(intent);
}
