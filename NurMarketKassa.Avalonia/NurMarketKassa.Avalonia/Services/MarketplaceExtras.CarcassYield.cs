namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-01 (1.18.0): дополнения страницы «Выход мяса при приходе» (см. MarketplaceExtras.cs). Факты — по коду CarcassYield / ReceivingLineVm.Carcass / WarehouseWindow.ReceivingCarcass /
// PurchaseReceivingService.AppendCarcassNotes: кнопка «Выход мяса» — у строки «Склад → Приёмка» с единицей кг (или г), не в режиме «Упаковками»; блок «Куплено · Цена за кг · Сумма закупки · Выход % · В продажу»,
// из каждой пары (цена / сумма, выход / вес) главное то, что вписали последним; «Кол-во» строки = вес в продажу, «Закупка» = себестоимость кг в продаже (сумма ÷ вес, до 4 знаков — отсюда возможная
// копейка разницы в итоге прихода); выход > 100 % или вес в продажу больше купленного — красная причина, строку не проведут; в примечание документа прихода (при поставщике) — «Брутто 300 кг, выход 75 %,
// отходы 75 кг»; выход по товару запоминается на этой кассе при проведении прихода (файл рядом с данными кассы, в карточку товара на сервере не пишется); Enter ведёт по полям блока, поля ≥ 44 px.
// Модуль бесплатный, по умолчанию выключен, включается и выключается без перезапуска. Кадры — 6 настоящих окон «Склад → Приёмка» (MarketplaceShots.CarcassYieldTests.cs); окна для примечания прихода
// в кассе нет — оно уходит на сервер вместе с приходом, поэтому в кадрах его нет.
public static partial class MarketplaceExtras
{
    // 2026-12-12: в «Как работает» добавлено «Туша → разделить на категории» и раздел «Туши» (ТЗ «Учёт мяса»); число пунктов «Что внутри» и бейджей не менялось (тест ждёт 3 бейджа и 3–6 пунктов).
    private static MarketplaceExtra CarcassYield() => new()
    {
        // 2026-12-13 (решение владельца): плитка «Мясо: выход и учёт туш» — выход при приходе + разделка туши, список «Туши», прибыль по туше.
        Tagline = T("Купили тушу — вес и цена килограмма пересчитаются сами; разделили на части — видны остаток и прибыль с каждой туши", "Союш сатып алдыңыз — салмак жана килонун баасы өзү кайра эсептелет; бөлүктөргө бөлдүңүз — ар бир союштун калдыгы жана пайдасы көрүнөт",
            "You bought a carcass — the weight and the price per kilogram recalculate themselves; cut it into parts — see the remainder and profit of each carcass", "Karkas aldınız — ağırlık ve kilogram fiyatı kendiliğinden yeniden hesaplanır; parçalara ayırdınız — her karkasın kalanı ve kârı görünür", "Tusha sotib oldingiz — vazn va kilogramm narxi o'zi qayta hisoblanadi; qismlarga bo'ldingiz — har bir tushaning qoldig'i va foydasi ko'rinadi"),
        Facts =
        [
            T("Выход в % и себестоимость кг сами", "Чыгым % жана 1 кг баасы өзү эсептелет", "Yield in % and cost per kg by itself", "Verim % ve kilo maliyeti kendiliğinden", "Chiqish % va kilo tannarxi o'zi"),
            T("Разделка туши и прибыль по ней", "Союшту бөлүү жана андан пайда", "Carcass cutting and its profit", "Karkas bölme ve kârı", "Tushani bo'lish va uning foydasi"),
            T("Бесплатно", "Акысыз", "Free", "Ücretsiz", "Bepul"),
        ],
        AutoNote = T("Работает в «Склад → Приёмка»: включили — и у весовых товаров (кг) в строке появляется кнопка «Выход мяса», без перезапуска. У штучных товаров кнопки нет, остальная приёмка не меняется. Целую тушу можно разделить на категории: «Параметры → Туша → разделить» — один приход, вес и себестоимость каждой категории; продажи и прибыль по туше — в «Тушах».",
            "«Кампа → Кабыл алуу» ичинде иштейт: күйгүздүңүз — салмактуу товарлардын (кг) сабында «Эттин чыгымы» баскычы пайда болот, кайра күйгүзбөстөн. Даана товарларда баскыч жок, калган кабыл алуу өзгөрбөйт. Бүтүн союшту категорияларга бөлүүгө болот: «Параметрлер → Союш → бөлүү» — бир кирүү, ар бир категориянын салмагы жана өздүк баасы; союш боюнча сатуулар жана пайда «Союштарда».",
            "Works in “Warehouse → Receiving”: switch it on and weighed products (kg) get a “Meat yield” button in the row, no restart. Piece products have no button and the rest of receiving does not change. A whole carcass can be split into categories: “Options → Carcass → split” — one delivery, each category gets its weight and cost; the carcass sales and profit are in “Carcasses”.",
            "«Depo → Mal kabul» içinde çalışır: açtığınızda tartılı ürünlerin (kg) satırında «Et verimi» düğmesi çıkar, yeniden başlatmadan. Adetli ürünlerde düğme yok, mal kabulün geri kalanı değişmez. Bütün karkas kategorilere bölünebilir: «Seçenekler → Karkas → böl» — tek giriş, her kategorinin ağırlığı ve maliyeti; karkasın satış ve kârı «Karkaslar»da.",
            "«Ombor → Qabul qilish» ichida ishlaydi: yoqdingiz — tarozidagi tovarlarning (kg) qatorida «Go'sht chiqishi» tugmasi chiqadi, qayta ishga tushirmasdan. Donali tovarlarda tugma yo'q, qabulning qolgan qismi o'zgarmaydi. Butun tushani kategoriyalarga bo'lish mumkin: «Parametrlar → Tusha → bo'lish» — bitta kirim, har bir kategoriyaning vazni va tannarxi; tusha bo'yicha sotuv va foyda «Tushalar»da."),
        Requirements =
        [
            T("Весовой товар в приёмке: единица «кг» (или «г»), приём не в режиме «Упаковками»",
                "Кабыл алуудагы салмактуу товар: бирдиги «кг» (же «г»), кабыл алуу «Таңгактар менен» режиминде эмес",
                "A weighed product in receiving: unit “kg” (or “g”), receiving not in the “By packs” mode",
                "Mal kabulde tartılı ürün: birimi «kg» (veya «g»), kabul «Paketlerle» modunda değil",
                "Qabuldagi tarozi tovari: birligi «kg» (yoki «g»), qabul «Qadoqlar bilan» rejimida emas"),
            T("Доступ к «Склад → Приёмка» — как для обычного прихода: отдельных прав не нужно",
                "«Кампа → Кабыл алуу» бөлүмүнө жеткиликтүүлүк — кадимки киреше сыяктуу: өзүнчө укук керек эмес",
                "Access to “Warehouse → Receiving”, as for an ordinary delivery: no separate rights needed",
                "«Depo → Mal kabul» erişimi sıradan giriş gibi: ayrı yetki gerekmez",
                "«Ombor → Qabul qilish» ga kirish — oddiy kirim kabi: alohida huquq kerak emas"),
            T("В строке обязательно «Куплено» (вес с костью) и одно из двух: выход в % или вес в продажу",
                "Сапта «Сатып алынды» (сөөгү менен салмагы) милдеттүү жана экөөнүн бири: чыгым % менен же сатуудагы салмак",
                "The row needs “Bought” (weight with bones) and one of two: the yield in % or the weight for sale",
                "Satırda «Alınan» (kemikli ağırlık) şart ve ikisinden biri: verim % veya satış ağırlığı",
                "Qatorda «Sotib olindi» (suyagi bilan vazn) shart va ikkitadan biri: chiqish % yoki sotuvdagi vazn"),
            T("Включается в Маркетплейсе одной кнопкой: бесплатно, по умолчанию выключено; расчёт идёт в кассе, не зависит от связи",
                "Маркетплейстен бир баскыч менен күйгүзүлөт: акысыз, демейки өчүк; эсептөө кассада жүрөт, байланышка көз каранды эмес",
                "Switched on in the Marketplace with one button: free, off by default; the calculation runs in the till and does not depend on the connection",
                "Pazaryeri'nden tek düğmeyle açılır: ücretsiz, varsayılan olarak kapalı; hesap kasada yapılır, bağlantıya bağlı değildir",
                "Marketpleysda bitta tugma bilan yoqiladi: bepul, odatda o'chiq; hisob kassada bajariladi, aloqaga bog'liq emas"),
        ],
        Related = ["module:plu_catalog", "scales", "module:expiry_batches", "module:scales_labels"],
        Inside =
        [
            T("Кнопка «Выход мяса» в строке весового товара. В блоке пять полей: «Куплено», «Цена за кг», «Сумма закупки», «Выход, %», «В продажу»; Enter ведёт к следующему полю, поля крупные — под палец",
                "Салмактуу товардун сабында «Эттин чыгымы» баскычы. Блокто беш талаа: «Сатып алынды», «1 кг баасы», «Сатып алуу суммасы», «Чыгым, %», «Сатууга»; Enter кийинки талаага алып барат, талаалар чоң — манжага ылайыктуу",
                "The “Meat yield” button in the row of a weighed product. The block has five fields: “Bought”, “Price per kg”, “Purchase total”, “Yield, %”, “For sale”; Enter moves to the next field, the fields are big — made for a finger",
                "Tartılı ürünün satırında «Et verimi» düğmesi. Blokta beş alan var: «Alınan», «kg fiyatı», «Alış tutarı», «Verim, %», «Satışa»; Enter bir sonraki alana geçirir, alanlar büyük — parmağa uygun",
                "Tarozidagi tovar qatorida «Go'sht chiqishi» tugmasi. Blokda beshta maydon: «Sotib olindi», «1 kg narxi», «Xarid summasi», «Chiqish, %», «Sotuvga»; Enter keyingi maydonga o'tkazadi, maydonlar katta — barmoqqa qulay"),
            T("Выход можно вписать в процентах или сразу вес, который идёт в продажу — второе число касса считает сама. То же с ценой за кг и суммой закупки: главное — то, что вписали последним",
                "Чыгымды пайыз менен же сатууга кете турган салмакты түз эле жазсаңыз болот — экинчи санды касса өзү эсептейт. Килонун баасы жана сатып алуу суммасы да ошондой: негизгиси — акыркы жазганыңыз",
                "Enter the yield in percent or the weight that goes on sale directly — the till works out the other number. The same with the price per kg and the purchase total: the one you entered last is the main one",
                "Verimi yüzde olarak ya da doğrudan satışa gidecek ağırlığı yazabilirsiniz — diğer sayıyı kasa hesaplar. Kilo fiyatı ve alış tutarı da öyle: son yazdığınız esastır",
                "Chiqishni foizda yoki to'g'ridan-to'g'ri sotuvga ketadigan vaznni yozishingiz mumkin — ikkinchi sonni kassa o'zi hisoblaydi. Kilo narxi va xarid summasi ham shunday: asosiysi — oxirgi yozganingiz"),
            T("Под полями — итоговая строка: «Куплено 300 кг → в продаже 225 кг (отходы 75 кг · 25 %) · себестоимость 533,33 сом/кг». В «Кол-во» строки встаёт вес в продажу, в «Закупка» — цена кг в продаже; прибыль в итогах считается от неё",
                "Талаалардын астында — жыйынтык сап: «Сатып алынды 300 кг → сатууда 225 кг (калдык 75 кг · 25 %) · өздүк баа 533,33 сом/кг». Сабдын «Саны» талаасына сатуудагы салмак, «Сатып алуу» талаасына сатыктагы килонун баасы коюлат; жыйынтыктагы пайда ошондон эсептелет",
                "Under the fields is a summary line: “Bought 300 kg → for sale 225 kg (waste 75 kg · 25 %) · cost 533.33 som/kg”. The row's “Qty” gets the weight for sale and “Purchase” gets the price of a kg on sale; the profit in the totals is counted from it",
                "Alanların altında özet satır: «Alınan 300 kg → satışta 225 kg (fire 75 kg · %25) · maliyet 533,33 som/kg». Satırın «Adet» alanına satış ağırlığı, «Alış» alanına satıştaki kilo fiyatı yazılır; toplamlardaki kâr bundan hesaplanır",
                "Maydonlar ostida — yakuniy qator: «Sotib olindi 300 kg → sotuvda 225 kg (chiqindi 75 kg · 25 %) · tannarx 533,33 so'm/kg». Qatorning «Soni» maydoniga sotuvdagi vazn, «Xarid» maydoniga sotuvdagi kilo narxi qo'yiladi; yakunlardagi foyda shundan hisoblanadi"),
            T("Поставщику платите всю сумму: «К оплате поставщику: 120 000,00 сом» — выход её не меняет. Цена хранится до 4 знаков, поэтому в итоге прихода может выйти разница в копейку",
                "Жеткирүүчүгө бүт сумманы төлөйсүз: «Жеткирүүчүгө төлөө: 120 000,00 сом» — чыгым аны өзгөртпөйт. Баа 4 цифрага чейин сакталат, ошондуктан кирешенин жыйынтыгында бир тыйынга айырма чыгышы мүмкүн",
                "You pay the supplier the whole amount: “To pay the supplier: 120,000.00 som” — the yield does not change it. The price is stored up to 4 decimals, so the delivery total may differ by a kopeck",
                "Tedarikçiye tüm tutarı ödersiniz: «Tedarikçiye ödenecek: 120.000,00 som» — verim bunu değiştirmez. Fiyat 4 basamağa kadar saklanır, bu yüzden giriş toplamında bir kuruşluk fark çıkabilir",
                "Yetkazib beruvchiga butun summani to'laysiz: «Yetkazib beruvchiga to'lanadi: 120 000,00 so'm» — chiqish uni o'zgartirmaydi. Narx 4 xonagacha saqlanadi, shuning uchun kirim yakunida bir tiyin farq chiqishi mumkin"),
            T("В примечание прихода (у прихода с поставщиком) пишется «Брутто 300 кг, выход 75 %, отходы 75 кг»; выход запоминается по товару на этой кассе — в следующий раз тот же процент уже стоит в поле. Выход больше 100 % такую строку не пропустит",
                "Кирешенин эскертмесине (жеткирүүчүсү бар кирешеде) «Брутто 300 кг, чыгым 75 %, калдык 75 кг» жазылат; чыгым ушул кассада товар боюнча эсте калат — кийинки жолу ошол эле пайыз талаада турат. 100 %дан ашкан чыгым мындай сапты өткөрбөйт",
                "The delivery note (for a delivery with a supplier) gets “Gross 300 kg, yield 75 %, waste 75 kg”; the yield is remembered per product on this till — next time the same percent is already in the field. A yield above 100 % will not let the row through",
                "Giriş notuna (tedarikçili girişte) «Brüt 300 kg, verim %75, fire 75 kg» yazılır; verim bu kasada ürün başına hatırlanır — bir sonraki sefer aynı yüzde alanda hazır durur. %100'ün üstündeki verim satırı geçirmez",
                "Kirim izohiga (yetkazib beruvchili kirimda) «Brutto 300 kg, chiqish 75 %, chiqindi 75 kg» yoziladi; chiqish shu kassada tovar bo'yicha eslab qolinadi — keyingi safar o'sha foiz maydonda turadi. 100 % dan oshgan chiqish bunday qatorni o'tkazmaydi"),
            // 2026-12-13: учёт туш (разделка на категории, список «Туши», прибыль по туше) — шестой пункт «Что внутри»; число пунктов не больше 6.
            T("Тушу целиком можно разделить на части (вырезка, рёбра, фарш…): у каждой свой вес и себестоимость. Список «Туши» — остаток и прибыль с каждой туши; в карточке туши — продано, остаток и расходы по каждой части",
                "Бүтүн союшту бөлүктөргө бөлүүгө болот (филе, кабырга, фарш…): ар биринин өз салмагы жана өздүк баасы бар. «Союштар» тизмеси — ар бир союштун калган салмагы жана пайдасы; союштун карточкасында ар бир бөлүк боюнча сатылганы, калганы жана чыгымдар",
                "A whole carcass can be cut into parts (tenderloin, ribs, mince…): each gets its own weight and cost. The “Carcasses” list shows the remainder and profit of each carcass; the carcass card shows sold, remaining and expenses for each part",
                "Bütün karkas parçalara ayrılabilir (bonfile, kaburga, kıyma…): her birinin kendi ağırlığı ve maliyeti olur. «Karkaslar» listesi her karkasın kalanını ve kârını gösterir; karkas kartında her parça için satılan, kalan ve giderler görünür",
                "Butun tushani qismlarga bo'lish mumkin (bel go'sht, qovurg'a, qiyma…): har birining o'z vazni va tannarxi bor. «Tushalar» ro'yxati har bir tushaning qoldig'i va foydasini ko'rsatadi; tusha kartochkasida har bir qism bo'yicha sotilgani, qolgani va xarajatlar ko'rinadi"),
        ],
        Frames =
        [
            new(1, T("Склад → Приёмка: у весового товара (кг) есть кнопка «Выход мяса», у штучного нет", "Кабыл алуу: салмактуу товарда (кг) «Эттин чыгымы» баскычы бар, даанада жок",
                "Receiving: a weighed product (kg) has a “Meat yield” button, a piece product does not", "Mal kabul: tartılı üründe (kg) «Et verimi» düğmesi var, adetlide yok", "Qabul qilish: tarozidagi tovarda (kg) «Go'sht chiqishi» tugmasi bor, donada yo'q")),
            new(2, T("Нажали кнопку: куплено 300 кг по 400 сом, выход пока 100 % — всё идёт в продажу", "Баскыч басылды: 300 кг, килосу 400 сом, чыгым азырынча 100 % — баары сатууга",
                "Button pressed: 300 kg bought at 400 som, yield still 100 % — all of it goes on sale", "Düğmeye basıldı: kilosu 400 som olan 300 kg, verim henüz %100 — hepsi satışa", "Tugma bosildi: 300 kg, kilosi 400 so'm, chiqish hozircha 100 % — hammasi sotuvga")),
            new(3, T("75 %: в продажу 225 кг, отходы 75 кг, 533,33 сом/кг; поставщику — 120 000 сом", "75 %: сатууга 225 кг, калдык 75 кг, 533,33 сом/кг; жеткирүүчүгө — 120 000 сом",
                "75 %: 225 kg on sale, 75 kg waste, 533.33 som/kg; supplier gets 120,000 som", "%75: satışa 225 kg, fire 75 kg, 533,33 som/kg; tedarikçiye 120.000 som", "75 %: sotuvga 225 kg, chiqindi 75 kg, 533,33 so'm/kg; yetkazib beruvchiga 120 000 so'm")),
            new(4, T("Или впишите вес в продажу — 225 кг: выход 75 % посчитается сам", "Же сатууга кете турган салмакты жазыңыз — 225 кг: чыгым 75 % өзү эсептелет",
                "Or enter the weight for sale — 225 kg: the 75 % yield is worked out by itself", "Ya da satışa gidecek ağırlığı yazın — 225 kg: %75 verim kendiliğinden hesaplanır", "Yoki sotuvga ketadigan vaznni yozing — 225 kg: 75 % chiqish o'zi hisoblanadi")),
            new(5, T("Выход больше 100 % — красная подсказка, такую строку не проведут", "Чыгым 100 %дан ашса — кызыл эскертүү, мындай сап өткөрүлбөйт",
                "A yield above 100 % — a red hint, such a row cannot be posted", "Verim %100'ün üstündeyse — kırmızı uyarı, böyle satır kaydedilmez", "Chiqish 100 % dan oshsa — qizil ogohlantirish, bunday qator o'tkazilmaydi")),
            new(6, T("Следующий приход той же говядины: выход 75 % подставлен сам, можно изменить", "Ушул эле уй этинин кийинки кирешеси: чыгым 75 % өзү коюлду, өзгөртсө болот",
                "The next delivery of the same beef: 75 % is filled in, you can change it", "Aynı sığır etinin bir sonraki girişi: %75 kendiliğinden yazıldı, değiştirebilirsiniz", "Xuddi shu mol go'shtining keyingi kirimi: 75 % o'zi qo'yildi, o'zgartirsa bo'ladi")),
        ],
    };
}
