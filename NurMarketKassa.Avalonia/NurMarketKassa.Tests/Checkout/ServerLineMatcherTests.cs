using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Helpers;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-21 (ответ Умара 21.12, pos_lines_index): строки ответа pos/quote/ и pos/checkout/ сопоставляются со строками запроса не по порядку — по index/indexes
/// (с проверкой товара и упаковки), иначе по товару + вариант + упаковка + цена; одна строка запроса — одной строке ответа; при replayed:true номерам не верим.
/// Чек: пачка 1 × 100, 3 шт из пачки по 10 (sale_package), ещё пачка 1 × 100.</summary>
[Collection("ServerFeatures")]
public sealed class ServerLineMatcherTests : IDisposable
{
    private static readonly string A = Guid.NewGuid().ToString();
    private static readonly string Pk = Guid.NewGuid().ToString();

    public void Dispose() => ServerCapabilities.ResetMemoryForTests();

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string Cart3() => new JsonObject
    {
        ["items"] = new JsonArray(
            new JsonObject { ["product_id"] = A, ["server_is_weight"] = false, ["product_name"] = "Сигареты", ["quantity"] = 1, ["unit_price"] = 100, ["line_total"] = 100 },
            new JsonObject { ["product_id"] = A, ["sale_package_id"] = Pk, ["server_is_weight"] = false, ["product_name"] = "Сигареты шт", ["quantity"] = 3, ["unit_price"] = 10, ["line_total"] = 30 },
            new JsonObject { ["product_id"] = A, ["server_is_weight"] = false, ["product_name"] = "Сигареты", ["quantity"] = 1, ["unit_price"] = 100, ["line_total"] = 100 }),
    }.ToJsonString();

    private static List<ServerLineMatcher.RequestLine> Requests(string cartJson)
    {
        using var doc = JsonDocument.Parse(cartJson);
        return CartDisplayHelper.EnumerateItems(doc.RootElement).Select(ServerLineMatcher.FromCartLine).ToList();
    }

    private static string Piece(string index) => "{" + index + "\"product\":\"" + A + "\",\"sale_package\":\"" + Pk + "\",\"qty\":\"3.000\",\"price\":\"10.00\"}";
    private static string Packs(string index) => "{" + index + "\"product\":\"" + A + "\",\"sale_package\":null,\"qty\":\"2.000\",\"price\":\"100.00\"}";

    [Fact]
    public void Quote_ServerMergedPacks_OtherOrder_MappedByIndexes()
    {
        var lines = J("[" + Piece("\"index\":1,\"indexes\":[1],") + "," + Packs("\"index\":0,\"indexes\":[0,2],") + "]");
        var map = ServerLineMatcher.Map(Requests(Cart3()), lines, trustIndex: true);
        map.Should().HaveCount(2);
        map[0].Lines.Should().Equal(new[] { 1 }, "штуки — своя строка, хотя пришли первыми");
        map[1].Lines.Should().Equal(new[] { 0, 2 }, "обе пачки сервер слил в одну строку");
    }

    [Fact]
    public void OldServer_NoIndexesNoSalePackage_IndexPlusQty_StillRight()
    {
        var lines = J("[{\"index\":0,\"product\":\"" + A + "\",\"qty\":\"2\",\"price\":\"100.00\"},{\"index\":1,\"product\":\"" + A + "\",\"qty\":\"3\",\"price\":\"10.00\"}]");
        var map = ServerLineMatcher.Map(Requests(Cart3()), lines, trustIndex: true);
        map.Single(m => m.ServerPosition == 0).Lines.Should().Equal(0, 2);
        map.Single(m => m.ServerPosition == 1).Lines.Should().Equal(1);
    }

    [Theory]
    [InlineData(true)]  // номера неверные: проверка упаковки их отбрасывает
    [InlineData(false)] // replayed: номерам не верим вовсе
    public void WrongOrMistrustedIndexes_FallBackToProductPackagePrice(bool trustIndex)
    {
        var lines = J("[" + Piece("\"index\":0,\"indexes\":[0],") + "," + Packs("\"index\":1,\"indexes\":[1],") + "]");
        var map = ServerLineMatcher.Map(Requests(Cart3()), lines, trustIndex);
        map.Single(m => m.ServerPosition == 0).Lines.Should().Equal(new[] { 1 }, "штуки — к строке с той же упаковкой");
        map.Single(m => m.ServerPosition == 1).Lines.Should().Equal(new[] { 0, 2 }, "пачки — по товару, цене и количеству 2");
    }

    [Fact]
    public void OneRequestLine_NeverGoesToTwoServerLines()
    {
        var req = Requests(new JsonObject { ["items"] = new JsonArray(new JsonObject { ["product_id"] = A, ["product_name"] = "X", ["quantity"] = 1, ["unit_price"] = 5 }) }.ToJsonString());
        var lines = J("[{\"index\":0,\"product\":\"" + A + "\",\"qty\":\"1\",\"price\":\"5.00\"},{\"index\":0,\"product\":\"" + A + "\",\"qty\":\"1\",\"price\":\"5.00\"}]");
        ServerLineMatcher.Map(req, lines, trustIndex: true).Should().ContainSingle();
    }

    [Fact]
    public void CustomLine_IndexNull_MatchedByNameAndPrice()
    {
        var req = Requests(new JsonObject { ["items"] = new JsonArray(
            new JsonObject { ["product_id"] = A, ["product_name"] = "X", ["quantity"] = 1, ["unit_price"] = 5 },
            new JsonObject { ["is_custom"] = true, ["product_name"] = "Доставка", ["name"] = "Доставка", ["quantity"] = 1, ["unit_price"] = 50 }) }.ToJsonString());
        var lines = J("[{\"index\":null,\"custom\":true,\"name\":\"Доставка\",\"qty\":\"1\",\"price\":\"50.00\"},{\"index\":0,\"product\":\"" + A + "\",\"qty\":\"1\",\"price\":\"5.00\"}]");
        var map = ServerLineMatcher.Map(req, lines, trustIndex: true);
        map.Single(m => m.ServerPosition == 0).Lines.Should().Equal(1);
        map.Single(m => m.ServerPosition == 1).Lines.Should().Equal(0);
    }

    /// <summary>2026-12-21 (проверка Fable И-2): строка ответа без поля товара (не опознана) по ключу не уходит «Доп. услуге»; с custom: true или product: null — уходит.</summary>
    [Fact]
    public void ServerLineWithoutProductField_NotGivenToCustomLine_UnlessMarkedCustom()
    {
        var req = Requests(new JsonObject { ["items"] = new JsonArray(
            new JsonObject { ["is_custom"] = true, ["product_name"] = "Доставка", ["name"] = "Доставка", ["quantity"] = 1, ["unit_price"] = 50 }) }.ToJsonString());
        ServerLineMatcher.Map(req, J("[{\"qty\":\"1\",\"price\":\"50.00\",\"discount\":\"5.00\"}]"), trustIndex: false).Should().BeEmpty("непонятно, чья строка — скидку никому");
        ServerLineMatcher.Map(req, J("[{\"custom\":true,\"qty\":\"1\",\"price\":\"50.00\"}]"), trustIndex: false).Should().ContainSingle();
        ServerLineMatcher.Map(req, J("[{\"product\":null,\"qty\":\"1\",\"price\":\"50.00\"}]"), trustIndex: false).Should().ContainSingle("поле товара есть и равно null — явно «без товара»");
    }

    // ── pos/checkout/: номера и гарантия из ответа — по index/indexes строк ТЕЛА (одинаковые строки чека в теле склеены) ──

    private static JsonObject Body(string cart)
    {
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PosCheckoutSalePackage, ServerCapabilities.PosLinesIndex);
        var body = QuickCheckoutBody.TryBuild(cart, "cash", "1000", null, null, Guid.NewGuid().ToString(), null, false, null, false, out var why);
        body.Should().NotBeNull(why);
        return body!;
    }

    private static List<JsonElement> Lines(string cartJson) => JsonDocument.Parse(cartJson).RootElement.GetProperty("items").EnumerateArray().Select(e => e.Clone()).ToList();

    [Fact]
    public void Checkout_Body_MergesPacks_KeepsPiecesApart_AndRemembersCartLines()
    {
        var items = Body(Cart3())["items"]!.AsArray().Select(n => n!.AsObject()).ToList();
        items.Should().HaveCount(2, "две пачки — одна позиция тела, штуки — своя");
        QuickCheckoutBody.CartLinesOf(items[0]).Should().Equal(0, 2);
        QuickCheckoutBody.CartLinesOf(items[1]).Should().Equal(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // повтор ключа: index/indexes относятся к первому телу — сопоставление по товару и упаковке
    public void Checkout_SerialsAndWarranty_GoToTheRightCartLines_InOtherOrder(bool replayed)
    {
        var cart = Cart3();
        var body = Body(cart);
        // ответ в другом порядке; при replayed номера намеренно «чужие» (как у первого тела другого состава)
        var pieceIndex = replayed ? "\"index\":0,\"indexes\":[0]," : "\"index\":1,\"indexes\":[1],";
        var packIndex = replayed ? "\"index\":1,\"indexes\":[1]," : "\"index\":0,\"indexes\":[0],";
        var response = J("{\"id\":\"s-1\"," + (replayed ? "\"replayed\":true," : "") + "\"items\":["
                         + "{" + pieceIndex + "\"product\":\"" + A + "\",\"sale_package\":\"" + Pk + "\",\"qty\":\"3\",\"price\":\"10.00\",\"warranty_until\":\"2027-01-01\"},"
                         + "{" + packIndex + "\"product\":\"" + A + "\",\"sale_package\":null,\"qty\":\"2\",\"price\":\"100.00\",\"serial_numbers\":[\"SN-1\",\"SN-2\"],\"warranty_until\":\"2028-01-01\"}]}");

        var enriched = Lines(ServerSerials.WithServerLines(cart, response, replayed ? null : body));

        enriched[1].GetProperty("warranty_until").GetString().Should().Be("2027-01-01", "гарантия штук — своя");
        enriched[1].TryGetProperty("serial_numbers", out _).Should().BeFalse("номера пачек не попадают в строку штук");
        enriched[0].GetProperty("warranty_until").GetString().Should().Be("2028-01-01");
        ServerSerials.LineSerials(enriched[0]).Should().Equal("SN-1", "SN-2");
        enriched[2].GetProperty("warranty_until").GetString().Should().Be("2028-01-01", "вторая пачка — та же позиция тела");
    }
}

/// <summary>2026-12-21 (ответ Умара 21.12): скидки pos/quote/ ложатся на свою строку, когда в чеке пачка и штуки одного товара, а ответ пришёл в другом порядке;
/// в чеке кассы пачка и штуки не сливаются даже при одной цене, штуки одной упаковки — сливаются.</summary>
[Collection("UserPreferences")]
public sealed class PackPieceCartAndQuoteTests : IDisposable
{
    private static readonly string A = Guid.NewGuid().ToString();
    private static readonly string Pk = Guid.NewGuid().ToString();

    public PackPieceCartAndQuoteTests() => PromoV2Store.SetForTests(new PromoV2Store.State());

    public void Dispose() => PromoV2Store.SetForTests(null);

    [Fact]
    public void QuoteDiscount_OnPiecesLine_NotOnPackLine_ServerOrderReversed()
    {
        var root = new JsonObject
        {
            ["items"] = new JsonArray(
                new JsonObject { ["product_id"] = A, ["product_name"] = "Пачка", ["quantity"] = 1, ["unit_price"] = 100, ["line_total"] = 100 },
                new JsonObject { ["product_id"] = A, ["sale_package_id"] = Pk, ["product_name"] = "Штуки", ["quantity"] = 3, ["unit_price"] = 10, ["line_total"] = 30 }),
        };
        var lines = JsonDocument.Parse(
            "[{\"index\":1,\"indexes\":[1],\"product\":\"" + A + "\",\"sale_package\":\"" + Pk + "\",\"qty\":\"3.000\",\"price\":\"10.00\",\"discount\":\"3.00\","
            + "\"applied\":[{\"kind\":\"promotion\",\"id\":\"p\",\"version\":1,\"title\":\"-10%\",\"qty\":\"3\",\"amount\":\"3.00\"}]},"
            + "{\"index\":0,\"indexes\":[0],\"product\":\"" + A + "\",\"sale_package\":null,\"qty\":\"1.000\",\"price\":\"100.00\",\"discount\":\"0.00\",\"applied\":[]}]").RootElement.Clone();

        PromoV2Cart.ApplyServerLines(root, lines).Should().BeTrue();

        var items = (JsonArray)root["items"]!;
        (items[1]![PromoV2Cart.LineField] as JsonObject)!["discount"]!.GetValue<double>().Should().Be(3, "скидка штук — строке штук");
        items[0]![PromoV2Cart.LineField].Should().BeNull("у пачки скидки нет, хотя она первая в чеке");
    }

    /// <summary>2026-12-21 (проверка Fable И-1): 409 total_mismatch — index строк тела pos/checkout/, где «Расход» выброшен (скидка на чек): номера сдвинуты на одну строку чека.
    /// Номеру не верим: скидка штук (без sale_package в ответе) ложится на строку штук по цене и количеству, а не на пачку.</summary>
    [Fact]
    public void Mismatch409_WithExpenseLine_PackAndPieces_DiscountGoesToPieces()
    {
        var root = new JsonObject
        {
            ["items"] = new JsonArray(
                new JsonObject { ["is_custom"] = true, ["product_name"] = "Расход", ["name"] = "Расход", ["quantity"] = 1, ["unit_price"] = -20, ["line_total"] = -20 },
                new JsonObject { ["product_id"] = A, ["product_name"] = "Пачка", ["quantity"] = 1, ["unit_price"] = 100, ["line_total"] = 100 },
                new JsonObject { ["product_id"] = A, ["sale_package_id"] = Pk, ["product_name"] = "Штуки", ["quantity"] = 3, ["unit_price"] = 10, ["line_total"] = 30 }),
        };
        // тело: [пачка (index 0), штуки (index 1)]; поля sale_package в 409 нет
        var lines = JsonDocument.Parse(
            "[{\"index\":1,\"product\":\"" + A + "\",\"qty\":\"3.000\",\"price\":\"10.00\",\"discount\":\"3.00\",\"amount\":\"27.00\"},"
            + "{\"index\":0,\"product\":\"" + A + "\",\"qty\":\"1.000\",\"price\":\"100.00\",\"discount\":\"0.00\",\"amount\":\"100.00\"}]").RootElement.Clone();

        PromoV2Cart.ApplyServerLines(root, lines, indexIsCartOrder: false).Should().BeTrue();

        var items = (JsonArray)root["items"]!;
        (items[2]![PromoV2Cart.LineField] as JsonObject)!["discount"]!.GetValue<double>().Should().Be(3, "скидка штук — строке штук");
        items[1]![PromoV2Cart.LineField].Should().BeNull("пачке скидка не достаётся, хотя её номер в чеке 1");
        items[0]![PromoV2Cart.LineField].Should().BeNull("«Расход» не трогаем");
    }

    [Fact]
    public void Cart_PackAndPieceAtSamePrice_TwoLines_PiecesOfOnePackMerge()
    {
        using var cart = new CartService();
        CartTestHelper.StartEmptyCart(cart);
        var product = CartTestHelper.CreateProduct(A, "Сигареты", 15m);
        cart.AddItem(product, 1, 15.0, Pk);   // штука по цене пачки (край: цены совпали)
        cart.AddItem(product, 1);             // целая пачка
        cart.AddItem(product, 2, 15.0, Pk);   // ещё штуки той же упаковки

        cart.Items.Should().HaveCount(2, "пачка и штуки — разные строки даже при одной цене");
        cart.Items.Single(i => i.SalePackageId == Pk).Quantity.Should().Be(3, "штуки одной упаковки — одна строка");
        cart.Items.Single(i => string.IsNullOrEmpty(i.SalePackageId)).Quantity.Should().Be(1);
    }
}
