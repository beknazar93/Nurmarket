namespace NurMarketKassa.Services;

/// <summary>2026-12-11 (решение владельца): на «Старте», «Мини» и «Своё» в компании не больше 3 человек — один владелец, один администратор и один кассир.
/// Без модуля «Сотрудники и доступы» (<see cref="PaidTool.Employees"/>) добавить сотрудника можно только в минимальном виде («Добавить сотрудника (до 3)», права роли стандартные);
/// за пределом лимита — понятное окно с предложением «Стандарта». Сервер лимит проверяет сам (<c>max_staff</c>); здесь — проверка до отправки, чтобы человек не получал сырую ошибку.
/// Роль определяется по названию роли с сервера: «администратор» — администратор, любое другое название (кроме владельца) считается кассиром; общий лимит — 3 человека с владельцем (2026-12-12).</summary>
public static class StartStaffLimit
{
    public const int Max = 3;

    public enum Verdict
    {
        /// <summary>Можно добавлять.</summary>
        Allowed,
        /// <summary>Уже 3 человека (владелец + 2).</summary>
        LimitReached,
        /// <summary>На эту роль уже есть человек (один администратор, один кассир).</summary>
        RoleTaken,
    }

    /// <summary>Лимит действует: «Старт», «Мини» или «Своё» (схема включена), а на «Стандарте» и в автономной кассе — нет.
    /// 2026-12-26 (аудит «Старта», Б2): и в программе владельца тоже (раньше там лимит не действовал — через неё можно было добавить сколько угодно сотрудников).</summary>
    public static bool Applies => PaidTools.StartSchemeEnabled && !AppMode.OwnerSectionsInKassa && TariffGate.IsKassaSectionsPlan;

    /// <summary>Минимальный режим добавления сотрудника: лимит действует, а модуль «Сотрудники и доступы» не подключён.</summary>
    public static bool MinimalMode => Applies && PaidTools.IsLocked(PaidTool.Employees);

    /// <summary>2026-12-13 (аудит 13.12, С-9): роль, которой помечаем владельца, найденного по id (а не по названию роли).</summary>
    private const string OwnerMarker = "owner";

    /// <summary>2026-12-13 (аудит 13.12, С-9): id вошедшего, если он владелец (роль owner из профиля); иначе null.</summary>
    public static string? CurrentOwnerId()
    {
        try
        {
            var payload = EmployeeAccessGate.CurrentUserProvider?.Invoke() ?? default;
            var user = OfflineAuthSessionStore.ResolveUserObject(payload);
            if (user.ValueKind != System.Text.Json.JsonValueKind.Object)
                user = payload;
            if (user.ValueKind != System.Text.Json.JsonValueKind.Object
                || !user.TryGetProperty("role", out var role) || role.ValueKind != System.Text.Json.JsonValueKind.String
                || !string.Equals(role.GetString(), OwnerMarker, StringComparison.OrdinalIgnoreCase))
                return null;
            return user.TryGetProperty("id", out var id) && id.ValueKind is System.Text.Json.JsonValueKind.String or System.Text.Json.JsonValueKind.Number
                ? id.ToString()
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>2026-12-13 (аудит 13.12, Н-4): id владельца из данных компании (<c>CompanyInfoService.LastCompany.OwnerId</c>) — не зависит от того, кто сейчас вошёл. Сервер поле не подтвердил: нет — null.</summary>
    public static string? CompanyOwnerId()
    {
        var id = CompanyInfoService.LastCompany?.OwnerId;
        return string.IsNullOrWhiteSpace(id) ? null : id.Trim();
    }

    /// <summary>2026-12-13 (Н-4): id владельца для лимита: сначала запись сотрудника с системной ролью owner (<paramref name="fromStaffList"/>), потом поле компании, потом вошедший владелец.
    /// Раньше брался только вошедший владелец — когда сотрудника добавляет администратор, владельца с названием роли «Директор» считали ещё и как сотрудника.</summary>
    public static string? ResolveOwnerId(string? fromStaffList = null) =>
        !string.IsNullOrWhiteSpace(fromStaffList) ? fromStaffList.Trim() : CompanyOwnerId() ?? CurrentOwnerId();

    /// <summary>2026-12-13 (Н-4): id владельца в списке сотрудников — запись с системной ролью (код role) owner; нет такой — null.</summary>
    public static string? OwnerIdInStaff(IEnumerable<(string? Id, string? RoleCode)> staff) =>
        staff.FirstOrDefault(x => string.Equals(x.RoleCode?.Trim(), OwnerMarker, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(x.Id)).Id;

    /// <summary>2026-12-13 (аудит 13.12, С-9): роли сотрудников для <see cref="Check"/>. Владельца находим по id (<see cref="ResolveOwnerId"/>) и называем «owner» — как бы ни называлась его роль на сервере («Директор»), второй раз его не посчитают.
    /// Id владельца неизвестен (ни в списке, ни в компании, вошёл не он) — как раньше, по названию роли. <paramref name="ownerId"/> = "" — владельца не искать (тест).</summary>
    public static List<string?> RoleNames(IEnumerable<(string? Id, string? RoleName)> staff, string? ownerId = null)
    {
        ownerId ??= ResolveOwnerId();
        return staff.Select(x => !string.IsNullOrWhiteSpace(ownerId) && string.Equals(x.Id?.Trim(), ownerId.Trim(), StringComparison.OrdinalIgnoreCase) ? OwnerMarker : x.RoleName).ToList();
    }

    private static bool IsOwnerRole(string? role) => Has(role, "владел", "ээси", "owner", "sahip", "egasi");

    private static bool IsAdminRole(string? role) => Has(role, "админ", "admin", "yönetici", "administrator");

    private static bool Has(string? text, params string[] parts) =>
        !string.IsNullOrWhiteSpace(text) && parts.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>Проверка до создания сотрудника. <paramref name="existingRoleNames"/> — роли уже заведённых сотрудников (без владельца, если его роль известна); владелец считается всегда.</summary>
    public static Verdict Check(IReadOnlyCollection<string?> existingRoleNames, string? newRoleName)
    {
        if (!Applies)
            return Verdict.Allowed;
        // 2026-12-12 (аудит 12.12, п. 9): считаем всех сотрудников кроме владельца (≤ 2) и по ролям: 1 администратор, 1 кассир; ЛЮБАЯ другая роль («Продавец», «Менеджер») считается кассиром —
        // раньше незнакомое название роли обходило проверку «одна на роль». Роль нового не известна (null) — только общий лимит, остальное решит сервер (employee_limit_reached).
        var others = existingRoleNames.Where(r => !IsOwnerRole(r)).ToList();
        if (others.Count + 1 + 1 > Max)
            return Verdict.LimitReached;
        if (string.IsNullOrWhiteSpace(newRoleName))
            return Verdict.Allowed;
        if (IsAdminRole(newRoleName))
            return others.Any(IsAdminRole) ? Verdict.RoleTaken : Verdict.Allowed;
        return others.Any(r => !IsAdminRole(r)) ? Verdict.RoleTaken : Verdict.Allowed;
    }

    /// <summary>2026-12-11 (ответ Умара 11.12): код отказа сервера при создании сотрудника, смене роли и возврате уволенного на «Старте».</summary>
    public const string ServerLimitCode = "employee_limit_reached";

    /// <summary>2026-12-11: сервер ответил employee_limit_reached (code / error.code / detail); <paramref name="role"/> — admin | cashier из поля role (null — не прислал).</summary>
    public static bool IsServerLimit(Exception? ex, out string? role)
    {
        role = null;
        if (ex is not ApiException { Payload: { ValueKind: System.Text.Json.JsonValueKind.Object } p })
            return false;
        var payload = p.TryGetProperty("error", out var inner) && inner.ValueKind == System.Text.Json.JsonValueKind.Object ? inner : p;
        if (!payload.GetRawText().Contains(ServerLimitCode, StringComparison.OrdinalIgnoreCase) && !p.GetRawText().Contains(ServerLimitCode, StringComparison.OrdinalIgnoreCase))
            return false;
        foreach (var src in new[] { payload, p })
            if (src.TryGetProperty("role", out var r) && r.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(r.GetString()))
            {
                role = r.GetString()!.Trim().ToLowerInvariant();
                break;
            }
        return true;
    }

    /// <summary>2026-12-11 (ответ Умара 11.12): понятный текст на отказ employee_limit_reached (5 языков).</summary>
    // 2026-12-11: модуль «Сотрудники и доступы» лимит 3 человека не снимает (решение владельца: на «Старте» максимум 3) — не обещаем его как выход.
    public static string ServerLimitText() =>
        Tr.T("На вашем тарифе можно 1 администратора и 1 кассира. Больше сотрудников — на тарифе «Стандарт».", // 2026-12-13 (С-9): лимит действует и на «Мини»/«Своё» — пишем «вашем тарифе»
            "Сиздин тарифте 1 администратор жана 1 кассир болот. Көбүрөөк кызматкер — «Стандарт» тарифинде.",
            "Your plan allows 1 administrator and 1 cashier. For more staff, switch to “Standard”.",
            "Tarifenizde 1 yönetici ve 1 kasiyer olabilir. Daha fazla personel için «Standart»a geçin.",
            "Tarifingizda 1 administrator va 1 kassir bo'lishi mumkin. Ko'proq xodim — «Standart» tarifida.");

    public static string LimitTitle => Tr.T("Достигнут лимит сотрудников", "Кызматкерлер лимити бүттү", "Employee limit reached", "Personel sınırına ulaşıldı", "Xodimlar limiti tugadi");

    public static string LimitText(Verdict verdict) => verdict == Verdict.RoleTaken
        ? Tr.T("На вашем тарифе один владелец, один администратор и один кассир — на эту роль человек уже есть. Больше сотрудников и свои роли — на тарифе «Стандарт».",
            "Сиздин тарифте бир ээси, бир администратор жана бир кассир бар — бул ролго адам мурунтан бар. Көбүрөөк кызматкер жана өз ролдор «Стандарт» тарифинде.",
            "On your plan there is one owner, one administrator and one cashier — this role is already taken. More employees and your own roles come with the “Standard” plan.",
            "Tarifenizde bir sahip, bir yönetici ve bir kasiyer vardır — bu rol zaten dolu. Daha fazla personel ve kendi rolleriniz «Standart» tarifesindedir.",
            "Tarifingizda bitta egasi, bitta administrator va bitta kassir bor — bu rol band. Ko'proq xodim va o'z rollaringiz «Standart» tarifida.")
        : Tr.T("На вашем тарифе до 3 человек: владелец, администратор и кассир. Лимит достигнут. Больше сотрудников — на тарифе «Стандарт».",
            "Сиздин тарифте 3 адамга чейин: ээси, администратор жана кассир. Лимит бүттү. Көбүрөөк кызматкер — «Стандарт» тарифинде.",
            "Your plan allows up to 3 people: owner, administrator and cashier. The limit is reached. More employees come with the “Standard” plan.",
            "Tarifenizde 3 kişiye kadar: sahip, yönetici ve kasiyer. Sınıra ulaşıldı. Daha fazla personel «Standart» tarifesindedir.",
            "Tarifingizda 3 kishigacha: egasi, administrator va kassir. Limit tugadi. Ko'proq xodim — «Standart» tarifida.");
}
