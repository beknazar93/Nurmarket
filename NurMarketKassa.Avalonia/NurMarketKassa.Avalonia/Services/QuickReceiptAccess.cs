using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-06 (ревью денег по волне 3, п. 6): права «Быстрой приёмки». Открыть её может тот, кто видит «Склад» (как обычная приёмка товара, PosPermissions.ViewProducts);
// оплата расходом из КАССЫ КОМПАНИИ (construction/cashflows) — только владельцу и администратору (кассир платит из ящика своей смены или записывает долг) и не больше
// остатка этой кассы, когда остаток известен (как «Изъятие» из ящика — CashWithdrawalGuard). Проверка стоит и на экране (понятный отказ до записи), и в сервисе
// проведения (повтор из истории тоже ничего не обходит).

public static class QuickReceiptAccess
{
    /// <summary>Подмена «владелец / админ» в тестах окон; null — настоящая проверка по входу (роль в профиле, программа --owner прав не даёт).</summary>
    public static Func<bool>? OwnerProbe { get; set; }

    /// <summary>Подмена «видит Склад» в тестах окон; null — настоящая проверка PermissionService.</summary>
    public static Func<bool>? OpenProbe { get; set; }

    public static bool IsOwnerOrAdmin => OwnerProbe?.Invoke() ?? (App.AuthApi is { } auth && PermissionService.IsOwnerOrAdmin(auth.UserPayload));

    /// <summary>null — можно открыть «Быструю приёмку»; иначе текст отказа.</summary>
    public static string? OpenRefusal()
    {
        if (OpenProbe is { } probe)
            return probe() ? null : Denied(null);
        try
        {
            var permissions = App.GetRequiredService<IPermissionService>();
            return permissions.HasPermission(PosPermissions.ViewProducts) ? null : Denied(permissions);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Быстрая приёмка: права не проверились ({ex.Message}) — закрыто.", "WARNING");
            return Denied(null);
        }
    }

    private static string Denied(IPermissionService? permissions) => PermissionService.DeniedMessage(permissions, PosPermissions.ViewProducts);

    /// <summary>null — платить расходом из кассы компании можно; иначе текст отказа. <paramref name="balance"/> — остаток кассы, если известен (null — не проверяем).</summary>
    public static string? CompanyCashRefusal(string cashboxName, double paid, double? balance)
    {
        if (!IsOwnerOrAdmin)
            return Tr.T("Платить из кассы компании может владелец или администратор. Заплатите из ящика своей смены или запишите приход в долг.",
                "Компаниянын кассасынан ээси же администратор төлөй алат. Өз сменаңыздын кассасынан төлөңүз же кирүүнү карызга жазыңыз.",
                "Only the owner or an administrator can pay from the company till. Pay from your shift drawer or record the delivery on credit.",
                "Şirket kasasından yalnızca sahip veya yönetici ödeme yapabilir. Vardiya kasanızdan ödeyin veya girişi veresiye kaydedin.",
                "Kompaniya kassasidan faqat egasi yoki administrator to'lay oladi. O'z smenangiz kassasidan to'lang yoki kirimni qarzga yozing.");
        if (balance is { } have && paid > have + 0.005)
        {
            var left = Math.Max(0m, (decimal)have);
            return Tr.T($"В кассе «{cashboxName}» только {MoneyText.Amount(left)} сом — списать {MoneyText.Amount((decimal)paid)} сом нельзя.",
                $"«{cashboxName}» кассасында болгону {MoneyText.Amount(left)} сом бар — {MoneyText.Amount((decimal)paid)} сомду чыгарууга болбойт.",
                $"The “{cashboxName}” till has only {MoneyText.Amount(left)} som — {MoneyText.Amount((decimal)paid)} som cannot be taken out.",
                $"«{cashboxName}» kasasında yalnızca {MoneyText.Amount(left)} som var — {MoneyText.Amount((decimal)paid)} som düşülemez.",
                $"«{cashboxName}» kassasida faqat {MoneyText.Amount(left)} so'm bor — {MoneyText.Amount((decimal)paid)} so'm yechib bo'lmaydi.");
        }
        return null;
    }
}
