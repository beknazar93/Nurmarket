namespace NurMarketKassa.Models;

// 2026-12-04 (видео клиента Umag, В11 «сверка принятого сканером»): сколько товара строки уже пропикали при проверке прихода.
// Количество накладной (Quantity) при сверке не меняется — «Принять по скану» делает это отдельно и только по нажатию. На сервер не уходит.
public sealed partial class ReceivingLineVm
{
    private double _scannedQty;

    /// <summary>Отсканировано при сверке, в базовых единицах (как <see cref="Quantity"/>).</summary>
    public double ScannedQty
    {
        get => _scannedQty;
        set => Set(ref _scannedQty, double.IsFinite(value) && value > 0 && value < 1e9 ? Math.Round(value, 3) : 0);
    }
}
