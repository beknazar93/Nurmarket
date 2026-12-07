using System.Net.Http;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-12-07: одно из новых прав сотрудника: код, модуль и название на 5 языках (запасное — каталог сервера главнее).</summary>
public sealed record FuncRight(string Code, string Module, string Ru, string Ky, string En, string Turkish, string Uz)
{
    public string Name => Tr.T(Ru, Ky, En, Turkish, Uz);
}

/// <summary>2026-12-07: право из GET users/permissions/catalog/. Raw — элемент ответа (названия по языкам), LegacyFrom — старое право, из которого берётся значение, пока новое не задано.</summary>
public sealed record CatalogRight(string Code, JsonElement Raw, string? LegacyFrom)
{
    public string Name => TariffApi.LocalName(Raw, "name") ?? TariffApi.LocalName(Raw, "names") ?? TariffApi.LocalName(Raw, "title") ?? TariffApi.LocalName(Raw, "label")
        ?? FuncRights.Find(Code)?.Name ?? Code;
}

/// <summary>2026-12-07: группа каталога прав («Основное (бесплатно)» и модули).</summary>
public sealed record CatalogRightGroup(string Id, JsonElement Raw, IReadOnlyList<CatalogRight> Rights)
{
    public string Name => TariffApi.LocalName(Raw, "name") ?? TariffApi.LocalName(Raw, "names") ?? TariffApi.LocalName(Raw, "title") ?? TariffApi.LocalName(Raw, "label")
        ?? FuncModuleIds.BuiltInName(Id);
}

/// <summary>2026-12-07: каталог прав. Точный вид ответа сервер не описал — разбор терпимый: группы с вложенными permissions[] / items[] / rights[] или плоский список прав с module / group.</summary>
public sealed class FuncRightsCatalog
{
    public IReadOnlyList<CatalogRightGroup> Groups { get; init; } = Array.Empty<CatalogRightGroup>();

    public CatalogRight? Find(string code) => Groups.SelectMany(g => g.Rights).FirstOrDefault(r => string.Equals(r.Code, code, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] ListKeys = { "groups", "permissions", "items", "results", "catalog", "data", "rights" };

    /// <summary>null — прав в ответе не нашлось.</summary>
    public static FuncRightsCatalog? Parse(JsonElement root)
    {
        var list = root;
        for (var depth = 0; depth < 3 && list.ValueKind == JsonValueKind.Object; depth++)
        {
            var found = false;
            foreach (var key in ListKeys)
                if (list.TryGetProperty(key, out var next) && next.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                {
                    list = next;
                    found = true;
                    break;
                }
            if (!found)
                return null;
        }
        if (list.ValueKind != JsonValueKind.Array)
            return null;

        var groups = new List<CatalogRightGroup>();
        var flat = new List<(string Module, CatalogRight Right)>();
        foreach (var el in list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
        {
            var nested = new[] { "permissions", "items", "rights" }.Select(k => el.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array ? a : (JsonElement?)null).FirstOrDefault(a => a is not null);
            if (nested is { } rights)
            {
                var parsed = rights.EnumerateArray().Select(ParseRight).OfType<CatalogRight>().ToList();
                if (parsed.Count > 0)
                    groups.Add(new CatalogRightGroup(Str(el, "code") ?? Str(el, "id") ?? Str(el, "key") ?? Str(el, "module") ?? "", el.Clone(), parsed));
                continue;
            }
            if (ParseRight(el) is { } right)
                flat.Add((Str(el, "module") ?? Str(el, "group") ?? "", right));
        }
        foreach (var byModule in flat.GroupBy(f => f.Module))
            groups.Add(new CatalogRightGroup(byModule.Key, default, byModule.Select(f => f.Right).ToList()));

        return groups.Count == 0 ? null : new FuncRightsCatalog { Groups = groups };
    }

    private static CatalogRight? ParseRight(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            return null;
        var code = new[] { "code", "id", "key", "field", "permission" }.Select(k => Str(el, k)).FirstOrDefault(c => c is not null && c.StartsWith("can_", StringComparison.OrdinalIgnoreCase));
        return code is null ? null : new CatalogRight(code, el.Clone(), Str(el, "legacy_from"));
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;
}

/// <summary>
/// 2026-12-07: новые права сотрудника (27 полей can_*) — расчёт сервера GET users/permissions/me/ и каталог GET users/permissions/catalog/.
///
/// Правило: действие закрывается ТОЛЬКО явным запретом (сотруднику выставлено false). Не выставлено (null — берётся из старого права), нет ответа, старый сервер, нет связи,
/// другой пользователь — как раньше. Владелец и администратор не запираются никогда. Модули (module_on / allowed) здесь НЕ учитываются: по модулям касса ничего не закрывает.
/// Кэш только в памяти: пока касса не получила ответ после запуска, действуют прежние права; обрыв связи в течение сеанса последний полученный запрет не снимает.
/// </summary>
public static class FuncRights
{
    private const string MePath = "api/users/permissions/me/";
    private const string CatalogPath = "api/users/permissions/catalog/";
    private static readonly TimeSpan MinGap = TimeSpan.FromMinutes(2);

    public const string CountBlind = "can_count_blind", CountPartial = "can_count_partial", VoidStockDocs = "can_void_stock_docs", StoreCheck = "can_store_check",
        MergeDuplicates = "can_merge_duplicates", PurchaseOrders = "can_purchase_orders", QuickReceipt = "can_quick_receipt", Consignment = "can_consignment",
        TransferStock = "can_transfer_stock", ViewAllBranches = "can_view_all_branches", EditLabelTemplates = "can_edit_label_templates", ViewReportsPro = "can_view_reports_pro",
        ExportReports = "can_export_reports", BuildReports = "can_build_reports", ManageBonuses = "can_manage_bonuses", ManagePromotions = "can_manage_promotions",
        EditDebts = "can_edit_debts", DebtReminders = "can_debt_reminders", ViewTimesheet = "can_view_timesheet", EditTimesheet = "can_edit_timesheet", UseAi = "can_use_ai",
        ManageSite = "can_manage_site", ManageOnlineOrders = "can_manage_online_orders", ManageTgBot = "can_manage_tg_bot", UseCustomerDisplay = "can_use_customer_display",
        UsePhoneScanner = "can_use_phone_scanner", UsePriceCheck = "can_use_price_check";

    public static readonly IReadOnlyList<FuncRight> All = new FuncRight[]
    {
        new(CountBlind, FuncModuleIds.StockPro, "Ревизия вслепую", "Сокур ревизия", "Blind stock count", "Kör sayım", "Yashirin inventarizatsiya"),
        new(CountPartial, FuncModuleIds.StockPro, "Частичная ревизия", "Жарым-жартылай ревизия", "Partial stock count", "Kısmi sayım", "Qisman inventarizatsiya"),
        new(VoidStockDocs, FuncModuleIds.StockPro, "Отмена складских актов", "Склад актыларын жокко чыгаруу", "Voiding stock documents", "Depo belgelerini iptal etme", "Ombor aktlarini bekor qilish"),
        new(StoreCheck, FuncModuleIds.StockPro, "Проверка магазина", "Дүкөндү текшерүү", "Shop check", "Mağaza kontrolü", "Do'konni tekshirish"),
        new(MergeDuplicates, FuncModuleIds.StockPro, "Объединение дублей товаров", "Кайталанган товарларды бириктирүү", "Merging duplicate products", "Yinelenen ürünleri birleştirme", "Takror tovarlarni birlashtirish"),
        new(PurchaseOrders, FuncModuleIds.Purchasing, "Заказы поставщикам", "Жеткирүүчүлөргө буйрутмалар", "Supplier orders", "Tedarikçi siparişleri", "Yetkazib beruvchilarga buyurtmalar"),
        new(QuickReceipt, FuncModuleIds.Purchasing, "Быстрая приёмка", "Тез кабыл алуу", "Quick receiving", "Hızlı mal kabul", "Tezkor qabul"),
        new(Consignment, FuncModuleIds.Purchasing, "Консигнация", "Консигнация", "Consignment", "Konsinye", "Konsignatsiya"),
        new(TransferStock, FuncModuleIds.Branches, "Перемещение товаров", "Товарларды жылдыруу", "Stock transfers", "Stok transferi", "Tovarlarni ko'chirish"),
        new(ViewAllBranches, FuncModuleIds.Branches, "Все филиалы", "Бардык филиалдар", "All branches", "Tüm şubeler", "Barcha filiallar"),
        new(EditLabelTemplates, FuncModuleIds.LabelsScales, "Шаблоны этикеток", "Этикетка калыптары", "Label templates", "Etiket şablonları", "Yorliq shablonlari"),
        new(ViewReportsPro, FuncModuleIds.AnalyticsPro, "Расширенные отчёты", "Кеңейтилген отчёттор", "Advanced reports", "Gelişmiş raporlar", "Kengaytirilgan hisobotlar"),
        new(ExportReports, FuncModuleIds.AnalyticsPro, "Выгрузка отчётов", "Отчётторду жүктөп алуу", "Report export", "Rapor dışa aktarma", "Hisobotlarni eksport qilish"),
        new(BuildReports, FuncModuleIds.AnalyticsPro, "Конструктор отчётов", "Отчёт конструктору", "Report builder", "Rapor oluşturucu", "Hisobot konstruktori"),
        new(ManageBonuses, FuncModuleIds.ClientsLoyalty, "Управление бонусами", "Бонустарды башкаруу", "Bonus management", "Bonus yönetimi", "Bonuslarni boshqarish"),
        new(ManagePromotions, FuncModuleIds.ClientsLoyalty, "Управление акциями", "Акцияларды башкаруу", "Promotion management", "Kampanya yönetimi", "Aksiyalarni boshqarish"),
        new(EditDebts, FuncModuleIds.DebtsPro, "Правка долгов", "Карыздарды оңдоо", "Editing debts", "Borç düzenleme", "Qarzlarni tahrirlash"),
        new(DebtReminders, FuncModuleIds.DebtsPro, "Напоминания о долгах", "Карыз тууралуу эскертмелер", "Debt reminders", "Borç hatırlatmaları", "Qarz eslatmalari"),
        new(ViewTimesheet, FuncModuleIds.StaffPay, "Табель: просмотр", "Табель: көрүү", "Timesheet: viewing", "Puantaj: görüntüleme", "Tabel: ko'rish"),
        new(EditTimesheet, FuncModuleIds.StaffPay, "Табель: отметки", "Табель: белгилөө", "Timesheet: marking", "Puantaj: işaretleme", "Tabel: belgilash"),
        new(UseAi, FuncModuleIds.AiNur, "ИИ-советник", "ЖИ кеңешчи", "AI advisor", "Yapay zekâ danışmanı", "SI maslahatchisi"),
        new(ManageSite, FuncModuleIds.OnlineStore, "Управление сайтом", "Сайтты башкаруу", "Website management", "Site yönetimi", "Saytni boshqarish"),
        new(ManageOnlineOrders, FuncModuleIds.OnlineStore, "Заказы с сайта", "Сайттан келген буйрутмалар", "Online orders", "Site siparişleri", "Saytdan kelgan buyurtmalar"),
        new(ManageTgBot, FuncModuleIds.OnlineStore, "Telegram-бот", "Telegram-бот", "Telegram bot", "Telegram botu", "Telegram-bot"),
        new(UseCustomerDisplay, FuncModuleIds.KassaPlus, "Экран покупателя", "Сатып алуучунун экраны", "Customer display", "Müşteri ekranı", "Xaridor ekrani"),
        new(UsePhoneScanner, FuncModuleIds.KassaPlus, "Телефон как сканер", "Телефон сканер катары", "Phone as a scanner", "Tarayıcı olarak telefon", "Telefon skaner sifatida"),
        new(UsePriceCheck, FuncModuleIds.KassaPlus, "Проверка цены", "Баасын текшерүү", "Price check", "Fiyat sorgulama", "Narxni tekshirish"),
    };

    public static FuncRight? Find(string? code) => All.FirstOrDefault(r => string.Equals(r.Code, code, StringComparison.OrdinalIgnoreCase));

    /// <summary>Ответ me/: Privileged — владелец/админ по мнению сервера; ValueForm — в explicit приходит само значение (есть null), а не признак «задано явно».</summary>
    internal sealed record Me(bool Privileged, bool ValueForm, IReadOnlyDictionary<string, (bool? Granted, JsonValueKind Explicit)> Rights)
    {
        public static Me? Parse(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("permissions", out var perms) || perms.ValueKind != JsonValueKind.Object)
                return null;
            var rights = new Dictionary<string, (bool?, JsonValueKind)>(StringComparer.OrdinalIgnoreCase);
            var valueForm = false;
            foreach (var p in perms.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object))
            {
                bool? granted = p.Value.TryGetProperty("granted", out var g) ? g.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
                var explicitKind = p.Value.TryGetProperty("explicit", out var e) ? e.ValueKind : JsonValueKind.Undefined;
                valueForm |= explicitKind == JsonValueKind.Null;
                rights[p.Name] = (granted, explicitKind);
            }
            return new Me(root.TryGetProperty("privileged", out var priv) && priv.ValueKind == JsonValueKind.True, valueForm, rights);
        }
    }

    /// <summary>Чистое правило запрета (для тестов). <paramref name="user"/> — профиль текущего пользователя.</summary>
    internal static bool Decide(Me? me, JsonElement user, string code)
    {
        if (me is null || me.Privileged || PermissionService.HasOwnerOrAdminRole(user))
            return false;
        if (!me.Rights.TryGetValue(code, out var right) || right.Granted != false)
            return false;
        // Запрет явный, если: сервер пометил право заданным явно; или в профиле это поле равно false; или сервер присылает в explicit само значение и оно false.
        return right.Explicit == JsonValueKind.True
               || PermissionService.ReadExplicitFlag(user, code, 0) == false
               || (me.ValueForm && right.Explicit == JsonValueKind.False);
    }

    private static volatile Tuple<string, Me>? _me;
    private static volatile Tuple<string, FuncRightsCatalog>? _catalog;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _lastAttemptUtc = DateTime.MinValue;

    public static Func<NurMarketApiClient?>? ApiProvider { get; set; }

    private static NurMarketApiClient? Api =>
        (ApiProvider ?? CompanyModules.ApiProvider ?? ServerAddons.ApiProvider ?? ServerLoyalty.ApiProvider)?.Invoke() is { } api && !string.IsNullOrEmpty(api.AccessToken) ? api : null;

    private static JsonElement CurrentUser()
    {
        try { return EmployeeAccessGate.CurrentUserProvider?.Invoke() ?? default; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return default; }
    }

    private static string Key(JsonElement user) => ServerCapabilities.AccountKey() + "|" + (OfflineAuthSessionStore.TryExtractUserId(user) ?? "");

    /// <summary>Явный запрет права текущему сотруднику (см. правило у класса).</summary>
    public static bool IsDenied(string code)
    {
        if (_me is not { } cached)
            return false;
        var user = CurrentUser();
        return cached.Item1 == Key(user) && Decide(cached.Item2, user, code);
    }

    /// <summary>Понятный отказ: название права на языке интерфейса и где владелец его включает.</summary>
    public static string DeniedMessage(string code)
    {
        var r = Find(code);
        return r is null ? PermissionService.NamedRightMessage(code, code, code, code, code) : PermissionService.NamedRightMessage(r.Ru, r.Ky, r.En, r.Turkish, r.Uz);
    }

    public static void RefreshInBackground(bool force = false)
    {
        if (Api is not { } api)
            return;
        _ = Task.Run(async () =>
        {
            try { await RefreshAsync(api, force).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { PosLogger.Log($"Права (me): фоновое обновление: {ex.Message}", "WARNING"); }
        });
    }

    public static Task RefreshAsync(bool force = false, CancellationToken ct = default) => Api is { } api ? RefreshAsync(api, force, ct) : Task.CompletedTask;

    internal static async Task RefreshAsync(NurMarketApiClient api, bool force = false, CancellationToken ct = default)
    {
        var user = CurrentUser();
        if (PermissionService.HasOwnerOrAdminRole(user))
        {
            _me = null; // владельца и админа новые права не касаются — не спрашиваем
            return;
        }
        var key = Key(user);
        if (!force && DateTime.UtcNow - _lastAttemptUtc < MinGap && (_me is null || _me.Item1 == key))
            return;
        if (!await Gate.WaitAsync(force ? Timeout.Infinite : 0, ct).ConfigureAwait(false))
            return;
        try
        {
            _lastAttemptUtc = DateTime.UtcNow;
            var body = await api.RequestAsync(HttpMethod.Get, MePath, null, null, ct, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            _me = Me.Parse(body) is { } me ? Tuple.Create(key, me) : null;
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 405 or 501)
        {
            _me = null; // старый сервер — как раньше
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Права (me) не загружены ({(ex is ApiException a ? "HTTP " + a.StatusCode : ex.GetType().Name)}) — действуют прежние.", "WARNING");
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Каталог прав для окна доступов сотрудника; null — старый сервер, нет связи или ответ не разобран (раздела новых прав тогда нет).</summary>
    public static async Task<FuncRightsCatalog?> LoadCatalogAsync(NurMarketApiClient? client = null, CancellationToken ct = default)
    {
        var api = client ?? Api;
        var account = ServerCapabilities.AccountKey();
        if (api is null || string.IsNullOrEmpty(api.AccessToken))
            return null;
        try
        {
            var body = await api.RequestAsync(HttpMethod.Get, CatalogPath, null, null, ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            if (FuncRightsCatalog.Parse(body) is not { } catalog)
                return null;
            _catalog = Tuple.Create(account, catalog);
            return catalog;
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 405 or 501)
        {
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Каталог прав не загружен ({(ex is ApiException a ? "HTTP " + a.StatusCode : ex.GetType().Name)}).", "WARNING");
            return _catalog is { } c && c.Item1 == account ? c.Item2 : null;
        }
    }

    public static void Reset()
    {
        _me = null;
        _catalog = null;
        _lastAttemptUtc = DateTime.MinValue;
    }

    /// <summary>Только для тестов: подставить ответ me/ для текущего пользователя.</summary>
    internal static void SetForTests(JsonElement? meResponse) =>
        _me = meResponse is { } root && Me.Parse(root) is { } me ? Tuple.Create(Key(CurrentUser()), me) : null;
}
