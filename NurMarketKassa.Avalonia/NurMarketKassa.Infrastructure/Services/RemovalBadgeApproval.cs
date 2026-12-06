using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace NurMarketKassa.Services;

// 2026-12-05 (просьба владельца): удаление из чека можно подтвердить сканом бейджа администратора или владельца — ещё один способ рядом с кодом
// доступа и PIN владельца. Проверяется ТОЛЬКО по данным сервера (своя копия на ПК кассира подделывается): 1) код есть в свежем реестре компании
// (бейджи входа или «QR для подтверждения удалений») и действует; 2) сотрудник бейджа сейчас работает и его роль — owner/admin; 3) PIN, если задан.
// Нет связи или ответ непонятен — отказ, остаётся прежний способ. Счётчик неудач — общий со входом по бейджу. Код и PIN в журнал не пишутся.

/// <summary>Чем кончилась проверка бейджа для подтверждения удаления.</summary>
public enum RemovalBadgeStatus
{
    Approved,
    /// <summary>Код не принят: не прочитан, не из реестра, чужой, отозван, просрочен или пауза после неудач (см. <see cref="RemovalBadgeResult.Badge"/>).</summary>
    BadgeRejected,
    WrongPin,
    /// <summary>Окно PIN закрыто.</summary>
    Cancelled,
    /// <summary>Бейдж настоящий, но его владелец — не администратор и не владелец (или уволен).</summary>
    NotSenior,
    /// <summary>Сервер не ответил или ответил непонятно — проверить нельзя.</summary>
    Unverifiable,
}

public sealed record RemovalBadgeResult(RemovalBadgeStatus Status, string? Name = null, CashierBadgeStatus Badge = CashierBadgeStatus.Ok, TimeSpan? Wait = null)
{
    public bool Approved => Status == RemovalBadgeStatus.Approved;
}

/// <summary>Сотрудник из GET api/users/employees/lite/ (только действующие).</summary>
public sealed record RemovalBadgeStaff(string Id, string? Name, string? Role);

public sealed class RemovalBadgeApproval
{
    /// <summary>Реестр «QR для подтверждения удалений» (тот же формат, что у бейджей входа): войти по такому коду нельзя — экран входа читает другой ключ.</summary>
    public const string CloudKey = "RemovalApprovalBadgesJson";

    private readonly CashierBadgeThrottle _throttle;
    private readonly Func<(string? Login, string? Approval)> _localRegistries;
    private readonly Func<CancellationToken, Task<(string? Login, string? Approval)>> _serverRegistries;
    private readonly Func<CancellationToken, Task<IReadOnlyList<RemovalBadgeStaff>>> _serverStaff;
    private readonly Func<DateTimeOffset> _clock;

    public RemovalBadgeApproval(
        CashierBadgeThrottle throttle,
        Func<(string? Login, string? Approval)> localRegistries,
        Func<CancellationToken, Task<(string? Login, string? Approval)>> serverRegistries,
        Func<CancellationToken, Task<IReadOnlyList<RemovalBadgeStaff>>> serverStaff,
        Func<DateTimeOffset>? clock = null)
    {
        _throttle = throttle;
        _localRegistries = localRegistries;
        _serverRegistries = serverRegistries;
        _serverStaff = serverStaff;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public static RemovalBadgeApproval Create(NurMarketApiClient api) => new(
        CashierBadgeThrottle.Instance,
        () => (UserPreferences.Instance.CashierBadgesJson, UserPreferences.Instance.RemovalApprovalBadgesJson),
        ct => FetchRegistriesAsync(api, ct),
        ct => FetchStaffAsync(api, ct));

    /// <summary>Кто вправе подтверждать удаление: роль owner или admin (как <see cref="PermissionService.IsOwnerOrAdmin"/>).</summary>
    public static bool IsSeniorRole(string? role) =>
        string.Equals(role, "owner", StringComparison.OrdinalIgnoreCase) || string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase);

    /// <param name="raw">Строка бейджа (секрет!) — никуда не записывается.</param>
    /// <param name="askPin">Окно PIN, если бейдж выпущен с PIN; null — окно закрыли.</param>
    public async Task<RemovalBadgeResult> ApproveAsync(string raw, Func<CashierBadgeRecord, Task<string?>> askPin, CancellationToken ct = default)
    {
        if (!CashierBadgeCode.LooksLikeBadge(raw))
            return new RemovalBadgeResult(RemovalBadgeStatus.BadgeRejected, Badge: CashierBadgeStatus.NotBadge);
        // Оборванный скан — не подбор секрета, в паузу не засчитывается (как при входе).
        if (!CashierBadgeCode.TryParse(raw, out var id, out _))
            return new RemovalBadgeResult(RemovalBadgeStatus.BadgeRejected, Badge: CashierBadgeStatus.Malformed);
        if (_throttle.LockedFor(_clock()) is { } wait)
            return new RemovalBadgeResult(RemovalBadgeStatus.BadgeRejected, Badge: CashierBadgeStatus.LockedOut, Wait: wait);

        (string? Login, string? Approval) server;
        try
        {
            server = await _serverRegistries(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Unverifiable(id, ex);
        }

        var records = CashierBadgeRegistry.Parse(server.Approval).Concat(CashierBadgeRegistry.Parse(server.Login)).ToList();
        var check = CashierBadgeRegistry.Verify(raw, records, _clock());
        // Отозвали на этой кассе, а на сервер отзыв ещё не ушёл — тоже отказ.
        var local = _localRegistries();
        if (check.Status == CashierBadgeStatus.Ok
            && CashierBadgeRegistry.Parse(local.Approval).Concat(CashierBadgeRegistry.Parse(local.Login))
                .Any(r => r.RevokedAt is not null && string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)))
            check = new CashierBadgeCheck(CashierBadgeStatus.Revoked, check.Record);
        if (check.Status != CashierBadgeStatus.Ok || check.Record is not { } record)
            return Refused(id, new RemovalBadgeResult(RemovalBadgeStatus.BadgeRejected, Badge: check.Status), check.Status.ToString());

        IReadOnlyList<RemovalBadgeStaff> staff;
        try
        {
            staff = await _serverStaff(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Unverifiable(id, ex);
        }
        var person = staff.FirstOrDefault(s => string.Equals(s.Id.Trim(), record.EmployeeId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (person is null || !IsSeniorRole(person.Role))
            return Refused(id, new RemovalBadgeResult(RemovalBadgeStatus.NotSenior), person is null ? "сотрудника нет среди действующих" : "роль без права");

        if (record.RequiresPin)
        {
            var pin = await askPin(record).ConfigureAwait(true);
            if (pin is null)
                return new RemovalBadgeResult(RemovalBadgeStatus.Cancelled);
            if (_throttle.LockedFor(_clock()) is { } pinWait)
                return new RemovalBadgeResult(RemovalBadgeStatus.BadgeRejected, Badge: CashierBadgeStatus.LockedOut, Wait: pinWait);
            if (!CashierBadgeRegistry.VerifyPin(record, pin))
                return Refused(id, new RemovalBadgeResult(RemovalBadgeStatus.WrongPin), "неверный PIN");
        }

        _throttle.RegisterSuccess();
        var name = !string.IsNullOrWhiteSpace(person.Name) ? person.Name!.Trim()
            : !string.IsNullOrWhiteSpace(record.Name) ? record.Name!.Trim()
            : CashierBadgeCode.Mask(record.Id);
        PosLogger.Log($"Удаление из чека подтверждено бейджем старшего (бейдж {CashierBadgeCode.Mask(id)}).", "SECURITY");
        return new RemovalBadgeResult(RemovalBadgeStatus.Approved, name);
    }

    private RemovalBadgeResult Refused(string id, RemovalBadgeResult result, string why)
    {
        _throttle.RegisterFailure(_clock());
        PosLogger.Log($"Подтверждение удаления бейджем отклонено: {why} (бейдж {CashierBadgeCode.Mask(id)}).", "SECURITY");
        return result;
    }

    private static RemovalBadgeResult Unverifiable(string id, Exception ex)
    {
        PosLogger.Log($"Подтверждение удаления бейджем: проверить нельзя ({ex.GetType().Name}) (бейдж {CashierBadgeCode.Mask(id)}).", "SECURITY");
        return new RemovalBadgeResult(RemovalBadgeStatus.Unverifiable);
    }

    /// <summary>Текст отказа кассиру (5 языков); для <see cref="RemovalBadgeStatus.Approved"/> и <see cref="RemovalBadgeStatus.Cancelled"/> — пусто.</summary>
    public static string Message(RemovalBadgeResult result) => result.Status switch
    {
        RemovalBadgeStatus.BadgeRejected => result.Badge switch
        {
            CashierBadgeStatus.LockedOut => CashierBadgeRegistry.WaitText(result.Wait ?? TimeSpan.Zero),
            CashierBadgeStatus.NotBadge or CashierBadgeStatus.Malformed => CashierBadgeRegistry.Message(CashierBadgeStatus.Malformed),
            CashierBadgeStatus.Revoked => Tr.T("Этот QR-бейдж отозван — удаление не подтверждено.", "Бул QR-бейдж жокко чыгарылган — өчүрүү ырасталган жок.",
                "This QR badge is revoked — the removal is not approved.", "Bu QR rozet iptal edilmiş — silme onaylanmadı.", "Bu QR-beydj bekor qilingan — o'chirish tasdiqlanmadi."),
            CashierBadgeStatus.Expired => Tr.T("Срок действия QR-бейджа истёк — удаление не подтверждено.", "QR-бейджтин мөөнөтү бүткөн — өчүрүү ырасталган жок.",
                "The QR badge has expired — the removal is not approved.", "QR rozetin süresi dolmuş — silme onaylanmadı.", "QR-beydj muddati tugagan — o'chirish tasdiqlanmadi."),
            _ => Tr.T("Этот QR не подходит для подтверждения удаления. Нужен бейдж администратора или владельца («QR для подтверждения удалений»).",
                "Бул QR өчүрүүнү ырастоого жарабайт. Администратордун же ээсинин бейджи керек («Өчүрүүнү ырастоо үчүн QR»).",
                "This QR cannot approve a removal. An administrator's or owner's badge is needed (“Removal approval QR”).",
                "Bu QR silmeyi onaylayamaz. Yönetici veya sahip rozeti gerekir («Silme onayı QR'ı»).",
                "Bu QR o'chirishni tasdiqlay olmaydi. Administrator yoki egasining beydji kerak («O'chirishni tasdiqlash QR'i»)."),
        },
        RemovalBadgeStatus.WrongPin => Tr.T("Неверный PIN бейджа — удаление не подтверждено.", "Бейдждин PIN-коду туура эмес — өчүрүү ырасталган жок.",
            "Wrong badge PIN — the removal is not approved.", "Rozet PIN'i yanlış — silme onaylanmadı.", "Beydj PIN-kodi noto'g'ri — o'chirish tasdiqlanmadi."),
        RemovalBadgeStatus.NotSenior => Tr.T("Этот бейдж не даёт права подтверждать удаление: нужен администратор или владелец.",
            "Бул бейдж өчүрүүнү ырастоого укук бербейт: администратор же ээси керек.",
            "This badge cannot approve removals: an administrator or the owner is needed.",
            "Bu rozet silmeyi onaylama yetkisi vermiyor: yönetici veya sahip gerekir.",
            "Bu beydj o'chirishni tasdiqlash huquqini bermaydi: administrator yoki egasi kerak."),
        RemovalBadgeStatus.Unverifiable => Tr.T("Бейдж не проверен: нет ответа сервера NurCRM. Подтвердите прежним способом — кодом.",
            "Бейдж текшерилген жок: NurCRM сервери жооп берген жок. Мурунку ыкма менен — код менен ырастаңыз.",
            "The badge was not checked: the NurCRM server did not answer. Approve the usual way — with the code.",
            "Rozet doğrulanamadı: NurCRM sunucusu yanıt vermedi. Eski yöntemle — kodla onaylayın.",
            "Beydj tekshirilmadi: NurCRM serveri javob bermadi. Odatdagi usulda — kod bilan tasdiqlang."),
        _ => "",
    };

    /// <summary>Оба реестра из свежего общего документа настроек компании. Ответ без «settings» — исключение (проверить нельзя).</summary>
    public static async Task<(string? Login, string? Approval)> FetchRegistriesAsync(NurMarketApiClient api, CancellationToken ct) =>
        ReadRegistries(await api.RequestAsync(HttpMethod.Get, "api/main/app-settings/nurmarket-kassa/", null, null, ct, TimeSpan.FromSeconds(6)).ConfigureAwait(false));

    public static (string? Login, string? Approval) ReadRegistries(JsonElement document)
    {
        if (document.ValueKind != JsonValueKind.Object || !document.TryGetProperty("settings", out var settings) || settings.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("ответ без поля settings");
        string? Read(string key) => !settings.TryGetProperty(key, out var value) ? null : value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Object => value.GetRawText(),
            _ => null,
        };
        return (Read(CashierBadgeRegistry.CloudKey), Read(CloudKey));
    }

    public static async Task<IReadOnlyList<RemovalBadgeStaff>> FetchStaffAsync(NurMarketApiClient api, CancellationToken ct) =>
        ParseStaff(await api.RequestAsync(HttpMethod.Get, "api/users/employees/lite/", null,
            new Dictionary<string, string> { ["page_size"] = "500" }, ct, TimeSpan.FromSeconds(6)).ConfigureAwait(false));

    /// <summary>[{id, name, role}] (или {"results": [...]}). Другой вид ответа — исключение: «никого нет» и «не поняли» различаются.</summary>
    public static IReadOnlyList<RemovalBadgeStaff> ParseStaff(JsonElement data)
    {
        var items = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var results) ? results : data;
        if (items.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("ответ без списка сотрудников");
        static string? Text(JsonElement item, string name) =>
            item.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null } : null;
        return items.EnumerateArray()
            .Where(i => i.ValueKind == JsonValueKind.Object && !(i.TryGetProperty("is_active", out var a) && a.ValueKind == JsonValueKind.False))
            .Select(i => new RemovalBadgeStaff(Text(i, "id") ?? "", Text(i, "name"), Text(i, "role")))
            .Where(s => s.Id.Length > 0)
            .ToList();
    }
}
