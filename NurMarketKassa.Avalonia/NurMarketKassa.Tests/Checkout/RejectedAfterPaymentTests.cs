using System.Reflection;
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

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-06 (аудит 06.12, дыра №1): чек отклонён сервером ПОСЛЕ оплаты (фоновая отправка) — деньги взяты, чек напечатан, а продажи в смене нет. Проверяем: отклонённый чек
/// остаётся в «должно быть в ящике» и в итогах смены без связи, закрытие смены его видит (сводка с суммой), «Повторить» возвращает его в очередь, «Закрыть без отправки» снимает отовсюду
/// и снимает начисление баллов; сырой текст исключения кассиру не показывается.</summary>
[Collection("ServerFeatures")]
public sealed class RejectedAfterPaymentTests : IDisposable
{
    // 2026-12-25: с 1.18.15 «Продавать без остатка» по умолчанию выключена; эти тесты проверяют фоновую оплату при включённой настройке (как было по умолчанию) — ставим явно.
    private readonly bool _savedSellWithoutStock = UserPreferences.Instance.SellWithoutStock;
    private readonly FakeNurCrmServer _fake = new();
    private readonly string _shiftId = Guid.NewGuid().ToString();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly List<string> _names = new();

    public RejectedAfterPaymentTests()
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

    /// <summary>Оплата наличными 30 в фоне, сервер отвечает отказом — чек в «Требует проверки». Возвращает id записи очереди.</summary>
    private async Task<string> RejectedCashSaleAsync()
    {
        _fake.Server.Given(Request.Create().WithPath("/api/main/pos/checkout/").UsingMethod("POST")).RespondWith(
            Response.Create().WithStatusCode(400).WithHeader("Content-Type", "application/json")
                .WithBody("{\"code\":\"empty_sale\",\"detail\":\"Нельзя провести чек на 0\"}"));
        var name = "rej-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));
        var result = await service.CheckoutAsync(new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30, BackgroundSend = true });
        result.SentInBackground.Should().BeTrue(result.ErrorMessage);
        var id = OfflinePendingSalesStore.LoadAll().Single(e => e.CartJson.Contains(name, StringComparison.Ordinal)).Id;
        await ReplayAsync();
        OfflinePendingSalesStore.TryGetById(id)!.Status.Should().Be(OfflineSaleEntry.Failed, "сервер отказал — чек «Требует проверки»");
        return id;
    }

    [Fact]
    public async Task RejectedCheck_StaysInDrawerCash_ShiftTotals_AndCloseSummary()
    {
        var id = await RejectedCashSaleAsync();

        OfflineQueueCash.Snapshot(_shiftId).Cash.Should().ContainKey(id).WhoseValue.Should().Be(30m, "наличные отклонённого чека лежат в ящике и входят в «должно быть»");
        OfflineQueueCash.NotInServerBalance(OfflineQueueCashSnapshot.Empty, _shiftId).Should().Be(30m);

        var local = LocalShiftTotals.Compute(_shiftId, null);
        local.Should().NotBeNull("итоги смены без связи видят отклонённый чек");
        local!.CashSales.Should().Be(30m);
        local.TotalSales.Should().Be(30m);

        var summary = RejectedReceiptsSummary.ForShift(_shiftId);
        summary.Count.Should().Be(1);
        summary.Total.Should().Be(30m);
        summary.Cash.Should().Be(30m);
        RejectedReceiptsSummary.Phrase(summary).Should().Contain("1").And.Contain("30.00", "закрытие смены называет число и сумму");
        RejectedReceiptsSummary.ForShift("other-shift").Count.Should().Be(0, "чужая смена не примешивается");
    }

    [Fact]
    public async Task Retry_ReturnsRejectedCheckToQueue_AndItLeavesTheRejectedSummary()
    {
        var id = await RejectedCashSaleAsync();

        OfflinePendingSalesStore.RequeueFailedById(id).Should().BeTrue("«Повторить отправку»");

        RejectedReceiptsSummary.ForShift(_shiftId).Count.Should().Be(0, "теперь это чек в очереди, а не отклонённый");
        OfflineQueueCash.Snapshot(_shiftId).Cash.Should().ContainKey(id, "наличные по-прежнему в ящике: чек ждёт отправки");
    }

    [Fact]
    public async Task CloseWithoutSending_RemovesCheckEverywhere_AndDropsBonusEarn()
    {
        var id = await RejectedCashSaleAsync();
        // баллы по чеку очереди ждут номер продажи (QueuedSaleRef) — как после обычной оплаты с клиентом
        await ServerLoyalty.PostAsync("client-rej", 3.0, "earn", QueuedSaleRef.Of(id), null);
        var queuePath = Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "loyalty-queue.json");
        File.Exists(queuePath).Should().BeTrue();
        File.ReadAllText(queuePath).Should().Contain(QueuedSaleRef.Of(id), "пока чек не разобран, начисление ждёт и не уходит");

        OfflinePendingSalesStore.CloseWithoutSending(id, "тест: закрыт без отправки").Should().BeTrue();
        await ServerLoyalty.FlushQueueAsync(waitForLock: true);

        RejectedReceiptsSummary.ForShift(_shiftId).Count.Should().Be(0);
        OfflineQueueCash.Snapshot(_shiftId).Cash.Should().NotContainKey(id, "закрытый без отправки чек — не в ящике по системе");
        LocalShiftTotals.Compute(_shiftId, null)?.CashSales.Should().NotBe(30m);
        (!File.Exists(queuePath) || !File.ReadAllText(queuePath).Contains(QueuedSaleRef.Of(id), StringComparison.Ordinal))
            .Should().BeTrue("начисление баллов за несуществующую продажу снято с очереди");
    }

    /// <summary>Процесс убит посреди отправки чека (запись очереди осталась «Отправляется…»): при следующем запуске чек возвращается в очередь, наличные остаются в ящике по системе,
    /// а уходит он на сервер один раз и тем же ключом (id записи) — второй продажи не будет.</summary>
    [Fact]
    public async Task ProcessKilledMidSend_OnRestart_CheckIsBackInQueue_AndGoesOutOnceWithTheSameKey()
    {
        var keys = new List<string?>();
        _fake.Server.Given(Request.Create().WithPath("/api/main/pos/checkout/").UsingMethod("POST")).RespondWith(Response.Create().WithCallback(request =>
        {
            lock (keys)
                keys.Add(request.Headers is { } h && h.TryGetValue("Idempotency-Key", out var v) ? v.FirstOrDefault() : null);
            var message = new WireMock.ResponseMessage
            {
                StatusCode = 200,
                BodyData = new WireMock.Util.BodyData { DetectedBodyType = WireMock.Types.BodyType.String, BodyAsString = "{\"id\":\"sale-kill\",\"number\":9,\"status\":\"paid\",\"total\":\"30.00\"}" },
            };
            message.AddHeader("Content-Type", "application/json");
            return message;
        }));
        var name = "kill-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        var entry = new OfflineSaleEntry
        {
            PaymentMethod = "cash", CashReceived = "30", ShiftId = _shiftId, CartJson = CartJson([(name, 3, 10, 0)]),
            BackgroundSend = true, QuickCheckoutAttempted = true, Status = OfflineSaleEntry.Syncing,
        };
        OfflineDatabase.Append(entry); // «процесс убит»: запись на диске, статус «Отправляется…», ответа нет

        var api = await LoggedInAsync(_fake);
        var restarted = new SyncService(new SalesApiService(api), DispatchProxy.Create<IAuthApiService, CheckoutIdempotencyTests.AuthOnlineStub>(), null!, null!, null!, null!);
        try
        {
            restarted.Start(); // запуск кассы: прерванная отправка возвращается в очередь и сама уходит на сервер
            for (var i = 0; i < 40; i++)
            {
                lock (keys)
                    if (keys.Count > 0)
                        break;
                try { await restarted.ProbeNowAsync(); await restarted.TriggerSyncNowAsync(); }
                catch (Exception) { /* у подставных служб нет каталога и т. п. — важен итог по чеку */ }
                await Task.Delay(250);
            }
            await Task.Delay(500); // лишней второй отправки быть не должно
        }
        finally
        {
            restarted.Dispose();
        }

        lock (keys)
            keys.Where(k => k is not null).Should().ContainSingle("одна продажа на сервере").Which.Should().Be(entry.Id, "ключ повтора = id записи очереди");
    }

    [Fact]
    public void AutonomousAndCompletedFailedEntries_AreNotCountedAsRejected()
    {
        var accepted = new OfflineSaleEntry { Status = OfflineSaleEntry.Failed, CheckoutCompleted = true, ShiftId = "s" };
        var autonomous = new OfflineSaleEntry { Status = OfflineSaleEntry.Failed, IsAutonomous = true, ShiftId = "s" };
        var rejected = new OfflineSaleEntry { Status = OfflineSaleEntry.Failed, ShiftId = "s" };
        var pending = new OfflineSaleEntry { Status = OfflineSaleEntry.PendingSync, ShiftId = "s" };

        OfflinePendingSalesStore.IsRejectedNotAccepted(accepted).Should().BeFalse("сервер этот чек уже провёл");
        OfflinePendingSalesStore.IsRejectedNotAccepted(autonomous).Should().BeFalse();
        OfflinePendingSalesStore.IsRejectedNotAccepted(rejected).Should().BeTrue();
        OfflinePendingSalesStore.IsRejectedNotAccepted(pending).Should().BeFalse("ждущий чек — это очередь, а не отклонённый");
    }

    [Fact]
    public void CashierSeesFriendlyReason_NotRawExceptionText()
    {
        var raw = new InvalidCastException("Unable to cast object of type 'X' to type 'Y' secret-raw-text");
        ServerOutageMonitor.UserText(raw).Should().NotContain("secret-raw-text");
        ServerOutageMonitor.PrintFailureText(raw).Should().NotContain("secret-raw-text").And.NotBeNullOrWhiteSpace("вместо сырого текста — совет проверить принтер");
        ServerOutageMonitor.PrintFailureText(new IOException("raw io detail 0x80070005")).Should().NotContain("0x80070005");
        ServerOutageMonitor.PrintFailureText(new HttpRequestException("raw net detail"))
            .Should().Contain(ServerOutageMonitor.UnavailableText, "сбой сети — единая фраза «Сервер NurCRM недоступен»");
    }
}
