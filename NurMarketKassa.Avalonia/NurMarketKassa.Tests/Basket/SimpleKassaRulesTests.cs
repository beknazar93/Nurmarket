using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Basket;

/// <summary>2026-12-04: «Простая касса» — набор и раскладка главных кнопок, клавиши, «Моя панель» и то, что настройка по умолчанию выключена
/// и старый файл настроек не меняется.</summary>
public sealed class SimpleKassaRulesTests
{
    [Fact]
    public void Default_set_is_placed_like_the_sample()
    {
        var cells = SimpleKassaRules.Arrange(SimpleKassaRules.NormalizeButtons(null));

        // верхний ряд: пусто, «Быстрые товары», «Количество», «+»
        cells.Where(c => c.Row == 0).Select(c => (c.Id, c.Column)).Should().Equal((SimpleKassaRules.Quick, 1), (SimpleKassaRules.Quantity, 2), (SimpleKassaRules.Plus, 3));
        cells.Where(c => c.Row == 1).Select(c => c.Id).Should().Equal(SimpleKassaRules.Edit, SimpleKassaRules.Defer, SimpleKassaRules.More, SimpleKassaRules.Minus);
        cells.Where(c => c.Row == 2).Select(c => c.Id).Should().Equal(SimpleKassaRules.Universal, SimpleKassaRules.Delete, SimpleKassaRules.Pay);
        cells[^1].Should().Be(new SimpleKassaCell(SimpleKassaRules.Pay, 2, 2, 2), "«Оплата» — широкая, в правом нижнем углу");
    }

    [Theory]
    [InlineData("pay,more")]
    [InlineData("quick,qty,pay,more,delete")]
    [InlineData("more,quick,qty,plus,minus,defer,edit,pay")]
    public void Cells_never_overlap_and_stay_within_four_columns(string order)
    {
        var buttons = order.Split(',');
        var cells = SimpleKassaRules.Arrange(buttons);

        cells.Select(c => c.Id).Should().Equal(buttons, "порядок кнопок — как выбрал кассир");
        cells.Should().OnlyContain(c => c.Column >= 0 && c.Column + c.Span <= SimpleKassaRules.Columns);
        cells.SelectMany(c => Enumerable.Range(c.Column, c.Span).Select(col => (c.Row, col))).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Broken_saved_set_keeps_pay_and_more_and_drops_unknown_and_repeats()
    {
        SimpleKassaRules.NormalizeButtons(["qty", "qty", "нет-такой", "delete"]).Should().Equal("qty", "delete", "more", "pay");
        SimpleKassaRules.NormalizeButtons([]).Should().Equal(SimpleKassaRules.DefaultButtons);

        var tooMany = SimpleKassaRules.NormalizeButtons(SimpleKassaRules.AllActions.Where(a => a is not ("pay" or "more")));
        tooMany.Should().HaveCount(SimpleKassaRules.MaxButtons).And.Contain(["pay", "more"]);
        SimpleKassaRules.Arrange(tooMany).Max(c => c.Row).Should().BeLessThan(4, "не больше четырёх рядов — помещается на 1024×768");
    }

    [Fact]
    public void Keys_default_own_cleared_and_taken_by_another_button()
    {
        SimpleKassaRules.KeyFor(null, SimpleKassaRules.Quick).Should().Be("F2");
        SimpleKassaRules.KeyFor(null, SimpleKassaRules.Pay).Should().BeEmpty("«Оплата» — на действующей клавише оплаты кассы");

        var settings = new SimpleKassaSettings { Keys = new() { [SimpleKassaRules.Pay] = "F2", [SimpleKassaRules.More] = "" } };
        SimpleKassaRules.KeyFor(settings, SimpleKassaRules.Pay).Should().Be("F2");
        SimpleKassaRules.KeyFor(settings, SimpleKassaRules.Quick).Should().BeEmpty("F2 кассир отдал «Оплате»");
        SimpleKassaRules.KeyFor(settings, SimpleKassaRules.More).Should().BeEmpty("клавишу сняли");
        SimpleKassaRules.KeyFor(settings, SimpleKassaRules.Quantity).Should().Be("F3");
    }

    [Fact]
    public void Panel_keeps_only_valid_unique_items_up_to_the_limit()
    {
        var items = new List<SimpleKassaPanelItem>
        {
            new() { Kind = "product", Id = "p-1", Title = "Хлеб" },
            new() { Kind = "product", Id = "p-1", Title = "Хлеб ещё раз" },
            new() { Kind = "action", Id = "return" },
            new() { Kind = "action", Id = "нет-такой" },
            new() { Kind = "product", Id = "" },
        };
        items.AddRange(Enumerable.Range(0, 40).Select(i => new SimpleKassaPanelItem { Kind = "product", Id = "x-" + i }));

        var panel = SimpleKassaRules.NormalizePanel(items);

        panel.Take(2).Select(x => x.Id).Should().Equal("p-1", "return");
        panel.Should().HaveCount(SimpleKassaRules.MaxPanelItems);
    }

    [Fact]
    public void Old_settings_file_has_no_simple_register_and_the_field_roundtrips()
    {
        var dtoType = typeof(UserPreferences).GetNestedType("UserPreferencesDto", BindingFlags.NonPublic)!;
        var options = (JsonSerializerOptions)typeof(UserPreferences).GetField("JsonOpt", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var prop = dtoType.GetProperty("SimpleKassa")!;

        var old = JsonSerializer.Deserialize("{\"MainLayoutMode\":\"onec\"}", dtoType, options)!;
        prop.GetValue(old).Should().BeNull("в файле прежней версии поля нет — режим выключен");
        JsonSerializer.Serialize(old, dtoType, options).Should().NotContain("SimpleKassa", "пока режим не включали, в файл ничего не добавляется");

        var settings = new SimpleKassaSettings
        {
            Enabled = true, ShowKeys = true, Buttons = ["pay", "more"], Keys = new() { ["pay"] = "F9" },
            Panel = [new SimpleKassaPanelItem { Kind = "product", Id = "p-1", Title = "Хлеб" }],
        };
        var holder = Activator.CreateInstance(dtoType, true)!;
        prop.SetValue(holder, settings);
        var read = (SimpleKassaSettings)prop.GetValue(JsonSerializer.Deserialize(JsonSerializer.Serialize(holder, dtoType, options), dtoType, options))!;
        read.Should().BeEquivalentTo(settings);
    }

    [Fact]
    public void Clone_does_not_share_lists_with_the_original()
    {
        var original = new SimpleKassaSettings { Buttons = ["pay"], Keys = new() { ["pay"] = "F9" }, Panel = [new SimpleKassaPanelItem { Id = "return" }] };
        var copy = original.Clone();
        copy.Buttons!.Add("more");
        copy.Keys!["pay"] = "";
        copy.Panel![0].Id = "history";

        original.Buttons.Should().Equal("pay");
        original.Keys["pay"].Should().Be("F9");
        original.Panel[0].Id.Should().Be("return");
    }
}
