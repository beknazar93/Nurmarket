using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-26 (логи сервера, жалоба бэкенда п. 3): касса весь день слала close/ для смены, закрытой ещё в ноябре, — 401 запрос, все с ответом 400.
/// Проверяем: короткие коды «уже закрыта» (already_closed) и карточка смены (status closed / closed_at) снимают запись с очереди, даже когда список открытых смен
/// недоступен; постоянный отказ 4xx не повторяется каждые 10 минут — пауза растёт до 6 ч и хранится в файле очереди; запись остаётся видимой.</summary>
[Collection("ServerFeatures")]
public sealed class ShiftCloseRefusalPersistTests : IDisposable
{
    private readonly FakeNurCrmServer _fake = new();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly List<string> _queuedShifts = new();

    public ShiftCloseRefusalPersistTests()
    {
        PosApp.AuthApi ??= Null<IAuthApiService>();
        PosApp.ActiveShiftId = null;
        ServerOutageMonitor.ResetForTests();
        SyncService.ResetRetryPauses();
    }

    public void Dispose()
    {
        foreach (var id in _queuedShifts)
            PendingShiftCloseStore.Remove(id);
        SyncService.ResetRetryPauses();
        ServerOutageMonitor.ResetForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        _fake.Dispose();
    }

    private static ApiException Api(int status, string json) => new("x", status, JsonDocument.Parse(json).RootElement.Clone());

    [Theory]
    [InlineData("""{"code":"already_closed","detail":"Shift already closed"}""")]
    [InlineData("""{"code":"shift_is_closed"}""")]
    [InlineData("""{"code":"shift_already_closed"}""")]
    // 2026-12-27 (бэкенд подтвердил): закрытие закрытой смены — 400 с code "shift_already_closed" и closed_at / close_reason; решаем по коду, не по тексту.
    [InlineData("""{"code":"shift_already_closed","detail":"Операция недоступна.","closed_at":"2026-11-20T22:00:00+06:00","close_reason":"auto_midnight"}""")]
    public void ShortClosedCodes_AreRecognized(string body)
    {
        ShiftCloseRetry.HasClosedMarker(Api(400, body)).Should().BeTrue();
    }

    // 2026-12-27 (бэкенд подтвердил code "shift_already_closed"): запись очереди убирается как выполненная, даже если список открытых смен ещё показывает смену —
    // точный код сервера решает без сверки со списком и без повторов.
    [Fact]
    public async Task CloseQueue_ShiftAlreadyClosedCode_RemovesEntry_WithoutRetry()
    {
        var shiftId = Guid.NewGuid().ToString();
        PendingShiftCloseStore.Enqueue(shiftId, "100", "x");
        _queuedShifts.Add(shiftId);
        _fake.Json("POST", "/api/construction/shifts/" + shiftId + "/close/", 400,
            """{"code":"shift_already_closed","detail":"Операция недоступна.","closed_at":"2026-11-20T22:00:00+06:00","close_reason":"auto_midnight"}""");
        _fake.Json("GET", "/api/construction/shifts/", 200, "{\"count\":1,\"next\":null,\"results\":[{\"id\":\"" + shiftId + "\",\"status\":\"open\"}]}");
        var api = await LoggedInAsync(_fake);
        var sync = new SyncService(new SalesApiService(api), DispatchProxy.Create<IAuthApiService, NurMarketKassa.Tests.ServerAnswers2811.CheckoutIdempotencyTests.AuthOnlineStub>(), null!, null!, new ShiftApiService(api), null!);
        try
        {
            try { await sync.ProbeNowAsync(); await sync.TriggerSyncNowAsync(); } catch (Exception) { /* у подставных служб нет каталога */ }
            PendingShiftCloseStore.TryGet(shiftId).Should().BeNull("сервер ответил shift_already_closed — запись выполнена и убрана из очереди");

            SyncService.ResetRetryPauses();
            var before = Requests(_fake, "POST", "/shifts/" + shiftId + "/close/").Count;
            try { await sync.TriggerSyncNowAsync(); } catch (Exception) { }
            Requests(_fake, "POST", "/shifts/" + shiftId + "/close/").Count.Should().Be(before, "повторов close/ больше нет");
        }
        finally
        {
            sync.Dispose();
        }
    }

    [Fact]
    public void OtherCode_IsNotClosed()
    {
        ShiftCloseRetry.HasClosedMarker(Api(400, """{"code":"validation_error","detail":"Смена закрыта"}""")).Should().BeFalse("код есть — решаем по коду, не по тексту");
    }

    [Theory]
    [InlineData("""{"status":"closed"}""", true)]
    [InlineData("""{"status":"open","closed_at":null}""", false)]
    [InlineData("""{"closed_at":"2026-11-20T22:00:00+06:00"}""", true)]
    [InlineData("""{"id":"x"}""", null)]
    public void CardSaysClosed_ReadsStatusAndClosedAt(string json, bool? expected)
    {
        ShiftCloseRetry.CardSaysClosed(JsonDocument.Parse(json).RootElement).Should().Be(expected);
    }

    [Fact]
    public void PermanentRefusal_Is4xxExceptAuthTimeoutAndThrottle()
    {
        ShiftCloseRetry.IsPermanentRefusal(400).Should().BeTrue();
        ShiftCloseRetry.IsPermanentRefusal(404).Should().BeTrue();
        ShiftCloseRetry.IsPermanentRefusal(403).Should().BeTrue();
        ShiftCloseRetry.IsPermanentRefusal(401).Should().BeFalse();
        ShiftCloseRetry.IsPermanentRefusal(408).Should().BeFalse();
        ShiftCloseRetry.IsPermanentRefusal(429).Should().BeFalse();
        ShiftCloseRetry.IsPermanentRefusal(500).Should().BeFalse();
        ShiftCloseRetry.IsPermanentRefusal(null).Should().BeFalse();
    }

    [Fact]
    public async Task Unrecognized400_OpenListForbidden_CardSaysClosed_IsAlreadyClosed()
    {
        var shiftId = Guid.NewGuid().ToString();
        _fake.Json("POST", "/api/construction/shifts/" + shiftId + "/close/", 400, """{"code":"invalid_state","detail":"Операция недоступна."}""");
        _fake.Json("GET", "/api/construction/shifts/", 403, """{"detail":"Нет прав"}""");
        _fake.Json("GET", "/api/construction/shifts/" + shiftId + "/", 200, """{"id":"x","status":"closed","closed_at":"2026-11-20T22:00:00+06:00"}""");
        var api = await LoggedInAsync(_fake);

        var closed = await ShiftCloseRetry.CloseDetailedAsync(new ShiftApiService(api), shiftId, "100.00", default);

        closed.Outcome.Should().Be(ShiftCloseOutcome.AlreadyClosed, "список открытых смен кассиру недоступен, но карточка говорит «закрыта»");
        closed.Status.Should().BeNull();
    }

    [Fact]
    public async Task Unrecognized400_NothingKnown_FailedWithStatus400()
    {
        var shiftId = Guid.NewGuid().ToString();
        _fake.Json("POST", "/api/construction/shifts/" + shiftId + "/close/", 400, """{"code":"invalid_state"}""");
        _fake.Json("GET", "/api/construction/shifts/", 403, """{"detail":"Нет прав"}""");
        _fake.Json("GET", "/api/construction/shifts/" + shiftId + "/", 403, """{"detail":"Нет прав"}""");
        var api = await LoggedInAsync(_fake);

        var closed = await ShiftCloseRetry.CloseDetailedAsync(new ShiftApiService(api), shiftId, "100.00", default);

        closed.Outcome.Should().Be(ShiftCloseOutcome.Failed, "не знаем, закрыта ли — запись не теряем");
        closed.Status.Should().Be(400);
    }

    [Fact]
    public void RecordRefusal_PausesGrowToSixHours_AndArePersisted()
    {
        var shiftId = Guid.NewGuid().ToString();
        PendingShiftCloseStore.Enqueue(shiftId, "100", "x");
        _queuedShifts.Add(shiftId);
        var t0 = new DateTime(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);

        PendingShiftCloseStore.RecordRefusal(shiftId, "400", t0).Should().Be(TimeSpan.FromMinutes(10));
        PendingShiftCloseStore.RecordRefusal(shiftId, "400", t0).Should().Be(TimeSpan.FromMinutes(30));
        PendingShiftCloseStore.RecordRefusal(shiftId, "400", t0).Should().Be(TimeSpan.FromHours(1));
        PendingShiftCloseStore.RecordRefusal(shiftId, "400", t0).Should().Be(TimeSpan.FromHours(3));
        for (var i = 0; i < 5; i++)
            PendingShiftCloseStore.RecordRefusal(shiftId, "400", t0).Should().Be(TimeSpan.FromHours(6), "потолок — раз в 6 часов");

        var entry = PendingShiftCloseStore.TryGet(shiftId)!; // перечитано из файла
        entry.NextTryUtc.Should().Be(t0.AddHours(6));
        entry.Refusals.Should().Be(9);
        PendingShiftCloseStore.IsPaused(entry, t0.AddHours(5)).Should().BeTrue();
        PendingShiftCloseStore.IsPaused(entry, t0.AddHours(6)).Should().BeFalse();
    }

    [Fact]
    public async Task CloseQueue_PermanentRefusal_PausePersisted_OutboxShowsErrorWithRetry()
    {
        var shiftId = Guid.NewGuid().ToString();
        PendingShiftCloseStore.Enqueue(shiftId, "100", "x");
        _queuedShifts.Add(shiftId);
        _fake.Json("POST", "/api/construction/shifts/" + shiftId + "/close/", 400, """{"closing_cash":["Введите число."]}""");
        _fake.Json("GET", "/api/construction/shifts/", 200, "{\"count\":1,\"next\":null,\"results\":[{\"id\":\"" + shiftId + "\",\"status\":\"open\"}]}");
        var api = await LoggedInAsync(_fake);
        var sync = new SyncService(new SalesApiService(api), DispatchProxy.Create<IAuthApiService, NurMarketKassa.Tests.ServerAnswers2811.CheckoutIdempotencyTests.AuthOnlineStub>(), null!, null!, new ShiftApiService(api), null!);
        try
        {
            try { await sync.ProbeNowAsync(); await sync.TriggerSyncNowAsync(); } catch (Exception) { /* у подставных служб нет каталога */ }
            var entry = PendingShiftCloseStore.TryGet(shiftId)!;
            entry.Refusals.Should().Be(1);
            entry.NextTryUtc.Should().BeAfter(DateTime.UtcNow.AddMinutes(9), "первая пауза после постоянного отказа — 10 минут, и она в файле");

            SyncService.ResetRetryPauses(); // как «Обновить» или перезапуск: память пауз пустая
            var before = Requests(_fake, "POST", "/shifts/" + shiftId + "/close/").Count;
            try { await sync.TriggerSyncNowAsync(); } catch (Exception) { }
            Requests(_fake, "POST", "/shifts/" + shiftId + "/close/").Count.Should().Be(before, "пауза из файла держит и после сброса памяти");

            var item = new ShiftCloseOutboxSource().Snapshot().Single(i => i.Id == shiftId);
            item.Status.Should().Be(OutboxStatus.Error);
            item.CanRetry.Should().BeTrue("«Повторить» — отправить сразу");
            item.Reason.Should().NotBeNullOrWhiteSpace();
        }
        finally
        {
            sync.Dispose();
        }
    }
}
