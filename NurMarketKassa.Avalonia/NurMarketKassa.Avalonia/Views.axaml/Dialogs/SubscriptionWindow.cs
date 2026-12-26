using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Billing;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-11-19 (ответ Умара 19.11, раздел 2; ТЗ «Оплата подписки клиентами через ELQR», раздел 8): окно «Подписка» — оплата подписки NurCRM магазином через ELQR (Элдик Банк).
/// Шапка: тариф и «Подписка до …» (за 7 дней и меньше — предупреждение, просрочена — красным). Выбор срока 1/3/6/12 мес. и тарифа, «Оплатить через ELQR» → счёт (строки сервера как есть,
/// итог, QR, таймер до expires_at) → опрос статуса раз в 3 с: «Ожидаем оплату…» → «Обрабатывается…» → «Оплачено ✓». Истёк / отменён / ошибка — «Создать новый счёт» (старый не переиспользуется).
/// Счёт создаётся с Idempotency-Key на попытку: повторное нажатие не плодит счета, повтор после обрыва связи — тот же ключ. «Учебная оплата (тест)» — только если config.mode == "test" и пользователь
/// владелец/админ; в боевом режиме её нет вообще. Ключ банка — только на сервере; QR-ссылки и картинки в журнал не пишутся. Одно окно на программу (WindowSingleton).
/// 2026-12-10 (ТЗ бэкенда 10.12: ELQR в бою): «Оплачено» — QR гаснет, зелёный круг с галочкой, «Подписка продлена до …», пауза 2 с и возврат на экран «Подписка» с новой датой (SubscriptionWindow.Paid.cs);
/// «Истёк» / «Не прошла» — QR бледнеет, поверх «Новый QR» / «Попробовать снова»; «Банк проверяет оплату…» с крутилкой под QR.</summary>
public sealed partial class SubscriptionWindow : Window
{
    private enum Page { Loading, NotConnected, Choose, Pay }

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private readonly IBillingApi _api;
    private readonly bool _canManage;

    private readonly TextBlock _planText = Txt("NurFontSubtitle", FontWeight.SemiBold);
    private readonly TextBlock _untilText = Txt("NurFontBody", FontWeight.SemiBold);
    private readonly TextBlock _trialNote = Txt("NurFontCaption", brush: "BrushTextSoft"); // 2026-11-21: «Мини» — 14 дней пробного при регистрации
    private readonly TextBlock _info = Txt("NurFontBody", brush: "BrushTextSoft");
    private readonly TextBlock _error = Txt("NurFontBody");
    private readonly Border _errorBox;

    private readonly StackPanel _choosePanel = new() { Spacing = 12 };
    private readonly WrapPanel _monthChips = new();
    private readonly WrapPanel _planChips = new();
    private readonly TextBlock _planLabel = Txt("NurFontCaption", FontWeight.SemiBold, "BrushTextSoft");
    private readonly TextBlock _monthLabel = Txt("NurFontCaption", FontWeight.SemiBold, "BrushTextSoft");
    private readonly TextBlock _feeNote = Txt("NurFontCaption", brush: "BrushTextSoft");
    // 2026-12-10 (ТЗ бэкенда 10.12): скидки за срок — 3 мес. −5 %, 6 мес. −10 %, 12 мес. −20 % и +1 мес. в подарок; цену срока даёт сервер (plans[].prices), прежнее «год = 10 месяцев» убрано.
    private readonly TextBlock _termNote = Txt("NurFontCaption", brush: "BrushTextSoft");
    private readonly TextBlock _extendNote = Txt("NurFontCaption", FontWeight.SemiBold, "BrushSuccess"); // «Подписка продлится на 13 мес.» в счёте
    private readonly StackPanel _history = new() { Spacing = 4 };
    /// <summary>2026-12-17 (жалоба владельца: «пункт оплаты есть, а оплатить нельзя»): когда онлайн-оплаты на сервере нет — «Как оплатить»: пояснение, «Открыть сайт nurcrm.kg», «Написать в поддержку». Реквизитов и цен не выдумываем — их знают сайт и поддержка.</summary>
    private readonly StackPanel _howToPay = new() { Spacing = 8, IsVisible = false };
    private readonly Control _historyBox;

    private readonly StackPanel _payPanel = new() { Spacing = 12, IsVisible = false };
    private readonly StackPanel _lines = new() { Spacing = 4 };
    private readonly TextBlock _amountText = Txt("NurFontTitle", FontWeight.Bold);
    private readonly Image _qrImage = new() { Width = 200, Height = 200, Stretch = Stretch.Uniform };
    private readonly Border _qrBox;
    private readonly Control _payGrid; // 2026-12-10: QR + строки счёта — гаснут при «Оплачено»
    private readonly TextBlock _timerText = Txt("NurFontBody", FontWeight.SemiBold);
    private readonly TextBlock _statusText = Txt("NurFontSubtitle", FontWeight.SemiBold);
    private readonly TextBlock _linkLost = Txt("NurFontCaption", brush: "BrushWarning");
    private readonly Button _openBank;
    private readonly Button _copyLink;
    private readonly TextBlock _copied = Txt("NurFontCaption", brush: "BrushSuccess");
    private readonly Border _testBox;

    private readonly Button _btnClose;
    private readonly Button _btnPay;
    private readonly Button _btnBack;
    private readonly Button _btnCancel;
    private readonly Button _btnNew;
    private readonly Button _btnDone; // 2026-12-10: «Готово» на экране «Оплачено» — закрыть паузу сразу

    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _clockTick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<int, Button> _monthButtons = new();
    private readonly Dictionary<string, Button> _planButtons = new(StringComparer.OrdinalIgnoreCase);

    private Page _page = Page.Loading;
    private BillingConfig? _config;
    private BillingInvoice? _invoice;
    private string? _qrLink;
    private Bitmap? _qrBitmap;
    private DateTimeOffset? _validUntil;
    private int _months = 1;
    private string? _planCode;
    private string? _attemptKey;
    /// <summary>2026-12-10 (аудит 10.12, дыра 9): срок и тариф, для которых выдан ключ попытки. Сменили срок или тариф после обрыва связи — ключ новый, иначе сервер вернул бы счёт на прежний срок.</summary>
    private string? _attemptKeyFor;
    private bool _creating;
    private bool _polling;
    private bool _linkWasLost;
    private bool _closing;
    private bool _paidHandled;
    private bool _cancelSent;
    private int _loadStarted;

    /// <summary>Часы (для проверок таймера без ожидания).</summary>
    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.Now;

    /// <summary>Что сделать после «Оплачено ✓»: обновить профиль компании и срок в шапке кассы. По умолчанию — CompanyInfoService.RefreshAsync (ошибки не мешают окну).</summary>
    public Func<Task>? AfterPaid { get; set; }

    // ── Для проверок ─────────────────────────────────────────────────────────────
    public string StatusText => _statusText.Text ?? "";
    public string? ErrorText => _errorBox.IsVisible ? _error.Text : null;
    public string UntilText => _untilText.Text ?? "";
    public string TimerText => _timerText.Text ?? "";
    public string AmountText => _amountText.Text ?? "";
    public bool IsPayPage => _page == Page.Pay;
    public bool IsNotConnected => _page == Page.NotConnected;
    public bool IsChoosePage => _page == Page.Choose;
    public bool PayEnabled => _btnPay.IsVisible && _btnPay.IsEnabled;
    public bool HasQr => _qrBox.IsVisible && _qrBitmap is not null && !_doneActive; // 2026-12-10: после «Оплачено» QR не считается
    public bool TestPayVisible => _testBox.IsVisible;
    public bool OpenBankVisible => _openBank.IsVisible;
    public bool CopyLinkVisible => _copyLink.IsVisible;
    public bool NewInvoiceVisible => _btnNew.IsVisible;
    public string? InvoiceId => _invoice?.InvoiceId;
    public IReadOnlyList<(string Title, string Amount)> LineTexts => _lines.Children.OfType<Grid>().Select(g => (((TextBlock)g.Children[0]).Text ?? "", ((TextBlock)g.Children[1]).Text ?? "")).ToList();
    public int HistoryRows => _history.Children.OfType<Grid>().Count();
    public bool ChooseMonthsVisible => _monthButtons.Count > 0 && _monthChips.IsVisible;
    public Task CreateForTestAsync() => CreateInvoiceAsync();
    public Task PollForTestAsync() => PollOnceAsync();
    public Task BackForTestAsync() => BackAsync(close: false);
    public Task CancelForTestAsync() => BackAsync(close: true);
    public Task TestPayForTestAsync(string result) => TestPayAsync(result);
    public Task TickForTestAsync() => OnClockTickAsync();
    public void SetMonths(int months) { _months = months; RefreshChips(); }
    public int SelectedMonths => _months;
    /// <summary>Подпись срока на кнопке (две строки: «3 мес. · −5 %» и цена) — как её видит владелец.</summary>
    public string TermChipText(int months) => _monthButtons.TryGetValue(months, out var b) ? b.Content?.ToString() ?? "" : "";
    public string TermNoteText => _termNote.IsVisible ? _termNote.Text ?? "" : "";
    public string FeeNoteText => _feeNote.Text ?? "";
    public string ExtendNoteText => _extendNote.IsVisible ? _extendNote.Text ?? "" : "";
    public string PlanChipText(string code) => _planButtons.TryGetValue(code, out var b) ? b.Content?.ToString() ?? "" : "";
    public void SetPlan(string? code) { _planCode = code; RefreshChips(); }
    public IReadOnlyList<int> MonthChoices => _monthButtons.Keys.OrderBy(x => x).ToList();

    private static TextBlock Txt(string size, FontWeight? weight = null, string brush = "BrushText")
    {
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap };
        t.Bind(TextBlock.FontSizeProperty, t.GetResourceObservable(size));
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(brush));
        if (weight is { } w)
            t.FontWeight = w;
        return t;
    }

    private static void Paint(TextBlock t, string brush) => t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(brush));

    private static string M(decimal value)
    {
        var a = MoneyText.Amount(value);
        if (a.EndsWith(",00", StringComparison.Ordinal))
            a = a[..^3];
        return a + " " + MoneyText.Currency;
    }

    /// <summary>Окно «Подписка» показывается только при признаке billing_elqr и роли владельца/админа (и не в автономном режиме). Кассир видит только «Подписка до …» в Настройках → Аккаунт.</summary>
    public static bool CanOffer()
    {
        try
        {
            if (App.GetRequiredService<NurMarketKassa.Core.Contracts.IAutonomousAuthService>().IsCurrentSessionAutonomous)
                return false;
            return BillingAccess.ShouldOffer(BillingAccess.FeatureOn(), IsOwnerOrAdmin());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    internal static bool IsOwnerOrAdmin() // 2026-12-17: нужен и SubscriptionPayment (пункт «Оплата тарифа» в меню кассы и владельца)
    {
        try
        {
            return PermissionService.IsOwnerOrAdmin(App.GetRequiredService<IAuthApiService>().UserPayload);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>Открыть окно или вывести открытое вперёд (одно на программу).</summary>
    public static SubscriptionWindow ShowOrActivate(Window? owner) =>
        WindowSingleton.ShowOnce(owner, () =>
        {
            try
            {
                if (TariffApi.CachedCatalog is null)
                    _ = App.GetRequiredService<TariffApi>().GetCatalogAsync().ContinueWith(_ => { }, TaskScheduler.Default); // для подписи «14 дней пробного» у «Мини»
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Подписка: каталог тарифов не подгружен: {ex.Message}", "DEBUG");
            }
            return new SubscriptionWindow(App.GetRequiredService<BillingApi>(), IsOwnerOrAdmin());
        });

    public SubscriptionWindow(IBillingApi api, bool canManage) : this(api, canManage, null)
    {
    }

    /// <summary>2026-12-13: <paramref name="module"/> != null — то же окно ведёт оплату платного модуля Маркетплейса по QR (SubscriptionWindow.Module.cs): расчёт, счёт kind=modules, тот же опрос и «Оплачено».</summary>
    public SubscriptionWindow(IBillingApi api, bool canManage, ModulePayRequest? module)
    {
        _api = api;
        _canManage = canManage;
        _module = module;
        Title = module is null ? T("Подписка", "Жазылуу", "Subscription", "Abonelik", "Obuna") : ModuleWindowTitle();
        SectionCards.AsModal(this, 672);

        _errorBox = SectionCards.ErrorBox(this, _error);
        _error.IsVisible = false;
        _info.Text = T("Загрузка…", "Жүктөлүүдө…", "Loading…", "Yükleniyor…", "Yuklanmoqda…");
        _planLabel.Text = T("Тариф", "Тариф", "Plan", "Tarife", "Tarif");
        _monthLabel.Text = T("Срок подписки", "Жазылуу мөөнөтү", "Subscription term", "Abonelik süresi", "Obuna muddati");
        _qrBox = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(12), Padding = new Thickness(8), Child = _qrImage, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsVisible = false };

        _openBank = SectionCards.Secondary(T("Открыть в приложении банка", "Банк тиркемесинде ачуу", "Open in the bank app", "Banka uygulamasında aç", "Bank ilovasida ochish"));
        _openBank.IsVisible = false;
        _openBank.Click += (_, _) =>
        {
            if (!PlatformLauncher.OpenUrl(_qrLink))
                ShowError(T("Не удалось открыть приложение банка — отсканируйте QR или скопируйте ссылку.", "Банк тиркемесин ачуу мүмкүн болгон жок — QR сканерлеңиз же шилтемени көчүрүңүз.",
                    "Could not open the bank app — scan the QR or copy the link.", "Banka uygulaması açılamadı — QR'ı tarayın veya bağlantıyı kopyalayın.", "Bank ilovasini ochib bo'lmadi — QR ni skanerlang yoki havolani nusxalang."));
        };
        _copyLink = SectionCards.Secondary(T("Скопировать ссылку", "Шилтемени көчүрүү", "Copy link", "Bağlantıyı kopyala", "Havolani nusxalash"));
        _copyLink.IsVisible = false;
        _copyLink.Click += async (_, _) => await CopyLinkAsync().ConfigureAwait(true);

        _testBox = BuildTestBox();
        _testBox.IsVisible = false;

        _btnClose = SectionCards.Cancel(T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        _btnClose.Click += (_, _) => Close();
        _btnPay = SectionCards.Primary(T("Оплатить через ELQR", "ELQR аркылуу төлөө", "Pay with ELQR", "ELQR ile öde", "ELQR orqali to'lash"));
        _btnPay.IsVisible = false;
        _btnPay.Click += async (_, _) => await CreateInvoiceAsync().ConfigureAwait(true);
        _btnBack = SectionCards.Secondary(T("Назад", "Артка", "Back", "Geri", "Orqaga"));
        _btnBack.IsVisible = false;
        _btnBack.Click += async (_, _) => await BackAsync(close: false).ConfigureAwait(true);
        _btnCancel = SectionCards.Cancel(T("Отменить", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"));
        _btnCancel.IsVisible = false;
        _btnCancel.IsCancel = false;
        _btnCancel.Click += async (_, _) => await BackAsync(close: true).ConfigureAwait(true);
        _btnNew = SectionCards.Primary(T("Новый QR", "Жаңы QR", "New QR", "Yeni QR", "Yangi QR")); // 2026-12-10: поверх бледного QR (истёк / не прошла); сразу создаёт новый счёт
        _btnNew.IsVisible = false;
        _btnNew.Click += async (_, _) => await NewQrAsync().ConfigureAwait(true);
        _btnDone = SectionCards.Primary(T("Готово", "Даяр", "Done", "Tamam", "Tayyor"));
        _btnDone.IsVisible = false;
        _btnDone.Click += (_, _) => SkipPaid();
        BuildPaidParts();

        // История платежей: список счетов (дата, срок, сумма, статус).
        var historyTitle = Txt("NurFontBody", FontWeight.SemiBold);
        historyTitle.Text = T("История платежей", "Төлөмдөр тарыхы", "Payment history", "Ödeme geçmişi", "To'lovlar tarixi");
        // 2026-12-26 (К8): суммы прошлых счетов — итог с комиссией банка по ценам на день счёта, поэтому могут отличаться от сегодняшних цен выше.
        var historyNote = Txt("NurFontCaption", brush: "BrushTextSoft");
        historyNote.TextWrapping = TextWrapping.Wrap;
        historyNote.Text = T("Сумма счёта — с комиссией банка, по цене на день счёта.", "Эсептин суммасы — банктын комиссиясы менен, эсеп күнүндөгү баа боюнча.",
            "Invoice total includes the bank fee, at the price on the invoice date.", "Fatura tutarı banka komisyonu dahil, fatura tarihindeki fiyatla.", "Hisob summasi — bank komissiyasi bilan, hisob kunidagi narx bo'yicha.");
        _historyBox = SectionCards.Group(this, new StackPanel { Spacing = 6, Children = { historyTitle, historyNote, _history } });
        _historyBox.IsVisible = false;

        BuildHowToPay();
        _choosePanel.Children.Add(_planLabel);
        _choosePanel.Children.Add(_planChips);
        _choosePanel.Children.Add(_monthLabel);
        _choosePanel.Children.Add(_monthChips);
        _choosePanel.Children.Add(_termNote);
        _choosePanel.Children.Add(_feeNote);
        _choosePanel.Children.Add(_historyBox);
        _choosePanel.IsVisible = false;
        if (_module is not null)
            BuildModulePanel(); // 2026-12-13: вместо выбора срока и тарифа — расчёт модуля

        // Экран оплаты: слева QR, справа строки счёта, итог, таймер и статус.
        var right = new StackPanel { Spacing = 8 };
        right.Children.Add(_lines);
        right.Children.Add(_amountText);
        right.Children.Add(_extendNote);
        _invoiceNotice.IsVisible = false;
        right.Children.Add(_invoiceNotice);
        right.Children.Add(_timerText);
        right.Children.Add(_statusText);
        right.Children.Add(_linkLost);
        _qrHost.Children.Add(_qrBox);
        _qrHost.Children.Add(_qrOverlay);
        var qrColumn = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 16, 0), Children = { _qrHost, _processingRow } };
        var payGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        payGrid.Children.Add(qrColumn);
        Grid.SetColumn(right, 1);
        payGrid.Children.Add(right);
        _payGrid = payGrid;
        var linkRow = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new Control[] { _openBank, _copyLink })
        {
            b.Margin = new Thickness(0, 0, 8, 8);
            linkRow.Children.Add(b);
        }
        _payPanel.Children.Add(payGrid);
        _payPanel.Children.Add(_donePanel);
        _payPanel.Children.Add(linkRow);
        _payPanel.Children.Add(_copied);
        _payPanel.Children.Add(_testBox);

        var header = new StackPanel { Spacing = 2, Children = { _planText, _untilText, _trialNote } };
        _trialNote.IsVisible = false;
        var headerBox = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10), Child = header };
        headerBox.Bind(Border.BackgroundProperty, headerBox.GetResourceObservable("BrushPanelSoft"));

        Content = SectionCards.Shell(Title, null,
            new StackPanel { Spacing = 12, Children = { headerBox, _info, _howToPay, _errorBox, _choosePanel, _payPanel } },
            SectionCards.Buttons(_btnClose, _btnCancel, _btnBack, _btnDone, _btnPay));

        _poll.Tick += async (_, _) => await PollOnceAsync().ConfigureAwait(true);
        _clockTick.Tick += async (_, _) => await OnClockTickAsync().ConfigureAwait(true);
        Opened += async (_, _) => await LoadAsync().ConfigureAwait(true);
        Closed += (_, _) => OnClosed();
        RenderHeader();
    }

    /// <summary>2026-12-17: блок «Как оплатить» на странице «оплата не подключена»: сайт личного кабинета (тот же адрес, что в окне «Тариф» и на экране входа) и обращение в поддержку.</summary>
    private void BuildHowToPay()
    {
        var text = Txt("NurFontBody", brush: "BrushTextSoft");
        text.Text = T("Пока оплата в приложении не подключена, продлите тариф в личном кабинете на сайте nurcrm.kg или напишите в поддержку — подскажут, как оплатить.",
            "Колдонмодо төлөө кошулганга чейин, тарифти nurcrm.kg сайтындагы жеке кабинетте узартыңыз же колдоого жазыңыз — кантип төлөөнү айтып беришет.",
            "Until payment in the app is connected, renew the plan in your account on nurcrm.kg or contact support — they will tell you how to pay.",
            "Uygulamada ödeme bağlanana kadar tarifeyi nurcrm.kg sitesindeki hesabınızdan yenileyin veya destekle iletişime geçin — nasıl ödeneceğini söylerler.",
            "Ilovada to'lov ulanmaguncha tarifni nurcrm.kg saytidagi kabinetda uzaytiring yoki yordamga yozing — qanday to'lashni aytib berishadi.");
        var site = SectionCards.Primary(T("Открыть сайт nurcrm.kg", "nurcrm.kg сайтын ачуу", "Open nurcrm.kg", "nurcrm.kg sitesini aç", "nurcrm.kg saytini ochish"));
        site.Click += (_, _) =>
        {
            if (!PlatformLauncher.OpenUrl(PlanBlockPrompt.AccountUrl))
                ShowError(T("Не удалось открыть сайт — откройте nurcrm.kg в браузере.", "Сайтты ачуу мүмкүн болгон жок — nurcrm.kg баракчасын серепчиден ачыңыз.",
                    "Could not open the site — open nurcrm.kg in your browser.", "Site açılamadı — nurcrm.kg adresini tarayıcıda açın.", "Saytni ochib bo'lmadi — nurcrm.kg ni brauzerda oching."));
        };
        var support = SectionCards.Secondary(T("Написать в поддержку", "Колдоого жазуу", "Contact support", "Destek ile iletişim", "Yordamga yozish"));
        support.Click += async (_, _) =>
        {
            try
            {
                await SupportRequestWindow.ShowAsync(this, "оплата тарифа", T("Хочу оплатить тариф NurCRM — подскажите, как.", "NurCRM тарифин төлөгүм келет — кантип экенин айтыңыз.",
                    "I want to pay for the NurCRM plan — please tell me how.", "NurCRM tarifesini ödemek istiyorum — nasıl yapacağımı söyleyin.", "NurCRM tarifini to'lamoqchiman — qanday qilishni ayting.")).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Подписка: обращение в поддержку не открылось: {ex.GetType().Name}", "WARNING");
            }
        };
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new Control[] { site, support })
        {
            b.Margin = new Thickness(0, 0, 8, 8);
            buttons.Children.Add(b);
        }
        _howToPay.Children.Add(text);
        _howToPay.Children.Add(buttons);
    }

    // ── Шапка ──────────────────────────────────────────────────────────────────

    private static string PlanTitle(string? code, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name))
            return name!;
        return (code ?? "").ToLowerInvariant() switch
        {
            "start" => T("Старт", "Старт", "Start", "Start", "Start"),
            "standard" => T("Стандарт", "Стандарт", "Standard", "Standart", "Standart"),
            "custom" => T("Своё", "Өзүмдүкү", "Custom", "Özel", "O'zimniki"),
            "mini" => T("Мини", "Мини", "Mini", "Mini", "Mini"),
            "" => "",
            _ => code!,
        };
    }

    private void RenderHeader()
    {
        var company = CompanyInfoService.LastCompany;
        var planName = _config?.CurrentPlanName
            ?? _config?.Plans.FirstOrDefault(p => string.Equals(p.Code, _config.CurrentPlan, StringComparison.OrdinalIgnoreCase))?.Name;
        var title = PlanTitle(_config?.CurrentPlan, planName);
        if (string.IsNullOrWhiteSpace(title))
            title = company?.SubscriptionPlanName ?? "";
        _planText.Text = string.IsNullOrWhiteSpace(title) ? T("Подписка NurCRM", "NurCRM жазылуусу", "NurCRM subscription", "NurCRM aboneliği", "NurCRM obunasi")
            : T("Тариф: ", "Тариф: ", "Plan: ", "Tarife: ", "Tarif: ") + title;
        if (_module is not null)
            _planText.Text = ModuleHeaderText(); // 2026-12-13: в шапке — модуль, который оплачивается; «Подписка до …» остаётся ниже

        // 2026-11-21 (ответ Умара 21.11): «Мини» — 14 дней пробного при регистрации (public/tariffs trial_days) — рядом с тарифом.
        _trialNote.IsVisible = false;
        if (string.Equals(_config?.CurrentPlan, "mini", StringComparison.OrdinalIgnoreCase) && TariffApi.CachedCatalog?.Plan("mini")?.TrialDays is { } trialDays)
        {
            _trialNote.Text = T($"Пробный период «Мини» при регистрации — {trialDays} дн.", $"«Мини» катталууда сыноо мөөнөтү — {trialDays} күн", $"“Mini” trial at sign-up — {trialDays} days", $"«Mini» kayıtta deneme süresi — {trialDays} gün", $"«Mini» ro'yxatdan o'tishda sinov muddati — {trialDays} kun");
            _trialNote.IsVisible = true;
        }

        var until = _validUntil ?? _config?.ValidUntil;
        if (until is null && company?.EndDate is { } raw && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed))
            until = parsed;
        if (until is null)
        {
            _untilText.Text = T("Срок подписки не указан", "Жазылуу мөөнөтү көрсөтүлгөн эмес", "Subscription end date not specified", "Abonelik bitiş tarihi belirtilmedi", "Obuna tugash sanasi ko'rsatilmagan");
            Paint(_untilText, "BrushTextSoft");
            return;
        }

        var now = Clock();
        var days = BillingAccess.DaysLeft(until, now) ?? 0;
        var state = BillingAccess.ExpiryState(until, now);
        var day = BillingAccess.Day(until.Value);
        var text = T($"Подписка до {day}", $"Жазылуу {day} чейин", $"Subscription until {day}", $"Abonelik bitişi: {day}", $"Obuna {day} gacha");
        if (state == BillingExpiry.Expired)
        {
            text += " — " + T("просрочена", "мөөнөтү бүттү", "expired", "süresi doldu", "muddati tugagan");
            Paint(_untilText, "BrushDanger");
        }
        else if (state == BillingExpiry.Soon)
        {
            text += " (" + (days == 0 ? T("сегодня", "бүгүн", "today", "bugün", "bugun") : T($"осталось {days} дн.", $"{days} күн калды", $"{days} days left", $"{days} gün kaldı", $"{days} kun qoldi")) + ")";
            Paint(_untilText, "BrushWarning");
        }
        else
            Paint(_untilText, "BrushText");
        _untilText.Text = text;
    }

    // ── Показ страниц ──────────────────────────────────────────────────────────────

    private void ShowError(string? text)
    {
        _error.Text = text ?? "";
        _error.IsVisible = !string.IsNullOrWhiteSpace(text);
    }

    private void SetPage(Page page)
    {
        _page = page;
        _choosePanel.IsVisible = page == Page.Choose;
        _payPanel.IsVisible = page == Page.Pay;
        _info.IsVisible = page is Page.Loading or Page.NotConnected;
        _howToPay.IsVisible = page == Page.NotConnected && _canManage && _module is null; // 2026-12-17: «как оплатить» — владельцу/админу, когда оплата в приложении не подключена
        _btnPay.IsVisible = page == Page.Choose && _canManage;
        _btnPay.IsEnabled = !_creating;
        _btnClose.IsVisible = (page != Page.Pay || (_invoice?.Status == BillingStatus.Paid)) && !_doneActive;
        _btnClose.IsCancel = _btnClose.IsVisible;
        _btnDone.IsVisible = _doneActive && page == Page.Pay; // 2026-12-10: пока идёт «Оплачено» — «Готово» вместо «Закрыть»
        _btnDone.IsCancel = _btnDone.IsVisible;
        var payOpen = page == Page.Pay && _invoice is { IsFinal: false };
        _btnCancel.IsVisible = payOpen;
        _btnCancel.IsCancel = payOpen;
        var final = page == Page.Pay && _invoice is { IsFinal: true };
        _btnBack.IsVisible = payOpen || (final && _invoice!.Status != BillingStatus.Paid);
        _btnNew.IsVisible = final && _invoice!.Status != BillingStatus.Paid && _canManage;
    }

    /// <summary>Загрузка настроек оплаты. Для тестов — вызывается и вручную; повторный вызов ничего не делает.</summary>
    public async Task LoadAsync()
    {
        if (Interlocked.Exchange(ref _loadStarted, 1) != 0)
            return;
        await ReloadConfigAsync().ConfigureAwait(true);
    }

    private async Task ReloadConfigAsync()
    {
        ShowError(null);
        try
        {
            _config = await _api.GetConfigAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailure("Подписка: настройки оплаты не получены", ex);
            if (_module is not null)
            {
                ModuleConfigFailed(ex);
                RenderHeader();
                return;
            }
            if (BillingApi.Classify(ex).Kind == BillingErrorKind.Unavailable)
                ShowNotConnected();
            else
            {
                _info.Text = BillingApi.Describe(ex);
                SetPage(Page.Loading);
                _btnClose.IsVisible = true;
            }
            RenderHeader();
            return;
        }

        _validUntil = _config.ValidUntil ?? _validUntil;
        RenderHeader();
        if (!BillingAccess.CanPay(true, _config))
        {
            if (_module is not null)
                FinishModule(ModulePayOutcome.Fallback); // оплата не подключена — прежний путь через поддержку
            else
                ShowNotConnected();
            return;
        }
        if (_module is not null)
        {
            ShowChoose();
            return;
        }

        if (_config.CurrentPlan is { } cur && (_planCode is null || _config.Plans.All(p => !string.Equals(p.Code, _planCode, StringComparison.OrdinalIgnoreCase))))
            _planCode = _config.Plans.Any(p => string.Equals(p.Code, cur, StringComparison.OrdinalIgnoreCase)) ? cur : _config.Plans.FirstOrDefault()?.Code;
        else if (_planCode is null)
            _planCode = _config.Plans.FirstOrDefault()?.Code;
        var terms = _config.TermsFor(_planCode);
        if (!terms.Contains(_months))
            _months = terms[0]; // 2026-12-10: срок — только из тех, что сервер дал с ценой (без prices — один месяц)
        BuildChips();
        RefreshChips();
        ShowChoose();
    }

    private void ShowNotConnected()
    {
        _info.Text = BillingApi.NotConnectedText();
        SetPage(Page.NotConnected);
    }

    private void ShowChoose()
    {
        StopTimers();
        ResetPaidVisuals();
        _invoice = null;
        _qrLink = null;
        SetQr(null);
        ShowError(null);
        _paidHandled = false;
        _cancelSent = false;
        _copied.Text = "";
        if (!_canManage)
        {
            _info.Text = T("Оплату подписки выполняет владелец или администратор компании. Здесь видно только, до какого числа подписка действует.",
                "Жазылуунун акысын компаниянын ээси же администратору төлөйт. Бул жерде жазылуу качанга чейин иштээри гана көрүнөт.",
                "The subscription is paid by the company owner or administrator. Here you can only see the date it is valid until.",
                "Aboneliği şirket sahibi veya yönetici öder. Burada yalnızca aboneliğin geçerlilik tarihi görünür.",
                "Obunani kompaniya egasi yoki administrator to'laydi. Bu yerda faqat obuna qaysi sanagacha amal qilishi ko'rinadi.");
            if (_module is not null)
                _info.Text = ModuleOwnerOnlyText();
            SetPage(Page.NotConnected);
            _info.IsVisible = true;
            return;
        }

        if (_module is not null)
        {
            _previewTask = ShowModulePreviewAsync(); // 2026-12-13: расчёт модуля (сумма, строки, «действует до», notice)
            return;
        }
        SetPage(Page.Choose);
        _ = LoadHistoryAsync();
    }

    private void BuildChips()
    {
        BuildTermChips();

        _planChips.Children.Clear();
        _planButtons.Clear();
        var showPlans = _config.Plans.Count > 1;
        _planChips.IsVisible = showPlans;
        _planLabel.IsVisible = showPlans;
        if (showPlans)
            foreach (var plan in _config.Plans)
            {
                var code = plan.Code;
                var label = PlanChipLabel(plan);
                var b = UiKit.Chip(this, label, string.Equals(code, _planCode, StringComparison.OrdinalIgnoreCase));
                b.Margin = new Thickness(0, 0, 8, 8);
                SquareChip(b);
                b.Click += (_, _) => { _planCode = code; RefreshChips(); };
                _planButtons[code] = b;
                _planChips.Children.Add(b);
            }

    }

    /// <summary>2026-12-10: кнопки сроков для выбранного тарифа — «3 мес. · −5 %» и цена срока от сервера (plans[].prices, без комиссии банка). Без prices — одна кнопка «1 мес.».</summary>
    private void BuildTermChips()
    {
        _monthChips.Children.Clear();
        _monthButtons.Clear();
        foreach (var n in _config!.TermsFor(_planCode))
        {
            var count = n;
            var b = UiKit.Chip(this, TermChipLabel(count), count == _months);
            b.Margin = new Thickness(0, 0, 8, 8);
            b.MinWidth = 120;
            b.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
            SquareChip(b);
            b.Click += (_, _) => { _months = count; RefreshChips(); };
            _monthButtons[n] = b;
            _monthChips.Children.Add(b);
        }
    }

    private static string MonthsText(int n) => T($"{n} мес.", $"{n} ай", $"{n} mo.", $"{n} ay", $"{n} oy");

    // 2026-12-11: через общий форматтер MoneyText (тест NumberFormatRatchet: новые форматы мимо него запрещены); дробная скидка — с запятой, как остальные числа.
    private static string PercentText(decimal percent) => "−" + MoneyText.Weight(percent, "0.##") + " %";

    private string TermChipLabel(int months)
    {
        var head = MonthsText(months);
        if (_config!.DiscountPercent(months) is > 0 and var d)
            head += " · " + PercentText(d);
        return _config.TermPrice(_planCode, months) is { } price ? head + "\n" + M(price) : head;
    }

    /// <summary>Плашка скидки срока («−20 % и +1 мес. в подарок») — текст из данных сервера.</summary>
    private static string DiscountBadge(decimal percent, int gift)
    {
        if (percent > 0 && gift > 0)
            return T($"{PercentText(percent)} и +{gift} мес. в подарок", $"{PercentText(percent)} жана +{gift} ай белек", $"{PercentText(percent)} and +{gift} mo. as a gift", $"{PercentText(percent)} ve +{gift} ay hediye", $"{PercentText(percent)} va +{gift} oy sovg'a");
        if (percent > 0)
            return PercentText(percent);
        return gift > 0 ? T($"+{gift} мес. в подарок", $"+{gift} ай белек", $"+{gift} mo. as a gift", $"+{gift} ay hediye", $"+{gift} oy sovg'a") : "";
    }

    /// <summary>Строки под сроками: скидка/подарок выбранного срока и «К оплате: цена срока + комиссия банка = итог» (итог по счёту сервер подтвердит на следующем шаге).</summary>
    private void RefreshTermNotes()
    {
        if (_config is not { } cfg)
            return;
        var percent = cfg.DiscountPercent(_months);
        var gift = cfg.GiftFor(_months);
        var badge = DiscountBadge(percent, gift);
        _termNote.IsVisible = badge.Length > 0;
        _termNote.Text = badge.Length == 0 ? "" : gift > 0
            ? T($"Скидка за срок: {badge}. Подписка продлится на {_months + gift} мес.", $"Мөөнөт үчүн арзандатуу: {badge}. Жазылуу {_months + gift} айга узартылат.", $"Term discount: {badge}. The subscription will be extended by {_months + gift} months.",
                $"Süre indirimi: {badge}. Abonelik {_months + gift} ay uzatılır.", $"Muddat chegirmasi: {badge}. Obuna {_months + gift} oyga uzaytiriladi.")
            : T($"Скидка за срок: {badge}.", $"Мөөнөт үчүн арзандатуу: {badge}.", $"Term discount: {badge}.", $"Süre indirimi: {badge}.", $"Muddat chegirmasi: {badge}.");
        if (cfg.TermPrice(_planCode, _months) is { } price)
            _feeNote.Text = T($"К оплате: {M(price)} + комиссия банка {M(cfg.BankFee)} (её платит клиент, один раз на счёт) = {M(price + cfg.BankFee)}. Точный итог сервер покажет на следующем шаге.",
                $"Төлөм: {M(price)} + банктын комиссиясы {M(cfg.BankFee)} (аны кардар төлөйт, бир эсепке бир жолу) = {M(price + cfg.BankFee)}. Так жыйынтыкты сервер кийинки кадамда көрсөтөт.",
                $"To pay: {M(price)} + bank fee {M(cfg.BankFee)} (paid by the customer, once per invoice) = {M(price + cfg.BankFee)}. The server shows the exact total on the next step.",
                $"Ödenecek tutar: {M(price)} + banka komisyonu {M(cfg.BankFee)} (müşteri öder, fatura başına bir kez) = {M(price + cfg.BankFee)}. Kesin toplamı sunucu sonraki adımda gösterir.",
                $"To'lov: {M(price)} + bank komissiyasi {M(cfg.BankFee)} (uni mijoz to'laydi, har bir hisobga bir marta) = {M(price + cfg.BankFee)}. Aniq jami summani server keyingi bosqichda ko'rsatadi.");
        else
            _feeNote.Text = T($"К оплате — цена тарифа за выбранный срок плюс комиссия банка {M(cfg.BankFee)}. Точный итог сервер покажет на следующем шаге.",
                $"Төлөм — тандалган мөөнөткө тарифтин баасы жана банктын комиссиясы {M(cfg.BankFee)}. Так жыйынтыкты сервер кийинки кадамда көрсөтөт.",
                $"To pay: the plan price for the chosen term plus the bank fee of {M(cfg.BankFee)}. The server shows the exact total on the next step.",
                $"Ödenecek tutar: seçilen süre için tarife fiyatı artı {M(cfg.BankFee)} banka komisyonu. Kesin toplamı sunucu sonraki adımda gösterir.",
                $"To'lov: tanlangan muddat uchun tarif narxi va bank komissiyasi {M(cfg.BankFee)}. Aniq jami summani server keyingi bosqichda ko'rsatadi.");
    }

    /// <summary>Подпись тарифа: название и цена месяца С СЕРВЕРА (price_month).</summary>
    private string PlanChipLabel(BillingPlanOption plan)
    {
        var title = PlanTitle(plan.Code, plan.Name);
        return title + (plan.PriceMonth > 0 ? " · " + M(plan.PriceMonth) + " " + T("/ мес.", "/ ай", "/ mo.", "/ ay", "/ oy") : "");
    }

    /// <summary>2026-11-21 (обход кассы, № 26): тариф, срок и способ оплаты — не «пилюли» (радиус 20), а тот же радиус кнопок темы, что у остальных кнопок окна и кассы.</summary>
    private static void SquareChip(Button b)
    {
        if (Application.Current is { } app && app.TryFindResource("NurRadiusControl", app.ActualThemeVariant, out var r) && r is CornerRadius radius)
            b.CornerRadius = radius;
    }

    private void RefreshChips()
    {
        if (_config is { } cfg)
        {
            var terms = cfg.TermsFor(_planCode);
            if (!terms.Contains(_months))
                _months = terms[0];
            if (!terms.SequenceEqual(_monthButtons.Keys.OrderBy(x => x)))
                BuildTermChips(); // у другого тарифа другой набор сроков/цен
            foreach (var (n, b) in _monthButtons)
                b.Content = TermChipLabel(n);
            foreach (var plan in cfg.Plans)
                if (_planButtons.TryGetValue(plan.Code, out var pb))
                    pb.Content = PlanChipLabel(plan);
        }
        foreach (var (n, b) in _monthButtons)
        {
            UiKit.SetActive(b, n == _months);
            Avalonia.Automation.AutomationProperties.SetName(b, (b.Content?.ToString() ?? "").Replace("\n", ", "));
        }
        _monthLabel.IsVisible = _monthButtons.Count > 1; // один месяц — выбирать нечего
        _monthChips.IsVisible = _monthButtons.Count > 1;
        foreach (var (code, b) in _planButtons)
            UiKit.SetActive(b, string.Equals(code, _planCode, StringComparison.OrdinalIgnoreCase));
        RefreshTermNotes();
    }

    // ── История ───────────────────────────────────────────────────────────────────

    private static string StatusLabel(BillingStatus s) => s switch
    {
        BillingStatus.Pending => T("Ждёт оплаты", "Төлөмдү күтүүдө", "Awaiting payment", "Ödeme bekliyor", "To'lov kutilmoqda"),
        BillingStatus.Processing => T("Обрабатывается", "Иштелүүдө", "Processing", "İşleniyor", "Qayta ishlanmoqda"),
        BillingStatus.Paid => T("Оплачено", "Төлөндү", "Paid", "Ödendi", "To'landi"),
        BillingStatus.Expired => T("Истёк", "Мөөнөтү өттү", "Expired", "Süresi doldu", "Muddati tugadi"),
        BillingStatus.Cancelled => T("Отменён", "Жокко чыгарылды", "Cancelled", "İptal edildi", "Bekor qilindi"),
        BillingStatus.Error => T("Ошибка", "Ката", "Error", "Hata", "Xato"),
        _ => "—",
    };

    private async Task LoadHistoryAsync()
    {
        try
        {
            var list = await _api.ListInvoicesAsync().ConfigureAwait(true);
            _history.Children.Clear();
            var rows = list.Where(i => !i.IsModules && (i.Months > 0 || i.Amount > 0)).OrderByDescending(i => i.CreatedAt ?? DateTimeOffset.MinValue).Take(8).ToList();
            if (rows.Count == 0)
            {
                var none = Txt("NurFontCaption", brush: "BrushTextSoft");
                none.Text = T("Платежей пока не было.", "Төлөмдөр азырынча болгон жок.", "No payments yet.", "Henüz ödeme yok.", "Hozircha to'lovlar bo'lmagan.");
                _history.Children.Add(none);
            }

            foreach (var inv in rows)
            {
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
                var left = Txt("NurFontCaption");
                // 2026-12-26 (живая проверка кассы, К8): в истории суммы 3 486 / 10 290 не сходились с ценами выше (3 600 + 30, 10 260) — это прошлые счета: итог сервера
                // с комиссией банка по ценам и тарифу на момент счёта. Теперь в строке виден тариф счёта, а под заголовком — пояснение; суммы по-прежнему только с сервера.
                left.Text = (inv.CreatedAt is { } d ? d.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : "—")
                    + (string.IsNullOrWhiteSpace(inv.PlanName) ? "" : " · " + inv.PlanName.Trim())
                    + " · " + T($"{inv.Months} мес.", $"{inv.Months} ай", $"{inv.Months} mo.", $"{inv.Months} ay", $"{inv.Months} oy");
                left.TextTrimming = TextTrimming.CharacterEllipsis;
                ToolTip.SetTip(left, left.Text);
                var amount = Txt("NurFontCaption", FontWeight.SemiBold);
                amount.Text = M(inv.Amount);
                amount.Margin = new Thickness(12, 0, 12, 0);
                amount.TextWrapping = TextWrapping.NoWrap;
                var status = Txt("NurFontCaption", FontWeight.SemiBold, inv.Status == BillingStatus.Paid ? "BrushSuccess" : inv.Status is BillingStatus.Error or BillingStatus.Expired ? "BrushDanger" : "BrushTextSoft");
                status.Text = StatusLabel(inv.Status);
                status.TextWrapping = TextWrapping.NoWrap;
                Grid.SetColumn(amount, 1);
                Grid.SetColumn(status, 2);
                grid.Children.Add(left);
                grid.Children.Add(amount);
                grid.Children.Add(status);
                _history.Children.Add(grid);
            }
            _historyBox.IsVisible = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailure("Подписка: история платежей не получена", ex);
            _historyBox.IsVisible = false;
        }
    }

    // ── Счёт ──────────────────────────────────────────────────────────────────────

    private async Task CreateInvoiceAsync()
    {
        if (_module is not null)
        {
            await CreateModuleInvoiceAsync().ConfigureAwait(true); // 2026-12-13: счёт на модуль — свой запрос и свой ключ попытки
            return;
        }
        if (_creating || _page != Page.Choose || !_canManage)
            return;
        _creating = true;
        _btnPay.IsEnabled = false;
        ShowError(null);
        // Один ключ на попытку: повторное нажатие или повтор после обрыва связи — тот же ключ, счёт не задваивается. Ключ сбрасывается после определённого ответа сервера.
        var attemptFor = (_planCode ?? "") + "|" + _months;
        if (_attemptKey is null || !string.Equals(_attemptKeyFor, attemptFor, StringComparison.Ordinal))
        {
            _attemptKey = Guid.NewGuid().ToString().Replace("-", ""); // 2026-11-19: без дефисов (не числовой формат для храповика)
            _attemptKeyFor = attemptFor;
        }
        try
        {
            var invoice = await _api.CreateInvoiceAsync(_months, _planCode, _attemptKey).ConfigureAwait(true); // 2026-12-10: сумму со скидкой за срок считает сервер
            _attemptKey = null;
            PosLogger.Log($"Подписка: счёт {invoice.InvoiceId} создан ({invoice.Months} мес.).", "INFO");
            ShowInvoice(invoice);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var kind = BillingApi.Classify(ex);
            if (ex is ApiException { StatusCode: < 500 } || kind.Kind == BillingErrorKind.BankUnavailable)
                _attemptKey = null; // определённый ответ сервера: следующая попытка — новый счёт
            LogFailure("Подписка: счёт не создан" + (kind.InvoiceId is { } id ? $" (счёт {id} со статусом error)" : ""), ex);
            if (kind.Kind == BillingErrorKind.Unavailable)
            {
                ShowNotConnected();
                return;
            }

            var text = BillingApi.Describe(ex);
            if (kind.Kind == BillingErrorKind.Network || (ex is ApiException { StatusCode: >= 500 } && kind.Kind != BillingErrorKind.BankUnavailable))
                text += "\n" + T("Можно нажать «Оплатить через ELQR» ещё раз — счёт не задвоится.", "«ELQR аркылуу төлөө» баскычын дагы бир жолу басса болот — эсеп эки эсе болбойт.",
                    "You can press “Pay with ELQR” again — the invoice will not be duplicated.", "«ELQR ile öde» düğmesine tekrar basabilirsiniz — fatura tekrarlanmaz.", "«ELQR orqali to'lash» tugmasini yana bosish mumkin — hisob takrorlanmaydi.");
            ShowError(text);
        }
        finally
        {
            _creating = false;
            if (_page == Page.Choose)
                _btnPay.IsEnabled = true;
        }
    }

    private void ShowInvoice(BillingInvoice invoice)
    {
        _invoice = invoice;
        _qrLink = string.IsNullOrWhiteSpace(invoice.QrLink) ? null : invoice.QrLink;
        _paidHandled = false;
        _cancelSent = false;
        _linkWasLost = false;
        _linkLost.Text = "";
        _copied.Text = "";
        ShowError(null);
        ResetPaidVisuals();
        SetQr(BillingParser.DecodeQr(invoice.QrImageBase64));

        _lines.Children.Clear();
        foreach (var line in invoice.Lines)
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
            _lines.Children.Add(grid);
        }
        _amountText.Text = T("К оплате: ", "Төлөөгө: ", "To pay: ", "Ödenecek: ", "To'lov: ") + M(invoice.Amount);
        // 2026-12-10: сервер продлевает на extend_months (у года 13 = 12 + 1 в подарок) — говорим об этом рядом с суммой; строки скидки («Скидка 20% за 12 мес.») уже в lines.
        ShowModuleInvoiceExtras(invoice);
        _extendNote.IsVisible = invoice.ExtendMonths is { } ext && ext > invoice.Months && invoice.Months > 0;
        _extendNote.Text = _extendNote.IsVisible
            ? T($"Подписка продлится на {invoice.ExtendMonths} мес. ({invoice.Months} + {invoice.ExtendMonths - invoice.Months} в подарок)", $"Жазылуу {invoice.ExtendMonths} айга узартылат ({invoice.Months} + {invoice.ExtendMonths - invoice.Months} белек)",
                $"The subscription will be extended by {invoice.ExtendMonths} months ({invoice.Months} + {invoice.ExtendMonths - invoice.Months} as a gift)", $"Abonelik {invoice.ExtendMonths} ay uzatılır ({invoice.Months} + {invoice.ExtendMonths - invoice.Months} hediye)",
                $"Obuna {invoice.ExtendMonths} oyga uzaytiriladi ({invoice.Months} + {invoice.ExtendMonths - invoice.Months} sovg'a)")
            : "";

        var canOpen = _qrLink is not null && PlatformLauncher.IsLaunchableUrl(_qrLink) && (OperatingSystem.IsAndroid() || OperatingSystem.IsWindows());
        _openBank.IsVisible = canOpen;
        _copyLink.IsVisible = _qrLink is not null;
        _testBox.IsVisible = BillingAccess.CanTestPay(_config, _canManage) && !invoice.IsFinal;

        SetPage(Page.Pay);
        ApplyStatus(invoice);
        if (!invoice.IsFinal)
        {
            _poll.Start();
            _clockTick.Start();
            UpdateTimer();
        }
    }

    private void SetQr(byte[]? png)
    {
        var old = _qrBitmap;
        _qrBitmap = null;
        if (png is { Length: > 0 })
        {
            try
            {
                using var ms = new MemoryStream(png);
                _qrBitmap = new Bitmap(ms);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or NotSupportedException)
            {
                PosLogger.Log("Подписка: картинка QR не открылась.", "WARNING");
            }
        }
        _qrImage.Source = _qrBitmap;
        _qrBox.IsVisible = _qrBitmap is not null;
        old?.Dispose();
    }

    private void ApplyStatus(BillingInvoice fresh)
    {
        // В _invoice держим последний ответ (статус, сроки); QR и ссылка банка остаются от создания счёта.
        _invoice = fresh;
        ShowError(null);
        SetProcessing(fresh.Status == BillingStatus.Processing);
        if (fresh.Status is not (BillingStatus.Expired or BillingStatus.Cancelled or BillingStatus.Error))
            ShowQrOverlay(null, null);
        switch (fresh.Status)
        {
            case BillingStatus.Pending:
            case BillingStatus.Unknown:
                _statusText.Text = T("Ожидаем оплату…", "Төлөмдү күтүп жатабыз…", "Waiting for payment…", "Ödeme bekleniyor…", "To'lov kutilmoqda…");
                Paint(_statusText, "BrushText");
                break;
            case BillingStatus.Processing:
                _statusText.Text = T("Обрабатывается…", "Иштелүүдө…", "Processing…", "İşleniyor…", "Qayta ishlanmoqda…");
                Paint(_statusText, "BrushText");
                break;
            case BillingStatus.Paid:
                OnPaid(fresh);
                break;
            case BillingStatus.Expired:
                FinishUnpaid(T("Время оплаты вышло", "Төлөө убактысы бүттү", "The payment time has run out", "Ödeme süresi doldu", "To'lov vaqti tugadi"),
                    T("Время вышло", "Убакыт бүттү", "Time is up", "Süre doldu", "Vaqt tugadi"), T("Новый QR", "Жаңы QR", "New QR", "Yeni QR", "Yangi QR"));
                break;
            case BillingStatus.Cancelled:
                FinishUnpaid(T("Счёт отменён", "Эсеп жокко чыгарылды", "The invoice was cancelled", "Fatura iptal edildi", "Hisob bekor qilindi"), PaymentFailedText(), TryAgainText());
                break;
            case BillingStatus.Error:
                FinishUnpaid(T("Оплата не прошла", "Төлөм өткөн жок", "The payment failed", "Ödeme başarısız", "To'lov o'tmadi") + (string.IsNullOrWhiteSpace(fresh.Error) ? "" : ": " + fresh.Error), PaymentFailedText(), TryAgainText());
                break;
        }
        _testBox.IsVisible = BillingAccess.CanTestPay(_config, _canManage) && !fresh.IsFinal;
        SetPage(Page.Pay);
    }

    private void FinishUnpaid(string message, string overlayText, string buttonText)
    {
        StopTimers();
        SetProcessing(false);
        _statusText.Text = message + ". " + T("Нажмите «" + buttonText + "» — старый QR использовать нельзя.", "«" + buttonText + "» баскычын басыңыз — эски QR колдонууга болбойт.", "Press “" + buttonText + "” — the old QR cannot be reused.",
            "«" + buttonText + "» düğmesine basın — eski QR yeniden kullanılamaz.", "«" + buttonText + "» tugmasini bosing — eski QR dan foydalanib bo'lmaydi.");
        Paint(_statusText, "BrushDanger");
        _timerText.Text = "";
        _linkLost.Text = "";
        _openBank.IsVisible = false;
        _copyLink.IsVisible = false;
        ShowQrOverlay(overlayText, buttonText); // 2026-12-10: QR бледнеет (0,3), поверх — сообщение и кнопка нового счёта; старый счёт не используется
    }

    private void OnPaid(BillingInvoice paid)
    {
        StopTimers(); // 2026-12-10: опрос и таймер остановлены сразу
        SetProcessing(false);
        var until = paid.ValidUntil; // дата — только из ответа счёта; нет её — анимация перечитает billing/config/
        _statusText.Text = T("Оплачено ✓", "Төлөндү ✓", "Paid ✓", "Ödendi ✓", "To'landi ✓")
            + (_module is not null ? " " + ModulePaidText()
                : until is { } u ? " " + T("Подписка продлена до ", "Жазылуу узартылды: ", "Subscription extended until ", "Abonelik şu tarihe uzatıldı: ", "Obuna quyidagi sanagacha uzaytirildi: ") + BillingAccess.Day(u) : "");
        Paint(_statusText, "BrushSuccess");
        _timerText.Text = "";
        _linkLost.Text = "";
        _openBank.IsVisible = false;
        _copyLink.IsVisible = false;
        if (until is { } v && _module is null) // 2026-12-13: у счёта модуля valid_until — не срок подписки
        {
            _validUntil = v;
            RenderHeader();
        }
        if (_paidHandled)
            return;
        _paidHandled = true;
        PosLogger.Log($"Подписка: счёт {paid.InvoiceId} оплачен.", "INFO");
        _ = RefreshCompanyAsync();
        _paidTask = RunPaidSequenceAsync(until);
    }

    private async Task RefreshCompanyAsync()
    {
        try
        {
            if (AfterPaid is { } custom)
                await custom().ConfigureAwait(true);
            else if (_module is not null)
                await RefreshModulesAsync().ConfigureAwait(true);
            else
                await CompanyInfoService.RefreshAsync(App.AuthApi).ConfigureAwait(true);
            RenderHeader();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailure("Подписка: профиль компании после оплаты не обновлён", ex);
        }
    }

    // ── Опрос и таймер ─────────────────────────────────────────────────────────────

    private void StopTimers()
    {
        _poll.Stop();
        _clockTick.Stop();
    }

    /// <summary>Один опрос статуса: раз в 3 с, пока счёт не закрыт. Потеря связи — сообщение и продолжение опроса по номеру счёта.</summary>
    public async Task PollOnceAsync()
    {
        if (_invoice is not { IsFinal: false } current || _polling || _closing)
            return;
        _polling = true;
        try
        {
            var fresh = await _api.GetInvoiceAsync(current.InvoiceId).ConfigureAwait(true);
            if (_closing || _invoice is null || _invoice.InvoiceId != current.InvoiceId)
                return;
            if (_linkWasLost)
            {
                _linkWasLost = false;
                _linkLost.Text = "";
            }
            ApplyStatus(fresh);
            if (!fresh.IsFinal)
                UpdateTimer();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_closing)
                return;
            _linkWasLost = true;
            _linkLost.Text = T("Нет связи с сервером. Если вы уже оплатили — подождите: проверка продолжится сама.", "Сервер менен байланыш жок. Эгер төлөп койсоңуз — күтүңүз: текшерүү өзү улантылат.",
                "No connection to the server. If you have already paid, wait — the check will continue by itself.", "Sunucuyla bağlantı yok. Zaten ödediyseniz bekleyin — kontrol kendiliğinden devam eder.",
                "Server bilan aloqa yo'q. Agar to'lagan bo'lsangiz — kutib turing: tekshiruv o'zi davom etadi.");
            if (ex is ApiException { StatusCode: 404 })
            {
                StopTimers();
                ShowError(BillingApi.Describe(ex));
            }
            LogFailure("Подписка: статус счёта не получен", ex);
        }
        finally
        {
            _polling = false;
        }
    }

    private async Task OnClockTickAsync()
    {
        if (_invoice is not { IsFinal: false } inv)
            return;
        UpdateTimer();
        if (inv.ExpiresAt is not { } exp)
            return;
        var left = exp - Clock();
        if (left <= TimeSpan.Zero)
        {
            await PollOnceAsync().ConfigureAwait(true); // срок вышел — сервер ответит expired
            // сервер ещё не закрыл счёт, а срок давно вышел и оплаты нет — считаем счёт просроченным здесь
            if (_invoice is { Status: BillingStatus.Pending } pending && left < TimeSpan.FromSeconds(-10))
                ApplyStatus(pending.AsExpired());
        }
    }

    private void UpdateTimer()
    {
        if (_invoice is not { IsFinal: false } inv || inv.ExpiresAt is not { } exp)
        {
            _timerText.Text = "";
            return;
        }

        var left = exp - Clock();
        if (left < TimeSpan.Zero)
            left = TimeSpan.Zero;
        _timerText.Text = T("Осталось ", "Калды: ", "Time left: ", "Kalan süre: ", "Qolgan vaqt: ") + ((int)left.TotalMinutes).ToString().PadLeft(2, '0') + ":" + left.Seconds.ToString().PadLeft(2, '0'); // 2026-11-19: мм:сс без числового формата
        Paint(_timerText, left < TimeSpan.FromMinutes(2) ? "BrushWarning" : "BrushText");
    }

    // ── Кнопки ─────────────────────────────────────────────────────────────────────

    /// <summary>Отмена неоплаченного счёта на сервере. false — счёт уже оплачен/обрабатывается (сервер не дал отменить): окно остаётся, показывает результат.</summary>
    private async Task<bool> CancelOnServerAsync()
    {
        if (_module is not null || _invoice is not { Status: BillingStatus.Pending } inv || _cancelSent) // 2026-12-13: счёт модуля не отменяем (см. OnClosed)
            return true;
        try
        {
            var result = await _api.CancelInvoiceAsync(inv.InvoiceId).ConfigureAwait(true);
            _cancelSent = true;
            if (result is { Status: BillingStatus.Paid or BillingStatus.Processing })
            {
                ApplyStatus(result);
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            LogFailure("Подписка: счёт не отменён", ex);
            if (BillingApi.Classify(ex).Kind == BillingErrorKind.InvoiceFinal)
            {
                // Счёт уже закрыт на сервере (оплачен, истёк): узнаём итог и показываем его.
                await PollOnceAsync().ConfigureAwait(true);
                return _invoice is not { IsFinal: false } && _invoice?.Status != BillingStatus.Paid;
            }
            return true; // не вышло отменить — не держим владельца: счёт сам истечёт через ~20 минут
        }
    }

    private async Task BackAsync(bool close)
    {
        if (_page != Page.Pay)
        {
            if (close)
                Close();
            return;
        }
        if (!await CancelOnServerAsync().ConfigureAwait(true))
            return;
        if (close)
        {
            Close();
            return;
        }
        await ReloadConfigAsync().ConfigureAwait(true); // срок «до …» мог измениться
    }

    private async Task CopyLinkAsync()
    {
        if (_qrLink is null)
            return;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(_qrLink).ConfigureAwait(true);
                _copied.Text = T("Ссылка скопирована.", "Шилтеме көчүрүлдү.", "Link copied.", "Bağlantı kopyalandı.", "Havola nusxalandi.");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Подписка: ссылка не скопирована ({ex.GetType().Name}).", "WARNING");
        }
    }

    private Border BuildTestBox()
    {
        var title = Txt("NurFontBody", FontWeight.SemiBold);
        title.Text = T("Учебная оплата (тест)", "Окуу төлөмү (тест)", "Practice payment (test)", "Deneme ödemesi (test)", "O'quv to'lovi (test)");
        var note = Txt("NurFontCaption", brush: "BrushTextSoft");
        note.Text = T("Учебный банк: деньги не списываются, но подписка продлевается по-настоящему. Выберите, чем закончится платёж.",
            "Окуу банкы: акча алынбайт, бирок жазылуу чындап узартылат. Төлөм эмне менен бүтөрүн тандаңыз.",
            "Practice bank: no money is charged, but the subscription is really extended. Choose how the payment ends.",
            "Deneme bankası: para çekilmez, ancak abonelik gerçekten uzatılır. Ödemenin nasıl biteceğini seçin.",
            "O'quv banki: pul yechilmaydi, lekin obuna haqiqatan uzaytiriladi. To'lov qanday tugashini tanlang.");
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (code, label) in new[]
                 {
                     ("success", T("Успешно", "Ийгиликтүү", "Success", "Başarılı", "Muvaffaqiyatli")),
                     ("processing", T("В обработке", "Иштелүүдө", "Processing", "İşleniyor", "Jarayonda")),
                     ("error", T("Ошибка", "Ката", "Error", "Hata", "Xato")),
                     ("cancelled", T("Отмена", "Жокко чыгаруу", "Cancelled", "İptal", "Bekor")),
                 })
        {
            var result = code;
            var b = UiKit.Chip(this, label, false);
            b.Margin = new Thickness(0, 0, 8, 8);
            SquareChip(b);
            b.Click += async (_, _) => await TestPayAsync(result).ConfigureAwait(true);
            row.Children.Add(b);
        }
        var box = SectionCards.Group(this, new StackPanel { Spacing = 6, Children = { title, note, row } });
        return box;
    }

    private async Task TestPayAsync(string result)
    {
        // Только учебный банк и только владелец/админ: в боевом режиме метод ничего не отправляет.
        if (_invoice is not { IsFinal: false } inv || !BillingAccess.CanTestPay(_config, _canManage))
            return;
        try
        {
            var updated = await _api.TestPayAsync(inv.InvoiceId, result).ConfigureAwait(true);
            if (updated is not null && updated.InvoiceId == inv.InvoiceId)
                ApplyStatus(updated);
            await PollOnceAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailure("Подписка: учебная оплата не выполнена", ex);
            if (BillingApi.Classify(ex).Kind == BillingErrorKind.InvoiceFinal)
                await PollOnceAsync().ConfigureAwait(true);
            ShowError(BillingApi.Describe(ex));
        }
    }

    // ── Закрытие и журнал ───────────────────────────────────────────────────────────

    private void OnClosed()
    {
        _closing = true;
        if (_module is not null && _paidHandled && ModuleOutcome == ModulePayOutcome.None)
            ModuleOutcome = ModulePayOutcome.Paid; // 2026-12-13: закрыли окно во время «Оплачено» — оплата всё равно прошла
        StopTimers();
        CancelPaidSequence();
        SetProcessing(false); // 2026-12-10: крутилка и таймеры не живут после закрытия окна
        // Закрыли окно с неоплаченным счётом — просим сервер отменить (он сам истечёт через ~20 минут, это только аккуратность).
        // 2026-12-13: счёт МОДУЛЯ не отменяем — клиент мог уже заплатить в банке, а подтверждение ещё не пришло; при новом открытии покажется этот же счёт
        if (_module is null && _invoice is { Status: BillingStatus.Pending } inv && !_cancelSent)
        {
            _cancelSent = true;
            var api = _api;
            _ = Task.Run(async () =>
            {
                try { await api.CancelInvoiceAsync(inv.InvoiceId).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { /* не вышло — счёт истечёт сам */ }
            });
        }
        SetQr(null);
    }

    /// <summary>В журнал — только вид ошибки и код/статус ответа: тело ответа (в нём может быть QR) не пишем.</summary>
    private static void LogFailure(string what, Exception ex)
    {
        var detail = ex is ApiException api ? $"HTTP {api.StatusCode}, {ServerErrorCodes.Code(api) ?? "без кода"}" : ex.GetType().Name;
        PosLogger.Log($"{what} ({detail}).", "WARNING");
    }
}
