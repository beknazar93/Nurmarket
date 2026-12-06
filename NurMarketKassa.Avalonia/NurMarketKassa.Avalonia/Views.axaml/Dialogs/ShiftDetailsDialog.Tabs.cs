using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-05 (карточка смены «всё в одном окне», идея из UMAG): вкладки «Обзор / Продажи / Возвраты / Закупы / Деньги / Долги / Удалённые» окна смены,
/// сравнение с прошлой сменой и продажи по часам. Окно открывается сразу; вкладка собирается при первом открытии, сравнение — фоном после открытия.
/// К серверу — только чтение. Деньги не пересчитываются по-своему: цифры плиток, раскладка ящика и отборы — те же функции, что уже показывают смену.
/// Чего нет (нет связи, нет права, сервер не присылает) — так и написано, без нулей.</summary>
public partial class ShiftDetailsDialog
{
    public const string TabOverviewKey = "overview";
    public const string TabSalesKey = "sales";
    public const string TabReturnsKey = "returns";
    public const string TabPurchasesKey = "purchases";
    public const string TabMoneyKey = "money";
    public const string TabDebtsKey = "debts";
    public const string TabDeletedKey = "deleted";

    /// <summary>Строк одного списка на вкладке; остальное — в подробных окнах и на сайте.</summary>
    private const int MaxTabRows = 100;

    /// <summary>Приходы за дни смены читаются страницами по 100, не больше стольких страниц.</summary>
    private const int MaxReceiptPages = 5;

    /// <summary>Прошлую смену ищем не дальше стольких страниц списка смен (по 100, новые первыми).</summary>
    private const int MaxShiftPages = 3;

    /// <summary>Столько последних записей журнала удалений отдаёт сервер (см. SalesApiService.PosCartItemDeletionsListAsync).</summary>
    private const int ServerDeletionPage = 200;

    private string _tab = TabOverviewKey;
    private bool _opened;
    private decimal? _drawerDiff;
    private readonly HashSet<string> _loadedTabs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _tabRuns = new(StringComparer.Ordinal);
    private int _compareRun;

    /// <summary>Загрузка последней открытой вкладки (для тестов).</summary>
    public Task TabTask { get; private set; } = Task.CompletedTask;

    /// <summary>Загрузка сравнения с прошлой сменой (для тестов).</summary>
    public Task CompareTask { get; private set; } = Task.CompletedTask;

    /// <summary>Выбранная вкладка.</summary>
    public string CurrentTab => _tab;

    private IEnumerable<(RadioButton Button, Panel Panel, string Key, string Title)> Tabs()
    {
        yield return (TabOverview, OverviewTab, TabOverviewKey, Tr.T("Обзор", "Жалпы", "Overview", "Genel bakış", "Umumiy"));
        yield return (TabSales, SalesTab, TabSalesKey, Tr.T("Продажи", "Сатуулар", "Sales", "Satışlar", "Sotuvlar"));
        yield return (TabReturns, ReturnsTab, TabReturnsKey, Tr.T("Возвраты", "Кайтаруулар", "Returns", "İadeler", "Qaytarishlar"));
        yield return (TabPurchases, PurchasesTab, TabPurchasesKey, Tr.T("Закупы", "Сатып алуулар", "Purchases", "Alımlar", "Xaridlar"));
        yield return (TabMoney, MoneyTab, TabMoneyKey, Tr.T("Деньги", "Акча", "Money", "Para", "Pul"));
        yield return (TabDebts, DebtsTab, TabDebtsKey, Tr.T("Долги", "Карыздар", "Debts", "Borçlar", "Qarzlar"));
        yield return (TabDeleted, DeletedTab, TabDeletedKey, Tr.T("Удалённые", "Өчүрүлгөндөр", "Deleted", "Silinenler", "O'chirilganlar"));
    }

    private void InitTabs()
    {
        foreach (var (button, _, key, title) in Tabs())
        {
            button.Content = title;
            Avalonia.Automation.AutomationProperties.SetName(button, title);
            button.IsCheckedChanged += (_, _) =>
            {
                if (button.IsChecked == true)
                    ApplyTab(key);
            };
        }

        BreakdownTitle.Text = Tr.T("Расшифровка «В ящике должно быть»", "«Кассада болушу керек» суммасынын чечмелениши", "Breakdown of “Should be in the drawer”",
            "«Çekmecede olması gereken» dökümü", "«Qutida bo'lishi kerak» tafsiloti");
        BreakdownNoDataText.Text = Tr.T("Нет данных: начальная сумма смены неизвестна.", "Маалымат жок: сменанын баштапкы суммасы белгисиз.",
            "No data: the shift's opening amount is unknown.", "Veri yok: vardiyanın başlangıç tutarı bilinmiyor.", "Ma'lumot yo'q: smenaning boshlang'ich summasi noma'lum.");
        DrawerDetailsButton.Content = Tr.T("Расшифровка по слагаемым", "Кошулуучулар боюнча чечмелөө", "Breakdown by parts", "Kalemlere göre döküm", "Qo'shiluvchilar bo'yicha tafsilot");
        DrawerDetailsButton.Click += (_, _) => ShowTab(TabMoneyKey);
    }

    /// <summary>Открыть вкладку по ключу (<see cref="TabMoneyKey"/> и т. п.).</summary>
    public void ShowTab(string key)
    {
        foreach (var (button, _, tabKey, _) in Tabs())
            if (tabKey == key)
                button.IsChecked = true;
    }

    private void ApplyTab(string key)
    {
        // Окно по высоте только растёт: переход на короткую вкладку не двигает кнопки подвала под пальцем.
        if (TabScroll.Bounds.Height > TabScroll.MinHeight)
            TabScroll.MinHeight = TabScroll.Bounds.Height;
        _tab = key;
        foreach (var (_, panel, tabKey, _) in Tabs())
            panel.IsVisible = tabKey == key;
        TabScroll.Offset = default;
        if (_opened)
            TabTask = LoadTabAsync(key);
    }

    /// <summary>После открытия окна: сравнение с прошлой сменой и вкладка, выбранная ещё до открытия.</summary>
    private void StartTabsAfterOpen()
    {
        CompareTask = LoadComparisonAsync();
        if (_tab != TabOverviewKey)
            TabTask = LoadTabAsync(_tab);
    }

    /// <summary>Пришёл окончательный отчёт смены — открытые вкладки и сравнение собираются заново.</summary>
    private void ReloadTabs()
    {
        _loadedTabs.Clear();
        if (!_opened)
            return;
        CompareTask = LoadComparisonAsync();
        if (_tab != TabOverviewKey)
            TabTask = LoadTabAsync(_tab);
    }

    private async Task LoadTabAsync(string key)
    {
        if (key == TabOverviewKey || !_loadedTabs.Add(key))
            return;
        var run = _tabRuns[key] = _tabRuns.GetValueOrDefault(key) + 1;
        bool Stale() => _cts.IsCancellationRequested || _tabRuns[key] != run;
        try
        {
            var complete = key switch
            {
                TabSalesKey => await LoadSalesTabAsync(Stale).ConfigureAwait(true),
                TabReturnsKey => await LoadReturnsTabAsync(Stale).ConfigureAwait(true),
                TabPurchasesKey => await LoadPurchasesTabAsync(Stale).ConfigureAwait(true),
                TabMoneyKey => await LoadMoneyTabAsync(Stale).ConfigureAwait(true),
                TabDebtsKey => await LoadDebtsTabAsync(Stale).ConfigureAwait(true),
                _ => await LoadDeletedTabAsync(Stale).ConfigureAwait(true),
            };
            // Сервер не ответил — следующее открытие вкладки спросит его снова.
            if (!complete && !Stale())
                _loadedTabs.Remove(key);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Карточка смены, вкладка {key}: {ex}", "SHIFTS");
            _loadedTabs.Remove(key);
        }
    }

    // ── Общее ──────────────────────────────────────────────────────────────────────

    /// <summary>Можно ли спрашивать сервер о смене этого окна.</summary>
    private bool CanAskServer => _shift is { } s && IsServerShift(s.Id) && !_localMode;

    private string NoServerReason()
    {
        if (_shift is null)
            return Tr.T("Нет данных о смене.", "Смена тууралуу маалымат жок.", "No shift data.", "Vardiya verisi yok.", "Smena haqida ma'lumot yo'q.");
        if (!IsServerShift(_shift.Id))
            return Tr.T("Нет данных: смена открыта без связи, на сервере её ещё нет.", "Маалымат жок: смена байланышсыз ачылган, серверде ал азырынча жок.",
                "No data: the shift was opened offline and is not on the server yet.", "Veri yok: vardiya bağlantısız açıldı, henüz sunucuda değil.",
                "Ma'lumot yo'q: smena aloqasiz ochilgan, serverda hali yo'q.");
        return Tr.T("Нет данных: отчёт собран без связи, данные сервера появятся после отправки.", "Маалымат жок: отчёт байланышсыз түзүлгөн, сервердин маалыматы жөнөткөндөн кийин чыгат.",
            "No data: the report was built offline; server data appears after sending.", "Veri yok: rapor bağlantısız hazırlandı, sunucu verisi gönderimden sonra görünür.",
            "Ma'lumot yo'q: hisobot aloqasiz tuzilgan, server ma'lumoti yuborilgandan keyin ko'rinadi.");
    }

    private static string ServerFailedText() => Tr.T("Сервер не ответил — нет данных. Откройте вкладку ещё раз.", "Сервер жооп берген жок — маалымат жок. Бөлүмдү кайра ачыңыз.",
        "The server did not answer — no data. Open the tab again.", "Sunucu yanıt vermedi — veri yok. Sekmeyi yeniden açın.", "Server javob bermadi — ma'lumot yo'q. Bo'limni qayta oching.");

    private static string LoadingText() => Tr.T("Загрузка…", "Жүктөлүүдө…", "Loading…", "Yükleniyor…", "Yuklanmoqda…");

    private static string TillOnlyText() => Tr.T("Только эта касса (её журнал).", "Ушул касса гана (анын журналы).", "This till only (its log).", "Yalnızca bu kasa (günlüğü).", "Faqat shu kassa (uning jurnali).");

    /// <summary>Отчёт смены сервера, если окно его запрашивало (загрузчик отчёта ошибок не бросает).</summary>
    private async Task WaitReportAsync()
    {
        if (_reportTask is { } pending)
            await pending.ConfigureAwait(true);
    }

    /// <summary>Чеки смены (общие с плитками) — не дольше срока переднего плана; не получены — null.</summary>
    private async Task<List<ShiftReportData.ShiftSale>?> TabSaleRowsAsync() =>
        await FromServerAsync("shift/sales", t => SaleRows().WaitAsync(t)).ConfigureAwait(true);

    private async Task<T?> FromServerAsync<T>(string context, Func<CancellationToken, Task<T>> load)
    {
        try
        {
            return await ServerAnswerWait.ForegroundAsync(context, load, _cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Карточка смены ({context}): {ex.Message}", "SHIFTS");
            return default;
        }
    }

    private static string Sum(double value) => MoneyText.Som(value);

    private static string Sum(decimal value) => MoneyText.Som(value);

    private static string Signed(decimal value) => (value > 0m ? "+" : value < 0m ? "−" : "") + Sum(Math.Abs(value));

    private static TextBlock Text(string text, double size = 13, string brush = "BrushText", bool bold = false)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal };
        block.Bind(TextBlock.ForegroundProperty, block.GetResourceObservable(brush));
        return block;
    }

    private static TextBlock Note(string text) => Text(text, 12.5, "BrushTextSoft");

    private static TextBlock Warning(string text) => Text(text, 12.5, "BrushWarning");

    /// <summary>Новая карточка вкладки с заголовком; строки добавляются в возвращённую панель.</summary>
    private static StackPanel Card(Panel host, string title, string? name = null)
    {
        // Имя задаётся до добавления в окно: у уже показанного элемента Avalonia менять его не даёт.
        var body = new StackPanel { Name = name, Spacing = 6 };
        body.Children.Add(Text(title, 13, bold: true));
        var card = new Border { Child = body };
        card.Classes.Add("shift-card");
        host.Children.Add(card);
        return body;
    }

    /// <summary>Строка списка: слева название и пояснение (переносятся), справа сумма.</summary>
    private static Control DataRow(string header, string? amount, string? details = null, bool bold = false)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 2) };
        var left = new StackPanel { Spacing = 1 };
        left.Children.Add(Text(header, 13, bold: bold));
        if (!string.IsNullOrWhiteSpace(details))
            left.Children.Add(Text(details, 12, "BrushTextSoft"));
        grid.Children.Add(left);
        if (amount is not null)
        {
            var right = Text(amount, 13, bold: true);
            right.TextWrapping = TextWrapping.NoWrap;
            right.TextAlignment = TextAlignment.Right;
            right.VerticalAlignment = VerticalAlignment.Top;
            right.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
        }
        return grid;
    }

    /// <summary>Не больше <see cref="MaxTabRows"/> строк; остальные — честной строкой «ещё N».</summary>
    private static void AddRows<T>(StackPanel body, IReadOnlyList<T> items, Func<T, Control> row)
    {
        foreach (var item in items.Take(MaxTabRows))
            body.Children.Add(row(item));
        if (items.Count > MaxTabRows)
            body.Children.Add(Note(Tr.T($"Ещё {items.Count - MaxTabRows} строк не показано.", $"Дагы {items.Count - MaxTabRows} сап көрсөтүлгөн жок.",
                $"{items.Count - MaxTabRows} more rows are not shown.", $"{items.Count - MaxTabRows} satır daha gösterilmiyor.", $"Yana {items.Count - MaxTabRows} ta qator ko'rsatilmadi.")));
    }

    private static Button TabAction(string text, Action click)
    {
        var button = new Button { Content = text, MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Left };
        button.Classes.Add("modal-secondary");
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Время строки: у смены, переходящей через сутки, — с датой.</summary>
    private string When(DateTime local)
    {
        if (local == default)
            return "—";
        var oneDay = _shift?.OpenedAt is { } opened && local.Date == opened.Date && (_shift.ClosedAt ?? DateTime.Now).Date == opened.Date;
        return local.ToString(oneDay ? "HH:mm" : "dd.MM HH:mm", CultureInfo.InvariantCulture);
    }

    private static DateTime Local(DateTime serverTime) => serverTime == default ? default : serverTime.ToLocalTime();

    /// <summary>Время записи журнала кассы — тем же переводом, что в подробном окне плитки.</summary>
    private string EventTime(DateTime stored) => stored == DateTime.MinValue ? "—" : When(stored.ToLocalTime());

    private static string ReceiptName(ShiftReportData.ShiftSale sale)
    {
        var number = StaffNames.Clean(sale.Number) ?? ReadableNames.NoNumber(); // 2026-12-05: не обрезок служебного кода; время и сумма — рядом
        return Tr.T($"чек {number}", $"чек {number}", $"receipt {number}", $"fiş {number}", $"chek {number}");
    }

    private string SaleHeader(ShiftReportData.ShiftSale sale)
    {
        var parts = new List<string> { When(Local(sale.CreatedAt)), ReceiptName(sale), ShiftDrillDownDialog.MethodText(sale.PaymentMethod) };
        if (string.Equals(sale.Status, "partially_returned", StringComparison.OrdinalIgnoreCase))
            parts.Add(Tr.T("частичный возврат", "жарым-жартылай кайтаруу", "partial return", "kısmi iade", "qisman qaytarish"));
        else if (sale.Status == "debt" && sale.PaymentMethod != "debt")
            parts.Add(Tr.T("долг", "карыз", "debt", "borç", "qarz"));
        if (!string.IsNullOrWhiteSpace(sale.Cashier))
            parts.Add(sale.Cashier!);
        return string.Join(" · ", parts);
    }

    // ── Продажи ────────────────────────────────────────────────────────────────────

    private async Task<bool> LoadSalesTabAsync(Func<bool> stale)
    {
        HourlyHost.Children.Clear();
        ReceiptsHost.Children.Clear();
        var hourly = Card(HourlyHost, Tr.T("Продажи по часам", "Саат боюнча сатуулар", "Sales by hour", "Saatlik satışlar", "Soatlar bo'yicha sotuvlar"));
        if (!CanAskServer)
        {
            hourly.Children.Add(Note(NoServerReason()));
            return true;
        }

        var loading = Note(LoadingText());
        hourly.Children.Add(loading);
        await WaitReportAsync().ConfigureAwait(true);
        var sales = await TabSaleRowsAsync().ConfigureAwait(true);
        // 2026-12-05: из чеков «в долг» (и уже погашенных) график берёт только внесённое при продаже — его знают лишь детали чека.
        var credit = sales?.Where(IsCreditInChart).ToList() ?? new List<ShiftReportData.ShiftSale>();
        var paidAtSale = credit.Count == 0
            ? new Dictionary<string, double>()
            : await FromServerAsync("shift/credit-sales", t => ShiftReportData.LoadPaidAtSaleAsync(credit, t)).ConfigureAwait(true);
        if (stale() || _shift is not { } shift)
            return true;
        hourly.Children.Remove(loading);
        if (sales is null)
        {
            hourly.Children.Add(Warning(ServerFailedText()));
            return false;
        }

        var unread = credit.Count(s => paidAtSale?.ContainsKey(s.Id) != true);
        FillHourly(hourly, shift, sales, paidAtSale);
        if (unread > 0)
            hourly.Children.Add(Warning(Tr.T($"Чеки в долг, которые не удалось прочитать: {unread} — внесённое при продаже по ним в график не вошло. Откройте вкладку ещё раз.",
                $"Окулбай калган карыз чектери: {unread} — алар боюнча сатууда төлөнгөн акча графикке кирген жок. Бөлүмдү кайра ачыңыз.",
                $"Credit receipts that could not be read: {unread} — money paid at the sale is not in the chart for them. Open the tab again.",
                $"Okunamayan veresiye fişler: {unread} — satışta ödenen tutar grafikte yok. Sekmeyi yeniden açın.",
                $"O'qib bo'lmagan qarz cheklari: {unread} — sotuvda to'langan pul grafikka kirmadi. Bo'limni qayta oching.")));

        var receipts = sales.Where(s => !ShiftCardData.IsCanceled(s.Status)).OrderByDescending(s => s.CreatedAt).ToList();
        var list = Card(ReceiptsHost, Tr.T($"Чеки смены: {receipts.Count}", $"Сменанын чектери: {receipts.Count}", $"Shift receipts: {receipts.Count}",
            $"Vardiya fişleri: {receipts.Count}", $"Smena cheklari: {receipts.Count}"));
        if (receipts.Count == 0)
        {
            list.Children.Add(Note(Tr.T("Чеков в смене нет (по данным сервера).", "Сменада чектер жок (сервердин маалыматы боюнча).", "No receipts in the shift (server data).",
                "Vardiyada fiş yok (sunucu verisi).", "Smenada cheklar yo'q (server ma'lumoti).")));
            return unread == 0;
        }

        list.Children.Add(TabAction(Tr.T("Все чеки с товарами", "Бардык чектер товарлары менен", "All receipts with items", "Tüm fişler ürünleriyle", "Barcha cheklar mahsulotlari bilan"),
            () => OpenTile(ShiftDrillDownDialog.KindSales)));
        AddRows(list, receipts, s => DataRow(SaleHeader(s), Sum(s.Total)));
        return unread == 0;
    }

    private static bool IsCreditInChart(ShiftReportData.ShiftSale s) =>
        ShiftCardData.IsCreditReceipt(s.Status, s.PaymentMethod) && (s.Status == "debt" || ShiftProductsSummary.IsRevenueStatus(s.Status));

    private void FillHourly(StackPanel body, ShiftModel shift, IReadOnlyList<ShiftReportData.ShiftSale> sales, IReadOnlyDictionary<string, double>? paidAtSale)
    {
        var points = sales.Select(s => new ShiftCardData.SalePoint(Local(s.CreatedAt), s.Status, s.Total, ShiftCardData.IsCreditReceipt(s.Status, s.PaymentMethod),
            paidAtSale is not null && paidAtSale.TryGetValue(s.Id, out var paid) ? paid : null)).ToList();
        var buckets = ShiftCardData.SalesByHour(points, shift.OpenedAt, shift.ClosedAt);
        var prepaidInHours = (decimal)points.Where(p => p.OnCredit).Sum(p => ShiftCardData.RevenuePart(p) ?? 0);
        var total = (decimal)buckets.Sum(b => b.Total);
        var count = buckets.Sum(b => b.Count);
        if (buckets.Count == 0)
            body.Children.Add(Note(Tr.T("Оплаченных чеков в смене нет (по данным сервера).", "Сменада төлөнгөн чектер жок (сервердин маалыматы боюнча).",
                "No paid receipts in the shift (server data).", "Vardiyada ödenmiş fiş yok (sunucu verisi).", "Smenada to'langan cheklar yo'q (server ma'lumoti).")));
        else
        {
            var max = buckets.Max(b => b.Total);
            var withDate = buckets[0].Start.Date != buckets[^1].Start.Date;
            var rows = new StackPanel { Name = "HourlyRows", Spacing = 3 };
            foreach (var bucket in buckets)
                rows.Children.Add(HourRow(bucket, max, withDate));
            body.Children.Add(rows);
        }

        var totalText = Sum(total);
        body.Children.Add(Text(Tr.T($"Итого по часам: {count} чек. на {totalText}", $"Саат боюнча жыйынтык: {count} чек, {totalText}", $"Total by hour: {count} receipts, {totalText}",
            $"Saatlik toplam: {count} fiş, {totalText}", $"Soatlar bo'yicha jami: {count} ta chek, {totalText}"), 12.5, bold: true));

        // Выручка смены — из отчёта; график строится из чеков. Разницу не прячем: известную часть называем, остальное — «не объяснено».
        var serverPrepaid = (_report?.DebtPrepaymentsCash ?? 0m) + (_report?.DebtPrepaymentsNonCash ?? 0m);
        if (ShiftCardData.ExplainHourly(shift.RevenueNoDebt, total, serverPrepaid, prepaidInHours) is { } gap)
        {
            var (difference, prepaid, rest) = gap;
            var revenue = Sum(shift.RevenueNoDebt);
            var line = Tr.T($"Выручка смены (без долга): {revenue}. Разница с графиком: {Signed(difference)}.", $"Сменанын түшүмү (карызсыз): {revenue}. График менен айырма: {Signed(difference)}.",
                $"Shift revenue (without debt): {revenue}. Difference from the chart: {Signed(difference)}.", $"Vardiya cirosu (borç hariç): {revenue}. Grafikle fark: {Signed(difference)}.",
                $"Smena tushumi (qarzsiz): {revenue}. Grafik bilan farq: {Signed(difference)}.");
            if (prepaid > 0m)
                line += " " + Tr.T($"Из неё предоплата долга {Sum(prepaid)} (по часам не раскладывается).", $"Анын ичинде карыздын алдын ала төлөмү {Sum(prepaid)} (саатка бөлүнбөйт).",
                    $"Of it, debt prepayments {Sum(prepaid)} (not split by hour).", $"Bunun {Sum(prepaid)} kadarı borç ön ödemesi (saatlere bölünmez).", $"Shundan qarz oldindan to'lovi {Sum(prepaid)} (soatlarga bo'linmaydi).");
            if (Math.Abs(rest) >= 0.01m)
                line += " " + Tr.T($"Прочее / не объяснено: {Signed(rest)}.", $"Башка / түшүндүрүлгөн эмес: {Signed(rest)}.", $"Other / unexplained: {Signed(rest)}.",
                    $"Diğer / açıklanamayan: {Signed(rest)}.", $"Boshqa / tushuntirilmagan: {Signed(rest)}.");
            var block = Note(line);
            block.Name = "HourlyDifference";
            body.Children.Add(block);
        }

        // 2026-12-05: пометка и о погашенных долгах (статус paid): в выручку смены долговая часть не входит и после погашения.
        var debt = sales.Where(IsCreditInChart).ToList();
        if (debt.Count == 0)
            return;
        var debtTotal = Sum(debt.Sum(s => s.Total));
        string note;
        if (prepaidInHours <= 0m)
            note = Tr.T($"Чеки в долг ({debt.Count} на {debtTotal}) в график и в выручку не входят, даже если долг уже погашен — вкладка «Долги».",
                $"Карызга чектер ({debt.Count}, {debtTotal}) карыз төлөнгөн болсо да графикке жана түшүмгө кирбейт — «Карыздар» бөлүмү.",
                $"Credit receipts ({debt.Count}, {debtTotal}) are not in the chart or the revenue, even if the debt is already repaid — see the “Debts” tab.",
                $"Veresiye fişler ({debt.Count}, {debtTotal}) borç ödenmiş olsa bile grafikte ve ciroda yok — «Borçlar» sekmesi.",
                $"Qarzga cheklar ({debt.Count} ta, {debtTotal}) qarz to'langan bo'lsa ham grafik va tushumga kirmaydi — «Qarzlar» bo'limi.");
        else
        {
            var inChart = Sum(prepaidInHours);
            var outside = Sum((decimal)debt.Sum(s => s.Total) - prepaidInHours);
            note = Tr.T($"Чеки в долг ({debt.Count} на {debtTotal}): в график, как и в выручку, входит только внесённое при продаже — {inChart}. Долговая часть ({outside}) не входит, даже если долг уже погашен (вкладка «Долги»).",
                $"Карызга чектер ({debt.Count}, {debtTotal}): графикке, түшүмгө сыяктуу эле, сатууда төлөнгөнү гана кирет — {inChart}. Карыз бөлүгү ({outside}) карыз төлөнсө да кирбейт («Карыздар» бөлүмү).",
                $"Credit receipts ({debt.Count}, {debtTotal}): like the revenue, the chart includes only what was paid at the sale — {inChart}. The credit part ({outside}) is not included, even if repaid (“Debts” tab).",
                $"Veresiye fişler ({debt.Count}, {debtTotal}): ciroda olduğu gibi grafiğe yalnızca satışta ödenen girer — {inChart}. Borç kısmı ({outside}) ödenmiş olsa bile girmez («Borçlar» sekmesi).",
                $"Qarzga cheklar ({debt.Count} ta, {debtTotal}): tushumdagidek grafikka faqat sotuvda to'langani kiradi — {inChart}. Qarz qismi ({outside}) to'langan bo'lsa ham kirmaydi («Qarzlar» bo'limi).");
        }

        var creditNote = Note(note);
        creditNote.Name = "HourlyCredit";
        body.Children.Add(creditNote);
    }

    private static Control HourRow(ShiftCardData.HourBucket bucket, double max, bool withDate)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(withDate ? "92,*,190" : "48,*,190") };
        var label = Text(bucket.Start.ToString(withDate ? "dd.MM HH:00" : "HH:00", CultureInfo.InvariantCulture), 12, "BrushTextSoft");
        label.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(label);

        var share = max > 0 ? Math.Clamp(bucket.Total / max, 0, 1) : 0;
        var track = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
        track.ColumnDefinitions.Add(new ColumnDefinition(share, GridUnitType.Star));
        track.ColumnDefinitions.Add(new ColumnDefinition(1 - share, GridUnitType.Star));
        if (share > 0)
        {
            var bar = new Border { Height = 14, CornerRadius = new CornerRadius(3), MinWidth = 2 };
            bar.Bind(Border.BackgroundProperty, bar.GetResourceObservable("BrushAccentStrong"));
            track.Children.Add(bar);
        }
        Grid.SetColumn(track, 1);
        grid.Children.Add(track);

        var value = bucket.Count == 0
            ? "—"
            : Tr.T($"{bucket.Count} чек. · {Sum(bucket.Total)}", $"{bucket.Count} чек · {Sum(bucket.Total)}", $"{bucket.Count} rcpt · {Sum(bucket.Total)}",
                $"{bucket.Count} fiş · {Sum(bucket.Total)}", $"{bucket.Count} chek · {Sum(bucket.Total)}");
        var amount = Text(value, 12);
        amount.TextAlignment = TextAlignment.Right;
        amount.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(amount, 2);
        grid.Children.Add(amount);
        return grid;
    }

    // ── Возвраты ───────────────────────────────────────────────────────────────────

    private async Task<bool> LoadReturnsTabAsync(Func<bool> stale)
    {
        ReturnsTab.Children.Clear();
        var body = Card(ReturnsTab, Tr.T("Возвраты смены", "Сменанын кайтаруулары", "Shift returns", "Vardiya iadeleri", "Smena qaytarishlari"));
        // Расширенные итоги смены (как плитка «Возвраты») на «Старте» — платные.
        if (!TariffGate.CanUseShiftAnalytics)
        {
            body.Children.Add(Note(TariffGate.ShiftAnalyticsLockedMessage));
            return true;
        }
        if (_shift is not { } shift)
        {
            body.Children.Add(Note(NoServerReason()));
            return true;
        }

        var loading = Note(LoadingText());
        body.Children.Add(loading);
        IReadOnlyList<NurCrmReportsApi.PosReturn>? list = null;
        if (CanAskServer)
        {
            await WaitReportAsync().ConfigureAwait(true);
            if (_report is { } report)
                list = await FromServerAsync("shift/returns", t => NurCrmReportsApi.ReturnsListForShiftAsync(report, t)).ConfigureAwait(true);
        }
        if (list is not null)
            await StaffNames.EnsureAsync(list.Where(r => StaffNames.Clean(r.CashierName) is null).Select(r => r.CashierId).ToList()).ConfigureAwait(true); // 2026-12-05: имена вместо служебных номеров
        if (stale())
            return true;
        body.Children.Remove(loading);

        var tile = (decimal)ShiftReturnsSum(ShiftEventsStore.ReturnTotalsForShift(shift.Id).Amount);
        body.Children.Add(DataRow(Tr.T("Плитка «Возвраты» на «Обзоре»", "«Жалпы» бөлүмүндөгү «Кайтаруулар» плиткасы", "The “Returns” tile on “Overview”",
            "«Genel bakış»taki «İadeler» kutucuğu", "«Umumiy»dagi «Qaytarishlar» plitkasi"), ReturnsText.Text, bold: true));
        var local = ShiftDrillDownDialog.LocalReturnRows(shift.Id);

        if (list is not null)
        {
            var listSum = list.Sum(r => r.Amount);
            body.Children.Add(DataRow(Tr.T($"По списку возвратов сервера: {list.Count}", $"Сервердин кайтаруулар тизмеси боюнча: {list.Count}", $"In the server's return list: {list.Count}",
                $"Sunucu iade listesine göre: {list.Count}", $"Server qaytarishlar ro'yxati bo'yicha: {list.Count}"), Sum(listSum)));
            if (Math.Abs(listSum - tile) >= 0.01m)
                body.Children.Add(Warning(Tr.T($"Разница с плиткой {Signed(tile - listSum)} списком не объяснена: плитка берёт сумму отчёта смены сервера.",
                    $"Плитка менен айырма {Signed(tile - listSum)} тизме менен түшүндүрүлбөйт: плитка сервердин смена отчётундагы сумманы алат.",
                    $"The difference from the tile, {Signed(tile - listSum)}, is not explained by the list: the tile uses the server's shift report total.",
                    $"Kutucukla fark {Signed(tile - listSum)} listeyle açıklanmıyor: kutucuk sunucunun vardiya raporu toplamını kullanır.",
                    $"Plitka bilan farq {Signed(tile - listSum)} ro'yxat bilan tushuntirilmaydi: plitka server smena hisobotidagi summani oladi.")));
            AddRows(body, list.OrderByDescending(r => r.CreatedAt).ToList(), ReturnRow);
        }
        else
        {
            body.Children.Add(Warning(CanAskServer ? ServerFailedText() : NoServerReason()));
            body.Children.Add(Note(TillOnlyText()));
            if (local.Count == 0)
                body.Children.Add(Note(Tr.T("В журнале этой кассы возвратов смены нет.", "Бул кассанын журналында сменанын кайтаруулары жок.", "This till's log has no returns for the shift.",
                    "Bu kasanın günlüğünde vardiya iadesi yok.", "Shu kassa jurnalida smena qaytarishlari yo'q.")));
            AddRows(body, local, r => DataRow(EventTime(r.At), Sum(r.Amount), r.Details));
        }

        if (local.Count > 0)
            body.Children.Add(TabAction(Tr.T("Журнал возвратов этой кассы", "Ушул кассанын кайтаруулар журналы", "This till's return log", "Bu kasanın iade günlüğü", "Shu kassaning qaytarishlar jurnali"),
                () => OpenTile(ShiftDrillDownDialog.KindReturns)));
        return list is not null || !CanAskServer;
    }

    private Control ReturnRow(NurCrmReportsApi.PosReturn r)
    {
        var parts = new List<string> { r.CreatedAt is { } at ? When(at.LocalDateTime) : "—" };
        if (!string.IsNullOrWhiteSpace(r.Number))
            parts.Add(r.Number!);
        if (r.SaleNumber is { } sale)
            parts.Add(Tr.T($"чек {sale}", $"чек {sale}", $"receipt {sale}", $"fiş {sale}", $"chek {sale}"));
        // 2026-12-05: имя вместо служебного номера; неизвестное имя в строке просто не показывается
        if ((StaffNames.Clean(r.CashierName) ?? StaffNames.TryResolve(r.CashierId) ?? StaffNames.Clean(r.CashierId)) is { } who)
            parts.Add(who);
        var details = string.Join(" · ", new[] { r.ItemsText, r.Reason }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return DataRow(string.Join(" · ", parts), Sum(r.Amount), details);
    }

    // ── Закупы ─────────────────────────────────────────────────────────────────────

    private async Task<bool> LoadPurchasesTabAsync(Func<bool> stale)
    {
        PurchasesTab.Children.Clear();
        var body = Card(PurchasesTab, Tr.T("Приходы этой смены", "Бул сменанын киришелери", "Goods receipts of this shift", "Bu vardiyanın mal kabulleri", "Shu smenaning kirimlari"));
        // Права — как у раздела «Закупки»: тариф и «Склад».
        if (TariffGate.PaidOnlyIfBought)
        {
            body.Children.Add(Note(Tr.T("Раздел «Закупки» не входит в ваш тариф — нет данных.", "«Сатып алуулар» бөлүмү тарифиңизге кирбейт — маалымат жок.",
                "The “Purchases” section is not in your plan — no data.", "«Alımlar» bölümü tarifenize dahil değil — veri yok.", "«Xaridlar» bo'limi tarifingizga kirmaydi — ma'lumot yo'q.")));
            return true;
        }
        var permissions = App.AppHost?.Services.GetService(typeof(IPermissionService)) as IPermissionService;
        if (permissions?.HasPermission(PosPermissions.ViewProducts) != true)
        {
            body.Children.Add(Note(PermissionService.DeniedMessage(permissions, PosPermissions.ViewProducts)));
            return true;
        }
        if (!CanAskServer || _shift is not { OpenedAt: { } opened } shift)
        {
            body.Children.Add(Note(NoServerReason()));
            return true;
        }

        var loading = Note(LoadingText());
        body.Children.Add(loading);
        var truncated = false;
        var receipts = await FromServerAsync("shift/receipts", async t =>
        {
            var api = new SupplierApiService(App.GetRequiredService<NurMarketApiClient>());
            var all = new List<SupplierReceipt>();
            for (var page = 1; page <= MaxReceiptPages; page++)
            {
                var result = await api.GetReceiptsPageAsync(page, 100, null, opened.Date, (shift.ClosedAt ?? DateTime.Now).Date, t).ConfigureAwait(false);
                all.AddRange(result.Receipts);
                if (!result.HasNext)
                    break;
                truncated = page == MaxReceiptPages;
            }
            return all;
        }).ConfigureAwait(true);
        if (stale())
            return true;
        body.Children.Remove(loading);
        if (receipts is null)
        {
            body.Children.Add(Warning(ServerFailedText()));
            return false;
        }

        var split = ShiftCardData.SplitPurchases(receipts, shift.Id, shift.OpenedAt, shift.ClosedAt, DateTime.Now);
        if (split.Bound.Count == 0)
            body.Children.Add(Note(Tr.T("Сервер не привязал к этой смене ни одного прихода.", "Сервер бул сменага бир дагы киришени байлаган эмес.", "The server linked no goods receipts to this shift.",
                "Sunucu bu vardiyaya hiçbir mal kabulü bağlamadı.", "Server bu smenaga birorta kirimni bog'lamagan.")));
        else
            AddReceiptRows(body, split.Bound);

        if (split.ByTime.Count > 0)
        {
            var other = Card(PurchasesTab, Tr.T("Приходы за время смены без привязки к смене", "Сменага байланбаган, смена учурундагы киришелер", "Receipts during the shift hours, not linked to a shift",
                "Vardiya saatlerinde, vardiyaya bağlı olmayan mal kabulleri", "Smena vaqtidagi, smenaga bog'lanmagan kirimlar"));
            other.Children.Add(Note(Tr.T("Сервер не указал смену — это приходы всей компании между открытием и закрытием смены.", "Сервер сменаны көрсөткөн эмес — бул смена ачылгандан жабылганга чейинки бүт компаниянын киришелери.",
                "The server gave no shift — these are the whole company's receipts between opening and closing.", "Sunucu vardiya belirtmedi — bunlar açılış ile kapanış arasındaki tüm şirket kabulleri.",
                "Server smenani ko'rsatmagan — bular ochilish va yopilish orasidagi butun kompaniya kirimlari.")));
            AddReceiptRows(other, split.ByTime);
        }

        if (truncated)
            body.Children.Add(Warning(Tr.T($"Показаны не все приходы за эти дни (первые {MaxReceiptPages * 100}).", $"Бул күндөрдүн бардык киришелери көрсөтүлгөн жок (алгачкы {MaxReceiptPages * 100}).",
                $"Not all receipts for these days are shown (the first {MaxReceiptPages * 100}).", $"Bu günlerin tüm kabulleri gösterilmedi (ilk {MaxReceiptPages * 100}).",
                $"Bu kunlarning barcha kirimlari ko'rsatilmadi (dastlabki {MaxReceiptPages * 100}).")));
        return true;
    }

    private void AddReceiptRows(StackPanel body, IReadOnlyList<SupplierReceipt> receipts)
    {
        body.Children.Add(DataRow(Tr.T($"Приходов: {receipts.Count}", $"Киришелер: {receipts.Count}", $"Receipts: {receipts.Count}", $"Mal kabulü: {receipts.Count}", $"Kirimlar: {receipts.Count}"),
            Sum(receipts.Sum(r => r.Total)), bold: true));
        AddRows(body, receipts, r =>
        {
            var number = r.NumberDisplay.Length > 0 ? r.NumberDisplay : r.ServerNumber.Length > 0 ? r.ServerNumber : r.Id[..Math.Min(8, r.Id.Length)].ToUpperInvariant();
            var header = string.Join(" · ", new[] { r.CreatedAt is { } at ? When(at) : "—", number, r.SupplierName }.Where(s => !string.IsNullOrWhiteSpace(s)));
            var details = new List<string>
            {
                Tr.T($"позиций: {r.ItemsCount}", $"позициялар: {r.ItemsCount}", $"lines: {r.ItemsCount}", $"kalem: {r.ItemsCount}", $"pozitsiyalar: {r.ItemsCount}"),
            };
            if (!string.IsNullOrWhiteSpace(r.CreatedBy))
                details.Add(r.CreatedBy);
            if (r.PaidAmount > 0.005)
                details.Add(Tr.T($"оплачено {Sum(r.PaidAmount)}", $"төлөндү {Sum(r.PaidAmount)}", $"paid {Sum(r.PaidAmount)}", $"ödendi {Sum(r.PaidAmount)}", $"to'landi {Sum(r.PaidAmount)}"));
            if (r.ReturnedAmount > 0.005)
                details.Add(Tr.T($"возвращено поставщику {Sum(r.ReturnedAmount)}", $"жеткирүүчүгө кайтарылды {Sum(r.ReturnedAmount)}", $"returned to supplier {Sum(r.ReturnedAmount)}",
                    $"tedarikçiye iade {Sum(r.ReturnedAmount)}", $"yetkazib beruvchiga qaytarildi {Sum(r.ReturnedAmount)}"));
            return DataRow(header, Sum(r.Total), string.Join(" · ", details));
        });
    }

    // ── Деньги ─────────────────────────────────────────────────────────────────────

    private async Task<bool> LoadMoneyTabAsync(Func<bool> stale)
    {
        ServerDrawerHost.Children.Clear();
        FlowsHost.Children.Clear();
        if (_shift is not { } shift)
            return true;

        var flowsBody = Card(FlowsHost, Tr.T("Внесения и изъятия по операциям", "Киргизүүлөр жана алуулар операциялар боюнча", "Deposits and withdrawals by operation",
            "Para giriş ve çıkışları, işlem işlem", "Kiritish va olishlar amaliyotlar bo'yicha"));
        var loading = Note(LoadingText());
        flowsBody.Children.Add(loading);
        IReadOnlyList<ShiftCardData.DrawerFlow>? flows = null;
        if (CanAskServer)
        {
            await WaitReportAsync().ConfigureAwait(true);
            if (stale())
                return true;
            FillServerDrawer(_shift ?? shift);
            flows = await FromServerAsync("shift/cashflows", t => ShiftCardData.LoadDrawerFlowsAsync(shift.Id, t)).ConfigureAwait(true);
        }
        if (stale())
            return true;
        flowsBody.Children.Remove(loading);

        if (flows is not null)
        {
            if (flows.Count == 0)
                flowsBody.Children.Add(Note(Tr.T("Внесений и изъятий в смене нет (по данным сервера).", "Сменада киргизүү жана алуу жок (сервердин маалыматы боюнча).",
                    "No deposits or withdrawals in the shift (server data).", "Vardiyada para giriş/çıkışı yok (sunucu verisi).", "Smenada kiritish va olishlar yo'q (server ma'lumoti).")));
            AddRows(flowsBody, flows, f => DataRow(
                string.Join(" · ", new[] { f.At is { } at ? When(at) : "—", FlowKind(f.IsDeposit), f.Cashier }.Where(s => !string.IsNullOrWhiteSpace(s))),
                (f.IsDeposit ? "+" : "−") + Sum(f.Amount), f.Title));
            if (_report is { } report)
            {
                var deposits = (decimal)flows.Where(f => f.IsDeposit).Sum(f => f.Amount);
                var withdrawals = (decimal)flows.Where(f => !f.IsDeposit).Sum(f => f.Amount);
                if (Math.Abs(deposits - report.Deposits) >= 0.01m || Math.Abs(withdrawals - report.Withdrawals) >= 0.01m)
                    flowsBody.Children.Add(Warning(Tr.T($"Список не сходится с отчётом смены: по отчёту внесения {Sum(report.Deposits)}, изъятия {Sum(report.Withdrawals)}; по списку {Sum(deposits)} и {Sum(withdrawals)}.",
                        $"Тизме смена отчётуна дал келбейт: отчёт боюнча киргизүү {Sum(report.Deposits)}, алуу {Sum(report.Withdrawals)}; тизме боюнча {Sum(deposits)} жана {Sum(withdrawals)}.",
                        $"The list does not match the shift report: report deposits {Sum(report.Deposits)}, withdrawals {Sum(report.Withdrawals)}; list {Sum(deposits)} and {Sum(withdrawals)}.",
                        $"Liste vardiya raporuyla uyuşmuyor: raporda giriş {Sum(report.Deposits)}, çıkış {Sum(report.Withdrawals)}; listede {Sum(deposits)} ve {Sum(withdrawals)}.",
                        $"Ro'yxat smena hisobotiga mos emas: hisobotda kiritish {Sum(report.Deposits)}, olish {Sum(report.Withdrawals)}; ro'yxatda {Sum(deposits)} va {Sum(withdrawals)}.")));
            }
            var pending = ShiftCashOperationsStore.PendingDetailsForShift(shift.Id);
            if (pending.Count > 0)
                flowsBody.Children.Add(Warning(Tr.T($"Ещё не на сервере (эта касса): {pending.Count} опер.", $"Серверде дагы жок (ушул касса): {pending.Count} операция.",
                    $"Not on the server yet (this till): {pending.Count} operations.", $"Henüz sunucuda değil (bu kasa): {pending.Count} işlem.", $"Hali serverda yo'q (shu kassa): {pending.Count} ta amaliyot.")));
            return true;
        }

        flowsBody.Children.Add(Warning(CanAskServer ? ServerFailedText() : NoServerReason()));
        flowsBody.Children.Add(Note(TillOnlyText()));
        var own = ShiftCashOperationsStore.ListForShift(shift.Id);
        if (own.Count == 0)
            flowsBody.Children.Add(Note(Tr.T("В журнале этой кассы внесений и изъятий смены нет.", "Бул кассанын журналында сменанын киргизүү жана алуулары жок.",
                "This till's log has no deposits or withdrawals for the shift.", "Bu kasanın günlüğünde vardiya para giriş/çıkışı yok.", "Shu kassa jurnalida smena kiritish va olishlari yo'q.")));
        AddRows(flowsBody, own, o => DataRow(
            string.Join(" · ", new[] { When(o.CreatedAt), FlowKind(o.Kind == CashOperationKind.Deposit), o.CashierDisplay }.Where(s => !string.IsNullOrWhiteSpace(s))),
            (o.Kind == CashOperationKind.Deposit ? "+" : "−") + Sum(o.Amount), o.NoteDisplay));
        return !CanAskServer;
    }

    private static string FlowKind(bool deposit) => deposit
        ? Tr.T("внесение", "киргизүү", "deposit", "para girişi", "kiritish")
        : Tr.T("изъятие", "алуу", "withdrawal", "para çıkışı", "olish");

    /// <summary>Раскладка ожидаемой суммы так, как её прислал сервер (cash_in_drawer_breakdown): отдельной карточкой, с нашими строками не смешивается.</summary>
    private void FillServerDrawer(ShiftModel shift)
    {
        if (ShiftCardData.BuildServerDrawer(_report, shift.Id) is not { } drawer)
            return;
        var body = Card(ServerDrawerHost, Tr.T("По данным сервера (отчёт смены)", "Сервердин маалыматы боюнча (смена отчёту)", "Server data (shift report)",
            "Sunucu verisi (vardiya raporu)", "Server ma'lumoti (smena hisoboti)"), "ServerDrawerRows");
        foreach (var (code, amount) in drawer.Rows)
            body.Children.Add(DataRow(ShiftCardData.DrawerRowTitle(code), code == "opening" ? Sum(amount) : Signed(amount)));
        if (drawer.Unexplained != 0m)
            body.Children.Add(DataRow(Tr.T("Прочее / не объяснено", "Башка / түшүндүрүлгөн эмес", "Other / unexplained", "Diğer / açıklanamayan", "Boshqa / tushuntirilmagan"),
                Signed(drawer.Unexplained)));
        body.Children.Add(DataRow(Tr.T("= Ожидаемая сумма сервера", "= Сервердин күтүлгөн суммасы", "= Server expected amount", "= Sunucunun beklenen tutarı", "= Server kutgan summa"),
            Sum(drawer.ServerExpected), bold: true));
        if (drawer.TillFix != 0m)
        {
            body.Children.Add(DataRow(Tr.T("Поправка кассы (возврат долгового чека, обмен и т. п.)", "Кассанын оңдоосу (карыз чегин кайтаруу, алмаштыруу ж. б.)",
                "Till correction (credit receipt return, exchange etc.)", "Kasa düzeltmesi (veresiye iadesi, değişim vb.)", "Kassa tuzatishi (qarz chekini qaytarish, almashtirish va h.k.)"),
                Signed(drawer.TillFix)));
            body.Children.Add(DataRow(Tr.T("= С поправкой", "= Оңдоо менен", "= With the correction", "= Düzeltmeyle", "= Tuzatish bilan"), Sum(drawer.ServerExpected + drawer.TillFix), bold: true));
        }
    }

    // ── Долги ──────────────────────────────────────────────────────────────────────

    private async Task<bool> LoadDebtsTabAsync(Func<bool> stale)
    {
        DebtsTab.Children.Clear();
        var body = Card(DebtsTab, Tr.T("Продажи в долг", "Карызга сатуулар", "Sales on credit", "Veresiye satışlar", "Qarzga sotuvlar"));
        if (_shift is null)
        {
            body.Children.Add(Note(NoServerReason()));
            return true;
        }

        var loading = Note(LoadingText());
        body.Children.Add(loading);
        List<ShiftReportData.ShiftSale>? sales = null;
        if (CanAskServer)
        {
            await WaitReportAsync().ConfigureAwait(true);
            if (_pendingDebt is { } pendingDebt)
                await pendingDebt.ConfigureAwait(true);
            sales = await TabSaleRowsAsync().ConfigureAwait(true);
        }
        if (stale() || _shift is not { } shift)
            return true;
        body.Children.Remove(loading);

        body.Children.Add(DataRow(Tr.T("Продажи в долг за смену", "Смена ичиндеги карызга сатуулар", "Credit sales during the shift", "Vardiyadaki veresiye satışlar", "Smenadagi qarzga sotuvlar"),
            Sum(shift.CreditSales), bold: true));
        body.Children.Add(DataRow(DebtLabelText.Text ?? "", DebtText.Text, bold: true));
        if (sales is null)
            body.Children.Add(Warning(CanAskServer ? ServerFailedText() : NoServerReason()));
        else
        {
            var debts = sales.Where(s => !ShiftCardData.IsCanceled(s.Status) && ShiftCardData.IsDebtSale(s.Status, s.PaymentMethod, s.Debt)).OrderBy(s => s.CreatedAt).ToList();
            if (debts.Count == 0)
                body.Children.Add(Note(Tr.T("Долговых чеков в смене нет (по данным сервера).", "Сменада карыз чектери жок (сервердин маалыматы боюнча).", "No credit receipts in the shift (server data).",
                    "Vardiyada veresiye fiş yok (sunucu verisi).", "Smenada qarz cheklari yo'q (server ma'lumoti).")));
            AddRows(body, debts, s => DataRow(SaleHeader(s), Sum(s.Total), s.Debt > 0.005
                ? Tr.T($"остаток долга: {Sum(s.Debt)}", $"карыздын калдыгы: {Sum(s.Debt)}", $"debt balance: {Sum(s.Debt)}", $"borç bakiyesi: {Sum(s.Debt)}", $"qarz qoldig'i: {Sum(s.Debt)}")
                : null));
        }

        var paid = Card(DebtsTab, Tr.T("Оплата долгов в смене", "Смена ичинде карыздарды төлөө", "Debt payments in the shift", "Vardiyadaki borç ödemeleri", "Smenada qarz to'lovlari"));
        if (!TariffGate.CanUseShiftAnalytics)
            paid.Children.Add(Note(TariffGate.ShiftAnalyticsLockedMessage));
        else
        {
            paid.Children.Add(DataRow(Tr.T("Наличными", "Накталай", "In cash", "Nakit", "Naqd"), DebtPaidText.Text, bold: true));
            if (DebtPaidNonCashText.IsVisible)
                paid.Children.Add(Note(DebtPaidNonCashText.Text ?? ""));
            var events = ShiftDrillDownDialog.LocalDebtRows(shift.Id);
            paid.Children.Add(Note(Tr.T("Список оплат — только эта касса (её журнал); оплаты с других касс входят лишь в суммы сервера.",
                "Төлөмдөрдүн тизмеси — ушул касса гана (анын журналы); башка кассалардын төлөмдөрү сервердин суммаларына гана кирет.",
                "The payment list is this till only (its log); payments from other tills are only in the server totals.",
                "Ödeme listesi yalnızca bu kasa (günlüğü); diğer kasaların ödemeleri sadece sunucu toplamlarında.",
                "To'lovlar ro'yxati — faqat shu kassa (jurnali); boshqa kassalar to'lovlari faqat server summalarida.")));
            AddRows(paid, events, r => DataRow(EventTime(r.At), Sum(r.Amount), r.Details));
            if (events.Count > 0)
                paid.Children.Add(TabAction(Tr.T("Подробно", "Толук", "Details", "Ayrıntılar", "Batafsil"), () => OpenTile(ShiftDrillDownDialog.KindDebtPaid)));
        }
        return sales is not null || !CanAskServer;
    }

    // ── Удалённые ──────────────────────────────────────────────────────────────────

    private async Task<bool> LoadDeletedTabAsync(Func<bool> stale)
    {
        DeletedTab.Children.Clear();
        if (_shift is not { } shift)
        {
            Card(DeletedTab, Tr.T("Удалённые", "Өчүрүлгөндөр", "Deleted", "Silinenler", "O'chirilganlar")).Children.Add(Note(NoServerReason()));
            return true;
        }

        var canceled = Card(DeletedTab, Tr.T("Отменённые чеки смены", "Сменанын жокко чыгарылган чектери", "Canceled receipts of the shift", "Vardiyanın iptal edilen fişleri", "Smenaning bekor qilingan cheklari"));
        // Журнал «Удалено из чека» и журнал удалений сервера — тем же, кому открыто окно «Удалено из чека» (право «Настройки»).
        var permissions = App.AppHost?.Services.GetService(typeof(IPermissionService)) as IPermissionService;
        var allowed = permissions?.HasPermission(PosPermissions.ViewSettings) == true;
        var removed = Card(DeletedTab, Tr.T("Убрано из чека до оплаты — только эта касса", "Төлөөгө чейин чектен алынган — ушул касса гана", "Removed from receipts before payment — this till only",
            "Ödemeden önce fişten çıkarılan — yalnızca bu kasa", "To'lovdan oldin chekdan olib tashlangan — faqat shu kassa"));
        if (!allowed)
            removed.Children.Add(Note(Tr.T("Журнал удалений видят владелец и администратор (право «Настройки»).", "Өчүрүүлөр журналын ээси жана администратор көрөт («Жөндөөлөр» укугу).",
                "The removal log is visible to the owner and administrator (the “Settings” permission).", "Silme günlüğünü sahibi ve yönetici görür («Ayarlar» yetkisi).",
                "O'chirishlar jurnalini egasi va administrator ko'radi («Sozlamalar» huquqi).")));
        else
        {
            var all = await Task.Run(CartRemovalLogStore.ReadAll).ConfigureAwait(true);
            if (stale())
                return true;
            FillRemovals(removed, ShiftCardData.RemovalsForShift(all, shift.Id, CompanyInfoService.LastCompany?.Id));
        }

        if (!CanAskServer)
        {
            canceled.Children.Add(Note(NoServerReason()));
            return true;
        }

        var loading = Note(LoadingText());
        canceled.Children.Add(loading);
        var sales = await TabSaleRowsAsync().ConfigureAwait(true);
        if (stale())
            return true;
        canceled.Children.Remove(loading);
        if (sales is null)
            canceled.Children.Add(Warning(ServerFailedText()));
        else
        {
            var rows = sales.Where(s => ShiftCardData.IsCanceled(s.Status)).OrderBy(s => s.CreatedAt).ToList();
            canceled.Children.Add(rows.Count == 0
                ? Note(Tr.T("Отменённых чеков в смене нет (по данным сервера).", "Сменада жокко чыгарылган чектер жок (сервердин маалыматы боюнча).", "No canceled receipts in the shift (server data).",
                    "Vardiyada iptal edilen fiş yok (sunucu verisi).", "Smenada bekor qilingan cheklar yo'q (server ma'lumoti)."))
                : DataRow(Tr.T($"Чеков: {rows.Count}", $"Чектер: {rows.Count}", $"Receipts: {rows.Count}", $"Fiş: {rows.Count}", $"Cheklar: {rows.Count}"), Sum(rows.Sum(s => s.Total)), bold: true));
            AddRows(canceled, rows, s => DataRow(SaleHeader(s), Sum(s.Total)));
        }

        var journalOk = true;
        if (allowed)
            journalOk = await LoadServerDeletionsAsync(shift, stale).ConfigureAwait(true);
        return sales is not null && journalOk;
    }

    private void FillRemovals(StackPanel body, IReadOnlyList<CartRemovalRecord> records)
    {
        if (records.Count == 0)
        {
            body.Children.Add(Note(AppMode.IsOwner
                ? Tr.T("В программе владельца своих удалений нет: журнал ведётся на самой кассе — откройте смену там.", "Ээсинин программасында өз өчүрүүлөрү жок: журнал кассанын өзүндө — сменаны ошол жерден ачыңыз.",
                    "The owner program has no removals of its own: the log is kept on the till — open the shift there.", "Sahip programında kendi silmeleri yok: günlük kasada tutulur — vardiyayı orada açın.",
                    "Egasi dasturida o'z o'chirishlari yo'q: jurnal kassaning o'zida — smenani o'sha yerda oching.")
                : Tr.T("В журнале этой кассы удалений за смену нет (журнал хранится 90 дней).", "Бул кассанын журналында смена боюнча өчүрүүлөр жок (журнал 90 күн сакталат).",
                    "This till's log has no removals for the shift (the log is kept for 90 days).", "Bu kasanın günlüğünde vardiya için silme yok (günlük 90 gün saklanır).",
                    "Shu kassa jurnalida smena bo'yicha o'chirishlar yo'q (jurnal 90 kun saqlanadi).")));
            return;
        }

        body.Children.Add(DataRow(Tr.T($"Строк: {records.Count}", $"Саптар: {records.Count}", $"Lines: {records.Count}", $"Satır: {records.Count}", $"Qatorlar: {records.Count}"),
            Sum(records.Sum(r => r.LineTotal)), bold: true));
        AddRows(body, records, r => DataRow(
            string.Join(" · ", new[] { When(r.At.LocalDateTime), r.Title }.Where(s => !string.IsNullOrWhiteSpace(s))),
            Sum(r.LineTotal),
            string.Join(" · ", new[] { $"{MoneyText.Qty(r.Quantity)} {r.Unit}".Trim(),CartRemovalsWindow.ReasonText(r), StaffNames.Show(r.Cashier) }.Where(s => !string.IsNullOrWhiteSpace(s) && s != "—"))));
    }

    private async Task<bool> LoadServerDeletionsAsync(ShiftModel shift, Func<bool> stale)
    {
        var body = Card(DeletedTab, Tr.T("Журнал удалений на сервере — вся компания", "Сервердеги өчүрүүлөр журналы — бүт компания", "Server deletion log — whole company",
            "Sunucudaki silme günlüğü — tüm şirket", "Serverdagi o'chirishlar jurnali — butun kompaniya"));
        body.Children.Add(Note(Tr.T("Сервер не пишет в этот журнал смену и сумму; удаления этой кассы туда не отправляются. Показаны записи за время смены.",
            "Сервер бул журналга смена менен сумманы жазбайт; ушул кассанын өчүрүүлөрү ага жөнөтүлбөйт. Смена учурундагы жазуулар көрсөтүлдү.",
            "The server stores no shift or amount in this log; this till's removals are not sent there. Records from the shift hours are shown.",
            "Sunucu bu günlüğe vardiya ve tutar yazmaz; bu kasanın silmeleri oraya gönderilmez. Vardiya saatlerindeki kayıtlar gösteriliyor.",
            "Server bu jurnalga smena va summani yozmaydi; shu kassa o'chirishlari u yerga yuborilmaydi. Smena vaqtidagi yozuvlar ko'rsatilgan.")));
        var loading = Note(LoadingText());
        body.Children.Add(loading);
        var raw = await FromServerAsync("shift/deletions", t => App.SalesApi.PosCartItemDeletionsListAsync(t)).ConfigureAwait(true);
        if (stale())
            return true;
        body.Children.Remove(loading);
        if (raw is null)
        {
            body.Children.Add(Warning(ServerFailedText()));
            return false;
        }

        var journal = ShiftCardData.DeletionsForShift(raw, shift.OpenedAt, shift.ClosedAt, DateTime.Now, ServerDeletionPage);
        if (journal.OutOfReach)
        {
            body.Children.Add(Warning(Tr.T($"Нет данных: сервер отдаёт только {ServerDeletionPage} последних записей, а смена старше.", $"Маалымат жок: сервер акыркы {ServerDeletionPage} жазууну гана берет, смена андан эски.",
                $"No data: the server returns only the last {ServerDeletionPage} records and the shift is older.", $"Veri yok: sunucu yalnızca son {ServerDeletionPage} kaydı veriyor, vardiya daha eski.",
                $"Ma'lumot yo'q: server faqat oxirgi {ServerDeletionPage} ta yozuvni beradi, smena eskiroq.")));
            return true;
        }
        if (journal.Partial)
            body.Children.Add(Warning(Tr.T($"Записи могут быть неполными: сервер отдаёт только {ServerDeletionPage} последних.", $"Жазуулар толук эмес болушу мүмкүн: сервер акыркы {ServerDeletionPage} гана берет.",
                $"Records may be incomplete: the server returns only the last {ServerDeletionPage}.", $"Kayıtlar eksik olabilir: sunucu yalnızca son {ServerDeletionPage} kaydı veriyor.",
                $"Yozuvlar to'liq bo'lmasligi mumkin: server faqat oxirgi {ServerDeletionPage} tasini beradi.")));
        if (journal.Items.Count == 0)
            body.Children.Add(Note(Tr.T("За время смены записей нет.", "Смена учурунда жазуулар жок.", "No records during the shift hours.", "Vardiya saatlerinde kayıt yok.", "Smena vaqtida yozuvlar yo'q.")));
        AddRows(body, journal.Items, d => DataRow($"{When(d.At)} · {d.Product}", "× " + MoneyText.Qty(d.Quantity), d.Who));
        return true;
    }

    // ── Сравнение с прошлой сменой ─────────────────────────────────────────────────

    private async Task LoadComparisonAsync()
    {
        var run = ++_compareRun;
        bool Stale() => _cts.IsCancellationRequested || _compareRun != run;
        if (_shift is null)
            return;
        CompareBody.Children.Clear();
        ComparePanel.IsVisible = true;
        var title = Text(Tr.T("Сравнение с прошлой сменой", "Мурунку смена менен салыштыруу", "Comparison with the previous shift", "Önceki vardiyayla karşılaştırma", "Oldingi smena bilan taqqoslash"), 13, bold: true);
        title.Name = "CompareTitle";
        CompareBody.Children.Add(title);
        if (!CanAskServer)
        {
            CompareBody.Children.Add(Note(NoServerReason()));
            return;
        }

        var loading = Note(LoadingText());
        CompareBody.Children.Add(loading);
        try
        {
            await WaitReportAsync().ConfigureAwait(true);
            if (Stale() || _shift is not { } current)
                return;
            var found = await FromServerAsync("shift/previous", t => FindPreviousShiftAsync(current, t)).ConfigureAwait(true);
            ServerShiftReport? report = null;
            if (found?.Entry is { } entry)
                report = await FromServerAsync("reports/previous", t => NurCrmReportsApi.GetShiftReportAsync(entry.ShiftNumber, t)).ConfigureAwait(true);
            if (Stale() || _shift is not { } shown)
                return;
            CompareBody.Children.Remove(loading);
            if (found is null)
                CompareBody.Children.Add(Warning(Tr.T("Нет связи с сервером — нет данных.", "Сервер менен байланыш жок — маалымат жок.", "No connection to the server — no data.",
                    "Sunucu bağlantısı yok — veri yok.", "Server bilan aloqa yo'q — ma'lumot yo'q.")));
            else if (found.Entry is not { } previous)
                CompareBody.Children.Add(Note(Tr.T($"Прошлая закрытая смена этой кассы или этого кассира не найдена (просмотрено смен: {found.Searched}).",
                    $"Бул кассанын же кассирдин мурунку жабылган сменасы табылган жок (каралган смендер: {found.Searched}).",
                    $"No previous closed shift of this till or cashier was found (shifts checked: {found.Searched}).",
                    $"Bu kasanın veya kasiyerin önceki kapalı vardiyası bulunamadı (incelenen vardiya: {found.Searched}).",
                    $"Bu kassa yoki kassirning oldingi yopilgan smenasi topilmadi (ko'rilgan smenalar: {found.Searched}).")));
            else
                FillComparison(shown, previous, found.Basis, report);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Карточка смены: сравнение с прошлой сменой: {ex}", "SHIFTS");
            CompareBody.Children.Remove(loading);
            CompareBody.Children.Add(Warning(ServerFailedText()));
        }
    }

    private sealed record PreviousShift(ShiftHistoryEntry? Entry, ShiftCardData.PreviousBasis Basis, int Searched);

    /// <summary>Прошлая смена: из недавнего снимка списка смен, а без него — из первых страниц списка (новые первыми).</summary>
    private async Task<PreviousShift> FindPreviousShiftAsync(ShiftModel shift, CancellationToken ct)
    {
        var shifts = new List<ShiftHistoryEntry>();
        var snapshot = App.ShiftApi.TryGetRecentShiftsList(TimeSpan.FromMinutes(5), out var recent);
        if (snapshot)
            shifts.AddRange(ShiftHistoryService.Parse(recent));

        ShiftHistoryEntry? own = shifts.FirstOrDefault(s => string.Equals(s.ShiftNumber, shift.Id, StringComparison.OrdinalIgnoreCase))
                                 ?? await ShiftHistoryService.LoadOneAsync(shift.Id, ct).ConfigureAwait(false);
        var cashbox = own?.CashboxId;
        var cashier = _report?.CashierId is { Length: > 0 } fromReport ? fromReport : own?.CashierId;

        if (!snapshot)
        {
            for (var page = 1; page <= MaxShiftPages; page++)
            {
                if (await App.ShiftApi.ConstructionShiftsPageAsync(page, ct).ConfigureAwait(false) is not { } rows)
                    break;
                var parsed = ShiftHistoryService.Parse(rows);
                shifts.AddRange(parsed);
                if (parsed.Count == 0 || ShiftCardData.FindPrevious(shifts, shift.Id, shift.OpenedAt, cashbox, cashier).Shift is not null)
                    break;
            }
        }

        var (found, basis) = ShiftCardData.FindPrevious(shifts, shift.Id, shift.OpenedAt, cashbox, cashier);
        if (found is null && !string.IsNullOrWhiteSpace(cashbox))
            (found, basis) = ShiftCardData.FindPrevious(shifts, shift.Id, shift.OpenedAt, null, cashier);
        return new PreviousShift(found, basis, shifts.Count);
    }

    private void FillComparison(ShiftModel current, ShiftHistoryEntry entry, ShiftCardData.PreviousBasis basis, ServerShiftReport? report)
    {
        var previous = ShiftModel.FromEntry(entry);
        if (report is not null)
            previous = report.ApplyTo(previous);
        if (CompareBody.Children.FirstOrDefault() is TextBlock title)
            title.Text = basis == ShiftCardData.PreviousBasis.Cashbox
                ? Tr.T("Сравнение с прошлой сменой этой кассы", "Бул кассанын мурунку сменасы менен салыштыруу", "Comparison with this till's previous shift",
                    "Bu kasanın önceki vardiyasıyla karşılaştırma", "Shu kassaning oldingi smenasi bilan taqqoslash")
                : Tr.T("Сравнение с прошлой сменой этого кассира", "Бул кассирдин мурунку сменасы менен салыштыруу", "Comparison with this cashier's previous shift",
                    "Bu kasiyerin önceki vardiyasıyla karşılaştırma", "Shu kassirning oldingi smenasi bilan taqqoslash");

        var period = $"{previous.OpenedAt:dd.MM HH:mm} — {previous.ClosedAt:dd.MM HH:mm}";
        var who = string.Join(" · ", new[] { basis == ShiftCardData.PreviousBasis.Cashbox ? entry.CashboxName : "", period, previous.Cashier == "—" ? "" : previous.Cashier }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        CompareBody.Children.Add(Note(who));
        if (current.IsActive)
            CompareBody.Children.Add(Warning(Tr.T("Эта смена ещё не закрыта — сравнение неполное.", "Бул смена азырынча жабыла элек — салыштыруу толук эмес.", "This shift is still open — the comparison is incomplete.",
                "Bu vardiya henüz kapanmadı — karşılaştırma eksik.", "Bu smena hali yopilmagan — taqqoslash to'liq emas.")));
        if (report is null)
            CompareBody.Children.Add(Note(Tr.T("Отчёт прошлой смены не получен — её цифры из списка смен.", "Мурунку сменанын отчёту алынган жок — сандары смендер тизмесинен.",
                "The previous shift's report was not received — its figures come from the shift list.", "Önceki vardiyanın raporu alınamadı — rakamlar vardiya listesinden.",
                "Oldingi smena hisoboti olinmadi — raqamlari smenalar ro'yxatidan.")));

        var table = new StackPanel { Name = "CompareRows", Spacing = 3 };
        table.Children.Add(CompareRow("",
            Tr.T("Прошлая", "Мурунку", "Previous", "Önceki", "Oldingi"),
            Tr.T("Эта", "Ушул", "This", "Bu", "Shu"),
            Tr.T("Разница", "Айырма", "Change", "Fark", "Farq"), header: true));
        table.Children.Add(MoneyCompare(Tr.T("Выручка (без долга)", "Түшүм (карызсыз)", "Revenue (without debt)", "Ciro (borç hariç)", "Tushum (qarzsiz)"), previous.RevenueNoDebt, current.RevenueNoDebt));
        table.Children.Add(CompareRow(Tr.T("Чеков", "Чектер", "Receipts", "Fiş", "Cheklar"), previous.SalesCount?.ToString() ?? "—", current.SalesCount?.ToString() ?? "—",
            current.SalesCount is { } now && previous.SalesCount is { } before ? (now - before > 0 ? "+" : now - before < 0 ? "−" : "") + Math.Abs(now - before) : "—"));
        table.Children.Add(MoneyCompare(Tr.T("Наличные", "Накталай", "Cash", "Nakit", "Naqd"), previous.CashSales, current.CashSales));
        table.Children.Add(MoneyCompare(Tr.T("Безналичные", "Накталай эмес", "Cashless", "Nakitsiz", "Naqdsiz"), previous.NonCashSales, current.NonCashSales));
        table.Children.Add(MoneyCompare(Tr.T("Продажи в долг", "Карызга сатуулар", "Credit sales", "Veresiye satışlar", "Qarzga sotuvlar"), previous.CreditSales, current.CreditSales));
        // Расхождение ящика — по тому же правилу, что в окне: факт минус ожидаемая сумма сервера с поправкой кассы.
        var previousDiff = previous.ClosingCash is { } actual && ServerExpectedWithFix(previous) is { } expected ? actual - expected : (decimal?)null;
        table.Children.Add(CompareRow(Tr.T("Расхождение в ящике", "Кассадагы айырма", "Drawer difference", "Çekmece farkı", "Qutidagi farq"),
            previousDiff is { } p ? Signed(p) : "—", _drawerDiff is { } c ? Signed(c) : "—", "—"));
        CompareBody.Children.Add(table);
    }

    private static Control MoneyCompare(string label, decimal? previous, decimal? current)
    {
        var change = "—";
        if (previous is { } before && current is { } now)
        {
            var delta = now - before;
            change = Signed(delta);
            if (ShiftCardData.ChangePercent(before, delta) is { } percent)
                change += $" ({(delta > 0m ? "+" : "−")}{percent} %)";
        }
        return CompareRow(label, previous is { } p ? Sum(p) : "—", current is { } c ? Sum(c) : "—", change);
    }

    private static Control CompareRow(string label, string previous, string current, string change, bool header = false)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("1.3*,*,*,1.2*") };
        var texts = new[] { label, previous, current, change };
        for (var i = 0; i < texts.Length; i++)
        {
            var block = Text(texts[i], 12.5, header || i == 0 ? "BrushTextSoft" : "BrushText", bold: i == 2 && !header);
            if (i > 0)
            {
                block.TextAlignment = TextAlignment.Right;
                block.Margin = new Thickness(8, 0, 0, 0);
            }
            Grid.SetColumn(block, i);
            grid.Children.Add(block);
        }
        return grid;
    }
}
