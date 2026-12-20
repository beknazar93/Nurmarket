using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Views.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>Вкладка «Отчёт» окна «Мясной отдел» (ТЗ «Мясной отдел», М4/М5, 2026-12-20).</summary>
public sealed partial class MeatCounterWindow
{
    private const int BestLimit = 20;

    private MeatPeriodKind _kind = MeatPeriodKind.Week;
    private readonly Dictionary<MeatPeriodKind, Button> _periodButtons = [];
    private readonly CalendarDatePicker _from = new() { SelectedDateFormat = CalendarDatePickerFormat.Short, MinHeight = 48, MinWidth = 150 };
    private readonly CalendarDatePicker _to = new() { SelectedDateFormat = CalendarDatePickerFormat.Short, MinHeight = 48, MinWidth = 150 };
    private readonly StackPanel _customRow = new() { Orientation = Orientation.Horizontal, Spacing = 8, IsVisible = false, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TextBlock _status = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private readonly Border _banner = new() { Padding = new Thickness(14, 10), IsVisible = false };
    private readonly StackPanel _summaryHost = new();
    private readonly StackPanel _bestHost = new() { Spacing = 8 };
    private readonly StackPanel _carcassHost = new() { Spacing = 8 };
    private readonly StackPanel _schemeHost = new() { Spacing = 8, IsVisible = false };

    private MeatReportInput? _input;
    private MeatReportResult? _result;
    private (DateTime From, DateTime To) _range;
    private MeatBestSort _sort = MeatBestSort.Revenue;
    private string? _selectedCarcass;
    private CancellationTokenSource? _loadCts;

    // схема туши
    private readonly CarcassSchemeControl _scheme = new();
    private readonly Slider _slider = new() { Minimum = 0, Maximum = 1, Value = 0, SmallChange = 0.05, LargeChange = 0.25, MinHeight = 48, MinWidth = 200, VerticalAlignment = VerticalAlignment.Center };
    private Button? _animButton;
    private DispatcherTimer? _animTimer;
    private double _animTarget;

    private bool CanSee => _o.CanSeePurchase();

    private Control BuildReport()
    {
        var page = new StackPanel { Spacing = 12, Margin = new Thickness(0, 4, 0, 16) };

        // период: пять кнопок и (для «Своего») две даты — на узком окне переносятся
        var period = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var kind in new[] { MeatPeriodKind.Today, MeatPeriodKind.Yesterday, MeatPeriodKind.Week, MeatPeriodKind.Month, MeatPeriodKind.Custom })
        {
            var button = ActionButton(MeatPeriods.Title(kind), kind == _kind);
            button.Margin = new Thickness(0, 0, 8, 8);
            var k = kind;
            button.Click += async (_, _) => await SelectPeriodAsync(k).ConfigureAwait(true);
            _periodButtons[kind] = button;
            period.Children.Add(button);
        }
        var today = _o.Today().Date;
        _from.SelectedDate = today.AddDays(-6);
        _to.SelectedDate = today;
        Avalonia.Automation.AutomationProperties.SetName(_from, Tr.T("Период с", "Мөөнөт башталышы", "Period from", "Dönem başı", "Davr boshi"));
        Avalonia.Automation.AutomationProperties.SetName(_to, Tr.T("Период по", "Мөөнөт аягы", "Period to", "Dönem sonu", "Davr oxiri"));
        var show = ActionButton(Tr.T("Показать", "Көрсөтүү", "Show", "Göster", "Ko'rsatish"), false);
        show.Click += async (_, _) => await LoadAsync().ConfigureAwait(true);
        _customRow.Children.Add(_from);
        _customRow.Children.Add(_to);
        _customRow.Children.Add(show);
        _customRow.Margin = new Thickness(0, 0, 0, 8);
        period.Children.Add(_customRow);
        page.Children.Add(period);
        page.Children.Add(Soft(_status));

        // плашка «категории не выбраны»
        var bannerBox = new StackPanel { Spacing = 8 };
        var bannerText = Strong(new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap });
        bannerText.Name = "NoCategoriesText";
        bannerText.Text = Tr.T("Мясные категории не выбраны — цифры «Мяса» не считаются. Отметьте категории на вкладке «Настройки»: так мы не гадаем за вас, что считать мясом.",
            "Эт категориялары тандалган эмес — «Эт» сандары эсептелбейт. «Жөндөөлөр» өтмөгүндө категорияларды белгилеңиз: эмнени эт деп эсептөөнү биз сиздин ордуңузга болжолдобойбуз.",
            "No meat categories chosen — the “Meat” figures are not calculated. Tick the categories on the “Settings” tab: we do not guess for you what counts as meat.",
            "Et kategorileri seçilmedi — «Et» rakamları hesaplanmıyor. «Ayarlar» sekmesinde kategorileri işaretleyin: neyin et sayılacağını sizin yerinize tahmin etmiyoruz.",
            "Go'sht toifalari tanlanmagan — «Go'sht» raqamlari hisoblanmaydi. «Sozlamalar» yorlig'ida toifalarni belgilang: nimani go'sht deb hisoblashni sizning o'rningizga taxmin qilmaymiz.");
        bannerBox.Children.Add(bannerText);
        var toSettings = ActionButton(Tr.T("Выбрать категории", "Категорияларды тандоо", "Choose categories", "Kategorileri seç", "Toifalarni tanlash"), true);
        toSettings.HorizontalAlignment = HorizontalAlignment.Left;
        toSettings.Click += (_, _) => _tabs.SelectedItem = _settingsTab;
        bannerBox.Children.Add(toSettings);
        _banner.Child = bannerBox;
        _banner.Bind(Border.BackgroundProperty, _banner.GetResourceObservable("BrushWarningSoft"));
        _banner.Bind(Border.BorderBrushProperty, _banner.GetResourceObservable("BrushWarning"));
        _banner.Bind(Border.CornerRadiusProperty, _banner.GetResourceObservable("NurRadiusCard"));
        _banner.BorderThickness = new Thickness(1);
        page.Children.Add(_banner);

        page.Children.Add(Card(Tr.T("Мясо", "Эт", "Meat", "Et", "Go'sht"), _summaryHost));
        page.Children.Add(Card(Tr.T("Что продаётся лучше", "Эмне жакшы сатылат", "What sells best", "En çok ne satılıyor", "Nima yaxshi sotiladi"), _bestHost));

        var carcassBox = new StackPanel { Spacing = 10 };
        carcassBox.Children.Add(_carcassHost);
        carcassBox.Children.Add(_schemeHost);
        // 2026-12-20: цифры туши сервер считает за всё время туши (по датам не режет), а открытые туши прошлых месяцев тоже в списке — поэтому блок подписан честно, а не «за период».
        var carcassCard = Card(Tr.T("Туши: цифры за всё время туши", "Союштар: союштун бүт мезгили үчүн сандар", "Carcasses: figures for the carcass's whole life", "Karkaslar: karkasın tüm süresi için rakamlar", "Tushalar: tushaning butun davri uchun raqamlar"), carcassBox,
            Tr.T("Цифры — как их посчитал сервер: касса их не пересчитывает. В список входят туши, поступившие за период, и ещё открытые (даже если поступили раньше) — по каждой цифры за всё время туши, а не только за выбранный период.",
                "Сандар — сервер эсептегендей: касса аларды кайра эсептебейт. Тизмеге мезгилде келген жана дагы ачык союштар (мурда келсе да) кирет — ар биринин сандары тандалган мезгил үчүн гана эмес, союштун бүт мезгили үчүн.",
                "The figures are the server's: the till does not recalculate them. The list has carcasses received in the period and those still open (even if received earlier) — each one's figures cover the carcass's whole life, not just the chosen period.",
                "Rakamlar sunucunun hesapladığı gibidir: kasa yeniden hesaplamaz. Listede dönemde gelen ve hâlâ açık (daha önce gelmiş olsa da) karkaslar bulunur — her birinin rakamları yalnızca seçilen dönemi değil, karkasın tüm süresini kapsar.",
                "Raqamlar — server hisoblaganidek: kassa ularni qayta hisoblamaydi. Ro'yxatda davrda kelgan va hali ochiq (avvalroq kelgan bo'lsa ham) tushalar bor — har birining raqamlari faqat tanlangan davr uchun emas, tushaning butun davri uchun."));
        _carcassCard = carcassCard;
        carcassCard.IsVisible = false;
        page.Children.Add(carcassCard);

        BuildSchemePanel();
        Recalculate();
        return page;
    }

    private Border? _carcassCard;

    // ------------------------------------------------------------------ загрузка

    private async Task SelectPeriodAsync(MeatPeriodKind kind)
    {
        _kind = kind;
        foreach (var (k, b) in _periodButtons)
        {
            b.Classes.Set("sec-primary", k == kind);
            b.Classes.Set("sec-outline", k != kind);
        }
        _customRow.IsVisible = kind == MeatPeriodKind.Custom;
        if (kind != MeatPeriodKind.Custom)
            await LoadAsync().ConfigureAwait(true);
    }

    /// <summary>Загрузка отчёта за выбранный период; новая загрузка отменяет прежнюю. Ошибки — в журнал, на экране понятный текст.</summary>
    private async Task LoadAsync()
    {
        _loadCts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _loadCts = cts;
        var (from, to) = MeatPeriods.Resolve(_kind, _o.Today(), _from.SelectedDate, _to.SelectedDate);
        _status.Text = Tr.T("Загружаем…", "Жүктөлүүдө…", "Loading…", "Yükleniyor…", "Yuklanmoqda…");
        try
        {
            cts.CancelAfter(TimeSpan.FromSeconds(60));
            var request = new MeatLoadRequest(from, to, _o.Catalog(), _o.Settings.MeatCategories, CanSee);
            var input = await _o.Load(request, cts.Token).ConfigureAwait(true);
            if (!ReferenceEquals(cts, _loadCts))
                return;
            _input = input;
            _range = (from, to);
            Recalculate();
            RefreshCategoryChoices();
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(cts, _loadCts) && !_closing.IsCancellationRequested)
                _status.Text = Tr.T("Загрузка прервана — повторите позже.", "Жүктөө үзгүлтүккө учурады — кийинчерээк кайталаңыз.", "Loading was interrupted — try again later.", "Yükleme kesildi — daha sonra tekrar deneyin.", "Yuklash to'xtatildi — keyinroq qayta urinib ko'ring.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"«Мясной отдел»: отчёт не загрузился: {ex.Message}", "WARNING");
            _status.Text = Tr.T("Не удалось загрузить отчёт. Подробности — в журнале.", "Отчётту жүктөө мүмкүн болгон жок. Чоо-жайы — журналда.", "Could not load the report. See the log for details.", "Rapor yüklenemedi. Ayrıntılar günlükte.", "Hisobotni yuklab bo'lmadi. Tafsilotlar — jurnalda.");
        }
    }

    private void Recalculate()
    {
        if (_input is null)
        {
            _result = null;
            RenderAll();
            return;
        }
        _result = MeatReportBuilder.Build(_input, _range.From, _range.To);
        RenderAll();
    }

    private void RenderAll()
    {
        var r = _result;
        _banner.IsVisible = r is { NoCategories: true };
        RenderSummary(r);
        RenderBest(r);
        RenderCarcasses(r);
        _status.Text = r is null
            ? Tr.T("Выберите период.", "Мөөнөттү тандаңыз.", "Choose a period.", "Dönemi seçin.", "Davrni tanlang.")
            : Tr.T($"Период: {_range.From:dd.MM.yyyy} — {_range.To:dd.MM.yyyy}", $"Мөөнөт: {_range.From:dd.MM.yyyy} — {_range.To:dd.MM.yyyy}",
                $"Period: {_range.From:dd.MM.yyyy} — {_range.To:dd.MM.yyyy}", $"Dönem: {_range.From:dd.MM.yyyy} — {_range.To:dd.MM.yyyy}", $"Davr: {_range.From:dd.MM.yyyy} — {_range.To:dd.MM.yyyy}");
    }

    // ------------------------------------------------------------------ блок «Мясо»

    private static string Kg(decimal v) => MoneyText.Qty(v) + " " + Tr.T("кг", "кг", "kg", "kg", "kg");

    private static string UnitOf(bool weighted) => weighted ? Tr.T("кг", "кг", "kg", "kg", "kg") : Tr.T("шт", "даана", "pcs", "adet", "dona");

    private static string Dash => "—";

    private void RenderSummary(MeatReportResult? r)
    {
        _summaryHost.Children.Clear();
        if (r is null)
        {
            _summaryHost.Children.Add(Soft(new ThemedText("NurFontBody") { Text = Tr.T("Данных пока нет.", "Азырынча маалымат жок.", "No data yet.", "Henüz veri yok.", "Hozircha ma'lumot yo'q."), TextWrapping = TextWrapping.Wrap }));
            return;
        }
        if (r.NoCategories)
        {
            _summaryHost.Children.Add(Soft(new ThemedText("NurFontBody") { Text = Tr.T("Сначала выберите мясные категории.", "Адегенде эт категорияларын тандаңыз.", "Choose the meat categories first.", "Önce et kategorilerini seçin.", "Avval go'sht toifalarini tanlang."), TextWrapping = TextWrapping.Wrap }));
            return;
        }
        if (!r.SalesAvailable)
        {
            _summaryHost.Children.Add(Soft(new ThemedText("NurFontBody")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = Tr.T("Продажи не получены: нет связи с сервером. Остаток ниже — по каталогу.", "Сатуулар алынган жок: серверге байланыш жок. Төмөнкү калдык — каталог боюнча.", "Sales were not received: no connection to the server. The stock below is from the catalog.", "Satışlar alınamadı: sunucuyla bağlantı yok. Aşağıdaki stok katalogdan.", "Sotuvlar olinmadi: server bilan aloqa yo'q. Quyidagi qoldiq — katalogdan."),
            }));
        }
        var s = r.Summary;
        var tiles = new KpiTileGrid { MinTileWidth = 150, Spacing = 8 };
        if (r.SalesAvailable)
        {
            tiles.Children.Add(Tile(Tr.T("Продано", "Сатылды", "Sold", "Satılan", "Sotildi"), Kg(s.SoldKg)));
            tiles.Children.Add(Tile(Tr.T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), MoneyText.Som(s.Revenue)));
            // 2026-12-20: число чеков с мясом есть только в истории самой кассы; серверный отчёт отдаёт лишь общее число чеков магазина — у владельца эти две плитки скрыты, а не «—».
            if (s.Receipts is { } n)
            {
                tiles.Children.Add(Tile(Tr.T("Чеков", "Чектер", "Receipts", "Fişler", "Cheklar"), MoneyText.Count(n)));
                tiles.Children.Add(Tile(Tr.T("Средний чек", "Орточо чек", "Average receipt", "Ortalama fiş", "O'rtacha chek"), s.AverageReceipt is { } avg ? MoneyText.Som(avg) : Dash));
            }
        }
        tiles.Children.Add(Tile(Tr.T("Остаток", "Калдык", "In stock", "Stok", "Qoldiq"), Kg(s.StockKg)));
        if (CanSee)
            tiles.Children.Add(Tile(Tr.T("Остаток по себестоимости", "Калдык өздүк наркы боюнча", "Stock at cost", "Maliyetle stok", "Tannarx bo'yicha qoldiq"), s.StockCost is { } c ? MoneyText.Som(c) : Dash));
        _summaryHost.Children.Add(tiles);
        if (!CanSee)
            _summaryHost.Children.Add(Soft(new ThemedText("NurFontCaption")
            {
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
                Text = Tr.T("Закупочные цены и прибыль скрыты: нет права видеть закупку.", "Сатып алуу баалары жана пайда жашырылган: сатып алууну көрүү укугу жок.", "Purchase prices and profit are hidden: no right to see purchases.", "Alış fiyatları ve kâr gizli: alışları görme yetkisi yok.", "Xarid narxlari va foyda yashirilgan: xaridlarni ko'rish huquqi yo'q."),
            }));
    }

    private static Border Tile(string caption, string value)
    {
        var box = new StackPanel { Spacing = 2 };
        box.Children.Add(Soft(new ThemedText("NurFontCaption") { Text = caption, TextWrapping = TextWrapping.Wrap }));
        var v = new Viewbox { Child = Strong(new ThemedText("NurFontSubtitle") { Text = value }) };
        v.Classes.Add("sec-kpi-fit");
        box.Children.Add(v);
        var tile = new Border { Padding = new Thickness(10, 6), Child = box };
        PanelLook(tile);
        return tile;
    }

    // ------------------------------------------------------------------ «Что продаётся лучше»

    private void RenderBest(MeatReportResult? r)
    {
        _bestHost.Children.Clear();
        if (r is null || r.NoCategories || !r.SalesAvailable)
        {
            _bestHost.Children.Add(Soft(new ThemedText("NurFontBody") { Text = Dash, TextWrapping = TextWrapping.Wrap }));
            return;
        }
        if (r.Best.Count == 0)
        {
            _bestHost.Children.Add(Soft(new ThemedText("NurFontBody")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = Tr.T("За этот период мясо не продавалось.", "Бул мезгилде эт сатылган жок.", "No meat was sold in this period.", "Bu dönemde et satılmadı.", "Bu davrda go'sht sotilmadi."),
            }));
            return;
        }

        // кнопки сортировки
        var sorts = new WrapPanel { Orientation = Orientation.Horizontal };
        void AddSort(MeatBestSort sort, string text)
        {
            var b = ActionButton(text, _sort == sort);
            b.Margin = new Thickness(0, 0, 8, 6);
            b.Click += (_, _) =>
            {
                _sort = sort;
                RenderBest(_result);
            };
            sorts.Children.Add(b);
        }
        AddSort(MeatBestSort.Revenue, Tr.T("По выручке", "Түшүм боюнча", "By revenue", "Ciroya göre", "Tushum bo'yicha"));
        AddSort(MeatBestSort.Qty, Tr.T("По количеству", "Саны боюнча", "By quantity", "Miktara göre", "Miqdor bo'yicha"));
        if (CanSee)
            AddSort(MeatBestSort.Profit, Tr.T("По прибыли", "Пайда боюнча", "By profit", "Kâra göre", "Foyda bo'yicha"));
        _bestHost.Children.Add(sorts);

        var rows = MeatReportBuilder.Sort(r.Best, _sort);
        var table = new StackPanel { Spacing = 0 };
        table.Children.Add(BestRow(Tr.T("Кусок", "Бөлүк", "Cut", "Parça", "Bo'lak"), Tr.T("Продано", "Сатылды", "Sold", "Satılan", "Sotildi"),
            Tr.T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), CanSee ? Tr.T("Прибыль", "Пайда", "Profit", "Kâr", "Foyda") : null, header: true));
        foreach (var row in rows.Take(BestLimit))
            table.Children.Add(BestRow(row.Name, MoneyText.Qty(row.Qty) + " " + UnitOf(row.Weighted), MoneyText.Som(row.Revenue),
                CanSee ? (row.Profit is { } p ? MoneyText.Som(p) : Tr.T("нет закупки", "сатып алуу жок", "no cost", "alış yok", "xarid yo'q")) : null, header: false));
        _bestHost.Children.Add(table);
        if (rows.Count > BestLimit)
            _bestHost.Children.Add(Soft(new ThemedText("NurFontCaption")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = Tr.T($"Показаны первые {BestLimit} из {rows.Count}.", $"Алгачкы {BestLimit} / {rows.Count} көрсөтүлдү.", $"Showing the first {BestLimit} of {rows.Count}.", $"{rows.Count} içinden ilk {BestLimit} gösteriliyor.", $"{rows.Count} tadan dastlabki {BestLimit} ta ko'rsatildi."),
            }));
    }

    /// <summary>Строка таблицы: название тянется и переносится, числа — в колонках постоянной ширины по правому краю.</summary>
    private static Control BestRow(string name, string qty, string revenue, string? profit, bool header)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(profit is null ? "*,120,170" : "*,120,170,170"),
            Margin = new Thickness(0, 4),
        };
        TextBlock Col(string text, int column, bool right)
        {
            var t = header ? Soft(new ThemedText("NurFontCaption") { Text = text }) : Body(text);
            t.TextWrapping = TextWrapping.Wrap;
            t.Margin = new Thickness(column == 0 ? 0 : 8, 0, 0, 0);
            if (right)
                t.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(t, column);
            return t;
        }
        grid.Children.Add(Col(name, 0, false));
        grid.Children.Add(Col(qty, 1, true));
        grid.Children.Add(Col(revenue, 2, true));
        if (profit is not null)
            grid.Children.Add(Col(profit, 3, true));

        var line = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = grid };
        line.Bind(Border.BorderBrushProperty, line.GetResourceObservable("BrushBorder"));
        return line;
    }

    // ------------------------------------------------------------------ «Туши»

    private void RenderCarcasses(MeatReportResult? r)
    {
        _carcassHost.Children.Clear();
        var block = r?.Carcasses;
        // Нет ответа сервера (модуль туш выключен или нет связи) — блок не показываем, как и в ТЗ.
        if (_carcassCard is not null)
            _carcassCard.IsVisible = block is not null;
        if (block is null)
        {
            _schemeHost.IsVisible = false;
            return;
        }
        if (block.Rows.Count == 0)
        {
            _carcassHost.Children.Add(Soft(new ThemedText("NurFontBody")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = Tr.T("Туш за этот период нет.", "Бул мезгилде союштар жок.", "No carcasses in this period.", "Bu dönemde karkas yok.", "Bu davrda tushalar yo'q."),
            }));
            _schemeHost.IsVisible = false;
            return;
        }

        foreach (var c in block.Rows)
            _carcassHost.Children.Add(CarcassCard(c));

        // итог по списку — простое сложение серверных цифр
        var parts = new List<string>();
        if (block.PurchaseSum is { } ps)
            parts.Add(Tr.T("закуплено ", "сатып алынды ", "bought ", "alınan ", "sotib olingan ") + MoneyText.Som(ps));
        if (block.SoldKg is { } sk)
            parts.Add(Tr.T("продано ", "сатылды ", "sold ", "satılan ", "sotildi ") + Kg(sk) + (block.SoldRevenue is { } sr ? " · " + MoneyText.Som(sr) : ""));
        if (block.LossKg is { } lk)
            parts.Add(Tr.T("потери ", "жоготуулар ", "losses ", "kayıp ", "yo'qotish ") + Kg(lk) + (block.LossCost is { } lc ? " · " + MoneyText.Som(lc) : ""));
        if (block.Profit is { } pr)
            parts.Add(Tr.T("прибыль ", "пайда ", "profit ", "kâr ", "foyda ") + MoneyText.Som(pr));
        if (parts.Count > 0)
            _carcassHost.Children.Add(Strong(new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap, Text = Tr.T("Итого по тушам за всё время: ", "Союштар боюнча бүт мезгил үчүн жыйынтык: ", "Carcass total, whole life: ", "Karkaslar toplamı, tüm süre: ", "Tushalar bo'yicha jami, butun davr: ") + string.Join(" · ", parts) }));
        if (!CanSee)
            _carcassHost.Children.Add(Soft(new ThemedText("NurFontCaption")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = Tr.T("Деньги по тушам (закупка, потери в сомах, прибыль) скрыты: нет права видеть закупку.", "Союштар боюнча акча (сатып алуу, сом менен жоготуу, пайда) жашырылган: сатып алууну көрүү укугу жок.", "Carcass money (purchase, losses in som, profit) is hidden: no right to see purchases.", "Karkas parası (alış, som cinsinden kayıp, kâr) gizli: alışları görme yetkisi yok.", "Tushalar bo'yicha pul (xarid, so'mdagi yo'qotish, foyda) yashirilgan: xaridlarni ko'rish huquqi yo'q."),
            }));

        // выбранная туша исчезла из списка (другой период) — схема закрывается
        if (_selectedCarcass is not null && block.Rows.All(c => c.Id != _selectedCarcass))
            _selectedCarcass = null;
        ShowScheme(block.Rows.FirstOrDefault(c => c.Id == _selectedCarcass));
    }

    private Control CarcassCard(MeatCarcassFigures c)
    {
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        string Join(params string?[] items) => string.Join(" · ", items.Where(x => !string.IsNullOrEmpty(x)));
        wrap.Children.Add(Cell(Tr.T("Туша", "Союш", "Carcass", "Karkas", "Tusha"), c.Title + (c.IsOpen ? "" : " (" + Tr.T("закрыта", "жабылган", "closed", "kapalı", "yopilgan") + ")"), 190));
        wrap.Children.Add(Cell(Tr.T("Закупка", "Сатып алуу", "Purchase", "Alış", "Xarid"),
            Join(c.WeightKg is { } w ? Kg(w) : null, c.PurchaseSum is { } p ? MoneyText.Som(p) : null) is { Length: > 0 } pj ? pj : Dash));
        wrap.Children.Add(Cell(Tr.T("Продано", "Сатылды", "Sold", "Satılan", "Sotildi"),
            Join(c.SoldKg is { } sk ? Kg(sk) : null, c.SoldRevenue is { } sr ? MoneyText.Som(sr) : null) is { Length: > 0 } sj ? sj : Dash));
        wrap.Children.Add(Cell(Tr.T("Остаток", "Калдык", "Left", "Kalan", "Qoldiq"), c.LeftKg is { } lk ? Kg(lk) : Dash));
        wrap.Children.Add(Cell(Tr.T("Потери при разделке", "Бөлүүдөгү жоготуу", "Cutting losses", "Parçalama kaybı", "Bo'laklash yo'qotishi"),
            Join(c.LossKg is { } k ? Kg(k) : null, c.LossCost is { } lc ? MoneyText.Som(lc) : null, c.LossPercent is { } pct ? MoneyText.Qty(pct) + " %" : null) is { Length: > 0 } lj ? lj : Dash, 190));
        if (CanSee)
            wrap.Children.Add(Cell(Tr.T("Прибыль", "Пайда", "Profit", "Kâr", "Foyda"), c.Profit is { } pf ? MoneyText.Som(pf) : Dash));

        var button = new Button
        {
            Content = wrap,
            MinHeight = 48,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 8, 12, 0),
        };
        button.Classes.Add(c.Id == _selectedCarcass ? "sec-primary" : "sec-outline");
        Avalonia.Automation.AutomationProperties.SetName(button, Tr.T("Показать схему разделки туши ", "Союштун бөлүнүү схемасын көрсөтүү ", "Show the cutting scheme of carcass ", "Karkasın parçalama şemasını göster ", "Tushani bo'laklash sxemasini ko'rsatish ") + c.Title);
        var id = c.Id;
        button.Click += (_, _) =>
        {
            _selectedCarcass = _selectedCarcass == id ? null : id;
            RenderCarcasses(_result);
        };
        return button;
    }

    // ------------------------------------------------------------------ схема разделки (М5)

    private TextBlock? _schemeTitle;
    private TextBlock? _schemeNote;
    private StackPanel? _legend;
    private Control? _schemeControls;

    private void BuildSchemePanel()
    {
        _schemeTitle = Strong(new ThemedText("NurFontSubtitle") { TextWrapping = TextWrapping.Wrap });
        _schemeNote = Soft(new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap });
        _legend = new StackPanel { Spacing = 4 };
        _scheme.HorizontalAlignment = HorizontalAlignment.Center;
        _scheme.MaxWidth = 520;
        _scheme.Margin = new Thickness(0, 4);
        Avalonia.Automation.AutomationProperties.SetName(_scheme, Tr.T("Схема разделки туши", "Союштун бөлүнүү схемасы", "Carcass cutting scheme", "Karkas parçalama şeması", "Tusha bo'laklash sxemasi"));
        // 2026-12-20: подпись «Разобрать/Собрать» следует за ползунком, а не только за нажатием кнопки.
        _slider.ValueChanged += (_, e) =>
        {
            _scheme.Explode = e.NewValue;
            UpdateAnimButton();
        };
        Avalonia.Automation.AutomationProperties.SetName(_slider, Tr.T("Целая туша — части", "Бүтүн союш — бөлүктөр", "Whole carcass — parts", "Bütün karkas — parçalar", "Butun tusha — bo'laklar"));

        _animButton = ActionButton(Tr.T("Разобрать", "Ажыратуу", "Take apart", "Ayır", "Ajratish"), false);
        _animButton.Click += (_, _) => AnimateTo(_slider.Value < 0.5 ? 1 : 0);

        var sliderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), VerticalAlignment = VerticalAlignment.Center };
        var whole = Soft(new ThemedText("NurFontCaption") { Text = Tr.T("Целая", "Бүтүн", "Whole", "Bütün", "Butun"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var parts = Soft(new ThemedText("NurFontCaption") { Text = Tr.T("Части", "Бөлүктөр", "Parts", "Parçalar", "Bo'laklar"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
        Grid.SetColumn(_slider, 1);
        Grid.SetColumn(parts, 2);
        sliderRow.Children.Add(whole);
        sliderRow.Children.Add(_slider);
        sliderRow.Children.Add(parts);
        var controls = new StackPanel { Spacing = 8 };
        controls.Children.Add(sliderRow);
        _animButton.HorizontalAlignment = HorizontalAlignment.Left;
        controls.Children.Add(_animButton);
        _schemeControls = controls;

        _schemeHost.Children.Add(_schemeTitle);
        _schemeHost.Children.Add(BuildCarcassActions()); // 2026-12-20: «Закрыть тушу» / «Удалить» — только с правом (MeatCounterWindow.CarcassActions.cs)
        _schemeHost.Children.Add(_scheme);
        _schemeHost.Children.Add(controls);
        _schemeHost.Children.Add(_legend);
        _schemeHost.Children.Add(_schemeNote);
    }

    private void ShowScheme(MeatCarcassFigures? carcass)
    {
        if (carcass is null || _schemeTitle is null || _legend is null || _schemeNote is null)
        {
            _schemeHost.IsVisible = false;
            return;
        }
        _schemeHost.IsVisible = true;
        UpdateCarcassActions(carcass);
        var scheme = MeatSchemeBuilder.Build(carcass);
        _schemeTitle.Text = Tr.T("Разделка: ", "Бөлүү: ", "Cutting: ", "Parçalama: ", "Bo'laklash: ") + carcass.Title;
        _legend.Children.Clear();
        if (!scheme.HasParts)
        {
            _scheme.Scheme = null;
            _schemeControls!.IsVisible = false;
            _legend.Children.Add(Body(scheme.TotalKg > 0m
                ? Tr.T("Общий вес: ", "Жалпы салмагы: ", "Total weight: ", "Toplam ağırlık: ", "Umumiy vazn: ") + Kg(scheme.TotalKg) + ". "
                : ""));
            _legend.Children.Add(Body(Tr.T("Части ещё не внесены.", "Бөлүктөр али киргизилген жок.", "Parts have not been entered yet.", "Parçalar henüz girilmedi.", "Bo'laklar hali kiritilmagan.")));
            _schemeNote.Text = Tr.T("Когда части туши внесены, здесь появится схема: мякоть, мясо на кости, кости-жир-потери.", "Союштун бөлүктөрү киргизилгенде бул жерде схема пайда болот: эт, сөөктүү эт, сөөк-май-жоготуу.", "Once the carcass parts are entered, a scheme appears here: boneless meat, meat on the bone, bones-fat-losses.", "Karkas parçaları girilince burada şema görünür: etli kısım, kemikli et, kemik-yağ-kayıp.", "Tusha bo'laklari kiritilgach, bu yerda sxema paydo bo'ladi: go'sht, suyakli go'sht, suyak-yog'-yo'qotish.");
            return;
        }

        _schemeControls!.IsVisible = true;
        _scheme.Scheme = scheme;
        foreach (var zone in scheme.Zones)
        {
            var swatch = new Border { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            swatch.Bind(Border.BackgroundProperty, swatch.GetResourceObservable(CarcassSchemeControl.BrushKey(zone.Zone)));
            swatch.Bind(Border.CornerRadiusProperty, swatch.GetResourceObservable("NurRadiusSmall"));
            var label = Body($"{MeatSchemeBuilder.ZoneTitle(zone.Zone)} — {MoneyText.Qty(Math.Round(zone.Share * 100m, 1))} % · {Kg(zone.Kg)}");
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(swatch);
            row.Children.Add(label);
            _legend.Children.Add(row);
        }
        var note = Tr.T("Зоны определены по названиям частей: «на кости», «рёбра», «жир», «обрезь» и т. п.; остальное — мякоть. Ширина зоны на рисунке — по доле веса (самая узкая — не меньше 8 %).",
            "Зоналар бөлүктөрдүн аталышы боюнча аныкталган: «сөөктүү», «кабыргалар», «май», «кыркынды» ж. б.; калганы — эт. Сүрөттөгү зонанын туурасы салмак үлүшүнө жараша (эң тар зона 8 %дан кем эмес).",
            "Zones are set by part names: “on the bone”, “ribs”, “fat”, “trimmings”, etc.; the rest is boneless meat. A zone's width in the picture follows its share of the weight (the narrowest is at least 8 %).",
            "Bölgeler parça adlarına göre belirlenir: «kemikli», «kaburga», «yağ», «kırpıntı» vb.; kalanı etli kısım. Çizimde bölge genişliği ağırlık payına göre (en dar bölge en az %8).",
            "Zonalar bo'laklar nomiga qarab aniqlanadi: «suyakli», «qovurg'a», «yog'», «kesindi» va h. k.; qolgani — go'sht. Rasmda zona kengligi vazn ulushiga qarab (eng ensizi kamida 8 %).");
        if (scheme.LossDerived)
            note += " " + Tr.T("«Кости, жир, потери» посчитаны как остаток от веса туши: сервер потери не прислал.", "«Сөөк, май, жоготуу» союштун салмагынан калган бөлүк катары эсептелди: сервер жоготууну жөнөткөн жок.", "“Bones, fat, losses” is the remainder of the carcass weight: the server did not send the losses.", "«Kemik, yağ, kayıp» karkas ağırlığından kalan olarak hesaplandı: sunucu kaybı göndermedi.", "«Suyak, yog', yo'qotish» tusha vaznidan qolgan qism sifatida hisoblandi: server yo'qotishni yubormadi.");
        _schemeNote.Text = note;
    }

    /// <summary>Плавный разлёт/сборка: ползунок идёт к цели шагами, схема перерисовывается на каждом шаге.</summary>
    private void AnimateTo(double target)
    {
        _animTarget = target;
        _animTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _animTimer.Tick -= OnAnimTick;
        _animTimer.Tick += OnAnimTick;
        _animTimer.Start();
        UpdateAnimButton();
    }

    private void OnAnimTick(object? sender, EventArgs e)
    {
        var step = 0.06;
        var v = _slider.Value;
        v = v < _animTarget ? Math.Min(_animTarget, v + step) : Math.Max(_animTarget, v - step);
        _slider.Value = v;
        if (Math.Abs(v - _animTarget) < 1e-6)
            _animTimer?.Stop();
    }

    private void UpdateAnimButton()
    {
        if (_animButton is not null)
            _animButton.Content = _slider.Value >= 0.5
                ? Tr.T("Собрать", "Чогултуу", "Put together", "Birleştir", "Yig'ish")
                : Tr.T("Разобрать", "Ажыратуу", "Take apart", "Ayır", "Ajratish");
    }
}
