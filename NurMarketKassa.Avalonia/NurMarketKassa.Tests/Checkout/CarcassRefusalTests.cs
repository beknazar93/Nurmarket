using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using MediatR;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Coupons;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.Tests.ServerAnswers2811;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-19 (аудит 19.12, п. 3–4): сервер отказал по выбранной туше (carcass_not_found / carcass_conflict).
/// Живая оплата: ключ ещё не уходил — старый путь без carcass_id (FIFO) и тост кассиру на 5 языках; ключ мог уйти — повтор с другим телом запрещён.
/// Досылка из очереди: ключ ещё не уходил — старый путь без carcass_id; мог уйти — «Требует проверки, исход неизвестен» (одиночно и пакетом), второй продажи нет. Сервер — WireMock.</summary>
[Collection("ServerFeatures")]
public sealed class CarcassRefusalTests : IDisposable
{
    private readonly FakeNurCrmServer _fake = new();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly AppLanguage _savedLanguage = UserPreferences.Instance.Language;
    private readonly List<string> _names = new();

    public CarcassRefusalTests()
    {
        PosApp.ActiveShiftId = Guid.NewGuid().ToString();
        PosApp.AuthApi ??= Null<IAuthApiService>();
        UserPreferences.Instance.Language = AppLanguage.Russian;
        ServerOutageMonitor.ResetForTests();
        ServerCarcasses.ResetForTests();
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
        ServerCarcasses.ResetForTests();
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

    private string QueueReceipt(string name, bool quickAttempted = false, bool batchAttempted = false)
    {
        var entry = new OfflineSaleEntry
        {
            PaymentMethod = "cash", CashReceived = "200", CartJson = CartJson([(name, 2, 100, 0)]),
            QuickCheckoutAttempted = quickAttempted, BatchCheckoutAttempted = batchAttempted,
            CreatedAt = DateTimeOffset.Now.AddMinutes(-2),
        };
        OfflineDatabase.Append(entry);
        return entry.Id;
    }

    private void RefuseCheckout(int status, string body) =>
        _fake.Server.Given(Request.Create().WithPath("/api/main/pos/checkout/").UsingMethod("POST")).RespondWith(
            Response.Create().WithStatusCode(status).WithHeader("Content-Type", "application/json").WithBody(body));

    private void RefuseBatch(int status, string code, params string[] ids)
    {
        var rows = string.Join(",", ids.Select(id => "{\"idempotency_key\":\"" + id + "\",\"status\":" + status + ",\"code\":\"" + code + "\",\"detail\":\"Туша не найдена\"}"));
        _fake.Server.Given(Request.Create().WithPath("/api/main/pos/checkout/batch/").UsingMethod("POST")).RespondWith(
            Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"results\":[" + rows + "]}"));
    }

    private static void ResetBatchMissing() =>
        typeof(SyncService).GetField("_batchMissing", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, false);

    private async Task ReplayAsync()
    {
        var api = await LoggedInAsync(_fake);
        var sync = new SyncService(new SalesApiService(api), System.Reflection.DispatchProxy.Create<IAuthApiService, CheckoutIdempotencyTests.AuthOnlineStub>(), null!, null!, null!, null!);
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

    // ───────────────────────────── досылка из очереди ─────────────────────────────

    /// <summary>Ключ чека ещё ни разу не уходил (офлайн-чек без отметки) — отказ «ясный», продажи нет: чек идёт старым путём без carcass_id (FIFO), на проверку человеку не уходит.</summary>
    [Theory]
    [InlineData(409, "carcass_conflict")]
    [InlineData(404, "carcass_not_found")]
    [InlineData(400, "carcass_not_found")]
    public async Task QuickReplay_KeyNeverSent_CarcassRefusal_GoesTheOldWay_NotToReview(int status, string code)
    {
        var id = QueueReceipt(NewName("carcass-new"));
        RefuseCheckout(status, "{\"code\":\"" + code + "\",\"detail\":\"Туша не найдена\"}");
        await ReplayAsync();

        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().HaveCount(1, "быстрый путь пробовали один раз, по кругу не шлём");
        Requests(_fake, "POST", "/pos/sales/start/").Should().NotBeEmpty("старый путь (без carcass_id) начат — сервер спишет по FIFO");
        var held = OfflinePendingSalesStore.TryGetById(id);
        (held?.LastError ?? "").Should().NotContain("туша не найдена или занята", "это не «Требует проверки» из-за туши");
        if (held is not null)
            OfflinePendingSalesStore.IsOutcomeUnknown(held).Should().BeFalse("ключ не уходил — исход известен");
    }

    /// <summary>Ключ чека уже уходил (отметка QuickCheckoutAttempted — ответ мог потеряться): отказ по туше — «Требует проверки, исход неизвестен»; с другим телом (без carcass_id) НЕ шлём — двойной продажи нет.</summary>
    [Theory]
    [InlineData(409, "carcass_conflict")]
    [InlineData(404, "carcass_not_found")]
    public async Task QuickReplay_KeyMaybeSent_CarcassRefusal_NeedsReview_NoSecondBody(int status, string code)
    {
        var id = QueueReceipt(NewName("carcass-sent"), quickAttempted: true);
        RefuseCheckout(status, "{\"code\":\"" + code + "\",\"detail\":\"Туша не найдена\"}");
        // 2026-12-25 (ответ сервера #0026a): 4xx (кроме «временных» 409) на ключ, который мог уйти, — один повтор тем же ключом после паузы, потом разбор отказа.
        var savedWait = SyncService.KeySentRefusalWait;
        SyncService.KeySentRefusalWait = TimeSpan.Zero;
        try
        {
            await ReplayAsync();
            await ReplayAsync();
            await ReplayAsync();
        }
        finally
        {
            SyncService.KeySentRefusalWait = savedWait;
        }

        Requests(_fake, "POST", "/pos/sales/start/").Should().BeEmpty("старый путь без ключа создал бы вторую продажу, если первая отправка прошла");
        var sent = Requests(_fake, "POST", "/api/main/pos/checkout/");
        sent.Should().HaveCount(status == 409 ? 1 : 2, "отказ не повторяется по кругу (404 — один повтор тем же ключом после паузы)");
        sent.Select(r => r.RequestMessage.Body).Distinct().Should().ContainSingle("с другим телом не уходит");
        sent.Select(r => Header(r, "Idempotency-Key")).Distinct().Should().ContainSingle("и с другим ключом тоже");
        var held = OfflinePendingSalesStore.TryGetById(id)!;
        held.Status.Should().Be(OfflineSaleEntry.Failed);
        held.ReviewNeeded.Should().BeTrue();
        OfflinePendingSalesStore.IsOutcomeUnknown(held).Should().BeTrue("продажа могла быть проведена первой отправкой — есть «Проведён на сервере»");
        held.LastError.Should().Contain("Требует проверки").And.Contain("туша не найдена или занята").And.Contain("проверьте чек").And.Contain("МОГЛА");
    }

    /// <summary>Пакетная досылка: чек, уже уходивший пакетом, при отказе по туше — «исход неизвестен»; свежий чек (ключ не уходил) — по одному, старым путём без carcass_id.</summary>
    [Fact]
    public async Task BatchReplay_CarcassRefusal_ReviewForSentBefore_OldWayForFresh()
    {
        ResetBatchMissing();
        var sentBefore = QueueReceipt(NewName("carcass-batch-old"), batchAttempted: true);
        var fresh = QueueReceipt(NewName("carcass-batch-new"));
        RefuseBatch(409, "carcass_conflict", sentBefore, fresh);
        RefuseCheckout(409, "{\"code\":\"carcass_conflict\",\"detail\":\"Туша не найдена\"}");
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
        OfflinePendingSalesStore.IsOutcomeUnknown(old).Should().BeTrue("пакет с этим ключом уже уходил — исход неизвестен");
        old.ReviewNeeded.Should().BeTrue();
        old.LastError.Should().Contain("туша не найдена или занята").And.Contain("МОГЛА");
        var freshEntry = OfflinePendingSalesStore.TryGetById(fresh);
        (freshEntry?.LastError ?? "").Should().NotContain("туша не найдена или занята", "первая отправка: отказ ясный, чек идёт по одному старым путём");
    }

    // ───────────────────────────── живая оплата ─────────────────────────────

    private static async Task<(PosCheckoutResult? Result, string? Note, CouponRefusalCheckoutTests.ApiProxy Api)> QuickAsync(Func<ApiException> refuse)
    {
        PosApp.ActiveShiftId = Guid.NewGuid().ToString();
        var cart = MakeCart(CartJson([("Говядина-" + Guid.NewGuid().ToString("N")[..6], 2, 100, 0)]));
        var api = DispatchProxy.Create<CouponRefusalCheckoutTests.ITestSalesApi, CouponRefusalCheckoutTests.ApiProxy>();
        ((CouponRefusalCheckoutTests.ApiProxy)(object)api).Refuse = refuse;
        var svc = new PosCheckoutService(cart, api, Null<IShiftApiService>(), Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
        var request = new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "200", PrintReceipt = false, ExpectedTotal = 200 };
        var m = typeof(PosCheckoutService).GetMethod("TryQuickCheckoutAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var task = (Task)m.Invoke(svc, new object[] { request, CancellationToken.None, CancellationToken.None, TimeSpan.FromSeconds(30) })!;
        await task;
        var result = (PosCheckoutResult?)task.GetType().GetProperty("Result")!.GetValue(task);
        var note = (string?)typeof(PosCheckoutService).GetField("_quickCarcassFallbackNote", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(svc);
        return (result, note, (CouponRefusalCheckoutTests.ApiProxy)(object)api);
    }

    private static ApiException Refusal(int status, string body) => new("srv", status, JsonDocument.Parse(body).RootElement.Clone());

    /// <summary>Первая отправка ключа, сервер отказал по туше — продажи нет: быстрый путь уступает старому (null, без carcass_id), кассиру подготовлен тост про FIFO. 409 не считается «временным» и не крутится тем же ключом.</summary>
    [Theory]
    [InlineData(409, """{"code":"carcass_conflict"}""")]
    [InlineData(404, """{"code":"carcass_not_found"}""")]
    [InlineData(400, """{"code":"carcass_not_found"}""")]
    public async Task LiveCheckout_CarcassRefusal_FirstSend_FallsBackToFifo_WithToastNote(int status, string body)
    {
        var (result, note, api) = await QuickAsync(() => Refusal(status, body));

        result.Should().BeNull("null — старый путь без carcass_id, сервер спишет по FIFO");
        api.Bodies.Should().ContainSingle("409 carcass_conflict не повторяется тем же ключом");
        note.Should().Be("Туша не найдена — продано по очереди прихода."); // 2026-12-22: без «FIFO»
    }

    /// <summary>Тост про списание по очереди — на пяти языках, все разные. 2026-12-22 (аудит, удобство): кассиру без слова «FIFO».</summary>
    [Fact]
    public void FallbackToast_IsTranslatedToFiveLanguages()
    {
        var seen = new HashSet<string>();
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UserPreferences.Instance.Language = lang;
            var text = ServerCarcasses.FallbackToast();
            text.Should().NotContain("FIFO", lang.ToString());
            text.Should().NotBeNullOrWhiteSpace();
            seen.Add(text).Should().BeTrue($"текст для {lang} свой");
        }
    }

    /// <summary>Разбор отказа в строке результата пакета: код в code / error или в тексте.</summary>
    [Theory]
    [InlineData("""{"status":409,"code":"carcass_conflict"}""", true)]
    [InlineData("""{"status":404,"error":"carcass_not_found"}""", true)]
    [InlineData("""{"status":400,"detail":"carcass_not_found: туша 12"}""", true)]
    [InlineData("""{"status":400,"code":"insufficient_stock"}""", false)]
    public void IsRefusalPayload_RecognisesCarcassCodes(string json, bool expected) =>
        ServerCarcasses.IsRefusalPayload(JsonDocument.Parse(json).RootElement).Should().Be(expected);
}
