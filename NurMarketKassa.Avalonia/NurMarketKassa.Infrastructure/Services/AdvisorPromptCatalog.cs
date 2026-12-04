using NurMarketKassa.Core.Contracts;

namespace NurMarketKassa.Services;

/// <summary>2026-12-04 (ИИ-советник, первая волна, по образцу Postie): раздел каталога готовых запросов.</summary>
public sealed record AdvisorPromptCategory(string Id, string Icon, string Title);

/// <summary>Готовый запрос: Short — подпись кнопки и название разговора, Full — подробный текст, который встаёт в поле ввода (владелец правит и отправляет сам).
/// Permission и Capability — право сотрудника и тумблер Нур Советника, без которых запрос не показывается. Tool — вместо текста открыть готовый инструмент.</summary>
public sealed record AdvisorPrompt(string Id, string CategoryId, string Short, string Full, string? Permission, string? Capability, string? Tool = null);

/// <summary>2026-12-04, причина: готовых вопросов было всего 6, без разделов, и они отправлялись сразу. Каталог — 6 разделов розницы; клик ничего не отправляет
/// и ничего не меняет. Строки берутся при каждом обращении (язык меняется на ходу).</summary>
public static class AdvisorPromptCatalog
{
    public const string ToolInvoicePhoto = "invoice_photo";
    public const string ToolBankStatement = "bank_statement";
    public const string ToolSupplierOrder = "supplier_order";

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public static IReadOnlyList<AdvisorPromptCategory> Categories => new[]
    {
        new AdvisorPromptCategory("sales", "📈", T("Продажи", "Сатуу", "Sales", "Satışlar", "Savdo")),
        new AdvisorPromptCategory("goods", "🏷", T("Товары", "Товарлар", "Products", "Ürünler", "Mahsulotlar")),
        new AdvisorPromptCategory("stock", "📦", T("Склад", "Кампа", "Stock", "Depo", "Ombor")),
        new AdvisorPromptCategory("money", "💰", T("Финансы", "Финансы", "Finance", "Finans", "Moliya")),
        new AdvisorPromptCategory("debts", "🧾", T("Долги", "Карыздар", "Debts", "Borçlar", "Qarzlar")),
        new AdvisorPromptCategory("shifts", "🕘", T("Смены", "Сменалар", "Shifts", "Vardiyalar", "Smenalar")),
    };

    public static IReadOnlyList<AdvisorPrompt> All => new[]
    {
        // ── Продажи ──
        P("week", "sales", PosPermissions.ViewSales, "read.sales",
            T("Неделя к неделе", "Жума жумага", "Week over week", "Haftadan haftaya", "Hafta haftaga"),
            T("Сравни прошлые 7 дней с 7 днями до них: выручка, количество чеков, средний чек и изменение в процентах. Разбей по основным категориям и назови, что повлияло сильнее всего.",
                "Акыркы 7 күндү андан мурунку 7 күн менен салыштыр: киреше, чектердин саны, орточо чек жана пайыздык өзгөрүү. Негизги категорияларга бөл жана эмне эң көп таасир эткенин айт.",
                "Compare the last 7 days with the 7 days before: revenue, number of receipts, average receipt and change in percent. Split by main categories and tell what mattered most.",
                "Son 7 günü önceki 7 günle karşılaştır: ciro, fiş sayısı, ortalama fiş ve yüzde değişim. Ana kategorilere ayır ve en çok neyin etkilediğini söyle.",
                "Oxirgi 7 kunni undan oldingi 7 kun bilan solishtir: tushum, cheklar soni, o'rtacha chek va foizdagi o'zgarish. Asosiy toifalarga bo'l va nima eng ko'p ta'sir qilganini ayt.")),
        P("yesterday", "sales", PosPermissions.ViewSales, "read.sales",
            T("Как прошёл вчерашний день", "Кечээки күн кандай өттү", "How yesterday went", "Dün nasıl geçti", "Kecha qanday o'tdi"),
            T("Как прошёл вчерашний день: выручка, чеки и средний чек по сравнению с позавчера и с тем же днём прошлой недели. Назови самые продаваемые товары.",
                "Кечээки күн кандай өттү: киреше, чектер жана орточо чек мурдагы күнгө жана өткөн жуманын ошол күнүнө салыштырмалуу. Эң көп сатылган товарларды ата.",
                "How did yesterday go: revenue, receipts and average receipt versus the day before and the same day last week. Name the best-selling products.",
                "Dün nasıl geçti: ciro, fiş sayısı ve ortalama fiş, önceki güne ve geçen haftanın aynı gününe göre. En çok satan ürünleri say.",
                "Kechagi kun qanday o'tdi: tushum, cheklar va o'rtacha chek oldingi kunga hamda o'tgan haftaning shu kuniga nisbatan. Eng ko'p sotilgan mahsulotlarni ayt.")),
        P("top_profit", "sales", PosPermissions.ViewAnalytics, "priv.purchase",
            T("Топ-10 товаров по прибыли", "Пайда боюнча топ-10 товар", "Top 10 products by profit", "Kâra göre ilk 10 ürün", "Foyda bo'yicha top-10 mahsulot"),
            T("Покажи таблицей 10 товаров с самой большой прибылью за этот месяц: сколько продано, выручка, прибыль и маржа в процентах.",
                "Бул айда эң көп пайда алып келген 10 товарды таблица менен көрсөт: канча сатылды, киреше, пайда жана пайыздык маржа.",
                "Show a table of the 10 products with the highest profit this month: quantity sold, revenue, profit and margin in percent.",
                "Bu ay en çok kâr getiren 10 ürünü tablo olarak göster: satılan miktar, ciro, kâr ve yüzde marj.",
                "Shu oyda eng ko'p foyda keltirgan 10 ta mahsulotni jadvalda ko'rsat: sotilgan miqdor, tushum, foyda va foizdagi marja.")),
        P("avg_check", "sales", PosPermissions.ViewSales, "read.sales",
            T("Что повлияло на средний чек", "Орточо чекке эмне таасир этти", "What moved the average receipt", "Ortalama fişi ne etkiledi", "O'rtacha chekka nima ta'sir qildi"),
            T("Что повлияло на средний чек вчера по сравнению с позавчера: количество чеков, товаров в чеке и самые дорогие позиции. Объясни только по данным.",
                "Кечээки орточо чекке мурдагы күнгө салыштырмалуу эмне таасир этти: чектердин саны, чектеги товарлар жана эң кымбат позициялар. Маалыматка гана таянып түшүндүр.",
                "What changed yesterday's average receipt versus the day before: number of receipts, items per receipt and the most expensive lines. Explain from the data only.",
                "Dünkü ortalama fişi önceki güne göre ne etkiledi: fiş sayısı, fişteki ürün sayısı ve en pahalı kalemler. Yalnızca verilere göre açıkla.",
                "Kechagi o'rtacha chekka oldingi kunga nisbatan nima ta'sir qildi: cheklar soni, chekdagi mahsulotlar va eng qimmat qatorlar. Faqat ma'lumotlarga tayanib tushuntir.")),
        P("staff", "sales", PosPermissions.ViewSettings, "read.staff",
            T("Сотрудники за неделю", "Кызматкерлер бир жумада", "Staff this week", "Haftalık personel", "Haftalik xodimlar"),
            T("Рейтинг сотрудников за неделю таблицей: выручка, количество чеков и средний чек по каждому, в конце строка «Итого».",
                "Бир жумадагы кызматкерлердин рейтингин таблица менен бер: ар биринин кирешеси, чектеринин саны жана орточо чеги, аягында «Жыйынтык» сабы.",
                "Rank the staff for the week in a table: revenue, number of receipts and average receipt for each, with a total row at the end.",
                "Haftalık personel sıralamasını tablo yap: her biri için ciro, fiş sayısı ve ortalama fiş, sonda toplam satırı.",
                "Haftalik xodimlar reytingini jadval qil: har birining tushumi, cheklar soni va o'rtacha cheki, oxirida «Jami» qatori.")),
        P("month", "sales", PosPermissions.ViewSales, "read.sales",
            T("Месяц к прошлому месяцу", "Ай өткөн айга", "Month over month", "Aydan aya", "Oy o'tgan oyga"),
            T("Сравни этот месяц с теми же днями прошлого месяца: выручка, количество чеков, средний чек и изменение в процентах.",
                "Бул айды өткөн айдын ошол эле күндөрү менен салыштыр: киреше, чектердин саны, орточо чек жана пайыздык өзгөрүү.",
                "Compare this month with the same days of last month: revenue, number of receipts, average receipt and change in percent.",
                "Bu ayı geçen ayın aynı günleriyle karşılaştır: ciro, fiş sayısı, ortalama fiş ve yüzde değişim.",
                "Shu oyni o'tgan oyning shu kunlari bilan solishtir: tushum, cheklar soni, o'rtacha chek va foizdagi o'zgarish.")),

        // ── Товары ──
        P("abc", "goods", PosPermissions.ViewAnalytics, "priv.purchase",
            T("ABC-анализ за 30 дней", "30 күндүк ABC-анализ", "ABC analysis, 30 days", "30 günlük ABC analizi", "30 kunlik ABC tahlil"),
            T("Сделай ABC-анализ за 30 дней: какие товары в группах A, B и C, что обязательно держать на складе, а что можно убрать. Покажи таблицей.",
                "30 күндүк ABC-анализ жаса: кайсы товарлар A, B жана C топторунда, кампада эмнени сөзсүз кармоо керек, эмнени алып салса болот. Таблица менен көрсөт.",
                "Run an ABC analysis for 30 days: which products fall into groups A, B and C, what must stay in stock and what can be dropped. Show a table.",
                "30 günlük ABC analizi yap: hangi ürünler A, B ve C gruplarında, depoda mutlaka ne tutulmalı, ne çıkarılabilir. Tablo olarak göster.",
                "30 kunlik ABC tahlil qil: qaysi mahsulotlar A, B va C guruhlarida, omborda nimani albatta saqlash kerak, nimani olib tashlash mumkin. Jadvalda ko'rsat.")),
        P("low_markup", "goods", PosPermissions.ViewAnalytics, "priv.purchase",
            T("Наценка ниже 15 %", "Үстөк 15 %дан төмөн", "Markup below 15%", "Kâr payı %15 altında", "Ustama 15 % dan past"),
            T("Найди товары с наценкой ниже 15 процентов и покажи таблицей: закупочная цена, цена продажи, наценка и сколько продано за месяц.",
                "Үстөгү 15 пайыздан төмөн товарларды таап, таблица менен көрсөт: сатып алуу баасы, сатуу баасы, үстөк жана бир айда канча сатылды.",
                "Find products with a markup below 15 percent and show a table: purchase price, sale price, markup and quantity sold this month.",
                "Kâr payı yüzde 15'in altındaki ürünleri bul ve tablo göster: alış fiyatı, satış fiyatı, kâr payı ve aylık satış miktarı.",
                "Ustamasi 15 foizdan past mahsulotlarni topib, jadvalda ko'rsat: xarid narxi, sotuv narxi, ustama va oyda sotilgan miqdor.")),
        P("dead", "goods", PosPermissions.ViewProducts, "read.stock",
            T("Залежавшиеся товары", "Жатып калган товарлар", "Dead stock", "Bekleyen stok", "Turib qolgan tovarlar"),
            T("Какие товары не продавались 30 дней и больше, сколько в них денег по закупке и что с ними сделать: акция, возврат поставщику или убрать.",
                "30 күндөн бери сатылбаган товарлар кайсылар, аларда сатып алуу баасы боюнча канча акча жатат жана эмне кылуу керек: акция, жеткирүүчүгө кайтаруу же алып салуу.",
                "Which products have not sold for 30 days or more, how much money at cost is tied up in them and what to do: promotion, return to supplier or drop.",
                "30 gün ve daha uzun süredir satılmayan ürünler hangileri, alış fiyatıyla ne kadar para bağlı ve ne yapılmalı: kampanya, iade veya kaldırma.",
                "30 kun va undan ko'p sotilmagan mahsulotlar qaysi, ularda xarid narxida qancha pul turibdi va nima qilish kerak: aksiya, qaytarish yoki olib tashlash.")),
        P("no_price", "goods", PosPermissions.ViewProducts, "read.stocklists",
            T("Без цены или штрихкода", "Баасы же штрихкоду жок", "No price or barcode", "Fiyatsız veya barkodsuz", "Narxsiz yoki shtrix-kodsiz"),
            T("Покажи товары без цены продажи и товары без штрихкода: сколько их, какие из них продавались за месяц, с чего начать исправлять.",
                "Сатуу баасы жок жана штрихкоду жок товарларды көрсөт: канча, алардын кайсылары бир айда сатылды, эмнеден оңдой баштоо керек.",
                "Show products without a sale price and products without a barcode: how many, which of them sold this month and what to fix first.",
                "Satış fiyatı olmayan ve barkodu olmayan ürünleri göster: kaç tane, hangileri bu ay satıldı ve önce neyi düzeltmeli.",
                "Sotuv narxi yo'q va shtrix-kodi yo'q mahsulotlarni ko'rsat: nechta, qaysilari shu oyda sotilgan va nimadan boshlab tuzatish kerak.")),

        // ── Склад ──
        P("reorder", "stock", PosPermissions.ViewProducts, "read.stock",
            T("Что срочно заказать", "Эмнени шашылыш заказ кылуу", "What to order urgently", "Acil ne sipariş edilmeli", "Nimani zudlik bilan buyurtma qilish"),
            T("Что срочно заказать: какие товары уже закончились и какие закончатся в ближайшие 7 дней. Покажи таблицей с остатком и продажами за неделю.",
                "Эмнени шашылыш заказ кылуу керек: кайсы товарлар түгөндү жана кайсылары жакынкы 7 күндө түгөнөт. Калдыгы жана бир жумалык сатуусу менен таблица кылып көрсөт.",
                "What should be ordered urgently: which products are already out and which will run out within 7 days. Show a table with stock and weekly sales.",
                "Acilen ne sipariş edilmeli: hangi ürünler tükendi ve hangileri 7 gün içinde tükenecek. Stok ve haftalık satışla tablo göster.",
                "Nimani zudlik bilan buyurtma qilish kerak: qaysi mahsulotlar tugagan va qaysilari 7 kun ichida tugaydi. Qoldiq va haftalik savdo bilan jadval ko'rsat.")),
        P("supplier_order", "stock", PosPermissions.ViewProducts, "read.stock",
            T("🧾 Заказ поставщику", "🧾 Жеткирүүчүгө заказ", "🧾 Supplier order", "🧾 Tedarikçi siparişi", "🧾 Yetkazib beruvchiga buyurtma"),
            T("Готовит черновик заказа поставщику по тому, что закончилось и заканчивается. Ничего не проводится и никому не отправляется без вас.",
                "Түгөнгөн жана түгөнүп жаткан товарлар боюнча жеткирүүчүгө заказдын долбоорун даярдайт. Сизсиз эч нерсе өткөрүлбөйт жана жөнөтүлбөйт.",
                "Prepares a supplier order draft from products that are out or running low. Nothing is posted or sent without you.",
                "Tükenen ve azalan ürünlerden tedarikçi sipariş taslağı hazırlar. Siz olmadan hiçbir şey işlenmez ve gönderilmez.",
                "Tugagan va tugayotgan mahsulotlar bo'yicha yetkazib beruvchiga buyurtma qoralamasini tayyorlaydi. Sizsiz hech narsa o'tkazilmaydi va yuborilmaydi."),
            ToolSupplierOrder),
        P("expiry", "stock", PosPermissions.ViewProducts, "read.stock",
            T("Сроки годности на 14 дней", "14 күндүк жарактуулук мөөнөтү", "Expiring in 14 days", "14 günde dolacak tarihler", "14 kunlik yaroqlilik muddati"),
            T("У каких товаров срок годности истекает в ближайшие 14 дней и у каких уже истёк. Покажи таблицей с остатком и посоветуй, что сделать.",
                "Кайсы товарлардын жарактуулук мөөнөтү жакынкы 14 күндө бүтөт жана кайсыныкы бүтүп калган. Калдыгы менен таблица кылып көрсөтүп, эмне кылууну кеңеш бер.",
                "Which products expire within the next 14 days and which have already expired. Show a table with stock and advise what to do.",
                "Hangi ürünlerin son kullanma tarihi 14 gün içinde doluyor, hangilerininki doldu. Stokla tablo göster ve ne yapılacağını öner.",
                "Qaysi mahsulotlarning yaroqlilik muddati 14 kun ichida tugaydi va qaysilariniki tugagan. Qoldiq bilan jadval ko'rsatib, nima qilishni maslahat ber.")),
        P("invoice", "stock", PosPermissions.ViewProducts, "inv.read",
            T("📎 Распознать накладную", "📎 Накладнойду таануу", "📎 Read an invoice", "📎 İrsaliyeyi tanı", "📎 Yuk xatini o'qish"),
            T("Выберите фото или PDF накладной — советник прочитает строки. Приход проводится только после вашей проверки и подтверждения.",
                "Накладнойдун сүрөтүн же PDF тандаңыз — кеңешчи саптарды окуйт. Кирим сиз текшерип ырастагандан кийин гана өткөрүлөт.",
                "Choose a photo or PDF of the invoice — the advisor reads the lines. The receipt is posted only after you check and confirm it.",
                "İrsaliyenin fotoğrafını veya PDF'ini seçin — danışman satırları okur. Mal kabul yalnızca kontrol edip onayladıktan sonra işlenir.",
                "Yuk xatining surati yoki PDF faylini tanlang — maslahatchi qatorlarni o'qiydi. Kirim faqat siz tekshirib tasdiqlaganingizdan keyin o'tkaziladi."),
            ToolInvoicePhoto),
        P("write_off", "stock", PosPermissions.ViewProducts, "act.stock",
            T("Списать просрочку", "Мөөнөтү өткөндү эсептен чыгаруу", "Write off expired", "Tarihi geçeni düş", "Muddati o'tganni hisobdan chiqarish"),
            T("Покажи список товаров с истёкшим сроком годности и предложи списать их с причиной «Просрочка». Ничего не списывай, пока я не подтвержу.",
                "Жарактуулук мөөнөтү өткөн товарлардын тизмесин көрсөт жана «Мөөнөтү өткөн» себеби менен эсептен чыгарууну сунушта. Мен ырастамайынча эч нерсени чыгарба.",
                "Show the products past their expiry date and suggest writing them off as expired. Do not write anything off until I confirm.",
                "Son kullanma tarihi geçen ürünleri listele ve «tarihi geçmiş» nedeniyle düşmeyi öner. Ben onaylamadan hiçbir şey düşme.",
                "Yaroqlilik muddati o'tgan mahsulotlar ro'yxatini ko'rsat va «muddati o'tgan» sababi bilan hisobdan chiqarishni taklif qil. Men tasdiqlamagunimcha hech narsani chiqarma.")),

        // ── Финансы ──
        P("profit", "money", PosPermissions.ViewAnalytics, "priv.purchase",
            T("Прибыль и маржа за месяц", "Бир айлык пайда жана маржа", "Monthly profit and margin", "Aylık kâr ve marj", "Oylik foyda va marja"),
            T("Покажи прибыль и маржу за этот месяц по сравнению с теми же днями прошлого месяца и объясни по данным, почему изменилось.",
                "Бул айдын пайдасын жана маржасын өткөн айдын ошол эле күндөрүнө салыштырып көрсөт жана эмне үчүн өзгөргөнүн маалымат боюнча түшүндүр.",
                "Show this month's profit and margin versus the same days of last month and explain from the data why they changed.",
                "Bu ayın kâr ve marjını geçen ayın aynı günleriyle karşılaştır ve neden değiştiğini verilere göre açıkla.",
                "Shu oyning foydasi va marjasini o'tgan oyning shu kunlari bilan solishtirib ko'rsat va nega o'zgarganini ma'lumotlar bo'yicha tushuntir.")),
        P("cash_noncash", "money", PosPermissions.ViewAnalytics, "read.sales",
            T("Наличные и безнал по дням", "Күндөр боюнча накталай жана накталай эмес", "Cash and non-cash by day", "Güne göre nakit ve kart", "Kunlar bo'yicha naqd va naqdsiz"),
            T("Покажи наличные и безналичные продажи за последние 7 дней по дням таблицей, в конце строка «Итого» и доля каждого способа.",
                "Акыркы 7 күндөгү накталай жана накталай эмес сатууларды күн боюнча таблица менен көрсөт, аягында «Жыйынтык» сабы жана ар бир ыкманын үлүшү.",
                "Show cash and non-cash sales for the last 7 days by day in a table, with a total row and the share of each method.",
                "Son 7 günün nakit ve nakit dışı satışlarını güne göre tablo yap, sonda toplam satırı ve her yöntemin payı.",
                "Oxirgi 7 kunlik naqd va naqdsiz savdoni kunlar bo'yicha jadvalda ko'rsat, oxirida «Jami» qatori va har bir usulning ulushi.")),
        P("bank", "money", PosPermissions.ViewAnalytics, null,
            T("🏦 Сверить выписку банка", "🏦 Банк көчүрмөсүн салыштыруу", "🏦 Reconcile a bank statement", "🏦 Banka ekstresi mutabakatı", "🏦 Bank ko'chirmasini solishtirish"),
            T("Открывает окно сверки: безналичные продажи смен и оплаты поставщикам против выписки банка. Файл выписки остаётся на этом компьютере.",
                "Салыштыруу терезесин ачат: сменалардагы накталай эмес сатуулар жана жеткирүүчүлөргө төлөмдөр банк көчүрмөсү менен. Файл ушул компьютерде калат.",
                "Opens the reconciliation window: non-cash shift sales and supplier payments against the bank statement. The file stays on this computer.",
                "Mutabakat penceresini açar: vardiyaların nakit dışı satışları ve tedarikçi ödemeleri banka ekstresiyle. Dosya bu bilgisayarda kalır.",
                "Solishtirish oynasini ochadi: smenalardagi naqdsiz savdo va yetkazib beruvchilarga to'lovlar bank ko'chirmasi bilan. Fayl shu kompyuterda qoladi."),
            ToolBankStatement),
        P("losses", "money", PosPermissions.ViewAnalytics, "priv.purchase",
            T("Где я теряю деньги", "Акчаны кайда жоготуп жатам", "Where I lose money", "Nerede para kaybediyorum", "Qayerda pul yo'qotyapman"),
            T("Где я теряю деньги: залежавшийся товар, низкая наценка, продажи ниже закупки, возвраты и долги. Назови три главные потери и что сделать.",
                "Акчаны кайда жоготуп жатам: жатып калган товар, төмөн үстөк, сатып алуу баасынан төмөн сатуу, кайтаруулар жана карыздар. Үч негизги жоготууну жана эмне кылууну айт.",
                "Where am I losing money: dead stock, low markup, sales below cost, returns and debts. Name the three biggest losses and what to do.",
                "Nerede para kaybediyorum: bekleyen stok, düşük kâr payı, maliyet altı satış, iadeler ve borçlar. En büyük üç kaybı ve yapılacakları söyle.",
                "Qayerda pul yo'qotyapman: turib qolgan tovar, past ustama, tannarxdan past savdo, qaytarishlar va qarzlar. Uchta asosiy yo'qotishni va nima qilishni ayt.")),

        // ── Долги ──
        P("debtors", "debts", PosPermissions.ViewClients, "read.debts",
            T("Кто должен больше всех", "Ким эң көп карыз", "Who owes the most", "En çok kim borçlu", "Kim eng ko'p qarzdor"),
            T("Кто должен мне больше всех: таблица должников с суммой долга, количеством чеков и датой самого старого долга, отдельно просрочка больше 30 дней.",
                "Мага ким эң көп карыз: карыздарлардын таблицасы карыз суммасы, чектердин саны жана эң эски карыздын датасы менен, 30 күндөн ашкан мөөнөтү өзүнчө.",
                "Who owes me the most: a table of debtors with the amount, number of receipts and date of the oldest debt, with debts over 30 days listed separately.",
                "Bana en çok kim borçlu: borç tutarı, fiş sayısı ve en eski borcun tarihiyle tablo, 30 günü geçenler ayrıca.",
                "Menga kim eng ko'p qarzdor: qarz summasi, cheklar soni va eng eski qarz sanasi bilan jadval, 30 kundan oshgani alohida.")),
        P("supplier_debts", "debts", PosPermissions.ViewProducts, "read.stock",
            T("Долги поставщикам", "Жеткирүүчүлөргө карыздар", "Debts to suppliers", "Tedarikçilere borçlar", "Yetkazib beruvchilarga qarzlar"),
            T("Покажи долги поставщикам таблицей: кому и сколько я должен, по каким приходам и что платить в первую очередь.",
                "Жеткирүүчүлөргө карыздарды таблица менен көрсөт: кимге канча карызмын, кайсы киримдер боюнча жана биринчи эмнени төлөө керек.",
                "Show my debts to suppliers in a table: whom I owe and how much, for which receipts and what to pay first.",
                "Tedarikçi borçlarını tablo göster: kime ne kadar borçluyum, hangi mal kabullerden ve önce ne ödenmeli.",
                "Yetkazib beruvchilarga qarzlarni jadvalda ko'rsat: kimga qancha qarzman, qaysi kirimlar bo'yicha va birinchi nimani to'lash kerak.")),
        P("remind", "debts", PosPermissions.ViewClients, "rem.debtors",
            T("Кому пора напомнить", "Кимге эскертүү убагы келди", "Who to remind", "Kime hatırlatmalı", "Kimga eslatish vaqti"),
            T("Кому из должников пора напомнить об оплате: самые старые и крупные долги. Предложи тексты напоминаний, ничего не отправляй без меня.",
                "Карыздарлардын кимине төлөм жөнүндө эскертүү убагы келди: эң эски жана ири карыздар. Эскертүү тексттерин сунушта, менсиз эч нерсе жөнөтпө.",
                "Which debtors should be reminded to pay: the oldest and largest debts. Suggest reminder texts and send nothing without me.",
                "Hangi borçlulara ödeme hatırlatması yapılmalı: en eski ve en büyük borçlar. Hatırlatma metinleri öner, ben olmadan hiçbir şey gönderme.",
                "Qaysi qarzdorlarga to'lovni eslatish vaqti keldi: eng eski va katta qarzlar. Eslatma matnlarini taklif qil, mensiz hech narsa yuborma.")),

        // ── Смены ──
        P("shifts", "shifts", PosPermissions.ViewSales, "read.sales",
            T("Смены за неделю", "Бир жумадагы сменалар", "Shifts this week", "Haftalık vardiyalar", "Haftalik smenalar"),
            T("Покажи смены за неделю таблицей: открытие, закрытие, выручка и расхождения кассы, отдельно отметь смены с недостачей.",
                "Бир жумадагы сменаларды таблица менен көрсөт: ачылышы, жабылышы, кирешеси жана кассадагы айырма, кем чыккан сменаларды өзүнчө белгиле.",
                "Show this week's shifts in a table: opening, closing, revenue and cash differences, and mark shifts with a shortage.",
                "Haftanın vardiyalarını tablo göster: açılış, kapanış, ciro ve kasa farkı; açık veren vardiyaları ayrıca işaretle.",
                "Haftalik smenalarni jadvalda ko'rsat: ochilishi, yopilishi, tushumi va kassadagi farq, kamomadli smenalarni alohida belgila.")),
        P("returns", "shifts", PosPermissions.ViewSales, "read.sales",
            T("Возвраты за неделю", "Бир жумадагы кайтаруулар", "Returns this week", "Haftalık iadeler", "Haftalik qaytarishlar"),
            T("Покажи возвраты за неделю: сколько их и на какую сумму, по каким товарам и кто оформил. Отметь то, что выглядит необычно.",
                "Бир жумадагы кайтарууларды көрсөт: саны жана суммасы, кайсы товарлар боюнча жана ким тариздеген. Адаттан тыш көрүнгөндү белгиле.",
                "Show this week's returns: how many and for what amount, which products and who processed them. Flag anything unusual.",
                "Haftanın iadelerini göster: kaç tane ve ne tutarda, hangi ürünler ve kim yapmış. Olağan dışı görüneni işaretle.",
                "Haftalik qaytarishlarni ko'rsat: nechta va qancha summaga, qaysi mahsulotlar va kim rasmiylashtirgan. G'ayrioddiy ko'ringanini belgila.")),
    };

    private static AdvisorPrompt P(string id, string category, string? permission, string? capability, string shortText, string full, string? tool = null) =>
        new(id, category, shortText, full, permission, capability, tool);

    /// <summary>Что показать сейчас: по правам сотрудника и тумблерам. «Готовые вопросы и кнопки под ответами» выключены — пусто.</summary>
    public static IReadOnlyList<AdvisorPrompt> For(Func<string, bool> hasPermission, Func<string, bool> capOn) =>
        !capOn("pro.hints")
            ? Array.Empty<AdvisorPrompt>()
            : All.Where(p => (p.Permission is null || hasPermission(p.Permission)) && (p.Capability is null || capOn(p.Capability))).ToList();

    /// <summary>Название разговора, начатого запросом из каталога без правок, — короткое имя запроса; иначе null (название — как раньше, по тексту).</summary>
    public static string? TitleFor(string? question)
    {
        var text = (question ?? "").Trim();
        return text.Length == 0 ? null : All.FirstOrDefault(p => p.Tool is null && p.Full == text)?.Short;
    }
}
