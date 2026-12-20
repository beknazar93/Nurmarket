using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-06 (ТЗ «склад лучше UMAG», волна 3): «＋ Быстрая приёмка» — приход одной суммой, без товаров. Поставщик, сумма, дата, номер накладной поставщика (необязательно),
/// способ оплаты (наличные — из ящика смены или кассы компании / предоплата / в долг), срок долга, комментарий. Enter — «Принять», Esc — отмена. Остатки не меняются; документ — в журнале
/// закупок этого ПК (строка «одной суммой, без товаров» в истории), деньги и долг — теми же путями, что у приёмки с товарами (QuickReceiptService). После попытки поля заблокированы:
/// «Повторить» проведёт тот же документ (Id — ключ повтора), второй долг и второй расход не создаются.</summary>
public sealed class QuickReceiptDialog : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private readonly PurchasesSupplierPicker _supplier;
    private readonly TextBox _total;
    private readonly CalendarDatePicker _date;
    private readonly TextBox _docNumber;
    private readonly TextBox _comment;
    private readonly TextBox _paid;
    private readonly TextBox _days;
    private readonly StackPanel _kinds = new() { Spacing = 6 };
    private readonly StackPanel _partialPanel = new() { Spacing = 6 };
    private readonly StackPanel _termPanel = new() { Spacing = 6 };
    private readonly StackPanel _termSegs = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _due = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _drawer = new() { MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _cashHint = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _cashbox = new() { HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44 };
    private readonly StackPanel _cashboxPanel = new() { Spacing = 4, IsVisible = false };
    private readonly TextBlock _summary = new ThemedText("NurFontBody") { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _error = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly StackPanel _results = new() { Spacing = 4, IsVisible = false };
    // 2026-12-06 (ревью денег, пп. 7–8): галочка «Подтверждаю» — повторный ввод той же накладной и очень большая сумма; Enter без галочки не проводит.
    private readonly CheckBox _confirm = new() { MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly TextBlock _confirmText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13.5 };
    private readonly Button _cancel;
    private readonly Button _ok;
    private readonly Views.Dialogs.ModalShell _shell;
    private readonly List<Control> _inputs = new();
    private List<SalaryPayoutService.PayoutCashbox> _cashboxes = new();
    private PurchasePayKind _kind = PurchasePayKind.Cash;
    private int _termDays = 30;
    private bool _busy;
    private bool _done;

    /// <summary>Только для проверок: вместо настоящего проведения (сервер, ящик смены, касса компании).</summary>
    public static Func<QuickReceiptDoc, Task<QuickReceiptOutcome>>? PostOverrideForTests { get; set; }

    /// <summary>Документ, как он записан (после первой попытки); null — ещё не проводился.</summary>
    public QuickReceiptDoc? Doc { get; private set; }

    /// <summary>Все деньги и долг документа проведены (повторять нечего).</summary>
    public bool Posted => _done;

    public string ErrorText => _error.IsVisible ? _error.Text ?? "" : "";
    public string SummaryText => _summary.Text ?? "";
    public QuickReceiptError PlanErrorForTests => CurrentPlan().Error;

    public QuickReceiptDialog()
    {
        Title = T("Быстрая приёмка", "Тез кабыл алуу", "Quick receiving", "Hızlı mal kabul", "Tezkor qabul");
        SectionCards.AsModal(this, 640);
        var panel = new StackPanel { Spacing = 8 };

        panel.Children.Add(Label(T("Поставщик", "Жеткирүүчү", "Supplier", "Tedarikçi", "Yetkazib beruvchi")));
        _supplier = new PurchasesSupplierPicker(new SupplierApiService(App.GetRequiredService<NurMarketApiClient>())) { ShowAdd = true };
        _supplier.Changed += _ => Edited();
        panel.Children.Add(_supplier);

        // Сумма и дата — в один ряд: сумма шире (две колонки с зазором 12, поля не налезают).
        _total = Field(T("Сумма прихода", "Кириштин суммасы", "Delivery amount", "Giriş tutarı", "Kirim summasi"), right: true);
        _total.TextChanged += (_, _) => Edited();
        _date = new CalendarDatePicker { SelectedDate = DateTime.Today, DisplayDateEnd = DateTime.Today, HorizontalAlignment = HorizontalAlignment.Stretch, Height = 44, SelectedDateFormat = CalendarDatePickerFormat.Short };
        Avalonia.Automation.AutomationProperties.SetName(_date, T("Дата прихода", "Кириш күнү", "Delivery date", "Giriş tarihi", "Kirim sanasi"));
        _date.SelectedDateChanged += (_, _) =>
        {
            BuildTerm();
            Update();
        };
        var amountRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*") };
        var amountBox = new StackPanel { Spacing = 4, Children = { Label(T("Сумма, сом", "Сумма, сом", "Amount, som", "Tutar, som", "Summa, so'm")), _total } };
        var dateBox = new StackPanel { Spacing = 4, Children = { Label(T("Дата прихода", "Кириш күнү", "Delivery date", "Giriş tarihi", "Kirim sanasi")), _date } };
        Grid.SetColumn(dateBox, 2);
        amountRow.Children.Add(amountBox);
        amountRow.Children.Add(dateBox);
        panel.Children.Add(amountRow);

        _docNumber = Field(T("№ накладной поставщика (необязательно)", "Жеткирүүчүнүн накладной № (милдеттүү эмес)", "Supplier invoice № (optional)", "Tedarikçi fatura № (isteğe bağlı)", "Yetkazib beruvchi nakladnoy № (ixtiyoriy)"));
        _docNumber.MaxLength = 60;
        panel.Children.Add(Label(T("№ накладной поставщика", "Жеткирүүчүнүн накладной №", "Supplier invoice №", "Tedarikçi fatura №", "Yetkazib beruvchi nakladnoy №")));
        panel.Children.Add(_docNumber);

        panel.Children.Add(Label(T("Тип оплаты", "Төлөм түрү", "Payment type", "Ödeme türü", "To'lov turi")));
        panel.Children.Add(_kinds);

        // Ящик смены — только касса с открытой сменой (как галочка «Подтверждения оплаты»).
        _drawer.Content = new TextBlock
        {
            Text = T($"Заплатил из кассы (ящика) смены — «{PosApp.PosCashboxDisplayName ?? T("касса", "касса", "till", "kasa", "kassa")}»",
                $"Сменанын кассасынан төлөдүм — «{PosApp.PosCashboxDisplayName ?? "касса"}»",
                $"Paid from the shift drawer — “{PosApp.PosCashboxDisplayName ?? "till"}”",
                $"Vardiya kasasından ödedim — «{PosApp.PosCashboxDisplayName ?? "kasa"}»",
                $"Smena kassasidan to'ladim — «{PosApp.PosCashboxDisplayName ?? "kassa"}»"),
            TextWrapping = TextWrapping.Wrap, FontSize = 13.5,
        };
        Avalonia.Automation.AutomationProperties.SetName(_drawer, T("Заплатил из ящика смены", "Сменанын кассасынан төлөдүм", "Paid from the shift drawer", "Vardiya kasasından ödedim", "Smena kassasidan to'ladim"));
        _drawer.IsCheckedChanged += (_, _) => Edited();
        panel.Children.Add(_drawer);
        Use(_cashHint, TextBlock.ForegroundProperty, "BrushTextSoft");
        panel.Children.Add(_cashHint);

        _paid = Field(T("Сумма предоплаты", "Алдын ала төлөм суммасы", "Prepayment amount", "Ön ödeme tutarı", "Oldindan to'lov summasi"), right: true);
        _paid.TextChanged += (_, _) => Edited();
        _partialPanel.Children.Add(Label(T("Сколько заплатили сейчас", "Азыр канча төлөндү", "Paid now", "Şimdi ödenen", "Hozir to'langan")));
        _partialPanel.Children.Add(_paid);
        panel.Children.Add(_partialPanel);
        _cashboxPanel.Children.Add(Label(T("Из какой кассы компании", "Компаниянын кайсы кассасынан", "From which company till", "Şirketin hangi kasasından", "Kompaniyaning qaysi kassasidan")));
        _cashboxPanel.Children.Add(_cashbox);
        Avalonia.Automation.AutomationProperties.SetName(_cashbox, T("Касса компании", "Компаниянын кассасы", "Company till", "Şirket kasası", "Kompaniya kassasi"));
        _cashbox.SelectionChanged += (_, _) => Edited();
        panel.Children.Add(_cashboxPanel);

        _days = Field(T("дней", "күн", "days", "gün", "kun"), right: true);
        _days.Width = 90;
        _days.MaxLength = 4;
        _days.Text = _termDays.ToString(CultureInfo.InvariantCulture);
        _days.TextChanged += (_, _) =>
        {
            if (int.TryParse((_days.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) && d is >= 1 and <= 3650)
                _termDays = d;
            BuildTerm();
            Edited();
        };
        _termPanel.Children.Add(Label(T("Срок оплаты долга", "Карызды төлөө мөөнөтү", "Debt due in", "Borç vadesi", "Qarz to'lov muddati")));
        var termRow = new WrapPanel { Orientation = Orientation.Horizontal };
        var segBox = UiKit.Segment(_termSegs);
        segBox.Margin = new Thickness(0, 0, 10, 6);
        termRow.Children.Add(segBox);
        _days.Margin = new Thickness(0, 0, 8, 6);
        termRow.Children.Add(_days);
        _due.Margin = new Thickness(0, 0, 0, 6);
        Use(_due, TextBlock.ForegroundProperty, "BrushTextSoft");
        termRow.Children.Add(_due);
        _termPanel.Children.Add(termRow);
        panel.Children.Add(_termPanel);

        _comment = Field(T("Комментарий (необязательно)", "Комментарий (милдеттүү эмес)", "Comment (optional)", "Yorum (isteğe bağlı)", "Izoh (ixtiyoriy)"));
        _comment.MaxLength = 300;
        panel.Children.Add(Label(T("Комментарий", "Комментарий", "Comment", "Yorum", "Izoh")));
        panel.Children.Add(_comment);

        _confirm.Content = _confirmText;
        Avalonia.Automation.AutomationProperties.SetName(_confirm, T("Подтверждаю", "Ырастайм", "I confirm", "Onaylıyorum", "Tasdiqlayman"));
        panel.Children.Add(_confirm);
        panel.Children.Add(_results);
        var errorBox = SectionCards.ErrorBox(this, _error);
        errorBox.Margin = new Thickness(0, 4, 0, 0);
        panel.Children.Add(errorBox);

        _cancel = SectionCards.Cancel(T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"));
        _cancel.Click += (_, _) => { if (!_busy) Close(); };
        _ok = SectionCards.Primary(T("Принять", "Кабыл алуу", "Accept", "Kabul et", "Qabul qilish"), isDefault: true);
        _ok.Click += async (_, _) => await SubmitAsync().ConfigureAwait(true);
        Use(_summary, TextBlock.ForegroundProperty, "BrushText");

        _inputs.AddRange(new Control[] { _supplier, _total, _date, _docNumber, _paid, _days, _drawer, _cashbox, _comment, _confirm });
        Content = _shell = SectionCards.Shell(Title, T("Приход одной суммой, без товаров: остаток на складе не меняется. Деньги и долг запишутся как у обычной приёмки; приход виден на всех кассах и на сайте. Без связи с сервером документ останется только на этом компьютере.",
                "Бир сумма менен кирүү, товарсыз: кампадагы калдык өзгөрбөйт. Акча жана карыз кадимки кабыл алуудагыдай жазылат; кирүү бардык кассаларда жана сайтта көрүнөт. Сервер менен байланышсыз документ ушул компьютерде гана калат.",
                "A delivery as one amount, without goods: the stock does not change. Money and debt are recorded as in a normal receiving; the delivery is visible on all tills and on the website. Without a server connection the document stays on this computer only.",
                "Tek tutarlık giriş, ürünsüz: stok değişmez. Para ve borç normal mal kabul gibi kaydedilir; giriş tüm kasalarda ve sitede görünür. Sunucu bağlantısı yoksa belge yalnızca bu bilgisayarda kalır.",
                "Bitta summadagi kirim, mahsulotsiz: ombordagi qoldiq o'zgarmaydi. Pul va qarz oddiy qabuldagidek yoziladi; kirim barcha kassalarda va saytda ko'rinadi. Server bilan aloqasiz hujjat faqat shu kompyuterda qoladi."),
            panel, SectionCards.Buttons(_cancel, _ok), _summary);
        BuildKinds();
        BuildTerm();
        Update();
        Closing += (_, e) =>
        {
            // Пока идёт проведение, окно не закрывается — иначе не узнать, записаны ли деньги.
            if (_busy)
                e.Cancel = true;
        };
    }

    /// <summary>Открыть окно (поставщики и кассы компании грузятся после показа). Вернёт документ, если он проведён (или записан с замечанием), иначе null.</summary>
    public static async Task<QuickReceiptDoc?> OpenAsync(Window owner)
    {
        // 2026-12-06 (ревью денег, п. 6): права как у обычной приёмки — без них окно не открывается.
        if (QuickReceiptAccess.OpenRefusal() is { } denied)
        {
            await Views.Dialogs.PosAlertDialog.ShowAsync(owner, T("Быстрая приёмка", "Тез кабыл алуу", "Quick receiving", "Hızlı mal kabul", "Tezkor qabul"), denied, Views.Dialogs.PosAlertKind.Warning).ConfigureAwait(true);
            return null;
        }
        if (!NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(owner, NurMarketKassa.Services.FuncRights.QuickReceipt))
            return null;
        var dialog = new QuickReceiptDialog();
        dialog.Opened += async (_, _) =>
        {
            await Task.WhenAll(dialog._supplier.LoadAsync(), dialog.LoadCashboxesAsync()).ConfigureAwait(true);
            dialog._total.Focus();
        };
        await dialog.ShowDialog(owner).ConfigureAwait(true);
        return dialog.Doc;
    }

    // ------------------------------------------------------------------ поля

    private TextBox Field(string watermark, bool right = false)
    {
        var t = new TextBox { Watermark = watermark, Height = 44, MinHeight = 44, FontSize = 15, Padding = new Thickness(12, 0), CornerRadius = new CornerRadius(10), VerticalContentAlignment = VerticalAlignment.Center };
        if (right)
        {
            t.HorizontalContentAlignment = HorizontalAlignment.Right;
            t.Classes.Add("num");
        }
        Avalonia.Automation.AutomationProperties.SetName(t, watermark);
        return t;
    }

    private TextBlock Label(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
        Use(t, TextBlock.ForegroundProperty, "BrushTextSoft");
        return t;
    }

    private void BuildKinds()
    {
        _kinds.Children.Clear();
        foreach (var (kind, text) in new[]
                 {
                     (PurchasePayKind.Cash, T("Наличные — полная оплата", "Накталай — толук төлөм", "Cash — paid in full", "Nakit — tam ödeme", "Naqd — to'liq to'lov")),
                     (PurchasePayKind.Partial, T("Предоплата — часть сейчас, остальное в долг", "Алдын ала төлөм — бир бөлүгү азыр, калганы карызга", "Prepayment — part now, the rest on credit", "Ön ödeme — bir kısmı şimdi, kalanı veresiye", "Oldindan to'lov — bir qismi hozir, qolgani qarzga")),
                     (PurchasePayKind.Debt, T("В долг поставщику", "Жеткирүүчүгө карызга", "On credit from the supplier", "Tedarikçiye veresiye", "Yetkazib beruvchiga qarzga")),
                 })
        {
            var chip = UiKit.Chip(this, text, kind == _kind);
            chip.MinHeight = 44;
            chip.HorizontalAlignment = HorizontalAlignment.Stretch;
            chip.HorizontalContentAlignment = HorizontalAlignment.Left;
            chip.CornerRadius = new CornerRadius(10);
            chip.IsEnabled = !_busy && Doc is null;
            Avalonia.Automation.AutomationProperties.SetName(chip, text);
            chip.Click += (_, _) =>
            {
                _kind = kind;
                BuildKinds();
                Edited();
            };
            _kinds.Children.Add(chip);
        }
    }

    private void BuildTerm()
    {
        _termSegs.Children.Clear();
        foreach (var d in new[] { 7, 14, 30, 60 })
        {
            var seg = UiKit.Seg(T($"{d} дн.", $"{d} күн", $"{d} d", $"{d} gün", $"{d} kun"), d == _termDays);
            seg.MinHeight = 44;
            seg.IsEnabled = Doc is null;
            seg.Click += (_, _) =>
            {
                _termDays = d;
                _days.Text = d.ToString(CultureInfo.InvariantCulture);
            };
            _termSegs.Children.Add(seg);
        }
        var due = (_date.SelectedDate ?? DateTime.Today).Date.AddDays(_termDays);
        _due.Text = T($"оплатить до {due:dd.MM.yyyy}", $"{due:dd.MM.yyyy} чейин төлөө", $"pay by {due:dd.MM.yyyy}", $"son ödeme {due:dd.MM.yyyy}", $"{due:dd.MM.yyyy} gacha to'lash");
    }

    private bool FromDrawer => _drawer.IsVisible && _drawer.IsChecked == true;

    private string PayKindName => _kind switch
    {
        PurchasePayKind.Debt => "debt",
        PurchasePayKind.Partial => "partial",
        _ => FromDrawer ? "drawer" : "cash",
    };

    private QuickReceiptPlan CurrentPlan() => QuickReceiptPlan.Build(PayKindName, QuickReceiptPlan.ParseAmount(_total.Text) ?? 0, QuickReceiptPlan.ParseAmount(_paid.Text) ?? 0, _termDays,
        _date.SelectedDate ?? DateTime.Today, DateTime.Today, _supplier.Selected is not null);

    private void Update()
    {
        var cash = _kind == PurchasePayKind.Cash;
        var partial = _kind == PurchasePayKind.Partial;
        _partialPanel.IsVisible = partial;
        _termPanel.IsVisible = _kind is PurchasePayKind.Partial or PurchasePayKind.Debt;
        _drawer.IsVisible = PurchasePaymentService.DrawerAvailable && (cash || partial);
        // 2026-12-06 (ревью денег, п. 6): расход из кассы компании — только владельцу и администратору; кассиру остаются ящик смены и долг.
        _cashboxPanel.IsVisible = (cash || partial) && !FromDrawer && _cashboxes.Count > 0 && QuickReceiptAccess.IsOwnerOrAdmin;
        _cashHint.Text = _kind switch
        {
            PurchasePayKind.Debt => T("Деньги сейчас не списываются. Долг поставщику запишется в NurCRM (как на сайте) — он виден в «Поставщиках», оплатить можно там же.",
                "Акча азыр чыкпайт. Жеткирүүчүгө карыз NurCRM'ге жазылат (сайттагыдай) — «Жеткирүүчүлөрдө» көрүнөт, ошол жерден төлөсө болот.",
                "No money is taken now. The debt to the supplier is recorded in NurCRM (as on the website) — it shows in “Suppliers” and can be paid there.",
                "Şimdi para düşülmez. Tedarikçi borcu NurCRM'e kaydedilir (sitedeki gibi) — «Tedarikçiler»de görünür, oradan ödenebilir.",
                "Hozir pul chiqarilmaydi. Yetkazib beruvchiga qarz NurCRM'ga yoziladi (saytdagidek) — «Yetkazib beruvchilar»da ko'rinadi."),
            _ when FromDrawer => T("Оплата — изъятием из ящика смены: войдёт в отчёт смены.", "Төлөм — сменанын кассасынан алуу менен: смена отчётуна кирет.",
                "Paid as a cash-out from the shift drawer: it goes into the shift report.", "Ödeme vardiya kasasından çıkış olarak yazılır: vardiya raporuna girer.",
                "To'lov — smena kassasidan chiqim: smena hisobotiga kiradi."),
            _ when !QuickReceiptAccess.IsOwnerOrAdmin => QuickReceiptAccess.CompanyCashRefusal("", 0, null) ?? "",
            _ => T("Оплата — расходом из выбранной кассы компании (запишется в «Деньги» NurCRM).", "Төлөм — тандалган компания кассасынан чыгым («Акча» бөлүмүнө жазылат).",
                "Paid as an expense from the chosen company till (recorded in NurCRM “Money”).", "Ödeme seçilen şirket kasasından gider olarak yazılır (NurCRM «Para» bölümüne).",
                "To'lov — tanlangan kompaniya kassasidan xarajat (NurCRM «Pul» bo'limiga yoziladi)."),
        };
        var plan = CurrentPlan();
        var total = QuickReceiptPlan.ParseAmount(_total.Text) ?? 0;
        if (total > 0 && (plan.Ok || plan.Error is QuickReceiptError.NoSupplier or QuickReceiptError.FutureDate))
        {
            var paid = plan.Ok ? plan.Paid : (_kind == PurchasePayKind.Debt ? 0 : total);
            var debt = plan.Ok ? plan.Debt : (_kind == PurchasePayKind.Debt ? total : 0);
            _summary.Text = _kind == PurchasePayKind.Debt
                ? T($"Долг поставщику: {MoneyText.Som(total)}", $"Жеткирүүчүгө карыз: {MoneyText.Som(total)}", $"Debt to supplier: {MoneyText.Som(total)}", $"Tedarikçi borcu: {MoneyText.Som(total)}", $"Qarz: {MoneyText.Som(total)}")
                : T($"К списанию из кассы: {MoneyText.Som(paid)}", $"Кассадан чыгат: {MoneyText.Som(paid)}", $"Taken from the till: {MoneyText.Som(paid)}", $"Kasadan düşülecek: {MoneyText.Som(paid)}", $"Kassadan chiqadi: {MoneyText.Som(paid)}")
                  + (debt > 0.004 ? T($" · остаток в долг: {MoneyText.Som(debt)}", $" · калганы карызга: {MoneyText.Som(debt)}", $" · rest on credit: {MoneyText.Som(debt)}", $" · kalan veresiye: {MoneyText.Som(debt)}", $" · qolgani qarzga: {MoneyText.Som(debt)}") : "");
        }
        else
            _summary.Text = "";
    }

    /// <summary>Человек поменял поле — прежняя ошибка проверки больше не про него (программные пересчёты ошибку не гасят).</summary>
    private void Edited()
    {
        if (!_busy && Doc is null)
        {
            _error.IsVisible = false;
            // Поле изменилось — прежнее подтверждение относилось к другим данным.
            _confirm.IsChecked = false;
            _confirm.IsVisible = false;
        }
        Update();
    }

    private async Task LoadCashboxesAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            _cashboxes = await SalaryPayoutService.LoadCashboxesAsync(cts.Token).ConfigureAwait(true);
            SetCashboxes(_cashboxes);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Быстрая приёмка: кассы компании не получены ({ex.Message}).", "WARNING");
            Update();
        }
    }

    /// <summary>Только для проверок: кассы компании без запроса к серверу (id, название).</summary>
    public void SetCashboxesForTests(IEnumerable<(string Id, string Name)> boxes) => SetCashboxes(boxes.Select(b => new SalaryPayoutService.PayoutCashbox(b.Id, b.Name, "", null)).ToList());

    /// <summary>Только для проверок: кассы компании с остатком (null — остаток не известен).</summary>
    public void SetCashboxesForTests(IEnumerable<(string Id, string Name, double? Balance)> boxes) =>
        SetCashboxes(boxes.Select(b => new SalaryPayoutService.PayoutCashbox(b.Id, b.Name, "", null, b.Balance)).ToList());

    public bool ConfirmVisibleForTests => _confirm.IsVisible;
    public string ConfirmTextForTests => _confirmText.Text ?? "";
    public void SetConfirmedForTests(bool on) => _confirm.IsChecked = on;

    private void SetCashboxes(List<SalaryPayoutService.PayoutCashbox> boxes)
    {
        _cashboxes = boxes;
        _cashbox.ItemsSource = _cashboxes.Select(c => c.Name).ToList();
        _cashbox.SelectedIndex = _cashboxes.Count == 0 ? -1 : Math.Max(0, SalaryPayoutService.DefaultCashboxIndex(_cashboxes));
        Update();
    }

    /// <summary>Только для проверок: поставщики без запроса к серверу, выбор поставщика и способа оплаты, ввод полей.</summary>
    public void SetSuppliersForTests(IEnumerable<SupplierInfo> suppliers, SupplierInfo? pick = null)
    {
        _supplier.SetSuppliers(suppliers);
        if (pick is not null)
            _supplier.Select(pick);
    }

    /// <summary>Только для проверок: впечатать поля (сумма, предоплата, номер накладной, комментарий) без клавиатуры.</summary>
    public void FillForTests(string total, string paid = "", string docNumber = "", string comment = "")
    {
        _total.Text = total;
        _paid.Text = paid;
        _docNumber.Text = docNumber;
        _comment.Text = comment;
    }

    public void ChooseKindForTests(PurchasePayKind kind)
    {
        _kind = kind;
        BuildKinds();
        Update();
    }

    // ------------------------------------------------------------------ проведение

    private static string AmountMessage(AmountProblem problem, string text, string what)
    {
        var shown = text.Trim();
        return problem switch
        {
            AmountProblem.Ambiguous => T($"{what}: неясная сумма «{shown}» — тысяча это или одна целая? Напишите без разделителя тысяч (1000) или с копейками двумя цифрами (1,00).",
                $"{what}: «{shown}» суммасы түшүнүксүз — миңби же бирби? Миңдиктерди бөлгүчсүз (1000) же тыйынды эки сан менен (1,00) жазыңыз.",
                $"{what}: unclear amount “{shown}” — is it a thousand or one? Write it without a thousands separator (1000) or with two decimals (1,00).",
                $"{what}: «{shown}» tutarı belirsiz — bin mi, bir mi? Binlik ayırıcısız (1000) veya iki kuruşlu (1,00) yazın.",
                $"{what}: «{shown}» summasi noaniq — mingmi yoki birmi? Minglik ajratgichsiz (1000) yoki ikki xonali tiyin bilan (1,00) yozing."),
            AmountProblem.TooManyDecimals => T($"{what}: копеек не больше двух знаков.", $"{what}: тыйын эки белгиден ашпасын.", $"{what}: no more than two decimal places.",
                $"{what}: en fazla iki kuruş hanesi.", $"{what}: tiyin ikki xonadan oshmasin."),
            AmountProblem.TooBig => T($"{what}: слишком большая сумма.", $"{what}: сумма өтө чоң.", $"{what}: the amount is too large.", $"{what}: tutar çok büyük.", $"{what}: summa juda katta."),
            _ => T($"{what}: только цифры (копейки — через запятую или точку). Буквы и «e» не подходят.", $"{what}: цифралар гана (тыйын — үтүр же чекит менен). Тамгалар жана «e» жарабайт.",
                $"{what}: digits only (decimals after a comma or dot). Letters and “e” are not accepted.", $"{what}: yalnızca rakam (kuruş virgül veya nokta ile). Harf ve «e» olmaz.",
                $"{what}: faqat raqamlar (tiyin vergul yoki nuqta bilan). Harf va «e» to'g'ri kelmaydi."),
        };
    }

    private string? Validate(out QuickReceiptPlan plan)
    {
        var totalParsed = QuickReceiptPlan.TryParse(_total.Text);
        if (totalParsed.Problem is not (AmountProblem.None or AmountProblem.Empty))
        {
            plan = new QuickReceiptPlan(QuickReceiptError.TotalNotPositive, 0, 0);
            return AmountMessage(totalParsed.Problem, _total.Text ?? "", T("Сумма прихода", "Кириштин суммасы", "Delivery amount", "Giriş tutarı", "Kirim summasi"));
        }
        if (_kind == PurchasePayKind.Partial && QuickReceiptPlan.TryParse(_paid.Text) is { Problem: not (AmountProblem.None or AmountProblem.Empty) } paidParsed)
        {
            plan = new QuickReceiptPlan(QuickReceiptError.PaidNotPositive, 0, 0);
            return AmountMessage(paidParsed.Problem, _paid.Text ?? "", T("Предоплата", "Алдын ала төлөм", "Prepayment", "Ön ödeme", "Oldindan to'lov"));
        }
        plan = CurrentPlan();
        switch (plan.Error)
        {
            case QuickReceiptError.NoSupplier:
                return T("Выберите поставщика.", "Жеткирүүчүнү тандаңыз.", "Choose a supplier.", "Tedarikçi seçin.", "Yetkazib beruvchini tanlang.");
            case QuickReceiptError.TotalNotPositive:
                return T("Укажите сумму прихода — больше нуля.", "Кириштин суммасын жазыңыз — нөлдөн чоң.", "Enter the delivery amount — above zero.", "Giriş tutarını girin — sıfırdan büyük.", "Kirim summasini kiriting — noldan katta.");
            case QuickReceiptError.FutureDate:
                return T("Дата прихода не может быть в будущем.", "Кириш күнү келечекте болушу мүмкүн эмес.", "The delivery date can't be in the future.", "Giriş tarihi gelecekte olamaz.", "Kirim sanasi kelajakda bo'lishi mumkin emas.");
            case QuickReceiptError.PaidNotPositive:
                return T("Укажите сумму предоплаты.", "Алдын ала төлөм суммасын жазыңыз.", "Enter the prepayment amount.", "Ön ödeme tutarını girin.", "Oldindan to'lov summasini kiriting.");
            case QuickReceiptError.PaidNotBelowTotal:
                return T("Предоплата не может быть больше или равна сумме прихода — выберите «Наличные — полная оплата».",
                    "Алдын ала төлөм кириштин суммасынан чоң же барабар боло албайт — «Накталай — толук төлөмдү» тандаңыз.",
                    "The prepayment can't be equal to or above the delivery amount — choose “Cash — paid in full”.",
                    "Ön ödeme giriş tutarına eşit veya büyük olamaz — «Nakit — tam ödeme»yi seçin.",
                    "Oldindan to'lov kirim summasidan katta yoki teng bo'lolmaydi — «Naqd — to'liq to'lov»ni tanlang.");
            case QuickReceiptError.BadTerm:
                return T("Срок оплаты — от 1 до 3650 дней.", "Төлөө мөөнөтү — 1ден 3650 күнгө чейин.", "The due period is 1 to 3650 days.", "Vade 1–3650 gün.", "Muddat — 1 dan 3650 kungacha.");
        }
        if (plan.Paid > 0.004)
        {
            if (FromDrawer)
            {
                if (CashWithdrawalGuard.Refusal((decimal)plan.Paid) is { } refusal)
                    return refusal;
            }
            else if (!QuickReceiptAccess.IsOwnerOrAdmin)
                return QuickReceiptAccess.CompanyCashRefusal("", plan.Paid, null); // 2026-12-06: кассир — из ящика смены или в долг
            else if (_cashbox.SelectedIndex < 0 || _cashbox.SelectedIndex >= _cashboxes.Count)
                return T("Выберите кассу компании, из которой заплатили.", "Компаниянын кайсы кассасынан төлөнгөнүн тандаңыз.", "Choose the company till you paid from.", "Ödediğiniz şirket kasasını seçin.", "Qaysi kompaniya kassasidan to'langanini tanlang.");
            else if (QuickReceiptAccess.CompanyCashRefusal(_cashboxes[_cashbox.SelectedIndex].Name, plan.Paid, _cashboxes[_cashbox.SelectedIndex].Balance) is { } cashRefusal)
                return cashRefusal;
        }
        return null;
    }

    /// <summary>2026-12-06 (ревью денег, пп. 7–8): что нужно подтвердить перед записью — тот же документ уже вводили; сумма очень большая. Пусто — подтверждать нечего.</summary>
    private List<string> Confirmations(QuickReceiptPlan plan)
    {
        var list = new List<string>();
        var total = QuickReceiptPlan.ParseAmount(_total.Text) ?? 0;
        var date = _date.SelectedDate ?? DateTime.Today;
        if (_supplier.Selected is { } supplier
            && QuickReceiptPlan.FindDuplicate(PurchasesStore.QuickReceipts(), supplier.Id, (_docNumber.Text ?? "").Trim(), total, date) is { } twin)
            list.Add(T($"Такой документ уже есть: {twin.Number} — тот же поставщик, № накладной, сумма и дата. Это повторный ввод?",
                $"Мындай документ бар: {twin.Number} — ошол эле жеткирүүчү, накладной №, сумма жана күн. Бул кайра киргизүүбү?",
                $"This document already exists: {twin.Number} — same supplier, invoice №, amount and date. Is this a repeated entry?",
                $"Bu belge zaten var: {twin.Number} — aynı tedarikçi, fatura №, tutar ve tarih. Bu tekrar giriş mi?",
                $"Bunday hujjat allaqachon bor: {twin.Number} — bir xil yetkazib beruvchi, nakladnoy №, summa va sana. Bu takroriy kiritishmi?"));
        if (QuickReceiptPlan.IsLarge(total))
            list.Add(T($"Очень большая сумма: {MoneyText.Som(total)}. Проверьте количество нулей.", $"Өтө чоң сумма: {MoneyText.Som(total)}. Нөлдөрдүн санын текшериңиз.",
                $"A very large amount: {MoneyText.Som(total)}. Check the number of zeros.", $"Çok büyük tutar: {MoneyText.Som(total)}. Sıfır sayısını kontrol edin.", $"Juda katta summa: {MoneyText.Som(total)}. Nollar sonini tekshiring."));
        return list;
    }

    /// <summary>Для проверок: то же, что нажатие «Принять».</summary>
    public Task SubmitForTestsAsync() => SubmitAsync();

    private async Task SubmitAsync()
    {
        if (_busy)
            return;
        if (_done)
        {
            Close();
            return;
        }
        if (Doc is null)
        {
            if (Validate(out var plan) is { } problem)
            {
                _error.Text = problem;
                _error.IsVisible = true;
                return;
            }
            var confirmations = Confirmations(plan);
            if (confirmations.Count > 0 && _confirm.IsChecked != true)
            {
                // Enter сразу не проводит: сначала явное подтверждение галочкой.
                _confirmText.Text = string.Join("\n", confirmations) + "\n" + T("Подтверждаю, записать документ.", "Ырастайм, документти жазуу.", "I confirm, record the document.", "Onaylıyorum, belgeyi kaydet.", "Tasdiqlayman, hujjatni yozish.");
                _confirm.IsVisible = true;
                _error.Text = T("Поставьте галочку «Подтверждаю», чтобы записать документ.", "Документти жазуу үчүн «Ырастайм» белгисин коюңуз.", "Tick “I confirm” to record the document.",
                    "Belgeyi kaydetmek için «Onaylıyorum» kutusunu işaretleyin.", "Hujjatni yozish uchun «Tasdiqlayman» belgisini qo'ying.");
                _error.IsVisible = true;
                return;
            }
            var supplier = _supplier.Selected!;
            var box = plan.Paid > 0.004 && !FromDrawer ? _cashboxes[_cashbox.SelectedIndex] : null;
            // Id заводится один раз: он же ключ повтора (метка долга, номер изъятия, source_id расхода).
            Doc = new QuickReceiptDoc
            {
                Id = Guid.NewGuid().ToString("D"), SupplierId = supplier.Id, SupplierName = supplier.Name,
                Total = QuickReceiptPlan.ParseAmount(_total.Text) ?? 0, Paid = plan.Paid, Debt = plan.Debt, PayKind = PayKindName,
                PartialFromDrawer = _kind == PurchasePayKind.Partial && FromDrawer, CashboxId = box?.Id, CashboxName = box?.Name,
                DueDays = plan.Debt > 0.004 ? _termDays : 0, SupplierDocNumber = (_docNumber.Text ?? "").Trim(), Comment = (_comment.Text ?? "").Trim(),
                At = _date.SelectedDate ?? DateTime.Today,
            };
        }
        _busy = true;
        _shell.IsBusy = true;
        _ok.IsEnabled = false;
        _cancel.IsEnabled = false;
        foreach (var c in _inputs)
            c.IsEnabled = false;
        BuildKinds();
        BuildTerm();
        _error.IsVisible = false;
        _ok.Content = T("Записываю…", "Жазылууда…", "Recording…", "Kaydediliyor…", "Yozilmoqda…");
        QuickReceiptOutcome outcome;
        try
        {
            outcome = PostOverrideForTests is { } hook ? await hook(Doc).ConfigureAwait(true) : await QuickReceiptService.PostAsync(Doc).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Быстрая приёмка {Doc.Number}: проведение упало ({ex.GetType().Name}: {ex.Message}).", "ERROR");
            outcome = new QuickReceiptOutcome(Doc, ServerOutageMonitor.UserText(ex), true);
        }
        finally
        {
            _busy = false;
            _shell.IsBusy = false;
        }
        _done = !outcome.Warning;
        _cancel.IsEnabled = true;
        _ok.IsEnabled = true;
        _results.Children.Clear();
        var head = new TextBlock
        {
            Text = (_done ? "✓ " : "⚠ ") + (outcome.NotSaved
                ? T("Документ не записан, деньги не проведены.", "Документ жазылган жок, акча өткөрүлгөн жок.", "The document is not recorded, no money was posted.", "Belge kaydedilmedi, para işlenmedi.", "Hujjat yozilmadi, pul o'tkazilmadi.")
                : T($"Документ {Doc.Number} записан.", $"{Doc.Number} документи жазылды.", $"Document {Doc.Number} recorded.", $"{Doc.Number} belgesi kaydedildi.", $"{Doc.Number} hujjati yozildi.")),
            FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
        };
        Use(head, TextBlock.ForegroundProperty, _done ? "BrushText" : "BrushDanger");
        _results.Children.Add(head);
        if (outcome.Summary.Length > 0)
        {
            var line = new TextBlock { Text = outcome.Summary, FontSize = 13, TextWrapping = TextWrapping.Wrap };
            Use(line, TextBlock.ForegroundProperty, _done ? "BrushTextSoft" : "BrushDanger");
            _results.Children.Add(line);
        }
        _results.IsVisible = true;
        _ok.Content = _done ? T("Готово", "Даяр", "Done", "Tamam", "Tayyor") : T("Повторить", "Кайталоо", "Retry", "Tekrar dene", "Qayta urinish");
    }

    private void Use(AvaloniaObject target, AvaloniaProperty property, string key) => target.Bind(property, (target is Control own ? own : this).GetResourceObservable(key));
}
