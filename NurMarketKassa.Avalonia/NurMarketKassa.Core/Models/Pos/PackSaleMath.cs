#nullable enable

namespace NurMarketKassa.Models.Pos;

/// <summary>2026-12-21 (приёмка 1.18.15, В-2): у товара «поштучно из упаковки» остаток и закупка — в УПАКОВКАХ (так хранит сервер), а история продаж и цена продажи — в ШТУКАХ.
/// Считать «штуки × закупка упаковки» нельзя (6 упаковок по 4 шт, закупка 400, продали 1 шт за 120: прибыль 20, а не −280). Здесь один способ привести всё к одной единице. Только расчёт, без UI.</summary>
public static class PackSaleMath
{
    /// <summary>Штук в упаковке, если у товара поштучная продажа из упаковки; иначе 1 (остаток и продажи в одной единице).</summary>
    public static double PerPack(ProductPackageOption? option) =>
        PackStockText.Applies(option) ? option!.QuantityInPackage : 1;

    /// <summary>Продано <paramref name="soldPieces"/> штук → сколько это в упаковках (для движения остатка и «хватит на N дней»).</summary>
    public static double PiecesToPacks(double soldPieces, double perPack) =>
        perPack > 0 ? soldPieces / perPack : soldPieces;

    /// <summary>Прибыль без серверных партий: выручка − проданные штуки × (закупка упаковки / штук в упаковке). Деньги — decimal, умножение раньше деления.
    /// Закупки нет (≤ 0) — null (прибыль неизвестна).</summary>
    public static decimal? Profit(decimal revenue, double soldPieces, double purchasePerPack, double perPack)
    {
        if (!(purchasePerPack > 0))
            return null;
        var per = perPack > 0 ? (decimal)perPack : 1m;
        return revenue - (decimal)soldPieces * (decimal)purchasePerPack / per;
    }

    /// <summary>2026-12-21 (ревью денег В-4): товар «поштучно из упаковки» продают и целой упаковкой, а история продаж не хранит, в чём строка (схему базы без разрешения не меняем).
    /// Единица строки определяется по её цене — только когда однозначно: цена не выше цены штуки + 25 % → штуки; не ниже цены упаковки − 25 % → упаковки (пересчёт в штуки);
    /// между ними, цена 0 или цены штуки и упаковки почти равны — null («единица не определена», не гадаем). Обычный товар (одна единица) — количество как есть.</summary>
    /// <param name="packPrice">Цена упаковки (цена товара в каталоге).</param>
    /// <param name="piecePrice">Цена штуки из упаковки; 0 — цена упаковки / штук в упаковке.</param>
    public static double? PiecesOfLine(double quantity, double lineUnitPrice, double packPrice, double piecePrice, double perPack)
    {
        if (!(perPack > 1))
            return quantity;
        var piece = piecePrice > 0 ? piecePrice : packPrice > 0 ? packPrice / perPack : 0;
        var pack = packPrice > 0 ? packPrice : piece * perPack;
        if (!(piece > 0) || !double.IsFinite(pack) || !double.IsFinite(lineUnitPrice) || lineUnitPrice < 0.005)
            return null;
        var pieceTop = piece * 1.25 + 0.005;
        var packBottom = pack * 0.75 - 0.005;
        if (pieceTop >= packBottom)
            return null;
        if (lineUnitPrice <= pieceTop)
            return quantity;
        if (lineUnitPrice >= packBottom)
            return quantity * perPack;
        return null;
    }
}
