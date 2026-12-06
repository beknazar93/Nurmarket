using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using MediatR;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Basket;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.Tests.ServerAnswers2811;
using NurMarketKassa.ViewModels.Main;
using Xunit;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-05 (живая проверка на NBS: сервер записал предоплату 20 сом сразу, а касса предлагала «если долг не уменьшится, введите оплату вручную» — кассир мог
/// принять деньги второй раз): после продажи «в долг» с предоплатой касса говорит, чем кончилась проверка; ни один текст не предлагает брать деньги или вносить оплату вслепую;
/// отдельного запроса оплаты долга при учтённой или непроверенной предоплате нет.</summary>
[Collection("ServerFeatures")]
public sealed class DebtPrepaymentReportTests : IDisposable
{
    private const string PayPath = "/api/main/clients/c-slow/deals/deal-1/pay/";
    private const string Paid = "{\"id\":\"sale-debt-1\",\"number\":2256,\"status\":\"debt\",\"total\":\"30.00\"}";

    private readonly FakeNurCrmServer _fake = new();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly string _savedStore = PendingDebtPrepaymentStore.FilePath;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "debtprepay-" + Guid.NewGuid().ToString("N")[..8]);

    public DebtPrepaymentReportTests()
    {
        PosApp.ActiveShiftId = Guid.NewGuid().ToString();
        PosApp.AuthApi ??= Null<IAuthApiService>();
        ServerOutageMonitor.ResetForTests();
        Directory.CreateDirectory(_dir);
        PendingDebtPrepaymentStore.FilePath = Path.Combine(_dir, "pending_debt_prepayments.json");
        using var doc = JsonDocument.Parse("{\"id\":\"c-slow\",\"full_name\":\"Асан\",\"phone\":\"+996555000111\",\"type\":\"client\"}");
        OfflineClientCache.RememberClients(new[] { doc.RootElement.Clone() });
        _fake.Json("POST", "/api/main/pos/checkout/", 200, Paid);
        _fake.Json("POST", PayPath, 200, "{}");
    }

    public void Dispose()
    {
        PendingDebtPrepaymentStore.FilePath = _savedStore;
        ServerOutageMonitor.ResetForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        _fake.Dispose();
        try { Directory.Delete(_dir, true); } catch (Exception) { /* временная папка */ }
    }

    private async Task<PosCheckoutResult> SellInDebtAsync()
    {
        var api = await LoggedInAsync(_fake);
        var service = new PosCheckoutService(MakeCart(CartJson([("prepay-" + Guid.NewGuid().ToString("N")[..8], 3, 10, 0)])), new SalesApiService(api), new ShiftApiService(api),
            Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
        var result = await service.CheckoutAsync(new PosCheckoutRequest
        {
            PaymentMethod = "debt", ClientId = "c-slow", ClientNameForReceipt = "Асан", CashReceived = "10", OfflineDebtConfirmed = true, PrintReceipt = false, ExpectedTotal = 30,
        });
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.SavedOffline.Should().BeFalse("обычная онлайн-продажа");
        return result;
    }

    private static void SuggestsNoBlindPayment(string text)
    {
        text.Should().NotContain("введите оплату вручную");
        text.Should().NotContain("если долг не уменьшится");
        text.Should().NotContain("если через пару минут");
    }

    [Fact]
    public async Task ServerAlreadyRecordedPrepayment_CalmConfirmation_NoSeparatePayment()
    {
        _fake.Json("GET", "/api/main/pos/sales/sale-debt-1/", 200, "{\"id\":\"sale-debt-1\",\"deal_id\":\"deal-1\",\"client\":\"c-slow\"}");
        _fake.Json("GET", "/api/main/clients/c-slow/deals/deal-1/", 200, "{\"id\":\"deal-1\",\"prepayment\":\"10.00\",\"remaining_debt\":\"20.00\"}");

        var result = await SellInDebtAsync();

        result.InfoMessage.Should().Be(DebtPrepaymentTexts.Checking(10));
        SuggestsNoBlindPayment(result.InfoMessage!);
        result.DebtPrepaymentTask.Should().NotBeNull();
        var outcome = await result.DebtPrepaymentTask!.WaitAsync(TimeSpan.FromSeconds(20));
        outcome.Confirmed.Should().BeTrue();
        outcome.Message.Should().Be(DebtPrepaymentTexts.Counted(10)).And.Contain("учтена");
        Requests(_fake, "POST", PayPath).Should().BeEmpty("сервер уже записал предоплату — второй оплаты нет");
        PendingDebtPrepaymentStore.LoadAll().Should().NotContain(e => e.SaleId == "sale-debt-1");
    }

    [Fact]
    public async Task OutcomeUnknown_TellsToCheckDebtFirst_KeepsAutoRecheck_NoPayment()
    {
        _fake.Error("GET", "/api/main/pos/sales/sale-debt-1/", 404, "not found"); // проверить нечем

        var result = await SellInDebtAsync();
        var outcome = await result.DebtPrepaymentTask!.WaitAsync(TimeSpan.FromSeconds(30));

        outcome.Confirmed.Should().BeFalse();
        outcome.Message.Should().Be(DebtPrepaymentTexts.Unconfirmed(10, 20));
        outcome.Message.Should().Contain("повторно не берите").And.Contain("☰ → «Оплата долга» → клиент").And.Contain("20.00").And.Contain("проверит ещё раз сама");
        SuggestsNoBlindPayment(outcome.Message);
        Requests(_fake, "POST", PayPath).Should().BeEmpty("без сделки оплату долга не отправляем");
        PendingDebtPrepaymentStore.LoadAll().Should().ContainSingle(e => e.SaleId == "sale-debt-1", "досылка проверит ещё раз — как раньше");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Basket_ReplacesCheckingMessageWithOutcome_AndWarnsOnlyWhenUnconfirmed(bool confirmed)
    {
        using var harness = new BasketVmHarness();
        var checking = DebtPrepaymentTexts.Checking(10);
        harness.Vm.CartMessage = checking;
        var outcome = DebtPrepaymentTexts.Outcome(confirmed, 10, 20);
        var toasts = new List<string>();
        Action<string, bool> onToast = (message, _) => toasts.Add(message);
        CatalogCacheService.ToastRequested += onToast;
        try
        {
            var report = typeof(BasketPanelViewModel).GetMethod("ReportDebtPrepaymentAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
            await (Task)report.Invoke(harness.Vm, [Task.FromResult(outcome), checking])!;
        }
        finally
        {
            CatalogCacheService.ToastRequested -= onToast;
        }

        harness.Vm.CartMessage.Should().Be(outcome.Message);
        if (confirmed)
            toasts.Should().NotContain(outcome.Message, "учтена — без предупреждения");
        else
            toasts.Should().Contain(outcome.Message);
    }
}
