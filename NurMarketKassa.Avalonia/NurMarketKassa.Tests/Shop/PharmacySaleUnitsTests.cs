using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Helpers;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-17 (сфера «Аптека», ответ Умара: доля пачки через packages_input округляется до 3 знаков и копит ошибку): база товара — таблетка, блистер и упаковка — единицы продажи sale_units
/// (sale_units_input с множителем 10 / 30). Проверяем: тело запроса (без packages_input с долей), перенос чужих единиц с сайта, проверку чисел, варианты «чем продать» на кассе и то, что продажа
/// блистером списывает ровно 10 таблеток, упаковкой — ровно 30 (без накопления ошибки). Файл единиц продажи — во временной папке.</summary>
[Collection("ServerFeatures")]
public sealed class PharmacySaleUnitsTests : IDisposable
{
    private const string TabId = "22222222-2222-2222-2222-222222222222";
    private readonly string _file = Path.Combine(Path.GetTempPath(), "nm-pharm-units-" + Guid.NewGuid().ToString("N")[..8] + ".json");

    public PharmacySaleUnitsTests()
    {
        ProductSaleUnits.FileOverride = _file;
        ProductSaleUnits.ResetForTests();
    }

    public void Dispose()
    {
        ProductSaleUnits.FileOverride = null;
        ProductSaleUnits.ResetForTests();
        try { File.Delete(_file); } catch { /* временный файл */ }
    }

    private static JsonElement Card(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private const string TabletCard =
        "{\"id\":\"" + TabId + "\",\"name\":\"Парацетамол\",\"price\":\"6.00\",\"unit\":\"табл\",\"quantity\":\"300\"," +
        "\"sale_units\":[{\"id\":11,\"name\":\"Блистер\",\"factor\":10,\"price\":\"55.00\"},{\"id\":12,\"name\":\"Упаковка\",\"factor\":30,\"barcode\":\"4600000003030\"}]}";

    private static CatalogProductTileVm Tile() => new(TabId, "Парацетамол", "6.00 сом", false) { Unit = "табл", Quantity = 300 };

    // ───────────── поля окна ↔ единицы ─────────────

    [Fact]
    public void Read_TakesBlisterAndPack_FromServerUnits()
    {
        ProductSaleUnits.Remember(TabId, Card(TabletCard));
        var d = PharmacySaleUnits.Read(ProductSaleUnits.For(TabId));
        d.BlisterQty.Should().Be(10m);
        d.BlisterPrice.Should().Be(55m);
        d.PackQty.Should().Be(30m);
        d.PackPrice.Should().BeNull("цена упаковки на сервере не задана — считается сервером");
    }

    [Fact]
    public void BuildInput_NewProduct_BlisterAndPack_AsSaleUnits_NoFractionalPackages()
    {
        var input = PharmacySaleUnits.BuildInput(Array.Empty<ProductSaleUnits.Unit>(), new PharmacySaleUnits.Draft(30m, 150m, 10m, null));

        input.Select(u => (u.Name, u.Factor)).Should().Equal((PharmacySaleUnits.BlisterName, 10m), (PharmacySaleUnits.PackName, 30m));
        var wire = PharmacySaleUnits.ToWire(input);
        var json = JsonSerializer.Serialize(wire);
        using var doc = JsonDocument.Parse(json);
        var pack = doc.RootElement.EnumerateArray().Single(e => e.GetProperty("factor").GetDecimal() == 30m);
        pack.GetProperty("price").GetString().Should().Be("150.00");
        pack.TryGetProperty("id", out _).Should().BeFalse("новая единица — без id");
        var blister = doc.RootElement.EnumerateArray().Single(e => e.GetProperty("factor").GetDecimal() == 10m);
        blister.TryGetProperty("price", out _).Should().BeFalse("цена не задана — считает сервер (таблетка × 10)");
    }

    [Fact]
    public void BuildInput_KeepsIdsBarcodesAndForeignUnitsFromSite()
    {
        ProductSaleUnits.Remember(TabId, Card(
            "{\"sale_units\":[{\"id\":11,\"name\":\"Блистер\",\"factor\":10},{\"id\":12,\"name\":\"Упаковка\",\"factor\":30,\"barcode\":\"4600000003030\",\"wholesale_price\":\"140.00\"}," +
            "{\"id\":13,\"name\":\"Коробка\",\"factor\":300,\"barcode\":\"4600000009999\"}]}"));

        var input = PharmacySaleUnits.BuildInput(ProductSaleUnits.For(TabId), new PharmacySaleUnits.Draft(50m, 260m, 10m, null));

        input.Should().HaveCount(3);
        var pack = input.Single(u => u.Id == "12");
        pack.Factor.Should().Be(50m);
        pack.Price.Should().Be(260m);
        pack.Barcode.Should().Be("4600000003030", "штрихкод и опт упаковки переносятся");
        pack.WholesalePrice.Should().Be(140m);
        input.Single(u => u.Id == "13").Should().Match<SaleUnitInput>(u => u.Factor == 300m && u.Barcode == "4600000009999", "«Коробка» с сайта не затирается");
        input.Single(u => u.Id == "11").Factor.Should().Be(10m);
    }

    [Fact]
    public void BuildInput_ClearedField_RemovesOnlyThatUnit()
    {
        ProductSaleUnits.Remember(TabId, Card(TabletCard));
        var input = PharmacySaleUnits.BuildInput(ProductSaleUnits.For(TabId), new PharmacySaleUnits.Draft(30m, null, null, null));
        input.Should().ContainSingle().Which.Id.Should().Be("12");
    }

    [Theory]
    [InlineData(1, null, false)]       // единица в одну таблетку — не единица
    [InlineData(30, 10, true)]
    [InlineData(10, 30, false)]        // блистер больше упаковки
    [InlineData(30, 30, false)]
    [InlineData(null, 10, true)]
    [InlineData(null, null, true)]
    public void Validate_PackAndBlister(int? pack, int? blister, bool ok) =>
        (PharmacySaleUnits.Validate(new PharmacySaleUnits.Draft(pack, null, blister, null)) is null).Should().Be(ok);

    [Fact]
    public void Validate_FractionalTablets_Refused() =>
        PharmacySaleUnits.Validate(new PharmacySaleUnits.Draft(12.5m, null, null, null)).Should().NotBeNull();

    // ───────────── тело запроса ─────────────

    [Fact]
    public void ProductBody_HasSaleUnitsInput_AndNoPackagesInputFraction()
    {
        var request = new ProductEditRequest
        {
            Name = "Парацетамол", IsNew = true, Unit = "табл", Price = 6, SendPrice = true,
            SaleUnitsInput = PharmacySaleUnits.BuildInput(Array.Empty<ProductSaleUnits.Unit>(), new PharmacySaleUnits.Draft(30m, null, 10m, null)),
        };

        var body = CatalogApiService.BuildProductBody(request);

        body.Should().ContainKey("sale_units_input");
        ((object[])body["sale_units_input"]!).Should().HaveCount(2);
        ((object[])body["packages_input"]!).Should().BeEmpty("packages_input аптека не использует — только пустой массив, как у новых товаров веб-формы");
    }

    [Fact]
    public void ProductBody_WithoutUnits_DoesNotTouchSaleUnits()
    {
        var body = CatalogApiService.BuildProductBody(new ProductEditRequest { Name = "Товар", IsNew = false });
        body.Should().NotContainKey("sale_units_input", "блок не менялся — единицы на сервере остаются как есть");
    }

    [Fact]
    public void Request_SurvivesPendingQueueJson_WithUnitsAndAttributes()
    {
        var request = new ProductEditRequest
        {
            Name = "Парацетамол", IsNew = true, PharmacyAttributes = true,
            Attributes = new PharmacyInfo { Inn = "парацетамол", Rx = false }.BuildAttributes(),
            SaleUnitsInput = PharmacySaleUnits.BuildInput(Array.Empty<ProductSaleUnits.Unit>(), new PharmacySaleUnits.Draft(30m, 150m, 10m, null)),
        };

        var copy = JsonSerializer.Deserialize<ProductEditRequest>(JsonSerializer.Serialize(request))!;
        copy.SaleUnitsInput.Should().HaveCount(2);
        copy.SaleUnitsInput!.Select(u => u.Factor).Should().BeEquivalentTo(new[] { 10m, 30m });
        copy.Attributes.Should().NotBeNullOrEmpty("в очереди «создать позже» (офлайн) карточка лекарства едет вместе с товаром");
        copy.PharmacyAttributes.Should().BeTrue();
        var body = CatalogApiService.BuildProductBody(copy);
        body.Should().ContainKey("attributes").And.ContainKey("sale_units_input");
    }

    // ───────────── касса: «чем продать» и списание ─────────────

    [Fact]
    public void Choices_TabletThenBlisterThenPack_WithServerPrices()
    {
        ProductSaleUnits.Remember(TabId, Card(TabletCard));
        var choices = PharmacySaleUnits.Choices(TabId, "табл", 6m);

        choices.Should().HaveCount(3);
        choices[0].Unit.Should().BeNull("первая — базовая таблетка");
        choices[0].Price.Should().Be(6m);
        choices[1].Unit!.Factor.Should().Be(10m);
        choices[1].Price.Should().Be(55m, "цена блистера с сервера");
        choices[2].Unit!.Factor.Should().Be(30m);
        choices[2].Price.Should().Be(180m, "цены упаковки нет — таблетка × 30, как считает сервер");
    }

    [Fact]
    public void Choices_NoUnitsOrNoServerId_NothingToChoose()
    {
        PharmacySaleUnits.Choices(TabId, "табл", 6m).Should().BeEmpty("нет единиц — окно выбора не нужно, всё как раньше");
        ProductSaleUnits.Set(TabId, new[] { new ProductSaleUnits.Unit { Name = "Блистер", Factor = 10m } }); // без id — на сервере ещё не сохранена
        PharmacySaleUnits.Choices(TabId, "табл", 6m).Should().BeEmpty();
    }

    [Fact]
    public void Sale_ByBlisterDeductsTenTablets_ByPackThirty_ExactlyWithoutDrift()
    {
        ProductSaleUnits.Remember(TabId, Card(TabletCard));
        var cart = new CartService();
        CartTestHelper.StartEmptyCart(cart);
        var tile = Tile();

        cart.AddSaleUnitItem(tile, "11", 3, wholesale: false); // 3 блистера
        cart.AddSaleUnitItem(tile, "12", 1, wholesale: false); // 1 упаковка
        cart.AddItem(tile, 5);                                 // 5 таблеток по одной

        var lines = CartDisplayHelper.EnumerateItems(cart.Root).ToList();
        var byUnit = lines.Select(l => CartDisplayHelper.LineQuantityInStockUnits(l, tile)).OrderBy(x => x).ToList();
        byUnit.Should().Equal(5d, 30d, 30d);
        byUnit.Sum().Should().Be(65d, "3 × 10 + 30 + 5 таблеток — целое число, без «0,99» от долей пачки");
        cart.Dispose();
    }
}
