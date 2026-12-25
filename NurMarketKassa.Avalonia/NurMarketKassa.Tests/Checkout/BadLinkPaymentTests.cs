using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using MediatR;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Basket;
using NurMarketKassa.Tests.Helpers;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.Tests.ServerAnswers2811;
using NurMarketKassa.ViewModels.Main;
using WireMock;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Util;
using Xunit.Abstractions;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-05 (перед выпуском 1.18.4; ТЗ «оплата на плохой связи» и «старые ошибки»): оплата на медленном и молчащем сервере — старый (поштучный) путь,
/// сверка по ключу, лишние запросы статуса, номер чека, объект прораба и «сверх лимита» в очереди, чек на 0, предоплата долга безналом (payment.prepayment_method).</summary>
[Collection("ServerFeatures")]
public sealed class BadLinkPaymentTests : IDisposable
{
    // 2026-12-25: с 1.18.15 «Продавать без остатка» по умолчанию выключена; эти тесты проверяют фоновую оплату при включённой настройке (как было по умолчанию) — ставим явно.
    private readonly bool _savedSellWithoutStock = UserPreferences.Instance.SellWithoutStock;
    private readonly ITestOutputHelper _out;
    private readonly FakeNurCrmServer _fake = new();
    private readonly string _shiftId = Guid.NewGuid().ToString();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly string _savedUnknownFile = PendingUnknownCheckoutStore.FilePath;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-badlink-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<string> _names = new();

    public BadLinkPaymentTests(ITestOutputHelper output)
    {
        UserPreferences.Instance.SellWithoutStock = true;
        _out = output;
        Directory.CreateDirectory(_dir);
        PendingUnknownCheckoutStore.FilePath = Path.Combine(_dir, "pending_unknown_checkout.json");
        PendingUnknownCheckoutStore.Clear();
        PosApp.ActiveShiftId = _shiftId;
        PosApp.AuthApi ??= Null<IAuthApiService>();
        ServerOutageMonitor.ResetForTests();
    }

    public void Dispose()
    {
        UserPreferences.Instance.SellWithoutStock = _savedSellWithoutStock;
        try
        {
            OfflineDatabase.RemoveIds(OfflinePendingSalesStore.LoadAll()
                .Where(e => _names.Any(n => e.CartJson.Contains(n, StringComparison.Ordinal))).Select(e => e.Id).ToList());
        }
        catch (Exception) { }
        PendingUnknownCheckoutStore.Clear();
        PendingUnknownCheckoutStore.FilePath = _savedUnknownFile;
        ServerOutageMonitor.ResetForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        _fake.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    // ───────────── обвязка ─────────────

    private string NewName(string prefix)
    {
        var name = prefix + "-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        return name;
    }

    private async Task<PosCheckoutService> ServiceAsync(ICartService cart, IAutonomousAuthService? autonomous = null)
    {
        var api = await LoggedInAsync(_fake);
        return new PosCheckoutService(cart, new SalesApiService(api), new ShiftApiService(api),
            Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), autonomous ?? Null<IAutonomousAuthService>());
    }

    private OfflineSaleEntry? Queued(string name) =>
        OfflinePendingSalesStore.LoadAll().SingleOrDefault(e => e.CartJson.Contains(name, StringComparison.Ordinal));

    private async Task ReplayAsync()
    {
        var api = await LoggedInAsync(_fake);
        var sync = new SyncService(new SalesApiService(api), DispatchProxy.Create<IAuthApiService, CheckoutIdempotencyTests.AuthOnlineStub>(), null!, null!, null!, null!);
        try
        {
            try { await sync.ProbeNowAsync(); await sync.TriggerSyncNowAsync(); }
            catch (Exception) { /* у подставных служб нет каталога и т. п. — важен итог по чеку */ }
        }
        finally
        {
            sync.Dispose();
        }
    }

    /// <summary>Чек старого пути: поштучная продажа из пачки (sale_package_id) быстрым способом не уходит. Настоящая корзина кассы — перенос на сервер меняет её.</summary>
    private static CartService LegacyCart(string name, int lines)
    {
        var items = new JsonArray();
        for (var i = 0; i < lines; i++)
            items.Add(new JsonObject
            {
                ["id"] = "local-" + i,
                ["product_id"] = Guid.NewGuid().ToString(),
                ["sale_package_id"] = Guid.NewGuid().ToString(),
                // 2026-12-11: штука из пачки теперь уходит быстрым путём (sale_package) — старый путь держит пачка вместе с размером/цветом.
                ["server_variant_id"] = Guid.NewGuid().ToString(),
                ["server_is_weight"] = false,
                ["product_name"] = name + " " + i,
                ["quantity"] = 1,
                ["unit_price"] = 1,
                ["line_total"] = 1,
            });
        var root = new JsonObject { ["is_staging"] = true, ["check_token"] = Guid.NewGuid().ToString("N"), ["items"] = items };
        var cart = new CartService();
        using var doc = JsonDocument.Parse(root.ToJsonString());
        cart.SetCart(doc.RootElement);
        return cart;
    }

    private string StubLegacy(int total, TimeSpan addItemDelay, int addItemStatus = 200)
    {
        var cartId = Guid.NewGuid().ToString();
        var cart = "{\"id\":\"" + cartId + "\",\"status\":\"open\",\"items\":[],\"total\":\"" + total + ".00\",\"subtotal\":\"" + total + ".00\"}";
        _fake.Json("POST", "/api/main/pos/sales/start/", 200, cart);
        _fake.Json("GET", $"/api/main/pos/carts/{cartId}/", 200, cart);
        _fake.Json("POST", $"/api/main/pos/sales/{cartId}/add-item/", addItemStatus,
            addItemStatus == 200 ? "{}" : "{\"detail\":\"boom\"}", addItemDelay > TimeSpan.Zero ? addItemDelay : null);
        _fake.Json("POST", $"/api/main/pos/sales/{cartId}/checkout/", 200,
            "{\"id\":\"sale-leg\",\"number\":77,\"status\":\"paid\",\"total\":\"" + total + ".00\"}");
        return cartId;
    }

    private static PosCheckoutRequest Cash(double total, bool background = false) => new()
    {
        PaymentMethod = "cash",
        CashReceived = total.ToString("0.00", CultureInfo.InvariantCulture),
        PrintReceipt = false,
        ExpectedTotal = total,
        BackgroundSend = background,
    };

    private static string RememberClient()
    {
        var id = Guid.NewGuid().ToString();
        using var doc = JsonDocument.Parse("{\"id\":\"" + id + "\",\"full_name\":\"Прораб\",\"phone\":\"+996555000222\",\"type\":\"client\"}");
        OfflineClientCache.RememberClients(new[] { doc.RootElement.Clone() });
        return id;
    }

    private static PosCheckoutRequest Debt(string clientId, string prepaid, string? nonCash, bool background = false, string? objectId = null, bool overrideLimit = false) => new()
    {
        PaymentMethod = "debt",
        ClientId = clientId,
        ClientNameForReceipt = "Прораб",
        CashReceived = prepaid,
        NonCashReceived = nonCash,
        OfflineDebtConfirmed = true,
        PrintReceipt = false,
        ExpectedTotal = 30,
        BackgroundSend = background,
        ClientObjectId = objectId,
        OverrideCreditLimit = overrideLimit,
    };

    private const string Paid = "{\"id\":\"sale-bl\",\"number\":601,\"status\":\"paid\",\"total\":\"30.00\"}";

    private IReadOnlyList<JsonObject> CheckoutBodies() =>
        Requests(_fake, "POST", "/api/main/pos/checkout/").OrderBy(e => e.RequestMessage.DateTime).Select(BodyOf).ToList();

    /// <summary>WireMock записывает запрос в журнал после задержки ответа — ждём, пока дойдут все.</summary>
    private async Task WaitCheckoutRequestsAsync(int count, int seconds = 15)
    {
        for (var i = 0; i < seconds * 10 && Requests(_fake, "POST", "/api/main/pos/checkout/").Count < count; i++)
            await Task.Delay(100);
    }

    // ───────────── 1. старый путь: жёсткий срок подготовки ─────────────

    [Fact]
    public async Task Legacy_LongReceiptOnSlowServer_GoesToQueueWithinSeconds_WithoutOutage_AndIsSentOnce()
    {
        var name = NewName("legacy-slow");
        var cartId = StubLegacy(100, TimeSpan.FromSeconds(1.5)); // каждый ответ меньше срока: раньше срок продлевался до 25 + 0,35 × 100 = 60 с
        var service = await ServiceAsync(LegacyCart(name, 100));

        var watch = Stopwatch.StartNew();
        var result = await service.CheckoutAsync(Cash(100));
        watch.Stop();
        _out.WriteLine($"A1 старый путь, 100 строк, ответ 1,5 с: {watch.Elapsed.TotalSeconds:0.0} с; очередь={result.SavedOffline}; авария={ServerOutageMonitor.IsOutage}");

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.SavedOffline.Should().BeTrue();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(8), "подготовка корзины на старом пути ждётся не дольше 6 с");
        Requests(_fake, "POST", $"/pos/sales/{cartId}/checkout/").Should().BeEmpty("до проведения продажи дело не дошло");
        ServerOutageMonitor.IsOutage.Should().BeFalse("сервер отвечает, только медленно — аварию не объявляем");
        var entry = Queued(name)!;
        entry.CheckoutSubmittedAt.Should().BeNull();

        _fake.Server.Reset();
        _fake.StubLogin();
        var replayCart = StubLegacy(100, TimeSpan.Zero);
        OfflinePendingSalesStore.Update(entry.Id, e => e.CreatedAt = DateTimeOffset.Now.AddMinutes(-3));
        await ReplayAsync();
        await ReplayAsync();

        Requests(_fake, "POST", $"/pos/sales/{replayCart}/checkout/").Should().ContainSingle("досылка проводит чек ровно один раз");
    }

    // ───────────── 3. сверка прерванной оплаты по ключу ─────────────

    [Fact]
    public async Task InterruptedPayment_SilentKeyLookup_AnswersInTwoSeconds_AndRetryKeepsTheKey()
    {
        var name = NewName("lookup");
        var root = JsonNode.Parse(CartJson([(name, 3, 10, 0)]))!.AsObject();
        root["check_token"] = "tok-" + name;
        var cartJson = root.ToJsonString();
        var key = Guid.NewGuid().ToString("N");
        var body = QuickCheckoutBody.TryBuild(cartJson, "cash", "30.00", null, null, _shiftId, null, false, null, false, out _)!;
        PendingUnknownCheckoutStore.Save(new PendingUnknownCheckoutStore.Entry
        {
            CartId = "quick:" + key, QuickKey = key, QuickBody = body.ToJsonString(), InFlight = true, CheckToken = "tok-" + name,
            Method = "cash", CashReceived = "30.00", ExpectedTotal = 30, HadCashPart = true,
        });
        _fake.Slow("GET", $"/api/main/idempotency/{key}/", TimeSpan.FromSeconds(10), "{}");
        _fake.Json("POST", "/api/main/pos/checkout/", 200, Paid);
        var service = await ServiceAsync(MakeCart(cartJson));

        var watch = Stopwatch.StartNew();
        var first = await service.CheckoutAsync(Cash(30));
        watch.Stop();
        _out.WriteLine($"A3 сверка по ключу, сервер молчит: {watch.Elapsed.TotalSeconds:0.0} с");

        first.IsSuccess.Should().BeFalse("исход прошлой оплаты неизвестен — кассира предупреждаем");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3), "сверка по ключу ждёт сервер не дольше 2 с");
        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().BeEmpty();

        var second = await service.CheckoutAsync(Cash(30));

        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        await WaitCheckoutRequestsAsync(1);
        Header(Requests(_fake, "POST", "/api/main/pos/checkout/").Single(), "Idempotency-Key").Should().Be(key, "повтор — тем же ключом, второй продажи нет");
    }

    // ───────────── 4. неотправленный checkout не сверяется ─────────────

    [Fact]
    public async Task Legacy_FailureBeforeCheckoutWasPosted_DoesNotAskCartStatus()
    {
        var name = NewName("legacy-500");
        var cartId = StubLegacy(2, TimeSpan.Zero, addItemStatus: 500);
        var service = await ServiceAsync(LegacyCart(name, 2));

        var result = await service.CheckoutAsync(Cash(2));
        var gets = Requests(_fake, "GET", $"/pos/carts/{cartId}/").Count;
        _out.WriteLine($"A4 отказ add-item до checkout: запросов статуса корзины {gets - 1} (плюс один — очистка корзины)");

        result.SavedOffline.Should().BeTrue(result.ErrorMessage);
        gets.Should().Be(1, "только очистка корзины перед переносом: checkout не уходил — спрашивать «прошла ли оплата» не о чем");
    }

    // ───────────── 2026-12-21: итог сервера после отказа «сумма чека на сервере другая» ─────────────

    [Fact]
    public async Task ServerTotalMismatch_RefusesTheSale_AndCarriesTheServerTotalForTheRetry()
    {
        var name = NewName("mismatch");
        var cartId = StubLegacy(100, TimeSpan.Zero); // корзина сервера насчитала 100, окно оплаты показывало 2
        var service = await ServiceAsync(LegacyCart(name, 2));

        var result = await service.CheckoutAsync(Cash(2));

        result.IsSuccess.Should().BeFalse("итоги разошлись — продажа не проведена");
        result.ServerTotalHint.Should().Be(100d, "повторное окно оплаты откроется с итогом сервера");
        result.ErrorMessage.Should().MatchRegex("100[.,]00");
        Requests(_fake, "POST", $"/api/main/pos/sales/{cartId}/checkout/").Should().BeEmpty("деньги не проведены");
    }

    [Fact]
    public async Task ServerTotalMatches_TheSaleGoesThroughWithoutAHint()
    {
        var name = NewName("match");
        StubLegacy(2, TimeSpan.Zero);
        var service = await ServiceAsync(LegacyCart(name, 2));

        var result = await service.CheckoutAsync(Cash(2));

        result.ServerTotalHint.Should().BeNull("без расхождения поведение прежнее");
    }

    /// <summary>2026-12-21 (ревью денег В-1/В-2): серверная корзина — одна строка по цене кассы <paramref name="linePrice"/>, а её total — <paramref name="serverTotal"/> (акция сервера).</summary>
    private string StubLegacyWithServerTotal(string linePrice, string serverTotal)
    {
        var cartId = Guid.NewGuid().ToString();
        var cart = "{\"id\":\"" + cartId + "\",\"status\":\"open\",\"items\":[{\"id\":\"it-1\",\"product_id\":\"" + Guid.NewGuid() + "\",\"product_name\":\"Товар\",\"quantity\":\"1\",\"unit_price\":\""
                   + linePrice + "\",\"line_total\":\"" + linePrice + "\"}],\"total\":\"" + serverTotal + "\",\"subtotal\":\"" + linePrice + "\"}";
        var empty = "{\"id\":\"" + cartId + "\",\"status\":\"open\",\"items\":[],\"total\":\"0.00\"}";
        var added = false; // до переноса строк корзина сервера пустая, после — строка кассы и итог сервера
        _fake.Json("POST", "/api/main/pos/sales/start/", 200, empty);
        _fake.Server.Given(Request.Create().WithPath($"/api/main/pos/carts/{cartId}/").UsingMethod("GET"))
            .RespondWith(Response.Create().WithCallback(_ => JsonAnswer(added ? cart : empty)));
        _fake.Server.Given(Request.Create().WithPath($"/api/main/pos/sales/{cartId}/add-item/").UsingMethod("POST"))
            .RespondWith(Response.Create().WithCallback(_ =>
            {
                added = true;
                return JsonAnswer("{}");
            }));
        _fake.Json("POST", $"/api/main/pos/sales/{cartId}/checkout/", 200,
            "{\"id\":\"sale-srv\",\"number\":78,\"status\":\"paid\",\"total\":\"" + serverTotal + "\"}");
        return cartId;
    }

    [Fact]
    public async Task ServerTotalLowerThanTill_CashByServerTotal_SaleGoesThrough_AndReceiptIsByServerTotal()
    {
        // касса 100, сервер 95 (акция, о которой касса не знает): окно повтора — 95, наличные 95 → продажа проходит (раньше: «не хватает 5» и петля)
        var name = NewName("srv95");
        var cartId = StubLegacyWithServerTotal("100.00", "95.00");
        var service = await ServiceAsync(LegacyCart(name, 1));

        var result = await service.CheckoutAsync(Cash(95));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Requests(_fake, "POST", $"/api/main/pos/sales/{cartId}/checkout/").Should().ContainSingle();
        result.TotalAmount.Should().BeApproximately(95, 0.001, "сумма продажи — проведённая сервером");
        using var snap = JsonDocument.Parse(result.CartJsonSnapshot!);
        var totals = CartTotalsCalculator.Calculate(snap.RootElement);
        totals.TotalDue.Should().BeApproximately(95, 0.001, "история чеков и Telegram считают итог из снимка");
        totals.ServerTotalDiff.Should().Be(-5m);
        var paper = ReceiptLineStyle.Strip(CartReceiptTextBuilder.BuildSimpleReceipt(result.CartJsonSnapshot!, null, "cash", "100", new DateTime(2026, 12, 21, 12, 0, 0)));
        paper.Should().Contain("СКИДКА ПО АКЦИИ").And.Contain("-5.00").And.Contain("95.00"); // 2026-12-22 (аудит №2, Д-1): без «сервера» на чеке
        paper.Should().NotContainEquivalentOf("сервер");
        paper.Should().MatchRegex("(?i)сдача:?\\s+5\\.00", "сдача от 95, а не от 100");
    }

    [Fact]
    public async Task ServerTotalHigherByTenTyiyn_Debt_ReceiptAndDebtAreByServerTotal()
    {
        // касса 5402,94, сервер 5403,04: окно — 5403,04, «в долг» → долг и чек 5403,04
        var name = NewName("srv5403");
        StubLegacyWithServerTotal("5402.94", "5403.04");
        var service = await ServiceAsync(LegacyCart(name, 1));
        var request = new PosCheckoutRequest
        {
            PaymentMethod = "debt", ClientId = RememberClient(), ClientNameForReceipt = "Прораб",
            CashReceived = "0", OfflineDebtConfirmed = true, PrintReceipt = false, ExpectedTotal = 5403.04,
        };

        var result = await service.CheckoutAsync(request);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.TotalAmount.Should().BeApproximately(5403.04, 0.001, "долг клиента в кэше кассы = TotalAmount − предоплата");
        var paper = ReceiptLineStyle.Strip(CartReceiptTextBuilder.BuildSimpleReceipt(result.CartJsonSnapshot!, null, "debt", "0", new DateTime(2026, 12, 21, 12, 0, 0)));
        paper.Should().MatchRegex("В ДОЛГ:?\\s+5403\\.04").And.Contain("+0.10");
        paper.Should().NotMatchRegex("В ДОЛГ:?\\s+5402\\.94");
    }

    [Fact]
    public async Task ServerTotalHigherByOneTyiyn_ExactCash_RefusalCarriesServerTotal_NoLoop()
    {
        // 2026-12-21 (приёмка Fable, Н-1): окно 100,00, корзина сервера 100,01 (сверка с допуском 0,01 проходит), наличные «без сдачи» 100,00 →
        // отказ с итогом сервера: следующее окно оплаты откроется на 100,01, а не снова на 100,00 (раньше — отказ по кругу)
        var name = NewName("srv10001");
        var cartId = StubLegacyWithServerTotal("100.00", "100.01");
        var service = await ServiceAsync(LegacyCart(name, 1));

        var result = await service.CheckoutAsync(Cash(100));

        result.IsSuccess.Should().BeFalse("наличных на 0,01 меньше итога сервера");
        result.ServerTotalHint.Should().BeApproximately(100.01, 0.0001, "повторное окно оплаты — с итогом сервера");
        Requests(_fake, "POST", $"/api/main/pos/sales/{cartId}/checkout/").Should().BeEmpty("деньги не проведены");
    }

    // ───────────── 7. номер чека не задерживает кассира ─────────────

    [Fact]
    public async Task SaleNumberNotInAnswer_PaymentDoesNotWaitForIt()
    {
        var name = NewName("number");
        var saleId = Guid.NewGuid().ToString();
        _fake.Json("POST", "/api/main/pos/checkout/", 200, "{\"id\":\"" + saleId + "\",\"status\":\"paid\",\"total\":\"30.00\"}");
        _fake.Slow("GET", $"/api/main/pos/sales/{saleId}/", TimeSpan.FromSeconds(5), "{\"id\":\"" + saleId + "\",\"number\":77}");
        var service = await ServiceAsync(MakeCart(CartJson([(name, 3, 10, 0)])));

        var watch = Stopwatch.StartNew();
        var result = await service.CheckoutAsync(Cash(30));
        watch.Stop();
        _out.WriteLine($"A7 номер чека отдельным запросом, сервер молчит: {watch.Elapsed.TotalSeconds:0.0} с");

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.SavedOffline.Should().BeFalse();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1.5), "проведённая продажа не ждёт номер чека");
    }

    // ───────────── 5. начисление баллов не держит кассира ─────────────

    [Theory]
    [InlineData(true, "c-1", 0.0, true)]   // только начисление — в фоне
    [InlineData(true, "c-1", 5.0, false)]  // списание баллов — ждём сервер
    [InlineData(false, "c-1", 5.0, true)]
    [InlineData(true, null, 5.0, true)]
    public void Loyalty_OnlyRedeemKeepsCashierWaiting(bool enabled, string? client, double redeemed, bool background) =>
        BasketPanelViewModel.CanSendInBackground(enabled, client, redeemed).Should().Be(background);

    [Fact]
    public async Task Loyalty_EarnOfBackgroundReceipt_SilentServer_IsSentOnceWithSaleId_AndReturnFindsIt()
    {
        var saleId = "sale-" + Guid.NewGuid().ToString("N");
        var client = "c-" + Guid.NewGuid().ToString("N");
        var oldProvider = ServerLoyalty.ApiProvider;
        var queueFile = Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "loyalty-queue.json");
        try
        {
            File.Delete(queueFile);
            _fake.Slow("POST", "/api/main/pos/checkout/", TimeSpan.FromSeconds(3), "{\"id\":\"" + saleId + "\",\"number\":9,\"status\":\"paid\",\"total\":\"30.00\"}");
            _fake.Json("POST", $"/api/main/clients/{client}/bonus/", 200, "{\"bonus_balance\":\"3.00\"}");
            var api = await LoggedInAsync(_fake);
            ServerLoyalty.ApiProvider = () => api;
            var service = await ServiceAsync(MakeCart(CartJson([(NewName("earn"), 3, 10, 0)])));

            var watch = Stopwatch.StartNew();
            var result = await service.CheckoutAsync(Cash(30, background: BasketPanelViewModel.CanSendInBackground(true, client, 0)));
            watch.Stop();
            _out.WriteLine($"A5 начисление баллов, сервер молчит: {watch.Elapsed.TotalSeconds:0.00} с, в фоне={result.SentInBackground}");

            result.SentInBackground.Should().BeTrue(result.ErrorMessage);
            watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1));
            var reference = QueuedSaleRef.Of(result.QueueEntryId!);
            ClientLoyaltyStore.RecordTransaction(reference, client, 3);
            await ServerLoyalty.PostAsync(client, 3, "earn", reference, null);
            Requests(_fake, "POST", "/bonus/").Should().BeEmpty("начисление ждёт номер продажи");

            _fake.Json("POST", "/api/main/pos/checkout/", 200, "{\"id\":\"" + saleId + "\",\"number\":9,\"status\":\"paid\",\"total\":\"30.00\"}");
            OfflinePendingSalesStore.Update(result.QueueEntryId!, e => e.CreatedAt = DateTimeOffset.Now.AddMinutes(-3));
            await ReplayAsync();
            await ServerLoyalty.FlushQueueAsync(waitForLock: true);
            for (var i = 0; i < 50 && Requests(_fake, "POST", "/bonus/").Count == 0; i++)
                await Task.Delay(100);
            await ServerLoyalty.FlushQueueAsync(waitForLock: true);

            BodyOf(Requests(_fake, "POST", "/bonus/").Single())["sale"]!.ToString().Should().Be(saleId, "возврат этой продажи снимет начисление на сервере");
            ClientLoyaltyStore.RemainingForSale(saleId).Should().Be(3, "и в кассе баллы привязаны к номеру продажи");
        }
        finally
        {
            ServerLoyalty.ApiProvider = oldProvider;
            File.Delete(queueFile);
        }
    }

    // ───────────── 6. «ниже закупки»: отказ не ждёт сервер дольше 1,5 с ─────────────

    private sealed class NoBelowCostRight : IPermissionService
    {
        public bool HasPermission(string permission) => permission != PosPermissions.SellBelowCost;

        public void Demand(string permission) { }
    }

    public class SilentProfileAuth : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            "get_AccessToken" => "token",
            "GetProfileAsync" => SilentAsync(args!.OfType<CancellationToken>().FirstOrDefault()),
            _ => NullProxy.DefaultFor(targetMethod),
        };

        private static async Task<JsonElement> SilentAsync(CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return default;
        }
    }

    [Fact]
    public async Task BelowCostWithoutRight_SilentProfile_RefusesQuickly()
    {
        PermissionRecheck.ResetForTests();
        PermissionRecheck.Attach(() => DispatchProxy.Create<IAuthApiService, SilentProfileAuth>(), () => null);
        try
        {
            var tile = CartTestHelper.CreateProduct(Guid.NewGuid().ToString(), "Ниже закупки", 100m);
            tile.PurchasePrice = 95;
            using var cart = new CartService();
            CartTestHelper.StartEmptyCart(cart);
            var prompts = new FakePrompts();
            var checkout = new CountingCheckout();
            using var vm = new BasketPanelViewModel(cart, prompts, checkout, new FakeDeferred(), new FakeDisplay(), new FakeWindows { ConfirmPayment = true },
                new FakeDialogs(), new InlineDispatcher(), catalogLookup: id => id == tile.Id ? tile : null, permissions: new NoBelowCostRight());
            vm.AddProductFromCatalogWithOverride(tile, 1, 100);
            var root = JsonNode.Parse(cart.GetRawText())!.AsObject();
            root["items"]![0]!["discount_total"] = "10"; // скидка на строку: 90 при закупке 95
            using (var doc = JsonDocument.Parse(root.ToJsonString()))
                cart.SetCart(doc.RootElement);
            typeof(BasketPanelViewModel).GetMethod("SyncLinesAndTotals", BindingFlags.NonPublic | BindingFlags.Instance, Type.EmptyTypes)!.Invoke(vm, null);
            vm.Lines.Single().HasDiscount.Should().BeTrue();

            var watch = Stopwatch.StartNew();
            await (Task)typeof(BasketPanelViewModel).GetMethod("PayCoreAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, new object[] { 0 })!;
            watch.Stop();
            _out.WriteLine($"A6 «ниже закупки», профиль не отвечает: {watch.Elapsed.TotalSeconds:0.0} с; отказ={prompts.Errors.Count}");

            prompts.Errors.Should().ContainSingle("без права продажа ниже закупки не проводится");
            checkout.Calls.Should().Be(0);
            watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3), "профиль ждём не дольше 1,5 с");
        }
        finally
        {
            PermissionRecheck.Attach(() => null, () => null);
            PermissionRecheck.ResetForTests();
        }
    }

    private sealed class CountingCheckout : IPosCheckoutService
    {
        public int Calls;

        public Task<PosCheckoutResult> CheckoutAsync(PosCheckoutRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(PosCheckoutResult.Failed("тест"));
        }

        public Task<bool> ApplyOrderDiscountAsync(Dictionary<string, string> discountBody, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task PrepareCartForCheckoutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<string?> RestartSaleSessionAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    // ───────────── объект прораба и «сверх лимита» в очереди ─────────────

    [Fact]
    public async Task DebtWithObjectAndLimitOverride_SilentServer_ReplaySendsTheSameFields()
    {
        var client = RememberClient();
        var objectId = Guid.NewGuid().ToString();
        var name = NewName("object");
        _fake.Slow("POST", "/api/main/pos/checkout/", TimeSpan.FromSeconds(4), Paid);
        var service = await ServiceAsync(MakeCart(CartJson([(name, 3, 10, 0)])));

        var result = await service.CheckoutAsync(Debt(client, "0.00", null, objectId: objectId, overrideLimit: true));

        result.SavedOffline.Should().BeTrue(result.ErrorMessage);
        var entry = Queued(name)!;
        await WaitCheckoutRequestsAsync(1);
        await Task.Delay(500);
        var first = CheckoutBodies();
        first.Should().OnlyContain(x => x["object"] != null, "первый запрос — с объектом");
        var firstKeys = Requests(_fake, "POST", "/api/main/pos/checkout/").Select(e => Header(e, "Idempotency-Key")).ToList();
        _fake.Server.ResetLogEntries();
        _fake.Json("POST", "/api/main/pos/checkout/", 200, Paid);
        OfflinePendingSalesStore.Update(entry.Id, e => e.CreatedAt = DateTimeOffset.Now.AddMinutes(-3));
        ServerOutageMonitor.ResetForTests();
        await ReplayAsync();

        await WaitCheckoutRequestsAsync(1);
        var replay = CheckoutBodies();
        replay.Should().ContainSingle("досылка — один запрос");
        _out.WriteLine($"Прораб: первых запросов {first.Count}; досылка object={replay[0]["object"]}, override={replay[0]["override_credit_limit"]}, offline={replay[0]["offline"]}");
        (replay[0]["offline"]?.ToString()).Should().Be("true", "это запрос досылки очереди");
        (replay[0]["object"]?.ToString()).Should().Be(objectId, "досылка не должна терять объект прораба");
        (replay[0]["override_credit_limit"]?.ToString()).Should().Be("true", "подтверждённое превышение лимита едет с чеком");
        Header(Requests(_fake, "POST", "/api/main/pos/checkout/").Single(), "Idempotency-Key").Should().Be(firstKeys[0], "тот же ключ — второго долга нет");
    }

    // ───────────── B2. чек на 0 ─────────────

    public class AutonomousOn : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == "get_IsCurrentSessionAutonomous" ? true : NullProxy.DefaultFor(targetMethod);
    }

    [Theory]
    [InlineData("cash", false)]
    [InlineData("card", false)]
    [InlineData("mixed", false)]
    [InlineData("debt", false)]
    [InlineData("cash", true)]
    public async Task ZeroReceipt_IsRefused_BeforeAnyRequestAndQueue(string method, bool background)
    {
        var client = RememberClient();
        var name = NewName("zero-" + method);
        _fake.Json("POST", "/api/main/pos/checkout/", 400, "{\"code\":\"empty_sale\",\"detail\":\"Пустая продажа\"}");
        var cart = MakeCart(CartJson([(name, 3, 10, 30)]));
        var service = await ServiceAsync(cart);

        var result = await service.CheckoutAsync(new PosCheckoutRequest
        {
            PaymentMethod = method, CashReceived = "0.00", NonCashReceived = method == "mixed" ? "0.00" : null,
            ClientId = method == "debt" ? client : null, OfflineDebtConfirmed = true, PrintReceipt = false, ExpectedTotal = 0, BackgroundSend = background,
        });
        _out.WriteLine($"B2 {method} фон={background}: успех={result.IsSuccess}, запросов={Requests(_fake, "POST", "/pos/checkout/").Count}, в очереди={Queued(name) is not null}");

        result.IsSuccess.Should().BeFalse("чек на 0 сервер не принимает (empty_sale)");
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
        Queued(name).Should().BeNull("такой чек в очередь не ставится");
        Requests(_fake, "POST", "/pos/checkout/").Should().BeEmpty();
    }

    [Fact]
    public async Task ZeroByOrderDiscount_WithoutExpectedTotal_IsRefused()
    {
        var name = NewName("zero-order");
        _fake.Json("POST", "/api/main/pos/checkout/", 200, Paid);
        var service = await ServiceAsync(MakeCart(CartJson([(name, 3, 10, 0)], orderDiscountPercent: 100)));

        var result = await service.CheckoutAsync(new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "0.00", PrintReceipt = false });

        result.IsSuccess.Should().BeFalse();
        Queued(name).Should().BeNull();
        Requests(_fake, "POST", "/pos/checkout/").Should().BeEmpty();
    }

    [Fact]
    public async Task ZeroReceipt_ServerOutage_IsNotQueued()
    {
        var name = NewName("zero-offline");
        var service = await ServiceAsync(MakeCart(CartJson([(name, 3, 10, 30)])));
        ServerOutageMonitor.ReportFailure("тест", new HttpRequestException("нет связи"), hard: true);

        var result = await service.CheckoutAsync(new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "0.00", PrintReceipt = false, ExpectedTotal = 0 });

        result.IsSuccess.Should().BeFalse();
        Queued(name).Should().BeNull();
    }

    [Fact]
    public async Task OneTyiynReceipt_IsPaid()
    {
        var name = NewName("tyiyn");
        _fake.Json("POST", "/api/main/pos/checkout/", 200, "{\"id\":\"sale-t\",\"number\":1,\"status\":\"paid\",\"total\":\"0.01\"}");
        var service = await ServiceAsync(MakeCart(CartJson([(name, 3, 10, 29.99)])));

        var result = await service.CheckoutAsync(Cash(0.01));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    }

    [Fact]
    public async Task ZeroReceipt_AutonomousMode_StaysAsBefore()
    {
        var name = NewName("zero-auto");
        var service = await ServiceAsync(MakeCart(CartJson([(name, 3, 10, 30)])), DispatchProxy.Create<IAutonomousAuthService, AutonomousOn>());
        ServerOutageMonitor.ReportFailure("тест", new HttpRequestException("нет связи"), hard: true);

        var result = await service.CheckoutAsync(new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "0.00", PrintReceipt = false, ExpectedTotal = 0 });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    }

    // ───────────── B3. предоплата долга безналом ─────────────

    private static void ShouldCarryBank(JsonObject body, bool nonCash)
    {
        var payment = body["payment"]!.AsObject();
        if (nonCash)
            (payment["prepayment_method"]?.ToString()).Should().Be("transfer", "без поля сервер считает предоплату наличной (чек №2198)");
        else
            payment.ContainsKey("prepayment_method").Should().BeFalse("наличная предоплата — тело как раньше");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DebtPrepayment_OnlineQuickPath_BodyCarriesBankOnlyForNonCash(bool nonCash)
    {
        var client = RememberClient();
        _fake.Json("POST", "/api/main/pos/checkout/", 200, Paid);
        var service = await ServiceAsync(MakeCart(CartJson([(NewName("b3-online"), 3, 10, 0)])));

        var result = await service.CheckoutAsync(Debt(client, "10.00", nonCash ? "10.00" : null));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        await WaitCheckoutRequestsAsync(1);
        ShouldCarryBank(CheckoutBodies().Single(), nonCash);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task DebtPrepayment_QueueAndBackgroundReplay_BodyCarriesBankOnlyForNonCash(bool background, bool nonCash)
    {
        var client = RememberClient();
        var name = NewName("b3-queue");
        if (!background)
            _fake.Slow("POST", "/api/main/pos/checkout/", TimeSpan.FromSeconds(4), Paid);
        else
            _fake.Json("POST", "/api/main/pos/checkout/", 200, Paid);
        var service = await ServiceAsync(MakeCart(CartJson([(name, 3, 10, 0)])));

        var result = await service.CheckoutAsync(Debt(client, "10.00", nonCash ? "10.00" : null, background));

        result.SavedOffline.Should().BeTrue(result.ErrorMessage);
        var entry = Queued(name)!;
        if (!background)
            await WaitCheckoutRequestsAsync(1);
        var before = Requests(_fake, "POST", "/api/main/pos/checkout/").Count;
        _fake.Json("POST", "/api/main/pos/checkout/", 200, Paid);
        OfflinePendingSalesStore.Update(entry.Id, e => e.CreatedAt = DateTimeOffset.Now.AddMinutes(-3));
        ServerOutageMonitor.ResetForTests();
        await ReplayAsync();

        await WaitCheckoutRequestsAsync(before + 1);
        foreach (var body in CheckoutBodies())
            ShouldCarryBank(body, nonCash);
        CheckoutBodies().Count.Should().Be(before + 1);
    }

    [Theory]
    [InlineData("debt", "10.00", true)]
    [InlineData("debt", null, false)]
    [InlineData("mixed", "10.00", false)]
    [InlineData("transfer", "30.00", false)]
    public void DebtPrepayment_LegacyBody_CarriesBankOnlyForNonCashDebt(string method, string? nonCash, bool expected)
    {
        var build = typeof(PosCheckoutService).GetMethod("BuildCheckoutRequestBody", BindingFlags.NonPublic | BindingFlags.Static)!;
        var body = (Dictionary<string, string>)build.Invoke(null, new object?[] { method, "10.00", false, "c1", nonCash })!;

        body.ContainsKey("prepayment_method").Should().Be(expected);
    }

    /// <summary>Неясная оплата, записанная прежней версией (тело без prepayment_method): повтор после обновления — тем же ключом и тем же телом.</summary>
    [Fact]
    public async Task DebtPrepayment_UnknownRecordOfOldVersion_RepeatsSameKeyAndBody()
    {
        var client = RememberClient();
        var name = NewName("b3-old");
        var root = JsonNode.Parse(CartJson([(name, 3, 10, 0)]))!.AsObject();
        root["check_token"] = "tok-" + name;
        var cartJson = root.ToJsonString();
        var key = Guid.NewGuid().ToString("N");
        var old = QuickCheckoutBody.TryBuild(cartJson, "debt", "10.00", "10.00", client, _shiftId, null, false, null, false, out _)!;
        old["payment"]!.AsObject().Remove("prepayment_method").Should().BeTrue();
        PendingUnknownCheckoutStore.Save(new PendingUnknownCheckoutStore.Entry
        {
            CartId = "quick:" + key, QuickKey = key, QuickBody = old.ToJsonString(), InFlight = false, Warned = true, CheckToken = "tok-" + name,
            Method = "debt", ClientId = client, CashReceived = "10.00", NonCashReceived = "10.00", ExpectedTotal = 30, HadCashPart = true,
        });
        _fake.Json("POST", "/api/main/pos/checkout/", 200, Paid);
        var service = await ServiceAsync(MakeCart(cartJson));

        var result = await service.CheckoutAsync(Debt(client, "10.00", "10.00"));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        await WaitCheckoutRequestsAsync(1);
        var request = Requests(_fake, "POST", "/api/main/pos/checkout/").Single();
        Header(request, "Idempotency-Key").Should().Be(key, "тот же платёж — тот же ключ, второго долга нет");
        BodyOf(request)["payment"]!.AsObject().ContainsKey("prepayment_method").Should().BeFalse("тело первой отправки этого ключа");
    }

    /// <summary>Поправка «debtprepay» окна кассы (MainWindow.CheckSaleCashAgainstServer, та же формула): сервер, учитывающий prepayment_method, поправки не получает;
    /// сервер, записавший предоплату наличной, — получает ровно на безналичную часть.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DebtPrepayment_CashCorrection_OnlyWhenServerCountedItAsCash(bool serverHonoursField)
    {
        ExchangeCashCorrections.ResetForTests();
        var client = RememberClient();
        var expectedCash = 100m;
        _fake.Server.Given(Request.Create().WithPath($"/api/construction/shifts/{_shiftId}/").UsingMethod("GET"))
            .RespondWith(Response.Create().WithCallback(_ => JsonAnswer("{\"expected_cash\":\"" + expectedCash.ToString("0.00", CultureInfo.InvariantCulture) + "\"}")));
        _fake.Server.Given(Request.Create().WithPath("/api/main/pos/checkout/").UsingMethod("POST"))
            .RespondWith(Response.Create().WithCallback(request =>
            {
                var payment = JsonNode.Parse(request.Body!)!["payment"]!.AsObject();
                var bank = serverHonoursField && payment["prepayment_method"] is not null;
                expectedCash += bank ? decimal.Parse(payment["cash_amount"]!.ToString(), CultureInfo.InvariantCulture) : 10m;
                return JsonAnswer(Paid);
            }));
        var api = await LoggedInAsync(_fake);
        var service = await ServiceAsync(MakeCart(CartJson([(NewName("b3-fix"), 3, 10, 0)])));
        var before = await ExchangeCashCorrections.ReadExpectedCashAsync(api, _shiftId);

        var result = await service.CheckoutAsync(Debt(client, "10.00", "7.00")); // 3 наличными + 7 безналом

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var after = await ExchangeCashCorrections.ReadExpectedCashAsync(api, _shiftId);
        ExchangeCashCorrections.RecordIfKnownServerError(_shiftId, "debtprepay:sale-bl", (after!.Value - before!.Value) - (10m - 7m), 7m, "тест");
        ExchangeCashCorrections.ForShift(_shiftId).Should().Be(serverHonoursField ? 0m : -7m);
        ExchangeCashCorrections.ResetForTests();
    }

    private static ResponseMessage JsonAnswer(string body)
    {
        var message = new ResponseMessage { StatusCode = 200, BodyData = new BodyData { DetectedBodyType = WireMock.Types.BodyType.String, BodyAsString = body } };
        message.AddHeader("Content-Type", "application/json");
        return message;
    }
}
