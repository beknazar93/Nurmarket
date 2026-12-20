namespace NurMarketKassa.Services;

/// <summary>
/// Офлайн-проверка серийных номеров для платных доп. функций (темы, голосовое управление,
/// аналитика склада, редактор ценников, табель, лояльность, языковой пакет) — нет сервера
/// лицензий, ключи проверяются локально.
///
/// 2026-09-07: два разных вида ключей.
/// - Тестовый мастер-ключ (в коде только отпечаток <see cref="MasterTestSerialSha256"/>) — один на всё, даёт доступ
///   ровно на <see cref="AccessDuration"/> (15 минут) с момента активации; по истечении фича, открытая
///   ИМЕННО им, автоматически закрывается обратно (см. <see cref="ActivateMasterAccessFor"/>/<see cref="ExpireIfDue"/>).
///   2026-12-19: принимается только в отладочной сборке и у тестировщиков (<see cref="UpdateChannel.IsTester"/>), и
///   только один раз за запуск программы (<see cref="IsMasterSerial(string?)"/>).
/// - Постоянные ключи (<see cref="IsPermanentSerial"/>) — по одному на фичу, разблокируют её
///   навсегда, как настоящая покупка. Список ключей и что каждый открывает — см.
///   docs/paid-serial-keys.md (не для показа покупателю в интерфейсе, только для владельца).
/// </summary>
public static class LicenseKeys
{
    /// <summary>2026-12-19: репозиторий публичный — мастер-ключ в коде только отпечатком SHA-256 (ключ заглавными, без краёв);
    /// настоящий — в docs/paid-serial-keys.md (в git не попадает). Прежний открытый ключ перевыпущен.</summary>
    private const string MasterTestSerialSha256 = "1c22a20e0f8eecac3a575c55e36b232164f02898a3eceedb80d9a640290116fe";

    private static readonly TimeSpan AccessDuration = TimeSpan.FromMinutes(15);

    /// <summary>2026-10-05: репозиторий на GitHub открытый — ключи новых пакетов «Стандарта» для «Старта» (TariffGate.Packs)
    /// в коде только отпечатком SHA-256 (ключ без пробелов, заглавными); сами ключи — в docs/paid-serial-keys.md.</summary>
    // 2026-10-31: владелец потерял список — ключи перевыпущены (старые семь ключей не работают); сами ключи — в docs/paid-serial-keys.md (в git не попадает).
    private static readonly Dictionary<string, string> PermanentSerialHashes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ai"] = "e954bc4acac0d62b6d9714d1354fc01144d6de588001bd3cd00d523d097f900f",
        ["clients"] = "b753b7dc4e401c15fd5c4d9e71fa3f2cb41d9f34d3a562d80a8d8230c26e92ef",
        ["salesanalytics"] = "a3541614d417f8b3f63f8ea3b67787b8afc65b6fff4d81290d5b930d888c50df",
        ["restock"] = "6344bdf2afb966c28905283f58b87729f798b2894b59f01815ff40e63affd83e",
        ["salary"] = "714dd3b9c9878b86e3a7bd35039588d4623531a6b26c02cf4962ab6cf46cea77",
        ["debts"] = "76e282a5a257873cb37d6a86ab6cc00272c7cdbe169588380158d23dfd211bf4",
        ["service"] = "5e0b83bb6e6e7c3ffc0107759382826fa47a765d8f74a484a8f719a554af4dca",
        // 2026-11-13: «Ремонт и сервис» и «Trade-in / скупка» (Маркетплейс) — ключи только отпечатками, сами ключи — в docs/paid-serial-keys.md.
        ["repair"] = "6db39b153927d6ae2eb4398edc5df035c80f2782d435d60671c3c0f734e8ece5",
        ["trade_in"] = "00bb6b6305fbbe725ce54262407eacee71297b3141b1a30cff4ab8483e1c4c4f",
        // 2026-12-19: 12 постоянных ключей (лояльность … выгрузка) лежали в коде открытым текстом, а репозиторий публичный —
        // перевыпущены (новые случайные ключи по 16 знаков), в коде только отпечатки; ключи — в docs/paid-serial-keys.md (раздел «Перевыпуск 19.12.2026»).
        // Старые ключи в код НЕ возвращены: активация у клиентов хранится флагом (XxxUnlocked/UnlockedPacks в user-settings.json), сам ключ
        // после ввода не перепроверяется — уже активировавшие продолжают работать, а новый ввод старого ключа касса не принимает.
        ["loyalty"] = "ead4cf72a612a6270144fb80f36dc104f1330d19c5d6d347d1b118c3eb093f73",
        ["timesheet"] = "84bcd81e24b9ced491a8c6c3616e94ec50272a3b18047c7f215ee5ab589d9a1a",
        ["analytics"] = "7ebd73595c0295848790d7aee3023bfe391e3bc942258e40a6c3fbe91afadcc3",
        ["language"] = "550125d7364aa7ce0b6bd5ef8502920ca304ec7c58f2cdbd4d0dbad7a8d2ec97",
        ["pricetag"] = "5fab42a41e11d421ed13555dd7ba44fc594f36940fdfcf151d7661b30296c9b1",
        ["labeleditor"] = "33bbf59f948ce0d404e2df8df2fe51121c241226f14a711fd84621cae665b7f9",
        ["bulktag"] = "c1f600a5e434eaf3321f885f60737815c4fd2ed3b686d3937e23fe0a93c29f96",
        ["theme"] = "3dbfd5bdc4b5c8845f4ab8690b50c848a9248b03581dde56df8cbd64cfe7101a",
        ["scales"] = "cfe2a6b8049effbe0bf4862dd71338d5b2bbe12c2aa9156e32c025e7b97c59c7",
        ["telegram"] = "9f091ce757d3d5b410a48f51fde091f0e8a7337c4f39d3bc8a45bbf4fade3f77",
        ["shiftstats"] = "8d8123da6c0f2914437219bc624432e0e783368157daafefe61ae4ff5b69094d",
        ["export"] = "bbc76045f64a763d7a58b59dc60434754eb258476d4470263d204ec4f1e198c9",
    };

    private static string Sha256Hex(string text) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>2026-12-19: отпечаток ключа так, как он хранится в коде (SHA-256 от ключа без краёв, заглавными). Нужен
    /// выпуску ключей и тестам: настоящих ключей в тестах быть не должно.</summary>
    public static string Fingerprint(string? serial) => Sha256Hex((serial ?? "").Trim().ToUpperInvariant());

    /// <summary>2026-12-19: мастер-ключ вообще разрешён в этой сборке: отладочная — да; рабочая (Release) — только у тестировщика
    /// (код тестового канала, <see cref="UpdateChannel.IsTester"/>). Обычному клиенту безлимитный «бесплатный на 15 минут» ключ не нужен.</summary>
    public static bool IsMasterAllowedInThisBuild
    {
        get
        {
#if DEBUG
            return true;
#else
            return UpdateChannel.IsTester;
#endif
        }
    }

    /// <summary>2026-12-19: за один запуск программы тестовый доступ можно получить один раз: после его окончания ключ больше не
    /// принимается до перезапуска (раньше вводился бесконечно, продлевая доступ каждый раз).</summary>
    private static bool _masterSessionStarted;
    private static bool _masterSessionSpent;

    /// <summary>Для тестов: тестовый доступ этого запуска уже потрачен / сброс состояния запуска.</summary>
    internal static bool MasterSessionSpent => _masterSessionSpent;
    internal static void ResetMasterSessionForTests() { _masterSessionStarted = false; _masterSessionSpent = false; }

    /// <summary>Мастер-ключ верный, разрешён в этой сборке и в этом запуске ещё не потрачен.</summary>
    public static bool IsMasterSerial(string? serial) =>
        IsMasterSerial(serial, IsMasterAllowedInThisBuild && !_masterSessionSpent, MasterTestSerialSha256);

    /// <summary>Чистая проверка (для тестов): <paramref name="allowed"/> — разрешён ли мастер-ключ, <paramref name="sha256"/> — отпечаток.</summary>
    internal static bool IsMasterSerial(string? serial, bool allowed, string sha256) =>
        allowed && !string.IsNullOrWhiteSpace(serial) &&
        string.Equals(Fingerprint(serial), sha256, StringComparison.Ordinal);

    /// <summary>Постоянный ключ для конкретной фичи (slug — "loyalty"/"timesheet"/
    /// "analytics"/"language"/"pricetag"/"bulktag"/"theme"…). 2026-12-19: сверка только по отпечатку.</summary>
    public static bool IsPermanentSerial(string featureSlug, string? serial) =>
        IsPermanentSerial(featureSlug, serial, PermanentSerialHashes);

    /// <summary>Чистая проверка по заданному набору отпечатков (для тестов с подменным набором).</summary>
    internal static bool IsPermanentSerial(string featureSlug, string? serial, IReadOnlyDictionary<string, string> hashes) =>
        !string.IsNullOrWhiteSpace(serial) &&
        hashes.TryGetValue(featureSlug, out var hash) &&
        string.Equals(Fingerprint(serial), hash, StringComparison.Ordinal);

    /// <summary>Мастер-ключ принят для этой фичи — включает её на 15 минут. Флаг фичи
    /// (UserPreferences.XxxUnlocked) выставляет вызывающий код, как и раньше — этот метод только
    /// запоминает, что доступ временный и когда его нужно снять.</summary>
    public static void ActivateMasterAccessFor(string featureSlug)
    {
        var prefs = UserPreferences.Instance;
        BeginMasterWindow(prefs);
        if (!prefs.MasterUnlockedFeatureFlags.Contains(featureSlug, StringComparer.OrdinalIgnoreCase))
            prefs.MasterUnlockedFeatureFlags.Add(featureSlug);
        prefs.SaveToDisk();
        ScheduleExpiryTimer();
    }

    /// <summary>То же самое для тем — отдельный список ID (одна активация мастер-ключа
    /// открывает сразу все платные темы, как и раньше), а не единый флаг.</summary>
    public static void ActivateMasterThemeAccess(IEnumerable<string> themeIds)
    {
        var prefs = UserPreferences.Instance;
        BeginMasterWindow(prefs);
        foreach (var id in themeIds)
            if (!prefs.MasterUnlockedThemeIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                prefs.MasterUnlockedThemeIds.Add(id);
        prefs.SaveToDisk();
        ScheduleExpiryTimer();
    }

    /// <summary>2026-12-19: 15 минут отсчитываются один раз — повторный ввод ключа, пока окно открыто, добавляет функции, но срок
    /// не продлевает (раньше каждый ввод давал новые 15 минут).</summary>
    private static void BeginMasterWindow(UserPreferences prefs)
    {
        if (prefs.MasterAccessExpiresAtUtc is not { } exp || DateTime.UtcNow >= exp)
            prefs.MasterAccessExpiresAtUtc = DateTime.UtcNow.Add(AccessDuration);
        _masterSessionStarted = true;
    }

    public static bool IsMasterAccessActive =>
        UserPreferences.Instance.MasterAccessExpiresAtUtc is { } exp && DateTime.UtcNow < exp;

    private static Timer? _expiryTimer;

    private static void ScheduleExpiryTimer()
    {
        _expiryTimer?.Dispose();
        var left = UserPreferences.Instance.MasterAccessExpiresAtUtc is { } exp ? exp - DateTime.UtcNow : AccessDuration;
        if (left < TimeSpan.FromSeconds(1)) left = TimeSpan.FromSeconds(1);
        _expiryTimer = new Timer(_ => ExpireIfDue(), null, left, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Проверяет, истёк ли временный доступ, и если да — закрывает обратно ровно те
    /// фичи/темы, что были открыты мастер-ключом (постоянные ключи этот список не трогают,
    /// т.к. они пишут XxxUnlocked=true напрямую, минуя ActivateMasterAccessFor). Вызывается
    /// таймером выше и один раз при старте приложения (App.axaml.cs) — на случай, если 15 минут
    /// истекли, пока касса была закрыта.</summary>
    public static void ExpireIfDue()
    {
        var prefs = UserPreferences.Instance;
        if (prefs.MasterAccessExpiresAtUtc is not { } exp || DateTime.UtcNow < exp)
        {
            if (prefs.MasterAccessExpiresAtUtc is not null)
                ScheduleExpiryTimer();
            return;
        }

        foreach (var slug in prefs.MasterUnlockedFeatureFlags)
            RevertFeatureFlag(prefs, slug);
        foreach (var themeId in prefs.MasterUnlockedThemeIds)
            prefs.UnlockedThemeIds.Remove(themeId);

        prefs.MasterUnlockedFeatureFlags.Clear();
        prefs.MasterUnlockedThemeIds.Clear();
        prefs.MasterAccessExpiresAtUtc = null;
        // 2026-12-19: тестовый доступ этого запуска закончился — ключ до перезапуска больше не принимается.
        if (_masterSessionStarted)
            _masterSessionSpent = true;
        prefs.SaveToDisk();
        TariffGate.RaisePacksChanged();
    }

    private static void RevertFeatureFlag(UserPreferences prefs, string slug)
    {
        switch (slug)
        {
            case "loyalty": prefs.LoyaltyEnabled = false; break;
            case "timesheet": prefs.StaffTimesheetUnlocked = false; break;
            case "repair": prefs.RepairUnlocked = false; break;      // 2026-11-13
            case "trade_in": prefs.TradeInUnlocked = false; break;   // 2026-11-13
            case "analytics": prefs.WarehouseAnalyticsUnlocked = false; break;
            case "language": prefs.LanguagePackUnlocked = false; break;
            case "pricetag": prefs.PriceTagEditorUnlocked = false; break;
            case "labeleditor": prefs.LabelEditorUnlocked = false; break;
            case "bulktag": prefs.BulkPriceTagUnlocked = false; break;
            case "scales": prefs.ScalesUnlocked = false; break;
            case "telegram": prefs.TelegramBotUnlocked = false; break;
            case "shiftstats": prefs.ShiftAnalyticsUnlocked = false; break;
            case "export": prefs.AnalyticsExportUnlocked = false; break;
            // 2026-10-05: пакеты «Стандарта» на «Старте» (TariffGate.Packs).
            default: prefs.UnlockedPacks.RemoveAll(p => string.Equals(p, slug, StringComparison.OrdinalIgnoreCase)); break;
        }
    }
}
