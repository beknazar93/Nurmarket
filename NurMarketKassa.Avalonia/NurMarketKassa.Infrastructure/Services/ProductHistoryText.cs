using System.Globalization;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>Строка записи журнала для экрана. <see cref="Before"/> null — значение одно (создание, удаление, «изменено»).</summary>
public sealed record ProductHistoryLine(string Label, string? Before, string After);

/// <summary>2026-12-05 («История товара»): что показать из журнала изменений — подписи на 5 языках вместо имён полей и кодов сервера, значения людям,
/// и отсев закупки для тех, кто её в карточке товара не видит. Ничего не вычисляется — только то, что прислал сервер.</summary>
public static partial class ProductHistoryText
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    // Служебные поля — не показываются (как в веб-кабинете).
    private static readonly HashSet<string> Service = new(StringComparer.Ordinal)
    {
        "id", "company_id", "seq", "date", "created_at", "updated_at", "telegram_photo_file_id", "created_by_id", "product_id", "branch_id", "is_test", "kind", "thumb",
    };

    private static readonly string[] Order =
    {
        "name", "barcode", "price", "purchase_price", "markup_percent", "wholesale_price", "discount_percent", "category_id", "brand_id", "client_id", "unit", "unit_code",
        "is_weight", "plu", "code", "article", "status", "description", "country", "expiration_date", "minimum_quantity", "vat_rate", "image", "alt", "is_primary",
        "stock", "hotkey_group", "is_adult", "shelf_life_days", "track_serials", "warranty_months", "quantity",
    };

    /// <summary>Закупка, наценка, себестоимость и поставщик — только тем, кому они показываются (в карточке и «Поступлениях»).</summary>
    public static bool IsRestricted(string field)
    {
        var f = field.ToLowerInvariant();
        return f.Contains("purchase") || f.Contains("markup") || f.Contains("cost") || f.Contains("margin") || f.Contains("supplier") || f == "client_id";
    }

    public static string OpText(string op) => op switch
    {
        "create" => T("Создан", "Түзүлдү", "Created", "Oluşturuldu", "Yaratildi"),
        "update" => T("Изменён", "Өзгөртүлдү", "Changed", "Değiştirildi", "O'zgartirildi"),
        "delete" => T("Удалён", "Өчүрүлдү", "Deleted", "Silindi", "O'chirildi"),
        "restore" => T("Возвращён из корзины", "Себеттен кайтарылды", "Restored from trash", "Çöp kutusundan geri alındı", "Savatdan qaytarildi"),
        "import" => T("Загрузка товаров", "Товарларды жүктөө", "Product upload", "Ürün yükleme", "Mahsulotlarni yuklash"),
        "barcode_insert" => T("Добавлен штрихкод", "Штрихкод кошулду", "Barcode added", "Barkod eklendi", "Shtrix-kod qo'shildi"),
        "barcode_update" => T("Изменён штрихкод", "Штрихкод өзгөртүлдү", "Barcode changed", "Barkod değiştirildi", "Shtrix-kod o'zgartirildi"),
        "barcode_delete" => T("Убран штрихкод", "Штрихкод алынды", "Barcode removed", "Barkod kaldırıldı", "Shtrix-kod olib tashlandi"),
        "image_insert" => T("Добавлено фото", "Сүрөт кошулду", "Photo added", "Fotoğraf eklendi", "Rasm qo'shildi"),
        "image_update" => T("Изменено фото", "Сүрөт өзгөртүлдү", "Photo changed", "Fotoğraf değiştirildi", "Rasm o'zgartirildi"),
        "image_delete" => T("Удалено фото", "Сүрөт өчүрүлдү", "Photo deleted", "Fotoğraf silindi", "Rasm o'chirildi"),
        _ => T("Другое действие", "Башка аракет", "Other action", "Başka işlem", "Boshqa amal"),
    };

    /// <summary>Подпись поля; null — поле программе незнакомо (его имя на экран не выводится).</summary>
    public static string? FieldLabel(string field) => field switch
    {
        "name" => T("Название", "Аталышы", "Name", "Ad", "Nomi"),
        "barcode" => T("Штрихкод", "Штрихкод", "Barcode", "Barkod", "Shtrix-kod"),
        "price" => T("Цена продажи", "Сатуу баасы", "Sale price", "Satış fiyatı", "Sotuv narxi"),
        "purchase_price" => T("Цена закупки", "Сатып алуу баасы", "Purchase price", "Alış fiyatı", "Xarid narxi"),
        "markup_percent" => T("Наценка", "Үстөк", "Markup", "Kâr marjı", "Ustama"),
        "wholesale_price" => T("Оптовая цена", "Дүң баа", "Wholesale price", "Toptan fiyat", "Ulgurji narx"),
        "discount_percent" => T("Скидка", "Арзандатуу", "Discount", "İndirim", "Chegirma"),
        "category_id" => T("Категория", "Категория", "Category", "Kategori", "Kategoriya"),
        "brand_id" => T("Бренд", "Бренд", "Brand", "Marka", "Brend"),
        "client_id" => T("Поставщик", "Жеткирүүчү", "Supplier", "Tedarikçi", "Yetkazib beruvchi"),
        "unit" => T("Единица", "Бирдик", "Unit", "Birim", "Birlik"),
        "unit_code" => T("Код единицы", "Бирдиктин коду", "Unit code", "Birim kodu", "Birlik kodi"),
        "is_weight" => T("Весовой", "Салмактуу", "Sold by weight", "Tartılı ürün", "Tortiladigan"),
        "plu" => "PLU",
        "code" => T("Код", "Код", "Code", "Kod", "Kod"),
        "article" => T("Артикул", "Артикул", "SKU", "Stok kodu", "Artikul"),
        "status" => T("Статус", "Статус", "Status", "Durum", "Holat"),
        "description" => T("Описание", "Сүрөттөмө", "Description", "Açıklama", "Tavsif"),
        "country" => T("Страна", "Өлкө", "Country", "Ülke", "Mamlakat"),
        "expiration_date" => T("Срок годности", "Жарактуулук мөөнөтү", "Expiry date", "Son kullanma tarihi", "Yaroqlilik muddati"),
        "minimum_quantity" => T("Минимальный остаток", "Эң аз калдык", "Minimum stock", "Asgari stok", "Eng kam qoldiq"),
        "vat_rate" => T("НДС", "КНС", "VAT", "KDV", "QQS"),
        "image" => T("Фото", "Сүрөт", "Photo", "Fotoğraf", "Rasm"),
        "alt" => T("Подпись фото", "Сүрөттүн коштомосу", "Photo caption", "Fotoğraf açıklaması", "Rasm izohi"),
        "is_primary" => T("Главное фото", "Башкы сүрөт", "Main photo", "Ana fotoğraf", "Asosiy rasm"),
        "stock" => T("Учёт остатка", "Калдык эсеби", "Stock tracking", "Stok takibi", "Qoldiq hisobi"),
        "hotkey_group" => T("Быстрая кнопка", "Тез баскыч", "Hotkey", "Hızlı tuş", "Tezkor tugma"),
        "is_adult" => "18+",
        "shelf_life_days" => T("Срок хранения, дней", "Сактоо мөөнөтү, күн", "Shelf life, days", "Raf ömrü, gün", "Saqlash muddati, kun"),
        "track_serials" => T("Серийные номера", "Сериялык номерлер", "Serial numbers", "Seri numaraları", "Seriya raqamlari"),
        "warranty_months" => T("Гарантия, мес.", "Кепилдик, ай", "Warranty, months", "Garanti, ay", "Kafolat, oy"),
        "quantity" => T("Остаток", "Калдык", "Stock", "Stok", "Qoldiq"),
        _ => null,
    };

    private static bool IsEmpty(JsonElement? v) =>
        v is not { } e || e.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined || (e.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(e.GetString()));

    private static bool IsRowSnapshot(ProductChange c) => ProductHistoryApi.IsSnapshot(c.Op);

    private static IEnumerable<ProductChangeValue> Shown(ProductChange c, bool showMoney) => c.Changes
        .Where(v => !Service.Contains(v.Field) && (showMoney || !IsRestricted(v.Field)))
        .Where(v => !IsRowSnapshot(c) || (v.Field != "quantity" && !IsEmpty(v.After)))
        .OrderBy(v => Array.IndexOf(Order, v.Field) is var i and >= 0 ? i : int.MaxValue);

    /// <summary>Правка, в которой менялась только закупка/наценка/поставщик, тем, кто их не видит, не показывается вовсе.</summary>
    public static bool IsVisible(ProductChange c, bool showMoney)
    {
        if (showMoney || c.Op is not ("update" or "restore"))
            return true;
        var real = c.Changes.Where(v => !Service.Contains(v.Field)).ToList();
        return real.Count == 0 || real.Any(v => !IsRestricted(v.Field));
    }

    /// <summary>Строки одной записи. <paramref name="name"/> — название по коду справочника (null — не нашлось).</summary>
    public static List<ProductHistoryLine> Lines(ProductChange c, bool showMoney, Func<ProductHistoryRef, string, string?>? name = null)
    {
        var lines = new List<ProductHistoryLine>();
        if (c.Op == "import")
        {
            Import(c, showMoney, lines);
            return lines;
        }

        var unknown = 0;
        foreach (var v in Shown(c, showMoney))
        {
            if (FieldLabel(v.Field) is not { } label)
            {
                unknown++;
                continue;
            }
            // 2026-12-05 (живая проверка): «Фото: есть фото → есть фото» ничего не говорило — та же ссылка не показывается, другая — «Фото: изменено».
            if (v.Field == "image" && v.IsPair && !IsEmpty(v.Before) && !IsEmpty(v.After))
            {
                if (v.Before!.Value.ToString() != v.After!.Value.ToString())
                    lines.Add(new ProductHistoryLine(label, null, T("изменено", "өзгөртүлдү", "changed", "değiştirildi", "o'zgartirildi")));
                continue;
            }
            lines.Add(v.IsPair
                ? new ProductHistoryLine(label, Value(v.Field, v.Before, name, v.Named), Value(v.Field, v.After, name, v.Named))
                : new ProductHistoryLine(label, null, Value(v.Field, v.After, name, v.Named)));
        }

        // Незнакомые поля — без имён и значений (в них может оказаться что угодно, в том числе закупка).
        if (unknown > 0 && !IsRowSnapshot(c))
            lines.Add(new ProductHistoryLine(T("Прочие данные", "Башка маалыматтар", "Other data", "Diğer veriler", "Boshqa ma'lumotlar"), null,
                T("изменено", "өзгөртүлдү", "changed", "değiştirildi", "o'zgartirildi")));
        return lines;
    }

    private static void Import(ProductChange c, bool showMoney, List<ProductHistoryLine> lines)
    {
        JsonElement? Get(string field) => c.Changes.FirstOrDefault(v => v.Field == field)?.After;
        if (Get("ok") is { ValueKind: JsonValueKind.False })
            lines.Add(new ProductHistoryLine(T("Итог", "Жыйынтык", "Result", "Sonuç", "Natija"), null, T("не загружено", "жүктөлгөн жок", "not uploaded", "yüklenmedi", "yuklanmadi")));
        foreach (var (field, label) in new[]
                 {
                     ("rows", T("Строк", "Саптар", "Rows", "Satır", "Qatorlar")), ("created", T("Новых", "Жаңылары", "New", "Yeni", "Yangi")),
                     ("errors", T("Ошибок", "Каталар", "Errors", "Hata", "Xatolar")),
                 })
            if (!IsEmpty(Get(field)))
                lines.Add(new ProductHistoryLine(label, null, Value(field, Get(field))));
        if (showMoney && Get("detail") is { ValueKind: JsonValueKind.String } detail && !IsEmpty(detail))
            lines.Add(new ProductHistoryLine(T("Подробности", "Толук маалымат", "Details", "Ayrıntılar", "Tafsilotlar"), null, Cut(detail.GetString()!)));
    }

    /// <param name="named">2026-12-05: сервер уже прислал название (changes_names) — по коду в справочнике его искать не надо.</param>
    public static string Value(string field, JsonElement? raw, Func<ProductHistoryRef, string, string?>? name = null, bool named = false)
    {
        if (IsEmpty(raw))
            return "—";
        var v = raw!.Value;
        if (v.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return v.ValueKind == JsonValueKind.True ? T("да", "ооба", "yes", "evet", "ha") : T("нет", "жок", "no", "hayır", "yo'q");
        if (v.ValueKind == JsonValueKind.Object)
            return v.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? Cut(n.GetString()!) : "—";
        if (v.ValueKind == JsonValueKind.Array)
            return "—";
        var text = (v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText()).Trim();

        if (RefKind(field) is { } kind)
            return named && !Guid.TryParse(text, out _) ? Cut(text)
                : name?.Invoke(kind, text) is { Length: > 0 } found ? found
                : T("название не найдено", "аталышы табылган жок", "name not found", "ad bulunamadı", "nomi topilmadi");

        var isNumber = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number);
        switch (field)
        {
            case "barcode" or "code" or "article" or "plu" or "unit_code" or "name":
                return Cut(text);
            case "price" or "purchase_price" or "wholesale_price":
                return isNumber ? MoneyText.PriceSom(number) : Cut(text);
            case "markup_percent" or "discount_percent" or "vat_rate":
                return isNumber ? number.ToString("0.##", Ru) + " %" : Cut(text);
            case "status":
                return text switch
                {
                    "active" => T("активен", "активдүү", "active", "aktif", "faol"),
                    "archived" => T("в архиве", "архивде", "archived", "arşivde", "arxivda"),
                    _ => T("другой статус", "башка статус", "another status", "başka durum", "boshqa holat"),
                };
            case "image":
                return T("есть фото", "сүрөт бар", "photo present", "fotoğraf var", "rasm bor");
            case "expiration_date":
                return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date.ToString("dd.MM.yyyy", Ru) : Cut(text);
        }

        if (Guid.TryParse(text, out _))
            return T("задано", "коюлган", "set", "ayarlı", "belgilangan");
        // Десятичные строки сервера («12.500») — по-людски; целые и всё остальное как есть.
        if (isNumber && (v.ValueKind == JsonValueKind.Number || text.Contains('.')))
            return number.ToString("0.####", Ru);
        return Cut(text);
    }

    private static ProductHistoryRef? RefKind(string field) => field switch
    {
        "category_id" => ProductHistoryRef.Category,
        "brand_id" => ProductHistoryRef.Brand,
        "client_id" => ProductHistoryRef.Supplier,
        _ => null,
    };

    /// <summary>Какие справочники нужны, чтобы назвать значения этих записей.</summary>
    public static HashSet<ProductHistoryRef> NeededRefs(IEnumerable<ProductChange> rows, bool showMoney) =>
        rows.SelectMany(c => Shown(c, showMoney)).Where(v => !v.Named).Select(v => RefKind(v.Field)).OfType<ProductHistoryRef>().ToHashSet();

    private static string Cut(string s) => s.Length > 120 ? s[..120] + "…" : s;

    /// <summary>Машинный код («web», «manual_edit») — не для экрана.</summary>
    public static bool LooksLikeCode(string text) =>
        text.Length > 0 && !text.Contains(' ') && text.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '-' or '.');

    /// <summary>2026-12-05: «Откуда» — по коду источника (source). Неизвестный код и старый сервер — подпись сервера (source_label), машинные коды не выводим.
    /// Подпись «Касса NurMarket …» переводим целиком: в ней версия кассы.</summary>
    public static string SourceText(string sourceLabel, string source = "")
    {
        const string till = "Касса NurMarket";
        if (sourceLabel.StartsWith(till, StringComparison.OrdinalIgnoreCase))
            return T("Касса NurMarket", "NurMarket кассасы", "NurMarket till", "NurMarket kasası", "NurMarket kassasi") + sourceLabel[till.Length..];
        return source switch
        {
            "web" => T("Сайт NurCRM", "NurCRM сайты", "NurCRM website", "NurCRM sitesi", "NurCRM sayti"),
            "kassa" => T("Касса", "Касса", "Till", "Kasa", "Kassa"),
            "app" => T("Мобильное приложение", "Мобилдик тиркеме", "Mobile app", "Mobil uygulama", "Mobil ilova"),
            "import" => T("Загрузка из файла", "Файлдан жүктөө", "File import", "Dosyadan yükleme", "Fayldan yuklash"),
            "api" => T("Внешняя программа (API)", "Тышкы программа (API)", "External program (API)", "Harici program (API)", "Tashqi dastur (API)"),
            "system" => T("Система", "Система", "System", "Sistem", "Tizim"),
            "journal" => T("Старый журнал", "Эски журнал", "Old log", "Eski günlük", "Eski jurnal"),
            "unknown" => T("Неизвестно", "Белгисиз", "Unknown", "Bilinmiyor", "Noma'lum"),
            _ => LooksLikeCode(sourceLabel) ? "" : sourceLabel,
        };
    }

    /// <summary>«Кто · откуда» (IP — только тем, кто видит закупку: владелец и администратор).</summary>
    public static string Meta(ProductChange c, bool showIp) => string.Join(" · ", new[]
    {
        c.UserName,
        SourceText(c.SourceLabel, c.Source) is { Length: > 0 } s ? T("откуда: ", "кайдан: ", "from: ", "kaynak: ", "qayerdan: ") + s : "",
        showIp && c.Ip.Length > 0 ? "IP " + c.Ip : "",
    }.Where(x => x.Length > 0));
}
