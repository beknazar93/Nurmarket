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
public readonly record struct AutoUpdateContext(
    bool Enabled, bool Downloaded, bool CartBusy, bool DialogOpen, int OfflineQueueCount, bool ShiftOpen, bool OtherCopyRunning = false);

/// <summary>2026-12-16: чистые правила автообновления — без экрана и сети, чтобы их можно было проверить тестами.</summary>
public static class AutoUpdateGate
{
    /// <summary>Можно перезапустить кассу прямо сейчас: пакет скачан, чек пуст, нет оплаты и окон, очередь неотправленного пуста. Смена открыта — не помеха: она хранится на сервере.</summary>
    public static bool CanInstallNow(AutoUpdateContext c) =>
        c.Downloaded && !c.CartBusy && !c.DialogOpen && c.OfflineQueueCount == 0;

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

    public AutoUpdateContext BuildContext(bool dialogOpen, bool shiftOpen = false) => new(
        Enabled, IsDownloaded, CartBusy?.Invoke() ?? false, dialogOpen, QueueCount(), shiftOpen, Safe(() => _update.OtherCopyOfAppRunning));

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
