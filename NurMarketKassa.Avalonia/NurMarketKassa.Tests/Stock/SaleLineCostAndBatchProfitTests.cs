using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-20 (баг владельца): партия 1 пришла по 20 сом, партия 2 — по 35. Себестоимость старой продажи остаётся 20 (из allocations чека),
/// а не пересчитывается по текущей закупке 35; прибыль считается по каждой партии отдельно.</summary>
public sealed class SaleLineCostAndBatchProfitTests
{
    private static SaleAllocation A(string batch, double qty, double? unit) => new(batch, qty, unit, null, "");
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    // ───────────── SaleLineCost ─────────────

    [Fact]
    public void Resolve_OwnerExample_OldBatchStaysAt20_AfterNewBatchAt35()
    {
        // продали 10 шт из партии 1 (20 сом); потом пришла партия 2 по 35 — закупка товара в каталоге стала 35
        var r = SaleLineCost.Resolve([A("b1", 10, 20)], 10m, 20m, catalogPurchasePrice: 35m);
        r.Cost.Should().Be(200m, "10 × 20, а не 10 × 35");
        r.Source.Should().Be(SaleLineCostSource.Allocations);
        r.Approximate.Should().BeFalse();
    }

    [Fact]
    public void Resolve_SumsSeveralBatches()
    {
        var r = SaleLineCost.Resolve([A("b1", 5, 20), A("b2", 5, 35)], 10m, null, 99m);
        r.Cost.Should().Be(5 * 20m + 5 * 35m);
        r.Source.Should().Be(SaleLineCostSource.Allocations);
    }

    [Fact]
    public void Resolve_NoAllocations_UsesLineCostPriceBeforeCatalog()
    {
        var r = SaleLineCost.Resolve([], 4m, 20m, 35m);
        r.Cost.Should().Be(80m);
        r.Source.Should().Be(SaleLineCostSource.LineCostPrice);
        r.Approximate.Should().BeFalse();
    }

    [Fact]
    public void Resolve_OnlyCatalog_IsApproximate()
    {
        var r = SaleLineCost.Resolve(null, 3m, null, 35m);
        r.Cost.Should().Be(105m);
        r.Source.Should().Be(SaleLineCostSource.Catalog);
        r.Approximate.Should().BeTrue("запасной вариант — текущая закупка: подписывается «≈»");
    }

    [Fact]
    public void Resolve_NothingKnown_IsZeroUnknown()
    {
        var r = SaleLineCost.Resolve(null, 3m, null, 0m);
        r.Cost.Should().Be(0m);
        r.Source.Should().Be(SaleLineCostSource.Unknown);
    }

    [Fact]
    public void Resolve_PartlyAllocated_RestAtFallback()
    {
        var r = SaleLineCost.Resolve([A("b1", 6, 20)], 10m, null, 35m);
        r.Cost.Should().Be(6 * 20m + 4 * 35m);
        r.Source.Should().Be(SaleLineCostSource.Allocations);
        r.Approximate.Should().BeTrue("4 шт не из партий — по текущей закупке");
    }

    [Fact]
    public void Resolve_AllocationWithoutUnitCost_FallsToLineCostPrice()
    {
        var r = SaleLineCost.Resolve([A("b1", 10, null)], 10m, 22m, 35m);
        r.Cost.Should().Be(220m);
        r.Source.Should().Be(SaleLineCostSource.LineCostPrice);
    }

    [Fact]
    public void Resolve_ZeroUnitCost_IsUnknown_NotSilentZero()
    {
        // unit_cost 0 от сервера — «не посчитано»: добираем из каталога и честно ставим «≈»
        var r = SaleLineCost.Resolve([A("b1", 2, 0)], 2m, null, 35m);
        r.Cost.Should().Be(70m);
        r.Source.Should().Be(SaleLineCostSource.Catalog);
        r.Approximate.Should().BeTrue();

        var viaCostPrice = SaleLineCost.Resolve([A("b1", 2, 0)], 2m, 22m, 35m);
        viaCostPrice.Cost.Should().Be(44m);
        viaCostPrice.Source.Should().Be(SaleLineCostSource.LineCostPrice);
        viaCostPrice.Approximate.Should().BeTrue("allocations были, но без стоимости");
    }

    [Fact]
    public void Resolve_PartlyAllocated_NoCostPriceNoCatalog_IsApproximate()
    {
        var r = SaleLineCost.Resolve([A("b1", 6, 20)], 10m, null, 0m);
        r.Cost.Should().Be(120m, "4 шт без стоимости считаются по 0 — но не молча");
        r.Source.Should().Be(SaleLineCostSource.Allocations);
        r.Approximate.Should().BeTrue();
        SaleLineCost.Resolve(null, 3m, null, 0m).Approximate.Should().BeTrue("ничего не известно — тоже «≈»");
    }

    [Fact]
    public void Resolve_FromJsonLine_ReadsAllocationsAndCostPrice()
    {
        var withAlloc = J("""{"quantity":"10","allocations":[{"batch_id":"b1","qty":"10","unit_cost":"20.00"}],"cost_price":"20.00"}""");
        SaleLineCost.Resolve(withAlloc, 10m, 35m).Cost.Should().Be(200m);

        var onlyCostPrice = J("""{"quantity":2,"cost_price":"21.50"}""");
        var r = SaleLineCost.Resolve(onlyCostPrice, 2m, 35m);
        r.Cost.Should().Be(43m);
        r.Source.Should().Be(SaleLineCostSource.LineCostPrice);

        SaleLineCost.Resolve(J("""{"quantity":2}"""), 2m, 35m).Source.Should().Be(SaleLineCostSource.Catalog);
    }

    // ───────────── 2026-12-22 (приёмка Fable В-2): штуки из пачки ─────────────

    private static readonly NurMarketKassa.Models.Pos.ProductPackageOption PackOf4 =
        new() { Id = "pk4", Name = "штука", QuantityInPackage = 4, Unit = "шт", PieceUnitPrice = 120 };

    [Fact]
    public void PieceOfPack_CatalogFallback_IsPackCostDividedByPieces()
    {
        // 1 шт из пачки по 4, закупка пачки 400, цена штуки 120: себестоимость 100 (прибыль +20), а не 400 (−280)
        var r = SaleLineCost.Resolve(J("""{"quantity":1,"unit_price":"120","sale_package":"pk4","cogs":null,"unit_cost":null}"""), 1m, 400m, PackOf4);
        r.Cost.Should().Be(100m);
        r.Source.Should().Be(SaleLineCostSource.Catalog);
        r.Approximate.Should().BeTrue();
    }

    [Fact]
    public void PieceOfPack_LineCostPrice_IsPerPiece_NotDivided()
    {
        // 2026-12-22 (ответ бэкенда #0012a, сверено с кодом сервера): cost_price строки — за ШТУКУ, на штук в пачке не делится (раньше считался ценой пачки — Н-19)
        var r = SaleLineCost.Resolve(J("""{"quantity":3,"sale_package":{"id":"pk4"},"cost_price":"100.00"}"""), 3m, 999m, PackOf4);
        r.Cost.Should().Be(300m);
        r.Source.Should().Be(SaleLineCostSource.LineCostPrice);
    }

    [Fact]
    public void PieceOfPack_AllocationsInPacks_NoExtraRest()
    {
        var r = SaleLineCost.Resolve(J("""{"quantity":1,"sale_package_id":"pk4","allocations":[{"batch_id":"b1","qty":"0.250","unit_cost":"400"}],"cost_price":"400"}"""), 1m, 400m, PackOf4);
        r.Cost.Should().Be(100m, "партия списана в пачках: 0,25 × 400; остаток в штуках не добирается");
        r.Source.Should().Be(SaleLineCostSource.Allocations);
        r.Approximate.Should().BeFalse();
    }

    [Fact]
    public void PieceOfPack_ServerUnitCostAndCogs_ArePerPiece_AsIs()
    {
        SaleLineCost.Resolve(J("""{"quantity":2,"sale_package":"pk4","unit_cost":"100.0000"}"""), 2m, 400m, PackOf4).Cost.Should().Be(200m);
        SaleLineCost.Resolve(J("""{"quantity":2,"sale_package":"pk4","cogs":"200.00","unit_cost":"100.0000"}"""), 2m, 400m, PackOf4).Cost.Should().Be(200m);
    }

    [Fact]
    public void PieceOfPack_PiecesPerPackUnknown_CostUnknown_NotPackPrice()
    {
        // упаковка строки не совпала с упаковкой каталога (или товара нет в каталоге) — закупку пачки не делим наугад: себестоимость неизвестна, как без права видеть закупку.
        // 2026-12-22 (#0012a): cost_price за штуку берётся как есть (PackPieceReviewFable2Tests), поэтому здесь его нет — только закупка каталога.
        foreach (var option in new[] { null, PackOf4 })
        {
            var r = SaleLineCost.Resolve(J("""{"quantity":1,"sale_package":"other"}"""), 1m, 400m, option);
            r.Cost.Should().Be(0m);
            r.Source.Should().Be(SaleLineCostSource.Unknown);
            r.Approximate.Should().BeTrue();
        }
    }

    [Fact]
    public void PieceOfPack_QuantityInPackageInLine_UsedWithoutCatalog()
    {
        SaleLineCost.Resolve(J("""{"quantity":2,"sale_package":{"id":"x","quantity_in_package":4}}"""), 2m, 400m).Cost.Should().Be(200m);
    }

    [Fact]
    public void WholePackLine_WithoutSalePackage_Unchanged()
    {
        SaleLineCost.Resolve(J("""{"quantity":2,"cost_price":"400.00"}"""), 2m, 400m, PackOf4).Cost.Should().Be(800m);
    }

    // ───────────── BatchProfit ─────────────

    private static readonly DateTime D1 = new(2026, 11, 1), D2 = new(2026, 12, 1);

    private static List<StockBatch> TwoBatches() =>
    [
        new("b1", 20, 8, 20, null, null, "A-1", "Ала-Тоо", D1, ""),
        new("b2", 20, 20, 35, null, null, "B-2", "Нурсүт", D2, ""),
    ];

    [Fact]
    public void Build_TwoBatches_20And35_EachBatchKeepsItsOwnCost()
    {
        var sales = new[]
        {
            new BatchSaleSlice(10m, 400m, [A("b1", 10, 20)]),             // до прихода второй партии: 40 за шт, 10 шт из партии 1
            new BatchSaleSlice(10m, 400m, [A("b2", 10, 35)]),             // после прихода: 40 за шт, 10 шт из партии 2
            new BatchSaleSlice(4m, 160m, [A("b1", 2, 20), A("b2", 2, 35)]), // смешанная строка: выручка делится 2/2
        };
        var report = BatchProfit.Build(TwoBatches(), sales);

        var p1 = report.Rows.Single(r => r.BatchId == "b1");
        p1.QtySold.Should().Be(12m);
        p1.Revenue.Should().Be(480m);
        p1.Cost.Should().Be(240m, "12 × 20 — приход партии 2 по 35 партию 1 не меняет");
        p1.Profit.Should().Be(240m);
        p1.MarginPercent.Should().Be(50.0m);

        var p2 = report.Rows.Single(r => r.BatchId == "b2");
        p2.QtySold.Should().Be(12m);
        p2.Revenue.Should().Be(480m);
        p2.Cost.Should().Be(420m);
        p2.Profit.Should().Be(60m);
        p2.MarginPercent.Should().Be(12.5m);

        report.TotalProfit.Should().Be(300m, "плитка «Прибыль» — сумма по партиям");
        report.TotalRevenue.Should().Be(960m);
        report.TotalMarginPercent.Should().Be(31.3m);
        report.HasCostedBatches.Should().BeTrue();
        report.Rows.Select(r => r.BatchId).Should().Equal("b1", "b2"); // по дате прихода
    }

    [Fact]
    public void Build_BatchWithoutSales_HasZeroes()
    {
        var report = BatchProfit.Build(TwoBatches(), [new BatchSaleSlice(1m, 40m, [A("b1", 1, 20)])]);
        var idle = report.Rows.Single(r => r.BatchId == "b2");
        idle.QtySold.Should().Be(0m);
        BatchProfitText.Sold(idle).Should().Be("—");
        BatchProfitText.Profit(idle, true).Should().Be("—");
    }

    [Fact]
    public void Build_SoldWithoutBatch_GoesToUnassignedRow_WithoutCost()
    {
        var report = BatchProfit.Build(TwoBatches(), [new BatchSaleSlice(10m, 400m, [A("b1", 6, 20)])]);
        var loose = report.Rows.Single(r => r.Unassigned);
        loose.QtySold.Should().Be(4m);
        loose.Revenue.Should().Be(160m);
        loose.Cost.Should().BeNull();
        loose.Profit.Should().BeNull();
        report.TotalProfit.Should().Be(120m, "6 шт × (40 − 20); 4 шт без партии в прибыль не входят");
    }

    [Fact]
    public void Build_BatchMissingInList_IsBuiltFromAllocation()
    {
        var report = BatchProfit.Build([], [new BatchSaleSlice(2m, 80m, [new SaleAllocation("old", 2, 20, null, "X-9")])]);
        var row = report.Rows.Single();
        row.BatchId.Should().Be("old");
        row.LotNo.Should().Be("X-9");
        row.Profit.Should().Be(40m);
    }

    [Fact]
    public void Build_OnlyUnassigned_HasNoCostedBatches()
    {
        var report = BatchProfit.Build([], [new BatchSaleSlice(2m, 80m, [])]);
        report.HasCostedBatches.Should().BeFalse("нет партий — окно показывает прежний расчёт «по текущей закупке»");
        report.TotalProfit.Should().BeNull();
    }

    [Fact]
    public void Text_WithoutRightToPurchase_HidesCostProfitMargin_ButKeepsSoldAndRevenue()
    {
        var row = BatchProfit.Build(TwoBatches(), [new BatchSaleSlice(10m, 400m, [A("b1", 10, 20)])]).Rows.Single(r => r.BatchId == "b1");

        BatchProfitText.UnitCost(row, false).Should().Be("—");
        BatchProfitText.Cost(row, false).Should().Be("—");
        BatchProfitText.Profit(row, false).Should().Be("—");
        BatchProfitText.Margin(row, false).Should().Be("—");
        BatchProfitText.Sold(row).Should().NotBe("—");
        BatchProfitText.Revenue(row).Should().NotBe("—");

        BatchProfitText.Cost(row, true).Should().NotBe("—");
        BatchProfitText.Profit(row, true).Should().NotBe("—");
        BatchProfitText.Margin(row, true).Should().EndWith("%");
    }

    [Fact]
    public void SlicesOf_TakesOnlyTheProductLines_WithAllocations()
    {
        var sale = J("""
            {"items":[
              {"product_id":"p1","quantity":"10","line_total":"400.00","allocations":[{"batch_id":"b1","qty":"10","unit_cost":"20"}]},
              {"product_id":"p2","quantity":"1","line_total":"50.00"}]}
            """);
        var slices = BatchProfit.SlicesOf(sale, "p1").ToList();
        slices.Should().HaveCount(1);
        slices[0].Qty.Should().Be(10m);
        slices[0].LineTotal.Should().Be(400m);
        slices[0].Allocations.Should().HaveCount(1);
        BatchProfit.SlicesOf(sale, "zzz").Should().BeEmpty();
    }

    // ───────────── проверка 20.12: возвраты, округление, полнота ─────────────

    private static JsonElement SaleWithLine(string lineJson) => J("{\"items\":[" + lineJson + "]}");

    [Fact]
    public void SlicesOf_PartialReturn_3Of10_TrimsLastAllocationFirst_AndRevenueProportionally()
    {
        var sale = SaleWithLine("""{"product_id":"p1","quantity":"10","line_total":"400.00","returned_qty":"3","allocations":[{"batch_id":"b1","qty":"6","unit_cost":"20"},{"batch_id":"b2","qty":"4","unit_cost":"35"}]}""");
        var slice = BatchProfit.SlicesOf(sale, "p1", partiallyReturned: true).Single();
        slice.Qty.Should().Be(7m);
        slice.LineTotal.Should().Be(280m, "400 × 7/10");
        slice.ReturnUncertain.Should().BeFalse("returned_qty пришёл");
        slice.Allocations.Select(a => (a.BatchId, a.Qty)).Should().Equal(("b1", 6.0), ("b2", 1.0));

        var report = BatchProfit.Build(TwoBatches(), [slice]);
        var p1 = report.Rows.Single(r => r.BatchId == "b1");
        p1.QtySold.Should().Be(6m);
        p1.Revenue.Should().Be(240m);
        p1.Cost.Should().Be(120m);
        var p2 = report.Rows.Single(r => r.BatchId == "b2");
        p2.QtySold.Should().Be(1m);
        p2.Revenue.Should().Be(40m);
        p2.Cost.Should().Be(35m);
        report.TotalRevenue.Should().Be(280m);
        report.ReturnsApproximate.Should().BeFalse();
    }

    [Fact]
    public void SlicesOf_ReturnLargerThanLastAllocation_SpillsToPrevious()
    {
        var sale = SaleWithLine("""{"product_id":"p1","quantity":10,"line_total":400,"returned_qty":5,"allocations":[{"batch_id":"b1","qty":6,"unit_cost":20},{"batch_id":"b2","qty":4,"unit_cost":35}]}""");
        var slice = BatchProfit.SlicesOf(sale, "p1").Single();
        slice.Allocations.Select(a => (a.BatchId, a.Qty)).Should().Equal(("b1", 5.0));
        slice.Qty.Should().Be(5m);
    }

    [Fact]
    public void SlicesOf_ReturnableQtyGivesReturned_FullReturnDropsLine()
    {
        var viaReturnable = SaleWithLine("""{"product_id":"p1","quantity":10,"line_total":400,"returnable_qty":7,"allocations":[{"batch_id":"b1","qty":10,"unit_cost":20}]}""");
        BatchProfit.SlicesOf(viaReturnable, "p1").Single().Qty.Should().Be(7m);

        var full = SaleWithLine("""{"product_id":"p1","quantity":10,"line_total":400,"returned_qty":10,"allocations":[{"batch_id":"b1","qty":10,"unit_cost":20}]}""");
        BatchProfit.SlicesOf(full, "p1").Should().BeEmpty("продажи не было");
    }

    [Fact]
    public void SlicesOf_PartiallyReturnedReceiptWithoutReturnedQty_IsMarkedApproximate()
    {
        var sale = SaleWithLine("""{"product_id":"p1","quantity":10,"line_total":400,"allocations":[{"batch_id":"b1","qty":10,"unit_cost":20}]}""");
        var slice = BatchProfit.SlicesOf(sale, "p1", partiallyReturned: true, onCredit: true).Single();
        slice.ReturnUncertain.Should().BeTrue();
        slice.OnCredit.Should().BeTrue();
        BatchProfit.SlicesOf(sale, "p1", partiallyReturned: false).Single().ReturnUncertain.Should().BeFalse();

        var report = BatchProfit.Build(TwoBatches(), [slice]);
        report.ReturnsApproximate.Should().BeTrue();
        report.IncludesDebtSales.Should().BeTrue();
        report.IsComplete.Should().BeFalse();
        BatchProfitText.Notes(report).Should().HaveCount(2, "приблизительно + долг учтён");
    }

    [Fact]
    public void Build_AllocationUnitCostZero_IsUnknown_UnlessBatchHasCost()
    {
        var noBatchCost = new StockBatch("b0", 5, 5, null, null, null, "Z", "", D1, "");
        var r1 = BatchProfit.Build([noBatchCost], [new BatchSaleSlice(2m, 80m, [A("b0", 2, 0)])]);
        r1.Rows.Single().Cost.Should().BeNull("unit_cost 0 и у партии стоимости нет — неизвестно, а не 0");
        r1.HasUnknownCost.Should().BeTrue();
        r1.HasCostedBatches.Should().BeFalse();
        r1.IsComplete.Should().BeFalse();

        var r2 = BatchProfit.Build(TwoBatches(), [new BatchSaleSlice(2m, 80m, [A("b1", 2, 0)])]);
        r2.Rows.Single(r => r.BatchId == "b1").Cost.Should().Be(40m, "стоимость самой партии 20 известна");
    }

    [Fact]
    public void Build_RevenueSplitInThree_RoundsToCents_AndSumsExactly()
    {
        var batches = new List<StockBatch>
        {
            new("x1", 1, 0, 10, null, null, "", "", D1, ""), new("x2", 1, 0, 10, null, null, "", "", D1.AddDays(1), ""), new("x3", 1, 0, 10, null, null, "", "", D1.AddDays(2), ""),
        };
        var report = BatchProfit.Build(batches, [new BatchSaleSlice(3m, 100.00m, [A("x1", 1, 10), A("x2", 1, 10), A("x3", 1, 10)])]);
        report.Rows.Select(r => r.Revenue).Should().Equal(33.33m, 33.33m, 33.34m);
        report.Rows.Sum(r => r.Revenue).Should().Be(100.00m);
        report.TotalRevenue.Should().Be(100.00m);
    }

    [Fact]
    public void Build_RestWithoutBatch_TakesTheCentRemainder_AndLinesCoverage()
    {
        var report = BatchProfit.Build(TwoBatches(), [new BatchSaleSlice(3m, 100.00m, [A("b1", 1, 20), A("b2", 1, 35)]), new BatchSaleSlice(1m, 10m, [A("b1", 1, 20)])]);
        report.Rows.Sum(r => r.Revenue).Should().Be(110.00m, "сумма строк равна сумме чеков");
        report.LinesTotal.Should().Be(2);
        report.LinesWithBatches.Should().Be(1, "первая строка покрыта партиями не целиком");
        report.HasUnassigned.Should().BeTrue();
        report.IsComplete.Should().BeFalse();
    }

    [Fact]
    public void Report_Truncated_IsNotComplete_AndHasNote()
    {
        var full = BatchProfit.Build(TwoBatches(), [new BatchSaleSlice(10m, 400m, [A("b1", 10, 20)])]);
        full.IsComplete.Should().BeTrue();
        BatchProfitText.Notes(full).Should().BeEmpty();

        var cut = BatchProfit.Build(TwoBatches(), [new BatchSaleSlice(10m, 400m, [A("b1", 10, 20)])], truncated: true, receipts: 400);
        cut.IsComplete.Should().BeFalse();
        BatchProfitText.Notes(cut).Should().ContainSingle().Which.Should().Contain("400");
    }
}
