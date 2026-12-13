using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Billing;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

// 2026-12-13 (ответ Умара 13.12: оплата платного модуля по ELQR, «Старт» и «Своё»): «Оплатить и подключить» ведёт в окно оплаты модуля (SubscriptionWindow в режиме модуля): расчёт сервера → QR → «Оплачено, модуль подключён».
// Часть класса MarketplaceView. Доступно владельцу и администратору при признаке billing_elqr и config.available; иначе (и на старом сервере: 400/404 на расчёте) — прежний путь через поддержку.
public partial class MarketplaceView
{
    /// <summary>Можно ли вести оплату модуля по QR в программе: признак billing_elqr, владелец или администратор, не автономный режим. Стенд проверок подменяет.</summary>
    public static Func<bool> ModulePayAvailable = SubscriptionWindow.CanOffer;

    /// <summary>Открывает окно оплаты модуля и ждёт его закрытия. Стенд проверок подменяет (без окон и сервера).</summary>
    public static Func<Window?, ModulePayRequest, Task<ModulePayOutcome>> ModulePayRunner = RunModulePayWindowAsync;

    /// <summary>Окно подписки (когда подписка не действует и модуль сначала требует её оплаты). Стенд подменяет.</summary>
    public static Action<Window?> OpenSubscriptionWindow = owner => SubscriptionWindow.ShowOrActivate(owner);

    private static async Task<ModulePayOutcome> RunModulePayWindowAsync(Window? owner, ModulePayRequest request)
    {
        var window = new SubscriptionWindow(App.GetRequiredService<BillingApi>(), true, request);
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        if (owner is not null)
            _ = window.ShowDialog(owner);
        else
            window.Show();
        await closed.Task.ConfigureAwait(true);
        return window.ModuleOutcome;
    }

    /// <summary>Оплата модуля по QR. true — дело сделано здесь (оплачено, открыто окно подписки, модуль уже включён, подключён обычным запросом, окно закрыли) и прежний путь не нужен;
    /// false — оплата в программе недоступна (не владелец, нет признака, оплата не подключена, старый сервер): продолжить прежним путём через поддержку.</summary>
    private async Task<bool> PayModuleOnlineAsync(Window? owner, string id, string name)
    {
        if (!ModulePayAvailable())
            return false;
        var outcome = await ModulePayRunner(owner, new ModulePayRequest(new[] { id }, name)).ConfigureAwait(true);
        switch (outcome)
        {
            case ModulePayOutcome.Fallback:
                return false;
            case ModulePayOutcome.Paid:
                await RefreshModulesAfterPayAsync().ConfigureAwait(true);
                return true;
            case ModulePayOutcome.SubscriptionNeeded:
                OpenSubscriptionWindow(owner);
                return true;
            case ModulePayOutcome.AlreadyActive:
                await RefreshModulesAfterPayAsync().ConfigureAwait(true);
                AddonRequestAlert(owner, name, BillingApi.ModuleAlreadyActiveText(), PosAlertKind.Info);
                return true;
            case ModulePayOutcome.NoPaymentNeeded:
            {
                // «Стандарт»: оплата не нужна — подключаем обычным запросом
                var result = await CompanyModules.EnableAsync(id).ConfigureAwait(true);
                if (result.Status != ModuleChangeStatus.Ok)
                    ShowModuleFailure(owner, name, result, PosAlertKind.Error);
                await RefreshModulesAfterPayAsync().ConfigureAwait(true);
                return true;
            }
            default:
                return true;
        }
    }

    /// <summary>Модули компании и платные функции перечитываются, меню и витрина пересобираются — функция открывается без перезапуска.</summary>
    private static async Task RefreshModulesAfterPayAsync()
    {
        await CompanyModules.RefreshAsync(force: true).ConfigureAwait(true);
        await FuncModules.RefreshAsync(force: true).ConfigureAwait(true);
        TariffGate.RaisePacksChanged();
    }
}
