using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-17 (сфера «Аптека», код pharmacy): профиль «Аптека». Базовое поведение — grocery: на сервер в market_sphere уходит grocery, точное значение хранится в
/// UserPreferences.MarketSphereDetail (как у autoparts, stationery). Всё «аптечное» (карточка лекарства, значок «по рецепту» и напоминание «Проверьте рецепт» в чеке, предупреждение о скором сроке,
/// поиск и аналоги по МНН, продажа таблетками из упаковки) включается ТОЛЬКО при <see cref="IsActive"/>; у остальных сфер ничего не меняется.
/// Данные лекарства лежат в свободных атрибутах товара на сервере (<see cref="PharmacyInfo"/>), сроки и партии — в складе «К-4/К-5» сервера (признаки stock_batches / expiry_batches), локальная база не меняется.
/// </summary>
public static class PharmacyProfile
{
    public const string Id = "pharmacy";

    /// <summary>Разделы, скрытые при первом выборе этой сферы (весового товара в аптеке нет; тумблер в «Разделах меню» остаётся).</summary>
    public static readonly string[] DefaultHiddenSections = { "scales" };

    /// <summary>Текущая сфера — «Аптека». Для других сфер всегда false.</summary>
    public static bool IsActive => MarketSpheres.Profile.Id == Id;

    /// <summary>Справочник лекарств сервера (Госреестр КР / ЭБД) доступен — только по признаку capabilities; без него в окне товара ничего из справочника не показывается.</summary>
    public static bool DrugReferenceAvailable => Api.ServerCapabilities.Has(Api.ServerCapabilities.DrugReference);

    public static SphereProfile Create() => new()
    {
        Id = Id,
        BaseBehavior = MarketSpheres.Grocery,
        Title = new L5(
            "Аптека",
            "Дарыкана",
            "Pharmacy",
            "Eczane",
            "Dorixona"),
        ShortTitle = new L5("Аптека", "Дарыкана", "Pharmacy", "Eczane", "Dorixona"),
        Description = new L5(
            "Лекарства и товары для здоровья. Карточка с МНН, формой и дозировкой, отметка «по рецепту», сроки годности, аналоги по МНН, продажа таблетками из упаковки",
            "Дарылар жана ден соолукка буюмдар. МНН, формасы жана дозасы бар карточка, «рецепт боюнча» белгиси, жарактуулук мөөнөтү, МНН боюнча аналогдор, таңгактан таблеткалап сатуу",
            "Medicines and health goods. Card with INN, form and dosage, a “prescription only” mark, expiry dates, analogues by INN, selling tablets from a pack",
            "İlaç ve sağlık ürünleri. Etken madde, form ve doz kartı, «reçeteli» işareti, son kullanma tarihleri, etken maddeye göre muadiller, kutudan tablet satışı",
            "Dori-darmon va salomatlik mahsulotlari. MNN, shakl va doza kartochkasi, «retsept bo'yicha» belgisi, yaroqlilik muddati, MNN bo'yicha analoglar, qadoqdan tabletkalab sotish"),
        Icon = "💊",
        IconKey = "pill",
        AccentHex = "#0D9488",
        Units = UnitList,
        CategoryHints = CategoryList,
        ShowVariants = false,
        ShowProductDetails = true, // «Подробнее» на плитке — МНН, форма, дозировка, производитель и «Аналоги по МНН»
        ChoiceVisible = true,
    };

    // 2026-12-17: порядок полей важен (см. ElectronicsProfile): списки заполняются до первого обращения из каталога сфер.
    private static readonly UnitDef[] UnitList =
    {
        new("pcs", new L5("шт", "даана", "pcs", "adet", "dona"), false, 1m, 0,
            new[] { "шт", "штука", "штуки", "штук", "pcs", "pc", "piece", "adet", "dona", "даана", "дана" }),
        new("pack", new L5("уп", "таңгак", "pack", "kutu", "qadoq"), false, 1m, 0,
            new[] { "уп", "упак", "упаковка", "пачка", "pack", "kutu", "qadoq", "таңгак" }),
        new("blister", new L5("блистер", "блистер", "blister", "blister", "blister"), false, 1m, 0,
            new[] { "блистер", "блист", "blister" }),
        new("tab", new L5("табл", "таблетка", "tab", "tablet", "tabletka"), false, 1m, 0,
            new[] { "табл", "таблетка", "таблетки", "таблеток", "tab", "tabl", "tablet", "tabletka" }),
        new("caps", new L5("капс", "капсула", "caps", "kapsül", "kapsula"), false, 1m, 0,
            new[] { "капс", "капсула", "капсулы", "капсул", "caps", "kapsül", "kapsul", "kapsula" }),
        new("amp", new L5("амп", "ампула", "amp", "ampul", "ampula"), false, 1m, 0,
            new[] { "амп", "ампула", "ампулы", "ампул", "amp", "ampul", "ampula" }),
        new("fl", new L5("фл", "флакон", "bottle", "şişe", "flakon"), false, 1m, 0,
            new[] { "фл", "флакон", "флак", "bottle", "şişe", "sise", "flakon" }),
        new("tube", new L5("туба", "туба", "tube", "tüp", "tuba"), false, 1m, 0,
            new[] { "туба", "tube", "tüp", "tup", "tuba" }),
    };

    private static readonly L5[] CategoryList =
    {
        new("Лекарства по рецепту", "Рецепт боюнча дарылар", "Prescription medicines", "Reçeteli ilaçlar", "Retsept bo'yicha dorilar"),
        new("Лекарства без рецепта", "Рецептсиз дарылар", "Over-the-counter medicines", "Reçetesiz ilaçlar", "Retseptsiz dorilar"),
        new("Витамины и БАД", "Витаминдер жана БАДдар", "Vitamins and supplements", "Vitamin ve takviyeler", "Vitaminlar va BFQ"),
        new("Мама и малыш", "Эне жана бала", "Mother and baby", "Anne ve bebek", "Ona va bola"),
        new("Гигиена и уход", "Гигиена жана кам көрүү", "Hygiene and care", "Hijyen ve bakım", "Gigiyena va parvarish"),
        new("Перевязочные материалы", "Таңуучу материалдар", "Dressings", "Sargı malzemeleri", "Bog'lov materiallari"),
        new("Медицинские изделия и приборы", "Медициналык буюмдар жана аспаптар", "Medical devices", "Tıbbi cihazlar", "Tibbiy buyumlar va asboblar"),
        new("Тест-полоски и тесты", "Тест тилкелери жана тесттер", "Test strips and tests", "Test şeritleri ve testler", "Test chiziqlari va testlar"),
        new("Травы и чаи", "Чөптөр жана чайлар", "Herbs and teas", "Bitkiler ve çaylar", "O'tlar va choylar"),
    };

    /// <summary>Формы выпуска — подсказки в карточке лекарства (чипы; можно написать свою).</summary>
    public static IReadOnlyList<L5> Forms { get; } = new[]
    {
        new L5("Таблетки", "Таблеткалар", "Tablets", "Tabletler", "Tabletkalar"),
        new L5("Капсулы", "Капсулалар", "Capsules", "Kapsüller", "Kapsulalar"),
        new L5("Раствор", "Эритме", "Solution", "Çözelti", "Eritma"),
        new L5("Сироп", "Сироп", "Syrup", "Şurup", "Sirop"),
        new L5("Мазь / гель", "Май / гель", "Ointment / gel", "Merhem / jel", "Malham / gel"),
        new L5("Капли", "Тамчылар", "Drops", "Damla", "Tomchilar"),
        new L5("Спрей", "Спрей", "Spray", "Sprey", "Sprey"),
        new L5("Свечи", "Шамдар", "Suppositories", "Fitiller", "Shamlar"),
    };

    /// <summary>Подсказки на вкладке «Упаковка»: сколько таблеток в блистере / упаковке (Blister = true — поле «в блистере», иначе «в упаковке»).</summary>
    public static IReadOnlyList<(L5 Title, string Qty, bool Blister)> PackTemplates { get; } = new[]
    {
        (new L5("Блистер 10", "Блистер 10", "Blister of 10", "10'luk blister", "10 talik blister"), "10", true),
        (new L5("Блистер 20", "Блистер 20", "Blister of 20", "20'lik blister", "20 talik blister"), "20", true),
        (new L5("Упаковка 30", "Таңгак 30", "Pack of 30", "30'luk kutu", "30 talik qadoq"), "30", false),
        (new L5("Упаковка 50", "Таңгак 50", "Pack of 50", "50'lik kutu", "50 talik qadoq"), "50", false),
        (new L5("Упаковка 100", "Таңгак 100", "Pack of 100", "100'lük kutu", "100 talik qadoq"), "100", false),
    };

    /// <summary>Подписи вкладки «Упаковка» для аптеки (блок «Продажа блистером и упаковкой»): цена и остаток на «Основном» — за ОДНУ таблетку, блистер и упаковка — единицы продажи (sale_units).</summary>
    public static string PackHead => Tr.T("Продажа блистером и упаковкой", "Блистер жана таңгак менен сатуу", "Selling by blister and pack", "Blister ve kutu ile satış", "Blister va qadoq bilan sotish");
    public static string PackHint => Tr.T("Цена, закупка и остаток на вкладке «Основное» — за одну таблетку (штуку). Блистер и упаковка — единицы продажи: касса сама спишет нужное число таблеток (блистер 10 — 10 таблеток).",
        "«Негизги» өтмөгүндөгү баа, сатып алуу жана калдык — бир таблетка (даана) үчүн. Блистер жана таңгак — сатуу бирдиктери: касса таблеткалардын керектүү санын өзү эсептен чыгарат (блистер 10 — 10 таблетка).",
        "Price, purchase and stock on the Main tab are per ONE tablet (piece). Blister and pack are selling units: the till deducts the right number of tablets (blister of 10 = 10 tablets).",
        "Ana sekmedeki fiyat, alış ve stok BİR tablet (adet) içindir. Blister ve kutu satış birimleridir: kasa doğru sayıda tableti düşer (10'luk blister = 10 tablet).",
        "Asosiy bo'limdagi narx, xarid va qoldiq BIR tabletka (dona) uchun. Blister va qadoq — sotish birliklari: kassa kerakli sondagi tabletkani o'zi yechadi (10 talik blister = 10 tabletka).");
    public static string BlisterQtyLabel => Tr.T("Таблеток в блистере", "Блистердеги таблетка саны", "Tablets in a blister", "Blisterdeki tablet", "Blisterdagi tabletka");
    public static string BlisterPriceLabel => Tr.T("Цена блистера", "Блистердин баасы", "Blister price", "Blister fiyatı", "Blister narxi");
    public static string PackQtyLabel => Tr.T("Таблеток в упаковке", "Таңгактагы таблетка саны", "Tablets in a pack", "Kutudaki tablet", "Qadoqdagi tabletka");
    public static string PackPriceLabel => Tr.T("Цена упаковки", "Таңгактын баасы", "Pack price", "Kutu fiyatı", "Qadoq narxi");
    public static string PriceAutoHint => Tr.T("Цену можно не вписывать: она посчитается как цена таблетки × число таблеток.", "Баасын жазбаса да болот: таблетканын баасы × таблетка саны катары эсептелет.",
        "You may leave the price empty: it is the tablet price × the number of tablets.", "Fiyat boş bırakılabilir: tablet fiyatı × tablet sayısı olarak hesaplanır.", "Narxni yozmasa ham bo'ladi: tabletka narxi × tabletkalar soni sifatida hisoblanadi.");

    /// <summary>Применить настройки по умолчанию при первом выборе сферы: раздел «Весы» скрыт (тумблер остаётся). Вызывается из <see cref="MarketSpheres.Set"/> только когда сфера сменилась НА «Аптеку».</summary>
    public static void ApplyDefaultsOnSelect()
    {
        foreach (var key in DefaultHiddenSections)
            SectionVisibility.Set(key, true);
    }

    /// <summary>Подпись значка «по рецепту» на плитке (на языке кассы).</summary>
    public static string RxBadge => Tr.T("РЕЦЕПТ", "РЕЦЕПТ", "Rx", "REÇETE", "RETSEPT");

    /// <summary>Подпись отметки «по рецепту» в карточке лекарства.</summary>
    public static string RxLabel => Tr.T("Только по рецепту", "Рецепт боюнча гана", "Prescription only", "Yalnızca reçeteli", "Faqat retsept bo'yicha");

    /// <summary>Связывает плитку каталога (Core) с данными лекарств: вызывается один раз при загрузке сборки.</summary>
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void WireHub()
    {
        PharmacyHub.IsActive = () => IsActive;
        PharmacyHub.Lookup = PharmacyMetaStore.Get;
        PharmacyHub.RxBadge = () => RxBadge;
    }
}

/// <summary>2026-12-17 (сфера «Аптека»): чистые правила кассира — без окон, чтобы их проверяли тесты.</summary>
public static class PharmacyRules
{
    /// <summary>Нужно ли напоминание «Проверьте рецепт» при добавлении товара в чек: только рецептурный препарат с отметкой <c>rx_required = 1</c>.</summary>
    public static bool NeedsRxCheck(PharmacyInfo? info) => info is { RxRequired: true };

    /// <summary>Срок скоро истекает, но ещё не вышел: «сегодня или в ближайшие <see cref="ServerStock.ExpiringDays"/> дней». Просрочку обрабатывает <see cref="ExpiryRules"/> / ExpiredSaleGuard.</summary>
    public static bool IsExpiringSoon(ProductExpiryIndex.Mark? mark, DateTime today) =>
        mark is not null && !ExpiryRules.IsExpired(mark, today) && (mark.Date.Date - today.Date).TotalDays is >= 0 and <= ServerStock.ExpiringDays;

    /// <summary>Подсказка кассиру: «Срок «X» — 12.01.2027 (через 25 дн.). Продавайте сначала ближайший срок.»</summary>
    public static string ExpiringSoonText(string title, ProductExpiryIndex.Mark mark, DateTime today)
    {
        var days = Math.Max(0, (int)(mark.Date.Date - today.Date).TotalDays);
        return Tr.T($"«{title}»: срок годности {mark.Date:dd.MM.yyyy} (через {days} дн.). Отпускайте сначала ближайший срок.",
            $"«{title}»: жарактуулук мөөнөтү {mark.Date:dd.MM.yyyy} ({days} күндөн кийин). Алгач эң жакын мөөнөттү сатыңыз.",
            $"“{title}”: expires {mark.Date:dd.MM.yyyy} (in {days} d). Dispense the nearest expiry first.",
            $"«{title}»: son kullanma {mark.Date:dd.MM.yyyy} ({days} gün sonra). Önce en yakın tarihliyi verin.",
            $"«{title}»: yaroqlilik muddati {mark.Date:dd.MM.yyyy} ({days} kundan keyin). Avval eng yaqin muddatlisini bering.");
    }

    /// <summary>Текст напоминания «Проверьте рецепт».</summary>
    public static string RxCheckText(string title) =>
        Tr.T($"«{title}» — рецептурный препарат. Проверьте рецепт у покупателя.",
            $"«{title}» — рецепт боюнча берилүүчү дары. Сатып алуучудан рецептти текшериңиз.",
            $"“{title}” is a prescription medicine. Check the customer's prescription.",
            $"«{title}» reçeteli bir ilaçtır. Müşterinin reçetesini kontrol edin.",
            $"«{title}» — retsept bo'yicha beriladigan dori. Xaridordan retseptni tekshiring.");

    /// <summary>Поиск по МНН: запрос (от 2 знаков) входит в МНН товара.</summary>
    public static bool MatchesInn(PharmacyInfo? info, string query) => info is not null && info.MatchesInn(query);
}
