using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-05 (идея из UMAG, одобрена владельцем): отчёт по всем скидкам — каждая строка со скидкой (когда, чек, товар, количество, цена до и после,
/// скидка и %, кассир, клиент), скидки на весь чек отдельными строками. Расчёты — <see cref="DiscountReport"/> (с тестами). Состав чека сервер отдаёт только
/// по одному: читаются самые новые чеки со скидкой (предел, прогресс, отмена), чего не прочитано — написано прямо.
/// Раздел программы владельца («Отчёты»); из кассы открывается нажатием на плитку «Скидки» в «Продажах» — тогда это окно со своими «Excel» и «Закрыть».</summary>
public sealed class DiscountsReportWindow : Window, IOwnerSectionRefresh, IOwnerSectionExcel, IOwnerSectionReload
{
    /// <summary>Строк на экране за раз — тысячи рамок слабый компьютер рисует долго; в Excel идут все.</summary>
    private const int RowsPerPage = 150;
    private const string Columns = "108,2*,134,106,*";
    private const double Gap = 10;
    private const double TableMinWidth = 640;

    private readonly StackPanel _periods = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly StackPanel _shows = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly TextBlock _periodLabel = new();
    private readonly ComboBox _cashiers = new() { MinWidth = 200, MaxWidth = 280, Height = 44, FontSize = 14, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _search;
    private readonly TextBlock _status = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressBar _bar = new() { Height = 4, MinHeight = 4, Width = 180, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly Button _cancel;
    private readonly StackPanel _body = new() { Spacing = 12 };
    private CancellationTokenSource? _cts;
    private bool _loading;
    private bool _syncing;
    private bool _preview;
    private string _period = "today";
    private (DateTime From, DateTime To) _custom;
    private DiscountReport.Show _show = DiscountReport.Show.All;
    private string? _cashier;
    private int _limit = RowsPerPage;
    private DateTime _loadedUtc = DateTime.UtcNow;
    private Data? _data;

    private sealed record Data(IReadOnlyList<DiscountReport.Receipt> Receipts, int Checked, bool Truncated, DateTime From, DateTime To, DiscountReport.LinesLoad? Load);

    public DiscountsReportWindow() : this(standalone: false)
    {
    }

    /// <summary>Окно из кассы («Продажи» → плитка «Скидки») за тот же период.</summary>
    public DiscountsReportWindow(DateTime from, DateTime to) : this(standalone: true)
    {
        var today = ServerClock.Today;
        (from, to) = from.Date <= to.Date ? (from.Date, to.Date) : (to.Date, from.Date);
        _custom = (from, to);
        _period = from == today && to == today ? "today"
            : from == today.AddDays(-1) && to == from ? "yesterday"
            : from == PeriodRange.WeekFrom(today) && to == today ? "week"
            : from == PeriodRange.MonthFrom(today) && to == today ? "month"
            : "custom";
        BuildBar();
    }

    private DiscountsReportWindow(bool standalone)
    {
        Title = TitleText;
        Width = 1100;
        Height = 760;
        _custom = (ServerClock.Today, ServerClock.Today);
        Use(this, BackgroundProperty, "BrushWindowBackdrop");

        var root = new StackPanel { Margin = OwnerSectionLayout.Margin, Spacing = 0 };
        if (standalone)
            root.Children.Add(StandaloneHeader());

        var bar = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var control in new[] { UiKit.WithPeriodLabel(UiKit.Segment(_periods), _periodLabel), UiKit.Segment(_shows) })
        {
            control.Margin = new Thickness(0, 0, 12, 8);
            bar.Children.Add(control);
        }
        root.Children.Add(bar);

        var filters = new WrapPanel { Orientation = Orientation.Horizontal };
        _search = UiKit.Search(this, Tr.T("Поиск по товару", "Товар боюнча издөө", "Search by product", "Ürüne göre ara", "Tovar bo'yicha qidirish"));
        _search.Width = 280;
        _search.Margin = new Thickness(0, 0, 0, 8);
        _cashiers.Margin = new Thickness(0, 0, 12, 8);
        Avalonia.Automation.AutomationProperties.SetName(_cashiers, ReportLabels.Cashier);
        Avalonia.Automation.AutomationProperties.SetName(_search, _search.Watermark);
        filters.Children.Add(_cashiers);
        filters.Children.Add(_search);
        root.Children.Add(filters);
        UiKit.OnTypedDebounced(_search, () => { _limit = RowsPerPage; Render(); });
        _cashiers.SelectionChanged += (_, _) =>
        {
            if (_syncing)
                return;
            _cashier = _cashiers.SelectedIndex > 0 ? _cashiers.SelectedItem as string : null;
            _limit = RowsPerPage;
            Render();
        };

        _cancel = Touch(UiKit.Ghost(this, Tr.T("Отменить", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")));
        _cancel.IsVisible = false;
        _cancel.Click += (_, _) => _cts?.Cancel();
        Use(_status, TextBlock.ForegroundProperty, "BrushTextSoft");
        var progress = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 10) };
        _status.Margin = new Thickness(0, 0, 12, 0);
        _bar.Margin = new Thickness(0, 0, 12, 0);
        progress.Children.Add(_status);
        progress.Children.Add(_bar);
        progress.Children.Add(_cancel);
        root.Children.Add(progress);
        root.Children.Add(_body);
        Content = new ScrollViewer { Content = root, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        FillCashiers(Array.Empty<string>());
        BuildBar();
        Opened += (_, _) => _ = LoadAsync();
        Closed += (_, _) => _cts?.Cancel();
        if (standalone)
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            EscapeKey.Attach(this);
            Opened += (_, _) =>
            {
                this.FitToScreen();
                FullscreenHelper.Apply(this);
            };
        }
    }

    public static string TitleText => Tr.T("Отчёт по скидкам", "Арзандатуулар отчёту", "Discount report", "İndirim raporu", "Chegirmalar hisoboti");

    /// <summary>Можно ли открыть отчёт из кассы: тариф и право — как у соседних отчётов («Продажи в убыток», «Кассиры и часы»), раздел не спрятан.</summary>
    internal static bool CanOpenFromKassa => TariffGate.CanUseSalesAnalytics && !SectionVisibility.IsHidden("discountreport");

    private Control StandaloneHeader()
    {
        var title = new ThemedText("NurFontTitle") { Text = TitleText, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        Use(title, TextBlock.ForegroundProperty, "BrushText");
        var excel = Touch(UiKit.Ghost(this, Tr.T("Выгрузить в Excel", "Excel'ге чыгаруу", "Export to Excel", "Excel'e aktar", "Excel'ga chiqarish")));
        excel.Name = "ExcelButton";
        excel.Click += (_, _) => _ = ExportAsync();
        var refresh = Touch(UiKit.Ghost(this, Tr.T("Обновить", "Жаңыртуу", "Refresh", "Yenile", "Yangilash")));
        refresh.Click += (_, _) => ReloadNow();
        var close = Touch(UiKit.Ghost(this, Tr.T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish")));
        close.Name = "CloseButton";
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { excel, refresh, close } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 10) };
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(title);
        grid.Children.Add(buttons);
        return grid;
    }

    private static Button Touch(Button b)
    {
        b.MinHeight = 44;
        b.Height = 44;
        return b;
    }

    // ── Фильтры ──

    private (DateTime From, DateTime To) Range()
    {
        var today = ServerClock.Today;
        return _period switch
        {
            "yesterday" => (today.AddDays(-1), today.AddDays(-1)),
            "week" => (PeriodRange.WeekFrom(today), today),
            "month" => (PeriodRange.MonthFrom(today), today),
            // 2026-12-25 (сравнение с UMAG, волна 2, п. 2): готовые «Вчера» / «3 месяца» — общий набор OwnerPeriodPresets
            OwnerPeriodPresets.Quarter => OwnerPeriodPresets.Bounds(OwnerPeriodPresets.Quarter, today),
            "custom" => _custom,
            _ => (today, today),
        };
    }

    private void BuildBar()
    {
        _periods.Children.Clear();
        _shows.Children.Clear();
        foreach (var (key, text) in new[]
                 {
                     ("today", Tr.T("Сегодня", "Бүгүн", "Today", "Bugün", "Bugun")),
                     ("yesterday", Tr.T("Вчера", "Кечээ", "Yesterday", "Dün", "Kecha")),
                     ("week", Tr.T("7 дней", "7 күн", "7 days", "7 gün", "7 kun")),
                     ("month", Tr.T("Этот месяц", "Бул ай", "This month", "Bu ay", "Shu oy")),
                     (OwnerPeriodPresets.Quarter, OwnerPeriodPresets.Label(OwnerPeriodPresets.Quarter)), // 2026-12-25 (волна 2, п. 2)
                     ("custom", Tr.T("Даты…", "Күндөр…", "Dates…", "Tarihler…", "Sanalar…")),
                 })
        {
            var b = UiKit.Seg(text, _period == key);
            b.MinHeight = 44;
            b.Click += (_, _) => _ = PickPeriodAsync(key);
            _periods.Children.Add(b);
        }
        foreach (var (value, text) in new[]
                 {
                     (DiscountReport.Show.All, Tr.T("Все", "Баары", "All", "Tümü", "Hammasi")),
                     (DiscountReport.Show.Lines, Tr.T("Только на строки", "Саптарга гана", "Lines only", "Yalnız satırlar", "Faqat qatorlar")),
                     (DiscountReport.Show.Receipt, Tr.T("Только на чек", "Чекке гана", "Receipt only", "Yalnız fiş", "Faqat chek")),
                 })
        {
            var b = UiKit.Seg(text, _show == value);
            b.MinHeight = 44;
            b.Click += (_, _) =>
            {
                _show = value;
                _limit = RowsPerPage;
                BuildBar();
                Render();
            };
            _shows.Children.Add(b);
        }
        var (from, to) = Range();
        _periodLabel.Text = PeriodRange.Label(from, to);
    }

    private async Task PickPeriodAsync(string key)
    {
        try
        {
            if (key == "custom")
            {
                var (from, to) = Range();
                var dialog = new FinanceDateRangeDialog(from, to);
                if (await PosDialogHost.ShowModalAsync(dialog, TopLevel.GetTopLevel(_body) as Window).ConfigureAwait(true) != true)
                    return;
                _custom = (dialog.FromDate.Date, dialog.ToDate.Date);
            }
            _period = key;
            _limit = RowsPerPage;
            BuildBar();
            await LoadAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Отчёт «Скидки»: период не выбран ({ex.Message}).", "WARNING");
        }
    }

    private void FillCashiers(IReadOnlyList<string> names)
    {
        _syncing = true;
        var items = new List<string> { Tr.T("Все кассиры", "Бардык кассирлер", "All cashiers", "Tüm kasiyerler", "Barcha kassirlar") };
        items.AddRange(names);
        // Выбранный кассир остаётся выбранным и в периоде, где у него скидок нет — тогда список пуст, а не «все».
        if (_cashier is not null && !items.Contains(_cashier))
            items.Add(_cashier);
        if (_cashiers.ItemsSource is not List<string> old || !old.SequenceEqual(items))
            _cashiers.ItemsSource = items;
        _cashiers.SelectedIndex = _cashier is null ? 0 : ((List<string>)_cashiers.ItemsSource!).IndexOf(_cashier);
        _syncing = false;
    }

    // ── Загрузка ──

    /// <summary>«Обновить» — перечитать список чеков с сервера (2026-12-19: готовый список иначе берётся из памяти на 10 минут).</summary>
    public void ReloadNow() => LoadAsync(fresh: true).FireAndForget("Скидки: обновить");

    /// <summary>Повтор чтения составов: список чеков берётся из памяти, составы прочитанных тоже — дочитываются только остальные.</summary>
    private void RetryLines() => LoadAsync().FireAndForget("Скидки: дочитать составы");

    public DateTime? RefreshOnShow()
    {
        if (_loading || DateTime.UtcNow - _loadedUtc <= TimeSpan.FromSeconds(60))
            return null;
        var dataAt = _loadedUtc.ToLocalTime();
        LoadAsync(fresh: true).FireAndForget("Скидки: обновить при показе");
        return dataAt;
    }

    /// <summary>Снимки и UI-тесты: готовые чеки без сервера. В программе не вызывается.</summary>
    public void ShowForPreview(IReadOnlyList<DiscountReport.Receipt> receipts, DiscountReport.LinesLoad? load, DateTime from, DateTime to, int checkedCount = 0,
        bool truncated = false)
    {
        _preview = true;
        _period = "custom";
        _custom = (from, to);
        _data = new Data(receipts, checkedCount == 0 ? receipts.Count : checkedCount, truncated, from, to, load);
        _loading = load is null;
        BuildBar();
        Busy(_loading, load is null ? (0, 0) : null);
        Render();
    }

    public DiscountReport.View? CurrentView => _data is null ? null : BuildView(_data);

    private async Task LoadAsync(bool fresh = false)
    {
        if (_preview)
        {
            Render();
            return;
        }
        _loadedUtc = DateTime.UtcNow;
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        var (from, to) = Range();
        _data = null;
        _loading = true;
        _body.Children.Clear();
        Busy(true, null);
        _status.Text = Tr.T("Загружаю список чеков с сервера NurCRM…", "NurCRM серверинен чектердин тизмеси жүктөлүүдө…", "Loading the receipt list from the NurCRM server…",
            "Fiş listesi NurCRM sunucusundan yükleniyor…", "Cheklar ro'yxati NurCRM serveridan yuklanmoqda…");
        try
        {
            var list = await DiscountReport.LoadReceiptsCachedAsync(
                async (page, ct) => await App.SalesApi.PosSalesListAsync(page, DiscountReport.ListPageSize, null, ct, dateFrom: from, dateToExclusive: to.AddDays(1)).ConfigureAwait(false),
                from, to, cts.Token, fresh).ConfigureAwait(true);
            if (!ReferenceEquals(cts, _cts))
                return;
            _data = new Data(list.Receipts, list.Checked, list.Truncated, from, to, null);
            Render();
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                if (ReferenceEquals(cts, _cts) && _loading)
                    Busy(true, p);
            });
            var load = await DiscountReport.LoadLinesAsync(list.Receipts, (id, ct) => SaleDetailCache.GetWithRetryAsync(id, ct), cts.Token, progress).ConfigureAwait(true);
            if (!ReferenceEquals(cts, _cts))
                return;
            _loading = false;
            _data = _data with { Load = load };
            Busy(false, null);
            Render();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Отменили ещё на списке чеков (составы при отмене возвращаются частично, без исключения).
            if (!ReferenceEquals(cts, _cts))
                return;
            _loading = false;
            _data = null;
            Busy(false, null);
            _status.Text = "";
            _body.Children.Clear();
            _body.Children.Add(StateBlock.Empty(this, Tr.T("Загрузка отменена", "Жүктөө токтотулду", "Loading cancelled", "Yükleme iptal edildi", "Yuklash bekor qilindi"),
                Tr.T("Отчёт не построен.", "Отчёт түзүлгөн жок.", "The report was not built.", "Rapor oluşturulmadı.", "Hisobot tuzilmadi."), StateBlock.RetryText, ReloadNow));
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(cts, _cts))
                return;
            _loading = false;
            _data = null;
            Busy(false, null);
            ShowFailure(ex);
        }
    }

    /// <summary>Нет связи, прав или сервер отказал — подпись с «Повторить», а не нули.</summary>
    public void ShowFailure(Exception ex)
    {
        _status.Text = "";
        _body.Children.Clear();
        _body.Children.Add(StateBlock.Failure(this, ex, Tr.T("Отчёт не построен", "Отчёт түзүлгөн жок", "The report was not built", "Rapor oluşturulamadı", "Hisobot tuzilmadi"), ReloadNow));
        PosLogger.Log($"Отчёт «Скидки»: не построен ({ex.Message}).", "WARNING");
    }

    private void Busy(bool busy, (int Done, int Total)? lines)
    {
        _bar.IsVisible = busy;
        _cancel.IsVisible = busy;
        var counting = busy && lines is { Total: > 0 };
        _bar.IsIndeterminate = busy && !counting;
        if (!counting)
            return;
        var (done, total) = lines!.Value;
        _bar.Maximum = total;
        _bar.Value = done;
        _status.Text = Tr.T($"Читаю товары чеков со скидкой: {done} из {total}…", $"Арзандатылган чектердин товарлары окулууда: {done} / {total}…",
            $"Reading items of discounted receipts: {done} of {total}…", $"İndirimli fişlerin ürünleri okunuyor: {done} / {total}…", $"Chegirmali cheklar tovarlari o'qilmoqda: {done} / {total}…");
    }

    // ── Показ ──

    private DiscountReport.View BuildView(Data data) =>
        DiscountReport.Build(data.Receipts, data.Load?.Lines ?? new Dictionary<string, DiscountReport.ReceiptLines>(), _cashier, _search.Text, _show);

    private void Render()
    {
        if (_data is not { } data)
            return;
        FillCashiers(DiscountReport.Cashiers(data.Receipts));
        _body.Children.Clear();
        var view = BuildView(data);
        var reading = data.Load is null;
        if (!reading)
        {
            var withDiscount = data.Receipts.Count(r => r.Counted);
            var onCredit = data.Receipts.Count(r => r.Counted && r.IsDebt);
            _status.Text = Tr.T($"Чеков за период: {data.Checked}, со скидкой: {withDiscount}", $"Мезгилдеги чектер: {data.Checked}, арзандатуу менен: {withDiscount}",
                    $"Receipts in the period: {data.Checked}, with a discount: {withDiscount}", $"Dönemdeki fişler: {data.Checked}, indirimli: {withDiscount}",
                    $"Davrdagi cheklar: {data.Checked}, chegirmali: {withDiscount}")
                + (onCredit > 0 ? Tr.T($" (из них в долг: {onCredit})", $" (анын ичинде карызга: {onCredit})", $" (on credit: {onCredit})", $" (veresiye: {onCredit})", $" (shundan qarzga: {onCredit})") : "")
                + ".";
        }

        if (!data.Receipts.Any(r => r.Counted))
        {
            if (data.Truncated)
                _body.Children.Add(Warning(TruncatedText()));
            _body.Children.Add(StateBlock.Empty(Tr.T("За этот период скидок нет", "Бул мезгилде арзандатуу жок", "No discounts in this period", "Bu dönemde indirim yok", "Bu davrda chegirma yo'q"),
                Tr.T("Выберите другой период.", "Башка мезгилди тандаңыз.", "Choose another period.", "Başka bir dönem seçin.", "Boshqa davrni tanlang.")));
            AddDropped(view);
            return;
        }

        _body.Children.Add(Tiles(view, reading));
        if (data.Truncated)
            _body.Children.Add(Warning(TruncatedText()));
        if (!reading && view.Gaps.Unread > 0)
            _body.Children.Add(UnreadNotice(data.Load!, view));
        if (view.Gaps.Mismatched > 0)
        {
            var n = view.Gaps.Mismatched;
            _body.Children.Add(Warning(Tr.T($"Чеков, где скидки строк больше скидки чека (сервер переписал чек после возврата): {n}. Сумма строк по ним не сходится с итогом.",
                $"Саптардын арзандатуусу чектикинен чоң болгон чектер (кайтаруудан кийин сервер чекти өзгөрткөн): {n}. Алар боюнча саптардын суммасы жыйынтыкка дал келбейт.",
                $"Receipts where line discounts exceed the receipt discount (rewritten by the server after a return): {n}. Their lines do not add up to the total.",
                $"Satır indirimleri fiş indiriminden büyük olan fişler (iadeden sonra sunucu değiştirmiş): {n}. Satır toplamı genel toplama uymaz.",
                $"Qator chegirmalari chek chegirmasidan katta bo'lgan cheklar (qaytarishdan keyin server o'zgartirgan): {n}. Ular bo'yicha qatorlar yig'indisi jamiga mos kelmaydi.")));
        }

        if (!reading)
        {
            if (view.Rows.Count > 0)
                _body.Children.Add(Table(view));
            else if (view.Gaps.Unread == 0)
                _body.Children.Add(StateBlock.Empty(Tr.T("По этим фильтрам скидок нет", "Бул чыпкалар боюнча арзандатуу жок", "No discounts match these filters",
                    "Bu filtrelere uyan indirim yok", "Bu filtrlar bo'yicha chegirma yo'q")));
        }
        AddDropped(view);
        _body.Children.Add(Soft(Tr.T(
            "«Скидок всего» — по оплаченным и частично возвращённым чекам, как «Кассиры и часы» и «Аналитика»; продажи в долг — отдельной суммой. Скидка на весь чек — скидка чека минус скидки его строк, по товарам не делится; оплата бонусами входит в неё. Цена, изменённая вручную, и оптовая цена скидкой не считаются. Чеки, ещё не отправленные на сервер, не входят.",
            "«Бардык арзандатуу» — төлөнгөн жана жарым-жартылай кайтарылган чектер боюнча, «Кассирлер жана сааттар» жана «Талдоо» сыяктуу; карызга сатуулар — өзүнчө сумма. Бүт чекке арзандатуу — чектин арзандатуусунан саптардыкын кемиткенде калганы, товарларга бөлүнбөйт; бонус менен төлөө ага кирет. Кол менен өзгөртүлгөн баа жана дүң баа арзандатуу болуп эсептелбейт. Серверге жөнөтүлө элек чектер кирбейт.",
            "“Total discounts” covers paid and partially returned receipts, like “Cashiers and hours” and “Analytics”; credit sales are summed separately. A whole-receipt discount is the receipt discount minus its line discounts and is not spread over products; bonus-point payment is part of it. A manually edited or wholesale price is not a discount. Receipts not yet sent to the server are not included.",
            "«Toplam indirim» ödenmiş ve kısmen iade edilmiş fişlere göredir («Kasiyerler ve saatler» ve «Analiz» gibi); veresiye satışlar ayrı toplanır. Tüm fişe indirim, fiş indiriminden satır indirimleri çıkarılarak bulunur ve ürünlere dağıtılmaz; bonusla ödeme buna dahildir. Elle değiştirilen fiyat ve toptan fiyat indirim sayılmaz. Sunucuya henüz gönderilmemiş fişler dahil değildir.",
            "«Jami chegirma» — to'langan va qisman qaytarilgan cheklar bo'yicha, «Kassirlar va soatlar» va «Tahlil» kabi; qarzga sotuvlar alohida jamlanadi. Butun chekka chegirma — chek chegirmasidan qator chegirmalari ayirmasi, tovarlarga taqsimlanmaydi; bonus bilan to'lov unga kiradi. Qo'lda o'zgartirilgan va ulgurji narx chegirma hisoblanmaydi. Serverga hali yuborilmagan cheklar kirmaydi.")));
    }

    private Control Tiles(DiscountReport.View view, bool reading)
    {
        var t = view.Totals;
        var gaps = view.Gaps.Unread > 0;
        // По строкам итог известен, только когда прочитано хоть что-то; пока читаем — «…», ничего не прочитано — «—», а не нули.
        var nothingRead = _data?.Load is { Lines.Count: 0, Wanted: > 0 };
        string FromLines(decimal value) => reading ? "…" : nothingRead ? "—" : MoneyText.Som(value);
        var partial = !reading && gaps && !nothingRead
            ? " " + Tr.T("(по прочитанным)", "(окулгандар боюнча)", "(read receipts)", "(okunanlar)", "(o'qilganlar bo'yicha)") : "";
        var tiles = new KpiTileGrid { MinTileWidth = 170, MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Left };
        tiles.Children.Add(UiKit.Kpi(
            (t.FromRows ? Tr.T("Скидок по фильтру", "Чыпка боюнча арзандатуу", "Discounts (filtered)", "Filtreye göre indirim", "Filtr bo'yicha chegirma")
                : Tr.T("Скидок всего", "Бардык арзандатуу", "Total discounts", "Toplam indirim", "Jami chegirma")) + (t.FromRows ? partial : ""),
            t.FromRows ? FromLines(t.Discount) : MoneyText.Som(t.Discount)));
        tiles.Children.Add(UiKit.Kpi(Tr.T("На товары", "Товарларга", "On products", "Ürünlere", "Tovarlarga") + partial, FromLines(t.OnLines)));
        tiles.Children.Add(UiKit.Kpi(Tr.T("На весь чек", "Бүт чекке", "On whole receipts", "Tüm fişe", "Butun chekka") + partial, FromLines(t.OnReceipt)));
        tiles.Children.Add(UiKit.Kpi(Tr.T("Чеков со скидкой", "Арзандатылган чектер", "Discounted receipts", "İndirimli fişler", "Chegirmali cheklar"),
            t.FromRows && (reading || nothingRead) ? (reading ? "…" : "—") : t.Receipts.ToString("N0", Ru)));
        if (t.DebtReceipts > 0)
            tiles.Children.Add(UiKit.Kpi(Tr.T($"В долг, отдельно · чеков {t.DebtReceipts}", $"Карызга, өзүнчө · чек {t.DebtReceipts}", $"On credit, separate · receipts {t.DebtReceipts}",
                $"Veresiye, ayrı · fiş {t.DebtReceipts}", $"Qarzga, alohida · chek {t.DebtReceipts}"), MoneyText.Som(t.DebtDiscount)));
        if (t.Bonus > 0)
            tiles.Children.Add(UiKit.Kpi(Tr.T("Из них бонусами", "Анын ичинен бонус менен", "Of which bonus points", "Bunun bonus kısmı", "Shundan bonus bilan"), MoneyText.Som(t.Bonus)));
        return tiles;
    }

    // 2026-12-19: явная надпись «показаны первые N чеков» (5 языков, общий текст отчётов владельца) вместо «чеков больше N».
    private static string TruncatedText() => SalesListPager.TruncatedNote(DiscountReport.MaxListPages * DiscountReport.ListPageSize);

    private static string UnreadReason(DiscountReport.LinesLoad load) =>
        load.Cancelled ? Tr.T("Чтение отменено.", "Окуу токтотулду.", "Reading was cancelled.", "Okuma iptal edildi.", "O'qish bekor qilindi.")
        : load.GaveUp || load.Failed > 0 ? Tr.T("Часть чеков не прочиталась: нет связи или сервер отказал.", "Чектердин бир бөлүгү окулган жок: байланыш жок же сервер баш тартты.",
            "Some receipts could not be read: no connection or the server refused.", "Bazı fişler okunamadı: bağlantı yok veya sunucu reddetti.", "Ba'zi cheklar o'qilmadi: aloqa yo'q yoki server rad etdi.")
        : Tr.T($"Читаются {DiscountReport.MaxDetailReceipts} самых новых чеков со скидкой — выберите период короче.", $"Арзандатылган эң жаңы {DiscountReport.MaxDetailReceipts} чек окулат — мезгилди кыскартыңыз.",
            $"Only the {DiscountReport.MaxDetailReceipts} newest discounted receipts are read — choose a shorter period.", $"Yalnızca en yeni {DiscountReport.MaxDetailReceipts} indirimli fiş okunur — daha kısa dönem seçin.",
            $"Faqat eng yangi {DiscountReport.MaxDetailReceipts} ta chegirmali chek o'qiladi — qisqaroq davr tanlang.");

    private Control UnreadNotice(DiscountReport.LinesLoad load, DiscountReport.View view)
    {
        var n = view.Gaps.Unread;
        var sum = MoneyText.Som(view.Gaps.UnreadDiscount);
        var text = Warning(Tr.T($"Показано не всё: нет строк по чекам — {n} (скидка {sum}). ", $"Баары көрсөтүлгөн жок: саптары жок чектер — {n} (арзандатуу {sum}). ",
            $"Not everything is shown: no lines for {n} receipts (discount {sum}). ", $"Hepsi gösterilmiyor: {n} fişin satırları yok (indirim {sum}). ",
            $"Hammasi ko'rsatilmagan: {n} ta chekning qatorlari yo'q (chegirma {sum}). ") + UnreadReason(load));
        if (!load.Cancelled && load.Failed == 0 && !load.GaveUp)
            return text;
        var retry = Touch(UiKit.Ghost(this, StateBlock.RetryText));
        retry.Name = "RetryLinesButton";
        retry.HorizontalAlignment = HorizontalAlignment.Left;
        retry.Click += (_, _) => RetryLines(); // прочитанные чеки берутся из памяти — дочитываются только остальные
        return new StackPanel { Spacing = 6, Children = { text, retry } };
    }

    private void AddDropped(DiscountReport.View view)
    {
        if (view.Gaps.Dropped == 0)
            return;
        var sum = MoneyText.Som(view.Gaps.DroppedDiscount);
        _body.Children.Add(Soft(Tr.T($"Не входят отменённые и полностью возвращённые чеки со скидкой: {view.Gaps.Dropped} (скидка {sum}).",
            $"Жокко чыгарылган жана толук кайтарылган арзандатылган чектер кирбейт: {view.Gaps.Dropped} (арзандатуу {sum}).",
            $"Canceled and fully returned discounted receipts are not included: {view.Gaps.Dropped} (discount {sum}).",
            $"İptal edilen ve tamamen iade edilen indirimli fişler dahil değil: {view.Gaps.Dropped} (indirim {sum}).",
            $"Bekor qilingan va to'liq qaytarilgan chegirmali cheklar kirmaydi: {view.Gaps.Dropped} (chegirma {sum}).")));
    }

    private Control Table(DiscountReport.View view)
    {
        var table = new StackPanel();
        table.Children.Add(HeaderRow());
        foreach (var row in view.Rows.Take(_limit))
            table.Children.Add(DataRow(row));
        var content = new StackPanel { Spacing = 8 };
        // Таблица — по ширине карточки (внутри боковой прокрутки без этого колонка товара не переносит строки и таблица уезжает вправо); уже 640 — боковая прокрутка.
        var scroll = new ScrollViewer { Content = table, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        scroll.SizeChanged += (_, e) => table.Width = Math.Max(TableMinWidth, e.NewSize.Width);
        content.Children.Add(scroll);
        var left = view.Rows.Count - _limit;
        if (left > 0)
        {
            var more = Touch(UiKit.Ghost(this, Tr.T($"Показать ещё (осталось строк: {left})", $"Дагы көрсөтүү (калган саптар: {left})", $"Show more (rows left: {left})",
                $"Daha fazla göster (kalan satır: {left})", $"Yana ko'rsatish (qolgan qatorlar: {left})")));
            more.Name = "MoreButton";
            more.HorizontalAlignment = HorizontalAlignment.Left;
            more.Click += (_, _) =>
            {
                _limit += RowsPerPage;
                Render();
            };
            content.Children.Add(more);
        }
        var card = new Border { Padding = new Thickness(14, 10), BorderThickness = new Thickness(1), Child = content };
        Use(card, Border.BackgroundProperty, "BrushPanel");
        Use(card, Border.BorderBrushProperty, "BrushBorder");
        Use(card, Border.CornerRadiusProperty, "SettingsCardRadius");
        return card;
    }

    private Grid HeaderRow()
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(0, 0, 0, 4) };
        var heads = new[]
        {
            Tr.T("Дата, чек", "Күнү, чек", "Date, receipt", "Tarih, fiş", "Sana, chek"),
            Tr.T("Товар", "Товар", "Product", "Ürün", "Tovar"),
            Tr.T("Цена до и после", "Мурунку жана кийинки баа", "Price before, after", "Önceki ve sonraki fiyat", "Oldingi va keyingi narx"),
            Tr.T("Скидка", "Арзандатуу", "Discount", "İndirim", "Chegirma"),
            Tr.T("Кассир, клиент", "Кассир, кардар", "Cashier, customer", "Kasiyer, müşteri", "Kassir, mijoz"),
        };
        for (var i = 0; i < heads.Length; i++)
        {
            var t = new ThemedText("NurFontCaption")
            {
                Text = heads[i], FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Bottom,
                TextAlignment = i is 2 or 3 ? TextAlignment.Right : TextAlignment.Left,
                Margin = new Thickness(0, 0, i < 4 ? Gap : 0, 0),
            };
            Use(t, TextBlock.ForegroundProperty, "BrushTextSoft");
            Grid.SetColumn(t, i);
            g.Children.Add(t);
        }
        return g;
    }

    private Control DataRow(DiscountReport.Row r)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns) };
        void Put(int column, bool right, params (string Text, string Brush, bool Strong)[] lines)
        {
            var stack = new StackPanel { Spacing = 1, Margin = new Thickness(0, 0, column < 4 ? Gap : 0, 0) };
            foreach (var (text, brush, strong) in lines)
            {
                if (text.Length == 0)
                    continue;
                var t = new TextBlock
                {
                    Text = text, FontSize = strong ? 14 : 12.5, FontWeight = strong ? FontWeight.SemiBold : FontWeight.Normal,
                    TextWrapping = right ? TextWrapping.NoWrap : TextWrapping.Wrap, TextAlignment = right ? TextAlignment.Right : TextAlignment.Left,
                };
                Use(t, TextBlock.ForegroundProperty, brush);
                stack.Children.Add(t);
            }
            Grid.SetColumn(stack, column);
            g.Children.Add(stack);
        }

        var number = r.Receipt.Number.Length > 0 ? "№ " + r.Receipt.Number : "";
        Put(0, false, (r.Receipt.At.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture), "BrushText", false), (number, "BrushTextSoft", false));
        Put(1, false, (DiscountReport.ProductText(r), r.WholeReceipt ? "BrushAccentText" : "BrushText", true),
            (DiscountReport.QuantityText(r), "BrushTextSoft", false),
            (DiscountReport.MarkText(r.Marks), r.Marks.HasFlag(DiscountReport.Mark.Debt) ? "BrushDanger" : "BrushTextSoft", false));
        var was = Tr.T("было", "болгон", "was", "eski", "eski");
        var now = Tr.T("стало", "болду", "now", "yeni", "yangi");
        if (r.Before is { } before && r.After is { } after)
            Put(2, true, ($"{was} {MoneyText.Amount(before)}", "BrushTextSoft", false), ($"{now} {MoneyText.Amount(after)}", "BrushText", false));
        else
            Put(2, true, ("—", "BrushTextSoft", false));
        Put(3, true, (MoneyText.Amount(r.Discount), "BrushText", true), (r.Percent is { } p ? p.ToString("0.#", Ru) + " %" : "", "BrushTextSoft", false));
        Put(4, false, (r.Receipt.Cashier, "BrushText", false), (r.Receipt.Client, "BrushTextSoft", false));

        var line = new Border { Child = g, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 7) };
        Use(line, Border.BorderBrushProperty, "BrushBorder");
        return line;
    }

    private TextBlock Soft(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        Use(t, TextBlock.ForegroundProperty, "BrushTextSoft");
        return t;
    }

    private TextBlock Warning(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        Use(t, TextBlock.ForegroundProperty, "BrushDanger");
        return t;
    }

    private void Use(AvaloniaObject target, AvaloniaProperty property, string key) =>
        target.Bind(property, (target is Control own ? own : this).GetResourceObservable(key));

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    // ── Excel ──

    /// <summary>Пока отчёт читается — выгружать нечего (оболочка владельца так и скажет).</summary>
    public SectionTable? BuildExportTable()
    {
        if (_data is not { Load: { } load } data)
            return null;
        var view = BuildView(data);
        var notes = new List<string>();
        if (data.Truncated || view.Gaps.Unread > 0)
            notes.Add(view.Gaps.Unread > 0
                ? Tr.T($"неполный: нет строк по чекам — {view.Gaps.Unread}", $"толук эмес: саптары жок чектер — {view.Gaps.Unread}", $"incomplete: no lines for {view.Gaps.Unread} receipts",
                    $"eksik: {view.Gaps.Unread} fişin satırları yok", $"to'liq emas: {view.Gaps.Unread} ta chek qatorlari yo'q")
                : Tr.T("неполный: чеков больше предела", "толук эмес: чектер чектен ашык", "incomplete: too many receipts", "eksik: fiş sayısı sınırı aştı", "to'liq emas: chek soni chegaradan oshdi"));
        if (_cashier is not null)
            notes.Add(_cashier);
        if (!string.IsNullOrWhiteSpace(_search.Text))
            notes.Add("«" + _search.Text!.Trim() + "»");
        return DiscountReport.ExportTable(view, data.From, data.To, string.Join(" · ", notes));
    }

    /// <summary>«Выгрузить в Excel» окна из кассы — так же, как кнопка Excel оболочки владельца.</summary>
    private async Task ExportAsync()
    {
        // 2026-12-23: аудит владельца №3 — право «Выгрузка отчётов» во всех выгрузках отчётов.
        if (!NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(this, NurMarketKassa.Services.FuncRights.ExportReports))
            return;
        try
        {
            if (!TariffGate.CanUseAnalyticsExport)
            {
                Message(TariffGate.AnalyticsExportLockedMessage);
                return;
            }
            var table = BuildExportTable();
            if (table is null || table.Rows.Count == 0)
            {
                Message(Tr.T("Выгружать пока нечего: данные ещё не загружены или список пуст.", "Чыгара турган нерсе жок: маалымат жүктөлө элек же тизме бош.",
                    "Nothing to export yet: the data is not loaded or the list is empty.", "Henüz aktarılacak bir şey yok: veri yüklenmedi veya liste boş.",
                    "Hozircha chiqariladigan narsa yo'q: ma'lumot yuklanmagan yoki ro'yxat bo'sh."));
                return;
            }
            var shop = ReportShopName.Current;
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Tr.T("Сохранить в Excel", "Excel'ге сактоо", "Save to Excel", "Excel olarak kaydet", "Excel'ga saqlash"),
                SuggestedFileName = SectionTableExport.SuggestFileName(table, shop),
                FileTypeChoices = [new FilePickerFileType("Excel") { Patterns = ["*.xlsx"] }],
            }).ConfigureAwait(true);
            if (file is null)
                return;
            var path = ExportFileBridge.PathFor(file);
            await Task.Run(() => SectionTableExport.ExportToExcel(path, table, shop)).ConfigureAwait(true);
            path = await ExportFileBridge.CompleteAsync(file, path).ConfigureAwait(true);
            Message(Tr.T($"Файл сохранён: {path}", $"Файл сакталды: {path}", $"File saved: {path}", $"Dosya kaydedildi: {path}", $"Fayl saqlandi: {path}"));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Отчёт «Скидки»: выгрузка в Excel не удалась: {ex}", "WARNING");
            Message(Tr.T("Не удалось сохранить файл: ", "Файлды сактоо мүмкүн болгон жок: ", "Could not save the file: ", "Dosya kaydedilemedi: ", "Faylni saqlab bo'lmadi: ")
                + ServerOutageMonitor.FriendlyError(ex));
        }
    }

    private void Message(string text) =>
        PosMessageBox.Show(this, text, TitleText, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);

    /// <summary>Плитка «Скидки» («Продажи», «Продажи и финансы») открывает отчёт за тот же период. Право — как у соседних отчётов («Аналитика»).</summary>
    internal static async Task OpenFromKassaAsync(Window? owner, DateTime from, DateTime to)
    {
        try
        {
            if (!CanOpenFromKassa)
                return;
            if (!App.GetRequiredService<IPermissionService>().HasPermission(PosPermissions.ViewAnalytics))
            {
                PosMessageBox.Show(owner, Tr.T("Нет права «Аналитика» — отчёт по скидкам открывает тот, у кого оно есть.", "«Талдоо» укугу жок — арзандатуулар отчётун ошол укугу бар адам ачат.",
                        "No “Analytics” permission — the discount report is opened by someone who has it.", "«Analiz» yetkisi yok — indirim raporunu bu yetkiye sahip kişi açar.",
                        "«Tahlil» huquqi yo'q — chegirmalar hisobotini shu huquqi bor kishi ochadi."),
                    TitleText, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
                return;
            }
            await PosDialogHost.ShowModalAsync(new DiscountsReportWindow(from, to), owner).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Отчёт «Скидки» из кассы не открылся: {ex}", "WARNING");
        }
    }
}
