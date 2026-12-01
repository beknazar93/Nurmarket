using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using MediatR;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Infrastructure;
using WireMock;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Util;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.ServerAnswers2811;

/// <summary>2026-11-28 (ответы Умара 28.11, п. А): возврат покупателю передаёт shift_id открытой смены — иначе у возврата shift=null. Поле есть во всех четырёх POST pos/sales/{id}/return/
/// (обычный, весь чек, с причиной/«брак», с PIN-токеном), и только когда смена известна серверная: офлайн-смена («offline-shift-…»), пустая и непонятная — поля нет, тело прежнее.</summary>
[Collection("ServerFeatures")]
public sealed class ReturnsShiftIdTests : IDisposable
{
    private readonly FakeNurCrmServer _fake = new();
    private readonly string? _savedShift = PosApp.ActiveShiftId;

    public void Dispose()
    {
        PosApp.ActiveShiftId = _savedShift;
        _fake.Dispose();
    }

    private static PosRefundLineRequest Line() => new() { LineId = "si-1", Title = "Хлеб", Quantity = 1, OriginalQuantity = 1 };

    private async Task<SalesApiService> SalesAsync() => new(await LoggedInAsync(_fake));

    private JsonObject SentReturn() => BodyOf(Requests(_fake, "POST", "/return/").Should().ContainSingle().Subject);

    [Fact]
    public async Task ReturnByLines_CarriesOpenShiftId()
    {
        var shift = Guid.NewGuid().ToString();
        PosApp.ActiveShiftId = shift;
        await (await SalesAsync()).PosReturnSaleAsync("sale-1", [Line()]);

        var body = SentReturn();
        body["shift_id"]!.GetValue<string>().Should().Be(shift);
        body["items"]!.AsArray().Should().ContainSingle("состав возврата не менялся");
        body["idempotency_key"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task ReturnWholeReceipt_CarriesOpenShiftId_AndStillNoItems()
    {
        var shift = Guid.NewGuid().ToString();
        PosApp.ActiveShiftId = shift;
        await (await SalesAsync()).PosReturnWholeSaleAsync("sale-2", null);

        var body = SentReturn();
        body["shift_id"]!.GetValue<string>().Should().Be(shift);
        body.ContainsKey("items").Should().BeFalse("без items сервер возвращает весь чек");
    }

    [Fact]
    public async Task ReturnWithReasonAndDefect_CarriesOpenShiftId()
    {
        var shift = Guid.NewGuid().ToString();
        PosApp.ActiveShiftId = shift;
        await (await SalesAsync()).PosReturnWithDetailsAsync("sale-3", [Line()], "не подошёл", true);

        var body = SentReturn();
        body["shift_id"]!.GetValue<string>().Should().Be(shift);
        body["reason"]!.GetValue<string>().Should().Be("не подошёл");
        body["is_defect"]!.GetValue<bool>().Should().BeTrue();
    }

    [Fact]
    public async Task ReturnConfirmedByPin_CarriesOpenShiftId_AndConfirmToken()
    {
        var shift = Guid.NewGuid().ToString();
        PosApp.ActiveShiftId = shift;
        await (await SalesAsync()).PosReturnConfirmedAsync("sale-4", null, null, false, "key-4", "pin-token");

        var req = Requests(_fake, "POST", "/return/").Should().ContainSingle().Subject;
        BodyOf(req)["shift_id"]!.GetValue<string>().Should().Be(shift);
        Header(req, "X-Confirm-Token").Should().Be("pin-token");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("offline-shift-0123456789abcdef")]
    [InlineData("offline-closed-0123")]
    [InlineData("not-a-guid")]
    public async Task ReturnWithoutServerShift_DoesNotSendShiftId_BodyIsAsBefore(string? active)
    {
        PosApp.ActiveShiftId = active;
        await (await SalesAsync()).PosReturnSaleAsync("sale-5", [Line()]);

        var body = SentReturn();
        body.ContainsKey("shift_id").Should().BeFalse("смена неизвестна серверу — сервер выберет её сам, как раньше");
        body["cashbox_role"]!.GetValue<string>().Should().Be("pos_main");
    }
}

/// <summary>2026-11-28 (ответы Умара 28.11, п. Г): checkout с тем же Idempotency-Key. 409 <c>in_progress</c> + Retry-After: 1 — первый запрос ещё выполняется: повтор тем же ключом через секунду, не авария и не очередь сразу.
/// 409 <c>idempotency_conflict</c> — ключ уже занят запросом с другим телом: вслепую не повторяется, пишется в журнал; чек из очереди сверяется по ключу (проведён — закрыт, иначе «Требует проверки»).</summary>
[Collection("ServerFeatures")]
public sealed class CheckoutIdempotencyTests : IDisposable
{
    private readonly FakeNurCrmServer _fake = new();
    private readonly string _shiftId = Guid.NewGuid().ToString();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly List<string> _names = new();
    private readonly List<string> _entryIds = new();
    private int _posts;

    public CheckoutIdempotencyTests()
    {
        PosApp.ActiveShiftId = _shiftId;
        PosApp.AuthApi ??= Null<IAuthApiService>(); // запись очереди читает филиал (ActiveBranchId)
        ServerOutageMonitor.ResetForTests();
    }

    public void Dispose()
    {
        try
        {
            var ids = OfflinePendingSalesStore.LoadAll()
                .Where(e => _entryIds.Contains(e.Id) || _names.Any(n => e.CartJson.Contains(n, StringComparison.Ordinal))).Select(e => e.Id).ToList();
            OfflineDatabase.RemoveIds(ids);
        }
        catch (Exception) { }
        ServerOutageMonitor.ResetForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        _fake.Dispose();
    }

    private static ApiException Api(int status, string json, int? retryAfter = null) =>
        new("x", status, JsonDocument.Parse(json).RootElement.Clone()) { RetryAfterHeaderSeconds = retryAfter };

    // ───────────── распознавание ответов ─────────────

    [Theory]
    [InlineData(409, "{\"code\":\"in_progress\"}", true, false)]
    [InlineData(409, "{\"error\":\"in_progress\",\"detail\":\"Запрос с этим ключом ещё выполняется\"}", true, false)]
    [InlineData(409, "{\"detail\":\"idempotency: in_progress\"}", true, false)]
    [InlineData(409, "{\"code\":\"idempotency_conflict\",\"detail\":\"Тело запроса отличается\"}", false, true)]
    [InlineData(409, "{\"code\":\"price_changed\"}", false, false)]
    [InlineData(409, "{\"detail\":\"busy\"}", false, false)]
    [InlineData(400, "{\"code\":\"in_progress\"}", false, false)]
    [InlineData(429, "{\"code\":\"idempotency_conflict\"}", false, false)]
    public void Answers_AreRecognized_OnlyOn409(int status, string json, bool inProgress, bool conflict)
    {
        var ex = Api(status, json);
        CheckoutIdempotency.IsInProgress(ex).Should().Be(inProgress);
        CheckoutIdempotency.IsConflict(ex).Should().Be(conflict);
        CheckoutIdempotency.IsIdempotency409(ex).Should().Be(inProgress || conflict);
    }

    [Fact]
    public void Answers_NullAndOtherExceptions_AreNotRecognized()
    {
        CheckoutIdempotency.IsInProgress(null).Should().BeFalse();
        CheckoutIdempotency.IsConflict(new InvalidOperationException("in_progress")).Should().BeFalse();
        CheckoutIdempotency.IsIdempotency409(new ApiException("409 без тела", 409)).Should().BeFalse("409 без кода остаётся «временным», как раньше");
    }

    [Theory]
    [InlineData(1, "{}", 1)]
    [InlineData(null, "{}", 1)]
    [InlineData(0, "{}", 1)]
    [InlineData(null, "{\"code\":\"in_progress\",\"retry_after\":2}", 2)]
    [InlineData(3, "{\"code\":\"in_progress\"}", 3)]
    [InlineData(60, "{\"code\":\"in_progress\"}", 5)]
    public void InProgressWait_IsRetryAfter_OneSecondByDefault_AndCapped(int? header, string json, int expectedSeconds)
    {
        CheckoutIdempotency.InProgressWait(Api(409, json, header)).Should().Be(TimeSpan.FromSeconds(expectedSeconds));
    }

    // ───────────── заголовок Retry-After доходит до исключения ─────────────

    private void StubCheckout(Func<int, (int Status, string Body, int? RetryAfter)> next) =>
        _fake.Server.Given(Request.Create().WithPath("/api/main/pos/checkout/").UsingMethod("POST")).RespondWith(Response.Create().WithCallback(_ =>
        {
            var n = Interlocked.Increment(ref _posts);
            var (status, body, retryAfter) = next(n);
            var message = new ResponseMessage { StatusCode = status, BodyData = new BodyData { DetectedBodyType = WireMock.Types.BodyType.String, BodyAsString = body } };
            message.AddHeader("Content-Type", "application/json");
            if (retryAfter is { } seconds)
                message.AddHeader("Retry-After", seconds.ToString());
            return message;
        }));

    private const string InProgressBody = "{\"code\":\"in_progress\",\"detail\":\"Запрос с этим Idempotency-Key ещё выполняется\"}";

    [Fact]
    public async Task RetryAfterHeader_ReachesTheException()
    {
        StubCheckout(_ => (409, InProgressBody, 1));
        var sales = new SalesApiService(await LoggedInAsync(_fake));
        var body = new JsonObject { ["items"] = new JsonArray(new JsonObject { ["product_id"] = Guid.NewGuid().ToString(), ["quantity"] = 1, ["unit_price"] = 10.0 }) };

        var act = async () => await sales.PosQuickCheckoutAsync(body, Guid.NewGuid().ToString("N"), TimeSpan.FromSeconds(10), strictPrice: false);
        var ex = (await act.Should().ThrowAsync<ApiException>()).Which;

        ex.StatusCode.Should().Be(409);
        ex.RetryAfterHeaderSeconds.Should().Be(1, "заголовок Retry-After: 1 сохранён в исключении");
        CheckoutIdempotency.IsInProgress(ex).Should().BeTrue();
        CheckoutIdempotency.InProgressWait(ex).Should().Be(TimeSpan.FromSeconds(1));
    }

    // ───────────── оплата: in_progress ─────────────

    private async Task<PosCheckoutService> ServiceAsync(string cartJson)
    {
        var api = await LoggedInAsync(_fake);
        return new PosCheckoutService(MakeCart(cartJson), new SalesApiService(api), new ShiftApiService(api),
            Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
    }

    private static PosCheckoutRequest Pay(double total) =>
        new() { PaymentMethod = "cash", CashReceived = total.ToString("0", System.Globalization.CultureInfo.InvariantCulture), PrintReceipt = false, ExpectedTotal = total };

    [Fact]
    public async Task InProgress_ThenOk_GoesToQueueAtOnce_SameKey_NoOutage()
    {
        // 2026-12-03 (оплата не ждёт сервер): раньше первый «ещё выполняется» повторялся тем же ключом после Retry-After (кассир ждал секунду+); теперь чек сразу встаёт в очередь с тем же ключом,
        // досылка повторит через Retry-After сама (Replay_InProgress_* ниже).
        StubCheckout(n => n == 1 ? (409, InProgressBody, 1) : (201, "{\"id\":\"sale-71\",\"number\":71,\"status\":\"paid\",\"total\":\"30.00\"}", null));
        var name = "bread-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));

        var watch = Stopwatch.StartNew();
        var result = await service.CheckoutAsync(Pay(30));
        watch.Stop();

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.SavedOffline.Should().BeTrue("«ещё выполняется» — чек сразу в очередь с тем же ключом, без ожидания Retry-After");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1.5), "пауза Retry-After на пути кассира не ждётся");
        var posts = Requests(_fake, "POST", "/api/main/pos/checkout/");
        posts.Should().HaveCount(1);
        var entry = OfflinePendingSalesStore.LoadAll().Single(e => e.CartJson.Contains(name, StringComparison.Ordinal));
        entry.Id.Should().Be(Header(posts[0], "Idempotency-Key"), "очередь досылает тем же ключом — второй продажи не будет");
        ServerOutageMonitor.IsOutage.Should().BeFalse("сервер жив: он ответил, что занят нашим же запросом");
    }

    [Fact]
    public async Task InProgress_Forever_QueuesAtOnceWithSameKey_NoOutage()
    {
        StubCheckout(_ => (409, InProgressBody, 1));
        var name = "tea-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));

        var result = await service.CheckoutAsync(Pay(30));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.SavedOffline.Should().BeTrue("чек сразу встаёт в очередь с тем же ключом: досылка повторит");
        var posts = Requests(_fake, "POST", "/api/main/pos/checkout/");
        posts.Count.Should().Be(1, "2026-12-03: на пути кассира «ещё выполняется» не повторяется"); 
        var keys = posts.Select(p => Header(p, "Idempotency-Key")).Distinct().ToList();
        keys.Should().ContainSingle("все повторы — одним ключом");
        var entry = OfflinePendingSalesStore.LoadAll().Single(e => e.CartJson.Contains(name, StringComparison.Ordinal));
        entry.Id.Should().Be(keys[0], "запись очереди досылается тем же ключом");
        ServerOutageMonitor.IsOutage.Should().BeFalse("409 in_progress — не авария сервера");
    }

    [Fact]
    public async Task Conflict_IsNotRepeated_GoesToQueueWithSameKey_NoOutage()
    {
        StubCheckout(_ => (409, "{\"code\":\"idempotency_conflict\",\"detail\":\"Тело запроса отличается от первого\"}", null));
        var name = "milk-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));

        var result = await service.CheckoutAsync(Pay(30));

        result.SavedOffline.Should().BeTrue(result.ErrorMessage);
        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().ContainSingle("тот же запрос вслепую не повторяется: ответ был бы тем же");
        ServerOutageMonitor.IsOutage.Should().BeFalse("сервер ответил по существу — не авария");
    }

    // ───────────── досылка очереди: idempotency_conflict ─────────────

    public class AuthOnlineStub : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;
            if (targetMethod.Name == "CanReachApiAsync")
                return Task.FromResult(true);
            var rt = targetMethod.ReturnType;
            if (rt == typeof(Task))
                return Task.CompletedTask;
            if (rt.IsGenericType && rt.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var inner = rt.GetGenericArguments()[0];
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(inner).Invoke(null, new[] { inner.IsValueType ? Activator.CreateInstance(inner) : null });
            }
            return rt.IsValueType && rt != typeof(void) ? Activator.CreateInstance(rt) : null;
        }
    }

    private string QueueEntry()
    {
        var id = Guid.NewGuid().ToString("N");
        _entryIds.Add(id);
        OfflinePendingSalesStore.Append(new OfflineSaleEntry
        {
            Id = id,
            PaymentMethod = "cash",
            CashReceived = "100",
            CartJson = new JsonObject
            {
                ["items"] = new JsonArray(new JsonObject { ["product_id"] = Guid.NewGuid().ToString(), ["product_name"] = "Хлеб", ["quantity"] = 2, ["unit_price"] = 30.0 }),
            }.ToJsonString(),
            QuickCheckoutAttempted = true,
            CreatedAt = DateTimeOffset.Now.AddMinutes(-3),
        });
        return id;
    }

    private async Task ReplayAsync()
    {
        var api = await LoggedInAsync(_fake);
        var sync = new SyncService(new SalesApiService(api), DispatchProxy.Create<IAuthApiService, AuthOnlineStub>(), null!, null!, null!, null!);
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

    [Fact]
    public async Task Replay_Conflict_ServerKnowsSaleByKey_ClosesReceipt_WithoutRepeating()
    {
        StubCheckout(_ => (409, "{\"code\":\"idempotency_conflict\"}", null));
        _fake.Json("GET", "/api/main/idempotency/*", 200, "{\"found\":true,\"state\":\"done\",\"endpoint\":\"POST /main/pos/checkout/\",\"status_code\":201,\"code\":null}");
        var id = QueueEntry();

        await ReplayAsync();

        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().ContainSingle("после idempotency_conflict запрос не повторяется");
        Requests(_fake, "GET", "/api/main/idempotency/").Should().NotBeEmpty("исход сверяется по ключу");
        var entry = OfflinePendingSalesStore.TryGetById(id);
        (entry is null || entry.CheckoutCompleted).Should().BeTrue("первая отправка прошла — чек закрыт без второй продажи");
        if (entry is not null)
            entry.Status.Should().NotBe(OfflineSaleEntry.Failed);
    }

    [Fact]
    public async Task Replay_Conflict_ServerDoesNotKnowSale_GoesToReviewWithReason_NotHangingInQueue()
    {
        StubCheckout(_ => (409, "{\"code\":\"idempotency_conflict\"}", null));
        _fake.Json("GET", "/api/main/idempotency/*", 404, "{\"found\":false,\"code\":\"idempotency_key_not_found\"}");
        var id = QueueEntry();

        await ReplayAsync();

        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().ContainSingle("тот же запрос вслепую не повторяется");
        var entry = OfflinePendingSalesStore.TryGetById(id);
        entry.Should().NotBeNull();
        entry!.Status.Should().Be(OfflineSaleEntry.Failed, "не «ждём сервер» бесконечно, а «Требует проверки»");
        entry.ReviewNeeded.Should().BeTrue();
        entry.LastError.Should().Contain("idempotency_conflict").And.Contain("Требует проверки");
    }

    [Fact]
    public async Task Replay_InProgress_RepeatsSameKey_UpToThreeTimes_ThenStaysInQueue()
    {
        StubCheckout(_ => (409, InProgressBody, 1));
        var id = QueueEntry();

        await ReplayAsync();

        var posts = Requests(_fake, "POST", "/api/main/pos/checkout/");
        posts.Should().HaveCount(1 + CheckoutIdempotency.MaxInProgressRetries, "первая отправка и три повтора с паузой Retry-After");
        posts.Select(p => Header(p, "Idempotency-Key")).Distinct().Should().ContainSingle().Which.Should().Be(id);
        var entry = OfflinePendingSalesStore.TryGetById(id);
        entry.Should().NotBeNull("чек остаётся в очереди — следующий проход повторит");
        entry!.ReviewNeeded.Should().BeFalse("«ещё выполняется» — не отказ по существу");
    }
}

/// <summary>2026-11-28 (ответы Умара 28.11, п. Б, В): отчёт смены сервера — новые ключи returns_other_shift_cash_out / _back, строка returns_other_shift_cash в cash_in_drawer_breakdown,
/// debt_payments_noncash. Неизвестные строки раскладки и старый сервер (ключей нет) ничего не ломают; подписи — на 5 языках.</summary>
[Collection("UserPreferences")]
public sealed class ShiftReportAnswers2811Tests : IDisposable
{
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;

    public ShiftReportAnswers2811Tests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose() => UserPreferences.Instance.Language = _oldLanguage;

    private static ServerShiftReport Report(string json) => ServerShiftReport.TryParse(JsonDocument.Parse(json).RootElement)!;

    private const string NewReport = """
        {"shift":"s1","status":"open","sales_count":5,"sales_total":"500.00","opening_cash":"1000.00","by_payment":{"cash":"400.00","transfer":"100.00"},
         "cash_sales":"400.00","noncash_sales":"100.00","deposits":"0","withdrawals":"0","debt_payments_cash":"65.00","debt_payments_noncash":"70.00",
         "returns_other_shift_cash_out":"150.00","returns_other_shift_cash_back":"20.00","expected_cash":"1335.00",
         "cash_in_drawer_breakdown":[
           {"code":"opening","amount":"1000.00"},{"code":"cash_sales_excl_prepayments","amount":"400.00"},{"code":"debt_payments_cash","amount":"65.00"},
           {"code":"returns_other_shift_cash","amount":"-130.00"},{"code":"some_future_row","amount":"0.01"},{"amount":"5"},{"code":"no_amount"},
           {"code":"expected_cash","amount":"1335.00"}]}
        """;

    [Fact]
    public void NewKeys_AreRead()
    {
        var r = Report(NewReport);
        r.DebtPaymentsNonCash.Should().Be(70m);
        r.ReturnsOtherShiftCashOut.Should().Be(150m);
        r.ReturnsOtherShiftCashBack.Should().Be(20m);
        r.ReturnsOtherShiftParts.Should().Be((150m, 20m));
        r.ReturnsOtherShiftNet.Should().Be(-130m);
        r.ExpectedCash.Should().Be(1335m);
    }

    [Fact]
    public void Breakdown_KeepsKnownAndUnknownRows_SkipsBrokenOnes_AndDoesNotTouchExpected()
    {
        var r = Report(NewReport);
        r.DrawerBreakdown.Select(x => x.Code).Should().Equal("opening", "cash_sales_excl_prepayments", "debt_payments_cash", "returns_other_shift_cash", "some_future_row", "expected_cash");
        r.DrawerBreakdown.Single(x => x.Code == "some_future_row").Amount.Should().Be(0.01m, "неизвестный код сохраняется, но кассе он ни к чему");
        r.ExpectedCash.Should().Be(1335m, "ожидаемая сумма — только expected_cash сервера, а не сумма строк");
        r.SalesTotal.Should().Be(500m);
        r.Cash.Should().Be(400m);
    }

    [Fact]
    public void OnlyBreakdownRow_WithoutOutBackKeys_GivesSignedParts()
    {
        var withdrawn = Report("""{"sales_total":"0","cash_in_drawer_breakdown":[{"code":"returns_other_shift_cash","amount":"-30.00"}]}""");
        withdrawn.ReturnsOtherShiftParts.Should().Be((30m, 0m));
        withdrawn.ReturnsOtherShiftNet.Should().Be(-30m);
        var returned = Report("""{"sales_total":"0","cash_in_drawer_breakdown":[{"code":"returns_other_shift_cash","amount":"12.50"}]}""");
        returned.ReturnsOtherShiftParts.Should().Be((0m, 12.5m));
    }

    [Fact]
    public void OldServer_NoKeys_NothingChanges()
    {
        var old = Report("""{"sales_total":"100.00","by_payment":{"cash":"100.00"},"expected_cash":"100.00","debt_payments_cash":"5.00"}""");
        old.DebtPaymentsNonCash.Should().BeNull();
        old.ReturnsOtherShiftCashOut.Should().BeNull();
        old.ReturnsOtherShiftCashBack.Should().BeNull();
        old.DrawerBreakdown.Should().BeEmpty();
        old.ReturnsOtherShiftParts.Should().Be((0m, 0m));
        old.ReturnsOtherShiftNet.Should().Be(0m);
        ReturnsOtherShiftReport.PrintLines(old).Should().BeEmpty("нет ключа — строк нет");
        ReturnsOtherShiftReport.SummaryLine(old).Should().BeNull();
        ReturnsOtherShiftReport.PrintLines(null).Should().BeEmpty();
    }

    [Fact]
    public void ZeroValues_AreNotShown()
    {
        var zero = Report("""{"sales_total":"0","returns_other_shift_cash_out":"0.00","returns_other_shift_cash_back":"0.00"}""");
        ReturnsOtherShiftReport.PrintLines(zero).Should().BeEmpty("ключ есть, но ноль — строку не показываем");
        ReturnsOtherShiftReport.SummaryLine(zero).Should().BeNull();
    }

    [Theory]
    [InlineData(100, 50, 100)]   // в журнале кассы меньше, чем сервер: берём серверное
    [InlineData(100, 120, 120)]  // оплата без связи, ещё не дошедшая до сервера, есть только в журнале — берём журнал
    public void DebtPaidNonCash_TakesTheBiggerOfServerAndJournal(int server, int journal, int expected)
    {
        var r = Report("{\"sales_total\":\"0\",\"debt_payments_noncash\":\"" + server + ".00\"}");
        r.DebtPaidNonCash(journal).Should().Be(expected);
    }

    [Fact]
    public void DebtPaidNonCash_WithoutServerKey_IsTheJournal_AsBefore()
    {
        var r = Report("""{"sales_total":"0","debt_payments_cash":"10.00"}""");
        r.DebtPaidNonCash(33m).Should().Be(33m);
        r.DebtPaidNonCash(0m).Should().Be(0m);
    }

    [Fact]
    public void PrintLines_AreHumanReadable_AndShortEnoughForTheReceiptTape()
    {
        var lines = ReturnsOtherShiftReport.PrintLines(Report(NewReport));

        lines.Should().Equal("Возвраты по чекам других смен:", "  выдано из ящика: -150.00 сом", "  вернулось в эту смену: +20.00 сом");
        var printed = ReceiptPrintPipeline.Prepare(string.Join("\n", lines), 32).Split('\n');
        printed.Should().OnlyContain(l => l.Length <= 32, "лента 58 мм");
        string.Join("\n", printed).Should().Contain("150.00").And.Contain("20.00");
    }

    [Fact]
    public void SummaryLine_IsOneLine_WithBothParts()
    {
        var line = ReturnsOtherShiftReport.SummaryLine(Report(NewReport))!;
        line.Should().StartWith("Возвраты по чекам других смен:").And.Contain("выдано из ящика −150").And.Contain("вернулось в эту смену +20");
    }

    [Theory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Turkish)]
    [InlineData(AppLanguage.Uzbek)]
    public void Labels_Exist_OnAllFiveLanguages(AppLanguage lang)
    {
        UserPreferences.Instance.Language = lang;
        foreach (var text in new[] { ReturnsOtherShiftReport.Label, ReturnsOtherShiftReport.PaidOutLabel, ReturnsOtherShiftReport.CameBackLabel, ReturnsOtherShiftReport.Tip })
            text.Should().NotBeNullOrWhiteSpace();
        ReturnsOtherShiftReport.PrintLines(Report(NewReport)).Should().HaveCount(3);
        if (lang != AppLanguage.Russian)
            ReturnsOtherShiftReport.Label.Should().NotBe("Возвраты по чекам других смен", "перевод, а не русский текст");
        UserPreferences.Instance.Language = AppLanguage.Russian;
    }
}

/// <summary>2026-11-28 (ответы Умара 28.11, п. Д): QR-бейджи на сервере. GET api/main/capabilities/: признак <c>badge_login_enabled</c> лежит СТРОКОЙ в массиве features; POST users/employees/{id}/badges/ → 201: поля бейджа на корне
/// (id, employee_id, status, public_id, require_pin, pin_set, expires_at, design…), рядом code («NMBADGE:v1:…», один раз), code_shown_once=true, feature; вложенного badge нет.</summary>
[Collection("ServerFeatures")]
public sealed class BadgeAnswers2811Tests : IDisposable
{
    private readonly FakeNurCrmServer _fake = new();

    public void Dispose() => _fake.Dispose();

    private const string Code = "NMBADGE:v1:0123456789ab:0123456789abcdef0123456789abcdef";

    private const string IssueAnswer = "{\"id\":12,\"employee_id\":\"u7\",\"status\":\"active\",\"public_id\":\"0123456789ab\",\"require_pin\":true,\"pin_set\":true,"
        + "\"expires_at\":\"2027-01-01T00:00:00Z\",\"created_at\":\"2026-11-28T08:00:00Z\",\"design\":{\"theme\":\"blue\",\"logo\":null},"
        + "\"code\":\"" + Code + "\",\"code_shown_once\":true,\"feature\":\"kassa-badge\"}";

    [Fact]
    public void Capabilities_BadgeFlagAsStringInFeaturesArray_IsRead()
    {
        var set = ServerCapabilities.Parse(JsonDocument.Parse("""
            {"features":["receipt_delete","badge_login","badge_login_enabled"],"plan":{"code":"standard","name":"Стандарт"},"company_flags":{"hardware_2026_11":true}}
            """).RootElement);

        set.Should().Contain("badge_login_enabled").And.Contain("badge_login").And.Contain("receipt_delete").And.Contain("hardware_2026_11");
        set.Should().NotContain("plan", "объект плана — не признак");
    }

    [Fact]
    public void Capabilities_WithoutBadgeFlag_MeansOff()
    {
        var set = ServerCapabilities.Parse(JsonDocument.Parse("""{"features":["receipt_delete","badge_login"]}""").RootElement);
        set.Should().Contain("badge_login").And.NotContain("badge_login_enabled", "аддон kassa-badge не подключён — вход по бейджу выключен");
    }

    [Fact]
    public void IssueAnswer_FieldsOnRoot_AreParsed_WithoutNestedBadge()
    {
        var badge = CashierBadgeServer.ParseBadge(JsonDocument.Parse(IssueAnswer).RootElement);

        badge.Should().NotBeNull();
        badge!.Id.Should().Be("12");
        badge.Status.Should().Be("active");
        badge.IsActive.Should().BeTrue();
        badge.RequirePin.Should().BeTrue();
        badge.PinSet.Should().BeTrue();
        badge.ExpiresAt.Should().Be(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task Issue_ReadsRootBadge_AndOneTimeCode_AndSendsExpectedBody()
    {
        _fake.Json("POST", "/api/users/employees/u7/badges/", 201, IssueAnswer);
        var api = await LoggedInAsync(_fake);

        var (badge, code) = await CashierBadgeServer.IssueAsync(api, "u7", new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), "1234");

        code.Should().Be(Code, "код приходит один раз на корне ответа");
        badge.Should().NotBeNull();
        badge!.Id.Should().Be("12");
        badge.RequirePin.Should().BeTrue();
        var sent = BodyOf(Requests(_fake, "POST", "/badges/").Should().ContainSingle().Subject);
        sent["require_pin"]!.GetValue<bool>().Should().BeTrue();
        sent["pin"]!.GetValue<string>().Should().Be("1234");
        sent["expires_at"]!.GetValue<string>().Should().Be("2027-01-01T00:00:00Z");
    }

    [Fact]
    public async Task Issue_AnswerWithoutCode_IsAnError_NotAnEmptyBadge()
    {
        _fake.Json("POST", "/api/users/employees/u7/badges/", 201, "{\"id\":13,\"status\":\"active\"}");
        var api = await LoggedInAsync(_fake);

        var act = async () => await CashierBadgeServer.IssueAsync(api, "u7", null, null);

        await act.Should().ThrowAsync<InvalidDataException>();
    }
}

/// <summary>2026-11-28 (ответы Умара 28.11, п. Е, Ж): сфера «Автозапчасти» — create-manual принимает article (сохраняет и отдаёт), а attributes и storage_location пока молча отбрасывает: номер детали
/// («Каталожный номер» окна товара — то же поле «Артикул») уходит в article, остальное — как раньше, без ошибки. Строки чека GET pos/sales/{id}/ теперь несут article и attributes — разбор не ломается.
/// barcodes/next/ выдаёт только EAN-13 с верной контрольной цифрой — касса такой код принимает.</summary>
[Collection("UserPreferences")]
public sealed class SphereAndBarcodeAnswers2811Tests
{
    [Fact]
    public void AutoPartProduct_PartNumberGoesToArticle_OtherFieldsStillSent()
    {
        var request = new ProductEditRequest
        {
            Name = "Фильтр масляный", Unit = "шт", Quantity = 1, Price = 100, PurchasePrice = 50, MarkupPercent = 100,
            Article = " W 712/94 ",
            Attributes = new NurMarketKassa.Models.Pos.AutoPartInfo { PartNo = "W71294", Condition = "new", PartType = "aftermarket" }.BuildAttributes(),
            SendStorageLocation = true,
            StorageLocation = "A-1-1",
        };

        var body = CatalogApiService.BuildProductBody(request);

        body["article"].Should().Be("W 712/94", "номер детали — в article: сервер его сохраняет и отдаёт");
        body.Keys.Should().Contain("attributes").And.Contain("storage_location", "как раньше: сервер молча отбросит, ошибки не будет");
        body["storage_location"].Should().Be("A-1-1");
    }

    [Fact]
    public void ProductWithoutArticle_SendsEmptyString_NotNull()
    {
        var body = CatalogApiService.BuildProductBody(new ProductEditRequest { Name = "Товар", Unit = "шт", Quantity = 1, Price = 10 });
        body["article"].Should().Be("");
    }

    private const string SaleWithArticleAndAttributes = """
        {"id":"sale-9","number":"9","status":"paid","total":"200.00","payment_method":"cash","items":[
          {"id":"si-1","product":"p-1","product_id":"p-1","name":"Фильтр масляный","barcode":"4607025392011","article":"W 712/94","code":"0007",
           "attributes":[{"key":"part_no_norm","value":"W71294"},{"key":"oem","value":"11427566327"}],
           "quantity":"2","unit_price":"100.00","line_total":"200.00","returnable_qty":2},
          {"id":"si-2","product":"p-2","name":"Свеча","article":"","attributes":[],"quantity":"1","unit_price":"0.00","line_total":"0.00","returnable_qty":1}]}
        """;

    [Fact]
    public void SaleLines_WithArticleAndAttributes_AreStillParsed()
    {
        var sale = JsonDocument.Parse(SaleWithArticleAndAttributes).RootElement;

        var lines = CartDisplayHelper.EnumerateItems(sale).ToList();

        lines.Should().HaveCount(2);
        CartDisplayHelper.TryBarcode(lines[0]).Should().Be("4607025392011", "артикул и атрибуты не подменяют штрихкод");
        CartDisplayHelper.TryProductId(lines[0]).Should().Be("p-1");
        ReturnLineCheck.SaleItemId(lines[0]).Should().Be("si-1", "id строки для возврата — по-прежнему items[].id");
        ReturnLineCheck.SaleItemId(lines[1]).Should().Be("si-2");
    }

    [Theory]
    [InlineData("4006381333931", true)]   // верная контрольная цифра
    [InlineData("1000000000009", true)]
    [InlineData("4006381333932", false)]  // неверная цифра — такой код сервер не выдаёт
    [InlineData("40063813", false)]       // 8 цифр — сервер не выдаёт
    [InlineData("400638133393", false)]   // 12 цифр — сервер не выдаёт
    public void ServerBarcode_Ean13_HasValidCheckDigit(string code, bool valid)
    {
        BarcodeGenerator.HasValidCheckDigit(code).Should().Be(valid);
        if (valid)
            ServerBarcodes.LooksUsable(code).Should().BeTrue("EAN-13 не с 0 и не с 2 — касса принимает");
    }

    [Fact]
    public void ServerBarcodes_Next_ParsesEan13List_FromAnswer()
    {
        var codes = ServerBarcodes.ParseCodes(JsonDocument.Parse("""{"barcodes":["4006381333931","1000000000009"]}""").RootElement);
        codes.Should().Equal("4006381333931", "1000000000009");
        codes!.Should().OnlyContain(c => c.Length == 13 && ServerBarcodes.LooksUsable(c) && BarcodeGenerator.HasValidCheckDigit(c));
    }
}
