using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>
/// 2026-10-01, ТЗ-BE-2026-04 раздел 6 «Что сделает касса» (сервер сделал AN-11 и AN-12): раздел
/// программы владельца «Прибыль и деньги» — три отчёта сервера NurCRM за период:
/// • «Прибыль» (P&amp;L, GET api/main/analytics/pnl/): выручка − себестоимость = валовая прибыль −
///   операционные расходы = операционная прибыль. Закупка товара прибыль не уменьшает, пока товар не продан;
/// • «Движение денег» (Cash Flow, GET api/main/analytics/cashflow/): приход и расход денег по статьям;
/// • «Сверка» (GET api/main/analytics/reconcile/): 7 проверок сервера — сходятся ли отчёты между собой,
///   с разницей и примерами чеков.
/// Окно собрано в коде, как «Телеграм-бот»; цвета — из темы.
/// 2026-10-18, редизайн владельца (этап О3, макет ProfitCash.dc.html): без своего крупного заголовка (название раздела уже в
/// полосе программы владельца), период — сегменты справа (UiKit.Seg), строки отчёта — линиями без заливки, итог «Операционная
/// прибыль» / «Чистое движение денег» — плашкой, красной только при минусе (убыток). Расчёты и запросы — прежние.
/// </summary>
public sealed class ProfitCashReconcileWindow : Window, IOwnerSectionRefresh, IOwnerSectionExcel, IOwnerSectionReload
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private readonly StackPanel _periods = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly StackPanel _pnl = new() { Spacing = 6 };
    private readonly StackPanel _cash = new() { Spacing = 6 };
    private readonly StackPanel _checks = new() { Spacing = 6 };
    private readonly TextBlock _status = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    // 2026-11-12 (оценка UX/UI, Д-2): «сервер недоступен» — один блок на всю страницу вместо блока в левой колонке из трёх (две другие оставались пустыми) и повтора в строке состояния.
    private readonly Border _stateHost = new() { IsVisible = false };
    private Grid _columnsGrid = null!;
    private string _period = "month";
    /// <summary>2026-10-22 (зарплата: источник, статьи): расходы периода по названию статьи (salaries/rent/taxes/utilities); null — не получены.</summary>
    private Dictionary<string, decimal>? _named; // 2026-12-23 (аудит владельца №7, п. 7): деньги — decimal

    /// <summary>Строка расхода «по названию статьи». 2026-10-28: правило перенесено в общий <see cref="ProfitReport.Named"/> — его же
    /// берёт зарплата от прибыли, чтобы цифры совпадали с этим окном.</summary>
    private decimal Named(JsonElement block, string key, ref decimal moved, List<string> notes, string title) =>
        ProfitReport.Named(block, key, _named, ref moved, notes, title);

    private TextBlock NamedNote(List<string> notes) => Soft(
        Tr.T("Строки взяты по названию статьи расхода (зарплата, аренда, налоги — как в разделе «Зарплата» и при изъятии из кассы). ",
            "Саптар чыгым беренесинин аталышы боюнча алынды (эмгек акы, ижара, салык — «Эмгек акы» бөлүмүндөгүдөй жана кассадан алганда). ",
            "Lines are taken by expense category name (salary, rent, taxes — as in “Salary” and cash withdrawals). ",
            "Satırlar gider kalemi adına göre alındı (maaş, kira, vergi — «Maaş» bölümü ve kasadan çıkışlardaki gibi). ",
            "Qatorlar xarajat moddasi nomi bo'yicha olindi (ish haqi, ijara, soliq — «Ish haqi» bo'limi va kassadan olishdagidek).")
        + string.Join("; ", notes) + ". "
        + Tr.T("Разница вычтена из «Прочих расходов», итог сервера не менялся.", "Айырма «Башка чыгымдардан» алынды, сервердин жыйынтыгы өзгөргөн жок.",
            "The difference is taken out of “Other expenses”; the server total is unchanged.", "Fark «Diğer giderler»den düşüldü, sunucu toplamı değişmedi.",
            "Farq «Boshqa xarajatlar»dan ayirildi, server jami o'zgarmadi."));
    private CancellationTokenSource? _cts;

    public ProfitCashReconcileWindow()
    {
        Title = Tr.T("Прибыль и деньги", "Пайда жана акча", "Profit & cash", "Kâr ve nakit", "Foyda va pul");
        Width = 1200;
        Height = 820;
        Use(this, BackgroundProperty, "BrushWindowBackdrop");

        // 2026-10-18, этап О3: шапка — одна строка: слева пояснение «Период: … Цифры — с сервера NurCRM» (переносится), справа
        // период сегментами. Крупный заголовок «Прибыль, движение денег и сверка» убран — он повторял название раздела.
        var root = new Grid { Margin = OwnerSectionLayout.Margin, RowDefinitions = new RowDefinitions("Auto,*") };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 0, 0, 16) };
        Use(_status, TextBlock.ForegroundProperty, "BrushTextSoft");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Margin = new Thickness(0, 0, 16, 0);
        var periods = UiKit.WithPeriodLabel(UiKit.Segment(_periods), _periodLabel);
        Grid.SetColumn(periods, 1);
        header.Children.Add(_status);
        header.Children.Add(periods);
        // 2026-11-05 (функция 13): «Сверка выписки…» — безнал смен и оплаты поставщикам против банковской выписки (Excel/CSV), итог за месяц и выгрузка в Excel.
        var bankButton = UiKit.Ghost(this, Tr.T("Сверка выписки…", "Көчүрмөнү салыштыруу…", "Bank statement…", "Ekstre mutabakatı…", "Ko'chirmani solishtirish…"));
        bankButton.Margin = new Thickness(12, 0, 0, 0);
        bankButton.VerticalAlignment = VerticalAlignment.Center;
        Avalonia.Automation.AutomationProperties.SetName(bankButton, Tr.T("Сверка банковской выписки", "Банк көчүрмөсүн салыштыруу", "Bank statement reconciliation", "Banka ekstresi mutabakatı", "Bank ko'chirmasini solishtirish"));
        bankButton.Click += async (_, _) =>
        {
            // Раздел встроен в окно владельца: родитель диалога — окно, в котором он показан (как у DebtsWindow).
            if (TopLevel.GetTopLevel(this) is Window owner)
                await new NurMarketKassa.AvaloniaHost.Views.Dialogs.BankReconcileWindow().ShowDialog(owner).ConfigureAwait(true);
        };
        Grid.SetColumn(bankButton, 2);
        header.Children.Add(bankButton);
        root.Children.Add(header);

        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,16,*,16,*") };
        // 2026-10-19, этап О10 (аудит: «Прибыль (P&L)» — слово бухгалтера): просто «Прибыль».
        var cards = new[]
        {
            Card(Tr.T("Прибыль", "Пайда", "Profit", "Kâr", "Foyda"), _pnl, 0),
            Card(Tr.T("Движение денег", "Акчанын кыймылы", "Cash flow", "Nakit akışı", "Pul harakati"), _cash, 2),
            Card(Tr.T("Сверка отчётов", "Отчёттарды салыштыруу", "Report reconciliation", "Rapor mutabakatı", "Hisobotlarni solishtirish"), _checks, 4),
        };
        foreach (var c in cards)
            columns.Children.Add(c);
        // 2026-12-23 (аудит владельца №3, адаптивность): на узком окне (1024×600 с меню, телефон) — две колонки или одна с общей прокруткой, а не всегда три.
        var columnsScroll = new ScrollViewer
        {
            Content = columns,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        columnsScroll.SizeChanged += (_, e) => ApplyColumns(columns, columnsScroll, cards, e.NewSize.Width);
        Grid.SetRow(columnsScroll, 1);
        root.Children.Add(columnsScroll);
        _columnsGrid = columns;
        Grid.SetRow(_stateHost, 1);
        root.Children.Add(_stateHost);
        Content = root;

        BuildPeriods();
        Opened += (_, _) =>
        {
            // 2026-12-23 (аудит владельца №8, адаптивность): отдельным окном 1200×820 — не шире и не выше рабочей области (сенсор 1024×600); разделом — как было
            NurMarketKassa.AvaloniaHost.Views.Dialogs.DialogScreenFit.FitToKassaScreen(this, 24);
            _ = LoadAsync();
        };
        Closed += (_, _) => _cts?.Cancel();
    }

    /// <summary>Сколько колонок сейчас (для проверок).</summary>
    public int ColumnCount { get; private set; } = 3;

    /// <summary>2026-12-23 (аудит владельца №3, адаптивность): ≥ 1100 точек — три колонки (каждая со своей прокруткой), 700–1100 — две (сверка под ними),
    /// уже — одна; в две и одну колонку карточки идут по содержимому, прокручивается вся страница.</summary>
    internal static int ColumnsFor(double width) => width >= 1100 ? 3 : width >= 700 ? 2 : 1;

    private void ApplyColumns(Grid grid, ScrollViewer scroll, Border[] cards, double width)
    {
        var n = width > 0 ? ColumnsFor(width) : 3;
        if (n == ColumnCount && grid.ColumnDefinitions.Count == (n == 3 ? 5 : n == 2 ? 3 : 1))
            return;
        ColumnCount = n;
        grid.ColumnDefinitions = new ColumnDefinitions(n == 3 ? "*,16,*,16,*" : n == 2 ? "*,16,*" : "*");
        grid.RowDefinitions = new RowDefinitions(n == 3 ? "*" : n == 2 ? "Auto,16,Auto" : "Auto,16,Auto,16,Auto");
        scroll.VerticalScrollBarVisibility = n == 3 ? Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        for (var i = 0; i < cards.Length; i++)
        {
            var (col, row, span) = n switch
            {
                3 => (i * 2, 0, 1),
                2 => i < 2 ? (i * 2, 0, 1) : (0, 2, 3),
                _ => (0, i * 2, 1),
            };
            Grid.SetColumn(cards[i], col);
            Grid.SetRow(cards[i], row);
            Grid.SetColumnSpan(cards[i], span);
        }
    }

    // 2026-10-20, проверка фильтров: общие правила периода (PeriodRange) и подпись дат рядом с сегментами.
    private readonly TextBlock _periodLabel = new();

    private (DateTime From, DateTime To) Range() => _period switch
    {
        // 2026-12-24 (независимый аудит владельца №14, Б-4): «сегодня» по часам сервера (ServerClock), как «Финансы» и «Сводка», а не по часам ПК
        "today" => (ServerClock.Today, ServerClock.Today),
        // 2026-12-25 (сравнение с UMAG, волна 2, п. 2): готовые «Вчера» / «3 месяца» — общий набор OwnerPeriodPresets
        OwnerPeriodPresets.Yesterday => OwnerPeriodPresets.Bounds(OwnerPeriodPresets.Yesterday, ServerClock.Today),
        "week" => (PeriodRange.WeekFrom(ServerClock.Today), ServerClock.Today),
        "quarter" => (ServerClock.Today.AddMonths(-3).AddDays(1), ServerClock.Today),
        _ => (PeriodRange.MonthFrom(ServerClock.Today), ServerClock.Today),
    };

    private void BuildPeriods()
    {
        _periods.Children.Clear();
        void Add(string key, string text)
        {
            // 2026-10-18, этап О3: сегмент; выбранный — тёмно-синий (было: серые кнопки и светло-жёлтая выбранная).
            var b = UiKit.Seg(text, key == _period);
            b.Click += (_, _) =>
            {
                _period = key;
                BuildPeriods();
                _ = LoadAsync();
            };
            _periods.Children.Add(b);
        }

        Add("today", Tr.T("Сегодня", "Бүгүн", "Today", "Bugün", "Bugun"));
        Add(OwnerPeriodPresets.Yesterday, OwnerPeriodPresets.Label(OwnerPeriodPresets.Yesterday)); // 2026-12-25 (волна 2, п. 2)
        Add("week", Tr.T("7 дней", "7 күн", "7 days", "7 gün", "7 kun"));
        Add("month", Tr.T("Этот месяц", "Бул ай", "This month", "Bu ay", "Shu oy"));
        Add("quarter", Tr.T("3 месяца", "3 ай", "3 months", "3 ay", "3 oy"));
        var (from, to) = Range();
        _periodLabel.Text = PeriodRange.Label(from, to);
    }

    private bool _loadedOnce;
    private string? _shownPeriod;

    /// <summary>2026-11-02 (аудит №2, В-07): то, что показано на экране (прибыль, деньги, сверка), построчно — «раздел / показатель / значение».</summary>
    public SectionTable? BuildExportTable()
    {
        var rows = new List<object?[]>();
        void Harvest(string section, StackPanel panel)
        {
            foreach (var child in panel.Children)
            {
                if (child is TextBlock head && !string.IsNullOrWhiteSpace(head.Text))
                {
                    rows.Add([section, head.Text.Trim(), ""]);
                    continue;
                }
                if (child is Border { Child: { } content })
                {
                    var texts = content.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text?.Trim() ?? "").Where(t => t.Length > 0).ToList();
                    if (texts.Count >= 2)
                        rows.Add([section, texts[0], texts[1]]);
                    else if (texts.Count == 1)
                        rows.Add([section, texts[0], ""]);
                }
            }
        }
        Harvest(Tr.T("Прибыль и расходы", "Пайда жана чыгымдар", "Profit and expenses", "Kâr ve giderler", "Foyda va xarajatlar"), _pnl);
        Harvest(Tr.T("Деньги", "Акча", "Money", "Para", "Pul"), _cash);
        Harvest(Tr.T("Сверка", "Салыштыруу", "Reconciliation", "Mutabakat", "Solishtirish"), _checks);
        if (rows.Count == 0)
            return null;
        var (from, to) = Range();
        return new SectionTable(Tr.T("Прибыль и деньги", "Пайда жана акча", "Profit and cash", "Kâr ve nakit", "Foyda va pul"), $"{from:dd.MM.yyyy} — {to:dd.MM.yyyy}",
        [
            new XlColumn(Tr.T("Раздел", "Бөлүм", "Section", "Bölüm", "Bo'lim")),
            new XlColumn(Tr.T("Показатель", "Көрсөткүч", "Indicator", "Gösterge", "Ko'rsatkich")),
            new XlColumn(Tr.T("Значение", "Мааниси", "Value", "Değer", "Qiymat")),
        ], rows);
    }

    /// <summary>2026-11-01 (В2-03): когда раздел последний раз начинал загрузку — для RefreshOnShow.</summary>
    private DateTime _loadedUtc = DateTime.UtcNow;

    /// <summary>2026-11-29: «Обновить» в строке над разделом программы владельца — перечитать сейчас.</summary>
    public void ReloadNow() => _ = LoadAsync();

    public DateTime? RefreshOnShow()
    {
        if (DateTime.UtcNow - _loadedUtc <= TimeSpan.FromSeconds(60))
            return null;
        var dataAt = _loadedUtc.ToLocalTime();
        _ = LoadAsync();
        return dataAt;
    }

    private async Task LoadAsync()
    {
        _loadedUtc = DateTime.UtcNow;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var (from, to) = Range();
        _stateHost.IsVisible = false;
        _stateHost.Child = null;
        _columnsGrid.IsVisible = true;
        // 2026-12-23 (аудит владельца №3, удобство): сменили период — цифры прошлого периода не висят до ответа сервера.
        if (_shownPeriod is not null && _shownPeriod != _period)
        {
            _pnl.Children.Clear();
            _cash.Children.Clear();
            _checks.Children.Clear();
        }
        _shownPeriod = _period;
        _status.Text = Tr.T("Загрузка с сервера NurCRM…", "NurCRM серверинен жүктөлүүдө…", "Loading from the NurCRM server…", "NurCRM sunucusundan yükleniyor…", "NurCRM serveridan yuklanmoqda…");
        var query = new Dictionary<string, string>
        {
            ["date_from"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["date_to"] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
        var api = App.GetRequiredService<NurMarketApiClient>();

        async Task<JsonElement?> Get(string path)
        {
            try
            {
                // 2026-12-23 (аудит владельца №6, п. 2): pnl — через общий кэш на 60 с (те же цифры у «Финансов», «Зарплаты», «По категориям»)
                if (path == PnlCache.Path)
                    return await PnlCache.GetAsync(api, query, ct).ConfigureAwait(true);
                return await api.RequestAsync(HttpMethod.Get, path, null, query, ct, TimeSpan.FromSeconds(60)).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Прибыль и деньги: {path} не получен: {ex.Message}", "WARNING");
                return null;
            }
        }

        try
        {
            // 2026-10-31 (стресс-тест 1.17.68): клик периода слал 7 запросов, прежние только отменялись — пауза 250 мс: быстрая серия кликов шлёт запросы один раз.
            if (_loadedOnce)
                await Task.Delay(250, ct).ConfigureAwait(true);
            _loadedOnce = true;
            var pnlTask = Get("api/main/analytics/pnl/");
            // 2026-11-13 (Л-13): прибыль прошлого периода (те же правила, что у «Сводки» и «Кассиров и часов») — строки «↑↓ %» под прибылью; сбой не мешает окну.
            var prevPnlTask = GetPreviousPnlAsync(api, from, to, ct);
            var cashTask = Get("api/main/analytics/cashflow/");
            var checkTask = Get("api/main/analytics/reconcile/");
            // 2026-10-06, ТЗ ч.12, п. 3.1 (сервер выложил 05.10): доход без задвоения — одна продажа = один доход,
            // способ оплаты — разбивка; оплата долга — приход денег, а не выручка. Проверено 06.10: доход = выручке сводки.
            query["operations"] = "0";
            var financeTask = Get("api/main/analytics/finance/");
            // 2026-10-27, аудит владельца В-3: тот же период по отчёту «Продажи» (analytics/market) — для сверки способов оплаты с вкладкой
            // «Продажи и финансы»; сбой не мешает окну (null — сверка просто не показывается).
            var salesTask = ServerSalesSummary.FetchAsync(from, to, ct);
            // 2026-10-22 (статьи изъятия): изъятия из кассы смен по статьям — отчёт pnl делит расходы только на зарплату,
            // аренду, налоги, коммунальные и «прочие»; остальные статьи (транспорт, хознужды, инкассация…) группируем сами.
            var articlesTask = CashArticles.WithdrawalsByArticleAsync(api, from, to, ct);
            // 2026-11-26 («при внесении и изъятии на аналитике покажется только изъятие, а внесение исчезает»): внесения в кассу по статьям — второй половиной рядом.
            var depositsTask = CashArticles.DepositsByArticleAsync(api, from, to, ct);
            // 2026-10-22 (зарплата: источник, статьи): веб считает «Зарплата / Аренда / Налоги» по системной статье (slug) — выплаты и
            // изъятия со статьёй по названию там дают 0,00. Берём расходы периода и группируем по названию статьи сами.
            var namedTask = CashArticles.ExpensesByNamedCategoryAsync(api, from, to, ct);
            var pnl = await pnlTask.ConfigureAwait(true);
            var cash = await cashTask.ConfigureAwait(true);
            var check = await checkTask.ConfigureAwait(true);
            var finance = await financeTask.ConfigureAwait(true);
            _named = await namedTask.ConfigureAwait(true);
            // 2026-10-31 (стресс-тест 1.17.68, п. 9): сервер не ответил ни на один отчёт — не рисуем нули, а говорим «нет связи» + «Повторить».
            if (pnl is null && cash is null && check is null && finance is null)
            {
                _pnl.Children.Clear();
                _cash.Children.Clear();
                _checks.Children.Clear();
                _columnsGrid.IsVisible = false;
                _stateHost.Child = ServerOfflineNotice.Build(this, () => _ = LoadAsync());
                _stateHost.IsVisible = true;
                _status.Text = "";
                return;
            }
            RenderPnl(pnl, await prevPnlTask.ConfigureAwait(true), from, to);
            RenderArticles(await articlesTask.ConfigureAwait(true), await depositsTask.ConfigureAwait(true));
            RenderCash(cash);
            RenderFinance(finance);
            try
            {
                RenderPaymentCompare(finance, await salesTask.ConfigureAwait(true));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Прибыль и деньги: сверка способов оплаты не получена: {ex.Message}", "WARNING");
            }
            RenderChecks(check);
            _status.Text = Tr.T($"Период: {from:dd.MM.yyyy} — {to:dd.MM.yyyy}. Цифры — с сервера NurCRM, те же, что на сайте.",
                $"Мезгил: {from:dd.MM.yyyy} — {to:dd.MM.yyyy}. Сандар — NurCRM серверинен, сайттагыдай.",
                $"Period: {from:dd.MM.yyyy} — {to:dd.MM.yyyy}. Figures come from the NurCRM server, the same as on the website.",
                $"Dönem: {from:dd.MM.yyyy} — {to:dd.MM.yyyy}. Rakamlar NurCRM sunucusundan, sitedekiyle aynı.",
                $"Davr: {from:dd.MM.yyyy} — {to:dd.MM.yyyy}. Raqamlar NurCRM serveridan, saytdagidek.")
                + " " + OwnerReportRules.DataAsOf(DateTime.Now); // 2026-12-23 (аудит владельца №3): «данные на ЧЧ:мм» во всех отчётах
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>2026-11-13 (Л-13): отчёт «Прибыль и убытки» за предыдущий период (день к вчера, 7 дней к прошлым 7, месяц к прошлому месяцу, 3 месяца к предыдущим);
    /// null — сервер не ответил.</summary>
    private async Task<JsonElement?> GetPreviousPnlAsync(NurMarketApiClient api, DateTime from, DateTime to, CancellationToken ct)
    {
        var kind = _period switch
        {
            "today" => OwnerReportsMath.PeriodKind.Day,
            "week" => OwnerReportsMath.PeriodKind.Week,
            "month" => OwnerReportsMath.PeriodKind.Month,
            _ => OwnerReportsMath.PeriodKind.Custom,
        };
        var (pFrom, pTo) = OwnerReportsMath.ComparePeriod(from, to, kind, OwnerReportsMath.CompareBase.Previous);
        var query = new Dictionary<string, string>
        {
            ["date_from"] = pFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["date_to"] = pTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
        try
        {
            return await PnlCache.GetAsync(api, query, ct).ConfigureAwait(true); // 2026-12-23 (аудит владельца №6, п. 2): общий кэш pnl
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Прибыль и деньги: прибыль прошлого периода не получена: {ex.Message}", "WARNING");
            return null;
        }
    }

    /// <summary>2026-11-13 (Л-13): блок «Сравнение с прошлым периодом» — выручка, валовая и чистая прибыль со стрелкой ↑↓ и процентом; прошлого нет — блока нет.</summary>
    private void AddPnlCompare(JsonElement current, JsonElement? previous, DateTime from, DateTime to)
    {
        if (previous is not { ValueKind: JsonValueKind.Object } prev)
            return;
        var kind = _period switch
        {
            "today" => OwnerReportsMath.PeriodKind.Day,
            "week" => OwnerReportsMath.PeriodKind.Week,
            "month" => OwnerReportsMath.PeriodKind.Month,
            _ => OwnerReportsMath.PeriodKind.Custom,
        };
        var (pFrom, pTo) = OwnerReportsMath.ComparePeriod(from, to, kind, OwnerReportsMath.CompareBase.Previous);
        _pnl.Children.Add(Head(Tr.T($"Сравнение: {PeriodRange.Label(pFrom, pTo)}", $"Салыштыруу: {PeriodRange.Label(pFrom, pTo)}", $"Comparison: {PeriodRange.Label(pFrom, pTo)}",
            $"Karşılaştırma: {PeriodRange.Label(pFrom, pTo)}", $"Taqqoslash: {PeriodRange.Label(pFrom, pTo)}")));
        foreach (var (title, key) in new[]
                 {
                     (Tr.T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), "revenue"),
                     (ProfitTerms.Gross, "gross_profit"),
                     (ProfitTerms.Net, "operating_profit"),
                 })
        {
            // 2026-12-23 (аудит владельца №3, п. 4): поля нет в одном из периодов — «—», а не сравнение с нулём.
            if (Num(current, key) is null || Num(prev, key) is null)
            {
                _pnl.Children.Add(Row(title, MoneyText.NotANumber, false));
                continue;
            }
            var cur = Num(current, key)!.Value;
            var was = Num(prev, key)!.Value;
            // Дельта от отрицательной или нулевой прибыли не считается (сравнивать не с чем) — показываем прежнюю сумму без процента.
            _pnl.Children.Add(Row(title, OwnerReportsMath.Arrow(OwnerReportsMath.DeltaPercent(cur, was)) + "  ·  " + Tr.T("было", "болгон", "was", "önceki", "oldin") + " " + MoneyText.Som(was), false));
        }
    }

    private void RenderPnl(JsonElement? data, JsonElement? previous = null, DateTime from = default, DateTime to = default)
    {
        _pnl.Children.Clear();
        if (data is not { ValueKind: JsonValueKind.Object } d)
        {
            _pnl.Children.Add(Soft(NotAvailable()));
            return;
        }

        _pnl.Children.Add(Row(Tr.T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), Money(d, "revenue"), false));
        // 2026-10-19, этап О10: простые слова и те же названия прибыли, что на Сводке и в Аналитике (ProfitTerms).
        _pnl.Children.Add(Row(Tr.T("Закупочная цена проданного", "Сатылгандын сатып алуу баасы", "Purchase cost of goods sold", "Satılanların alış fiyatı", "Sotilganlarning xarid narxi"), Signed("− ", d, "cogs"), false));
        _pnl.Children.Add(Row(ProfitTerms.Gross,
            Money(d, "gross_profit") + (Num(d, "margin_percent") is { } m ? $"  ·  {m.ToString("0.#", Ru)} %" : ""), true));
        if (d.TryGetProperty("opex", out var opex) && opex.ValueKind == JsonValueKind.Object)
        {
            // 2026-10-28: строки расходов — общая функция ProfitReport.ExpenseLines (та же, что считает зарплату от прибыли).
            var notes = new List<string>();
            foreach (var line in ProfitReport.ExpenseLines(opex, _named, notes))
            {
                if (line.Amount > 0.004m)
                    _pnl.Children.Add(Row("   " + line.Title, "− " + MoneyText.Som(line.Amount), false));
                else if (line.Amount < -0.004m) // 2026-12-23 (аудит владельца №4, п. 5): «Прочие» не обрезаются до 0 — поправка, чтобы строки сходились с «Расходами всего»
                    _pnl.Children.Add(Row("   " + line.Title + Tr.T(" (поправка: статьи выше учтены по названию)", " (оңдоо: жогорудагы беренелер аталышы боюнча эсептелди)", " (adjustment: items above counted by name)", " (düzeltme: yukarıdaki kalemler ada göre sayıldı)", " (tuzatish: yuqoridagi moddalar nomi bo'yicha hisoblandi)"),
                        "+ " + MoneyText.Som(-line.Amount), false));
            }
            if (notes.Count > 0)
                _pnl.Children.Add(NamedNote(notes));
            // 2026-10-19, этап О10 (аудит: «Прочие расходы» и «Операционные расходы» с одной суммой путают): итог — «Расходы всего».
            _pnl.Children.Add(Row(Tr.T("Расходы всего", "Бардык чыгымдар", "Total expenses", "Toplam giderler", "Jami xarajatlar"), Signed("− ", opex, "total"), true));
        }
        // 2026-10-19, этап О10: «Операционная прибыль» сервера (валовая − расходы) — «Чистая прибыль», как в Аналитике; под итогом —
        // как считается.
        _pnl.Children.Add(Row(ProfitTerms.Net, Money(d, "operating_profit"), true,
            result: Num(d, "operating_profit") ?? 0));
        if (from != default)
            AddPnlCompare(d, previous, from, to);
        _pnl.Children.Add(Soft(ProfitTerms.GrossHow + ".\n" + ProfitTerms.NetHow + "."));
        _pnl.Children.Add(Soft(Tr.T("Закупка товара прибыль не уменьшает, пока товар не продан: в прибыль идёт себестоимость проданных строк.",
            "Товар сатылмайынча сатып алуу пайданы азайтпайт: пайдага сатылган саптардын өздүк наркы кирет.",
            "Buying stock does not reduce profit until the goods are sold: profit uses the cost of the lines sold.",
            "Mal satılana kadar alım kârı azaltmaz: kâra satılan satırların maliyeti yansır.",
            "Tovar sotilmaguncha xarid foydani kamaytirmaydi: foydaga sotilgan qatorlar tannarxi kiradi.")));
        // 2026-10-31 (живой обход, К-2): выручка месяца в «Сводке», здесь и в ABC считается тремя разными отчётами сервера — честно подписываем разницу.
        // 2026-12-23 (аудит владельца №5, п. 4; факты сервера #0018a): ABC по категориям считает те же чеки, что «Прибыль и убытки»; «Сводка» — только оплаченные чеки,
        // поэтому разница с ней — продажи в долг и скидки на весь чек, и она бывает любой величины (раньше — «несколько сотен сомов»).
        _pnl.Children.Add(Soft(Tr.T("Выручка — из отчёта сервера «Прибыль и убытки». ABC по категориям считает те же чеки. «Сводка» берёт только оплаченные чеки: разница с ней — продажи в долг и скидки на весь чек, она может быть любой величины.",
            "Түшүм — сервердин «Пайда жана чыгым» отчётунан. Категориялар боюнча ABC ошол эле чектерди эсептейт. «Жыйынтык» төлөнгөн чектерди гана алат: аны менен айырма — насыяга сатуулар жана бүт чекке арзандатуулар, ал каалаган өлчөмдө болушу мүмкүн.",
            "Revenue comes from the server's “Profit and loss” report. ABC by category counts the same receipts. “Summary” takes paid receipts only: the difference is sales on credit and whole-receipt discounts, and it can be any size.",
            "Ciro, sunucunun «Kâr ve zarar» raporundan gelir. Kategoriye göre ABC aynı fişleri sayar. «Özet» yalnızca ödenmiş fişleri alır: fark veresiye satışlar ve fişin tamamına indirimlerdir, her büyüklükte olabilir.",
            "Tushum serverning «Foyda va zarar» hisobotidan. Kategoriyalar bo'yicha ABC xuddi shu cheklarni hisoblaydi. «Xulosa» faqat to'langan cheklarni oladi: farq — nasiyaga sotuvlar va butun chekka chegirmalar, u har qanday miqdorda bo'lishi mumkin.")));
    }

    /// <summary>2026-10-22 (статьи изъятия): под «Прибылью» — изъятия из кассы смен по статьям за период; инкассация —
    /// отдельной строкой с пометкой «не расход» и пояснением. Нет изъятий или сервер не ответил — блока нет.</summary>
    private void RenderArticles(IReadOnlyList<CashArticles.ArticleTotal>? rows, IReadOnlyList<CashArticles.ArticleTotal>? deposits = null)
    {
        if (rows is { Count: > 0 })
            RenderWithdrawals(rows);
        RenderDeposits(deposits, rows);
    }

    /// <summary>2026-11-26 («при внесении и изъятии на аналитике покажется только изъятие, а внесение исчезает»): под изъятиями — внесения в кассу по статьям
    /// (shift_drawer_inflow) и, когда есть и то и другое, «внесено минус изъято». Внесение — не выручка и не доход магазина: в прибыль не идёт, но владелец должен
    /// видеть обе половины денег ящика. Нет внесений или сервер не ответил — блока нет.</summary>
    private void RenderDeposits(IReadOnlyList<CashArticles.ArticleTotal>? deposits, IReadOnlyList<CashArticles.ArticleTotal>? withdrawals)
    {
        if (deposits is not { Count: > 0 })
            return;
        var som = " " + Tr.T("сом", "сом", "som", "som", "so'm");
        _pnl.Children.Add(Head(Tr.T("Внесения в кассу по статьям", "Кассага салынган акча беренелер боюнча", "Cash put into the till by category",
            "Kalemlere göre kasaya konan para", "Kassaga kiritilgan pul moddalar bo'yicha")));
        foreach (var r in deposits)
            _pnl.Children.Add(Row($"   {r.Title} ({r.Count})", "+ " + MoneyText.Amount(Dm(r.Amount)) + som, false));
        // 2026-12-24 (аудит владельца №9, п. 10): статьи журнала кассы (double) складываются в decimal, а не в double с приведением только при выводе
        var put = deposits.Sum(r => Dm(r.Amount));
        _pnl.Children.Add(Row(Tr.T("Внесено в кассу", "Кассага салынды", "Put into the till", "Kasaya konan", "Kassaga kiritildi"),
            "+ " + MoneyText.Amount(put) + som, true));
        if (withdrawals is { Count: > 0 })
        {
            var net = put - withdrawals.Sum(r => Dm(r.Amount));
            _pnl.Children.Add(Row(Tr.T("Внесено минус изъято", "Салынганы минус алынганы", "Put in minus taken out", "Konan eksi çıkan", "Kiritilgan minus olingan"),
                (net < 0 ? "− " : net > 0 ? "+ " : "") + MoneyText.Amount(Math.Abs(net)) + som, false));
        }
        _pnl.Children.Add(Soft(Tr.T("Внесение — не выручка и не доход магазина: в прибыль не входит, меняет только деньги в ящике.",
            "Кассага салуу — түшүм да, дүкөндүн кирешеси да эмес: пайдага кирбейт, кассадагы акчаны гана өзгөртөт.",
            "A deposit is not revenue or shop income: it does not enter profit, it only changes the cash in the till.",
            "Kasaya para koymak ciro ya da mağaza geliri değildir: kâra girmez, yalnızca kasadaki parayı değiştirir.",
            "Kassaga pul kiritish tushum ham, do'kon daromadi ham emas: foydaga kirmaydi, faqat kassadagi pulni o'zgartiradi.")));
    }

    /// <summary>2026-12-24 (аудит владельца №9, п. 10): сумма статьи журнала кассы (double) → деньги decimal по копейкам.</summary>
    internal static decimal Dm(double v) => Math.Round(NurMarketKassa.Services.OwnerJsonMoney.FromDouble(v), 2, MidpointRounding.AwayFromZero);

    private void RenderWithdrawals(IReadOnlyList<CashArticles.ArticleTotal> rows)
    {
        _pnl.Children.Add(Head(Tr.T("Изъятия из кассы по статьям", "Кассадан алынган акча беренелер боюнча", "Cash taken from the till by category",
            "Kalemlere göre kasadan çıkan para", "Kassadan olingan pul moddalar bo'yicha")));
        foreach (var r in rows)
        {
            var title = r.IsCollection
                ? r.Title + Tr.T(" — не расход", " — чыгым эмес", " — not an expense", " — gider değil", " — xarajat emas")
                : r.Title;
            _pnl.Children.Add(Row($"   {title} ({r.Count})", "− " + MoneyText.Som(Dm(r.Amount)), false));
        }
        var expense = rows.Where(r => !r.IsCollection).Sum(r => Dm(r.Amount)); // 2026-12-24 (аудит №9): decimal
        _pnl.Children.Add(Row(Tr.T("Изъято на расходы", "Чыгымдарга алынды", "Taken for expenses", "Giderler için alınan", "Xarajatlarga olindi"),
            "− " + MoneyText.Som(expense), true));
        if (rows.Any(r => r.IsCollection))
            _pnl.Children.Add(Soft(CashArticles.CollectionNote));
    }

    private void RenderCash(JsonElement? data)
    {
        _cash.Children.Clear();
        if (data is not { ValueKind: JsonValueKind.Object } d)
        {
            _cash.Children.Add(Soft(NotAvailable()));
            return;
        }

        if (d.TryGetProperty("inflow", out var inflow) && inflow.ValueKind == JsonValueKind.Object)
        {
            _cash.Children.Add(Head(Tr.T("Приход", "Кириш", "Inflow", "Giriş", "Kirim")));
            foreach (var (key, title) in new[]
                     {
                         ("sales_cash", Tr.T("Продажи наличными", "Накталай сатуу", "Cash sales", "Nakit satışlar", "Naqd sotuvlar")),
                         ("sales_card", Tr.T("Продажи безналом", "Накталайсыз сатуу", "Card / transfer sales", "Kart / havale satışları", "Naqdsiz sotuvlar")),
                         ("debt_repayments", Tr.T("Погашение долгов", "Карыздарды төлөө", "Debt repayments", "Borç ödemeleri", "Qarzlarni to'lash")),
                         ("other_income", Tr.T("Прочие приходы", "Башка кириштер", "Other income", "Diğer girişler", "Boshqa kirimlar")),
                     })
                _cash.Children.Add(Row("   " + title, Signed("+ ", inflow, key), false));
            _cash.Children.Add(Row(Tr.T("Итого приход", "Жалпы кириш", "Total inflow", "Toplam giriş", "Jami kirim"), Signed("+ ", inflow, "total"), false));
        }

        if (d.TryGetProperty("outflow", out var outflow) && outflow.ValueKind == JsonValueKind.Object)
        {
            _cash.Children.Add(Head(Tr.T("Расход", "Чыгым", "Outflow", "Çıkış", "Chiqim")));
            decimal moved = 0m; // 2026-12-23 (аудит владельца №7, п. 7): decimal
            var notes = new List<string>();
            foreach (var (key, title) in new[]
                     {
                         ("suppliers", Tr.T("Поставщикам", "Жеткирүүчүлөргө", "Suppliers", "Tedarikçiler", "Yetkazib beruvchilarga")),
                         ("salaries", Tr.T("Зарплата", "Эмгек акы", "Salaries", "Maaşlar", "Ish haqi")),
                         ("rent", Tr.T("Аренда", "Ижара", "Rent", "Kira", "Ijara")),
                         ("taxes", Tr.T("Налоги", "Салыктар", "Taxes", "Vergiler", "Soliqlar")),
                         ("returns", Tr.T("Возвраты покупателям", "Сатып алуучуларга кайтаруу", "Customer refunds", "Müşteri iadeleri", "Xaridorlarga qaytarish")),
                         ("other_expenses", Tr.T("Прочие расходы", "Башка чыгымдар", "Other expenses", "Diğer giderler", "Boshqa xarajatlar")),
                     })
            {
                // 2026-10-22 (зарплата: источник, статьи): зарплата / аренда / налоги — по названию статьи расхода, «Прочие» — остаток.
                var named = key is "salaries" or "rent" or "taxes";
                // 2026-12-23 (аудит владельца №3, п. 3/4): «Прочие расходы» не обрезаются до нуля — иначе сумма строк больше «Итого расход»; меньше нуля — показываем со знаком и пояснением.
                // Поля нет у сервера — «—», а не 0.
                if (!named && Num(outflow, key) is null)
                {
                    _cash.Children.Add(Row("   " + title, MoneyText.NotANumber, false));
                    continue;
                }
                var value = key == "other_expenses" ? (Num(outflow, key) ?? 0m) - moved
                    : named ? Named(outflow, key, ref moved, notes, title) : Num(outflow, key) ?? 0m;
                _cash.Children.Add(Row("   " + title, (value < -0.004m ? "+ " : "− ") + MoneyText.Som(Math.Abs(value)), false));
                if (key == "other_expenses" && value < -0.004m)
                    notes.Add(Tr.T("«Прочие расходы» меньше нуля: статьи по названию больше «прочих» сервера — строки всё равно сходятся с «Итого расход»",
                        "«Башка чыгымдар» нөлдөн аз: аталышы боюнча беренелер сервердин «башкаларынан» көп — саптар баары бир «Жалпы чыгым» менен дал келет",
                        "“Other expenses” is below zero: named categories exceed the server's “other” — the lines still add up to “Total outflow”",
                        "«Diğer giderler» sıfırın altında: adına göre kalemler sunucunun «diğer»inden fazla — satırlar yine «Toplam çıkış» ile tutar",
                        "«Boshqa xarajatlar» noldan kichik: nom bo'yicha moddalar serverning «boshqa»sidan ko'p — qatorlar baribir «Jami chiqim» bilan mos"));
            }
            if (notes.Count > 0)
                _cash.Children.Add(NamedNote(notes));
            _cash.Children.Add(Row(Tr.T("Итого расход", "Жалпы чыгым", "Total outflow", "Toplam çıkış", "Jami chiqim"), Signed("− ", outflow, "total"), false));
        }

        _cash.Children.Add(Row(Tr.T("Чистое движение денег", "Акчанын таза кыймылы", "Net cash flow", "Net nakit akışı", "Sof pul harakati"), Money(d, "net"), true,
            result: Num(d, "net") ?? 0));
        // 2026-10-20, аудит программы владельца: «Продажи наличными / безналом» здесь ≠ «Доход по способам» ниже — без пояснения
        // путало. Это два разных отчёта сервера (cashflow — деньги по оплатам, finance — выручка по способу оплаты чека); цифры не меняем.
        _cash.Children.Add(Soft(Tr.T(
            "Наличные и безнал здесь и в «Доходе по способам» считаются по-разному: «Движение денег» — деньги, которые пришли по оплатам (возвраты покупателям — отдельной строкой в расходе, погашения долгов — в приходе); «Доход по способам» — выручка продаж по способу оплаты чека. Поэтому суммы могут не совпадать.",
            "Накталай жана накталайсыз бул жерде жана «Төлөм түрлөрү боюнча кирешеде» ар башкача эсептелет: «Акчанын кыймылы» — төлөмдөр боюнча келген акча (сатып алуучуларга кайтаруу — чыгымда өзүнчө сап, карыз төлөө — кириште); «Төлөм түрлөрү боюнча киреше» — чектин төлөм түрү боюнча сатуу түшүмү. Ошондуктан суммалар дал келбеши мүмкүн.",
            "Cash and non-cash here and in “Income by payment method” are counted differently: “Cash flow” is money received from payments (customer refunds are a separate outflow line, debt repayments are in inflow); “Income by method” is sales revenue by the receipt's payment method. So the amounts may differ.",
            "Nakit ve nakitsiz burada ve «Ödeme yöntemine göre gelir»de farklı hesaplanır: «Nakit akışı» — ödemelerle gelen para (müşteri iadeleri giderde ayrı satır, borç ödemeleri girişte); «Yönteme göre gelir» — fişin ödeme yöntemine göre satış cirosu. Bu yüzden tutarlar tutmayabilir.",
            "Naqd va naqdsiz bu yerda va «To'lov usullari bo'yicha daromad»da turlicha hisoblanadi: «Pul harakati» — to'lovlar bo'yicha kelgan pul (xaridorlarga qaytarish — chiqimda alohida qator, qarz to'lovlari — kirimda); «Usullar bo'yicha daromad» — chekning to'lov usuli bo'yicha sotuv tushumi. Shuning uchun summalar mos kelmasligi mumkin.")));
    }

    /// <summary>Доход от продаж по способам оплаты и оплаты долгов (analytics/finance/) — под «Движением денег».</summary>
    private void RenderFinance(JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } d || Num(d, "income_total") is null)
            return;
        static string Method(string key) => key == "offset"
            ? Tr.T("Взаимозачёт", "Өз ара эсептешүү", "Offset", "Mahsup", "O'zaro hisob")
            : ReceiptHistoryService.PaymentLabel(key);

        _cash.Children.Add(Head(Tr.T("Доход от продаж по способам оплаты", "Сатуудан киреше төлөм түрлөрү боюнча", "Sales income by payment method",
            "Ödeme yöntemine göre satış geliri", "To'lov usullari bo'yicha sotuvdan daromad")));
        if (d.TryGetProperty("income_by_method", out var byMethod) && byMethod.ValueKind == JsonValueKind.Object)
            foreach (var m in byMethod.EnumerateObject().OrderByDescending(x => Num(byMethod, x.Name) ?? 0))
                _cash.Children.Add(Row("   " + Method(m.Name), Money(byMethod, m.Name), false));
        var count = (long)Math.Round(Num(d, "sales_count") ?? 0);
        _cash.Children.Add(Row(Tr.T($"Доход от продаж ({count} продаж)", $"Сатуудан киреше ({count} сатуу)", $"Sales income ({count} sales)", $"Satış geliri ({count} satış)", $"Sotuvdan daromad ({count} ta sotuv)"),
            Money(d, "income_total"), true));
        if (d.TryGetProperty("debt_repayments", out var debt) && debt.ValueKind == JsonValueKind.Object && Num(debt, "total") is > 0.004m)
        {
            _cash.Children.Add(Row(Tr.T("Оплаты долгов (приход денег, не выручка)", "Карыз төлөмдөрү (акча кириши, түшүм эмес)", "Debt repayments (cash in, not revenue)",
                "Borç ödemeleri (nakit girişi, ciro değil)", "Qarz to'lovlari (pul kirimi, tushum emas)"), Signed("+ ", debt, "total"), false));
            if (debt.TryGetProperty("by_method", out var debtBy) && debtBy.ValueKind == JsonValueKind.Object)
                foreach (var m in debtBy.EnumerateObject())
                    _cash.Children.Add(Row("   " + Method(m.Name), Money(debtBy, m.Name), false));
        }
        _cash.Children.Add(Soft(Tr.T("Одна продажа — один доход: смешанная оплата делится по способам, а не считается дважды.",
            "Бир сатуу — бир киреше: аралаш төлөм түрлөргө бөлүнөт, эки жолу эсептелбейт.",
            "One sale is one income: a mixed payment is split by method, not counted twice.",
            "Bir satış bir gelirdir: karışık ödeme yöntemlere bölünür, iki kez sayılmaz.",
            "Bitta sotuv — bitta daromad: aralash to'lov usullarga bo'linadi, ikki marta hisoblanmaydi.")));
    }

    /// <summary>2026-10-27, аудит владельца В-3: «Продажи и финансы» берут способы оплаты из отчёта «Продажи» (analytics/market), а этот раздел —
    /// из отчёта «Финансы» (analytics/finance): два отчёта сервера, и смешанную оплату они делят по-разному (за месяц: наличные 1 873 352,44 против
    /// 1 872 963,98, безнал 159 884,04 против 156 296,50, смешанная 85 против 3 291). Подгонять цифры нельзя — под «Доходом по способам»
    /// показываем обе раскладки рядом и разницу с пометкой, чья она (передано серверу — «ТЗ Умару», п. «способы оплаты»).</summary>
    private void RenderPaymentCompare(JsonElement? finance, ServerSalesSummary? sales)
    {
        if (finance is not { ValueKind: JsonValueKind.Object } d || Num(d, "income_total") is not { } incomeTotal
            || sales?.Revenue is not { } salesRevenue
            || !d.TryGetProperty("income_by_method", out var byMethod) || byMethod.ValueKind != JsonValueKind.Object)
            return;
        decimal cash = 0m, mixed = 0m, other = 0m; // 2026-12-23 (аудит владельца №7, п. 7): decimal
        foreach (var m in byMethod.EnumerateObject())
        {
            var v = Num(byMethod, m.Name) ?? 0m;
            var key = m.Name.ToLowerInvariant();
            if (NurMarketKassa.Core.Application.PaymentMethodCode.IsCash(key)) // 2026-12-22: по коду способа
                cash += v;
            else if (key is "mixed" or "split")
                mixed += v;
            else
                other += v;
        }
        var (sCash, sMixed, sDebt, sNonCash) = sales.Split();
        var diffCash = cash - sCash;
        var diffOther = other - sNonCash; // 2026-10-31: sNonCash больше не вычитает долг второй раз (см. ServerSalesSummary.Split)
        var diffMixed = mixed - sMixed;
        var diffTotal = incomeTotal - salesRevenue;
        if (Math.Abs(diffCash) < 0.5m && Math.Abs(diffOther) < 0.5m && Math.Abs(diffMixed) < 0.5m && Math.Abs(diffTotal) < 0.5m)
            return;
        static string Som(decimal v) => MoneyText.Som(v);
        _cash.Children.Add(Head(Tr.T("Сверка с вкладкой «Продажи»", "«Сатуулар» кошумча барагы менен салыштыруу", "Check against the Sales tab",
            "«Satışlar» sekmesiyle karşılaştırma", "«Sotuvlar» bo'limi bilan solishtirish")));
        _cash.Children.Add(Row("   " + Tr.T("Наличные: здесь / в «Продажах»", "Накталай: бул жерде / «Сатууларда»", "Cash: here / in Sales", "Nakit: burada / «Satışlar»da", "Naqd: bu yerda / «Sotuvlar»da"),
            Som(cash) + " / " + Som(sCash), false, stacked: true));
        _cash.Children.Add(Row("   " + Tr.T("Безнал и прочее: здесь / в «Продажах»", "Накталайсыз: бул жерде / «Сатууларда»", "Cashless and other: here / in Sales",
            "Nakitsiz ve diğer: burada / «Satışlar»da", "Naqdsiz va boshqa: bu yerda / «Sotuvlar»da"), Som(other) + " / " + Som(sNonCash), false, stacked: true));
        _cash.Children.Add(Row("   " + Tr.T("Смешанная: здесь / в «Продажах»", "Аралаш: бул жерде / «Сатууларда»", "Mixed: here / in Sales", "Karışık: burada / «Satışlar»da", "Aralash: bu yerda / «Sotuvlar»da"),
            Som(mixed) + " / " + Som(sMixed), false, stacked: true));
        _cash.Children.Add(Row(Tr.T("Итого: здесь / в «Продажах»", "Жалпы: бул жерде / «Сатууларда»", "Total: here / in Sales", "Toplam: burada / «Satışlar»da", "Jami: bu yerda / «Sotuvlar»da"),
            Som(incomeTotal) + " / " + Som(salesRevenue), true, stacked: true, check: CheckState.Warn));
        _cash.Children.Add(Soft(Tr.T(
            "Это два разных отчёта сервера NurCRM: оба считают выручку, но смешанную оплату (часть наличными, часть безналом) раскладывают по-своему. Мы цифры не подгоняем — разница передана разработчикам сервера.",
            "Бул NurCRM серверинин эки башка отчёту: экөө тең түшүмдү эсептейт, бирок аралаш төлөмдү (бир бөлүгү накталай, бир бөлүгү накталайсыз) ар кандай бөлөт. Сандарды ылайыктабайбыз — айырма сервер иштеп чыгуучуларына жөнөтүлдү.",
            "These are two different NurCRM server reports: both count revenue, but they split a mixed payment (part cash, part cashless) differently. We do not adjust the figures — the difference has been passed to the server developers.",
            "Bunlar NurCRM sunucusunun iki farklı raporudur: ikisi de ciroyu hesaplar ama karışık ödemeyi (bir kısmı nakit, bir kısmı nakitsiz) farklı böler. Rakamları uydurmuyoruz — fark sunucu geliştiricilerine iletildi.",
            "Bular NurCRM serverining ikki xil hisoboti: ikkalasi ham tushumni hisoblaydi, lekin aralash to'lovni (bir qismi naqd, bir qismi naqdsiz) turlicha taqsimlaydi. Raqamlarni moslashtirmaymiz — farq server ishlab chiquvchilariga yuborildi.")));
    }

    private void RenderChecks(JsonElement? data)
    {
        _checks.Children.Clear();
        if (data is not { ValueKind: JsonValueKind.Object } d || !d.TryGetProperty("checks", out var checks) || checks.ValueKind != JsonValueKind.Array)
        {
            _checks.Children.Add(Soft(NotAvailable()));
            return;
        }

        // 2026-10-20, аудит программы владельца: сервер отдавал ok=false при разнице 0,00 — «⚠ разница 0,00» и «Есть
        // расхождения» пугали зря. Разница меньше копейки и без чеков-примеров — совпадение (цифры сервера не меняем).
        // 2026-12-23 (аудит владельца №5): ok=false БЕЗ поля diff — не «совпадение» (раньше diff ?? 0 давал «сходится»)
        // 2026-12-23 (аудит владельца №6, п. 8): правило вынесено в OwnerReportRules.ReconcileCheckOk (с тестом)
        static bool CheckOk(JsonElement c) => OwnerReportRules.ReconcileCheckOk(c);
        // 2026-12-23 (аудит владельца №7, п. 6): заголовок — только по тому же правилу, что и строки (all_ok:true сервера при несошедшейся по правилу проверке
        // давал «Все отчёты сходятся» над списком расхождений)
        // 2026-12-23 (аудит владельца №8, удобство п. 3): пустой список проверок — «Проверок нет», а не «Все отчёты сходятся» (All() на пустом — true)
        if (checks.GetArrayLength() == 0)
        {
            _checks.Children.Add(Row(Tr.T("Проверок нет", "Текшерүү жок", "No checks", "Kontrol yok", "Tekshiruvlar yo'q"), "", false));
            _checks.Children.Add(Soft(Tr.T("Сервер не прислал ни одной проверки за этот период — сравнивать нечего.",
                "Сервер бул мезгил үчүн бир да текшерүү жиберген жок — салыштыра турган эч нерсе жок.",
                "The server sent no checks for this period — nothing to compare.",
                "Sunucu bu dönem için hiç kontrol göndermedi — karşılaştırılacak bir şey yok.",
                "Server bu davr uchun birorta tekshiruv yubormadi — solishtiradigan narsa yo'q.")));
            return;
        }
        var allOk = checks.EnumerateArray().All(CheckOk);
        // 2026-11-19 (оценка владельца 19.11, «Сверка отчётов» — плотная колонка): итог одной плашкой с коротким пояснением и одной кнопкой «Показать подробности»;
        // расходящиеся проверки — сразу (название и разница), сходящиеся — свёрнутой группой «Сходятся (N)», чеки-примеры и памятка — по кнопке.
        var bad = checks.EnumerateArray().Where(c => !CheckOk(c)).ToList();
        var good = checks.EnumerateArray().Where(CheckOk).ToList();
        _checks.Children.Add(Row(allOk
                ? Tr.T("Все отчёты сходятся", "Бардык отчёттор дал келет", "All reports match", "Tüm raporlar tutuyor", "Barcha hisobotlar mos") // 2026-12-23 (аудит владельца №4, дизайн): без эмодзи — состояние показывает цвет строки (CheckState)
                : Tr.T("Есть расхождения", "Айырмачылыктар бар", "There are mismatches", "Uyuşmazlıklar var", "Farqlar bor"),
            "", !allOk, check: allOk ? CheckState.Ok : CheckState.Warn));
        var n1 = bad.Count;
        var n2 = bad.Count + good.Count;
        _checks.Children.Add(Soft(allOk
            ? Tr.T($"Проверок: {n2}, расхождений нет.", $"Текшерүү: {n2}, айырмачылык жок.", $"Checks: {n2}, no mismatches.", $"Kontrol: {n2}, uyuşmazlık yok.", $"Tekshiruvlar: {n2}, farq yo'q.")
            : Tr.T($"Не сошлись {n1} из {n2} проверок: сервер насчитал разные суммы. Это не ошибка кассы — номера чеков пригодятся поддержке NurCRM.",
                $"{n2} текшерүүнүн {n1} дал келген жок: сервер ар кандай сумма эсептеди. Бул кассанын катасы эмес — чектердин номерлери NurCRM колдоосуна керек.",
                $"{n1} of {n2} checks do not match: the server counted different totals. This is not a till error — the receipt numbers will help NurCRM support.",
                $"{n2} kontrolden {n1} tutmuyor: sunucu farklı toplamlar hesapladı. Bu kasa hatası değil — fiş numaraları NurCRM desteğine yardımcı olur.",
                $"{n2} tekshiruvdan {n1} tasi mos kelmadi: server turli summalarni hisobladi. Bu kassa xatosi emas — chek raqamlari NurCRM yordamiga kerak bo'ladi.")));

        var details = new StackPanel { IsVisible = false, Spacing = 0 };
        var showMore = UiKit.Ghost(this, ShowDetailsText);
        showMore.HorizontalAlignment = HorizontalAlignment.Left;
        showMore.Click += (_, _) =>
        {
            details.IsVisible = !details.IsVisible;
            showMore.Content = details.IsVisible ? HideDetailsText : ShowDetailsText;
        };

        foreach (var c in bad)
        {
            var name = LocalizeCheckName(c.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "");
            // 2026-12-23 (аудит владельца №7, п. 6): поля diff нет — «разница неизвестна», а не «разница 0,00» под предупреждением
            _checks.Children.Add(Row(name, "⚠ " + OwnerReportRules.ReconcileDiffText(c), false, stacked: true, check: CheckState.Warn));
            if (c.TryGetProperty("examples", out var ex) && ex.ValueKind == JsonValueKind.Array && ex.GetArrayLength() > 0)
            {
                // 2026-12-05: вместо служебных кодов (и их обрезков) — номер чека или дата с суммой, у товара — название; полный список — по «Показать подробности».
                // Сами коды пишем в журнал — по ним расхождение найдёт поддержка NurCRM.
                var ids = ex.EnumerateArray().Take(8).Select(x => x.ToString()).ToList();
                PosLogger.Log($"Сверка отчётов: «{name}» — примеры: {string.Join(", ", ids)}.", "API");
                var line = Soft("");
                var full = Soft("");
                full.Margin = new Thickness(12, 2, 0, 0);
                _checks.Children.Add(line);
                details.Children.Add(full);
                _ = ShowExamplesAsync(name, ids, line, full);
            }
        }

        if (good.Count > 0)
        {
            var okList = new StackPanel { IsVisible = false };
            foreach (var c in good)
                okList.Children.Add(Row(LocalizeCheckName(c.TryGetProperty("name", out var n) ? n.GetString() ?? "" : ""), "✓", false, check: CheckState.Ok)); // 2026-12-23 (аудит владельца №4, дизайн): знак, а не эмодзи
            var groupTitle = Tr.T($"Сходятся ({good.Count})", $"Дал келет ({good.Count})", $"Match ({good.Count})", $"Tutanlar ({good.Count})", $"Mos keladi ({good.Count})");
            var okToggle = UiKit.Ghost(this, "▸ " + groupTitle);
            okToggle.HorizontalAlignment = HorizontalAlignment.Left;
            okToggle.Click += (_, _) =>
            {
                okList.IsVisible = !okList.IsVisible;
                okToggle.Content = (okList.IsVisible ? "▾ " : "▸ ") + groupTitle;
            };
            _checks.Children.Add(okToggle);
            _checks.Children.Add(okList);
        }

        details.Children.Add(Soft(Tr.T("Сверку считает сервер NurCRM. Расхождение — повод написать в поддержку NurCRM с номерами чеков.",
            "Салыштырууну NurCRM сервери эсептейт. Айырмачылык болсо — чектердин номерлери менен NurCRM колдоосуна жазыңыз.",
            "The NurCRM server runs the reconciliation. A mismatch is a reason to contact NurCRM support with the receipt numbers.",
            "Mutabakatı NurCRM sunucusu hesaplar. Uyuşmazlık varsa fiş numaralarıyla NurCRM desteğine yazın.",
            "Solishtirishni NurCRM serveri hisoblaydi. Farq bo'lsa — chek raqamlari bilan NurCRM yordamiga yozing.")));
        _checks.Children.Add(showMore);
        _checks.Children.Add(details);
    }

    private static string ShowDetailsText => Tr.T("Показать подробности", "Толугураак көрсөтүү", "Show details", "Ayrıntıları göster", "Batafsil ko'rsatish");
    private static string HideDetailsText => Tr.T("Скрыть подробности", "Жашыруу", "Hide details", "Ayrıntıları gizle", "Yashirish");

    /// <summary>2026-12-05: примеры расхождения — сначала «без номера», потом по мере ответов сервера номера, даты с суммами и названия товаров.</summary>
    private static async Task ShowExamplesAsync(string checkName, IReadOnlyList<string> ids, TextBlock line, TextBlock full)
    {
        var labels = ids.Select(id => StaffNames.IsServiceId(id) ? ReadableNames.NoNumber() : "№" + id).ToArray();
        void Show()
        {
            line.Text = Tr.T("Чеки: ", "Чектер: ", "Receipts: ", "Fişler: ", "Cheklar: ")
                + string.Join(", ", labels.Take(3)) + (labels.Length > 3 ? $" +{labels.Length - 3}" : "");
            full.Text = checkName + ": " + string.Join(", ", labels);
        }

        Show();
        for (var i = 0; i < ids.Count; i++)
        {
            if (!StaffNames.IsServiceId(ids[i]))
                continue;
            labels[i] = await ExampleLabelAsync(ids[i]).ConfigureAwait(true);
            Show();
        }
    }

    private static async Task<string> ExampleLabelAsync(string id)
    {
        try
        {
            if (StaffNames.Clean(CatalogCacheService.FindProductById(id)?.Title) is { } product)
                return product;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var sale = await SaleDetailCache.GetAsync(id, cts.Token).ConfigureAwait(true);
            if (sale.ValueKind == JsonValueKind.Object)
            {
                if (ClientDocEditorWindow.ReceiptNumber(sale) is { } number)
                    return "№" + number.TrimStart('№');
                DateTime? at = sale.TryGetProperty("created_at", out var c) && c.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(c.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var when) ? when.LocalDateTime : null;
                return ReadableNames.NoNumber(at, Num(sale, "total"));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Сверка отчётов: пример не прочитан ({ex.Message}).", "API");
        }
        return ReadableNames.NoNumber();
    }

    /// <summary>2026-11-05 (Н-10, приёмка 1.17.75): названия проверок сервер присылает только по-русски — известные переводим на язык программы, незнакомые показываем как есть.</summary>
    // 2026-12-26 (живая проверка: «Возвраты: документы = позиции» — непонятно владельцу): известные проверки сервера — простыми словами на всех языках.
    private static string LocalizeCheckName(string name) => name.Trim() switch
    {
        "Продажи = аналитика продаж" => Tr.T("Продажи совпадают с «Аналитикой»", "Сатуулар «Аналитика» менен дал келет", "Sales match “Analytics”", "Satışlar «Analitik» ile aynı", "Sotuvlar «Analitika» bilan mos"),
        "Выручка = оплаты по способам + непогашенный долг" => Tr.T("Выручка = оплаты наличными, безналом и в долг", "Түшүм = накталай, накталайсыз жана карызга төлөмдөр",
            "Revenue = cash, cashless and on-credit payments", "Ciro = nakit, nakitsiz ve veresiye ödemeler", "Tushum = naqd, naqdsiz va qarzga to'lovlar"),
        "Возвраты: документы = позиции" => Tr.T("Сумма возвратов по чекам совпадает с суммой по товарам", "Чектер боюнча кайтаруулардын суммасы товарлар боюнча суммага дал келет",
            "The returns total by receipts matches the total by products", "Fişlere göre iade toplamı ürünlere göre toplamla aynı", "Cheklar bo'yicha qaytarishlar summasi tovarlar bo'yicha summaga mos"),
        "Остаток = начальный + движения" => Tr.T("Остатки товаров сходятся с приходами и продажами", "Товар калдыктары кирүүлөр жана сатуулар менен дал келет",
            "Stock levels match deliveries and sales", "Stok, girişler ve satışlarla tutuyor", "Tovar qoldiqlari kirim va sotuvlar bilan mos"),
        "Продажи товара = сумма строк" => Tr.T("Продажи по товарам совпадают с суммой чеков", "Товарлар боюнча сатуулар чектердин суммасына дал келет",
            "Sales by product match the receipts total", "Ürüne göre satışlar fiş toplamıyla aynı", "Tovarlar bo'yicha sotuvlar cheklar summasiga mos"),
        "Финансовый доход = уникальные платежи" => Tr.T("Прочие приходы денег посчитаны без повторов", "Акчанын башка кирешелери кайталанбай эсептелди",
            "Other money income is counted without duplicates", "Diğer para girişleri tekrarsız sayıldı", "Boshqa pul kirimlari takrorlarsiz hisoblandi"),
        "Финансовый расход = уникальные выплаты" => Tr.T("Прочие расходы денег посчитаны без повторов", "Акчанын башка чыгымдары кайталанбай эсептелди",
            "Other money expenses are counted without duplicates", "Diğer para çıkışları tekrarsız sayıldı", "Boshqa pul xarajatlari takrorlarsiz hisoblandi"),
        _ => name,
    };

    private static string NotAvailable() => Tr.T("Сервер не ответил или ещё не поддерживает этот отчёт.", "Сервер жооп берген жок же бул отчётту азырынча колдобойт.",
        "The server did not respond or does not support this report yet.", "Sunucu yanıt vermedi veya bu raporu henüz desteklemiyor.",
        "Server javob bermadi yoki bu hisobotni hali qo'llab-quvvatlamaydi.");

    // 2026-12-23 (аудит владельца №7, п. 7): деньги сверки — decimal из текста числа (было double: копеечные расхождения при сложении и сравнении)
    // 2026-12-24 (аудит владельца №11, п. 7): общий разборщик денег OwnerJsonMoney (то же правило: точка, без запятой и разделителя тысяч) вместо своей копии
    private static decimal? Num(JsonElement e, string name) => OwnerJsonMoney.NumOrNull(e, name);

    // 2026-12-23 (аудит владельца №3, п. 4): поля нет в ответе сервера (нет права на закупку, старый сервер) — «—», а не «0,00 сом»:
    // иначе без cogs владелец видел «− 0,00» и прибыль, равную выручке. Формат — общий MoneyText (как «Сводка»), а не ru-RU.
    private static string Money(JsonElement e, string name) =>
        Num(e, name) is { } v ? MoneyText.Som(v) : MoneyText.NotANumber;

    /// <summary>2026-12-23: сумма со знаком «− » / «+ »; поля нет — «—» без знака.</summary>
    /// 2026-12-23 (аудит владельца №8, дизайн п. 2): отрицательная сумма — без двойного минуса «− −123»: знак переворачивается (OwnerReportRules.SignedMoney).
    private static string Signed(string sign, JsonElement e, string name) => OwnerReportRules.SignedMoney(sign, Num(e, name));

    private Border Card(string header, Control body, int column)
    {
        var head = new ThemedText("NurFontSubtitle") { Text = header, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 0, 0, 8) };
        Use(head, TextBlock.ForegroundProperty, "BrushText");
        DockPanel.SetDock(head, Dock.Top);
        var scroll = new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            // 2026-10-19, этап О10: суммы не упираются в полосу прокрутки (было 10).
            Padding = new Thickness(0, 0, 16, 0),
        };
        var card = new Border
        {
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 16),
            Child = new DockPanel { LastChildFill = true, Children = { head, scroll } },
        };
        Use(card, Border.BackgroundProperty, "BrushPanel");
        Use(card, Border.BorderBrushProperty, "BrushBorder");
        Use(card, Border.CornerRadiusProperty, "SettingsCardRadius");
        Grid.SetColumn(card, column);
        return card;
    }

    private TextBlock Head(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 10, 0, 2) };
        Use(t, TextBlock.ForegroundProperty, "BrushTextSoft");
        return t;
    }

    private enum CheckState { None, Ok, Warn }

    /// <summary>Строка отчёта. 2026-10-18, этап О3 (макет ProfitCash): обычная строка — линия снизу без заливки, итог
    /// (<paramref name="highlight"/>) — жирным; <paramref name="result"/> — итог раздела плашкой (минус — красная: убыток);
    /// <paramref name="check"/> — строка сверки на мягкой подложке, расхождение — цветом предупреждения.</summary>
    private Border Row(string left, string right, bool highlight, bool stacked = false, decimal? result = null, CheckState check = CheckState.None)
    {
        var loss = result is < -0.004m;
        // Итог — подпись над суммой: в узкой колонке (экран 1024) крупная сумма рядом рвала «Операционная» по буквам.
        stacked |= result is not null;
        // Вложенная статья («   Зарплата») — отступом, а не пробелами: пробелы при переносе уводили слово на вторую строку.
        var indent = left.StartsWith("   ", StringComparison.Ordinal);
        if (indent)
            left = left.TrimStart();
        var a = new TextBlock { Margin = new Thickness(indent ? 12 : 0, 0, 0, 0), Text = left, FontSize = result is null ? 13.5 : 14.5, FontWeight = highlight ? FontWeight.Bold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap };
        Use(a, TextBlock.ForegroundProperty, "BrushText");
        var b = new TextBlock
        {
            Text = right, FontSize = result is null ? 13.5 : 18, FontWeight = result is null ? FontWeight.SemiBold : FontWeight.Bold,
            TextWrapping = stacked ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center,
        };
        b.FontFeatures = TabularNumbers;
        Use(b, TextBlock.ForegroundProperty, loss ? "BrushDanger" : check == CheckState.Warn ? "BrushWarning" : "BrushText");
        Control content;
        if (stacked)
        {
            content = new StackPanel { Spacing = 2, Children = { a, b } };
        }
        else
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
            Grid.SetColumn(b, 1);
            b.Margin = new Thickness(12, 0, 0, 0);
            grid.Children.Add(a);
            grid.Children.Add(b);
            // 2026-10-27, аудит владельца С-4 (1024×600): сумма (Auto, без переноса) съедала всю ширину узкой колонки, и подпись
            // получала несколько точек — «Валова / я прибыл / ь». Подписи оставляем не уже ~120 точек: не помещается рядом — сумма уходит под подпись.
            // Ширину суммы оцениваем по длине текста (0,62 em на знак с цифрами) — замер самого блока здесь вызвал бы повторную раскладку.
            var stackedNow = false;
            void Relayout(double width)
            {
                var amount = (b.Text?.Length ?? 0) * b.FontSize * 0.62 + 12;
                var stack = width > 0 && width - amount < 120;
                if (stack == stackedNow)
                    return;
                stackedNow = stack;
                Grid.SetRow(b, stack ? 1 : 0);
                Grid.SetColumn(b, stack ? 0 : 1);
                Grid.SetColumnSpan(b, stack ? 2 : 1);
                b.Margin = stack ? new Thickness(0, 2, 0, 0) : new Thickness(12, 0, 0, 0);
                b.HorizontalAlignment = stack ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            }
            grid.SizeChanged += (_, e) => Relayout(e.NewSize.Width);
            content = grid;
        }

        var row = new Border { Child = content };
        if (result is not null)
        {
            // Итог раздела — плашкой: минус — убыток (мягкий красный), иначе — нейтральная.
            row.Padding = new Thickness(14, 10);
            row.Margin = new Thickness(0, 6, 0, 2);
            Use(row, Border.CornerRadiusProperty, "SettingsCardRadius");
            Use(row, Border.BackgroundProperty, loss ? "BrushDangerSoft" : "BrushSurfaceSubtle");
            row.BorderThickness = new Thickness(1);
            Use(row, Border.BorderBrushProperty, loss ? "BrushDangerSoft" : "BrushBorder");
        }
        else if (check != CheckState.None)
        {
            row.Padding = new Thickness(12, 8);
            Use(row, Border.CornerRadiusProperty, "SettingsButtonRadius");
            Use(row, Border.BackgroundProperty, check == CheckState.Warn ? "BrushWarningSoft" : "BrushSurfaceSubtle");
        }
        else
        {
            // Обычная строка — линия снизу, как таблица.
            row.Padding = new Thickness(0, 7);
            row.BorderThickness = new Thickness(0, 0, 0, 1);
            Use(row, Border.BorderBrushProperty, "BrushBorder");
        }
        return row;
    }

    private static readonly FontFeatureCollection TabularNumbers = new() { new FontFeature { Tag = "tnum", Value = 1 } };

    private TextBlock Soft(string text)
    {
        var t = new ThemedText("NurFontCaption") { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        Use(t, TextBlock.ForegroundProperty, "BrushTextSoft");
        return t;
    }

    private void Use(AvaloniaObject target, AvaloniaProperty property, string key) =>
        target.Bind(property, (target is Control own ? own : this).GetResourceObservable(key));
}
