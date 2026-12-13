using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Billing;
using Path = Avalonia.Controls.Shapes.Path;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-10 (ТЗ бэкенда 10.12: оплата подписки через ELQR в бою для всех; сервер нового не требует — опрос GET billing/invoices/{id}/ раз в 3 с).
/// Экран оплаты по статусам счёта:
/// paid — опрос и таймер стоят; QR гаснет (прозрачность 1→0 и масштаб 1→0,9, 200 мс); на его месте зелёный круг ⌀ 96 (#16A34A, масштаб 0,6→1,05→1, 350 мс), затем белая галочка «рисуется» слева направо (300 мс);
/// под ней «Оплачено», «Подписка продлена до ДД.ММ.ГГГГ», «Квитанция отправлена на почту» (появление 200 мс); пауза 2 с; весь блок гаснет (400 мс) и окно возвращается на экран «Подписка» с новой датой.
/// Нажатие на круг или «Готово» — перейти сразу. Без звуков и конфетти;
/// expired / error / cancelled — QR бледнеет (0,3), поверх сообщение и кнопка («Новый QR» / «Попробовать снова» — новый счёт, старый не используется);
/// processing — QR остаётся, под ним «Банк проверяет оплату…» с крутилкой.
/// Лёгкость для Android и слабых ПК: анимации — только на время перехода (без бесконечных); при «режиме слабого устройства» / выключенных анимациях Windows сразу итоговый вид;
/// крутилка — таймер 50 мс только пока статус processing, останавливается при смене статуса и закрытии окна.</summary>
public sealed partial class SubscriptionWindow
{
    /// <summary>Этап экрана «Оплачено» (для проверок).</summary>
    public enum PaidPhase { None, QrOut, Circle, Check, Hold, Leaving, Finished }

    public const int QrOutMs = 200, CircleMs = 350, CheckMs = 300, TextMs = 200, LeaveMs = 400;
    private const double QrDimmedOpacity = 0.3;
    private const double CheckDashOff = 8; // штрих [8,8] в долях толщины: смещение 8 — галочки нет, 0 — вся

    private static readonly IBrush SuccessGreen = new SolidColorBrush(Color.Parse("#16A34A"));

    // Для экрана «Банк проверяет оплату…» и пр. (создаются в BuildPaidParts)
    private readonly Grid _qrHost = new() { Width = 216, Height = 216, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private Border _qrOverlay = null!;
    private TextBlock _overlayText = null!;
    private StackPanel _processingRow = null!;
    private Control _spinner = null!;
    private TextBlock _processingText = null!;
    private readonly DispatcherTimer _spinnerTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private double _spinnerAngle;

    private StackPanel _donePanel = null!;
    private Border _doneCircle = null!;
    private Path _doneCheck = null!;
    private StackPanel _doneTexts = null!;
    private TextBlock _doneTitle = null!;
    private TextBlock _doneUntil = null!;
    private TextBlock _doneReceipt = null!;

    private CancellationTokenSource? _paidCts;
    private Task? _paidTask;
    private bool _paidSkip;
    private bool _doneActive;
    private bool? _animationsOn;
    private PaidPhase _paidPhase = PaidPhase.None;

    /// <summary>Анимировать ли переходы. По умолчанию — если не включён «режим слабого устройства» и в Windows не выключены эффекты анимации. Тесты задают явно.</summary>
    public bool AnimationsOn
    {
        get => _animationsOn ?? !ModalMotion.ReduceMotion;
        set => _animationsOn = value;
    }

    /// <summary>Пауза на экране «Оплачено» (по ТЗ — около 2 секунд).</summary>
    public TimeSpan PaidHold { get; set; } = TimeSpan.FromSeconds(2);

    // ── Для проверок ─────────────────────────────────────────────────────────────
    public PaidPhase CurrentPaidPhase => _paidPhase;
    public string? PaidError { get; private set; }
    public Task PaidSequenceForTest => _paidTask ?? Task.CompletedTask;
    public bool DoneVisible => _donePanel.IsVisible;
    public string DoneTitleText => _doneTitle.Text ?? "";
    public string DoneUntilText => _doneUntil.IsVisible ? _doneUntil.Text ?? "" : "";
    public string DoneReceiptText => _doneReceipt.Text ?? "";
    public double DoneOpacity => _donePanel.Opacity;
    public bool QrDimmed => _qrBox.IsVisible && _qrBox.Opacity < 0.5;
    public bool OverlayVisible => _qrOverlay.IsVisible;
    public string OverlayText => _qrOverlay.IsVisible ? _overlayText.Text ?? "" : "";
    public string OverlayButtonText => _btnNew.IsVisible ? UiDriveText(_btnNew) : "";
    public bool ProcessingVisible => _processingRow.IsVisible;
    public string ProcessingText => _processingText.Text ?? "";
    public bool SpinnerRunning => _spinnerTimer.IsEnabled;
    public bool DoneButtonVisible => _btnDone.IsVisible;
    public Task NewQrForTestAsync() => NewQrAsync();
    public void SkipPaidForTest() => SkipPaid();

    private static string UiDriveText(Button b) => b.Content as string ?? b.Content?.ToString() ?? "";

    private static string PaymentFailedText() => T("Оплата не прошла. Деньги не списаны", "Төлөм өткөн жок. Акча алынган жок", "Payment failed. No money was charged", "Ödeme başarısız. Para çekilmedi", "To'lov o'tmadi. Pul yechilmadi");

    private static string TryAgainText() => T("Попробовать снова", "Кайра аракет кылуу", "Try again", "Tekrar dene", "Qayta urinib ko'ring");

    // ── Сборка частей ───────────────────────────────────────────────────────────────

    private void BuildPaidParts()
    {
        // Поверх бледного QR — карточка с сообщением и кнопкой (по краям QR остаётся виден).
        _overlayText = Txt("NurFontBody", FontWeight.SemiBold);
        _overlayText.TextAlignment = TextAlignment.Center;
        var card = new StackPanel { Spacing = 8, Children = { _overlayText, _btnNew } };
        _btnNew.HorizontalAlignment = HorizontalAlignment.Center;
        _qrOverlay = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10), Margin = new Thickness(14), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, Child = card, IsVisible = false };
        _qrOverlay.Bind(Border.BackgroundProperty, _qrOverlay.GetResourceObservable("BrushPanel"));

        // «Банк проверяет оплату…» с крутилкой — под QR.
        var spinnerHolder = new Grid { Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Center };
        var track = new Ellipse { StrokeThickness = 3 };
        track.Bind(Shape.StrokeProperty, track.GetResourceObservable("BrushAccentSoft"));
        var arc = new Path { Data = Geometry.Parse("M 11,2 A 9,9 0 0 1 20,11"), StrokeThickness = 3, StrokeLineCap = PenLineCap.Round, RenderTransform = new RotateTransform(), Margin = new Thickness(0) };
        arc.Bind(Shape.StrokeProperty, arc.GetResourceObservable("BrushAccent"));
        spinnerHolder.Children.Add(track);
        spinnerHolder.Children.Add(arc);
        _spinner = arc;
        _processingText = Txt("NurFontCaption", brush: "BrushTextSoft");
        _processingText.Text = T("Банк проверяет оплату…", "Банк төлөмдү текшерүүдө…", "The bank is checking the payment…", "Banka ödemeyi kontrol ediyor…", "Bank to'lovni tekshirmoqda…");
        _processingText.Width = 170;
        _processingRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, IsVisible = false, Children = { spinnerHolder, _processingText } };
        _spinnerTimer.Tick += (_, _) =>
        {
            _spinnerAngle = (_spinnerAngle + 30) % 360;
            if (_spinner.RenderTransform is RotateTransform r)
                r.Angle = _spinnerAngle;
        };

        // «Оплачено»: круг ⌀ 96, галочка, три строки.
        _doneCheck = new Path
        {
            Data = Geometry.Parse("M 12,25 L 21,34 L 37,15"), Width = 48, Height = 48, Stroke = Brushes.White, StrokeThickness = 5,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, StrokeDashArray = new AvaloniaList<double> { 8, 8 }, StrokeDashOffset = CheckDashOff, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        _doneCircle = new Border { Width = 96, Height = 96, CornerRadius = new CornerRadius(48), Background = SuccessGreen, HorizontalAlignment = HorizontalAlignment.Center, Child = _doneCheck, Cursor = new Cursor(StandardCursorType.Hand) };
        _doneCircle.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            SkipPaid(); // нажатие на галочку — закрыть сразу
        };
        _doneTitle = Txt("NurFontTitle", FontWeight.Bold);
        _doneTitle.Text = T("Оплачено", "Төлөндү", "Paid", "Ödendi", "To'landi");
        _doneTitle.TextAlignment = TextAlignment.Center;
        _doneUntil = Txt("NurFontBody", FontWeight.SemiBold);
        _doneUntil.TextAlignment = TextAlignment.Center;
        _doneReceipt = Txt("NurFontCaption", brush: "BrushTextSoft");
        _doneReceipt.Text = T("Квитанция отправлена на почту", "Квитанция почтага жөнөтүлдү", "The receipt was sent by email", "Makbuz e-postayla gönderildi", "Kvitansiya pochtaga yuborildi");
        _doneReceipt.TextAlignment = TextAlignment.Center;
        _doneTexts = new StackPanel { Spacing = 4, Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Children = { _doneTitle, _doneUntil, _doneReceipt } };
        _donePanel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8), IsVisible = false, Children = { _doneCircle, _doneTexts } };
    }

    // ── Статусы: крутилка и «бледный» QR ──────────────────────────────────────────────

    private void SetProcessing(bool on)
    {
        _processingRow.IsVisible = on;
        if (on)
        {
            if (!_spinnerTimer.IsEnabled)
                _spinnerTimer.Start();
        }
        else
            _spinnerTimer.Stop();
    }

    /// <summary>Сообщение и кнопка поверх QR: QR бледнеет до 0,3. text == null — убрать (QR снова обычный).</summary>
    private void ShowQrOverlay(string? text, string? buttonText)
    {
        var on = text is not null;
        _qrOverlay.IsVisible = on;
        _overlayText.Text = text ?? "";
        if (buttonText is not null)
        {
            _btnNew.Content = buttonText;
            Avalonia.Automation.AutomationProperties.SetName(_btnNew, buttonText); // имя для диктора и тестов — как надпись
        }
        _qrBox.Opacity = on ? QrDimmedOpacity : 1;
        if (on)
            _qrBox.IsVisible = true; // рамка 216×216 остаётся, даже если картинка QR не открылась
    }

    /// <summary>«Новый QR» / «Попробовать снова»: новый счёт с теми же сроком и тарифом, новым ключом попытки; старый счёт не используется.</summary>
    private async Task NewQrAsync()
    {
        if (!_canManage || _invoice is not { IsFinal: true } inv || inv.Status == BillingStatus.Paid)
            return;
        ShowChoose();
        if (_module is null && _page == Page.Choose) // 2026-12-13: у модуля после «Новый QR» сначала свежий расчёт (дни и сумма могли измениться, notice виден снова), счёт — по «Показать QR»
            await CreateInvoiceAsync().ConfigureAwait(true);
    }

    // ── «Оплачено» ────────────────────────────────────────────────────────────────

    private static readonly CubicEaseOut Ease = new();

    private static void SetScale(Control c, double v)
    {
        if (c.RenderTransform is ScaleTransform st)
        {
            st.ScaleX = v;
            st.ScaleY = v;
        }
        else
            c.RenderTransform = new ScaleTransform(v, v);
    }

    /// <summary>Вернуть экран оплаты в исходный вид (перед новым счётом и при возврате на выбор срока).</summary>
    private void ResetPaidVisuals()
    {
        CancelPaidSequence();
        _doneActive = false;
        _paidPhase = PaidPhase.None;
        _donePanel.IsVisible = false;
        _donePanel.Opacity = 1;
        _doneCircle.Opacity = 1;
        _doneCircle.RenderTransform = null;
        _doneCheck.StrokeDashOffset = CheckDashOff;
        _doneCheck.IsVisible = true;
        _doneTexts.Opacity = 1;
        _payGrid.IsVisible = true;
        _payGrid.Opacity = 1;
        _payGrid.RenderTransform = null;
        _qrBox.Opacity = 1;
        _qrOverlay.IsVisible = false;
        SetProcessing(false);
    }

    private void CancelPaidSequence()
    {
        var cts = _paidCts;
        _paidCts = null;
        if (cts is null)
            return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { /* уже снят */ }
        cts.Dispose();
    }

    /// <summary>Нажатие на галочку или «Готово»: пропустить паузу и анимации, сразу вернуться на экран «Подписка».</summary>
    private void SkipPaid()
    {
        if (!_doneActive)
            return;
        _paidSkip = true;
        try { _paidCts?.Cancel(); }
        catch (ObjectDisposedException) { /* последовательность уже закончилась */ }
    }

    private async Task<DateTimeOffset?> ReadValidUntilAsync(CancellationToken ct)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(TimeSpan.FromSeconds(8));
            var cfg = await _api.GetConfigAsync(linked.Token).ConfigureAwait(true);
            if (!_closing)
                _config = cfg;
            return cfg.ValidUntil;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ct.IsCancellationRequested)
                throw;
            LogFailure("Подписка: срок после оплаты не перечитан", ex);
            return null;
        }
    }

    private async Task RunPaidSequenceAsync(DateTimeOffset? until)
    {
        CancelPaidSequence();
        var cts = _paidCts = new CancellationTokenSource();
        var ct = cts.Token;
        _paidSkip = false;
        _doneActive = true;
        SetPage(Page.Pay);
        var animate = AnimationsOn;
        var untilTask = until is null && _module is null ? ReadValidUntilAsync(ct) : Task.FromResult(_module is null ? until : null); // 2026-12-13: у модуля срока подписки нет — «Модуль подключён»
        try
        {
            // 1. QR и строки счёта гаснут: прозрачность 1→0, масштаб 1→0,9, 200 мс ease-out
            _paidPhase = PaidPhase.QrOut;
            if (animate)
                await TweenAsync(QrOutMs, t => { var e = Ease.Ease(t); _payGrid.Opacity = 1 - e; SetScale(_payGrid, 1 - 0.1 * e); }, ct).ConfigureAwait(true);
            _payGrid.IsVisible = false;
            SetQr(null);

            // 2. Зелёный круг: масштаб 0,6→1,05→1 за 350 мс
            _paidPhase = PaidPhase.Circle;
            _doneUntil.Text = "";
            _doneUntil.IsVisible = false;
            _doneCheck.StrokeDashOffset = CheckDashOff;
            _doneTexts.Opacity = 0;
            _donePanel.Opacity = 1;
            _donePanel.IsVisible = true;
            if (animate)
            {
                SetScale(_doneCircle, 0.6);
                await TweenAsync(CircleMs, t => SetScale(_doneCircle, t < 0.7 ? 0.6 + 0.45 * Ease.Ease(t / 0.7) : 1.05 - 0.05 * Ease.Ease((t - 0.7) / 0.3)), ct).ConfigureAwait(true);
            }
            _doneCircle.RenderTransform = null;

            // 3. Галочка «рисуется» слева направо: смещение штриха 8 → 0, 300 мс
            _paidPhase = PaidPhase.Check;
            if (animate)
                await TweenAsync(CheckMs, t => _doneCheck.StrokeDashOffset = CheckDashOff * (1 - Ease.Ease(t)), ct).ConfigureAwait(true);
            _doneCheck.StrokeDashOffset = 0;

            // 4. Тексты: «Оплачено» / «Подписка продлена до …» / «Квитанция отправлена на почту», появление 200 мс
            var newUntil = await untilTask.ConfigureAwait(true);
            if (_module is not null)
            {
                _doneUntil.Text = ModulePaidText();
                _doneUntil.IsVisible = true;
                _doneReceipt.IsVisible = false; // про квитанцию по модулю сервер не обещал
            }
            else if (newUntil is { } v)
            {
                _validUntil = v;
                RenderHeader();
                _doneUntil.Text = T("Подписка продлена до " + BillingAccess.Day(v), "Жазылуу " + BillingAccess.Day(v) + " чейин узартылды", "Subscription extended until " + BillingAccess.Day(v),
                    "Abonelik " + BillingAccess.Day(v) + " tarihine kadar uzatıldı", "Obuna " + BillingAccess.Day(v) + " gacha uzaytirildi");
                _doneUntil.IsVisible = true;
            }
            if (animate)
                await TweenAsync(TextMs, t => _doneTexts.Opacity = Ease.Ease(t), ct).ConfigureAwait(true);
            _doneTexts.Opacity = 1;

            // 5. Пауза ~2 с (нажатие на галочку или «Готово» прерывает)
            _paidPhase = PaidPhase.Hold;
            await Task.Delay(PaidHold, ct).ConfigureAwait(true);

            // 6. Весь блок гаснет за 400 мс
            _paidPhase = PaidPhase.Leaving;
            if (animate)
                await TweenAsync(LeaveMs, t => _donePanel.Opacity = 1 - Ease.Ease(t), ct).ConfigureAwait(true);
            _donePanel.Opacity = 0;
        }
        catch (OperationCanceledException)
        {
            if (_closing || !_paidSkip)
                return; // окно закрыто — ничего не делаем
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PaidError = ServerOutageMonitor.UserText(ex); // 2026-12-10: сырой текст исключения кассиру не показываем — подробность уходит в журнал (LogFailure ниже)
            LogFailure("Подписка: анимация «Оплачено» прервана", ex); // не держим владельца на полпути: сразу на экран «Подписка»
        }

        if (_closing)
            return;
        _doneActive = false;
        if (_module is not null)
        {
            FinishModule(ModulePayOutcome.Paid); // 2026-12-13: оплата модуля закончена — окно закрывается, Маркетплейс перечитывает модули
            return;
        }
        // Возврат на экран «Подписка» с новой датой: срок уже в шапке (из ответа счёта или billing/config/), настройки перечитываем.
        await ReloadConfigAsync().ConfigureAwait(true);
        if (!_closing)
        {
            _donePanel.IsVisible = false;
            _paidPhase = PaidPhase.Finished; // после ReloadConfigAsync: выбор срока сбрасывает этап
        }
    }

    // ── Анимации ───────────────────────────────────────────────────────────────────

    /// <summary>Переход на <paramref name="ms"/> мс: таймер ~60 кадров/с работает только пока идёт переход (потом останавливается), на каждом кадре <paramref name="apply"/>(0…1).
    /// Своя покадровая смена значений вместо Avalonia.Animation: у RenderTransform в этой версии нет зарегистрированного аниматора (проверено тестом), а так одинаково работает на Windows, Linux и Android.
    /// Отмена — OperationCanceledException; таймер при этом снимается.</summary>
    private static async Task TweenAsync(int ms, Action<double> apply, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sw = Stopwatch.StartNew();
        var done = new TaskCompletionSource();
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            var t = Math.Min(1d, sw.ElapsedMilliseconds / (double)ms);
            apply(t);
            if (t >= 1d)
            {
                timer.Stop();
                done.TrySetResult();
            }
        };
        using var reg = ct.Register(() =>
        {
            timer.Stop();
            done.TrySetCanceled(ct);
        });
        apply(0);
        timer.Start();
        try
        {
            await done.Task.ConfigureAwait(true);
        }
        finally
        {
            timer.Stop();
        }
    }
}
