using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Billing;
using NurMarketKassa.Tests.Infrastructure;

namespace NurMarketKassa.Tests.Billing;

/// <summary>2026-12-13 (ответ Умара 13.12: оплата платного модуля по ELQR, «Старт» и «Своё»): расчёт без счёта (preview), счёт kind=modules с Idempotency-Key, статус как у подписки,
/// коды 409 (module_no_payment / module_already_active / subscription_inactive / module_unknown), 402 payment_required с полем pay и без него (старый сервер), счета модулей не путаются с подпиской.
/// Заглушка WireMock (настоящий сервер не вызывается). Запускать только через tools/qa/test-safe.ps1.</summary>
[Collection("UserPreferences")]
public sealed class BillingModulePayTests : IDisposable
{
    private const string PreviewJson = """
        {"days":16,"until":"2026-12-29","subtotal":"53.00","bank_fee":"30.00","amount":"83.00",
         "lines":[{"title":"Модуль «Купоны», 16 дн.","amount":"53.00"},{"title":"Комиссия банка — 30 сом","amount":"30.00"}],
         "notice":"Деньги не возвращаются. Дальше цена модуля входит в абонплату."}
        """;

    private const string ModuleInvoiceJson = """
        {"invoice_id":"inv-m1","kind":"modules","modules":["coupons"],"status":"pending","test_mode":true,"subtotal":"53.00","bank_fee":"30.00","amount":"83.00",
         "lines":[{"title":"Модуль «Купоны», 16 дн.","amount":"53.00"},{"title":"Комиссия банка — 30 сом","amount":"30.00"}],
         "qr_image":"iVBORw0KGgo=","qr_link":"https://qr.example/pay/SECRET","notice":"Деньги не возвращаются.","expires_at":"2026-12-13T20:20:00+06:00","created_at":"2026-12-13T20:00:00+06:00"}
        """;

    private readonly FakeNurCrmServer _server = new();
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;

    public BillingModulePayTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose()
    {
        UserPreferences.Instance.Language = _oldLanguage;
        _server.Dispose();
    }

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private async Task<BillingApi> MakeAsync()
    {
        _server.StubLogin();
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = _server.Url });
        await api.LoginAsync("owner@test.kg", "12345678");
        return new BillingApi(api);
    }

    private IEnumerable<WireMock.Logging.ILogEntry> Posts() => _server.Server.LogEntries.Where(e => e.RequestMessage.Path == "/api/users/billing/invoices/" && e.RequestMessage.Method == "POST");

    private static ApiException Api(int status, string json) => new("x", status, J(json));

    // ── Разбор ───────────────────────────────────────────────────────────────────

    [Fact]
    public void Preview_IsParsed_DaysUntilAmountsLinesAndNotice()
    {
        var p = BillingParser.ParseModulePreview(J(PreviewJson));
        p.Days.Should().Be(16);
        p.Until!.Value.Date.Should().Be(new DateTime(2026, 12, 29));
        p.Subtotal.Should().Be(53m);
        p.BankFee.Should().Be(30m);
        p.Amount.Should().Be(83m);
        p.Lines.Select(l => l.Title).Should().Equal("Модуль «Купоны», 16 дн.", "Комиссия банка — 30 сом");
        p.Notice.Should().Contain("не возвращаются");
    }

    [Fact]
    public void Preview_MissingFields_AreEmptyNotInvented()
    {
        var p = BillingParser.ParseModulePreview(J("{\"amount\":\"83.00\"}"));
        p.Amount.Should().Be(83m);
        p.Days.Should().Be(0);
        p.Until.Should().BeNull();
        p.Lines.Should().BeEmpty();
        p.Notice.Should().BeNull();
    }

    [Fact]
    public void Invoice_KindModules_IsRecognised_AndSubscriptionInvoiceIsNot()
    {
        var m = BillingParser.ParseInvoice(J(ModuleInvoiceJson));
        m.IsModules.Should().BeTrue();
        m.Modules.Should().Equal("coupons");
        m.Notice.Should().Contain("не возвращаются");
        m.AsExpired().IsModules.Should().BeTrue("копия «истёк» остаётся счётом модуля");

        BillingParser.ParseInvoice(J("{\"invoice_id\":\"s1\",\"status\":\"pending\",\"months\":3}")).IsModules.Should().BeFalse("старый сервер kind не шлёт — это подписка");
        BillingParser.ParseInvoice(J("{\"invoice_id\":\"s2\",\"kind\":\"subscription\",\"status\":\"pending\"}")).IsModules.Should().BeFalse();
        BillingParser.ParseInvoice(J("{\"invoice_id\":\"m2\",\"kind\":\"modules\",\"modules\":[{\"id\":\"coupons\"},{\"code\":\"x\"}],\"status\":\"paid\"}")).Modules.Should().Equal("coupons", "x");
    }

    // ── Запросы ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Preview_PostsKindModulesAndPreviewFlag_AndCreatesNoInvoice()
    {
        _server.Json("POST", "/api/users/billing/invoices/", 200, PreviewJson);
        var api = await MakeAsync();

        var p = await api.PreviewModulesAsync(new[] { "coupons" });

        p.Amount.Should().Be(83m);
        var hit = Posts().Single();
        hit.RequestMessage.Body.Should().Contain("\"kind\":\"modules\"").And.Contain("\"modules\":[\"coupons\"]").And.Contain("\"preview\":true");
    }

    [Fact]
    public async Task CreateModulesInvoice_SendsKeyAndBodyWithoutPreview_SameKeyOnRepeat_AndRequiresKey()
    {
        _server.Json("POST", "/api/users/billing/invoices/", 201, ModuleInvoiceJson);
        var api = await MakeAsync();

        var first = await api.CreateModulesInvoiceAsync(new[] { "coupons" }, "key-mod-1");
        await api.CreateModulesInvoiceAsync(new[] { "coupons" }, "key-mod-1");

        first.IsModules.Should().BeTrue();
        first.InvoiceId.Should().Be("inv-m1");
        var hits = Posts().ToList();
        hits.Should().HaveCount(2);
        hits.Select(h => h.RequestMessage.Headers!["Idempotency-Key"].ToString()).Should().AllBe("key-mod-1");
        hits[0].RequestMessage.Body.Should().Contain("\"kind\":\"modules\"").And.NotContain("preview");
        await FluentActions.Awaiting(() => api.CreateModulesInvoiceAsync(new[] { "coupons" }, " ")).Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task ModuleInvoice_Status_UsesTheSameInvoicePathAsSubscription()
    {
        _server.Json("GET", "/api/users/billing/invoices/inv-m1/", 200, "{\"invoice_id\":\"inv-m1\",\"kind\":\"modules\",\"status\":\"paid\"}");
        var api = await MakeAsync();
        var st = await api.GetInvoiceAsync("inv-m1");
        st.Status.Should().Be(BillingStatus.Paid);
        st.IsModules.Should().BeTrue();
    }

    // ── Ошибки ───────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("module_no_payment", BillingErrorKind.ModuleNoPayment)]
    [InlineData("module_already_active", BillingErrorKind.ModuleAlreadyActive)]
    [InlineData("subscription_inactive", BillingErrorKind.SubscriptionInactive)]
    [InlineData("module_unknown", BillingErrorKind.ModuleUnknown)]
    public void Conflict409_IsClassified_AndHasPlainWords(string code, BillingErrorKind expected)
    {
        var ex = Api(409, "{\"code\":\"" + code + "\"}");
        BillingApi.Classify(ex).Kind.Should().Be(expected);
        BillingApi.Describe(ex).Should().NotBeNullOrWhiteSpace().And.NotContain(code);
        BillingApi.IsOldServerForModules(ex).Should().BeFalse("409 с кодом — это ответ нового сервера");
    }

    [Theory]
    [InlineData(400, true)]
    [InlineData(404, true)]
    [InlineData(405, true)]
    [InlineData(409, false)]
    [InlineData(403, false)]
    [InlineData(500, false)]
    [InlineData(502, false)]
    public void OldServer_Is400Or404OnPreview_NotOtherErrors(int status, bool old) =>
        BillingApi.IsOldServerForModules(Api(status, "{\"detail\":\"x\"}")).Should().Be(old);

    [Fact]
    public void NoConnection_IsNotOldServer_AndIsNetworkKind()
    {
        var ex = new HttpRequestException("обрыв");
        BillingApi.IsOldServerForModules(ex).Should().BeFalse();
        BillingApi.Classify(ex).Kind.Should().Be(BillingErrorKind.Network);
    }

    // ── 402 payment_required с полем pay и без него ──────────────────────────────────

    [Fact]
    public void PaymentRequired402_WithPay_MarksOnlinePayment()
    {
        var r = CompanyModules.TryPaymentRequired(Api(402, """{"code":"payment_required","amount":"83.00","currency":"KGS","modules":["coupons"],"pay":{"amount":"83.00","days":16,"notice":"Деньги не возвращаются"}}"""));
        r!.Status.Should().Be(ModuleChangeStatus.PaymentRequired);
        r.Payment!.HasPay.Should().BeTrue();
        r.Payment.Amount.Should().Be(83m);
    }

    [Theory]
    [InlineData("""{"code":"payment_required","amount":"100.00","currency":"KGS","modules":["coupons"]}""")]
    [InlineData("""{"code":"payment_required","amount":"100.00","pay":null}""")]
    [InlineData("""{"code":"payment_required","pay":false}""")]
    public void PaymentRequired402_WithoutPay_StaysSupportPath(string body)
    {
        var r = CompanyModules.TryPaymentRequired(Api(402, body));
        r!.Status.Should().Be(ModuleChangeStatus.PaymentRequired);
        r.Payment!.HasPay.Should().BeFalse("старый сервер: оплата через поддержку, как раньше");
    }
}
