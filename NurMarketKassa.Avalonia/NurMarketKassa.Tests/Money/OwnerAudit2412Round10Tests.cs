using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-24 (десятый независимый аудит программы владельца): строки pnl by=category сверяются с обычным pnl («Финансы»), а не сами с собой;
/// запасной путь «Финансов» — не больше 300 чеков и в фоне; «≈» без ложных срабатываний от чеков в долг и пока отчёт перечитывается; деньги — decimal и общий формат MoneyText;
/// мёртвая история кассовых смен убрана; пояснения — и по касанию.</summary>
public sealed class OwnerAudit2412Round10Tests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    // ------------------------------------------------------------------ п. 1: сверка категорий с итогом «Финансов»

    [Fact]
    public void PnlCategories_CheckedAgainstOrdinaryPnl_NotAgainstItself()
    {
        // ответ by=category «сходится сам с собой» (Σ строк = его revenue), а обычный pnl («Финансы») — другая выборка
        var byCategory = Json("""{"revenue":1000,"by_category":[{"id":"1","name":"Мясо","revenue":600,"gross_profit":100},{"id":"2","name":"Молоко","revenue":400,"gross_profit":50}]}""");
        var ordinary = Json("""{"revenue":1500,"gross_profit":250}""");
        var rows = CategoryAnalyticsData.ParsePnlCategories(byCategory);
        CategoryAnalyticsData.CheckedPnlCategories(rows, byCategory).Should().HaveCount(2, "сам с собой ответ всегда сходится — поэтому так сверять нельзя");
        CategoryAnalyticsData.CheckedPnlCategories(rows, ordinary).Should().BeNull("с итогом «Финансов» не сходится — деньги категорий из ABC");
        CategoryAnalyticsData.CheckedPnlCategories(rows, Json("""{"revenue":1000.4,"gross_profit":150}""")).Should().HaveCount(2, "копейки округления — сходится");
    }

    [Fact]
    public void PnlCategories_Source_UsesOrdinaryPnlFromCache()
    {
        var root = SourceRoot();
        if (root is null)
            return;
        var src = File.ReadAllText(Path.Combine(root, "NurMarketKassa.Infrastructure/Services/CategoryAnalyticsData.cs"));
        src.Should().NotContain("PnlOfAsync", "итог для сверки не берётся из того же ответа by=category");
        src.Should().Contain("var pnlTask = GetAsync(PnlCache.Path, PnlQuery(from, to), ct);");
    }

    // ------------------------------------------------------------------ п. 6: «≈» без чеков в долг

    [Fact]
    public void LanApprox_IgnoresDebtReceipts()
    {
        var onlyDebt = OwnerReportRules.LanTotals(new (decimal, string?)[] { (500m, "debt"), (300m, "debt") });
        OwnerReportRules.LanApproxCount(onlyDebt, 2).Should().Be(0, "только долговые чеки выручку не меняют — «≈» не нужен");
        var mixed = OwnerReportRules.LanTotals(new (decimal, string?)[] { (500m, "cash"), (300m, "debt"), (-100m, "cash") });
        OwnerReportRules.LanApproxCount(mixed, 3).Should().Be(2, "оплаченный чек и возврат меняют выручку, долг — нет");
        OwnerReportRules.SummaryAvgCheck(250m, 1000m, 4m, OwnerReportRules.LanApproxCount(onlyDebt, 2)).Approx.Should().BeFalse();
    }

    // ------------------------------------------------------------------ исходники: п. 2–10

    [Fact]
    public void OwnerSources_FollowAudit10()
    {
        var root = SourceRoot();
        if (root is null)
            return;
        string Read(string rel) => File.ReadAllText(Path.Combine(root, rel));

        // п. 2: запасной путь «Финансов» — до 300 чеков, разбор состава вне потока интерфейса
        var data = Read("NurMarketKassa.Avalonia/Views.axaml/Main/FinanceWindow.Data.cs");
        data.Should().Contain("MaxPerReceiptFallback = 300");
        data.Should().Contain("GetWithRetryAsync(sale.Id, token).ConfigureAwait(false)");
        data.Should().Contain("Task.Run(() => Task.WhenAll(sales.Select(FetchOneAsync))");

        // п. 4 и 6: «≈» пока отчёт перечитывается; lan_sales без долга
        var refresh = Read("NurMarketKassa.Avalonia/Views.axaml/Main/OwnerShellWindow.Refresh.cs");
        refresh.Should().Contain("_lanRecheckPending");
        refresh.Should().Contain("LanApproxCount(add, sales.Count)");
        refresh.Should().NotContain("cards[\"lan_sales\"] = sales.Count;");

        // п. 3 и 10: пояснения — и по касанию
        Read("NurMarketKassa.Avalonia/Views.axaml/Main/OwnerShellWindow.axaml.cs").Should().Contain("HintButton.TapShowsTip");
        Read("NurMarketKassa.Avalonia/Views.axaml/Main/FinanceWindow.axaml.cs").Should().Contain("HintButton.TapShowsTip");

        // п. 5 и 8: общий формат денег, валюта на языке интерфейса
        foreach (var rel in new[] { "NurMarketKassa.Avalonia/Services/OwnerPeriodStats.cs", "NurMarketKassa.Avalonia/Services/OwnerMorningReport.cs" })
        {
            var src = Read(rel);
            src.Should().Contain("public static string Money(decimal v) => MoneyText.SomWhole(v);", rel);
            src.Should().NotContain("ToString(\"N0\", Ru)", rel);
        }
        var debts = Read("NurMarketKassa.Avalonia/Views.axaml/Main/DebtsWindow.cs");
        debts.Should().NotContain("ToString(\"N2\", Ru)");
        debts.Should().Contain("decimal Left", "остаток долга — decimal");

        // п. 7: Калькулятор и закупки из кассы — decimal
        var calc = Read("NurMarketKassa.Avalonia/Views.axaml/Main/CalculatorWindow.axaml.cs");
        calc.Should().Contain("internal static decimal NumM(string? text)");
        calc.Should().Contain("var cost = NumM(CostBox.Text);");
        calc.Should().NotContain("value.ToString(\"N2\", UiNumber)");
        Read("NurMarketKassa.Infrastructure/Services/ProfitPay/ProfitReport.cs").Should().Contain("Sum(a => OwnerJsonMoney.FromDouble(a.Amount))");

        // п. 9: мёртвая история кассовых смен
        Read("NurMarketKassa.Avalonia/Views.axaml/Main/FinanceWindow.Charts.cs").Should().NotContain("SaveCashHistoryToDisk");

        // п. 10: «⋯» 44 в режиме касания; «Флаг» Калькулятора переносится
        Read("NurMarketKassa.Avalonia/Views.axaml/Main/OwnerShellWindow.Cards.cs").Should().Contain("IsTouchMode ? 44 : 36");
        Read("NurMarketKassa.Avalonia/Views.axaml/Main/CalculatorWindow.axaml").Should().Contain("<TextBlock Text=\"{Binding Flag}\" TextWrapping=\"Wrap\"");
    }

    [Fact]
    public void MoneyText_SomWhole_IsSharedFormat()
    {
        MoneyText.SomWhole(1234567.5m).Should().Be("1\u00A0234\u00A0568 " + MoneyText.Currency);
        MoneyText.SomWhole(-0.4m).Should().Be("0 " + MoneyText.Currency, "без «-0»");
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
