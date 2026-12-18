using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Shift;

/// <summary>2026-12-17 («Нур маркет»: сервер всю ночь и день отвечал очереди чеков 400 shift_closed, касса повторяла «checkout + sales/start» каждые ~90 с, 87 чеков ушли как офлайн, кассир не знал).
/// Проверяем: автозакрытие смены сервером ночью замечается сверкой (утро — продажа требует открыть смену); отказ shift_closed из очереди — ОДНО оповещение, общая пауза для всех чеков, нет повторов
/// на каждом проходе, повтор не чаще раза в 15 минут, после открытия смены очередь уходит сразу, чеки не удаляются; без связи (сервер молчит) пауза и оповещение не включаются — офлайн-продажа работает как раньше.</summary>
[Collection("ServerFeatures")]
public sealed class ShiftQueueGateTests : IDisposable
{
    private const string ShiftClosedBody = "{\"code\":\"shift_closed\",\"detail\":\"Смена закрыта\",\"data\":{\"last_shift\":{\"shift_id\":\"s-16\",\"closed_at\":\"2026-12-16T17:19:00Z\",\"close_reason\":\"auto_midnight\",\"closed_by\":\"system\"}}}";

    private readonly FakeNurCrmServer _fake = new();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly string? _savedCashbox = PosApp.PosCashboxId;
    private readonly List<string> _entryIds = new();
    private readonly List<(LastShiftInfo? Last, int Queued)> _notices = new();
    private DateTime _now = new(2026, 12, 17, 6, 0, 0, DateTimeKind.Utc);

    public ShiftQueueGateTests()
    {
        PosApp.AuthApi ??= Null<IAuthApiService>();
        PosApp.ActiveShiftId = null;
        PosApp.PosCashboxId = null;
        ServerOutageMonitor.ResetForTests();
        SyncService.ResetRetryPauses();
        ShiftQueueGate.Clear();
        ShiftQueueGate.UtcNow = () => _now;
        ShiftQueueGate.ClosedByServer += OnNotice;
    }

    private void OnNotice(LastShiftInfo? last, int queued) => _notices.Add((last, queued));

    public void Dispose()
    {
        ShiftQueueGate.ClosedByServer -= OnNotice;
        ShiftQueueGate.UtcNow = () => DateTime.UtcNow;
        ShiftQueueGate.Clear();
        try { OfflineDatabase.RemoveIds(_entryIds); } catch (Exception) { }
        SyncService.ResetRetryPauses();
        ServerOutageMonitor.ResetForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.PosCashboxId = _savedCashbox;
        PosApp.AuthApi = _savedAuth;
        _fake.Dispose();
    }

    private void RefuseCheckout(string body)
    {
        foreach (var path in new[] { "/api/main/pos/checkout/", "/api/main/pos/sales/start/", "/api/main/pos/checkout/batch/" })
            _fake.Server.Given(Request.Create().WithPath(path).UsingMethod("POST")).RespondWith(
                Response.Create().WithStatusCode(400).WithHeader("Content-Type", "application/json").WithBody(body));
    }

    private string QueueReceipt(string shiftId)
    {
        var name = "gate-" + Guid.NewGuid().ToString("N")[..8];
        var entry = new OfflineSaleEntry
        {
            PaymentMethod = "cash", CashReceived = "30", ShiftId = shiftId, CartJson = CartJson([(name, 3, 10, 0)]),
            QuickCheckoutAttempted = true,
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
        catch (Exception) { /* у подставных служб нет каталога и т. п. — важен итог по чекам и число запросов */ }
    }

    private int ServerCalls() =>
        Requests(_fake, "POST", "/api/main/pos/checkout/").Count + Requests(_fake, "POST", "/api/main/pos/sales/start/").Count;

    // ───────────── очередь: общая пауза и одно оповещение ─────────────

    [Fact]
    public async Task ShiftClosedFromServer_ManyReceipts_OneNotice_NoRepeatEveryPass_ReceiptsKept()
    {
        RefuseCheckout(ShiftClosedBody);
        var stale = Guid.NewGuid().ToString(); // касса считает эту смену открытой, сервер её уже закрыл (автозакрытие ночью)
        PosApp.ActiveShiftId = stale;
        var ids = Enumerable.Range(0, 5).Select(_ => QueueReceipt(stale)).ToList();
        var sync = await NewSyncAsync();
        try
        {
            await PassAsync(sync);
            var afterFirst = ServerCalls();
            afterFirst.Should().BeGreaterThan(0, "первая попытка — сразу");
            _notices.Should().ContainSingle("кассиру — одно оповещение «смена закрыта», а не на каждый отказ");
            _notices[0].Last.Should().NotBeNull("сервер прислал last_shift");
            _notices[0].Last!.CloseReason.Should().Be(LastShiftInfo.AutoMidnight);
            ShiftRefusal.ClosedNote(_notices[0].Last).Should().Contain("автоматически в полночь");

            for (var i = 0; i < 8; i++)
                await PassAsync(sync);
            ServerCalls().Should().Be(afterFirst, "пока смена не открыта, ни один из чеков сервер не долбит (раньше каждый проход пробовал следующий чек — запрос каждые ~90 с)");
            _notices.Should().ContainSingle();
            foreach (var id in ids)
                OfflinePendingSalesStore.TryGetById(id)?.Status.Should().Be(OfflineSaleEntry.PendingSync, "чеки — деньги: остаются в очереди, не удаляются");
        }
        finally
        {
            sync.Dispose();
        }
    }

    [Fact]
    public async Task ShiftClosed_RetryNotMoreOftenThan15Minutes_NoSecondNotice()
    {
        RefuseCheckout(ShiftClosedBody);
        PosApp.ActiveShiftId = null;
        var ids = Enumerable.Range(0, 3).Select(_ => QueueReceipt("offline-" + Guid.NewGuid())).ToList();
        var sync = await NewSyncAsync();
        try
        {
            await PassAsync(sync);
            var afterFirst = ServerCalls();
            _now = _now.AddMinutes(14);
            await PassAsync(sync);
            ServerCalls().Should().Be(afterFirst, "14 минут — ещё рано");

            _now = _now.AddMinutes(2); // 16 минут от отказа
            await PassAsync(sync);
            ServerCalls().Should().BeGreaterThan(afterFirst, "прошло 15 минут — одна пробная отправка");
            var afterRetry = ServerCalls();
            await PassAsync(sync);
            await PassAsync(sync);
            ServerCalls().Should().Be(afterRetry, "снова отказ — снова пауза 15 минут");
            _notices.Should().ContainSingle("оповещение — один раз за эпизод, не на каждый повтор");
            foreach (var id in ids)
                OfflinePendingSalesStore.TryGetById(id).Should().NotBeNull();
        }
        finally
        {
            sync.Dispose();
        }
    }

    [Fact]
    public async Task ShiftOpened_ReleasesQueueImmediately()
    {
        RefuseCheckout(ShiftClosedBody);
        PosApp.ActiveShiftId = null;
        QueueReceipt("offline-" + Guid.NewGuid());
        QueueReceipt("offline-" + Guid.NewGuid());
        var sync = await NewSyncAsync();
        try
        {
            await PassAsync(sync);
            var afterFirst = ServerCalls();
            await PassAsync(sync);
            ServerCalls().Should().Be(afterFirst);
            ShiftQueueGate.IsActive.Should().BeTrue();

            PosApp.ActiveShiftId = Guid.NewGuid().ToString(); // кассир открыл смену (shifts/open прошёл)
            await PassAsync(sync);
            ServerCalls().Should().BeGreaterThan(afterFirst, "смену открыли — чеки уходят сразу, без ожидания 15 минут");
        }
        finally
        {
            sync.Dispose();
        }
    }

    [Fact]
    public async Task NoConnection_NoGate_NoNotice_ReceiptStaysQueued()
    {
        RefuseCheckout(ShiftClosedBody);
        var id = QueueReceipt("offline-" + Guid.NewGuid());
        var sync = await NewSyncAsync();
        try
        {
            _fake.Server.Stop(); // связи с сервером нет — это не «сервер сказал, что смена закрыта»
            await PassAsync(sync);
            ShiftQueueGate.IsActive.Should().BeFalse("без связи пауза «смена закрыта» не включается: продажа и очередь работают как раньше (офлайн-режим)");
            _notices.Should().BeEmpty("оповещение «смена закрыта» — только по ответу сервера");
            OfflinePendingSalesStore.TryGetById(id).Should().NotBeNull("чек остался в очереди");
            OfflinePendingSalesStore.TryGetById(id)!.Status.Should().NotBe(OfflineSaleEntry.Synced);
        }
        finally
        {
            sync.Dispose();
        }
    }

    [Fact]
    public async Task OtherRefusal_NotAboutShift_DoesNotStartGate()
    {
        RefuseCheckout("{\"detail\":\"Товар не найден в каталоге\"}");
        QueueReceipt(Guid.NewGuid().ToString());
        var sync = await NewSyncAsync();
        try
        {
            await PassAsync(sync);
            ShiftQueueGate.IsActive.Should().BeFalse();
            _notices.Should().BeEmpty();
        }
        finally
        {
            sync.Dispose();
        }
    }

    // ───────────── чистая логика ─────────────

    [Theory]
    [InlineData("{\"code\":\"shift_closed\"}", true)]
    [InlineData("{\"code\":\"shift_not_open\"}", true)]
    [InlineData("{\"error\":\"shift_required\"}", true)]
    [InlineData("{\"code\":\"shift_not_owned\"}", false)]
    [InlineData("{\"code\":\"shift_not_found\"}", false)]
    [InlineData("{\"code\":\"cash_short\"}", false)]
    public void NoOpenShiftRefusal_ByCode(string body, bool expected)
    {
        var ex = new ApiException("Смена закрыта", 400, JsonDocument.Parse(body).RootElement.Clone());
        ShiftRefusal.IsNoOpenShiftRefusal(ex).Should().Be(expected);
    }

    [Fact]
    public void NoOpenShiftRefusal_ByText_WhenNoCode_ButNotForeignShift()
    {
        ShiftRefusal.IsNoOpenShiftRefusal(new ApiException("Смена не открыта. Сначала откройте смену", 400)).Should().BeTrue();
        ShiftRefusal.IsNoOpenShiftRefusal(new ApiException("Смена принадлежит другому кассиру", 400)).Should().BeFalse("это другой случай — ждать открытия своей смены не нужно");
        ShiftRefusal.IsNoOpenShiftRefusal(new ApiException("Товар не найден", 400)).Should().BeFalse();
    }

    [Fact]
    public void Gate_HoldsOnlyShiftDependentReceipts_AndLiftsWhenAnotherShiftIsActive()
    {
        var closed = "shift-A";
        ShiftQueueGate.Record(closed, closed, null, 3);
        var bound = new OfflineSaleEntry { ShiftId = closed };
        var unbound = new OfflineSaleEntry { ShiftId = null };
        var offline = new OfflineSaleEntry { ShiftId = "offline-closed-shift-A" };
        var foreign = new OfflineSaleEntry { ShiftId = "shift-B" };

        ShiftQueueGate.IsHeld(bound, closed).Should().BeTrue();
        ShiftQueueGate.IsHeld(unbound, closed).Should().BeTrue();
        ShiftQueueGate.IsHeld(offline, closed).Should().BeTrue();
        ShiftQueueGate.IsHeld(foreign, closed).Should().BeFalse("чек другой смены паузой не затрагивается");

        ShiftQueueGate.IsHeld(bound, null).Should().BeTrue("смена на кассе сброшена, но новая не открыта");
        ShiftQueueGate.IsHeld(bound, "shift-C").Should().BeFalse("открыта новая смена — пауза снята");
        ShiftQueueGate.IsActive.Should().BeFalse();
    }

    [Fact]
    public void Gate_ManualRelease_KeepsEpisode_NoSecondNotice_ClearStartsNewEpisode()
    {
        ShiftQueueGate.Record("s", null, null, 1);
        _notices.Should().HaveCount(1);
        ShiftQueueGate.ReleaseHold();
        ShiftQueueGate.IsActive.Should().BeFalse("«Обновить» — отправка без ожидания");
        ShiftQueueGate.Record("s", null, null, 1);
        _notices.Should().HaveCount(1, "тот же эпизод");
        ShiftQueueGate.Clear();
        ShiftQueueGate.Record("s", null, null, 1);
        _notices.Should().HaveCount(2, "смену открывали — новый эпизод оповестит снова");
    }

    [Fact]
    public void OpenShiftPrompt_HasReasonTimeQueueAndAction()
    {
        var last = new LastShiftInfo("s-16", new DateTime(2026, 12, 16, 17, 19, 0, DateTimeKind.Utc), LastShiftInfo.AutoMidnight, "system");
        var text = ShiftRefusal.OpenShiftPrompt(last, 87);
        text.Should().Contain("автоматически в полночь").And.Contain("87").And.Contain("Откройте смену");
        ShiftRefusal.OpenShiftPrompt(null, 0).Should().Contain("Откройте смену").And.NotContain("Чеков в очереди");
    }

    [Fact]
    public void ShiftWatch_ForcesCheck_AfterSleepOrNewDate_NotOnOrdinaryTick()
    {
        var t = new DateTime(2026, 12, 17, 7, 0, 0, DateTimeKind.Utc);
        var d = new DateTime(2026, 12, 17);
        ShiftWatchWake.ShouldForceCheck(null, t, d, d).Should().BeFalse("первый такт — сравнивать не с чем");
        ShiftWatchWake.ShouldForceCheck(t, t.AddSeconds(30), d, d).Should().BeFalse("обычный такт");
        ShiftWatchWake.ShouldForceCheck(t, t.AddMinutes(8 * 60), d, d).Should().BeTrue("компьютер спал ночью");
        ShiftWatchWake.ShouldForceCheck(t, t.AddSeconds(30), d, d.AddDays(1)).Should().BeTrue("наступила новая дата — полночь прошла при работающей кассе");
    }

    // ───────────── ночное автозакрытие замечается сверкой ─────────────

    [Fact]
    public async Task ServerAutoClosedShiftAtNight_CheckFindsIt_SoMorningSaleRequiresOpeningShift()
    {
        var shiftId = Guid.NewGuid().ToString();
        PosApp.ActiveShiftId = shiftId; // с вечера на кассе «открыта» смена 16.12
        _fake.Json("GET", "/api/construction/shifts/", 200, "{\"count\":0,\"next\":null,\"results\":[]}");
        _fake.Json("GET", "/api/construction/shifts/" + shiftId + "/", 200,
            "{\"id\":\"" + shiftId + "\",\"status\":\"closed\",\"closed_at\":\"2026-12-16T17:19:00Z\",\"close_reason\":\"auto_midnight\"}");
        var api = await LoggedInAsync(_fake);
        var service = new ShiftStateService(new ShiftApiService(api), DispatchProxy.Create<IAutonomousAuthService, NurMarketKassa.Tests.Subscription.StartupShiftTests.NotAutonomous>());

        var closed = await service.CheckServerClosedAsync();

        closed.Should().NotBeNull("сервер закрыл смену ночью — сверка (при выходе из сна, в полночь и раз в 30 с) это замечает; окно кассы переводит кассу в «смена не открыта», и первая продажа просит открыть смену");
        closed!.ShiftId.Should().Be(shiftId);
    }

    [Fact]
    public async Task ServerShiftStillOpen_CheckKeepsShift()
    {
        var shiftId = Guid.NewGuid().ToString();
        PosApp.ActiveShiftId = shiftId;
        _fake.Json("GET", "/api/construction/shifts/", 200, "{\"count\":1,\"next\":null,\"results\":[{\"id\":\"" + shiftId + "\",\"status\":\"open\"}]}");
        var api = await LoggedInAsync(_fake);
        var service = new ShiftStateService(new ShiftApiService(api), DispatchProxy.Create<IAutonomousAuthService, NurMarketKassa.Tests.Subscription.StartupShiftTests.NotAutonomous>());

        (await service.CheckServerClosedAsync()).Should().BeNull("смена на месте — продажа идёт как обычно");
    }
}
