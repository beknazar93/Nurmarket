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
    // 2026-11-29: общие настройки компании (облако) в этом запуске применили MarketSphereDetail — если он расходится с явной сферой сервера, верим серверу.
    private static bool _cloudDetailApplied;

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
        raw is "autoparts" or BazaarProfile.Id or BazaarProfile.RetailDetail or BazaarProfile.WholesaleDetail;

    /// <summary>Запоминает market_sphere из ответа GET /api/users/company/ (вызывается из
    /// NurMarketApiClient.GetCompanyAsync). Неизвестное значение считается «не задан».</summary>
    public static void RememberFromCompanyJson(string? companyId, JsonElement root)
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

        // 2026-11-29: возврат на сайте «Хозмаг → Продуктовый»: market_profile = grocery, а market_sphere бывает null. Касса уже видела от сервера не-«Продуктовый» вид — значит, это явный возврат, и он применяется.
        // (Если касса ничего, кроме «Продуктового», от сервера не видела, «grocery» без market_sphere остаётся «не задан» — окно первого выбора спрашивает, как раньше.)
        if (sphere is null && profileRaw == MarketSpheres.Grocery
            && UserPreferences.Instance.MarketSphereServerSeen is { } seenBefore && seenBefore != MarketSpheres.Grocery)
            sphere = MarketSpheres.Grocery;

        lock (Sync)
        {
            _companyId = companyId;
            _serverSphere = sphere;
            _serverDetail = detail;
            _serverExplicit = detail ?? (sphere is MarketSpheres.Clothing or MarketSpheres.Services ? sphere : null);
        }
    }

    /// <summary>Применяет вид с сервера к кассе (вызывается из CompanyInfoService.RefreshAsync после
    /// загрузки компании). Возвращает true, если вид кассы сменился.</summary>
    public static bool ApplyServerValueIfNew()
    {
        string sphere;
        lock (Sync)
        {
            if (_serverSphere is null)
                return false;
            // 2026-11-26 (Д4): для точной сферы серверное значение — она сама (autoparts…), а не базовая grocery.
            sphere = _serverDetail ?? _serverSphere;
            var key = (_companyId ?? "") + "|" + sphere;
            if (key == _appliedKey)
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

        // 2026-11-29: сравниваем ПОЛНЫЙ профиль, а не базу: у Хозмага база тоже grocery, и цепочка grocery → Хозмаг → grocery раньше пропускалась. Для базовых clothing / services профиль = база, как было.
        if (SphereCatalog.TryGet(sphere) is { } target && MarketSpheres.Profile.Id == target.Id)
            return false;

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
        // 2026-11-29: меню (Смета, Прокат, разделы сферы) слушает TariffGate.PacksChanged — раньше MarketSpheres.Set поднимал только своё Changed, и программа владельца оставалась со старым меню.
        TariffGate.RaisePacksChanged();
        AppliedFromServer?.Invoke(sphere);
        return true;
    }

    /// <summary>Явная сфера сервера (не «Продуктовый») отличается от текущей кассы, а в этом запуске облачные общие настройки уже применили свою «точную сферу».</summary>
    private static bool ServerWinsOverCloud(string sphere)
    {
        lock (Sync)
        {
            if (!_cloudDetailApplied || _serverExplicit is null || (_serverDetail ?? _serverSphere) != sphere)
                return false;
        }
        return SphereCatalog.TryGet(sphere) is { } target && MarketSpheres.Profile.Id != target.Id;
    }

    /// <summary>2026-11-29 (SettingsCloudSync, после применения облачного MarketSphereDetail): сервер (сайт) главнее облачной «точной сферы», которую кассир записать не может (403) —
    /// если компания уже загружена и её явная сфера отличается, касса берёт сферу сервера. Если компания придёт позже — то же сделает ApplyServerValueIfNew.</summary>
    public static bool NoteCloudDetailApplied()
    {
        string? sphere;
        lock (Sync)
        {
            _cloudDetailApplied = true;
            sphere = _serverExplicit is null ? null : _serverDetail ?? _serverSphere;
        }
        if (sphere is null || !ServerWinsOverCloud(sphere))
            return false;
        return ApplyToTill(sphere, $"облачная точная сфера отличалась от сервера ({MarketSpheres.Profile.Id} → {sphere})");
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
            _appliedKey = null;
            _cloudDetailApplied = false;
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
            _appliedKey = (_companyId ?? "") + "|" + normalized;
        }

        UserPreferences.Instance.MarketSphereServerSeen = normalized;
        UserPreferences.Instance.SaveToDisk();
    }
}
