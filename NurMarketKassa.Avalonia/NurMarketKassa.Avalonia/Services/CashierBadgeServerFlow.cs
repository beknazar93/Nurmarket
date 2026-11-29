using System.Threading.Tasks;
using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-11-28 (вход по QR-бейджу на сервере, ответ Умара 28.11): окна для серверного входа по скану бейджа — одна точка для экрана входа, «Смены кассира» и скана на открытой кассе.
/// Сама цепочка (PIN, слот устройства, откат на локальную схему) — <see cref="CashierBadgeServerLogin"/>. null — серверной схемы нет или сервер не обслужил вход: входить по-старому (<see cref="CashierBadgeLogin"/>).</summary>
internal static class CashierBadgeServerFlow
{
    public static async Task<AuthenticationResult?> TryAsync(Window? owner, string raw, bool rememberMe)
    {
        if (!CashierBadgeServer.LoginActive)
            return null;
        var code = CashierBadgeServer.NormalizeCode(raw);
        if (code is null)
            return null; // обрезан или не бейдж — разбирает локальная схема (понятное сообщение «не прочитан целиком»)
        var auth = App.GetRequiredService<IOnlineOfflineAuthenticationService>();
        return await CashierBadgeServerLogin.RunAsync(auth, code, rememberMe,
            askPin: name => CashierBadgePinWindow.AskAsync(owner!, name),
            askReplace: info => PosConfirmDialog.ShowModalAsync(owner, DeviceSlotPrompt.Title, DeviceSlotPrompt.Message(info),
                DeviceSlotPrompt.ConfirmText, DeviceSlotPrompt.CancelText, PosConfirmAccent.Danger, enterCancels: true),
            ct: default,
            // 2026-11-28: бейдж прежней (локальной) схемы, который сервер не знает, — вход по локальному реестру кассы, а не ошибка.
            localRegistryKnowsBadge: () => CashierBadgeServer.LocalRegistryKnows(code, UserPreferences.Instance.CashierBadgesJson, DateTimeOffset.UtcNow)).ConfigureAwait(true);
    }
}
