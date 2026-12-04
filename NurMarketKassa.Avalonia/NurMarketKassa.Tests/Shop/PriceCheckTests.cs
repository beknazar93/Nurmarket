using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-03 (задача «проверка цены без чека»): что показываем по товару — цена как в чеке, опт, упаковка, размер, остаток.</summary>
public sealed class PriceCheckTests
{
    private static CatalogProductTileVm Milk() => new("pc-u1", "Молоко 930 мл", "95.50 сом", false)
    {
        Barcode = "4600000000028", Unit = "шт", Quantity = 12, WholesalePrice = 80, DiscountPercent = 5,
    };

    [Fact]
    public void Card_ShowsPriceUnitWholesaleStockAndDiscountNote()
    {
        var card = PriceCheck.For(Milk());

        card.Title.Should().Be("Молоко 930 мл");
        card.Price.Should().Be(MoneyText.Som(95.5m));
        card.PerUnit.Should().Contain("шт");
        card.Notes.Should().Contain(n => n.Contains(MoneyText.Som(80m)));
        card.Notes.Should().Contain(n => n.Contains("12 шт"));
        card.Notes.Should().Contain(n => n.Contains("5 %"));
        card.Notes.Should().Contain(n => n.Contains("4600000000028"));
    }

    [Fact]
    public void Pack_WithoutOwnPrice_IsBaseTimesFactor()
    {
        var card = PriceCheck.ForPack(Milk(), new ProductSaleUnits.Unit { Id = "u", Name = "Ящик", Factor = 12m });

        card.Price.Should().Be(MoneyText.Som(1146m));
        card.Title.Should().Contain("Ящик");
        card.Notes.Should().Contain(n => n.Contains(MoneyText.Som(95.5m)));
    }

    [Fact]
    public void SizeLabel_UsesTheSizePriceAndStock()
    {
        var product = Milk();
        var size = new ProductVariantDto { Id = "v", Size = "XL", Color = "красный", Price = 120, Quantity = 3 };

        var card = PriceCheck.For(product, new ProductCodeLookup.Hit(product, ProductCodeLookup.HitKind.Variant, size), "2900000000011");

        card.Price.Should().Be(MoneyText.Som(120m));
        card.Title.Should().EndWith("XL, красный");
        card.Notes.Should().Contain(n => n.EndsWith(": 3"));
        card.Notes.Should().NotContain(n => n.Contains("12 шт"), "остаток всего товара рядом с остатком размера путает");
    }

    [Theory]
    [InlineData("4600000000028", true)]
    [InlineData("123", false)]
    [InlineData("молоко 930", false)]
    public void LooksLikeCode(string text, bool expected) => PriceCheck.LooksLikeCode(text).Should().Be(expected);

    [Fact]
    public void ByName_FindsByWords()
    {
        var found = PriceCheck.ByName([Milk(), new CatalogProductTileVm("pc-u2", "Хлеб", "30 сом", false)], "молок");

        found.Should().ContainSingle().Which.Id.Should().Be("pc-u1");
    }
}
