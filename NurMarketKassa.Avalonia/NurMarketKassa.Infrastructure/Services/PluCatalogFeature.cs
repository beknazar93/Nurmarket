namespace NurMarketKassa.Services;

/// <summary>
/// 2026-11-28 (просьба владельца: «доп. функция в Маркетплейс — в каталоге с весовыми товарами отображать PLU»; кассир не знает PLU и название весового товара):
/// модуль «PLU весовых товаров в каталоге» (<see cref="ModuleIds.PluCatalog"/>). Бесплатный, по умолчанию ВЫКЛЮЧЕН; сервер такого модуля пока не знает —
/// включает и выключает владелец в Маркетплейсе (UserPreferences.PluCatalogEnabled). Когда сервер заведёт модуль, решать станет он (CompanyModules.IsOn).
/// Включён — в каталоге кассы у весового товара с PLU виден бейдж «PLU 12», а число в поиске, равное PLU весового товара, ставит его первым (PluCatalogRules).
/// Выключен — каталог, поиск и вёрстка ровно такие же, как раньше.
/// </summary>
public static class PluCatalogFeature
{
    public static bool IsAvailable => CompanyModules.IsOn(ModuleIds.PluCatalog, false, UserPreferences.Instance.PluCatalogEnabled);
}
