using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Basket;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-25 (ответ бэкенда #0027a/#0028a): удалённые из чека позиции уходят в серверный журнал (deleted_items). Ошибка в списке отменила бы весь чек — строки проверяются до отправки;
/// 400 по списку — повтор того же чека ТЕМ ЖЕ ключом без списка + отдельный POST; досылка из очереди шлёт тот же список; удаление всего без чека — один POST без повтора.</summary>
[Collection("ServerFeatures")]
public sealed class CartDeletionsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-delitems-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;
    private readonly bool _oldSellWithoutStock = UserPreferences.Instance.SellWithoutStock;
    private readonly string _oldRemovals = CartRemovalLogStore.FilePath;
    private readonly TimeSpan _oldTimeout = CartDeletions.StandaloneTimeout;
    private readonly List<string> _entries = new();

    public CartDeletionsTests()
    {
        Directory.CreateDirectory(_dir);
        UserPreferences.Instance.Language = AppLanguage.Russian;
        UserPreferences.Instance.SellWithoutStock = false;
        ServerCapabilities.DirOverride = _dir;
        ServerCapabilities.SetFeaturesForTests();
        ServerCapabilities.Reset();
        DeviceIdentity.DirOverride = _dir;
        DeviceIdentity.ResetForTests();
        CartRemovalLogStore.FilePath = Path.Combine(_dir, "removals.jsonl");
    }

    public void Dispose()
    {
        CartDeletions.ApiForTests = null;
        CartDeletions.StandaloneTimeout = _oldTimeout;
        CartRemovalLogStore.FlushAsync().Wait(TimeSpan.FromSeconds(2));
        CartRemovalLogStore.FilePath = _oldRemovals;
        UserPreferences.Instance.Language = _oldLanguage;
        UserPreferences.Instance.SellWithoutStock = _oldSellWithoutStock;
        ServerCapabilities.DirOverride = null;
        ServerCapabilities.SetFeaturesForTests();
        DeviceIdentity.DirOverride = null;
        DeviceIdentity.ResetForTests();
        PosApp.ActiveShiftId = null;
        foreach (var id in _entries)
            OfflinePendingSalesStore.RemoveSynced(id);
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static readonly string Product = Guid.NewGuid().ToString();

    private static JsonObject Raw(object? qty, string? product = null, string? name = "Хлеб", object? price = null, string? reason = "Ошибка", string? approvedBy = null) => new()
    {
        ["product"] = product,
        ["name"] = name,
        ["qty"] = Node(qty),
        ["price"] = Node(price),
        ["reason"] = reason,
        ["approved_by"] = approvedBy,
    };

    private static JsonNode? Node(object? v) => v switch
    {
        null => null,
        string text => JsonValue.Create(text),
        _ => JsonValue.Create(Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture)),
    };

    private static string Cart(JsonArray? deleted = null)
    {
        var root = new JsonObject
        {
            ["items"] = new JsonArray(new JsonObject { ["product_id"] = Product, ["product_name"] = "Сахар", ["quantity"] = 3, ["unit_price"] = 10.0 }),
        };
        if (deleted is not null)
            root[CartDeletions.SnapshotField] = deleted;
        return root.ToJsonString();
    }

    private static JsonArray OneDeleted() => new(Raw(1.5, Product, "Молоко", 80, "Покупатель передумал"));

    private static ApiException DeletedItemsRefusal() => new("Ошибка проверки", 400, JsonDocument.Parse(
        """{"code":"validation_error","fields":{"deleted_items[0].qty":["Убедитесь, что это значение больше 0."]}}""").RootElement.Clone());

    // ───────────── проверка строк ─────────────

    [Fact]
    public void SanitizeLine_DropsZeroQty_RoundsTo3_BadUuidBecomesNullWithName_ReasonCut255()
    {
        CartDeletions.SanitizeLine(Raw(0.0004, Product), out var why).Should().BeNull("0,0004 округлится до 0 — сервер отказал бы всему чеку");
        why.Should().Contain("не больше нуля");
        CartDeletions.SanitizeLine(Raw(-1, Product), out _).Should().BeNull();
        CartDeletions.SanitizeLine(Raw("abc", Product), out _).Should().BeNull();

        var rounded = CartDeletions.SanitizeLine(Raw(1.23456, Product, price: 50.005), out _)!;
        rounded["qty"]!.GetValue<decimal>().Should().Be(1.235m);
        rounded["price"]!.GetValue<decimal>().Should().Be(50.01m);
        rounded["product"]!.GetValue<string>().Should().Be(Product);

        var badUuid = CartDeletions.SanitizeLine(Raw(2, "p1", "Хлеб"), out _)!;
        badUuid["product"].Should().BeNull("не uuid — null, иначе 400 на весь чек");
        badUuid["name"]!.GetValue<string>().Should().Be("Хлеб");
        CartDeletions.SanitizeLine(Raw(2, "p1", name: "  "), out var noName).Should().BeNull("ни товара, ни названия");
        noName.Should().Contain("названия");

        var longReason = CartDeletions.SanitizeLine(Raw(1, Product, reason: new string('я', 300)), out _)!;
        longReason["reason"]!.GetValue<string>().Should().HaveLength(255);
        CartDeletions.SanitizeLine(Raw(1, Product, reason: null), out _)!["reason"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace("пустой причину не шлём — подпись по умолчанию");

        CartDeletions.SanitizeLine(Raw(1, Product, approvedBy: "Айбек"), out _)!["approved_by"].Should().BeNull("approved_by — только id сотрудника");
        var senior = Guid.NewGuid().ToString();
        CartDeletions.SanitizeLine(Raw(1, Product, approvedBy: senior), out _)!["approved_by"]!.GetValue<string>().Should().Be(senior);
        CartDeletions.SanitizeLine(Raw(1, Product, price: -5), out _)!["price"].Should().BeNull("цена — число ≥ 0 или null");
        CartDeletions.SanitizeLine(Raw(1, Product, price: "x"), out _)!["price"].Should().BeNull();
    }

    [Fact]
    public void Sanitize_KeepsAtMost500Lines_AndSkipsBadOnes()
    {
        var lines = Enumerable.Range(0, 501).Select(i => (JsonNode?)Raw(1, Product, "Товар " + i)).Append(Raw(0, Product)).ToList();
        var result = CartDeletions.Sanitize(lines, "тест");
        result.Should().HaveCount(500);
        result.Select(n => n!["name"]!.GetValue<string>()).Should().NotContain("Товар 500");
    }

    [Fact]
    public void IsBodyError_OnlyForDeletedItemsFields()
    {
        CartDeletions.IsBodyError(DeletedItemsRefusal()).Should().BeTrue();
        CartDeletions.IsBodyError(new ApiException("x", 400, JsonDocument.Parse("""{"code":"validation_error","fields":{"deleted_items":["Не более 500"]}}""").RootElement.Clone())).Should().BeTrue();
        CartDeletions.IsBodyError(new ApiException("x", 400, JsonDocument.Parse("""{"code":"validation_error","fields":{"payment.received":["12"]}}""").RootElement.Clone())).Should().BeFalse();
        CartDeletions.IsBodyError(new ApiException("x", 400, JsonDocument.Parse("""{"code":"insufficient_stock"}""").RootElement.Clone())).Should().BeFalse();
        CartDeletions.IsBodyError(new ApiException("x", 409, JsonDocument.Parse("""{"fields":{"deleted_items[0]":["x"]}}""").RootElement.Clone())).Should().BeFalse();
    }

    // ───────────── тело чека ─────────────

    [Fact]
    public void Body_CarriesCheckedDeletedItems_OnlyWhenAsked_AndKeyFingerprintIgnoresThem()
    {
        var deleted = new JsonArray(Raw(1.5, Product, "Молоко", 80, "Ошибка"), Raw(0.0001, Product), Raw(2, "не-uuid", "Хлеб", 30));
        var cart = Cart(deleted);
        var shift = Guid.NewGuid().ToString();

        var withList = QuickCheckoutBody.TryBuild(cart, "cash", "30", null, null, shift, null, false, null, false, out _, includeDeletedItems: true)!;
        var items = withList[CartDeletions.BodyField]!.AsArray();
        items.Should().HaveCount(2, "строка с количеством 0 отброшена до отправки");
        items[0]!["product"]!.GetValue<string>().Should().Be(Product);
        items[0]!["qty"]!.GetValue<decimal>().Should().Be(1.5m);
        items[0]!["price"]!.GetValue<decimal>().Should().Be(80m);
        items[1]!["product"].Should().BeNull();
        items[1]!["name"]!.GetValue<string>().Should().Be("Хлеб");
        QuickCheckoutBody.ComputeTotal(withList).Should().Be(30, "список удалений деньги чека не меняет");

        var plain = QuickCheckoutBody.TryBuild(cart, "cash", "30", null, null, shift, null, false, null, false, out _)!;
        plain.ContainsKey(CartDeletions.BodyField).Should().BeFalse("quote и проверки остатка — без списка");
        QuickCheckoutBody.Fingerprint(withList).Should().Be(QuickCheckoutBody.Fingerprint(plain), "ключ повтора от списка удалений не зависит");
        QuickCheckoutBody.TryBuild(Cart(), "cash", "30", null, null, shift, null, false, null, false, out _, includeDeletedItems: true)!
            .ContainsKey(CartDeletions.BodyField).Should().BeFalse("удалений не было — тело как раньше");
    }

    [Fact]
    public void OfflineReplayBody_SendsTheSameList()
    {
        var entry = new OfflineSaleEntry { CartJson = Cart(OneDeleted()), PaymentMethod = "cash", CashReceived = "30", CreatedAt = DateTimeOffset.Now.AddMinutes(-5) };
        var body = SyncService.BuildQuickReplayBody(entry)!;
        body[CartDeletions.BodyField]!.AsArray().Should().ContainSingle().Which!["name"]!.GetValue<string>().Should().Be("Молоко");
    }

    // ───────────── оплата: 400 по списку ─────────────

    public interface ITestSalesApi : ISalesApiService, IPosQuickCheckoutApi, IPosCartDeletionsApi { }

    public class ApiProxy : DispatchProxy
    {
        public readonly List<JsonObject> Bodies = new();
        public readonly List<string?> Keys = new();
        public readonly List<JsonObject> Deletions = new();
        public Func<int, Exception>? Refuse;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "PosQuickCheckoutAsync" && args is { Length: >= 2 })
            {
                Bodies.Add((JsonObject)JsonNode.Parse(((JsonObject)args[0]!).ToJsonString())!);
                Keys.Add(args[1] as string);
                return Task.FromException<JsonElement>(Refuse!(Bodies.Count));
            }
            if (targetMethod?.Name == "PostCartItemDeletionsAsync")
            {
                Deletions.Add((JsonObject)JsonNode.Parse(((JsonObject)args![0]!).ToJsonString())!);
                return Task.CompletedTask;
            }
            throw new NotSupportedException(targetMethod?.Name);
        }
    }

    public class CartProxy : DispatchProxy
    {
        public string Json = "{}";

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "get_HasCart": return true;
                case "get_LineCount": return 1;
                case "GetRawText": return Json;
                case "get_Root": return JsonDocument.Parse(Json).RootElement.Clone();
                case "SetCart": Json = ((JsonElement)args![0]!).GetRawText(); return null;
                default:
                    return targetMethod is { ReturnType.IsValueType: true } && targetMethod.ReturnType != typeof(void) ? Activator.CreateInstance(targetMethod.ReturnType) : null;
            }
        }
    }

    private static async Task<PosCheckoutResult?> PayAsync(PosCheckoutService svc, PosCheckoutRequest request)
    {
        var m = typeof(PosCheckoutService).GetMethod("TryQuickCheckoutAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var task = (Task)m.Invoke(svc, new object[] { request, CancellationToken.None, CancellationToken.None, TimeSpan.FromSeconds(30) })!;
        await task;
        return (PosCheckoutResult?)task.GetType().GetProperty("Result")!.GetValue(task);
    }

    [Fact]
    public async Task Pay_400OnDeletedItems_RetriesSameKeyWithoutList_AndSendsDeletionsSeparately()
    {
        PosApp.ActiveShiftId = Guid.NewGuid().ToString();
        var cart = DispatchProxy.Create<ICartService, CartProxy>();
        var cartProxy = (CartProxy)(object)cart;
        cartProxy.Json = Cart(OneDeleted());
        var api = DispatchProxy.Create<ITestSalesApi, ApiProxy>();
        var proxy = (ApiProxy)(object)api;
        // 1-я отправка — 400 по deleted_items, повтор без списка — однозначный отказ по остатку (он верен только для «первой» отправки ключа: попытка после 400 не тратится)
        proxy.Refuse = n => n == 1 ? DeletedItemsRefusal()
            : new ApiException("Недостаточно остатка", 400, JsonDocument.Parse("""{"code":"insufficient_stock","errors":[{"code":"insufficient_stock","product_name":"Сахар","available":"1","requested":"3"}]}""").RootElement.Clone());
        var svc = new PosCheckoutService(cart, api, null!, null!, null!, null!, null!);

        var result = await PayAsync(svc, new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30 });

        proxy.Bodies.Should().HaveCount(2);
        proxy.Bodies[0].ContainsKey(CartDeletions.BodyField).Should().BeTrue();
        proxy.Bodies[1].ContainsKey(CartDeletions.BodyField).Should().BeFalse("повтор — без списка");
        proxy.Keys[1].Should().Be(proxy.Keys[0], "тот же Idempotency-Key: 400 ключ не занял, дубля не будет");
        result!.InsufficientStock.Should().BeTrue("повтор считается первой отправкой ключа — отказ по остатку однозначный");
        proxy.Deletions.Should().ContainSingle("удаления ушли отдельно, один раз");
        proxy.Deletions[0]["items"]!.AsArray().Single()!["name"]!.GetValue<string>().Should().Be("Молоко");
        proxy.Deletions[0]["shift"]!.GetValue<string>().Should().Be(PosApp.ActiveShiftId);
        cartProxy.Json.Should().NotContain(CartDeletions.SnapshotField, "из чека список убран — очередь и повтор его не пошлют второй раз");
    }

    // ───────────── досылка из очереди (WireMock) ─────────────

    private static async Task<(WireMockServer Server, SalesApiService Sales)> StartAsync()
    {
        var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/api/users/auth/login/").UsingMethod("POST"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"access\":\"a\",\"refresh\":\"r\",\"user\":{\"id\":\"u\"}}"));
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url! });
        await api.LoginAsync("a@b.kg", "12345678");
        return (server, new SalesApiService(api));
    }

    private static JsonObject? BodyOf(WireMock.Logging.ILogEntry e) => JsonNode.Parse(e.RequestMessage.Body!) as JsonObject;

    [Fact]
    public async Task Replay_400OnDeletedItems_SameKeyWithoutList_DeletionsOnce_AndQueueSnapshotCleaned()
    {
        var (server, sales) = await StartAsync();
        using var _ = server;
        server.Given(Request.Create().WithPath("/api/main/pos/checkout/").UsingMethod("POST").WithBody("*deleted_items*")).AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(400).WithHeader("Content-Type", "application/json")
                .WithBody("{\"code\":\"validation_error\",\"fields\":{\"deleted_items[0].approved_by\":[\"Неверный uuid\"]}}"));
        server.Given(Request.Create().WithPath("/api/main/pos/checkout/").UsingMethod("POST")).AtPriority(5)
            .RespondWith(Response.Create().WithStatusCode(201).WithHeader("Content-Type", "application/json").WithBody("{\"id\":\"sale-del-1\"}"));
        server.Given(Request.Create().WithPath("/api/main/pos/cart-item-deletions/").UsingMethod("POST"))
            .RespondWith(Response.Create().WithStatusCode(201).WithHeader("Content-Type", "application/json").WithBody("{\"created\":1}"));

        var id = Guid.NewGuid().ToString("N");
        OfflinePendingSalesStore.Append(new OfflineSaleEntry
        {
            Id = id, PaymentMethod = "cash", CashReceived = "30", CartJson = Cart(OneDeleted()), ShiftId = Guid.NewGuid().ToString(), CreatedAt = DateTimeOffset.Now.AddMinutes(-3),
        });
        _entries.Add(id);
        var sync = new SyncService(sales, null!, null!, null!, null!, null!);
        var entry = OfflinePendingSalesStore.TryGetById(id)!;
        var call = typeof(SyncService).GetMethod("TryQuickReplayAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        await (Task)call.Invoke(sync, new object[] { entry, CancellationToken.None })!;
        for (var i = 0; i < 100 && !server.LogEntries.Any(e => e.RequestMessage.Path == "/api/main/pos/cart-item-deletions/"); i++)
            await Task.Delay(20);
        sync.Dispose();

        var checkouts = server.LogEntries.Where(e => e.RequestMessage.Path == "/api/main/pos/checkout/").ToList();
        checkouts.Should().HaveCount(2);
        BodyOf(checkouts[0])!.ContainsKey(CartDeletions.BodyField).Should().BeTrue("досылка шлёт тот же список, что лежит в чеке очереди");
        BodyOf(checkouts[1])!.ContainsKey(CartDeletions.BodyField).Should().BeFalse();
        checkouts[1].RequestMessage.Headers!["Idempotency-Key"].Single().Should().Be(checkouts[0].RequestMessage.Headers!["Idempotency-Key"].Single()).And.Be(id);
        var deletions = server.LogEntries.Where(e => e.RequestMessage.Path == "/api/main/pos/cart-item-deletions/").ToList();
        deletions.Should().ContainSingle();
        BodyOf(deletions[0])!["items"]!.AsArray().Single()!["name"]!.GetValue<string>().Should().Be("Молоко");
        var left = OfflinePendingSalesStore.TryGetById(id);
        if (left is not null)
            left.CartJson.Should().NotContain(CartDeletions.SnapshotField, "в чеке очереди списка больше нет — следующая досылка его не пошлёт");
    }

    // ───────────── удаление всего без чека ─────────────

    [Fact]
    public async Task Standalone_Timeout_IsNotRetried()
    {
        var (server, sales) = await StartAsync();
        using var _ = server;
        server.Given(Request.Create().WithPath("/api/main/pos/cart-item-deletions/").UsingMethod("POST"))
            .RespondWith(Response.Create().WithStatusCode(201).WithDelay(TimeSpan.FromSeconds(3)).WithBody("{}"));
        CartDeletions.StandaloneTimeout = TimeSpan.FromMilliseconds(300);

        var ok = await CartDeletions.SendStandaloneAsync(sales, CartDeletions.Sanitize(OneDeleted().ToList(), "тест"), Guid.NewGuid().ToString(), "тест");

        ok.Should().BeFalse();
        await Task.Delay(3500); // WireMock пишет запрос в журнал после своего ответа (задержка 3 с)
        server.LogEntries.Count(e => e.RequestMessage.Path == "/api/main/pos/cart-item-deletions/").Should().Be(1, "у адреса нет защиты от повтора — после таймаута не повторяем");
    }

    // 2026-12-26 (аудит кассы, п.2): запрос точно не ушёл (отказ соединения) — пачка в очереди на диске, досылка проходом синхронизации; второй раз не уходит.
    [Fact]
    public async Task Standalone_NotSent_IsQueuedAndFlushedOnce()
    {
        var context = "тест-очередь-" + Guid.NewGuid().ToString("N");
        var refused = new ThrowingDeletions(new System.Net.Http.HttpRequestException(System.Net.Http.HttpRequestError.ConnectionError, "отказ соединения"));
        var ok = await CartDeletions.SendStandaloneAsync(refused, CartDeletions.Sanitize(OneDeleted().ToList(), "тест"), Guid.NewGuid().ToString(), context);

        ok.Should().BeFalse();
        CartDeletions.PendingStandalone.LoadAll().Where(e => e.Context == context).Should().ContainSingle("запрос не ушёл — пачка ждёт досылки");

        var recorder = new DeletionsRecorder();
        await CartDeletions.FlushPendingAsync(recorder, CancellationToken.None);
        recorder.Bodies.Where(b => b["items"]!.AsArray().Any(i => i!["name"]!.GetValue<string>() == "Молоко")).Should().NotBeEmpty();
        CartDeletions.PendingStandalone.LoadAll().Where(e => e.Context == context).Should().BeEmpty("досланная пачка убрана");

        var again = new DeletionsRecorder();
        await CartDeletions.FlushPendingAsync(again, CancellationToken.None);
        again.Bodies.Should().BeEmpty("повторно не уходит");
    }

    [Fact]
    public async Task Standalone_UnknownOutcome_IsNotQueued()
    {
        var context = "тест-неясно-" + Guid.NewGuid().ToString("N");
        var broken = new ThrowingDeletions(new TaskCanceledException("таймаут"));
        (await CartDeletions.SendStandaloneAsync(broken, CartDeletions.Sanitize(OneDeleted().ToList(), "тест"), null, context)).Should().BeFalse();
        CartDeletions.PendingStandalone.LoadAll().Where(e => e.Context == context).Should().BeEmpty("исход неясен — запрос мог дойти, повтор задвоил бы журнал");
    }

    private sealed class ThrowingDeletions(Exception error) : IPosCartDeletionsApi
    {
        public Task PostCartItemDeletionsAsync(JsonObject body, TimeSpan timeout, CancellationToken ct = default) => Task.FromException(error);
    }

    private sealed class DeletionsRecorder : IPosCartDeletionsApi
    {
        public readonly List<JsonObject> Bodies = new();

        public Task PostCartItemDeletionsAsync(JsonObject body, TimeSpan timeout, CancellationToken ct = default)
        {
            lock (Bodies)
                Bodies.Add((JsonObject)JsonNode.Parse(body.ToJsonString())!);
            return Task.CompletedTask;
        }
    }

    private static async Task RemoveAsync(BasketVmHarness h, string title)
    {
        var line = h.Vm.Lines.Single(l => l.Title == title);
        h.Vm.RemoveLineCommand.Execute(line);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!h.Vm.RemoveLineCommand.CanExecute(line) && DateTime.UtcNow < until)
            await Task.Delay(20);
    }

    [Fact]
    public async Task Basket_RemovedLine_StaysInReceipt_AndRemovingTheLastOne_SendsEverythingOnce()
    {
        var recorder = new DeletionsRecorder();
        CartDeletions.ApiForTests = recorder;
        using var h = new BasketVmHarness();
        h.AddProduct("p1", "Хлеб", 50, 2);
        h.AddProduct("p2", "Молоко", 120);

        await RemoveAsync(h, "Хлеб");

        h.Cart.Items.Should().ContainSingle();
        recorder.Bodies.Should().BeEmpty("чек ещё будет оплачен — удаление уйдёт вместе с ним");
        var kept = CartDeletions.FromSnapshot(h.Cart.Root, "тест");
        kept.Should().ContainSingle();
        kept[0]!["name"]!.GetValue<string>().Should().Be("Хлеб");
        kept[0]!["qty"]!.GetValue<decimal>().Should().Be(2m);
        kept[0]!["price"]!.GetValue<decimal>().Should().Be(50m, "цена — из строки чека");
        kept[0]!["product"].Should().BeNull("id товара «p1» не uuid — уходит название");

        await RemoveAsync(h, "Молоко");

        h.Cart.Items.Should().BeEmpty();
        recorder.Bodies.Should().ContainSingle("чека не будет — всё накопленное одним POST");
        recorder.Bodies[0]["items"]!.AsArray().Select(n => n!["name"]!.GetValue<string>()).Should().Equal("Хлеб", "Молоко");
        CartDeletions.FromSnapshot(h.Cart.Root, "тест").Should().BeEmpty("в чеке больше не лежит — второй раз не уйдёт");
    }

    // 2026-12-26 (аудит кассы, п.1): «−» у строки — разница в снимке чека (deleted_items), как «Только 1 шт»; раньше уменьшение мимо журналов.
    [Fact]
    public void Basket_DecreaseQuantity_KeepsDifferenceInReceipt()
    {
        var recorder = new DeletionsRecorder();
        CartDeletions.ApiForTests = recorder;
        using var h = new BasketVmHarness();
        h.AddProduct("p1", "Хлеб", 50, 3);
        var line = h.Vm.Lines.Single(l => l.Title == "Хлеб");

        h.Vm.DecreaseQuantityCommand.Execute(line);

        h.Cart.Items.Single().Quantity.Should().Be(2);
        var kept = CartDeletions.FromSnapshot(h.Cart.Root, "тест");
        kept.Should().ContainSingle("уменьшение на одну — в серверный журнал вместе с чеком");
        kept[0]!["name"]!.GetValue<string>().Should().Be("Хлеб");
        kept[0]!["qty"]!.GetValue<decimal>().Should().Be(1m, "убрана одна штука, а не вся строка");
        recorder.Bodies.Should().BeEmpty("чек ещё будет оплачен");
    }

    [Fact]
    public async Task Basket_Clear_WithUndo_SendsOnlyAfterTheWindow_AndNothingWhenRestored()
    {
        var before = NurMarketKassa.ViewModels.Main.BasketPanelViewModel.ClearUndoWindow;
        NurMarketKassa.ViewModels.Main.BasketPanelViewModel.ClearUndoWindow = TimeSpan.FromMilliseconds(200);
        var recorder = new DeletionsRecorder();
        CartDeletions.ApiForTests = recorder;
        try
        {
            using var h = new BasketVmHarness();
            h.Vm.ClearUndoUiReady = true;
            h.AddProduct("p1", "Хлеб", 50);

            h.Vm.ClearCartCommand.Execute(null);
            for (var i = 0; i < 100 && !h.Vm.IsClearUndoVisible; i++)
                await Task.Delay(20);
            h.Vm.IsClearUndoVisible.Should().BeTrue();
            h.Vm.UndoClearCommand.Execute(null);
            h.Cart.Items.Should().ContainSingle();
            await Task.Delay(400);
            recorder.Bodies.Should().BeEmpty("чек вернули — удаления не было");

            h.Vm.ClearCartCommand.Execute(null);
            for (var i = 0; i < 100 && recorder.Bodies.Count == 0; i++)
                await Task.Delay(20);
            recorder.Bodies.Should().ContainSingle("окно «Вернуть» закрылось — один POST");
            recorder.Bodies[0]["items"]!.AsArray().Single()!["name"]!.GetValue<string>().Should().Be("Хлеб");
        }
        finally
        {
            NurMarketKassa.ViewModels.Main.BasketPanelViewModel.ClearUndoWindow = before;
        }
    }
}
