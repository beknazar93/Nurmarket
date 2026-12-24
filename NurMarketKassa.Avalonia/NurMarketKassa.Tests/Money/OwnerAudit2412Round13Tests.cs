using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Lan;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-24 (тринадцатый независимый аудит программы владельца): один разборщик чисел в «Закупках» и поставщиках («450,5» не становится 4505);
/// скан весовой строки возврата поставщику не прибавляет 1 кг; литры/граммы/метры в категориях — не «шт.»; сумма и проверка возврата читают поле одинаково;
/// правка возврата проверяет дробь тем же правилом, что оформление; текст «больше N» — по языку и с единицей; плашка «ещё не на сервере» — число чеков и сумма
/// согласованы, день по часам магазина.</summary>
[Collection("UserPreferences")]
public sealed class OwnerAudit2412Round13Tests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private const char Nbsp = '\u00A0';

    private static T WithLanguage<T>(AppLanguage lang, Func<T> body)
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            UserPreferences.Instance.Language = lang;
            return body();
        }
        finally
        {
            UserPreferences.Instance.Language = saved;
        }
    }

    // ------------------------------------------------------------------ п. 1: SupplierApiService — общий разборщик

    [Fact]
    public void SupplierApi_Num_CommaIsNotThousands()
    {
        var e = Json("""{"price":"450.5","bad":"450,5","num":12.25,"neg":"-3","none":null}""");
        SupplierApiService.Num(e, "price").Should().Be(450.5);
        SupplierApiService.Num(e, "bad").Should().Be(0, "NumberStyles.Any читал «450,5» как 4505 — теперь это не число");
        SupplierApiService.Num(e, "num").Should().Be(12.25);
        SupplierApiService.Num(e, "neg").Should().Be(-3);
        SupplierApiService.Num(e, "none").Should().Be(0);
        SupplierApiService.Num(e, "missing").Should().Be(0);
    }

    [Fact]
    public void SupplierApi_ParseReturn_MaxQty_FromServerIfSent()
    {
        var info = SupplierApiService.ParseReturn(Json("""
            {"id":"r1","items":[
              {"id":"l1","product":"p1","product_name":"Фарш","unit":"кг","qty":"0.400","purchase_price":"500","max_qty":"1.250"},
              {"id":"l2","product":"p2","product_name":"Хлеб","unit":"шт","qty":"2","purchase_price":"30","returnable_qty":"3"},
              {"id":"l3","product":"p3","product_name":"Чай","unit":"уп","qty":"1","purchase_price":"100"}
            ]}
            """));
        info.Lines[0].MaxQty.Should().Be(1.25);
        // 2026-12-24 (ответ сервера 24.12, аудит владельца №14): returnable_qty в строке ВОЗВРАТА сервер не присылает (оно только в строке прихода) — из строки возврата
        // его больше не читаем; предел по приходу считает SupplierReturnEdit.ApplyReceiptLimits (см. OwnerAudit2412Round14Tests)
        info.Lines[1].MaxQty.Should().BeNull("returnable_qty строки возврата не используется — предел из карточки прихода");
        info.Lines[2].MaxQty.Should().BeNull("сервер предела не прислал — проверяет сам");
        SupplierReturnEdit.FromInfo(info)[0].MaxQty.Should().Be(1.25);
    }

    // ------------------------------------------------------------------ п. 2: скан весовой строки не прибавляет 1 кг

    [Fact]
    public void SupplierReturnScan_WeighedLine_FocusesQty_NotPlusOne()
    {
        var root = SourceRoot();
        if (root is null)
            return;
        var window = File.ReadAllText(Path.Combine(root, "NurMarketKassa.Avalonia/Views.axaml/Main/SupplierReturnsWindow.cs"));
        var scan = window[window.IndexOf("private void ScanLine(", StringComparison.Ordinal)..];
        scan = scan[..scan.IndexOf("private static decimal ParseQty(", StringComparison.Ordinal)];
        var fraction = scan.IndexOf("if (row.Fraction)", StringComparison.Ordinal);
        fraction.Should().BeGreaterThan(0, "весовая/дробная строка обрабатывается до «+1»");
        scan.IndexOf("current + 1", StringComparison.Ordinal).Should().BeGreaterThan(fraction, "+1 — только для штучных, после выхода для дробных");
        scan[fraction..scan.IndexOf("current + 1", StringComparison.Ordinal)].Should().Contain("row.Qty.Focus()").And.Contain("return;");

        var edit = File.ReadAllText(Path.Combine(root, "NurMarketKassa.Avalonia/Views.axaml/Dialogs/SupplierReturnEditDialog.cs"));
        edit.Should().Contain("if (same.Source.IsNew && !fractionRow)", "в окне правки повторный скан весовой строки тоже не прибавляет 1");
    }

    // ------------------------------------------------------------------ п. 3: «Продано» — шт., кг и прочие единицы раздельно

    private static CategoryAnalyticsData.ProductRow Row(string id, double qty, string unit, bool weighed = false) =>
        new(id, id, "Кат", qty, 100m, 0m, 0, Weighed: weighed, Unit: unit);

    [Fact]
    public void SoldSplit_LitresMetresGrams_NotPieces()
    {
        var report = new CategoryAnalyticsData.ProductsReport(
            [Row("oil", 40, "л"), Row("milk-ml", 500, "мл"), Row("cable", 12.5, "м"), Row("spice", 250, "г"), Row("farsh", 1.5, "кг"), Row("bread", 7, "шт"), Row("tea", 3, "уп"),
             Row("cheese", 0.75, "шт", weighed: true)],
            [], Truncated: false);
        var s = CategoryAnalyticsData.SplitSold(report, _ => true, categoriesQty: 999);
        s.Known.Should().BeTrue();
        s.Pieces.Should().Be(10m, "шт и уп — штуки; литры, метры и граммы туда больше не попадают");
        s.Kg.Should().Be(2.5m, "1,5 кг + 250 г (0,25 кг) + весовой сыр 0,75");
        s.Other.Should().BeEquivalentTo(new[] { new CategoryAnalyticsData.SoldOther("л", 40.5m), new CategoryAnalyticsData.SoldOther("м", 12.5m) }, "мл → л; литры и метры — каждая единица отдельно");
        WithLanguage(AppLanguage.Russian, () => s.OtherText).Should().Be($"40,5{Nbsp}л · 12,5{Nbsp}м");
        WithLanguage(AppLanguage.English, () => s.OtherText).Should().Be($"40,5{Nbsp}l · 12,5{Nbsp}m");
    }

    [Fact]
    public void SoldSplit_OnlyPieces_KeepsCategoriesTotal_AndTruncatedWithLitres_IsUnknown()
    {
        var pieces = new CategoryAnalyticsData.ProductsReport([Row("bread", 7, "шт")], [], Truncated: false);
        CategoryAnalyticsData.SplitSold(pieces, _ => true, 9).Should().Be(new CategoryAnalyticsData.SoldSplit(9m, 0m, true), "только штуки — как раньше, из полной таблицы категорий");
        var litres = new CategoryAnalyticsData.ProductsReport([Row("oil", 40, "л")], [], Truncated: true);
        CategoryAnalyticsData.SplitSold(litres, _ => true, 40).Known.Should().BeFalse("список неполный, а в нём литры — «—», не «40 шт.»");
    }

    [Fact]
    public void ParseProducts_ReadsUnit_FromRowOrCatalog()
    {
        var old = CategoryAnalyticsData.UnitById;
        try
        {
            CategoryAnalyticsData.UnitById = id => id == "cat-l" ? "л" : null;
            var report = CategoryAnalyticsData.ParseProducts(Json("""
                {"tables":{"top_products_by_revenue":[
                  {"product_id":"a","name":"Масло","category":"Масла","qty_sold":"40","revenue":"4000","unit":"л"},
                  {"product_id":"cat-l","name":"Квас","category":"Масла","qty_sold":"10","revenue":"500"},
                  {"product_id":"b","name":"Хлеб","category":"Хлеб","qty_sold":"5","revenue":"150"}
                ]}}
                """))!;
            report.Rows.Select(r => r.Unit).Should().Equal("л", "л", "");
        }
        finally
        {
            CategoryAnalyticsData.UnitById = old;
        }
    }

    [Fact]
    public void CategoryScreenAndExport_ShowOtherUnits()
    {
        var root = SourceRoot();
        if (root is null)
            return;
        File.ReadAllText(Path.Combine(root, "NurMarketKassa.Avalonia/Views/Analytics/CategoryAnalyticsView.cs")).Should().Contain("sold.OtherText");
        File.ReadAllText(Path.Combine(root, "NurMarketKassa.Infrastructure/Services/CategoryAnalyticsExport.cs")).Should().Contain("OtherSold(d)").And.Contain("d.Sold.Other");
    }

    // ------------------------------------------------------------------ п. 4 и 10: сумма возврата — тем же разборщиком, decimal

    [Fact]
    public void SupplierReturnMath_Decimal_SameRounding()
    {
        SupplierReturnMath.LineTotalM(1m, 0.125m).Should().Be(0.13m);
        SupplierReturnMath.LineTotalM(0.4m, 450.5m).Should().Be(180.2m);
        SupplierReturnMath.LineTotalM(-1m, 5m).Should().Be(0m);
        SupplierReturnMath.TotalM([(1.25m, 500m), (2m, 0.12m)]).Should().Be(625.24m);
        SupplierReturnMath.IsHalfKopeckM(1m, 0.125m).Should().BeTrue();
        SupplierReturnMath.IsHalfKopeckM(2m, 0.12m).Should().BeFalse();
        // то же, что прежний double-вариант
        ((double)SupplierReturnMath.LineTotalM(3m, 0.125m)).Should().Be(SupplierReturnMath.LineTotal(3, 0.125));
    }

    [Fact]
    public void SupplierReturnWindow_TotalUsesSameParser_DecimalQty()
    {
        SupplierReturnQty.Parse("1 250").Should().Be(1250m, "сумма теперь читает «1 250» так же, как проверка");
        SupplierReturnQty.Parse("1e2").Should().BeNull("экспонента — не количество ни для суммы, ни для проверки");
        var root = SourceRoot();
        if (root is null)
            return;
        var src = File.ReadAllText(Path.Combine(root, "NurMarketKassa.Avalonia/Views.axaml/Main/SupplierReturnsWindow.cs"));
        src.Should().Contain("private static decimal ParseQty(string? text) => SupplierReturnQty.Parse(text) ?? 0m;")
            .And.Contain("public decimal Max;").And.Contain("public decimal Price;")
            .And.Contain("SupplierReturnMath.TotalM(")
            .And.Contain("SupplierReturnQty.Problem(qty, r.Max, r.Fraction, piece, r.Unit)")
            .And.NotContain("NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;")
            .And.NotContain("decimal.TryParse(Str(e, name), NumberStyles.Number");
    }

    // ------------------------------------------------------------------ п. 5: правка — то же правило дроби, что оформление

    [Fact]
    public void SupplierReturnEdit_PieceUnitWeighedCard_AllowsFraction_AndChecksMax()
    {
        var saved = CatalogCacheService.Products.ToList();
        try
        {
            CatalogCacheService.ReplaceProducts([new CatalogProductTileVm("w1", "Сыр весовой", "500.00 сом", true) { Unit = "шт" }]);
            var original = new List<SupplierReturnEditLine>
            {
                new("l1", "w1", "Сыр весовой", "шт", 1, 500, 0, ""),
                new("l2", "p2", "Хлеб", "шт", 2, 30, 0, ""),
                new("l3", "p3", "Фарш", "кг", 1, 400, 0, "", MaxQty: 1.25),
            };
            var weighed = original.ToList();
            weighed[0] = weighed[0] with { Qty = 0.75 };
            SupplierReturnEdit.Validate(weighed, "ошиблись весом", original).Should().BeNull("«шт» с признаком «весовой» в карточке — дробь можно, как при оформлении");

            var piece = original.ToList();
            piece[1] = piece[1] with { Qty = 1.5 };
            WithLanguage(AppLanguage.Russian, () => SupplierReturnEdit.Validate(piece, "ошиблись весом", original)).Should().Contain("целое");

            var over = original.ToList();
            over[2] = over[2] with { Qty = 1.3 };
            WithLanguage(AppLanguage.Russian, () => SupplierReturnEdit.Validate(over, "ошиблись весом", original)).Should().Contain($"больше 1,25{Nbsp}кг", "предел «можно вернуть», если сервер его прислал");
            var fits = original.ToList();
            fits[2] = fits[2] with { Qty = 1.25 };
            SupplierReturnEdit.Validate(fits, "ошиблись весом", original).Should().BeNull();
        }
        finally
        {
            CatalogCacheService.ReplaceProducts(saved);
        }
    }

    [Fact]
    public void SupplierReturnEdit_NoUnit_Fraction_NeedsWeighedCard()
    {
        var original = new List<SupplierReturnEditLine> { new("l1", "p-none", "Товар", "", 2, 100, 0, "") };
        var edited = original.ToList();
        edited[0] = edited[0] with { Qty = 1.5 };
        WithLanguage(AppLanguage.Russian, () => SupplierReturnEdit.Validate(edited, "ошиблись количеством", original))
            .Should().Contain("целое", "строка без единицы и без весовой карточки: дробь сервер не примет (400) — ловим до отправки");
    }

    // ------------------------------------------------------------------ п. 6: «больше N» — по языку и с единицей

    [Theory]
    [InlineData(AppLanguage.Russian, "кг", "больше 1,25\u00A0кг")]
    [InlineData(AppLanguage.Kyrgyz, "кг", "1,25\u00A0кг ашык")]
    [InlineData(AppLanguage.English, "кг", "more than 1,25\u00A0kg")]
    [InlineData(AppLanguage.English, "шт", "more than 3\u00A0pcs")]
    [InlineData(AppLanguage.Uzbek, "л", "1,25\u00A0l dan")]
    public void SupplierReturnQty_MaxText_LanguageAndUnit(AppLanguage lang, string unit, string expected)
    {
        var max = unit == "шт" ? 3m : 1.25m;
        WithLanguage(lang, () => SupplierReturnQty.Problem(max + 1m, max, fraction: true, piece: false, unit)).Should().Contain(expected);
    }

    // ------------------------------------------------------------------ п. 7–8: плашка «ещё не на сервере»

    private static LanPeerSale Lan(DateTime createdLocal, double total, string method = "cash") => new()
    {
        Sale = new LanSalePayload { CreatedAtUtc = createdLocal.ToUniversalTime(), Total = total, PaymentMethod = method },
    };

    [Fact]
    public void LanNote_PaidCountMatchesSum_DebtSeparate()
    {
        var day = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Local);
        var add = OwnerReportRules.LanNotOnServer([Lan(day, 1500), Lan(day, 500), Lan(day, 5000, "debt")], day.Date, day.Date);
        var ru = WithLanguage(AppLanguage.Russian, () => OwnerReportRules.LanNotOnServerNote(add))!;
        ru.Should().Contain("2 оплаченных чека ≈ 2" + Nbsp + "000,00 сом", "число чеков — те же чеки, что в сумме")
            .And.Contain("1 чек в долг (в сумму не входит)").And.Contain("Сводке").And.NotContain("3 чек");
        var ky = WithLanguage(AppLanguage.Kyrgyz, () => OwnerReportRules.LanNotOnServerNote(add))!;
        ky.Should().Contain("2 төлөнгөн чек").And.Contain("1 насыя чек");
        var en = WithLanguage(AppLanguage.English, () => OwnerReportRules.LanNotOnServerNote(add))!;
        en.Should().Contain("2 paid receipts").And.Contain("1 on-credit receipt (not in the amount)");

        var debtOnly = OwnerReportRules.LanNotOnServer([Lan(day, 300, "debt")], day.Date, day.Date);
        WithLanguage(AppLanguage.Russian, () => OwnerReportRules.LanNotOnServerNote(debtOnly))!.Should().Contain("1 чек в долг").And.NotContain("≈");
        OwnerReportRules.LanNotOnServerNote(OwnerReportRules.LanNotOnServer([], day.Date, day.Date)).Should().BeNull();
    }

    // 2026-12-24 (независимый аудит владельца №14, Б-2): правило изменено — время чека записано по часам КАССЫ, поэтому день сдвигается на поправку часов кассы
    // (ClockSkewSeconds из чека), а не на поправку ПК владельца. Проверка «по часам магазина» осталась, но поправка — из чека.
    [Fact]
    public void LanNote_Day_ByServerClock()
    {
        var nearMidnight = new DateTime(2026, 12, 24, 23, 50, 0, DateTimeKind.Local);
        try
        {
            var kassaSlow = Lan(nearMidnight, 100);
            kassaSlow.Sale.ClockSkewSeconds = TimeSpan.FromMinutes(20).TotalSeconds; // часы КАССЫ отставали на 20 минут: по часам магазина чек уже 25.12
            OwnerReportRules.LanSaleDay(nearMidnight.ToUniversalTime(), kassaSlow.Sale.ClockSkewSeconds).Should().Be(new DateTime(2026, 12, 25));
            OwnerReportRules.LanNotOnServer([kassaSlow], new DateTime(2026, 12, 24), new DateTime(2026, 12, 24)).Checks.Should().Be(0);
            OwnerReportRules.LanNotOnServer([kassaSlow], new DateTime(2026, 12, 25), new DateTime(2026, 12, 25)).Checks.Should().Be(1);
            ServerClock.SetSkewForTests(TimeSpan.FromMinutes(20)); // поправка ПК ВЛАДЕЛЬЦА к чеку кассы не относится
            OwnerReportRules.LanSaleDay(nearMidnight.ToUniversalTime()).Should().Be(new DateTime(2026, 12, 24), "поправки кассы нет — день по времени чека");
        }
        finally
        {
            ServerClock.SetSkewForTests(null);
        }
    }

    // ------------------------------------------------------------------ п. 10: остальные копии разборщиков

    [Fact]
    public void OtherParsers_UseOwnerJsonMoney()
    {
        ReturnEditState.Num(Json("""{"qty":"450,5"}"""), "qty").Should().Be(0, "запятая — не разделитель тысяч");
        ReturnEditState.Num(Json("""{"qty":"450.5"}"""), "qty").Should().Be(450.5);
        ClientCheckDebtDeals.Remaining(Json("""{"remaining_debt":"450,5","debt_amount":"450.50"}""")).Should().Be(450.5, "«450,5» не стало 4505 — взято следующее поле");
        ClientCheckDebtDeals.Original(Json("""{"debt_amount":"1200.00"}""")).Should().Be(1200);

        var root = SourceRoot();
        if (root is null)
            return;
        foreach (var rel in new[]
        {
            "NurMarketKassa.Infrastructure/Services/Api/SupplierApiService.cs", "NurMarketKassa.Infrastructure/Services/Api/ReturnDocEdit.cs",
            "NurMarketKassa.Infrastructure/Services/ClientCheckDebtDeals.cs", "NurMarketKassa.Infrastructure/Services/CustomerReturnEdit.cs",
            "NurMarketKassa.Avalonia/Views.axaml/Main/SalaryWindow.axaml.cs", "NurMarketKassa.Avalonia/Services/ClientMailingData.cs",
        })
        {
            var src = File.ReadAllText(Path.Combine(root, rel));
            src.Should().NotContain("NumberStyles.Any,", rel).And.NotContain("NumberStyles.Float,", rel).And.Contain("OwnerJsonMoney.", rel); // в коде разбора (упоминание в комментарии — не разбор)
        }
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
