using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-11-28 (ответ Умара 28.11, сервер bdg2811, «Вход по QR-бейджу — В БОЮ»): серверная схема QR-бейджей кассы. Формат кода тот же, что у локальной схемы
/// (<see cref="CashierBadgeCode"/>: «NMBADGE:v1:&lt;12 hex&gt;:&lt;32 hex&gt;»), но проверяет его сервер: вход — POST api/users/auth/badge/ (без авторизации), выпуск — POST users/employees/{id}/badges/
/// (код отдаётся один раз), отзыв — DELETE users/employees/{id}/badges/{badge_id}/, история — GET users/employees/{id}/badges/. Серверная схема включается только при признаках сервера badge_login
/// и badge_login_enabled; без них (и при 404 на адресе, и при отсутствии связи) касса входит прежней локальной схемой (<see cref="CashierBadgeLogin"/>) — она не тронута.
/// Код бейджа ни в журнал, ни в тексты ошибок не попадает.</summary>
public static class CashierBadgeServer
{
    /// <summary>Только для тестов: подмена признака «вход по бейджу идёт через сервер».</summary>
    internal static Func<bool>? LoginActiveOverride { get; set; }

    /// <summary>Скан бейджа проверяет сервер: он объявил badge_login и у компании включено badge_login_enabled (признаки читаются и на экране входа — по сохранённому списку этого аккаунта).
    /// Список признаков ещё не получен ни разу — false: действует локальная схема.</summary>
    public static bool LoginActive =>
        LoginActiveOverride is { } o
            ? o()
            : ServerCapabilities.CachedLoose(ServerCapabilities.BadgeLogin) == true
              && ServerCapabilities.CachedLoose(ServerCapabilities.BadgeLoginEnabled) == true;

    /// <summary>Выпуск и отзыв бейджей идут через сервер (признак badge_login). Включено ли у компании — решит сервер ответом (feature_off).</summary>
    public static bool IssueSupported => ServerCapabilities.CachedLoose(ServerCapabilities.BadgeLogin) == true;

    /// <summary>Код для сервера: набранная строка (в любой раскладке, с мусором вокруг) → «NMBADGE:v1:id:секрет» в нижнем регистре. null — не бейдж или обрезан (решает локальная схема).</summary>
    public static string? NormalizeCode(string? raw) =>
        CashierBadgeCode.TryParse(raw, out var id, out var secret) ? CashierBadgeCode.Format(id, secret) : null;

    /// <summary>2026-11-28 (правило владельца «не менять настройки и сохранение у клиентов при обновлении»): бейдж, выпущенный прежней локальной схемой, лежит в реестре этой кассы (<see cref="UserPreferences.CashierBadgesJson"/>)
    /// и секрет совпадает — тогда при badge_invalid от сервера входим локальной схемой. Отозванный/просроченный локально тоже «известен»: локальная схема покажет свой понятный отказ. Реестр не меняется, в паузу ничего не засчитывается.</summary>
    public static bool LocalRegistryKnows(string? code, string? registryJson, DateTimeOffset now) =>
        !string.IsNullOrWhiteSpace(registryJson)
        && CashierBadgeRegistry.Verify(code, CashierBadgeRegistry.Parse(registryJson), now).Status
            is CashierBadgeStatus.Ok or CashierBadgeStatus.Revoked or CashierBadgeStatus.Expired;

    // ───────────── вход: разбор ошибок ─────────────

    /// <summary>Ошибка ответа auth/badge/ → <see cref="BadgeLoginError"/>. 404 — на адресе ничего нет (старый сервер): локальная схема. Тело без code: 429 — badge_throttled, остальное — unknown.</summary>
    internal static BadgeLoginError ParseError(int? status, JsonElement? payload)
    {
        if (status == 404)
            return new BadgeLoginError(BadgeLoginError.NotSupported);
        string? code = null, name = null, addon = null;
        int? attempts = null, retry = null;
        if (payload is { ValueKind: JsonValueKind.Object } root)
        {
            code = Str(root, "code");
            name = Str(root, "employee_name");
            addon = Str(root, "addon");
            attempts = Int(root, "attempts_left");
            retry = Int(root, "retry_after");
        }
        code ??= status == 429 ? "badge_throttled" : "unknown";
        return new BadgeLoginError(code, name, attempts, retry, addon);
    }

    private static string? Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;

    private static int? Int(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v))
            return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d))
            return (int)Math.Ceiling(d);
        return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? (int)Math.Ceiling(s) : null;
    }

    /// <summary>Сообщение кассиру на 5 языках по коду ответа сервера (без кода бейджа).</summary>
    public static string Message(BadgeLoginError e) => e.Code switch
    {
        "badge_invalid" => Tr.T("QR-бейдж не распознан. Проверьте бейдж или войдите паролем.", "QR-бейдж таанылган жок. Бейджди текшериңиз же сырсөз менен кириңиз.",
            "The QR badge was not recognised. Check the badge or sign in with the password.", "QR rozet tanınmadı. Rozeti kontrol edin veya şifreyle giriş yapın.", "QR-beydj tanilmadi. Beydjni tekshiring yoki parol bilan kiring."),
        "badge_revoked" => Tr.T("Этот бейдж отозван или перевыпущен, либо сотрудник отключён. Попросите владельца выдать новый бейдж или войдите паролем.",
            "Бул бейдж жокко чыгарылган же кайра чыгарылган, же кызматкер өчүрүлгөн. Ээсинен жаңы бейдж сураңыз же сырсөз менен кириңиз.",
            "This badge was revoked or reissued, or the employee is disabled. Ask the owner for a new badge or sign in with the password.",
            "Bu rozet iptal edildi veya yeniden oluşturuldu ya da personel devre dışı. Sahibinden yeni rozet isteyin veya şifreyle giriş yapın.",
            "Bu beydj bekor qilingan yoki qayta chiqarilgan, yoki xodim o'chirilgan. Egasidan yangi beydj so'rang yoki parol bilan kiring."),
        "badge_expired" => CashierBadgeRegistry.Message(CashierBadgeStatus.Expired),
        "badge_pin_required" => PinPrompt(e.EmployeeName),
        "badge_pin_invalid" => PinInvalid(e.AttemptsLeft),
        "badge_pin_not_set" => Tr.T("Для этого бейджа нужен PIN, но владелец его ещё не задал. Обратитесь к владельцу.", "Бул бейдж үчүн PIN керек, бирок ээси аны али койгон жок. Ээсине кайрылыңыз.",
            "This badge needs a PIN, but the owner has not set one yet. Ask the owner.", "Bu rozet için PIN gerekli, ancak sahibi henüz belirlemedi. Sahibine başvurun.", "Bu beydj uchun PIN kerak, lekin egasi uni hali belgilamagan. Egasiga murojaat qiling."),
        "badge_device_denied" => Tr.T("Этот бейдж привязан к другой кассе и здесь не работает.", "Бул бейдж башка кассага байланган, бул жерде иштебейт.",
            "This badge is bound to another till and does not work here.", "Bu rozet başka bir kasaya bağlı ve burada çalışmaz.", "Bu beydj boshqa kassaga bog'langan va bu yerda ishlamaydi."),
        "pos_denied" => Tr.T("У сотрудника выключена «Работа на кассе». Обратитесь к владельцу.", "Кызматкерде «Кассада иштөө» өчүрүлгөн. Ээсине кайрылыңыз.",
            "“Work at the till” is switched off for this employee. Ask the owner.", "Bu personel için «Kasada çalışma» kapalı. Sahibine başvurun.", "Xodimda «Kassada ishlash» o'chirilgan. Egasiga murojaat qiling."),
        "feature_off" => Tr.T("Вход по QR-бейджу не подключён для этой компании. Владелец включает его в Маркетплейсе («Вход по QR-бейджу»). Войдите паролем.",
            "Бул компания үчүн QR-бейдж менен кирүү кошулган эмес. Ээси аны Маркетплейстен күйгүзөт («QR-бейдж менен кирүү»). Сырсөз менен кириңиз.",
            "QR badge sign-in is not enabled for this company. The owner turns it on in the Marketplace (“QR badge sign-in”). Sign in with the password.",
            "Bu şirket için QR rozetle giriş açık değil. Sahibi bunu Marketplace'te açar («QR rozetle giriş»). Şifreyle giriş yapın.",
            "Bu kompaniya uchun QR-beydj bilan kirish ulanmagan. Egasi uni Marketplace'da yoqadi («QR-beydj bilan kirish»). Parol bilan kiring."),
        "company_blocked" => Tr.T("Компания заблокирована. Обратитесь в поддержку NurCRM.", "Компания бөгөттөлгөн. NurCRM колдоосуна кайрылыңыз.",
            "The company is blocked. Contact NurCRM support.", "Şirket engellendi. NurCRM desteğine başvurun.", "Kompaniya bloklangan. NurCRM qo'llab-quvvatlashiga murojaat qiling."),
        "badge_throttled" => e.RetryAfterSeconds is > 0 and var s ? CashierBadgeRegistry.WaitText(TimeSpan.FromSeconds(s))
            : Tr.T("Слишком много неудачных попыток входа по бейджу. Подождите немного.", "Бейдж менен кирүүнүн ийгиликсиз аракеттери өтө көп. Бир аз күтүңүз.",
                "Too many failed badge sign-in attempts. Wait a little.", "Çok fazla başarısız rozet girişi. Biraz bekleyin.", "Beydj bilan kirishda muvaffaqiyatsiz urinishlar juda ko'p. Biroz kuting."),
        _ => Tr.T("Не удалось войти по бейджу. Войдите паролем.", "Бейдж менен кирүү мүмкүн болгон жок. Сырсөз менен кириңиз.",
            "Could not sign in with the badge. Sign in with the password.", "Rozetle giriş yapılamadı. Şifreyle giriş yapın.", "Beydj bilan kirib bo'lmadi. Parol bilan kiring."),
    };

    /// <summary>«Введите PIN, Айгерим» (сервер прислал employee_name).</summary>
    public static string PinPrompt(string? employeeName) => string.IsNullOrWhiteSpace(employeeName)
        ? Tr.T("Введите PIN бейджа.", "Бейдждин PIN-кодун киргизиңиз.", "Enter the badge PIN.", "Rozet PIN'ini girin.", "Beydj PIN-kodini kiriting.")
        : Tr.T($"Введите PIN, {employeeName}", $"PIN киргизиңиз, {employeeName}", $"Enter the PIN, {employeeName}", $"PIN'i girin, {employeeName}", $"PIN kiriting, {employeeName}");

    private static string PinInvalid(int? attemptsLeft) => attemptsLeft is >= 0 and var n
        ? Tr.T($"Неверный PIN бейджа. Осталось попыток: {n}.", $"Бейдждин PIN-коду туура эмес. Калган аракеттер: {n}.", $"Wrong badge PIN. Attempts left: {n}.",
            $"Rozet PIN'i yanlış. Kalan deneme: {n}.", $"Beydj PIN-kodi noto'g'ri. Qolgan urinishlar: {n}.")
        : Tr.T("Неверный PIN бейджа.", "Бейдждин PIN-коду туура эмес.", "Wrong badge PIN.", "Rozet PIN'i yanlış.", "Beydj PIN-kodi noto'g'ri.");

    // ───────────── выпуск, история, отзыв ─────────────

    /// <summary>Бейдж сотрудника на сервере (поля из users/employees/{id}/badges/). Код сюда не входит.</summary>
    public sealed record ServerBadge(string Id, string Status, DateTimeOffset? CreatedAt, DateTimeOffset? ExpiresAt, bool RequirePin, bool PinSet)
    {
        public bool IsActive => string.Equals(Status, "active", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Тело POST users/employees/{id}/badges/: срок (ISO или null — бессрочно), «нужен PIN» и сам PIN (только если задан). Без PIN поле pin не пишется.</summary>
    internal static string BuildIssueBody(DateTimeOffset? expiresAt, string? pin) =>
        new JsonObject
        {
            ["expires_at"] = expiresAt?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["require_pin"] = !string.IsNullOrEmpty(pin),
            ["pin"] = string.IsNullOrEmpty(pin) ? null : pin,
        }.ToJsonString();

    internal static ServerBadge? ParseBadge(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return null;
        // Ответ выпуска: «бейдж + code + feature» — поля бейджа либо на корне, либо во вложенном badge.
        var o = item.TryGetProperty("badge", out var nested) && nested.ValueKind == JsonValueKind.Object ? nested : item;
        var id = o.TryGetProperty("id", out var idEl) ? (idEl.ValueKind == JsonValueKind.Number ? idEl.GetRawText() : idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null) : null;
        if (string.IsNullOrWhiteSpace(id))
            return null;
        static bool Flag(JsonElement x, string n) => x.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
        static DateTimeOffset? Date(JsonElement x, string n) =>
            x.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;
        return new ServerBadge(id!, Str(o, "status") ?? "", Date(o, "created_at"), Date(o, "expires_at"), Flag(o, "require_pin"), Flag(o, "pin_set"));
    }

    /// <summary>История бейджей сотрудника (GET users/employees/{id}/badges/; results[]). Ответ-массив тоже понимается.</summary>
    public static async Task<List<ServerBadge>> ListAsync(NurMarketApiClient api, string employeeId, CancellationToken ct = default)
    {
        var data = await api.RequestAsync(HttpMethod.Get, $"api/users/employees/{Uri.EscapeDataString(employeeId)}/badges/", null, null, ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
        var items = data.ValueKind == JsonValueKind.Array ? data
            : data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array ? r
            : default;
        var list = new List<ServerBadge>();
        if (items.ValueKind == JsonValueKind.Array)
            foreach (var it in items.EnumerateArray())
                if (ParseBadge(it) is { } b)
                    list.Add(b);
        return list;
    }

    /// <summary>Выпуск: прежние действующие бейджи сотрудника сервер отзывает сам (reissued). Код возвращается ОДИН раз — показать и забыть.</summary>
    public static async Task<(ServerBadge? Badge, string Code)> IssueAsync(NurMarketApiClient api, string employeeId, DateTimeOffset? expiresAt, string? pin, CancellationToken ct = default)
    {
        var body = JsonNode.Parse(BuildIssueBody(expiresAt, pin));
        var data = await api.RequestAsync(HttpMethod.Post, $"api/users/employees/{Uri.EscapeDataString(employeeId)}/badges/", body, null, ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        var code = data.ValueKind == JsonValueKind.Object ? Str(data, "code") : null;
        if (code is null)
            throw new InvalidDataException("в ответе выпуска бейджа нет кода");
        return (ParseBadge(data), code);
    }

    /// <summary>Отзыв (DELETE …/badges/{badge_id}/, 204): сразу на всех кассах.</summary>
    public static Task RevokeAsync(NurMarketApiClient api, string employeeId, string badgeId, CancellationToken ct = default) =>
        api.RequestAsync(HttpMethod.Delete, $"api/users/employees/{Uri.EscapeDataString(employeeId)}/badges/{Uri.EscapeDataString(badgeId)}/", null, null, ct, TimeSpan.FromSeconds(10));

    /// <summary>Понятный текст ошибки выпуска/отзыва: feature_off — как включить; нет права — кто может выпускать; остальное — человеческий текст сбоя.</summary>
    public static string IssueErrorMessage(Exception ex)
    {
        if (ex is ApiException api)
        {
            var code = api.Payload is { ValueKind: JsonValueKind.Object } p ? Str(p, "code") : null;
            if (code == "feature_off")
                return Message(new BadgeLoginError("feature_off"));
            if (api.StatusCode == 403)
                return Tr.T("Выпускать и отзывать QR-бейджи может владелец, администратор или сотрудник с правом «Редактирование сотрудников».",
                    "QR-бейджтерди ээси, администратор же «Кызматкерлерди түзөтүү» укугу бар кызматкер чыгарып, жокко чыгара алат.",
                    "QR badges can be issued and revoked by the owner, an administrator or an employee with the “Edit employees” right.",
                    "QR rozetlerini sahip, yönetici veya «Personel düzenleme» yetkisi olan personel oluşturup iptal edebilir.",
                    "QR-beydjlarni egasi, administrator yoki «Xodimlarni tahrirlash» huquqi bor xodim chiqarishi va bekor qilishi mumkin.");
        }
        return ServerOutageMonitor.UserText(ex);
    }
}
