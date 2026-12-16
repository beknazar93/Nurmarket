using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Tests.Basket;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Shift;

/// <summary>2026-12-16 (аудит 16.12, дыра 3): отказ «смена не открыта» при оплате. Распознавание — по тексту и по коду shift_not_open; кнопка «Открыть смену и провести этот чек» открывает смену
/// и повторяет ТУ ЖЕ оплату (сумма и способ те же) один раз — вторая продажа не создаётся; не открылась смена / кассир отказался — чек остаётся в корзине, повтора нет.</summary>
[Collection("Wave5Database")]
public sealed class ShiftNotOpenRetryTests
{
    // ───────────── распознавание ─────────────

    [Theory]
    [InlineData("Смена не открыта. Сначала откройте смену на кассе, затем начните продажу")]
    [InlineData("Смена закрыта")]
    [InlineData("Откройте смену")]
    [InlineData("Смена принадлежит другому кассиру")]
    [InlineData("{\"code\":\"shift_not_open\"}")]
    [InlineData("shift_not_open")]
    [InlineData("shift_closed")]
    [InlineData("shift_not_owned")]
    [InlineData("shift_required")]
    public void Recognized_ByTextOrCode(string error) =>
        ShiftRefusal.LooksLikeShiftNotOpen(error).Should().BeTrue();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Недостаточно наличных в кассе")]
    [InlineData("Сервер NurCRM временно не отвечает (ошибка 502)")]
    [InlineData("Цена изменилась на сервере")]
    [InlineData("Оплата не проведена: нет открытой смены")] // наш собственный текст отказа от открытия — повторно смену не сбрасываем и не спрашиваем
    public void NotRecognized_OtherErrors(string? error) =>
        ShiftRefusal.LooksLikeShiftNotOpen(error).Should().BeFalse();

    [Fact]
    public void ErrorCodeInPayload_IsRecognized_AndGivesCashierText()
    {
        var payload = JsonDocument.Parse("{\"code\":\"shift_not_open\",\"detail\":\"x\"}").RootElement.Clone();
        var ex = new ApiException("raw", 400, payload);
        ShiftRefusal.IsShiftNotOpenCode(ex).Should().BeTrue();
        var text = PaymentErrorMessages.ForCashier(ex);
        text.Should().Be(ShiftRefusal.ShiftNotOpenText);
        ShiftRefusal.LooksLikeShiftNotOpen(text).Should().BeTrue("по тексту, который касса сама показала, отказ тоже узнаётся — в любом языке");
    }

    [Fact]
    public void ErrorCodeInErrorField_IsRecognized_AndOtherCodesAreNot()
    {
        var byError = new ApiException("raw", 400, JsonDocument.Parse("{\"error\":\"SHIFT_NOT_OPEN\"}").RootElement.Clone());
        ShiftRefusal.IsShiftNotOpenCode(byError).Should().BeTrue("регистр кода не важен");
        var other = new ApiException("Недостаточно наличных", 400, JsonDocument.Parse("{\"code\":\"cash_short\"}").RootElement.Clone());
        ShiftRefusal.IsShiftNotOpenCode(other).Should().BeFalse();
        PaymentErrorMessages.ForCashier(other).Should().Be("Недостаточно наличных", "прочие ошибки идут прежним путём");
        ShiftRefusal.IsShiftNotOpenCode(new ApiException("x", 400)).Should().BeFalse("без тела кода нет");
        ShiftRefusal.IsShiftNotOpenCode(new InvalidOperationException("shift_not_open")).Should().BeFalse("не ответ сервера");
    }

    // ───────────── повтор оплаты ─────────────

    /// <summary>Сервер: первый ответ — «смена не открыта» (продажа не создана), следующие — по сценарию.</summary>
    private sealed class ScriptedCheckout : IPosCheckoutService
    {
        public readonly List<PosCheckoutRequest> Requests = new();
        public int Sales; // сколько раз «сервер создал продажу»
        public Func<int, PosCheckoutResult> Reply { get; set; } = _ => PosCheckoutResult.Failed("Смена не открыта");
        private readonly Func<string?> _cartJson;
        public ScriptedCheckout(Func<string?> cartJson) => _cartJson = cartJson;

        public Task<PosCheckoutResult> CheckoutAsync(PosCheckoutRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var result = Reply(Requests.Count);
            if (result.IsSuccess)
                Sales++;
            return Task.FromResult(result);
        }

        public PosCheckoutResult Ok() => PosCheckoutResult.Succeeded(200, _cartJson() ?? "{}", null, "ok");

        public Task<bool> ApplyOrderDiscountAsync(Dictionary<string, string> discountBody, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task PrepareCartForCheckoutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<string?> RestartSaleSessionAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    private sealed class Kit : IDisposable
    {
        public CartService Cart = new();
        public FakePrompts Prompts = new();
        public ScriptedCheckout Checkout;
        public BasketPanelViewModel Vm;
        public int ShiftChecks;
        public bool ShiftOpens = true;

        public Kit()
        {
            NurMarketKassa.Tests.Helpers.CartTestHelper.StartEmptyCart(Cart);
            Checkout = new ScriptedCheckout(() => Cart.GetRawText());
            Vm = new BasketPanelViewModel(Cart, Prompts, Checkout, new FakeDeferred(), new FakeDisplay(), new FakeWindows { ConfirmPayment = true }, new FakeDialogs(), new InlineDispatcher());
            Vm.EnsureShiftBeforePayment = () =>
            {
                ShiftChecks++;
                return Task.FromResult(ShiftChecks == 1 || ShiftOpens); // перед оплатой смена «открыта» (так касса и ловит отказ сервера)
            };
            Vm.AddProductFromCatalogWithOverride(NurMarketKassa.Tests.Helpers.CartTestHelper.CreateProduct("p-" + Guid.NewGuid().ToString("N")[..6], "Товар", 100m), 2, 100);
        }

        public void Dispose()
        {
            Vm.Dispose();
            Cart.Dispose();
        }
    }

    private static async Task<bool> WaitAsync(Func<bool> condition, int ms = 8000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
        {
            if (condition())
                return true;
            await Task.Delay(40);
        }
        return condition();
    }

    [Fact]
    public async Task ShiftRefused_OpenShiftAccepted_SamePaymentRepeatedOnce_OneSale()
    {
        using var kit = new Kit();
        kit.Checkout.Reply = n => n == 1 ? PosCheckoutResult.Failed("Смена не открыта. Сначала откройте смену") : kit.Checkout.Ok();

        kit.Vm.PayCommand.Execute(null);

        (await WaitAsync(() => kit.Checkout.Requests.Count == 2)).Should().BeTrue("после «Открыть смену и провести» оплата повторена");
        await Task.Delay(300);
        kit.Checkout.Requests.Should().HaveCount(2, "ровно один повтор");
        kit.Checkout.Sales.Should().Be(1, "сервер создал одну продажу — первый отказ ничего не создал");
        kit.ShiftChecks.Should().Be(2, "смена проверена перед оплатой и открыта после отказа");
        kit.Checkout.Requests[1].ExpectedTotal.Should().Be(kit.Checkout.Requests[0].ExpectedTotal, "та же сумма");
        kit.Checkout.Requests[1].PaymentMethod.Should().Be(kit.Checkout.Requests[0].PaymentMethod, "тот же способ оплаты");
        kit.Checkout.Requests[1].CashReceived.Should().Be(kit.Checkout.Requests[0].CashReceived);
        kit.Prompts.Questions.Should().ContainSingle("кассира спросили один раз");
    }

    [Fact]
    public async Task ShiftRefused_CashierDeclines_NoRepeat_ReceiptStays()
    {
        using var kit = new Kit();
        kit.Prompts.Answer = false;

        kit.Vm.PayCommand.Execute(null);

        (await WaitAsync(() => kit.Prompts.Questions.Count == 1)).Should().BeTrue();
        await Task.Delay(400);
        kit.Checkout.Requests.Should().HaveCount(1, "отказался — повторной оплаты нет");
        kit.Checkout.Sales.Should().Be(0);
        kit.ShiftChecks.Should().Be(1, "смену не открывали");
        kit.Vm.Lines.Should().HaveCount(1, "чек остался в корзине");
    }

    [Fact]
    public async Task ShiftRefused_ShiftCannotBeOpened_NoRepeat_ReceiptStays()
    {
        using var kit = new Kit();
        kit.ShiftOpens = false;

        kit.Vm.PayCommand.Execute(null);

        (await WaitAsync(() => kit.ShiftChecks == 2)).Should().BeTrue();
        await Task.Delay(400);
        kit.Checkout.Requests.Should().HaveCount(1, "смена не открылась — оплату не повторяем");
        kit.Checkout.Sales.Should().Be(0);
        kit.Vm.Lines.Should().HaveCount(1, "чек остался в корзине");
    }

    [Fact]
    public async Task ShiftRefusedTwice_StopsAfterOneRepeat()
    {
        using var kit = new Kit(); // отказ при каждом обращении
        kit.Vm.PayCommand.Execute(null);

        (await WaitAsync(() => kit.Checkout.Requests.Count >= 2)).Should().BeTrue();
        await Task.Delay(600);
        kit.Checkout.Requests.Should().HaveCount(2, "не больше одного повтора за одну оплату");
        kit.Checkout.Sales.Should().Be(0);
        kit.Vm.Lines.Should().HaveCount(1);
    }

    [Fact]
    public async Task OtherRefusal_DoesNotAskToOpenShift()
    {
        using var kit = new Kit();
        kit.Checkout.Reply = _ => PosCheckoutResult.Failed("Недостаточно наличных в кассе");

        kit.Vm.PayCommand.Execute(null);

        (await WaitAsync(() => kit.Checkout.Requests.Count == 1)).Should().BeTrue();
        await Task.Delay(400);
        kit.Prompts.Questions.Should().BeEmpty("вопрос про смену — только при отказе «смена не открыта»");
        kit.Checkout.Requests.Should().HaveCount(1);
        kit.ShiftChecks.Should().Be(1);
    }
}
