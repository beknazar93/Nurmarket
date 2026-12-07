using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Labels;

/// <summary>2026-12-07 (владелец: «добавь сверху как в складе весовые штучные итд» на вкладке «Штрихкоды»): общие правила фильтров «Единица продажи» и «Наличие» —
/// их берут и «Склад», и «Печать», и «Ценники на полки» (<see cref="ProductListFilters"/>); поиск печати (BarcodePrintCatalog.Search) принимает те же ключи.</summary>
public sealed class ProductListFiltersTests
{
    private static CatalogProductTileVm Piece(string id, double qty = 5, double? min = null) =>
        new(id, "Штучный " + id, "10.00 сом", false) { Barcode = "48701450" + id.PadLeft(5, '0'), Unit = "шт", Quantity = qty, MinQuantity = min };

    private static CatalogProductTileVm Weighed(string id) =>
        new(id, "Весовой " + id, "100.00 сом", false) { Barcode = "29" + id.PadLeft(5, '0') + "00000", Unit = "кг", Quantity = 20 };

    private static CatalogProductTileVm FromPack(string id) =>
        new(id, "Пачка " + id, "200.00 сом", false) { Barcode = "48701451" + id.PadLeft(5, '0'), Unit = "шт", Quantity = 3, PieceOption = new ProductPackageOption { Name = "Штука", QuantityInPackage = 10, Unit = "шт", PieceUnitPrice = 20 } };

    private static List<CatalogProductTileVm> Catalog() => new()
    {
        Piece("1"), Piece("2", qty: 0), Piece("3", qty: 2, min: 5), Weighed("4"), FromPack("5"),
    };

    [Fact]
    public void SaleUnit_FollowsWarehouseRules()
    {
        var all = Catalog();
        ProductListFilters.Apply(all, "weight", null).Select(p => p.Id).Should().Equal("4");
        ProductListFilters.Apply(all, "piece", null).Select(p => p.Id).Should().Equal("1", "2", "3");
        ProductListFilters.Apply(all, "piecepackage", null).Select(p => p.Id).Should().Equal("5");
        ProductListFilters.Apply(all, "all", null).Should().HaveCount(5);
    }

    [Fact]
    public void Stock_LowIsBellRule_OutIsZeroOrLess()
    {
        var all = Catalog();
        ProductListFilters.Apply(all, null, "low").Select(p => p.Id).Should().Equal("3"); // остаток 2 при минимуме 5; нулевой — не «заканчивается»
        ProductListFilters.Apply(all, null, "out").Select(p => p.Id).Should().Equal("2");
    }

    [Fact]
    public void Both_AreCombined_AndAllReturnsSourceAsIs()
    {
        var all = Catalog();
        ProductListFilters.Apply(all, "piece", "out").Select(p => p.Id).Should().Equal("2");
        ProductListFilters.Apply(all, "weight", "out").Should().BeEmpty();
        ProductListFilters.Apply(all, "all", "all").Should().BeSameAs(all, "без фильтров — тот же набор без обхода");
    }

    [Fact]
    public void BarcodePrintSearch_AcceptsTheSameKeys()
    {
        var all = Catalog();
        BarcodePrintCatalog.Search(all, null, BarcodeFilter.All, null, "weight", "all").Select(p => p.Id).Should().Equal("4");
        BarcodePrintCatalog.Search(all, "Штучный", BarcodeFilter.All, null, "piece", "low").Select(p => p.Id).Should().Equal("3");
        BarcodePrintCatalog.Search(all, null, BarcodeFilter.All, null, "all", "all").Should().HaveCount(5);
    }

    [Fact]
    public void Captions_AreNotEmpty_ForEveryKey()
    {
        foreach (var k in ProductListFilters.SaleUnitKeys)
            ProductListFilters.SaleUnitText(k).Should().NotBeNullOrWhiteSpace();
        foreach (var k in ProductListFilters.StockKeys.Append("expiry"))
            ProductListFilters.StockText(k).Should().NotBeNullOrWhiteSpace();
    }
}
