using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-21 (ответ бэкенда 22.12, проверка Fable И-3): ожидаемый остаток после продажи — сумма всех строк товара (пачка + штуки). Как на сервере: одинаковые строки
/// (товар + упаковка + вариант) — одна позиция списания, она округляется до 3 знаков ROUND_HALF_UP (1 шт из пачки по 3 → 0,333; 2 шт одной строкой или двумя → 0,667).
/// Иначе ответ сервера казался «устаревшим» против кассовых 8,3333.</summary>
[Collection("Wave5Database")]
public sealed class PackPieceStockTests : IDisposable
{
    private readonly List<CatalogProductTileVm> _saved = CatalogCacheService.Products.ToList();

    public void Dispose()
    {
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
    }

    private static string AddTile(int perPack)
    {
        var id = Guid.NewGuid().ToString();
        CatalogCacheService.Products.Add(new CatalogProductTileVm(id, "Сигареты", "100.00 сом", false)
        {
            Unit = "шт", Quantity = 10,
            PieceOption = new ProductPackageOption { Id = "pk" + perPack, Name = "штука", QuantityInPackage = perPack, Unit = "шт", PieceUnitPrice = 35 },
        });
        return id;
    }

    private static JsonObject Piece(string id, int perPack, int qty, double price = 35, string? variant = null)
    {
        var o = new JsonObject { ["product_id"] = id, ["sale_package_id"] = "pk" + perPack, ["quantity"] = qty, ["unit_price"] = price };
        if (variant is not null)
            o["server_variant_id"] = variant;
        return o;
    }

    [Fact]
    public void PackAndTwoPieceLinesSamePrice_OnePosition_Rounded_8_333()
    {
        var id = AddTile(3);
        var cart = new JsonObject
        {
            ["items"] = new JsonArray(
                new JsonObject { ["product_id"] = id, ["quantity"] = 1, ["unit_price"] = 100 },
                Piece(id, 3, 1),
                Piece(id, 3, 1)),
        }.ToJsonString();
        using var doc = JsonDocument.Parse(cart);

        StockSyncService.SoldStockByProduct(doc.RootElement)[id].Should().BeApproximately(1.667, 1e-9, "1 пачка + 2/3 (две строки одной упаковки — одна позиция)");
        var expected = StockSyncService.ApplySoldItemsDecrement(doc.RootElement);

        expected[id].Should().BeApproximately(8.333, 1e-9, "10 − 1 − 0,667: как на сервере, а не 10 − 1 − 0,333 − 0,333");
    }

    [Fact]
    public void TwoPieceLinesOfPackOfSix_OnePosition_0_333()
    {
        var id = AddTile(6);
        using var doc = JsonDocument.Parse(new JsonObject { ["items"] = new JsonArray(Piece(id, 6, 1), Piece(id, 6, 1)) }.ToJsonString());

        StockSyncService.SoldStockByProduct(doc.RootElement)[id].Should().BeApproximately(0.333, 1e-9, "сервер: qty3(2/6) = 0,333, а не 0,167 + 0,167");
    }

    [Fact]
    public void PieceLinesOfDifferentVariants_SeparatePositions_EachRounded()
    {
        var id = AddTile(6);
        using var doc = JsonDocument.Parse(new JsonObject
        {
            ["items"] = new JsonArray(Piece(id, 6, 1, variant: Guid.NewGuid().ToString()), Piece(id, 6, 1, variant: Guid.NewGuid().ToString())),
        }.ToJsonString());

        StockSyncService.SoldStockByProduct(doc.RootElement)[id].Should().BeApproximately(0.334, 1e-9, "разные варианты сервер не склеивает: 0,167 + 0,167");
    }

    [Fact]
    public void PieceOfPackOfSixteen_HalfUp_0_063()
    {
        StockSyncService.RoundStockLikeServer(0.0625).Should().Be(0.063, "ROUND_HALF_UP, как у сервера");
        var id = AddTile(16);
        using var doc = JsonDocument.Parse(new JsonObject { ["items"] = new JsonArray(Piece(id, 16, 1)) }.ToJsonString());
        StockSyncService.SoldStockByProduct(doc.RootElement)[id].Should().BeApproximately(0.063, 1e-9);
    }

    /// <summary>2026-12-22 (проверка Fable Н-3): округление в decimal — 3 шт из пачки по 400 = 0,0075 (в double 0,00749999…) → 0,008, как ROUND_HALF_UP сервера.</summary>
    [Fact]
    public void HalfThousandth_InDecimal_RoundsUp()
    {
        StockSyncService.RoundStockLikeServer(3.0 / 400).Should().Be(0.008);
        StockSyncService.RoundStockLikeServer(1.0005).Should().Be(1.001);
        StockSyncService.RoundStockLikeServer(-0.0625).Should().Be(-0.063);
        var id = AddTile(400);
        using var doc = JsonDocument.Parse(new JsonObject { ["items"] = new JsonArray(Piece(id, 400, 3)) }.ToJsonString());
        StockSyncService.SoldStockByProduct(doc.RootElement)[id].Should().BeApproximately(0.008, 1e-9);
    }
}
