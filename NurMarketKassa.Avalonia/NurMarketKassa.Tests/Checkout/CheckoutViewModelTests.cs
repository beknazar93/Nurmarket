using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels;

namespace NurMarketKassa.Tests.Checkout;

public sealed class CheckoutViewModelTests
{
    [Fact]
    public void SwitchingTransferThenCash_RestoresCashAndEnablesPayment()
    {
        var viewModel = CreateViewModel(1870.09);
        viewModel.CashReceived = "2000.00"; // ввод с точкой тоже разбирается

        viewModel.IsTransfer = true;
        viewModel.IsCash = true;

        viewModel.PaymentMethod.Should().Be("cash");
        // 2026-11-05: с 22.10.2026 (аудит 1.17.59) поле показывает запятую — «2000,00»; на сервер и в расчёт уходит точка.
        viewModel.CashReceived.Should().Be("2000,00");
        viewModel.CanPay.Should().BeTrue();
    }

    [Fact]
    public void SwitchingBackToCash_UsesExactTotal_WhenPreviousCashIsInvalid()
    {
        var viewModel = CreateViewModel(1870.09);
        viewModel.CashReceived = "";

        viewModel.IsTransfer = true;
        viewModel.IsCash = true;

        // 2026-11-05: запятая в поле ввода (см. выше), расчёт и API — через точку.
        viewModel.CashReceived.Should().Be("1870,09");
        viewModel.CanPay.Should().BeTrue();
    }

    [Fact]
    public void TransferPayment_IsEnabledOnlyForExistingQrFile()
    {
        var qrPath = Path.GetTempFileName();
        try
        {
            var viewModel = CreateViewModel(100);
            viewModel.SelectedBank = new BankAccount
            {
                BankName = "Test Bank",
                QrCodeImagePath = qrPath,
            };
            viewModel.IsTransfer = true;

            viewModel.HasQrCode.Should().BeTrue();
            viewModel.CanPay.Should().BeTrue();
        }
        finally
        {
            File.Delete(qrPath);
        }
    }

    [Fact]
    public void PaymentIsBlocked_WhenFixedDiscountExceedsReceiptAmount()
    {
        var viewModel = CreateViewModel(100);
        var closed = false;
        viewModel.RequestClose += _ => closed = true;
        viewModel.IsDiscountSum = true;
        viewModel.DiscountInput = "150";

        viewModel.PayCommand.Execute(null);

        closed.Should().BeFalse();
        viewModel.ErrorMessage.Should().Contain("не может превышать");
    }

    // 2026-11-13 (находка проверяющего п. 4): скидка на чек, введённая в окне оплаты, проверяется на «ниже закупки» ДО приёма денег.
    [Fact]
    public void PaymentIsBlocked_WhenDiscountEnteredInWindowGoesBelowCost_AndFreedAfterChange()
    {
        var viewModel = CreateViewModel(100);
        var seen = new List<double>();
        // закупка 80: скидка на чек больше 20 уводит цену ниже закупки
        viewModel.BelowCostCheck = discount => { seen.Add(discount); return discount > 20 ? "ниже закупки" : null; };
        viewModel.CanPay.Should().BeTrue("скидки нет — продажа не ниже закупки");

        viewModel.IsDiscountSum = true;
        viewModel.DiscountInput = "30";
        viewModel.HasBelowCostBlock.Should().BeTrue();
        viewModel.BelowCostBlockText.Should().Be("ниже закупки");
        viewModel.CanPay.Should().BeFalse("оплату по QR/карте не принимаем, пока скидка уводит цену ниже закупки");
        viewModel.HasPayBlockedHint.Should().BeTrue();
        var closed = false;
        viewModel.RequestClose += _ => closed = true;
        viewModel.PayCommand.Execute(null);
        closed.Should().BeFalse();

        viewModel.DiscountInput = "10";
        viewModel.HasBelowCostBlock.Should().BeFalse();
        viewModel.CanPay.Should().BeTrue();
        seen.Should().Contain(30d).And.Contain(10d);
    }

    // 2026-11-20: «Сумма позиций» без скидок/округления повторяла «Итог к оплате» — строка видна только при составе итога.
    [Fact]
    public void SubtotalRow_HiddenWithoutBreakdown_ShownWithDiscount()
    {
        var viewModel = CreateViewModel(100);
        viewModel.ShowSubtotalRow.Should().BeFalse("итог = сумма позиций — дубль не нужен");
        viewModel.IsDiscountSum = true;
        viewModel.DiscountInput = "10";
        viewModel.ShowSubtotalRow.Should().BeTrue("со скидкой строка начинает состав итога");
    }

    // ───────────── 2026-12-21: страховка от петли отказов «Сумма чека на сервере 5403,04, а в окне оплаты было 5402,94» ─────────────

    [Fact]
    public void ServerTotal_BecomesTheWindowTotal_AndChangeIsCountedFromIt()
    {
        var viewModel = CreateViewModel(5402.94);
        viewModel.UseServerTotal(5403.04);

        viewModel.EffectiveTotalDue.Should().BeApproximately(5403.04, 1e-9, "окно берёт итог сервера, а не пересчёт кассы");
        viewModel.UsesServerTotal.Should().BeTrue();
        viewModel.CashReceived.Should().Be("5403,04", "«Получено» по умолчанию — итог сервера");
        // 2026-12-24 (аудит №8, п. 3): сумма сервера выше кассовой — оплата только после явного «Да, взять X»
        viewModel.CanPay.Should().BeFalse("сумма сервера выше расчёта кассы — нужно подтверждение кассира");
        viewModel.ConfirmServerTotalCommand.Execute(null);
        viewModel.CanPay.Should().BeTrue();

        viewModel.CashReceived = "6000,00";
        viewModel.ChangeAmountDisplay.Should().Contain("596,96", "сдача — от итога сервера: 6000 − 5403,04");
    }

    [Fact]
    public void ServerTotal_LowerThanTillTotal_IsAlsoUsed_ButOnlyAsShownToTheCashier()
    {
        var viewModel = CreateViewModel(100);
        viewModel.UseServerTotal(95);

        viewModel.EffectiveTotalDue.Should().Be(95);
        viewModel.CashReceived.Should().Be("95,00");
    }

    [Fact]
    public void WithoutServerTotal_TheTotalIsTheTillCalculation_AsBefore()
    {
        var viewModel = CreateViewModel(5402.94);

        viewModel.EffectiveTotalDue.Should().BeApproximately(5402.94, 1e-9);
        viewModel.UsesServerTotal.Should().BeFalse();
        viewModel.CashReceived.Should().Be("5402,94");
    }

    [Fact]
    public void ServerTotal_IsDroppedWhenTheCashierChangesTheDiscount()
    {
        var viewModel = CreateViewModel(100);
        viewModel.UseServerTotal(105);
        viewModel.EffectiveTotalDue.Should().Be(105);

        viewModel.IsDiscountSum = true;
        viewModel.DiscountInput = "10";

        viewModel.UsesServerTotal.Should().BeFalse("скидку поменяли — итог сервера под неё не годится, считаем как раньше");
        viewModel.EffectiveTotalDue.Should().Be(90);
    }

    [Fact]
    public void ServerTotal_MixedPaymentAmountsAreSplitFromTheServerTotal()
    {
        var viewModel = CreateViewModel(5402.94);
        viewModel.UseServerTotal(5403.04);

        viewModel.IsMixed = true;
        viewModel.MixedCashAmount.Should().Be("5403,04", "смешанная оплата: всё наличными от итога сервера");
        viewModel.MixedCashAmount = "1000,00";
        viewModel.MixedNonCashAmount.Should().Be("4403,04", "остаток безналом — от итога сервера, а не от пересчёта кассы");
    }

    [Fact]
    public void ServerTotal_NegativeOrNaN_IsIgnored()
    {
        var viewModel = CreateViewModel(100);
        viewModel.UseServerTotal(double.NaN);
        viewModel.UseServerTotal(-5);

        viewModel.UsesServerTotal.Should().BeFalse();
        viewModel.EffectiveTotalDue.Should().Be(100);
    }

    private static CheckoutViewModel CreateViewModel(double total) =>
        new(
            new CartTotalsCalculator.CartTotals
            {
                Subtotal = total,
                TotalDue = total,
                LineCount = 1,
            },
            "",
            "");
}
