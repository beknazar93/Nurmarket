using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Tests.Basket;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Meat;

/// <summary>2026-12-22 (ТЗ «Туши по описанию владельца», решение «делай как рекомендуешь»): отчёт «По тушам» у владельца — терпимый разбор GET carcasses/{id}/,
/// себестоимость = продано × закупка за кг ЭТОЙ туши, итоги и «туш за месяц», «по дням» из allocations (lot_no «ТУША-N»), права; кнопка «Туша…» в чеке скрыта; сумма закупки = вес × цена.</summary>
[Collection("MeatCounter")]
public sealed class MeatCarcassReportTests : IDisposable
{
    private static readonly DateTime From = new(2026, 12, 1);
    private static readonly DateTime To = new(2026, 12, 22);

    public MeatCarcassReportTests() => Reset();

    public void Dispose() => Reset();

    private static void Reset()
    {
        MeatCarcassSource.LoadOverride = null;
        MeatCarcassSource.ResetDetailsForTests();
        ServerCarcasses.ResetForTests();
        CarcassHooks.ManualPickVisible = false;
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private const string Detail5 = """
        {"id":"c5","number":"ТУША-5","title":"Говядина — Чуйская","arrived_at":"2026-12-10T08:00:00Z","status":"open",
         "purchase":{"kg":"200","price_per_kg":"400.00","total":"80000.00"},
         "sold":{"kg":30,"revenue":"21000","cost":"12000"},"profit":"9000","expenses_total":0,
         "parts":[
           {"product":{"id":"p1","name":"Вырезка"},"qty":"20.000","sold":"10.000","left":"10.000","revenue":"9000.00","avg_price":"900","written_off":0,"defect":"0.5","moved":0,"returned_to_supplier":0},
           {"product":"p2","product_name":"На кости","qty":120,"sold":20,"left":100,"revenue":12000,"avg_price":600,"written_off":"1.5"},
           {"product_id":"p3","name":"Фарш","qty":"abc","sold":null,"extra":{"x":1}}
         ]}
        """;

    // ------------------------------------------------------------------ разбор

    [Fact]
    public void Detail_IsParsedTolerantly()
    {
        var d = MeatCarcassDetailParser.Parse(Json(Detail5))!;

        d.Head.Id.Should().Be("c5");
        d.Head.Number.Should().Be("ТУША-5");
        d.Head.PricePerKg.Should().Be(400m);
        d.Head.WeightKg.Should().Be(200m);
        d.Parts.Should().HaveCount(3);
        d.Parts[0].Should().Be(new MeatCarcassPartFigures("p1", "Вырезка", 20m, 10m, 10m, 9000m, 900m, 0m, 0.5m, 0m, 0m));
        d.Parts[1].ProductId.Should().Be("p2");
        d.Parts[1].Name.Should().Be("На кости");
        (d.Parts[1].SoldKg, d.Parts[1].WrittenOff).Should().Be((20m, 1.5m));
        d.Parts[2].Should().Be(new MeatCarcassPartFigures("p3", "Фарш", null, null, null, null, null, null, null, null, null), "непонятные числа — null, без падения");
    }

    [Fact]
    public void Detail_WrappedOrBroken_DoesNotThrow()
    {
        MeatCarcassDetailParser.Parse(Json("""{"data":{"id":"c1","number":"7","parts":[{"product":{"id":"p1"},"sold":{"kg":"2","revenue":"1000"}}]}}"""))!
            .Parts.Single().Should().Match<MeatCarcassPartFigures>(p => p.SoldKg == 2m && p.Revenue == 1000m && p.Name == "p1");
        MeatCarcassDetailParser.Parse(Json("""{"detail":"Not found."}""")).Should().BeNull();
        MeatCarcassDetailParser.Parse(Json("[]")).Should().BeNull();
        MeatCarcassDetailParser.Parse(Json("""{"id":"c1","parts":"oops"}"""))!.Parts.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ себестоимость и итоги

    private static MeatCarcassDetail D(string id, string number, DateTime date, decimal? pricePerKg, bool open, params (string Name, decimal Sold, decimal Revenue)[] parts) =>
        new(new MeatCarcassFigures(id, number, "Говядина", date, open, 100m, null, null, null, null, null, null, null, null, null, [], null, pricePerKg),
            parts.Select(p => new MeatCarcassPartFigures("", p.Name, null, p.Sold, 1m, p.Revenue, null, null, null, null, null)).ToList());

    [Fact]
    public void Cost_IsSoldTimesPriceOfThisCarcass_AndTotalsAddUp()
    {
        var a = D("a", "ТУША-1", new DateTime(2026, 12, 3), 400m, false, ("Вырезка", 10m, 9000m), ("На кости", 20m, 12000m));
        var b = D("b", "ТУША-2", new DateTime(2026, 12, 15), 450.5m, true, ("Вырезка", 3.333m, 3000m));

        var r = MeatCarcassReportBuilder.Build([a, b], From, To, canSeePurchase: true);

        var rowA = r.Rows.Single(x => x.Head.Id == "a");
        rowA.Parts.Select(p => (p.Name, p.Cost, p.Profit)).Should().Equal(("На кости", 8000m, 4000m), ("Вырезка", 4000m, 5000m));
        rowA.Parts.Single(p => p.Name == "На кости").SharePercent.Should().Be(66.7m);
        rowA.Cost.Should().Be(12000m);
        rowA.Profit.Should().Be(9000m);
        var rowB = r.Rows.Single(x => x.Head.Id == "b");
        rowB.Cost.Should().Be(1501.52m, "3,333 × 450,5 = 1501,5165 → до копеек; своя цена у второй туши");
        r.Count.Should().Be(2);
        r.SoldKg.Should().Be(33.333m);
        r.Revenue.Should().Be(24000m);
        r.Cost.Should().Be(13501.52m);
        r.Profit.Should().Be(10498.48m);
        r.Months.Should().ContainSingle().Which.Should().Match<MeatCarcassMonth>(m => m.Year == 2026 && m.Month == 12 && m.Count == 2 && m.WeightKg == 200m);
    }

    [Fact]
    public void WithoutPurchaseRight_CostAndProfitAreHidden()
    {
        var a = D("a", "ТУША-1", new DateTime(2026, 12, 3), 400m, false, ("Вырезка", 10m, 9000m));

        var r = MeatCarcassReportBuilder.Build([a], From, To, canSeePurchase: false);

        r.Cost.Should().BeNull();
        r.Profit.Should().BeNull();
        r.Revenue.Should().Be(9000m);
        r.Rows.Single().Parts.Single().Cost.Should().BeNull();
        r.Rows.Single().Parts.Single().Profit.Should().BeNull();
        r.Rows.Single().Cost.Should().BeNull();
    }

    [Fact]
    public void NoPricePerKg_TakesServerCost_AndOldClosedCarcassesAreOnlyCountedInMonths()
    {
        var noPrice = D("a", "ТУША-1", new DateTime(2026, 12, 3), null, false, ("Вырезка", 10m, 9000m));
        noPrice = noPrice with { Head = noPrice.Head with { SoldCost = 999m } }; // 2026-12-22: себестоимость проданного — с сервера (sold.cost)
        var oldClosed = D("old", "ТУША-0", new DateTime(2026, 11, 20), 300m, false, ("Вырезка", 50m, 40000m));

        var r = MeatCarcassReportBuilder.Build([noPrice, oldClosed], From, To, canSeePurchase: true);

        r.Rows.Should().ContainSingle().Which.Should().Match<MeatCarcassReportRow>(x => x.Cost == 999m && x.CostFromServer && x.Profit == 8001m);
        r.Rows.Single().Parts.Single().Cost.Should().BeNull("цены за кг нет — по товару себестоимость не выдумываем");
        r.Months.Should().ContainSingle().Which.Count.Should().Be(1, "ноябрьская закрытая туша вне периода");
    }

    // 2026-12-22 (ревью Н-28): туша без известной себестоимости — себестоимость и прибыль без неё, это видно (WithoutCost, её выручка)
    [Fact]
    public void Totals_CarcassWithUnknownCost_IsCountedAsWithoutCost()
    {
        var a = D("a", "ТУША-1", new DateTime(2026, 12, 3), 400m, false, ("Вырезка", 10m, 9000m));
        var unknown = D("b", "ТУША-2", new DateTime(2026, 12, 5), null, true, ("Вырезка", 5m, 4500m));
        unknown = unknown with { Head = unknown.Head with { SoldCost = null } };

        var r = MeatCarcassReportBuilder.Build([a, unknown], From, To, canSeePurchase: true);

        r.Revenue.Should().Be(13500m);
        r.Cost.Should().Be(4000m);
        r.Profit.Should().Be(5000m);
        r.WithoutCost.Should().Be(1);
        r.RevenueWithoutCost.Should().Be(4500m);
        (r.Revenue - r.RevenueWithoutCost - r.Cost!.Value).Should().Be(r.Profit!.Value, "выручка без этих туш − себестоимость = прибыль");
        MeatCarcassReportBuilder.Build([a], From, To, canSeePurchase: true).WithoutCost.Should().Be(0);
    }

    // 2026-12-22 (ревью Н-27): детали туши не загрузились — строка помечена, итог из шапки
    [Fact]
    public void Row_DetailsNotLoaded_IsMarked_NotShownAsZeroSales()
    {
        var head = new MeatCarcassFigures("c6", "ТУША-6", "", new DateTime(2026, 12, 12), true, 100m, null, 7m, 5600m, null, 93m, null, null, null, null,
            [new MeatCarcassPart("Вырезка", 20m, MeatZones.Classify("Вырезка", null))], null, 400m);

        var row = MeatCarcassReportBuilder.Row(MeatCarcassDetailParser.FromHead(head), canSeePurchase: true);

        row.PartsUnknown.Should().BeTrue();
        row.SoldKg.Should().Be(7m);
        row.Revenue.Should().Be(5600m);
        row.Cost.Should().Be(2800m);
        MeatCarcassReportBuilder.Row(MeatCarcassDetailParser.Parse(Json(Detail5))!, canSeePurchase: true).PartsUnknown.Should().BeFalse();
    }

    // ------------------------------------------------------------------ загрузка (список + детали)

    [Fact]
    public async Task LoadReport_FetchesDetailsOfPeriodCarcasses_AndFallsBackToTheListHead()
    {
        ServerCarcasses.ModuleOverrideForTests = true;
        MeatCarcassSource.LoadOverride = _ => Task.FromResult(Json("""
            [{"id":"c5","number":"ТУША-5","arrived_at":"2026-12-10T08:00:00Z","left":100,"price_per_kg":400},
             {"id":"c6","number":"ТУША-6","arrived_at":"2026-12-12T08:00:00Z","left":50},
             {"id":"c1","number":"ТУША-1","arrived_at":"2026-10-01T08:00:00Z","status":"closed","left":0}]
            """));
        var asked = new List<string>();
        MeatCarcassSource.DetailOverride = (id, _) =>
        {
            lock (asked)
                asked.Add(id);
            return id == "c5" ? Task.FromResult(Json(Detail5)) : throw new HttpRequestException("нет связи");
        };

        var input = await MeatCarcassSource.LoadReportAsync(From, To, CancellationToken.None);

        asked.Should().BeEquivalentTo(["c5", "c6"], "закрытая октябрьская туша без деталей");
        input.Carcasses.Should().HaveCount(3);
        input.Carcasses!.Single(c => c.Head.Id == "c5").Parts.Should().HaveCount(3);
        input.Carcasses!.Single(c => c.Head.Id == "c6").Parts.Should().BeEmpty("сбой деталей — шапка из списка, без падения");

        await MeatCarcassSource.LoadReportAsync(From, To, CancellationToken.None);
        asked.Count(i => i == "c5").Should().Be(1, "детали помнятся 2 минуты");
    }

    [Fact]
    public async Task LoadReport_ModuleOff_GivesNull()
    {
        ServerCarcasses.ModuleOverrideForTests = false;
        (await MeatCarcassSource.LoadReportAsync(From, To, CancellationToken.None)).Carcasses.Should().BeNull();
    }

    // ------------------------------------------------------------------ по дням

    private static MeatCarcassSaleInput Sale(DateTime at, string items) => new(at, Json("{\"id\":\"s\",\"items\":" + items + "}"));

    [Fact]
    public void Days_AreBuiltFromAllocationLots_WithTheirOwnUnitCost()
    {
        var sales = new[]
        {
            Sale(new DateTime(2026, 12, 20, 10, 0, 0), """
                [{"product_id":"p1","product_name":"Вырезка","quantity":"3","line_total":"2700",
                  "allocations":[{"batch_id":"b5","qty":"2","unit_cost":"400","lot_no":"ТУША-5"},{"batch_id":"b6","qty":"1","unit_cost":"450","lot_no":"ТУША-6"}]},
                 {"product_id":"m1","product_name":"Молоко","quantity":1,"line_total":80,"allocations":[{"batch_id":"x","qty":1,"unit_cost":50,"lot_no":"П-17"}]}]
                """),
            Sale(new DateTime(2026, 12, 20, 18, 0, 0), """
                [{"product_id":"p1","product_name":"Вырезка","quantity":1,"line_total":900,"allocations":[{"batch_id":"b5","qty":1,"unit_cost":400,"lot_no":"ТУША-5"}]}]
                """),
            Sale(new DateTime(2026, 12, 21, 9, 0, 0), """
                [{"product_id":"p2","product_name":"На кости","quantity":2,"line_total":1200,"allocations":[{"batch_id":"b5","qty":2,"unit_cost":null,"lot_no":"ТУША-5"}]}]
                """),
        };

        var d = MeatCarcassDaysBuilder.Build(sales, ["ТУША-5", "ТУША-6"], canSeePurchase: true);

        d.AllocationsSeen.Should().BeTrue();
        d.SalesRead.Should().Be(3);
        d.Rows.Should().HaveCount(3, "молоко не из туши; два чека дня 20.12 по ТУША-5 сложены");
        d.Rows.Single(r => r.Day == new DateTime(2026, 12, 20) && r.Lot == "ТУША-5").Should().Be(new MeatCarcassDayRow(new DateTime(2026, 12, 20), "ТУША-5", "Вырезка", 3m, 2700m, 1200m));
        d.Rows.Single(r => r.Lot == "ТУША-6").Should().Be(new MeatCarcassDayRow(new DateTime(2026, 12, 20), "ТУША-6", "Вырезка", 1m, 900m, 450m));
        d.Rows.Single(r => r.Lot == "ТУША-6").Profit.Should().Be(450m);
        d.Rows.Single(r => r.Day == new DateTime(2026, 12, 21)).Cost.Should().BeNull("unit_cost не пришёл — себестоимость неизвестна, не 0");
        MeatCarcassDaysBuilder.DayTotal(d.Rows.Where(r => r.Day == new DateTime(2026, 12, 20))).Should().Be((4m, 3600m, (decimal?)1650m));
    }

    [Fact]
    public void Days_WithoutAllocations_SayTheServerDoesNotGiveThem_AndHideCostWithoutRight()
    {
        var none = MeatCarcassDaysBuilder.Build([Sale(DateTime.Today, """[{"product_id":"p1","quantity":1,"line_total":100}]""")], ["ТУША-5"], true);
        none.AllocationsSeen.Should().BeFalse();
        none.Rows.Should().BeEmpty();

        var hidden = MeatCarcassDaysBuilder.Build([Sale(DateTime.Today, """[{"product_id":"p1","quantity":1,"line_total":100,"allocations":[{"batch_id":"b","qty":1,"unit_cost":40,"lot_no":"7"}]}]""")], ["7"], false);
        hidden.Rows.Single().Cost.Should().BeNull();
        hidden.Rows.Single().Revenue.Should().Be(100m);
    }

    [Theory]
    [InlineData("ТУША-12", true)]
    [InlineData("туша-3", true)]
    [InlineData("12", true)]
    [InlineData("П-17", false)]
    [InlineData("", false)]
    public void CarcassLot_IsRecognised(string lot, bool expected) =>
        MeatCarcassDaysBuilder.IsCarcassLot(lot, ["12"]).Should().Be(expected);

    // ------------------------------------------------------------------ касса: кнопки «Туша…» нет

    [Fact]
    public void CarcassButton_IsHiddenInTheReceiptLine_EvenWhenTheProductHasOpenCarcasses()
    {
        ServerCarcasses.ModuleOverrideForTests = true;
        ServerCarcasses.SetForTests([new ServerCarcass("c-42", "12", new DateTime(2026, 12, 10), 80m, ["p-meat"], true)]);
        using var h = new BasketVmHarness();
        h.AddProduct("p-meat", "Говядина", 500m);

        CarcassHooks.ManualPickVisible.Should().BeFalse("решение владельца: кассир партию не выбирает, FIFO делает сервер");
        h.Vm.Lines.Should().NotBeEmpty();
        h.Vm.Lines.Should().OnlyContain(l => !l.CanPickCarcass);
    }

    // 2026-12-22 (ревью Н-30): строка старого отложенного чека с уже выбранной тушей — кнопка видна, чтобы снять выбор (вернуть FIFO)
    [Fact]
    public void CarcassButton_IsShown_WhenTheLineAlreadyHasAChosenCarcass()
    {
        ServerCarcasses.ModuleOverrideForTests = true;
        ServerCarcasses.SetForTests([new ServerCarcass("c-42", "12", new DateTime(2026, 12, 10), 80m, ["p-meat"], true)]);
        using var h = new BasketVmHarness();
        h.AddProduct("p-meat", "Говядина", 500m);
        h.AddProduct("p-other", "Баранина", 600m);
        var meatId = h.Cart.Items.Single(i => i.ProductId == "p-meat").Id!;

        ReceiptSnapshotCartEditor.SetLineCarcass(h.Cart, meatId, "c-42", "12").Should().BeTrue();
        h.Vm.RefreshFromCart();

        h.Vm.Lines.Single(l => l.ProductId == "p-meat").Should().Match<CartLineItemVm>(l => l.CanPickCarcass && l.CarcassId == "c-42" && l.CarcassCommand != null);
        h.Vm.Lines.Single(l => l.ProductId == "p-other").CanPickCarcass.Should().BeFalse("без выбранной туши кнопка по-прежнему скрыта");
    }

    // ------------------------------------------------------------------ создание туши: сумма = вес × цена

    [Theory]
    [InlineData("200", "400", "80000")]
    [InlineData("187.355", "415.5", "77846")]
    [InlineData("0.333", "100", "33.3")]
    public void PurchaseTotal_IsWeightTimesPrice(string weight, string price, string total) =>
        CarcassCalc.PurchaseTotal(decimal.Parse(weight, System.Globalization.CultureInfo.InvariantCulture), decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture))
            .Should().Be(decimal.Parse(total, System.Globalization.CultureInfo.InvariantCulture));
}
