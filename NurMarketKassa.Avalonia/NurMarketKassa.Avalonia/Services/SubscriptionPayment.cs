using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Billing;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-17 (жалоба владельца: «чтобы оплатить, клиент идёт в Настройки → Аккаунт — слишком долго»): единая точка «оплатить тариф» для кассы и программы владельца.
/// Пункт меню «Оплата тарифа» и нажатие на любое сообщение о сроке/окончании подписки (плашка «Требует внимания», окно «Скоро истекает подписка», отсчёт в шапке кассы, окно «Тариф»)
/// ведут сюда: владелец/админ — сразу окно оплаты (SubscriptionWindow; если онлайн-оплаты на сервере нет, окно само показывает тариф, срок и как оплатить), кассир без прав —
/// подсказка «Попросите владельца оплатить тариф». Роль и автономный режим читаются через <see cref="RoleProvider"/> (в тестах подменяется).</summary>
public static class SubscriptionPayment
{
    /// <summary>(автономный режим, владелец/админ). Ошибка чтения — «нет прав» (кассиру не показываем лишнего).</summary>
    public static Func<(bool Autonomous, bool OwnerOrAdmin)> RoleProvider = ReadRole;

    /// <summary>Открыть окно оплаты (в тестах — счётчик вместо окна).</summary>
    public static Action<Window?> OpenPaymentWindow = owner => SubscriptionWindow.ShowOrActivate(owner);

    /// <summary>Подсказка кассиру без прав (в тестах — запись текста).</summary>
    public static Action<Window?, string> ShowAskOwner = (owner, text) => PosAlertDialog.Show(owner, BillingAccess.PayEntryTitle(), text, PosAlertKind.Info);

    private static (bool, bool) ReadRole()
    {
        try
        {
            if (App.GetRequiredService<NurMarketKassa.Core.Contracts.IAutonomousAuthService>().IsCurrentSessionAutonomous)
                return (true, false);
            return (false, SubscriptionWindow.IsOwnerOrAdmin());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (false, false);
        }
    }

    /// <summary>Показывать ли пункт «Оплата тарифа» в меню: владелец/админ, не автономный режим.</summary>
    public static bool CanShowEntry()
    {
        var (autonomous, owner) = RoleProvider();
        return BillingAccess.ShouldShowPayEntry(autonomous, owner);
    }

    /// <summary>Что сделает нажатие на сообщение о сроке подписки.</summary>
    public static SubscriptionPayRoute Route()
    {
        var (autonomous, owner) = RoleProvider();
        return BillingAccess.ClickRoute(autonomous, owner);
    }

    /// <summary>Нажатие на сообщение/пункт: владельцу — оплата, кассиру — «Попросите владельца оплатить тариф».</summary>
    public static void Open(Window? owner)
    {
        try
        {
            switch (Route())
            {
                case SubscriptionPayRoute.OpenPayment:
                    OpenPaymentWindow(owner);
                    break;
                case SubscriptionPayRoute.AskOwner:
                    ShowAskOwner(owner, BillingAccess.AskOwnerText());
                    break;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Оплата тарифа не открылась: {ex.GetType().Name}: {ex.Message}", "WARNING");
        }
    }
}
