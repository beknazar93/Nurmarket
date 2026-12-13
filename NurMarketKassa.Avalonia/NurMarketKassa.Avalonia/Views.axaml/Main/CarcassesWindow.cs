using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>Продажи для аналитики туш держатся в памяти минуту: список и карточка (и добавление расхода) не ходят на сервер повторно.</summary>
internal sealed class CarcassSalesCache(ICarcassSalesSource inner) : ICarcassSalesSource
{
    private (DateTime At, string Key, CarcassSalesData Data)? _last;

    public async Task<CarcassSalesData> LoadAsync(IReadOnlyCollection<string> productIds, DateTime since, CancellationToken ct)
    {
        var key = string.Join("|", productIds.OrderBy(p => p, StringComparer.OrdinalIgnoreCase)) + "@" + since.Ticks;
        if (_last is { } last && last.Key == key && DateTime.UtcNow - last.At < TimeSpan.FromMinutes(1))
            return last.Data;
        var data = await inner.LoadAsync(productIds, since, ct).ConfigureAwait(false);
        _last = (DateTime.UtcNow, key, data);
        return data;
    }

    public void Forget() => _last = null;
}

/// <summary>2026-12-12 (ТЗ владельца «Учёт мяса», п. 4): раздел «Туши» — список туш со статусом (В продаже / Распродана), по каждой: куплено, разделено, отходы, продано и остаток в кг; владельцу и администратору —
/// ещё закупка, выручка и прибыль. «Открыть» — карточка туши (<see cref="CarcassCardDialog"/>): категории, аналитика и дополнительные расходы. Журнал — локальный (CarcassJournal), продажи — с сервера (все кассы компании),
/// без связи — продажи этого ПК с пометкой «неполные данные». Открывается из «Склад → Приёмка» и из «Закупок»; доступно, когда включён модуль «Выход мяса» (<see cref="CarcassYieldFeature"/>).</summary>
public sealed class CarcassesWindow : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => CarcassUi.T(ru, ky, en, tr, uz);

    private readonly StackPanel _list = new() { Spacing = 10 };
    private readonly TextBlock _status = CarcassUi.Text(13.5, brush: "BrushTextSoft");
    private readonly TextBlock _incomplete = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Func<CancellationToken, Task<CarcassReport>> _loader;
    private readonly CarcassSalesCache? _cache;
    private readonly Button _refresh;
    private bool _busy;

    /// <summary>Подмена в проверках: «видит деньги» (владелец / администратор). null — настоящая проверка по входу.</summary>
    public static Func<bool>? MoneyProbe { get; set; }

    /// <summary>Подмена в проверках: источник продаж вместо сервера.</summary>
    public static Func<ICarcassSalesSource>? SalesForTests { get; set; }

    public static bool CanSeeMoney => MoneyProbe?.Invoke() ?? QuickReceiptAccess.IsOwnerOrAdmin;

    public CarcassReport? Report { get; private set; }
    public string StatusText => _status.Text ?? "";
    public string IncompleteText => _incomplete.IsVisible ? _incomplete.Text ?? "" : "";

    public CarcassesWindow() : this(null) { }

    public CarcassesWindow(Func<CancellationToken, Task<CarcassReport>>? loader)
    {
        Title = T("Туши", "Союштар", "Carcasses", "Karkaslar", "Tushalar");
        SectionCards.AsModal(this, 820);
        if (loader is null)
        {
            ICarcassSalesSource source = SalesForTests?.Invoke() ?? new CarcassSalesSource(App.GetRequiredService<NurMarketApiClient>());
            _cache = new CarcassSalesCache(source);
            _loader = ct => CarcassReports.BuildAsync(CarcassJournal.Store, _cache, ct);
        }
        else
            _loader = loader;
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(_status);
        var incompleteBox = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10), Child = _incomplete };
        _incomplete.Bind(TextBlock.ForegroundProperty, _incomplete.GetResourceObservable("BrushDangerOnSoft"));
        incompleteBox.Bind(Border.BackgroundProperty, incompleteBox.GetResourceObservable("BrushDangerSoft"));
        incompleteBox.Bind(Visual.IsVisibleProperty, _incomplete.GetObservable(Visual.IsVisibleProperty));
        AutomationProperties.SetAutomationId(_incomplete, "carcasses-incomplete");
        panel.Children.Add(incompleteBox);
        AutomationProperties.SetAutomationId(_list, "carcasses-list");
        AutomationProperties.SetAutomationId(_status, "carcasses-status");
        panel.Children.Add(_list);

        var close = SectionCards.Cancel(T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        close.Click += (_, _) => { if (!_busy) Close(); };
        _refresh = SectionCards.Secondary(T("Обновить", "Жаңыртуу", "Refresh", "Yenile", "Yangilash"));
        AutomationProperties.SetAutomationId(_refresh, "carcasses-refresh");
        _refresh.Click += async (_, _) =>
        {
            _cache?.Forget();
            await LoadAsync().ConfigureAwait(true);
        };
        Content = SectionCards.Shell(Title, T("Каждая туша — одна закупка, разделённая на категории-товары. Продажа категории списывает остаток туши; при нескольких тушах с одной категорией продажа идёт в старшую (по дате). Данные о продажах — со всех касс компании.",
                "Ар бир союш — категория-товарларга бөлүнгөн бир сатып алуу. Категорияны сатуу союштун калдыгын эсептен чыгарат; бир категориясы бар бир нече союш болсо, сатуу эң эскисине (датасы боюнча) кетет. Сатуулар тууралуу маалымат — компаниянын бардык кассаларынан.",
                "Each carcass is one purchase split into category products. Selling a category writes off the carcass stock; with several carcasses of one category a sale goes to the oldest (by date). Sales data comes from all tills of the company.",
                "Her karkas, kategori ürünlerine bölünmüş tek bir alımdır. Kategori satışı karkas stoğunu düşer; aynı kategorili birden çok karkas varsa satış en eskiye (tarihe göre) gider. Satış verileri şirketin tüm kasalarından gelir.",
                "Har bir tusha — kategoriya-tovarlarga bo'lingan bitta xarid. Kategoriya sotuvi tusha qoldig'ini yozib tashlaydi; bir kategoriyali bir nechta tusha bo'lsa, sotuv eng eskisiga (sana bo'yicha) ketadi. Sotuvlar ma'lumoti — kompaniyaning barcha kassalaridan."),
            panel, SectionCards.Buttons(close, _refresh));
        Closing += (_, e) =>
        {
            if (_busy)
                e.Cancel = true;
        };
        _status.Text = T("Считаю…", "Эсептелүүдө…", "Counting…", "Hesaplanıyor…", "Hisoblanmoqda…");
    }

    /// <summary>Открыть список туш: права как у «Склада» (приёмка), модуль «Выход мяса» включён.</summary>
    public static async Task OpenAsync(Window owner)
    {
        if (!CarcassYieldFeature.IsAvailable)
            return;
        if (QuickReceiptAccess.OpenRefusal() is { } denied)
        {
            await Views.Dialogs.PosAlertDialog.ShowAsync(owner, T("Туши", "Союштар", "Carcasses", "Karkaslar", "Tushalar"), denied, Views.Dialogs.PosAlertKind.Warning).ConfigureAwait(true);
            return;
        }
        var window = new CarcassesWindow();
        window.Opened += async (_, _) => await window.LoadAsync().ConfigureAwait(true);
        CarcassJournal.Changed += window.OnJournalChanged;
        window.Closed += (_, _) => CarcassJournal.Changed -= window.OnJournalChanged;
        await window.ShowDialog(owner).ConfigureAwait(true);
    }

    private void OnJournalChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
    {
        if (!_busy && IsVisible)
            await LoadAsync().ConfigureAwait(true);
    });

    public async Task LoadAsync()
    {
        if (_busy)
            return;
        _busy = true;
        _refresh.IsEnabled = false;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            Report = await _loader(cts.Token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Туши: список не посчитан ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            Report = null;
            _status.Text = ServerOutageMonitor.UserText(ex);
        }
        finally
        {
            _busy = false;
            _refresh.IsEnabled = true;
        }
        Render();
    }

    private void Render()
    {
        _list.Children.Clear();
        _incomplete.IsVisible = Report is { Complete: false } && !string.IsNullOrWhiteSpace(Report.Note);
        _incomplete.Text = Report?.Note ?? "";
        if (Report is null)
            return;
        if (Report.Stats.Count == 0)
        {
            _status.Text = "";
            var empty = SectionCards.Empty(this, T("Туш пока нет. В «Склад → Приёмка» добавьте категории (вырезка, рёбра, мякоть…) и нажмите «Туша → разделить»: после проведения прихода туша появится здесь.",
                "Союштар азырынча жок. «Кампа → Кабыл алуу» бөлүмүндө категорияларды (бөйрөк эт, кабырга, жумшак эт…) кошуп, «Союш → бөлүү» басыңыз: кирүү өткөрүлгөндөн кийин союш ушул жерде чыгат.",
                "There are no carcasses yet. In “Warehouse → Receiving” add the categories (tenderloin, ribs, pulp…) and press “Carcass → split”: after the delivery is posted the carcass appears here.",
                "Henüz karkas yok. «Depo → Mal kabul» içinde kategorileri (fileto, kaburga, kuşbaşı…) ekleyip «Karkas → böl» düğmesine basın: giriş kaydedilince karkas burada görünür.",
                "Hozircha tusha yo'q. «Ombor → Qabul qilish» da kategoriyalarni (file, qovurg'a, go'sht…) qo'shib «Tusha → bo'lish» ni bosing: kirim o'tkazilgach tusha shu yerda paydo bo'ladi."));
            empty.Margin = new Thickness(24, 16, 24, 0);
            AutomationProperties.SetAutomationId(empty, "carcasses-empty");
            _list.Children.Add(empty);
            return;
        }
        var onSale = Report.Stats.Count(s => !s.SoldOut);
        _status.Text = T($"Туш: {Report.Stats.Count} · в продаже: {onSale} · распродано: {Report.Stats.Count - onSale}", $"Союш: {Report.Stats.Count} · сатууда: {onSale} · сатылып бүттү: {Report.Stats.Count - onSale}",
            $"Carcasses: {Report.Stats.Count} · on sale: {onSale} · sold out: {Report.Stats.Count - onSale}", $"Karkas: {Report.Stats.Count} · satışta: {onSale} · satıldı: {Report.Stats.Count - onSale}", $"Tusha: {Report.Stats.Count} · sotuvda: {onSale} · sotilib bo'lgan: {Report.Stats.Count - onSale}");
        foreach (var stat in Report.Stats.OrderByDescending(s => s.Doc.At).ThenByDescending(s => s.Doc.Number))
            _list.Children.Add(BuildCard(stat));
    }

    private Control BuildCard(CarcassStat stat)
    {
        var doc = stat.Doc;
        var money = CanSeeMoney;
        var title = CarcassUi.Text(15, bold: true);
        title.Text = doc.Title;
        title.VerticalAlignment = VerticalAlignment.Center;
        var pill = SectionCards.Pill(this, CarcassTexts.Status(stat.SoldOut), stat.SoldOut ? "BrushPanelSoft" : "BrushAccentSoft", stat.SoldOut ? "BrushTextSoft" : "BrushText");
        pill.Margin = new Thickness(10, 0, 0, 0);
        AutomationProperties.SetAutomationId(pill, "carcass-status-" + doc.Number);
        var head = new WrapPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(title);
        head.Children.Add(pill);

        var meta = CarcassUi.Text(12.5, brush: "BrushTextSoft");
        meta.Text = doc.At.ToString("dd.MM.yyyy HH:mm") + (string.IsNullOrWhiteSpace(doc.SupplierName) ? "" : " · " + doc.SupplierName) + (string.IsNullOrWhiteSpace(doc.ReceiptNumber) ? "" : " · " + doc.ReceiptNumber);
        var balance = CarcassUi.Text();
        balance.Text = CarcassTexts.Balance(doc.Gross, stat.Divided, stat.Waste, CarcassCalc.WastePercent(doc.Gross, stat.Waste));
        var sold = CarcassUi.Text(13.5, bold: true);
        sold.Text = T($"Продано {MoneyText.Weight(stat.SoldKg)} кг · остаток {MoneyText.Weight(stat.RemainingKg)} кг", $"Сатылды {MoneyText.Weight(stat.SoldKg)} кг · калдык {MoneyText.Weight(stat.RemainingKg)} кг",
            $"Sold {MoneyText.Weight(stat.SoldKg)} kg · remaining {MoneyText.Weight(stat.RemainingKg)} kg", $"Satılan {MoneyText.Weight(stat.SoldKg)} kg · kalan {MoneyText.Weight(stat.RemainingKg)} kg", $"Sotildi {MoneyText.Weight(stat.SoldKg)} kg · qoldiq {MoneyText.Weight(stat.RemainingKg)} kg");
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(head);
        stack.Children.Add(meta);
        stack.Children.Add(balance);
        stack.Children.Add(sold);
        if (money)
        {
            var profit = CarcassUi.Text(13.5);
            profit.Text = T($"Закупка {MoneyText.Som(stat.Purchase)} · выручка {MoneyText.Som(stat.Revenue)} · текущая прибыль {MoneyText.Som(stat.CurrentProfit)}",
                $"Сатып алуу {MoneyText.Som(stat.Purchase)} · түшүм {MoneyText.Som(stat.Revenue)} · учурдагы пайда {MoneyText.Som(stat.CurrentProfit)}",
                $"Purchase {MoneyText.Som(stat.Purchase)} · revenue {MoneyText.Som(stat.Revenue)} · current profit {MoneyText.Som(stat.CurrentProfit)}",
                $"Alış {MoneyText.Som(stat.Purchase)} · gelir {MoneyText.Som(stat.Revenue)} · mevcut kâr {MoneyText.Som(stat.CurrentProfit)}",
                $"Xarid {MoneyText.Som(stat.Purchase)} · tushum {MoneyText.Som(stat.Revenue)} · joriy foyda {MoneyText.Som(stat.CurrentProfit)}");
            AutomationProperties.SetAutomationId(profit, "carcass-profit-" + doc.Number);
            stack.Children.Add(profit);
        }
        var open = SectionCards.Secondary(T("Открыть", "Ачуу", "Open", "Aç", "Ochish"));
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.Margin = new Thickness(0, 4, 0, 0);
        AutomationProperties.SetName(open, T("Открыть карточку: ", "Картасын ачуу: ", "Open the card: ", "Kartı aç: ", "Kartani ochish: ") + doc.Title);
        AutomationProperties.SetAutomationId(open, "carcass-open-" + doc.Number);
        open.Click += async (_, _) => await OpenCardAsync(doc.Id).ConfigureAwait(true);
        stack.Children.Add(open);
        var card = SectionCards.Group(this, stack);
        AutomationProperties.SetAutomationId(card, "carcass-card-" + doc.Number);
        return card;
    }

    private async Task OpenCardAsync(string id)
    {
        var report = Report;
        if (report?.Stats.FirstOrDefault(s => s.Doc.Id == id) is null)
            return;
        var dialog = new CarcassCardDialog(id, async ct =>
        {
            var fresh = await _loader(ct).ConfigureAwait(true);
            return fresh.Stats.FirstOrDefault(s => s.Doc.Id == id);
        }, report.Stats.First(s => s.Doc.Id == id), report.Complete ? "" : report.Note);
        await dialog.ShowDialog(this).ConfigureAwait(true);
        await LoadAsync().ConfigureAwait(true); // расходы могли измениться
    }
}
