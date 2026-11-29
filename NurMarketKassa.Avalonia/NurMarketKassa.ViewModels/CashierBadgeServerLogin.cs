using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.ViewModels;

/// <summary>2026-11-28 (вход по QR-бейджу на сервере, ответ Умара 28.11): цепочка серверного входа по коду бейджа — без окон (окна приходят делегатами; их рисует хост: экран входа, «Смена кассира», скан на открытой кассе).
/// POST auth/badge/ → нужен PIN (<c>badge_pin_required</c>, имя сотрудника от сервера) — спросить и повторить → слот устройства занят (409) — спросить «Войти и отключить другую» и повторить с replace_device.
/// Сервер не обслужил вход (404 на адресе, нет связи, 5xx) — результат null: вызывающий входит прежней локальной схемой (<see cref="CashierBadgeLogin"/>). Код бейджа в журнал и в тексты не попадает.</summary>
public static class CashierBadgeServerLogin
{
    /// <summary>Сколько раз за один скан спрашиваем PIN (неверные PIN сервер считает сам и делает паузу).</summary>
    public const int MaxPinAsks = 2;

    /// <param name="askPin">Окно PIN: имя сотрудника (от сервера) → введённый PIN; null или пусто — окно закрыто.</param>
    /// <param name="askReplace">Окно «Войти и отключить другую»: true — согласие.</param>
    /// <param name="localRegistryKnowsBadge">2026-11-28: при badge_invalid — есть ли этот бейдж в локальном реестре кассы (тогда результат null — вход прежней локальной схемой). Не задано — отказ сервера как есть.</param>
    /// <returns>null — сервер вход не обслужил, действует локальная схема; иначе итог (успех или отказ с готовым текстом).</returns>
    public static async Task<AuthenticationResult?> RunAsync(IOnlineOfflineAuthenticationService auth, string code, bool rememberMe,
        Func<string?, Task<string?>> askPin, Func<DeviceSlotInfo?, Task<bool>> askReplace, CancellationToken ct = default, Func<bool>? localRegistryKnowsBadge = null)
    {
        string? pin = null;
        var replace = false;
        var pinAsks = 0;
        AuthenticationResult? last = null;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var result = last = await auth.LoginByBadgeAsync(code, pin, rememberMe, ct, replace).ConfigureAwait(true);
            if (result.IsSuccess)
                return result;

            if (result.Failure == AuthenticationFailure.DeviceSlotTaken && !replace)
            {
                if (!await askReplace(result.DeviceSlot).ConfigureAwait(true))
                    return AuthenticationResult.Failed(AuthenticationFailure.DeviceSlotTaken, DeviceSlotPrompt.DeclinedMessage);
                replace = true;
                continue;
            }

            if (result.BadgeError is { Code: BadgeLoginError.PinRequired } need && pinAsks < MaxPinAsks)
            {
                pinAsks++;
                var typed = await askPin(need.EmployeeName).ConfigureAwait(true);
                if (string.IsNullOrEmpty(typed))
                    return AuthenticationResult.BadgeFailed(AuthenticationFailure.InvalidCredentials, need, CashierBadgeServer.Message(need)); // окно PIN закрыто — «Введите PIN, <имя>»
                pin = typed;
                continue;
            }

            // 2026-11-28 (правило владельца «не менять настройки и сохранение у клиентов при обновлении»): сервер не знает код (badge_invalid), но бейдж выпущен прежней локальной схемой
            // и лежит в реестре этой кассы (CashierBadgesJson) — пробуем локальную схему, а не показываем ошибку. Код у серверного и локального бейджа разный, так что чужой серверный бейдж это не открывает.
            if (result.BadgeError is { Code: "badge_invalid" } && localRegistryKnowsBadge?.Invoke() == true)
            {
                PosLogger.Log("Вход по бейджу: сервер бейдж не знает, но он есть в списке этой кассы — прежняя локальная схема.", "AUTH");
                return null;
            }

            // Сервер вход не обслужил (404 на адресе, нет связи, 5xx) — прежняя локальная схема. Остальное (в том числе feature_off при признаках «включено»: подписка или пробный срок кончились) — отказ с текстом.
            return result.BadgeError is { UseLocalScheme: true } ? null : result;
        }
        return last;
    }
}
