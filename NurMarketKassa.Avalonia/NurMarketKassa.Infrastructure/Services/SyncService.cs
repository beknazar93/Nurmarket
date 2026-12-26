using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>Фоновая синхронизация офлайн-продаж и каталога (интервал 45 с).</summary>
public sealed partial class SyncService : IDisposable
{
    // 2026-10-29, «синхронизация очень медленная»: проход очереди и связи раз в 15 с (было 45; 30 вместо 90 на слабом ПК), чек, попавший в очередь,
    // уходит сразу (OnQueueAppended). Запрос связи общий (SharedConnectivityCheck: только если минуту не было ответов сервера), очередь — локальная база.
    private static TimeSpan SyncInterval => SyncCenter.QueueInterval;

    // Полная синхронизация каталога (2026-09-07): раз в 2 минуты (3 — в режиме слабого ПК), отдельно
    // от 45-секундного цикла проверки связи и отправки офлайн-продаж. Серверного признака версии
    // каталога нет (catalog-meta/version отвечают 404, ETag не отдаётся), а каждый sync — полная
    // загрузка каталога + diff в SQLite, поэтому чаще нет смысла. Результат sync'а теперь доходит
    // до экрана кассира (CatalogCacheService.CatalogChanged), а после своей продажи каталог
    // обновляется из локальной базы без сети (CatalogPanelViewModel.RepublishFromLocalAsync).
    private static TimeSpan CatalogSyncInterval =>
        UserPreferences.Instance.LowPerformanceMode ? TimeSpan.FromMinutes(3) : TimeSpan.FromMinutes(2);

    private DateTime _lastCatalogSyncUtc = DateTime.MinValue;

    // На слабых устройствах (см. UserPreferences.LowPerformanceMode) реже гоняем
    // полную синхронизацию каталога, чтобы не конкурировать с UI-потоком за CPU/диск.
    // 2026-12-02 (отзыв клиента про «слабое устройство»): отправку офлайн-продаж «лёгкий интерфейс» не замедляет — выигрыш мизерный, а продажи дольше висят в очереди.
    private static TimeSpan CurrentSyncInterval => SyncInterval;

    private readonly ISalesApiService _sales;
    private readonly IAuthApiService _auth;
    private readonly ISyncConflictResolver _syncConflictResolver;
    private readonly ICatalogCacheService _catalogCache;
    private readonly NurMarketKassa.Core.Contracts.IAutonomousAuthService _autonomous;
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private Task? _loopTask;

    /// <summary>Догрузка истории продаж с сервера: первый проход сразу, дальше раз в полчаса.
    /// Чаще незачем — это не продажи текущей кассы, а чужие чеки для аналитики.</summary>
    private static readonly TimeSpan HistoryBackfillInterval = TimeSpan.FromMinutes(30);
    private DateTime _lastHistoryBackfillUtc = DateTime.MinValue;
    private bool _disposed;

    public SyncService(
        ISalesApiService sales,
        IAuthApiService auth,
        ISyncConflictResolver syncConflictResolver,
        ICatalogCacheService catalogCache,
        IShiftApiService shiftApi,
        NurMarketKassa.Core.Contracts.IAutonomousAuthService autonomous)
    {
        _autonomous = autonomous;
        _sales = sales;
        _auth = auth;
        _syncConflictResolver = syncConflictResolver;
        Core.Application.SyncConflictResolver.Log ??= message => PosLogger.Log(message, "STOCK"); // 2026-11-01: «stale server qty … keeping» в журнале
        _catalogCache = catalogCache;
        _shiftApi = shiftApi;
    }

    private readonly IShiftApiService _shiftApi;

    private static readonly HashSet<string> WarnedForeignShifts = new(StringComparer.OrdinalIgnoreCase);

    // 2026-12-10 (жалоба бэкенда, тысячи запросов с кодом 400): паузы между повторами. Чеки очереди, на которые сервер ответил «смена не открыта/закрыта», ждут открытия смены
    // (контекст — id активной смены кассы) или растущую паузу до 10 мин; закрытия смен, которые сервер не принимает, — ту же растущую паузу. Записи не удаляются.
    internal static readonly RetryBackoff ShiftRefusalBackoff = new();
    internal static readonly RetryBackoff ShiftCloseBackoff = new();

    /// <summary>2026-12-10: ручная отправка («Обновить», «Неотправленное → Отправить сейчас») паузы не ждёт.</summary>
    internal static void ResetRetryPauses()
    {
        ShiftRefusalBackoff.ClearAll();
        ShiftCloseBackoff.ClearAll();
        ShiftQueueGate.ReleaseHold(); // 2026-12-17: общая пауза «смена закрыта» тоже не ждёт ручной отправки
    }

    /// <summary>2026-10-29 (Б-1): момент создания службы — отсчёт паузы автоповтора после запуска кассы.</summary>
    private readonly DateTime _createdUtc = DateTime.UtcNow;

    /// <summary>Дожимает смены, закрытые на кассе, но не принятые сервером (см.
    /// PendingShiftCloseStore). Вызывается при каждом проходе синхронизации: как только сервер
    /// перестанет отклонять закрытие, смены закроются сами, без участия кассира.</summary>
    private async Task FlushPendingShiftClosesAsync(CancellationToken ct, ISet<string>? onlyShiftIds = null)
    {
        var pending = PendingShiftCloseStore.LoadAll().Where(e => onlyShiftIds is null || onlyShiftIds.Contains(e.ShiftId)).ToList(); // 2026-11-06: onlyShiftIds — ручная отправка из «Неотправленного» (тот же путь)
        if (pending.Count == 0)
            return;

        // 2026-09-29: смены, чьи продажи ещё в очереди, не закрываем — ждём досылки чеков.
        var shiftsWithQueuedSales = OfflinePendingSalesStore.LoadPendingForSync()
            .Select(e => e.ShiftId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in pending)
        {
            if (ct.IsCancellationRequested)
                return;

            if (shiftsWithQueuedSales.Contains(entry.ShiftId))
                continue;

            // 2026-10-30 (приёмка 1.17.65, «Важно»): отложенное закрытие смены привязано к компании. Вошли в другую компанию — чужую смену фоном не закрываем
            // (запись остаётся и сработает после входа в ту компанию); кассиру/в журнал — предупреждение, один раз за запуск.
            var currentCompanyId = CompanyInfoService.LastCompany?.Id;
            if (!string.IsNullOrEmpty(entry.CompanyId) && !string.IsNullOrEmpty(currentCompanyId)
                && !string.Equals(entry.CompanyId, currentCompanyId, StringComparison.OrdinalIgnoreCase))
            {
                if (WarnedForeignShifts.Add(entry.ShiftId))
                {
                    PosLogger.Log($"Очередь закрытий: смена {entry.ShiftId} закрыта на кассе в другой компании ({entry.CompanyId}), сейчас вход в {currentCompanyId} — фоном не закрываю, дождётся входа в ту компанию.", "WARNING");
                    PendingShiftCloseStore.RecordFailure(entry.ShiftId, Tr.T(
                        "Смена другой компании — войдите в ту компанию, и она закроется на сервере сама.",
                        "Башка компаниянын сменасы — ошол компанияга кириңиз, ал серверде өзү жабылат.",
                        "This shift belongs to another company — sign in to that company and it will close on the server by itself.",
                        "Bu vardiya başka bir şirkete ait — o şirkete giriş yapın, sunucuda kendiliğinden kapanır.",
                        "Bu smena boshqa kompaniyaga tegishli — o'sha kompaniyaga kiring, u serverda o'zi yopiladi."));
                }
                continue;
            }

            // 2026-10-27 (аудит кассы, В-7): смена из очереди сейчас — ТЕКУЩАЯ (сервер отдал её при «открыть смену» или касса
            // подхватила открытую смену при входе). Закрыть её фоном значило закрыть смену кассира посреди работы
            // («Смена не открыта»). Запись остаётся: обычное закрытие смены снимет её (CashShiftService.CloseShiftAsync).
            if (string.Equals(entry.ShiftId, PosApp.ActiveShiftId, StringComparison.OrdinalIgnoreCase))
            {
                PosLogger.Log($"Очередь закрытий: смена {entry.ShiftId} сейчас активна на кассе — фоном не закрываю.", "SHIFT");
                continue;
            }

            // 2026-10-27 (Н-14): тот же POST, что у живого закрытия, — с повтором и округлением сумм («не более 2 цифр после запятой»).
            // Раньше очередь повторяла голый POST и получала тот же отказ при каждой попытке.
            // 2026-12-10 (жалоба бэкенда: «закрыть смену» каждые несколько секунд, 400): отказавшее закрытие ждёт растущую паузу, а не повторяется на каждом проходе (15 с).
            // Ручная отправка («Неотправленное») паузу не ждёт.
            if (onlyShiftIds is null && ShiftCloseBackoff.IsWaiting(entry.ShiftId, DateTime.UtcNow))
                continue;
            // 2026-12-26 (логи сервера: close/ смены, закрытой в ноябре, — 401 раз за день): после постоянного отказа (4xx) — пауза до часов, хранится в файле очереди
            // (перезапуск кассы и «Обновить» её не сбрасывают). Ручная отправка («Неотправленное») паузу не ждёт.
            if (onlyShiftIds is null && PendingShiftCloseStore.IsPaused(entry, DateTime.UtcNow))
                continue;

            var (outcome, error, status) = await ShiftCloseRetry.CloseDetailedAsync(_shiftApi, entry.ShiftId, entry.ClosingCash, ct).ConfigureAwait(false);
            if (outcome is ShiftCloseOutcome.Closed or ShiftCloseOutcome.AlreadyClosed)
            {
                // AlreadyClosed: смену закрыли где-то ещё (например, в веб-панели) — очередь об этом не знает.
                if (outcome == ShiftCloseOutcome.AlreadyClosed)
                {
                    PosLogger.Log($"Очередь закрытий: сервер ответил «{error}» — смена {entry.ShiftId} уже закрыта (автозакрытие/сайт), запись убрана из очереди, повторов не будет.", "SHIFT");
                    // 2026-12-10 (аудит 10.12, п. 10): сервер закрыл смену сам (полночь, 24 ч) — пересчёт кассира (closing_cash) на сервер уже не попадёт.
                    // Сохраняем его в журнале смены и в логе, чтобы владелец мог сверить; сама запись очереди убирается как раньше.
                    RememberLostClosingCash(entry);
                }
                ShiftCloseBackoff.Clear(entry.ShiftId);
                PendingShiftCloseStore.Remove(entry.ShiftId);
            }
            else
            {
                // Сервер всё ещё не принимает — пробуем в следующий раз, в журнал пишем
                // только смену попыток, чтобы не засорять его одной и той же строкой.
                // 2026-12-26 (логи сервера): постоянный отказ 4xx — растущая пауза до 6 ч (запись видна в «Неотправленном»); сеть/5xx — прежняя пауза до 10 мин.
                var permanent = ShiftCloseRetry.IsPermanentRefusal(status);
                if (permanent)
                    PendingShiftCloseStore.RecordRefusal(entry.ShiftId, error, DateTime.UtcNow);
                else
                    PendingShiftCloseStore.RecordFailure(entry.ShiftId, error);
                var pause = ShiftCloseBackoff.RecordFailure(entry.ShiftId, DateTime.UtcNow);
                if (permanent)
                    pause = PendingShiftCloseStore.TryGet(entry.ShiftId) is { NextTryUtc: { } next } ? next - DateTime.UtcNow : pause;
                PosLogger.Log($"Очередь закрытий: смена {entry.ShiftId} не закрыта ({error}) — следующая попытка не раньше чем через {pause.TotalSeconds:0} с.", "SHIFT");
            }
        }
    }

    /// <summary>2026-12-10 (аудит 10.12, п. 10): пересчёт кассира при закрытии без связи, который сервер уже не примет (смену он закрыл сам) — в журнал событий смены (вид
    /// <see cref="ShiftEventsStore.KindClosingRecountLost"/>, сумма = то, что насчитал кассир) и в лог. Нет суммы или она нулевая — писать нечего.</summary>
    private static void RememberLostClosingCash(PendingShiftCloseStore.Entry entry)
    {
        try
        {
            if (!double.TryParse(entry.ClosingCash, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var cash) || Math.Abs(cash) < 0.005)
                return;
            // 2026-12-11 (раунд 4): оповещение владельцу — один раз на смену (повторная запись после сбоя события уже не новая).
            var alreadyKnown = ShiftEventsStore.ListForShift(entry.ShiftId, ShiftEventsStore.KindClosingRecountLost).Count > 0;
            // 2026-12-11 (ревью денег): ключ события — по id смены, без метки времени: если касса упала между записью и снятием записи очереди закрытий, повтор события не задвоит (уникальный индекс вид+источник).
            ShiftEventsStore.Record(ShiftEventsStore.KindClosingRecountLost, entry.ShiftId, ShiftEventsStore.RecountLostKey(entry.ShiftId), cash,
                "closing_cash=" + entry.ClosingCash);
            PosLogger.Log($"Смена {entry.ShiftId} закрыта сервером сама; пересчёт кассира {entry.ClosingCash} сом на сервер не попал — сверьте с ящиком.", "WARNING");
            if (!alreadyKnown)
                NotifyOwnerAboutLostRecount(entry.ShiftId, cash);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Пересчёт кассира по смене {entry.ShiftId} не сохранён: {ex.Message}", "WARNING");
        }
    }

    /// <summary>2026-12-11 (раунд 4): отдельное оповещение владельцу в Telegram — сводка смены уходит в момент закрытия кассиром, а потерянный пересчёт выясняется позже (при досылке очереди закрытий) и при серверном боте
    /// касса сводку не шлёт. Один раз на смену (по <see cref="ShiftEventsStore.RecountLostKey"/>); с суммой пересчёта и датой.</summary>
    private static void NotifyOwnerAboutLostRecount(string? shiftId, double cash)
    {
        try
        {
            if (!TelegramBotService.IsConfigured)
                return;
            var sum = MoneyText.Som((decimal)cash);
            var when = DateTime.Now.ToString("dd.MM.yyyy HH:mm");
            var text = TelegramBotService.BuildAlert(
                Tr.T("Смена закрыта сервером, пересчёт кассира не принят", "Смена сервер тарабынан жабылды, кассирдин эсеби кабыл алынган жок", "Shift closed by the server, cashier's count not accepted",
                    "Vardiya sunucu tarafından kapatıldı, kasiyerin sayımı kabul edilmedi", "Smena server tomonidan yopildi, kassir hisobi qabul qilinmadi"),
                Tr.T($"Касса: смену закрыл сервер сам, пересчёт кассира {sum} на сервер не попал ({when}). Сверьте деньги в ящике с отчётом смены.",
                    $"Касса: сменаны сервер өзү жапты, кассирдин эсеби {sum} серверге жеткен жок ({when}). Кассадагы акчаны смена отчету менен салыштырыңыз.",
                    $"Till: the server closed the shift itself; the cashier's count of {sum} did not reach the server ({when}). Check the cash in the drawer against the shift report.",
                    $"Kasa: vardiyayı sunucu kendisi kapattı; kasiyerin {sum} sayımı sunucuya ulaşmadı ({when}). Çekmecedeki parayı vardiya raporuyla karşılaştırın.",
                    $"Kassa: smenani server o'zi yopdi; kassirning {sum} hisobi serverga yetmadi ({when}). Qutidagi pulni smena hisoboti bilan solishtiring."));
            Task.Run(async () =>
            {
                var error = await TelegramBotService.SendAsync(text).ConfigureAwait(false);
                if (error != null)
                    PosLogger.Log($"Оповещение владельцу о потерянном пересчёте не ушло ({error}).", "WARNING");
            }).FireAndForget("синхронизация: оповещение о потерянном пересчёте"); // 2026-12-17: ошибка фона — в журнал
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Оповещение о потерянном пересчёте не отправлено: {ex.Message}", "WARNING");
        }
    }

    public event EventHandler? StateChanged;

    public bool IsOnline { get; private set; }

    public bool IsSyncInProgress { get; private set; }

    public string StatusText { get; private set; } = Tr.T("Проверка связи…", "Байланыш текшерилүүдө…", "Checking connection…",
        "Bağlantı kontrol ediliyor…", "Aloqa tekshirilmoqda…");

    public void Start()
    {
        if (_loopTask != null)
            return;

        foreach (var entry in OfflinePendingSalesStore.LoadAll())
        {
            if (!string.Equals(entry.Status, OfflineSaleEntry.Syncing, StringComparison.OrdinalIgnoreCase))
                continue;

            OfflinePendingSalesStore.MarkFailed(entry.Id, "Синхронизация была прервана перезапуском кассы.", retryable: true);
        }

        try { OfflinePendingSalesStore.MigrateOutcomeUnknown(); } // 2026-12-07 (ревью денег): старые записи с idempotency_conflict — «исход неизвестен», а не «отклонён»
        catch (Exception ex) { PosLogger.Log($"OFFLINE: миграция отметки «исход неизвестен» не удалась: {ex.Message}", "WARNING"); }

        QueuedSaleRef.Reconcile(); // 2026-12-03: чек отправлен, а привязки к номеру продажи не успели перенестись (программу закрыли)

        // 2026-09-29: сервер ожил после аварии — очередь досылается сразу, а не через 45 с.
        ServerOutageMonitor.Recovered += OnServerRecovered;
        SessionExpiryMonitor.Changed += OnSessionChanged; // 2026-10-30
        // 2026-10-29: чек попал в очередь — досылаем через несколько секунд, а не на следующем такте; «Обновить» (SyncCenter) тоже досылает сразу.
        OfflinePendingSalesStore.Appended += OnQueueAppended;
        OfflineOperationsStore.Appended += OnQueueAppended; // 2026-10-29: возврат/оплата долга без связи — тоже сразу, если связь есть
        SyncCenter.QueueFlusher = async ct =>
        {
            ResetRetryPauses(); // 2026-12-10: «Обновить» — ручная отправка, паузы после отказов не ждёт
            await ProbeNowAsync(ct).ConfigureAwait(false);
            if (IsOnline)
                await SyncPendingAsync(ct, waitForGate: true).ConfigureAwait(false);
        };
        _loopTask = RunLoopAsync(_cts.Token);
        Current = this; // 2026-11-06: «Неотправленное» отправляет записи тем же путём (SyncService.Outbox.cs)
    }

    /// <summary>2026-12-03: паузы фоновой отправки чека, оформленного при живом сервере (0 — сразу). Всего ~1,5 мин; дальше чек досылает обычный цикл (45 с) или «сервер ожил».</summary>
    internal static readonly TimeSpan[] BackgroundSendPauses =
    {
        TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30),
    };

    /// <summary>2026-12-03 (владелец: «делай отправку фоново, чтобы оплата проходила моментально»): чек только что оформлен локально с ключом = id записи —
    /// отправляем сразу и повторяем с паузами, пока он в очереди. Проход очереди один на всех (_syncGate): одновременной двойной отправки одного чека нет,
    /// а сервер по ключу вернёт ту же продажу (replayed) при любом повторе.</summary>
    public void SendInBackground(string entryId)
    {
        if (_disposed || _autonomous.IsCurrentSessionAutonomous || string.IsNullOrWhiteSpace(entryId))
            return;
        Task.Run(async () =>
        {
            try
            {
                foreach (var pause in BackgroundSendPauses)
                {
                    if (pause > TimeSpan.Zero)
                        await Task.Delay(pause, _cts.Token).ConfigureAwait(false);
                    // Авария/вход заново — очередь дошлёт событие «сервер ожил»/«вошли» (OnServerRecovered/OnSessionChanged).
                    if (_disposed || ServerOutageMonitor.IsOutage || SessionExpiryMonitor.IsExpired)
                        return;
                    var entry = OfflinePendingSalesStore.TryGetById(entryId);
                    if (entry is null || entry.CheckoutCompleted || entry.ReviewNeeded
                        || string.Equals(entry.Status, OfflineSaleEntry.Synced, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(entry.Status, OfflineSaleEntry.Failed, StringComparison.OrdinalIgnoreCase))
                        return;
                    if (!IsOnline)
                        await ProbeNowAsync(_cts.Token).ConfigureAwait(false);
                    if (IsOnline)
                        await SyncPendingAsync(_cts.Token, waitForGate: true).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Фоновая отправка чека {entryId} не завершена: {ex.Message} — досылка продолжит по циклу.", "OFFLINE");
            }
        }).FireAndForget("синхронизация: досылка чека в фоне"); // 2026-12-17: ошибка фона — в журнал
    }

    /// <summary>2026-12-03: сколько подряд сетевых сбоев фоновой отправки (сбрасывается успехом). «Автономно» объявляем только при настоящей недоступности:
    /// не меньше трёх сбоев подряд И чек ждёт дольше минуты — а не из-за одного медленного ответа.</summary>
    private int _backgroundNetFailures;

    internal static readonly TimeSpan BackgroundOutageAfter = TimeSpan.FromSeconds(60);

    private bool IsSoftBackgroundFailure(OfflineSaleEntry entry)
    {
        if (!entry.BackgroundSend)
            return false;
        var failures = Interlocked.Increment(ref _backgroundNetFailures);
        var soft = failures < 3 || DateTimeOffset.Now - entry.CreatedAt < BackgroundOutageAfter;
        if (soft)
            PosLogger.Log($"OFFLINE replay: фоновая отправка чека {entry.Id} — сетевой сбой {failures} подряд, «Автономно» не объявляем (повторим).", "OFFLINE");
        return soft;
    }

    private void OnQueueAppended()
    {
        if (_disposed || _autonomous.IsCurrentSessionAutonomous || ServerOutageMonitor.IsOutage)
            return;
        Task.Run(async () =>
        {
            try
            {
                // 5 с: исходная оплата, оборвавшаяся по таймауту, могла дойти до сервера — ReplayOfflineSaleAsync сверяет корзину по ключу.
                await Task.Delay(TimeSpan.FromSeconds(5), _cts.Token).ConfigureAwait(false);
                if (IsOnline && !ServerOutageMonitor.IsOutage)
                    await SyncPendingAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Досылка очереди после продажи не удалась: {ex.Message}", "OFFLINE");
            }
        }).FireAndForget("синхронизация: досылка после продажи"); // 2026-12-17: ошибка фона — в журнал
    }

    public async Task ProbeNowAsync(CancellationToken ct = default)
    {
        if (_disposed || ct.IsCancellationRequested)
            return;

        // 2026-09-29: в аварии сервера (ServerOutageMonitor) связь проверяет только монитор — с
        // нарастающей паузой. Этот цикл (раз в 45 с) сервер не дёргает и продажи не досылает:
        // очередь уйдёт сразу по событию Recovered.
        if (ServerOutageMonitor.IsOutage)
        {
            IsOnline = false;
        }
        else
        {
            // 2026-10-04, отчёт о производительности (п. 6): одна общая проверка с шапкой кассы
            // (SharedConnectivityCheck) — и только если за минуту не было ни одного удачного ответа
            // сервера. Раньше здесь был свой GET / каждые 45 с, независимо от шапки (каждые 20 с).
            IsOnline = await SharedConnectivityCheck.CheckAsync(_auth.CanReachApiAsync, "SyncService", ct).ConfigureAwait(false);
        }

        LeaveOfflineModeIfBackOnline();
        UpdateStatusText();
        RaiseStateChanged();
    }

    /// <summary>Сколько офлайн-чеков проведено на сервере за время работы (для «отправлено N»).</summary>
    private int _replayedCount;

    /// <summary>2026-09-29: сервер снова отвечает после аварии — досылаем очередь (продажи, затем
    /// закрытия смен, внесения/изъятия — их дожимает окно кассы) и сообщаем итог кассиру через
    /// ServerOutageMonitor.NotifyQueueFlushed. Фоном: событие приходит из сетевого потока.</summary>
    /// <summary>2026-10-30 (приёмка 1.17.65, «Важно»): вошли заново (флаг «сессия недействительна» снят) — очередь чеков, операций и закрытий смен досылается сразу,
    /// а не через такт. Пока сессия недействительна, проход SyncPendingAsync ничего не отправляет и ничего не помечает ошибкой (запросы без токена бессмысленны),
    /// а новые чеки и операции продолжают копиться в очереди.</summary>
    private void OnSessionChanged()
    {
        if (_disposed || SessionExpiryMonitor.IsExpired || _autonomous.IsCurrentSessionAutonomous)
            return;
        Task.Run(async () =>
        {
            try
            {
                await ProbeNowAsync(_cts.Token).ConfigureAwait(false);
                if (IsOnline)
                    await SyncPendingAsync(_cts.Token, waitForGate: true).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Досылка очереди после повторного входа не завершена: {ex.Message}", "WARNING");
            }
        }).FireAndForget("синхронизация: досылка после повторного входа"); // 2026-12-17: ошибка фона — в журнал
    }

    private void OnServerRecovered()
    {
        if (_disposed || _autonomous.IsCurrentSessionAutonomous)
            return;

        Task.Run(async () =>
        {
            var startCount = Volatile.Read(ref _replayedCount);
            try
            {
                await ProbeNowAsync(_cts.Token).ConfigureAwait(false);
                if (IsOnline)
                    await SyncPendingAsync(_cts.Token, waitForGate: true).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Досылка очереди после восстановления связи не завершена: {ex.Message}", "OUTAGE WARNING");
            }

            var sent = Volatile.Read(ref _replayedCount) - startCount;
            ServerOutageMonitor.NotifyQueueFlushed(Math.Max(0, sent), OfflinePendingSalesStore.PendingCount);
        }).FireAndForget("синхронизация: досылка после восстановления связи"); // 2026-12-17: ошибка фона — в журнал
    }

    /// <summary>Снимает офлайн-режим, когда связь с сервером подтвердилась.
    ///
    /// PosApp.IsOfflineBootstrap выставлялся ОДИН раз — на экране входа — и больше не
    /// сбрасывался никогда. Если кассир вошёл, пока интернета не было, касса до конца сессии
    /// продавала «в офлайн»: каждый чек ложился в очередь, хотя связь давно вернулась, а в
    /// шапке при этом горело «Онлайн» (её рисует IsOnline, который проверяется постоянно).
    /// Именно это владелец и видел: «постоянно в офлайне, но показывает, что подключено».
    ///
    /// Обратно в офлайн по неудачной проверке НЕ переводим: разовый сбой пробы ещё не значит,
    /// что сервер недоступен, а продажа и так уйдёт в очередь сама, если запрос не пройдёт.
    /// Автономный режим (работа вообще без NurCRM) не трогаем — там офлайн не временный.</summary>
    private void LeaveOfflineModeIfBackOnline()
    {
        if (!PosApp.IsOfflineBootstrap)
            return;

        if (_autonomous.IsCurrentSessionAutonomous)
            return;

        PosApp.IsOfflineBootstrap = false;
        PosApp.OfflineBootstrapMessage = null;
        PosLogger.Log("Связь с сервером восстановлена — касса вышла из офлайн-режима.", "OFFLINE");
    }

    /// <summary>Смена аккаунта: каталог нового нужен сразу, а не через интервал, отсчитанный от
    /// последней загрузки каталога прежнего аккаунта (в логе — 80 с пустого склада).</summary>
    public void RequestCatalogSyncNow()
    {
        _lastCatalogSyncUtc = DateTime.MinValue;
        Task.Run(async () =>
        {
            try
            {
                await ProbeNowAsync().ConfigureAwait(false);
                if (IsOnline)
                    await SyncPendingAsync(_cts.Token).ConfigureAwait(false); // 2026-11-03 (С-14): с токеном службы — выход не ждёт эту досылку
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Каталог после смены аккаунта не загружен сразу: {ex.Message}", "CATALOG");
            }
        }).FireAndForget("синхронизация: каталог после смены аккаунта"); // 2026-12-17: ошибка фона — в журнал
    }

    public async Task TriggerSyncNowAsync(CancellationToken ct = default)
    {
        if (_disposed || ct.IsCancellationRequested)
            return;

        await SyncPendingAsync(ct).ConfigureAwait(false);
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(CurrentSyncInterval);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await ProbeNowAsync(ct).ConfigureAwait(false);
                if (IsOnline)
                    await SyncPendingAsync(ct).ConfigureAwait(false);
                // 2026-11-21: режим слабого устройства меняется на лету — период опроса берём заново на каждом шаге (раньше — один раз при запуске цикла).
                var interval = CurrentSyncInterval;
                if (timer.Period != interval)
                    timer.Period = interval;
                await timer.WaitForNextTickAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                StatusText = Tr.T("Синхронизация: ", "Шайкештирүү: ", "Sync: ", "Senkronizasyon: ", "Sinxronlash: ") + ServerOutageMonitor.UserText(ex);
                RaiseStateChanged();
                try
                {
                    await Task.Delay(CurrentSyncInterval, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task SyncPendingAsync(CancellationToken ct, bool waitForGate = false)
    {
        if (_disposed || ct.IsCancellationRequested)
            return;

        // 2026-10-30: сессия недействительна — очередь (продажи, закрытия смен, возвраты) ждёт повторного входа: запросы без токена
        // только засоряли бы журнал и могли бы пометить чеки отклонёнными. После входа флаг снимается, и всё уходит само.
        if (SessionExpiryMonitor.IsExpired)
            return;

        // waitForGate — досылка после аварии: дождаться идущего прохода, а не пропустить свой.
        if (waitForGate)
            await _syncGate.WaitAsync(ct).ConfigureAwait(false);
        else if (!await _syncGate.WaitAsync(0, ct).ConfigureAwait(false))
            return;

        try
        {
            IsSyncInProgress = true;
            UpdateStatusText();
            RaiseStateChanged();

            // 2026-12-07 (аудит 07.12, дыра №1): чеки «исход неизвестен» сверяются с сервером по ключу повтора (проведён — закрыт без повтора; ключа нет — отклонён).
            if (IsOnline)
            {
                try { await ReconcileOutcomeUnknownAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { PosLogger.Log($"OFFLINE: сверка чеков с неизвестным исходом не отработала: {ex.Message}", "WARNING"); }
            }

            // 2026-10-29: «Ошибка отправки» больше не тупик — до трёх автоповторов с паузами (см. OfflinePendingSalesStore.AutoRequeueFailed).
            // 2026-10-29 (приёмка 1.17.65, Б-1): первые 2 минуты после запуска автоповтор не включаем — старт не должен сразу садиться на долгий повтор.
            if (IsOnline && DateTime.UtcNow - _createdUtc >= ReplayErrorPolicy.AutoRetryStartupGrace)
            {
                try { OfflinePendingSalesStore.AutoRequeueFailed(MaxUnknownStateDeferrals); }
                catch (Exception ex) { PosLogger.Log($"OFFLINE: автоповтор отклонённых чеков не отработал: {ex.Message}", "WARNING"); }
            }

            // 2026-12-17: чеки, ждущие открытия смены (сервер ответил «смена закрыта»), на проход не берём и в журнал каждый проход не пишем (ShiftQueueGate).
            // 2026-12-22 (аудит №2, О-1): очередь не прочиталась (сбой базы) — чеки ждут следующего прохода, но возвраты, оплаты долга и закрытия смен ниже идут.
            IReadOnlyList<OfflineSaleEntry> pending;
            try { pending = SkipHeldByShiftGate(OfflinePendingSalesStore.LoadPendingForSync()); }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                PosLogger.Log($"OFFLINE: очередь чеков не прочитана ({ex.GetType().Name}: {ex.Message}) — чеки на этом проходе пропущены.", "ERROR");
                pending = Array.Empty<OfflineSaleEntry>();
            }

            // Без этой записи застрявшую очередь невозможно разобрать по журналу: у чека,
            // который ни разу не пытались отправить, LastError пуст, и в окне «Некорректные
            // чеки» он выглядит так же, как только что поставленный в очередь. Пишем только
            // когда очередь не пуста — иначе журнал заполнится строками ни о чём.
            if (pending.Count > 0)
            {
                PosLogger.Log(
                    $"OFFLINE очередь: {pending.Count} чек(ов), связь {(IsOnline ? "есть" : "нет")}"
                    + (IsOnline ? ", отправляю" : ", жду связи"),
                    "OFFLINE");
            }

            if (IsOnline && pending.Count > 0)
                await SyncBatchAsync(pending, ct).ConfigureAwait(false);

            // 2026-10-29: возвраты и оплаты долга, оформленные без связи, — ПОСЛЕ чеков очереди (возврат по чеку из очереди ждёт его отправки).
            if (IsOnline && !ServerOutageMonitor.IsOutage)
                await ReplayOfflineOperationsAsync(ct).ConfigureAwait(false);
            // 2026-12-26 (аудит кассы, п.2): журнал удалений из чеков без оплаты, который не ушёл из-за отсутствия связи, — досылаем.
            if (IsOnline && !ServerOutageMonitor.IsOutage)
                await CartDeletions.FlushPendingAsync(_sales as IPosCartDeletionsApi, ct).ConfigureAwait(false);
            if (IsOnline)
                SyncCenter.RecordSuccess("queue"); // 2026-10-29: «Синхронизация: HH:mm:ss» в подсказке индикатора связи

            // 2026-09-29: закрытия смен — ПОСЛЕ продаж (раньше шли первыми). Смена, закрытая в
            // аварии сервера, закрывается на сервере только когда её чеки уже там: закрой её
            // раньше — досылка чеков этой смены получила бы отказ «смена закрыта».
            if (IsOnline && !ServerOutageMonitor.IsOutage)
                await FlushPendingShiftClosesAsync(ct).ConfigureAwait(false);

            // 2026-10-29: клиенты и долги — в кэш кассы для «в долг» и оплаты долга без связи (раз в 30 / 5 минут, когда связь есть).
            if (IsOnline && !ServerOutageMonitor.IsOutage)
                await OfflineClientCache.RefreshIfStaleAsync(ct).ConfigureAwait(false);

            // 2026-10-27 (аудит кассы, С-3): предоплаты долга, не доехавшие до сервера (касса закрыта сразу после продажи) — довносим.
            if (IsOnline && !ServerOutageMonitor.IsOutage)
                await PosCheckoutService.ResumePendingDebtPrepaymentsAsync(_sales, ct).ConfigureAwait(false);

            // История продаж других касс этого же аккаунта. Раньше её добирал раздел ABC при
            // открытии — и на кассе с пустой историей окно висело минутами. Здесь это фоновая
            // работа: порциями, никто не ждёт.
            if (IsOnline && DateTime.UtcNow - _lastHistoryBackfillUtc >= HistoryBackfillInterval)
            {
                _lastHistoryBackfillUtc = DateTime.UtcNow;
                try
                {
                    var added = await SalesHistoryBackfillHook.RunAsync(ct).ConfigureAwait(false);
                    if (added > 0)
                        PosDataEvents.RaiseSalesChanged();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"История продаж не догружена: {ex.Message}", "WARNING");
                }
            }

            if (IsOnline && DateTime.UtcNow - _lastCatalogSyncUtc >= CatalogSyncInterval)
            {
                try
                {
                    // Must go through the same ICatalogCacheService instance the UI catalog
                    // reads from — the static CatalogCacheService.Products list used to be
                    // refreshed independently here, creating a second set of product-tile
                    // instances the UI never saw. Any stock decrement StockSyncService then
                    // applied (via CatalogCacheService.Products) landed on those orphaned
                    // tiles instead of the ones bound to the screen, so a sale's stock
                    // decrement silently never appeared until the next full app restart.
                    // 2026-10-04, отчёт о производительности (п. 5): раз в 2 мин — только проверка «версии»
                    // каталога (1 запрос); весь каталог — при её изменении и раз в 15 мин (остатки).
                    await _catalogCache.SyncCatalogIfChangedAsync(ct).ConfigureAwait(false);
                    _lastCatalogSyncUtc = DateTime.UtcNow;
                }
                catch
                {
                    /* каталог обновится при следующем цикле */
                }
            }
        }
        finally
        {
            IsSyncInProgress = false;
            UpdateStatusText();
            RaiseStateChanged();
            _syncGate.Release();
        }
    }

    /// <summary>2026-10-29 (аварийный аудит кассы, п. 4): сколько проходов подряд сервер может не ответить «прошла ли оплата»,
    /// прежде чем чек уходит в «Требует проверки» (проход раз в 45 с — около 15 минут).</summary>
    private const int MaxUnknownStateDeferrals = 20;

    /// <summary>2026-12-22 (аудит №2, О-1): неожиданные ошибки досылки по чеку (не сеть, не ответ сервера) — счёт до «Требует проверки».</summary>
    private const int MaxUnexpectedReplayFailures = 5;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _unexpectedReplayFailures = new(StringComparer.Ordinal);

    private async Task SyncBatchAsync(IReadOnlyList<OfflineSaleEntry> pending, CancellationToken ct)
    {
        // 2026-12-10 (жалоба бэкенда: ~85 запросов «начать продажу»+«оплатить» в минуту с кодом 400, пока смена закрыта): чек, на который сервер ответил «смена не открыта/закрыта», ждёт —
        // пока кассир не откроет смену (меняется id активной смены) или растущую паузу (30 с … 10 мин). Чек остаётся в очереди, не удаляется; сервер он больше не долбит.
        pending = SkipWaitingForShift(pending);
        if (pending.Count == 0)
            return;
        var stopBatch = false;
        var noCauseFailures = 0;
        // 2026-10-06, ТЗ ч.12, п. 3.6: сначала — пакетом (до 50 чеков одним запросом, SyncService.BatchReplay.cs);
        // что пакет не провёл ясно — по одному, как раньше.
        var (stopAll, batchSkip) = await TryBatchReplayAsync(pending, ct).ConfigureAwait(false);
        if (stopAll)
            return;
        foreach (var entry in pending)
        {
            ct.ThrowIfCancellationRequested();
            // Проведён пакетом или ждёт повтора пакетом (тем же ключом) — по одному его слать нельзя.
            // 2026-12-25 (ответ сервера #0026a): чек, переданный из пакета одиночной досылке (обе отметки, см. HandOverToSingle), идёт по одному тем же ключом.
            if (batchSkip.Contains(entry.Id) || (entry.BatchCheckoutAttempted && !entry.QuickCheckoutAttempted && !_batchMissing))
                continue;
            // 2026-09-29: сервер снова лёг посреди досылки — остальные чеки ждут восстановления,
            // а не бьются в него по очереди (раньше на 5xx цикл шёл дальше по всему списку).
            if (!IsOnline || ServerOutageMonitor.IsOutage)
                break;

            // 2026-12-22 (аудит №2, Б-1): запись перечитывается под замком — чек, очищенный без отправки или проведённый после снимка очереди, не уходит.
            if (!OfflinePendingSalesStore.MarkSyncing(entry.Id))
            {
                PosLogger.Log($"OFFLINE replay: чек {entry.Id} больше не ждёт отправки (очищен или проведён) — пропускаю.", "OFFLINE");
                continue;
            }
            UpdateStatusText();
            RaiseStateChanged();

            try
            {
                var saleId = await ReplayOfflineSaleAsync(entry, ct).ConfigureAwait(false);
                PosLogger.Log($"OFFLINE replay: чек {entry.Id} проведён на сервере, продажа {saleId ?? "—"}.", "OFFLINE");
                OfflinePendingSalesStore.MarkSynced(entry.Id, saleId);
                OfflinePendingSalesStore.RemoveSynced(entry.Id);
                ShiftRefusalBackoff.Clear(entry.Id); // 2026-12-10
                Interlocked.Increment(ref _replayedCount);
                Interlocked.Exchange(ref _backgroundNetFailures, 0); // 2026-12-03: сервер ответил — счёт сбоев фоновой отправки заново
                if (entry.BackgroundSend)
                    BackgroundCheckoutNotice.RaiseSent(entry.Id, saleId);
                // Соседи перестают вычитать этот чек из остатка, как только увидят его на сервере.
                Lan.LanJournal.PublishUploaded(entry.Id, saleId);
            }
            catch (ReplayDeferredException ex)
            {
                // 2026-10-04: checkout этой корзины отправлен недавно — сервер мог его ещё не довести.
                // Чек ждёт в очереди, следующие досылаются (SyncService.LegacySettle.cs).
                // 2026-10-29 (аварийный аудит кассы, п. 4): слишком много отложений — «Требует проверки» (failed), очередь идёт дальше.
                OfflinePendingSalesStore.MarkFailed(entry.Id, ex.Message, retryable: !ex.NeedsReview, outcomeUnknown: ex.OutcomeUnknown);
                PosLogger.Log($"OFFLINE replay: чек {entry.Id} {(ex.NeedsReview ? "требует проверки" : "отложен")} — {ex.Message}",
                    ex.NeedsReview ? "WARNING" : "OFFLINE");
                if (ex.NeedsReview)
                    NotifyOwnerAboutRejected(entry, ex.Message);
            }
            catch (HttpRequestException ex) when (ex.InnerException is null && ++noCauseFailures < 3)
            {
                // 2026-10-29 (п. 4): ошибка HTTP без причины от сокета/TLS (не обрыв сети) — это не «Офлайн»: чек остаётся в очереди,
                // следующие досылаются дальше. Три таких подряд — похоже на сбой сервера, прекращаем проход.
                // 2026-10-29: в карточке чека — причина простыми словами («нет соединения», «таймаут»), а не английский текст .NET.
                OfflinePendingSalesStore.MarkFailed(entry.Id, ServerOutageMonitor.Describe(ex), retryable: true);
                PosLogger.Log($"OFFLINE replay: чек {entry.Id} — ошибка запроса без обрыва связи, пропускаю: {ex.Message}", "OFFLINE");
            }
            catch (HttpRequestException ex) when (IsSoftBackgroundFailure(entry))
            {
                // 2026-12-03: фоновая отправка только что оформленного чека — сбой связи не включает «Автономно» сразу; чек ждёт, SendInBackground повторит с паузой.
                OfflinePendingSalesStore.MarkFailed(entry.Id, ServerOutageMonitor.Describe(ex), retryable: true);
                break;
            }
            catch (HttpRequestException ex)
            {
                // 2026-10-29: «Офлайн» ставим только при настоящем обрыве (есть причина от сокета/TLS); иначе (3 сбоя подряд) просто стоп прохода.
                if (ex.InnerException is not null)
                    IsOnline = false;
                OfflinePendingSalesStore.MarkFailed(entry.Id, ServerOutageMonitor.Describe(ex), retryable: true);
                // 2026-10-04: досылка не дошла до сервера — это авария, а не «единичный сбой»: следующие
                // оплаты сразу идут в очередь, без ожидания сервера (раньше монитор оставался
                // «Онлайн/Degraded», и следующий чек снова ждал 1,8 с). Только настоящий обрыв (с
                // причиной от сокета/TLS): «не удалось сверить корзину» из ReplayOfflineSaleAsync —
                // не авария.
                if (ex.InnerException is not null)
                    ServerOutageMonitor.ReportFailure(ReplayContext, ex, hard: true);
                break;
            }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested && IsSoftBackgroundFailure(entry))
            {
                // 2026-12-03: медленный ответ на фоновую отправку — не «офлайн» (см. IsSoftBackgroundFailure); тот же ключ уйдёт повтором.
                OfflinePendingSalesStore.MarkFailed(entry.Id, ServerOutageMonitor.Describe(ex), retryable: true);
                break;
            }
            catch (TaskCanceledException ex)
            {
                IsOnline = false;
                OfflinePendingSalesStore.MarkFailed(entry.Id, ServerOutageMonitor.Describe(ex), retryable: true);
                if (!ct.IsCancellationRequested)
                    ServerOutageMonitor.ReportFailure(ReplayContext, ex, hard: true);
                break;
            }
            catch (ApiException ex)
            {
                // Раньше ЛЮБАЯ ошибка сервера означала "failed навсегда": ничто в приложении не
                // возвращает запись из failed обратно в очередь, то есть деньги взяты, а продажа
                // в NurCRM не попадает никогда. Временные сбои (5xx, таймаут шлюза, «слишком
                // много запросов») к этому не относятся — их надо повторить. Отказ по существу
                // (4xx: нет товара, неверные данные) повтором не лечится и остаётся failed.
                // 2026-10-04: 409/423/425 («запрос с этим ключом ещё выполняется») — тоже временный:
                // раньше такой чек уходил в «Некорректные чеки», хотя продажа на сервере проводится.
                // 2026-10-29 (жалоба «чеки сами не уходят», тариф «Старт»): решение в ReplayErrorPolicy. 4xx без JSON-тела (прокси, защита
                // шлюза, страница провайдера) — не отказ NurCRM, чек повторится; 402/403 (тариф, подписка, права) — тоже ждёт в очереди, а не
                // «навсегда в ошибке». Отказ по существу (400/404/422 с JSON) остаётся «Ошибкой отправки»: три автоповтора и кнопка.
                var entryShiftBeforeRefusal = entry.ShiftId; // 2026-12-17: смена чека до снятия привязки ниже (для общей паузы ShiftQueueGate)
                var verdict = ReplayErrorPolicy.Classify(ex.StatusCode,
                    ex.Payload is { ValueKind: JsonValueKind.Object or JsonValueKind.Array });
                // Отказ про смену («смена закрыта») идёт обычным путём ниже (привязка к смене снимается), даже если код 403.
                var shiftRefusal = IsShiftRefusal(ex); // 2026-12-05: по коду ответа — на tr/uz в тексте нет ни «смен», ни «shift»
                if (verdict == ReplayVerdict.RetryNotifyOwner && shiftRefusal)
                    verdict = ReplayVerdict.Rejected;
                // 2026-11-13 (сервер bc1112): отказ «ниже закупки без права can_sell_below_cost» — не «ждём прав» (403 иначе RetryNotifyOwner: чек висел бы в очереди вечно), а отклонён с причиной.
                var belowCostDenied = BelowCostGuard.IsServerDenial(ex);
                if (belowCostDenied)
                {
                    verdict = ReplayVerdict.Rejected;
                    OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true); // «Требует проверки»: автоповтора нет, решает человек
                }
                // 2026-12-05: 403 по праву can_* — отказ по этому чеку, а не по тарифу: раньше он держал всю очередь (RetryNotifyOwner). «Требует проверки», остальные чеки идут дальше.
                var deniedRight = belowCostDenied ? null : ServerErrorCodes.DeniedRight(ex);
                if (deniedRight != null)
                {
                    verdict = ReplayVerdict.Rejected;
                    shiftRefusal = false;
                    OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true);
                }
                // 2026-10-29: «в долг» без связи — деловой отказ сервера (лимит долга, клиент удалён/заблокирован), в том числе 409, — не повод повторять:
                // чек уходит в «Требует проверки» с причиной, очередь идёт дальше. Обычный 409 «ключ ещё выполняется» остаётся временным.
                var debtBusinessReject = entry.OfflineDebt && OfflineRejection.IsBusinessConflict(ex);
                var retryable = !debtBusinessReject && (verdict != ReplayVerdict.Rejected
                                || PosCheckoutService.IsQuickTransientStatus(ex.StatusCode));
                // 2026-10-29 (аварийный аудит кассы, п. 8): 401 — токен не обновился (refresh отказал, сессия стёрта). Это не отказ
                // сервера по этому чеку: раньше вся очередь уходила в «отклонённые». Теперь чек ждёт входа, проход прекращается.
                if (ex.StatusCode == 401)
                {
                    retryable = true;
                    stopBatch = true;
                    PosLogger.Log($"OFFLINE replay: чек {entry.Id} — 401, сессия не обновлена; очередь ждёт повторного входа кассира.", "WARNING");
                }
                // 2026-10-04, стенд «сбои сервера»: сервер недоступен (502–504, 520–524, 408) или просит
                // паузу (429, 409 — ключ ещё выполняется) — остальные чеки ждут, а не идут по одному в
                // лежащий сервер (по 2–5 запросов на чек). Недоступность — ещё и авария: оплаты сразу в
                // очередь. 500 — ошибка конкретного чека: следующие чеки досылаются (чтобы один «плохой»
                // чек не держал всю очередь).
                if (ex.StatusCode is 408 or (>= 502 and <= 599))
                {
                    stopBatch = true;
                    if (!IsSoftBackgroundFailure(entry)) // 2026-12-03: фоновая отправка — шлюз/таймаут один раз ещё не авария
                        ServerOutageMonitor.ReportFailure(ReplayContext, ex, hard: true);
                }
                else if (ex.StatusCode is 409 or 423 or 425 or 429 && !debtBusinessReject)
                {
                    stopBatch = true;
                }
                // 2026-09-29: чек офлайн-смены (открыта в аварии сервера или без интернета) уходит без
                // shift_id, и сервер берёт открытую смену кассира. Пока её нет, отказ 4xx («смена
                // не открыта») временный: чек ждёт в очереди, пока кассир откроет смену, а не
                // уходит в «Некорректные чеки».
                if (!retryable
                    && entry.ShiftId?.StartsWith("offline-", StringComparison.OrdinalIgnoreCase) == true
                    && shiftRefusal)
                    retryable = true;
                var failText = belowCostDenied ? BelowCostGuard.ReplayRejectedText(ex, entry.CartJson)
                    : deniedRight != null ? ServerErrorCodes.RightDeniedReviewText(deniedRight, ex.Message)
                    : ex.Message;
                if (verdict == ReplayVerdict.RetryNotifyOwner)
                {
                    // Тариф/подписка/права: остальные чеки получат тот же ответ — проход прекращаем, чек ждёт; владельцу — одно оповещение.
                    stopBatch = true;
                    failText = Tr.T($"Сервер NurCRM пока не разрешает провести чек (код {ex.StatusCode}: тариф, подписка или права). Чек сохранён и уйдёт сам, как только сервер разрешит. Ответ сервера: {ex.Message}",
                        $"NurCRM сервери чекти өткөрүүгө азырынча уруксат бербей жатат (код {ex.StatusCode}: тариф, жазылуу же укуктар). Чек сакталды, сервер уруксат бергенде өзү жөнөтүлөт. Сервердин жообу: {ex.Message}",
                        $"The NurCRM server does not allow this receipt yet (code {ex.StatusCode}: plan, subscription or permissions). The receipt is saved and will be sent automatically once the server allows it. Server reply: {ex.Message}",
                        $"NurCRM sunucusu fişe henüz izin vermiyor (kod {ex.StatusCode}: tarife, abonelik veya yetkiler). Fiş kayıtlı, sunucu izin verince kendiliğinden gönderilecek. Sunucu yanıtı: {ex.Message}",
                        $"NurCRM serveri chekka hozircha ruxsat bermayapti (kod {ex.StatusCode}: tarif, obuna yoki huquqlar). Chek saqlandi, server ruxsat berishi bilan o'zi yuboriladi. Server javobi: {ex.Message}");
                    if (ServerErrorCodes.IsClientOutdated(ex)) // 2026-12-05: 426 — «обновите программу», кассиру тостом один раз за запуск
                    {
                        failText = ServerErrorCodes.ClientOutdatedText();
                        if (Interlocked.Exchange(ref _outdatedTold, 1) == 0)
                            CatalogCacheService.RaiseToast(failText, true);
                    }
                    NotifyOwnerAboutRejected(entry, failText);
                }
                else if (verdict == ReplayVerdict.Retry && ex.StatusCode is >= 400 and < 500 and not (401 or 408 or 409 or 423 or 425 or 429))
                {
                    // Ответ не от NurCRM (HTML/пустое тело): сеть или прокси «режет» запросы — не бьёмся по очереди, повторим на следующем проходе.
                    stopBatch = true;
                    failText = Tr.T($"Ответ не от сервера NurCRM (код {ex.StatusCode}) — похоже на сбой связи, прокси или страницу провайдера. Чек сохранён и повторится сам.",
                        $"NurCRM сервери жооп берген жок (код {ex.StatusCode}) — байланыш, прокси же провайдер бетинин бузулушуна окшойт. Чек сакталды, өзү кайталанат.",
                        $"The reply did not come from the NurCRM server (code {ex.StatusCode}) — looks like a connection, proxy or provider-page problem. The receipt is saved and will be retried automatically.",
                        $"Yanıt NurCRM sunucusundan gelmedi (kod {ex.StatusCode}) — bağlantı, proxy veya sağlayıcı sayfası sorunu gibi görünüyor. Fiş kayıtlı, kendiliğinden tekrar denenecek.",
                        $"Javob NurCRM serveridan kelmadi (kod {ex.StatusCode}) — aloqa, proksi yoki provayder sahifasi muammosiga o'xshaydi. Chek saqlandi, o'zi qayta uriniladi.");
                }
                // 2026-10-22 (аудит новой сборки, П1): сервер сам закрыл смену (автозакрытие в 23:00), а чек пробит в ней.
                // Отказ «смена закрыта» — не отказ по существу: чек не уходит в «Некорректные чеки» и не теряется. Привязку
                // к закрытой смене снимаем (как у офлайн-смен): следующая досылка идёт без shift_id (сервер возьмёт смену
                // по времени продажи sold_at или открытую на момент выгрузки), пока кассир не откроет новую смену.
                // 2026-10-30 (приёмка 1.17.65, «Важно»): чек «в долг» из офлайна НЕ переносим в чужую смену — без привязки сервер положил бы долг и
                // выручку в смену, открытую на момент выгрузки, а не в ту, где кассир взял деньги/выдал товар. Такой чек остаётся «Требует проверки».
                if (!retryable
                    && ex.StatusCode is >= 400 and < 500
                    && !string.IsNullOrWhiteSpace(entry.ShiftId)
                    && !entry.OfflineDebt
                    && !entry.ShiftId!.StartsWith("offline-", StringComparison.OrdinalIgnoreCase)
                    && shiftRefusal)
                {
                    retryable = true;
                    var closedShiftId = entry.ShiftId!;
                    OfflinePendingSalesStore.Update(entry.Id, e => e.ShiftId = "offline-closed-" + closedShiftId);
                    failText = Tr.T("Смена закрыта сервером — чек дождётся новой смены и уйдёт сам.",
                        "Смена сервер тарабынан жабылды — чек жаңы сменаны күтөт да өзү жөнөтүлөт.",
                        "The shift was closed by the server — the receipt will wait for a new shift and be sent automatically.",
                        "Vardiya sunucu tarafından kapatıldı — fiş yeni vardiyayı bekleyip kendiliğinden gönderilecek.",
                        "Smena server tomonidan yopilgan — chek yangi smenani kutadi va o'zi yuboriladi.");
                }
                // 2026-12-10 (жалоба бэкенда): отказ «смена не открыта/закрыта» (4xx) у чека, который остаётся в очереди, — это ожидание смены, а не повод слать то же самое каждые 15 с.
                // Чек не удаляется и не помечается ошибкой; пауза 30 с → 10 мин или до открытия смены. Остальные чеки на этом проходе не пробуем: у них будет тот же ответ.
                if (retryable && shiftRefusal && IsPlainClientRefusal(ex.StatusCode))
                {
                    var wait = ShiftRefusalBackoff.RecordFailure(entry.Id, DateTime.UtcNow, PosApp.ActiveShiftId);
                    stopBatch = true;
                    PosLogger.Log($"OFFLINE replay: чек {entry.Id} — сервер ответил {ex.StatusCode} «{ex.Message}» (нет открытой смены); чек остаётся в очереди, следующая попытка не раньше чем через {wait.TotalSeconds:0} с или после открытия смены.", "OFFLINE");
                    // 2026-12-17 («Нур маркет»: 87 чеков, отказы shift_closed каждые ~90 с весь день, кассир не знал): сервер сказал «нет открытой смены» — ждут ВСЕ чеки, зависящие от смены (не по одному),
                    // повтор не чаще раза в 15 минут или сразу после открытия смены; кассиру — одно оповещение «Смена закрыта … Откройте смену» (окно кассы помечает смену закрытой).
                    if (ShiftRefusal.IsNoOpenShiftRefusal(ex))
                    {
                        var until = ShiftQueueGate.Record(entryShiftBeforeRefusal, PosApp.ActiveShiftId, ShiftRefusal.LastShiftOf(ex), OfflinePendingSalesStore.LoadPendingForSync().Count);
                        PosLogger.Log($"OFFLINE replay: сервер сказал «смена закрыта/не открыта» — все чеки, ждущие смену, пауза до {until.ToLocalTime():HH:mm} или до открытия смены; чеки не удаляются.", "OFFLINE");
                    }
                }
                if (!retryable && entry.OfflineDebt)
                    failText = Tr.T($"Требует проверки: сервер не принял продажу «в долг», оформленную без связи (лимит долга, клиент удалён или заблокирован и т. п.). Чек и товар не потеряны — проверьте клиента и долг, затем верните чек в очередь или проведите вручную. Ответ сервера: {ex.Message}",
                        $"Текшерүү керек: сервер байланышсыз жасалган «карызга» сатууну кабыл алган жок (карыз лимити, кардар өчүрүлгөн же бөгөттөлгөн ж. б.). Чек жана товар жоголгон жок — кардарды жана карызды текшерип, чекти кезекке кайтарыңыз же кол менен өткөрүңүз. Сервердин жообу: {ex.Message}",
                        $"Needs review: the server did not accept the credit sale made without a connection (debt limit, client deleted or blocked, etc.). The receipt and goods are not lost — check the client and the debt, then return the receipt to the queue or process it manually. Server reply: {ex.Message}",
                        $"Kontrol gerekli: sunucu bağlantısız yapılan veresiye satışı kabul etmedi (borç limiti, müşteri silinmiş veya engellenmiş vb.). Fiş ve mal kaybolmadı — müşteriyi ve borcu kontrol edip fişi kuyruğa geri alın veya elle işleyin. Sunucu yanıtı: {ex.Message}",
                        $"Tekshirish kerak: server aloqasiz rasmiylashtirilgan «qarzga» sotuvni qabul qilmadi (qarz limiti, mijoz o'chirilgan yoki bloklangan va h. k.). Chek va tovar yo'qolmadi — mijoz va qarzni tekshirib, chekni navbatga qaytaring yoki qo'lda o'tkazing. Server javobi: {ex.Message}");
                OfflinePendingSalesStore.MarkFailed(entry.Id, failText, retryable, errorCodes: ServerErrorCodes.AllCodes(ex)); // 2026-12-23 (аудит №6, Н-2): коды — для кнопки PIN в «Некорректных чеках»
                PosLogger.Log(
                    $"OFFLINE replay: чек {entry.Id} — {(retryable ? "временная ошибка, повторим" : "отказ сервера")}: {ex.StatusCode} {ex.Message}",
                    retryable ? "OFFLINE" : "WARNING");
                if (!retryable)
                    NotifyOwnerAboutRejected(entry, failText);
            }
            catch (JsonException ex)
            {
                OfflinePendingSalesStore.MarkFailed(entry.Id, ex.Message, retryable: false);
                NotifyOwnerAboutRejected(entry, ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                // 2026-12-22 (аудит №2, О-1): неожиданная ошибка по одному чеку не оставляет его в «Отправляется» и не останавливает проход.
                // Чек ждёт следующего прохода (тот же ключ); после 5 таких сбоев подряд — «Требует проверки» (автоповтора нет, решает человек).
                var count = _unexpectedReplayFailures.AddOrUpdate(entry.Id, 1, (_, n) => n + 1);
                var review = count >= MaxUnexpectedReplayFailures;
                if (review)
                {
                    _unexpectedReplayFailures.TryRemove(entry.Id, out _);
                    OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true);
                }
                OfflinePendingSalesStore.MarkFailed(entry.Id, ex.Message, retryable: !review);
                PosLogger.Log($"OFFLINE replay: чек {entry.Id} — неожиданная ошибка ({ex.GetType().Name}: {ex.Message}), попытка {count}; "
                    + (review ? "требует проверки." : "повторим на следующем проходе."), review ? "ERROR" : "WARNING");
                if (review)
                    NotifyOwnerAboutRejected(entry, ex.Message);
            }

            UpdateStatusText();
            RaiseStateChanged();
            if (stopBatch)
                break;
        }
    }

    /// <summary>2026-12-10: 4xx — «отказ по существу» от сервера (не 401/408/409/423/425/429 — те ждут по своим правилам).</summary>
    internal static bool IsPlainClientRefusal(int? status) =>
        status is >= 400 and < 500 and not (401 or 408 or 409 or 423 or 425 or 429);

    /// <summary>2026-12-17: общая пауза очереди после ответа «смена закрыта» (<see cref="ShiftQueueGate"/>): чеки, зависящие от смены, на проход не берутся.</summary>
    private static IReadOnlyList<OfflineSaleEntry> SkipHeldByShiftGate(IReadOnlyList<OfflineSaleEntry> pending)
    {
        if (pending.Count == 0 || !ShiftQueueGate.IsActive)
            return pending;
        var active = PosApp.ActiveShiftId;
        return pending.Where(e => !ShiftQueueGate.IsHeld(e, active)).ToList();
    }

    /// <summary>2026-12-17: смена открыта (или кассир нажал «Открыть смену») — паузы после отказов «нет смены» снимаются и очередь уходит сразу, а не на следующем такте (45 с).</summary>
    public void SendQueueAfterShiftOpened()
    {
        ShiftQueueGate.Clear();
        ResetRetryPauses();
        if (_disposed || _autonomous.IsCurrentSessionAutonomous || SessionExpiryMonitor.IsExpired)
            return;
        Task.Run(async () =>
        {
            try
            {
                await ProbeNowAsync(_cts.Token).ConfigureAwait(false);
                if (IsOnline)
                    await SyncPendingAsync(_cts.Token, waitForGate: true).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Досылка очереди после открытия смены не завершена: {ex.Message}", "WARNING");
            }
        }).FireAndForget("синхронизация: досылка после открытия смены");
    }

    /// <summary>2026-12-10: чеки, которым ещё рано повторять (ждут открытия смены или паузу после отказа «смена не открыта»); остальные идут как обычно.</summary>
    private static IReadOnlyList<OfflineSaleEntry> SkipWaitingForShift(IReadOnlyList<OfflineSaleEntry> pending)
    {
        if (ShiftRefusalBackoff.Count == 0)
            return pending;
        var now = DateTime.UtcNow;
        var active = PosApp.ActiveShiftId;
        return pending.Where(e => !ShiftRefusalBackoff.IsWaiting(e.Id, now, active)).ToList();
    }

    /// <summary>2026-12-05: тост «обновите программу» уже показан.</summary>
    private static int _outdatedTold;

    /// <summary>2026-12-05: отказ про смену — по коду ответа (shift_closed / shift_not_owned / shift_required) на любом языке кассы; запасной признак — слово в тексте.</summary>
    private static bool IsShiftRefusal(ApiException ex) =>
        OfflineRejection.IsShiftCode(ex)
        || ShiftCloseRetry.ServerCode(ex) == "shift_not_found" // 2026-12-10 (ответ Умара): pos/sales/start с shift_id, которого нет на сервере
        // 2026-12-10 (аудит 10.12): слово в тексте — только когда сервер не прислал свой код: ответ с другим кодом (например, «скидка/сменить цену») не про смену и ждать открытия смены не должен.
        || (ShiftCloseRetry.ServerCode(ex) is null
            && (ex.Message.Contains("смен", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("shift", StringComparison.OrdinalIgnoreCase)));

    /// <summary>2026-10-29 (аварийный аудит кассы, п. 8): чек отклонён сервером или требует проверки — одно сообщение владельцу в Telegram
    /// (если бот подключён) на чек; деньги покупателя взяты, а продажи на сервере нет, и без оповещения это лежало бы днями.
    /// В шапке кассы об этом же говорит красная плашка «Отклонено: M» (MainStatusViewModel).</summary>
    private static void NotifyOwnerAboutRejected(OfflineSaleEntry entry, string? reason)
    {
        // 2026-12-03 (оплата моментальная, отправка в фоне): покупатель уже ушёл — кассир должен ЗАМЕТИТЬ отказ сервера сразу (тост под шапкой + красная плашка «Отклонено»),
        // чек не теряется: «Требует проверки» в «Истории кассы» с действиями «Повторить отправку» / «Закрыть без отправки».
        if (entry.BackgroundSend && !entry.OwnerNotified)
            BackgroundCheckoutNotice.RaiseRejected(entry, reason);
        try
        {
            if (entry.OwnerNotified)
                return;
            OfflinePendingSalesStore.Update(entry.Id, e => e.OwnerNotified = true);
            if (!TelegramBotService.IsConfigured)
                return;

            var total = "";
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(entry.CartJson) ? "{}" : entry.CartJson);
                total = " (" + CartDisplayHelper.TotalDue(doc.RootElement).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + ")";
            }
            catch
            {
                // сумма в сообщении необязательна
            }

            var why = string.IsNullOrWhiteSpace(reason) ? "—" : reason!.Trim();
            var when = entry.CreatedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm");
            var text = TelegramBotService.BuildAlert(
                Tr.T("Чек не отправился на сервер", "Чек серверге жөнөтүлгөн жок", "A receipt was not sent to the server",
                    "Fiş sunucuya gönderilemedi", "Chek serverga yuborilmadi"),
                Tr.T($"Касса: чек от {when}{total} не принят сервером NurCRM, а деньги покупатель уже отдал.\nПричина: {why}\nОткройте кассу, меню ☰, «Некорректные чеки»: проверьте чек и верните его в очередь либо проведите вручную.",
                    $"Касса: {when}{total} чек NurCRM серверине кабыл алынган жок, ал эми сатып алуучу акчаны берди.\nСебеби: {why}\nКассаны ачыңыз, меню ☰, «Туура эмес чектер»: чекти текшерип, кезекке кайтарыңыз же кол менен өткөрүңүз.",
                    $"Till: the receipt from {when}{total} was not accepted by the NurCRM server, but the customer has already paid.\nReason: {why}\nOpen the till, menu ☰, “Irregular receipts”: check the receipt and return it to the queue or process it manually.",
                    $"Kasa: {when}{total} tarihli fiş NurCRM sunucusu tarafından kabul edilmedi, müşteri ise parayı ödedi.\nNeden: {why}\nKasayı açın, menü ☰, «Hatalı fişler»: fişi kontrol edin ve kuyruğa geri alın ya da elle işleyin.",
                    $"Kassa: {when}{total} dagi chek NurCRM serveri tomonidan qabul qilinmadi, xaridor esa pulni to'ladi.\nSabab: {why}\nKassani oching, menyu ☰, «Noto'g'ri cheklar»: chekni tekshiring va navbatga qaytaring yoki qo'lda o'tkazing."));
            Task.Run(async () =>
            {
                var error = await TelegramBotService.SendAsync(text).ConfigureAwait(false);
                if (error != null)
                    PosLogger.Log($"OFFLINE: оповещение владельцу об отклонённом чеке не ушло ({error}).", "WARNING");
            }).FireAndForget("синхронизация: оповещение об отклонённом чеке"); // 2026-12-17: ошибка фона — в журнал
        }
        catch (Exception ex)
        {
            PosLogger.Log($"OFFLINE: оповещение об отклонённом чеке не отправлено: {ex.Message}", "WARNING");
        }
    }

    /// <summary>Подпись сбоя досылки для журнала монитора аварии (2026-10-04).</summary>
    private static string ReplayContext => Tr.T("досылка очереди", "кезекти жөнөтүү", "sending the queue",
        "kuyruğu gönderme", "navbatni yuborish");

    private async Task<string?> ReplayOfflineSaleAsync(OfflineSaleEntry entry, CancellationToken ct)
    {
        // Повтор ПОСЛЕ отправленного checkout'а. Раньше этой ветки не было: если ответ сервера не
        // дошёл (обрыв/таймаут), следующий цикл через 45 с просто проводил чек заново — деньги
        // списывались с покупателя один раз, а продажа появлялась в NurCRM дважды. Поля
        // SyncCartId/CheckoutSubmittedAt/CheckoutCompleted были объявлены под эту защиту, но
        // никогда не заполнялись — защита существовала только в комментарии.
        // 2026-09-23. Чек уже проведён на сервере, но запись вернулась в очередь. Так бывает,
        // когда касса закрылась (или её закрыли через диспетчер задач) между отметкой
        // CheckoutCompleted и удалением записи из очереди — а между ними идёт цикл сетевых
        // запросов по каждой позиции. При следующем запуске прерванная синхронизация
        // возвращается в pending_sync (см. MarkFailed(retryable: true) в начале файла).
        //
        // Проверка ниже раньше стояла с условием !entry.CheckoutCompleted, то есть выключалась
        // ровно в этом случае: код проваливался дальше и создавал вторую продажу с нуля.
        // Покупатель платил один раз, в NurCRM появлялось два чека и товар списывался дважды.
        if (entry.CheckoutCompleted)
        {
            PosLogger.Log(
                $"OFFLINE replay: чек {entry.Id} уже проведён ранее — повтор пропущен.",
                "OFFLINE");
            return entry.SyncedSaleId;
        }

        // 2026-09-28, BE-11: свежий чек очереди — одним запросом с Idempotency-Key = id записи
        // (SyncService.QuickReplay.cs). Повторная досылка тем же ключом дубля не создаёт.
        (bool Handled, string? SaleId) quick;
        try
        {
            quick = await TryQuickReplayAsync(entry, ct).ConfigureAwait(false);
        }
        finally
        {
            // 2026-12-23 (аудит №7, Д-2): токен PIN «в минус» этого чека — только на одну попытку досылки (токен не одноразовый, 5 мин).
            if (entry.AllowNegativeStock)
                OwnerPinConfirm.ClearForKey(entry.Id);
        }
        if (quick.Handled)
            return quick.SaleId;

        // 2026-12-11 (аудит 11.12, п. 1): ключ чека с «поштучно из пачки» уже мог уйти с sale_package, а признака сервера сейчас нет (список признаков не загружен/устарел
        // или сервер его убрал) — быстрый путь тело не собрал. Старым путём такой чек не шлём (вторая продажа при уже проведённой): ждём признак, потом «Требует проверки, исход неизвестен».
        // «В долг» и смешанную с безналом старый путь не шлёт и так (ниже — «Требует проверки»), им ожидание не нужно.
        if ((entry.QuickCheckoutAttempted || entry.BatchCheckoutAttempted) && !entry.OfflineDebt
            && !(string.Equals(entry.PaymentMethod, "mixed", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(entry.NonCashReceived))
            && !QuickCheckoutBody.SalePackageSupported() && EntryHasSalePackageLine(entry))
        {
            var deferrals = entry.ReplayDeferrals + 1;
            OfflinePendingSalesStore.Update(entry.Id, e => e.ReplayDeferrals = deferrals);
            var review = deferrals >= MaxUnknownStateDeferrals;
            PosLogger.Log($"OFFLINE replay: чек {entry.Id} с «поштучно из пачки» уже мог уйти быстрым путём, а признака сервера нет — старым путём не шлём ({deferrals} из {MaxUnknownStateDeferrals}).", "WARNING");
            throw new ReplayDeferredException(review
                ? Tr.T("Требует проверки: чек с товаром поштучно из пачки мог уже пройти на сервере, а повторить его тем же способом сейчас нельзя. Сверьте его с продажами на сервере.",
                    "Текшерүү керек: пачкадан даналап сатылган товары бар чек серверде өтүп кетиши мүмкүн, аны ошол эле жол менен азыр кайталоого болбойт. Сервердеги сатуулар менен салыштырыңыз.",
                    "Needs review: the receipt with items sold by the piece from a pack may already have gone through on the server, and it cannot be repeated the same way now. Compare it with the sales on the server.",
                    "Kontrol gerekli: paketten tek tek satılan ürün içeren fiş sunucuda geçmiş olabilir ve şu anda aynı yolla tekrarlanamaz. Sunucudaki satışlarla karşılaştırın.",
                    "Tekshirish kerak: pachkadan donalab sotilgan tovarli chek serverda o'tgan bo'lishi mumkin, uni hozir xuddi shu usulda takrorlab bo'lmaydi. Serverdagi sotuvlar bilan solishtiring.")
                : Tr.T("Чек с товаром поштучно из пачки ждёт ответа сервера — повтор отложен.", "Пачкадан даналап сатылган товары бар чек сервердин жообун күтүүдө — кайталоо кийинкиге калтырылды.",
                    "The receipt with items sold by the piece from a pack is waiting for the server — the retry is postponed.", "Paketten tek tek satılan ürün içeren fiş sunucuyu bekliyor — tekrar ertelendi.",
                    "Pachkadan donalab sotilgan tovarli chek serverni kutmoqda — takrorlash keyinga qoldirildi."))
            {
                NeedsReview = review,
                OutcomeUnknown = review,
            };
        }

        // 2026-11-01 (К-06, К2-07): старый путь не передаёт дату продажи (sold_at) — чек старше суток он провёл бы сегодняшним числом (в CRM и в чужую смену).
        if (IsTooOldForDatelessReplay(entry))
        {
            // 2026-11-02 (К3-05, аудит №2): текст журнала — по настоящему возрасту, а признак «старше срока сервера» (кнопка «Провести по PIN владельца») — только для чека старше 7 суток;
            // чек 1–7 суток отклонён по другой причине, PIN-проведение ему не к месту.
            var olderThanServer = DateTimeOffset.Now - entry.CreatedAt > ServerOfflineMaxAge;
            PosLogger.Log($"OFFLINE replay: чек {entry.Id} от {entry.CreatedAt:yyyy-MM-dd HH:mm} старше {(olderThanServer ? "7 суток" : "суток")}, быстрый путь не взял — старым путём без даты не провожу, на проверку.", "WARNING");
            OfflinePendingSalesStore.Update(entry.Id, e => { e.ReviewNeeded = true; if (olderThanServer) e.TooOldForServer = true; }); // 2026-11-01: признак для кнопки «Провести по PIN владельца»
            throw new ReplayDeferredException(TooOldReviewText(entry)) { NeedsReview = true };
        }

        // 2026-12-11 (аудит 11.12, блокер 1): чек с серверным купоном (promo_code) старым путём не отправляется — он не передаёт promo_code и провёл бы скидку купона как ручную.
        if (EntryHasPromoCode(entry))
        {
            OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true);
            var maybeSent = entry.QuickCheckoutAttempted || entry.BatchCheckoutAttempted; // 2026-12-11 (ревью денег): и пакетная досылка; сервер здесь не вызывался — текст без «сервер не принял»
            throw new ReplayDeferredException(CouponNotSentText(maybeSent)) { NeedsReview = true, OutcomeUnknown = maybeSent };
        }

        // 2026-10-29: «в долг» без связи старым путём (корзина → позиции → checkout) не отправляется: он не умеет передать клиента, предоплату и график долга,
        // и чек превратился бы в обычную продажу. Быстрый путь не взял чек — «Требует проверки», чек остаётся в кассе.
        if (entry.OfflineDebt)
            throw new ReplayDeferredException(Tr.T(
                "Продажа «в долг» не отправлена: быстрый способ отправки чека не подошёл. Чек сохранён — проведите его вручную на сайте или обратитесь к разработчику.",
                "«Карызга» сатуу жөнөтүлгөн жок: чекти жөнөтүүнүн тез ыкмасы туура келген жок. Чек сакталды — аны сайтта кол менен өткөрүңүз же өнүктүрүүчүгө кайрылыңыз.",
                "The credit sale was not sent: the fast sending method did not fit. The receipt is saved — process it by hand on the website or contact the developer.",
                "Veresiye satış gönderilmedi: hızlı gönderim yöntemi uymadı. Fiş kayıtlı — siteden elle işleyin veya geliştiriciye başvurun.",
                "«Qarzga» sotuv yuborilmadi: chekni yuborishning tez usuli to'g'ri kelmadi. Chek saqlandi — uni saytda qo'lda o'tkazing yoki dasturchiga murojaat qiling."))
            { NeedsReview = true };

        // 2026-11-27: смешанная оплата без связи старым путём тоже не отправляется — он передаёт только наличные (cash_received), безналичная часть потерялась бы.
        if (string.Equals(entry.PaymentMethod, "mixed", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(entry.NonCashReceived))
            throw new ReplayDeferredException(Tr.T(
                "Смешанная оплата не отправлена: быстрый способ отправки чека не подошёл. Чек сохранён — проведите его вручную на сайте или обратитесь к разработчику.",
                "Аралаш төлөм жөнөтүлгөн жок: чекти жөнөтүүнүн тез ыкмасы туура келген жок. Чек сакталды — аны сайтта кол менен өткөрүңүз же өнүктүрүүчүгө кайрылыңыз.",
                "The mixed payment was not sent: the fast sending method did not fit. The receipt is saved — process it by hand on the website or contact the developer.",
                "Karışık ödeme gönderilmedi: hızlı gönderim yöntemi uymadı. Fiş kayıtlı — siteden elle işleyin veya geliştiriciye başvurun.",
                "Aralash to'lov yuborilmadi: chekni yuborishning tez usuli to'g'ri kelmadi. Chek saqlandi — uni saytda qo'lda o'tkazing yoki dasturchiga murojaat qiling."))
            { NeedsReview = true };

        if (entry.CheckoutSubmittedAt is not null)
        {
            // Сверка по статусу КОРЗИНЫ (CartSaleSessionHelper.GetCheckoutStateAsync). Прежняя
            // спрашивала адрес продажи, всегда получала 404 и откладывала повтор навсегда.
            using var checkCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            checkCts.CancelAfter(TimeSpan.FromSeconds(5));
            var state = await CartSaleSessionHelper.GetCheckoutStateAsync(_sales, entry.SyncCartId, checkCts.Token)
                .ConfigureAwait(false);
            if (state == CartSaleSessionHelper.CartCheckoutState.Paid)
            {
                PosLogger.Log($"OFFLINE replay: чек {entry.Id} уже проведён на сервере — повтор пропущен.", "OFFLINE");
                OfflinePendingSalesStore.Update(entry.Id, e => e.CheckoutCompleted = true);
                return entry.SyncedSaleId;
            }

            if (state == CartSaleSessionHelper.CartCheckoutState.Unknown)
            {
                // Связь есть, но ответить "проводилась или нет" сервер не смог. Провести повторно
                // здесь — значит рискнуть дублем; ждём следующего цикла, чек остаётся в очереди.
                // 2026-10-29 (аварийный аудит кассы, п. 4): раньше здесь бросался HttpRequestException — SyncBatchAsync
                // принимал его за обрыв сети: ставил «Офлайн» при живой связи и прекращал досылку ВСЕХ следующих чеков.
                // Теперь чек откладывается (ReplayDeferredException: остальные идут дальше), а после MaxUnknownStateDeferrals
                // проходов уходит в «Требует проверки» (failed) — владелец решает вручную.
                var deferrals = entry.ReplayDeferrals + 1;
                OfflinePendingSalesStore.Update(entry.Id, e => e.ReplayDeferrals = deferrals);
                throw new ReplayDeferredException(deferrals >= MaxUnknownStateDeferrals
                    ? Tr.T("Требует проверки: сервер так и не подтвердил, прошла ли оплата этого чека. Сверьте его с продажами на сервере, затем верните в очередь или удалите.",
                        "Текшерүү керек: сервер бул чектин төлөмү өткөнүн же өтпөгөнүн ырастаган жок. Сервердеги сатуулар менен салыштырып, кийин кезекке кайтарыңыз же өчүрүңүз.",
                        "Needs review: the server never confirmed whether this receipt was paid. Compare it with the sales on the server, then return it to the queue or remove it.",
                        "Kontrol gerekli: sunucu bu fişin ödenip ödenmediğini hiç doğrulamadı. Sunucudaki satışlarla karşılaştırın, sonra kuyruğa geri alın veya silin.",
                        "Tekshirish kerak: server bu chek to'langan-to'lanmaganini hech tasdiqlamadi. Serverdagi sotuvlar bilan solishtiring, so'ng navbatga qaytaring yoki o'chiring.")
                    : "Не удалось проверить, прошла ли оплата — повтор отложен.")
                {
                    NeedsReview = deferrals >= MaxUnknownStateDeferrals,
                    OutcomeUnknown = deferrals >= MaxUnknownStateDeferrals, // 2026-12-07: сервер не сказал, прошла ли оплата — не «отклонён», а «исход неизвестен»
                };
            }

            if (state == CartSaleSessionHelper.CartCheckoutState.Open)
            {
                // 2026-10-04: «open» сразу после отправки может значить «сервер ещё проводит» — ждём
                // (SyncService.LegacySettle.cs), иначе вторая продажа на тот же чек.
                DeferWhileLegacyCheckoutMayRun(entry);

                // Сервер подтвердил: корзина ещё не оплачена — значит, прошлая оплата отклонена или
                // не дошла. Её содержимое пересобираем заново (см. RebuildReplayCartAsync): раньше
                // здесь шли «сразу к оплате» с тем, что лежит в корзине, и если сервер отклонил чек
                // из-за лишних позиций, повтор отклонялся точно так же — бесконечно.
                return await RebuildAndSubmitReplayAsync(entry, entry.SyncCartId!, ct).ConfigureAwait(false);
            }

            // Корзины больше нет (сервер убирает незакрытые корзины при закрытии смены, живой
            // случай — автозакрытие в 01:00). Оплаченной она быть не могла: оплаченные остаются
            // со статусом checked_out. Начинаем с новой корзины.
            PosLogger.Log($"OFFLINE replay: чек {entry.Id} — прежней корзины на сервере нет, собираю заново.", "OFFLINE");
            // 2026-12-25 (ответ сервера #0024a): стираем только корзину, отметку отправки оставляем. Старый путь ключ идемпотентности в продаже не хранит:
            // если сборка новой корзины сорвётся до checkout (обрыв sales/start, корзину заняла оплата кассира), чек без отметок ушёл бы быстрым путём или пакетом
            // с новым ключом — вторая продажа. С отметкой чек и дальше идёт только старым путём (QuickReplay/BatchReplay/LateAccept его не берут),
            // а следующий проход сверит пустую корзину как «нет» (Missing) и соберёт её заново — чек не застревает.
            OfflinePendingSalesStore.Update(entry.Id, e => e.SyncCartId = null);
        }

        return await RebuildAndSubmitReplayAsync(entry, null, ct).ConfigureAwait(false);
    }

    /// <summary>2026-12-05: досылка старым путём — только пока корзиной не занята оплата кассира (<see cref="ServerCartGate"/>). Корзина понадобилась кассиру до отправки checkout —
    /// чек откладывается (checkout не уходил, дубля быть не может). <paramref name="cartId"/> null — открыть новую (sales/start).</summary>
    private async Task<string?> RebuildAndSubmitReplayAsync(OfflineSaleEntry entry, string? cartId, CancellationToken ct)
    {
        using var lease = await ServerCartGate.EnterReplayAsync(ct).ConfigureAwait(false);
        try
        {
            if (cartId is null)
            {
                var start = await _sales.PosSalesStartAsync(entry.CashboxId, lease.Token).ConfigureAwait(false);
                cartId = CartDisplayHelper.TryCartId(start) ?? "";
                if (string.IsNullOrEmpty(cartId))
                    throw new ApiException("Сервер не вернул cart_id для синхронизации офлайн-чека.", 500);
            }

            await RebuildReplayCartAsync(entry, cartId, lease.Token).ConfigureAwait(false);
        }
        catch (Exception) when (lease.Preempted && !ct.IsCancellationRequested)
        {
            throw ReplayPreempted(entry);
        }

        if (!lease.TryCommit())
            throw ReplayPreempted(entry);
        return await SubmitReplayCheckoutAsync(entry, cartId, ct, lease).ConfigureAwait(false);
    }

    private static ReplayDeferredException ReplayPreempted(OfflineSaleEntry entry)
    {
        PosLogger.Log($"OFFLINE replay: чек {entry.Id} — серверная корзина понадобилась кассиру, досылка отложена до следующего прохода.", "OFFLINE");
        return new ReplayDeferredException(Tr.T(
            "Касса занята оплатой — чек отправится на следующем проходе.",
            "Касса төлөм менен алек — чек кийинки жолу жөнөтүлөт.",
            "The till is busy with a payment — the receipt will be sent on the next pass.",
            "Kasa ödeme ile meşgul — fiş sonraki geçişte gönderilecek.",
            "Kassa to'lov bilan band — chek keyingi o'tishda yuboriladi."));
    }

    /// <summary>Корзина на сервере = ровно позиции офлайн-чека. 2026-09-26, стресс-тест: оплата
    /// чека на 144 позиции прервалась по тайм-ауту посреди переноса позиций и ушла в очередь, а
    /// часть позиций осталась в серверной корзине. Досылка брала ту же корзину (sales/start
    /// отдаёт основную) и добавляла все 144 поверх — сервер отказал «Сумма, полученная
    /// наличными, меньше суммы продажи», и чек, за который покупатель уже заплатил, навсегда
    /// оседал в «Некорректных чеках». Обычная оплата корзину перед переносом очищает
    /// (StagingCartService, «ensure-empty»), досылка — нет.</summary>
    private async Task RebuildReplayCartAsync(OfflineSaleEntry entry, string cartId, CancellationToken ct)
    {
        // 2026-10-29 (приёмка 1.17.65, Б-1): лимит времени на чек. Чек на сотни позиций (по запросу на позицию) раньше держал очередь
        // по 12 минут. Теперь по истечении лимита чек откладывается (до checkout ещё не дошли — дубля быть не может), очередь идёт дальше.
        using var budgetCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var snapshot = JsonDocument.Parse(string.IsNullOrWhiteSpace(entry.CartJson) ? "{}" : entry.CartJson);
        var budget = ReplayErrorPolicy.RebuildBudget(CartDisplayHelper.EnumerateItems(snapshot.RootElement).Count()); // 2026-12-05: по размеру чека
        budgetCts.CancelAfter(budget);
        try
        {
            var removed = await CartSaleSessionHelper.EnsureServerCartEmptyAsync(_sales, cartId, budgetCts.Token).ConfigureAwait(false);
            if (removed > 0)
                PosLogger.Log($"OFFLINE replay: чек {entry.Id} — из серверной корзины убрано {removed} посторонних позиций.", "OFFLINE");

            // Общая с обычной оплатой выгрузка снимка (см. StagingCartService): она умеет строки
            // «Доп. услуга» и поштучную продажу из пачки. Прежняя local-копия этого цикла молча
            // пропускала строки без product_id и теряла sale_package_id.
            await StagingCartService.PushItemsFromSnapshotAsync(_sales, cartId, entry.CartJson, budgetCts.Token).ConfigureAwait(false);
            // 2026-12-05: чек с «Расходом» идёт скидкой — чужой процент на переиспользованной корзине снимается, а итог корзины сверяется с чеком ДО проведения (скидка не дважды и не потеряна).
            var expense = ExpenseLines.Has(entry.CartJson);
            await StagingCartService.ApplyOrderDiscountFromSnapshotAsync(_sales, cartId, entry.CartJson, budgetCts.Token,
                expense ? await _sales.PosCartGetAsync(cartId, budgetCts.Token).ConfigureAwait(false) : null).ConfigureAwait(false);
            if (expense)
                await CheckExpenseCartTotalAsync(entry, cartId, budgetCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && budgetCts.IsCancellationRequested)
        {
            PosLogger.Log($"OFFLINE replay: чек {entry.Id} — сборка корзины не уложилась в {budget.TotalSeconds:0} с, очередь идёт дальше.", "OFFLINE");
            throw new ReplayDeferredException(Tr.T(
                "Большой чек не успел собраться на сервере за отведённое время — очередь идёт дальше, чек будет отправлен на следующем проходе.",
                "Чоң чек сервердеги убакытка үлгүргөн жок — кезек улантылат, чек кийинки жолу жөнөтүлөт.",
                "The large receipt did not finish building on the server in time — the queue moves on and the receipt will be sent on the next pass.",
                "Büyük fiş sunucuda zamanında hazırlanamadı — kuyruk devam ediyor, fiş sonraki geçişte gönderilecek.",
                "Katta chek serverda vaqtida yig'ilmadi — navbat davom etadi, chek keyingi o'tishda yuboriladi."));
        }
    }

    /// <summary>2026-12-05: итог серверной корзины чека с «Расходом» должен сойтись с итогом кассира; не сошёлся — чек не проводим, «Требует проверки».</summary>
    private async Task CheckExpenseCartTotalAsync(OfflineSaleEntry entry, string cartId, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(entry.CartJson);
        var expected = CartTotalsCalculator.Calculate(doc.RootElement).TotalDue;
        if (!ExpenseLines.ServerTotalDiffers(await _sales.PosCartGetAsync(cartId, ct).ConfigureAwait(false), expected, out var server))
            return;
        OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true);
        throw new ReplayDeferredException(ExpenseLines.ServerTotalDiffersText(server, expected)) { NeedsReview = true };
    }

    private async Task<string?> SubmitReplayCheckoutAsync(OfflineSaleEntry entry, string cartId, CancellationToken ct, IDisposable? cartLease = null)
    {
        var body = new Dictionary<string, string>
        {
            ["payment_method"] = entry.PaymentMethod ?? "",
            ["print_receipt"] = "false",
            ["cash_received"] = entry.CashReceived ?? "",
        };
        PrepaymentMethod.AddTo(body, entry.PaymentMethod, entry.NonCashReceived); // 2026-12-05: предоплата долга безналом
        PosCheckoutService.AddConsultant(body, entry.ConsultantId, entry.ConsultantCommissionEnabled, entry.ConsultantCommissionPercent);
        if (!string.IsNullOrWhiteSpace(entry.ClientId))
            body["client_id"] = entry.ClientId!.Trim(); // 2026-10-27 (Н-6): как у интерактивной оплаты (BuildCheckoutRequestBody)

        // Смена, в которую чек был пробит на самом деле. Без этого поля сервер относил продажу к
        // смене, открытой на момент ВЫГРУЗКИ: чек, пробитый вечером в смене А и выгруженный утром,
        // попадал в смену Б, и её кассир отвечал за деньги, которых не брал.
        // 2026-12-25 (ответ сервера #0024a): это верно только для быстрого пути (pos/checkout/ с sold_at и shift_id). Старый путь
        // (sales/{id}/checkout/) shift_id НЕ учитывает: продажа ляжет в смену, открытую на момент выгрузки, и без даты продажи.
        // Поле оставлено как есть (сервер его молча пропускает); поэтому досылка и идёт быстрым путём везде, где можно.
        // ВАЖНО: "offline-shift-<guid>" — это ЛОКАЛЬНЫЙ идентификатор смены, открытой без сети
        // (CashShiftService). Серверу он не известен и валидным UUID не является, поэтому такой
        // checkout отклоняется с 4xx, а 4xx здесь считается окончательным отказом (см. catch ниже)
        // — запись уходит в failed, откуда её НИЧТО не возвращает. Иначе говоря, отправив это
        // поле, мы теряли бы ровно те чеки, ради которых очередь и существует: всю офлайн-смену.
        // Тот же фильтр стоит в интерактивной оплате (PosCheckoutService.BuildCheckoutRequestBody);
        // здесь его сначала забыли продублировать. Без shift_id сервер отнесёт чек к смене на
        // момент выгрузки — это хуже, чем точная привязка, но несопоставимо лучше потери продажи.
        if (!string.IsNullOrWhiteSpace(entry.ShiftId)
            && !entry.ShiftId!.StartsWith("offline-", StringComparison.OrdinalIgnoreCase))
            body["shift_id"] = entry.ShiftId!;

        // Отметка ставится ДО запроса и переживает перезапуск процесса — именно по ней следующий
        // цикл поймёт, что ответ мог потеряться, и сначала сверится с сервером (см. выше).
        OfflinePendingSalesStore.Update(entry.Id, e =>
        {
            e.SyncCartId = cartId;
            e.CheckoutSubmittedAt = DateTimeOffset.Now;
        });

        var result = await _sales.PosCheckoutAsync(cartId, body, ct).ConfigureAwait(false);
        OfflinePendingSalesStore.Update(entry.Id, e => e.CheckoutCompleted = true);
        cartLease?.Dispose(); // 2026-12-05: checkout прошёл — корзина свободна; сверка остатков идёт без неё

        await ResyncStockAfterReplayAsync(entry, ct).ConfigureAwait(false);
        return CheckoutResponseHelper.TrySaleId(result);
    }

    /// <summary>2026-09-28: вынесено из SubmitReplayCheckoutAsync без изменений — тем же
    /// завершается и досылка одним запросом (SyncService.QuickReplay.cs).</summary>
    private async Task ResyncStockAfterReplayAsync(OfflineSaleEntry entry, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(entry.CartJson) ? "{}" : entry.CartJson);
        var root = doc.RootElement;

        // 2026-11-01 (расследование «остаток не меняется»): штучная продажа из упаковки — в единицах остатка (qty / штук в упаковке), как при списании.
        // 2026-12-22 (проверка Fable Н-1): по товару, как при списании (SoldStockByProduct: одинаковые строки вместе, до 3 знаков ROUND_HALF_UP, сумма по товару) —
        // иначе у товара из двух строк проданное одной строки не совпадало со списанием и «устаревший» ответ сервера не узнавался.
        foreach (var (productId, soldQty) in StockSyncService.SoldStockByProduct(root))
        {
            if (soldQty <= 0)
                continue;

            try
            {
                // PosCheckoutAsync above already decremented stock server-side for this
                // sale; re-applying -soldQty via Accumulate would push serverStock+delta
                // back to the server and double-decrement it. Just resync the local
                // catalog cache to the now-authoritative server value instead.
                await _syncConflictResolver.ResolveAndSyncStockAsync(
                    productId,
                    -soldQty,
                    SyncStrategy.ServerWins,
                    ct).ConfigureAwait(false);
                StockSyncService.MarkLocallyTouched(productId); // 2026-11-01: пока сервер мог не учесть продажу, лента (90 с) остаток не откатывает
                StockSyncService.ScheduleStockReread(productId, FeedStockGuard.LocalTouchWindow + TimeSpan.FromSeconds(10)); // 2026-11-01 (С-4): приход с другого ПК, пропущенный защитой, подтянется после неё
            }
            catch
            {
                /* синхронизация остатков не должна отменять отправку чека */
            }
        }
    }

    private void UpdateStatusText()
    {
        // 2026-11-01 (Н-02): во время досылки счётчик берём из памяти (устаревание до 1 с) — раньше полный пересчёт после КАЖДОГО чека
        // (5 000 в очереди: 156–230 мс на чек, ~85 % времени досылки). В покое — точное значение.
        var pending = OfflinePendingSalesStore.PendingCountCached(IsSyncInProgress ? 1000 : 0);
        if (IsSyncInProgress)
        {
            StatusText = pending > 0
                ? Tr.T($"Синхронизация очереди: {pending} чек(ов).", $"Кезек шайкештирилүүдө: {pending} чек.",
                    $"Syncing queued receipts: {pending}.", $"Kuyruk senkronize ediliyor: {pending} fiş.",
                    $"Navbat sinxronlanmoqda: {pending} ta chek.")
                : Tr.T("Синхронизация завершается…", "Шайкештирүү аяктап жатат…", "Finishing sync…",
                    "Senkronizasyon tamamlanıyor…", "Sinxronlash yakunlanmoqda…");
            return;
        }

        if (!IsOnline)
        {
            StatusText = pending > 0
                ? Tr.T($"Оффлайн. В очереди {pending} чек(ов).", $"Офлайн. Кезекте {pending} чек.",
                    $"Offline. Receipts in queue: {pending}.", $"Çevrimdışı. Kuyrukta {pending} fiş.",
                    $"Oflayn. Navbatda {pending} ta chek.")
                : Tr.T("Оффлайн. Продажи будут сохранены локально.", "Офлайн. Сатуулар ушул кассада сакталат.",
                    "Offline. Sales will be saved locally.", "Çevrimdışı. Satışlar yerel olarak kaydedilecek.",
                    "Oflayn. Sotuvlar shu kompyuterda saqlanadi.");
            return;
        }

        StatusText = pending > 0
            ? Tr.T($"Онлайн. Ожидают синхронизации: {pending}.", $"Онлайн. Шайкештирүүнү күтүүдө: {pending}.",
                $"Online. Waiting to sync: {pending}.", $"Çevrimiçi. Senkronizasyon bekleyen: {pending}.",
                $"Onlayn. Sinxronlashni kutmoqda: {pending}.")
            : Tr.T("Онлайн. Очередь синхронизации пуста.", "Онлайн. Шайкештирүү кезеги бош.",
                "Online. The sync queue is empty.", "Çevrimiçi. Senkronizasyon kuyruğu boş.",
                "Onlayn. Sinxronlash navbati bo'sh.");
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (ReferenceEquals(Current, this))
            Current = null;
        ServerOutageMonitor.Recovered -= OnServerRecovered;
        SessionExpiryMonitor.Changed -= OnSessionChanged;
        OfflinePendingSalesStore.Appended -= OnQueueAppended;
        OfflineOperationsStore.Appended -= OnQueueAppended;

        try { _cts.Cancel(); } catch { /* ignore */ }

        // 2026-11-03 (С-14, аудит «зависание при медленном сервере»): раньше здесь стояло бессрочное GetAwaiter().GetResult() на UI-потоке при выходе
        // (App.axaml.cs desktop.Exit → DisposeApplicationHost): шаг цикла, не слушавший токен, при медленном сервере вешал закрытие («Не отвечает»). Ждём не дольше 2 с;
        // цикл не вышел — токены не освобождаем (процесс всё равно завершается), чтобы он не упал на освобождённом.
        var loopDone = true;
        try
        {
            loopDone = _loopTask?.Wait(TimeSpan.FromSeconds(2)) ?? true;
        }
        catch { /* ignore */ }

        if (!loopDone)
        {
            PosLogger.Log("Выход: цикл синхронизации не остановился за 2 с — закрываем, не дожидаясь.", "SYNC");
            return;
        }

        _cts.Dispose();
        _syncGate.Dispose();
    }
}
