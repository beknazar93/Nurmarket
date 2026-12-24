using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Lan;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-24 (двенадцатый независимый аудит программы владельца): «Продано» категорий — шт. и кг раздельно; «Финансы» подписывают чеки касс без интернета;
/// целые сомы календаря и цена «Калькуляции» — «от нуля»; обе валовые подписаны; пояснения — и касанием; кегли — ресурсы темы; группировки «Финансов» и вчерашние чеки — в фоне;
/// деньги «Долгов» и ABC — decimal, один разборщик денег; «Возвраты» на 1024 без прокрутки вбок; процент по правилу языка; давность долга по ServerClock; предел кэша чеков;
/// план продаж утром не занижен.</summary>
[Collection("UserPreferences")]
public sealed class OwnerAudit2412Round12Tests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private const char Nbsp = '\u00A0';

    // ------------------------------------------------------------------ п. 1: продано — шт. и кг раздельно

    private static CategoryAnalyticsData.ProductRow Row(string id, string cat, double qty, bool weighed) =>
        new(id, id, cat, qty, 100m, 0m, 0, Weighed: weighed);

    [Fact]
    public void SoldSplit_PiecesAndKgSeparately()
    {
        var report = new CategoryAnalyticsData.ProductsReport(
            [Row("farsh", "Мясо", 120.5, weighed: true), Row("kolbasa", "Мясо", 40, weighed: false), Row("milk", "Молоко", 7, weighed: false)],
            [], Truncated: false);
        var meat = CategoryAnalyticsData.SplitSold(report, c => c == "Мясо", categoriesQty: 160.5);
        meat.Known.Should().BeTrue();
        meat.Pieces.Should().Be(40m, "палки колбасы — штуки");
        meat.Kg.Should().Be(120.5m, "фарш — килограммы, раньше плитка «Продано, шт.» показывала 160,5");

        var milk = CategoryAnalyticsData.SplitSold(report, c => c == "Молоко", categoriesQty: 9);
        milk.Should().Be(new CategoryAnalyticsData.SoldSplit(9m, 0m, true), "весовых нет — штуки из таблицы категорий (полной), как раньше");
    }

    [Fact]
    public void SoldSplit_TruncatedList_WithWeighed_IsUnknown()
    {
        var report = new CategoryAnalyticsData.ProductsReport([Row("farsh", "Мясо", 10, weighed: true)], [], Truncated: true);
        CategoryAnalyticsData.SplitSold(report, _ => true, 30).Known.Should().BeFalse("список товаров неполный — разделить нельзя («—»), а не выдумывать");
        CategoryAnalyticsData.SplitSold(null, _ => true, 30).Should().Be(CategoryAnalyticsData.SoldSplit.Empty);
    }

    [Fact]
    public void ParseProducts_MarksWeighedRows()
    {
        var old = CategoryAnalyticsData.WeighedById;
        try
        {
            CategoryAnalyticsData.WeighedById = id => id == "cat-w" ? true : null;
            var report = CategoryAnalyticsData.ParseProducts(Json("""
                {"tables":{"top_products_by_revenue":[
                    {"product_id":"a","name":"Фарш","category":"Мясо","qty_sold":"1.5","revenue":"600","unit":"кг"},
                    {"product_id":"b","name":"Колбаса","category":"Мясо","qty_sold":2,"revenue":"400","unit":"шт"},
                    {"product_id":"cat-w","name":"Сыр","category":"Мясо","qty_sold":0.3,"revenue":"300"},
                    {"name":"Без id","category":"Мясо","qty_sold":1,"revenue":"10"}]}}
                """))!;
            report.Rows.Select(r => r.Weighed).Should().Equal(true, false, true, false);
        }
        finally
        {
            CategoryAnalyticsData.WeighedById = old;
        }
    }

    // ------------------------------------------------------------------ п. 2: чеки касс без интернета — плашка в «Финансах»

    private static LanPeerSale Lan(DateTime createdLocal, double total, string method = "cash", bool uploaded = false, DateTime? uploadedAt = null) => new()
    {
        Sale = new LanSalePayload { CreatedAtUtc = createdLocal.ToUniversalTime(), Total = total, PaymentMethod = method, Uploaded = uploaded },
        UploadedAtUtc = uploadedAt,
    };

    [Fact]
    public void LanNotOnServer_CountsOnlyPendingInPeriod()
    {
        var day = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Local);
        var sales = new[]
        {
            Lan(day, 1000.1),
            Lan(day.AddHours(1), 500),
            Lan(day, 300, "debt"),
            Lan(day, 999, uploaded: true),
            Lan(day, 777, uploadedAt: DateTime.UtcNow),
            Lan(day.AddDays(-1), 50),
        };
        var add = OwnerReportRules.LanNotOnServer(sales, day.Date, day.Date);
        add.Checks.Should().Be(2);
        add.DebtChecks.Should().Be(1);
        add.Revenue.Should().Be(1500.1m, "в «≈ X сом» — без долга и без уже выгруженных, как прибавляет «Сводка»");
        var saved = UserPreferences.Instance.Language;
        try
        {
            UserPreferences.Instance.Language = AppLanguage.Russian;
            // 2026-12-24 (аудит владельца №13, п. 7): число чеков согласовано с суммой — 2 оплаченных ≈ сумма, чек в долг — отдельно (было «3 чек.» при сумме без долга)
            OwnerReportRules.LanNotOnServerNote(add).Should().Contain("2 оплаченных чека").And.Contain("1 чек в долг").And.Contain("Сводке");
            OwnerReportRules.LanNotOnServerNote(OwnerReportRules.LanNotOnServer([], day.Date, day.Date)).Should().BeNull("таких чеков нет — плашки нет");
            OwnerReportRules.LanNotOnServerTip().Should().NotBeNullOrWhiteSpace();
        }
        finally
        {
            UserPreferences.Instance.Language = saved;
        }
    }

    // ------------------------------------------------------------------ п. 10: процент по правилу языка

    [Fact]
    public void Percent_FollowsLanguageRule()
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            UserPreferences.Instance.Language = AppLanguage.Russian;
            MoneyText.Percent(12.5m).Should().Be("13" + Nbsp + "%", "округление «от нуля», неразрывный пробел");
            MoneyText.Percent(12.25m, 1).Should().Be("12,3" + Nbsp + "%", "запятая интерфейса, не культура Windows");
            UserPreferences.Instance.Language = AppLanguage.Turkish;
            MoneyText.Percent(12m).Should().Be("%12");
            UserPreferences.Instance.Language = AppLanguage.English;
            MoneyText.Percent(12m).Should().Be("12%");
        }
        finally
        {
            UserPreferences.Instance.Language = saved;
        }
    }

    // ------------------------------------------------------------------ п. 10: план продаж утром

    [Fact]
    public void PlanForecast_TodayIsNotAWholeDay()
    {
        // 10-е число, к этому часу набирается половина дневной выручки: прошло 9,5 дня, а не 10
        OwnerReportRules.PlanForecast(9500m, 10, 31, 0.5).Should().Be(31000m, "было 9 500 / 10 × 31 = 29 450 — «Отстаём» утром без причины");
        OwnerReportRules.PlanForecast(9000m, 10, 31, null).Should().Be(31000m, "доли нет — только полные дни (9)");
        OwnerReportRules.PlanForecast(1000m, 1, 31, null).Should().Be(31000m, "1-го числа без доли — целым днём");
        OwnerReportRules.PlanForecast(1000m, 1, 31, 0.0).Should().Be(124000m, "до открытия доля ≈ 0 — минимум четверть дня, без деления на ноль");
    }

    // ------------------------------------------------------------------ п. 9: ABC — decimal

    [Fact]
    public void Abc_MoneyIsDecimal_GroupsSumExactly()
    {
        var server = new AnalyticsReportData.ServerFigures
        {
            Products = [new("a", "А", 1, 0.1m, 0m), new("b", "Б", 1, 0.2m, 0m), new("c", "В", 1, 0.3m, 0m)],
        };
        var revenue = AnalyticsReportData.BuildServerAbcSlices(server).Single(s => s.Key == AnalyticsReportData.KeyRevenue);
        revenue.Rows.Sum(r => r.Sum).Should().Be(0.6m, "0,1 + 0,2 + 0,3 = 0,6 ровно (decimal)");
        revenue.Summary.Sum(g => g.Sum).Should().Be(0.6m, "A + B + C = итог среза до копейки");
        typeof(AnalyticsReportData.AbcRow).GetProperty(nameof(AnalyticsReportData.AbcRow.Sum))!.PropertyType.Should().Be(typeof(decimal));
    }

    // ------------------------------------------------------------------ исходники: п. 2–10

    [Fact]
    public void OwnerSources_FollowAudit12()
    {
        var root = SourceRoot();
        if (root is null)
            return;
        string Read(string rel) => File.ReadAllText(Path.Combine(root, rel));
        const string main = "NurMarketKassa.Avalonia/Views.axaml/Main/";

        // п. 1: экран и выгрузка — шт. и кг раздельно
        var view = Read("NurMarketKassa.Avalonia/Views/Analytics/CategoryAnalyticsView.cs");
        view.Should().NotContain("MoneyText.Qty(c.Qty)", "кг со штуками под «Продано, шт.» больше не выводятся");
        view.Should().Contain("MoneyText.Qty(sold.Kg)");
        var export = Read("NurMarketKassa.Infrastructure/Services/CategoryAnalyticsExport.cs");
        export.Should().NotContain("d.Current.Qty").And.NotContain(", c.Qty, XlKind.Quantity");
        export.Should().Contain("(double)d.Sold.Kg");

        // п. 2: плашка «ещё не на сервере»
        Read(main + "FinanceWindow.Data.cs").Should().Contain("ApplyLanNotOnServerAsync(from, to, token).FireAndForget(");
        Read(main + "FinanceWindow.axaml").Should().Contain("x:Name=\"FinLanNote\"");

        // п. 3–4: округление «от нуля»
        var charts = Read(main + "FinanceWindow.Charts.cs");
        charts.Should().Contain("MoneyText.Whole(day.Total)").And.NotContain("(long)Math.Round(day.Total)");
        charts.Should().NotContain(":N0}%)").And.NotContain(":N1}%)");
        var calc = Read(main + "CalculatorWindow.axaml.cs");
        calc.Should().Contain(": Math.Round(price, 2, MidpointRounding.AwayFromZero);");
        calc.Should().NotContain("Math.Round(exact, 2))");
        calc.Should().NotContain("FontSize = 13.5");

        // п. 5–6: обе валовые подписаны, пояснения — касанием
        var expenses = Read(main + "FinanceWindow.ServerExpenses.cs");
        expenses.Should().Contain("\"Валовая прибыль (без долга)\"").And.Contain("\"Валовая прибыль (с долгом)\"");
        var ctor = Read(main + "FinanceWindow.axaml.cs");
        ctor.Should().Contain("NetProfitLabel, MarginPercentText, NetProfitText, NonCashBreakdownText, FinLanNote");

        // п. 7: кегли — ресурсы темы
        Read(main + "OwnerShellWindow.Debts.cs").Should().NotContain("FontSize = 30");
        var calcXaml = Read(main + "CalculatorWindow.axaml");
        System.Text.RegularExpressions.Regex.Matches(calcXaml, "FontSize=\"[0-9.]+\"|Property=\"FontSize\" Value=\"[0-9.]+\"").Should().BeEmpty("в «Калькуляции» — только NurFont*");
        var finXaml = Read(main + "FinanceWindow.axaml");
        System.Text.RegularExpressions.Regex.Matches(finXaml, "Property=\"FontSize\" Value=\"[0-9.]+\"").Should().BeEmpty();
        System.Text.RegularExpressions.Regex.Matches(finXaml, "FontSize=\"[0-9.]+\"").Count.Should().BeLessThanOrEqualTo(2, "числами — только значки ☰ и 🚧");

        // п. 8: группировки и вчерашние чеки — в фоне
        charts.Should().Contain("await Task.Run(() => ChartInput.Build(sales))").And.Contain("await Task.Run(() => BuildHistoryRows(sales, refunds))");
        charts.Should().NotContain("private void UpdateHistory(");
        var sameTime = Read(main + "OwnerShellWindow.SameTime.cs");
        sameTime.Should().Contain("await Task.Run(() => ReadYesterdaySalesAsync(day, ct), ct)");
        sameTime.Should().Contain("PosSalesListAsync(page, 500, null, ct, day, day.AddDays(1)).ConfigureAwait(false)");

        // п. 9: «Долги» — decimal; один разборщик денег
        var debts = Read(main + "DebtsWindow.cs");
        debts.Should().Contain("decimal Total, decimal Paid, decimal Left");
        debts.Should().Contain("internal static decimal? Num(JsonElement e, string name) => NurMarketKassa.Services.OwnerJsonMoney.NumOrNull(e, name);");
        foreach (var rel in new[]
                 {
                     main + "BranchesWindow.cs", main + "LossSalesWindow.cs", main + "SizesReportWindow.cs", main + "SupplierReturnsWindow.cs",
                     "NurMarketKassa.Infrastructure/Services/BonusAnalyticsService.cs",
                 })
            Read(rel).Should().NotContain("NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : 0", rel + ": запятая не должна быть разделителем тысяч («450,5» → 4505)");
        Read(main + "FinanceWindow.Data.cs").Should().NotContain("(decimal)g.Sum(x => x.Quantity * x.UnitPrice)");

        // п. 10: «Возвраты» на 1024, давность долга, кэш, план
        finXaml.Should().Contain("Binding=\"{ReflectionBinding DateTimeDisplay}\"").And.NotContain("Binding=\"{ReflectionBinding TimeDisplay}\"");
        debts.Should().Contain("(NurMarketKassa.Services.ServerClock.Today - at.Date)");
        Read(main + "FinanceWindow.Data.cs").Should().Contain("if (_saleLineFactsCache.Count >= SaleLineFactsCacheMax)");
        Read(main + "OwnerShellWindow.SalesPlan.cs").Should().Contain("OwnerReportRules.PlanForecast(sold, dayNo, daysInMonth, YesterdayShareNow()?.Revenue)")
            .And.NotContain("var expected = sold / dayNo * daysInMonth;");
    }

    // ------------------------------------------------------------------ баг от Умара: возврат поставщику — весовое количество

    [Theory]
    [InlineData("кг", true)]
    [InlineData("г", true)]
    [InlineData("л", true)]
    [InlineData("мл", true)]
    [InlineData("м", true)]
    [InlineData("м²", true)]
    [InlineData("м³", true)]
    [InlineData("пог.м", true)]
    [InlineData("кг.", true)]
    [InlineData("kg", true)]
    [InlineData("шт", false)]
    [InlineData("шт.", false)]
    [InlineData("уп", false)]
    [InlineData("т", false)]
    [InlineData("", false)]
    public void SupplierReturnQty_FractionUnits_AsServer(string unit, bool fraction)
    {
        SupplierReturnQty.IsFractionUnit(unit).Should().Be(fraction, unit);
        SupplierReturnQty.AllowsFraction(unit, cardIsWeight: true).Should().BeTrue("весовой по карточке — дробь при любой единице");
    }

    [Fact]
    public void SupplierReturnQty_ParseAndFormat_CommaIn_DotOut_ThreeDecimals()
    {
        SupplierReturnQty.Parse("1,250").Should().Be(1.250m);
        SupplierReturnQty.Parse(" 0.400 ").Should().Be(0.4m);
        SupplierReturnQty.Parse("1\u00A0250,5").Should().Be(1250.5m);
        SupplierReturnQty.Parse("abc").Should().BeNull();
        SupplierReturnQty.Parse("").Should().BeNull();
        SupplierReturnQty.Format(1.25m, fraction: true).Should().Be("1.250");
        SupplierReturnQty.Format(0.4m, fraction: true).Should().Be("0.400");
        SupplierReturnQty.Format(2m, fraction: true).Should().Be("2", "целое — без знаков, как раньше");
        SupplierReturnQty.Format(2m, fraction: false).Should().Be("2");
        SupplierReturnQty.Decimals(1.250m).Should().Be(2);
        SupplierReturnQty.Decimals(1.2505m).Should().Be(4);
    }

    [Theory]
    [InlineData(AppLanguage.Russian, "целое число", "3 знаков", "больше 1,25")]
    // 2026-12-24 (аудит владельца №13, п. 6): предел — с единицей на языке интерфейса («1,25 кг ашык»), раньше без единицы
    [InlineData(AppLanguage.Kyrgyz, "бүтүн сан", "3 белгиден", "1,25\u00A0кг ашык")]
    public void SupplierReturnQty_Problem_PieceWhole_ThreeDecimals_MaxUnrounded(AppLanguage lang, string whole, string decimals, string over)
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            UserPreferences.Instance.Language = lang;
            SupplierReturnQty.Problem(1.25m, 1.25m, fraction: true, piece: false, "кг").Should().BeNull("1,250 кг при «можно вернуть» 1,25 — без округления до целого");
            SupplierReturnQty.Problem(0.4m, 1.25m, fraction: true, piece: false, "кг").Should().BeNull();
            SupplierReturnQty.Problem(1.5m, 5m, fraction: false, piece: true, "шт").Should().Contain(whole);
            SupplierReturnQty.Problem(1.5m, 5m, fraction: false, piece: false, "уп").Should().Contain(whole).And.Contain("уп");
            SupplierReturnQty.Problem(1.2505m, 5m, fraction: true, piece: false, "кг").Should().Contain(decimals);
            SupplierReturnQty.Problem(1.251m, 1.25m, fraction: true, piece: false, "кг").Should().Contain(over);
            SupplierReturnQty.Problem(0m, 1m, fraction: true, piece: false, "кг").Should().NotBeNull();
        }
        finally
        {
            UserPreferences.Instance.Language = saved;
        }
    }

    [Fact]
    public void SupplierReturnEdit_Patch_WeighedThreeDecimals_PieceWhole_PackNoFraction()
    {
        var original = new List<SupplierReturnEditLine>
        {
            new("l1", "p1", "Говядина", "кг", 2, 500, 0, ""),
            new("l2", "p2", "Хлеб", "шт", 3, 30, 0, ""),
            new("l3", "p3", "Чай", "уп", 4, 100, 0, ""),
        };
        var edited = original.ToList();
        edited[0] = edited[0] with { Qty = 1.25 };
        edited[1] = edited[1] with { Qty = 2 };
        SupplierReturnEdit.Validate(edited, "ошиблись весом", original).Should().BeNull();
        var items = (List<Dictionary<string, object?>>)SupplierReturnEdit.BuildPatchBody(edited, "ошиблись весом", "", original)["items"]!;
        items[0]["qty"].Should().Be("1.250", "PATCH suppliers/returns/<id>/ — точка и 3 знака");
        items[1]["qty"].Should().Be("2");

        var pack = original.ToList();
        pack[2] = pack[2] with { Qty = 1.5 };
        SupplierReturnEdit.Validate(pack, "ошиблись", original).Should().NotBeNull("«уп» — не из списка сервера: дробь дала бы 400");
        var many = original.ToList();
        many[0] = many[0] with { Qty = 1.2505 };
        SupplierReturnEdit.Validate(many, "ошиблись", original).Should().NotBeNull("больше 3 знаков сервер не примет");
    }

    [Fact]
    public void SupplierReturnWindow_UsesDecimalQty_AndCardWeightFlag()
    {
        var root = SourceRoot();
        if (root is null)
            return;
        var src = File.ReadAllText(Path.Combine(root, "NurMarketKassa.Avalonia/Views.axaml/Main/SupplierReturnsWindow.cs"));
        // 2026-12-24 (аудит владельца №14, п. 9): признак «весовой» — сначала с сервера (serverIsWeight), карточка каталога ПК — запасной путь внутри CardIsWeight
        src.Should().Contain("SupplierReturnQty.AllowsFraction(unit, SupplierReturnQty.CardIsWeight(productId, serverIsWeight))")
            .And.Contain("var qty = SupplierReturnQty.Parse(r.Qty.Text) ?? 0m;")
            .And.Contain("SupplierReturnQty.Problem(qty, r.Max, r.Fraction, piece, r.Unit)") // 2026-12-24 (аудит №13, п. 10): Max уже decimal — приведение не нужно
            .And.Contain("[\"qty\"] = SupplierReturnQty.Format(qty, r.Fraction)")
            .And.Contain("Watermark = fraction ? \"0,000\" : \"0\"")
            .And.NotContain("[\"qty\"] = qty.ToString(\"0.###\", CultureInfo.InvariantCulture)");
    }

    private static string? SourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "NurMarketKassa.Infrastructure")) && Directory.Exists(Path.Combine(dir.FullName, "NurMarketKassa.Avalonia")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }
}
