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

/// <summary>2026-12-03 (живая проверка 1.18.2): чек фоновой отправки в момент оплаты без номера продажи — скидка отчёта смены, история продаж, баллы и «в убыток»
/// пишутся под временной ссылкой и после отправки переносятся на номер продажи: один раз, в том числе если программу перезапустили.</summary>
[Collection("ServerFeatures")]
public sealed class QueuedSaleLinksTests : IDisposable
{
    // 2026-12-25: с 1.18.15 «Продавать без остатка» по умолчанию выключена; эти тесты проверяют фоновую оплату при включённой настройке (как было по умолчанию) — ставим явно.
    private readonly bool _savedSellWithoutStock = UserPreferences.Instance.SellWithoutStock;
    private readonly FakeNurCrmServer _fake = new();
    private readonly string _shiftId = Guid.NewGuid().ToString();
    private readonly string _saleId = "sale-" + Guid.NewGuid().ToString("N");
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly string _name = "link-" + Guid.NewGuid().ToString("N")[..8];

    public QueuedSaleLinksTests()
    {
        UserPreferences.Instance.SellWithoutStock = true;
        PosApp.ActiveShiftId = _shiftId;
        PosApp.AuthApi ??= Null<IAuthApiService>();
        ServerOutageMonitor.ResetForTests();
        _fake.Server.Given(Request.Create().WithPath("/api/main/pos/checkout/").UsingMethod("POST"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json")
                .WithBody("{\"id\":\"" + _saleId + "\",\"number\":501,\"status\":\"paid\",\"total\":\"30.00\"}"));
    }

    public void Dispose()
    {
        UserPreferences.Instance.SellWithoutStock = _savedSellWithoutStock;
        try
        {
            OfflineDatabase.RemoveIds(OfflinePendingSalesStore.LoadAll()
                .Where(e => e.CartJson.Contains(_name, StringComparison.Ordinal)).Select(e => e.Id).ToList());
            SoldLineItemsStore.RemoveSales(new[] { _saleId });
        }
        catch (Exception) { }
        ServerOutageMonitor.ResetForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        _fake.Dispose();
    }

    private async Task<string> QueuedCheckoutAsync()
    {
        var api = await LoggedInAsync(_fake);
        var service = new PosCheckoutService(MakeCart(CartJson([(_name, 3, 10, 0)])), new SalesApiService(api), new ShiftApiService(api),
            Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
        var result = await service.CheckoutAsync(new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30, BackgroundSend = true });
        result.SentInBackground.Should().BeTrue(result.ErrorMessage);
        result.QueueEntryId.Should().NotBeNullOrEmpty();
        return result.QueueEntryId!;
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

    /// <summary>То же, что пишет окно кассы после оплаты (BasketPanelViewModel), — под временной ссылкой.</summary>
    private (string Client, string Product) WritePaymentLinks(string entryId)
    {
        var reference = QueuedSaleRef.Of(entryId);
        var client = "c-" + Guid.NewGuid().ToString("N");
        var product = "p-" + Guid.NewGuid().ToString("N");
        ClientLoyaltyStore.RecordSaleAdjustment(reference, _shiftId, discountTotal: 5, pointsRedeemed: 2);
        SoldLineItemsStore.AppendSale(new[] { (product, _name, 3.0, 10.0, DateTime.UtcNow.AddHours(-1)) }, reference);
        ClientLoyaltyStore.RecordTransaction(reference, client, -2);
        LossSalesStore.Append(new LossSaleRecord { At = DateTimeOffset.Now, SaleId = reference, Cashier = _name, Lines = { new LossSaleLine { Title = _name, Quantity = 1, Loss = 1 } } });
        return (client, product);
    }

    private void ShouldBeLinked(string entryId)
    {
        ClientLoyaltyStore.AdjustmentsForShift(_shiftId).Should().Be((5d, 2d, 1), "скидка чека — в отчёте смены, один раз");
        SoldLineItemsStore.LinesBySale(new[] { _saleId }).Should().ContainKey(_saleId).WhoseValue.Should().ContainSingle("строки истории — под номером продажи, без задвоения");
        SoldLineItemsStore.LinesBySale(new[] { QueuedSaleRef.Of(entryId) }).Should().BeEmpty();
        ClientLoyaltyStore.RemainingForSale(_saleId).Should().Be(-2, "возврат этой продажи найдёт баллы");
        LossSalesStore.ReadAll().Single(r => r.Cashier == _name).SaleId.Should().Be(_saleId);
        DatabaseService.Instance.LoadQueuedSaleRefs().Should().NotContain(QueuedSaleRef.Of(entryId));
    }

    [Fact]
    public async Task AfterBackgroundSend_DiscountHistoryAndPointsMoveToSaleId_Once()
    {
        var id = await QueuedCheckoutAsync();
        var (_, product) = WritePaymentLinks(id);

        ClientLoyaltyStore.AdjustmentsForShift(_shiftId).Discounts.Should().Be(5, "скидка видна в отчёте смены ещё до отправки");
        SoldLineItemsStore.KnownSaleIdsBetween(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1))
            .Should().NotContain(QueuedSaleRef.Of(id), "сверка с сервером не должна убрать строки неотправленного чека");
        QueuedSaleRef.Resolve(QueuedSaleRef.Of(id)).Should().Be((true, (string?)null), "баллы ждут номер продажи");
        // другая касса/загрузка истории успела подтянуть эту продажу с сервера (ответ на отправку потерялся)
        SoldLineItemsStore.AppendBackfill(new[] { (product, _name, 3.0, 10.0, DateTime.UtcNow.AddHours(-1)) }, _saleId);

        await ReplayAsync();

        ShouldBeLinked(id);
        QueuedSaleRef.Resolve(QueuedSaleRef.Of(id)).Should().Be((false, (string?)_saleId));
        QueuedSaleRef.Reconcile(); // «перезапуск»
        QueuedSaleRef.Relink(id, _saleId);
        ShouldBeLinked(id);
    }

    [Fact]
    public async Task SentBeforeLinksWritten_OrProgramRestarted_ReconcileMovesThem()
    {
        var id = await QueuedCheckoutAsync();
        await ReplayAsync(); // отправка прошла раньше, чем касса записала привязки (или программу закрыли до переноса)
        WritePaymentLinks(id);

        QueuedSaleRef.Reconcile(); // то же делает запуск программы (SyncService.Start)

        ShouldBeLinked(id);
    }
}
