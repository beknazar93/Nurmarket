using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-22 (повторный независимый аудит программы владельца 22.12, «добиться 9»): маржа категории при неполной себестоимости, «—» прибыли без права
/// и без строк, выручка незагруженных чеков не идёт в прибыль, частичный сбой «Сводки», продажи касс по сети (долг и возвраты), отложенный сигнал продажи,
/// одно правило cogs = 0, число строкой без NumberStyles.Any, наличные по коду способа оплаты.</summary>
public sealed class OwnerAudit2212Round2Tests
{
    private static JsonElement J(string text) => JsonDocument.Parse(text).RootElement.Clone();

    // ------------------------------------------------------------------ п. 1: «По категориям» при неполной себестоимости

    [Fact]
    public void Category_PartialCost_MarginOnlyOverProductsWithKnownCost()
    {
        // А: выручка 800, cogs 400; Б: выручка 200, себестоимость неизвестна (нет cogs и закупки) → покрытие 80 %
        var rep = CategoryAnalyticsData.ParseProducts(J("""
        {"tables":{"top_products_by_revenue":[
            {"product_id":"a","name":"А","category":"К","qty_sold":10,"revenue":800,"purchase_price":0,"cogs":400},
            {"product_id":"b","name":"Б","category":"К","qty_sold":5,"revenue":200,"purchase_price":0}],
          "categories":[{"category_id":"c1","category":"К","revenue":1000,"qty_sold":15,"transactions":7}]}}
        """))!;

        var t = CategoryAnalyticsData.Sum(rep, (_, _) => true, _ => true);

        t.Revenue.Should().Be(1000m, "выручка — полная, как в «Сводке»");
        t.CostCoverage.Should().BeApproximately(0.8, 1e-9);
        t.CostShown.Should().BeTrue();
        t.CostComplete.Should().BeFalse("покрытие 80 % — «≈ по 80 % выручки»");
        t.ProfitBase.Should().Be(800m);
        t.Gross.Should().Be(400m, "прибыль только по товарам с известной себестоимостью, а не 1000 − 400 = 600");
        t.MarginPct.Should().BeApproximately(50, 1e-9, "маржа 50 %, а не завышенные 60 %");
    }

    [Fact]
    public void Category_FullCost_NoApproxAndMarginOverAllRevenue()
    {
        var rep = CategoryAnalyticsData.ParseProducts(J("""
        {"tables":{"top_products_by_revenue":[
            {"product_id":"a","name":"А","category":"К","qty_sold":10,"revenue":800,"purchase_price":0,"cogs":400},
            {"product_id":"b","name":"Б","category":"К","qty_sold":5,"revenue":200,"purchase_price":0,"cogs":150}],
          "categories":[{"category_id":"c1","category":"К","revenue":1000,"qty_sold":15,"transactions":7}]}}
        """))!;

        var t = CategoryAnalyticsData.Sum(rep, (_, _) => true, _ => true);

        t.CostComplete.Should().BeTrue();
        t.CostRevenue.Should().BeNull();
        t.Gross.Should().Be(450m);
        t.MarginPct.Should().BeApproximately(45, 1e-9);
    }

    [Fact]
    public void Category_CogsZeroOnSoldProduct_IsUnknown_NotFreeGoods()
    {
        // cogs = 0 у проданного товара — «не посчитано» (как в чеке, SaleLineCost), а не прибыль = выручка
        var rep = CategoryAnalyticsData.ParseProducts(J("""
        {"tables":{"top_products_by_revenue":[
            {"product_id":"a","name":"А","category":"К","qty_sold":10,"revenue":800,"purchase_price":0,"cogs":400},
            {"product_id":"b","name":"Б","category":"К","qty_sold":5,"revenue":200,"purchase_price":0,"cogs":0}],
          "categories":[{"category_id":"c1","category":"К","revenue":1000,"qty_sold":15,"transactions":7}]}}
        """))!;

        rep.Rows.Single(r => r.Name == "Б").HasCost.Should().BeFalse();
        var t = CategoryAnalyticsData.Sum(rep, (_, _) => true, _ => true);
        t.Gross.Should().Be(400m);
        t.CostComplete.Should().BeFalse();
    }

    [Fact]
    public void Category_CogsZero_WithCardPurchase_FallsBackApprox()
    {
        var rep = CategoryAnalyticsData.ParseProducts(J("""
        {"tables":{"top_products_by_revenue":[
            {"product_id":"b","name":"Б","category":"К","qty_sold":5,"revenue":200,"purchase_price":30,"cogs":0}],
          "categories":[{"category_id":"c1","category":"К","revenue":200,"qty_sold":5,"transactions":2}]}}
        """))!;

        var row = rep.Rows.Single();
        row.HasCost.Should().BeTrue();
        row.CostApprox.Should().BeTrue("себестоимость — по текущей закупке карточки, «≈»");
        row.Cost.Should().Be(150m);
    }

    [Fact]
    public void Category_CategoryCostZeroWithRevenue_IsNotTrusted()
    {
        var rep = CategoryAnalyticsData.ParseProducts(J("""
        {"tables":{"top_products_by_revenue":[
            {"product_id":"a","name":"А","category":"К","qty_sold":10,"revenue":500,"purchase_price":0,"cogs":300}],
          "categories":[{"category_id":"c1","category":"К","revenue":500,"qty_sold":10,"transactions":3,"cost":0}]}}
        """))!;

        CategoryAnalyticsData.Sum(rep, (_, _) => true, _ => true).Gross.Should().Be(200m, "cost = 0 категории с выручкой — «не посчитано», берём товары");
    }

    [Fact]
    public void Category_TurnoverAndDaysOfStock_OnlyWithFullCost()
    {
        var partial = new CategoryAnalyticsData
        {
            From = new DateTime(2026, 12, 1), To = new DateTime(2026, 12, 10),
            Current = new CategoryAnalyticsData.Totals(1000m, 400m, 15, 7, 0.8, false, 800m),
            StockKnown = true, StockCost = 2000m,
        };
        partial.Turnover.Should().BeNull();
        partial.DaysOfStock.Should().BeNull();

        var full = new CategoryAnalyticsData
        {
            From = new DateTime(2026, 12, 1), To = new DateTime(2026, 12, 10),
            Current = new CategoryAnalyticsData.Totals(1000m, 400m, 15, 7, 1.0),
            StockKnown = true, StockCost = 2000m,
        };
        full.Turnover.Should().BeApproximately(0.2, 1e-9);
        full.DaysOfStock.Should().NotBeNull();

        new CategoryAnalyticsData
        {
            From = full.From, To = full.To, Current = full.Current, StockKnown = true, StockCost = 2000m, StockCostKnown = false,
        }.Turnover.Should().BeNull("без права на закупку остаток по закупке неизвестен");
    }

    // ------------------------------------------------------------------ п. 2 и 4: запасная прибыль «Финансов»

    [Fact]
    public void Fallback_NoPurchaseRight_AllCostUnknown_IsDash_NotZero()
    {
        var r = OwnerReportRules.FallbackProfit(1000m,
        [
            new(600m, 0m, Approx: true, Unknown: true),
            new(400m, 0m, Approx: true, Unknown: true),
        ]);

        r.Profit.Should().BeNull("«—», а не «≈ 0,00 сом»");
        r.MarginPercent.Should().BeNull();
        r.UnknownRevenue.Should().Be(1000m);
    }

    [Fact]
    public void Fallback_NoLinesAtAll_IsDash_NotRevenue()
    {
        // вкладка «Товары» не ответила и чеков больше 2000, либо чеки не скачались — строк нет
        var r = OwnerReportRules.FallbackProfit(5000m, []);
        r.Profit.Should().BeNull("прибыль не равна выручке");
        r.MissingRevenue.Should().Be(5000m);
    }

    [Fact]
    public void Fallback_MissingReceipts_AreNotCountedAsProfit()
    {
        // строки есть на 800 из 1000 (чеки на 200 не загрузились)
        var r = OwnerReportRules.FallbackProfit(1000m, [new(800m, 500m)], failedReceipts: 2);

        r.Profit.Should().Be(300m, "800 − 500; выручка незагруженных чеков в прибыль не входит (было 1000 − 500 = 500)");
        r.MarginPercent.Should().Be(37.5m);
        r.Approx.Should().BeTrue();
        r.MissingRevenue.Should().Be(200m);
    }

    [Fact]
    public void Fallback_CompleteKnownLines_ExactAndNoApprox()
    {
        var r = OwnerReportRules.FallbackProfit(1000m, [new(600m, 300m), new(400m, 100m)]);
        r.Profit.Should().Be(600m);
        r.MarginPercent.Should().Be(60m);
        r.Approx.Should().BeFalse();
    }

    [Fact]
    public void Fallback_RoundingKopecksDiff_IsNotMissingReceipts()
    {
        var r = OwnerReportRules.FallbackProfit(1000.40m, [new(1000m, 400m)]);
        r.MissingRevenue.Should().Be(0m);
        r.Profit.Should().Be(600.40m);
        r.Approx.Should().BeFalse();
    }

    // ------------------------------------------------------------------ п. 5: частичный сбой «Сводки»

    [Fact]
    public void Overview_PartialFailure_NamesWhatDidNotLoad()
    {
        OwnerReportRules.OverviewMissingText(false, false, false, false).Should().BeNull("всё пришло — подписи нет");
        var two = OwnerReportRules.OverviewMissingText(true, true, false, false);
        two.Should().NotBeNullOrEmpty();
        two!.Split(", ").Should().HaveCount(2, "названы ровно два не загрузившихся блока");
        OwnerReportRules.OverviewMissingText(false, false, true, true)!.Split(", ").Should().HaveCount(2);
        OwnerReportRules.OverviewMissingText(true, true, true, true)!.Split(", ").Should().HaveCount(4);
    }

    // ------------------------------------------------------------------ п. 6: продажи касс по сети

    [Fact]
    public void LanSales_DebtNotInRevenue_ReturnsSubtracted()
    {
        var add = OwnerReportRules.LanTotals(
        [
            (500m, "cash"),
            (300m, "transfer"),
            (200m, "debt"),
            (-100m, "cash"),
        ]);

        add.Revenue.Should().Be(700m, "500 + 300 − 100; чек в долг не входит в «Выручку (без долга)»");
        add.Checks.Should().Be(2, "долг и возврат — не чеки выручки");
        add.DebtChecks.Should().Be(1);
        add.Returns.Should().Be(100m);
    }

    /// <summary>2026-12-23 (аудит владельца №5, п. 3): график «Сводки» по дням считает долг так же, как плитка «Выручка (без долга)».</summary>
    [Fact]
    public void LanDailyRevenue_SameRuleAsTile()
    {
        var d1 = new DateTime(2026, 12, 22);
        var d2 = new DateTime(2026, 12, 23);
        var sales = new (DateTime, decimal, string?)[] { (d1, 500m, "cash"), (d1, 200m, "debt"), (d2, 300m, "transfer"), (d2, -100m, "cash"), (d2, 50m, " DEBT ") };
        var daily = OwnerReportRules.LanDailyRevenue(sales);
        daily[d1].Should().Be(500m);
        daily[d2].Should().Be(200m);
        daily.Values.Sum().Should().Be(OwnerReportRules.LanTotals(sales.Select(s => (s.Item2, s.Item3))).Revenue, "сумма графика = добавка к плитке");
    }

    // ------------------------------------------------------------------ п. 8: сигнал продажи откладывается

    [Fact]
    public void SaleSignal_DuringPause_IsDeferredToItsEnd_NotDropped()
    {
        var last = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
        OwnerReportRules.SignalRefreshDelay(last, last.AddSeconds(10), TimeSpan.FromSeconds(25)).Should().Be(TimeSpan.FromSeconds(15));
        OwnerReportRules.SignalRefreshDelay(last, last.AddSeconds(40), TimeSpan.FromSeconds(25)).Should().Be(TimeSpan.Zero);
    }

    // ------------------------------------------------------------------ прочее

    [Theory]
    [InlineData("cash", true)]
    [InlineData("CASH", true)]
    [InlineData("Наличные", true)]
    [InlineData("нал", true)]
    [InlineData("безнал", false)]
    [InlineData("Безналичные", false)]
    [InlineData("transfer", false)]
    [InlineData("", false)]
    public void PaymentMethod_CashByCode_NotBySubstring(string method, bool cash) =>
        PaymentMethodCode.IsCash(method).Should().Be(cash);

    [Fact]
    public void PaymentRows_CashlessLabel_IsNotCash()
    {
        SaleListFilter.PaymentOf("безнал").Should().NotBe(SaleListFilter.PaymentKind.Cash);
        SaleListFilter.PaymentOf("Наличные").Should().Be(SaleListFilter.PaymentKind.Cash);
        ChartPalette.PaymentKey("Безналичные").Should().NotBe("cash");
    }

    [Theory]
    [InlineData("1500.50", 1500.50)]
    [InlineData(" -12.5 ", -12.5)]
    [InlineData("1,500", 0)]
    [InlineData("1 500", 0)]
    [InlineData("(100)", 0)]
    public void OwnerJsonMoney_StringNumber_InvariantWithoutThousands(string text, double expected)
    {
        var obj = J($$"""{"v":"{{text}}"}""");
        OwnerJsonMoney.Num(obj, "v").Should().Be((decimal)expected);
        OwnerJsonMoney.NodeNum(System.Text.Json.Nodes.JsonValue.Create(text)).Should().Be((decimal)expected);
    }

    [Fact]
    public void Meat_CogsZeroOnSoldLine_UsesPurchase_NotFreeGoods()
    {
        var beef = new MeatProductInfo("p1", "Вырезка", "Мясо", true, 10m, 300m);
        MeatReportInput Input(decimal? cogs) => new([beef], [new MeatSaleLine("p1", "Вырезка", 2m, 1000m, 300m, Cogs: cogs)], 1, ["Мясо"], null, true);
        var day = new DateTime(2026, 12, 22);

        MeatReportBuilder.Build(Input(0m), day, day).Best.Single().Profit.Should().Be(400m, "cogs = 0 — «не посчитано»: 1000 − 2 × 300, а не прибыль = выручка");
        MeatReportBuilder.Build(Input(700m), day, day).Best.Single().Profit.Should().Be(300m);
    }

    // ------------------------------------------------------------------ 2026-12-23: фото владельца — «Все категории» = верхние плитки «Аналитики»

    [Fact]
    public void AllCategories_TakeServerReport_NotSumOfCategories()
    {
        // плитки окна 22.12: выручка 187 714,85, чеки 105, валовая 50 851,95; сумма категорий — себестоимость 154 654, чеков 143
        var server = CategoryAnalyticsData.ParseServerFigures(J("""{"cards":{"revenue":"187714.85","gross_profit":"50851.95","transactions":105}}"""), null)!;
        var categories = new CategoryAnalyticsData.Totals(187715m, 154654m, 300, 143, 1.0, CostApprox: true);

        var all = CategoryAnalyticsData.WithServer(categories, server);

        all.Revenue.Should().Be(187714.85m);
        all.Cost.Should().Be(136862.90m, "себестоимость = выручка − валовая сервера");
        all.Gross.Should().Be(50851.95m);
        all.Receipts.Should().Be(105, "чеки — как плитка «Чеки», без повторов по категориям");
        all.CostApprox.Should().BeFalse();
        all.CostComplete.Should().BeTrue();
        all.FromServerReport.Should().BeTrue();
        all.Qty.Should().Be(300, "штук сервер в карточках не даёт — по категориям");
    }

    [Fact]
    public void AllCategories_PnlFallback_AndApproxWhenNoReport()
    {
        // нет прибыли во вкладке «Продажи» — отчёт прибылей: выручка − cogs; чеки — всё равно из «Продаж»
        var f = CategoryAnalyticsData.ParseServerFigures(J("""{"cards":{"revenue":1000,"transactions":7}}"""), J("""{"revenue":1000,"cogs":600}"""))!;
        f.Gross.Should().Be(400m);
        f.Receipts.Should().Be(7);
        // без права на закупку прибыль null в обоих — итогов нет
        CategoryAnalyticsData.ParseServerFigures(J("""{"cards":{"revenue":1000,"gross_profit":null}}"""), J("""{"revenue":1000,"gross_profit":null,"cogs":null}""")).Should().BeNull();

        var categories = new CategoryAnalyticsData.Totals(1000m, 700m, 10, 9, 1.0);
        var fallback = CategoryAnalyticsData.WithServer(categories, null);
        fallback.Cost.Should().Be(700m, "отчёт не ответил — как раньше");
        fallback.CostApprox.Should().BeTrue("но с «≈»");
        fallback.FromServerReport.Should().BeFalse();
    }

    [Fact]
    public void SelectedCategories_ReconcileLine_ShowsSumReportAndDifference_AndRepeatedReceipts()
    {
        var d = new CategoryAnalyticsData
        {
            SelectedIds = ["c1", "c2"],
            CategoriesGross = 33061m,
            ReportGross = 50851.95m,
            ReceiptsMayRepeat = true,
        };
        d.GrossDifference.Should().Be(33061m - 50851.95m);
        var lines = d.ReconcileLines();
        lines.Should().HaveCount(2);
        lines[0].Should().Contain(MoneyText.Som(33061m)).And.Contain(MoneyText.Som(50851.95m)).And.Contain(MoneyText.Som(33061m - 50851.95m));
        lines[1].Should().StartWith("≈");

        // совпало до сома и чеки одной категории — пояснять нечего
        new CategoryAnalyticsData { SelectedIds = ["c1"], CategoriesGross = 100m, ReportGross = 100.4m }.ReconcileLines().Should().BeEmpty();
        // «Все категории» — подпись источника
        new CategoryAnalyticsData { Current = new CategoryAnalyticsData.Totals(1m, 0m, 1, 1, 1.0, FromServerReport: true) }.ReconcileLines().Should().ContainSingle();
    }
}
