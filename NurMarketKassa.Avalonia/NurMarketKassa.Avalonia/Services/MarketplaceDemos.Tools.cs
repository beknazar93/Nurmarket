using System.Collections.Generic;
using static NurMarketKassa.AvaloniaHost.Services.MockDsl;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-11 (решение владельца: пункт «Доп. функции» убран, каждая функция — своя плитка): демонстрация «как работает» (макет из простых частей, 3 шага + «Что получите») для плиток
// MarketplaceToolCards: итог дня, загрузка товаров / клиентов / накладной из файла, калькуляция, «Удалено из чека», заказы с сайта, настройки витрины. Имена, номера и суммы выдуманные.
public static partial class MarketplaceDemos
{
    private static void AddGroupTools(Dictionary<string, MarketplaceDemoEntry> d)
    {
        // ── Итог дня ──
        d[MarketplaceToolCards.DaySummary] = new(() =>
        [
            Step(T("1. Откройте «Итог дня»", "1. «Күндүн жыйынтыгын» ачыңыз", "1. Open “Day summary”", "1. «Gün özeti»ni açın", "1. «Kun yakuni»ni oching"),
                T("Итог дня", "Күндүн жыйынтыгы", "Day summary", "Gün özeti", "Kun yakuni"),
                Total(T("Выручка за сегодня", "Бүгүнкү түшүм", "Revenue today", "Bugünkü ciro", "Bugungi tushum"), "126 400", true),
                Row(T("Чеков", "Чектер", "Receipts", "Fişler", "Cheklar"), "84")),
            Step(T("2. Видно, как заплатили", "2. Кантип төлөшкөнү көрүнөт", "2. See how customers paid", "2. Nasıl ödendiği görünür", "2. Qanday to'langani ko'rinadi"),
                T("Итог дня · Оплаты", "Күндүн жыйынтыгы · Төлөмдөр", "Day summary · Payments", "Gün özeti · Ödemeler", "Kun yakuni · To'lovlar"),
                Row(T("Наличные", "Накталай", "Cash", "Nakit", "Naqd"), "88 000"),
                Row(T("Безнал", "Накталайсыз", "Non-cash", "Nakitsiz", "Naqdsiz"), "27 400"),
                Row(T("В долг", "Карызга", "On credit", "Veresiye", "Qarzga"), "11 000", MockTone.Warn, true)),
            Step(T("3. И что скоро закончится", "3. Жана эмне жакында түгөнөт", "3. And what runs out soon", "3. Ve neyin yakında biteceği", "3. Va nima tez orada tugaydi"),
                T("Итог дня · Заканчивается", "Күндүн жыйынтыгы · Түгөнөт", "Day summary · Running low", "Gün özeti · Azalanlar", "Kun yakuni · Tugayapti"),
                Row(T("Чайник Bosch 1,7 л", "Bosch чайниги 1,7 л", "Bosch kettle 1.7 l", "Bosch çaydanlık 1,7 l", "Bosch choynak 1,7 l"), T("осталось 2", "калды 2", "2 left", "2 kaldı", "2 ta qoldi"), MockTone.Bad, true),
                Note(T("12 товаров ниже минимального остатка", "12 товар минималдуу калдыктан төмөн", "12 items below the minimum stock", "12 ürün asgari stokun altında", "12 ta tovar minimal qoldiqdan past"), MockTone.Warn)),
        ],
        () =>
        [
            Gain("chart-bar", T("Всё за день", "Күндүн баары", "The whole day", "Bütün gün", "Butun kun"), T("Выручка, чеки и оплаты на одном экране.", "Түшүм, чектер жана төлөмдөр бир экранда.", "Revenue, receipts and payments on one screen.", "Ciro, fişler ve ödemeler tek ekranda.", "Tushum, cheklar va to'lovlar bitta ekranda.")),
            Gain("book-account-outline", T("Долги на виду", "Карыздар көрүнүп турат", "Debts in sight", "Borçlar göz önünde", "Qarzlar ko'z oldida"), T("Сколько продано в долг и сколько должны.", "Канча карызга сатылды жана канча карыз.", "How much was sold on credit and how much is owed.", "Ne kadar veresiye satıldı ve ne kadar borç var.", "Qancha qarzga sotildi va qancha qarz bor.")),
            Gain("package-variant-closed", T("Что заказать", "Эмнени заказ кылуу", "What to reorder", "Neyi sipariş etmeli", "Nimani buyurtma qilish"), T("Товары ниже минимума — до того, как они закончатся.", "Минимумдан төмөн товарлар — түгөнүп калганга чейин.", "Items below the minimum — before they run out.", "Asgarinin altındaki ürünler — bitmeden önce.", "Minimumdan past tovarlar — tugamasdan oldin.")),
        ]);

        // ── Загрузка товаров из файла ──
        d[MarketplaceToolCards.ImportGoods] = new(() =>
        [
            Step(T("1. Выберите файл Excel или CSV", "1. Excel же CSV файлын тандаңыз", "1. Choose an Excel or CSV file", "1. Excel veya CSV dosyasını seçin", "1. Excel yoki CSV faylini tanlang"),
                T("Перенос данных", "Маалыматтарды которуу", "Data transfer", "Veri aktarımı", "Ma'lumotlarni ko'chirish"),
                Input(T("Файл", "Файл", "File", "Dosya", "Fayl"), "tovary.xlsx", true),
                Row(T("Найдено товаров", "Табылган товарлар", "Products found", "Bulunan ürünler", "Topilgan tovarlar"), "1 500")),
            Step(T("2. Сверьте колонки", "2. Тилкелерди салыштырыңыз", "2. Check the columns", "2. Sütunları kontrol edin", "2. Ustunlarni tekshiring"),
                T("Перенос данных · Колонки", "Маалыматтарды которуу · Тилкелер", "Data transfer · Columns", "Veri aktarımı · Sütunlar", "Ma'lumotlarni ko'chirish · Ustunlar"),
                Row(T("Название", "Аталышы", "Name", "Ad", "Nom"), "A", MockTone.Good),
                Row(T("Штрихкод", "Штрихкод", "Barcode", "Barkod", "Shtrix-kod"), "B", MockTone.Good),
                Row(T("Цена", "Баасы", "Price", "Fiyat", "Narx"), "C", MockTone.Good, true)),
            Step(T("3. Посмотрите итог и подтвердите", "3. Жыйынтыкты карап, ырастаңыз", "3. Look at the result and confirm", "3. Sonucu görün ve onaylayın", "3. Natijani ko'rib tasdiqlang"),
                T("Перенос данных · Итог", "Маалыматтарды которуу · Жыйынтык", "Data transfer · Result", "Veri aktarımı · Sonuç", "Ma'lumotlarni ko'chirish · Natija"),
                Row(T("Будет создано", "Түзүлөт", "Will be created", "Oluşturulacak", "Yaratiladi"), "1 480", MockTone.Good),
                Row(T("Дубли штрихкодов", "Штрихкод кайталанмалары", "Duplicate barcodes", "Yinelenen barkodlar", "Takroriy shtrix-kodlar"), "20", MockTone.Warn),
                Btn(T("Записать", "Жазуу", "Save", "Kaydet", "Yozish"), true)),
        ],
        () =>
        [
            Gain("file-excel-outline", T("Сразу весь каталог", "Бүт каталог бир жолу", "The whole catalog at once", "Tüm katalog bir seferde", "Butun katalog bir yo'la"), T("Тысячи товаров за минуты, а не вручную по одному.", "Миңдеген товар мүнөттөрдө, кол менен бирден эмес.", "Thousands of products in minutes, not one by one.", "Binlerce ürün dakikalar içinde, tek tek değil.", "Minglab tovar daqiqalarda, birma-bir emas.")),
            Gain("check-circle-outline", T("Итог до записи", "Жазуудан мурун жыйынтык", "The result before saving", "Kayıttan önce sonuç", "Yozishdan oldin natija"), T("Видно, что создастся и что обновится.", "Эмне түзүлүп, эмне жаңыртыларын көрөсүз.", "You see what will be created and updated.", "Neyin oluşturulup neyin güncelleneceğini görürsünüz.", "Nima yaratilishi va nima yangilanishi ko'rinadi.")),
            Gain("barcode", T("Дубли отмечены", "Кайталанмалар белгиленет", "Duplicates flagged", "Yinelenenler işaretlenir", "Takrorlar belgilanadi"), T("Одинаковые штрихкоды и пустые цены видны сразу.", "Бирдей штрихкоддор жана бош бааларды дароо көрөсүз.", "Equal barcodes and empty prices are visible at once.", "Aynı barkodlar ve boş fiyatlar hemen görünür.", "Bir xil shtrix-kodlar va bo'sh narxlar darhol ko'rinadi.")),
        ]);

        // ── Клиенты из файла ──
        d[MarketplaceToolCards.ImportClients] = new(() =>
        [
            Step(T("1. Выберите файл со списком клиентов", "1. Кардарлар тизмеси бар файлды тандаңыз", "1. Choose a file with the customer list", "1. Müşteri listesi dosyasını seçin", "1. Mijozlar ro'yxati faylini tanlang"),
                T("Клиенты из файла", "Файлдан кардарлар", "Customers from a file", "Dosyadan müşteriler", "Fayldan mijozlar"),
                Input(T("Файл", "Файл", "File", "Dosya", "Fayl"), "dolzhniki.xlsx", true),
                Row(T("Найдено клиентов", "Табылган кардарлар", "Customers found", "Bulunan müşteriler", "Topilgan mijozlar"), "300")),
            Step(T("2. Сверьте колонки: имя, телефон, долг", "2. Тилкелерди салыштырыңыз: аты, телефон, карыз", "2. Check the columns: name, phone, debt", "2. Sütunları kontrol edin: ad, telefon, borç", "2. Ustunlarni tekshiring: ism, telefon, qarz"),
                T("Клиенты из файла · Колонки", "Файлдан кардарлар · Тилкелер", "Customers from a file · Columns", "Dosyadan müşteriler · Sütunlar", "Fayldan mijozlar · Ustunlar"),
                Row(T("Имя", "Аты", "Name", "Ad", "Ism"), "A", MockTone.Good),
                Row(T("Телефон", "Телефон", "Phone", "Telefon", "Telefon"), "B", MockTone.Good),
                Row(T("Долг", "Карыз", "Debt", "Borç", "Qarz"), "C", MockTone.Good, true)),
            Step(T("3. Клиенты записаны в базу", "3. Кардарлар базага жазылды", "3. Customers are saved to the database", "3. Müşteriler veri tabanına yazıldı", "3. Mijozlar bazaga yozildi"),
                T("Клиенты из файла · Итог", "Файлдан кардарлар · Жыйынтык", "Customers from a file · Result", "Dosyadan müşteriler · Sonuç", "Fayldan mijozlar · Natija"),
                Row(T("Добавлено", "Кошулду", "Added", "Eklendi", "Qo'shildi"), "296", MockTone.Good, true),
                Row(T("Повторные телефоны", "Кайталанган телефондор", "Repeated phones", "Tekrarlanan telefonlar", "Takrorlangan telefonlar"), "4", MockTone.Warn)),
        ],
        () =>
        [
            Gain("account-heart-outline", T("Клиенты сразу", "Кардарлар дароо", "Customers at once", "Müşteriler hemen", "Mijozlar darhol"), T("Вся тетрадь должников — в базе за минуты.", "Карызкорлордун бүт дептери — базада мүнөттөрдө.", "The whole debtors' notebook in the database in minutes.", "Tüm borçlu defteri dakikalar içinde veri tabanında.", "Qarzdorlarning butun daftari daqiqalarda bazada.")),
            Gain("book-account-outline", T("Долги — с суммами", "Карыздар — суммалары менен", "Debts with amounts", "Borçlar tutarlarıyla", "Qarzlar summalari bilan"), T("Можно продавать в долг без ручного ввода.", "Кол менен киргизбей эле карызга сатса болот.", "You can sell on credit without typing anything in.", "Elle girmeden veresiye satış yapılabilir.", "Qo'lda kiritmasdan qarzga sotish mumkin.")),
            Gain("shield-check-outline", T("Без двойников", "Кош кардарларсыз", "No doubles", "Çift kayıt yok", "Ikkilanishsiz"), T("Повторные телефоны отмечаются заранее.", "Кайталанган телефондор алдын ала белгиленет.", "Repeated phones are flagged beforehand.", "Tekrarlanan telefonlar önceden işaretlenir.", "Takrorlangan telefonlar oldindan belgilanadi.")),
        ]);

        // ── Накладная из файла ──
        d[MarketplaceToolCards.ImportInvoice] = new(() =>
        [
            Step(T("1. Выберите файл накладной", "1. Накладной файлын тандаңыз", "1. Choose the invoice file", "1. Fatura dosyasını seçin", "1. Yuk xati faylini tanlang"),
                T("Склад · Приёмка", "Кампа · Кабыл алуу", "Warehouse · Receiving", "Depo · Mal kabul", "Ombor · Qabul"),
                Input(T("Накладная", "Накладной", "Invoice", "Fatura", "Yuk xati"), "nakladnaya-117.xlsx", true),
                Btn(T("Загрузить накладную", "Накладнойду жүктөө", "Load the invoice", "Faturayı yükle", "Yuk xatini yuklash"), true)),
            Step(T("2. Касса находит товары по штрихкоду", "2. Касса товарларды штрихкод боюнча табат", "2. The till finds the goods by barcode", "2. Kasa ürünleri barkodla bulur", "2. Kassa tovarlarni shtrix-kod bo'yicha topadi"),
                T("Склад · Приёмка", "Кампа · Кабыл алуу", "Warehouse · Receiving", "Depo · Mal kabul", "Ombor · Qabul"),
                Row(T("Молоко 1 л", "Сүт 1 л", "Milk 1 l", "Süt 1 l", "Sut 1 l"), "× 24", MockTone.Good, true, T("закупка 68", "сатып алуу 68", "purchase 68", "alış 68", "xarid 68")),
                Row(T("Хлеб белый", "Ак нан", "White bread", "Beyaz ekmek", "Oq non"), "× 40", MockTone.Good, false, T("закупка 22", "сатып алуу 22", "purchase 22", "alış 22", "xarid 22"))),
            Step(T("3. Проверьте строки и проведите приход", "3. Саптарды текшерип, кирешени өткөрүңүз", "3. Check the lines and post the receipt", "3. Satırları kontrol edip girişi işleyin", "3. Qatorlarni tekshirib, kirimni o'tkazing"),
                T("Склад · Приёмка", "Кампа · Кабыл алуу", "Warehouse · Receiving", "Depo · Mal kabul", "Ombor · Qabul"),
                Total(T("Итого по накладной", "Накладной боюнча жыйынды", "Invoice total", "Fatura toplamı", "Yuk xati jami"), "2 512", true),
                Btn(T("Провести приход", "Кирешени өткөрүү", "Post the receipt", "Girişi işle", "Kirimni o'tkazish"), true)),
        ],
        () =>
        [
            Gain("cart-arrow-down", T("Без ручного ввода", "Кол менен киргизбей", "No typing", "Elle girmeden", "Qo'lda kiritmasdan"), T("Строки накладной встают в приёмку сами.", "Накладнойдун саптары өзү кабыл алууга түшөт.", "The invoice lines go into receiving by themselves.", "Fatura satırları kendiliğinden mal kabule düşer.", "Yuk xati qatorlari o'zi qabulga tushadi.")),
            Gain("barcode-scan", T("Поиск по штрихкоду", "Штрихкод боюнча издөө", "Search by barcode", "Barkodla arama", "Shtrix-kod bo'yicha qidirish"), T("Товары находятся в вашей базе, цена закупки подставляется.", "Товарлар базаңыздан табылат, сатып алуу баасы коюлат.", "Goods are found in your database, the purchase price is filled in.", "Ürünler veri tabanınızda bulunur, alış fiyatı yazılır.", "Mahsulotlar bazangizdan topiladi, xarid narxi qo'yiladi.")),
            Gain("clipboard-check-outline", T("Проверка перед записью", "Жазуудан мурун текшерүү", "A check before saving", "Kayıttan önce kontrol", "Yozishdan oldin tekshiruv"), T("Вы смотрите строки и только потом проводите приход.", "Саптарды карап, андан кийин гана кирешени өткөрөсүз.", "You look at the lines and only then post the receipt.", "Satırlara bakar, ancak sonra girişi işlersiniz.", "Qatorlarni ko'rib, keyingina kirimni o'tkazasiz.")),
        ]);

        // ── Калькуляция ──
        d[MarketplaceToolCards.PriceCalc] = new(() =>
        [
            Step(T("1. Впишите закупку и наценку", "1. Сатып алууну жана үстөктү жазыңыз", "1. Enter the purchase and markup", "1. Alışı ve kâr oranını yazın", "1. Xarid va ustamani yozing"),
                T("Калькуляция", "Калькуляция", "Pricing calculator", "Hesaplama", "Kalkulyatsiya"),
                Input(T("Закупка, сом", "Сатып алуу, сом", "Purchase, som", "Alış, som", "Xarid, so'm"), "80", true),
                Input(T("Наценка, %", "Үстөк, %", "Markup, %", "Kâr oranı, %", "Ustama, %"), "25")),
            Step(T("2. Цена продажи считается сама", "2. Сатуу баасы өзү эсептелет", "2. The selling price is worked out", "2. Satış fiyatı kendiliğinden hesaplanır", "2. Sotuv narxi o'zi hisoblanadi"),
                T("Калькуляция · Результат", "Калькуляция · Натыйжа", "Pricing calculator · Result", "Hesaplama · Sonuç", "Kalkulyatsiya · Natija"),
                Total(T("Цена продажи", "Сатуу баасы", "Selling price", "Satış fiyatı", "Sotuv narxi"), "100", true),
                Row(T("Прибыль с единицы", "Бирдиктен пайда", "Profit per unit", "Birim kâr", "Birlik foydasi"), "20", MockTone.Good)),
            Step(T("3. Добавьте доставку — цена пересчитается", "3. Жеткирүүнү кошуңуз — баа кайра эсептелет", "3. Add delivery — the price is recalculated", "3. Nakliye ekleyin — fiyat yeniden hesaplanır", "3. Yetkazishni qo'shing — narx qayta hisoblanadi"),
                T("Калькуляция · Партия", "Калькуляция · Партия", "Pricing calculator · Batch", "Hesaplama · Parti", "Kalkulyatsiya · Partiya"),
                Input(T("Доставка на единицу", "Бирдикке жеткирүү", "Delivery per unit", "Birim başına nakliye", "Birlikka yetkazish"), "5", true),
                Total(T("Цена с доставкой", "Жеткирүү менен баа", "Price with delivery", "Nakliyeli fiyat", "Yetkazish bilan narx"), "106", true)),
        ],
        () =>
        [
            Gain("percent", T("Цена по наценке", "Үстөк боюнча баа", "Price by markup", "Kâr oranıyla fiyat", "Ustama bo'yicha narx"), T("Закупка и процент — и цена готова.", "Сатып алуу жана пайыз — баа даяр.", "Purchase and percent — and the price is ready.", "Alış ve yüzde — fiyat hazır.", "Xarid va foiz — narx tayyor.")),
            Gain("cash-multiple", T("Себестоимость партии", "Партиянын өздүк наркы", "Batch cost", "Parti maliyeti", "Partiya tannarxi"), T("Доставка и пошлина раскладываются по товарам.", "Жеткирүү жана бажы товарларга бөлүштүрүлөт.", "Delivery and duty are spread across the goods.", "Nakliye ve gümrük ürünlere dağıtılır.", "Yetkazish va bojxona tovarlarga taqsimlanadi.")),
            Gain("shield-check-outline", T("Нет убытка", "Зыян жок", "No loss", "Zarar yok", "Zarar yo'q"), T("Видно, где цена ниже закупки.", "Баа сатып алуудан кайда төмөн экени көрүнөт.", "You see where a price is below cost.", "Fiyatın alışın altında olduğu yerler görünür.", "Narx xariddan qayerda past ekani ko'rinadi.")),
        ]);

        // ── Удалено из чека ──
        d[MarketplaceToolCards.CartRemovals] = new(() =>
        [
            Step(T("1. Кассир убирает строку из чека", "1. Кассир саптарды чектен алат", "1. A cashier removes a line from the receipt", "1. Kasiyer fişten bir satırı çıkarır", "1. Kassir chekdan qatorni olib tashlaydi"),
                T("Касса · Чек", "Касса · Чек", "Till · Receipt", "Kasa · Fiş", "Kassa · Chek"),
                Row(T("Колонка JBL", "JBL колонкасы", "JBL speaker", "JBL hoparlör", "JBL karnay"), "1 800", MockTone.Bad, true),
                Btn(T("Убрать из чека", "Чектен алуу", "Remove from receipt", "Fişten çıkar", "Chekdan olib tashlash"), true, false)),
            Step(T("2. Откройте журнал «Удалено из чека»", "2. «Чектен алынгандар» журналын ачыңыз", "2. Open the “Removed from receipt” log", "2. «Fişten çıkarılanlar» günlüğünü açın", "2. «Chekdan olib tashlanganlar» jurnalini oching"),
                T("Удалено из чека", "Чектен алынгандар", "Removed from receipt", "Fişten çıkarılanlar", "Chekdan olib tashlanganlar"),
                Row(T("Колонка JBL", "JBL колонкасы", "JBL speaker", "JBL hoparlör", "JBL karnay"), "1 800", MockTone.Bad, true, T("Айгуль · 14:32", "Айгуль · 14:32", "Aigul · 14:32", "Aigul · 14:32", "Aygul · 14:32")),
                Row(T("Чехол", "Чехол", "Case", "Kılıf", "G'ilof"), "250", MockTone.Normal, false, T("Айгуль · 12:05", "Айгуль · 12:05", "Aigul · 12:05", "Aigul · 12:05", "Aygul · 12:05"))),
            Step(T("3. Видно, у кого и сколько", "3. Кимде жана канчасы көрүнөт", "3. See by whom and how much", "3. Kimde ve ne kadar olduğu görünür", "3. Kimda va qanchaligi ko'rinadi"),
                T("Удалено из чека · Итог", "Чектен алынгандар · Жыйынтык", "Removed from receipt · Total", "Fişten çıkarılanlar · Toplam", "Chekdan olib tashlanganlar · Jami"),
                Total(T("Убрано за смену", "Сменада алынган", "Removed in the shift", "Vardiyada çıkarılan", "Smenada olib tashlangan"), "2 050", true),
                Note(T("7 строк, три из них у одного кассира", "7 сап, алардын үчөө бир кассирде", "7 lines, three of them by one cashier", "7 satır, üçü tek kasiyerde", "7 qator, ularning uchtasi bitta kassirda"), MockTone.Warn)),
        ],
        () =>
        [
            Gain("eye-check-outline", T("Видно всё", "Баары көрүнөт", "Everything visible", "Her şey görünür", "Hammasi ko'rinadi"), T("Товар, сумма, кассир и время каждой убранной строки.", "Ар бир алынган саптын товары, суммасы, кассири жана убактысы.", "The product, amount, cashier and time of every removed line.", "Her çıkarılan satırın ürünü, tutarı, kasiyeri ve saati.", "Har bir olib tashlangan qatorning tovari, summasi, kassiri va vaqti.")),
            Gain("shield-lock-outline", T("Причина удаления", "Өчүрүү себеби", "The reason", "Silme nedeni", "O'chirish sababi"), T("Если причину потребовали, она записана рядом.", "Себебин талап кылса, ал жанына жазылат.", "If a reason was required, it is recorded next to the line.", "Neden istenmişse yanına yazılır.", "Sabab talab qilingan bo'lsa, yoniga yoziladi.")),
            Gain("history", T("Журнал на кассе", "Кассадагы журнал", "A log on the till", "Kasada günlük", "Kassada jurnal"), T("Пишется всегда; общий по кассам — с сервером NurCRM.", "Дайыма жазылат; кассалар боюнча жалпысы — NurCRM сервери менен.", "Always kept; a common one across tills — with the NurCRM server.", "Her zaman tutulur; kasalar arası ortak olanı NurCRM sunucusuyla.", "Doim yoziladi; kassalar bo'yicha umumiysi — NurCRM serveri bilan.")),
        ]);

        // ── Заказы с сайта ──
        d[MarketplaceToolCards.SiteOrders] = new(() =>
        [
            Step(T("1. Покупатель оформляет заказ на сайте или в боте", "1. Сатып алуучу сайтта же ботто заказ берет", "1. A customer places an order on the site or in the bot", "1. Müşteri sitede veya botta sipariş verir", "1. Xaridor saytda yoki botda buyurtma beradi"),
                T("Витрина", "Витрина", "Storefront", "Vitrin", "Vitrina"),
                Row(T("Чайник Bosch 1,7 л", "Bosch чайниги 1,7 л", "Bosch kettle 1.7 l", "Bosch çaydanlık 1,7 l", "Bosch choynak 1,7 l"), "1 800", MockTone.Good, true),
                Btn(T("Заказать", "Заказ кылуу", "Order", "Sipariş ver", "Buyurtma berish"), true)),
            Step(T("2. Заказ приходит в окно кассы", "2. Заказ кассанын терезесине келет", "2. The order arrives in the till's window", "2. Sipariş kasanın penceresine düşer", "2. Buyurtma kassa oynasiga keladi"),
                T("Заказы с сайта", "Сайттан заказдар", "Website orders", "Web sitesi siparişleri", "Saytdan buyurtmalar"),
                Row(T("Заказ №1042 · Айбек", "Заказ №1042 · Айбек", "Order #1042 · Aibek", "Sipariş no. 1042 · Aybek", "Buyurtma №1042 · Aybek"), "1 800", MockTone.Accent, true, T("Новый", "Жаңы", "New", "Yeni", "Yangi")),
                Row(T("Телефон", "Телефон", "Phone", "Telefon", "Telefon"), "+996 555 123 456")),
            Step(T("3. Примите заказ и смените статус", "3. Заказды кабыл алып, абалын өзгөртүңүз", "3. Accept the order and change its status", "3. Siparişi kabul edip durumunu değiştirin", "3. Buyurtmani qabul qilib, holatini o'zgartiring"),
                T("Заказы с сайта · Статус", "Сайттан заказдар · Абал", "Website orders · Status", "Web sitesi siparişleri · Durum", "Saytdan buyurtmalar · Holat"),
                Chips(1, T("Новый", "Жаңы", "New", "Yeni", "Yangi"), T("Собирается", "Чогултулууда", "Packing", "Hazırlanıyor", "Yig'ilmoqda"), T("Готов", "Даяр", "Ready", "Hazır", "Tayyor")),
                Btn(T("Сохранить статус", "Абалды сактоо", "Save status", "Durumu kaydet", "Holatni saqlash"), true)),
        ],
        () =>
        [
            Gain("send-outline", T("Заказы в кассе", "Заказдар кассада", "Orders in the till", "Siparişler kasada", "Buyurtmalar kassada"), T("Сайт и Telegram-бот — в одном списке, без отдельного входа.", "Сайт жана Telegram-бот — бир тизмеде, өзүнчө кирбей.", "The site and the Telegram bot in one list, no separate login.", "Site ve Telegram botu tek listede, ayrı girişsiz.", "Sayt va Telegram-bot bitta ro'yxatda, alohida kirmasdan.")),
            Gain("cellphone-message", T("Контакты покупателя", "Сатып алуучунун байланыштары", "Customer contacts", "Müşteri iletişimi", "Xaridor aloqalari"), T("Телефон и состав заказа перед глазами.", "Телефон жана заказдын курамы көз алдыңызда.", "The phone and the order contents in front of you.", "Telefon ve sipariş içeriği göz önünde.", "Telefon va buyurtma tarkibi ko'z oldingizda.")),
            Gain("check-circle-outline", T("Статусы", "Абалдар", "Statuses", "Durumlar", "Holatlar"), T("Новый, собирается, готов — покупатель в курсе.", "Жаңы, чогултулууда, даяр — сатып алуучу кабардар.", "New, packing, ready — the customer is informed.", "Yeni, hazırlanıyor, hazır — müşteri haberdar.", "Yangi, yig'ilmoqda, tayyor — xaridor xabardor.")),
        ]);

        // ── Настройки витрины ──
        d[MarketplaceToolCards.SiteSettings] = new(() =>
        [
            Step(T("1. Откройте «Настройки витрины»", "1. «Витринанын жөндөөлөрүн» ачыңыз", "1. Open “Showcase settings”", "1. «Vitrin ayarları»nı açın", "1. «Vitrina sozlamalari»ni oching"),
                T("Настройки витрины", "Витринанын жөндөөлөрү", "Showcase settings", "Vitrin ayarları", "Vitrina sozlamalari"),
                Input(T("Адрес витрины", "Витринанын дареги", "Showcase address", "Vitrin adresi", "Vitrina manzili"), "market.nurcrm.kg/catalog/shop", true)),
            Step(T("2. Впишите номер WhatsApp для заказов", "2. Заказдар үчүн WhatsApp номерин жазыңыз", "2. Enter the WhatsApp number for orders", "2. Siparişler için WhatsApp numarasını yazın", "2. Buyurtmalar uchun WhatsApp raqamini yozing"),
                T("Настройки витрины · WhatsApp", "Витринанын жөндөөлөрү · WhatsApp", "Showcase settings · WhatsApp", "Vitrin ayarları · WhatsApp", "Vitrina sozlamalari · WhatsApp"),
                Input("WhatsApp", "+996 555 123 456", true)),
            Step(T("3. Сохраните — новые заказы идут на этот номер", "3. Сактаңыз — жаңы заказдар ушул номерге келет", "3. Save — new orders go to this number", "3. Kaydedin — yeni siparişler bu numaraya gider", "3. Saqlang — yangi buyurtmalar shu raqamga boradi"),
                T("Настройки витрины · Готово", "Витринанын жөндөөлөрү · Даяр", "Showcase settings · Done", "Vitrin ayarları · Tamam", "Vitrina sozlamalari · Tayyor"),
                Note(T("Сохранено", "Сакталды", "Saved", "Kaydedildi", "Saqlandi"), MockTone.Good),
                Btn(T("Сохранить", "Сактоо", "Save", "Kaydet", "Saqlash"), true)),
        ],
        () =>
        [
            Gain("store-outline", T("Адрес витрины", "Витринанын дареги", "The showcase address", "Vitrin adresi", "Vitrina manzili"), T("Ссылка, по которой покупатели открывают каталог.", "Сатып алуучулар каталогду ачкан шилтеме.", "The link customers open the catalog by.", "Müşterilerin kataloğu açtığı bağlantı.", "Xaridorlar katalogni ochadigan havola.")),
            Gain("message-text-outline", T("Номер WhatsApp", "WhatsApp номери", "The WhatsApp number", "WhatsApp numarası", "WhatsApp raqami"), T("Заказы приходят на тот номер, который вы укажете.", "Заказдар сиз көрсөткөн номерге келет.", "Orders arrive at the number you specify.", "Siparişler belirttiğiniz numaraya gelir.", "Buyurtmalar siz ko'rsatgan raqamga keladi.")),
            Gain("shield-check-outline", T("Редактор сайта отдельно", "Сайт редактору өзүнчө", "The site editor stays apart", "Site düzenleyici ayrı kalır", "Sayt muharriri alohida"), T("Темы и блоки — в программе владельца, здесь только настройки.", "Темалар жана блоктор — ээсинин программасында, бул жерде жөндөөлөр гана.", "Themes and blocks are in the owner's program; only settings are here.", "Temalar ve bloklar sahibin programında; burada yalnızca ayarlar var.", "Mavzular va bloklar — egasining dasturida, bu yerda faqat sozlamalar.")),
        ]);
    }
}
