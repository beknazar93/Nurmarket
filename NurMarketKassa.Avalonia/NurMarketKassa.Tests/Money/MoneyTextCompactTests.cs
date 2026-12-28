using FluentAssertions;
using NurMarketKassa.Services;
using Xunit;

namespace NurMarketKassa.Tests.Money;

// 2026-12-28 (живая проверка, сезонность у владельца): девятизначная сумма месяца «102 378 53:» обрезалась в столбике шириной 62 —
// короткая запись MoneyText.Compact: до миллиона как счётчик, дальше «102,4 млн».
public class MoneyTextCompactTests
{
    [Fact]
    public void Below_a_million_is_the_plain_counter()
    {
        MoneyText.Compact(102_378).Should().Be(MoneyText.Count(102_378));
        MoneyText.Compact(0).Should().Be(MoneyText.Count(0));
    }

    [Fact]
    public void Millions_are_short_and_fit_a_narrow_column()
    {
        var text = MoneyText.Compact(102_378_530);
        text.Should().StartWith("102").And.EndWith(Tr.T("млн", "млн", "M", "mn", "mln"));
        text.Length.Should().BeLessThanOrEqualTo(10, "столбик месяца узкий");
        MoneyText.Compact(1_000_000).Should().StartWith("1");
    }

    [Fact]
    public void Not_a_number_does_not_throw()
    {
        MoneyText.Compact(double.NaN).Should().NotBeNullOrEmpty();
    }
}
