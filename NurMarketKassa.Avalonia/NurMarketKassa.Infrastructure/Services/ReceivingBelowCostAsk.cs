using System.Globalization;

#nullable enable

namespace NurMarketKassa.Services;

/// <summary>2026-12-16 (аудит 16.12, дыра 5 «цена ниже закупки — частый отказ»): частая причина — закупку записали за УПАКОВКУ вместо штуки. Чистые правила подсказки
/// в приёмке: когда закупка выше цены продажи, во что превращается цена при делении на «штук в упаковке» (то же округление до 4 знаков, что у приёмки упаковками —
/// <see cref="ReceivingPacks.PiecePrice"/>). Ничего не блокирует и на сервер не отправляет: цена меняется только по явному нажатию кассира.</summary>
public static class ReceivingBelowCostAsk
{
    private static bool Ok(double v) => double.IsFinite(v) && v > 0 && v < 1e9;

    /// <summary>Закупка выше цены продажи (обе цены заданы). Нет одной из цен или они равны — нет.</summary>
    public static bool PurchaseAboveSale(double purchase, double sale) => Ok(purchase) && Ok(sale) && purchase > sale;

    /// <summary>Размер упаковки годится для деления: больше одной штуки.</summary>
    public static bool IsUsablePackSize(double perPack) => Ok(perPack) && perPack > 1;

    /// <summary>Цена за штуку, если закупка введена за упаковку из <paramref name="perPack"/> штук (до 4 знаков). null — делить нельзя (упаковка не больше 1 шт, нет цены, результат 0).</summary>
    public static double? PerPiece(double purchase, double perPack)
    {
        if (!Ok(purchase) || !IsUsablePackSize(perPack))
            return null;
        var piece = ReceivingPacks.PiecePrice(purchase, perPack);
        return piece > 0 ? piece : null;
    }

    private static string N(double v) => v.ToString("0.####", CultureInfo.InvariantCulture).Replace('.', ',');

    /// <summary>Вопрос под строкой.</summary>
    public static string QuestionText => Tr.T("Закупка выше цены продажи. Закупка указана за штуку или за упаковку?",
        "Сатып алуу сатуу баасынан жогору. Сатып алуу баасы даана үчүнбү же таңгак үчүнбү?",
        "Purchase is above the sale price. Is the purchase price per piece or per pack?",
        "Alış fiyatı satış fiyatından yüksek. Alış fiyatı adet için mi, koli için mi?",
        "Xarid narxi sotuv narxidan yuqori. Xarid narxi donaga yoki qadoqqa kiritilganmi?");

    /// <summary>Кнопка «За упаковку: ÷12 = 4,5 за шт.».</summary>
    public static string ButtonText(double perPack, double piecePrice) => Tr.T($"За упаковку: ÷{N(perPack)} = {N(piecePrice)} за шт.",
        $"Таңгак үчүн: ÷{N(perPack)} = {N(piecePrice)} даанасына",
        $"Per pack: ÷{N(perPack)} = {N(piecePrice)} per pc.",
        $"Koli için: ÷{N(perPack)} = adet başına {N(piecePrice)}",
        $"Qadoq uchun: ÷{N(perPack)} = donasiga {N(piecePrice)}");
}
