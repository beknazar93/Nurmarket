using System.Globalization;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Ui.Shared;

namespace NurMarketKassa.AvaloniaHost.Services;

public sealed class AvaloniaPosCheckoutUiFlow : IPosCheckoutUiFlow
{
    private readonly ICartService _cart;
    private readonly MainWindowHostBridge _bridge;
    private PaymentStatusDialog? _paymentStatusDialog;
    private Task<bool?>? _paymentStatusTask;

    public AvaloniaPosCheckoutUiFlow(ICartService cart, MainWindowHostBridge bridge)
    {
        _cart = cart;
        _bridge = bridge;
    }

    public Task<bool> PrepareCheckoutAsync()
    {
        return Dispatcher.UIThread.InvokeAsync(() =>
        {
            var owner = _bridge.Window;
            if (owner == null)
                return true;

            // 2026-10-18, редизайн (этап 6): новая оплата — плашка «Продажа прошла» прошлого чека убирается.
            owner.DismissSaleDoneBar();

            var issues = StockAvailabilityService.EvaluateCurrentCart(
                _cart,
                additionalReservedLookup: _bridge.GetOtherOpenReceiptQuantity);
            if (issues.Count == 0)
                return true;

            var dialog = new PaymentStockBlockedDialog(issues);
            PosDialogHost.Show(dialog, owner);
            return false;
        }).GetTask();
    }

    public async Task ShowPaymentProcessingAsync(double totalAmount, Func<(bool ServerWait, bool CanQueue)>? waitProbe = null)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            await Dispatcher.UIThread.InvokeAsync(() => ShowPaymentProcessingCoreAsync(totalAmount, waitProbe));
            return;
        }

        await ShowPaymentProcessingCoreAsync(totalAmount, waitProbe).ConfigureAwait(true);
    }

    public async Task ShowPaymentResultAsync(bool isSuccess, string message)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            await Dispatcher.UIThread.InvokeAsync(() => ShowPaymentResultCoreAsync(isSuccess, message));
            return;
        }

        await ShowPaymentResultCoreAsync(isSuccess, message).ConfigureAwait(true);
    }

    public async Task ClosePaymentProcessingAsync()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            await Dispatcher.UIThread.InvokeAsync(ClosePaymentStatusDialogAsync);
            return;
        }

        await ClosePaymentStatusDialogAsync().ConfigureAwait(true);
    }

    private async Task ShowPaymentProcessingCoreAsync(double totalAmount, Func<(bool ServerWait, bool CanQueue)>? waitProbe)
    {
        await ClosePaymentStatusDialogAsync().ConfigureAwait(true);

        var owner = _bridge.Window;
        if (owner is not { IsVisible: true })
            return;

        _paymentStatusDialog = new PaymentStatusDialog(totalAmount, waitProbe);
        _paymentStatusTask = _paymentStatusDialog.ShowDialog<bool?>(owner);

        // Allow the first loading frame to render before starting network work.
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Render);
    }

    private async Task ShowPaymentResultCoreAsync(bool isSuccess, string message)
    {
        var dialog = _paymentStatusDialog;
        var dialogTask = _paymentStatusTask;
        if (dialog is null || dialogTask is null)
            return;

        if (isSuccess)
        {
            // 2026-10-04, отчёт о производительности (п. 9): «Платёж принят» — 0,6 с вместо 1,2 с, а первая
            // же клавиша (следующий скан) закрывает окно сразу (PaymentStatusDialog.OnKeyDown) — тогда и
            // ждать здесь больше нечего.
            // 2026-10-18, редизайн (этап 6, макет MAfterPay): «Продажа прошла» — не окно, а плашка внизу главного
            // окна (MainWindow.SaleDoneBar.cs, по CheckoutSucceeded). Окно ожидания закрывается сразу, без 0,6 с;
            // остальное после оплаты (экран покупателя, сброс чека, отложенный чек) идёт как раньше после
            // закрытия окна — просто без паузы, как и раньше при нажатии клавиши в эти 0,6 с.
            _bridge.Window?.NoteSaleDoneMessage(message);
            if (dialog.IsVisible)
                dialog.Close(true);
        }
        else
        {
            dialog.ShowResult(isSuccess, message);
        }

        try
        {
            await dialogTask.ConfigureAwait(true);
        }
        finally
        {
            if (ReferenceEquals(_paymentStatusDialog, dialog))
            {
                _paymentStatusDialog = null;
                _paymentStatusTask = null;
            }
        }
    }

    private async Task ClosePaymentStatusDialogAsync()
    {
        var dialog = _paymentStatusDialog;
        var task = _paymentStatusTask;
        if (dialog is { IsVisible: true })
            dialog.Close(false);

        if (task is not null)
        {
            try { await task.ConfigureAwait(true); }
            catch (Exception ex) { PosLogger.Log($"Payment status close failed: {ex}", "PAYMENT"); }
        }

        _paymentStatusDialog = null;
        _paymentStatusTask = null;
    }

    public async Task ShowPaymentSuccessAsync(
        double totalAmount,
        bool defaultPrintReceipt,
        string? cartJson,
        string? paymentMethod,
        string? cashReceived)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
                ShowPaymentSuccessCoreAsync(
                    totalAmount,
                    defaultPrintReceipt,
                    cartJson,
                    paymentMethod,
                    cashReceived));
            return;
        }

        await ShowPaymentSuccessCoreAsync(
            totalAmount,
            defaultPrintReceipt,
            cartJson,
            paymentMethod,
            cashReceived).ConfigureAwait(true);
    }

    private async Task ShowPaymentSuccessCoreAsync(
        double totalAmount,
        bool defaultPrintReceipt,
        string? cartJson,
        string? paymentMethod,
        string? cashReceived)
    {
        var owner = _bridge.Window;
        if (owner is not { IsVisible: true })
            return;

        var successDialog = new SaleSuccessDialog(totalAmount, defaultPrintReceipt);
        if (await PosDialogHost.ShowAsync(successDialog, owner).ConfigureAwait(true) != true)
            return;

        // Give Avalonia one dispatcher turn to re-enable the owner before another modal.
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);

        switch (successDialog.Action)
        {
            case SaleSuccessDialogAction.Preview:
            {
                var receiptText = CartReceiptTextBuilder.BuildSimpleReceipt(
                    cartJson ?? "{}",
                    paymentMethodKey: paymentMethod,
                    cashReceived: cashReceived);
                // 2026-10-27, владелец: «вид чека как в мобилке» — предпросмотр после оплаты показывает бумагу чека; текст для печати — прежний (receiptText).
                var preview = SafeReceiptCard(cartJson, paymentMethod, cashReceived) is { } card
                    ? new ReceiptPreviewDialog(card)
                    : new ReceiptPreviewDialog(ReceiptLineStyle.Strip(receiptText)); // 2026-12-04: без служебных знаков (компактный чек)
                await PosDialogHost.ShowAsync(preview, owner).ConfigureAwait(true);
                if (preview.IsPrintRequested)
                    await PrintReceiptAsync(owner, cartJson, paymentMethod, cashReceived).ConfigureAwait(true);
                break;
            }
            case SaleSuccessDialogAction.Print:
                await PrintReceiptAsync(owner, cartJson, paymentMethod, cashReceived).ConfigureAwait(true);
                break;
        }
    }

    public async Task OpenNextDeferredCartIfAnyAsync()
    {
        if (_bridge.OpenNextDeferredCart != null)
            await _bridge.OpenNextDeferredCart().ConfigureAwait(true);
    }

    /// <summary>2026-10-27: бумага чека из корзины только что проведённой продажи; null — корзина не разобралась (покажем текст, как раньше).</summary>
    private static SaleReceiptCardData? SafeReceiptCard(string? cartJson, string? paymentMethod, string? cashReceived)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(string.IsNullOrWhiteSpace(cartJson) ? "{}" : cartJson);
            var json = doc.RootElement;
            var totals = CartTotalsCalculator.Calculate(json);
            return SaleReceiptCardData.Build(json, null, (decimal)(totals.LineDiscounts + totals.OrderDiscount), (decimal)totals.TotalDue,
                paymentMethodOverride: paymentMethod, cashReceivedOverride: cashReceived, soldAt: DateTime.Now);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Предпросмотр чека: бумага не собрана ({ex.Message}) — текст.", "PAYMENT");
            return null;
        }
    }

    private static async Task PrintReceiptAsync(
        Window owner,
        string? cartJson,
        string? paymentMethod,
        string? cashReceived)
    {
        try
        {
            await Task.Run(() => ReceiptPrintService.PrintReceipt(
                cartJson ?? "{}",
                paymentMethodKey: paymentMethod,
                cashReceived: cashReceived)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Manual receipt print failed: {ex}", "PRINTER");
            await PosAlertDialog.ShowAsync(
                owner,
                "Печать чека",
                "Не удалось напечатать чек: " + ServerOutageMonitor.PrintFailureText(ex),
                PosAlertKind.Error).ConfigureAwait(true);
        }
    }
}

public sealed class AvaloniaWeightInputPrompt : IWeightInputPrompt
{
    private readonly ScaleWeightProvider _scaleProvider;
    private readonly MainWindowHostBridge _bridge;

    public AvaloniaWeightInputPrompt(ScaleWeightProvider scaleProvider, MainWindowHostBridge bridge)
    {
        _scaleProvider = scaleProvider;
        _bridge = bridge;
    }

    public Task<double?> PromptWeightKgAsync(string productTitle, CancellationToken cancellationToken = default)
    {
        return Dispatcher.UIThread.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var owner = _bridge.Window;
            if (owner == null)
                return (double?)null;

            var scale = HardwareModeHelper.UsePhysicalScale() ? _scaleProvider.Scale : null;
            var dlg = new WeighedProductDialog(productTitle, "", scale);
            if (PosDialogHost.Show(dlg, owner) != true || string.IsNullOrWhiteSpace(dlg.QuantityNormalized))
                return null;

            return double.TryParse(dlg.QuantityNormalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var weight)
                ? weight
                : null;
        }, DispatcherPriority.Normal, cancellationToken).GetTask();
    }
}

public sealed class AvaloniaShiftOpenCoordinator : IShiftOpenCoordinator
{
    private readonly MainWindowHostBridge _bridge;
    private readonly ICashShiftService _cashShiftService;

    public AvaloniaShiftOpenCoordinator(MainWindowHostBridge bridge, ICashShiftService cashShiftService)
    {
        _bridge = bridge;
        _cashShiftService = cashShiftService;
    }

    public async Task<bool> TryOpenShiftAsync(CancellationToken cancellationToken = default)
    {
        var window = _bridge.Window;
        if (window == null)
            return false;

        return await window.OpenShiftFromCoordinatorAsync(cancellationToken).ConfigureAwait(true);
    }
}
