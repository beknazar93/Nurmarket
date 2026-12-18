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
    private readonly ComboBox _category = new() { MinHeight = 44, MinWidth = 200 };
    private readonly TextBox _search = new() { MinHeight = 44, MinWidth = 220 };
    private readonly Button _show = new() { MinHeight = 44, Padding = new Thickness(16, 0) };
    private readonly Button _export = new() { MinHeight = 44, Padding = new Thickness(16, 0), IsEnabled = false };
    private readonly Button[] _quick = [new(), new(), new()];
    private readonly TextBlock _status = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private readonly KpiTileGrid _totals = new() { MinTileWidth = 200, Spacing = 8 };
    private readonly TextBlock _totalsNote = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        CanUserSortColumns = true,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        MinHeight = 150,
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
    };
    private readonly Border _details = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10), MaxHeight = 150, IsVisible = false, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Border _incomplete = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10), IsVisible = false, Margin = new Thickness(0, 0, 0, 8) };
    private readonly Grid _body = new() { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto") };
    private readonly Border _unsupported = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(24), IsVisible = false };
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(600) }; // с серверным поиском — реже ходим на сервер
    private readonly CancellationTokenSource _closing = new();

    private List<StockTurnoverRow> _all = [];
    private TurnoverSums? _serverTotals;
    private bool? _complete;
    private string? _ledgerSince;
    private DateTime _loadedFrom, _loadedTo;
    private bool _costsHidden;
    private int? _deletedCount;
    private bool _loaded;
    private bool _loading;
    private bool _updating;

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
        MinWidth = 900;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("BrushWindowBackdrop"));
        EscapeKey.Attach(this);
        Closed += (_, _) => { _closing.Cancel(); _searchTimer.Stop(); };

        var today = DateTime.Today;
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

        var root = new Grid { Margin = new Thickness(20, 14, 20, 16), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*") };
        var head = new StackPanel { Spacing = 4 };
        head.Children.Add(Strong(new ThemedText("NurFontTitle") { Text = Title, TextWrapping = TextWrapping.Wrap }));
        head.Children.Add(Soft(new ThemedText("NurFontBody")
        {
            TextWrapping = TextWrapping.Wrap,
            Text = Tr.T("Остаток на начало, приход, расход и остаток на конец по каждому товару за выбранный период — для годового отчёта по ТМЗ.",
                "Тандалган мезгил үчүн ар бир товар боюнча башталгыч калдык, кириш, чыгыш жана акыркы калдык — ТМЗ боюнча жылдык отчёт үчүн.",
                "Opening balance, incoming, outgoing and closing balance for each product over the chosen period — for the annual inventory report.",
                "Seçilen dönem için her ürünün dönem başı stoku, girişi, çıkışı ve dönem sonu stoku — yıllık stok raporu için.",
                "Tanlangan davr uchun har bir mahsulot bo'yicha boshlang'ich qoldiq, kirim, chiqim va yakuniy qoldiq — yillik TMZ hisoboti uchun."),
        }));
        root.Children.Add(head);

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
        Grid.SetRow(filters, 1);
        root.Children.Add(filters);
        Grid.SetRow(_status, 2);
        root.Children.Add(_status);

        // тело: итог, таблица, разбивка выбранной строки
        var totalsBox = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 8) };
        BuildIncomplete();
        totalsBox.Children.Add(_incomplete);
        totalsBox.Children.Add(_totals);
        totalsBox.Children.Add(_totalsNote);
        totalsBox.Children.Add(_costsNote);
        Grid.SetRow(totalsBox, 0);
        Grid.SetRow(_grid, 1);
        Grid.SetRow(_details, 2);
        Grid.SetRow(_deleted, 3);
        _body.Children.Add(totalsBox);
        _body.Children.Add(_grid);
        _body.Children.Add(_details);
        _body.Children.Add(_deleted);

        var stack = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        stack.Children.Add(_body);
        stack.Children.Add(_unsupported);
        Grid.SetRow(stack, 3);
        root.Children.Add(stack);
        Content = root;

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
        var text = Strong(new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap });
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
    }

    /// <summary>Изменили категорию, поиск или «только с движением»: серверные фильтры — новый запрос (итог тоже по фильтру), иначе — отбор по уже загруженным строкам.</summary>
    private void OnFilterChanged()
    {
        if (ServerFilters && _loaded)
            _ = LoadAsync();
        else
            Recalculate();
    }

    private string? SelectedCategoryName => _category.SelectedIndex > 0 ? _category.SelectedItem as string : null;

    /// <summary>id выбранной категории (с сервера); нет — null (тогда отбор по названию делает касса).</summary>
    private string? SelectedCategoryId => SelectedCategoryName is { } n ? _serverCategories.FirstOrDefault(c => string.Equals(c.Name, n, StringComparison.CurrentCultureIgnoreCase))?.Id : null;

    private void ShowIncomplete(bool? complete, string? since, DateTime from)
    {
        _incompleteNow = StockTurnoverLabels.IsIncomplete(complete, since, from);
        _incomplete.IsVisible = _incompleteNow;
        if (_incompleteNow && _incomplete.Child is TextBlock t)
            t.Text = StockTurnoverLabels.IncompleteWarning(since);
    }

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
        _incomplete.IsVisible = false;
        _unsupported.IsVisible = true;
        _show.IsEnabled = _export.IsEnabled = _category.IsEnabled = _search.IsEnabled = _from.IsEnabled = _to.IsEnabled = false;
        foreach (var q in _quick)
            q.IsEnabled = false;
        _status.Text = "";
    }

    /// <summary>Колонка с числами: количество и сумма друг под другом, по правому краю. Сортировка — по числу.</summary>
    private static DataGridTemplateColumn NumCol(string header, string qtyPath, string costPath, string sortPath, string? tipPath = null, string? negativePath = null, double rightPad = 8) =>
        new()
        {
            Header = header,
            SortMemberPath = sortPath,
            MinWidth = Math.Max(130, header.Length * 8 + 48),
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
            MinWidth = Math.Max(130, StockTurnoverLabels.Revaluation.Length * 8 + 48),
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
        var today = DateTime.Today;
        (_from.SelectedDate, _to.SelectedDate) = kind switch
        {
            0 => (new DateTime(today.Year, today.Month, 1), today),
            1 => (new DateTime(today.Year, 1, 1), today),
            _ => (new DateTime(today.Year - 1, 1, 1), new DateTime(today.Year - 1, 12, 31)),
        };
    }

    private async Task LoadAsync()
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
            cts.CancelAfter(TimeSpan.FromSeconds(90));
            var serverCat = ServerFilters ? SelectedCategoryId : null;
            var serverSearch = ServerFilters && (_search.Text ?? "").Trim() is { Length: > 0 } q ? q : null;
            var report = await _fetch(new TurnoverQuery(from.Date, to.Date, serverCat, serverSearch, ServerFilters && _onlyMoved.IsChecked == true, OnProgress), cts.Token).ConfigureAwait(true);
            if (report is null)
            {
                ShowUnsupported();
                return;
            }
            _unsupported.IsVisible = false;
            _body.IsVisible = true;
            _all = [.. report.Rows];
            _serverTotals = report.ServerTotals;
            _costsHidden = report.CostsHidden;
            _deletedCount = report.DeletedWithMovement;
            _loaded = true;
            _complete = report.Complete;
            _ledgerSince = report.LedgerSince;
            ShowIncomplete(_complete, _ledgerSince, from.Date);
            _loadedFrom = from.Date;
            _loadedTo = to.Date;
            RefreshCategories();
            Recalculate();
        }
        catch (OperationCanceledException)
        {
            _status.Text = Tr.T("Загрузка прервана — отчёт большой, повторите позже.", "Жүктөө үзгүлтүккө учурады — отчёт чоң, кийинчерээк кайталаңыз.", "Loading was interrupted — the report is large, try again later.", "Yükleme kesildi — rapor büyük, daha sonra tekrar deneyin.", "Yuklash to'xtatildi — hisobot katta, keyinroq qayta urinib ko'ring.");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"«Отчёт по ТМЗ» не загрузился: {ex.Message}", "WARNING");
            _status.Text = Tr.T("Не удалось загрузить: ", "Жүктөө мүмкүн болгон жок: ", "Couldn't load: ", "Yüklenemedi: ", "Yuklab bo'lmadi: ") + ServerOutageMonitor.UserText(ex); // 2026-12-17: понятный текст на языке кассы, подробности — в журнале выше
        }
        finally
        {
            _loading = false;
            _show.IsEnabled = _unsupported.IsVisible == false;
        }
    }

    /// <summary>2026-12-18: «Загружаем отчёт… N из M товаров» (M — count сервера, если прислал; нет — только N; пока ничего не пришло — без чисел).</summary>
    public static string ProgressText(int loaded, int? total)
    {
        var head = Tr.T("Загружаем отчёт…", "Отчёт жүктөлүүдө…", "Loading the report…", "Rapor yükleniyor…", "Hisobot yuklanmoqda…");
        if (loaded <= 0)
            return head;
        var n = loaded.ToString("N0");
        var m = total is { } t && t >= loaded ? t.ToString("N0") : null;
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
                $"Products: {rows.Count} · period {_loadedFrom:dd.MM.yyyy} — {_loadedTo:dd.MM.yyyy}", $"Ürün: {rows.Count} · dönem {_loadedFrom:dd.MM.yyyy} — {_loadedTo:dd.MM.yyyy}", $"Mahsulotlar: {rows.Count} · davr {_loadedFrom:dd.MM.yyyy} — {_loadedTo:dd.MM.yyyy}");
        _export.IsEnabled = rows.Count > 0;
    }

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
            box.Children.Add(Strong(new ThemedText("NurFontSubtitle") { Text = MoneyText.Som(c), TextTrimming = TextTrimming.CharacterEllipsis }));
            if (qty is { } q1)
                box.Children.Add(Soft(new ThemedText("NurFontCaption") { Text = Tr.T("количество: ", "саны: ", "quantity: ", "miktar: ", "soni: ") + MoneyText.Qty(q1), TextTrimming = TextTrimming.CharacterEllipsis }));
        }
        else if (qty is { } q2)
            box.Children.Add(Strong(new ThemedText("NurFontSubtitle") { Text = MoneyText.Qty(q2), TextTrimming = TextTrimming.CharacterEllipsis }));
        var tile = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8), Child = box };
        PanelLook(tile);
        return tile;
    }

    /// <summary>Разбивка прихода и расхода по видам операций выбранного товара; сервер не прислал — панель скрыта.</summary>
    private void ShowDetails(RowVm? vm)
    {
        if (vm is null || (vm.Row.Incoming.Count == 0 && vm.Row.Outgoing.Count == 0))
        {
            _details.IsVisible = false;
            return;
        }
        var cols = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        cols.Children.Add(KindColumn(Tr.T("Приход по видам", "Кириш түрлөрү боюнча", "Incoming by kind", "Türe göre giriş", "Turlar bo'yicha kirim"), vm.Row.Incoming, vm.Row.Unit, 0));
        cols.Children.Add(KindColumn(Tr.T("Расход по видам", "Чыгыш түрлөрү боюнча", "Outgoing by kind", "Türe göre çıkış", "Turlar bo'yicha chiqim"), vm.Row.Outgoing, vm.Row.Unit, 1));
        var box = new StackPanel { Spacing = 6 };
        box.Children.Add(Strong(new ThemedText("NurFontBody") { Text = vm.Name, TextTrimming = TextTrimming.CharacterEllipsis }));
        box.Children.Add(cols);
        _details.Child = new ScrollViewer { Content = box, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _details.IsVisible = true;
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
