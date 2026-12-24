using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>
/// Диалог оплаты Avalonia-кассы: выбор способа оплаты, скидка и подтверждение суммы.
/// </summary>
public partial class CheckoutDialog : Window, IOwnKeyboardAware
{
    private readonly CheckoutViewModel _viewModel;
    private readonly IDialogService _dialogService;
    // 2026-10-30 (приёмка 1.17.67, мелочи): удержание F5–F7 не переключает туда-обратно; запись «Напечатать чек» — с задержкой; бейдж «Без связи» обновляется.
    private readonly HashSet<Key> _heldFunctionKeys = new();
    private DispatcherTimer? _printPrefTimer;
    private DispatcherTimer? _offlineTimer;
    private bool _lastOffline;

    public CheckoutDialog() : this(
        new CheckoutViewModel(new CartTotalsCalculator.CartTotals(), "", ""),
        ResolveService<IDialogService>())
    {
    }

    private static T ResolveService<T>() where T : notnull
    {
        var sp = App.AppHost?.Services
            ?? throw new InvalidOperationException($"{typeof(T).Name} requires running AppHost DI.");
        return sp.GetRequiredService<T>();
    }

    public CheckoutDialog(CheckoutViewModel viewModel, IDialogService dialogService)
    {
        _viewModel = viewModel;
        _dialogService = dialogService;
        // Блок «Консультант» (сфера «Одежда»): сотрудники и их процент — с сервера, с кэшем.
        _viewModel.ConfigureConsultants(ConsultantDirectory.ListAsync, ConsultantDirectory.DefaultPercentAsync);
        InitializeComponent();
        DataContext = _viewModel;
        AttachCloseHandler();
        DialogDragHelper.Attach(this, OnUserMoved); // 2026-10-30: окно оплаты двигается за шапку и помнит место («модалка не двигается!!!»)
        this.ClampToScreenHeight();
        // 2026-10-21 (пакет 6, п. 27): строка «Консультант: …» над кнопками — всегда видна, блок выбора — в прокрутке.
        UpdateConsultantSummary();
        // 2026-10-22 (аудит новой сборки, П4): строка «Консультант: …» внизу — только если блок консультанта вне экрана.
        ContentScroll.ScrollChanged += (_, _) => UpdateConsultantSummaryVisibility();
        ContentScroll.LayoutUpdated += (_, _) => UpdateConsultantSummaryVisibility();
        UpdateErrorVisibility();
        // 2026-12-24 (аудит кассы №12, У-3): плашки над телом окна — одна главная, остальные свёрнуты; пересчёт при любом появлении/скрытии плашки.
        foreach (var w in new Control[] { WarnPrice, WarnBelowCost, WarnClients, WarnClientsRetry, ErrorText })
            w.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty)
                    UpdateWarningsFold();
            };
        UpdateWarningsFold();
        InstallmentCheck.TemplateApplied += (_, e) => CenterCheckBox(e); // 2026-12-24 (аудит кассы №12): флажок 44 px — квадрат по центру
        // 2026-12-18 (волна 2 аудита): «В долг» живёт под кнопкой «Ещё»; выбранный способ (в т. ч. по F3 и стрелкам) сразу виден.
        PayDebtOption.IsCheckedChanged += (_, _) => UpdateMoreMethods();
        // 2026-12-19 (аудит 19.12, п. 5): покупатель уже выбран в чеке (скан QR клиента, «Выбрать клиента») — «В долг» (F3) нужна именно с клиентом, ряд «Ещё» раскрыт сразу. Без клиента — свёрнут, как раньше.
        _lastHasClient = _viewModel.HasSelectedClient;
        _moreOpen = _lastHasClient;
        UpdateMoreMethods();
        // 2026-10-24 (повторная приёмка, Б-1): список клиентов грузится не в потоке окна — событие приходит из чужого потока,
        // а обновление интерфейса из него падало («Call from invalid thread»). Обработчик выполняется в потоке окна.
        void OnViewModelPropertyChanged(string? propertyName)
        {
            UpdateErrorVisibility();
            if (propertyName == nameof(CheckoutViewModel.HasSelectedClient))
                SyncMoreWithClient();
            if (propertyName == nameof(CheckoutViewModel.IsPrintReceiptEnabled))
                SchedulePrintPrefSave();
            if (propertyName is nameof(CheckoutViewModel.SelectedConsultant) or nameof(CheckoutViewModel.IsConsultantEnabled))
                UpdateConsultantSummary();
            // 2026-10-22 (аудит 1.17.59, П-В, Б8): клиент выбран в режиме «В долг» — прокручиваем к предоплате и сроку.
            if (propertyName is nameof(CheckoutViewModel.HasSelectedClient) or nameof(CheckoutViewModel.IsDebtMode)
                && _viewModel.IsDebtMode && _viewModel.HasSelectedClient)
                Dispatcher.UIThread.Post(() => this.FindControl<Control>("DebtSection")?.BringIntoView(), DispatcherPriority.Background);
            // 2026-11-12: крупный QR (один экран) появился — прокручиваем к нему (на 1024×600 он ниже выбора банка); пропал (другой способ оплаты, «Карта») — закрываем «QR крупнее».
            if (propertyName == nameof(CheckoutViewModel.ShowQrCardLarge) && _viewModel.ShowQrCardLarge != _lastShowQrLarge)
            {
                _lastShowQrLarge = _viewModel.ShowQrCardLarge;
                if (_lastShowQrLarge)
                    Dispatcher.UIThread.Post(() => QrLargeCard.BringIntoView(), DispatcherPriority.Background);
                else
                    SetQrOverlay(false);
            }
        }
        _viewModel.PropertyChanged += (_, e) =>
        {
            var name = e.PropertyName;
            if (Dispatcher.UIThread.CheckAccess())
                OnViewModelPropertyChanged(name);
            else
                Dispatcher.UIThread.Post(() => OnViewModelPropertyChanged(name));
        };

        // Сумма наличными сразу выделена — кассир может просто начать печатать цифры,
        // не стирая предложенную сумму вручную, либо сразу нажать Enter для оплаты без изменений.
        // 2026-10-04, владелец (Android): «при оплате клавиатура мешает». На Android фокус в поле суммы сразу
        // открывает экранную клавиатуру поверх окна оплаты — там курсор не ставим: клавиатура появится, когда
        // кассир сам нажмёт на поле.
        // 2026-10-17, редизайн (этап 2): окно оплаты — одна колонка шириной панели, поэтому перестройка
        // двух колонок в столбик на телефоне (NarrowStack, класс narrow) больше не нужна.

        Opened += (_, _) =>
        {
            // 2026-10-17: место окна ещё раз — уже с настоящим масштабом экрана и после общей подгонки
            // окон под экран (DialogScreenFit.RegisterForAllWindows ставит свой MaxHeight).
            if (_dockOwner is { } dockOwner)
            {
                ApplyDock(dockOwner);
                QueueRedock();
            }
            else
                ApplyUndockedFit();

            if (_viewModel.IsCashMode && !OperatingSystem.IsAndroid())
            {
                CashReceivedBox.Focus();
                CashReceivedBox.SelectAll();
            }
        };
        Closed += (_, _) =>
        {
            DetachDockOwner();
            _printPrefTimer?.Stop();
            _offlineTimer?.Stop();
            _viewModel.FlushPrintReceiptPreference();
            _viewModel.FlushCardPayPreference(); // 2026-11-06 (Д4-15)
            _viewModel.ResetCustomerDisplayQr(); // 2026-11-12: Esc/✕/оплата не оставляют экрану покупателя сумму QR прошлого чека
        };
        Deactivated += (_, _) => _heldFunctionKeys.Clear();
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is TextBox box && Array.IndexOf(AmountBoxes, box) >= 0)
                _lastAmountBox = box;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyUpEvent, (_, e) => _heldFunctionKeys.Remove(e.Key), RoutingStrategies.Tunnel, handledEventsToo: true);
        Opened += (_, _) => StartOfflineWatch();
        // 2026-10-23 (ТЗ компактной оплаты): высота окна теперь по содержимому, поэтому после её смены (другой способ оплаты, клиент,
        // консультант) место окна пересчитывается: низ остаётся у низа главного окна, окно растёт вверх.
        SizeChanged += (_, e) => OnOwnSizeChanged(e);

        // Tunnel: RadioButton сам забирает Enter (отмечает себя), ComboBox — Enter и стрелки,
        // а ScrollViewer правой колонки — прокрутку. Разбираем клавиши раньше них.
        // 2026-10-20 (П1-0): раньше всех — отличаем сканер от кассира (OnScannerGuardTunnel).
        AddHandler(KeyDownEvent, OnScannerGuardTunnel, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnPaymentKeyTunnel, RoutingStrategies.Tunnel);
    }

    // 2026-10-20, П1-0 (живая проверка: во время сканирования открылось окно оплаты большого чека, и продажа прошла
    // наличными «без сдачи»): Enter, которым сканер заканчивает код, в окне оплаты нажимал «Оплатить», а цифры кода
    // попадали в поле «Получено». Сканер печатает символы быстрее 60 мс друг за другом и сразу жмёт Enter — так
    // кассир не набирает. Такой Enter (и Enter сразу после кода, начатого в окне кассы) окно оплаты не принимает:
    // оплата не проводится, поле «Получено» возвращается к тому, что было до скана, кассиру — подсказка.
    // Ручной набор суммы и Enter кассира работают как раньше.
    private const int ScanKeyGapMs = 60;
    private const int ScanEnterGapMs = 120;
    private const int ScanMinChars = 4;

    private readonly AvaloniaKeyboardWedgeBarcodeService? _scanner =
        App.AppHost?.Services.GetService<IBarcodeInputService>() as AvaloniaKeyboardWedgeBarcodeService;

    private int _burstChars;
    private long _lastBurstCharAt;
    private TextBox? _burstBox;
    private string? _burstText;
    private bool _burstCashAuto; // 2026-12-05: была ли сумма в «Получено» подставлена кассой до скана

    private static long KeyTime() =>
        AvaloniaKeyboardWedgeBarcodeService.KeyPressTimestamp() is { } ts ? (long)ts : Environment.TickCount64;

    private static bool IsScanChar(Key key) =>
        key is >= Key.D0 and <= Key.D9 or >= Key.NumPad0 and <= Key.NumPad9 or >= Key.A and <= Key.Z;

    // 2026-10-27 (приёмка 1.17.63, Д-7): символы кода, набранного сканером в окне оплаты, — чтобы положить код в очередь сканов чека.
    private string _burstCode = "";

    private static string ScanCharOf(Key key, bool shift) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => ((char)('0' + (key - Key.NumPad0))).ToString(),
        >= Key.A and <= Key.Z => ((char)((shift ? 'A' : 'a') + (key - Key.A))).ToString(),
        _ => "",
    };

    private void OnScannerGuardTunnel(object? sender, KeyEventArgs e)
    {
        if ((e.KeyModifiers & ~KeyModifiers.Shift) != KeyModifiers.None)
            return;
        var now = KeyTime();

        if (IsScanChar(e.Key))
        {
            var fast = _burstChars > 0 && now - _lastBurstCharAt is >= 0 and <= ScanKeyGapMs;
            if (!fast)
            {
                _burstChars = 0;
                _burstCode = "";
                _burstBox = FocusManager?.GetFocusedElement() as TextBox;
                _burstText = _burstBox?.Text;
                _burstCashAuto = _viewModel.IsCashAmountAuto;
            }
            _burstChars++;
            _burstCode += ScanCharOf(e.Key, (e.KeyModifiers & KeyModifiers.Shift) != 0);
            _lastBurstCharAt = now;
            return;
        }

        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None)
        {
            _burstChars = 0;
            return;
        }

        var burst = _burstChars >= ScanMinChars && now - _lastBurstCharAt is >= 0 and <= ScanEnterGapMs;
        var fromScanner = burst || _scanner is { HasFreshCompleteScan: true } or { ScanJustCompleted: true };
        _burstChars = 0;
        if (!fromScanner)
            return;

        e.Handled = true;
        // 2026-10-27 (приёмка 1.17.63, Д-7): скан не выбрасываем — кладём в очередь сканов чека (оплата её удерживает): после оплаты товар
        // встанет в новый чек, при отмене оплаты — в этот же. Оплату скан по-прежнему не проводит и в «Получено» не попадает.
        var queuedCode = burst && _burstCode.Length >= ScanMinChars ? _burstCode : _scanner?.TakeBufferedCode();
        _burstCode = "";
        _scanner?.DiscardBuffer();
        if (burst && _burstBox is not null)
        {
            _burstBox.Text = _burstText;
            _burstBox.SelectAll();
            if (ReferenceEquals(_burstBox, CashReceivedBox))
                _viewModel.RestoreCashAmountAuto(_burstCashAuto); // иначе «+ купюра» после скана прибавлялась бы к итогу
        }
        if (!string.IsNullOrEmpty(queuedCode) && _viewModel.ScanSink is { } sink)
        {
            sink(queuedCode);
            _viewModel.ErrorMessage = Tr.T(
                $"Скан «{queuedCode}» ждёт в очереди: после оплаты товар встанет в новый чек (при отмене оплаты — в этот). Оплата не проведена.",
                $"«{queuedCode}» скану кезекте: төлөмдөн кийин товар жаңы чекке түшөт (төлөм жокко чыкса — ушул чекке). Төлөм өткөрүлгөн жок.",
                $"Scan “{queuedCode}” is waiting in the queue: after payment the item goes into the new receipt (if payment is canceled — into this one). Nothing was paid.",
                $"“{queuedCode}” okutması sırada bekliyor: ödemeden sonra ürün yeni fişe eklenir (ödeme iptal edilirse — bu fişe). Ödeme yapılmadı.",
                $"«{queuedCode}» skaneri navbatda: to'lovdan keyin mahsulot yangi chekka tushadi (to'lov bekor qilinsa — shu chekka). To'lov o'tkazilmadi.");
            PosLogger.Log($"[PAYMENT] Скан {queuedCode} во время оплаты поставлен в очередь сканов чека — оплата не проведена.", "PAYMENT");
            return;
        }
        _viewModel.ErrorMessage = Tr.T(
            "Скан штрихкода во время оплаты не принят, оплата не проведена. Чтобы добавить товар, закройте окно оплаты (Esc).",
            "Төлөм учурунда штрихкод кабыл алынган жок, төлөм өткөрүлгөн жок. Товар кошуу үчүн төлөм терезесин жабыңыз (Esc).",
            "The barcode scan was ignored during payment; nothing was paid. Close the payment window (Esc) to add a product.",
            "Ödeme sırasında barkod okutması kabul edilmedi, ödeme yapılmadı. Ürün eklemek için ödeme penceresini kapatın (Esc).",
            "To'lov vaqtida shtrix-kod qabul qilinmadi, to'lov o'tkazilmadi. Mahsulot qo'shish uchun to'lov oynasini yoping (Esc).");
        PosLogger.Log("[PAYMENT] Enter сканера в окне оплаты не принят (скан во время оплаты) — оплата не проведена.", "PAYMENT");
    }

    private void CashReceivedBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        // 2026-11-06 (план «десктоп 10 из 10», А-6): на Android «Готово» экранной клавиатуры приходит как Enter и сразу проводило оплату — кассир не успевал
        // увидеть сдачу. Теперь «Готово» только убирает курсор (клавиатура прячется), оплата — кнопкой «Оплатить». На компьютере Enter = «Оплатить», как было.
        if (OperatingSystem.IsAndroid())
        {
            FocusManager?.ClearFocus();
            return;
        }
        Pay();
    }

    // ------------------------------------------------------------------ 2026-11-06 (Д4-16): цифровой блок
    // Правка текста — в CheckoutKeypad (чистая функция, под тестами); здесь только поле, куда вводим: где стоит курсор, иначе по способу оплаты.
    private TextBox? _lastAmountBox;

    private TextBox[] AmountBoxes => [CashReceivedBox, DebtPaidBox, MixedCashBox, MixedNonCashBox];

    private TextBox? KeypadTarget()
    {
        var boxes = AmountBoxes;
        if (FocusManager?.GetFocusedElement() is TextBox focused && Array.IndexOf(boxes, focused) >= 0 && focused.IsEffectivelyVisible)
            return focused;
        if (_lastAmountBox is { IsEffectivelyVisible: true } last)
            return last;
        return _viewModel.IsCashMode ? CashReceivedBox
            : _viewModel.IsDebtMode ? DebtPaidBox
            : _viewModel.IsMixedMode ? MixedCashBox
            : null;
    }

    private void Keypad_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key } || KeypadTarget() is not { } box)
            return;
        if (!box.IsFocused)
        {
            box.Focus();
            box.SelectAll(); // поле только что получило фокус: первое нажатие заменяет предложенную сумму, как при открытии окна
        }
        _lastAmountBox = box;
        var (text, caret) = CheckoutKeypad.Apply(box.Text ?? "", box.SelectionStart, box.SelectionEnd, key);
        if (text == (box.Text ?? ""))
            return;
        box.Text = text;
        box.CaretIndex = caret;
        box.SelectionStart = box.SelectionEnd = caret;
    }

    // 2026-12-05 (идея из инструкции UMAG): «+ купюра» и «Сброс». Курсор остаётся в «Получено», сумма выделена, как при открытии окна: цифры с клавиатуры
    // заменят её целиком, Enter — «Оплатить». На Android фокус не ставим (открылась бы клавиатура телефона).
    private void CashAdd_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag })
            return;
        if (int.TryParse(tag, NumberStyles.None, CultureInfo.InvariantCulture, out var bill))
            _viewModel.AddCash(bill);
        else
            _viewModel.ClearCashCommand.Execute(null);
        if (!OperatingSystem.IsAndroid())
            CashReceivedBox.Focus();
        CashReceivedBox.SelectAll();
    }

    // 2026-12-18 (волна 2 аудита, удобство): редкие способы («В долг») свёрнуты под «Ещё». Ряд виден, если его раскрыли кнопкой или выбран «В долг» —
    // выбранный способ никогда не прячется. Пока «В долг» выбран, кнопка «Ещё» ряд не закрывает.
    private bool _moreOpen;

    private void PayMore_Click(object? sender, RoutedEventArgs e)
    {
        _moreOpen = !_moreOpen;
        UpdateMoreMethods();
    }

    // 2026-12-19 (аудит 19.12, п. 5): клиент выбран в окне — ряд «Ещё» раскрывается сам (кассир всё равно может свернуть его кнопкой); клиента убрали — ряд сворачивается (если не выбран «В долг»).
    private bool _lastHasClient;

    private void SyncMoreWithClient()
    {
        var has = _viewModel.HasSelectedClient;
        if (has == _lastHasClient)
            return;
        _lastHasClient = has;
        _moreOpen = has;
        UpdateMoreMethods();
    }

    private void UpdateMoreMethods()
    {
        var visible = _moreOpen || PayDebtOption.IsChecked == true;
        PayMoreRow.IsVisible = visible;
        PayMoreButton.Classes.Set("open", visible);
    }

    private void Pay()
    {
        if (_viewModel.PayCommand.CanExecute(null))
            _viewModel.PayCommand.Execute(null);
    }

    /// <summary>Способы оплаты в том порядке, в каком их читают на экране (в ряд, 2026-10-30; раньше 2×2): так их обходят
    /// стрелки Влево/Вправо и клавиши F1–F4.</summary>
    private RadioButton[] PaymentOptions => [PayCashOption, PayTransferOption, PayDebtOption, PayMixedOption];

    /// <summary>Оплата с клавиатуры (2026-09-27, просьба владельца: «кассир стрелкой выбирает
    /// безналичные»):
    ///   ← / →  — предыдущий / следующий способ оплаты: Наличные → Безналичные → В долг → Смешанная;
    ///   ↑ / ↓  — вверх / вниз по сетке способов (2×2): Наличные ↕ В долг, Безналичные ↕ Смешанная
    ///            (2026-09-27, «стрелка вниз-вверх при оплате не работает» — раньше ↑/↓ листали
    ///            только банк и на «Наличных» не делали ничего). Банк — ↑/↓ в самом списке банков
    ///            (Tab до него), это обычное поведение списка;
    ///   Enter  — оплатить, как кнопка «Оплатить».
    /// Работает, когда фокус на кнопке способа оплаты, в поле «Получено», в списке банков (←/→)
    /// или нигде. В поле «Получено» ←/→ по-прежнему двигают курсор по цифрам и переключают способ
    /// оплаты, только когда двигать курсор некуда: сумма выделена целиком (так окно и открывается)
    /// или курсор уже у края. Остальные поля (суммы смешанной оплаты, долг, бонусы, консультант) и
    /// раскрытый список банков клавиши получают как раньше.</summary>
    private void OnPaymentKeyTunnel(object? sender, KeyEventArgs e)
    {
        // 2026-11-12: открыт «QR крупнее» — Esc закрывает только его, окно оплаты остаётся (Enter по-прежнему «Оплатить»).
        if (_qrOverlayOpen && e.Key == Key.Escape)
        {
            e.Handled = true;
            SetQrOverlay(false);
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None || BankComboBox.IsDropDownOpen)
            return;
        // 2026-12-03 (живая проверка: «▶» своей клавиатуры в конце суммы переключала на «Безналичные»): её стрелки только двигают курсор в поле.
        if (OwnKeyboard.IsSending && e.Key is Key.Left or Key.Right)
            return;

        var focused = FocusManager?.GetFocusedElement();
        var onOption = focused is RadioButton option && Array.IndexOf(PaymentOptions, option) >= 0;
        var onBankList = ReferenceEquals(focused, BankComboBox);
        var onBankKeys = ReferenceEquals(focused, BankKeys); // 2026-12-05: ряд кнопок банков — клавиши те же, что у списка
        var onBank = onBankList || onBankKeys;
        var nothingFocused = focused is null || ReferenceEquals(focused, this);

        switch (e.Key)
        {
            case Key.Left or Key.Right:
                var forward = e.Key == Key.Right;
                if (onOption || onBank || nothingFocused
                    || (ReferenceEquals(focused, CashReceivedBox) && IsCashCaretAtEdge(forward)))
                    e.Handled = MovePaymentMethod(forward ? 1 : -1);
                break;

            // 2026-10-30 (редизайн): плитки теперь в один ряд, поэтому ↑/↓ листают способы так же, как ←/→ (раньше шли по строкам сетки 2×2).
            // В самом списке банков Вверх/Вниз листают банки — это делает ComboBox, туда не вмешиваемся.
            // 2026-11-01 (контрольный аудит, К-18): в поле «Получено» стрелки не листают способы (при выключенном NumLock стрелки вместо цифр меняли способ оплаты).
            case Key.Up or Key.Down when onOption || nothingFocused:
                e.Handled = MovePaymentMethod(e.Key == Key.Down ? 1 : -1);
                break;

            // 2026-12-05: в ряду кнопок банков ↑/↓ выбирают банк (в списке это делает сам ComboBox).
            case Key.Up or Key.Down when onBankKeys:
                e.Handled = true;
                _viewModel.StepBank(e.Key == Key.Down ? 1 : -1);
                break;

            // 2026-10-30 (редизайн): F1–F4 — способ оплаты (Наличные, Безналичные, В долг, Смешанная), F5 — выбор клиента,
            // F6 — списать/снять бонусы, F7 — «Напечатать чек». Работают из любого поля окна.
            // 2026-10-30 (приёмка 1.17.67): F4 на свёрнутом списке банков раскрывает его (как в обычном списке), а не выбирает «Смешанную».
            case Key.F4 when onBankList:
                e.Handled = true;
                BankComboBox.IsDropDownOpen = true;
                break;

            case Key.F1 or Key.F2 or Key.F3 or Key.F4:
                e.Handled = SelectPaymentMethod(e.Key - Key.F1);
                break;

            case Key.F5 when _viewModel.ShowClientSection:
                e.Handled = true;
                if (FirstPressOfFunctionKey(e.Key))
                    ChooseClient_Click(this, e);
                break;

            case Key.F6 when _viewModel.ShowLoyaltyBlock:
                e.Handled = true;
                if (FirstPressOfFunctionKey(e.Key))
                    _viewModel.ToggleRedeemAllPoints();
                break;

            case Key.F7 when _viewModel.IsPrintReceiptAvailable:
                e.Handled = true;
                if (FirstPressOfFunctionKey(e.Key))
                    _viewModel.IsPrintReceiptEnabled = !_viewModel.IsPrintReceiptEnabled;
                break;

            case Key.Enter when onOption || onBank || nothingFocused:
                e.Handled = true;
                Pay();
                break;

            // 2026-12-03 (живая проверка: «В долг», поле «Внесено сейчас» — на кнопке «Enter», а Enter чек не проводил ни физический, ни своей клавиатуры):
            // Enter здесь = «Оплатить», проверки те же, что у кнопки. Удерживаемый Enter (автоповтор) второй раз не проводит; на Android «Готово» только прячет клавиатуру.
            case Key.Enter when ReferenceEquals(focused, DebtPaidBox) && _viewModel.IsDebtMode:
                e.Handled = true;
                if (OperatingSystem.IsAndroid())
                    FocusManager?.ClearFocus();
                else if (FirstPressOfFunctionKey(Key.Enter))
                    Pay();
                break;

            // 2026-10-20, живая проверка: в «Смешанной» Enter в полях сумм ничего не делал (поле съедало
            // клавишу). Как в наличных: суммы сходятся — Enter оплачивает (проверки те же, что у кнопки).
            // 2026-11-06 (А-6): на Android «Готово» в этих полях не оплачивает (сумма сходится сразу после ввода наличной части) — клавиатура прячется.
            case Key.Enter when (ReferenceEquals(focused, MixedCashBox) || ReferenceEquals(focused, MixedNonCashBox))
                                && _viewModel.IsMixedMode && OperatingSystem.IsAndroid():
                e.Handled = true;
                FocusManager?.ClearFocus();
                break;

            case Key.Enter when (ReferenceEquals(focused, MixedCashBox) || ReferenceEquals(focused, MixedNonCashBox))
                                && _viewModel.IsMixedMode && _viewModel.MixedAmountsMatch:
                e.Handled = true;
                Pay();
                break;
        }
    }

    /// <summary>2026-10-30: true — клавишу нажали заново; false — это автоповтор удерживаемой клавиши (в Avalonia нет KeyEventArgs.IsRepeat).
    /// Признак «удерживается» снимается при отпускании клавиши и при потере активности окна.</summary>
    private bool FirstPressOfFunctionKey(Key key) => _heldFunctionKeys.Add(key);

    /// <summary>2026-10-30: «Напечатать чек» пишется на диск через 0,7 с после последнего изменения (и при закрытии окна), а не на каждое нажатие.</summary>
    private void SchedulePrintPrefSave()
    {
        _printPrefTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _printPrefTimer.Stop();
        _printPrefTimer.Tick -= OnPrintPrefTimer;
        _printPrefTimer.Tick += OnPrintPrefTimer;
        _printPrefTimer.Start();
    }

    private void OnPrintPrefTimer(object? sender, EventArgs e)
    {
        _printPrefTimer?.Stop();
        _viewModel.FlushPrintReceiptPreference();
    }

    /// <summary>2026-10-30: бейдж «Без связи» в шапке читает состояние связи, которое само не оповещает, — перечитываем раз в 2 с, пока окно открыто.</summary>
    private void StartOfflineWatch()
    {
        _lastOffline = _viewModel.IsOfflineMode;
        _offlineTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _offlineTimer.Tick -= OnOfflineTimer;
        _offlineTimer.Tick += OnOfflineTimer;
        _offlineTimer.Start();
    }

    private void OnOfflineTimer(object? sender, EventArgs e)
    {
        var now = _viewModel.IsOfflineMode;
        if (now == _lastOffline)
            return;
        _lastOffline = now;
        _viewModel.RefreshOfflineMode();
    }

    /// <summary>Переключает способ оплаты так же, как клик мышью (RadioButton.Toggle ставит
    /// IsChecked через SetCurrentValue — привязка к модели остаётся). Наличные сразу отдают фокус
    /// полю «Получено» с выделенной суммой — как при открытии окна: можно печатать сумму или
    /// жать Enter. Остальные способы получают фокус на своей кнопке.</summary>
    private bool MovePaymentMethod(int step)
    {
        var options = PaymentOptions;
        var current = Array.FindIndex(options, option => option.IsChecked == true);
        var next = current + step;
        if (current < 0 || next < 0 || next >= options.Length)
            return false;

        return SelectPaymentMethod(next);
    }

    /// <summary>2026-10-30: выбор способа по номеру плитки (0…3) — для F1–F4 и стрелок. Наличные отдают фокус полю «Получено».</summary>
    private bool SelectPaymentMethod(int next)
    {
        var options = PaymentOptions;
        if (next < 0 || next >= options.Length)
            return false;

        options[next].SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        if (_viewModel.IsCashMode)
        {
            CashReceivedBox.Focus(NavigationMethod.Directional);
            CashReceivedBox.SelectAll();
        }
        else
        {
            options[next].Focus(NavigationMethod.Directional);
        }
        return true;
    }

    /// <summary>Двигать курсор в поле «Получено» в эту сторону некуда: сумма выделена целиком
    /// или курсор уже в начале/конце.</summary>
    private bool IsCashCaretAtEdge(bool forward)
    {
        var length = CashReceivedBox.Text?.Length ?? 0;
        var start = Math.Min(CashReceivedBox.SelectionStart, CashReceivedBox.SelectionEnd);
        var end = Math.Max(CashReceivedBox.SelectionStart, CashReceivedBox.SelectionEnd);
        if (length == 0 || (start == 0 && end == length))
            return true;
        if (start != end)
            return false;
        return forward ? CashReceivedBox.CaretIndex >= length : CashReceivedBox.CaretIndex <= 0;
    }

    private void AttachCloseHandler()
    {
        _viewModel.RequestClose += async result =>
        {
            if (!result)
            {
                Close(false);
                return;
            }

            if (_viewModel.IsPrintReceiptEnabled && !HardwareModeHelper.IsPrinterPortConfigured())
            {
                var decision = await _dialogService.ShowPrinterNotConnectedAsync().ConfigureAwait(true);
                if (decision == PrinterNotConnectedResult.Cancel)
                    return;

                // 2026-09-29: только для этой оплаты — выбор кассира в «Напечатать чек» не меняем.
                _viewModel.SkipPrintForThisPayment();
            }

            // Clicking "Оплатить" here is already the cashier's confirmation — the extra
            // "Подтвердить оплату?" Да/Нет dialog this used to show was a redundant second
            // click on top of it.
            Close(true);
        };
    }

    // 2026-10-24 (приёмка, ПР-9): после Enter без клиента в «В долг» показывались две подсказки об одном и том же: тёмная
    // PayBlockedHint «Чтобы продать в долг, выберите клиента.» и красная ErrorMessage «Для продажи в долг выберите клиента.».
    // Пока видна подсказка, красную с тем же смыслом прячем; любые другие ошибки показываются как раньше.
    // Текст ошибки — тот же Tr.T, что в CheckoutViewModel.ExecutePay (модель не трогаем).
    private static bool IsDebtNeedsClientError(string? text) =>
        !string.IsNullOrEmpty(text) && text == Tr.T("Для продажи в долг выберите клиента.",
            "Карызга сатуу үчүн клиентти тандаңыз.",
            "Select a client to sell on credit.",
            "Veresiye satış için müşteri seçin.",
            "Qarzga sotish uchun mijozni tanlang.");

    // ── 2026-12-24 (аудит кассы №12, У-3): свёртка плашек над телом окна оплаты ─────────────────────────────────────────────
    private bool _warningsExpanded;

    /// <summary>Сколько плашек сейчас есть (по порядку важности: ошибка, цена/сумма сервера, «ниже закупки», список клиентов).</summary>
    public int ActiveWarningsCount => WarningSlots().Count(s => s.Active);

    // 2026-12-24 (аудит кассы №13, У-4): красная ошибка («Сервер не ответил», «Выберите клиента») — всегда главная и не сворачивается:
    // иначе при жёлтой «К оплате … (в чеке …)» кассир видел только «Ещё: 1» и не понимал, почему оплата не идёт. Порядок = порядок разметки.
    private IEnumerable<(Control Slot, bool Active)> WarningSlots()
    {
        yield return (WarnSlotError, ErrorText.IsVisible);
        yield return (WarnSlotPrice, WarnPrice.IsVisible);
        yield return (WarnSlotBelowCost, WarnBelowCost.IsVisible);
        yield return (WarnSlotClients, WarnClients.IsVisible || WarnClientsRetry.IsVisible);
    }

    /// <summary>Главная (первая) плашка видна всегда, остальные — только раскрытыми; кнопка «⚠ Ещё предупреждений: N» — при двух и больше.</summary>
    private void UpdateWarningsFold()
    {
        var slots = WarningSlots().ToList();
        var active = slots.Count(s => s.Active);
        if (active < 2)
            _warningsExpanded = false;
        var shown = 0;
        foreach (var (slot, isActive) in slots)
        {
            var main = isActive && shown == 0;
            if (isActive)
                shown++;
            slot.IsVisible = !isActive || main || _warningsExpanded;
        }
        var hidden = active - 1;
        MoreWarningsButton.IsVisible = active >= 2;
        MoreWarningsButton.Content = _warningsExpanded
            ? Tr.T("Свернуть предупреждения", "Эскертүүлөрдү жыйноо", "Collapse warnings", "Uyarıları daralt", "Ogohlantirishlarni yig'ish")
            : Tr.T($"⚠ Ещё предупреждений: {hidden} — показать", $"⚠ Дагы эскертүүлөр: {hidden} — көрсөтүү", $"⚠ More warnings: {hidden} — show",
                $"⚠ Diğer uyarılar: {hidden} — göster", $"⚠ Yana ogohlantirishlar: {hidden} — ko'rsatish");
        Avalonia.Automation.AutomationProperties.SetName(MoreWarningsButton, MoreWarningsButton.Content as string);
    }

    /// <summary>2026-12-24 (аудит кассы №12): в шаблоне флажка темы квадрат стоит в сетке высотой 32, прижатой к верху (значение шаблона, стиль его не перекрывает).
    /// При высоте флажка 44 квадрат оказывался на 6 px выше подписи — ставим сетку квадрата по центру.</summary>
    private static void CenterCheckBox(TemplateAppliedEventArgs e)
    {
        if (e.NameScope.Find<Control>("NormalRectangle")?.Parent is Control boxHost)
            boxHost.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
    }

    private void MoreWarnings_Click(object? sender, RoutedEventArgs e)
    {
        _warningsExpanded = !_warningsExpanded;
        UpdateWarningsFold();
    }

    private void UpdateErrorVisibility()
    {
        var hintShown = _viewModel.HasPayBlockedHint && _viewModel.IsDebtMode && !_viewModel.HasSelectedClient;
        // 2026-10-27 (приёмка 1.17.63, Д-9): «Введите сумму, полученную наличными.» показывалось дважды — подсказкой и красной ошибкой после Enter.
        // Красная ошибка с тем же текстом, что подсказка над ней, не показывается.
        var sameAsHint = _viewModel.HasPayBlockedHint && string.Equals(_viewModel.ErrorMessage, _viewModel.PayBlockedHint, StringComparison.Ordinal);
        ErrorText.IsVisible = _viewModel.HasError && !(hintShown && IsDebtNeedsClientError(_viewModel.ErrorMessage)) && !sameAsHint;
    }

    /// <summary>2026-10-21 (пакет 6, п. 27): «Консультант: Айгерим» / «Консультант: не выбран — выбрать» над кнопками.</summary>
    private void UpdateConsultantSummary()
    {
        var name = _viewModel.IsConsultantEnabled ? _viewModel.SelectedConsultant?.Name : null;
        ConsultantSummaryText.Text = _viewModel.ConsultantTitleText + ": " + (string.IsNullOrWhiteSpace(name)
            ? Tr.T("не выбран — выбрать ›", "тандалган жок — тандоо ›", "not chosen — choose ›", "seçilmedi — seç ›", "tanlanmagan — tanlash ›")
            : name + "  ›");
    }

    /// <summary>2026-10-22 (аудит новой сборки, П4): строка «Консультант: …» над кнопками нужна, пока блок консультанта не виден
    /// на экране (он внизу прокрутки). Когда блок на виду — строка скрыта: слово «Консультант» не стоит дважды, подвал ниже.</summary>
    private void UpdateConsultantSummaryVisibility()
    {
        var show = _viewModel.ShowConsultantSection;
        if (show && ConsultantSection.IsEffectivelyVisible && ConsultantSection.Bounds.Height > 0
            && ConsultantSection.TranslatePoint(new Point(0, 0), ContentScroll) is { } top)
        {
            // Гистерезис: пока строка показана, окно прокрутки ниже на её высоту — считаем по высоте «как без неё», иначе на границе мигало бы.
            var viewport = ContentScroll.Viewport.Height + (ConsultantSummaryButton.IsVisible ? ConsultantSummaryButton.Bounds.Height + 6 : 0);
            var inView = viewport > 0 && top.Y >= 0 && top.Y + Math.Min(ConsultantSection.Bounds.Height, 64) <= viewport + 1;
            show = !inView;
        }
        if (ConsultantSummaryButton.IsVisible != show)
            ConsultantSummaryButton.IsVisible = show;
    }

    /// <summary>2026-10-21: касание строки консультанта — прокрутка к его блоку (он внизу прокручиваемой части).</summary>
    private void ConsultantSummary_Click(object? sender, RoutedEventArgs e)
    {
        if (!_viewModel.IsConsultantEnabled)
            _viewModel.IsConsultantEnabled = true;
        Dispatcher.UIThread.Post(() => ConsultantSection.BringIntoView(), DispatcherPriority.Background);
    }

    public string PaymentMethodKey => _viewModel.PaymentMethod;

    public bool IsPrintReceiptEnabled => _viewModel.IsPrintReceiptEnabled;

    public string CashReceivedForApi
    {
        get
        {
            if (_viewModel.PaymentMethod == "cash")
            {
                var normalized = CheckoutValidation.NormalizeDecimal(_viewModel.CashReceived);
                var total = _viewModel.EffectiveTotalDue;
                return string.IsNullOrEmpty(normalized)
                    ? total.ToString("0.00", CultureInfo.InvariantCulture)
                    : normalized;
            }

            return "0.00";
        }
    }

    // 2026-11-01 (контрольный аудит, К-17): Esc/«Отмена» с выбранным клиентом, «в долг» или смешанной оплатой сбрасывал всё без вопроса — теперь спрашиваем.
    private bool _cancelAsking;

    private async void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        if (!(_viewModel.HasSelectedClient || _viewModel.IsDebtMode || _viewModel.IsMixedMode))
        {
            Close(false);
            return;
        }
        if (_cancelAsking)
            return;
        _cancelAsking = true;
        try
        {
            var close = await PosConfirmDialog.ShowModalAsync(this,
                Tr.T("Закрыть оплату?", "Төлөмдү жабабызбы?", "Close the payment?", "Ödeme kapatılsın mı?", "To'lov yopilsinmi?"),
                Tr.T("Выбранный клиент, «в долг» и смешанная оплата будут сброшены.", "Тандалган кардар, «карызга» жана аралаш төлөм алынып салынат.",
                    "The selected customer, “on credit” and mixed payment will be reset.", "Seçilen müşteri, «veresiye» ve karma ödeme sıfırlanacak.",
                    "Tanlangan mijoz, «qarzga» va aralash to'lov bekor qilinadi."),
                Tr.T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"), Tr.T("Остаться", "Калуу", "Stay", "Kal", "Qolish")).ConfigureAwait(true);
            if (close)
                Close(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 2026-12-24 (аудит кассы №14, п. 7): async void без catch — ошибка окна вопроса роняла кассу посреди оплаты. Теперь — журнал и понятная строка в окне оплаты.
            PosLogger.Log($"[PAYMENT] Окно оплаты: вопрос «Закрыть оплату?» не показан: {ex}", "WARNING");
            _viewModel.ErrorMessage = Tr.T("Не удалось закрыть оплату: ", "Төлөмдү жабуу мүмкүн болгон жок: ", "Could not close the payment: ",
                "Ödeme kapatılamadı: ", "To'lovni yopib bo'lmadi: ") + ServerOutageMonitor.UserText(ex);
        }
        finally
        {
            _cancelAsking = false;
        }
    }

    /// <summary>2026-10-30: «Списать N F6» — списать столько бонусов, сколько можно (или снять списание); то же, что ввести число в поле бонусов.</summary>
    private void RedeemPoints_Click(object? sender, RoutedEventArgs e) => _viewModel.ToggleRedeemAllPoints();

    // ------------------------------------------------------------------ 2026-11-12: «Показать QR крупнее» (один экран)
    private bool _qrOverlayOpen;
    private bool _lastShowQrLarge;
    private double? _minHeightBeforeQr;

    /// <summary>Открыт ли «QR крупнее» (для стенда проверки).</summary>
    internal bool IsQrOverlayOpen => _qrOverlayOpen;

    private void ShowQrLarge_Click(object? sender, RoutedEventArgs e) => SetQrOverlay(true);

    private void QrOverlay_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
        SetQrOverlay(false);
    }

    /// <summary>QR на всё окно оплаты: на это время окно вытягивается на всю доступную высоту (прилипшее — через ApplyDock, иначе — до MaxHeight),
    /// после закрытия высота прежняя.</summary>
    internal void SetQrOverlay(bool open)
    {
        if (_qrOverlayOpen == open)
            return;
        _qrOverlayOpen = open;
        QrOverlay.IsVisible = open;
        if (_dockOwner is { } dockOwner)
        {
            ApplyDock(dockOwner);
            return;
        }
        if (open)
        {
            _minHeightBeforeQr = MinHeight;
            if (double.IsFinite(MaxHeight) && MaxHeight > MinHeight)
                MinHeight = MaxHeight;
        }
        else if (_minHeightBeforeQr is { } previous)
        {
            MinHeight = previous;
            _minHeightBeforeQr = null;
        }
    }

    private async void ChooseClient_Click(object? sender, RoutedEventArgs e)
    {
        // 2026-12-24 (аудит кассы №14, п. 7): async void без catch — сбой выбора клиента (сеть, окно) ронял кассу посреди оплаты.
        // Теперь — журнал и понятная строка в окне оплаты (как остальные ошибки оплаты); отмена — молча.
        try
        {
            await ClientPickerDialog.Open(this, _viewModel).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"[PAYMENT] Окно оплаты: выбор клиента не открылся: {ex}", "WARNING");
            _viewModel.ErrorMessage = Tr.T("Не удалось открыть выбор клиента: ", "Кардар тандоону ачуу мүмкүн болгон жок: ", "Could not open the customer picker: ",
                "Müşteri seçimi açılamadı: ", "Mijoz tanlashni ochib bo'lmadi: ") + ServerOutageMonitor.UserText(ex);
        }
        RestoreFocusAfterClientPicker();
    }

    /// <summary>2026-10-23 (ТЗ компактной оплаты): карточка выбора клиента закрылась — фокус возвращается в окно оплаты: наличные — в «Получено»
    /// с выделенной суммой (не Android), иначе — на выбранную плитку способа оплаты. Тогда Enter = «Оплатить», а не повторное открытие выбора
    /// клиента (фокус оставался на кнопке «Выбрать клиента»).</summary>
    private void RestoreFocusAfterClientPicker() =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible)
                return;
            if (_viewModel.IsCashMode && !OperatingSystem.IsAndroid())
            {
                CashReceivedBox.Focus();
                CashReceivedBox.SelectAll();
            }
            else
            {
                Array.Find(PaymentOptions, option => option.IsChecked == true)?.Focus();
            }
        }, DispatcherPriority.Loaded);

    // ------------------------------------------------------------------ окно у края главного окна
    // 2026-10-17, редизайн (этап 2), макет Pay: оплата — окном справа в главном окне, чек кассы остаётся виден. Окно по-прежнему
    // модальное (ShowDialog), меняются только его место и размер. Деньги, привязки и клавиши не затронуты.
    // 2026-10-23 (ТЗ компактной оплаты): раньше окно было «панелью во всю высоту» главного окна (Height = MaxHeight = высота клиентской
    // области) — на 1296×879 всегда 879 px, внизу пустота, на 1024×600 всегда прокрутка. Теперь высота — по содержимому
    // (SizeToContent=Height, потолок MaxHeight), низ окна прижат к низу главного окна, а при ширине главного окна от 1000 окно в две колонки.

    /// <summary>Уже/ниже этого главное окно — окно оплаты не прилипает, стоит по центру, как раньше.</summary>
    private const double MinDockOwnerWidth = 760;
    private const double MinDockOwnerHeight = 480;

    /// <summary>От этой ширины главного окна окно оплаты — в две колонки (класс two-col), уже — в одну.</summary>
    private const double TwoColOwnerWidth = 1000;

    /// <summary>2026-10-30: главное окно ниже этого (800×480) при ширине 760…999 — оплата занимает всю ширину в две колонки.</summary>
    private const double FullWidthOwnerHeight = 560;

    /// <summary>Ширина самого окна оплаты, от которой не прилипшее окно (Android-планшет, маленькое главное окно) тоже делится на две колонки.</summary>
    private const double TwoColWindowWidth = 680;

    /// <summary>Отступ окна от края главного окна: снизу и сверху (для потолка высоты) и справа, когда чека слева нет.</summary>
    private const double DockMargin = 8;

    /// <summary>Ниже этой доступной высоты окно плотнее (класс compact): 1366×768 даёт ≈ 712.</summary>
    private const double CompactPanelHeight = 760;

    /// <summary>Ниже этой доступной высоты — самый плотный вид (класс tiny): моноблок 1024×600.</summary>
    private const double TinyPanelHeight = 650;

    /// <summary>Высота окна, которую ещё не успели измерить (до показа): по ней первый раз ставится низ окна, после показа место уточняется.</summary>
    private const double GuessWindowHeight = 460;

    /// <summary>2026-11-06 (Д4-14): постоянная высота окна оплаты — по самому высокому способу («В долг»: ≈ 640 в одной колонке, ≈ 560 в двух), а не по содержимому:
    /// раньше высота прыгала (486 / 416 / 526 / 641) вместе с кнопкой «Оплатить», и рука промахивалась. Ниже доступной высоты (моноблок 1024×600) — вся доступная высота;
    /// выше (рассрочка с таблицей) окно по-прежнему растёт до потолка, дальше прокрутка.</summary>
    /// 2026-11-20 (жалоба владельца «при оплате безнал окно резко меняет размер»): высота окна теперь ЗАДАНА (Height), а не по содержимому. Причина прыжка:
    /// у вкладки «Безналичные → QR» содержимое выше всех остальных (QR 300 + рамка, сумма, банк, кнопка ≈ 870), и окно с SizeToContent на ней вытягивалось до потолка
    /// (498 → 752 на 1366×768, 372 → 584 на 1024×600), а при переходе на другой способ сжималось обратно — и сдвигалось по вертикали. Теперь высота одна для всех
    /// способов — по самой высокой вкладке (QR), но не выше рабочей области: на маленьком экране это вся доступная высота, лишнее прокручивается в теле, подвал «Отмена / Оплатить» закреплён.
    private const double FixedPanelHeightOneCol = 960;
    private const double FixedPanelHeightTwoCol = 880;

    private Window? _dockOwner;
    private bool _redockQueued;
    /// <summary>2026-10-27: режим «прижимать к низу» из payment_dialog_position.json (читается при открытии окна).</summary>
    private bool _bottomDock;
    /// <summary>2026-10-30: смещение, оставленное перетаскиванием за шапку (из payment_dialog_position.json), и обычное место окна без него.</summary>
    private int _userDx, _userDy, _dockX, _dockY;

    /// <summary>Окно оплаты перетащили за шапку (DialogDragHelper уже вернул его в рабочую область) — запоминаем смещение от обычного места.
    /// Только когда окно прилипло к главному (иначе обычного места нет).</summary>
    private void OnUserMoved(Window _)
    {
        if (_dockOwner is null)
            return;
        _userDx = Position.X - _dockX;
        _userDy = Position.Y - _dockY;
        PaymentDockPlacement.WriteOffset(_userDx, _userDy);
    }

    /// <summary>Ширина окна в одну колонку: треть главного окна, но 400…480 точек (на 1024 — 400, на 1366 — 451,
    /// с 1455 — 480) и не шире самого окна.</summary>
    internal static double PanelWidthFor(double ownerWidth) =>
        Math.Min(ownerWidth, Math.Clamp(Math.Round(ownerWidth * 0.33), 400, 480));

    /// <summary>Ширина окна в две колонки: 66 % главного окна, но 800…880 точек (1296 — 855, 1024 — 800).
    /// 2026-10-30 (редизайн): было 60 % и 680…800 — четыре плитки способов в ряд при 680–740 не вмещали слово «Безналичные».</summary>
    internal static double TwoColWidthFor(double ownerWidth) =>
        Math.Min(ownerWidth - 2 * DockMargin, Math.Clamp(Math.Round(ownerWidth * 0.66), 800, 880));

    /// <summary>Ставит окно оплаты у правого края главного окна (вызывать до ShowDialog — так окно
    /// сразу появляется на месте, без прыжка из центра). Если справа на главном экране чек (раскладки
    /// «Классика», «Карточки», «Минимал», «Профи») и слева от него хватает места, окно встаёт вплотную слева от чека — чек виден.
    /// Нет подходящего окна (маленькое, свёрнуто, экран покупателя) или Android — false, окно по центру.</summary>
    public bool DockTo(Window owner)
    {
        if (OperatingSystem.IsAndroid())
            return false;
        _bottomDock = PaymentDockPlacement.ReadBottomMode();
        (_userDx, _userDy) = PaymentDockPlacement.ReadOffset(); // 2026-10-30: место после перетаскивания
        var target = IsDockable(owner) ? owner : MainKassaWindow(owner);
        if (target is null || !ApplyDock(target))
            return false;
        if (!ReferenceEquals(_dockOwner, target))
        {
            DetachDockOwner();
            _dockOwner = target;
            target.PositionChanged += DockOwner_PositionChanged;
            target.PropertyChanged += DockOwner_PropertyChanged;
        }
        return true;
    }

    private static Window? MainKassaWindow(Window owner)
    {
        // 2026-10-21: на Android окна — слои (NurMarketKassa.Window), панель оплаты не прилипает (DockTo → false); иначе CS1503.
#if NURANDROID
        return null;
#else
        var main = (Avalonia.Application.Current?.ApplicationLifetime
            as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        return main is not null && !ReferenceEquals(main, owner) && IsDockable(main) ? main : null;
#endif
    }

    private static bool IsDockable(Window window) =>
        window.IsVisible
        && window.WindowState != WindowState.Minimized
        && !window.GetType().Name.Contains("CustomerDisplay", StringComparison.Ordinal)
        && window.ClientSize.Width >= MinDockOwnerWidth
        && window.ClientSize.Height >= MinDockOwnerHeight;

    /// <summary>2026-12-03 (живая проверка: своя клавиатура на 1920×1080 закрывала «Оплатить» и «Отмену»): прилипшее окно оплаты встаёт над ней — подвал закреплён,
    /// тело прокручивается; клавиатуру спрятали — прежнее место. false — окно не прилипло, его двигает сама клавиатура.</summary>
    bool IOwnKeyboardAware.ArrangeForKeyboard() => _dockOwner is { } dockOwner && ApplyDock(dockOwner);

    /// <summary>Область без полосы, занятой своей клавиатурой.</summary>
    private static PixelRect AboveKeyboard(PixelRect area) =>
        OwnKeyboard.Occupied is { } keyboard && keyboard.Y < area.Bottom && keyboard.Y > area.Y
            ? new PixelRect(area.X, area.Y, area.Width, keyboard.Y - area.Y)
            : area;

    /// <summary>Считает и ставит место и размер окна по клиентской области окна target (в пределах рабочей области его экрана):
    /// ширина и число колонок — по ширине главного окна; потолок высоты (MaxHeight) — его высота минус 2×8; по вертикали — по центру
    /// клиентской области (2026-10-27; при области ниже 700 или в режиме «bottom» — низ окна у низа области минус 8); по горизонтали — слева от чека, если он справа и слева от него хватает места, иначе — у правого края минус 8.</summary>
    private bool ApplyDock(Window target)
    {
        try
        {
            if (!IsDockable(target))
                return false;
            var client = target.ClientSize;
            var twoCol = client.Width >= TwoColOwnerWidth;
            var width = twoCol ? TwoColWidthFor(client.Width) : PanelWidthFor(client.Width);
            // 2026-10-30 (редизайн оплаты): очень низкое главное окно (800×480) — оплата во всю ширину в две колонки (как в макете s800), а не узкая колонка с прокруткой.
            if (!twoCol && client.Width >= MinDockOwnerWidth && client.Height < FullWidthOwnerHeight)
            {
                twoCol = true;
                width = client.Width - 2 * DockMargin;
            }
            var left = client.Width - DockMargin - width;

            var receipt = FindReceipt(target);
            if (receipt.Span is { } span && span.Width > 0)
            {
                // Чек хотя бы на четверть ушёл бы под окно, а слева от него есть место — ставим окно левым краем чека, чек виден.
                var overlap = Math.Min(client.Width, span.Right) - Math.Max(left, span.Left);
                if (overlap > span.Width * 0.25 && span.Left >= width + DockMargin)
                    left = span.Left - width;
            }
            ShowLinesCount(receipt.Lines);

            var scaling = target.RenderScaling > 0 ? target.RenderScaling : 1.0;
            var origin = target.PointToScreen(new Point(0, 0));
            var area = new PixelRect(origin, new PixelSize((int)Math.Round(client.Width * scaling), (int)Math.Round(client.Height * scaling)));
            var screen = target.Screens.ScreenFromWindow(target);
            if (screen is not null)
                area = area.Intersect(screen.WorkingArea);
            area = AboveKeyboard(area);
            if (area.Width < 300 * scaling || area.Height < 360 * scaling)
                return false;

            // Потолок высоты: доступная область минус отступы сверху и снизу; от него считаются плотность (compact/tiny) и прокрутка тела.
            var maxHeight = area.Height / scaling - 2 * DockMargin;
            var fixedHeight = Math.Min(maxHeight, twoCol ? FixedPanelHeightTwoCol : FixedPanelHeightOneCol);
            var height = _qrOverlayOpen ? maxHeight : fixedHeight; // 2026-11-20: высота известна заранее — окно не прыгает при первом показе и при смене способа

            var x = origin.X + (int)Math.Round(left * scaling);
            x = Math.Clamp(x, area.X, Math.Max(area.X, area.Right - (int)Math.Round(width * scaling)));
            // 2026-10-27, жалоба владельца «почему окно оплаты вниз ушло??»: по умолчанию окно по центру области по вертикали
            // (на низкой области < 700 и в режиме «прижимать к низу» — низ окна у низа области, как раньше).
            var y = PaymentDockPlacement.ComputeY(area.Y, area.Bottom, height, scaling, client.Height, DockMargin, _bottomDock);
            // 2026-10-30 («модалка не двигается!!!»): обычное место запоминаем, окно перетащили за шапку — ставим со смещением
            // (в пределах рабочей области экрана, чтобы шапка была достижима).
            _dockX = x;
            _dockY = y;
            if ((_userDx != 0 || _userDy != 0) && screen is not null)
            {
                var wa = AboveKeyboard(screen.WorkingArea);
                var wPx = (int)Math.Round(width * scaling);
                var hPx = (int)Math.Round(height * scaling);
                x = Math.Clamp(x + _userDx, wa.X, Math.Max(wa.X, wa.Right - wPx));
                y = Math.Clamp(y + _userDy, wa.Y, Math.Max(wa.Y, wa.Bottom - hPx));
            }

            // 2026-11-20: высота задана, а не по содержимому (см. FixedPanelHeightTwoCol) — размер окна не зависит от способа оплаты, вкладки, банка и QR.
            SizeToContent = SizeToContent.Manual;
            WindowStartupLocation = WindowStartupLocation.Manual;
            MinWidth = 0;
            MinHeight = _qrOverlayOpen ? maxHeight : fixedHeight; // 2026-11-06 (Д4-14): постоянная высота; 2026-11-12: «QR крупнее» — вся доступная высота
            MaxWidth = width;
            MaxHeight = maxHeight;
            var targetHeight = _qrOverlayOpen ? maxHeight : fixedHeight;
            if (double.IsNaN(Height) || Math.Abs(Height - targetHeight) > 0.5)
                Height = targetHeight;
            if (double.IsNaN(Width) || Math.Abs(Width - width) > 0.5)
                Width = width; // 2026-10-23: ту же ширину заново не ставим — иначе бесконечный пересчёт («качели»)
            Position = new PixelPoint(x, y);
            Classes.Set("two-col", twoCol);
            Classes.Set("compact", maxHeight < CompactPanelHeight);
            Classes.Set("tiny", maxHeight < TinyPanelHeight); // 2026-10-23: моноблок 1024×600 (аудит круг 3, Б-6)
            return true;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Окно оплаты: место окна: {ex.Message}", "WARNING");
            return false;
        }
    }

    /// <summary>2026-10-23 (ТЗ компактной оплаты): высота окна изменилась — окно у края главного окна ставится заново (низ на месте, рост вверх);
    /// не прилипшее окно (Android, маленькое главное окно) делится на две колонки по своей фактической ширине.</summary>
    private void OnOwnSizeChanged(SizeChangedEventArgs e)
    {
        if (_dockOwner is not null)
        {
            if (e.HeightChanged)
                QueueRedock();
            return;
        }
        var twoCol = Bounds.Width >= TwoColWindowWidth;
        if (Classes.Contains("two-col") != twoCol)
            Classes.Set("two-col", twoCol);
    }

    /// <summary>2026-10-30 (редизайн оплаты): окно не прилипло к главному (главное окно ниже 480 — экран 800×480, свёрнуто, экран покупателя): плотность по
    /// высоте рабочей области экрана (compact / tiny, как в ApplyDock), а на невысоком широком экране — две колонки во всю ширину, чтобы всё помещалось.
    /// Размеры области можно передать (стенд проверки).</summary>
    internal void ApplyUndockedFit(double? availW = null, double? availH = null)
    {
        try
        {
            if (OperatingSystem.IsAndroid())
                return;
            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (availW is null || availH is null)
            {
                if (screen is null || screen.Scaling <= 0)
                    return;
                availW = screen.WorkingArea.Width / screen.Scaling - 2 * DockMargin;
                availH = screen.WorkingArea.Height / screen.Scaling - 2 * DockMargin;
            }
            Classes.Set("compact", availH.Value < CompactPanelHeight);
            Classes.Set("tiny", availH.Value < TinyPanelHeight);
            var wideFit = availW.Value >= TwoColWindowWidth + 40 && availH.Value < TinyPanelHeight;
            MinHeight = Math.Min(availH.Value, wideFit ? FixedPanelHeightTwoCol : FixedPanelHeightOneCol); // 2026-11-06 (Д4-14): постоянная высота и не прилипшего окна
            // 2026-11-20: и у не прилипшего окна высота задана, а не по содержимому (см. FixedPanelHeightTwoCol).
            SizeToContent = SizeToContent.Manual;
            Height = MinHeight;
            if (availW.Value >= TwoColWindowWidth + 40 && availH.Value < TinyPanelHeight)
            {
                var width = Math.Min(availW.Value, 800);
                MaxWidth = width;
                Width = width;
                if (screen is not null)
                {
                    var wa = screen.WorkingArea;
                    Position = new PixelPoint(wa.X + (int)Math.Round((wa.Width - width * screen.Scaling) / 2), Position.Y);
                }
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Окно оплаты: подгонка под экран: {ex.Message}", "WARNING");
        }
    }

    /// <summary>Строки чека на главном экране — список, привязанный к строкам корзины (CartLineItemVm),
    /// во всех шести раскладках. Берём самый крупный видимый: его левый и правый край в точках окна.</summary>
    private static (Rect? Span, int Lines) FindReceipt(Window target)
    {
        Rect? best = null;
        var lines = 0;
        foreach (var items in target.GetVisualDescendants().OfType<ItemsControl>())
        {
            if (items.ItemsSource is not IEnumerable<CartLineItemVm> || !items.IsEffectivelyVisible
                || items.Bounds.Width < 80 || items.TransformToVisual(target) is not { } transform)
                continue;
            var rect = new Rect(items.Bounds.Size).TransformToAABB(transform);
            if (best is { } b && b.Width * b.Height >= rect.Width * rect.Height)
                continue;
            best = rect;
            lines = items.ItemsSource is System.Collections.ICollection collection ? collection.Count : 0;
        }
        return (best, lines);
    }

    /// <summary>Подзаголовок «3 позиции» (номера чека до оплаты ещё нет — его даёт сервер).</summary>
    private void ShowLinesCount(int lines)
    {
        if (lines <= 0)
            return;
        var mod10 = lines % 10;
        var mod100 = lines % 100;
        var ru = mod10 == 1 && mod100 != 11 ? "позиция"
            : mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14 ? "позиции"
            : "позиций";
        // 2026-10-22 (аудит новой сборки, П4): ky — «сап» вместо русского «позиция». 2026-10-23: «· 3 позиции» стоит рядом с заголовком в одной строке.
        LinesText.Text = "· " + Tr.T($"{lines} {ru}", $"{lines} сап",
            lines == 1 ? "1 item" : $"{lines} items",
            $"{lines} ürün", $"{lines} ta pozitsiya");
        LinesText.IsVisible = true;
        SubtitleText.IsVisible = false;
    }

    private void DockOwner_PositionChanged(object? sender, PixelPointEventArgs e) => QueueRedock();

    private void DockOwner_PropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // 2026-10-21: у TopLevel оболочки Android нет ClientSizeProperty (CS0117); там панель не прилипает вовсе.
#if NURANDROID
        if (e.Property == WindowStateProperty)
#else
        if (e.Property == TopLevel.ClientSizeProperty || e.Property == WindowStateProperty)
#endif
            QueueRedock();
    }

    /// <summary>Главное окно сдвинули/изменили размер — панель за ним (один раз на пачку событий).</summary>
    private void QueueRedock()
    {
        if (_redockQueued)
            return;
        _redockQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _redockQueued = false;
            if (_dockOwner is { } dockOwner && IsVisible)
                ApplyDock(dockOwner);
        }, DispatcherPriority.Background);
    }

    internal void DetachDockOwner()
    {
        if (_dockOwner is not { } dockOwner)
            return;
        dockOwner.PositionChanged -= DockOwner_PositionChanged;
        dockOwner.PropertyChanged -= DockOwner_PropertyChanged;
        _dockOwner = null;
    }
}
