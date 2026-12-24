using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;

namespace NurMarketKassa.ViewModels.Main;

/// <summary>Статусная строка: сеть, смена, баланс кассы.</summary>
public sealed class MainStatusViewModel : ViewModelBase, IDisposable
{
    // 20 с вместо 5 (2026-09-07): индикатор "онлайн" делал GET к серверу каждые 5 секунд — 720 запросов
    // в час с каждой кассы; SyncService и так проверяет связь каждые 45 с.
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(20);
    /// <summary>Отдельный, гораздо более частый таймер только для отсчёта подписки — чистая
    /// дата-математика без сети, поэтому безопасно тикать раз в секунду. Раньше отсчёт
    /// обновлялся тем же 5-секундным PollInterval, что и сеть/очередь, и секунды в бейдже
    /// заметно "зависали" между обновлениями вместо плавного тиканья.</summary>
    private static readonly TimeSpan SubscriptionCountdownPollInterval = TimeSpan.FromSeconds(1);

    private readonly IConnectivityService _connectivity;
    private readonly IAppSession _session;
    private readonly IDispatcher _dispatcher;
    private readonly IAutonomousAuthService _autonomous;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private int _disposed;

    private bool _isOnline = true;
    private string _networkModeText = "";
    private string _statusLabel = FormatStatusLabel(true);
    private int _queuedCount;
    private string _queueText = "";
    private bool _hasQueuedItems;
    private string _subscriptionCountdownText = "";
    private bool _hasSubscriptionCountdown;

    /// <summary>Порог, с которого предупреждение "N дней осталось" сменяется живым отсчётом
    /// до закрытия кассы — раздельные тарифы реагирования на приближение конца подписки:
    /// периодические модалки (MainWindow.MonitorSubscriptionAsync) на дальней дистанции,
    /// постоянно видимый таймер здесь — на ближней.</summary>
    private static readonly TimeSpan SubscriptionCountdownThreshold = TimeSpan.FromHours(3);

    public MainStatusViewModel(
        IConnectivityService connectivity,
        IAppSession session,
        IDispatcher dispatcher,
        IAutonomousAuthService autonomous)
    {
        _connectivity = connectivity;
        _session = session;
        _dispatcher = dispatcher;
        _autonomous = autonomous;
        RefreshFromSession();
        // 2026-12-18 (аудит оптимизации): счётчики очереди в конструкторе разбирали JSON базы на UI-потоке (до 7,9 с при большой очереди) — теперь в пуле потоков, на UI приходит готовое число.
        RefreshQueuedCount();
        _ = MonitorConnectivityAsync(_lifetimeCts.Token);
        _ = MonitorSubscriptionCountdownAsync(_lifetimeCts.Token);

        // Смена языка интерфейса: подписи статусной строки собираются в коде — перечитываем их,
        // иначе «Онлайн»/«В очереди» оставались на прежнем языке до следующего изменения.
        Tr.LanguageChanged += OnLanguageChanged;

        // 2026-09-29: авария сервера NurCRM (ServerOutageMonitor) — индикатор в шапке, подсказка
        // с последней ошибкой и одно ненавязчивое уведомление на переходе (без окон-ошибок).
        ServerOutageMonitor.StateChanged += OnServerStateChanged;
        ServerOutageMonitor.QueueFlushed += OnServerQueueFlushed;
        SessionExpiryMonitor.Changed += OnSessionExpiryChanged; // 2026-10-30
        RefreshExpiryWatcher.Current.Changed += OnLoginExpiryChanged; // 2026-11-06
        RefreshLoginExpiry();
        InfoToastRequested += OnInfoToastRequested;
        BackgroundCheckoutNotice.Rejected += OnBackgroundCheckoutRejected; // 2026-12-03: отказ сервера по чеку фоновой отправки — заметный тост кассиру
        SyncCenter.Changed += OnSyncCenterChanged;
        _dispatcher.Post(RefreshStatusToolTip);
    }

    // 2026-10-23 (аудит П-9): лёгкое уведомление «Корзина очищена» вместо окна — та же плашка под шапкой, что у связи (само исчезает).
    // Подписчика нет (нет главного окна) — вызывающий показывает обычное сообщение.
    private static event Action<string, bool>? InfoToastRequested;

    /// <summary>Показать лёгкий тост под шапкой кассы. false — главное окно не слушает, нужен запасной путь.
    /// 2026-10-28: warning=true — жёлтая плашка (кнопка «Обновить»: «Нет связи — показаны данные от …»), по умолчанию зелёная.</summary>
    public static bool TryShowInfoToast(string text, bool warning = false)
    {
        var handler = InfoToastRequested;
        if (handler is null)
            return false;
        handler(text, warning);
        return true;
    }

    // 2026-10-29: время последней синхронизации в подсказке — не чаще раза в 3 с (циклы отмечаются каждые 8–20 с).
    private long _lastSyncTipTick;

    private void OnSyncCenterChanged()
    {
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastSyncTipTick) < 3000)
            return;
        Interlocked.Exchange(ref _lastSyncTipTick, now);
        _dispatcher.Post(RefreshStatusToolTip);
    }

    private void OnInfoToastRequested(string text, bool warning) => _dispatcher.Post(() => ShowToast(text, recovery: !warning));

    private void OnBackgroundCheckoutRejected(string entryId, string text) => _dispatcher.Post(() =>
    {
        ShowToast(text, recovery: false);
        RefreshQueuedCount(); // 2026-12-18: подсчёт очереди — в пуле потоков, не на UI (был разбор JSON на UI-потоке)
    });

    private void OnLanguageChanged() => _dispatcher.Post(() =>
    {
        StatusLabel = FormatStatusLabel(IsOnline);
        QueueText = FormatQueueText(QueuedCount);
        FailedText = FormatFailedText(QueuedCount, FailedCount);
        RefreshFromSession();
        RefreshLoginExpiry();
        RefreshStatusToolTip();
    });

    private static string FormatStatusLabel(bool online) =>
        // 2026-10-30: сессия недействительна — понятная подсказка вместо «Онлайн/Офлайн»; очередь ждёт входа.
        SessionExpiryMonitor.IsExpired
            ? Tr.T("🔑 Войдите снова", "🔑 Кайра кириңиз", "🔑 Sign in again", "🔑 Yeniden giriş yapın", "🔑 Qaytadan kiring")
        : online
            ? Tr.T("Онлайн", "Онлайн", "Online", "Çevrimiçi", "Onlayn")
            : ServerOutageMonitor.IsOutage
                // 2026-09-29: сервер не отвечает — касса работает автономно (не «Офлайн»: сеть может быть).
                ? Tr.T("Автономно · сервер не отвечает", "Автономдуу · сервер жооп бербей жатат",
                    "Autonomous · server not responding", "Otonom · sunucu yanıt vermiyor", "Avtonom · server javob bermayapti")
                : Tr.T("Офлайн", "Офлайн", "Offline", "Çevrimdışı", "Oflayn");

    // ── 2026-09-29: авария сервера — подсказка у индикатора и уведомление ────────────────

    private string _statusToolTip = "";
    private string _outageToastText = "";
    private bool _hasOutageToast;
    private bool _isOutageToastRecovery;
    private int _toastVersion;

    /// <summary>Подсказка у индикатора «Онлайн/Автономно»: с какого времени сервер не отвечает,
    /// последняя ошибка и её время, сколько чеков ждут отправки.</summary>
    public string StatusToolTip
    {
        get => _statusToolTip;
        private set => SetProperty(ref _statusToolTip, value ?? "");
    }

    /// <summary>Текст ненавязчивого уведомления под шапкой (сам исчезает через несколько секунд).</summary>
    public string OutageToastText
    {
        get => _outageToastText;
        private set => SetProperty(ref _outageToastText, value ?? "");
    }

    public bool HasOutageToast
    {
        get => _hasOutageToast;
        private set => SetProperty(ref _hasOutageToast, value);
    }

    /// <summary>true — уведомление о восстановлении связи (зелёное), false — об аварии.</summary>
    public bool IsOutageToastRecovery
    {
        get => _isOutageToastRecovery;
        private set
        {
            if (SetProperty(ref _isOutageToastRecovery, value))
                OnPropertyChanged(nameof(IsOutageToastWarning));
        }
    }

    public bool IsOutageToastWarning => !_isOutageToastRecovery;

    /// <summary>Закрыть уведомление щелчком.</summary>
    public void DismissOutageToast() => _dispatcher.Post(() => HasOutageToast = false);

    private void OnServerStateChanged(ServerLinkState from, ServerLinkState to)
    {
        if (_autonomous.IsCurrentSessionAutonomous)
            return;

        // Счётчик очереди — здесь, в фоновом потоке события: SQLite не читаем в UI-потоке.
        var pendingNow = from == ServerLinkState.Outage ? OfflinePendingSalesStoreSafeCount() : 0;
        _dispatcher.Post(() =>
        {
            if (to == ServerLinkState.Outage)
            {
                IsOnline = false;
                StatusLabel = FormatStatusLabel(false);
                ShowToast(Tr.T(
                    "Сервер NurCRM временно не отвечает — касса работает автономно, продажи отправятся автоматически.",
                    "NurCRM сервери убактылуу жооп бербей жатат — касса автономдуу иштейт, сатуулар автоматтык түрдө жөнөтүлөт.",
                    "The NurCRM server is temporarily not responding — the till is working autonomously, sales will be sent automatically.",
                    "NurCRM sunucusu geçici olarak yanıt vermiyor — kasa otonom çalışıyor, satışlar otomatik olarak gönderilecek.",
                    "NurCRM serveri vaqtincha javob bermayapti — kassa avtonom ishlayapti, sotuvlar avtomatik ravishda yuboriladi."),
                    recovery: false);
            }
            else if (to == ServerLinkState.Online && from == ServerLinkState.Outage)
            {
                IsOnline = true;
                StatusLabel = FormatStatusLabel(true);
                // Итог («отправлено N продаж») покажет OnServerQueueFlushed, когда очередь разберётся.
                if (pendingNow == 0)
                    ShowToast(RecoveredText(0), recovery: true);
            }

            RefreshStatusToolTip();
        });
    }

    private void OnSessionExpiryChanged() => _dispatcher.Post(() =>
    {
        StatusLabel = FormatStatusLabel(IsOnline);
        OnPropertyChanged(nameof(ShowOnlineDot)); // 2026-11-06 (В-9)
        OnPropertyChanged(nameof(ShowWarnDot));
        RefreshLoginExpiry();
        RefreshStatusToolTip();
    });

    private void OnServerQueueFlushed(int sent, int left)
    {
        if (_autonomous.IsCurrentSessionAutonomous || ServerOutageMonitor.IsOutage)
            return;

        _dispatcher.Post(() =>
        {
            QueuedCount = left;
            if (sent > 0 || left > 0)
                ShowToast(RecoveredText(sent), recovery: true);
            RefreshStatusToolTip();
        });
    }

    private static string RecoveredText(int sent) =>
        sent > 0
            ? Tr.T($"Связь с сервером восстановлена, отправлено продаж: {sent}.",
                $"Сервер менен байланыш калыбына келди, жөнөтүлгөн сатуулар: {sent}.",
                $"Connection to the server restored, sales sent: {sent}.",
                $"Sunucu bağlantısı yeniden kuruldu, gönderilen satış: {sent}.",
                $"Server bilan aloqa tiklandi, yuborilgan sotuvlar: {sent}.")
            : Tr.T("Связь с сервером восстановлена.", "Сервер менен байланыш калыбына келди.",
                "Connection to the server restored.", "Sunucu bağlantısı yeniden kuruldu.", "Server bilan aloqa tiklandi.");

    private void ShowToast(string text, bool recovery)
    {
        OutageToastText = text;
        IsOutageToastRecovery = recovery;
        HasOutageToast = true;
        var version = ++_toastVersion;
        _ = HideToastLaterAsync(version, recovery ? TimeSpan.FromSeconds(6) : TimeSpan.FromSeconds(10));
    }

    private async Task HideToastLaterAsync(int version, TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, _lifetimeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        _dispatcher.Post(() =>
        {
            if (version == _toastVersion)
                HasOutageToast = false;
        });
    }

    private void RefreshStatusToolTip()
    {
        var queued = QueuedCount;
        var queueLine = queued > 0
            ? Tr.T($" Ждут отправки: {queued}.", $" Жөнөтүүнү күтүүдө: {queued}.", $" Waiting to be sent: {queued}.",
                $" Gönderilmeyi bekleyen: {queued}.", $" Yuborilishini kutmoqda: {queued}.")
            : "";
        if (SessionExpiryMonitor.IsExpired)
        {
            // 2026-11-06: срок входа — 7 суток от входа по паролю (ответ Умара); «вход с другого устройства» убран как неверная причина.
            StatusToolTip = Tr.T("Срок входа истёк. Войдите заново — продажи, смена и корзины сохранены и отправятся сами.",
                "Кирүүнүн мөөнөтү бүттү. Кайра кириңиз — сатуулар, смена жана себеттер сакталды, өзү жөнөтүлөт.",
                "The sign-in has expired. Sign in again — sales, the shift and carts are saved and will be sent automatically.",
                "Oturumun süresi doldu. Yeniden giriş yapın — satışlar, vardiya ve sepetler kayıtlı, otomatik gönderilecek.",
                "Kirish muddati tugadi. Qaytadan kiring — sotuvlar, smena va savatlar saqlangan, o'zi yuboriladi.")
                + queueLine;
            return;
        }
        if (ServerOutageMonitor.IsOutage)
        {
            var since = ServerOutageMonitor.OutageSince;
            var (error, at) = ServerOutageMonitor.LastError;
            var sinceText = since is { } s ? $"{s:HH:mm}" : "—";
            var errorText = error is { Length: > 0 }
                ? Tr.T($" Последняя ошибка ({at:HH:mm:ss}): {error}.", $" Акыркы ката ({at:HH:mm:ss}): {error}.",
                    $" Last error ({at:HH:mm:ss}): {error}.", $" Son hata ({at:HH:mm:ss}): {error}.", $" Oxirgi xato ({at:HH:mm:ss}): {error}.")
                : "";
            StatusToolTip = Tr.T(
                $"Сервер NurCRM не отвечает с {sinceText}. Касса работает автономно: продажи сохраняются и отправятся автоматически.",
                $"NurCRM сервери {sinceText} бери жооп бербей жатат. Касса автономдуу иштейт: сатуулар сакталат жана автоматтык түрдө жөнөтүлөт.",
                $"The NurCRM server has not been responding since {sinceText}. The till works autonomously: sales are saved and will be sent automatically.",
                $"NurCRM sunucusu {sinceText} saatinden beri yanıt vermiyor. Kasa otonom çalışıyor: satışlar kaydediliyor ve otomatik olarak gönderilecek.",
                $"NurCRM serveri {sinceText} dan beri javob bermayapti. Kassa avtonom ishlayapti: sotuvlar saqlanadi va avtomatik ravishda yuboriladi.")
                + errorText + queueLine + SyncLine();
            return;
        }

        StatusToolTip = (IsOnline
            ? Tr.T("Связь с сервером NurCRM есть.", "NurCRM сервери менен байланыш бар.", "Connected to the NurCRM server.",
                "NurCRM sunucusuyla bağlantı var.", "NurCRM serveri bilan aloqa bor.")
            : Tr.T("Нет связи с сервером NurCRM — продажи сохраняются в кассе.", "NurCRM сервери менен байланыш жок — сатуулар кассада сакталат.",
                "No connection to the NurCRM server — sales are saved in the till.", "NurCRM sunucusuyla bağlantı yok — satışlar kasada kaydediliyor.",
                "NurCRM serveri bilan aloqa yo'q — sotuvlar kassada saqlanadi."))
            + queueLine + SyncLine();
    }

    /// <summary>2026-10-29: «Синхронизация: HH:mm:ss · в очереди: N» — в подсказке индикатора связи (SyncCenter).</summary>
    private static string SyncLine()
    {
        var line = SyncCenter.StatusLine();
        return line.Length == 0 ? "" : "\n" + line;
    }

    private static int OfflinePendingSalesStoreSafeCount()
    {
        try
        {
            return OfflinePendingSalesStore.PendingCount;
        }
        catch
        {
            return 0;
        }
    }

    private static int OfflinePendingSalesStoreSafeFailedCount()
    {
        try
        {
            return OfflinePendingSalesStore.FailedCount;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>2026-10-29 (аварийный аудит кассы, п. 8): красная плашка «Не отправлено: N · Отклонено: M» — отклонённые чеки
    /// (деньги взяты, а на сервере продажи нет) раньше были видны только числом в меню ☰ и лежали там днями.</summary>
    private static string FormatFailedText(int queued, int failed) =>
        failed > 0
            ? Tr.T($"Не отправлено: {queued} · Отклонено: {failed}", $"Жөнөтүлгөн жок: {queued} · Четке кагылды: {failed}",
                $"Not sent: {queued} · Rejected: {failed}", $"Gönderilmedi: {queued} · Reddedildi: {failed}",
                $"Yuborilmadi: {queued} · Rad etildi: {failed}")
            : "";

    // 2026-12-03 (оплата моментальная, отправка в фоне): пока сервер не в аварии, чеки не «в очереди», а «отправляются» — нейтральный статус, не «офлайн».
    private static string FormatQueueText(int queued) =>
        queued <= 0
            ? ""
            : !ServerOutageMonitor.IsOutage && !SessionExpiryMonitor.IsExpired
                ? Tr.T($"Отправляется: {queued}", $"Жөнөтүлүүдө: {queued}", $"Sending: {queued}", $"Gönderiliyor: {queued}", $"Yuborilmoqda: {queued}")
                : Tr.T($"В очереди: {queued}", $"Кезекте: {queued}",
                    $"Queued: {queued}", $"Sırada: {queued}", $"Navbatda: {queued}");

    /// <summary>2026-11-06 (В-9): зелёная точка «онлайн» — только при действующей сессии. Сессия потеряна — точка жёлтая, рядом одна надпись «🔑 Войдите снова».</summary>
    public bool ShowOnlineDot => IsOnline && !SessionExpiryMonitor.IsExpired;

    public bool ShowWarnDot => !ShowOnlineDot;

    public bool IsOnline
    {
        get => _isOnline;
        private set
        {
            if (!SetProperty(ref _isOnline, value))
                return;
            StatusLabel = FormatStatusLabel(value);
            OnPropertyChanged(nameof(ShowOnlineDot));
            OnPropertyChanged(nameof(ShowWarnDot));

            // Этап 3 бэклога "Доработки": история обрывов связи должна попадать в "Логи и
            // ошибки" (пример из ТЗ: "в 12:37 не было связи с сервером"). Логируется только
            // на РЕАЛЬНОМ переходе состояния (SetProperty выше вернул true), а не на каждом
            // 5-секундном опросе — иначе лог мгновенно забился бы повторами.
            if (value)
                PosLogger.Log("Связь с сервером восстановлена.", "INFORMATION");
            else
                PosLogger.Log("Нет связи с сервером.", "WARNING");
        }
    }

    public string StatusLabel
    {
        get => _statusLabel;
        private set => SetProperty(ref _statusLabel, value);
    }

    // 2026-11-06: «🔑 Вход истекает через N ч — войдите заново» (≤ 24 ч до конца refresh-токена, RefreshExpiryWatcher). Пока сессия уже потеряна,
    // показывается «🔑 Войдите снова» (StatusLabel), эту надпись прячем. Остаток неизвестен — пусто.
    private string _loginExpiryText = "";
    private bool _hasLoginExpiry;

    public string LoginExpiryText
    {
        get => _loginExpiryText;
        private set => SetProperty(ref _loginExpiryText, value ?? "");
    }

    public bool HasLoginExpiry
    {
        get => _hasLoginExpiry;
        private set => SetProperty(ref _hasLoginExpiry, value);
    }

    /// <summary>2026-12-24 (аудит кассы №11, п. 3, Д-3): подпись кнопки плашки «Вход истекает» — «Войти заново» (5 языков).</summary>
    public string LoginExpirySignInText => RefreshExpiryWatcher.PromptSignInText();

    private void RefreshLoginExpiry()
    {
        var text = SessionExpiryMonitor.IsExpired ? null : RefreshExpiryWatcher.Current.WarningText;
        LoginExpiryText = text ?? "";
        HasLoginExpiry = text is not null;
        OnPropertyChanged(nameof(LoginExpirySignInText)); // язык мог смениться
    }

    private void OnLoginExpiryChanged() => _dispatcher.Post(RefreshLoginExpiry);

    public string NetworkModeText
    {
        get => _networkModeText;
        set => SetProperty(ref _networkModeText, value ?? "");
    }

    // 2026-11-29: ShiftBalanceText («Касса: N сом») убран по решению владельца — сумма кассы видна только в отчётах Z и X.

    // 2026-10-22 (смена 23 ч): плашка «Смена идёт N ч — закройте заранее» в шапке.
    private string _shiftAgeText = "";
    private bool _hasShiftAge;
    private bool _isShiftAgeRed;

    public string ShiftAgeText
    {
        get => _shiftAgeText;
        private set => SetProperty(ref _shiftAgeText, value ?? "");
    }

    public bool HasShiftAge
    {
        get => _hasShiftAge;
        private set => SetProperty(ref _hasShiftAge, value);
    }

    /// <summary>true — с 23:45 плашка красная, раньше мягкая жёлтая.</summary>
    public bool IsShiftAgeRed
    {
        get => _isShiftAgeRed;
        private set => SetProperty(ref _isShiftAgeRed, value);
    }

    public void SetShiftAge(string? text, bool red)
    {
        var show = !string.IsNullOrEmpty(text);
        ShiftAgeText = text ?? "";
        IsShiftAgeRed = show && red;
        HasShiftAge = show;
    }

    /// <summary>Сколько чеков ждут отправки на сервер (см. OfflinePendingSalesStore) —
    /// растёт при сбоях связи с сервером, чтобы кассир видел масштаб проблемы.</summary>
    /// <summary>2026-09-28: без связи опрос в MonitorConnectivityAsync ждёт таймаута проверки
    /// сети, и значок «В очереди: 1» в шапке отставал от строки «В очереди: 2» под чеком.
    /// Касса зовёт это сразу после оплаты, не дожидаясь следующего опроса.</summary>
    private int _queuedRefreshSeq;

    public void RefreshQueuedCount()
    {
        // 2026-11-01 (Н-02): вызывается из окна кассы (UI-поток) после оплаты; подсчёт очереди (5 000 чеков — 262 мс) уходит в пул потоков,
        // в UI-поток возвращается только готовое число (_dispatcher.Post).
        // 2026-11-01 (code-review): порядковый номер запроса — результат более старого запроса, пришедший позже, отбрасывается (иначе показалось бы устаревшее число).
        var seq = Interlocked.Increment(ref _queuedRefreshSeq);
        _ = Task.Run(() =>
        {
            try
            {
                var queued = OfflinePendingSalesStore.PendingCount;
                var failed = OfflinePendingSalesStoreSafeFailedCount();
                _dispatcher.Post(() =>
                {
                    if (seq != Volatile.Read(ref _queuedRefreshSeq))
                        return;
                    QueuedCount = queued;
                    FailedCount = failed;
                });
            }
            catch
            {
                // Не критично: следующий опрос обновит счётчик.
            }
        });
    }

    public int QueuedCount
    {
        get => _queuedCount;
        private set
        {
            if (!SetProperty(ref _queuedCount, value))
                return;
            HasQueuedItems = value > 0;
            QueueText = FormatQueueText(value);
            FailedText = FormatFailedText(value, _failedCount);
        }
    }

    private int _failedCount;
    private string _failedText = "";
    private bool _hasFailedItems;

    /// <summary>Сколько чеков сервер отклонил (статус failed) — «Некорректные чеки» в меню ☰.</summary>
    public int FailedCount
    {
        get => _failedCount;
        private set
        {
            if (!SetProperty(ref _failedCount, value))
                return;
            HasFailedItems = value > 0;
            FailedText = FormatFailedText(_queuedCount, value);
        }
    }

    public string FailedText
    {
        get => _failedText;
        private set => SetProperty(ref _failedText, value ?? "");
    }

    public bool HasFailedItems
    {
        get => _hasFailedItems;
        private set => SetProperty(ref _hasFailedItems, value);
    }

    public string QueueText
    {
        get => _queueText;
        private set => SetProperty(ref _queueText, value ?? "");
    }

    public bool HasQueuedItems
    {
        get => _hasQueuedItems;
        private set => SetProperty(ref _hasQueuedItems, value);
    }

    /// <summary>Бейдж срока подписки в шапке кассы — виден постоянно и тикает (с точностью
    /// до секунд), пока до конца ≤3 дней (см. SubscriptionStatus.IsNearExpiry); иконка
    /// меняется с "⚠" на "⏳" в последние 3 часа (см. SubscriptionCountdownThreshold);
    /// пусто в остальное время.</summary>
    public string SubscriptionCountdownText
    {
        get => _subscriptionCountdownText;
        private set => SetProperty(ref _subscriptionCountdownText, value ?? "");
    }

    public bool HasSubscriptionCountdown
    {
        get => _hasSubscriptionCountdown;
        private set => SetProperty(ref _hasSubscriptionCountdown, value);
    }

    public void RefreshFromSession()
    {
        // Название кассы здесь НЕ показываем: оно уже стоит слева, рядом с логотипом, и в
        // шапке получалось два одинаковых «Основная касса компании» подряд. В центре остаётся
        // только то, чего больше нигде нет, — причина, по которой касса работает без сервера.
        NetworkModeText = _session.IsOfflineBootstrap
            ? Tr.T("Офлайн-режим", "Офлайн режим", "Offline mode", "Çevrimdışı mod", "Oflayn rejim")
            : "";

        // 2026-09-12: в автономном режиме уже виден отдельный жёлтый баннер "Работа в
        // автономном режиме" прямо в каталоге — этот же текст ещё раз в шапке (рядом с именем
        // кассы) кассир попросил убрать как дублирующий. Для обычного (временно недоступного
        // NurCRM) офлайна текст остаётся — там он несёт полезную причину простоя.
        if (!_autonomous.IsCurrentSessionAutonomous
            && _session.IsOfflineBootstrap && !string.IsNullOrWhiteSpace(_session.OfflineBootstrapMessage))
            NetworkModeText = _session.OfflineBootstrapMessage;
    }

    private void ApplySubscriptionCountdown(SubscriptionStatus? status)
    {
        if (status is null)
        {
            HasSubscriptionCountdown = false;
            SubscriptionCountdownText = "";
            return;
        }

        // 2026-12-19 (льгота 3 дня): после срока — постоянная заметная надпись; льгота кончилась, но смена открыта (кассу не закрываем посреди смены) — «закройте смену».
        if (status.InGrace)
        {
            SubscriptionCountdownText = "⚠ " + NurMarketKassa.Services.Billing.BillingAccess.GraceText(status.EndDate, status.GraceDaysLeft);
            HasSubscriptionCountdown = true;
            return;
        }

        if (status.IsExpired)
        {
            SubscriptionCountdownText = Tr.T("⚠ Подписка закончилась — закройте смену и оплатите", "⚠ Жазылуу бүттү — сменаны жаап, төлөңүз", "⚠ Subscription ended — close the shift and pay",
                "⚠ Abonelik bitti — vardiyayı kapatıp ödeyin", "⚠ Obuna tugadi — smenani yopib, to'lang");
            HasSubscriptionCountdown = true;
            return;
        }

        var remaining = status.EndDate - DateTimeOffset.Now;
        // 2026-12-19: тикающий отсчёт — только в последние 3 дня (ступени 3 и 1 единого правила BillingAccess.ReminderStep); за 7–4 дня хватает окна-напоминания.
        if (remaining <= TimeSpan.Zero || !status.IsNearExpiry || remaining.TotalDays > 3)
        {
            HasSubscriptionCountdown = false;
            SubscriptionCountdownText = "";
            return;
        }

        // Настоящий тикающий отсчёт (с секундами) всё время, пока подписка "скоро истекает" —
        // не просто текст "N дней", обновляющийся раз в час. Формат меняется только когда
        // счёт на дни уже не нужен (последний день), иконка — когда счёт идёт на часы.
        var clamped = new TimeSpan(Math.Max(remaining.Ticks, 0));
        var urgent = clamped <= SubscriptionCountdownThreshold;
        var icon = urgent ? "⏳" : "⚠";
        var timePart = clamped.Days > 0
            ? Tr.T($"{clamped.Days}д {clamped:hh\\:mm\\:ss}", $"{clamped.Days} күн {clamped:hh\\:mm\\:ss}",
                $"{clamped.Days}d {clamped:hh\\:mm\\:ss}", $"{clamped.Days} gün {clamped:hh\\:mm\\:ss}",
                $"{clamped.Days} kun {clamped:hh\\:mm\\:ss}")
            : $"{clamped:hh\\:mm\\:ss}";
        SubscriptionCountdownText = Tr.T(
            $"{icon} Касса закроется через {timePart}",
            $"{icon} Касса {timePart} ичинде жабылат", $"{icon} The till will close in {timePart}", $"{icon} Kasanın kapanmasına kalan süre: {timePart}", $"{icon} Kassa yopilishiga qoldi: {timePart}");

        HasSubscriptionCountdown = true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        Tr.LanguageChanged -= OnLanguageChanged;
        ServerOutageMonitor.StateChanged -= OnServerStateChanged;
        ServerOutageMonitor.QueueFlushed -= OnServerQueueFlushed;
        SessionExpiryMonitor.Changed -= OnSessionExpiryChanged;
        RefreshExpiryWatcher.Current.Changed -= OnLoginExpiryChanged;
        InfoToastRequested -= OnInfoToastRequested;
        BackgroundCheckoutNotice.Rejected -= OnBackgroundCheckoutRejected;
        SyncCenter.Changed -= OnSyncCenterChanged;
        _lifetimeCts.Cancel();
        _lifetimeCts.Dispose();
    }

    private async Task MonitorConnectivityAsync(CancellationToken ct)
    {
        // 2026-09-10: автономный (офлайн, без NurCRM) режим принципиально не обращается в
        // интернет — сетевой опрос "онлайн ли мы" здесь был бы (а) бесполезным сетевым вызовом
        // каждые 20с в режиме, который обязан работать вообще без интернета, и (б) визуально
        // противоречил бы соседнему бейджу "Автономный режим — работа без интернета" (индикатор
        // показывал бы "Онлайн" зелёным, если на ПК физически есть интернет — а он может быть,
        // автономный режим просто им не пользуется). QueuedCount не нуждается в повторном опросе
        // по той же причине: автономные продажи навсегда исключены из PendingCount (см.
        // OfflinePendingSalesStore.IsPendingLike), значение из конструктора уже верно (0).
        if (_autonomous.IsCurrentSessionAutonomous)
        {
            await _dispatcher.InvokeAsync(() => IsOnline = false).ConfigureAwait(false);
            return;
        }

        using var timer = new PeriodicTimer(PollInterval);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var online = await _connectivity.IsOnlineAsync(ct).ConfigureAwait(false);
                await _dispatcher.InvokeAsync(() => IsOnline = online).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await _dispatcher.InvokeAsync(() => IsOnline = false).ConfigureAwait(false);
            }

            try
            {
                var queued = OfflinePendingSalesStore.PendingCount;
                var failed = OfflinePendingSalesStoreSafeFailedCount();
                await _dispatcher.InvokeAsync(() =>
                {
                    QueuedCount = queued;
                    FailedCount = failed;
                    RefreshStatusToolTip(); // 2026-09-29: подсказка индикатора — с числом в очереди
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Не критично — просто пропускаем это обновление счётчика.
            }

            try
            {
                await timer.WaitForNextTickAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    // 2026-10-30 (приёмка кассы 1.17.65, «Важно» 2): нейтральная надпись «Сервер занят, повтор через N с» (не красный офлайн) — пока сервер просит паузу (429).
    private string _serverBusyText = "";
    private bool _hasServerBusy;

    public string ServerBusyText
    {
        get => _serverBusyText;
        private set => SetProperty(ref _serverBusyText, value ?? "");
    }

    public bool HasServerBusy
    {
        get => _hasServerBusy;
        private set => SetProperty(ref _hasServerBusy, value);
    }

    private void ApplyServerBusy()
    {
        var notOffline = !ServerOutageMonitor.IsOutage && !_autonomous.IsCurrentSessionAutonomous;
        var busy = NurMarketKassa.Services.Api.ApiThrottle.IsBusy && notOffline;
        // 2026-11-03 (С-02, аудит «зависание при медленном сервере»): сервер отвечает, но медленно — тот же нейтральный значок, что у «Сервер занят» (429), надпись «Сервер медлит».
        var slow = !busy && notOffline && ServerOutageMonitor.IsSlow;
        ServerBusyText = busy ? NurMarketKassa.Services.Api.ApiThrottle.BusyHeaderText() : slow ? ServerOutageMonitor.SlowHeaderText : "";
        HasServerBusy = busy || slow;
    }

    private async Task MonitorSubscriptionCountdownAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(SubscriptionCountdownPollInterval);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var status = CompanyInfoService.GetCachedSubscriptionStatus();
                await _dispatcher.InvokeAsync(() =>
                {
                    ApplySubscriptionCountdown(status);
                    ApplyServerBusy();
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Не критично — просто пропускаем это обновление отсчёта.
            }

            try
            {
                await timer.WaitForNextTickAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
