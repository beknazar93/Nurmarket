using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace NurMarketKassa.Tests.ServerStrict;

/// <summary>2026-12-05 (строгий режим сервера), пункты 5 и 6 на настоящей очереди фоновых приходов: 409 receipt_duplicate — не «исход неизвестен», само не повторяется,
/// после «да» уходит с allow_duplicate и новым ключом; отказ по карточке товара ждёт решения и повторяется с флагом. Сервер — WireMock.</summary>
[Collection("BackgroundReceivingQueue")]
public sealed class StrictModeReceivingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-strict-recv-" + Guid.NewGuid().ToString("N"));
    private readonly TimeSpan[] _oldDelays = BackgroundReceivingQueue.RetryDelays;
    private readonly TimeSpan _oldPoll = BackgroundReceivingQueue.ServerPoll;
    private readonly ICatalogApiService _oldCatalog = PosApp.CatalogApi;
    private readonly List<BackgroundReceivingQueue> _queues = new();

    public StrictModeReceivingTests()
    {
        Directory.CreateDirectory(_dir);
        BackgroundReceivingQueue.DataDirOverride = _dir;
        BackgroundReceivingQueue.CompanyIdOverride = "co-strict";
        BackgroundReceivingQueue.RetryDelays = [TimeSpan.FromMilliseconds(100)];
        BackgroundReceivingQueue.ServerPoll = TimeSpan.FromMilliseconds(200);
        ServerOutageMonitor.ResetForTests();
    }

    public void Dispose()
    {
        foreach (var q in _queues)
            q.Shutdown();
        ServerOutageMonitor.ResetForTests();
        BackgroundReceivingQueue.DataDirOverride = null;
        BackgroundReceivingQueue.CompanyIdOverride = null;
        BackgroundReceivingQueue.RetryDelays = _oldDelays;
        BackgroundReceivingQueue.ServerPoll = _oldPoll;
        PosApp.CatalogApi = _oldCatalog;
        try { Directory.Delete(_dir, true); } catch { }
    }

    private async Task<(BackgroundReceivingQueue Queue, NurMarketApiClient Api)> StartAsync(FakeNurCrmServer server)
    {
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url });
        await api.LoginAsync("cashier@test.kg", "12345678");
        PosApp.CatalogApi = new CatalogApiService(api);
        var q = new BackgroundReceivingQueue();
        _queues.Add(q);
        q.Resume(api);
        return (q, api);
    }

    /// <summary>Ответы одного адреса по очереди (последний повторяется); тела запросов запоминаются.</summary>
    private static List<JsonObject> Sequence(FakeNurCrmServer server, string method, string path, params (int Status, string Body)[] answers)
    {
        var bodies = new List<JsonObject>();
        server.Server.Given(Request.Create().WithPath(path).UsingMethod(method)).RespondWith(Response.Create().WithCallback(request =>
        {
            int index;
            lock (bodies)
            {
                bodies.Add((JsonObject)JsonNode.Parse(request.Body!)!);
                index = Math.Min(bodies.Count, answers.Length) - 1;
            }
            var message = new WireMock.ResponseMessage
            {
                StatusCode = answers[index].Status,
                BodyData = new WireMock.Util.BodyData { DetectedBodyType = WireMock.Types.BodyType.String, BodyAsString = answers[index].Body },
            };
            message.AddHeader("Content-Type", "application/json");
            return message;
        }));
        return bodies;
    }

    private static ReceivingLineVm Existing(string id)
    {
        var l = new ReceivingLineVm { OriginalSalePrice = 15, OriginalPurchasePrice = 10, ProductName = "Товар " + id };
        l.ProductId = id;
        l.Source = ReceivingSource.Warehouse;
        l.Quantity = 2;
        l.PurchasePrice = 10;
        l.SalePrice = 15;
        return l;
    }

    private static ReceivingJobRequest Req(params ReceivingLineVm[] lines) =>
        new(ReceivingJobSource.Warehouse, lines, new PurchaseReceivingService.Supplier("s1", "Поставщик", null, null), PaidNow: true, "тест");

    private static async Task<bool> WaitAsync(Func<bool> cond, int ms = 20000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
        {
            if (cond())
                return true;
            await Task.Delay(50);
        }
        return cond();
    }

    private static void StubSupplierAndProduct(FakeNurCrmServer server)
    {
        server.Server.ResetMappings();
        server.StubLogin();
        server.StubProfile();
        server.Json("GET", "/api/main/suppliers/receipts/", 200, "{\"count\":0,\"results\":[]}");
        server.Json("GET", "/api/main/products/pa/", 200, "{\"id\":\"pa\",\"quantity\":10,\"price\":\"15.00\",\"purchase_price\":\"10.00\"}");
        server.Json("PATCH", "/api/main/products/pa/", 200, "{\"id\":\"pa\"}");
    }

    private const string Duplicate = "{\"code\":\"receipt_duplicate\",\"detail\":\"Такой документ уже есть\",\"receipt_id\":\"r-old\",\"number\":\"45\",\"document_number\":\"INV-7\",\"document_date\":\"2026-12-01\",\"confirm\":\"allow_duplicate\"}";

    [Fact]
    public async Task Item5_DuplicateInvoice_WaitsForCashier_ThenGoesWithAllowAndNewKey()
    {
        using var server = new FakeNurCrmServer();
        StubSupplierAndProduct(server);
        var posts = Sequence(server, "POST", "/api/main/suppliers/s1/receipt/", (409, Duplicate), (200, "{\"id\":\"r-new\"}"));
        var (q, _) = await StartAsync(server);

        var id = q.Enqueue(Req(Existing("pa")));
        (await WaitAsync(() => q.Get(id)?.IsFinal ?? false)).Should().BeTrue("409 receipt_duplicate — отказ по существу, а не «исход неизвестен»");
        await Task.Delay(600);

        posts.Should().ContainSingle("без «да» кассира повтора нет");
        var job = q.Get(id)!;
        job.NeedsDuplicateDecision.Should().BeTrue();
        job.LastError.Should().Contain("INV-7").And.Contain("01.12.2026");
        posts[0].ContainsKey("allow_duplicate").Should().BeFalse();

        q.ConfirmDuplicate(id).Should().BeTrue();
        (await WaitAsync(() => q.Get(id)!.Status == ReceivingJobStatus.Done)).Should().BeTrue(q.Get(id)!.LastError);

        posts.Should().HaveCount(2);
        posts[1]["allow_duplicate"]!.GetValue<bool>().Should().BeTrue();
        posts[1]["idempotency_key"]!.ToString().Should().NotBe(posts[0]["idempotency_key"]!.ToString(), "после отказа по существу — новый ключ");
    }

    [Fact]
    public void Item5_DuplicateRefusalIsNotUnknownOutcome()
    {
        var refusal = new ApiException("x", 409, System.Text.Json.JsonDocument.Parse(Duplicate).RootElement.Clone());
        PendingIdempotencyKey.IsOutcomeUnknown(refusal).Should().BeFalse();
        var info = ReceiptDuplicate.Parse(refusal);
        info.ReceiptId.Should().Be("r-old");
        ReceiptDuplicate.Question(info).Should().Contain("INV-7");
    }

    [Fact]
    public async Task Item6_NewProductRefusal_WaitsForDecision_ThenSendsTheFlag()
    {
        using var server = new FakeNurCrmServer();
        StubSupplierAndProduct(server);
        var creates = Sequence(server, "POST", "/api/main/products/create-manual/",
            (400, "{\"code\":\"barcode_checksum\",\"detail\":\"Неверная контрольная цифра\"}"), (201, "{\"id\":\"pnew\",\"name\":\"Новинка\"}"));
        server.Json("GET", "/api/main/products/pnew/", 200, "{\"id\":\"pnew\",\"quantity\":0,\"price\":\"15.00\",\"purchase_price\":\"10.00\"}");
        server.Json("PATCH", "/api/main/products/pnew/", 200, "{\"id\":\"pnew\"}");
        var receipts = Sequence(server, "POST", "/api/main/suppliers/s1/receipt/", (200, "{\"id\":\"r-1\"}"));
        var (q, _) = await StartAsync(server);
        var line = new ReceivingLineVm { ProductName = "Новинка", Barcode = "4600000000001", Source = ReceivingSource.Unknown, Quantity = 2, PurchasePrice = 10, SalePrice = 15 };

        var id = q.Enqueue(Req(line));
        (await WaitAsync(() => q.Get(id)?.IsFinal ?? false)).Should().BeTrue();

        var job = q.Get(id)!;
        job.NeedsAllowDecision.Should().BeTrue(job.LastError);
        job.Lines[0].RefusalCode.Should().Be(ProductRefusals.BarcodeChecksum);
        creates.Should().ContainSingle();
        creates[0].ContainsKey("allow_invalid_barcode").Should().BeFalse();
        receipts.Should().BeEmpty();

        q.AllowRefusedLines(id).Should().BeTrue();
        (await WaitAsync(() => q.Get(id)!.Status == ReceivingJobStatus.Done)).Should().BeTrue(q.Get(id)!.LastError);

        creates.Should().HaveCount(2);
        creates[1]["allow_invalid_barcode"]!.GetValue<bool>().Should().BeTrue();
        creates[1].ContainsKey("allow_below_cost").Should().BeFalse("разрешено только то, о чём спросили");
        receipts.Should().ContainSingle();
    }

    [Theory]
    [InlineData("barcode_checksum", "allow_invalid_barcode")]
    [InlineData("price_zero", "allow_zero_price")]
    [InlineData("price_below_cost", "allow_below_cost")]
    public async Task Item6_CardSaveRefusal_HidesServerNumbers_AndRetryCarriesTheFlag(string code, string flag)
    {
        using var server = new FakeNurCrmServer();
        var patches = Sequence(server, "PATCH", "/api/main/products/pa/",
            (400, "{\"code\":\"" + code + "\",\"detail\":\"Закупочная 55.55 выше цены\"}"), (200, "{\"id\":\"pa\"}"));
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url });
        await api.LoginAsync("cashier@test.kg", "12345678");
        var catalog = new CatalogApiService(api);
        var request = new ProductEditRequest { Name = "Товар", Price = 40, PurchasePrice = 55.55 };

        var refused = (await FluentActions.Awaiting(() => catalog.UpdateProductAsync("pa", request)).Should().ThrowAsync<ProductRefusalException>()).Which;

        refused.Code.Should().Be(code);
        refused.Message.Should().NotContain("55", "без права видеть закупку её сумму не раскрываем");
        refused.StatusCode.Should().Be(400);
        patches[0].ContainsKey(flag).Should().BeFalse();

        request.AllowInvalidBarcode = code == "barcode_checksum";
        request.AllowZeroPrice = code == "price_zero";
        request.AllowBelowCost = code == "price_below_cost";
        await catalog.UpdateProductAsync("pa", request);

        patches[1][flag]!.GetValue<bool>().Should().BeTrue();
        new[] { "allow_invalid_barcode", "allow_zero_price", "allow_below_cost" }.Count(patches[1].ContainsKey).Should().Be(1);
    }
}
