using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Finance;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>Кто открывает окно: владелец/админ (любые кассы) или кассир (только из своей смены в сейф). Prefill — обратный перевод.</summary>
public sealed record CashTransferContext(bool IsOwnerOrAdmin, string? ShiftId, string? ShiftCashboxId, string? ShiftCashboxName, CashTransferRequest? Prefill = null)
{
    /// <summary>Контекст текущего входа: роль — по ответу сервера (QuickReceiptAccess), смена и касса — открытая смена этой кассы.</summary>
    public static CashTransferContext Current(CashTransferRequest? prefill = null) =>
        new(QuickReceiptAccess.IsOwnerOrAdmin, PosApp.ActiveShiftId, PosApp.PosCashboxId, PosApp.PosCashboxDisplayName, prefill);
}

/// <summary>
/// 2026-12-25 (модуль «Касса Плюс», признак finance_transfers): окно «Перевод денег» — откуда, куда, сумма, комментарий.
/// Остатки — только с сервера (current_balance кассы; у кассира — expected_cash его смены). Ключ повтора — один на окно (CashTransferAttempt): двойное нажатие
/// и «Повторить отправку» после обрыва не проведут второй перевод. 409 insufficient_funds — владельцу/админу вопрос «Перевести всё равно?» (allow_negative), кассиру — отказ;
/// 400 shift_required — выбор смены; прочие отказы — понятным текстом на 5 языках. Ширина 520, высота по содержимому, поля прокручиваются — помещается на 1024×600 и в сенсорном виде.
/// </summary>
public sealed class CashTransferWindow : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private readonly ICashTransfersApi _api;
    private readonly CashTransferContext _ctx;
    private readonly CashTransferAttempt _attempt;
    private readonly ComboBox _from = new() { Name = "TransferFrom", MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _to = new() { Name = "TransferTo", MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _shift = new() { Name = "TransferShift", MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _shiftBox = new() { Spacing = 6, IsVisible = false };
    private readonly TextBlock _shiftLabel = new ThemedText("NurFontSmall") { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly TextBox _amount = new() { Name = "TransferAmount", MinHeight = 44, Watermark = "0,00", VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _comment = new() { Name = "TransferComment", MinHeight = 44, TextWrapping = TextWrapping.Wrap, MaxLength = 250 };
    private readonly TextBlock _available = new ThemedText("NurFontCaption") { Name = "TransferAvailable", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new ThemedText("NurFontSmall") { Name = "TransferStatus", TextWrapping = TextWrapping.Wrap, IsVisible = false };
    // 2026-12-28 (живая проверка): список «Куда» был пустым и серым без объяснения
    private readonly TextBlock _noTargets = new ThemedText("NurFontCaption") { Name = "TransferNoTargets", TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button _send = new() { Name = "TransferSend", MinHeight = 44 };
    private readonly Button _cancel = new() { Name = "TransferCancel", MinHeight = 44, IsCancel = true };

    private List<CashTransferCashbox> _cashboxes = [];
    private List<CashTransferCashbox> _fromList = [];
    private List<CashTransferCashbox> _toList = [];
    private List<CashTransferShift> _shifts = [];
    private List<CashTransferShift> _shiftChoices = [];
    private string? _shiftSide;
    private decimal? _shiftExpected;
    private bool _busy;
    private bool _filling; // выбор в списках ставит код — события выбора не обрабатываем
    private bool _loaded;
    private readonly bool _resumed; // 2026-12-26 (аудит кассы, п.3): окно продолжает незавершённый перевод
    private bool _closeConfirmed;

    /// <summary>2026-12-26 (аудит кассы, п.3): незавершённая попытка (запрос ушёл, ответа нет или окно закрыли во время запроса) — живёт, пока сервер не ответит успехом
    /// или явным отказом. Раньше закрытие окна теряло ключ, и «повтор» в новом окне уходил новым ключом — возможен двойной перевод. Привязка к пользователю — чужой вход её не берёт.</summary>
    private static CashTransferAttempt? s_unfinished;
    private static string? s_unfinishedUser;

    /// <summary>Проведённый перевод (после закрытия с true).</summary>
    public CashTransferResult? Result { get; private set; }

    /// <summary>Сумма проведённого перевода (как ушла на сервер).</summary>
    public decimal SentAmount { get; private set; }

    /// <summary>2026-12-26 (аудит кассы, п.7): проведённый запрос (откуда/куда, смены) — для записи в журнал смены этой кассы.</summary>
    public CashTransferRequest? SentRequest { get; private set; }

    public CashTransferWindow(ICashTransfersApi api, CashTransferContext ctx, Func<string>? newKey = null)
    {
        _api = api;
        if (s_unfinished is { Done: false, Pending: { } unfinished } prev && string.Equals(s_unfinishedUser, PosApp.CurrentUserId, StringComparison.Ordinal))
        {
            // 2026-12-26 (аудит кассы, п.3): тот же запрос и тот же ключ; поля заморожены, кнопка — «Повторить тот же перевод».
            _attempt = prev;
            _attempt.OnUnknown();
            _resumed = true;
            ctx = ctx with { Prefill = unfinished };
        }
        else if (CashTransferUnfinishedStore.TryLoad(PosApp.CurrentUserId) is { } saved)
        {
            // 2026-12-28 (аудит денег/остатков, п. 3): незавершённый перевод пережил перезапуск/падение кассы — тот же запрос и ТОТ ЖЕ ключ из файла.
            _attempt = CashTransferAttempt.Resume(saved.Key, saved.Request, newKey);
            _resumed = true;
            ctx = ctx with { Prefill = saved.Request };
            s_unfinished = _attempt;
            s_unfinishedUser = PosApp.CurrentUserId;
            PosLogger.Log($"Перевод денег: найден незавершённый перевод {saved.Request.Amount:0.00} — повтор только тем же ключом.", "INFO");
        }
        else
            _attempt = new CashTransferAttempt(newKey);
        _ctx = ctx;
        Title = ctx.IsOwnerOrAdmin ? CashTransferText.Title : CashTransferText.ToSafe;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        Bind(BackgroundProperty, this.GetResourceObservable("DialogWindowBackground"));
        Bind(TransparencyLevelHintProperty, this.GetResourceObservable("DialogTransparencyHint"));

        AutomationProperties.SetName(_from, CashTransferText.From);
        AutomationProperties.SetName(_to, CashTransferText.To);
        AutomationProperties.SetName(_shift, CashTransferText.Shift);
        AutomationProperties.SetName(_amount, CashTransferText.Amount);
        AutomationProperties.SetName(_comment, CashTransferText.Comment);
        _available.Bind(TextBlock.ForegroundProperty, _available.GetResourceObservable("BrushTextSoft"));
        _send.Content = CashTransferText.Send;
        _send.Classes.Add("modal-primary");
        _send.IsDefault = true;
        _send.IsEnabled = false;
        _send.Click += (_, _) => SendAsync(false).FireAndForget("перевод денег: отправка");
        _cancel.Content = CashTransferText.Cancel;
        _cancel.Classes.Add("modal-cancel");
        _cancel.Click += (_, _) => Close(Result is not null);
        _from.SelectionChanged += (_, _) => { if (!_filling) { FillTargets(); UpdateAvailable(); } };
        _to.SelectionChanged += (_, _) => UpdateState();
        _amount.TextChanged += (_, _) => UpdateState();

        var form = new StackPanel { Spacing = 12 };
        form.Children.Add(Field(CashTransferText.From, _from));
        form.Children.Add(_available);
        form.Children.Add(Field(CashTransferText.To, _to));
        form.Children.Add(_noTargets);
        _shiftBox.Children.Add(_shiftLabel);
        _shiftBox.Children.Add(_shift);
        form.Children.Add(_shiftBox);
        form.Children.Add(Field(CashTransferText.Amount, _amount));
        form.Children.Add(Field(CashTransferText.Comment, _comment));
        form.Children.Add(_status);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Children = { _cancel, _send } };
        Content = new ModalShell
        {
            Margin = new Thickness(16), Title = Title, Subtitle = CashTransferText.Subtitle, Footer = buttons, InitialFocus = _amount,
            Content = form,
        };
        if (ctx.Prefill is { } p)
        {
            _amount.Text = p.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            _comment.Text = p.Comment;
        }
        Opened += (_, _) => LoadAsync().FireAndForget("перевод денег: кассы");
    }

    private static Control Field(string label, Control input)
    {
        var caption = new ThemedText("NurFontSmall") { Text = label, FontWeight = FontWeight.SemiBold };
        caption.Bind(TextBlock.ForegroundProperty, caption.GetResourceObservable("BrushTextSoft"));
        return new StackPanel { Spacing = 6, Children = { caption, input } };
    }

    private static string Label(CashTransferCashbox c) =>
        c.Name + (c.Balance is { } b ? " · " + MoneyText.Amount(b) + " " + T("сом", "сом", "som", "som", "so'm") : "");

    private async Task LoadAsync()
    {
        ShowStatus(CashTransferText.Loading, false);
        try
        {
            _cashboxes = (await _api.CashboxesAsync().ConfigureAwait(true)).ToList();
            if (!_ctx.IsOwnerOrAdmin && !string.IsNullOrWhiteSpace(_ctx.ShiftId))
            {
                // Кассиру — остаток его смены с сервера (expected_cash), без поправок кассы.
                try
                {
                    _shifts = (await _api.OpenShiftsAsync().ConfigureAwait(true)).ToList();
                    _shiftExpected = _shifts.FirstOrDefault(s => string.Equals(s.Id, _ctx.ShiftId, StringComparison.OrdinalIgnoreCase))?.ExpectedCash;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    PosLogger.Log($"Перевод денег: смены не получены ({ex.GetType().Name}).", "WARNING");
                }
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Перевод денег: кассы не получены ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            ShowStatus(ServerOutageMonitor.UserText(ex), true);
            return;
        }
        _loaded = true;
        _status.IsVisible = false;
        _filling = true;
        if (_ctx.IsOwnerOrAdmin)
            _fromList = _cashboxes.ToList();
        else
        {
            var own = _cashboxes.FirstOrDefault(c => string.Equals(c.Id, _ctx.ShiftCashboxId, StringComparison.OrdinalIgnoreCase));
            _fromList = own is not null ? [own]
                : !string.IsNullOrWhiteSpace(_ctx.ShiftCashboxId) ? [new CashTransferCashbox(_ctx.ShiftCashboxId!, ReadableNames.Till(_ctx.ShiftCashboxName), "", null)]
                : [];
        }
        _from.ItemsSource = _fromList.Select(c => _ctx.IsOwnerOrAdmin ? Label(c) : c.Name).ToList();
        var pre = _ctx.Prefill?.FromCashbox ?? (_ctx.IsOwnerOrAdmin ? _ctx.ShiftCashboxId : null);
        var idx = _fromList.FindIndex(c => string.Equals(c.Id, pre, StringComparison.OrdinalIgnoreCase));
        _from.SelectedIndex = idx >= 0 ? idx : _fromList.Count > 0 ? 0 : -1;
        _from.IsEnabled = _ctx.IsOwnerOrAdmin;
        _filling = false;
        FillTargets();
        UpdateAvailable();
        if (!_ctx.IsOwnerOrAdmin && string.IsNullOrWhiteSpace(_ctx.ShiftId))
            ShowStatus(CashTransferText.CashierNeedsShift, true);
        else if (!_ctx.IsOwnerOrAdmin && _toList.Count == 0)
            ShowStatus(CashTransferText.NoSafe, true);
        if (_resumed && _attempt.Pending is { } pending)
            ShowStatus(CashTransferText.UnfinishedNote(pending.Amount), true);
        UpdateState();
    }

    /// <summary>2026-12-26 (аудит кассы, п.3): закрытие во время запроса — только после подтверждения (попытка сохраняется, повтор — тем же ключом).</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_busy && !_closeConfirmed)
        {
            e.Cancel = true;
            ConfirmCloseAsync().FireAndForget("перевод денег: закрытие во время отправки");
        }
        base.OnClosing(e);
    }

    private async Task ConfirmCloseAsync()
    {
        if (!await PosConfirmDialog.ShowModalAsync(this, Title ?? CashTransferText.Title, CashTransferText.CloseWhileSending,
                CashTransferText.Close, CashTransferText.Cancel, PosConfirmAccent.Danger, enterCancels: true).ConfigureAwait(true))
            return;
        _closeConfirmed = true;
        Close(Result is not null);
    }

    private CashTransferCashbox? SelectedFrom => _from.SelectedIndex >= 0 && _from.SelectedIndex < _fromList.Count ? _fromList[_from.SelectedIndex] : null;
    private CashTransferCashbox? SelectedTo => _to.SelectedIndex >= 0 && _to.SelectedIndex < _toList.Count ? _toList[_to.SelectedIndex] : null;

    private void FillTargets()
    {
        var keep = SelectedTo?.Id ?? _ctx.Prefill?.ToCashbox;
        var from = SelectedFrom?.Id;
        var pool = _ctx.IsOwnerOrAdmin ? _cashboxes : CashTransferRules.CashierTargets(_cashboxes).ToList();
        _toList = pool.Where(c => !string.Equals(c.Id, from, StringComparison.OrdinalIgnoreCase)).ToList();
        _filling = true;
        _to.ItemsSource = _toList.Select(c => _ctx.IsOwnerOrAdmin ? Label(c) : c.Name).ToList();
        var idx = _toList.FindIndex(c => string.Equals(c.Id, keep, StringComparison.OrdinalIgnoreCase));
        if (idx < 0 && !_ctx.IsOwnerOrAdmin && _toList.Count == 1)
            idx = 0;
        if (idx < 0 && _ctx.IsOwnerOrAdmin)
            idx = _toList.FindIndex(c => c.IsSafe);
        _to.SelectedIndex = idx;
        _noTargets.Text = _ctx.IsOwnerOrAdmin
            ? Tr.T("Перевести некуда: в компании нет другой кассы или сейфа. Добавьте кассу на сайте NurCRM.", "Которууга жер жок: компанияда башка касса же сейф жок. NurCRM сайтынан касса кошуңуз.",
                "Nowhere to transfer to: the company has no other cash desk or safe. Add one on the NurCRM website.", "Aktarılacak yer yok: şirkette başka kasa veya kasa dairesi yok. NurCRM sitesinden kasa ekleyin.",
                "O'tkazadigan joy yo'q: kompaniyada boshqa kassa yoki seyf yo'q. NurCRM saytida kassa qo'shing.")
            : Tr.T("Перевести некуда: нет сейфа или кассы, куда кассиру можно переводить. Обратитесь к владельцу.", "Которууга жер жок: кассир которо турган сейф же касса жок. Ээсине кайрылыңыз.",
                "Nowhere to transfer to: there is no safe or cash desk a cashier may transfer to. Ask the owner.", "Aktarılacak yer yok: kasiyerin aktarabileceği kasa dairesi veya kasa yok. Sahibine başvurun.",
                "O'tkazadigan joy yo'q: kassir o'tkaza oladigan seyf yoki kassa yo'q. Egasiga murojaat qiling.");
        _noTargets.IsVisible = _toList.Count == 0;
        _filling = false;
        HideShiftChoice();
        UpdateState();
    }

    private void UpdateAvailable()
    {
        var value = !_ctx.IsOwnerOrAdmin && _shiftExpected is { } e ? e : SelectedFrom?.Balance;
        _available.Text = CashTransferText.Balance(value);
        _available.IsVisible = SelectedFrom is not null;
    }

    private void UpdateState()
    {
        if (_filling)
            return;
        var locked = _attempt.Locked || _attempt.Done;
        _from.IsEnabled = _ctx.IsOwnerOrAdmin && !locked && !_busy;
        _to.IsEnabled = !locked && !_busy && _toList.Count > 0;
        _amount.IsEnabled = _comment.IsEnabled = _shift.IsEnabled = !locked && !_busy;
        var amountOk = CashAmountInput.TryParse(_amount.Text, out var a) && a > 0;
        var rule = CashTransferRules.Check(_ctx.IsOwnerOrAdmin, SelectedFrom?.Id, SelectedTo?.Id, _cashboxes, _ctx.ShiftCashboxId, _ctx.ShiftId);
        _send.Content = _attempt.Locked ? (_resumed ? CashTransferText.RepeatSame : CashTransferText.SendAgain) : CashTransferText.Send;
        _send.IsEnabled = _loaded && !_busy && !_attempt.Done && (_attempt.Locked || (amountOk && rule is null && (!_shiftBox.IsVisible || _shift.SelectedIndex >= 0)));
        _cancel.Content = _attempt.Done ? CashTransferText.Close : CashTransferText.Cancel;
    }

    private void ShowStatus(string text, bool danger, bool success = false)
    {
        _status.Text = text;
        _status.IsVisible = true;
        _status.Bind(TextBlock.ForegroundProperty, _status.GetResourceObservable(success ? "BrushSuccess" : danger ? "BrushDangerOnSoft" : "BrushTextSoft"));
    }

    private void HideShiftChoice()
    {
        _shiftBox.IsVisible = false;
        _shiftChoices = [];
        _shiftSide = null;
    }

    private CashTransferRequest BuildRequest(bool allowNegative)
    {
        CashAmountInput.TryParse(_amount.Text, out var amount);
        var from = SelectedFrom!.Id;
        var to = SelectedTo!.Id;
        string? fromShift = _ctx.IsOwnerOrAdmin ? null : _ctx.ShiftId; // кассир — всегда из своей смены
        string? toShift = null;
        if (_shiftBox.IsVisible && _shift.SelectedIndex >= 0 && _shift.SelectedIndex < _shiftChoices.Count)
        {
            if (_shiftSide == "to_shift")
                toShift = _shiftChoices[_shift.SelectedIndex].Id;
            else
                fromShift = _shiftChoices[_shift.SelectedIndex].Id;
        }
        return new CashTransferRequest(from, to, amount, _comment.Text, fromShift, toShift, allowNegative);
    }

    /// <summary>Отправка. Повторное нажатие во время запроса ничего не делает; после обрыва — тот же запрос тем же ключом.</summary>
    internal async Task SendAsync(bool allowNegative)
    {
        if (_busy || _attempt.Done)
            return;
        CashTransferRequest request;
        if (_attempt.Locked && _attempt.Pending is { } pending)
            request = pending;
        else
        {
            if (SelectedFrom is null || SelectedTo is null)
                return;
            if (!CashAmountInput.TryParse(_amount.Text, out var a) || a <= 0)
            {
                ShowStatus(CashAmountInput.ProblemText(_amount.Text) ?? CashTransferText.AmountProblem, true);
                return;
            }
            if (CashTransferRules.Check(_ctx.IsOwnerOrAdmin, SelectedFrom.Id, SelectedTo.Id, _cashboxes, _ctx.ShiftCashboxId, _ctx.ShiftId) is { } why)
            {
                ShowStatus(why, true);
                return;
            }
            request = BuildRequest(allowNegative);
        }

        _busy = true;
        UpdateState();
        _send.IsEnabled = false;
        _attempt.OnSent(request);
        s_unfinished = _attempt; // 2026-12-26 (аудит кассы, п.3): до успеха или явного отказа сервера
        s_unfinishedUser = PosApp.CurrentUserId;
        var sentKey = _attempt.Key; // 2026-12-28 (п. 3): при отказе OnRejected меняет ключ — файл чистим по ключу, с которым ушёл запрос
        CashTransferUnfinishedStore.Save(sentKey, request, PosApp.CurrentUserId); // 2026-12-28 (аудит денег/остатков, п. 3): ДО отправки — переживёт падение кассы
        CashTransferError? error = null;
        try
        {
            Result = await _api.CreateAsync(request, _attempt.Key).ConfigureAwait(true);
            _attempt.OnSuccess();
            ForgetUnfinished(sentKey);
            SentAmount = request.Amount;
            SentRequest = request;
            PosLogger.Log($"Перевод денег: проведён{(Result.Replayed ? " (повтор, сервер вернул прежний)" : "")}, {request.Amount:0.00}.", "INFO");
            ShowStatus(CashTransferText.Done(request.Amount, Result.Replayed), false, success: true);
        }
        catch (Exception ex)
        {
            error = CashTransferError.Classify(ex);
            PosLogger.Log($"Перевод денег: отказ {error.Kind} ({(ex as ApiException)?.StatusCode}).", "WARNING");
            if (error.OutcomeUnknown)
                _attempt.OnUnknown();
            else
            {
                _attempt.OnRejected();
                ForgetUnfinished(sentKey);
            }
        }
        finally
        {
            _busy = false;
            UpdateState();
        }
        if (error is not null && IsVisible) // 2026-12-26: окно закрыли во время запроса — вопросов не задаём (попытка сохранена)
            await HandleErrorAsync(error).ConfigureAwait(true);
    }

    private void ForgetUnfinished(string sentKey)
    {
        CashTransferUnfinishedStore.Clear(sentKey); // 2026-12-28 (аудит денег/остатков, п. 3): сервер ответил — файл незавершённого перевода больше не нужен
        if (ReferenceEquals(s_unfinished, _attempt))
            s_unfinished = null;
    }

    private async Task HandleErrorAsync(CashTransferError error)
    {
        switch (error.Kind)
        {
            case CashTransferErrorKind.InsufficientFunds when _ctx.IsOwnerOrAdmin:
                _status.IsVisible = false;
                if (await PosConfirmDialog.ShowModalAsync(this, CashTransferText.Title, CashTransferText.InsufficientAsk(error.Available),
                        CashTransferText.Yes, CashTransferText.Cancel, PosConfirmAccent.Danger, enterCancels: true).ConfigureAwait(true))
                    await SendAsync(allowNegative: true).ConfigureAwait(true);
                else
                    ShowStatus(CashTransferText.InsufficientCashier(error.Available), true);
                return;
            case CashTransferErrorKind.ShiftRequired:
                await OfferShiftsAsync(error).ConfigureAwait(true);
                return;
            default:
                ShowStatus(CashTransferText.ErrorText(error), true);
                return;
        }
    }

    /// <summary>400 shift_required: смены — из ответа сервера, иначе открытые смены нужной кассы (GET shifts/?status=open). Сторона — по ответу, иначе та касса, где смен больше одной.</summary>
    private async Task OfferShiftsAsync(CashTransferError error)
    {
        var shifts = error.Shifts.ToList();
        var side = error.ShiftSide;
        if (shifts.Count == 0)
        {
            try
            {
                _shifts = (await _api.OpenShiftsAsync().ConfigureAwait(true)).ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ShowStatus(ServerOutageMonitor.UserText(ex), true);
                return;
            }
            List<CashTransferShift> On(string? cashboxId) => _shifts.Where(s => string.Equals(s.CashboxId, cashboxId, StringComparison.OrdinalIgnoreCase)).ToList();
            side ??= On(SelectedFrom?.Id).Count > 1 ? "from_shift" : On(SelectedTo?.Id).Count > 1 ? "to_shift" : "from_shift";
            shifts = On(side == "to_shift" ? SelectedTo?.Id : SelectedFrom?.Id);
        }
        side ??= "from_shift";
        if (shifts.Count == 0)
        {
            ShowStatus(CashTransferText.ErrorText(error), true);
            return;
        }
        _shiftSide = side;
        _shiftChoices = shifts;
        _shiftLabel.Text = CashTransferText.PickShift(side);
        _shift.ItemsSource = shifts.Select(s => s.Label).ToList();
        _shift.SelectedIndex = -1;
        _shift.SelectionChanged -= OnShiftPicked;
        _shift.SelectionChanged += OnShiftPicked;
        _shiftBox.IsVisible = true;
        _status.IsVisible = false;
        UpdateState();
    }

    private void OnShiftPicked(object? sender, SelectionChangedEventArgs e) => UpdateState();
}
