using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Core.Application;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs; // 2026-11-26: SupplierDebtPayDialog / SupplierDebtPayChoice
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-10-20, этап П2: карточка поставщика в разделе «Поставщики» (на месте списка, «← Все поставщики» — назад).
/// Шапка — название, телефон и реквизиты, «Изменить» (окно SupplierEditDialog). Вкладки-сегменты: «Сводка» (плитки долг / просрочено /
/// аванс / закупки и возвраты за период, ближайший платёж, предупреждения, реквизиты), «Долги» (сделки-долги NurCRM с графиком
/// взносов, остаток, срок, просрочка), «Закупки» (история закупок: оплачено / в долг, состав), «Товары» (товары с этим поставщиком),
/// «Возвраты» (возвраты поставщику), «Оплаты» (оплаты по сделкам-долгам). 2026-10-22 (аудит 1.17.59, П-Ж): у неоплаченного взноса — «Оплатить взнос» (владелец/админ, с подтверждением).
/// Предупреждения из исследования показываются честно и ничего не исправляют: закупка «в долг» без записи долга, похожие на двойную
/// запись долги, возврат «в счёт долга», который сервер пока не вычитает.</summary>
public sealed class SupplierCardView : UserControl
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private readonly SupplierApiService _svc;
    private readonly IReadOnlyList<SupplierInfo> _all;
    private readonly Action _back;
    private readonly Action<SupplierInfo> _changed;
    private SupplierInfo _info;
    private SupplierSummary? _summary;

    private readonly TextBlock _name = new ThemedText("NurFontTitle") { FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _sub = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
    // Справа — место под полосу прокрутки (на 1024 плитки уходили под неё).
    private readonly StackPanel _body = new() { Spacing = 10, Margin = new Thickness(0, 0, 14, 4) };
    private readonly ScrollViewer _scroll;
    private string _tab = "summary";
    private string _period = "month";
    private bool _paidExpanded;
    private string _productQuery = "";
    private readonly HashSet<string> _expanded = new();

    // Данные карточки (загружаются разом при открытии; ошибка части — подсказкой на её вкладке).
    private bool _loading = true;
    private List<SupplierDeal> _deals = new();
    private SupplierKpis? _kpis;
    private List<SupplierPurchaseLine> _purchases = new();
    private bool _purchasesAvailable = true;
    private double _purchasesTotal;
    private int _purchasesCount;
    private List<SupplierReceipt> _receipts = new();
    private List<SupplierProduct> _products = new();
    private List<SupplierReturnInfo> _returns = new();

    /// <summary>2026-11-11: действующие возвраты — без аннулированных (список с ?status=all несёт их ради плашки «АННУЛИРОВАН»; в итоги и предупреждения не входят).</summary>
    private List<SupplierReturnInfo> ActiveReturns => _returns.Where(r => !r.EditState.IsVoided).ToList();
    private readonly Dictionary<string, string> _errors = new();
    // 2026-10-20, этап П3: не записанные долги этого поставщика (очередь SupplierDebtRecorder).
    private SupplierDebtQueue _queue = new(false, null, Array.Empty<SupplierDebtEntry>());

    public string SupplierId => _info.Id;

    public SupplierCardView(SupplierApiService svc, SupplierInfo info, SupplierSummary? summary, IReadOnlyList<SupplierInfo> all, Action back, Action<SupplierInfo> changed)
    {
        _svc = svc;
        _info = info;
        _summary = summary;
        _all = all;
        _back = back;
        _changed = changed;

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        // Шапка: «← Все поставщики» и «Изменить» — обводкой; ниже название и реквизиты одной строкой.
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 12) };
        var left = new StackPanel { Spacing = 8 };
        var backButton = SmallOutline(T("← Все поставщики", "← Бардык жеткирүүчүлөр", "← All suppliers", "← Tüm tedarikçiler", "← Barcha yetkazib beruvchilar"));
        backButton.HorizontalAlignment = HorizontalAlignment.Left;
        backButton.Click += (_, _) => _back();
        left.Children.Add(backButton);
        Use(_name, TextBlock.ForegroundProperty, "BrushText");
        Use(_sub, TextBlock.ForegroundProperty, "BrushTextSoft");
        left.Children.Add(new StackPanel { Children = { _name, _sub } });
        head.Children.Add(left);
        var edit = SmallOutline(T("Изменить", "Өзгөртүү", "Edit", "Düzenle", "O'zgartirish"));
        Avalonia.Automation.AutomationProperties.SetName(edit, T("Изменить реквизиты поставщика", "Жеткирүүчүнүн реквизиттерин өзгөртүү", "Edit supplier details", "Tedarikçi bilgilerini düzenle", "Yetkazib beruvchi rekvizitlarini o'zgartirish"));
        edit.VerticalAlignment = VerticalAlignment.Bottom;
        edit.Margin = new Thickness(12, 0, 0, 0);
        edit.Click += async (_, _) => await EditAsync().ConfigureAwait(true);
        Grid.SetColumn(edit, 1);
        head.Children.Add(edit);
        root.Children.Add(head);

        var tabs = UiKit.Segment(_tabs);
        tabs.HorizontalAlignment = HorizontalAlignment.Left;
        tabs.Margin = new Thickness(0, 0, 0, 14);
        var tabsScroll = new ScrollViewer
        {
            Content = tabs, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(tabsScroll, 1);
        root.Children.Add(tabsScroll);

        _scroll = new ScrollViewer { Content = _body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetRow(_scroll, 2);
        root.Children.Add(_scroll);
        Content = root;
        Background = Brushes.Transparent; // 2026-12-03: чтобы второй щелчок двойного нажатия по пустому месту карточки тоже дошёл до неё
        AddHandler(PointerPressedEvent, OnSecondClick, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        ShowHeader();
        BuildTabs();
        Render();
        AttachedToVisualTree += async (_, _) =>
        {
            if (!_loading || _started)
                return;
            _started = true;
            await LoadAsync().ConfigureAwait(true);
        };
    }

    private bool _started;

    // 2026-12-03 (задача «двойной щелчок по поставщику в списке открывает правку»): первый щелчок по строке уже открыл карточку, второй приходит сюда.
    private long _secondClickUntil;

    /// <summary>Карточку только что открыли щелчком по строке списка: второй щелчок двойного нажатия открывает «Изменить».</summary>
    public void ExpectSecondClick() => _secondClickUntil = Environment.TickCount64 + 900;

    private void OnSecondClick(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (e.ClickCount != 2 || Environment.TickCount64 > _secondClickUntil || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        _secondClickUntil = 0;
        e.Handled = true; // кнопка карточки под курсором не должна нажаться вторым щелчком
        Avalonia.Threading.Dispatcher.UIThread.Post(async () => await EditAsync().ConfigureAwait(true));
    }

    /// <summary>Список досчитал долги (kpis) — плитки «Сводки» берут их.</summary>
    public void UpdateSummary(SupplierSummary? summary)
    {
        _summary = summary;
        if (!_loading)
            Render();
    }

    private void ShowHeader()
    {
        _name.Text = _info.Name;
        _sub.Text = string.Join(" · ", new[] { _info.Phone, _info.Llc, _info.Inn.Length > 0 ? T("ИНН ", "ИНН ", "Tax ID ", "Vergi no ", "STIR ") + _info.Inn : "", _info.Address }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
        _sub.IsVisible = _sub.Text.Length > 0;
    }

    private void BuildTabs()
    {
        _tabs.Children.Clear();
        foreach (var (key, text) in new[]
                 {
                     ("summary", T("Сводка", "Жыйынтык", "Summary", "Özet", "Umumiy")),
                     ("debts", T("Долги", "Карыздар", "Debts", "Borçlar", "Qarzlar")),
                     ("purchases", T("Закупки", "Сатып алуулар", "Purchases", "Alımlar", "Xaridlar")),
                     ("products", T("Товары", "Товарлар", "Products", "Ürünler", "Mahsulotlar")),
                     ("returns", T("Возвраты", "Кайтаруулар", "Returns", "İadeler", "Qaytarishlar")),
                     ("payments", T("Оплаты", "Төлөмдөр", "Payments", "Ödemeler", "To'lovlar")),
                 })
        {
            var seg = UiKit.Seg(text, key == _tab);
            seg.Click += (_, _) =>
            {
                _tab = key;
                BuildTabs();
                Render();
                _scroll.Offset = default;
            };
            _tabs.Children.Add(seg);
        }
    }

    // ------------------------------------------------------------------ загрузка

    private async Task LoadAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var id = _info.Id;
        async Task Part(string key, Func<Task> load)
        {
            try
            {
                await load().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _errors[key] = ex is OperationCanceledException ? T("сервер не ответил", "сервер жооп берген жок", "the server didn't respond", "sunucu yanıt vermedi", "server javob bermadi")
                    : ServerTelegramBotApi.DescribeFields(ex);
                PosLogger.Log($"Поставщик {id}: «{key}» не загружено ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            }
        }
        await Task.WhenAll(
            Part("debts", async () => _deals = await _svc.GetDealsAsync(id, cts.Token).ConfigureAwait(true)),
            Part("kpis", async () => _kpis = await _svc.GetKpisAsync(id, cts.Token).ConfigureAwait(true)),
            Part("purchases", async () =>
            {
                var (lines, total, count, available) = await _svc.GetPurchasesAsync(id, cts.Token).ConfigureAwait(true);
                (_purchases, _purchasesTotal, _purchasesCount, _purchasesAvailable) = (lines, total, count, available);
            }),
            Part("receipts", async () => _receipts = (await _svc.GetReceiptsAsync(id, ReceiptsLimit, cts.Token).ConfigureAwait(true)).Receipts),
            Part("products", async () => _products = await _svc.GetProductsAsync(id, cts.Token).ConfigureAwait(true)),
            Part("returns", async () => _returns = await _svc.GetReturnsAsync(id, cts.Token, await _svc.ReturnEditFeatureAsync(cts.Token).ConfigureAwait(true)).ConfigureAwait(true))).ConfigureAwait(true); // 2026-11-11: при признаке — и аннулированные
        _loading = false;
        _queue = SupplierDebtRecorder.LoadQueue(id);
        PosLogger.Log($"Поставщик {id}: сделок {_deals.Count}, закупок {_purchases.Count}, приходов {_receipts.Count}, товаров {_products.Count}, возвратов {_returns.Count}"
                      + (_errors.Count > 0 ? $", не загружено: {string.Join(", ", _errors.Keys)}" : "") + ".", "INFO");
        Render();
    }

    // ------------------------------------------------------------------ общие расчёты

    private List<SupplierDeal> OpenDebts => _deals.Where(d => d.IsDebt && d.IsOpen).ToList();
    private double Debt => _kpis?.Debt ?? (_errors.ContainsKey("debts") ? _summary?.Debt ?? 0 : OpenDebts.Sum(d => d.Remaining));
    private double Overdue => _errors.ContainsKey("debts") ? _summary?.Overdue ?? 0 : OpenDebts.Sum(d => d.Overdue);
    // 2026-10-20, аудит владельца: аванс — внесено по сделкам-предоплатам, а не kpis.prepayment (31 640 = сумма 31 628 + внесено 12).
    private double Advance => SupplierApiService.Advance(_kpis, _errors.ContainsKey("debts") ? null : _deals);
    private SupplierInstallment? NextInstallment => OpenDebts.Select(d => d.NextInstallment).Where(i => i is not null).OrderBy(i => i!.DueDate).FirstOrDefault();

    /// <summary>Закупки: по «Истории закупок» (с оплатой), а если её нет — по приходам (без способа оплаты).</summary>
    private List<SupplierPurchaseGroup> Groups => _purchasesAvailable && _purchases.Count > 0
        ? SupplierApiService.GroupPurchases(_purchases)
        : _receipts.Where(r => r.CreatedAt.HasValue).Select(r => new SupplierPurchaseGroup(r.CreatedAt!.Value,
            r.Lines.Select(l => new SupplierPurchaseLine(l.Id, l.ProductName, l.Qty, l.Unit, l.Qty * l.PurchasePrice, "", r.CreatedAt)).ToList())).ToList();

    /// <summary>2026-10-20, этап П3: закупки «в долг» без сделки-долга — кроме тех, что уже в очереди «долг не записан» (своя плашка) или
    /// записаны журналом; сделка с меткой прихода (записана позже кнопкой «Записать долг») — тоже записанная.</summary>
    private List<SupplierPurchaseGroup> Unrecorded
    {
        get
        {
            if (_errors.ContainsKey("debts"))
                return new();
            var skip = new HashSet<string>(SupplierDebtRecorder.DoneKeys(), StringComparer.Ordinal);
            skip.UnionWith(_queue.Open.Select(e => e.Key));
            // 2026-12-06 (консигнация): приход на реализации сервер считает «в долг», но долга при приёмке нет и быть не должно — «Записать долг» на всю сумму не предлагаем (второй долг за то же).
            // 2026-12-06 (ревью денег, п. 7): приход определяется надёжнее, чем «нашёлся в первых 200 приходах»: см. CheckOf (консигнация — исключаем, «не определили» — остаётся с предупреждением без кнопки).
            return SupplierApiService.DebtPurchasesWithoutDeal(Groups, _deals, MarkerOf)
                .Where(g => !skip.Contains(MarkerOf(g)) && CheckOf(g) != ConsignmentRules.PurchaseCheck.Consignment).ToList();
        }
    }

    private const int ReceiptsLimit = 200;

    /// <summary>2026-12-06 (ревью денег, п. 7): что это за закупка — обычный приход, приход на реализации или «не определили» (приходы не загрузились либо старше загруженных 200).
    /// «Записать долг» на всю сумму предлагается только для обычного; для «не определили» — предупреждение без кнопки (долг за консигнацию начисляется только за проданное).</summary>
    internal ConsignmentRules.PurchaseCheck CheckOf(SupplierPurchaseGroup g) =>
        _errors.ContainsKey("receipts") ? ConsignmentRules.PurchaseCheck.Unknown : ConsignmentRules.Classify(g.At, _receipts, PurchasesStore.Consignments(), ReceiptsLimit);

    /// <summary>Метка закупки для записи долга: id прихода (тот же, что у кассы при приёмке), без прихода — время закупки.</summary>
    private string MarkerOf(SupplierPurchaseGroup g) =>
        ReceiptFor(g) is { Id.Length: > 0 } r ? SupplierDebtRecorder.MarkerForReceipt(r.Id) : SupplierDebtRecorder.MarkerForPurchase(g.At);

    /// <summary>Журнал записи долгов изменился (другое окно, касса на этом ПК) — плашка очереди заново.</summary>
    public void RefreshDebtQueue()
    {
        _queue = SupplierDebtRecorder.LoadQueue(_info.Id);
        if (!_loading)
            Render();
    }

    /// <summary>Плашка «Долг не записан» этого поставщика (кнопка — повтор очереди, как в списке).</summary>
    private void AddQueueBox()
    {
        if (SuppliersWindow.SupplierDebtQueueBox(this, _queue, _info.Name, async () =>
            {
                if (TopLevel.GetTopLevel(this) is not Window owner)
                    return;
                var dialog = new SupplierDebtRecordDialog(_queue.Open.Select(e => e.ToRequest()).ToList(), editableTerm: false);
                await dialog.ShowDialog(owner).ConfigureAwait(true);
                _queue = SupplierDebtRecorder.LoadQueue(_info.Id);
                if (dialog.Recorded > 0)
                    await ReloadAsync().ConfigureAwait(true);
                else
                    Render();
            }) is not { } content)
            return;
        var box = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10), Child = content };
        Use(box, Border.BackgroundProperty, _queue.Closed ? "BrushDangerSoft" : "BrushWarningSoft");
        _body.Children.Add(box);
    }

    /// <summary>Закупка «в долг» без записи долга — жёлтая плашка с «Записать долг» (владелец/админ): подтверждение со сроком, та же защита.</summary>
    private Control UnrecordedBox(SupplierPurchaseGroup g, string? text = null)
    {
        var unknown = CheckOf(g) == ConsignmentRules.PurchaseCheck.Unknown;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var t = new ThemedText("NurFontCaption") { Text = "⚠ " + (unknown ? UnknownText(g) : text ?? UnrecordedText(g)), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Use(t, TextBlock.ForegroundProperty, "BrushText");
        grid.Children.Add(t);
        if (SupplierDebtUi.CanRecordDebts && !unknown)
        {
            var button = SmallOutline(T("Записать долг", "Карызды жазуу", "Record debt", "Borcu kaydet", "Qarzni yozish"));
            Avalonia.Automation.AutomationProperties.SetName(button, T($"Записать долг за закупку {g.At:dd.MM.yyyy HH:mm}", $"{g.At:dd.MM.yyyy HH:mm} сатып алуу үчүн карызды жазуу",
                $"Record the debt for the purchase of {g.At:dd.MM.yyyy HH:mm}", $"{g.At:dd.MM.yyyy HH:mm} alımı için borcu kaydet", $"{g.At:dd.MM.yyyy HH:mm} xarid uchun qarzni yozish"));
            button.Margin = new Thickness(12, 0, 0, 0);
            button.VerticalAlignment = VerticalAlignment.Center;
            button.Click += async (_, _) => await RecordOldAsync(g).ConfigureAwait(true);
            Grid.SetColumn(button, 1);
            grid.Children.Add(button);
        }
        var box = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8), Child = grid };
        Use(box, Border.BackgroundProperty, "BrushWarningSoft");
        return box;
    }

    private async Task RecordOldAsync(SupplierPurchaseGroup g)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;
        if (CheckOf(g) != ConsignmentRules.PurchaseCheck.Ordinary)
            return; // 2026-12-06 (ревью денег, п. 7): приход не определён или на реализации — долг на всю сумму не пишем
        var amount = Math.Round(g.Lines.Where(l => l.PaymentType == "debt").Sum(l => l.Amount), 2);
        var receipt = ReceiptFor(g);
        var request = new SupplierDebtRequest(_info.Id, _info.Name, MarkerOf(g), receipt?.Id ?? "", amount, g.At, ServerClock.Today.AddDays(30), 30, "manual"); // 2026-12-25 (аудит владельца №16, п. 5): срок от дня сервера
        var dialog = new SupplierDebtRecordDialog(new[] { request }, editableTerm: true);
        await dialog.ShowDialog(owner).ConfigureAwait(true);
        if (dialog.Recorded > 0)
            await ReloadAsync().ConfigureAwait(true);
        else
            RefreshDebtQueue();
    }

    // ── 2026-10-22 (аудит 1.17.59, П-Ж): оплата взноса долга поставщику из программы владельца ──
    // Раньше карточка была «только просмотр» — платить шли на сайт NurCRM. Теперь: «Оплатить взнос» → подтверждение суммы и поставщика →
    // POST deals/{d}/pay/ (SupplierApiService.PayInstallmentAsync) → карточка перечитывается. Защита: одна оплата за раз (_paying), ключ
    // идемпотентности — один на взнос и его остаток, пока не получен ответ (обрыв связи → повтор не проведёт второй раз), перед отправкой
    // — перечитывание сделки (остаток взноса мог измениться на сайте).

    private bool _paying;
    // 2026-11-06: В2 Л4-24 / Л5-14 — ключ оплаты взноса теперь на диске (PendingMoneyKeys, подпись «supplier-pay|сделка|взнос|остаток»): после обрыва связи и
    // перезапуска кассы повтор уходит с тем же ключом. Раньше словарь в памяти терялся, а обрыв связи (HttpRequestException) показывался как отказ сервера.
    private static string PayKeySignature(string keyId) => "supplier-pay|" + keyId;

    // 2026-11-26: ключ частичной оплаты включает сумму (другая сумма — другой платёж), безнал — свой ключ; оплата взноса целиком наличными — прежний вид «сделка|взнос|остаток» (ключи, сохранённые прошлой версией, подхватываются)
    private static string PayKeyId(string dealId, string installmentId, double remaining, SupplierDebtPayChoice choice) =>
        PayKeyId(dealId, installmentId, remaining, choice.IsFull ? null : choice.Amount, choice.Method);

    private static string PayKeyId(string dealId, string installmentId, double remaining, double? partial, string method) =>
        $"{dealId}|{installmentId}|{remaining.ToString("0.00", CultureInfo.InvariantCulture)}"
        + (partial is { } part ? "|part|" + part.ToString("0.00", CultureInfo.InvariantCulture) : "")
        + (string.Equals(method, "transfer", StringComparison.OrdinalIgnoreCase) ? "|transfer" : "");

    /// <summary>2026-11-26: пометка способа в примечании платежа (наличные — без пометки, как раньше).</summary>
    private static string PayMethodNote(SupplierDebtPayChoice choice) =>
        string.Equals(choice.Method, "transfer", StringComparison.OrdinalIgnoreCase) ? " · " + T("безнал", "накталайсыз", "non-cash", "nakitsiz", "naqdsiz") : "";

    /// <summary>2026-11-26: сервер не принял часть суммы — что делать кассиру (частичную оплату сервер, возможно, ещё не включил).</summary>
    private static string PartialRefusedText() =>
        " " + T("Похоже, сервер пока не принимает частичную оплату поставщику: оплатите взнос целиком («Весь долг») и сообщите в поддержку.",
            "Сервер жеткирүүчүгө жарым-жартылай төлөөнү азырынча кабыл албай жаткан окшойт: төлөмдү толугу менен («Бардык карыз») төлөңүз жана колдоого билдириңиз.",
            "The server does not seem to accept partial payments to suppliers yet: pay the instalment in full (“Whole debt”) and tell support.",
            "Sunucu tedarikçiye kısmi ödemeyi henüz kabul etmiyor gibi: taksiti tamamen («Tüm borç») ödeyin ve destekle iletişime geçin.",
            "Server hozircha yetkazib beruvchiga qisman to'lovni qabul qilmayotganga o'xshaydi: bo'lakni to'liq («Butun qarz») to'lang va yordamga xabar bering.");

    /// <summary>2026-11-26: «Долг перед поставщиком: X» по перечитанной карточке — остаток после частичной оплаты.</summary>
    private string DebtLeftText() =>
        Debt > 0.005
            ? T($"Долг перед поставщиком: {MoneyText.Som(Debt)}.", $"Жеткирүүчүнүн алдындагы карыз: {MoneyText.Som(Debt)}.", $"Debt to the supplier: {MoneyText.Som(Debt)}.",
                $"Tedarikçiye borç: {MoneyText.Som(Debt)}.", $"Yetkazib beruvchi oldidagi qarz: {MoneyText.Som(Debt)}.")
            : T("Долга перед поставщиком больше нет.", "Жеткирүүчүнүн алдында карыз калган жок.", "There is no debt to the supplier any more.", "Tedarikçiye artık borç yok.", "Yetkazib beruvchi oldida qarz qolmadi.");

    private async Task PayInstallmentAsync(SupplierDeal deal, SupplierInstallment installment, Button button)
    {
        if (_paying || TopLevel.GetTopLevel(this) is not Window owner || !SupplierDebtUi.CanRecordDebts)
            return;
        _paying = true;
        button.IsEnabled = false;
        try
        {
            // Свежий остаток взноса: за время просмотра его могли оплатить на сайте или с другой программы.
            SupplierDeal? fresh;
            try
            {
                using var check = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                fresh = (await _svc.GetDealsAsync(_info.Id, check.Token).ConfigureAwait(true)).FirstOrDefault(x => x.Id == deal.Id);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Поставщик {_info.Id}: перед оплатой сделка {deal.Id} не перечитана ({ex.GetType().Name}: {ex.Message}).", "WARNING");
                PosDialogs.Warning(owner, T("Не удалось проверить остаток по взносу — оплата не начата. Проверьте интернет и повторите.",
                    "Төлөмдүн калдыгын текшерүү мүмкүн болгон жок — төлөө башталган жок. Интернетти текшерип, кайра аракет кылыңыз.",
                    "Couldn't check the instalment balance — the payment was not started. Check the internet and try again.",
                    "Taksit bakiyesi kontrol edilemedi — ödeme başlatılmadı. İnterneti kontrol edip tekrar deneyin.",
                    "Bo'lak qoldig'ini tekshirib bo'lmadi — to'lov boshlanmadi. Internetni tekshirib, qayta urinib ko'ring."));
                return;
            }
            var current = fresh?.Installments.FirstOrDefault(x => x.Id == installment.Id);
            if (current is null || current.Remaining <= 0.005)
            {
                PosDialogs.Info(owner, T("Этот взнос уже оплачен — карточка обновлена.", "Бул төлөм мурунтан эле төлөнгөн — карточка жаңыртылды.", "This instalment is already paid — the card was refreshed.",
                    "Bu taksit zaten ödenmiş — kart yenilendi.", "Bu bo'lak allaqachon to'langan — karta yangilandi."));
                await ReloadAsync().ConfigureAwait(true);
                return;
            }

            var due = current.DueDate is { } dd ? dd.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "—";
            var dealTitle = deal.Title.Length > 0 ? deal.Title : T("Долг", "Карыз", "Debt", "Borç", "Qarz");
            // 2026-11-26 (владелец: платить поставщику можно было только 100 %): вместо «Оплатить N сом?» — окно с суммой от 0,01 до остатка взноса, «Весь долг / 50 % / 20 %» и способом оплаты
            var scope = T($"взнос №{current.Number} по долгу «{dealTitle}», срок {due}", $"«{dealTitle}» карызы боюнча №{current.Number} төлөм, мөөнөтү {due}", $"instalment {current.Number} of the debt “{dealTitle}”, due {due}",
                $"«{dealTitle}» borcunun {current.Number}. taksiti, vade {due}", $"«{dealTitle}» qarzining {current.Number}-bo'lagi, muddati {due}");
            var dialog = new SupplierDebtPayDialog(_info.Name, scope, current.Remaining, T("Остаток взноса", "Төлөмдүн калдыгы", "Instalment balance", "Taksit bakiyesi", "Bo'lak qoldig'i"));
            if (await dialog.ShowDialog<SupplierDebtPayChoice?>(owner).ConfigureAwait(true) is not { } choice)
                return;
            var amountText = MoneyText.Som(choice.Amount);
            var keyId = PayKeyId(deal.Id, current.Id, current.Remaining, choice);
            var key = PendingMoneyKeys.GetOrCreate(PayKeySignature(keyId));
            var cashflowsBefore = fresh?.Cashflows.Count ?? deal.Cashflows.Count;
            var cashflowsInReply = -1; // 2026-12-06: расходы из ответа pay-supplier-debt/ (частичная оплата)
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var payNote = $"Оплата долга поставщику ({T("из программы владельца", "ээсинин программасынан", "from the owner app", "sahip uygulamasından", "egasi dasturidan")}){PayMethodNote(choice)}";
                if (choice.IsFull) // взнос целиком — как всегда (подтверждённый вызов, именно этот взнос); часть — pay-supplier-debt
                    await _svc.PayInstallmentAsync(_info.Id, deal.Id, current.Id, key, payNote, cts.Token, null, choice.Method).ConfigureAwait(true);
                else // 2026-11-26 (ответ Умара 26.11 16:20): частично можно платить ЛЮБОЙ взнос — pay-supplier-debt с installment_id (сначала этот взнос; сумма ≤ остатка взноса, дальше не уходит)
                    cashflowsInReply = (await _svc.PaySupplierDebtAsync(_info.Id, choice.Amount, choice.Method, key, payNote, cts.Token, null, current.Id).ConfigureAwait(true)).CashflowCount;
                PendingMoneyKeys.Forget(PayKeySignature(keyId));
                PosLogger.Log($"PAYMENT: оплата взноса поставщику {_info.Id}: сделка {deal.Id}, взнос {current.Id}, {choice.Amount:0.00} сом из {current.Remaining:0.00} ({choice.Method}) — сервер принял.{(choice.IsFull ? "" : $" Расходов в ответе: {cashflowsInReply}.")}", "PAYMENT");
            }
            catch (Exception ex)
            {
                // 2026-11-06: В2 Л4-24 — «ответ не получен» = исход неизвестен (таймаут, обрыв связи, 5xx): ключ остаётся для повтора; отказ по существу (4xx) — ключ забывается.
                var timedOut = ex is OperationCanceledException or TimeoutException || PendingIdempotencyKey.IsOutcomeUnknown(ex);
                if (!timedOut)
                    PendingMoneyKeys.Forget(PayKeySignature(keyId));
                PosLogger.Log($"PAYMENT: оплата взноса поставщику {_info.Id}: сделка {deal.Id}, взнос {current.Id} — {(timedOut ? "ответ не получен" : "отказ")} ({ex.GetType().Name}: {ex.Message}).", "PAYMENT");
                PosDialogs.Warning(owner, timedOut
                    ? T("Ответ сервера не получен — оплата могла пройти. Карточка перечитана: проверьте остаток. Повторное нажатие не проведёт оплату второй раз.",
                        "Серверден жооп алынган жок — төлөм өтүп кетиши мүмкүн. Карточка жаңыртылды: калдыкты текшериңиз. Кайра басуу төлөмдү экинчи жолу өткөрбөйт.",
                        "No answer from the server — the payment may have gone through. The card was refreshed: check the balance. Pressing again will not pay twice.",
                        "Sunucudan yanıt alınamadı — ödeme geçmiş olabilir. Kart yenilendi: bakiyeyi kontrol edin. Tekrar basmak ikinci kez ödemez.",
                        "Serverdan javob olmadi — to'lov o'tgan bo'lishi mumkin. Karta yangilandi: qoldiqni tekshiring. Qayta bosish ikkinchi marta to'lamaydi.")
                    : T("Сервер не принял оплату: ", "Сервер төлөмдү кабыл алган жок: ", "The server did not accept the payment: ", "Sunucu ödemeyi kabul etmedi: ", "Server to'lovni qabul qilmadi: ") + ServerTelegramBotApi.DescribeFields(ex)
                      + (SupplierDebtPayMath.IsPartialRefused(ex, !choice.IsFull) ? PartialRefusedText() : ""));
                await ReloadAsync().ConfigureAwait(true);
                return;
            }

            await ReloadAsync().ConfigureAwait(true);
            // Движение денег: сервер пишет расход только если принял кассу; нет нового движения — честно сказать владельцу.
            var after = _deals.FirstOrDefault(x => x.Id == deal.Id);
            var paidNow = after?.Installments.FirstOrDefault(x => x.Id == current.Id)?.Remaining ?? 0;
            // 2026-12-06 (живая проверка): при частичной оплате расход есть в ответе сервера, а у сделки не появляется — без этой проверки владелец вносил бы его вручную второй раз.
            var note = cashflowsInReply <= 0 && after is not null && after.Cashflows.Count <= cashflowsBefore
                ?"\n" + T("Но сервер не записал расход в кассу — внесите его на сайте NurCRM вручную, иначе касса компании не уменьшится.",
                    "Бирок сервер чыгымды кассага жазган жок — аны NurCRM сайтына кол менен киргизиңиз, болбосо компаниянын кассасы азаймайт.",
                    "But the server did not record the cash expense — enter it manually on the NurCRM website, otherwise the company cashbox won't decrease.",
                    "Ancak sunucu kasa giderini kaydetmedi — NurCRM sitesinde elle girin, aksi halde şirket kasası azalmaz.",
                    "Ammo server kassa xarajatini yozmadi — uni NurCRM saytida qo'lda kiriting, aks holda kompaniya kassasi kamaymaydi.")
                : "";
            // 2026-11-26: частичная оплата — ожидаемый остаток взноса = остаток − сумма; совпал с серверным — «осталось …» + общий долг, не совпал — прежнее «проверьте на сайте»
            var expectedLeft = SupplierDebtPayMath.Left(current.Remaining, choice.Amount);
            var okText = paidNow <= 0.005
                ? T($"Оплачено {amountText}. Взнос закрыт.", $"{amountText} төлөндү. Төлөм жабылды.", $"Paid {amountText}. The instalment is closed.", $"{amountText} ödendi. Taksit kapandı.", $"{amountText} to'landi. Bo'lak yopildi.")
                : Math.Abs(paidNow - expectedLeft) <= 0.01
                    ? T($"Оплачено {amountText}. По взносу осталось {MoneyText.Som(paidNow)}.", $"{amountText} төлөндү. Төлөм боюнча {MoneyText.Som(paidNow)} калды.", $"Paid {amountText}. {MoneyText.Som(paidNow)} is left on the instalment.",
                        $"{amountText} ödendi. Taksitte {MoneyText.Som(paidNow)} kaldı.", $"{amountText} to'landi. Bo'lakda {MoneyText.Som(paidNow)} qoldi.")
                    : T($"Сервер принял оплату, но по взносу ещё остаётся {MoneyText.Som(paidNow)} — проверьте на сайте NurCRM.", $"Сервер төлөмдү кабыл алды, бирок төлөм боюнча дагы {MoneyText.Som(paidNow)} калды — NurCRM сайтынан текшериңиз.",
                        $"The server accepted the payment, but {MoneyText.Som(paidNow)} is still left — check on the NurCRM website.", $"Sunucu ödemeyi kabul etti ama taksitte hâlâ {MoneyText.Som(paidNow)} kalıyor — NurCRM sitesinde kontrol edin.",
                        $"Server to'lovni qabul qildi, lekin bo'lakda yana {MoneyText.Som(paidNow)} qoldi — NurCRM saytida tekshiring.");
            okText += " " + DebtLeftText();
            if (note.Length > 0)
                PosDialogs.Warning(owner, okText + note);
            else
                PosDialogs.Info(owner, okText);
        }
        finally
        {
            _paying = false;
            button.IsEnabled = true;
        }
    }

    /// <summary>2026-10-23, просьба владельца («кнопка погасить весь долг где?»): оплата ВСЕХ неоплаченных взносов поставщика по порядку сроков.
    /// Одно подтверждение на общую сумму; каждый взнос — тот же POST deals/{d}/pay/ с собственным ключом идемпотентности (повтор после обрыва
    /// не проведёт взнос второй раз); первая же ошибка останавливает оплату — оплаченное остаётся оплаченным, остальное — по кнопке снова.</summary>
    private async Task PayAllDebtAsync(Button button)
    {
        if (_paying || TopLevel.GetTopLevel(this) is not Window owner || !SupplierDebtUi.CanRecordDebts)
            return;
        _paying = true;
        button.IsEnabled = false;
        try
        {
            List<SupplierDeal> fresh;
            try
            {
                using var check = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                fresh = (await _svc.GetDealsAsync(_info.Id, check.Token).ConfigureAwait(true)).ToList();
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Поставщик {_info.Id}: перед оплатой всего долга сделки не перечитаны ({ex.GetType().Name}: {ex.Message}).", "WARNING");
                PosDialogs.Warning(owner, T("Не удалось проверить долг — оплата не начата. Проверьте интернет и повторите.",
                    "Карызды текшерүү мүмкүн болгон жок — төлөө башталган жок. Интернетти текшерип, кайра аракет кылыңыз.",
                    "Couldn't check the debt — the payment was not started. Check the internet and try again.",
                    "Borç kontrol edilemedi — ödeme başlatılmadı. İnterneti kontrol edip tekrar deneyin.",
                    "Qarzni tekshirib bo'lmadi — to'lov boshlanmadi. Internetni tekshirib, qayta urinib ko'ring."));
                return;
            }
            // 2026-10-23 (аудит, круг 8, В-4): сделки с пометкой «похоже на двойную запись» не оплачиваем одним кликом — владелец проверяет их на сайте.
            var dupIds = SupplierApiService.SuspectedDuplicates(fresh).Select(d => d.Id).ToHashSet();
            var skippedDups = fresh.Where(d => d.IsDebt && d.IsOpen && dupIds.Contains(d.Id) && d.Installments.Any(i => i.Remaining > 0.005)).ToList();
            var dupNote = string.Join("\n", skippedDups.Select(d => T($"Долг «{d.Title}» на {MoneyText.Som(d.Amount)} похож на двойную запись — не оплачивается. Проверьте его на сайте NurCRM.",
                $"«{d.Title}» карызы {MoneyText.Som(d.Amount)} эки жолу жазылганга окшош — төлөнбөйт. Аны NurCRM сайтынан текшериңиз.",
                $"The debt “{d.Title}” of {MoneyText.Som(d.Amount)} looks like a double entry — it is not paid. Check it on the NurCRM website.",
                $"«{d.Title}» borcu {MoneyText.Som(d.Amount)} çift kayda benziyor — ödenmez. NurCRM sitesinden kontrol edin.",
                $"«{d.Title}» qarzi {MoneyText.Som(d.Amount)} ikki marta yozilgan bo'lishi mumkin — to'lanmaydi. Uni NurCRM saytida tekshiring.")));
            var queue = fresh.Where(d => d.IsDebt && d.IsOpen && !dupIds.Contains(d.Id))
                .SelectMany(d => d.Installments.Where(i => i.Remaining > 0.005).Select(i => (Deal: d, Inst: i)))
                .OrderBy(x => x.Inst.DueDate ?? DateTime.MaxValue).ThenBy(x => x.Inst.Number).ToList();
            if (queue.Count == 0)
            {
                PosDialogs.Info(owner, skippedDups.Count > 0
                    ? dupNote
                    : T("Неоплаченных взносов нет — карточка обновлена.", "Төлөнбөгөн төлөмдөр жок — карточка жаңыртылды.", "No unpaid instalments — the card was refreshed.",
                        "Ödenmemiş taksit yok — kart yenilendi.", "To'lanmagan bo'laklar yo'q — karta yangilandi."));
                await ReloadAsync().ConfigureAwait(true);
                return;
            }
            var total = queue.Sum(x => x.Inst.Remaining);
            var withoutSchedule = fresh.Where(d => d.IsDebt && d.IsOpen && !dupIds.Contains(d.Id) && d.Installments.All(i => i.Remaining <= 0.005)).Sum(d => d.Remaining);
            // 2026-11-26 (владелец: платить поставщику можно было только 100 %): вместо «Оплатить весь долг N?» — окно с суммой от 0,01 до остатка очереди, «Весь долг / 50 % / 20 %» и способом оплаты;
            // сумма раскладывается по взносам в порядке сроков (SupplierDebtPayMath.Plan): целиком закрытый взнос уходит без amount, последний — с amount (частично)
            var scope = T($"взносов к оплате: {queue.Count} (по порядку сроков, каждый отдельным платежом)", $"төлөнө турган төлөмдөр: {queue.Count} (мөөнөт боюнча, ар бири өзүнчө төлөм)",
                $"instalments to pay: {queue.Count} (in due-date order, each as a separate payment)", $"ödenecek taksit: {queue.Count} (vade sırasıyla, her biri ayrı ödeme)",
                $"to'lanadigan bo'laklar: {queue.Count} (muddat tartibida, har biri alohida to'lov)");
            var extra = new List<string>();
            if (withoutSchedule > 0.005)
                extra.Add(T($"Долг без графика ({MoneyText.Som(withoutSchedule)}) сюда не входит — его гасят на сайте NurCRM.",
                    $"Графиксиз карыз ({MoneyText.Som(withoutSchedule)}) бул жакка кирбейт — аны NurCRM сайтында төлөңүз.",
                    $"Debt without a schedule ({MoneyText.Som(withoutSchedule)}) is not included — pay it on the NurCRM website.",
                    $"Plansız borç ({MoneyText.Som(withoutSchedule)}) buna dahil değil — NurCRM sitesinde ödeyin.",
                    $"Jadvalsiz qarz ({MoneyText.Som(withoutSchedule)}) bunga kirmaydi — uni NurCRM saytida to'lang."));
            if (skippedDups.Count > 0)
                extra.Add(dupNote);
            var dialog = new SupplierDebtPayDialog(_info.Name, scope, total, T("Долг к оплате", "Төлөнө турган карыз", "Debt to pay", "Ödenecek borç", "To'lanadigan qarz"), string.Join("\n", extra));
            if (await dialog.ShowDialog<SupplierDebtPayChoice?>(owner).ConfigureAwait(true) is not { } choice)
                return;
            if (skippedDups.Count == 0) // 2026-11-26 (ответ Умара 26.11): одна сумма — один запрос pay-supplier-debt, сервер раскладывает по взносам от старых к новым и отвечает {paid, left}
            {
                await PayWholeDebtOneSumAsync(owner, choice, total).ConfigureAwait(true);
                return;
            }
            var steps = SupplierDebtPayMath.Plan(queue.Select(x => (x.Deal.Id, x.Inst.Id, x.Inst.Remaining)), choice.Amount);

            var cashflowsBefore = fresh.Sum(d => d.Cashflows.Count);
            var done = 0;
            var paidSum = 0.0;
            string? failure = null;
            var timedOut = false;
            foreach (var step in steps)
            {
                var keyId = PayKeyId(step.DealId, step.InstallmentId, step.Remaining, step.IsFull ? null : step.Amount, choice.Method);
                var key = PendingMoneyKeys.GetOrCreate(PayKeySignature(keyId));
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    await _svc.PayInstallmentAsync(_info.Id, step.DealId, step.InstallmentId, key,
                        $"Оплата долга поставщику ({T("из программы владельца, весь долг", "ээсинин программасынан, бардык карыз", "from the owner app, whole debt", "sahip uygulamasından, tüm borç", "egasi dasturidan, butun qarz")}){PayMethodNote(choice)}", cts.Token,
                        step.IsFull ? null : step.Amount, choice.Method).ConfigureAwait(true);
                    PendingMoneyKeys.Forget(PayKeySignature(keyId));
                    done++;
                    paidSum += step.Amount;
                    PosLogger.Log($"PAYMENT: долг поставщику {_info.Id}: сделка {step.DealId}, взнос {step.InstallmentId}, {step.Amount:0.00} сом из {step.Remaining:0.00} ({choice.Method}) — сервер принял ({done} из {steps.Count}).", "PAYMENT");
                }
                catch (Exception ex)
                {
                    timedOut = ex is OperationCanceledException or TimeoutException || PendingIdempotencyKey.IsOutcomeUnknown(ex); // 2026-11-06: В2 Л4-24 — обрыв связи не «отказ»
                    if (!timedOut)
                        PendingMoneyKeys.Forget(PayKeySignature(keyId));
                    failure = timedOut ? "" : ServerTelegramBotApi.DescribeFields(ex) + (SupplierDebtPayMath.IsPartialRefused(ex, !step.IsFull) ? PartialRefusedText() : "");
                    PosLogger.Log($"PAYMENT: долг поставщику {_info.Id}: сделка {step.DealId}, взнос {step.InstallmentId} — {(timedOut ? "ответ не получен" : "отказ")} ({ex.GetType().Name}: {ex.Message}).", "PAYMENT");
                    break;
                }
            }

            await ReloadAsync().ConfigureAwait(true);
            var cashflowsAfter = _deals.Sum(d => d.Cashflows.Count);
            var expenseNote = done > 0 && cashflowsAfter < cashflowsBefore + done
                ? "\n" + T("Но сервер записал не все расходы в кассу — сверьте движение денег на сайте NurCRM.",
                    "Бирок сервер бардык чыгымдарды кассага жазган жок — акча кыймылын NurCRM сайтынан салыштырыңыз.",
                    "But the server did not record every cash expense — check the money movement on the NurCRM website.",
                    "Ancak sunucu tüm kasa giderlerini kaydetmedi — para hareketini NurCRM sitesinde karşılaştırın.",
                    "Ammo server barcha kassa xarajatlarini yozmadi — pul harakatini NurCRM saytida solishtiring.")
                : "";
            if (failure is null)
                PosDialogs.Info(owner, (choice.IsFull
                    ? T($"Весь долг оплачен: {done} взносов на {MoneyText.Som(paidSum)}.", $"Бардык карыз төлөндү: {done} төлөм, {MoneyText.Som(paidSum)}.",
                        $"The whole debt is paid: {done} instalments, {MoneyText.Som(paidSum)}.", $"Tüm borç ödendi: {done} taksit, {MoneyText.Som(paidSum)}.", $"Butun qarz to'landi: {done} bo'lak, {MoneyText.Som(paidSum)}.")
                    : T($"Оплачено {MoneyText.Som(paidSum)} (взносов: {done}). ", $"{MoneyText.Som(paidSum)} төлөндү (төлөмдөр: {done}). ", $"Paid {MoneyText.Som(paidSum)} (instalments: {done}). ",
                        $"{MoneyText.Som(paidSum)} ödendi (taksit: {done}). ", $"{MoneyText.Som(paidSum)} to'landi (bo'laklar: {done}). ") + DebtLeftText()) + expenseNote);
            else
                PosDialogs.Warning(owner, T($"Оплачено {done} из {steps.Count} взносов на {MoneyText.Som(paidSum)}. ", $"{steps.Count} төлөмдүн {done} төлөндү, {MoneyText.Som(paidSum)}. ",
                        $"Paid {done} of {steps.Count} instalments, {MoneyText.Som(paidSum)}. ", $"{steps.Count} taksitten {done} ödendi, {MoneyText.Som(paidSum)}. ", $"{steps.Count} bo'lakdan {done} to'landi, {MoneyText.Som(paidSum)}. ")
                    + (timedOut
                        ? T("Ответ сервера не получен — следующий взнос мог пройти. Карточка перечитана: проверьте остаток; повторное нажатие не проведёт оплату второй раз.",
                            "Серверден жооп алынган жок — кийинки төлөм өтүп кетиши мүмкүн. Карточка жаңыртылды: калдыкты текшериңиз; кайра басуу экинчи жолу төлөбөйт.",
                            "No answer from the server — the next instalment may have gone through. The card was refreshed: check the balance; pressing again will not pay twice.",
                            "Sunucudan yanıt alınamadı — sıradaki taksit geçmiş olabilir. Kart yenilendi: bakiyeyi kontrol edin; tekrar basmak ikinci kez ödemez.",
                            "Serverdan javob olmadi — keyingi bo'lak o'tgan bo'lishi mumkin. Karta yangilandi: qoldiqni tekshiring; qayta bosish ikkinchi marta to'lamaydi.")
                        : T("Сервер не принял оплату: ", "Сервер төлөмдү кабыл алган жок: ", "The server did not accept the payment: ", "Sunucu ödemeyi kabul etmedi: ", "Server to'lovni qabul qilmadi: ") + failure)
                    + expenseNote);
        }
        finally
        {
            _paying = false;
            button.IsEnabled = true;
        }
    }

    /// <summary>2026-11-26: оплата долга поставщику одной суммой (любая часть, ответ Умара 26.11): POST clients/{id}/pay-supplier-debt/ с ключом повтора; ответ {paid, left}; карточка перечитывается.</summary>
    private async Task PayWholeDebtOneSumAsync(Window owner, SupplierDebtPayChoice choice, double total)
    {
        var keyId = $"supplier-debt|{_info.Id}|{choice.Amount.ToString("0.00", CultureInfo.InvariantCulture)}|{choice.Method}|{total.ToString("0.00", CultureInfo.InvariantCulture)}";
        var key = PendingMoneyKeys.GetOrCreate(PayKeySignature(keyId));
        SupplierDebtPayResult result;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            result = await _svc.PaySupplierDebtAsync(_info.Id, choice.Amount, choice.Method,
                key, $"Оплата долга поставщику ({T("из программы владельца", "ээсинин программасынан", "from the owner app", "sahip uygulamasından", "egasi dasturidan")}){PayMethodNote(choice)}", cts.Token).ConfigureAwait(true);
            PendingMoneyKeys.Forget(PayKeySignature(keyId));
            PosLogger.Log($"PAYMENT: долг поставщику {_info.Id}: pay-supplier-debt {choice.Amount:0.00} сом ({choice.Method}) — сервер принял, оплачено {result.Paid:0.00}, осталось {(result.Left is { } l ? l.ToString("0.00", CultureInfo.InvariantCulture) : "?")}.", "PAYMENT");
        }
        catch (Exception ex)
        {
            var timedOut = ex is OperationCanceledException or TimeoutException || PendingIdempotencyKey.IsOutcomeUnknown(ex);
            if (!timedOut)
                PendingMoneyKeys.Forget(PayKeySignature(keyId));
            PosLogger.Log($"PAYMENT: долг поставщику {_info.Id}: pay-supplier-debt {choice.Amount:0.00} — {(timedOut ? "ответ не получен" : "отказ")} ({ex.GetType().Name}: {ex.Message}).", "PAYMENT");
            PosDialogs.Warning(owner, timedOut
                ? T("Ответ сервера не получен — оплата могла пройти. Карточка перечитана: проверьте долг. Повторное нажатие с той же суммой не проведёт оплату второй раз.",
                    "Серверден жооп алынган жок — төлөм өтүп кетиши мүмкүн. Карточка жаңыртылды: карызды текшериңиз. Ошол эле сумма менен кайра басуу төлөмдү экинчи жолу өткөрбөйт.",
                    "No answer from the server — the payment may have gone through. The card was refreshed: check the debt. Pressing again with the same amount will not pay twice.",
                    "Sunucudan yanıt alınamadı — ödeme geçmiş olabilir. Kart yenilendi: borcu kontrol edin. Aynı tutarla tekrar basmak ikinci kez ödemez.",
                    "Serverdan javob olmadi — to'lov o'tgan bo'lishi mumkin. Karta yangilandi: qarzni tekshiring. Shu summa bilan qayta bosish ikkinchi marta to'lamaydi.")
                : T("Сервер не принял оплату: ", "Сервер төлөмдү кабыл алган жок: ", "The server did not accept the payment: ", "Sunucu ödemeyi kabul etmedi: ", "Server to'lovni qabul qilmadi: ") + ServerTelegramBotApi.DescribeFields(ex));
            await ReloadAsync().ConfigureAwait(true);
            return;
        }
        await ReloadAsync().ConfigureAwait(true);
        var paidText = MoneyText.Som(result.Paid);
        var leftText = result.Left is { } left
            ? left > 0.005
                ? T($"Долг перед поставщиком: {MoneyText.Som(left)}.", $"Жеткирүүчүнүн алдындагы карыз: {MoneyText.Som(left)}.", $"Debt to the supplier: {MoneyText.Som(left)}.", $"Tedarikçiye borç: {MoneyText.Som(left)}.", $"Yetkazib beruvchi oldidagi qarz: {MoneyText.Som(left)}.")
                : T("Долга перед поставщиком больше нет.", "Жеткирүүчүнүн алдында карыз калган жок.", "There is no debt to the supplier any more.", "Tedarikçiye artık borç yok.", "Yetkazib beruvchi oldida qarz qolmadi.")
            : DebtLeftText();
        PosDialogs.Info(owner, T($"Оплачено {paidText}. ", $"{paidText} төлөндү. ", $"Paid {paidText}. ", $"{paidText} ödendi. ", $"{paidText} to'landi. ") + leftText);
    }

    /// <summary>Перечитать карточку после записи долга (долги, kpis, закупки).</summary>
    internal async Task ReloadAsync()
    {
        _errors.Clear();
        _loading = true;
        Render();
        await LoadAsync().ConfigureAwait(true);
    }

    /// <summary>Приход, совпавший с закупкой по времени (± 3 с): кто принял, сколько возвращено.</summary>
    private SupplierReceipt? ReceiptFor(SupplierPurchaseGroup g) =>
        _receipts.Where(r => r.CreatedAt is { } at && Math.Abs((at - g.At).TotalSeconds) <= 3).OrderBy(r => Math.Abs((r.CreatedAt!.Value - g.At).TotalSeconds)).FirstOrDefault();

    private DateTime? PeriodStart => _period switch
    {
        "month" => new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1),
        "quarter" => DateTime.Today.AddMonths(-3),
        "year" => DateTime.Today.AddYears(-1),
        _ => null,
    };

    // ------------------------------------------------------------------ отрисовка

    private void Render()
    {
        _body.Children.Clear();
        if (_loading)
        {
            _body.Children.Add(Soft(T("Загружаю карточку поставщика…", "Жеткирүүчүнүн карточкасы жүктөлүүдө…", "Loading the supplier card…", "Tedarikçi kartı yükleniyor…", "Yetkazib beruvchi kartasi yuklanmoqda…")));
            return;
        }
        switch (_tab)
        {
            case "debts": RenderDebts(); break;
            case "purchases": RenderPurchases(); break;
            case "products": RenderProducts(); break;
            case "returns": RenderReturns(); break;
            case "payments": RenderPayments(); break;
            default: RenderSummary(); break;
        }
    }

    private bool PartError(string key)
    {
        if (!_errors.TryGetValue(key, out var why))
            return false;
        var e = new TextBlock { Text = T("Не удалось загрузить: ", "Жүктөө мүмкүн болгон жок: ", "Couldn't load: ", "Yüklenemedi: ", "Yuklab bo'lmadi: ") + why, FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = true };
        _body.Children.Add(SectionCards.ErrorBox(this, e));
        return true;
    }

    private void RenderSummary()
    {
        var periods = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (key, text) in new[]
                 {
                     ("month", T("Этот месяц", "Бул ай", "This month", "Bu ay", "Shu oy")), ("quarter", T("3 месяца", "3 ай", "3 months", "3 ay", "3 oy")),
                     ("year", T("Год", "Жыл", "Year", "Yıl", "Yil")), ("all", T("Всё время", "Бардык убакыт", "All time", "Tüm zamanlar", "Butun davr")),
                 })
        {
            var seg = UiKit.Seg(text, key == _period);
            seg.Click += (_, _) =>
            {
                _period = key;
                Render();
            };
            periods.Children.Add(seg);
        }
        var periodBox = UiKit.Segment(periods);
        periodBox.HorizontalAlignment = HorizontalAlignment.Left;
        _body.Children.Add(periodBox);

        var from = PeriodStart;
        var groups = Groups.Where(g => from is null || g.At >= from).ToList();
        var returns = ActiveReturns.Where(r => from is null || (r.CreatedAt ?? DateTime.MinValue) >= from).ToList(); // 2026-11-11: без аннулированных
        var kpi = new NurMarketKassa.AvaloniaHost.Views.Controls.KpiTileGrid { MinTileWidth = 180, Spacing = 8 };
        kpi.Children.Add(UiKit.Kpi(T("Мы должны", "Биз карызбыз", "We owe", "Borcumuz", "Qarzimiz"), MoneyText.Som(Debt), danger: Debt > 0.005));
        kpi.Children.Add(UiKit.Kpi(T("Просрочено", "Мөөнөтү өттү", "Overdue", "Vadesi geçmiş", "Muddati o'tgan"), MoneyText.Som(Overdue), danger: Overdue > 0.005));
        kpi.Children.Add(UiKit.Kpi(T("Аванс у поставщика", "Жеткирүүчүдөгү аванс", "Advance to the supplier", "Tedarikçideki avans", "Yetkazib beruvchidagi avans"), MoneyText.Som(Advance)));
        kpi.Children.Add(UiKit.Kpi(T($"Закупки за период ({groups.Count})", $"Мезгилдеги сатып алуулар ({groups.Count})", $"Purchases in the period ({groups.Count})",
            $"Dönemdeki alımlar ({groups.Count})", $"Davrdagi xaridlar ({groups.Count})"), MoneyText.Som(groups.Sum(g => g.Total))));
        kpi.Children.Add(UiKit.Kpi(T($"Возвраты за период ({returns.Count})", $"Мезгилдеги кайтаруулар ({returns.Count})", $"Returns in the period ({returns.Count})",
            $"Dönemdeki iadeler ({returns.Count})", $"Davrdagi qaytarishlar ({returns.Count})"), MoneyText.Som(returns.Sum(r => r.Total))));
        _body.Children.Add(kpi);
        // 2026-10-20, аудит владельца: у одного поставщика «Мы должны» и «Аванс» сразу — непонятно, кто кому должен. Поясняем.
        if (Advance > 0.005)
            _body.Children.Add(Soft(Debt > 0.005
                ? T("Аванс — сколько внесено вперёд по сделкам «Предоплата». Он не вычитается из долга: долг и предоплата — разные сделки NurCRM.",
                    "Аванс — «Алдын ала төлөм» келишимдери боюнча алдын ала төлөнгөнү. Ал карыздан кемитилбейт: карыз жана алдын ала төлөм — NurCRMдеги башка-башка келишимдер.",
                    "Advance is what was paid ahead on “Prepayment” deals. It is not subtracted from the debt: debt and prepayment are separate NurCRM deals.",
                    "Avans, «Ön ödeme» anlaşmalarında peşin ödenen tutardır. Borçtan düşülmez: borç ve ön ödeme NurCRM'de ayrı anlaşmalardır.",
                    "Avans — «Oldindan to'lov» bitimlari bo'yicha oldindan to'langani. U qarzdan ayirilmaydi: qarz va oldindan to'lov — NurCRMda alohida bitimlar.")
                : T("Аванс — сколько внесено вперёд по сделкам «Предоплата».", "Аванс — «Алдын ала төлөм» келишимдери боюнча алдын ала төлөнгөнү.",
                    "Advance is what was paid ahead on “Prepayment” deals.", "Avans, «Ön ödeme» anlaşmalarında peşin ödenen tutardır.",
                    "Avans — «Oldindan to'lov» bitimlari bo'yicha oldindan to'langani.")));

        // Ближайший платёж по графику.
        var next = NextInstallment;
        var line = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap };
        Use(line, TextBlock.ForegroundProperty, "BrushText");
        if (next?.DueDate is { } due)
        {
            line.Inlines!.Add(new Run(T("Ближайший платёж: ", "Жакынкы төлөм: ", "Next payment: ", "Sonraki ödeme: ", "Keyingi to'lov: ")));
            var r = new Run($"{due:dd.MM.yyyy} — {MoneyText.Som(next.Remaining)}") { FontWeight = FontWeight.SemiBold };
            var today = ServerClock.Today; // 2026-12-25 (аудит владельца №16, п. 5): просрочка — по дню сервера, а не часам ПК
            if (due.Date < today)
                r.Bind(TextElement.ForegroundProperty, line.GetResourceObservable("BrushDanger")); // 2026-11-07 (память, В11): ресурс берём у своего TextBlock, а не у всей карточки — перерисованная строка не копится в её подписках
            line.Inlines.Add(r);
            if (due.Date < today)
                line.Inlines.Add(new Run(T($" · просрочен на {(today - due.Date).Days} дн.", $" · {(today - due.Date).Days} күн кечикти", $" · {(today - due.Date).Days} days overdue",
                    $" · {(today - due.Date).Days} gün gecikti", $" · {(today - due.Date).Days} kun kechikdi")));
        }
        else
            line.Text = Debt > 0.005
                ? T("Срока оплаты у долга нет — график на сайте не задан.", "Карыздын төлөө мөөнөтү жок — сайтта график коюлган эмес.", "The debt has no due date — no schedule was set on the website.",
                    "Borcun vadesi yok — sitede plan belirlenmemiş.", "Qarzning to'lov muddati yo'q — saytda jadval belgilanmagan.")
                : T("Платежей по графику нет — перед поставщиком долгов нет.", "График боюнча төлөм жок — жеткирүүчү алдында карыз жок.", "No scheduled payments — nothing is owed to the supplier.",
                    "Planlı ödeme yok — tedarikçiye borç yok.", "Jadval bo'yicha to'lov yo'q — yetkazib beruvchi oldida qarz yo'q.");
        _body.Children.Add(line);

        // Предупреждения (только показ): закупка в долг без записи долга, двойные записи, возврат «в счёт долга».
        var warnings = new List<string>();
        // 2026-10-20, этап П3: не записанные долги — плашками с кнопкой «Записать долг».
        AddQueueBox();
        foreach (var g in Unrecorded)
            _body.Children.Add(UnrecordedBox(g));
        foreach (var d in SupplierApiService.SuspectedDuplicates(_deals))
            warnings.Add(T($"Похоже на двойную запись: долг «{d.Title}» на {MoneyText.Som(d.Amount)} записан дважды ({d.CreatedAt:dd.MM.yyyy HH:mm}). Проверьте на сайте NurCRM.",
                $"Эки жолу жазылганга окшойт: «{d.Title}» карызы {MoneyText.Som(d.Amount)} эки жолу жазылган ({d.CreatedAt:dd.MM.yyyy HH:mm}). NurCRM сайтынан текшериңиз.",
                $"Looks like a double entry: the debt “{d.Title}” of {MoneyText.Som(d.Amount)} was recorded twice ({d.CreatedAt:dd.MM.yyyy HH:mm}). Check it on the NurCRM website.",
                $"Çift kayıt gibi görünüyor: «{d.Title}» borcu {MoneyText.Som(d.Amount)} iki kez kaydedilmiş ({d.CreatedAt:dd.MM.yyyy HH:mm}). NurCRM sitesinden kontrol edin.",
                $"Ikki marta yozilgan bo'lishi mumkin: «{d.Title}» qarzi {MoneyText.Som(d.Amount)} ikki marta yozilgan ({d.CreatedAt:dd.MM.yyyy HH:mm}). NurCRM saytida tekshiring."));
        // 2026-11-26: сервер с признаком supplier_return_debt_offset_v2 сам уменьшает долг при зачёте — предупреждение «сервер пока не уменьшает» устарело и сбивало (владелец: «долг не минусуется»)
        if (!ServerCapabilities.Has(ServerCapabilities.SupplierReturnDebtOffsetV2))
            foreach (var r in ActiveReturns.Where(r => r.Compensation == "debt_offset")) // 2026-11-11: аннулированный зачёт — не предупреждение
                warnings.Add(OffsetText(r));
        if (warnings.Count > 0)
            _body.Children.Add(WarningBox(warnings));

        // Реквизиты.
        var reqs = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*") };
        var items = new (string Label, string Value)[]
        {
            (T("Телефон", "Телефон", "Phone", "Telefon", "Telefon"), _info.Phone),
            ("Email", _info.Email),
            (T("ОсОО / компания", "ЖЧК / компания", "Company", "Şirket", "MChJ / kompaniya"), _info.Llc),
            (T("ИНН", "ИНН", "Tax ID", "Vergi no", "STIR"), _info.Inn),
            (T("ОКПО", "ОКПО", "OKPO", "OKPO", "OKPO"), _info.Okpo),
            (T("Расчётный счёт", "Эсептешүү эсеби", "Bank account", "Banka hesabı", "Hisob raqami"), _info.Score),
            (T("БИК", "БИК", "Bank code (BIK)", "Banka kodu (BIK)", "BIK"), _info.Bik),
            (T("В базе с", "Базада", "Added", "Eklendi", "Bazada"), _info.CreatedAt is { } c ? c.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : ""),
            (T("Адрес", "Дарек", "Address", "Adres", "Manzil"), _info.Address),
        };
        for (var i = 0; i < items.Length; i++)
        {
            var row = i / 2;
            var col = i % 2 * 2;
            if (reqs.RowDefinitions.Count <= row)
                reqs.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new ThemedText("NurFontCaption") { Text = items[i].Label, FontWeight = FontWeight.SemiBold, Margin = new Thickness(col == 0 ? 0 : 24, 4, 12, 4), VerticalAlignment = VerticalAlignment.Top };
            Use(label, TextBlock.ForegroundProperty, "BrushTextSoft");
            var value = new TextBlock { Text = items[i].Value.Length > 0 ? items[i].Value : "—", FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
            Use(value, TextBlock.ForegroundProperty, items[i].Value.Length > 0 ? "BrushText" : "BrushTextSoft");
            Grid.SetRow(label, row);
            Grid.SetColumn(label, col);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, col + 1);
            if (i == items.Length - 1 && col == 0)
                Grid.SetColumnSpan(value, 3);
            reqs.Children.Add(label);
            reqs.Children.Add(value);
        }
        var reqBox = new StackPanel { Spacing = 6 };
        reqBox.Children.Add(Caption(T("Реквизиты", "Реквизиттер", "Details", "Künye", "Rekvizitlar")));
        reqBox.Children.Add(reqs);
        if (_info.Inn.Length == 0 && _info.Score.Length == 0)
            reqBox.Children.Add(Soft(T("ИНН и расчётный счёт не заполнены — их можно добавить кнопкой «Изменить».", "ИНН жана эсептешүү эсеби толтурулган эмес — «Өзгөртүү» баскычы менен кошсо болот.",
                "Tax ID and bank account are empty — add them with “Edit”.", "Vergi no ve banka hesabı boş — «Düzenle» ile ekleyebilirsiniz.",
                "STIR va hisob raqami to'ldirilmagan — ularni «O'zgartirish» tugmasi bilan qo'shish mumkin.")));
        _body.Children.Add(SectionCards.Group(this, reqBox));
        PartError("kpis");
    }

    private string UnknownText(SupplierPurchaseGroup g) =>
        T($"Закупка {g.At:dd.MM.yyyy HH:mm} на {MoneyText.Som(g.Lines.Where(l => l.PaymentType == "debt").Sum(l => l.Amount))} помечена «в долг», но приход не удалось определить (список приходов не загрузился или закупка старше загруженных) — это может быть товар на реализации. Долг на всю сумму не предлагаем: проверьте приход в «Закупках» и долг на сайте NurCRM.",
            $"{g.At:dd.MM.yyyy HH:mm} сатып алуусу, {MoneyText.Som(g.Lines.Where(l => l.PaymentType == "debt").Sum(l => l.Amount))}, «карызга» деп белгиленген, бирок кирүүнү аныктоого болгон жок (кириштер тизмеси жүктөлгөн жок же сатып алуу жүктөлгөндөн эски) — бул сатууга алынган товар болушу мүмкүн. Бардык сумма боюнча карыз сунушталбайт: кирүүнү «Сатып алууларда» жана карызды NurCRM сайтында текшериңиз.",
            $"The purchase of {g.At:dd.MM.yyyy HH:mm} for {MoneyText.Som(g.Lines.Where(l => l.PaymentType == "debt").Sum(l => l.Amount))} is marked “on credit”, but its receipt could not be identified (the receipts list did not load or the purchase is older than the loaded ones) — it may be goods on consignment. A debt for the full amount is not offered: check the receipt in “Purchases” and the debt on the NurCRM website.",
            $"{g.At:dd.MM.yyyy HH:mm} tarihli {MoneyText.Som(g.Lines.Where(l => l.PaymentType == "debt").Sum(l => l.Amount))} tutarındaki alım «veresiye» işaretli, ancak giriş belirlenemedi (giriş listesi yüklenmedi veya alım yüklenenlerden eski) — konsinyasyon ürünü olabilir. Tüm tutar için borç önerilmez: girişi «Alımlar»da, borcu NurCRM sitesinde kontrol edin.",
            $"{g.At:dd.MM.yyyy HH:mm} dagi {MoneyText.Som(g.Lines.Where(l => l.PaymentType == "debt").Sum(l => l.Amount))} lik xarid «qarzga» deb belgilangan, lekin kirimni aniqlab bo'lmadi (kirimlar ro'yxati yuklanmadi yoki xarid yuklanganlardan eski) — bu sotuvga olingan mahsulot bo'lishi mumkin. To'liq summa bo'yicha qarz taklif qilinmaydi: kirimni «Xaridlar»da, qarzni NurCRM saytida tekshiring.");

    private string UnrecordedText(SupplierPurchaseGroup g) =>
        T($"Закупка в долг без записи долга: {g.At:dd.MM.yyyy HH:mm} на {MoneyText.Som(g.Lines.Where(l => l.PaymentType == "debt").Sum(l => l.Amount))}. Долг не виден в «Долгах» и на сайте NurCRM.",
            $"Карызга сатып алуу, карыз жазылган эмес: {g.At:dd.MM.yyyy HH:mm}, {MoneyText.Som(g.Lines.Where(l => l.PaymentType == "debt").Sum(l => l.Amount))}. Карыз «Карыздарда» жана NurCRM сайтында көрүнбөйт.",
            $"Purchase on credit without a debt record: {g.At:dd.MM.yyyy HH:mm}, {MoneyText.Som(g.Lines.Where(l => l.PaymentType == "debt").Sum(l => l.Amount))}. The debt isn't shown in “Debts” or on the NurCRM website.",
            $"Borç kaydı olmayan veresiye alım: {g.At:dd.MM.yyyy HH:mm}, {MoneyText.Som(g.Lines.Where(l => l.PaymentType == "debt").Sum(l => l.Amount))}. Borç «Borçlar»da ve NurCRM sitesinde görünmüyor.",
            $"Qarz yozuvisiz qarzga xarid: {g.At:dd.MM.yyyy HH:mm}, {MoneyText.Som(g.Lines.Where(l => l.PaymentType == "debt").Sum(l => l.Amount))}. Qarz «Qarzlar»da va NurCRM saytida ko'rinmaydi.");

    private static string OffsetText(SupplierReturnInfo r) =>
        T($"Возврат «в счёт долга» {r.CreatedAt:dd.MM.yyyy} на {MoneyText.Som(r.Total)}: сервер пока не уменьшает по нему долг — сверьте остаток с поставщиком.",
            $"«Карыздын эсебине» кайтаруу {r.CreatedAt:dd.MM.yyyy}, {MoneyText.Som(r.Total)}: сервер азырынча ал боюнча карызды азайтпайт — калдыкты жеткирүүчү менен салыштырыңыз.",
            $"Return “against the debt” on {r.CreatedAt:dd.MM.yyyy}, {MoneyText.Som(r.Total)}: the server doesn't reduce the debt for it yet — check the balance with the supplier.",
            $"«Borca mahsuben» iade {r.CreatedAt:dd.MM.yyyy}, {MoneyText.Som(r.Total)}: sunucu bunun için borcu henüz düşürmüyor — bakiyeyi tedarikçiyle doğrulayın.",
            $"«Qarz hisobiga» qaytarish {r.CreatedAt:dd.MM.yyyy}, {MoneyText.Som(r.Total)}: server hozircha u bo'yicha qarzni kamaytirmaydi — qoldiqni yetkazib beruvchi bilan solishtiring.");

    // ── Долги ──

    private void RenderDebts()
    {
        if (PartError("debts"))
            return;
        var open = OpenDebts.OrderBy(d => d.NextInstallment?.DueDate ?? DateTime.MaxValue).ToList();
        var paid = _deals.Where(d => d.IsDebt && !d.IsOpen).ToList();
        var prepayments = _deals.Where(d => d.IsPrepayment).ToList();
        AddQueueBox();
        foreach (var g in Unrecorded)
            _body.Children.Add(UnrecordedBox(g));
        if (open.Count == 0 && paid.Count == 0 && prepayments.Count == 0)
        {
            _body.Children.Add(SectionCards.Empty(this, T("Долгов перед этим поставщиком нет. Закупка «в долг» на сайте NurCRM записывает долг сюда — с графиком платежей и сроком.",
                "Бул жеткирүүчү алдында карыз жок. NurCRM сайтында «карызга» сатып алуу карызды бул жерге жазат — төлөм графиги жана мөөнөтү менен.",
                "Nothing is owed to this supplier. A purchase “on credit” on the NurCRM website records the debt here — with a payment schedule and due date.",
                "Bu tedarikçiye borç yok. NurCRM sitesinde «veresiye» alım borcu buraya ödeme planı ve vadesiyle kaydeder.",
                "Bu yetkazib beruvchi oldida qarz yo'q. NurCRM saytida «qarzga» xarid qarzni shu yerga — to'lov jadvali va muddati bilan yozadi.")));
            return;
        }
        // Итог одной строкой; красное — только сумма долга и просрочка.
        var total = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        Use(total, TextBlock.ForegroundProperty, "BrushText");
        total.Inlines!.Add(new Run(T("Мы должны ", "Биз карызбыз ", "We owe ", "Borcumuz ", "Qarzimiz ")));
        total.Inlines.Add(Red(MoneyText.Som(open.Sum(d => d.Remaining)), Debt > 0.005, total));
        if (Overdue > 0.005)
        {
            total.Inlines.Add(new Run(T(" · просрочено ", " · мөөнөтү өттү ", " · overdue ", " · vadesi geçmiş ", " · muddati o'tgan ")));
            total.Inlines.Add(Red(MoneyText.Som(Overdue), true, total));
        }
        total.Inlines.Add(new Run(T($" · долгов: {open.Count}", $" · карыздар: {open.Count}", $" · debts: {open.Count}", $" · borç: {open.Count}", $" · qarzlar: {open.Count}")));
        // 2026-10-23, просьба владельца: «кнопка погасить весь долг где?» — все неоплаченные взносы одним подтверждением.
        var topRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        topRow.Children.Add(total);
        // 2026-10-23 (аудит, круг 8, В-4): в подписи кнопки — взносы без «двойных записей» (их «Погасить весь долг» не оплачивает).
        var dupIdsForAll = SupplierApiService.SuspectedDuplicates(_deals).Select(x => x.Id).ToHashSet();
        var openInstallments = open.Where(d => !dupIdsForAll.Contains(d.Id)).Sum(d => d.Installments.Count(i => i.Remaining > 0.005));
        if (SupplierDebtUi.CanRecordDebts && open.Sum(d => d.Installments.Count(i => i.Remaining > 0.005)) > 0)
        {
            var payAll = SmallOutline(T("Погасить весь долг", "Бардык карызды төлөө", "Pay off the whole debt", "Tüm borcu öde", "Butun qarzni to'lash"));
            payAll.Height = 44;
            payAll.Margin = new Thickness(12, 0, 0, 0);
            payAll.VerticalAlignment = VerticalAlignment.Center;
            Avalonia.Automation.AutomationProperties.SetName(payAll, T($"Погасить весь долг поставщику, взносов: {openInstallments}", $"Жеткирүүчүнүн бардык карызын төлөө, төлөмдөр: {openInstallments}",
                $"Pay off the whole debt to the supplier, instalments: {openInstallments}", $"Tedarikçiye tüm borcu öde, taksit: {openInstallments}", $"Yetkazib beruvchiga butun qarzni to'lash, bo'laklar: {openInstallments}"));
            payAll.Click += async (_, _) => await PayAllDebtAsync(payAll).ConfigureAwait(true);
            Grid.SetColumn(payAll, 1);
            topRow.Children.Add(payAll);
        }
        _body.Children.Add(topRow);
        if (open.Count == 0)
            _body.Children.Add(Soft(T("Все долги перед поставщиком погашены.", "Жеткирүүчү алдындагы бардык карыздар төлөндү.", "All debts to the supplier are paid off.", "Tedarikçiye tüm borçlar ödendi.", "Yetkazib beruvchi oldidagi barcha qarzlar to'langan.")));
        var duplicates = SupplierApiService.SuspectedDuplicates(_deals).Select(d => d.Id).ToHashSet();
        foreach (var d in open)
            _body.Children.Add(DebtCard(d, duplicates.Contains(d.Id)));

        if (prepayments.Count > 0)
        {
            _body.Children.Add(Caption(T("Предоплаты поставщику", "Жеткирүүчүгө алдын ала төлөмдөр", "Prepayments to the supplier", "Tedarikçiye ön ödemeler", "Yetkazib beruvchiga oldindan to'lovlar")));
            foreach (var d in prepayments)
                _body.Children.Add(SimpleDealCard(d, T($"сумма {MoneyText.Som(d.Amount)} · внесено {MoneyText.Som(d.Prepayment)}", $"суммасы {MoneyText.Som(d.Amount)} · төлөндү {MoneyText.Som(d.Prepayment)}",
                    $"amount {MoneyText.Som(d.Amount)} · paid {MoneyText.Som(d.Prepayment)}", $"tutar {MoneyText.Som(d.Amount)} · ödenen {MoneyText.Som(d.Prepayment)}", $"summa {MoneyText.Som(d.Amount)} · to'langan {MoneyText.Som(d.Prepayment)}")));
        }
        if (paid.Count > 0)
        {
            var toggle = SmallOutline(_paidExpanded
                ? T("▴ Скрыть погашенные", "▴ Төлөнгөндөрдү жашыруу", "▴ Hide paid off", "▴ Ödenenleri gizle", "▴ To'langanlarni yashirish")
                : T($"▾ Погашенные долги ({paid.Count})", $"▾ Төлөнгөн карыздар ({paid.Count})", $"▾ Paid-off debts ({paid.Count})", $"▾ Ödenmiş borçlar ({paid.Count})", $"▾ To'langan qarzlar ({paid.Count})"));
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            toggle.Click += (_, _) =>
            {
                _paidExpanded = !_paidExpanded;
                Render();
            };
            _body.Children.Add(toggle);
            if (_paidExpanded)
                foreach (var d in paid)
                    _body.Children.Add(SimpleDealCard(d, T($"{MoneyText.Som(d.Amount)} · погашен", $"{MoneyText.Som(d.Amount)} · төлөндү", $"{MoneyText.Som(d.Amount)} · paid off",
                        $"{MoneyText.Som(d.Amount)} · ödendi", $"{MoneyText.Som(d.Amount)} · to'langan")));
        }
    }

    private Control DebtCard(SupplierDeal d, bool duplicate)
    {
        var body = new StackPanel { Spacing = 8 };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var who = new StackPanel { Spacing = 3 };
        var titleRow = new WrapPanel();
        var title = new TextBlock { Text = d.Title.Length > 0 ? d.Title : T("Долг", "Карыз", "Debt", "Borç", "Qarz"), FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        Use(title, TextBlock.ForegroundProperty, "BrushText");
        titleRow.Children.Add(title);
        if (d.Overdue > 0.005)
            titleRow.Children.Add(SectionCards.Pill(this, T($"просрочено {d.OverdueDays} дн.", $"{d.OverdueDays} күн кечикти", $"{d.OverdueDays} days overdue", $"{d.OverdueDays} gün gecikti", $"{d.OverdueDays} kun kechikdi"),
                "BrushDangerSoft", "BrushDangerOnSoft"));
        if (duplicate)
            titleRow.Children.Add(SectionCards.Pill(this, T("похоже на двойную запись", "эки жолу жазылганга окшойт", "looks like a double entry", "çift kayıt olabilir", "ikki marta yozilganga o'xshaydi"),
                "BrushWarningSoft", "BrushText"));
        who.Children.Add(titleRow);
        var next = d.NextInstallment;
        who.Children.Add(Soft(string.Join(" · ", new[]
        {
            d.CreatedAt is { } c ? T($"записан {c:dd.MM.yyyy}", $"{c:dd.MM.yyyy} жазылган", $"recorded {c:dd.MM.yyyy}", $"{c:dd.MM.yyyy} kaydedildi", $"{c:dd.MM.yyyy} yozilgan") : "",
            next?.DueDate is { } due ? T($"ближайший срок {due:dd.MM.yyyy}", $"жакынкы мөөнөт {due:dd.MM.yyyy}", $"next due {due:dd.MM.yyyy}", $"en yakın vade {due:dd.MM.yyyy}", $"eng yaqin muddat {due:dd.MM.yyyy}")
                : T("срок не задан", "мөөнөт коюлган эмес", "no due date", "vade yok", "muddat belgilanmagan"),
            T($"взносов: {d.Installments.Count}", $"бөлүктөр: {d.Installments.Count}", $"instalments: {d.Installments.Count}", $"taksit: {d.Installments.Count}", $"bo'laklar: {d.Installments.Count}"),
            NoteForPeople(d.Note),
        }.Where(x => x.Length > 0))));
        head.Children.Add(who);
        var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 0, 0) };
        var left = new TextBlock { Text = MoneyText.Som(d.Remaining), FontSize = 17, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Right };
        left.Classes.Add("num");
        Use(left, TextBlock.ForegroundProperty, "BrushDanger");
        right.Children.Add(left);
        var of = Soft(T($"из {MoneyText.Som(d.Amount)} · оплачено {MoneyText.Som(d.Paid)}", $"{MoneyText.Som(d.Amount)} ичинен · төлөндү {MoneyText.Som(d.Paid)}", $"of {MoneyText.Som(d.Amount)} · paid {MoneyText.Som(d.Paid)}",
            $"{MoneyText.Som(d.Amount)} içinden · ödenen {MoneyText.Som(d.Paid)}", $"{MoneyText.Som(d.Amount)} dan · to'langan {MoneyText.Som(d.Paid)}"));
        of.HorizontalAlignment = HorizontalAlignment.Right;
        of.TextAlignment = TextAlignment.Right;
        right.Children.Add(of);
        Grid.SetColumn(right, 1);
        head.Children.Add(right);
        body.Children.Add(head);
        if (d.Installments.Count > 0)
            body.Children.Add(InstallmentsTable(d));
        else if (d.IsOpen && SupplierDebtUi.CanRecordDebts) // 2026-11-26: у долга без графика кнопки «Оплатить» нет — объясняем, почему (раньше владелец видел «только 100 %» или вообще ничего)
            body.Children.Add(Soft(T("У этого долга нет графика взносов, поэтому оплатить его отсюда нельзя — гасите его на сайте NurCRM.",
                "Бул карыздын төлөм графиги жок, ошондуктан аны бул жерден төлөөгө болбойт — NurCRM сайтында төлөңүз.",
                "This debt has no instalment schedule, so it cannot be paid from here — pay it on the NurCRM website.",
                "Bu borcun taksit planı yok, bu yüzden buradan ödenemez — NurCRM sitesinde ödeyin.",
                "Bu qarzning bo'laklar jadvali yo'q, shuning uchun uni bu yerdan to'lab bo'lmaydi — NurCRM saytida to'lang.")));
        return Card(body);
    }

    /// <summary>График взносов: № | срок | сумма | оплачено | остаток | статус (просроченный — красным).</summary>
    private Control InstallmentsTable(SupplierDeal d)
    {
        // Колонки по содержимому (числа — ровным столбцом справа), остаток ширины — у статуса.
        // 2026-10-22 (аудит 1.17.59, П-Ж): седьмая колонка — «Оплатить взнос» (владелец/админ).
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,Auto,*,Auto") };
        var r = 0;
        void Cell(string text, int col, bool header, bool right, string brush = "BrushText")
        {
            var t = new TextBlock
            {
                Text = text, FontSize = header ? 12 : 13, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(col == 0 ? 0 : col == 1 ? 16 : 28, header ? 0 : 4, 0, header ? 4 : 4),
            };
            if (!header)
                t.Classes.Add("num");
            Use(t, TextBlock.ForegroundProperty, header ? "BrushTextSoft" : brush);
            Grid.SetRow(t, r);
            Grid.SetColumn(t, col);
            grid.Children.Add(t);
        }
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Cell("№", 0, true, false);
        Cell(T("Срок", "Мөөнөт", "Due", "Vade", "Muddat"), 1, true, false);
        Cell(T("Сумма", "Суммасы", "Amount", "Tutar", "Summa"), 2, true, true);
        Cell(T("Оплачено", "Төлөндү", "Paid", "Ödenen", "To'langan"), 3, true, true);
        Cell(T("Остаток", "Калдык", "Left", "Kalan", "Qoldiq"), 4, true, true);
        Cell(T("Статус", "Абалы", "Status", "Durum", "Holati"), 5, true, false);
        foreach (var i in d.Installments.Take(60))
        {
            r++;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Cell(i.Number.ToString(CultureInfo.InvariantCulture), 0, false, false);
            Cell(i.DueDate is { } due ? due.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "—", 1, false, false);
            Cell(MoneyText.Som(i.Amount), 2, false, true);
            Cell(MoneyText.Som(i.PaidAmount), 3, false, true, "BrushTextSoft");
            Cell(MoneyText.Som(i.Remaining), 4, false, true, i.Remaining > 0.005 ? "BrushDanger" : "BrushTextSoft");
            var (status, brush) = i.Remaining <= 0.005
                ? (T("оплачен", "төлөндү", "paid", "ödendi", "to'langan"), "BrushTextSoft")
                : i.IsOverdue || i.OverdueAmount > 0.005
                    ? (T($"просрочен {i.OverdueDays} дн.", $"{i.OverdueDays} күн кечикти", $"{i.OverdueDays} days overdue", $"{i.OverdueDays} gün gecikti", $"{i.OverdueDays} kun kechikdi"), "BrushDanger")
                    : i.PaidAmount > 0.005
                        ? (T("оплачен частично", "жарым-жартылай төлөндү", "partly paid", "kısmen ödendi", "qisman to'langan"), "BrushText")
                        : (T("ожидается", "күтүлүүдө", "upcoming", "bekleniyor", "kutilmoqda"), "BrushText");
            Cell(status, 5, false, false, brush);
            if (i.Remaining > 0.005 && SupplierDebtUi.CanRecordDebts)
            {
                var pay = SmallOutline(T("Оплатить взнос", "Төлөмдү төлөө", "Pay instalment", "Taksiti öde", "Bo'lakni to'lash"));
                Avalonia.Automation.AutomationProperties.SetName(pay, T($"Оплатить взнос №{i.Number} на {MoneyText.Som(i.Remaining)}", $"№{i.Number} төлөмдү төлөө, {MoneyText.Som(i.Remaining)}",
                    $"Pay instalment {i.Number}: {MoneyText.Som(i.Remaining)}", $"{i.Number} no'lu taksiti öde: {MoneyText.Som(i.Remaining)}", $"{i.Number}-bo'lakni to'lash: {MoneyText.Som(i.Remaining)}"));
                pay.Height = 44; // 2026-10-23 (аудит, круг 8, М-8): минимальная высота кнопки на сенсорном экране
                pay.MinHeight = 44;
                pay.Margin = new Thickness(16, 0, 0, 0);
                pay.IsEnabled = !_paying;
                var captured = i;
                pay.Click += async (_, _) => await PayInstallmentAsync(d, captured, pay).ConfigureAwait(true);
                Grid.SetRow(pay, r);
                Grid.SetColumn(pay, 6);
                grid.Children.Add(pay);
            }
        }
        var box = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8), Child = grid };
        Use(box, Border.BackgroundProperty, "BrushPanelSoft");
        return box;
    }

    private Control SimpleDealCard(SupplierDeal d, string detail)
    {
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var who = new StackPanel { Spacing = 2 };
        var title = new ThemedText("NurFontBody") { Text = d.Title.Length > 0 ? d.Title : "—", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        Use(title, TextBlock.ForegroundProperty, "BrushText");
        who.Children.Add(title);
        who.Children.Add(Soft(string.Join(" · ", new[] { d.CreatedAt is { } c ? c.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "", detail }.Where(x => x.Length > 0))));
        head.Children.Add(who);
        if (d.IsPrepayment)
        {
            var sum = new TextBlock { Text = MoneyText.Som(d.Amount), FontSize = 15, FontWeight = FontWeight.Bold, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            sum.Classes.Add("num");
            Use(sum, TextBlock.ForegroundProperty, "BrushText");
            Grid.SetColumn(sum, 1);
            head.Children.Add(sum);
        }
        return Card(head, padding: new Thickness(16, 10));
    }

    // ── Закупки ──

    private void RenderPurchases()
    {
        if (_errors.ContainsKey("purchases") && _errors.ContainsKey("receipts"))
        {
            PartError("purchases");
            return;
        }
        var groups = Groups;
        if (groups.Count == 0)
        {
            _body.Children.Add(SectionCards.Empty(this, T("Закупок у этого поставщика пока нет. Приход оформляется в «Складе» → «Приёмка» с выбором поставщика или на сайте NurCRM («Закупки»).",
                "Бул жеткирүүчүдөн азырынча сатып алуу жок. Кириш «Кампада» → «Кабыл алуу» бөлүмүндө жеткирүүчүнү тандап же NurCRM сайтында («Сатып алуулар») таризделет.",
                "No purchases from this supplier yet. Receive goods in “Warehouse” → “Receiving” with the supplier selected, or on the NurCRM website (“Procurement”).",
                "Bu tedarikçiden henüz alım yok. Mal kabulü «Depo» → «Kabul» bölümünde tedarikçi seçilerek veya NurCRM sitesinde («Alımlar») yapılır.",
                "Bu yetkazib beruvchidan hali xaridlar yo'q. Kirim «Ombor» → «Qabul» bo'limida yetkazib beruvchini tanlab yoki NurCRM saytida («Xaridlar») rasmiylashtiriladi.")));
            return;
        }
        var total = _purchasesAvailable && _purchases.Count > 0 ? _purchasesTotal : groups.Sum(g => g.Total);
        var count = _purchasesAvailable && _purchases.Count > 0 ? groups.Count : groups.Count;
        var line = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
            Text = T($"Закупок {count} на сумму {MoneyText.Som(total)}", $"Сатып алуулар {count}, суммасы {MoneyText.Som(total)}", $"{count} purchases worth {MoneyText.Som(total)}",
                $"{count} alım, toplam {MoneyText.Som(total)}", $"{count} ta xarid, jami {MoneyText.Som(total)}") };
        Use(line, TextBlock.ForegroundProperty, "BrushText");
        _body.Children.Add(line);
        if (!_purchasesAvailable || _purchases.Count == 0)
            _body.Children.Add(Soft(T("Способ оплаты закупок сервер пока не отдаёт — показаны приходы без отметки «оплачено / в долг».",
                "Сатып алуунун төлөм ыкмасын сервер азырынча бербейт — кириштер «төлөндү / карызга» белгисиз көрсөтүлдү.",
                "The server doesn't return the payment method yet — deliveries are shown without “paid / on credit”.",
                "Sunucu ödeme yöntemini henüz vermiyor — girişler «ödendi / veresiye» işareti olmadan gösteriliyor.",
                "Server hozircha to'lov usulini bermayapti — kirimlar «to'langan / qarzga» belgisisiz ko'rsatilmoqda.")));
        var unrecorded = Unrecorded.Select(g => g.At).ToHashSet();
        foreach (var g in groups.Take(200))
            _body.Children.Add(PurchaseCard(g, unrecorded.Contains(g.At)));
    }

    private Control PurchaseCard(SupplierPurchaseGroup g, bool unrecorded)
    {
        var key = "p" + g.At.Ticks.ToString(CultureInfo.InvariantCulture);
        var receipt = ReceiptFor(g);
        var body = new StackPanel { Spacing = 6 };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var who = new StackPanel { Spacing = 3 };
        var titleRow = new WrapPanel();
        var title = new TextBlock { Text = g.At.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture), FontSize = 15, FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        Use(title, TextBlock.ForegroundProperty, "BrushText");
        titleRow.Children.Add(title);
        switch (g.PaymentType)
        {
            case "debt": titleRow.Children.Add(SectionCards.Pill(this, T("в долг", "карызга", "on credit", "veresiye", "qarzga"), "BrushDangerSoft", "BrushDangerOnSoft")); break;
            case "cash": titleRow.Children.Add(SectionCards.Pill(this, T("оплачено", "төлөндү", "paid", "ödendi", "to'langan"))); break;
            case "prepayment": titleRow.Children.Add(SectionCards.Pill(this, T("предоплата", "алдын ала төлөм", "prepayment", "ön ödeme", "oldindan to'lov"))); break;
            case "mixed": titleRow.Children.Add(SectionCards.Pill(this, T("разные способы оплаты", "ар кандай төлөм", "mixed payment", "karma ödeme", "turli to'lov"))); break;
        }
        who.Children.Add(titleRow);
        who.Children.Add(Soft(string.Join(" · ", new[]
        {
            T($"позиций: {g.Lines.Count}", $"позициялар: {g.Lines.Count}", $"items: {g.Lines.Count}", $"kalem: {g.Lines.Count}", $"pozitsiyalar: {g.Lines.Count}"),
            receipt?.CreatedBy is { Length: > 0 } by ? T($"принял {by}", $"кабыл алган {by}", $"received by {by}", $"kabul eden {by}", $"qabul qilgan {by}") : "",
            receipt is { ReturnedAmount: > 0.005 } ? T($"возвращено {MoneyText.Som(receipt.ReturnedAmount)}", $"кайтарылды {MoneyText.Som(receipt.ReturnedAmount)}", $"returned {MoneyText.Som(receipt.ReturnedAmount)}",
                $"iade {MoneyText.Som(receipt.ReturnedAmount)}", $"qaytarildi {MoneyText.Som(receipt.ReturnedAmount)}") : "",
        }.Where(x => x.Length > 0))));
        head.Children.Add(who);
        var sum = new TextBlock { Text = MoneyText.Som(g.Total), FontSize = 17, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 0, 0) };
        sum.Classes.Add("num");
        Use(sum, TextBlock.ForegroundProperty, "BrushText");
        Grid.SetColumn(sum, 1);
        head.Children.Add(sum);
        body.Children.Add(head);
        if (unrecorded)
            body.Children.Add(UnrecordedBox(g, T("Закупка в долг без записи долга — долг не виден в «Долгах» и на сайте NurCRM. Проверьте на сайте NurCRM.",
                "Карызга сатып алуу, карыз жазылган эмес — карыз «Карыздарда» жана NurCRM сайтында көрүнбөйт. NurCRM сайтынан текшериңиз.",
                "Purchase on credit without a debt record — the debt isn't shown in “Debts” or on the NurCRM website. Check it on the NurCRM website.",
                "Borç kaydı olmayan veresiye alım — borç «Borçlar»da ve NurCRM sitesinde görünmüyor. NurCRM sitesinden kontrol edin.",
                "Qarz yozuvisiz qarzga xarid — qarz «Qarzlar»da va NurCRM saytida ko'rinmaydi. NurCRM saytida tekshiring.")));
        var expanded = _expanded.Contains(key);
        var toggle = SmallOutline(expanded ? T("▴ Скрыть состав", "▴ Курамын жашыруу", "▴ Hide items", "▴ İçeriği gizle", "▴ Tarkibini yashirish")
            : T($"▾ Состав ({g.Lines.Count})", $"▾ Курамы ({g.Lines.Count})", $"▾ Items ({g.Lines.Count})", $"▾ İçerik ({g.Lines.Count})", $"▾ Tarkibi ({g.Lines.Count})"));
        toggle.HorizontalAlignment = HorizontalAlignment.Left;
        toggle.Click += (_, _) =>
        {
            if (!_expanded.Remove(key))
                _expanded.Add(key);
            Render();
        };
        body.Children.Add(toggle);
        if (expanded)
        {
            var rows = g.Lines.Select(l => (l.ProductName.Length > 0 ? l.ProductName : "—", $"{l.Quantity.ToString("0.###", Ru)} {l.Unit}".Trim(),
                l.Quantity > 0 ? MoneyText.Som(l.Amount / l.Quantity) : "—", MoneyText.Som(l.Amount))).ToList();
            body.Children.Add(SectionCards.LinesTable(this, rows, T("Товар", "Товар", "Product", "Ürün", "Mahsulot"), T("Кол-во", "Саны", "Qty", "Adet", "Soni"),
                T("Цена закупки", "Сатып алуу баасы", "Purchase price", "Alış fiyatı", "Xarid narxi"), T("Сумма", "Суммасы", "Amount", "Tutar", "Summa")));
        }
        return Card(body);
    }

    // ── Товары ──

    private void RenderProducts()
    {
        if (PartError("products"))
            return;
        if (_products.Count == 0)
        {
            _body.Children.Add(SectionCards.Empty(this, T("Товаров с этим поставщиком нет. Поставщика товару задают в карточке товара («Описание» → «Поставщик») или при приёмке.",
                "Бул жеткирүүчү менен товар жок. Товардын жеткирүүчүсү товардын карточкасында («Сүрөттөмө» → «Жеткирүүчү») же кабыл алууда коюлат.",
                "No products from this supplier. Set a product's supplier in the product card (“Description” → “Supplier”) or when receiving goods.",
                "Bu tedarikçiye ait ürün yok. Ürünün tedarikçisi ürün kartında («Açıklama» → «Tedarikçi») veya mal kabulünde belirlenir.",
                "Bu yetkazib beruvchining mahsulotlari yo'q. Mahsulot yetkazib beruvchisi mahsulot kartasida («Tavsif» → «Yetkazib beruvchi») yoki qabulda belgilanadi.")));
            return;
        }
        if (_products.Count > 8)
        {
            var search = UiKit.Search(this, T("Поиск товара: название или код…", "Товар издөө: аталышы же коду…", "Find a product: name or code…", "Ürün ara: ad veya kod…", "Mahsulot qidirish: nomi yoki kodi…"), 40);
            Avalonia.Automation.AutomationProperties.SetName(search, search.Watermark);
            search.Text = _productQuery;
            search.TextChanged += (_, _) =>
            {
                _productQuery = search.Text ?? "";
                if (_body.Children.Count > 2)
                    _body.Children[2] = ProductsTable();
            };
            _body.Children.Add(search);
        }
        var stock = _products.Sum(p => Math.Max(0, p.Quantity) * p.PurchasePrice);
        var line = new ThemedText("NurFontBody") { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
            Text = T($"Товаров: {_products.Count} · на складе по закупке на {MoneyText.Som(stock)}", $"Товарлар: {_products.Count} · кампада сатып алуу баасы менен {MoneyText.Som(stock)}",
                $"Products: {_products.Count} · in stock at purchase price {MoneyText.Som(stock)}", $"Ürün: {_products.Count} · alış fiyatıyla stokta {MoneyText.Som(stock)}",
                $"Mahsulotlar: {_products.Count} · omborda xarid narxida {MoneyText.Som(stock)}") };
        Use(line, TextBlock.ForegroundProperty, "BrushText");
        _body.Children.Add(line);
        _body.Children.Add(ProductsTable());
    }

    private Control ProductsTable()
    {
        var q = _productQuery.Trim();
        // 2026-10-21: скан доп. штрихкода, 12 ↔ 13 цифр или размера — тот же товар, что нашла бы касса (ProductCodeLookup;
        // склад не находит товар по скану).
        var exactId = q.Length >= 4 ? ProductCodeLookup.FindLocal(q)?.Product.Id : null;
        var shown = _products.Where(p => q.Length == 0 || SearchMatch.Matches(q, p.Name, p.Code, p.Article) // 2026-10-29: единый поиск
            || (exactId != null && string.Equals(p.Id, exactId, StringComparison.OrdinalIgnoreCase))).Take(300).ToList();
        if (shown.Count == 0)
            return Soft(T("По этому запросу товаров нет.", "Бул сурам боюнча товар жок.", "No products match.", "Eşleşen ürün yok.", "Mos mahsulot yo'q."));
        var rows = shown.Select(p => ((p.Code.Length > 0 ? p.Name + " · " + p.Code : p.Name),
            p.Quantity <= 0 ? T("нет", "жок", "none", "yok", "yo'q") : p.Quantity.ToString("0.###", Ru), MoneyText.Som(p.PurchasePrice), MoneyText.Som(p.Price))).ToList();
        // 2026-12-03 (задача «двойной щелчок по товару открывает правку»): та же карточка, что в «Склад → Товары», только с правом «Склад: редактирование».
        var canEdit = ReceivingCardEditor.CanEdit();
        return SectionCards.LinesTable(this, rows, T("Товар", "Товар", "Product", "Ürün", "Mahsulot"), T("Остаток", "Калдык", "In stock", "Stok", "Qoldiq"),
            T("Цена закупки", "Сатып алуу баасы", "Purchase price", "Alış fiyatı", "Xarid narxi"), T("Цена продажи", "Сатуу баасы", "Sale price", "Satış fiyatı", "Sotuv narxi"),
            activate: canEdit ? i => _ = EditProductAsync(shown[i]) : null,
            activateHint: canEdit ? T("Двойной щелчок — изменить товар", "Эки жолу басуу — товарды өзгөртүү", "Double-click to edit the product", "Ürünü düzenlemek için çift tıklayın", "Mahsulotni o'zgartirish uchun ikki marta bosing") : null);
    }

    private async Task EditProductAsync(SupplierProduct product)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || await ReceivingCardEditor.OpenAsync(owner, product.Id).ConfigureAwait(true) is not { } result)
            return;
        var i = _products.FindIndex(x => x.Id == product.Id);
        if (i < 0)
            return;
        _products[i] = _products[i] with { Name = result.After.Title, Price = result.After.PriceValue, PurchasePrice = result.After.PurchasePrice, Quantity = result.After.Quantity };
        Render();
    }

    // ── Возвраты ──

    private void RenderReturns()
    {
        if (PartError("returns"))
            return;
        if (_returns.Count == 0)
        {
            _body.Children.Add(SectionCards.Empty(this, T("Возвратов этому поставщику не было. Брак, излишек или просрочку оформляют в разделе «Возвраты поставщикам».",
                "Бул жеткирүүчүгө кайтаруу болгон эмес. Бузук, ашыкча же мөөнөтү өткөн товар «Жеткирүүчүлөргө кайтаруулар» бөлүмүндө таризделет.",
                "No returns to this supplier. Register defects, surplus or expired goods in “Returns to suppliers”.",
                "Bu tedarikçiye iade yok. Kusurlu, fazla veya süresi geçmiş ürün «Tedarikçiye iadeler» bölümünde kaydedilir.",
                "Bu yetkazib beruvchiga qaytarishlar bo'lmagan. Brak, ortiqcha yoki muddati o'tgan mahsulot «Yetkazib beruvchilarga qaytarishlar» bo'limida rasmiylashtiriladi.")));
            return;
        }
        var active = ActiveReturns; // 2026-11-11: итог — без аннулированных (они видны ниже с плашкой)
        var line = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
            Text = T($"Возвратов {active.Count} на сумму {MoneyText.Som(active.Sum(r => r.Total))}", $"Кайтаруулар {active.Count}, суммасы {MoneyText.Som(active.Sum(r => r.Total))}",
                $"{active.Count} returns worth {MoneyText.Som(active.Sum(r => r.Total))}", $"{active.Count} iade, toplam {MoneyText.Som(active.Sum(r => r.Total))}",
                $"{active.Count} ta qaytarish, jami {MoneyText.Som(active.Sum(r => r.Total))}") };
        Use(line, TextBlock.ForegroundProperty, "BrushText");
        _body.Children.Add(line);
        foreach (var r in _returns.Take(200))
            _body.Children.Add(ReturnCard(r));
    }

    private Control ReturnCard(SupplierReturnInfo r)
    {
        var key = "r" + r.Id;
        var body = new StackPanel { Spacing = 6 };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var who = new StackPanel { Spacing = 3 };
        var titleRow = new WrapPanel();
        var title = new TextBlock { Text = r.CreatedAt is { } at ? at.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : "—", FontSize = 15, FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        Use(title, TextBlock.ForegroundProperty, "BrushText");
        titleRow.Children.Add(title);
        titleRow.Children.Add(SectionCards.Pill(this, SupplierReturnsWindow.ReasonName(r.Reason)));
        if (ReturnEditFlows.VoidedPill(this, r.EditState) is { } voided) // 2026-11-10: аннулированный возврат
        {
            voided.Margin = new Thickness(8, 0, 0, 0);
            titleRow.Children.Add(voided);
        }
        who.Children.Add(titleRow);
        who.Children.Add(Soft(string.Join(" · ", new[] { SupplierReturnsWindow.CompensationName(r.Compensation), r.CreatedBy }.Where(x => x.Length > 0))));
        if (r.Comment.Length > 0)
        {
            var note = Soft("«" + r.Comment + "»");
            note.FontStyle = FontStyle.Italic;
            who.Children.Add(note);
        }
        head.Children.Add(who);
        var sum = new TextBlock { Text = MoneyText.Som(r.Total), FontSize = 17, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 0, 0) };
        sum.Classes.Add("num");
        Use(sum, TextBlock.ForegroundProperty, "BrushText");
        Grid.SetColumn(sum, 1);
        head.Children.Add(sum);
        body.Children.Add(head);
        if (r.Compensation == "debt_offset" && !ServerCapabilities.Has(ServerCapabilities.SupplierReturnDebtOffsetV2)) // 2026-11-26: с признаком сервера предупреждение устарело
            body.Children.Add(WarningBox(new[] { T("Сервер пока не уменьшает долг по такому возврату — сверьте остаток долга с поставщиком.",
                "Сервер азырынча мындай кайтаруу боюнча карызды азайтпайт — карыздын калдыгын жеткирүүчү менен салыштырыңыз.",
                "The server doesn't reduce the debt for such a return yet — check the balance with the supplier.",
                "Sunucu bu tür iadede borcu henüz düşürmüyor — bakiyeyi tedarikçiyle doğrulayın.",
                "Server hozircha bunday qaytarish bo'yicha qarzni kamaytirmayapti — qoldiqni yetkazib beruvchi bilan solishtiring.") }));
        if (r.Lines.Count > 0)
        {
            var expanded = _expanded.Contains(key);
            var toggle = SmallOutline(expanded ? T("▴ Скрыть товары", "▴ Товарларды жашыруу", "▴ Hide products", "▴ Ürünleri gizle", "▴ Mahsulotlarni yashirish")
                : T($"▾ Товары ({r.Lines.Count})", $"▾ Товарлар ({r.Lines.Count})", $"▾ Products ({r.Lines.Count})", $"▾ Ürünler ({r.Lines.Count})", $"▾ Mahsulotlar ({r.Lines.Count})"));
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            toggle.Click += (_, _) =>
            {
                if (!_expanded.Remove(key))
                    _expanded.Add(key);
                Render();
            };
            body.Children.Add(toggle);
            if (expanded)
                body.Children.Add(SectionCards.LinesTable(this, r.Lines.Select(l => (l.ProductName.Length > 0 ? l.ProductName : "—", $"{l.Qty.ToString("0.###", Ru)} {l.Unit}".Trim(),
                    MoneyText.Som(l.PurchasePrice), MoneyText.Som(l.Total))).ToList(), T("Товар", "Товар", "Product", "Ürün", "Mahsulot"), T("Кол-во", "Саны", "Qty", "Adet", "Soni"),
                    T("Цена закупки", "Сатып алуу баасы", "Purchase price", "Alış fiyatı", "Xarid narxi"), T("Сумма", "Суммасы", "Amount", "Tutar", "Summa")));
        }
        // 2026-11-05, жалоба владельца: накладная на возврат — печать, PDF, Word, Excel (реквизиты поставщика уже в карточке).
        body.Children.Add(SupplierReturnDocUi.Bar(this, () => r, _info));
        // 2026-11-10 (ТЗ «правка и аннулирование 24 ч»): «Редактировать / Удалить / История» — при признаке сервера и can_edit/can_void.
        body.Children.Add(ReturnEditFlows.SupplierBar(this, r, ReloadAsync));
        return Card(body);
    }

    // ── Оплаты ──

    private void RenderPayments()
    {
        if (PartError("debts"))
            return;
        var rows = _deals.Where(d => d.IsDebt).SelectMany(d => d.Payments.Where(p => p.Kind is "" or "pay").Select(p => (At: p.PaidDate ?? p.CreatedAt, Deal: d.Title,
                What: p.InstallmentNumber > 0 ? T($"взнос №{p.InstallmentNumber}", $"№{p.InstallmentNumber} бөлүк", $"instalment #{p.InstallmentNumber}", $"{p.InstallmentNumber}. taksit", $"{p.InstallmentNumber}-bo'lak") : "",
                Method: MethodName(p.Method), p.Amount)))
            .Concat(_deals.Where(d => d.IsPrepayment && d.Prepayment > 0.005).Select(d => (At: d.CreatedAt, Deal: d.Title,
                What: T("предоплата", "алдын ала төлөм", "prepayment", "ön ödeme", "oldindan to'lov"), Method: "—", Amount: d.Prepayment)))
            .OrderByDescending(x => x.At ?? DateTime.MinValue).ToList();
        if (rows.Count == 0)
        {
            _body.Children.Add(SectionCards.Empty(this, T("Оплат поставщику пока не было. Оплаты по долгам, сделанные на сайте NurCRM, появятся здесь — дата, сумма и способ.",
                "Жеткирүүчүгө азырынча төлөм болгон эмес. NurCRM сайтында жасалган карыз төлөмдөрү бул жерде көрүнөт — күнү, суммасы жана ыкмасы.",
                "No payments to the supplier yet. Debt payments made on the NurCRM website will appear here — date, amount and method.",
                "Tedarikçiye henüz ödeme yapılmadı. NurCRM sitesinde yapılan borç ödemeleri burada görünecek — tarih, tutar ve yöntem.",
                "Yetkazib beruvchiga hali to'lovlar qilinmagan. NurCRM saytida qilingan qarz to'lovlari shu yerda ko'rinadi — sana, summa va usul.")));
            return;
        }
        var line = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
            Text = T($"Оплачено поставщику {MoneyText.Som(rows.Sum(r => r.Amount))} · оплат: {rows.Count}", $"Жеткирүүчүгө төлөндү {MoneyText.Som(rows.Sum(r => r.Amount))} · төлөмдөр: {rows.Count}",
                $"Paid to the supplier {MoneyText.Som(rows.Sum(r => r.Amount))} · payments: {rows.Count}", $"Tedarikçiye ödenen {MoneyText.Som(rows.Sum(r => r.Amount))} · ödeme: {rows.Count}",
                $"Yetkazib beruvchiga to'langan {MoneyText.Som(rows.Sum(r => r.Amount))} · to'lovlar: {rows.Count}") };
        Use(line, TextBlock.ForegroundProperty, "BrushText");
        _body.Children.Add(line);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        var r = 0;
        void Cell(string text, int col, bool header, bool right, bool wrap = false, string brush = "BrushText")
        {
            var t = new TextBlock
            {
                Text = text, FontSize = header ? 12 : 13, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(col == 0 ? 0 : 16, header ? 0 : 5, 0, header ? 4 : 5),
            };
            if (!header && col != 1)
                t.Classes.Add("num");
            Use(t, TextBlock.ForegroundProperty, header ? "BrushTextSoft" : brush);
            Grid.SetRow(t, r);
            Grid.SetColumn(t, col);
            grid.Children.Add(t);
        }
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Cell(T("Дата", "Күнү", "Date", "Tarih", "Sana"), 0, true, false);
        Cell(T("Долг · взнос", "Карыз · бөлүк", "Debt · instalment", "Borç · taksit", "Qarz · bo'lak"), 1, true, false);
        Cell(T("Способ", "Ыкма", "Method", "Yöntem", "Usul"), 2, true, false);
        Cell(T("Сумма", "Суммасы", "Amount", "Tutar", "Summa"), 3, true, true);
        foreach (var p in rows.Take(500))
        {
            r++;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Cell(p.At is { } at ? at.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "—", 0, false, false);
            Cell(string.Join(" · ", new[] { p.Deal, p.What }.Where(x => x.Length > 0)), 1, false, false, wrap: true);
            Cell(p.Method, 2, false, false, brush: "BrushTextSoft");
            Cell(MoneyText.Som(p.Amount), 3, false, true);
        }
        var box = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(16, 10), Child = grid };
        Use(box, Border.BackgroundProperty, "BrushPanel");
        Use(box, Border.BorderBrushProperty, "BrushBorder");
        _body.Children.Add(box);
    }

    private static string MethodName(string method) => method switch
    {
        "cash" => T("наличные", "накталай", "cash", "nakit", "naqd"),
        "card" => T("карта", "карта", "card", "kart", "karta"),
        "transfer" or "bank" or "bank_transfer" => T("перевод", "которуу", "transfer", "havale", "o'tkazma"),
        "" => "—",
        _ => method,
    };

    // ------------------------------------------------------------------ «Изменить»

    private async Task EditAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;
        var dialog = new SupplierEditDialog(_svc, _info, _all);
        await dialog.ShowDialog(owner).ConfigureAwait(true);
        if (dialog.Saved is not { } saved)
            return;
        _info = saved;
        ShowHeader();
        _changed(saved);
        Render();
        PosLogger.Log($"Поставщики: реквизиты поставщика {saved.Id} изменены.", "INFO");
    }

    // ------------------------------------------------------------------ кусочки оформления

    private Border Card(Control child, Thickness? padding = null)
    {
        var card = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = padding ?? new Thickness(16, 12), Child = child };
        Use(card, Border.BackgroundProperty, "BrushPanel");
        Use(card, Border.BorderBrushProperty, "BrushBorder");
        return card;
    }

    /// <summary>Предупреждение (только показ): мягкая жёлтая плашка, текст цветом текста.</summary>
    private Border WarningBox(IEnumerable<string> lines)
    {
        var panel = new StackPanel { Spacing = 4 };
        foreach (var l in lines)
        {
            var t = new ThemedText("NurFontCaption") { Text = "⚠ " + l, TextWrapping = TextWrapping.Wrap };
            Use(t, TextBlock.ForegroundProperty, "BrushText");
            panel.Children.Add(t);
        }
        var box = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8), Child = panel };
        Use(box, Border.BackgroundProperty, "BrushWarningSoft");
        return box;
    }

    /// <summary>2026-10-24 (приёмка, ПР-11): «23 400,00 сом» → «23 400 сом» для кнопки подтверждения (целые суммы без копеек).</summary>
    private static string ButtonSom(string somText) => somText.Replace(",00", "");

    private Button SmallOutline(string text)
    {
        var b = new Button
        {
            Content = text, Padding = new Thickness(12, 0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        // 2026-12-25 (аудит владельца №17, п. 6): было Height = 34 и FontSize = 13 числами — для пальца мало; высота и шрифт — общие токены (44 / 13)
        b.Bind(Layoutable.MinHeightProperty, b.GetResourceObservable("NurHeightControl"));
        b.Bind(Avalonia.Controls.Primitives.TemplatedControl.FontSizeProperty, b.GetResourceObservable("NurFontSmall"));
        b.Classes.Add("sec-outline");
        if (Avalonia.Automation.AutomationProperties.GetName(b) is not { Length: > 0 })
            Avalonia.Automation.AutomationProperties.SetName(b, text.TrimStart('▾', '▴', '←', ' '));
        return b;
    }

    /// <summary>2026-10-22, владелец: «что за receipt:…?» — в примечании долга лежит служебная метка прихода
    /// (receipt:&lt;id&gt; / receipt-key:…, по ней касса не создаёт второй долг на тот же приход). Человеку её не показываем:
    /// остаётся «приход 22.10.2026 11:31, срок 60 дн.», а «NurMarket» — как «из кассы».</summary>
    private static string NoteForPeople(string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
            return "";
        var parts = note.Split('·', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(p => System.Text.RegularExpressions.Regex.Replace(p, @"\breceipt(-key)?:\S+", "").Trim(' ', ',', ';'))
            .Where(p => p.Length > 0)
            .Select(p => string.Equals(p, "NurCRM", StringComparison.OrdinalIgnoreCase) || string.Equals(p, "NurMarket", StringComparison.OrdinalIgnoreCase) // 2026-10-29: старые записи с «NurMarket» тоже показываем как «из кассы»
                ? T("из кассы", "кассадан", "from the till", "kasadan", "kassadan") : p);
        return string.Join(" · ", parts);
    }

    private TextBlock Soft(string text)
    {
        var t = new ThemedText("NurFontCaption") { Text = text, TextWrapping = TextWrapping.Wrap };
        Use(t, TextBlock.ForegroundProperty, "BrushTextSoft");
        return t;
    }

    private TextBlock Caption(string text)
    {
        var t = new ThemedText("NurFontBody") { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 4, 0, 0) };
        Use(t, TextBlock.ForegroundProperty, "BrushText");
        return t;
    }

    private static Run Red(string text, bool red, Control owner)
    {
        var run = new Run(text) { FontWeight = FontWeight.Bold };
        if (red)
            run.Bind(TextElement.ForegroundProperty, owner.GetResourceObservable("BrushDanger")); // 2026-11-07 (память, В11): подписка на ресурс — у TextBlock-владельца, не у карточки
        return run;
    }

    private void Use(AvaloniaObject target, AvaloniaProperty property, string key) =>
        target.Bind(property, (target is Control own ? own : this).GetResourceObservable(key));
}
