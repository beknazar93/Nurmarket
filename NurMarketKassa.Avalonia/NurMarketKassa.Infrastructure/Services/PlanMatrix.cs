using System.Globalization;

namespace NurMarketKassa.Services;

/// <summary>2026-12-11 (решения владельца 11.12): сравнение «Старт / Стандарт» и список «Подключённые доп. услуги» в окне тарифа строятся из того же источника, что и замки:
/// <see cref="PaidTools"/> (инструменты и плитки Маркетплейса → модуль сервера), база (бесплатное на «Старте»), цены и сроки — только из ответа сервера (users/func-modules/, public/modules).
/// Своих цен здесь нет. Проверка «таблица не разошлась с кодом» — PlanMatrixTests: каждый инструмент и каждая плитка с правилом должны стоять в какой-то строке.</summary>
public static class PlanMatrix
{
    public enum Kind { Base, Paid, StandardOnly, Text }

    /// <summary>Строка таблицы. <paramref name="Modules"/> — коды модулей сервера или плиток (цена — по первому, у которого она есть);
    /// <paramref name="Tools"/> — инструменты кассы с замком, которые входят в строку; <paramref name="Cards"/> — плитки Маркетплейса, которые входят в строку.</summary>
    public sealed record Row(string Feature, Kind Kind, string[] Modules, PaidTool[] Tools, string[] Cards, string? StartText = null, string? StandardText = null);

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static readonly PaidTool[] WarehouseTools =
    [
        PaidTool.WhBarcodes, PaidTool.WhRevision, PaidTool.WhMovements, PaidTool.WhAnalytics, PaidTool.WhShopCheck,
        PaidTool.WhBulkImport, PaidTool.WhDuplicates, PaidTool.WhArchive, PaidTool.WhExpiry,
    ];

    /// <summary>Все строки таблицы в порядке показа: сначала база, потом платные модули, потом то, что только в «Стандарте», в конце сотрудники.</summary>
    public static IReadOnlyList<Row> Rows() =>
    [
        new(T("Продажи, чеки, возвраты, печать", "Сатуу, чектер, кайтаруу, басып чыгаруу", "Sales, receipts, returns, printing", "Satış, fişler, iadeler, yazdırma", "Sotuv, cheklar, qaytarish, chop etish"), Kind.Base, [], [], []),
        // 2026-12-13: «Списание» на складе бесплатно с 12.12 (аудит 12.12, п. 6) — в таблице тарифа его не было видно.
        new(T("Товары (с созданием товара), приёмка и списание", "Товарлар (товар түзүү менен), кабыл алуу жана чыгымдоо", "Products (with creating a product), receiving and write-offs", "Ürünler (ürün oluşturma dahil), mal kabul ve zayiat", "Mahsulotlar (mahsulot yaratish bilan), qabul va hisobdan chiqarish"), Kind.Base, [], [], []),
        new(T("Продажа в долг, оплата долга, список должников", "Карызга сатуу, карыз төлөө, карыздарлар тизмеси", "Sales on credit, debt payments, debtor list", "Veresiye satış, borç ödemesi, borçlu listesi", "Qarzga sotuv, qarz to'lovi, qarzdorlar ro'yxati"), Kind.Base, [], [], []),
        new(T("Клиенты (база)", "Кардарлар (база)", "Customers (the base)", "Müşteriler (temel)", "Mijozlar (baza)"), Kind.Base, [], [], []),
        new(T("Продажи и финансы, X- и Z-отчёт, внесение и изъятие, расход, закрытие смены", "Сатуулар жана каржы, X- жана Z-отчёт, акча салуу жана алуу, чыгым, сменаны жабуу", "Sales and finance, the X- and Z-report, cash in and out, expenses, closing the shift", "Satışlar ve finans, X ve Z raporu, para girişi ve çıkışı, gider, vardiya kapatma", "Sotuvlar va moliya, X- va Z-hisobot, kirim va chiqim, xarajat, smenani yopish"), Kind.Base, [], [], []),

        new(T("Склад: штрихкоды, ревизия, аналитика склада, проверка магазина, массовая загрузка, дубли, архив, сроки годности", "Кампа: штрихкоддор, ревизия, кампа аналитикасы, дүкөндү текшерүү, массалык жүктөө, кайталанмалар, архив, жарактуулук мөөнөттөрү",
            "Warehouse: barcodes, stock counts, warehouse analytics, shop check, bulk import, duplicates, archive, expiry dates", "Depo: barkodlar, sayım, depo analitiği, mağaza kontrolü, toplu yükleme, tekrarlar, arşiv, son kullanma tarihleri",
            "Ombor: shtrix-kodlar, inventarizatsiya, ombor tahlili, do'konni tekshirish, ommaviy yuklash, takrorlar, arxiv, yaroqlilik muddatlari"),
            Kind.Paid, [FuncModuleIds.StockPro], WarehouseTools, []),
        new(T("Закупки: заказы поставщикам, быстрая приёмка, консигнация", "Сатып алуулар: жеткирүүчүлөргө буйрутма, тез кабыл алуу, консигнация", "Purchasing: supplier orders, quick receiving, consignment", "Satın alma: tedarikçi siparişleri, hızlı kabul, konsinye", "Xaridlar: yetkazib beruvchilarga buyurtma, tez qabul, konsignatsiya"), Kind.Paid, [FuncModuleIds.Purchasing], [PaidTool.MenuRestock], []),
        new(T("Филиалы и перемещение товара", "Филиалдар жана товар жылдыруу", "Branches and stock transfers", "Şubeler ve stok transferi", "Filiallar va tovar ko'chirish"), Kind.Paid, [FuncModuleIds.Branches], [], []),
        new(T("Весы, этикетки и ценники", "Тараза, этикеткалар жана баа белгилери", "Scales, labels and price tags", "Tartı, etiketler ve fiyat etiketleri", "Tarozi, yorliqlar va narx yorliqlari"), Kind.Paid, [FuncModuleIds.LabelsScales], [PaidTool.LabelPrinter, PaidTool.MultiScales], [],
            // 2026-12-12 (решение владельца): на «Старте» одни весы — без покупки; несколько весов, этикетки и ценники — модуль «Этикетки и весы». В ячейке «Старт» цена модуля с сервера идёт после этой подписи.
            StartText: T("1 весы ✓; несколько весов, этикетки и ценники — ", "1 тараза ✓; бир нече тараза, этикеткалар жана баа белгилери — ", "1 scale ✓; several scales, labels and price tags — ", "1 tartı ✓; birden çok tartı, etiketler ve fiyat etiketleri — ", "1 ta tarozi ✓; bir nechta tarozi, yorliqlar va narx yorliqlari — ")),
        new(T("Расширенные итоги смены, итог дня, ABC, «Удалено из чека», отчёты в Word и Excel", "Кеңейтилген смена жыйынтыктары, күндүн жыйынтыгы, ABC, «Чектен алынгандар», Word жана Excel отчёттору", "Extended shift totals, day summary, ABC, “Removed from receipt”, Word and Excel reports", "Genişletilmiş vardiya toplamları, gün özeti, ABC, «Fişten çıkarılanlar», Word ve Excel raporları", "Kengaytirilgan smena yakunlari, kun yakuni, ABC, «Chekdan olib tashlanganlar», Word va Excel hisobotlari"),
            Kind.Paid, [FuncModuleIds.AnalyticsPro], [PaidTool.MenuAbc], [MarketplaceCards.DaySummary, MarketplaceCards.CartRemovals]),
        new(T("Клиенты: бонусы и программа лояльности", "Кардарлар: бонустар, ишенимдүүлүк, кардарлар файлдан", "Customers: bonuses, loyalty, customers from a file", "Müşteriler: bonus, sadakat, dosyadan müşteriler", "Mijozlar: bonuslar, sodiqlik, fayldan mijozlar"), Kind.Paid, [FuncModuleIds.ClientsLoyalty], [], []),
        new(T("Полный учёт долгов и напоминания должникам", "Карыздарды толук эсептөө жана карызкорлорго эскертмелер", "Full debt tracking and reminders to debtors", "Tam borç takibi ve borçlulara hatırlatma", "Qarzlarni to'liq hisobga olish va qarzdorlarga eslatmalar"), Kind.Paid, [FuncModuleIds.DebtsPro], [PaidTool.ParkedReceipts], []),
        new(T("Табель и зарплата сотрудников", "Кызматкерлердин табели жана айлыгы", "Staff timesheet and salary", "Personel puantajı ve maaşı", "Xodimlar tabeli va ish haqi"), Kind.Paid, [FuncModuleIds.StaffPay], [PaidTool.MenuSalary, PaidTool.MenuTimesheet], []),
        new(T("ИИ-советник Нур", "Нур ЖИ кеңешчиси", "The Nur AI advisor", "Nur yapay zekâ danışmanı", "Nur SI maslahatchisi"), Kind.Paid, [FuncModuleIds.AiNur], [], []),
        new(T("Сайт магазина, заказы с сайта, Telegram-бот и бот-продавец", "Дүкөндүн сайты, сайттан заказдар, Telegram-бот жана бот-сатуучу", "The shop website, website orders, the Telegram bot and the seller bot", "Mağaza sitesi, site siparişleri, Telegram botu ve satıcı bot", "Do'kon sayti, saytdan buyurtmalar, Telegram-bot va bot-sotuvchi"),
            Kind.Paid, [FuncModuleIds.OnlineStore], [PaidTool.MenuShowcase], [MarketplaceCards.SiteOrders, MarketplaceCards.SiteSettings, MarketplaceCards.BotSeller, MarketplaceCards.BotBargain]),
        new(T("Касса Плюс: проверка цены, калькуляция, экран покупателя, телефон как сканер", "Касса Плюс: бааны текшерүү, калькуляция, сатып алуучунун экраны, телефон сканер катары", "Till Plus: price check, pricing calculator, customer display, phone as a scanner", "Kasa Plus: fiyat sorgulama, hesaplama, müşteri ekranı, tarayıcı olarak telefon", "Kassa Plus: narxni tekshirish, kalkulyatsiya, xaridor ekrani, telefon skaner sifatida"),
            Kind.Paid, [FuncModuleIds.KassaPlus], [PaidTool.PriceCheck, PaidTool.CustomerDisplay], [MarketplaceCards.PriceCalc]),
        new(T("Перенос данных: товары, клиенты и накладные из файла и из других программ", "Маалыматтарды которуу: товарлар, кардарлар жана накладныйлар файлдан жана башка программалардан", "Data transfer: products, customers and invoices from a file and from other programs", "Veri aktarımı: dosyadan ve başka programlardan ürünler, müşteriler ve faturalar", "Ma'lumotlarni ko'chirish: fayldan va boshqa dasturlardan mahsulotlar, mijozlar va yuk xatlari"),
            Kind.Paid, [PaidTools.DataTransferModule], [PaidTool.DataTransfer], [MarketplaceCards.ImportGoods, MarketplaceCards.ImportClients, MarketplaceCards.ImportInvoice]),
        new(T("Выгрузка в 1С", "1Ске чыгаруу", "Export to 1C", "1C'ye aktarım", "1C ga eksport"), Kind.Paid, [PaidTools.Export1CModule], [PaidTool.Export1C], [MarketplaceCards.OneCExport]),
        new(T("Роли, доступы и коды сотрудников", "Кызматкерлердин ролдору, жеткиликтүүлүгү жана коддору", "Employee roles, access rights and codes", "Personel rolleri, yetkileri ve kodları", "Xodimlar rollari, huquqlari va kodlari"), Kind.Paid, [PaidTools.StaffAccessModule], [PaidTool.Employees], []),
        new(T("Разделы меню", "Менюнун бөлүмдөрү", "Menu sections", "Menü bölümleri", "Menyu bo'limlari"), Kind.Paid, [PaidTools.MenuSectionsModule], [PaidTool.MenuSections], []),
        new(T("Операции: слепой пересчёт, автозакрытие смены, ревизия вслепую, автотабель, контроль удалений", "Операциялар: сокур эсептөө, сменаны автожабуу, сокур ревизия, автотабель, өчүрүүнү көзөмөлдөө", "Operations: blind count, automatic shift closing, blind stock count, auto timesheet, removal control", "İşlemler: kör sayım, vardiyayı otomatik kapatma, kör envanter, otomatik puantaj, silme kontrolü", "Operatsiyalar: yashirin sanash, smenani avtomatik yopish, yashirin inventarizatsiya, avtotabel, o'chirishni nazorat qilish"), Kind.Paid, [PaidTools.OperationsModule], [PaidTool.Operations], []),
        new(T("Конструктор акций", "Акциялар конструктору", "Promotion builder", "Kampanya oluşturucu", "Aksiya konstruktori"), Kind.Paid, [MarketplaceCards.Promotions], [], [MarketplaceCards.Promotions]),
        new(T("Скидочные купоны (на «Стандарте» бесплатно)", "Арзандатуу купондору («Стандартта» акысыз)", "Discount coupons (free on “Standard”)", "İndirim kuponları («Standart»ta ücretsiz)", "Chegirma kuponlari («Standart»da bepul)"), Kind.Paid, [MarketplaceCards.Coupons], [], [MarketplaceCards.Coupons]),
        new(T("QR на сумму чека", "Чектин суммасына QR", "QR with the receipt amount", "Fiş tutarlı QR", "Chek summasi bilan QR"), Kind.Paid, [MarketplaceCards.PaymentQr], [], [MarketplaceCards.PaymentQr]),
        new(T("Красивый электронный чек по QR", "QR аркылуу кооз электрондук чек", "Nice e-receipt by QR", "QR ile güzel e-fiş", "QR orqali chiroyli elektron chek"), Kind.Paid, [MarketplaceCards.ReceiptLink], [], [MarketplaceCards.ReceiptLink]),

        new(T("QR магазина на чеке и ценнике", "Чекте жана баа белгисинде дүкөндүн QRу", "Shop QR on the receipt and price tag", "Fişte ve etikette mağaza QR'ı", "Chekda va narx belgisida do'kon QRi"), Kind.StandardOnly, [], [], [MarketplaceCards.ShopQr]),
        new(T("Рассылки клиентам в WhatsApp", "Кардарларга WhatsApp жөнөтмөлөрү", "WhatsApp mailings to customers", "Müşterilere WhatsApp toplu mesajı", "Mijozlarga WhatsApp xabarnomalari"), Kind.StandardOnly, [], [], [MarketplaceCards.ClientMailing]),
        // 2026-12-19: «Выход мяса» убран из строки и списка модулей — старая локальная модель мяса скрыта у всех по решению владельца
        new(T("PLU в каталоге, сумма кассы наверху", "Каталогдо PLU, кассадагы сумма жогоруда", "PLU in the catalog, cash in the till at the top", "Katalogda PLU, kasadaki tutar üstte", "Katalogda PLU, kassadagi summa tepada"), Kind.StandardOnly, [], [], [ModuleIds.PluCatalog, ModuleIds.HeaderCash]),

        new(T("Сотрудники", "Кызматкерлер", "Employees", "Personel", "Xodimlar"), Kind.Text, [], [], [],
            StartText: T("до 3 (1 владелец, 1 администратор, 1 кассир), доступы — платно", "3кө чейин (1 ээси, 1 администратор, 1 кассир), жеткиликтүүлүк — акылуу", "up to 3 (1 owner, 1 administrator, 1 cashier), access rights — paid", "en fazla 3 (1 sahip, 1 yönetici, 1 kasiyer), yetkiler — ücretli", "3 tagacha (1 egasi, 1 administrator, 1 kassir), huquqlar — pullik"),
            StandardText: T("больше", "көбүрөөк", "more", "daha fazla", "ko'proq")),
    ];

    /// <summary>Цена модуля в месяц с сервера (модуль-функция — из users/func-modules/, остальное — из public/modules); null — сервер цену не прислал.</summary>
    public static decimal? PriceOf(string moduleOrCode) =>
        FuncModuleIds.IsFunc(moduleOrCode) ? FuncModules.Snapshot?.Item(moduleOrCode)?.Price : PublicModules.PriceOf(moduleOrCode);

    /// <summary>«100 сом/мес» — цена в месяц без плюса.</summary>
    public static string MonthlyLabel(decimal amount) =>
        $"{amount.ToString("0.##", CultureInfo.InvariantCulture)} {TariffGate.CurrencyWord}" + T("/мес", "/ай", "/mo", "/ay", "/oy");

    /// <summary>«+100 сом/мес» (цена с сервера) или «Платно — цена уточняется», если сервер цену не прислал.</summary>
    public static string PaidLabel(decimal? monthly) => monthly is { } m
        ? "+" + MonthlyLabel(m)
        : T("Платно — цена уточняется", "Акылуу — баасы тактылануу", "Paid — price to be confirmed", "Ücretli — fiyat netleşiyor", "Pullik — narx aniqlanmoqda");

    /// <summary>2026-12-13: цена строки в месяц с сервера («+N сом/мес» или «Платно — цена уточняется») — для экрана «Ваш тариф «Старт»» (StartPlanOverview).</summary>
    public static string PriceLabel(Row row) => PaidLabel(row.Modules.Select(PriceOf).FirstOrDefault(p => p is not null));

    /// <summary>Ячейка «Старт»: «✓» у базы, «+N сом/мес» / «Платно — цена уточняется» у платных, пометка у того, что только в «Стандарте».</summary>
    public static string StartCell(Row row) => row.Kind switch
    {
        Kind.Base => "✓",
        Kind.Paid => (row.StartText ?? "") + PaidLabel(row.Modules.Select(PriceOf).FirstOrDefault(p => p is not null)), // 2026-12-12: у строки весов перед ценой — «1 весы ✓; …»
        Kind.StandardOnly => T("только «Стандарт»", "«Стандарт» гана", "“Standard” only", "yalnızca «Standart»", "faqat «Standart»"),
        _ => row.StartText ?? "",
    };

    /// <summary>2026-12-11 (владелец про «Своё»): строка таблицы подключена в компании (модуль-функция или модуль реестра включён).</summary>
    public static bool RowConnected(Row row) =>
        row.Modules.Any(m => FuncModuleIds.IsFunc(m) ? FuncModuleAccess.IsOn(m) : CompanyModules.IsOn(m, false));

    /// <summary>2026-12-11: ячейка «Своё» = база + «по выбору»: «✓» у базы; у платного — «✓ подключено» или «по выбору: +N сом/мес» (цена с сервера, нет — «Платно — цена уточняется»);
    /// то, чего отдельным модулем нет, — «пока нет в сборке» (честно, без обещаний); сотрудники — как на «Старте».</summary>
    public static string CustomCell(Row row) => row.Kind switch
    {
        Kind.Base => "✓",
        Kind.Paid => RowConnected(row)
            ? "✓ " + T("подключено", "туташтырылган", "connected", "bağlı", "ulangan")
            : T("по выбору: ", "тандоо боюнча: ", "your choice: ", "seçiminize göre: ", "tanlovingiz bo'yicha: ") + PaidLabel(row.Modules.Select(PriceOf).FirstOrDefault(p => p is not null)),
        Kind.StandardOnly => T("пока нет в сборке", "азырынча жыйнакта жок", "not in the build yet", "henüz yapıda yok", "hozircha to'plamda yo'q"),
        _ => row.StartText ?? "",
    };

    /// <summary>2026-12-11: подключённые модули-функции с ценой в месяц с сервера — для итога «основа + функции» на «Своё» (нет цены — Monthly = null).</summary>
    public static IReadOnlyList<CustomPlanBuild.Item> ConnectedModuleItems() =>
        FuncModules.Snapshot?.Items.Where(m => FuncModuleIds.IsFunc(m.Id) && FuncModuleAccess.IsOn(m.Id)).Select(m => new CustomPlanBuild.Item(m.Name, m.Price)).ToList()
        ?? new List<CustomPlanBuild.Item>();

    /// <summary>Ячейка «Стандарт»: «✓» (входит в тариф) или своя подпись.</summary>
    public static string StandardCell(Row row) => row.Kind == Kind.Text ? row.StandardText ?? "" : "✓";

    /// <summary>Подпись строки «Подключённые доп. услуги»: название и подробности (цена в месяц с сервера, срок, «входит в тариф»).</summary>
    public sealed record ConnectedService(string Name, string Detail);

    private static string Day(DateTimeOffset d) => d.ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    private static string Title(string slug) => slug switch
    {
        "loyalty" => T("Программа лояльности", "Лоялдуулук программасы", "Loyalty program", "Sadakat programı", "Sodiqlik dasturi"),
        "timesheet" => T("Табель", "Табель", "Timesheet", "Çizelge", "Tabel"),
        "analytics" => T("Аналитика склада", "Кампа аналитикасы", "Warehouse analytics", "Depo analitiği", "Ombor tahlili"),
        "pricetag" => T("Печать ценников", "Баа белгилерин басып чыгаруу", "Price tag printing", "Fiyat etiketi baskısı", "Narx yorliqlarini chop etish"),
        "bulktag" => T("Массовая печать ценников", "Баа белгилерин топтоп басып чыгаруу", "Bulk price tag printing", "Toplu fiyat etiketi baskısı", "Narx yorliqlarini ommaviy chop etish"),
        "labeleditor" => T("Редактор этикетки", "Этикетка редактору", "Label editor", "Etiket düzenleyici", "Yorliq muharriri"),
        "scales" => T("Весы", "Тараза", "Scales", "Tartı", "Tarozi"),
        "export" => T("Отчёты в Word и Excel", "Word жана Excel отчёттору", "Reports to Word and Excel", "Word ve Excel raporları", "Word va Excel hisobotlari"),
        "telegram" => T("Телеграм-бот владельца", "Ээсинин телеграм-боту", "Owner's Telegram bot", "Sahibin Telegram botu", "Egasi uchun Telegram-bot"),
        "shiftstats" => T("Расширенные итоги смены", "Кеңейтилген смена жыйынтыктары", "Extended shift totals", "Genişletilmiş vardiya toplamları", "Kengaytirilgan smena yakunlari"),
        "language" => T("Языковой пакет", "Тил пакети", "Language pack", "Dil paketi", "Til paketi"),
        "repair" => T("Ремонт и сервис", "Оңдоо жана тейлөө", "Repair and service", "Tamir ve servis", "Ta'mir va servis"),
        "trade_in" => T("Trade-in / скупка", "Trade-in / сатып алуу", "Trade-in / buy-back", "Trade-in / geri alım", "Trade-in / sotib olish"),
        _ => slug,
    };

    /// <summary>«Подключённые доп. услуги»: реально включённые модули-функции (с ценой в месяц с сервера и сроком) и старые дополнения, если они ещё активны. Пусто — ничего не подключено.
    /// На «Стандарте» входящие в тариф помечены «входит в тариф».</summary>
    public static IReadOnlyList<ConnectedService> ConnectedServices()
    {
        var list = new List<ConnectedService>();
        var included = T("входит в тариф", "тарифке кирет", "included in the plan", "tarifeye dahil", "tarifga kiradi");
        if (FuncModules.Snapshot is { } snap)
        {
            foreach (var m in snap.Items.Where(m => FuncModuleIds.IsFunc(m.Id) && FuncModuleAccess.IsOn(m.Id)))
            {
                var parts = new List<string>();
                var byPlan = TariffGate.AllIncludedInPlan && (m.FreeOnPlan || string.Equals(m.Source, "default", StringComparison.OrdinalIgnoreCase));
                if (byPlan)
                    parts.Add(included);
                else if (m.Price is { } price)
                    parts.Add(MonthlyLabel(price));
                if (m.Until is { } until)
                    parts.Add(T("до ", "чейин ", "until ", "tarihine kadar ", "gacha ") + Day(until));
                list.Add(new ConnectedService(m.Name, string.Join(" · ", parts)));
            }
        }
        // старые дополнения («kassa-…», ключ, пробный период, поддержка) — только пока они активны
        foreach (var slug in ServerAddons.Slugs.Where(s => ServerAddons.GrantedSource(s) is not null))
        {
            var parts = new List<string>();
            if (ServerAddons.SourceLabel(ServerAddons.GrantedSource(slug)) is { Length: > 0 } source)
                parts.Add(source);
            if (ServerAddons.GrantedUntil(slug) is { } until)
                parts.Add(T("до ", "чейин ", "until ", "tarihine kadar ", "gacha ") + until.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture));
            list.Add(new ConnectedService(Title(slug), string.Join(" · ", parts)));
        }
        return list;
    }

    /// <summary>Пустой список «Подключённые доп. услуги».</summary>
    public static string NothingConnected => T("Ничего не подключено", "Эч нерсе туташтырылган эмес", "Nothing is connected", "Hiçbir şey bağlı değil", "Hech narsa ulanmagan");

    /// <summary>Что закрывается у клиента, у которого модуль был «по старым условиям» (льгота на «Старте», «Мини», «Своё» не действует): названия модулей через запятую; пусто — таких модулей нет.</summary>
    public static string LegacyClosedModules() => string.Join(", ", StartPlanPolicy.LegacyModules().Select(m => m.Name));
}

/// <summary>Коды плиток Маркетплейса без «module:» — те же, что в MarketplaceFeatureCards и MarketplaceToolCards (Avalonia-проект); продублированы здесь, потому что таблица тарифа живёт в слое сервисов.</summary>
internal static class MarketplaceCards
{
    public const string DaySummary = "day_summary", ImportGoods = "import_goods", ImportClients = "import_clients", ImportInvoice = "import_invoice", PriceCalc = "price_calc",
        CartRemovals = "cart_removals", SiteOrders = "site_orders", SiteSettings = "site_settings",
        PaymentQr = "payment_qr", ReceiptLink = "receipt_link", Promotions = "promotions", Coupons = "coupons", OneCExport = "onec_export",
        BotSeller = "bot_seller", BotBargain = "bot_bargain", ShopQr = "shop_qr", ClientMailing = "client_mailing";
}
