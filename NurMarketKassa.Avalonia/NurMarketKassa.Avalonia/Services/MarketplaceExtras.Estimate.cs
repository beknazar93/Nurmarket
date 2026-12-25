namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-01 (1.18.0): дополнения страницы «Смета» (см. MarketplaceExtras.cs). Факты — по коду: EstimateCalc (10 материалов, площадь − проёмы → слои × норма → запас → вверх до целых упаковок;
// у обоев проёмы не вычитаются), EstimateRules (запас, скидка по строке и общая, уровень «Розница / Прораб (опт)», срок 7 дней, «Пересчитать цены»), EstimateText (A4, лента, текст), EstimateCartPlanner и
// EstimateEditorWindow.AddToCartAsync (по текущим ценам, вопрос с изменениями, скидки в чек не переносятся, статус «Принята» только если перенесено всё). «Добавить всё в чек» — только в кассе
// (в программе владельца Till = null). Себестоимость и маржа — владелец или право can_view_market_procurement. Сметы — локально (estimates.json). Окна «закрыта продажей» нет — не обещаем.
// Кадры — 8 настоящих окон (MarketplaceShots.EstimateTests.cs): список, редактор, калькулятор (стены с проёмами, плитка), «Прораб» со скидкой и маржой, печать A4, WhatsApp, вопрос «в чек».
public static partial class MarketplaceExtras
{
    private static MarketplaceExtra Estimate() => new()
    {
        Facts =
        [
            T("Упаковки считаются вверх, с запасом", "Таңгак өйдө тегеректелет, запас менен", "Whole packs, rounded up, with allowance", "Tam paket, yukarı yuvarlama, fire payı", "Butun qadoq, yuqoriga, zaxira bilan"),
            T("Цена: розница или «прораб»", "Баа: чекене же «прораб»", "Price: retail or “foreman”", "Fiyat: perakende veya «usta»", "Narx: chakana yoki «prorab»"),
            T("Себестоимость скрыта от кассира", "Өздүк нарк кассирден жашыруун", "Cost is hidden from the cashier", "Maliyet kasiyerden gizli", "Tannarx kassirdan yashirin"),
        ],
        AutoNote = T("Смета — в меню кассы (☰ или «Ещё») и в программе владельца (Товары → Смета). Клиенту — печать A4, лента или текст в WhatsApp, в чек — одной кнопкой (только в кассе). Сметы хранятся на этом компьютере.",
            "Смета — касса менюсунда (☰ же «Дагы») жана ээсинин программасында (Товарлар → Смета). Кардарга — A4 басуу, лента же WhatsApp'ка текст, чекке — бир баскыч менен (кассада гана). Сметалар ушул компьютерде сакталат.",
            "The estimate is in the till menu (☰ or “More”) and in the owner's program (Products → Estimate). The customer gets a printout or WhatsApp text; the receipt gets it with one button (at the till only). Estimates are stored on this computer.",
            "Keşif kasa menüsünde (☰ veya «Daha fazla») ve sahip programında (Ürünler → Keşif). Müşteriye baskı veya WhatsApp metni gider, fişe tek düğmeyle aktarılır (yalnızca kasada). Keşifler bu bilgisayarda saklanır.",
            "Smeta kassa menyusida (☰ yoki «Yana») va egasining dasturida (Mahsulotlar → Smeta). Mijozga — chop etish yoki WhatsApp matni, chekka — bitta tugma bilan (faqat kassada). Smetalar shu kompyuterda saqlanadi."),
        Requirements =
        [
            T("Модуль «Смета» включён: в сфере «Строймаг» он уже в тарифе, в других сферах его включает владелец в Маркетплейсе (цена за месяц — на этой карточке, её присылает сервер)",
                "«Смета» модулу күйгүзүлгөн: «Курулуш дүкөнү» чөйрөсүндө ал тарифте бар, башка чөйрөлөрдө аны ээси Маркетплейстен күйгүзөт (айлык баасы — ушул карточкада, аны сервер жиберет)",
                "The “Estimate” module is on: in the “Building materials store” sphere it is already in the plan, in other spheres the owner turns it on in the Marketplace (the monthly price is on this card, sent by the server)",
                "«Keşif» modülü açık: «Yapı market» alanında zaten tarifededir, diğer alanlarda sahip Pazaryeri'nden açar (aylık fiyat bu kartta, sunucudan gelir)",
                "«Smeta» moduli yoqilgan: «Qurilish do'koni» sohasida u tarifga kiradi, boshqa sohalarda uni egasi Marketplace'dan yoqadi (oylik narxi — shu kartada, uni server yuboradi)"),
            T("«Добавить всё в чек» работает только в кассе при открытой смене; в программе владельца этой кнопки нет — там смету составляют, печатают и отправляют",
                "«Баарын чекке кошуу» кассада гана, смена ачык болгондо иштейт; ээсинин программасында бул баскыч жок — ал жерде смета түзүлөт, басылат жана жөнөтүлөт",
                "“Add all to the receipt” works only at the till with an open shift; the owner's program has no such button — there you build, print and send the estimate",
                "«Hepsini fişe ekle» yalnızca kasada, vardiya açıkken çalışır; sahip programında bu düğme yoktur — orada keşif hazırlanır, yazdırılır ve gönderilir",
                "«Hammasini chekka qo'shish» faqat kassada, smena ochiq bo'lganda ishlaydi; egasining dasturida bu tugma yo'q — u yerda smeta tuziladi, chop etiladi va yuboriladi"),
            T("Себестоимость и маржу видят владелец и сотрудники с правом на закупку; кассир видит только цены продажи, в печати и тексте клиенту их нет",
                "Өздүк нарк жана маржаны ээси жана сатып алуу укугу бар кызматкерлер көрөт; кассир сатуу баасын гана көрөт, кардарга басууда жана текстте алар жок",
                "Cost and margin are seen by the owner and staff with the purchase right; the cashier sees selling prices only, and the customer's printout and text have none",
                "Maliyeti ve marjı sahip ve alış hakkı olan personel görür; kasiyer yalnızca satış fiyatlarını görür, müşteriye giden baskıda ve metinde bunlar yoktur",
                "Tannarx va marjani egasi va xarid huquqi bor xodimlar ko'radi; kassir faqat sotuv narxlarini ko'radi, mijozga chop etishda va matnda ular yo'q"),
            T("Сметы хранятся только на этом компьютере, на другие кассы не передаются; нормы расхода общие, их правит владелец («Нормы расхода» в калькуляторе)",
                "Сметалар ушул компьютерде гана сакталат, башка кассаларга берилбейт; сарптоо нормалары жалпы, аларды ээси оңдойт (калькулятордогу «Сарптоо нормалары»)",
                "Estimates are stored on this computer only and are not shared with other tills; the consumption rates are common and the owner edits them (“Consumption rates” in the calculator)",
                "Keşifler yalnızca bu bilgisayarda saklanır, diğer kasalara aktarılmaz; tüketim normları ortaktır ve sahip düzenler (hesaplayıcıdaki «Tüketim normları»)",
                "Smetalar faqat shu kompyuterda saqlanadi, boshqa kassalarga uzatilmaydi; sarf normalari umumiy, ularni egasi tahrirlaydi (kalkulyatordagi «Sarf normalari»)"),
        ],
        Related = ["module:material_calc", "module:price_levels", "module:fractional_qty", "module:packages"],
        Inside =
        [
            T("Десять материалов: краска, грунтовка, плитка, ламинат и линолеум, обои, гипсокартон, шпаклёвка, штукатурка, плиточный клей, затирка",
                "Он материал: боёк, грунтовка, плитка, ламинат жана линолеум, обои, гипсокартон, шпаклёвка, штукатурка, плитка желими, затирка",
                "Ten materials: paint, primer, tiles, laminate and linoleum, wallpaper, drywall, putty, plaster, tile adhesive, grout",
                "On malzeme: boya, astar, fayans, laminat ve linolyum, duvar kağıdı, alçıpan, macun, sıva, fayans yapıştırıcı, derz dolgu",
                "O'nta material: bo'yoq, grunt, plitka, laminat va linoleum, oboy, gipsokarton, shpatlyovka, suvoq, plitka yelimi, zatirka"),
            T("Расчёт по комнате: площадь минус проёмы, слои и норма расхода, запас, округление вверх до целых упаковок; формула видна под результатом. У обоев проёмы не вычитаются",
                "Бөлмө боюнча эсептөө: аянт минус тешиктер, катмарлар жана сарптоо нормасы, запас, бүтүн таңгакка чейин өйдө тегеректөө; формула жыйынтыктын астында көрүнөт. Обойдо тешиктер кемитилбейт",
                "Room calculation: area minus openings, coats and consumption rate, allowance, rounding up to whole packs; the formula is shown under the result. Openings are not subtracted for wallpaper",
                "Oda hesabı: alan eksi boşluklar, kat sayısı ve tüketim normu, fire payı, tam pakete yukarı yuvarlama; formül sonucun altında görünür. Duvar kağıdında boşluklar düşülmez",
                "Xona bo'yicha hisob: maydon minus teshiklar, qatlamlar va sarf normasi, zaxira, butun qadoqqa yuqoriga yaxlitlash; formula natija ostida ko'rinadi. Oboyda teshiklar ayirilmaydi"),
            T("Разделы и позиции: товары каталога и свои строки (работа, доставка), скидка по строке и общая, запас, срок «действует до» — по умолчанию 7 дней",
                "Бөлүмдөр жана позициялар: каталогдун товарлары жана өз саптары (иш, жеткирүү), сап жана жалпы арзандатуу, запас, «чейин жарактуу» мөөнөтү — демейки 7 күн",
                "Sections and lines: catalog products and custom lines (work, delivery), line and overall discount, allowance, a “valid until” date — 7 days by default",
                "Bölümler ve kalemler: katalog ürünleri ve özel satırlar (iş, teslimat), satır ve genel indirim, fire payı, «geçerlilik» tarihi — varsayılan 7 gün",
                "Bo'limlar va pozitsiyalar: katalog mahsulotlari va o'z qatorlari (ish, yetkazib berish), qator va umumiy chegirma, zaxira, «amal qiladi» muddati — odatda 7 kun"),
            T("Цена «Прораб (опт)»: у товаров берётся оптовая цена, нет оптовой — розничная. После срока смета предупредит «Цены могли измениться», «Пересчитать цены» обновит их",
                "«Прораб (дүң)» баасы: товарларда дүң баа алынат, дүң баа жок болсо — чекене. Мөөнөт өткөндөн кийин смета «Баалар өзгөрүшү мүмкүн» деп эскертет, «Баалар кайра эсептөө» аларды жаңылайт",
                "“Foreman (bulk)” price: products take the wholesale price, or the retail one if there is none. After the date the estimate warns “Prices may have changed”, and “Recalculate prices” refreshes them",
                "«Usta (toptan)» fiyatı: ürünlerde toptan fiyat alınır, yoksa perakende. Süre dolunca keşif «Fiyatlar değişmiş olabilir» uyarısı verir, «Fiyatları yeniden hesapla» onları günceller",
                "«Prorab (ulgurji)» narxi: mahsulotlarda ulgurji narx olinadi, u bo'lmasa — chakana. Muddat o'tgach smeta «Narxlar o'zgargan bo'lishi mumkin» deb ogohlantiradi, «Narxlarni qayta hisoblash» ularni yangilaydi"),
            T("Печать на A4 (лист для клиента), на ленту 58/80 мм и в PDF; текст для WhatsApp или Telegram. Закупки и маржи в клиентских формах нет",
                "A4 басуу (кардар үчүн барак), 58/80 мм лентага жана PDF; WhatsApp же Telegram үчүн текст. Кардарга берилүүчү формаларда сатып алуу баасы жана маржа жок",
                "Printing on A4 (a sheet for the customer), on a 58/80 mm tape and to PDF; text for WhatsApp or Telegram. Customer forms contain no purchase price or margin",
                "A4'e (müşteri sayfası), 58/80 mm şeride ve PDF olarak yazdırma; WhatsApp veya Telegram için metin. Müşteri formlarında alış fiyatı ve marj yoktur",
                "A4 ga (mijoz uchun varaq), 58/80 mm lentaga va PDF ga chop etish; WhatsApp yoki Telegram uchun matn. Mijozga beriladigan shakllarda xarid narxi va marja yo'q"),
            T("«Добавить всё в чек»: товары по текущим ценам каталога, работа и доставка — строкой «Доп. услуга»; скидки сметы в чек не переносятся — их применяют в чеке. Всё перенесено — смета «Принята»",
                "«Баарын чекке кошуу»: товарлар каталогдун азыркы баасы боюнча, иш жана жеткирүү — «Кошумча кызмат» сабы менен; смета арзандатуулары чекке өтпөйт — аларды чекте колдонушат. Баары өткөрүлсө — смета «Кабыл алынды»",
                "“Add all to the receipt”: products at current catalog prices, work and delivery as an “Extra service” line; estimate discounts do not move to the receipt — apply them in the receipt. All moved — the estimate is “Accepted”",
                "«Hepsini fişe ekle»: ürünler güncel katalog fiyatlarıyla, iş ve teslimat «Ek hizmet» satırı olarak; keşif indirimleri fişe geçmez — fişte uygulanır. Hepsi aktarılınca keşif «Kabul edildi» olur",
                "«Hammasini chekka qo'shish»: tovarlar katalogning hozirgi narxlari bo'yicha, ish va yetkazib berish «Qo'shimcha xizmat» qatori bilan; smeta chegirmalari chekka o'tmaydi — ularni chekda qo'llashadi. Hammasi o'tkazilsa — smeta «Qabul qilindi»"),
        ],
        Frames =
        [
            new(1, T("Все сметы магазина: клиент, сумма и статус — «Черновик», «Отправлена», «Принята»", "Бардык сметалар: кардар, сумма жана статус — «Долбоор», «Жөнөтүлдү», «Кабыл алынды»",
                "All the shop's estimates: customer, total and status — Draft, Sent, Accepted", "Mağazanın tüm keşifleri: müşteri, toplam ve durum — Taslak, Gönderildi, Kabul edildi", "Barcha smetalar: mijoz, summa va holat — «Qoralama», «Yuborildi», «Qabul qilindi»")),
            new(2, T("Смета по разделам: «Стены», «Пол», «Работа» — позиции и итог на одном экране", "Бөлүмдөр боюнча смета: «Дубалдар», «Пол», «Иш» — позициялар жана жыйынтык бир экранда",
                "An estimate by sections: “Walls”, “Floor”, “Work” — lines and total on one screen", "Bölümlü keşif: «Duvarlar», «Zemin», «İş» — kalemler ve toplam tek ekranda", "Bo'limlar bo'yicha smeta: «Devorlar», «Pol», «Ish» — pozitsiyalar va jami bitta ekranda")),
            new(3, T("Стены 4×5×2,7 м, проёмы 3,3 м² вычтены, запас 10 % — краска считается банками вверх", "Дубалдар 4×5×2,7 м, тешиктер 3,3 м² кемитилди, запас 10 % — боёк банкага чейин өйдө",
                "Walls 4×5×2,7 m, openings of 3,3 m² subtracted, 10 % allowance — paint rounded up to cans", "Duvarlar 4×5×2,7 m, 3,3 m² boşluk düşüldü, %10 fire payı — boya kutuya yukarı yuvarlanır", "Devorlar 4×5×2,7 m, teshiklar 3,3 m² ayirildi, zaxira 10 % — bo'yoq bankada hisoblanadi")),
            new(4, T("Плитка на пол 4×5 м: запас 10 %, упаковка 1,44 м² — 16 упаковок вверх", "Полго плитка 4×5 м: запас 10 %, таңгак 1,44 м² — 16 таңгак, өйдө тегеректелет",
                "Floor tiles 4×5 m: 10 % allowance, 1,44 m² pack — 16 packs, rounded up", "Zemine fayans 4×5 m: %10 fire payı, 1,44 m² paket — 16 paket, yukarı yuvarlanır", "Polga plitka 4×5 m: zaxira 10 %, qadoq 1,44 m² — 16 qadoq, yuqoriga yaxlitlanadi")),
            new(5, T("Цена «Прораб (опт)» и скидка 5 %; владелец видит себестоимость и маржу", "«Прораб (дүң)» баасы жана 5 % арзандатуу; ээси өздүк нарк жана маржаны көрөт",
                "“Foreman (bulk)” price and a 5 % discount; the owner sees cost and margin", "«Usta (toptan)» fiyatı ve %5 indirim; sahip maliyeti ve marjı görür", "«Prorab (ulgurji)» narxi va 5 % chegirma; egasi tannarx va marjani ko'radi")),
            new(6, T("Печать: лист A4 для клиента — без закупки и маржи", "Басуу: кардар үчүн A4 барагы — сатып алуу баасы жана маржасыз",
                "Printing: an A4 sheet for the customer — no purchase price or margin", "Yazdırma: müşteri için A4 sayfa — alış fiyatı ve marj olmadan", "Chop etish: mijoz uchun A4 varaq — xarid narxi va marjasiz")),
            new(7, T("«Открыть в WhatsApp»: чат клиента с готовым текстом, «Отправить» нажимаете сами", "«WhatsApp'та ачуу»: кардардын чаты даяр текст менен, «Жөнөтүү» өзүңүз басасыз",
                "“Open in WhatsApp”: the customer's chat with the text ready, you press Send", "«WhatsApp'ta aç»: müşterinin sohbeti hazır metinle, «Gönder»e siz basarsınız", "«WhatsApp'da ochish»: mijoz chati tayyor matn bilan, «Yuborish»ni o'zingiz bosasiz")),
            new(8, T("«Добавить всё в чек»: кассиру покажут, что изменилось с момента сметы", "«Баарын чекке кошуу»: смета түзүлгөндөн бери эмне өзгөргөнүн кассирге көрсөтөт",
                "“Add all to the receipt”: the cashier sees what changed since the estimate", "«Hepsini fişe ekle»: kasiyere keşiften beri neyin değiştiği gösterilir", "«Hammasini chekka qo'shish»: kassirga smetadan beri nima o'zgargani ko'rsatiladi")),
        ],
    };
}
