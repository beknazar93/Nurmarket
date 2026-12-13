using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-12-11 (владелец про «Своё»: «абонплата 500 сом начинается, по функционалу склад и касса, остальное собирается вручную, и после сборки образуется абонплата»):
/// итог сборки тарифа «Своё» = база («Своё» из каталога сервера, public/tariffs) + monthly выбранных функций (public/modules, users/func-modules/) и пакетов (каталог).
/// Своих цен здесь нет: нет цены базы или функции — это «цена уточняется», итог считается без этой строки и помечается. Окончательный расчёт — у сервера (users/company/tariff/quote/),
/// здесь только мгновенный итог по ценам сервера, чтобы он пересчитывался сразу после каждой галочки.</summary>
public static class CustomPlanBuild
{
    /// <summary>Одна выбранная платная строка сборки: название и цена в месяц с сервера (null — сервер цену не прислал).</summary>
    public sealed record Item(string Name, decimal? Monthly);

    /// <summary>Итог: <see cref="Base"/> — цена базы «Своё» (null — сервер не прислал), <see cref="ItemsSum"/> — сумма выбранного с известной ценой, <see cref="NoPrice"/> — названия без цены.</summary>
    public sealed record Result(decimal? Base, decimal ItemsSum, IReadOnlyList<string> NoPrice)
    {
        /// <summary>Сумма известных частей (база, если она известна, + выбранное с ценой).</summary>
        public decimal Total => (Base ?? 0m) + ItemsSum;

        /// <summary>Все части с ценой сервера: итог полный.</summary>
        public bool Complete => Base is not null && NoPrice.Count == 0;
    }

    /// <summary>Цена базы «Своё» из каталога сервера (plans[code=custom].price); нет или 0 — null («цена уточняется»).</summary>
    public static decimal? BasePrice(TariffCatalog? catalog) => catalog?.Plan(TariffGate.PlanCodeCustom)?.Price is { } p && p > 0 ? p : null;

    public static Result Calc(decimal? basePrice, IEnumerable<Item> items)
    {
        decimal sum = 0m;
        var missing = new List<string>();
        foreach (var item in items)
        {
            if (item.Monthly is { } m && m > 0)
                sum += m;
            else
                missing.Add(item.Name);
        }
        return new Result(basePrice is > 0 ? basePrice : null, sum, missing);
    }

    private static string Money(decimal value)
    {
        var a = MoneyText.Amount(value);
        if (a.EndsWith(",00", StringComparison.Ordinal))
            a = a[..^3];
        return a + " " + MoneyText.Currency;
    }

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static string PerMonth => T("/мес", "/ай", "/mo", "/ay", "/oy");

    /// <summary>«Основа «Своё»: 500 сом/мес (цена с сервера)» или «Основа «Своё»: цена уточняется».</summary>
    public static string BaseTitle(decimal? basePrice) => basePrice is { } b
        ? T($"Основа «Своё»: {Money(b)}{PerMonth} (цена с сервера)", $"«Өзүмдүкү» негизи: {Money(b)}{PerMonth} (баасы серверден)", $"“Custom” base: {Money(b)}{PerMonth} (price from the server)",
            $"«Özel» temel: {Money(b)}{PerMonth} (fiyat sunucudan)", $"«O'zimniki» asosi: {Money(b)}{PerMonth} (narx serverdan)")
        : T("Основа «Своё»: цена уточняется", "«Өзүмдүкү» негизи: баасы тактылануу", "“Custom” base: price to be confirmed", "«Özel» temel: fiyat netleşiyor", "«O'zimniki» asosi: narx aniqlanmoqda");

    /// <summary>Что входит в основу — то же, что в базе «Старта» (PlanMatrix, строки Kind.Base).</summary>
    public static string BaseContents => T("Касса + склад: продажи, чеки, возвраты, печать, товары и создание товара, приёмка, продажа в долг, оплата долга, должники, клиенты, продажи и финансы, Z-отчёт и закрытие смены. Остальное — функции ниже, по вашему выбору.",
        "Касса + кампа: сатуу, чектер, кайтаруу, басып чыгаруу, товарлар жана товар түзүү, кабыл алуу, карызга сатуу, карыз төлөө, карыздарлар, кардарлар, сатуулар жана каржы, Z-отчёт жана сменаны жабуу. Калганы — төмөндөгү функциялар, өзүңүз тандайсыз.",
        "Till + warehouse: sales, receipts, returns, printing, products and creating a product, receiving, sales on credit, debt payments, debtors, customers, sales and finance, the Z-report and closing the shift. The rest are the features below, your choice.",
        "Kasa + depo: satış, fişler, iadeler, yazdırma, ürünler ve ürün oluşturma, mal kabul, veresiye satış, borç ödemesi, borçlular, müşteriler, satışlar ve finans, Z raporu ve vardiya kapatma. Gerisi aşağıdaki özellikler, seçim sizin.",
        "Kassa + ombor: sotuv, cheklar, qaytarish, chop etish, mahsulotlar va mahsulot yaratish, qabul, qarzga sotuv, qarz to'lovi, qarzdorlar, mijozlar, sotuvlar va moliya, Z-hisobot va smenani yopish. Qolgani — quyidagi funksiyalar, o'zingiz tanlaysiz.");

    /// <summary>Итоговая строка сборки: «Основа 500 + функции 300 = 800 сом/мес»; без цены базы или функции — итог по известному с пометкой.</summary>
    public static string TotalLine(Result r, int selectedCount)
    {
        var bs = r.Base is { } b ? Money(b) : T("цена уточняется", "баасы тактылануу", "price to be confirmed", "fiyat netleşiyor", "narx aniqlanmoqda");
        var line = selectedCount == 0
            ? T($"Основа {bs} = {Money(r.Total)}{PerMonth}", $"Негиз {bs} = {Money(r.Total)}{PerMonth}", $"Base {bs} = {Money(r.Total)}{PerMonth}", $"Temel {bs} = {Money(r.Total)}{PerMonth}", $"Asos {bs} = {Money(r.Total)}{PerMonth}")
            : T($"Основа {bs} + функции {Money(r.ItemsSum)} = {Money(r.Total)}{PerMonth}", $"Негиз {bs} + функциялар {Money(r.ItemsSum)} = {Money(r.Total)}{PerMonth}",
                $"Base {bs} + features {Money(r.ItemsSum)} = {Money(r.Total)}{PerMonth}", $"Temel {bs} + özellikler {Money(r.ItemsSum)} = {Money(r.Total)}{PerMonth}", $"Asos {bs} + funksiyalar {Money(r.ItemsSum)} = {Money(r.Total)}{PerMonth}");
        if (r.NoPrice.Count > 0)
        {
            var names = string.Join(", ", r.NoPrice);
            line += "\n" + T($"Без цены (уточняется, в итог не входит): {names}.", $"Баасы жок (тактылануу, жыйынтыкка кирген жок): {names}.", $"No price yet (to be confirmed, not in the total): {names}.",
                $"Fiyatı yok (netleşiyor, toplama dahil değil): {names}.", $"Narxi yo'q (aniqlanmoqda, jamiga kirmaydi): {names}.");
        }
        if (r.Base is null)
            line += "\n" + T("Цена основы ещё не получена с сервера — итог без неё.", "Негиздин баасы серверден азырынча алына элек — жыйынтык аны эсепке албайт.", "The base price has not been received from the server yet — the total excludes it.",
                "Temel fiyat sunucudan henüz alınmadı — toplam onsuz hesaplandı.", "Asos narxi serverdan hali olinmadi — jami usiz hisoblandi.");
        return line;
    }

    /// <summary>Что будет после сборки: эта сумма станет абонплатой; подключение — после оплаты (решение владельца 11.12; оплату и включение делает сервер, касса их не придумывает).</summary>
    public static string AfterBuildNote => T("Эта сумма станет вашей абонплатой «Своё». Заявку обработает менеджер; функции включатся после оплаты — это делает сервер.",
        "Бул сумма «Өзүмдүкү» абонплатаңыз болот. Өтүнүчтү менеджер иштетет; функциялар төлөмдөн кийин күйөт — муну сервер жасайт.",
        "This amount will become your “Custom” subscription fee. A manager will process the request; features are switched on after payment — the server does that.",
        "Bu tutar «Özel» abonelik ücretiniz olacak. Talebi bir yönetici işler; özellikler ödemeden sonra açılır — bunu sunucu yapar.",
        "Bu summa «O'zimniki» abonent to'lovingiz bo'ladi. Arizani menejer ko'rib chiqadi; funksiyalar to'lovdan keyin yoqiladi — buni server qiladi.");

    /// <summary>Цена функции для итога: сначала серверный реестр модулей-функций / public/modules (PlanMatrix.PriceOf), потом цена, пришедшая вместе со строкой; 0 и пусто — «не прислал».</summary>
    public static decimal? ModulePrice(string id, decimal? fallback) =>
        PlanMatrix.PriceOf(id) is { } p && p > 0 ? p : fallback is { } f && f > 0 ? f : null;
}
