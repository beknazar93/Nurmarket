using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Meat;

/// <summary>2026-12-20 (ТЗ «Мясной отдел», М2 и М3): кнопки суммы (сумма → вес, «чек ровно на сумму» не нарушен) и полоса «Окупаемость» (права, нет данных).
/// Меняют общие настройки (признак сервера «точная сумма строки», шаг весов, настройки модуля) — идут в одной коллекции, значения возвращают.</summary>
[Collection("MeatCounter")]
public sealed class MeatPaybackAndPresetsTests : IDisposable
{
    private readonly Func<bool> _savedEnabled = WeighedAmount.Enabled;
    private readonly Func<decimal> _savedStep = QuantityRules.WeightStep;
    private readonly Func<bool> _savedFloor = QuantityRules.WeightLineFloorEnabled;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-meat-pb-" + Guid.NewGuid().ToString("N"));

    public MeatPaybackAndPresetsTests()
    {
        Directory.CreateDirectory(_dir);
        MeatCounterSettings.ResetForTests();
        MeatCounterSettings.DirOverride = _dir;
        MeatCounterSettings.CompanyIdOverride = "pb";
        WeighedAmount.Enabled = () => true;
        QuantityRules.WeightStep = () => 0.001m;
        QuantityRules.WeightLineFloorEnabled = () => true;
    }

    public void Dispose()
    {
        WeighedAmount.Enabled = _savedEnabled;
        QuantityRules.WeightStep = _savedStep;
        QuantityRules.WeightLineFloorEnabled = _savedFloor;
        MeatCounterSettings.ResetForTests();
        MeatCounterFeature.ResetForTests();
        MeatPaybackFeed.ResetForTests();
        MeatCarcassSource.LoadOverride = null;
        ServerCarcasses.ResetForTests();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ── М2: сумма → вес ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(100, 650)]
    [InlineData(300, 650)]
    [InlineData(500, 1100)]
    [InlineData(1000, 1100)]
    [InlineData(2000, 870)]
    public void Preset_amount_turns_into_weight_and_receipt_is_exactly_the_sum(int amount, int pricePerKg)
    {
        var plan = WeighedAmount.Plan(amount, pricePerKg);

        plan.Should().NotBeNull();
        plan!.Kg.Should().Be(Math.Round((decimal)amount / pricePerKg, 3, MidpointRounding.AwayFromZero)); // вес до грамма
        plan.ExactLine.Should().BeTrue("сервер принимает точную сумму строки — чек ровно на названную сумму (решение 26.11)");
        plan.LineTotal.Should().Be(amount);
    }

    [Theory]
    [InlineData(100, 650)]
    [InlineData(1000, 1100)]
    public void Without_server_flag_the_receipt_is_within_one_weight_step_of_the_sum(int amount, int pricePerKg)
    {
        WeighedAmount.Enabled = () => false;

        var plan = WeighedAmount.Plan(amount, pricePerKg);

        plan!.ExactLine.Should().BeFalse();
        // 2026-12-20: без признака сервера кнопка суммы — как набор цифрами: вес округлён до шага 0,001 кг, чек отличается от суммы не больше чем на цену одного шага (честная подсказка «в чеке: …»)
        plan.LineTotal.Should().BeInRange(amount - pricePerKg / 1000m, amount + pricePerKg / 1000m, "без точной суммы чек отличается от названной не больше чем на шаг веса");
    }

    [Fact]
    public void Presets_are_shown_only_when_the_module_is_on_and_come_from_settings()
    {
        MeatCounterFeature.ForTests = false;
        MeatCounterSettings.ActiveAmountPresets.Should().BeEmpty("без модуля окно «Взвесить» как раньше");

        MeatCounterFeature.ForTests = true;
        MeatCounterSettings.ActiveAmountPresets.Should().Equal(100m, 300m, 500m, 1000m, 2000m);

        MeatCounterSettings.Update(d => d.AmountPresets = MeatCounterSettings.ParsePresets("150 250 700", false, MeatCounterSettings.MaxAmountPreset)).Should().BeNull();
        MeatCounterSettings.ActiveAmountPresets.Should().Equal(150m, 250m, 700m);
    }

    // ── М3: «Окупаемость» ────────────────────────────────────────────────────────────────

    private static MeatCarcassFigures Carcass(string id, bool open = true, decimal? left = 20m, decimal? purchase = 10_000m, decimal? soldKg = 15m, decimal? soldRevenue = 6_000m, decimal? expenses = null) =>
        new(id, id, "", null, open, 40m, purchase, soldKg, soldRevenue, 4_000m, left, null, null, null, null, [], expenses);

    [Fact]
    public void Owner_sees_kg_purchase_and_sold_with_the_ratio()
    {
        var state = MeatPayback.Compute(new[] { Carcass("a"), Carcass("b", left: 10m, purchase: 20_000m, soldKg: 5m, soldRevenue: 9_000m) }, canSeePurchase: true);

        state.Should().NotBeNull();
        state!.LeftKg.Should().Be(30m);
        state.SoldKg.Should().Be(20m);
        state.PurchaseSum.Should().Be(30_000m);
        state.SoldRevenue.Should().Be(15_000m);
        state.HasMoney.Should().BeTrue();
        state.Ratio.Should().Be(0.5m);
        state.Percent.Should().Be(50m);
    }

    [Fact]
    public void Without_the_purchase_right_only_kilograms_are_returned()
    {
        var state = MeatPayback.Compute(new[] { Carcass("a") }, canSeePurchase: false);

        state.Should().NotBeNull();
        state!.PurchaseSum.Should().BeNull();
        state.SoldRevenue.Should().BeNull();
        state.HasMoney.Should().BeFalse();
        state.LeftKg.Should().Be(20m);
        state.SoldKg.Should().Be(15m);
    }

    [Fact]
    public void No_data_from_the_server_hides_the_strip()
    {
        MeatPayback.Compute(null, true).Should().BeNull();
        MeatPayback.Compute(Array.Empty<MeatCarcassFigures>(), true).Should().BeNull();
        MeatPayback.Compute(new[] { Carcass("closed", open: false) }, true).Should().BeNull("закрытые туши в полосе не нужны");
        MeatPayback.Compute(new[] { Carcass("nosales", soldKg: null, soldRevenue: null) }, true).Should().BeNull("сервер не прислал продажи — полосы нет");
    }

    [Fact]
    public void Only_carcasses_with_both_purchase_and_sales_enter_the_money_ratio()
    {
        var state = MeatPayback.Compute(new[] { Carcass("a"), Carcass("nocost", purchase: null, soldRevenue: 99_000m) }, canSeePurchase: true);

        state!.PurchaseSum.Should().Be(10_000m);
        state.SoldRevenue.Should().Be(6_000m, "туша без закупки не искажает долю Y/X");
        state.Ratio.Should().Be(0.6m);
    }

    [Fact]
    public void Ratio_is_capped_for_the_bar_but_percent_shows_over_one_hundred()
    {
        var state = MeatPayback.Compute(new[] { Carcass("a", purchase: 1_000m, soldRevenue: 1_500m) }, true);

        state!.Ratio.Should().Be(1m);
        state.Percent.Should().Be(150m);
    }

    // 2026-12-20: окупаемость считается от затрат (закупка + расходы туши), а не от одной закупки

    [Fact]
    public void Expenses_of_the_carcass_enter_the_cost_and_the_percent()
    {
        // закуплено 10 000 + разделка/доставка 2 000 = затраты 12 000; продано на 10 000 — это 83 %, а не «100 % — окупилась»
        var state = MeatPayback.Compute(new[] { Carcass("a", soldRevenue: 10_000m, expenses: 2_000m) }, canSeePurchase: true);

        state!.ExpensesSum.Should().Be(2_000m);
        state.ExpensesKnown.Should().BeTrue();
        state.TotalCost.Should().Be(12_000m);
        state.Percent.Should().Be(83m);
        state.Ratio.Should().BeApproximately(0.8333m, 0.0001m);
    }

    [Fact]
    public void Carcass_in_the_red_never_shows_one_hundred_percent()
    {
        var state = MeatPayback.Compute(new[] { Carcass("a", purchase: 10_000m, soldRevenue: 10_000m, expenses: 3_000m) }, true);

        state!.Percent.Should().BeLessThan(100m);
        state.Ratio.Should().BeLessThan(1m);
    }

    [Fact]
    public void Missing_expenses_are_marked_as_unknown_and_the_ratio_stays_by_purchase()
    {
        var state = MeatPayback.Compute(new[] { Carcass("a"), Carcass("b", expenses: 500m) }, canSeePurchase: true);

        state!.ExpensesKnown.Should().BeFalse("у туши «a» сервер расходы не прислал — подпись «без учёта расходов»");
        state.ExpensesSum.Should().Be(500m);
        MeatPayback.Compute(new[] { Carcass("a", expenses: 0m) }, true)!.ExpensesKnown.Should().BeTrue("сервер прислал 0 — это известные расходы");
        MeatPayback.Compute(new[] { Carcass("a") }, true)!.Percent.Should().Be(60m, "расходов нет — как раньше: 6 000 / 10 000");
    }

    [Fact]
    public void Parser_reads_expenses_total_profit_and_the_expenses_list()
    {
        var root = JsonDocument.Parse("""
            [{"id":"c1","number":"Т-1","purchase":10000,"sold":{"kg":15,"revenue":6000,"cost":4000},"left":20,"expenses_total":"2500.50","profit":1500},
             {"id":"c2","number":"Т-2","purchase":8000,"left":5,"expenses":[{"name":"Разделка","amount":300},{"name":"Доставка","amount":200}]},
             {"id":"c3","number":"Т-3","purchase":8000,"left":5}]
            """).RootElement;

        var list = MeatCarcassParser.Parse(root);

        list[0].ExpensesTotal.Should().Be(2500.50m);
        list[0].Profit.Should().Be(1500m);
        list[1].ExpensesTotal.Should().Be(500m, "запасной вариант: сумма списка expenses");
        list[2].ExpensesTotal.Should().BeNull("сервер расходы не прислал");
    }

    [Fact]
    public void Invalidate_makes_the_next_refresh_reload_without_waiting_for_the_ttl()
    {
        MeatCounterFeature.ForTests = true;
        ServerCarcasses.ModuleOverrideForTests = true;
        var calls = 0;
        MeatCarcassSource.LoadOverride = _ =>
        {
            calls++;
            return Task.FromResult(JsonDocument.Parse("[{\"id\":\"n1\",\"number\":\"Новая\",\"left\":7,\"sold\":{\"kg\":3,\"revenue\":900}}]").RootElement);
        };
        MeatPaybackFeed.SetForTests(new[] { Carcass("old") });

        MeatPaybackFeed.RefreshAsync().GetAwaiter().GetResult();
        calls.Should().Be(0, "цифры свежие (3 минуты) — сервер не спрашиваем");

        MeatPaybackFeed.Invalidate(); // оплачен чек
        MeatPaybackFeed.RefreshAsync().GetAwaiter().GetResult();

        calls.Should().Be(1);
        MeatPaybackFeed.Cached!.Single().Id.Should().Be("n1");
    }

    [Fact]
    public void Feed_is_empty_without_the_module_and_returns_set_figures_otherwise()
    {
        MeatCounterFeature.ForTests = false;
        MeatPaybackFeed.RefreshAsync(force: true).GetAwaiter().GetResult();
        MeatPaybackFeed.Cached.Should().BeNull();

        MeatPaybackFeed.SetForTests(new[] { Carcass("a") });
        MeatPaybackFeed.Cached.Should().HaveCount(1);
    }
}
