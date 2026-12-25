using System.Net.Http;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Finance;
using NurMarketKassa.Tests.Infrastructure;

namespace NurMarketKassa.Tests.Modules;

/// <summary>2026-12-25 (модуль «Касса Плюс», признак finance_transfers): переводы между кассами — тело и ключ повтора, replayed, разбор 409 insufficient_funds / 400 shift_required /
/// 409 shift_closed, сеть = исход неизвестен (тот же ключ), права кассира (только из своей смены в сейф), без модуля или признака — кнопки нет. Заглушка WireMock, без боевого сервера.</summary>
[Collection("ServerAddonsStatic")]
public sealed class CashTransfersTests : IDisposable
{
    private const string Root = "/api/construction/cashboxes/transfers/";
    private readonly FakeNurCrmServer _server = new();
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;

    public CashTransfersTests()
    {
        UserPreferences.Instance.Language = AppLanguage.Russian;
        CashTransferFeature.ForTests = null;
        FuncModules.SetForTests(null);
        CompanyModules.SetForTests(null);
        FuncModuleAccess.AppVersionOverride = new Version(1, 18, 15);
    }

    public void Dispose()
    {
        UserPreferences.Instance.Language = _oldLanguage;
        CashTransferFeature.ForTests = null;
        FuncModules.Reset();
        CompanyModules.SetForTests(null);
        FuncModuleAccess.AppVersionOverride = null;
        ServerCapabilities.ResetMemoryForTests();
        _server.Dispose();
    }

    private async Task<CashTransfersApi> MakeAsync()
    {
        _server.StubLogin();
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = _server.Url });
        await api.LoginAsync("owner@test.kg", "12345678");
        return new CashTransfersApi(api);
    }

    private IEnumerable<WireMock.Logging.ILogEntry> Hits(string path, string method) =>
        _server.Server.LogEntries.Where(e => e.RequestMessage.Path == path && e.RequestMessage.Method == method);

    private static readonly CashTransferRequest Req = new("cb-1", "safe-1", 1500.5m, " инкассация ");

    // ── Тело и ключ ─────────────────────────────────────────────────────────────

    [Fact]
    public void Body_HasServerFieldsOnly_AmountWithDot()
    {
        var body = CashTransferBody.Build(Req);
        body.Keys.Should().BeEquivalentTo("from_cashbox", "to_cashbox", "amount", "comment");
        body["amount"].Should().Be("1500.50");
        body["comment"].Should().Be("инкассация");

        var full = CashTransferBody.Build(Req with { FromShift = "sh-1", ToShift = "sh-2", AllowNegative = true });
        full["from_shift"].Should().Be("sh-1");
        full["to_shift"].Should().Be("sh-2");
        full["allow_negative"].Should().Be(true);
    }

    [Fact]
    public async Task Create_SendsIdempotencyKeyAndBody_SameKeyOnRepeat_ReplayedParsed()
    {
        _server.Json("POST", Root, 201, "{\"id\":\"t-1\",\"from_cashbox\":\"cb-1\",\"to_cashbox\":\"safe-1\",\"amount\":\"1500.50\",\"comment\":\"инкассация\"}");
        var api = await MakeAsync();

        var first = await api.CreateAsync(Req, "key-window-1");
        first.Replayed.Should().BeFalse();
        first.Transfer!.Id.Should().Be("t-1");
        first.Transfer.Amount.Should().Be(1500.50m);

        _server.Server.ResetMappings();
        _server.StubLogin();
        _server.Json("POST", Root, 200, "{\"id\":\"t-1\",\"amount\":\"1500.50\",\"replayed\":true}");
        var again = await api.CreateAsync(Req, "key-window-1");
        again.Replayed.Should().BeTrue("повтор тем же ключом — сервер вернул прежний перевод");

        var hits = Hits(Root, "POST").ToList();
        hits.Should().HaveCount(2);
        hits.Select(h => h.RequestMessage.Headers!["Idempotency-Key"].ToString()).Should().AllBe("key-window-1", "один ключ на окно, без второго «денежного» ключа");
        hits[0].RequestMessage.Body.Should().Contain("\"from_cashbox\":\"cb-1\"").And.Contain("\"to_cashbox\":\"safe-1\"").And.Contain("\"amount\":\"1500.50\"").And.NotContain("allow_negative");
        await FluentActions.Awaiting(() => api.CreateAsync(Req, " ")).Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public void Attempt_KeepsKeyUntilRejected_LocksOnUnknown()
    {
        var n = 0;
        var a = new CashTransferAttempt(() => "k" + ++n);
        a.Key.Should().Be("k1");
        a.OnSent(Req);
        a.OnUnknown();
        a.Locked.Should().BeTrue();
        a.Key.Should().Be("k1", "ответа нет — повтор тем же ключом");
        a.Pending.Should().Be(Req);
        a.OnRejected();
        a.Locked.Should().BeFalse();
        a.Key.Should().Be("k2", "отказ по существу — ничего не проведено, следующая попытка новым ключом");
        a.OnSuccess();
        a.Done.Should().BeTrue();
    }

    // ── Отказы ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Insufficient409_ParsedWithAvailable_AndAskTextHasAmount()
    {
        _server.Json("POST", Root, 409, "{\"code\":\"insufficient_funds\",\"detail\":\"Недостаточно средств\",\"available\":\"700.00\"}");
        var api = await MakeAsync();
        var ex = (await FluentActions.Awaiting(() => api.CreateAsync(Req, "k")).Should().ThrowAsync<ApiException>()).Which;
        var e = CashTransferError.Classify(ex);
        e.Kind.Should().Be(CashTransferErrorKind.InsufficientFunds);
        e.Available.Should().Be(700m);
        e.OutcomeUnknown.Should().BeFalse();
        CashTransferText.InsufficientAsk(e.Available).Should().Contain("700,00").And.Contain("Перевести всё равно?");
        CashTransferBody.Build(Req with { AllowNegative = true })["allow_negative"].Should().Be(true);
    }

    [Fact]
    public async Task ShiftRequired400_ParsedWithSideAndShifts()
    {
        _server.Json("POST", Root, 400, "{\"code\":\"shift_required\",\"field\":\"to_shift\",\"shifts\":[{\"id\":\"s1\",\"cashbox\":\"safe-1\",\"cashier_display\":\"Айгуль\",\"opened_at\":\"2026-12-25T09:00:00+06:00\"},{\"id\":\"s2\",\"cashbox\":\"safe-1\",\"cashier_display\":\"Бакыт\"}]}");
        var api = await MakeAsync();
        var ex = (await FluentActions.Awaiting(() => api.CreateAsync(Req, "k")).Should().ThrowAsync<ApiException>()).Which;
        var e = CashTransferError.Classify(ex);
        e.Kind.Should().Be(CashTransferErrorKind.ShiftRequired);
        e.ShiftSide.Should().Be("to_shift");
        e.Shifts.Select(s => s.Id).Should().Equal("s1", "s2");
        e.Shifts[0].Label.Should().Contain("Айгуль");
        CashTransferText.PickShift("to_shift").Should().Contain("«Куда»");
    }

    [Fact]
    public void ShiftRequired_WithoutDetails_SideUnknown_NoShifts()
    {
        var e = CashTransferError.Classify(new ApiException("x", 400, JsonDocument.Parse("{\"code\":\"shift_required\"}").RootElement.Clone()));
        e.Kind.Should().Be(CashTransferErrorKind.ShiftRequired);
        e.ShiftSide.Should().BeNull();
        e.Shifts.Should().BeEmpty("окно само возьмёт открытые смены кассы");
        CashTransferError.Classify(new ApiException("x", 400, JsonDocument.Parse("{\"code\":\"shift_required\",\"from_shift\":[\"нужна смена\"]}").RootElement.Clone()))
            .ShiftSide.Should().Be("from_shift");
    }

    [Fact]
    public async Task Void_PostsReasonToVoidPath_ShiftClosed409_OffersReverse()
    {
        _server.Json("POST", Root + "t-9/void/", 409, "{\"code\":\"shift_closed\",\"detail\":\"Смена закрыта\"}");
        var api = await MakeAsync();
        var ex = (await FluentActions.Awaiting(() => api.VoidAsync("t-9", " ошибся кассой ")).Should().ThrowAsync<ApiException>()).Which;
        CashTransferError.Classify(ex).Kind.Should().Be(CashTransferErrorKind.ShiftClosed);
        CashTransferText.ErrorText(CashTransferError.Classify(ex)).Should().Contain("обратный перевод");
        JsonDocument.Parse(Hits(Root + "t-9/void/", "POST").Single().RequestMessage.Body!).RootElement.GetProperty("reason").GetString().Should().Be("ошибся кассой");
    }

    [Fact]
    public void NetworkAnd5xx_AreUnknownOutcome_ForbiddenIsNoRights()
    {
        CashTransferError.Classify(new HttpRequestException("down")).OutcomeUnknown.Should().BeTrue();
        CashTransferError.Classify(new TaskCanceledException()).OutcomeUnknown.Should().BeTrue();
        CashTransferError.Classify(new ApiException("x", 502)).OutcomeUnknown.Should().BeTrue();
        CashTransferError.Classify(new ApiException("x", 403, JsonDocument.Parse("{\"code\":\"forbidden\"}").RootElement.Clone())).Kind.Should().Be(CashTransferErrorKind.NoRights);
        CashTransferText.ErrorText(CashTransferError.Classify(new HttpRequestException("down"))).Should().Contain("Повторить отправку");
    }

    // ── История ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task List_SendsFilters_ParsesRowsAndVoided()
    {
        _server.Json("GET", Root, 200, "{\"results\":[{\"id\":\"t-1\",\"from_cashbox\":{\"id\":\"cb-1\",\"name\":\"Касса 1\"},\"to_cashbox\":\"safe-1\",\"to_cashbox_name\":\"Сейф\",\"amount\":\"500.00\",\"created_at\":\"2026-12-25T10:00:00+06:00\",\"user_display\":\"Айгуль\"},"
            + "{\"id\":\"t-2\",\"from_cashbox\":\"safe-1\",\"to_cashbox\":\"cb-1\",\"amount\":100,\"status\":\"voided\",\"void_reason\":\"ошибка\"}],\"next\":\"http://x/?page=2\"}");
        var api = await MakeAsync();
        var page = await api.ListAsync(new CashTransferFilter(new DateTime(2026, 12, 19), new DateTime(2026, 12, 25), "cb-1"));
        page.HasMore.Should().BeTrue();
        page.Rows.Should().HaveCount(2);
        page.Rows[0].FromName.Should().Be("Касса 1");
        page.Rows[0].ToName.Should().Be("Сейф");
        page.Rows[0].Author.Should().Be("Айгуль");
        page.Rows[1].IsVoided.Should().BeTrue();
        page.Rows[1].Amount.Should().Be(100m);
        var q = Hits(Root, "GET").Single().RequestMessage.Query!;
        q["date_from"].Single().Should().Be("2026-12-19");
        q["date_to"].Single().Should().Be("2026-12-25");
        q["cashbox"].Single().Should().Be("cb-1");
    }

    // ── Права ───────────────────────────────────────────────────────────────────

    private static readonly IReadOnlyList<CashTransferCashbox> Boxes = new[]
    {
        new CashTransferCashbox("cb-1", "Касса 1", "pos_main", 1000m),
        new CashTransferCashbox("cb-2", "Касса 2", "pos_branch", 50m),
        new CashTransferCashbox("safe-1", "Сейф", "", null),
        new CashTransferCashbox("exp", "Прочие расходы", "expense_variable", null),
    };

    [Fact]
    public void Cashier_OnlyFromOwnShift_OnlyToSafe_OwnerAnywhere()
    {
        CashTransferRules.CashierTargets(Boxes).Select(b => b.Id).Should().Equal("safe-1");
        CashTransferRules.Check(false, "cb-1", "safe-1", Boxes, "cb-1", "sh-1").Should().BeNull();
        CashTransferRules.Check(false, "cb-1", "exp", Boxes, "cb-1", "sh-1").Should().Be(CashTransferText.CashierOnlySafe);
        CashTransferRules.Check(false, "cb-2", "safe-1", Boxes, "cb-1", "sh-1").Should().Be(CashTransferText.CashierOnlyOwnShift);
        CashTransferRules.Check(false, "cb-1", "safe-1", Boxes, "cb-1", null).Should().Be(CashTransferText.CashierNeedsShift);
        CashTransferRules.Check(true, "cb-2", "exp", Boxes, null, null).Should().BeNull("владелец и админ — между любыми кассами");
        CashTransferRules.Check(true, "cb-1", "cb-1", Boxes, null, null).Should().Be(CashTransferText.SameCashbox);

        var t = new CashTransfer("t", "cb-1", "", "safe-1", "", 10m, "", null, "", false, "", null);
        CashTransferRules.CanVoid(true, t).Should().BeTrue();
        CashTransferRules.CanVoid(false, t).Should().BeFalse("кассир не отменяет");
        CashTransferRules.CanVoid(true, t with { IsVoided = true }).Should().BeFalse();
        CashTransferRules.CanVoid(true, t with { CanVoid = false }).Should().BeFalse("сервер сказал can_void=false");
    }

    // ── Модуль и признак ────────────────────────────────────────────────────────

    private static void KassaPlus(bool enabled) =>
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(JsonDocument.Parse(
            "{\"plan\":\"standard\",\"items\":[{\"id\":\"kassa_plus\",\"enabled\":" + (enabled ? "true" : "false") + ",\"source\":\"added\",\"monthly\":\"200.00\"}]}").RootElement));

    [Fact]
    public void NoModuleOrNoServerFeature_NoButton()
    {
        CashTransferFeature.Decide(false, true).Should().BeFalse();
        CashTransferFeature.Decide(true, false).Should().BeFalse();
        CashTransferFeature.Decide(true, true).Should().BeTrue();

        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.FinanceTransfers);
        KassaPlus(enabled: false);
        CashTransferFeature.IsAvailable.Should().BeFalse("модуль «Касса Плюс» не подключён");
        KassaPlus(enabled: true);
        CashTransferFeature.IsAvailable.Should().BeTrue();
        ServerCapabilities.SetFeaturesForTests();
        CashTransferFeature.IsAvailable.Should().BeFalse("сервер не объявил finance_transfers");
    }
}
