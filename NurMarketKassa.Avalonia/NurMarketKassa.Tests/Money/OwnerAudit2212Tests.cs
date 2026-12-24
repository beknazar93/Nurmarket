using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-22 (независимый аудит программы владельца 22.12, 7,5): одна прибыль туши (сервер) на обеих вкладках «Мясного отдела», разбивка по товарам сходится с итогом;
/// выгрузка «Мясного отдела» — те же цифры; analytics/pnl/ с date_from/date_to; прибыль без права — «неизвестно», не 0; стоимость остатков в decimal и «на момент»;
/// ABC по прибыли без cogs — штуки из пачки; ключ закрытия туши на диске 7 суток и не стирается при 5xx; продажа не сбрасывает отчёты прошедших периодов.</summary>
[Collection("MeatCounter")]
public sealed class OwnerAudit2212Tests : IDisposable
{
    private static readonly DateTime From = new(2026, 12, 1);
    private static readonly DateTime To = new(2026, 12, 22);
    private readonly string _closeFile = Path.Combine(Path.GetTempPath(), "nur-close-keys-" + Guid.NewGuid().ToString("N") + ".json");

    public OwnerAudit2212Tests()
    {
        MeatCarcassActions.SendOverride = null;
        MeatCarcassActions.PendingCloseKeys.FileOverride = _closeFile;
        MeatCarcassActions.PendingCloseKeys.Clear();
    }

    public void Dispose()
    {
        MeatCarcassActions.SendOverride = null;
        MeatCarcassActions.PendingCloseKeys.Clear();
        MeatCarcassActions.PendingCloseKeys.FileOverride = null;
        MeatCarcassActions.PendingCloseKeys.UtcNow = () => DateTime.UtcNow;
        MeatCarcassSource.ResetDetailsForTests();
        if (File.Exists(_closeFile))
            File.Delete(_closeFile);
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    // ------------------------------------------------------------------ п. 1: одна прибыль туши

    /// <summary>Туша 200 кг по 400: продано 30 кг (вырезка 10 кг за 9000, на кости 20 кг за 12000). Сервер: себестоимость проданного 12 000, потери 2 000, доп. расходы 1 500, прибыль 5 500.</summary>
    private const string ServerCarcass = """
        {"id":"c5","number":"ТУША-5","arrived_at":"2026-12-10T08:00:00Z","status":"open",
         "purchase":{"kg":"200","price_per_kg":"400.0000","total":"80000.00"},
         "sold":{"kg":"30","revenue":"21000","cost":"12000"},"loss":{"kg":"5","cost":"2000"},"expenses_total":"1500","profit":"5500",
         "parts":[
           {"product":{"id":"p1","name":"Вырезка"},"qty":"20","sold":"10","left":"10","revenue":"9000"},
           {"product":{"id":"p2","name":"На кости"},"qty":"120","sold":"20","left":"100","revenue":"12000"}
         ]}
        """;

    [Fact]
    public void CarcassProfit_IsTheServers_SameAsTheMeatTab_AndPartsAddUpWithTheGapLine()
    {
        var detail = MeatCarcassDetailParser.Parse(Json(ServerCarcass))!;

        var report = MeatCarcassReportBuilder.Build([detail], From, To, canSeePurchase: true);
        var row = report.Rows.Single();

        row.Profit.Should().Be(5500m, "прибыль туши — серверная, а не «выручка − продано × цена за кг» (это было бы 9 000)");
        row.ProfitFromServer.Should().BeTrue();
        row.Cost.Should().Be(12000m);
        row.Parts.Sum(p => p.Profit!.Value).Should().Be(9000m, "по товарам: (9000 − 4000) + (12000 − 8000)");
        row.PartsGap.Should().Be(-3500m, "потери разделки 2 000 + доп. расходы 1 500 — отдельной строкой");
        (row.Parts.Sum(p => p.Profit!.Value) + row.PartsGap!.Value).Should().Be(row.Profit!.Value, "разбивка сходится с итогом туши");

        // та же туша на вкладке «Отчёт» (блок «Туши») — та же прибыль
        var meatTab = MeatReportBuilder.BuildCarcasses([detail.Head], From, To, canSeePurchase: true)!;
        meatTab.Profit.Should().Be(report.Profit, "на двух вкладках одного окна не две разные прибыли одной туши");

        report.Profit.Should().Be(5500m);
        report.Cost.Should().Be(12000m);
        report.LossAndExpenses.Should().Be(3500m, "выручка 21 000 − себестоимость 12 000 − прибыль 5 500");
        report.ProfitApprox.Should().Be(0);
    }

    [Fact]
    public void CarcassProfit_ServerSentNone_IsWorkedOutWithLossesAndExpenses_AndMarkedApprox()
    {
        var detail = MeatCarcassDetailParser.Parse(Json(ServerCarcass.Replace("\"profit\":\"5500\",", "")))!;

        var report = MeatCarcassReportBuilder.Build([detail], From, To, canSeePurchase: true);

        report.Rows.Single().Profit.Should().Be(5500m, "21 000 − 12 000 − потери 2 000 − расходы 1 500");
        report.Rows.Single().ProfitFromServer.Should().BeFalse();
        report.ProfitApprox.Should().Be(1, "на экране «≈»");
    }

    [Fact]
    public void CarcassProfit_WithoutPurchaseRight_IsHidden_NotZero()
    {
        var report = MeatCarcassReportBuilder.Build([MeatCarcassDetailParser.Parse(Json(ServerCarcass))!], From, To, canSeePurchase: false);

        report.Profit.Should().BeNull();
        report.Cost.Should().BeNull();
        report.Rows.Single().Profit.Should().BeNull();
        report.Rows.Single().PartsGap.Should().BeNull();
        report.Revenue.Should().Be(21000m);
    }

    // ------------------------------------------------------------------ п. 7: выгрузка «Мясного отдела»

    [Fact]
    public void CarcassExport_TotalsMatchTheTiles_AndHideMoneyWithoutRight()
    {
        var detail = MeatCarcassDetailParser.Parse(Json(ServerCarcass))!;
        var report = MeatCarcassReportBuilder.Build([detail], From, To, canSeePurchase: true);

        var table = MeatReportExport.CarcassTable(report, From, To, canSeePurchase: true)!;
        int Col(string title) => table.Columns.ToList().FindIndex(c => c.Title.StartsWith(title, StringComparison.Ordinal));
        table.Rows.Sum(r => (decimal)r[Col("Прибыль,")]!).Should().Be(report.Profit!.Value);
        table.Rows.Sum(r => (decimal)r[Col("Выручка")]!).Should().Be(report.Revenue);
        table.Rows.Sum(r => (decimal)r[Col("Себестоимость")]!).Should().Be(report.Cost!.Value);

        var parts = MeatReportExport.CarcassPartsTable(report, From, To, canSeePurchase: true)!;
        var profitCol = parts.Columns.ToList().FindIndex(c => c.Title.StartsWith("Прибыль", StringComparison.Ordinal));
        parts.Rows.Sum(r => r[profitCol] is decimal d ? d : 0m).Should().Be(5500m, "товары + строка потерь = прибыль туши");

        var hidden = MeatReportExport.CarcassTable(MeatCarcassReportBuilder.Build([detail], From, To, canSeePurchase: false), From, To, canSeePurchase: false)!;
        hidden.Columns.Should().NotContain(c => c.Title.StartsWith("Прибыль", StringComparison.Ordinal) || c.Title.StartsWith("Себестоимость", StringComparison.Ordinal));
        MeatReportExport.CarcassTable(null, From, To, true).Should().BeNull();
    }

    [Fact]
    public void MeatExport_HasAllBestRows_AndNoProfitWithoutRight()
    {
        var input = new MeatReportInput(
            [new MeatProductInfo("p1", "Вырезка", "Мясо", true, 5m, 400m), new MeatProductInfo("p2", "Фарш", "Мясо", true, 3m, 300m)],
            [new MeatSaleLine("p1", "Вырезка", 2.5m, 2250m, 400m, 1000m), new MeatSaleLine("p2", "Фарш", 1m, 500m, 300m, 300m)],
            null, ["Мясо"], null, true);
        var result = MeatReportBuilder.Build(input, From, To);

        var table = MeatReportExport.MeatTable(result, From, To, canSeePurchase: true)!;
        table.Rows.Should().HaveCount(result.Best.Count);
        table.Columns.Should().Contain(c => c.Title.StartsWith("Прибыль", StringComparison.Ordinal));
        MeatReportExport.MeatTable(result, From, To, canSeePurchase: false)!.Columns.Should().NotContain(c => c.Title.StartsWith("Прибыль", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ п. 2: analytics/pnl/

    [Fact]
    public void CategoryPnlQuery_SendsDateFromAndDateTo_LikeFinance()
    {
        var q = CategoryAnalyticsData.PnlQuery(new DateTime(2026, 12, 1, 15, 0, 0), new DateTime(2026, 12, 22));

        q["date_from"].Should().Be("2026-12-01");
        q["date_to"].Should().Be("2026-12-22");
        q["period_start"].Should().Be("2026-12-01", "старые имена — тоже, на случай если сервер понимает только их");
        q["period_end"].Should().Be("2026-12-22");
    }

    // ------------------------------------------------------------------ п. 3: прибыль без права, стоимость остатков

    [Theory]
    [InlineData("""{"gross_profit":null}""", null)]
    [InlineData("""{}""", null)]
    [InlineData("""{"gross_profit":"450,5"}""", null)]
    [InlineData("""{"gross_profit":0}""", "0")]
    [InlineData("""{"gross_profit":"1234.56"}""", "1234.56")]
    public void ProfitCard_NullIsUnknown_NotZero(string cards, string? expected) =>
        OwnerJsonMoney.NumOrNull(Json(cards), "gross_profit").Should().Be(expected is null ? null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void StockValue_IsDecimal_WithoutFloatingTails_AndHasTheMoment()
    {
        static CatalogProductTileVm P(string id, string price, double qty, double buy) =>
            new(id, id, price + " сом", false) { Quantity = qty, PurchasePrice = buy, Category = "X" };
        var before = DateTime.Now.AddSeconds(-1);

        var r = StockAnalytics.Build([P("a", "0.10", 1, 0.1), P("b", "0.20", 1, 0.2), P("c", "0.10", 3, 0.1)], showPurchase: true);

        r.SaleValue.Should().Be(0.6m, "0,1 + 0,2 + 3 × 0,1 — ровно, без 0,6000000000000001");
        r.PurchaseValue.Should().Be(0.6m);
        r.Categories.Single().SaleValue.Should().Be(r.SaleValue);
        r.BuiltAt.Should().BeOnOrAfter(before);
    }

    // ------------------------------------------------------------------ п. 6: ключ закрытия туши

    private readonly List<string> _keys = new();

    private void ServerAnswers(params Func<JsonElement>[] answers)
    {
        var queue = new Queue<Func<JsonElement>>(answers);
        MeatCarcassActions.SendOverride = (_, _, _, headers, _) =>
        {
            _keys.Add(headers!["Idempotency-Key"]);
            return Task.FromResult(queue.Dequeue()());
        };
    }

    [Fact]
    public async Task CloseKey_SurvivesRestartAnd5xx_AndIsForgottenAfterARealAnswer()
    {
        ServerAnswers(
            () => throw new ApiException("Bad gateway", 502),
            () => throw new HttpRequestException("обрыв"),
            () => Json("{}"));

        var first = await MeatCarcassActions.CloseAsync("c5", writeOffRest: true);
        first.OutcomeUnknown.Should().BeTrue("5xx — сервер мог списать остаток и упасть на ответе");
        File.Exists(_closeFile).Should().BeTrue("ключ лежит на диске, а не только в памяти");

        MeatCarcassActions.PendingCloseKeys.ForgetMemoryForTests(); // перезапуск программы
        (await MeatCarcassActions.CloseAsync("c5", writeOffRest: true)).Result.Should().Be(MeatCarcassResult.NoAnswer);
        MeatCarcassActions.PendingCloseKeys.ForgetMemoryForTests();
        (await MeatCarcassActions.CloseAsync("c5", writeOffRest: true)).Ok.Should().BeTrue();

        _keys.Distinct().Should().ContainSingle("все три попытки — с одним Idempotency-Key: остаток не спишется дважды");
        MeatCarcassActions.PendingCloseKeys.Count.Should().Be(0, "сервер ответил — ключ забыт");
    }

    [Fact]
    public async Task CloseKey_OlderThanSevenDays_IsNotReused()
    {
        var now = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
        MeatCarcassActions.PendingCloseKeys.UtcNow = () => now;
        ServerAnswers(() => throw new HttpRequestException("обрыв"), () => Json("{}"));

        await MeatCarcassActions.CloseAsync("c7", writeOffRest: true);
        MeatCarcassActions.PendingCloseKeys.ForgetMemoryForTests();
        now = now.AddDays(8);
        await MeatCarcassActions.CloseAsync("c7", writeOffRest: true);

        _keys.Should().HaveCount(2);
        _keys[1].Should().NotBe(_keys[0], "сервер помнит ключ 7 суток — старше уже новый запрос");
    }

    // ------------------------------------------------------------------ п. 5: кэш отчётов

    [Fact]
    public void SaleSignal_DropsOnlyReportsReachingToday()
    {
        var today = new DateTime(2026, 12, 22);
        SalesApiService.InvalidateReportCache();
        SalesApiService.SeedReportCacheForTests("products", new DateTime(2026, 11, 1), new DateTime(2026, 11, 30));
        SalesApiService.SeedReportCacheForTests("sales", new DateTime(2026, 12, 1), today);

        SalesApiService.InvalidateCurrentReports(today).Should().Be(1);

        SalesApiService.IsReportCachedForTests("products", new DateTime(2026, 11, 1), new DateTime(2026, 11, 30)).Should().BeTrue("прошлый месяц от новой продажи не меняется");
        SalesApiService.IsReportCachedForTests("sales", new DateTime(2026, 12, 1), today).Should().BeFalse();
        SalesApiService.InvalidateReportCache();
    }
}

/// <summary>2026-12-22 (аудит 22.12, п. 4): ABC по прибыли без cogs сервера — штуки из пачки через SaleLineCost.CatalogQtyCost (как в «По категориям»), а не «штуки × закупка пачки».</summary>
[Collection("BackgroundReceivingQueue")]
public sealed class AbcPackFallbackTests : IDisposable
{
    private readonly List<CatalogProductTileVm> _saved = CatalogCacheService.Products.ToList();

    public void Dispose()
    {
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
    }

    [Fact]
    public void AbcProfit_PiecesFromAPack_UsePiecePurchase()
    {
        var pack = new CatalogProductTileVm("cig", "Сигареты", "450.00 сом", false)
        {
            PurchasePrice = 400, PieceOption = new ProductPackageOption { Id = "pk4", Name = "штука", QuantityInPackage = 4, Unit = "шт", PieceUnitPrice = 120 },
        };
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.Add(pack);
        var server = new AnalyticsReportData.ServerFigures
        {
            Products = [new("cig", "Сигареты", 3, 360, 400), new("mix", "Смесь", 3, 1500, 400)],
        };

        var profit = AnalyticsReportData.BuildServerAbcSlices(server).Single(s => s.Key == AnalyticsReportData.KeyProfit);

        profit.Rows.Single(r => r.Name == "Сигареты").Sum.Should().Be(60, "3 штуки по 120 = 360 − закупка штуки 100 × 3; было 360 − 3 × 400 = −840");
        profit.Rows.Single(r => r.Name == "Смесь").Sum.Should().Be(300, "обычный товар без упаковки — как было: 1500 − 3 × 400 = 300");
    }
}
