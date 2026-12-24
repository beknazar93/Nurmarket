using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>
/// 2026-12-18 (ТЗ «ИИ-контроль кассы», п. 3.5, платный модуль): окно «Контроль кассы» в программе владельца. Светофор по кассирам за сегодня / 7 / 30 дней
/// (сравнение с их же обычными цифрами за 28 дней и с остальными кассирами — <see cref="CashierNorm"/>), фильтры (кассир, вид, «только непроверенные»),
/// карточка кассира с цифрами «сейчас / обычно», список необычных чеков с переходом в чек, кнопки «Открыть чеки», «Всё в порядке», «Включить PIN этому кассиру»,
/// выгрузка в Excel и утренняя сводка за вчера. Все цифры — из журнала этого компьютера; касса ничего не обвиняет, пишет «необычно, проверьте».
/// Без подключённого модуля окно только объясняет, что нужно подключить (базовый журнал подозрительных операций работает и так).
/// Разметка — одна прокручиваемая колонка: фильтры в WrapPanel, текст переносится, поля не налезают друг на друга на окне 1000×820 и выше.
/// </summary>
public sealed class CashControlWindow : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private readonly Func<CashControlSnapshot> _load;
    private readonly Func<bool> _available;
    private readonly Func<DateTimeOffset> _now;
    private readonly CancellationTokenSource _closing = new();

    private readonly TextBlock _status = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private readonly Border _locked = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 12), IsVisible = false };
    private readonly Border _summaryBox = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 12), IsVisible = false };
    private readonly TextBlock _summaryText = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _filters = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 2) };
    private readonly Button[] _periods = [new(), new(), new()];
    private readonly ComboBox _cashier = new() { MinHeight = 44, MinWidth = 200 };
    private readonly ComboBox _kind = new() { MinHeight = 44, MinWidth = 220 };
    private readonly CheckBox _onlyUnreviewed = new() { MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Button _export = new() { MinHeight = 44, Padding = new Thickness(16, 0), IsEnabled = false };
    private readonly Button _rules = new() { MinHeight = 44, Padding = new Thickness(16, 0) };
    private readonly StackPanel _cards = new() { Spacing = 8 };
    private readonly StackPanel _eventsBox = new() { Spacing = 4 };
    private readonly StackPanel _body = new() { Spacing = 8 };
    private readonly Control _eventsHeader;

    private int _period = 1; // 0 — сегодня, 1 — 7 дней, 2 — 30 дней
    private CashControlSnapshot? _data;
    private List<CashierNormRow> _rows = [];
    private DateTimeOffset _from, _to;
    private bool _updating;

    public CashControlWindow() : this(null, null, null)
    {
    }

    /// <param name="load">Откуда брать данные (для проверок); по умолчанию — журнал этого компьютера.</param>
    /// <param name="available">Подключён ли модуль (для проверок); по умолчанию — <see cref="AiCashControlFeature.IsAvailable"/>.</param>
    /// <param name="now">Текущее время (для проверок).</param>
    public CashControlWindow(Func<CashControlSnapshot>? load, Func<bool>? available, Func<DateTimeOffset>? now)
    {
        _load = load ?? (() => CashControlData.Load(AntiFraudSettingsStore.Current.Fraud));
        _available = available ?? (() => AiCashControlFeature.IsAvailable);
        _now = now ?? (() => DateTimeOffset.Now);
        Title = T("Контроль кассы", "Касса көзөмөлү", "Cash control", "Kasa kontrolü", "Kassa nazorati");
        Width = 1000;
        Height = 760;
        MinWidth = 640;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("BrushWindowBackdrop"));
        EscapeKey.Attach(this);
        Closed += (_, _) => _closing.Cancel();

        AutomationProperties.SetName(_cashier, T("Кассир", "Кассир", "Cashier", "Kasiyer", "Kassir"));
        AutomationProperties.SetName(_kind, T("Вид действия", "Аракеттин түрү", "Kind of action", "İşlem türü", "Harakat turi"));
        var names = new[]
        {
            T("Сегодня", "Бүгүн", "Today", "Bugün", "Bugun"),
            T("7 дней", "7 күн", "7 days", "7 gün", "7 kun"),
            T("30 дней", "30 күн", "30 days", "30 gün", "30 kun"),
        };
        for (var i = 0; i < _periods.Length; i++)
        {
            var p = i;
            _periods[i].Content = names[i];
            _periods[i].MinHeight = 44;
            _periods[i].Padding = new Thickness(16, 0);
            _periods[i].Click += (_, _) => { _period = p; Rebuild(); };
        }
        _onlyUnreviewed.Content = T("Только непроверенные", "Текшерилбегендер гана", "Only unreviewed", "Yalnızca kontrol edilmemiş", "Faqat tekshirilmaganlar");
        _onlyUnreviewed.IsCheckedChanged += (_, _) => { if (!_updating) Rebuild(); };
        _cashier.SelectionChanged += (_, _) => { if (!_updating) Rebuild(); };
        _kind.SelectionChanged += (_, _) => { if (!_updating) Rebuild(); };
        _export.Content = T("Выгрузить в Excel", "Excel'ге жүктөө", "Export to Excel", "Excel'e aktar", "Excel'ga yuklash");
        _export.Classes.Add("sec-outline");
        _export.Click += async (_, _) => await ExportAsync().ConfigureAwait(true);
        _rules.Content = T("Правила и пороги…", "Эрежелер жана чектер…", "Rules and thresholds…", "Kurallar ve eşikler…", "Qoidalar va chegaralar…");
        _rules.Classes.Add("sec-outline");
        _rules.Click += async (_, _) => await FraudWindow.ShowAsync(this).ConfigureAwait(true);
        Soft(_status);
        PanelLook(_locked);
        PanelLook(_summaryBox);

        var head = new StackPanel { Spacing = 4 };
        head.Children.Add(Strong(new ThemedText("NurFontTitle") { Text = Title, TextWrapping = TextWrapping.Wrap }));
        head.Children.Add(Soft(new ThemedText("NurFontCaption")
        {
            TextWrapping = TextWrapping.Wrap,
            Text = T("Светофор по кассирам: сравнение с их же обычными цифрами за 28 дней и с остальными кассирами. Касса ничего не обвиняет — пишет «необычно, проверьте»; решаете вы.",
                "Кассирлер боюнча светофор: алардын 28 күндөгү адаттагы сандары жана башка кассирлер менен салыштыруу. Касса эч кимди айыптабайт — «адаттан тыш, текшериңиз» деп жазат; чечимди сиз кабыл аласыз.",
                "A traffic light per cashier: compared with their own usual figures over 28 days and with the other cashiers. The till accuses nobody — it says “unusual, please check”; you decide.",
                "Kasiyer başına trafik ışığı: kendi 28 günlük olağan rakamları ve diğer kasiyerlerle karşılaştırma. Kasa kimseyi suçlamaz — «alışılmadık, kontrol edin» der; karar sizindir.",
                "Kassirlar bo'yicha svetofor: ularning 28 kunlik odatiy raqamlari va boshqa kassirlar bilan solishtirish. Kassa hech kimni ayblamaydi — «odatiy emas, tekshiring» deb yozadi; qaror sizniki."),
        }));

        BuildLocked();
        _summaryBox.Child = _summaryText;
        void Add(Control c, string? caption = null)
        {
            var cell = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 10, 6), VerticalAlignment = VerticalAlignment.Bottom };
            cell.Children.Add(Soft(new ThemedText("NurFontCaption") { Text = caption ?? " " }));
            cell.Children.Add(c);
            _filters.Children.Add(cell);
        }
        foreach (var b in _periods)
            Add(b);
        Add(_cashier, T("Кассир", "Кассир", "Cashier", "Kasiyer", "Kassir"));
        Add(_kind, T("Вид", "Түрү", "Kind", "Tür", "Turi"));
        Add(_onlyUnreviewed);
        Add(_export);
        Add(_rules);

        _eventsHeader = Strong(new ThemedText("NurFontSubtitle") { Text = T("Необычные чеки и действия", "Адаттан тыш чектер жана аракеттер", "Unusual receipts and actions", "Alışılmadık fişler ve işlemler", "Odatiy bo'lmagan cheklar va harakatlar"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        _body.Children.Add(_summaryBox);
        _body.Children.Add(_filters);
        _body.Children.Add(_status);
        _body.Children.Add(_cards);
        _body.Children.Add(_eventsHeader);
        _body.Children.Add(_eventsBox);

        var layout = new StackPanel { Spacing = 8, Margin = new Thickness(20, 14, 20, 16) };
        layout.Children.Add(head);
        layout.Children.Add(_locked);
        layout.Children.Add(_body);
        Content = new ScrollViewer
        {
            Content = layout,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        UpdatePeriodButtons();
        Opened += async (_, _) => await LoadAsync().ConfigureAwait(true);
    }

    /// <summary>Открыть окно (одно на программу). Вызывает только программа владельца (или касса с её разделами).</summary>
    public static void Open(Window? owner)
    {
        const string key = "CashControlWindow";
        if (WindowSingleton.TryActivate(key))
            return;
        var window = new CashControlWindow();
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

    private void BuildLocked()
    {
        var box = new StackPanel { Spacing = 8 };
        box.Children.Add(Strong(new ThemedText("NurFontSubtitle")
        {
            TextWrapping = TextWrapping.Wrap,
            Text = T("Модуль «ИИ-контроль кассы» не подключён", "«Кассаны ИИ менен көзөмөлдөө» модулу туташтырылган эмес", "The “AI cash control” module is not connected", "«Yapay zekâ kasa kontrolü» modülü bağlı değil", "«Kassani AI nazorati» moduli ulanmagan"),
        }));
        box.Children.Add(Soft(new ThemedText("NurFontBody")
        {
            TextWrapping = TextWrapping.Wrap,
            Text = T("Подключите его в «Маркетплейсе»: здесь появятся светофор по кассирам, сводка за вчера и список необычных чеков. Базовый журнал подозрительных операций и Telegram работают и без модуля — правила настраиваются кнопкой ниже.",
                "Аны «Маркетплейстен» туташтырыңыз: бул жерде кассирлер боюнча светофор, кечээки жыйынтык жана адаттан тыш чектердин тизмеси пайда болот. Шектүү операциялардын негизги журналы жана Telegram модулсуз да иштейт — эрежелер төмөнкү баскыч менен жөндөлөт.",
                "Connect it in the Marketplace: a traffic light per cashier, the summary for yesterday and the list of unusual receipts will appear here. The basic suspicious operations journal and Telegram work without the module — the rules are set with the button below.",
                "Pazaryerinden bağlayın: burada kasiyer başına trafik ışığı, dünün özeti ve alışılmadık fişlerin listesi görünecek. Temel şüpheli işlem günlüğü ve Telegram modülsüz de çalışır — kurallar aşağıdaki düğmeyle ayarlanır.",
                "Uni «Marketpleys»da ulang: bu yerda kassirlar bo'yicha svetofor, kechagi xulosa va odatiy bo'lmagan cheklar ro'yxati paydo bo'ladi. Shubhali amallarning asosiy jurnali va Telegram modulsiz ham ishlaydi — qoidalar quyidagi tugma bilan sozlanadi."),
        }));
        var rules = new Button { MinHeight = 44, Padding = new Thickness(16, 0), HorizontalAlignment = HorizontalAlignment.Left, Content = T("Правила и пороги…", "Эрежелер жана чектер…", "Rules and thresholds…", "Kurallar ve eşikler…", "Qoidalar va chegaralar…") };
        rules.Classes.Add("sec-outline");
        rules.Click += async (_, _) => await FraudWindow.ShowAsync(this).ConfigureAwait(true);
        box.Children.Add(rules);
        _locked.Child = box;
    }

    private void UpdatePeriodButtons()
    {
        for (var i = 0; i < _periods.Length; i++)
        {
            _periods[i].Classes.Remove("sec-primary");
            _periods[i].Classes.Remove("sec-outline");
            _periods[i].Classes.Add(i == _period ? "sec-primary" : "sec-outline");
        }
    }

    // ------------------------------------------------------------------ данные

    private async Task LoadAsync()
    {
        var on = _available();
        _locked.IsVisible = !on;
        _body.IsVisible = on;
        if (!on)
            return;
        _status.Text = T("Загрузка…", "Жүктөлүүдө…", "Loading…", "Yükleniyor…", "Yuklanmoqda…");
        try
        {
            _data = await Task.Run(_load, _closing.Token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Контроль кассы: данные не загружены ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            _status.Text = T("Не удалось загрузить данные.", "Маалыматты жүктөө мүмкүн болгон жок.", "Could not load the data.", "Veriler yüklenemedi.", "Ma'lumotlarni yuklab bo'lmadi.");
            return;
        }
        var sum = CashControlSummary.Build(_data, _now());
        _summaryText.Text = sum.Text;
        _summaryBox.IsVisible = true;
        Rebuild();
    }

    private bool Reviewed(FraudEvent e) => _data is not null && FraudReviewStore.Factor(e, _data.Reviews) <= 0;

    private (DateTimeOffset From, DateTimeOffset To) Range()
    {
        var now = _now();
        var to = now.AddMinutes(1);
        var today = new DateTimeOffset(now.LocalDateTime.Date, now.Offset);
        return (today.AddDays(_period == 0 ? 0 : _period == 1 ? -6 : -29), to);
    }

    /// <summary>Пересчёт светофора и перерисовка по выбранному периоду и фильтрам.</summary>
    private void Rebuild()
    {
        if (_data is null)
            return;
        UpdatePeriodButtons();
        (_from, _to) = Range();
        _rows = CashierNorm.Compute(_data.Events, _data.Tally, _data.Reviews, _from, _to);

        // списки фильтров: кассиры и виды — из данных периода; выбор сохраняется, пока он есть
        var prevCashier = _cashier.SelectedItem as string;
        var prevKind = (_kind.SelectedItem as KindItem)?.Kind;
        _updating = true;
        var all = T("Все кассиры", "Бардык кассирлер", "All cashiers", "Tüm kasiyerler", "Barcha kassirlar");
        var cashiers = new List<string> { all };
        cashiers.AddRange(_rows.Select(r => StaffNames.Show(r.Cashier) ?? r.Cashier).Distinct(StringComparer.CurrentCultureIgnoreCase));
        _cashier.ItemsSource = cashiers;
        _cashier.SelectedIndex = prevCashier is not null && cashiers.Contains(prevCashier) ? cashiers.IndexOf(prevCashier) : 0;
        var kinds = new List<KindItem> { new(null, T("Все виды", "Бардык түрлөр", "All kinds", "Tüm türler", "Barcha turlar")) };
        kinds.AddRange(_rows.SelectMany(r => r.RecentEvents).Select(e => e.Kind).Distinct().OrderBy(k => k).Select(k => new KindItem(k, FraudText.Title(k))));
        _kind.ItemsSource = kinds;
        _kind.SelectedIndex = Math.Max(0, kinds.FindIndex(k => k.Kind == prevKind));
        _updating = false;

        var cashierFilter = _cashier.SelectedIndex > 0 ? _cashier.SelectedItem as string : null;
        var kindFilter = (_kind.SelectedItem as KindItem)?.Kind;

        _cards.Children.Clear();
        var shown = _rows.Where(r => cashierFilter is null || string.Equals(StaffNames.Show(r.Cashier) ?? r.Cashier, cashierFilter, StringComparison.CurrentCultureIgnoreCase)).ToList();
        foreach (var r in shown)
            _cards.Children.Add(CashierCard(r));

        var events = shown.SelectMany(r => r.RecentEvents)
            .Where(e => kindFilter is null || e.Kind == kindFilter)
            .Where(e => !_onlyUnreviewed.IsChecked.GetValueOrDefault() || !Reviewed(e))
            .OrderByDescending(e => e.At).ToList();
        _eventsBox.Children.Clear();
        const int Max = 60;
        if (events.Count == 0)
            _eventsBox.Children.Add(Soft(new ThemedText("NurFontBody")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = T("За выбранный период необычных действий нет.", "Тандалган мезгилде адаттан тыш аракеттер жок.", "No unusual actions for the chosen period.", "Seçilen dönemde alışılmadık işlem yok.", "Tanlangan davrda odatiy bo'lmagan harakatlar yo'q."),
            }));
        foreach (var e in events.Take(Max))
            _eventsBox.Children.Add(EventRow(e));
        _status.Text = _rows.Count == 0
            ? T("За выбранный период нет ни чеков, ни событий.", "Тандалган мезгилде чектер да, окуялар да жок.", "No receipts or events for the chosen period.", "Seçilen dönemde fiş veya olay yok.", "Tanlangan davrda cheklar ham, voqealar ham yo'q.")
            : T($"Кассиров: {shown.Count}. Показано необычных действий: {Math.Min(events.Count, Max)} из {events.Count}. Данные — журнал этого компьютера.",
                $"Кассирлер: {shown.Count}. Адаттан тыш аракеттер: {Math.Min(events.Count, Max)} / {events.Count}. Маалымат — ушул компьютердин журналы.",
                $"Cashiers: {shown.Count}. Unusual actions shown: {Math.Min(events.Count, Max)} of {events.Count}. The data is this computer's journal.",
                $"Kasiyer: {shown.Count}. Gösterilen alışılmadık işlem: {Math.Min(events.Count, Max)} / {events.Count}. Veriler bu bilgisayarın günlüğünden.",
                $"Kassirlar: {shown.Count}. Odatiy bo'lmagan harakatlar: {Math.Min(events.Count, Max)} / {events.Count}. Ma'lumot — shu kompyuter jurnali.");
        _export.IsEnabled = _rows.Count > 0;
    }

    private sealed record KindItem(string? Kind, string Title)
    {
        public override string ToString() => Title;
    }

    // ------------------------------------------------------------------ карточка кассира и строка события

    private static string StatusText(NormStatus s) => s switch
    {
        NormStatus.Check => T("Проверьте", "Текшериңиз", "Please check", "Kontrol edin", "Tekshiring"),
        NormStatus.Attention => T("Обратите внимание", "Көңүл буруңуз", "Attention", "Dikkat", "E'tibor bering"),
        _ => T("В норме", "Нормада", "Normal", "Normal", "Me'yorda"),
    };

    private static string Num(double v) => v.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture);

    private Control CashierCard(CashierNormRow r)
    {
        var who = StaffNames.Show(r.Cashier) ?? r.Cashier;
        var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10) };
        PanelLook(card);
        var col = new StackPanel { Spacing = 6 };

        // верхняя строка: цветной кружок, имя, статус — имя переносится, статус не наезжает на него (две строки сетки)
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var dot = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        dot.Bind(Border.BackgroundProperty, dot.GetResourceObservable(r.Status switch { NormStatus.Check => "BrushDanger", NormStatus.Attention => "BrushWarning", _ => "BrushSuccess" }));
        Grid.SetColumn(dot, 0);
        top.Children.Add(dot);
        var titles = new StackPanel { Spacing = 2 };
        titles.Children.Add(Strong(new ThemedText("NurFontSubtitle") { Text = $"{who} — {StatusText(r.Status)}", TextWrapping = TextWrapping.Wrap }));
        titles.Children.Add(Soft(new ThemedText("NurFontCaption")
        {
            TextWrapping = TextWrapping.Wrap,
            Text = T($"За период: {r.RecentReceipts} чеков на {MoneyText.Som(r.RecentRevenue)}.", $"Мезгилде: {r.RecentReceipts} чек, {MoneyText.Som(r.RecentRevenue)}.", $"For the period: {r.RecentReceipts} receipts for {MoneyText.Som(r.RecentRevenue)}.", $"Dönemde: {r.RecentReceipts} fiş, {MoneyText.Som(r.RecentRevenue)}.", $"Davrda: {r.RecentReceipts} chek, {MoneyText.Som(r.RecentRevenue)}.")
                + (r.FewData ? " " + T("Мало данных (меньше 50 чеков): сравнение только с другими кассирами.", "Маалымат аз (50 чектен аз): башка кассирлер менен гана салыштыруу.", "Little data (under 50 receipts): compared with the other cashiers only.", "Az veri (50 fişten az): yalnızca diğer kasiyerlerle karşılaştırılır.", "Ma'lumot kam (50 ta chekdan kam): faqat boshqa kassirlar bilan solishtiriladi.") : ""),
        }));
        Grid.SetColumn(titles, 1);
        top.Children.Add(titles);
        col.Children.Add(top);

        // цифры «сейчас / обычно» по видам действий: только те, где что-то было
        foreach (var c in r.Cells.Where(c => c.Recent > 0 || c.Base > 0))
        {
            var line = T($"{CashierNorm.GroupName(c.Group)}: {Num(c.Recent)} за период, {Num(c.RecentPer100)} на 100 чеков (обычно {Num(c.BasePer100)}, у остальных {Num(c.StorePer100)})",
                $"{CashierNorm.GroupName(c.Group)}: мезгилде {Num(c.Recent)}, 100 чекке {Num(c.RecentPer100)} (адатта {Num(c.BasePer100)}, калгандарда {Num(c.StorePer100)})",
                $"{CashierNorm.GroupName(c.Group)}: {Num(c.Recent)} for the period, {Num(c.RecentPer100)} per 100 receipts (usually {Num(c.BasePer100)}, others {Num(c.StorePer100)})",
                $"{CashierNorm.GroupName(c.Group)}: dönemde {Num(c.Recent)}, 100 fişte {Num(c.RecentPer100)} (olağan {Num(c.BasePer100)}, diğerleri {Num(c.StorePer100)})",
                $"{CashierNorm.GroupName(c.Group)}: davrda {Num(c.Recent)}, 100 chekka {Num(c.RecentPer100)} (odatda {Num(c.BasePer100)}, boshqalarda {Num(c.StorePer100)})");
            var t = new ThemedText("NurFontBody") { Text = (c.Deviates ? "⚠ " : "") + line + (c.Deviates ? " — " + T("необычно", "адаттан тыш", "unusual", "alışılmadık", "odatiy emas") : ""), TextWrapping = TextWrapping.Wrap };
            col.Children.Add(c.Deviates ? Strong(t) : Soft(t));
        }

        // кнопки (3.4): открыть чеки, всё в порядке, PIN этому кассиру
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        Button Btn(string text, bool primary, Action click)
        {
            var b = new Button { Content = text, MinHeight = 44, Padding = new Thickness(14, 0), Margin = new Thickness(0, 0, 8, 6) };
            b.Classes.Add(primary ? "sec-primary" : "sec-outline");
            b.Click += (_, _) => click();
            buttons.Children.Add(b);
            return b;
        }
        Btn(T("Открыть чеки", "Чектерди ачуу", "Open receipts", "Fişleri aç", "Cheklarni ochish"), true, () => FocusCashier(who));
        var unreviewed = r.RecentEvents.Where(e => !Reviewed(e)).ToList();
        var ok = Btn(T("Всё в порядке", "Баары иретинде", "All fine", "Sorun yok", "Hammasi joyida"), false, () => MarkOk(unreviewed));
        ok.IsEnabled = unreviewed.Count > 0;
        var hasPin = AntiFraudSettingsStore.Current.Guard.PinCashiers.Any(c => FraudAnalyzer.SameCashier(c, r.Cashier));
        Btn(hasPin ? T("Выключить PIN этому кассиру", "Ушул кассирге PINди өчүрүү", "Turn off PIN for this cashier", "Bu kasiyerin PIN'ini kapat", "Shu kassirga PINni o'chirish") : T("Включить PIN этому кассиру", "Ушул кассирге PIN күйгүзүү", "Turn on PIN for this cashier", "Bu kasiyere PIN aç", "Shu kassirga PIN yoqish"), false, () => TogglePin(r.Cashier, !hasPin));
        col.Children.Add(buttons);
        card.Child = col;
        return card;
    }

    private Control EventRow(FraudEvent e)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var who = StaffNames.Show(e.Cashier) ?? e.Cashier;
        var text = new ThemedText("NurFontBody")
        {
            Text = $"{e.At.LocalDateTime:dd.MM HH:mm} · {who} · {FraudText.Describe(e)}" + (Reviewed(e) ? " · " + T("проверено", "текшерилди", "reviewed", "kontrol edildi", "tekshirildi") : ""),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(Reviewed(e) ? Soft(text) : text);
        var saleId = !string.IsNullOrWhiteSpace(e.SaleId) ? e.SaleId : e.SaleIds?.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(saleId))
        {
            var open = new Button { Content = T("Чек", "Чек", "Receipt", "Fiş", "Chek"), MinHeight = 44, Padding = new Thickness(14, 0), Margin = new Thickness(8, 0, 0, 0) };
            open.Classes.Add("sec-outline");
            open.Click += async (_, _) => await OpenReceiptAsync(saleId!, open).ConfigureAwait(true);
            Grid.SetColumn(open, 1);
            row.Children.Add(open);
        }
        return row;
    }

    // ------------------------------------------------------------------ действия

    /// <summary>«Открыть чеки»: список ниже сужается до этого кассира (у каждой строки — кнопка «Чек»).</summary>
    private void FocusCashier(string who)
    {
        var i = (_cashier.ItemsSource as List<string>)?.FindIndex(c => string.Equals(c, who, StringComparison.CurrentCultureIgnoreCase)) ?? -1;
        if (i > 0)
            _cashier.SelectedIndex = i;
        _eventsHeader.BringIntoView();
    }

    /// <summary>«Всё в порядке»: события отмечаются проверенными — не считаются в норму, похожие 30 дней весят вдвое меньше (п. 3.2 ТЗ).</summary>
    private void MarkOk(IReadOnlyList<FraudEvent> events)
    {
        if (events.Count == 0 || _data is null)
            return;
        FraudReviewStore.MarkReviewed(events);
        _data = _data with { Reviews = FraudReviewStore.ReadAll() };
        Rebuild();
    }

    private void TogglePin(string cashier, bool on)
    {
        if (!ActionGuard.EnsureCanChangeProtection())
            return;
        AntiFraudSettingsStore.Update(d =>
        {
            d.Guard.PinCashiers.RemoveAll(c => FraudAnalyzer.SameCashier(c, cashier));
            if (on)
                d.Guard.PinCashiers.Add(cashier);
        });
        PosLogger.Log($"Контроль кассы: PIN кассиру «{cashier}» {(on ? "включён" : "выключен")} владельцем.", "SECURITY");
        Rebuild();
    }

    /// <summary>Чек сервера тем же окном, что в «Подозрительных операциях».</summary>
    private async Task OpenReceiptAsync(string saleId, Button button)
    {
        button.IsEnabled = false;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var json = await App.SalesApi.PosSaleGetAsync(saleId, cts.Token).ConfigureAwait(true);
            var card = SaleReceiptCardData.Build(json, SalesWindow.TryReceiptNumber(json), SalesWindow.ReadSaleDiscount(json), SalesWindow.ReadSaleTotal(json));
            await PosDialogHost.ShowAsync(new ReceiptViewDialog(card, null), this).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Контроль кассы: чек {saleId} не открыт ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            _status.Text = T("Чек не открылся: нет связи с сервером или чек не найден.", "Чек ачылган жок: сервер менен байланыш жок же чек табылган жок.", "The receipt did not open: no connection to the server or the receipt was not found.",
                "Fiş açılmadı: sunucuyla bağlantı yok veya fiş bulunamadı.", "Chek ochilmadi: server bilan aloqa yo'q yoki chek topilmadi.");
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private async Task ExportAsync()
    {
        if (_rows.Count == 0)
            return;
        // 2026-12-23: аудит владельца №3 — право «Выгрузка отчётов» во всех выгрузках отчётов.
        if (!NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(TopLevel.GetTopLevel(this) as Window, NurMarketKassa.Services.FuncRights.ExportReports))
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
            Title = T("Сохранить отчёт в Excel", "Отчётту Excel форматында сактоо", "Save the report to Excel", "Raporu Excel olarak kaydet", "Hisobotni Excel formatida saqlash"),
            SuggestedFileName = CashControlExport.SuggestFileName(shop, _from.LocalDateTime, _to.LocalDateTime),
            FileTypeChoices = [new FilePickerFileType("Excel") { Patterns = ["*.xlsx"] }],
        });
        if (file is null)
            return;
        var path = ExportFileBridge.PathFor(file);
        try
        {
            var rows = _rows;
            var reviews = _data?.Reviews ?? [];
            var from = _from.LocalDateTime;
            var to = _to.LocalDateTime;
            await Task.Run(() => CashControlExport.ExportToExcel(path!, rows, reviews, from, to, shop)).ConfigureAwait(true);
            path = await ExportFileBridge.CompleteAsync(file, path);
            _status.Text = T("Отчёт сохранён", "Отчёт сакталды", "Report saved", "Rapor kaydedildi", "Hisobot saqlandi") + $": {path}";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Контроль кассы: Excel не сохранён: {ex.Message}", "WARNING");
            _status.Text = T("Не удалось сохранить файл.", "Файлды сактоо мүмкүн болгон жок.", "Couldn't save the file.", "Dosya kaydedilemedi.", "Faylni saqlab bo'lmadi.");
        }
    }
}
