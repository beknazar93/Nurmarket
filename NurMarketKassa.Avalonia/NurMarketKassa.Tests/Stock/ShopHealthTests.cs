using System.Globalization;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-04 (1.18.2, задача 8 «проверка здоровья магазина»): что находит проверка, в каком порядке и чего не придирается зря.</summary>
public sealed class ShopHealthTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0);

    private static CatalogProductTileVm P(string id, double price = 100, double purchase = 60, double qty = 50, string? barcode = "auto", string category = "Хлеб",
        string? kind = null, int? plu = null, double? min = null) =>
        new(id, "Товар " + id, price.ToString("0.00", CultureInfo.InvariantCulture) + " сом", false)
        {
            PurchasePrice = purchase, MinQuantity = min, Quantity = qty, Barcode = barcode == "auto" ? "47000000" + id : barcode, Category = category, Kind = kind, Plu = plu,
        };

    private static ShopHealthInput Input(IReadOnlyList<CatalogProductTileVm> products, bool purchase = true, IReadOnlyDictionary<string, ProductExpiryIndex.Mark>? expiry = null,
        int waiting = 0, int errors = 0, DateTime? backup = null, bool noBackup = false) =>
        new(products, purchase, expiry ?? new Dictionary<string, ProductExpiryIndex.Mark>(), waiting, errors, noBackup ? null : backup ?? Now.AddHours(-10), Now);

    [Fact]
    public void HealthyShop_HasNoFindings() => ShopHealth.Check(Input([P("1"), P("2")])).Should().BeEmpty();

    [Fact]
    public void ProductProblems_AreFound_UrgentFirst()
    {
        var found = ShopHealth.Check(Input(
        [
            P("1", price: 0),
            P("2", price: 50, purchase: 60),
            P("3", barcode: null),
            P("4", category: " "),
            P("5", qty: -3),
            P("6", barcode: "111"), P("7", barcode: "111"),
            P("8", qty: 2, min: 5),
        ]));
        found.Select(f => f.Key).Should().Equal("no-price", "below-cost", "negative", "duplicate-barcode", "low", "no-barcode", "no-category");
        found.Single(f => f.Key == "duplicate-barcode").ProductIds.Should().Equal("6", "7");
        found.Single(f => f.Key == "no-price").Examples.Should().Equal("Товар 1");
        found.Select(f => (int)f.Level).Should().BeInAscendingOrder();
    }

    [Fact]
    public void ServicesAndWeighedWithPlu_AreNotNagged()
    {
        var found = ShopHealth.Check(Input([P("1", price: 0, barcode: null, qty: 0, kind: "service"), P("2", barcode: null, plu: 12)]));
        found.Should().BeEmpty();
    }

    [Fact]
    public void WithoutPurchaseRight_BelowCostIsNotShown() =>
        ShopHealth.Check(Input([P("1", price: 50, purchase: 60)], purchase: false)).Should().BeEmpty();

    [Fact]
    public void Expiry_Unsent_AndBackup()
    {
        var marks = new Dictionary<string, ProductExpiryIndex.Mark>
        {
            ["1"] = new("1", "Товар 1", Now.AddDays(-1), -1, true, 3),
            ["2"] = new("2", "Товар 2", Now.AddDays(3), 3, false, 3),
            ["3"] = new("3", "Товар 3", Now.AddDays(30), 30, false, 3),
        };
        var found = ShopHealth.Check(Input([P("1"), P("2"), P("3")], expiry: marks, waiting: 2, errors: 1, backup: Now.AddDays(-5)));
        found.Select(f => f.Key).Should().Equal("unsent-errors", "expired", "unsent-waiting", "backup", "expiring");
        found.Single(f => f.Key == "backup").Title.Should().Contain("29.11.2026");
        ShopHealth.Check(Input([P("1")], noBackup: true)).Single().Key.Should().Be("backup");
    }
}
