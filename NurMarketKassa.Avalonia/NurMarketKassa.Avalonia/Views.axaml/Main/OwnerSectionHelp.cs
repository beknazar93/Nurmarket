using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-25 (сравнение с UMAG, волна 2, п. 3: у UMAG «?» с видео на каждом экране): короткая подсказка «что здесь делать» к каждому разделу
/// программы владельца (2–3 предложения, 5 языков) и статья базы знаний по теме раздела, если она есть. Кнопка «?» одна на всю программу — в строке над
/// разделом (OwnerShellWindow.Help.cs); у статьи с анимацией ссылка называется «Видеоурок», у статьи со снимками — «Инструкция». Раздела нет в списке — кнопки нет.</summary>
public static class OwnerSectionHelp
{
    public sealed record Entry(Func<string> Text, string? ArticleId = null);

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static readonly Dictionary<string, Entry> Map = new(StringComparer.Ordinal)
    {
        ["overview"] = new(() => T(
            "Главное за выбранный период: выручка, чеки, прибыль, что требует внимания и последние продажи. Период — кнопками вверху, подробности — нажатием на карточку.",
            "Тандалган мезгилдеги негизгилер: түшүм, чектер, пайда, көңүл бурууну талап кылгандар жана акыркы сатуулар. Мезгил — жогорудагы баскычтар менен, чоо-жайы — карточканы басканда.",
            "The key figures for the chosen period: revenue, receipts, profit, what needs attention and the latest sales. Pick the period with the buttons at the top; tap a card for details.",
            "Seçilen dönemin özeti: ciro, fişler, kâr, dikkat gerektirenler ve son satışlar. Dönemi üstteki düğmelerle seçin; ayrıntı için karta dokunun.",
            "Tanlangan davr bo'yicha asosiy ko'rsatkichlar: tushum, cheklar, foyda, e'tibor talab qiladiganlar va oxirgi sotuvlar. Davr — yuqoridagi tugmalar bilan, tafsilot — kartani bosib."),
            "программа-владельца-что-такое-nurmarket-владелец-и-где-его-н"),
        ["warehouse"] = new(() => T(
            "Остатки и карточки товаров. Найдите товар поиском или сканером и нажмите на строку — откроется карточка. Приход, ревизия, списание и перемещение — на вкладках сверху.",
            "Товарлардын калдыгы жана карточкалары. Товарды издөө же сканер менен таап, сапты басыңыз — карточка ачылат. Кирим, ревизия, эсептен чыгаруу жана которуу — жогорудагы өтмөктөрдө.",
            "Stock levels and product cards. Find a product by search or scanner and tap the row to open its card. Receiving, stocktake, write-off and transfer are on the tabs at the top.",
            "Stoklar ve ürün kartları. Ürünü arama veya tarayıcıyla bulun, satıra dokunun — kart açılır. Mal kabul, sayım, fire ve transfer üstteki sekmelerdedir.",
            "Qoldiqlar va mahsulot kartalari. Mahsulotni qidiruv yoki skaner bilan toping va qatorni bosing — karta ochiladi. Kirim, inventarizatsiya, hisobdan chiqarish va ko'chirish — yuqoridagi yorliqlarda."),
            "склад-как-посмотреть-остатки-товаров"),
        ["calculator"] = new(() => T(
            "Расчёт цены продажи от закупки и наценки и проверка себестоимости партии. Введите закупочную цену и нужную наценку — цена посчитается сама.",
            "Сатып алуу баасынан жана үстөк баадан сатуу баасын эсептөө жана партиянын өздүк наркын текшерүү. Сатып алуу баасын жана үстөктү жазыңыз — баа өзү эсептелет.",
            "Work out the selling price from the cost and markup, and check a batch cost. Enter the purchase price and the markup — the price is calculated for you.",
            "Alış fiyatı ve kâr marjından satış fiyatını hesaplayın, parti maliyetini kontrol edin. Alış fiyatını ve marjı girin — fiyat kendiliğinden hesaplanır.",
            "Xarid narxi va ustamadan sotuv narxini hisoblash va partiya tannarxini tekshirish. Xarid narxini va ustamani kiriting — narx o'zi hisoblanadi."),
            "программа-владельца-калькуляция-как-рассчитать-цену-продажи"),
        ["estimate"] = new(() => T(
            "Смета для покупателя: добавьте товары и количество — программа посчитает сумму. Готовую смету можно распечатать или превратить в продажу.",
            "Сатып алуучу үчүн смета: товарларды жана санын кошуңуз — программа сумманы эсептейт. Даяр сметаны басып чыгарууга же сатууга айлантууга болот.",
            "An estimate for a customer: add products and quantities and the total is calculated. Print the estimate or turn it into a sale.",
            "Müşteri için keşif: ürünleri ve miktarları ekleyin, toplam hesaplanır. Keşfi yazdırabilir veya satışa çevirebilirsiniz.",
            "Xaridor uchun smeta: mahsulotlar va miqdorni qo'shing — dastur summani hisoblaydi. Tayyor smetani chop etish yoki sotuvga aylantirish mumkin.")),
        ["restock"] = new(() => T(
            "Что пора заказать и у чего скоро закончится срок годности. Отметьте товары и сформируйте заказ поставщику.",
            "Эмнени буйрутма кылуу керек жана эмненин жарамдуулук мөөнөтү бүтүп баратат. Товарларды белгилеп, жеткирүүчүгө буйрутма түзүңүз.",
            "What to reorder and what is about to expire. Tick the products and create an order for the supplier.",
            "Neyi sipariş etme zamanı geldi ve neyin son kullanma tarihi yaklaşıyor. Ürünleri işaretleyin ve tedarikçiye sipariş oluşturun.",
            "Nimani buyurtma qilish vaqti keldi va nimaning yaroqlilik muddati tugayapti. Mahsulotlarni belgilang va yetkazib beruvchiga buyurtma tuzing."),
            "склад-как-узнать-что-пора-заказать-и-следить-за-сроками-годн"),
        ["purchases"] = new(() => T(
            "Все закупки: приходы, заказы и оплаты поставщикам. Период — кнопками вверху, документ открывается нажатием на строку, «Колонки ▾» — какие колонки показывать.",
            "Бардык сатып алуулар: кирим, буйрутмалар жана жеткирүүчүлөргө төлөмдөр. Мезгил — жогорудагы баскычтар менен, документ сапты басканда ачылат, «Мамычалар ▾» — кайсы мамычаларды көрсөтүү.",
            "All purchases: receipts, orders and supplier payments. Pick the period at the top, tap a row to open the document, and use “Columns ▾” to choose the columns.",
            "Tüm alışlar: mal kabulleri, siparişler ve tedarikçi ödemeleri. Dönemi üstten seçin, belgeyi açmak için satıra dokunun; «Sütunlar ▾» ile sütunları seçin.",
            "Barcha xaridlar: kirimlar, buyurtmalar va yetkazib beruvchilarga to'lovlar. Davr — yuqoridagi tugmalar bilan, hujjat qatorni bosganda ochiladi, «Ustunlar ▾» — qaysi ustunlarni ko'rsatish."),
            "склад-как-оформить-приёмку-товара-от-поставщика"),
        ["suppliers"] = new(() => T(
            "Поставщики, долги перед ними и история закупок. Нажмите на поставщика — откроется карточка с приходами, оплатами и возвратами.",
            "Жеткирүүчүлөр, аларга карыздар жана сатып алуу тарыхы. Жеткирүүчүнү басыңыз — кирим, төлөм жана кайтаруулар менен карточка ачылат.",
            "Suppliers, what you owe them and the purchase history. Tap a supplier to open the card with receipts, payments and returns.",
            "Tedarikçiler, onlara borçlar ve alış geçmişi. Tedarikçiye dokunun — mal kabulleri, ödemeler ve iadelerle kart açılır.",
            "Yetkazib beruvchilar, ularga qarzlar va xaridlar tarixi. Yetkazib beruvchini bosing — kirimlar, to'lovlar va qaytarishlar bilan karta ochiladi.")),
        ["procurement"] = new(() => T(
            "ИИ-закупщик предлагает, что и сколько заказать, по продажам и остаткам. Проверьте список, поправьте количество и отправьте заказ поставщику.",
            "ИИ-сатып алуучу сатуулар жана калдыктар боюнча эмнени жана канча буйрутма кылууну сунуштайт. Тизмени текшерип, санын оңдоп, буйрутманы жеткирүүчүгө жөнөтүңүз.",
            "The AI buyer suggests what and how much to order from sales and stock. Check the list, adjust quantities and send the order to the supplier.",
            "Yapay zekâ satın almacı satışlara ve stoka göre neyi ne kadar sipariş edeceğinizi önerir. Listeyi kontrol edin, miktarları düzeltin ve siparişi gönderin.",
            "AI xaridor sotuvlar va qoldiqlar bo'yicha nimani va qancha buyurtma qilishni taklif qiladi. Ro'yxatni tekshiring, miqdorni to'g'rilang va buyurtmani yuboring.")),
        ["supplierreturns"] = new(() => T(
            "Возвраты товара поставщикам. Выберите период вверху, откройте возврат нажатием на строку или оформите новый.",
            "Жеткирүүчүлөргө товар кайтаруулар. Жогорудан мезгилди тандап, кайтарууну сапты басып ачыңыз же жаңысын тариздеңиз.",
            "Returns of goods to suppliers. Pick the period at the top, tap a row to open a return or create a new one.",
            "Tedarikçilere ürün iadeleri. Dönemi üstten seçin, iadeyi açmak için satıra dokunun veya yenisini oluşturun.",
            "Yetkazib beruvchilarga tovar qaytarishlar. Yuqoridan davrni tanlang, qaytarishni qatorni bosib oching yoki yangisini rasmiylashtiring.")),
        ["branches"] = new(() => T(
            "Филиалы и точки магазина: остатки и продажи по каждой точке и перемещение товара между ними.",
            "Дүкөндүн филиалдары жана түйүндөрү: ар бир түйүн боюнча калдык жана сатуулар, алардын ортосунда товар которуу.",
            "Shop branches and outlets: stock and sales for each outlet and transfers between them.",
            "Mağaza şubeleri ve noktaları: her noktanın stoku ve satışları, aralarında ürün transferi.",
            "Do'kon filiallari va nuqtalari: har bir nuqta bo'yicha qoldiq va sotuvlar, ular orasida tovar ko'chirish.")),
        ["salesfinance"] = new(() => T(
            "Чеки, возвраты, смены и выручка за период. Период — кнопками вверху; нажмите на чек, чтобы увидеть товары, «▾ По дням» — итоги каждого дня.",
            "Мезгил ичиндеги чектер, кайтаруулар, нөөмөттөр жана түшүм. Мезгил — жогорудагы баскычтар менен; товарларды көрүү үчүн чекти басыңыз, «▾ Күндөр боюнча» — ар бир күндүн жыйынтыгы.",
            "Receipts, returns, shifts and revenue for the period. Pick the period at the top; tap a receipt to see its items, “▾ By day” shows each day's totals.",
            "Dönemin fişleri, iadeleri, vardiyaları ve cirosu. Dönemi üstten seçin; ürünleri görmek için fişe dokunun, «▾ Günlere göre» her günün toplamını gösterir.",
            "Davr bo'yicha cheklar, qaytarishlar, smenalar va tushum. Davr — yuqoridagi tugmalar bilan; mahsulotlarni ko'rish uchun chekni bosing, «▾ Kunlar bo'yicha» — har kunning jami."),
            "отчёты-и-аналитика-как-посмотреть-историю-чеков-продажи"),
        ["partsorders"] = new(() => T(
            "Заказы запчастей под клиента: что заказано, что пришло и кому сообщить о поступлении.",
            "Кардар үчүн запчасть буйрутмалары: эмне буйрутма кылынды, эмне келди жана келгени тууралуу кимге билдирүү керек.",
            "Parts ordered for customers: what was ordered, what has arrived and whom to notify.",
            "Müşteri için parça siparişleri: ne sipariş edildi, ne geldi ve kime haber verilmeli.",
            "Mijoz uchun ehtiyot qism buyurtmalari: nima buyurtma qilindi, nima keldi va kimga xabar berish kerak.")),
        ["debts"] = new(() => T(
            "Кто и сколько должен магазину. Нажмите на клиента — увидите его покупки в долг; оплату долга принимают здесь или на кассе.",
            "Дүкөнгө ким канча карыз. Кардарды басыңыз — анын карызга алгандарын көрөсүз; карыз төлөмүн ушул жерден же кассадан кабыл алышат.",
            "Who owes the shop and how much. Tap a customer to see their purchases on credit; take debt payments here or at the till.",
            "Mağazaya kim ne kadar borçlu. Müşteriye dokunun — veresiye alışlarını görürsünüz; borç ödemesi burada veya kasada alınır.",
            "Do'konga kim qancha qarzdor. Mijozni bosing — uning qarzga xaridlarini ko'rasiz; qarz to'lovi shu yerda yoki kassada qabul qilinadi."),
            "клиенты-и-долги-как-принять-оплату-долга"),
        ["rentals"] = new(() => T(
            "Прокат: что выдано, кому и до какого срока. Просроченное отмечено — нажмите на строку, чтобы принять возврат.",
            "Прокат: эмне, кимге жана кайсы мөөнөткө чейин берилди. Мөөнөтү өткөндөр белгиленген — кайтарууну кабыл алуу үчүн сапты басыңыз.",
            "Rentals: what was handed out, to whom and until when. Overdue items are marked — tap a row to take the item back.",
            "Kiralama: ne, kime ve ne zamana kadar verildi. Gecikenler işaretlidir — iadeyi almak için satıra dokunun.",
            "Prokat: nima, kimga va qachongacha berildi. Muddati o'tganlar belgilangan — qaytarishni qabul qilish uchun qatorni bosing.")),
        ["repair"] = new(() => T(
            "Заказы на ремонт: приём, статус, готовность и выдача клиенту.",
            "Оңдоо буйрутмалары: кабыл алуу, абалы, даярдыгы жана кардарга берүү.",
            "Repair orders: intake, status, ready and handed back to the customer.",
            "Tamir siparişleri: kabul, durum, hazır olma ve müşteriye teslim.",
            "Ta'mirlash buyurtmalari: qabul qilish, holat, tayyorlik va mijozga topshirish.")),
        ["tradein"] = new(() => T(
            "Скупка и trade-in: приём товара от покупателя, оценка и выплата.",
            "Сатып алуу жана trade-in: сатып алуучудан товар кабыл алуу, баалоо жана төлөө.",
            "Buy-back and trade-in: taking goods from a customer, valuing them and paying out.",
            "Alım ve trade-in: müşteriden ürün kabulü, değerleme ve ödeme.",
            "Sotib olish va trade-in: xaridordan tovar qabul qilish, baholash va to'lash.")),
        ["analytics"] = new(() => T(
            "Аналитика продаж: графики по дням, часам, категориям и сотрудникам. Выберите период вверху.",
            "Сатуу талдоосу: күндөр, сааттар, категориялар жана кызматкерлер боюнча графиктер. Жогорудан мезгилди тандаңыз.",
            "Sales analytics: charts by day, hour, category and employee. Pick the period at the top.",
            "Satış analizi: günlere, saatlere, kategorilere ve çalışanlara göre grafikler. Dönemi üstten seçin.",
            "Savdo tahlili: kunlar, soatlar, toifalar va xodimlar bo'yicha grafiklar. Yuqoridan davrni tanlang."),
            "отчёты-и-аналитика-как-посмотреть-выручку-в-финансы"),
        ["abc"] = new(() => T(
            "ABC-анализ: какие товары дают больше всего выручки (A), средне (B) и мало (C). Нажмите на товар — откроется его разбор.",
            "ABC-анализ: кайсы товарлар эң көп түшүм берет (A), орточо (B) жана аз (C). Товарды басыңыз — анын талдоосу ачылат.",
            "ABC analysis: which products bring the most revenue (A), average (B) and little (C). Tap a product to open its breakdown.",
            "ABC analizi: hangi ürünler en çok ciro getiriyor (A), orta (B) ve az (C). Ürüne dokunun — analizi açılır.",
            "ABC-tahlil: qaysi mahsulotlar eng ko'p tushum beradi (A), o'rtacha (B) va kam (C). Mahsulotni bosing — uning tahlili ochiladi."),
            "отчёты-и-аналитика-как-сделать-abc-анализ"),
        ["profitcash"] = new(() => T(
            "Прибыль и деньги: сколько заработали, куда ушли деньги и сходится ли касса. Выберите период вверху.",
            "Пайда жана акча: канча иштеп таптыңыз, акча кайда кетти жана касса туура келеби. Жогорудан мезгилди тандаңыз.",
            "Profit and cash: how much you earned, where the money went and whether the till balances. Pick the period at the top.",
            "Kâr ve nakit: ne kadar kazandınız, para nereye gitti ve kasa tutuyor mu. Dönemi üstten seçin.",
            "Foyda va pul: qancha ishlab topdingiz, pul qayerga ketdi va kassa mos keladimi. Yuqoridan davrni tanlang.")),
        ["investments"] = new(() => T(
            "Вложения в магазин и срок их окупаемости. Добавьте вложение — программа посчитает, когда оно окупится по прибыли.",
            "Дүкөнгө салымдар жана алардын кайтарым мөөнөтү. Салымды кошуңуз — программа пайда боюнча качан актаарын эсептейт.",
            "Investments in the shop and their payback. Add an investment and the program works out when profit will cover it.",
            "Mağazaya yatırımlar ve geri dönüş süresi. Yatırım ekleyin — program kârla ne zaman geri döneceğini hesaplar.",
            "Do'konga investitsiyalar va ularning o'zini oqlash muddati. Investitsiya qo'shing — dastur foyda bo'yicha qachon o'zini oqlashini hisoblaydi.")),
        ["losssales"] = new(() => T(
            "Чеки, где товар продан дешевле закупки. Проверьте цены у этих товаров.",
            "Товар сатып алуу баасынан арзан сатылган чектер. Бул товарлардын бааларын текшериңиз.",
            "Receipts where a product was sold below cost. Check the prices of these products.",
            "Ürünün alış fiyatının altında satıldığı fişler. Bu ürünlerin fiyatlarını kontrol edin.",
            "Mahsulot xarid narxidan arzon sotilgan cheklar. Bu mahsulotlarning narxlarini tekshiring.")),
        ["discountreport"] = new(() => T(
            "Сколько скидок дали, кто из кассиров и на какие товары. Выберите период вверху.",
            "Канча арзандатуу берилди, кайсы кассир жана кайсы товарларга. Жогорудан мезгилди тандаңыз.",
            "How much discount was given, by which cashier and on which products. Pick the period at the top.",
            "Ne kadar indirim yapıldı, hangi kasiyer ve hangi ürünlerde. Dönemi üstten seçin.",
            "Qancha chegirma berildi, qaysi kassir va qaysi mahsulotlarga. Yuqoridan davrni tanlang.")),
        [StockTurnoverFeature.NavKey] = new(() => T(
            "Отчёт ТМЗ: остаток на начало, приход, расход и остаток на конец по каждому товару за период.",
            "ТМЗ отчёту: мезгил ичинде ар бир товар боюнча башындагы калдык, кирим, чыгым жана аягындагы калдык.",
            "Inventory turnover report: opening stock, in, out and closing stock for each product over the period.",
            "Stok hareket raporu: dönem içinde her ürün için açılış stoku, giriş, çıkış ve kapanış stoku.",
            "TMZ hisoboti: davr bo'yicha har bir mahsulotning boshlang'ich qoldig'i, kirim, chiqim va yakuniy qoldig'i.")),
        ["bonusanalytics"] = new(() => T(
            "Бонусы клиентов: сколько начислено и списано и кто копит больше всех. Выберите период вверху.",
            "Кардарлардын бонустары: канча кошулду жана канча чыгарылды, ким эң көп топтойт. Жогорудан мезгилди тандаңыз.",
            "Customer bonuses: how much was earned and redeemed and who saves the most. Pick the period at the top.",
            "Müşteri bonusları: ne kadar kazanıldı ve harcandı, en çok kim biriktiriyor. Dönemi üstten seçin.",
            "Mijozlar bonuslari: qancha qo'shildi va yechildi, kim eng ko'p yig'adi. Yuqoridan davrni tanlang."),
            "клиенты-и-долги-как-подключить-бонусную-программу"),
        ["staffreport"] = new(() => T(
            "Продажи по кассирам и по часам: кто сколько продал и в какие часы больше покупателей.",
            "Кассирлер жана сааттар боюнча сатуулар: ким канча сатты жана кайсы сааттарда сатып алуучулар көп.",
            "Sales by cashier and by hour: who sold how much and at which hours there are more customers.",
            "Kasiyerlere ve saatlere göre satışlar: kim ne kadar sattı ve hangi saatlerde müşteri daha çok.",
            "Kassirlar va soatlar bo'yicha sotuvlar: kim qancha sotdi va qaysi soatlarda xaridorlar ko'p.")),
        ["cashcontrol"] = new(() => T(
            "ИИ-контроль кассы: подозрительные действия кассиров — отмены, возвраты, скидки. Проверьте отмеченные случаи.",
            "Кассаны ИИ-көзөмөлдөө: кассирлердин шектүү аракеттери — жокко чыгаруу, кайтаруу, арзандатуу. Белгиленген учурларды текшериңиз.",
            "AI till control: suspicious cashier actions — voids, returns, discounts. Check the flagged cases.",
            "Yapay zekâ kasa kontrolü: kasiyerlerin şüpheli işlemleri — iptaller, iadeler, indirimler. İşaretli durumları kontrol edin.",
            "Kassani AI nazorati: kassirlarning shubhali harakatlari — bekor qilish, qaytarish, chegirma. Belgilangan holatlarni tekshiring.")),
        ["meatcounter"] = new(() => T(
            "Мясной отдел: разделка туш, выход частей и прибыль с каждой туши.",
            "Эт бөлүмү: өлүктү бөлүү, бөлүктөрдүн чыгышы жана ар бир өлүктөн пайда.",
            "Meat counter: carcass cutting, yield of each cut and profit per carcass.",
            "Et reyonu: karkas parçalama, parça verimi ve her karkastan kâr.",
            "Go'sht bo'limi: tana go'shtini bo'lish, qismlar chiqishi va har bir tanadan foyda.")),
        ["fiscalreport"] = new(() => T(
            "Фискальные чеки за период: что отправлено в налоговую и что нет.",
            "Мезгил ичиндеги фискалдык чектер: салыкка эмне жөнөтүлдү, эмне жөнөтүлгөн жок.",
            "Fiscal receipts for the period: what was sent to the tax service and what was not.",
            "Dönemin mali fişleri: vergi dairesine ne gönderildi, ne gönderilmedi.",
            "Davr bo'yicha fiskal cheklar: soliqqa nima yuborildi va nima yuborilmadi.")),
        ["sizesreport"] = new(() => T(
            "Продажи и остатки по размерам и цветам: какие размеры заканчиваются, а какие лежат.",
            "Өлчөмдөр жана түстөр боюнча сатуулар жана калдыктар: кайсы өлчөмдөр түгөнүп баратат, кайсылары жатат.",
            "Sales and stock by size and colour: which sizes are running out and which are not selling.",
            "Bedene ve renge göre satışlar ve stok: hangi bedenler tükeniyor, hangileri satılmıyor.",
            "O'lcham va rang bo'yicha sotuvlar va qoldiqlar: qaysi o'lchamlar tugayapti, qaysilari yotibdi.")),
        ["siteorders"] = new(() => T(
            "Заказы покупателей с сайта: примите заказ, соберите его и отметьте выдачу или доставку.",
            "Сайттан келген сатып алуучулардын буйрутмалары: буйрутманы кабыл алып, чогултуп, берүүнү же жеткирүүнү белгилеңиз.",
            "Orders from your website: accept an order, pick it and mark it as collected or delivered.",
            "Web sitesinden gelen siparişler: siparişi kabul edin, hazırlayın ve teslim veya kargo olarak işaretleyin.",
            "Saytdan kelgan buyurtmalar: buyurtmani qabul qiling, yig'ing va topshirish yoki yetkazishni belgilang.")),
        ["siteeditor"] = new(() => T(
            "Редактор сайта магазина: оформление, баннеры и блоки главной страницы.",
            "Дүкөндүн сайтынын редактору: көрүнүшү, баннерлер жана башкы беттин блоктору.",
            "Website editor: design, banners and home page blocks of your shop site.",
            "Web sitesi düzenleyici: mağaza sitenizin tasarımı, afişleri ve ana sayfa blokları.",
            "Sayt muharriri: do'kon saytining ko'rinishi, bannerlar va bosh sahifa bloklari.")),
        ["sitereviews"] = new(() => T(
            "Отзывы покупателей с сайта: читайте, отвечайте и скрывайте ненужные.",
            "Сайттагы сатып алуучулардын пикирлери: окуп, жооп берип, керексиздерин жашырыңыз.",
            "Customer reviews from your website: read them, reply and hide unwanted ones.",
            "Web sitesindeki müşteri yorumları: okuyun, yanıtlayın ve istenmeyenleri gizleyin.",
            "Saytdagi xaridorlar sharhlari: o'qing, javob bering va keraksizlarini yashiring.")),
        ["sitecollections"] = new(() => T(
            "Коллекции сайта: подборки товаров для витрины, например «Новинки» или «Скидки».",
            "Сайттын коллекциялары: витрина үчүн товар тандоолору, мисалы «Жаңылар» же «Арзандатуулар».",
            "Website collections: product selections for the storefront, such as “New” or “Sale”.",
            "Web sitesi koleksiyonları: vitrin için ürün seçkileri, örneğin «Yeni» veya «İndirim».",
            "Sayt kolleksiyalari: vitrina uchun mahsulot to'plamlari, masalan «Yangilar» yoki «Chegirmalar».")),
        ["sitesettings"] = new(() => T(
            "Настройки сайта магазина: адрес, контакты, доставка и оплата.",
            "Дүкөндүн сайтынын жөндөөлөрү: дарек, байланыштар, жеткирүү жана төлөм.",
            "Website settings: address, contacts, delivery and payment.",
            "Web sitesi ayarları: adres, iletişim, teslimat ve ödeme.",
            "Sayt sozlamalari: manzil, kontaktlar, yetkazib berish va to'lov.")),
        ["appshop"] = new(() => T(
            "Ваш магазин в приложении NurCRM: покупатели видят товары и заказывают с телефона.",
            "NurCRM тиркемесиндеги дүкөнүңүз: сатып алуучулар товарларды көрүп, телефондон буйрутма беришет.",
            "Your shop in the NurCRM app: customers see your products and order from their phones.",
            "NurCRM uygulamasındaki mağazanız: müşteriler ürünleri görür ve telefondan sipariş verir.",
            "NurCRM ilovasidagi do'koningiz: xaridorlar mahsulotlarni ko'radi va telefondan buyurtma beradi.")),
        ["clients"] = new(() => T(
            "Покупатели магазина: контакты, покупки, долги и бонусы. Нажмите на клиента — откроется карточка.",
            "Дүкөндүн сатып алуучулары: байланыштар, сатып алуулар, карыздар жана бонустар. Кардарды басыңыз — карточка ачылат.",
            "Your customers: contacts, purchases, debts and bonuses. Tap a customer to open the card.",
            "Mağaza müşterileri: iletişim, alışlar, borçlar ve bonuslar. Müşteriye dokunun — kart açılır.",
            "Do'kon xaridorlari: kontaktlar, xaridlar, qarzlar va bonuslar. Mijozni bosing — karta ochiladi."),
            "клиенты-и-долги-как-добавить-клиента"),
        ["telegrambot"] = new(() => T(
            "Телеграм-бот с отчётами: подключите его, и итоги дня будут приходить вам в Телеграм.",
            "Отчёттор менен Телеграм-бот: аны туташтырыңыз, күндүн жыйынтыгы Телеграмга келип турат.",
            "Telegram bot with reports: connect it and the day's totals will arrive in your Telegram.",
            "Raporlu Telegram botu: bağlayın, günün özeti Telegram'ınıza gelsin.",
            "Hisobotli Telegram bot: uni ulang, kun yakunlari Telegramingizga keladi."),
            "отчёты-и-аналитика-как-подключить-телеграм-бот-отчётов-владе"),
        ["whatsapp"] = new(() => T(
            "WhatsApp Web для переписки с покупателями прямо из программы.",
            "Сатып алуучулар менен түз программадан жазышуу үчүн WhatsApp Web.",
            "WhatsApp Web for chatting with customers right from the program.",
            "Müşterilerle doğrudan programdan yazışmak için WhatsApp Web.",
            "Xaridorlar bilan to'g'ridan-to'g'ri dasturdan yozishish uchun WhatsApp Web.")),
        ["funnel"] = new(() => T(
            "Воронка продаж: сделки с клиентами по этапам. Переводите сделку на следующий этап, когда она продвинулась.",
            "Сатуу воронкасы: кардарлар менен келишимдер этаптар боюнча. Келишим алдыга жылганда аны кийинки этапка которуңуз.",
            "Sales funnel: customer deals by stage. Move a deal to the next stage when it progresses.",
            "Satış hunisi: müşteri anlaşmaları aşamalara göre. Anlaşma ilerledikçe sonraki aşamaya taşıyın.",
            "Savdo voronkasi: mijozlar bilan bitimlar bosqichlar bo'yicha. Bitim oldinga siljiganda uni keyingi bosqichga o'tkazing.")),
        ["mailing"] = new(() => T(
            "Рассылка клиентам: выберите получателей, напишите сообщение и отправьте.",
            "Кардарларга жөнөтмө: алуучуларды тандап, билдирүү жазып, жөнөтүңүз.",
            "Customer mailing: choose the recipients, write a message and send it.",
            "Müşterilere toplu mesaj: alıcıları seçin, mesajı yazın ve gönderin.",
            "Mijozlarga xabarnoma: qabul qiluvchilarni tanlang, xabar yozing va yuboring.")),
        ["promotions"] = new(() => T(
            "Акции: скидки на товары или категории на нужные дни. Касса применит их сама.",
            "Акциялар: керектүү күндөргө товарларга же категорияларга арзандатуу. Касса аларды өзү колдонот.",
            "Promotions: discounts on products or categories for chosen days. The till applies them automatically.",
            "Kampanyalar: seçilen günlerde ürün veya kategorilere indirim. Kasa bunları kendisi uygular.",
            "Aksiyalar: kerakli kunlarga mahsulot yoki toifalarga chegirma. Kassa ularni o'zi qo'llaydi.")),
        ["coupons"] = new(() => T(
            "Скидочные купоны: выпустите купон на процент или сумму и раздайте клиентам. Кассир вводит код купона при оплате.",
            "Арзандатуу купондору: пайызга же суммага купон чыгарып, кардарларга таратыңыз. Кассир төлөөдө купондун кодун киргизет.",
            "Discount coupons: issue a coupon for a percentage or an amount and hand it out. The cashier enters the code at payment.",
            "İndirim kuponları: yüzde veya tutar için kupon oluşturun ve dağıtın. Kasiyer ödemede kupon kodunu girer.",
            "Chegirma kuponlari: foiz yoki summaga kupon chiqaring va mijozlarga tarqating. Kassir to'lovda kupon kodini kiritadi.")),
        ["salary"] = new(() => T(
            "Зарплата сотрудников за период по их схемам: оклад, процент, оплата за товар. Выберите период вверху.",
            "Кызматкерлердин мезгил ичиндеги эмгек акысы өз схемалары боюнча: айлык, пайыз, товар үчүн төлөм. Жогорудан мезгилди тандаңыз.",
            "Employee pay for the period by their schemes: fixed, percentage, pay per item. Pick the period at the top.",
            "Çalışanların dönem maaşı kendi şemalarına göre: sabit, yüzde, ürün başına. Dönemi üstten seçin.",
            "Xodimlarning davr bo'yicha ish haqi o'z sxemalari bo'yicha: oklad, foiz, mahsulot uchun to'lov. Yuqoridan davrni tanlang."),
            "отчёты-и-аналитика-как-посмотреть-зарплату-сотрудников"),
        ["timesheet"] = new(() => T(
            "Табель: кто сколько часов отработал по сменам за период.",
            "Табель: мезгил ичинде ким нөөмөт боюнча канча саат иштеди.",
            "Timesheet: who worked how many hours in shifts over the period.",
            "Çizelge: dönem içinde kim vardiyalarda kaç saat çalıştı.",
            "Tabel: davr mobaynida kim smenalarda necha soat ishladi."),
            "сотрудники-как-посмотреть-табель-сотрудников"),
        ["devices"] = new(() => T(
            "Все кассы магазина: на связи ли они и какая версия стоит. Старую версию обновите на самой кассе.",
            "Дүкөндүн бардык кассалары: байланыштабы жана кайсы версия орнотулган. Эски версияны кассанын өзүндө жаңыртыңыз.",
            "All the shop's tills: whether they are online and which version they run. Update an old version on the till itself.",
            "Mağazanın tüm kasaları: bağlı mı ve hangi sürüm yüklü. Eski sürümü kasanın kendisinde güncelleyin.",
            "Do'konning barcha kassalari: aloqadami va qaysi versiya o'rnatilgan. Eski versiyani kassaning o'zida yangilang.")),
        ["crm"] = new(() => T(
            "Кабинет NurCRM — то же, что на сайте app.nurcrm.kg, прямо в программе.",
            "NurCRM кабинети — app.nurcrm.kg сайтындагыдай эле, түз программада.",
            "The NurCRM dashboard — the same as on app.nurcrm.kg, right in the program.",
            "NurCRM paneli — app.nurcrm.kg sitesindekiyle aynı, doğrudan programda.",
            "NurCRM kabineti — app.nurcrm.kg saytidagidek, to'g'ridan-to'g'ri dasturda.")),
        ["marketplace"] = new(() => T(
            "Дополнительные функции: подключайте нужные модули и платите только за них.",
            "Кошумча функциялар: керектүү модулдарды туташтырып, алар үчүн гана төлөңүз.",
            "Extra features: switch on the modules you need and pay only for them.",
            "Ek özellikler: ihtiyacınız olan modülleri açın ve yalnızca onlar için ödeyin.",
            "Qo'shimcha funksiyalar: kerakli modullarni ulang va faqat ular uchun to'lang."),
            "настройки-и-оборудование-как-активировать-платную-доп-функци"),
        ["settings"] = new(() => T(
            "Настройки программы, оборудования и магазина. Разделы настроек — в списке слева, поиск — сверху.",
            "Программанын, жабдуулардын жана дүкөндүн жөндөөлөрү. Жөндөө бөлүмдөрү — сол жактагы тизмеде, издөө — жогоруда.",
            "Program, hardware and shop settings. The settings sections are listed on the left, search is at the top.",
            "Program, donanım ve mağaza ayarları. Ayar bölümleri soldaki listede, arama üstte.",
            "Dastur, uskunalar va do'kon sozlamalari. Sozlama bo'limlari — chapdagi ro'yxatda, qidiruv — yuqorida.")),
        ["support"] = new(() => T(
            "Техподдержка: опишите проблему или разрешите специалисту подключиться к экрану.",
            "Техникалык колдоо: көйгөйдү жазыңыз же адиске экранга туташууга уруксат бериңиз.",
            "Support: describe the problem or let a specialist connect to your screen.",
            "Destek: sorunu anlatın veya uzmanın ekranınıza bağlanmasına izin verin.",
            "Texnik yordam: muammoni yozing yoki mutaxassisga ekranga ulanishga ruxsat bering.")),
        ["logs"] = new(() => T(
            "Журнал ошибок программы. Если что-то не работает — отправьте журнал в техподдержку.",
            "Программанын каталар журналы. Бир нерсе иштебесе — журналды техникалык колдоого жөнөтүңүз.",
            "The program's error log. If something does not work, send the log to support.",
            "Programın hata günlüğü. Bir şey çalışmıyorsa günlüğü desteğe gönderin.",
            "Dasturning xatolar jurnali. Biror narsa ishlamasa — jurnalni texnik yordamga yuboring.")),
        ["aiadvisor"] = new(() => T(
            "Нур Советник: спросите голосом или текстом про продажи, товары и склад — он ответит и откроет нужный раздел.",
            "Нур Кеңешчи: сатуулар, товарлар жана кампа тууралуу үн же текст менен сураңыз — ал жооп берип, керектүү бөлүмдү ачат.",
            "Nur Advisor: ask by voice or text about sales, products and stock — it answers and opens the right section.",
            "Nur Danışman: satışlar, ürünler ve depo hakkında sesle veya yazıyla sorun — yanıtlar ve doğru bölümü açar.",
            "Nur Maslahatchi: sotuvlar, mahsulotlar va ombor haqida ovoz yoki matn bilan so'rang — u javob beradi va kerakli bo'limni ochadi.")),
    };

    /// <summary>Подсказка раздела; null — у раздела подсказки нет (кнопка «?» не показывается).</summary>
    public static Entry? For(string? key) => key is not null && Map.TryGetValue(key, out var e) ? e : null;

    /// <summary>Ключи разделов с подсказкой (для проверок).</summary>
    public static IReadOnlyCollection<string> Keys => Map.Keys;
}
