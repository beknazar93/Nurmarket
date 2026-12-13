using NurMarketKassa.Core.Contracts;

namespace NurMarketKassa.Services.Hardware;

/// <summary>2026-12-10: платформенная часть маленького экрана покупателя Sunmi (Android: служба принтера woyou.aidlservice.jiuiv5).
/// Вызывается ТОЛЬКО из фонового потока <see cref="SunmiLcdService"/>; любое исключение там гасится и пишется в журнал.</summary>
public interface ISunmiLcdPort
{
    /// <summary>Аппарат Sunmi (Build.Manufacturer) — настройка «Маленький экран Sunmi» видна только на нём.</summary>
    bool IsSunmiDevice { get; }

    /// <summary>Включён ли экран сам, пока владелец ничего не выбрал (см. <see cref="SunmiLcdPolicy.DefaultEnabled"/>).</summary>
    bool DefaultEnabled { get; }

    /// <summary>Показать два ряда. false — служба недоступна/ошибка (повтор через некоторое время).</summary>
    bool Show(SunmiLcdFrame frame);
}

/// <summary>2026-12-10, решение владельца: маленький экран покупателя Sunmi T2 Mini (LED 128×40). Подписывается на состояние экрана покупателя
/// (корзина, статус оплаты) и показывает: простой / последний товар и «Итого» / «К оплате» / «Сдача» или «Спасибо!» 3 с.
/// Показ — в фоне, не чаще ~5 раз в секунду (частые изменения склеиваются, показывается последнее), без падений кассы.
/// Платформа (<see cref="Port"/>) задаётся Android-частью; в Windows/Linux порта нет — класс ничего не делает.</summary>
public static class SunmiLcdService
{
    private const int MinIntervalMs = 200; // не чаще ~5 раз в секунду

    private static readonly object Gate = new();
    private static CustomerDisplayStateService? _state;
    private static ISunmiLcdPort? _port;
    private static SunmiLcdFrame? _pending;
    private static SunmiLcdFrame? _lastShown;
    private static bool _writerRunning;
    private static int _successVersion;
    private static bool _successExpired;
    private static bool _inSuccess;
    private static long _lastFailLogTicks;
    private static readonly object ShowGate = new(); // 2026-12-12: порт показывает по одному кадру (фон + «Тест» из настроек)
    private static int _lastResult; // 0 — ещё не показывали, 1 — служба ответила, 2 — не ответила
    private static int _testVersion;

    /// <summary>2026-12-12: время, сколько надпись «Тест» держится на экране, потом возвращается обычное содержимое.</summary>
    public const int TestHoldMs = 4000;

    /// <summary>Ответила ли служба экрана на последний показ: true — да, false — нет, null — ещё не показывали (настройки: «подключён» / «не отвечает»).</summary>
    public static bool? LastShowOk => Volatile.Read(ref _lastResult) switch { 1 => true, 2 => false, _ => null };

    /// <summary>Состояние показа или настройка «включён» изменились (настройки обновляют строку состояния).</summary>
    public static event Action? StatusChanged;

    /// <summary>Переключатель «включён» изменили со страницы «Табло цены» (страница «Монитор покупателя» держит свою копию настроек и должна её обновить).</summary>
    public static event Action? EnabledChanged;

    private static void SetResult(bool ok)
    {
        var next = ok ? 1 : 2;
        if (Interlocked.Exchange(ref _lastResult, next) != next)
            StatusChanged?.Invoke();
    }

    /// <summary>2026-12-12: включить/выключить маленький экран прямо со страницы «Весы → Табло цены» (без «Сохранить» экрана покупателя).
    /// Выбор владельца записывается сразу; при выключении экран очищается.</summary>
    public static void SetEnabled(bool enabled)
    {
        UserPreferences.Instance.CustomerDisplay.SunmiLcdEnabled = enabled;
        UserPreferences.Instance.SaveToDisk();
        lock (Gate)
            _lastShown = null;
        if (enabled)
            Refresh();
        else
            Enqueue(new SunmiLcdFrame(SunmiLcdRow.Empty, SunmiLcdRow.Empty));
        EnabledChanged?.Invoke();
        StatusChanged?.Invoke();
    }

    /// <summary>2026-12-12: кнопка «Тест» — две строки «Тест экрана / Итого» через тот же порт, всегда в фоне (UI не ждёт службу, ей до 3 с на подключение).
    /// Через <see cref="TestHoldMs"/> возвращается обычное содержимое (или пустой экран, если выключен). false — службы нет или она не ответила.</summary>
    public static Task<bool> TestAsync() => ShowOnceAsync(SunmiLcdContent.TestFrame(), restore: true);

    /// <summary>2026-12-12: проверка связи при открытии настроек — показывает то, что и так должно быть на экране сейчас (простой или чек).</summary>
    public static Task<bool> CheckAsync() => ShowOnceAsync(CurrentFrame() ?? SunmiLcdContent.Build(new CustomerDisplayCartSnapshot(), CustomerDisplayPaymentStatus.Idle, DisplayStoreName()), restore: false);

    private static Task<bool> ShowOnceAsync(SunmiLcdFrame frame, bool restore)
    {
        var port = Port;
        if (port is null)
            return Task.FromResult(false);
        return Task.Run(() =>
        {
            var ok = false;
            try
            {
                lock (ShowGate)
                    ok = port.Show(frame);
            }
            catch (Exception ex)
            {
                LogFailure(ex.Message);
            }
            SetResult(ok);
            lock (Gate)
                _lastShown = ok && !restore ? frame : null;
            if (restore && ok)
            {
                var version = Interlocked.Increment(ref _testVersion);
                _ = Task.Delay(TestHoldMs).ContinueWith(_ =>
                {
                    if (version != Volatile.Read(ref _testVersion))
                        return;
                    if (IsEnabled)
                        Refresh();
                    else
                        Enqueue(new SunmiLcdFrame(SunmiLcdRow.Empty, SunmiLcdRow.Empty));
                }, TaskScheduler.Default);
            }
            return ok;
        });
    }

    /// <summary>Порт ставит Android-часть при запуске; null — экрана нет.</summary>
    public static ISunmiLcdPort? Port
    {
        get { lock (Gate) return _port; }
        set
        {
            lock (Gate)
            {
                _port = value;
                _lastShown = null;
                _lastResult = 0; // 2026-12-12: другой порт — прежний ответ службы не в счёт
            }
            Refresh();
        }
    }

    /// <summary>Аппарат Sunmi: настройку «Маленький экран Sunmi» показывать.</summary>
    public static bool IsSunmiDevice => Port?.IsSunmiDevice == true;

    /// <summary>Значение настройки сейчас: выбор владельца или умолчание порта (вкл. на Sunmi T2 Mini).</summary>
    public static bool IsEnabled
    {
        get
        {
            var port = Port;
            return port is not null && port.IsSunmiDevice && (UserPreferences.Instance.CustomerDisplay.SunmiLcdEnabled ?? port.DefaultEnabled);
        }
    }

    /// <summary>Подписка на состояние экрана покупателя (один раз; повторный вызов с тем же состоянием ничего не делает).</summary>
    public static void Attach(CustomerDisplayStateService state)
    {
        lock (Gate)
        {
            if (ReferenceEquals(_state, state))
                return;
            if (_state is not null)
                _state.StateChanged -= OnStateChanged;
            _state = state;
            state.StateChanged += OnStateChanged;
            Tr.LanguageChanged -= Refresh;
            Tr.LanguageChanged += Refresh;
        }
        Refresh(); // сразу показать простой
    }

    private static void OnStateChanged() => Refresh();

    /// <summary>Пересчитать и показать (состояние, язык или настройка изменились).</summary>
    public static void Refresh()
    {
        try
        {
            CustomerDisplayStateService? state;
            lock (Gate)
                state = _state;
            if (state is null || !IsEnabled)
                return;

            var status = state.CurrentStatus;
            bool expired;
            lock (Gate)
            {
                // Итог оплаты («Сдача…»/«Спасибо!») держим 3 с, потом возвращаемся к чеку/простою, даже если статус «успех» ещё висит.
                if (status == CustomerDisplayPaymentStatus.Success)
                {
                    if (!_inSuccess)
                    {
                        _inSuccess = true;
                        _successExpired = false;
                        var version = ++_successVersion;
                        _ = Task.Delay(SunmiLcdContent.SuccessHoldMs).ContinueWith(_ => SuccessHoldElapsed(version), TaskScheduler.Default);
                    }
                }
                else
                {
                    _inSuccess = false;
                    _successExpired = false;
                    _successVersion++;
                }
                expired = _successExpired;
            }

            var prefs = UserPreferences.Instance.CustomerDisplay;
            var frame = SunmiLcdContent.Build(state.CurrentSnapshot, status, DisplayStoreName(), expired, prefs.ShowChangeAfterPayment);
            Enqueue(frame);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Sunmi LCD: не удалось собрать надпись — {ex.Message}", "CUSTOMER_DISPLAY");
        }
    }

    private static string DisplayStoreName()
    {
        var prefs = UserPreferences.Instance.CustomerDisplay;
        return string.IsNullOrWhiteSpace(prefs.StoreTitle) ? UserPreferences.Instance.StoreName : prefs.StoreTitle;
    }

    /// <summary>Кадр по текущему состоянию без побочных действий (таймер «Спасибо!» не запускается); null — состояния ещё нет.</summary>
    private static SunmiLcdFrame? CurrentFrame()
    {
        CustomerDisplayStateService? state;
        bool expired;
        lock (Gate)
        {
            state = _state;
            expired = _successExpired;
        }
        return state is null
            ? null
            : SunmiLcdContent.Build(state.CurrentSnapshot, state.CurrentStatus, DisplayStoreName(), expired, UserPreferences.Instance.CustomerDisplay.ShowChangeAfterPayment);
    }

    private static void SuccessHoldElapsed(int version)
    {
        lock (Gate)
        {
            if (version != _successVersion || !_inSuccess)
                return;
            _successExpired = true;
        }
        Refresh();
    }

    private static void Enqueue(SunmiLcdFrame frame)
    {
        lock (Gate)
        {
            if (_port is null || (_pending is null && _lastShown is { } last && last == frame))
                return;
            _pending = frame;
            if (_writerRunning)
                return;
            _writerRunning = true;
        }
        Task.Run(Drain);
    }

    private static void Drain()
    {
        while (true)
        {
            ISunmiLcdPort port;
            SunmiLcdFrame frame;
            lock (Gate)
            {
                if (_pending is not { } next || _port is null)
                {
                    _pending = null;
                    _writerRunning = false;
                    return;
                }
                if (_lastShown is { } shown && shown == next)
                {
                    _pending = null;
                    _writerRunning = false;
                    return;
                }
                frame = next;
                _pending = null;
                port = _port;
            }

            var ok = false;
            try
            {
                lock (ShowGate)
                    ok = port.Show(frame);
            }
            catch (Exception ex)
            {
                LogFailure(ex.Message);
            }
            SetResult(ok);
            lock (Gate)
            {
                if (ok)
                    _lastShown = frame;
                else
                    _lastShown = null; // служба не ответила — следующая надпись уйдёт заново
            }
            Thread.Sleep(MinIntervalMs); // склейка: за паузу накопится только последняя надпись
        }
    }

    private static void LogFailure(string message)
    {
        var now = Environment.TickCount64;
        if (now - Interlocked.Exchange(ref _lastFailLogTicks, now) < 60_000)
            return;
        PosLogger.Log($"Sunmi LCD: ошибка показа — {message}", "CUSTOMER_DISPLAY");
    }
}
