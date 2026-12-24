using System.Net.Http;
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

    private static decimal? KgOf(CartLineItemVm l) =>
        l.IsWeight || string.Equals(l.Unit, "кг", StringComparison.OrdinalIgnoreCase) || string.Equals(l.Unit, "kg", StringComparison.OrdinalIgnoreCase) ? (decimal)l.Quantity : null;

    internal async Task PickCarcassAsync(CartLineItemVm line)
    {
        if (string.IsNullOrWhiteSpace(line.ItemId) || string.IsNullOrWhiteSpace(line.ProductId))
            return;
        if (_carcassPickBusy)
            return; // 2026-12-21 (приёмка 1.18.15, В-3): повторное нажатие, пока список обновляется или окно открыто, ничего не делает
        _carcassPickBusy = true;
        try
        {
            await PickCarcassCoreAsync(line).ConfigureAwait(true);
        }
        finally
        {
            _carcassPickBusy = false;
        }
    }

    private bool _carcassPickBusy;

    private async Task PickCarcassCoreAsync(CartLineItemVm line)
    {
        // 2026-12-21 (аудит): остатки туш в кэше живут до 3 минут — при открытии окна выбора перечитываем список, если он старше 30 секунд (Invalidate + загрузка, не дольше 8 с)
        if (ServerCarcasses.IsAvailable && ServerCarcasses.Age > TimeSpan.FromSeconds(30))
        {
            // 2026-12-21 (приёмка 1.18.15, В-3): пока ждём сервер (до 8 с), под корзиной видно «Обновляю список туш…», а не немая пауза
            var waiting = Tr.T("Обновляю список туш…", "Союштардын тизмеси жаңыртылууда…", "Refreshing the carcass list…", "Karkas listesi yenileniyor…", "Tushalar ro'yxati yangilanmoqda…");
            _viewModel.Basket.CartMessage = waiting;
            try
            {
                ServerCarcasses.Invalidate();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await ServerCarcasses.RefreshAsync(force: true, cts.Token).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ApiException or HttpRequestException)
            {
                PosLogger.Log($"Туши: список не обновлён перед выбором ({ex.GetType().Name}).", "WARNING");
            }
            finally
            {
                if (_viewModel.Basket.CartMessage == waiting)
                    _viewModel.Basket.CartMessage = "";
            }
        }
        // 2026-12-23 (аудит №7, п. 4): товар «общего веса» — без выбора туши (сервер списывает по очереди туш); туши shared в списке не показываем
        var options = ServerCarcasses.PickableFor(line.ProductId);
        if (options.Count == 0 && string.IsNullOrWhiteSpace(line.CarcassId))
            return;
        // 2026-12-20 (ТЗ, раздел 4): вес строки в кг — окно предупредит, если на туше (или на всех тушах) меньше; штучный товар без веса единицы не проверяем
        var lineKg = KgOf(line);
        // 2026-12-21 (аудит): вес ДРУГИХ строк чека, которые уже выбрали тушу, списывается с тех же остатков — окно считает нехватку с их учётом (штучные строки без веса единицы не считаем)
        var reserved = CarcassShortage.ReservedByCarcass(_viewModel.Basket.Lines
            .Where(l => !string.Equals(l.ItemId, line.ItemId, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(l.CarcassId) && KgOf(l) is not null)
            .Select(l => (l.CarcassId, KgOf(l)!.Value)));
        var dlg = new CarcassPickDialog(line.Title, options, line.CarcassId, lineKg, reserved);
        if (await PosDialogHost.ShowModalAsync(dlg, this).ConfigureAwait(true) != true)
            return;

        var picked = dlg.Picked;
        var cart = ResolveCartService();
        if (!ReceiptSnapshotCartEditor.SetLineCarcass(cart, line.ItemId, picked?.Id, picked?.Number))
            return;
        _viewModel.Basket.RefreshFromCart();
        PosLogger.Log($"Туши: строка «{line.Title}» → {(picked is null ? "Авто (FIFO)" : "туша №" + picked.Number + " (" + picked.Id + ")")}.", "CART");
        _viewModel.Basket.CartMessage = picked is null
            // 2026-12-22 (аудит, удобство): вместо «FIFO» — «по очереди прихода»
            ? Tr.T($"«{line.Title}» — туша выбирается сама, по очереди прихода.", $"«{line.Title}» — союш келген кезек боюнча өзү тандалат.", $"“{line.Title}” — the carcass is chosen by itself, in delivery order.",
                $"«{line.Title}» — karkas giriş sırasıyla kendiliğinden seçilir.", $"«{line.Title}» — tusha kirim navbati bo'yicha o'zi tanlanadi.")
            : Tr.T($"«{line.Title}» — спишется с туши №{picked.Number}.", $"«{line.Title}» — №{picked.Number} союштан чыгарылат.", $"“{line.Title}” — will be written off from carcass No. {picked.Number}.",
                $"«{line.Title}» — karkas no. {picked.Number} üzerinden düşülecek.", $"«{line.Title}» — №{picked.Number} tushadan chiqariladi.");
    }
}
