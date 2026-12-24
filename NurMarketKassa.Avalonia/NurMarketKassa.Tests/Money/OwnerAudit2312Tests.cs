using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-23 (аудит программы владельца №3): ABC по прибыли — убыточные не выбрасываются молча, cogs = 0 у проданного — «неизвестно», у строк товаров id;
/// единое правило себестоимости; сверка «Валовая − Расходы» с «Чистой»; «По категориям» — деньги из ABC по категориям сервера (#0018a) и сведение с pnl;
/// прошлый период не загрузился — без «▲ новое»; запасная выручка из pnl подписана; «Туши» — «без N туш», вес месяца «—»; «данные на ЧЧ:мм».</summary>
public sealed class OwnerAudit2312Tests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    // ------------------------------------------------------------------ п. 3: ABC по прибыли

    [Fact]
    public void KnownCogs_ZeroForSoldIsUnknown_ZeroForUnsoldStays()
    {
        OwnerReportRules.KnownCogs(0m, 3).Should().BeNull("продано, а cogs = 0 — не посчитано, а не бесплатно");
        OwnerReportRules.KnownCogs(0m, 0).Should().Be(0m);
        OwnerReportRules.KnownCogs(null, 3).Should().BeNull();
        OwnerReportRules.KnownCogs(120m, 3).Should().Be(120m);
    }

    [Fact]
    public void AbcProfit_ZeroCogs_IsNotRevenue_FallsBackToPurchaseWithApprox()
    {
        var server = new AnalyticsReportData.ServerFigures
        {
            // cogs = 0 и gross_profit = выручке: раньше прибыль = выручке без «≈»
            Products = [new("p1", "Сахар", 10, 400, 30, Cogs: 0, GrossProfit: 400)],
        };
        var profit = AnalyticsReportData.BuildServerAbcSlices(server).Single(s => s.Key == AnalyticsReportData.KeyProfit);
        profit.Rows.Single().Sum.Should().Be(100, "400 − 10 × 30 по закупке карточки");
        profit.Title.Should().Contain("≈");
    }

    [Fact]
    public void AbcProfit_ZeroCogs_NoPurchase_IsUnknown_AndCountedInHint()
    {
        var server = new AnalyticsReportData.ServerFigures
        {
            Products = [new("p1", "А", 1, 1000, 0, Cogs: 0, GrossProfit: 1000), new("p2", "Б", 1, 500, 0, Cogs: 300)],
        };
        var profit = AnalyticsReportData.BuildServerAbcSlices(server).Single(s => s.Key == AnalyticsReportData.KeyProfit);
        profit.Rows.Select(r => r.Name).Should().Equal("Б");
        profit.Hint.Should().Contain("1");
    }

    [Fact]
    public void AbcProfit_LossProducts_AreKeptAsExcludedRows_AndNamedInHint()
    {
        var server = new AnalyticsReportData.ServerFigures
        {
            Products =
            [
                new("p1", "Прибыльный", 1, 1000, 0, Cogs: 600),
                new("p2", "Убыточный", 1, 100, 0, Cogs: 250),
                new("p3", "В ноль", 1, 100, 0, Cogs: 100),
            ],
        };
        var profit = AnalyticsReportData.BuildServerAbcSlices(server).Single(s => s.Key == AnalyticsReportData.KeyProfit);
        profit.Rows.Should().ContainSingle().Which.Name.Should().Be("Прибыльный");
        profit.Excluded.Should().NotBeNull();
        profit.Excluded!.Select(r => (r.Name, r.Sum, r.Group)).Should().BeEquivalentTo(new[]
        {
            ("Убыточный", -150.0, AnalyticsReportData.ExcludedGroup),
            ("В ноль", 0.0, AnalyticsReportData.ExcludedGroup),
        });
        profit.Hint.Should().Contain("2").And.Contain(MoneyText.Som(-150m)).And.Contain(MoneyText.Som(250m), "прибыль всех товаров среза: 400 − 150 + 0");
    }

    [Fact]
    public void AbcRows_CarryProductId_CategoriesDoNot()
    {
        var server = new AnalyticsReportData.ServerFigures
        {
            Products = [new("p-1", "Одноимённый", 1, 100, 0), new("p-2", "Одноимённый", 2, 300, 0)],
            Categories = [("Бакалея", 3, 400)],
        };
        var slices = AnalyticsReportData.BuildServerAbcSlices(server);
        slices.Single(s => s.Key == AnalyticsReportData.KeyRevenue).Rows.Select(r => r.ProductId).Should().BeEquivalentTo(["p-1", "p-2"]);
        slices.Single(s => s.Key == AnalyticsReportData.KeyCategory).Rows.Single().ProductId.Should().BeNull();
    }

    [Fact]
    public void ExportPeriod_MarksLocalOnly()
    {
        AnalyticsExportService.LocalOnlyNote.Should().Contain("НЕПОЛНО");
    }

    // ------------------------------------------------------------------ п. 5: Финансы — сверка валовой и чистой

    [Fact]
    public void NetReconcile_ExplainsDifference_OnlyWhenItExists()
    {
        OwnerReportRules.NetReconcileText(1000m, 300m, 700m, 1000m).Should().BeNull("сходится");
        OwnerReportRules.NetReconcileText(1000m, 300m, null, null).Should().BeNull("чистой сервера нет");
        var text = OwnerReportRules.NetReconcileText(1000m, 300m, 850m, 1150m);
        text.Should().NotBeNull();
        text.Should().Contain(MoneyText.Som(700m)).And.Contain(MoneyText.Som(850m)).And.Contain(MoneyText.Som(150m)).And.Contain(MoneyText.Som(1150m)).And.Contain("долг");
    }

    [Fact]
    public void DataAsOf_HasTime()
    {
        OwnerReportRules.DataAsOf(new DateTime(2026, 12, 23, 9, 5, 0)).Should().Contain("09:05");
    }

    // ------------------------------------------------------------------ #0018a: «По категориям» из ABC сервера, сведение с pnl

    private const string AbcJson = """
        {"items":[
          {"id":"c1","name":"Бакалея","revenue":"10000.00","profit":"2500.00"},
          {"id":"c2","name":"Молочка","revenue":"6000.00","profit":"900.50"},
          {"id":null,"name":"Без категории","revenue":"1000.00","profit":"-100.00"}]}
        """;

    /// <summary>pnl: выручка 16 700 = 17 000 категорий + 200 «Без товара» − 500 скидок на чек; валовая 3 450,50 = 3 300,50 + 150 − 500 + 0,00.</summary>
    private const string PnlJson = """
        {"revenue":"16700.00","cogs":"13249.50","gross_profit":"2850.50",
         "breakdown":{"custom_services":{"revenue":"200.00","gross_profit":"150.00"}}}
        """;

    [Fact]
    public void AbcCategories_Parse_AndPickByIdWithNoneForNull()
    {
        var items = CategoryAnalyticsData.ParseAbcCategories(Json(AbcJson))!;
        items.Should().HaveCount(3);
        items[2].Id.Should().BeNull();
        var basis = new CategoryAnalyticsData.Totals(0m, 0m, 42, 7, 0.4, CostApprox: true);
        var t = CategoryAnalyticsData.FromAbcItems(basis, items, (id, _) => id == "c1" || id is null);
        t.Revenue.Should().Be(11000m);
        t.Gross.Should().Be(2400m);
        t.Cost.Should().Be(8600m);
        t.CostApprox.Should().BeFalse("деньги из ABC сервера — без «≈»");
        t.CostComplete.Should().BeTrue();
        t.FromAbc.Should().BeTrue();
        (t.Qty, t.Receipts).Should().Be((42.0, 7), "штуки и чеки — из tab=products");
        CategoryAnalyticsData.ParseAbcCategories(Json("""{"items":[{"id":"c1","name":"А","revenue":"1"}]}""")).Should().BeNull("без profit — запасной путь");
        CategoryAnalyticsData.ParseAbcCategories(null).Should().BeNull();
    }

    [Fact]
    public void AbcCategories_ReconcileWithPnl_ProfitPlusCustomPlusDiscounts_EqualsGross()
    {
        var items = CategoryAnalyticsData.ParseAbcCategories(Json(AbcJson))!;
        var r = CategoryAnalyticsData.Reconcile(items, Json(PnlJson))!;
        r.CategoriesProfit.Should().Be(3300.50m);
        r.CustomRevenue.Should().Be(200m);
        r.CustomProfit.Should().Be(150m);
        r.ChequeDiscounts.Should().Be(-500m, "16 700 − (17 000 + 200)");
        r.Explained.Should().Be(2950.50m);
        r.PnlGross.Should().Be(2850.50m);
        r.Difference.Should().Be(-100m);
        r.Matches.Should().BeFalse();

        var exact = CategoryAnalyticsData.Reconcile(items, Json("""{"revenue":"16700.00","gross_profit":"2950.90","breakdown":{"custom_services":{"revenue":"200.00","gross_profit":"150.00"}}}"""))!;
        exact.Matches.Should().BeTrue("разница 0,40 — копейки округления");

        var data = new CategoryAnalyticsData
        {
            Current = CategoryAnalyticsData.FromAbcItems(CategoryAnalyticsData.Totals.Empty, items, (_, _) => true),
            AbcSummary = exact,
        };
        var lines = data.ReconcileLines();
        lines.Should().Contain(l => l.Contains("Без товара") && l.Contains("Скидки на чек") && l.Contains(MoneyText.Som(-500m)) && l.Contains(MoneyText.Som(2950.90m)));
        lines.Should().Contain(l => l.Contains("Сходится"));
        lines.Should().NotContain(l => l.StartsWith("≈ Отчёт сервера магазина"));
    }

    // ------------------------------------------------------------------ п. 10: «По категориям» — прошлый период, запасная выручка pnl

    [Fact]
    public void Categories_PnlFallback_IsLabelledHonestly()
    {
        var server = CategoryAnalyticsData.ParseServerFigures(Json("""{"cards":{"revenue":"1000"}}"""), Json("""{"revenue":"1200","gross_profit":"300"}"""))!;
        server.FromPnl.Should().BeTrue();
        var totals = CategoryAnalyticsData.WithServer(CategoryAnalyticsData.Totals.Empty, server);
        totals.FromPnl.Should().BeTrue();
        var lines = new CategoryAnalyticsData { Current = totals }.ReconcileLines();
        lines.Should().ContainSingle().Which.Should().Contain("в долг");

        CategoryAnalyticsData.ParseServerFigures(Json("""{"cards":{"revenue":"1000","gross_profit":"200"}}"""), null)!.FromPnl.Should().BeFalse();
    }

    // ------------------------------------------------------------------ п. 7: «Туши» — без N туш, вес месяца

    private static MeatCarcassFigures F(string id, DateTime date, decimal? weight, decimal? revenue, decimal? profit) =>
        new(id, "ТУША-" + id, "", date, true, weight, null, null, revenue, null, null, null, null, null, profit, []);

    [Fact]
    public void CarcassBlock_CountsMissing_AndSaysWithoutN()
    {
        var block = MeatReportBuilder.BuildCarcasses([F("1", new DateTime(2026, 12, 2), 100m, 5000m, 900m), F("2", new DateTime(2026, 12, 3), null, null, 400m), F("3", new DateTime(2026, 12, 4), 50m, 2000m, null)],
            new DateTime(2026, 12, 1), new DateTime(2026, 12, 23), canSeePurchase: true)!;
        block.SoldRevenue.Should().Be(7000m);
        block.Missing(c => c.SoldRevenue).Should().Be(1);
        block.Missing(c => c.Profit).Should().Be(1);
        MeatCarcassBlock.WithoutText(1).Should().Contain("без 1 туш");
        MeatCarcassBlock.WithoutText(0).Should().BeEmpty();
    }

    [Fact]
    public void CarcassMonths_WeightUnknown_IsNull_NotZero()
    {
        MeatCarcassDetail D(string id, decimal? w) => new(F(id, new DateTime(2026, 12, 5), w, 100m, 10m), []);
        var r = MeatCarcassReportBuilder.Build([D("1", null), D("2", null)], new DateTime(2026, 12, 1), new DateTime(2026, 12, 23), canSeePurchase: true);
        r.Months.Single().WeightKg.Should().BeNull("сервер вес не отдал — «—», а не 0 кг");
        var r2 = MeatCarcassReportBuilder.Build([D("1", 120m), D("2", null)], new DateTime(2026, 12, 1), new DateTime(2026, 12, 23), canSeePurchase: true);
        r2.Months.Single().WeightKg.Should().Be(120m);
        r2.Months.Single().WeightMissing.Should().Be(1);
    }
}
