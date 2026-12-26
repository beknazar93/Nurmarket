using FluentAssertions;
using NurMarketKassa.Services;
using P = NurMarketKassa.Services.AnalyticsReportData.ServerFigures.Product;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-26 (живая проверка владельца: «не работает сезонность»): в программе владельца своих продаж нет — таблица товаров «Сезонности»
/// была пуста («история короткая») при 9 месяцах продаж на сервере. Теперь товары по месяцам — с сервера (tab=products за каждый месяц).</summary>
public sealed class SeasonalityFromServerTests
{
    private static (DateTime, IReadOnlyList<P>?) Month(int year, int month, params P[] products) => (new DateTime(year, month, 1), products);

    [Fact]
    public void Server_months_give_seasonal_and_year_round_products()
    {
        var months = new List<(DateTime MonthStart, IReadOnlyList<P>? Products)>
        {
            Month(2026, 1), Month(2026, 2), Month(2026, 3), // магазина ещё нет — «неизвестно», не ноль
            Month(2026, 4, new P("bread", "Хлеб", 10, 1000m, 0m)),
            Month(2026, 5, new P("bread", "Хлеб", 10, 1000m, 0m)),
            Month(2026, 6, new P("bread", "Хлеб", 10, 1000m, 0m), new P("ice", "Мороженое", 50, 5000m, 0m)),
            Month(2026, 7, new P("bread", "Хлеб", 10, 1000m, 0m), new P("ice", "Мороженое", 60, 6000m, 0m)),
            Month(2026, 8, new P("bread", "Хлеб", 10, 1000m, 0m), new P("ice", "Мороженое", 40, 4000m, 0m)),
            Month(2026, 9, new P("bread", "Хлеб", 10, 1000m, 0m)),
            Month(2026, 10, new P("bread", "Хлеб", 10, 1000m, 0m)),
            Month(2026, 11, new P("bread", "Хлеб", 10, 1000m, 0m)),
            (new DateTime(2026, 12, 1), null), // сервер не ответил за месяц — «неизвестно»
        };

        var report = AnalyticsReportData.BuildSeasonalityFromServer(months);

        report.Reliable.Should().BeTrue("весна, лето и осень — три сезона");
        report.MonthCovered.Take(3).Should().AllBeEquivalentTo(false, "до первой продажи магазина — нет истории");
        report.MonthCovered[11].Should().BeFalse("сервер не ответил за декабрь");
        report.Rows.Should().HaveCount(2);
        report.Rows.Single(r => r.Name == "Мороженое").Kind.Should().Be("Сезонный");
        report.Rows.Single(r => r.Name == "Мороженое").PeakSeason.Should().Be("лето");
        report.Rows.Single(r => r.Name == "Хлеб").Kind.Should().Be("Круглогодичный");
        report.Rows.First().Name.Should().Be("Мороженое", "сезонные — наверх");
        report.ShopMonthRevenue[6].Should().Be(7000);
    }

    [Fact]
    public void No_server_sales_is_empty_not_crash()
    {
        var months = Enumerable.Range(1, 12).Select(m => ((DateTime, IReadOnlyList<P>?))(new DateTime(2026, m, 1), Array.Empty<P>())).ToList();
        var report = AnalyticsReportData.BuildSeasonalityFromServer(months);
        report.Rows.Should().BeEmpty();
        report.Reliable.Should().BeFalse();
        report.Note.Should().NotBeNullOrWhiteSpace();
    }
}
