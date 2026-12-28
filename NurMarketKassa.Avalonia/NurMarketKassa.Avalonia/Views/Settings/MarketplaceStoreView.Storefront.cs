using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

// 2026-10-23: витрина Маркетплейса (поиск, чипы, ряды, плитки, значок) — часть MarketplaceStoreView.
// 2026-10-23, ТЗ «Маркетплейс — редизайн и медиа» (П-2): переработана — одна строка «поиск + чипы», тёмный баннер «Рекомендуем»
// (MarketplaceHero), ряды по задачам (MarketplaceGroup), крупные плитки с векторными значками (MarketplaceIcons) и меткой «НОВОЕ»,
// стрелки ‹ › у рядов, состояния «загрузка» и «ничего не найдено».
public sealed partial class MarketplaceStoreView
{
    // Размеры плиток (ТЗ 3.2/3.3): широкая витрина (от 1100 px) и узкая (1024×600).
    private const double WideBreakpoint = 1100;
    private const double TileGap = 12;

    private readonly ContentControl _list = new();
    private readonly TextBox _search = new();
    // 2026-12-18: чипы разделов переносятся на следующую строку (раньше — полоса прокрутки, на 1000 px последний чип обрезался: «Т…»).
    private readonly WrapPanel _chips = new() { Orientation = Orientation.Horizontal }; // промежутки — отступы чипов (в этой версии Avalonia у WrapPanel нет ItemSpacing)
    private readonly Grid _searchBox = new();

    // Группа, выбранная чипом (Продажи / Склад / …); виды и темы идут через _filter, чтобы работал внешний SetFilter().
    private MarketplaceGroup? _groupChip;

    // 2026-12-18 (владелец: «в Маркетплейс в Функции добавь фильтр»): панель под строкой поиска — состояние (Все / Установленные / Не установленные / Бесплатные / Платные) и раздел.
    // Действует в списке «Функции» (MarketplaceFilter.Features) вместе со строкой поиска; в памяти окна, между запусками не сохраняется (как остальные чипы витрины).
    // 2026-12-18: панель компактнее — чипы ниже (34 px вместо 40) и теснее, список разделов в той же строке; запас снизу 8 вместо 12.
    private readonly WrapPanel _featPanel = new() { Orientation = Orientation.Horizontal, IsVisible = false, Margin = new Thickness(0, 0, 0, 2) }; // + нижний отступ чипов 6 = 8
    // 2026-12-18: выбранное состояние помнится до закрытия программы (статическое поле, в настройки не пишется): при переходе между вкладками и повторном открытии окна фильтр не сбрасывается.
    // «Без доплаты / Платные / Не установленные» есть только на вкладке «Функции» — на остальных вкладках действуют «Все / Установленные», а прочее выбранное там читается как «Все» (значение при этом не теряется).
    private static FeatureStatusFilter s_featStatus = FeatureStatusFilter.All;
    private FeatureStatusFilter _featStatus
    {
        get => _filter == MarketplaceFilter.Features || s_featStatus is FeatureStatusFilter.All or FeatureStatusFilter.Installed ? s_featStatus : FeatureStatusFilter.All;
        set => s_featStatus = value;
    }
    private MarketplaceGroup? _featGroup;

    /// <summary>2026-12-18, для проверок: забыть запомненное состояние фильтра (оно живёт, пока работает программа).</summary>
    public static void ResetRememberedStatusForTests() => s_featStatus = FeatureStatusFilter.All;

    /// <summary>Для проверок: панель фильтра «Функции».</summary>
    public WrapPanel FeaturePanelForTest => _featPanel;

    /// <summary>2026-12-18, для проверок: ряд чипов разделов (переносится, не обрезается).</summary>
    public WrapPanel ChipsPanelForTest => _chips;
    // Узкая витрина: плитка 160×168, баннер 156 без снимка. Определяется по ширине самой витрины.
    private bool _narrow;

    // Имя группы в строке под названием плитки — только в сетке фильтра/поиска на широкой витрине (в ряду группа и так в заголовке).
    private bool _tileShowsGroup;

    private double TileWidth => _narrow ? 160 : 188;
    private double TileHeight => _narrow ? 224 : 232; // 2026-11-26: +48 px — под названием короткая фраза «что делает» (до трёх строк), раньше было только «Функция» и цена
    private double TileIconSize => _narrow ? 48 : 56;

    // ------------------------------------------------------------------ витрина

    private void BuildStorefrontShell()
    {
        _search.Watermark = SearchWatermarkLong();
        _search.Height = 40;
        _search.MinHeight = 40;
        _search.VerticalContentAlignment = VerticalAlignment.Center;
        _search.Padding = new Thickness(36, 0, 12, 0);
        _search.CornerRadius = new CornerRadius(20);
        Avalonia.Automation.AutomationProperties.SetName(_search, _search.Watermark);
        _search.TextChanged += (_, _) =>
        {
            var q = _search.Text ?? "";
            if (q == _query)
                return;
            _query = q;
            RenderList();
        };

        var searchIcon = new PathIcon
        {
            Width = 16,
            Height = 16,
            Margin = new Thickness(14, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        if (Application.Current?.TryFindResource("IconSearch", out var geo) == true)
            searchIcon.Data = geo as Geometry;
        searchIcon.Bind(PathIcon.ForegroundProperty, searchIcon.GetResourceObservable("BrushTextSoft"));
        _searchBox.Width = 340;
        _searchBox.Children.Add(_search);
        _searchBox.Children.Add(searchIcon);

        // 2026-12-18: строка «поиск + чипы» — Auto по высоте: чипы переносятся на вторую строку, а не прячутся за краем окна. Поле поиска не растягивается (Width 240/340) и не сжимается.
        _chips.Margin = new Thickness(8, 0, 0, -8); // нижний минус гасит нижний отступ последней строки чипов (8)
        _chips.VerticalAlignment = VerticalAlignment.Top;
        _searchBox.VerticalAlignment = VerticalAlignment.Top;
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 0, 0, 12), MinHeight = 40 };
        top.Children.Add(_searchBox);
        Grid.SetColumn(_chips, 1);
        top.Children.Add(_chips);

        var shell = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*") }; // 2026-11-26: строка 1 — полоса «Ваш тариф» (TariffStrip), только у владельца; 2026-12-18: строка 2 — панель фильтра «Функции»
        shell.Children.Add(top);
        Grid.SetRow(_featPanel, 2);
        shell.Children.Add(_featPanel);
        Grid.SetRow(_list, 3);
        shell.Children.Add(_list);
        _storefront = shell;

        // Витрина подстраивается под ширину: на 1024×600 — узкий вид (плитки 160×168, баннер 156 без снимка).
        SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width > 0 && e.NewSize.Width < WideBreakpoint;
            if (narrow == _narrow)
                return;
            _narrow = narrow;
            _searchBox.Width = narrow ? 220 : 340;
            // 2026-11-20: обход кассы — в узком виде подсказка «Поиск функций, тем и видов кассы» обрезалась на полуслове: берём короткую.
            // 2026-12-18: и «Поиск функций и тем» на 1000 px не влезало (ky/uz длиннее) — в узком виде просто «Поиск» (полное имя поля — для чтеца экрана).
            _search.Watermark = narrow ? SearchWatermarkShort() : SearchWatermarkLong();
            if (_openId == null && _items.Count > 0)
                RenderList();
        };
    }

    private Grid? _storefront;

    private static string SearchWatermarkLong() => Tr.T("Поиск функций, тем и видов кассы", "Функцияларды, темаларды жана касса көрүнүштөрүн издөө",
        "Search features, themes and till layouts", "Özellik, tema ve kasa görünümü ara", "Funksiya, mavzu va kassa ko'rinishlarini qidirish");

    private static string SearchWatermarkShort() => Tr.T("Поиск", "Издөө", "Search", "Ara", "Qidirish");

    /// <summary>2026-11-26: откуда полоса «Ваш тариф» берёт расчёт у сервера; по умолчанию — TariffApi программы, нет сервисов (проверки без хоста) — полосы нет. Для проверок подменяется.</summary>
    public Func<ITariffApi?> TariffApiProvider { get; set; } = () =>
    {
        try { return App.GetRequiredService<TariffApi>(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    };

    private TariffStrip? _tariffStrip;
    private ITariffApi? _stripApi;

    /// <summary>Полоса «Ваш тариф · Собрать тариф «Своё»» над витриной — владельцу; остальным (кассир, админ) её нет.</summary>
    public TariffStrip? TariffStripForTest => _tariffStrip;

    private void EnsureTariffStrip()
    {
        if (_storefront is null)
            return;
        var api = TariffDraft.CanBuild ? TariffApiProvider() : null;
        if (api is null)
        {
            if (_tariffStrip is not null)
            {
                _storefront.Children.Remove(_tariffStrip);
                _tariffStrip = null;
                _stripApi = null;
            }
            return;
        }
        if (_tariffStrip is not null && ReferenceEquals(_stripApi, api))
            return;
        if (_tariffStrip is not null)
            _storefront.Children.Remove(_tariffStrip); // источник расчёта сменили (проверки, другой клиент API) — полоса пересоздаётся
        _stripApi = api;
        _tariffStrip = new TariffStrip(api);
        Grid.SetRow(_tariffStrip, 1);
        _storefront.Children.Add(_tariffStrip);
    }

    private void ShowStorefront()
    {
        _openId = null;
        _tariffModeShown = TariffDraft.Active;
        EnsureTariffStrip();
        // Внешний SetFilter(Features/Layouts/Themes) сбрасывает выбор группы: группа действует только при фильтре «Все».
        if (_filter != MarketplaceFilter.All)
            _groupChip = null;
        BuildChips();
        RenderList();
        _page.Content = _storefront;
    }

    private void BuildChips()
    {
        _chips.Children.Clear();
        void Add(string label, bool active, Action click)
        {
            var chip = new Button { Content = label, Margin = new Thickness(8, 0, 0, 8) };
            chip.Classes.Add("mp-chip");
            chip.Classes.Set("active", active);
            chip.Click += (_, _) =>
            {
                click();
                BuildChips();
                RenderList();
            };
            _chips.Children.Add(chip);
        }

        void Group(MarketplaceGroup g)
        {
            if (_items.Any(i => i.Group == g))
                Add(GroupChip(g), _filter == MarketplaceFilter.All && _groupChip == g, () => ApplyGroup(g));
        }

        Add(Tr.T("Все", "Баары", "All", "Tümü", "Hammasi"), _filter == MarketplaceFilter.All && _groupChip == null,
            () => { _filter = MarketplaceFilter.All; _groupChip = null; });
        // 2026-12-18: «Функции» — постоянный чип (раньше появлялся, только когда раздел открыт извне): список одних функций с панелью фильтра под поиском (BuildFeaturePanel).
        Add(Tr.T("Функции", "Функциялар", "Features", "Özellikler", "Funksiyalar"), _filter == MarketplaceFilter.Features,
            () => { _filter = MarketplaceFilter.Features; _groupChip = null; });
        Group(MarketplaceGroup.Sales);
        Group(MarketplaceGroup.Warehouse);
        Group(MarketplaceGroup.Owner);
        Group(MarketplaceGroup.Packs);
        Add(GroupChip(MarketplaceGroup.Layouts), _filter == MarketplaceFilter.Layouts, () => ApplyGroup(MarketplaceGroup.Layouts));
        Add(GroupChip(MarketplaceGroup.Themes), _filter == MarketplaceFilter.Themes, () => ApplyGroup(MarketplaceGroup.Themes));
        // 2026-12-18: фильтр на всех вкладках (владелец)
        BuildFeaturePanel();
    }

    /// <summary>2026-12-18: панель фильтра состояния на всех вкладках; выпадающий список разделов — только в «Функциях».</summary>
    private void BuildFeaturePanel()
    {
        _featPanel.Children.Clear();
        _featPanel.IsVisible = true; // 2026-12-18: фильтр на всех вкладках (владелец)
        var groups = MarketplaceFeatureFilter.Groups(_items);
        if (_featGroup is { } current && !groups.Contains(current))
            _featGroup = null;

        void Chip(string label, FeatureStatusFilter status)
        {
            var chip = new Button { Content = label, MinHeight = 40, Padding = new Thickness(14, 0), Margin = new Thickness(0, 0, 6, 6) }; // 2026-12-18: отступ чуть компактнее обычного (14 вместо 16); высота 40 — цель нажатия не меньше (дизайн-проверка)
            chip.Classes.Add("mp-chip");
            chip.Classes.Set("active", _featStatus == status);
            chip.Click += (_, _) =>
            {
                _featStatus = status;
                BuildFeaturePanel();
                RenderList();
            };
            _featPanel.Children.Add(chip);
        }
        Chip(Tr.T("Все", "Баары", "All", "Tümü", "Hammasi"), FeatureStatusFilter.All);
        Chip(Tr.T("Установленные", "Орнотулгандар", "Installed", "Yüklenenler", "O'rnatilganlar"), FeatureStatusFilter.Installed);
        // 2026-12-18: вне «Функций» (виды, темы, «Все», разделы) «Не установленные / Без доплаты / Платные» не нужны — остаются «Все / Установленные».
        if (_filter != MarketplaceFilter.Features) // 2026-12-18: фильтр на всех вкладках (владелец)
            return;
        Chip(Tr.T("Не установленные", "Орнотулбагандар", "Not installed", "Yüklenmeyenler", "O'rnatilmaganlar"), FeatureStatusFilter.NotInstalled);
        // 2026-12-18: «Бесплатные» → «Без доплаты»: сюда входит и то, что «Входит в ваш тариф» (отбор по цене не менялся).
        Chip(Tr.T("Без доплаты", "Кошумча төлөмсүз", "No extra charge", "Ek ücretsiz", "Qo'shimcha to'lovsiz"), FeatureStatusFilter.Free);
        Chip(Tr.T("Платные", "Акылуулар", "Paid", "Ücretliler", "Pullilar"), FeatureStatusFilter.Paid);

        var all = Tr.T("Все разделы", "Бардык бөлүмдөр", "All sections", "Tüm bölümler", "Barcha bo'limlar");
        var names = new List<string> { all };
        names.AddRange(groups.Select(GroupTitle));
        var combo = new ComboBox
        {
            ItemsSource = names,
            SelectedIndex = _featGroup is { } g ? groups.IndexOf(g) + 1 : 0,
            MinWidth = 200,
            MaxWidth = 320,
            MinHeight = 40, // 2026-12-18: как у чипов рядом
            Margin = new Thickness(0, 0, 6, 6),
            VerticalAlignment = VerticalAlignment.Top,
        };
        Avalonia.Automation.AutomationProperties.SetName(combo, Tr.T("Раздел", "Бөлүм", "Section", "Bölüm", "Bo'lim"));
        combo.SelectionChanged += (_, _) =>
        {
            var i = combo.SelectedIndex;
            var chosen = i > 0 && i <= groups.Count ? groups[i - 1] : (MarketplaceGroup?)null;
            if (chosen == _featGroup)
                return;
            _featGroup = chosen;
            RenderList();
        };
        _featPanel.Children.Add(combo);
    }

    /// <summary>2026-12-18: сбросить условия фильтра «Функции» (состояние, раздел, строка поиска); сам список «Функции» остаётся открытым.</summary>
    public void ResetFeatureFilter()
    {
        _featStatus = FeatureStatusFilter.All;
        _featGroup = null;
        _query = "";
        _search.Text = "";
        BuildFeaturePanel();
        RenderList();
    }

    /// <summary>Для проверок: выбрать состояние и раздел в панели «Функции» так же, как это делает владелец.</summary>
    public void SetFeatureFilterForTest(FeatureStatusFilter status, MarketplaceGroup? group)
    {
        _featStatus = status;
        _featGroup = group;
        BuildFeaturePanel();
        RenderList();
    }

    /// <summary>Показать только одну группу (чип или «Все N ›» у ряда). Виды и темы идут через прежние фильтры по виду элемента.</summary>
    private void ApplyGroup(MarketplaceGroup g)
    {
        switch (g)
        {
            case MarketplaceGroup.Layouts:
                _filter = MarketplaceFilter.Layouts;
                _groupChip = null;
                break;
            case MarketplaceGroup.Themes:
                _filter = MarketplaceFilter.Themes;
                _groupChip = null;
                break;
            default:
                _filter = MarketplaceFilter.All;
                _groupChip = g;
                break;
        }
    }

    private static string GroupTitle(MarketplaceGroup g) => g switch
    {
        MarketplaceGroup.Sales => Tr.T("Продажи и клиенты", "Сатуу жана кардарлар", "Sales and customers", "Satış ve müşteriler", "Savdo va mijozlar"),
        MarketplaceGroup.Warehouse => Tr.T("Склад и печать", "Кампа жана басып чыгаруу", "Stock and printing", "Depo ve yazdırma", "Ombor va chop etish"),
        MarketplaceGroup.Owner => Tr.T("Для владельца", "Ээси үчүн", "For the owner", "Sahibi için", "Egasi uchun"),
        MarketplaceGroup.Packs => Tr.T("Пакеты «Стандарта»", "«Стандарт» пакеттери", "“Standard” packs", "«Standart» paketleri", "«Standart» paketlari"),
        MarketplaceGroup.Layouts => Tr.T("Виды кассы", "Касса көрүнүштөрү", "Till layouts", "Kasa görünümleri", "Kassa ko'rinishlari"),
        MarketplaceGroup.Themes => Tr.T("Темы", "Темалар", "Themes", "Temalar", "Mavzular"),
        _ => Tr.T("Скоро", "Жакында", "Coming soon", "Yakında", "Tez orada"),
    };

    private static string GroupChip(MarketplaceGroup g) => g switch
    {
        MarketplaceGroup.Sales => Tr.T("Продажи", "Сатуу", "Sales", "Satış", "Savdo"),
        MarketplaceGroup.Warehouse => Tr.T("Склад и печать", "Кампа, басма", "Stock and print", "Depo ve baskı", "Ombor va chop"), // 2026-10-31: ky «Функция · Кампа жана басма» обрезалось — короче
        MarketplaceGroup.Owner => Tr.T("Владельцу", "Ээсине", "Owner", "Sahibine", "Egasiga"),
        MarketplaceGroup.Packs => Tr.T("Пакеты", "Пакеттер", "Packs", "Paketler", "Paketlar"),
        _ => GroupTitle(g),
    };

    private static bool IsPaidItem(MarketplaceItem i) => i.Price != null && !i.IsComingSoon;

    private bool PassesFilter(MarketplaceItem i) =>
        (_groupChip == null || i.Group == _groupChip) && (_filter switch
        {
            MarketplaceFilter.Features => MarketplaceFeatureFilter.Passes(i, null, _featStatus, _featGroup), // 2026-12-18: + состояние и раздел с панели фильтра (поиск — общий, в RenderList)
            MarketplaceFilter.Themes => i.Kind == MarketplaceKind.Theme,
            MarketplaceFilter.Layouts => i.Kind == MarketplaceKind.Layout,
            MarketplaceFilter.Paid => IsPaidItem(i),
            MarketplaceFilter.Installed => i.Status == MarketplaceStatus.Installed,
            _ => true,
        }) && (_filter == MarketplaceFilter.Features || MarketplaceFeatureFilter.PassesStatus(i, _featStatus)); // 2026-12-18: фильтр на всех вкладках (владелец)

    // ------------------------------------------------------------------ плитки порциями

    // 2026-12-13 (аудит 13.12, С-7): все ≈70 плиток строились сразу — витрина открывалась ≈0,5 с. Теперь плитки первого экрана
    // (столько плиток, сколько влезает в окно, и столько рядов, сколько видно по высоте) строятся сразу, остальные — порциями по кадрам (Dispatcher, Background), чтобы окно не «замирало».
    // Высота ряда резервируется (MinHeight), поэтому ничего не прыгает; итоговый вид тот же. Новый RenderList отменяет недостроенное.
    internal static bool ChunkedTiles = true; // для проверок: false — всё сразу
    private const double DefaultViewW = 1366, DefaultViewH = 768; // размер окна, пока вид ещё не раскладывался
    private const int FirstGridTiles = 30;      // плиток сразу в сетке фильтра/поиска
    private const double ChunkBudgetMs = 6;     // бюджет одной порции, мс (кадр 16 мс)

    private sealed class TileFeed
    {
        public required Panel Host;
        public required IReadOnlyList<MarketplaceItem> Items;
        public int Next;
        public bool ShowGroup;
        public Thickness? TileMargin;
    }

    private readonly Queue<TileFeed> _feeds = new();
    private int _feedGen;

    private void FeedTiles(TileFeed f, int max, double budgetMs = double.MaxValue)
    {
        var saved = _tileShowsGroup;
        _tileShowsGroup = f.ShowGroup;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            for (var n = 0; f.Next < f.Items.Count && n < max; n++, f.Next++)
            {
                if (n > 0 && sw.Elapsed.TotalMilliseconds > budgetMs)
                    break;
                var tile = BuildTile(f.Items[f.Next]);
                if (f.TileMargin is { } m)
                    tile.Margin = m;
                f.Host.Children.Add(tile);
            }
        }
        finally { _tileShowsGroup = saved; }
    }

    /// <summary>Первые <paramref name="firstCount"/> плиток — сразу, остальные ставятся в очередь на достройку.</summary>
    private void StartFeed(TileFeed feed, int firstCount)
    {
        if (!ChunkedTiles)
            firstCount = int.MaxValue;
        FeedTiles(feed, firstCount);
        if (feed.Next < feed.Items.Count)
            _feeds.Enqueue(feed);
    }

    private void ScheduleFeeds()
    {
        if (_feeds.Count == 0)
            return;
        var gen = _feedGen;
        void Tick()
        {
            if (gen != _feedGen || _feeds.Count == 0)
                return;
            var f = _feeds.Peek();
            FeedTiles(f, int.MaxValue, ChunkBudgetMs);
            if (f.Next >= f.Items.Count)
                _feeds.Dequeue();
            if (_feeds.Count > 0)
                Dispatcher.UIThread.Post(Tick, DispatcherPriority.Background);
        }
        Dispatcher.UIThread.Post(Tick, DispatcherPriority.Background);
    }

    /// <summary>Достроить все отложенные плитки сразу (для проверок и снимков).</summary>
    internal void FlushPendingTiles()
    {
        _feedGen++; // отложенные порции прежнего хода больше не нужны
        while (_feeds.Count > 0)
        {
            var f = _feeds.Dequeue();
            FeedTiles(f, int.MaxValue);
        }
    }

    private void RenderList()
    {
        _feedGen++;
        _feeds.Clear();
        if (_items.Count == 0)
        {
            _list.Content = BuildSkeleton();
            return;
        }

        var searching = !string.IsNullOrWhiteSpace(_query);
        if (_filter == MarketplaceFilter.All && _groupChip == null && !searching && _featStatus == FeatureStatusFilter.All) // 2026-12-18: фильтр на всех вкладках (владелец)
        {
            var rows = new StackPanel { Spacing = 28, Margin = new Thickness(0, 0, 14, 16) };

            // Баннер: рекомендуемые, сначала ещё не подключённые функции (ТЗ 3.4), не больше пяти.
            var featured = _items.Where(i => i.IsFeatured)
                .OrderBy(i => i.Kind is MarketplaceKind.Feature or MarketplaceKind.Service && i.Status != MarketplaceStatus.Installed ? 0 : 1)
                .Take(5).ToList();
            if (featured.Count > 0)
                rows.Children.Add(new MarketplaceHero(featured, _narrow, OpenFromTile));

            // Первый экран: сколько плиток влезает в ширину окна (+1 для края) и сколько рядов — по высоте (баннер ≈ 250 px, ряд ≈ 300 px).
            var top = TopLevel.GetTopLevel(this);
            var viewW = Bounds.Width > 0 ? Bounds.Width : top?.ClientSize.Width is > 0 and var tw ? tw : DefaultViewW;
            var viewH = Bounds.Height > 0 ? Bounds.Height : top?.ClientSize.Height is > 0 and var th ? th : DefaultViewH;
            var firstTiles = (int)Math.Ceiling(viewW / (TileWidth + TileGap)) + 1;
            var firstRows = Math.Max(1, (int)Math.Ceiling((viewH - (featured.Count > 0 ? 250 : 0)) / 300));
            var rowIndex = 0;
            foreach (var g in Enum.GetValues<MarketplaceGroup>())
            {
                var list = _items.Where(i => i.Group == g).ToList();
                if (list.Count > 0)
                    rows.Children.Add(BuildRow(g, list, rowIndex++ < firstRows ? firstTiles : 0));
            }

            _list.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = rows };
            ScheduleFeeds();
            return;
        }

        var matches = _items.Where(PassesFilter).Where(i => !searching || i.Matches(_query)).ToList();
        if (matches.Count == 0)
        {
            _list.Content = BuildEmpty();
            return;
        }

        var wrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 16) };
        StartFeed(new TileFeed
        {
            Host = wrap,
            Items = matches,
            ShowGroup = !_narrow && _groupChip == null && _filter is not (MarketplaceFilter.Layouts or MarketplaceFilter.Themes),
            TileMargin = new Thickness(0, 0, TileGap, TileGap),
        }, FirstGridTiles);
        _list.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = wrap };
        ScheduleFeeds();
    }

    // ------------------------------------------------------------------ ряд

    private Control BuildRow(MarketplaceGroup group, IReadOnlyList<MarketplaceItem> items, int firstTiles = int.MaxValue)
    {
        var heading = new TextBlock
        {
            Text = GroupTitle(group),
            FontSize = 18,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Fg(heading, "BrushText");

        // 2026-12-13: MinHeight = высота плитки — ряд не меняет высоту, пока плитки достраиваются порциями.
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = TileGap, MinHeight = TileHeight };
        StartFeed(new TileFeed { Host = strip, Items = items }, firstTiles);
        // Полоса прокрутки скрыта (ТЗ 3.4): ряд листают кнопки ‹ ›, колесо мыши и панорамирование пальцем.
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = strip,
        };
        EnableWheelScroll(scroll);

        // 2026-12-18: первая плитка ленты была обрезана слева (виден край соседнего текста) — лента открывается с нулевой прокруткой и держит её,
        // пока человек сам не потянул ленту (колесо, перетаскивание, ‹ ›, клавиатура). Так достройка плиток порциями и фокус при открытии окна ленту не сдвигают.
        var userScrolled = false;
        scroll.AddHandler(InputElement.PointerPressedEvent, (_, _) => userScrolled = true, RoutingStrategies.Tunnel, handledEventsToo: true);
        scroll.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => userScrolled = true, RoutingStrategies.Tunnel, handledEventsToo: true);
        scroll.AddHandler(InputElement.KeyDownEvent, (_, _) => userScrolled = true, RoutingStrategies.Tunnel, handledEventsToo: true);
        scroll.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!userScrolled && scroll.Offset.X > 0)
                scroll.Offset = new Vector(0, scroll.Offset.Y);
        }, DispatcherPriority.Loaded);

        var (prevHost, prev) = RowNav("chevron-left", Tr.T("Назад", "Артка", "Previous", "Önceki", "Orqaga"));
        var (nextHost, next) = RowNav("chevron-right", Tr.T("Вперёд", "Алдыга", "Next", "Sonraki", "Oldinga"));
        var pitch = TileWidth + TileGap;
        prev.Click += (_, _) => { userScrolled = true; AnimateScroll(scroll, scroll.Offset.X - StepOf(scroll, pitch)); };
        next.Click += (_, _) => { userScrolled = true; AnimateScroll(scroll, scroll.Offset.X + StepOf(scroll, pitch)); };
        void UpdateNav()
        {
            var max = scroll.Extent.Width - scroll.Viewport.Width;
            prev.IsVisible = scroll.Offset.X > 0.5;
            next.IsVisible = max > 0.5 && scroll.Offset.X < max - 0.5;
        }
        scroll.ScrollChanged += (_, _) =>
        {
            if (!userScrolled && scroll.Offset.X > 0.5)
            {
                scroll.Offset = new Vector(0, scroll.Offset.Y); // 2026-12-18: самопроизвольный сдвиг ленты (не от человека) — возвращаем в начало
                return;
            }
            UpdateNav();
        };
        prev.IsVisible = false;
        next.IsVisible = false;

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), Margin = new Thickness(0, 0, 0, 10), MinHeight = 40 };
        head.Children.Add(heading);
        // «Все N ›» — открыть эту группу целиком; у «Скоро» своего чипа нет.
        if (group != MarketplaceGroup.Soon)
        {
            var all = new Button { Content = Tr.T($"Все {items.Count} ›", $"Баары {items.Count} ›", $"All {items.Count} ›", $"Tümü {items.Count} ›", $"Hammasi {items.Count} ›") };
            all.Classes.Add("mp-row-all");
            all.Margin = new Thickness(8, 0, 8, 0);
            all.Click += (_, _) =>
            {
                ApplyGroup(group);
                BuildChips();
                RenderList();
            };
            Grid.SetColumn(all, 1);
            head.Children.Add(all);
        }
        Grid.SetColumn(prevHost, 2);
        Grid.SetColumn(nextHost, 3);
        prevHost.Margin = new Thickness(0, 0, 6, 0);
        head.Children.Add(prevHost);
        head.Children.Add(nextHost);

        return new StackPanel { Spacing = 0, Children = { head, scroll } };
    }

    /// <summary>Круглая кнопка ‹ / › у ряда в рамке 32×32 (при скрытии кнопки заголовок не сдвигается).</summary>
    private static (Panel Host, Button Button) RowNav(string iconKey, string name)
    {
        var b = new Button { Content = MarketplaceIcons.Icon(iconKey, 18) };
        b.Classes.Add("mp-row-nav");
        Avalonia.Automation.AutomationProperties.SetName(b, name);
        return (new Panel { Width = 40, Height = 40, Children = { b } }, b); // 2026-11-28: 32 -> 40 px, цель нажатия
    }

    private static double StepOf(ScrollViewer sv, double pitch) => Math.Max(pitch, Math.Floor(sv.Viewport.Width / pitch) * pitch);

    // ------------------------------------------------------------------ прокрутка

    private static readonly ConditionalWeakTable<ScrollViewer, DispatcherTimer> ScrollTimers = new();

    /// <summary>Плавная прокрутка ряда: 8 шагов по 25 мс (≈200 мс) с замедлением в конце, без анимационных библиотек.</summary>
    private static void AnimateScroll(ScrollViewer sv, double target)
    {
        var max = Math.Max(0, sv.Extent.Width - sv.Viewport.Width);
        target = Math.Clamp(target, 0, max);
        if (ScrollTimers.TryGetValue(sv, out var old))
            old.Stop();
        var from = sv.Offset.X;
        var step = 0;
        const int steps = 8;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        timer.Tick += (_, _) =>
        {
            step++;
            var p = step / (double)steps;
            var eased = 1 - Math.Pow(1 - p, 3);
            sv.Offset = new Vector(from + (target - from) * eased, sv.Offset.Y);
            if (step >= steps)
                timer.Stop();
        };
        ScrollTimers.AddOrUpdate(sv, timer);
        timer.Start();
    }

    /// <summary>Колесо мыши над рядом/чипами листает по горизонтали; на краю отдаёт колесо вертикальной прокрутке страницы.</summary>
    private static void EnableWheelScroll(ScrollViewer sv)
    {
        EnableDragScroll(sv);
        sv.PointerWheelChanged += (_, e) =>
        {
            var max = sv.Extent.Width - sv.Viewport.Width;
            if (max <= 0.5)
                return;
            var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? -e.Delta.X : e.Delta.Y;
            var x = sv.Offset.X - delta * 60;
            if ((delta > 0 && sv.Offset.X <= 0.5) || (delta < 0 && sv.Offset.X >= max - 0.5))
                return;
            sv.Offset = new Vector(Math.Clamp(x, 0, max), sv.Offset.Y);
            e.Handled = true;
        };
    }

    /// <summary>2026-10-26, владелец: «карточки в Маркетплейсе руками не двигаются, только стрелкой сверху». Ряд плиток и чипы
    /// листаются перетаскиванием (мышь, палец, перо): плитки — это кнопки, они забирали нажатие у ScrollViewer, поэтому
    /// встроенное панорамирование не срабатывало. Пока сдвиг меньше порога — обычный клик по плитке; дальше ряд
    /// забирает указатель, и «клик» по плитке после перетаскивания не происходит.</summary>
    private static void EnableDragScroll(ScrollViewer sv)
    {
        const double threshold = 8;
        var pressed = false;
        var dragging = false;
        var startX = 0.0;
        var startOffset = 0.0;

        sv.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            var point = e.GetCurrentPoint(sv);
            if (e.Pointer.Type == PointerType.Mouse && !point.Properties.IsLeftButtonPressed)
                return;
            pressed = true;
            dragging = false;
            startX = point.Position.X;
            startOffset = sv.Offset.X;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        sv.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (!pressed)
                return;
            var max = sv.Extent.Width - sv.Viewport.Width;
            if (max <= 0.5)
                return;
            var dx = e.GetCurrentPoint(sv).Position.X - startX;
            if (!dragging)
            {
                if (Math.Abs(dx) < threshold)
                    return;
                dragging = true;
                e.Pointer.Capture(sv);
            }
            sv.Offset = new Vector(Math.Clamp(startOffset - dx, 0, max), sv.Offset.Y);
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        void End(PointerEventArgs e)
        {
            if (dragging && ReferenceEquals(e.Pointer.Captured, sv))
                e.Pointer.Capture(null);
            pressed = false;
            dragging = false;
        }
        sv.AddHandler(InputElement.PointerReleasedEvent, (_, e) => End(e), RoutingStrategies.Tunnel, handledEventsToo: true);
        sv.PointerCaptureLost += (_, _) => { pressed = false; dragging = false; };
    }

    // ------------------------------------------------------------------ плитка

    /// <summary>Плитка 188×232 (узкая 160×224): значок, название в две строки, вид и группа, короткая фраза «что делает» (2026-11-26), цена или состояние. Полное описание — в подсказке.</summary>
    private Button BuildTile(MarketplaceItem item)
    {
        var icon = BuildIcon(item, TileIconSize);
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        top.Children.Add(icon);
        if (item.IsNew)
        {
            var badge = new Border { Child = new TextBlock { Text = Tr.T("НОВОЕ", "ЖАҢЫ", "NEW", "YENİ", "YANGI") } };
            badge.Classes.Add("mp-badge-new");
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            badge.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(badge, 1);
            top.Children.Add(badge);
        }

        // 2026-11-26 («Своё» собирается из Маркетплейса): на плитке пакета или функции — кружок «+» / «✓» «Добавить в тариф / Убрать из тарифа»; владельцу, выбор общий с диалогом «Своё».
        if (TariffDraft.Active && TariffDraft.TargetOf(item.Id) is { } tariffTarget) // 2026-11-26: «+» — только в режиме сборки тарифа «Своё»
        {
            if (item.IsNew && top.Children.Count > 1)
                ((Control)top.Children[1]).Margin = new Thickness(0, 0, 38, 0); // метка «НОВОЕ» уступает место кружку
            var toggle = BuildTariffToggle(tariffTarget);
            Grid.SetColumn(toggle, 1);
            top.Children.Add(toggle);
        }

        var title = new TextBlock
        {
            Text = item.Title.Replace("-", "-\u200B"),
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            LineHeight = 19,
            Height = 38,
            Margin = new Thickness(0, _narrow ? 8 : 10, 0, 0),
        };
        Fg(title, "BrushText");

        var kind = new TextBlock
        {
            Text = KindLine(item),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            Margin = new Thickness(0, 2, 0, 0),
        };
        Fg(kind, "BrushTextSoft");

        var status = BuildStatusLine(item);
        status.VerticalAlignment = VerticalAlignment.Bottom;

        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto") };
        body.Children.Add(top);
        Grid.SetRow(title, 1);
        body.Children.Add(title);
        Grid.SetRow(kind, 2);
        body.Children.Add(kind);
        // 2026-11-26 (замечание владельца: «описание новым функциям что он делает ты не добавил»): под названием и видом — короткая фраза «что делает» до трёх строк (полностью — в подсказке).
        if (!string.IsNullOrWhiteSpace(item.BlurbText) && !item.IsComingSoon)
        {
            var blurb = new TextBlock
            {
                Text = item.BlurbText,
                FontSize = 12,
                LineHeight = 15,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = item.TileStatusLine.Length > LongStatusLength ? 2 : 3, // 2026-12-28: длинной цене нужно место внизу
                Margin = new Thickness(0, 2, 0, 2),
                VerticalAlignment = VerticalAlignment.Top,
            };
            Fg(blurb, "BrushTextSoft");
            Grid.SetRow(blurb, 3);
            body.Children.Add(blurb);
        }
        Grid.SetRow(status, 4);
        body.Children.Add(status);

        var card = new Border { Child = body };
        card.Classes.Add("mp-tile-card");

        var tile = new Button
        {
            Width = TileWidth,
            Height = TileHeight,
            Content = card,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Tag = item.Id,
        };
        tile.Classes.Add("mp-tile");
        var hint = !string.IsNullOrWhiteSpace(item.Line) ? item.Line : string.IsNullOrWhiteSpace(item.ShortDescription) ? item.Tagline : item.ShortDescription; // 2026-11-26: у функций полная строка «что делает» — в подсказке
        ToolTip.SetTip(tile, string.IsNullOrWhiteSpace(hint) ? item.Title : hint);
        Avalonia.Automation.AutomationProperties.SetName(tile, item.Title);
        tile.Click += (_, _) => OpenFromTile(item.Id);
        return tile;
    }

    /// <summary>Кружок 32×32 в углу плитки: «+» — добавить в тариф «Своё», «✓» — уже в тарифе (нажатие убирает). Не кнопка: плитка — сама кнопка, вложенную не делаем; нажатие забирает кружок и плитку не открывает.
    /// Вид сам обновляется, когда набор меняют в другом месте (страница «подробно», диалог «Своё»).</summary>
    internal static Control BuildTariffToggle(TariffTarget target)
    {
        var chip = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Cursor = new Cursor(StandardCursorType.Hand),
            Tag = "tariff-toggle",
        };
        void Apply()
        {
            var selected = TariffDraft.IsSelected(target);
            var icon = MarketplaceIcons.Icon(selected ? "check" : "plus", 18);
            if (selected)
                icon.Foreground = Brushes.White;
            else
                icon.Bind(TemplatedControl.ForegroundProperty, icon.GetResourceObservable("BrushText"));
            chip.Child = icon;
            chip.Bind(Border.BackgroundProperty, chip.GetResourceObservable(selected ? "BrushSuccess" : "BrushPanelSoft"));
            chip.Bind(Border.BorderBrushProperty, chip.GetResourceObservable(selected ? "BrushSuccess" : "BrushBorderStrong"));
            var label = TariffDraft.ActionLabel(selected);
            ToolTip.SetTip(chip, label);
            Avalonia.Automation.AutomationProperties.SetName(chip, label);
        }
        Apply();
        chip.PointerPressed += (_, e) => e.Handled = true; // плитка не «нажимается» и не открывает страницу
        chip.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            TariffDraft.Toggle(target);
        };
        void OnChanged()
        {
            if (Dispatcher.UIThread.CheckAccess())
                Apply();
            else
                Dispatcher.UIThread.Post(Apply);
        }
        chip.AttachedToVisualTree += (_, _) =>
        {
            TariffDraft.Changed += OnChanged;
            Apply();
        };
        chip.DetachedFromVisualTree += (_, _) => TariffDraft.Changed -= OnChanged;
        return chip;
    }

    /// <summary>«Функция» (в сетке фильтра/поиска — «Функция · Склад и печать»): вид элемента и (для функций и услуг) короткое имя группы.</summary>
    private string KindLine(MarketplaceItem item)
    {
        if (_tileShowsGroup && item.Kind is MarketplaceKind.Feature or MarketplaceKind.Service && item.Group is not MarketplaceGroup.Soon)
            return item.KindLabel + " · " + GroupChip(item.Group);
        return item.KindLabel;
    }

    /// <summary>2026-12-28: строка состояния длиннее этого на плитке в одну строку не помещается.</summary>
    private const int LongStatusLength = 18;

    /// <summary>Нижняя строка плитки: цена или состояние. «Установлено/Включено» — значок галочки и зелёный текст, «Скоро» — предупреждающий цвет.</summary>
    public static Control BuildStatusLine(MarketplaceItem item)
    {
        var line = item.TileStatusLine;
        var check = line.StartsWith('✓');
        var isPrice = item.Price is not null && string.IsNullOrEmpty(item.StatusText) && !item.IsComingSoon;
        // 2026-12-28: «+300 сом/мес · Оплат…», «Бесплатно на всех…» — длинная строка переносится (до трёх строк), а не обрезается
        // 2026-12-28: длину считаем без галочки (она рисуется значком) — «Входит в ваш тариф» (18 букв) снова в одну строку, а не переносится.
        var oneLine = line.TrimStart('✓', ' ').Length <= LongStatusLength && (check || !isPrice);
        var text = new TextBlock
        {
            Text = line.TrimStart('✓', ' '),
            FontSize = 13,
            FontWeight = FontWeight.Bold,
            // 2026-12-18: статусы — в одну строку с многоточием; цена по-прежнему может занять две строки.
            TextWrapping = oneLine ? TextWrapping.NoWrap : TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = oneLine ? 1 : 3,
            LineHeight = 16,
            VerticalAlignment = oneLine ? VerticalAlignment.Center : VerticalAlignment.Bottom,
        };
        var brushKey = item.IsComingSoon ? "BrushWarning" : check ? "BrushSuccess" : item.Price is null ? "BrushTextSoft" : "BrushText";
        Fg(text, brushKey);
        // Grid, а не StackPanel: тексту задана ширина карточки, длинная цена («1500 сом + 400 сом/мес») переносится на вторую строку.
        var panel = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        if (check)
        {
            var mark = MarketplaceIcons.Icon("check", 14);
            mark.Margin = new Thickness(0, 0, 4, 1);
            mark.VerticalAlignment = VerticalAlignment.Center; // 2026-12-18: галочка на одной линии с текстом
            mark.Bind(TemplatedControl.ForegroundProperty, mark.GetResourceObservable("BrushSuccess"));
            panel.Children.Add(mark);
        }
        Grid.SetColumn(text, 1);
        panel.Children.Add(text);
        if (oneLine)
        {
            ToolTip.SetTip(panel, text.Text); // 2026-12-18: если текст сократился многоточием — полный виден в подсказке
        }
        return panel;
    }

    private static string StatusBrushKey(MarketplaceItem item) => item.Status switch
    {
        MarketplaceStatus.Installed => "BrushSuccess",
        MarketplaceStatus.ComingSoon => "BrushWarning",
        MarketplaceStatus.Paid => "BrushText",
        _ => "BrushTextSoft",
    };

    /// <summary>Цвет знака на подложке цвета элемента: белый, если контраст ≥ 4,5:1, иначе лучший из белого и #191919
    /// (на жёлтом #FFB208 выходит #191919). Считается по середине вертикального градиента подложки.</summary>
    internal static string GlyphColorOn(string hex)
    {
        var mid = AccentThemeService.MixHex(hex, "#000000", 0.09);
        var onWhite = AccentThemeService.Contrast(mid, "#FFFFFF");
        if (onWhite >= 4.5)
            return "#FFFFFF";
        return AccentThemeService.Contrast(mid, "#191919") >= onWhite ? "#191919" : "#FFFFFF";
    }

    /// <summary>Квадратный значок со скруглением. Темы и виды кассы — нарисованный предпросмотр (IconVisual); остальные — векторный
    /// знак по IconKey на подложке-градиенте цвета элемента (сверху цвет, снизу на 18 % темнее); нет ключа — прежний эмодзи-глиф.</summary>
    internal static Control BuildIcon(MarketplaceItem item, double size)
    {
        var hex = Color.TryParse(item.IconColor, out var c) ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : "#FFB208";
        var color = Color.Parse(hex);
        var border = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(Math.Round(size * 0.25)),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        if (item.IconVisual != null)
        {
            border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("BrushBorderStrong"));
            var visual = item.IconVisual(size);
            visual.HorizontalAlignment = HorizontalAlignment.Center;
            visual.VerticalAlignment = VerticalAlignment.Center;
            border.Child = visual;
            return border;
        }

        border.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(color, 0),
                new GradientStop(Color.Parse(AccentThemeService.MixHex(hex, "#000000", 0.18)), 1),
            },
        };
        // Тонкая светлая кайма: тёмная подложка («Графит») не сливается с тёмной темой.
        border.BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
        var geo = MarketplaceIcons.Get(item.IconKey);
        if (geo != null)
        {
            border.Child = new PathIcon
            {
                Width = Math.Round(size / 2),
                Height = Math.Round(size / 2),
                Data = geo,
                Foreground = new SolidColorBrush(Color.Parse(GlyphColorOn(hex))),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        else
        {
            border.Child = new TextBlock
            {
                Text = item.IconGlyph,
                FontSize = size * 0.46,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        return border;
    }

    // ------------------------------------------------------------------ состояния

    /// <summary>Ничего не найдено: значок, текст и «Сбросить поиск» (очищает строку поиска и все фильтры).</summary>
    private Control BuildEmpty()
    {
        var icon = MarketplaceIcons.Icon("magnify-close", 48);
        icon.Bind(TemplatedControl.ForegroundProperty, icon.GetResourceObservable("BrushTextSoft"));
        var text = new TextBlock
        {
            Text = Tr.T("Ничего не найдено", "Эч нерсе табылган жок", "Nothing found", "Hiçbir şey bulunamadı", "Hech narsa topilmadi"),
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        Fg(text, "BrushText");
        var featureMode = _filter == MarketplaceFilter.Features; // 2026-12-18: в списке «Функции» — «Сбросить фильтр» (поиск, состояние и раздел)
        var hint = new TextBlock
        {
            Text = featureMode
                ? Tr.T("Измените условия или сбросьте фильтр", "Шарттарды өзгөртүңүз же фильтрди тазалаңыз", "Change the conditions or reset the filter", "Koşulları değiştirin veya filtreyi sıfırlayın", "Shartlarni o'zgartiring yoki filtrni tozalang")
                : Tr.T("Попробуйте другое слово или сбросьте поиск", "Башка сөздү байкап көрүңүз же издөөнү тазалаңыз",
                "Try another word or reset the search", "Başka bir kelime deneyin veya aramayı sıfırlayın", "Boshqa so'zni sinab ko'ring yoki qidiruvni tozalang"),
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        Fg(hint, "BrushTextSoft");
        var reset = new Button
        {
            Content = featureMode
                ? Tr.T("Сбросить фильтр", "Фильтрди тазалоо", "Reset filter", "Filtreyi sıfırla", "Filtrni tozalash")
                : Tr.T("Сбросить поиск", "Издөөнү тазалоо", "Reset search", "Aramayı sıfırla", "Qidiruvni tozalash"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(20, 0),
            Height = 40,
            Margin = new Thickness(0, 6, 0, 0),
        };
        reset.Classes.Add("btn-secondary");
        reset.Click += (_, _) =>
        {
            if (featureMode)
            {
                ResetFeatureFilter();
                return;
            }
            _filter = MarketplaceFilter.All;
            _groupChip = null;
            _query = "";
            _search.Text = "";
            _featStatus = FeatureStatusFilter.All; // 2026-12-18: фильтр на всех вкладках (владелец)
            _featGroup = null; // 2026-12-18: фильтр на всех вкладках (владелец)
            BuildChips();
            RenderList();
        };
        return new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 48, 0, 0),
            MaxWidth = 420,
            Children = { icon, text, hint, reset },
        };
    }

    /// <summary>Загрузка (на будущее, для сетевого источника каталога): баннер и два ряда плиток-заготовок цвета BrushPanelSoft, без анимации.</summary>
    private Control BuildSkeleton()
    {
        static Border Block(double w, double h, double radius)
        {
            var b = new Border { Height = h, CornerRadius = new CornerRadius(radius) };
            if (!double.IsNaN(w))
                b.Width = w;
            b.Bind(Border.BackgroundProperty, b.GetResourceObservable("BrushPanelSoft"));
            return b;
        }

        var stack = new StackPanel { Spacing = 28, Margin = new Thickness(0, 0, 14, 16) };
        stack.Children.Add(Block(double.NaN, _narrow ? 156 : 220, 20));
        for (var r = 0; r < 2; r++)
        {
            var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = TileGap };
            for (var i = 0; i < 6; i++)
                strip.Children.Add(Block(TileWidth, TileHeight, 16));
            var heading = Block(200, 20, 6);
            heading.HorizontalAlignment = HorizontalAlignment.Left;
            heading.Margin = new Thickness(0, 0, 0, 12);
            var stripScroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = strip };
            EnableDragScroll(stripScroll); // 2026-10-26: ленту можно тянуть рукой
            stack.Children.Add(new StackPanel { Children = { heading, stripScroll } });
        }
        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = stack };
    }
}
