using System.Collections.Generic;
using static NurMarketKassa.AvaloniaHost.Services.MockDsl;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-19 (замечание владельца: «в Маркетплейсе нет гифки и инструкции использования»): демонстрация, «Что получите», шаги «Как пользоваться» и «Что внутри» платного модуля сервера
// «Учёт мяса по тушам» (carcasses).
// 2026-12-22 (аудит В-2, ТЗ «Туши по описанию владельца», п. 7): кнопки «Туша…» в строке чека больше нет (CarcassHooks.ManualPickVisible = false) — кассир продаёт как обычно,
// сервер списывает с туш по очереди прихода. Демо и шаги переписаны по правде: «Новая туша» (вес + цена за кг или сумма) в «Мясном отделе»/приёмке «Склада» → продажа как обычно →
// очередь туш → отчёт «По тушам». Слово «FIFO» людям не показываем — «по очереди прихода».
// 2026-12-19: старая карточка «Мясо: выход и учёт туш» (carcass_yield) убрана из Маркетплейса по решению владельца (неправильная); здесь она больше не упоминается.
// Имена и числа выдуманные. Цен здесь нет — только серверные.
public static partial class MarketplaceDemos
{
    private static void AddGroupCarcasses(Dictionary<string, MarketplaceDemoEntry> d)
    {
        string beef() => T("Говядина (мякоть)", "Уй эти (этти жери)", "Beef (boneless)", "Sığır eti (kemiksiz)", "Mol go'shti (suyaksiz)");
        string line() => "2 " + FoodKg() + " × 600";
        string left() => T("остаток", "калдык", "left", "kalan", "qoldiq");
        string waits() => T("ждёт очереди", "кезегин күтөт", "waiting its turn", "sırasını bekliyor", "navbatini kutmoqda");

        d[ModuleIds.Carcasses] = new(() =>
        [
            Step(T("1. «Новая туша»: вес и цена за кг — или вес и сумма, второе посчитается само", "1. «Жаңы союш»: салмагы жана 1 кг баасы — же салмагы жана суммасы, экинчиси өзү эсептелет", "1. “New carcass”: weight and price per kg — or weight and total, the other is worked out", "1. «Yeni karkas»: ağırlık ve kilo fiyatı — ya da ağırlık ve tutar, diğeri kendisi hesaplanır", "1. «Yangi tusha»: og'irligi va 1 kg narxi — yoki og'irligi va summasi, ikkinchisi o'zi hisoblanadi"),
                T("Новая туша", "Жаңы союш", "New carcass", "Yeni karkas", "Yangi tusha"),
                Row(T("Туша №12 · Корова", "Союш №12 · Уй", "Carcass №12 · Cow", "Karkas №12 · İnek", "Tusha №12 · Sigir"), "200 " + FoodKg(), MockTone.Normal, true, "15.12.2026"),
                Row(T("Цена за кг", "1 кг баасы", "Price per kg", "Kilo fiyatı", "1 kg narxi"), "400 " + FoodSom()),
                Total(T("Сумма", "Сумма", "Total", "Tutar", "Summa"), "80 000 " + FoodSom())),
            Step(T("2. Кассир продаёт мясо как обычно — тушу выбирать не нужно", "2. Кассир этти кадимкидей сатат — союшту тандоонун кереги жок", "2. The cashier sells meat as usual — no carcass to choose", "2. Kasiyer eti her zamanki gibi satar — karkas seçmeye gerek yok", "2. Kassir go'shtni odatdagidek sotadi — tusha tanlash shart emas"),
                FoodTill(),
                Row(beef(), "1 200", MockTone.Normal, true, line()),
                Total(FoodTotal(), "1 200 " + FoodSom())),
            Step(T("3. Сначала списывается туша, которая пришла раньше; следующая ждёт очереди", "3. Адегенде эрте келген союш чыгарылат; кийинкиси кезегин күтөт", "3. The carcass that arrived first is written off first; the next one waits its turn", "3. Önce ilk gelen karkas düşülür; sonraki sırasını bekler", "3. Avval oldin kelgan tusha chiqariladi; keyingisi navbatini kutadi"),
                T("Туши", "Союштар", "Carcasses", "Karkaslar", "Tushalar"),
                Row("№ 12 · 15.12.2026", left() + " 84,5 " + FoodKg(), MockTone.Good, true),
                Row("№ 13 · 17.12.2026", waits()),
                Note(T("Туша №12 кончится — касса сама перейдёт на №13", "№12 союш бүтсө — касса өзү №13кө өтөт", "When carcass №12 runs out the till moves on to №13 by itself", "12 numaralı karkas bitince kasa kendisi 13'e geçer", "№12 tusha tugasa — kassa o'zi №13 ga o'tadi"), MockTone.Good)),
            Step(T("4. У владельца — отчёт «По тушам»: выручка, себестоимость и прибыль каждой туши", "4. Ээсинде — «Союштар боюнча» отчёт: ар бир союштун түшүмү, өздүк наркы жана пайдасы", "4. The owner gets a “By carcass” report: revenue, cost and profit of each carcass", "4. Sahibinde «Karkaslara göre» rapor: her karkasın cirosu, maliyeti ve kârı", "4. Egasida «Tushalar bo'yicha» hisobot: har bir tushaning tushumi, tannarxi va foydasi"),
                T("По тушам", "Союштар боюнча", "By carcass", "Karkaslara göre", "Tushalar bo'yicha"),
                Row(T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), "9 000 " + FoodSom()),
                Row(T("Себестоимость", "Өздүк нарк", "Cost", "Maliyet", "Tannarx"), "4 000 " + FoodSom()),
                Row(T("Прибыль", "Пайда", "Profit", "Kâr", "Foyda"), "5 000 " + FoodSom(), MockTone.Good, true)),
        ],
        () =>
        [
            Gain("carcass-hook", T("Остаток по каждой туше", "Ар бир союштун калдыгы", "A remainder per carcass", "Her karkas için kalan", "Har bir tusha qoldig'i"),
                T("Каждая туша — своя партия: видно, сколько кг осталось и сколько ушло на какой товар.", "Ар бир союш — өзүнчө партия: канча кг калганы жана кайсы товарга канча кеткени көрүнөт.", "Each carcass is its own batch: you see how many kg are left and how much went to which product.", "Her karkas ayrı bir partidir: kaç kg kaldığı ve hangi ürüne ne kadar gittiği görünür.", "Har bir tusha — alohida partiya: necha kg qolgani va qaysi tovarga qancha ketgani ko'rinadi.")),
            Gain("history", T("Кассиру ничего не выбирать", "Кассирге эч нерсе тандоонун кереги жок", "Nothing for the cashier to choose", "Kasiyer hiçbir şey seçmez", "Kassir hech narsa tanlamaydi"),
                T("Мясо уходит по очереди прихода, старые туши первыми — кассир продаёт как обычно.", "Эт келген кезек боюнча кетет, эски союштар биринчи — кассир кадимкидей сатат.", "Meat goes in delivery order, oldest carcasses first — the cashier sells as usual.", "Et giriş sırasıyla gider, eski karkaslar önce — kasiyer her zamanki gibi satar.", "Go'sht kirim navbati bo'yicha ketadi, eski tushalar birinchi — kassir odatdagidek sotadi.")),
            Gain("chart-bar", T("Прибыль каждой туши", "Ар бир союштун пайдасы", "Profit of each carcass", "Her karkasın kârı", "Har bir tushaning foydasi"),
                T("Себестоимость — по цене именно этой туши: видно, какая закупка выгоднее.", "Өздүк нарк — так ушул союштун баасы боюнча: кайсы сатып алуу пайдалуураак экени көрүнөт.", "Cost is at this very carcass's price: you see which purchase pays off better.", "Maliyet tam bu karkasın fiyatıyla: hangi alımın daha kârlı olduğu görünür.", "Tannarx — aynan shu tusha narxi bo'yicha: qaysi xarid foydaliroq ekani ko'rinadi.")),
        ],
        HowTo: () =>
        [
            T("Нажмите «Включить» на этой странице: на сервере включатся туши и партии для всей компании, перезапуск не нужен.", "Ушул беттеги «Күйгүзүү» баскычын басыңыз: серверде союштар жана партиялар бүт компания үчүн күйөт, кайра ачуунун кереги жок.", "Press “Turn on” on this page: the server turns on carcasses and batches for the whole company, no restart needed.", "Bu sayfada «Aç»a basın: sunucuda karkaslar ve partiler tüm şirket için açılır, yeniden başlatma gerekmez.", "Shu sahifadagi «Yoqish» tugmasini bosing: serverda tushalar va partiyalar butun kompaniya uchun yoqiladi, qayta ishga tushirish shart emas."),
            T("Мясо пришло — в «Мясном отделе» или в приёмке «Склада» нажмите «Новая туша»: впишите вес и цену за кг или вес и сумму — второе посчитается само.", "Эт келди — «Эт бөлүмүндө» же «Кампанын» кабыл алуусунда «Жаңы союш» баскычын басыңыз: салмагын жана 1 кг баасын же салмагын жана суммасын жазыңыз — экинчиси өзү эсептелет.", "When meat arrives, press “New carcass” in the “Meat counter” or in “Warehouse” receiving: enter the weight and price per kg or the weight and total — the other is worked out.", "Et gelince «Et reyonu»nda veya «Depo» kabulünde «Yeni karkas»a basın: ağırlığı ve kilo fiyatını ya da ağırlığı ve tutarı yazın — diğeri kendisi hesaplanır.", "Go'sht kelganda «Go'sht bo'limi»da yoki «Ombor» qabulida «Yangi tusha» ni bosing: og'irligi va 1 kg narxini yoki og'irligi va summasini yozing — ikkinchisi o'zi hisoblanadi."),
            T("Кассир продаёт мясо как обычно — тушу выбирать не нужно: сначала списывается туша, которая пришла раньше, следующая ждёт очереди.", "Кассир этти кадимкидей сатат — союшту тандоонун кереги жок: адегенде эрте келген союш чыгарылат, кийинкиси кезегин күтөт.", "The cashier sells meat as usual — no carcass to choose: the carcass that arrived first is written off first, the next one waits its turn.", "Kasiyer eti her zamanki gibi satar — karkas seçmeye gerek yok: önce ilk gelen karkas düşülür, sonraki sırasını bekler.", "Kassir go'shtni odatdagidek sotadi — tusha tanlash shart emas: avval oldin kelgan tusha chiqariladi, keyingisi navbatini kutadi."),
            T("В «Мясном отделе» откройте «По тушам»: выручка, себестоимость по цене этой туши, прибыль, сколько кг ушло на какой товар и продажи по дням.", "«Эт бөлүмүндө» «Союштар боюнча» ачыңыз: түшүм, ушул союштун баасы боюнча өздүк нарк, пайда, кайсы товарга канча кг кеткени жана күндөр боюнча сатуулар.", "In the “Meat counter” open “By carcass”: revenue, cost at this carcass's price, profit, how many kg went to which product and sales by day.", "«Et reyonu»nda «Karkaslara göre»yi açın: ciro, bu karkasın fiyatıyla maliyet, kâr, hangi ürüne kaç kg gittiği ve günlük satışlar.", "«Go'sht bo'limi»da «Tushalar bo'yicha» ni oching: tushum, shu tusha narxi bo'yicha tannarx, foyda, qaysi tovarga necha kg ketgani va kunlar bo'yicha sotuv."),
        ],
        Inside: () =>
        [
            T("«Новая туша»: вес, цена за кг или сумма, поставщик, оплата — второе число считается само", "«Жаңы союш»: салмагы, 1 кг баасы же суммасы, жеткирүүчү, төлөм — экинчи сан өзү эсептелет", "“New carcass”: weight, price per kg or total, supplier, payment — the other number is worked out", "«Yeni karkas»: ağırlık, kilo fiyatı veya tutar, tedarikçi, ödeme — diğer sayı kendisi hesaplanır", "«Yangi tusha»: og'irligi, 1 kg narxi yoki summasi, yetkazib beruvchi, to'lov — ikkinchi son o'zi hisoblanadi"),
            T("Списание по очереди прихода: старые туши первыми, кассир ничего не выбирает", "Келген кезек боюнча чыгаруу: эски союштар биринчи, кассир эч нерсе тандабайт", "Write-off in delivery order: oldest carcasses first, the cashier chooses nothing", "Giriş sırasıyla düşüm: eski karkaslar önce, kasiyer hiçbir şey seçmez", "Kirim navbati bo'yicha chiqarish: eski tushalar birinchi, kassir hech narsa tanlamaydi"),
            T("Отчёт «По тушам»: выручка, себестоимость, прибыль, кг по товарам и продажи по дням", "«Союштар боюнча» отчёт: түшүм, өздүк нарк, пайда, товарлар боюнча кг жана күндөр боюнча сатуулар", "“By carcass” report: revenue, cost, profit, kg by product and sales by day", "«Karkaslara göre» rapor: ciro, maliyet, kâr, ürünlere göre kg ve günlük satışlar", "«Tushalar bo'yicha» hisobot: tushum, tannarx, foyda, tovarlar bo'yicha kg va kunlar bo'yicha sotuv"),
            T("Список туш подтягивается из NurCRM — на всех кассах и у владельца один и тот же", "Союштардын тизмеси NurCRMден алынат — бардык кассаларда жана ээсинде бирдей", "The carcass list is loaded from NurCRM — the same on every till and for the owner", "Karkas listesi NurCRM'den çekilir — tüm kasalarda ve sahibinde aynı", "Tushalar ro'yxati NurCRMdan olinadi — barcha kassalarda va egasida bir xil"),
        ]);
    }
}
