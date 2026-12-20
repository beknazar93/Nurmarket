using System;
using System.Collections.Generic;
using System.Linq;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Fiscal;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-11-26 (просьба владельца: «Телеграм-бот, бот-продавец, ЭСФ, ККМ онлайн в Маркетплейс — с описанием; все новые функции — с описанием и как работает»):
// карточки функций, которых сервер NurCRM как модулей компании пока не отдаёт (в GET public/modules/ и users/company/modules/ их нет — сверено 26.11.2026).
// Коды ниже — ПРЕДЛАГАЕМЫЕ коды модулей (см. docs/ТЗ/ТЗ Умару — модули Маркетплейса: бот, бот-продавец, ЭСФ, онлайн-ККМ (26.11).md); серверных кодов и цен мы не выдумываем:
//  • Capability — функция приходит признаком сервера (bot_seller, bot_bargain в GET api/main/capabilities/ → features): есть признак — «Доступно», нет — «Скоро»;
//  • Fiscal — онлайн-ККМ: работает, когда NurCRM включил режим фискализации (блок fiscal), иначе — «Цена уточняется» и «Как подключить»;
//  • Builtin — настройка или окно кассы, входит в программу без доплаты (ЭСФ, рассылки, 1С, QR, электронный чек, сканер на складе в мобилке);
//  • Service — услуга поддержки (цену называет поддержка).
// Цена на карточке — только серверная (PublicModules.PriceOf), нет её — «Цена уточняется»; рекомендованные цены лежат ТОЛЬКО в документе ТЗ Умару, не здесь.
// Когда сервер заведёт модуль с таким кодом, карточку соберёт общий MarketplaceModules.Append (цена, «Включить», «+» в «Своё»), а эта — отступит.
public static class MarketplaceFeatureCards
{
    public const string BotSeller = "bot_seller", BotBargain = "bot_bargain", Esf = "esf", Ekassa = "ekassa", ClientMailing = "client_mailing",
        OneCExport = "onec_export", FillBase = "fill_base", ShopQr = "shop_qr", PaymentQr = "payment_qr", ReceiptLink = "receipt_link", StockScan = "stock_scan",
        Promotions = "promotions", Coupons = "coupons", StockTurnover = "stock_turnover", // 2026-12-17: «Отчёт по ТМЗ» (оборотная ведомость) — встроенная функция владельца
        AiCashControl = ModuleIds.AiCashControl, AiProcurement = ModuleIds.AiProcurement, MeatCounter = ModuleIds.MeatCounter; // 2026-12-20: «Мясной отдел» — платный модуль meat_counter (наборы, кнопки суммы, окупаемость; цена только серверная, «Цена уточняется»); 2026-12-19: «ИИ-закупщик» — платный модуль ai_procurement (цена только серверная, «Цена уточняется», пока сервер его не знает); // 2026-12-18: «ИИ-контроль кассы» — платный модуль; цена только серверная, пока сервер его не знает — «Цена уточняется», цифры даёт сервер (stock/turnover/); 2026-12-10: «Скидочные купоны» — встроенная функция (Builtin); 2026-11-27: «Конструктор акций» — код модуля из ТЗ (раздел 6); в public/modules его на 27.11 нет, работает по признаку promotions_v2

    /// <summary>Все коды таких карточек (для тестов и проверки полноты: значок, строка, страница, демо).</summary>
    public static readonly string[] Ids = [BotSeller, BotBargain, Esf, Ekassa, ClientMailing, OneCExport, FillBase, ShopQr, PaymentQr, ReceiptLink, StockScan, Promotions, Coupons, StockTurnover, AiCashControl, AiProcurement, MeatCounter];

    private enum Mode { Capability, Fiscal, Builtin, Service, Paid } // 2026-12-18: Paid — платный модуль, который сервер заведёт позже

    private sealed record Def(string Id, Mode Mode, string? Flag, MarketplaceGroup Group, Func<string> Title, Func<string> Requirement, Func<string> OpenLabel, string[] Related);

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static string Where() => T("Где найти", "Кайдан табууга болот", "Where to find", "Nerede bulunur", "Qayerdan topish mumkin");

    private static readonly Def[] Defs =
    [
        new(BotSeller, Mode.Capability, ServerCapabilities.BotSeller, MarketplaceGroup.Owner,
            () => T("Бот-продавец в витрине", "Витринадагы бот-сатуучу", "Seller bot on the storefront", "Vitrinde satıcı bot", "Vitrinadagi bot-sotuvchi"),
            () => T("Нужны Telegram-бот и онлайн-витрина магазина; функцию открывает сервер NurCRM", "Дүкөндүн Telegram-боту жана онлайн-витринасы керек; функцияны NurCRM сервери ачат", "Needs the shop's Telegram bot and online storefront; the NurCRM server opens the feature", "Mağazanın Telegram botu ve çevrimiçi vitrini gerekir; özelliği NurCRM sunucusu açar", "Do'konning Telegram-boti va onlayn vitrinasi kerak; funksiyani NurCRM serveri ochadi"),
            Where, ["telegram", BotBargain]),
        new(BotBargain, Mode.Capability, ServerCapabilities.BotBargain, MarketplaceGroup.Owner,
            () => T("Торг бота", "Боттун соодалашуусу", "Bot bargaining", "Botun pazarlığı", "Botning savdolashuvi"),
            () => T("Нужен «Бот-продавец»; торг открывает сервер NurCRM", "«Бот-сатуучу» керек; соодалашууну NurCRM сервери ачат", "Needs the “Seller bot”; the NurCRM server opens bargaining", "«Satıcı bot» gerekir; pazarlığı NurCRM sunucusu açar", "«Bot-sotuvchi» kerak; savdolashuvni NurCRM serveri ochadi"),
            Where, [BotSeller, "telegram"]),
        new(Esf, Mode.Builtin, null, MarketplaceGroup.Warehouse,
            () => T("ЭСФ (электронные счёт-фактуры)", "ЭСФ (электрондук эсеп-фактуралар)", "ESF (electronic invoices)", "ESF (elektronik faturalar)", "ESF (elektron hisob-fakturalar)"),
            () => T("Номер хранится в приходе; в налоговую (ГНС) ничего не отправляется", "Номер кирешеде сакталат; салык кызматына (ГНС) эч нерсе жөнөтүлбөйт", "The number is kept in the receipt; nothing is sent to the tax service (STS)", "Numara girişte saklanır; vergi idaresine (GNS) bir şey gönderilmez", "Raqam kirimda saqlanadi; soliq xizmatiga (GNS) hech narsa yuborilmaydi"),
            Where, []),
        new(Ekassa, Mode.Fiscal, null, MarketplaceGroup.Sales,
            () => T("Онлайн-ККМ (eKassa)", "Онлайн-ККМ (eKassa)", "Online cash register (eKassa)", "Çevrimiçi ÖKC (eKassa)", "Onlayn KKM (eKassa)"),
            () => T("Режим включает NurCRM по заявке; нужна ККМ, зарегистрированная в eKassa, либо режим сервера", "Режимди NurCRM өтүнмө боюнча күйгүзөт; eKassa'да катталган ККМ же сервер режими керек", "NurCRM turns the mode on on request; an eKassa-registered register or server mode is needed", "Modu NurCRM talep üzerine açar; eKassa'ya kayıtlı ÖKC veya sunucu modu gerekir", "Rejimni NurCRM ariza bo'yicha yoqadi; eKassa'da ro'yxatdan o'tgan KKM yoki server rejimi kerak"),
            Where, []),
        new(ClientMailing, Mode.Builtin, null, MarketplaceGroup.Owner,
            () => T("Рассылки клиентам в WhatsApp", "Кардарларга WhatsApp жөнөтмөлөрү", "WhatsApp mailings to customers", "Müşterilere WhatsApp toplu mesajı", "Mijozlarga WhatsApp xabarnomalari"),
            () => T("Только в программе владельца; нужны клиенты с телефонами и WhatsApp на этом компьютере", "Ээсинин программасында гана; телефондору бар кардарлар жана ушул компьютерде WhatsApp керек", "Only in the owner's program; needs customers with phones and WhatsApp on this computer", "Yalnız sahibin programında; telefonlu müşteriler ve bu bilgisayarda WhatsApp gerekir", "Faqat egasining dasturida; telefonli mijozlar va shu kompyuterda WhatsApp kerak"),
            Where, []),
        new(OneCExport, Mode.Builtin, null, MarketplaceGroup.Owner,
            () => T("Экспорт в 1С", "1Ске экспорт", "Export to 1C", "1C'ye aktarım", "1C ga eksport"),
            () => T("Программа владельца или кассир с правом «Аналитика»; тариф проверяет само окно", "Ээсинин программасы же «Аналитика» укугу бар кассир; тарифти терезенин өзү текшерет", "The owner's program or a cashier with the “Analytics” right; the window itself checks the plan", "Sahibin programı veya «Analiz» yetkili kasiyer; tarifeyi pencerenin kendisi kontrol eder", "Egasining dasturi yoki «Analitika» huquqli kassir; tarifni oynaning o'zi tekshiradi"),
            () => T("Открыть выгрузку", "Чыгарууну ачуу", "Open the export", "Aktarımı aç", "Eksportni ochish"), []),
        new(FillBase, Mode.Service, null, MarketplaceGroup.Warehouse,
            () => T("Загрузим вашу базу под ключ", "Базаңызды ачкыч менен жүктөйбүз", "We load your catalog turnkey", "Ürün tabanınızı anahtar teslim yükleriz", "Bazangizni kalit topshiriq bilan yuklaymiz"),
            () => T("Нужен WhatsApp на этом компьютере; Excel, фото накладных или выгрузка из 1С", "Ушул компьютерде WhatsApp керек; Excel, накладный сүрөттөрү же 1Сттен чыгарылган файл", "Needs WhatsApp on this computer; Excel, invoice photos or a 1C export", "Bu bilgisayarda WhatsApp gerekir; Excel, fatura fotoğrafları veya 1C çıktısı", "Shu kompyuterda WhatsApp kerak; Excel, hisob-faktura suratlari yoki 1C dan chiqarilgan fayl"),
            () => T("Оставить заявку", "Өтүнмө калтыруу", "Leave a request", "Talep bırak", "Ariza qoldirish"), []),
        new(ShopQr, Mode.Builtin, null, MarketplaceGroup.Sales,
            () => T("QR магазина на чеке и ценнике", "Чекте жана баа белгисинде дүкөндүн QRу", "Shop QR on the receipt and price tag", "Fişte ve etikette mağaza QR'ı", "Chekda va narx belgisida do'kon QRi"),
            () => T("Нужна онлайн-витрина магазина (адрес market.nurcrm.kg/catalog/…); нет адреса — QR не печатается", "Дүкөндүн онлайн-витринасы керек (дарек market.nurcrm.kg/catalog/…); дарек жок болсо — QR басылбайт", "Needs the shop's online storefront (address market.nurcrm.kg/catalog/…); no address — no QR is printed", "Mağazanın çevrimiçi vitrini gerekir (adres market.nurcrm.kg/catalog/…); adres yoksa QR basılmaz", "Do'konning onlayn vitrinasi kerak (manzil market.nurcrm.kg/catalog/…); manzil bo'lmasa — QR chop etilmaydi"),
            Where, [ReceiptLink]),
        new(PaymentQr, Mode.Builtin, null, MarketplaceGroup.Sales,
            () => T("QR на сумму чека", "Чектин суммасына QR", "QR with the receipt amount", "Fiş tutarlı QR", "Chek summasi bilan QR"),
            () => T("Нужна картинка QR вашего банка; подходят не все банки — касса проверяет сама", "Банкыңыздын QR сүрөтү керек; бардык банктар ылайык эмес — кассанын өзү текшерет", "Needs your bank's QR picture; not every bank fits — the till checks by itself", "Bankanızın QR resmi gerekir; her banka uymaz — kasa kendisi kontrol eder", "Bankingiz QR rasmi kerak; barcha banklar mos emas — kassaning o'zi tekshiradi"),
            Where, []),
        new(ReceiptLink, Mode.Builtin, null, MarketplaceGroup.Sales,
            () => T("Красивый электронный чек по QR", "QR аркылуу кооз электрондук чек", "Nice e-receipt by QR", "QR ile güzel e-fiş", "QR orqali chiroyli elektron chek"),
            () => T("Ссылку на чек даёт сервер NurCRM; нет ссылки — QR на чеке не печатается", "Чекке шилтемени NurCRM сервери берет; шилтеме жок болсо — чекте QR басылбайт", "The receipt link comes from the NurCRM server; no link — no QR is printed", "Fiş bağlantısını NurCRM sunucusu verir; bağlantı yoksa QR basılmaz", "Chek havolasini NurCRM serveri beradi; havola bo'lmasa — chekda QR chop etilmaydi"),
            Where, [ShopQr]),
        new(StockScan, Mode.Builtin, null, MarketplaceGroup.Warehouse,
            () => T("Сканер на складе (мобильное приложение)", "Кампада сканер (мобилдик тиркеме)", "Stock scanner (mobile app)", "Depoda tarayıcı (mobil uygulama)", "Omborda skaner (mobil ilova)"),
            () => T("Мобильное приложение NurCRM; разрешите доступ к камере", "NurCRM мобилдик тиркемеси; камерага уруксат бериңиз", "The NurCRM mobile app; allow camera access", "NurCRM mobil uygulaması; kamera erişimine izin verin", "NurCRM mobil ilovasi; kameraga ruxsat bering"),
            Where, []),
        // 2026-11-27: «Конструктор акций» (ТЗ Умару — конструктор акций, раздел 6): сервер открывает признаком promotions_v2; цены в public/modules пока нет — «Цена уточняется»
        new(Promotions, Mode.Capability, ServerCapabilities.PromotionsV2, MarketplaceGroup.Sales,
            () => T("Конструктор акций", "Акциялар конструктору", "Promotion builder", "Kampanya oluşturucu", "Aksiya konstruktori"),
            () => T("Акции создают владелец или администратор в программе владельца; функцию открывает сервер NurCRM", "Акцияларды ээси же администратор ээсинин программасында түзөт; функцияны NurCRM сервери ачат", "The owner or an administrator creates promotions in the owner's program; the NurCRM server opens the feature", "Kampanyaları sahip veya yönetici sahibin programında oluşturur; özelliği NurCRM sunucusu açar", "Aksiyalarni egasi yoki administrator egasining dasturida yaratadi; funksiyani NurCRM serveri ochadi"),
            Where, []),
        // 2026-12-10 (просьба владельца): «Скидочные купоны» — входит в программу без доплаты; выдают владелец и администратор. Счётчик применений пока локальный (у каждой кассы свой).
        new(Coupons, Mode.Builtin, null, MarketplaceGroup.Sales,
            () => T("Скидочные купоны", "Арзандатуу купондору", "Discount coupons", "İndirim kuponları", "Chegirma kuponlari"),
            () => T("Выдают владелец и администратор; печать — на чековый принтер кассы. Применения считает сервер",
                "Купонду ээси жана администратор берет; басып чыгаруу — кассанын чек принтерине. Колдонууларды сервер эсептейт",
                "Issued by the owner and administrators; printed on the till's receipt printer. The server counts the uses",
                "Sahip ve yönetici verir; kasanın fiş yazıcısına yazdırılır. Kullanımları sunucu sayar",
                "Egasi va administrator beradi; kassaning chek printerida chop etiladi. Qo'llanishlarni server sanaydi"),
            Where, [Promotions]),
        // 2026-12-17 (владелец: «для магазинов в конце года — отчёт по ТМЗ»): оборотная ведомость в программе владельца. Карточка есть всегда; пока сервер не отдаёт отчёт (признак stock_turnover), окно честно об этом пишет.
        new(StockTurnover, Mode.Builtin, null, MarketplaceGroup.Warehouse,
            () => T("Отчёт по ТМЗ (оборотная ведомость)", "ТМЗ боюнча отчёт (жүгүртүү ведомосту)", "Inventory turnover report", "Stok hareket raporu (ТМЗ)", "TMZ bo'yicha hisobot (aylanma qaydnoma)"),
            () => T("Только в программе владельца; цифры и суммы считает сервер — пока он не отдаёт отчёт, окно об этом скажет",
                "Ээсинин программасында гана; сандарды жана суммаларды сервер эсептейт — ал отчётту бербесе, терезе билдирет",
                "Only in the owner's program; the server calculates the figures and sums — until it provides the report, the window says so",
                "Yalnız sahibin programında; rakamları ve tutarları sunucu hesaplar — rapor gelene kadar pencere bunu söyler",
                "Faqat egasining dasturida; raqam va summalarni server hisoblaydi — u hisobotni bermaguncha oyna bu haqda aytadi"),
            () => T("Открыть отчёт", "Отчётту ачуу", "Open the report", "Raporu aç", "Hisobotni ochish"), []),
        // 2026-12-18 (ТЗ «ИИ-контроль кассы», решение владельца: платный модуль): окно «Контроль кассы» в программе владельца. Код ai_cash_control — предлагаемый; цена приходит только с сервера.
        new(AiCashControl, Mode.Paid, null, MarketplaceGroup.Owner,
            () => T("ИИ-контроль кассы", "Кассаны ИИ менен көзөмөлдөө", "AI cash control", "Yapay zekâ kasa kontrolü", "Kassani AI nazorati"),
            () => T("Только в программе владельца; цифры берутся из журнала этой кассы, ничего не обвиняет — пишет «необычно, проверьте»",
                "Ээсинин программасында гана; сандар ушул кассанын журналынан алынат, эч кимди айыптабайт — «адаттан тыш, текшериңиз» деп жазат",
                "Only in the owner's program; the figures come from this till's journal, nothing is blamed — it only says “unusual, please check”",
                "Yalnız sahibin programında; rakamlar bu kasanın günlüğünden gelir, kimseyi suçlamaz — yalnızca «alışılmadık, kontrol edin» der",
                "Faqat egasining dasturida; raqamlar shu kassa jurnalidan olinadi, hech kimni ayblamaydi — faqat «odatiy emas, tekshiring» deb yozadi"),
            () => T("Открыть «Контроль кассы»", "«Касса көзөмөлүн» ачуу", "Open “Cash control”", "«Kasa kontrolü»nü aç", "«Kassa nazorati»ni ochish"), []),
        // 2026-12-19 (ТЗ «ИИ-закупщик», этап 1): окно «ИИ-закупщик» в программе владельца — платный модуль. Код ai_procurement — предлагаемый; цена приходит только с сервера.
        new(AiProcurement, Mode.Paid, null, MarketplaceGroup.Warehouse,
            () => T("ИИ-закупщик", "ИИ-сатып алуучу", "AI buyer", "Yapay zekâ satın almacı", "AI xaridor"),
            () => T("Только в программе владельца; нужны остатки, продажи и поставщики в кассе; расчёт — из данных этого компьютера, заказы уходят только после вашей кнопки",
                "Ээсинин программасында гана; кассада калдыктар, сатуулар жана жеткирүүчүлөр керек; эсептөө ушул компьютердин маалыматынан, заказдар сиздин баскычыңыздан кийин гана кетет",
                "Only in the owner's program; needs stock, sales and suppliers in the till; the calculation uses this computer's data, orders go out only after your button",
                "Yalnız sahibin programında; kasada stok, satış ve tedarikçiler gerekir; hesap bu bilgisayarın verisinden yapılır, siparişler yalnızca düğmenize basınca gider",
                "Faqat egasining dasturida; kassada qoldiq, sotuv va yetkazib beruvchilar kerak; hisob shu kompyuter ma'lumotidan, buyurtmalar faqat sizning tugmangizdan keyin ketadi"),
            () => T("Открыть «ИИ-закупщик»", "«ИИ-сатып алуучуну» ачуу", "Open “AI buyer”", "«Yapay zekâ satın almacı»nı aç", "«AI xaridor»ni ochish"), []),
        // 2026-12-20 (ТЗ «Мясной отдел», решение владельца 20.12): платный модуль — наборы («для плова»), кнопки суммы при взвешивании, строка «Окупаемость» над каталогом, отчёт «Мясо» у владельца. Код meat_counter — предлагаемый; цена приходит только с сервера.
        new(MeatCounter, Mode.Paid, null, MarketplaceGroup.Sales,
            () => T("Мясной отдел", "Эт бөлүмү", "Meat counter", "Et reyonu", "Go'sht bo'limi"),
            () => T("Нужны весовые товары мяса в каталоге; «Окупаемость» — при включённом «Учёте мяса по тушам»; закупку видит только владелец и администратор",
                "Каталогдо эттин салмактуу товарлары керек; «Өзүн актоо» — «Союш боюнча эт эсеби» күйгүзүлгөндө; сатып алууну ээси жана администратор гана көрөт",
                "Needs weighed meat products in the catalog; “Payback” works with “Meat carcass tracking” on; only the owner and administrator see purchase prices",
                "Katalogda tartılan et ürünleri gerekir; «Geri dönüş» «Karkas bazlı et takibi» açıkken çalışır; alış fiyatını yalnızca sahip ve yönetici görür",
                "Katalogda tortiladigan go'sht mahsulotlari kerak; «Qoplanish» «Tusha bo'yicha go'sht hisobi» yoqilganda ishlaydi; xarid narxini faqat egasi va administrator ko'radi"),
            () => T("Открыть «Наборы»", "«Топтомдорду» ачуу", "Open “Sets”", "«Setler»i aç", "«To'plamlar»ni ochish"), []),
    ];

    private static readonly HashSet<string> IdSet = new(Ids, StringComparer.OrdinalIgnoreCase);

    /// <summary>Код — одна из таких карточек.</summary>
    public static bool IsFeature(string id) => IdSet.Contains(id);

    /// <summary>Группа витрины карточки (для MarketplaceContent.GroupOf); null — не наша карточка.</summary>
    public static MarketplaceGroup? GroupOf(string itemId)
    {
        var id = itemId.StartsWith("module:", StringComparison.Ordinal) ? itemId["module:".Length..] : itemId;
        return Defs.FirstOrDefault(d => d.Id == id)?.Group;
    }

    /// <summary>Заголовок и текст окошка «Где найти» (шаги из описания страницы); у онлайн-ККМ без включённого режима — как подключить.</summary>
    public static (string Title, string Body) OpenInfo(string id)
    {
        if (id == Ekassa && !FiscalSettings.ShowsFiscalUi)
            return (T("Как подключить", "Кантип туташтыруу", "How to connect", "Nasıl bağlanır", "Qanday ulash"),
                T("Фискализацию включает NurCRM по заявке: напишите в поддержку — режим (касса или сервер) включится для вашей компании. Потом проверьте «Настройки → Операции → Налоги и ККМ».",
                  "Фискалдаштырууну NurCRM өтүнмө боюнча күйгүзөт: колдоого жазыңыз — режим (касса же сервер) компанияңыз үчүн күйөт. Анан «Жөндөөлөр → Операциялар → Салыктар жана ККМ» бөлүмүн текшериңиз.",
                  "NurCRM turns fiscalization on on request: write to support — the mode (till or server) is turned on for your company. Then check “Settings → Operations → Taxes and cash register”.",
                  "Mali modu NurCRM talep üzerine açar: desteğe yazın — mod (kasa veya sunucu) şirketiniz için açılır. Sonra «Ayarlar → İşlemler → Vergiler ve ÖKC»yi kontrol edin.",
                  "Fiskallashtirishni NurCRM ariza bo'yicha yoqadi: qo'llab-quvvatlashga yozing — rejim (kassa yoki server) kompaniyangiz uchun yoqiladi. Keyin «Sozlamalar → Operatsiyalar → Soliqlar va KKM»ni tekshiring."));
        var steps = MarketplaceModuleContent.TextOf(id)?.Steps ?? [];
        return (Where(), string.Join("\n", steps.Select((s, i) => $"{i + 1}. {s}")));
    }

    /// <summary>2026-12-18: кнопки бесплатной устанавливаемой функции («Отчёт по ТМЗ»).</summary>
    internal static string InstallLabel() => T("Установить", "Орнотуу", "Install", "Yükle", "O'rnatish");

    internal static string RemoveLabel() => T("Удалить", "Өчүрүү", "Remove", "Kaldır", "O'chirish");

    private static string Free() => T("Бесплатно", "Акысыз", "Free", "Ücretsiz", "Bepul");

    private static string Included() => T("Входит в программу", "Программага кирет", "Included in the program", "Programa dahil", "Dasturga kiradi");

    private static string PriceTbd() => T("Цена уточняется", "Баасы тактылууда", "Price to be confirmed", "Fiyat netleşiyor", "Narx aniqlanmoqda");

    private static string SupportPrice() => T("Цену называет поддержка", "Баасын колдоо айтат", "Support names the price", "Fiyatı destek söyler", "Narxni qo'llab-quvvatlash aytadi");

    /// <summary>Карточка — не модуль сервера (тест «без ответа сервера карточек-модулей нет» их пропускает).</summary>
    public static bool IsLocalCardId(string itemId) => itemId.StartsWith("module:", StringComparison.Ordinal) && (IsFeature(itemId["module:".Length..]) || MarketplaceToolCards.IsTool(itemId["module:".Length..])); // 2026-12-11: + плитки бывших «Доп. функций»

    /// <summary>Добавить карточки, которых сервер как модули не знает. Сервер уже знает такой код — карточку соберёт MarketplaceModules.Append.</summary>
    internal static void Append(IList<MarketplaceItem> items, Action<string> run, string version)
    {
        var snap = CompanyModules.Snapshot;
        foreach (var def in Defs)
        {
            if (snap?.Knows(def.Id) == true)
                continue;
            var id = def.Id;
            var active = def.Mode switch
            {
                Mode.Capability => ServerCapabilities.Has(def.Flag!),
                Mode.Paid => id == MeatCounter ? MeatCounterFeature.IsAvailable : id == AiProcurement ? AiProcurementFeature.IsAvailable : AiCashControlFeature.IsAvailable, // 2026-12-20: + «Мясной отдел» // 2026-12-19: у каждого платного модуля свой признак
                Mode.Fiscal => FiscalSettings.ShowsFiscalUi,
                _ => true,
            };
            var soon = def.Mode == Mode.Capability && !active;
            var monthly = PublicModules.PriceOf(id);
            var inPlan = def.Mode is Mode.Capability or Mode.Fiscal && TariffGate.AllIncludedInPlan; // 2026-12-03: на «Стандарте» цены нет — входит в тариф (открывает по-прежнему сервер)
            var price = !inPlan && monthly is { } m && def.Mode is Mode.Capability or Mode.Fiscal or Mode.Paid ? new MarketplacePrice(m, MarketplacePricePeriod.PerMonth) : null;
            var text = MarketplaceModuleContent.TextOf(id);
            // 2026-12-20 (владелец: «модуль мяса пока пусть локально делает»): «Мясной отдел», пока сервер не знает meat_counter, ставится и убирается как «Отчёт по ТМЗ» — кнопками «Установить» / «Удалить» на этом ПК.
            var tmz = id == StockTurnover || id == MeatCounter;
            var tmzOn = tmz && (id == MeatCounter ? MeatCounterFeature.IsInstalledLocally : StockTurnoverFeature.IsInstalled);
            // 2026-12-18: неустановленный «Отчёт по ТМЗ» бесплатен, установленный отображается как установленный.
            var statusText = soon ? T("Скоро", "Жакында", "Coming soon", "Yakında", "Tez orada")
                : tmz ? tmzOn ? T("Установлено", "Орнотулган", "Installed", "Yüklendi", "O'rnatilgan") : Free()
                : inPlan ? TariffGate.IncludedInPlanText
                : def.Mode switch
                {
                    Mode.Builtin => id == Coupons ? Free() : Included(), // 2026-12-10 (решение владельца): «Скидочные купоны» — бесплатно, без окна оплаты
                    Mode.Service => SupportPrice(),
                    Mode.Fiscal or Mode.Paid => active ? T("Включено", "Күйгүзүлгөн", "Enabled", "Etkin", "Yoqilgan") : price?.Label ?? PriceTbd(),
                    _ => T("Доступно", "Жеткиликтүү", "Available", "Kullanılabilir", "Mavjud"),
                };
            // 2026-12-18 (владелец: «Отчёт по ТМЗ» в «Отчётах» — только если установил из Маркетплейса): бесплатная функция ставится и убирается кнопками «Установить» / «Удалить», по умолчанию не установлена.
            var installed = !soon && (tmz ? tmzOn : def.Mode == Mode.Builtin || (def.Mode is Mode.Capability or Mode.Fiscal or Mode.Paid && active)); // услуга поддержки — не «включена», а «Доступна»
            // 2026-12-18: до установки объясняем владельцу, как бесплатно добавить отчёт в раздел «Отчёты».
            var priceTerms = inPlan ? MarketplaceModules.PlanTerms()
                : id == MeatCounter ? (tmzOn
                    ? T("Установлено на этом компьютере. «Удалить» — наборы, кнопки суммы и «Окупаемость» пропадут.", "Бул компьютерге орнотулган. «Өчүрүү» — топтомдор, сумма баскычтары жана «Өзүн актоо» жоголот.", "Installed on this computer. «Remove» hides sets, amount buttons and «Payback».", "Bu bilgisayarda yüklü. «Kaldır» setleri, tutar düğmelerini ve «Geri dönüş»ü gizler.", "Shu kompyuterda o'rnatilgan. «O'chirish» — to'plamlar, summa tugmalari va «Qoplanish» yo'qoladi.")
                    : T("Нажмите «Установить» — наборы, кнопки суммы при взвешивании и «Окупаемость» появятся на этом компьютере сразу, без перезапуска.", "«Орнотуу» басыңыз — топтомдор, таразалоодо сумма баскычтары жана «Өзүн актоо» бул компьютерде дароо пайда болот.", "Press «Install» — sets, amount buttons when weighing and «Payback» appear on this computer at once, no restart.", "«Yükle»ye basın — setler, tartımda tutar düğmeleri ve «Geri dönüş» bu bilgisayarda hemen görünür.", "«O'rnatish»ni bosing — to'plamlar, tortishda summa tugmalari va «Qoplanish» shu kompyuterda darhol paydo bo'ladi."))
                : def.Mode switch
            {
                Mode.Builtin => tmz && !tmzOn
                    ? T("Бесплатно. Нажмите «Установить» — пункт появится в «Отчётах».", "Акысыз. «Орнотуу» басыңыз — пункт «Отчеттордо» пайда болот.", "Free. Press «Install» — the item appears in «Reports».", "Ücretsiz. «Yükle»ye basın — öğe «Raporlar»da görünür.", "Bepul. «O'rnatish»ni bosing — band «Hisobotlar»da paydo bo'ladi.")
                    : T("Входит в программу без доплаты.", "Программага кошумча төлөмсүз кирет.", "Included in the program at no extra charge.", "Programa ek ücretsiz dahildir.", "Dasturga qo'shimcha to'lovsiz kiradi."),
                Mode.Service => T("Цену и срок называет поддержка до начала работы.", "Баасын жана мөөнөтүн колдоо иш башталганга чейин айтат.", "Support names the price and the time before the work starts.", "Fiyatı ve süreyi destek iş başlamadan söyler.", "Narx va muddatni qo'llab-quvvatlash ish boshlanishidan oldin aytadi."),
                _ => price is not null
                    ? T($"{price.Label}, цена с сервера.", $"{price.Label}, баа серверден.", $"{price.Label}, the price comes from the server.", $"{price.Label}, fiyat sunucudan gelir.", $"{price.Label}, narx serverdan.")
                    : T("Цена уточняется: она появится здесь, как только сервер NurCRM пришлёт цену модуля.", "Баасы тактылууда: NurCRM сервери модулдун баасын жөнөткөндө бул жерде пайда болот.", "Price to be confirmed: it will appear here as soon as the NurCRM server sends the module price.", "Fiyat netleşiyor: NurCRM sunucusu modül fiyatını gönderince burada görünecek.", "Narx aniqlanmoqda: NurCRM serveri modul narxini yuborishi bilan shu yerda paydo bo'ladi."),
            };
            var note = soon
                ? T("Скоро: ждём сервер NurCRM — функция заработает, когда сервер её откроет.", "Жакында: NurCRM серверин күтөбүз — функция сервер аны ачканда иштейт.", "Coming soon: waiting for the NurCRM server — the feature works once the server opens it.", "Yakında: NurCRM sunucusunu bekliyoruz — özellik sunucu açınca çalışır.", "Tez orada: NurCRM serverini kutmoqdamiz — funksiya server ochganda ishlaydi.")
                : priceTerms;
            items.Add(new MarketplaceItem
            {
                Id = "module:" + id,
                IsModule = true,
                Kind = MarketplaceKind.Feature,
                Title = def.Title(),
                IconKey = MarketplaceModuleContent.IconKeyOf(id),
                Tagline = text?.Short ?? "",
                Line = MarketplaceModuleContent.LineOf(id) ?? "",
                HowTo = text?.Steps ?? [],
                Audience = text?.Audience ?? [],
                ShortDescription = text?.Short ?? MarketplaceModuleContent.LineOf(id) ?? def.Title(),
                LongDescription = text?.What ?? MarketplaceModuleContent.LineOf(id) ?? def.Title(),
                IconGlyph = "➕",
                IconColor = MarketplaceModuleContent.ColorOf(id),
                Price = soon || tmz ? null : price, // 2026-12-20: локальная установка — без цены
                PriceUnknown = !soon && !inPlan && !tmz && price is null && ( // 2026-12-20: локальный «Мясной отдел» — «Бесплатно», не «Цена уточняется»
                    def.Mode == Mode.Capability || def.Mode is Mode.Fiscal or Mode.Paid && !active), // 2026-12-18: «Цена уточняется» — не «Бесплатная» в фильтре «Функции»
                Status = soon ? MarketplaceStatus.ComingSoon : installed ? MarketplaceStatus.Installed : MarketplaceStatus.Available,
                StatusText = statusText,
                Version = version,
                Tags = [T("Возможность", "Мүмкүнчүлүк", "Feature", "Özellik", "Imkon")],
                Features = [],
                Requirements = [def.Requirement()],
                Note = note,
                PriceTerms = soon ? "" : priceTerms,
                Primary = soon ? null
                    : tmz && !tmzOn ? new MarketplaceAction(InstallLabel(), () => run("feature-install:" + id), OwnerOnly: true)
                    : new MarketplaceAction(def.Mode == Mode.Fiscal && !active ? T("Как подключить", "Кантип туташтыруу", "How to connect", "Nasıl bağlanır", "Qanday ulash") : def.OpenLabel(), () => run("open:" + id)),
                Secondary = tmzOn ? [new MarketplaceAction(RemoveLabel(), () => run("feature-remove:" + id), OwnerOnly: true)] : [],
                RelatedIds = def.Related.Select(r => r == "telegram" ? r : "module:" + r).ToList(),
            });
        }
    }
}
