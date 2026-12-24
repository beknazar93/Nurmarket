using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-22 (проверка Fable В-2, ответ Умара #0010a): variant в строках pos/quote/ и pos/checkout/ — строка-UUID или null. Сравнение без учёта регистра и пробелов;
/// variant = null при варианте в строке чека (офлайн-чек, variant_missing — сервер списал с товара) по номеру не отвергается, по ключу — по предупреждению variant_missing.</summary>
[Collection("ServerFeatures")]
public sealed class ServerLineMatcherVariantTests : IDisposable
{
    private static readonly string A = Guid.NewGuid().ToString();
    private static readonly string V1 = Guid.NewGuid().ToString();
    private static readonly string V2 = Guid.NewGuid().ToString();

    public void Dispose() => ServerCapabilities.ResetMemoryForTests();

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static JsonObject Line(string? variant, double price = 500, string name = "Футболка") =>
        variant is null
            ? new JsonObject { ["product_id"] = A, ["product_name"] = name, ["quantity"] = 1, ["unit_price"] = price, ["line_total"] = price }
            : new JsonObject { ["product_id"] = A, ["server_variant_id"] = variant, ["product_name"] = name, ["quantity"] = 1, ["unit_price"] = price, ["line_total"] = price };

    private static string Cart(params JsonObject[] lines) => new JsonObject { ["items"] = new JsonArray(lines.Cast<JsonNode>().ToArray()) }.ToJsonString();

    private static List<ServerLineMatcher.RequestLine> Requests(string cartJson)
    {
        using var doc = JsonDocument.Parse(cartJson);
        return CartDisplayHelper.EnumerateItems(doc.RootElement).Select(ServerLineMatcher.FromCartLine).ToList();
    }

    [Fact]
    public void VariantUuid_OtherCaseAndSpaces_Matches()
    {
        var req = Requests(Cart(Line(V1)));
        var lines = J("[{\"product\":\"" + A + "\",\"variant\":\"  " + V1.ToUpperInvariant() + " \",\"qty\":\"1\",\"price\":\"500.00\"}]");
        ServerLineMatcher.Map(req, lines, trustIndex: false).Should().ContainSingle().Which.Lines.Should().Equal(0);
    }

    [Fact]
    public void VariantNull_ByIndex_NotRejected()
    {
        var req = Requests(Cart(Line(V1)));
        var lines = J("[{\"index\":0,\"indexes\":[0],\"product\":\"" + A + "\",\"variant\":null,\"qty\":\"1\",\"price\":\"500.00\"}]");
        ServerLineMatcher.Map(req, lines, trustIndex: true).Should().ContainSingle("сервер мог списать с товара (variant_missing) — номер верный").Which.Lines.Should().Equal(0);
    }

    [Fact]
    public void VariantOtherUuid_ByIndex_Rejected()
    {
        var req = Requests(Cart(Line(V1)));
        var lines = J("[{\"index\":0,\"indexes\":[0],\"product\":\"" + A + "\",\"variant\":\"" + V2 + "\",\"qty\":\"1\",\"price\":\"500.00\"}]");
        ServerLineMatcher.Map(req, lines, trustIndex: true).Should().BeEmpty("другой размер — не эта строка");
    }

    [Fact]
    public void VariantNotUuid_ByIndex_NotRejected_ByKey_Rejected()
    {
        var req = Requests(Cart(Line(V1)));
        var lines = J("[{\"index\":0,\"product\":\"" + A + "\",\"variant\":\"XL\",\"qty\":\"1\",\"price\":\"500.00\"}]");
        ServerLineMatcher.Map(req, lines, trustIndex: true).Should().ContainSingle("неожиданный формат (название) по номеру не отвергаем");
        ServerLineMatcher.Map(req, lines, trustIndex: false).Should().BeEmpty("по ключу название с UUID не сверить");
    }

    /// <summary>Офлайн-чек: размер V2 на сервере не найден — строка variant = null, index = null, indexes = [], warnings variant_missing {index: 1}.</summary>
    [Fact]
    public void VariantMissing_IndexEmpty_MatchedByWarning_NotStealingOtherVariant()
    {
        var req = Requests(Cart(Line(V1), Line(V2)));
        // строка variant = null — первой в ответе: без предупреждений она могла бы забрать строку V1
        var lines = J("[{\"index\":null,\"indexes\":[],\"product\":\"" + A + "\",\"variant\":null,\"qty\":\"1\",\"price\":\"500.00\",\"discount\":\"0.00\"},"
                      + "{\"index\":0,\"indexes\":[0],\"product\":\"" + A + "\",\"variant\":\"" + V1 + "\",\"qty\":\"1\",\"price\":\"500.00\"}]");

        var map = ServerLineMatcher.Map(req, lines, trustIndex: true, variantMissing: new[] { 1 });
        map.Single(m => m.ServerPosition == 0).Lines.Should().Equal(new[] { 1 }, "строка из предупреждения variant_missing");
        map.Single(m => m.ServerPosition == 1).Lines.Should().Equal(0);

        var soft = ServerLineMatcher.Map(req, lines, trustIndex: false);
        soft.Single(m => m.ServerPosition == 1).Lines.Should().Equal(new[] { 0 }, "строка с явным вариантом выбирает первой");
        soft.Single(m => m.ServerPosition == 0).Lines.Should().Equal(1);

        ServerLineMatcher.Map(req, lines, trustIndex: true, variantMissing: Array.Empty<int>())
            .Should().ContainSingle("предупреждений variant_missing нет — строку без варианта по ключу строке с вариантом не отдаём").Which.ServerPosition.Should().Be(1);
    }

    [Fact]
    public void Checkout_VariantMissingWarning_WarrantyGoesToItsLine()
    {
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PosCheckoutSalePackage, ServerCapabilities.PosLinesIndex);
        var cart = Cart(Line(V1, 500, "Футболка S"), Line(V2, 600, "Футболка M"));
        var body = QuickCheckoutBody.TryBuild(cart, "cash", "2000", null, null, Guid.NewGuid().ToString(), null, false, null, false, out var why);
        body.Should().NotBeNull(why);
        var response = J("{\"id\":\"s-1\",\"warnings\":[{\"code\":\"variant_missing\",\"index\":1}],\"items\":["
                         + "{\"index\":null,\"indexes\":[],\"product\":\"" + A + "\",\"variant\":null,\"qty\":\"1\",\"price\":\"600.00\",\"warranty_until\":\"2027-06-01\"},"
                         + "{\"index\":0,\"indexes\":[0],\"product\":\"" + A + "\",\"variant\":\"" + V1 + "\",\"qty\":\"1\",\"price\":\"500.00\",\"warranty_until\":\"2027-01-01\"}]}");

        var enriched = JsonDocument.Parse(ServerSerials.WithServerLines(cart, response, body)).RootElement.GetProperty("items").EnumerateArray().Select(e => e.Clone()).ToList();

        enriched[0].GetProperty("warranty_until").GetString().Should().Be("2027-01-01");
        enriched[1].GetProperty("warranty_until").GetString().Should().Be("2027-06-01", "строка без найденного варианта — по предупреждению variant_missing");
    }
}

/// <summary>2026-12-22 (проверка Fable В-1): 409 total_mismatch, строки без поля товара — номеру тела верим, только если «Расхода» и одинаковых строк нет (номер тела = номер чека).</summary>
[Collection("UserPreferences")]
public sealed class Mismatch409IndexFallbackTests : IDisposable
{
    private static readonly string A = Guid.NewGuid().ToString();
    private static readonly string B = Guid.NewGuid().ToString();

    public Mismatch409IndexFallbackTests() => PromoV2Store.SetForTests(new PromoV2Store.State());

    public void Dispose() => PromoV2Store.SetForTests(null);

    private static JsonElement NoProductLines() => JsonDocument.Parse(
        "[{\"index\":1,\"qty\":\"2.000\",\"price\":\"50.00\",\"discount\":\"10.00\",\"amount\":\"90.00\"},"
        + "{\"index\":0,\"qty\":\"1.000\",\"price\":\"100.00\",\"discount\":\"0.00\",\"amount\":\"100.00\"}]").RootElement.Clone();

    [Fact]
    public void NoProductField_NoExpense_NoDuplicates_DiscountByIndex()
    {
        var root = new JsonObject
        {
            ["items"] = new JsonArray(
                new JsonObject { ["product_id"] = A, ["product_name"] = "Чай", ["quantity"] = 1, ["unit_price"] = 100, ["line_total"] = 100 },
                new JsonObject { ["product_id"] = B, ["product_name"] = "Сахар", ["quantity"] = 2, ["unit_price"] = 50, ["line_total"] = 100 }),
        };

        PromoV2Cart.ApplyServerLines(root, NoProductLines(), indexIsCartOrder: false).Should().BeTrue("скидка сервера не должна теряться, как до 1.18.15");

        var items = (JsonArray)root["items"]!;
        (items[1]![PromoV2Cart.LineField] as JsonObject)!["discount"]!.GetValue<double>().Should().Be(10);
    }

    [Fact]
    public void NoProductField_WithExpense_IndexNotTrusted()
    {
        var root = new JsonObject
        {
            ["items"] = new JsonArray(
                new JsonObject { ["is_custom"] = true, ["product_name"] = "Расход", ["name"] = "Расход", ["quantity"] = 1, ["unit_price"] = -20, ["line_total"] = -20 },
                new JsonObject { ["product_id"] = A, ["product_name"] = "Чай", ["quantity"] = 1, ["unit_price"] = 100, ["line_total"] = 100 },
                new JsonObject { ["product_id"] = B, ["product_name"] = "Сахар", ["quantity"] = 2, ["unit_price"] = 50, ["line_total"] = 100 }),
        };

        PromoV2Cart.ApplyServerLines(root, NoProductLines(), indexIsCartOrder: false).Should().BeFalse("«Расход» выброшен из тела — номера сдвинуты, не гадаем");
    }

    [Fact]
    public void NoProductField_DuplicateLines_IndexNotTrusted()
    {
        var root = new JsonObject
        {
            ["items"] = new JsonArray(
                new JsonObject { ["product_id"] = A, ["product_name"] = "Чай", ["quantity"] = 1, ["unit_price"] = 100, ["line_total"] = 100 },
                new JsonObject { ["product_id"] = B, ["product_name"] = "Сахар", ["quantity"] = 2, ["unit_price"] = 50, ["line_total"] = 100 },
                new JsonObject { ["product_id"] = A, ["product_name"] = "Чай", ["quantity"] = 1, ["unit_price"] = 100, ["line_total"] = 100 }),
        };

        PromoV2Cart.ApplyServerLines(root, NoProductLines(), indexIsCartOrder: false).Should().BeFalse("одинаковые строки сервер склеил — номера тела не равны номерам чека");
    }
}
