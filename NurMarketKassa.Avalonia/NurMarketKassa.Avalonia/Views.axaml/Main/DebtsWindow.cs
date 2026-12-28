using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Core.Application;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using ReturnSaleLauncher = NurMarketKassa.AvaloniaHost.Services.ReturnSaleLauncher; // 2026-11-10

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-10-05, владелец: «аналитика по долгам! при нажатии на неё должен подробно показывать долги». Раздел программы
/// владельца «Долги клиентов»: сколько должны магазину (сумма, клиенты, чеки, самый старый долг), разбивка по давности,
/// по каждому клиенту — сумма, с какого числа, телефон и напоминание в WhatsApp; по нажатию — все его чеки в долг (дата,
/// номер, товар, сумма чека, внесено, остаток, кассир). Данные — продажи со статусом debt с сервера NurCRM
/// (ISalesApiService.PosDebtSalesAsync), телефоны — из списка клиентов. Окно собрано в коде, как «Продажи в убыток».</summary>
public sealed class DebtsWindow : Window, IOwnerSectionExcel
{
    private DebtsView? _view;

    /// <summary>2026-11-02 (В-07): Excel раздела «Долги клиентов».</summary>
    public SectionTable? BuildExportTable() => _view?.BuildExportTable();

    public DebtsWindow()
    {
        Title = DebtsView.TitleText;
        Width = 1100;
        Height = 800;
        Bind(BackgroundProperty, this.GetResourceObservable("BrushWindowBackdrop"));
        // 2026-10-18, этап О4 (аудит «Долги»): окно открывается только разделом программы владельца — название уже в полосе
        // над разделом, второго крупного заголовка нет; поля — как у остальных разделов.
        var view = new DebtsView(showTitle: false, OwnerSectionLayout.Margin);
        Content = view;
        _view = view;
        Closed += (_, _) => view.StopLoading(); // 2026-10-31: окно закрыто — загрузка и уточнение сумм прекращаются
    }
}

/// <summary>2026-10-05, владелец: «где в сводке и аналитике долги??» — содержимое «Долгов клиентов» отдельным блоком:
/// то же самое и в разделе «Долги клиентов», и вкладкой «Долги» в «Аналитике». Данные загружаются, когда блок впервые
/// показан на экране. Карточка «Долги клиентов» в «Сводке» берёт итоги из <see cref="LoadDebtorsAsync"/>.</summary>
public sealed class DebtsView : UserControl
{
    public static string TitleText => T("Долги клиентов", "Кардарлардын карыздары", "Customer debts", "Müşteri borçları", "Mijozlar qarzlari");

    // 2026-12-24 (аудит владельца №9, п. 6): размеры шрифта «Долгов» — ресурсы темы (NurFont*), а не числа: сенсорная и крупная тема масштабируют их вместе с программой
    private readonly TextBlock _summary = Font(new SummaryText { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, "NurFontLine");

    /// <summary>2026-10-19, вторая живая проверка: TextBlock с Inlines отдаёт в UIA пустое имя (его peer берёт Text, а не
    /// AutomationProperties.Name). Этот — то же оформление (StyleKey TextBlock), имя для UIA — из AutomationProperties.Name.</summary>
    private sealed class SummaryText : TextBlock
    {
        protected override Type StyleKeyOverride => typeof(TextBlock);

        protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        private sealed class Peer : Avalonia.Automation.Peers.ControlAutomationPeer
        {
            public Peer(Control owner) : base(owner) { }

            protected override Avalonia.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() =>
                Avalonia.Automation.Peers.AutomationControlType.Text;

            protected override string GetClassNameCore() => "TextBlock";

            protected override string? GetNameCore() => Avalonia.Automation.AutomationProperties.GetName(Owner);
        }
    }
    private readonly StackPanel _aging = new() { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 8, 0, 12) };
    private readonly StackPanel _list = new() { Spacing = 10 };
    /// <summary>2026-10-31 (стресс-тест 1.17.68, В-4): карточки должников — в виртуализированном списке: рисуются только видимые
    /// (раньше 300 карточек строились и измерялись разом — пауза интерфейса 2–4 с). Загрузка / пусто / ошибка — по-прежнему в _list.</summary>
    private readonly ItemsControl _items = new()
    {
        ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
    };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly TextBox _search;
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private List<Debtor> _debtors = new();
    private string _sort = "amount";
    private int _loadGen;
    private bool _loadStarted;
    private readonly CancellationTokenSource _life = new();
    private Avalonia.Threading.DispatcherTimer _searchDebounce = null!;

    /// <summary>2026-10-31 (стресс-тест 1.17.68, В-4): окно закрыто — текущая загрузка и постепенное уточнение сумм останавливаются
    /// (раньше они шли до конца по закрытому окну: сотни запросов впустую).</summary>
    internal void StopLoading()
    {
        _loadGen++;
        _searchDebounce?.Stop();
        try
        {
            _life.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <param name="Checking">2026-10-18, девятый круг: точный остаток сделки не получен — показана прежняя сумма с пометкой «уточняется».</param>
    /// <param name="Duplicate">2026-10-23 (аудит, круг 8, В-3): «Долг без продажи», похожий на двойную запись чека — показан с пометкой.
    /// 2026-10-24 (приёмка, ПР-1): в сумму долга ВХОДИТ (Left = остаток сделки), как на сервере; не оплачивается «по чеку».</param>
    /// 2026-12-24 (независимый аудит владельца №10, п. 7): остаток Left — decimal по копейкам (раньше double и перевод Cents() в каждом месте суммы).
    /// 2026-12-24 (аудит владельца №12, п. 9): «Итого» и «Внесено» — тоже decimal (было double: «Внесено» = итого − остаток считалось в double).
    internal sealed record DebtSale(string Id, string Number, DateTime At, string Item, decimal Total, decimal Paid, decimal Left, string Cashier, string Cashbox,
        bool Checking = false, bool Duplicate = false);

    /// <summary>2026-12-03 (задача владельца, долг на «Старте»): давность долгов и напоминания в WhatsApp — только с полным пакетом долгов
    /// (правило — <see cref="TariffGate.CanUseDebts"/>); облегчённый долг — список должников, их чеки и приём оплаты.</summary>
    private static bool FullDebts => TariffGate.CanUseDebts;

    internal sealed record Debtor(string ClientId, string Name, string Phone, List<DebtSale> Sales)
    {
        // 2026-12-23 (аудит владельца №8, деньги п. 1): сумма долга — в decimal по копейкам (сложение double копило ошибку); Total — для сортировки и старых мест
        public decimal Amount => Sales.Sum(s => s.Left);
        public double Total => (double)Amount;
        public DateTime Oldest => (Sales.Any(s => !s.Duplicate) ? Sales.Where(s => !s.Duplicate) : Sales).Min(s => s.At); // 2026-10-23 (В-3): «похоже на двойную запись» срок долга не задаёт; 2026-10-24 (ПР-1): а если других строк нет — по ней
        public bool Checking => Sales.Any(s => s.Checking);
    }

    public DebtsView(bool showTitle, Thickness? margin = null)
    {
        var root = new Grid { Margin = margin ?? (showTitle ? new Thickness(24, 16, 24, 24) : new Thickness(8, 4, 8, 8)), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,*") };
        var title = Font(new TextBlock { Text = TitleText, FontWeight = FontWeight.Bold, IsVisible = showTitle }, "NurFontTitle");
        Use(title, TextBlock.ForegroundProperty, "BrushText");
        var hint = new ThemedText("NurFontCaption")
        {
            Text = T("Кто и сколько должен магазину — по данным NurCRM, со всех касс. Нажмите на клиента, чтобы увидеть его чеки в долг.",
                "Ким дүкөнгө канча карыз — NurCRM маалыматы боюнча, бардык кассалардан. Карыз чектерин көрүү үчүн кардарды басыңыз.",
                "Who owes the shop and how much — from NurCRM data, all tills. Tap a customer to see their receipts on credit.",
                "Mağazaya kim ne kadar borçlu — NurCRM verilerinden, tüm kasalar. Veresiye fişlerini görmek için müşteriye dokunun.",
                "Do'konga kim qancha qarz — NurCRM ma'lumotlari bo'yicha, barcha kassalardan. Qarzga cheklarini ko'rish uchun mijozni bosing."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, showTitle ? 6 : 0, 0, 12),
        };
        Use(hint, TextBlock.ForegroundProperty, "BrushTextSoft");

        var tools = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), Margin = new Thickness(0, 0, 0, 12) };
        _search = UiKit.Search(this, T("Поиск по имени или телефону…", "Аты же телефону боюнча издөө…", "Search by name or phone…", "Ad veya telefona göre ara…", "Ism yoki telefon bo'yicha qidirish…"), 44); // 2026-10-27, аудит владельца С-5: было 40 (цель нажатия)
        // 2026-11-01 (В2-04, контрольный аудит): пауза 250 мс — каждая буква поиска пересобирала до 300 карточек на UI-потоке.
        _searchDebounce = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            Render();
        };
        _search.TextChanged += (_, _) =>
        {
            _shownLimit = MaxCards; // 2026-12-24 (аудит владельца №11, п. 10): новый поиск — снова первые 300
            _searchDebounce.Stop();
            _searchDebounce.Start();
        };
        tools.Children.Add(_search);
        var byAmount = UiKit.Chip(this, T("По сумме", "Сумма боюнча", "By amount", "Tutara göre", "Summa bo'yicha"), true);
        var byAge = UiKit.Chip(this, T("По давности", "Эскилиги боюнча", "By age", "Süreye göre", "Muddati bo'yicha"), false);
        void SetSort(string sort)
        {
            _sort = sort;
            _shownLimit = MaxCards; // 2026-12-24 (аудит владельца №11, п. 10): другая сортировка — снова первые 300
            // 2026-10-18, этап О3: выбранный чип — классом active (тёмно-синий, UiKit), а не светло-жёлтой заливкой на месте.
            UiKit.SetActive(byAmount, sort == "amount");
            UiKit.SetActive(byAge, sort == "age");
            Render();
        }
        byAmount.Margin = new Thickness(10, 0, 0, 0);
        byAge.Margin = new Thickness(8, 0, 0, 0);
        byAmount.Click += (_, _) => SetSort("amount");
        byAge.Click += (_, _) => SetSort("age");
        Grid.SetColumn(byAmount, 1);
        Grid.SetColumn(byAge, 2);
        tools.Children.Add(byAmount);
        tools.Children.Add(byAge);
        var refresh = UiKit.Ghost(this, T("Обновить", "Жаңыртуу", "Refresh", "Yenile", "Yangilash"));
        refresh.Margin = new Thickness(8, 0, 0, 0);
        refresh.Click += async (_, _) =>
        {
            ClearExactCache(); // 2026-10-31: «Обновить» — всё заново, без кэша уточнённых остатков
            await LoadAsync().ConfigureAwait(true);
        };
        Grid.SetColumn(refresh, 3);
        tools.Children.Add(refresh);
        tools.Classes.Add("no-reflow");

        // 2026-10-18, этап О4 (аудит «Долги», правило 4): строка итога — цветом текста, красная только сумма долга (SetSummary).
        Use(_summary, TextBlock.ForegroundProperty, "BrushText");
        _items.ItemTemplate = new FuncDataTemplate<Debtor>((d, _) => d is null ? null : BuildCard(d));
        // 2026-12-24 (аудит владельца №11, п. 10): последний элемент списка — «Показать ещё 300» (свой шаблон; список остаётся виртуализированным)
        _items.DataTemplates.Add(new FuncDataTemplate<ShowMoreItem>((m, _) => m is null ? null : BuildShowMore(m)));
        _scroll.Content = _list;
        var scroll = _scroll;
        Grid.SetRow(hint, 1);
        Grid.SetRow(tools, 2);
        Grid.SetRow(_summary, 3);
        Grid.SetRow(_aging, 4);
        Grid.SetRow(scroll, 5);
        root.Children.Add(title);
        root.Children.Add(hint);
        root.Children.Add(tools);
        root.Children.Add(_summary);
        root.Children.Add(_aging);
        root.Children.Add(scroll);

        SetSummary(T("Загружаю долги…", "Карыздар жүктөлүүдө…", "Loading debts…", "Borçlar yükleniyor…", "Qarzlar yuklanmoqda…"));
        ShowLoading();
        Content = root;
        AttachedToVisualTree += async (_, _) =>
        {
            // 2026-10-18: оплата долга здесь, в кассе или в другой программе (LAN «debt_paid») — список перечитывается;
            // подписка — только пока раздел на экране (как у других окон: статическое событие не держит закрытое окно).
            // Восьмой круг (п.9): общая отложенная рассылка PosDataEvents.DebouncedDebtChanged (серия — одна, через 3 с).
            PosDataEvents.DebouncedDebtChanged -= OnDebtsChanged;
            PosDataEvents.DebouncedDebtChanged += OnDebtsChanged;
            // Долг изменился, пока раздел был скрыт, — перечитать при показе.
            if (_loadStarted && _seenDebtVersion == PosDataEvents.DebtVersion)
                return;
            _loadStarted = true;
            await LoadAsync().ConfigureAwait(true);
        };
        DetachedFromVisualTree += (_, _) => PosDataEvents.DebouncedDebtChanged -= OnDebtsChanged;
    }

    /// <summary>2026-10-18: версия долгов (PosDataEvents.DebtVersion), на которой начата последняя полная загрузка, — скрытый
    /// раздел по ней понимает, что его список устарел.</summary>
    private long _seenDebtVersion;
    /// <summary>2026-10-18, восьмой круг (п.5): версия, с которой начата последняя ПРИМЕНЁННАЯ полная загрузка, и по клиентам —
    /// последняя применённая перезагрузка карточки. Ответ, начатый раньше уже применённого, не затирает свежую карточку.</summary>
    private long _fullAppliedVersion;
    private readonly Dictionary<string, long> _clientAppliedVersion = new(StringComparer.OrdinalIgnoreCase);

    private void OnDebtsChanged(DebtChangeBatch batch) => Dispatcher.UIThread.Post(async () =>
    {
        if (!_loadStarted)
            return;
        var clients = batch.Clients;
        try
        {
            if (clients is null || _debtors.Count == 0)
            {
                await LoadAsync().ConfigureAwait(true);
                return;
            }
            foreach (var id in clients)
            {
                // Клиента нет в непустом списке (у него долга не было) — оплата его долга список не меняет.
                if (!_debtors.Any(d => string.Equals(d.ClientId, id, StringComparison.OrdinalIgnoreCase)))
                    continue;
                // 2026-10-18, девятый круг (п.9): карточка уже перечитана не раньше последнего изменения (например, сразу после
                // «Принять оплату») — второй раз не читаем.
                if (_clientAppliedVersion.TryGetValue(id, out var applied) && applied >= PosDataEvents.DebtVersionOf(id))
                    continue;
                await ReloadClientAsync(id).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Долги клиентов: перечитывание после оплаты не удалось ({ex.Message}).", "WARNING");
        }
    });

    /// <summary>2026-10-18, шестой круг ревью: перечитать долги одного клиента (pos/sales/?status=debt&amp;client=…) и заменить
    /// его карточку; телефон — прежний. Долга не осталось — карточка убирается. Восьмой круг (п.5): ответ применяется, только
    /// если запрос начат не раньше уже применённой полной загрузки и прошлой перезагрузки этого клиента.</summary>
    private async Task ReloadClientAsync(string clientId)
    {
        var startVersion = PosDataEvents.DebtVersion;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var salesApi = App.GetRequiredService<ISalesApiService>();
        var sales = await salesApi.PosDebtSalesAsync(clientId, cts.Token).ConfigureAwait(true);
        // 2026-10-18, девятый круг (п.3): остаток — точный, по сделкам (тот же загрузчик, что у окон оплаты).
        var exact = await PayDebtDialog.LoadDebtRowsAsync(salesApi, clientId, sales, cts.Token).ConfigureAwait(true);
        // 2026-10-22 (аудит 1.17.59, П-Е): и «Долг без продажи» клиента — тем же расчётом, что у окон оплаты.
        await AppendNoSaleAsync(clientId, exact, cts.Token).ConfigureAwait(true);
        if (startVersion < _fullAppliedVersion
            || (_clientAppliedVersion.TryGetValue(clientId, out var applied) && startVersion < applied))
            return; // позже начатый ответ уже на экране
        _clientAppliedVersion[clientId] = startVersion;
        var phones = _debtors.Where(d => d.ClientId.Length > 0).GroupBy(d => d.ClientId).ToDictionary(g => g.Key, g => g.First().Phone, StringComparer.OrdinalIgnoreCase);
        var fresh = BuildDebtors(sales, phones).FirstOrDefault(d => string.Equals(d.ClientId, clientId, StringComparison.OrdinalIgnoreCase));
        // 2026-10-22 (аудит 1.17.59, П-Е): у клиента может быть только долг без продажи — карточка строится из него.
        if (fresh is null && exact.Any(r => r.IsNoSale))
        {
            var known = _debtors.FirstOrDefault(d => string.Equals(d.ClientId, clientId, StringComparison.OrdinalIgnoreCase));
            fresh = new Debtor(clientId, known?.Name ?? "", known?.Phone ?? phones.GetValueOrDefault(clientId, ""), new List<DebtSale>());
        }
        if (fresh is not null)
            fresh = ApplyExact(fresh, exact);
        _debtors = _debtors.Where(d => !string.Equals(d.ClientId, clientId, StringComparison.OrdinalIgnoreCase))
            .Concat(fresh is null ? Array.Empty<Debtor>() : new[] { fresh }).ToList();
        Render();
    }

    /// <summary>2026-10-18, девятый/десятый круг: остатки чеков клиента — по точному остатку сделок (exact); чек без точного
    /// остатка (или exact null — клиента не уточнить) — прежняя сумма с пометкой «уточняется». Долга не осталось — null.</summary>
    private static Debtor? ApplyExact(Debtor d, IReadOnlyList<DebtSaleRow>? exact)
    {
        var byId = (exact ?? Array.Empty<DebtSaleRow>()).Where(r => r.Id.Length > 0).GroupBy(r => r.Id)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var refined = new List<DebtSale>();
        foreach (var sale in d.Sales)
        {
            if (byId.TryGetValue(sale.Id, out var row) && !row.RemainingUnknown)
            {
                if (row.Amount > 0.005)
                    refined.Add(sale with { Left = Cents(row.Amount), Paid = Math.Max(0m, sale.Total - Cents(row.Amount)), Checking = false }); // 2026-12-24 (аудит владельца №12, п. 9): decimal
            }
            else
                refined.Add(sale with { Checking = true }); // точный не получен — прежняя сумма, «уточняется»
        }
        // 2026-10-22 (аудит 1.17.59, П-Е): «Долг без продажи» (сделка клиента без чека) — в долг клиента, как в кассе и у окон оплаты.
        // 2026-10-23 (аудит, круг 8, В-3): «похоже на двойную запись» — с пометкой в раскрытом списке.
        // 2026-10-24 (приёмка, ПР-1): такая строка в сумму входит (Amount = остаток, как у сервера и в окне оплаты) — отдельной ветки с нулями нет.
        foreach (var row in exact ?? Array.Empty<DebtSaleRow>())
            if (row.IsNoSale && row.Amount > 0.005 && !refined.Any(s => string.Equals(s.Id, row.Id, StringComparison.OrdinalIgnoreCase)))
                refined.Add(ToNoSaleSale(row));
        return refined.Count == 0 ? null : d with { Sales = refined };
    }

    /// <summary>2026-10-22 (аудит 1.17.59, П-Е): строка «Долг без продажи» (DebtSaleRow.IsNoSale, Id «deal:…») → запись долга клиента.</summary>
    private static DebtSale ToNoSaleSale(DebtSaleRow r) =>
        new(r.Id, "", r.CreatedAt == default ? DateTime.Today : r.CreatedAt.LocalDateTime, r.FirstItemName, Cents(r.Amount), 0m, Cents(r.Amount), "", "", // 2026-12-24 (аудит владельца №12, п. 9): decimal
            Duplicate: r.IsSuspectedDuplicate); // 2026-10-24 (ПР-1): пометка «похоже на двойную запись» остаётся, сумма — как у сервера

    /// <summary>2026-10-22 (аудит 1.17.59, П-Е): добавить к точным строкам клиента его «Долг без продажи» (clients/{id}/deals/ —
    /// общий загрузчик кассы PayDebtDialog.LoadNoSaleDebtRowsAsync; не больше 4 запросов одновременно). Не получилось — как раньше.</summary>
    /// <remarks>2026-10-31 (приёмка 1.17.68, В-1б): возвращает false, если «долги без продажи» не получены (сбой запроса или чек без известной сделки) —
    /// такой неполный ответ в кэш не кладётся.</remarks>
    private static async Task<bool> AppendNoSaleAsync(string clientId, List<DebtSaleRow> rows, CancellationToken ct)
    {
        if (clientId.Length == 0)
            return true;
        await ExactThrottle.WaitAsync(ct).ConfigureAwait(true);
        try
        {
            var complete = true;
            rows.AddRange(await PayDebtDialog.LoadNoSaleDebtRowsAsync(clientId, rows, ct, () => complete = false).ConfigureAwait(true));
            return complete;
        }
        finally
        {
            ExactThrottle.Release();
        }
    }

    /// <summary>2026-10-22 (аудит 1.17.59, П-Е): клиенты, у которых есть ТОЛЬКО долг без продажи (в списке продаж в долг их нет).
    /// Кандидаты — clients/with-debts/ без поставщиков (долг поставщику — наш, не клиента) и без уже найденных должников;
    /// у каждого — тот же загрузчик долгов без продажи, что в кассе. Любой сбой — пусто (суммы как раньше), в журнал.</summary>
    private static async Task<List<Debtor>> NoSaleOnlyDebtorsAsync(IReadOnlyCollection<Debtor> known, CancellationToken ct)
    {
        var result = new List<Debtor>();
        try
        {
            var api = App.GetRequiredService<NurMarketApiClient>();
            // Без списка поставщиков не угадать, чей это долг, — не рискуем (иначе долг поставщику попал бы в «Вам должны»).
            // 2026-10-23 (аудит, круг 7): список поставщиков и клиенты с долгами запрашиваются одновременно (были друг за другом).
            var suppliersTask = PosApp.CatalogApi.ListSuppliersAsync(ct);
            // 2026-12-23 (аудит владельца №8, деньги п. 1): все страницы clients/with-debts/ (было: одна страница на 500 — остальные молча терялись)
            var withDebtsTask = WithDebtsAllPagesAsync(api, ct);
            Observe(suppliersTask); // 2026-11-01 (В-29): упал один из двух параллельных запросов — второй не должен остаться «ненаблюдаемым»
            Observe(withDebtsTask);
            var supplierIds = new HashSet<string>(
                NurMarketApiClient.UnwrapList(await suppliersTask.ConfigureAwait(true)).Select(s => Str(s, "id") ?? "").Where(x => x.Length > 0),
                StringComparer.OrdinalIgnoreCase);
            var (withDebts, pagesComplete) = await withDebtsTask.ConfigureAwait(true);
            var have = new HashSet<string>(known.Select(d => d.ClientId), StringComparer.OrdinalIgnoreCase);
            var all = withDebts.Select(c => (Id: Str(c, "id") ?? "", Name: Str(c, "full_name") ?? Str(c, "name") ?? "", Phone: Str(c, "phone") ?? "",
                    ServerDebt: Num(c, "debt_total") ?? Num(c, "debt") ?? Num(c, "total_debt")))
                .Where(c => c.Id.Length > 0 && !have.Contains(c.Id) && !supplierIds.Contains(c.Id)).ToList();
            // 2026-12-23 (аудит владельца №8, деньги п. 1): точно (по сделкам) — первые NoSaleExactLimit клиентов, как раньше; остальные больше не теряются молча:
            // сумма — из строки сервера (debt_total/debt), с пометкой «уточняется»; суммы нет — клиент считается «не показан» и итог подписан «показано N из M».
            var candidates = all.Take(NoSaleExactLimit).ToList();
            var rest = all.Skip(NoSaleExactLimit).ToList();
            foreach (var c in rest.Where(c => c.ServerDebt is > 0.005m))
                result.Add(new Debtor(c.Id, c.Name, c.Phone, new List<DebtSale>
                {
                    new("", "", DateTime.Today, T("Долг без продажи", "Сатуусуз карыз", "Debt without a sale", "Satışsız borç", "Sotuvsiz qarz"),
                        c.ServerDebt!.Value, 0m, Math.Round(c.ServerDebt!.Value, 2, MidpointRounding.AwayFromZero), "", "", Checking: true),
                }));
            var unknown = rest.Count(c => c.ServerDebt is null);
            NoSaleCoverage = (all.Count - unknown, all.Count, pagesComplete);
            if (unknown > 0 || !pagesComplete)
                PosLogger.Log($"Долги клиентов: долг без продажи — без суммы {unknown} из {all.Count} клиент(ов), все страницы: {pagesComplete}.", "WARNING");
            var found = await Task.WhenAll(candidates.Select(async c =>
            {
                var rows = new List<DebtSaleRow>();
                await NoSaleThrottle.WaitAsync(ct).ConfigureAwait(true); // 2026-10-23: не больше 4 запросов сделок одновременно
                try
                {
                    await AppendNoSaleAsync(c.Id, rows, ct).ConfigureAwait(true);
                }
                finally
                {
                    NoSaleThrottle.Release();
                }
                return (c, Rows: rows.Where(r => r.IsNoSale && r.Amount > 0.005).ToList());
            })).ConfigureAwait(true);
            foreach (var (c, rows) in found.Where(f => f.Rows.Count > 0))
                result.Add(new Debtor(c.Id, c.Name, c.Phone, rows.Select(ToNoSaleSale).ToList()));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PosLogger.Log($"Долги клиентов: долги без продажи у остальных клиентов не получены ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
        return result;
    }

    /// <summary>2026-12-23 (аудит владельца №8): сколько клиентов «только с долгом без продажи» уточняется по сделкам (остальные — суммой из строки сервера).</summary>
    private const int NoSaleExactLimit = 60;

    /// <summary>2026-12-23 (аудит владельца №8, деньги п. 1): охват долгов без продажи в последнем расчёте — сколько клиентов вошло в сумму, сколько всего у сервера,
    /// все ли страницы получены. Shown &lt; All или не все страницы — итог неполный, подпись «показано N из M».</summary>
    internal static (int Shown, int All, bool PagesComplete) NoSaleCoverage { get; private set; } = (0, 0, true);

    /// <summary>2026-12-23: подпись неполного итога долгов или null, если всё учтено.</summary>
    internal static string? CoverageNote() => CoverageNote(NoSaleCoverage);

    internal static string? CoverageNote((int Shown, int All, bool PagesComplete) c)
    {
        if (c.Shown >= c.All && c.PagesComplete)
            return null;
        var more = c.PagesComplete ? "" : "+";
        return T($"долг без продажи: учтено {c.Shown} из {c.All}{more} клиентов — итог неполный",
            $"сатуусуз карыз: {c.All}{more} кардардан {c.Shown} эсептелди — жыйынтык толук эмес",
            $"debt without a sale: {c.Shown} of {c.All}{more} customers counted — the total is incomplete",
            $"satışsız borç: {c.All}{more} müşteriden {c.Shown} sayıldı — toplam eksik",
            $"sotuvsiz qarz: {c.All}{more} mijozdan {c.Shown} hisoblandi — jami to'liq emas");
    }

    /// <summary>2026-12-23 (аудит владельца №8): clients/with-debts/ постранично до конца (до 20 страниц по 500). Complete=false — страницы остались.
    /// 2026-12-24 (аудит владельца №11, п. 10): сервер прислал count — страницы 2…N читаются параллельно (не больше 3 сразу, через ApiThrottle.RunBulkAsync);
    /// count нет — как раньше, по одной до последней (next).</summary>
    private static async Task<(List<JsonElement> Rows, bool Complete)> WithDebtsAllPagesAsync(NurMarketApiClient api, CancellationToken ct)
    {
        const int pageSize = 500, maxPages = 20;
        Task<JsonElement> Page(int page)
        {
            var query = new Dictionary<string, string> { ["page_size"] = pageSize.ToString(CultureInfo.InvariantCulture) };
            if (page > 1)
                query["page"] = page.ToString(CultureInfo.InvariantCulture);
            return api.RequestAsync(System.Net.Http.HttpMethod.Get, "api/main/clients/with-debts/", null, query, ct);
        }
        static bool HasNext(JsonElement data) => data.ValueKind == JsonValueKind.Object && data.TryGetProperty("next", out var next) && next.ValueKind == JsonValueKind.String;

        var first = await Page(1).ConfigureAwait(false);
        var rows = new List<JsonElement>(NurMarketApiClient.UnwrapList(first));
        if (!HasNext(first))
            return (rows, true);
        if (WithDebtsPageCount(first, pageSize) is { } pages)
        {
            var last = Math.Min(pages, maxPages);
            var rest = await Task.WhenAll(Enumerable.Range(2, last - 1)
                .Select(page => ApiThrottle.RunBulkAsync(() => Page(page), ct))).ConfigureAwait(false);
            foreach (var data in rest)
                rows.AddRange(NurMarketApiClient.UnwrapList(data));
            return (rows, pages <= maxPages && !HasNext(rest.Length > 0 ? rest[^1] : first));
        }
        for (var page = 2; page <= maxPages; page++)
        {
            var data = await Page(page).ConfigureAwait(false);
            rows.AddRange(NurMarketApiClient.UnwrapList(data));
            if (!HasNext(data))
                return (rows, true);
        }
        return (rows, false);
    }

    /// <summary>2026-12-24 (аудит владельца №11, п. 10): число страниц по полю count первой страницы; нет count — null.</summary>
    internal static int? WithDebtsPageCount(JsonElement first, int pageSize) =>
        first.ValueKind == JsonValueKind.Object && first.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var count) && count >= 0
            ? Math.Max(1, (count + pageSize - 1) / pageSize)
            : null;

    /// <summary>2026-10-18, десятый круг (п.4): не больше 4 запросов уточнения одновременно (раздел «Долги клиентов»).</summary>
    private static readonly SemaphoreSlim ExactThrottle = new(4, 4);

    /// <summary>2026-10-23 (аудит, круг 7): то же для поиска клиентов с «Долгом без продажи» (запросы сделок идут рядом с уточнением).</summary>
    private static readonly SemaphoreSlim NoSaleThrottle = new(4, 4);

    /// <summary>Сколько чеков уточнять до первой отрисовки; больше — сначала список с пометкой «уточняется», точные — постепенно.</summary>
    private const int ExactBeforeRenderLimit = 60;

    /// <summary>2026-10-31: сколько клиентов уточняется одновременно (запросов одновременно — по-прежнему не больше <see cref="ExactThrottle"/>).</summary>
    private const int ExactClientPool = 5;

    private static readonly object ExactCacheSync = new();
    private static readonly Dictionary<string, (long Version, string Sig, DateTime AtUtc, List<DebtSaleRow> Rows)> ExactCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan ExactCacheTtl = TimeSpan.FromMinutes(3);

    private static int _cacheHooked;

    /// <summary>2026-10-31 (приёмка 1.17.68, В-1в): оплаты с сайта, мобилки и других касс не меняют версию долга. Их ловит пульс продаж
    /// (RemoteSalesPulse → SalesChanged, сервер событий не шлёт): изменились чеки компании — кэш уточнённых остатков сбрасывается.
    /// Подписка статическая, один раз за запуск.</summary>
    private static void EnsureCacheHooks()
    {
        if (System.Threading.Interlocked.Exchange(ref _cacheHooked, 1) == 0)
            PosDataEvents.SalesChanged += ClearExactCache;
    }

    /// <summary>2026-10-31: сбросить кэш уточнённых остатков (кнопка «Обновить», принудительный пересчёт).</summary>
    internal static void ClearExactCache()
    {
        lock (ExactCacheSync)
            ExactCache.Clear();
    }

    /// <summary>Точные остатки одного клиента по его продажам из общего списка; не получилось — null (все чеки «уточняются»).</summary>
    private static async Task<List<DebtSaleRow>?> ExactRowsAsync(string clientId, IReadOnlyList<JsonElement> sales, CancellationToken ct)
    {
        if (clientId.Length == 0)
            return null; // «Без клиента» — сделку по клиенту не запросить
        // 2026-10-31 (стресс-тест 1.17.68, В-4): повторный расчёт (окно «Долги», «Сводка», напоминания, Советник) не ходит заново за тем же
        // клиентом, пока его долг не менялся (версия долга), список его чеков тот же и прошло не больше 3 минут.
        var version = PosDataEvents.DebtVersionOf(clientId);
        var sig = string.Join("|", sales.Select(x => $"{Str(x, "id")}:{Str(x, "total")}:{Str(x, "debt_remaining")}:{Str(x, "debt_amount")}"));
        lock (ExactCacheSync)
            if (ExactCache.TryGetValue(clientId, out var hit) && hit.Version == version && hit.Sig == sig && DateTime.UtcNow - hit.AtUtc <= ExactCacheTtl)
                return new List<DebtSaleRow>(hit.Rows);
        try
        {
            var rows = await PayDebtDialog.LoadDebtRowsAsync(App.GetRequiredService<ISalesApiService>(), clientId, sales, ct, ExactThrottle).ConfigureAwait(true);
            var noSaleOk = await AppendNoSaleAsync(clientId, rows, ct).ConfigureAwait(true); // 2026-10-22 (аудит 1.17.59, П-Е): + «Долг без продажи»
            // 2026-10-31 (приёмка 1.17.68, В-1б): в кэш — только полный ответ (без строк «уточняется» и без сбоя «долгов без продажи»);
            // версия — на момент начала загрузки: если долг изменился, пока шёл запрос, запись всё равно устареет (hit.Version != version).
            if (noSaleOk && !rows.Any(r => r.RemainingUnknown))
            {
                EnsureCacheHooks();
                lock (ExactCacheSync)
                    ExactCache[clientId] = (version, sig, DateTime.UtcNow, new List<DebtSaleRow>(rows));
            }
            return rows;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Долги клиентов: точный остаток клиента {clientId} не получен ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            return null;
        }
    }

    /// <summary>Должники с сервера NurCRM (продажи в долг с остатком), по клиентам. withPhones — ещё и телефоны из списка клиентов.</summary>
    internal static async Task<List<Debtor>> LoadDebtorsAsync(bool withPhones, CancellationToken ct) =>
        (await LoadSalesAndDebtorsAsync(withPhones, ct).ConfigureAwait(true)).Debtors;

    private static async Task<(List<JsonElement> Sales, List<Debtor> Debtors)> LoadSalesAndDebtorsAsync(bool withPhones, CancellationToken ct)
    {
        // 2026-10-23 (аудит, круг 6: «Долги клиентов» ~5 с): список клиентов (телефоны) грузится параллельно с долговыми продажами.
        var salesTask = App.GetRequiredService<ISalesApiService>().PosDebtSalesAsync(null, ct);
        var clientsTask = withPhones ? App.GetRequiredService<IClientsApiService>().GetClientsAsync(null, ct) : null;
        // 2026-11-01 (В-29, аудит «10 из 10»): продажи упали (500/обрыв) раньше, чем ждём список клиентов, — его сбой нигде не наблюдался
        // и попадал в журнал как ERROR «Unobserved task exception». Теперь оба сбоя «наблюдаются» сразу (await всё равно бросит свой).
        Observe(salesTask);
        Observe(clientsTask);
        var sales = await salesTask.ConfigureAwait(true);
        // Телефоны — из списка клиентов (в продаже только имя). Не получилось — без телефонов.
        var phones = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (clientsTask != null)
        {
            try
            {
                var clients = await clientsTask.ConfigureAwait(true);
                foreach (var c in clients)
                    if (Str(c, "id") is { Length: > 0 } id)
                        phones[id] = Str(c, "phone") ?? "";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PosLogger.Log($"Долги клиентов: телефоны не получены ({ex.Message}).", "WARNING");
            }
        }

        return (sales, BuildDebtors(sales, phones));
    }

    /// <summary>Продажи в долг → должники по клиентам (остаток — debt_remaining / debt_amount / total).</summary>
    private static List<Debtor> BuildDebtors(IEnumerable<JsonElement> sales, IReadOnlyDictionary<string, string> phones)
    {
        var debtors = new Dictionary<string, Debtor>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sales)
        {
            var total = Num(s, "total") ?? 0m;
            var left = Num(s, "debt_remaining") ?? Num(s, "debt_amount") ?? total;
            if (left <= 0.005m || CartDisplayHelper.IsSaleFullyReturned(s)) // 2026-11-01: возвращённый целиком чек не долг (сервер оставляет старый остаток)
                continue;
            var clientId = Str(s, "client") ?? "";
            var key = clientId.Length > 0 ? clientId : "—";
            if (!debtors.TryGetValue(key, out var debtor))
            {
                debtor = new Debtor(clientId, Str(s, "client_name") ?? T("Без клиента", "Кардарсыз", "No customer", "Müşterisiz", "Mijozsiz"),
                    phones.TryGetValue(clientId, out var ph) ? ph : "", new List<DebtSale>());
                debtors[key] = debtor;
            }
            DateTime.TryParse(Str(s, "created_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at);
            debtor.Sales.Add(new DebtSale(Str(s, "id") ?? "", Str(s, "number") ?? "", at.ToLocalTime(), Str(s, "first_item_name") ?? "", total,
                Math.Max(0m, total - left), Math.Round(left, 2, MidpointRounding.AwayFromZero), Str(s, "user_display") ?? "", Str(s, "cashbox_name") ?? ""));
        }
        return debtors.Values.ToList();
    }

    /// <summary>2026-10-22 (аудит 1.17.59, П-З): пока долги грузятся — полоса прогресса и серые «скелеты» строк вместо одной
    /// надписи «Загружаю долги…» (на снимке через 3 с раздел выглядел зависшим). Уже показанный список не трогаем.</summary>
    private void ShowLoading()
    {
        if (_debtors.Count > 0)
            return;
        UseCards(false);
        _list.Children.Clear();
        _aging.Children.Clear();
        var bar = new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 0, 0, 4) };
        Avalonia.Automation.AutomationProperties.SetName(bar, T("Загружаю долги…", "Карыздар жүктөлүүдө…", "Loading debts…", "Borçlar yükleniyor…", "Qarzlar yuklanmoqda…"));
        _list.Children.Add(bar);
        for (var i = 0; i < 4; i++)
        {
            var skeleton = new Border { CornerRadius = new CornerRadius(12), Height = 64, Opacity = 0.55, IsHitTestVisible = false };
            Use(skeleton, Border.BackgroundProperty, "BrushBorder");
            _list.Children.Add(skeleton);
        }
    }

    /// <summary>2026-10-22 (аудит 1.17.59, П-З): сбой загрузки — понятное сообщение и «Повторить» (раньше только строка итога).
    /// 2026-11-12 (оценка UX/UI, Д-2): ошибка показывается ОДИН раз — общим блоком состояния по центру списка (раньше: строка итога + фраза + причина — три раза),
    /// без сырого текста сервера (он — в журнале и под «Подробнее»).</summary>
    private void ShowLoadError(Exception ex)
    {
        if (_debtors.Count > 0)
            return;
        UseCards(false);
        _list.Children.Clear();
        _aging.Children.Clear();
        _list.Children.Add(StateBlock.Failure(this, ex,
            T("Не удалось загрузить долги", "Карыздарды жүктөө мүмкүн болгон жок", "Couldn't load the debts", "Borçlar yüklenemedi", "Qarzlarni yuklab bo'lmadi"),
            () => _ = LoadAsync()));
    }

    private async Task LoadAsync()
    {
        var gen = ++_loadGen;
        var startVersion = PosDataEvents.DebtVersion;
        _seenDebtVersion = startVersion; // 2026-10-18: этот список — не старше этого изменения
        ShowLoading(); // 2026-10-22 (аудит 1.17.59, П-З): индикатор, пока список пуст
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
            cts.CancelAfter(TimeSpan.FromSeconds(40));
            // 2026-10-18, десятый круг (п.4) / 2026-10-18: общий точный загрузчик (тот же — у «Сводки»).
            var (debtors, progressive, byClient) = await LoadExactDebtorsAsync(withPhones: true, cts.Token, first =>
            {
                // 2026-10-27, С-6: быстрый первый экран — только если раздел ещё пуст и загрузка не устарела.
                if (gen != _loadGen || _debtors.Count > 0)
                    return;
                _debtors = first;
                Render();
            }).ConfigureAwait(true);
            if (gen != _loadGen)
                return;
            // 2026-10-18, восьмой круг (п.5): карточки, перечитанные позже старта этой загрузки, свежее её. Список применяется
            // (он новее всех ответов, начатых до него), а клиенты, чей долг менялся ВО ВРЕМЯ загрузки, перечитываются сразу.
            var changedDuring = debtors.Select(d => d.ClientId).Concat(_clientAppliedVersion.Keys)
                .Where(id => id.Length > 0 && PosDataEvents.DebtVersionOf(id) > startVersion)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _debtors = debtors;
            _fullAppliedVersion = startVersion;
            foreach (var k in _clientAppliedVersion.Where(kv => kv.Value <= startVersion).Select(kv => kv.Key).ToList())
                _clientAppliedVersion.Remove(k);
            PosLogger.Log($"Долги клиентов: {_debtors.Count} клиент(ов), {_debtors.Sum(d => d.Sales.Count)} чек(ов) в долг{(progressive ? ", точные остатки — постепенно" : "")}.", "INFO");
            Render();
            if (progressive)
                Observe(RefineProgressivelyAsync(gen, startVersion, debtors, byClient), "постепенное уточнение остатков"); // 2026-11-01 (В-29): сбой фоновой задачи — наблюдаем, а не теряем
            else
                RememberExact(startVersion);
            // «Неизвестно чьё» изменение во время загрузки — полная перезагрузка придёт сама (DebouncedDebtChanged).
            if (PosDataEvents.DebtVersionOf(null) <= startVersion)
                foreach (var id in changedDuring)
                {
                    try
                    {
                        await ReloadClientAsync(id).ConfigureAwait(true);
                    }
                    catch (Exception ex)
                    {
                        PosLogger.Log($"Долги клиентов: карточка {id} после загрузки не перечитана ({ex.Message}).", "WARNING");
                    }
                }
        }
        catch (Exception ex)
        {
            if (gen != _loadGen)
                return;
            PosLogger.Log($"Долги клиентов: не загружены ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            // 2026-11-01 (В-28/В-08): вместо сырого ex.Message («An error occurred…», «mock 500») — единый понятный текст сбоя сервера.
            // 2026-11-12 (Д-2): список пуст — одна ошибка блоком в списке, строка итога пустая; список уже есть — старый список остаётся, а в итоге одна строка о неудачном обновлении.
            if (_debtors.Count > 0)
                SetSummary(T("Не удалось обновить долги: ", "Карыздарды жаңыртуу мүмкүн болгон жок: ", "Couldn't refresh the debts: ", "Borçlar güncellenemedi: ", "Qarzlarni yangilab bo'lmadi: ")
                    + ServerOutageMonitor.FriendlyError(ex));
            else
            {
                SetSummary("");
                ShowLoadError(ex);
            }
        }
    }

    private long _lastRefineRender;

    /// <summary>2026-11-02 (аудит №2, В-07): таблица должников для Excel — клиент, телефон, чеков в долг, самый старый, остаток долга.</summary>
    internal SectionTable? BuildExportTable()
    {
        var rows = _debtors.Where(d => d.Sales.Count > 0).OrderByDescending(d => d.Total)
            .Select(d => new object?[] { d.Name, d.Phone, d.Sales.Count, d.Oldest, d.Total,
                d.Checking ? T("≈ уточняется", "≈ такталууда", "≈ checking", "≈ kontrol ediliyor", "≈ aniqlanmoqda") : "" }).ToList();
        return new SectionTable(TitleText, DateTime.Today.ToString("dd.MM.yyyy"),
        [
            new XlColumn(T("Клиент", "Кардар", "Customer", "Müşteri", "Mijoz")),
            new XlColumn(T("Телефон", "Телефон", "Phone", "Telefon", "Telefon"), XlKind.Code),
            new XlColumn(T("Чеков в долг", "Карыз чектер", "Receipts on credit", "Veresiye fiş", "Qarzga cheklar"), XlKind.Integer),
            new XlColumn(T("Самый старый", "Эң эски", "Oldest", "En eski", "Eng eski"), XlKind.Date),
            new XlColumn(T("Долг, сом", "Карыз, сом", "Debt, som", "Borç, som", "Qarz, so'm"), XlKind.Money, XlTotal.Sum),
            new XlColumn(T("Примечание", "Эскертүү", "Note", "Not", "Izoh")),
        ], rows);
    }

    /// <summary>2026-11-01 (В-29, аудит «10 из 10»): «наблюдать» сбой фоновой задачи, которую не ждём (или ждём позже): при 500 и обрыве связи
    /// такие задачи заканчивались ошибкой без читателя, и .NET писал в журнал ERROR «Unobserved task exception (AggregateException)» —
    /// владелец видел красную ошибку в «Логах». Сам сбой по-прежнему бросается тому, кто делает await, и пишется его catch'ем.</summary>
    private static void Observe(Task? task, string? what = null) =>
        task?.ContinueWith(t =>
        {
            var ex = t.Exception?.GetBaseException();
            if (what is not null && ex is not null and not OperationCanceledException)
                PosLogger.Log($"Долги клиентов: {what} не удалось ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    /// <summary>2026-10-18, десятый круг (п.4): точные остатки после первой отрисовки — по клиенту (от крупных долгов), не больше
    /// 4 запросов одновременно; отрисовка — каждые 5 клиентов и в конце. Новая полная загрузка — прекращаем; карточка клиента,
    /// перечитанная позже старта этой загрузки, — свежее, её не трогаем.</summary>
    private async Task RefineProgressivelyAsync(int gen, long startVersion, List<Debtor> start, Dictionary<string, IReadOnlyList<JsonElement>> byClient)
    {
        var done = 0;
        // 2026-10-31 (стресс-тест 1.17.68, В-4): клиенты уточняются пулом из 5 (раньше строго по одному: 300 должников × 3–5 запросов
        // шли цепочкой); одновременных запросов по-прежнему не больше 4 (ExactThrottle). Ответы применяются на UI-потоке по очереди.
        using var pool = new SemaphoreSlim(ExactClientPool);
        var queue = start.Where(d => d.ClientId.Length > 0).OrderByDescending(d => d.Total).ToList();
        await Task.WhenAll(queue.Select(async d =>
        {
            try
            {
                await pool.WaitAsync(_life.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                if (gen != _loadGen)
                    return;
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
                cts.CancelAfter(TimeSpan.FromSeconds(30));
                var exact = await ExactRowsAsync(d.ClientId, byClient.TryGetValue(d.ClientId, out var own) ? own : Array.Empty<JsonElement>(), cts.Token).ConfigureAwait(true);
                if (gen != _loadGen)
                    return;
                if (_clientAppliedVersion.TryGetValue(d.ClientId, out var applied) && applied > startVersion)
                    return;
                var fresh = ApplyExact(d, exact);
                _debtors = _debtors.Where(x => !string.Equals(x.ClientId, d.ClientId, StringComparison.OrdinalIgnoreCase))
                    .Concat(fresh is null ? Array.Empty<Debtor>() : new[] { fresh }).ToList();
                // 2026-10-31: перерисовка — каждые 5 клиентов, но не чаще раза в 0,5 с.
                if (++done % 5 == 0 && Environment.TickCount64 - _lastRefineRender >= 500)
                {
                    _lastRefineRender = Environment.TickCount64;
                    Render();
                }
            }
            finally
            {
                pool.Release();
            }
        })).ConfigureAwait(true);
        if (gen == _loadGen)
        {
            Render();
            RememberExact(startVersion);
        }
    }

    /// <summary>2026-10-18, живая проверка: последний точный список раздела — «Сводка» берёт его, если он свежий (≤ 2 мин) и с тех
    /// пор долги не менялись (та же версия), иначе грузит сама тем же загрузчиком. Цифры двух мест не расходятся.</summary>
    internal static (DateTime AtUtc, long Version, List<Debtor> Debtors)? LastExact { get; private set; }

    private void RememberExact(long startVersion)
    {
        if (PosDataEvents.DebtVersion != startVersion)
            return;
        LastExact = (DateTime.UtcNow, startVersion, _debtors.ToList());
        // 2026-10-19, вторая живая проверка: «Сводка» пересчитывает карточку из этого кэша сразу, без запросов к серверу.
        try
        {
            ExactChanged?.Invoke();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Долги клиентов: «Сводка» не обновлена из кэша ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>Раздел обновил точный кэш (LastExact) — подписчики (карточка «Сводки») пересчитывают из него. С UI-потока.</summary>
    internal static event Action? ExactChanged;

    /// <summary>Свежий точный список раздела (≤ 2 мин, долги с тех пор не менялись) или null.</summary>
    internal static List<Debtor>? FreshExact() =>
        LastExact is { } c && DateTime.UtcNow - c.AtUtc <= TimeSpan.FromMinutes(2) && c.Version == PosDataEvents.DebtVersion ? c.Debtors : null;

    // ── 2026-10-20, живой аудит владельца: один источник долгов для «Сводки», «Клиентов» и «Долгов клиентов» ──
    // Было: «Долги» 225 858 (точно, по сделкам), «Сводка» ≈ 245 858 и «Клиенты» ≈ 245 857 — быстрый список по продажам не вычитал
    // оплаты через сделку (клиент «Проверочный» 137 811 вместо 117 811). Теперь программа владельца при запуске в фоне считает
    // ТОТ ЖЕ точный расчёт, что раздел «Долги клиентов» (LoadExactDebtorsAsync + уточнение по сделкам, не больше 4 запросов
    // одновременно), и кладёт его в общий кэш LastExact; «Сводка» и «Клиенты» показывают его. Пока не посчитан — «≈» и «уточняю…».
    // Повтор — после изменения долга (оплата, новая продажа в долг) и не чаще раза в 5 минут; запросов из «Клиентов» по каждому
    // клиенту нет. Сам DebtPaymentRunner и окна оплаты не тронуты.

    private static Task? _sharedExactTask;

    /// <summary>Фоновый точный расчёт идёт.</summary>
    internal static bool SharedExactLoading => _sharedExactTask is { IsCompleted: false };

    /// <summary>Последний точный список, если долги с тех пор не менялись (версия та же) и ему не больше 10 минут; иначе null.</summary>
    internal static List<Debtor>? KnownExact() =>
        LastExact is { } c && DateTime.UtcNow - c.AtUtc <= TimeSpan.FromMinutes(10) && c.Version == PosDataEvents.DebtVersion ? c.Debtors : null;

    /// <summary>Запустить фоновый точный расчёт (если уже идёт — вернуть его). force=false — только если точного списка нет,
    /// долги менялись или ему больше 15 минут. Ошибки — в журнал; по готовности — ExactChanged (с UI-потока).</summary>
    internal static Task RefreshSharedExactAsync(bool force = false)
    {
        if (force)
            ClearExactCache(); // 2026-10-31: принудительный пересчёт — без кэша уточнённых остатков
        if (_sharedExactTask is { IsCompleted: false } running)
            return running;
        // 2026-11-28 (решение владельца): фоновый точный расчёт не чаще раза в 15 минут (было 5) — меньше нагрузки на сервер; если долги менялись в программе (Version), считаем сразу, как раньше
        if (!force && LastExact is { } c && c.Version == PosDataEvents.DebtVersion && DateTime.UtcNow - c.AtUtc <= TimeSpan.FromMinutes(15))
            return Task.CompletedTask;
        return _sharedExactTask = RunSharedExactAsync();
    }

    private static async Task RunSharedExactAsync()
    {
        // Долги менялись во время расчёта — считаем ещё раз (не больше трёх раз подряд).
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var startVersion = PosDataEvents.DebtVersion;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                var (debtors, progressive, byClient) = await LoadExactDebtorsAsync(withPhones: false, cts.Token).ConfigureAwait(true);
                if (progressive)
                {
                    // Больше 60 чеков — раздел уточняет постепенно; здесь — то же уточнение по клиенту, до конца (в фоне).
                    // 2026-10-31 (стресс-тест 1.17.68, В-4): клиенты — пулом из 5 (раньше строго по одному; на 300 должниках расчёт не успевал
                    // за 120 с и напоминания получали «≈»), порядок списка сохраняется; запросов одновременно — не больше 4 (ExactThrottle).
                    var refined = new Debtor?[debtors.Count];
                    using var pool = new SemaphoreSlim(ExactClientPool);
                    await Task.WhenAll(debtors.Select(async (d, i) =>
                    {
                        if (d.ClientId.Length == 0)
                        {
                            refined[i] = d;
                            return;
                        }
                        await pool.WaitAsync(cts.Token).ConfigureAwait(true);
                        try
                        {
                            var rows = await ExactRowsAsync(d.ClientId, byClient.TryGetValue(d.ClientId, out var own) ? own : Array.Empty<JsonElement>(), cts.Token).ConfigureAwait(true);
                            refined[i] = ApplyExact(d, rows);
                        }
                        finally
                        {
                            pool.Release();
                        }
                    })).ConfigureAwait(true);
                    debtors = refined.Where(x => x is not null).Select(x => x!).ToList();
                }
                if (PosDataEvents.DebtVersion != startVersion)
                    continue;
                LastExact = (DateTime.UtcNow, startVersion, debtors);
                PosLogger.Log($"Долги клиентов (фоновый точный расчёт): {debtors.Count} клиент(ов), {debtors.Sum(d => d.Sales.Count)} чек(ов), {debtors.Sum(d => d.Total):N2} сом.", "INFO");
                void Notify()
                {
                    try
                    {
                        ExactChanged?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        PosLogger.Log($"Долги клиентов: окна не обновлены из точного расчёта ({ex.Message}).", "WARNING");
                    }
                }
                if (Dispatcher.UIThread.CheckAccess())
                    Notify();
                else
                    Dispatcher.UIThread.Post(Notify);
                return;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Долги клиентов: фоновый точный расчёт не удался ({ex.GetType().Name}: {ex.Message}).", "WARNING");
                return;
            }
        }
    }

    /// <summary>Подпись к неточной сумме: «уточняю…», пока идёт фоновый расчёт, иначе — где смотреть точно.</summary>
    internal static string ApproxNote() => SharedExactLoading
        ? T("уточняю…", "такталууда…", "checking…", "kontrol ediliyor…", "aniqlanmoqda…")
        : T("точная сумма — в разделе «Долги клиентов»", "так сумма — «Кардарлардын карыздары» бөлүмүндө", "the exact amount is in “Customer debts”",
            "kesin tutar «Müşteri borçları» bölümünde", "aniq summa — «Mijozlar qarzlari» bo'limida");

    /// <summary>2026-10-18, ревью после живой проверки (п.1): быстрый список для «Сводки» (один запрос) — суммы по продажам,
    /// все чеки помечены Checking («не точно»); точные — только из свежего кэша раздела.</summary>
    internal static async Task<List<Debtor>> LoadFastDebtorsAsync(CancellationToken ct) =>
        (await LoadDebtorsAsync(withPhones: false, ct).ConfigureAwait(true)).Select(d => ApplyExact(d, null)!).ToList();

    /// <summary>Быстрая карточка одного клиента (один запрос его продаж) — «Сводка» патчит только его по событию долга.</summary>
    internal static async Task<Debtor?> LoadFastDebtorAsync(string clientId, CancellationToken ct)
    {
        var sales = await App.GetRequiredService<ISalesApiService>().PosDebtSalesAsync(clientId, ct).ConfigureAwait(true);
        var d = BuildDebtors(sales, new Dictionary<string, string>()).FirstOrDefault(x => string.Equals(x.ClientId, clientId, StringComparison.OrdinalIgnoreCase));
        // 2026-10-22 (аудит 1.17.59, П-Е): после «Записать долг без продажи» долг клиента виден сразу — карточка по одному клиенту
        // считается точно (чеки + долг без продажи тем же загрузчиком, что у окон оплаты); не получилось — как раньше (≈ по продажам).
        var exact = await ExactRowsAsync(clientId, sales, ct).ConfigureAwait(true);
        if (exact is null)
            return d is null ? null : ApplyExact(d, null);
        d ??= new Debtor(clientId, "", "", new List<DebtSale>());
        return ApplyExact(d, exact);
    }

    /// <summary>2026-10-18: общий точный загрузчик для раздела «Долги клиентов». До 60 чеков — точные
    /// остатки сразу; больше — Progressive: все «уточняется» (раздел догружает точные постепенно, «Сводка» показывает «≈»).</summary>
    internal static async Task<(List<Debtor> Debtors, bool Progressive, Dictionary<string, IReadOnlyList<JsonElement>> ByClient)> LoadExactDebtorsAsync(
        bool withPhones, CancellationToken ct, Action<List<Debtor>>? onFirstPaint = null)
    {
        var (rawSales, debtors) = await LoadSalesAndDebtorsAsync(withPhones, ct).ConfigureAwait(true);
        // 2026-10-27, аудит владельца С-6 («Долги клиентов» до 9 с): список по продажам готов после ОДНОГО запроса, а точные остатки
        // (запрос на каждого клиента) и поиск «долга без продажи» (до 60 запросов) занимали остальное время при пустом экране.
        // Раздел показывает этот список сразу (чеки с пометкой «уточняется»), точные суммы подставляются, как только придут.
        if (onFirstPaint is not null && debtors.Count > 0)
        {
            try
            {
                onFirstPaint(debtors.Select(d => ApplyExact(d, null)!).ToList());
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Долги клиентов: первый показ списка не удался ({ex.Message}).", "WARNING");
            }
        }
        var byClient = rawSales.GroupBy(s => Str(s, "client") ?? "", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<JsonElement>)g.ToList(), StringComparer.OrdinalIgnoreCase);
        // 2026-10-22 (аудит 1.17.59, П-Е): клиенты только с «Долгом без продажи» — в общий расчёт («Сводка», «Клиенты», «Долги клиентов», Советник).
        // 2026-10-23 (аудит, круг 7: «Долги клиентов» 4–5 с): поиск таких клиентов не ждёт уточнения остатков — идёт рядом с ним
        // (число запросов то же; у обоих свой лимит 4 одновременных).
        var noSaleTask = NoSaleOnlyDebtorsAsync(debtors, ct);
        Observe(noSaleTask); // 2026-11-01 (В-29): уточнение остатков ниже упало до await noSaleTask — его сбой не должен уйти в «Unobserved task exception»
        if (debtors.Sum(d => d.Sales.Count) > ExactBeforeRenderLimit)
            return (debtors.Select(d => ApplyExact(d, null)!).Concat(await noSaleTask.ConfigureAwait(true)).ToList(), true, byClient);
        using var exactCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var refined = await Task.WhenAll(debtors.Select(async d =>
            ApplyExact(d, await ExactRowsAsync(d.ClientId, byClient.TryGetValue(d.ClientId, out var own) ? own : Array.Empty<JsonElement>(), exactCts.Token).ConfigureAwait(true))))
            .ConfigureAwait(true);
        return (refined.Where(d => d is not null).Select(d => d!).Concat(await noSaleTask.ConfigureAwait(true)).ToList(), false, byClient);
    }

    /// <summary>2026-10-31: что показано в прокрутке — карточки должников (список с виртуализацией) или статус (загрузка / пусто / ошибка).</summary>
    private void UseCards(bool cards)
    {
        if (cards)
        {
            if (!ReferenceEquals(_scroll.Content, _items))
                _scroll.Content = _items;
        }
        else if (!ReferenceEquals(_scroll.Content, _list))
        {
            _items.ItemsSource = null;
            _scroll.Content = _list;
        }
    }

    private void Render()
    {
        _list.Children.Clear();
        _aging.Children.Clear();
        var all = _debtors;
        // 2026-10-18, десятый круг (п.4): «Вам должны» — только по точным остаткам; «уточняется» — отдельной пометкой.
        var total = all.SelectMany(d => d.Sales).Where(s => !s.Checking).Sum(s => s.Left); // 2026-12-23 (аудит №8): decimal
        var checkingCount = all.SelectMany(d => d.Sales).Count(s => s.Checking);
        var checks = all.Sum(d => d.Sales.Count);
        if (all.Count == 0)
        {
            SetSummary(T("Долгов нет — все клиенты рассчитались.", "Карыз жок — бардык кардарлар эсептешти.", "No debts — every customer has paid.",
                "Borç yok — tüm müşteriler ödedi.", "Qarz yo'q — barcha mijozlar to'lagan."));
            // 2026-10-18, доводка О4: пустой раздел — с пояснением, что здесь появится.
            var empty = new ThemedText("NurFontBody")
            {
                Text = !FullDebts ? T("Когда кассир продаст в долг (способ оплаты «В долг» с клиентом), клиент появится здесь — с суммой, датой и чеками.",
                    "Кассир карызга сатканда (кардар менен «Карызга» төлөм ыкмасы), кардар ушул жерде көрүнөт — суммасы, күнү жана чектери менен.",
                    "When a cashier sells on credit (payment “On credit” with a customer), the customer appears here — with the amount, date and receipts.",
                    "Kasiyer veresiye sattığında (müşteriyle «Veresiye» ödeme), müşteri burada görünür — tutar, tarih ve fişlerle.",
                    "Kassir qarzga sotganda (mijoz bilan «Qarzga» to'lov usuli), mijoz shu yerda ko'rinadi — summa, sana va cheklar bilan.") // 2026-12-03: облегчённый долг — без напоминаний
                    : T("Когда кассир продаст в долг (способ оплаты «В долг» с клиентом), клиент появится здесь — с суммой, датой и напоминанием в WhatsApp.",
                    "Кассир карызга сатканда (кардар менен «Карызга» төлөм ыкмасы), кардар ушул жерде көрүнөт — суммасы, күнү жана WhatsApp'тагы эскертүү менен.",
                    "When a cashier sells on credit (payment “On credit” with a customer), the customer appears here — with the amount, date and a WhatsApp reminder.",
                    "Kasiyer veresiye sattığında (müşteriyle «Veresiye» ödeme), müşteri burada görünür — tutar, tarih ve WhatsApp hatırlatmasıyla.",
                    "Kassir qarzga sotganda (mijoz bilan «Qarzga» to'lov usuli), mijoz shu yerda ko'rinadi — summa, sana va WhatsApp eslatmasi bilan."),
                TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 520,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(24, 56, 24, 0),
            };
            Use(empty, TextBlock.ForegroundProperty, "BrushTextSoft");
            UseCards(false);
            _list.Children.Add(empty);
            return;
        }
        var oldest = all.Min(d => d.Oldest);
        // 2026-10-18, этап О4: та же строка, но красная в ней только сумма долга.
        SetSummary(T("Вам должны ", "Сизге карыз ", "You are owed ", "Size borçlu: ", "Sizga qarz: "),
            // 2026-10-18, ревью после живой проверки: главная цифра никогда не 0 из-за «уточняется» — тогда «≈ всего» и в скобках точная часть.
            checkingCount == 0 ? Money(total)
                : "≈ " + Money(all.Sum(d => d.Amount)) + " (" + T("точно ", "так ", "exact ", "kesin ", "aniq ") + Money(total) + NurMarketKassa.AvaloniaHost.Services.DebtPaymentFlow.CheckingSuffix(checkingCount) + ")",
            T($" · клиентов: {all.Count} · чеков в долг: {checks} · самый старый долг с {oldest:dd.MM.yyyy} ({Days(oldest)})",
                $" · кардарлар: {all.Count} · карыз чектер: {checks} · эң эски карыз {oldest:dd.MM.yyyy} баштап ({Days(oldest)})",
                $" · customers: {all.Count} · receipts on credit: {checks} · oldest debt since {oldest:dd.MM.yyyy} ({Days(oldest)})",
                $" · müşteri: {all.Count} · veresiye fiş: {checks} · en eski borç {oldest:dd.MM.yyyy} ({Days(oldest)})",
                $" · mijozlar: {all.Count} · qarzga cheklar: {checks} · eng eski qarz {oldest:dd.MM.yyyy} dan ({Days(oldest)})")
            + (CoverageNote() is { } coverage ? " · " + coverage : "")); // 2026-12-23 (аудит владельца №8): неполный итог подписан, а не молча меньше

        // Давность: до 7 дней, 8–30, больше 30 — по остатку долга.
        var sales = all.SelectMany(d => d.Sales).ToList();
        _aging.IsVisible = FullDebts; // 2026-12-03: разбивка по давности — часть полного пакета долгов
        if (FullDebts)
        {
        // 2026-12-24 (аудит владельца №9, п. 4): давность — в копейках decimal, как итог «Вам должны» (сумма чипов сходится с итогом)
        AddAging(T("до 7 дней", "7 күнгө чейин", "up to 7 days", "7 güne kadar", "7 kungacha"), AgingSum(sales, 0, 7), "BrushSuccess");
        AddAging(T("8–30 дней", "8–30 күн", "8–30 days", "8–30 gün", "8–30 kun"), AgingSum(sales, 8, 30), "BrushWarning");
        AddAging(T("больше 30 дней", "30 күндөн ашык", "over 30 days", "30 günden fazla", "30 kundan ortiq"), AgingSum(sales, 31, int.MaxValue), "BrushDanger", overdue: true);
        }

        var query = (_search.Text ?? "").Trim();
        var digits = new string(query.Where(char.IsDigit).ToArray());
        IEnumerable<Debtor> shown = all.Where(d => query.Length == 0
            || SearchMatch.Matches(query, d.Name) // 2026-10-29: единый поиск
            || (digits.Length >= 3 && new string(d.Phone.Where(char.IsDigit).ToArray()).Contains(digits, StringComparison.Ordinal)));
        shown = _sort == "age" ? shown.OrderBy(d => d.Oldest) : shown.OrderByDescending(d => d.Total);
        // 2026-10-31: список заменяется целиком, но положение прокрутки сохраняется (раскрытие чеков, постепенное уточнение сумм).
        var keep = ReferenceEquals(_scroll.Content, _items) ? _scroll.Offset : default;
        UseCards(true);
        var shownAll = shown.ToList();
        // 2026-12-24 (аудит владельца №11, п. 10): сверх 300 — кнопка «Показать ещё» в конце списка (по 300), а не только поиск
        var page = shownAll.Take(_shownLimit).Cast<object>().ToList();
        if (shownAll.Count > _shownLimit)
            page.Add(new ShowMoreItem(Math.Min(MaxCards, shownAll.Count - _shownLimit)));
        _items.ItemsSource = page;
        // 2026-12-24 (аудит владельца №9, п. 5): список обрезан — подпись «показаны первые 300 из N», а не молча (итог сверху — по всем)
        if (NurMarketKassa.Services.OwnerReportRules.DebtorsShownNote(shownAll.Count, Math.Min(_shownLimit, shownAll.Count)) is { } shownNote)
        {
            _summary.Inlines!.Add(new Avalonia.Controls.Documents.Run(" · " + shownNote));
            Avalonia.Automation.AutomationProperties.SetName(_summary, Avalonia.Automation.AutomationProperties.GetName(_summary) + " · " + shownNote);
        }
        if (keep.Y > 0.5)
            Dispatcher.UIThread.Post(() => _scroll.Offset = keep, DispatcherPriority.Loaded);
    }

    /// <summary>2026-10-18, этап О4 (аудит «Долги», правило 4): чип давности — с обычной рамкой и цветной точкой, текст цветом
    /// текста; красным — только сумма просрочки «больше 30 дней» (и только если она есть). Раньше рамка и текст всех трёх
    /// чипов были зелёным / оранжевым / красным.</summary>
    /// <summary>2026-12-24 (аудит владельца №9, п. 4): сумма остатков долга за дни давности [minDays; maxDays] — в копейках decimal, как итог «Вам должны».</summary>
    internal static decimal AgingSum(IEnumerable<DebtSale> sales, int minDays, int maxDays) =>
        sales.Where(s => AgeDays(s.At) >= minDays && AgeDays(s.At) <= maxDays).Sum(s => s.Left);

    private void AddAging(string label, decimal amount, string brush, bool overdue = false)
    {
        var pill = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 6), BorderThickness = new Thickness(1) };
        Use(pill, Border.BackgroundProperty, "BrushPanel");
        Use(pill, Border.BorderBrushProperty, "BrushBorder");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        Use(dot, Avalonia.Controls.Shapes.Shape.FillProperty, brush);
        row.Children.Add(dot);
        var text = Font(new TextBlock { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }, "NurFontSmall");
        Use(text, TextBlock.ForegroundProperty, "BrushText");
        text.Inlines!.Add(new Avalonia.Controls.Documents.Run(label + ": "));
        var sum = new Avalonia.Controls.Documents.Run(Money(amount));
        if (overdue && amount > 0.005m)
            sum.Bind(Avalonia.Controls.Documents.TextElement.ForegroundProperty, sum.GetResourceObservable("BrushDanger"));
        text.Inlines.Add(sum);
        row.Children.Add(text);
        pill.Child = row;
        _aging.Children.Add(pill);
    }

    /// <summary>2026-10-18, этап О4: строка итога; вторая часть (сумма долга) — красным.</summary>
    /// <summary>2026-12-24 (аудит владельца №9, п. 5): больше карточек клиентов не рисуем (разметка сотен карточек тормозит) — остальные через поиск.</summary>
    internal const int MaxCards = 300;

    /// <summary>2026-12-24 (аудит владельца №11, п. 10): сколько карточек показано сейчас (растёт по «Показать ещё» на <see cref="MaxCards"/>).</summary>
    private int _shownLimit = MaxCards;

    /// <summary>2026-12-24 (аудит владельца №11, п. 10): элемент «Показать ещё N» в конце списка должников.</summary>
    internal sealed record ShowMoreItem(int Next);

    internal static string ShowMoreText(int next) => T($"Показать ещё {MoneyText.Count(next)}", $"Дагы {MoneyText.Count(next)} көрсөтүү", $"Show {MoneyText.Count(next)} more",
        $"{MoneyText.Count(next)} tane daha göster", $"Yana {MoneyText.Count(next)} tasini ko'rsatish");

    private Control BuildShowMore(ShowMoreItem item)
    {
        var button = new Button
        {
            Name = "DebtsShowMoreButton",
            Content = ShowMoreText(item.Next),
            MinHeight = 44,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 12),
        };
        button.Classes.Add("sec-outline");
        button.Click += (_, _) =>
        {
            _shownLimit += MaxCards;
            Render();
        };
        return button;
    }

    private void SetSummary(string text, string? debt = null, string? tail = null)
    {
        // 2026-10-18, живая проверка: строка итога видна в UIA (диктор, автоматизация).
        Avalonia.Automation.AutomationProperties.SetName(_summary, text + (debt ?? "") + (tail ?? ""));
        var inlines = _summary.Inlines!;
        inlines.Clear();
        inlines.Add(new Avalonia.Controls.Documents.Run(text));
        if (debt is null)
            return;
        var sum = new Avalonia.Controls.Documents.Run(debt) { FontWeight = FontWeight.Bold };
        sum.Bind(Avalonia.Controls.Documents.TextElement.ForegroundProperty, sum.GetResourceObservable("BrushDanger"));
        inlines.Add(sum);
        if (tail is not null)
            inlines.Add(new Avalonia.Controls.Documents.Run(tail));
    }

    private Control BuildCard(Debtor d)
    {
        var card = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(16, 12), Cursor = new Cursor(StandardCursorType.Hand), Margin = new Thickness(0, 0, 0, 10) }; // 2026-10-31: отступ между карточками (у виртуализированного списка нет Spacing)
        Use(card, Border.BackgroundProperty, "BrushPanel");
        // 2026-10-18, этап О4 (аудит «Долги»): рамка — обычная у всех; давность видна в строке «долг с … (N дн.)», сумма — красным.
        Use(card, Border.BorderBrushProperty, "BrushBorder");
        var body = new StackPanel { Spacing = 6 };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var who = new StackPanel { Spacing = 2 };
        var name = Font(new TextBlock { Text = d.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, "NurFontLine");
        Use(name, TextBlock.ForegroundProperty, "BrushText");
        // 2026-12-28, владелец: «поделиться долгом нужно рядом с клиентом» — значок сразу справа от имени; номер не обязателен.
        if (FullDebts && d.ClientId.Length > 0 && d.Total > 0.005)
        {
            var share = new NurMarketKassa.AvaloniaHost.Services.DebtShareButton();
            share.Update(d.ClientId, d.Name, d.Phone);
            who.Children.Add(new NurMarketKassa.AvaloniaHost.Services.NameWithIconPanel { Children = { name, share } });
        }
        else
            who.Children.Add(name);
        var meta = new ThemedText("NurFontCaption")
        {
            Text = string.Join(" · ", new[]
            {
                d.Phone,
                // 2026-10-24 (приёмка, ПР-1b): считаются те же строки, что «чеков в долг» окна «Принять оплату» (чеки с остатком и сделки без продажи)
                T($"чеков: {d.Sales.Count}", $"чектер: {d.Sales.Count}", $"receipts: {d.Sales.Count}", $"fiş: {d.Sales.Count}", $"cheklar: {d.Sales.Count}"),
                T($"долг с {d.Oldest:dd.MM.yyyy} ({Days(d.Oldest)})", $"карыз {d.Oldest:dd.MM.yyyy} баштап ({Days(d.Oldest)})", $"owing since {d.Oldest:dd.MM.yyyy} ({Days(d.Oldest)})",
                    $"{d.Oldest:dd.MM.yyyy} tarihinden beri ({Days(d.Oldest)})", $"{d.Oldest:dd.MM.yyyy} dan beri ({Days(d.Oldest)})"),
            }.Where(x => !string.IsNullOrWhiteSpace(x))),
            TextWrapping = TextWrapping.Wrap,
        };
        Use(meta, TextBlock.ForegroundProperty, "BrushTextSoft");
        who.Children.Add(meta);
        head.Children.Add(who);
        var expanded = _expanded.Contains(d.ClientId + d.Name);
        // 2026-10-18, доводка О4: «Чеки в долг (N)» — маленькой кнопкой-обводкой под строкой клиента (не отдельной строкой карточки);
        // нажатие на любое место карточки тоже раскрывает чеки, как сказано в подсказке сверху.
        var more = new Button
        {
            Content = expanded ? T("▴ Скрыть чеки", "▴ Чектерди жашыруу", "▴ Hide receipts", "▴ Fişleri gizle", "▴ Cheklarni yashirish")
                : T($"▾ Чеки в долг ({d.Sales.Count})", $"▾ Карыз чектер ({d.Sales.Count})", $"▾ Receipts on credit ({d.Sales.Count})",
                    $"▾ Veresiye fişler ({d.Sales.Count})", $"▾ Qarzga cheklar ({d.Sales.Count})"),
            Height = 44, MinHeight = 44, Padding = new Thickness(12, 0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), // 2026-11-06: В6 цель нажатия 40 (было 28)
            HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 0),
            Focusable = false,
        };
        Font(more, "NurFontMicro");
        more.Classes.Add("sec-outline");
        Avalonia.Automation.AutomationProperties.SetName(more, more.Content as string);
        more.Click += (_, e) =>
        {
            e.Handled = true;
            var key = d.ClientId + d.Name;
            if (!_expanded.Remove(key))
                _expanded.Add(key);
            Render();
        };
        who.Children.Add(more);
        var right = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        var sum = new TextBlock
        {
            // 2026-10-18, девятый круг: по части чеков точный остаток не получен — «уточняется».
            Text = Money(d.Total) + (d.Checking ? " · " + T("уточняется", "такталууда", "being checked", "kontrol ediliyor", "aniqlanmoqda") : ""),
            FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Right,
        };
        Font(sum, "NurFontAmount");
        // 2026-10-21 (пакет 4, п. 93; аудит: «много красного»): сумма карточки — цветом текста; красная — только у просроченного
        // долга (старше 30 дней, как красный чип «больше 30 дней» сверху). Расчёт суммы не менялся.
        // 2026-11-06: В6 Д4-42 — цвет суммы = цвет её корзины (до 7 дней — зелёная точка, 8–30 — оранжевая, больше 30 — красная, как чипы сверху); сама сумма — цветом текста.
        Use(sum, TextBlock.ForegroundProperty, "BrushText");
        var ageDays = AgeDays(d.Oldest);
        var ageDot = new Avalonia.Controls.Shapes.Ellipse { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        Use(ageDot, Avalonia.Controls.Shapes.Shape.FillProperty, ageDays > 30 ? "BrushDanger" : ageDays > 7 ? "BrushWarning" : "BrushSuccess");
        var sumRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        ageDot.IsVisible = FullDebts; // 2026-12-03: цвет давности — вместе с разбивкой по давности (полный пакет)
        sumRow.Children.Add(ageDot);
        sumRow.Children.Add(sum);
        right.Children.Add(sumRow);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        // 2026-11-08, владелец: «Нужно вернуть кнопку WA» — кнопка «WA» (значок WhatsApp) у каждого должника; без номера — неактивна, причина в подсказке
        // и короткой строкой под кнопками (раньше вместо неё стоял только серый текст, а «Напомнить в WhatsApp» не было видно у клиентов без номера в формате +996).
        if (FullDebts) // 2026-12-03: напоминания должникам — только с полным пакетом долгов
        {
            var wa = new NurMarketKassa.AvaloniaHost.Services.DebtWhatsAppButton();
            wa.Update(d.ClientId, d.Name, d.Phone, d.Total, d.Oldest);
            buttons.Children.Add(wa);
        }
        TextBlock? why = null;
        if (FullDebts && (d.ClientId.Length == 0 || DebtWhatsAppLink.NormalizePhone(d.Phone) is null))
        {
            // 2026-10-18, этап О4 (аудит «Долги»): было непонятно, почему напоминания нет у всех — маленькая серая причина (подробно — в подсказке).
            why = new TextBlock
            {
                Text = NoPhoneShort(d), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right,
                MaxWidth = 280, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0),
            };
            Font(why, "NurFontMicro");
            Use(why, TextBlock.ForegroundProperty, "BrushTextSoft");
            ToolTip.SetTip(why, NoWhatsAppReason(d));
            Avalonia.Automation.AutomationProperties.SetName(why, NoWhatsAppReason(d));
        }
        // 2026-11-01: по решению владельца — одна главная кнопка на экран (решение 18.10 «жёлтая в каждой карточке» отменено).
        // Список долгов — много одинаковых действий, главной (жёлтой) на этом экране нет: в строке клиента «Принять оплату» — вторичная
        // nur-secondary (обводка, жирный текст, 36 px, цвет текста темы на панели — контраст ≥ 4,5:1). Показ — только в программе
        // владельца и только у долга с клиентом (без клиента сервер не знает, чей долг гасить). WhatsApp — обводкой рядом.
        if (AppMode.IsOwner && d.ClientId.Length > 0)
        {
            var pay = UiKit.Ghost(this, T("Принять оплату", "Төлөм кабыл алуу", "Accept payment", "Ödeme al", "To'lov qabul qilish"));
            // 2026-11-06: В6 Д4-42 — «Принять оплату» залита тёмным (стиль active у sec-chip), а не обводкой наравне с WhatsApp; жёлтой не делаем — по решению 01.11 жёлтая на экране одна.
            pay.Classes.Remove("sec-outline");
            pay.Classes.Add("sec-chip");
            UiKit.SetActive(pay, true);
            OwnerSizing.ControlHeight(pay, exact: true); // 2026-12-25 (волна 2, п. 4): высота по токену NurHeightControl, а не числом (было 44 / 40)
            pay.MinWidth = 0;
            Font(pay, "NurFontSmall");
            pay.FontWeight = FontWeight.Bold;
            pay.Padding = new Thickness(14, 0);
            pay.Margin = new Thickness(6, 0, 0, 0);
            Avalonia.Automation.AutomationProperties.SetName(pay, (pay.Content as string) + " — " + d.Name);
            pay.Click += async (_, e) =>
            {
                e.Handled = true;
                var dialog = new AcceptDebtPaymentWindow(d.ClientId, d.Name, d.Phone);
                if (TopLevel.GetTopLevel(this) is Window owner)
                {
                    await dialog.ShowDialog(owner).ConfigureAwait(true);
                    // 2026-10-18, восьмой круг (п.10): оплата принята — карточка клиента сразу, без паузы общей рассылки.
                    if (dialog.Paid)
                    {
                        try
                        {
                            await ReloadClientAsync(d.ClientId).ConfigureAwait(true);
                        }
                        catch (Exception ex)
                        {
                            PosLogger.Log($"Долги клиентов: карточка {d.ClientId} после оплаты не перечитана ({ex.Message}).", "WARNING");
                        }
                    }
                }
                else
                    dialog.Show();
            };
            buttons.Children.Add(pay);
        }
        // 2026-11-10, владелец: «возврат добавь в клиентов которые брали в долг» — «Возврат» у должника: окно возврата со списком ЕГО чеков (статус «Долговой»);
        // у каждого чека в раскрытой таблице — своя кнопка «Возврат». После возврата карточка клиента перечитывается (долг пересчитывает сервер).
        if (d.ClientId.Length > 0 && d.Sales.Any(s => !s.Id.StartsWith("deal:", StringComparison.Ordinal)) && ReturnSaleLauncher.CanReturn())
        {
            var ret = UiKit.Ghost(this, ReturnSaleLauncher.ButtonText);
            OwnerSizing.ControlHeight(ret, exact: true); // 2026-12-25 (волна 2, п. 4): высота по токену NurHeightControl, а не числом (было 44 / 40)
            ret.MinWidth = 0;
            Font(ret, "NurFontSmall");
            ret.Padding = new Thickness(12, 0);
            ret.Margin = new Thickness(6, 0, 0, 0);
            Avalonia.Automation.AutomationProperties.SetName(ret, ReturnSaleLauncher.ButtonText + " — " + d.Name);
            ret.Click += async (_, e) =>
            {
                e.Handled = true;
                await OpenReturnAsync(d, null, null).ConfigureAwait(true);
            };
            buttons.Children.Add(ret);
        }
        right.Children.Add(buttons);
        if (why is not null)
            right.Children.Add(why);
        Grid.SetColumn(right, 1);
        head.Children.Add(right);
        body.Children.Add(head);

        if (expanded)
            body.Children.Add(BuildSalesTable(d));
        card.Child = body;
        card.PointerPressed += (_, e) =>
        {
            if (e.Handled)
                return;
            var key = d.ClientId + d.Name;
            if (!_expanded.Remove(key))
                _expanded.Add(key);
            Render();
        };
        return card;
    }

    /// <summary>2026-11-10: окно возврата для должника (его чеки, статус «Долговой») или сразу с чеком <paramref name="saleId"/>; после — карточка клиента с сервера.</summary>
    private async Task OpenReturnAsync(Debtor d, string? saleId, string? number)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;
        var opened = await ReturnSaleLauncher.OpenAsync(owner, saleId, number, clientId: d.ClientId, clientName: d.Name,
            status: SaleListFilter.StatusKind.Debt).ConfigureAwait(true);
        if (!opened || d.ClientId.Length == 0)
            return;
        try
        {
            await ReloadClientAsync(d.ClientId).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Долги клиентов: карточка {d.ClientId} после возврата не перечитана ({ex.Message}).", "WARNING");
        }
    }

    private Control BuildSalesTable(Debtor d)
    {
        var canReturn = d.ClientId.Length > 0 && ReturnSaleLauncher.CanReturn(); // 2026-11-10: колонка «Возврат» у каждого чека в долг
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(canReturn ? "Auto,Auto,*,Auto,Auto,Auto,Auto" : "Auto,Auto,*,Auto,Auto,Auto"), Margin = new Thickness(0, 6, 0, 0) };
        var row = 0;
        void Cell(string text, int col, bool head = false, string brush = "BrushText", bool right = false, bool wrap = false)
        {
            var t = new TextBlock
            {
                Text = text, FontWeight = head ? FontWeight.SemiBold : FontWeight.Normal,
                Margin = new Thickness(col == 0 ? 0 : 14, 3, 0, 3), TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
                TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, // 2026-10-23 (В-3): пометка «похоже на двойную запись» длинная — переносится
                HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            };
            Font(t, head ? "NurFontMicro" : "NurFontSmall");
            Use(t, TextBlock.ForegroundProperty, head ? "BrushTextSoft" : brush);
            Grid.SetRow(t, row);
            Grid.SetColumn(t, col);
            grid.Children.Add(t);
        }
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Cell(T("Дата", "Күнү", "Date", "Tarih", "Sana"), 0, head: true);
        Cell(T("Чек", "Чек", "Receipt", "Fiş", "Chek"), 1, head: true);
        Cell(T("Товар · кассир", "Товар · кассир", "Item · cashier", "Ürün · kasiyer", "Mahsulot · kassir"), 2, head: true);
        Cell(T("Сумма чека", "Чектин суммасы", "Receipt total", "Fiş tutarı", "Chek summasi"), 3, head: true, right: true);
        Cell(T("Внесено", "Төлөндү", "Paid", "Ödenen", "To'langan"), 4, head: true, right: true);
        Cell(T("Остаток", "Калдык", "Left", "Kalan", "Qoldiq"), 5, head: true, right: true);
        foreach (var s in d.Sales.OrderBy(s => s.At))
        {
            row++;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Cell($"{s.At:dd.MM.yyyy HH:mm}", 0);
            Cell(s.Number.Length > 0 ? "№" + s.Number : "—", 1);
            // 2026-10-23 (аудит, круг 8, В-3): «похоже на двойную запись» — пометка жёлтым.
            // 2026-10-24 (приёмка, ПР-1): сумма в долг входит (как на сервере) — остаток показываем, пометка остаётся жёлтой.
            if (s.Duplicate)
                Cell(s.Item, 2, brush: "BrushWarning", wrap: true);
            else
                Cell(string.Join(" · ", new[] { s.Item, s.Cashier }.Where(x => !string.IsNullOrWhiteSpace(x))), 2, brush: "BrushTextSoft");
            Cell(Money(s.Total), 3, right: true);
            Cell(Money(s.Paid), 4, brush: "BrushTextSoft", right: true);
            // 2026-10-21 (пакет 4, п. 93): остаток чека — цветом текста, красный — только у чека старше 30 дней.
            Cell(Money(s.Left) + (s.Checking ? " · " + T("уточняется", "такталууда", "being checked", "kontrol ediliyor", "aniqlanmoqda") : ""), 5,
                brush: s.Checking ? "BrushWarning" : AgeDays(s.At) > 30 ? "BrushDanger" : "BrushText", right: true);
            // 2026-11-10: «Возврат» по этому чеку (долг без продажи — «deal:…» — вернуть нечего).
            if (canReturn && s.Id.Length > 0 && !s.Id.StartsWith("deal:", StringComparison.Ordinal))
            {
                var sale = s;
                var ret = UiKit.Ghost(this, ReturnSaleLauncher.ButtonText);
                OwnerSizing.CompactHeight(ret); // 2026-12-25 (волна 2, п. 4): кнопка в строке таблицы — токен NurHeightCompact (было 36 числом)
                ret.MinWidth = 0;
                Font(ret, "NurFontCaption");
                ret.Padding = new Thickness(10, 0);
                ret.Margin = new Thickness(14, 2, 0, 2);
                Avalonia.Automation.AutomationProperties.SetName(ret, ReturnSaleLauncher.ButtonText + " — №" + sale.Number);
                ret.Click += async (_, e) =>
                {
                    e.Handled = true;
                    await OpenReturnAsync(d, sale.Id, sale.Number.Length > 0 ? sale.Number : null).ConfigureAwait(true);
                };
                Grid.SetRow(ret, row);
                Grid.SetColumn(ret, 6);
                grid.Children.Add(ret);
            }
        }
        return grid;
    }

    /// <summary>2026-10-18, этап О4: коротко в строке клиента, почему нет напоминания.</summary>
    private static string NoPhoneShort(Debtor d) => d.ClientId.Length == 0
        ? T("Чек без клиента — напомнить некому", "Кардарсыз чек — эскертүүчү жок", "Receipt without a customer", "Müşterisiz fiş", "Mijozsiz chek")
        : string.IsNullOrWhiteSpace(d.Phone)
            ? T("Нет телефона — WhatsApp недоступен", "Телефону жок — WhatsApp жеткиликсиз", "No phone — WhatsApp unavailable", "Telefon yok — WhatsApp kullanılamaz", "Telefon yo'q — WhatsApp mavjud emas")
            : T("Номер не для WhatsApp", "WhatsApp үчүн номер эмес", "Not a WhatsApp number", "WhatsApp numarası değil", "WhatsApp raqami emas");

    /// <summary>2026-10-18, этап О4: подсказка у выключенной кнопки «Напомнить в WhatsApp».</summary>
    private static string NoWhatsAppReason(Debtor d) => d.ClientId.Length == 0
        ? T("Долг записан без клиента — напомнить некому.", "Карыз кардарсыз жазылган — эскертүүчү эч ким жок.", "The debt was recorded without a customer — there is no one to remind.",
            "Borç müşterisiz kaydedilmiş — hatırlatılacak kimse yok.", "Qarz mijozsiz yozilgan — eslatadigan hech kim yo'q.")
        : string.IsNullOrWhiteSpace(d.Phone)
            ? T("У клиента нет телефона. Добавьте номер в разделе «Клиенты» — появится напоминание в WhatsApp.", "Кардардын телефону жок. «Кардарлар» бөлүмүнө номер кошуңуз — WhatsApp'та эскертүү пайда болот.",
                "The customer has no phone. Add a number in “Customers” and the WhatsApp reminder will appear.", "Müşterinin telefonu yok. «Müşteriler» bölümünde numara ekleyin — WhatsApp hatırlatması açılır.",
                "Mijozning telefoni yo'q. «Mijozlar» bo'limida raqam qo'shing — WhatsApp eslatmasi paydo bo'ladi.")
            : T("Номер клиента не похож на номер Кыргызстана (+996) — WhatsApp не откроется. Исправьте его в разделе «Клиенты».", "Кардардын номери Кыргызстандын номерине (+996) окшобойт — WhatsApp ачылбайт. Аны «Кардарлар» бөлүмүндө оңдоңуз.",
                "The customer's number doesn't look like a Kyrgyzstan number (+996) — WhatsApp won't open. Fix it in “Customers”.", "Müşterinin numarası Kırgızistan numarasına (+996) benzemiyor — WhatsApp açılmaz. «Müşteriler» bölümünde düzeltin.",
                "Mijoz raqami Qirg'iziston raqamiga (+996) o'xshamaydi — WhatsApp ochilmaydi. Uni «Mijozlar» bo'limida tuzating.");

    internal static int AgeDays(DateTime at) => Math.Max(0, (int)(NurMarketKassa.Services.ServerClock.Today - at.Date).TotalDays); // 2026-12-24 (аудит владельца №12, п. 10): по часам сервера (ServerClock), а не ПК

    internal static string Days(DateTime at)
    {
        var n = AgeDays(at);
        return n == 0
            ? T("сегодня", "бүгүн", "today", "bugün", "bugun")
            : T($"{n} дн.", $"{n} күн", n == 1 ? "1 day" : $"{n} days", $"{n} gün", $"{n} kun");
    }

    // 2026-12-24 (независимый аудит владельца №10, п. 8): общий формат MoneyText (как «Сводка», «Финансы»), а не свой N2 ru-RU; копейки в долгах остаются
    internal static string Money(double v) => NurMarketKassa.Services.MoneyText.Som(v);

    /// <summary>2026-12-23 (аудит владельца №8): деньги долга — decimal.</summary>
    internal static string Money(decimal v) => NurMarketKassa.Services.MoneyText.Som(v);

    /// <summary>2026-12-23 (аудит владельца №8): остаток строки долга (double из JSON) → копейки decimal.</summary>
    internal static decimal Cents(double v) => Math.Round(NurMarketKassa.Services.OwnerJsonMoney.FromDouble(v), 2, MidpointRounding.AwayFromZero);

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number
            ? v.ToString() : null;

    /// <summary>2026-12-24 (аудит владельца №9, п. 1): общий разбор денег OwnerJsonMoney — NumberStyles.Any считал запятую разделителем тысяч («450,5» → 4505).</summary>
    // 2026-12-24 (аудит владельца №12, п. 9): decimal без перевода в double — деньги «Долгов» одного типа
    internal static decimal? Num(JsonElement e, string name) => NurMarketKassa.Services.OwnerJsonMoney.NumOrNull(e, name);

    /// <summary>2026-12-24 (аудит владельца №9, п. 6): размер шрифта — привязка к ресурсу темы (TextBlock или кнопка).</summary>
    private static T Font<T>(T control, string key) where T : Control
    {
        var property = control is Avalonia.Controls.Primitives.TemplatedControl ? Avalonia.Controls.Primitives.TemplatedControl.FontSizeProperty : TextBlock.FontSizeProperty;
        control.Bind(property, control.GetResourceObservable(key, v => v is double d ? d : 14d));
        return control;
    }

    private void Use(AvaloniaObject target, AvaloniaProperty property, string key) =>
        target.Bind(property, (target is Control own ? own : this).GetResourceObservable(key));
}
