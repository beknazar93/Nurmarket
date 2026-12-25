using System;
using System.Collections.Generic;
using System.Linq;
using static NurMarketKassa.AvaloniaHost.Services.MockDsl;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-19 (замечание владельца: «в Маркетплейсе нет инструкции использования»): у платных модулей сервера в тексте страницы было два шага — «включить» и «где найти». Здесь — шаги «как пользоваться»
// (что сделать в кассе и что получится), которые дописываются после них: итого 4 шага на карточку (тест MarketplaceHowToTests). Факты — из текстов карточки (MarketplaceModuleContent) и подписей кадров демо;
// названия кнопок и окон — как в программе на каждом языке (сверено с MarketplaceModuleContent и MarketplaceDemos.*). Новый платный модуль — запись сюда (иначе тест красный).
public static partial class MarketplaceDemos
{
    private static readonly Dictionary<string, Func<string[]>> ExtraSteps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["scales_labels"] = () =>
        [
            T("Отправьте товары на весы: названия, цены и коды PLU попадут в память весов.", "Товарларды таразыга жөнөтүңүз: аталыштары, баалары жана PLU коддору таразанын эсине жазылат.", "Send the products to the scale: names, prices and PLU codes go into the scale's memory.", "Ürünleri tartıya gönderin: adlar, fiyatlar ve PLU kodları tartının belleğine yazılır.", "Mahsulotlarni tarozilarga yuboring: nomlar, narxlar va PLU kodlari tarozi xotirasiga tushadi."),
            T("Взвесьте товар, наклейте этикетку и отсканируйте её в кассе — товар и вес сами окажутся в чеке.", "Товарды тартып, этикетканы чаптаңыз да, кассада сканерлеңиз — товар жана салмак чекке өзү түшөт.", "Weigh the product, stick on the label and scan it at the till — the product and its weight land in the receipt by themselves.", "Ürünü tartın, etiketi yapıştırın ve kasada okutun — ürün ve ağırlık fişe kendiliğinden düşer.", "Tovarni tortib, yorliqni yopishtiring va kassada skanerlang — tovar va vazn chekka o'zi tushadi."),
        ],
        ["expiry_batches"] = () =>
        [
            T("На приёмке впишите срок годности и партию для каждой позиции прихода.", "Кабыл алууда келген ар бир позиция үчүн жарамдуулук мөөнөтүн жана партияны жазыңыз.", "At receiving, enter the expiry date and the batch for each delivery line.", "Mal kabulde her giriş satırı için son kullanma tarihini ve partiyi yazın.", "Qabul qilishda kirimning har bir qatori uchun yaroqlilik muddati va partiyani kiriting."),
            T("В кассе просроченный товар не пройдёт молча: появится вопрос «Продать всё равно?» (или нужен PIN владельца).", "Кассада мөөнөтү өткөн товар унчукпай өтпөйт: «Баары бир сатасызбы?» деген суроо чыгат (же ээсинин PIN коду керек).", "At the till an expired product will not slip through: you get “Sell anyway?” (or the owner's PIN is needed).", "Kasada süresi geçmiş ürün sessizce geçmez: «Yine de satılsın mı?» sorusu çıkar (veya sahip PIN'i gerekir).", "Kassada muddati o'tgan tovar jimgina o'tmaydi: «Baribir sotilsinmi?» degan savol chiqadi (yoki egasining PIN kodi kerak)."),
        ],
        ["quick_items"] = () =>
        [
            T("Откройте новый чек: ходовые товары видны крупными кнопками — нажмите нужную, и товар сразу в чеке.", "Жаңы чекти ачыңыз: ылдам сатылуучу товарлар чоң баскычтарда — керектүүсүн басыңыз, товар дароо чекте.", "Open a new receipt: the best sellers are big buttons — press one and the product is in the receipt.", "Yeni fiş açın: çok satanlar büyük düğmelerde — birine basın, ürün hemen fişte.", "Yangi chekni oching: ko'p sotiladigan tovarlar katta tugmalarda — keraklisini bosing, tovar darhol chekda."),
            T("Как только в чеке появилась строка, кнопки уступают место обычной работе; если блок мешает — скройте его в настройках экрана.", "Чекте сап пайда болоору менен баскычтар кадимки иштөөгө орун бошотот; блок тоскоол болсо — аны экран жөндөөлөрүндө жашырыңыз.", "As soon as the receipt has a line the buttons give way to normal work; if the block gets in the way, hide it in the screen settings.", "Fişte satır oluşunca düğmeler normal çalışmaya yer bırakır; blok engel olursa ekran ayarlarından gizleyin.", "Chekda qator paydo bo'lishi bilan tugmalar oddiy ishga o'rin bo'shatadi; blok xalaqit bersa — uni ekran sozlamalarida yashiring."),
        ],
        ["fractional_qty"] = () =>
        [
            T("В чеке введите количество дробным числом — например 2,5 м или 3,5 л; шаг и минимум касса берёт по единице товара.", "Чекте санды бөлчөк менен жазыңыз — мисалы 2,5 м же 3,5 л; кадамды жана минимумду касса товардын бирдигинен алат.", "In the receipt type the quantity as a fraction — for example 2.5 m or 3.5 l; the step and minimum come from the product's unit.", "Fişte miktarı kesirli yazın — örneğin 2,5 m veya 3,5 l; adım ve minimum ürünün birimine göre alınır.", "Chekda miqdorni kasr bilan kiriting — masalan 2,5 m yoki 3,5 l; qadam va minimumni kassa mahsulot birligidan oladi."),
            T("Метры и литры лежат в одном чеке с обычными штуками — сумма строки считается от дробного количества.", "Метрлер жана литрлер кадимки даана менен бир чекте турат — саптын суммасы бөлчөк сандан эсептелет.", "Metres and litres sit in one receipt with ordinary pieces — the line total is counted from the fractional quantity.", "Metre ve litre, normal adetlerle aynı fişte durur — satır tutarı kesirli miktardan hesaplanır.", "Metr va litrlar oddiy donalar bilan bitta chekda turadi — qator summasi kasr miqdordan hisoblanadi."),
        ],
        ["packages"] = () =>
        [
            T("Отсканируйте штрихкод коробки — в чеке сразу все штуки одной строкой (например, 200 шт).", "Кутунун штрихкодун сканерлеңиз — чекте бардык даана бир саптан дароо пайда болот (мисалы, 200 даана).", "Scan the box barcode — all the pieces appear at once in one receipt line (for example, 200 pcs).", "Kutu barkodunu okutun — tüm adetler tek satırda hemen fişe girer (örneğin 200 adet).", "Quti shtrixkodini skanerlang — barcha donalar bir qatorda darhol chekka tushadi (masalan, 200 dona)."),
            T("Отсканируйте ту же коробку ещё раз — добавится ещё одна коробка, а не одна штука.", "Ошол эле кутуну дагы бир жолу сканерлеңиз — бир даана эмес, дагы бир куту кошулат.", "Scan the same box again — one more box is added, not one piece.", "Aynı kutuyu tekrar okutun — bir adet değil, bir kutu daha eklenir.", "Xuddi shu qutini yana skanerlang — bir dona emas, yana bir quti qo'shiladi."),
        ],
        ["client_price"] = () =>
        [
            T("В чеке выберите этого клиента — появится плашка «Цена прораба», и товары с оптовой ценой пойдут по опту.", "Чекте ушул кардарды тандаңыз — «Прораб баасы» тактасы чыгат, дүң баасы бар товарлар дүң баада кетет.", "Pick this client in the receipt — a “Foreman price” badge appears and products with a wholesale price go at wholesale.", "Fişte bu müşteriyi seçin — «Usta fiyatı» etiketi çıkar, toptan fiyatı olan ürünler toptan gider.", "Chekda shu mijozni tanlang — «Prorab narxi» belgisi chiqadi, ulgurji narxi bor tovarlar ulgurji narxda ketadi."),
            T("Товар без оптовой цены остаётся по рознице — вручную ничего менять не нужно.", "Дүң баасы жок товар чекене баада калат — кол менен эч нерсени өзгөртүүнүн кереги жок.", "A product without a wholesale price stays at retail — nothing to change by hand.", "Toptan fiyatı olmayan ürün perakende kalır — elle bir şey değiştirmek gerekmez.", "Ulgurji narxi yo'q mahsulot chakana narxda qoladi — qo'lda hech narsani o'zgartirish shart emas."),
        ],
        ["price_levels"] = () =>
        [
            T("В чеке выберите клиента — товар сам пойдёт по цене его уровня («прораб», «СТО / мастер», «опт»).", "Чекте кардарды тандаңыз — товар анын деңгээлинин баасы боюнча өзү кетет («прораб», «СТО / уста», «дүң»).", "Pick the client in the receipt — the product goes at the price of their level (“foreman”, “service / master”, “wholesale”) by itself.", "Fişte müşteriyi seçin — ürün kendi seviyesinin fiyatından gider («usta», «servis / usta», «toptan»).", "Chekda mijozni tanlang — mahsulot uning darajasidagi narxda o'zi ketadi («prorab», «STO / usta», «ulgurji»)."),
            T("Другой клиент — другой уровень и другая цена: например, мастеру деталь за 900, остальным за 1 100.", "Башка кардар — башка деңгээл жана башка баа: мисалы, устага тетик 900, калгандарга 1 100.", "Another client — another level and price: for example, 900 for a master, 1,100 for everyone else.", "Başka müşteri — başka seviye ve fiyat: örneğin ustaya parça 900, diğerlerine 1 100.", "Boshqa mijoz — boshqa daraja va narx: masalan, ustaga qism 900, qolganlarga 1 100."),
        ],
        ["material_calc"] = () =>
        [
            T("Введите размеры (например, комната 4 × 5 м) — касса посчитает количество с запасом, до целых упаковок.", "Өлчөмдөрүн жазыңыз (мисалы, бөлмө 4 × 5 м) — касса санын запас менен, бүтүн таңгакка чейин эсептейт.", "Enter the dimensions (for example a 4 × 5 m room) — the till counts the amount with a reserve, up to whole packs.", "Ölçüleri yazın (örneğin 4 × 5 m oda) — kasa miktarı payıyla birlikte tam paketlere kadar hesaplar.", "O'lchamlarni kiriting (masalan, 4 × 5 m xona) — kassa miqdorni zaxira bilan butun qadoqlargacha hisoblaydi."),
            T("Нажмите «В чек» — нужное количество уже в чеке, остаётся принять оплату.", "«Чекке» баскычын басыңыз — керектүү сан чекте даяр, төлөмдү кабыл алуу гана калат.", "Press “To receipt” — the needed amount is already in the receipt, only the payment is left.", "«Fişe» düğmesine basın — gereken miktar fişte, yalnızca ödeme kalır.", "«Chekka» tugmasini bosing — kerakli miqdor chekda tayyor, to'lovni qabul qilish qoladi."),
        ],
        ["variants"] = () =>
        [
            T("В чеке выберите размер и цвет нужного варианта — у каждого свой штрихкод и свой остаток.", "Чекте керектүү варианттын өлчөмүн жана түсүн тандаңыз — ар биринин өз штрихкоду жана өз калдыгы бар.", "In the receipt choose the size and colour of the variant — each has its own barcode and its own stock.", "Fişte istenen varyantın bedenini ve rengini seçin — her birinin kendi barkodu ve stoğu vardır.", "Chekda kerakli variantning o'lchami va rangini tanlang — har birining o'z shtrixkodi va qoldig'i bor."),
            T("Покупатель передумал — смените размер прямо в строке чека, не убирая её.", "Сатып алуучу оюн өзгөртсө — саптын өзүндө өлчөмдү алмаштырыңыз, аны өчүрбөстөн.", "The customer changed their mind — change the size right in the receipt line without removing it.", "Müşteri fikrini değiştirdi — satırı silmeden bedeni doğrudan fiş satırında değiştirin.", "Xaridor fikrini o'zgartirdi — qatorni o'chirmasdan o'lchamni chek qatorining o'zida almashtiring."),
        ],
        ["consultant"] = () =>
        [
            T("На оплате выберите в блоке «Консультант», кто помог покупателю.", "Төлөмдө «Консультант» блогунда сатып алуучуга ким жардам бергенин тандаңыз.", "At payment pick in the “Consultant” block who helped the customer.", "Ödemede «Danışman» bloğunda müşteriye kimin yardım ettiğini seçin.", "To'lovda «Konsultant» blokida xaridorga kim yordam berganini tanlang."),
            T("Процент берётся из профиля выплат консультанта; итоги по людям — в отчёте по зарплате.", "Пайыз консультанттын төлөм профилинен алынат; адамдар боюнча жыйынтык — маянанын отчётунда.", "The percentage comes from the consultant's payout profile; totals per person are in the salary report.", "Yüzde danışmanın ödeme profilinden gelir; kişi başı toplamlar maaş raporundadır.", "Foiz konsultantning to'lov profilidan olinadi; kishilar bo'yicha jami — ish haqi hisobotida."),
        ],
        ["exchange"] = () =>
        [
            T("Выберите, что покупатель берёт взамен, — касса сама посчитает разницу.", "Сатып алуучу эмнени алмашып аларын тандаңыз — касса айырмасын өзү эсептейт.", "Choose what the customer takes instead — the till counts the difference itself.", "Müşterinin karşılığında ne aldığını seçin — farkı kasa kendisi hesaplar.", "Xaridor evaziga nimani olishini tanlang — farqni kassa o'zi hisoblaydi."),
            T("Примите доплату или верните деньги — обмен оформлен, разница учтена в кассе смены.", "Кошумча төлөмдү алыңыз же акчаны кайтарыңыз — алмаштыруу расмийленди, айырма смена кассасында эске алынды.", "Take the extra payment or return the money — the exchange is done and the difference is counted in the shift's cash.", "Ek ödemeyi alın veya parayı iade edin — değişim tamam, fark vardiya kasasında hesaba katılır.", "Qo'shimcha to'lovni oling yoki pulni qaytaring — almashtirish rasmiylashtirildi, farq smena kassasida hisobga olindi."),
        ],
        ["serials"] = () =>
        [
            T("Добавьте телефон или ноутбук в чек — касса попросит ввести или отсканировать серийный номер или IMEI.", "Телефонду же ноутбукту чекке кошуңуз — касса сериялык номерди же IMEI киргизүүнү же сканерлөөнү сурайт.", "Add a phone or laptop to the receipt — the till asks you to type or scan the serial number or IMEI.", "Telefonu veya dizüstü bilgisayarı fişe ekleyin — kasa seri numarasını veya IMEI'yi yazmanızı ya da okutmanızı ister.", "Telefon yoki noutbukni chekka qo'shing — kassa seriya raqami yoki IMEI ni kiritish yoki skanerlashni so'raydi."),
            T("Номер записывается в строку чека и остаётся с этой продажей.", "Номер чектин сабына жазылат жана ушул сатуу менен кошо калат.", "The number is written into the receipt line and stays with this sale.", "Numara fiş satırına yazılır ve bu satışla birlikte kalır.", "Raqam chek qatoriga yoziladi va shu sotuv bilan birga qoladi."),
        ],
        ["warranty"] = () =>
        [
            T("Продайте товар — срок гарантии в месяцах печатается в чеке (из карточки товара или по категории).", "Товарды сатыңыз — кепилдик мөөнөтү айлар менен чекке басылат (товардын карточкасынан же категория боюнча).", "Sell the product — the warranty term in months is printed on the receipt (from the product card or by category).", "Ürünü satın — garanti süresi ay olarak fişe basılır (ürün kartından veya kategoriye göre).", "Mahsulotni soting — kafolat muddati oylarda chekka chop etiladi (mahsulot kartasidan yoki kategoriya bo'yicha)."),
            T("Покупатель пришёл с возвратом — выберите причину «Гарантия»: касса сразу покажет, действует ли гарантия.", "Сатып алуучу кайтарууга келди — «Кепилдик» себебин тандаңыз: касса кепилдик иштеп жатканын дароо көрсөтөт.", "The customer comes with a return — choose the reason “Warranty”: the till shows at once whether the warranty is valid.", "Müşteri iadeyle geldi — «Garanti» nedenini seçin: kasa garantinin geçerli olup olmadığını hemen gösterir.", "Xaridor qaytarish uchun keldi — «Kafolat» sababini tanlang: kassa kafolat amal qilishini darhol ko'rsatadi."),
        ],
        ["part_numbers"] = () =>
        [
            T("Клиент называет номер — введите его в строку поиска: деталь находится по каталожному номеру или OEM.", "Кардар номерди айтат — аны издөө сабына жазыңыз: тетик каталог номери же OEM боюнча табылат.", "The client says a number — type it into the search line: the part is found by catalogue number or OEM.", "Müşteri numarayı söyler — arama satırına yazın: parça katalog numarası veya OEM ile bulunur.", "Mijoz raqamni aytadi — uni qidiruv qatoriga kiriting: qism katalog raqami yoki OEM bo'yicha topiladi."),
            T("Можно искать и «бренд + номер»; найденную деталь добавьте в чек — продажа занимает несколько секунд.", "«Бренд + номер» деп да издесе болот; табылган тетикти чекке кошуңуз — сатуу бир нече секундага созулат.", "You can also search “brand + number”; add the found part to the receipt — the sale takes a few seconds.", "«Marka + numara» ile de arayabilirsiniz; bulunan parçayı fişe ekleyin — satış birkaç saniye sürer.", "«Brend + raqam» bo'yicha ham qidirish mumkin; topilgan qismni chekka qo'shing — sotuv bir necha soniya oladi."),
        ],
        ["cross_analogs"] = () =>
        [
            T("Нужной детали нет — откройте её карточку и нажмите «Аналоги»: видны подходящие замены других брендов.", "Керектүү тетик жок — анын карточкасын ачып, «Аналогдор» баскычын басыңыз: башка бренддердин ылайыктуу алмаштыргычтары көрүнөт.", "The part you need is out — open its card and press “Analogues”: suitable replacements of other brands are shown.", "Gereken parça yok — kartını açıp «Muadiller»e basın: diğer markaların uygun yedekleri görünür.", "Kerakli qism yo'q — uning kartasini ochib, «Analoglar» tugmasini bosing: boshqa brendlarning mos almashtirgichlari ko'rinadi."),
            T("Предложите клиенту замену и добавьте её в чек — продажа не потеряна.", "Кардарга алмаштыргычты сунуштап, чекке кошуңуз — сатуу жоголгон жок.", "Offer the client a replacement and add it to the receipt — the sale is not lost.", "Müşteriye yedeği önerip fişe ekleyin — satış kaybolmadı.", "Mijozga almashtirgichni taklif qilib, chekka qo'shing — sotuv qo'ldan ketmadi."),
        ],
        ["condition"] = () =>
        [
            T("Найдите деталь в списке или в чеке — рядом видно состояние: «Б/У» или новая, покупатель не спутает.", "Тетикти тизмеден же чектен табыңыз — жанында абалы көрүнөт: «Б/У» же жаңы, сатып алуучу чаташтырбайт.", "Find the part in the list or in the receipt — its condition, used or new, shows beside it, so the buyer will not mix them up.", "Parçayı listede veya fişte bulun — yanında durumu görünür: «ikinci el» veya yeni, alıcı karıştırmaz.", "Qismni ro'yxatdan yoki chekdan toping — yonida holati ko'rinadi: «B/U» yoki yangi, xaridor adashtirmaydi."),
            T("Состояние поменялось — измените отметку в карточке, и список сразу покажет верную.", "Абал өзгөрсө — карточкада белгини алмаштырыңыз, тизме так белгини дароо көрсөтөт.", "The condition changed — change the mark in the card and the list shows the right one at once.", "Durum değişti — kartta işareti değiştirin, liste doğrusunu hemen gösterir.", "Holat o'zgardi — kartada belgini almashtiring, ro'yxat to'g'risini darhol ko'rsatadi."),
        ],
        ["storage_cell"] = () =>
        [
            T("Ищите деталь — ячейка («Стеллаж 3, полка B») видна рядом с ней, склад обходить не надо.", "Тетикти издеңиз — уячасы («3-стеллаж, B текче») жанында көрүнөт, кампаны кыдыруунун кереги жок.", "Look up the part — its cell (“Rack 3, shelf B”) is shown next to it, no need to walk the warehouse.", "Parçayı arayın — gözü («Raf 3, bölme B») yanında görünür, depoyu dolaşmaya gerek yok.", "Qismni qidiring — katagi («3-javon, B tokcha») yonida ko'rinadi, omborni aylanib chiqish shart emas."),
            T("Деталь переложили — поменяйте ячейку в карточке, и подсказка у всех будет верной.", "Тетикти башка жерге койсоңуз — карточкада уячаны алмаштырыңыз, эскертүү бардыгында так болот.", "The part was moved — change the cell in the card and everyone's hint will be right.", "Parça başka yere kondu — kartta gözü değiştirin, ipucu herkes için doğru olur.", "Qism boshqa joyga qo'yildi — kartada katakni o'zgartiring, eslatma hamma uchun to'g'ri bo'ladi."),
        ],
        ["sto_price"] = () =>
        [
            T("В чеке выберите клиента, отмеченного «СТО / мастер», — касса сама поставит цену СТО (900 вместо 1 100).", "Чекте «СТО / уста» деп белгиленген кардарды тандаңыз — касса СТО баасын өзү коёт (1 100дүн ордуна 900).", "In the receipt choose a client marked “Garage / mechanic” — the till sets the garage price itself (900 instead of 1,100).", "Fişte «Servis / usta» işaretli müşteriyi seçin — kasa servis fiyatını kendisi koyar (1 100 yerine 900).", "Chekda «STO / usta» deb belgilangan mijozni tanlang — kassa STO narxini o'zi qo'yadi (1 100 o'rniga 900)."),
            T("Нет цены СТО или она выше розницы — останется розничная, кассир увидит подсказку.", "СТО баасы жок же ал чекене баадан жогору болсо — чекене баа калат, кассир эскертүүнү көрөт.", "No garage price or it is above retail — the retail price stays and the cashier sees a hint.", "Servis fiyatı yok ya da perakendeden yüksek — perakende kalır, kasiyer ipucu görür.", "STO narxi yo'q yoki chakanadan yuqori bo'lsa — chakana narx qoladi, kassir eslatmani ko'radi."),
        ],
        ["return_rules"] = () =>
        [
            T("Оформите возврат: деталь куплена в срок — касса разрешит; срок вышел — обычный возврат не оформить.", "Кайтарууну расмийлеңиз: тетик мөөнөтүндө сатылып алынса — касса уруксат берет; мөөнөт өтсө — кадимки кайтарууну жасоого болбойт.", "Make a return: the part was bought within the term — the till allows it; the term is over — an ordinary return cannot be made.", "İade yapın: parça süresi içinde alındıysa kasa izin verir; süre geçtiyse normal iade yapılamaz.", "Qaytarishni rasmiylashtiring: qism muddatida olingan bo'lsa — kassa ruxsat beradi; muddat o'tgan bo'lsa — oddiy qaytarish rasmiylashtirilmaydi."),
            T("Установленную деталь и электрику касса не примет назад, если это запрещено в настройках сферы, — правила помнить не нужно.", "Сфера жөндөөлөрүндө тыюу салынса, орнотулган тетикти жана электр тетиктерин касса кайра албайт — эрежелерди эстеп жүрүүнүн кереги жок.", "An installed part or electrics will not be taken back if the sphere settings forbid it — you do not have to remember the rules.", "Alan ayarları yasaklıyorsa takılmış parça ve elektrik iade alınmaz — kuralları hatırlamak gerekmez.", "Soha sozlamalarida taqiqlangan bo'lsa, o'rnatilgan qism va elektrikani kassa qaytarib olmaydi — qoidalarni eslab yurish shart emas."),
        ],
        ["customer_orders"] = () =>
        [
            T("Нужной детали нет — откройте «Заказ под клиента», впишите клиента, деталь и предоплату.", "Керектүү тетик жок — «Кардарга заказ» терезесин ачып, кардарды, тетикти жана алдын ала төлөмдү жазыңыз.", "The needed part is out — open “Customer order”, enter the client, the part and the prepayment.", "Gereken parça yok — «Müşteri siparişi»ni açıp müşteriyi, parçayı ve ön ödemeyi yazın.", "Kerakli qism yo'q — «Mijoz uchun buyurtma» oynasini ochib, mijoz, qism va oldindan to'lovni kiriting."),
            T("Деталь пришла — оформите выдачу, клиент доплачивает остаток; отмена заказа — только по PIN владельца.", "Тетик келди — берүүнү расмийлеңиз, кардар калганын төлөйт; заказды жокко чыгаруу — ээсинин PIN коду менен гана.", "The part has arrived — make the handover, the client pays the rest; cancelling the order needs the owner's PIN.", "Parça geldi — teslimi yapın, müşteri kalanı öder; siparişi iptal etmek için sahip PIN'i gerekir.", "Qism keldi — topshirishni rasmiylashtiring, mijoz qolganini to'laydi; buyurtmani bekor qilish faqat egasining PIN kodi bilan."),
        ],
        ["category_tiles"] = () =>
        [
            T("Нажмите плитку категории — откроется список её товаров; нажатие на товар кладёт его в чек.", "Категориянын плиткасын басыңыз — анын товарларынын тизмеси ачылат; товарды басканда ал чекке түшөт.", "Tap a category tile — the list of its products opens; a tap on a product puts it into the receipt.", "Kategori kutusuna dokunun — ürün listesi açılır; ürüne dokunmak onu fişe koyar.", "Kategoriya plitkasini bosing — uning tovarlari ro'yxati ochiladi; tovarni bossangiz, u chekka tushadi."),
            T("«← Все категории» возвращает к плиткам; поиск и группы F1–F12 работают поверх всего каталога.", "«← Бардык категориялар» плиткаларга кайтарат; издөө жана F1–F12 топтору бүт каталогдун үстүнөн иштейт.", "“← All categories” goes back to the tiles; search and the F1–F12 groups work over the whole catalog.", "«← Tüm kategoriler» kutulara döner; arama ve F1–F12 grupları tüm katalog üzerinde çalışır.", "«← Barcha kategoriyalar» plitkalarga qaytaradi; qidiruv va F1–F12 guruhlari butun katalog ustidan ishlaydi."),
        ],
        ["volume_price"] = () =>
        [
            T("В чеке наберите количество — цена строки сама станет подходящей ступенью, а под строкой видна подпись вроде «Опт от 10 — 450».", "Чекте санды терсеңиз — саптын баасы ылайыктуу баскычка өзү өзгөрөт, саптын астында «Дүң 10дон — 450» сыяктуу жазуу көрүнөт.", "Type the quantity in the receipt — the line price becomes the fitting tier by itself, and a note like “Wholesale from 10 — 450” shows under the line.", "Fişte miktarı yazın — satır fiyatı uygun basamağa kendiliğinden döner, satırın altında «Toptan 10'dan — 450» gibi bir not görünür.", "Chekda miqdorni kiriting — qator narxi mos pog'onaga o'zi o'zgaradi, qator ostida «Ulgurji 10 dan — 450» kabi yozuv ko'rinadi."),
            T("Цену, введённую вручную, касса не трогает — ступени её не перепишут.", "Кол менен киргизилген баага касса тийбейт — баскычтар аны кайра жазбайт.", "A price typed by hand is left alone — the tiers will not overwrite it.", "Elle yazılan fiyata kasa dokunmaz — basamaklar onu değiştirmez.", "Qo'lda kiritilgan narxga kassa tegmaydi — pog'onalar uni qayta yozmaydi."),
        ],
        ["haggle"] = () =>
        [
            T("Покупатель торгуется — нажмите «Торг» у строки или у всего чека и выберите «До 10 / 50 / 100»: сумма округлится вниз в пользу покупателя.", "Сатып алуучу соодалашат — саптагы же бүт чектеги «Соодалашуу» баскычын басып, «10 / 50 / 100 чейин» тандаңыз: сумма сатып алуучунун пайдасына төмөн тегеректелет.", "The customer haggles — press “Haggle” on a line or on the whole receipt and choose “To 10 / 50 / 100”: the sum rounds down in the customer's favour.", "Müşteri pazarlık yapar — satırda veya tüm fişte «Pazarlık»a basıp «10 / 50 / 100'e kadar»ı seçin: tutar müşteri lehine aşağı yuvarlanır.", "Xaridor savdolashadi — qatorda yoki butun chekda «Savdolashuv» ni bosib, «10 / 50 / 100 gacha» ni tanlang: summa xaridor foydasiga pastga yaxlitlanadi."),
            T("Или нажмите «Договорились за …» и впишите итоговую сумму; большая скидка потребует PIN руководителя.", "Же «Макул болдук …» баскычын басып, жыйынтык сумманы жазыңыз; чоң арзандатууга жетекчинин PIN коду керек болот.", "Or press “Agreed for …” and enter the final sum; a big discount asks for the manager's PIN.", "Ya da «Anlaşılan tutar …»a basıp son tutarı yazın; büyük indirim için yönetici PIN'i istenir.", "Yoki «Kelishilgan summa …» ni bosib, yakuniy summani kiriting; katta chegirma uchun rahbarning PIN kodi talab qilinadi."),
        ],
        ["currencies"] = () =>
        [
            T("На оплате наличными в блоке «Принято в валюте» выберите USD, RUB или CNY — только те, у которых задан курс.", "Накта төлөмдө «Валютада алынды» блогунда USD, RUB же CNY тандаңыз — курсу коюлгандары гана.", "In cash payment pick USD, RUB or CNY in the “Received in currency” block — only those with a rate set.", "Nakit ödemede «Dövizle alınan» bloğunda USD, RUB veya CNY seçin — yalnızca kuru girilmiş olanlar.", "Naqd to'lovda «Valyutada qabul qilindi» blokida USD, RUB yoki CNY ni tanlang — faqat kursi belgilanganlari."),
            T("Впишите сумму в валюте (например, 50 $) — касса пересчитает её в сомы по курсу компании и покажет сдачу в сомах.", "Валютадагы сумманы жазыңыз (мисалы, 50 $) — касса аны компаниянын курсу боюнча сомго которуп, кайтарымды сом менен көрсөтөт.", "Enter the amount in currency (for example $50) — the till converts it to som at the company rate and shows the change in som.", "Dövizdeki tutarı yazın (örneğin 50 $) — kasa şirket kuruyla somuna çevirir ve para üstünü som olarak gösterir.", "Valyutadagi summani kiriting (masalan, 50 $) — kassa uni kompaniya kursi bo'yicha so'mga o'giradi va qaytimni so'mda ko'rsatadi."),
        ],
        ["invoice_cargo"] = () =>
        [
            T("Заполните перевозчика, город или адрес получателя и трек-номер — они сохранятся в самой накладной.", "Ташуучуну, алуучунун шаарын же дарегин жана трек-номерди толтуруңуз — алар накладнойдун өзүндө сакталат.", "Fill in the carrier, the recipient's city or address and the track number — they are saved in the invoice itself.", "Taşıyıcıyı, alıcının şehrini veya adresini ve takip numarasını doldurun — bunlar irsaliyenin kendisinde saklanır.", "Tashuvchi, qabul qiluvchining shahri yoki manzili va trek-raqamni to'ldiring — ular hisob-fakturaning o'zida saqlanadi."),
            T("В каждой строке укажите «Мест» и «Вес брутто, кг»; печать A4 покажет блок «Карго» под итогами.", "Ар бир сапта «Орун» жана «Брутто салмагы, кг» көрсөтүңүз; A4 басмасында жыйынтыктын астында «Карго» блогу чыгат.", "Set “Places” and “Gross weight, kg” in each line; the A4 printout shows a “Cargo” block under the totals.", "Her satırda «Yer» ve «Brüt ağırlık, kg» girin; A4 baskısında toplamların altında «Kargo» bloğu çıkar.", "Har bir qatorda «Joy» va «Brutto og'irlik, kg» ni ko'rsating; A4 chop etishda jami ostida «Kargo» bloki chiqadi."),
        ],
    };

    /// <summary>Шаги «как пользоваться» из таблицы <see cref="ExtraSteps"/> (после «включить» и «где найти»); пусто — для кода их нет.</summary>
    public static IReadOnlyList<string> ExtraStepsOf(string key) => ExtraSteps.TryGetValue(key, out var f) ? f() : [];

    /// <summary>Коды, у которых есть дописанные шаги «как пользоваться» (для теста полноты).</summary>
    public static IReadOnlyCollection<string> ExtraStepsKeys => ExtraSteps.Keys;

    /// <summary>Дописать к шагам карточки «как пользоваться» — только те, которых ещё нет (повторный вызов ничего не удваивает), всего не больше шести.</summary>
    private static void AppendExtraSteps(MarketplaceItem item, string key)
    {
        var extra = ExtraStepsOf(key);
        if (extra.Count == 0)
            return;
        item.HowTo = item.HowTo.Concat(extra.Where(s => !item.HowTo.Contains(s))).Take(6).ToList();
    }
}
