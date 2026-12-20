using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Meat;

/// <summary>2026-12-20 (ТЗ «Мясной отдел», М1/М2): основа — признак модуля, настройки и чистая логика наборов (строки корзины, «нет в продаже», суммы decimal).</summary>
[Collection("MeatCounter")]
public sealed class MeatCounterFoundationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-meat-" + Guid.NewGuid().ToString("N"));

    public MeatCounterFoundationTests()
    {
        Directory.CreateDirectory(_dir);
        MeatCounterSettings.ResetForTests();
        MeatCounterSettings.DirOverride = _dir;
        MeatCounterSettings.CompanyIdOverride = "co1";
    }

    public void Dispose()
    {
        MeatCounterSettings.ResetForTests();
        MeatCounterFeature.ResetForTests();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static MeatSet Pilaf() => new()
    {
        Name = "Для плова",
        Lines =
        {
            new MeatSetLine { ProductId = "lamb", Name = "Баранина", Quantity = 1m },
            new MeatSetLine { ProductId = "fat", Name = "Курдюк", Quantity = 0.2m },
            new MeatSetLine { ProductId = "gone", Name = "Удалённый товар", Quantity = 0.5m },
            new MeatSetLine { ProductId = "pcs", Name = "Зира", Quantity = 2m },
        },
    };

    private static readonly Dictionary<string, MeatSetProduct> Catalog = new()
    {
        ["lamb"] = new("lamb", "Баранина мякоть", 650.55m, true, 12m),
        ["fat"] = new("fat", "Курдюк", 300m, true, 0.1m),
        ["pcs"] = new("pcs", "Зира", 45m, false, 20m),
    };

    private static MeatSetProduct? Find(string id) => Catalog.GetValueOrDefault(id);

    [Fact]
    public void Feature_is_off_by_default_and_follows_override()
    {
        MeatCounterFeature.ResetForTests();
        MeatCounterFeature.ForTests = true;
        MeatCounterFeature.IsAvailable.Should().BeTrue();
        MeatCounterFeature.ForTests = false;
        MeatCounterFeature.IsAvailable.Should().BeFalse();
        ModuleIds.MeatCounter.Should().Be("meat_counter");
    }

    [Fact]
    public void Plan_gives_separate_lines_per_product_with_own_prices()
    {
        var plan = MeatSets.BuildPlan(Pilaf(), Find);

        plan.Lines.Should().HaveCount(4);
        plan.Addable.Select(l => l.ProductId).Should().Equal("lamb", "fat", "pcs");
        plan.Lines[0].UnitPrice.Should().Be(650.55m);
        plan.Lines[0].LineTotal.Should().Be(650.55m);
        plan.Lines[1].LineTotal.Should().Be(60m);
        plan.Lines[3].LineTotal.Should().Be(90m);
        plan.Total.Should().Be(800.55m);
    }

    [Fact]
    public void Missing_product_is_grey_line_and_the_rest_still_go()
    {
        var plan = MeatSets.BuildPlan(Pilaf(), Find);

        plan.MissingCount.Should().Be(1);
        var gone = plan.Lines.Single(l => l.ProductId == "gone");
        gone.Available.Should().BeFalse();
        gone.LineTotal.Should().Be(0m);
        gone.Name.Should().Be("Удалённый товар"); // имя на момент добавления сохранено
        plan.Addable.Should().NotContain(l => l.ProductId == "gone");
        plan.Addable.Should().HaveCount(3);
    }

    [Fact]
    public void Line_total_is_rounded_to_kopecks_like_weighed_line()
    {
        var set = new MeatSet { Name = "t", Lines = { new MeatSetLine { ProductId = "lamb", Quantity = 0.333m } } };
        var plan = MeatSets.BuildPlan(set, Find);

        plan.Lines[0].LineTotal.Should().Be(216.63m); // 0,333 × 650,55 = 216,63315
        plan.Total.Should().Be(216.63m);
    }

    [Fact]
    public void Edited_quantities_override_set_defaults_and_pieces_stay_whole()
    {
        var overrides = new Dictionary<int, decimal> { [0] = 1.5m, [3] = 2.6m };
        var plan = MeatSets.BuildPlan(Pilaf(), Find, overrides);

        plan.Lines[0].Quantity.Should().Be(1.5m);
        plan.Lines[0].LineTotal.Should().Be(975.83m); // 1,5 × 650,55 = 975,825 -> 975,83
        plan.Lines[3].Quantity.Should().Be(3m);       // штучный — целое
        plan.Lines[3].LineTotal.Should().Be(135m);
    }

    [Fact]
    public void Short_of_stock_is_flagged_but_line_is_kept()
    {
        var plan = MeatSets.BuildPlan(Pilaf(), Find);

        plan.Lines.Single(l => l.ProductId == "fat").ShortOfStock.Should().BeTrue(); // остаток 0,1 < 0,2
        plan.Lines.Single(l => l.ProductId == "lamb").ShortOfStock.Should().BeFalse();
    }

    [Theory]
    [InlineData(1.0, true, 1, 1.1)]
    [InlineData(0.1, true, -1, 0.1)]   // ниже шага не опускаемся
    [InlineData(2.0, false, 1, 3.0)]
    [InlineData(1.0, false, -1, 1.0)]
    [InlineData(998.95, true, 1, 999.0)]
    public void Nudge_moves_by_step_and_stays_in_range(double from, bool weighed, int dir, double expected) =>
        MeatSets.Nudge((decimal)from, weighed, dir).Should().Be((decimal)expected);

    [Fact]
    public void Sets_roundtrip_through_company_file_and_notify()
    {
        var changed = 0;
        MeatSets.Changed += () => changed++;
        try
        {
            MeatSets.Save(new[] { Pilaf() }).Should().BeNull();
            MeatSets.FilePath.Should().EndWith("meat-sets.co1.json");
            var back = MeatSets.Load();
            back.Should().HaveCount(1);
            back[0].Name.Should().Be("Для плова");
            back[0].Lines.Should().HaveCount(4);
            back[0].Lines[1].Quantity.Should().Be(0.2m);
            changed.Should().Be(1);

            MeatCounterSettings.CompanyIdOverride = "co2";
            MeatSets.Load().Should().BeEmpty(); // у другой компании свои наборы
        }
        finally
        {
            MeatSets.ResetChangedForTests();
        }
    }

    [Fact]
    public void Parse_repairs_garbage_and_limits_are_checked()
    {
        var parsed = MeatSets.Parse("[{\"name\":\"  \",\"lines\":[]},{\"name\":\"Суп\",\"lines\":[{\"productId\":\"a\",\"quantity\":-5},{\"productId\":\"\"},{\"productId\":\"b\",\"quantity\":5000}]}]")!;
        parsed.Should().HaveCount(1);
        parsed[0].Lines.Should().HaveCount(2);
        parsed[0].Lines[0].Quantity.Should().Be(0.001m);
        parsed[0].Lines[1].Quantity.Should().Be(999m);
        MeatSets.Parse("not json").Should().BeNull();

        var tooMany = Enumerable.Range(0, MeatSets.MaxSets + 1).Select(i => new MeatSet { Name = "n" + i }).ToList();
        MeatSets.Validate(tooMany).Should().NotBeNull();
        MeatSets.Validate(new[] { Pilaf() }).Should().BeNull();
    }

    [Fact]
    public void Settings_default_presets_and_normalization()
    {
        MeatCounterSettings.AmountPresets.Should().Equal(100m, 300m, 500m, 1000m, 2000m);
        MeatCounterSettings.ParsePresets("2000, 100 100 300 0 -5 abc 500 1000 700 800", false, 100_000m)
            .Should().Equal(100m, 300m, 500m, 700m, 800m, 1000m); // не больше 6, по возрастанию, без повторов и мусора
        MeatCounterSettings.ParsePresets("0,5 1 0,25", true, 1000m).Should().Equal(0.25m, 0.5m, 1m);
    }

    [Fact]
    public void Settings_persist_and_raise_changed_and_empty_list_falls_back_to_defaults()
    {
        var changed = 0;
        MeatCounterSettings.Changed += () => changed++;

        MeatCounterSettings.Update(d =>
        {
            d.AmountPresets = new List<decimal> { 250m, 750m };
            d.MeatCategories = new List<string> { "Мясо", "мясо", " Птица " };
            d.PaybackHidden = true;
        }).Should().BeNull();

        changed.Should().Be(1);
        MeatCounterSettings.ResetForTests();
        MeatCounterSettings.DirOverride = _dir;
        MeatCounterSettings.CompanyIdOverride = "co1";
        var again = MeatCounterSettings.Current;
        again.AmountPresets.Should().Equal(250m, 750m);
        again.MeatCategories.Should().Equal("Мясо", "Птица");
        again.PaybackHidden.Should().BeTrue();

        MeatCounterSettings.Update(d => d.AmountPresets = new List<decimal>()).Should().BeNull();
        MeatCounterSettings.AmountPresets.Should().Equal(100m, 300m, 500m, 1000m, 2000m);
    }

    [Fact]
    public void Active_amount_presets_are_empty_when_module_is_off()
    {
        MeatCounterFeature.ForTests = false;
        MeatCounterSettings.ActiveAmountPresets.Should().BeEmpty();
        MeatCounterFeature.ForTests = true;
        MeatCounterSettings.ActiveAmountPresets.Should().Equal(100m, 300m, 500m, 1000m, 2000m);
    }
}
