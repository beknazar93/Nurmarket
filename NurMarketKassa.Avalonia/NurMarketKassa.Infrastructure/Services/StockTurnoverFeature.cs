namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-18 (владелец: «Отчёт по ТМЗ» в «Отчётах» программы владельца — только если установил из Маркетплейса): установка бесплатной функции «Отчёт по ТМЗ» (оборотная ведомость).
/// Без сервера: просто признак на этом ПК (<see cref="UserPreferences.StockTurnoverInstalled"/>), по умолчанию НЕ установлена. Установлена — в меню «Отчёты» появляется пункт «Отчёт по ТМЗ»;
/// удалили — пункт пропадает. Меню пересобирается само (<see cref="TariffGate.PacksChanged"/>), без перезапуска.
/// </summary>
public static class StockTurnoverFeature
{
    /// <summary>Код пункта меню программы владельца (ключ SectionVisibility, избранное, Ctrl+K).</summary>
    public const string NavKey = "stockturnover";

    public static bool IsInstalled => UserPreferences.Instance.StockTurnoverInstalled;

    /// <summary>Установить или удалить; меню программы владельца перечитывается сразу.</summary>
    public static void SetInstalled(bool installed)
    {
        var prefs = UserPreferences.Instance;
        if (prefs.StockTurnoverInstalled == installed)
            return;
        prefs.StockTurnoverInstalled = installed;
        prefs.SaveToDisk();
        PosLogger.Log($"Маркетплейс: «Отчёт по ТМЗ» {(installed ? "установлен" : "удалён")}.", "UI");
        TariffGate.RaisePacksChanged();
    }
}
