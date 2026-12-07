using System.Text.Json;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>Fail-closed authorization for cashier actions.</summary>
public sealed class PermissionService : IPermissionService
{
    private static readonly string[] PermissionContainers =
        ["permissions", "user_permissions", "access_rights", "rights"];

    private readonly IAuthApiService _authApi;
    private readonly IAutonomousAuthService _autonomous;

    public PermissionService(IAuthApiService authApi, IAutonomousAuthService autonomous)
    {
        _authApi = authApi;
        _autonomous = autonomous;
    }

    public bool HasPermission(string permission)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);

        // 2026-09-10: автономный (офлайн, без NurCRM) режим — UserPayload здесь всегда пустой
        // (никакого логина через сервер не было вообще), поэтому обычная проверка ниже возвращала
        // "нет прав" НА ВСЁ, включая Склад — баг, пойманный на живом тесте ("в офлайн режиме нет
        // склада"). У автономного режима нет концепции тарифов/ролей NurCRM — единственный
        // локальный владелец имеет полный доступ; ограничивают его только личные PIN-коды
        // сотрудников (EmployeeAccessGate), это отдельный, уже полностью локальный механизм.
        if (_autonomous.IsCurrentSessionAutonomous)
            return true;

        // Просмотр продаж/клиентов/оплаты долга (старые чеки, повторная печать) открыт всем
        // кассирам независимо от роли в NurCRM — по явному решению владельца, а не по правам,
        // выставленным для сотрудника в панели NurCRM.
        if (permission == PosPermissions.ViewSales)
            return true;

        // 2026-11-01 (П-10): «Печать штрих-кодов» — владелец/админ без ограничений; закрыто только когда сервер явно прислал false;
        // поля нет (старый ответ сервера) — не блокируем, чтобы никто не потерял доступ.
        if (permission == PosPermissions.ViewLabels)
            return IsLabelPrintAllowed(_authApi.UserPayload);

        // 2026-11-01 (контрольный аудит, К2-06): «Изменение цены в кассе» (оптовая цена строки и чека): владелец/админ всегда.
        // 2026-11-06: В3 Л4-20 — остальным только при явном true (поля нет — закрыто).
        if (permission == PosPermissions.EditPrice)
            return IsPriceEditAllowed(_authApi.UserPayload);

        // 2026-11-03 (аудит №3, Т3-03): «Склад: редактирование» — владелец/админ всегда. 2026-11-06: В3 Л4-20 — остальным только при явном true (поля нет — закрыто).
        if (permission == PosPermissions.EditProducts)
            return IsProductEditAllowed(_authApi.UserPayload);

        // 2026-11-13 (сервер bc1112, ответ Умара 13.11): «Продажа ниже закупки» — владелец/админ по роли, остальные только при явном true; поля нет — права нет.
        if (permission == PosPermissions.SellBelowCost)
            return IsSellBelowCostAllowed(_authApi.UserPayload);

        // 2026-11-13: «Работа на кассе» (can_use_pos) — закрыта только явным false у не-владельца (нужна для текста отказа, см. DeniedMessage).
        if (permission == PosPermissions.UsePos)
            return IsPosUseAllowed(_authApi.UserPayload);

        // 2026-10-18: «Интерфейс кассира», «Продажа», «Смены» — со своими правилами (не запирать
        // владельца/админа и компании, где доступы сотрудникам не выставлены).
        if (PosPermissions.CashierWork.Contains(permission, StringComparer.OrdinalIgnoreCase))
            return IsCashierWorkAllowed(permission, _authApi.UserPayload);

        // Раньше роль "owner"/"admin" безусловно проходила ЛЮБУЮ проверку, минуя реальные
        // can_view_market_* флаги с сервера (2026-09-06, УБРАНО по явному запросу пользователя).
        // Эти флаги теперь отражают не только права сотрудника, но и тарифный план компании
        // (Старт/Стандарт — см. subscription_plan в ответе api/users/company/): can_view_market_supplier,
        // can_view_additional_services и т.п. включены сервером только на "Стандарт". Слепой пропуск
        // для владельца означал, что тарифные ограничения не действовали на самого частого
        // пользователя кассы — владельца небольшого магазина. Теперь роль вообще не даёт
        // никаких прав "бесплатно" — только реальные can_view_* флаги и явный список permissions.
        if (ExtractPermissionNames(_authApi.UserPayload).Contains(permission))
            return true;

        // 2026-10-30, живой баг (программа владельца): сессия недействительна → права не подтвердить, а «Клиенты» отвечали
        // «Недостаточно прав». Пока нужен повторный вход, роль owner/admin из последнего успешного профиля (он остаётся в памяти,
        // а на диске — в сохранённом входе) даёт доступ к разделам; данные всё равно не загрузятся без входа, откажет сервер.
        if (SessionExpiryMonitor.IsExpired && HasOwnerOrAdminRole(_authApi.UserPayload))
            return true;

        // 2026-10-01: разделы, которые сайт открывает владельцу всегда (PosPermissions.OwnerSections).
        // Тарифные флаги (поставщики, весы, этикетки…) сюда не входят — их по-прежнему решает сервер.
        return PosPermissions.OwnerSections.Contains(permission, StringComparer.OrdinalIgnoreCase)
               && IsOwnerRole(_authApi.UserPayload);
    }

    /// <summary>2026-10-22 (аудит 1.17.59, П-Г, Б3): владелец или админ магазина (роль owner/admin) — ему можно показывать
    /// ключи ИИ в настройках; кассиру — нет. 2026-11-05: программа владельца (--owner) прав сама по себе не даёт.</summary>
    public static bool IsOwnerOrAdmin(JsonElement payload)
    {
        // 2026-11-05 (аудит №4, Л4-10): ключ --owner / NURMARKET_MODE=owner больше НЕ даёт прав владельца — кассир, запустивший exe с ключом под своим
        // логином, видел ключи ИИ. Только роль из профиля (как в CanEditPurchaseDocuments).
        var user = OfflineAuthSessionStore.ResolveUserObject(payload);
        if (user.ValueKind != JsonValueKind.Object)
            user = payload;
        return user.ValueKind == JsonValueKind.Object
               && user.TryGetProperty("role", out var role)
               && role.ValueKind == JsonValueKind.String
               && role.GetString() is { } roleName
               && (roleName.Equals("owner", StringComparison.OrdinalIgnoreCase) || roleName.Equals("admin", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>2026-10-30, редактор накладных закупок: право «Редактор документов закупок» — роль из профиля; право «Настройки», автономный режим и сама программа
    /// владельца (AppMode.IsOwner — она бывает у сотрудника) права не дают. Когда сервер начнёт отдавать флаг can_edit_purchase_documents, его можно будет учитывать здесь;
    /// окончательную проверку всё равно делает сервер.
    /// 2026-11-01 (решение владельца «администратор тоже правит всё в накладной»): право у ролей owner И admin; менеджер, кассир и прочие — нет. Роль пишется в журнал правок (by_role).</summary>
    public static bool CanEditPurchaseDocuments(JsonElement payload)
    {
        if (HasOwnerOrAdminRole(payload))
            return true;
        // 2026-11-01 (ответ Умара): сотрудник, которому владелец или администратор выдал право can_edit_purchase_documents (флаг в профиле), тоже правит накладные; менеджер без права — нет.
        var user = OfflineAuthSessionStore.ResolveUserObject(payload);
        if (user.ValueKind != JsonValueKind.Object)
            user = payload;
        return user.ValueKind == JsonValueKind.Object && user.TryGetProperty("can_edit_purchase_documents", out var flag) && flag.ValueKind == JsonValueKind.True;
    }

    /// <summary>2026-10-31: «Удалить» приход в «Истории закупок» — владелец всегда, сотрудник — если сервер выдал ему право
    /// can_unpost_documents в профиле. Окончательную проверку делает сервер (403 permission_denied).</summary>
    public static bool CanDeletePurchaseDocuments(JsonElement payload)
    {
        if (ReceiptEditPolicy.IsOwnerRole(payload))
            return true;
        var user = OfflineAuthSessionStore.ResolveUserObject(payload);
        if (user.ValueKind != JsonValueKind.Object)
            user = payload;
        return user.ValueKind == JsonValueKind.Object
               && user.TryGetProperty("can_unpost_documents", out var flag)
               && flag.ValueKind == JsonValueKind.True;
    }

    /// <summary>2026-11-01 (П-10): право «Печать штрих-кодов» (can_view_market_label). Роль owner/admin из профиля — всегда можно; иначе нельзя только
    /// при явном false (в профиле, user, permissions и т. п.). Поле не пришло — можно.</summary>
    public static bool IsLabelPrintAllowed(JsonElement payload)
    {
        if (HasOwnerOrAdminRole(payload))
            return true;
        return ReadExplicitFlag(payload, PosPermissions.ViewLabels, 0) != false;
    }

    /// <summary>2026-11-01 (К2-06): право «Изменение цены в кассе» (can_view_market_edit_price): роль owner/admin — всегда.
    /// 2026-11-06: В3 Л4-20 (решение владельца «строже») — остальным МОЖНО только при явном true; раньше закрывалось лишь явное false, а нет поля — разрешалось.</summary>
    public static bool IsPriceEditAllowed(JsonElement payload)
    {
        if (HasOwnerOrAdminRole(payload))
            return true;
        return ReadExplicitFlag(payload, PosPermissions.EditPrice, 0) == true;
    }

    /// <summary>2026-11-03 (аудит №3, Т3-03): право «Склад: редактирование» (can_edit_products): роль owner/admin — всегда.
    /// 2026-11-06: В3 Л4-20 (решение владельца «строже») — остальным МОЖНО только при явном true; нет поля — нельзя.</summary>
    public static bool IsProductEditAllowed(JsonElement payload)
    {
        if (HasOwnerOrAdminRole(payload))
            return true;
        return ReadExplicitFlag(payload, PosPermissions.EditProducts, 0) == true;
    }

    /// <summary>2026-11-13 (ответ Умара 13.11, п. 1): право «Продажа ниже закупки» (can_sell_below_cost). Владелец и админ — всегда по роли (сервер им флаг НЕ присылает, поле null);
    /// остальным — только явный true в профиле (user, permissions и т. п.): нет поля, false, null — нет права.</summary>
    public static bool IsSellBelowCostAllowed(JsonElement payload) =>
        HasOwnerOrAdminRole(payload) || ReadExplicitFlag(payload, PosPermissions.SellBelowCost, 0) == true;

    // 2026-11-09: internal — строка «для поддержки» в отказе по правам (PermissionRecheck.Describe) показывает явное false.
    internal static bool? ReadExplicitFlag(JsonElement element, string name, int depth)
    {
        if (depth > 5)
            return null;
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && string.Equals(item.GetString(), name, StringComparison.OrdinalIgnoreCase))
                    return true;
            return null;
        }
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in element.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => (bool?)null };
        foreach (var property in element.EnumerateObject())
            if (PermissionContainers.Contains(property.Name, StringComparer.OrdinalIgnoreCase) || property.Name is "user" or "profile" or "data" or "cashier")
                if (ReadExplicitFlag(property.Value, name, depth + 1) is { } found)
                    return found;
        return null;
    }

    /// <summary>Роль owner/admin именно из профиля (без AppMode.IsOwner: программа владельца бывает и у сотрудника).</summary>
    internal static bool HasOwnerOrAdminRole(JsonElement payload)
    {
        var user = OfflineAuthSessionStore.ResolveUserObject(payload);
        if (user.ValueKind != JsonValueKind.Object)
            user = payload;
        return user.ValueKind == JsonValueKind.Object
               && user.TryGetProperty("role", out var role)
               && role.ValueKind == JsonValueKind.String
               && role.GetString() is { } roleName
               && (roleName.Equals("owner", StringComparison.OrdinalIgnoreCase) || roleName.Equals("admin", StringComparison.OrdinalIgnoreCase));
    }

    // 2026-11-09: роль — из объекта пользователя (ResolveUserObject), как в HasOwnerOrAdminRole: при обёртке {"user":{…,"role":"owner"}}
    // (ответ входа без id у user) владельцу закрывались его же «Склад»/«Аналитика»/«Клиенты»/«Заказы».
    private static bool IsOwnerRole(JsonElement payload) =>
        OfflineAuthSessionStore.ResolveUserObject(payload) is { ValueKind: JsonValueKind.Object } user
        && user.TryGetProperty("role", out var role)
        && role.ValueKind == JsonValueKind.String
        && string.Equals(role.GetString(), "owner", StringComparison.OrdinalIgnoreCase);

    /// <summary>2026-10-18, ревью безопасности: «доступы сотруднику выставлены» — только по ЛИЧНЫМ флагам
    /// (базовые/секторные доступы формы «Управление доступами», EmployeeAccessFlags). Флаги модулей компании
    /// (showcase, documents, whatsapp, instagram, telegram и т. п.) сервер ставит сам — по ним не судим.</summary>
    private static readonly string[] PersonalAccessFlags =
    {
        "can_view_cashier", "can_view_sale", "can_view_shifts", "can_view_products", "can_view_analytics",
        "can_view_clients", "can_view_employees", "can_view_cashbox", "can_view_settings", "can_view_brand_category",
        // 2026-10-18, повторное ревью: секторный «Документы» и личные доступы «Касса Маркета» (EmployeeAccessFlags).
        "can_view_document", "can_view_market_discount", "can_view_market_edit_price", "can_view_market_delete_cart_item",
        "can_view_market_employee_return",
        // can_view_market_procurement / can_view_market_supplier намеренно не входят: по комментарию выше их сервер
        // ставит по тарифу («Стандарт»), а не владелец сотруднику. ПРОВЕРИТЬ НА NBS: выдаёт ли сайт их роли сам.
    };

    /// <summary>2026-10-18: доступы работы на кассе. Разрешено, если: владелец или админ (роль owner/admin
    /// или доступ «Настройки» — тот же признак, что у EmployeeAccessGate); доступ включён; или сотруднику
    /// не выставлено ни одного личного доступа (PersonalAccessFlags) — как было до проверки.</summary>
    private static bool IsCashierWorkAllowed(string permission, JsonElement payload)
    {
        var user = OfflineAuthSessionStore.ResolveUserObject(payload);
        if (user.ValueKind != JsonValueKind.Object)
            user = payload;
        if (user.ValueKind == JsonValueKind.Object
            && user.TryGetProperty("role", out var role)
            && role.ValueKind == JsonValueKind.String
            && role.GetString() is { } roleName
            && (roleName.Equals("owner", StringComparison.OrdinalIgnoreCase) || roleName.Equals("admin", StringComparison.OrdinalIgnoreCase)))
            return true;

        // 2026-10-28 (Б-16): сервер может явно закрыть работу на кассе сотруднику полем can_use_pos=false (у всех true). Владельца и
        // админа это не касается (проверено выше). Поля нет (старый сервер) — прежнее поведение.
        if (IsPosClosedByServer(user))
            return false;

        var names = ExtractPermissionNames(payload);
        if (names.Contains(PosPermissions.ViewSettings) || names.Contains(permission))
            return true;

        return !PersonalAccessFlags.Any(names.Contains);
    }

    /// <summary>2026-11-13: сервер явно закрыл «Работу на кассе» полем can_use_pos=false (user — объект пользователя из профиля).</summary>
    private static bool IsPosClosedByServer(JsonElement user) =>
        user.ValueKind == JsonValueKind.Object && user.TryGetProperty("can_use_pos", out var usePos) && usePos.ValueKind == JsonValueKind.False;

    /// <summary>2026-11-13: «Работа на кассе» разрешена: владелец/админ — всегда; остальным — если сервер не прислал can_use_pos=false.</summary>
    public static bool IsPosUseAllowed(JsonElement payload)
    {
        if (HasOwnerOrAdminRole(payload))
            return true;
        var user = OfflineAuthSessionStore.ResolveUserObject(payload);
        if (user.ValueKind != JsonValueKind.Object)
            user = payload;
        return !IsPosClosedByServer(user);
    }

    /// <summary>2026-10-18: понятный отказ по доступу работы на кассе — что включить на сайте.
    /// 2026-11-13: подсказка «Управление → Сотрудники» (сотрудники теперь в программе владельца, а не в «Настройки → Сотрудники»); право «Работа на кассе» (can_use_pos) называется своим именем.</summary>
    public static string CashierWorkDeniedMessage(string permission)
    {
        var (ru, ky, en, tr, uz) = permission switch
        {
            PosPermissions.Sale => ("Продажа", "Сатуу", "Sale", "Satış", "Sotuv"),
            PosPermissions.ViewShifts => ("Смены", "Сменалар", "Shifts", "Vardiyalar", "Smenalar"),
            PosPermissions.UsePos => ("Работа на кассе", "Кассада иштөө", "Work at the till", "Kasada çalışma", "Kassada ishlash"),
            _ => ("Интерфейс кассира", "Кассир интерфейси", "Cashier interface", "Kasiyer arayüzü", "Kassir interfeysi"),
        };
        return NamedRightMessage(ru, ky, en, tr, uz);
    }

    internal static string NamedRightMessage(string ru, string ky, string en, string tr, string uz) => Tr.T(
        $"Нет доступа «{ru}». Попросите владельца включить его на сайте app.nurcrm.kg: Сотрудники → ваш сотрудник → Доступы → «{ru}» (или в программе владельца: Управление → Сотрудники).",
        $"«{ky}» укугу жок. Ээсинен аны app.nurcrm.kg сайтында күйгүзүүнү сураныңыз: Кызматкерлер → сиздин кызматкер → Укуктар → «{ky}» (же ээсинин программасында: Башкаруу → Кызматкерлер).",
        $"No “{en}” permission. Ask the owner to turn it on at app.nurcrm.kg: Employees → your employee → Permissions → “{en}” (or in the owner's program: Management → Employees).",
        $"«{tr}» erişimi yok. Sahibinden app.nurcrm.kg sitesinde açmasını isteyin: Personel → personeliniz → Erişimler → «{tr}» (veya sahibinin programında: Yönetim → Personel).",
        $"«{uz}» huquqi yo'q. Egasidan uni app.nurcrm.kg saytida yoqishni so'rang: Xodimlar → sizning xodimingiz → Huquqlar → «{uz}» (yoki egasining dasturida: Boshqaruv → Xodimlar).");

    /// <summary>2026-11-13 (живая проверка доступов, замечание 5): отказ с названием права. «Продажа», «Смены», «Интерфейс кассира» при закрытой «Работе на кассе» (can_use_pos=false) называют именно её —
    /// раньше кассир видел «Нет доступа «Продажа»», хотя «Продажа» была включена. Остальные права — по названию из формы доступов; неизвестное — общий текст.</summary>
    public static string DeniedMessage(IPermissionService? permissions, string permission)
    {
        if (PosPermissions.CashierWork.Contains(permission, StringComparer.OrdinalIgnoreCase))
            return CashierWorkDeniedMessage(permissions is not null && !permissions.HasPermission(PosPermissions.UsePos) ? PosPermissions.UsePos : permission);
        if (permission == PosPermissions.UsePos)
            return CashierWorkDeniedMessage(permission);
        var named = permission switch
        {
            PosPermissions.ViewSettings => ("Настройки", "Жөндөөлөр", "Settings", "Ayarlar", "Sozlamalar"),
            PosPermissions.ApplyDiscount => ("Скидка в кассе", "Кассадагы арзандатуу", "Discount at checkout", "Kasada indirim", "Kassada chegirma"),
            PosPermissions.DeleteCartItem => ("Удаление позиций из корзины", "Себеттен позицияларды өчүрүү", "Removing items from the cart", "Sepetten ürün silme", "Savatdan pozitsiyalarni o'chirish"),
            PosPermissions.EditPrice => ("Изменение цены в кассе", "Кассада баасын өзгөртүү", "Price change at checkout", "Kasada fiyat değiştirme", "Kassada narxni o'zgartirish"),
            PosPermissions.ViewScales => ("Интеграция с весами", "Тараза менен интеграция", "Scale integration", "Tartı entegrasyonu", "Tarozi bilan integratsiya"),
            PosPermissions.ViewLabels => ("Печать штрих-кодов", "Штрихкод басып чыгаруу", "Barcode printing", "Barkod yazdırma", "Shtrix-kod chop etish"),
            PosPermissions.ViewProducts => ("Склад", "Склад", "Warehouse", "Depo", "Ombor"),
            PosPermissions.EditProducts => ("Склад: редактирование", "Склад: түзөтүү", "Warehouse: edit", "Depo: düzenleme", "Ombor: tahrirlash"),
            PosPermissions.ViewAnalytics => ("Аналитика", "Аналитика", "Analytics", "Analitik", "Analitika"),
            PosPermissions.ViewClients => ("Клиенты", "Кардарлар", "Clients", "Müşteriler", "Mijozlar"),
            PosPermissions.EmployeeReturn => ("Возврат продаж сотрудником", "Кызматкер тарабынан кайтаруу", "Sales returns by employee", "Personel tarafından iade", "Xodim tomonidan sotuvlarni qaytarish"),
            PosPermissions.SellBelowCost => ("Продажа ниже закупки", "Сатып алуу баасынан төмөн сатуу", "Selling below cost", "Alış fiyatının altında satış", "Xarid narxidan past sotish"),
            _ => default((string, string, string, string, string)),
        };
        if (named.Item1 is null)
            return Tr.T("Недостаточно прав для выполнения этой операции.", "Бул операцияны аткарууга укук жетишсиз.", "Insufficient permissions to perform this operation.", "Bu işlemi gerçekleştirmek için yetkiniz yok.", "Bu amalni bajarish uchun huquq yetarli emas.");
        return NamedRightMessage(named.Item1, named.Item2, named.Item3, named.Item4, named.Item5);
    }

    /// <summary>2026-11-13: «Интерфейс кассира» отняли, а в чеке есть товары — кассира не обрываем, касса закроется после этого чека.</summary>
    public static string CashierInterfaceRevokedWithCheckMessage() => Tr.T(
        "Владелец отключил вам «Интерфейс кассира». Завершите или отложите текущий чек — после этого касса закроется и вернётся к окну входа.",
        "Ээси сизден «Кассир интерфейси» укугун алып салды. Учурдагы чекти аягына чыгарыңыз же кийинкиге калтырыңыз — андан кийин касса жабылып, кирүү терезесине кайтат.",
        "The owner turned off your “Cashier interface” permission. Finish or hold the current receipt — then the till will close and return to the sign-in window.",
        "Sahibi «Kasiyer arayüzü» yetkinizi kapattı. Mevcut fişi tamamlayın veya bekletin — ardından kasa kapanır ve giriş penceresine döner.",
        "Egasi sizning «Kassir interfeysi» huquqingizni o'chirdi. Joriy chekni yakunlang yoki kechiktiring — shundan keyin kassa yopiladi va kirish oynasiga qaytadi.");

    public void Demand(string permission)
    {
        if (!HasPermission(permission))
            throw new PermissionDeniedException(permission);
    }

    internal static HashSet<string> ExtractPermissionNames(JsonElement payload)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Visit(payload, result, 0);
        return result;
    }

    private static void Visit(JsonElement element, HashSet<string> result, int depth)
    {
        if (depth > 5)
            return;
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } name)
                    result.Add(name);
                else
                    Visit(item, result, depth + 1);
            }
            return;
        }
        if (element.ValueKind != JsonValueKind.Object)
            return;

        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.StartsWith("can_", StringComparison.OrdinalIgnoreCase) &&
                property.Value.ValueKind is JsonValueKind.True)
            {
                result.Add(property.Name);
                continue;
            }

            if (PermissionContainers.Contains(property.Name, StringComparer.OrdinalIgnoreCase) ||
                property.Name is "user" or "profile" or "data" or "cashier")
            {
                Visit(property.Value, result, depth + 1);
            }
        }
    }
}
