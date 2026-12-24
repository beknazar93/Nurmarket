using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-21 (аудит): поставщик и номер партии в «По партиям» по данным сервера, подписи под таблицей только «к делу» (остальное — подсказка ⓘ), строка «Итого», признак «ограничение» в описании Маркетплейса.</summary>
public sealed class BatchReportNotesAndTotalsTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static IReadOnlyList<BatchProfitServerRow> Rows(string json) => ServerStock.ParseBatchProfitPage(J(json)).Rows;

    private const string TwoBatches = """
    {"count":2,"results":[
      {"batch_id":"b1","product_id":"p1","qty_in":"10","qty_left":"0","unit_cost":"20","sales_qty":"10","revenue":"400","cogs":"200","gross_profit":"200"},
      {"batch_id":"b2","product_id":"p1","qty_in":"10","qty_left":"8","unit_cost":"35","sales_qty":"2","revenue":"80","cogs":"70","gross_profit":"10"}]}
    """;

    private static List<StockBatch> Known() => ServerStock.ParseBatches(J("""
    {"batches":[
      {"id":"b1","qty_in":"10","qty_left":"0","unit_cost":"20","lot_no":"A-1","supplier":{"name":"ИП Сидоров"},"received_at":"2026-12-01T09:00:00Z"},
      {"id":"b2","qty_in":"10","qty_left":"8","unit_cost":"35","lot_no":"B-2","supplier":"Оптовик","received_at":"2026-12-05T09:00:00Z"}]}
    """));

    // ───────────── поставщик и lot_no ─────────────

    [Fact]
    public void AnalyticsRows_GetSupplierAndLotNo_FromProductBatches_ById()
    {
        var rep = BatchProfit.FromAnalyticsRows(Rows(TwoBatches), knownBatches: Known());
        var b1 = rep.Rows.Single(r => r.BatchId == "b1");
        b1.LotNo.Should().Be("A-1");
        b1.Supplier.Should().Be("ИП Сидоров");
        b1.ReceivedAt.Should().NotBeNull("дата прихода — из партии, если отчёт её не прислал");
        var b2 = rep.Rows.Single(r => r.BatchId == "b2");
        b2.LotNo.Should().Be("B-2");
        b2.Supplier.Should().Be("Оптовик");
    }

    [Fact]
    public void AnalyticsRows_WithoutKnownBatches_StayEmpty_NotCrash()
    {
        var rep = BatchProfit.FromAnalyticsRows(Rows(TwoBatches));
        rep.Rows.Should().OnlyContain(r => r.LotNo == "" && r.Supplier == "");
        rep.Rows.Should().HaveCount(2);
    }

    [Fact]
    public void AnalyticsRows_UnknownBatchId_KeepsRow_WithoutSupplier()
    {
        var rows = Rows("""{"results":[{"batch_id":"gone","product_id":"p1","sales_qty":"3","revenue":"90","cogs":"60"}]}""");
        var r = BatchProfit.FromAnalyticsRows(rows, knownBatches: Known()).Rows.Single();
        r.Supplier.Should().BeEmpty();
        r.QtySold.Should().Be(3m);
    }

    // ───────────── подписи «только к делу» ─────────────

    private static BatchProfitReport Server() => BatchProfit.FromAnalyticsRows(Rows(TwoBatches), knownBatches: Known());

    [Fact]
    public void Notes_ServerReport_RevenueEqualsTile_NoVisibleNotes_OneHintWithBoth()
    {
        var rep = Server(); // выручка 480
        BatchProfitText.Notes(rep, 480m).Should().BeEmpty();
        var hint = BatchProfitText.Hint(rep, 480m);
        hint.Should().Contain(BatchProfitText.BundlesText()).And.Contain(BatchProfitText.DebtText());
    }

    [Fact]
    public void Notes_ServerReport_NoComparison_OnlyHint()
    {
        var rep = Server();
        BatchProfitText.Notes(rep).Should().BeEmpty();
        BatchProfitText.Hint(rep).Should().NotBeNull();
    }

    [Fact]
    public void Notes_ServerReport_SmallerThanTile_ShowsBundles_HintKeepsOnlyDebt()
    {
        var rep = Server(); // 480
        var notes = BatchProfitText.Notes(rep, 560m);
        notes.Should().ContainSingle().Which.Should().Be(BatchProfitText.BundlesText());
        var hint = BatchProfitText.Hint(rep, 560m);
        hint.Should().Contain(BatchProfitText.DebtText()).And.NotContain(BatchProfitText.BundlesText());
    }

    [Fact]
    public void Notes_ServerReport_BiggerThanTile_ShowsDebt()
    {
        var rep = Server(); // 480
        var notes = BatchProfitText.Notes(rep, 400m);
        notes.Should().ContainSingle().Which.Should().Be(BatchProfitText.DebtText());
        BatchProfitText.Hint(rep, 400m).Should().Contain(BatchProfitText.BundlesText()).And.NotContain(BatchProfitText.DebtText());
    }

    [Fact]
    public void Notes_ReceiptsReport_WithDebtSales_ShowsDebtDirectly_NoHint()
    {
        var batches = Known();
        var rep = BatchProfit.Build(batches, [new BatchSaleSlice(2m, 80m, [new SaleAllocation("b1", 2, 20, null, "A-1")], OnCredit: true)]);
        BatchProfitText.Notes(rep).Should().Contain(BatchProfitText.DebtText());
        BatchProfitText.Hint(rep).Should().BeNull("для сборки из чеков подсказка ⓘ не нужна");
    }

    [Fact]
    public void Notes_ReceiptsReport_WithoutDebt_IsEmpty()
    {
        var rep = BatchProfit.Build(Known(), [new BatchSaleSlice(2m, 80m, [new SaleAllocation("b1", 2, 20, null, "A-1")])]);
        BatchProfitText.Notes(rep).Should().BeEmpty();
        BatchProfitText.Hint(rep).Should().BeNull();
    }

    [Fact]
    public void Notes_Important_AlwaysVisible_EvenWithHint()
    {
        var rep = BatchProfit.FromAnalyticsRows(Rows(TwoBatches), truncated: true);
        BatchProfitText.Notes(rep, 480m).Should().ContainSingle(n => n.Contains("Отчёт сервера"));
        BatchProfitText.Hint(rep, 480m).Should().NotBeNull();
    }

    [Fact]
    public void Hint_AccessDenied_IsNull()
    {
        BatchProfitText.Hint(new BatchProfitReport { FromServer = true, ExcludesBundles = true, AccessDenied = true }).Should().BeNull();
    }

    // ───────────── «Итого» ─────────────

    [Fact]
    public void Totals_ShowSoldRevenueCostProfitMargin_FromServerTotals()
    {
        var page = ServerStock.ParseBatchProfitPage(J("""
        {"totals":{"sales_qty":12,"revenue":480.00,"cogs":270.00,"gross_profit":210.00},
         "results":[{"batch_id":"b1","product_id":"p1","sales_qty":"10","revenue":"400","cogs":"200"},{"batch_id":"b2","product_id":"p1","sales_qty":"2","revenue":"80","cogs":"70"}]}
        """));
        var rep = BatchProfit.FromAnalyticsRows(page.Rows, false, new BatchProfitServerTotals(12m, 480m, 270m, 210m));
        BatchProfitText.TotalSold(rep).Should().Be(MoneyText.Weight(12m));
        BatchProfitText.TotalRevenue(rep).Should().Be(MoneyText.Som(480m));
        BatchProfitText.TotalCost(rep, true).Should().Be(MoneyText.Som(270m));
        BatchProfitText.TotalProfit(rep, true).Should().Be(MoneyText.Som(210m));
        BatchProfitText.TotalMargin(rep, true).Should().Be(MoneyText.Weight(43.8m, "0.#") + " %");
    }

    [Fact]
    public void Totals_WithoutRight_HideCostProfitMargin_ButNotSoldAndRevenue()
    {
        var rep = Server();
        BatchProfitText.TotalCost(rep, false).Should().Be("—");
        BatchProfitText.TotalProfit(rep, false).Should().Be("—");
        BatchProfitText.TotalMargin(rep, false).Should().Be("—");
        BatchProfitText.TotalSold(rep).Should().NotBe("—");
        BatchProfitText.TotalRevenue(rep).Should().NotBe("—");
    }

    [Fact]
    public void Totals_NoCogsFromServer_CostAndProfitAreDashes()
    {
        var rep = BatchProfit.FromAnalyticsRows(Rows("""{"results":[{"batch_id":"b1","product_id":"p1","sales_qty":"4","revenue":"160","cogs":null,"gross_profit":null}]}"""));
        BatchProfitText.TotalCost(rep, true).Should().Be("—");
        BatchProfitText.TotalProfit(rep, true).Should().Be("—");
        BatchProfitText.TotalRevenue(rep).Should().NotBe("—");
    }

    [Fact]
    public void Totals_RevenueUnknown_ShowsDash()
    {
        var rep = BatchProfit.FromAnalyticsRows(Rows("""{"results":[{"batch_id":"b1","product_id":"p1","sales_qty":"4","revenue":null,"cogs":"80"}]}"""));
        BatchProfitText.TotalRevenue(rep).Should().Be("—");
        BatchProfitText.TotalProfit(rep, true).Should().Be("—");
    }

    // ───────────── Маркетплейс: возможности и ограничения ─────────────

    [Theory]
    [InlineData("Без модуля касса работает как раньше.")]
    [InlineData("Без интернета данные ждут в очереди.")]
    [InlineData("Не отправляет сообщения без вашего согласия.")]
    [InlineData("Только владелец видит закупочную цену.")]
    [InlineData("Модулсуз касса мурдагыдай иштейт.")]
    [InlineData("Интернетсиз маалымат кезекте турат.")]
    [InlineData("Билдирүүлөрдү өзү жөнөтпөйт.")]
    [InlineData("Without the module the till works as before.")]
    [InlineData("Only you see the purchase cost and the floor.")]
    [InlineData("It does not send messages on its own.")]
    [InlineData("Modül olmadan kasa eskisi gibi çalışır.")]
    [InlineData("Yalnızca sahibi alış fiyatını görür.")]
    [InlineData("Modulsiz kassa avvalgidek ishlaydi.")]
    [InlineData("Internetsiz ma'lumot navbatda turadi.")]
    [InlineData("Faqat egasi xarid narxini ko'radi.")]
    public void Marketplace_Restrictions_AreRecognizedInAllLanguages(string sentence)
    {
        MarketplaceText.IsRestriction(sentence).Should().BeTrue(sentence);
    }

    [Theory]
    [InlineData("Наборы кладутся в чек одним нажатием.")]
    [InlineData("Каждая позиция — отдельная строка.")]
    [InlineData("Не нашли — код остаётся в строке поиска.")]
    [InlineData("Топтомдор чекке бир басуу менен түшөт.")]
    [InlineData("Sets go into the receipt in one tap.")]
    [InlineData("Setler fişe tek dokunuşla eklenir.")]
    [InlineData("Komplektlar chekka bir bosishda tushadi.")]
    [InlineData("")]
    public void Marketplace_Capabilities_AreNotRestrictions(string sentence)
    {
        MarketplaceText.IsRestriction(sentence).Should().BeFalse();
    }

    [Fact]
    public void Marketplace_SplitFeaturesAndLimits_KeepsOrder()
    {
        var parts = MarketplaceText.SplitSentences("Наборы кладутся в чек одним нажатием. Без модуля касса работает как раньше. Остаток виден сразу. Только владелец меняет цены.");
        var (features, limits) = MarketplaceText.SplitFeaturesAndLimits(parts);
        features.Should().Equal("Наборы кладутся в чек одним нажатием.", "Остаток виден сразу.");
        limits.Should().Equal("Без модуля касса работает как раньше.", "Только владелец меняет цены.");
    }

    [Fact]
    public void Marketplace_AllCatalogDescriptions_DoNotLoseSentences_WhenSplit()
    {
        var parts = MarketplaceText.SplitSentences("Первое. Второе. Без модуля работает как раньше.");
        var (f, l) = MarketplaceText.SplitFeaturesAndLimits(parts);
        (f.Count + l.Count).Should().Be(parts.Count);
    }
}
