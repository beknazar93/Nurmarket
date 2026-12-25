using System.Reflection;
using System.Text.Json.Nodes;
using FluentAssertions;
using MediatR;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.Tests.ServerAnswers2811;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Coupons;

/// <summary>2026-12-11 (аудит 11.12, блокер 1): чек с серверным купоном попал в очередь (сервер не ответил при оплате), а при досылке сервер отказал по купону (в том числе 409).
/// Раньше 409 считался «ключ ещё выполняется» — чек повторялся бесконечно и держал всю очередь. Теперь — «Требует проверки», чек не удаляется, очередь идёт дальше. Сервер — WireMock.</summary>
[Collection("ServerFeatures")]
public sealed class CouponQueueReplayTests : IDisposable
{
    private readonly FakeNurCrmServer _fake = new();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly AppLanguage _savedLanguage = UserPreferences.Instance.Language;
    private readonly List<string> _names = new();
    private volatile int _phase;

    public CouponQueueReplayTests()
    {
        PosApp.ActiveShiftId = Guid.NewGuid().ToString();
        PosApp.AuthApi ??= Null<IAuthApiService>();
        UserPreferences.Instance.Language = AppLanguage.Russian;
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
        UserPreferences.Instance.Language = _savedLanguage;
        ServerCapabilities.ResetMemoryForTests();
        ServerOutageMonitor.ResetForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        _fake.Dispose();
    }

    private string NewName(string prefix)
    {
        var name = prefix + "-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        return name;
    }

    private async Task<PosCheckoutService> ServiceAsync(string cartJson)
    {
        var api = await LoggedInAsync(_fake);
        return new PosCheckoutService(MakeCart(cartJson), new SalesApiService(api), new ShiftApiService(api),
            Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
    }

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

    /// <summary>pos/checkout/: чек с promo_code — сначала «сервер недоступен» (чек уходит в очередь), потом отказ по купону 409; остальные чеки проводятся.</summary>
    private List<string> Checkout()
    {
        var bodies = new List<string>();
        var response = Response.Create().WithCallback(request =>
        {
            var sent = request.Body ?? "";
            lock (bodies)
                bodies.Add(sent);
            var coupon = sent.Contains("\"promo_code\"", StringComparison.Ordinal);
            var (status, body) = coupon
                ? _phase == 0 ? (503, "{\"detail\":\"Service unavailable\"}") : (409, "{\"code\":\"coupon_used\",\"detail\":\"Купон уже использован\"}")
                : (200, "{\"id\":\"sale-" + Guid.NewGuid().ToString("N")[..8] + "\",\"number\":7,\"status\":\"paid\",\"total\":\"30.00\"}");
            var message = new WireMock.ResponseMessage
            {
                StatusCode = status,
                BodyData = new WireMock.Util.BodyData { DetectedBodyType = WireMock.Types.BodyType.String, BodyAsString = body },
            };
            message.AddHeader("Content-Type", "application/json");
            return message;
        });
        _fake.Server.Given(Request.Create().WithPath("/api/main/pos/checkout/").UsingMethod("POST")).RespondWith(response);
        return bodies;
    }

    private static string CouponCart(string name)
    {
        var root = (JsonObject)JsonNode.Parse(CartJson([(name, 2, 100, 0)], 10))!; // скидка 10 % — как её поставил купон
        root["promo_code"] = "NMC7K2M9XQ4HA";
        return root.ToJsonString();
    }

    [Fact]
    public async Task CouponRefusal409OnQueuedReceipt_NeedsReview_KeepsTheReceipt_AndTheQueueGoesOn()
    {
        var bodies = Checkout();
        var couponName = NewName("coupon-queued");
        var service = await ServiceAsync(CouponCart(couponName));
        var paid = await service.CheckoutAsync(new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "180", PrintReceipt = false, ExpectedTotal = 180 });
        paid.SavedOffline.Should().BeTrue($"сервер не ответил — чек с купоном в очереди тем же ключом ({paid.ErrorMessage})");
        var couponId = OfflinePendingSalesStore.LoadAll().Single(e => e.CartJson.Contains(couponName, StringComparison.Ordinal)).Id;

        _phase = 1; // купон за это время погашен на другой кассе
        ServerOutageMonitor.ResetForTests();
        var nextName = NewName("coupon-after");
        var next = await ServiceAsync(CartJson([(nextName, 3, 10, 0)]));
        var nextPaid = await next.CheckoutAsync(new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30, BackgroundSend = true });
        var nextId = OfflinePendingSalesStore.LoadAll().SingleOrDefault(e => e.CartJson.Contains(nextName, StringComparison.Ordinal))?.Id;

        var sentBeforeReplay = bodies.Count(b => b.Contains("\"promo_code\"", StringComparison.Ordinal));
        await ReplayAsync();
        await ReplayAsync();

        var held = OfflinePendingSalesStore.TryGetById(couponId);
        held.Should().NotBeNull("чек не удаляется: деньги приняты");
        held!.ReviewNeeded.Should().BeTrue();
        held.Status.Should().Be(OfflineSaleEntry.Failed);
        held.LastError.Should().Contain("Требует проверки").And.Contain("купон");
        bodies.Count(b => b.Contains("\"promo_code\"", StringComparison.Ordinal)).Should().Be(sentBeforeReplay + 1, "отказ по купону не повторяется по кругу");
        if (nextId is not null)
            (OfflinePendingSalesStore.TryGetById(nextId) is not { } e || e.CheckoutCompleted).Should().BeTrue("чек новее не держится за чеком с купоном");
        else
            nextPaid.IsSuccess.Should().BeTrue();
    }

    /// <summary>2026-12-11 (аудит 11.12, блокер 2): «купон использован» на ПОВТОРЕ ключа (первая отправка ушла без ответа — 503) — не окончательный отказ: первая отправка могла пройти
    /// и сама погасить купон. Касса не пишет «оплата не проведена, купон снят» (кассир продал бы второй раз), а ставит чек в очередь тем же ключом. Тест здесь, а не в CouponRefusalCheckoutTests:
    /// чек попадает в общую очередь, а эта коллекция не идёт параллельно с другими досылками.</summary>
    [Fact]
    public async Task CouponRefusal_OnRetryOfTheSameKey_IsNotFinal_NoSecondSale()
    {
        var name = NewName("coupon-retry");
        var calls = 0;
        var api = DispatchProxy.Create<CouponRefusalCheckoutTests.ITestSalesApi, CouponRefusalCheckoutTests.ApiProxy>();
        ((CouponRefusalCheckoutTests.ApiProxy)(object)api).Refuse = () => ++calls == 1
            ? new ApiException("srv", 503, System.Text.Json.JsonDocument.Parse("""{"detail":"busy"}""").RootElement.Clone())
            : new ApiException("srv", 409, System.Text.Json.JsonDocument.Parse("""{"code":"coupon_used"}""").RootElement.Clone());
        var svc = new PosCheckoutService(MakeCart(CouponCart(name)), api, Null<IShiftApiService>(), Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
        var request = new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "180", PrintReceipt = false, ExpectedTotal = 180 };
        var m = typeof(PosCheckoutService).GetMethod("TryQuickCheckoutAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        PosCheckoutResult? result = null;
        try
        {
            var task = (Task)m.Invoke(svc, new object[] { request, CancellationToken.None, CancellationToken.None, TimeSpan.FromSeconds(30) })!;
            await task;
            result = (PosCheckoutResult?)task.GetType().GetProperty("Result")!.GetValue(task);
        }
        catch (Exception)
        {
            // подставные службы (смена, принтер) пустые — важно, что до «купон снят» дело не дошло
        }
        calls.Should().Be(2, "второй ответ — отказ по купону, дальше по кругу не шлём");
        (result?.CouponRejected ?? false).Should().BeFalse("на повторе отказ по купону не доказывает «продажи нет»");
        (result?.ErrorMessage ?? "").Should().NotContain("купон снят");
    }

    /// <summary>2026-12-11 (аудит 11.12, блокер 4): потерянный пересчёт кассира (closing_recount_lost) виден строкой для «Истории смен» и карточки смены, на 5 языках.</summary>
    [Fact]
    public void ClosingRecountLost_IsShownAsText_ForTheShift()
    {
        var shiftId = Guid.NewGuid().ToString();
        ShiftEventsStore.ClosingRecountLostText(shiftId).Should().BeNull("записей нет — строки нет");
        ShiftEventsStore.Record(ShiftEventsStore.KindClosingRecountLost, shiftId, ShiftEventsStore.OperationKey(shiftId), 1250.5, "closing_cash=1250.50");
        var text = ShiftEventsStore.ClosingRecountLostText(shiftId, "42");
        text.Should().NotBeNull();
        text!.Should().Contain("№42").And.Contain("закрыта сервером").And.Contain("сверьте");
        text.Should().Contain(MoneyText.Som(1250.50m));
        foreach (var lang in new[] { AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UserPreferences.Instance.Language = lang;
            ShiftEventsStore.ClosingRecountLostText(shiftId, "42").Should().NotBe(text, $"текст переведён ({lang})");
        }
    }

    // ── 2026-12-11 (повторный аудит, P1/P2): неизвестный исход по купону, пакет, причина отказа старого пути ──

    private string QueueCouponReceipt(string name, bool quickAttempted = false, bool batchAttempted = false)
    {
        var entry = new OfflineSaleEntry
        {
            PaymentMethod = "cash", CashReceived = "180", CartJson = CouponCart(name),
            QuickCheckoutAttempted = quickAttempted, BatchCheckoutAttempted = batchAttempted,
            CreatedAt = DateTimeOffset.Now.AddMinutes(-2),
        };
        OfflineDatabase.Append(entry);
        return entry.Id;
    }

    private void RefuseCheckout(int status, string body) =>
        _fake.Server.Given(Request.Create().WithPath("/api/main/pos/checkout/").UsingMethod("POST")).RespondWith(
            Response.Create().WithStatusCode(status).WithHeader("Content-Type", "application/json").WithBody(body));

    /// <summary>Ответ пакета: у каждого чека свой результат (status + код) — как у сервера.</summary>
    private void RefuseBatch(int status, string code, params string[] ids)
    {
        var rows = string.Join(",", ids.Select(id => "{\"idempotency_key\":\"" + id + "\",\"status\":" + status + ",\"code\":\"" + code + "\",\"detail\":\"Купон уже использован\"}"));
        _fake.Server.Given(Request.Create().WithPath("/api/main/pos/checkout/batch/").UsingMethod("POST")).RespondWith(
            Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"results\":[" + rows + "]}"));
    }

    private static void ResetBatchMissing() =>
        typeof(SyncService).GetField("_batchMissing", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, false);

    /// <summary>P1: ключ чека уже уходил (ответ потерян), сервер на повторе отвечает «купон использован» — купон мог погасить именно этот чек. Не «продажа не проведена, проведите на сайте» (вторая продажа в CRM),
    /// а «исход неизвестен» с «Проведён на сервере».</summary>
    [Fact]
    public async Task QuickReplay_CouponRefusal_WhenKeyWasSentBefore_IsOutcomeUnknown_AndTextSaysCheckTheSite()
    {
        var name = NewName("coupon-unk");
        var id = QueueCouponReceipt(name, quickAttempted: true);
        RefuseCheckout(409, "{\"code\":\"coupon_used\",\"detail\":\"Купон уже использован\"}");
        await ReplayAsync();

        var held = OfflinePendingSalesStore.TryGetById(id)!;
        OfflinePendingSalesStore.IsOutcomeUnknown(held).Should().BeTrue("ключ уже уходил: продажа могла быть проведена");
        OfflinePendingSalesStore.IsRejectedNotAccepted(held).Should().BeFalse();
        held.LastError.Should().Contain("МОГЛА").And.Contain("Проведён на сервере").And.NotContain("продажа не проведена");
    }

    /// <summary>Ключ ещё не уходил — сервер ответил ясно, продажи нет: прежний текст и «отклонён».</summary>
    [Fact]
    public async Task QuickReplay_CouponRefusal_WhenKeyNeverSent_IsRejected_WithTheOldText()
    {
        var name = NewName("coupon-rej");
        var id = QueueCouponReceipt(name);
        RefuseCheckout(409, "{\"code\":\"coupon_used\",\"detail\":\"Купон уже использован\"}");
        await ReplayAsync();

        var held = OfflinePendingSalesStore.TryGetById(id)!;
        OfflinePendingSalesStore.IsRejectedNotAccepted(held).Should().BeTrue();
        OfflinePendingSalesStore.IsOutcomeUnknown(held).Should().BeFalse();
        held.LastError.Should().Contain("продажа не проведена").And.NotContain("МОГЛА");
    }

    /// <summary>P1: пакетная досылка. Чек, уже уходивший пакетом (BatchCheckoutAttempted), при отказе по купону остаётся «исход неизвестен»; свежий чек — «отклонён».</summary>
    [Fact]
    public async Task BatchReplay_CouponRefusal_KeepsOutcomeUnknown_ForReceiptSentBefore_AndRejectsFreshOne()
    {
        ResetBatchMissing();
        var sentBefore = QueueCouponReceipt(NewName("coupon-batch-old"), batchAttempted: true);
        var fresh = QueueCouponReceipt(NewName("coupon-batch-new"));
        RefuseBatch(409, "coupon_used", sentBefore, fresh);
        try
        {
            await ReplayAsync();
        }
        finally
        {
            ResetBatchMissing();
        }

        Requests(_fake, "POST", "/api/main/pos/checkout/batch/").Should().NotBeEmpty("чеки ушли пакетом");
        var old = OfflinePendingSalesStore.TryGetById(sentBefore)!;
        OfflinePendingSalesStore.IsOutcomeUnknown(old).Should().BeTrue("пакет с этим ключом уже уходил — исход неизвестен, нужна «Проведён на сервере»");
        old.LastError.Should().Contain("МОГЛА").And.NotContain("продажа не проведена");
        var rejected = OfflinePendingSalesStore.TryGetById(fresh)!;
        OfflinePendingSalesStore.IsRejectedNotAccepted(rejected).Should().BeTrue("первая отправка: сервер отказал ясно, продажи нет");
        rejected.LastError.Should().Contain("продажа не проведена");
    }

    /// <summary>P2: старый путь не отправляет чек с купоном, но причину брал «сервер не принял купон» при ЛЮБОМ отказе. Отказ «не хватило остатка» остаётся отказом по остатку (чек попадает в группу «Не хватило остатка»),
    /// не «исходом неизвестным».</summary>
    [Fact]
    public async Task QuickReplay_StockRefusal_OnCouponReceipt_KeepsTheRealReason_NotCouponRejected()
    {
        var name = NewName("coupon-stock");
        var id = QueueCouponReceipt(name);
        RefuseCheckout(400, "{\"code\":\"insufficient_stock\",\"detail\":\"Не хватает остатка товара\"}");
        await ReplayAsync();

        var held = OfflinePendingSalesStore.TryGetById(id)!;
        held.Status.Should().Be(OfflineSaleEntry.Failed);
        held.LastError.Should().Contain("остат").And.NotContain("купон");
        OfflinePendingSalesStore.IsOutcomeUnknown(held).Should().BeFalse("сервер ответил ясно");
    }

    // ── 2026-12-11 (ревью денег): первая попытка 500 / ключ мог уйти пакетом / текст без «сервер не принял» / постоянный ключ события ──

    /// <summary>pos/checkout/ отвечает по очереди: статусы и тела из <paramref name="answers"/>; после последнего — повторяется последний.</summary>
    private void CheckoutSequence(params (int Status, string Body)[] answers)
    {
        var n = 0;
        var response = Response.Create().WithCallback(_ =>
        {
            var (status, body) = answers[Math.Min(Interlocked.Increment(ref n) - 1, answers.Length - 1)];
            var message = new WireMock.ResponseMessage
            {
                StatusCode = status,
                BodyData = new WireMock.Util.BodyData { DetectedBodyType = WireMock.Types.BodyType.String, BodyAsString = body },
            };
            message.AddHeader("Content-Type", "application/json");
            return message;
        });
        _fake.Server.Given(Request.Create().WithPath("/api/main/pos/checkout/").UsingMethod("POST")).RespondWith(response);
    }

    /// <summary>Ключ ещё не уходил, но первая попытка получила 500 и повторилась тем же ключом: на повторе «купон использован» — первая могла провести продажу и погасить купон. Исход неизвестен.</summary>
    [Fact]
    public async Task QuickReplay_500ThenCouponRefusal_IsOutcomeUnknown()
    {
        var id = QueueCouponReceipt(NewName("coupon-500-coupon"));
        CheckoutSequence((500, "{\"detail\":\"oops\"}"), (409, "{\"code\":\"coupon_used\",\"detail\":\"Купон уже использован\"}"));
        await ReplayAsync();

        var held = OfflinePendingSalesStore.TryGetById(id)!;
        OfflinePendingSalesStore.IsOutcomeUnknown(held).Should().BeTrue("после 500 ключ мог дойти до сервера");
        held.LastError.Should().Contain("МОГЛА").And.NotContain("продажа не проведена");
    }

    /// <summary>То же, но на повторе отказ НЕ по купону (остаток): не «ясный отказ» и не группа «Не хватило остатка» (там нет «Проведён на сервере»).</summary>
    [Fact]
    public async Task QuickReplay_500ThenStockRefusal_OnCouponReceipt_IsOutcomeUnknown()
    {
        var id = QueueCouponReceipt(NewName("coupon-500-stock"));
        CheckoutSequence((500, "{\"detail\":\"oops\"}"), (400, "{\"code\":\"insufficient_stock\",\"detail\":\"Не хватает остатка товара\"}"));
        // 2026-12-25 (ответ сервера #0026a): первый отказ 4xx на ключ, который мог уйти, — пауза и повтор тем же ключом; разбор отказа — на повторе.
        var savedWait = SyncService.KeySentRefusalWait;
        SyncService.KeySentRefusalWait = TimeSpan.Zero;
        try
        {
            await ReplayAsync();
            await ReplayAsync();
        }
        finally
        {
            SyncService.KeySentRefusalWait = savedWait;
        }

        var held = OfflinePendingSalesStore.TryGetById(id)!;
        OfflinePendingSalesStore.IsOutcomeUnknown(held).Should().BeTrue();
        held.LastError.Should().Contain("МОГЛА").And.Contain("Проведён на сервере").And.NotContain("остат");
    }

    /// <summary>Ключ уже уходил ПАКЕТОМ (BatchCheckoutAttempted), а пакет недоступен — одиночная досылка: отказ по купону = исход неизвестен.</summary>
    [Fact]
    public async Task QuickReplay_KeySentByBatch_CouponRefusal_IsOutcomeUnknown()
    {
        var id = QueueCouponReceipt(NewName("coupon-was-batch"), batchAttempted: true);
        RefuseCheckout(409, "{\"code\":\"coupon_used\",\"detail\":\"Купон уже использован\"}");
        typeof(SyncService).GetField("_batchMissing", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, true); // пакетного адреса нет — чек идёт одиночной досылкой
        try
        {
            await ReplayAsync();
        }
        finally
        {
            ResetBatchMissing();
        }

        OfflinePendingSalesStore.IsOutcomeUnknown(OfflinePendingSalesStore.TryGetById(id)!).Should().BeTrue("ключ уходил пакетом");
    }

    private void BatchRows(Func<string, string> row, params string[] ids) =>
        _fake.Server.Given(Request.Create().WithPath("/api/main/pos/checkout/batch/").UsingMethod("POST")).RespondWith(
            Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"results\":[" + string.Join(",", ids.Select(row)) + "]}"));

    /// <summary>Пакет: код купона во вложенном объекте error тоже распознаётся (тот же разбор, что у одиночной досылки); отказ не по купону на уже уходивший чек — исход неизвестен, флаг пакета не стёрт;
    /// 500 — повтор пакетом, чек остаётся в очереди.</summary>
    [Fact]
    public async Task BatchReplay_NestedCouponCode_NonCouponRefusal_And500_OnReceiptsSentBefore()
    {
        ResetBatchMissing();
        var nested = QueueCouponReceipt(NewName("coupon-bn"), batchAttempted: true);
        var stock = QueueCouponReceipt(NewName("coupon-bs"), batchAttempted: true);
        var boom = QueueCouponReceipt(NewName("coupon-b5"), batchAttempted: true);
        BatchRows(id => id == nested ? "{\"idempotency_key\":\"" + id + "\",\"status\":409,\"error\":{\"code\":\"coupon_used\"}}"
            : id == stock ? "{\"idempotency_key\":\"" + id + "\",\"status\":400,\"code\":\"insufficient_stock\",\"detail\":\"Не хватает остатка\"}"
            : "{\"idempotency_key\":\"" + id + "\",\"status\":500,\"detail\":\"oops\"}", nested, stock, boom);
        try
        {
            await ReplayAsync();
        }
        finally
        {
            ResetBatchMissing();
        }

        var a = OfflinePendingSalesStore.TryGetById(nested)!;
        OfflinePendingSalesStore.IsOutcomeUnknown(a).Should().BeTrue();
        a.LastError.Should().Contain("МОГЛА").And.Contain("использован");
        var b = OfflinePendingSalesStore.TryGetById(stock)!;
        OfflinePendingSalesStore.IsOutcomeUnknown(b).Should().BeTrue("ключ пакета уже уходил — отказ не «ясный»");
        b.LastError.Should().Contain("МОГЛА").And.NotContain("остат");
        var c = OfflinePendingSalesStore.TryGetById(boom)!;
        c.Status.Should().NotBe(OfflineSaleEntry.Failed, "500 — повтор пакетом, а не отказ");
        c.BatchCheckoutAttempted.Should().BeTrue("флаг пакета не стёрт: чек не уйдёт одиночной досылкой как «ни разу не отправленный»");
    }

    /// <summary>Ревью Б: чек с купоном, ключ мог уйти — 403 (право/тариф) и «смена закрыта» ждут (общий обработчик), а не «исход неизвестен».</summary>
    [Theory]
    [InlineData(403, "{\"detail\":\"Нет права на эту операцию\"}", false)]
    [InlineData(402, "{\"detail\":\"Тариф не позволяет\"}", false)]
    [InlineData(400, "{\"detail\":\"Смена не открыта. Сначала откройте смену\"}", true)]
    public async Task QuickReplay_CouponReceipt_KeySent_LoginRightOrShiftRefusal_Waits_NotOutcomeUnknown(int status, string body, bool offlineShift)
    {
        var id = QueueCouponReceipt(NewName("coupon-wait-" + status), quickAttempted: true);
        if (offlineShift)
            OfflinePendingSalesStore.Update(id, e => e.ShiftId = "offline-" + Guid.NewGuid());
        RefuseCheckout(status, body);
        await ReplayAsync();

        var held = OfflinePendingSalesStore.TryGetById(id)!;
        OfflinePendingSalesStore.IsOutcomeUnknown(held).Should().BeFalse($"{status}: это не отказ по существу");
        held.LastError.Should().NotContain("МОГЛА");
        held.Status.Should().NotBe(OfflineSaleEntry.Failed, "чек ждёт разрешения/смены в очереди");
    }

    /// <summary>Ревью А: стабильный 500 пакета для чека с купоном не повторяется вечно — после лимита «Требует проверки, исход неизвестен»; до лимита — счётчик растёт, чек в очереди. 403 в пакете — ждёт.</summary>
    [Fact]
    public async Task BatchReplay_CouponReceipt_Stable500_StopsAfterLimit_AsOutcomeUnknown_AndWaitsOn403()
    {
        ResetBatchMissing();
        var early = QueueCouponReceipt(NewName("coupon-b500-early"), batchAttempted: true);
        var last = QueueCouponReceipt(NewName("coupon-b500-last"), batchAttempted: true);
        var denied = QueueCouponReceipt(NewName("coupon-b403"), batchAttempted: true);
        OfflinePendingSalesStore.Update(last, e => e.ReplayDeferrals = 19);
        BatchRows(id => id == denied ? "{\"idempotency_key\":\"" + id + "\",\"status\":403,\"detail\":\"Нет права\"}"
            : "{\"idempotency_key\":\"" + id + "\",\"status\":500,\"detail\":\"oops\"}", early, last, denied);
        try
        {
            await ReplayAsync();
        }
        finally
        {
            ResetBatchMissing();
        }

        var a = OfflinePendingSalesStore.TryGetById(early)!;
        a.Status.Should().NotBe(OfflineSaleEntry.Failed);
        a.ReplayDeferrals.Should().Be(1);
        a.BatchCheckoutAttempted.Should().BeTrue();
        var b = OfflinePendingSalesStore.TryGetById(last)!;
        OfflinePendingSalesStore.IsOutcomeUnknown(b).Should().BeTrue("двадцатый 500 подряд — повтор прекращён");
        b.LastError.Should().Contain("МОГЛА").And.Contain("Проведён на сервере");
        var c = OfflinePendingSalesStore.TryGetById(denied)!;
        c.Status.Should().NotBe(OfflineSaleEntry.Failed, "403 ждёт, а не «исход неизвестен»");
        c.BatchCheckoutAttempted.Should().BeTrue();
    }

    // ── 2026-12-11 (раунд 4): Сводка владельца читает базу кассы ЭТОГО ПК (отдельные папки), оповещение один раз, код купона не остаётся в закрытом чеке ──

    /// <summary>Программа владельца и касса — разные папки данных: событие лежит в базе кассы, а не в базе владельца. Сводка читает её только на чтение (SiblingTillQueue).</summary>
    [Fact]
    public void OwnerSummary_ReadsLostRecount_FromTillDatabase_InSeparateFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "nm-till-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(root, "data"));
        var db = Path.Combine(root, "data", "pos_local.db");
        try
        {
            using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "CREATE TABLE ShiftEvents (id INTEGER PRIMARY KEY AUTOINCREMENT, kind TEXT NOT NULL, shift_id TEXT, source_id TEXT, amount REAL NOT NULL, note TEXT, created_at TEXT NOT NULL);"
                    + $"INSERT INTO ShiftEvents (kind, shift_id, source_id, amount, note, created_at) VALUES ('{ShiftEventsStore.KindClosingRecountLost}', 's1', 'recount-lost:s1', 1500, NULL, '{DateTime.UtcNow.AddDays(-2):O}');"
                    + $"INSERT INTO ShiftEvents (kind, shift_id, source_id, amount, note, created_at) VALUES ('{ShiftEventsStore.KindClosingRecountLost}', 's2', 'recount-lost:s2', 820.5, NULL, '{DateTime.UtcNow.AddDays(-1):O}');"
                    + $"INSERT INTO ShiftEvents (kind, shift_id, source_id, amount, note, created_at) VALUES ('{ShiftEventsStore.KindClosingRecountLost}', 's0', 'recount-lost:s0', 99, NULL, '{DateTime.UtcNow.AddDays(-40):O}');"
                    + $"INSERT INTO ShiftEvents (kind, shift_id, source_id, amount, note, created_at) VALUES ('return', 's2', 'x', 5, NULL, '{DateTime.UtcNow:O}');";
                cmd.ExecuteNonQuery();
            }
            var own = ShiftEventsStore.ClosingRecountLostRecent().Count; // собственная база (владельца) этих событий не знает
            SiblingTillQueue.RootOverride = root;
            try
            {
                var seen = SiblingTillQueue.ClosingRecountLostRecent();
                seen.Count.Should().Be(2, "старше 14 суток и другие виды не считаются");
                seen.LastAmount.Should().BeApproximately(820.5, 0.01);
                own.Should().NotBe(2, "собственная база не используется");
                Directory.Delete(Path.Combine(root, "data"), true); // кассы нет — тихо 0
                SiblingTillQueue.ClosingRecountLostRecent().Count.Should().Be(0);
            }
            finally
            {
                SiblingTillQueue.RootOverride = null;
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    /// <summary>RememberLostClosingCash вызывается повторно (касса упала до снятия записи очереди закрытий) — событие одно, оповещение только в первый раз (без бота — просто без исключений).</summary>
    [Fact]
    public void RememberLostClosingCash_Twice_KeepsOneEvent()
    {
        var shiftId = Guid.NewGuid().ToString();
        var entry = new PendingShiftCloseStore.Entry { ShiftId = shiftId, ClosingCash = "1234.50" };
        var m = typeof(SyncService).GetMethod("RememberLostClosingCash", BindingFlags.NonPublic | BindingFlags.Static)!;
        m.Invoke(null, [entry]);
        m.Invoke(null, [entry]);
        ShiftEventsStore.ListForShift(shiftId, ShiftEventsStore.KindClosingRecountLost).Should().ContainSingle();
    }

    /// <summary>Закрытый без отправки чек больше не хранит полный код купона в снимке корзины.</summary>
    [Fact]
    public void CloseWithoutSending_StripsTheFullCouponCode()
    {
        var name = NewName("coupon-close");
        var id = QueueCouponReceipt(name);
        OfflinePendingSalesStore.Update(id, e => e.Status = OfflineSaleEntry.Failed);
        OfflinePendingSalesStore.CloseWithoutSending(id, "тест").Should().BeTrue();
        var closed = OfflinePendingSalesStore.TryGetById(id)!;
        closed.CartJson.Should().NotContain("NMC7K2M9XQ4HA").And.NotContain("promo_code").And.Contain(name);
        OfflinePendingSalesStore.StripPromoCode("не json promo_code").Should().Be("не json promo_code");
    }

    /// <summary>Старый путь не вызывает сервер: текст не «сервер не принял купон». Ключ не уходил — «сервер не получал»; уходил (в том числе пакетом) — «МОГЛА быть проведена».</summary>
    [Fact]
    public async Task OldPathGuard_CouponReceipt_TextIsNeutral_AndKnowsAboutBatch()
    {
        try
        {
            var fresh = QueueCouponReceipt(NewName("coupon-guard-new"));
            var sentByBatch = QueueCouponReceipt(NewName("coupon-guard-batch"), batchAttempted: true);
            // 2026-12-25 (ответ сервера #0024a): настройка «быстрая оплата» досылку больше не выключает — до защиты старого пути чек доводит корзина старого пути
            // (checkout не уходил): такой чек быстрый путь и пакет не берут.
            OfflinePendingSalesStore.Update(fresh, e => e.SyncCartId = Guid.NewGuid().ToString());
            OfflinePendingSalesStore.Update(sentByBatch, e => e.SyncCartId = Guid.NewGuid().ToString());
            typeof(SyncService).GetField("_batchMissing", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, true);
            await ReplayAsync();

            var a = OfflinePendingSalesStore.TryGetById(fresh)!;
            a.LastError.Should().Contain("Сервер этот чек не получал").And.NotContain("сервер не принял");
            OfflinePendingSalesStore.IsRejectedNotAccepted(a).Should().BeTrue();
            var b = OfflinePendingSalesStore.TryGetById(sentByBatch)!;
            OfflinePendingSalesStore.IsOutcomeUnknown(b).Should().BeTrue();
            b.LastError.Should().Contain("МОГЛА").And.NotContain("сервер не принял");
            Requests(_fake, "POST", "/api/main/pos/checkout/").Should().BeEmpty("сервер на этом пути не вызывался");
        }
        finally
        {
            ResetBatchMissing();
        }
    }

    /// <summary>Потерянный пересчёт: ключ события постоянный (по id смены) — повторная запись после сбоя не задваивает.</summary>
    [Fact]
    public void ClosingRecountLost_RecordedTwice_StaysOne()
    {
        var shiftId = Guid.NewGuid().ToString();
        ShiftEventsStore.Record(ShiftEventsStore.KindClosingRecountLost, shiftId, ShiftEventsStore.RecountLostKey(shiftId), 700, "closing_cash=700");
        ShiftEventsStore.Record(ShiftEventsStore.KindClosingRecountLost, shiftId, ShiftEventsStore.RecountLostKey(shiftId), 700, "closing_cash=700");
        ShiftEventsStore.ListForShift(shiftId, ShiftEventsStore.KindClosingRecountLost).Should().ContainSingle();
    }

    /// <summary>P2: потерянный пересчёт кассира виден в Telegram-сводке закрытия смены и в счётчике Сводки владельца (за 14 суток по всем сменам этого ПК).</summary>
    [Fact]
    public void ClosingRecountLost_IsInTheTelegramSummary_AndInTheOwnerCounter()
    {
        var shiftId = Guid.NewGuid().ToString();
        var before = ShiftEventsStore.ClosingRecountLostRecent().Count;
        var clean = TelegramBotService.BuildShiftSummary(new NurMarketKassa.Models.ShiftModel { Id = shiftId, ShiftNumber = "77", Cashier = "Айбек" }, 0m, 0m, "ТЕСТ");
        clean.Should().NotContain("закрыта сервером");

        ShiftEventsStore.Record(ShiftEventsStore.KindClosingRecountLost, shiftId, ShiftEventsStore.OperationKey(shiftId), 980.0, "closing_cash=980.00");
        var text = TelegramBotService.BuildShiftSummary(new NurMarketKassa.Models.ShiftModel { Id = shiftId, ShiftNumber = "77", Cashier = "Айбек" }, 0m, 0m, "ТЕСТ");
        text.Should().Contain("№77").And.Contain("закрыта сервером").And.Contain("сверьте с ящиком");
        var recent = ShiftEventsStore.ClosingRecountLostRecent();
        recent.Count.Should().Be(before + 1);
        recent.LastAmount.Should().BeApproximately(980.0, 0.01);
    }

    [Fact]
    public void EntryHasPromoCode_ReadsTheReceiptSnapshot()
    {
        var withPromo = new OfflineSaleEntry { CartJson = CouponCart("x") };
        var without = new OfflineSaleEntry { CartJson = CartJson([("y", 1, 10, 0)]) };
        var m = typeof(SyncService).GetMethod("EntryHasPromoCode", BindingFlags.NonPublic | BindingFlags.Static)!;
        ((bool)m.Invoke(null, [withPromo])!).Should().BeTrue();
        ((bool)m.Invoke(null, [without])!).Should().BeFalse();
        SyncService.CouponReplayReviewText("coupon_used").Should().Contain("Требует проверки").And.Contain("использованы");
    }

    // ── 2026-12-11 (ответ Умара 11.12): coupon_exhausted на повторе ключа — «повторите через несколько секунд тем же ключом», replayed = успех ──

    /// <summary>Только одиночные pos/checkout/ (без пакета checkout/batch/).</summary>
    private List<WireMock.Logging.ILogEntry> SingleCheckouts() => Requests(_fake, "POST", "/api/main/pos/checkout/")
        .Where(r => r.RequestMessage.Path.EndsWith("/pos/checkout/", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Ключ уже уходил, первая отправка ещё идёт на сервере и взяла последнее применение купона: повтор получил coupon_exhausted. Касса не считает чек отклонённым, а повторяет тот же ключ
    /// и получает 200 "replayed": true — чек проведён, второй продажи нет.</summary>
    [Fact]
    public async Task QuickReplay_CouponExhaustedOnRetryOfSentKey_RetriesSameKey_ReplayedIsSuccess()
    {
        var id = QueueCouponReceipt(NewName("coupon-exh-ok"), quickAttempted: true);
        CheckoutSequence((409, "{\"code\":\"coupon_exhausted\",\"retry_after\":1}"),
            (200, "{\"id\":\"sale-exh\",\"number\":8,\"status\":\"paid\",\"total\":\"180.00\",\"replayed\":true}"));
        await ReplayAsync();

        var sent = SingleCheckouts();
        sent.Should().HaveCount(2, "один повтор тем же ключом");
        sent.Select(r => r.RequestMessage.Headers?.FirstOrDefault(h => string.Equals(h.Key, "Idempotency-Key", StringComparison.OrdinalIgnoreCase)).Value?.FirstOrDefault())
            .Distinct().Should().ContainSingle().Which.Should().Be(id, "тот же ключ — не новая продажа");
        var held = OfflinePendingSalesStore.TryGetById(id);
        (held is null || held.CheckoutCompleted).Should().BeTrue("replayed: true — продажа уже проведена, чек закрыт");
        (held?.ReviewNeeded ?? false).Should().BeFalse();
    }

    /// <summary>Повторы кончились, а сервер всё ещё отвечает coupon_exhausted: не «отклонён», а «Требует проверки, исход неизвестен» (купон мог погасить этот же чек).</summary>
    [Fact]
    public async Task QuickReplay_CouponExhaustedKeepsComing_AfterRetries_IsOutcomeUnknown_NotRejected()
    {
        var id = QueueCouponReceipt(NewName("coupon-exh-unk"), quickAttempted: true);
        CheckoutSequence((409, "{\"code\":\"coupon_exhausted\",\"retry_after\":1}"));
        await ReplayAsync();

        SingleCheckouts().Should().HaveCount(1 + CheckoutIdempotency.MaxInProgressRetries, "повторы ограничены общим счётчиком");
        var held = OfflinePendingSalesStore.TryGetById(id)!;
        OfflinePendingSalesStore.IsOutcomeUnknown(held).Should().BeTrue();
        OfflinePendingSalesStore.IsRejectedNotAccepted(held).Should().BeFalse();
    }

    /// <summary>Ключ ни разу не уходил — coupon_exhausted окончательный (продажи нет): без повторов, «отклонён», как раньше.</summary>
    [Fact]
    public async Task QuickReplay_CouponExhausted_WhenKeyNeverSent_IsRejected_WithoutRetries()
    {
        var id = QueueCouponReceipt(NewName("coupon-exh-rej"));
        CheckoutSequence((409, "{\"code\":\"coupon_exhausted\"}"));
        await ReplayAsync();

        SingleCheckouts().Should().HaveCount(1);
        OfflinePendingSalesStore.IsRejectedNotAccepted(OfflinePendingSalesStore.TryGetById(id)!).Should().BeTrue();
    }

    /// <summary>Пакет: чек, уже уходивший пакетом, получил coupon_exhausted — не отказ, повтор пакетом на следующем проходе (счётчик отложений растёт); свежий чек — «отклонён».</summary>
    [Fact]
    public async Task BatchReplay_CouponExhaustedOnSentKey_IsDeferred_FreshIsRejected()
    {
        ResetBatchMissing();
        var sentBefore = QueueCouponReceipt(NewName("coupon-bexh-old"), batchAttempted: true);
        var fresh = QueueCouponReceipt(NewName("coupon-bexh-new"));
        RefuseBatch(409, "coupon_exhausted", sentBefore, fresh);
        var pause = SyncService.BatchCouponExhaustedPause;
        SyncService.BatchCouponExhaustedPause = TimeSpan.Zero;
        OfflinePendingSalesStore.Update(sentBefore, e => e.ReplayDeferrals = 5); // 2026-12-11 (аудит 11.12, п. 4): прошлые 500 не съедают повторы coupon_exhausted
        try
        {
            await ReplayAsync();
        }
        finally
        {
            ResetBatchMissing();
            SyncService.BatchCouponExhaustedPause = pause;
        }

        var old = OfflinePendingSalesStore.TryGetById(sentBefore)!;
        old.Status.Should().NotBe(OfflineSaleEntry.Failed, "первая отправка могла ещё идти — повтор тем же ключом");
        SyncService.BatchCouponExhaustedRetries.GetValueOrDefault(sentBefore).Should().BeGreaterThan(0, "свой счётчик повторов coupon_exhausted");
        old.ReplayDeferrals.Should().Be(5, "общий счётчик отложений coupon_exhausted не трогает");
        old.ReviewNeeded.Should().BeFalse();
        OfflinePendingSalesStore.IsRejectedNotAccepted(OfflinePendingSalesStore.TryGetById(fresh)!).Should().BeTrue();
    }

    [Fact]
    public void CouponExhausted_IsTheServerCode_CouponUsedStaysASynonymInTheText()
    {
        CouponsApi.IsExhaustedReason("coupon_exhausted").Should().BeTrue();
        CouponsApi.IsExhaustedReason("coupon_used").Should().BeFalse("для coupon_used прежнее поведение");
        CouponsApi.MessageFor("coupon_used").Should().Be(CouponsApi.MessageFor("coupon_exhausted"));
    }
}
