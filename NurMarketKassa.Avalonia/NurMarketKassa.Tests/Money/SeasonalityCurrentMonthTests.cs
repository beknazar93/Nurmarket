using FluentAssertions;
using NurMarketKassa.Services;
using P = NurMarketKassa.Services.AnalyticsReportData.ServerFigures.Product;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-28: текущий неполный месяц не считается месяцем с историей — без ложного «тихого месяца».</summary>
public sealed class SeasonalityCurrentMonthTests
{
    private static (DateTime, IReadOnlyList<P>?) Month(int month, params P[] products) => (new DateTime(2026, month, 1), products);

    [Fact]
    public void Current_month_is_not_history()
    {
        var months = new List<(DateTime MonthStart, IReadOnlyList<P>? Products)>
        {
            Month(10, new P("bread", "Хлеб", 10, 1000m, 0m), new P("milk", "Молоко", 10, 500m, 0m)),
            Month(11, new P("bread", "Хлеб", 10, 1000m, 0m), new P("milk", "Молоко", 10, 500m, 0m)),
            Month(12, new P("bread", "Хлеб", 1, 100m, 0m)), // декабрь идёт: молоко ещё не продавали
        };

        var report = AnalyticsReportData.BuildSeasonalityFromServer(months, new DateTime(2026, 12, 3));

        report.MonthCovered[11].Should().BeFalse("месяц не закончился");
        report.MonthCovered[10].Should().BeTrue();
        report.Rows.Single(r => r.Name == "Молоко").QuietMonths.Should().Be("—", "декабрь ещё идёт — не «тихий месяц»");
        report.ShopMonthRevenue[11].Should().Be(0);
    }

    [Fact]
    public void Only_current_month_gives_no_rows()
    {
        var months = new List<(DateTime MonthStart, IReadOnlyList<P>? Products)> { Month(12, new P("bread", "Хлеб", 1, 100m, 0m)) };

        var report = AnalyticsReportData.BuildSeasonalityFromServer(months, new DateTime(2026, 12, 3));

        report.Rows.Should().BeEmpty();
        report.MonthCovered.Should().AllBeEquivalentTo(false);
    }
}
