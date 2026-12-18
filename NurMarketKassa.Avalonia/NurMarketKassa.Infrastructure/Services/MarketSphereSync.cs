using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-09-28: вид магазина компании на сервере (market_sphere в GET/PATCH /api/users/company/,
/// BE-18). Раньше вид жил только в настройках каждой кассы и выбирался вручную на каждом ПК.
///
/// Правила:
/// • при входе серверный вид берётся только на новой установке или если на сервере его сменили с
///   тех пор, как касса видела его в прошлый раз (MarketSphereServerSeen, 2026-09-29) — выбор
///   клиента на уже настроенной кассе при запуске и обновлении не затирается;
/// • null с сервера («не задан») локальный выбор НЕ затирает;
/// • серверное значение применяется один раз на значение: если кассир потом сам переключил вид
///   (а сохранить на сервер не смог — это может только владелец), повторная загрузка компании в
///   этом же запуске его выбор не отменит; поменяет владелец вид на сайте — касса возьмёт новый;
/// • владелец меняет вид в настройках — PATCH на сервер (OperationsSettingsView), при отказе
///   прав остаётся только в этой кассе.
/// </summary>
public static class MarketSphereSync
{
    private static readonly object Sync = new();
    private static string? _companyId;
    private static string? _serverSphere;
    // 2026-11-26 (Д4, отчёт «Проверка сфер»): точная сфера, если сервер вернул её прямо в market_sphere (autoparts, bazaar, bazaar_retail, bazaar_wholesale).
    // _serverSphere при этом — базовая grocery (на ней живут эти сферы), чтобы сравнения в настройках и замок MarketSphereLock работали как прежде.
    private static string? _serverDetail;
    private static string? _appliedKey;
    // 2026-11-29: профиль, который сервер прислал ЯВНО и который не «Продуктовый» (market_profile: hozmag, stroymag, electronics…; или autoparts / bazaar* / clothing / services в market_sphere).
    // Нужен, чтобы облачная «точная сфера» (SettingsCloudSync) не откатывала сферу, выбранную на сайте.
    private static string? _serverExplicit;
    // 2026-12-04 (баг С1): вид взят из отметок сайта в features компании (kind-main-hardware / kind-main-electronics), а не из market_profile / market_sphere.
    private static bool _fromWebKind;
    // 2026-11-29: общие настройки компании (облако) в этом запуске применили MarketSphereDetail — если он расходится с явной сферой сервера, верим серверу.
    private static bool _cloudDetailApplied;
    // 2026-12-04 (откат electronics → hozmag на 0,4 с: облако пришло раньше перечитанной компании): серверу верим против облака, только если компанию запросили ПОСЛЕ применения облака.
    // Общий счётчик порядка: когда начат запрос компании, из ответа которого взят вид, и когда применено облако.
    private static long _clock;
    private static long _serverReadAt;
    private static long _cloudAt;
    // Облако разошлось с известным видом сервера — ждём свежую компанию.
    private static bool _awaitingCompany;

    /// <summary>2026-11-29: касса взяла вид магазина с сервера (сайт NurCRM) — параметр: профиль («hozmag»…). Окна сообщают кассиру, что часть окон перестроится после перезапуска.</summary>
    public static event Action<string>? AppliedFromServer;

    /// <summary>Вид магазина на сервере из последнего ответа компании; null — не задан или ещё не загружен.</summary>
    public static string? ServerSphere
    {
        get { lock (Sync) return _serverSphere; }
    }

    /// <summary>2026-11-26 (Д4): точная сфера с сервера (autoparts / bazaar…) или null, если сервер вернул обычную базовую сферу или ничего.</summary>
    public static string? ServerDetail
    {
        get { lock (Sync) return _serverDetail; }
    }

    /// <summary>2026-11-26 (Д4): значения market_sphere, которые касса понимает как точную сферу на базе grocery (как в мобилке ShopModeX.fromDetail).</summary>
    internal static bool IsServerDetail(string? raw) =>
        raw is "autoparts" or PharmacyProfile.Id or BazaarProfile.Id or BazaarProfile.RetailDetail or BazaarProfile.WholesaleDetail; // 2026-12-17: + «pharmacy» (Аптека)

    /// <summary>2026-12-04: отметка «запрос компании начат» — передаётся в <see cref="RememberFromCompanyJson"/> вместе с ответом.</summary>
    public static long CompanyReadStarted() => Interlocked.Increment(ref _clock);

    /// <summary>Запоминает market_sphere из ответа GET /api/users/company/ (вызывается из
    /// NurMarketApiClient.GetCompanyAsync). Неизвестное значение считается «не задан».</summary>
    /// <param name="readStarted">2026-12-04: <see cref="CompanyReadStarted"/> перед запросом; null — ответ считается самым свежим.</param>
    public static void RememberFromCompanyJson(string? companyId, JsonElement root, long? readStarted = null)
    {
        var data = root;
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("data", out var inner)
            && inner.ValueKind == JsonValueKind.Object)
            data = inner;

        string? sphere = null;
        string? detail = null;
        // 2026-11-29 (жалоба владельца «смена сферы магазина в вебе NurCRM не влияет в десктопе»): для Хозмага, Строймага, Электроники, Канцтоваров сайт отдаёт market_sphere = null, а сферу пишет в
        // market_profile (мобилка с 1.18.24 читает именно его). Известный профиль читаем первым: базовая сфера — из профиля, точная — сам профиль. «grocery», пусто и незнакомый профиль — прежний путь через market_sphere.
        var profileRaw = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("market_profile", out var pel) && pel.ValueKind == JsonValueKind.String
            ? SphereCatalog.SanitizeDetail(pel.GetString())
            : null;
        if (profileRaw is not null && profileRaw != MarketSpheres.Grocery && SphereCatalog.TryGet(profileRaw) is { } known)
        {
            if (known.Id is MarketSpheres.Clothing or MarketSpheres.Services)
                sphere = known.Id;
            else
            {
                sphere = known.BaseBehavior;
                // bazaar_retail / bazaar_wholesale хранятся как есть (розница / опт — SphereSettings.GetBazaarMode); остальное — id профиля (hardware → stroymag).
                detail = profileRaw is BazaarProfile.RetailDetail or BazaarProfile.WholesaleDetail ? profileRaw : known.Id;
            }
        }
        else if (data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("market_sphere", out var el)
            && el.ValueKind == JsonValueKind.String)
        {
            var raw = el.GetString()?.Trim().ToLowerInvariant();
            if (raw is MarketSpheres.Grocery or MarketSpheres.Clothing or MarketSpheres.Services)
                sphere = raw;
            else if (IsServerDetail(raw))
            {
                // 2026-11-26 (Д4): раньше такие значения считались «не задан», и на чистой установке касса спрашивала «Какой у вас магазин?».
                sphere = MarketSpheres.Grocery;
                detail = raw;
            }
        }

        // 2026-12-04 (баг С1, проверка сфер): «Хозмаг» и «Электронику» сайт сохраняет как market_sphere = grocery, а сам вид — в features компании. Только при grocery без профиля.
        var fromWebKind = false;
        if (sphere == MarketSpheres.Grocery && detail is null && WebKind(data) is { } webKind)
        {
            detail = webKind;
            fromWebKind = true;
        }

        // 2026-11-29: возврат на сайте «Хозмаг → Продуктовый»: market_profile = grocery, а market_sphere бывает null. Касса уже видела от сервера не-«Продуктовый» вид — значит, это явный возврат, и он применяется.
        // (Если касса ничего, кроме «Продуктового», от сервера не видела, «grocery» без market_sphere остаётся «не задан» — окно первого выбора спрашивает, как раньше.)
        if (sphere is null && profileRaw == MarketSpheres.Grocery
            && UserPreferences.Instance.MarketSphereServerSeen is { } seenBefore && seenBefore != MarketSpheres.Grocery)
            sphere = MarketSpheres.Grocery;

        lock (Sync)
        {
            _companyId = companyId;
            _serverReadAt = readStarted ?? Interlocked.Increment(ref _clock);
            _serverSphere = sphere;
            _serverDetail = detail;
            _serverExplicit = detail ?? (sphere is MarketSpheres.Clothing or MarketSpheres.Services ? sphere : null);
            _fromWebKind = fromWebKind;
        }
    }

    /// <summary>2026-12-04 (баг С1): виды, которые сайт хранит отметками в features: главный вид «kind-main-&lt;вид&gt;» плюс флаг этого вида (открытый код сайта, 04.12:
    /// других видов с флагом нет; остальные приходят в market_sphere). Одного флага мало — electronics_2026_11 бывает и у магазина с другим видом (серийные номера);
    /// без флага отметка — старая (вид на сайте выключен). null — отметок нет: действуют прежние правила.</summary>
    private static string? WebKind(JsonElement data)
    {
        if (!data.TryGetProperty("features", out var list) || list.ValueKind != JsonValueKind.Array)
            return null;
        var features = list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString()!.Trim().ToLowerInvariant()).ToList();
        var main = features.FirstOrDefault(x => x.StartsWith("kind-main-", StringComparison.Ordinal));
        return main switch
        {
            "kind-main-hardware" when features.Contains("hardware_2026_11") => HardwareProfile.HozmagId,
            "kind-main-electronics" when features.Contains("electronics_2026_11") => ElectronicsProfile.Id,
            _ => null,
        };
    }

    /// <summary>Применяет вид с сервера к кассе (вызывается из CompanyInfoService.RefreshAsync после
    /// загрузки компании). Возвращает true, если вид кассы сменился.</summary>
    public static bool ApplyServerValueIfNew()
    {
        string sphere;
        bool fromWebKind;
        bool awaited;
        lock (Sync)
        {
            fromWebKind = _fromWebKind;
            if (_serverSphere is null)
                return false;
            // 2026-11-26 (Д4): для точной сферы серверное значение — она сама (autoparts…), а не базовая grocery.
            sphere = _serverDetail ?? _serverSphere;
            var key = (_companyId ?? "") + "|" + sphere;
            // 2026-12-04: пришла компания, запрошенная после расхождения с облаком, — сверяем ещё раз, даже если это значение уже применялось в этом запуске.
            awaited = _awaitingCompany;
            var confirmed = _awaitingCompany && _serverReadAt > _cloudAt;
            if (confirmed)
                _awaitingCompany = false;
            if (key == _appliedKey && !confirmed)
                return false;
            _appliedKey = key;
        }

        // 2026-09-29, правило владельца «при обновлениях не меняй установленные клиентом настройки»:
        // _appliedKey живёт только до закрытия программы, поэтому раньше серверный вид затирал выбор
        // клиента при КАЖДОМ запуске и после каждого обновления («clothing → grocery»). Теперь касса
        // помнит на диске, какой серверный вид уже видела (MarketSphereServerSeen), и берёт его только
        // на новой установке или когда владелец поменял вид на сайте после этого.
        var prefs = UserPreferences.Instance;
        var seen = prefs.MarketSphereServerSeen;
        if (seen != sphere)
        {
            prefs.MarketSphereServerSeen = sphere;
            prefs.SaveToDisk();
        }

        var firstSightOnConfiguredTill = seen is null && prefs.MarketSphereWasInFile;
        if (seen == sphere || firstSightOnConfiguredTill)
        {
            if (firstSightOnConfiguredTill && prefs.MarketSphere != sphere)
                PosLogger.Log($"Вид магазина кассы оставлен: {prefs.MarketSphere} (на сервере {sphere}) — выбор клиента не меняем.", "API");
            // 2026-11-29: сервер не менялся, но облачная точная сфера в этом запуске отличается от явной сферы сервера — верим серверу (иначе после перезапуска касса «застревает» на облачной).
            if (seen == sphere && ServerWinsOverCloud(sphere))
                return ApplyToTill(sphere, $"облачная точная сфера отличалась от сервера ({MarketSpheres.Profile.Id} → {sphere})");
            return false;
        }

        // 2026-12-04 (баг С1): отметки сайта не отменяют выбранное на кассе: «Хозмаг» сайта не меняет «Строймаг»; а если касса до сих пор видела от сервера «Продуктовый»
        // и при этом стоит другой вид (выбрали на самой кассе) — при первом прочтении отметок он остаётся. Дальнейшие смены на сайте применяются как обычно.
        if (fromWebKind && (KeepsStroymag(sphere) || seen == MarketSpheres.Grocery && MarketSpheres.Profile.Id != MarketSpheres.Grocery && MarketSpheres.Profile.Id != sphere))
        {
            PosLogger.Log($"Вид магазина кассы оставлен: {MarketSpheres.Profile.Id} (на сайте {sphere}) — выбор на кассе не меняем.", "API");
            return false;
        }

        // 2026-11-29: сравниваем ПОЛНЫЙ профиль, а не базу: у Хозмага база тоже grocery, и цепочка grocery → Хозмаг → grocery раньше пропускалась. Для базовых clothing / services профиль = база, как было.
        if (SphereCatalog.TryGet(sphere) is { } target && MarketSpheres.Profile.Id == target.Id)
        {
            // 2026-12-04: новый вид сайта облако принесло раньше компании — касса уже в нём, остаётся пересобрать меню и сказать кассиру (как в ApplyToTill).
            if (awaited)
            {
                lock (Sync)
                    _awaitingCompany = false;
                Announce(sphere);
            }
            return false;
        }

        return ApplyToTill(sphere, seen is null ? "новая установка" : $"на сервере сменили {seen} → {sphere}");
    }

    /// <summary>Касса переходит на вид магазина сервера: журнал, смена сферы, «Базар» розница / опт, пересборка меню и разделов, сообщение кассиру.</summary>
    private static bool ApplyToTill(string sphere, string reason)
    {
        var prefs = UserPreferences.Instance;
        PosLogger.Log($"Вид магазина взят с сервера: {prefs.MarketSphere} → {sphere} ({reason}).", "API");
        MarketSpheres.Set(sphere);
        // 2026-11-26 (Д4): «Базар» розница / опт хранится в MarketSphereDetail исходным значением сервера (SphereSettings.GetBazaarMode читает bazaar_wholesale).
        if (sphere is BazaarProfile.RetailDetail or BazaarProfile.WholesaleDetail && prefs.MarketSphereDetail != sphere)
        {
            prefs.MarketSphereDetail = sphere;
            prefs.SaveToDisk();
            MarketSpheres.RaiseChanged();
        }
        Announce(sphere);
        return true;
    }

    private static void Announce(string sphere)
    {
        // 2026-11-29: меню (Смета, Прокат, разделы сферы) слушает TariffGate.PacksChanged — раньше MarketSpheres.Set поднимал только своё Changed, и программа владельца оставалась со старым меню.
        TariffGate.RaisePacksChanged();
        AppliedFromServer?.Invoke(sphere);
    }

    /// <summary>Явная сфера сервера (не «Продуктовый») отличается от текущей кассы, а в этом запуске облачные общие настройки уже применили свою «точную сферу».
    /// 2026-12-04: и компания запрошена после облака — по старому ответу вид не откатываем.</summary>
    private static bool ServerWinsOverCloud(string sphere)
    {
        lock (Sync)
            if (_serverReadAt <= _cloudAt)
                return false;
        return DiffersFromServer(sphere);
    }

    private static bool DiffersFromServer(string sphere)
    {
        lock (Sync)
        {
            if (!_cloudDetailApplied || _serverExplicit is null || (_serverDetail ?? _serverSphere) != sphere)
                return false;
            if (_fromWebKind && KeepsStroymag(sphere))
                return false; // 2026-12-04: «Хозмаг» сайта (общий для хозтоваров) не откатывает облачный «Строймаг»
        }
        return SphereCatalog.TryGet(sphere) is { } target && MarketSpheres.Profile.Id != target.Id;
    }

    /// <summary>2026-12-04: сайт знает только «Хозмаг и стройматериалы» — выбранный на кассе «Строймаг» остаётся.</summary>
    private static bool KeepsStroymag(string sphere) => sphere == HardwareProfile.HozmagId && MarketSpheres.Profile.Id == HardwareProfile.StroymagId;

    /// <summary>2026-11-29 (SettingsCloudSync, после применения облачного MarketSphereDetail): сервер (сайт) главнее облачной «точной сферы», которую кассир записать не может (403).
    /// 2026-12-04: известный кассе вид сервера мог устареть (облако пришло раньше перечитанной компании), поэтому сразу не откатываем: перечитываем компанию, и решает
    /// <see cref="ApplyServerValueIfNew"/> по свежему ответу. Без связи остаётся то, что пришло из облака. true — запрошено перечитывание.</summary>
    public static bool NoteCloudDetailApplied()
    {
        string? sphere;
        lock (Sync)
        {
            _cloudDetailApplied = true;
            _cloudAt = Interlocked.Increment(ref _clock);
            sphere = _serverExplicit is null ? null : _serverDetail ?? _serverSphere;
        }
        var differs = sphere is not null && DiffersFromServer(sphere);
        lock (Sync)
            _awaitingCompany = differs;
        if (!differs)
            return false;
        PosLogger.Log($"Вид магазина: общие настройки ({MarketSpheres.Profile.Id}) расходятся с компанией ({sphere}) — перечитываем компанию, прежде чем менять.", "API");
        RereadCompany();
        return true;
    }

    private static void RereadCompany()
    {
        if (AccessSync.CompanyRefresher is not { } refresh)
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await refresh(cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Вид магазина: компания не перечитана ({ex.Message}) — сверим при следующем чтении.", "WARNING");
            }
        });
    }

    /// <summary>Только для тестов: забыть всё, что запомнено в этом запуске (серверный вид, признак «облако применило точную сферу», ключ применения).</summary>
    public static void ResetForTests()
    {
        lock (Sync)
        {
            _companyId = null;
            _serverSphere = null;
            _serverDetail = null;
            _serverExplicit = null;
            _fromWebKind = false;
            _appliedKey = null;
            _cloudDetailApplied = false;
            _serverReadAt = 0;
            _cloudAt = 0;
            _awaitingCompany = false;
        }
    }

    /// <summary>Владелец сохранил вид на сервере из кассы — значение считается уже применённым.</summary>
    public static void NoteSavedOnServer(string sphere)
    {
        var normalized = MarketSpheres.Normalize(sphere);
        lock (Sync)
        {
            _serverSphere = normalized;
            _serverDetail = null; // 2026-11-26 (Д4): владелец записал базовую сферу — точной с сервера больше нет
            _serverExplicit = normalized is MarketSpheres.Clothing or MarketSpheres.Services ? normalized : null; // 2026-11-29
            _fromWebKind = false;
            _awaitingCompany = false;
            _appliedKey = (_companyId ?? "") + "|" + normalized;
        }

        UserPreferences.Instance.MarketSphereServerSeen = normalized;
        UserPreferences.Instance.SaveToDisk();
    }
}
