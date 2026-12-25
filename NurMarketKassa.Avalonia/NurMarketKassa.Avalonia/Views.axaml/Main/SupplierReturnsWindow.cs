using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-10-05, владелец: «возврат для поставщиков тоже добавь». Раздел программы владельца «Возвраты поставщикам»:
/// список возвратов товара поставщику (сервер NurCRM, GET api/main/suppliers/returns/ — те же, что на сайте) с периодом,
/// поиском и итогом; «Новый возврат» — поставщик, по приходу (видно, сколько ещё можно вернуть) или со склада, количество,
/// причина (брак, излишек, ошибка поставки, просрочка, другое) и что делать с деньгами: вернуть в кассу, уменьшить долг
/// поставщику или только списать со склада (POST api/main/suppliers/{id}/returns/ — тот же запрос, что у сайта).
/// Склад и долг поставщику меняет сервер.</summary>
public sealed class SupplierReturnsWindow : Window, IOwnerSection
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private readonly NurMarketApiClient _api;
    // 2026-10-20, этап О9б: + строка плиток (KpiTileGrid) между инструментами и списком.
    private readonly Grid _root = new() { Margin = new Thickness(24, 16, 24, 24), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,*") };
    private readonly TextBlock _title = new() { FontSize = 22, FontWeight = FontWeight.Bold };
    private readonly StackPanel _periods = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly TextBox _search;
    // 2026-10-20, этап О9б: строка состояния — только «Загружаю…» и ошибка (обычным текстом); итоги — плитками.
    private readonly TextBlock _summary = new() { FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
    private readonly NurMarketKassa.AvaloniaHost.Views.Controls.KpiTileGrid _kpi = new() { MinTileWidth = 190, Spacing = 8, Margin = new Thickness(0, 0, 0, 14), IsVisible = false };
    private readonly StackPanel _list = new() { Spacing = 10 };
    private readonly HashSet<string> _expanded = new();
    private string _period = "month";
    private int _loadGen;

    internal static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    internal static string ReasonName(string reason) => reason switch
    {
        "defect" => T("Брак", "Бузук", "Defect", "Kusurlu", "Brak"),
        "surplus" => T("Излишек", "Ашыкча", "Surplus", "Fazla", "Ortiqcha"),
        "wrong_item" => T("Ошибка поставки", "Жеткирүүдөгү ката", "Wrong item delivered", "Yanlış teslimat", "Yetkazishdagi xato"),
        "expired" => T("Просрочка", "Мөөнөтү өткөн", "Expired", "Süresi geçmiş", "Muddati o'tgan"),
        _ => T("Другое", "Башка", "Other", "Diğer", "Boshqa"),
    };

    internal static string CompensationName(string compensation) => compensation switch
    {
        "cash" => T("Деньги вернули в кассу", "Акча кассага кайтарылды", "Money returned to the till", "Para kasaya iade edildi", "Pul kassaga qaytarildi"),
        "debt_offset" => T("Уменьшен долг поставщику", "Жеткирүүчүгө карыз азайды", "Debt to the supplier reduced", "Tedarikçiye borç azaldı", "Yetkazib beruvchiga qarz kamaydi"),
        _ => T("Только списано со склада", "Кампадан гана чыгарылды", "Written off the stock only", "Yalnızca stoktan düşüldü", "Faqat ombordan chiqarildi"),
    };

    public SupplierReturnsWindow()
    {
        _api = App.GetRequiredService<NurMarketApiClient>();
        Title = T("Возвраты поставщикам", "Жеткирүүчүлөргө кайтаруулар", "Returns to suppliers", "Tedarikçiye iadeler", "Yetkazib beruvchilarga qaytarishlar");
        Width = 1100;
        Height = 800;
        Use(this, BackgroundProperty, "BrushWindowBackdrop");

        _title.Text = Title;
        Use(_title, TextBlock.ForegroundProperty, "BrushText");
        var hint = new ThemedText("NurFontCaption")
        {
            Text = T("Брак, излишек, ошибка поставки — товар уходит поставщику, остаток на складе уменьшается, деньги — в кассу или в счёт долга поставщику. Возвраты общие с сайтом NurCRM.",
                "Бузук, ашыкча, жеткирүүдөгү ката — товар жеткирүүчүгө кетет, кампадагы калдык азаят, акча — кассага же жеткирүүчүнүн карызынын эсебине. Кайтаруулар NurCRM сайты менен жалпы.",
                "Defects, surplus, wrong deliveries — goods go back to the supplier, stock goes down, money goes to the till or against the debt to the supplier. Returns are shared with the NurCRM website.",
                "Kusur, fazlalık, yanlış teslimat — ürün tedarikçiye gider, stok azalır, para kasaya ya da tedarikçi borcuna sayılır. İadeler NurCRM sitesiyle ortaktır.",
                "Brak, ortiqcha, yetkazishdagi xato — mahsulot yetkazib beruvchiga ketadi, ombordagi qoldiq kamayadi, pul kassaga yoki yetkazib beruvchi qarzi hisobiga o'tadi. Qaytarishlar NurCRM sayti bilan umumiy."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 12),
        };
        Use(hint, TextBlock.ForegroundProperty, "BrushTextSoft");

        var tools = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), Margin = new Thickness(0, 0, 0, 12) };
        BuildPeriods();
        // 2026-10-20, этап О9б (правило 2): период — сегменты в рамке (выбранный тёмно-синий), как в «Продажах» и «Прокате».
        var periodsSegment = UiKit.WithPeriodLabel(UiKit.Segment(_periods), _periodLabel);
        tools.Children.Add(periodsSegment);
        _search = UiKit.Search(this, T("Поиск: поставщик, товар, комментарий…", "Издөө: жеткирүүчү, товар, комментарий…", "Search: supplier, product, comment…", "Ara: tedarikçi, ürün, yorum…", "Qidirish: yetkazib beruvchi, mahsulot, izoh…"), 40);
        _search.Margin = new Thickness(12, 0, 0, 0);
        var searchTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        searchTimer.Tick += async (_, _) =>
        {
            searchTimer.Stop();
            await LoadAsync().ConfigureAwait(true);
        };
        _search.TextChanged += (_, _) =>
        {
            searchTimer.Stop();
            searchTimer.Start();
        };
        Grid.SetColumn(_search, 1);
        tools.Children.Add(_search);
        var refresh = UiKit.Ghost(this, T("Обновить", "Жаңыртуу", "Refresh", "Yenile", "Yangilash"));
        refresh.Margin = new Thickness(8, 0, 0, 0);
        refresh.Click += async (_, _) => await LoadAsync().ConfigureAwait(true);
        Grid.SetColumn(refresh, 2);
        tools.Children.Add(refresh);
        var create = UiKit.Primary(this, T("＋ Новый возврат", "＋ Жаңы кайтаруу", "＋ New return", "＋ Yeni iade", "＋ Yangi qaytarish"));
        create.Margin = new Thickness(8, 0, 0, 0);
        create.Click += async (_, _) =>
        {
            var dialog = new SupplierReturnDialog();
            if (await dialog.ShowDialog<bool>(this).ConfigureAwait(true))
                await LoadAsync().ConfigureAwait(true);
        };
        Grid.SetColumn(create, 3);
        tools.Children.Add(create);
        tools.Classes.Add("no-reflow");

        Use(_summary, TextBlock.ForegroundProperty, "BrushTextSoft");
        var scroll = new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetRow(hint, 1);
        Grid.SetRow(tools, 2);
        Grid.SetRow(_kpi, 3);
        Grid.SetRow(_summary, 4);
        Grid.SetRow(scroll, 5);
        _root.Children.Add(_title);
        _root.Children.Add(hint);
        _root.Children.Add(tools);
        _root.Children.Add(_kpi);
        _root.Children.Add(_summary);
        _root.Children.Add(scroll);
        Content = _root;

        // Узкий экран (телефон): поиск и кнопки — строкой ниже периода.
        NarrowLayout.Attach(this, 900, narrow =>
        {
            tools.ColumnDefinitions = new ColumnDefinitions(narrow ? "*,Auto,Auto" : "Auto,*,Auto,Auto");
            tools.RowDefinitions = narrow ? new RowDefinitions("Auto,8,Auto") : new RowDefinitions();
            Grid.SetColumnSpan(periodsSegment, narrow ? 3 : 1);
            Grid.SetRow(_search, narrow ? 2 : 0);
            Grid.SetColumn(_search, narrow ? 0 : 1);
            _search.Margin = new Thickness(narrow ? 0 : 12, 0, 0, 0);
            Grid.SetRow(refresh, narrow ? 2 : 0);
            Grid.SetColumn(refresh, narrow ? 1 : 2);
            Grid.SetRow(create, narrow ? 2 : 0);
            Grid.SetColumn(create, narrow ? 2 : 3);
        });

        // 2026-10-20, этап О9б: на 1024 (раздел ~950 точек) поиск — второй строкой во всю ширину: подсказка в нём обрезалась.
        if (!OperatingSystem.IsAndroid())
        {
            bool? twoRows = null;
            tools.SizeChanged += (_, e) =>
            {
                var two = e.NewSize.Width < 1200; // 2026-12-25: было 1060 — у периода стало 6 сегментов («Вчера», «3 месяца»), поиску в одной строке не хватало места
                if (twoRows == two)
                    return;
                twoRows = two;
                tools.RowDefinitions = two ? new RowDefinitions("Auto,Auto") : new RowDefinitions();
                Grid.SetRow(_search, two ? 1 : 0);
                Grid.SetColumn(_search, two ? 0 : 1);
                Grid.SetColumnSpan(_search, two ? 4 : 1);
                _search.Margin = two ? new Thickness(0, 10, 0, 0) : new Thickness(12, 0, 0, 0);
            };
        }

        _summary.Text = T("Загружаю возвраты…", "Кайтаруулар жүктөлүүдө…", "Loading returns…", "İadeler yükleniyor…", "Qaytarishlar yuklanmoqda…");
        Opened += async (_, _) => await LoadAsync().ConfigureAwait(true);
    }

    public void AsOwnerSection()
    {
        _title.IsVisible = false;
        _root.Margin = OwnerSectionLayout.Margin;
    }

    private void BuildPeriods()
    {
        _periods.Children.Clear();
        foreach (var (key, text) in new[]
                 {
                     // 2026-12-25 (сравнение с UMAG, п. 1): + «Вчера» и «3 месяца» — один набор периодов с «Приходами» и «Продажами»
                     ("today", T("Сегодня", "Бүгүн", "Today", "Bugün", "Bugun")), ("yesterday", T("Вчера", "Кечээ", "Yesterday", "Dün", "Kecha")),
                     ("week", T("Неделя", "Апта", "Week", "Hafta", "Hafta")), ("month", T("Месяц", "Ай", "Month", "Ay", "Oy")),
                     ("quarter", T("3 месяца", "3 ай", "3 months", "3 ay", "3 oy")), ("all", T("Всё время", "Бардык убакыт", "All time", "Tüm zamanlar", "Butun davr")),
                 })
        {
            var chip = UiKit.Seg(text, key == _period); // 2026-10-20, этап О9б: сегмент вместо отдельного чипа
            chip.Click += async (_, _) =>
            {
                _period = key;
                BuildPeriods();
                await LoadAsync().ConfigureAwait(true);
            };
            _periods.Children.Add(chip);
        }
        _periodLabel.Text = PeriodFrom() is { } from ? PeriodRange.Label(from, PeriodTo()) : ""; // 2026-12-24 (независимый аудит владельца №15, п. 6): «сегодня» по часам сервера, а не ПК
    }

    // 2026-10-20, проверка фильтров: общие правила периода (PeriodRange) и подпись дат рядом с сегментами.
    private readonly TextBlock _periodLabel = new();

    // 2026-12-24 (независимый аудит владельца №15, п. 6): «сегодня» по часам сервера, а не ПК
    private DateTime? PeriodFrom() => _period switch
    {
        "today" => ServerClock.Today,
        "yesterday" => ServerClock.Today.AddDays(-1),
        "week" => PeriodRange.WeekFrom(ServerClock.Today),
        "month" => PeriodRange.MonthFrom(ServerClock.Today),
        "quarter" => ServerClock.Today.AddDays(-89), // 2026-12-25: «3 месяца» — 90 дней включая сегодня, как в «Приходах»
        _ => (DateTime?)null,
    };

    /// <summary>2026-12-25: конец периода — сегодня, у «Вчера» — вчера (по часам сервера).</summary>
    private DateTime PeriodTo() => _period == "yesterday" ? ServerClock.Today.AddDays(-1) : ServerClock.Today;

    private async Task LoadAsync()
    {
        var gen = ++_loadGen;
        var query = new Dictionary<string, string> { ["page"] = "1", ["limit"] = "200" };
        var from = PeriodFrom();
        if (from is { } f)
        {
            query["date_from"] = f.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            query["date_to"] = PeriodTo().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); // 2026-12-24 (независимый аудит владельца №15, п. 6): «сегодня» по часам сервера, а не ПК
        }
        if ((_search.Text ?? "").Trim() is { Length: > 0 } search)
            query["search"] = search;
        try
        {
            // 2026-11-10 (правка/аннулирование 24 ч): признаки сервера — до показа карточек (кнопки «Редактировать/Удалить/История»); при признаке
            // просим и аннулированные (status=all) — они видны с плашкой «АННУЛИРОВАН» и не входят в итоги.
            await ReturnEditGate.WarmAsync(_api).ConfigureAwait(true);
            if (ReturnEditGate.FeatureOn(ReturnDocKind.Supplier))
                query["status"] = "all";
            var data = await _api.RequestAsync(HttpMethod.Get, "api/main/suppliers/returns/", null, query, CancellationToken.None, TimeSpan.FromSeconds(30)).ConfigureAwait(true);
            if (gen != _loadGen)
                return;
            var rows = data.ValueKind == JsonValueKind.Array ? data : data.TryGetProperty("results", out var r) ? r : default;
            var count = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("count", out var c) && c.TryGetInt32(out var n) ? n : rows.ValueKind == JsonValueKind.Array ? rows.GetArrayLength() : 0;
            // 2026-11-12 (аудит С-11): грузилась одна страница в 200 строк, а плитки и итоги считались по ней как по всему списку — дочитываем следующие страницы (до 3, 600 возвратов);
            // не поместилось — честная пометка «показаны первые N из M» и итоги по показанным
            var shownCount = rows.ValueKind == JsonValueKind.Array ? rows.GetArrayLength() : 0;
            if (rows.ValueKind == JsonValueKind.Array && count > shownCount)
            {
                var all = rows.EnumerateArray().Select(x => x.GetRawText()).ToList();
                for (var page = 2; page <= 3 && all.Count < count; page++)
                {
                    query["page"] = page.ToString(CultureInfo.InvariantCulture);
                    var more = await _api.RequestAsync(HttpMethod.Get, "api/main/suppliers/returns/", null, query, CancellationToken.None, TimeSpan.FromSeconds(30)).ConfigureAwait(true);
                    if (gen != _loadGen)
                        return;
                    var moreRows = more.ValueKind == JsonValueKind.Array ? more : more.ValueKind == JsonValueKind.Object && more.TryGetProperty("results", out var mr) ? mr : default;
                    if (moreRows.ValueKind != JsonValueKind.Array || moreRows.GetArrayLength() == 0)
                        break;
                    all.AddRange(moreRows.EnumerateArray().Select(x => x.GetRawText()));
                }
                if (all.Count > shownCount)
                {
                    rows = JsonDocument.Parse("[" + string.Join(",", all) + "]").RootElement;
                    shownCount = all.Count;
                }
            }
            var truncated = rows.ValueKind == JsonValueKind.Array && count > shownCount;
            _list.Children.Clear();
            _summary.IsVisible = false;
            if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() == 0)
            {
                // 2026-10-20, этап О9б: пусто — подсказкой по центру: что здесь будет и что нажать.
                _kpi.IsVisible = false;
                _list.Children.Add(SectionCards.Empty(this, (_search.Text ?? "").Trim().Length > 0
                    ? T("По этому запросу возвратов нет. Проверьте написание или выберите «Всё время».", "Бул сурам боюнча кайтаруу жок. Жазылышын текшериңиз же «Бардык убакыт» тандаңыз.",
                        "No returns match this search. Check the spelling or choose “All time”.", "Bu aramaya uyan iade yok. Yazımı kontrol edin veya «Tüm zamanlar»ı seçin.",
                        "Bu so'rov bo'yicha qaytarishlar yo'q. Yozilishini tekshiring yoki «Butun davr»ni tanlang.")
                    : T("Возвратов поставщикам за этот период нет. Брак, излишек или просрочку оформите кнопкой «＋ Новый возврат» — остаток уменьшится, деньги вернутся в кассу или в счёт долга поставщику.",
                        "Бул мезгилде жеткирүүчүлөргө кайтаруу жок. Бузук, ашыкча же мөөнөтү өткөн товарды «＋ Жаңы кайтаруу» баскычы менен тариздеңиз — калдык азаят, акча кассага же жеткирүүчүнүн карызынын эсебине кайтат.",
                        "No returns to suppliers for this period. Register defects, surplus or expired goods with “＋ New return” — stock goes down, money goes back to the till or against the debt to the supplier.",
                        "Bu dönemde tedarikçiye iade yok. Kusurlu, fazla veya süresi geçmiş ürünü «＋ Yeni iade» ile kaydedin — stok azalır, para kasaya ya da tedarikçi borcuna döner.",
                        "Bu davrda yetkazib beruvchilarga qaytarishlar yo'q. Brak, ortiqcha yoki muddati o'tgan mahsulotni «＋ Yangi qaytarish» tugmasi bilan rasmiylashtiring — qoldiq kamayadi, pul kassaga yoki yetkazib beruvchi qarzi hisobiga qaytadi.")));
                return;
            }
            // 2026-11-12 (аудит 12.11, Л-8/Д-13): «На сумму» раньше бралась из meta.total_amount сервера — при status=all она включала аннулированные, а «в кассу»
            // и «в счёт долга» считались без них (и в double — расхождение на копейку). Теперь все плитки — одним проходом по строкам, в decimal, без аннулированных.
            RenderKpi(KpiTotals(rows, truncated ? shownCount : count));
            if (truncated)
            {
                _summary.IsVisible = true;
                _summary.Text = T($"Показаны первые {shownCount} из {count} возвратов — итоги выше посчитаны по показанным. Сузьте период или найдите возврат поиском.",
                    $"{count} кайтаруунун алгачкы {shownCount} көрсөтүлдү — жогорудагы жыйынтыктар көрсөтүлгөндөр боюнча эсептелди. Мезгилди кыскартыңыз же кайтарууну издөө менен табыңыз.",
                    $"Showing the first {shownCount} of {count} returns — the totals above are for the shown ones. Narrow the period or find a return with search.",
                    $"{count} iadenin ilk {shownCount} tanesi gösteriliyor — yukarıdaki toplamlar gösterilenlere göredir. Dönemi daraltın veya iadeyi aramayla bulun.",
                    $"{count} ta qaytarishdan dastlabki {shownCount} tasi ko'rsatilgan — yuqoridagi jami ko'rsatilganlar bo'yicha. Davrni toraytiring yoki qaytarishni qidiruv bilan toping.");
            }
            // 2026-12-24 (независимый аудит владельца №15, п. 7): до 600 карточек строились одним циклом — окно подвисало на «Всё время». Теперь пачками по 50 с передышкой
            // интерфейсу между ними: карточки те же и в том же порядке, окно отвечает; пока строились, начали новую загрузку — старая молча останавливается.
            var built = 0;
            foreach (var row in rows.EnumerateArray())
            {
                _list.Children.Add(BuildCard(row));
                if (++built % 50 == 0)
                {
                    await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(static () => { }, Avalonia.Threading.DispatcherPriority.Background);
                    if (gen != _loadGen)
                        return;
                }
            }
            PosLogger.Log($"Возвраты поставщикам: {count} шт.", "INFO");
        }
        catch (Exception ex)
        {
            if (gen != _loadGen)
                return;
            // 2026-10-20: проверка фильтров — при ошибке под новым периодом оставались карточки прошлого.
            _list.Children.Clear();
            _kpi.IsVisible = false;
            _summary.IsVisible = true;
            _summary.Text = T("Не удалось загрузить: ", "Жүктөө мүмкүн болгон жок: ", "Couldn't load: ", "Yüklenemedi: ", "Yuklab bo'lmadi: ") + ServerTelegramBotApi.DescribeFields(ex);
            PosLogger.Log($"Возвраты поставщикам: не загружены ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>2026-10-20, этап О9б: итоги плитками (суммы не обрезаются — Viewbox в UiKit.Kpi): сколько возвратов, на какую сумму,
    /// сколько из них вернули деньгами в кассу и сколько ушло в счёт долга поставщику (по загруженным строкам).</summary>
    private void RenderKpi(SupplierReturnKpi k)
    {
        _kpi.Children.Clear();
        _kpi.Children.Add(UiKit.Kpi(T("Возвратов", "Кайтаруулар", "Returns", "İadeler", "Qaytarishlar"), k.Count.ToString(CultureInfo.InvariantCulture)));
        _kpi.Children.Add(UiKit.Kpi(T("На сумму", "Суммасы", "Total", "Toplam", "Jami summa"), Money(k.Total)));
        _kpi.Children.Add(UiKit.Kpi(T("Деньги вернули в кассу", "Кассага кайтарылды", "Money back to the till", "Kasaya iade edilen", "Kassaga qaytarildi"), Money(k.Cash)));
        _kpi.Children.Add(UiKit.Kpi(T("В счёт долга поставщику", "Карыздын эсебине", "Against the supplier debt", "Tedarikçi borcuna", "Qarz hisobiga") /* 2026-11-12 (UX): ky/uz короче — подпись в две строки сдвигала сумму плитки ниже соседних */, Money(k.Debt)));
        _kpi.IsVisible = true;
    }

    /// <summary>2026-11-12 (аудит 12.11, Л-8/Д-13): итоги плиток одним проходом по загруженным строкам, в decimal (копейки не теряются), без аннулированных.
    /// <paramref name="serverCount"/> — count сервера (при status=all — со всеми): в «Возвратов» — без аннулированных. «На сумму» = сумма действующих строк,
    /// при способах только «в кассу»/«в счёт долга» — ровно их сумма.</summary>
    public static SupplierReturnKpi KpiTotals(JsonElement rows, int serverCount)
    {
        string Comp(JsonElement x) => Str(x, "compensation") is { Length: > 0 } c ? c : Str(x, "compensation_type");
        decimal total = 0m, cash = 0m, debt = 0m;
        var voided = 0;
        if (rows.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in rows.EnumerateArray())
            {
                if (IsVoided(x))
                {
                    voided++;
                    continue;
                }
                var sum = Dec(x, "total_amount");
                total += sum;
                switch (Comp(x))
                {
                    case "cash": cash += sum; break;
                    case "debt_offset": debt += sum; break;
                }
            }
        }
        return new SupplierReturnKpi(Math.Max(0, serverCount - voided), total, cash, debt);
    }

    // 2026-12-24 (аудит владельца №13, п. 10): общий разборщик — NumberStyles.Number принимал запятую за тысячи («450,5» → 4505)
    internal static decimal Dec(JsonElement e, string name) => OwnerJsonMoney.Num(e, name);

    internal static string Money(decimal v) => v.ToString("N2", Ru) + " " + T("сом", "сом", "som", "som", "so'm");

    private Control BuildCard(JsonElement row)
    {
        var id = Str(row, "id");
        var card = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(16, 12), Cursor = new Cursor(StandardCursorType.Hand) };
        Use(card, Border.BackgroundProperty, "BrushPanel");
        Use(card, Border.BorderBrushProperty, "BrushBorder");
        var body = new StackPanel { Spacing = 6 };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var who = new StackPanel { Spacing = 3 };
        // 2026-10-20, этап О9б: поставщик и причина плашкой в одной строке; ниже — дата, что с деньгами, кто оформил.
        var nameRow = new WrapPanel();
        var name = new TextBlock { Text = Str(row, "supplier_name") is { Length: > 0 } s ? s : "—", FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        Use(name, TextBlock.ForegroundProperty, "BrushText");
        nameRow.Children.Add(name);
        nameRow.Children.Add(SectionCards.Pill(this, ReasonName(Str(row, "reason"))));
        var info = SupplierApiService.ParseReturn(row); // 2026-11-10: состояние правки/аннулирования по ответу сервера
        if (ReturnEditFlows.VoidedPill(this, info.EditState) is { } voided)
        {
            voided.Margin = new Thickness(8, 0, 0, 0);
            nameRow.Children.Add(voided);
        }
        who.Children.Add(nameRow);
        DateTime.TryParse(Str(row, "created_at"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var at);
        var meta = new ThemedText("NurFontCaption")
        {
            Text = string.Join(" · ", new[]
            {
                info.NumberDisplay.Length > 0 ? "№ " + info.NumberDisplay : "", // 2026-11-12 (UX): номер накладной в карточке — по нему её ищут в бумагах и называют в окне правки
                at == default ? "" : at.ToLocalTime().ToString("dd.MM.yyyy HH:mm", Ru),
                CompensationName(Str(row, "compensation") is { Length: > 0 } comp ? comp : Str(row, "compensation_type")),
                Str(row, "created_by_name"),
            }.Where(x => x.Length > 0)),
            TextWrapping = TextWrapping.Wrap,
        };
        Use(meta, TextBlock.ForegroundProperty, "BrushTextSoft");
        who.Children.Add(meta);
        if (Str(row, "comment") is { Length: > 0 } comment)
        {
            var note = new ThemedText("NurFontCaption") { Text = "«" + comment + "»", TextWrapping = TextWrapping.Wrap, FontStyle = FontStyle.Italic };
            Use(note, TextBlock.ForegroundProperty, "BrushTextSoft");
            who.Children.Add(note);
        }
        head.Children.Add(who);
        var sum = new TextBlock { Text = Money(Num(row, "total_amount")), FontSize = 17, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 0, 0) };
        sum.Classes.Add("num");
        Use(sum, TextBlock.ForegroundProperty, "BrushText");
        Grid.SetColumn(sum, 1);
        head.Children.Add(sum);
        body.Children.Add(head);

        var lines = row.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array ? items
            : row.TryGetProperty("lines", out var l) && l.ValueKind == JsonValueKind.Array ? l : default;
        var expanded = _expanded.Contains(id);
        // 2026-10-20, этап О9б: «Товары (N) ▾» цветом текста (был жёлтый на белом — не читался), состав — таблицей.
        var more = SectionCards.Toggle(this, expanded ? T("Скрыть товары ▴", "Товарларды жашыруу ▴", "Hide products ▴", "Ürünleri gizle ▴", "Mahsulotlarni yashirish ▴")
            : T($"Товары ({(lines.ValueKind == JsonValueKind.Array ? lines.GetArrayLength() : 0)}) ▾", $"Товарлар ({(lines.ValueKind == JsonValueKind.Array ? lines.GetArrayLength() : 0)}) ▾",
                $"Products ({(lines.ValueKind == JsonValueKind.Array ? lines.GetArrayLength() : 0)}) ▾", $"Ürünler ({(lines.ValueKind == JsonValueKind.Array ? lines.GetArrayLength() : 0)}) ▾",
                $"Mahsulotlar ({(lines.ValueKind == JsonValueKind.Array ? lines.GetArrayLength() : 0)}) ▾"));
        body.Children.Add(more);
        if (expanded && lines.ValueKind == JsonValueKind.Array)
        {
            var table = new List<(string, string, string, string)>();
            foreach (var line in lines.EnumerateArray())
            {
                var qty = Num(line, "qty");
                var price = Num(line, "purchase_price");
                table.Add((Str(line, "product_name"), $"{qty.ToString("0.###", Ru)} {Str(line, "unit")}".Trim(), Money(price),
                    Money(Num(line, "line_total") is > 0 and var lt ? lt : qty * price)));
            }
            body.Children.Add(SectionCards.LinesTable(this, table, T("Товар", "Товар", "Product", "Ürün", "Mahsulot"), T("Кол-во", "Саны", "Qty", "Adet", "Soni"),
                T("Цена закупки", "Сатып алуу баасы", "Purchase price", "Alış fiyatı", "Xarid narxi"), T("Сумма", "Суммасы", "Amount", "Tutar", "Summa")));
        }
        // 2026-11-05, жалоба владельца: у каждого возврата — «Печать накладной», PDF, Word, Excel (документ строится по данным сервера).
        body.Children.Add(SupplierReturnDocUi.Bar(this, () => SupplierApiService.ParseReturn(row)));
        // 2026-11-10 (ТЗ «правка и аннулирование 24 ч»): «Редактировать» / «Удалить» / «История» — только при признаке сервера и can_edit/can_void документа.
        body.Children.Add(ReturnEditFlows.SupplierBar(this, info, LoadAsync));
        card.Child = body;
        card.PointerPressed += (_, _) =>
        {
            if (!_expanded.Remove(id))
                _expanded.Add(id);
            var index = _list.Children.IndexOf(card);
            if (index >= 0)
                _list.Children[index] = BuildCard(row);
        };
        return card;
    }

    /// <summary>2026-11-10: строка списка — аннулированный возврат (status: voided / is_voided).</summary>
    internal static bool IsVoided(JsonElement x) => ReturnEditState.Parse(x).IsVoided;

    internal static string Money(double v) => v.ToString("N2", Ru) + " " + T("сом", "сом", "som", "som", "so'm");

    internal static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? v.ToString() : "";

    // 2026-12-24 (аудит владельца №12, п. 9): общий разборщик денег OwnerJsonMoney (запятая — не разделитель: «450,5» не станет 4505)
    internal static double Num(JsonElement e, string name) => (double)NurMarketKassa.Services.OwnerJsonMoney.Num(e, name);

    private void Use(AvaloniaObject target, AvaloniaProperty property, string key) =>
        target.Bind(property, (target is Control own ? own : this).GetResourceObservable(key));
}

/// <summary>2026-11-12 (аудит 12.11, Л-8): итоги плиток «Возвратов поставщикам» (без аннулированных, в decimal).</summary>
public sealed record SupplierReturnKpi(int Count, decimal Total, decimal Cash, decimal Debt);

/// <summary>«Новый возврат поставщику»: поставщик → приход или склад → количество по строкам → причина, деньги, комментарий.
/// Результат ShowDialog — true, если возврат оформлен на сервере.</summary>
public sealed class SupplierReturnDialog : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private sealed class Line
    {
        public string ProductId = "";
        public string Name = "";
        public string Unit = "";
        // 2026-12-24 (аудит владельца №13, п. 10): цена и «можно вернуть» — decimal, как количество (SupplierReturnQty): в окне один тип, без переходов через double
        public decimal Price;
        public decimal Max;
        public string? ReceiptItemId;
        public TextBox Qty = null!;
        /// <summary>2026-11-20: штрихкод товара строки (из каталога; пусто — у товара кода нет) — колонка «Штрихкод» и поиск по скану.</summary>
        public string Barcode = "";
        /// <summary>2026-12-24 (баг от Умара, аудит владельца №12): дробь до 3 знаков разрешена — весовой по карточке или единица кг, г, л, мл, м, м², м³, пог.м (SupplierReturnQty).</summary>
        public bool Fraction;
    }

    private readonly NurMarketApiClient _api;
    // 2026-12-25 (волна 2, п. 4): высота по токену NurHeightControl, а не числом 40
    private readonly ComboBox _supplier = OwnerSizing.ControlHeight(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch });
    private readonly ComboBox _receipt = OwnerSizing.ControlHeight(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, IsVisible = false });
    private readonly ComboBox _cashbox = OwnerSizing.ControlHeight(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch });
    private readonly StackPanel _sourceChips = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly WrapPanel _reasonChips = new();
    private readonly StackPanel _compChips = new() { Spacing = 6 };
    private readonly StackPanel _lines = new() { Spacing = 6 };
    private readonly TextBox _comment = new() { MinHeight = 44, Watermark = T("Комментарий (необязательно)", "Комментарий (милдеттүү эмес)", "Comment (optional)", "Yorum (isteğe bağlı)", "Izoh (ixtiyoriy)") };
    private readonly TextBlock _total = new ThemedText("NurFontSubtitle") { FontWeight = FontWeight.Bold };
    private readonly TextBlock _error = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    // 2026-11-20 («при создании накладных штрихкоды тоже добавь»): поле скана — сканер находит строку возврата и прибавляет 1 к количеству (не больше «можно вернуть»).
    private readonly TextBox _scan = new() { MinHeight = 44, MaxLength = InvoiceBarcodeRules.MaxLength, Tag = "ret-scan" };
    private readonly TextBlock _scanNote = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private StackPanel? _scanBox;
    private readonly Button _save;
    private readonly Button _cancel;
    private readonly Button _edit; // 2026-11-12: «Править накладную» после оформления
    private readonly StackPanel _form;
    // 2026-11-05: после оформления окно остаётся открытым — главная кнопка становится «Распечатать накладную возврата», «Готово» закрывает окно.
    private bool _saved;
    private SupplierReturnInfo? _savedInfo;
    private readonly List<Line> _rows = new();
    private List<(string Id, string Name)> _suppliers = new();
    private List<(string Id, string Title)> _receipts = new();
    // 2026-12-06 (ревью денег, п. 4): приходы на реализации (метка «[Консигнация]» в комментарии на сервере или запись журнала этого ПК). По такому приходу долга нет — возврат только «без возмещения»:
    // «зачесть в долг» списал бы чужой долг (долг по консигнации начисляется за проданное в окне «Консигнация»), «деньги в кассу» — вернул бы деньги, которых не платили.
    private readonly HashSet<string> _consignmentReceipts = new(StringComparer.OrdinalIgnoreCase);
    private string? _compBeforeConsignment;
    private bool ConsignmentSelected => _byReceipt && _receipt.SelectedIndex >= 0 && _receipt.SelectedIndex < _receipts.Count && _consignmentReceipts.Contains(_receipts[_receipt.SelectedIndex].Id);
    private List<(string Id, string Name)> _cashboxes = new();
    private bool _byReceipt = true;
    private string _reason = "defect";
    // 2026-12-23 (аудит №3 кассы, п. 4): ключ повтора возврата — на диске (SupplierReturnKeyStore), а не в поле окна: переживает перезапуск кассы.
    private string? _pendingSignature;
    private string _compensation = "cash";
    // 2026-11-26 (владелец: «после возврата поставщику долг не минусуется»): сервер уменьшает долг только при «зачесть в долг» (debt_offset), а по умолчанию стояли «деньги в кассу».
    // Теперь после выбора поставщика читаем его долг (kpis): есть долг — зачёт по умолчанию (пока кассир сам не выбрал вид), под выбором — подсказка по долгу, после оформления — «было → стало».
    private double? _supplierDebt;
    private bool _compPicked;
    private int _debtToken;
    private string? _debtNoteBrush;
    private readonly TextBlock _debtNote = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _debtResult = new ThemedText("NurFontBody") { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private Panel? _cashboxPanel;
    // 2026-10-22 (закупки как в вебе): «Вернуть» в строке «Истории закупок» — окно сразу с этим поставщиком и приходом.
    private string? _preSupplierId;
    private readonly Views.Dialogs.ModalShell _shell;
    private string? _preReceiptId;

    public SupplierReturnDialog(string? supplierId, string? receiptId) : this()
    {
        _preSupplierId = supplierId;
        _preReceiptId = receiptId;
    }

    public SupplierReturnDialog()
    {
        _api = App.GetRequiredService<NurMarketApiClient>();
        Title = T("Новый возврат поставщику", "Жеткирүүчүгө жаңы кайтаруу", "New return to supplier", "Tedarikçiye yeni iade", "Yetkazib beruvchiga yangi qaytarish");
        // 2026-10-20, этап О9б: окно в общей оболочке ModalShell (заголовок и ✕ сверху, сумма и кнопки снизу не прокручиваются,
        // на 1024×768 «Оформить возврат» всегда видна). Поля, их порядок и обработчики — прежние.
        SectionCards.AsModal(this, 672);

        var panel = new StackPanel { Spacing = 8 };
        _form = panel;

        // 2026-11-26: итог «Долг перед поставщиком: было … → стало …» — самая верхняя строка окна после оформления (виден без прокрутки)
        Use(_debtResult, TextBlock.ForegroundProperty, "BrushText");
        panel.Children.Add(_debtResult);
        panel.Children.Add(Label(T("Поставщик", "Жеткирүүчү", "Supplier", "Tedarikçi", "Yetkazib beruvchi")));
        _supplier.SelectionChanged += async (_, _) => await OnSupplierChangedAsync().ConfigureAwait(true);
        _supplier.SelectionChanged += async (_, _) => await LoadSupplierDebtAsync().ConfigureAwait(true); // 2026-11-26: долг выбранного поставщика → вид компенсации по умолчанию и подсказка
        panel.Children.Add(_supplier);

        panel.Children.Add(Label(T("Что возвращаем", "Эмнени кайтарабыз", "What is returned", "Ne iade ediliyor", "Nima qaytariladi")));
        panel.Children.Add(UiKit.Segment(_sourceChips)); // 2026-10-20, этап О9б: «По приходу / Со склада» — сегменты
        _receipt.SelectionChanged += async (_, _) =>
        {
            BuildChips(); // 2026-12-06: консигнационный приход — только «без возмещения»
            await LoadReceiptLinesAsync().ConfigureAwait(true);
        };
        panel.Children.Add(_receipt);
        // 2026-11-20: скан штрихкода — найти строку возврата и прибавить 1 (поле видно, когда строки есть); код только цифры 4–14.
        _scan.Watermark = T("Сканируйте штрихкод товара — строка найдётся, количество +1", "Товардын штрихкодун сканерлеңиз — сап табылат, саны +1", "Scan the product barcode — the line is found, quantity +1",
            "Ürün barkodunu okutun — satır bulunur, miktar +1", "Mahsulot shtrix-kodini skanerlang — qator topiladi, miqdor +1");
        _scan.InnerRightContent = new NurMarketKassa.AvaloniaHost.Controls.CameraScanButton(_scan, size: 36); // 2026-12-13: камера — в поле скана (код + Enter)
        Avalonia.Automation.AutomationProperties.SetName(_scan, T("Сканировать штрихкод", "Штрихкодду сканерлөө", "Scan a barcode", "Barkod okut", "Shtrix-kodni skanerlash"));
        Use(_scanNote, TextBlock.ForegroundProperty, "BrushTextSoft");
        _scan.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            ScanLine(_scan.Text);
            _scan.Text = "";
        };
        NurMarketKassa.AvaloniaHost.Views.Controls.BarcodeInput.Attach(this, tb => ReferenceEquals(tb, _scan));
        var scanBox = _scanBox = new StackPanel { Spacing = 4, IsVisible = false, Children = { _scan, _scanNote } };
        // 2026-10-20, этап О9б: строки товаров — в рамке (видна, когда строки есть).
        var linesGroup = SectionCards.Group(this, _lines);
        linesGroup.IsVisible = false;
        _lines.Children.CollectionChanged += (_, _) => { linesGroup.IsVisible = _lines.Children.Count > 0; if (_lines.Children.Count == 0) scanBox.IsVisible = false; };
        panel.Children.Add(scanBox);
        panel.Children.Add(linesGroup);

        panel.Children.Add(Label(T("Причина", "Себеп", "Reason", "Neden", "Sabab")));
        panel.Children.Add(_reasonChips);
        panel.Children.Add(Label(T("Деньги", "Акча", "Money", "Para", "Pul")));
        panel.Children.Add(_compChips);
        panel.Children.Add(_debtNote); // 2026-11-26: долг перед поставщиком и что будет с ним при выбранном виде денег
        var cashboxPanel = new StackPanel { Spacing = 4 };
        cashboxPanel.Children.Add(Label(T("Касса, куда придут деньги", "Акча келе турган касса", "Till that receives the money", "Paranın gireceği kasa", "Pul tushadigan kassa")));
        cashboxPanel.Children.Add(_cashbox);
        _cashboxPanel = cashboxPanel;
        panel.Children.Add(cashboxPanel);
        _comment.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(_comment);

        // 2026-10-20, этап О9б: сумма — слева на строке кнопок, ошибка — красной плашкой.
        _total.FontSize = 15;
        _total.TextWrapping = TextWrapping.Wrap;
        _total.MinWidth = 140;
        Use(_total, TextBlock.ForegroundProperty, "BrushText");
        var errorBox = SectionCards.ErrorBox(this, _error);
        errorBox.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(errorBox);

        var cancel = SectionCards.Cancel(T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"));
        _cancel = cancel;
        cancel.Click += (_, _) => Close(_saved);
        _save = SectionCards.Primary(T("Оформить возврат", "Кайтарууну тариздөө", "Make the return", "İadeyi kaydet", "Qaytarishni rasmiylashtirish"));
        _save.Click += async (_, _) =>
        {
            if (_saved)
                await PrintSavedAsync().ConfigureAwait(true);
            else
                await SaveAsync().ConfigureAwait(true);
        };

        // 2026-11-12 (владелец: «редактирование накладной возврата поставщику»): после оформления — «Править накладную» (то же окно правки 24 ч, что в списках);
        // до оформления кнопки нет: строки правятся прямо в форме.
        _edit = SectionCards.Secondary(ReturnEditFlows.SupplierEditButtonText());
        _edit.IsVisible = false;
        _edit.HorizontalAlignment = HorizontalAlignment.Left; // под итогом, а не третьей кнопкой подвала: на 1024 кнопка «Распечатать…» обрезалась справа
        Avalonia.Automation.AutomationProperties.SetName(_edit, ReturnEditFlows.SupplierEditButtonText());
        _edit.Click += async (_, _) => await EditSavedAsync().ConfigureAwait(true);

        // 2026-10-22 (модалки, пакет 4): оболочка запоминается — на время запроса окно занято (IsBusy): ✕, Esc и «Отмена»
        // выключены, окно не закрыть посреди оформления (иначе не узнать, оформлен ли возврат); чипы и поля — 44 px.
        Content = _shell = SectionCards.Shell(Title,
            T("Товар уйдёт со склада поставщику. Цена — закупочная.", "Товар кампадан жеткирүүчүгө кетет. Баасы — сатып алуу баасы.",
                "The goods leave the stock back to the supplier. Price — the purchase price.", "Ürün stoktan tedarikçiye gider. Fiyat — alış fiyatı.",
                "Mahsulot ombordan yetkazib beruvchiga qaytariladi. Narx — xarid narxi."),
            panel, SectionCards.Buttons(cancel, _save), new StackPanel { Spacing = 6, MinWidth = 140, Children = { _total, _edit } });
        BuildChips();
        UpdateTotal();
        Opened += async (_, _) => await LoadSuppliersAsync().ConfigureAwait(true);
    }

    // 2026-11-13 (Л-5): «Поставщику» из окна возврата покупателю — товары и количества, которые подставятся в режиме «Со склада», когда выбран поставщик.
    private List<(string ProductId, string Name, double Qty)>? _preset;

    /// <summary>2026-11-13 (Л-5): окно открыто из возврата покупателю с исходом «Поставщику»: режим «Со склада», причина (обычно «брак»), товар и количество — после выбора поставщика.
    /// Это только подстановка: поставщика выбирает и возврат проводит человек обычным путём (кнопка «Оформить возврат»).</summary>
    public void ApplyPreset(IReadOnlyList<(string ProductId, string Name, double Qty)> lines, string reason)
    {
        _preset = lines.ToList();
        _byReceipt = false;
        _reason = reason;
        BuildChips();
        // 2026-12-24 (независимый аудит владельца №15, п. 10): количество — по языку интерфейса и с единицей товара («Мука × 2,5 кг»), как в строках окна; было ru-RU без единицы
        var names = string.Join(", ", _preset.Select(p => $"{p.Name} × {SupplierReturnQty.MaxText(OwnerJsonMoney.FromDouble(p.Qty), ProductActions.Find(p.ProductId)?.Unit)}"));
        _lines.Children.Add(Hint(T($"Выберите поставщика — товар подставится: {names}.", $"Жеткирүүчүнү тандаңыз — товар коюлат: {names}.",
            $"Choose the supplier — the item will be filled in: {names}.", $"Tedarikçiyi seçin — ürün eklenecek: {names}.", $"Yetkazib beruvchini tanlang — mahsulot qo'yiladi: {names}.")));
    }

    private void ApplyPresetQuantities()
    {
        if (_preset is not { Count: > 0 } preset)
            return;
        var missing = new List<string>();
        foreach (var p in preset)
        {
            var row = _rows.FirstOrDefault(r => string.Equals(r.ProductId, p.ProductId, StringComparison.OrdinalIgnoreCase));
            if (row is null || row.Max <= 0)
                missing.Add(p.Name);
            else
                row.Qty.Text = MoneyText.Qty(Math.Min(OwnerJsonMoney.FromDouble(p.Qty), row.Max)); // 2026-12-24 (аудит №12–13): «1,25», а не «1.25» (разбор понимает оба); decimal, как количество окна
        }
        if (missing.Count > 0)
            _lines.Children.Insert(0, Hint(T($"У этого поставщика нет на складе: {string.Join(", ", missing)}. Выберите другого поставщика или оформите возврат на сайте.",
                $"Бул жеткирүүчүдө кампада жок: {string.Join(", ", missing)}. Башка жеткирүүчүнү тандаңыз же сайтта тариздеңиз.",
                $"This supplier has no stock of: {string.Join(", ", missing)}. Choose another supplier or process the return on the website.",
                $"Bu tedarikçide stokta yok: {string.Join(", ", missing)}. Başka tedarikçi seçin veya siteden iade yapın.",
                $"Bu yetkazib beruvchida omborda yo'q: {string.Join(", ", missing)}. Boshqa yetkazib beruvchini tanlang yoki saytda rasmiylashtiring.")));
        UpdateTotal();
    }

    private TextBlock Label(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
        Use(t, TextBlock.ForegroundProperty, "BrushTextSoft");
        return t;
    }

    private void BuildChips()
    {
        _sourceChips.Children.Clear();
        foreach (var (byReceipt, text) in new[]
                 {
                     (true, T("По приходу", "Кириш боюнча", "From a delivery", "Girişten", "Kirim bo'yicha")),
                     (false, T("Со склада", "Кампадан", "From stock", "Stoktan", "Ombordan")),
                 })
        {
            var chip = UiKit.Seg(text, byReceipt == _byReceipt); // 2026-10-20, этап О9б: сегмент
            chip.Click += async (_, _) =>
            {
                _byReceipt = byReceipt;
                BuildChips();
                await OnSupplierChangedAsync().ConfigureAwait(true);
            };
            _sourceChips.Children.Add(chip);
        }
        _reasonChips.Children.Clear();
        foreach (var reason in new[] { "defect", "surplus", "wrong_item", "expired", "other" })
        {
            var chip = UiKit.Chip(this, SupplierReturnsWindow.ReasonName(reason), reason == _reason);
            chip.MinHeight = 44;
            chip.Margin = new Thickness(0, 0, 8, 8);
            chip.Click += (_, _) =>
            {
                _reason = reason;
                BuildChips();
            };
            _reasonChips.Children.Add(chip);
        }
        _compChips.Children.Clear();
        var consignment = ConsignmentSelected;
        if (consignment && _compensation != "none")
        {
            _compBeforeConsignment ??= _compensation;
            _compensation = "none";
        }
        else if (!consignment && _compBeforeConsignment is not null)
        {
            _compensation = _compBeforeConsignment; // ушли с консигнационного прихода — прежний выбор кассира
            _compBeforeConsignment = null;
        }
        foreach (var (comp, text, hint0) in new[]
                 {
                     ("cash", T("Вернуть деньги в кассу", "Акчаны кассага кайтаруу", "Return money to the till", "Parayı kasaya iade et", "Pulni kassaga qaytarish"),
                         T("Остаток уменьшится, в кассу придёт сумма возврата по закупочной цене.", "Калдык азаят, кассага сатып алуу баасы боюнча сумма келет.",
                             "Stock goes down, the till receives the return amount at the purchase price.", "Stok azalır, kasaya alış fiyatından iade tutarı girer.",
                             "Qoldiq kamayadi, kassaga xarid narxi bo'yicha qaytarish summasi tushadi.")),
                     // 2026-11-26: подпись как в просьбе владельца — «Зачесть в долг перед поставщиком» (раньше «Уменьшить долг поставщику»)
                     ("debt_offset", T("Зачесть в долг перед поставщиком", "Жеткирүүчүнүн алдындагы карызга эсептөө", "Offset against the supplier debt", "Tedarikçi borcuna mahsup et", "Yetkazib beruvchi oldidagi qarzga hisobga olish"),
                         T("Остаток уменьшится, долг перед поставщиком снизится на сумму возврата.", "Калдык азаят, жеткирүүчүгө карыз кайтаруу суммасына азаят.",
                             "Stock goes down, the debt to the supplier drops by the return amount.", "Stok azalır, tedarikçiye borç iade tutarı kadar düşer.",
                             "Qoldiq kamayadi, yetkazib beruvchiga qarz qaytarish summasiga kamayadi.")),
                     ("none", T("Только списать со склада", "Кампадан гана чыгаруу", "Write off the stock only", "Yalnızca stoktan düş", "Faqat ombordan chiqarish"),
                         T("Товар уйдёт со склада без движения денег — если поставщик заменит товар.", "Товар акча кыймылысыз кампадан чыгат — жеткирүүчү алмаштырса.",
                             "Goods leave the stock without money moving — if the supplier replaces them.", "Ürün para hareketi olmadan stoktan çıkar — tedarikçi değiştirirse.",
                             "Mahsulot pul harakatisiz ombordan chiqadi — yetkazib beruvchi almashtirsa.")),
                 })
        {
            if (consignment && comp != "none")
                continue;
            var hint = consignment
                ? T("Приход на реализации: долга и денег по нему нет — товар уйдёт со склада без возмещения. Долг за проданное начисляется в окне «Консигнация».", "Сатууга алынган кирүү: ал боюнча карыз да, акча да жок — товар кампадан толуктоосуз чыгат. Сатылганы үчүн карыз «Консигнация» терезесинде эсептелет.",
                    "Consignment receipt: there is no debt or money against it — the goods leave the stock with no compensation. The debt for what was sold is charged in the “Consignment” window.", "Konsinyasyon girişi: borç ve para yok — ürün telafisiz stoktan çıkar. Satılan için borç «Konsinyasyon» penceresinde tahakkuk eder.",
                    "Sotuvga olingan kirim: qarz ham, pul ham yo'q — mahsulot qoplashsiz ombordan chiqadi. Sotilgani uchun qarz «Konsignatsiya» oynasida hisoblanadi.")
                : hint0;
            var chip = UiKit.Chip(this, text, comp == _compensation);
            chip.MinHeight = 44;
            if (consignment)
                chip.IsEnabled = false; // единственный вариант — не выбор, а пояснение
            // 2026-10-20, этап О9б: варианты «что с деньгами» — во всю ширину, текст слева (как строки выбора), выбранный тёмно-синий.
            chip.HorizontalAlignment = HorizontalAlignment.Stretch;
            chip.HorizontalContentAlignment = HorizontalAlignment.Left;
            chip.CornerRadius = new CornerRadius(10);
            chip.Click += (_, _) =>
            {
                _compensation = comp;
                _compPicked = true; // 2026-11-26: вид выбрал кассир — автовыбор по долгу его больше не меняет
                BuildChips();
            };
            _compChips.Children.Add(chip);
            if (comp == _compensation)
            {
                var h = new TextBlock { Text = hint, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 0, 4) };
                Use(h, TextBlock.ForegroundProperty, "BrushTextSoft");
                _compChips.Children.Add(h);
            }
        }
        if (_cashboxPanel is not null)
            _cashboxPanel.IsVisible = _compensation == "cash" && _cashboxes.Count > 0;
        _receipt.IsVisible = _byReceipt;
        ApplyDebtNote();
    }

    private double CurrentTotal() => (double)SupplierReturnMath.TotalM(_rows.Select(r => (ParseQty(r.Qty.Text), r.Price)));

    /// <summary>2026-11-26: текст под выбором «что с деньгами» — долг перед поставщиком и что с ним будет (правила — SupplierReturnOffset). Долг неизвестен или поставщик не выбран — строка скрыта.</summary>
    private void ApplyDebtNote()
    {
        if (_supplierDebt is not { } debt || _saved || ConsignmentSelected)
        {
            _debtNote.IsVisible = false;
            return;
        }
        var total = CurrentTotal();
        var parts = new List<string>
        {
            debt > 0.005
                ? T($"Долг перед поставщиком: {SupplierReturnsWindow.Money(debt)}.", $"Жеткирүүчүнүн алдындагы карыз: {SupplierReturnsWindow.Money(debt)}.", $"Debt to the supplier: {SupplierReturnsWindow.Money(debt)}.",
                    $"Tedarikçiye borç: {SupplierReturnsWindow.Money(debt)}.", $"Yetkazib beruvchi oldidagi qarz: {SupplierReturnsWindow.Money(debt)}.")
                : T("Долга перед этим поставщиком нет.", "Бул жеткирүүчүнүн алдында карыз жок.", "There is no debt to this supplier.", "Bu tedarikçiye borç yok.", "Bu yetkazib beruvchi oldida qarz yo'q."),
        };
        var advice = SupplierReturnOffset.Judge(debt, total, _compensation);
        // «Долг уменьшится на 0,00» без строк возврата ни к чему — подсказка «станет …» появляется, когда есть сумма возврата
        var more = advice == SupplierReturnOffset.Advice.Fits && total <= 0.004 ? "" : AdviceText(advice, debt, total);
        if (more.Length > 0)
            parts.Add(more);
        _debtNote.Text = string.Join(" ", parts);
        var brush = advice is SupplierReturnOffset.Advice.NoDebt or SupplierReturnOffset.Advice.ExceedsDebt ? "BrushDanger" : "BrushTextSoft";
        if (_debtNoteBrush != brush) // перепривязка кисти — только при смене цвета (UpdateTotal зовётся на каждую цифру количества)
        {
            _debtNoteBrush = brush;
            Use(_debtNote, TextBlock.ForegroundProperty, brush);
        }
        _debtNote.IsVisible = true;
    }

    private static string AdviceText(SupplierReturnOffset.Advice advice, double debt, double total) => advice switch
    {
        SupplierReturnOffset.Advice.CashWhileDebt => T("Выбрано «Вернуть деньги в кассу»: долг поставщику не изменится. Чтобы уменьшить долг — выберите «Зачесть в долг перед поставщиком».",
            "«Акчаны кассага кайтаруу» тандалды: жеткирүүчүгө карыз өзгөрбөйт. Карызды азайтуу үчүн «Жеткирүүчүнүн алдындагы карызга эсептөө» тандаңыз.",
            "“Return money to the till” is chosen: the debt to the supplier will not change. To reduce the debt, choose “Offset against the supplier debt”.",
            "«Parayı kasaya iade et» seçili: tedarikçiye borç değişmez. Borcu azaltmak için «Tedarikçi borcuna mahsup et»i seçin.",
            "«Pulni kassaga qaytarish» tanlangan: yetkazib beruvchiga qarz o'zgarmaydi. Qarzni kamaytirish uchun «Yetkazib beruvchi oldidagi qarzga hisobga olish»ni tanlang."),
        SupplierReturnOffset.Advice.NoDebt => T("Зачесть не в чем — выберите «Вернуть деньги в кассу».", "Эсептей турган эч нерсе жок — «Акчаны кассага кайтаруу» тандаңыз.",
            "There is nothing to offset — choose “Return money to the till”.", "Mahsup edilecek borç yok — «Parayı kasaya iade et»i seçin.", "Hisobga olinadigan qarz yo'q — «Pulni kassaga qaytarish»ni tanlang."),
        SupplierReturnOffset.Advice.ExceedsDebt => T($"Возврат ({SupplierReturnsWindow.Money(total)}) больше долга: в долг зачтётся не больше {SupplierReturnsWindow.Money(debt)}, переплаты у поставщика не бывает. Остаток верните деньгами отдельным возвратом.",
            $"Кайтаруу ({SupplierReturnsWindow.Money(total)}) карыздан көп: карызга {SupplierReturnsWindow.Money(debt)} ашпаган сумма эсептелет, жеткирүүчүдө ашыкча төлөм болбойт. Калганын акча менен өзүнчө кайтарууда кайтарыңыз.",
            $"The return ({SupplierReturnsWindow.Money(total)}) is larger than the debt: no more than {SupplierReturnsWindow.Money(debt)} is offset, the supplier cannot be overpaid. Return the rest as money in a separate return.",
            $"İade ({SupplierReturnsWindow.Money(total)}) borçtan büyük: borca en fazla {SupplierReturnsWindow.Money(debt)} mahsup edilir, tedarikçide fazla ödeme olmaz. Kalanı ayrı bir iadeyle para olarak alın.",
            $"Qaytarish ({SupplierReturnsWindow.Money(total)}) qarzdan ko'p: qarzga {SupplierReturnsWindow.Money(debt)} dan ko'p hisobga olinmaydi, yetkazib beruvchida ortiqcha to'lov bo'lmaydi. Qolganini alohida qaytarish bilan pul sifatida oling."),
        SupplierReturnOffset.Advice.Fits => T($"Долг уменьшится на {SupplierReturnsWindow.Money(total)}: станет {SupplierReturnsWindow.Money(SupplierReturnOffset.ExpectedAfter(debt, total, SupplierReturnOffset.DebtOffset) ?? debt)}.",
            $"Карыз {SupplierReturnsWindow.Money(total)} азаят: {SupplierReturnsWindow.Money(SupplierReturnOffset.ExpectedAfter(debt, total, SupplierReturnOffset.DebtOffset) ?? debt)} болот.",
            $"The debt will go down by {SupplierReturnsWindow.Money(total)}: it will be {SupplierReturnsWindow.Money(SupplierReturnOffset.ExpectedAfter(debt, total, SupplierReturnOffset.DebtOffset) ?? debt)}.",
            $"Borç {SupplierReturnsWindow.Money(total)} azalacak: {SupplierReturnsWindow.Money(SupplierReturnOffset.ExpectedAfter(debt, total, SupplierReturnOffset.DebtOffset) ?? debt)} olacak.",
            $"Qarz {SupplierReturnsWindow.Money(total)} ga kamayadi: {SupplierReturnsWindow.Money(SupplierReturnOffset.ExpectedAfter(debt, total, SupplierReturnOffset.DebtOffset) ?? debt)} bo'ladi."),
        _ => "",
    };

    /// <summary>2026-11-26: долг выбранного поставщика (GET clients/{id}/kpis/ — «наш долг ему»). Есть долг и кассир сам вид не выбирал — ставим «зачесть в долг»; нет долга — «деньги в кассу» (как раньше).
    /// Ответ устаревшего запроса (поставщика уже сменили) отбрасывается; ошибка чтения — долг неизвестен, подсказки нет, вид не меняется.</summary>
    private async Task LoadSupplierDebtAsync()
    {
        var token = ++_debtToken;
        _supplierDebt = null;
        ApplyDebtNote();
        if (SupplierId is not { } supplierId || _saved)
            return;
        double? debt = null;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            debt = (await new SupplierApiService(_api).GetKpisAsync(supplierId, cts.Token).ConfigureAwait(true))?.Debt;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Возврат поставщику: долг поставщика {supplierId} не прочитан ({ex.GetType().Name}: {ex.Message}) — подсказки по долгу не будет.", "INFO");
        }
        if (token != _debtToken || _saved)
            return;
        ApplySupplierDebt(debt);
    }

    /// <summary>2026-11-26: принять долг поставщика — вид компенсации по умолчанию (если кассир не выбирал сам) и подсказка. Отдельно от чтения — для тестов.</summary>
    private void ApplySupplierDebt(double? debt)
    {
        _supplierDebt = debt;
        if (debt is not null && !_compPicked && !ConsignmentSelected)
            _compensation = SupplierReturnOffset.DefaultCompensation(debt);
        BuildChips();
    }

    /// <summary>2026-11-26: для тестов — подставить долг выбранного поставщика, как будто он прочитан с сервера.</summary>
    public void SetSupplierDebtForTests(double? debt) => ApplySupplierDebt(debt);

    /// <summary>2026-11-26: для тестов — выбранный вид компенсации (cash / debt_offset / none).</summary>
    public string CompensationForTests => _compensation;

    /// <summary>2026-11-26: для тестов — текст подсказки по долгу под выбором «что с деньгами» (пусто, если скрыта).</summary>
    public string DebtNoteForTests => _debtNote.IsVisible ? _debtNote.Text ?? "" : "";

    /// <summary>2026-11-26: для тестов — строка «Долг перед поставщиком: было … → стало …» после оформления (пусто, если не показана).</summary>
    public string DebtResultForTests => _debtResult.IsVisible ? _debtResult.Text ?? "" : "";

    /// <summary>2026-11-26: для тестов — показать итог по долгу так, как после оформления возврата.</summary>
    public void ShowDebtResultForTests(double? before, double? after, string compensation) => ShowDebtResult(before, after, compensation);

    /// <summary>2026-11-26: итог «Долг перед поставщиком: было X → стало Y» вверху окна после оформления; зачёт не уменьшил долг — красным с пояснением.</summary>
    private void ShowDebtResult(double? before, double? after, string compensation)
    {
        var outcome = SupplierReturnOffset.Classify(before, after, compensation);
        if (outcome == SupplierReturnOffset.Outcome.Unknown || before is not { } b || after is not { } a)
            return;
        var text = T($"Долг перед поставщиком: было {SupplierReturnsWindow.Money(b)} → стало {SupplierReturnsWindow.Money(a)}.", $"Жеткирүүчүнүн алдындагы карыз: {SupplierReturnsWindow.Money(b)} болчу → {SupplierReturnsWindow.Money(a)} болду.",
            $"Debt to the supplier: was {SupplierReturnsWindow.Money(b)} → now {SupplierReturnsWindow.Money(a)}.", $"Tedarikçiye borç: önce {SupplierReturnsWindow.Money(b)} → şimdi {SupplierReturnsWindow.Money(a)}.",
            $"Yetkazib beruvchi oldidagi qarz: {SupplierReturnsWindow.Money(b)} edi → {SupplierReturnsWindow.Money(a)} bo'ldi.");
        if (outcome == SupplierReturnOffset.Outcome.Unchanged)
            text += " " + (string.Equals(compensation, SupplierReturnOffset.DebtOffset, StringComparison.OrdinalIgnoreCase)
                ? T("Долга не было — зачесть было не в чем.", "Карыз жок эле — эсептей турган эч нерсе болгон жок.", "There was no debt — nothing to offset.", "Borç yoktu — mahsup edilecek bir şey yoktu.", "Qarz yo'q edi — hisobga olinadigan narsa yo'q edi.")
                : T("Деньги пришли в кассу — долг не менялся.", "Акча кассага келди — карыз өзгөргөн жок.", "The money went to the till — the debt did not change.", "Para kasaya girdi — borç değişmedi.", "Pul kassaga tushdi — qarz o'zgarmadi."));
        else if (outcome == SupplierReturnOffset.Outcome.NotReduced)
            text += " " + T("Долг не уменьшился: сервер не зачёл возврат. Откройте карточку поставщика и обновите её; если долг прежний — сообщите в поддержку.",
                "Карыз азайган жок: сервер кайтарууну эсептеген жок. Жеткирүүчүнүн карточкасын ачып, жаңыртыңыз; карыз мурдагыдай болсо — колдоого билдириңиз.",
                "The debt did not go down: the server did not offset the return. Open the supplier card and refresh it; if the debt is the same, tell support.",
                "Borç azalmadı: sunucu iadeyi mahsup etmedi. Tedarikçi kartını açıp yenileyin; borç aynıysa destekle iletişime geçin.",
                "Qarz kamaymadi: server qaytarishni hisobga olmadi. Yetkazib beruvchi kartasini ochib yangilang; qarz o'sha-o'sha bo'lsa — yordamga xabar bering.");
        _debtResult.Text = text;
        Use(_debtResult, TextBlock.ForegroundProperty, outcome == SupplierReturnOffset.Outcome.NotReduced ? "BrushDanger" : "BrushText");
        _debtResult.IsVisible = true;
        _debtNote.IsVisible = false;
        _debtResult.BringIntoView();
    }

    private static List<JsonElement> Rows(JsonElement data) =>
        data.ValueKind == JsonValueKind.Array ? data.EnumerateArray().ToList()
        : data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array ? r.EnumerateArray().ToList()
        : new List<JsonElement>();

    private async Task LoadSuppliersAsync()
    {
        try
        {
            var data = await _api.RequestAsync(HttpMethod.Get, "api/main/clients/", null,
                new Dictionary<string, string> { ["type"] = "suppliers", ["page_size"] = "500" }, CancellationToken.None, TimeSpan.FromSeconds(30)).ConfigureAwait(true);
            _suppliers = Rows(data).Select(x => (SupplierReturnsWindow.Str(x, "id"), SupplierReturnsWindow.Str(x, "full_name") is { Length: > 0 } n ? n : SupplierReturnsWindow.Str(x, "llc")))
                .Where(x => x.Item1.Length > 0).OrderBy(x => x.Item2, StringComparer.CurrentCultureIgnoreCase).ToList();
            _supplier.ItemsSource = _suppliers.Select(x => x.Name).ToList();
            if (_preSupplierId is { Length: > 0 } pre && _suppliers.FindIndex(x => x.Id == pre) is >= 0 and var preIndex)
            {
                _preSupplierId = null;
                _supplier.SelectedIndex = preIndex;
            }
            _supplier.PlaceholderText = _suppliers.Count == 0
                ? T("Поставщиков нет — добавьте их на сайте NurCRM", "Жеткирүүчүлөр жок — NurCRM сайтында кошуңуз", "No suppliers — add them on the NurCRM website", "Tedarikçi yok — NurCRM sitesinde ekleyin", "Yetkazib beruvchilar yo'q — NurCRM saytida qo'shing")
                : T("Выберите поставщика", "Жеткирүүчүнү тандаңыз", "Choose a supplier", "Tedarikçi seçin", "Yetkazib beruvchini tanlang");
        }
        catch (Exception ex)
        {
            ShowError(T("Поставщики не загрузились: ", "Жеткирүүчүлөр жүктөлгөн жок: ", "Suppliers didn't load: ", "Tedarikçiler yüklenmedi: ", "Yetkazib beruvchilar yuklanmadi: ") + ServerTelegramBotApi.DescribeFields(ex));
        }
        try
        {
            var data = await _api.ConstructionCashboxesListAsync().ConfigureAwait(true);
            _cashboxes = Rows(data).Select(x => (SupplierReturnsWindow.Str(x, "id"), SupplierReturnsWindow.Str(x, "name") is { Length: > 0 } n ? n : SupplierReturnsWindow.Str(x, "title")))
                .Where(x => x.Item1.Length > 0).ToList();
            _cashbox.ItemsSource = _cashboxes.Select((x, i) => x.Name.Length > 0 ? x.Name : ReadableNames.Till(null) + " " + (i + 1)).ToList(); // 2026-12-05
            // 2026-10-23 (аудит Б-7, круг 4): закупка платится из «Основной кассы компании» (на NBS — роль pos_main), а не из «Переменных
            // расходов» (expense_variable, стоит в списке раньше) — возврат по умолчанию туда же. Порядок: имя «Основн…», затем роль pos_main;
            // кассу расходов не берём; иначе — прошлый выбор.
            var all = Rows(data).ToList();
            var mainRow = all.FirstOrDefault(x => SupplierReturnsWindow.Str(x, "name").Contains("Основн", StringComparison.OrdinalIgnoreCase))
                          is { ValueKind: JsonValueKind.Object } byName ? byName
                : all.FirstOrDefault(x => string.Equals(SupplierReturnsWindow.Str(x, "role"), "pos_main", StringComparison.OrdinalIgnoreCase)
                                          || string.Equals(SupplierReturnsWindow.Str(x, "cashbox_role"), "pos_main", StringComparison.OrdinalIgnoreCase));
            var mainId = mainRow.ValueKind == JsonValueKind.Object ? SupplierReturnsWindow.Str(mainRow, "id") : "";
            var preferred = mainId.Length > 0 ? _cashboxes.FindIndex(x => x.Id == mainId) : -1;
            if (preferred < 0)
                preferred = _cashboxes.FindIndex(x => x.Id == UserPreferences.Instance.PreferredCashboxId);
            _cashbox.SelectedIndex = _cashboxes.Count == 0 ? -1 : Math.Max(0, preferred);
            BuildChips();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Возврат поставщику: кассы не получены ({ex.Message}) — сервер возьмёт свою.", "WARNING");
        }
    }

    private string? SupplierId => _supplier.SelectedIndex >= 0 && _supplier.SelectedIndex < _suppliers.Count ? _suppliers[_supplier.SelectedIndex].Id : null;

    private async Task OnSupplierChangedAsync()
    {
        _rows.Clear();
        _lines.Children.Clear();
        UpdateTotal();
        if (SupplierId is not { } supplierId)
            return;
        HideError();
        try
        {
            if (_byReceipt)
            {
                var data = await _api.RequestAsync(HttpMethod.Get, "api/main/suppliers/receipts/", null,
                    new Dictionary<string, string> { ["supplier_id"] = supplierId, ["limit"] = "50" }, CancellationToken.None, TimeSpan.FromSeconds(30)).ConfigureAwait(true);
                _receipts = Rows(data).Where(x => SupplierReturnsWindow.Str(x, "supplier_id") is var s && (s.Length == 0 || s == supplierId))
                    .Select(x =>
                    {
                        DateTime.TryParse(SupplierReturnsWindow.Str(x, "created_at"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var at);
                        var returned = SupplierReturnsWindow.Num(x, "returned_amount");
                        return (SupplierReturnsWindow.Str(x, "id"),
                            $"{(at == default ? "" : at.ToLocalTime().ToString("dd.MM.yyyy HH:mm"))} · {SupplierReturnsWindow.Money(SupplierReturnsWindow.Num(x, "total_amount"))}"
                            + (returned > 0 ? T($" · уже возвращено {SupplierReturnsWindow.Money(returned)}", $" · кайтарылган {SupplierReturnsWindow.Money(returned)}",
                                $" · already returned {SupplierReturnsWindow.Money(returned)}", $" · iade edilen {SupplierReturnsWindow.Money(returned)}", $" · qaytarilgan {SupplierReturnsWindow.Money(returned)}") : ""));
                    }).ToList();
                _consignmentReceipts.Clear();
                var journal = PurchasesStore.Consignments();
                foreach (var x in Rows(data))
                    if (SupplierReturnsWindow.Str(x, "id") is { Length: > 0 } rid && (ConsignmentRules.HasMarker(SupplierReturnsWindow.Str(x, "comment")) || x.TryGetProperty("consignment", out var flag) && flag.ValueKind == System.Text.Json.JsonValueKind.True || journal.Any(c => string.Equals(c.Id, rid, StringComparison.OrdinalIgnoreCase))))
                        _consignmentReceipts.Add(rid);
                _receipt.ItemsSource = _receipts.Select(x => x.Title).ToList();
                _receipt.PlaceholderText = _receipts.Count == 0
                    ? T("Приходов от этого поставщика нет — выберите «Со склада»", "Бул жеткирүүчүдөн кириш жок — «Кампадан» тандаңыз", "No deliveries from this supplier — choose “From stock”", "Bu tedarikçiden giriş yok — «Stoktan» seçin", "Bu yetkazib beruvchidan kirim yo'q — «Ombordan»ni tanlang")
                    : T("Выберите приход", "Киришти тандаңыз", "Choose a delivery", "Girişi seçin", "Kirimni tanlang");
                _receipt.SelectedIndex = -1;
                if (_preReceiptId is { Length: > 0 } preReceipt && _receipts.FindIndex(x => x.Id == preReceipt) is >= 0 and var receiptIndex)
                {
                    _preReceiptId = null;
                    _receipt.SelectedIndex = receiptIndex;
                }
            }
            else
            {
                var data = await _api.RequestAsync(HttpMethod.Get, $"api/main/suppliers/{supplierId}/products/", null, null, CancellationToken.None, TimeSpan.FromSeconds(30)).ConfigureAwait(true);
                foreach (var p in Rows(data))
                    AddLine(SupplierReturnsWindow.Str(p, "id"), SupplierReturnsWindow.Str(p, "name"), SupplierReturnsWindow.Str(p, "unit"), OwnerJsonMoney.Num(p, "purchase_price"),
                        OwnerJsonMoney.Num(p, "quantity"), null, T("на складе", "кампада", "in stock", "stokta", "omborda"), SupplierReturnQty.ServerIsWeight(p)); // 2026-12-24 (аудит №14, п. 9): «весовой» с сервера
                if (_rows.Count == 0)
                    _lines.Children.Add(Hint(T("У этого поставщика нет товаров на складе.", "Бул жеткирүүчүнүн кампада товары жок.", "This supplier has no products in stock.", "Bu tedarikçinin stokta ürünü yok.", "Bu yetkazib beruvchining omborda mahsuloti yo'q.")));
                ApplyPresetQuantities();
            }
        }
        catch (Exception ex)
        {
            ShowError(T("Не загрузилось: ", "Жүктөлгөн жок: ", "Didn't load: ", "Yüklenmedi: ", "Yuklanmadi: ") + ServerTelegramBotApi.DescribeFields(ex));
        }
    }

    private async Task LoadReceiptLinesAsync()
    {
        _rows.Clear();
        _lines.Children.Clear();
        UpdateTotal();
        if (_receipt.SelectedIndex < 0 || _receipt.SelectedIndex >= _receipts.Count)
            return;
        try
        {
            var data = await _api.RequestAsync(HttpMethod.Get, $"api/main/suppliers/receipts/{_receipts[_receipt.SelectedIndex].Id}/", null, null, CancellationToken.None, TimeSpan.FromSeconds(30)).ConfigureAwait(true);
            var items = data.TryGetProperty("items", out var i) && i.ValueKind == JsonValueKind.Array ? i : data.TryGetProperty("lines", out var l) ? l : default;
            // 2026-12-06 (второе ревью консигнации, п. 7): по приходу на реализации поставщику можно вернуть только НЕПРОДАННОЕ (проданное и начисленное долгом поставщик уже получил бы бесплатно).
            // Не посчитать (сервер, продажи, начисления) — вернуть ничего нельзя, причина на экране.
            ConsignmentReturnLimit? limit = null;
            if (ConsignmentSelected)
            {
                var receiptId = _receipts[_receipt.SelectedIndex].Id;
                var service = ConsignmentWindow.ServiceForTests?.Invoke() ?? new ConsignmentService(new ConsignmentGateway(_api), () => null);
                limit = await service.ReturnLimitAsync(receiptId, CancellationToken.None).ConfigureAwait(true);
                if (_receipt.SelectedIndex < 0 || _receipt.SelectedIndex >= _receipts.Count || _receipts[_receipt.SelectedIndex].Id != receiptId)
                    return; // за время расчёта выбрали другой приход
                var limitNote = limit.Known
                    ? T("Приход на реализации: вернуть можно только непроданное. " + limit.Problem, "Сатууга кирүү: сатылбаганды гана кайтарууга болот. " + limit.Problem, "Consignment delivery: only the unsold goods can be returned. " + limit.Problem,
                        "Konsinyasyon girişi: yalnızca satılmayan iade edilebilir. " + limit.Problem, "Sotuvga kirim: faqat sotilmaganini qaytarish mumkin. " + limit.Problem).Trim()
                    : T("Приход на реализации: непроданное не посчитано, возврат закрыт. ", "Сатууга кирүү: сатылбаганы эсептелген жок, кайтаруу жабык. ", "Consignment delivery: the unsold amount is not counted, the return is closed. ",
                        "Konsinyasyon girişi: satılmayan hesaplanmadı, iade kapalı. ", "Sotuvga kirim: sotilmagani hisoblanmadi, qaytarish yopiq. ") + limit.Problem;
                _lines.Children.Add(Hint(limitNote));
            }
            if (items.ValueKind == JsonValueKind.Array)
                foreach (var it in items.EnumerateArray())
                {
                    var lineId = SupplierReturnsWindow.Str(it, "id");
                    var lineProduct = SupplierReturnsWindow.Str(it, "product_id") is { Length: > 0 } pid ? pid : SupplierReturnsWindow.Str(it, "product");
                    // 2026-12-24 (аудит владельца №13, п. 10): «можно вернуть» и цена — decimal прямо из ответа (OwnerJsonMoney)
                    var max = it.TryGetProperty("returnable_qty", out _) ? OwnerJsonMoney.Num(it, "returnable_qty") : OwnerJsonMoney.Num(it, "qty");
                    if (limit is not null)
                        max = limit.Known ? Math.Min(max, OwnerJsonMoney.FromDouble(limit.UnsoldByLine.GetValueOrDefault(lineId.Length > 0 ? lineId : "p:" + lineProduct, 0))) : 0m;
                    AddLine(lineProduct, SupplierReturnsWindow.Str(it, "product_name"),
                        SupplierReturnsWindow.Str(it, "unit"), OwnerJsonMoney.Num(it, "purchase_price"), max,
                        lineId, limit is null ? T("можно вернуть", "кайтарса болот", "returnable", "iade edilebilir", "qaytarish mumkin")
                            : T("можно вернуть (непроданное)", "кайтарса болот (сатылбаганы)", "returnable (unsold)", "iade edilebilir (satılmayan)", "qaytarish mumkin (sotilmagani)"),
                        SupplierReturnQty.ServerIsWeight(it));
                }
            if (_rows.Count == 0)
                _lines.Children.Add(Hint(T("В приходе нет товаров.", "Кириште товар жок.", "The delivery has no products.", "Girişte ürün yok.", "Kirimda mahsulot yo'q.")));
        }
        catch (Exception ex)
        {
            ShowError(T("Приход не загрузился: ", "Кириш жүктөлгөн жок: ", "The delivery didn't load: ", "Giriş yüklenmedi: ", "Kirim yuklanmadi: ") + ServerTelegramBotApi.DescribeFields(ex));
        }
    }

    private void AddLine(string productId, string name, string unit, decimal price, decimal max, string? receiptItemId, string maxLabel, bool? serverIsWeight = null)
    {
        if (productId.Length == 0)
            return;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var info = new StackPanel { Spacing = 1 };
        var title = new TextBlock { Text = name.Length > 0 ? name : "—", FontSize = 13.5, TextWrapping = TextWrapping.Wrap };
        Use(title, TextBlock.ForegroundProperty, "BrushText");
        var unitText = unit.Length > 0 ? unit : T("шт", "даана", "pcs", "adet", "dona");
        var meta = Hint($"{maxLabel}: {MoneyText.Qty(max)} {unitText} · {SupplierReturnsWindow.Money(price)}"); // 2026-12-24 (аудит №13, п. 6): количество по правилу языка
        // 2026-11-20: штрихкод товара — под названием (из каталога кассы; у товара без кода — «нет штрихкода»).
        var code = (ProductActions.Find(productId) is { } known && string.Equals(known.Id, productId, StringComparison.OrdinalIgnoreCase) ? known.Barcode ?? "" : "").Trim();
        var codeText = Hint(T("Штрихкод: ", "Штрихкод: ", "Barcode: ", "Barkod: ", "Shtrix-kod: ") + (code.Length > 0 ? code : T("нет", "жок", "none", "yok", "yo'q")));
        info.Children.Add(title);
        info.Children.Add(meta);
        info.Children.Add(codeText);
        row.Children.Add(info);
        // 2026-12-24 (баг от Умара, аудит владельца №12): весовой товар (карточка is_weight) и единицы кг, г, л, мл, м, м², м³, пог.м — дробь до 3 знаков (подсказка «0,000»), остальные — целые
        // 2026-12-24 (независимый аудит владельца №14, п. 9): признак «весовой» — с сервера (строка прихода / карточка), каталог ПК — запасной
        var fraction = SupplierReturnQty.AllowsFraction(unit, SupplierReturnQty.CardIsWeight(productId, serverIsWeight));
        // 2026-11-12 (UX): число — по центру высоты поля (было прижато к верхнему краю), поле — по центру строки с длинным названием, отступ от текста 12
        var qty = new TextBox { Width = 110, MinHeight = 44, Watermark = fraction ? "0,000" : "0", IsEnabled = max > 0, HorizontalContentAlignment = HorizontalAlignment.Right,
            VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        qty.TextChanged += (_, _) => UpdateTotal();
        // 2026-11-06 (В12, ДС-3): имя поля количества — товар (иначе диктор читает просто «0»).
        Avalonia.Automation.AutomationProperties.SetName(qty, T("Количество к возврату: ", "Кайтарылуучу саны: ", "Quantity to return: ", "İade adedi: ", "Qaytariladigan miqdor: ") + (name.Length > 0 ? name : "—"));
        Grid.SetColumn(qty, 1);
        row.Children.Add(qty);
        _lines.Children.Add(row);
        _rows.Add(new Line { ProductId = productId, Name = name, Unit = unitText, Price = price, Max = max, ReceiptItemId = receiptItemId, Qty = qty, Barcode = code, Fraction = fraction });
        if (_scanBox is not null)
            _scanBox.IsVisible = true; // 2026-11-20: есть строки возврата — поле скана видно
    }

    /// <summary>2026-11-20: скан штрихкода — строка возврата с этим кодом (основной или доп. штрихкод товара) получает +1, но не больше «можно вернуть». Нет такой строки — подсказка.</summary>
    private void ScanLine(string? raw)
    {
        var code = InvoiceBarcodeRules.Clean(raw);
        if (code.Length == 0)
            return;
        void Say(string text, bool warning)
        {
            _scanNote.Text = text;
            _scanNote.IsVisible = text.Length > 0;
            Use(_scanNote, TextBlock.ForegroundProperty, warning ? "BrushDanger" : "BrushTextSoft");
        }
        var tile = ProductCodeLookup.FindLocal(code, allowWeightLabel: false)?.Product;
        var row = _rows.FirstOrDefault(r => (tile is not null && string.Equals(r.ProductId, tile.Id, StringComparison.OrdinalIgnoreCase)) || InvoiceBarcodeRules.Same(r.Barcode, code));
        if (row is null)
        {
            Say(T($"Товара с кодом {code} нет в этом списке (его нет в выбранном приходе или у выбранного поставщика).", $"{code} коду бар товар бул тизмеде жок (тандалган кирүүдө же тандалган жеткирүүчүдө жок).",
                $"There is no product with code {code} in this list (not in the chosen delivery or at the chosen supplier).", $"{code} kodlu ürün bu listede yok (seçilen girişte veya seçilen tedarikçide yok).",
                $"{code} kodli mahsulot bu ro'yxatda yo'q (tanlangan kirimda yoki tanlangan yetkazib beruvchida yo'q)."), true);
            return;
        }
        var current = ParseQty(row.Qty.Text);
        // 2026-12-24 (аудит владельца №13, п. 2): весовая/дробная строка (кг, л, м…) — скан НЕ прибавляет 1 кг: этикетка не говорит, сколько возвращают,
        // а «+1» при «можно вернуть 0,4» сразу давало ошибку. Скан находит строку и ставит курсор в поле количества — кассир вводит вес (подсказка с пределом).
        if (row.Fraction)
        {
            row.Qty.Focus();
            row.Qty.SelectAll();
            var limitText = SupplierReturnQty.MaxText(row.Max, row.Unit);
            Say(T($"«{row.Name}»: введите вес или количество (можно вернуть до {limitText}).", $"«{row.Name}»: салмагын же санын жазыңыз ({limitText} чейин кайтарса болот).",
                $"“{row.Name}”: enter the weight or quantity (up to {limitText} can be returned).", $"«{row.Name}»: ağırlığı veya miktarı girin (en fazla {limitText} iade edilebilir).",
                $"«{row.Name}»: og'irlik yoki miqdorni kiriting ({limitText} gacha qaytarish mumkin)."), false);
            return;
        }
        if (row.Max > 0 && current + 1 > row.Max)
        {
            var already = SupplierReturnQty.MaxText(current, row.Unit); // 2026-12-24 (аудит №13, п. 6): по языку интерфейса и с единицей (было ru-RU без единицы)
            Say(T($"«{row.Name}»: уже {already} — больше, чем можно вернуть.", $"«{row.Name}»: мурунтан эле {already} — кайтарууга мүмкүндөн көп.",
                $"“{row.Name}”: already {already} — more than can be returned.", $"«{row.Name}»: zaten {already} — iade edilebilenden fazla.",
                $"«{row.Name}»: allaqachon {already} — qaytarish mumkin bo'lganidan ko'p."), true);
            return;
        }
        row.Qty.Text = MoneyText.Qty(current + 1);
        Say(T($"«{row.Name}»: {row.Qty.Text}.", $"«{row.Name}»: {row.Qty.Text}.", $"“{row.Name}”: {row.Qty.Text}.", $"«{row.Name}»: {row.Qty.Text}.", $"«{row.Name}»: {row.Qty.Text}."), false);
    }

    // 2026-12-24 (аудит владельца №13, п. 4): сумма возврата читает поле ТЕМ ЖЕ разборщиком, что и проверка при сохранении (SupplierReturnQty.Parse, decimal):
    // раньше «1 250» давало сумму 0, а «1e2» — сумму за 100 шт. при отказе сохранения.
    private static decimal ParseQty(string? text) => SupplierReturnQty.Parse(text) ?? 0m;

    private void UpdateTotal()
    {
        // 2026-11-06 (В12, ЖП Н-11): сумма строки — до копейки от нуля, как у прихода (раньше 0,125 × 1 показывалось и считалось по-разному → долг 0,01).
        var total = SupplierReturnMath.TotalM(_rows.Select(r => (ParseQty(r.Qty.Text), r.Price)));
        _total.Text = T("Сумма возврата: ", "Кайтаруунун суммасы: ", "Return amount: ", "İade tutarı: ", "Qaytarish summasi: ") + SupplierReturnsWindow.Money(total);
        if (_rows.Any(r => SupplierReturnMath.IsHalfKopeckM(ParseQty(r.Qty.Text), r.Price)))
            _total.Text += T(" · в сумме доли копейки: сервер может округлить иначе — после возврата проверьте долг поставщика",
                " · суммада тыйындын бөлүгү бар: сервер башкача тегеректеши мүмкүн — кайтаруудан кийин жеткирүүчүнүн карызын текшериңиз",
                " · the amount has a fraction of a tyiyn: the server may round it differently — check the supplier debt after the return",
                " · tutarda kuruşun kesri var: sunucu farklı yuvarlayabilir — iadeden sonra tedarikçi borcunu kontrol edin",
                " · summada tiyinning bo'lagi bor: server boshqacha yaxlitlashi mumkin — qaytarishdan keyin yetkazib beruvchi qarzini tekshiring");
        ApplyDebtNote(); // 2026-11-26: сумма возврата изменилась — «долг станет …» / «возврат больше долга» пересчитываются
    }

    private async Task SaveAsync()
    {
        HideError();
        if (SupplierId is not { } supplierId)
        {
            ShowError(T("Выберите поставщика.", "Жеткирүүчүнү тандаңыз.", "Choose a supplier.", "Tedarikçi seçin.", "Yetkazib beruvchini tanlang."));
            return;
        }
        var items = new List<Dictionary<string, object?>>();
        foreach (var r in _rows)
        {
            // 2026-12-24 (баг от Умара, аудит владельца №12): количество — decimal (1,250 — не 1,2499999); дробь до 3 знаков только у весовых и кг/г/л/мл/м/м²/м³/пог.м
            var qty = SupplierReturnQty.Parse(r.Qty.Text) ?? 0m;
            // 2026-11-12 (правка до проведения): «0» в строке = «эту строку не возвращаем» (как пустое поле), а не ошибка, мешавшая оформить остальные строки
            if (qty == 0 && (string.IsNullOrWhiteSpace(r.Qty.Text) || SupplierReturnEdit.ParseNumber(r.Qty.Text) == 0))
                continue;
            var piece = r.Unit is "шт" or "шт." or "даана" or "pcs" or "adet" or "dona" or ""; // 2026-11-12: «шт.» с точкой — тоже штучный (как SupplierReturnEditLine.IsPiece)
            // максимум — «можно вернуть» строки прихода (returnable_qty) как есть, без округления до целого
            var problem = SupplierReturnQty.Problem(qty, r.Max, r.Fraction, piece, r.Unit);
            if (problem is not null)
            {
                ShowError($"«{r.Name}»: {problem}.");
                return;
            }
            var item = new Dictionary<string, object?>
            {
                ["product_id"] = r.ProductId,
                ["qty"] = SupplierReturnQty.Format(qty, r.Fraction), // 2026-12-24 (аудит владельца №12): «1.250» — точка и 3 знака; штучные — «2»
                ["purchase_price"] = r.Price.ToString("0.####", CultureInfo.InvariantCulture),
            };
            if (r.ReceiptItemId is { Length: > 0 } rid)
                item["receipt_item_id"] = rid;
            items.Add(item);
        }
        if (items.Count == 0)
        {
            ShowError(T("Укажите количество хотя бы у одного товара.", "Жок дегенде бир товардын санын жазыңыз.", "Enter a quantity for at least one product.", "En az bir ürün için adet girin.", "Kamida bitta mahsulot uchun miqdor kiriting."));
            return;
        }
        // 2026-11-26 (ответ Умара 26.11): при причине «Другое» комментарий обязателен — иначе сервер вернёт 400; говорим об этом до отправки
        if (_reason == "other" && string.IsNullOrWhiteSpace(_comment.Text))
        {
            ShowError(T("Причина «Другое» — напишите комментарий: что случилось.", "Себеби «Башка» — комментарий жазыңыз: эмне болду.", "Reason “Other” — write a comment: what happened.",
                "Neden «Diğer» — bir yorum yazın: ne oldu.", "Sabab «Boshqa» — izoh yozing: nima bo'ldi."));
            return;
        }
        var body = new Dictionary<string, object?>
        {
            ["reason"] = _reason,
            ["comment"] = (_comment.Text ?? "").Trim(),
            ["compensation"] = ConsignmentSelected ? "none" : _compensation, // 2026-12-06 (ревью денег, п. 4)
            ["items"] = items,
        };
        if (_byReceipt && _receipt.SelectedIndex >= 0 && _receipt.SelectedIndex < _receipts.Count)
            body["receipt_id"] = _receipts[_receipt.SelectedIndex].Id;
        if (_compensation == "cash" && _cashbox.SelectedIndex >= 0 && _cashbox.SelectedIndex < _cashboxes.Count)
            body["cashbox_id"] = _cashboxes[_cashbox.SelectedIndex].Id;
        // 2026-11-26: «зачесть в долг», а долга нет или возврат больше долга — переспросить до отправки (иначе кассир не поймёт, куда делась разница)
        if (_supplierDebt is { } knownDebt && SupplierReturnOffset.Judge(knownDebt, CurrentTotal(), _compensation) is var advice && SupplierReturnOffset.NeedsConfirm(advice))
        {
            var ask = AdviceText(advice, knownDebt, CurrentTotal()) + "\n\n" + T("Оформить возврат так?", "Кайтарууну ушундай тариздейсизби?", "Register the return like this?", "İade böyle kaydedilsin mi?", "Qaytarish shunday rasmiylashtirilsinmi?");
            if (await PosMessageBox.ShowModalAsync(this, ask, Title ?? "", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning,
                    confirmText: T("Оформить", "Тариздөө", "Register", "Kaydet", "Rasmiylashtirish"), cancelText: T("Проверить", "Текшерүү", "Check", "Kontrol et", "Tekshirish")).ConfigureAwait(true) != System.Windows.MessageBoxResult.Yes)
                return;
        }
        if (!_shell.TryBeginBusy())
            return;
        _save.IsEnabled = false;
        try
        {
            _pendingSignature = null; // 2026-12-23: подпись — только этой попытки
            // 2026-11-26: долг «до» — свежий (пока открыто окно, его могли оплатить); не прочитался — берём показанный
            var debtBefore = await ReadSupplierDebtAsync(supplierId, 8).ConfigureAwait(true) ?? _supplierDebt;
            // 2026-10-30 (ТЗ 3.3-6): возврат уходит с ключом повтора (Idempotency-Key). Тот же состав при повторе после обрыва — тот же ключ,
            // сервер не проведёт возврат второй раз; новый состав — новый ключ.
            var signature = supplierId + "|" + string.Join(";", items.Select(i => i["product_id"] + ":" + i["qty"] + ":" + i["purchase_price"]).OrderBy(x => x, StringComparer.Ordinal))
                + "|" + body["reason"] + "|" + body["compensation"] + "|" + (body.TryGetValue("receipt_id", out var rid) ? rid : "");
            _pendingSignature = signature;
            var key = SupplierReturnKeyStore.Get(signature); // 2026-12-23 (п. 4): ключ на диске до отправки
            var posted = await new SupplierApiService(_api).PostReturnDetailedAsync(supplierId, body, key, CancellationToken.None).ConfigureAwait(true);
            var newId = posted.Id;
            SupplierReturnKeyStore.OnSuccess(signature);
            PosLogger.Log($"Возврат поставщику оформлен: {items.Count} строк(и), {_reason}, {_compensation}.", "INFO");
            _shell.EndBusy();
            ShowSaved(supplierId, newId, items.Count);
            _ = ShowDebtAfterAsync(supplierId, debtBefore, _compensation, posted.SupplierDebt); // 2026-11-26: долг «после» с сервера — «было → стало» вверху окна; 2026-11-26 (Умар 16:20): берётся из ответа возврата (supplier_debt)
        }
        catch (Exception ex)
        {
            if (_pendingSignature is { } sig)
                SupplierReturnKeyStore.OnError(sig, ex); // исход неизвестен — ключ остаётся на диске до выяснения
            _shell.EndBusy();
            _save.IsEnabled = true;
            ShowError(T("Не оформлено: ", "Тариздөлгөн жок: ", "Not saved: ", "Kaydedilmedi: ", "Rasmiylashtirilmadi: ") + ServerTelegramBotApi.DescribeFields(ex));
            PosLogger.Log($"Возврат поставщику: не оформлен ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>2026-11-26: долг перед поставщиком с сервера (kpis); null — не прочитался за <paramref name="seconds"/> с (связь, отказ).</summary>
    private async Task<double?> ReadSupplierDebtAsync(string supplierId, int seconds)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            return (await new SupplierApiService(_api).GetKpisAsync(supplierId, cts.Token).ConfigureAwait(true))?.Debt;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Возврат поставщику: долг поставщика {supplierId} не прочитан ({ex.GetType().Name}: {ex.Message}).", "INFO");
            return null;
        }
    }

    /// <summary>2026-11-26: после оформления перечитать долг поставщика и показать «было → стало». Зачёт, а долг не изменился, — один повтор через 1,5 с (сервер мог не успеть), потом красное предупреждение.</summary>
    private async Task ShowDebtAfterAsync(string supplierId, double? before, string compensation, double? serverAfter = null)
    {
        if (before is null)
            return;
        if (serverAfter is { } answered) // 2026-11-26 (Умар 16:20): ответ возврата уже несёт долг после возврата — повторного чтения и ожидания не нужно
        {
            ShowDebtResult(before, answered, compensation);
            return;
        }
        double? after = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            after = await ReadSupplierDebtAsync(supplierId, 10).ConfigureAwait(true);
            if (after is null || SupplierReturnOffset.Classify(before, after, compensation) != SupplierReturnOffset.Outcome.NotReduced)
                break;
            await Task.Delay(1500).ConfigureAwait(true);
        }
        ShowDebtResult(before, after, compensation);
    }

    /// <summary>2026-11-05, жалоба владельца: возврат оформлен — окно не закрывается, а предлагает «Распечатать накладную возврата» (без лишних окон).
    /// Список возвратов обновится по «Готово» (результат окна — true). Если сервер не вернул id возврата, накладную соберёт FindSavedReturnAsync.</summary>
    private void ShowSaved(string supplierId, string? newId, int lineCount)
    {
        _saved = true;
        var lines = _rows.Where(r => ParseQty(r.Qty.Text) > 0).Select(r => new SupplierReturnLine(r.Name, (double)ParseQty(r.Qty.Text), r.Unit, (double)r.Price,
            (double)SupplierReturnMath.LineTotalM(ParseQty(r.Qty.Text), r.Price))).ToList();
        _savedInfo = new SupplierReturnInfo(newId ?? "", supplierId, _suppliers.FirstOrDefault(x => x.Id == supplierId).Name ?? "",
            _byReceipt && _receipt.SelectedIndex >= 0 && _receipt.SelectedIndex < _receipts.Count ? _receipts[_receipt.SelectedIndex].Id : "",
            ServerClock.LocalNow, _reason, _compensation, lines.Sum(l => l.Total), "", (_comment.Text ?? "").Trim(), lines); // 2026-12-25 (аудит владельца №16, п. 8): время сервера
        _form.IsEnabled = false;
        _save.IsEnabled = true;
        _edit.IsVisible = true; // 2026-11-12: ошиблись в количестве/цене — «Править накладную» сразу здесь
        _save.Content = T("Распечатать накладную возврата", "Кайтаруу накладнойун басып чыгаруу", "Print the return waybill", "İade irsaliyesini yazdır", "Qaytarish yuk xatini chop etish");
        _cancel.Content = T("Готово", "Даяр", "Done", "Tamam", "Tayyor");
        // 2026-11-06 (В12, ДС-3): имена кнопок после «Возврат оформлен» — для экранного диктора.
        Avalonia.Automation.AutomationProperties.SetName(_save, _save.Content as string);
        Avalonia.Automation.AutomationProperties.SetName(_cancel, _cancel.Content as string);
        // 2026-11-12 (UX): коротко — «…Накладную можно распечатать» рядом с кнопкой «Распечатать накладную возврата» ломалось в подвале на 4 строки по два слова
        _total.Text = T($"✓ Возврат оформлен · {lineCount} поз.", $"✓ Кайтаруу тариздалды · {lineCount} поз.",
            $"✓ The return is registered · {lineCount} items", $"✓ İade kaydedildi · {lineCount} kalem", $"✓ Qaytarish rasmiylashtirildi · {lineCount} ta");
    }

    /// <summary>2026-11-12: для тестов окна — состояние «возврат оформлен» (кнопки «Готово», «Править накладную», «Распечатать накладную возврата»).</summary>
    public void ShowSavedForTests(string supplierId, string? newId, int lineCount) => ShowSaved(supplierId, newId, lineCount);

    /// <summary>2026-11-12 (аудит 12.11, Л-22): «Править накладную» не открылась (нет связи, ошибка) — что видит пользователь.</summary>
    public static string EditOpenFailedText => T(
        "Править накладную не удалось открыть: нет связи с сервером или ошибка. Проверьте интернет и нажмите «Править накладную» ещё раз. Возврат уже оформлен — повторно оформлять не нужно.",
        "Накладнойду оңдоону ачуу мүмкүн болгон жок: сервер менен байланыш жок же ката. Интернетти текшерип, «Накладнойду оңдоо» дагы басыңыз. Кайтаруу мурунтан таризделген — кайра тариздөөнүн кереги жок.",
        "Could not open waybill editing: no connection to the server or an error. Check the internet and press “Edit waybill” again. The return is already registered — do not register it again.",
        "İrsaliye düzenleme açılamadı: sunucu bağlantısı yok veya hata. İnterneti kontrol edip «İrsaliyeyi düzenle»ye tekrar basın. İade zaten kaydedildi — tekrar kaydetmeyin.",
        "Yuk xatini tahrirlashni ochib bo'lmadi: server bilan aloqa yo'q yoki xato. Internetni tekshirib, «Yuk xatini tahrirlash»ni yana bosing. Qaytarish allaqachon rasmiylashtirilgan — qayta rasmiylashtirmang.");

    /// <summary>2026-11-12 (аудит 12.11, Л-22): подмена открытия правки в тестах (null — настоящее ReturnEditFlows.EditSupplierReturnAsync).</summary>
    public static Func<Window, SupplierReturnInfo, string, ReturnEditApi?, Task<bool>>? EditOpenerForTests { get; set; }

    /// <summary>2026-11-12 (аудит 12.11, Л-22): для тестов — нажатие «Править накладную» после оформления.</summary>
    public Task EditSavedForTestsAsync() => EditSavedAsync();

    /// <summary>2026-11-12 (аудит 12.11, Л-22): для тестов — текст красной строки ошибки окна (пусто, если скрыта).</summary>
    public string ErrorTextForTests => _error.IsVisible ? _error.Text ?? "" : "";

    private async Task PrintSavedAsync()
    {
        if (_savedInfo is not { } info)
            return;
        _save.IsEnabled = false;
        try
        {
            await SupplierReturnDocUi.RunAsync(this, SupplierReturnDocUi.Format.Print, () => FindSavedReturnAsync(info), null, text => _total.Text = text).ConfigureAwait(true);
        }
        finally
        {
            _save.IsEnabled = true;
        }
    }

    /// <summary>2026-11-12: «Править накладную» только что оформленного возврата — общий шаг ReturnEditFlows.EditSupplierReturnAsync (свежая карточка, PIN, 24 ч по серверу);
    /// печать после правки берёт состав с сервера (SupplierReturnDocUi сливает карточку).</summary>
    private async Task EditSavedAsync()
    {
        if (_savedInfo is not { } info)
            return;
        _edit.IsEnabled = false;
        _save.IsEnabled = false;
        try
        {
            // 2026-11-12 (аудит С-10): править можно только по id из ответа сервера — раньше при пустом id возврат искался «тот же поставщик, та же сумма, не старше 30 минут» и мог найтись другой
            // документ (два одинаковых возврата подряд). Нет id — отправляем в список, где у каждого возврата своя кнопка «Править накладную».
            if (info.Id.Length == 0)
            {
                ShowError(T("Сервер не сообщил номер оформленного возврата, поэтому править его отсюда нельзя. Закройте окно и нажмите «Править накладную» у этого возврата в списке «Возвраты поставщикам».",
                    "Сервер тариздалган кайтаруунун номерин билдирген жок, ошондуктан муну бул жерден оңдоого болбойт. Терезени жаап, «Жеткирүүчүлөргө кайтаруулар» тизмесинен ушул кайтарууга «Накладнойду оңдоо» басыңыз.",
                    "The server did not report the number of the registered return, so it cannot be edited from here. Close the window and press “Edit waybill” for this return in the “Returns to suppliers” list.",
                    "Sunucu kaydedilen iadenin numarasını bildirmedi, bu yüzden buradan düzenlenemez. Pencereyi kapatın ve «Tedarikçilere iadeler» listesinde bu iade için «İrsaliyeyi düzenle»ye basın.",
                    "Server rasmiylashtirilgan qaytarish raqamini bildirmadi, shuning uchun uni bu yerdan tahrirlab bo'lmaydi. Oynani yoping va «Yetkazib beruvchilarga qaytarishlar» ro'yxatida shu qaytarish uchun «Yuk xatini tahrirlash»ni bosing."));
                return;
            }
            var found = info;
            var open = EditOpenerForTests ?? ReturnEditFlows.EditSupplierReturnAsync; // 2026-11-12 (Л-22): тесты подменяют открытие правки (сбой без окон)
            if (await open(this, found, ReturnEditFlows.SupplierNumber(found), null).ConfigureAwait(true))
                _total.Text = T("Накладная возврата изменена — при печати возьмётся новый состав.", "Кайтаруу накладнойу өзгөртүлдү — басып чыгарганда жаңы курамы алынат.",
                    "The return waybill was changed — printing will use the new contents.", "İade irsaliyesi değiştirildi — yazdırmada yeni içerik kullanılacak.",
                    "Qaytarish yuk xati o'zgartirildi — chop etishda yangi tarkib olinadi.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Возврат поставщику: правка после оформления не открылась ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            // 2026-11-12 (аудит 12.11, Л-22): раньше ошибка была только в журнале — на экране ничего; теперь красной строкой ошибки окна (без сырого текста исключения)
            ShowError(EditOpenFailedText);
        }
        finally
        {
            _edit.IsEnabled = true;
            _save.IsEnabled = true;
        }
    }

    /// <summary>Найти только что оформленный возврат на сервере (по id из ответа; нет id — самый новый у поставщика с той же суммой). Не нашли —
    /// накладная строится из того, что ввели в окне (номер тогда короткий код).</summary>
    private async Task<SupplierReturnInfo> FindSavedReturnAsync(SupplierReturnInfo local)
    {
        // 2026-12-25 (аудит владельца №16, п. 8): строк в списке нет — сверяем по сумме и времени, как раньше; есть — число строк и количества совпадают
        static bool SameLines(SupplierReturnInfo server, SupplierReturnInfo mine) =>
            server.Lines.Count == 0 || server.Lines.Count == mine.Lines.Count
            && server.Lines.Select(l => Math.Round(l.Qty, 3)).OrderBy(q => q).SequenceEqual(mine.Lines.Select(l => Math.Round(l.Qty, 3)).OrderBy(q => q));
        if (local.Id.Length > 0)
            return local;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var list = await new SupplierApiService(_api).GetReturnsAsync(local.SupplierId, cts.Token).ConfigureAwait(true);
            // 2026-12-25 (аудит владельца №16, п. 8): «не старше 30 минут» — по времени сервера (часы ПК могут отставать и подхватить старый возврат); если сервер отдал строки —
            // ещё и тот же состав (число строк и количества), а не одна сумма.
            var since = ServerClock.LocalNow.AddMinutes(-30);
            var found = list.FirstOrDefault(r => Math.Abs(r.Total - local.Total) < 0.01 && (r.CreatedAt is null || r.CreatedAt >= since) && SameLines(r, local));
            if (found is not null)
            {
                _savedInfo = found;
                return found;
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Возврат поставщику: оформленный возврат на сервере не найден ({ex.Message}) — накладная из данных окна.", "INFO");
        }
        return local;
    }

    private TextBlock Hint(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        Use(t, TextBlock.ForegroundProperty, "BrushTextSoft");
        return t;
    }

    private void ShowError(string text)
    {
        _error.Text = text;
        _error.IsVisible = true;
    }

    private void HideError() => _error.IsVisible = false;

    private void Use(AvaloniaObject target, AvaloniaProperty property, string key) =>
        target.Bind(property, (target is Control own ? own : this).GetResourceObservable(key));
}
