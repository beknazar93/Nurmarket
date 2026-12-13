using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.Tests.Wave1;

namespace NurMarketKassa.Tests.Coupons;

/// <summary>2026-12-10 (ответ Умара 10.12: купоны на сервере в бою): API купонов на заглушке WireMock — проверка при скане (ok и все коды отказа 404/409/429), выпуск (тело запроса, полный код
/// только в ответе), список, блокировка, статус клиента; тело продажи с promo_code (скидка на чек из тела убрана, expected_total включает скидку купона); сообщение о скидке из order_discounts.</summary>
[Collection("UserPreferences")]
public sealed class CouponServerTests : IDisposable
{
    private readonly FakeNurCrmServer _server = new();
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;

    public CouponServerTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose()
    {
        UserPreferences.Instance.Language = _oldLanguage;
        _server.Dispose();
    }

    private async Task<CouponsApi> MakeAsync()
    {
        _server.StubLogin();
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = _server.Url });
        await api.LoginAsync("owner@test.kg", "12345678");
        return new CouponsApi(api);
    }

    private IEnumerable<WireMock.Logging.ILogEntry> Hits(string pathPart, string method) =>
        _server.Server.LogEntries.Where(e => e.RequestMessage.Path.Contains(pathPart, StringComparison.OrdinalIgnoreCase) && e.RequestMessage.Method == method);

    [Fact]
    public async Task Check_Ok_ParsesDiscountUsesAndClient_AndSendsClientInQuery()
    {
        var api = await MakeAsync();
        _server.Json("GET", "/api/main/pos/coupons/NMC7K2M9XQ4HA/", 200,
            """{"ok":true,"kind":"percent","value":"10.00","uses_left":6,"uses_total":7,"ends_at":"2027-01-09T00:00:00Z","min_receipt":"500.00","client":{"id":"c-1","name":"Айгуль Т."}}""");

        var check = await api.CheckAsync("NMC7K2M9XQ4HA", "c-1");

        check.Ok.Should().BeTrue();
        (check.Kind, check.Value, check.UsesLeft, check.UsesTotal, check.MinReceipt).Should().Be(("percent", 10m, 6, 7, 500m));
        check.ClientId.Should().Be("c-1");
        check.ClientName.Should().Be("Айгуль Т.");
        check.EndsAt.Should().Be(new DateTimeOffset(2027, 1, 9, 0, 0, 0, TimeSpan.Zero));
        Hits("/pos/coupons/", "GET").Single().RequestMessage.Query!["client"].Should().Equal("c-1");
    }

    [Theory]
    [InlineData(409, "coupon_blocked", "заблокирован")]
    [InlineData(409, "coupon_expired", "истёк")]
    [InlineData(409, "coupon_exhausted", "использованы")]
    [InlineData(409, "coupon_not_started", "ещё не началс")]
    [InlineData(409, "coupon_wrong_client", "другого клиента")]
    [InlineData(409, "coupon_min_receipt", "минимальн")]
    [InlineData(404, "coupon_not_found", "не найден")]
    [InlineData(429, "coupon_too_many_attempts", "Подождите")]
    public async Task Check_ErrorCodes_BecomeRefusalWithCashierMessage(int status, string code, string word)
    {
        var api = await MakeAsync();
        _server.Json("GET", "/api/main/pos/coupons/NMC7K2M9XQ4HA/", status, "{\"code\":\"" + code + "\",\"detail\":\"x\"}");

        var check = await api.CheckAsync("NMC7K2M9XQ4HA", null);

        check.Ok.Should().BeFalse();
        check.Reason.Should().Be(code);
        CouponsApi.MessageFor(check.Reason, check.Detail).Should().Contain(word);
    }

    [Theory]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Turkish)]
    [InlineData(AppLanguage.Uzbek)]
    public void Messages_AreFilledInAllLanguages(AppLanguage lang)
    {
        UserPreferences.Instance.Language = lang;
        foreach (var code in new[] { "coupon_not_found", "coupon_blocked", "coupon_not_started", "coupon_expired", "coupon_exhausted", "coupon_wrong_client", "coupon_min_receipt", "coupon_too_many_attempts", null })
            CouponsApi.MessageFor(code).Should().NotBeNullOrWhiteSpace(code);
    }

    [Fact]
    public async Task Issue_SendsServerFields_AndReturnsFullCodeOnlyFromThisResponse()
    {
        var api = await MakeAsync();
        _server.Json("POST", "/api/main/promo-codes/issue-coupons/", 201,
            """[{"id":"k-1","code":"NMC7K2M9XQ4HA","code_mask":"…HA","kind":"percent","value":"10.00","max_uses_total":7,"used_total":0,"status":"active","client":{"id":"c-1","name":"Айгуль Т.","phone":"+996700111222"},"visit_status":"regular"}]""");

        var issued = await api.IssueAsync(true, 10m, 7, new DateTimeOffset(2027, 1, 9, 0, 0, 0, TimeSpan.Zero), 500m, "c-1", true, "regular", 1, "key-1");

        issued.Should().ContainSingle();
        issued[0].Code.Should().Be("NMC7K2M9XQ4HA");
        issued[0].Mask.Should().Be("…HA");
        CouponsWindowRecord(issued[0]).Should().BeTrue();
        var entry = Hits("issue-coupons", "POST").Single();
        var body = (JsonObject)JsonNode.Parse(entry.RequestMessage.Body!)!;
        (body["kind"]!.ToString(), body["value"]!.ToString(), body["max_uses_total"]!.ToString(), body["client"]!.ToString(), body["personal"]!.ToString(), body["min_receipt"]!.ToString(), body["visit_status"]!.ToString())
            .Should().Be(("percent", "10.00", "7", "c-1", "true", "500.00", "regular"));
        body["ends_at"]!.ToString().Should().StartWith("2027-01-09T00:00:00");
        ScenarioSupport.Header(entry, "Idempotency-Key").Should().Be("key-1");
    }

    private static bool CouponsWindowRecord(ServerCoupon c) => c.ClientName == "Айгуль Т." && c.VisitStatus == "regular" && c.MaxUses == 7;

    [Fact]
    public async Task List_ParsesResultsWrapper_AndStatus_AndBlockUnblockPostToServer()
    {
        var api = await MakeAsync();
        _server.Json("GET", "/api/main/promo-codes/", 200,
            """{"results":[{"id":"k-1","code_mask":"…HA","kind":"amount","value":"150.00","max_uses_total":12,"uses_left":9,"status":"blocked"},{"id":"k-2","code_mask":"…ZZ","kind":"percent","value":"5","max_uses_total":24,"used_total":24,"status":"exhausted"}]}""");
        _server.Json("POST", "/api/main/promo-codes/k-1/block/", 200, "{}");
        _server.Json("POST", "/api/main/promo-codes/k-1/unblock/", 200, "{}");

        var list = await api.ListAsync("blocked");

        list.Should().HaveCount(2);
        (list[0].Kind, list[0].Used, CouponsApi.StatusOf(list[0])).Should().Be(("amount", 3, "blocked"));
        (list[1].Used, CouponsApi.StatusOf(list[1])).Should().Be((24, "exhausted"));
        Hits("/api/main/promo-codes/", "GET").Single().RequestMessage.Query!["status"].Should().Equal("blocked");
        await api.BlockAsync("k-1");
        await api.UnblockAsync("k-1");
        Hits("/k-1/block/", "POST").Should().ContainSingle();
        Hits("/k-1/unblock/", "POST").Should().ContainSingle();
    }

    [Fact]
    public async Task ClientStats_ReadsVisitStatusFromServer_AndManualMarkGoesWithLock()
    {
        var api = await MakeAsync();
        _server.Json("GET", "/api/main/clients/c-1/stats/", 200, """{"receipts_90d":14,"visit_status":"lover","visit_status_locked":true}""");
        _server.Json("PATCH", "/api/main/clients/c-1/", 200, "{}");

        var stats = await api.ClientStatsAsync("c-1");
        stats.Should().NotBeNull();
        (stats!.Value.Level, stats.Value.Receipts, stats.Value.Locked).Should().Be((VisitLevel.Casual, 14, true));
        CouponsApi.ServerLevel("regular").Should().Be(VisitLevel.Regular);
        CouponsApi.ServerLevel("vip").Should().Be(VisitLevel.Vip);

        await api.SetClientStatusAsync("c-1", VisitLevel.Vip);
        var body = (JsonObject)JsonNode.Parse(Hits("/api/main/clients/c-1/", "PATCH").Single().RequestMessage.Body!)!;
        (body["visit_status"]!.ToString(), body["visit_status_locked"]!.ToString()).Should().Be(("vip", "true"));
        await api.SetClientStatusAsync("c-1", VisitLevel.None);
        var last = (JsonObject)JsonNode.Parse(Hits("/api/main/clients/c-1/", "PATCH").Last().RequestMessage.Body!)!;
        last["visit_status_locked"]!.ToString().Should().Be("false");
    }

    // ── тело продажи ─────────────────────────────────────────────────────────

    [Fact]
    public void CheckoutBody_WithPromoCode_SendsCodeInsteadOfReceiptDiscount_AndExpectedTotalKeepsTheDiscount()
    {
        var cart = JsonNode.Parse(ScenarioSupport.CartJson([("Товар", 2, 100, 0)]))!.AsObject();
        cart["order_discount_percent"] = 10;
        cart["promo_code"] = "NMC7K2M9XQ4HA";
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PosQuote);
        JsonObject? body;
        string? reason;
        try
        {
            body = QuickCheckoutBody.TryBuild(cart.ToJsonString(), "cash", "180.00", null, null, Guid.NewGuid().ToString(), null, false, null, false, out reason);
        }
        finally
        {
            ServerCapabilities.SetFeaturesForTests();
        }

        body.Should().NotBeNull(reason);
        body!["promo_code"]!.ToString().Should().Be("NMC7K2M9XQ4HA");
        body.ContainsKey("order_discount_percent").Should().BeFalse("скидку купона считает сервер");
        body.ContainsKey("order_discount_total").Should().BeFalse();
        body[QuickCheckoutBody.ExpectedTotalField]!.ToString().Should().Be("180.00", "200 − 10 % — сверка итога уже со скидкой купона");
    }

    [Fact]
    public void CheckoutBody_WithoutPromoCode_KeepsManualDiscount_AsBefore()
    {
        var cart = JsonNode.Parse(ScenarioSupport.CartJson([("Товар", 2, 100, 0)], 10))!.AsObject();
        var body = QuickCheckoutBody.TryBuild(cart.ToJsonString(), "cash", "180.00", null, null, Guid.NewGuid().ToString(), null, false, null, false, out var reason);
        body.Should().NotBeNull(reason);
        body!.ContainsKey("promo_code").Should().BeFalse();
        body["order_discount_percent"]!.ToString().Should().Be("10.00");
    }

    [Fact]
    public void ServerCouponNote_ReadsOrderDiscounts_FromCheckoutResponse()
    {
        using var doc = JsonDocument.Parse("""{"id":"s-1","order_discounts":[{"kind":"manual","amount":"5.00"},{"kind":"coupon","code_mask":"…HA","amount":"20.00","uses_left":6}]}""");
        var result = NurMarketKassa.Core.Contracts.PosCheckoutResult.Succeeded(180, "{}", doc.RootElement.Clone());
        var note = NurMarketKassa.ViewModels.Main.BasketPanelViewModel.ServerCouponNote(result);
        note.Should().Contain("…HA").And.Contain("20").And.Contain("6");
        NurMarketKassa.ViewModels.Main.BasketPanelViewModel.ServerCouponNote(NurMarketKassa.Core.Contracts.PosCheckoutResult.Succeeded(1, "{}")).Should().BeNull();
    }
}
