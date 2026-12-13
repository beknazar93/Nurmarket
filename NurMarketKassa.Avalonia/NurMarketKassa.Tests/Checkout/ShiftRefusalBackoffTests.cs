using System.Reflection;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-10 (жалоба бэкенда: касса зацикленно повторяет запросы с ответом 400 — «начать продажу»/«оплатить» без открытой смены ~85 раз в минуту, «закрыть смену», которую сервер
/// уже закрыл, ~3000 раз в день). Проверяем: пауза между повторами (RetryBackoff), чек в очереди НЕ удаляется и не шлётся каждый проход при ответе «смена не открыта» и снова уходит после
/// открытия смены; закрытие смены, которую сервер уже закрыл («Смена не открыта», код shift_closed), снимается с очереди, а неузнанный 400 по открытой смене остаётся с паузой.</summary>
[Collection("ServerFeatures")]
public sealed class ShiftRefusalBackoffTests : IDisposable
{
    private readonly FakeNurCrmServer _fake = new();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly List<string> _entryIds = new();
    private readonly List<string> _queuedShifts = new();

    public ShiftRefusalBackoffTests()
    {
        PosApp.AuthApi ??= Null<IAuthApiService>();
        PosApp.ActiveShiftId = null; // смена не открыта — именно так касса стоит после автозакрытия сервером
        ServerOutageMonitor.ResetForTests();
        SyncService.ResetRetryPauses();
    }

    public void Dispose()
    {
        try { OfflineDatabase.RemoveIds(_entryIds); } catch (Exception) { }
        foreach (var id in _queuedShifts)
            PendingShiftCloseStore.Remove(id);
        SyncService.ResetRetryPauses();
        ServerOutageMonitor.ResetForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        _fake.Dispose();
    }

    // ───────────── RetryBackoff ─────────────

    [Fact]
    public void Backoff_PausesGrow_AndStopAtTenMinutes()
    {
        var b = new RetryBackoff();
        var t0 = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);

        b.IsWaiting("a", t0).Should().BeFalse("первая попытка идёт сразу");
        b.RecordFailure("a", t0).Should().Be(TimeSpan.FromSeconds(30));
        b.RecordFailure("a", t0).Should().Be(TimeSpan.FromMinutes(1));
        b.RecordFailure("a", t0).Should().Be(TimeSpan.FromMinutes(2));
        b.RecordFailure("a", t0).Should().Be(TimeSpan.FromMinutes(5));
        b.RecordFailure("a", t0).Should().Be(TimeSpan.FromMinutes(10));
        b.RecordFailure("a", t0).Should().Be(TimeSpan.FromMinutes(10), "потолок — раз в 10 минут, не чаще");

        b.IsWaiting("a", t0.AddMinutes(9)).Should().BeTrue();
        b.IsWaiting("a", t0.AddMinutes(10)).Should().BeFalse("срок вышел — можно пробовать");
        b.IsWaiting("other", t0).Should().BeFalse("пауза у каждой записи своя");
    }

    [Fact]
    public void Backoff_ContextChange_ReleasesTheWait_AndClearWorks()
    {
        var b = new RetryBackoff();
        var t0 = DateTime.UtcNow;
        b.RecordFailure("a", t0, context: null);
        b.IsWaiting("a", t0.AddSeconds(1), context: null).Should().BeTrue("смена всё ещё не открыта");
        b.IsWaiting("a", t0.AddSeconds(1), context: "shift-1").Should().BeFalse("кассир открыл смену — повтор сразу");
        b.Count.Should().Be(0, "запись снята вместе с ожиданием");

        b.RecordFailure("b", t0);
        b.RecordFailure("c", t0);
        b.Clear("b");
        b.IsWaiting("b", t0).Should().BeFalse();
        b.IsWaiting("c", t0).Should().BeTrue();
        b.ClearAll();
        b.Count.Should().Be(0);
    }

    // ───────────── чек очереди при ответе «смена не открыта» ─────────────

    private void RefuseCheckout(string detail)
    {
        foreach (var path in new[] { "/api/main/pos/checkout/", "/api/main/pos/sales/start/", "/api/main/pos/checkout/batch/" })
            _fake.Server.Given(Request.Create().WithPath(path).UsingMethod("POST")).RespondWith(
                Response.Create().WithStatusCode(400).WithHeader("Content-Type", "application/json").WithBody("{\"detail\":\"" + detail + "\"}"));
    }

    private string QueueReceipt(string shiftId)
    {
        var name = "shiftwait-" + Guid.NewGuid().ToString("N")[..8];
        var entry = new OfflineSaleEntry
        {
            PaymentMethod = "cash", CashReceived = "30", ShiftId = shiftId, CartJson = CartJson([(name, 3, 10, 0)]),
            QuickCheckoutAttempted = true, // одним запросом с ключом = id записи (старый путь «начать продажу» сюда не идёт)
            CreatedAt = DateTimeOffset.Now.AddMinutes(-2),
        };
        OfflineDatabase.Append(entry);
        _entryIds.Add(entry.Id);
        return entry.Id;
    }

    private async Task<SyncService> NewSyncAsync()
    {
        var api = await LoggedInAsync(_fake);
        return new SyncService(new SalesApiService(api), DispatchProxy.Create<IAuthApiService, NurMarketKassa.Tests.ServerAnswers2811.CheckoutIdempotencyTests.AuthOnlineStub>(), null!, null!, new ShiftApiService(api), null!);
    }

    private static async Task PassAsync(SyncService sync)
    {
        try { await sync.ProbeNowAsync(); await sync.TriggerSyncNowAsync(); }
        catch (Exception) { /* у подставных служб нет каталога и т. п. — важен итог по чеку и число запросов */ }
    }

    private int CheckoutRequests() => Requests(_fake, "POST", "/api/main/pos/checkout/").Count + Requests(_fake, "POST", "/api/main/pos/sales/start/").Count;

    [Fact]
    public async Task ReceiptRefusedAsNoOpenShift_IsNotResentEveryPass_StaysInQueue_AndGoesAgainOnceShiftIsOpened()
    {
        RefuseCheckout("Смена не открыта. Сначала откройте смену на кассе, затем начните продажу");
        var id = QueueReceipt("offline-" + Guid.NewGuid());
        var sync = await NewSyncAsync();
        try
        {
            await PassAsync(sync);
            var afterFirst = CheckoutRequests();
            afterFirst.Should().BeGreaterThan(0, "первая попытка — сразу");
            OfflinePendingSalesStore.TryGetById(id)!.Status.Should().Be(OfflineSaleEntry.PendingSync, "чек — деньги: остаётся в очереди, не удаляется и не «отклонён навсегда»");

            for (var i = 0; i < 5; i++)
                await PassAsync(sync);
            CheckoutRequests().Should().Be(afterFirst, "пока смена не открыта, сервер повторами не долбим (раньше — каждый проход)");
            OfflinePendingSalesStore.TryGetById(id).Should().NotBeNull("чек по-прежнему в очереди");

            PosApp.ActiveShiftId = Guid.NewGuid().ToString(); // кассир открыл смену
            await PassAsync(sync);
            CheckoutRequests().Should().BeGreaterThan(afterFirst, "смену открыли — чек уходит сразу, без ожидания паузы");
        }
        finally
        {
            sync.Dispose();
        }
    }

    [Fact]
    public async Task ReceiptOfClosedShift_IsRebasedAndThenWaits_NotResentEveryPass()
    {
        RefuseCheckout("Смена закрыта");
        var id = QueueReceipt(Guid.NewGuid().ToString()); // обычная серверная смена, которую сервер уже закрыл
        var sync = await NewSyncAsync();
        try
        {
            await PassAsync(sync);
            OfflinePendingSalesStore.TryGetById(id)!.ShiftId.Should().StartWith("offline-closed-", "привязка к закрытой смене снята, чек ждёт новой смены");
            var afterFirst = CheckoutRequests();

            for (var i = 0; i < 5; i++)
                await PassAsync(sync);
            CheckoutRequests().Should().Be(afterFirst);
            OfflinePendingSalesStore.TryGetById(id)!.Status.Should().Be(OfflineSaleEntry.PendingSync);
        }
        finally
        {
            sync.Dispose();
        }
    }

    [Fact]
    public async Task ValidationRefusalOfReceipt_IsNotTreatedAsWaitForShift()
    {
        // 400 по товару (не про смену) — прежнее поведение: «Ошибка отправки», автоповторы по своим правилам; пауза «ждём смену» его не касается.
        RefuseCheckout("Товар не найден в каталоге");
        var id = QueueReceipt(Guid.NewGuid().ToString());
        var sync = await NewSyncAsync();
        try
        {
            await PassAsync(sync);
            OfflinePendingSalesStore.TryGetById(id)!.Status.Should().Be(OfflineSaleEntry.Failed, "отказ по существу, не про смену");
            SyncService.ShiftRefusalBackoff.Count.Should().Be(0);
        }
        finally
        {
            sync.Dispose();
        }
    }

    // ───────────── очередь закрытия смен ─────────────

    private string QueueClose()
    {
        var shiftId = Guid.NewGuid().ToString();
        PendingShiftCloseStore.Enqueue(shiftId, "100", "Сервер не принял");
        _queuedShifts.Add(shiftId);
        return shiftId;
    }

    [Theory]
    [InlineData("{\"detail\":\"Смена не открыта.\"}")]
    [InlineData("{\"status\":[\"Смена уже закрыта.\"]}")]
    [InlineData("{\"detail\":\"Shift is not open\"}")]
    [InlineData("{\"code\":\"shift_closed\",\"detail\":\"x\"}")]
    [InlineData("{\"code\":\"shift_not_open\",\"detail\":\"x\"}")]
    public async Task Close_ServerSaysShiftIsNotOpen_RemovedFromQueue_WithoutListLookup(string body)
    {
        var shiftId = Guid.NewGuid().ToString();
        _fake.Json("POST", "/api/construction/shifts/" + shiftId + "/close/", 400, body);
        var api = await LoggedInAsync(_fake);

        var closed = await ShiftCloseRetry.CloseAsync(new ShiftApiService(api), shiftId, "100.00", default);

        closed.Outcome.Should().Be(ShiftCloseOutcome.AlreadyClosed, "сервер сам закрыл смену (полночь / таймаут 24 ч) — закрывать больше нечего");
        Requests(_fake, "GET", "/api/construction/shifts").Should().BeEmpty("прямой признак — список открытых смен не нужен");
    }

    [Fact]
    public async Task Close_Unrecognized400_ShiftAbsentFromOpenList_IsAlreadyClosed()
    {
        var shiftId = Guid.NewGuid().ToString();
        _fake.Json("POST", "/api/construction/shifts/" + shiftId + "/close/", 400, "{\"detail\":\"Операция недоступна.\"}");
        _fake.Json("GET", "/api/construction/shifts/", 200, "{\"count\":0,\"next\":null,\"results\":[]}");
        var api = await LoggedInAsync(_fake);

        var closed = await ShiftCloseRetry.CloseAsync(new ShiftApiService(api), shiftId, "100.00", default);

        closed.Outcome.Should().Be(ShiftCloseOutcome.AlreadyClosed, "смены нет среди открытых — сервер её уже закрыл");
    }

    [Fact]
    public async Task Close_Unrecognized400_ShiftStillOpenOnServer_StaysFailed()
    {
        var shiftId = Guid.NewGuid().ToString();
        _fake.Json("POST", "/api/construction/shifts/" + shiftId + "/close/", 400, "{\"closing_cash\":[\"Введите число.\"]}");
        _fake.Json("GET", "/api/construction/shifts/", 200, "{\"count\":1,\"next\":null,\"results\":[{\"id\":\"" + shiftId + "\",\"status\":\"open\"}]}");
        var api = await LoggedInAsync(_fake);

        var closed = await ShiftCloseRetry.CloseAsync(new ShiftApiService(api), shiftId, "abc", default);

        closed.Outcome.Should().Be(ShiftCloseOutcome.Failed, "смена открыта, а закрытие не принято по сумме — запись остаётся (деньги кассира не теряем)");
    }

    [Fact]
    public async Task Close_NotFound404WithoutWords_ShiftAbsentFromOpenList_IsAlreadyClosed()
    {
        var shiftId = Guid.NewGuid().ToString();
        _fake.Json("POST", "/api/construction/shifts/" + shiftId + "/close/", 404, "{\"x\":1}");
        _fake.Json("POST", "/api/construction/shift/" + shiftId + "/close/", 404, "{\"x\":1}");
        _fake.Json("GET", "/api/construction/shifts/", 200, "{\"count\":0,\"next\":null,\"results\":[]}");
        var api = await LoggedInAsync(_fake);

        var closed = await ShiftCloseRetry.CloseAsync(new ShiftApiService(api), shiftId, "100.00", default);

        closed.Outcome.Should().Be(ShiftCloseOutcome.AlreadyClosed);
    }

    [Fact]
    public async Task CloseQueue_ShiftAlreadyClosedByServer_IsRemovedAfterFirstAttempt_NoRepeats()
    {
        var shiftId = QueueClose();
        _fake.Json("POST", "/api/construction/shifts/" + shiftId + "/close/", 400, "{\"detail\":\"Смена не открыта.\"}");
        var sync = await NewSyncAsync();
        try
        {
            await PassAsync(sync);
            await PassAsync(sync);
            await PassAsync(sync);

            PendingShiftCloseStore.TryGet(shiftId).Should().BeNull("сервер уже закрыл смену — запись убрана");
            Requests(_fake, "POST", "/shifts/" + shiftId + "/close/").Should().ContainSingle("одно обращение, дальше повторов нет");
        }
        finally
        {
            sync.Dispose();
        }
    }

    [Fact]
    public async Task CloseQueue_ServerKeepsRefusing_RepeatsOnlyWithPause_AndKeepsTheEntry()
    {
        var shiftId = QueueClose();
        _fake.Json("POST", "/api/construction/shifts/" + shiftId + "/close/", 400, "{\"closing_cash\":[\"Введите число.\"]}");
        _fake.Json("GET", "/api/construction/shifts/", 200, "{\"count\":1,\"next\":null,\"results\":[{\"id\":\"" + shiftId + "\",\"status\":\"open\"}]}");
        var sync = await NewSyncAsync();
        try
        {
            await PassAsync(sync);
            var afterFirst = Requests(_fake, "POST", "/shifts/" + shiftId + "/close/").Count;
            afterFirst.Should().BeGreaterThan(0);

            for (var i = 0; i < 4; i++)
                await PassAsync(sync);

            Requests(_fake, "POST", "/shifts/" + shiftId + "/close/").Count.Should().Be(afterFirst, "на каждом проходе (15 с) закрытие больше не повторяется — пауза 30 с и дальше");
            PendingShiftCloseStore.TryGet(shiftId).Should().NotBeNull("смена на сервере открыта — запись не теряем");
        }
        finally
        {
            sync.Dispose();
        }
    }
}
