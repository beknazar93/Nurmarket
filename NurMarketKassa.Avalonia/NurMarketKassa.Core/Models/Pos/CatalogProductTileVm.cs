using System.ComponentModel;
using System.Runtime.CompilerServices;

#nullable enable

namespace NurMarketKassa.Models.Pos;

/// <summary>Поштучная продажа из упаковки (поле "packages" в карточке товара NurCRM).</summary>
public sealed class ProductPackageOption
{
    /// <summary>ID самой упаковки на сервере — при добавлении в корзину нужно передавать
    /// именно его ("sale_package_id"), а не выставлять unit_price вручную: сервер сам
    /// подставляет цену пачки и не спотыкается о проверку "не ниже закупочной", которая
    /// применяется только при ручном оверрайде unit_price на базовом товаре.</summary>
    public string? Id { get; init; }
    public string Name { get; init; } = "";
    public double QuantityInPackage { get; init; }
    public string Unit { get; init; } = "";
    public double PieceUnitPrice { get; init; }
}

/// <summary>Один товар из состава комплекта (карточка "Комплект" в Складе/на сайте) — сам
/// товар и сколько его штук/кг входит в набор.</summary>
public sealed class BundleComponent
{
    public string ProductId { get; init; } = "";
    /// <summary>Название на момент добавления в комплект — чтобы показать состав, даже если
    /// сам компонент потом переименуют/удалят из каталога.</summary>
    public string ProductName { get; init; } = "";
    public double Quantity { get; init; } = 1;
}

/// <summary>Один вариант доп. штрихкода (поле "alternate_barcodes" в новом виде на сайте,
/// 2026-09-21) — свой штрихкод, своё название (сочетается с названием товара при сканировании,
/// например «Асу вода» + «Клубничный» → «Асу вода Клубничный») и количество в упаковке
/// (только для отображения — на количество строки в чеке не влияет).</summary>
public sealed class AlternateBarcodeVariant
{
    public string Barcode { get; init; } = "";
    public string? Name { get; init; }
    public double Quantity { get; init; }
}

/// <summary>
/// Catalog product tile view-model (UI-agnostic). Image paths are resolved by host converters.
/// Color properties expose hex strings; hosts convert them to brushes via HexToBrushConverter.
/// </summary>
public sealed class CatalogProductTileVm : INotifyPropertyChanged
{
    /// <summary>Подсветка остатка: нет в наличии (0 и меньше) или не выше «Минимального остатка» карточки.
    /// 2026-12-05 (одно правило с сервером, preset=stock_below_min): «ниже минимума» — только minimum_quantity > 0 и 0 < остаток <= минимума
    /// (<see cref="IsRunningLow"/>); нулевые и минусовые — только «нет в наличии». Общий порог 10 для товаров без минимума убран: сервер их не считает.</summary>
    public static bool IsLow(double quantity, double? minQuantity) =>
        quantity <= 0 || minQuantity is > 0 && quantity <= minQuantity.Value;

    private string? _barcode;
    private string? _stockInfo;
    private bool _isFavorite;
    private bool _isUnitInvalid;
    private bool _isLowStock;
    private double _quantity;
    private string? _productImagePath;
    private bool _mustWeigh;
    private string? _unit;

    public CatalogProductTileVm(
        string id,
        string title,
        string priceLine,
        bool mustWeigh,
        string? imageUrl = null)
    {
        Id = id;
        Title = title;
        PriceLine = priceLine;
        _mustWeigh = mustWeigh;
        ImageUrl = imageUrl;
        OnPropertyChanged(nameof(MustWeigh));
        OnPropertyChanged(nameof(IsWeighted));
        OnPropertyChanged(nameof(TypeBadgeBackground));
        OnPropertyChanged(nameof(TypeBadgeForeground));
        OnPropertyChanged(nameof(TypeBadgeText));
    }

    // 2026-11-06 (В16, память): повторяющиеся короткие значения — один общий экземпляр на значение (StringPool), а не по копии на каждый из 15 000 товаров.
    private string? _category, _brand, _country, _kind, _statusDisplay, _hotkeyGroupName, _status, _hotkeyGroup;

    public string? Category { get => _category; set => _category = NurMarketKassa.Core.Application.StringPool.Shared.Intern(value); }
    public string? Brand { get => _brand; set => _brand = NurMarketKassa.Core.Application.StringPool.Shared.Intern(value); }

    // ── 2026-10-06, редизайн склада: подпись «категория · бренд», срок годности, цена числом для сортировки ──

    /// <summary>«Категория · Бренд» под названием в таблице склада.</summary>
    public string SubtitleText => string.Join(" · ", new[] { Category, Brand }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()));

    public bool HasSubtitle => SubtitleText.Length > 0;

    private string? _expiryBadgeText;
    private bool _expiryExpired;

    /// <summary>Метка срока годности («Просрочен 12.09», «Срок до 10.10») — из справочника сроков сервера (ProductExpiryIndex).</summary>
    public string? ExpiryBadgeText
    {
        get => _expiryBadgeText;
        set
        {
            if (_expiryBadgeText == value)
                return;
            _expiryBadgeText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasExpiryBadge));
        }
    }

    public bool HasExpiryBadge => !string.IsNullOrEmpty(_expiryBadgeText);

    public bool ExpiryExpired
    {
        get => _expiryExpired;
        set
        {
            if (_expiryExpired == value)
                return;
            _expiryExpired = value;
            OnPropertyChanged();
        }
    }

    // 2026-11-19 (склад К-8, резервы): поля сервера reserved/available (приходят, только если у компании включены резервы). null — полей нет, вид склада прежний.
    /// <summary>Сколько товара в резерве.</summary>
    public double? Reserved { get; set; }

    /// <summary>Свободный остаток (остаток минус резервы).</summary>
    public double? Available { get; set; }

    private string? _reservedInfo;

    /// <summary>«Свободно 12 (в резерве 3)» — готовая подпись под плашкой остатка (строит ProductCatalogMapper); пусто — резервов нет.</summary>
    public string? ReservedInfo
    {
        get => _reservedInfo;
        set
        {
            if (_reservedInfo == value)
                return;
            _reservedInfo = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasReservedInfo));
        }
    }

    public bool HasReservedInfo => !string.IsNullOrEmpty(_reservedInfo);

    // 2026-11-20 (ТЗ «Автозапчасти», АЗ6): данные запчасти (состояние, каталожный номер, ячейка) — только в сфере «Автозапчасти»; в остальных сферах всё пусто, плитка прежняя.
    /// <summary>Данные запчасти товара (<see cref="AutoPartHub"/>); null — не сфера «Автозапчасти» или данных нет.</summary>
    public AutoPartInfo? Part => AutoPartHub.Of(Id);

    // 2026-12-17 (сфера «Аптека»): данные лекарства (МНН, форма, дозировка, «по рецепту») — только в сфере «Аптека»; в остальных сферах null, плитка прежняя.
    /// <summary>Данные лекарства (<see cref="PharmacyHub"/>); null — не сфера «Аптека» или данных нет.</summary>
    public PharmacyInfo? Drug => PharmacyHub.Of(Id);

    /// <summary>Значок состояния на плитке: «ОРИГ» / «OES» / «АНАЛОГ» / «Б/У» / «ВОССТ»; пусто — не задано. 2026-12-17: в «Аптеке» — «РЕЦЕПТ» у рецептурного препарата (тот же значок плитки).</summary>
    public string PartBadgeText => Part is { State.Length: > 0 } p ? AutoPartHub.StateBadge?.Invoke(p.State) ?? "" : Drug is { RxRequired: true } ? PharmacyHub.RxBadge?.Invoke() ?? "Rx" : "";

    public bool HasPartBadge => PartBadgeText.Length > 0;

    /// <summary>Мелкая строка плитки: «0986452041 · яч. A-3-2» (артикул, как он в карточке, и ячейка).</summary>
    public string PartLine
    {
        get
        {
            var p = Part;
            if (p is null)
                return Drug?.Line ?? ""; // 2026-12-17: «Аптека» — «парацетамол · 500 мг · таблетки»
            var parts = new List<string>(2);
            var number = !string.IsNullOrWhiteSpace(Article) ? Article!.Trim() : p.Oem.FirstOrDefault() ?? p.PartNo;
            if (!string.IsNullOrEmpty(number))
                parts.Add(number);
            if (p.Location.Length > 0)
                parts.Add((AutoPartHub.CellLabel?.Invoke() ?? "") + " " + p.Location);
            return string.Join(" · ", parts).Trim();
        }
    }

    public bool HasPartLine => PartLine.Length > 0;

    /// <summary>2026-11-20: мелкая строка плитки с брендом — «Bosch · 0451103092 · яч. A-3-2». У новых товаров бренд в названии не пишется, а карточка в каталог
    /// приходит не сразу, поэтому бренд берётся и из журнала импорта. Бренд, уже стоящий в названии, не повторяется. Только сфера «Автозапчасти».</summary>
    public string PartTileLine
    {
        get
        {
            var line = PartLine;
            if (line.Length == 0 || Part is null)
                return line; // 2026-12-17: у лекарства бренд к строке не добавляем (она уже «МНН · доза · форма»)
            var brand = (Brand ?? "").Trim();
            if (brand.Length == 0 && AutoPartHub.Active)
                brand = AutoPartHub.BrandOf?.Invoke(Id)?.Trim() ?? "";
            return brand.Length == 0 || Title.Contains(brand, StringComparison.OrdinalIgnoreCase) ? line : brand + " · " + line;
        }
    }

    /// <summary>«яч. A-3-2» — ячейка склада для таблицы владельца (пусто, если ячейки нет или сфера другая).</summary>
    public string PartCellText => Part is { Location.Length: > 0 } p ? ((AutoPartHub.CellLabel?.Invoke() ?? "") + " " + p.Location).Trim() : "";

    public bool HasPartCell => PartCellText.Length > 0;

    /// <summary>Рейтинг по номеру запроса (<see cref="NurMarketKassa.Core.Application.PartNumbers.Norm"/>): 0 — номер совпал целиком (артикул, каталожный, OEM, кросс), 1 — начало, 2 — внутри, 3 — нет.</summary>
    public int PartRank(string partQuery)
    {
        if (partQuery.Length == 0)
            return NurMarketKassa.Core.Application.PartNumbers.NoMatch;
        var article = NurMarketKassa.Core.Application.PartNumbers.Norm(Article);
        var info = Part;
        return NurMarketKassa.Core.Application.PartNumbers.Rank(partQuery, info is null ? new[] { article } : info.Numbers().Append(article));
    }

    /// <summary>Цена числом — для сортировки колонки «Цена» (по строке «1800.00» шло раньше «200.00»).</summary>
    public double PriceValue
    {
        get
        {
            var m = System.Text.RegularExpressions.Regex.Match(PriceLine ?? "", @"-?\d[\d\s ]*(?:[.,]\d+)?");
            return m.Success && double.TryParse(m.Value.Replace(" ", "").Replace(" ", "").Replace(',', '.'),
                System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
        }
    }

    public string Id { get; }
    public string Title { get; }
    public string PriceLine { get; }

    // 2026-10-29 (аудит поиска): ключ для единого поиска (SearchMatch) — название, штрихкод, код, артикул, категория, бренд в нормальном виде.
    // Считается один раз и пересчитывается, только если одно из полей заменили (проверка по ссылкам строк) — на 15 000 товаров поиск <100 мс.
    private string? _searchKey;
    private string? _skBarcode, _skArticle, _skCode, _skCategory, _skBrand, _skAlternate;
    private int? _skPlu;

    public string SearchKey
    {
        get
        {
            if (_searchKey is null || !ReferenceEquals(_skBarcode, _barcode) || !ReferenceEquals(_skArticle, Article)
                || !ReferenceEquals(_skCode, ProductCode) || !ReferenceEquals(_skCategory, Category) || !ReferenceEquals(_skBrand, Brand)
                || !ReferenceEquals(_skAlternate, AlternateBarcodesRaw) || _skPlu != Plu)
            {
                _skBarcode = _barcode; _skArticle = Article; _skCode = ProductCode; _skCategory = Category; _skBrand = Brand;
                _skAlternate = AlternateBarcodesRaw; _skPlu = Plu;
                // 2026-11-06 (класс Б, Б-9): в ключ добавлены PLU весового товара и доп. штрихкоды — раньше «12» не находило товар по PLU, а доп. код находился только точным совпадением.
                _searchKey = NurMarketKassa.Core.Application.SearchMatch.Key(Title, Id, _barcode, Article, ProductCode, Category, Brand,
                    Plu is > 0 ? Plu.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : null, AlternateBarcodesRaw);
            }
            return _searchKey;
        }
    }

    /// <summary>2026-10-22 (модалки, пакет 1, живой аудит): экранный диктор читал у плитки каталога имя класса
    /// «CatalogProductTileVm» (элемент списка без своего имени) — теперь название товара.</summary>
    public override string ToString() => Title;

    /// <summary>2026-10-06, редизайн программы владельца: цена в таблице склада — с разрядами, как закупка рядом
    /// («1 800,00 сом», было «1800.00 сом»). Только для показа; везде, где цену считают, — прежний <see cref="PriceLine"/>.</summary>
    public string PriceLineDisplay
    {
        get
        {
            var m = System.Text.RegularExpressions.Regex.Match(PriceLine ?? "", @"^\s*(-?\d[\d\s ]*(?:[.,]\d+)?)\s*(.*)$");
            if (!m.Success || !decimal.TryParse(m.Groups[1].Value.Replace(" ", "").Replace(" ", "").Replace(',', '.'),
                    System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value))
                return PriceLine ?? "";
            var suffix = m.Groups[2].Value.Trim();
            return value.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("ru-RU")) + (suffix.Length > 0 ? " " + suffix : "");
        }
    }

    public bool MustWeigh
    {
        get => _mustWeigh;
        set
        {
            if (_mustWeigh == value)
                return;
            _mustWeigh = value;
            OnPropertyChanged(nameof(MustWeigh));
            NotifyTypeBadgeChanged();
        }
    }

    /// <summary>Remote catalog image URL (API). 2026-11-06 (Б-1, И-3): setter — лента изменений без ключа картинки не должна стирать фото из базы (CatalogFeedSync.KeepLocalForAbsentFields).</summary>
    public string? ImageUrl { get; set; }

    /// <summary>
    /// Local file path or embedded asset name for UI binding (via <c>AssetPathToBitmapConverter</c>).
    /// </summary>
    public string? ProductImagePath
    {
        get => _productImagePath;
        set
        {
            if (_productImagePath == value)
                return;
            _productImagePath = value;
            OnPropertyChanged(nameof(ProductImagePath));
        }
    }

    public string? StatusDisplay { get => _statusDisplay; set => _statusDisplay = NurMarketKassa.Core.Application.StringPool.Shared.Intern(value); }
    public string? HotkeyGroupName { get => _hotkeyGroupName; set => _hotkeyGroupName = NurMarketKassa.Core.Application.StringPool.Shared.Intern(value); }
    public DateTime CreatedAt { get; set; }
    public string? ClientName { get; set; }
    public string? Status { get => _status; set => _status = NurMarketKassa.Core.Application.StringPool.Shared.Intern(value); }
    public string? HotkeyGroup { get => _hotkeyGroup; set => _hotkeyGroup = NurMarketKassa.Core.Application.StringPool.Shared.Intern(value); }

    public string? Barcode
    {
        get => _barcode;
        set
        {
            if (_barcode == value)
                return;
            _barcode = value;
            OnPropertyChanged(nameof(Barcode));
            OnPropertyChanged(nameof(BarcodeDisplay)); // 2026-11-06: колонка «Код / штрихкод» склада
        }
    }

    public string? StockInfo
    {
        get => _stockInfo;
        set
        {
            _stockInfo = value;
            OnPropertyChanged(nameof(StockInfo));
        }
    }

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite == value)
                return;
            _isFavorite = value;
            System.Threading.Interlocked.Increment(ref s_filterStateStamp); // 2026-12-24 (аудит №9, О-1)
            OnPropertyChanged(nameof(IsFavorite));
        }
    }

    public bool IsUnitInvalid
    {
        get => _isUnitInvalid;
        set
        {
            if (_isUnitInvalid == value)
                return;
            _isUnitInvalid = value;
            OnPropertyChanged(nameof(IsUnitInvalid));
        }
    }

    public double Quantity
    {
        get => _quantity;
        set
        {
            if (Math.Abs(_quantity - value) < double.Epsilon)
                return;
            _quantity = value;
            System.Threading.Interlocked.Increment(ref s_filterStateStamp); // 2026-12-24 (аудит №9, О-1)
            OnPropertyChanged(nameof(Quantity));
            OnPropertyChanged(nameof(StockForeground));
            OnPropertyChanged(nameof(IsNegativeStock));
            OnPropertyChanged(nameof(StockWithUnitText));
            var low = IsLow(value, _minQuantity);
            if (_isLowStock != low)
            {
                _isLowStock = low;
                OnPropertyChanged(nameof(IsLowStock));
            }
        }
    }

    /// <summary>2026-11-22 (владелец: «в кассе минус товары — показывать по-особенному»): остаток ниже нуля (продажа без остатка, SellWithoutStock). Только для подписи и цвета —
    /// расчёты доступного количества, резервы и фильтр «в наличии» читают Quantity как раньше.</summary>
    // 2026-12-22 (приёмка Fable В-1): у товара «поштучно из упаковки» хвост округления сервера меньше полштуки (−0,002 пачки) — не минус: плитка не красится, в списки «в минусе» не попадает.
    public bool IsNegativeStock => PackStockText.Applies(PieceOption) ? PackStockText.IsMinus(_quantity, PieceOption!.QuantityInPackage) : _quantity < -0.0005;

    private static long s_filterStateStamp;

    /// <summary>2026-12-24 (аудит кассы №9, О-1): счётчик изменений полей плиток, от которых зависит отбор каталога (остаток, избранное). Фоновый отбор запоминает его
    /// до расчёта; изменился за время расчёта (лента остатков правила плитки на UI-потоке) — готовый результат мог взять наполовину старое состояние и не показывается.</summary>
    public static long FilterStateStamp => System.Threading.Interlocked.Read(ref s_filterStateStamp);

    public bool IsLowStock
    {
        get => _isLowStock;
        set
        {
            if (_isLowStock == value)
                return;
            _isLowStock = value;
            OnPropertyChanged(nameof(IsLowStock));
        }
    }

    /// <summary>2026-12-03 (живая проверка 1.18.2: «Склад» 229, колокольчик 228): «Заканчивается» — одно правило для «Склада», аналитики склада и колокольчика:
    /// остаток есть, но не выше минимума карточки (2026-12-05, как на сервере); услуги остатка не имеют и в счёт не идут, архивных в каталоге кассы нет.</summary>
    public bool IsRunningLow => !IsService && _quantity > 0 && IsLow(_quantity, _minQuantity);

    public double PurchasePrice { get; set; }

    private double? _minQuantity;

    /// <summary>2026-11-06 (В12, Б-8): «Минимальный остаток» из карточки (minimum_quantity). null или 0 — не задан, «ниже минимума» не бывает (<see cref="IsLow"/>).</summary>
    public double? MinQuantity
    {
        get => _minQuantity;
        set
        {
            if (_minQuantity == value)
                return;
            _minQuantity = value;
            OnPropertyChanged(nameof(MinQuantity));
            OnPropertyChanged(nameof(StockForeground));
            var low = IsLow(_quantity, value);
            if (_isLowStock != low)
            {
                _isLowStock = low;
                OnPropertyChanged(nameof(IsLowStock));
            }
        }
    }

    /// <summary>Остаток вместе с единицей измерения: «93 шт», «12,5 кг». Отдельная колонка
    /// «Ед. изм.» из таблицы склада убрана — она повторяла одно и то же слово во всех строках и
    /// занимала место, из-за которого заголовки соседних колонок обрезались.</summary>
    public string StockWithUnitText =>
        // 2026-12-21: «поштучно из упаковки» — остаток в упаковках: «5 уп. + 3 шт», а не «5.75 шт» (только показ, Quantity не меняется).
        PackStockText.TryFormat(Quantity, PieceOption) ??
        // 2026-11-22: товар в минусе — «−3 шт» с настоящим знаком минус (U+2212); колонка «Остаток» склада красится классом minus (WarehouseWindow.axaml).
        ((IsNegativeStock ? "−" + (-Quantity).ToString("0.###") : Quantity.ToString("0.###")) + (string.IsNullOrWhiteSpace(Unit) ? "" : " " + Unit));

    /// <summary>Сколько денег лежит на полке этим товаром: закупочная цена × остаток. Показывается
    /// в таблице склада под ценой закупки — по образцу «Остатков товаров», где рядом стоят
    /// себестоимость единицы и общая.</summary>
    public string StockCostText => PurchasePrice > 0 ? (PurchasePrice * Quantity).ToString("N2") : "—";

    /// <summary>Остальные поля карточки товара из NurCRM, которых не было в "лёгкой" версии
    /// этой модели — нужны, чтобы форма редактирования товара (ProductEditDialog) могла
    /// показать и сохранить их, а не молча стирать при каждом сохранении (баг: раньше эти
    /// поля никогда не копировались из карточки в форму, и Save отправлял их пустыми).</summary>
    public double MarkupPercent { get; set; }
    public string? Description { get; set; }
    public double WholesalePrice { get; set; }
    /// <summary>2026-11-01 (владелец «10 из 10», is_weight): признак товара is_weight с сервера. Он, а не единица «кг» (MustWeigh), определяет, что сервер округляет сумму строки вниз.
    /// null — неизвестно (старая запись базы), тогда прежняя эвристика (см. CartDisplayHelper.LineIsWeightProduct).</summary>
    public bool? ServerIsWeight { get; set; }
    /// <summary>2026-11-21 (ответ Умара 21.11, п. B): has_variants из products/list/ и products/changes (только активные варианты); null — сервер поля не дал. Только в памяти (колонки в базе кассы нет).
    /// Фоновый обход вариантов («Одежда») спрашивает products/&lt;id&gt;/variants/ только у товаров, где это не false (см. ProductVariantCache.NoteServerFlag).</summary>
    public bool? ServerHasVariants { get; set; }
    /// <summary>2026-11-21: variants_count (число активных вариантов) с сервера; null — не дал.</summary>
    public int? ServerVariantsCount { get; set; }
    public double DiscountPercent { get; set; }
    /// <summary>Есть ли скидка на товар — для колонки "Скидка" в Складе: плашка "-N%" вместо "0%".</summary>
    public bool HasDiscount => DiscountPercent > 0.0001;
    public string? Country { get => _country; set => _country = NurMarketKassa.Core.Application.StringPool.Shared.Intern(value); }
    public double? WeightKg { get; set; }

    /// <summary>Доп. штрихкоды товара (поле "alternate_barcodes"), объединённые переносами
    /// строк — как их ожидает многострочное поле ввода в форме редактирования.</summary>
    public string? AlternateBarcodesRaw { get; set; }

    /// <summary>Доп. штрихкоды с названием варианта и количеством в упаковке — новый формат
    /// поля "alternate_barcodes" на сайте (2026-09-21, объекты вместо голых строк). Null/пусто,
    /// если у товара нет доп. штрихкодов или все они в старом (строковом) формате.</summary>
    public List<AlternateBarcodeVariant>? AlternateBarcodeVariants { get; set; }

    /// <summary>Короткий PLU-код товара (поле "plu" в NurCRM) — им, а не полным штрих-кодом,
    /// весы обычно кодируют товар в весовом штрих-коде (см. WeightBarcodeParser).</summary>
    public int? Plu
    {
        get => _plu;
        set
        {
            if (_plu == value)
                return;
            _plu = value;
            // 2026-11-28 (модуль «PLU весовых товаров в каталоге»): бейдж PLU на плитке обновляется, если номер поменяли после показа (синхронизация, правка в Складе).
            OnPropertyChanged(nameof(Plu));
            OnPropertyChanged(nameof(PluBadgeText));
            OnPropertyChanged(nameof(HasPluBadge));
        }
    }

    private int? _plu;

    /// <summary>2026-11-28: подпись бейджа «PLU 12» у весового товара с PLU; у остальных пусто. Показывает её только включённый модуль «PLU весовых товаров в каталоге» (PluBadge).</summary>
    public string PluBadgeText => NurMarketKassa.Core.Application.PluCatalogRules.BadgeText(this);

    public bool HasPluBadge => PluBadgeText.Length > 0;

    /// <summary>Артикул товара (поле "article" в NurCRM) — редактируемое поле карточки товара,
    /// используется для печати ценников/этикеток и поиска.</summary>
    public string? Article { get; set; }

    /// <summary>2026-09-21, живой баг владельца ("весовые не находит когда артикул есть"):
    /// «Код товара» (поле "code" в NurCRM) — ОТДЕЛЬНОЕ от Article поле на сайте (карточка
    /// товара показывает оба, разными значениями). Раньше Article заполнялся как
    /// "article" ?? "code" — если у товара было заполнено И то, И другое (как обычно и
    /// бывает), реальный "code" просто терялся и нигде не сохранялся. Весы в раскладке
    /// "по коду" (ScaleBarcodeLayout=code) кодируют именно этот код — без отдельного поля
    /// найти товар по такому штрих-коду было невозможно, если у товара также был Артикул
    /// (см. LocalCartService.FindByEmbeddedCode, которая теперь проверяет оба поля).</summary>
    public string? ProductCode { get; set; }

    /// <summary>2026-11-06 (жалоба клиента «Код / штрихкод не показывает»): верхняя строка колонки «Код / штрихкод» в Складе — артикул, нет его — код товара, нет и его — PLU.</summary>
    public string CodeDisplay =>
        !string.IsNullOrWhiteSpace(Article) ? Article!.Trim()
        : !string.IsNullOrWhiteSpace(ProductCode) ? ProductCode!.Trim()
        : Plu is > 0 ? Plu.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";

    /// <summary>Нижняя строка колонки — штрихкод; нет основного — первый дополнительный.</summary>
    public string BarcodeDisplay
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Barcode))
                return Barcode!.Trim();
            var alt = AlternateBarcodesRaw?.Split(new[] { '\n', '\r', ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return alt is { Length: > 0 } ? alt[0] : "";
        }
    }

    /// <summary>2026-11-21 (просьба владельца «сначала товары без штрихкода — хлеб и т. д.»): у товара нет заводского штрихкода. Признаки (только существующие поля):
    /// основной штрихкод пуст; либо он — «запасной» код: ProductCatalogMapper при пустом barcode кладёт в него sku/article/code (у таких товаров Barcode == Article / ProductCode,
    /// например «0160»), и это не штрихкод из 8–14 цифр. Доп. штрихкоды (скан упаковки) считаются штрихкодом — такой товар «со штрихкодом». Весовой товар с PLU без кода попадает сюда сам.</summary>
    public bool HasNoFactoryBarcode => NoFactoryBarcodeMarks.IsMarked(Id) || LooksWithoutFactoryBarcode;

    /// <summary>2026-11-21: «без заводского штрихкода» по самому коду (пустой / запасной). Явная отметка владельца (<see cref="NoFactoryBarcodeMarks"/>) учитывается в <see cref="HasNoFactoryBarcode"/>.</summary>
    public bool LooksWithoutFactoryBarcode
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(AlternateBarcodesRaw))
                return false;
            var code = _barcode?.Trim();
            if (string.IsNullOrEmpty(code))
                return true;
            if (code.Length is >= 8 and <= 14 && code.All(char.IsAsciiDigit))
                return false; // EAN-8 / UPC-A / EAN-13 / ITF-14 — настоящий штрихкод, даже если совпал с артикулом
            return string.Equals(code, Article?.Trim(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(code, ProductCode?.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Коды (артикул, код, PLU, доп. штрихкоды) дописаны после показа строки — обновить колонку.</summary>
    public void RaiseCodesChanged()
    {
        OnPropertyChanged(nameof(CodeDisplay));
        OnPropertyChanged(nameof(BarcodeDisplay));
    }

    /// <summary>Поштучная продажа из упаковки — первая запись поля "packages", если она есть.</summary>
    public ProductPackageOption? PieceOption { get; set; }

    public bool HasPieceOption => PieceOption != null;

    /// <summary>Показывать ли плашку типа товара.
    ///
    /// Обычный штучный товар плашки не получает: она стояла на каждой второй карточке и
    /// перестала что-либо различать — цвет, который есть у всех, не несёт информации, только
    /// шумит. Плашка остаётся там, где тип МЕНЯЕТ ПОВЕДЕНИЕ кассы: весовой (спросит вес),
    /// комплект (разложится на составляющие), поштучный из пачки (спросит, целая или штука).</summary>
    public bool ShowTypeBadge => IsWeighted || IsBundle || HasPieceOption || IsService;

    /// <summary>Комплект/набор из нескольких разных товаров (поле "kind"="bundle" в NurCRM).</summary>
    public bool IsBundle { get; set; }

    /// <summary>Вид товара сайта: product / service / bundle.</summary>
    public string? Kind { get => _kind; set => _kind = NurMarketKassa.Core.Application.StringPool.Shared.Intern(value); }

    /// <summary>Услуга: у неё нет остатка, и касса не проверяет его при продаже (2026-09-24,
    /// «в услуге требует количество» — «Тест услуги» с нулевым остатком не пробивалась).</summary>
    public bool IsService => string.Equals(Kind, "service", StringComparison.OrdinalIgnoreCase);

    /// <summary>Состав комплекта (только когда IsBundle) — какие товары и в каком количестве
    /// входят в набор. Для товаров, синхронизированных с сервера, сервер сам списывает остатки
    /// компонентов при продаже комплекта — этот список здесь только для отображения/редактирования
    /// карточки. Для локально (офлайн) созданных комплектов это единственный источник состава.</summary>
    public List<BundleComponent>? BundleItems { get; set; }

    public string? Unit
    {
        get => _unit;
        set
        {
            if (_unit == value)
                return;
            _unit = NurMarketKassa.Core.Application.StringPool.Shared.Intern(value);
            OnPropertyChanged(nameof(Unit));
            NotifyTypeBadgeChanged();
        }
    }

    /// <summary>Весовой товар (кг) или явно помечен как MustWeigh.</summary>
    public bool IsWeighted
    {
        get
        {
            if (_mustWeigh)
                return true;
            var unit = (_unit ?? string.Empty).Trim().ToLowerInvariant();
            return unit is "кг" or "kg";
        }
    }

    /// <summary>
    /// Hex-цвет остатка: красный при Quantity &lt; 10, иначе серый.
    /// Hosts bind via HexToBrushConverter → SolidColorBrush.
    /// </summary>
    public string StockForeground =>
        IsLow(Quantity, _minQuantity) ? "#DC2626" : "#64748B"; // 2026-11-06 (Б-8): с учётом «Минимального остатка» карточки

    /// <summary>Hex-фон плашки типа товара. 2026-09-08: у "Комплект" свой цвет (фиолетовый),
    /// чтобы отличаться и от весового (зелёный), и от штучного (оранжевый) — см.
    /// TypeBadgeTextConverter в UI-проекте, который аналогично учитывает IsBundle/HasPieceOption
    /// (этот текстовый вариант TypeBadgeText не переведён и реально нигде не используется —
    /// TypeBadgeTextConverter вычисляет локализованный текст напрямую по флагам модели).</summary>
    /// <summary>Фон плашки типа товара — БЛЕДНЫЙ тон, а не заливка во всю силу цвета.
    /// 2026-09-22: раньше здесь стояли #7C3AED / #16A34A / #F59E0B, и плашка шла полосой во
    /// всю ширину плитки. На экране, где таких плиток два десятка, получалась пёстрая мозаика,
    /// в которой кричащие полосы перебивали и название, и цену — то есть ровно то, на что
    /// кассир смотрит. В кассовых программах тип товара помечают маленьким спокойным чипом:
    /// заметно, когда ищешь глазами, и не мешает, когда не ищешь.</summary>
    public string TypeBadgeBackground =>
        IsBundle ? "#EDE9FE" : IsWeighted ? "#DCFCE7" : "#FEF3C7";

    /// <summary>Текст плашки — насыщенный тон того же цвета, что и фон. Тёмным по бледному
    /// контраст выше, чем белым по насыщенному, и читается спокойнее.</summary>
    public string TypeBadgeForeground =>
        IsBundle ? "#5B21B6" : IsWeighted ? "#15803D" : "#92400E";

    public string TypeBadgeText =>
        IsBundle ? "📦 Комплект" : IsWeighted ? "⚖️ Весовой" : HasPieceOption ? "📦 Штучный + Поштучно" : "📦 Штучный";

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Re-raises ProductImagePath changed with no actual value change — lets a
    /// catalog-wide "show photos" setting toggle already-rendered tiles without a full reload.</summary>
    public void RefreshPhotoVisibility() => OnPropertyChanged(nameof(ProductImagePath));

    private void NotifyTypeBadgeChanged()
    {
        OnPropertyChanged(nameof(IsWeighted));
        OnPropertyChanged(nameof(TypeBadgeBackground));
        OnPropertyChanged(nameof(TypeBadgeText));
        OnPropertyChanged(nameof(PluBadgeText)); // 2026-11-28: весовой / нет — меняется и бейдж PLU
        OnPropertyChanged(nameof(HasPluBadge));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
