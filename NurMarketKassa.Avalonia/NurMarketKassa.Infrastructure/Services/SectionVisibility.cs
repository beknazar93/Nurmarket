namespace NurMarketKassa.Services;

/// <summary>2026-10-05, владелец: «в настройках сделай скрытие вкладок, чтобы клиент мог скрыть ненужные функции».
/// Разделы меню программы владельца и пункты меню кассы, которые можно убрать (Настройки → Экран → «Разделы меню»).
/// «Сводку», «Настройки» и выход скрыть нельзя — иначе раздел не вернуть. Скрытие только убирает пункт из меню:
/// тариф и права сотрудника по-прежнему решают, доступен ли раздел вообще.</summary>
public static class SectionVisibility
{
    public static event Action? Changed;

    /// <summary>2026-10-05: скрытые разделы пришли с сервера (SettingsCloudSync) — меню пересобирается.</summary>
    public static void RaiseChanged() => Changed?.Invoke();

    // 2026-12-11: «Разделы меню» на «Старте», «Мини», «Своё» — платная функция (PaidTool.MenuSections). Не куплена — скрытие не действует (пункты видны), сохранённый список не меняется и после покупки снова работает.
    public static bool IsHidden(string key) =>
        UserPreferences.Instance.HiddenSections.Contains(key, StringComparer.OrdinalIgnoreCase) && (PaidTools.IsOpen(PaidTool.MenuSections) || StartSchemeGrandfather.HiddenKept(key));
    // 2026-12-13 (аудит 13.12, С-2; правило «обновление не трогает настройки»): раздел, скрытый владельцем ДО схемы «Старт» (снимок StartSchemeGrandfather), остаётся скрытым и без покупки «Разделов меню» — иначе обновление вернуло бы кассиру пункты, которые владелец убрал. Скрытое во время пробы после её окончания снова показывается.

    // 2026-12-13 (аудит 13.12, Н-2): «Разделы меню» не куплены, но до схемы «Старт» владелец часть разделов скрыл — скрытие продолжает действовать (С-2), и вернуть пункт в меню без покупки было нельзя (тупик).
    // Карточка «Разделы меню» в этом случае показывается, но разрешает только «показать» (снять скрытие); новое скрытие — по покупке.
    /// <summary>Есть разделы, скрытые до схемы «Старт», которые действуют без покупки «Разделов меню» (и ещё не возвращены в меню).</summary>
    public static bool HasKeptHidden =>
        !PaidTools.IsOpen(PaidTool.MenuSections) && UserPreferences.Instance.HiddenSections.Any(StartSchemeGrandfather.HiddenKept);

    /// <summary>Показывать карточку «Разделы меню» в настройках: функция открыта или есть скрытое до схемы, что надо вернуть.</summary>
    public static bool CardAvailable => PaidTools.IsOpen(PaidTool.MenuSections) || HasKeptHidden;

    /// <summary>Можно ли сейчас менять переключатель раздела: функция открыта — любой; нет — только вернуть в меню раздел, который сейчас скрыт.</summary>
    public static bool CanChange(string key) => PaidTools.IsOpen(PaidTool.MenuSections) || IsHidden(key);

    public static void Set(string key, bool hidden)
    {
        var list = UserPreferences.Instance.HiddenSections;
        var changed = hidden
            ? !list.Contains(key, StringComparer.OrdinalIgnoreCase) && Add(list, key)
            : list.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) > 0;
        if (!changed)
            return;
        UserPreferences.Instance.SaveToDisk();
        PosLogger.Log($"Разделы меню: «{key}» {(hidden ? "скрыт" : "показан")}.", "UI");
        Changed?.Invoke();
    }

    private static bool Add(List<string> list, string key)
    {
        list.Add(key);
        return true;
    }

    /// <summary>Разделы для текущей программы: ключ и название (на языке интерфейса).</summary>
    public static IReadOnlyList<(string Key, string Title)> Catalog => AppMode.IsOwner ? OwnerCatalog() : KassaCatalog();

    private static List<(string, string)> OwnerCatalog() => new()
    {
        ("aiadvisor", Tr.T("Нур Советник", "Нур Кеңешчи", "Nur Advisor", "Nur Danışman", "Nur Maslahatchi")),
        ("warehouse", Tr.T("Склад", "Кампа", "Warehouse", "Depo", "Ombor")),
        ("calculator", Tr.T("Калькуляция", "Калькуляция", "Pricing calculator", "Hesaplama", "Kalkulyatsiya")),
        ("scales", Tr.T("Настройки → Весы", "Жөндөөлөр → Тараза", "Settings → Scales", "Ayarlar → Tartı", "Sozlamalar → Tarozi")), // 2026-11-20: «Весы» — страница Настроек (не пункт меню ☰); тумблер скрывает её (сфера «Канцтовары» скрывает по умолчанию)
        ("restock", Tr.T("Пополнение и сроки", "Толуктоо жана мөөнөттөр", "Restock & expiry", "Stok yenileme ve SKT", "To'ldirish va muddatlar")),
        // 2026-10-18: «Продажи» и «Финансы» — один пункт «Продажи и финансы»; ключи прежние, теперь это его части
        // (скрыта одна — пункт открывает другую, скрыты обе — пункта нет; OwnerShellWindow.SalesFinance.cs).
        ("sales", Tr.T("Продажи и финансы — часть «Продажи»", "Сатуулар жана каржы — «Сатуулар» бөлүгү", "Sales & finance — the “Sales” part", "Satışlar ve finans — «Satışlar» bölümü", "Sotuvlar va moliya — «Sotuvlar» qismi")),
        ("finance", Tr.T("Продажи и финансы — часть «Финансы»", "Сатуулар жана каржы — «Каржы» бөлүгү", "Sales & finance — the “Finance” part", "Satışlar ve finans — «Finans» bölümü", "Sotuvlar va moliya — «Moliya» qismi")),
        ("analytics", Tr.T("Аналитика", "Талдоо", "Analytics", "Analiz", "Analitika")),
        ("abc", Tr.T("ABC-анализ", "ABC-анализ", "ABC analysis", "ABC analizi", "ABC-tahlil")),
        ("profitcash", Tr.T("Прибыль и деньги", "Пайда жана акча", "Profit & cash", "Kâr ve nakit", "Foyda va pul")),
        ("investments", Tr.T("Инвестиции и окупаемость", "Инвестициялар жана кайтарым", "Investments and payback", "Yatırımlar ve geri dönüş", "Investitsiyalar va o'zini oqlash")),
        // 2026-10-22 (закупки как в вебе): раздел «Закупки».
        ("purchases", Tr.T("Закупки", "Сатып алуулар", "Purchases", "Satın alma", "Xaridlar")),
        // 2026-10-20, этап П1: раздел «Поставщики» (список с долгом и карточка).
        ("suppliers", Tr.T("Поставщики", "Жеткирүүчүлөр", "Suppliers", "Tedarikçiler", "Yetkazib beruvchilar")),
        ("supplierreturns", Tr.T("Возвраты поставщикам", "Жеткирүүчүлөргө кайтаруулар", "Returns to suppliers", "Tedarikçiye iadeler", "Yetkazib beruvchilarga qaytarishlar")),
        ("branches", Tr.T("Филиалы", "Филиалдар", "Branches", "Şubeler", "Filiallar")),
        ("losssales", Tr.T("Продажи в убыток", "Зыян менен сатуулар", "Sales at a loss", "Zararına satışlar", "Zarariga sotuvlar")),
        ("discountreport", Tr.T("Отчёт по скидкам", "Арзандатуулар отчёту", "Discount report", "İndirim raporu", "Chegirmalar hisoboti")), // 2026-12-05
        ("cashcontrol", Tr.T("Контроль кассы", "Касса көзөмөлү", "Cash control", "Kasa kontrolü", "Kassa nazorati")), // 2026-12-18: виден, только если подключён модуль «ИИ-контроль кассы»
        ("meatcounter", Tr.T("Мясной отдел", "Эт бөлүмү", "Meat counter", "Et reyonu", "Go'sht bo'limi")), // 2026-12-20: виден, только если подключён модуль «Мясной отдел»
        ("stockturnover", Tr.T("Отчёт по ТМЗ", "ТМЗ боюнча отчёт", "Inventory turnover report", "Stok hareket raporu", "TMZ bo'yicha hisobot")), // 2026-12-18: виден, только если функция установлена в Маркетплейсе
        ("fiscalreport", Tr.T("Продажи без фискального чека", "Фискалдык чексиз сатуулар", "Sales without a fiscal receipt", "Mali fişsiz satışlar", "Fiskal chekisiz sotuvlar")), // 2026-11-14 (П0-1)
        ("sizesreport", Tr.T("Размеры и цвета", "Өлчөмдөр жана түстөр", "Sizes and colours", "Bedenler ve renkler", "O'lchamlar va ranglar")),
        ("salereturn", Tr.T("Возврат товаров по чеку", "Чек боюнча товар кайтаруу", "Return goods by receipt", "Fişe göre ürün iadesi", "Chek bo'yicha tovar qaytarish")), // 2026-11-10
        ("debts", Tr.T("Долги клиентов", "Кардарлардын карыздары", "Customer debts", "Müşteri borçları", "Mijozlar qarzlari")),
        ("siteorders", Tr.T("Заказы с сайта", "Сайттан заказдар", "Website orders", "Web sitesi siparişleri", "Saytdan buyurtmalar")),
        ("siteeditor", Tr.T("Редактор сайта", "Сайттын редактору", "Website editor", "Web sitesi düzenleyici", "Sayt muharriri")),
        ("sitereviews", Tr.T("Отзывы", "Пикирлер", "Reviews", "Yorumlar", "Sharhlar")), // 2026-11-08
        ("sitecollections", Tr.T("Коллекции", "Коллекциялар", "Collections", "Koleksiyonlar", "Kolleksiyalar")), // 2026-11-08
        ("appshop", Tr.T("Магазин в приложении", "Тиркемедеги дүкөн", "Shop in the app", "Uygulamadaki mağaza", "Ilovadagi do'kon")),
        ("sitesettings", Tr.T("Настройки сайта", "Сайттын жөндөөлөрү", "Website settings", "Web sitesi ayarları", "Sayt sozlamalari")),
        ("clients", Tr.T("Клиенты", "Кардарлар", "Customers", "Müşteriler", "Mijozlar")),
        ("telegrambot", Tr.T("Телеграм-бот", "Телеграм-бот", "Telegram bot", "Telegram botu", "Telegram bot")),
        ("rentals", Tr.T("Прокат", "Прокат", "Rentals", "Kiralama", "Prokat")),
        ("salary", Tr.T("Зарплата", "Эмгек акы", "Salary", "Maaş", "Ish haqi")),
        ("timesheet", Tr.T("Табель", "Табель", "Timesheet", "Çizelge", "Tabel")), // 2026-11-08
        ("devices", Tr.T("Кассы магазина", "Дүкөндүн кассалары", "Shop tills", "Mağaza kasaları", "Do'kon kassalari")), // 2026-12-25: версия и связь каждой кассы
        ("repair", Tr.T("Ремонт и сервис", "Оңдоо жана тейлөө", "Repair and service", "Tamir ve servis", "Ta'mirlash va servis")), // 2026-11-13
        ("tradein", Tr.T("Trade-in / скупка", "Trade-in / сатып алуу", "Trade-in / buy-back", "Trade-in / alım", "Trade-in / sotib olish")), // 2026-11-13
        ("estimate", Tr.T("Смета", "Смета", "Estimate", "Keşif", "Smeta")), // 2026-11-19
        ("subscription", Tr.T("Оплата тарифа", "Тарифти төлөө", "Pay for the plan", "Tarife ödemesi", "Tarif to'lovi")), // 2026-11-19: оплата подписки через ELQR; 2026-12-17: пункт «Оплата тарифа» виден владельцу/админу всегда
        // 2026-11-20: «Печать» убрана из меню ☰ (это вкладка «Настройки → Печать», её скрыть нельзя); сохранённый ключ print в списке скрытых безвреден.
        ("crm", "NurCRM"),
        ("whatsapp", "WhatsApp"),
        ("funnel", Tr.T("Воронка", "Воронка", "Sales funnel", "Satış hunisi", "Savdo voronkasi")),
        ("mailing", Tr.T("Рассылка", "Жөнөтмө", "Mailing", "Toplu mesaj", "Xabarnoma")), // 2026-11-26
        ("marketplace", Tr.T("Маркетплейс", "Маркетплейс", "Marketplace", "Pazar yeri", "Marketpleys")),
        ("kb", Tr.T("База знаний", "Билим базасы", "Knowledge base", "Bilgi bankası", "Bilimlar bazasi")),
        ("support", Tr.T("Тех. поддержка", "Тех колдоо", "Support", "Destek", "Texnik yordam")),
        ("logs", Tr.T("Журнал ошибок", "Каталар журналы", "Error log", "Hata günlüğü", "Xatolar jurnali")),
    };

    private static List<(string, string)> KassaCatalog() => new()
    {
        ("kassa.return", Tr.T("Возврат", "Кайтаруу", "Return", "İade", "Qaytarish")),
        ("kassa.deferred", Tr.T("Отложенные чеки", "Кийинкиге калтырылган чектер", "Parked receipts", "Bekletilen fişler", "Kechiktirilgan cheklar")),
        ("kassa.paydebt", Tr.T("Оплата долга", "Карызды төлөө", "Debt payment", "Borç ödemesi", "Qarzni to'lash")),
        ("kassa.rental", Tr.T("Прокат", "Прокат", "Rentals", "Kiralama", "Prokat")),
        ("kassa.timesheet", Tr.T("Табель сотрудников", "Кызматкерлердин табели", "Staff timesheet", "Personel puantajı", "Xodimlar tabeli")),
        ("kassa.repair", Tr.T("Ремонт и сервис", "Оңдоо жана тейлөө", "Repair and service", "Tamir ve servis", "Ta'mirlash va servis")), // 2026-11-13
        ("kassa.tradein", Tr.T("Trade-in / скупка", "Trade-in / сатып алуу", "Trade-in / buy-back", "Trade-in / alım", "Trade-in / sotib olish")), // 2026-11-13
        ("kassa.estimate", Tr.T("Смета", "Смета", "Estimate", "Keşif", "Smeta")), // 2026-11-19
        ("kassa.warehouse", Tr.T("Склад", "Кампа", "Warehouse", "Depo", "Ombor")),
        // 2026-10-22 (закупки как в вебе): «Закупки» в меню кассы.
        ("kassa.purchases", Tr.T("Закупки", "Сатып алуулар", "Purchases", "Satın alma", "Xaridlar")),
        ("kassa.restock", Tr.T("Пополнение и сроки", "Толуктоо жана мөөнөттөр", "Restock & expiry", "Stok yenileme ve SKT", "To'ldirish va muddatlar")),
        // 2026-10-18: в меню кассы тоже один пункт «Продажи и финансы» (MainWindow.NavigateFinance).
        ("kassa.sales", Tr.T("Продажи и финансы — часть «Продажи»", "Сатуулар жана каржы — «Сатуулар» бөлүгү", "Sales & finance — the “Sales” part", "Satışlar ve finans — «Satışlar» bölümü", "Sotuvlar va moliya — «Sotuvlar» qismi")),
        ("kassa.finance", Tr.T("Продажи и финансы — часть «Финансы»", "Сатуулар жана каржы — «Каржы» бөлүгү", "Sales & finance — the “Finance” part", "Satışlar ve finans — «Finans» bölümü", "Sotuvlar va moliya — «Moliya» qismi")),
        ("kassa.salary", Tr.T("Зарплата", "Эмгек акы", "Salary", "Maaş", "Ish haqi")),
        ("kassa.clients", Tr.T("Клиенты", "Кардарлар", "Customers", "Müşteriler", "Mijozlar")),
        ("kassa.crm", "NurCRM"),
        ("kassa.marketplace", Tr.T("Маркетплейс", "Маркетплейс", "Marketplace", "Pazar yeri", "Marketpleys")),
        ("kassa.kb", Tr.T("База знаний", "Билим базасы", "Knowledge base", "Bilgi bankası", "Bilimlar bazasi")),
        ("kassa.support", Tr.T("Тех. поддержка", "Тех колдоо", "Support", "Destek", "Texnik yordam")),
        ("kassa.logs", Tr.T("Журнал ошибок", "Каталар журналы", "Error log", "Hata günlüğü", "Xatolar jurnali")),
    };
}
