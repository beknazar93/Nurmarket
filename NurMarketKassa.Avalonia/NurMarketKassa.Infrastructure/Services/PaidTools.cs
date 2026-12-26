namespace NurMarketKassa.Services;

/// <summary>2026-12-11 (решение владельца): платные инструменты кассы на «Старте» («Мини», «Своё») — видны с замком, по нажатию окно «подключите» и переход к плитке Маркетплейса.
/// Здесь ОДНА схема «инструмент → что его открывает» (без дублей); «Стандарт» не меняется — там всё открыто (<see cref="TariffGate.PaidOnlyIfBought"/> = false).</summary>
public enum PaidTool
{
    /// <summary>Склад: вкладка «Штрихкоды».</summary>
    WhBarcodes,
    /// <summary>Склад: вкладка «Ревизия».</summary>
    WhRevision,
    /// <summary>Склад: вкладка «Перемещение».</summary>
    WhMovements,
    /// <summary>Склад: вкладка «Аналитика».</summary>
    WhAnalytics,
    /// <summary>Склад: кнопка «Проверка магазина».</summary>
    WhShopCheck,
    /// <summary>Склад: кнопка «Массовая загрузка».</summary>
    WhBulkImport,
    /// <summary>Склад: кнопка «Дубли и варианты».</summary>
    WhDuplicates,
    /// <summary>Склад: кнопка «Архив».</summary>
    WhArchive,
    /// <summary>Склад: «Срок годности» (плитка и фильтр наличия).</summary>
    WhExpiry,
    /// <summary>«Проверка цены» в меню кассы (модуль «Касса Плюс»).</summary>
    PriceCheck,
    // 2026-12-12 (решение владельца, аудит 12.12): XReport («X-отчёт»), CashOps («Внесение / изъятие» и «Расход» при пустом чеке) и WhWriteOff («Списание» на складе) убраны из платных — бесплатны на всех тарифах.
    // Платной остаётся только расширенная аналитика смены внутри X-отчёта (модуль «Расширенные итоги смены», TariffGate.CanUseShiftAnalytics) и «Ревизия».
    // 2026-12-11 (решение владельца, часть «Настройки, сотрудники, устройства, меню»): ещё платное на «Старте», «Мини», «Своё».
    /// <summary>Настройки → «Сотрудники» (роли, доступы, коды). Минимум «Добавить сотрудника (до 3)» остаётся без покупки (<see cref="StartStaffLimit"/>).</summary>
    Employees,
    /// <summary>Настройки → Экран → «Разделы меню».</summary>
    MenuSections,
    /// <summary>«Перенос данных» из другой программы (Настройки → Операции и «Доп. функции»). Резервная копия и восстановление базы не закрываются.</summary>
    DataTransfer,
    /// <summary>«Выгрузить в 1С» — везде, где есть вход (Настройки, Маркетплейс, Нур Советник).</summary>
    Export1C,
    /// <summary>Раздел «Операции»: слепой пересчёт, автозакрытие смены 23:59, ревизия вслепую, автотабель, контроль удалений (<see cref="OperationsGate"/>).</summary>
    Operations,
    /// <summary>Принтер этикеток (Настройки → Печать). Уже настроенный принтер работает и без покупки.</summary>
    LabelPrinter,
    /// <summary>2026-12-12 (решение владельца): «Несколько весов». На «Старте» одни весы бесплатны, второе и следующие — модуль «Этикетки и весы» (<see cref="TariffGate.ScalesMultiOpen"/>). Уже настроенные весы продолжают работать.</summary>
    MultiScales,
    /// <summary>Пункт меню кассы «Пополнение».</summary>
    MenuRestock,
    /// <summary>Пункт меню кассы «ABC-анализ».</summary>
    MenuAbc,
    /// <summary>Пункт меню кассы «Зарплата».</summary>
    MenuSalary,
    /// <summary>Пункт меню кассы «Табель».</summary>
    MenuTimesheet,
    /// <summary>Онлайн-витрина: «Заказы с сайта» и «Настройки витрины».</summary>
    MenuShowcase,
    /// <summary>2026-12-11: «Отложенные чеки» (кнопка «Отложить» и пункт меню) — модуль «Долги Pro» (debts_pro). Только «Старт»: уже отложенные чеки клиента остаются доступными (<see cref="PaidTools.ShowParkedList"/>).</summary>
    ParkedReceipts,
    /// <summary>2026-12-11: «Экран покупателя» (второй экран, Ctrl+M, клавиша в «Клавишах») — модуль «Касса Плюс» (kassa_plus). Сохранённое значение настройки не меняется (<see cref="CustomerDisplayGate"/>).</summary>
    CustomerDisplay,
}

/// <summary>Схема платных инструментов. Что к чему привязано:
/// • склад (WhBarcodes … WhExpiry) → серверный модуль «Склад Pro» (stock_pro); «Штрихкоды» также открывают «Этикетки и весы» (labels_scales) и старые ключи печати/редактора этикеток,
///   «Перемещение» — «Филиалы» (branches), «Аналитика» — «Аналитика Pro» (analytics_pro) и старый ключ аналитики склада; серверный модуль не пришёл — не закрываем (купить нечего);
/// • PriceCheck → «Касса Плюс» (kassa_plus), не пришёл с сервера — не закрываем. 2026-12-12: X-отчёт, «Внесение / изъятие», «Расход» и «Списание» — бесплатно (см. комментарий у <see cref="PaidTool"/>); платна только расширенная аналитика смены (shiftstats / analytics_pro).
/// Платные раньше и не менялись: Пополнение (restock ← purchasing), ABC (sales_analytics ← analytics_pro), Зарплата (salary ← staff_pay), Табель (timesheet ← staff_pay), расширенный долг (debts ← debts_pro).
/// Бесплатно на любом тарифе (решение 11.12; 12.12 добавлено): «Товары» и «Приёмка», долг-минимум (продажа в долг, «Оплата долга», должники), X- и Z-отчёт, закрытие смены, «Внесение / изъятие» и «Расход», «Списание» на складе, возврат, история чеков.
/// Автономная касса — всегда открыто. 2026-12-26 (Б2): программа владельца — по тому же правилу, что касса (раньше всегда открыто).</summary>
public static class PaidTools
{
    // 2026-12-11: коды модулей, которых сервер пока не присылает (users/func-modules/ — 11 штук). Пока сервер модуль не прислал, инструмент НЕ закрывается (купить нечего).
    // Как только сервер пришлёт модуль с таким кодом — замок включается сам, больше в кассе ничего менять не нужно. Список для Умара — в отчёте исполнителя.
    public const string StaffAccessModule = "staff_access", MenuSectionsModule = "menu_sections", DataTransferModule = "data_transfer",
        Export1CModule = "export_1c", OperationsModule = "operations_pro";

    /// <summary>2026-12-11: общий выключатель схемы «Старт» (по умолчанию ВКЛЮЧЁН). false — все платные инструменты открыты, как до решения 11.12. Для тестов и аварийного отката.</summary>
    public static bool StartSchemeEnabled { get; set; } = true;

    /// <summary>Серверный модуль-функция, к которому привязан инструмент.</summary>
    public static string ModuleOf(PaidTool tool) => tool switch
    {
        PaidTool.PriceCheck or PaidTool.CustomerDisplay => FuncModuleIds.KassaPlus,
        PaidTool.Employees => StaffAccessModule,
        PaidTool.MenuSections => MenuSectionsModule,
        PaidTool.DataTransfer => DataTransferModule,
        PaidTool.Export1C => Export1CModule,
        PaidTool.Operations => OperationsModule,
        PaidTool.LabelPrinter or PaidTool.MultiScales => FuncModuleIds.LabelsScales,
        PaidTool.MenuRestock => FuncModuleIds.Purchasing,
        PaidTool.MenuAbc => FuncModuleIds.AnalyticsPro,
        PaidTool.MenuSalary or PaidTool.MenuTimesheet => FuncModuleIds.StaffPay,
        PaidTool.MenuShowcase => FuncModuleIds.OnlineStore,
        PaidTool.ParkedReceipts => FuncModuleIds.DebtsPro, // 2026-12-11
        _ => FuncModuleIds.StockPro,
    };

    /// <summary>Код плитки Маркетплейса, куда ведёт «Подключить»: у складских инструментов — карточка модуля (func:…), у остальных — карточка пакета.</summary>
    public static string TileOf(PaidTool tool) => tool switch
    {
        PaidTool.PriceCheck or PaidTool.CustomerDisplay => "func:" + FuncModuleIds.KassaPlus,
        // 2026-12-11: пункты меню кассы — карточка модуля, если сервер его прислал; иначе карточка пакета.
        PaidTool.MenuRestock => ModuleOffered(tool) ? "func:" + ModuleOf(tool) : TariffGate.Packs.Restock,
        PaidTool.MenuAbc => ModuleOffered(tool) ? "func:" + ModuleOf(tool) : TariffGate.Packs.SalesAnalytics,
        PaidTool.MenuSalary => ModuleOffered(tool) ? "func:" + ModuleOf(tool) : TariffGate.Packs.Salary,
        PaidTool.MenuTimesheet => ModuleOffered(tool) ? "func:" + ModuleOf(tool) : "timesheet",
        PaidTool.Employees or PaidTool.MenuSections or PaidTool.DataTransfer or PaidTool.Export1C or PaidTool.Operations or PaidTool.LabelPrinter or PaidTool.MultiScales or PaidTool.MenuShowcase or PaidTool.ParkedReceipts
            => "func:" + ModuleOf(tool),
        _ => "func:" + FuncModuleIds.StockPro,
    };

    /// <summary>2026-12-12 (аудит 12.12, п. 4): что делает кнопка в окне «подключите»: Connect — «Подключить» (плитка в Маркетплейсе есть); Support — «Написать в поддержку» (сервер модуль не прислал, плитки нет, подключает NurCRM);
    /// AskOwner — вошёл не владелец и не администратор: подключать он не вправе, только «Обратитесь к владельцу».</summary>
    public enum ConnectAction { Connect, Support, AskOwner }

    /// <summary>Плитка инструмента есть в Маркетплейсе: карточка модуля (func:…) — только если сервер прислал модуль; плитки пакетов и местные плитки есть всегда.</summary>
    public static bool HasMarketplaceTile(PaidTool tool)
    {
        const string prefix = "func:";
        var tile = TileOf(tool);
        return !tile.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || FuncModules.Snapshot?.Item(tile[prefix.Length..]) is not null;
    }

    /// <summary>Какое действие показать в окне «подключите» (см. <see cref="ConnectAction"/>).</summary>
    public static ConnectAction ActionFor(PaidTool tool, bool mayConnect) =>
        !mayConnect ? ConnectAction.AskOwner : HasMarketplaceTile(tool) ? ConnectAction.Connect : ConnectAction.Support;

    /// <summary>Инструмент продаётся пакетом «Стандарта» (цена пакета из каталога тарифов), а не только модулем.
    /// 2026-12-11: пункты меню кассы (Пополнение, ABC, Зарплата, Табель) закрыты пакетом/ключом и без ответа сервера по модулям — «сервер модуль не прислал, не закрываем» к ним не относится.</summary>
    public static bool UsesPack(PaidTool tool) => tool is PaidTool.MenuRestock or PaidTool.MenuAbc or PaidTool.MenuSalary or PaidTool.MenuTimesheet or PaidTool.MenuShowcase;

    /// <summary>Сервер предлагает модуль инструмента (есть что подключать). Нет ответа сервера по модулям — инструмент не закрываем.</summary>
    public static bool ModuleOffered(PaidTool tool) => FuncModules.Snapshot?.Item(ModuleOf(tool)) is not null;

    /// <summary>Инструмент открыт: «Стандарт» (и любой тариф, где платное входит), автономная касса, купленный модуль или старый ключ (в кассе и в программе владельца одинаково).</summary>
    // 2026-12-13 (решение владельца 13.12): действующим клиентам «Старта» закрываемые функции остаются ещё 30 дней после обновления (одна общая проверка — StartSchemeGrandfather.GraceOpens);
    // новая и повторная установка срока не получают. Плитки Маркетплейса и «куплено» от этого не меняются — они смотрят на модули, а не сюда.
    public static bool IsOpen(PaidTool tool) => IsOpenByScheme(tool) || StartSchemeGrandfather.GraceOpens(tool);

    /// <summary>Открыт ли инструмент по схеме «Старт» без учёта 30-дневной льготы действующим клиентам (для плашки «что ещё работает»).</summary>
    internal static bool IsOpenByScheme(PaidTool tool)
    {
        // 2026-12-12: «Несколько весов» решает тариф (и в программе владельца тоже — как весы целиком): не «Старт» — открыто; «Старт» — только с модулем «Этикетки и весы», ключом или функцией компании.
        if (tool == PaidTool.MultiScales)
            return !StartSchemeEnabled || TariffGate.ScalesMultiOpen;
        // 2026-12-26 (аудит «Старта», Б2): программа владельца больше не открывает всё без покупки. «Всегда открыто» (решение 11.12) писалось, когда на «Старте» разделы владельца
        // переехали в кассу и программу владельца собирались убирать; но её можно запустить (ярлык не удалён), и в ней на «Старте» были открыты ABC в «Продажах и финансах», вкладки склада,
        // «Сотрудники», 1С, «Операции». Теперь правило одно с кассой: купленное (ключ, функции компании, модули) и льгота StartSchemeGrandfather открыты; «Стандарт» и неизвестный тариф — всё открыто.
        if (!StartSchemeEnabled || AppMode.OwnerSectionsInKassa || !TariffGate.PaidOnlyIfBought)
            return true;
        switch (tool)
        {
            case PaidTool.PriceCheck or PaidTool.CustomerDisplay: return !ModuleOffered(tool) || FuncModuleAccess.IsOn(FuncModuleIds.KassaPlus);
            // 2026-12-11: настройки и функции без своего старого ключа — только модуль (сервер модуль не прислал — не закрываем).
            case PaidTool.Employees or PaidTool.MenuSections or PaidTool.DataTransfer or PaidTool.Export1C or PaidTool.Operations:
                // 2026-12-11: живая проверка — сервер этих модулей не присылает, и на настоящем «Старте» всё оставалось в Настройках вопреки решению владельца
                // («убрать из Настроек»). На самом «Старте» закрываем и без модуля сервера (окно «Платно — цену покажет Маркетплейс»); «Мини»/«Своё» — как было.
                return (!ModuleOffered(tool) && !StartPlanPolicy.StrictStart) || FuncModuleAccess.IsOn(ModuleOf(tool)) || StartSchemeGrandfather.KeptTool(tool); // 2026-12-13 (С-3): «Выгрузка в 1С» и «Перенос данных» были у кассы до схемы «Старт» — не закрываем
            case PaidTool.ParkedReceipts:
                // 2026-12-11: «debts» в списке функций компании сервер присылает и на «Старте» — там он не считается; нужен купленный модуль debts_pro (или ключ); сервер модуль не прислал — купить нечего, не закрываем. «Мини» и «Своё» — как было.
                return !StartPlanPolicy.StrictStart || !ModuleOffered(tool) || FuncModuleAccess.IsOn(FuncModuleIds.DebtsPro)
                       || UserPreferences.Instance.UnlockedPacks.Contains(TariffGate.Packs.Debts, StringComparer.OrdinalIgnoreCase);
            case PaidTool.LabelPrinter:
                var labels = UserPreferences.Instance;
                return (!ModuleOffered(tool) && !StartPlanPolicy.StrictStart) || FuncModuleAccess.IsOn(FuncModuleIds.LabelsScales) || labels.BulkPriceTagUnlocked || labels.PriceTagEditorUnlocked || labels.LabelEditorUnlocked; // 2026-12-11: на «Старте» — закрыто и без модуля сервера
            // Пункты меню кассы: прежнее правило (пакет, ключ, функция компании, модуль) — решает TariffGate; здесь только замок вместо скрытия.
            case PaidTool.MenuRestock: return TariffGate.HasPackForKassaSection(TariffGate.Packs.Restock);
            case PaidTool.MenuAbc: return TariffGate.HasPackForKassaSection(TariffGate.Packs.SalesAnalytics);
            case PaidTool.MenuSalary: return TariffGate.HasPackForKassaSection(TariffGate.Packs.Salary);
            case PaidTool.MenuTimesheet: return UserPreferences.Instance.StaffTimesheetUnlocked;
            case PaidTool.MenuShowcase: return OwnerExtras.ShowcaseConnected || FuncModuleAccess.OpensShowcase;
        }
        if (!ModuleOffered(tool) || FuncModuleAccess.IsOn(FuncModuleIds.StockPro))
            return true;
        var prefs = UserPreferences.Instance;
        return tool switch
        {
            PaidTool.WhBarcodes => prefs.BulkPriceTagUnlocked || prefs.PriceTagEditorUnlocked || prefs.LabelEditorUnlocked || FuncModuleAccess.IsOn(FuncModuleIds.LabelsScales),
            PaidTool.WhMovements => FuncModuleAccess.IsOn(FuncModuleIds.Branches),
            PaidTool.WhAnalytics => prefs.WarehouseAnalyticsUnlocked || FuncModuleAccess.IsOn(FuncModuleIds.AnalyticsPro),
            _ => false,
        };
    }

    public static bool IsLocked(PaidTool tool) => !IsOpen(tool);

    /// <summary>2026-12-11: «Отложить» и пункт «Отложенные чеки» показываются, когда модуль куплен ИЛИ у клиента уже есть отложенные чеки (их нельзя терять:
    /// открыть и провести можно всегда, один путь — пункт меню / «Список отлож.»). После последнего отложенного пункт пропадает.</summary>
    public static bool ShowParkedList(bool hasHeld) => IsOpen(PaidTool.ParkedReceipts) || hasHeld;

    /// <summary>Название инструмента для окна «подключите».</summary>
    public static string Name(PaidTool tool) => tool switch
    {
        PaidTool.WhBarcodes => Tr.T("Штрихкоды", "Штрих-коддор", "Barcodes", "Barkodlar", "Shtrix-kodlar"),
        PaidTool.WhRevision => Tr.T("Ревизия", "Ревизия", "Stock count", "Sayım", "Inventarizatsiya"),
        PaidTool.WhMovements => Tr.T("Перемещение", "Жылдыруу", "Transfers", "Transfer", "Ko'chirish"),
        PaidTool.WhAnalytics => Tr.T("Аналитика склада", "Кампа аналитикасы", "Warehouse analytics", "Depo analitiği", "Ombor tahlili"),
        PaidTool.WhShopCheck => Tr.T("Проверка магазина", "Дүкөндү текшерүү", "Shop check", "Mağaza kontrolü", "Do'konni tekshirish"),
        PaidTool.WhBulkImport => Tr.T("Массовая загрузка", "Массалык жүктөө", "Bulk import", "Toplu yükleme", "Ommaviy yuklash"),
        PaidTool.WhDuplicates => Tr.T("Дубли и варианты", "Кайталанмалар жана варианттар", "Duplicates and variants", "Tekrarlar ve varyantlar", "Takrorlar va variantlar"),
        PaidTool.WhArchive => Tr.T("Архив", "Архив", "Archive", "Arşiv", "Arxiv"),
        PaidTool.WhExpiry => Tr.T("Срок годности", "Жарамдуулук мөөнөтү", "Expiry dates", "Son kullanma tarihi", "Yaroqlilik muddati"),
        PaidTool.PriceCheck => Tr.T("Проверка цены", "Бааны текшерүү", "Price check", "Fiyat sorgulama", "Narxni tekshirish"),
        PaidTool.Employees => Tr.T("Сотрудники и доступы", "Кызматкерлер жана жеткиликтүүлүк", "Staff and access", "Personel ve erişim", "Xodimlar va ruxsatlar"),
        PaidTool.MenuSections => Tr.T("Разделы меню", "Менюнун бөлүмдөрү", "Menu sections", "Menü bölümleri", "Menyu bo'limlari"),
        PaidTool.DataTransfer => Tr.T("Перенос данных", "Маалыматты которуу", "Data transfer", "Veri aktarımı", "Ma'lumotlarni ko'chirish"),
        PaidTool.Export1C => Tr.T("Выгрузка в 1С", "1С'ке чыгаруу", "Export to 1C", "1C'ye aktarım", "1C ga eksport"),
        PaidTool.Operations => Tr.T("Операции: контроль смены и склада", "Операциялар: смена жана кампа көзөмөлү", "Operations: shift and stock control", "İşlemler: vardiya ve depo kontrolü", "Operatsiyalar: smena va ombor nazorati"),
        PaidTool.LabelPrinter => Tr.T("Принтер этикеток", "Этикетка принтери", "Label printer", "Etiket yazıcısı", "Yorliq printeri"),
        PaidTool.MultiScales => Tr.T("Несколько весов", "Бир нече тараза", "Several scales", "Birden çok tartı", "Bir nechta tarozi"),
        PaidTool.MenuRestock => Tr.T("Пополнение", "Толуктоо", "Restock", "Stok yenileme", "To'ldirish"),
        PaidTool.MenuAbc => Tr.T("ABC-анализ", "ABC-анализ", "ABC analysis", "ABC analizi", "ABC-tahlil"),
        PaidTool.MenuSalary => Tr.T("Зарплата", "Айлык", "Payroll", "Maaş", "Ish haqi"),
        PaidTool.MenuTimesheet => Tr.T("Табель", "Табель", "Timesheet", "Çizelge", "Tabel"),
        PaidTool.MenuShowcase => Tr.T("Онлайн-витрина", "Онлайн-витрина", "Online showcase", "Çevrimiçi vitrin", "Onlayn vitrina"),
        PaidTool.CustomerDisplay => Tr.T("Экран покупателя", "Сатып алуучунун экраны", "Customer display", "Müşteri ekranı", "Xaridor ekrani"),
        PaidTool.ParkedReceipts => Tr.T("Отложенные чеки", "Калтырылган чектер", "Held receipts", "Bekletilen fişler", "Kechiktirilgan cheklar"),
        _ => tool.ToString(),
    };

    /// <summary>Что даёт подключение — короткое «что делает» для окна «подключите» (без шаблонных фраз).</summary>
    public static string Benefit(PaidTool tool) => tool switch
    {
        PaidTool.PriceCheck => Tr.T("Покупатель или кассир узнаёт цену товара по штрихкоду или названию, не добавляя его в чек.",
            "Сатып алуучу же кассир товардын баасын штрихкод же аталышы боюнча чекке кошпой билет.",
            "A customer or cashier looks up a product's price by barcode or name without adding it to the receipt.",
            "Müşteri veya kasiyer ürünün fiyatını barkod veya adla fişe eklemeden öğrenir.",
            "Xaridor yoki kassir mahsulot narxini shtrix-kod yoki nomi bo'yicha chekka qo'shmasdan bilib oladi."),
        PaidTool.Employees => Tr.T("Роли, права и коды доступа сотрудников, QR-бейджи, памятка входа. Добавить сотрудника (до 3: владелец, администратор, кассир) можно и без подключения.",
            "Кызматкерлердин ролдору, укуктары жана кирүү коддору, QR-бейждер, кирүү эскертмеси. Кызматкер кошуу (3кө чейин: ээси, администратор, кассир) туташтырбай эле мүмкүн.",
            "Staff roles, permissions and access codes, QR badges, login sheet. Adding an employee (up to 3: owner, administrator, cashier) works without connecting.",
            "Personel rolleri, yetkileri ve erişim kodları, QR rozetleri, giriş notu. Personel eklemek (3'e kadar: sahip, yönetici, kasiyer) bağlanmadan da çalışır.",
            "Xodimlar rollari, huquqlari va kirish kodlari, QR-nishonlar, kirish eslatmasi. Xodim qo'shish (3 tagacha: egasi, administrator, kassir) ulanmasdan ham ishlaydi."),
        PaidTool.MenuSections => Tr.T("Скрыть из меню разделы, которыми вы не пользуетесь, и вернуть их обратно.",
            "Колдонбогон бөлүмдөрдү менюдан жашырып, кайра кайтаруу.",
            "Hide menu sections you do not use and bring them back.",
            "Kullanmadığınız menü bölümlerini gizleyin ve geri getirin.",
            "Foydalanmaydigan menyu bo'limlarini yashirish va qaytarish."),
        PaidTool.DataTransfer => Tr.T("Перенос товаров и клиентов из 1С, МойСклад, Poster, Excel и CSV: мастер узнаёт программу по столбцам. Резервная копия и восстановление базы работают всегда.",
            "Товарларды жана кардарларды 1С, МойСклад, Poster, Excel жана CSV'ден которуу: мастер программаны мамычалар боюнча таанат. Камдык көчүрмө жана базаны калыбына келтирүү ар дайым иштейт.",
            "Moving products and customers from 1C, MoySklad, Poster, Excel and CSV: the wizard recognises the program by its columns. Backup and database restore always work.",
            "Ürün ve müşterileri 1C, MoySklad, Poster, Excel ve CSV'den aktarma: sihirbaz programı sütunlardan tanır. Yedekleme ve veritabanı geri yükleme her zaman çalışır.",
            "Mahsulot va mijozlarni 1C, MoySklad, Poster, Excel va CSV dan ko'chirish: master dasturni ustunlar bo'yicha taniydi. Zaxira nusxa va bazani tiklash doim ishlaydi."),
        PaidTool.Export1C => Tr.T("Номенклатура, остатки, продажи, возвраты и приходы за период — в файл для 1С (Excel, CSV, CommerceML).",
            "Номенклатура, калдыктар, сатуулар, кайтаруулар жана кирешелер мезгил боюнча — 1С үчүн файлга (Excel, CSV, CommerceML).",
            "Nomenclature, stock, sales, returns and receipts for a period — into a file for 1C (Excel, CSV, CommerceML).",
            "Bir döneme ait ürün listesi, stok, satış, iade ve girişler — 1C için dosyaya (Excel, CSV, CommerceML).",
            "Davr uchun nomenklatura, qoldiq, sotuv, qaytarish va kirimlar — 1C uchun faylga (Excel, CSV, CommerceML)."),
        PaidTool.Operations => Tr.T("Слепой пересчёт кассы, автозакрытие смены в 23:59, ревизия вслепую, автоотметка в табеле и контроль удалений из чека (причина и бейдж старшего). Сохранённые настройки не пропадут.",
            "Кассаны сокур саноо, сменаны 23:59да автоматтык жабуу, сокур ревизия, табелге автоматтык белги жана чектен өчүрүүнү көзөмөлдөө (себеби жана улуунун бейджи). Сакталган жөндөөлөр жоголбойт.",
            "Blind cash count, automatic shift close at 23:59, blind stock count, automatic timesheet marks and control of removals from the receipt (reason and senior badge). Saved settings are kept.",
            "Kör kasa sayımı, 23:59'da vardiyanın otomatik kapanması, kör sayım, puantaja otomatik işaret ve fişten silme kontrolü (neden ve yetkili rozeti). Kayıtlı ayarlar silinmez.",
            "Kassani yashirin sanash, smenani 23:59 da avtomatik yopish, yashirin inventarizatsiya, tabelga avtomatik belgi va chekdan o'chirishni nazorat qilish (sabab va katta nishoni). Saqlangan sozlamalar yo'qolmaydi."),
        PaidTool.LabelPrinter => Tr.T("Принтер этикеток и ценников: печать этикеток со штрихкодом и ценой. Уже настроенный принтер продолжает работать.",
            "Этикетка жана баа белгилеринин принтери: штрихкоддуу жана баалуу этикеткаларды басуу. Мурда жөнгө салынган принтер иштей берет.",
            "Label and price tag printer: printing labels with a barcode and price. A printer that is already set up keeps working.",
            "Etiket ve fiyat etiketi yazıcısı: barkodlu ve fiyatlı etiket basımı. Önceden kurulmuş yazıcı çalışmaya devam eder.",
            "Yorliq va narx yorlig'i printeri: shtrix-kod va narxli yorliqlarni chop etish. Oldin sozlangan printer ishlashda davom etadi."),
        PaidTool.MultiScales => Tr.T("Несколько весов — в модуле «Этикетки и весы»: второе и следующие весы (например, в разных отделах), со своим адресом, товарами и отправкой PLU. Одни весы работают на «Старте» без подключения, уже настроенные весы продолжают работать.",
            "Бир нече тараза — «Этикеткалар жана тараза» модулунда: экинчи жана кийинки таразалар (мисалы, ар кайсы бөлүмдө), өз дареги, товарлары жана PLU жөнөтүүсү менен. «Старт» тарифинде бир тараза туташтырбай эле иштейт, мурда жөнөтүлгөн таразалар иштей берет.",
            "Several scales are in the “Labels and scales” module: a second and further scales (for example in different departments), each with its own address, products and PLU sending. One scale works on “Start” without connecting, and scales already set up keep working.",
            "Birden çok tartı «Etiketler ve tartı» modülündedir: ikinci ve sonraki tartılar (örneğin farklı reyonlarda), her birinin kendi adresi, ürünleri ve PLU gönderimi vardır. «Start» tarifesinde tek tartı bağlamadan çalışır, önceden kurulu tartılar çalışmaya devam eder.",
            "Bir nechta tarozi «Yorliqlar va tarozi» modulida: ikkinchi va keyingi tarozilar (masalan, turli bo'limlarda), har birining o'z manzili, tovarlari va PLU yuborishi bor. «Start» tarifida bitta tarozi ulanmasdan ishlaydi, oldin sozlangan tarozilar ishlashda davom etadi."),
        PaidTool.MenuRestock => Tr.T("Подсказки, что и сколько заказать поставщику по остаткам и продажам, и заказ в один шаг.",
            "Калдыктар жана сатуулар боюнча жеткирүүчүгө эмнени жана канча буйрутма берүүнү сунуштайт, бир кадамда буйрутма.",
            "Hints on what and how much to order from a supplier based on stock and sales, and ordering in one step.",
            "Stok ve satışlara göre tedarikçiden ne kadar sipariş edileceği önerileri ve tek adımda sipariş.",
            "Qoldiq va sotuvlarga qarab yetkazib beruvchidan nima va qancha buyurtma berishni tavsiya qiladi, bir qadamda buyurtma."),
        PaidTool.MenuAbc => Tr.T("ABC-анализ товаров: какие позиции приносят основную выручку и прибыль.",
            "Товарлардын ABC-талдоосу: кайсы позициялар негизги түшүм жана пайда берет.",
            "ABC analysis of products: which items bring most of the revenue and profit.",
            "Ürünlerin ABC analizi: hangi kalemler cironun ve kârın çoğunu getirir.",
            "Mahsulotlarning ABC-tahlili: qaysi pozitsiyalar asosiy tushum va foyda keltiradi."),
        PaidTool.MenuSalary => Tr.T("Расчёт зарплаты сотрудников по сменам, ставке и процентам с продаж.",
            "Кызматкерлердин айлыгын сменалар, ставка жана сатуудан пайыз боюнча эсептөө.",
            "Employee payroll by shifts, rate and sales percentage.",
            "Personel maaşının vardiya, oran ve satış yüzdesine göre hesabı.",
            "Xodimlar ish haqini smenalar, stavka va sotuvdan foiz bo'yicha hisoblash."),
        PaidTool.MenuTimesheet => Tr.T("Табель: отметки сотрудников по дням и итоги по сменам.",
            "Табель: кызматкерлердин күндөр боюнча белгилери жана сменалардын жыйынтыгы.",
            "Timesheet: daily staff marks and shift totals.",
            "Çizelge: günlük personel işaretleri ve vardiya toplamları.",
            "Tabel: xodimlarning kunlik belgilari va smena yakunlari."),
        PaidTool.MenuShowcase => Tr.T("Заказы покупателей с сайта-витрины и из Telegram-бота и настройки витрины (адрес, WhatsApp).",
            "Витрина сайтынан жана Telegram-боттон келген заказдар жана витринанын жөндөөлөрү (дарек, WhatsApp).",
            "Customer orders from the showcase website and the Telegram bot, and showcase settings (address, WhatsApp).",
            "Vitrin sitesinden ve Telegram botundan gelen siparişler ve vitrin ayarları (adres, WhatsApp).",
            "Vitrina saytidan va Telegram-botdan buyurtmalar va vitrina sozlamalari (manzil, WhatsApp)."),
        PaidTool.CustomerDisplay => Tr.T("Второй экран для покупателя: товары, сумма и оплата видны ему во время продажи. Настройки экрана сохранены и вернутся после подключения.",
            "Сатып алуучу үчүн экинчи экран: сатуу учурунда товарлар, сумма жана төлөм ага көрүнөт. Экрандын жөндөөлөрү сакталган, туташтыргандан кийин кайтат.",
            "A second screen for the customer: items, total and payment are visible to them during the sale. The screen settings are kept and come back once connected.",
            "Müşteri için ikinci ekran: satış sırasında ürünler, tutar ve ödeme görünür. Ekran ayarları saklanır, bağlanınca geri gelir.",
            "Xaridor uchun ikkinchi ekran: sotuv vaqtida mahsulotlar, summa va to'lov unga ko'rinadi. Ekran sozlamalari saqlangan, ulangandan keyin qaytadi."),
        PaidTool.ParkedReceipts => Tr.T("Отложить чек и вернуться к нему позже, список отложенных, напоминания должникам. Уже отложенные чеки остаются доступны.",
            "Чекти калтырып, кийин кайтуу, калтырылгандардын тизмеси, карызкорлорго эскертмелер. Мурда калтырылган чектер жеткиликтүү калат.",
            "Hold a receipt and come back to it later, the list of held receipts, reminders to debtors. Receipts already held stay available.",
            "Fişi bekletip sonra dönme, bekletilenler listesi, borçlulara hatırlatma. Önceden bekletilen fişler erişilebilir kalır.",
            "Chekni kechiktirib keyin qaytish, kechiktirilganlar ro'yxati, qarzdorlarga eslatmalar. Oldin kechiktirilgan cheklar mavjud qoladi."),
        _ => Tr.T("Склад Pro: штрихкоды и ценники, ревизия, перемещение между точками, аналитика склада, проверка магазина, массовая загрузка, объединение дублей, архив и сроки годности. Список и приёмка товаров и списание остаются бесплатными.",
            "Склад Pro: штрихкоддор жана баа белгилери, ревизия, түйүндөр ортосунда жылдыруу, кампа аналитикасы, дүкөндү текшерүү, массалык жүктөө, кайталанмаларды бириктирүү, архив жана жарамдуулук мөөнөттөрү. Товарлардын тизмеси, кабыл алуу жана чыгымдоо акысыз калат.",
            "Warehouse Pro: barcodes and price tags, stock counts, transfers between points, warehouse analytics, shop check, bulk import, merging duplicates, archive and expiry dates. The product list, receiving and write-offs stay free.",
            "Depo Pro: barkodlar ve fiyat etiketleri, sayım, noktalar arası transfer, depo analitiği, mağaza kontrolü, toplu yükleme, tekrarları birleştirme, arşiv ve son kullanma tarihleri. Ürün listesi, mal kabul ve zayiat ücretsiz kalır.",
            "Ombor Pro: shtrix-kodlar va narx yorliqlari, inventarizatsiya, nuqtalar o'rtasida ko'chirish, ombor tahlili, do'konni tekshirish, ommaviy yuklash, takrorlarni birlashtirish, arxiv va yaroqlilik muddatlari. Mahsulotlar ro'yxati, qabul va hisobdan chiqarish bepul qoladi."),
    };
    // ───────────── 2026-12-11: плитки Маркетплейса вместо пункта «Доп. функции» ─────────────

    /// <summary>Как плитка (функция) ведёт себя на «Старте», «Мини», «Своё»: Base — база, бесплатна; Module — платный модуль сервера (цена только с сервера);
    /// StandardOnly — отдельного модуля у сервера нет, функция только в «Стандарте» (или в «Своё»).</summary>
    public enum CardRule { Base, Module, StandardOnly }

    private static readonly Dictionary<string, (CardRule Rule, string? Module)> Cards = new(StringComparer.OrdinalIgnoreCase)
    {
        // бывшие пункты «Доп. функции» (у каждого своя плитка); модуль — самый близкий по смыслу из 11 серверных (Умару уточнить)
        ["day_summary"] = (CardRule.Module, FuncModuleIds.AnalyticsPro),
        ["import_goods"] = (CardRule.Module, DataTransferModule), // 2026-12-11: «Перенос данных» — модуль data_transfer (тот же, что у входа в Настройках → Операции)
        ["import_clients"] = (CardRule.Module, DataTransferModule),
        ["import_invoice"] = (CardRule.Module, DataTransferModule),
        ["price_calc"] = (CardRule.Module, FuncModuleIds.KassaPlus),
        ["cart_removals"] = (CardRule.Module, FuncModuleIds.AnalyticsPro),
        ["site_orders"] = (CardRule.Module, FuncModuleIds.OnlineStore),
        ["site_settings"] = (CardRule.Module, FuncModuleIds.OnlineStore),
        // функции без модуля-функции: платные на «Старте», цена и подключение — по своему коду модуля на сервере (когда он появится)
        ["payment_qr"] = (CardRule.Module, "payment_qr"),
        ["receipt_link"] = (CardRule.Module, "receipt_link"),
        ["promotions"] = (CardRule.Module, "promotions"),
        ["coupons"] = (CardRule.Module, "coupons"),
        ["onec_export"] = (CardRule.Module, Export1CModule), // 2026-12-11: «Выгрузить в 1С» — модуль export_1c
        ["bot_seller"] = (CardRule.Module, FuncModuleIds.OnlineStore),
        ["bot_bargain"] = (CardRule.Module, FuncModuleIds.OnlineStore),
        // у сервера такого модуля нет — только «Стандарт» или «Своё»
        ["shop_qr"] = (CardRule.StandardOnly, null),
        ["client_mailing"] = (CardRule.StandardOnly, null),
        // местные бесплатные модули (на сервере модуля нет): на «Старте» новые не ставятся, уже включённые продолжают работать (настройки клиентов не трогаем)
        [ModuleIds.CarcassYield] = (CardRule.StandardOnly, null),
        [ModuleIds.PluCatalog] = (CardRule.StandardOnly, null),
        [ModuleIds.HeaderCash] = (CardRule.StandardOnly, null),
        // база — бесплатна на любом тарифе
        ["esf"] = (CardRule.Base, null),
        ["ekassa"] = (CardRule.Base, null),
        ["stock_scan"] = (CardRule.Base, null),
        ["stock_turnover"] = (CardRule.Base, null), // 2026-12-17: «Отчёт по ТМЗ» — встроенная функция владельца, без доплаты
        ["fill_base"] = (CardRule.Base, null),
    };

    /// <summary>Правило плитки по коду (без «module:»); null — для этой плитки нашего правила нет (её состояние решает сервер или сама плитка).</summary>
    public static CardRule? RuleOf(string code) => Cards.TryGetValue(code, out var c) ? c.Rule : null;

    /// <summary>Модуль сервера, который открывает плитку (код функции или модуля); null — база или «только Стандарт».</summary>
    public static string? CardModule(string code) => Cards.TryGetValue(code, out var c) ? c.Module : null;

    /// <summary>Все коды плиток с правилом (для проверок полноты).</summary>
    public static IReadOnlyCollection<string> CardCodes => Cards.Keys;

    /// <summary>Сервер предлагает модуль плитки (есть что подключать): модуль-функция пришёл в users/func-modules/, остальные — в каталоге компании или с ценой в public/modules.</summary>
    public static bool CardBuyable(string code)
    {
        if (CardModule(code) is not { } module)
            return false;
        return FuncModuleIds.IsFunc(module)
            ? FuncModules.Snapshot?.Item(module) is not null
            : CompanyModules.Snapshot?.Knows(module) == true || PublicModules.PriceOf(module) is not null;
    }

    /// <summary>Модуль плитки включён (с правилами «Старта»: льгота «по старым условиям» не считается).</summary>
    public static bool CardModuleOn(string code)
    {
        if (CardModule(code) is not { } module)
            return false;
        return FuncModuleIds.IsFunc(module) ? FuncModuleAccess.IsOn(module) : CompanyModules.IsOn(module, false);
    }

    /// <summary>Цена модуля плитки в месяц — только с сервера; null — сервер цену не прислал.</summary>
    public static decimal? CardPrice(string code)
    {
        if (CardModule(code) is not { } module)
            return null;
        return FuncModuleIds.IsFunc(module) ? FuncModules.Snapshot?.Item(module)?.Price : PublicModules.PriceOf(module);
    }

    /// <summary>Функция плитки открыта: «Стандарт» и любой тариф, где платное входит; база; подключённый модуль. «Только Стандарт» на «Старте» закрыта.
    /// Платный модуль, которого сервер не предлагает (купить нечего), не закрываем — как остальные инструменты.</summary>
    public static bool CardOpen(string code)
    {
        if (AppMode.OwnerSectionsInKassa || !TariffGate.PaidOnlyIfBought) // 2026-12-26 (Б2): программа владельца — по тому же правилу, что касса
            return true;
        return RuleOf(code) switch
        {
            CardRule.StandardOnly => false,
            CardRule.Module => !CardBuyable(code) || CardModuleOn(code),
            _ => true,
        };
    }
}
