using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Meat;

/// <summary>2026-12-20 (ТЗ владельца, разделы 3, 4, 6): разбор туш сервера для выбора при продаже (вид/название, первоначальный вес, остаток <c>left</c>), проверка нехватки до оплаты
/// и цифры карточки туши (закупка за кг, расходы, прибыль). Ответы подставные, сервера нет; часть полей отсутствует — разбор не падает.</summary>
[Collection("UserPreferences")] // язык меняется — только в коллекции без параллельности
public sealed class CarcassPickShortageAndFiguresTests : IDisposable
{
    private readonly AppLanguage _savedLanguage = UserPreferences.Instance.Language;

    public CarcassPickShortageAndFiguresTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose() => UserPreferences.Instance.Language = _savedLanguage;

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static ServerCarcass C(string id, string number, decimal? left, bool open = true) => new(id, number, new DateTime(2026, 12, 1), left, ["p"], open);

    [Fact]
    public void Other_lines_of_the_same_carcass_are_counted_against_its_left_weight()
    {
        var reserved = CarcassShortage.ReservedByCarcass([("c1", 7m), ("c1", 2.5m), ("c2", 1m), (null, 4m), ("", 3m), ("c3", 0m)]);
        reserved["c1"].Should().Be(9.5m);
        reserved["c2"].Should().Be(1m);
        reserved.Should().HaveCount(2, "строки без туши и без веса не считаются");

        var effective = CarcassShortage.WithReserved([C("c1", "1", 10m), C("c2", "2", 0.5m), C("c3", "3", null)], reserved);
        effective[0].RemainingKg.Should().Be(0.5m);
        effective[1].RemainingKg.Should().Be(0m, "не уходит в минус");
        effective[2].RemainingKg.Should().BeNull("остаток неизвестен — как есть");

        // строка 3 кг на туше c1: одна она влезает (10), а вместе с другими строками (9,5 кг) — нет
        CarcassShortage.Evaluate(3m, [C("c1", "1", 10m)], C("c1", "1", 10m)).PickedShort.Should().BeFalse();
        CarcassShortage.Evaluate(3m, effective, effective[0]).PickedShort.Should().BeTrue();
        CarcassShortage.WithReserved([C("c1", "1", 10m)], null).Single().RemainingKg.Should().Be(10m);
    }

    [Fact]
    public void Pick_list_reads_label_initial_weight_and_left_from_the_full_response()
    {
        var list = ServerCarcasses.Parse(Json("""
            {"results":[{"id":"c1","number":"12","label":"Бык — Алмаз","weight":"210.5","date":"2026-12-15","status":"open","left":84.5,
                          "purchase":{"kg":210.5,"price_per_kg":450,"total":94725},"parts":[{"product":"p1"}]}]}
            """));

        var c = list.Should().ContainSingle().Subject;
        c.Number.Should().Be("12");
        c.Label.Should().Be("Бык — Алмаз");
        c.InitialKg.Should().Be(210.5m);
        c.RemainingKg.Should().Be(84.5m, "остаток — поле left");
        c.IsOpen.Should().BeTrue();
        c.ProductIds.Should().Equal("p1");
    }

    [Fact]
    public void Pick_list_takes_title_and_purchase_kg_when_the_other_names_are_missing()
    {
        var c = ServerCarcasses.Parse(Json("""[{"id":"c2","number":"7","title":"Конь — Гнедой","purchase":{"kg":300},"left":{"kg":120}}]""")).Single();

        c.Label.Should().Be("Конь — Гнедой");
        c.InitialKg.Should().Be(300m, "weight нет — берём purchase.kg");
        c.RemainingKg.Should().Be(120m, "left может быть объектом {kg}");
    }

    [Fact]
    public void Pick_list_without_optional_fields_does_not_fail_and_hides_the_columns()
    {
        var c = ServerCarcasses.Parse(Json("""[{"id":"c3","number":"9"}]""")).Single();

        c.Label.Should().BeNull();
        c.InitialKg.Should().BeNull("сервер вес не прислал — колонку не показываем");
        c.RemainingKg.Should().BeNull();
    }

    [Fact]
    public void Sold_status_means_the_carcass_is_not_offered()
    {
        ServerCarcasses.Parse(Json("""[{"id":"c4","number":"1","status":"sold","left":0}]""")).Single().IsOpen.Should().BeFalse();
    }

    [Fact]
    public void Shortage_warns_when_the_line_is_heavier_than_the_chosen_carcass()
    {
        var picked = C("a", "12", 3m);
        var result = CarcassShortage.Evaluate(5m, [picked, C("b", "13", 20m)], picked);

        result.PickedShort.Should().BeTrue();
        result.PickedLeftKg.Should().Be(3m);
        result.AllShort.Should().BeFalse("на другой туше хватает");
        CarcassShortage.PickedShortText("12", 3m).Should().Be("На туше №12 осталось 3 кг");
    }

    [Fact]
    public void Shortage_is_quiet_when_there_is_enough_or_the_left_is_unknown_or_the_line_is_empty()
    {
        var enough = C("a", "1", 5m);
        CarcassShortage.Evaluate(5m, [enough], enough).PickedShort.Should().BeFalse("ровно столько, сколько нужно — хватает");
        var unknown = C("b", "2", null);
        var res = CarcassShortage.Evaluate(50m, [unknown], unknown);
        res.PickedShort.Should().BeFalse("остаток неизвестен — не гадаем");
        res.AllShort.Should().BeFalse();
        CarcassShortage.Evaluate(0m, [enough], enough).PickedShort.Should().BeFalse();
    }

    [Fact]
    public void Shortage_on_all_open_carcasses_is_a_soft_warning_and_closed_ones_do_not_count()
    {
        var open1 = C("a", "1", 2m);
        var open2 = C("b", "2", 1.5m);
        var closed = C("c", "3", 100m, open: false);
        var result = CarcassShortage.Evaluate(5m, [open1, open2, closed], null);

        result.AllShort.Should().BeTrue("2 + 1,5 меньше 5; закрытая туша не в счёт");
        result.TotalLeftKg.Should().Be(3.5m);
        result.PickedShort.Should().BeFalse("тушу не выбирали (Авто)");
        CarcassShortage.AllShortText(5m, 3.5m).Should().Contain("5 кг").And.Contain("3,5 кг").And.Contain("Продажа может не пройти").And.NotContain("Сервер"); // 2026-12-22 (аудит №2, Д-2): без «сервер»
        CarcassShortage.Evaluate(3.5m, [open1, open2], null).AllShort.Should().BeFalse("ровно столько, сколько осталось");
    }

    [Fact]
    public void Card_figures_read_price_per_kg_expenses_and_profit_from_the_server_only()
    {
        var f = MeatCarcassParser.Parse(Json("""
            [{"id":"c1","number":"12","label":"Бык — Алмаз","status":"open","date":"2026-12-15",
              "purchase":{"kg":210,"price_per_kg":450,"total":94500},"sold":{"kg":100,"revenue":70000,"cost":45000},"left":110,
              "loss":{"kg":5,"cost":2250,"percent":2.4},"expenses_total":3000,"profit":19750}]
            """)).Single();

        f.Label.Should().Be("Бык — Алмаз");
        f.WeightKg.Should().Be(210m);
        f.PricePerKg.Should().Be(450m);
        f.PurchaseSum.Should().Be(94500m);
        f.SoldKg.Should().Be(100m);
        f.SoldRevenue.Should().Be(70000m);
        f.SoldCost.Should().Be(45000m);
        f.LeftKg.Should().Be(110m);
        f.LossKg.Should().Be(5m);
        f.ExpensesTotal.Should().Be(3000m);
        f.Profit.Should().Be(19750m, "прибыль — как прислал сервер, касса её не считает");
        f.Title.Should().Be("12 · Бык — Алмаз");
    }

    [Fact]
    public void Card_figures_with_missing_fields_stay_null_and_money_is_hidden_without_the_purchase_right()
    {
        var all = MeatCarcassParser.Parse(Json("""
            [{"id":"c1","number":"12","purchase":{"kg":210,"price_per_kg":450,"total":94500},"sold":{"kg":100,"revenue":70000,"cost":45000},"left":110,"expenses_total":3000,"profit":19750},
             {"id":"c2","number":"13"}]
            """));
        all[1].WeightKg.Should().BeNull();
        all[1].PricePerKg.Should().BeNull();
        all[1].ExpensesTotal.Should().BeNull();
        all[1].Profit.Should().BeNull();

        var day = new DateTime(2026, 12, 20);
        var shown = MeatReportBuilder.BuildCarcasses(all, day, day, canSeePurchase: false)!.Rows.First(r => r.Id == "c1");
        shown.SoldKg.Should().Be(100m, "килограммы и выручка остаются");
        shown.SoldRevenue.Should().Be(70000m);
        shown.PurchaseSum.Should().BeNull();
        shown.PricePerKg.Should().BeNull();
        shown.SoldCost.Should().BeNull();
        shown.ExpensesTotal.Should().BeNull();
        shown.Profit.Should().BeNull();
    }
}
