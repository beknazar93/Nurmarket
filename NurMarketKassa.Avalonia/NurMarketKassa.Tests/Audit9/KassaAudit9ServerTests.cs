using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace NurMarketKassa.Tests.Audit9;

/// <summary>2026-12-24 (ответ бэкенда к №19, в бою с 24.12 01:24): products/list/?ids= и products/changes/?extra=codes — только за признаками capabilities;
/// 404 карточки без второго запроса; деньги оплаты долга — decimal при прежнем формате тела.</summary>
[Collection("ServerFeatures")]
public sealed class Audit9ServerApiTests : IDisposable
{
    public Audit9ServerApiTests() => ServerCapabilities.SetFeaturesForTests();

    public void Dispose() => ServerCapabilities.SetFeaturesForTests();

    private static async Task<(WireMockServer Server, NurMarketApiClient Client)> StartAsync()
    {
        var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/api/users/auth/login/").UsingMethod("POST"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"access\":\"a\",\"refresh\":\"r\",\"user\":{\"id\":\"u\"}}"));
        var client = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url! });
        await client.LoginAsync("a@b.kg", "12345678");
        return (server, client);
    }

    private static void Get(WireMockServer server, string path, int status, string body) =>
        server.Given(Request.Create().WithPath(path).UsingMethod("GET"))
            .RespondWith(Response.Create().WithStatusCode(status).WithHeader("Content-Type", "application/json").WithBody(body));

    private static List<WireMock.Logging.ILogEntry> Hits(WireMockServer server, string path) =>
        server.LogEntries.Where(e => e.RequestMessage.Path == path).ToList();

    [Fact]
    public async Task ListIds_WithoutFeature_NotSent()
    {
        var (server, client) = await StartAsync();
        using var _ = server;
        Get(server, "/api/main/products/list/", 200, "{\"results\":[]}");
        var api = new CatalogApiService(client);
        (await api.ProductsByIdsAsync([Guid.NewGuid().ToString()])).Should().BeNull("без products_list_ids старый сервер молча отдал бы весь каталог");
        Hits(server, "/api/main/products/list/").Should().BeEmpty();
    }

    [Fact]
    public async Task ListIds_WithFeature_ChunksBy100_PageSize100_AndKeepsOnlyRequested()
    {
        var (server, client) = await StartAsync();
        using var _ = server;
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.ProductsListIds);
        var ids = Enumerable.Range(0, 150).Select(_ => Guid.NewGuid().ToString()).ToList();
        var stranger = Guid.NewGuid().ToString();
        Get(server, "/api/main/products/list/", 200, "{\"results\":[{\"id\":\"" + ids[0] + "\",\"quantity\":\"3\"},{\"id\":\"" + stranger + "\"}]}");
        var api = new CatalogApiService(client);

        var cards = await api.ProductsByIdsAsync(ids);

        cards.Should().NotBeNull();
        cards!.Select(c => c.GetProperty("id").GetString()).Should().BeEquivalentTo(new[] { ids[0] }, "незапрошенный товар в ответе не берём");
        var hits = Hits(server, "/api/main/products/list/");
        hits.Should().HaveCount(2, "150 id — два запроса (до 100 в каждом)");
        foreach (var h in hits)
        {
            h.RequestMessage.Query!["page_size"].Single().Should().Be("100", "меньше 100 не ставить");
            h.RequestMessage.Query!["ids"].Single().Split(',').Length.Should().BeLessOrEqualTo(100);
        }

        (await api.ProductsByIdsAsync(["не-uuid"])).Should().BeNull("не UUID — сервер ответил бы 400 на весь запрос; идём по одной");
        Hits(server, "/api/main/products/list/").Should().HaveCount(2);
    }

    [Fact]
    public async Task ChangesWithCodes_OnlyWithFeature_ExtraCodes_NoIfNoneMatch()
    {
        var (server, client) = await StartAsync();
        using var _ = server;
        Get(server, "/api/main/products/changes/", 200, "{\"results\":[{\"id\":\"p1\",\"barcode\":\"4600000000017\"}],\"cursor\":\"c2\",\"has_more\":false}");
        var api = new CatalogApiService(client);

        (await api.ProductsChangesWithCodesAsync(null, 500)).Status.Should().Be(CatalogFeedStatus.Unsupported, "без product_changes_codes параметр не шлём");
        Hits(server, "/api/main/products/changes/").Should().BeEmpty();

        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.ProductChangesCodes);
        var page = await api.ProductsChangesWithCodesAsync(null, 500);
        page.Status.Should().Be(CatalogFeedStatus.Ok);
        page.Items.Should().ContainSingle();
        page.NextCursor.Should().Be("c2");
        var hit = Hits(server, "/api/main/products/changes/").Single().RequestMessage;
        hit.Query!["extra"].Single().Should().Be("codes");
        hit.Query!.ContainsKey("since").Should().BeFalse("набор кодов всего каталога — без since");
        (hit.Headers?.ContainsKey("If-None-Match") ?? false).Should().BeFalse("ETag варианта с кодами свой — ETag обычной ленты сюда не идёт");
    }

    [Fact]
    public async Task Detail404_UnknownPathMode_NoSecondRequestToListId()
    {
        var (server, client) = await StartAsync();
        using var _ = server;
        Get(server, "/api/main/products/gone-9/", 404, "{\"detail\":\"Not found.\"}");
        Get(server, "/api/main/products/list/gone-9/", 200, "{\"id\":\"gone-9\"}");
        var api = new CatalogApiService(client); // новый сервер — адрес карточки ещё не известен (режим 0)
        (await api.ProductsDetailAsync("gone-9")).Should().BeNull("404 = товар в архиве или удалён");
        Hits(server, "/api/main/products/list/gone-9/").Should().BeEmpty("адреса products/list/{id}/ на сервере нет — второй запрос не шлём");
    }

    [Fact]
    public async Task DebtPayment_IsDecimal_BodyFormatUnchanged()
    {
        var (server, client) = await StartAsync();
        using var _ = server;
        server.Given(Request.Create().WithPath("/api/main/clients/c-9/pay-debt/").UsingMethod("POST"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"paid\":\"1234.56\",\"applied\":[{},{}]}"));
        using var debts = new ClientDebtsApiService(client, new AppSettings { ApiBaseUrl = server.Url! });

        var result = await debts.PayDebtAsync("c-9", 0.1m + 0.2m, "cash", null, "key-a9-debt");

        result.Paid.Should().Be(1234.56m, "деньги ответа — decimal без потери");
        result.Left.Should().Be(-1m, "нет «left» — остаток неизвестен");
        var body = server.LogEntries.Single(e => e.RequestMessage.Path == "/api/main/clients/c-9/pay-debt/").RequestMessage.Body!;
        JsonNode.Parse(body)!["amount"]!.GetValue<string>().Should().Be("0.30", "формат тела прежний — строка с 2 знаками");
        ClientDebtsApiService.ReadDecimal(JsonDocument.Parse("{\"left\":\"450.50\"}").RootElement, "left").Should().Be(450.50m);
        ClientDebtsApiService.ReadDecimal(JsonDocument.Parse("{\"left\":\"1,500.00\"}").RootElement, "left").Should().BeNull("разделитель тысяч не угадываем");
    }

    [Fact]
    public async Task PayRetryAware_ReplayedByKeyJournal_KeepsDecimalAmount()
    {
        var result = await ClientDebtsApiService.PayRetryAwareAsync(
            _ => Task.FromException<PayDebtResult>(new ApiException("conflict", 409, JsonDocument.Parse("{\"code\":\"idempotency_conflict\"}").RootElement.Clone())),
            () => Task.FromResult<IdempotencyRecord?>(new IdempotencyRecord(true, "done", 201, null, "clients/pay-debt")),
            null, isRetry: true, amount: 333.33m);
        result.Paid.Should().Be(333.33m);
        result.Replayed.Should().BeTrue();
    }
}

/// <summary>2026-12-24 (ответ бэкенда 24.12): туши «общий вес» — по полю settings/stock/, а не по признаку; штуки из пачки — остаток из stock[] ответа, хвост без флага.</summary>
[Collection("ServerFeatures")]
public sealed class Audit9StockAnswerTests : IDisposable
{
    private readonly List<string> _added = new();

    public Audit9StockAnswerTests() => ServerCapabilities.SetFeaturesForTests();

    public void Dispose()
    {
        ServerCapabilities.SetFeaturesForTests();
        CatalogCacheService.Products.RemoveAll(t => _added.Contains(t.Id));
    }

    [Fact]
    public void CarcassesShared_ComesFromSettingsField_NotFromCapabilities()
    {
        ServerStock.ParsePolicies(JsonDocument.Parse("{\"costing_method\":\"fifo\",\"carcasses_shared\":true}").RootElement)!.CarcassesShared.Should().BeTrue();
        ServerStock.ParsePolicies(JsonDocument.Parse("{\"costing_method\":\"fifo\",\"carcasses_shared\":false}").RootElement)!.CarcassesShared.Should().BeFalse();
        ServerStock.ParsePolicies(JsonDocument.Parse("{\"costing_method\":\"fifo\"}").RootElement)!.CarcassesShared.Should().BeFalse("нет поля — старый сервер, режим выключен");
        ServerCapabilities.SetFeaturesForTests("carcasses_shared");
        ServerStock.ParsePolicies(JsonDocument.Parse("{\"costing_method\":\"fifo\"}").RootElement)!.CarcassesShared.Should().BeFalse("признака в capabilities нет — смотрим только поле");
    }

    [Fact]
    public void CheckoutStockArray_Parsed_WithServerNumbers()
    {
        // 2026-12-24 (ответ бэкенда #0022a): строка stock[] — ровно {product_id, quantity}; product{id} и другие имена полей сервер не шлёт
        var rows = StockSyncService.ParseCheckoutStock(JsonDocument.Parse(
            "{\"id\":\"s1\",\"stock\":[{\"product_id\":\"a\",\"quantity\":\"0.165\"},{\"product\":{\"id\":\"b\"},\"quantity\":2000},{\"product_id\":\"c\"}]}").RootElement);
        rows.Should().BeEquivalentTo(new[] { ("a", 0.165) }, "строка без product_id или без quantity — не трогаем остаток");
        StockSyncService.ParseCheckoutStock(JsonDocument.Parse("{\"data\":{\"stock\":[{\"product_id\":\"x\",\"quantity\":\"7.000\"}]}}").RootElement)
            .Should().BeEquivalentTo(new[] { ("x", 7.0) });
        StockSyncService.ParseCheckoutStock(JsonDocument.Parse("{\"status\":201,\"sale\":{\"id\":\"s\",\"stock\":[{\"product_id\":\"y\",\"quantity\":\"3.250\"}]}}").RootElement)
            .Should().BeEquivalentTo(new[] { ("y", 3.25) }, "пакет pos/checkout/batch/: results[].sale.stock");
    }

    [Fact]
    public void CheckoutStockArray_AppliedOnlyWithPackPiecesExact()
    {
        var id = Guid.NewGuid().ToString();
        _added.Add(id);
        var tile = new CatalogProductTileVm(id, "Сигареты", "200.00 сом", false) { Unit = "шт", Quantity = 1 };
        CatalogCacheService.Products.Add(tile);
        var answer = JsonDocument.Parse("{\"stock\":[{\"product_id\":\"" + id + "\",\"quantity\":\"0.165\"}]}").RootElement; // 2026-12-24 (#0022a)

        StockSyncService.ApplyCheckoutResponseStock(answer).Should().Be(0, "без pack_pieces_exact — прежнее местное вычитание");
        tile.Quantity.Should().Be(1);

        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PackPiecesExact);
        StockSyncService.ApplyCheckoutResponseStock(answer).Should().Be(1);
        tile.Quantity.Should().Be(0.165, "остаток после чека — из stock[] ответа, не свой пересчёт (0,167)");
    }

    [Fact]
    public async Task PackTail_WithServerFeature_NoAllowNegativeStock()
    {
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PackPiecesTail);
        var body = new JsonObject { ["items"] = new JsonArray(new JsonObject { ["product_id"] = Guid.NewGuid().ToString(), ["quantity"] = 1, ["sale_package"] = "p" }) };
        NegativeStockPolicy.PackTailShortage(body).Should().BeFalse("хвост меньше полштуки пропускает сервер");
        (await NegativeStockPolicy.PackTailShortageVerifiedAsync(body)).Should().BeFalse("allow_negative_stock ради хвоста не шлём");
    }
}

/// <summary>2026-12-24: коды каталога — проход ленты с кодами (без since, по курсору до has_more=false); остатки — пачкой.</summary>
[Collection("CatalogMemoryIndexTests")]
public sealed class Audit9CodesWalkTests : IDisposable
{
    public Audit9CodesWalkTests()
    {
        ProductCodeBackfill.ResetForTests();
        ProductCodeBackfill.FullWalkPagePause = TimeSpan.Zero;
    }

    public void Dispose()
    {
        ProductCodeBackfill.ResetForTests();
        ProductCodeBackfill.FullWalkPagePause = TimeSpan.FromMilliseconds(300);
        try { File.Delete(ProductCodeBackfill.DiskPath); } catch (Exception) { /* временная папка */ }
    }

    private sealed class Feed : ICatalogFeedApi
    {
        public readonly List<string?> Asked = new();
        public string ScopeKey => "";
        public Task<CatalogFeedPage> ProductsChangesAsync(string? since, int limit, string? etag, CancellationToken ct = default) =>
            throw new InvalidOperationException("обычная лента здесь не нужна");
        public Task<CatalogFeedPage> ProductsChangesWithCodesAsync(string? since, int limit, CancellationToken ct = default)
        {
            Asked.Add(since);
            limit.Should().Be(500);
            return Task.FromResult(since is null
                ? new CatalogFeedPage { Status = CatalogFeedStatus.Ok, Items = [JsonDocument.Parse("{\"id\":\"" + Guid.NewGuid() + "\",\"barcode\":\"4600000000017\"}").RootElement.Clone()], NextCursor = "c1", HasMore = true }
                : new CatalogFeedPage { Status = CatalogFeedStatus.Ok, NextCursor = "c2", HasMore = false });
        }
    }

    [Fact]
    public async Task Walk_PagesByCursorUntilHasMoreFalse_AndIsRememberedOnDisk()
    {
        var feed = new Feed();
        await ProductCodeBackfill.FullCodesWalkAsync(feed);
        feed.Asked.Should().Equal(null, "c1");
        ProductCodeBackfill.ResetForTests(); // «перезапуск»
        ProductCodeBackfill.TriedOnDisk(ProductCodeBackfill.FullWalkKey).Should().BeTrue("проход сделан — после перезапуска не повторяем");
    }
}

[Collection("BackgroundReceivingQueue")]
public sealed class Audit9StockBatchTests : IDisposable
{
    private readonly List<string> _added = new();

    public Audit9StockBatchTests() => StockSyncService.ResetRememberedForTests();

    public void Dispose()
    {
        CatalogCacheService.Products.RemoveAll(t => _added.Contains(t.Id));
        StockSyncService.ResetRememberedForTests();
    }

    private sealed class Feed : ICatalogFeedApi
    {
        public readonly List<IReadOnlyList<string>> Asked = new();
        public JsonElement[] Cards = [];
        public string ScopeKey => "";
        public Task<CatalogFeedPage> ProductsChangesAsync(string? since, int limit, string? etag, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<List<JsonElement>?> ProductsByIdsAsync(IReadOnlyList<string> ids, CancellationToken ct = default)
        {
            Asked.Add(ids);
            return Task.FromResult<List<JsonElement>?>(Cards.ToList());
        }
    }

    private string Tile(double qty)
    {
        var id = Guid.NewGuid().ToString();
        _added.Add(id);
        CatalogCacheService.Products.Add(new CatalogProductTileVm(id, "Хлеб", "30.00 сом", false) { Unit = "шт", Quantity = qty });
        return id;
    }

    [Fact]
    public async Task Reread_OneRequestForAll_MissingCardLeftAlone()
    {
        var a = Tile(5);
        var gone = Tile(4);
        var feed = new Feed { Cards = [JsonDocument.Parse("{\"id\":\"" + a + "\",\"quantity\":\"9\"}").RootElement.Clone()] };

        await StockSyncService.RefreshStockBatchAsync([a, gone], feed);

        feed.Asked.Should().ContainSingle("остатки всех товаров — одним запросом products/list/?ids=");
        CatalogCacheService.FindProductById(a)!.Quantity.Should().Be(9);
        CatalogCacheService.FindProductById(gone)!.Quantity.Should().Be(4, "товара нет в ответе — удалён/в архиве, как 404: ничего не пишем");
    }
}
