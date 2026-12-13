namespace NurMarketKassa.Services;

/// <summary>2026-12-04 (решение владельца, этап 1 плана «касса и программа владельца вместе»): пункт меню кассы «Доп. функции» — калькуляция, табель, акции,
/// заказы с сайта и настройки витрины, «Удалено из чека». Только на «Старте», «Мини» и «Своё» и только владельцу или администратору (по роли из профиля:
/// право «Настройки», выданное сотруднику, этот пункт не открывает). В программе владельца и в автономном режиме пункта нет.</summary>
public static class OwnerExtras
{
    /// <summary>2026-12-11 (решение владельца): пункт меню «Доп. функции» убран — каждая функция стала отдельной плиткой Маркетплейса (MarketplaceToolCards). Меню больше не показывается ни на каком тарифе.</summary>
    public static bool MenuAvailable => false;

    /// <summary>Прежнее правило пункта «Доп. функции» (2026-12-04): «Старт», «Мини», «Своё», вошёл владелец или администратор. Теперь его применяют входы бывших пунктов (перенос данных, плитки Маркетплейса).</summary>
    public static bool PlanAllowsTools =>
        !AppMode.IsOwner && !AppMode.OwnerSectionsInKassa && TariffGate.IsKassaSectionsPlan && EmployeeAccessGate.CurrentUserIsOwnerOrAdmin();

    /// <summary>Витрина подключена (can_view_showcase компании). Пока компания не получена — нет: заказы и настройки сайта без сервера всё равно не работают.</summary>
    public static bool ShowcaseConnected => CompanyInfoService.LastCompany?.CanViewShowcase == true;
}
