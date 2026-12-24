using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>
/// 2026-10-26, требование владельца: «в десктоп добавь массовую печать ценников и этикеток как в вебе». Единое окно
/// «Печать штрихкодов и ценников» по образцу страницы «Печать штрих-кодов» NurCRM: поиск по названию / штрихкоду / артикулу
/// (на 15 000 товаров — страницами по 48 карточек), карточки с галочкой «В печать», выбором штрихкода (основной и дополнительные)
/// и копиями, настройки этикетки (размер, что показывать, высота и толщина штриха — в шаблоне этикетки LabelTemplateStore),
/// принтер этикеток, «Печать выбранных» на термопринтер с ходом и отменой и «Печать на A4» (<see cref="BarcodeA4SheetWindow"/>) с
/// предпросмотром листа. Печать — прежние BarcodeLabelService.Print и A4SheetService; отрисовку штрихкодов и цены окно не меняет.
/// Товарам без штрихкода предлагается «Создать штрих-код» (BarcodeGenerator, с подтверждением, через PATCH карточки товара).
///
/// 2026-11-11 (владелец: «массовая печать ценников/штрихкодов — выведи в Склад сверху! Как в вебе!»): всё содержимое окна вынесено в элемент
/// <see cref="BarcodePrintView"/> (этот файл и три соседних — прежний код без изменений логики); окно <see cref="BarcodePrintWindow"/> — тонкая оболочка
/// с ModalShell вокруг него (вид окна прежний), а вкладка «Штрихкоды» в «Складе» и раздел «Штрихкоды и ценники» программы владельца встраивают тот же элемент
/// (<see cref="BarcodePrintTabHost"/>): без шапки и кнопки «Закрыть», подвал — страницы и «Виды ценников…» — внизу самого элемента.
/// </summary>
public sealed partial class BarcodePrintView : UserControl
{
    // ---- Подмена для проверочного стенда (в программе всегда null): печать — в память, принтеры — список, сохранение штрихкода — без сервера.
    public static Func<LabelPrintRequest, LabelPrintResult>? ThermalPrintOverride;
    public static Func<IReadOnlyList<DiscoveredPrinter>>? PrinterListOverride;
    public static Func<string, string, Task<string?>>? BarcodeSaveOverride;
    public static Func<IReadOnlyList<A4SheetItem>, A4SheetOptions, string, LabelPrintResult>? SheetPrintOverride;
    /// <summary>Стенд: подтверждение создания штрихкода без окна вопроса.</summary>
    public static Func<string, Task<bool>>? ConfirmOverride;

    // 2026-11-11: во вкладке/разделе страница — 24 карточки (в окне 48): каждый поиск и страница строят карточки заново, на 15 000 товаров это было ~0,8 с; 24 с запасом закрывают экран (до 6 колонок × 4 ряда).
    private int PageSize => _embedded ? 24 : 48;

    private sealed class Sel
    {
        public bool Selected;
        public int? Copies;
        public int BarcodeIndex;
    }

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private readonly Dictionary<string, Sel> _sel = new(StringComparer.Ordinal);
    private int _selectedCount;
    private List<CatalogProductTileVm> _found = new();
    private int _page;
    private BarcodeFilter _filter = BarcodeFilter.All;
    private string? _category;
    private LabelTemplate _template;
    private readonly BarcodePrintSettings _settings;
    private bool _templateDirty;
    private bool _init = true;
    private int _barPx;
    private readonly List<Action> _pageSync = new();
    private readonly List<Action> _copiesSync = new();
    private bool _copiesGuard;
    private readonly List<Border> _cards = new();
    private readonly List<TextBlock> _copiesLabels = new(); // 2026-11-28: подписи «Копий:» карточек — скрываются в узкой панели
    private CancellationTokenSource? _printCts;
    private Bitmap? _previewBitmap;
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };

    // Управление
    // 2026-11-11: ModalShell теперь создаёт окно-оболочка (BarcodePrintWindow) и передаёт сюда — для «занято» на время печати; во встроенном виде оболочки нет, «занято» — свой флаг.
    internal ModalShell? Shell;
    private bool _embedded;
    private bool _busy;
    private readonly TextBox _search;
    private readonly Button _searchClear; // 2026-12-21: «✕» очистки поиска
    private readonly Dictionary<BarcodeFilter, Button> _filterButtons = new();
    private readonly ComboBox _categoryCombo;
    private readonly Border _settingsCard;
    private readonly Border _previewCard;
    private bool _compact;
    private readonly StackPanel _settingsBody;
    private readonly Button _settingsToggle;
    private readonly TextBlock _settingsSummary;
    private readonly ComboBox _sizeCombo;
    private readonly NumericUpDown _widthBox;
    private readonly NumericUpDown _heightBox;
    private readonly StackPanel _customSizePanel;
    private readonly NumericUpDown _copiesBox;
    private readonly Border _printerChip;
    private readonly Ellipse _printerDot;
    private readonly TextBlock _printerChipText;
    private readonly ComboBox _printerCombo;
    private readonly CheckBox _showName, _showPrice, _showBarcode, _showDigits, _showSku, _showUnit, _showStore;
    private readonly CheckBox _showPlu, _pluBarcode; // 2026-12-04: «ПЛУ крупно» и «Штрихкод по ПЛУ» весовых товаров (BarcodePrintWindow.Plu.cs)
    private readonly NumericUpDown _barHeightBox;
    private readonly TextBlock _barHeightHint;
    private readonly ComboBox _thicknessCombo;
    // 2026-11-06 (просьба клиента магазина одежды): «Формат кода» для этикеток РАЗМЕРОВ — как в шаблоне / штрихкод / QR. Только на время печати, в шаблон не пишется.
    private readonly ComboBox _codeModeCombo = new() { MinWidth = 160 };
    private readonly Image _previewImage;
    private readonly TextBlock _previewCaption;
    private readonly TextBlock _previewDots = new() { FontSize = 12, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap }; // 2026-11-19: «480×320 точек · модуль 2» — как напечатает принтер
    private readonly HashSet<string> _scannedIds = new(StringComparer.Ordinal); // 2026-11-19: «Только отсканированные» — товары, отсканированные в этой сессии окна
    private readonly TextBlock _selectionText;
    private readonly Button _selectPageButton, _selectFoundButton, _clearButton, _a4Button, _printButton;
    private readonly ScrollViewer _scroll;
    private readonly WrapPanel _cardsPanel;
    private readonly TextBlock _emptyText;
    private readonly Button _emptyResetButton; // 2026-12-11: «Показать все товары» в пустом списке
    private readonly Button _prevButton, _nextButton;
    private readonly TextBlock _pagerText;
    private readonly TextBlock _status;
    private readonly ProgressBar _progress;
    private readonly Button _cancelPrintButton;
    private double _lastWidth;

    // 2026-11-01 (пакеты П-1…П-9 из веба)
    private readonly TextBlock _barDotsHint;
    private readonly Button _resetCopiesButton;
    private readonly ComboBox _copiesModeCombo;
    private readonly CheckBox _scanCheck;
    private HashSet<string>? _onlyIds;          // П-4: окно открыто с готовым выбором — пока поиск пуст, показываем только эти товары
    private string? _presetNote;
    private bool _restoring, _scanClearing;
    private int _filterVersion;
    private readonly Dictionary<string, string?> _problemCache = new(StringComparer.Ordinal);
    private readonly List<Action> _warnSync = new();
    private readonly List<Action> _codeSync = new();

    private static readonly (double W, double H)[] SizePresets = { (30, 20), (40, 30), (58, 40), (58, 30), (100, 70) };

    private static string CustomSizeLabel => T("Свой размер", "Жеке өлчөм", "Custom size", "Özel boyut", "Maxsus o'lcham");

    /// <summary>2026-11-11: окно, в котором стоит элемент (диалог или раздел «Склад»/«Штрихкоды и ценники»); вопросы и вложенные окна открываются над ним.</summary>
    private Window? Host => TopLevel.GetTopLevel(this) as Window;

    /// <summary>2026-11-21: задан во вкладке «Ценники и штрихкоды» (LabelsHubView) — «Редактор этикетки…» переключает её на режим «Редактор».</summary>
    public Action? OpenEditorRequested { get; set; }

    /// <summary>2026-12-07: задан во вкладке «Ценники и штрихкоды» — кнопка «Шаблоны ценников…» переключает её на режим «Шаблоны».</summary>
    public Action? OpenTemplatesRequested { get; set; }

    /// <summary>2026-11-21: подставить шаблон из режима «Редактор»/«Шаблоны» (после сохранения) и перерисовать настройки и предпросмотр.</summary>
    internal void ReloadTemplate()
    {
        _template = LabelTemplateStore.Load();
        _templateDirty = false;
        SyncSettingsFromTemplate();
        if (_presetCombo != null)
            FillPresets(null);
        UpdateSummary();
        RenderPage();
        RefreshPreview();
    }

    /// <summary>2026-11-11: строка поиска (окно-оболочка отдаёт ей фокус при открытии).</summary>
    public Control SearchBox => _search;

    /// <summary>2026-11-11: подвал — страницы, ход печати, состояние; для окна кладётся в ModalShell.Hint, во встроенном виде стоит внизу элемента.</summary>
    public Control HintBar { get; }

    /// <summary>2026-11-11: кнопка подвала; с 2026-12-07 «Шаблоны ценников…» (было «Массовая печать ценников…»).</summary>
    public Button TemplatesButton { get; }

    private bool _narrowToolbar;
    private bool _settingsUserOpen;
    private Grid _settingsGrid = null!;
    private ScrollViewer _settingsScroll = null!;
    private double _settingsMaxHeight = double.PositiveInfinity;

    /// <summary>2026-11-11: во вкладке настройки этикетки (раньше открытые один раз и запомненные на диске) не должны съедать высоту: ниже 640 px высоты вкладки они сворачиваются сами
    /// (в файл не пишется), выше — возвращаются, если владелец их открывал; открытые — не выше половины вкладки.</summary>
    private void FitSettingsToHeight(double height)
    {
        if (height <= 0)
            return;
        _settingsMaxHeight = Math.Max(150, height * 0.5);
        ApplySettingsContainer();
        if (_sideMode) // 2026-11-19: боковая панель не сворачивается по высоте
            return;
        var allow = height >= 640;
        if (!allow && _settingsBody.IsVisible)
            SetSettingsOpen(false);
        else if (allow && _settingsUserOpen && !_settingsBody.IsVisible)
            SetSettingsOpen(true);
    }

    /// <summary>2026-11-11: во вкладке «Штрихкоды» на 1024 точках панель «поиск · фильтры · категория · сканер» оставляла строке поиска ~70 px. Ниже 1100 px ширины элемента
    /// подписи фильтров, «Сканер…» и ширина списка категорий короче — поиск шире 250 px. В окне «Печать штрихкодов и ценников» (1232 px) вид прежний.</summary>
    private Grid _toolbar = null!;

    /// <summary>2026-12-07 (владелец: «добавь сверху как в складе весовые штучные итд» на вкладке «Штрихкоды»): «Единица продажи» и «Наличие» — только во вкладке/разделе
    /// (embedded); окно «Печать штрихкодов и ценников» остаётся прежним. Правила — <see cref="ProductListFilters"/>, общие со складом; в настройках не запоминаются.</summary>
    private readonly ProductKindFilterBar _kindFilter = new("Print", compact: true);

    /// <summary>2026-12-07: на низком окне (1024×600, список уже еле виден) ряд фильтров прячется за кнопку «Фильтры» в нижней строке (всплывающее окно); на высоком — ряд под поиском.</summary>
    private Panel? _kindHost;
    private Button? _kindButton;

    /// <summary>Фильтры «Единица продажи» и «Наличие» (для проверок).</summary>
    public ProductKindFilterBar KindFilter => _kindFilter;
    private Control _filterSegmentCtl = null!;
    private Control _viewToggle = null!;
    private Grid? _bottomBar;
    private bool _tightToolbar;

    /// <summary>2026-11-19: вкладка уже ~900 px (планшет/старый монитор 800×800, 1024×768) — поиск и «Сканер» в первой строке, фильтры и категория — во второй (в одну строку поиск сжимался до 64 px или ряд выходил за край).</summary>
    private void ApplyTightToolbar(bool tight)
    {
        if (tight == _tightToolbar || _toolbar is null)
            return;
        _tightToolbar = tight;
        if (tight)
        {
            _toolbar.ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto");
            _toolbar.RowDefinitions = new RowDefinitions("Auto,Auto");
            Grid.SetColumn(_scanCheck, 1);
            if (_viewToggle.Parent == _toolbar)
                Grid.SetColumn(_viewToggle, 2); // 2026-11-22: «Список / Плитки» — рядом со «Сканером» в первой строке
            Grid.SetRow(_filterSegmentCtl, 1);
            Grid.SetColumn(_filterSegmentCtl, 0);
            _filterSegmentCtl.Margin = new Thickness(0, 8, 0, 0);
            Grid.SetRow(_categoryCombo, 1);
            Grid.SetColumn(_categoryCombo, 1);
            Grid.SetColumnSpan(_categoryCombo, 2);
            _categoryCombo.HorizontalAlignment = HorizontalAlignment.Left;
            _categoryCombo.Margin = new Thickness(10, 8, 0, 0);
        }
        else
        {
            _toolbar.RowDefinitions = new RowDefinitions("Auto");
            _toolbar.ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto");
            Grid.SetColumn(_scanCheck, 3);
            if (_viewToggle.Parent == _toolbar)
                Grid.SetColumn(_viewToggle, 4);
            Grid.SetRow(_filterSegmentCtl, 0);
            Grid.SetColumn(_filterSegmentCtl, 1);
            _filterSegmentCtl.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetRow(_categoryCombo, 0);
            Grid.SetColumn(_categoryCombo, 2);
            Grid.SetColumnSpan(_categoryCombo, 1);
            _categoryCombo.HorizontalAlignment = HorizontalAlignment.Stretch;
            _categoryCombo.Margin = new Thickness(10, 0, 0, 0);
        }
        // 2026-11-28: минимальная ширина карточки зависит от «узкой» панели — колонки пересчитываются сразу (порядок обработчиков SizeChanged мог оставить прежние).
        foreach (var label in _copiesLabels)
            label.IsVisible = !tight;
        if (_lastWidth > 0)
            LayoutCards(_lastWidth);
    }

    /// <summary>2026-11-22: переключатель «Список / Плитки» — в панели инструментов (bottom=false) или в нижней строке вкладки (bottom=true, низкое окно).</summary>
    private void PlaceViewToggle(bool bottom)
    {
        if (_bottomBar is null || _toolbar is null || (_viewToggle.Parent == _bottomBar) == bottom)
            return;
        (_viewToggle.Parent as Panel)?.Children.Remove(_viewToggle);
        Grid.SetRow(_viewToggle, 0);
        if (bottom)
        {
            _viewToggle.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(_viewToggle, 1);
            _bottomBar.Children.Add(_viewToggle);
        }
        else
        {
            _viewToggle.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(_viewToggle, _tightToolbar ? 2 : 4);
            _toolbar.Children.Add(_viewToggle);
        }
    }

    /// <summary>2026-12-07: фильтры «Единица продажи / Наличие» — рядом с поиском (высокое окно) или в окошке по кнопке «Фильтры» в нижней строке (низкое: 1024×600 отдавало ряду 40 px из ~200 px списка).</summary>
    private void PlaceKindFilter(bool popup)
    {
        if (_bottomBar is null || _kindHost is null)
            return;
        if (_kindButton is null)
        {
            _kindButton = new Button { MinHeight = 44, Padding = new Thickness(14, 0), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), FontSize = 13.5, FontWeight = FontWeight.SemiBold, Focusable = false, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Name = "PrintKindFilterButton" };
            _kindButton.Classes.Add("sec-outline");
            _kindButton.Flyout = new Flyout { Placement = PlacementMode.TopEdgeAlignedRight, Content = new Border { MaxWidth = 560, Padding = new Thickness(4) } };
            _bottomBar.ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto");
            Grid.SetColumn(_kindButton, 3);
            _kindButton.IsVisible = false;
            _bottomBar.Children.Add(_kindButton);
            _kindFilter.Changed += UpdateKindButton;
        }
        var host = (Border)((Flyout)_kindButton.Flyout!).Content!;
        if (popup)
        {
            if (_kindFilter.Parent == _kindHost)
            {
                _kindHost.Children.Remove(_kindFilter);
                host.Child = _kindFilter;
            }
        }
        else if (host.Child == _kindFilter)
        {
            host.Child = null;
            _kindHost.Children.Add(_kindFilter);
        }
        _kindButton.IsVisible = popup;
        UpdateKindButton();
    }

    private void UpdateKindButton()
    {
        if (_kindButton is null)
            return;
        var caption = T("Фильтры", "Чыпкалар", "Filters", "Filtreler", "Filtrlar");
        _kindButton.Content = _kindFilter.IsActive ? caption + " ●" : caption;
    }

    private void ApplyToolbarWidth(bool narrow)
    {
        if (narrow == _narrowToolbar)
            return;
        _narrowToolbar = narrow;
        foreach (var (f, button) in _filterButtons)
            button.Content = narrow ? ShortFilterText(f) : FullFilterText(f);
        _categoryCombo.MinWidth = narrow ? 130 : 230; // 2026-11-19: 230 — «Бардык категориялар» / «Barcha kategoriyalar» не обрезаются
        _categoryCombo.MaxWidth = narrow ? 170 : 280;
        SetAllCategoriesText(narrow); // 2026-11-19: в узкой панели — короткая подпись «Категории», иначе ky/uz обрезались
        _scanCheck.Content = narrow
            ? T("Сканер → в печать", "Сканер → басууга", "Scanner → print", "Tarayıcı → yazdır", "Skaner → chopga")
            : T("Сканер: добавлять в печать", "Сканер: басууга кошуу", "Scanner: add to print", "Tarayıcı: yazdırmaya ekle", "Skaner: chopga qo'shish");
    }

    private static string FullFilterText(BarcodeFilter f) => f switch
    {
        BarcodeFilter.WithBarcode => T("Со штрихкодом", "Штрих-коду менен", "With barcode", "Barkodlu", "Shtrix-kodli"),
        BarcodeFilter.WithoutBarcode => T("Без штрихкода", "Штрих-коду жок", "No barcode", "Barkodsuz", "Shtrix-kodsiz"),
        BarcodeFilter.WithProblems => T("С замечаниями", "Эскертүү менен", "With warnings", "Uyarılı", "Eslatmali"),
        BarcodeFilter.Scanned => T("Сканы", "Сканы", "Scanned", "Taranan", "Skanlar"), // 2026-11-19: полное название — в подсказке
        _ => T("Все", "Бардыгы", "All", "Tümü", "Hammasi"),
    };

    private static string ShortFilterText(BarcodeFilter f) => f switch
    {
        BarcodeFilter.WithBarcode => T("С кодом", "Кодлуу", "Barcode", "Barkodlu", "Kodli"),
        BarcodeFilter.WithoutBarcode => T("Без кода", "Кодсуз", "No code", "Barkodsuz", "Kodsiz"),
        BarcodeFilter.WithProblems => T("С замеч.", "Эскертүү", "Warnings", "Uyarılı", "Eslatma"),
        BarcodeFilter.Scanned => T("Сканы", "Сканы", "Scanned", "Taranan", "Skanlar"), // 2026-11-19
        // 2026-11-23: короткие кыргызские подписи («Кодлуу», «Кодсуз», «Баары») — в панели 1024×600 поиск не сжимается до 120 px (был «Коду менен» / «Бардыгы»)
        BarcodeFilter.All => T("Все", "Баары", "All", "Tümü", "Hammasi"),
        _ => FullFilterText(f),
    };

    private bool TryBeginBusy()
    {
        if (Shell != null)
            return Shell.TryBeginBusy();
        if (_busy)
            return false;
        _busy = true;
        return true;
    }

    private void EndBusy()
    {
        if (Shell != null)
            Shell.EndBusy();
        else
            _busy = false;
    }

    /// <summary>Ширина, пока элемент ещё не измерен: как у окна прежнего вида (1264 − поля).</summary>
    private double FallbackWidth => Bounds.Width > 64 ? Bounds.Width - 64 : 1200;

    public BarcodePrintView() : this(true, false)
    {
    }

    public BarcodePrintView(bool restoreLast, bool embedded)
    {
        _embedded = embedded;
        _template = LabelTemplateStore.Load();
        _settings = BarcodePrintSettingsStore.Load();
        _barPx = LabelAutoLayout.BarcodeHeightPx(_template);

        FontFamily = new FontFamily("Segoe UI, Inter, Noto Sans");
        HorizontalAlignment = HorizontalAlignment.Stretch; // 2026-11-11: ширину задаёт родитель, не содержимое
        VerticalAlignment = VerticalAlignment.Stretch;
        // 2026-11-12: уже 820 px вкладка срезается по краю области (без вложенной прокрутки), а не ломает раскладку
        // 2026-11-19 («как будет в маленьких экранах?»): на 800×800 (вкладка ~636 px) срезалось по ~90 px с обеих сторон — кнопки «Печать», «Снять», «Настройки», поиск были недостижимы.
        // Минимум 560; ниже 900 px ряд «поиск · фильтры · категория · сканер» переносится на две строки (ApplyTightToolbar).
        MinWidth = embedded ? 560 : 0;
        ClipToBounds = true; // всё, что выйдет за вкладку, обрезается по её краю, а не торчит за соседние элементы
        AddStyles();

        // ---- поиск, фильтры
        _search = new TextBox
        {
            Watermark = T("Поиск по названию, штрихкоду или артикулу", "Аталышы, штрих-коду же артикул боюнча издөө", "Search by name, barcode or SKU",
                "Ad, barkod veya stok koduna göre ara", "Nomi, shtrix-kodi yoki artikul bo'yicha qidirish"),
            MinHeight = 44, CornerRadius = new CornerRadius(10), FontSize = 14, VerticalContentAlignment = VerticalAlignment.Center,
            InnerLeftContent = Icon("magnify", 16, 10, 0, 4, 0),
        };
        Avalonia.Automation.AutomationProperties.SetName(_search, (string)_search.Watermark!);
        // 2026-12-21 (отзыв клиента): в поле поиска нет «×» очистки. Кнопка видна только при непустом тексте; нажатие стирает текст,
        // сразу применяет фильтр и оставляет фокус в поле. Камера (2026-12-13) остаётся справа от «×».
        var clearText = T("Очистить поиск", "Издөөнү тазалоо", "Clear search", "Aramayı temizle", "Qidiruvni tozalash");
        _searchClear = new Button
        {
            Content = new TextBlock { Text = "✕", FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            Width = 36, Height = 36, MinHeight = 36, Padding = new Thickness(0), Margin = new Thickness(0, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center, Focusable = false, IsVisible = false,
        };
        _searchClear.Classes.Add("SecondaryButton");
        ToolTip.SetTip(_searchClear, clearText);
        Avalonia.Automation.AutomationProperties.SetName(_searchClear, clearText);
        Avalonia.Automation.AutomationProperties.SetAutomationId(_searchClear, "barcode-search-clear");
        _searchClear.Click += (_, _) =>
        {
            _search.Text = "";
            _searchTimer.Stop();
            ApplyFilter();
            _search.Focus();
        };
        _search.InnerRightContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { _searchClear, new NurMarketKassa.AvaloniaHost.Controls.CameraScanButton(_search, size: 36) }, // 2026-12-13: камера — в поле поиска/скана (код + Enter)
        };
        _search.TextChanged += (_, _) => { _searchClear.IsVisible = !string.IsNullOrEmpty(_search.Text); if (_restoring || _scanClearing) return; _searchTimer.Stop(); _searchTimer.Start(); };
        _search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            _searchTimer.Stop();
            // 2026-11-01 (П-5): режим сканера — Enter (скан) добавляет товар в печать, а не ищет.
            if (_scanCheck.IsChecked == true && !string.IsNullOrWhiteSpace(_search.Text))
            {
                ScanToQueue(_search.Text!);
                return;
            }
            ApplyFilter();
        };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); ApplyFilter(); };
        _previewTimer.Tick += (_, _) => { _previewTimer.Stop(); RefreshPreview(); };

        var filterPanel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (f, text) in new[]
                 {
                     (BarcodeFilter.All, T("Все", "Бардыгы", "All", "Tümü", "Hammasi")),
                     (BarcodeFilter.WithBarcode, T("Со штрихкодом", "Штрих-коду менен", "With barcode", "Barkodlu", "Shtrix-kodli")),
                     (BarcodeFilter.WithoutBarcode, T("Без штрихкода", "Штрих-коду жок", "No barcode", "Barkodsuz", "Shtrix-kodsiz")),
                     (BarcodeFilter.WithProblems, T("С замечаниями", "Эскертүү менен", "With warnings", "Uyarılı", "Eslatmali")),
                     (BarcodeFilter.Scanned, T("Сканы", "Сканы", "Scanned", "Taranan", "Skanlar")), // 2026-11-19: веб «Только отсканированные» (короткая подпись — панель фильтров узкая; полное название в подсказке)
                 })
        {
            var b = UiKit.Seg(text, f == _filter);
            b.MinHeight = 44;
            if (f == BarcodeFilter.Scanned)
                ToolTip.SetTip(b, T("Только отсканированные в этой сессии (включите «Сканер: добавлять в печать»)", "Ушул сеанста гана сканерленгендер («Сканер: басууга кошуу» күйгүзүңүз)", "Only products scanned in this session (turn on “Scanner: add to print”)", "Yalnızca bu oturumda taranan ürünler («Tarayıcı: yazdırmaya ekle»yi açın)", "Faqat shu seansda skanerlanganlar («Skaner: chopga qo'shish»ni yoqing)"));
            b.Click += (_, _) => { _filter = f; foreach (var kv in _filterButtons) UiKit.SetActive(kv.Value, kv.Key == _filter); ApplyFilter(); };
            _filterButtons[f] = b;
            filterPanel.Children.Add(b);
        }
        var filterSegment = UiKit.Segment(filterPanel);

        _categoryCombo = new ComboBox { MinWidth = 230, MaxWidth = 280, MinHeight = 44, VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(_categoryCombo, T("Категория", "Категория", "Category", "Kategori", "Kategoriya"));
        FillCategories();
        _categoryCombo.SelectionChanged += (_, _) =>
        {
            if (_init)
                return;
            _category = _categoryCombo.SelectedIndex <= 0 ? null : _categoryCombo.SelectedItem as string;
            ApplyFilter();
        };

        _scanCheck = new CheckBox { Content = T("Сканер: добавлять в печать", "Сканер: басууга кошуу", "Scanner: add to print", "Tarayıcı: yazdırmaya ekle", "Skaner: chopga qo'shish"), IsChecked = _settings.ScanToQueue, MinHeight = 44, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        ToolTip.SetTip(_scanCheck, T("Скан штрихкода отмечает товар и добавляет копию; затем «Печать выбранных».", "Штрих-кодду сканерлөө товарды белгилеп, көчүрмө кошот; андан соң «Тандалгандарды басуу».",
            "Scanning a barcode ticks the product and adds a copy; then “Print selected”.", "Barkod okutmak ürünü işaretler ve bir kopya ekler; sonra «Seçilenleri yazdır».", "Shtrix-kodni skanerlash mahsulotni belgilaydi va nusxa qo'shadi; so'ngra «Tanlanganlarni chop etish»."));
        _scanCheck.IsCheckedChanged += (_, _) =>
        {
            if (_init)
                return;
            _settings.ScanToQueue = _scanCheck.IsChecked == true;
            BarcodePrintSettingsStore.Save(_settings);
        };
        var toolbar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto"), Margin = new Thickness(0, 0, 0, 8) };
        Grid.SetColumn(_scanCheck, 3);
        toolbar.Children.Add(_scanCheck);
        // 2026-11-22: переключатель «Список / Плитки» — справа в первой строке панели (BarcodePrintWindow.List.cs)
        _viewToggle = BuildViewToggle();
        _viewToggle.Margin = new Thickness(10, 0, 0, 0);
        _viewToggle.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_viewToggle, 4);
        toolbar.Children.Add(_viewToggle);
        toolbar.Children.Add(_search);
        filterSegment.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(filterSegment, 1);
        toolbar.Children.Add(filterSegment);
        _categoryCombo.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(_categoryCombo, 2);
        toolbar.Children.Add(_categoryCombo);
        _toolbar = toolbar;
        _filterSegmentCtl = filterSegment;

        // ---- настройки этикетки
        _settingsToggle = new Button { MinHeight = 44, Padding = new Thickness(14, 0), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), FontSize = 13.5, FontWeight = FontWeight.SemiBold, Focusable = false };
        _settingsToggle.Classes.Add("sec-outline");
        _settingsToggle.Click += (_, _) => { SetSettingsOpen(!_settingsBody.IsVisible); _settings.SettingsOpen = _settingsBody.IsVisible; _settingsUserOpen = _settingsBody.IsVisible; };
        _settingsSummary = new ThemedText("NurFontCaption") { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 0, 0, 0) };
        Use(_settingsSummary, TextBlock.ForegroundProperty, "BrushTextSoft");

        _sizeCombo = new ComboBox { MinWidth = 150, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var p in SizePresets)
            _sizeCombo.Items.Add($"{p.W:0.#}×{p.H:0.#} " + T("мм", "мм", "mm", "mm", "mm"));
        _sizeCombo.Items.Add(CustomSizeLabel);
        _widthBox = Num(15, 150, (decimal)_template.WidthMm, 118);
        _heightBox = Num(10, 150, (decimal)_template.HeightMm, 118);
        _customSizePanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _customSizePanel.Children.Add(_widthBox);
        _customSizePanel.Children.Add(new TextBlock { Text = "×", VerticalAlignment = VerticalAlignment.Center, FontSize = 15 });
        _customSizePanel.Children.Add(_heightBox);
        _customSizePanel.Children.Add(new TextBlock { Text = T("мм", "мм", "mm", "mm", "mm"), VerticalAlignment = VerticalAlignment.Center });
        _copiesBox = Num(1, 99, _settings.DefaultCopies, 118);
        // 2026-11-01 (П-4): «Копии: по умолчанию / = остаток»; (П-1): «Сбросить копии позиций».
        _copiesModeCombo = new ComboBox { MinWidth = 150 };
        // 2026-11-19 (веб «Сколько на товар»): по одной / по остатку / вручную; «Копий каждой» — только у «По одной».
        _copiesModeCombo.Items.Add(T("По одной", "Бирден", "One each", "Birer", "Bittadan"));
        _copiesModeCombo.Items.Add(T("По остатку", "Калдык боюнча", "By stock", "Stoğa göre", "Qoldiq bo'yicha"));
        _copiesModeCombo.Items.Add(T("Вручную", "Кол менен", "Manually", "Elle", "Qo'lda"));
        _copiesModeCombo.SelectedIndex = CopiesModeIndex(_settings.CopiesMode);
        _copiesBox.IsEnabled = _settings.CopiesMode == "default";
        _resetCopiesButton = Ghost(T("Сбросить копии позиций", "Позиция көчүрмөлөрүн кайтаруу", "Reset item copies", "Kalem kopyalarını sıfırla", "Pozitsiya nusxalarini tiklash"));
        _resetCopiesButton.IsVisible = false;
        ToolTip.SetTip(_resetCopiesButton, T("Вернуть всем позициям количество копий по умолчанию", "Бардык позицияларга демейки көчүрмө санын кайтаруу", "Give every item the default number of copies again", "Tüm kalemlere varsayılan kopya sayısını geri ver", "Barcha pozitsiyalarga standart nusxa sonini qaytarish"));

        _printerDot = new Ellipse { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center };
        _printerChipText = new TextBlock { FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 240 };
        Use(_printerChipText, TextBlock.ForegroundProperty, "BrushText");
        _printerChip = new Border
        {
            CornerRadius = new CornerRadius(15), Padding = new Thickness(12, 0), MinHeight = 44, VerticalAlignment = VerticalAlignment.Bottom,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _printerDot, _printerChipText } },
        };
        Use(_printerChip, Border.BackgroundProperty, "BrushInputAlt");
        _printerCombo = new ComboBox { MinWidth = 210, MaxWidth = 300, PlaceholderText = T("Выбрать принтер…", "Принтерди тандоо…", "Choose a printer…", "Yazıcı seç…", "Printerni tanlash…") };
        _printerCombo.SelectionChanged += PrinterCombo_SelectionChanged;
        var refreshPrinters = Ghost("↻");
        refreshPrinters.MinWidth = 52;
        Avalonia.Automation.AutomationProperties.SetName(refreshPrinters, T("Обновить список принтеров", "Принтерлердин тизмесин жаңыртуу", "Refresh the printer list", "Yazıcı listesini yenile", "Printerlar ro'yxatini yangilash"));
        refreshPrinters.Click += (_, _) => _ = LoadPrintersAsync();
        var testPrint = Ghost(T("Тест-печать", "Сынак басуу", "Test print", "Test baskı", "Sinov chop etish"));
        testPrint.Click += async (_, _) => await PrintTestAsync().ConfigureAwait(true);

        _showName = Check(T("Название", "Аталышы", "Name", "Ad", "Nomi"), _template.ProductName.Enabled);
        _showPrice = Check(T("Цена", "Баасы", "Price", "Fiyat", "Narx"), _template.Price.Enabled);
        _showBarcode = Check(T("Штрих-код", "Штрих-код", "Barcode", "Barkod", "Shtrix-kod"), _template.Barcode.Enabled);
        _showDigits = Check(T("Цифры", "Цифралар", "Digits", "Rakamlar", "Raqamlar"), _template.BarcodeShowDigits);
        _showSku = Check(T("Артикул", "Артикул", "SKU", "Stok kodu", "Artikul"), _template.Sku.Enabled);
        _showUnit = Check(T("Ед. изм.", "Өлч. бирд.", "Unit", "Birim", "O'lchov birligi"), _template.Unit.Enabled);
        _showStore = Check(T("Магазин", "Дүкөн", "Store", "Mağaza", "Do'kon"), _template.StoreName.Enabled);
        (_showPlu, _pluBarcode) = BuildPluChecks(); // 2026-12-04
        // 2026-11-01 (П-1): высота штрихкода — в миллиметрах (внутри по-прежнему пиксели 96 dpi шаблона), рядом «≈ N точек 203 dpi».
        _barHeightBox = new NumericUpDown { Minimum = 4, Maximum = 80, Value = BarMmFromPx(_barPx), Increment = 0.5m, FormatString = "0.0", Width = 118, MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Left };
        _barDotsHint = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        Use(_barDotsHint, TextBlock.ForegroundProperty, "BrushTextSoft");
        _barHeightHint = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false, MaxWidth = 520 };
        Use(_barHeightHint, TextBlock.ForegroundProperty, "BrushWarning");
        _thicknessCombo = new ComboBox { MinWidth = 160 };
        foreach (var s in new[]
                 {
                     T("Авто", "Авто", "Auto", "Otomatik", "Avto"), "1 " + T("(тонкий)", "(ичке)", "(thin)", "(ince)", "(ingichka)"),
                     "2 " + T("(стандарт)", "(стандарт)", "(standard)", "(standart)", "(standart)"), "3 " + T("(толстый)", "(жоон)", "(thick)", "(kalın)", "(qalin)"),
                 })
            _thicknessCombo.Items.Add(s);
        _thicknessCombo.Items.Add("4 " + T("(очень толстый)", "(өтө жоон)", "(extra thick)", "(çok kalın)", "(juda qalin)")); // 2026-11-01 (П-1)
        _thicknessCombo.SelectedIndex = Math.Clamp(_template.BarcodeModuleDots, 0, 4);
        foreach (var s in new[] { T("Как в шаблоне", "Шаблондогудай", "As in template", "Şablondaki gibi", "Shablondagidek"), T("Штрихкод", "Штрихкод", "Barcode", "Barkod", "Shtrix-kod"), "QR" })
            _codeModeCombo.Items.Add(s);
        _codeModeCombo.SelectedIndex = 0;
        ToolTip.SetTip(_codeModeCombo, T("Для этикеток размеров (одежда): печатать штрихкод или QR с кодом размера. Остальные товары — как в шаблоне.",
            "Өлчөм этикеткалары үчүн (кийим): штрихкод же өлчөмдүн коду менен QR басуу. Башка товарлар — шаблондогудай.",
            "For size labels (clothing): print a barcode or a QR with the size code. Other products stay as in the template.",
            "Beden etiketleri için (giyim): barkod veya beden koduyla QR basın. Diğer ürünler şablondaki gibi kalır.",
            "O'lcham yorliqlari uchun (kiyim): shtrix-kod yoki o'lcham kodi bilan QR chop etish. Boshqa mahsulotlar — shablondagidek."));

        var editorButton = Ghost(T("Редактор этикетки…", "Этикетка редактору…", "Label editor…", "Etiket düzenleyici…", "Yorliq muharriri…"));
        // 2026-11-21: во вкладке «Ценники и штрихкоды» редактор — её режим «Редактор» (LabelsHubView), а не второе окно.
        editorButton.Click += async (_, _) =>
        {
            if (OpenEditorRequested is { } openEditor)
            {
                SaveState();
                openEditor();
                return;
            }
            await OpenEditorAsync().ConfigureAwait(true);
        };
        var autoButton = Ghost(T("Расставить заново", "Кайра иретке келтирүү", "Re-arrange", "Yeniden diz", "Qayta joylash"));
        ToolTip.SetTip(autoButton, T("Расставить элементы этикетки автоматически по размеру и высоте штрих-кода", "Этикетканын элементтерин өлчөмү жана штрих-кодунун бийиктиги боюнча автоматтык түрдө иретке келтирүү",
            "Arrange the label elements automatically by size and barcode height", "Etiket öğelerini boyuta ve barkod yüksekliğine göre otomatik diz", "Yorliq elementlarini o'lcham va shtrix-kod balandligiga qarab avtomatik joylashtirish"));
        autoButton.Click += (_, _) => { if (_init) return; _barPx = BarPxFromBox(); Relayout(); };

        _previewImage = new Image { Stretch = Stretch.Uniform };
        _previewCaption = new TextBlock { FontSize = 12, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Use(_previewCaption, TextBlock.ForegroundProperty, "BrushTextSoft");
        Use(_previewDots, TextBlock.ForegroundProperty, "BrushTextSoft");

        // Подпись слева от поля (в строку) — настройки занимают меньше высоты, карточкам товаров остаётся место.
        var rowA = new WrapPanel { Orientation = Orientation.Horizontal };
        rowA.Children.Add(Inline(T("Размер", "Өлчөм", "Size", "Boyut", "O'lcham"), _sizeCombo));
        rowA.Children.Add(Inline("", _customSizePanel));
        rowA.Children.Add(Inline(T("Сколько на товар", "Ар бир товарга канча", "Labels per product", "Ürün başına etiket", "Mahsulotga nechta"), _copiesModeCombo));
        rowA.Children.Add(Inline(T("Копий каждой", "Ар биринин көчүрмөсү", "Copies of each", "Her birinin kopyası", "Har birining nusxasi"), _copiesBox));
        _resetCopiesButton.Margin = new Thickness(0, 0, 14, 6);
        rowA.Children.Add(_resetCopiesButton);
        rowA.Children.Add(Inline(T("Высота штрих-кода, мм", "Штрих-код бийиктиги, мм", "Barcode height, mm", "Barkod yüksekliği, mm", "Shtrix-kod balandligi, mm"),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _barHeightBox, _barDotsHint } }));
        rowA.Children.Add(Inline(T("Толщина штриха", "Сызык калыңдыгы", "Bar thickness", "Çizgi kalınlığı", "Chiziq qalinligi"), _thicknessCombo));
        rowA.Children.Add(Inline(T("Формат кода (размеры)", "Код форматы (өлчөмдөр)", "Code format (sizes)", "Kod biçimi (bedenler)", "Kod formati (o'lchamlar)"), _codeModeCombo));

        var rowB = new WrapPanel { Orientation = Orientation.Horizontal };
        var showCaption = new ThemedText("NurFontCaption") { Text = T("Отображать на этикетке:", "Этикеткада көрсөтүү:", "Show on the label:", "Etikette göster:", "Yorliqda ko'rsatish:"), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        Use(showCaption, TextBlock.ForegroundProperty, "BrushTextSoft");
        rowB.Children.Add(showCaption);
        foreach (var c in new[] { _showName, _showPrice, _showBarcode, _showDigits, _showSku, _showUnit, _showStore, _showPlu, _pluBarcode })
        {
            c.Margin = new Thickness(0, 0, 12, 0);
            rowB.Children.Add(c);
        }

        var rowC = new WrapPanel { Orientation = Orientation.Horizontal };
        _printerChip.Margin = new Thickness(0, 0, 8, 6);
        _printerChip.VerticalAlignment = VerticalAlignment.Center;
        _printerCombo.Margin = new Thickness(0, 0, 8, 6);
        refreshPrinters.Margin = new Thickness(0, 0, 8, 6);
        testPrint.Margin = new Thickness(0, 0, 8, 6);
        editorButton.Margin = new Thickness(0, 0, 8, 6);
        autoButton.Margin = new Thickness(0, 0, 8, 6);
        foreach (var c in new Control[] { _printerChip, _printerCombo, refreshPrinters, testPrint, editorButton })
            rowC.Children.Add(c);

        _previewCard = new Border { Padding = new Thickness(8), CornerRadius = new CornerRadius(10), Width = 170, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        Use(_previewCard, Border.BackgroundProperty, "BrushInputAlt");
        _previewCard.Child = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new Border { Background = Brushes.White, Height = 92, Child = _previewImage, BoxShadow = BoxShadows.Parse("0 2 8 0 #22000000") },
                _previewCaption,
                _previewDots,
            },
        };

        _settingsBody = new StackPanel { Spacing = 2, Children = { rowA, rowB, _barHeightHint, BuildTagSetupRow(), rowC, BuildPrinterSetupBlock(), BuildPresetsRow() } }; // 2026-11-19: тип штрихкода, шрифт, размер текста; «Мои шаблоны»
        var settingsLeft = new StackPanel { Children = { BuildSideTitle(), _settingsSummary, _settingsBody } };
        _settingsLeft = settingsLeft;
        var settingsGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        // 2026-11-11: настройки этикетки в прокручиваемой рамке с предельной высотой (во вкладке — не больше половины высоты вкладки): раскрытые настройки больше не съедают всю высоту, и список карточек остаётся
        var settingsScroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        settingsGrid.Children.Add(settingsLeft);
        Grid.SetColumn(_previewCard, 1);
        settingsGrid.Children.Add(_previewCard);
        _settingsCard = new Border { Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 8), Child = settingsGrid };
        _settingsGrid = settingsGrid;
        _settingsScroll = settingsScroll;
        Use(_settingsCard, Border.BackgroundProperty, "BrushPanel");
        Use(_settingsCard, Border.BorderBrushProperty, "BrushBorder");

        // ---- полоса выбора
        _selectionText = new ThemedText("NurFontBody") { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        Use(_selectionText, TextBlock.ForegroundProperty, "BrushText");
        _selectPageButton = Ghost("");
        _selectPageButton.Click += (_, _) => SelectPage();
        _selectFoundButton = Ghost("");
        _selectFoundButton.Click += (_, _) => SelectFound();
        _clearButton = Ghost("");
        _clearButton.Click += (_, _) => ClearSelection();
        _a4Button = Ghost("");
        _a4Button.Content = ButtonWithIcon("printer-outline", T("Печать на A4", "A4 басуу", "Print on A4", "A4'e yazdır", "A4 ga chop etish"));
        _a4Button.Click += async (_, _) => await OpenA4Async().ConfigureAwait(true);
        _printButton = new Button { Height = 46, Padding = new Thickness(18, 0), CornerRadius = new CornerRadius(12), FontWeight = FontWeight.Bold, FontSize = 14, Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        _printButton.Classes.Add("sec-primary");
        _printButton.Click += async (_, _) => await PrintSelectedAsync().ConfigureAwait(true);
        var selButtons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        // 2026-11-11: у кнопок панели постоянная наименьшая ширина — подписи «На странице» ↔ «Выбрать все на странице» не дёргают панель.
        _selectPageButton.MinWidth = 120;
        _selectFoundButton.MinWidth = 140;
        _clearButton.MinWidth = 84;
        _a4Button.MinWidth = 140;
        _printButton.MinWidth = 150;
        // 2026-11-12: «Сгенерировать штрихкоды (N)» (+ «Распечатать созданные», «Скопировать журнал» после прохода) — первыми на панели выбора (BarcodePrintWindow.Generate.cs)
        foreach (var g in BuildGenerateButtons())
        {
            g.Margin = new Thickness(8, 0, 0, 0);
            selButtons.Children.Add(g);
        }
        foreach (var b in new[] { _selectPageButton, _selectFoundButton, _clearButton, _a4Button, _printButton })
        {
            b.Margin = new Thickness(8, 0, 0, 0);
            selButtons.Children.Add(b);
        }
        _settingsToggle.Margin = new Thickness(0, 0, 12, 0);
        var selGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        selGrid.Children.Add(_settingsToggle);
        Grid.SetColumn(_selectionText, 1);
        selGrid.Children.Add(_selectionText);
        Grid.SetColumn(selButtons, 2);
        selGrid.Children.Add(selButtons);
        var selBar = new Border { Padding = new Thickness(10, 4), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 8), Child = selGrid };
        Use(selBar, Border.BackgroundProperty, "BrushPanel");
        Use(selBar, Border.BorderBrushProperty, "BrushBorder");

        // ---- сетка карточек и подвал страниц
        _cardsPanel = new WrapPanel { Orientation = Orientation.Horizontal };
        _scroll = new ScrollViewer { Content = _cardsPanel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _scroll.SizeChanged += (_, e) => LayoutCards(e.NewSize.Width);
        // 2026-11-11: первая раскладка: как только у списка появилась настоящая ширина — колонки по ней (до этого карточки строились по запасной ширине)
        EventHandler? firstLayout = null;
        firstLayout = (_, _) =>
        {
            if (_scroll.Bounds.Width <= 0)
                return;
            _scroll.LayoutUpdated -= firstLayout;
            LayoutCards(_scroll.Bounds.Width);
        };
        _scroll.LayoutUpdated += firstLayout;
        // 2026-11-11: после смены ширины самой вкладки (до или без смены ширины списка) колонки пересчитываются по ней же
        SizeChanged += (_, e) => { if (e.WidthChanged) LayoutCards(_scroll.Bounds.Width > 0 ? _scroll.Bounds.Width : e.NewSize.Width); };
        _emptyText = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(24, 60, 24, 0), IsVisible = false, IsHitTestVisible = false };
        Use(_emptyText, TextBlock.ForegroundProperty, "BrushTextSoft");
        // 2026-11-11: список карточек не даёт родителю желаемой ширины (WidthFreeHost) — раньше ширина ряда карточек (колонки × ширина) становилась желаемой шириной вкладки,
        // и обёртка масштаба раздела (LayoutTransformControl) сужала/раздувала всю область ступенями (видео «у.mp4»).
        // 2026-12-11 (фото владельца: «Ничего не найдено» после «Обновить» — каталог есть, а запомненный с прошлого раза фильтр скрыл всё): кнопка снять все фильтры прямо под текстом.
        _emptyResetButton = Ghost(T("Показать все товары", "Бардык товарларды көрсөтүү", "Show all products", "Tüm ürünleri göster", "Barcha mahsulotlarni ko'rsatish"));
        _emptyResetButton.MinHeight = 44;
        _emptyResetButton.HorizontalAlignment = HorizontalAlignment.Center;
        _emptyResetButton.VerticalAlignment = VerticalAlignment.Top;
        _emptyResetButton.Margin = new Thickness(24, 130, 24, 0);
        _emptyResetButton.IsVisible = false;
        _emptyResetButton.Click += (_, _) => ResetAllFilters();
        var gridHost = new WidthFreeHost { Child = new Grid { Children = { _scroll, _emptyText, _emptyResetButton } } };

        _prevButton = Ghost("‹");
        _prevButton.MinWidth = 52;
        _prevButton.Click += (_, _) => GoToPage(_page - 1);
        Avalonia.Automation.AutomationProperties.SetName(_prevButton, T("Назад", "Артка", "Back", "Geri", "Orqaga"));
        _nextButton = Ghost("›");
        _nextButton.MinWidth = 52;
        _nextButton.Click += (_, _) => GoToPage(_page + 1);
        Avalonia.Automation.AutomationProperties.SetName(_nextButton, T("Вперёд", "Алга", "Next", "İleri", "Oldinga"));
        _pagerText = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0) };
        Use(_pagerText, TextBlock.ForegroundProperty, "BrushTextSoft");
        _status = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520 };
        Use(_status, TextBlock.ForegroundProperty, "BrushTextSoft");
        _progress = new ProgressBar { Width = 140, Height = 8, IsVisible = false, Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
        _cancelPrintButton = Ghost(T("Отмена печати", "Басууну токтотуу", "Cancel printing", "Yazdırmayı iptal et", "Chop etishni bekor qilish"));
        _cancelPrintButton.IsVisible = false;
        _cancelPrintButton.Click += (_, _) => { _printCts?.Cancel(); _genCts?.Cancel(); _cancelPrintButton.IsEnabled = false; };

        // Страницы и состояние — в подвале слева (на 1024×600 так больше места карточкам).
        var hint = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, MinWidth = 150 };
        hint.Children.Add(_prevButton);
        hint.Children.Add(_pagerText);
        hint.Children.Add(_nextButton);
        hint.Children.Add(_progress);
        hint.Children.Add(_cancelPrintButton);
        hint.Children.Add(_status);
        // 2026-12-07 (владелец: «почему массовая печать ценников открывает другое и другой редактор! где единый редактор? где шаблоны!»): окно «Массовая печать ценников»
        // убрано — его виды (Простой / Со штрихкодом / Акция / Подробный / QR / Хозтовары) стали готовыми шаблонами единого редактора; кнопка ведёт в режим «Шаблоны».
        var legacy = Ghost(T("Шаблоны ценников…", "Баа белгилеринин шаблондору…", "Price tag templates…", "Fiyat etiketi şablonları…", "Narx yorliqlari shablonlari…"));
        ToolTip.SetTip(legacy, T("Готовые и свои шаблоны ценников и этикеток: простой, подробный, с QR, с акцией — единый редактор", "Даяр жана өз баа белгилеринин жана этикеткалардын шаблондору: жөнөкөй, толук, QR менен, акция менен — бирдиктүү редактор",
            "Ready and your own price tag and label templates: simple, detailed, with QR, promo — the single editor", "Hazır ve kendi fiyat etiketi ve etiket şablonlarınız: basit, ayrıntılı, QR'lı, kampanyalı — tek düzenleyici", "Tayyor va o'z narx yorlig'i va yorliq shablonlari: oddiy, batafsil, QR bilan, aksiya bilan — yagona muharrir"));
        legacy.Click += (_, _) => OpenTemplatesRequested?.Invoke();
        legacy.IsVisible = embedded; // отдельное окно без вкладки «Шаблоны» — кнопка скрыта
        HintBar = hint;
        TemplatesButton = legacy;

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*") };
        Grid.SetRow(_settingsCard, 1);
        Grid.SetRow(selBar, 2);
        Grid.SetRow(gridHost, 3);
        if (embedded)
        {
            _kindFilter.Changed += () => ApplyFilter();
            _kindFilter.Margin = new Thickness(0, 0, 0, 2);
            _kindHost = new StackPanel { Children = { toolbar, _kindFilter } };
            root.Children.Add(_kindHost); // 2026-12-07: фильтры как в складе — под строкой поиска
        }
        else
            root.Children.Add(toolbar);
        root.Children.Add(_settingsCard);
        root.Children.Add(selBar);
        root.Children.Add(gridHost);

        if (embedded)
        {
            // 2026-11-11: вкладка/раздел — без ModalShell: внизу строка «страницы и состояние слева, „Виды ценников…“ справа».
            var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 8, 0, 0) }; // 2026-11-22: колонка 1 — «Список / Плитки» на низком окне (ApplyListModes)
            _bottomBar = bottom;
            bottom.Children.Add(hint);
            legacy.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(legacy, 2);
            bottom.Children.Add(legacy);
            Grid.SetRow(bottom, 4);
            root.RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto");
            root.Children.Add(bottom);
        }
        _rootGrid = root;
        Content = root;

        // ---- обработчики настроек (после сборки всех элементов)
        _sizeCombo.SelectedIndex = FindPresetIndex();
        _sizeCombo.SelectionChanged += SizeCombo_SelectionChanged;
        _widthBox.ValueChanged += (_, _) => CustomSize_Changed();
        _heightBox.ValueChanged += (_, _) => CustomSize_Changed();
        _copiesBox.ValueChanged += (_, _) => DefaultCopies_Changed();
        _copiesModeCombo.SelectionChanged += (_, _) => CopiesMode_Changed();
        _resetCopiesButton.Click += (_, _) => ResetItemCopies();
        _showName.IsCheckedChanged += (_, _) => FlagChanged(() => _template.ProductName.Enabled = _showName.IsChecked == true, relayout: true);
        _showPrice.IsCheckedChanged += (_, _) => FlagChanged(() => _template.Price.Enabled = _showPrice.IsChecked == true, relayout: true);
        _showBarcode.IsCheckedChanged += (_, _) => FlagChanged(() => _template.Barcode.Enabled = _showBarcode.IsChecked == true, relayout: true, barcodeToggled: true);
        _showDigits.IsCheckedChanged += (_, _) => FlagChanged(() => _template.BarcodeShowDigits = _showDigits.IsChecked == true, relayout: false);
        _showSku.IsCheckedChanged += (_, _) => FlagChanged(() => _template.Sku.Enabled = _showSku.IsChecked == true, relayout: true);
        _showUnit.IsCheckedChanged += (_, _) => FlagChanged(() => _template.Unit.Enabled = _showUnit.IsChecked == true, relayout: true);
        _showStore.IsCheckedChanged += (_, _) => FlagChanged(() => _template.StoreName.Enabled = _showStore.IsChecked == true, relayout: true);
        _showPlu.IsCheckedChanged += (_, _) => FlagChanged(() => _template.PluBand = _showPlu.IsChecked == true, relayout: false); // 2026-12-04: раскладку не меняет — полоса добавляется при рисовании
        _pluBarcode.IsCheckedChanged += (_, _) => PluBarcodeChanged();
        _barHeightBox.ValueChanged += (_, _) =>
        {
            if (_init)
                return;
            _barPx = BarPxFromBox();
            Relayout();
        };
        _thicknessCombo.SelectionChanged += (_, _) =>
        {
            if (_init || _thicknessCombo.SelectedIndex < 0)
                return;
            _template.BarcodeModuleDots = _thicknessCombo.SelectedIndex; // 0 — авто, 1…4 — точек на модуль
            TemplateChanged();
            if (BarcodeLabelService.DescribeThinBarsLimit("4870145004807", _template) is { } thin) // 2026-11-27: «1 (тонкий)» — штрихкод узкий, предупредить сразу
                SetStatus(thin);
        };

        _codeModeCombo.SelectionChanged += (_, _) =>
        {
            if (_init || _codeModeCombo.SelectedIndex < 0)
                return;
            SchedulePreview();
            // 2026-11-06: QR на этой этикетке слишком мелкий — предупреждаем сразу, а не при печати.
            if (CodeMode == LabelCodeMode.Qr && LabelCodeModes.QrSizeProblem(_template, "4870145004807") is { } qrProblem)
                SetStatus(qrProblem);
        };

        _liveTimer.Tick += (_, _) => { _ = RefreshLiveStatusAsync(); UpdateGenerateUi(); }; // 2026-11-12 (Л-26): связь вернулась / право изменилось — кнопка генерации пересчитывается
        // 2026-11-11: было Window.Opened / Closed / Closing — теперь элемент: показ = подключение к дереву, закрытие = отключение (вкладка при переключении тоже отключается).
        var shownOnce = false;
        AttachedToVisualTree += (_, _) =>
        {
            _liveTimer.Start();
            // 2026-11-19: высота окна меняется без изменения размера самой вкладки (оболочка владельца подгоняет окно после первой раскладки, смена масштаба) — боковая панель и пороги
            // пересчитываются и по размеру окна, иначе вид зависел от порядка событий (после «90 → 100 → 90 %» раскладка отличалась от исходной).
            if (_embedded && TopLevel.GetTopLevel(this) is { } host && !ReferenceEquals(host, _sizeHost))
            {
                if (_sizeHost is not null)
                    _sizeHost.PropertyChanged -= HostSizeChanged;
                _sizeHost = host;
                host.PropertyChanged += HostSizeChanged;
            }
            if (!shownOnce || !_printersLoaded)
                _ = LoadPrintersAsync();
            if (!shownOnce)
                _status.Text = _presetNote ?? "";
            else if (_embedded)
                ApplyFilter(keepPage: true); // вернулись на вкладку: товары и остатки могли поменяться; страница остаётся
            var first = !shownOnce;
            shownOnce = true;
            if (!first)
                return;
            // На низком экране (1024×600) настройки свёрнуты в одну строку — карточкам остаётся место; высота известна после подгонки окна под экран.
            Dispatcher.UIThread.Post(() =>
            {
                SetSettingsOpen(_settings.SettingsOpen ?? (TopLevel.GetTopLevel(this)?.ClientSize.Height ?? 0) >= 840); // 2026-11-11: по высоте окна, а не вкладки (высота вкладки на первом проходе раскладки могла быть любой)
                _settingsUserOpen = _settingsBody.IsVisible;
                if (_embedded)
                    FitSettingsToHeight(Bounds.Height);
            });
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _liveTimer.Stop();
            if (_sizeHost is not null)
                _sizeHost.PropertyChanged -= HostSizeChanged;
            _sizeHost = null;
            if (_embedded)
                SaveState(); // окно сохраняет при закрытии само (Closing у BarcodePrintWindow)
        };
        SizeChanged += (_, e) =>
        {
            // 2026-11-11: пороги с запасом (гистерезис): включается ниже 1100/1400, выключается выше 1180/1480 — на самом пороге режим не мигает.
            // 2026-11-19 («Неудобства от владельца», п. 11): на широкой вкладке настройки ценника — постоянная панель справа с крупным предпросмотром (BarcodePrintWindow.TagSetup.cs);
            // ширина списка товаров для порогов ниже считается без неё.
            ApplySideLayout(e.NewSize.Width);
            if (_embedded && e.HeightChanged)
                FitSettingsToHeight(e.NewSize.Height);
            ApplyListModes(e.NewSize.Width);
        };
        _init = false;

        SetSettingsOpen(true, initial: true);
        UpdatePrinterChip();
        UpdateSummary();
        UpdateBarDots();
        if (restoreLast)
            RestoreLast();
        ApplyFilter();
        if (restoreLast && _filter != BarcodeFilter.WithProblems && _settings.LastPage > 0)
            GoToPage(_settings.LastPage);
        RefreshPreview();
    }

    private TopLevel? _sizeHost;

    private void HostSizeChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // 2026-11-19: по имени — в Android-оболочке окна нет ClientSizeProperty (CS0117)
        if (e.Property.Name is not "ClientSize" || Bounds.Width <= 0)
            return;
        ApplySideLayout(Bounds.Width);
        ApplyListModes(Bounds.Width);
    }

    /// <summary>Порог узкой панели инструментов и компактных подписей по ширине списка товаров (без боковой панели настроек ценника).</summary>
    private void ApplyListModes(double width)
    {
        var listWidth = Math.Max(0, width - (_sideMode ? SidePanelWidth + 12 : 0));
        // 2026-11-22: в панели появился переключатель «Список / Плитки» (+190 px) — в одну строку всё помещается только от 1500 px ширины списка (полные подписи фильтров), ниже — две строки (поиск · сканер · вид / фильтры · категория).
        // На низком окне (1024×600) вторая строка отняла бы у списка высоту — там прежний порог 900 px, а переключатель сжимается до значков «☰ ▦».
        // На низком окне порог без гистерезиса 900/960: первый вызов приходит при ещё высоком размере окна (768) и включал «две строки», а 960 потом не давал их выключить при ширине 944 — список терял 38 px.
        var lowWindow = (TopLevel.GetTopLevel(this)?.ClientSize.Height ?? 0) is > 0 and < 700;
        // 2026-11-27: без гистерезиса 1500/1560 — listWidth считается по ширине всей вкладки и не зависит от режима панели, а гистерезис делал раскладку зависимой от пути
        // (масштаб 90→100→90 % на 1505 px оставлял две строки; LayoutStabilityTests «Склад» владельца 1900×1060 краснел).
        ApplyTightToolbar(lowWindow ? width < 900 : listWidth < 1500);
        // 2026-11-26 (экран 800×600): во второй строке сегмент фильтров был ограничен первой колонкой (~340 px, шире него кнопка «Сканы» торчала наружу), а «Категория» стояла в колонке
        // сканера и налезала на «Сканы» на 48–73 px. На ширине < 900: сегмент — слева по своей ширине на всю строку, «Категория» — справа в той же строке (вместе ≈ 620 px из 744), не пересекаются.
        // Шире 900 — как раньше (сегмент в первой колонке, категория в колонках сканера).
        var veryNarrow = _tightToolbar && width < 900;
        Grid.SetColumnSpan(_filterSegmentCtl, veryNarrow ? 3 : 1); // сегмент по стилю sec-segment прижат влево и занимает ширину по содержимому
        if (_tightToolbar)
        {
            Grid.SetColumn(_categoryCombo, veryNarrow ? 0 : 1);
            Grid.SetColumnSpan(_categoryCombo, veryNarrow ? 3 : 2);
            _categoryCombo.HorizontalAlignment = veryNarrow ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }
        // 2026-11-22: на низком окне вкладки переключатель — в нижней строке (рядом с «Виды ценников…», её высота уже занята): в панели инструментов на 1024 px он сжимал поиск до 64–104 px.
        PlaceViewToggle(lowWindow && _bottomBar != null);
        PlaceKindFilter(lowWindow && _bottomBar != null);
        SetViewToggleCompact(lowWindow);
        // 2026-11-20: порог без гистерезиса 1100/1180 — на ширине внутри окна режим зависел от пути (после «масштаб 90→100→90 %» подписи были другими, чем при открытии); режим — функция только ширины
        // 2026-11-20: во вкладке без боковой панели короткие подписи и ниже SideOnWidth — иначе при расширении режим мигал бы Т→Ф (1100) → Т (панель включилась, список 888) → Ф (список 1100): 3 раза за проход, а на 1100–1240 поиск ужимался до ~90 px
        ApplyToolbarWidth(listWidth < (_embedded && !_sideMode ? SideOnNow : 1100)); // узкая вкладка «Штрихкоды» (1024) — короткие подписи, поиску остаётся место
        var c = _compact ? listWidth < 1480 : listWidth < 1400;
        if (c == _compact)
            return;
        _compact = c;
        ApplyTexts();
    }
}
