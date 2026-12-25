using System.Reflection;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.Tests.ServerAnswers2811;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-25 (ответ сервера #0026a): ключ идемпотентности пишется в продажу в той же транзакции, повтор тем же ключом вернёт replayed или проведёт — второго чека нет.
/// Пакет, упавший целиком (HTTP 500 без results), — все его чеки по одному со своими прежними ключами, не старым путём. Отказ 4xx на ключ, который мог уйти, — подождать и повторить
/// тем же ключом, только потом разбирать как отказ.</summary>
[Collection("ServerFeatures")]
public sealed class ReplaySameKeyAfterUnknownTests : IDisposable
{
    private readonly FakeNurCrmServer _fake = new();
    private readonly string _shiftId = Guid.NewGuid().ToString();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly AppLanguage _savedLanguage = UserPreferences.Instance.Language;
    private readonly TimeSpan _savedWait = SyncService.KeySentRefusalWait;
    private readonly List<string> _names = new();

    public ReplaySameKeyAfterUnknownTests()
    {
        PosApp.ActiveShiftId = _shiftId;
        PosApp.AuthApi ??= Null<IAuthApiService>();
        UserPreferences.Instance.Language = AppLanguage.Russian;
        ServerOutageMonitor.ResetForTests();
        SetBatchMissing(false);
    }

    public void Dispose()
    {
        var ids = new List<string>();
        try
        {
            ids = OfflinePendingSalesStore.LoadAll().Where(e => _names.Any(n => e.CartJson.Contains(n, StringComparison.Ordinal))).Select(e => e.Id).ToList();
            OfflineDatabase.RemoveIds(ids);
        }
        catch (Exception) { }
        foreach (var id in ids)
            SyncService.KeySentRefusalSince.TryRemove(id, out _);
        SyncService.KeySentRefusalWait = _savedWait;
        SetBatchMissing(false);
        UserPreferences.Instance.Language = _savedLanguage;
        ServerOutageMonitor.ResetForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        _fake.Dispose();
    }

    private static void SetBatchMissing(bool value) =>
        typeof(SyncService).GetField("_batchMissing", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, value);

    private string Queue(string prefix, Action<OfflineSaleEntry>? setup = null)
    {
        var name = prefix + "-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        var entry = new OfflineSaleEntry
        {
            PaymentMethod = "cash", CashReceived = "30", CartJson = CartJson([(name, 3, 10, 0)]),
            ShiftId = _shiftId, CreatedAt = DateTimeOffset.Now.AddMinutes(-5),
        };
        setup?.Invoke(entry);
        OfflineDatabase.Append(entry);
        return entry.Id;
    }

    private async Task ReplayAsync()
    {
        ServerOutageMonitor.ResetForTests();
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

    /// <summary>pos/checkout/: ответ по номеру запроса (0, 1, …) — status и тело.</summary>
    private void QuickSequence(params (int Status, string Body)[] answers)
    {
        var calls = 0;
        _fake.Server.Given(Request.Create().WithPath("/api/main/pos/checkout/").UsingMethod("POST")).RespondWith(Response.Create().WithCallback(_ =>
        {
            var (status, body) = answers[Math.Min(Interlocked.Increment(ref calls) - 1, answers.Length - 1)];
            var message = new WireMock.ResponseMessage
            {
                StatusCode = status,
                BodyData = new WireMock.Util.BodyData { DetectedBodyType = WireMock.Types.BodyType.String, BodyAsString = body },
            };
            message.AddHeader("Content-Type", "application/json");
            return message;
        }));
    }

    private void StubLegacyStart() =>
        _fake.Json("POST", "/api/main/pos/sales/start/", 200, "{\"id\":\"" + Guid.NewGuid() + "\",\"status\":\"open\",\"items\":[]}");

    private static string Sale(bool replayed) =>
        "{\"id\":\"sale-" + Guid.NewGuid().ToString("N")[..8] + "\",\"number\":5,\"status\":\"paid\",\"total\":\"30.00\"" + (replayed ? ",\"replayed\":true" : "") + "}";

    private const string Shortage = "{\"code\":\"insufficient_stock\",\"detail\":\"Недостаточно остатка\"}";

    private bool Done(string id) => OfflinePendingSalesStore.TryGetById(id) is not { } e || e.CheckoutCompleted;

    // ───────────── 2. пакет упал целиком ─────────────

    [Fact]
    public async Task WholeBatch500_WithoutResults_EachReceiptGoesAlone_WithItsOwnKey_NotByLegacy()
    {
        var a = Queue("b500-a");
        var b = Queue("b500-b");
        _fake.Json("POST", "/api/main/pos/checkout/batch/", 500, "{\"detail\":\"Internal Server Error\"}");
        QuickSequence((200, Sale(replayed: true)), (201, Sale(replayed: false)));
        StubLegacyStart();

        await ReplayAsync();

        Requests(_fake, "POST", "/api/main/pos/checkout/batch/").Should().ContainSingle("пакет, упавший целиком, пакетом не повторяется");
        var singles = Requests(_fake, "POST", "/api/main/pos/checkout/").Where(r => !r.RequestMessage.Path.Contains("batch")).ToList();
        singles.Select(r => Header(r, "Idempotency-Key")).Should().BeEquivalentTo(new[] { a, b }, "каждый чек — по одному со своим прежним ключом");
        Requests(_fake, "POST", "/api/main/pos/sales/start/").Should().BeEmpty("ключ мог уйти — старым путём не идём");
        Done(a).Should().BeTrue();
        Done(b).Should().BeTrue();
    }

    [Fact]
    public async Task WholeBatch500_ThenClearRefusalAlone_DoesNotFallBackToLegacy()
    {
        SyncService.KeySentRefusalWait = TimeSpan.FromMinutes(5);
        var a = Queue("b500r-a");
        var b = Queue("b500r-b");
        _fake.Json("POST", "/api/main/pos/checkout/batch/", 500, "{\"detail\":\"Internal Server Error\"}");
        QuickSequence((400, Shortage));
        StubLegacyStart();

        await ReplayAsync();
        await ReplayAsync();

        Requests(_fake, "POST", "/api/main/pos/sales/start/").Should().BeEmpty("4xx на ключ, который мог уйти пакетом, на старый путь не уводит");
        Requests(_fake, "POST", "/api/main/pos/checkout/batch/").Should().ContainSingle();
        var e = OfflinePendingSalesStore.TryGetById(a)!;
        e.CheckoutCompleted.Should().BeFalse();
        e.QuickCheckoutAttempted.Should().BeTrue();
        e.BatchCheckoutAttempted.Should().BeTrue();
        SyncService.KeySentRefusalSince.ContainsKey(a).Should().BeTrue("чек ждёт повтора тем же ключом");
        SyncService.KeySentRefusalSince.ContainsKey(b).Should().BeTrue();
    }

    [Fact]
    public async Task BatchRow500_IsUnknown_ReceiptGoesAloneWithSameKey()
    {
        var a = Queue("row500-a");
        var b = Queue("row500-b");
        _fake.Json("POST", "/api/main/pos/checkout/batch/", 200,
            "{\"results\":[{\"idempotency_key\":\"" + a + "\",\"status\":500,\"detail\":\"boom\"},{\"idempotency_key\":\"" + b + "\",\"status\":201,\"sale\":{\"id\":\"s-b\"}}]}");
        QuickSequence((200, Sale(replayed: true)));
        StubLegacyStart();

        await ReplayAsync();

        var single = Requests(_fake, "POST", "/api/main/pos/checkout/").Where(r => !r.RequestMessage.Path.Contains("batch")).ToList();
        single.Should().ContainSingle();
        Header(single.Single(), "Idempotency-Key").Should().Be(a, "500 отката не гарантирует — повтор тем же ключом");
        Requests(_fake, "POST", "/api/main/pos/sales/start/").Should().BeEmpty();
        Done(a).Should().BeTrue();
        Done(b).Should().BeTrue();
    }

    // ───────────── 3. отказ 4xx на ключ, который мог уйти ─────────────

    [Fact]
    public async Task KeyMaybeSent_4xx_WaitsThenRetriesSameKey_SecondAnswerWins_NoLegacy()
    {
        SyncService.KeySentRefusalWait = TimeSpan.FromMinutes(5);
        SetBatchMissing(true); // одиночная досылка
        var id = Queue("race", e => e.QuickCheckoutAttempted = true); // первая отправка ушла без ответа
        QuickSequence((400, Shortage), (200, Sale(replayed: true)));
        StubLegacyStart();

        await ReplayAsync();
        await ReplayAsync(); // срок ожидания не вышел — сервер не дёргаем

        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().ContainSingle("после отказа на ключ, который мог уйти, повтор — только после паузы");
        var waiting = OfflinePendingSalesStore.TryGetById(id)!;
        waiting.CheckoutCompleted.Should().BeFalse();
        waiting.ReviewNeeded.Should().BeFalse("первый отказ ещё не повод для «Требует проверки»");
        OfflinePendingSalesStore.IsRejectedNotAccepted(waiting).Should().BeFalse("чек не показываем непроведённым");

        SyncService.KeySentRefusalWait = TimeSpan.Zero; // пауза вышла
        await ReplayAsync();

        var sent = Requests(_fake, "POST", "/api/main/pos/checkout/");
        sent.Should().HaveCount(2);
        sent.Select(r => Header(r, "Idempotency-Key")).Should().OnlyContain(k => k == id, "тот же ключ — новый ключ для того же чека не создаётся");
        Requests(_fake, "POST", "/api/main/pos/sales/start/").Should().BeEmpty("на старый путь после ушедшего ключа не переходим");
        Done(id).Should().BeTrue("первая отправка записалась — повтор вернул её (replayed)");
    }

    [Fact]
    public async Task KeyMaybeSent_4xxTwice_ThenOrdinaryRefusal_StillNoLegacy()
    {
        SyncService.KeySentRefusalWait = TimeSpan.Zero;
        SetBatchMissing(true);
        var id = Queue("race2", e => e.QuickCheckoutAttempted = true);
        QuickSequence((400, Shortage));
        StubLegacyStart();

        await ReplayAsync();
        await ReplayAsync();

        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().HaveCount(2, "один повтор тем же ключом после паузы");
        Requests(_fake, "POST", "/api/main/pos/sales/start/").Should().BeEmpty();
        var e = OfflinePendingSalesStore.TryGetById(id)!;
        e.CheckoutCompleted.Should().BeFalse();
        e.Status.Should().Be(OfflineSaleEntry.Failed, "второй отказ — дальше обычный разбор (человек решает)");
        (e.LastError ?? "").Should().NotContain("повторим тем же ключом", "второй раз не ждём — это уже ответ на повтор после паузы");
    }

    [Fact]
    public async Task KeyNeverSent_4xx_IsClear_NoWait()
    {
        SyncService.KeySentRefusalWait = TimeSpan.FromMinutes(5);
        SetBatchMissing(true);
        var id = Queue("clear");
        QuickSequence((400, Shortage));
        StubLegacyStart();

        await ReplayAsync();

        SyncService.KeySentRefusalSince.ContainsKey(id).Should().BeFalse("ключ ещё не уходил — отказ ясный, ждать нечего");
    }
}
