namespace NurMarketKassa.Services;

/// <summary>2026-12-11 (схема «Старт»): «Экран покупателя» платный — модуль «Касса Плюс» (kassa_plus). Не куплен — НОВЫЙ экран не открывается при запуске и смене, не работают Ctrl+M и клавиша в «Клавишах»; уже настроенный до платности (<see cref="ConfiguredBefore"/>) продолжает работать (2026-12-12).
/// Сохранённое значение настройки (<see cref="CustomerDisplaySettings.IsEnabled"/>) НЕ меняется: после покупки экран снова открывается сам. Плашка «подключите» — один раз на компанию и компьютер.</summary>
public static class CustomerDisplayGate
{
    /// <summary>Экран покупателя доступен (куплен модуль, тариф его включает, программа владельца, нет ответа сервера по модулю) ИЛИ он уже был настроен до того, как стал платным (<see cref="ConfiguredBefore"/>).</summary>
    public static bool Available => PaidTools.IsOpen(PaidTool.CustomerDisplay) || ConfiguredBefore;

    /// <summary>2026-12-12 (решение владельца 11.12 + аудит 12.12): экран уже настроен на этом компьютере — касса выбрала второй монитор (SelectedScreenId) или запомнила положение окна (WindowX);
    /// оба значения пишутся в user-settings.json при каждом показе экрана. Такой экран при обновлении НЕ выключается и работает без покупки (образец — <see cref="TariffGate.LabelEditorAvailable"/>);
    /// новый экран на «Старте» — только после покупки «Касса Плюс». Включённость (<see cref="CustomerDisplaySettings.IsEnabled"/>) здесь не смотрим: выключил и включил обратно — не теряет экран.</summary>
    // 2026-12-13 (аудит 13.12, С-1): «настроен раньше» — только если экран был настроен ДО схемы «Старт» (снимок StartSchemeGrandfather); настроенный во время 7-дневной пробы после её окончания закрывается.
    public static bool ConfiguredBefore => ConfiguredNow && StartSchemeGrandfather.CustomerDisplay;

    /// <summary>2026-12-13: экран настроен сейчас (выбран монитор или запомнено положение окна), без оглядки на снимок «как было до схемы».</summary>
    public static bool ConfiguredNow
    {
        get
        {
            var settings = UserPreferences.Instance.CustomerDisplay;
            return !string.IsNullOrWhiteSpace(settings.SelectedScreenId) || settings.WindowX is not null;
        }
    }

    /// <summary>Экран должен открываться сам: настройка включена И он доступен.</summary>
    public static bool Active => UserPreferences.Instance.CustomerDisplay.IsEnabled && Available;

    /// <summary>Экран работает «по старому»: настроен до платности и не куплен — один раз показываем плашку.</summary>
    public static bool KeptWithoutPurchase => UserPreferences.Instance.CustomerDisplay.IsEnabled && ConfiguredBefore && !PaidTools.IsOpen(PaidTool.CustomerDisplay);

    private const string NoticeFilePrefix = "customer-display-locked-notice-";

    internal static string? FolderOverride { get; set; }

    private static string NoticeFile()
    {
        var key = UserPreferences.Instance.LastDataAccountKey ?? "";
        var safe = new string(key.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        return Path.Combine(FolderOverride ?? AppPaths.KassaLocal, NoticeFilePrefix + (safe.Length > 0 ? safe : "default") + ".done");
    }

    // 2026-12-12 (решение владельца 11.12): настроенный экран продолжает работать — плашка не «не открывается», а «теперь платный, ваш работает, новые — после подключения».
    public static string NoticeTitle => Tr.T("Экран покупателя теперь платный", "Сатып алуучунун экраны эми акы төлөнүүчү", "The customer display is now paid",
        "Müşteri ekranı artık ücretli", "Xaridor ekrani endi pullik");

    public static string NoticeText => Tr.T(
        "Экран покупателя теперь платный (модуль «Касса Плюс»). Ваш уже настроенный экран продолжает работать, настройки сохранены. Новые экраны — после подключения в Маркетплейсе.",
        "Сатып алуучунун экраны эми акы төлөнүүчү («Касса Плюс» модулу). Мурда жөнгө салынган экраныңыз иштей берет, жөндөөлөр сакталды. Жаңы экрандар — Маркетплейстен туташтыргандан кийин.",
        "The customer display is now paid (“Till Plus” module). Your already configured screen keeps working and its settings are saved. New screens — after connecting it in the Marketplace.",
        "Müşteri ekranı artık ücretli («Kasa Plus» modülü). Önceden kurulmuş ekranınız çalışmaya devam eder, ayarlar kayıtlı. Yeni ekranlar — Marketplace'ten bağlandıktan sonra.",
        "Xaridor ekrani endi pullik («Kassa Plus» moduli). Oldin sozlangan ekraningiz ishlashda davom etadi, sozlamalar saqlangan. Yangi ekranlar — Marketpleysda ulangandan keyin.");

    /// <summary>Плашку надо показать: экран настроен раньше и работает без покупки, и на этой кассе её ещё не показывали (не настроенному экрану нечего сообщать).</summary>
    public static bool NoticeDue()
    {
        try
        {
            return KeptWithoutPurchase && !File.Exists(NoticeFile());
        }
        catch
        {
            return false;
        }
    }

    /// <summary>2026-12-12 (аудит 12.12): плашку видит только владелец или администратор — кассир не может ничего подключить, а владелец иначе так и не узнает.</summary>
    public static bool NoticeDueForCurrentUser() => EmployeeAccessGate.CurrentUserIsOwnerOrAdmin() && NoticeDue();

    public static void MarkNoticeShown()
    {
        try
        {
            var file = NoticeFile();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Экран покупателя: отметка «плашка показана» не записана: {ex.Message}", "WARNING");
        }
    }
}
