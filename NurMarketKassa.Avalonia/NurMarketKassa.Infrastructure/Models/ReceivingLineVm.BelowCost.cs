using System.Globalization;
using NurMarketKassa.Services;

namespace NurMarketKassa.Models;

// 2026-12-16 (аудит 16.12, дыра 5): «Закупка выше цены продажи. Закупка указана за штуку или за упаковку?» + кнопка «За упаковку: ÷k = X за шт.».
// Подсказка ничего не блокирует; цена меняется только по нажатию кассира (через SetPurchaseText — как обычный ввод, с пересчётом авто-цены продажи).
public sealed partial class ReceivingLineVm
{
    /// <summary>Закупка выше цены продажи, и вопрос уместен. Товар, который склад ведёт упаковками (<see cref="CardPackSize"/> &gt; 0), пропускаем: у него закупка по замыслу за упаковку.</summary>
    public bool ShowBelowCostAsk => ReceivingBelowCostAsk.PurchaseAboveSale(PurchasePrice, SalePrice) && CardPackSize <= 0;

    /// <summary>Сколько штук в упаковке, если это известно (память приёмки по товару) и закупка введена не упаковками; иначе 0 — кнопки нет.</summary>
    public double BelowCostPackSize
    {
        get
        {
            if (_packMode)
                return 0; // в режиме упаковок цена за штуку уже посчитана из цены упаковки
            var k = ReceivingPackSizes.Suggest(this);
            return ReceivingBelowCostAsk.IsUsablePackSize(k) ? k : 0;
        }
    }

    /// <summary>Цена за штуку после деления на упаковку; null — кнопка не нужна.</summary>
    private double? BelowCostPiecePrice => ShowBelowCostAsk && BelowCostPackSize is > 0 and var k ? ReceivingBelowCostAsk.PerPiece(PurchasePrice, k) : null;

    public bool CanDivideBelowCost => BelowCostPiecePrice is not null;

    public string BelowCostAskText => ShowBelowCostAsk ? ReceivingBelowCostAsk.QuestionText : "";

    public string BelowCostDivideText => BelowCostPiecePrice is { } piece ? ReceivingBelowCostAsk.ButtonText(BelowCostPackSize, piece) : "";

    /// <summary>Нажатие «За упаковку: ÷k = X за шт.»: закупка делится на штук в упаковке. true — цена изменена.</summary>
    public bool DivideBelowCostByPack()
    {
        if (BelowCostPiecePrice is not { } piece)
            return false;
        SetPurchaseText(piece.ToString("0.####", CultureInfo.CurrentCulture));
        return true;
    }

    private void NotifyBelowCostAsk()
    {
        OnPropertyChanged(nameof(ShowBelowCostAsk));
        OnPropertyChanged(nameof(CanDivideBelowCost));
        OnPropertyChanged(nameof(BelowCostAskText));
        OnPropertyChanged(nameof(BelowCostDivideText));
    }
}
