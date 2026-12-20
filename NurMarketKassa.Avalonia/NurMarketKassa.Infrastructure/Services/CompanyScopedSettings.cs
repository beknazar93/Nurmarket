using System.Reflection;

namespace NurMarketKassa.Services;

/// <summary>2026-10-29, владелец: «при смене аккаунта всё должно смениться, ничего не должно остаться от старого».
/// Настройки кассы (user-settings.json) раньше переживали смену компании целиком: ключи ИИ, платные разблокировки, купленные
/// темы и пакеты, мастер-доступ, бот, принтеры и вид. Новая компания получала всё это чужое. Теперь при смене компании
/// (AccountDataIsolation.SwitchTo) все настройки, кроме перечисленных ниже, сбрасываются к значениям нового экземпляра;
/// настоящие значения нового аккаунта потом приходят из облака (SettingsCloudSync) и от сервера (компания, тариф).
/// Ничего не откладывается «на потом»: при возврате в прежнюю компанию её настройки тоже берутся с сервера.</summary>
public static class CompanyScopedSettings
{
    /// <summary>Что НЕ сбрасывается: вход только что вошедшего пользователя (иначе потеряем его сразу после входа), ключ
    /// набора данных, сведения о самой программе/обновлении и режим окна (свойства экрана, а не компании) и язык
    /// интерфейса (до загрузки облачных настроек экран входа не должен «прыгать» на русский).</summary>
    private static readonly HashSet<string> Keep = new(StringComparer.Ordinal)
    {
        "LastLoginEmail", "LastLoginPassword", "LastCatalogUserKey", "LastDataAccountKey", "LastOnlineContactAtUtc", "LastServerTimeUtc" /* 2026-12-19: время сервера — свойство этого ПК (защита от перевода часов) */,
        "LastUpdateCheckUtc", "AppliedPublishDefaultsVersion", "LastSeenAppVersion", "UpdateTesterCode", "LanDeviceId",
        "Autostart", "Fullscreen", "TrueFullscreen", "LowPerformanceMode", "UiScalePercent", "CompactLayoutMode",
        "TouchQuestionState", // 2026-12-02: ответ на «Это сенсорный экран?» — свойство этого ПК
        "TouchMode", // 2026-11-29: «Сенсорный режим» — свойство этого экрана/ПК, а не компании
        "Language", "PostgreSqlConnectionStringEncrypted",
        "ModalBackgroundBlur", "WindowsRenderMode", "WeakPcHintShown", // 2026-11-11: размытие под модалками и режим отрисовки — свойства этого ПК
        "MarketplaceWebUrl", "AutoInstallPurchasedThemes", "AutoUpdateEnabled" /* 2026-12-16: настройка этого ПК */, // 2026-11-06: настройки этого компьютера (адрес Маркетплейса на сайте, автоустановка купленных тем)
        "AutonomousModeActivated", "AutonomousModeActivationKey", "AutonomousAutoResume", "PreserveCatalogOnNextAutonomousLogin",
        // 2026-11-11: вычисляемое свойство (правила весовых штрихкодов для облака) — сами поля правил сбрасываются по одному, как остальные правила магазина.
        "ScaleBarcodeRulesShared",
    };

    /// <summary>Сбрасывает настройки в <paramref name="target"/> (в программе — <see cref="UserPreferences.Instance"/>) и возвращает
    /// число изменённых свойств. Файл не пишется — это делает вызывающий (SaveToDisk).</summary>
    public static int ResetForAccountSwitch(UserPreferences target)
    {
        var fresh = new UserPreferences();
        var changed = 0;
        // 2026-12-03: сбрасываем и сравниваем только «ключи» — иначе открытое тарифом «Стандарт» или сервером записалось бы новой компании как купленное.
        using var rawView = ServerAddons.RawView();
        foreach (var p in typeof(UserPreferences).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || !p.CanWrite || p.GetIndexParameters().Length > 0 || Keep.Contains(p.Name))
                continue;
            try
            {
                var before = System.Text.Json.JsonSerializer.Serialize(p.GetValue(target), p.PropertyType);
                var after = p.GetValue(fresh);
                if (before == System.Text.Json.JsonSerializer.Serialize(after, p.PropertyType))
                    continue;
                p.SetValue(target, after);
                changed++;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Смена аккаунта: настройка «{p.Name}» не сброшена ({ex.Message}).", "WARNING");
            }
        }
        return changed;
    }
}
