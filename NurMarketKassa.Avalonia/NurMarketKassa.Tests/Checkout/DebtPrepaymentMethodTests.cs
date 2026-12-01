using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using MediatR;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.ViewModels;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-01 (владелец: «при взятии в долг клиент может дать переводом и наличным — добавь выбор при частичной оплате, а то потом баг»): в окне «В долг» выбор «Наличные / Безнал» для
/// предоплаты виден всегда (раньше — по выключенной настройке), по умолчанию «Наличные» (тело запроса прежнее). Безнал уходит в card_amount, не попадает в ящик смены, остаток долга не меняется;
/// без связи безналичная предоплата долга встаёт в очередь (раньше отказ) — доли в записи, строка «Безнал» в итогах смены, возврат делит на нал/безнал.
/// Оплата долга клиента («Принять оплату») способ уже выбирает (DebtPaymentSettings) — здесь не менялась.</summary>
[Collection("ServerFeatures")]
public sealed class DebtPrepaymentMethodTests : IDisposable
{
    private readonly FakeNurCrmServer _fake = new();
    private readonly string _shiftId = Guid.NewGuid().ToString();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly List<string> _names = new();

    public DebtPrepaymentMethodTests()
    {
        PosApp.ActiveShiftId = _shiftId;
        PosApp.AuthApi ??= Null<IAuthApiService>();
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
        ServerOutageMonitor.ResetForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        _fake.Dispose();
    }

    private static CheckoutViewModel Create(double total) =>
        new(new CartTotalsCalculator.CartTotals { Subtotal = total, TotalDue = total, LineCount = 1 }, "", "");

    private static ClientOption Client() => new() { Id = "c1", DisplayName = "Асан · +996555000111", Name = "Асан", Phone = "+996555000111" };

    [Fact]
    public void Vm_ChoiceIsVisibleInDebtMode_DefaultsToCash_AndNonCashGoesToCardAmount()
    {
        var saved = UserPreferences.Instance.DebtPrepaymentChooseMethod;
        UserPreferences.Instance.DebtPrepaymentChooseMethod = false; // настройка больше ничего не решает
        try
        {
            var vm = Create(1000);
            vm.ShowDebtPrepaymentMethod.Should().BeFalse("вне «В долг» выбора нет");
            vm.PreselectClient(Client());
            vm.IsDebt = true;
            vm.ShowDebtPrepaymentMethod.Should().BeTrue("выбор виден в «В долг» даже при выключенной прежней настройке");
            vm.IsDebtPrepaymentCash.Should().BeTrue("по умолчанию — наличными");
            vm.DebtCashReceived = "300";
            vm.CashReceivedForApi.Should().Be("300.00");
            vm.NonCashReceivedForApi.Should().BeNull("наличные — тело запроса как раньше");

            vm.IsDebtPrepaymentNonCash = true;
            vm.CashReceivedForApi.Should().Be("300.00", "cash_received несёт всю внесённую сумму");
            vm.NonCashReceivedForApi.Should().Be("300.00", "безнал — вся внесённая сумма");
            vm.DebtScheduleForApi!.Payments.Should().ContainSingle().Which.Amount.Should().Be(700m, "остаток долга одинаков для нала и безнала");
            vm.IsDebtPrepaymentCash = true;
            vm.NonCashReceivedForApi.Should().BeNull();
        }
        finally
        {
            UserPreferences.Instance.DebtPrepaymentChooseMethod = saved;
        }
    }

    [Theory]
    [InlineData("0", "none")]
    [InlineData("", "none")]
    public void Vm_NoPrepayment_NoNonCash(string prepaid, string _)
    {
        var vm = Create(500);
        vm.PreselectClient(Client());
        vm.IsDebt = true;
        vm.IsDebtPrepaymentNonCash = true;
        vm.DebtCashReceived = prepaid;
        vm.NonCashReceivedForApi.Should().BeNull("предоплаты нет — безнал не отправляется");
    }

    private async Task<PosCheckoutService> ServiceAsync(string cartJson)
    {
        var api = await LoggedInAsync(_fake);
        return new PosCheckoutService(MakeCart(cartJson), new SalesApiService(api), new ShiftApiService(api),
            Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
    }

    private static decimal D(string s) => decimal.Parse(s, CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(false, 10, 0)]
    [InlineData(true, 0, 10)]
    public async Task Offline_DebtPrepayment_IsQueued_WithCashOrNonCashSplit_AndShiftTotalsFollow(bool nonCash, decimal expectCash, decimal expectNonCash)
    {
        using (var doc = JsonDocument.Parse("{\"id\":\"c-offline\",\"full_name\":\"Асан\",\"phone\":\"+996555000111\",\"type\":\"client\"}"))
            OfflineClientCache.RememberClients(new[] { doc.RootElement.Clone() }); // клиент известен кассе (список клиентов сохранён)
        var name = "meat-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));
        ServerOutageMonitor.ReportFailure("тест", "нет связи", hard: true);

        var result = await service.CheckoutAsync(new PosCheckoutRequest
        {
            PaymentMethod = "debt", ClientId = "c-offline", ClientNameForReceipt = "Асан", CashReceived = "10",
            NonCashReceived = nonCash ? "10" : null, OfflineDebtConfirmed = true, PrintReceipt = false, ExpectedTotal = 30,
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.SavedOffline.Should().BeTrue("безналичная предоплата долга без связи — в очередь, а не отказ");
        var entry = OfflinePendingSalesStore.LoadAll().Single(e => e.CartJson.Contains(name, StringComparison.Ordinal));
        entry.OfflineDebt.Should().BeTrue();
        entry.NonCashReceived.Should().Be(nonCash ? "10" : null);

        var payment = SyncService.BuildQuickReplayBody(entry)!["payment"]!;
        payment["method"]!.GetValue<string>().Should().Be("debt");
        D(payment["cash_amount"]!.GetValue<string>()).Should().Be(expectCash);
        D(payment["card_amount"]!.GetValue<string>()).Should().Be(expectNonCash);

        var totals = LocalShiftTotals.Aggregate(_shiftId, [entry], [])!;
        totals.CashSales.Should().Be(expectCash, "наличная часть — в кассу смены");
        totals.NonCashSales.Should().Be(expectNonCash, "безналичная — в строку «Безнал», не в ящик");
        totals.DebtSales.Should().Be(20m, "остаток долга одинаков: 30 − 10");
        totals.TotalSales.Should().Be(30m);

        var snap = OfflineRefundPlanner.FromQueueEntry(entry)!;
        snap.PaidCash.Should().Be(expectCash, "возврат берёт наличную часть из ящика");
        snap.PaidNonCash.Should().Be(expectNonCash, "безналичную — возвращает безналом, а не наличными");
    }
}
