namespace NurMarketKassa.Services;

/// <summary>2026-12-19 (решение владельца «меню „Основное“ делай», аудит: в меню программы владельца ~45 пунктов в 9 группах —
/// новичок теряется): режим состава меню программы владельца.
/// • «Основное» — 12 главных пунктов (<see cref="MainKeys"/>) в своих группах + группа «Ещё» со всеми остальными;
/// • «Всё меню» — как было до этой правки.
/// Поиск Ctrl+K, избранное и права/тариф/«Разделы меню» одинаковы в обоих режимах: пункты «Ещё» — обычные пункты меню, просто в
/// отдельной группе. Личная настройка этого ПК (UserPreferences.OwnerMenuMode: "basic" / "full"; в облако не уходит).
/// Умолчание (правило владельца «обновление не трогает настройки клиентов»): настройки ещё нет — новая установка (файла
/// настроек до запуска не было) получает «Основное», работающий клиент (файл был — обновление) остаётся на «Всём меню»;
/// решение один раз записывается в настройки, чтобы дальнейшая работа не меняла его.</summary>
public static class OwnerMenuMode
{
    public const string Basic = "basic";
    public const string Full = "full";

    /// <summary>Ключ группы «Ещё» в меню программы владельца.</summary>
    public const string MoreGroupKey = "more";

    /// <summary>12 главных пунктов «Основного»: сводка, оплата тарифа, Нур Советник, склад, закупки, продажи и финансы (в нём и смены),
    /// долги клиентов, аналитика (отчёты), клиенты, зарплата (сотрудники), Маркетплейс, настройки. «Выйти на рабочий стол» — всегда
    /// на виду (<see cref="AlwaysShownKeys"/>), в двенадцать не входит.</summary>
    public static readonly IReadOnlyList<string> MainKeys = new[]
    {
        "overview", "subscription", "aiadvisor", "warehouse", "purchases", "salesfinance", "debts", "analytics", "clients",
        "salary", "marketplace", "settings",
    };

    /// <summary>Пункты, которые есть в меню в любом режиме, но в список «Основного» не считаются: «Выйти» и разделы, которые владелец сам подключил
    /// в Маркетплейсе («Отчёт по ТМЗ», «Контроль кассы» — пункт виден, только пока модуль подключён). Подключённое намеренно не прячем в «Ещё» —
    /// остаётся в своей группе «Отчёты» (2026-12-19, тест StockTurnoverInstallUiTests).</summary>
    private static readonly string[] AlwaysShownKeys = { "exit", "stockturnover", "cashcontrol" };

    private static readonly HashSet<string> MainSet = new(MainKeys.Concat(AlwaysShownKeys), StringComparer.OrdinalIgnoreCase);

    /// <summary>Пункт остаётся на своём месте в режиме «Основное» (иначе уходит в «Ещё»).</summary>
    public static bool IsMainKey(string key) => MainSet.Contains(key);

    /// <summary>Чистое правило: какой режим действует. <paramref name="saved"/> — сохранённое значение; без него: файла настроек до запуска
    /// не было (<paramref name="freshInstall"/>) и он не «не прочитан» (<paramref name="settingsUnread"/>) — «Основное»,
    /// иначе — «Всё меню» (работающий клиент ничего не теряет).</summary>
    public static bool ResolveBasic(string? saved, bool freshInstall, bool settingsUnread)
    {
        if (string.Equals(saved, Basic, StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(saved, Full, StringComparison.OrdinalIgnoreCase))
            return false;
        return freshInstall && !settingsUnread;
    }

    /// <summary>Сейчас действует «Основное». Первое обращение без сохранённого решения записывает его в настройки.</summary>
    public static bool IsBasic
    {
        get
        {
            var prefs = UserPreferences.Instance;
            var basic = ResolveBasic(prefs.OwnerMenuMode, !UserPreferences.SettingsFileExistedAtLoad, UserPreferences.SettingsReadFailedAtLoad);
            // Файл настроек не прочитан — ничего не пишем (сохранение его затёрло бы), режим считается «Всё меню».
            if (string.IsNullOrEmpty(prefs.OwnerMenuMode) && !UserPreferences.SettingsReadFailedAtLoad)
            {
                prefs.OwnerMenuMode = basic ? Basic : Full;
                prefs.SaveToDisk();
                PosLogger.Log($"Меню владельца: режим по умолчанию — {(basic ? "«Основное»" : "«Всё меню»")} ({(UserPreferences.SettingsFileExistedAtLoad ? "настройки уже были" : "новая установка")}).", "UI");
            }
            return basic;
        }
    }

    /// <summary>Выбор владельца (Настройки → Экран → «Разделы меню»). Меню пересобирается сразу.</summary>
    public static void Set(bool basic)
    {
        var prefs = UserPreferences.Instance;
        var value = basic ? Basic : Full;
        if (string.Equals(prefs.OwnerMenuMode, value, StringComparison.OrdinalIgnoreCase))
            return;
        prefs.OwnerMenuMode = value;
        prefs.SaveToDisk();
        PosLogger.Log($"Меню владельца: выбран режим {(basic ? "«Основное»" : "«Всё меню»")}.", "UI");
        SectionVisibility.RaiseChanged();
    }

    /// <summary>Подпись группы «Ещё».</summary>
    public static string MoreTitle => Tr.T("Ещё", "Дагы", "More", "Daha fazla", "Yana");
}
