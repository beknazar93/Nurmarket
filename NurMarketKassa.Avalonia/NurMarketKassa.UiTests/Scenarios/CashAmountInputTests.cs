using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using Xunit;

namespace NurMarketKassa.UiTests.Scenarios;

/// <summary>2026-11-28 (аудит «10 из 10», касса): ввод суммы наличных руками (открытие/закрытие смены, оплата долга, выплаты). «1.000» раньше тихо
/// становилось 1 сом, «33,333» — 33,33: смена открывалась на 1 сом вместо 1000, долг гасился на 1,50 вместо 1500. Теперь больше двух знаков после
/// разделителя отклоняется (как в окне оплаты — CheckoutValidation), понятный текст — <see cref="CashAmountInput.ProblemText"/>.
/// Чистая арифметика — окна не создаются.</summary>
public sealed class CashAmountInputTests
{
    [Theory]
    [InlineData("1500", 1500)]
    [InlineData("1500,50", 1500.50)]
    [InlineData("1500.5", 1500.5)]
    [InlineData("1 500,50", 1500.50)]
    [InlineData("1,500.50", 1500.50)]
    [InlineData("1.500,50", 1500.50)]
    [InlineData("0,00", 0)]
    [InlineData("1000.00", 1000)] // то, что касса сама подставляет в поле
    [InlineData("12,5", 12.5)]
    [InlineData("7.", 7)]
    public void ValidAmounts_AreParsed(string text, double expected)
    {
        CashAmountInput.TryParse(text, out var value).Should().BeTrue();
        value.Should().Be((decimal)expected);
        CashAmountInput.ProblemText(text).Should().BeNull();
    }

    [Theory]
    [InlineData("1.000")]   // тысяча или единица — не угадываем
    [InlineData("1,500")]
    [InlineData("12.345")]
    [InlineData("33,333")]
    [InlineData("1 500,555")]
    [InlineData("0.0001")]
    public void MoreThanTwoDecimals_IsRejected_WithAReadableReason(string text)
    {
        CashAmountInput.TryParse(text, out _).Should().BeFalse($"«{text}» нельзя молча превращать в другую сумму");
        CashAmountInput.HasTooManyDecimals(text).Should().BeTrue();
        CashAmountInput.ProblemText(text).Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1.500.000")]
    [InlineData("-5")]
    [InlineData("1e3")]
    public void OtherGarbage_StaysRejected_WithoutTheDecimalsText(string text)
    {
        CashAmountInput.TryParse(text, out _).Should().BeFalse();
        CashAmountInput.ProblemText(text).Should().BeNull("причина не в знаках после запятой — окно покажет своё общее сообщение");
    }
}
