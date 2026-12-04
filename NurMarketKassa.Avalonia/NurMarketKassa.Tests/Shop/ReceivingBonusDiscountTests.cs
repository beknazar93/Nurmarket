using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-03 (видео клиента Umag: «Бонус», «Скидка %», «цена со скидкой», ввод суммы строки): расчёты строки прихода, черновик и очередь,
/// проведение — в приход бонус уходит с закупкой 0, а себестоимость карточки товара нулём не затирается. Сервер подставной.</summary>
[Collection("BackgroundReceivingQueue")] // меняет PosApp.CatalogApi и язык — без параллельных соседей
public sealed class ReceivingBonusDiscountTests : IDisposable
{
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;

    public ReceivingBonusDiscountTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose() => UserPreferences.Instance.Language = _oldLanguage;

    private static ReceivingLineVm Existing() => new()
    {
        ProductId = "p1", Barcode = "4600000000011", ProductName = "Молоко 1 л", OriginalName = "Молоко 1 л", OriginalUnit = "шт", Unit = "шт",
        Source = ReceivingSource.Warehouse, Quantity = 4, PurchasePrice = 50, SalePrice = 60, OriginalPurchasePrice = 50, OriginalSalePrice = 60,
    };

    [Fact]
    public void Bonus_ZeroesPurchase_AndTurningItOffReturnsThePrice()
    {
        var line = Existing();

        line.IsBonus = true;

        line.PurchasePrice.Should().Be(0);
        line.LineTotal.Should().Be(0);
        line.CardCost.Should().Be(50, "себестоимость в карточке остаётся прежней");
        line.NameSubText.Should().Contain("Бонус");
        line.PurchaseIsManual.Should().BeTrue("смена поставщика не подставит цену");

        line.IsBonus = false;
        line.PurchasePrice.Should().Be(50);
    }

    [Fact]
    public void TypingAPurchasePrice_RemovesBonusAndDiscount()
    {
        var line = Existing();
        line.IsBonus = true;
        line.SetPurchaseText("45");
        line.IsBonus.Should().BeFalse();
        line.PurchasePrice.Should().Be(45);

        line.SetDiscountPercentText("10").Should().BeTrue();
        line.SetPurchaseText("44");
        line.HasDiscount.Should().BeFalse();
    }

    [Fact]
    public void DiscountPercent_IsCountedFromThePriceBeforeIt_NotStacked()
    {
        var line = Existing();

        line.SetDiscountPercentText("10").Should().BeTrue();
        line.PurchasePrice.Should().Be(45);
        line.LineTotal.Should().Be(180);
        line.SetDiscountPercentText("20 %").Should().BeTrue();
        line.PurchasePrice.Should().Be(40);
        line.ListPrice.Should().Be(50);
        line.SetDiscountPercentText("").Should().BeTrue();
        line.PurchasePrice.Should().Be(50);
        line.HasDiscount.Should().BeFalse();

        line.SetDiscountPercentText("101").Should().BeFalse();
        line.SetDiscountPercentText("abc").Should().BeFalse();
        line.SetDiscountPercentText("100").Should().BeTrue();
        line.IsBonus.Should().BeTrue();
    }

    [Fact]
    public void DiscountedPrice_GivesThePercent_AndZeroMeansBonus()
    {
        var line = Existing();

        line.SetDiscountedPriceText("42,5").Should().BeTrue();

        line.PurchasePrice.Should().Be(42.5);
        line.DiscountPercent.Should().Be(15);
        line.ListPrice.Should().Be(50);
        line.SetDiscountedPriceText("0").Should().BeTrue();
        line.IsBonus.Should().BeTrue();
    }

    [Fact]
    public void LineTotal_Typed_GivesUnitPrice_AndWarnsWhenItDoesNotDivide()
    {
        var line = Existing();

        line.SetLineTotalText("180").Should().BeEmpty();
        line.PurchasePrice.Should().Be(45);
        line.LineTotal.Should().Be(180);

        line.Quantity = 3;
        line.SetLineTotalText("100").Should().BeEmpty("3 × 33,3333 = 100,00");
        line.PurchasePrice.Should().Be(33.3333);

        line.Quantity = 700;
        line.SetLineTotalText("100").Should().Contain("100,03", "цена до 4 знаков не даёт ровно 100 — об этом сказано");
        line.Quantity = 0;
        line.SetLineTotalText("100").Should().NotBeEmpty();
        line.SetLineTotalText("мусор").Should().NotBeEmpty();
    }

    [Fact]
    public void DraftAndQueue_KeepBonusAndDiscount()
    {
        var bonus = Existing();
        bonus.IsBonus = true;
        var cheaper = Existing();
        cheaper.SetDiscountPercentText("10");

        var file = new ReceivingDraftFile { Lines = { bonus.ToDraft(), cheaper.ToDraft() } };
        var back = ReceivingDraftStore.TryParse(ReceivingDraftStore.Serialize(file), out _)!.Lines.Select(d => ReceivingLineVm.FromDraft(d)).ToList();

        back[0].IsBonus.Should().BeTrue();
        back[0].PurchasePrice.Should().Be(0);
        back[0].IsBonus = false;
        back[0].PurchasePrice.Should().Be(50);
        back[1].DiscountPercent.Should().Be(10);
        back[1].ListPrice.Should().Be(50);
        JobLine.From(bonus).ToVm().IsBonus.Should().BeTrue();
        ReceivingDraftStore.Serialize(new ReceivingDraftFile { Lines = { Existing().ToDraft() } }).Should().NotContain("IsBonus", "старые черновики не меняются");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostingABonus_NeverWritesZeroCostIntoTheProductCard(bool withSupplier)
    {
        using var server = new FakeNurCrmServer();
        server.Server.ResetMappings();
        server.StubLogin();
        server.StubProfile();
        server.Json("GET", "/api/main/suppliers/receipts/", 200, "{\"count\":0,\"results\":[]}");
        server.Json("POST", "/api/main/suppliers/s1/receipt/", 200, "{\"id\":\"r-1\",\"total_amount\":\"0.00\"}");
        server.Json("GET", "/api/main/products/p1/", 200, "{\"id\":\"p1\",\"name\":\"Молоко 1 л\",\"quantity\":5,\"price\":\"60.00\",\"purchase_price\":\"50.00\"}");
        server.Json("PATCH", "/api/main/products/p1/", 200, "{\"id\":\"p1\",\"name\":\"Молоко 1 л\",\"price\":\"60.00\",\"purchase_price\":\"50.00\"}");
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url });
        await api.LoginAsync("cashier@test.kg", "12345678");
        var previous = PosApp.CatalogApi;
        PosApp.CatalogApi = new CatalogApiService(api);
        try
        {
            var line = Existing();
            line.IsBonus = true;

            var result = await PurchaseReceivingService.Instance.PostAsync(new[] { line },
                withSupplier ? new PurchaseReceivingService.Supplier("s1", "Поставщик", null, null) : null, false, "тест");

            result.PostedLines.Should().HaveCount(1, string.Join("; ", result.Errors));
            var patches = server.Server.LogEntries.Where(e => e.RequestMessage.Method == "PATCH" && e.RequestMessage.Path.Contains("/products/p1/"))
                .Select(e => (JsonObject)JsonNode.Parse(e.RequestMessage.Body!)!).ToList();
            foreach (var patch in patches.Where(p => p["purchase_price"] is not null))
                double.Parse(patch["purchase_price"]!.ToString(), System.Globalization.CultureInfo.InvariantCulture).Should().Be(50, "себестоимость нулём не затирается");
            if (withSupplier)
            {
                var receipt = server.Server.LogEntries.Single(e => e.RequestMessage.Method == "POST" && e.RequestMessage.Path.Contains("/suppliers/s1/receipt/"));
                var item = (JsonObject)((JsonArray)JsonNode.Parse(receipt.RequestMessage.Body!)!["items"]!)[0]!;
                double.Parse(item["purchase_price"]!.ToString(), System.Globalization.CultureInfo.InvariantCulture).Should().Be(0, "в долг бонус не идёт");
                patches.Should().Contain(p => p["purchase_price"] != null, "после прихода с нулём закупку карточки возвращаем");
            }
            else
                patches.Should().Contain(p => p["quantity"] != null);
        }
        finally
        {
            PosApp.CatalogApi = previous;
        }
    }
}
