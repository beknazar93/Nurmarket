namespace NurMarketKassa.Core.Contracts;

/// <summary>
/// Persisted authentication state. Deliberately contains no password field.
/// All timestamps are UTC to avoid daylight-saving and time-zone errors.
/// </summary>
public sealed class UserSession
{
    public string AccessToken { get; init; } = "";
    public string RefreshToken { get; init; } = "";
    public DateTimeOffset ExpiresAt { get; init; }
    public string UserId { get; init; } = "";
    public string Login { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Role { get; init; } = "";
    public string? BranchId { get; init; }
    public IReadOnlyList<string> Permissions { get; init; } = [];

    /// <summary>2026-09-09: когда сессия последний раз подтверждалась реальным успешным
    /// онлайн-обращением к серверу (не просто "токен ещё не истёк по времени" — ExpiresAt
    /// выше это уже покрывает). Null у сессий, сохранённых до этого поля — трактуется как
    /// "не проверяем" (см. OnlineOfflineAuthenticationService.IsWithinOfflineGracePeriod), чтобы
    /// обновление кассы не обрывало уже идущую офлайн-работу задним числом.</summary>
    public DateTimeOffset? LastOnlineContactAt { get; init; }

    /// <summary>2026-11-06: когда вошли ПО ПАРОЛЮ (refresh-токен сервера живёт 7 суток от этого входа и не продлевается).
    /// Нужен, если refresh-токен не JWT или без срока: касса предупреждает «Вход истекает через N ч» (RefreshExpiryWatcher).
    /// Null у файлов, сохранённых до этого поля — «неизвестно»; читаются как раньше.</summary>
    public DateTimeOffset? PasswordLoginAt { get; init; }
}

public interface IAuthSessionManager
{
    Task SaveSessionAsync(UserSession session);
    Task<UserSession?> LoadSessionAsync();
    Task ClearSessionAsync(CancellationToken cancellationToken = default);
}

public enum AuthenticationMode
{
    Online,
    Offline,
}

public enum AuthenticationFailure
{
    None,
    InvalidCredentials,
    SessionExpired,
    NetworkUnavailable,
    ServerError,
    /// <summary>2026-11-13: сервер ответил 409 device_slot_taken — на этом логине уже работает другая касса такого же типа (см. <see cref="AuthenticationResult.DeviceSlot"/>).</summary>
    DeviceSlotTaken,
}

/// <summary>2026-11-13 (ответ Умара, п. 5): что сервер сообщил про занявшее слот устройство (409 device_slot_taken). Все поля необязательные: сервер мог ничего не прислать.</summary>
public sealed record DeviceSlotInfo(string? Slot, string? DeviceName, string? Platform, string? LastSeenAt);

/// <summary>2026-11-28 (вход по QR-бейджу в бою, ответ Умара 28.11): ошибка POST api/users/auth/badge/. <see cref="Code"/> — поле code тела ответа (badge_invalid, badge_revoked, badge_expired,
/// badge_pin_required, badge_pin_invalid, badge_pin_not_set, badge_device_denied, pos_denied, feature_off, company_blocked, badge_throttled) либо наш признак «серверной схемы нет»
/// (<see cref="NotSupported"/> — 404 на адресе; <see cref="ServerUnavailable"/> — сеть/5xx): тогда касса входит прежней локальной схемой. Код самого бейджа здесь никогда не хранится.</summary>
public sealed record BadgeLoginError(string Code, string? EmployeeName = null, int? AttemptsLeft = null, int? RetryAfterSeconds = null, string? Addon = null)
{
    public const string NotSupported = "not_supported";
    public const string ServerUnavailable = "server_unavailable";
    public const string PinRequired = "badge_pin_required";
    public const string FeatureOff = "feature_off";

    /// <summary>Сервер этот вход не обслужил (нет адреса / нет связи): действует локальная схема кассы.</summary>
    public bool UseLocalScheme => Code is NotSupported or ServerUnavailable;
}

public sealed class AuthenticationResult
{
    public bool IsSuccess { get; init; }
    public AuthenticationMode Mode { get; init; }
    public AuthenticationFailure Failure { get; init; }
    public UserSession? Session { get; init; }
    public string? ErrorMessage { get; init; }

    /// <summary>2026-10-04: сервер не ответил на вход по паролю, а на этом ПК есть сохранённый вход
    /// этим логином — окно входа может предложить «Войти автономно»
    /// (<see cref="IOnlineOfflineAuthenticationService.ContinueOfflineAsync"/>).</summary>
    public bool CanContinueOffline { get; init; }

    /// <summary>2026-11-13: заполнено при <see cref="AuthenticationFailure.DeviceSlotTaken"/> — окно входа спрашивает «Войти здесь и отключить ту?».</summary>
    public DeviceSlotInfo? DeviceSlot { get; init; }

    /// <summary>2026-11-28: причина отказа серверного входа по QR-бейджу (<see cref="IOnlineOfflineAuthenticationService.LoginByBadgeAsync"/>); у остальных входов null.</summary>
    public BadgeLoginError? BadgeError { get; init; }

    public static AuthenticationResult BadgeFailed(AuthenticationFailure failure, BadgeLoginError error, string message) =>
        new() { Failure = failure, BadgeError = error, ErrorMessage = message };

    public static AuthenticationResult Success(UserSession session, AuthenticationMode mode) =>
        new() { IsSuccess = true, Session = session, Mode = mode };

    public static AuthenticationResult Failed(AuthenticationFailure failure, string message) =>
        new() { Failure = failure, ErrorMessage = message };
}

/// <summary>Application-level online/offline authentication workflow.</summary>
public interface IOnlineOfflineAuthenticationService
{
    Task<AuthenticationResult> LoginAsync(
        string username,
        string password,
        bool rememberMe,
        CancellationToken cancellationToken = default,
        bool replaceDevice = false); // 2026-11-13: повтор входа после «Войти и отключить другую» (replace_device в теле входа)

    Task<AuthenticationResult> AutoLoginAsync(CancellationToken cancellationToken = default);

    /// <summary>2026-12-10 (Android, Sunmi T2 Mini «без тормозов»): быстрый автовход — при сохранённой сессии, которой можно доверять по сроку (токен доступа жив
    /// или есть живой refresh, не больше 60 часов без связи), возвращает её СРАЗУ, не дожидаясь ответа сервера (раньше до 3 с таймаута на заставке), а проверку сервером
    /// (обновление токена, профиль, права) ведёт в фоне; отказ сервера — обычный путь «Сессия истекла. Войдите снова», нет ответа — авария сервера как раньше.
    /// По умолчанию (нет сохранённой сессии, заглушки тестов) — обычный <see cref="AutoLoginAsync"/>.</summary>
    Task<AuthenticationResult> AutoLoginFastAsync(CancellationToken cancellationToken = default) => AutoLoginAsync(cancellationToken);

    Task LogoutAsync(CancellationToken cancellationToken = default);

    /// <summary>2026-10-04: вход автономно по сохранённой сессии этого логина, когда сервер не
    /// ответил на вход по паролю (см. <see cref="AuthenticationResult.CanContinueOffline"/>).</summary>
    Task<AuthenticationResult> ContinueOfflineAsync(string username, CancellationToken cancellationToken = default);

    /// <summary>2026-11-28: серверный вход по QR-бейджу (POST api/users/auth/badge/): <paramref name="code"/> — код бейджа «NMBADGE:v1:…» (в журнал не пишется), <paramref name="pin"/> — PIN или null.
    /// Успех оформляется как вход по паролю. По умолчанию (заглушки тестов) — «сервер не поддерживает», то есть локальная схема.</summary>
    Task<AuthenticationResult> LoginByBadgeAsync(string code, string? pin, bool rememberMe, CancellationToken cancellationToken = default, bool replaceDevice = false) =>
        Task.FromResult(AuthenticationResult.BadgeFailed(AuthenticationFailure.ServerError, new BadgeLoginError(BadgeLoginError.NotSupported), ""));
}
