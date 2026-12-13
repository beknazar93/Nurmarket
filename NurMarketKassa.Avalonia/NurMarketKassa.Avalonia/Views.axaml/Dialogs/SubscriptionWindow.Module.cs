using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Billing;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-13: что оплачиваем в окне-режиме «оплата модуля»: коды модулей (users/company/modules) и название для шапки и текстов.</summary>
public sealed record ModulePayRequest(IReadOnlyList<string> Modules, string Title);

/// <summary>2026-12-13: чем закончилась оплата модуля — по этому решает Маркетплейс (обновить список, открыть окно подписки, вернуться к прежнему пути через поддержку).</summary>
public enum ModulePayOutcome
{
    /// <summary>Окно закрыли без оплаты.</summary>
    None,
    /// <summary>Счёт оплачен — модуль включает сервер.</summary>
    Paid,
    /// <summary>Сервер не умеет счета на модули (старый сервер: 400/404 на расчёте) или оплата не подключена — прежний путь через поддержку.</summary>
    Fallback,
    /// <summary>409 subscription_inactive: сначала оплатить подписку (открыть окно подписки).</summary>
    SubscriptionNeeded,
    /// <summary>409 module_already_active: модуль уже включён — обновить список.</summary>
    AlreadyActive,
    /// <summary>409 module_no_payment («Стандарт»): оплата не нужна — подключить обычным запросом.</summary>
    NoPaymentNeeded,
}

/// <summary>2026-12-13 (ответ Умара 13.12: оплата платного модуля по ELQR, «Старт» и «Своё»): то же окно, что «Подписка», ведёт оплату модуля Маркетплейса. Шаги: расчёт без счёта
/// (POST billing/invoices/ {kind:"modules", preview:true}) → экран «модуль, строки, комиссия банка, действует до, текст notice сервера» → «Показать QR» → счёт kind=modules с Idempotency-Key →
/// тот же опрос статуса, таймер и экран «Оплачено» → «Модуль подключён» и закрытие; модуль включает сервер сам, подписка не продлевается. Сумму, дни и «до какого числа» считает ТОЛЬКО сервер.
/// Ключ попытки — один на модуль и расчёт (повторное нажатие и обрыв связи идут с тем же ключом). Закрыли окно, не оплатив, — счёт отменяется, как у подписки; остался живой неоплаченный счёт
/// этого модуля (отмена не прошла) — при следующем открытии показывается он, а не новый. Счета модулей не попадают в историю подписки.</summary>
public sealed partial class SubscriptionWindow
{
    private readonly ModulePayRequest? _module;
    private BillingModulePreview? _preview;
    private readonly StackPanel _modPanel = new() { Spacing = 10 };
    private readonly StackPanel _modLines = new() { Spacing = 4 };
    private readonly TextBlock _modAmount = Txt("NurFontTitle", FontWeight.Bold);
    private readonly TextBlock _modUntil = Txt("NurFontBody", FontWeight.SemiBold);
    private readonly TextBlock _modNotice = Txt("NurFontBody");
    private readonly TextBlock _modNoticeTitle = Txt("NurFontBody", FontWeight.SemiBold);
    private readonly TextBlock _invoiceNotice = Txt("NurFontCaption", brush: "BrushTextSoft");
    private Border _modNoticeBox = null!;
    private Func<Task>? _modPayAction;   // что делает главная кнопка вместо «Показать QR»: «Повторить» / «Оплатить подписку»
    private bool _liveChecked;
    private bool _modFinished;
    private Task? _previewTask;

    /// <summary>Итог окна-режима «оплата модуля» (для Маркетплейса и проверок).</summary>
    public ModulePayOutcome ModuleOutcome { get; private set; }

    // ── Для проверок ─────────────────────────────────────────────────────────────
    public bool IsModuleMode => _module is not null;
    public bool IsModulePreview => _page == Page.Choose && _modPanel.IsVisible;
    public string ModuleAmountText => _modAmount.Text ?? "";
    public string ModuleUntilText => _modUntil.Text ?? "";
    public string ModuleNoticeText => _modNoticeBox is { IsVisible: true } ? _modNotice.Text ?? "" : "";
    public IReadOnlyList<(string Title, string Amount)> ModuleLineTexts => _modLines.Children.OfType<Grid>().Select(g => (((TextBlock)g.Children[0]).Text ?? "", ((TextBlock)g.Children[1]).Text ?? "")).ToList();
    public string PayButtonText => _btnPay.IsVisible ? UiDriveText(_btnPay) : "";
    public string InvoiceNoticeText => _invoiceNotice.IsVisible ? _invoiceNotice.Text ?? "" : "";
    public Task PreviewForTestAsync() => ShowModulePreviewAsync();
    public Task PreviewTaskForTest => _previewTask ?? Task.CompletedTask;

    private static string ModuleWindowTitle() => T("Оплата модуля", "Модулду төлөө", "Module payment", "Modül ödemesi", "Modul to'lovi");

    private string ModuleHeaderText() => T("Модуль: ", "Модуль: ", "Module: ", "Modül: ", "Modul: ") + _module!.Title;

    private static string ModuleOwnerOnlyText() => T("Оплату модуля выполняет владелец или администратор компании. Обратитесь к владельцу.",
        "Модулдун акысын компаниянын ээси же администратору төлөйт. Ээсине кайрылыңыз.",
        "The module is paid by the company owner or administrator. Please contact the owner.",
        "Modülü şirket sahibi veya yönetici öder. Lütfen sahibine başvurun.",
        "Modul uchun kompaniya egasi yoki administrator to'laydi. Egasiga murojaat qiling.");

    private string ModulePaidText() => T($"Модуль «{_module!.Title}» подключён", $"«{_module.Title}» модулу туташтырылды", $"The “{_module.Title}” module is connected",
        $"«{_module.Title}» modülü bağlandı", $"«{_module.Title}» moduli ulandi");

    private static string ShowQrText() => T("Показать QR", "QR көрсөтүү", "Show QR", "QR göster", "QR ko'rsatish");

    private static string RetryText() => T("Повторить", "Кайра аракет кылуу", "Retry", "Tekrar dene", "Qayta urinish");

    private void BuildModulePanel()
    {
        _modNoticeTitle.Text = T("Важно перед оплатой", "Төлөөдөн мурун маанилүү", "Important before paying", "Ödemeden önce önemli", "To'lovdan oldin muhim");
        _modNotice.TextWrapping = TextWrapping.Wrap;
        _modNoticeBox = SectionCards.Group(this, new StackPanel { Spacing = 4, Children = { _modNoticeTitle, _modNotice } });
        _modNoticeBox.IsVisible = false;
        _modUntil.TextWrapping = TextWrapping.Wrap;
        _invoiceNotice.TextWrapping = TextWrapping.Wrap;
        _invoiceNotice.IsVisible = false;
        _modPanel.IsVisible = false;
        _modPanel.Children.Add(_modLines);
        _modPanel.Children.Add(_modAmount);
        _modPanel.Children.Add(_modUntil);
        _modPanel.Children.Add(_modNoticeBox);
        _choosePanel.Children.Clear(); // срок и тариф подписки здесь не нужны
        _choosePanel.Children.Add(_modPanel);
        _btnPay.Content = ShowQrText();
        Avalonia.Automation.AutomationProperties.SetName(_btnPay, ShowQrText());
    }

    private void SetPayButton(string text)
    {
        _btnPay.Content = text;
        Avalonia.Automation.AutomationProperties.SetName(_btnPay, text);
    }

    /// <summary>Закрыть окно с итогом (один раз).</summary>
    private void FinishModule(ModulePayOutcome outcome)
    {
        if (_modFinished)
            return;
        _modFinished = true;
        ModuleOutcome = outcome;
        Close();
    }

    /// <summary>Состояние с ошибкой и одной действующей кнопкой («Повторить» / «Оплатить подписку»): панель расчёта скрыта, страница — «выбор».</summary>
    private void ShowModuleStop(string? error, string? buttonText, Func<Task>? action)
    {
        _modPanel.IsVisible = false;
        _modPayAction = action;
        SetPage(Page.Choose);
        _info.IsVisible = false;
        ShowError(error);
        _btnPay.IsVisible = buttonText is not null && _canManage;
        _btnPay.IsEnabled = true;
        if (buttonText is not null)
            SetPayButton(buttonText);
    }

    private void ModuleConfigFailed(Exception ex)
    {
        if (BillingApi.Classify(ex).Kind == BillingErrorKind.Unavailable)
        {
            FinishModule(ModulePayOutcome.Fallback);
            return;
        }
        ShowModuleStop(BillingApi.Describe(ex), RetryText(), ReloadConfigAsync);
    }

    // ── Расчёт ─────────────────────────────────────────────────────────────────────

    private async Task ShowModulePreviewAsync()
    {
        if (_module is null || _closing)
            return;
        _modPayAction = null;
        _modPanel.IsVisible = false;
        _info.Text = T("Считаем сумму…", "Сумма эсептелүүдө…", "Calculating the amount…", "Tutar hesaplanıyor…", "Summa hisoblanmoqda…");
        SetPage(Page.Loading);
        ShowError(null);
        if (!_liveChecked)
        {
            _liveChecked = true;
            if (await TryShowLiveModuleInvoiceAsync().ConfigureAwait(true) || _closing)
                return;
        }
        try
        {
            var preview = await _api.PreviewModulesAsync(_module.Modules).ConfigureAwait(true);
            if (_closing)
                return;
            _preview = preview;
            RenderModulePreview(preview);
            SetPage(Page.Choose);
            _info.IsVisible = false;
            _modPanel.IsVisible = true;
            _btnPay.IsVisible = _canManage;
            _btnPay.IsEnabled = true;
            SetPayButton(ShowQrText());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_closing)
                return;
            HandleModuleError(ex, "Оплата модуля: расчёт не получен");
        }
    }

    private void RenderModulePreview(BillingModulePreview p)
    {
        _modLines.Children.Clear();
        var lines = p.Lines.ToList();
        if (lines.Count == 0) // сервер строк не прислал — собираем из его же полей, ничего не досчитывая
        {
            if (p.Subtotal is { } sub)
                lines.Add(new BillingLine(T($"Модуль «{_module!.Title}»", $"«{_module!.Title}» модулу", $"“{_module!.Title}” module", $"«{_module!.Title}» modülü", $"«{_module!.Title}» moduli"), sub));
            if (p.BankFee is { } fee)
                lines.Add(new BillingLine(T("Комиссия банка", "Банктын комиссиясы", "Bank fee", "Banka komisyonu", "Bank komissiyasi"), fee));
        }
        foreach (var line in lines)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var title = Txt("NurFontBody");
            title.Text = line.Title;
            var amount = Txt("NurFontBody", FontWeight.SemiBold);
            amount.Text = M(line.Amount);
            amount.Margin = new Thickness(12, 0, 0, 0);
            amount.TextWrapping = TextWrapping.NoWrap;
            Grid.SetColumn(amount, 1);
            grid.Children.Add(title);
            grid.Children.Add(amount);
            _modLines.Children.Add(grid);
        }
        _modAmount.Text = T("К оплате: ", "Төлөөгө: ", "To pay: ", "Ödenecek: ", "To'lov: ") + M(p.Amount);
        if (p.Until is { } until)
        {
            var day = BillingAccess.Day(until);
            _modUntil.Text = p.Days > 0
                ? T($"Модуль действует до {day} ({p.Days} дн.)", $"Модуль {day} чейин иштейт ({p.Days} күн)", $"The module is valid until {day} ({p.Days} days)", $"Modül {day} tarihine kadar geçerli ({p.Days} gün)", $"Modul {day} gacha amal qiladi ({p.Days} kun)")
                : T($"Модуль действует до {day}", $"Модуль {day} чейин иштейт", $"The module is valid until {day}", $"Modül {day} tarihine kadar geçerli", $"Modul {day} gacha amal qiladi");
        }
        else
            _modUntil.Text = p.Days > 0 ? T($"Срок: {p.Days} дн.", $"Мөөнөтү: {p.Days} күн", $"Term: {p.Days} days", $"Süre: {p.Days} gün", $"Muddat: {p.Days} kun") : "";
        _modUntil.IsVisible = _modUntil.Text.Length > 0;
        // notice сервера — обязательно до оплаты (не меняем и не сокращаем)
        _modNotice.Text = p.Notice ?? "";
        _modNoticeBox.IsVisible = !string.IsNullOrWhiteSpace(p.Notice);
    }

    /// <summary>Остался живой неоплаченный счёт этого модуля (например, отмена при закрытии не дошла до сервера) — показываем его же, второй не создаём. Нужен QR: нет картинки и ссылки — идём обычным путём.</summary>
    private async Task<bool> TryShowLiveModuleInvoiceAsync()
    {
        try
        {
            var list = await _api.ListInvoicesAsync().ConfigureAwait(true);
            if (_closing)
                return true;
            var live = list.Where(i => i.IsModules && !i.IsFinal && _module!.Modules.All(m => i.Modules.Contains(m, StringComparer.OrdinalIgnoreCase)) && (i.ExpiresAt is null || i.ExpiresAt > Clock()))
                .OrderByDescending(i => i.CreatedAt ?? DateTimeOffset.MinValue).FirstOrDefault();
            if (live is null)
                return false;
            if (string.IsNullOrWhiteSpace(live.QrImageBase64) && string.IsNullOrWhiteSpace(live.QrLink))
                live = await _api.GetInvoiceAsync(live.InvoiceId).ConfigureAwait(true);
            if (_closing)
                return true;
            if (live.IsFinal || !live.IsModules || (string.IsNullOrWhiteSpace(live.QrImageBase64) && string.IsNullOrWhiteSpace(live.QrLink)))
                return false;
            PosLogger.Log($"Оплата модуля: показан прежний неоплаченный счёт {live.InvoiceId}.", "INFO");
            ShowInvoice(live);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailure("Оплата модуля: прежние счета не получены", ex);
            return false;
        }
    }

    // ── Счёт ───────────────────────────────────────────────────────────────────────

    private async Task CreateModuleInvoiceAsync()
    {
        if (_creating || _page != Page.Choose || !_canManage || _module is null)
            return;
        if (_modPayAction is { } action)
        {
            _modPayAction = null;
            await action().ConfigureAwait(true);
            return;
        }
        if (_preview is not { } preview)
            return;
        _creating = true;
        _btnPay.IsEnabled = false;
        ShowError(null);
        // Один ключ на попытку (модуль + расчёт): повторное нажатие и повтор после обрыва связи идут с тем же ключом — счёт не задваивается; сменился расчёт (дни, сумма) — ключ новый.
        var attemptFor = "modules|" + string.Join(",", _module.Modules.OrderBy(x => x, StringComparer.Ordinal)) + "|" + preview.Amount.ToString(CultureInfo.InvariantCulture) + "|" + preview.Days;
        if (_attemptKey is null || !string.Equals(_attemptKeyFor, attemptFor, StringComparison.Ordinal))
        {
            _attemptKey = Guid.NewGuid().ToString().Replace("-", "");
            _attemptKeyFor = attemptFor;
        }
        try
        {
            var invoice = await _api.CreateModulesInvoiceAsync(_module.Modules, _attemptKey).ConfigureAwait(true);
            _attemptKey = null;
            PosLogger.Log($"Оплата модуля: счёт {invoice.InvoiceId} создан.", "INFO");
            ShowInvoice(invoice);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var kind = BillingApi.Classify(ex).Kind;
            if (ex is ApiException { StatusCode: < 500 } || kind == BillingErrorKind.BankUnavailable)
                _attemptKey = null; // определённый ответ сервера: следующая попытка — новый счёт
            if (kind is BillingErrorKind.ModuleNoPayment or BillingErrorKind.ModuleAlreadyActive or BillingErrorKind.SubscriptionInactive or BillingErrorKind.ModuleUnknown || BillingApi.IsOldServerForModules(ex))
            {
                HandleModuleError(ex, "Оплата модуля: счёт не создан");
                return;
            }
            LogFailure("Оплата модуля: счёт не создан", ex);
            var text = BillingApi.Describe(ex);
            if (kind == BillingErrorKind.Network || (ex is ApiException { StatusCode: >= 500 } && kind != BillingErrorKind.BankUnavailable))
            {
                var lbl = UiDriveText(_btnPay);
                text += "\n" + T($"Можно нажать «{lbl}» ещё раз — счёт не задвоится.", $"«{lbl}» баскычын дагы бир жолу басса болот — эсеп эки эсе болбойт.", $"You can press “{lbl}” again — the invoice will not be duplicated.",
                    $"«{lbl}» düğmesine tekrar basabilirsiniz — fatura tekrarlanmaz.", $"«{lbl}» tugmasini yana bosish mumkin — hisob takrorlanmaydi.");
            }
            ShowError(text);
        }
        finally
        {
            _creating = false;
            if (_page == Page.Choose)
                _btnPay.IsEnabled = true;
        }
    }

    /// <summary>Ответ сервера на расчёт или счёт модуля: 409-коды — понятными словами и нужным следующим шагом, старый сервер — прежний путь, связь — «Повторить».</summary>
    private void HandleModuleError(Exception ex, string what)
    {
        LogFailure(what, ex);
        var kind = BillingApi.Classify(ex).Kind;
        if (BillingApi.IsOldServerForModules(ex) || kind == BillingErrorKind.Unavailable)
        {
            FinishModule(ModulePayOutcome.Fallback);
            return;
        }
        switch (kind)
        {
            case BillingErrorKind.ModuleNoPayment:
                FinishModule(ModulePayOutcome.NoPaymentNeeded);
                break;
            case BillingErrorKind.ModuleAlreadyActive:
                FinishModule(ModulePayOutcome.AlreadyActive);
                break;
            case BillingErrorKind.SubscriptionInactive:
                ShowModuleStop(BillingApi.Describe(ex), T("Оплатить подписку", "Жазылууну төлөө", "Pay for the subscription", "Aboneliği öde", "Obunani to'lash"), () =>
                {
                    FinishModule(ModulePayOutcome.SubscriptionNeeded);
                    return Task.CompletedTask;
                });
                break;
            case BillingErrorKind.ModuleUnknown:
            case BillingErrorKind.NoRights:
            case BillingErrorKind.SessionExpired:
                ShowModuleStop(BillingApi.Describe(ex), null, null);
                break;
            default:
                ShowModuleStop(BillingApi.Describe(ex), RetryText(), ShowModulePreviewAsync);
                break;
        }
    }

    /// <summary>notice сервера на экране счёта — на случай, когда счёт показан сразу (прежний живой счёт), минуя расчёт.</summary>
    private void ShowModuleInvoiceExtras(BillingInvoice invoice)
    {
        _invoiceNotice.IsVisible = _module is not null && !string.IsNullOrWhiteSpace(invoice.Notice);
        _invoiceNotice.Text = _invoiceNotice.IsVisible ? invoice.Notice : "";
    }

    /// <summary>После оплаты: модули компании и платные функции перечитываются, меню и витрина пересобираются — функция открывается без перезапуска.</summary>
    private static async Task RefreshModulesAsync()
    {
        await CompanyModules.RefreshAsync(force: true).ConfigureAwait(true);
        await FuncModules.RefreshAsync(force: true).ConfigureAwait(true);
        TariffGate.RaisePacksChanged();
    }
}
