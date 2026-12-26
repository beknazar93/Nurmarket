using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>
/// 2026-12-17 (владелец: «для магазинов в конце года они отчёт дают — ТМЗ отчёт»): «Отчёт по ТМЗ» (оборотная ведомость) — программа владельца, модуль Маркетплейса.
/// Период с — по (кнопки «Этот месяц», «Этот год», «Прошлый год»); по каждому товару остаток на начало, приход, расход и остаток на конец (количество и сумма);
/// отбор по категории и поиск; итог; выгрузка в Excel; по выбранной строке — разбивка прихода и расхода по видам операций (если сервер её прислал).
/// Числа приходят с сервера (<see cref="StockTurnoverApi"/>, GET stock/turnover/?from=&amp;to=): пока только количество, суммы — «—»; касса себестоимость не считает. Запрос идёт всегда (признак <see cref="ServerCapabilities.StockTurnover"/> сервером не подтверждён).
/// Пока сервер отчёта не отдаёт, окно честно пишет об этом и цифр не показывает. Размер шрифта — из шкалы темы (ThemedText), цвета — из кистей темы; собрано в коде, помещается на 1024×640.
/// </summary>
public sealed class StockTurnoverWindow : Window
{
    private readonly Func<TurnoverQuery, CancellationToken, Task<StockTurnoverReport?>> _fetch;
    private readonly Func<CancellationToken, Task<IReadOnlyList<PromotionRef>>> _loadCategories;
    private readonly CheckBox _onlyMoved = new() { MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _deleted = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _costsNote = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private DataGridTemplateColumn? _revalCol;
    private List<PromotionRef> _serverCategories = [];
    private readonly CalendarDatePicker _from = new() { SelectedDateFormat = CalendarDatePickerFormat.Short, MinHeight = 44, MinWidth = 150 };
    private readonly CalendarDatePicker _to = new() { SelectedDateFormat = CalendarDatePickerFormat.Short, MinHeight = 44, MinWidth = 150 };
    private readonly ComboBox _category = new() { MinHeight = 44, Height = 44, MinWidth = 200, VerticalContentAlignment = VerticalAlignment.Center }; // 2026-12-20: Height как у кнопок рядом (44) — поле «Категория» не выше и не ниже соседей
    private readonly TextBox _search = new() { MinHeight = 44, MinWidth = 220 };
    private readonly Button _show = new() { MinHeight = 44, Padding = new Thickness(16, 0) };
    private readonly Button _export = new() { MinHeight = 44, Padding = new Thickness(16, 0), IsEnabled = false };
    private readonly Button[] _quick = [new(), new(), new()];
    private readonly TextBlock _status = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private readonly KpiTileGrid _totals = new() { MinTileWidth = 110, Spacing = 8 }; // 2026-12-18: было 200 — пять-шесть плиток в один ряд и на окне 800 px (сумма внутри уменьшается Viewbox'ом), не вторым рядом
    private readonly TextBlock _totalsNote = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        CanUserSortColumns = true,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        MinHeight = TableMinHeight,
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
    };
    // 2026-12-18 (баг владельца: на малом окне часть скрыта): таблице гарантировано место на ~5 строк, разбивка выбранной строки — под таблицей, не выше DetailsMaxHeight и со своей прокруткой;
    // если окно ниже, прокручивается всё окно целиком (TopFillPanel в ScrollViewer), а не режется содержимое.
    private const double TableMinHeight = 280;
    private const double DetailsMaxHeight = 110;
    private readonly Border _details = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 6, 6, 6), MaxHeight = DetailsMaxHeight, IsVisible = false, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Border _incomplete = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 6), IsVisible = false, Margin = new Thickness(0, 0, 0, 6) };
    private readonly Grid _body = new() { RowDefinitions = new RowDefinitions("*,Auto,Auto") };
    private readonly StackPanel _totalsBox = new() { Spacing = 4, Margin = new Thickness(0, 6, 0, 8) };
    private readonly TopFillPanel _layout = new() { Margin = new Thickness(20, 14, 20, 16) };
    private readonly Border _unsupported = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(24), IsVisible = false };
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(600) }; // с серверным поиском — реже ходим на сервер
    private readonly CancellationTokenSource _closing = new();

    private List<StockTurnoverRow> _all = [];
    private TurnoverSums? _serverTotals;
    private bool? _complete;
    private string? _ledgerSince;
    private DateTime _loadedFrom, _loadedTo;
    // 2026-12-22 (повторный аудит 22.12): отчёт обрезан на пределе страниц; когда загружен — «данные на ЧЧ:мм»
    private bool _truncated;
    private DateTime _loadedAt;
    private bool _costsHidden;
    private int? _deletedCount;
    private bool _loaded;
    private bool _loading;
    private bool _updating;
    // 2026-12-23 (аудит №4): смена фильтра во время загрузки отменяет устаревший запрос; повтор того же фильтра за 5 минут — из памяти
    private CancellationTokenSource? _loadCts;
    private readonly Dictionary<string, (StockTurnoverReport Report, DateTime At)> _cache = new(StringComparer.Ordinal);

    public StockTurnoverWindow() : this(null)
    {
    }

    /// <summary>Фильтры (категория, поиск, «только с движением») считает сервер — тогда и итог серверный. Признак stock_turnover нет — отбор делает сама касса по загруженным строкам (запасной путь).</summary>
    private static bool ServerFilters => ServerCapabilities.Has(ServerCapabilities.StockTurnover);

    /// <param name="fetch">Чем загружать отчёт (для проверок); по умолчанию — запрос к серверу.</param>
    /// <param name="loadCategories">Откуда брать категории с id для фильтра (для проверок); по умолчанию — api/main/categories/.</param>
    public StockTurnoverWindow(Func<TurnoverQuery, CancellationToken, Task<StockTurnoverReport?>>? fetch, Func<CancellationToken, Task<IReadOnlyList<PromotionRef>>>? loadCategories = null)
    {
        _fetch = fetch ?? ((q, ct) => StockTurnoverApi.FetchAsync(q.From, q.To, q.CategoryId, q.Search, null, ct, null, q.OnlyMoved, q.Progress));
        _loadCategories = loadCategories ?? (ct => StockTurnoverApi.CategoriesAsync(null, ct));
        Title = StockTurnoverExport.FileTitle;
        Width = 1100;
        Height = 680;
        MinWidth = 800; // 2026-12-18: было 900 — на меньшем окне таблица листается вбок, плитки уменьшаются, окно листается вниз
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("BrushWindowBackdrop"));
        EscapeKey.Attach(this);
        Closed += (_, _) => { _closing.Cancel(); _searchTimer.Stop(); };
        // 2026-12-22 (повторный аудит 22.12): F5 — загрузить отчёт заново, как «Показать»
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.F5 && e.KeyModifiers == Avalonia.Input.KeyModifiers.None && !e.Handled && _show.IsEnabled)
            {
                e.Handled = true;
                LoadAsync().FireAndForget("ТМЗ: F5");
            }
        };

        var today = ServerClock.Today; // 2026-12-24 (независимый аудит владельца №15, п. 6): «сегодня» по часам сервера, а не ПК
        _from.SelectedDate = new DateTime(today.Year, 1, 1);
        _to.SelectedDate = today;
        Avalonia.Automation.AutomationProperties.SetName(_from, Tr.T("Период с", "Мөөнөт башталышы", "Period from", "Dönem başı", "Davr boshi"));
        Avalonia.Automation.AutomationProperties.SetName(_to, Tr.T("Период по", "Мөөнөт аягы", "Period to", "Dönem sonu", "Davr oxiri"));
        Avalonia.Automation.AutomationProperties.SetName(_category, Tr.T("Категория", "Категория", "Category", "Kategori", "Kategoriya"));
        Avalonia.Automation.AutomationProperties.SetName(_search, Tr.T("Поиск", "Издөө", "Search", "Ara", "Qidiruv"));
        _search.Watermark = Tr.T("Товар, штрихкод, категория", "Товар, штрихкод, категория", "Product, barcode, category", "Ürün, barkod, kategori", "Mahsulot, shtrixkod, kategoriya");
        _show.Content = Tr.T("Показать", "Көрсөтүү", "Show", "Göster", "Ko'rsatish");
        _show.Classes.Add("sec-primary");
        _export.Content = Tr.T("Выгрузить в Excel", "Excel'ге жүктөө", "Export to Excel", "Excel'e aktar", "Excel'ga yuklash");
        _export.Classes.Add("sec-outline");
        var quickNames = new[]
        {
            Tr.T("Этот месяц", "Ушул ай", "This month", "Bu ay", "Shu oy"),
            Tr.T("Этот год", "Ушул жыл", "This year", "Bu yıl", "Shu yil"),
            Tr.T("Прошлый год", "Өткөн жыл", "Last year", "Geçen yıl", "O'tgan yil"),
        };
        for (var i = 0; i < _quick.Length; i++)
        {
            _quick[i].Content = quickNames[i];
            _quick[i].MinHeight = 44;
            _quick[i].Padding = new Thickness(14, 0);
            _quick[i].Classes.Add("sec-outline");
            var kind = i;
            _quick[i].Click += async (_, _) => { SetQuickPeriod(kind); await LoadAsync().ConfigureAwait(true); };
        }
        _show.Click += async (_, _) => await LoadAsync().ConfigureAwait(true);
        _export.Click += async (_, _) => await ExportAsync().ConfigureAwait(true);
        _category.SelectionChanged += (_, _) => { if (!_updating) OnFilterChanged(); };
        RefreshCategories(); // 2026-12-26 (живая проверка: до первой загрузки список «Категория» был пустым) — сразу «Все категории»
        _onlyMoved.Content = Tr.T("Только с движением", "Кыймылы барлар гана", "Only with movement", "Yalnızca hareketli", "Faqat harakatlilar");
        _onlyMoved.IsCheckedChanged += (_, _) => { if (!_updating) OnFilterChanged(); };
        _search.TextChanged += (_, _) => { if (!ServerFilters) { OnFilterChanged(); return; } _searchTimer.Stop(); _searchTimer.Start(); }; // 2026-12-17: задержка только когда ходим на сервер; местный отбор — сразу
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); OnFilterChanged(); };
        _grid.SelectionChanged += (_, _) => ShowDetails(_grid.SelectedItem as RowVm);
        Soft(_status);
        Soft(_totalsNote);
        Soft(_costsNote);
        Soft(_deleted);
        PanelLook(_grid);
        PanelLook(_details);
        PanelLook(_unsupported);

        var top = new StackPanel(); // 2026-12-18: верхняя часть (заголовок, фильтры, статус, итог) — по высоте содержимого, остальное окно — таблица
        var head = new StackPanel { Spacing = 4 };
        head.Children.Add(Strong(new ThemedText("NurFontTitle") { Text = Title, TextWrapping = TextWrapping.Wrap }));
        head.Children.Add(Soft(new ThemedText("NurFontCaption")
        {
            TextWrapping = TextWrapping.Wrap,
            Text = Tr.T("Остаток на начало, приход, расход и остаток на конец по каждому товару за выбранный период — для годового отчёта по ТМЗ.",
                "Тандалган мезгил үчүн ар бир товар боюнча башталгыч калдык, кириш, чыгыш жана акыркы калдык — ТМЗ боюнча жылдык отчёт үчүн.",
                "Opening balance, incoming, outgoing and closing balance for each product over the chosen period — for the annual inventory report.",
                "Seçilen dönem için her ürünün dönem başı stoku, girişi, çıkışı ve dönem sonu stoku — yıllık stok raporu için.",
                "Tanlangan davr uchun har bir mahsulot bo'yicha boshlang'ich qoldiq, kirim, chiqim va yakuniy qoldiq — yillik TMZ hisoboti uchun."),
        }));
        top.Children.Add(head);

        // фильтры — WrapPanel: на узком окне переносятся на вторую строку и не налезают друг на друга
        var filters = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 2) };
        void Add(Control c, string? caption = null)
        {
            var cell = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 10, 6), VerticalAlignment = VerticalAlignment.Bottom };
            cell.Children.Add(Soft(new ThemedText("NurFontCaption") { Text = caption ?? " " }));
            cell.Children.Add(c);
            filters.Children.Add(cell);
        }
        Add(_from, Tr.T("С", "Башталышы", "From", "Başlangıç", "Boshlanishi"));
        Add(_to, Tr.T("По", "Аягы", "To", "Bitiş", "Tugashi"));
        foreach (var q in _quick)
            Add(q);
        Add(_show);
        Add(_category, Tr.T("Категория", "Категория", "Category", "Kategori", "Kategoriya"));
        Add(_search, Tr.T("Поиск", "Издөө", "Search", "Ara", "Qidiruv"));
        Add(_onlyMoved);
        Add(_export);
        top.Children.Add(filters);
        top.Children.Add(_status);

        // итог — в верхней части; тело: таблица, под ней разбивка выбранной строки
        BuildIncomplete();
        _totalsBox.Children.Add(_incomplete);
        _totalsBox.Children.Add(_totals);
        _totalsBox.Children.Add(_totalsNote);
        _totalsBox.Children.Add(_costsNote);
        top.Children.Add(_totalsBox);
        Grid.SetRow(_grid, 0);
        Grid.SetRow(_details, 1);
        Grid.SetRow(_deleted, 2);
        _body.Children.Add(_grid);
        _body.Children.Add(_details);
        _body.Children.Add(_deleted);

        var stack = new Grid();
        stack.Children.Add(_body);
        stack.Children.Add(_unsupported);
        _layout.Children.Add(top);
        _layout.Children.Add(stack);
        UpdateFillMin();
        // 2026-12-18: окно ниже содержимого — прокручивается целиком (вниз), вбок не листается; таблица и итоги ничем не режутся
        Content = new ScrollViewer { Content = _layout, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        BuildColumns();
        BuildUnsupported();
        // 2026-12-17 (ответ Умара): признак stock_turnover не подтверждён — отчёт не прячем, запрашиваем всегда; 404/405/501 → заглушка «сервер ещё не отдаёт»
        Opened += async (_, _) =>
        {
            await LoadCategoriesAsync().ConfigureAwait(true);
            await LoadAsync().ConfigureAwait(true);
        };
    }

    // ------------------------------------------------------------------ разметка

    private static T Soft<T>(T c) where T : TextBlock
    {
        c.Bind(TextBlock.ForegroundProperty, c.GetResourceObservable("BrushTextSoft"));
        return c;
    }

    private static T Strong<T>(T c) where T : TextBlock
    {
        c.FontWeight = FontWeight.Bold;
        c.Bind(TextBlock.ForegroundProperty, c.GetResourceObservable("BrushText"));
        return c;
    }

    private static void PanelLook(Border b)
    {
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable("BrushPanel"));
        b.Bind(Border.BorderBrushProperty, b.GetResourceObservable("BrushBorder"));
    }

    private static void PanelLook(DataGrid g)
    {
        g.Bind(DataGrid.BackgroundProperty, g.GetResourceObservable("BrushPanel"));
        g.Bind(DataGrid.BorderBrushProperty, g.GetResourceObservable("BrushBorder"));
    }

    /// <summary>Плашка «журнал движений ведётся не с начала периода»: тёплая заливка темы, текст — один на экран и в Excel (<see cref="StockTurnoverLabels.IncompleteWarning"/>).</summary>
    private void BuildIncomplete()
    {
        var text = Strong(new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap }); // 2026-12-18: мельче (Caption) — плашка не съедает место таблицы
        text.Name = "IncompleteText";
        _incomplete.Child = text;
        _incomplete.Bind(Border.BackgroundProperty, _incomplete.GetResourceObservable("BrushWarningSoft"));
        _incomplete.Bind(Border.BorderBrushProperty, _incomplete.GetResourceObservable("BrushWarning"));
    }

    private bool _incompleteNow;

    /// <summary>Категории компании с id — для фильтра на сервере; не загрузились — список берётся из строк отчёта, отбор по категории делает касса.</summary>
    private async Task LoadCategoriesAsync()
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            _serverCategories = [.. await _loadCategories(cts.Token).ConfigureAwait(true)];
        }
        catch (Exception ex)
        {
            PosLogger.Log($"«Отчёт по ТМЗ»: категории не загрузились: {ex.Message}", "WARNING");
            _serverCategories = [];
        }
        if (!_closing.IsCancellationRequested)
            RefreshCategories(); // 2026-12-26: категории видны сразу, не дожидаясь отчёта (15 тыс. товаров грузятся долго)
    }

    /// <summary>Изменили категорию, поиск или «только с движением»: серверные фильтры — новый запрос (итог тоже по фильтру), иначе — отбор по уже загруженным строкам.</summary>
    private void OnFilterChanged()
    {
        if (ServerFilters && _loaded && _loading)
        {
            _reloadAfterLoad = true; // 2026-12-22: идёт загрузка — повторим после неё
            try { _loadCts?.Cancel(); } catch (ObjectDisposedException) { } // 2026-12-23: устаревший запрос не ждём
        }
        else if (ServerFilters && _loaded)
            LoadAsync(useCache: true).FireAndForget("ТМЗ: перезагрузка по фильтру"); // 2026-12-21: сбой в журнал
        else
            Recalculate();
    }

    private string? SelectedCategoryName => _category.SelectedIndex > 0 ? _category.SelectedItem as string : null;

    /// <summary>id выбранной категории (с сервера); нет — null (тогда отбор по названию делает касса).</summary>
    private string? SelectedCategoryId => SelectedCategoryName is { } n ? _serverCategories.FirstOrDefault(c => string.Equals(c.Name, n, StringComparison.CurrentCultureIgnoreCase))?.Id : null;

    private void ShowIncomplete(bool? complete, string? since, DateTime from, bool truncated = false, int rows = 0)
    {
        _incompleteNow = StockTurnoverLabels.IsIncomplete(complete, since, from);
        _incomplete.IsVisible = _incompleteNow || truncated;
        if (_incomplete.Child is TextBlock t)
        {
            t.Text = _incompleteNow ? StockTurnoverLabels.IncompleteWarning(since) : "";
            // 2026-12-22 (повторный аудит 22.12): после 60 страниц строки обрезались молча — теперь видно, что показаны не все товары
            if (truncated)
                t.Text = (t.Text + " " + TruncatedText(rows)).Trim();
        }
    }

    /// <summary>2026-12-22: пометка «отчёт обрезан» (экран).</summary>
    public static string TruncatedText(int rows)
    {
        var n = MoneyText.Count(rows);
        return Tr.T($"Показаны не все товары: загружено {n} строк — это предел. Сузьте отчёт категорией, поиском или «только с движением».",
            $"Бардык товарлар көрсөтүлгөн жок: {n} сап жүктөлдү — бул чек. Отчётту категория, издөө же «кыймылы барлар гана» менен тарылтыңыз.",
            $"Not all products are shown: {n} rows loaded — that is the limit. Narrow the report by category, search or “moved only”.",
            $"Tüm ürünler gösterilmiyor: {n} satır yüklendi — bu sınır. Raporu kategori, arama veya «yalnızca hareketli» ile daraltın.",
            $"Barcha mahsulotlar ko'rsatilmadi: {n} ta qator yuklandi — bu limit. Hisobotni kategoriya, qidiruv yoki «faqat harakatdagilar» bilan toraytiring.");
    }

    /// <summary>2026-12-22: фильтр сменили, пока шла загрузка, — после неё загрузить ещё раз (раньше смена терялась).</summary>
    private bool _reloadAfterLoad;

    private void BuildUnsupported()
    {
        var box = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 560 };
        box.Children.Add(Strong(new ThemedText("NurFontSubtitle")
        {
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Text = Tr.T("Сервер ещё не отдаёт отчёт по ТМЗ — появится после обновления сервера",
                "Сервер ТМЗ боюнча отчётту азырынча бербейт — сервер жаңыртылгандан кийин пайда болот",
                "The server does not provide the inventory report yet — it will appear after the server update",
                "Sunucu henüz stok raporunu vermiyor — sunucu güncellemesinden sonra görünecek",
                "Server hozircha TMZ hisobotini bermayapti — server yangilangandan keyin paydo bo'ladi"),
        }));
        box.Children.Add(Soft(new ThemedText("NurFontBody")
        {
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Text = Tr.T("Цифры сюда не подставляются: суммы считает сервер. Окно заработает само, когда сервер включит отчёт.",
                "Сандар бул жерге коюлбайт: суммаларды сервер эсептейт. Сервер отчётту иштеткенде терезе өзү иштей баштайт.",
                "No numbers are made up here: the server calculates the sums. The window will start working by itself once the server enables the report.",
                "Rakamlar burada uydurulmaz: tutarları sunucu hesaplar. Sunucu raporu açtığında pencere kendiliğinden çalışır.",
                "Bu yerga raqamlar o'ylab topilmaydi: summalarni server hisoblaydi. Server hisobotni yoqqanda oyna o'zi ishlay boshlaydi."),
        }));
        _unsupported.Child = box;
    }

    private void ShowUnsupported()
    {
        _body.IsVisible = false;
        _totalsBox.IsVisible = false;
        _incomplete.IsVisible = false;
        _unsupported.IsVisible = true;
        UpdateFillMin();
        _show.IsEnabled = _export.IsEnabled = _category.IsEnabled = _search.IsEnabled = _from.IsEnabled = _to.IsEnabled = false;
        foreach (var q in _quick)
            q.IsEnabled = false;
        _status.Text = "";
    }

    /// <summary>2026-12-18 (аудит 18.12): минимальная ширина колонки по заголовку — замером текста (шрифт заголовка полужирный, размер NurFontBody из темы) + 48 на отступы и стрелку сортировки;
    /// раньше «число букв × 8» — на kg/uz-подписях то обрезало, то раздувало колонку. Не меньше 130, как и прежде.</summary>
    private static double HeaderMinWidth(string header)
    {
        double size = 14;
        if (Application.Current?.TryFindResource("NurFontBody", out var res) == true && res is double d)
            size = d;
        var text = new FormattedText(header, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), size, null);
        return Math.Max(130, Math.Ceiling(text.Width) + 48);
    }

    /// <summary>Колонка с числами: количество и сумма друг под другом, по правому краю. Сортировка — по числу.</summary>
    private static DataGridTemplateColumn NumCol(string header, string qtyPath, string costPath, string sortPath, string? tipPath = null, string? negativePath = null, double rightPad = 8) =>
        new()
        {
            Header = header,
            SortMemberPath = sortPath,
            MinWidth = HeaderMinWidth(header),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            CellTemplate = new FuncDataTemplate<object>((_, _) =>
            {
                var qty = new ThemedText("NurFontBody") { TextAlignment = TextAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis };
                qty.Bind(TextBlock.TextProperty, new Binding(qtyPath));
                qty.Bind(TextBlock.ForegroundProperty, qty.GetResourceObservable("BrushText"));
                var cost = Soft(new ThemedText("NurFontCaption") { TextAlignment = TextAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis });
                cost.Bind(TextBlock.TextProperty, new Binding(costPath));
                // 2026-12-18: rightPad — запас справа у последней колонки: вертикальная полоса прокрутки лежит поверх правого края таблицы и срезала «112 шт» до «112 ш»
                var box = new StackPanel { Margin = new Thickness(8, 4, rightPad, 4), VerticalAlignment = VerticalAlignment.Center };
                box.Children.Add(qty);
                box.Children.Add(cost);
                if (tipPath is not null)
                    box.Bind(ToolTip.TipProperty, new Binding(tipPath));
                if (negativePath is null)
                    return box;
                // отрицательный остаток (negative=true) — подсветка ячейки цветом ошибки из темы
                var mark = new Border { CornerRadius = new CornerRadius(6), Margin = new Thickness(2) };
                mark.Bind(Visual.IsVisibleProperty, new Binding(negativePath));
                mark.Bind(Border.BackgroundProperty, mark.GetResourceObservable("BrushDangerSoft"));
                var cell = new Grid();
                cell.Children.Add(mark);
                cell.Children.Add(box);
                return cell;
            }),
        };

    private void BuildColumns()
    {
        _grid.Columns.Clear();
        var product = Tr.T("Товар", "Товар", "Product", "Ürün", "Mahsulot");
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = product,
            SortMemberPath = nameof(RowVm.Name),
            MinWidth = 200,
            Width = new DataGridLength(2, DataGridLengthUnitType.Star),
            CellTemplate = new FuncDataTemplate<object>((_, _) =>
            {
                var name = new ThemedText("NurFontBody") { TextTrimming = TextTrimming.CharacterEllipsis };
                name.Bind(TextBlock.TextProperty, new Binding(nameof(RowVm.Name)));
                name.Bind(TextBlock.ForegroundProperty, name.GetResourceObservable("BrushText"));
                var sub = Soft(new ThemedText("NurFontCaption") { TextTrimming = TextTrimming.CharacterEllipsis });
                sub.Bind(TextBlock.TextProperty, new Binding(nameof(RowVm.SubText)));
                var box = new StackPanel { Margin = new Thickness(8, 4), VerticalAlignment = VerticalAlignment.Center };
                box.Children.Add(name);
                box.Children.Add(sub);
                box.Bind(ToolTip.TipProperty, new Binding(nameof(RowVm.Name)));
                return box;
            }),
        });
        _grid.Columns.Add(NumCol(Tr.T("Остаток на начало", "Башталгыч калдык", "Opening balance", "Dönem başı", "Boshlang'ich qoldiq"), nameof(RowVm.OpeningQtyText), nameof(RowVm.OpeningCostText), nameof(RowVm.OpeningQty)));
        _grid.Columns.Add(NumCol(Tr.T("Приход", "Кириш", "Incoming", "Giriş", "Kirim"), nameof(RowVm.IncomingQtyText), nameof(RowVm.IncomingCostText), nameof(RowVm.IncomingQty), nameof(RowVm.IncomingTip)));
        _grid.Columns.Add(NumCol(Tr.T("Расход", "Чыгыш", "Outgoing", "Çıkış", "Chiqim"), nameof(RowVm.OutgoingQtyText), nameof(RowVm.OutgoingCostText), nameof(RowVm.OutgoingQty), nameof(RowVm.OutgoingTip)));
        // «Переоценка» (revaluation_cost): между расходом и остатком на конец; видна, когда сервер дал суммы
        _revalCol = new DataGridTemplateColumn
        {
            Header = StockTurnoverLabels.Revaluation,
            SortMemberPath = nameof(RowVm.RevalValue),
            MinWidth = HeaderMinWidth(StockTurnoverLabels.Revaluation),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            IsVisible = false,
            CellTemplate = new FuncDataTemplate<object>((_, _) =>
            {
                var t = new ThemedText("NurFontBody") { TextAlignment = TextAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 4) };
                t.Bind(TextBlock.TextProperty, new Binding(nameof(RowVm.RevalText)));
                t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("BrushText"));
                return t;
            }),
        };
        _grid.Columns.Add(_revalCol);
        _grid.Columns.Add(NumCol(Tr.T("Остаток на конец", "Акыркы калдык", "Closing balance", "Dönem sonu", "Yakuniy qoldiq"), nameof(RowVm.ClosingQtyText), nameof(RowVm.ClosingCostText), nameof(RowVm.ClosingQty), negativePath: nameof(RowVm.IsNegative), rightPad: 8 + 16));
    }

    // ------------------------------------------------------------------ строка таблицы

    private sealed class RowVm
    {
        public RowVm(StockTurnoverRow r)
        {
            Row = r;
        }

        public StockTurnoverRow Row { get; }
        private TurnoverSums S => Row.Sums;
        public string Name => Row.Name.Length > 0 ? Row.Name : Row.ProductId;
        public string SubText => string.Join(" · ", new[] { Row.Category, Row.Barcode, Row.NoCost ? StockTurnoverLabels.NoCostMark : "" }.Where(x => x.Length > 0)); // no_cost — «нет закупочной цены»
        public bool IsNegative => Row.Negative;
        public string RevalText => Cost(S.RevaluationCost);
        public decimal RevalValue => S.RevaluationCost ?? 0;
        private string Q(decimal v) => MoneyText.Qty(v) + (Row.Unit.Length > 0 ? " " + Row.Unit : "");
        public string OpeningQtyText => Q(S.OpeningQty);
        private static string Cost(decimal? v) => v is { } x ? MoneyText.Som(x) : "—"; // 2026-12-17: сервер сумм пока не даёт — «—», касса себестоимость не считает
        public string OpeningCostText => Cost(S.OpeningCost);
        public string IncomingQtyText => Q(S.IncomingQty);
        public string IncomingCostText => Cost(S.IncomingCost);
        public string OutgoingQtyText => Q(S.OutgoingQty);
        public string OutgoingCostText => Cost(S.OutgoingCost);
        public string ClosingQtyText => Q(S.ClosingQty);
        public string ClosingCostText => Cost(S.ClosingCost);
        public decimal OpeningQty => S.OpeningQty;
        public decimal IncomingQty => S.IncomingQty;
        public decimal OutgoingQty => S.OutgoingQty;
        public decimal ClosingQty => S.ClosingQty;
        /// <summary>Подсказка над «Приход»/«Расход»: разбивка по видам; null — сервер её не прислал (подсказки нет).</summary>
        public string? IncomingTip => Tip(Row.Incoming);
        public string? OutgoingTip => Tip(Row.Outgoing);

        private string? Tip(IReadOnlyList<TurnoverKind> kinds) =>
            kinds.Count == 0 ? null : string.Join("\n", kinds.Select(k => $"{StockTurnoverLabels.Kind(k.Kind)}: {Q(k.Qty)}" + (k.Cost != 0 ? " · " + MoneyText.Som(k.Cost) : "")));
    }

    // ------------------------------------------------------------------ данные

    private void SetQuickPeriod(int kind)
    {
        var today = ServerClock.Today; // 2026-12-24 (независимый аудит владельца №15, п. 6): «сегодня» по часам сервера, а не ПК
        (_from.SelectedDate, _to.SelectedDate) = kind switch
        {
            0 => (new DateTime(today.Year, today.Month, 1), today),
            1 => (new DateTime(today.Year, 1, 1), today),
            _ => (new DateTime(today.Year - 1, 1, 1), new DateTime(today.Year - 1, 12, 31)),
        };
    }

    private async Task LoadAsync(bool useCache = false)
    {
        if (_loading)
            return;
        if (_from.SelectedDate is not { } from || _to.SelectedDate is not { } to)
        {
            _status.Text = Tr.T("Выберите период: даты «с» и «по».", "Мөөнөттү тандаңыз: «башталышы» жана «аягы» даталары.", "Choose a period: the “from” and “to” dates.", "Dönemi seçin: «başlangıç» ve «bitiş» tarihleri.", "Davrni tanlang: «boshlanishi» va «tugashi» sanalari.");
            return;
        }
        if (from.Date > to.Date)
        {
            _status.Text = Tr.T("Дата «с» позже даты «по» — поменяйте местами.", "«Башталышы» датасы «аягы» датасынан кийин — алмаштырыңыз.", "The “from” date is after the “to” date — swap them.", "«Başlangıç» tarihi «bitiş» tarihinden sonra — yerlerini değiştirin.", "«Boshlanishi» sanasi «tugashi» sanasidan keyin — o'rnini almashtiring.");
            return;
        }
        _loading = true;
        _show.IsEnabled = false;
        _export.IsEnabled = false;
        _status.Text = ProgressText(0, null);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
            _loadCts = cts;
            cts.CancelAfter(TimeSpan.FromSeconds(90));
            var serverCat = ServerFilters ? SelectedCategoryId : null;
            var serverSearch = ServerFilters && (_search.Text ?? "").Trim() is { Length: > 0 } q ? q : null;
            var onlyMoved = ServerFilters && _onlyMoved.IsChecked == true;
            var key = $"{from:yyyyMMdd}|{to:yyyyMMdd}|{serverCat}|{serverSearch}|{onlyMoved}";
            StockTurnoverReport? report;
            DateTime loadedAt;
            if (useCache && _cache.TryGetValue(key, out var hit) && DateTime.Now - hit.At < TimeSpan.FromMinutes(5))
                (report, loadedAt) = (hit.Report, hit.At);
            else
            {
                report = await _fetch(new TurnoverQuery(from.Date, to.Date, serverCat, serverSearch, onlyMoved, OnProgress), cts.Token).ConfigureAwait(true);
                loadedAt = DateTime.Now;
                if (report is not null)
                    _cache[key] = (report, loadedAt);
            }
            if (report is null)
            {
                ShowUnsupported();
                return;
            }
            _unsupported.IsVisible = false;
            _body.IsVisible = true;
            _totalsBox.IsVisible = true;
            _all = [.. report.Rows];
            _serverTotals = report.ServerTotals;
            _costsHidden = report.CostsHidden;
            _deletedCount = report.DeletedWithMovement;
            _loaded = true;
            _complete = report.Complete;
            _ledgerSince = report.LedgerSince;
            _truncated = report.Truncated;
            _loadedAt = loadedAt; // 2026-12-23: из памяти — время настоящей загрузки
            ShowIncomplete(_complete, _ledgerSince, from.Date, report.Truncated, report.Rows.Count);
            _loadedFrom = from.Date;
            _loadedTo = to.Date;
            RefreshCategories();
            Recalculate();
        }
        catch (OperationCanceledException) when (_reloadAfterLoad && !_closing.IsCancellationRequested)
        {
            _status.Text = ""; // 2026-12-23: запрос отменён сменой фильтра — новый пойдёт в finally, ошибку не показываем
        }
        catch (OperationCanceledException)
        {
            _status.Text = "";
            // 2026-12-20: сбой — заметная карточка с «Повторить» вместо мелкой серой строки (как в Сводке владельца)
            StateBlock.ShowOver(_grid, StateBlock.Build(StateKind.Error, this, Tr.T("Не удалось загрузить отчёт", "Отчётту жүктөө мүмкүн болгон жок", "Couldn't load the report", "Rapor yüklenemedi", "Hisobotni yuklab bo'lmadi"),
                Tr.T("Загрузка прервана — отчёт большой, повторите позже.", "Жүктөө үзгүлтүккө учурады — отчёт чоң, кийинчерээк кайталаңыз.", "Loading was interrupted — the report is large, try again later.", "Yükleme kesildi — rapor büyük, daha sonra tekrar deneyin.", "Yuklash to'xtatildi — hisobot katta, keyinroq qayta urinib ko'ring."),
                () => LoadAsync().FireAndForget("ТМЗ: повторить"), null));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"«Отчёт по ТМЗ» не загрузился: {ex.Message}", "WARNING");
            // 2026-12-20: вместо мелкой серой строки _status — карточка ошибки с «Повторить» поверх таблицы (тот же StateBlock, что в Сводке); понятный текст причины — ServerOutageMonitor (2026-12-17), подробности — «Подробнее» и журнал
            _status.Text = "";
            StateBlock.ShowOver(_grid, StateBlock.Failure(this, ex, Tr.T("Не удалось загрузить отчёт", "Отчётту жүктөө мүмкүн болгон жок", "Couldn't load the report", "Rapor yüklenemedi", "Hisobotni yuklab bo'lmadi"), () => LoadAsync().FireAndForget("ТМЗ: повторить")));
        }
        finally
        {
            _loading = false;
            _loadCts = null;
            _show.IsEnabled = _unsupported.IsVisible == false;
            if (_reloadAfterLoad && !_closing.IsCancellationRequested)
            {
                _reloadAfterLoad = false;
                LoadAsync(useCache: true).FireAndForget("ТМЗ: фильтр, изменённый во время загрузки");
            }
        }
    }

    /// <summary>2026-12-18: «Загружаем отчёт… N из M товаров» (M — count сервера, если прислал; нет — только N; пока ничего не пришло — без чисел).</summary>
    public static string ProgressText(int loaded, int? total)
    {
        var head = Tr.T("Загружаем отчёт…", "Отчёт жүктөлүүдө…", "Loading the report…", "Rapor yükleniyor…", "Hisobot yuklanmoqda…");
        if (loaded <= 0)
            return head;
        var n = MoneyText.Count(loaded); // 2026-12-18: общий форматтер (ратчет числовых форматов)
        var m = total is { } t && t >= loaded ? MoneyText.Count(t) : null;
        return m is null
            ? head + Tr.T($" {n} товаров", $" {n} товар", $" {n} products", $" {n} ürün", $" {n} mahsulot")
            : head + Tr.T($" {n} из {m} товаров", $" {n} / {m} товар", $" {n} of {m} products", $" {n} / {m} ürün", $" {n} / {m} mahsulot");
    }

    /// <summary>Вызывается из фонового потока (после каждой страницы) — в интерфейс только через UI-поток; окно закрыли — ничего не трогаем.</summary>
    private void OnProgress(int loaded, int? total) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_loading && !_closing.IsCancellationRequested)
                _status.Text = ProgressText(loaded, total);
        });

    private string AllCategories => Tr.T("Все категории", "Бардык категориялар", "All categories", "Tüm kategoriler", "Barcha kategoriyalar");

    private void RefreshCategories()
    {
        var keep = _category.SelectedIndex > 0 ? _category.SelectedItem as string : null;
        _updating = true;
        _category.Items.Clear();
        _category.Items.Add(AllCategories);
        // категории с сервера (есть id — фильтр на сервере); иначе — названия из строк отчёта (отбор делает касса)
        var names = _serverCategories.Count > 0 ? _serverCategories.Select(c => c.Name) : _all.Select(r => r.Category);
        foreach (var c in names.Where(c => c.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase))
            _category.Items.Add(c);
        _category.SelectedItem = keep is not null && _category.Items.Contains(keep) ? keep : AllCategories;
        _updating = false;
    }

    private (string? Category, string Needle) CurrentFilter() =>
        (SelectedCategoryName, (_search.Text ?? "").Trim());

    /// <summary>Строки для показа. Серверные фильтры уже применил сервер (категория по id, поиск, «только с движением») — тогда касса ничего не отсеивает;
    /// запасной путь (признака нет или у категории нет id) — отбор по загруженным строкам.</summary>
    private List<StockTurnoverRow> Filtered()
    {
        var (category, needle) = CurrentFilter();
        var server = ServerFilters;
        var localCategory = category is not null && !(server && SelectedCategoryId is not null);
        var localSearch = !server && needle.Length > 0;
        var localMoved = !server && _onlyMoved.IsChecked == true;
        if (!localCategory && !localSearch && !localMoved)
            return [.. _all];
        return _all.Where(r =>
            (!localCategory || string.Equals(r.Category, category, StringComparison.CurrentCultureIgnoreCase))
            && (!localSearch || r.Name.Contains(needle, StringComparison.CurrentCultureIgnoreCase)
                || r.Barcode.Contains(needle, StringComparison.CurrentCultureIgnoreCase) || r.Category.Contains(needle, StringComparison.CurrentCultureIgnoreCase))
            && (!localMoved || r.Sums.IncomingQty != 0 || r.Sums.OutgoingQty != 0 || (r.Sums.RevaluationCost ?? 0) != 0)).ToList();
    }

    private void Recalculate()
    {
        var rows = Filtered();
        _grid.ItemsSource = rows.Select(r => new RowVm(r)).ToList();
        // 2026-12-21 (проверка 1.18.15): отчёт не загрузился — не подменяем карточку ошибки с «Повторить» на «Нет данных».
        if (!_loaded)
        {
            ShowDetails(null);
            return;
        }
        // 2026-12-20: данные пришли — убираем карточку сбоя; пустая таблица — подпись «Нет данных за период» вместо пустых заголовков
        StateBlock.ShowOver(_grid, rows.Count == 0
            ? StateBlock.Empty(Tr.T("Нет данных за период", "Мөөнөт үчүн маалымат жок", "No data for the period", "Dönem için veri yok", "Davr uchun ma'lumot yo'q"),
                Tr.T("Измените период, категорию или поиск.", "Мөөнөттү, категорияны же издөөнү өзгөртүңүз.", "Change the period, category or search.", "Dönemi, kategoriyi veya aramayı değiştirin.", "Davrni, kategoriyani yoki qidiruvni o'zgartiring."))
            : null);
        ShowDetails(null);
        var filtered = rows.Count != _all.Count;
        // итог: серверный (учитывает серверные фильтры), если он есть и касса сама строки не отсеивала; иначе сумма показанных строк (числа тоже серверные, касса их только складывает)
        var fromServer = !filtered && _serverTotals is not null;
        var totals = fromServer ? _serverTotals! : rows.Aggregate(TurnoverSums.Zero, (a, r) => a + r.Sums);
        FillTotals(totals);
        // нет права видеть закупку (costs_hidden) — суммы «—» и пояснение; «Переоценка» — только когда суммы есть
        var anyCost = totals.HasCost || rows.Any(r => r.Sums.HasCost);
        if (_revalCol is not null)
            _revalCol.IsVisible = anyCost;
        _costsNote.IsVisible = _costsHidden;
        _costsNote.Text = _costsHidden ? StockTurnoverLabels.CostsHiddenText : "";
        _deleted.IsVisible = _deletedCount is > 0;
        _deleted.Text = _deletedCount is > 0 and var del ? StockTurnoverLabels.DeletedText(del) : "";
        _totalsNote.Text = fromServer
            ? Tr.T("Итог — как его посчитал сервер.", "Жыйынтыкты сервер эсептеген.", "The total is as calculated by the server.", "Toplamı sunucu hesapladı.", "Jamini server hisoblagan.")
            : Tr.T("Итог — сумма показанных строк (цифры строк — с сервера).", "Жыйынтык — көрсөтүлгөн саптардын суммасы (саптардын сандары — серверден).", "The total is the sum of the rows shown (row figures come from the server).", "Toplam, gösterilen satırların toplamıdır (satır rakamları sunucudan).", "Jami — ko'rsatilgan qatorlar yig'indisi (qator raqamlari serverdan).");
        _status.Text = rows.Count == 0
            ? Tr.T("За этот период движения по товарам нет.", "Бул мезгилде товарлардын кыймылы жок.", "No product movements in this period.", "Bu dönemde ürün hareketi yok.", "Bu davrda mahsulot harakati yo'q.")
            : Tr.T($"Товаров: {rows.Count} · период {_loadedFrom:dd.MM.yyyy} — {_loadedTo:dd.MM.yyyy}", $"Товарлар: {rows.Count} · мөөнөт {_loadedFrom:dd.MM.yyyy} — {_loadedTo:dd.MM.yyyy}",
                $"Products: {rows.Count} · period {_loadedFrom:dd.MM.yyyy} — {_loadedTo:dd.MM.yyyy}", $"Ürün: {rows.Count} · dönem {_loadedFrom:dd.MM.yyyy} — {_loadedTo:dd.MM.yyyy}", $"Mahsulotlar: {rows.Count} · davr {_loadedFrom:dd.MM.yyyy} — {_loadedTo:dd.MM.yyyy}")
            + Tr.T($" · данные на {_loadedAt:HH:mm}", $" · маалымат {_loadedAt:HH:mm} боюнча", $" · data as of {_loadedAt:HH:mm}", $" · veriler {_loadedAt:HH:mm} itibarıyla", $" · ma'lumotlar {_loadedAt:HH:mm} holatiga"); // 2026-12-22
        _export.IsEnabled = rows.Count > 0;
        UpdateFillMin();
    }

    /// <summary>2026-12-18: сколько места гарантировано нижней части: таблица на ~5 строк + разбивка выбранной строки (если открыта) + строка про удалённые товары; нет данных — только заглушка.
    /// Верхняя часть этого места не отнимает: не хватает окна — прокручивается окно.</summary>
    private void UpdateFillMin() =>
        _layout.FillMinHeight = _unsupported.IsVisible ? 200
            : TableMinHeight + (_details.IsVisible ? DetailsMaxHeight + 8 : 0) + (_deleted.IsVisible ? 40 : 0);

    private void FillTotals(TurnoverSums t)
    {
        _totals.Children.Clear();
        _totals.Children.Add(Tile(Tr.T("Остаток на начало", "Башталгыч калдык", "Opening balance", "Dönem başı", "Boshlang'ich qoldiq"), t.OpeningQty, t.OpeningCost));
        _totals.Children.Add(Tile(Tr.T("Приход", "Кириш", "Incoming", "Giriş", "Kirim"), t.IncomingQty, t.IncomingCost));
        _totals.Children.Add(Tile(Tr.T("Расход", "Чыгыш", "Outgoing", "Çıkış", "Chiqim"), t.OutgoingQty, t.OutgoingCost));
        // «Переоценка» — без неё суммы не сходятся: начало + приход − расход + переоценка = конец
        if (t.RevaluationCost is { } rv)
            _totals.Children.Add(Tile(StockTurnoverLabels.Revaluation, null, rv));
        _totals.Children.Add(Tile(Tr.T("Остаток на конец", "Акыркы калдык", "Closing balance", "Dönem sonu", "Yakuniy qoldiq"), t.ClosingQty, t.ClosingCost));
    }

    private static Border Tile(string caption, decimal? qty, decimal? cost)
    {
        var box = new StackPanel { Spacing = 2 };
        box.Children.Add(Soft(new ThemedText("NurFontCaption") { Text = caption, TextWrapping = TextWrapping.Wrap }));
        // сумм от сервера нет — плитка показывает только количество (себестоимость касса не считает)
        if (cost is { } c)
        {
            box.Children.Add(Fit(Strong(new ThemedText("NurFontSubtitle") { Text = MoneyText.Som(c) })));
            if (qty is { } q1)
                box.Children.Add(Fit(Soft(new ThemedText("NurFontCaption") { Text = Tr.T("количество: ", "саны: ", "quantity: ", "miktar: ", "soni: ") + MoneyText.Qty(q1) })));
        }
        else if (qty is { } q2)
            box.Children.Add(Fit(Strong(new ThemedText("NurFontSubtitle") { Text = MoneyText.Qty(q2) })));
        var tile = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 6), Child = box };
        PanelLook(tile);
        return tile;
    }

    /// <summary>2026-12-18: число в плитке не режется «…» — на узкой плитке уменьшается целиком (как плитки «Продаж», стиль sec-kpi-fit).</summary>
    private static Viewbox Fit(TextBlock t)
    {
        var v = new Viewbox { Child = t };
        v.Classes.Add("sec-kpi-fit");
        return v;
    }

    /// <summary>Разбивка прихода и расхода по видам операций выбранного товара; сервер не прислал — панель скрыта.</summary>
    private void ShowDetails(RowVm? vm)
    {
        if (vm is null || (vm.Row.Incoming.Count == 0 && vm.Row.Outgoing.Count == 0))
        {
            _details.IsVisible = false;
            UpdateFillMin();
            return;
        }
        var cols = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        cols.Children.Add(KindColumn(Tr.T("Приход по видам", "Кириш түрлөрү боюнча", "Incoming by kind", "Türe göre giriş", "Turlar bo'yicha kirim"), vm.Row.Incoming, vm.Row.Unit, 0));
        cols.Children.Add(KindColumn(Tr.T("Расход по видам", "Чыгыш түрлөрү боюнча", "Outgoing by kind", "Türe göre çıkış", "Turlar bo'yicha chiqim"), vm.Row.Outgoing, vm.Row.Unit, 1));
        var box = new StackPanel { Spacing = 6 };
        box.Children.Add(Strong(new ThemedText("NurFontBody") { Text = vm.Name, TextTrimming = TextTrimming.CharacterEllipsis }));
        box.Children.Add(cols);
        // 2026-12-18: «×» закрывает панель (снимает выбор строки); текст панели листается внутри неё, таблицу не сжимает
        var close = new Button { Content = "×", MinWidth = 44, MinHeight = 44, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Top, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        close.Classes.Add("sec-outline");
        Avalonia.Automation.AutomationProperties.SetName(close, Tr.T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        close.Click += (_, _) => _grid.SelectedItem = null;
        Grid.SetColumn(close, 1);
        var scroll = new ScrollViewer { Content = box, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        line.Children.Add(scroll);
        line.Children.Add(close);
        _details.Child = line;
        _details.IsVisible = true;
        UpdateFillMin();
    }

    private static StackPanel KindColumn(string title, IReadOnlyList<TurnoverKind> kinds, string unit, int column)
    {
        var p = new StackPanel { Spacing = 2, Margin = new Thickness(column == 0 ? 0 : 10, 0, column == 0 ? 10 : 0, 0) };
        Grid.SetColumn(p, column);
        p.Children.Add(Soft(new ThemedText("NurFontCaption") { Text = title }));
        if (kinds.Count == 0)
            p.Children.Add(Soft(new ThemedText("NurFontCaption") { Text = "—" }));
        foreach (var k in kinds)
        {
            var line = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, Text = $"{StockTurnoverLabels.Kind(k.Kind)}: {MoneyText.Qty(k.Qty)}{(unit.Length > 0 ? " " + unit : "")}{(k.Cost != 0 ? " · " + MoneyText.Som(k.Cost) : "")}" };
            line.Bind(TextBlock.ForegroundProperty, line.GetResourceObservable("BrushText"));
            p.Children.Add(line);
        }
        return p;
    }

    // ------------------------------------------------------------------ Excel

    private async Task ExportAsync()
    {
        var rows = Filtered();
        if (rows.Count == 0)
            return;
        if (!TariffGate.CanUseAnalyticsExport)
        {
            _status.Text = TariffGate.AnalyticsExportLockedMessage;
            return;
        }
        // 2026-12-22 (повторный аудит 22.12): право сотрудника «Выгрузка отчётов», как у остальных выгрузок
        if (!NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(this, FuncRights.ExportReports))
            return;
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
            return;
        var shop = ReportShopName.Current;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Tr.T("Сохранить отчёт в Excel", "Отчётту Excel форматында сактоо", "Save the report to Excel", "Raporu Excel olarak kaydet", "Hisobotni Excel formatida saqlash"),
            SuggestedFileName = StockTurnoverExport.SuggestFileName(shop, _loadedFrom, _loadedTo),
            FileTypeChoices = [new FilePickerFileType("Excel") { Patterns = ["*.xlsx"] }],
        });
        if (file is null)
            return;
        var path = ExportFileBridge.PathFor(file);
        try
        {
            var filtered = rows.Count != _all.Count;
            var totals = !filtered && _serverTotals is not null ? _serverTotals : rows.Aggregate(TurnoverSums.Zero, (a, r) => a + r.Sums);
            var (category, needle) = CurrentFilter();
            var note = string.Join(", ", new[] { category, needle.Length > 0 ? $"«{needle}»" : null }.Where(x => !string.IsNullOrEmpty(x)));
            var from = _loadedFrom;
            var to = _loadedTo;
            // предупреждения шапки Excel: журнал неполный, нет права видеть закупку, удалённые товары с движением не вошли
            string? warning = string.Join(" ", new[]
            {
                _incompleteNow ? StockTurnoverLabels.IncompleteWarning(_ledgerSince) : null,
                _truncated ? TruncatedText(_all.Count) : null, // 2026-12-22: и в Excel
                _costsHidden ? StockTurnoverLabels.CostsHiddenText + "." : null,
                _deletedCount is > 0 ? StockTurnoverLabels.DeletedText(_deletedCount.Value) + "." : null,
            }.Where(x => x is not null));
            if (warning.Length == 0)
                warning = null;
            await Task.Run(() => StockTurnoverExport.ExportToExcel(path!, rows, totals, from, to, shop, note, warning)).ConfigureAwait(true);
            path = await ExportFileBridge.CompleteAsync(file, path);
            _status.Text = Tr.T("Отчёт сохранён", "Отчёт сакталды", "Report saved", "Rapor kaydedildi", "Hisobot saqlandi") + $": {path}";
        }
        catch (Exception ex)
        {
            PosLogger.Log($"«Отчёт по ТМЗ»: Excel не сохранён: {ex.Message}", "WARNING");
            _status.Text = Tr.T("Не удалось сохранить: ", "Сактоо мүмкүн болгон жок: ", "Couldn't save: ", "Kaydedilemedi: ", "Saqlab bo'lmadi: ") + ServerOutageMonitor.FileFailureText(ex); // 2026-12-17: то же для файла Excel
        }
    }

    /// <summary>2026-12-18: две части друг под другом — верхняя (по высоте содержимого) и нижняя (таблица): нижней достаётся всё оставшееся место, но не меньше <see cref="FillMinHeight"/>.
    /// Внутри ScrollViewer (высота не ограничена) нижняя часть получает ровно минимум — окно листается вниз, таблица не сжимается до пары строк.</summary>
    private sealed class TopFillPanel : Panel
    {
        public double FillMinHeight
        {
            get => _fillMin;
            set { if (Math.Abs(_fillMin - value) > 0.5) { _fillMin = value; InvalidateMeasure(); } }
        }

        private double _fillMin = 320;

        protected override Size MeasureOverride(Size availableSize)
        {
            if (Children.Count < 2)
                return default;
            var top = Children[0];
            var fill = Children[1];
            top.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            var fillH = double.IsInfinity(availableSize.Height) ? FillMinHeight : Math.Max(FillMinHeight, availableSize.Height - top.DesiredSize.Height);
            fill.Measure(new Size(availableSize.Width, fillH));
            var w = double.IsInfinity(availableSize.Width) ? Math.Max(top.DesiredSize.Width, fill.DesiredSize.Width) : availableSize.Width;
            return new Size(w, top.DesiredSize.Height + fillH);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Children.Count < 2)
                return finalSize;
            var top = Children[0];
            var fill = Children[1];
            var topH = top.DesiredSize.Height;
            top.Arrange(new Rect(0, 0, finalSize.Width, topH));
            fill.Arrange(new Rect(0, topH, finalSize.Width, Math.Max(FillMinHeight, finalSize.Height - topH)));
            return finalSize;
        }
    }

    // ------------------------------------------------------------------ открытие

    /// <summary>Открыть окно (одно на программу). Вызывает только программа владельца (или касса с её разделами) — проверка в MarketplaceView.OpenLocalFeature.</summary>
    public static void Open(Window? owner)
    {
        const string key = "StockTurnoverWindow";
        if (WindowSingleton.TryActivate(key))
            return;
        var window = new StockTurnoverWindow();
#if !NURANDROID
        if (owner is not null && ModalWindowManager.IsOpenModal(owner))
            ModalWindowManager.Track(window);
#endif
        if (owner != null)
            window.Show(owner);
        else
            window.Show();
        WindowSingleton.Register(key, window);
    }
}
