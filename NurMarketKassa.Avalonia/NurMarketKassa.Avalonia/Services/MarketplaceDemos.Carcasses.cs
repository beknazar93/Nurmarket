using System.Collections.Generic;
using static NurMarketKassa.AvaloniaHost.Services.MockDsl;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-19 (замечание владельца: «в Маркетплейсе нет гифки и инструкции использования»): демонстрация, «Что получите», шаги «Как пользоваться» и «Что внутри» платного модуля сервера
// «Учёт мяса по тушам» (carcasses). Факты — по коду: кнопка «Туша…» в строке чека (CartLineItemVm.CarcassButtonText, MainWindow.Carcass.cs), окно выбора CarcassPickDialog
// («Авто (FIFO)» и туши «№ 12 · 15.12.2026 · остаток 84,5 кг»), carcass_id в pos/checkout, нехватка — по FIFO (warnings carcass_fallback). Цена и сумма строки от выбора не меняются.
// 2026-12-19: старая карточка «Мясо: выход и учёт туш» (carcass_yield) убрана из Маркетплейса по решению владельца (неправильная); здесь она больше не упоминается.
// Имена и числа выдуманные. Цен здесь нет — только серверные.
public static partial class MarketplaceDemos
{
    private static void AddGroupCarcasses(Dictionary<string, MarketplaceDemoEntry> d)
    {
        string beef() => T("Говядина (мякоть)", "Уй эти (этти жери)", "Beef (boneless)", "Sığır eti (kemiksiz)", "Mol go'shti (suyaksiz)");
        string line() => "2 " + FoodKg() + " × 600";
        string left() => T("остаток", "калдык", "left", "kalan", "qoldiq");
        string carcass12() => T("Туша №12", "Союш №12", "Carcass №12", "Karkas №12", "Tusha №12");

        d[ModuleIds.Carcasses] = new(() =>
        [
            Step(T("1. Туши заводятся в NurCRM — касса сама подтянет список", "1. Союштар NurCRMде киргизилет — касса тизмесин өзү алат", "1. Carcasses are added in NurCRM — the till loads the list", "1. Karkaslar NurCRM'de girilir — kasa listeyi çeker", "1. Tushalar NurCRMda kiritiladi — kassa ro'yxatni oladi"),
                "NurCRM",
                Row(T("Туша №12 · Корова", "Союш №12 · Уй", "Carcass №12 · Cow", "Karkas №12 · İnek", "Tusha №12 · Sigir"), "120 " + FoodKg(), MockTone.Normal, true, "15.12.2026"),
                Note(T("Касса подтянет список туш сама — заводить тушу в кассе не нужно", "Касса союштардын тизмесин өзү алат — союшту кассада киргизүүнүн кереги жок", "The till loads the carcass list by itself — no need to add a carcass at the till", "Kasa karkas listesini kendisi çeker — kasada karkas eklemeye gerek yok", "Kassa tushalar ro'yxatini o'zi oladi — tushani kassada kiritish shart emas"), MockTone.Good)),
            Step(T("2. В кассе у мясного товара в строке чека появилась кнопка «Туша…»", "2. Кассада эт товарынын чектеги сабында «Союш…» баскычы пайда болду", "2. At the till the meat line in the receipt shows a “Carcass…” button", "2. Kasada et ürününün fiş satırında «Karkas…» düğmesi göründü", "2. Kassada go'sht tovarining chek qatorida «Tusha…» tugmasi paydo bo'ldi"),
                FoodTill(),
                Row(beef(), "1 200", MockTone.Normal, false, line()),
                Btn(T("Туша…", "Союш…", "Carcass…", "Karkas…", "Tusha…"), true, false)),
            Step(T("3. Откроется список туш с остатком — выберите нужную или «Авто (FIFO)»", "3. Калдыгы бар союштардын тизмеси ачылат — керектүүсүн же «Авто (FIFO)» тандаңыз", "3. A list of carcasses with their remainder opens — pick one or “Auto (FIFO)”", "3. Kalanlarıyla karkas listesi açılır — birini veya «Otomatik (FIFO)»yu seçin", "3. Qoldiqli tushalar ro'yxati ochiladi — keraklisini yoki «Avto (FIFO)» ni tanlang"),
                T("Туша", "Союш", "Carcass", "Karkas", "Tusha"),
                Row(T("Авто (FIFO)", "Авто (FIFO)", "Auto (FIFO)", "Otomatik (FIFO)", "Avto (FIFO)")),
                Row("№ 12 · 15.12.2026", left() + " 84,5 " + FoodKg(), MockTone.Good, true),
                Row("№ 13 · 17.12.2026", left() + " 120 " + FoodKg())),
            Step(T("4. В строке — «Туша №12»: спишется именно с неё, цена и сумма не меняются", "4. Сапта — «Союш №12»: так ошондон чыгарылат, баа жана сумма өзгөрбөйт", "4. The line shows “Carcass №12”: it is written off from exactly that one, price and sum stay the same", "4. Satırda «Karkas №12» yazar: tam ondan düşülür, fiyat ve tutar değişmez", "4. Qatorda «Tusha №12» turadi: aynan shundan chiqariladi, narx va summa o'zgarmaydi"),
                FoodTill(),
                Row(beef(), "1 200", MockTone.Normal, false, line()),
                Btn(carcass12(), true, false),
                Total(FoodTotal(), "1 200 " + FoodSom())),
            Step(T("5. Не хватило на туше — остаток спишется по FIFO, а касса сообщит", "5. Союшта жетпесе — калганы FIFO боюнча чыгарылат, касса билдирет", "5. The carcass ran short — the rest is written off by FIFO and the till tells you", "5. Karkasta yetmediyse kalanı FIFO ile düşülür, kasa bildirir", "5. Tushada yetmasa — qolgani FIFO bo'yicha chiqariladi, kassa xabar beradi"),
                FoodTill(),
                Row(beef(), "3 000", MockTone.Normal, false, "5 " + FoodKg() + " × 600"),
                Btn(carcass12(), false, false),
                Note(T("На туше №12 было 3 кг — остальные 2 кг списаны по FIFO", "№12 союшта 3 кг болчу — калган 2 кг FIFO боюнча чыгарылды", "Carcass №12 had 3 kg — the other 2 kg were written off by FIFO", "Karkas №12'de 3 kg vardı — kalan 2 kg FIFO ile düşüldü", "№12 tushada 3 kg bor edi — qolgan 2 kg FIFO bo'yicha chiqarildi"), MockTone.Warn)),
        ],
        () =>
        [
            Gain("carcass-hook", T("Остаток по каждой туше", "Ар бир союштун калдыгы", "A remainder per carcass", "Her karkas için kalan", "Har bir tusha qoldig'i"),
                T("Выбрали тушу — списано именно с неё: остаток и прибыль по ней считаются точно.", "Союшту тандадыңыз — так ошондон чыгарылат: анын калдыгы жана пайдасы так эсептелет.", "Pick a carcass and it is written off from exactly that one: its remainder and profit are exact.", "Karkası seçin — tam ondan düşülür: kalanı ve kârı doğru hesaplanır.", "Tushani tanlasangiz — aynan shundan chiqariladi: uning qoldig'i va foydasi aniq hisoblanadi.")),
            Gain("history", T("Не выбрали — FIFO", "Тандабасаңыз — FIFO", "Chose nothing — FIFO", "Seçmediyseniz — FIFO", "Tanlamasangiz — FIFO"),
                T("Мясо уходит по очереди прихода, старые туши первыми — кассиру ничего нажимать не обязательно.", "Эт келген кезек боюнча кетет, эски союштар биринчи — кассирге басуунун кереги жок.", "Meat goes in delivery order, oldest carcasses first — the cashier does not have to press anything.", "Et giriş sırasıyla gider, eski karkaslar önce — kasiyerin bir şeye basması şart değil.", "Go'sht kirim navbati bo'yicha ketadi, eski tushalar birinchi — kassir hech narsa bosishi shart emas.")),
            Gain("shield-check-outline", T("Цена не меняется", "Баа өзгөрбөйт", "The price stays the same", "Fiyat değişmez", "Narx o'zgarmaydi"),
                T("Выбор туши не трогает цену и сумму строки; не хватило мяса — остаток спишется по FIFO, касса скажет.", "Союшту тандоо саптын баасына жана суммасына тийбейт; эт жетпесе — калганы FIFO боюнча чыгат, касса айтат.", "Choosing a carcass does not touch the price or the line total; if it runs short the rest goes by FIFO and the till tells you.", "Karkas seçimi fiyata ve satır tutarına dokunmaz; et yetmezse kalanı FIFO ile düşer, kasa söyler.", "Tusha tanlovi narx va qator summasiga tegmaydi; go'sht yetmasa — qolgani FIFO bo'yicha ketadi, kassa aytadi.")),
        ],
        HowTo: () =>
        [
            T("Нажмите «Включить» на этой странице: на сервере включатся туши и партии для всей компании, перезапуск не нужен.", "Ушул беттеги «Күйгүзүү» баскычын басыңыз: серверде союштар жана партиялар бүт компания үчүн күйөт, кайра ачуунун кереги жок.", "Press “Turn on” on this page: the server turns on carcasses and batches for the whole company, no restart needed.", "Bu sayfada «Aç»a basın: sunucuda karkaslar ve partiler tüm şirket için açılır, yeniden başlatma gerekmez.", "Shu sahifadagi «Yoqish» tugmasini bosing: serverda tushalar va partiyalar butun kompaniya uchun yoqiladi, qayta ishga tushirish shart emas."),
            T("Туши заводятся в NurCRM при поступлении мяса — касса сама подтянет список туш с остатком в кг.", "Союштар эт келгенде NurCRMде киргизилет — касса союштардын кг менен калдыгы бар тизмесин өзү алат.", "Carcasses are entered in NurCRM when meat arrives — the till loads the list of carcasses with their remainder in kg by itself.", "Karkaslar et geldiğinde NurCRM'de girilir — kasa kg cinsinden kalanlı karkas listesini kendisi çeker.", "Tushalar go'sht kelganda NurCRMda kiritiladi — kassa kg dagi qoldiqli tushalar ro'yxatini o'zi oladi."),
            T("В кассе добавьте мясной весовой товар в чек: в его строке появится кнопка «Туша…».", "Кассада салмактуу эт товарын чекке кошуңуз: анын сабында «Союш…» баскычы пайда болот.", "At the till add a weighed meat product to the receipt: a “Carcass…” button appears in its line.", "Kasada tartılı et ürününü fişe ekleyin: satırında «Karkas…» düğmesi çıkar.", "Kassada tarozida o'lchanadigan go'sht tovarini chekka qo'shing: uning qatorida «Tusha…» tugmasi paydo bo'ladi."),
            T("Нажмите «Туша…» и выберите тушу из списка (виден остаток в кг) или «Авто (FIFO)» — тогда спишется по очереди прихода.", "«Союш…» баскычын басып, тизмеден союшту (кг менен калдыгы көрүнөт) же «Авто (FIFO)» тандаңыз — анда келген кезек боюнча чыгарылат.", "Press “Carcass…” and pick a carcass from the list (its remainder in kg is shown) or “Auto (FIFO)” — then it goes in delivery order.", "«Karkas…»a basıp listeden karkası (kg cinsinden kalanı görünür) veya «Otomatik (FIFO)»yu seçin — o zaman giriş sırasıyla düşülür.", "«Tusha…» tugmasini bosib, ro'yxatdan tushani (kg dagi qoldig'i ko'rinadi) yoki «Avto (FIFO)» ni tanlang — u holda kirim navbati bo'yicha chiqariladi."),
            T("Оплатите чек: мясо списано с выбранной туши, остаток и прибыль по ней считаются точно; не хватило — остаток спишется по FIFO, и касса скажет.", "Чекти төлөңүз: эт тандалган союштан чыгарылат, анын калдыгы жана пайдасы так эсептелет; жетпесе — калганы FIFO боюнча чыгат, касса айтат.", "Pay the receipt: the meat is written off from the chosen carcass and its remainder and profit are exact; if it ran short the rest goes by FIFO and the till tells you.", "Fişi ödeyin: et seçilen karkastan düşülür, kalanı ve kârı doğru hesaplanır; yetmediyse kalanı FIFO ile düşer, kasa söyler.", "Chekni to'lang: go'sht tanlangan tushadan chiqariladi, uning qoldig'i va foydasi aniq hisoblanadi; yetmasa — qolgani FIFO bo'yicha ketadi, kassa aytadi."),
        ],
        Inside: () =>
        [
            T("Кнопка «Туша…» в строке чека весового мяса — только когда модуль включён и у товара есть открытые туши", "Салмактуу эттин чектеги сабындагы «Союш…» баскычы — модуль күйүк жана товарда ачык союштар бар болгондо гана", "A “Carcass…” button in the weighed-meat receipt line — only when the module is on and the product has open carcasses", "Tartılı et fiş satırında «Karkas…» düğmesi — yalnızca modül açıkken ve ürünün açık karkası varken", "Tarozidagi go'sht chek qatorida «Tusha…» tugmasi — faqat modul yoqilgan va tovarda ochiq tushalar bo'lganda"),
            T("Список туш: номер, дата прихода и остаток в кг; «Авто (FIFO)» — по очереди прихода", "Союштардын тизмеси: номери, келген күнү жана кг менен калдыгы; «Авто (FIFO)» — келген кезек боюнча", "A list of carcasses: number, delivery date and remainder in kg; “Auto (FIFO)” — in delivery order", "Karkas listesi: numara, giriş tarihi ve kg cinsinden kalan; «Otomatik (FIFO)» — giriş sırasıyla", "Tushalar ro'yxati: raqami, kirim sanasi va kg dagi qoldig'i; «Avto (FIFO)» — kirim navbati bo'yicha"),
            T("Список туш подтягивается из NurCRM — заводить тушу в кассе не нужно", "Союштардын тизмеси NurCRMден алынат — союшту кассада киргизүүнүн кереги жок", "The carcass list is loaded from NurCRM — no need to add a carcass at the till", "Karkas listesi NurCRM'den çekilir — kasada karkas eklemeye gerek yok", "Tushalar ro'yxati NurCRMdan olinadi — tushani kassada kiritish shart emas"),
            T("Если на выбранной туше не хватило — остаток списывается по FIFO, кассир видит уведомление", "Тандалган союшта жетпесе — калганы FIFO боюнча чыгарылат, кассир билдирүүнү көрөт", "If the chosen carcass runs short — the rest is written off by FIFO and the cashier sees a notice", "Seçilen karkasta yetmezse kalanı FIFO ile düşer, kasiyer bildirimi görür", "Tanlangan tushada yetmasa — qolgani FIFO bo'yicha chiqariladi, kassir xabarni ko'radi"),
        ]);
    }
}
