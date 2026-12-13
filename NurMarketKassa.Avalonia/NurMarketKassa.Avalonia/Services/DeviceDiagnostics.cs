using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-02 (плохой отзыв клиента: «режим слабого устройства ухудшает, рандомные ошибки»): чтобы в журнале было видно, на каком железе и в каких режимах работает касса,
/// — одна строка при старте (ядра, память, отрисовка, экран, сенсор, «Сенсорный режим», «Лёгкий интерфейс») и лёгкий сторож подвисаний интерфейса: если поток интерфейса
/// не отвечал дольше 500 мс — строка [UI] (не чаще раза в 10 с). Сторож — таймер 500 мс (до 2026-12-11 — 250 мс), сам ничего не грузит.
/// 2026-12-03 (клиент: «не отвечает 2–3 минуты»): в строке — чем был занят ПК за это время (паузы сборщика, процессорное время, ошибки страниц = подкачка, свободная память,
/// последнее поле в фокусе — только имя, без набранного). Пока интерфейс молчит дольше 5 с, фоновый сторож пишет строку сразу (кассир может закрыть «не отвечающую»
/// программу раньше, чем она оживёт): что делает поток интерфейса по данным Windows (подкачка, ожидание другого процесса, замок). Стеки не снимаются.</summary>
public static partial class DeviceDiagnostics
{
    /// <summary>Порог: дольше этого интерфейс «подвис» (мс сверх такта таймера).</summary>
    public const double StallThresholdMs = 500;

    /// <summary>Не чаще одной строки в этот срок.</summary>
    public static readonly TimeSpan LogGap = TimeSpan.FromSeconds(10);

    /// <summary>Сколько подвисаний замечено за этот запуск (диагностика, тесты).</summary>
    public static int StallCount { get; private set; }

    private static bool _started;

    /// <summary>Чистое правило: писать ли строку о подвисании (лаг сверх такта, когда писали в прошлый раз).</summary>
    public static bool ShouldLogStall(double lagMs, DateTime lastLogUtc, DateTime nowUtc) =>
        lagMs > StallThresholdMs && nowUtc - lastLogUtc >= LogGap;

    /// <summary>Строка о железе и режимах (чистая функция — тесты).</summary>
    public static string HardwareLine(int cores, long memoryBytes, string renderMode, double screenW, double screenH, double scaling, bool hasTouch, string touchMode, bool lightInterface) =>
        $"Железо: ядер {cores}, память {memoryBytes / (1024 * 1024)} МБ, отрисовка «{renderMode}», экран {screenW:0}×{screenH:0} (масштаб {scaling:0.##}), сенсор {(hasTouch ? "есть" : "нет")}, «Сенсорный режим» {touchMode}, «Лёгкий интерфейс» {(lightInterface ? "вкл" : "выкл")}.";

    /// <summary>Главное окно показано: строка о железе и запуск сторожа (повторный вызов ничего не делает).</summary>
    public static void Start(TopLevel top)
    {
        if (_started)
            return;
        _started = true;
        try
        {
            var (memory, cores) = WeakPcAdvisor.Probe();
            var (w, h, scale) = ScreenProfile.ScreenOf(top);
            var prefs = UserPreferences.Instance;
            PosLogger.Log(HardwareLine(cores, memory, RenderModeSettings.Current?.Effective ?? "—", w, h, scale, ScreenProfile.HasTouchScreen, prefs.TouchMode, prefs.LowPerformanceMode), "INFO");
            // 2026-12-11 (моноблоки «3 в 1»): реальная отрисовка (видеокарта или ЦП), имя видеокарты и свободное место на диске — одной строкой; мало места — предупреждение.
            RenderInfo.LogAtStartup(NurMarketKassa.AvaloniaHost.App.GetRequiredService<NurMarketKassa.Core.Contracts.IUserPrompts>());

            // 2026-12-13: на Android поток интерфейса — главный поток процесса (номер = номер процесса); там же — замер пауз сборщика Mono.
            _uiThreadId = OperatingSystem.IsWindows() ? (int)GetCurrentThreadId() : OperatingSystem.IsAndroid() ? Environment.ProcessId : 0;
            MonoPauseMeter.Start();
            InputElement.GotFocusEvent.AddClassHandler<InputElement>(NoteFocus, RoutingStrategies.Bubble, handledEventsToo: true);
            _beat = new Beat(Environment.TickCount64, Capture());
            _watchTick = Environment.TickCount64;
            _watchdog = new Timer(_ => Watch(), null, 2000, 2000);

            // 2026-12-11: такт сторожа 250 → 500 мс — вдвое меньше пробуждений потока интерфейса в простое (слабый ЦП); порог подвисания (500 мс сверх такта) прежний.
            var interval = TimeSpan.FromMilliseconds(500);
            var last = DateTime.UtcNow;
            var lastLog = DateTime.MinValue;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = interval };
            timer.Tick += (_, _) =>
            {
                var now = DateTime.UtcNow;
                var lag = (now - last - interval).TotalMilliseconds;
                last = now;
                var before = _beat;
                var sample = Capture();
                _beat = new Beat(Environment.TickCount64, sample);
                if (!ShouldLogStall(lag, lastLog, now))
                    return;
                lastLog = now;
                StallCount++;
                PosLogger.Log($"Интерфейс не отвечал около {lag:0} мс (подвисание). Всего за запуск: {StallCount}. {Details(before?.Sample ?? sample, sample)}", "UI");
            };
            timer.Start();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Диагностика железа не запущена: {ex.Message}", "WARNING");
        }
    }
}
