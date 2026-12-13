using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-03 (задача владельца): отдельное понятное окно «Ценники на полки» — отбор товаров (поиск, сканер, категория, изменившиеся цены), размер, предпросмотр,
/// печать на принтер этикеток или на A4. Печатает тот же вид, что «Печать» (<see cref="QuickLabelsView"/>) — шаблоны, настройки ценника и права общие.</summary>
public sealed class ShelfTagsWindow : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public static string WindowTitle => T("Ценники на полки", "Текчелерге баа белгилери", "Shelf price tags", "Raf fiyat etiketleri", "Peshtaxta narx yorliqlari");

    public ShelfTagPicker Picker { get; }

    public QuickLabelsView View { get; }

    public ShelfTagsWindow()
    {
        Title = WindowTitle;
        Width = 1100;
        Height = 720;
        MinWidth = 720;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("BrushWindowBackdrop"));

        Picker = new ShelfTagPicker();
        View = new QuickLabelsView(Picker);
        Picker.Attach(View);

        var title = new TextBlock { Text = WindowTitle, FontSize = 21, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        title.Bind(TextBlock.ForegroundProperty, title.GetResourceObservable("BrushText"));
        var close = new Button
        {
            Content = T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"), IsCancel = true, MinHeight = 40, Padding = new Thickness(16, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        close.Classes.Add("sec-outline");
        close.Click += (_, _) => Close();
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(title);
        Grid.SetColumn(close, 1);
        head.Children.Add(close);
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(16) };
        root.Children.Add(head);
        Grid.SetRow(View, 1);
        root.Children.Add(View);
        Content = root;

        Opened += (_, _) =>
        {
            this.FitToKassaScreen();
            Picker.Reload();
            Dispatcher.UIThread.Post(() => Picker.SearchBox.Focus(), DispatcherPriority.Loaded); // сканер пишет сюда
        };
    }
}

/// <summary>Отбор товаров окна «Ценники на полки»: поиск и сканер, категория, «Изменились цены».</summary>
public sealed class ShelfTagPicker : UserControl
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private const int RowLimit = 40;
    private const int AddAllLimit = 1000;

    private readonly ComboBox _category;
    private readonly CheckBox _changedOnly;
    private readonly TextBlock _changedText, _hint;
    private readonly Button _addAll, _markAll;
    private readonly StackPanel _rows;
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private QuickLabelsView? _view;
    private List<CatalogProductTileVm> _changed = new();
    private List<CatalogProductTileVm> _found = new();
    private bool _init = true;

    public TextBox SearchBox { get; }
    public ComboBox CategoryBox => _category;
    public CheckBox ChangedOnly => _changedOnly;

    // 2026-12-07 (владелец: «добавь сверху как в складе весовые штучные итд»): «Единица продажи» и «Наличие» — те же, что в «Складе» (ProductListFilters).
    private readonly ProductKindFilterBar _kind = new("Shelf");
    public ProductKindFilterBar KindFilter => _kind;
    public Button AddAllButton => _addAll;
    public Button MarkAllButton => _markAll;

    /// <summary>Отобранные сейчас товары (для проверок).</summary>
    public IReadOnlyList<CatalogProductTileVm> Found => _found;

    public ShelfTagPicker()
    {
        SearchBox = new TextBox
        {
            Name = "ShelfSearch", MinHeight = 44, CornerRadius = new CornerRadius(10), FontSize = 14, VerticalContentAlignment = VerticalAlignment.Center,
            Watermark = T("Название или штрихкод (можно сканером)", "Аталышы же штрих-код (сканер менен да болот)", "Name or barcode (scanner works)", "Ad veya barkod (okuyucu da olur)", "Nom yoki shtrix-kod (skaner ham bo‘ladi)"),
        };
        AutomationProperties.SetName(SearchBox, (string)SearchBox.Watermark!);
        SearchBox.InnerRightContent = new NurMarketKassa.AvaloniaHost.Controls.CameraScanButton(SearchBox, size: 36); // 2026-12-13: камера — в поле поиска/скана (код + Enter)
        SearchBox.TextChanged += (_, _) => { _searchTimer.Stop(); _searchTimer.Start(); };
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            AddFromSearch();
        };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); ShowFound(); };

        _category = new ComboBox { Name = "ShelfCategory", MinHeight = 44, MinWidth = 210, MaxWidth = 320 };
        AutomationProperties.SetName(_category, T("Категория", "Категория", "Category", "Kategori", "Turkum"));
        _category.SelectionChanged += (_, _) => ShowFound();
        _changedText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        _changedOnly = new CheckBox { Name = "ShelfChanged", MinHeight = 44, Content = _changedText };
        _changedOnly.IsCheckedChanged += (_, _) => ShowFound();
        ToolTip.SetTip(_changedOnly, T("Товары, у которых цена не та, что на последнем напечатанном ценнике. Список копится с первого открытия этого окна.",
            "Баасы акыркы басылган баа белгисиндегиден башка товарлар. Тизме бул терезе биринчи ачылгандан тартып чогулат.",
            "Products whose price differs from the last printed tag. The list is collected from the first time this window was opened.",
            "Fiyatı son basılan etiketten farklı olan ürünler. Liste bu pencere ilk açıldığından beri toplanır.",
            "Narxi oxirgi chop etilgan yorliqdagidan boshqacha tovarlar. Ro‘yxat bu oyna birinchi ochilgandan boshlab yig‘iladi."));
        var filters = new WrapPanel { Orientation = Orientation.Horizontal };
        _category.Margin = new Thickness(0, 0, 12, 6);
        _changedOnly.Margin = new Thickness(0, 0, 0, 6);
        filters.Children.Add(_category);
        filters.Children.Add(_changedOnly);

        _addAll = Action("ShelfAddAll");
        _addAll.Click += (_, _) => AddAll();
        _markAll = Action("ShelfMarkPrinted");
        _markAll.Content = T("Ценники уже висят", "Баа белгилери илинип турат", "Tags are already up", "Etiketler zaten asılı", "Yorliqlar allaqachon osilgan");
        ToolTip.SetTip(_markAll, T("Убрать эти товары из «Изменились цены» без печати.", "Бул товарларды басып чыгарбай «Баасы өзгөрдү» тизмесинен алып салуу.",
            "Remove these products from “Prices changed” without printing.", "Bu ürünleri yazdırmadan «Fiyatı değişenler»den çıkar.", "Bu tovarlarni chop etmasdan «Narxi o‘zgargan»dan olib tashlash."));
        _markAll.Click += (_, _) => { ShelfPriceTracker.MarkPrinted(_found); Reload(); };
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, Children = { _addAll, _markAll } };

        _hint = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap };
        _hint.Bind(TextBlock.ForegroundProperty, _hint.GetResourceObservable("BrushTextSoft"));
        _rows = new StackPanel { Spacing = 4 };
        var scroll = new ScrollViewer { Content = _rows, MaxHeight = 220, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _kind.Changed += ShowFound;
        Content = new StackPanel { Spacing = 6, Children = { SearchBox, filters, _kind, _hint, scroll, actions } };
    }

    private static Button Action(string name)
    {
        var b = new Button { Name = name, MinHeight = 44, Padding = new Thickness(14, 0), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 8, 6), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Focusable = false };
        b.Classes.Add("sec-outline");
        return b;
    }

    internal void Attach(QuickLabelsView view)
    {
        _view = view;
        view.Printed += products =>
        {
            ShelfPriceTracker.MarkPrinted(products);
            Reload();
        };
    }

    /// <summary>Категории и изменившиеся цены — заново из каталога кассы.</summary>
    public void Reload()
    {
        var catalog = CatalogCacheService.Products.ToList();
        _init = true;
        var keep = _category.SelectedIndex > 0 ? _category.SelectedItem as string : null;
        var categories = new List<string> { T("Все категории", "Бардык категориялар", "All categories", "Tüm kategoriler", "Barcha turkumlar") };
        categories.AddRange(BarcodePrintCatalog.Categories(catalog));
        _category.ItemsSource = categories;
        _category.SelectedIndex = keep is null ? 0 : Math.Max(0, categories.IndexOf(keep));
        _changed = ShelfPriceTracker.Changed(catalog);
        _changedText.Text = T($"Изменились цены ({_changed.Count})", $"Баасы өзгөрдү ({_changed.Count})", $"Prices changed ({_changed.Count})", $"Fiyatı değişenler ({_changed.Count})", $"Narxi o‘zgargan ({_changed.Count})");
        _init = false;
        ShowFound();
    }

    private void ShowFound()
    {
        if (_init)
            return;
        var query = (SearchBox.Text ?? "").Trim();
        var category = _category.SelectedIndex > 0 ? _category.SelectedItem as string : null;
        var changedOnly = _changedOnly.IsChecked == true;
        var byKind = _kind.IsActive;
        _found = query.Length == 0 && category is null && !changedOnly && !byKind
            ? new List<CatalogProductTileVm>()
            : BarcodePrintCatalog.Search(changedOnly ? _changed : CatalogCacheService.Products.ToList(), query, BarcodeFilter.All, category, _kind.SaleUnit, _kind.Stock);
        _rows.Children.Clear();
        foreach (var product in _found.Take(RowLimit))
            _rows.Children.Add(Row(product));
        _hint.Text = query.Length == 0 && category is null && !changedOnly && !byKind
            ? T("Отсканируйте товар, найдите по названию, выберите категорию или отметьте «Изменились цены».", "Товарды сканерлеңиз, аталышы боюнча издеңиз, категория тандаңыз же «Баасы өзгөрдү» белгилеңиз.",
                "Scan a product, search by name, pick a category or tick “Prices changed”.", "Ürünü okutun, ada göre arayın, kategori seçin veya «Fiyatı değişenler»i işaretleyin.", "Tovarni skanerlang, nomi bo‘yicha qidiring, turkum tanlang yoki «Narxi o‘zgargan»ni belgilang.")
            : _found.Count == 0
                ? T("Ничего не найдено.", "Эч нерсе табылган жок.", "Nothing found.", "Hiçbir şey bulunamadı.", "Hech narsa topilmadi.")
                : _found.Count > RowLimit
                    ? T($"Найдено {_found.Count}, показаны первые {RowLimit}.", $"{_found.Count} табылды, биринчи {RowLimit} көрсөтүлдү.", $"{_found.Count} found, first {RowLimit} shown.", $"{_found.Count} bulundu, ilk {RowLimit} gösteriliyor.", $"{_found.Count} ta topildi, birinchi {RowLimit} tasi ko‘rsatildi.")
                    : "";
        _hint.IsVisible = _hint.Text.Length > 0;
        _addAll.IsVisible = _found.Count > 0 && (category is not null || changedOnly || byKind);
        _addAll.IsEnabled = _found.Count <= AddAllLimit;
        _addAll.Content = T($"Добавить все ({_found.Count})", $"Баарын кошуу ({_found.Count})", $"Add all ({_found.Count})", $"Tümünü ekle ({_found.Count})", $"Hammasini qo‘shish ({_found.Count})");
        _markAll.IsVisible = changedOnly && _found.Count > 0;
    }

    private Control Row(CatalogProductTileVm product)
    {
        var name = new TextBlock { Text = product.Title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 13.5 };
        name.Bind(TextBlock.ForegroundProperty, name.GetResourceObservable("BrushText"));
        var price = new TextBlock { Text = BarcodePrintCatalog.LabelPrice(product), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0), FontWeight = FontWeight.SemiBold };
        price.Bind(TextBlock.ForegroundProperty, price.GetResourceObservable("BrushText"));
        var add = Action("ShelfAdd");
        add.Content = "+";
        add.MinWidth = 52;
        add.Margin = default;
        AutomationProperties.SetName(add, T("Добавить", "Кошуу", "Add", "Ekle", "Qo‘shish") + " " + product.Title);
        add.Click += (_, _) => _view?.AddProduct(product);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 0, 12, 0) };
        row.Children.Add(name);
        Grid.SetColumn(price, 1);
        row.Children.Add(price);
        Grid.SetColumn(add, 2);
        row.Children.Add(add);
        return row;
    }

    /// <summary>Enter в поле (так заканчивает сканер): точный штрихкод или единственный найденный — сразу в список.</summary>
    internal void AddFromSearch()
    {
        _searchTimer.Stop();
        var text = (SearchBox.Text ?? "").Trim();
        if (text.Length == 0 || _view is null)
            return;
        if (QuickLabelsView.LookupCode(text) is { } hit)
        {
            _view.AddProduct(hit.Product, hit.Code);
            SearchBox.Text = "";
            ShowFound();
            return;
        }
        ShowFound();
        if (_found.Count == 1)
        {
            _view.AddProduct(_found[0]);
            SearchBox.Text = "";
            ShowFound();
        }
    }

    private void AddAll()
    {
        if (_view is null || _found.Count > AddAllLimit)
            return;
        var have = new HashSet<string>(_view.Entries.Select(e => e.Product.Id), StringComparer.Ordinal);
        var add = _found.Where(p => !have.Contains(p.Id)).Select(p => (p.Id, (string?)null, 0)).ToList();
        if (add.Count > 0)
            _view.AddItems(add);
    }
}
