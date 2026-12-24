using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-22 (приёмка Fable В-1): сервер округляет списание каждого чека до 0,001 пачки — у пачек по 6, 7, 16 после продажи всех штук по одной
/// остаётся хвост меньше штуки (0,165 вместо 0,1667 перед последней штукой; −0,002 после неё). Последняя штука должна добавляться и при выключенной продаже в минус
/// (допуск полштуки), а хвост −0,002 — показываться «0 шт» без «Минус» и красной плитки. Само значение остатка не меняется.</summary>
[Collection("UserPreferences")]
public sealed class PackPieceTailTests : IDisposable
{
    private readonly AppLanguage _lang = UserPreferences.Instance.Language;

    public PackPieceTailTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose() => UserPreferences.Instance.Language = _lang;

    private static ProductPackageOption Pack(int perPack) =>
        new() { Id = "pk" + perPack, Name = "штука", QuantityInPackage = perPack, Unit = "шт", PieceUnitPrice = 10 };

    /// <summary>Остаток 1 пачка, продано <paramref name="sold"/> штук по одной — как сервер: каждый чек qty3(1 / в пачке).</summary>
    private static double AfterPiecesSoldOneByOne(int perPack, int sold)
    {
        var stock = 1.0;
        for (var i = 0; i < sold; i++)
            stock = Math.Round(stock - StockSyncService.RoundStockLikeServer(1.0 / perPack), 3);
        return stock;
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(16)]
    public void LastPieceOfPack_CanBeAdded_WhenSellingIntoMinusIsOff(int perPack)
    {
        var left = AfterPiecesSoldOneByOne(perPack, perPack - 1);
        left.Should().BeLessThan(1.0 / perPack, "это и есть хвост округления сервера");

        NegativeStockPolicy.HasStock(left, 1.0 / perPack, isService: false, Pack(perPack)).Should().BeTrue("хвост меньше полштуки — не нехватка");
        NegativeStockPolicy.HasStock(left, 1.0 / perPack, isService: false).Should().BeFalse("без упаковки допуск прежний — проверка, что тест ловит баг");
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(16)]
    public void RealShortage_StillBlocked(int perPack)
    {
        NegativeStockPolicy.HasStock(0, 1.0 / perPack, isService: false, Pack(perPack)).Should().BeFalse("остатка нет совсем");
        NegativeStockPolicy.HasStock(AfterPiecesSoldOneByOne(perPack, perPack - 1), 2.0 / perPack, isService: false, Pack(perPack))
            .Should().BeFalse("осталась одна штука — две не добавить");
    }

    [Theory]
    [InlineData(6, -0.002)]
    [InlineData(7, -0.001)]
    [InlineData(16, -0.008)]
    public void TailAfterWholePackSold_IsZero_NotMinus(int perPack, double expectedTail)
    {
        var left = AfterPiecesSoldOneByOne(perPack, perPack);
        left.Should().BeApproximately(expectedTail, 1e-9);

        PackStockText.IsMinus(left, perPack).Should().BeFalse();
        StockLabel.IsMinus(left, Pack(perPack)).Should().BeFalse();
        var text = StockSyncService.FormatStockInfo(left, false, "шт", Pack(perPack));
        text.Should().Be("0 шт").And.NotContain("Минус");

        var tile = new CatalogProductTileVm(Guid.NewGuid().ToString(), "Сигареты", "100.00 сом", false) { Unit = "шт", PieceOption = Pack(perPack) };
        tile.Quantity = left;
        tile.IsNegativeStock.Should().BeFalse("плитка не красится, в списки «в минусе» не попадает");
        tile.Quantity.Should().Be(left, "само значение остатка не меняется");
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(16)]
    public void OnePieceBelowZero_IsStillMinus(int perPack)
    {
        var left = Math.Round(AfterPiecesSoldOneByOne(perPack, perPack) - StockSyncService.RoundStockLikeServer(1.0 / perPack), 3);
        PackStockText.IsMinus(left, perPack).Should().BeTrue();
        StockSyncService.FormatStockInfo(left, false, "шт", Pack(perPack)).Should().Be("Минус −1 шт");
        new CatalogProductTileVm(Guid.NewGuid().ToString(), "Сигареты", "100.00 сом", false) { Unit = "шт", PieceOption = Pack(perPack), Quantity = left }
            .IsNegativeStock.Should().BeTrue();
    }

    [Fact]
    public void OrdinaryProduct_SmallMinus_StaysMinus()
    {
        PackStockText.IsMinus(-0.002, 1).Should().BeTrue("у обычного товара допуск прежний");
        new CatalogProductTileVm(Guid.NewGuid().ToString(), "Хлеб", "30.00 сом", false) { Unit = "шт", Quantity = -0.002 }.IsNegativeStock.Should().BeTrue();
    }
}

/// <summary>2026-12-22 (проверка Fable Н-12): офлайн-продажа комплекта и того же компонента своей строкой — оба списания, а не одно поверх другого.</summary>
[Collection("Wave5Database")]
public sealed class OfflineBundleComponentDecrementTests : IDisposable
{
    private readonly List<CatalogProductTileVm> _saved = CatalogCacheService.Products.ToList();
    private readonly bool _sellWithoutStock = UserPreferences.Instance.SellWithoutStock;

    public void Dispose()
    {
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
        UserPreferences.Instance.SellWithoutStock = _sellWithoutStock;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ComponentSoldAlsoAsOwnLine_BothDecrementsKept(bool bundleFirst)
    {
        UserPreferences.Instance.SellWithoutStock = true;
        var componentId = Guid.NewGuid().ToString();
        var bundleId = Guid.NewGuid().ToString();
        var component = new CatalogProductTileVm(componentId, "Сок", "50.00 сом", false) { Unit = "шт", Quantity = 10 };
        var bundle = new CatalogProductTileVm(bundleId, "Набор", "150.00 сом", false)
        {
            Unit = "шт", Quantity = 5, IsBundle = true,
            BundleItems = [new BundleComponent { ProductId = componentId, ProductName = "Сок", Quantity = 2 }],
        };
        CatalogCacheService.Products.Add(component);
        CatalogCacheService.Products.Add(bundle);

        var bundleLine = new JsonObject { ["product_id"] = bundleId, ["quantity"] = 1, ["unit_price"] = 150 };
        var ownLine = new JsonObject { ["product_id"] = componentId, ["quantity"] = 3, ["unit_price"] = 50 };
        var items = bundleFirst ? new JsonArray(bundleLine, ownLine) : new JsonArray(ownLine, bundleLine);

        PosCheckoutService.ApplyOfflineStockDecrement(new JsonObject { ["items"] = items }.ToJsonString());

        component.Quantity.Should().Be(5, "10 − 3 своей строкой − 2 в комплекте");
        bundle.Quantity.Should().Be(4);
    }
}
