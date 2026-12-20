using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

/// <summary>
/// 2026-12-19 («Учёт мяса по тушам», ответ Умара 18–19.12): кнопка «Туша…» в строке чека открывает <see cref="CarcassPickDialog"/>; выбор (или «Авто (FIFO)») записывается в строку чека
/// (carcass_id) и уходит в pos/checkout. По умолчанию — FIFO, сервер сам. Цена и сумма строки не меняются.
/// </summary>
public partial class MainWindow
{
    private void WireCarcassHooks() => CarcassHooks.PickCarcass = PickCarcassAsync;

    internal async Task PickCarcassAsync(CartLineItemVm line)
    {
        if (string.IsNullOrWhiteSpace(line.ItemId) || string.IsNullOrWhiteSpace(line.ProductId))
            return;
        var options = ServerCarcasses.ForProduct(line.ProductId);
        if (options.Count == 0 && string.IsNullOrWhiteSpace(line.CarcassId))
            return;
        var dlg = new CarcassPickDialog(line.Title, options, line.CarcassId);
        if (await PosDialogHost.ShowModalAsync(dlg, this).ConfigureAwait(true) != true)
            return;

        var picked = dlg.Picked;
        var cart = ResolveCartService();
        if (!ReceiptSnapshotCartEditor.SetLineCarcass(cart, line.ItemId, picked?.Id, picked?.Number))
            return;
        _viewModel.Basket.RefreshFromCart();
        PosLogger.Log($"Туши: строка «{line.Title}» → {(picked is null ? "Авто (FIFO)" : "туша №" + picked.Number + " (" + picked.Id + ")")}.", "CART");
        _viewModel.Basket.CartMessage = picked is null
            ? Tr.T($"«{line.Title}» — туша выбирается автоматически (FIFO).", $"«{line.Title}» — союш автоматтык тандалат (FIFO).", $"“{line.Title}” — the carcass is chosen automatically (FIFO).",
                $"«{line.Title}» — karkas otomatik seçilir (FIFO).", $"«{line.Title}» — tusha avtomatik tanlanadi (FIFO).")
            : Tr.T($"«{line.Title}» — спишется с туши №{picked.Number}.", $"«{line.Title}» — №{picked.Number} союштан чыгарылат.", $"“{line.Title}” — will be written off from carcass No. {picked.Number}.",
                $"«{line.Title}» — karkas no. {picked.Number} üzerinden düşülecek.", $"«{line.Title}» — №{picked.Number} tushadan chiqariladi.");
    }
}
