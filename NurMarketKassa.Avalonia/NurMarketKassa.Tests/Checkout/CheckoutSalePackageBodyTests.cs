using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using MediatR;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Infrastructure;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-11 (ответ Умара 11.12): чек «поштучно из пачки» — одним запросом pos/checkout/ (строка с sale_package, qty в штуках, price за штуку) вместо старого пути в 4 запроса.
/// Инвариант (деньги): итог тела = итог окна оплаты (CartTotalsCalculator), скидка строки и чека те же, количество в штуках то же, что уходило старым путём; при отказе сервера по формату —
/// старый путь, как раньше.</summary>
[Collection("ServerFeatures")]
public sealed class CheckoutSalePackageBodyTests : IDisposable
{
    private readonly FakeNurCrmServer _fake = new();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly List<string> _names = new();

    public CheckoutSalePackageBodyTests()
    {
        PosApp.ActiveShiftId = Guid.NewGuid().ToString();
        PosApp.AuthApi ??= Null<IAuthApiService>();
        ServerOutageMonitor.ResetForTests();
    }

    public void Dispose()
    {
        try
        {
            OfflineDatabase.RemoveIds(OfflinePendingSalesStore.LoadAll()
                .Where(e => _names.Any(n => e.CartJson.Contains(n, StringComparison.Ordinal))).Select(e => e.Id).ToList());
        }
        catch (Exception) { }
        ServerOutageMonitor.ResetForTests();
        ServerCapabilities.ResetMemoryForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        _fake.Dispose();
    }

    private static readonly string ProductId = Guid.NewGuid().ToString();
    private static readonly string PackageId = Guid.NewGuid().ToString();
    private static readonly string OtherProductId = Guid.NewGuid().ToString();

    /// <summary>2026-12-11 (аудит 11.12, п. 1): путь включается только признаком сервера.</summary>
    private static void WithFeature() => ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PosCheckoutSalePackage);

    /// <summary>Чек: 3 штуки из пачки по 15 со скидкой строки 5, обычная строка другого товара (samePlainProduct — того же) по той же цене 15 × 2, скидка на чек 10 %.</summary>
    private string Cart(string name, bool withVariant = false, object? orderPercent = null, bool samePlainProduct = false, bool wholesale = false)
    {
        var piece = new JsonObject
        {
            ["product_id"] = ProductId, ["sale_package_id"] = PackageId, ["server_is_weight"] = false, ["product_name"] = name + " шт",
            ["quantity"] = 3, ["unit_price"] = 15, ["line_total"] = 45, ["discount_total"] = 5,
        };
        if (withVariant)
            piece["server_variant_id"] = Guid.NewGuid().ToString();
        if (wholesale)
            piece["is_wholesale"] = true;
        var plain = new JsonObject
        {
            ["product_id"] = samePlainProduct ? ProductId : OtherProductId, ["server_is_weight"] = false, ["product_name"] = name, ["quantity"] = 2, ["unit_price"] = 15, ["line_total"] = 30,
        };
        var root = new JsonObject { ["items"] = new JsonArray(piece, plain) };
        if (orderPercent is not null)
            root["order_discount_percent"] = JsonValue.Create(orderPercent);
        return root.ToJsonString();
    }

    private static JsonObject? Body(string cart) =>
        QuickCheckoutBody.TryBuild(cart, "cash", "1000", null, null, Guid.NewGuid().ToString(), null, false, null, false, out _);

    [Fact]
    public void Body_PieceFromPack_HasSalePackage_QtyInPieces_PricePerPiece_Discount_NoPriceOverride()
    {
        WithFeature();
        var body = Body(Cart("pk-body"))!;
        body.Should().NotBeNull("штука из пачки больше не уводит чек на старый путь");
        var items = body["items"]!.AsArray().Select(n => n!.AsObject()).ToList();
        items.Should().HaveCount(2);
        var piece = items.Single(i => i[QuickCheckoutBody.SalePackageField] is not null);
        piece[QuickCheckoutBody.SalePackageField]!.GetValue<string>().Should().Be(PackageId);
        piece["product"]!.GetValue<string>().Should().Be(ProductId);
        piece["qty"]!.GetValue<string>().Should().Be("3");
        piece["price"]!.GetValue<string>().Should().Be("15.00");
        piece["discount"]!.GetValue<string>().Should().Be("5.00");
        piece.ContainsKey("price_override").Should().BeFalse("цену штуки сервер сверяет с ценой упаковки");
        piece.ContainsKey("sale_package_id").Should().BeFalse("поле нового адреса — sale_package");
        var plain = items.Single(i => i[QuickCheckoutBody.SalePackageField] is null);
        plain["qty"]!.GetValue<string>().Should().Be("2");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(10)]
    [InlineData(33.3)]
    public void Body_Total_EqualsPaymentWindowTotal(object? orderPercent)
    {
        WithFeature();
        var cart = Cart("pk-sum", orderPercent: orderPercent);
        var body = Body(cart)!;
        using var doc = JsonDocument.Parse(cart);
        var window = CartTotalsCalculator.Calculate(doc.RootElement).TotalDue;
        QuickCheckoutBody.ComputeTotal(body).Should().BeApproximately(window, 0.001, "итог запроса = итог окна оплаты (деньги не меняются)");
        if (orderPercent is not null)
            body["order_discount_percent"]!.GetValue<string>().Should().Be(Convert.ToDecimal(orderPercent, CultureInfo.InvariantCulture).ToString("0.00", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void PackTogetherWithVariant_StaysOnTheOldPath_AndQuoteDoesNotTakeIt()
    {
        WithFeature();
        Body(Cart("pk-var", withVariant: true)).Should().BeNull("пачка вместе с размером/цветом — старым путём, как раньше");
        using var doc = JsonDocument.Parse(Cart("pk-quote"));
        QuickCheckoutBody.TryBuildUnmerged(doc.RootElement, out var reason).Should().BeNull("pos/quote/ поле sale_package не обещал");
        reason.Should().Contain("пачки");
    }

    private async Task<PosCheckoutService> ServiceAsync(string cartJson)
    {
        var api = await LoggedInAsync(_fake);
        WithFeature();
        return new PosCheckoutService(MakeCart(cartJson), new SalesApiService(api), new ShiftApiService(api),
            Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
    }

    private static double WindowTotal(string cart)
    {
        using var doc = JsonDocument.Parse(cart);
        return CartTotalsCalculator.Calculate(doc.RootElement).TotalDue;
    }

    [Fact]
    public async Task Pay_PieceFromPack_GoesInOneRequest_WithoutSalesStart()
    {
        var name = "pk-one-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        var cart = Cart(name);
        var total = WindowTotal(cart);
        _fake.Json("POST", "/api/main/pos/checkout/", 201,
            "{\"id\":\"sale-pk\",\"number\":9,\"status\":\"paid\",\"total\":\"" + total.ToString("0.00", CultureInfo.InvariantCulture) + "\"}");
        var service = await ServiceAsync(cart);
        var paid = await service.CheckoutAsync(new PosCheckoutRequest
        {
            PaymentMethod = "cash", CashReceived = total.ToString("0.00", CultureInfo.InvariantCulture), PrintReceipt = false, ExpectedTotal = total,
            BackgroundSend = true, // 2026-12-11 (аудит 11.12, п. 2): чек из пачки фоновой отправкой не идёт — ждёт ответ сервера
        });

        paid.IsSuccess.Should().BeTrue(paid.ErrorMessage);
        var sent = Requests(_fake, "POST", "/api/main/pos/checkout/").Where(r => r.RequestMessage.Path.EndsWith("/pos/checkout/", StringComparison.Ordinal)).ToList();
        sent.Should().ContainSingle("один запрос вместо четырёх");
        sent[0].RequestMessage.Body.Should().Contain("\"sale_package\":\"" + PackageId + "\"");
        paid.SavedOffline.Should().BeFalse("ответ сервера получен до приёма денег (не фоновая отправка)");
        Requests(_fake, "POST", "/api/main/pos/sales/start/").Should().BeEmpty("старый путь (materialize) не нужен");
    }

    [Fact]
    public async Task Pay_PieceFromPack_ServerRefusesTheFormat_FallsBackToTheOldPath_SameTotal()
    {
        var name = "pk-old-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        // Корзина кассы ещё не на сервере (staging) — как настоящий чек: старый путь переносит её на сервер (sales/start → add-item).
        var staged = (JsonObject)JsonNode.Parse(Cart(name))!;
        staged["is_staging"] = true;
        staged["check_token"] = Guid.NewGuid().ToString("N");
        var cart = staged.ToJsonString();
        var total = WindowTotal(cart);
        var totalText = total.ToString("0.00", CultureInfo.InvariantCulture);
        _fake.Json("POST", "/api/main/pos/checkout/", 400, "{\"items\":[{\"sale_package\":[\"Неизвестное поле.\"]}]}");
        var cartId = Guid.NewGuid().ToString();
        var serverCart = "{\"id\":\"" + cartId + "\",\"status\":\"open\",\"items\":[],\"total\":\"" + totalText + "\",\"subtotal\":\"" + totalText + "\"}";
        _fake.Json("POST", "/api/main/pos/sales/start/", 200, serverCart);
        _fake.Json("GET", $"/api/main/pos/carts/{cartId}/", 200, serverCart);
        _fake.Json("POST", $"/api/main/pos/sales/{cartId}/add-item/", 200, "{}");
        _fake.Json("PATCH", $"/api/main/pos/carts/{cartId}/", 200, serverCart);
        _fake.Json("POST", $"/api/main/pos/sales/{cartId}/checkout/", 200, "{\"id\":\"sale-old\",\"number\":10,\"status\":\"paid\",\"total\":\"" + totalText + "\"}");
        var realCart = new CartService(); // настоящая корзина кассы — перенос на сервер меняет её (прокси-корзина этого не умеет)
        using (var doc = JsonDocument.Parse(cart))
            realCart.SetCart(doc.RootElement);
        var api = await LoggedInAsync(_fake);
        WithFeature();
        var service = new PosCheckoutService(realCart, new SalesApiService(api), new ShiftApiService(api),
            Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
        var paid = await service.CheckoutAsync(new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = totalText, PrintReceipt = false, ExpectedTotal = total,
            BackgroundSend = true }); // 2026-12-11 (аудит 11.12, п. 2): с фоновой отправкой отказ по формату тоже уходит на старый путь, а не в «Требует проверки»

        paid.IsSuccess.Should().BeTrue(paid.ErrorMessage);
        var adds = Requests(_fake, "POST", $"/api/main/pos/sales/{cartId}/add-item/");
        adds.Should().NotBeEmpty("отказ по формату — старый путь");
        adds.Should().Contain(r => r.RequestMessage.Body!.Contains("\"sale_package_id\"") && r.RequestMessage.Body!.Contains("\"quantity\":\"3\""),
            "старый путь — прежние поля и то же количество в штуках");
        OfflinePendingSalesStore.LoadAll().Should().NotContain(e => e.CartJson.Contains(name, StringComparison.Ordinal), "чек не ушёл в очередь / «Требует проверки»");
    }

    // ── 2026-12-11 (аудит 11.12): признак сервера, duplicate_line, опт, досылка ──

    /// <summary>П. 1: без признака сервера чек с пачкой — прежний отказ (старый путь), а тело чека без пачки байт в байт то же, что с признаком.</summary>
    [Fact]
    public void NoServerFeature_PackCart_OldPath_OtherBodiesUnchanged()
    {
        ServerCapabilities.SetFeaturesForTests();
        var cart = Cart("pk-nofeat");
        QuickCheckoutBody.TryBuild(cart, "cash", "1000", null, null, null, null, false, null, false, out var reason).Should().BeNull("сервер sale_package не объявил");
        reason.Should().Contain("пачки");
        var plain = new JsonObject { ["items"] = new JsonArray(new JsonObject
        {
            ["product_id"] = OtherProductId, ["server_is_weight"] = false, ["product_name"] = "pk-nofeat", ["quantity"] = 2, ["unit_price"] = 15, ["line_total"] = 30,
        }) }.ToJsonString();
        var without = QuickCheckoutBody.TryBuild(plain, "cash", "1000", null, null, null, null, false, null, false, out _)!.ToJsonString();
        WithFeature();
        QuickCheckoutBody.TryBuild(plain, "cash", "1000", null, null, null, null, false, null, false, out _)!.ToJsonString().Should().Be(without);
    }

    /// <summary>Синоним признака тоже включает путь.</summary>
    [Fact]
    public void SynonymFeature_EnablesSalePackage()
    {
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.CheckoutSalePackage);
        Body(Cart("pk-syn")).Should().NotBeNull();
    }

    /// <summary>2026-12-21 (ответ Умара 21.12): пачка и штуки того же товара сервер принимает одним чеком — две позиции (у штук sale_package), не склеиваются даже при одной цене (15);
    /// итог тела = итог окна; каждая строка тела помнит свою строку чека.</summary>
    [Fact]
    public void PackAndPiecesOfSameProduct_GoTheQuickPath_TwoLines_SameTotal()
    {
        WithFeature();
        var cart = Cart("pk-dup", samePlainProduct: true);
        var body = QuickCheckoutBody.TryBuild(cart, "cash", "1000", null, null, null, null, false, null, false, out var reason);
        body.Should().NotBeNull(reason);
        var items = body!["items"]!.AsArray().Select(n => n!.AsObject()).ToList();
        items.Should().HaveCount(2, "пачка и штуки — разные позиции");
        items.Should().OnlyContain(i => i["product"]!.GetValue<string>() == ProductId);
        items.Count(i => i[QuickCheckoutBody.SalePackageField] is not null).Should().Be(1);
        QuickCheckoutBody.ComputeTotal(body).Should().BeApproximately(WindowTotal(cart), 0.001, "деньги те же");
        QuickCheckoutBody.CartLinesOf(items[0]).Should().Equal(0);
        QuickCheckoutBody.CartLinesOf(items[1]).Should().Equal(1);
    }

    /// <summary>2026-12-21: штуки ОДНОЙ пачки двумя строками по разной цене (розница и опт) — у сервера 400 duplicate_line: такой чек по-прежнему старым путём.</summary>
    [Fact]
    public void PiecesOfOnePack_TwoLinesWithDifferentPrice_StayOnTheOldPath()
    {
        WithFeature();
        var retail = new JsonObject { ["product_id"] = ProductId, ["sale_package_id"] = PackageId, ["server_is_weight"] = false, ["product_name"] = "pk-2p шт", ["quantity"] = 3, ["unit_price"] = 15, ["line_total"] = 45 };
        var opt = new JsonObject { ["product_id"] = ProductId, ["sale_package_id"] = PackageId, ["server_is_weight"] = false, ["product_name"] = "pk-2p опт", ["quantity"] = 1, ["unit_price"] = 12, ["line_total"] = 12, ["is_wholesale"] = true };
        var cart = new JsonObject { ["items"] = new JsonArray(retail, opt) }.ToJsonString();
        QuickCheckoutBody.TryBuild(cart, "cash", "1000", null, null, null, null, false, null, false, out var reason).Should().BeNull();
        reason.Should().Contain("одной пачки");
    }

    /// <summary>2026-12-21: pos/quote/ получает штуки из пачки (sale_package, без sale_package_id) только при признаке pos_lines_index.</summary>
    [Fact]
    public void Quote_TakesSalePackage_OnlyWithLinesIndexFeature()
    {
        WithFeature();
        using var doc = JsonDocument.Parse(Cart("pk-q", samePlainProduct: true));
        QuickCheckoutBody.TryBuildUnmerged(doc.RootElement, out _).Should().BeNull("без pos_lines_index пачку и штуки в ответе quote не различить");
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PosCheckoutSalePackage, ServerCapabilities.PosLinesIndex);
        var items = QuickCheckoutBody.TryBuildUnmerged(doc.RootElement, out var why);
        items.Should().NotBeNull(why);
        items!.Should().HaveCount(2);
        items[0]![QuickCheckoutBody.SalePackageField]!.GetValue<string>().Should().Be(PackageId);
        items[1]![QuickCheckoutBody.SalePackageField].Should().BeNull();
        items.ToJsonString().Should().NotContain("sale_package_id", "pos/quote/ sale_package_id не понимает");
    }

    /// <summary>2026-12-21 (проверка Fable Б-1): признака pos_checkout_sale_package сервер не завёл — штуки из пачки берут быстрый путь и quote по одному pos_lines_index;
    /// без признаков (старый сервер) — прежний старый путь.</summary>
    [Fact]
    public void OnlyLinesIndexFeature_PiecesGoTheQuickPath_AndIntoQuote()
    {
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PosLinesIndex);
        var cart = Cart("pk-li", samePlainProduct: true);
        var body = QuickCheckoutBody.TryBuild(cart, "cash", "1000", null, null, null, null, false, null, false, out var reason);
        body.Should().NotBeNull(reason);
        body!["items"]!.AsArray().Count(i => i![QuickCheckoutBody.SalePackageField] is not null).Should().Be(1);
        using var doc = JsonDocument.Parse(cart);
        QuickCheckoutBody.TryBuildUnmerged(doc.RootElement, out var why).Should().NotBeNull(why);

        ServerCapabilities.SetFeaturesForTests();
        QuickCheckoutBody.TryBuild(cart, "cash", "1000", null, null, null, null, false, null, false, out _).Should().BeNull("старый сервер — старый путь, как раньше");
        QuickCheckoutBody.TryBuildUnmerged(doc.RootElement, out _).Should().BeNull();
    }

    /// <summary>П. 3: оптовая штука из пачки сохраняет price_override; итог тела = итог окна.</summary>
    [Fact]
    public void WholesalePieceFromPack_KeepsPriceOverride()
    {
        WithFeature();
        var cart = Cart("pk-opt", wholesale: true);
        var body = Body(cart)!;
        var piece = body["items"]!.AsArray().Select(n => n!.AsObject()).Single(i => i[QuickCheckoutBody.SalePackageField] is not null);
        piece["price_override"]!.GetValue<bool>().Should().BeTrue("опт — цена намеренная");
        QuickCheckoutBody.ComputeTotal(body).Should().BeApproximately(WindowTotal(cart), 0.001);
    }

    /// <summary>П. 1: ключ чека с пачкой уже мог уйти с sale_package, а признака сейчас нет (не загружен) — старым путём не шлём (иначе вторая продажа), чек ждёт.</summary>
    [Fact]
    public async Task Replay_KeyMaybeSentWithPack_NoFeature_DoesNotGoTheOldPath_NorNewKey()
    {
        var name = "pk-rep-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        var entry = new OfflineSaleEntry
        {
            PaymentMethod = "cash", CashReceived = "1000", CartJson = Cart(name), QuickCheckoutAttempted = true, CreatedAt = DateTimeOffset.Now.AddMinutes(-2),
        };
        OfflineDatabase.Append(entry);
        _fake.Json("POST", "/api/main/pos/sales/start/", 200, "{\"id\":\"" + Guid.NewGuid() + "\",\"status\":\"open\",\"items\":[]}");
        var api = await LoggedInAsync(_fake);
        ServerCapabilities.SetFeaturesForTests();
        var sync = new SyncService(new SalesApiService(api), System.Reflection.DispatchProxy.Create<IAuthApiService, NurMarketKassa.Tests.ServerAnswers2811.CheckoutIdempotencyTests.AuthOnlineStub>(), null!, null!, null!, null!);
        try
        {
            try { await sync.ProbeNowAsync(); await sync.TriggerSyncNowAsync(); }
            catch (Exception) { /* у подставных служб нет каталога и т. п. — важен итог по чеку */ }
        }
        finally
        {
            sync.Dispose();
        }

        Requests(_fake, "POST", "/api/main/pos/sales/start/").Should().BeEmpty("старый путь после возможно ушедшего ключа — вторая продажа");
        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().BeEmpty("без признака тело с sale_package не шлём");
        var held = OfflinePendingSalesStore.TryGetById(entry.Id)!;
        held.CheckoutCompleted.Should().BeFalse();
        held.ReplayDeferrals.Should().BeGreaterThan(0, "чек ждёт признак сервера");
    }
}
