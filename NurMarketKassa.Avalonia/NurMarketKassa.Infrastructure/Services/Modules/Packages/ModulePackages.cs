using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services.Packages;

/// <summary>Состояние пакета модуля для карточки Маркетплейса.</summary>
public enum ModulePackageUiKind { None, Install, Downloading, Installed, Update, NeedsNewerApp, Quarantine }

public sealed record ModulePackageUiState(ModulePackageUiKind Kind, int Percent = 0, string Version = "")
{
    public static readonly ModulePackageUiState Empty = new(ModulePackageUiKind.None);

    /// <summary>Подпись состояния на 5 языках («Установить / Скачивается N % / Установлено / Обновить / Нужна новая версия кассы / В карантине»).</summary>
    public string Label => Kind switch
    {
        ModulePackageUiKind.Install => Tr.T("Установить", "Орнотуу", "Install", "Yükle", "O'rnatish"),
        ModulePackageUiKind.Downloading => Tr.T($"Скачивается {Percent} %", $"Жүктөлүүдө {Percent} %", $"Downloading {Percent}%", $"İndiriliyor %{Percent}", $"Yuklanmoqda {Percent} %"),
        ModulePackageUiKind.Installed => Tr.T("Установлено", "Орнотулду", "Installed", "Yüklendi", "O'rnatilgan") + (Version.Length > 0 ? " · " + Version : ""),
        ModulePackageUiKind.Update => Tr.T("Обновить", "Жаңыртуу", "Update", "Güncelle", "Yangilash"),
        ModulePackageUiKind.NeedsNewerApp => Tr.T("Нужна новая версия кассы", "Кассанын жаңы версиясы керек", "A newer till version is needed", "Kasanın yeni sürümü gerekli", "Kassaning yangi versiyasi kerak"),
        ModulePackageUiKind.Quarantine => Tr.T("В карантине", "Карантинде", "In quarantine", "Karantinde", "Karantinda"),
        _ => "",
    };
}

/// <summary>2026-12-23 (ТЗ «Докачка модулей Маркетплейса», этапы 0–1; решение владельца 23.12: после 1.18.15 новое приходит модулями):
/// общий сервис пакетов модулей. При старте (через 30 с) и раз в час, а также при изменении модулей компании — каталог
/// <c>GET api/main/marketplace/modules/catalog/</c> (со входом, ETag; 404 — сервера ещё нет: запасной подписанный modules-catalog.json, иначе тихо работаем на встроенном),
/// затем отзыв, скачивание в фоне и установка. Право на платный пакет — только users/company/modules/ (и модули-функции); без права пакет не качается.
/// Офлайн — работаем на установленном. Ничего не трогает ни продажу, ни деньги, ни токен (токен уходит только на сервер NurCRM), ни настройки и базу кассы.
/// Любая ошибка — запись в журнал, касса работает дальше на встроенном контенте.</summary>
public sealed class ModulePackages
{
    public const string CatalogPath = "api/main/marketplace/modules/catalog/";

    /// <summary>Запасной подписанный каталог (GitHub Releases и т.п.), пока у сервера нет своего: адрес https из файла
    /// <c>%LOCALAPPDATA%\NurMarketKassa\modules-catalog-url.txt</c> (для проверки) или этой константы (пусто — не используется).
    /// Рядом обязателен <c>&lt;адрес&gt;.sig</c> (подпись всего файла нашим ключом). Из запасного каталога берутся только бесплатные пакеты (paid:false).</summary>
    public const string DefaultFallbackCatalogUrl = "";

    public static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

    private static readonly Lazy<ModulePackages> SharedLazy = new(() => new ModulePackages(new ModuleStore(ModuleStore.DefaultRoot)));

    /// <summary>Общий сервис программы.</summary>
    public static ModulePackages Shared => SharedLazy.Value;

    private static readonly HttpClient PublicHttp = new() { Timeout = TimeSpan.FromMinutes(10) };

    private readonly object _lock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<string, ModuleCard>? _cards;
    private Dictionary<string, ModulePlanItem> _plan = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _downloading = new(StringComparer.Ordinal);
    private List<ModuleCatalogEntry>? _catalog;
    private bool _catalogFromFallback;
    // 2026-12-23 (аудит №7, М-1): каталогу можно верить в «откат» (rollback — версия ниже установленной) только если он получен сейчас из доверенного источника:
    // подписанный запасной каталог (подпись проверена) или каталог сервера NurCRM по HTTPS на своём хосте со входом. Кэш с диска (подписи нет) и 304 по такому кэшу — не верим.
    private bool _catalogRollbackTrusted;
    private string? _catalogAccount;
    private string? _etag;
    private bool _started;
    private CancellationTokenSource? _loopCts;
    private readonly SemaphoreSlim _kick = new(0, 1);

    public ModulePackages(ModuleStore store)
    {
        Store = store;
        Store.Changed += () =>
        {
            // 2026-12-23 (аудит №7, п. 8): в программе карточки пересобираются в фоне (подпись, sha256, чтение файлов — не в потоке интерфейса);
            // до готовности витрина видит прежние карточки, по готовности — Changed ещё раз.
            if (BuildCardsInBackground)
                ScheduleCardsRebuild();
            else
                lock (_lock)
                    _cards = null; // перечитать карточки при следующем обращении
            RaiseChanged();
        };
    }

    public ModuleStore Store { get; }

    /// <summary>Клиент API; не задан — тот же, что у бонусов и модулей компании.</summary>
    public Func<NurMarketApiClient?>? ApiProvider { get; set; }

    /// <summary>true — сейчас не качать (открыто окно оплаты). Задаёт приложение.</summary>
    public Func<bool>? PauseProbe { get; set; }

    /// <summary>Модуль включён компании (право на платный пакет). По умолчанию — users/company/modules/ и модули-функции.</summary>
    public Func<string, bool> ModuleIsOn { get; set; } = id => CompanyModules.IsOn(id, false) || FuncModuleAccess.IsOn(id);

    /// <summary>Чем отправлять запрос пакета на сервер NurCRM (тесты подменяют).</summary>
    internal ModulePackageSender? ServerSenderOverride { get; set; }

    /// <summary>Чем качать бесплатный пакет и запасной каталог с внешнего адреса (без токена; тесты подменяют).</summary>
    internal ModulePackageSender? PublicSenderOverride { get; set; }

    internal Func<TimeSpan, CancellationToken, Task>? DelayOverride { get; set; }

    internal Func<Version> AppVersion { get; set; } = () => AppVersionInfo.CurrentVersion;

    internal string? FallbackCatalogUrlOverride { get; set; }

    /// <summary>Ключи проверки (тесты подставляют свой).</summary>
    internal Func<IReadOnlyList<byte[]>> Keys { get; set; } = () => ModuleSigningKeys.Trusted;

    /// <summary>2026-12-24 (аудит №8, п. 4): отзыв ключей и номер запасного каталога — по папке модулей.</summary>
    internal ModuleKeyTrust Trust => ModuleKeyTrust.ForRoot(Store.Root);

    /// <summary>Ключи без отозванных.</summary>
    private IReadOnlyList<byte[]> TrustedKeys() => Trust.Filter(Keys());

    /// <summary>2026-12-24: в каталоге пришёл новый подписанный список отзыва — установленные пакеты перепроверяются (подписанные отозванным ключом уйдут в карантин).</summary>
    private void ApplyRevocationFrom(JsonElement catalogRoot)
    {
        if (!Trust.TryAcceptRevocation(catalogRoot, Keys()))
            return;
        if (BuildCardsInBackground)
            ScheduleCardsRebuild();
        else
            lock (_lock)
                _cards = null;
        RaiseChanged();
    }

    /// <summary>Пакеты, карточки или состояние изменились. Приходит из любого потока.</summary>
    public event Action? Changed;

    private NurMarketApiClient? Api =>
        (ApiProvider ?? CompanyModules.ApiProvider ?? ServerLoyalty.ApiProvider)?.Invoke() is { } a && !string.IsNullOrEmpty(a.AccessToken) ? a : null;

    private string CachePath => Path.Combine(Store.Root, "catalog-cache.json");

    // ───────────────────────────── для витрины ─────────────────────────────

    /// <summary>2026-12-23 (аудит №7, п. 8): true (задаёт программа) — карточки собираются только в фоне: CardOf из потока интерфейса не читает диск и не проверяет подпись,
    /// а пока карточек нет — отдаёт null (встроенная карточка) и по готовности шлёт Changed. false (тесты) — сборка сразу, как раньше.</summary>
    public bool BuildCardsInBackground { get; set; }

    private int _cardsRebuildQueued;

    private void ScheduleCardsRebuild()
    {
        if (Interlocked.Exchange(ref _cardsRebuildQueued, 1) == 1)
            return;
        Task.Run(() =>
        {
            try
            {
                Interlocked.Exchange(ref _cardsRebuildQueued, 0);
                lock (_lock)
                    _cardsDirty = true;
                EnsureCards();
                RaiseChanged();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Модули: карточки не собраны в фоне ({ex.GetType().Name}: {ex.Message}) — встроенные.", "WARNING");
            }
        });
    }

    // Карточки устарели (пакеты изменились), но до фоновой пересборки витрина видит прежние.
    private bool _cardsDirty;

    /// <summary>Карточка модуля из установленного пакета; нет пакета (или он в карантине/отозван) — null, витрина берёт встроенное.</summary>
    public ModuleCard? CardOf(string module)
    {
        try
        {
            Dictionary<string, ModuleCard>? ready = null;
            if (BuildCardsInBackground)
            {
                lock (_lock)
                    ready = _cards;
                if (ready is null)
                {
                    ScheduleCardsRebuild();
                    return null;
                }
            }
            var cards = ready ?? EnsureCards();
            return cards.TryGetValue(module, out var c) ? c : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Модули: карточка «{module}» не прочитана ({ex.Message}) — встроенная.", "WARNING");
            return null;
        }
    }

    /// <summary>Состояние пакета модуля для карточки.</summary>
    public ModulePackageUiState StateOf(string module)
    {
        try
        {
            InstalledModulePackage? installed = Store.All.Where(p => p.Module == module).OrderBy(p => p.PackageId == module || p.PackageId == module + ".content" ? 0 : 1).FirstOrDefault();
            lock (_lock)
            {
                foreach (var (pkg, pct) in _downloading)
                    if (_plan.TryGetValue(pkg, out var d) && d.Module == module)
                        return new(ModulePackageUiKind.Downloading, pct);
                var plan = _plan.Values.FirstOrDefault(p => p.Module == module);
                if (installed is { State: ModuleInstallState.Quarantine })
                    return new(ModulePackageUiKind.Quarantine, Version: installed.Current);
                if (plan is { Action: ModulePlanAction.NeedsNewerApp })
                    return new(ModulePackageUiKind.NeedsNewerApp);
                if (plan is { Action: ModulePlanAction.Download })
                    return new(installed is { State: ModuleInstallState.Ok } ? ModulePackageUiKind.Update : ModulePackageUiKind.Install);
            }
            return installed is { State: ModuleInstallState.Ok } ? new(ModulePackageUiKind.Installed, Version: installed.Current) : ModulePackageUiState.Empty;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Модули: состояние «{module}» не прочитано ({ex.Message}).", "WARNING");
            return ModulePackageUiState.Empty;
        }
    }

    /// <summary>Кнопка «Установить / Обновить» на карточке: проверить и скачать сейчас, не дожидаясь часа.</summary>
    public void InstallNow() => Kick();

    // ───────────────────────────── фоновая работа ─────────────────────────────

    /// <summary>Запустить фоновую проверку (один раз за процесс): через 30 с после старта, затем раз в час и по изменению модулей компании.</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_started)
                return;
            _started = true;
            _loopCts = new CancellationTokenSource();
        }
        try
        {
            CompanyModules.Changed += Kick; // включили модуль — пакет можно качать сразу
        }
        catch (Exception ex) { PosLogger.Log($"Модули: подписка на модули компании не удалась ({ex.Message}).", "WARNING"); }
        var ct = _loopCts!.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                try { Store.CleanupLeftovers(); EnsureCards(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { PosLogger.Log($"Модули: уборка при старте не удалась ({ex.Message}).", "WARNING"); }
                await Task.Delay(StartDelay, ct).ConfigureAwait(false);
                while (!ct.IsCancellationRequested)
                {
                    await CheckNowAsync(ct).ConfigureAwait(false);
                    // ждём час или «толчок» (модули компании изменились, нажали «Установить»)
                    await _kick.WaitAsync(CheckInterval, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Модули: фоновая проверка остановлена ({ex.GetType().Name}: {ex.Message}) — работает встроенное.", "WARNING");
            }
        }, ct);
    }

    public void Stop()
    {
        try { _loopCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void Kick()
    {
        try
        {
            if (_kick.CurrentCount == 0)
                _kick.Release();
        }
        catch (SemaphoreFullException) { }
    }

    /// <summary>Одна проверка: каталог → отзыв → скачивание и установка. Не бросает исключений.</summary>
    public async Task CheckNowAsync(CancellationToken ct = default)
    {
        if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false))
            return;
        try
        {
            var catalog = await LoadCatalogAsync(ct).ConfigureAwait(false);
            if (catalog is null)
                return; // ни сервера, ни запасного каталога, ни кэша — тихо работаем на встроенном
            bool rollbackTrusted;
            lock (_lock)
                rollbackTrusted = _catalogRollbackTrusted;
            catalog = ApplyRollbackTrust(catalog, rollbackTrusted);
            var plan = ModuleCatalogPlanner.Plan(catalog, Store.All, AppVersion(), ModulePackageFormat.CurrentPlatform, SafeIsOn);
            lock (_lock)
                _plan = plan.Where(p => p.Action is not ModulePlanAction.Revoke).GroupBy(p => p.PackageId).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            RaiseChanged();

            foreach (var item in plan.Where(p => p.Action == ModulePlanAction.Revoke))
                Store.Revoke(item.PackageId, item.RevokeVersion!);

            foreach (var item in plan.Where(p => p.Action == ModulePlanAction.Download))
            {
                ct.ThrowIfCancellationRequested();
                await DownloadAndInstallAsync(item.Entry!, ct).ConfigureAwait(false);
            }
            CleanupOldParts();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Модули: проверка каталога не удалась ({ex.GetType().Name}: {ex.Message}) — работает установленное.", "WARNING");
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool SafeIsOn(string module)
    {
        try { return ModuleIsOn(module); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    private async Task DownloadAndInstallAsync(ModuleCatalogEntry entry, CancellationToken ct)
    {
        ModulePackageSender? sender;
        Uri? uri;
        bool fromFallback;
        lock (_lock)
            fromFallback = _catalogFromFallback;
        if (fromFallback)
        {
            // Запасной каталог: только бесплатное и только https; токен не отправляется.
            if (entry.Paid || !Uri.TryCreate(entry.Url, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps)
                return;
            sender = PublicSenderOverride ?? PublicSend;
        }
        else
        {
            var api = Api;
            if (ServerSenderOverride is { } over)
            {
                sender = over;
                uri = Uri.TryCreate(entry.Url, UriKind.Absolute, out var u) ? u : null;
            }
            else if (api is null)
                return;
            else
            {
                uri = api.ResolveOwnUri(entry.Url);
                sender = (req, c) => api.SendModulePackageRequestAsync(req, c);
            }
            if (uri is null)
            {
                PosLogger.Log($"Модули: адрес пакета «{entry.PackageId}» не на сервере NurCRM — пропущен.", "WARNING");
                return;
            }
        }

        var lastPct = -1;
        var progress = new SyncProgress(bytes =>
        {
            var pct = (int)Math.Clamp(bytes * 100 / Math.Max(1, entry.Size), 0, 100);
            bool raise;
            lock (_lock)
            {
                _downloading[entry.PackageId] = pct;
                raise = pct / 20 != lastPct / 20; // карточку перерисовываем не чаще, чем через 20 %
                lastPct = pct;
            }
            if (raise)
                RaiseChanged();
        });
        lock (_lock)
            _downloading[entry.PackageId] = 0;
        RaiseChanged();
        try
        {
            var downloader = new ModulePackageDownloader(sender, DelayOverride) { PauseProbe = PauseProbe };
            var result = await downloader.DownloadAsync(entry, uri, Store.DownloadsRoot, progress, ct).ConfigureAwait(false);
            if (result.Status != ModuleDownloadStatus.Ok || result.Path is null)
            {
                if (result.Status is not (ModuleDownloadStatus.NoConnection or ModuleDownloadStatus.Cancelled))
                    PosLogger.Log($"Модули: пакет «{entry.PackageId}» {entry.Version} не скачан ({result.Status}).", "WARNING");
                return;
            }
            try
            {
                var installed = Store.InstallFromZip(result.Path, entry.Sha256, entry.Rollback, entry.Module, entry.Version);
                if (installed.Status is ModuleInstallStatus.Installed or ModuleInstallStatus.AlreadyInstalled)
                    lock (_lock)
                        _plan.Remove(entry.PackageId);
            }
            finally
            {
                try { File.Delete(result.Path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        finally
        {
            lock (_lock)
                _downloading.Remove(entry.PackageId);
            RaiseChanged();
        }
    }

    private static async Task<HttpResponseMessage?> PublicSend(HttpRequestMessage req, CancellationToken ct) =>
        await PublicHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

    private void CleanupOldParts()
    {
        try
        {
            if (!Directory.Exists(Store.DownloadsRoot))
                return;
            foreach (var f in Directory.GetFiles(Store.DownloadsRoot))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-14))
                    File.Delete(f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ───────────────────────────── каталог ─────────────────────────────

    /// <summary>Каталог: сервер (ETag/304) → запасной подписанный → кэш на диске. null — ничего нет.</summary>
    internal async Task<List<ModuleCatalogEntry>?> LoadCatalogAsync(CancellationToken ct)
    {
        var account = ServerCapabilities.AccountKey();
        EnsureCatalogCache(account);
        var api = Api;
        if (api is not null)
        {
            try
            {
                string? etag;
                lock (_lock)
                    etag = _catalogFromFallback ? null : _etag;
                var (body, status, newTag) = await api.GetConditionalAsync(CatalogPath, null, etag, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                if (status == 304)
                {
                    lock (_lock)
                        return _catalog;
                }
                ApplyRevocationFrom(body); // 2026-12-24 (аудит №8, п. 4): список отзыва подписан отдельно — источник каталога не важен
                var list = ModuleCatalogEntry.ParseList(body);
                SaveCatalog(account, body.GetRawText(), newTag, fromFallback: false, list, rollbackTrusted: IsTrustedCatalogServer(api.BaseAddress));
                return list;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (ApiException ex) when (ex.StatusCode is 404 or 405 or 501)
            {
                // Каталога на сервере ещё нет (ответ Умара 21.12) — запасной источник или встроенное, без шума в журнале.
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Модули: каталог не получен ({(ex is ApiException a ? "HTTP " + a.StatusCode : ex.GetType().Name)}) — «обновление модулей отложено», работает установленное.", "INFO");
                lock (_lock)
                    return _catalog;
            }
        }

        // Сервера каталога нет (404) или нет входа — запасной подписанный каталог (только бесплатное), иначе кэш.
        var fallback = await LoadFallbackCatalogAsync(ct).ConfigureAwait(false);
        if (fallback is not null)
            return fallback;
        lock (_lock)
            return api is null || _catalogFromFallback ? _catalog : null;
    }

    /// <summary>2026-12-23 (аудит №7, М-1): сервер NurCRM, которому каталог доверяется и в откате версии: только HTTPS и свой хост (nurcrm.kg или его поддомен).</summary>
    internal static bool IsTrustedCatalogServer(Uri? baseAddress)
    {
        if (baseAddress is null || baseAddress.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(baseAddress.UserInfo))
            return false;
        var host = baseAddress.Host.ToLowerInvariant();
        return host == "nurcrm.kg" || host.EndsWith(".nurcrm.kg", StringComparison.Ordinal);
    }

    /// <summary>2026-12-23 (аудит №7, М-1): каталог из недоверенного источника — пометки rollback снимаются (версия ниже установленной не ставится, WARNING в журнал).</summary>
    internal static List<ModuleCatalogEntry> ApplyRollbackTrust(List<ModuleCatalogEntry> catalog, bool trusted)
    {
        if (trusted || !catalog.Any(e => e.Rollback))
            return catalog;
        PosLogger.Log("Модули: пометка «откат» (rollback) пришла из неподтверждённого каталога (кэш без подписи / не HTTPS-сервер NurCRM) — откат версии не выполняется.", "WARNING");
        return catalog.Select(e => e.Rollback ? e with { Rollback = false } : e).ToList();
    }

    private string? FallbackUrl()
    {
        if (FallbackCatalogUrlOverride is { } o)
            return o;
        try
        {
            var file = Path.Combine(AppPaths.KassaLocal, "modules-catalog-url.txt");
            if (File.Exists(file))
            {
                var text = File.ReadAllText(file).Trim();
                if (text.Length > 0)
                    return text;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return DefaultFallbackCatalogUrl.Length > 0 ? DefaultFallbackCatalogUrl : null;
    }

    private async Task<List<ModuleCatalogEntry>?> LoadFallbackCatalogAsync(CancellationToken ct)
    {
        var url = FallbackUrl();
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return null;
        try
        {
            var send = PublicSenderOverride ?? PublicSend;
            var json = await GetSmallAsync(send, uri, 1024 * 1024, ct).ConfigureAwait(false);
            // 2026-12-24 (аудит №9, М-5): «.sig» — к пути адреса, а не в конец строки (у адреса с ?query подпись дописывалась в запрос)
            var sigUri = new UriBuilder(uri) { Path = uri.AbsolutePath + ".sig" }.Uri;
            var sig = json is null ? null : await GetSmallAsync(send, sigUri, 4096, ct).ConfigureAwait(false);
            if (json is null || sig is null)
                return null;
            var signature = ModuleSigningKeys.DecodeSignature(sig);
            // 2026-12-24 (аудит №8, п. 4): подпись — с префиксом назначения «nurcrm-catalog-v1» (манифест за каталог не выдать) и только не отозванными ключами
            if (signature is null || !ModuleSigningKeys.Verify(ModuleSigningKeys.WithDomain(ModuleSigningKeys.CatalogDomain, json), signature, TrustedKeys()))
            {
                PosLogger.Log("Модули: подпись запасного каталога не сошлась — каталог не принят.", "WARNING");
                return null;
            }
            using var doc = JsonDocument.Parse(json);
            // 2026-12-24 (аудит №8, п. 4): номер seq не меньше принятого и срок expires_at не вышел — старый подписанный каталог повторно не подложить
            if (!Trust.AcceptFallbackCatalog(doc.RootElement, out var stale))
            {
                PosLogger.Log($"Модули: запасной каталог не принят ({stale}).", "WARNING");
                return null;
            }
            ApplyRevocationFrom(doc.RootElement);
            // Из открытого источника — только бесплатное (ответ Умара 21.12: платное на GitHub не класть).
            var list = ModuleCatalogEntry.ParseList(doc.RootElement).Where(e => !e.Paid).ToList();
            SaveCatalog(ServerCapabilities.AccountKey(), Encoding.UTF8.GetString(json), null, fromFallback: true, list, rollbackTrusted: true); // подпись проверена выше
            return list;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<byte[]?> GetSmallAsync(ModulePackageSender send, Uri uri, int max, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        using var resp = await send(req, ct).ConfigureAwait(false);
        if (resp is null || !resp.IsSuccessStatusCode)
            return null;
        if (resp.Content.Headers.ContentLength > max)
            return null;
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        return bytes.Length > max ? null : bytes;
    }

    private void EnsureCatalogCache(string account)
    {
        lock (_lock)
        {
            if (_catalogAccount == account)
                return;
            _catalogAccount = account;
            _catalog = null;
            _etag = null;
            _catalogFromFallback = false;
            _catalogRollbackTrusted = false; // кэш с диска не подписан — откат из него не разрешаем
            try
            {
                var text = AtomicFile.ReadAllText(CachePath);
                if (string.IsNullOrWhiteSpace(text))
                    return;
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                if (ModuleManifest.Str(root, "account") != account || !root.TryGetProperty("catalog", out var cat))
                    return;
                _catalog = ModuleCatalogEntry.ParseList(cat);
                _etag = ModuleManifest.Str(root, "etag");
                _catalogFromFallback = root.TryGetProperty("fallback", out var f) && f.ValueKind == JsonValueKind.True;
                if (_catalogFromFallback)
                    _catalog = _catalog.Where(e => !e.Paid).ToList();
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                PosLogger.Log($"Модули: кэш каталога не прочитан ({ex.Message}).", "WARNING");
            }
        }
    }

    private void SaveCatalog(string account, string rawJson, string? etag, bool fromFallback, List<ModuleCatalogEntry> list, bool rollbackTrusted)
    {
        lock (_lock)
        {
            _catalogRollbackTrusted = rollbackTrusted;
            _catalogAccount = account;
            _catalog = list;
            _etag = etag;
            _catalogFromFallback = fromFallback;
        }
        try
        {
            Directory.CreateDirectory(Store.Root);
            using var doc = JsonDocument.Parse(rawJson);
            var json = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["v"] = 1, ["account"] = account, ["etag"] = etag, ["fallback"] = fromFallback,
                ["saved_at"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), ["catalog"] = doc.RootElement,
            });
            AtomicFile.WriteAllText(CachePath, json);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Модули: кэш каталога не записан ({ex.Message}).", "WARNING");
        }
    }

    // ───────────────────────────── карточки ─────────────────────────────

    private Dictionary<string, ModuleCard> EnsureCards()
    {
        lock (_lock)
        {
            if (_cards is not null && !_cardsDirty)
                return _cards;
            _cardsDirty = false;
        }

        var cards = new Dictionary<string, ModuleCard>(StringComparer.Ordinal);
        var quarantine = new List<(string PackageId, string Reason)>();
        foreach (var p in Store.All.OrderBy(p => p.PackageId == p.Module || p.PackageId == p.Module + ".content" ? 0 : 1))
        {
            if (cards.ContainsKey(p.Module) || p.Kind is not ("content" or "data"))
                continue;
            var dir = Store.ActiveDir(p);
            if (dir is null)
                continue;
            try
            {
                var v = ModulePackageVerifier.VerifyInstalled(dir, TrustedKeys());
                if (!v.Ok || v.Manifest is null)
                {
                    quarantine.Add((p.PackageId, $"проверка при загрузке: {v.Status} {v.Error}".Trim()));
                    continue;
                }
                if (v.Manifest.Module != p.Module || v.Manifest.Version != p.Current)
                {
                    quarantine.Add((p.PackageId, "манифест не совпал с modules.json"));
                    continue;
                }
                cards[p.Module] = ModuleCard.Load(dir, v.Manifest);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                quarantine.Add((p.PackageId, $"{ex.GetType().Name}: {ex.Message}"));
            }
        }
        lock (_lock)
            _cards = cards;
        // Сломанный пакет: откат на прошлую версию или выключение; карточки перечитаются (Store.Changed сбросит кэш).
        foreach (var (id, reason) in quarantine)
            Store.Quarantine(id, reason);
        if (quarantine.Count > 0)
        {
            lock (_lock)
                if (_cards == cards)
                    _cards = null;
            return EnsureCardsNoQuarantineLoop(cards);
        }
        return cards;
    }

    /// <summary>После карантина — ещё одна попытка (уже с откатом); если и она с ошибками, отдаём то, что собралось.</summary>
    private Dictionary<string, ModuleCard> EnsureCardsNoQuarantineLoop(Dictionary<string, ModuleCard> fallback)
    {
        var cards = new Dictionary<string, ModuleCard>(fallback, StringComparer.Ordinal);
        foreach (var p in Store.All)
        {
            if (cards.ContainsKey(p.Module) || p.Kind is not ("content" or "data") || Store.ActiveDir(p) is not { } dir)
                continue;
            try
            {
                var v = ModulePackageVerifier.VerifyInstalled(dir, TrustedKeys());
                if (v.Ok && v.Manifest is not null && v.Manifest.Module == p.Module && v.Manifest.Version == p.Current)
                    cards[p.Module] = ModuleCard.Load(dir, v.Manifest);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Модули: «{p.PackageId}» после отката тоже не читается ({ex.Message}).", "WARNING");
            }
        }
        lock (_lock)
            _cards = cards;
        return cards;
    }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { PosLogger.Log($"Модули: обработчик изменения упал ({ex.Message}).", "WARNING"); }
    }

    /// <summary>IProgress без SynchronizationContext: отчёт сразу в потоке загрузки.</summary>
    private sealed class SyncProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}
