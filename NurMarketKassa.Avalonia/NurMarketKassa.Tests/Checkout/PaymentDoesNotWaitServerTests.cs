using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using MediatR;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.Tests.ServerAnswers2811;
using WireMock;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Util;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-03 (владелец: «при оплате, если сервер не отвечает, оплата грузится долго — всё, что уходит на сервер, пусть выполняется в фоне»): ЖЁСТКИЕ 2 с ожидания ответа pos/checkout
/// для наличных, безнала, смешанной и «в долг», без продления ответами сервера; 429 и «ещё выполняется» — сразу в очередь с тем же Idempotency-Key, без вопроса кассиру;
/// досылка тем же ключом не создаёт вторую продажу и не уводит чек в «Требует проверки».</summary>
[Collection("ServerFeatures")]
public sealed class PaymentDoesNotWaitServerTests : IDisposable
{
    /// <summary>Жёсткий срок 2 с + запись в очередь (40–90 мс) + запас на медленный тестовый ПК.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(3.2);

    private readonly FakeNurCrmServer _fake = new();
    private readonly string _shiftId = Guid.NewGuid().ToString();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly List<string> _names = new();
    private readonly List<string> _entryIds = new();

    public PaymentDoesNotWaitServerTests()
    {
        PosApp.ActiveShiftId = _shiftId;
        PosApp.AuthApi ??= Null<IAuthApiService>(); // запись очереди читает филиал (ActiveBranchId)
        ServerOutageMonitor.ResetForTests();
    }

    public void Dispose()
    {
        try
        {
            OfflineDatabase.RemoveIds(OfflinePendingSalesStore.LoadAll()
                .Where(e => _entryIds.Contains(e.Id) || _names.Any(n => e.CartJson.Contains(n, StringComparison.Ordinal))).Select(e => e.Id).ToList());
        }
        catch (Exception) { }
        ClearThrottleForTests();
        ServerOutageMonitor.ResetForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        _fake.Dispose();
    }

    /// <summary>429 включает общую паузу «Сервер занят» для всех тестов процесса (ApiThrottle) — после теста снимаем её.</summary>
    private static void ClearThrottleForTests()
    {
        var field = typeof(ApiThrottle).GetField("_blockedUntilUtc", BindingFlags.NonPublic | BindingFlags.Static);
        field?.SetValue(null, DateTime.MinValue);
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

    private static PosCheckoutRequest Pay(string method) => method switch
    {
        "mixed" => new() { PaymentMethod = "mixed", CashReceived = "10", NonCashReceived = "20", PrintReceipt = false, ExpectedTotal = 30 },
        "debt" => new() { PaymentMethod = "debt", ClientId = "c-slow", ClientNameForReceipt = "Асан", CashReceived = "10", OfflineDebtConfirmed = true, PrintReceipt = false, ExpectedTotal = 30 },
        "card" => new() { PaymentMethod = "card", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30 },
        _ => new() { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30 },
    };

    private static void RememberDebtClient()
    {
        using var doc = JsonDocument.Parse("{\"id\":\"c-slow\",\"full_name\":\"Асан\",\"phone\":\"+996555000111\",\"type\":\"client\"}");
        OfflineClientCache.RememberClients(new[] { doc.RootElement.Clone() }); // клиент известен кассе — «в долг» без связи проходит проверку по кэшу
    }

    private OfflineSaleEntry Queued(string name) =>
        OfflinePendingSalesStore.LoadAll().Single(e => e.CartJson.Contains(name, StringComparison.Ordinal));

    private void StubCheckout(Func<int, (int Status, string Body, int? RetryAfter)> next, TimeSpan? delay = null, Action<string?>? onKey = null)
    {
        var n = 0;
        var response = Response.Create().WithCallback(request =>
        {
            var call = Interlocked.Increment(ref n);
            onKey?.Invoke(request.Headers is { } h && h.TryGetValue("Idempotency-Key", out var v) ? v.FirstOrDefault() : null);
            var (status, body, retryAfter) = next(call);
            var message = new ResponseMessage { StatusCode = status, BodyData = new BodyData { DetectedBodyType = WireMock.Types.BodyType.String, BodyAsString = body } };
            message.AddHeader("Content-Type", "application/json");
            if (retryAfter is { } seconds)
                message.AddHeader("Retry-After", seconds.ToString(CultureInfo.InvariantCulture));
            return message;
        });
        if (delay is { } d)
            response = response.WithDelay(d);
        _fake.Server.Given(Request.Create().WithPath("/api/main/pos/checkout/").UsingMethod("POST")).RespondWith(response);
    }

    private const string Paid = "{\"id\":\"sale-bg\",\"number\":501,\"status\":\"paid\",\"total\":\"30.00\"}";
    private const string InProgressBody = "{\"code\":\"in_progress\",\"detail\":\"Запрос с этим Idempotency-Key ещё выполняется\"}";

    [Theory]
    [InlineData("cash")]
    [InlineData("card")]
    [InlineData("mixed")]
    [InlineData("debt")]
    public async Task SilentServer_EveryPaymentMethod_FinishesInAboutTwoSeconds_AndQueuesWithQuickKey(string method)
    {
        if (method == "debt")
            RememberDebtClient();
        _fake.Slow("POST", "/api/main/pos/checkout/", TimeSpan.FromSeconds(10), Paid); // сервер «молчит»: ответ через 10 с
        var name = NewName("silent-" + method);
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));

        var watch = Stopwatch.StartNew();
        var result = await service.CheckoutAsync(Pay(method));
        watch.Stop();

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.SavedOffline.Should().BeTrue("не ответил за 2 с — чек в очередь, кассир свободен");
        result.ServerBusy.Should().BeFalse();
        watch.Elapsed.Should().BeLessThan(Limit, "оплата не ждёт сервер дольше жёсткого срока (раньше: 5 с, при долге — до 30 с)");
        var entry = Queued(name);
        entry.QuickCheckoutAttempted.Should().BeTrue("досылка идёт быстрым путём с тем же ключом");
        entry.Id.Should().HaveLength(32, "ключ идемпотентности чека — Id записи очереди");
        if (method == "debt")
            entry.OfflineDebt.Should().BeTrue("долг — тем же путём «долг без связи»");
        entry.ReviewNeeded.Should().BeFalse();
    }

    [Fact]
    public async Task NeverAnsweringServer_QueueEntryCarriesTheKeyOfTheRequest_AndReplayAfterAnswerDoesNotDuplicate()
    {
        // Сервер «принимает» продажу сразу (запоминает ключ), но отвечает только через 4 с — касса за 2 с уходит в очередь; досылка тем же ключом получает replayed, а не вторую продажу.
        var accepted = new HashSet<string>();
        var allKeys = new List<string?>();
        object lockObj = new();
        StubCheckout(call =>
        {
            return (200, Paid, null);
        }, TimeSpan.FromSeconds(4), key =>
        {
            lock (lockObj)
            {
                allKeys.Add(key);
                if (key is not null)
                    accepted.Add(key);
            }
        });
        var name = NewName("replay");
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));

        var result = await service.CheckoutAsync(Pay("cash"));

        result.SavedOffline.Should().BeTrue();
        var entry = Queued(name);
        // WireMock применяет задержку до разбора запроса: ждём, пока сервер «дойдёт» до запроса (4 с), чтобы увидеть ключ первого запроса
        for (var i = 0; i < 100; i++)
        {
            lock (lockObj)
                if (accepted.Count > 0)
                    break;
            await Task.Delay(100);
        }
        lock (lockObj)
            accepted.Should().ContainSingle().Which.Should().Be(entry.Id, "запись очереди несёт ТОТ ЖЕ ключ, что ушёл в запросе");

        // сервер ответил: досылка тем же ключом (сервер видел ключ — отвечает replayed, продажа одна)
        StubCheckout(_ => (200, "{\"id\":\"sale-bg\",\"number\":501,\"status\":\"paid\",\"total\":\"30.00\",\"replayed\":true}", null), null, key =>
        {
            lock (lockObj)
                allKeys.Add(key);
        });
        OfflinePendingSalesStore.Update(entry.Id, e => e.CreatedAt = DateTimeOffset.Now.AddMinutes(-3));
        ServerOutageMonitor.ResetForTests(); // «сервер ожил» (по сроку оплаты касса объявила аварию)
        await ReplayAsync();

        lock (lockObj)
        {
            allKeys.Where(k => k is not null).Distinct().Should().ContainSingle("первый запрос и досылка — один ключ: сервер создаёт одну продажу");
            accepted.Should().HaveCount(1);
        }
        var after = OfflinePendingSalesStore.TryGetById(entry.Id);
        (after is null || after.CheckoutCompleted).Should().BeTrue("досылка закрыла чек, не создав второй");
        if (after is not null)
        {
            after.ReviewNeeded.Should().BeFalse();
            after.SyncedSaleId.Should().Be("sale-bg");
        }
    }

    [Fact]
    public async Task Throttled429_GoesToQueueAtOnce_WithoutBusyQuestion_AndWithoutRepeating()
    {
        var keys = new List<string?>();
        StubCheckout(_ => (429, "{\"detail\":\"Request was throttled. Expected available in 1 seconds.\"}", 1), null, keys.Add);
        var name = NewName("busy");
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));

        var watch = Stopwatch.StartNew();
        var result = await service.CheckoutAsync(Pay("cash"));
        watch.Stop();

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.SavedOffline.Should().BeTrue("429 «сервер занят» — не вопрос кассиру, а сразу очередь");
        result.ServerBusy.Should().BeFalse("окна «Сервер занят: повторить / отложить» на пути оплаты больше нет");
        watch.Elapsed.Should().BeLessThan(Limit);
        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().ContainSingle("после 429 запрос не повторяется");
        Queued(name).Id.Should().Be(keys.Single(), "очередь досылает тем же ключом");
        ServerOutageMonitor.IsOutage.Should().BeFalse("429 — сервер жив, аварию не объявляем");
    }

    [Fact]
    public async Task Throttled429_Debt_GoesToOfflineDebtWithSameKey()
    {
        RememberDebtClient();
        var keys = new List<string?>();
        StubCheckout(_ => (429, "{\"detail\":\"Request was throttled. Expected available in 1 seconds.\"}", 1), null, keys.Add);
        var name = NewName("busy-debt");
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));

        var result = await service.CheckoutAsync(Pay("debt"));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.SavedOffline.Should().BeTrue();
        result.ServerBusy.Should().BeFalse();
        Queued(name).OfflineDebt.Should().BeTrue();
    }

    [Fact]
    public async Task InProgress409_GoesToQueueAtOnce_NoRetryPause_AndReplayDoesNotMarkItForReview()
    {
        var keys = new List<string?>();
        StubCheckout(_ => (409, InProgressBody, 1), null, keys.Add);
        var name = NewName("inprogress");
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));

        var watch = Stopwatch.StartNew();
        var result = await service.CheckoutAsync(Pay("cash"));
        watch.Stop();

        result.SavedOffline.Should().BeTrue(result.ErrorMessage);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1.5), "пауза Retry-After на пути кассира больше не ждётся");
        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().ContainSingle("первый «ещё выполняется» — сразу очередь");
        var entry = Queued(name);
        entry.Id.Should().Be(keys.Single());
        ServerOutageMonitor.IsOutage.Should().BeFalse("«ещё выполняется» — не авария");

        // одновременная досылка: сервер всё ещё отвечает «ещё выполняется» — чек остаётся в очереди, а не «Требует проверки»
        OfflinePendingSalesStore.Update(entry.Id, e => e.CreatedAt = DateTimeOffset.Now.AddMinutes(-3));
        await ReplayAsync();
        var after = OfflinePendingSalesStore.TryGetById(entry.Id);
        after.Should().NotBeNull("чек остаётся в очереди — следующий проход повторит");
        after!.ReviewNeeded.Should().BeFalse("«ещё выполняется» — временный ответ");
        after.Status.Should().NotBe(OfflineSaleEntry.Failed);
    }

    [Fact]
    public async Task SlowErrorAnswers_DoNotRestartTheDeadline()
    {
        // сервер отвечает 500 через 0,9 с на КАЖДЫЙ запрос: раньше каждый ответ начинал срок заново (до ~5 с на ответ)
        StubCheckout(_ => (500, "{\"detail\":\"boom\"}", null), TimeSpan.FromSeconds(0.9));
        var name = NewName("slow500");
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));

        var watch = Stopwatch.StartNew();
        var result = await service.CheckoutAsync(Pay("cash"));
        watch.Stop();

        result.SavedOffline.Should().BeTrue(result.ErrorMessage);
        watch.Elapsed.Should().BeLessThan(Limit, "срок общий и не перезапускается ответами сервера");
        Queued(name).QuickCheckoutAttempted.Should().BeTrue();
    }

    [Fact]
    public async Task HealthyServer_StillPaysOnline_NoQueue()
    {
        _fake.StubCheckout();
        var name = NewName("fast");
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));

        var result = await service.CheckoutAsync(Pay("cash"));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.SavedOffline.Should().BeFalse("быстрый ответ — обычная онлайн-продажа");
        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().ContainSingle();
    }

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
}
