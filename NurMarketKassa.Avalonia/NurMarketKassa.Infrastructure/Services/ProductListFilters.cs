using NurMarketKassa.Models.Pos;

#nullable enable

namespace NurMarketKassa.Services;

/// <summary>2026-12-07 (владелец: «добавь сверху как в складе весовые штучные итд» на вкладке «Штрихкоды»): фильтры «Единица продажи» (Весовые / Штучные / Поштучно из упаковки)
/// и «Наличие» (Заканчивается / Нет в наличии) — одно правило для «Склада» (WarehouseViewModel), «Печати», «Ценников на полки» и других списков товаров.
/// Раньше правила лежали внутри перебора склада; теперь склад берёт их отсюда, чтобы в печати «весовой» значил то же, что на складе.</summary>
public static class ProductListFilters
{
    public const string All = "all";

    /// <summary>Ключи «Единицы продажи» (как у склада): all / weight / piece / piecepackage.</summary>
    public static readonly string[] SaleUnitKeys = { All, "weight", "piece", "piecepackage" };

    /// <summary>Ключи «Наличия», общие для печати: all / low / out (на складе к ним добавлен «expiry» — срок годности, он считается там).</summary>
    public static readonly string[] StockKeys = { All, "low", "out" };

    /// <summary>Подходит ли товар под «Единицу продажи».</summary>
    public static bool MatchesSaleUnit(CatalogProductTileVm p, string? key) => key switch
    {
        "weight" => p.IsWeighted,
        "piece" => !p.IsWeighted && !p.HasPieceOption,
        "piecepackage" => !p.IsWeighted && p.HasPieceOption,
        _ => true,
    };

    /// <summary>Подходит ли товар под «Наличие»: «Заканчивается» — то же правило, что у колокольчика (IsRunningLow), «Нет в наличии» — остаток 0 и меньше.</summary>
    public static bool MatchesStock(CatalogProductTileVm p, string? key) => key switch
    {
        "low" => p.IsRunningLow,
        "out" => p.Quantity <= 0,
        _ => true,
    };

    /// <summary>Применить оба фильтра; «все»/«все» возвращает исходный набор без обхода.</summary>
    public static IEnumerable<CatalogProductTileVm> Apply(IEnumerable<CatalogProductTileVm> source, string? saleUnit, string? stock)
    {
        var unit = IsAll(saleUnit) ? null : saleUnit;
        var st = IsAll(stock) ? null : stock;
        if (unit is null && st is null)
            return source;
        return source.Where(p => (unit is null || MatchesSaleUnit(p, unit)) && (st is null || MatchesStock(p, st)));
    }

    public static bool IsAll(string? key) => string.IsNullOrEmpty(key) || key == All;

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    /// <summary>Подпись «Единицы продажи» — как в «Складе» («Поштучно из упаковки» — подпись из пакета 1 склада, П. 109).</summary>
    public static string SaleUnitText(string key) => key switch
    {
        "weight" => T("Весовые", "Салмактуу", "Weighed", "Tartılı", "Vaznli"),
        "piece" => T("Штучные", "Даана", "Piece items", "Adetli", "Donali"),
        "piecepackage" => T("Поштучно из упаковки", "Таңгактан даана менен", "Single pieces from a pack", "Paketten tek tek", "Qadoqdan donalab"),
        _ => T("Все", "Баары", "All", "Tümü", "Hammasi"),
    };

    /// <summary>Подпись «Наличия» — как в «Складе».</summary>
    public static string StockText(string key) => key switch
    {
        "low" => T("Заканчивается", "Түгөнүп баратат", "Running low", "Tükenmek üzere", "Tugab bormoqda"),
        "out" => T("Нет в наличии", "Калдыкта жок", "Out of stock", "Stokta yok", "Mavjud emas"),
        "expiry" => T("Срок годности", "Жарактуулук мөөнөтү", "Expiry", "Son kullanma", "Yaroqlilik muddati"),
        _ => T("Все", "Баары", "All", "Tümü", "Hammasi"),
    };

    public static string SaleUnitCaption => T("Единица продажи", "Сатуу бирдиги", "Sale unit", "Satış birimi", "Sotish birligi");

    public static string StockCaption => T("Наличие", "Бар-жогу", "Stock", "Stok", "Mavjudlik");
}
