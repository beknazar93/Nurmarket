using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-11-19 (склад «10 из 10», К-4/К-5): окно «Партии» товара — приход, остаток, себестоимость, срок, номер партии, поставщик (GET products/{id}/batches/).
/// Партии идут по сроку (ближайший — первым), у каждой метка «Просрочена» / «Скоро истекает». Открывается из Склад → «⋯» → «Партии» ТОЛЬКО при признаке stock_batches.
/// Загрузчик передаётся снаружи — окно не знает про сеть (в проверках подставляется заглушка).</summary>
public sealed class ProductBatchesWindow : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    // Колонки: № партии · Приход · Пришло · Остаток · Себестоимость · Срок · Поставщик · Состояние.
    private const string Columns = "1.1*,1.1*,0.95*,0.95*,1.2*,1.2*,1.4*,1.2*";
    // 2026-12-20 (баг владельца: прибыль по партиям): + Продано · Выручка · Прибыль · Маржа за период (перед «Состоянием»); состояние остаётся последним.
    // 2026-12-22 (аудит программы владельца 22.12, «Адаптивность»): доли пересчитаны под ширину 900 (таблица была MinWidth 1180 — на 1024 правые колонки уходили за край):
    // даты и «Себестоимость» шире, «Пришло/Остаток/Продано/Маржа» уже (числа с единицей переносятся по пробелу).
    private const string ColumnsWithSales = "1.0*,1.15*,0.8*,0.8*,1.45*,1.15*,1.1*,0.8*,1.0*,1.0*,0.7*,1.05*";

    /// <summary>2026-12-22: наименьшая ширина таблицы с колонками продаж — помещается в окно 1024 (было 1180).</summary>
    internal const double SalesTableMinWidth = 900;
    private static readonly int[] PeriodDays = { 7, 30, 90 };

    /// <summary>Прибыль по партиям за период: (партии товара, с, по-не-включая) → отчёт. Тот же сборщик, что в «Разборе товара» (<see cref="BatchProfit"/>).</summary>
    public delegate Task<BatchProfitReport> ProfitLoader(IReadOnlyList<StockBatch> batches, DateTime from, DateTime toExclusive, CancellationToken ct);

    private readonly ProfitLoader? _profitLoader;
    private readonly string _columns;
    private readonly Dictionary<string, TextBlock[]> _salesCells = new(StringComparer.OrdinalIgnoreCase);
    private readonly ComboBox _period = new() { Name = "BatchesPeriod", MinWidth = 160 };
    private IReadOnlyList<StockBatch> _lastBatches = Array.Empty<StockBatch>();
    private CancellationTokenSource? _profitCts;
    private readonly TextBlock _notes = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _hint = new ThemedText("NurFontCaption") { Text = BatchProfitText.HintMark, Name = "BatchesHint", IsVisible = false, VerticalAlignment = VerticalAlignment.Center, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
    private readonly Border _totals = new() { Name = "BatchesTotals", IsVisible = false, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 0) };
    // 2026-12-21 (приёмка 1.18.15, Н-2/Н-3): «за всё время» без серверных итогов = 90 дней (подпись); сбой загрузки продаж — строка и «Повторить»
    private bool _allTimeFallback, _loadFailed;
    private readonly Button _retry = new()
    {
        Name = "BatchesRetry", IsVisible = false, MinHeight = 44, Padding = new Thickness(14, 0), VerticalContentAlignment = VerticalAlignment.Center,
        Content = Tr.T("Повторить", "Кайталоо", "Retry", "Tekrar dene", "Qayta urinish"),
    };
    private readonly List<Control> _extraRows = new();
    private readonly List<string> _extraKeys = new();
    private const string UnassignedKey = "#unassigned";

    private readonly StackPanel _rows = new() { Spacing = 0 };
    private readonly TextBlock _state = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap };
    private readonly string _unit;
    private readonly bool _showCost;
    private readonly DateTime _today = DateTime.Today;

    /// <summary>Строки списка (для проверки).</summary>
    public StackPanel RowsPanel => _rows;

    public ProductBatchesWindow(string productTitle, string unit, bool showCost, Func<CancellationToken, Task<List<StockBatch>>> loader, ProfitLoader? profitLoader = null)
    {
        _unit = unit;
        _showCost = showCost;
        _profitLoader = profitLoader;
        _columns = profitLoader is null ? Columns : ColumnsWithSales;
        var title = T("Партии", "Партиялар", "Batches", "Partiler", "Partiyalar");
        Title = title;
        Width = profitLoader is null ? 912 : 1240;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        Bind(BackgroundProperty, this.GetResourceObservable("DialogWindowBackground"));
        Bind(TransparencyLevelHintProperty, this.GetResourceObservable("DialogTransparencyHint"));

        _state.Bind(TextBlock.ForegroundProperty, _state.GetResourceObservable("BrushTextSoft"));
        _state.Text = T("Загружаем партии…", "Партиялар жүктөлүүдө…", "Loading batches…", "Partiler yükleniyor…", "Partiyalar yuklanmoqda…");

        var close = new Button { Name = "BatchesClose", Content = T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"), IsCancel = true, IsDefault = true };
        close.Classes.Add("modal-primary");
        close.Click += (_, _) => Close();

        var subtitle = productTitle + (ServerStock.FifoOn ? " · " + T("Себестоимость: по очереди прихода", "Өздүк баа: келген кезек боюнча", "Cost: in delivery order", "Maliyet: giriş sırasıyla", "Tannarx: kirim navbati bo'yicha") : ""); // 2026-12-22 (аудит №2, Д-3): без «FIFO»
        Content = new ModalShell
        {
            Margin = new Thickness(16), Title = title, Subtitle = subtitle, ContentScroll = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { close } },
            Content = BuildBody(),
        };
        // 2026-12-20: с колонками продаж окно шире экрана 1024 — подгоняем под рабочую область (лишнее — горизонтальная прокрутка таблицы); как у других широких окон
        if (profitLoader is not null)
            this.FitToKassaScreen(sizeOnly: true);
        Opened += async (_, _) =>
        {
            if (profitLoader is not null)
                this.FitToKassaScreen();
            await LoadAsync(loader).ConfigureAwait(true);
        };
        Closed += (_, _) => _profitCts?.Cancel();
    }

    /// <summary>Пункт «за всё время»: есть признак batch_profit (итоги партий приходят вместе со списком партий).</summary>
    private static bool AllTimeAvailable => ServerStock.BatchProfitOn;

    private Control BuildBody()
    {
        if (_profitLoader is null)
            return new StackPanel { Spacing = 8, Children = { _state, Header(), _rows } };
        // 2026-12-20: с колонками «Продано / Выручка / Прибыль / Маржа» таблица шире экрана 1024 — внутри горизонтальная прокрутка, а не обрезка
        foreach (var d in PeriodDays)
            _period.Items.Add(T($"Продажи за {d} дн.", $"Сатуулар {d} күн ичинде", $"Sales, last {d} days", $"Son {d} gün satışları", $"So'nggi {d} kun sotuvlari"));
        // 2026-12-21 (ответ Умара): с признаком batch_profit сервер отдаёт итоги партии за всё время — последний пункт списка
        if (AllTimeAvailable)
            _period.Items.Add(T("Продажи за всё время", "Сатуулар бардык убакытта", "Sales, all time", "Tüm zamanların satışları", "Barcha vaqt sotuvlari"));
        _period.SelectedIndex = 1;
        _period.SelectionChanged += async (_, _) => await LoadProfitAsync().ConfigureAwait(true);
        // 2026-12-21 (аудит): окно не прокручивалось по вертикали — при многих партиях низ и «Закрыть» обрезались. Теперь шапка таблицы и «Итого» закреплены,
        // строки прокручиваются внутри (вертикально), а вся таблица — по горизонтали; кнопки подвала всегда видны.
        var rowsScroller = new ScrollViewer
        {
            Name = "BatchesRowsScroll",
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _rows,
        };
        var table = new Grid { MinWidth = SalesTableMinWidth, RowDefinitions = new RowDefinitions("Auto,*") };
        var head = Header();
        table.Children.Add(head);
        Grid.SetRow(rowsScroller, 1);
        table.Children.Add(rowsScroller);
        var scroller = new ScrollViewer { Name = "BatchesTableScroll", HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = table };
        _notes.Bind(TextBlock.ForegroundProperty, _notes.GetResourceObservable("BrushTextSoft"));
        _hint.Bind(TextBlock.ForegroundProperty, _hint.GetResourceObservable("BrushTextSoft"));
        _totals.Bind(Border.BorderBrushProperty, _totals.GetResourceObservable("BrushBorder"));

        _retry.Classes.Add("sec-outline");
        _retry.Click += async (_, _) => await LoadProfitAsync().ConfigureAwait(true);
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _period, _hint, _retry } };
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto") };
        void AddRow(Control c, int row)
        {
            Grid.SetRow(c, row);
            if (row < 4)
                c.Margin = new Thickness(0, 0, 0, 8);
            body.Children.Add(c);
        }
        AddRow(_state, 0);
        AddRow(top, 1);
        AddRow(_notes, 2);
        AddRow(scroller, 3);
        AddRow(_totals, 4);
        return body;
    }

    private async Task LoadAsync(Func<CancellationToken, Task<List<StockBatch>>> loader)
    {
        try
        {
            Fill(await loader(CancellationToken.None).ConfigureAwait(true));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Партии товара: не загружены ({ex.Message}).", "WARNING");
            _state.Text = T("Не удалось загрузить партии. Проверьте связь и откройте окно снова.", "Партияларды жүктөө мүмкүн болгон жок. Байланышты текшерип, терезени кайра ачыңыз.",
                "Could not load the batches. Check the connection and open the window again.", "Partiler yüklenemedi. Bağlantıyı kontrol edip pencereyi yeniden açın.", "Partiyalarni yuklab bo'lmadi. Aloqani tekshirib, oynani qayta oching.");
        }
    }

    /// <summary>Заполнить список (публично для проверки без сети).</summary>
    public void Fill(IReadOnlyList<StockBatch> batches)
    {
        _rows.Children.Clear();
        _salesCells.Clear();
        _extraRows.Clear();
        _extraKeys.Clear();
        if (batches.Count == 0)
        {
            _state.Text = T("Партий нет: товар пришёл до включения партий или остаток нулевой.", "Партиялар жок: товар партиялар күйгүзүлгөнгө чейин келген же калдык нөл.",
                "No batches: the stock arrived before batches were turned on, or the stock is zero.", "Parti yok: ürün partiler açılmadan önce gelmiş ya da stok sıfır.", "Partiyalar yo'q: tovar partiyalar yoqilgunga qadar kelgan yoki qoldiq nol.");
            return;
        }
        _state.IsVisible = false;
        foreach (var b in batches.OrderBy(x => x.ExpiresAt ?? DateTime.MaxValue).ThenBy(x => x.ReceivedAt ?? DateTime.MaxValue))
            _rows.Children.Add(Row(b));
        _lastBatches = batches;
        LoadProfitAsync().FireAndForget("партии: прибыль"); // 2026-12-21: сбой попадает в журнал
    }

    /// <summary>Продажи по партиям за выбранный период: заполняет колонки «Продано / Выручка / Прибыль / Маржа». Нет данных за период — «—».</summary>
    private async Task LoadProfitAsync()
    {
        if (_profitLoader is null || _lastBatches.Count == 0)
            return;
        _profitCts?.Cancel();
        var cts = _profitCts = new CancellationTokenSource();
        foreach (var cells in _salesCells.Values)
            foreach (var c in cells)
                c.Text = "…";
        _retry.IsVisible = false; // 2026-12-21 (Н-3): идёт повторная загрузка
        try
        {
            var allTime = AllTimeAvailable && _period.SelectedIndex >= PeriodDays.Length;
            var days = PeriodDays[Math.Clamp(_period.SelectedIndex, 0, PeriodDays.Length - 1)];
            var report = await _profitLoader(_lastBatches, allTime ? ProductBatchProfitLoader.AllTime : DateTime.Today.AddDays(1 - days), DateTime.Today.AddDays(1), cts.Token).ConfigureAwait(true);
            if (cts.IsCancellationRequested)
                return;
            // 2026-12-21 (приёмка 1.18.15, Н-2): у сервера нет итогов партий «за всё время» — загрузчик берёт последние 90 дней; так и подписываем, а не молча выдаём 90 дней за всё время
            _allTimeFallback = allTime && !BatchProfit.HasServerFigures(_lastBatches);
            _loadFailed = false;
            ApplyProfit(report);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Партии товара: продажи за период не загружены ({ex.Message}).", "WARNING");
            // 2026-12-21 (приёмка 1.18.15, Н-3): сбой связи — не «продаж нет» (прочерки), а понятная строка и «Повторить»
            _allTimeFallback = false;
            _loadFailed = true;
            ApplyProfit(null);
        }
    }

    /// <summary>Заполнить колонки продаж (публично для проверки без сети). 2026-12-20 (проверка): партии из отчёта, которых нет в списке (распроданные), и продажи «Без партии» добавляются отдельными строками;
    /// под списком — подписи «обрезано / приблизительно / продажи в долг учтены».</summary>
    public void ApplyProfit(BatchProfitReport? report)
    {
        // прежние добавленные строки (смена периода) убираем и добавляем заново
        foreach (var extra in _extraRows)
            _rows.Children.Remove(extra);
        _extraRows.Clear();
        foreach (var key in _extraKeys)
            _salesCells.Remove(key);
        _extraKeys.Clear();
        if (report is not null)
        {
            foreach (var r in report.Rows.Where(x => x.QtySold != 0m))
            {
                var key = r.Unassigned ? UnassignedKey : r.BatchId;
                if (_salesCells.ContainsKey(key))
                    continue;
                var line = Row(new StockBatch(r.BatchId, 0, 0, r.UnitCost is { } uc ? (double)uc : null, null, null, r.LotNo, r.Supplier, r.ReceivedAt, ""), r, key);
                _rows.Children.Add(line);
                _extraRows.Add(line);
                _extraKeys.Add(key);
            }
        }
        foreach (var (id, cells) in _salesCells)
        {
            var r = report?.Rows.FirstOrDefault(x => id == UnassignedKey ? x.Unassigned : !x.Unassigned && string.Equals(x.BatchId, id, StringComparison.OrdinalIgnoreCase));
            cells[0].Text = r is null ? BatchProfitText.Dash : BatchProfitText.Sold(r);
            cells[1].Text = r is null ? BatchProfitText.Dash : BatchProfitText.Revenue(r);
            cells[2].Text = r is null ? BatchProfitText.Dash : BatchProfitText.Profit(r, _showCost);
            cells[3].Text = r is null ? BatchProfitText.Dash : BatchProfitText.Margin(r, _showCost);
        }
        // 2026-12-21 (аудит): под таблицей — только важное (нет права, обрезано, возвраты приблизительные, долг в сборке из чеков); «комплекты не входят / долг учтён» — короткая подсказка ⓘ
        var notes = report is null ? new List<string>() : BatchProfitText.Notes(report);
        if (report is not null && _allTimeFallback)
            notes.Insert(0, T("Итогов за всё время на сервере нет — показаны продажи за последние 90 дней.", "Бардык убакыт боюнча жыйынтыктар серверде жок — акыркы 90 күндүн сатуулары көрсөтүлдү.",
                "The server has no all-time totals — sales for the last 90 days are shown.", "Sunucuda tüm zamanların toplamı yok — son 90 günün satışları gösteriliyor.", "Serverda barcha vaqt jami yo'q — so'nggi 90 kunlik sotuvlar ko'rsatilmoqda."));
        _notes.Text = string.Join("  ", notes);
        _notes.IsVisible = notes.Count > 0;
        _retry.IsVisible = report is null && _loadFailed;
        if (report is null && _loadFailed)
        {
            _notes.Text = T("Продажи по партиям не загрузились — проверьте связь.", "Партиялар боюнча сатуулар жүктөлгөн жок — байланышты текшериңиз.", "Sales by batch did not load — check the connection.",
                "Partilere göre satışlar yüklenemedi — bağlantıyı kontrol edin.", "Partiyalar bo'yicha sotuvlar yuklanmadi — aloqani tekshiring.");
            _notes.IsVisible = true;
        }
        var hint = report is null ? null : BatchProfitText.Hint(report);
        _hint.IsVisible = hint is not null;
        Avalonia.Controls.ToolTip.SetTip(_hint, hint);
        ApplyTotals(report);
    }

    /// <summary>Подсказка ⓘ (для проверки): текст всплывающей подсказки; нет — null.</summary>
    public string? HintForTests => _hint.IsVisible ? Avalonia.Controls.ToolTip.GetTip(_hint) as string : null;

    /// <summary>Строка «Итого» за выбранный период: продано, выручка, себестоимость, прибыль, маржа. Закреплена под таблицей. Деньги закупки — по тому же праву, что и колонка «Прибыль».</summary>
    private void ApplyTotals(BatchProfitReport? report)
    {
        if (report is null || report.AccessDenied || !report.Rows.Any(r => r.QtySold != 0m))
        {
            _totals.IsVisible = false;
            _totals.Child = null;
            return;
        }
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        void Pair(string caption, string value)
        {
            var cap = new ThemedText("NurFontCaption") { Text = caption + ": " };
            cap.Bind(TextBlock.ForegroundProperty, cap.GetResourceObservable("BrushTextSoft"));
            var val = new ThemedText("NurFontBody") { Text = value, FontWeight = FontWeight.SemiBold };
            val.Bind(TextBlock.ForegroundProperty, val.GetResourceObservable("BrushText"));
            wrap.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 24, 0), Children = { cap, val } });
        }
        var title = new ThemedText("NurFontBody") { Text = T("Итого", "Жыйынтык", "Total", "Toplam", "Jami"), FontWeight = FontWeight.Bold, Margin = new Thickness(0, 0, 24, 0) };
        title.Bind(TextBlock.ForegroundProperty, title.GetResourceObservable("BrushText"));
        wrap.Children.Add(title);
        Pair(T("Продано", "Сатылды", "Sold", "Satılan", "Sotildi"), BatchProfitText.TotalSold(report));
        Pair(T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), BatchProfitText.TotalRevenue(report));
        Pair(T("Себестоимость", "Өздүк баа", "Cost", "Maliyet", "Tannarx"), BatchProfitText.TotalCost(report, _showCost));
        Pair(T("Прибыль", "Пайда", "Profit", "Kâr", "Foyda"), BatchProfitText.TotalProfit(report, _showCost));
        Pair(T("Маржа", "Маржа", "Margin", "Marj", "Marja"), BatchProfitText.TotalMargin(report, _showCost));
        _totals.Child = wrap;
        _totals.IsVisible = true;
    }

    private Control Header()
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(_columns), Margin = new Thickness(0, 0, 0, 2) };
        var heads = new[]
        {
            T("Партия №", "Партия №", "Batch no.", "Parti no.", "Partiya №"), T("Приход", "Кирүү", "Received", "Giriş", "Kirim"), T("Пришло", "Келди", "Qty in", "Gelen", "Kelgan"),
            T("Остаток", "Калдык", "Left", "Kalan", "Qoldiq"), T("Себестоимость", "Өздүк баа", "Unit cost", "Birim maliyet", "Tannarx"), T("Срок годности", "Жарактуулук мөөнөтү", "Expiry", "SKT", "Yaroqlilik muddati"),
            T("Поставщик", "Жеткирүүчү", "Supplier", "Tedarikçi", "Yetkazuvchi"), T("Состояние", "Абалы", "Status", "Durum", "Holati"),
        }.ToList();
        if (_profitLoader is not null)
            heads.InsertRange(7, new[]
            {
                T("Продано", "Сатылды", "Sold", "Satılan", "Sotildi"), T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"),
                T("Прибыль", "Пайда", "Profit", "Kâr", "Foyda"), T("Маржа", "Маржа", "Margin", "Marj", "Marja"),
            });
        for (var i = 0; i < heads.Count; i++)
        {
            var t = new ThemedText("NurFontCaption") { Text = heads[i], FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) };
            t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("BrushTextSoft"));
            Grid.SetColumn(t, i);
            g.Children.Add(t);
        }
        return g;
    }

    /// <param name="fromReport">строка из отчёта продаж (распроданная партия или «Без партии»): количества и состояния партии нет — «—»</param>
    private Control Row(StockBatch b, BatchProfitRow? fromReport = null, string? key = null)
    {
        var state = fromReport is null ? ServerStock.BatchState(b, _today) : "";
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(_columns), Margin = new Thickness(0, 6, 0, 6), Tag = "batch-row" };
        var cells = new[]
        {
            fromReport is { Unassigned: true } ? T("Без партии", "Партиясыз", "No batch", "Partisiz", "Partiyasiz") : b.LotNo.Length > 0 ? b.LotNo : "—",
            b.ReceivedAt is { } r ? r.ToString("dd.MM.yyyy") : "—",
            fromReport is null ? Q(b.QtyIn) : "—",
            fromReport is null ? Q(b.QtyLeft) : "—",
            _showCost && b.UnitCost is { } c ? MoneyText.Som(c) : "—",
            b.ExpiresAt is { } e ? e.ToString("dd.MM.yyyy") : "—",
            b.Supplier.Length > 0 ? b.Supplier : "—",
            state.Length > 0 ? state : "—",
        }.ToList();
        if (_profitLoader is not null)
            cells.InsertRange(7, new[] { "…", "…", "…", "…" });
        var stateIdx = cells.Count - 1;
        for (var i = 0; i < cells.Count; i++)
        {
            var t = new ThemedText("NurFontBody") { Text = cells[i], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            var brush = i == stateIdx && state.Length > 0 ? (b.IsExpired(_today) ? "BrushDanger" : "BrushWarning") : "BrushText";
            t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(brush));
            if (i == stateIdx && state.Length > 0)
                t.FontWeight = FontWeight.SemiBold;
            Grid.SetColumn(t, i);
            g.Children.Add(t);
            var cellKey = key ?? b.Id;
            if (_profitLoader is not null && cellKey.Length > 0 && i is >= 7 and <= 10)
            {
                if (!_salesCells.TryGetValue(cellKey, out var sales))
                    _salesCells[cellKey] = sales = new TextBlock[4];
                sales[i - 7] = t;
            }
        }
        var line = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = g };
        line.Bind(Border.BorderBrushProperty, line.GetResourceObservable("BrushBorder"));
        return line;
    }

    private string Q(double v) => ServerStock.Q(v) + (_unit.Length > 0 ? " " + _unit : "");
}
