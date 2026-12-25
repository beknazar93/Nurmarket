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

namespace NurMarketKassa.Tests.ServerStrict;

/// <summary>2026-12-05 (строгий режим сервера), пункты 1-4: 409 total_mismatch и 403 can_* на чеке очереди — «Требует проверки», очередь идёт дальше;
/// «Расход» онлайн уходит скидкой на чек (не строкой и не дважды), в досылке "offline": true — строкой; shift_not_owned распознаётся по коду на любом языке.
/// Сервер — WireMock.</summary>
[Collection("ServerFeatures")]
public sealed class StrictModeCheckoutTests : IDisposable
{
    // 2026-12-25: с 1.18.15 «Продавать без остатка» по умолчанию выключена; эти тесты проверяют фоновую оплату при включённой настройке (как было по умолчанию) — ставим явно.
    private readonly bool _savedSellWithoutStock = UserPreferences.Instance.SellWithoutStock;
    private readonly FakeNurCrmServer _fake = new();
    private readonly string _shiftId = Guid.NewGuid().ToString();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly AppLanguage _savedLanguage = UserPreferences.Instance.Language;
    private readonly List<string> _names = new();

    public StrictModeCheckoutTests()
    {
        UserPreferences.Instance.SellWithoutStock = true;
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
        UserPreferences.Instance.Language = _savedLanguage;
        ServerCapabilities.ResetMemoryForTests();
        ServerOutageMonitor.ResetForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        _fake.Dispose();
    }

    private async Task<PosCheckoutService> ServiceAsync(string cartJson)
    {
        var api = await LoggedInAsync(_fake);
        return new PosCheckoutService(MakeCart(cartJson), new SalesApiService(api), new ShiftApiService(api),
            Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
    }

    private string NewName(string prefix)
    {
        var name = prefix + "-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        return name;
    }

    private static PosCheckoutRequest Cash(double due, bool background) => new()
    {
        PaymentMethod = "cash", CashReceived = due.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
        PrintReceipt = false, ExpectedTotal = due, BackgroundSend = background,
    };

    /// <summary>Чек: товар на 100 (2 × 50) и строка «Расход» с минусом; при необходимости — уже стоящая скидка на чек.</summary>
    private static string ExpenseCart(string name, double expense, double orderDiscount = 0)
    {
        var items = new JsonArray
        {
            new JsonObject { ["product_id"] = Guid.NewGuid().ToString(), ["server_is_weight"] = false, ["product_name"] = name, ["quantity"] = 2, ["unit_price"] = 50, ["line_total"] = 100 },
            new JsonObject { ["id"] = "custom-1", ["is_custom"] = true, ["product_name"] = "Расход " + name, ["name"] = "Расход " + name, ["quantity"] = 1, ["unit_price"] = -expense, ["line_total"] = -expense },
        };
        var root = new JsonObject { ["items"] = items };
        if (orderDiscount > 0)
            root["order_discount_total"] = orderDiscount;
        return root.ToJsonString();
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

    /// <summary>pos/checkout/: ответ выбирается по телу запроса; тела запоминаются.</summary>
    private List<string> Checkout(Func<string, (int Status, string Body)> answer)
    {
        var bodies = new List<string>();
        var response = Response.Create().WithCallback(request =>
        {
            var sent = request.Body ?? "";
            lock (bodies)
                bodies.Add(sent);
            var (status, body) = answer(sent);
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

    private static string Ok(double total) => "{\"id\":\"sale-" + Guid.NewGuid().ToString("N")[..8] + "\",\"number\":7,\"status\":\"paid\",\"total\":\""
        + total.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "\"}";

    /// <summary>Чек «quantity × 10» наличными в фоновой отправке; возвращает id записи очереди.</summary>
    private async Task<string> QueueAsync(string name, int quantity = 3)
    {
        var service = await ServiceAsync(CartJson([(name, quantity, 10, 0)]));
        var result = await service.CheckoutAsync(Cash(quantity * 10, background: true));
        result.SentInBackground.Should().BeTrue(result.ErrorMessage);
        return OfflinePendingSalesStore.LoadAll().Single(e => e.CartJson.Contains(name, StringComparison.Ordinal)).Id;
    }

    private static bool Done(string id) => OfflinePendingSalesStore.TryGetById(id) is not { } e || e.CheckoutCompleted;

    // ------------------------------------------------------------------ 1. total_mismatch

    [Fact]
    public async Task Item1_TotalMismatchOnQueuedReceipt_NeedsReview_AndTheNextReceiptStillGoes()
    {
        // чеки различаются в теле запроса по ожидаемой сумме (названия товаров быстрый путь не шлёт)
        var bodies = Checkout(body => body.Contains("\"70.00\"", StringComparison.Ordinal)
            ? (409, "{\"code\":\"total_mismatch\",\"detail\":\"Сумма изменилась\",\"expected_total\":\"70.00\",\"server_total\":\"77.00\"}")
            : (200, Ok(40)));
        var firstId = await QueueAsync(NewName("strict-mismatch"), 7);
        var secondId = await QueueAsync(NewName("strict-after"), 4);

        await ReplayAsync();
        await ReplayAsync();

        var held = OfflinePendingSalesStore.TryGetById(firstId);
        held.Should().NotBeNull("чек не теряется");
        held!.ReviewNeeded.Should().BeTrue();
        held.Status.Should().Be(OfflineSaleEntry.Failed);
        held.LastError.Should().Contain("Требует проверки");
        Done(secondId).Should().BeTrue("чек новее не держится за отклонённым");
        bodies.Count(b => b.Contains("\"70.00\"", StringComparison.Ordinal)).Should().Be(1, "повтор тем же телом ничего не изменит");
        var sent = (JsonObject)JsonNode.Parse(bodies[0])!;
        sent["offline"]!.GetValue<bool>().Should().BeTrue("фоновая досылка помечена офлайн-продажей");
        sent["sold_at"].Should().NotBeNull();
    }

    // 2026-12-18 (аудит 18.12): досылка из очереди не шлёт expected_total — иначе сменившаяся на сайте цена даёт 409 total_mismatch, и чек с взятыми деньгами уходит «на проверку».
    [Fact]
    public async Task Replay_DoesNotSendExpectedTotal_ReceiptGoesThrough_WhileOnlineBodyKeepsIt()
    {
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PosQuote); // с этим признаком онлайн-тело несёт expected_total
        var name = NewName("strict-replay-total");
        var cart = CartJson([(name, 3, 10, 0)]);
        var online = QuickCheckoutBody.TryBuild(cart, "cash", "30.00", null, null, _shiftId, null, false, null, false, out _)!;
        online["expected_total"]!.ToString().Should().Be("30.00", "онлайн-оплата сверяется с сервером как раньше");

        // сервер «поменял цену»: на любой запрос с expected_total отвечает 409, без него — проводит по 35
        var bodies = Checkout(body => body.Contains("expected_total", StringComparison.Ordinal)
            ? (409, "{\"code\":\"total_mismatch\",\"detail\":\"Сумма изменилась\",\"expected_total\":\"30.00\",\"server_total\":\"35.00\"}")
            : (200, Ok(35)));
        var id = await QueueAsync(name, 3);

        await ReplayAsync();

        bodies.Should().NotBeEmpty();
        bodies.Should().OnlyContain(b => !b.Contains("expected_total", StringComparison.Ordinal), "досылка expected_total не шлёт");
        var sent = (JsonObject)JsonNode.Parse(bodies[0])!;
        sent["offline"]!.GetValue<bool>().Should().BeTrue();
        Done(id).Should().BeTrue("чек проведён по итогу сервера, а не ушёл в «Требует проверки»");
        OfflinePendingSalesStore.TryGetById(id)?.ReviewNeeded.Should().NotBe(true);
    }

    [Fact]
    public void ReplayBody_HasNoExpectedTotal_AndLocalTotalIsWhatTheCashierTook()
    {
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PosQuote);
        var entry = new OfflineSaleEntry { CartJson = CartJson([(NewName("strict-replay-body"), 2, 50, 0)]), PaymentMethod = "cash", CashReceived = "100.00", CreatedAt = DateTimeOffset.Now.AddMinutes(-20) };

        var body = SyncService.BuildQuickReplayBody(entry)!;

        body.ContainsKey("expected_total").Should().BeFalse();
        body["offline"]!.GetValue<bool>().Should().BeTrue();
        QuickCheckoutBody.LocalTotal(body).Should().Be(100d, "итог кассы считается по самому телу и без expected_total");
    }

    [Theory]
    [InlineData("{\"id\":\"s1\",\"total\":\"35.00\"}", 30d, true)]
    [InlineData("{\"id\":\"s1\",\"total\":\"30.00\"}", 30d, false)]
    [InlineData("{\"id\":\"s1\",\"total\":\"30.01\"}", 30d, false)]
    [InlineData("{\"sale\":{\"id\":\"s1\",\"total\":30.5}}", 30d, true)]
    [InlineData("{\"id\":\"s1\"}", 30d, false)]
    public void TotalDifference_IsReportedOnlyWhenServerTotalDiffers(string response, double sent, bool expected)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(response);

        var note = CheckoutWarnings.TotalDifferenceNote("e1", "s1", CheckoutWarnings.ServerTotal(doc.RootElement), sent);

        (note is not null).Should().Be(expected);
        if (expected)
            note.Should().Contain("итог сервера").And.Contain("итог кассы");
    }

    // 2026-12-18 (ответ сервера 18.12): 201 + warnings[total_mismatch {expected, server}] — цифры сервера приоритетнее локального расчёта кассы.
    [Theory]
    [InlineData("{\"id\":\"s1\",\"total\":\"30.00\",\"warnings\":[{\"code\":\"total_mismatch\",\"expected\":\"100.00\",\"server\":\"105.50\"}]}", 30d, true, "105.50", "100.00")]
    [InlineData("{\"id\":\"s1\",\"warnings\":[{\"code\":\"total_mismatch\",\"expected\":100,\"server\":95}]}", null, true, "95.00", "100.00")]
    [InlineData("{\"id\":\"s1\",\"total\":\"30.00\",\"warnings\":[{\"code\":\"total_mismatch\",\"expected\":\"30.00\",\"server\":\"30.00\"}]}", 30d, false, "", "")]
    [InlineData("{\"id\":\"s1\",\"total\":\"35.00\",\"warnings\":[{\"code\":\"below_cost\",\"index\":0}]}", 30d, true, "35.00", "30.00")]
    [InlineData("{\"id\":\"s1\",\"warnings\":[{\"code\":\"total_mismatch\"}]}", null, false, "", "")]
    public void ReplayTotalMismatchWarning_TakesServerFiguresOverLocalOnes(string response, double? sent, bool expectNote, string server, string cash)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(response);

        var note = CheckoutWarnings.ReplayDifferenceNote("e1", "s1", doc.RootElement, sent);

        (note is not null).Should().Be(expectNote);
        if (expectNote)
            note.Should().Contain("итог сервера " + server).And.Contain("итог кассы " + cash);
    }

    // ------------------------------------------------------------------ 2. «Расход» и negative_price

    [Theory]
    [InlineData(30, 0, 70, "30.00")]
    [InlineData(30, 10, 60, "40.00")]
    public async Task Item2_OnlineExpenseGoesAsOrderDiscount_NeverAsNegativeLine(double expense, double orderDiscount, double due, string sentDiscount)
    {
        var bodies = Checkout(_ => (200, Ok(due)));
        var name = NewName("strict-expense");
        var service = await ServiceAsync(ExpenseCart(name, expense, orderDiscount));
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PosQuote); // с этим признаком касса шлёт expected_total — он обязан сойтись

        var result = await service.CheckoutAsync(Cash(due, background: false));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        bodies.Should().ContainSingle();
        var body = (JsonObject)JsonNode.Parse(bodies[0])!;
        body["order_discount_total"]!.ToString().Should().Be(sentDiscount, "расход и уже стоящая скидка — одной суммой, один раз");
        body["expected_total"]!.ToString().Should().Be(due.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        var lines = (JsonArray)body["items"]!;
        lines.Should().ContainSingle("строки с минусом в запросе нет");
        bodies[0].Should().NotContain("\"-");
        Requests(_fake, "POST", "custom-item").Should().BeEmpty();
    }

    [Fact]
    public async Task Item2_QueuedExpenseKeepsTheNegativeLine_WithoutOrderDiscount()
    {
        var bodies = Checkout(_ => (200, Ok(70)));
        var name = NewName("strict-expense-queued");
        var service = await ServiceAsync(ExpenseCart(name, 30));

        var result = await service.CheckoutAsync(Cash(70, background: true));
        result.SentInBackground.Should().BeTrue(result.ErrorMessage);
        await ReplayAsync();

        bodies.Should().ContainSingle();
        var body = (JsonObject)JsonNode.Parse(bodies[0])!;
        body["offline"]!.GetValue<bool>().Should().BeTrue();
        var lines = (JsonArray)body["items"]!;
        lines.Should().HaveCount(2, "офлайн-продажу со строкой минуса сервер принимает сам");
        bodies[0].Should().Contain("\"-30.00\"");
        var discount = body["order_discount_total"]?.ToString();
        (discount is null || discount is "0" or "0.00").Should().BeTrue("строка и скидка одновременно вычли бы расход дважды, а пришло " + discount);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(130)]
    public async Task Item2_ExpenseNotSmallerThanGoods_IsNotSent_AndSaysWhy(double expense)
    {
        var bodies = Checkout(_ => (200, Ok(0)));
        var name = NewName("strict-expense-zero");
        var service = await ServiceAsync(ExpenseCart(name, expense));

        var result = await service.CheckoutAsync(Cash(0, background: false));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Be(ExpenseLines.UnpayableText());
        bodies.Should().BeEmpty();
        Requests(_fake, "POST", "custom-item").Should().BeEmpty();
        OfflinePendingSalesStore.LoadAll().Should().NotContain(e => e.CartJson.Contains(name, StringComparison.Ordinal), "и в очередь такой чек не встаёт");
    }

    // ------------------------------------------------------------------ 3. 403 по праву can_*

    [Fact]
    public async Task Item3_DeniedRightOnQueuedReceipt_NeedsReview_AndTheNextReceiptStillGoes()
    {
        var bodies = Checkout(body => body.Contains("\"70.00\"", StringComparison.Ordinal)
            ? (403, "{\"code\":\"permission_denied\",\"required\":\"can_use_pos\",\"detail\":\"Нет права\"}")
            : (200, Ok(40)));
        var firstId = await QueueAsync(NewName("strict-right"), 7);
        var secondId = await QueueAsync(NewName("strict-right-after"), 4);

        await ReplayAsync();
        await ReplayAsync();

        var held = OfflinePendingSalesStore.TryGetById(firstId)!;
        held.ReviewNeeded.Should().BeTrue();
        held.Status.Should().Be(OfflineSaleEntry.Failed);
        held.LastError.Should().Contain("can_use_pos");
        Done(secondId).Should().BeTrue("один отказ по праву не держит очередь");
        bodies.Count(b => b.Contains("\"70.00\"", StringComparison.Ordinal)).Should().Be(1);
    }

    // ------------------------------------------------------------------ 4. shift_not_owned на tr/uz

    [Theory]
    [InlineData(AppLanguage.Turkish)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task Item4_ShiftNotOwnedIsRecognisedByCode_InAnyLanguage(AppLanguage language)
    {
        UserPreferences.Instance.Language = language;
        Checkout(_ => (403, "{\"code\":\"shift_not_owned\",\"detail\":\"x\"}"));
        var name = NewName("strict-shift");
        var id = await QueueAsync(name);

        await ReplayAsync();

        var after = OfflinePendingSalesStore.TryGetById(id)!;
        after.Status.Should().Be(OfflineSaleEntry.PendingSync, "чек ждёт своей смены, а не стоит как «нет прав»");
        after.ShiftId.Should().Be("offline-closed-" + _shiftId, "привязка к чужой смене снята");
        after.ReviewNeeded.Should().BeFalse();
    }

    // ------------------------------------------------------------------ 8. 426 client_outdated

    [Fact]
    public async Task Item8_OutdatedClient_KeepsQueuedReceipt_AndSaysUpdate()
    {
        Checkout(_ => (426, "{\"code\":\"client_outdated\",\"detail\":\"Update required\"}"));
        var name = NewName("strict-426");
        var id = await QueueAsync(name);

        await ReplayAsync();
        await ReplayAsync();

        var after = OfflinePendingSalesStore.TryGetById(id);
        after.Should().NotBeNull("чек не теряется");
        after!.Status.Should().Be(OfflineSaleEntry.PendingSync);
        after.ReviewNeeded.Should().BeFalse();
        after.LastError.Should().Be(ServerErrorCodes.ClientOutdatedText());

        _fake.Server.ResetMappings();
        _fake.StubLogin();
        _fake.StubProfile();
        Checkout(_ => (200, Ok(30)));
        await ReplayAsync();
        Done(id).Should().BeTrue("после обновления программы чек уходит сам");
    }
}
