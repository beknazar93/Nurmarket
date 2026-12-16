namespace NurMarketKassa.Core.Contracts;

/// <summary>
/// Настоящее скачивание и установка обновления (в отличие от <see cref="IUpdateCheckService"/>,
/// который только сравнивает версии и отдаёт ссылку на страницу релиза). Обёртка над
/// Velopack.UpdateManager: тот же релиз на GitHub, но здесь скачиваем и ставим пакет сами,
/// а не открываем кассиру браузер.
/// </summary>
public interface IAppUpdateService
{
    /// <summary>Есть ли уже проверенное обновление, готовое к скачиванию
    /// (заполняется после успешного <see cref="CheckAsync"/>).</summary>
    bool HasPendingUpdate { get; }

    Task<AppUpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default);

    /// <summary>Скачивает обновление, найденное предыдущим <see cref="CheckAsync"/>.
    /// <paramref name="onProgress"/> получает проценты 0–100.</summary>
    Task DownloadAsync(Action<int> onProgress, CancellationToken cancellationToken = default);

    /// <summary>Завершает работу приложения, накатывает скачанный пакет и перезапускает кассу
    /// уже на новой версии. Не возвращает управление — процесс завершается изнутри вызова.</summary>
    void ApplyUpdateAndRestart();

    /// <summary>Список всех версий, опубликованных в релизах (не только более новых) — нужен
    /// для отката на прошлую версию, если новое обновление оказалось хуже.</summary>
    Task<IReadOnlyList<AppReleaseVersion>> ListVersionsAsync(CancellationToken cancellationToken = default);

    /// <summary>Помечает версию из <see cref="ListVersionsAsync"/> как ожидающую скачивания —
    /// после этого <see cref="DownloadAsync"/>/<see cref="ApplyUpdateAndRestart"/> ставят именно
    /// её, как обычное обновление. Возвращает false, если версия не найдена в последнем
    /// полученном списке (нужно сначала вызвать <see cref="ListVersionsAsync"/>).</summary>
    bool PrepareRollback(string version);

    /// <summary>Текст описания релиза для конкретной версии — показывается перед откатом,
    /// чтобы было видно, что реально было в той версии. Null, если получить не удалось
    /// (нет сети, версии нет на GitHub и т.п.) — откат в этом случае всё равно возможен.</summary>
    Task<string?> GetReleaseNotesAsync(string version, CancellationToken cancellationToken = default);

    // 2026-12-16 (аудит 16.12, п. 2.2а, автообновление): методы по умолчанию — Android и поддельные службы в тестах остаются прежними (фонового обновления у них нет).

    /// <summary>Можно ли тихо скачать и поставить обновление без участия кассира: только установленная копия Windows (Velopack). Android, Linux-архив и запуск из папки — нет.</summary>
    bool SupportsBackgroundInstall => false;

    /// <summary>Обновление (не откат) скачано и лежит в папке пакетов — готово к установке.</summary>
    bool IsUpdateDownloaded => false;

    /// <summary>Версия скачанного обновления; null — ничего не скачано.</summary>
    string? DownloadedVersion => null;

    /// <summary>Запущена ли на этом компьютере ещё одна копия того же exe (касса + программа владельца): установщик Velopack закрывает все процессы из папки программы.</summary>
    bool OtherCopyOfAppRunning => false;

    /// <summary>Поставить скачанное обновление ПОСЛЕ выхода из программы и НЕ запускать её снова (закрыли — значит закрыли). Вызывается при штатном выходе.
    /// false — ничего не запланировано (нечего ставить, есть вторая копия, обновление уже ставится).</summary>
    bool ScheduleApplyOnExit() => false;

    /// <summary>Как <see cref="ApplyUpdateAndRestart"/>, но именно скачанное обновление (а не последнее подготовленное, например откат).</summary>
    void ApplyDownloadedAndRestart() => ApplyUpdateAndRestart();
}

/// <param name="TestingVersion">Более новая версия, которая пока в тестировании (pre-release на
/// GitHub): клиенту её не ставим, а говорим, что она в тесте (см. UpdateChannel).</param>
/// <param name="ManualUpdateUrl">2026-11-29: страница выпуска на GitHub, если обновить программу можно только вручную (Linux-архив, запуск из папки без установщика — Velopack там
/// не работает). Заполнено вместе с <c>IsUpdateAvailable = true</c>: окно «Обновления» вместо кнопки «Обновить» показывает «Скачать» и «Как обновить».</param>
public sealed record AppUpdateCheckResult(
    bool IsConfigured,
    bool IsUpdateAvailable,
    string? CurrentVersion,
    string? LatestVersion,
    string? ErrorMessage,
    string? TestingVersion = null,
    string? ManualUpdateUrl = null);

public sealed record AppReleaseVersion(string Version, string? Notes, bool IsCurrent);
