using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-21 (аудит, Б6 и Б5): деньги отчётов по партиям и категориям читаются как decimal, а не double (0,1 + 0,2 ровно 0,3; большие суммы без потери копеек);
/// количество проданного в «Финансах» дробное (весовой товар 0,4 кг не становится 0).</summary>
public sealed class MoneyDecimalReportsTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Batch_report_page_reads_money_as_decimal_so_0_1_plus_0_2_is_exactly_0_3()
    {
        var page = ServerStock.ParseBatchProfitPage(J("""
        {"results":[
          {"batch_id":"b1","product_id":"p","sales_qty":1,"revenue":0.1,"cogs":0.1,"gross_profit":0.0,"unit_cost":0.1},
          {"batch_id":"b2","product_id":"p","sales_qty":1,"revenue":0.2,"cogs":0.2,"gross_profit":0.0,"unit_cost":0.2}],
         "totals":{"revenue":0.3,"cogs":0.3,"gross_profit":0.0,"sales_qty":2}}
        """));

        page.Rows.Sum(r => r.Revenue!.Value).Should().Be(0.3m, "0,1 + 0,2 в decimal — ровно 0,3 (в double было бы 0,30000000000000004)");
        page.TotalRevenue.Should().Be(0.3m);
        page.Rows[0].UnitCost.Should().Be(0.1m);

        var report = BatchProfit.FromAnalyticsRows(page.Rows);
        report.TotalRevenue.Should().Be(0.3m);
        report.TotalCost.Should().Be(0.3m);
    }

    [Fact]
    public void Big_sums_keep_every_kopeck()
    {
        var page = ServerStock.ParseBatchProfitPage(J("""
        {"results":[{"batch_id":"b1","product_id":"p","sales_qty":3,"revenue":123456789012.34,"cogs":99999999999.99,"gross_profit":23456789012.35}],
         "totals":{"revenue":123456789012.34,"cogs":99999999999.99,"gross_profit":23456789012.35,"sales_qty":3}}
        """));

        page.Rows[0].Revenue.Should().Be(123456789012.34m);
        page.TotalCogs.Should().Be(99999999999.99m);
        var row = BatchProfit.FromAnalyticsRows(page.Rows).Rows.Single();
        row.Revenue.Should().Be(123456789012.34m);
        row.Cost.Should().Be(99999999999.99m);
        row.Profit.Should().Be(23456789012.35m);
    }

    [Fact]
    public void Money_given_as_a_string_and_a_missing_value_are_read_correctly()
    {
        var page = ServerStock.ParseBatchProfitPage(J("""
        {"results":[{"batch_id":"b1","product_id":"p","sales_qty":1,"revenue":"1250.50","cogs":null}]}
        """));

        page.Rows[0].Revenue.Should().Be(1250.50m);
        page.Rows[0].Cogs.Should().BeNull("нет права видеть закупку — «неизвестно», не 0");
    }

    [Fact]
    public void Product_batches_money_is_decimal_too()
    {
        var batches = ServerStock.ParseBatches(J("""[{"id":"b1","qty_in":1,"qty_left":1,"sales_qty":2,"revenue":0.1,"cogs":0.2,"gross_profit":-0.1}]"""));

        batches[0].Revenue.Should().Be(0.1m);
        var report = BatchProfit.FromServerBatches(batches);
        (report.Rows[0].Revenue + 0.2m).Should().Be(0.3m);
        report.Rows[0].Cost.Should().Be(0.2m);
    }

    [Fact]
    public void Category_report_sums_money_in_decimal()
    {
        var rep = CategoryAnalyticsData.ParseProducts(J("""
        {"tables":{"top_products_by_revenue":[
            {"name":"А","category":"К","qty_sold":1,"revenue":0.1,"purchase_price":0,"cogs":0.05},
            {"name":"Б","category":"К","qty_sold":1,"revenue":0.2,"purchase_price":0,"cogs":0.05}],
          "categories":[{"category_id":"c1","category":"К","revenue":0.3,"qty_sold":2,"transactions":2}]}}
        """))!;

        rep.Rows[0].Revenue.Should().Be(0.1m);
        rep.Rows.Sum(r => r.Revenue).Should().Be(0.3m);
        var total = CategoryAnalyticsData.Sum(rep, (_, _) => true, _ => true);
        total.Revenue.Should().Be(0.3m);
        total.Cost.Should().Be(0.1m);
        total.Gross.Should().Be(0.2m);
    }

    [Fact]
    public void Category_report_keeps_big_revenue_exactly()
    {
        var rep = CategoryAnalyticsData.ParseProducts(J("""
        {"tables":{"top_products_by_revenue":[{"name":"А","category":"К","qty_sold":5,"revenue":98765432109.87,"purchase_price":0,"cogs":1234567890.12}],
          "categories":[{"category_id":"c1","category":"К","revenue":98765432109.87,"qty_sold":5,"transactions":1}]}}
        """))!;

        var total = CategoryAnalyticsData.Sum(rep, (_, _) => true, _ => true);
        total.Revenue.Should().Be(98765432109.87m);
        total.Gross.Should().Be(98765432109.87m - 1234567890.12m);
    }

    /// <summary>2026-12-21 (проверка): число строкой «450,5» (запятая) не должно читаться как 4505 — NumberStyles.Any принимал запятую за разделитель тысяч; теперь Float.</summary>
    [Fact]
    public void A_comma_in_a_string_number_is_not_read_as_thousands_separator()
    {
        var category = CategoryAnalyticsData.ParseProducts(J("""
        {"tables":{"top_products_by_revenue":[
            {"name":"А","category":"К","qty_sold":"2","revenue":"450,5","purchase_price":0,"cogs":"100,5"},
            {"name":"Б","category":"К","qty_sold":"2","revenue":"450.5","purchase_price":0,"cogs":"100.5"}],
          "categories":[{"category_id":"c1","category":"К","revenue":"450,5","qty_sold":2,"transactions":1}]}}
        """))!;
        category.Rows[0].Revenue.Should().NotBe(4505m).And.NotBe(450.5m, "«450,5» с запятой не читается числом: неизвестно, а не 4505");
        category.Rows[0].Cogs.Should().BeNull("«100,5» — не число для Float, а не 1005");
        category.Rows[1].Revenue.Should().Be(450.5m);
        category.Rows[1].Cogs.Should().Be(100.5m);
        category.Categories.Single().Revenue.Should().NotBe(4505m);

        var abc = AnalyticsReportData.ServerFigures.ParseProducts(J("""
        {"top_products_by_revenue":[{"name":"А","qty_sold":"2","revenue":"450,5","purchase_price":0,"cogs":"1,5"},
                                    {"name":"Б","qty_sold":"2","revenue":"450.5","purchase_price":0,"cogs":"1.5"}]}
        """));
        abc[0].Revenue.Should().NotBe(4505);
        abc[0].Cogs.Should().BeNull();
        abc[1].Revenue.Should().Be(450.5m);
        abc[1].Cogs.Should().Be(1.5m);
    }

    [Theory]
    [InlineData(0.4, "0.4")]
    [InlineData(0.0004, "0")]
    [InlineData(5.0, "5")]
    [InlineData(1.2345, "1.235")]
    public void Finance_quantity_keeps_the_fraction_of_a_weighed_product(double server, string expected)
    {
        FinanceQuantity.FromServer(server).Should().Be(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Finance_quantity_of_04_kg_is_not_zero_and_sums_without_loss()
    {
        var parts = new[] { 0.4, 0.4, 0.2 }.Select(FinanceQuantity.FromServer).ToList();

        parts[0].Should().BeGreaterThan(0m, "раньше (int)Math.Round(0,4) давало 0 шт");
        parts.Sum().Should().Be(1m);
        FinanceQuantity.Text(0.4m).Should().Be(0.4m.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture));
        FinanceQuantity.Text(5.000m).Should().Be(5m.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture), "целые без дроби");
        FinanceQuantity.FromServer(double.NaN).Should().Be(0m);
    }
}
