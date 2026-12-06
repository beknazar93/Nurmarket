using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

// 2026-12-05 («История товара», этап 2, сравнение с UMAG п. 2): «Движение» — операции по товару, как их отдаёт сервер (отбор по виду и периоду),
// «Продажи по месяцам» — помесячная сводка сервера (monthly), а на сервере без неё — количество по тем же операциям. Период и вид отбирает сервер
// (date_from, type, movement_type); если отбор по виду он не принял — отбираем среди загруженных строк, и в окне это написано. Чего сервер не прислал, не досчитывается.
public sealed partial class ProductHistoryWindow
{
    public enum HistoryTab { Changes, Movements, Sales }

    private enum Period { Week, Month, Year, All }

    private const int MovesPageSize = 50;
    private const int SalesPageSize = 200;
    private const int SalesPagesAtOnce = 20; // за одно нажатие — не больше четырёх тысяч операций

    private readonly Feed<ProductMovement> _moves = new();
    private readonly Feed<ProductMovement> _sales = new();
    private readonly HistoryPane _movesPane = new("Moves");
    private readonly HistoryPane _salesPane = new("Sales");
    private readonly Dictionary<HistoryTab, Button> _tabs = new();
    private readonly Dictionary<Period, Button> _periods = new();
    private HistoryTab _tab = HistoryTab.Changes;
    private Period _period = Period.All;
    private ProductMovementGroup _group = ProductMovementGroup.All;
    private ProductMovementGroup _feedGroup = ProductMovementGroup.All; // с каким отбором на сервере загружается список движения
    private bool _serverFilterOff; // сервер не принял отбор по виду — дальше без него
    private IReadOnlyList<ProductMonthSales>? _serverMonths;

    private Control BuildContent()
    {
        var tabs = new WrapPanel();
        foreach (var (tab, text) in new[]
                 {
                     (HistoryTab.Changes, T("Изменения", "Өзгөртүүлөр", "Changes", "Değişiklikler", "O'zgarishlar")),
                     (HistoryTab.Movements, T("Движение", "Кыймыл", "Movement", "Hareket", "Harakat")),
                     (HistoryTab.Sales, T("Продажи по месяцам", "Айлар боюнча сатуу", "Sales by month", "Aylık satışlar", "Oylik sotuvlar")),
                 })
        {
            var b = UiKit.Seg(text, tab == _tab);
            b.Name = "HistoryTab" + tab;
            b.MinHeight = 44;
            b.Click += (_, _) => ShowTab(tab);
            _tabs[tab] = b;
            tabs.Children.Add(b);
        }
        var segment = UiKit.Segment(tabs);
        segment.Margin = new Thickness(0, 0, 0, 8);

        _body.Children.Add(_changesPane);
        _body.Children.Add(_movesPane);
        _body.Children.Add(_salesPane);
        _movesPane.IsVisible = _salesPane.IsVisible = false;

        var dock = new DockPanel();
        DockPanel.SetDock(segment, Dock.Top);
        dock.Children.Add(segment);
        dock.Children.Add(_body);
        return dock;
    }

    private void SetupMovements()
    {
        var kind = new ComboBox { Name = "HistoryType", MinHeight = 44, MinWidth = 250, Margin = new Thickness(0, 0, 8, 8), VerticalContentAlignment = VerticalAlignment.Center };
        foreach (var group in Enum.GetValues<ProductMovementGroup>())
            kind.Items.Add(ProductHistoryText.GroupText(group));
        kind.SelectedIndex = (int)_group;
        kind.SelectionChanged += (_, _) =>
        {
            if (kind.SelectedIndex < 0)
                return;
            _group = (ProductMovementGroup)kind.SelectedIndex;
            // 2026-12-05: загруженное без отбора годится, если здесь уже всё или сервер отбирать не умеет; иначе спрашиваем сервер заново.
            if (_feedGroup != _group && !(_feedGroup == ProductMovementGroup.All && (_serverFilterOff || _moves is { Loaded: true, More: false })))
            {
                _moves.Reset();
                Pending = LoadMovesAsync();
                return;
            }

            RenderMoves();
            // Среди загруженных такого вида нет, а на сервере ещё есть — догружаем сами.
            if (_moves.Loaded && _moves.More && !_moves.Rows.Any(m => ProductHistoryText.Matches(m, _group)))
                Pending = LoadMovesAsync();
        };

        var periods = new WrapPanel();
        foreach (var (period, text) in new[]
                 {
                     (Period.Week, T("Неделя", "Апта", "Week", "Hafta", "Hafta")),
                     (Period.Month, T("Месяц", "Ай", "Month", "Ay", "Oy")),
                     (Period.Year, T("Год", "Жыл", "Year", "Yıl", "Yil")),
                     (Period.All, T("Всё время", "Бардык убакыт", "All time", "Tüm zamanlar", "Butun davr")),
                 })
        {
            var b = UiKit.Seg(text, period == _period);
            b.Name = "HistoryPeriod" + period;
            b.MinHeight = 44;
            b.Click += (_, _) =>
            {
                if (_period == period)
                    return;
                _period = period;
                foreach (var (p, button) in _periods)
                    UiKit.SetActive(button, p == period);
                _moves.Reset();
                Pending = LoadMovesAsync();
            };
            _periods[period] = b;
            periods.Children.Add(b);
        }
        var segment = UiKit.Segment(periods);
        segment.Margin = new Thickness(0, 0, 0, 8);

        _movesPane.AddHeader(new WrapPanel { Children = { kind, segment } });
        _movesPane.More.Click += (_, _) => Pending = LoadMovesAsync();
        _movesPane.Retry.Click += (_, _) => Pending = LoadMovesAsync();
        _salesPane.More.Click += (_, _) => Pending = LoadSalesAsync();
        _salesPane.Retry.Click += (_, _) => Pending = LoadSalesAsync();
    }

    public void ShowTab(HistoryTab tab)
    {
        _tab = tab;
        foreach (var (t, button) in _tabs)
            UiKit.SetActive(button, t == tab);
        _changesPane.IsVisible = tab == HistoryTab.Changes;
        _movesPane.IsVisible = tab == HistoryTab.Movements;
        _salesPane.IsVisible = tab == HistoryTab.Sales;
        Pending = EnsureCurrentAsync();
    }

    /// <summary>Загрузить открытую вкладку, если она ещё пуста.</summary>
    private Task EnsureCurrentAsync() => _tab switch
    {
        HistoryTab.Movements => _moves.Loaded || _moves.Loading ? Task.CompletedTask : LoadMovesAsync(),
        HistoryTab.Sales => _sales.Loaded || _sales.Loading ? Task.CompletedTask : LoadSalesAsync(),
        _ => _changes.Loaded || _changes.Loading ? Task.CompletedTask : LoadChangesAsync(),
    };

    private static DateTime? PeriodFrom(Period period, DateTime today) => period switch
    {
        Period.Week => today.AddDays(-6),
        Period.Month => today.AddMonths(-1),
        Period.Year => today.AddYears(-1),
        _ => null,
    };

    // ------------------------------------------------------------------ движение

    private Task LoadMovesAsync()
    {
        var from = PeriodFrom(_period, DateTime.Today);
        if (_moves is { Page: 0, Loading: false })
            _feedGroup = _serverFilterOff ? ProductMovementGroup.All : _group;
        var matchedBefore = _moves.Rows.Count(m => ProductHistoryText.Matches(m, _group));
        // При отборе по виду страница может не содержать ни одной подходящей операции — берём следующую (не больше пяти за нажатие).
        return LoadMovementFeedAsync(_moves, MovesPageSize, from, 5, () => _moves.Rows.Count(m => ProductHistoryText.Matches(m, _group)) > matchedBefore, RenderMoves);
    }

    /// <summary>2026-12-05: «Продажи по месяцам» — одним запросом сводки; не вышло (сервер без неё, ошибка, непонятный ответ) — прежний расчёт по операциям.</summary>
    private async Task LoadSalesAsync()
    {
        var feed = _sales;
        if (feed.Loading)
            return;
        if (feed.Page == 0 && Blocked() is null)
        {
            var token = feed.Cts.Token;
            feed.Loading = true;
            feed.Error = null;
            RenderSales();
            try
            {
                var months = await Task.Run(() => _source!.MonthlyAsync(_productId, ProductHistoryText.SalesMonths, token), token).ConfigureAwait(true);
                if (token.IsCancellationRequested)
                    return;
                if (months is not null)
                {
                    _serverMonths = months;
                    feed.Loaded = true;
                    feed.Loading = false;
                    RenderSales();
                    return;
                }

                PosLogger.Log($"История товара {_productId}: сводка по месяцам непонятной формы — считаю по операциям", "WARNING");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (token.IsCancellationRequested)
                    return;
                PosLogger.Log($"История товара {_productId}: сводка по месяцам не получена, считаю по операциям — {ex.Message}", "WARNING");
            }

            feed.Loading = false;
        }

        await LoadMovementFeedAsync(feed, SalesPageSize, ProductHistoryText.SalesFrom(DateTime.Today), SalesPagesAtOnce, () => false, RenderSales).ConfigureAwait(true);
    }

    private async Task LoadMovementFeedAsync(Feed<ProductMovement> feed, int pageSize, DateTime? from, int pages, Func<bool> enough, Action render)
    {
        if (feed.Loading)
            return;
        if (Blocked() is { } reason)
        {
            feed.Error = reason;
            render();
            return;
        }

        var token = feed.Cts.Token;
        feed.Loading = true;
        feed.Error = null;
        render();
        try
        {
            for (var i = 0; i < pages; i++)
            {
                var next = feed.Page + 1;
                var group = ReferenceEquals(feed, _moves) ? _feedGroup : ProductMovementGroup.All;
                Task<ProductHistoryPage<ProductMovement>> Ask(ProductMovementGroup g) => Task.Run(() => _source!.MovementsAsync(_productId, next, pageSize, from, g, token), token);
                ProductHistoryPage<ProductMovement> page;
                try
                {
                    page = await Ask(group).ConfigureAwait(true);
                }
                catch (ApiException ex) when (group != ProductMovementGroup.All && next == 1 && ex.StatusCode == 400 && !token.IsCancellationRequested)
                {
                    PosLogger.Log($"История товара {_productId}: сервер не принял отбор по виду — {ex.Message}", "WARNING");
                    _serverFilterOff = true;
                    _feedGroup = group = ProductMovementGroup.All;
                    page = await Ask(group).ConfigureAwait(true);
                }

                if (token.IsCancellationRequested)
                    return;
                // Старый сервер параметр молча пропускает: пришли чужие виды — отбираем сами, как раньше.
                if (page.Rows.Any(m => !ProductHistoryText.Matches(m, group)))
                    _serverFilterOff = true;
                feed.Take(ProductHistoryApi.SkipShifted(feed.Rows, page, feed.Count));
                if (!feed.More || enough())
                    break;
                render();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested)
            {
                PosLogger.Log($"История товара {_productId}: движение не загружено — {ex.Message}", "WARNING");
                feed.Error = ErrorTextFor(ex);
            }
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                feed.Loading = false;
                render();
            }
        }
    }

    private static string LoadedOf(Feed<ProductMovement> feed) => feed.Count >= 0
        ? T($"Загружено операций: {feed.Received} из {feed.Count}.", $"Жүктөлгөн операциялар: {feed.Received} / {feed.Count}.", $"Operations loaded: {feed.Received} of {feed.Count}.",
            $"Yüklenen işlem: {feed.Received} / {feed.Count}.", $"Yuklangan amallar: {feed.Received} / {feed.Count}.")
        : T($"Загружено операций: {feed.Received}.", $"Жүктөлгөн операциялар: {feed.Received}.", $"Operations loaded: {feed.Received}.",
            $"Yüklenen işlem: {feed.Received}.", $"Yuklangan amallar: {feed.Received}.");

    private void RenderMoves()
    {
        var feed = _moves;
        var pane = _movesPane;
        var shown = feed.Rows.Where(m => ProductHistoryText.Matches(m, _group)).ToList();
        pane.List.Children.Clear();
        foreach (var movement in shown)
            pane.List.Children.Add(MovementCard(movement));

        string? status = null;
        if (feed.Error is not null)
            status = feed.Error;
        else if (feed.Loading)
            status = T("Загружаю движение товара…", "Товардын кыймылы жүктөлүүдө…", "Loading product movement…", "Ürün hareketi yükleniyor…", "Mahsulot harakati yuklanmoqda…");
        else if (feed.Loaded && shown.Count == 0)
            status = feed.More
                ? T("Среди загруженных операций таких нет — нажмите «Показать ещё».", "Жүктөлгөн операциялардын арасында андайы жок — «Дагы көрсөтүү» басыңыз.",
                    "None among the loaded operations — press “Show more”.", "Yüklenen işlemler arasında yok — «Daha fazla göster»e basın.",
                    "Yuklangan amallar orasida bunday yo'q — «Yana ko'rsatish»ni bosing.")
                : T("Таких операций за этот период нет.", "Бул мезгилде андай операциялар жок.", "No such operations in this period.", "Bu dönemde böyle işlem yok.",
                    "Bu davrda bunday amallar yo'q.");
        pane.Say(status);
        pane.Retry.IsVisible = feed.Error is not null;
        pane.More.IsVisible = feed.Error is null && !feed.Loading && feed.More;
        pane.Footnote.Text = LoadedOf(feed) + (_group == ProductMovementGroup.All || !feed.More || (_feedGroup == _group && !_serverFilterOff) ? ""
            : " " + T("Отбор по виду — среди загруженных.", "Түрү боюнча тандоо — жүктөлгөндөрдүн арасынан.", "The type filter applies to the loaded ones.",
                "Tür filtresi yüklenenlere uygulanır.", "Tur bo'yicha saralash — yuklanganlar orasida."));
        pane.Footnote.IsVisible = feed.Loaded;
    }

    private Control MovementCard(ProductMovement m)
    {
        var view = ProductHistoryText.Movement(m, _money, _unit);
        var left = new StackPanel { Spacing = 3 };
        left.Children.Add(Strong(m.At.ToLocalTime().ToString("dd.MM.yyyy HH:mm", Ru) + " · " + view.Title));
        foreach (var line in view.Details)
            left.Children.Add(Soft(line));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(left);
        if (view.Quantity is { } quantity)
        {
            var q = Strong(quantity);
            q.TextWrapping = TextWrapping.NoWrap;
            q.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(q, 1);
            grid.Children.Add(q);
        }
        return SectionCards.Group(this, grid);
    }

    // ------------------------------------------------------------------ продажи по месяцам

    private void RenderSales()
    {
        var feed = _sales;
        var pane = _salesPane;
        pane.List.Children.Clear();
        var months = _serverMonths ?? (feed.Loaded ? ProductHistoryText.Monthly(feed.Rows, DateTime.Today, !feed.More) : null);
        if (months is not null)
        {
            pane.List.Children.Add(SectionCards.Group(this, SalesChart(months)));
            pane.List.Children.Add(SectionCards.Group(this, SalesTable(months)));
        }

        pane.Say(feed.Error ?? (feed.Loading
            ? T("Загружаю продажи за 12 месяцев…", "12 айлык сатуулар жүктөлүүдө…", "Loading sales for 12 months…", "12 aylık satışlar yükleniyor…", "12 oylik sotuvlar yuklanmoqda…")
              + (feed.Loaded ? " " + LoadedOf(feed) : "")
            : null));
        pane.Retry.IsVisible = feed.Error is not null;
        pane.More.IsVisible = feed.Error is null && !feed.Loading && feed.More;
        pane.Footnote.Text = _serverMonths is not null
            ? T("Месяцы посчитаны сервером NurCRM (время Бишкека). Приход — накладные и оприходования, сумма по закупке; продажи и возвраты — по цене продажи.",
                "Айларды NurCRM сервери эсептеген (Бишкек убактысы). Кириш — накладнойлор жана киреше кылуулар, суммасы сатып алуу баасы боюнча; сатуу жана кайтаруу — сатуу баасы боюнча.",
                "Months are calculated by the NurCRM server (Bishkek time). Received — supplier invoices and stock-ins, summed at purchase price; sales and returns — at sale price.",
                "Aylar NurCRM sunucusunda hesaplanır (Bişkek saati). Giriş — irsaliyeler ve stok girişleri, tutar alış fiyatıyla; satışlar ve iadeler — satış fiyatıyla.",
                "Oylarni NurCRM serveri hisoblagan (Bishkek vaqti). Kirim — nakladnoylar va kirim qilishlar, summa xarid narxida; sotuv va qaytarishlar — sotuv narxida.")
            : LoadedOf(feed) + " " + T("Считается количество по операциям «Продажа» и «Возврат от покупателя», присланным сервером.",
            "Сервер жиберген «Сатуу» жана «Сатып алуучудан кайтаруу» операцияларынын саны эсептелет.",
            "Quantities are taken from the “Sale” and “Customer return” operations sent by the server.",
            "Miktarlar, sunucunun gönderdiği «Satış» ve «Müşteri iadesi» işlemlerinden alınır.",
            "Miqdor server yuborgan «Sotuv» va «Xaridor qaytarishi» amallaridan olinadi.")
            + (feed.More ? " " + T("Часть месяцев ещё не загружена — нажмите «Показать ещё».", "Айрым айлар али жүктөлө элек — «Дагы көрсөтүү» басыңыз.",
                "Some months aren't loaded yet — press “Show more”.", "Bazı aylar henüz yüklenmedi — «Daha fazla göster»e basın.",
                "Ba'zi oylar hali yuklanmagan — «Yana ko'rsatish»ni bosing.") : "");
        pane.Footnote.IsVisible = feed.Loaded && !feed.Loading;
    }

    /// <summary>Столбики «продано» по месяцам; у не полностью загруженного месяца вместо числа «?» и столбика нет.</summary>
    private Control SalesChart(IReadOnlyList<ProductMonthSales> months)
    {
        const double barArea = 110;
        var max = months.Where(m => m.Complete).Select(m => m.Sold).DefaultIfEmpty(0).Max();
        var grid = new Grid { Name = "SalesChart", RowDefinitions = new RowDefinitions($"20,{barArea},Auto") };
        for (var i = 0; i < months.Count; i++)
        {
            var month = months[i];
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

            var value = Fit(Soft(month.Complete ? ProductHistoryText.Amount(month.Sold) : "?"));
            Grid.SetColumn(value, i);
            grid.Children.Add(value);

            var bar = new Border
            {
                Height = month.Complete && max > 0 && month.Sold > 0 ? Math.Max(3, month.Sold / max * (barArea - 4)) : 0,
                Margin = new Thickness(4, 0, 4, 0),
                CornerRadius = new CornerRadius(3, 3, 0, 0),
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            bar.Bind(Border.BackgroundProperty, bar.GetResourceObservable("BrushAccent"));
            var cell = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
            cell.Bind(Border.BorderBrushProperty, cell.GetResourceObservable("BrushBorder"));
            Grid.SetColumn(cell, i);
            Grid.SetRow(cell, 1);
            grid.Children.Add(cell);

            var name = Fit(Soft($"{ProductHistoryText.MonthShort(month.Month)}\n{new DateTime(month.Year, month.Month, 1).ToString("yy", Ru)}"));
            ((TextBlock)name.Child!).TextAlignment = TextAlignment.Center;
            Grid.SetColumn(name, i);
            Grid.SetRow(name, 2);
            grid.Children.Add(name);
        }

        return new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Strong(T($"Продано по месяцам, {_unit}", $"Айлар боюнча сатылды, {_unit}", $"Sold by month, {_unit}", $"Aylara göre satış, {_unit}", $"Oylar bo'yicha sotildi, {_unit}")),
                grid,
            },
        };
    }

    /// <summary>Подпись столбика: в узком окне уменьшается целиком, а не налезает на соседнюю.</summary>
    private static Viewbox Fit(TextBlock text)
    {
        text.TextWrapping = TextWrapping.NoWrap;
        return new Viewbox { Child = text, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(1, 0, 1, 0) };
    }

    /// <summary>Те же месяцы числами, новые сверху: продано и возвраты покупателей.</summary>
    private Control SalesTable(IReadOnlyList<ProductMonthSales> months)
    {
        var list = new StackPanel { Spacing = _serverMonths is null ? 4 : 10 }; // 2026-12-05: строки с суммами переносятся — месяцы разделяем
        foreach (var month in months.Reverse())
        {
            var text = !month.Complete
                ? T("не загружено", "жүктөлгөн жок", "not loaded", "yüklenmedi", "yuklanmagan")
                : ProductHistoryText.MonthText(month, _money, _unit);
            list.Children.Add(Plain($"{ProductHistoryText.MonthShort(month.Month)} {month.Year}: {text}"));
        }
        if (months.All(m => m.Complete))
            list.Children.Add(Strong(T("За 12 месяцев: ", "12 айда: ", "12 months: ", "12 ayda: ", "12 oyda: ") + ProductHistoryText.MonthText(ProductHistoryText.Total(months), _money, _unit)));
        return list;
    }
}
