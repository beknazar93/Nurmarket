using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Core.Application;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-10-22, владелец: «Закупки как у веба — изучи у веба закупку!» (docs/«Закупки в вебе NurCRM — исследование 2026-10-22.md»).
/// Раздел «Закупки» — как /crm/market/procurement сайта NurCRM, нашим дизайном:
///  • вкладки «История закупок» (приходы suppliers/receipts/ с фильтрами поставщик, период, поиск по поставщику и товару; «Вернуть» в строке),
///    «Заказы поставщикам» (наши заказы со статусами — у сервера их нет, журнал PurchasesStore) и «Возвраты поставщикам» (suppliers/returns/);
///  • наверху «Рекомендуемый заказ» (PurchasesWindow.Recommend.cs), «Возврат поставщику» и одна жёлтая «＋ Приём товара» — мастер
///    «1 Поставщик → 2 Товары → 3 Оплата» (PurchasesWindow.Receive.cs) с окном «Подтверждение оплаты» и «Скачать накладную».
/// Приход, склад и долг — те же, что у «Приёмки» склада (PurchaseReceivingService, SupplierDebtRecorder). Программа владельца — пункт меню
/// «Закупки» (группа «Товары»), касса — отдельным окном по праву «Склад».</summary>
public sealed partial class PurchasesWindow : Window, IOwnerSection, IOwnerSectionKeepAlive
{
    internal static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public static string TitleText => T("Закупки", "Сатып алуулар", "Purchases", "Satın alma", "Xaridlar");

    internal static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    internal static string Q(double v) => v.ToString("0.###", Ru);

    private readonly SupplierApiService _svc;
    private readonly Button _hintsButton;
    private List<PriceHint> _pendingHints = new(); // 2026-11-05 (В-1): подсказки цены по последнему фоновому приходу, пока окно открыто
    private bool _canDelete; // 2026-10-31: кнопка «Удалить» в истории приходов — есть право и сервер объявил receipt_delete
    private readonly Panel _host = new();
    private readonly Grid _main = new() { Margin = new Thickness(24, 16, 24, 20), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,*") };
    private readonly TextBlock _title = new() { FontSize = 22, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _hint = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
    private readonly NurMarketKassa.AvaloniaHost.Views.Controls.KpiTileGrid _kpi = new() { MinTileWidth = 170, Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
    private readonly PurchasesSupplierPicker _filterSupplier;
    private readonly StackPanel _periods = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _periodLabel = new();
    private readonly TextBox _search;
    private readonly TextBlock _status = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), IsVisible = false };
    // 2026-10-22: касса 1024×600 — плитки строкой текста (списку остаётся место), название окна — в строке кнопок.
    private readonly TextBlock _kpiLine = new() { FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), IsVisible = false };
    private bool _compact;
    private string _hintText = "";
    private readonly StackPanel _rows = new() { Margin = new Thickness(0, 0, 12, 0) };
    private readonly Grid _head = new();
    private readonly Button _more;
    private readonly Grid _filters;
    private bool _tightFilters; // 2026-12-25: строка фильтров «Покупок» в три строки (ширина < 900)
    private bool _narrow;
    private bool _hintRoom = true; // 2026-12-07: хватает ли в верхней строке места под подсказку (см. top.LayoutUpdated)
    private bool _embedded;
    private int _gen;

    private string _tab = "history";
    private string _period = "month";
    private DateTime? _customFrom;
    private DateTime? _customTo;

    // История закупок: загруженные страницы, всего по фильтру, подписи приходов этого ПК, долги, записанные по приходам.
    private List<SupplierReceipt> _receipts = new();
    private int _receiptCount;
    private double _receiptTotal;
    private int _page;
    private bool _hasNext;
    private bool _loaded;
    private Dictionary<string, PurchaseReceiptNote> _notes = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlySet<string> _debtKeys = new HashSet<string>();
    /// <summary>2026-10-27, С-2: суммы долгов, записанных журналом по меткам приходов (для плитки «В долг»).</summary>
    private IReadOnlyDictionary<string, double> _debtAmounts = new Dictionary<string, double>();
    private List<SupplierReturnInfo>? _returns;
    private const int PageSize = 50;

    // Открытая страница поверх списка: рекомендуемый заказ или приём товара.
    private Control? _sub;

    public PurchasesWindow()
    {
        _svc = new SupplierApiService(App.GetRequiredService<NurMarketApiClient>());
        Title = TitleText;
        Width = 1180;
        Height = 780;
        MinWidth = 900;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Use(this, BackgroundProperty, "BrushWindowBackdrop");
        AddRowStyles();

        _title.Text = Title;
        Use(_title, TextBlock.ForegroundProperty, "BrushText");
        _hint.Text = T("Приходы от поставщиков и возвраты — те же, что на сайте NurCRM. «＋ Приём товара» прибавит остаток на складе, запомнит цену закупки и долг поставщику.",
            "Жеткирүүчүлөрдөн кирүүлөр жана кайтаруулар — NurCRM сайтындагыдай. «＋ Товар кабыл алуу» кампадагы калдыкты кошот, сатып алуу баасын жана жеткирүүчүгө карызды эстейт.",
            "Deliveries from suppliers and returns — the same as on the NurCRM website. “＋ Receive goods” adds stock, remembers the purchase price and the debt to the supplier.",
            "Tedarikçi girişleri ve iadeler — NurCRM sitesindekiyle aynı. «＋ Mal kabul» stoğu artırır, alış fiyatını ve tedarikçi borcunu kaydeder.",
            "Yetkazib beruvchilardan kirimlar va qaytarishlar — NurCRM saytidagidek. «＋ Tovar qabul qilish» ombordagi qoldiqni oshiradi, xarid narxi va qarzni eslab qoladi.");
        Use(_hint, TextBlock.ForegroundProperty, "BrushTextSoft");
        _hintText = _hint.Text;
        Use(_kpiLine, TextBlock.ForegroundProperty, "BrushText");

        // Наверху: «Рекомендуемый заказ», «Возврат поставщику» — обводкой, «＋ Приём товара» — единственная жёлтая кнопка экрана.
        // 2026-11-05 (приёмка волн 0–3, В-1): колонка 1 — «Подсказки цены (N)» после фонового прихода (видна, только когда подсказки есть).
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto,Auto,Auto,Auto"), Margin = new Thickness(0, 0, 0, 12) }; // 2026-12-06: колонка 3 — «Ниже минимума», колонка 5 — «Быстрая приёмка», колонка 6 — «Консигнация»
        _hintsButton = UiKit.Ghost(this, "");
        _hintsButton.IsVisible = false;
        _hintsButton.Margin = new Thickness(0, 0, 8, 0);
        _hintsButton.Click += async (_, _) => await ShowPendingPriceHintsAsync().ConfigureAwait(true);
        Grid.SetColumn(_hintsButton, 1);
        top.Children.Add(_hintsButton);
        top.Children.Add(_hint);
        var recommend = UiKit.Ghost(this, T("Рекомендуемый заказ", "Сунушталган буйрутма", "Recommended order", "Önerilen sipariş", "Tavsiya etilgan buyurtma"));
        Avalonia.Automation.AutomationProperties.SetName(recommend, recommend.Content as string);
        recommend.Click += (_, _) => OpenRecommend(null);
        Grid.SetColumn(recommend, 2);
        top.Children.Add(recommend);
        // 2026-12-06 (ТЗ «склад лучше UMAG», волна 2): заказ по минимальному остатку — окно «Ниже минимума — заказать» (MinStockOrderDialog), заказы идут в «Заказы поставщикам».
        var minOrder = UiKit.Ghost(this, T("Ниже минимума", "Минимумдан төмөн", "Below minimum", "Minimum altı", "Minimumdan past"));
        Avalonia.Automation.AutomationProperties.SetName(minOrder, T("Ниже минимума — заказать поставщикам", "Минимумдан төмөн — жеткирүүчүлөргө буйрутма берүү", "Below minimum — order from suppliers", "Minimum altı — tedarikçilere sipariş ver", "Minimumdan past — yetkazib beruvchilarga buyurtma berish"));
        ToolTip.SetTip(minOrder, T("Товары, у которых остаток ниже «Минимального остатка» карточки, по поставщикам — и заказы одной кнопкой",
            "Калдыгы карточкадагы «Минималдуу калдыктан» төмөн товарлар жеткирүүчүлөр боюнча — жана буйрутмалар бир баскыч менен",
            "Products whose stock is below the card's “Minimum stock”, by supplier — and orders in one click",
            "Stoğu kartın «Asgari stok»unun altında olan ürünler, tedarikçilere göre — ve tek tuşla siparişler",
            "Qoldig'i kartadagi «Minimal qoldiq»dan past mahsulotlar, yetkazib beruvchilar bo'yicha — va bir tugma bilan buyurtmalar"));
        minOrder.Margin = new Thickness(8, 0, 0, 0);
        minOrder.Click += async (_, _) => await MinStockOrderDialog.OpenAsync(this).ConfigureAwait(true);
        Grid.SetColumn(minOrder, 3);
        top.Children.Add(minOrder);
        var giveBack = UiKit.Ghost(this, T("Возврат поставщику", "Жеткирүүчүгө кайтаруу", "Return to supplier", "Tedarikçiye iade", "Yetkazib beruvchiga qaytarish"));
        Avalonia.Automation.AutomationProperties.SetName(giveBack, giveBack.Content as string);
        giveBack.Margin = new Thickness(8, 0, 0, 0);
        giveBack.Click += async (_, _) => await ReturnAsync(null, null).ConfigureAwait(true);
        Grid.SetColumn(giveBack, 4);
        top.Children.Add(giveBack);
        // 2026-12-06 (ТЗ «склад лучше UMAG», волна 3): «Быстрая приёмка» — приход одной суммой без товаров (QuickReceiptDialog); документ появится строкой в истории.
        var quick = UiKit.Ghost(this, T("＋ Быстрая приёмка", "＋ Тез кабыл алуу", "＋ Quick receiving", "＋ Hızlı mal kabul", "＋ Tezkor qabul"));
        Avalonia.Automation.AutomationProperties.SetName(quick, T("Быстрая приёмка — приход одной суммой", "Тез кабыл алуу — бир сумма менен кирүү", "Quick receiving — a delivery as one amount", "Hızlı mal kabul — tek tutarlık giriş", "Tezkor qabul — bitta summadagi kirim"));
        ToolTip.SetTip(quick, T("Приход одной суммой, без товаров: остаток не меняется, деньги и долг поставщику записываются", "Бир сумма менен кирүү, товарсыз: калдык өзгөрбөйт, акча жана жеткирүүчүгө карыз жазылат",
            "A delivery as one amount, without goods: the stock does not change, money and the supplier debt are recorded", "Tek tutarlık giriş, ürünsüz: stok değişmez, para ve tedarikçi borcu kaydedilir",
            "Bitta summadagi kirim, mahsulotsiz: qoldiq o'zgarmaydi, pul va yetkazib beruvchining qarzi yoziladi"));
        quick.Margin = new Thickness(8, 0, 0, 0);
        quick.Click += async (_, _) => await QuickReceiptDialog.OpenAsync(this).ConfigureAwait(true);
        Grid.SetColumn(quick, 5);
        top.Children.Add(quick);
        // 2026-12-06 (ТЗ «склад лучше UMAG», волна 5): «Консигнация» — товар на реализации: проданное, долг за проданное, возврат непроданного (ConsignmentWindow).
        var consignment = UiKit.Ghost(this, T("Консигнация", "Консигнация", "Consignment", "Konsinyasyon", "Konsignatsiya"));
        Avalonia.Automation.AutomationProperties.SetName(consignment, T("Консигнация — товар на реализации", "Консигнация — сатууга алынган товар", "Consignment — goods on sale", "Konsinyasyon — satışa alınan ürünler", "Konsignatsiya — sotuvga olingan tovar"));
        ToolTip.SetTip(consignment, T("Товар от поставщика на реализации: что продано, долг за проданное, возврат непроданного", "Жеткирүүчүдөн сатууга алынган товар: эмне сатылды, сатылганы үчүн карыз, сатылбаганын кайтаруу",
            "Goods from a supplier on consignment: what was sold, the debt for it, returning the unsold", "Tedarikçiden konsinyasyon ürün: neyin satıldığı, satılan için borç, satılmayanın iadesi",
            "Yetkazib beruvchidan sotuvga olingan tovar: nima sotildi, sotilgani uchun qarz, sotilmaganini qaytarish"));
        consignment.Margin = new Thickness(8, 0, 0, 0);
        consignment.Click += async (_, _) => await ConsignmentWindow.OpenAsync(this).ConfigureAwait(true);
        Grid.SetColumn(consignment, 6);
        top.Children.Add(consignment);
        var receive = UiKit.Primary(this, T("＋ Приём товара", "＋ Товар кабыл алуу", "＋ Receive goods", "＋ Mal kabul", "＋ Tovar qabul qilish"));
        Avalonia.Automation.AutomationProperties.SetName(receive, T("Приём товара от поставщика", "Жеткирүүчүдөн товар кабыл алуу", "Receive goods from a supplier", "Tedarikçiden mal kabul", "Yetkazib beruvchidan tovar qabul qilish"));
        receive.Margin = new Thickness(8, 0, 0, 0);
        receive.Click += (_, _) => OpenReceive(null);
        Grid.SetColumn(receive, 7);
        top.Children.Add(receive);
        top.Classes.Add("no-reflow");
        // 2026-12-07 (волна B, прогон 1280×1024): с кнопками «Ниже минимума», «Быстрая приёмка», «Консигнация» на ширине ~1150 колонке подсказки оставалось 26 точек —
        // текст переносился по букве, верхняя строка вырастала до ~800 точек и фильтры реестра уходили за экран. Подсказка показывается, только если для неё есть место (≥ 320).
        top.LayoutUpdated += (_, _) =>
        {
            var others = 0.0;
            foreach (var c in top.Children)
                if (!ReferenceEquals(c, _hint) && c.IsVisible)
                    others += c.DesiredSize.Width;
            var room = top.Bounds.Width <= 0 || top.Bounds.Width - others >= 320;
            if (room == _hintRoom)
                return;
            _hintRoom = room;
            _hint.IsVisible = (!_narrow && _hintRoom) || (_compact && !_embedded);
        };

        var tabsBox = UiKit.Segment(_tabs);
        tabsBox.HorizontalAlignment = HorizontalAlignment.Left;
        tabsBox.Margin = new Thickness(0, 0, 0, 12);

        // Фильтры: поставщик (поиск и «＋»), период, поиск по поставщику и товару, «Обновить».
        _filterSupplier = new PurchasesSupplierPicker(_svc) { AllowAll = true };
        _filterSupplier.Changed += async _ => await ReloadAsync().ConfigureAwait(true);
        _search = UiKit.Search(this, T("Поиск: поставщик или товар", "Издөө: жеткирүүчү же товар", "Search: supplier or product", "Ara: tedarikçi veya ürün", "Qidirish: yetkazib beruvchi yoki mahsulot"), 44);
        Avalonia.Automation.AutomationProperties.SetName(_search, _search.Watermark);
        UiKit.OnTypedDebounced(_search, Render); // 2026-11-01: пауза 250 мс вместо пересборки списка на каждую букву
        var refresh = UiKit.Ghost(this, T("Обновить", "Жаңыртуу", "Refresh", "Yenile", "Yangilash"));
        refresh.Height = 44;
        Avalonia.Automation.AutomationProperties.SetName(refresh, refresh.Content as string);
        refresh.Click += async (_, _) => await ReloadAsync().ConfigureAwait(true);
        var periods = UiKit.WithPeriodLabel(UiKit.Segment(_periods), _periodLabel);
        _filters = new Grid { ColumnDefinitions = new ColumnDefinitions("1.2*,Auto,*,Auto"), Margin = new Thickness(0, 0, 0, 12) };
        _filters.Children.Add(_filterSupplier);
        Grid.SetColumn(periods, 1);
        periods.Margin = new Thickness(10, 0, 0, 0);
        _filters.Children.Add(periods);
        Grid.SetColumn(_search, 2);
        _search.Margin = new Thickness(10, 0, 0, 0);
        _filters.Children.Add(_search);
        Grid.SetColumn(refresh, 3);
        refresh.Margin = new Thickness(8, 0, 0, 0);
        _filters.Children.Add(refresh);
        _filters.Classes.Add("no-reflow");
        BuildPeriods();

        Use(_status, TextBlock.ForegroundProperty, "BrushTextSoft");
        var headBox = new Border { Padding = new Thickness(16, 10, 4, 10), BorderThickness = new Thickness(0, 0, 0, 1), Child = _head };
        Use(headBox, Border.BackgroundProperty, "BrushPanelSoft");
        Use(headBox, Border.BorderBrushProperty, "BrushBorder");
        _more = UiKit.Ghost(this, T("Показать ещё", "Дагы көрсөтүү", "Show more", "Daha fazla", "Yana ko'rsatish"));
        _more.HorizontalAlignment = HorizontalAlignment.Center;
        _more.Margin = new Thickness(0, 12, 0, 12);
        _more.IsVisible = false;
        _more.Click += async (_, _) => await LoadPageAsync(_page + 1, _gen).ConfigureAwait(true);
        var listContent = new StackPanel { Children = { _rows, _more } };
        var scroll = new ScrollViewer { Content = listContent, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var listGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        listGrid.Children.Add(headBox);
        Grid.SetRow(scroll, 1);
        listGrid.Children.Add(scroll);
        var listCard = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), ClipToBounds = true, Child = listGrid };
        _listCard = listCard; // 2026-10-30: вкладка «Покупки» (реестр) прячет список истории — PurchasesWindow.Registry.cs
        Use(listCard, Border.BackgroundProperty, "BrushPanel");
        Use(listCard, Border.BorderBrushProperty, "BrushBorder");

        Grid.SetRow(top, 1);
        Grid.SetRow(tabsBox, 2);
        Grid.SetRow(_kpi, 3);
        Grid.SetRow(_kpiLine, 3);
        Grid.SetRow(_filters, 4);
        Grid.SetRow(_status, 5);
        Grid.SetRow(listCard, 6);
        _main.Children.Add(_title);
        _main.Children.Add(top);
        _main.Children.Add(tabsBox);
        _main.Children.Add(_kpi);
        _main.Children.Add(_kpiLine);
        _main.Children.Add(_filters);
        _main.Children.Add(_status);
        _main.Children.Add(listCard);
        _host.Children.Add(_main);
        Content = _host;
        BuildTabs();
        RenderKpi();

        // Узко (раздел на 1024 — ~950 точек, телефон): подсказка прячется, фильтры — в две строки, в списке меньше колонок.
        _main.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 1060;
            var compact = e.NewSize.Height < 600;
            // 2026-12-25: у периода 7 сегментов («Сегодня», «Вчера») — уже 900 точек (планшет 768) период отдельной строкой, иначе поставщик сжимался в 46 точек
            var tight = e.NewSize.Width < 900;
            if (narrow == _narrow && compact == _compact && tight == _tightFilters && _head.ColumnDefinitions.Count > 0)
                return;
            _narrow = narrow;
            _tightFilters = tight;
            _compact = compact;
            // Низкий экран (касса 1024×600): плитки — одной строкой, название окна — слева от кнопок вместо подсказки.
            var titleInBar = compact && !_embedded;
            _title.IsVisible = !_embedded && !compact;
            _hint.IsVisible = (!narrow && _hintRoom) || titleInBar; // 2026-12-07: + проверка места (см. top.LayoutUpdated)
            _hint.Text = titleInBar ? TitleText : _hintText;
            _hint.FontSize = titleInBar ? 20 : 12.5;
            _hint.FontWeight = titleInBar ? FontWeight.Bold : FontWeight.Normal;
            Use(_hint, TextBlock.ForegroundProperty, titleInBar ? "BrushText" : "BrushTextSoft");
            _kpi.IsVisible = !compact;
            _kpiLine.IsVisible = compact;
            _filters.ColumnDefinitions = narrow ? new ColumnDefinitions("*,Auto") : new ColumnDefinitions("1.2*,Auto,*,Auto");
            _filters.RowDefinitions = tight ? new RowDefinitions("Auto,10,Auto,10,Auto") : narrow ? new RowDefinitions("Auto,10,Auto") : new RowDefinitions();
            Grid.SetRow(periods, tight ? 2 : 0);
            Grid.SetColumn(periods, tight ? 0 : 1);
            Grid.SetColumnSpan(periods, tight ? 2 : 1);
            periods.Margin = new Thickness(tight ? 0 : 10, 0, 0, 0);
            periods.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumnSpan(_filterSupplier, tight ? 2 : 1);
            Grid.SetRow(_search, tight ? 4 : narrow ? 2 : 0);
            Grid.SetColumn(_search, narrow ? 0 : 2);
            _search.Margin = new Thickness(narrow ? 0 : 10, 0, 0, 0);
            Grid.SetRow(refresh, tight ? 4 : narrow ? 2 : 0);
            Grid.SetColumn(refresh, narrow ? 1 : 3);
            ApplyRegistryMode();
            Render();
        };

        SetStatus(T("Загружаю закупки…", "Сатып алуулар жүктөлүүдө…", "Loading purchases…", "Satın almalar yükleniyor…", "Xaridlar yuklanmoqda…"));
        Opened += async (_, _) =>
        {
            FitKassaScreen();
            ConsumePending();
            if (_loaded)
                return;
            _loaded = true;
            await Task.WhenAll(_filterSupplier.LoadAsync(), ReloadAsync()).ConfigureAwait(true);
        };
        Action onStore = () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _notes = PurchasesStore.ReceiptNotes();
            BuildTabs();
            Render();
        });
        PurchasesStore.Changed += onStore;
        Closed += (_, _) => PurchasesStore.Changed -= onStore;
        Action onPending = ConsumePending;
        PendingPosted += onPending;
        Closed += (_, _) => PendingPosted -= onPending;
        Closed += (_, _) => _receive?.Detach?.Invoke(); // 2026-11-07 (Б-J1): закрыли раздел с открытым приёмом — не держим окно через ReceivingMarkupSettingsStore.Changed
        KeyDown += (_, e) =>
        {
            // Esc на открытой странице — назад к списку (сам раздел закрывает оболочка/окно). Набранный приём Esc не бросает —
            // выйти можно кнопкой «← К закупкам» (она спросит).
            if (e.Key == Avalonia.Input.Key.Escape && _sub is not null && !e.Handled)
            {
                e.Handled = true;
                if (!ReceiveHasWork)
                    CloseSub();
            }
        };
    }

    public void AsOwnerSection()
    {
        _embedded = true;
        _title.IsVisible = false;
        _main.Margin = OwnerSectionLayout.Margin;
    }

    /// <summary>Есть незаконченный приём (строки с количеством) — оболочка не закрывает спрятанный раздел и предупреждает.</summary>
    public bool? HasUnsavedChanges => ReceiveHasWork;
    public bool KeepAliveWhenHidden => ReceiveHasWork;

    /// <summary>Касса на экране 1024×600: окно больше экрана — разворачиваем (кнопки внизу всегда видны).</summary>
    private void FitKassaScreen()
    {
        if (_embedded)
            return;
        try
        {
            if (Screens.ScreenFromWindow(this)?.WorkingArea is { } area && (area.Height / (Screens.ScreenFromWindow(this)?.Scaling ?? 1) < Height + 40
                                                                            || area.Width / (Screens.ScreenFromWindow(this)?.Scaling ?? 1) < Width + 20))
                WindowState = WindowState.Maximized;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Закупки: размер экрана не получен ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>Приём, который нужно открыть, когда раздел «Закупки» программы владельца покажется (переход из «Склада»/«Пополнения»).</summary>
    private static ReceivePrefill? _pendingPrefill;
    private static bool _pendingReceive;
    private static event Action? PendingPosted;

    /// <summary>Открыть «Закупки» (и сразу «Приём товара», если receive): в программе владельца — раздел меню (ProductActionPlan.OpenSection,
    /// тот же переход, что у Нур Советника), в кассе — отдельное окно. Право «Склад» проверяет вызывающий.</summary>
    internal static void Open(Window from, bool receive = false, ReceivePrefill? prefill = null)
    {
        if (AppMode.IsOwner && ProductActionPlan.OpenSection is { } open)
        {
            _pendingReceive = receive || prefill is not null;
            _pendingPrefill = prefill;
            open("purchases");
            Avalonia.Threading.Dispatcher.UIThread.Post(() => PendingPosted?.Invoke(), Avalonia.Threading.DispatcherPriority.Background);
            return;
        }
        var w = new PurchasesWindow();
        w.Show(from);
        if (receive || prefill is not null)
            w.OpenReceive(prefill);
    }

    /// <summary>Касса: окно «Закупки» из меню (MainWindow.NavigatePurchases).</summary>
    public static void ShowFor(Window owner) => Open(owner);

    /// <summary>2026-10-27, жалоба «Нур Советник открывает не ту вкладку»: вкладка «Закупок» по ключу словаря (history, orders, returns, receive —
    /// «Приём товара»); true — вкладка действительно показана.</summary>
    public bool SelectNavTab(string tab)
    {
        if (tab == "receive")
        {
            OpenReceive(null);
            return _receive is not null;
        }
        if (tab is not ("history" or "registry" or "orders" or "returns"))
            return false;
        if (_receive is not null || _recommend is not null)
            CloseSub();
        if (_tab != tab)
        {
            _tab = tab;
            BuildTabs();
            _ = ReloadAsync();
        }
        return _tab == tab;
    }

    private void ConsumePending()
    {
        if (!_pendingReceive)
            return;
        _pendingReceive = false;
        var prefill = _pendingPrefill;
        _pendingPrefill = null;
        OpenReceive(prefill);
    }

    // ------------------------------------------------------------------ вкладки и период

    private void BuildTabs()
    {
        _tabs.Children.Clear();
        var open = PurchasesStore.Orders().Count(o => o.IsOpen);
        foreach (var (key, text) in new[]
                 {
                     ("history", T("История закупок", "Сатып алуулар тарыхы", "Purchase history", "Satın alma geçmişi", "Xaridlar tarixi")),
                     ("registry", T("Покупки", "Сатып алуулар", "Purchases", "Alışlar", "Xaridlar")), // 2026-10-30: реестр — документы и позиции (PurchasesWindow.Registry.cs)
                     ("orders", T("Заказы поставщикам", "Жеткирүүчүлөргө буйрутмалар", "Supplier orders", "Tedarikçi siparişleri", "Buyurtmalar") + (open > 0 ? $" ({open})" : "")),
                     ("returns", T("Возвраты поставщикам", "Жеткирүүчүлөргө кайтаруулар", "Returns to suppliers", "Tedarikçiye iadeler", "Qaytarishlar")),
                 })
        {
            var seg = UiKit.Seg(text, key == _tab);
            seg.MinHeight = 44;
            seg.Click += async (_, _) =>
            {
                if (_tab == key)
                    return;
                _tab = key;
                BuildTabs();
                await ReloadAsync().ConfigureAwait(true);
            };
            _tabs.Children.Add(seg);
        }
    }

    private void BuildPeriods()
    {
        _periods.Children.Clear();
        foreach (var (key, text) in new[]
                 {
                     ("today", T("Сегодня", "Бүгүн", "Today", "Bugün", "Bugun")), ("yesterday", T("Вчера", "Кечээ", "Yesterday", "Dün", "Kecha")),
                     ("week", T("Неделя", "Апта", "Week", "Hafta", "Hafta")), ("month", T("Месяц", "Ай", "Month", "Ay", "Oy")),
                     ("quarter", T("3 месяца", "3 ай", "3 months", "3 ay", "3 oy")), ("all", T("Всё", "Баары", "All", "Tümü", "Barchasi")),
                     ("custom", T("Даты…", "Күндөр…", "Dates…", "Tarihler…", "Sanalar…")),
                 })
        {
            var seg = UiKit.Seg(text, key == _period);
            seg.MinHeight = 44;
            if (key == "custom")
                seg.Flyout = DatesFlyout();
            else
                seg.Click += async (_, _) =>
                {
                    _period = key;
                    BuildPeriods();
                    await ReloadAsync().ConfigureAwait(true);
                };
            _periods.Children.Add(seg);
        }
        var (from, to) = PeriodBounds();
        _periodLabel.Text = from is { } f ? PeriodRange.Label(f, to ?? PeriodRange.Today()) : "";
    }

    /// <summary>«Даты…» — с и по (как «Дата от / Дата до» сайта), «Применить».</summary>
    private Flyout DatesFlyout()
    {
        // 2026-12-25 (волна 2, п. 4): высота полей дат — токен NurHeightControl (было 42 числом)
        var fromPicker = OwnerSizing.ControlHeight(new CalendarDatePicker { SelectedDate = _customFrom ?? DateTime.Today.AddDays(-30), HorizontalAlignment = HorizontalAlignment.Stretch, SelectedDateFormat = CalendarDatePickerFormat.Short }, exact: true);
        var toPicker = OwnerSizing.ControlHeight(new CalendarDatePicker { SelectedDate = _customTo ?? DateTime.Today, HorizontalAlignment = HorizontalAlignment.Stretch, SelectedDateFormat = CalendarDatePickerFormat.Short }, exact: true);
        var error = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        Use(error, TextBlock.ForegroundProperty, "BrushDanger");
        var apply = UiKit.Ghost(this, T("Применить", "Колдонуу", "Apply", "Uygula", "Qo'llash"));
        apply.HorizontalAlignment = HorizontalAlignment.Stretch;
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        apply.Click += async (_, _) =>
        {
            if (fromPicker.SelectedDate is not { } f || toPicker.SelectedDate is not { } t || f.Date > t.Date)
            {
                error.Text = T("Дата «по» не может быть раньше даты «с».", "«Чейин» күнү «баштап» күнүнөн мурун боло албайт.", "The “to” date can't be earlier than the “from” date.",
                    "«Bitiş» tarihi «başlangıç» tarihinden önce olamaz.", "«Gacha» sanasi «dan» sanasidan oldin bo'lishi mumkin emas.");
                error.IsVisible = true;
                return;
            }
            _customFrom = f.Date;
            _customTo = t.Date;
            _period = "custom";
            flyout.Hide();
            BuildPeriods();
            await ReloadAsync().ConfigureAwait(true);
        };
        flyout.Content = new StackPanel
        {
            Spacing = 8, Width = 280,
            Children = { UiKit.Label(this, T("С", "Баштап", "From", "Başlangıç", "Dan")), fromPicker, UiKit.Label(this, T("По", "Чейин", "To", "Bitiş", "Gacha")), toPicker, error, apply },
        };
        return flyout;
    }

    private (DateTime? From, DateTime? To) PeriodBounds() => _period switch
    {
        // 2026-12-25 (сравнение с UMAG, п. 1): «Сегодня» и «Вчера» — как в реестре приходов
        "today" => (PeriodRange.Today(), PeriodRange.Today()),
        "yesterday" => (PeriodRange.Today().AddDays(-1), PeriodRange.Today().AddDays(-1)),
        "week" => (PeriodRange.WeekFrom(PeriodRange.Today()), null),
        "month" => (PeriodRange.Today().AddDays(-29), null),
        "quarter" => (PeriodRange.Today().AddDays(-89), null),
        "custom" => (_customFrom, _customTo),
        _ => (null, null),
    };

    // ------------------------------------------------------------------ загрузка

    private async Task ReloadAsync()
    {
        var gen = ++_gen;
        _notes = PurchasesStore.ReceiptNotes();
        _debtKeys = SupplierDebtRecorder.DoneKeys();
        _debtAmounts = SupplierDebtRecorder.DoneAmounts();
        _ = SyncNumbersAsync(); // 2026-10-30: номера документов (ПР/ВП) считаются по полной истории сервера — сверяем индекс в фоне
        if (_tab == "registry")
        {
            ShowRegistry(); // 2026-10-30: реестр «Покупки» грузит себя сам (страницами, с копией) — история ниже не трогаем
            return;
        }
        ApplyRegistryMode();
        // 2026-10-31: «Удалить» приход — владельцу и сотруднику с правом can_unpost_documents; только если сервер умеет (receipt_delete, ТЗ п. 30).
        _canDelete = App.AuthApi is { } delAuth && PermissionService.CanDeletePurchaseDocuments(delAuth.UserPayload)
                     && await CanDeleteWithinBudgetAsync().ConfigureAwait(true);
        _rows.Children.Clear();
        _more.IsVisible = false;
        ApplyHead();
        if (_tab == "orders")
        {
            SetStatus(null);
            RenderKpi();
            Render();
            return;
        }
        if (_tab == "returns")
        {
            await LoadReturnsAsync(gen).ConfigureAwait(true);
            return;
        }
        _receipts = new List<SupplierReceipt>();
        _receiptCount = 0;
        _receiptTotal = 0;
        RenderKpi();
        await LoadPageAsync(1, gen).ConfigureAwait(true);
    }

    private readonly Dictionary<DocSeries, DateTime> _numbersSyncedAt = new();

    /// <summary>2026-10-30 (нумерация закупок): обновить индекс номеров текущей вкладки (приходы / возвраты) и перерисовать список, когда он готов.
    /// Не чаще раза в 20 секунд; нет связи — номера остаются прежними (или коротким кодом), ошибка уходит в журнал.</summary>
    private async Task SyncNumbersAsync()
    {
        if (_tab == "orders")
            return;
        var series = _tab == "returns" ? DocSeries.Return : DocSeries.Receipt;
        if (_numbersSyncedAt.TryGetValue(series, out var at) && DateTime.UtcNow - at < TimeSpan.FromSeconds(20))
            return;
        _numbersSyncedAt[series] = DateTime.UtcNow;
        var fetch = _svc.PageFetcher(series, DocumentNumbering.Settings);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ok = await Task.Run(() => DocumentNumbering.TrySyncAsync(series, fetch, cts.Token)).ConfigureAwait(true);
        if (ok && _sub is null && ((_tab == "returns") == (series == DocSeries.Return)))
        {
            if (_tab == "registry")
                _registry?.RefreshNumbers();
            else
                Render();
        }
    }

    private async Task LoadPageAsync(int page, int gen)
    {
        SetStatus(page == 1 ? T("Загружаю закупки…", "Сатып алуулар жүктөлүүдө…", "Loading purchases…", "Satın almalar yükleniyor…", "Xaridlar yuklanmoqda…") : null);
        _more.IsEnabled = false;
        try
        {
            var (from, to) = PeriodBounds();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var (list, count, total, hasNext) = await _svc.GetReceiptsPageAsync(page, PageSize, _filterSupplier.Selected?.Id, from, to, cts.Token).ConfigureAwait(true);
            if (gen != _gen)
                return;
            ReceiptsLoaded(); // 2026-11-11 (БП-7): время удачной загрузки для карточки «Нет связи»
            ShowReceipts(page == 1 ? list : _receipts.Concat(list).ToList(), count, total, page, hasNext);
            SetStatus(null);
            PosLogger.Log($"Закупки: история, страница {page} — {list.Count} из {count}, сумма {total:0.00}.", "INFO");
        }
        catch (Exception ex)
        {
            if (gen != _gen)
                return;
            // 2026-11-11 (аудит «Закупки», БП-7): вместо красной строки с техническим текстом — карточка «Нет связи с NurCRM» с «Повторить» (PurchasesWindow.States.cs).
            ReceiptsLoadFailed(ex);
            PosLogger.Log($"Закупки: история не загружена ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            Render();
        }
        finally
        {
            _more.IsEnabled = true;
        }
    }

    /// <summary>Приходы на экран (и для стенда снимков без сети).</summary>
    public void ShowReceipts(List<SupplierReceipt> receipts, int count, double total, int page, bool hasNext)
    {
        _receipts = receipts;
        _receiptCount = Math.Max(count, receipts.Count);
        _receiptTotal = total;
        _page = page;
        _hasNext = hasNext;
        RenderKpi();
        Render();
    }

    private async Task LoadReturnsAsync(int gen)
    {
        SetStatus(T("Загружаю возвраты…", "Кайтаруулар жүктөлүүдө…", "Loading returns…", "İadeler yükleniyor…", "Qaytarishlar yuklanmoqda…"));
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            // 2026-11-11: при признаке supplier_return_edit_24h — и аннулированные (status=all, плашка «АННУЛИРОВАН»); в итоги (RenderKpi) они не входят
            var withVoided = await _svc.ReturnEditFeatureAsync(cts.Token).ConfigureAwait(true);
            var list = await _svc.GetReturnsAsync(_filterSupplier.Selected?.Id, cts.Token, withVoided).ConfigureAwait(true);
            if (gen != _gen)
                return;
            ShowReturns(list);
            SetStatus(null);
        }
        catch (Exception ex)
        {
            if (gen != _gen)
                return;
            _returns = new List<SupplierReturnInfo>();
            SetStatus(T("Возвраты не загрузились: ", "Кайтаруулар жүктөлгөн жок: ", "Returns didn't load: ", "İadeler yüklenmedi: ", "Qaytarishlar yuklanmadi: ")
                      + ServerTelegramBotApi.DescribeFields(ex), error: true);
            RenderKpi();
            Render();
        }
    }

    public void ShowReturns(List<SupplierReturnInfo> list)
    {
        _returns = list;
        RenderKpi();
        Render();
    }

    private void SetStatus(string? text, bool error = false)
    {
        _status.IsVisible = !string.IsNullOrEmpty(text);
        _status.Text = text ?? "";
        Use(_status, TextBlock.ForegroundProperty, error ? "BrushDanger" : "BrushTextSoft");
    }

    // ------------------------------------------------------------------ плитки

    private void RenderKpi()
    {
        RenderKpiTiles();
        // Та же сводка строкой (низкий экран): «Всего закупок: 53 · Общая сумма: 37 892 772,00 сом · …».
        _kpiLine.Text = string.Join("   ·   ", _kpi.Children.OfType<Border>().Select(b => b.Child is StackPanel p && p.Children.Count == 2
            && p.Children[0] is TextBlock label && p.Children[1] is Viewbox { Child: TextBlock value } ? label.Text + ": " + value.Text : "").Where(x => x.Length > 0));
    }

    private void RenderKpiTiles()
    {
        _kpi.Children.Clear();
        if (_tab == "orders")
        {
            var orders = ShownOrders().ToList();
            var open = orders.Where(o => o.IsOpen).ToList();
            _kpi.Children.Add(UiKit.Kpi(T("Открытых заказов", "Ачык буйрутмалар", "Open orders", "Açık siparişler", "Ochiq buyurtmalar"), open.Count.ToString(CultureInfo.InvariantCulture)));
            _kpi.Children.Add(UiKit.Kpi(T("На сумму", "Суммасы", "Worth", "Tutar", "Summasi"), MoneyText.Som(open.Sum(o => o.Total))));
            _kpi.Children.Add(UiKit.Kpi(T("Ждут приёмки", "Кабыл алууну күтүүдө", "Awaiting receiving", "Kabul bekleyen", "Qabulni kutmoqda"),
                open.Count(o => o.State is "sent" or "partial").ToString(CultureInfo.InvariantCulture)));
            return;
        }
        if (_tab == "returns")
        {
            var list = ShownReturns().Where(r => !r.EditState.IsVoided).ToList(); // 2026-11-11: аннулированные (status=all) — не в итогах
            _kpi.Children.Add(UiKit.Kpi(T("Возвратов", "Кайтаруулар", "Returns", "İadeler", "Qaytarishlar"), list.Count.ToString(CultureInfo.InvariantCulture)));
            _kpi.Children.Add(UiKit.Kpi(T("На сумму", "Суммасы", "Worth", "Tutar", "Summasi"), MoneyText.Som(list.Sum(r => r.Total))));
            _kpi.Children.Add(UiKit.Kpi(T("В счёт долга", "Карыздын эсебине", "Against debt", "Borca sayılan", "Qarz hisobiga"),
                MoneyText.Som(list.Where(r => r.Compensation == "debt_offset").Sum(r => r.Total))));
            return;
        }
        // 2026-11-11 (БП-7): закупки не загрузились — «—», а не обманчивый 0.
        _kpi.Children.Add(UiKit.Kpi(T("Всего закупок", "Бардык сатып алуулар", "Total purchases", "Toplam satın alma", "Jami xaridlar"), ReceiptsUnknown ? "—" : _receiptCount.ToString("N0", Ru)));
        _kpi.Children.Add(UiKit.Kpi(T("Общая сумма", "Жалпы сумма", "Total amount", "Toplam tutar", "Umumiy summa"), ReceiptsUnknown ? "—" : MoneyText.Som(_receiptTotal)));
        // 2026-10-27, аудит владельца С-2: плитка «В долг (по этому ПК)» показывала 0,00 при строке «В долг» в списке — она считала только
        // заметки закупок, а строка берёт ещё и записанные долги по приходам. Теперь та же двойная проверка, что у значка оплаты строки (PayPill).
        // 2026-12-26 (живая проверка: «В долг 0,00» при приходах «Оплачено 0 · Остаток 195 000»): плитка = сумма колонки «Остаток» — сначала debt_amount сервера,
        //   потом подпись «Закупок» этого ПК и журнал долгов (ReceiptPaymentColumns.Resolve, как у строки); приход на реализации долга при приёмке не даёт.
        var debt = _receipts.Where(r => !ConsignmentRules.IsConsignment(r, _notes.GetValueOrDefault(r.Id)))
            .Sum(r => ReceiptPaymentColumns.Resolve(r, _notes.GetValueOrDefault(r.Id),
                _debtAmounts.TryGetValue(SupplierDebtRecorder.MarkerForReceipt(r.Id), out var rec) ? rec : null).Rest ?? 0);
        var debtTile = UiKit.Kpi(T("В долг", "Карызга", "On credit", "Veresiye", "Qarzga"), MoneyText.Som(debt), danger: debt > 0.005);
        ToolTip.SetTip(debtTile, T("Сколько ещё не оплачено поставщикам по приходам в списке — сумма колонки «Остаток».",
            "Тизмедеги кирүүлөр боюнча жеткирүүчүлөргө дагы канча төлөнө элек — «Калдык» тилкесинин суммасы.",
            "How much is still unpaid to suppliers for the deliveries in the list — the total of the “Balance” column.",
            "Listedeki girişler için tedarikçilere henüz ödenmeyen tutar — «Kalan» sütununun toplamı.",
            "Ro'yxatdagi kirimlar bo'yicha yetkazib beruvchilarga hali to'lanmagan summa — «Qoldiq» ustunining jami."));
        _kpi.Children.Add(debtTile);
        _kpi.Children.Add(UiKit.Kpi(T("Возвращено", "Кайтарылды", "Returned", "İade edilen", "Qaytarildi"), MoneyText.Som(_receipts.Sum(r => r.ReturnedAmount))));
    }

    // ------------------------------------------------------------------ список

    private string Query => (_search.Text ?? "").Trim();

    private IEnumerable<SupplierReceipt> ShownReceipts()
    {
        // 2026-10-29: единый поиск — слова в любом порядке, ё=е, «Asu»↔«Асу»↔«фыг»; ищет по поставщику, кассиру, названиям и кодам товаров.
        // 2026-10-30: плюс номер документа (ПР-2026-123, 123, 000123) и номер накладной поставщика.
        var byText = SearchMatch.Filter(_receipts, Query, r => SearchMatch.Key(r.SupplierName, r.CreatedBy, string.Join(" ", r.Lines.Select(l => l.ProductName + " " + l.Code)),
            DocumentNumbering.SearchKey(DocSeries.Receipt, r.Id), DocumentNumbering.ShortCode(r.Id), r.SupplierDocNumber, r.NumberDisplay)).ToHashSet(); // 2026-11-06: + серверный номер
        // 2026-11-26 (ТОП-15 п. 4): плюс номер ЭСФ поставщика (целиком или от трёх знаков).
        return _receipts.Where(r => byText.Contains(r) || (Query.Length > 0 && (DocumentNumbering.MatchesQuery(DocSeries.Receipt, r.Id, Query) || DocumentNumberingCore.EsfMatches(r.EsfNumber, Query))));
    }

    private IEnumerable<PurchaseOrder> ShownOrders()
    {
        var q = Query;
        var supplier = _filterSupplier.Selected?.Id;
        var (from, to) = PeriodBounds();
        var byFilters = PurchasesStore.Orders().Where(o => (supplier is null || o.SupplierId == supplier)
                                                           && (from is null || o.CreatedAt.Date >= from.Value.Date) && (to is null || o.CreatedAt.Date <= to.Value.Date));
        // 2026-10-29: единый поиск — поставщик, номер, названия товаров заказа (слова в любом порядке, раскладка/транслит).
        var orderList = byFilters.ToList();
        var byText = SearchMatch.Filter(orderList, q, o => SearchMatch.Key(o.SupplierName, o.Number, string.Join(" ", o.Lines.Select(l => l.Name)))).ToHashSet();
        var st = DocumentNumbering.Settings;
        // 2026-10-30: номер заказа ЗП-2026-123 / 123 / 000123 — по порядковому номеру, а не подстрокой.
        bool NumberHit(PurchaseOrder o) => q.Length > 0 && DocumentNumberingCore.ClaimFromText(st, DocSeries.Order, "№ " + o.Number) is { } c
            && DocumentNumberingCore.Matches(st, new DocNumber(DocSeries.Order, c.Year, c.Seq), q);
        return orderList.Where(o => byText.Contains(o) || NumberHit(o))
            .OrderBy(o => o.IsOpen ? 0 : 1).ThenByDescending(o => o.UpdatedAt);
    }

    private IEnumerable<SupplierReturnInfo> ShownReturns()
    {
        var q = Query;
        var (from, to) = PeriodBounds();
        var byPeriod = (_returns ?? new List<SupplierReturnInfo>()).Where(r => (from is null || r.CreatedAt?.Date >= from.Value.Date) && (to is null || r.CreatedAt?.Date <= to.Value.Date));
        var returnList = byPeriod.ToList();
        var byText = SearchMatch.Filter(returnList, q, r => SearchMatch.Key(r.SupplierName, r.Comment, string.Join(" ", r.Lines.Select(l => l.ProductName)),
            DocumentNumbering.SearchKey(DocSeries.Return, r.Id), DocumentNumbering.ShortCode(r.Id))).ToHashSet(); // 2026-10-29: единый поиск; 2026-10-30: плюс номер возврата
        return returnList.Where(r => byText.Contains(r) || (q.Length > 0 && DocumentNumbering.MatchesQuery(DocSeries.Return, r.Id, q)));
    }

    /// <summary>Колонки шапки и строк по вкладке и ширине.</summary>
    private string Columns => _tab switch
    {
        "orders" => _narrow ? "1.1*,1.8*,0,1.1*,1.4*,Auto" : "1.1*,2*,0.7*,1.1*,1.4*,Auto",
        "returns" => _narrow ? "1*,1.8*,0,1.1*,1.8*,0" : "1*,2*,0.7*,1.1*,1.8*,Auto",
        // 2026-12-06 (ТЗ «склад лучше UMAG», волна 3): история — колонки «Оплачено» и «Остаток» между суммой и значком оплаты (на узком экране «Оплачено» прячется).
        _ => _narrow ? "1*,1.7*,0,1.1*,0,0.9*,1.4*,Auto" : "1*,2*,0.6*,1.1*,1*,0.9*,1.5*,Auto",
    };

    private void ApplyHead()
    {
        _head.Children.Clear();
        _head.ColumnDefinitions = new ColumnDefinitions(Columns);
        var heads = _tab switch
        {
            "orders" => new[] { T("№ заказа", "Буйрутма №", "Order №", "Sipariş №", "Buyurtma №"), T("Поставщик", "Жеткирүүчү", "Supplier", "Tedarikçi", "Yetkazib beruvchi"),
                T("Позиций", "Позиция", "Items", "Kalem", "Pozitsiya"), T("Сумма", "Сумма", "Amount", "Tutar", "Summa"), T("Статус", "Абалы", "Status", "Durum", "Holat"), "" },
            "returns" => new[] { T("№ / Дата", "№ / Күнү", "№ / Date", "№ / Tarih", "№ / Sana"), T("Поставщик", "Жеткирүүчү", "Supplier", "Tedarikçi", "Yetkazib beruvchi"),
                T("Позиций", "Позиция", "Items", "Kalem", "Pozitsiya"), T("Сумма", "Сумма", "Amount", "Tutar", "Summa"), T("Деньги и причина", "Акча жана себеп", "Money & reason", "Para ve neden", "Pul va sabab"), "" },
            _ => new[] { T("№ / Дата", "№ / Күнү", "№ / Date", "№ / Tarih", "№ / Sana"), T("Поставщик", "Жеткирүүчү", "Supplier", "Tedarikçi", "Yetkazib beruvchi"),
                T("Позиций", "Позиция", "Items", "Kalem", "Pozitsiya"), T("Сумма", "Сумма", "Amount", "Tutar", "Summa"), T("Оплачено", "Төлөндү", "Paid", "Ödenen", "To'langan"),
                T("Остаток", "Калдык", "Balance", "Kalan", "Qoldiq"), T("Оплата", "Төлөм", "Payment", "Ödeme", "To'lov"), "" },
        };
        for (var i = 0; i < heads.Length; i++)
        {
            var t = new TextBlock
            {
                Text = heads[i], FontSize = 12, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0), TextAlignment = i is 2 or 3 || (_tab == "history" && i is 4 or 5) ? TextAlignment.Right : TextAlignment.Left,
                IsVisible = !(_narrow && (i == 2 || (_tab == "history" && i == 4))),
            };
            Use(t, TextBlock.ForegroundProperty, "BrushTextSoft");
            Grid.SetColumn(t, i);
            _head.Children.Add(t);
        }
        // Колонка кнопки строки — той же ширины, что кнопка (шапка ровно над столбцами).
        if (_head.Children.LastOrDefault() is TextBlock last)
            last.MinWidth = _tab == "returns" ? 0 : _tab == "history" && _canDelete ? 224 : 112; // 2026-10-31: + «Удалить»
    }

    private void Render()
    {
        if (_tab == "registry")
            return; // 2026-10-30: реестр рисует себя сам
        ApplyHead();
        _rows.Children.Clear();
        _more.IsVisible = false;
        if (_tab == "orders")
        {
            RenderKpi();
            var orders = ShownOrders().ToList();
            if (orders.Count == 0)
            {
                _rows.Children.Add(EmptyState(PurchasesStore.Orders().Count == 0
                    ? T("Заказов поставщикам пока нет. Откройте «Рекомендуемый заказ»: выберите поставщика, «Заполнить рекомендуемый заказ» и «Сохранить заказ» — заказ появится здесь, его можно отправить в WhatsApp и потом принять по нему товар.",
                        "Жеткирүүчүлөргө буйрутмалар азырынча жок. «Сунушталган буйрутманы» ачыңыз: жеткирүүчүнү тандап, «Сунушталган буйрутманы толтуруу» жана «Буйрутманы сактоо» — буйрутма бул жерде пайда болот, аны WhatsApp'ка жөнөтүп, кийин ал боюнча товар кабыл алсаңыз болот.",
                        "No supplier orders yet. Open “Recommended order”: choose a supplier, “Fill recommended order” and “Save order” — the order appears here; send it via WhatsApp and receive goods against it later.",
                        "Henüz tedarikçi siparişi yok. «Önerilen sipariş»i açın: tedarikçi seçin, «Önerilen siparişi doldur» ve «Siparişi kaydet» — sipariş burada görünür, WhatsApp'tan gönderip sonra ona göre mal kabul edebilirsiniz.",
                        "Hozircha buyurtmalar yo'q. «Tavsiya etilgan buyurtma»ni oching: yetkazib beruvchini tanlang, «Tavsiya etilgan buyurtmani to'ldirish» va «Buyurtmani saqlash» — buyurtma shu yerda paydo bo'ladi.")
                    : T("По этим фильтрам заказов нет.", "Бул чыпкалар боюнча буйрутма жок.", "No orders match these filters.", "Bu filtrelere uyan sipariş yok.", "Bu filtrlar bo'yicha buyurtma yo'q.")));
                return;
            }
            foreach (var o in orders)
                _rows.Children.Add(OrderRow(o));
            return;
        }
        if (_tab == "returns")
        {
            RenderKpi();
            if (_returns is null)
                return;
            var list = ShownReturns().ToList();
            if (list.Count == 0)
            {
                _rows.Children.Add(EmptyState(T("Возвратов поставщикам за этот период нет. «Возврат поставщику» наверху — брак, излишек, ошибка поставки: товар уйдёт со склада, деньги — в кассу или в счёт долга.",
                    "Бул мезгилде жеткирүүчүлөргө кайтаруулар жок. Жогорудагы «Жеткирүүчүгө кайтаруу» — бузук, ашыкча, ката: товар кампадан кетет, акча — кассага же карыздын эсебине.",
                    "No returns to suppliers in this period. “Return to supplier” at the top — defects, surplus, wrong delivery: goods leave the stock, money goes to the till or against the debt.",
                    "Bu dönemde tedarikçiye iade yok. Üstteki «Tedarikçiye iade» — kusur, fazlalık, yanlış teslimat: ürün stoktan çıkar, para kasaya ya da borca sayılır.",
                    "Bu davrda qaytarishlar yo'q. Yuqoridagi «Yetkazib beruvchiga qaytarish» — brak, ortiqcha, xato: mahsulot ombordan chiqadi, pul kassaga yoki qarz hisobiga.")));
                return;
            }
            foreach (var r in list)
                _rows.Children.Add(ReturnRow(r));
            return;
        }

        if (ReceiptsErrorCard() is { } errorCard) // 2026-11-11 (БП-7): «Нет связи с NurCRM» + «Повторить»
        {
            _rows.Children.Add(errorCard);
            _more.IsVisible = false;
            return;
        }
        if (!_loaded || (_receipts.Count == 0 && _status.IsVisible))
            return;
        var shown = ShownReceipts().ToList();
        var quickDocs = ShownQuickReceipts(); // 2026-12-06 (волна 3): документы «Быстрой приёмки» идут среди приходов по дате
        EnsureQuickRemaining(quickDocs);
        // 2026-12-07: быстрая приёмка есть и на сервере — показываем одну строку (местную: в ней оплата и номер).
        var mirrored = quickDocs.Where(q => q.ServerReceiptId.Length > 0).Select(q => q.ServerReceiptId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        shown.RemoveAll(r => mirrored.Contains(r.Id));
        if (shown.Count == 0 && quickDocs.Count == 0)
        {
            _rows.Children.Add(EmptyState(_receipts.Count == 0
                ? T("Закупок за этот период нет. Нажмите «＋ Приём товара»: выберите поставщика, отсканируйте товары, укажите количество и цену закупки — остаток на складе прибавится.",
                    "Бул мезгилде сатып алуулар жок. «＋ Товар кабыл алууну» басыңыз: жеткирүүчүнү тандап, товарларды сканерлеп, санын жана сатып алуу баасын жазыңыз — кампадагы калдык кошулат.",
                    "No purchases in this period. Press “＋ Receive goods”: choose a supplier, scan products, enter quantity and purchase price — the stock goes up.",
                    "Bu dönemde satın alma yok. «＋ Mal kabul»e basın: tedarikçi seçin, ürünleri okutun, miktar ve alış fiyatını girin — stok artar.",
                    "Bu davrda xaridlar yo'q. «＋ Tovar qabul qilish»ni bosing: yetkazib beruvchini tanlang, mahsulotlarni skanerlang, miqdor va xarid narxini kiriting — ombordagi qoldiq oshadi.")
                : T("По этому поиску закупок нет (ищем на загруженных страницах). Проверьте написание или очистите поиск.",
                    "Бул издөө боюнча сатып алуулар жок (жүктөлгөн барактардан издейбиз). Жазылышын текшериңиз же издөөнү тазалаңыз.",
                    "No purchases match this search (searching the loaded pages). Check the spelling or clear the search.",
                    "Bu aramaya uyan satın alma yok (yüklenen sayfalarda aranır). Yazımı kontrol edin veya aramayı temizleyin.",
                    "Bu qidiruv bo'yicha xaridlar yo'q (yuklangan sahifalarda qidiriladi). Yozilishini tekshiring yoki qidiruvni tozalang.")));
            _more.IsVisible = _hasNext;
            return;
        }
        var nextQuick = 0;
        foreach (var r in shown)
        {
            while (nextQuick < quickDocs.Count && r.CreatedAt is { } at && quickDocs[nextQuick].At >= at)
                _rows.Children.Add(QuickRow(quickDocs[nextQuick++]));
            _rows.Children.Add(ReceiptRow(r));
        }
        while (nextQuick < quickDocs.Count)
            _rows.Children.Add(QuickRow(quickDocs[nextQuick++]));
        _more.IsVisible = _hasNext;
    }

    /// <summary>2026-10-29 (жалоба «Asu — не работает поиск!»): пустой список при непустом поиске — честно «ничего не найдено по «…»» и что делать:
    /// сбросить поиск, искать за всё время у всех поставщиков (поиск работает вместе с периодом и поставщиком слева), в заказах — искать в истории закупок.
    /// Без поискового запроса — прежняя подсказка вкладки.</summary>
    private Control EmptyState(string noDataText)
    {
        var q = Query;
        if (q.Length == 0)
            return SectionCards.Empty(this, noDataText);
        var ordersEmpty = _tab == "orders" && PurchasesStore.Orders().Count == 0;
        var text = T($"Ничего не найдено по «{q}».", $"«{q}» боюнча эч нерсе табылган жок.", $"Nothing found for “{q}”.", $"«{q}» için sonuç bulunamadı.", $"«{q}» bo'yicha hech narsa topilmadi.");
        if (ordersEmpty)
            text += "\n" + T("Заказов поставщикам пока нет — искать нечего. Заказы создаются в «Рекомендуемом заказе»; приходы — на вкладке «История закупок».",
                "Жеткирүүчүлөргө буйрутмалар азырынча жок — издей турган нерсе жок. Буйрутмалар «Сунушталган буйрутмада» түзүлөт; кирешелер «Сатып алуулар тарыхы» өтмөгүндө.",
                "There are no supplier orders yet — nothing to search. Orders are created in “Recommended order”; deliveries are in the “Purchase history” tab.",
                "Henüz tedarikçi siparişi yok — aranacak bir şey yok. Siparişler «Önerilen sipariş»te oluşturulur; girişler «Satın alma geçmişi» sekmesindedir.",
                "Hozircha buyurtmalar yo'q — qidirish uchun hech narsa yo'q. Buyurtmalar «Tavsiya etilgan buyurtma»da yaratiladi; kirimlar «Xaridlar tarixi» bo'limida.");
        else if (_period != "all" || _filterSupplier.Selected is not null)
            text += "\n" + T("Поиск работает вместе с выбранным периодом и поставщиком.", "Издөө тандалган мезгил жана жеткирүүчү менен бирге иштейт.",
                "The search works together with the selected period and supplier.", "Arama seçili dönem ve tedarikçiyle birlikte çalışır.",
                "Qidiruv tanlangan davr va yetkazib beruvchi bilan birga ishlaydi.");
        var panel = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(SectionCards.Empty(this, text));
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        var clear = UiKit.Ghost(this, T("Сбросить поиск", "Издөөнү тазалоо", "Clear search", "Aramayı temizle", "Qidiruvni tozalash"));
        clear.Margin = new Thickness(4);
        clear.Click += (_, _) => { _search.Text = ""; _search.Focus(); };
        buttons.Children.Add(clear);
        if (ordersEmpty)
        {
            var toHistory = UiKit.Ghost(this, T("Искать в истории закупок", "Сатып алуулар тарыхынан издөө", "Search purchase history", "Satın alma geçmişinde ara", "Xaridlar tarixidan qidirish"));
            toHistory.Margin = new Thickness(4);
            toHistory.Click += async (_, _) => { _tab = "history"; BuildTabs(); await ReloadAsync().ConfigureAwait(true); };
            buttons.Children.Add(toHistory);
        }
        else if (_period != "all" || _filterSupplier.Selected is not null)
        {
            var widen = UiKit.Ghost(this, T("Искать за всё время и у всех поставщиков", "Бардык убакытта жана бардык жеткирүүчүлөрдөн издөө", "Search all time and all suppliers",
                "Tüm zamanlarda ve tüm tedarikçilerde ara", "Butun davr va barcha yetkazib beruvchilardan qidirish"));
            widen.Margin = new Thickness(4);
            widen.Click += async (_, _) =>
            {
                _period = "all";
                _filterSupplier.Select((SupplierInfo?)null, raise: false);
                BuildPeriods();
                await ReloadAsync().ConfigureAwait(true);
            };
            buttons.Children.Add(widen);
        }
        panel.Children.Add(buttons);
        return panel;
    }

    // ------------------------------------------------------------------ строки

    /// <summary>Строка: данные — кнопкой во всю ширину (щелчок, Tab+Enter — подробности), справа отдельная кнопка действия.</summary>
    private Control RowShell(Grid data, string accessibleName, Action open, Control? action)
    {
        var row = new Button { Content = data };
        row.Classes.Add("pur-row");
        Avalonia.Automation.AutomationProperties.SetName(row, accessibleName);
        row.Click += (_, _) => open();
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        g.Children.Add(row);
        if (action is not null)
        {
            action.Margin = new Thickness(0, 0, 8, 0);
            action.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(action, 1);
            g.Children.Add(action);
        }
        else if (_tab != "returns")
        {
            // Строка без кнопки (заказ принят) — то же место справа, чтобы колонки не съезжали относительно шапки.
            var spacer = new Border { Width = 112 };
            Grid.SetColumn(spacer, 1);
            g.Children.Add(spacer);
        }
        var box = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = g };
        Use(box, Border.BorderBrushProperty, "BrushBorder");
        return box;
    }

    /// <summary>Сетка данных строки без последней колонки (кнопка — снаружи, ширина колонки шапки 112).</summary>
    private Grid DataGrid()
    {
        var cols = Columns.Split(',');
        return new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",", cols.Take(cols.Length - 1))) };
    }

    private Button RowAction(string text, string name)
    {
        var b = new Button
        {
            Content = text, Height = 44, MinHeight = 44, MinWidth = 104, Padding = new Thickness(14, 0), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            FontSize = 13.5, FontWeight = FontWeight.SemiBold, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        b.Classes.Add("sec-outline");
        Avalonia.Automation.AutomationProperties.SetName(b, name);
        return b;
    }

    private Control ReceiptRow(SupplierReceipt r)
    {
        var g = DataGrid();
        // 2026-10-30 (нумерация закупок): первая колонка — номер документа (ПР-2026-000123; пока история не сверена — прежний короткий код) и дата.
        var code = DocumentNumbering.ReceiptText(r); // 2026-11-06 (Б-3): серверный number_display, как в окне документа (раньше — номер кассы, расходился на единицу)
        var number = DocumentNumbering.Shown(code, r.Id); // 2026-12-05: пока номера нет — «без номера», а не обрезок служебного кода
        Put(g, 0, Two(number, (r.CreatedAt?.ToString("dd.MM.yyyy HH:mm", Ru) ?? "—")));
        Put(g, 1, Two(r.SupplierName.Length > 0 ? r.SupplierName : "—",
            T("принял: ", "кабыл алды: ", "by: ", "kabul: ", "qabul qildi: ") + (r.CreatedBy.Length > 0 ? r.CreatedBy : "—")
            + (r.SupplierDocNumber.Length > 0 ? " · " + PurchaseNumberUi.SupplierDocText(r.SupplierDocNumber, r.SupplierDocDate) : "")
            + (r.EsfNumber.Length > 0 ? " · " + PurchaseNumberUi.EsfText(r.EsfNumber) : "")
            + (r.IsQuick ? " · " + QuickSubtitle() : ""), bold: true)); // 2026-11-26: + ЭСФ
        var items = Cell(r.IsQuick ? "—" : (r.ItemsCount > 0 ? r.ItemsCount : r.Lines.Count).ToString(CultureInfo.InvariantCulture), "BrushText", 13.5);
        items.TextAlignment = TextAlignment.Right;
        items.IsVisible = !_narrow;
        Put(g, 2, items);
        var sum = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var total = Cell(MoneyText.Som(r.Total), "BrushText", 14, FontWeight.SemiBold);
        total.TextAlignment = TextAlignment.Right;
        total.Margin = default;
        sum.Children.Add(total);
        // 2026-10-31 (живой обход 1.17.67, В-7): приход без строк и без суммы (тестовые приходы) — подпись «пустой приход», возвращать нечего.
        var emptyReceipt = r.Total < 0.005 && (r.ItemsCount > 0 ? r.ItemsCount : r.Lines.Count) == 0;
        if (emptyReceipt)
        {
            var empty = Cell(T("пустой приход", "бош кириш", "empty delivery", "boş giriş", "bo'sh kirim"), "BrushTextSoft", 12);
            empty.TextAlignment = TextAlignment.Right;
            empty.Margin = default;
            sum.Children.Add(empty);
        }
        if (r.ReturnedAmount > 0.005)
        {
            var back = Cell(T("возврат ", "кайтаруу ", "returned ", "iade ", "qaytarish ") + MoneyText.Som(r.ReturnedAmount), "BrushDanger", 12);
            back.TextAlignment = TextAlignment.Right;
            back.Margin = default;
            sum.Children.Add(back);
        }
        Put(g, 3, sum);
        // 2026-12-06 (волна 3): «Оплачено» и «Остаток» — из paid_amount / debt_amount сервера, а если их нет — из подписи «Закупок» этого ПК и журнала долгов.
        // 2026-12-06 (консигнация): приход на реализации — сервер видит его как «в долг» (payment_type=debt), но долга при приёмке нет — «Остаток» не показываем (долг начисляется за проданное, окно «Консигнация»).
        var pay = ConsignmentRules.IsConsignment(r, _notes.GetValueOrDefault(r.Id)) ? new ReceiptPaymentColumns(null, null, "consignment")
            : ReceiptPaymentColumns.Resolve(r, _notes.GetValueOrDefault(r.Id), _debtAmounts.TryGetValue(SupplierDebtRecorder.MarkerForReceipt(r.Id), out var recordedDebt) ? recordedDebt : null);
        AddPayCells(g, pay.Paid, pay.Rest, pay.AtReceiptTime);
        Put(g, 6, PayPill(r));
        var action = RowAction(T("Вернуть", "Кайтаруу", "Return", "İade", "Qaytarish"), T("Вернуть товар поставщику по этому приходу", "Бул кириш боюнча товарды жеткирүүчүгө кайтаруу",
            "Return goods to the supplier from this delivery", "Bu girişten tedarikçiye iade et", "Bu kirim bo'yicha tovarni qaytarish"));
        action.IsEnabled = !emptyReceipt && !r.IsQuick && r.ReturnedAmount < r.Total - 0.005; // 2026-12-07: у прихода одной суммой возвращать нечего
        if (emptyReceipt)
            ToolTip.SetTip(action, T("В этом приходе нет позиций — возвращать нечего.", "Бул кирүүдө позиция жок — кайтарууга эч нерсе жок.", "This delivery has no items — nothing to return.",
                "Bu girişte kalem yok — iade edilecek bir şey yok.", "Bu kirimda pozitsiya yo'q — qaytariladigan narsa yo'q."));
        action.Click += async (_, _) => await ReturnAsync(r.SupplierId, r.Id).ConfigureAwait(true);
        Control rowAction = action;
        if (_canDelete && !r.IsQuick) // 2026-12-07: приход одной суммой сервер не даёт ни править, ни удалять
        {
            // 2026-10-31: рядом с «Вернуть» — «Удалить» (аннулирование прихода на сервере, с причиной и подтверждением).
            var del = RowAction(T("Удалить", "Өчүрүү", "Delete", "Sil", "O'chirish"), T("Удалить этот приход", "Бул кирүүнү өчүрүү", "Delete this delivery", "Bu girişi sil", "Bu kirimni o'chirish"));
            del.Margin = new Thickness(8, 0, 0, 0);
            del.Click += async (_, _) => await DeleteReceiptAsync(r, number).ConfigureAwait(true);
            rowAction = new StackPanel { Orientation = Orientation.Horizontal, Children = { action, del } };
        }
        var shell = RowShell(g, $"{number}, {r.SupplierName}, {r.CreatedAt:dd.MM.yyyy}, {MoneyText.Som(r.Total)}",
            () => _ = r.IsQuick ? Views.Dialogs.PosAlertDialog.ShowAsync(this, number, MoneyText.Som(r.Total) + " — " + QuickReceiptApi.NotEditableText(), Views.Dialogs.PosAlertKind.Info) : ShowReceiptAsync(r), rowAction);
        PurchaseNumberUi.AttachCopyMenu(shell, code);
        return shell;
    }

    /// <summary>Ячейки «Оплачено» (колонка 4, на узком экране скрыта) и «Остаток» (колонка 5); неизвестно — «—», остаток больше нуля — предупреждающим цветом.</summary>
    private void AddPayCells(Grid g, double? paid, double? rest, bool restAtReceipt = false)
    {
        var paidCell = Cell(paid is { } p ? MoneyText.Som(p) : "—", paid is null ? "BrushTextSoft" : "BrushText", 13.5);
        paidCell.TextAlignment = TextAlignment.Right;
        paidCell.IsVisible = !_narrow;
        Put(g, 4, paidCell);
        // 2026-12-06 (ревью денег, п. 4): остаток из подписи/журнала — долг «на момент прихода» (погашения и возвраты не учтены): звёздочка и подсказка.
        var restCell = Cell(rest is { } r ? MoneyText.Som(r) + (restAtReceipt && r > 0.005 ? "*" : "") : "—", rest is null ? "BrushTextSoft" : rest > 0.005 ? "BrushWarning" : "BrushText", 13.5, rest > 0.005 ? FontWeight.SemiBold : null);
        restCell.TextAlignment = TextAlignment.Right;
        if (restAtReceipt && rest > 0.005)
            ToolTip.SetTip(restCell, T("* Долг на момент прихода: погашения и возвраты поставщику здесь не учтены — текущий остаток смотрите в «Поставщиках».",
                "* Кирүү учурундагы карыз: төлөмдөр жана жеткирүүчүгө кайтаруулар эсепке алынган эмес — азыркы калдыкты «Жеткирүүчүлөрдөн» караңыз.",
                "* Debt at the time of delivery: repayments and returns to the supplier are not counted — see the current balance in “Suppliers”.",
                "* Giriş anındaki borç: ödemeler ve tedarikçiye iadeler hesaba katılmadı — güncel bakiyeyi «Tedarikçiler»de görün.",
                "* Kirim paytidagi qarz: to'lovlar va yetkazib beruvchiga qaytarishlar hisobga olinmagan — joriy qoldiqni «Yetkazib beruvchilar»da ko'ring."));
        Put(g, 5, restCell);
    }

    /// <summary>Повтор незавершённых шагов документа «Быстрой приёмки» из истории (долг / изъятие / расход) — тот же Id, выполненные шаги не повторяются.</summary>
    private async Task RetryQuickAsync(QuickReceiptDoc q)
    {
        QuickReceiptOutcome? outcome;
        try
        {
            outcome = await QuickReceiptService.RetryAsync(q.Id).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Быстрая приёмка {q.Number}: повтор из истории упал ({ex.GetType().Name}: {ex.Message}).", "ERROR");
            outcome = new QuickReceiptOutcome(q, ServerOutageMonitor.UserText(ex), true);
        }
        Render();
        if (outcome is { Summary.Length: > 0 })
            await Views.Dialogs.PosAlertDialog.ShowAsync(this, q.Number, outcome.Summary, outcome.Warning ? Views.Dialogs.PosAlertKind.Warning : Views.Dialogs.PosAlertKind.Success).ConfigureAwait(true);
    }

    // 2026-12-06 (ревью денег, п. 4): текущий остаток долга документа — из сделок поставщика (clients/{id}/deals/, метка receipt:<Id>), с учётом погашений; спрашиваем лениво,
    // по поставщику раз в 3 минуты. Не получили — в списке остаток «на момент прихода».
    private readonly Dictionary<string, double> _quickRemaining = new();
    private readonly Dictionary<string, DateTime> _dealsAsked = new();

    /// <summary>Только для проверок: сделки поставщика без запроса к серверу.</summary>
    public static Func<string, Task<IReadOnlyList<SupplierDeal>>>? DealsLoaderForTests { get; set; }

    private void EnsureQuickRemaining(IReadOnlyList<QuickReceiptDoc> docs)
    {
        var suppliers = docs.Where(q => q.DebtDone && q.Debt > 0.004 && q.SupplierId.Length > 0 && !_quickRemaining.ContainsKey(q.Id)).Select(q => q.SupplierId).Distinct()
            .Where(id => !_dealsAsked.TryGetValue(id, out var at) || DateTime.UtcNow - at > TimeSpan.FromMinutes(3)).Take(6).ToList();
        foreach (var id in suppliers)
        {
            _dealsAsked[id] = DateTime.UtcNow;
            _ = LoadQuickRemainingAsync(id, docs.Where(q => q.SupplierId == id && q.DebtDone && q.Debt > 0.004).ToList());
        }
    }

    private async Task LoadQuickRemainingAsync(string supplierId, List<QuickReceiptDoc> docs)
    {
        await Task.Yield(); // не перерисовывать список изнутри его же отрисовки (EnsureQuickRemaining зовётся из Render)
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var deals = DealsLoaderForTests is { } hook ? await hook(supplierId).ConfigureAwait(true) : await _svc.GetDealsAsync(supplierId, cts.Token).ConfigureAwait(true);
            var changed = false;
            foreach (var q in docs)
                if (deals.FirstOrDefault(d => (q.DealId.Length > 0 && string.Equals(d.Id, q.DealId, StringComparison.OrdinalIgnoreCase)) // 2026-12-07: долг, созданный сервером, метки не несёт
                        || SupplierDebtRecorder.HasMarker(d, SupplierDebtRecorder.MarkerForReceipt(q.Id))
                        || (q.ServerReceiptId.Length > 0 && SupplierDebtRecorder.HasMarker(d, SupplierDebtRecorder.MarkerForReceipt(q.ServerReceiptId)))) is { } deal)
                {
                    _quickRemaining[q.Id] = deal.Remaining;
                    changed = true;
                }
            if (changed)
                Render();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Закупки: текущий остаток долга быстрой приёмки не получен ({ex.Message}) — показан остаток на момент прихода.", "WARNING");
        }
    }

    /// <summary>2026-12-06 (волна 3): документы «Быстрой приёмки» этой компании под фильтры списка (поставщик, период, поиск). Пока список листают постранично, документы старше
    /// самого старого загруженного прихода не показываются — иначе они стояли бы не на своём месте.</summary>
    private List<QuickReceiptDoc> ShownQuickReceipts()
    {
        if (_tab != "history")
            return new List<QuickReceiptDoc>();
        var supplier = _filterSupplier.Selected?.Id;
        var (from, to) = PeriodBounds();
        var oldest = _receipts.Where(r => r.CreatedAt is not null).Select(r => r.CreatedAt!.Value).DefaultIfEmpty(DateTime.MaxValue).Min();
        var byFilters = PurchasesStore.QuickReceipts().Where(q => (supplier is null || q.SupplierId == supplier)
            && (from is null || q.At.Date >= from.Value.Date) && (to is null || q.At.Date <= to.Value.Date) && (!_hasNext || q.At >= oldest)).ToList();
        return SearchMatch.Filter(byFilters, Query, q => SearchMatch.Key(q.SupplierName, q.Number, q.SupplierDocNumber, q.Comment, q.Cashier,
            T("быстрая приёмка", "тез кабыл алуу", "quick receiving", "hızlı mal kabul", "tezkor qabul"))).ToList();
    }

    private static string QuickSubtitle() => T("одной суммой, без товаров", "бир сумма менен, товарсыз", "one amount, no goods", "tek tutar, ürünsüz", "bitta summa, mahsulotsiz");

    /// <summary>Строка «Быстрой приёмки»: номер БП-…, «одной суммой, без товаров», сумма, оплачено / остаток, способ оплаты. Возвращать нечего — кнопки справа нет.</summary>
    private Control QuickRow(QuickReceiptDoc q)
    {
        var g = DataGrid();
        Put(g, 0, Two(q.Number, q.At.ToString("dd.MM.yyyy HH:mm", Ru)));
        Put(g, 1, Two(q.SupplierName.Length > 0 ? q.SupplierName : "—",
            QuickSubtitle()
            + (q.SupplierDocNumber.Length > 0 ? " · № " + q.SupplierDocNumber : "") + (q.Comment.Length > 0 ? " · " + q.Comment : ""), bold: true));
        var items = Cell("—", "BrushTextSoft", 13.5);
        items.TextAlignment = TextAlignment.Right;
        items.IsVisible = !_narrow;
        Put(g, 2, items);
        var total = Cell(MoneyText.Som(q.Total), "BrushText", 14, FontWeight.SemiBold);
        total.TextAlignment = TextAlignment.Right;
        Put(g, 3, total);
        // 2026-12-06 (ревью денег, пп. 3–4): «Оплачено» и «Остаток» — по факту шагов (DebtDone / PaidDone), а не по плану; остаток долга — текущий по сделке поставщика, пока он не получен — «на момент прихода».
        var currentDebt = _quickRemaining.TryGetValue(q.Id, out var remaining) ? remaining : (double?)null;
        AddPayCells(g, q.FactPaid, q.Rest(currentDebt), q.DebtDone && q.Debt > 0.004 && currentDebt is null);
        var (text, bg, fg) = q.PayKind switch
        {
            "cash" => (T("Оплачено", "Төлөндү", "Paid", "Ödendi", "To'landi"), "BrushSuccessSoft", "BrushSuccess"),
            "drawer" => (T("Оплачено из ящика", "Кассадан төлөндү", "Paid from drawer", "Kasadan ödendi", "Kassadan to'landi"), "BrushSuccessSoft", "BrushSuccess"),
            "partial" => (T("Частично", "Жарым-жартылай", "Partly paid", "Kısmen", "Qisman"), "BrushWarningSoft", "BrushText"),
            _ => (T("В долг", "Карызга", "On credit", "Veresiye", "Qarzga"), "BrushWarningSoft", "BrushText"),
        };
        if (q.MoneyProblem || q.IsPending)
            (text, bg, fg) = ("⚠ " + text, "BrushDangerSoft", "BrushDangerOnSoft");
        var box = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var pill = SectionCards.Pill(this, text, bg, fg);
        pill.HorizontalAlignment = HorizontalAlignment.Left;
        box.Children.Add(pill);
        if (q.IsPending)
        {
            // Что именно не записано — видно в строке; кнопка «Повторить» справа доводит документ до конца с тем же Id.
            var what = (q.Debt > 0.004 && !q.DebtDone ? T("долг ", "карыз ", "debt ", "borç ", "qarz ") + MoneyText.Som(q.Debt) : "")
                + (q.Debt > 0.004 && !q.DebtDone && q.Paid > 0.004 && !q.PaidDone ? ", " : "")
                + (q.Paid > 0.004 && !q.PaidDone ? T("оплата ", "төлөм ", "payment ", "ödeme ", "to'lov ") + MoneyText.Som(q.Paid) : "");
            var miss = Cell(T("не записано: ", "жазылган жок: ", "not recorded: ", "kaydedilmedi: ", "yozilmagan: ") + what, "BrushDanger", 12);
            miss.Margin = default;
            box.Children.Add(miss);
        }
        else if (q.Debt > 0.005 && q.DueDate is { } due)
        {
            var s = Cell(T("долг ", "карыз ", "debt ", "borç ", "qarz ") + MoneyText.Som(q.Debt) + T($" до {due:dd.MM}", $" {due:dd.MM} чейин", $" by {due:dd.MM}", $" {due:dd.MM}'e kadar", $" {due:dd.MM} gacha"), "BrushTextSoft", 12);
            s.Margin = default;
            box.Children.Add(s);
        }
        Put(g, 6, box);
        // 2026-12-06 (ревью денег, п. 2): незавершённый документ можно довести до конца из истории (тот же Id: второй долг и второй расход не создаются).
        Control? retryAction = null;
        if (q.IsPending)
        {
            var retry = RowAction(T("Повторить", "Кайталоо", "Retry", "Tekrar dene", "Qayta urinish"), T("Повторить незавершённые шаги этого документа", "Бул документтин аякталбаган кадамдарын кайталоо",
                "Retry the unfinished steps of this document", "Bu belgenin tamamlanmamış adımlarını tekrarla", "Bu hujjatning tugallanmagan qadamlarini qayta bajarish"));
            retry.Click += async (_, _) => await RetryQuickAsync(q).ConfigureAwait(true);
            retryAction = retry;
        }
        var shell = RowShell(g, $"{q.Number}, {q.SupplierName}, {q.At:dd.MM.yyyy}, {MoneyText.Som(q.Total)}", () => { }, retryAction);
        ToolTip.SetTip(shell, q.ServerReceiptId.Length > 0 ? QuickReceiptApi.NotEditableText() : T("Приход одной суммой: остаток на складе не менялся. Деньги и долг записаны, сам документ виден только на этом компьютере.",
            "Бир сумма менен кирүү: кампадагы калдык өзгөргөн жок. Акча жана карыз жазылган, документтин өзү ушул компьютерде гана көрүнөт.",
            "A delivery as one amount: the stock did not change. Money and debt are recorded; the document itself is visible only on this computer.",
            "Tek tutarlık giriş: stok değişmedi. Para ve borç kaydedildi, belgenin kendisi yalnızca bu bilgisayarda görünür.",
            "Bitta summadagi kirim: ombordagi qoldiq o'zgarmadi. Pul va qarz yozilgan, hujjatning o'zi esa faqat shu kompyuterda ko'rinadi."));
        PurchaseNumberUi.AttachCopyMenu(shell, q.Number);
        return shell;
    }

    /// <summary>Оплата прихода: подпись «Закупок» этого ПК → долг, записанный журналом по приходу → «—» (сервер способ оплаты не отдаёт).</summary>
    private Control PayPill(SupplierReceipt r)
    {
        string text;
        string bg;
        string fg;
        string? sub = null;
        if (ConsignmentRules.IsConsignment(r, _notes.GetValueOrDefault(r.Id)))
        {
            // 2026-12-06 (консигнация): метка в комментарии на сервере или подпись этого ПК — «На реализации», долга при приёмке нет.
            (text, bg, fg) = (T("На реализации", "Сатууга", "On consignment", "Konsinyasyon", "Sotuvga"), "BrushPanelSoft", "BrushText");
            if (_notes.TryGetValue(r.Id, out var cn) && cn.MoneyProblem)
            {
                text = "⚠ " + text;
                bg = "BrushDangerSoft";
                fg = "BrushDangerOnSoft";
            }
        }
        else if (_notes.TryGetValue(r.Id, out var n))
        {
            (text, bg, fg) = n.PayKind switch
            {
                "cash" => (T("Оплачено", "Төлөндү", "Paid", "Ödendi", "To'landi"), "BrushSuccessSoft", "BrushSuccess"),
                "drawer" => (T("Оплачено из ящика", "Кассадан төлөндү", "Paid from drawer", "Kasadan ödendi", "Kassadan to'landi"), "BrushSuccessSoft", "BrushSuccess"),
                "partial" => (T("Частично", "Жарым-жартылай", "Partly paid", "Kısmen", "Qisman"), "BrushWarningSoft", "BrushText"),
                _ => (T("В долг", "Карызга", "On credit", "Veresiye", "Qarzga"), "BrushWarningSoft", "BrushText"),
            };
            if (n.Debt > 0.005)
                sub = T("долг ", "карыз ", "debt ", "borç ", "qarz ") + MoneyText.Som(n.Debt) + (n.DueDate is { } d ? T($" до {d:dd.MM}", $" {d:dd.MM} чейин", $" by {d:dd.MM}", $" {d:dd.MM}'e kadar", $" {d:dd.MM} gacha") : "");
            if (n.MoneyProblem)
            {
                text = "⚠ " + text;
                bg = "BrushDangerSoft";
                fg = "BrushDangerOnSoft";
            }
        }
        else if (_debtKeys.Contains(SupplierDebtRecorder.MarkerForReceipt(r.Id)))
        {
            (text, bg, fg) = (T("В долг", "Карызга", "On credit", "Veresiye", "Qarzga"), "BrushWarningSoft", "BrushText");
            // 2026-10-31 (В-7: плитка «В долг» 315,86 против 314,86 по строкам): плитка считает и долги, записанные по метке прихода, а у такой строки сумма долга не
            // показывалась — теперь показываем, и строки сходятся с плиткой.
            if (_debtAmounts.GetValueOrDefault(SupplierDebtRecorder.MarkerForReceipt(r.Id)) is var recorded && recorded > 0.005)
                sub = T("долг ", "карыз ", "debt ", "borç ", "qarz ") + MoneyText.Som(recorded);
        }
        // 2026-12-26 (живая проверка): сервер присылает paid_amount / debt_amount — вид оплаты берём из них (раньше «—» у всех приходов, сделанных не здесь).
        else if (ReceiptPaymentColumns.ServerPayKind(r) is { Length: > 0 } serverKind)
            (text, bg, fg) = serverKind switch
            {
                "cash" => (T("Оплачено", "Төлөндү", "Paid", "Ödendi", "To'landi"), "BrushSuccessSoft", "BrushSuccess"),
                "partial" => (T("Частично", "Жарым-жартылай", "Partly paid", "Kısmen", "Qisman"), "BrushWarningSoft", "BrushText"),
                _ => (T("В долг", "Карызга", "On credit", "Veresiye", "Qarzga"), "BrushWarningSoft", "BrushText"),
            };
        else
            (text, bg, fg) = ("—", "BrushPanelSoft", "BrushTextSoft");
        var box = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var pill = SectionCards.Pill(this, text, bg, fg);
        pill.HorizontalAlignment = HorizontalAlignment.Left;
        if (text == "—")
            ToolTip.SetTip(pill, T("Способ оплаты сервер NurCRM в приходе не хранит — он виден у закупок, проведённых здесь, и в карточке поставщика.",
                "NurCRM сервери төлөм ыкмасын киришке сактабайт — ал бул жерде өткөрүлгөн сатып алууларда жана жеткирүүчүнүн карточкасында көрүнөт.",
                "The NurCRM server doesn't store the payment method in a delivery — it shows for purchases made here and in the supplier card.",
                "NurCRM sunucusu ödeme yöntemini girişte saklamaz — burada yapılan alımlarda ve tedarikçi kartında görünür.",
                "NurCRM serveri to'lov usulini kirimda saqlamaydi — u shu yerda o'tkazilgan xaridlarda va yetkazib beruvchi kartasida ko'rinadi."));
        box.Children.Add(pill);
        if (sub is not null)
        {
            var s = Cell(sub, "BrushTextSoft", 12);
            s.Margin = default;
            box.Children.Add(s);
        }
        return box;
    }

    private Control OrderRow(PurchaseOrder o)
    {
        var g = DataGrid();
        Put(g, 0, Two(o.Number, o.CreatedAt.ToString("dd.MM.yyyy", Ru)));
        Put(g, 1, Two(o.SupplierName, o.Lines.Count(l => l.Qty > 0) + " " + T("поз.", "поз.", "items", "kalem", "poz."), bold: true));
        var items = Cell(o.Lines.Count(l => l.Qty > 0).ToString(CultureInfo.InvariantCulture), "BrushText", 13.5);
        items.TextAlignment = TextAlignment.Right;
        items.IsVisible = !_narrow;
        Put(g, 2, items);
        var total = Cell(MoneyText.Som(o.Total), "BrushText", 14, FontWeight.SemiBold);
        total.TextAlignment = TextAlignment.Right;
        Put(g, 3, total);
        var (text, bg, fg) = OrderState(o);
        var state = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var pill = SectionCards.Pill(this, text, bg, fg);
        pill.HorizontalAlignment = HorizontalAlignment.Left;
        state.Children.Add(pill);
        if (o.State == "partial")
        {
            var left = Cell(T("осталось принять ", "кабыл алуу калды ", "left to receive ", "kalan ", "qoldi ") + o.Lines.Count(l => l.Left > 0.0005) + " " + T("поз.", "поз.", "items", "kalem", "poz."), "BrushTextSoft", 12);
            left.Margin = default;
            state.Children.Add(left);
        }
        Put(g, 4, state);
        Button? action = null;
        if (o.IsOpen)
        {
            action = RowAction(T("Принять", "Кабыл алуу", "Receive", "Kabul et", "Qabul qilish"), T("Принять товар по заказу", "Буйрутма боюнча товар кабыл алуу", "Receive goods for this order", "Siparişe göre mal kabul et", "Buyurtma bo'yicha tovar qabul qilish"));
            action.Click += (_, _) => OpenReceive(ReceivePrefill.FromOrder(o));
        }
        var orderShell = RowShell(g, $"{o.Number} {o.SupplierName} — {text}", () => _ = ShowOrderAsync(o), action);
        PurchaseNumberUi.AttachCopyMenu(orderShell, o.Number);
        return orderShell;
    }

    internal static (string Text, string Bg, string Fg) OrderState(PurchaseOrder o) => o.State switch
    {
        "sent" => (T("Отправлен", "Жөнөтүлдү", "Sent", "Gönderildi", "Yuborildi"), "BrushPanelSoft", "BrushText"),
        "partial" => (T("Принят частично", "Жарым-жартылай кабыл алынды", "Partly received", "Kısmen kabul edildi", "Qisman qabul qilindi"), "BrushWarningSoft", "BrushText"),
        "received" => (T("Принят", "Кабыл алынды", "Received", "Kabul edildi", "Qabul qilindi"), "BrushSuccessSoft", "BrushSuccess"),
        "cancelled" => (T("Отменён", "Жокко чыгарылды", "Cancelled", "İptal edildi", "Bekor qilindi"), "BrushPanelSoft", "BrushTextSoft"),
        _ => (T("Черновик", "Долбоор", "Draft", "Taslak", "Qoralama"), "BrushPanelSoft", "BrushTextSoft"),
    };

    private Control ReturnRow(SupplierReturnInfo r)
    {
        var g = DataGrid();
        var returnCode = DocumentNumbering.Text(DocSeries.Return, r.Id, DocumentNumbering.ShortCode(r.Id)); // 2026-10-30: номер возврата ВП-2026-000123
        var returnNumber = DocumentNumbering.Shown(returnCode, r.Id); // 2026-12-05
        Put(g, 0, Two(returnNumber, r.CreatedAt?.ToString("dd.MM.yyyy HH:mm", Ru) ?? "—"));
        Put(g, 1, Two(r.SupplierName, string.Join(", ", r.Lines.Take(2).Select(l => l.ProductName)) + (r.Lines.Count > 2 ? ", …" : ""), bold: true));
        var items = Cell(r.Lines.Count.ToString(CultureInfo.InvariantCulture), "BrushText", 13.5);
        items.TextAlignment = TextAlignment.Right;
        items.IsVisible = !_narrow;
        Put(g, 2, items);
        var total = Cell(MoneyText.Som(r.Total), "BrushText", 14, FontWeight.SemiBold);
        total.TextAlignment = TextAlignment.Right;
        Put(g, 3, total);
        var money = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var pill = SectionCards.Pill(this, SupplierReturnsWindow.CompensationName(r.Compensation),
            r.Compensation == "cash" ? "BrushSuccessSoft" : r.Compensation == "debt_offset" ? "BrushWarningSoft" : "BrushPanelSoft",
            r.Compensation == "cash" ? "BrushSuccess" : "BrushText");
        pill.HorizontalAlignment = HorizontalAlignment.Left;
        money.Children.Add(r.EditState.IsVoided && ReturnEditFlows.VoidedPill(this, r.EditState) is { } voided ? voided : pill); // 2026-11-10: аннулированный — плашкой
        var reason = Cell(SupplierReturnsWindow.ReasonName(r.Reason) + (r.Comment.Length > 0 ? " · " + r.Comment : ""), "BrushTextSoft", 12);
        reason.Margin = default;
        reason.MaxLines = 1;
        reason.TextTrimming = TextTrimming.CharacterEllipsis;
        money.Children.Add(reason);
        Put(g, 4, money);
        var returnShell = RowShell(g, $"{returnNumber}, {r.SupplierName}, {r.CreatedAt:dd.MM.yyyy}, {MoneyText.Som(r.Total)}", () => _ = ShowReturnAsync(r), null);
        PurchaseNumberUi.AttachCopyMenu(returnShell, returnCode);
        return returnShell;
    }

    private StackPanel Two(string main, string sub, bool bold = false)
    {
        var p = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var a = Cell(main, "BrushText", bold ? 14 : 13.5, bold ? FontWeight.SemiBold : FontWeight.Normal);
        a.Margin = default;
        a.MaxLines = 2;
        a.TextTrimming = TextTrimming.CharacterEllipsis;
        p.Children.Add(a);
        if (sub.Length > 0)
        {
            var b = Cell(sub, "BrushTextSoft", 12);
            b.Margin = default;
            b.MaxLines = 1;
            b.TextTrimming = TextTrimming.CharacterEllipsis;
            p.Children.Add(b);
        }
        return p;
    }

    private static void Put(Grid g, int col, Control c)
    {
        Grid.SetColumn(c, col);
        g.Children.Add(c);
    }

    internal TextBlock Cell(string text, string brush, double size, FontWeight? weight = null)
    {
        var t = new TextBlock
        {
            Text = text, FontSize = size, FontWeight = weight ?? FontWeight.Normal, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        t.Classes.Add("num");
        Use(t, TextBlock.ForegroundProperty, brush);
        return t;
    }

    // ------------------------------------------------------------------ подробности, возврат

    /// <summary>2026-11-03 (С-06, В-18): может ли сервер удалять приходы — не дольше 8 с (раньше без срока ДО показа списка: пустой экран до 55 с). Не ответил — кнопки «Удалить» нет.</summary>
    private async Task<bool> CanDeleteWithinBudgetAsync()
    {
        try
        {
            return await ServerAnswerWait.ForegroundAsync("receipt_delete", t => _svc.CanDeleteReceiptsAsync(t)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Закупки: возможность удаления приходов не проверена ({ServerOutageMonitor.Describe(ex)}) — кнопка «Удалить» скрыта.", "WARNING");
            return false;
        }
    }

    private bool _openingReceipt;

    private async Task ShowReceiptAsync(SupplierReceipt r, string? highlightProductId = null)
    {
        // 2026-11-03 (С-06, В-18): повторный клик, пока накладная грузится, не открывает второе окно.
        if (_openingReceipt)
            return;
        var detail = r;
        InvoiceDocumentWindow dialog;
        // 2026-11-21 (жалоба «чек открывается дважды»): флаг держится от запроса до закрытия окна накладной (раньше — только пока грузится состав,
        // а у прихода с уже загруженным составом защиты не было вовсе — второй щелчок открывал вторую накладную). Снимается в finally.
        _openingReceipt = true;
        try
        {
            if (r.Lines.Count == 0)
            {
                try
                {
                    // 2026-11-03: не дольше 8 с (было 30 с до показа окна).
                    detail = await ServerAnswerWait.ForegroundAsync("receipt/get", t => _svc.GetReceiptAsync(r.Id, t)).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"Закупки: приход {r.Id} не загружен ({ex.Message}).", "WARNING");
                }
            }
            // 2026-10-30: из реестра «Покупки» (двойной щелчок по позиции) — строка товара подсвечена.
            // 2026-10-30: «Позиции прихода» заменены формой «Накладная прихода» (просмотр, печать, PDF, CSV, правка количества владельцем); «Вернуть»/«Повторить» остаются.
            dialog = new InvoiceDocumentWindow(detail, _notes.GetValueOrDefault(r.Id), _debtKeys.Contains(SupplierDebtRecorder.MarkerForReceipt(r.Id)), SupplierById(detail.SupplierId),
                highlightProductId is { Length: > 0 } ? new PurchaseReceiptContext(highlightProductId, null) : null, showReturnRepeat: true);
            await dialog.ShowDialog(this).ConfigureAwait(true);
        }
        finally
        {
            _openingReceipt = false; // до разбора действия: «edited» открывает накладную заново (рекурсия) — флаг к тому моменту уже снят
        }
        switch (dialog.Action)
        {
            case "edited":
                // приход исправлен — список перечитываем и открываем накладную заново, уже с новой версией
                await ReloadAsync().ConfigureAwait(true);
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    var fresh = await _svc.GetReceiptAsync(r.Id, cts.Token).ConfigureAwait(true);
                    await ShowReceiptAsync(fresh, highlightProductId).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"Закупки: исправленный приход {r.Id} не перечитан ({ex.Message}).", "WARNING");
                }
                break;
            case "return":
                await ReturnAsync(detail.SupplierId, detail.Id).ConfigureAwait(true);
                break;
            case "repeat":
                OpenReceive(ReceivePrefill.FromReceipt(detail));
                break;
        }
    }

    private async Task ShowOrderAsync(PurchaseOrder o)
    {
        var dialog = new PurchaseOrderDialog(o, SupplierById(o.SupplierId));
        await dialog.ShowDialog(this).ConfigureAwait(true);
        switch (dialog.Action)
        {
            case "receive":
                OpenReceive(ReceivePrefill.FromOrder(o));
                break;
            case "edit":
                OpenRecommend(o);
                break;
            case "cancel":
                PurchasesStore.SetOrderStatus(o.Id, "cancelled");
                PosLogger.Log($"Закупки: заказ {o.Number} отменён.", "INFO");
                break;
            case "delete":
                PurchasesStore.DeleteOrder(o.Id);
                PosLogger.Log($"Закупки: заказ {o.Number} удалён.", "INFO");
                break;
        }
        BuildTabs();
        Render();
    }

    private async Task ShowReturnAsync(SupplierReturnInfo r)
    {
        var lines = r.Lines.Select(l => (l.ProductName, Q(l.Qty) + " " + (l.Unit.Length > 0 ? l.Unit : "шт"), MoneyText.Som(l.PurchasePrice), MoneyText.Som(l.Total))).ToList();
        var info = new StackPanel { Spacing = 6 };
        info.Children.Add(Cell(SupplierReturnsWindow.CompensationName(r.Compensation) + " · " + SupplierReturnsWindow.ReasonName(r.Reason), "BrushText", 13.5));
        if (r.Comment.Length > 0)
            info.Children.Add(Cell(r.Comment, "BrushTextSoft", 13));
        info.Children.Add(SectionCards.LinesTable(this, lines, T("Товар", "Товар", "Product", "Ürün", "Mahsulot"), T("Кол-во", "Саны", "Qty", "Adet", "Soni"),
            T("Цена", "Баасы", "Price", "Fiyat", "Narx"), T("Сумма", "Сумма", "Amount", "Tutar", "Summa")));
        var w = new Window { Title = T("Возврат поставщику", "Жеткирүүчүгө кайтаруу", "Return to supplier", "Tedarikçiye iade", "Yetkazib beruvchiga qaytarish") };
        // 2026-11-10 (ТЗ «правка и аннулирование 24 ч»): плашка «АННУЛИРОВАН» и кнопки «Редактировать / Удалить / История» (только при признаке сервера и can_edit/can_void).
        if (ReturnEditFlows.VoidedPill(this, r.EditState) is { } voided)
        {
            voided.HorizontalAlignment = HorizontalAlignment.Left;
            info.Children.Insert(0, voided);
        }
        // 2026-11-12 (правка накладной возврата): печать/PDF/Word/Excel и здесь (как в «Возвратах поставщикам» и карточке поставщика); хозяин кнопок — само окно
        // возврата `w` (раньше — окно «Закупок»: окно правки открывалось с владельцем под этим модальным окном).
        info.Children.Add(SupplierReturnDocUi.Bar(w, () => r, SupplierById(r.SupplierId)));
        info.Children.Add(ReturnEditFlows.SupplierBar(w, r, async () =>
        {
            w.Close();
            await ReloadAsync().ConfigureAwait(true);
        }));
        SectionCards.AsModal(w, 620);
        var close = SectionCards.Cancel(T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        close.Click += (_, _) => w.Close();
        w.Content = SectionCards.Shell(w.Title, $"{ReturnEditFlows.SupplierNumber(r)} · {r.SupplierName} · {r.CreatedAt:dd.MM.yyyy HH:mm} · {MoneyText.Som(r.Total)}", info, SectionCards.Buttons(close));
        await w.ShowDialog(this).ConfigureAwait(true);
    }

    private SupplierInfo? SupplierById(string? id) => string.IsNullOrEmpty(id) ? null : _filterSupplier.All.FirstOrDefault(s => s.Id == id);

    private readonly Dictionary<string, PendingIdempotencyKey> _deleteKeys = new(); // 2026-11-01: ключи повтора удаления прихода (по id накладной)

    /// <summary>2026-10-31: «Удалить» приход — подтверждение, причина (5–500 знаков, как у правки), DELETE suppliers/receipts/{id}/.
    /// Отказ сервера (есть продажи после прихода, возвраты, оплаченный долг, нет права) показывается его текстом.</summary>
    private async Task DeleteReceiptAsync(SupplierReceipt r, string number)
    {
        var ask = T($"Удалить приход {number} от {r.SupplierName} на {MoneyText.Som(r.Total)}?\n\nОстаток по его позициям спишется, долг поставщику по нему отменится. Если после прихода были продажи этих товаров, возврат поставщику или оплата долга — сервер откажет.",
            $"{number} кирүүсүн ({r.SupplierName}, {MoneyText.Som(r.Total)}) өчүрөсүзбү?\n\nПозициялар боюнча калдык алынат, жеткирүүчүгө карыз жокко чыгат. Кирүүдөн кийин сатуу, жеткирүүчүгө кайтаруу же карызды төлөө болсо — сервер четке кагат.",
            $"Delete delivery {number} from {r.SupplierName} for {MoneyText.Som(r.Total)}?\n\nStock for its items will be written off and the supplier debt cancelled. If those goods were sold, returned to the supplier or the debt was paid after the delivery, the server will refuse.",
            $"{number} girişi ({r.SupplierName}, {MoneyText.Som(r.Total)}) silinsin mi?\n\nKalemlerin stoku düşülür, tedarikçi borcu iptal edilir. Girişten sonra satış, tedarikçiye iade veya borç ödemesi olduysa sunucu reddeder.",
            $"{number} kirimi ({r.SupplierName}, {MoneyText.Som(r.Total)}) o'chirilsinmi?\n\nPozitsiyalar qoldig'i yechiladi, yetkazib beruvchiga qarz bekor qilinadi. Kirimdan keyin sotuv, qaytarish yoki qarz to'lovi bo'lsa — server rad etadi.");
        if (await PosMessageBox.ShowModalAsync(this, ask, T("Удаление прихода", "Кирүүнү өчүрүү", "Delete delivery", "Girişi sil", "Kirimni o'chirish"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning,
                confirmText: T("Удалить", "Өчүрүү", "Delete", "Sil", "O'chirish"), cancelText: T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
                danger: true).ConfigureAwait(true) != MessageBoxResult.Yes)
            return;

        var input = new SimpleInputDialog(T("Причина удаления", "Өчүрүү себеби", "Reason for deletion", "Silme nedeni", "O'chirish sababi"),
            T("Причина (от 5 знаков):", "Себеп (5 белгиден):", "Reason (at least 5 characters):", "Neden (en az 5 karakter):", "Sabab (kamida 5 belgi):"),
            confirmText: T("Удалить", "Өчүрүү", "Delete", "Sil", "O'chirish"));
        if (!await input.ShowDialog<bool>(this).ConfigureAwait(true))
            return;
        var reason = input.Result.Trim();
        if (reason.Length is < 5 or > 500)
        {
            await PosMessageBox.ShowModalAsync(this,
                T("Причина должна быть от 5 до 500 знаков. Приход не удалён.", "Себеп 5тен 500 белгиге чейин болушу керек. Кирүү өчүрүлгөн жок.",
                    "The reason must be 5 to 500 characters. The delivery was not deleted.", "Neden 5 ile 500 karakter arasında olmalı. Giriş silinmedi.",
                    "Sabab 5 dan 500 belgigacha bo'lishi kerak. Kirim o'chirilmadi."),
                T("Удаление прихода", "Кирүүнү өчүрүү", "Delete delivery", "Girişi sil", "Kirimni o'chirish"), MessageBoxButton.OK, MessageBoxImage.Warning).ConfigureAwait(true);
            return;
        }

        var knownVersion = r.Version;
        for (var round = 0; ; round++)
        try
        {
            // 2026-11-01 (код-ревью): один ключ на накладную, пока нет ответа по существу (PendingIdempotencyKey): повтор после тайм-аута не даст ложный 404/409.
            if (!_deleteKeys.TryGetValue(r.Id, out var deleteKey))
                _deleteKeys[r.Id] = deleteKey = new PendingIdempotencyKey();
            var deleteKeyValue = deleteKey.Get(r.Id + "|" + reason + "|v" + knownVersion);
            await _svc.DeleteReceiptAsync(r.Id, reason, deleteKeyValue, default, knownVersion).ConfigureAwait(true);
            deleteKey.OnSuccess();
            PosLogger.Log($"Закупки: приход {number} ({r.Id}) удалён, причина: {reason}.", "INFO");
            await ReloadAsync().ConfigureAwait(true);
            if (_tab == "registry")
                _registry?.Reload();
            return;
        }
        catch (ReceiptChangedException changed) when (round == 0)
        {
            // 2026-11-06 (аудит №5, Л5-13): приход изменили на другом устройстве, пока его удаляли (412). Сервер ничего не удалил. Список перечитывается, пользователь видит, что изменилось,
            // и только после нового подтверждения удаление повторяется — уже с НОВЫМ ключом и актуальной версией (раньше касса молча удаляла новую версию, например приход на 1 500 вместо 500).
            _deleteKeys.Remove(r.Id);
            await ReloadAsync().ConfigureAwait(true);
            if (_tab == "registry")
                _registry?.Reload();
            var now = changed.Current;
            var nowText = now is null
                ? T("данные прихода получить не удалось", "кирүүнүн маалыматын алуу мүмкүн болгон жок", "the delivery details could not be loaded", "giriş bilgileri alınamadı", "kirim ma'lumotlarini olib bo'lmadi")
                : $"{MoneyText.Som(now.Total)}, {now.ItemsCount} " + T("поз.", "позиция", "items", "kalem", "pozitsiya");
            var again = T($"Приход {number} изменили на другом устройстве, пока вы его удаляли. Ничего не удалено.\n\nВы подтверждали: {MoneyText.Som(r.Total)}, {r.ItemsCount} поз.\nСейчас: {nowText}.\n\nСписок обновлён. Удалить приход в его нынешнем виде?",
                $"{number} кирүүсүн сиз өчүрүп жатканда башка түзмөктө өзгөрттү. Эч нерсе өчүрүлгөн жок.\n\nСиз ырастаганыңыз: {MoneyText.Som(r.Total)}, {r.ItemsCount} позиция.\nАзыр: {nowText}.\n\nТизме жаңыртылды. Кирүүнү азыркы түрүндө өчүрөсүзбү?",
                $"Delivery {number} was changed on another device while you were deleting it. Nothing was deleted.\n\nYou confirmed: {MoneyText.Som(r.Total)}, {r.ItemsCount} items.\nNow: {nowText}.\n\nThe list was refreshed. Delete the delivery as it is now?",
                $"{number} girişi siz silerken başka bir cihazda değiştirildi. Hiçbir şey silinmedi.\n\nOnayladığınız: {MoneyText.Som(r.Total)}, {r.ItemsCount} kalem.\nŞimdi: {nowText}.\n\nListe güncellendi. Giriş şu anki haliyle silinsin mi?",
                $"{number} kirimi siz o'chirayotganda boshqa qurilmada o'zgartirildi. Hech narsa o'chirilmadi.\n\nSiz tasdiqlagan: {MoneyText.Som(r.Total)}, {r.ItemsCount} pozitsiya.\nHozir: {nowText}.\n\nRo'yxat yangilandi. Kirim hozirgi holida o'chirilsinmi?");
            if (changed.CurrentVersion <= 0
                || await PosMessageBox.ShowModalAsync(this, again, T("Удаление прихода", "Кирүүнү өчүрүү", "Delete delivery", "Girişi sil", "Kirimni o'chirish"),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    confirmText: T("Удалить", "Өчүрүү", "Delete", "Sil", "O'chirish"), cancelText: T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
                    danger: true).ConfigureAwait(true) != MessageBoxResult.Yes)
                return;
            knownVersion = changed.CurrentVersion;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (_deleteKeys.TryGetValue(r.Id, out var failedKey))
                failedKey.OnError(ex); // исход неизвестен (тайм-аут, 5xx) — ключ остаётся для повтора; отказ по существу — забыт
            PosLogger.Log($"Закупки: приход {number} ({r.Id}) не удалён: {ex.Message}", "WARNING");
            await PosMessageBox.ShowModalAsync(this,
                // 2026-11-05 (сервер ceba67c): 409 negative_stock / has_returns / debt_already_paid — понятные тексты на языке кассы, остальное — слова сервера.
                T("Приход не удалён: ", "Кирүү өчүрүлгөн жок: ", "The delivery was not deleted: ", "Giriş silinmedi: ", "Kirim o'chirilmadi: ") + (ServerErrorCodes.Friendly(ex) ?? ServerOutageMonitor.FriendlyError(ex, showServerText: true)), // 2026-12-07 (аудит 07.12, п. 10)
                T("Удаление прихода", "Кирүүнү өчүрүү", "Delete delivery", "Girişi sil", "Kirimni o'chirish"), MessageBoxButton.OK, MessageBoxImage.Warning).ConfigureAwait(true);
            return;
        }
    }

    /// <summary>«Вернуть» в строке / «Возврат поставщику» наверху — окно возврата «Возвратов поставщикам» (с этим поставщиком и приходом).</summary>
    private async Task ReturnAsync(string? supplierId, string? receiptId)
    {
        var dialog = new SupplierReturnDialog(supplierId, receiptId);
        if (await dialog.ShowDialog<bool>(this).ConfigureAwait(true))
        {
            PosLogger.Log($"Закупки: оформлен возврат поставщику {supplierId} (приход {receiptId ?? "—"}).", "INFO");
            await ReloadAsync().ConfigureAwait(true);
            if (_tab == "registry")
                _registry?.Reload(); // 2026-10-30: возврат изменил суммы документов реестра
        }
    }

    // ------------------------------------------------------------------ страницы поверх списка

    private void ShowSub(Control page)
    {
        // Состояние новой страницы уже задано (OpenReceive/OpenRecommend) — здесь только смена страницы.
        if (_sub is not null)
            _host.Children.Remove(_sub);
        _sub = page;
        _main.IsVisible = false;
        _host.Children.Add(page);
    }

    private void CloseSub()
    {
        if (_sub is not null)
            _host.Children.Remove(_sub);
        _sub = null;
        _receive?.Detach?.Invoke(); // 2026-11-07 (Б-J1): страница приёма закрыта — снимаем подписку на статическое событие
        _receive = null;
        _recommend = null;
        _main.IsVisible = true;
        BuildTabs();
        Render();
        RegistryAfterSub();
    }

    /// <summary>Отступы страницы — как у списка (в программе владельца — поля раздела).</summary>
    private Thickness PageMargin => _main.Margin;

    // ------------------------------------------------------------------ стили строк

    /// <summary>Строка-кнопка во всю ширину — как строка «Поставщиков».</summary>
    private void AddRowStyles()
    {
        static Style S(Func<Selector?, Selector> sel, params (AvaloniaProperty P, object V)[] setters)
        {
            var st = new Style(sel);
            foreach (var (p, v) in setters)
                st.Setters.Add(new Setter(p, v));
            return st;
        }
        Styles.Add(S(x => x.OfType<Button>().Class("pur-row"),
            (Button.BackgroundProperty, Brushes.Transparent), (Button.BorderThicknessProperty, new Thickness(0)), (Button.CornerRadiusProperty, new CornerRadius(0)),
            (Button.PaddingProperty, new Thickness(16, 9, 4, 9)), (Button.MinHeightProperty, 56.0),
            (Button.HorizontalAlignmentProperty, HorizontalAlignment.Stretch), (Button.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
            (Button.VerticalContentAlignmentProperty, VerticalAlignment.Center), (Button.CursorProperty, new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand))));
        Styles.Add(S(x => x.OfType<Button>().Class("pur-row").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"),
            (ContentPresenter.BackgroundProperty, Brushes.Transparent)));
        Styles.Add(S(x => x.OfType<Button>().Class("pur-row").Class(":pointerover").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"),
            (ContentPresenter.BackgroundProperty, new DynamicResourceExtension("BrushPanelSoft"))));
        Styles.Add(S(x => x.OfType<Button>().Class("pur-row").Class(":pressed").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"),
            (ContentPresenter.BackgroundProperty, new DynamicResourceExtension("BrushPanelPressed"))));
        Styles.Add(S(x => x.OfType<Button>().Class("pur-row").Class(":focus-visible").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"),
            (ContentPresenter.BorderBrushProperty, new DynamicResourceExtension("BrushText")), (ContentPresenter.BorderThicknessProperty, new Thickness(2))));
    }

    internal void Use(AvaloniaObject target, AvaloniaProperty property, string key) =>
        target.Bind(property, (target is Control own ? own : this).GetResourceObservable(key));
}
