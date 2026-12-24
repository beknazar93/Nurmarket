using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-24 (девятый независимый аудит программы владельца): разбор чисел «Долгов» по общему правилу (не «450,5» → 4505); деньги боковых отчётов
/// и выгрузок — decimal; возвраты в отчёте — по коду документа; «показаны первые 300 из N» в «Долгах»; шрифты «Финансов» и «Долгов» — ресурсы темы;
/// журнал касс без связи — не в потоке интерфейса.</summary>
public sealed class OwnerAudit2412Round9Tests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    // ------------------------------------------------------------------ п. 1: разбор чисел «Долгов»

    [Fact]
    public void DebtNumbers_CommaIsNotThousandsSeparator()
    {
        var row = Json("""{"debt_total":"450,5","debt_amount":"450.5","sum":"1,500","num":1234.56,"neg":"-12.30","sp":" 7.25 "}""");
        ClientDebtsApiService.ReadDouble(row, "debt_total").Should().BeNull("«450,5» — не 4505: запятая не разделитель тысяч");
        ClientDebtsApiService.ReadDouble(row, "sum").Should().BeNull("«1,500» — не 1500");
        ClientDebtsApiService.ReadDouble(row, "debt_amount").Should().Be(450.5);
        ClientDebtsApiService.ReadDouble(row, "num").Should().Be(1234.56);
        ClientDebtsApiService.ReadDouble(row, "neg").Should().Be(-12.3);
        ClientDebtsApiService.ReadDouble(row, "sp").Should().Be(7.25);
        ClientDebtsApiService.ReadDouble(row, "missing").Should().BeNull();

        OwnerJsonMoney.NumOrNull(row, "debt_total").Should().BeNull("тот же разбор, что в «Долгах» (DebtsView.Num) и «вчера к этому часу»");
        OwnerJsonMoney.Num(row, "debt_amount").Should().Be(450.5m);
    }

    [Fact]
    public void OwnerZone_HasNoNumberStylesAny()
    {
        var root = SourceRoot();
        if (root is null)
            return; // запуск без исходников
        foreach (var file in new[]
                 {
                     "NurMarketKassa.Avalonia/Views.axaml/Main/DebtsWindow.cs",
                     "NurMarketKassa.Avalonia/Views.axaml/Main/OwnerShellWindow.SameTime.cs",
                     "NurMarketKassa.Infrastructure/Services/Api/ClientDebtsApiService.cs",
                     "NurMarketKassa.Infrastructure/Services/AnalyticsReportData.cs",
                 })
            File.ReadAllLines(Path.Combine(root, file))
                .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)) // комментарии (в т. ч. ///) не считаются
                .Should().NotContain(l => l.Contains("NumberStyles.Any"), file + ": разбор денег — общим правилом OwnerJsonMoney");
    }

    // ------------------------------------------------------------------ п. 2–3: деньги боковых отчётов — decimal

    [Fact]
    public void AnalyticsMoney_IsDecimal_AndAddsWithoutDoubleTails()
    {
        typeof(AnalyticsReportData).GetProperty(nameof(AnalyticsReportData.Revenue))!.PropertyType.Should().Be(typeof(decimal));
        typeof(AnalyticsReportData).GetProperty(nameof(AnalyticsReportData.Returns))!.PropertyType.Should().Be(typeof(decimal));
        typeof(AnalyticsReportData).GetProperty(nameof(AnalyticsReportData.Expenses))!.PropertyType.Should().Be(typeof(decimal));
        typeof(AnalyticsReportData).GetProperty(nameof(AnalyticsReportData.StockValue))!.PropertyType.Should().Be(typeof(decimal));
        typeof(AnalyticsReportData.ServerFigures).GetProperty(nameof(AnalyticsReportData.ServerFigures.Revenue))!.PropertyType.Should().Be(typeof(decimal?));

        // 0,1 + 0,2 в double = 0,30000000000000004; строки журнала кассы теперь складываются в decimal
        var lines = new[] { (0.1, 1.0), (0.2, 1.0), (3.0, 33.33) };
        lines.Sum(l => AnalyticsReportData.LineSum(l.Item1, l.Item2)).Should().Be(100.29m);
        AnalyticsReportData.Cents(0.1 + 0.2).Should().Be(0.3m);
        AnalyticsReportData.Cents(2.675).Should().Be(2.68m, "копейки — от нуля, как везде в деньгах");

        var data = new AnalyticsReportData { Revenue = 1000m, ReceiptCount = 3 };
        data.AverageReceipt.Should().Be(333.33m);
        ReportFormat.Money(1234.5m).Should().Be(ReportFormat.Money(1234.5), "вид суммы в выгрузке тот же");
        ReportFormat.Money(1200).Should().Be(ReportFormat.Money(1200m), "целое — без неоднозначности");
    }

    [Fact]
    public void OwnerProductSalesLine_MoneyIsDecimal()
    {
        var line = new OwnerProductSales.Line("p1", "Молоко", 3, 1500.10m, 420m, 1260.30m);
        line.Revenue.Should().Be(1500.10m);
        (line.Revenue - line.Cogs!.Value).Should().Be(239.80m);
        typeof(OwnerProductSales.Line).GetProperty(nameof(OwnerProductSales.Line.Revenue))!.PropertyType.Should().Be(typeof(decimal));
    }

    // ------------------------------------------------------------------ п. 7: возвраты — по коду документа

    [Fact]
    public void SaleReturnDocument_ByCode_NameIsFallback()
    {
        OwnerReportRules.IsSaleReturnDocument(Json("""{"code":"sale_return","name":"Sales refund","sum":"10"}""")).Should().BeTrue("код важнее названия");
        OwnerReportRules.IsSaleReturnDocument(Json("""{"type":"pos-sale-return","name":"Что угодно"}""")).Should().BeTrue();
        OwnerReportRules.IsSaleReturnDocument(Json("""{"name":"Возврат продажи","sum":"10"}""")).Should().BeTrue("кода нет — по названию, как раньше");
        OwnerReportRules.IsSaleReturnDocument(Json("""{"type":"document","name":"Возврат продажи"}""")).Should().BeTrue("незнакомый код — запасной путь по названию, возвраты не теряются");
        OwnerReportRules.IsSaleReturnDocument(Json("""{"name":"Satış iadesi"}""")).Should().BeTrue("переведённое название");
        OwnerReportRules.IsSaleReturnDocument(Json("""{"code":"supplier_return","name":"Возврат поставщику"}""")).Should().BeFalse();
        OwnerReportRules.IsSaleReturnDocument(Json("""{"name":"Продажа"}""")).Should().BeFalse();
        OwnerReportRules.IsSaleReturnDocument(Json("[]")).Should().BeFalse();
    }

    // ------------------------------------------------------------------ п. 5: «показаны первые 300 из N»

    [Fact]
    public void DebtorsShownNote_OnlyWhenCut()
    {
        OwnerReportRules.DebtorsShownNote(300, 300).Should().BeNull();
        OwnerReportRules.DebtorsShownNote(12, 300).Should().BeNull();
        var note = OwnerReportRules.DebtorsShownNote(305, 300);
        note.Should().NotBeNull();
        note.Should().Contain("300").And.Contain("305");
    }

    // ------------------------------------------------------------------ п. 6: шрифты — ресурсы темы

    [Fact]
    public void FinanceAndDebts_FontSizes_AreThemeResources()
    {
        var root = SourceRoot();
        if (root is null)
            return;
        var axaml = File.ReadAllText(Path.Combine(root, "NurMarketKassa.Avalonia/Views.axaml/Main/FinanceWindow.axaml"));
        // остались только значки-глифы: «☰» (22) и «🚧» (72) — не текст
        Regex.Matches(axaml, "FontSize=\"\\d").Count.Should().BeLessThanOrEqualTo(2, "числовые FontSize в «Финансах» — на NurFont*");
        var debts = File.ReadAllLines(Path.Combine(root, "NurMarketKassa.Avalonia/Views.axaml/Main/DebtsWindow.cs"))
            .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal));
        debts.Count(l => Regex.IsMatch(l, @"\bFontSize\s*=\s*\d")).Should().Be(0, "в «Долгах» размеры шрифта — ресурсы темы");
    }

    // ------------------------------------------------------------------ п. 8: без связи журнал касс — в фоне

    [Fact]
    public void OfflineOverview_ReadsLanJournalInBackground()
    {
        var root = SourceRoot();
        if (root is null)
            return;
        var refresh = File.ReadAllText(Path.Combine(root, "NurMarketKassa.Avalonia/Views.axaml/Main/OwnerShellWindow.Refresh.cs"));
        refresh.Should().Contain("ShowOverviewStaleAsync");
        refresh.Should().NotContain("preRead ?? ReadLanSalesSafe", "журнал касс по сети не читается в потоке интерфейса и без связи");
        var finance = File.ReadAllText(Path.Combine(root, "NurMarketKassa.Avalonia/Views.axaml/Main/FinanceWindow.axaml.cs"));
        // 2026-12-24 (аудит владельца №10, п. 9): мёртвая «История кассовых смен» убрана из «Финансов» совсем — чтения с диска нет ни в фоне, ни в потоке интерфейса
        finance.Should().NotContain("LoadCashHistoryFromDisk", "история смен в «Финансах» не показывалась — чтение убрано");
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
