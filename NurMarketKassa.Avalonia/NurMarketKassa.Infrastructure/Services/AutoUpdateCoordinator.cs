using NurMarketKassa.Core.Contracts;

namespace NurMarketKassa.Services;

/// <summary>2026-12-16 (аудит 16.12, п. 2.2а): что известно о кассе в момент, когда решаем «ставить обновление или нет».</summary>
/// <param name="Enabled">Включено «Обновлять автоматически».</param>
/// <param name="Downloaded">Пакет уже скачан.</param>
/// <param name="CartBusy">В чеке есть товары или касса занята оплатой/сканом.</param>
/// <param name="DialogOpen">Открыто окно оплаты или любое другое окно поверх кассы.</param>
/// <param name="OfflineQueueCount">Сколько продаж и операций ещё не ушло на сервер.</param>
/// <param name="ShiftOpen">Смена открыта.</param>
/// <param name="OtherCopyRunning">Запущена вторая копия того же exe (программа владельца рядом с кассой).</param>
/// <param name="ReceivingBusy">2026-12-17: очередь «приход в фоне» сейчас отправляет приход (есть задача в попытке или ждущая повтора) — перезапуск оборвал бы попытку.</param>
public readonly record struct AutoUpdateContext(
    bool Enabled, bool Downloaded, bool CartBusy, bool DialogOpen, int OfflineQueueCount, bool ShiftOpen, bool OtherCopyRunning = false, bool ReceivingBusy = false);

/// <summary>2026-12-16: чистые правила автообновления — без экрана и сети, чтобы их можно было проверить тестами.</summary>
public static class AutoUpdateGate
{
    /// <summary>2026-12-17: скачанное обновление ждёт дольше этого — его ставят в тихий момент (кассу не закрывают и смену не закрывают).</summary>
    public static readonly TimeSpan QuietInstallAfterDownloaded = TimeSpan.FromHours(24);

    /// <summary>2026-12-17: сколько касса должна простоять без ввода, чтобы считаться «тихой».</summary>
    public static readonly TimeSpan QuietInstallIdle = TimeSpan.FromMinutes(10);

    /// <summary>2026-12-17: после «Позже» в окне с отсчётом тихую установку не предлагаем столько времени.</summary>
    public static readonly TimeSpan QuietInstallPostpone = TimeSpan.FromHours(4);

    /// <summary>Можно перезапустить кассу прямо сейчас: пакет скачан, чек пуст, нет оплаты и окон, очередь неотправленного пуста и приход в фоне не отправляется.
    /// Смена открыта — не помеха: она хранится на сервере.</summary>
    public static bool CanInstallNow(AutoUpdateContext c) =>
        c.Downloaded && !c.CartBusy && !c.DialogOpen && c.OfflineQueueCount == 0 && !c.ReceivingBusy; // 2026-12-17: + приход в фоне

    /// <summary>2026-12-17: тихий момент для установки без участия кассира. Клиенты, которые не закрывают смену и не выходят из кассы, иначе не получали бы обновлений:
    /// автообновление включено, вторая копия не мешает, пакет скачан и ждёт ≥ 24 ч, нет ввода ≥ 10 мин, и <see cref="CanInstallNow"/> (чек пуст, окон нет, ничего не отправляется).
    /// Смена может быть открыта: она на сервере, отложенные чеки лежат на диске.</summary>
    public static bool ShouldInstallInQuietMoment(AutoUpdateContext c, TimeSpan downloadedFor, TimeSpan inputIdle) =>
        c.Enabled && !c.OtherCopyRunning && CanInstallNow(c)
        && downloadedFor >= QuietInstallAfterDownloaded && inputIdle >= QuietInstallIdle;

    /// <summary>Предложить «Установить сейчас?» после закрытия смены: автообновление включено, смена закрыта, вторая копия не мешает и ставить можно.</summary>
    public static bool ShouldOfferAfterShiftClose(AutoUpdateContext c) =>
        c.Enabled && !c.ShiftOpen && !c.OtherCopyRunning && CanInstallNow(c);

    /// <summary>Ставить при выходе: включено, пакет скачан, вторая копия не будет закрыта установщиком. Очередь не мешает: она лежит в базе на диске.</summary>
    public static bool ShouldScheduleOnExit(AutoUpdateContext c) => c.Enabled && c.Downloaded && !c.OtherCopyRunning;

    /// <summary>Качать ли пакет: поддерживается, не идёт другая закачка, а эта версия ещё не скачана (latest = null — версия неизвестна, качаем последнюю).</summary>
    public static bool ShouldDownload(bool allowed, bool supported, string? latestVersion, string? downloadedVersion, bool downloading) =>
        allowed && supported && !downloading
        && !(!string.IsNullOrWhiteSpace(latestVersion) && SameVersion(latestVersion, downloadedVersion));

    public static bool SameVersion(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
        && string.Equals(a.Trim().TrimStart('v', 'V'), b.Trim().TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase);
}

/// <summary>2026-12-16 (аудит 16.12, п. 2.2а): автообновление кассы. Нашли новую версию — тихо скачиваем в фоне (ошибки только в журнал); ставим при выходе из кассы
/// (без перезапуска) или по вопросу «Установить сейчас?» после закрытия смены и по значку в шапке. Один на всю программу (DI).</summary>
public sealed class AutoUpdateCoordinator
{
    private readonly IAppUpdateService _update;
    private int _downloading;

    public AutoUpdateCoordinator(IAppUpdateService update) => _update = update;

    /// <summary>Подсказка от главного окна: в чеке есть товары или касса занята (задаёт MainWindowViewModel).</summary>
    public Func<bool>? CartBusy { get; set; }

    /// <summary>Закрыли смену — пора спросить «Установить сейчас?» (откликается окно кассы; оно же проверяет открытые окна).</summary>
    public event Action? OfferRequested;

    public bool Enabled => UserPreferences.Instance.AutoUpdateEnabled;

    public bool Supported => Safe(() => _update.SupportsBackgroundInstall);

    public bool IsDownloaded => Safe(() => _update.IsUpdateDownloaded);

    public string? DownloadedVersion => _update.DownloadedVersion;

    public bool IsDownloading => Volatile.Read(ref _downloading) != 0;

    private static bool Safe(Func<bool> f)
    {
        try { return f(); }
        catch { return false; }
    }

    /// <summary>Сколько неотправленного в очереди. Не удалось прочитать — считаем «есть» (лучше не ставить, чем потерять).</summary>
    private static int QueueCount()
    {
        try { return OfflinePendingSalesStore.PendingCount; }
        catch { return 1; }
    }

    /// <summary>2026-12-17: сколько задач «приход в фоне» ещё не завершено (идут / ждут повтора). Для проверок можно подменить.</summary>
    public Func<int> ActiveReceivings { get; set; } = () => BackgroundReceivingQueue.Instance.ActiveCountAll;

    /// <summary>Не удалось прочитать очередь прихода — считаем «отправляется» (лучше не ставить, чем оборвать приход).</summary>
    private bool ReceivingBusy()
    {
        try { return ActiveReceivings() > 0; }
        catch { return true; }
    }

    public AutoUpdateContext BuildContext(bool dialogOpen, bool shiftOpen = false) => new(
        Enabled, IsDownloaded, CartBusy?.Invoke() ?? false, dialogOpen, QueueCount(), shiftOpen, Safe(() => _update.OtherCopyOfAppRunning), ReceivingBusy());

    // 2026-12-17 (тихая установка для касс, которые не закрывают смену и не выходят): с какого момента пакет этой версии «ждёт». Время хранится только в памяти:
    // после перезапуска касса либо уже обновилась, либо отсчёт 24 ч начинается заново — это безопаснее, чем ставить сразу.
    private readonly object _quietSync = new();
    private string? _waitingVersion;
    private DateTime _waitingSince;
    private DateTime _postponedUntil;

    /// <summary>Часы (для тестов).</summary>
    public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>Сколько скачанный пакет ждёт установки (ноль — ничего не скачано).</summary>
    public TimeSpan DownloadedFor()
    {
        lock (_quietSync)
        {
            if (!IsDownloaded || DownloadedVersion is not { } version)
            {
                _waitingVersion = null;
                return TimeSpan.Zero;
            }
            var now = UtcNow();
            if (!AutoUpdateGate.SameVersion(version, _waitingVersion))
            {
                _waitingVersion = version;
                _waitingSince = now;
            }
            return now - _waitingSince;
        }
    }

    /// <summary>Кассир нажал «Позже» в окне с отсчётом — тихую установку не предлагаем ближайшие <see cref="AutoUpdateGate.QuietInstallPostpone"/>.</summary>
    public void PostponeQuietInstall()
    {
        lock (_quietSync)
            _postponedUntil = UtcNow() + AutoUpdateGate.QuietInstallPostpone;
    }

    /// <summary>Сейчас тихий момент: пакет ждёт ≥ 24 ч, нет ввода ≥ 10 мин, чек пуст, окон и отправки нет, «Позже» не нажимали. <paramref name="inputIdle"/> — время без ввода.</summary>
    public bool IsQuietInstallMoment(bool dialogOpen, TimeSpan inputIdle)
    {
        var waited = DownloadedFor();
        lock (_quietSync)
            if (UtcNow() < _postponedUntil)
                return false;
        return AutoUpdateGate.ShouldInstallInQuietMoment(BuildContext(dialogOpen), waited, inputIdle);
    }

    /// <summary>Тихо скачать пакет. <paramref name="manual"/> — нажал сам кассир (значок в шапке): качаем и при выключенной настройке. Не бросает: ошибки только в журнал.
    /// true — пакет скачан и готов.</summary>
    public async Task<bool> EnsureDownloadedAsync(string? latestVersion, bool manual = false)
    {
        try
        {
            if (!AutoUpdateGate.ShouldDownload(manual || Enabled, Supported, latestVersion, DownloadedVersion, IsDownloading))
                return IsDownloaded;
            if (Interlocked.Exchange(ref _downloading, 1) != 0)
                return false;
            try
            {
                var check = await Task.Run(() => _update.CheckAsync()).ConfigureAwait(false);
                if (!check.IsUpdateAvailable || check.ManualUpdateUrl is not null)
                {
                    PosLogger.Log($"Автообновление: Velopack не нашёл обновления для скачивания (ошибка: {check.ErrorMessage ?? "нет"}).", "UPDATE");
                    return false;
                }

                if (AutoUpdateGate.SameVersion(check.LatestVersion, DownloadedVersion))
                    return true;

                PosLogger.Log($"Автообновление: скачиваю версию {check.LatestVersion} в фоне.", "UPDATE");
                await Task.Run(() => _update.DownloadAsync(_ => { })).ConfigureAwait(false);
                PosLogger.Log($"Автообновление: версия {check.LatestVersion} скачана.", "UPDATE");
                _ = DownloadedFor(); // 2026-12-17: отсчёт «ждёт 24 ч» начинается с момента скачивания
                return IsDownloaded;
            }
            finally
            {
                Interlocked.Exchange(ref _downloading, 0);
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Автообновление: скачивание не удалось: {ex.GetType().Name}: {ex.Message}", "WARNING");
            return false;
        }
    }

    /// <summary>Главное окно: смена закрыта — предложить установку (если она вообще возможна по правилам).</summary>
    public void RequestOfferAfterShiftClose()
    {
        if (Enabled && IsDownloaded)
            OfferRequested?.Invoke();
    }

    /// <summary>При штатном выходе из программы: поставить скачанное после выхода, без перезапуска. Не бросает.</summary>
    public void ScheduleInstallOnExit()
    {
        try
        {
            if (AutoUpdateGate.ShouldScheduleOnExit(BuildContext(dialogOpen: false)))
                _update.ScheduleApplyOnExit();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Автообновление: установка при выходе не запланирована: {ex.Message}", "WARNING");
        }
    }

    /// <summary>Поставить скачанное и перезапустить кассу (процесс завершается изнутри вызова). Бросает, если нельзя (например, программа владельца при открытой кассе).</summary>
    public void InstallNowAndRestart()
    {
        PosLogger.Log($"Автообновление: установка версии {DownloadedVersion} с перезапуском по решению кассира.", "UPDATE");
        _update.ApplyDownloadedAndRestart();
    }
}
