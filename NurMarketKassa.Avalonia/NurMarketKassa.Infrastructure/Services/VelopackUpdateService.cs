using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Contracts;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace NurMarketKassa.Services;

/// <summary>
/// Настоящее скачивание/установка обновления через Velopack.UpdateManager + GithubSource —
/// тот же GitHub-релиз, что читает <see cref="UpdateCheckService"/>, но здесь пакет
/// скачивается и накатывается прямо в кассе, без похода кассира в браузер.
///
/// UpdateManager конструируется с locator=null: это разрешено только потому, что
/// Program.cs уже вызвал VelopackApp.Build().Run() при старте — тот выставляет
/// статический Velopack.Locators.VelopackLocator.Current, на который null здесь и падает
/// (проверено отдельным консольным тестом: без VelopackApp.Run() тот же вызов бросает
/// "No VelopackLocator has been set").
/// </summary>
public sealed class VelopackUpdateService : IAppUpdateService
{
    /// <summary>2026-11-05 (аудит скорости, Н-16): один клиент для GitHub REST (список выпусков, заметки, тестовая версия) со сроком 15 с
    /// вместо new HttpClient() со сроком по умолчанию 100 с на каждый вызов. Без входа GitHub даёт 60 запросов в час на IP.</summary>
    private static readonly HttpClient GitHubHttp = ExternalHttp.Create(TimeSpan.FromSeconds(15), "NurMarketKassa-Kassa");

    private static readonly Regex GithubApiUrlPattern = new(
        @"api\.github\.com/repos/(?<owner>[^/]+)/(?<repo>[^/]+)/releases",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Список для отката показывает только несколько последних версий — откат на
    /// что-то совсем старое почти никогда не нужен и только захламляет список.</summary>
    private const int MaxVersionsToList = 4;

    private readonly UpdateSettings _settings;
    private UpdateManager? _manager;
    private IUpdateSource? _source;

    /// <summary>Для какого канала создан <see cref="_manager"/>: код тестировщика могли ввести
    /// или снять, пока касса работает, — тогда менеджер пересоздаётся.</summary>
    private bool _managerForTester;
    private UpdateInfo? _pendingUpdate;

    /// <summary>Чем качать и ставить <see cref="_pendingUpdate"/>. Для обычного обновления это
    /// общий менеджер по всем релизам, для отката — менеджер одного-единственного релиза
    /// нужной версии (см. <see cref="ListVersionsAsync"/>).</summary>
    private UpdateManager? _pendingManager;

    private readonly Dictionary<string, (UpdateManager Manager, VelopackAsset Asset)> _rollbackTargets =
        new(StringComparer.OrdinalIgnoreCase);

    public VelopackUpdateService(AppSettings appSettings) => _settings = appSettings.Updates;

    public bool HasPendingUpdate => _pendingUpdate != null;

    // 2026-12-16 (аудит 16.12, п. 2.2а, автообновление): скачанное ОБНОВЛЕНИЕ (не откат) помнится отдельно от «ожидающего» пакета: повторная проверка или откат в окне «Обновления» его не затирают.
    private (UpdateManager Manager, UpdateInfo Update)? _downloaded;
    private readonly SemaphoreSlim _downloadLock = new(1, 1);
    private volatile bool _applying;

    public bool SupportsBackgroundInstall => !OperatingSystem.IsAndroid() && GetOrCreateManager() is { IsInstalled: true };

    public bool IsUpdateDownloaded => _downloaded != null;

    public string? DownloadedVersion => _downloaded?.Update.TargetFullRelease.Version.ToString();

    public bool OtherCopyOfAppRunning => OtherCopyOfThisExeRunning();

    /// <summary>Velopack поставит пакет, когда этот процесс завершится, и не станет запускать кассу снова. Вторая копия exe (программа владельца рядом с кассой) — не ставим:
    /// установщик закрыл бы её посреди работы; обновление подхватится при выходе, когда она одна, или кнопкой.</summary>
    public bool ScheduleApplyOnExit()
    {
        if (_downloaded is not { } d || _applying)
            return false;
        if (OtherCopyOfThisExeRunning())
        {
            PosLogger.Log("Автообновление: при выходе открыта вторая копия программы — обновление при выходе не запланировано.", "UPDATE");
            return false;
        }

        try
        {
            d.Manager.WaitExitThenApplyUpdates(d.Update.TargetFullRelease, silent: true, restart: false);
            PosLogger.Log($"Автообновление: версия {d.Update.TargetFullRelease.Version} будет установлена после выхода (без перезапуска).", "UPDATE");
            _applying = true;
            return true;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Автообновление: не удалось запланировать установку при выходе: {ex.GetType().Name}: {ex.Message}", "WARNING");
            return false;
        }
    }

    public void ApplyDownloadedAndRestart()
    {
        if (_downloaded is { } d)
        {
            _pendingManager = d.Manager;
            _pendingUpdate = d.Update;
        }

        ApplyUpdateAndRestart();
    }

    public async Task<AppUpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        var manager = GetOrCreateManager();
        if (manager is null)
            return new AppUpdateCheckResult(false, false, null, null, null);

        var currentVersion = manager.CurrentVersion?.ToString() ?? "0.0.0";

        // Velopack умеет обновлять только УСТАНОВЛЕННОЕ приложение: ему нужен свой каталог с
        // Update.exe рядом. При запуске из папки сборки (bin\Debug, publish-out) он бросает
        // InvalidOperationException с английским текстом "This operation can not be performed
        // in an application that is not installed", и раньше этот текст уходил прямо на экран
        // кассиру (живой скриншот владельца 2026-09-22). Проверяем заранее и говорим по-русски,
        // что именно происходит — это не поломка, а запуск не из установленной копии.
        if (!manager.IsInstalled)
        {
            // 2026-11-29 (жалоба владельца с Linux-ноутбука: «почему для Linux не идёт обновление?»): Velopack работает только у УСТАНОВЛЕННОЙ копии (Windows-установщик). Linux-архив и запуск из папки
            // раньше получали здесь красную ошибку «запущено не из установленной копии». Теперь — ручная проверка: последний выпуск репозитория из ManifestUrl (Linux — Nurmarket-Linux) сравнивается
            // с версией запущенной сборки, окно «Обновления» показывает «Доступна версия X, обновление вручную» со ссылкой. Автоустановки на Linux нет.
            return await ManualUpdateCheck.CheckAsync(_settings.ManifestUrl, RunningAssemblyVersion(), cancellationToken).ConfigureAwait(false);
        }

        try
        {
            _pendingManager = null;
            _pendingUpdate = await manager.CheckForUpdatesAsync().ConfigureAwait(false);
            if (_pendingUpdate is null)
                return new AppUpdateCheckResult(true, false, currentVersion, null, null,
                    await FindNewerTestVersionAsync(cancellationToken).ConfigureAwait(false));

            var latestVersion = _pendingUpdate.TargetFullRelease.Version.ToString();

            // 2026-09-21, живой баг (скриншот владельца): Velopack сверяет доступные обновления
            // со своим ВНУТРЕННИМ "locator" — тот иногда отстаёт от реально установленной сборки
            // (см. комментарий у CurrentVersion выше и в MarketplaceView.CheckForUpdatesAsync —
            // особенно после ручной тихой переустановки в обход штатного самообновления, как
            // при локальной разработке). В этот раз результат был ещё хуже: locator решил, что
            // последний GitHub-релиз (1.16.45) новее РЕАЛЬНО запущенной сборки (1.16.49), и
            // предложил "обновиться" — фактически откатиться, стерев более новые локальные
            // правки. Сверяем latestVersion с версией самой запущенной сборки (всегда
            // достоверна) — если запущенная версия уже не старше, обновления нет.
            // ВАЖНО: именно GetEntryAssembly — это .exe приложения с реальной версией (1.16.57).
            // Раньше здесь был GetExecutingAssembly, а он внутри NurMarketKassa.Infrastructure
            // возвращает САМУ Infrastructure, у которой версия в csproj не задана вовсе, то есть
            // 1.0.0.0. Сравнение «1.0.0.0 >= 1.16.56» всегда ложно — и защита от отката, ради
            // которой этот блок писался, не срабатывала НИ РАЗУ: касса 1.16.57 предлагала
            // «обновиться» до 1.16.56 (живой скриншот владельца 2026-09-22).
            var runningVersion = (System.Reflection.Assembly.GetEntryAssembly()
                ?? System.Reflection.Assembly.GetExecutingAssembly()).GetName().Version;
            if (runningVersion != null
                && System.Version.TryParse(latestVersion, out var latestParsed)
                && runningVersion >= latestParsed)
            {
                _pendingUpdate = null;
                return new AppUpdateCheckResult(true, false, currentVersion, null, null,
                    await FindNewerTestVersionAsync(cancellationToken).ConfigureAwait(false));
            }

            return new AppUpdateCheckResult(true, true, currentVersion, latestVersion, null);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Velopack update check failed: {ex.GetType().Name}: {ex.Message}", "WARNING");
            return new AppUpdateCheckResult(true, false, currentVersion, null, ex.Message);
        }
    }

    /// <summary>Версия запущенной сборки (.exe приложения, а не Infrastructure.dll — см. комментарий в CheckAsync).</summary>
    private static System.Version? RunningAssemblyVersion() =>
        (System.Reflection.Assembly.GetEntryAssembly() ?? System.Reflection.Assembly.GetExecutingAssembly()).GetName().Version;

    public async Task DownloadAsync(Action<int> onProgress, CancellationToken cancellationToken = default)
    {
        var manager = _pendingManager ?? GetOrCreateManager()
            ?? throw new InvalidOperationException(Tr.T("Обновление не настроено (нет адреса манифеста).",
                "Жаңыртуу жөндөлгөн эмес (манифесттин дареги жок).", "Updates are not configured (no manifest address).",
                "Güncelleme yapılandırılmamış (manifest adresi yok).", "Yangilanish sozlanmagan (manifest manzili yo'q)."));
        if (!manager.IsInstalled)
            throw new InvalidOperationException(
                Tr.T("Приложение запущено не из установленной копии — скачивать обновление некуда. " +
                "Установите кассу через установщик и повторите.",
                    "Программа орнотулган нускадан ишке киргизилген эмес — жаңыртууну жүктөөгө жер жок. " +
                    "Кассаны орнотуучу аркылуу орнотуп, кайра аракет кылыңыз.",
                    "The app isn't running from an installed copy — there's nowhere to download the update. " +
                    "Install the till with the installer and try again.",
                    "Uygulama kurulu bir kopyadan çalıştırılmıyor — güncellemenin indirileceği bir yer yok. " +
                    "Kasayı kurulum programıyla yükleyip tekrar deneyin.",
                    "Dastur o'rnatilgan nusxadan ishga tushirilmagan — yangilanishni yuklab olib bo'lmaydi. " +
                    "Kassani o'rnatuvchi orqali o'rnating va qayta urinib ko'ring."));
        var update = _pendingUpdate
            ?? throw new InvalidOperationException(Tr.T("Сначала нужно проверить обновления — нечего скачивать.",
                "Адегенде жаңыртууларды текшериңиз — жүктөй турган эч нерсе жок.",
                "Check for updates first — there's nothing to download.",
                "Önce güncellemeleri kontrol edin — indirilecek bir şey yok.",
                "Avval yangilanishlarni tekshiring — yuklab olinadigan narsa yo'q."));

        // 2026-12-16: фоновая закачка и кнопка в «Обновлениях» не качают один файл одновременно — второй ждёт и находит готовый пакет.
        await _downloadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await manager.DownloadUpdatesAsync(update, onProgress, cancellationToken).ConfigureAwait(false);
            if (!update.IsDowngrade)
                _downloaded = (manager, update);
        }
        finally
        {
            _downloadLock.Release();
        }
    }

    public void ApplyUpdateAndRestart()
    {
        var manager = _pendingManager ?? GetOrCreateManager()
            ?? throw new InvalidOperationException(Tr.T("Обновление не настроено (нет адреса манифеста).",
                "Жаңыртуу жөндөлгөн эмес (манифесттин дареги жок).", "Updates are not configured (no manifest address).",
                "Güncelleme yapılandırılmamış (manifest adresi yok).", "Yangilanish sozlanmagan (manifest manzili yo'q)."));
        var update = _pendingUpdate
            ?? throw new InvalidOperationException(Tr.T("Сначала нужно скачать обновление.",
                "Адегенде жаңыртууну жүктөп алыңыз.", "Download the update first.",
                "Önce güncellemeyi indirin.", "Avval yangilanishni yuklab oling."));

        // Установщик обновления закрывает все процессы из папки программы, а касса и программа
        // владельца, поставленные вместе, — один exe: обновление из программы владельца закрыло бы
        // кассу на этом компьютере посреди продажи.
        if (AppMode.IsOwner && !AppMode.IsSeparateOwnerPackage && OtherCopyOfThisExeRunning())
            throw new InvalidOperationException(
                Tr.T("На этом компьютере открыта касса — обновление закрыло бы её. Обновите программу из кассы " +
                "(программа владельца обновится вместе с ней) или закройте кассу и повторите.",
                    "Бул компьютерде касса ачык — жаңыртуу аны жаап салмак. Программаны кассадан жаңыртыңыз " +
                    "(ээсинин программасы аны менен кошо жаңырат) же кассаны жаап, кайра аракет кылыңыз.",
                    "The till is open on this computer — updating would close it. Update from the till " +
                    "(the owner app will be updated along with it) or close the till and try again.",
                    "Bu bilgisayarda kasa açık — güncelleme onu kapatırdı. Programı kasadan güncelleyin " +
                    "(sahip programı da onunla birlikte güncellenir) veya kasayı kapatıp tekrar deneyin.",
                    "Bu kompyuterda kassa ochiq — yangilash uni yopib qo'yardi. Dasturni kassadan yangilang " +
                    "(do'kon egasi dasturi ham u bilan birga yangilanadi) yoki kassani yopib, qayta urinib ko'ring."));

        // Не возвращает управление — Velopack сам завершает процесс и запускает новую версию.
        // Программа владельца из общей установки после обновления должна открыться снова владельцем.
        string[] restartArgs = AppMode.IsOwner && !AppMode.IsSeparateOwnerPackage ? ["--owner"] : [];
        _applying = true; // 2026-12-16: выход из процесса теперь не должен ещё раз планировать установку (ScheduleApplyOnExit)
        try
        {
            manager.ApplyUpdatesAndRestart(update.TargetFullRelease, restartArgs: restartArgs);
        }
        catch
        {
            _applying = false;
            throw;
        }
    }

    private static bool OtherCopyOfThisExeRunning()
    {
        var self = Environment.ProcessPath;
        if (string.IsNullOrEmpty(self))
            return false;

        using var current = System.Diagnostics.Process.GetCurrentProcess();
        foreach (var process in System.Diagnostics.Process.GetProcessesByName(current.ProcessName))
        {
            using (process)
            {
                if (process.Id == current.Id)
                    continue;
                try
                {
                    if (string.Equals(process.MainModule?.FileName, self, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch
                {
                    // Процесс уже завершился или нет доступа — не наш случай.
                }
            }
        }

        return false;
    }

    /// <summary>Версии для отката — только те, чей релиз на GitHub действительно существует и
    /// содержит полный пакет.
    ///
    /// 2026-09-24, живой баг: «откат на прошлую версию не работает», и в списке 1.17.10 стояла
    /// дважды. Раньше список брался из общего фида Velopack, склеенного из releases.win.json всех
    /// релизов, а каждый такой файл перечислял всю историю версий. Отсюда дубли, а заодно версии
    /// вроде 1.17.9, чьих релизов на GitHub уже нет. При откате Velopack качает пакет из того
    /// релиза, в чьём файле нашлась запись: для 1.17.10 это был релиз 1.17.11, где пакета 1.17.10
    /// нет, и скачивание падало. Теперь каждая версия читается из собственного релиза и оттуда же
    /// скачивается.</summary>
    public async Task<IReadOnlyList<AppReleaseVersion>> ListVersionsAsync(CancellationToken cancellationToken = default)
    {
        var manager = GetOrCreateManager();
        var repo = ExtractGithubOwnerRepo(_settings.ManifestUrl);
        if (manager is null || repo is null)
            return Array.Empty<AppReleaseVersion>();

        _rollbackTargets.Clear();
        try
        {
            var tags = await ListReleaseTagsWithFullPackageAsync(repo.Value, manager.AppId, cancellationToken)
                .ConfigureAwait(false);
            var currentVersion = manager.CurrentVersion?.ToString();
            var result = new List<AppReleaseVersion>();

            foreach (var (tag, version) in tags)
            {
                if (result.Count >= MaxVersionsToList)
                    break;

                var releaseSource = new SimpleWebSource(
                    $"https://github.com/{repo.Value.Owner}/{repo.Value.Repo}/releases/download/{tag}/");
                VelopackAsset? asset;
                try
                {
                    var feed = await releaseSource.GetReleaseFeed(
                            new NullVelopackLogger(), manager.AppId, channel: AppMode.UpdateChannel, stagingId: null, latestLocalRelease: null)
                        .ConfigureAwait(false);
                    asset = feed.Assets.FirstOrDefault(a =>
                        a.Type == VelopackAssetType.Full
                        && string.Equals(a.Version.ToString(), version, StringComparison.OrdinalIgnoreCase));
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"Релиз {tag}: список пакетов не прочитан ({ex.GetType().Name}: {ex.Message}) — версия пропущена.", "WARNING");
                    continue;
                }

                if (asset is null)
                    continue;

                var releaseManager = new UpdateManager(
                    releaseSource,
                    options: new UpdateOptions { AllowVersionDowngrade = true, ExplicitChannel = AppMode.UpdateChannel },
                    locator: null!);
                _rollbackTargets[version] = (releaseManager, asset);
                result.Add(new AppReleaseVersion(
                    version,
                    asset.NotesMarkdown,
                    string.Equals(version, currentVersion, StringComparison.OrdinalIgnoreCase)));
            }

            return result;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Velopack version listing failed: {ex.GetType().Name}: {ex.Message}", "WARNING");
            return Array.Empty<AppReleaseVersion>();
        }
    }

    /// <summary>Релизы GitHub, в которых лежит полный пакет своей версии, от новых к старым.
    /// Черновики и пре-релизы не берём: касса ставит только опубликованное.</summary>
    private static async Task<List<(string Tag, string Version)>> ListReleaseTagsWithFullPackageAsync(
        (string Owner, string Repo) repo, string appId, CancellationToken cancellationToken)
    {
        var http = GitHubHttp; // 2026-11-05 (Н-16): общий клиент вместо new HttpClient() на каждый вызов
        var url = $"https://api.github.com/repos/{repo.Owner}/{repo.Repo}/releases?per_page=30";
        using var response = await http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        var found = new List<(string Tag, string Version, System.Version Parsed)>();
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                continue;
            if (release.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True)
                continue;

            var tag = release.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            var version = tag?.TrimStart('v', 'V');
            if (string.IsNullOrWhiteSpace(tag) || !System.Version.TryParse(version, out var parsed))
                continue;

            var fullName = $"{appId}-{version}-full.nupkg";
            var hasPackage = release.TryGetProperty("assets", out var assets)
                && assets.EnumerateArray().Any(a =>
                    a.TryGetProperty("name", out var n)
                    && string.Equals(n.GetString(), fullName, StringComparison.OrdinalIgnoreCase));
            if (hasPackage && found.All(f => f.Parsed != parsed))
                found.Add((tag!, version!, parsed));
        }

        return found
            .OrderByDescending(f => f.Parsed)
            .Select(f => (f.Tag, f.Version))
            .ToList();
    }

    public bool PrepareRollback(string version)
    {
        if (!_rollbackTargets.TryGetValue(version, out var target))
            return false;

        // isDowngrade: true — тот же UpdateInfo, что ждут DownloadAsync/ApplyUpdateAndRestart,
        // только собранный вручную для выбранной прошлой версии, а не для "самой новой".
        // Качается он менеджером именно своего релиза — см. ListVersionsAsync.
        _pendingManager = target.Manager;
        _pendingUpdate = new UpdateInfo(target.Asset, isDowngrade: true, deltaBaseRelease: null!, deltasToTarget: []);
        return true;
    }

    /// <summary>Текст релиза (то же, что видно на странице GitHub-релиза) для версии, на
    /// которую откатываются — Velopack не отдаёт его через фид пакетов
    /// (VelopackAsset.NotesMarkdown у GithubSource всегда пустой), поэтому запрашивается
    /// напрямую через GitHub REST API.</summary>
    public async Task<string?> GetReleaseNotesAsync(string version, CancellationToken cancellationToken = default)
    {
        var repo = ExtractGithubOwnerRepo(_settings.ManifestUrl);
        if (repo is null)
            return null;

        try
        {
            var http = GitHubHttp; // 2026-11-05 (Н-16)
            var url = $"https://api.github.com/repos/{repo.Value.Owner}/{repo.Value.Repo}/releases/tags/v{version}";
            using var response = await http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            return doc.RootElement.TryGetProperty("body", out var body) ? body.GetString() : null;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"GitHub release notes fetch failed: {ex.GetType().Name}: {ex.Message}", "WARNING");
            return null;
        }
    }

    private UpdateManager? GetOrCreateManager()
    {
        var tester = UpdateChannel.IsTester;
        if (_manager != null && _managerForTester == tester)
            return _manager;

        var repoUrl = ExtractGithubRepoUrl(_settings.ManifestUrl);
        if (repoUrl is null)
            return null;

        // Тестовый канал видит и pre-release, обычный — только выпущенные версии.
        _managerForTester = tester;
        _pendingUpdate = null;
        _pendingManager = null;
        _source = new GithubSource(repoUrl, accessToken: null, prerelease: tester);
        // Свой канал («owner») только у старого отдельного пакета владельца: его пакеты лежат в тех
        // же релизах GitHub рядом с кассой. Программа владельца, поставленная вместе с кассой, —
        // это тот же пакет, что и касса (AppMode.UpdateChannel).
        _manager = new UpdateManager(_source, options: new UpdateOptions
        {
            AllowVersionDowngrade = true,
            ExplicitChannel = AppMode.UpdateChannel,
        }, locator: null!);
        return _manager;
    }

    /// <summary>Из адреса REST API-манифеста (https://api.github.com/repos/{owner}/{repo}/releases/latest,
    /// который уже настроен для проверки версии) достаёт обычный URL репозитория, который
    /// понимает Velopack.Sources.GithubSource (https://github.com/{owner}/{repo}) — отдельная
    /// настройка не нужна, это один и тот же репозиторий с релизами.</summary>
    private static string? ExtractGithubRepoUrl(string? manifestUrl)
    {
        var repo = ExtractGithubOwnerRepo(manifestUrl);
        return repo is null ? null : $"https://github.com/{repo.Value.Owner}/{repo.Value.Repo}";
    }

    /// <summary>Есть ли версия новее запущенной, которая пока в тестировании. Только для
    /// обычного канала — тестировщик и так её получит как обновление. Любая ошибка — null:
    /// это подсказка, а не условие обновления.</summary>
    private async Task<string?> FindNewerTestVersionAsync(CancellationToken cancellationToken)
    {
        if (UpdateChannel.IsTester)
            return null;

        var repo = ExtractGithubOwnerRepo(_settings.ManifestUrl);
        var running = (System.Reflection.Assembly.GetEntryAssembly()
            ?? System.Reflection.Assembly.GetExecutingAssembly()).GetName().Version;
        if (repo is null || running is null)
            return null;

        try
        {
            var http = GitHubHttp; // 2026-11-05 (Н-16)
            using var response = await http
                .GetAsync($"https://api.github.com/repos/{repo.Value.Owner}/{repo.Value.Repo}/releases?per_page=10", cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            foreach (var release in doc.RootElement.EnumerateArray())
            {
                var isPre = release.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True;
                var isDraft = release.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True;
                var tag = release.TryGetProperty("tag_name", out var t) ? t.GetString()?.TrimStart('v', 'V') : null;
                if (isPre && !isDraft && System.Version.TryParse(tag, out var version) && version > running)
                    return tag;
            }
        }
        // 2026-11-05 (Н-16): срок запроса к GitHub (15 с) — не отмена; раньше исключение срока уходило наверх.
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            PosLogger.Log($"Проверка тестовой версии не удалась: {ex.Message}", "DEBUG");
        }

        return null;
    }

    private static (string Owner, string Repo)? ExtractGithubOwnerRepo(string? manifestUrl)
    {
        if (string.IsNullOrWhiteSpace(manifestUrl))
            return null;

        var match = GithubApiUrlPattern.Match(manifestUrl);
        return match.Success ? (match.Groups["owner"].Value, match.Groups["repo"].Value) : null;
    }
}
