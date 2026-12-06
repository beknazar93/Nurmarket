using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-05 (идея из инструкции UMAG, одобрил владелец): «+ купюра» в окне оплаты и банк в одно касание (модель окна).</summary>
public sealed class CheckoutQuickPayTests
{
    private static CheckoutViewModel Create(double total) =>
        new(new CartTotalsCalculator.CartTotals { Subtotal = total, TotalDue = total, LineCount = 1 }, "", "");

    [Fact]
    public void FirstAdd_ReplacesPrefilledTotal_ThenSumsBills()
    {
        var vm = Create(1234.56);
        vm.CashReceived.Should().Be("1234,56");
        vm.IsCashAmountAuto.Should().BeTrue();

        vm.AddCash(1000);
        vm.CashReceived.Should().Be("1000,00", "подставленный итог первое «+» заменяет, а не прибавляет к нему");
        vm.CanPay.Should().BeFalse();
        vm.AddCash(200);
        vm.AddCash(200);

        vm.CashReceived.Should().Be("1400,00");
        vm.ChangeAmountDisplay.Should().Be(MoneyText.Amount(1400 - 1234.56));
        vm.CanPay.Should().BeTrue();
        vm.CashReceivedForApi.Should().Be("1400.00");
    }

    [Fact]
    public void Add_ContinuesAmountTypedByCashier_IncludingKopecks()
    {
        var vm = Create(100);
        vm.CashReceived = "20,50";

        vm.AddCash(100);

        vm.CashReceived.Should().Be("120,50");
    }

    [Fact]
    public void Add_WhenSumEqualsTotalText_KeepsSumming()
    {
        var vm = Create(200);
        vm.AddCash(200);
        vm.CashReceived.Should().Be("200,00");
        vm.IsCashAmountAuto.Should().BeFalse("это купюра покупателя, а не подставленный итог");

        vm.AddCash(200);

        vm.CashReceived.Should().Be("400,00");
    }

    [Fact]
    public void RoundSuggestion_IsCashierAmount_ExactIsNot()
    {
        var vm = Create(500);
        vm.CashSuggestion1.Should().Be(500);
        vm.ApplyCashSuggestion1Command.Execute(null); // «500» — купюра
        vm.AddCash(200);
        vm.CashReceived.Should().Be("700,00");

        vm.ExactCashCommand.Execute(null); // «Ровно» — итог
        vm.AddCash(200);
        vm.CashReceived.Should().Be("200,00");
    }

    [Fact]
    public void Clear_EmptiesField_AndAddStartsFromZero()
    {
        var vm = Create(300);
        vm.AddCash(1000);

        vm.ClearCashCommand.Execute(null);

        vm.CashReceived.Should().BeEmpty();
        vm.CanPay.Should().BeFalse();
        vm.AddCash(50);
        vm.CashReceived.Should().Be("50,00");
    }

    [Fact]
    public void Add_DoesNotOverwriteInvalidInput()
    {
        var vm = Create(300);
        vm.CashReceived = "1.000";

        vm.AddCash(200);

        vm.CashReceived.Should().Be("1.000", "неверно набранное не заменяем молча — подсказка говорит, что не так");
        vm.CanPay.Should().BeFalse();
    }

    [Fact]
    public void Add_IgnoredOutsideCashMode()
    {
        var vm = Create(300);
        vm.IsTransfer = true;
        vm.AddCash(200);
        vm.IsCash = true;

        vm.CashReceived.Should().Be("300,00");
    }

    [Fact]
    public void SwitchingMethodAndBack_KeepsWhoEnteredTheAmount()
    {
        var typed = Create(300);
        typed.AddCash(500);
        typed.IsTransfer = true;
        typed.IsCash = true;
        typed.AddCash(100);
        typed.CashReceived.Should().Be("600,00", "набранное купюрами пережило переключение");

        var auto = Create(300);
        auto.IsTransfer = true;
        auto.IsCash = true;
        auto.AddCash(100);
        auto.CashReceived.Should().Be("100,00", "подставленный итог так и остался подставленным");
    }

    [Fact]
    public void DiscountChange_RefillsTotalAsAuto_ButKeepsTypedAmount()
    {
        var vm = Create(300);
        vm.IsDiscountSum = true;
        vm.DiscountInput = "100";
        vm.CashReceived.Should().Be("200,00");
        vm.AddCash(500);
        vm.CashReceived.Should().Be("500,00", "после скидки в поле снова подставленный итог");

        vm.DiscountInput = "50";
        vm.AddCash(50);
        vm.CashReceived.Should().Be("550,00", "набранную сумму смена скидки не трогает");
    }

    [Fact]
    public void BankChips_FollowBanksAndSelection()
    {
        var vm = Create(100);
        vm.Banks = new() { new BankAccount { BankName = "MBank" }, new BankAccount { BankName = "Элдик Банк" } };
        vm.SelectedBank = vm.Banks[0];

        vm.ShowBankPicker.Should().BeTrue();
        vm.ShowBankChips.Should().BeTrue();
        vm.ShowBankList.Should().BeFalse();
        vm.BankChips.Select(c => c.Name).Should().Equal("MBank", "Элдик Банк");
        vm.BankChips.Select(c => c.IsSelected).Should().Equal(true, false);

        vm.SelectBankChipCommand.Execute(vm.Banks[1]);
        vm.SelectedBank.Should().BeSameAs(vm.Banks[1]);
        vm.BankChips.Select(c => c.IsSelected).Should().Equal(false, true);

        vm.StepBank(1);
        vm.SelectedBank!.BankName.Should().Be("Элдик Банк", "по кругу не ходим, как в списке");
        vm.StepBank(-1);
        vm.SelectedBank!.BankName.Should().Be("MBank");
    }

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(2, true, false)]
    [InlineData(4, true, false)]
    [InlineData(5, false, true)]
    public void BankPicker_ChipsOrListByCount(int count, bool chips, bool list)
    {
        var vm = Create(100);
        vm.Banks = new(Enumerable.Range(1, count).Select(i => new BankAccount { BankName = "Банк " + i }));

        vm.ShowBankChips.Should().Be(chips);
        vm.ShowBankList.Should().Be(list);
        vm.ShowBankPicker.Should().Be(count > 1);
    }

    [Fact]
    public void BankPicker_LongSingleWordName_UsesList()
    {
        var vm = Create(100);
        vm.Banks = new() { new BankAccount { BankName = "MBank" }, new BankAccount { BankName = "Кыргызкоммерцбанк" } };

        vm.ShowBankList.Should().BeTrue("название в кнопке обрезалось бы");
        vm.ShowBankChips.Should().BeFalse();
    }
}
