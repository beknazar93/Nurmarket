using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-19 (ТЗ «ИИ-закупщик», тесты приёмки 8.1–8.8 и 8.16 с точными числами из ТЗ): ядро расчёта ProcurementPlanner. Время фиксировано (19.12.2026, 15:00) —
/// расчёт не зависит от дня запуска. Без сети и боевых данных.</summary>
[Collection("UserPreferences")]
public sealed class ProcurementPlannerTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 15, 0, 0);

    private static DateTime DayUtc(int daysBack, int hour = 12) => Now.Date.AddDays(-daysBack).AddHours(hour).ToUniversalTime();

    private static List<PlannerSale> Daily(string id, double qty, int fromBack, int toBack)
    {
        var list = new List<PlannerSale>();
        for (var d = fromBack; d <= toBack; d++)
            list.Add(new PlannerSale(id, qty, DayUtc(d)));
        return list;
    }

    private static ProcurementSettings Settings(double safetyDays = 2)
    {
        var s = new ProcurementSettings { SafetyDays = safetyDays };
        s.Normalize();
        return s;
    }

    private static ProcurementContext Ctx(IReadOnlyList<PlannerSale> sales, ProcurementSettings s, IReadOnlyDictionary<string, double>? inTransit = null, IReadOnlyList<PlannerReceipt>? receipts = null) =>
        new(Now, sales, receipts ?? Array.Empty<PlannerReceipt>(), inTransit ?? new Dictionary<string, double>(), s);

    private static ProcurementSupplier Sup(int lead = 2, int every = 7, double min = 0) => new("s1", "Ата-Тех", lead, every, min);

    private static ProcurementProduct Prod(string id = "p1", double stock = 10, double price = 100, bool weighted = false, PlannerOrderRule? rule = null,
        ProcurementShelfLife? shelf = null, double minCard = 0, string? cls = null) =>
        new(id, "Товар " + id, weighted ? "кг" : "шт", weighted, stock, price, MinQuantity: minCard, Rule: rule, ShelfLife: shelf, AbcXyzClass: cls);

    private static ProcurementSupplierPlan Plan(ProcurementContext ctx, ProcurementSupplier sup, params ProcurementProduct[] products) =>
        ProcurementPlanner.PlanSupplier(ctx, new ProcurementSupplierInput(sup, products));

    // ───────────── 8.1 база ─────────────

    [Fact]
    public void T8_1_Base_28days_84sold_gives_24_with_pack_12()
    {
        var ctx = Ctx(Daily("p1", 3, 0, 27), Settings());
        var plan = Plan(ctx, Sup(2, 7), Prod(stock: 10, rule: new PlannerOrderRule(12, 0)));
        var line = plan.Lines.Should().ContainSingle().Subject;
        line.PerDay.Should().BeApproximately(3.0, 1e-9);
        line.RawNeed.Should().BeApproximately(23, 1e-9, "3×9 + 6 − 10 − 0");
        line.Explanation.Demand.Should().BeApproximately(33, 1e-9);
        line.Qty.Should().Be(24);
        line.Sum.Should().Be(2400);
        line.Explanation.Text.Should().Contain("= 33").And.Contain("Упаковка 12 → 24");
    }

    // ───────────── 8.2 потерянный спрос ─────────────

    [Fact]
    public void T8_2_LostDemand_60sold_8_stockout_days_gives_d3_and_24()
    {
        // 15 продаж по 4 шт (дни 0..9 и 20..24 назад = 60 шт); приход 50 шт 11 дней назад; остаток 10 → ровно 8 дней (12..19 назад) без остатка и без продаж.
        // Продаж-строк меньше 20 — веса дней недели равны 1 (расчёт не зависит от дня запуска).
        var sales = Daily("p1", 4, 0, 9).Concat(Daily("p1", 4, 20, 24)).ToList();
        var receipts = new[] { new PlannerReceipt("p1", 50, DayUtc(11)) };
        PlannerV2Math.StockoutDays(10, sales, receipts, Now, 28, null).Should().Be(8);
        var ctx = Ctx(sales, Settings(), receipts: receipts);
        var line = Plan(ctx, Sup(2, 7), Prod(stock: 10, rule: new PlannerOrderRule(12, 0))).Lines.Should().ContainSingle().Subject;
        line.PerDay.Should().BeApproximately(3.0, 1e-9, "60 / (28 − 8) = 3,0 (не больше 1,5 × 2,14)");
        line.Explanation.StockoutDays.Should().Be(8);
        line.Qty.Should().Be(24);
    }

    // ───────────── 8.3 в пути ─────────────

    [Fact]
    public void T8_3_InTransit_12_gives_11_rounded_to_pack_12()
    {
        var ctx = Ctx(Daily("p1", 3, 0, 27), Settings(), new Dictionary<string, double> { ["p1"] = 12 });
        var line = Plan(ctx, Sup(2, 7), Prod(stock: 10, rule: new PlannerOrderRule(12, 0))).Lines.Should().ContainSingle().Subject;
        line.RawNeed.Should().BeApproximately(11, 1e-9, "33 − 10 − 12");
        line.InTransit.Should().Be(12);
        line.Qty.Should().Be(12);
    }

    [Fact]
    public void InTransit_counts_only_sent_orders_left_and_not_cancelled_or_draft()
    {
        PurchaseOrder Order(string status, double qty, double received) => new()
        {
            Id = Guid.NewGuid().ToString("N"), Status = status,
            Lines = { new PurchaseOrderLine { ProductId = "p1", Qty = qty, ReceivedQty = received } },
        };
        var map = ProcurementPlanner.InTransit(new[]
        {
            Order("sent", 24, 20),        // принят частично: едет 4
            Order("sent", 10, 0),         // едет 10
            Order("draft", 100, 0),       // черновик не едет
            Order("cancelled", 50, 0),    // отменён — снято
            Order("sent", 5, 5),          // принят полностью
        });
        map["p1"].Should().Be(14);
    }

    // ───────────── 8.4 скоропорт ─────────────

    [Fact]
    public void T8_4_Perishable_milk_cap_35_pack6_rounds_down_to_30_and_hint_every_3_days()
    {
        var ctx = Ctx(Daily("p1", 10, 0, 27), Settings(safetyDays: 1));
        var milk = Prod(stock: 15, rule: new PlannerOrderRule(6, 0), shelf: new ProcurementShelfLife(5));
        var line = Plan(ctx, Sup(lead: 1, every: 7), milk).Lines.Should().ContainSingle().Subject;
        line.RawNeed.Should().BeApproximately(75, 1e-9, "без потолка: 10×8 + 10 − 15");
        line.ShelfMax.Should().BeApproximately(35, 1e-9, "Max = 10×(5−1) − (15 − 10×1)");
        line.Qty.Should().Be(30, "36 > 35 — округляем вниз до упаковки");
        line.OrderEveryHintDays.Should().Be(3, "S=5 < C+L=8 → каждые max(1, 5−1−1) = 3 дня");
        line.Notes.Should().HaveFlag(ProcurementNotes.Perishable).And.HaveFlag(ProcurementNotes.ShelfCapped).And.HaveFlag(ProcurementNotes.PackRoundedDown);
    }

    [Fact]
    public void Perishable_cap_without_pack_rounds_down_and_expiring_batches_are_not_counted()
    {
        var ctx = Ctx(Daily("p1", 10, 0, 27), Settings(safetyDays: 1));
        // 4 шт истекают до приезда: остаток к расчёту 15 − 4 = 11; R = 11 − 10 = 1; Max = 40 − 1 = 39
        var milk = Prod(stock: 15, shelf: new ProcurementShelfLife(5, true, 4));
        var line = Plan(ctx, Sup(lead: 1, every: 7), milk).Lines.Should().ContainSingle().Subject;
        line.ShelfMax.Should().BeApproximately(39, 1e-9);
        line.Qty.Should().Be(39);
        line.Notes.Should().HaveFlag(ProcurementNotes.ShelfLifeEstimate);
    }

    // ───────────── 8.5 мин. сумма ─────────────

    private static List<PlannerSale> SalesFor(params (string Id, double PerDay)[] items) =>
        items.SelectMany(i => Daily(i.Id, i.PerDay, 0, 27)).ToList();

    [Fact]
    public void T8_5a_MinSum_10000_order_7400_adds_two_products_up_to_10200()
    {
        var sales = SalesFor(("base", 5), ("c1", 1), ("c2", 2), ("c3", 1), ("far", 1));
        var ctx = Ctx(sales, Settings());
        var plan = Plan(ctx, Sup(2, 7, min: 10000),
            Prod("base", stock: 18, price: 200),   // 5×11 − 18 = 37 шт × 200 = 7 400
            Prod("c1", stock: 11, price: 200),     // хватит на 11 дн. → +7 шт на ещё один интервал = 1 400
            Prod("c2", stock: 22, price: 100),     // хватит на 11 дн. → +14 шт = 1 400
            Prod("c3", stock: 13, price: 200),     // кончится через 13 дн. — не понадобится: уже 10 200
            Prod("far", stock: 40, price: 100));   // 40 дней — вне C + 7 = 14
        plan.Total.Should().Be(7400);
        plan.Lines.Should().ContainSingle().Which.Qty.Should().Be(37);
        plan.MinSum.Kind.Should().Be(ProcurementMinSumKind.Fill);
        plan.MinSum.AddLines.Select(l => l.Product.Id).Should().BeEquivalentTo(new[] { "c1", "c2" }, o => o.WithStrictOrdering());
        plan.MinSum.AddLines.Should().OnlyContain(l => l.AddedForMinSum);
        plan.MinSum.TotalWithFill.Should().Be(10200);
        plan.MinSum.Shortfall.Should().Be(2600);
        ProcurementPlanner.Resolve(plan, ProcurementMinSumChoice.Fill).Should().HaveCount(3);
        ProcurementPlanner.Resolve(plan, ProcurementMinSumChoice.AsIs).Should().HaveCount(1, "«в» — как есть");
        ProcurementPlanner.Resolve(plan, ProcurementMinSumChoice.Wait).Should().BeEmpty("«б» — подождать");
    }

    [Fact]
    public void T8_5b_MinSum_nothing_to_add_and_no_critical_suggests_wait_4_days()
    {
        var ctx = Ctx(SalesFor(("only", 1)), Settings());
        var plan = Plan(ctx, Sup(2, 7, min: 10000), Prod("only", stock: 4, price: 100)); // хватит на 4 дня, L = 2 → не критично
        plan.Lines.Should().ContainSingle();
        plan.CriticalCount.Should().Be(0);
        plan.MinSum.Kind.Should().Be(ProcurementMinSumKind.Wait);
        plan.MinSum.WaitDays.Should().Be(4, "«Подождать: ближайший кончится через 4 дн.»");
        plan.MinSum.NextCheckDate.Should().Be(Now.Date.AddDays(2), "когда останется срок поставки (4 − 2)");
    }

    [Fact]
    public void MinSum_critical_line_and_nothing_to_add_orders_as_is()
    {
        var ctx = Ctx(SalesFor(("only", 5)), Settings());
        var plan = Plan(ctx, Sup(2, 7, min: 10000), Prod("only", stock: 5, price: 100)); // хватит на 1 день ≤ L → критично
        plan.CriticalCount.Should().Be(1);
        plan.MinSum.Kind.Should().Be(ProcurementMinSumKind.AsIs);
    }

    [Fact]
    public void MinSum_reached_means_no_offer()
    {
        var ctx = Ctx(SalesFor(("only", 5)), Settings());
        var plan = Plan(ctx, Sup(2, 7, min: 100), Prod("only", stock: 0, price: 100));
        plan.MinSum.Kind.Should().Be(ProcurementMinSumKind.None);
    }

    // ───────────── 8.6 весовой ─────────────

    [Fact]
    public void T8_6_Weighted_d235_need_705_pack5_gives_10_and_without_pack_7050()
    {
        var ctx = Ctx(Daily("w", 2.35, 0, 27), Settings(safetyDays: 0));
        var sup = Sup(lead: 1, every: 2);
        var withPack = Plan(ctx, sup, Prod("w", stock: 0, weighted: true, rule: new PlannerOrderRule(5, 0)));
        withPack.Lines.Should().ContainSingle().Which.Qty.Should().Be(10);
        var noPack = Plan(ctx, sup, Prod("w", stock: 0, weighted: true));
        var line = noPack.Lines.Should().ContainSingle().Subject;
        line.PerDay.Should().BeApproximately(2.35, 1e-9);
        line.Qty.Should().Be(7.050);
    }

    // ───────────── 8.7 редкий ─────────────

    [Fact]
    public void T8_7_Rare_item_3_sale_days_of_28_uses_TSB_not_average()
    {
        var sales = new List<PlannerSale> { new("r", 4, DayUtc(2)), new("r", 6, DayUtc(9)), new("r", 5, DayUtc(20)) };
        var ctx = Ctx(sales, Settings());
        var line = Plan(ctx, Sup(2, 7), Prod("r", stock: 0)).Lines.Should().ContainSingle().Subject;
        var tsb = PlannerV2Math.Tsb(PlannerV2Math.DailySeries(sales, Now, 56, null));
        line.PerDay.Should().BeApproximately(tsb, 1e-12);
        line.PerDay.Should().NotBeApproximately(15.0 / 28, 1e-6, "не средняя 15/28");
        line.Notes.Should().HaveFlag(ProcurementNotes.Rare);
    }

    // ───────────── 8.8 нет продаж ─────────────

    [Fact]
    public void T8_8_No_sales_30_days_not_ordered_but_card_minimum_5_with_stock_2_gives_3()
    {
        var ctx = Ctx(Array.Empty<PlannerSale>(), Settings());
        var plan = Plan(ctx, Sup(2, 7), Prod("a", stock: 2, minCard: 5), Prod("b", stock: 2), Prod("c", stock: 9, minCard: 5));
        var line = plan.Lines.Should().ContainSingle("b — нет продаж и минимума; c — выше минимума").Subject;
        line.Product.Id.Should().Be("a");
        line.Qty.Should().Be(3);
        line.Notes.Should().HaveFlag(ProcurementNotes.MinCard);
    }

    // ───────────── прочее по ТЗ п. 2 ─────────────

    [Fact]
    public void Archived_and_no_price_rules()
    {
        var ctx = Ctx(SalesFor(("a", 3), ("n", 3)), Settings());
        var archived = Prod("a", stock: 0) with { Archived = true };
        var plan = Plan(ctx, Sup(2, 7), archived, Prod("n", stock: 0, price: 0));
        var line = plan.Lines.Should().ContainSingle().Subject;
        line.Product.Id.Should().Be("n");
        line.NoPrice.Should().BeTrue();
        line.Sum.Should().Be(0);
        plan.HasNoPriceLines.Should().BeTrue();
    }

    [Fact]
    public void Server_rate_used_when_local_history_under_14_days()
    {
        var sales = Daily("p1", 1, 0, 4);
        var ctx = new ProcurementContext(Now, sales, Array.Empty<PlannerReceipt>(), new Dictionary<string, double>(), Settings(), Now.AddDays(-5).ToUniversalTime());
        var product = Prod("p1", stock: 0) with { ServerPerDay = 4 };
        var line = Plan(ctx, Sup(2, 7), product).Lines.Should().ContainSingle().Subject;
        line.PerDay.Should().Be(4);
        line.Notes.Should().HaveFlag(ProcurementNotes.FromServerRate);
    }

    [Fact]
    public void Class_AX_raises_safety_stock_and_CZ_removes_it()
    {
        var ctx = Ctx(Daily("p1", 3, 0, 27), Settings());
        var ax = Plan(ctx, Sup(2, 7), Prod(stock: 0, cls: "AX")).Lines.Single();
        var cz = Plan(ctx, Sup(2, 7), Prod(stock: 0, cls: "CZ")).Lines.Single();
        ax.RawNeed.Should().BeApproximately(3 * 9 + 3 * 2 * 1.5, 1e-9);
        cz.RawNeed.Should().BeApproximately(3 * 9, 1e-9);
    }

    [Fact]
    public void Seasonality_from_last_year_applies_only_with_13_months_of_history_and_is_clamped()
    {
        // год назад: на горизонт 9 дней продажи 6 в день, до этого 28 дней по 2 → k = 3 → ограничение 2,0; сейчас 28 дней по 3
        var sales = Daily("p1", 3, 0, 27).ToList();
        for (var back = 365 - 9; back <= 365 - 1; back++)
            sales.Add(new PlannerSale("p1", 6, DayUtc(back)));
        for (var back = 365; back <= 365 + 27; back++)
            sales.Add(new PlannerSale("p1", 2, DayUtc(back)));
        sales.Add(new PlannerSale("p1", 1, DayUtc(420))); // история длиннее 13 месяцев
        var ctx = Ctx(sales, Settings());
        var line = Plan(ctx, Sup(2, 7), Prod(stock: 0, price: 10)).Lines.Single();
        line.SeasonFactor.Should().BeApproximately(2.0, 1e-9);
        line.Notes.Should().HaveFlag(ProcurementNotes.Seasonal);
        line.RawNeed.Should().BeApproximately(3 * 2.0 * 9 + 6, 1e-6);

        var shortHistory = Ctx(sales.Where(s => s.SoldAtUtc >= DayUtc(60)).ToList(), Settings());
        Plan(shortHistory, Sup(2, 7), Prod(stock: 0, price: 10)).Lines.Single().SeasonFactor.Should().Be(1);
    }

    [Fact]
    public void Manual_season_rule_multiplies_demand_for_category_on_dates()
    {
        var s = Settings();
        s.SeasonRules.Add(new SeasonRule { Category = "Школа", FromMonth = 12, FromDay = 1, ToMonth = 12, ToDay = 31, Factor = 1.5 });
        var ctx = Ctx(Daily("p1", 3, 0, 27), s);
        var school = Prod(stock: 0) with { Category = "школа" };
        var other = Prod(stock: 0) with { Category = "Овощи" };
        Plan(ctx, Sup(2, 7), school).Lines.Single().SeasonFactor.Should().BeApproximately(1.5, 1e-9);
        Plan(ctx, Sup(2, 7), other).Lines.Single().SeasonFactor.Should().Be(1);
    }

    [Fact]
    public void Plan_orders_critical_first_and_explanation_text_is_filled()
    {
        var ctx = Ctx(SalesFor(("late", 1), ("crit", 5)), Settings());
        var plan = Plan(ctx, Sup(2, 7), Prod("late", stock: 5), Prod("crit", stock: 2));
        plan.Lines.Select(l => l.Product.Id).Should().Equal("crit", "late");
        plan.CriticalCount.Should().Be(1);
        plan.Lines[0].Explanation.Text.Should().NotBeNullOrWhiteSpace().And.Contain("Есть 2");
    }

    [Fact]
    public void Large_plan_5000_products_40_suppliers_is_fast()
    {
        var sales = new List<PlannerSale>();
        var inputs = new List<ProcurementSupplierInput>();
        for (var s = 0; s < 40; s++)
        {
            var products = new List<ProcurementProduct>();
            for (var i = 0; i < 125; i++)
            {
                var id = $"p{s}-{i}";
                for (var d = 0; d < 28; d += 3)
                    sales.Add(new PlannerSale(id, 1 + i % 4, DayUtc(d)));
                products.Add(Prod(id, stock: i % 17, price: 50 + i));
            }
            inputs.Add(new ProcurementSupplierInput(new ProcurementSupplier("s" + s, "П" + s, 2, 7, 5000), products));
        }
        var ctx = Ctx(sales, Settings());
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var plans = ProcurementPlanner.Plan(ctx, inputs);
        sw.Stop();
        plans.Should().HaveCount(40);
        sw.Elapsed.TotalSeconds.Should().BeLessThan(3, "ТЗ п. 8.19: план на 5 000 товаров и 40 поставщиков ≤ 3 с");
    }

    // ───────────── 8.16 повторный сбор ─────────────

    [Fact]
    public void T8_16_Repeat_collect_does_not_overwrite_owner_edit_24_to_30()
    {
        var ctx = Ctx(Daily("p1", 3, 0, 27).Concat(Daily("p2", 2, 0, 27)).ToList(), Settings());
        var sup = Sup(2, 7);
        var plan1 = Plan(ctx, sup, Prod("p1", stock: 10, rule: new PlannerOrderRule(12, 0)), Prod("p2", stock: 0));
        var first = ProcurementDraft.Merge(null, sup, plan1.Lines, null);
        first.IsNew.Should().BeTrue();
        first.Order.Author.Should().Be(ProcurementPlanner.DraftAuthor);
        first.Order.Lines.Single(l => l.ProductId == "p1").Qty.Should().Be(24);

        // владелец поправил p1: 24 → 30
        var order = first.Order;
        order.Id = "o1";
        order.Lines.Single(l => l.ProductId == "p1").Qty = 30;
        ProcurementDraft.FindDraft(new[] { order }, "s1").Should().BeSameAs(order);

        // утренний сбор: план изменился (p1 теперь 36, p2 — 22 → стало больше)
        var ctx2 = Ctx(Daily("p1", 4, 0, 27).Concat(Daily("p2", 3, 0, 27)).ToList(), Settings());
        var plan2 = Plan(ctx2, sup, Prod("p1", stock: 10, rule: new PlannerOrderRule(12, 0)), Prod("p2", stock: 0));
        var second = ProcurementDraft.Merge(order, sup, plan2.Lines, first.AiQty);
        second.IsNew.Should().BeFalse();
        second.Order.Lines.Single(l => l.ProductId == "p1").Qty.Should().Be(30, "правка владельца не перезаписана");
        second.KeptOwnerEdits.Should().Be(1);
        second.Order.Lines.Single(l => l.ProductId == "p2").Qty.Should().Be(plan2.Lines.Single(l => l.Product.Id == "p2").Qty, "нетронутая строка обновлена планом");
        second.Order.Lines.Should().HaveCount(2, "дубли не плодятся");
        second.AiQty["p1"].Should().Be(24, "запись агента по правленной строке остаётся прежней");

        // третий сбор — тот же результат (правка так и остаётся)
        var third = ProcurementDraft.Merge(second.Order, sup, plan2.Lines, second.AiQty);
        third.Order.Lines.Single(l => l.ProductId == "p1").Qty.Should().Be(30);
    }

    [Fact]
    public void Repeat_collect_keeps_owner_removed_and_added_lines_and_drops_unneeded_untouched()
    {
        var sup = Sup(2, 7);
        ProcurementLine L(string id, double qty) => Plan(Ctx(Daily(id, 3, 0, 27), Settings()), sup, Prod(id, stock: 0)).Lines.Single() with { Qty = qty };
        var first = ProcurementDraft.Merge(null, sup, new[] { L("a", 10), L("b", 10), L("c", 10) }, null);
        var order = first.Order;
        order.Lines.RemoveAll(l => l.ProductId == "b");                       // владелец удалил b
        order.Lines.Add(new PurchaseOrderLine { ProductId = "own", Qty = 3 }); // добавил свой товар
        var second = ProcurementDraft.Merge(order, sup, new[] { L("a", 12), L("b", 10) }, first.AiQty); // c больше не нужен
        second.Order.Lines.Select(l => l.ProductId).Should().BeEquivalentTo(new[] { "a", "own" });
        second.Order.Lines.Single(l => l.ProductId == "a").Qty.Should().Be(12);
        second.Removed.Should().Be(1);
        second.AiQty.Should().ContainKey("b", "удалённая владельцем строка не вернётся");
    }

    [Fact]
    public void DraftLedger_roundtrip_in_own_folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nm-proc-ledger-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ledger = new ProcurementDraftLedger(dir);
            ledger.Get("o1").Should().BeNull();
            ledger.Set("o1", new Dictionary<string, double> { ["p1"] = 24 });
            new ProcurementDraftLedger(dir).Get("o1")!["p1"].Should().Be(24);
            ledger.Prune(new[] { "other" });
            ledger.Get("o1").Should().BeNull();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { /* не критично */ }
        }
    }
}
