using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-04 (1.18.2, задача 5 «массовые действия над товарами склада»): одно окно на четыре действия над отмеченными товарами — сменить категорию, изменить цену
/// (с предпросмотром «было → станет»), отправить в архив (только если сервер умеет, всегда с подтверждением) и выгрузить в Excel (отмеченные, категорию или все).
/// Выполняет <see cref="ProductBulk"/>; во время выполнения «Остановить» прерывает на следующем товаре. Окно собрано в коде и на Android-оболочке работает слоем.</summary>
public sealed class ProductBulkWindow : Window
{
    public enum Mode { Category, Price, Archive, Export }

    private const string AllKey = "\u0001all";
    private const string PickedKey = "\u0001picked";

    private readonly Mode _mode;
    private readonly IReadOnlyList<CatalogProductTileVm> _picked;
    private readonly ICatalogApiService? _api;
    private readonly bool _showPurchase = WarehouseWindow.RevisionShowPurchase;
    private readonly StackPanel _body = new() { Spacing = 10 };
    private readonly TextBlock _error;
    private readonly TextBlock _hint = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _apply;
    private readonly Button _close;
    private readonly string _applyText;
    private CancellationTokenSource? _running;

    // категория (и выгрузка)
    private TextBox? _categorySearch;
    private readonly WrapPanel _categories = new() { Orientation = Orientation.Horizontal };
    private List<(string Key, string Name, int Count)> _known = [];
    private string? _category;
    private bool _createCategory;

    // цена
    private readonly List<(RadioButton Radio, ProductBulk.PriceMode Mode)> _priceModes = [];
    private readonly List<(RadioButton Radio, double Step)> _steps = [];
    private RadioButton? _raise;
    private RadioButton? _lower;
    private TextBox? _value;
    private Control? _directionRow;
    private Control? _stepRow;
    private CheckBox? _belowAllowed;
    private readonly StackPanel _preview = new() { Spacing = 4 };
    private List<ProductBulk.PriceRow> _rows = [];

    private bool? _archiveSupported;

    /// <summary>Id изменённых (отправленных в архив) товаров — склад снимает с них галочки.</summary>
    public IReadOnlyList<string> DoneIds { get; private set; } = [];

    /// <summary>Текущая операция окна — проверки ждут её.</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    public Func<string, Task<bool>>? ConfirmOverride { get; set; }
    public Func<Task<bool>>? ArchiveSupportedOverride { get; set; }
    public Func<string, Task<string?>>? PickPathOverride { get; set; }

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public static string ActionsText => T("Действия ▾", "Аракеттер ▾", "Actions ▾", "İşlemler ▾", "Amallar ▾");
    public static string CategoryText => T("Сменить категорию…", "Категорияны алмаштыруу…", "Change category…", "Kategoriyi değiştir…", "Kategoriyani almashtirish…");
    public static string PriceText => T("Изменить цену…", "Бааны өзгөртүү…", "Change price…", "Fiyatı değiştir…", "Narxni o'zgartirish…");
    public static string ArchiveText => T("В архив…", "Архивге…", "Archive…", "Arşive…", "Arxivga…");
    public static string ExportText => T("Выгрузить в Excel…", "Excel'ге жүктөө…", "Export to Excel…", "Excel'e aktar…", "Excel'ga yuklash…");

    public ProductBulkWindow(Mode mode, IReadOnlyList<CatalogProductTileVm> picked, string? presetCategory = null, ICatalogApiService? api = null)
    {
        _mode = mode;
        _picked = picked;
        _api = api ?? App.AppHost?.Services.GetService<ICatalogApiService>();
        Title = mode switch
        {
            Mode.Category => T("Категория для отмеченных товаров", "Тандалган товарлардын категориясы", "Category for the selected products", "Seçili ürünlerin kategorisi", "Tanlangan mahsulotlar kategoriyasi"),
            Mode.Price => T("Цена отмеченных товаров", "Тандалган товарлардын баасы", "Price of the selected products", "Seçili ürünlerin fiyatı", "Tanlangan mahsulotlar narxi"),
            Mode.Archive => T("Отмеченные товары — в архив", "Тандалган товарлар — архивге", "Archive the selected products", "Seçili ürünleri arşivle", "Tanlangan mahsulotlar — arxivga"),
            _ => T("Выгрузка товаров в Excel", "Товарларды Excel'ге жүктөө", "Export products to Excel", "Ürünleri Excel'e aktar", "Mahsulotlarni Excel'ga yuklash"),
        };
        SectionCards.AsModal(this, 760);
        _applyText = mode switch
        {
            Mode.Category => T("Сменить категорию", "Категорияны алмаштыруу", "Change category", "Kategoriyi değiştir", "Kategoriyani almashtirish"),
            Mode.Price => T("Изменить цены", "Бааларды өзгөртүү", "Change prices", "Fiyatları değiştir", "Narxlarni o'zgartirish"),
            Mode.Archive => T("Отправить в архив", "Архивге жиберүү", "Send to archive", "Arşive gönder", "Arxivga yuborish"),
            _ => T("Сохранить в Excel…", "Excel'ге сактоо…", "Save to Excel…", "Excel'e kaydet…", "Excel'ga saqlash…"),
        };
        _error = SectionCards.ErrorText(this);
        _hint.Bind(TextBlock.ForegroundProperty, _hint.GetResourceObservable("BrushTextSoft"));
        _apply = mode == Mode.Archive ? SectionCards.Danger(_applyText) : SectionCards.Primary(_applyText);
        _apply.Name = "BulkApplyButton";
        _apply.Click += (_, _) => Pending = ApplyAsync();
        _close = SectionCards.Cancel(T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"));
        _close.Name = "BulkCloseButton";
        _close.Click += (_, _) =>
        {
            if (_running is { } run)
                run.Cancel();
            else
                Close();
        };
        Closing += (_, e) =>
        {
            if (_running is not { } run)
                return;
            run.Cancel();
            if (!e.IsProgrammatic && e.CloseReason == WindowCloseReason.WindowClosing)
                e.Cancel = true; // сначала дождаться остановки — итог покажется в окне
        };

        switch (mode)
        {
            case Mode.Category:
            case Mode.Export:
                BuildCategoryPicker(presetCategory);
                break;
            case Mode.Price:
                BuildPrice();
                break;
            default:
                BuildArchive();
                break;
        }
        _body.Children.Add(_error);

        var subtitle = mode == Mode.Export ? null : T($"Отмечено товаров: {picked.Count}", $"Тандалган товар: {picked.Count}", $"Products selected: {picked.Count}", $"Seçili ürün: {picked.Count}", $"Tanlangan mahsulot: {picked.Count}");
        Content = SectionCards.Shell(Title!, subtitle, _body, SectionCards.Buttons(_close, _apply), _hint);
        Recount();
        if (mode == Mode.Category)
            Opened += (_, _) => _ = LoadServerCategoriesAsync();
        if (mode == Mode.Archive)
            Opened += (_, _) => Pending = CheckArchiveAsync();
    }

    private static TextBlock Label(string text, bool soft = false)
    {
        var t = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, FontWeight = soft ? FontWeight.Normal : FontWeight.SemiBold };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(soft ? "BrushTextSoft" : "BrushText"));
        return t;
    }

    private static RadioButton Segment(string group, string text, bool isChecked = false)
    {
        var radio = new RadioButton { GroupName = group, Content = text, IsChecked = isChecked, Margin = new Thickness(0, 0, 8, 8), MinHeight = 44 };
        radio.Classes.Add("modal-seg");
        return radio;
    }

    // ---------- категория ----------

    private void BuildCategoryPicker(string? preset)
    {
        var export = _mode == Mode.Export;
        _known = ProductBulk.Categories(export ? CatalogCacheService.Products.ToList() : CatalogCacheService.Products.ToList().Where(p => !string.IsNullOrWhiteSpace(p.Category))).ToList();
        _category = export ? preset ?? (_picked.Count > 0 ? PickedKey : AllKey) : preset;
        _categorySearch = SectionCards.Field(new TextBox
        {
            Name = "BulkCategoryBox",
            Watermark = export
                ? T("Найти категорию", "Категорияны табуу", "Find a category", "Kategori bul", "Kategoriyani topish")
                : T("Найти категорию или вписать новую", "Категорияны табуу же жаңысын жазуу", "Find a category or type a new one", "Kategori bul veya yenisini yaz", "Kategoriyani topish yoki yangisini yozish"),
        });
        _categorySearch.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
                RenderCategories();
        };
        _body.Children.Add(Label(export ? T("Что выгрузить", "Эмне жүктөлсүн", "What to export", "Ne aktarılsın", "Nima yuklansin")
            : T("Новая категория", "Жаңы категория", "New category", "Yeni kategori", "Yangi kategoriya")));
        _body.Children.Add(_categorySearch);
        _body.Children.Add(new ScrollViewer { MaxHeight = 280, Content = _categories });
        RenderCategories();
    }

    private async Task LoadServerCategoriesAsync()
    {
        if (_api is null || OfflineModeHelper.SellLocally)
            return;
        try
        {
            var names = await _api.GetCategoryNamesAsync().ConfigureAwait(true);
            foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n)))
                if (!_known.Any(c => string.Equals(c.Key, name.Trim(), StringComparison.CurrentCultureIgnoreCase)))
                    _known.Add((name.Trim(), name.Trim(), 0));
            _known = _known.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            RenderCategories();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Склад, массово: список категорий не получен ({ex.Message}).", "WARNING");
        }
    }

    private void RenderCategories()
    {
        _categories.Children.Clear();
        var export = _mode == Mode.Export;
        var query = (_categorySearch?.Text ?? "").Trim();
        var items = new List<(string Key, string Text, bool Create)>();
        if (export && query.Length == 0)
        {
            if (_picked.Count > 0)
                items.Add((PickedKey, T($"Отмеченные ({_picked.Count})", $"Тандалгандар ({_picked.Count})", $"Selected ({_picked.Count})", $"Seçililer ({_picked.Count})", $"Tanlanganlar ({_picked.Count})"), false));
            var all = CatalogCacheService.Products.Count;
            items.Add((AllKey, T($"Все товары ({all})", $"Бардык товарлар ({all})", $"All products ({all})", $"Tüm ürünler ({all})", $"Barcha mahsulotlar ({all})"), false));
        }
        if (!export && query.Length == 0) // 2026-12-04 (живая проверка): снять категорию тоже нужно
            items.Add((ProductBulk.ClearCategory, ProductBulk.NoCategoryText, false));
        var matches = _known.Where(c => query.Length == 0 || c.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).Take(80).ToList();
        items.AddRange(matches.Select(c => (c.Key, c.Count > 0 ? $"{c.Name} ({c.Count})" : c.Name, false)));
        var isNew = !export && query.Length > 0 && !_known.Any(c => string.Equals(c.Name, query, StringComparison.CurrentCultureIgnoreCase));
        if (isNew)
            items.Add((query, T($"+ Создать «{query}»", $"+ «{query}» түзүү", $"+ Create “{query}”", $"+ «{query}» oluştur", $"+ «{query}» yaratish"), true));

        if (_createCategory && (!isNew || !string.Equals(_category, query, StringComparison.Ordinal)))
        {
            _category = null; // вписанное название изменили — прежний выбор «создать» недействителен
            _createCategory = false;
        }

        foreach (var (key, text, create) in items)
        {
            var radio = new RadioButton
            {
                GroupName = "bulk-category",
                Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 },
                IsChecked = _category is not null && string.Equals(_category, key, StringComparison.CurrentCultureIgnoreCase) && create == _createCategory,
                Margin = new Thickness(0, 0, 8, 8), MinHeight = 44, Tag = key,
            };
            radio.Classes.Add("modal-seg");
            Avalonia.Automation.AutomationProperties.SetName(radio, text);
            radio.IsCheckedChanged += (_, _) =>
            {
                if (radio.IsChecked != true)
                    return;
                _category = key;
                _createCategory = create;
                Recount();
            };
            _categories.Children.Add(radio);
        }
        if (items.Count == 0)
            _categories.Children.Add(Label(T("Категории не найдены.", "Категория табылган жок.", "No categories found.", "Kategori bulunamadı.", "Kategoriya topilmadi."), soft: true));
        Recount();
    }

    private IReadOnlyList<CatalogProductTileVm> ExportProducts() => _category switch
    {
        PickedKey => _picked,
        AllKey => CatalogCacheService.Products.ToList(),
        { } key => CatalogCacheService.Products.ToList().Where(p => string.Equals(p.Category?.Trim() ?? "", key, StringComparison.CurrentCultureIgnoreCase)).ToList(),
        _ => [],
    };

    // ---------- цена ----------

    private void BuildPrice()
    {
        var modes = new WrapPanel { Orientation = Orientation.Horizontal };
        void AddMode(ProductBulk.PriceMode mode, string text)
        {
            var radio = Segment("bulk-price-mode", text, _priceModes.Count == 0);
            radio.Tag = mode;
            radio.IsCheckedChanged += (_, _) => RenderPreview();
            _priceModes.Add((radio, mode));
            modes.Children.Add(radio);
        }
        AddMode(ProductBulk.PriceMode.Percent, T("На процент", "Пайызга", "By percent", "Yüzdeyle", "Foizga"));
        AddMode(ProductBulk.PriceMode.Amount, T("На сумму", "Суммага", "By amount", "Tutarla", "Summaga"));
        if (_showPurchase)
            AddMode(ProductBulk.PriceMode.Markup, T("Наценка от закупки", "Сатып алуу баасына үстөк", "Markup over cost", "Alışa kâr payı", "Xarid narxiga ustama"));
        AddMode(ProductBulk.PriceMode.Same, T("Одна цена всем", "Баарына бир баа", "Same price for all", "Hepsine tek fiyat", "Barchasiga bitta narx"));

        var direction = new WrapPanel { Orientation = Orientation.Horizontal };
        _raise = Segment("bulk-price-direction", T("Поднять", "Көтөрүү", "Raise", "Artır", "Oshirish"), true);
        _lower = Segment("bulk-price-direction", T("Снизить", "Түшүрүү", "Lower", "Düşür", "Tushirish"));
        _raise.IsCheckedChanged += (_, _) => RenderPreview();
        direction.Children.Add(_raise);
        direction.Children.Add(_lower);
        _directionRow = direction;

        _value = SectionCards.Field(new TextBox { Name = "BulkPriceBox", Width = 220, MaxLength = 12, HorizontalAlignment = HorizontalAlignment.Left, Watermark = T("Число", "Сан", "Number", "Sayı", "Son") });
        _value.Classes.Add("digits");
        _value.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
                RenderPreview();
        };

        var steps = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (step, text) in new (double, string)[]
                 {
                     (0, T("До копеек", "Тыйынга чейин", "To tyiyn", "Kuruşa kadar", "Tiyingacha")),
                     (1, T("До 1 сома", "1 сомго чейин", "To 1 som", "1 soma", "1 so'mgacha")),
                     (5, T("До 5", "5ке чейин", "To 5", "5'e", "5 gacha")),
                     (10, T("До 10", "10го чейин", "To 10", "10'a", "10 gacha")),
                 })
        {
            var radio = Segment("bulk-price-step", text, step == 1);
            radio.IsCheckedChanged += (_, _) => RenderPreview();
            _steps.Add((radio, step));
            steps.Children.Add(radio);
        }
        _stepRow = new StackPanel { Spacing = 6, Children = { Label(T("Округлить", "Тегеректөө", "Round", "Yuvarla", "Yaxlitlash")), steps } };

        _belowAllowed = new CheckBox { Name = "BulkBelowCheck", MinHeight = 44, IsVisible = false };
        _belowAllowed.IsCheckedChanged += (_, _) => Recount();

        _body.Children.Add(modes);
        _body.Children.Add(_directionRow);
        _body.Children.Add(_value);
        _body.Children.Add(_stepRow);
        _body.Children.Add(new ScrollViewer { MaxHeight = 200, Content = _preview });
        _body.Children.Add(_belowAllowed);
        _body.Children.Add(Label(T("Меняется цена продажи товара. Цены штуки из упаковки, вариантов и уровней цен не меняются.",
            "Товардын сатуу баасы өзгөрөт. Таңгактагы штуканын, варианттардын жана баа деңгээлдеринин баалары өзгөрбөйт.",
            "The product sale price changes. Piece-from-pack, variant and price-level prices stay as they are.",
            "Ürünün satış fiyatı değişir. Paketten adet, varyant ve fiyat seviyesi fiyatları değişmez.",
            "Mahsulotning sotuv narxi o'zgaradi. Qadoqdagi dona, variant va narx darajalari narxi o'zgarmaydi."), soft: true));
        RenderPreview();
    }

    private ProductBulk.PriceMode CurrentMode => _priceModes.FirstOrDefault(m => m.Radio.IsChecked == true).Mode;

    private ProductBulk.PriceRule? Rule()
    {
        var text = (_value?.Text ?? "").Trim().Replace(" ", "").Replace(',', '.');
        if (!double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) || double.IsInfinity(v))
            return null;
        var mode = CurrentMode;
        if (v <= 0 && mode != ProductBulk.PriceMode.Markup)
            return null;
        if (mode is ProductBulk.PriceMode.Percent or ProductBulk.PriceMode.Amount && _lower?.IsChecked == true)
            v = -v;
        return new ProductBulk.PriceRule(mode, v, _steps.FirstOrDefault(s => s.Radio.IsChecked == true).Step);
    }

    private void RenderPreview()
    {
        if (_directionRow is null || _stepRow is null || _value is null)
            return; // переключатели отмечаются раньше, чем окно собрано
        var mode = CurrentMode;
        _directionRow.IsVisible = mode is ProductBulk.PriceMode.Percent or ProductBulk.PriceMode.Amount;
        _stepRow.IsVisible = mode != ProductBulk.PriceMode.Same;
        _preview.Children.Clear();
        var rule = Rule();
        _rows = rule is null ? [] : _picked.Select(p => ProductBulk.Plan(p, rule)).ToList();
        if (rule is null)
            _preview.Children.Add(Label(T("Введите число — здесь появится «было → станет».", "Сан жазыңыз — бул жерде «болгон → болот» көрүнөт.", "Enter a number — “was → will be” appears here.",
                "Bir sayı girin — burada «önce → sonra» görünür.", "Son kiriting — bu yerda «avval → keyin» ko'rinadi."), soft: true));
        foreach (var row in _rows.Take(ProductBulk.MaxProducts))
        {
            var below = _showPurchase && row.BelowPurchase;
            var name = new TextBlock { Text = row.Product.Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            name.Bind(TextBlock.ForegroundProperty, name.GetResourceObservable("BrushText"));
            ToolTip.SetTip(name, row.Product.Title);
            var price = new TextBlock
            {
                Text = row.Skip == ProductBulk.Skip.None
                    ? $"{Money(row.OldPrice)} → {Money(row.NewPrice)}" + (below ? " · " + T("ниже закупки", "сатып алуу баасынан төмөн", "below cost", "alışın altında", "xarid narxidan past") : "")
                    : Money(row.OldPrice) + " · " + ProductBulk.SkipText(row.Skip),
                FontSize = 13, FontWeight = row.Skip == ProductBulk.Skip.None ? FontWeight.SemiBold : FontWeight.Normal,
                TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right, MaxWidth = 360, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            price.Classes.Add("num");
            price.Bind(TextBlock.ForegroundProperty, price.GetResourceObservable(below ? "BrushDangerOnSoft" : row.Skip == ProductBulk.Skip.None ? "BrushText" : "BrushTextSoft"));
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), MinHeight = 28, Margin = new Thickness(0, 0, 8, 0) };
            grid.Children.Add(name);
            Grid.SetColumn(price, 1);
            grid.Children.Add(price);
            _preview.Children.Add(grid);
        }
        var belowCount = _showPurchase ? _rows.Count(r => r.BelowPurchase) : 0;
        _belowAllowed!.IsVisible = belowCount > 0;
        _belowAllowed.Content = new TextBlock
        {
            Text = T($"Ставить и цену ниже закупки ({belowCount})", $"Сатып алуу баасынан төмөн бааны да коюу ({belowCount})", $"Also set prices below cost ({belowCount})",
                $"Alışın altındaki fiyatları da uygula ({belowCount})", $"Xarid narxidan past narxni ham qo'yish ({belowCount})"),
            TextWrapping = TextWrapping.Wrap,
        };
        if (belowCount == 0)
            _belowAllowed.IsChecked = false;
        Recount();
    }

    private static string Money(double v) => v.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU"));

    /// <summary>Строки, которые будут записаны: без права видеть закупку отметки «ниже закупки» нет — как в карточке товара.</summary>
    private List<ProductBulk.PriceRow> Applicable() =>
        _rows.Where(r => r.Skip == ProductBulk.Skip.None && (!_showPurchase || !r.BelowPurchase || _belowAllowed?.IsChecked == true)).ToList();

    // ---------- архив ----------

    private void BuildArchive()
    {
        _body.Children.Add(Label(T("Архивный товар не продаётся и не виден в списках; вернуть его можно из архива товаров. Уходят только товары без остатка — остаток сначала спишите актом. Удаления здесь нет.",
            "Архивдеги товар сатылбайт жана тизмелерде көрүнбөйт; аны товар архивинен кайтарса болот. Калдыгы жок товарлар гана кетет — калдыкты алгач акт менен эсептен чыгарыңыз. Бул жерде өчүрүү жок.",
            "An archived product is not sold and is hidden from lists; you can bring it back from the product archive. Only products with no stock go there — write the stock off first. Nothing is deleted.",
            "Arşivlenen ürün satılmaz ve listelerde görünmez; ürün arşivinden geri alınabilir. Yalnızca stoğu olmayan ürünler gider — stoku önce düşün. Burada silme yoktur.",
            "Arxivdagi mahsulot sotilmaydi va ro'yxatlarda ko'rinmaydi; uni mahsulot arxividan qaytarish mumkin. Faqat qoldig'i yo'q mahsulotlar ketadi — qoldiqni avval hisobdan chiqaring. Bu yerda o'chirish yo'q."), soft: true));
        var list = new StackPanel { Spacing = 4 };
        foreach (var p in _picked.Take(ProductBulk.MaxProducts))
        {
            var name = new TextBlock { Text = p.Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            name.Bind(TextBlock.ForegroundProperty, name.GetResourceObservable("BrushText"));
            ToolTip.SetTip(name, p.Title);
            var stock = new TextBlock { Text = T("Остаток", "Калдык", "Stock", "Stok", "Qoldiq") + ": " + ProductActions.QtyWithUnit(p.Quantity, p.Unit, p.MustWeigh), FontSize = 13, Margin = new Thickness(12, 0, 0, 0) };
            stock.Bind(TextBlock.ForegroundProperty, stock.GetResourceObservable(Math.Abs(p.Quantity) > 0.0005 ? "BrushDangerOnSoft" : "BrushTextSoft"));
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), MinHeight = 28, Margin = new Thickness(0, 0, 8, 0) };
            grid.Children.Add(name);
            Grid.SetColumn(stock, 1);
            grid.Children.Add(stock);
            list.Children.Add(grid);
        }
        _body.Children.Add(new ScrollViewer { MaxHeight = 280, Content = list });
    }

    private async Task CheckArchiveAsync()
    {
        try
        {
            _archiveSupported = ArchiveSupportedOverride is { } test
                ? await test().ConfigureAwait(true)
                : await ServerCapabilities.HasAsync(App.GetRequiredService<NurMarketApiClient>(), "product_archive").ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Склад, массово: признак product_archive не получен ({ex.Message}).", "WARNING");
            _archiveSupported = false;
        }
        if (_archiveSupported == false)
            SectionCards.ShowError(_error, T("Сервер сейчас не поддерживает архив товаров (или нет связи).", "Сервер азыр товар архивин колдобойт (же байланыш жок).",
                "The server doesn't support the product archive right now (or there is no connection).", "Sunucu şu an ürün arşivini desteklemiyor (veya bağlantı yok).",
                "Server hozir mahsulot arxivini qo'llamaydi (yoki aloqa yo'q)."));
        Recount();
    }

    // ---------- общее ----------

    private int ReadyCount() => _mode switch
    {
        Mode.Category => string.IsNullOrWhiteSpace(_category) ? 0 : _picked.Count,
        Mode.Price => Applicable().Count,
        Mode.Archive => _archiveSupported == true ? _picked.Count(p => Math.Abs(p.Quantity) <= 0.0005) : 0,
        _ => ExportProducts().Count,
    };

    private void Recount()
    {
        if (_apply is null || _running is not null || DoneIds.Count > 0)
            return;
        var ready = ReadyCount();
        var tooMany = _mode != Mode.Export && _picked.Count > ProductBulk.MaxProducts;
        _apply.IsEnabled = ready > 0 && !tooMany;
        _hint.Text = tooMany
            ? T($"Не больше {ProductBulk.MaxProducts} товаров за раз — снимите часть галочек.", $"Бир жолу {ProductBulk.MaxProducts} товардан ашпашы керек — белгилердин бир бөлүгүн алыңыз.",
                $"No more than {ProductBulk.MaxProducts} products at a time — untick some.", $"Bir seferde en fazla {ProductBulk.MaxProducts} ürün — bazı işaretleri kaldırın.",
                $"Bir martada {ProductBulk.MaxProducts} tadan ko'p emas — ba'zi belgilarni olib tashlang.")
            : _mode == Mode.Export
                ? T($"В файле будет товаров: {ready}", $"Файлда товар болот: {ready}", $"Products in the file: {ready}", $"Dosyadaki ürün: {ready}", $"Faylda mahsulot: {ready}")
                : _mode == Mode.Category
                    ? ""
                    : T($"Будет изменено: {ready} из {_picked.Count}", $"Өзгөрөт: {_picked.Count} ичинен {ready}", $"Will change: {ready} of {_picked.Count}", $"Değişecek: {ready} / {_picked.Count}", $"O'zgaradi: {_picked.Count} dan {ready}");
    }

    private async Task ApplyAsync()
    {
        if (_running is not null || ReadyCount() == 0)
            return;
        SectionCards.ShowError(_error, null);
        if (_mode == Mode.Export)
        {
            await ExportAsync().ConfigureAwait(true);
            return;
        }
        // Право проверяется и здесь: пока окно открыто, на кассе мог смениться сотрудник.
        if (App.AppHost?.Services.GetService<IPermissionService>() is { } permissions && !permissions.HasPermission(PosPermissions.EditProducts))
        {
            SectionCards.ShowError(_error, WarehouseWindow.NoEditRightText);
            return;
        }
        if (_api is null)
            return;

        var count = ReadyCount();
        var rows = _mode == Mode.Price ? Applicable() : [];
        var category = _category ?? "";
        var create = _createCategory;
        var question = _mode switch
        {
            Mode.Category when category == ProductBulk.ClearCategory => T($"Убрать категорию у товаров: {count}?", $"{count} товардан категория алынсынбы?",
                $"Remove the category from {count} products?", $"{count} üründen kategori kaldırılsın mı?", $"{count} mahsulotdan kategoriya olib tashlansinmi?"),
            Mode.Category => T($"Перенести товаров: {count} — в категорию «{category}»?", $"{count} товар «{category}» категориясына которулсунбу?", $"Move {count} products to the category “{category}”?",
                $"{count} ürün «{category}» kategorisine taşınsın mı?", $"{count} mahsulot «{category}» kategoriyasiga ko'chirilsinmi?"),
            Mode.Price => T($"Изменить цену продажи у товаров: {count}? Новые цены начнут действовать сразу на всех кассах.", $"{count} товардын сатуу баасы өзгөртүлсүнбү? Жаңы баалар бардык кассаларда дароо иштейт.",
                $"Change the sale price of {count} products? New prices apply at once on all tills.", $"{count} ürünün satış fiyatı değiştirilsin mi? Yeni fiyatlar tüm kasalarda hemen geçerli olur.",
                $"{count} mahsulotning sotuv narxi o'zgartirilsinmi? Yangi narxlar barcha kassalarda darhol amal qiladi."),
            _ => T($"Отправить в архив товаров: {count}? Они перестанут продаваться; вернуть можно из архива.", $"{count} товар архивге жиберилсинби? Алар сатылбай калат; архивден кайтарса болот.",
                $"Send {count} products to the archive? They will no longer be sold; you can restore them from the archive.", $"{count} ürün arşive gönderilsin mi? Artık satılmazlar; arşivden geri alınabilir.",
                $"{count} mahsulot arxivga yuborilsinmi? Ular sotilmaydi; arxivdan qaytarish mumkin."),
        };
        var confirmed = ConfirmOverride is not null
            ? await ConfirmOverride(question).ConfigureAwait(true)
            : await PosConfirmDialog.ShowModalAsync(this, _applyText + "?", question, _applyText, T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
                _mode == Mode.Archive ? PosConfirmAccent.Danger : PosConfirmAccent.Primary, enterCancels: true).ConfigureAwait(true);
        if (!confirmed || _running is not null)
            return;

        using var run = new CancellationTokenSource();
        _running = run;
        _body.IsEnabled = false;
        _apply.IsEnabled = false;
        _close.Content = T("Остановить", "Токтотуу", "Stop", "Durdur", "To'xtatish");
        var total = _mode == Mode.Price ? rows.Count : _picked.Count;
        var progress = new Progress<int>(i => _hint.Text = T($"Выполняется: {i} из {total}…", $"Аткарылууда: {total} ичинен {i}…", $"Working: {i} of {total}…", $"İşleniyor: {i} / {total}…", $"Bajarilmoqda: {total} dan {i}…"));
        ProductBulk.Report report;
        try
        {
            var api = _api;
            var actor = PosApp.CurrentUserDisplayName;
            report = await Task.Run(() => _mode switch
            {
                Mode.Category => ProductBulk.SetCategoryAsync(api, _picked, category, create, actor, progress, run.Token),
                Mode.Price => ProductBulk.SetPricesAsync(api, rows, actor, progress, run.Token),
                _ => ProductBulk.ArchiveAsync(api, _picked, actor, progress, run.Token),
            }).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            report = new ProductBulk.Report([], [], T("Остановлено.", "Токтотулду.", "Stopped.", "Durduruldu.", "To'xtatildi."));
        }
        finally
        {
            _running = null;
            _body.IsEnabled = true;
        }
        ShowReport(report);
    }

    private void ShowReport(ProductBulk.Report report)
    {
        DoneIds = report.DoneIds;
        _body.Children.Clear();
        var done = report.DoneIds.Count;
        var head = Label(T($"Готово: {done}. Пропущено: {report.Skipped.Count}.", $"Даяр: {done}. Өткөрүлдү: {report.Skipped.Count}.", $"Done: {done}. Skipped: {report.Skipped.Count}.",
            $"Tamam: {done}. Atlanan: {report.Skipped.Count}.", $"Tayyor: {done}. O'tkazib yuborildi: {report.Skipped.Count}."));
        head.Name = "BulkReportHead";
        head.FontSize = 16;
        _body.Children.Add(head);
        if (report.StoppedWhy is { } why)
        {
            _body.Children.Add(_error);
            SectionCards.ShowError(_error, why);
        }
        if (report.Skipped.Count > 0)
        {
            var list = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 8, 0) };
            foreach (var (title, reason) in report.Skipped)
                list.Children.Add(Label(title + " — " + reason, soft: true));
            _body.Children.Add(new ScrollViewer { MaxHeight = 320, Content = list });
        }
        _hint.Text = "";
        _apply.IsVisible = false;
        _close.Content = T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish");
    }

    private async Task ExportAsync()
    {
        var products = ExportProducts();
        var subtitle = _category switch
        {
            PickedKey => T("Отмеченные товары", "Тандалган товарлар", "Selected products", "Seçili ürünler", "Tanlangan mahsulotlar"),
            AllKey => T("Все товары", "Бардык товарлар", "All products", "Tüm ürünler", "Barcha mahsulotlar"),
            "" => ProductBulk.NoCategoryText,
            { } name => name,
        };
        // 2026-12-04 (живая проверка): во 2-й строке файла было «Период: Проверочные» — это категория (или «все / отмеченные» без подписи).
        var table = ProductBulk.ExportTable(products, subtitle, _showPurchase) with
        {
            PeriodLabel = _category is PickedKey or AllKey ? "" : T("Категория", "Категория", "Category", "Kategori", "Kategoriya"),
        };
        var shop = ReportShopName.Current;
        var suggested = ExportFileName.Build(table.Title + " — " + subtitle, DateTime.Today.ToString("dd.MM.yyyy"), shop, "xlsx");
        _apply.IsEnabled = false;
        try
        {
            IStorageFile? file = null;
            string? path;
            if (PickPathOverride is { } test)
                path = await test(suggested).ConfigureAwait(true);
            else
            {
                file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = _applyText.TrimEnd('…'),
                    SuggestedFileName = suggested,
                    FileTypeChoices = [new FilePickerFileType("Excel") { Patterns = ["*.xlsx"] }],
                }).ConfigureAwait(true);
                path = file is null ? null : NurMarketKassa.AvaloniaHost.Services.ExportFileBridge.PathFor(file);
            }
            if (string.IsNullOrWhiteSpace(path))
                return;
            await Task.Run(() => SectionTableExport.ExportToExcel(path, table, shop)).ConfigureAwait(true);
            if (file is not null)
                await NurMarketKassa.AvaloniaHost.Services.ExportFileBridge.CompleteAsync(file, path).ConfigureAwait(true);
            SuccessToast.Show(T($"Выгружено товаров: {products.Count}", $"Жүктөлгөн товар: {products.Count}", $"Products exported: {products.Count}", $"Aktarılan ürün: {products.Count}", $"Yuklangan mahsulot: {products.Count}"));
            Close();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Склад: выгрузка товаров в Excel не удалась: {ex}", "WARNING");
            SectionCards.ShowError(_error, T("Файл не сохранён: ", "Файл сакталган жок: ", "The file was not saved: ", "Dosya kaydedilemedi: ", "Fayl saqlanmadi: ") + ServerOutageMonitor.FileFailureText(ex));
        }
        finally
        {
            _apply.IsEnabled = true;
        }
    }
}
