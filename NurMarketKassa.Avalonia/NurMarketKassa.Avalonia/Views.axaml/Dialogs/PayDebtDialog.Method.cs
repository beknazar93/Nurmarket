using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.ViewModels;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-10-18, владелец: способ оплаты долга в кассе — по общим настройкам «Оплата долга» (DebtPaymentSettings):
/// разрешён один способ — выбора нет, как раньше (по умолчанию — только наличные); оба — «Наличные / Безнал».
/// Наличные — "cash" (в ящик, в смену), безнал — "transfer" (в смене — безналом, не в ящике). Плюс синхронизация: оплата
/// в другой кассе или у владельца (событие LAN «debt_paid» → PosDataEvents.ClientDebtChanged) — окно перечитывает долг
/// этого клиента.</summary>
public partial class PayDebtDialog
{
    private string _method = DebtPaymentSettings.MethodCash;
    /// <summary>2026-11-26: способ выбрал кассир (или он взят из неоконченной оплаты) — свежие настройки с сервера его уже не заменяют запомненным.</summary>
    private bool _methodTouched;
    /// <summary>Идёт оплата — оповещение «долг изменился» список не перезагружает (оплата перезагрузит сама).</summary>
    private bool _paying;

    /// <summary>2026-11-03 (аудит №3, Д3-01/С-08): сервер молчит 8 с, оплата отправлена и ждёт ответа в фоне — окно можно закрыть (деньги ведёт DebtPaymentRunner, он доведёт запись сам).</summary>
    private bool _slowReleased;
    /// <summary>2026-10-18, шестой круг ревью: «свежий список» — по версии. Восьмой круг (п.9): версия общая —
    /// PosDataEvents.DebtVersionOf(клиент) (растёт при каждом оповещении о его долге); загрузка запоминает её на момент НАЧАЛА
    /// (_loadedSeq — у последней успешной). После оплаты список перечитывается, если загруженный начат до последнего оповещения.</summary>
    private long _loadedSeq;
    /// <summary>Ключ замка, который сейчас показан на экране (п.5: действие — по экрану; не совпал с Runner — отказ).</summary>
    private string? _shownUnknownKey;

    /// <summary>Выбранный способ: "cash" или "transfer" (только из разрешённых настройкой).</summary>
    private string SelectedMethod => DebtPaymentSettings.MethodsHere().Contains(_method) ? _method : DebtPaymentSettings.MethodsHere()[0];

    /// <summary>2026-11-26, владелец: «при оплате долга должно быть видно — наличными или безналичными». Выбор показан всегда (раньше — только когда
    /// в настройках «Оплата долга» были разрешены оба способа, а безнал был выключен по умолчанию — кассир выбора не видел). Способ, который
    /// выключен в настройках, остаётся на экране недоступным с пояснением, кто его включает.</summary>
    public bool ShowMethodChoice => HasSelectedClient && DebtSales.Count > 0;

    public string MethodLabel => Tr.T("Способ оплаты:", "Төлөө ыкмасы:", "Payment method:", "Ödeme yöntemi:", "To'lov usuli:");
    public string CashMethodLabel => DebtPaymentFlow.MethodTitle(DebtPaymentSettings.MethodCash);
    public string TransferMethodLabel => DebtPaymentFlow.MethodTitle(DebtPaymentSettings.MethodTransfer);

    public bool CashMethodAllowed => DebtPaymentSettings.MethodsHere().Contains(DebtPaymentSettings.MethodCash);
    public bool TransferMethodAllowed => DebtPaymentSettings.MethodsHere().Contains(DebtPaymentSettings.MethodTransfer);

    /// <summary>2026-11-26: один из способов выключен в настройках — под кнопками сказано какой и кто включает.</summary>
    public bool ShowMethodOffHint => ShowMethodChoice && !(CashMethodAllowed && TransferMethodAllowed);

    public string MethodOffHint => !TransferMethodAllowed
        ? Tr.T("Безнал выключен в настройках «Оплата долга» — включает владелец или администратор.",
            "Накталай эмес төлөм «Карыз төлөө» жөндөөлөрүндө өчүрүлгөн — ээси же администратор күйгүзөт.",
            "Non-cash is switched off in the “Debt payment” settings — the owner or an administrator can turn it on.",
            "Nakitsiz ödeme «Borç ödemesi» ayarlarında kapalı — sahip veya yönetici açabilir.",
            "Naqd emas to'lov «Qarzni to'lash» sozlamalarida o'chirilgan — egasi yoki administrator yoqadi.")
        : Tr.T("Наличные выключены в настройках «Оплата долга» — включает владелец или администратор.",
            "Накталай төлөм «Карыз төлөө» жөндөөлөрүндө өчүрүлгөн — ээси же администратор күйгүзөт.",
            "Cash is switched off in the “Debt payment” settings — the owner or an administrator can turn it on.",
            "Nakit ödeme «Borç ödemesi» ayarlarında kapalı — sahip veya yönetici açabilir.",
            "Naqd to'lov «Qarzni to'lash» sozlamalarida o'chirilgan — egasi yoki administrator yoqadi.");

    public bool IsCashMethod
    {
        get => !IsMixedMethod && SelectedMethod == DebtPaymentSettings.MethodCash;
        set
        {
            if (!value)
                return;
            _mixed = false;
            _method = DebtPaymentSettings.MethodCash;
            _methodTouched = true;
            DebtPaymentSettings.RememberMethod(_method); // 2026-11-26: следующий раз окно откроется с этим способом
            OnMethodChanged();
        }
    }

    public bool IsTransferMethod
    {
        get => !IsMixedMethod && SelectedMethod == DebtPaymentSettings.MethodTransfer;
        set
        {
            if (!value)
                return;
            _mixed = false;
            _method = DebtPaymentSettings.MethodTransfer;
            _methodTouched = true;
            DebtPaymentSettings.RememberMethod(_method); // 2026-11-26: см. выше
            OnMethodChanged();
        }
    }

    // ── 2026-11-26, владелец: «показывать: наличными, безналом или смешанно» — оплата 40 наличными + 60 безналом за один раз ──────────────
    /// <summary>Выбрано «Смешанно»: сумма делится на наличную и безналичную часть, сервер получает два взноса (наличный и безналичный) подряд — каждый со своим ключом
    /// и записью в смену (в журнале и списках смены они сливаются в одну строку «Смешанно»). Только при включённых обоих способах; «Оплатить» у строки — одним способом.</summary>
    private bool _mixed;

    private string _mixedNonCashText = "";

    /// <summary>Последняя оплата Runner прошла успешно (для смешанной: первая часть принята — шлём вторую).</summary>
    private bool _lastPaySucceeded;

    public bool MixedMethodAllowed => CashMethodAllowed && TransferMethodAllowed;

    public string MixedMethodLabel => ShiftEventText.MixedLabel;

    public bool IsMixedMethod
    {
        get => _mixed && MixedMethodAllowed;
        set
        {
            if (!value)
                return;
            _mixed = true;
            _methodTouched = true;
            OnMethodChanged();
        }
    }

    public bool ShowMixedInput => HasSelectedClient && DebtSales.Count > 0 && IsMixedMethod;

    public string MixedNonCashLabel => Tr.T("Из них безналом:", "Анын ичинен накталай эмес:", "Of which non-cash:", "Bunun nakitsiz kısmı:", "Shundan naqd emas:");

    /// <summary>Сумма безналичной части («Погасить одной суммой» — общая сумма, из неё эта часть безналом, остальное наличными).</summary>
    public string MixedNonCashText
    {
        get => _mixedNonCashText;
        set
        {
            if (_mixedNonCashText == value)
                return;
            _mixedNonCashText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MixedHint));
        }
    }

    /// <summary>«Наличными 40,00 + безналом 60,00» по текущей сумме и безналичной части; пока части не введены — подсказка, что делать.</summary>
    public string MixedHint
    {
        get
        {
            if (CashAmountInput.TryParse(PayAllAmountText, out var total) && CashAmountInput.TryParse(MixedNonCashText, out var non) && non > 0m && non < total)
                return ShiftEventText.DebtMixed((double)(total - non), (double)non);
            return Tr.T("Укажите сумму безналом — остальное будет наличными. Безнал в ящик не входит.",
                "Накталай эмес сумманы жазыңыз — калганы накталай болот. Накталай эмес кутуга кирбейт.",
                "Enter the non-cash part — the rest will be cash. Non-cash does not go into the drawer.",
                "Nakitsiz kısmı yazın — kalanı nakit olur. Nakitsiz çekmeceye girmez.",
                "Naqd emas qismini kiriting — qolgani naqd bo'ladi. Naqd emas tortmaga kirmaydi.");
        }
    }

    /// <summary>Под способом — пояснение для безнала: в смене он безналом, в ящик не входит.</summary>
    public bool ShowTransferHint => HasSelectedClient && DebtSales.Count > 0 && IsTransferMethod;

    public string TransferHint => Tr.T(
            "Безнал попадёт в смену безналичными — в ожидаемую сумму ящика не входит.",
            "Накталай эмес төлөм сменага накталай эмес болуп кирет — кутулган кассанын суммасына кошулбайт.",
            "Non-cash goes to the shift as non-cash — it is not part of the expected drawer amount.",
            "Nakitsiz ödeme vardiyaya nakitsiz olarak girer — beklenen kasa tutarına dahil değildir.",
            "Naqd emas to'lov smenaga naqd emas sifatida tushadi — kutilgan kassa summasiga kirmaydi.");

    private void OnMethodChanged()
    {
        OnPropertyChanged(nameof(IsCashMethod));
        OnPropertyChanged(nameof(IsTransferMethod));
        OnPropertyChanged(nameof(IsMixedMethod));
        OnPropertyChanged(nameof(MixedMethodAllowed));
        OnPropertyChanged(nameof(ShowMixedInput));
        OnPropertyChanged(nameof(MixedHint));
        OnPropertyChanged(nameof(CashMethodAllowed));
        OnPropertyChanged(nameof(TransferMethodAllowed));
        OnPropertyChanged(nameof(ShowMethodOffHint));
        OnPropertyChanged(nameof(MethodOffHint));
        OnPropertyChanged(nameof(ShowTransferHint));
        OnPropertyChanged(nameof(TransferHint));
    }

    private void RefreshMethodChoice()
    {
        OnPropertyChanged(nameof(ShowMethodChoice));
        OnPropertyChanged(nameof(ShowMethodOffHint));
        OnMethodChanged();
    }

    // ── 2026-10-18, пятый круг ревью: своё оповещение — по ключу оплаты ─────────────────────────────────────────

    /// <summary>Ключи своих операций (общий класс OwnOperationKeys): оповещение с таким ключом окно-автор не перечитывает.</summary>
    private readonly OwnOperationKeys _ownKeys = new();

    private void RememberOwnKey(string key) => _ownKeys.Remember(key);

    private bool IsOwnKey(string? key) => _ownKeys.Contains(key);

    /// <summary>Ключ своей НОВОЙ оплаты, которая сейчас идёт: её запись «в пути» — не чужой замок.</summary>
    private string? _activeNewKey;

    private void InitMethodChoice()
    {
        _method = DebtPaymentSettings.DefaultMethodHere(); // 2026-11-26: последний выбор кассира (по умолчанию наличные)
        DebtSales.CollectionChanged += (_, _) => RefreshMethodChoice();
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HasSelectedClient))
            {
                // У клиента висит оплата без ответа — показать её способ и закрыть изменения.
                if (DebtPaymentRunner.UnknownFor(_selectedClient?.Id) is { } unknown)
                {
                    _method = unknown.Method;
                    _methodTouched = true; // 2026-11-26
                }
                // 2026-10-18, седьмой круг: другой клиент — замок прошлого клиента не «сменившееся состояние».
                _shownUnknownKey = null;
                RefreshMethodChoice();
                OnUnknownChanged();
            }
        };
        void OnSettings() => Dispatcher.UIThread.Post(RefreshMethodChoice);
        // 2026-10-18, девятый круг (п.5): общая отложенная рассылка PosDataEvents.DebouncedDebtChanged; свои операции — по ключу.
        void OnDebtChanged(DebtChangeBatch batch) => Dispatcher.UIThread.Post(() =>
        {
            // Во время своей оплаты — не теряем, перечитаем после неё (SetPaying(false): версия уже выросла в PosDataEvents).
            if (_paying || _selectedClient is not { } client || !batch.ForeignChangeOf(client.Id, IsOwnKey))
                return;
            // Список уже загружен не раньше последнего изменения (например, перечитан после своей оплаты) — второй раз не читаем.
            if (_loadedSeq >= PosDataEvents.DebtVersionOf(client.Id))
                return;
            _ = ReloadAfterOutsideChangeAsync(client.Id);
        });
        // Замок/оплата «в пути» появились или сняты (в т. ч. в другом окне) — панель перечитывает состояние из Runner.
        void OnRunnerChanged() => Dispatcher.UIThread.Post(OnUnknownChanged);
        DebtPaymentSettings.Changed += OnSettings;
        PosDataEvents.DebouncedDebtChanged += OnDebtChanged;
        DebtPaymentRunner.Changed += OnRunnerChanged;
        Closed += (_, _) =>
        {
            _payingTimer?.Stop();
            DebtPaymentSettings.Changed -= OnSettings;
            PosDataEvents.DebouncedDebtChanged -= OnDebtChanged;
            DebtPaymentRunner.Changed -= OnRunnerChanged;
        };
        // 2026-10-18, пятый круг (п.5): пока идёт операция, окно не закрывается — иначе кассир не увидит её исход.
        Closing += (_, e) =>
        {
            if (!_paying || _slowReleased)
                return;
            e.Cancel = true;
            ErrorMessage = Tr.T("Дождитесь ответа сервера — идёт оплата.", "Сервердин жообун күтүңүз — төлөм жүрүп жатат.",
                "Wait for the server's answer — a payment is in progress.", "Sunucunun yanıtını bekleyin — ödeme sürüyor.",
                "Server javobini kuting — to'lov ketmoqda.");
        };
        // Настройки «Оплата долга» — свежие при каждом открытии окна (лёгкий запрос; сбой — молча, прежние значения).
        Opened += async (_, _) =>
        {
            // 2026-10-18, седьмой круг: журнал незавершённых оплат общий с программой владельца — перечитать при открытии.
            DebtPaymentRunner.Refresh();
            OnUnknownChanged();
            await DebtPaymentSettings.RefreshAsync(force: true).ConfigureAwait(true);
            if (!_methodTouched)
                _method = DebtPaymentSettings.DefaultMethodHere(); // 2026-11-26: настройки обновились — запомненный способ мог стать разрешённым
            RefreshMethodChoice();
        };
    }

    /// <summary>Долг этого клиента изменился не в этом окне — перечитать список (если сейчас не идёт своя оплата). Введённые
    /// суммы и сообщения сохраняются (keepInput); замок неизвестной оплаты остаётся.</summary>
    private async Task ReloadAfterOutsideChangeAsync(string? clientId)
    {
        if (_paying || _selectedClient is not { } client)
            return;
        if (clientId is not null && !string.Equals(clientId, client.Id, StringComparison.OrdinalIgnoreCase))
            return;
        PosLogger.Log($"Оплата долга: долг клиента {client.Id} изменился в другой программе — список перечитан.", "PAYMENT");
        if (!await LoadDebtSalesAsync(client.Id, keepInput: true).ConfigureAwait(true) || !ReferenceEquals(_selectedClient, client))
            return;
        // Пояснение — один раз (не дописывается при каждом оповещении).
        if (!SuccessMessage.Contains(DebtPaymentFlow.ChangedElsewhereMessage, StringComparison.Ordinal))
            SuccessMessage = string.IsNullOrEmpty(SuccessMessage)
                ? DebtPaymentFlow.ChangedElsewhereMessage
                : SuccessMessage + " " + DebtPaymentFlow.ChangedElsewhereMessage;
    }

    // ── оплата без ответа сервера — состояние всегда из DebtPaymentRunner ───────────────────────────────────────

    private UnknownDebtPayment? CurrentUnknown => DebtPaymentRunner.UnknownFor(_selectedClient?.Id);

    /// <summary>У выбранного клиента запись «в пути» или замок (кроме своей новой оплаты, которая сейчас идёт).</summary>
    public bool HasUnknownPayment => CurrentUnknown is { } p && !(_paying && p.Key == _activeNewKey);

    /// <summary>Менять сумму, способ, чек и платить можно: нет незавершённой оплаты и не идёт своя операция (одна за раз).</summary>
    public bool CanEditPayment => !HasUnknownPayment && !_paying;

    /// <summary>2026-10-18, восьмой круг (п.4): замок закрывает только оплату ЭТОГО клиента — сменить клиента (обслужить
    /// следующего), листать таблицу и историю можно; нельзя только во время своей операции.</summary>
    public bool CanChangeClient => !_paying;

    /// <summary>Кнопки панели — не во время своей операции и не пока запрос по этой записи идёт в другом окне.</summary>
    /// <remarks>2026-10-18, седьмой круг: оплату начала другая программа на этом ПК — повтор и решение только там.</remarks>
    public bool CanUseUnknownButtons => !_paying && !DebtPaymentRunner.IsInFlight(_selectedClient?.Id)
                                        && (CurrentUnknown is not { } p || DebtPaymentRunner.IsOwnProgram(p));

    /// <summary>2026-10-18, десятый круг (п.2, деньги): «Повторить» — только пока сервер помнит ключ (не старше суток).</summary>
    public bool CanRetryUnknown => CanUseUnknownButtons && (CurrentUnknown is not { } p || !DebtPaymentRunner.IsRetryExpired(p));

    /// <remarks>2026-10-18, шестой круг: свой повтор — «Повторяем…», чужой запрос — «идёт в другом окне».</remarks>
    public string UnknownPaymentText => CurrentUnknown is { } p ? DebtPaymentRunner.UnknownText(p, ownOperation: _paying && IsOwnKey(p.Key)) : "";

    /// <remarks>Во время повтора — «Оплата…» (привязка, Content кнопки не трогаем).</remarks>
    public string UnknownRetryLabel => CurrentUnknown is { } p ? (_paying ? Tr.T("Оплата…", "Төлөм…", "Paying…", "Ödeniyor…", "To'lanmoqda…") : DebtPaymentRunner.RetryLabel(p)) : "";

    public string UnknownPaidOnSiteLabel => DebtPaymentRunner.PaidOnSiteLabel;

    public string UnknownUnlockLabel => DebtPaymentRunner.UnlockLabel;

    /// <summary>2026-10-30, владелец: «при оплате долга система зависает». Полоса «Идёт оплата долга… N с» — пока запрос оплаты
    /// этого клиента у сервера (вопрос «Принять?» и ввод кода не в счёт). Сервер гасит 100+ взносов 10–20 с одним ответом.</summary>
    public bool ShowPayingBanner => _paying && DebtPaymentRunner.IsInFlight(_selectedClient?.Id);

    public string PayingBannerText => DebtPaymentFlow.PayingText((int)_payingWatch.Elapsed.TotalSeconds);

    private int _paySeq;
    private bool _paidByServerBalance;

    private readonly System.Diagnostics.Stopwatch _payingWatch = new();
    private DispatcherTimer? _payingTimer;

    /// <summary>Идёт операция (одна за раз в окне): все кнопки оплаты закрыты, окно не закрывается.</summary>
    private void SetPaying(bool paying)
    {
        var wasPaying = _paying;
        _paying = paying;
        // 2026-12-07: принимали «суммой» по остатку сервера (долг без чека) — после оплаты читаем сводку заново, иначе остаток снова нечем принять.
        if (paying)
        {
            _paySeq++;
            _paidByServerBalance = ServerPayTotal > 0;
        }
        else if (wasPaying && _paidByServerBalance && !_closedCts.IsCancellationRequested)
        {
            _paidByServerBalance = false;
            Dispatcher.UIThread.Post(() => _ = LoadDebtorsAsync(_closedCts.Token));
        }
        if (paying)
        {
            _debtSummaryStale = true; // 2026-11-06 (Б2-2): после оплаты сводка сервера, загруженная при открытии окна, устарела
            if (_summaryWarning.Length > 0 && WarningMessage == _summaryWarning)
                WarningMessage = ""; // и наше предупреждение о расхождении с ней — тоже
        }
        _payingTimer?.Stop();
        _payingTimer = null;
        if (!paying)
            _slowReleased = false;
        if (paying)
        {
            _payingWatch.Restart();
            _payingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _payingTimer.Tick += (_, _) =>
            {
                if (!ShowPayingBanner)
                    _payingWatch.Restart(); // секунды — с начала запроса к серверу, а не с вопроса «Принять?»
                OnPropertyChanged(nameof(ShowPayingBanner));
                OnPropertyChanged(nameof(PayingBannerText));
            };
            _payingTimer.Start();
        }
        OnPropertyChanged(nameof(ShowPayingBanner));
        if (!paying && wasPaying)
        {
            _activeNewKey = null;
            // Последний загруженный список начат до последнего оповещения — перечитать.
            if (_loadedSeq < PosDataEvents.DebtVersionOf(_selectedClient?.Id))
                Dispatcher.UIThread.Post(() => _ = ReloadAfterOutsideChangeAsync(_selectedClient?.Id));
        }
        OnPropertyChanged(nameof(CanEditPayment));
        OnPropertyChanged(nameof(CanChangeClient));
        OnPropertyChanged(nameof(CanUseUnknownButtons));
        OnPropertyChanged(nameof(CanRetryUnknown));
        OnPropertyChanged(nameof(UnknownRetryLabel));
        OnPropertyChanged(nameof(PayAllButtonLabel));
        OnUnknownChanged();
    }

    private void OnUnknownChanged()
    {
        // 2026-10-18, седьмой круг (п.6): на экране был один замок, а теперь другой (другая запись, другой ключ) — панель
        // перерисовывается по новой записи (сумма и способ из неё) и прямо говорится «Состояние оплаты изменилось».
        var shown = HasUnknownPayment ? CurrentUnknown : null;
        if (shown is not null && _shownUnknownKey is not null && shown.Key != _shownUnknownKey)
        {
            ErrorMessage = DebtPaymentRunner.StateChangedText;
            SuccessMessage = "";
        }
        if (shown is not null && shown.Key != _shownUnknownKey)
        {
            _method = shown.Method;
            _methodTouched = true; // 2026-11-26
            OnMethodChanged();
        }
        _shownUnknownKey = shown?.Key;
        OnPropertyChanged(nameof(HasUnknownPayment));
        OnPropertyChanged(nameof(CanEditPayment));
        OnPropertyChanged(nameof(CanUseUnknownButtons));
        OnPropertyChanged(nameof(CanRetryUnknown));
        OnPropertyChanged(nameof(UnknownPaymentText));
        OnPropertyChanged(nameof(UnknownRetryLabel));
        OnPropertyChanged(nameof(ShowPayingBanner)); // 2026-10-30: запрос оплаты начался/закончился — полоса сразу
    }

    // ── 2026-10-18, пятый круг (п.10): одна обёртка для «Оплатить» у строки и «Погасить» ─────────────────────────

    /// <summary>Общая обёртка оплаты: одна операция за раз, замок, SetPaying, код сотрудника (ДО очереди Runner), проверка
    /// способа, «долг уже погашен», ошибки, finally. pay получает выбранный способ.</summary>
    /// <remarks>2026-12-07: <paramref name="chosenMethod"/> — способ, выбранный кассиром в вопросе у строки («Оплатить»): "cash" / "transfer" / "mixed".
    /// Он, а не переключатель вверху окна, доходит до pay(method); если пока спрашивали код он стал недоступен в настройках — «способ изменился».</remarks>
    private async Task RunPaymentAsync(Func<string, Task> pay, string what, string? chosenMethod = null)
    {
        if (_paying || _selectedClient is not { } client)
            return;
        if (HasUnknownPayment)
        {
            ErrorMessage = CurrentUnknown is { } foreign && !DebtPaymentRunner.IsOwnProgram(foreign) ? DebtPaymentRunner.ForeignText(foreign)
                : DebtPaymentRunner.IsInFlight(client.Id) ? DebtPaymentRunner.BusyText : DebtPaymentRunner.LockedText;
            return;
        }
        var shownMethod = chosenMethod ?? SelectedMethod;
        SetPaying(true);
        try
        {
            var (granted, gateError) = await DebtPaymentFlow.ConfirmEmployeeCodeAsync().ConfigureAwait(true);
            if (!granted)
            {
                ErrorMessage = gateError ?? "";
                return;
            }
            // Пока спрашивали код, пришли новые настройки «Оплата долга» и способ на экране стал другим — не проводим молча.
            var method = chosenMethod is null ? SelectedMethod
                : chosenMethod == DebtMethodChoice.Mixed ? (MixedMethodAllowed ? chosenMethod : "")
                : DebtPaymentSettings.MethodsHere().Contains(chosenMethod) ? chosenMethod : "";
            if (method != shownMethod)
            {
                RefreshMethodChoice();
                ErrorMessage = DebtPaymentFlow.MethodChangedMessage;
                return;
            }
            await pay(method).ConfigureAwait(true);
        }
        catch (ApiException ex)
        {
            ErrorMessage = NurMarketKassa.Services.ServerOutageMonitor.UserText(ex);
            PosLogger.Log($"Pay-debt failed ({what}): {ex}", "PAYMENT");
            // Долг уже погашен (другая касса, владелец) — перечитать список и сказать прямо.
            if (DebtPaymentFlow.IsNoDebt(ex))
            {
                await LoadDebtSalesAsync(client.Id).ConfigureAwait(true);
                ErrorMessage = DebtPaymentFlow.NoDebtMessage;
            }
        }
        catch (Exception ex)
        {
            // 2026-10-18, десятый круг (п.9): Runner исключений не бросает — сюда приходят только ошибки старого пути.
            ErrorMessage = Tr.T("Не удалось оплатить долг: ", "Карызды төлөө мүмкүн болгон жок: ", "Could not pay the debt: ", "Borç ödenemedi: ", "Qarzni to'lab bo'lmadi: ") + ServerOutageMonitor.UserText(ex);
            PosLogger.Log($"Pay-debt failed ({what}): {ex}", "PAYMENT");
        }
        finally
        {
            SetPaying(false);
            // Старый путь по взносам пишет ход в Content — вернуть привязку надписи.
            PayAllButton[!ContentControl.ContentProperty] = new Avalonia.Data.Binding(nameof(PayAllButtonLabel));
            // 2026-10-18, седьмой круг: ErrorMessage здесь больше не стирается — при замке в нём только уточнение к панели
            // (OutcomeText: «сервер принял, журнал не записан», «есть незавершённая оплата»), а первая неизвестная — пустое.
        }
    }

    /// <summary>Новая оплата через сервер (DebtPaymentRunner.PayNewAsync: очередь, запись заранее, решение по ответу). row null —
    /// «одной суммой». true — проведено; false — сервер адреса не знает; отказ, обрыв, «не отправлено» — исключением.</summary>
    private async Task<bool> PayViaServerAsync(DebtSaleRow? row, double amount, string method, string? mixId = null)
    {
        var api = App.AppHost?.Services.GetService<ClientDebtsApiService>();
        if (api == null || _selectedClient is not { } client)
            return false;
        // 2026-11-03 (аудит №3, Д3-01/С-08): оплата того же клиента уже ждёт медленный сервер — вторую не отправляем.
        if (SlowMoneyCall.IsActive("debt|" + client.Id))
        {
            ErrorMessage = SlowMoneyCall.StillRunningText;
            return true;
        }
        var key = Guid.NewGuid().ToString();
        RememberOwnKey(key);
        _activeNewKey = key;
        DebtPayAttempt attempt;
        try
        {
            // 2026-11-03 (Д3-01/С-08): ждём сервер не дольше 8 с; запрос НЕ отменяется (ключ тот же, запись заранее на диске), ответ дожидается; через 8 с окно можно закрыть.
            attempt = await SlowMoneyCall.RunAsync("debt/pay", "debt|" + client.Id, _ => DebtPaymentRunner.PayNewAsync(api, key, client.Id, client.DisplayName, row?.Id,
                row?.Number is { Length: > 0 } number ? "№" + number : null, (decimal)amount, method, PosApp.ActiveShiftId, mixId), () => _slowReleased = true).ConfigureAwait(true);
        }
        finally
        {
            _activeNewKey = null;
            OnUnknownChanged();
        }
        AnnounceLateDebtResult(attempt, row is not null);
        return await ApplyAttemptAsync(client, attempt, bySale: row is not null, method).ConfigureAwait(true);
    }

    /// <summary>2026-11-03 (Д3-01): ответ пришёл, когда окно уже закрыли (кассир не стал ждать медленный сервер) — итог показываем плашкой.</summary>
    private void AnnounceLateDebtResult(DebtPayAttempt attempt, bool bySale)
    {
        if (!_slowReleased || !_closedCts.IsCancellationRequested || attempt.Outcome == DebtPayOutcome.EndpointMissing)
            return;
        var text = DebtPaymentRunner.OutcomeText(attempt, bySale, owner: false);
        if (!string.IsNullOrWhiteSpace(text))
            SuccessToast.Show(text, attempt.Outcome == DebtPayOutcome.Success ? ToastKind.Success : ToastKind.Error, null, null, sticky: attempt.Outcome != DebtPayOutcome.Success);
    }

    /// <summary>Итог операции Runner в окне: сервер не знает адреса — false (старый путь); остальное — текст общим
    /// сопоставлением DebtPaymentRunner.OutcomeText (как у владельца), при замке — уточнение под панелью.</summary>
    /// <remarks>2026-10-18, седьмой круг (п.10): исход — enum DebtPayOutcome, исключения больше не бросаются.</remarks>
    private async Task<bool> ApplyAttemptAsync(ClientOption client, DebtPayAttempt attempt, bool bySale, string? method = null)
    {
        if (attempt.Outcome == DebtPayOutcome.EndpointMissing)
        {
            if (bySale)
                _serverSalePayMissing = true;
            else
                _serverPayDebtMissing = true;
            return false;
        }
        OnUnknownChanged();
        var text = DebtPaymentRunner.OutcomeText(attempt, bySale, owner: false) ?? "";
        if (DebtPaymentRunner.NeedsReload(attempt))
            await LoadDebtSalesAsync(client.Id, keepInput: attempt.Outcome != DebtPayOutcome.Success).ConfigureAwait(true);
        _lastPaySucceeded = attempt.Outcome == DebtPayOutcome.Success; // 2026-11-26: смешанная оплата — вторая часть уходит только после успеха первой
        if (attempt.Outcome == DebtPayOutcome.Success)
            SuccessMessage = method is null ? text : text + " " + DebtPaymentFlow.MethodNote(method); // 2026-11-26: + способ оплаты
        else
            ErrorMessage = text;
        // 2026-10-18, девятый круг (п.7): предупреждение к успеху — отдельной плашкой.
        if (DebtPaymentRunner.OutcomeWarning(attempt) is { } warning)
            WarningMessage = warning;
        // 2026-11-01 (Ж-06): сразу после оплаты сервер ещё не отдал остаток по сделке — строка оставалась «остаток уточняется»
        // до ручного «Обновить». Перечитываем сами (до трёх раз, окно открыто, ничего не оплачивается).
        if (attempt.Outcome == DebtPayOutcome.Success && DebtSales.Any(r => r.RemainingUnknown))
            _ = RecheckUnknownRemainingAsync(client.Id);
        return true;
    }

    /// <summary>2026-11-01 (Ж-06): после оплаты строки с неуточнённым остатком перечитываются через 1,5 / 3 / 6 с, пока остаток не
    /// придёт. Введённые кассиром суммы и сообщения не трогаются (keepInput). Любой сбой — тихо (есть кнопка «Обновить»).</summary>
    private async Task RecheckUnknownRemainingAsync(string clientId)
    {
        try
        {
            foreach (var delayMs in new[] { 1500, 3000, 6000 })
            {
                await Task.Delay(delayMs, _closedCts.Token).ConfigureAwait(true);
                if (_paying || _selectedClient?.Id != clientId)
                    return;
                if (!await LoadDebtSalesAsync(clientId, keepInput: true).ConfigureAwait(true))
                    return;
                if (!DebtSales.Any(r => r.RemainingUnknown))
                    return;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Оплата долга: повторное чтение остатка после оплаты не удалось ({ex.GetType().Name}).", "WARNING");
        }
    }

    /// <summary>«Повторить» — ТОЛЬКО повтор записи по её ключу (RetryAsync), никогда не новая оплата. Любая ошибка — замок
    /// и ключ остаются.</summary>
    private async void RetryUnknown_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedClient is not { } client || _paying)
            return;
        // 2026-10-18, шестой круг (п.5): повтор — ровно той записи, что на экране; Runner показывает другое — отказ и обновить экран.
        if (CurrentUnknown is not { } p || p.Key != _shownUnknownKey)
        {
            OnUnknownChanged();
            ErrorMessage = DebtPaymentRunner.StateChangedText;
            return;
        }
        if (DebtPaymentRunner.IsRetryExpired(p))
        {
            ErrorMessage = DebtPaymentRunner.RetryExpiredText;
            return;
        }
        ErrorMessage = "";
        SuccessMessage = "";
        SetPaying(true);
        try
        {
            var (granted, error) = await DebtPaymentFlow.ConfirmEmployeeCodeAsync().ConfigureAwait(true);
            if (!granted)
            {
                ErrorMessage = error ?? "";
                return;
            }
            var api = App.AppHost?.Services.GetService<ClientDebtsApiService>();
            if (api is null)
                return;
            RememberOwnKey(p.Key);
            // 2026-11-03 (Д3-01/С-08): повтор по тому же ключу — ждём не дольше 8 с, запрос не отменяется.
            var attempt = await SlowMoneyCall.RunAsync("debt/retry", "debt|" + client.Id, _ => DebtPaymentRunner.RetryAsync(api, p.Key), () => _slowReleased = true).ConfigureAwait(true);
            AnnounceLateDebtResult(attempt, p.SaleId is not null);
            // Тексты (повтор не отправлен, закрытая смена, «повтор не удался — блокировка остаётся») — OutcomeText.
            await ApplyAttemptAsync(client, attempt, bySale: p.SaleId is not null, p.Method).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ErrorMessage = DebtPaymentRunner.RetryErrorText(ex);
            PosLogger.Log($"Оплата долга: повтор не выполнен: {ex}", "WARNING");
        }
        finally
        {
            SetPaying(false);
        }
    }

    private async void PaidOnSite_Click(object? sender, RoutedEventArgs e) => await ResolveSafelyAsync(DebtResolution.PaidOnSite).ConfigureAwait(true);

    private async void NotOnSite_Click(object? sender, RoutedEventArgs e) => await ResolveSafelyAsync(DebtResolution.NotOnSite).ConfigureAwait(true);

    /// <summary>2026-10-18, шестой круг (п.3): без необработанных исключений из async void — ошибка текстом и в журнал.</summary>
    private async Task ResolveSafelyAsync(DebtResolution resolution)
    {
        try
        {
            await ResolveUnknownAsync(resolution).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ErrorMessage = Tr.T("Не удалось выполнить: ", "Аткаруу мүмкүн болгон жок: ", "Couldn't complete: ", "Tamamlanamadı: ", "Bajarib bo'lmadi: ") + NurMarketKassa.Services.ServerOutageMonitor.UserText(ex);
            PosLogger.Log($"Оплата долга: решение по замку ({resolution}) не выполнено: {ex}", "WARNING");
        }
    }

    /// <summary>Решение по замку после проверки на сайте NurCRM: подтверждение и код — ДО очереди; ResolveAsync закрывает запись
    /// только с тем же ключом (её могли уже завершить в другом окне).</summary>
    private async Task ResolveUnknownAsync(DebtResolution resolution)
    {
        if (_selectedClient is not { } client || _paying)
            return;
        // п.5: решение — ровно по той записи, что на экране.
        if (CurrentUnknown is not { } p || p.Key != _shownUnknownKey)
        {
            OnUnknownChanged();
            ErrorMessage = DebtPaymentRunner.StateChangedText;
            return;
        }
        ErrorMessage = "";
        SuccessMessage = "";
        SetPaying(true);
        try
        {
            // 2026-10-18, десятый круг (п.5): одной суммой «Оплата есть» — сумма, которую сервер провёл (вводит кассир).
            if (await DebtPaymentRunner.ConfirmResolutionAsync(this, p, resolution).ConfigureAwait(true) is not { } appliedAmount)
                return;
            var (granted, gateError) = await DebtPaymentFlow.ConfirmEmployeeCodeAsync().ConfigureAwait(true);
            if (!granted)
            {
                ErrorMessage = gateError ?? "";
                return;
            }
            RememberOwnKey(p.Key);
            var (done, error, warning) = await DebtPaymentRunner.ResolveAsync(p.Key, resolution, appliedAmount).ConfigureAwait(true);
            OnUnknownChanged();
            await LoadDebtSalesAsync(client.Id, keepInput: true).ConfigureAwait(true);
            if (done)
            {
                SuccessMessage = resolution == DebtResolution.PaidOnSite ? DebtPaymentRunner.ResolvedPaidText(p with { Amount = appliedAmount }) : DebtPaymentRunner.ResolvedUnlockedText;
                // 2026-10-18, седьмой круг (п.2): замок снят, а событие в смену не записалось — предупредить (недосчёт, не двойной счёт).
                if (warning is not null)
                    WarningMessage = warning;
            }
            else
                ErrorMessage = error ?? "";
        }
        finally
        {
            SetPaying(false);
        }
    }

    private string _warningMessage = "";

    /// <summary>2026-10-18, девятый круг (п.7): предупреждение к проведённой оплате (другая смена, не записано в смену). Не
    /// стирается ни перечитыванием, ни следующей оплатой — только «Понятно» или закрытием окна.</summary>
    public string WarningMessage
    {
        get => _warningMessage;
        private set
        {
            _warningMessage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasWarning));
        }
    }

    public bool HasWarning => !string.IsNullOrEmpty(_warningMessage);

    public string WarningCloseLabel => Tr.T("Понятно", "Түшүнүктүү", "Got it", "Anladım", "Tushunarli");

    private void CloseWarning_Click(object? sender, RoutedEventArgs e) => WarningMessage = "";

    /// <summary>Оплата прошла по старому пути — соседям по LAN и окнам этой кассы (себя — нет: ключ запомнен).</summary>
    private void AnnouncePaid(string operationKey, ClientOption client, double paid, double left, string method)
    {
        RememberOwnKey(operationKey);
        DebtPaymentFlow.Announce(operationKey, client.Id, client.DisplayName, paid, left, method);
    }

    /// <summary>Безнал по старому пути (сервер без pay-debt) провести нельзя — тот гасит взносы только наличными в кассу.</summary>
    /// <summary>2026-11-26: смешанная оплата — наличная часть, затем безналичная (два взноса сервера, у каждого свой ключ и запись в смену). Вторая часть не уходит, если первая
    /// не принята; если не принята вторая — кассиру прямо сказано, что наличная часть уже принята (её не нужно брать повторно).</summary>
    /// <remarks>2026-12-07: <paramref name="row"/> — смешанная оплата одного чека («Оплатить» у строки): обе части идут на pos/sales/{id}/pay-debt/ с тем же mixId; сервер без этого адреса — отказ, ничего не оплачено.</remarks>
    private async Task PayMixedAsync(double cash, double nonCash, DebtSaleRow? row = null)
    {
        if (!MixedMethodAllowed)
        {
            RefreshMethodChoice();
            ErrorMessage = DebtPaymentFlow.MethodChangedMessage;
            return;
        }
        _lastPaySucceeded = false;
        // 2026-11-26 (живая проверка): общий идентификатор обеих частей — только по нему список смены сливает их в «Смешанно» (две отдельные оплаты подряд не сливаются).
        var mixId = Guid.NewGuid().ToString("N");
        var sentFirst = row is null
            ? !_serverPayDebtMissing && await PayViaServerAsync(null, cash, DebtPaymentSettings.MethodCash, mixId).ConfigureAwait(true)
            : !_serverSalePayMissing && !string.IsNullOrWhiteSpace(row.Id) && await PayViaServerAsync(row, cash, DebtPaymentSettings.MethodCash, mixId).ConfigureAwait(true);
        if (!sentFirst)
        {
            ErrorMessage = Tr.T("Сервер пока не принимает смешанную оплату долга. Примите одним способом.",
                "Сервер азырынча карызды аралаш төлөөнү кабыл албайт. Бир ыкма менен кабыл алыңыз.",
                "The server does not accept mixed debt payments yet. Take one method.",
                "Sunucu henüz karışık borç ödemesi kabul etmiyor. Tek yöntemle alın.",
                "Server hozircha qarzni aralash qabul qilmaydi. Bitta usulda qabul qiling.");
            return;
        }
        if (!_lastPaySucceeded)
            return; // ошибка первой части уже на экране, безнал не отправляем
        _lastPaySucceeded = false;
        await PayViaServerAsync(row, nonCash, DebtPaymentSettings.MethodTransfer, mixId).ConfigureAwait(true);
        if (_lastPaySucceeded)
        {
            MixedNonCashText = "";
            var parts = ShiftEventText.DebtMixed(cash, nonCash).Replace(ShiftEventText.MixedLabel + ": ", "");
            SuccessMessage = Tr.T($"Принято смешанной оплатой: {parts}.", $"Аралаш төлөм кабыл алынды: {parts}.", $"Accepted as a mixed payment: {parts}.",
                $"Karışık ödeme alındı: {parts}.", $"Aralash to'lov qabul qilindi: {parts}.");
            return;
        }
        var cashText = DebtPaymentFlow.Money(cash);
        SuccessMessage = "";
        ErrorMessage = Tr.T($"Наличная часть ({cashText}) принята, безналичная — НЕ принята. Повторно наличные не берите. ",
            $"Накталай бөлүгү ({cashText}) кабыл алынды, накталай эмес бөлүгү — КАБЫЛ АЛЫНГАН ЖОК. Накталайды кайра албаңыз. ",
            $"The cash part ({cashText}) was accepted, the non-cash part was NOT. Do not take the cash again. ",
            $"Nakit kısım ({cashText}) alındı, nakitsiz kısım ALINMADI. Nakdi tekrar almayın. ",
            $"Naqd qism ({cashText}) qabul qilindi, naqd emas qism QABUL QILINMADI. Naqdni qayta olmang. ") + ErrorMessage;
    }

    /// <summary>2026-11-26 (владелец, 13:55 и 13:56: две оплаты по 50 сом подряд — повторное нажатие или два взноса?): защита от двойного нажатия уже есть (одна оплата за раз,
    /// запись заранее, замок клиента), но вторая оплата ТАКОЙ ЖЕ суммы после ответа сервера — это новая операция. Если в смене от этого клиента такая же сумма принята
    /// меньше 5 минут назад — в вопросе «Принять?» добавляется предупреждение со временем прошлой оплаты. Пусто — повторов нет.</summary>
    private string DuplicatePaymentWarning(ClientOption client, double amount)
    {
        try
        {
            var shiftId = PosApp.ActiveShiftId;
            var events = ShiftEventsStore.ListForShift(shiftId, ShiftEventsStore.KindDebtPayment).Select(e => (e.CreatedAt, e.Amount, e.Note, NonCash: false))
                .Concat(ShiftEventsStore.ListForShift(shiftId, ShiftEventsStore.KindDebtPaymentNonCash).Select(e => (e.CreatedAt, e.Amount, e.Note, NonCash: true)));
            if (ShiftEventText.FindRecentSamePayment(events, client.DisplayName, amount, DateTime.UtcNow, TimeSpan.FromMinutes(5)) is not { } prev)
                return "";
            var at = prev.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            var money = DebtPaymentFlow.Money(amount);
            return Tr.T($"Внимание: такая же оплата {money} от этого клиента уже принята в {at}. Если это повторное нажатие — отмените.",
                $"Көңүл буруңуз: бул кардардан {money} ушундай төлөм саат {at} кабыл алынган. Кайра басылган болсо — жокко чыгарыңыз.",
                $"Warning: the same payment of {money} from this client was already accepted at {at}. If it is a double press — cancel.",
                $"Dikkat: bu müşteriden aynı {money} ödeme saat {at}'te zaten alındı. Yanlışlıkla tekrar bastıysanız — iptal edin.",
                $"Diqqat: bu mijozdan xuddi shunday {money} to'lov soat {at} da allaqachon qabul qilingan. Takror bosilgan bo'lsa — bekor qiling.");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Проверка повторной оплаты долга не выполнена: {ex.Message}", "WARNING");
            return "";
        }
    }

    private bool RefuseLegacyForNonCash(string method)
    {
        if (method == DebtPaymentSettings.MethodCash)
            return false;
        ErrorMessage = Tr.T(
            "Сервер пока не принимает оплату долга безналом. Примите наличными.",
            "Сервер азырынча карызды накталай эмес кабыл албайт. Накталай кабыл алыңыз.",
            "The server does not accept non-cash debt payments yet. Take cash.",
            "Sunucu henüz nakitsiz borç ödemesi kabul etmiyor. Nakit alın.",
            "Server hozircha qarzni naqd emas qabul qilmaydi. Naqd qabul qiling.");
        return true;
    }
}
