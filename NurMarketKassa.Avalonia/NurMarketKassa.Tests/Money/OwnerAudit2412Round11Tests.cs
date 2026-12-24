using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-24 (одиннадцатый независимый аудит программы владельца): одно правило округления целых сомов (от нуля); один разборщик денег
/// (OwnerJsonMoney) и decimal в товарах/категориях/брендах ABC; остаток категорий — шт и кг раздельно; SQLite «Продаж», «Калькуляции»,
/// «Требует внимания» и «Убыточных продаж» — в фоне; суммы графиков — и касанием; кегли шапки — ключи шкалы; «Показать ещё» в «Долгах».</summary>
public sealed class OwnerAudit2412Round11Tests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private const char Nbsp = '\u00A0';

    // ------------------------------------------------------------------ п. 2: одно правило округления

    [Theory]
    [InlineData("1234.50", "1 235")]
    [InlineData("1234.49", "1 234")]
    [InlineData("-1234.50", "-1 235")]
    [InlineData("2.5", "3")]
    [InlineData("-0.4", "0")]
    public void Whole_RoundsAwayFromZero_LikeSomWhole(string value, string expected)
    {
        var v = decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        MoneyText.Whole(v).Should().Be(expected.Replace(' ', Nbsp), "«Сводка» и «Итоги периода» округляют одинаково (было к чётному: 1 234,50 → 1 234)");
        MoneyText.SomWhole(v).Should().Be(MoneyText.Whole(v) + " " + MoneyText.Currency);
    }

    [Theory]
    [InlineData("414634", "414 634")]
    [InlineData("414634.004", "414 634")]
    [InlineData("414634.07", "414 634,07")]
    [InlineData("0.005", "0,01")]
    public void AmountTrim_NoZeroCents_RoundsAwayFromZero(string value, string expected) =>
        MoneyText.AmountTrim(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture)).Should().Be(expected.Replace(' ', Nbsp));

    // ------------------------------------------------------------------ п. 7: один разборщик денег

    [Fact]
    public void MoneyParser_One_Rule_ForAllOwnerScreens()
    {
        var j = Json("""{"comma":"450,5","thousands":"1,234","text":"450.5","num":450.5,"exp":"1E+3","nul":null,"word":"abc","neg":"-12.30"}""");
        OwnerJsonMoney.NumOrNull(j, "comma").Should().BeNull("запятая — не десятичный разделитель (иначе «450,5» → 4505)");
        OwnerJsonMoney.NumOrNull(j, "thousands").Should().BeNull("разделитель тысяч не принимается");
        OwnerJsonMoney.NumOrNull(j, "text").Should().Be(450.5m);
        OwnerJsonMoney.NumOrNull(j, "num").Should().Be(450.5m);
        OwnerJsonMoney.NumOrNull(j, "exp").Should().Be(1000m, "экспонента — как раньше у ProfitReport и «Сверки» (Float)");
        OwnerJsonMoney.NumOrNull(j, "nul").Should().BeNull();
        OwnerJsonMoney.NumOrNull(j, "word").Should().BeNull();
        OwnerJsonMoney.NumOrNull(j, "missing").Should().BeNull();
        OwnerJsonMoney.NumOrNull(j, "neg").Should().Be(-12.30m);
        OwnerJsonMoney.Num(j, "comma").Should().Be(0m);
        OwnerJsonMoney.Num(j, "exp").Should().Be(1000m);
        foreach (var name in new[] { "comma", "thousands", "text", "num", "exp", "nul", "word", "missing", "neg" })
            ProfitReport.NumM(j, name).Should().Be(OwnerJsonMoney.NumOrNull(j, name), $"ProfitReport.NumM — тот же разборщик ({name})");
    }

    [Fact]
    public void AbcServerFigures_MoneyIsDecimal_WithoutBinaryTails()
    {
        var rows = AnalyticsReportData.ServerFigures.ParseProducts(Json("""
            {"top_products_by_revenue":[{"product_id":"a","name":"А","qty_sold":1,"revenue":"0.1","purchase_price":"0.05","cogs":"0.07","returned_sum":"0.01"},
                                        {"product_id":"b","name":"Б","qty_sold":1,"revenue":"0.2","purchase_price":0,"cogs":"450,5"}],
             "top_products_by_profit":[{"product_id":"a","gross_profit":"0.03"}]}
            """));
        rows.Should().HaveCount(2);
        rows.Sum(r => r.Revenue).Should().Be(0.3m, "0,1 + 0,2 = 0,3 ровно (decimal), а не 0,30000000000000004");
        rows[0].PurchasePrice.Should().Be(0.05m);
        rows[0].Cogs.Should().Be(0.07m);
        rows[0].ReturnedSum.Should().Be(0.01m);
        rows[0].GrossProfit.Should().Be(0.03m);
        rows[1].Cogs.Should().BeNull("«450,5» — не число по правилу OwnerJsonMoney");
    }

    // ------------------------------------------------------------------ п. 3: остаток категорий — шт и кг раздельно

    [Fact]
    public void StockRow_Weighed_ByRowFields_ThenCatalog()
    {
        var old = CategoryAnalyticsData.WeighedById;
        try
        {
            CategoryAnalyticsData.WeighedById = id => id == "w-cat" ? true : null;
            CategoryAnalyticsData.IsWeighedStockRow(Json("""{"id":"1","is_weight":true}"""), "1").Should().BeTrue();
            CategoryAnalyticsData.IsWeighedStockRow(Json("""{"id":"2","is_weight":false}"""), "w-cat").Should().BeFalse("поле строки сервера важнее каталога");
            CategoryAnalyticsData.IsWeighedStockRow(Json("""{"id":"3","unit":"кг"}"""), "3").Should().BeTrue();
            CategoryAnalyticsData.IsWeighedStockRow(Json("""{"id":"4","unit":"шт"}"""), "4").Should().BeFalse();
            CategoryAnalyticsData.IsWeighedStockRow(Json("""{"id":"w-cat"}"""), "w-cat").Should().BeTrue("в строке нет единицы — по карточке каталога");
            CategoryAnalyticsData.IsWeighedStockRow(Json("""{"id":"x"}"""), "x").Should().BeFalse("неизвестно — штучный");
        }
        finally
        {
            CategoryAnalyticsData.WeighedById = old;
        }
    }

    [Fact]
    public void CategoryStock_Sources_ShowPiecesAndKgSeparately()
    {
        var root = SourceRoot();
        if (root is null)
            return;
        string Read(string rel) => File.ReadAllText(Path.Combine(root, rel));
        var data = Read("NurMarketKassa.Infrastructure/Services/CategoryAnalyticsData.cs");
        data.Should().Contain("StockPieces = SumStock(stockIds, stockWeighed, weighed: false), StockKg = SumStock(stockIds, stockWeighed, weighed: true)");
        var view = Read("NurMarketKassa.Avalonia/Views/Analytics/CategoryAnalyticsView.cs");
        view.Should().NotContain("d.StockQty", "кг со штуками под «шт.» больше не выводятся");
        view.Should().Contain("MoneyText.Qty(d.StockKg)");
        view.Should().NotContain(".ToString(\"0.###\")", "числа — с запятой языка интерфейса, не культурой Windows");
        var export = Read("NurMarketKassa.Infrastructure/Services/CategoryAnalyticsExport.cs");
        export.Should().NotContain("d.StockQty");
        export.Should().Contain("(double)d.StockKg");
    }

    // ------------------------------------------------------------------ исходники: п. 1, 4, 5, 6, 8, 9, 10

    [Fact]
    public void OwnerSources_FollowAudit11()
    {
        var root = SourceRoot();
        if (root is null)
            return;
        string Read(string rel) => File.ReadAllText(Path.Combine(root, rel));

        // п. 1: «Продажи» — SQLite в фоне
        var sales = Read("NurMarketKassa.Avalonia/Views.axaml/Main/SalesWindow.axaml.cs");
        sales.Should().NotContain("private void LoadFromLocalHistory(");
        sales.Should().NotContain("private void LoadLocalData(");
        sales.Should().Contain("await Task.Run(() => SoldLineItemsStore.LoadWithPriceSince(fromUtc, toUtc), token)");
        sales.Should().Contain("await Task.Run(() => OfflinePendingSalesStore.LoadAll()");
        Read("NurMarketKassa.Avalonia/Views.axaml/Main/SalesWindow.Embedded.cs").Should().Contain("await LoadFromLocalHistoryAsync(from, to, cts.Token)");

        // п. 2: «Сводка» — общий помощник округления
        var refresh = Read("NurMarketKassa.Avalonia/Views.axaml/Main/OwnerShellWindow.Refresh.cs");
        refresh.Should().Contain("private static string Whole(decimal value) => MoneyText.Whole(value);");
        refresh.Should().NotContain("var r = Math.Round(value);");
        Read("NurMarketKassa.Avalonia/Views.axaml/Main/OwnerShellWindow.Cards.cs").Should().Contain("private static string Amount(decimal value) => MoneyText.AmountTrim(value);");

        // п. 4: «Калькуляция» — каталог в фоне, изменения каталога — с паузой
        var calc = Read("NurMarketKassa.Avalonia/Views.axaml/Main/CalculatorWindow.axaml.cs");
        calc.Should().Contain("await Task.Run(ReadProducts)");
        calc.Should().Contain("_catalogPause");
        calc.Should().NotContain("Dispatcher.UIThread.Post(ReloadProducts)");

        // п. 5: суммы дней и способов оплаты — и касанием
        var cards = Read("NurMarketKassa.Avalonia/Views.axaml/Main/OwnerShellWindow.Cards.cs");
        cards.Should().Contain("HintButton.TapShowsTip(bar)");
        cards.Should().Contain("HintButton.TapShowsTip(segment)");
        var charts = Read("NurMarketKassa.Avalonia/Views.axaml/Main/FinanceWindow.Charts.cs");
        charts.Should().Contain("HintButton.TapShowsTip(segment)");
        charts.Should().Contain("HintButton.TapShowsTip(hourBar)");
        charts.Should().Contain("HintButton.TapShowsTip(dayBar)");

        // п. 6: кегли шапки — ключи шкалы
        var shell = Read("NurMarketKassa.Avalonia/Views.axaml/Main/OwnerShellWindow.axaml");
        System.Text.RegularExpressions.Regex.Matches(shell, "FontSize=\"[0-9.]+\"").Should().BeEmpty("в атрибутах окна — только NurFont*");
        System.Text.RegularExpressions.Regex.Matches(shell, "Property=\"FontSize\" Value=\"[0-9.]+\"").Count.Should().BeLessThanOrEqualTo(4,
            "числами остались только kpiValue 30/19 и поиск меню 13,5 (такого шага в шкале нет)");
        Read("NurMarketKassa.Avalonia/Views.axaml/Controls/HintButton.cs").Should().NotContain("FontSize = 13");
        refresh.Should().NotContain("FontSize = 17");

        // п. 8: журналы — в фоне
        var attention = Read("NurMarketKassa.Avalonia/Views.axaml/Main/OwnerShellWindow.Attention.cs");
        attention.Should().Contain("var irregular = _attnIrregular;");
        var loss = Read("NurMarketKassa.Avalonia/Views.axaml/Main/LossSalesWindow.cs");
        loss.Should().Contain("await Task.Run(() => LossSalesStore.ReadAll()");

        // п. 9: пояснение двух валовых — и при марже 0
        refresh.Should().NotContain("ProfitMargin.IsVisible = margin != 0;");

        // п. 10: «Долги» — «Показать ещё» и параллельные страницы
        var debts = Read("NurMarketKassa.Avalonia/Views.axaml/Main/DebtsWindow.cs");
        debts.Should().Contain("new ShowMoreItem(");
        debts.Should().Contain("ApiThrottle.RunBulkAsync(() => Page(page), ct)");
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
