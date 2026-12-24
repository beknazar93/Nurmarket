using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Server2412;

/// <summary>2026-12-23: подготовка к выкатке сервера NurCRM ночью 24.12.2026. Всё новое включается только признаками сервера (capabilities / settings/stock/ / поля ответа);
/// без них — как раньше. Туши «общий вес», below_cost как предупреждение, штуки из пачки, прибыль по категориям из pnl, оплата долга без закрытой смены.</summary>
[Collection("ServerFeatures")]
public sealed class Server2412Tests : IDisposable
{
    private static readonly string Beef = Guid.NewGuid().ToString();
    private static readonly string Ribs = Guid.NewGuid().ToString();
    private static readonly string Other = Guid.NewGuid().ToString();

    public Server2412Tests()
    {
        ServerCarcasses.ResetForTests();
        ServerCapabilities.SetFeaturesForTests();
        ServerStock.SetPoliciesForTests(null);
    }

    public void Dispose()
    {
        ServerCarcasses.ResetForTests();
        ServerCapabilities.SetFeaturesForTests();
        ServerStock.SetPoliciesForTests(null);
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static void SharedCarcasses() => ServerCarcasses.SetForTests(ServerCarcasses.Parse(Json(
        "[{\"id\":\"c1\",\"number\":\"ТУША-1\",\"mode\":\"shared\",\"kind\":\"Бык\",\"left\":40,\"products\":[\"" + Beef + "\",\"" + Ribs + "\"]}," +
        "{\"id\":\"c2\",\"number\":\"ТУША-2\",\"left\":10,\"products\":[\"" + Other + "\"]}]")));

    // ------------------------------------------------------------------ 1. туши «общий вес»

    [Fact]
    public void Carcasses_ModeAndKind_Parsed_SharedGroup()
    {
        SharedCarcasses();
        var list = ServerCarcasses.Parse(Json("[{\"id\":\"c1\",\"mode\":\"shared\",\"kind\":\"Бык\",\"products\":[\"a\"]},{\"id\":\"c2\",\"products\":[\"b\"]}]"));
        list[0].IsShared.Should().BeTrue();
        list[0].Kind.Should().Be("Бык");
        list[1].IsShared.Should().BeFalse("старый сервер mode не шлёт — туша обычная");

        ServerCarcasses.IsSharedProduct(Beef).Should().BeTrue();
        ServerCarcasses.IsSharedProduct(Other).Should().BeFalse();
        ServerCarcasses.SharedGroupOf(Ribs).Should().BeEquivalentTo(new[] { Ribs, Beef });
        ServerCarcasses.SharedGroupOf(Other).Should().Equal(Other);
    }

    [Fact]
    public void StockSettings_CarcassesShared_Parsed_DefaultOff()
    {
        ServerStock.ParsePolicies(Json("{\"carcasses_shared\":true}"))!.CarcassesShared.Should().BeTrue();
        ServerStock.ParsePolicies(Json("{\"expired_sale_policy\":\"warn\"}"))!.CarcassesShared.Should().BeFalse("по умолчанию выключено");
        ServerStock.CarcassesSharedKnownOn.Should().BeFalse();
        ServerStock.SetPoliciesForTests(new StockPolicies("", false, "allow", "warn", CarcassesShared: true));
        ServerStock.CarcassesSharedKnownOn.Should().BeTrue();
        // 2026-12-23 (аудит №7, п. 3): флаг компании только разрешает туши «общий вес»; товар без такой туши остаётся «по туше» — выбор туши у него работает.
        ServerCarcasses.IsSharedProduct(Other).Should().BeFalse("товар не входит ни в одну тушу mode=shared");
    }

    private static string Cart(string product, string carcass) => new JsonObject
    {
        ["items"] = new JsonArray(new JsonObject
        {
            ["product_id"] = product, ["server_is_weight"] = false, ["product_name"] = "Мясо", ["quantity"] = 1.5, ["unit_price"] = 600, ["line_total"] = 900, ["carcass_id"] = carcass,
        }),
    }.ToJsonString();

    [Fact]
    public void Checkout_SharedProduct_NoCarcassId_OtherProduct_AsBefore()
    {
        SharedCarcasses();
        var shared = QuickCheckoutBody.TryBuild(Cart(Beef, "c1"), "cash", "1000", null, null, Guid.NewGuid().ToString(), null, false, null, false, out var why);
        shared.Should().NotBeNull(why);
        shared!["items"]!.AsArray()[0]!.AsObject().ContainsKey("carcass_id").Should().BeFalse("туша «общий вес»: списание по очереди туш, carcass_id не нужен");

        var plain = QuickCheckoutBody.TryBuild(Cart(Other, "c2"), "cash", "1000", null, null, Guid.NewGuid().ToString(), null, false, null, false, out _);
        plain!["items"]!.AsArray()[0]!["carcass_id"]!.GetValue<string>().Should().Be("c2", "обычная туша — как раньше");
    }

    [Fact]
    public void LocalStock_SaleOfOneProduct_LowersWholeGroup_Once()
    {
        SharedCarcasses();
        var expanded = StockSyncService.ExpandSharedCarcassGroups(new Dictionary<string, double> { [Beef] = 1.5, [Ribs] = 0.5, [Other] = 2 });
        expanded[Beef].Should().Be(2.0, "общий остаток группы уменьшается на всё проданное группой");
        expanded[Ribs].Should().Be(2.0);
        expanded[Other].Should().Be(2, "товар без туш «общего веса» — как был");
        expanded.Should().HaveCount(3);

        ServerCarcasses.ResetForTests();
        StockSyncService.ExpandSharedCarcassGroups(new Dictionary<string, double> { [Beef] = 1.5 }).Should().Equal(new Dictionary<string, double> { [Beef] = 1.5 }, "без признака — как раньше");
    }

    [Fact]
    public void CreateCarcass_ModeAndKind_OnlyWhenShared_SignatureOfOldAttemptsSame()
    {
        var plain = new MeatCarcassCreateRequest("s1", "Бык — Алмаз", 100m, 400m, new DateTime(2026, 12, 23), [new MeatCarcassCreatePart("p1")], "debt");
        var body = MeatCarcassCreate.Body(plain);
        body.Should().NotContainKey("mode").And.NotContainKey("kind");

        var shared = plain with { Mode = ServerCarcasses.SharedMode, Kind = "Бык" };
        var sharedBody = MeatCarcassCreate.Body(shared);
        sharedBody["mode"].Should().Be("shared");
        sharedBody["kind"].Should().Be("Бык");
        MeatCarcassCreate.Signature(plain).Should().NotContain("mode", "у прежних попыток подпись и ключ повтора не меняются");
        MeatCarcassCreate.Signature(shared).Should().NotBe(MeatCarcassCreate.Signature(plain));
    }

    [Fact]
    public void CreateCarcass_ProductHasStock_Is_ClearRefusal()
    {
        var ex = new ApiException("product_has_stock", 409, Json("{\"code\":\"product_has_stock\",\"product\":\"p1\"}"));
        var outcome = MeatCarcassCreate.Classify(ex);
        outcome.Result.Should().Be(MeatCarcassCreateResult.Failed);
        outcome.Message.Should().Contain("остаток").And.NotContain("product_has_stock");
    }

    [Fact]
    public void CarcassDetail_PartsCostProfit_FromServer_AndDays()
    {
        var detail = MeatCarcassDetailParser.Parse(Json("""
            {"id":"c1","number":"ТУША-1","date":"2026-12-20","price_per_kg":"400",
             "parts":[{"product":{"id":"p1","name":"Мякоть"},"sold":{"kg":"2","revenue":"1400"},"cost":"850.00","profit":"550.00"}],
             "days":[{"date":"2026-12-21","parts":[{"product_name":"Мякоть","kg":"1.5","revenue":"1050","cost":"630","profit":"420"}]},{"date":"2026-11-01","kg":"1","revenue":"700"}]}
            """))!;
        detail.Parts.Single().Cost.Should().Be(850m);
        var row = MeatCarcassReportBuilder.Row(detail, canSeePurchase: true);
        row.Parts.Single().Cost.Should().Be(850m, "себестоимость товара — с сервера (закупка той туши), а не продано × цена карточки (800)");
        row.Parts.Single().Profit.Should().Be(550m);
        MeatCarcassReportBuilder.Row(detail, canSeePurchase: false).Parts.Single().Cost.Should().BeNull("без права на закупку денег закупки нет");

        detail.Days.Should().HaveCount(2);
        var days = MeatCarcassDaysBuilder.FromServerDays([detail], new DateTime(2026, 12, 1), new DateTime(2026, 12, 23), canSeePurchase: true)!;
        days.Rows.Should().ContainSingle("день вне периода не входит");
        days.Rows[0].Should().Be(new MeatCarcassDayRow(new DateTime(2026, 12, 21), "ТУША-1", "Мякоть", 1.5m, 1050m, 630m));

        var old = MeatCarcassDetailParser.Parse(Json("{\"id\":\"c2\",\"number\":\"ТУША-2\",\"date\":\"2026-12-20\",\"parts\":[]}"))!;
        old.Days.Should().BeNull();
        MeatCarcassDaysBuilder.FromServerDays([detail, old], new DateTime(2026, 12, 1), new DateTime(2026, 12, 23), true).Should().BeNull("у туши нет days[] — прежний путь по чекам");
    }

    [Fact]
    public void Days_FromSalesList_WithCarcassId_NoPerReceiptFetch()
    {
        var rows = Json("""
            [{"id":"s1","status":"paid","created_at":"2026-12-21T10:00:00","items":[{"product":"p1","product_name":"Мякоть","quantity":"2","line_total":"1200","carcass_id":"c9",
               "allocations":[{"batch_id":"b1","qty":"2","unit_cost":"400","lot_no":"Партия 7"}]}]},
             {"id":"s2","status":"canceled","created_at":"2026-12-21T11:00:00","items":[]}]
            """).EnumerateArray().ToList();
        var sales = MeatCarcassSalesBulk.FromRows(rows, new DateTime(2026, 12, 1), new DateTime(2026, 12, 24), r => DateTime.Parse(r.GetProperty("created_at").GetString()!));
        sales.Should().ContainSingle("отменённый чек не входит");
        var days = MeatCarcassDaysBuilder.Build(sales!, ["ТУША-1"], canSeePurchase: true, carcassNumberById: id => id == "c9" ? "ТУША-9" : null);
        days.AllocationsSeen.Should().BeTrue();
        days.Rows.Should().ContainSingle().Which.Lot.Should().Be("ТУША-9", "партия не «ТУША-N», но сервер сказал carcass_id");
        days.Rows[0].Cost.Should().Be(800m);

        MeatCarcassSalesBulk.FromRows(Json("[{\"id\":\"s1\",\"status\":\"paid\"}]").EnumerateArray(), DateTime.MinValue, DateTime.MaxValue, _ => DateTime.Today)
            .Should().BeNull("старый сервер строк в списке не отдаёт — состав каждого чека отдельно");
    }

    // ------------------------------------------------------------------ 2. ниже закупки — предупреждение

    [Fact]
    public void BelowCost_Warning_IsSoftNote_NotError()
    {
        var warnings = CheckoutWarnings.Parse(Json("{\"id\":\"s1\",\"warnings\":[{\"code\":\"below_cost\",\"index\":0,\"price\":\"90\",\"purchase_price\":\"100\"}]}"));
        CheckoutWarnings.BelowCostToast(warnings).Should().Contain("Чек проведён");
        CheckoutWarnings.BelowCostToast(CheckoutWarnings.Parse(Json("{\"warnings\":[]}"))).Should().BeNull();
        BelowCostGuard.ServerCode.Should().Be("price_below_cost", "старый сервер по-прежнему отвечает 400 — обработка остаётся");
    }

    // ------------------------------------------------------------------ 3. штуки из пачки

    [Fact]
    public async Task PackTail_ServerHandlesIt_NoAllowNegativeFlag()
    {
        var id = Guid.NewGuid().ToString();
        var tile = new CatalogProductTileVm(id, "Сигареты", "120.00 сом", false)
        {
            Unit = "шт", Quantity = 0.165, PieceOption = new ProductPackageOption { Id = "pk6", QuantityInPackage = 6, PieceUnitPrice = 20 },
        };
        var lookup = NegativeStockPolicy.TileLookup;
        NegativeStockPolicy.TileLookup = x => x == id ? tile : null;
        try
        {
            var body = new JsonObject { ["items"] = new JsonArray(new JsonObject { ["product"] = id, ["qty"] = "1", ["price"] = "20.00", [QuickCheckoutBody.SalePackageField] = "pk6" }) };
            NegativeStockPolicy.PackTailShortage(body).Should().BeTrue("без признака — прежний допуск хвоста");
            ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PackPiecesTail);
            NegativeStockPolicy.PackTailShortage(body).Should().BeFalse("pack_pieces_tail: хвост пропускает сервер, флаг снял бы и запреты просрочки/резерва");
            (await NegativeStockPolicy.PackTailShortageVerifiedAsync(body)).Should().BeFalse();
        }
        finally
        {
            NegativeStockPolicy.TileLookup = lookup;
        }
    }

    [Fact]
    public void ReceiptCard_SalePackage_UnitsPerPack()
    {
        var piece = Json("{\"product\":\"p1\",\"quantity\":\"3\",\"price\":\"20\",\"sale_package\":\"pk12\",\"units_per_pack\":12}");
        ReturnLinePack.IsPieceLine(piece, null, null, out var perPack).Should().BeTrue();
        perPack.Should().Be(12, "штук в пачке — из карточки чека, даже без каталога");
        ReturnLinePack.StockUnitsPerQty(piece, null, null).Should().BeApproximately(1.0 / 12, 1e-9);

        var notPiece = Json("{\"product\":\"p1\",\"quantity\":\"1\",\"price\":\"240\",\"sale_package\":null,\"units_per_pack\":12}");
        ReturnLinePack.IsPieceLine(notPiece, null, null, out _).Should().BeFalse();
        SaleLineCost.IsPieceLine(notPiece, null, 1m, out _).Should().BeFalse("sale_package: null — строка не штуками");
        SaleLineCost.IsPieceLine(piece, null, 3m, out var costPerPack).Should().BeTrue();
        costPerPack.Should().Be(12m);
    }

    // ------------------------------------------------------------------ 4. прибыль по категориям

    [Fact]
    public void PnlByCategory_Parsed_Tolerantly_And_RemainderLabelledHonestly()
    {
        var rows = CategoryAnalyticsData.ParsePnlCategories(Json("{\"revenue\":\"1500\",\"gross_profit\":\"400\",\"by_category\":[{\"id\":\"k1\",\"name\":\"Мясо\",\"revenue\":\"1000\",\"gross_profit\":\"300\"},{\"id\":null,\"name\":\"Без категории\",\"revenue\":\"500\",\"cogs\":\"400\"}]}"))!;
        rows.Should().HaveCount(2);
        rows[1].Should().Be(new CategoryAnalyticsData.AbcCategory(null, "Без категории", 500m, 100m));
        CategoryAnalyticsData.ParsePnlCategories(Json("{\"breakdown\":{\"categories\":[{\"category_id\":7,\"category_name\":\"Хлеб\",\"revenue\":10,\"profit\":2}]}}"))!
            .Single().Should().Be(new CategoryAnalyticsData.AbcCategory("7", "Хлеб", 10m, 2m));
        CategoryAnalyticsData.ParsePnlCategories(Json("{\"revenue\":\"1500\"}")).Should().BeNull("строк нет — запасной путь ABC");
        CategoryAnalyticsData.ParsePnlCategories(Json("{\"rows\":[{\"name\":\"x\"}]}")).Should().BeNull("в строке нет денег — не выдумываем");

        var reconcile = CategoryAnalyticsData.Reconcile(rows, Json("{\"revenue\":\"1500\",\"gross_profit\":\"400\"}"))!;
        reconcile.ChequeDiscounts.Should().Be(0m, "суммы строк = итог отчёта");
        reconcile.Matches.Should().BeTrue();
        var lines = new CategoryAnalyticsData
        {
            Current = CategoryAnalyticsData.FromAbcItems(CategoryAnalyticsData.Totals.Empty, rows, (_, _) => true),
            AbcSummary = reconcile,
            CategoriesFromPnl = true,
        }.ReconcileLines();
        lines[0].Should().Contain("отчёта прибылей сервера по категориям");
        lines.Should().Contain(l => l.Contains("не разложено по категориям"), "остаток — не только скидки: возвраты и долг тоже");
    }

    // ------------------------------------------------------------------ 6. долг без смены

    [Fact]
    public void DebtRetry_ClosedShift_NotSent()
    {
        ClientDebtsApiService.SendableShift("sh1", isRetry: false, isOwner: false, activeShift: "sh1").Should().Be("sh1");
        ClientDebtsApiService.SendableShift("sh1", isRetry: true, isOwner: false, activeShift: "sh1").Should().Be("sh1", "смена та же — открыта");
        ClientDebtsApiService.SendableShift("sh1", isRetry: true, isOwner: false, activeShift: null).Should().BeNull("смена закрыта — shift не шлём (400 shift_closed)");
        ClientDebtsApiService.SendableShift("sh1", isRetry: true, isOwner: false, activeShift: "sh2").Should().BeNull();
        ClientDebtsApiService.SendableShift(null, isRetry: true, isOwner: false, activeShift: "sh2").Should().BeNull();
        ShiftEventsStore.TotalsForShift(null).Should().BeEmpty("деньги без смены в ожидаемые наличные смены не входят");
    }

    // ------------------------------------------------------------------ прочее: правила денег вне окон, неполные итоги туш

    [Fact]
    public void CarcassCalc_PrecisionRules_MovedOutOfWindow()
    {
        CarcassCalc.WeightTooPrecise(1.2345m).Should().BeTrue();
        CarcassCalc.WeightTooPrecise(1.234m).Should().BeFalse();
        CarcassCalc.MoneyTooPrecise(10.005m).Should().BeTrue();
        CarcassCalc.PricePerKgTooPrecise(400.1234m).Should().BeFalse();
        CarcassCalc.PricePerKgTooPrecise(400.12345m).Should().BeTrue();
        CarcassCalc.Money(10.005).Should().Be(10.01m);
    }

    [Fact]
    public void CarcassTotals_Partial_GetApproxMark()
    {
        MeatCarcassBlock.ApproxMark(0).Should().BeEmpty();
        MeatCarcassBlock.ApproxMark(2).Should().Be("≈ ");
    }
}
