namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-07 (владелец: «в маркетплейс верни отображение наверху суммы кассы»): «Сумма кассы наверху» (<see cref="ModuleIds.HeaderCash"/>).
/// 29.11 строку «Касса: N сом» убрали из окна кассира; теперь она возвращается только тем, кто сам включит функцию в Маркетплейсе.
/// Бесплатно, по умолчанию ВЫКЛЮЧЕНО, действует на этой кассе (UserPreferences.HeaderCashEnabled). Когда сервер заведёт модуль, решать станет он.
/// </summary>
public static class HeaderCashFeature
{
    public static bool IsAvailable => CompanyModules.IsOn(ModuleIds.HeaderCash, false, UserPreferences.Instance.HeaderCashEnabled);
}
