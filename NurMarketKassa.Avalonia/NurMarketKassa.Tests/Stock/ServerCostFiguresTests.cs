using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-20 (ответ Умара, сервер в бою): себестоимость строки чека — cogs → unit_cost × qty → allocations → cost_price → каталог (≈);
/// null без права на закупку = «неизвестно», а не 0; вкладка tab=products — cogs/gross_profit/cost сервера, а не закупка карточки; поля партий (sales_qty, revenue, cogs, gross_profit).</summary>
public sealed class ServerCostFiguresTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();
    private static SaleAllocation A(string batch, double qty, double? unit) => new(batch, qty, unit, null, "");

    // ───────────── SaleLineCost: cogs / unit_cost ─────────────

    [Fact]
    public void Resolve_Cogs_WinsOverEverything()
    {
        var r = SaleLineCost.Resolve([A("b1", 10, 20)], 10m, 25m, catalogPurchasePrice: 35m, lineCogs: 190m, lineUnitCost: 19.5m);
        r.Cost.Should().Be(190m);
        r.Source.Should().Be(SaleLineCostSource.Cogs);
        r.Approximate.Should().BeFalse();
    }

    [Fact]
    public void Resolve_UnitCost_TimesQty_WhenNoCogs()
    {
        var r = SaleLineCost.Resolve([], 4m, null, 35m, lineCogs: null, lineUnitCost: 12.3456m);
        r.Cost.Should().Be(4m * 12.3456m);
        r.Source.Should().Be(SaleLineCostSource.UnitCost);
        r.Approximate.Should().BeFalse();
    }

    [Fact]
    public void Resolve_NullCogsAndUnitCost_AreUnknown_NotZero_FallToAllocations()
    {
        var r = SaleLineCost.Resolve([A("b1", 10, 20)], 10m, null, 35m, lineCogs: null, lineUnitCost: null);
        r.Cost.Should().Be(200m);
        r.Source.Should().Be(SaleLineCostSource.Allocations);
    }

    [Fact]
    public void Resolve_NullEverything_FallsToCatalog_Approximate()
    {
        var r = SaleLineCost.Resolve([], 2m, null, 35m, lineCogs: null, lineUnitCost: null);
        r.Cost.Should().Be(70m);
        r.Source.Should().Be(SaleLineCostSource.Catalog);
        r.Approximate.Should().BeTrue();
    }

    [Fact]
    public void Resolve_ZeroCogs_WithQty_IsUnknown_GoesDownTheChain_Approximate()
    {
        // 2026-12-21: cogs = 0 при проданном количестве — «не посчитано», не бесплатный товар
        var viaAlloc = SaleLineCost.Resolve([A("b1", 3, 20)], 3m, null, 35m, lineCogs: 0m);
        viaAlloc.Cost.Should().Be(60m);
        viaAlloc.Source.Should().Be(SaleLineCostSource.Allocations);
        viaAlloc.Approximate.Should().BeTrue();

        var viaCatalog = SaleLineCost.Resolve([], 3m, null, 35m, lineCogs: 0m);
        viaCatalog.Cost.Should().Be(105m);
        viaCatalog.Approximate.Should().BeTrue();

        var nothing = SaleLineCost.Resolve([], 3m, null, 0m, lineCogs: 0m);
        nothing.Source.Should().Be(SaleLineCostSource.Unknown);
        nothing.Approximate.Should().BeTrue();
    }

    [Fact]
    public void Resolve_ZeroUnitCost_WithQty_IsUnknown_GoesDownTheChain_Approximate()
    {
        var r = SaleLineCost.Resolve([], 4m, 12m, 35m, lineCogs: null, lineUnitCost: 0m);
        r.Cost.Should().Be(48m, "cost_price строки");
        r.Source.Should().Be(SaleLineCostSource.LineCostPrice);
        r.Approximate.Should().BeTrue();
    }

    [Fact]
    public void Resolve_ZeroCogs_WithZeroQty_StaysZero_NotApproximate()
    {
        var r = SaleLineCost.Resolve([], 0m, null, 35m, lineCogs: 0m);
        r.Cost.Should().Be(0m);
        r.Source.Should().Be(SaleLineCostSource.Cogs);
        r.Approximate.Should().BeFalse();
    }

    [Fact]
    public void Resolve_FromJson_ZeroCogs_IsApproximateViaCatalog()
    {
        var r = SaleLineCost.Resolve(J("""{"quantity":"2","cogs":"0.00","unit_cost":"0.0000"}"""), 2m, 35m);
        r.Cost.Should().Be(70m);
        r.Approximate.Should().BeTrue();
    }

    [Fact]
    public void Resolve_FromJson_ReadsCogsAndUnitCost_AndNullMeansUnknown()
    {
        var withCogs = J("""{"quantity":"5","cogs":"100.00","unit_cost":"20.0000","cost_price":"99"}""");
        SaleLineCost.Resolve(withCogs, 5m, 35m).Source.Should().Be(SaleLineCostSource.Cogs);
        SaleLineCost.Resolve(withCogs, 5m, 35m).Cost.Should().Be(100m);

        var onlyUnit = J("""{"quantity":"5","cogs":null,"unit_cost":"20.0000"}""");
        var r = SaleLineCost.Resolve(onlyUnit, 5m, 35m);
        r.Source.Should().Be(SaleLineCostSource.UnitCost);
        r.Cost.Should().Be(100m);

        var hidden = J("""{"quantity":"5","cogs":null,"unit_cost":null}""");
        var h = SaleLineCost.Resolve(hidden, 5m, 35m);
        h.Source.Should().Be(SaleLineCostSource.Catalog, "null — неизвестно, а не 0: берём каталог");
        h.Approximate.Should().BeTrue();
    }

    // ───────────── ABC: прибыль товара ─────────────

    private static JsonElement Tables(string json) => J(json);

    [Fact]
    public void AbcProducts_ParseCogsReturnsAndGrossProfit()
    {
        var tables = Tables("""
        {"top_products_by_revenue":[
          {"product_id":"p1","name":"Сахар","qty_sold":10,"revenue":400,"purchase_price":35,"cogs":200,"returned_qty":1,"returned_sum":40},
          {"product_id":"p2","name":"Мука","qty_sold":5,"revenue":300,"purchase_price":50}],
         "top_products_by_profit":[{"product_id":"p2","name":"Мука","cogs":180,"gross_profit":120,"margin_percent":40,"abc":"A"}]}
        """);
        var rows = AnalyticsReportData.ServerFigures.ParseProducts(tables);
        rows.Should().HaveCount(2);
        rows[0].Cogs.Should().Be(200);
        rows[0].ReturnedQty.Should().Be(1);
        rows[0].ReturnedSum.Should().Be(40);
        rows[0].GrossProfit.Should().BeNull();
        rows[1].Cogs.Should().Be(180, "cogs взят из таблицы по прибыли");
        rows[1].GrossProfit.Should().Be(120);
    }

    [Fact]
    public void AbcProducts_NullCogs_StaysNull()
    {
        var rows = AnalyticsReportData.ServerFigures.ParseProducts(Tables("""{"top_products_by_revenue":[{"name":"Х","qty_sold":2,"revenue":100,"purchase_price":0,"cogs":null}]}"""));
        rows.Should().ContainSingle().Which.Cogs.Should().BeNull();
    }

    [Fact]
    public void AbcProducts_OldTableName_StillWorks()
    {
        var rows = AnalyticsReportData.ServerFigures.ParseProducts(Tables("""{"top_by_revenue":[{"name":"Х","qty_sold":2,"revenue":100,"purchase_price":10}]}"""));
        rows.Should().ContainSingle();
    }

    [Fact]
    public void AbcProfitSlice_UsesServerCogs_NotCurrentCardPrice_AndIsNotApprox()
    {
        // карточка сейчас стоит 35, а продано по себестоимости 20: прибыль 400 − 200 = 200, а не 400 − 10×35 = 50
        var server = new AnalyticsReportData.ServerFigures
        {
            Products = [new("p1", "Сахар", 10, 400, 35, Cogs: 200)],
        };
        var slices = AnalyticsReportData.BuildServerAbcSlices(server);
        var profit = slices.Single(s => s.Key == AnalyticsReportData.KeyProfit);
        profit.Rows.Single().Sum.Should().Be(200);
        profit.Title.Should().NotContain("≈");
    }

    [Fact]
    public void AbcProfitSlice_GrossProfitWins_ThenCogs_ThenApproxFallback()
    {
        var server = new AnalyticsReportData.ServerFigures
        {
            Products =
            [
                new("p1", "А", 1, 1000, 0, Cogs: 700, GrossProfit: 250),
                new("p2", "Б", 1, 1000, 0, Cogs: 600),
                new("p3", "В", 1, 1000, 500),
            ],
        };
        var profit = AnalyticsReportData.BuildServerAbcSlices(server).Single(s => s.Key == AnalyticsReportData.KeyProfit);
        var byName = profit.Rows.ToDictionary(r => r.Name, r => r.Sum);
        byName["А"].Should().Be(250);
        byName["Б"].Should().Be(400);
        byName["В"].Should().Be(500);
        profit.Title.Should().Contain("≈", "у товара В нет cogs сервера — оценка по текущей закупке");
    }

    [Fact]
    public void AbcProfitSlice_NoCostAnywhere_ProductNotInSlice()
    {
        var server = new AnalyticsReportData.ServerFigures { Products = [new("p1", "А", 1, 1000, 0)] };
        var profit = AnalyticsReportData.BuildServerAbcSlices(server).Single(s => s.Key == AnalyticsReportData.KeyProfit);
        profit.Rows.Should().BeEmpty("нет закупки — нет прибыли, а не 100 %");
    }

    // ───────────── Категории ─────────────

    [Fact]
    public void Category_ParsesCogs_AndCategoryCost()
    {
        var json = J("""
        {"tables":{
          "top_products_by_revenue":[
            {"product_id":"p1","name":"Сахар","category":"Бакалея","qty_sold":10,"revenue":400,"purchase_price":35,"cogs":200},
            {"product_id":"p2","name":"Мука","category":"Бакалея","qty_sold":5,"revenue":300,"purchase_price":50,"cogs":null}],
          "categories":[{"category_id":"c1","category":"Бакалея","revenue":700,"qty_sold":15,"transactions":4}],
          "categories_performance":[{"category_id":"c1","category":"Бакалея","cost":450,"gross_profit":250,"margin_percent":35.7,"cost_basis":"sale_lines"}]}}
        """);
        var rep = CategoryAnalyticsData.ParseProducts(json)!;
        rep.Rows[0].Cogs.Should().Be(200);
        rep.Rows[1].Cogs.Should().BeNull();
        rep.Categories.Single().Cost.Should().Be(450);

        var t = CategoryAnalyticsData.Sum(rep, (_, _) => true, _ => true);
        t.Cost.Should().Be(450, "себестоимость категории — cost сервера, а не закупка карточки");
        t.CostApprox.Should().BeFalse();
        t.Gross.Should().Be(250);
    }

    [Fact]
    public void Category_NoServerCost_FallsBackToProducts_Approx()
    {
        var json = J("""
        {"tables":{
          "top_products_by_revenue":[
            {"product_id":"p1","name":"Сахар","category":"Бакалея","qty_sold":10,"revenue":400,"purchase_price":35,"cogs":200},
            {"product_id":"p2","name":"Мука","category":"Бакалея","qty_sold":5,"revenue":300,"purchase_price":50}],
          "categories":[{"category_id":"c1","category":"Бакалея","revenue":700,"qty_sold":15,"transactions":4}]}}
        """);
        var rep = CategoryAnalyticsData.ParseProducts(json)!;
        var t = CategoryAnalyticsData.Sum(rep, (_, _) => true, _ => true);
        t.Cost.Should().Be(200 + 5 * 50, "cogs где есть, закупка карточки где нет");
        t.CostApprox.Should().BeTrue("часть цифр по текущей закупке");
    }

    [Fact]
    public void Category_AllRowsWithCogs_NotApprox_AndTruncatedWhenRowsShort()
    {
        var full = CategoryAnalyticsData.ParseProducts(J("""
        {"tables":{"top_products_by_revenue":[{"name":"А","category":"К","qty_sold":1,"revenue":700,"purchase_price":0,"cogs":500}],
                   "categories":[{"category_id":"c1","category":"К","revenue":700,"qty_sold":1,"transactions":1}]}}
        """))!;
        full.Truncated.Should().BeFalse();
        CategoryAnalyticsData.Sum(full, (_, _) => true, _ => true).CostApprox.Should().BeFalse();

        var cut = CategoryAnalyticsData.ParseProducts(J("""
        {"tables":{"top_products_by_revenue":[{"name":"А","category":"К","qty_sold":1,"revenue":300,"purchase_price":0,"cogs":200}],
                   "categories":[{"category_id":"c1","category":"К","revenue":700,"qty_sold":1,"transactions":1}]}}
        """))!;
        cut.Truncated.Should().BeTrue("товаров меньше, чем выручка категорий — список неполный");
    }

    [Fact]
    public void Category_ProductRow_CostPriority()
    {
        new CategoryAnalyticsData.ProductRow("p", "А", "К", 10, 400, 35, 0, Cogs: 200).Cost.Should().Be(200);
        new CategoryAnalyticsData.ProductRow("p", "А", "К", 10, 400, 35, 0).Cost.Should().Be(350);
        new CategoryAnalyticsData.ProductRow("p", "А", "К", 10, 400, 0, 0).HasCost.Should().BeFalse();
        // 2026-12-22: единое правило cogs=0 — при продаже (qty>0) себестоимость неизвестна, а не «ноль».
        new CategoryAnalyticsData.ProductRow("p", "А", "К", 10, 400, 0, 0, Cogs: 0).HasCost.Should().BeFalse();
        new CategoryAnalyticsData.ProductRow("p", "А", "К", 0, 0, 0, 0, Cogs: 0).HasCost.Should().BeTrue();
    }

    // ───────────── Отчёт «Мясо» ─────────────

    private static readonly DateTime From = new(2026, 12, 14);
    private static readonly DateTime To = new(2026, 12, 20);
    private static readonly MeatProductInfo Beef = new("p1", "Говядина", "Мясо", true, 12.5m, 400m);

    [Fact]
    public void Meat_Profit_UsesServerCogs_NotCurrentPurchase()
    {
        // карточка сейчас 400 сом/кг, а продано по себестоимости 300: прибыль 5×500 − 1500 = 1000, а не 2500 − 2000 = 500
        var input = new MeatReportInput([Beef], [new MeatSaleLine("p1", "Говядина", 5m, 2500m, 400m, Cogs: 1500m)], null, ["Мясо"], null, true);
        var row = MeatReportBuilder.Build(input, From, To).Best.Single();
        row.Profit.Should().Be(1000m);
        row.ProfitApprox.Should().BeFalse();
    }

    [Fact]
    public void Meat_Profit_NoCogs_FallsToCardPrice_Approx()
    {
        var input = new MeatReportInput([Beef], [new MeatSaleLine("p1", "Говядина", 5m, 2500m, 400m)], null, ["Мясо"], null, true);
        var row = MeatReportBuilder.Build(input, From, To).Best.Single();
        row.Profit.Should().Be(500m);
        row.ProfitApprox.Should().BeTrue();
    }

    [Fact]
    public void Meat_NoRight_HidesProfit()
    {
        var input = new MeatReportInput([Beef], [new MeatSaleLine("p1", "Говядина", 5m, 2500m, 400m, Cogs: 1500m)], null, ["Мясо"], null, false);
        MeatReportBuilder.Build(input, From, To).Best.Single().Profit.Should().BeNull();
    }

    // ───────────── Партии: поля сервера ─────────────

    [Fact]
    public void ParseBatches_ReadsPeriodFigures_AndTolerantlyIgnoresMissing()
    {
        var d = J("""
        {"batches":[
          {"id":"b1","qty_in":"10","qty_left":"4","unit_cost":"20","lot_no":"A","sales_qty":"6","writeoff_qty":"0","revenue":"240.00","cogs":"120.00","gross_profit":"120.00"},
          {"id":"b2","qty_in":"10","qty_left":"10","unit_cost":"35","lot_no":"B"}]}
        """);
        var list = ServerStock.ParseBatches(d);
        var b1 = list.Single(b => b.Id == "b1");
        b1.SalesQty.Should().Be(6);
        b1.Revenue.Should().Be(240);
        b1.Cogs.Should().Be(120);
        b1.GrossProfit.Should().Be(120);
        list.Single(b => b.Id == "b2").Revenue.Should().BeNull();
        BatchProfit.HasServerFigures(list).Should().BeTrue();
        BatchProfit.HasServerFigures(list.Where(b => b.Id == "b2")).Should().BeFalse("без новых полей строим из чеков");
    }

    [Fact]
    public void FromServerBatches_PerBatchProfit_NoMixing()
    {
        var list = ServerStock.ParseBatches(J("""
        {"batches":[
          {"id":"b1","qty_in":"10","qty_left":"0","unit_cost":"20","lot_no":"A","sales_qty":"10","revenue":"400","cogs":"200"},
          {"id":"b2","qty_in":"10","qty_left":"6","unit_cost":"35","lot_no":"B","sales_qty":"4","revenue":"160","gross_profit":"20"},
          {"id":"b3","qty_in":"5","qty_left":"5","unit_cost":"40","lot_no":"C"}]}
        """));
        var rep = BatchProfit.FromServerBatches(list);
        rep.FromServer.Should().BeTrue();
        rep.Rows.Should().HaveCount(2, "партия без продаж в период не попадает");
        var r1 = rep.Rows.Single(r => r.BatchId == "b1");
        r1.Cost.Should().Be(200m);
        r1.Profit.Should().Be(200m);
        r1.MarginPercent.Should().Be(50m);
        var r2 = rep.Rows.Single(r => r.BatchId == "b2");
        r2.Cost.Should().Be(140m, "выручка 160 − прибыль 20");
        r2.Profit.Should().Be(20m);
        rep.Truncated.Should().BeFalse("лимита 400 чеков при данных сервера нет");
    }

    [Fact]
    public void FromServerBatches_NoRightToCost_ProfitUnknown()
    {
        var list = ServerStock.ParseBatches(J("""{"batches":[{"id":"b1","qty_in":"10","qty_left":"5","lot_no":"A","sales_qty":"5","revenue":"200","cogs":null,"gross_profit":null}]}"""));
        var r = BatchProfit.FromServerBatches(list).Rows.Single();
        r.Cost.Should().BeNull();
        r.Profit.Should().BeNull();
        r.Revenue.Should().Be(200m);
    }

    // ───────────── analytics/batches/ (ответ Умара 21.12, признак batch_profit) ─────────────

    private const string UmarExample = """
    {"count":3,"page":1,"page_size":100,
     "totals":{"sales_qty":12,"revenue":480.00,"cogs":270.00,"gross_profit":210.00},
     "results":[
      {"batch_id":"b1","product_id":"p1","product_name":"Сахар","category":"Бакалея","supplier_id":null,"received_at":"2026-12-01T09:00:00Z","unit_cost":"20.0000","qty_in":"10","qty_left":"0","sales_qty":"10","revenue":"400.00","cogs":"200.00","gross_profit":"200.00","margin_percent":"50.0"},
      {"batch_id":"b2","product_id":"p1","product_name":"Сахар","category":"Бакалея","supplier_id":"s1","received_at":"2026-12-05T09:00:00Z","unit_cost":"35.0000","qty_in":"10","qty_left":"8","sales_qty":"2","revenue":"80.00","cogs":"70.00","gross_profit":"10.00","margin_percent":"12.5"},
      {"batch_id":null,"product_id":"p1","product_name":"Сахар","category":"Бакалея","supplier_id":null,"received_at":null,"unit_cost":null,"qty_in":"0","qty_left":"0","sales_qty":"1","revenue":"40.00","cogs":"30.00","gross_profit":"10.00","margin_percent":"25.0"}]}
    """;

    [Fact]
    public void AnalyticsPage_ParsesRowsAndTotals_NullBatchIsUnassigned()
    {
        var page = ServerStock.ParseBatchProfitPage(J(UmarExample));
        page.Rows.Should().HaveCount(3);
        page.Count.Should().Be(3);
        page.PageSize.Should().Be(100);
        page.TotalCogs.Should().Be(270);
        page.TotalProfit.Should().Be(210);
        page.Rows[0].BatchId.Should().Be("b1");
        page.Rows[0].SupplierId.Should().BeNull();
        page.Rows[1].SupplierId.Should().Be("s1");
        page.Rows[2].BatchId.Should().BeNull("batch_id = null — продано без партии");
    }

    [Fact]
    public void AnalyticsReport_UmarExample_BatchesNotMixed_TotalMatchesPnl()
    {
        var rep = BatchProfit.FromAnalyticsRows(ServerStock.ParseBatchProfitPage(J(UmarExample)).Rows.Where(r => r.BatchId is not null));
        rep.FromServer.Should().BeTrue();
        rep.Rows.Should().HaveCount(2);
        var b1 = rep.Rows.Single(r => r.BatchId == "b1");
        b1.QtySold.Should().Be(10m);
        b1.Cost.Should().Be(200m);
        b1.Profit.Should().Be(200m);
        var b2 = rep.Rows.Single(r => r.BatchId == "b2");
        b2.QtySold.Should().Be(2m);
        b2.Cost.Should().Be(70m);
        (b1.Cost + b2.Cost).Should().Be(270m, "как в pnl");
        rep.IsComplete.Should().BeTrue();
        rep.HasCostedBatches.Should().BeTrue();
    }

    [Fact]
    public void AnalyticsReport_NullBatchId_BecomesWithoutBatchRow_LastAndKnownCost()
    {
        var rep = BatchProfit.FromAnalyticsRows(ServerStock.ParseBatchProfitPage(J(UmarExample)).Rows);
        rep.Rows.Should().HaveCount(3);
        var last = rep.Rows[^1];
        last.Unassigned.Should().BeTrue();
        last.QtySold.Should().Be(1m);
        last.Cost.Should().Be(30m, "закупка из чека — сервер её уже посчитал");
        rep.HasUnassigned.Should().BeTrue();
        rep.IsComplete.Should().BeTrue("у отчёта сервера строка «Без партии» с известной ценой — не дыра");
    }

    [Fact]
    public void AnalyticsReport_NullCogs_HidesCostProfitMargin_ButKeepsRevenue()
    {
        var page = ServerStock.ParseBatchProfitPage(J("""
        {"results":[{"batch_id":"b1","product_id":"p1","product_name":"Сахар","qty_in":"10","qty_left":"0","sales_qty":"4","revenue":"160.00","cogs":null,"gross_profit":null,"margin_percent":null}]}
        """));
        var rep = BatchProfit.FromAnalyticsRows(page.Rows);
        var r = rep.Rows.Single();
        r.Cost.Should().BeNull();
        r.Profit.Should().BeNull();
        BatchProfitText.Cost(r, showCost: true).Should().Be("—");
        BatchProfitText.Profit(r, showCost: true).Should().Be("—");
        BatchProfitText.Margin(r, showCost: true).Should().Be("—");
        BatchProfitText.Revenue(r).Should().NotBe("—");
        rep.HasCostedBatches.Should().BeFalse();
        rep.IsComplete.Should().BeFalse("себестоимость неизвестна");
    }

    [Fact]
    public void AnalyticsReport_NoRightToProfit_ShowCostFalse_AllDashes()
    {
        var r = BatchProfit.FromAnalyticsRows(ServerStock.ParseBatchProfitPage(J(UmarExample)).Rows).Rows[0];
        BatchProfitText.UnitCost(r, showCost: false).Should().Be("—");
        BatchProfitText.Cost(r, showCost: false).Should().Be("—");
        BatchProfitText.Profit(r, showCost: false).Should().Be("—");
        BatchProfitText.Margin(r, showCost: false).Should().Be("—");
    }

    [Fact]
    public void AnalyticsReport_SameBatchInTwoRows_IsSummed()
    {
        var rows = new[]
        {
            new BatchProfitServerRow("b1", "p1", "А", "К", null, null, 20, 10, 0, 3, 120, 60, 60, 50),
            new BatchProfitServerRow("b1", "p1", "А", "К", null, null, 20, 10, 0, 2, 80, 40, 40, 50),
        };
        var r = BatchProfit.FromAnalyticsRows(rows).Rows.Single();
        r.QtySold.Should().Be(5m);
        r.Revenue.Should().Be(200m);
        r.Cost.Should().Be(100m);
    }

    [Fact]
    public void AnalyticsReport_Notes_BundlesAndDebtAreHintNotStandingNotes_AndNoReceiptLimitText()
    {
        // 2026-12-21: «комплекты не входят» и «долг учтён» — не постоянные подписи, а подсказка ⓘ (видимыми они становятся только при расхождении с плиткой)
        var rep = BatchProfit.FromAnalyticsRows(ServerStock.ParseBatchProfitPage(J(UmarExample)).Rows);
        BatchProfitText.Notes(rep).Should().BeEmpty();
        BatchProfitText.Hint(rep).Should().Contain(BatchProfitText.BundlesText());
        BatchProfitText.Notes(rep, 9999m).Should().Contain(n => n.Contains("омплект"));
        BatchProfitText.Notes(rep, 9999m).Should().NotContain(n => n.Contains("чеков периода"));
    }

    [Fact]
    public void AnalyticsReport_ServerTruncated_IsNotComplete()
    {
        var rep = BatchProfit.FromAnalyticsRows(ServerStock.ParseBatchProfitPage(J(UmarExample)).Rows, truncated: true);
        rep.IsComplete.Should().BeFalse();
    }

    [Fact]
    public void BatchesDisabled_FalseAndEmptyList_ParsesAsNoBatches()
    {
        ServerStock.ParseBatches(J("""{"batches":false,"results":[]}""")).Should().BeEmpty();
        ServerStock.ParseBatches(J("""{"batches":false}""")).Should().BeEmpty();
    }

    [Fact]
    public void AllTimeBatchFields_RevenueNull_MeansUnknown_NotZero()
    {
        var list = ServerStock.ParseBatches(J("""{"batches":[{"id":"b1","qty_in":"10","qty_left":"6","unit_cost":"20","sales_qty":"4","writeoff_qty":"0","moved_qty":"0","returned_to_supplier_qty":"0","other_qty":"0","revenue":null,"cogs":null,"gross_profit":null}]}"""));
        var r = BatchProfit.FromServerBatches(list).Rows.Single();
        r.RevenueUnknown.Should().BeTrue();
        BatchProfitText.Revenue(r).Should().Be("—");
        r.Profit.Should().BeNull();
    }

    // ───────────── третья проверка денег (21.12) ─────────────

    [Theory]
    [InlineData(403, true, true)]
    [InlineData(404, false, true)]
    [InlineData(500, false, true)]
    [InlineData(503, false, true)]
    [InlineData(400, false, false)]
    [InlineData(401, false, false)]
    public void BatchProfit_ErrorPolicy_ForbiddenIsDenied_ServerFaultsFallBack(int status, bool denied, bool fallback)
    {
        StockServerApi.BatchProfitFallbackAllowed(new ApiException("x", status), out var d).Should().Be(fallback);
        d.Should().Be(denied);
    }

    [Fact]
    public void BatchProfit_ErrorPolicy_NetworkFailureFallsBack()
    {
        StockServerApi.BatchProfitFallbackAllowed(new ApiException("нет связи"), out var d1).Should().BeTrue();
        d1.Should().BeFalse();
        StockServerApi.BatchProfitFallbackAllowed(new TimeoutException(), out var d2).Should().BeTrue();
        d2.Should().BeFalse();
    }

    [Fact]
    public void AccessDeniedReport_IsEmpty_NotComplete_AndSaysNoRight()
    {
        var rep = new BatchProfitReport { FromServer = true, AccessDenied = true };
        rep.Rows.Should().BeEmpty();
        rep.IsComplete.Should().BeFalse();
        BatchProfitText.Notes(rep).Should().Contain(BatchProfitText.NoRightText());
        BatchProfitText.NoRightText().Should().NotBeNullOrWhiteSpace();
    }

    private const string WithReturnRow = """
    {"count":3,"page_size":500,
     "totals":{"sales_qty":8,"revenue":320.00,"cogs":160.00,"gross_profit":160.00},
     "results":[
      {"batch_id":"b1","product_id":"p1","product_name":"Сахар","qty_in":"10","qty_left":"0","unit_cost":"20","sales_qty":"10","revenue":"400.00","cogs":"200.00","gross_profit":"200.00"},
      {"batch_id":"b0","product_id":"p1","product_name":"Сахар","qty_in":"5","qty_left":"5","unit_cost":"20","sales_qty":"-2","revenue":"-80.00","cogs":"-40.00","gross_profit":"-40.00"},
      {"batch_id":"b9","product_id":"p1","product_name":"Сахар","qty_in":"5","qty_left":"5","unit_cost":"20","sales_qty":"0","revenue":"0","cogs":"0","gross_profit":"0"}]}
    """;

    [Fact]
    public void AnalyticsReport_NegativeRow_IsKept_AllZeroRowSkipped_TotalsEqualServerTotals()
    {
        var page = ServerStock.ParseBatchProfitPage(J(WithReturnRow));
        var totals = new BatchProfitServerTotals((decimal?)page.TotalSalesQty, (decimal?)page.TotalRevenue, (decimal?)page.TotalCogs, (decimal?)page.TotalProfit);
        var rep = BatchProfit.FromAnalyticsRows(page.Rows, false, totals);
        rep.Rows.Should().HaveCount(2, "строка из одних нулей пропущена, отрицательная остаётся");
        var neg = rep.Rows.Single(r => r.BatchId == "b0");
        neg.QtySold.Should().Be(-2m);
        neg.Revenue.Should().Be(-80m);
        neg.Profit.Should().Be(-40m);
        BatchProfitText.Sold(neg).Should().NotBe("—").And.MatchRegex("^[-\u2212\u2013]");
        BatchProfitText.Revenue(neg).Should().NotBe("—");
        BatchProfitText.Profit(neg, true).Should().NotBe("—");
        rep.TotalRevenue.Should().Be(320m);
        rep.TotalProfit.Should().Be(160m);
        rep.TotalQty.Should().Be(8m);
        rep.Rows.Sum(r => r.Revenue).Should().Be(rep.TotalRevenue, "сумма строк с минусом совпадает с totals сервера");
    }

    [Fact]
    public void AnalyticsReport_WithoutTotals_SumsRowsIncludingNegative()
    {
        var rep = BatchProfit.FromAnalyticsRows(ServerStock.ParseBatchProfitPage(J(WithReturnRow)).Rows);
        rep.TotalRevenue.Should().Be(320m);
        rep.TotalProfit.Should().Be(160m);
    }

    [Fact]
    public void FromServerBatches_NegativeRow_IsKept()
    {
        var list = ServerStock.ParseBatches(J("""
        {"batches":[
          {"id":"b1","qty_in":"10","qty_left":"0","sales_qty":"10","revenue":"400","cogs":"200"},
          {"id":"b2","qty_in":"5","qty_left":"5","sales_qty":"-2","revenue":"-80","cogs":"-40"},
          {"id":"b3","qty_in":"5","qty_left":"5","sales_qty":"0","revenue":"0","cogs":"0","gross_profit":"0"}]}
        """));
        var rep = BatchProfit.FromServerBatches(list);
        rep.Rows.Should().HaveCount(2);
        rep.TotalRevenue.Should().Be(320m);
    }

    [Fact]
    public void FromServerBatches_GrossProfitWithoutRevenue_CostStaysUnknown()
    {
        // выручка null (нет права), прибыль есть — нельзя считать «0 − прибыль»
        var list = ServerStock.ParseBatches(J("""{"batches":[{"id":"b1","qty_in":"10","qty_left":"6","sales_qty":"4","revenue":null,"cogs":null,"gross_profit":"50"}]}"""));
        var r = BatchProfit.FromServerBatches(list).Rows.Single();
        r.Cost.Should().BeNull();
        r.Profit.Should().BeNull();
    }

    [Fact]
    public void Report_RevenueUnknown_IsFlagged_AndNotComplete()
    {
        var list = ServerStock.ParseBatches(J("""{"batches":[{"id":"b1","qty_in":"10","qty_left":"6","sales_qty":"4","revenue":null,"cogs":"80"}]}"""));
        var rep = BatchProfit.FromServerBatches(list);
        rep.RevenueUnknown.Should().BeTrue();
        rep.IsComplete.Should().BeFalse();
        BatchProfit.FromAnalyticsRows(ServerStock.ParseBatchProfitPage(J(UmarExample)).Rows).RevenueUnknown.Should().BeFalse();
    }

    [Fact]
    public void ServerTruncated_HasOwnNote_NotReceiptCount()
    {
        var rep = BatchProfit.FromAnalyticsRows(ServerStock.ParseBatchProfitPage(J(UmarExample)).Rows, truncated: true);
        var notes = BatchProfitText.Notes(rep);
        notes.Should().NotContain(n => n.Contains("последние 0"));
        notes.Should().Contain(n => n.Contains("Отчёт сервера"));
    }

    private static JsonElement Page(int count, int pageSize, params (string Id, string Revenue)[] rows)
    {
        var items = string.Join(",", rows.Select(r =>
        {
            var id = r.Id.Length == 0 ? "null" : "\"" + r.Id + "\"";
            return "{\"batch_id\":" + id + ",\"product_id\":\"p1\",\"qty_in\":\"1\",\"qty_left\":\"0\",\"sales_qty\":\"1\",\"revenue\":\"" + r.Revenue + "\",\"cogs\":\"1\"}";
        }));
        return J("{\"count\":" + count + ",\"page_size\":" + pageSize + ",\"totals\":{\"revenue\":999,\"cogs\":1,\"gross_profit\":998,\"sales_qty\":3},\"results\":[" + items + "]}");
    }

    [Fact]
    public async Task Pagination_UsesCount_NotShortPage_AndLastDuplicateWins()
    {
        var calls = new List<int>();
        var fetch = await StockServerApi.CollectBatchProfitPagesAsync(page =>
        {
            calls.Add(page);
            return Task.FromResult(page switch
            {
                1 => Page(3, 500, ("b1", "10"), ("b2", "20")),   // короткая страница, но count = 3 — конец ещё не наступил
                2 => Page(3, 500, ("b2", "25"), ("b3", "30")),   // b2 повторился между страницами — берём последнюю строку
                _ => Page(3, 500),
            });
        });
        calls.Should().Equal(1, 2);
        fetch.Rows.Should().HaveCount(3);
        fetch.Rows.Single(r => r.BatchId == "b2").Revenue.Should().Be(25, "последняя строка, а не сумма 20 + 25");
        fetch.Truncated.Should().BeFalse();
        fetch.Totals!.Revenue.Should().Be(999m, "итоги — с первой страницы, по всем строкам");
    }

    [Fact]
    public async Task Pagination_WithoutCount_StopsOnShortPage()
    {
        var calls = 0;
        var fetch = await StockServerApi.CollectBatchProfitPagesAsync(_ =>
        {
            calls++;
            return Task.FromResult(J("""{"page_size":2,"results":[{"batch_id":"b1","product_id":"p1","sales_qty":"1","revenue":"5","cogs":"1"}]}"""));
        });
        calls.Should().Be(1);
        fetch.Rows.Should().HaveCount(1);
    }

    [Fact]
    public async Task Pagination_TooManyPages_IsMarkedTruncated()
    {
        var fetch = await StockServerApi.CollectBatchProfitPagesAsync(page =>
            Task.FromResult(Page(1_000_000, 1, ($"b{page}", "1"))));
        fetch.Truncated.Should().BeTrue();
        fetch.Rows.Should().HaveCount(StockServerApi.BatchProfitMaxPages);
    }

    [Fact]
    public async Task Pagination_NullBatchId_IsKeyedByProduct_AndKept()
    {
        var fetch = await StockServerApi.CollectBatchProfitPagesAsync(_ => Task.FromResult(Page(2, 500, ("b1", "10"), ("", "7"))));
        fetch.Rows.Should().HaveCount(2);
        fetch.Rows.Single(r => r.BatchId is null).Revenue.Should().Be(7);
    }
}
