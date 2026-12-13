namespace NurMarketKassa.Services;

/// <summary>2026-12-11 (решение владельца): раздел «Операции» на «Старте», «Мини» и «Своё» — платный (<see cref="PaidTool.Operations"/>): слепой пересчёт кассы, автозакрытие смены 23:59,
/// ревизия вслепую, автоотметка в табеле, контроль удалений из чека (причина, бейдж старшего).
/// 2026-12-12 (решение владельца, аудит 12.12, п. 1; правило «обновление не трогает настройки клиентов»): слепой пересчёт, ревизия вслепую и контроль удалений (причина и бейдж старшего),
/// которые клиент включил ДО платности, продолжают работать без покупки (образец — <see cref="CustomerDisplayGate"/>); включить их заново или впервые на «Старте» — только после покупки модуля.
/// Автозакрытие смены 23:59 и автоотметка в табеле без покупки по-прежнему не действуют. Сохранённые значения (UserPreferences) НЕ меняются и не стираются.
/// Читать «действует ли функция» надо здесь, а не из UserPreferences напрямую; сами настройки (и их сохранение) остаются в UserPreferences.
/// «Стандарт» и программа владельца — без изменений (там <see cref="PaidTools.IsOpen"/> всегда true). Выключатель всей схемы — <see cref="PaidTools.StartSchemeEnabled"/>.</summary>
public static class OperationsGate
{
    /// <summary>Раздел «Операции» открыт (куплен, или тариф его включает, или сервер такого модуля не предлагает). Только при открытом разделе можно ВКЛЮЧИТЬ слепой пересчёт, ревизию вслепую и контроль удалений.</summary>
    public static bool Active => PaidTools.IsOpen(PaidTool.Operations);

    /// <summary>Слепой пересчёт кассы при закрытии смены действует. 2026-12-12: уже включённый работает и без покупки (включить новый можно только при <see cref="Active"/>).</summary>
    public static bool BlindCashCount => UserPreferences.Instance.BlindCashCount && (Active || StartSchemeGrandfather.BlindCashCount); // 2026-12-13 (С-1): без покупки — только включённый ДО схемы «Старт» (снимок), не во время пробы

    /// <summary>Ревизия вслепую действует (2026-12-12: уже включённая работает и без покупки).</summary>
    public static bool RevisionBlind => UserPreferences.Instance.RevisionBlind && (Active || StartSchemeGrandfather.RevisionBlind); // 2026-12-13 (С-1)

    /// <summary>Причина удаления строки из чека действует (2026-12-12: уже включённая работает и без покупки).</summary>
    public static bool AskCartRemovalReason => UserPreferences.Instance.AskCartRemovalReason && (Active || StartSchemeGrandfather.AskCartRemovalReason); // 2026-12-13 (С-1)

    /// <summary>Подтверждение удаления бейджем старшего действует (2026-12-12: уже включённое работает и без покупки).</summary>
    public static bool RemovalBadgeApproval => UserPreferences.Instance.RemovalBadgeApproval && (Active || StartSchemeGrandfather.RemovalBadgeApproval); // 2026-12-13 (С-1)

    /// <summary>Автозакрытие смены 23:59 действует (<see cref="MidnightShiftRule.IsEnabled"/> + раздел открыт).</summary>
    public static bool MidnightClose(bool? preference, bool isGroceryShop) => Active && MidnightShiftRule.IsEnabled(preference, isGroceryShop);

    /// <summary>Автоотметка в табеле действует.</summary>
    public static bool AutoTimesheet => Active;

    /// <summary>Есть сохранённая настройка раздела, которая сейчас не действует из-за закрытого раздела (автозакрытие 23:59, автоотметка в табеле).</summary>
    public static bool HasSilencedSettings
    {
        get
        {
            if (Active)
                return false;
            var prefs = UserPreferences.Instance;
            var autoMark = prefs.StaffAutoMarkMode?.Trim().ToLowerInvariant() is StaffAutoMark.ModeShift or StaffAutoMark.ModeLogin;
            // 2026-12-13 (С-1): включённое во время пробы (не в снимке «до схемы») после её окончания тоже не действует — владельцу показываем плашку
            var closedBlind = (prefs.BlindCashCount && !BlindCashCount) || (prefs.RevisionBlind && !RevisionBlind)
                              || (prefs.AskCartRemovalReason && !AskCartRemovalReason) || (prefs.RemovalBadgeApproval && !RemovalBadgeApproval);
            return autoMark || closedBlind || MidnightShiftRule.IsEnabled(prefs.ShiftAutoCloseMidnight, MarketSpheres.IsGroceryShop);
        }
    }

    /// <summary>2026-12-12 (решение владельца): раздел не куплен, но слепой пересчёт, ревизия вслепую или контроль удалений уже включены — работают «по старому», без покупки.</summary>
    public static bool KeptWithoutPurchase
    {
        get
        {
            if (Active)
                return false;
            var prefs = UserPreferences.Instance;
            return BlindCashCount || RevisionBlind || AskCartRemovalReason || RemovalBadgeApproval; // 2026-12-13 (С-1): только то, что действует по снимку «до схемы»
        }
    }

    // ------------------------------------------------------------------ плашка «один раз»

    private const string NoticeFilePrefix = "operations-locked-notice-";

    internal static string? FolderOverride { get; set; }

    private static string NoticeFile()
    {
        var key = UserPreferences.Instance.LastDataAccountKey ?? "";
        var safe = new string(key.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        return Path.Combine(FolderOverride ?? AppPaths.KassaLocal, NoticeFilePrefix + (safe.Length > 0 ? safe : "default") + ".done");
    }

    // 2026-12-12 (решение владельца): плашка «теперь платно, ваша настройка работает» — слепой пересчёт, ревизия вслепую и контроль удалений продолжают работать; автозакрытие 23:59 и автоотметка в табеле, а также новые включения — после подключения.
    public static string NoticeTitle => Tr.T("Раздел «Операции» теперь платный", "«Операциялар» бөлүмү эми акы төлөнүүчү", "The “Operations” section is now paid",
        "«İşlemler» bölümü artık ücretli", "«Operatsiyalar» bo'limi endi pullik");

    public static string NoticeText => Tr.T(
        "Раздел «Операции» теперь платный. Уже включённые у вас слепой пересчёт, ревизия вслепую и контроль удалений продолжают работать, настройки сохранены. Автозакрытие смены в 23:59, автоотметка в табеле и новые включения — после подключения в Маркетплейсе.",
        "«Операциялар» бөлүмү эми акы төлөнүүчү. Сизде мурда күйгүзүлгөн сокур саноо, сокур ревизия жана өчүрүүнү көзөмөлдөө иштей берет, жөндөөлөр сакталды. Сменаны 23:59да автоматтык жабуу, табелге автоматтык белги жана жаңы күйгүзүүлөр — Маркетплейстен туташтыргандан кийин.",
        "The “Operations” section is now paid. The blind count, blind stock count and removal control you already turned on keep working, and your settings are saved. Automatic shift close at 23:59, automatic timesheet marks and turning anything on anew — after connecting it in the Marketplace.",
        "«İşlemler» bölümü artık ücretli. Önceden açtığınız kör sayım, kör envanter ve silme kontrolü çalışmaya devam eder, ayarlar kayıtlı. 23:59'da otomatik vardiya kapanışı, puantaja otomatik işaret ve yeni açmalar — Marketplace'ten bağlandıktan sonra.",
        "«Operatsiyalar» bo'limi endi pullik. Oldin yoqilgan yashirin sanash, yashirin inventarizatsiya va o'chirish nazorati ishlashda davom etadi, sozlamalar saqlangan. Smenani 23:59 da avtomatik yopish, tabelga avtomatik belgi va yangi yoqishlar — Marketpleysda ulangandan keyin.");

    /// <summary>Нужно ли показать плашку: раздел закрыт, есть сохранённые настройки (работающие по-старому или не действующие), и плашку на этой кассе ещё не показывали.</summary>
    public static bool NoticeDue()
    {
        try
        {
            return (KeptWithoutPurchase || HasSilencedSettings) && !File.Exists(NoticeFile());
        }
        catch
        {
            return false;
        }
    }

    /// <summary>2026-12-12 (аудит 12.12): плашку видит только владелец или администратор — кассир ничего подключить не может, а владелец иначе так и не узнает (отметка «показано» ставится, только когда её увидел он).</summary>
    public static bool NoticeDueForCurrentUser() => EmployeeAccessGate.CurrentUserIsOwnerOrAdmin() && NoticeDue();

    /// <summary>Отметить, что плашку показали (один раз для компании на этом компьютере).</summary>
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
            PosLogger.Log($"Операции: отметка «плашка показана» не записана: {ex.Message}", "WARNING");
        }
    }
}
