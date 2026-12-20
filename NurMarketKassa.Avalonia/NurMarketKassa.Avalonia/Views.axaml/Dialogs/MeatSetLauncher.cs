using System.Globalization;
using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>
/// 2026-12-20 (ТЗ «Мясной отдел», М1): открыть набор из каталога кассы и положить его в чек. Строки набора идут в чек ПО ОДНОЙ тем же путём, что вес, введённый вручную или считанный с весовой этикетки
/// (<see cref="MainWindow.AddWeighedProductWithKnownWeightAsync"/>: смена, просрочка, остаток, окно «Нет в наличии»), штучные — через поле «Кол-во» и обычное добавление товара. Это отдельные строки со своими ценами, не комплект.
/// Работает только при включённом модуле (<see cref="MeatCounterFeature.IsAvailable"/>); без него плитки наборов не показываются, а сюда никто не попадает.
/// </summary>
internal static class MeatSetLauncher
{
    /// <summary>Окно набора → «В корзину». «Править наборы» из окна — редактор и повторный показ того же набора.</summary>
    public static async Task OpenSetAsync(Control? anchor, BasketPanelViewModel? basket, string setId)
    {
        if (!MeatCounterFeature.IsAvailable || anchor is null)
            return;
        try
        {
            if (basket != null)
                basket.IsMoreActionsVisible = false;
            if (TopLevel.GetTopLevel(anchor) is not Window owner)
                return;
            var currentId = setId;
            while (true)
            {
                var set = MeatSets.Load().FirstOrDefault(s => s.Id == currentId);
                if (set is null)
                    return; // набор удалён (например, в редакторе) — плитки перерисуются сами
                var dialog = new MeatSetWindow(set, MeatSets.FromCatalog, MeatSetsEditorDialog.CanEdit());
                var added = await PosDialogHost.ShowModalAsync(dialog, owner).ConfigureAwait(true) == true;
                if (added)
                {
                    await AddToReceiptAsync(owner, basket, dialog.Result).ConfigureAwait(true);
                    return;
                }
                if (!dialog.EditRequested)
                    return;
                await MeatSetsEditorDialog.OpenAsync(owner).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Мясной отдел: окно набора не открылось: {ex}", "WARNING");
        }
    }

    /// <summary>Редактор наборов (из настроек кассы, Маркетплейса, окна владельца).</summary>
    public static Task<bool> OpenEditorAsync(Control? anchor) =>
        MeatSetsEditorDialog.OpenAsync(anchor is null ? null : TopLevel.GetTopLevel(anchor) as Window);

    private static async Task AddToReceiptAsync(Window owner, BasketPanelViewModel? basket, IReadOnlyList<MeatCartLine> lines)
    {
        if (basket is null)
            return;
        // 2026-12-20: «добавлено» считаем по факту — количество этого товара в чеке до и после. Отказ (просрочка, «нет в наличии», упаковка, нулевая цена, смена) строку не добавляет и в счётчик не попадает.
        var report = new MeatAddReport(lines.Count);
        foreach (var line in lines)
        {
            // Товар могли убрать из каталога, пока окно было открыто — такую строку пропускаем, остальные кладём.
            if (NurMarketKassa.Services.CatalogCacheService.FindProductById(line.ProductId) is not { } tile)
            {
                report.MarkSkipped(line.Name);
                continue;
            }
            var before = QuantityInReceipt(basket, tile.Id);
            try
            {
                if (owner is MainWindow main)
                {
                    if (line.IsWeighed)
                        await main.AddWeighedProductWithKnownWeightAsync(tile, (double)line.Quantity).ConfigureAwait(true);
                    else
                    {
                        // Количество кладётся в поле «Кол-во» — оттуда его читает обычное добавление товара (после добавления поле само возвращается к 1).
                        basket.ManualQuantity = MoneyText.Weight(line.Quantity, "0");
                        await main.AddProductFromCatalogAsync(tile).ConfigureAwait(true);
                    }
                }
                else
                {
                    basket.ManualQuantity = line.IsWeighed ? MoneyText.Qty((double)line.Quantity) : MoneyText.Weight(line.Quantity, "0");
                    basket.AddProductFromCatalog(tile);
                }
            }
            finally
            {
                // 2026-12-20: при раннем выходе (просрочка, нет в наличии, упаковка, нулевая цена, смена) в поле «Кол-во» оставалось число набора, и следующий товар уходил ×N.
                if (basket.ManualQuantity != "1")
                    basket.ManualQuantity = "1";
            }
            if (QuantityInReceipt(basket, tile.Id) > before + 1e-9)
            {
                report.MarkAdded(line.Name);
                continue;
            }
            report.MarkSkipped(line.Name);
            if (ShiftIsClosed())
            {
                // Отказ из-за смены (не открыта или кассир отказался её открыть) повторится на каждой строке — набор останавливаем.
                report.Abort();
                break;
            }
        }
        PosLogger.Log(report.LogText(), "CART");
        if (report.Notice() is { } notice)
            await PosAlertDialog.ShowAsync(owner, Tr.T("Набор добавлен не полностью", "Топтом толук кошулган жок", "The set was not fully added", "Set tam eklenmedi", "To'plam to'liq qo'shilmadi"), notice, PosAlertKind.Warning).ConfigureAwait(true);
    }

    private static double QuantityInReceipt(BasketPanelViewModel basket, string productId) =>
        basket.Lines.Where(l => string.Equals(l.ProductId, productId, StringComparison.OrdinalIgnoreCase)).Sum(l => l.Quantity);

    /// <summary>Смена не открыта (в учебном режиме смена не нужна). Не удалось узнать — считаем, что открыта: набор не обрываем зря.</summary>
    private static bool ShiftIsClosed()
    {
        if (TrainingMode.IsActive)
            return false;
        try
        {
            return !App.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>().IsShiftOpen;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
