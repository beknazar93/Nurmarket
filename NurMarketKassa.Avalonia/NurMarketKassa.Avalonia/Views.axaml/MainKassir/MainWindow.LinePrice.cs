using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

/// <summary>2026-12-03 (задача «правка цены на кассе — только по праву сотрудника»): новая цена товара в чеке. Вход — окно «Скидка на позицию»
/// (кнопка «%» на строке). Кнопка есть у того, кому разрешено «Изменение цены в кассе» (Сотрудники → доступы; владелец и администратор — всегда);
/// без права — только если включён «PIN старшего → изменение цены», и тогда PIN обязателен. Кто, когда, было и стало — в журнале «Подозрительные операции».</summary>
public partial class MainWindow
{
    internal bool CanOfferLinePrice(CartLineItemVm line) =>
        ReceiptSnapshotCartEditor.ManualPriceLine(ResolveCartService(), line.ItemId) is not null
        && (_permissions.HasPermission(PosPermissions.EditPrice) || ActionGuardPolicy.NeedsPin(GuardAction.ManualPrice, 0, AntiFraudSettingsStore.Current.Guard));

    internal async Task ChangeLinePriceAsync(CartLineItemVm line)
    {
        var cart = ResolveCartService();
        if (!CanOfferLinePrice(line) || ReceiptSnapshotCartEditor.ManualPriceLine(cart, line.ItemId) is not { } element)
            return;
        var dialog = new LinePriceDialog(line.Title, line.UnitPrice, ReceiptSnapshotCartEditor.ManualPriceWas(element));
        if (await PosDialogHost.ShowModalAsync(dialog, this).ConfigureAwait(true) != true)
            return;

        var byPin = ActionGuardPolicy.NeedsPin(GuardAction.ManualPrice, 0, AntiFraudSettingsStore.Current.Guard) && !ActionGuard.IsSenior();
        if (!await ActionGuard.ConfirmAsync(GuardAction.ManualPrice, (double)dialog.Price, line.Title).ConfigureAwait(true))
            return;
        // пока окно было открыто, чек или права могли измениться
        if (!CanOfferLinePrice(line) || ReceiptSnapshotCartEditor.SetLineManualPrice(cart, line.ItemId!, dialog.Price) is not { } change)
            return;
        // цена ниже закупки — тот же вопрос и то же право, что у скидки в убыток
        if (!await ConfirmSellingAtLossAsync(_viewModel.Basket.LossWarningTextFromCart(afterPriceChange: true)).ConfigureAwait(true))
        {
            ReceiptSnapshotCartEditor.UndoManualPrice(cart, change);
            _viewModel.Basket.RefreshFromCart();
            _viewModel.Basket.CartMessage = Tr.T("Цена не изменена.", "Баа өзгөргөн жок.", "The price was not changed.", "Fiyat değiştirilmedi.", "Narx o'zgartirilmadi.");
            return;
        }
        _viewModel.Basket.RefreshFromCart();
        PosLogger.Log($"PRICE_EDIT: «{change.Name}» ({change.ProductId}) {change.OldPrice:0.00} → {change.NewPrice:0.00}, кол-во {change.Quantity:0.###}, " +
                      $"кассир «{PosApp.CurrentUserDisplayName ?? PosApp.CurrentUserId}»{(byPin ? ", по PIN старшего" : "")}.", "SECURITY");
        FraudMonitor.OnPriceChange(change.Name, change.OldPrice, change.NewPrice, byPin);
        _viewModel.Basket.CartMessage = Tr.T($"Цена «{line.Title}» в чеке: {MoneyText.Som(change.NewPrice)}.", $"Чектеги «{line.Title}» баасы: {MoneyText.Som(change.NewPrice)}.",
            $"Price of “{line.Title}” on the receipt: {MoneyText.Som(change.NewPrice)}.", $"«{line.Title}» fişteki fiyatı: {MoneyText.Som(change.NewPrice)}.",
            $"Chekdagi «{line.Title}» narxi: {MoneyText.Som(change.NewPrice)}.");
    }
}
