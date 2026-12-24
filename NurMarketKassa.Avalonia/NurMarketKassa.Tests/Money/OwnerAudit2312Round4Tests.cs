using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-23 (аудит программы владельца №4): «По категориям» — деньги с долгом и штуки/чеки оплаченных не смешиваются молча («Средний чек» — «—»),
/// сведение «Все категории» с плиткой «Выручка и оплаты» числом; «Продажи» — прибыль после живого обновления и «данные на ЧЧ:мм» по сводке;
/// зарплата от прибыли — «Прочие» не обрезаются до нуля, без себестоимости — «неизвестно»; партии — cogs = 0 у проданного неизвестен;
/// «Туши» — туши без данных о продажах не складываются нулями; «Продажи в убыток» — «показаны первые N из M» и «НЕПОЛНО».</summary>
public sealed class OwnerAudit2312Round4Tests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    // ------------------------------------------------------------------ п. 1: «По категориям»

    private const string AbcJson = """
        {"items":[
          {"id":"c1","name":"Бакалея","revenue":"10000.00","profit":"2500.00"},
          {"id":"c2","name":"Молочка","revenue":"6000.00","profit":"900.50"},
          {"id":null,"name":"Без категории","revenue":"1000.00","profit":"-100.00"}]}
        """;

    [Fact]
    public void MixedBasis_AverageReceiptIsUnknown_NotAbcMoneyDividedByPaidReceipts()
    {
        var items = CategoryAnalyticsData.ParseAbcCategories(Json(AbcJson))!;
        var basis = new CategoryAnalyticsData.Totals(900m, 600m, 42, 7, 1);
        basis.MixedBasis.Should().BeFalse();
        basis.AvgReceipt.Should().Be(900m / 7, "один источник — средний чек считается");

        var abc = CategoryAnalyticsData.FromAbcItems(basis, items, (_, _) => true);
        abc.MixedBasis.Should().BeTrue();
        abc.AvgReceipt.Should().BeNull("выручка с долгом / чеки только оплаченные — «—»");
        new CategoryAnalyticsData { Current = abc }.MixedBasisNote().Should().Contain("Средний чек");
        new CategoryAnalyticsData { Current = basis }.MixedBasisNote().Should().BeNull();
        (basis with { Receipts = 0 }).AvgReceipt.Should().BeNull();
    }

    [Fact]
    public void AllCategories_ReconcileWithPaidTile_ByNumbers()
    {
        var items = CategoryAnalyticsData.ParseAbcCategories(Json(AbcJson))!;
        // pnl: 17 000 категорий + 200 «Без товара» − 500 скидок на чек = 16 700 (все чеки); оплаченные 15 900 → в долг 800
        var abcSummary = CategoryAnalyticsData.Reconcile(items, Json("""{"revenue":"16700.00","gross_profit":"2950.50","breakdown":{"custom_services":{"revenue":"200.00","gross_profit":"150.00"}}}"""))!;
        var data = new CategoryAnalyticsData
        {
            Current = CategoryAnalyticsData.FromAbcItems(CategoryAnalyticsData.Totals.Empty, items, (_, _) => true),
            AbcSummary = abcSummary,
            PaidRevenue = 15900m,
        };
        data.PaidRevenueDifference.Should().Be(1100m, "17 000 − 15 900");
        data.DebtSales.Should().Be(800m, "16 700 − 15 900");
        var line = data.ReconcileLines().Single(l => l.Contains("Выручка и оплаты"));
        line.Should().Contain(MoneyText.Som(17000m)).And.Contain(MoneyText.Som(200m)).And.Contain(MoneyText.Som(-500m))
            .And.Contain(MoneyText.Som(16700m)).And.Contain(MoneyText.Som(800m)).And.Contain(MoneyText.Som(15900m)).And.Contain(MoneyText.Som(1100m));

        new CategoryAnalyticsData { Current = data.Current, AbcSummary = abcSummary }.ReconcileLines()
            .Should().NotContain(l => l.Contains("Выручка и оплаты"), "плитка не пришла — сводить не с чем");
    }

    [Fact]
    public void AbcCategoriesSlice_SaysItDiffersFromCategoriesWindow()
    {
        AnalyticsReportData.CategorySourceNote.Should().Contain("По категориям");
    }

    // ------------------------------------------------------------------ п. 2, 3: «Продажи»

    [Fact]
    public void LiveProfit_ServerThenFallbackThenUnknown_NeverHangs()
    {
        OwnerReportRules.LiveProfit(true, 10_000).Should().Be(OwnerReportRules.LiveProfitSource.Server);
        OwnerReportRules.LiveProfit(false, 150).Should().Be(OwnerReportRules.LiveProfitSource.Fallback);
        OwnerReportRules.LiveProfit(false, 2000).Should().Be(OwnerReportRules.LiveProfitSource.Fallback);
        OwnerReportRules.LiveProfit(false, 2001).Should().Be(OwnerReportRules.LiveProfitSource.Unknown);
    }

    [Fact]
    public void SummaryAsOf_IsSummaryTime_AndMarksStaleSummary()
    {
        var now = new DateTime(2026, 12, 23, 10, 40, 0);
        var at = new DateTime(2026, 12, 23, 9, 5, 0);
        OwnerReportRules.SummaryAsOf(at, false, now).Should().Contain("09:05").And.NotContain("10:40");
        OwnerReportRules.SummaryAsOf(at, true, now).Should().Contain("09:05").And.Contain("не обновилась");
        OwnerReportRules.SummaryAsOf(null, true, now).Should().Contain("10:40").And.NotContain("не обновилась");
    }

    // ------------------------------------------------------------------ п. 5: зарплата от прибыли

    [Fact]
    public void ExpenseLines_OtherIsNotClampedToZero_LinesSumToServerTotal()
    {
        // сервер: зарплата 0, прочие 300, всего 300; по статьям расходов зарплата 1000 — «Прочие» = 300 − 1000 = −700 (было 0: строки давали 1000 > 300)
        var opex = Json("""{"salaries":"0","rent":"0","taxes":"0","utilities":"0","other":"300","total":"300"}""");
        var lines = ProfitReport.ExpenseLines(opex, new Dictionary<string, decimal> { ["salaries"] = 1000m }, []); // 2026-12-23 (аудит №7, п. 7): суммы по статьям — decimal
        lines.Single(l => l.Key == "salaries").Amount.Should().Be(1000);
        lines.Single(l => l.Key == "other").Amount.Should().Be(-700);
        lines.Sum(l => l.Amount).Should().Be(300, "сумма строк = «Расходы всего» сервера");
    }

    [Fact]
    public void ProfitPay_DisabledItemsAddedBack_NoMoreThanServerSubtracted()
    {
        var f = new ProfitPayFigures { Revenue = 10_000m, Cogs = 6_000m, Gross = 4_000m };
        f.Expenses["salaries"] = 1_000m; // по умолчанию не вычитается
        f.Expenses["other"] = -700m;     // поправка: зарплата учтена по названию
        var res = ProfitPayCalculator.Compute(new ProfitPayShopSettings(), [], f, []);
        res.NetProfit.Should().Be(4_000m, "сервер вычел всего 300 — вернуть можно не больше 300, чистая не выше валовой");
    }

    [Fact]
    public void ProfitReport_NoCogs_IsUnknown_NotGrossEqualToRevenue()
    {
        ProfitReport.Parse(Json("""{"revenue":"10000"}"""), null)!.CogsKnown.Should().BeFalse("нет ни cogs, ни валовой");
        ProfitReport.Parse(Json("""{"revenue":"10000","cogs":"0","gross_profit":"10000"}"""), null)!.CogsKnown.Should().BeFalse("cogs = 0 у проданного");
        ProfitReport.Parse(Json("""{"revenue":"10000","cogs":"6000","gross_profit":"4000"}"""), null)!.CogsKnown.Should().BeTrue();
        ProfitReport.Parse(Json("""{"revenue":"10000","gross_profit":"3000"}"""), null)!.CogsKnown.Should().BeTrue("валовая меньше выручки — себестоимость посчитана");
        ProfitReport.Parse(Json("""{"revenue":"0"}"""), null)!.CogsKnown.Should().BeTrue("продаж нет — считать нечего");
        ProfitReport.Parse(Json("""{"cogs":"6000","gross_profit":"4000"}"""), null)!.CogsKnown.Should().BeFalse("2026-12-23 (аудит владельца №5): нет поля revenue — выручка неизвестна, не 0");
    }

    // ------------------------------------------------------------------ п. 8: партии

    [Fact]
    public void BatchProfit_ZeroCogsForSold_IsUnknownCost()
    {
        var rows = ServerStock.ParseBatchProfitPage(Json("""
            {"results":[
              {"batch_id":"b1","product_id":"p1","sales_qty":"5","revenue":"500","cogs":"0","gross_profit":"500"},
              {"batch_id":"b3","product_id":"p1","sales_qty":"2","revenue":"200","cogs":"120"}]}
            """)).Rows;
        var rep = BatchProfit.FromAnalyticsRows(rows);
        rep.Rows.Single(r => r.BatchId == "b1").Cost.Should().BeNull("продано, а cogs = 0 — не посчитано");
        rep.Rows.Single(r => r.BatchId == "b1").Profit.Should().BeNull();
        rep.Rows.Single(r => r.BatchId == "b3").Cost.Should().Be(120m);
    }

    // ------------------------------------------------------------------ п. 9: туши

    private static MeatCarcassDetail D(string id, decimal? soldRevenue, decimal? soldCost, decimal? profit) =>
        new(new MeatCarcassFigures(id, "ТУША-" + id, "", new DateTime(2026, 12, 5), true, 100m, null, null, soldRevenue, soldCost, null, null, null, null, profit, []), []);

    [Fact]
    public void CarcassReport_NoSalesData_IsNotZero_AndCountedAsMissing()
    {
        var r = MeatCarcassReportBuilder.Build([D("1", 5000m, null, 900m), D("2", null, null, null), D("3", 1000m, 400m, 100m)],
            new DateTime(2026, 12, 1), new DateTime(2026, 12, 23), canSeePurchase: true);
        r.Rows.Single(x => x.Head.Id == "2").SalesUnknown.Should().BeTrue();
        r.Rows.Single(x => x.Head.Id == "1").SalesUnknown.Should().BeFalse();
        r.SalesMissing.Should().Be(1);
        r.Revenue.Should().Be(6000m);
        r.Cost.Should().Be(400m);
        r.CostMissing.Should().Be(1, "у туши 1 прибыль есть, себестоимости нет");
    }

    // ------------------------------------------------------------------ п. 10: «Продажи в убыток»

    [Fact]
    public void LossSales_ShownFirstNote_AndIncompleteMark()
    {
        OwnerReportRules.ShownFirstNote(450, 300).Should().Contain("300").And.Contain("450");
        OwnerReportRules.ShownFirstNote(300, 300).Should().BeNull();
        OwnerReportRules.LocalJournalIncompleteNote.Should().StartWith("НЕПОЛНО");
    }
}
