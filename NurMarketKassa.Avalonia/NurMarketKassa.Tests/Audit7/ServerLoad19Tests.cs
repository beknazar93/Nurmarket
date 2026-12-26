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

namespace NurMarketKassa.Tests.Audit7;

/// <summary>2026-12-23 (вопрос бэкенда №19: касса раз в ~3 минуты читает карточки products/{id}/ по одной): перечитывание остатка только когда нужно,
/// битый чек в очереди не блокирует весь каталог, адрес карточки запоминается, «коды уже дочитывали» — на диске, User-Agent кассы.</summary>
[Collection("BackgroundReceivingQueue")]
public sealed class ServerLoad19StockTests : IDisposable
{
    private readonly List<CatalogProductTileVm> _saved = CatalogCacheService.Products.ToList();
    private readonly List<string> _queued = new();

    public ServerLoad19StockTests()
    {
        StockSyncService.ResetRememberedForTests();
        FeedStockGuard.InvalidateSnapshot();
    }

    public void Dispose()
    {
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
        StockSyncService.ResetRememberedForTests();
        try { OfflineDatabase.RemoveIds(_queued); } catch (Exception) { /* временная база */ }
        FeedStockGuard.InvalidateSnapshot();
    }

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string Tile(double qty)
    {
        var id = Guid.NewGuid().ToString();
        CatalogCacheService.Products.Add(new CatalogProductTileVm(id, "Хлеб", "30.00 сом", false) { Unit = "шт", Quantity = qty });
        return id;
    }

    [Fact]
    public void SkippedFeedStock_SameAsKassa_NoReread()
    {
        var id = Tile(7);
        StockSyncService.NoteSkippedFeedStock(id, J("{\"id\":\"" + id + "\",\"quantity\":\"7\"}")).Should().BeFalse("остаток сервера равен кассовому — перечитывать карточку незачем");
        StockSyncService.NoteSkippedFeedStock(id, J("{\"id\":\"" + id + "\",\"price\":\"30\"}")).Should().BeFalse("в ответе нет остатка — пропускать нечего");
        StockSyncService.TryApplyRememberedStock(id).Should().BeFalse("ничего не запомнено");
    }

    [Fact]
    public void SkippedFeedStock_Differs_RememberedAndAppliedWithoutRequest()
    {
        var id = Tile(7);
        StockSyncService.NoteSkippedFeedStock(id, J("{\"id\":\"" + id + "\",\"quantity\":\"12\"}")).Should().BeTrue("приход на другом ПК — остаток отличается");
        StockSyncService.TryApplyRememberedStock(id).Should().BeTrue("с ответа здесь ничего не менялось — применяем без запроса products/{id}/");
        StockSyncService.TryApplyRememberedStock(id).Should().BeFalse("запомненное применяется один раз");
    }

    [Fact]
    public void Remembered_NotUsed_AfterLocalSaleOrQueueChange()
    {
        var sold = Tile(7);
        StockSyncService.NoteSkippedFeedStock(sold, J("{\"id\":\"" + sold + "\",\"quantity\":\"12\"}")).Should().BeTrue();
        StockSyncService.MarkLocallyTouched(sold); // продажа здесь после ответа
        StockSyncService.TryApplyRememberedStock(sold).Should().BeFalse("ответ мог не учесть продажу — нужна карточка с сервера");

        var other = Tile(7);
        StockSyncService.NoteSkippedFeedStock(other, J("{\"id\":\"" + other + "\",\"quantity\":\"12\"}")).Should().BeTrue();
        var e = new OfflineSaleEntry
        {
            Id = Guid.NewGuid().ToString("N"), PaymentMethod = "cash", CashReceived = "30", CreatedAt = DateTimeOffset.Now,
            CartJson = new JsonObject { ["items"] = new JsonArray(new JsonObject { ["product_id"] = Guid.NewGuid().ToString(), ["product_name"] = "x", ["quantity"] = 1, ["unit_price"] = 30.0 }) }.ToJsonString(),
        };
        OfflinePendingSalesStore.Append(e);
        _queued.Add(e.Id);
        StockSyncService.TryApplyRememberedStock(other).Should().BeFalse("очередь чеков изменилась — запомненное не применяем");
    }

    [Fact]
    public void BrokenQueuedReceipt_DoesNotBlockWholeFeed()
    {
        var e = new OfflineSaleEntry { Id = Guid.NewGuid().ToString("N"), PaymentMethod = "cash", CashReceived = "30", CreatedAt = DateTimeOffset.Now, CartJson = "{ битый" };
        OfflinePendingSalesStore.Append(e);
        _queued.Add(e.Id);
        var allow = FeedStockGuard.Create();
        allow(Guid.NewGuid().ToString()).Should().BeTrue("битый чек не блокирует остаток всех товаров ленты (раньше — до 100 перечитываний карточек)");
    }

    // 2026-12-25 (бэкенд, журнал 23.12: ~180 тыс. products/{id}/ в сутки, каждый товар раз в 90–180 с): лента с применённым остатком снимает отложенное перечитывание карточки.
    [Fact]
    public void FeedAppliedStock_CancelsPendingCardReread()
    {
        var id = Tile(7);
        StockSyncService.ScheduleStockReread(id, TimeSpan.FromMinutes(10));
        StockSyncService.IsRereadScheduled(id).Should().BeTrue();

        var page = new CatalogFeedPage { Status = CatalogFeedStatus.Ok, Items = [J("{\"id\":\"" + id + "\",\"price\":\"30\",\"quantity\":\"9\"}")] };
        CatalogFeedSync.Apply(page, "https://example.invalid/", allowStock: true, allowStockFor: _ => true);

        StockSyncService.IsRereadScheduled(id).Should().BeFalse("свежий остаток сервера уже пришёл лентой — запрос products/{id}/ не нужен");
    }

    // 2026-12-25: сверка недавних каждые 150 с больше не даёт карточку товара на каждом круге — не чаще раза в 5 минут, запись откладывается, а не теряется.
    [Fact]
    public void CardReread_SameProduct_AtMostOncePer5Minutes()
    {
        var id = Guid.NewGuid().ToString();
        var start = 1_000_000L;
        var asked = 0;
        for (var cycle = 0; cycle < 10; cycle++) // 10 кругов сверки недавних по 150 с = 25 минут
        {
            var now = start + cycle * 150_000L;
            if (!StockSyncService.DeferCardReread(id, now, out var due))
            {
                asked++;
                StockSyncService.MarkCardReread(id, now); // 2026-12-26: сервер ответил — отметка ставится после успешного запроса
            }
            else
                due.Should().BeGreaterThan(now, "отложенное перечитывание остаётся в очереди со сроком позже");
        }
        asked.Should().Be(5, "раньше — 10 запросов products/{id}/ за 25 минут, теперь не чаще раза в 5 минут");
        StockSyncService.DeferCardReread(Guid.NewGuid().ToString(), start, out _).Should().BeFalse("другой товар — своя отметка");
    }

    // 2026-12-26 (аудит кассы): запрос не удался (отметки нет) — следующий круг спрашивает снова, а не ждёт 5 минут.
    [Fact]
    public void CardReread_FailedRequest_DoesNotDefer()
    {
        var id = Guid.NewGuid().ToString();
        StockSyncService.DeferCardReread(id, 2_000_000L, out _).Should().BeFalse();
        StockSyncService.DeferCardReread(id, 2_000_000L + 150_000L, out _).Should().BeFalse("прошлый запрос не дошёл — отметки «спросили» нет");
        StockSyncService.MarkCardReread(id, 2_000_000L + 150_000L);
        StockSyncService.DeferCardReread(id, 2_000_000L + 300_000L, out _).Should().BeTrue("после ответа сервера — не чаще раза в 5 минут");
    }
}

[Collection("ServerFeatures")]
public sealed class ServerLoad19ApiTests
{
    private static async Task<(WireMockServer Server, CatalogApiService Api)> StartAsync()
    {
        var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/api/users/auth/login/").UsingMethod("POST"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"access\":\"a\",\"refresh\":\"r\",\"user\":{\"id\":\"u\"}}"));
        var client = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url! });
        await client.LoginAsync("a@b.kg", "12345678");
        return (server, new CatalogApiService(client));
    }

    private static void Product(WireMockServer server, string path, int status, string body) =>
        server.Given(Request.Create().WithPath(path).UsingMethod("GET"))
            .RespondWith(Response.Create().WithStatusCode(status).WithHeader("Content-Type", "application/json").WithBody(body));

    private static int Hits(WireMockServer server, string pathPart) => server.LogEntries.Count(e => e.RequestMessage.Path.Contains(pathPart, StringComparison.Ordinal));

    [Fact]
    public async Task DetailPath_Remembered_DeletedProduct_NotAskedTwice()
    {
        var (server, api) = await StartAsync();
        using var _ = server;
        Product(server, "/api/main/products/p1/", 200, "{\"id\":\"p1\",\"quantity\":\"3\"}");
        Product(server, "/api/main/products/gone/", 404, "{\"detail\":\"Not found.\"}");
        Product(server, "/api/main/products/list/gone/", 404, "{\"detail\":\"Not found.\"}");

        (await api.ProductsDetailAsync("p1")).Should().NotBeNull();
        api.DetailPathModeForTests.Should().Be(1);
        (await api.ProductsDetailAsync("gone")).Should().BeNull();
        Hits(server, "/products/list/").Should().Be(0, "адрес карточки известен — 404 удалённого товара не повторяем в products/list/{id}/");
    }

    [Fact]
    public async Task DetailPath_OldServer_GoesStraightToList()
    {
        var (server, api) = await StartAsync();
        using var _ = server;
        Product(server, "/api/main/products/p1/", 405, "{\"detail\":\"Method not allowed\"}");
        Product(server, "/api/main/products/p2/", 405, "{\"detail\":\"Method not allowed\"}");
        Product(server, "/api/main/products/list/p1/", 200, "{\"id\":\"p1\"}");
        Product(server, "/api/main/products/list/p2/", 200, "{\"id\":\"p2\"}");

        (await api.ProductsDetailAsync("p1")).Should().NotBeNull();
        api.DetailPathModeForTests.Should().Be(2);
        (await api.ProductsDetailAsync("p2")).Should().NotBeNull();
        server.LogEntries.Count(e => e.RequestMessage.Path == "/api/main/products/p2/").Should().Be(0, "старый адрес не отвечает — сразу products/list/{id}/");
    }

    [Theory]
    [InlineData(false, false, "1.18.15", false, "NurCRM-Kassa/1.18.15 (win)")]
    [InlineData(false, true, "1.18.15", false, "NurCRM-Kassa/1.18.15 (linux)")]
    [InlineData(true, false, "1.18.15", false, "NurCRM-Kassa/1.18.15 (android)")]
    [InlineData(false, false, "1.18.15", true, "NurCRM-Owner/1.18.15 (win)")]
    [InlineData(false, false, " 1.18 бета ", false, "NurCRM-Kassa/1.18 (win)")]
    public void UserAgent_VersionAndPlatformOnly(bool android, bool linux, string version, bool owner, string expected) =>
        NurMarketApiClient.BuildUserAgent(android, linux, version, owner).Should().Be(expected);

    [Fact]
    public async Task UserAgent_SentWithEveryRequest()
    {
        var (server, api) = await StartAsync();
        using var _ = server;
        Product(server, "/api/main/products/p1/", 200, "{\"id\":\"p1\"}");
        await api.ProductsDetailAsync("p1");
        var ua = server.LogEntries.Single(e => e.RequestMessage.Path == "/api/main/products/p1/").RequestMessage.Headers!["User-Agent"].Single();
        ua.Should().StartWith("NurCRM-");
        ua.Should().MatchRegex(@"^NurCRM-(Kassa|Owner)/[0-9A-Za-z.+\-]+ \((win|linux|android)\)$");
    }
}

/// <summary>2026-12-23 (№19): «карточку без кодов уже читали» переживает перезапуск (диск, по компании) — товары без кодов не перечитываются после каждого запуска.</summary>
[Collection("CatalogMemoryIndexTests")]
public sealed class ServerLoad19CodeBackfillTests : IDisposable
{
    public ServerLoad19CodeBackfillTests() => ProductCodeBackfill.ResetForTests();

    public void Dispose()
    {
        ProductCodeBackfill.ResetForTests();
        try { File.Delete(ProductCodeBackfill.DiskPath); } catch (Exception) { /* временная папка */ }
    }

    [Fact]
    public void TriedMark_SurvivesRestart()
    {
        var id = Guid.NewGuid().ToString();
        ProductCodeBackfill.TriedOnDisk(id).Should().BeFalse();
        ProductCodeBackfill.RememberOnDiskForTests(id, JsonDocument.Parse("{\"id\":\"" + id + "\",\"updated_at\":\"2026-12-23T10:00:00Z\"}").RootElement.Clone());
        ProductCodeBackfill.SaveDisk();

        ProductCodeBackfill.ResetForTests(); // «перезапуск»: память пуста, читаем с диска
        ProductCodeBackfill.TriedOnDisk(id).Should().BeTrue("после перезапуска карточку без кодов не читаем снова");
        File.ReadAllText(ProductCodeBackfill.DiskPath).Should().Contain("2026-12-23T10:00:00Z", "updated_at карточки хранится рядом");
    }
}
