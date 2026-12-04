using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Services;

/// <summary>2026-12-04 (1.18.2, задача 8 «проверка здоровья магазина»): насколько срочно.</summary>
public enum HealthLevel { Urgent, Fix, Note }

/// <summary>Куда ведёт «исправить»: список товаров на складе, окно «Неотправленное», копия базы.</summary>
public enum HealthFix { Products, Outbox, Backup }

/// <summary>Одна находка проверки. <paramref name="ProductIds"/> и <paramref name="Examples"/> — только у товарных находок.</summary>
public sealed record HealthFinding(string Key, HealthLevel Level, HealthFix Fix, string Title, string Advice, int Count,
    IReadOnlyList<string> ProductIds, IReadOnlyList<string> Examples);

/// <summary>Что проверять: всё берётся из памяти и с диска этой кассы, сервер не спрашивается и ничего не меняется.</summary>
public sealed record ShopHealthInput(
    IReadOnlyList<CatalogProductTileVm> Products,
    bool ShowPurchase,
    IReadOnlyDictionary<string, ProductExpiryIndex.Mark> Expiry,
    int UnsentWaiting,
    int UnsentErrors,
    DateTime? LastBackup,
    DateTime Now);

/// <summary>2026-12-04 (1.18.2, задача 8): проверка магазина одной кнопкой — товары без цены, штрихкода и категории, минусовые остатки, цена ниже закупки,
/// одинаковые штрихкоды, сроки годности, неотправленные записи и давность копии базы. Только читает.</summary>
public static class ShopHealth
{
    /// <summary>Копия базы делается раз в сутки сама; старше трёх дней — что-то мешает (нет места, права, касса не перезапускалась).</summary>
    public static readonly TimeSpan BackupStale = TimeSpan.FromDays(3);

    public const int SoonDays = 7;
    private const int ExampleCount = 5;

    /// <summary>Самая свежая копия базы кассы на этом компьютере; null — копий нет.</summary>
    public static DateTime? LastBackupTime()
    {
        try
        {
            var dir = new DirectoryInfo(DatabaseService.BackupDirectory);
            return dir.Exists ? dir.GetFiles("pos_local_*.db").Select(f => (DateTime?)f.LastWriteTime).Max() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Проверка магазина: папка копий не прочитана ({ex.Message}).", "WARNING");
            return null;
        }
    }

    public static IReadOnlyList<HealthFinding> Check(ShopHealthInput input)
    {
        var noPrice = new List<CatalogProductTileVm>();
        var belowCost = new List<CatalogProductTileVm>();
        var noBarcode = new List<CatalogProductTileVm>();
        var noCategory = new List<CatalogProductTileVm>();
        var negative = new List<CatalogProductTileVm>();
        var expired = new List<CatalogProductTileVm>();
        var soon = new List<CatalogProductTileVm>();
        var low = new List<CatalogProductTileVm>();
        var byBarcode = new Dictionary<string, List<CatalogProductTileVm>>(StringComparer.Ordinal);

        foreach (var p in input.Products)
        {
            var price = LocalCartService.ParsePrice(p.PriceLine ?? "");
            if (price <= 0 && !p.IsService) // у услуги цену часто называют на месте
                noPrice.Add(p);
            if (input.ShowPurchase && price > 0 && p.PurchasePrice > 0 && price < p.PurchasePrice - 0.0005)
                belowCost.Add(p);
            var barcode = (p.Barcode ?? "").Trim();
            // как в «Аналитике склада»: услуге штрихкод не нужен, у весового вместо него PLU весов
            if (barcode.Length == 0 && !p.IsService && p.Plu is not > 0)
                noBarcode.Add(p);
            if (barcode.Length > 0 && !p.IsService)
            {
                if (!byBarcode.TryGetValue(barcode, out var same))
                    byBarcode[barcode] = same = new List<CatalogProductTileVm>(1);
                same.Add(p);
            }
            if (StockAnalytics.CategoryKeyOf(p).Length == 0)
                noCategory.Add(p);
            if (p.IsNegativeStock && !p.IsService)
                negative.Add(p);
            if (p.IsRunningLow)
                low.Add(p);
            if (input.Expiry.TryGetValue(p.Id, out var mark) && mark.Quantity > 0)
            {
                if (mark.Expired)
                    expired.Add(p);
                else if (mark.DaysLeft <= SoonDays)
                    soon.Add(p);
            }
        }

        var found = new List<HealthFinding>();

        void Products(string key, HealthLevel level, List<CatalogProductTileVm> list, string title, string advice)
        {
            if (list.Count == 0)
                return;
            found.Add(new HealthFinding(key, level, HealthFix.Products, title, advice, list.Count,
                list.Select(p => p.Id).ToList(), list.Take(ExampleCount).Select(p => p.Title).ToList()));
        }

        if (input.UnsentErrors > 0)
            found.Add(new HealthFinding("unsent-errors", HealthLevel.Urgent, HealthFix.Outbox,
                Tr.T("Не отправлено на сервер из-за ошибки", "Ката себебинен серверге жөнөтүлгөн жок", "Not sent to the server because of an error", "Hata yüzünden sunucuya gönderilmedi", "Xato tufayli serverga yuborilmadi"),
                Tr.T("Эти чеки и операции сами не уйдут — откройте «Неотправленное» и разберите.", "Бул чектер жана операциялар өзү кетпейт — «Жөнөтүлбөгөндөрдү» ачып караңыз.",
                    "These receipts and operations will not go by themselves — open “Unsent” and sort them out.", "Bu fişler ve işlemler kendiliğinden gitmez — «Gönderilmeyenler»i açıp inceleyin.", "Bu cheklar va amallar o'zi ketmaydi — «Yuborilmaganlar»ni ochib ko'ring."),
                input.UnsentErrors, [], []));
        Products("no-price", HealthLevel.Urgent, noPrice,
            Tr.T("Товары без цены", "Баасы жок товарлар", "Products without a price", "Fiyatsız ürünler", "Narxsiz mahsulotlar"),
            Tr.T("Кассир не сможет продать их правильно — задайте цену.", "Кассир аларды туура сата албайт — баасын коюңуз.", "The cashier cannot sell them properly — set a price.",
                "Kasiyer bunları doğru satamaz — fiyat belirleyin.", "Kassir ularni to'g'ri sota olmaydi — narx qo'ying."));
        Products("below-cost", HealthLevel.Urgent, belowCost,
            Tr.T("Цена продажи ниже закупки", "Сатуу баасы сатып алуудан төмөн", "Selling price below cost", "Satış fiyatı alışın altında", "Sotuv narxi xarid narxidan past"),
            Tr.T("Каждая продажа — убыток. Проверьте цену и закупку.", "Ар бир сатуу — чыгым. Баасын жана сатып алуу баасын текшериңиз.", "Every sale loses money. Check the price and the cost.",
                "Her satış zarar ettirir. Fiyatı ve alışı kontrol edin.", "Har bir sotuv zarar. Narx va xarid narxini tekshiring."));
        Products("expired", HealthLevel.Urgent, expired,
            Tr.T("Просроченные товары на остатке", "Мөөнөтү өткөн товарлар калдыкта", "Expired products in stock", "Stokta son kullanma tarihi geçmiş ürünler", "Qoldiqda muddati o'tgan mahsulotlar"),
            Tr.T("Уберите с полки и спишите.", "Текчеден алып, эсептен чыгарыңыз.", "Remove from the shelf and write off.", "Raftan kaldırıp stoktan düşün.", "Javondan olib, hisobdan chiqaring."));
        Products("negative", HealthLevel.Fix, negative,
            Tr.T("Минусовые остатки", "Терс калдыктар", "Negative stock", "Eksi stok", "Manfiy qoldiqlar"),
            Tr.T("Проведите приход, который не внесли, или ревизию.", "Киргизилбей калган кирүүнү же ревизияны өткөрүңүз.", "Post the missing receiving or do a stock count.",
                "Girilmeyen mal kabulü veya sayımı yapın.", "Kiritilmagan kirim yoki reviziyani o'tkazing."));
        var doubles = byBarcode.Values.Where(v => v.Count > 1).SelectMany(v => v).ToList();
        Products("duplicate-barcode", HealthLevel.Fix, doubles,
            Tr.T("Один штрихкод у нескольких товаров", "Бир штрихкод бир нече товарда", "One barcode on several products", "Aynı barkod birkaç üründe", "Bitta shtrix-kod bir nechta mahsulotda"),
            Tr.T("Касса может пробить не тот товар — оставьте штрихкод у одного.", "Касса башка товарды урушу мүмкүн — штрихкодду бирөөндө гана калтырыңыз.", "The till may ring up the wrong product — keep the barcode on one.",
                "Kasa yanlış ürünü okutabilir — barkodu yalnızca birinde bırakın.", "Kassa boshqa mahsulotni urishi mumkin — shtrix-kodni bittasida qoldiring."));
        if (input.UnsentWaiting > 0)
            found.Add(new HealthFinding("unsent-waiting", HealthLevel.Fix, HealthFix.Outbox,
                Tr.T("Ждут отправки на сервер", "Серверге жөнөтүүнү күтүп турат", "Waiting to be sent to the server", "Sunucuya gönderilmeyi bekliyor", "Serverga yuborilishini kutmoqda"),
                Tr.T("Проверьте связь; обычно уходят сами.", "Байланышты текшериңиз; адатта өзү кетет.", "Check the connection; they usually go by themselves.",
                    "Bağlantıyı kontrol edin; genelde kendiliğinden gider.", "Aloqani tekshiring; odatda o'zi ketadi."),
                input.UnsentWaiting, [], []));
        if (input.LastBackup is not { } backup || input.Now - backup > BackupStale)
            found.Add(new HealthFinding("backup", HealthLevel.Fix, HealthFix.Backup,
                input.LastBackup is { } last
                    ? Tr.T($"Копия базы кассы давно не делалась: {last:dd.MM.yyyy}", $"Кассанын базасынын көчүрмөсү көптөн бери жасалган жок: {last:dd.MM.yyyy}", $"The till database has not been backed up for a while: {last:dd.MM.yyyy}",
                        $"Kasa veritabanı uzun süredir yedeklenmedi: {last:dd.MM.yyyy}", $"Kassa bazasining nusxasi ancha vaqtdan beri olinmagan: {last:dd.MM.yyyy}")
                    : Tr.T("Копий базы кассы на этом компьютере нет", "Бул компьютерде кассанын базасынын көчүрмөсү жок", "No backup of the till database on this computer", "Bu bilgisayarda kasa veritabanının yedeği yok", "Bu kompyuterda kassa bazasining nusxasi yo'q"),
                Tr.T("В базе — неотправленные чеки и закупочные цены. Сделайте копию сейчас.", "Базада — жөнөтүлбөгөн чектер жана сатып алуу баалары. Көчүрмөнү азыр жасаңыз.",
                    "The database holds unsent receipts and costs. Make a copy now.", "Veritabanında gönderilmemiş fişler ve alış fiyatları var. Şimdi yedek alın.", "Bazada yuborilmagan cheklar va xarid narxlari bor. Hozir nusxa oling."),
                1, [], []));
        Products("expiring", HealthLevel.Note, soon,
            Tr.T($"Срок годности истекает за {SoonDays} дней", $"Жарактуулук мөөнөтү {SoonDays} күндө бүтөт", $"Expiring within {SoonDays} days", $"{SoonDays} gün içinde son kullanma tarihi doluyor", $"{SoonDays} kun ichida muddati tugaydi"),
            Tr.T("Продайте первыми или сделайте скидку.", "Биринчи сатыңыз же арзандатыңыз.", "Sell them first or discount them.", "Önce bunları satın veya indirim yapın.", "Avval shularni soting yoki chegirma qiling."));
        Products("low", HealthLevel.Note, low,
            Tr.T("Заканчиваются", "Түгөнүп баратат", "Running low", "Tükenmek üzere", "Tugab bormoqda"),
            Tr.T("Пора заказать у поставщика.", "Жеткирүүчүгө буйрутма берүү убагы.", "Time to order from the supplier.", "Tedarikçiye sipariş zamanı.", "Ta'minotchiga buyurtma vaqti keldi."));
        Products("no-barcode", HealthLevel.Note, noBarcode,
            Tr.T("Товары без штрихкода", "Штрихкоду жок товарлар", "Products without a barcode", "Barkodsuz ürünler", "Shtrix-kodsiz mahsulotlar"),
            Tr.T("Их не пробить сканером. Добавьте или сгенерируйте штрихкод.", "Аларды сканер менен уруу мүмкүн эмес. Штрихкод кошуңуз же түзүңүз.", "They cannot be scanned. Add or generate a barcode.",
                "Tarayıcıyla okutulamaz. Barkod ekleyin veya oluşturun.", "Ularni skaner bilan urib bo'lmaydi. Shtrix-kod qo'shing yoki yarating."));
        Products("no-category", HealthLevel.Note, noCategory,
            Tr.T("Товары без категории", "Категориясыз товарлар", "Products without a category", "Kategorisiz ürünler", "Kategoriyasiz mahsulotlar"),
            Tr.T("Отметьте их на складе и назначьте категорию через «Действия».", "Аларды кампада белгилеп, «Аракеттер» аркылуу категория бериңиз.", "Tick them in the warehouse and set a category via “Actions”.",
                "Depoda işaretleyip «İşlemler»den kategori atayın.", "Omborda belgilab, «Amallar» orqali kategoriya bering."));

        return found.OrderBy(f => f.Level).ToList(); // порядок внутри уровня — как добавляли (устойчивая сортировка)
    }
}
