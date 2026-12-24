using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-22 (ревью Fable final-2, Н-16…Н-22; ответ бэкенда #0012a): товар «поштучно из упаковки» — допуск полштуки в окне выбора и лимите «+»,
/// «По партиям» из чеков, запасная себестоимость сводок, правило «не ниже закупки» в акциях, единицы полей строки GET pos/sales.</summary>
public sealed class PackPieceReviewFable2Tests
{
    private static readonly ProductPackageOption PackOf4 = new() { Id = "pk4", Name = "штука", QuantityInPackage = 4, Unit = "шт", PieceUnitPrice = 120 };
    private static readonly ProductPackageOption PackOf6 = new() { Id = "pk6", Name = "штука", QuantityInPackage = 6, Unit = "шт", PieceUnitPrice = 20 };
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    // ───────────── Н-16 / Н-17: предел с допуском полштуки ─────────────

    [Theory]
    [InlineData(0.165 * 6, 0.5, 1)]       // последняя штука пачки 6 — «Доступно до 1 шт», а не 0,99
    [InlineData(0.332 * 6, 0.5, 2)]       // осталось 2 шт (0,332 уп.) — «+» до 2 без «пополнить склад»
    [InlineData(2.3, 0.5, 2.3)]           // хвост больше полштуки — не округляем
    [InlineData(5.95, 0.5 / 6, 6)]        // строка пачек: хвост 0,05 уп. < полштуки (0,083 уп.)
    [InlineData(0.165, 0.5 / 6, 0.165)]   // пачек меньше одной — целой пачки нет
    [InlineData(3.0, 0.5, 3.0)]
    public void LimitWithTolerance_RoundsOnlyTheRoundingTail(double limit, double tolerance, double expected) =>
        NegativeStockPolicy.LimitWithTolerance(limit, tolerance).Should().BeApproximately(expected, 1e-9);

    [Fact]
    public void LimitWithTolerance_OrdinaryProduct_AsBefore()
    {
        NegativeStockPolicy.LimitWithTolerance(2.4, NegativeStockPolicy.Tolerance(null)).Should().Be(2.4);
        NegativeStockPolicy.LimitWithTolerance(0, NegativeStockPolicy.Tolerance(PackOf6)).Should().Be(0, "остатка нет — предела нет");
    }

    // ───────────── Н-20: «По партиям» из чеков ─────────────

    [Fact]
    public void SlicesOf_SalePackageLine_CountedInPacks_NoUnassigned()
    {
        var sale = J("""{"items":[{"product_id":"p1","quantity":"1","line_total":"120.00","sale_package":"pk4","allocations":[{"batch_id":"b1","qty":"0.250","unit_cost":"400"}]}]}""");
        var slice = BatchProfit.SlicesOf(sale, "p1", pieceOption: PackOf4).Single();
        slice.Qty.Should().Be(0.25m);
        var report = BatchProfit.Build([], [slice]);
        report.HasUnassigned.Should().BeFalse("штука из пачки целиком в партии, выручка не уходит в «Без партии»");
        var row = report.Rows.Single();
        row.Revenue.Should().Be(120m);
        row.Cost.Should().Be(100m);
        row.Profit.Should().Be(20m);
    }

    [Fact]
    public void SlicesOf_PosSalesLineWithoutSalePackage_RecognizedByAllocations_RoundedTail()
    {
        // #0012a: в GET pos/sales поля sale_package нет; 1 шт из пачки 6 — сервер списал 0,167 уп.
        var sale = J("""{"items":[{"product_id":"p1","quantity":"1","line_total":"20.00","allocations":[{"batch_id":"b1","qty":"0.167","unit_cost":"90"}]}]}""");
        var slice = BatchProfit.SlicesOf(sale, "p1", pieceOption: PackOf6).Single();
        slice.Qty.Should().Be(0.167m);
        BatchProfit.Build([], [slice]).HasUnassigned.Should().BeFalse();
    }

    [Fact]
    public void SlicesOf_PieceLine_PartialReturn_InPacks()
    {
        var sale = J("""{"items":[{"product_id":"p1","quantity":"2","returned_qty":"1","line_total":"240.00","sale_package":"pk4","allocations":[{"batch_id":"b1","qty":"0.5","unit_cost":"400"}]}]}""");
        var slice = BatchProfit.SlicesOf(sale, "p1", pieceOption: PackOf4).Single();
        slice.Qty.Should().Be(0.25m);
        slice.LineTotal.Should().Be(120m);
        slice.Allocations.Sum(a => a.Qty).Should().BeApproximately(0.25, 1e-9);
    }

    [Fact]
    public void SlicesOf_WithoutPieceOption_OrWholePackLine_AsBefore()
    {
        var piece = J("""{"items":[{"product_id":"p1","quantity":"1","line_total":"120.00","sale_package":"pk4","allocations":[{"batch_id":"b1","qty":"0.250","unit_cost":"400"}]}]}""");
        BatchProfit.SlicesOf(piece, "p1").Single().Qty.Should().Be(1m, "штук в пачке не узнать — как раньше");
        var packs = J("""{"items":[{"product_id":"p1","quantity":"2","line_total":"900.00","allocations":[{"batch_id":"b1","qty":"2","unit_cost":"400"}]}]}""");
        BatchProfit.SlicesOf(packs, "p1", pieceOption: PackOf4).Single().Qty.Should().Be(2m, "целые пачки — без пересчёта");
    }

    // ───────────── #0012a: единицы полей строки GET pos/sales (Н-18/Н-19) ─────────────

    [Fact]
    public void PosSalesLine_UnitCostAndCostPrice_ArePerPiece_NotDividedAgain()
    {
        // строка 3 шт из пачки 4 без sale_package (как в GET pos/sales): unit_cost и cost_price — за штуку
        SaleLineCost.Resolve(J("""{"quantity":3,"unit_cost":"100.0000","allocations":[{"batch_id":"b1","qty":"0.75","unit_cost":"400"}]}"""), 3m, 400m, PackOf4)
            .Cost.Should().Be(300m);
        var viaCostPrice = SaleLineCost.Resolve(J("""{"quantity":3,"cost_price":"100.00"}"""), 3m, 400m, PackOf4);
        viaCostPrice.Cost.Should().Be(300m, "cost_price за штуку × 3, без деления на 4");
        viaCostPrice.Source.Should().Be(SaleLineCostSource.LineCostPrice);
    }

    [Fact]
    public void PosSalesLine_Allocations_SumIsLineCost_NotQtyTimesCostPrice()
    {
        var r = SaleLineCost.Resolve(J("""{"quantity":1,"cost_price":"66.67","allocations":[{"batch_id":"b1","qty":"0.167","unit_cost":"400"}]}"""), 1m, 400m, PackOf6);
        r.Cost.Should().Be(66.8m, "Σ qty × unit_cost партий (0,167 × 400), остаток округления не добирается по cost_price");
        r.Source.Should().Be(SaleLineCostSource.Allocations);
        r.Approximate.Should().BeFalse();
    }

    [Fact]
    public void PosSalesLine_PartialAllocations_RestByCostPricePerPiece()
    {
        // 4 шт из пачки 4: партией покрыто 0,5 уп. (2 шт по 100), остаток 2 шт — по cost_price 110 за штуку
        var r = SaleLineCost.Resolve(J("""{"quantity":4,"sale_package":"pk4","cost_price":"110.00","allocations":[{"batch_id":"b1","qty":"0.5","unit_cost":"400"}]}"""), 4m, 999m, PackOf4);
        r.Cost.Should().Be(200m + 220m);
    }

    // 2026-12-22 (ревью Н-26): GET pos/sales без sale_package и без cogs/unit_cost, партии покрыли часть (продажа в минус) — строка штук всё равно опознаётся
    private static readonly ProductPackageOption PackOf6By100 = new() { Id = "pk6b", Name = "штука", QuantityInPackage = 6, Unit = "шт", PieceUnitPrice = 120 };

    [Fact]
    public void PosSalesLine_PartialAllocations_WithoutSalePackage_IsPieceLine_ByPrice()
    {
        // 6 шт из пачки 6 по 600: партией покрыто 0,5 уп. (300), остаток 0,5 уп. по cost_price 100 × 6 → 600, а не 300 + 5,5 × 100 = 850
        var r = SaleLineCost.Resolve(J("""{"quantity":6,"unit_price":"120","cost_price":"100.00","allocations":[{"batch_id":"b1","qty":"0.5","unit_cost":"600"}]}"""), 6m, 600m, PackOf6By100);
        r.Cost.Should().Be(600m);
    }

    [Fact]
    public void PosSalesLine_PartialAllocations_WithoutPrice_IsPieceLine_ByBatchCost()
    {
        var r = SaleLineCost.Resolve(J("""{"quantity":6,"cost_price":"100.00","allocations":[{"batch_id":"b1","qty":"0.5","unit_cost":"600"}]}"""), 6m, 600m, PackOf6By100);
        r.Cost.Should().Be(600m);
    }

    [Fact]
    public void PosSalesLine_PartialAllocations_PackLine_StaysPacks()
    {
        // 6 пачек по цене пачки, партией покрыто 0,5 уп.: строка в пачках — 0,5 × 600 + 5,5 × 600
        var r = SaleLineCost.Resolve(J("""{"quantity":6,"unit_price":"700","cost_price":"600.00","allocations":[{"batch_id":"b1","qty":"0.5","unit_cost":"600"}]}"""), 6m, 600m, PackOf6By100);
        r.Cost.Should().Be(3600m);
    }

    [Fact]
    public void PosSalesLine_NoServerCost_CatalogPerPack_ByLinePrice()
    {
        // ни cogs, ни unit_cost, ни cost_price, ни партий: закупка каталога 400 за пачку; цена строки 120 = цена штуки → 100 за штуку
        SaleLineCost.Resolve(J("""{"quantity":2,"unit_price":"120"}"""), 2m, 400m, PackOf4).Cost.Should().Be(200m);
        SaleLineCost.Resolve(J("""{"quantity":2,"unit_price":"470"}"""), 2m, 400m, PackOf4).Cost.Should().Be(800m, "цена пачки — целые пачки");
        var unknown = SaleLineCost.Resolve(J("""{"quantity":2,"unit_price":"300"}"""), 2m, 400m, PackOf4);
        unknown.Source.Should().Be(SaleLineCostSource.Unknown, "цена ни штуки, ни пачки — не гадаем");
        unknown.Approximate.Should().BeTrue();
    }

    [Fact]
    public void PieceLine_PiecesPerPackUnknown_CostPricePerPiece_OrFullAllocations()
    {
        SaleLineCost.Resolve(J("""{"quantity":2,"sale_package":"other","cost_price":"100.00"}"""), 2m, 400m, PackOf4).Cost.Should().Be(200m);
        var alloc = SaleLineCost.Resolve(J("""{"quantity":2,"sale_package":"other","allocations":[{"batch_id":"b1","qty":"0.5","unit_cost":"400"}]}"""), 2m, 400m, PackOf4);
        alloc.Cost.Should().Be(200m);
        alloc.Source.Should().Be(SaleLineCostSource.Allocations);
    }

    // ───────────── Н-21: запасная себестоимость сводок ─────────────

    [Fact]
    public void CatalogQtyCost_PieceSales_DividedByPiecesInPack()
    {
        SaleLineCost.CatalogQtyCost(3, 360m, 400m, PackOf4, 450).Should().Be(300m, "3 шт по 120 — закупка штуки 100");
        SaleLineCost.CatalogQtyCost(2, 900m, 400m, PackOf4, 450).Should().Be(800m, "2 пачки по 450");
        SaleLineCost.CatalogQtyCost(3, 900m, 400m, PackOf4, 450).Should().BeNull("смесь штук и пачек — единица не известна");
        SaleLineCost.CatalogQtyCost(3, 360m, 400m, null, 0).Should().Be(1200m, "обычный товар — как было");
        SaleLineCost.CatalogQtyCost(3, 360m, 0m, PackOf4, 450).Should().BeNull("закупки нет");
    }

    [Fact]
    public void CategoryProductRow_PieceProduct_CostAndCoverage()
    {
        new CategoryAnalyticsData.ProductRow("p", "Сигареты", "Табак", 3, 360m, 400m, 0, PieceOption: PackOf4, PackPrice: 450).Cost.Should().Be(300m);
        var mixed = new CategoryAnalyticsData.ProductRow("p", "Сигареты", "Табак", 3, 900m, 400m, 0, PieceOption: PackOf4, PackPrice: 450);
        mixed.HasCost.Should().BeFalse("себестоимость неизвестна — покрытие уменьшается, а не «штуки × пачка»");
        // 2026-12-23 (аудит владельца №3): неизвестная себестоимость — не «≈» (оценки нет), а меньшее покрытие; «≈» — только расчёт по закупке карточки
        mixed.CostApprox.Should().BeFalse();
        new CategoryAnalyticsData.ProductRow("p", "Хлеб", "", 3, 90m, 20m, 0).Cost.Should().Be(60m);
    }
}

/// <summary>2026-12-22 (ревью Fable Н-22): акция офлайн — «не ниже закупки» для штук из пачки сравнивается с закупкой ШТУКИ.</summary>
[Collection("UserPreferences")]
public sealed class PromoPiecePurchaseTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 27, 12, 0, 0, TimeSpan.FromHours(6));

    public PromoPiecePurchaseTests()
    {
        PromoV2Cart.EnabledOverride = true;
        PromoV2Cart.Clock = () => Noon;
        PromoProductInfo.ResetForTests();
    }

    public void Dispose()
    {
        PromoV2Cart.EnabledOverride = null;
        PromoV2Cart.Clock = () => DateTimeOffset.UtcNow;
        PromoV2Cart.PieceOptionLookup = PromoV2Cart.DefaultPieceOptionLookup;
        PromoV2Store.SetForTests(null);
        PromoProductInfo.ResetForTests();
    }

    private static decimal DiscountOf(string? salePackageId, ProductPackageOption? option)
    {
        var pid = Guid.NewGuid().ToString();
        var rule = $$$"""{"id":"a","title":"-50%","status":"active","kind":"percent","params":{"percent":50},"scope":{"products":["{{{pid}}}"]}}""";
        var state = new PromoV2Store.State
        {
            RawPromotions = (JsonArray)JsonNode.Parse("[" + rule + "]")!,
            Rules = [PromoV2Engine.Rule.Parse(JsonDocument.Parse(rule).RootElement)!],
        };
        PromoV2Store.SetForTests(state);
        PromoProductInfo.Set(pid, new PromoProductInfo.Info(null, null, 400m)); // закупка пачки по 4
        PromoV2Cart.PieceOptionLookup = id => id == pid ? option : null;
        var line = new JsonObject { ["product_id"] = pid, ["quantity"] = 1, ["unit_price"] = 120, ["product_name"] = "Сигареты" };
        if (salePackageId is not null)
            line["sale_package_id"] = salePackageId;
        var root = new JsonObject { ["items"] = new JsonArray(line) };
        PromoV2Cart.Apply(root, Noon);
        return line[PromoV2Cart.LineField] is JsonObject stamp ? (decimal)stamp["discount"]!.GetValue<double>() : 0m;
    }

    [Fact]
    public void PieceLine_CappedByPiecePurchase_NotPackPurchase()
    {
        var pack = new ProductPackageOption { Id = "pk4", QuantityInPackage = 4, PieceUnitPrice = 120 };
        DiscountOf("pk4", pack).Should().Be(20m, "120 − 100 (закупка штуки = 400 / 4); раньше скидка срезалась до 0");
    }

    [Fact]
    public void UnknownPackage_KeepsPackPurchase_AsBefore()
    {
        DiscountOf("other", new ProductPackageOption { Id = "pk4", QuantityInPackage = 4, PieceUnitPrice = 120 }).Should().Be(0m, "штук в пачке не узнать — защита по закупке пачки");
        DiscountOf(null, null).Should().Be(0m, "строка без упаковки — как раньше");
    }
}

/// <summary>2026-12-22 (ответ бэкенда #0012a): сервер сравнивает остаток строго (400 insufficient_stock) — последняя штука пачки с хвостом округления уходит с allow_negative_stock;
/// реальная нехватка — тело как раньше; ответ 400 — понятным текстом.</summary>
[Collection("UserPreferences")]
public sealed class PackTailAllowNegativeTests : IDisposable
{
    private readonly bool _sell = UserPreferences.Instance.SellWithoutStock;
    private readonly Func<string, CatalogProductTileVm?> _lookup = NegativeStockPolicy.TileLookup;
    private readonly Dictionary<string, CatalogProductTileVm> _tiles = new();

    public PackTailAllowNegativeTests()
    {
        UserPreferences.Instance.SellWithoutStock = false;
        NegativeStockPolicy.TileLookup = id => _tiles.TryGetValue(id, out var t) ? t : null;
    }

    public void Dispose()
    {
        UserPreferences.Instance.SellWithoutStock = _sell;
        NegativeStockPolicy.TileLookup = _lookup;
    }

    private string Tile(double stockPacks, int perPack = 6)
    {
        var id = Guid.NewGuid().ToString();
        _tiles[id] = new CatalogProductTileVm(id, "Сигареты", "120.00 сом", false)
        {
            Unit = "шт", Quantity = stockPacks, PieceOption = new ProductPackageOption { Id = "pk" + perPack, QuantityInPackage = perPack, PieceUnitPrice = 20 },
        };
        return id;
    }

    private static JsonObject Body(params (string Product, string Qty, string? Pack)[] lines)
    {
        var items = new JsonArray();
        foreach (var (p, q, pack) in lines)
        {
            var o = new JsonObject { ["product"] = p, ["qty"] = q, ["price"] = "20.00" };
            if (pack is not null)
                o[QuickCheckoutBody.SalePackageField] = pack;
            items.Add(o);
        }
        return new JsonObject { ["items"] = items };
    }

    [Fact]
    public void LastPieceWithRoundingTail_True()
    {
        var id = Tile(0.165);
        NegativeStockPolicy.PackTailShortage(Body((id, "1", "pk6"))).Should().BeTrue("нужно 0,1667 уп., есть 0,165 — хвост меньше полштуки");
    }

    [Fact]
    public void EnoughStock_OrRealShortage_OrOtherProductShort_False()
    {
        NegativeStockPolicy.PackTailShortage(Body((Tile(1), "1", "pk6"))).Should().BeFalse("остатка хватает — поле не нужно");
        NegativeStockPolicy.PackTailShortage(Body((Tile(0.165), "2", "pk6"))).Should().BeFalse("не хватает целой штуки");
        var plainShort = Guid.NewGuid().ToString();
        _tiles[plainShort] = new CatalogProductTileVm(plainShort, "Хлеб", "30.00 сом", false) { Unit = "шт", Quantity = 0 };
        NegativeStockPolicy.PackTailShortage(Body((Tile(0.165), "1", "pk6"), (plainShort, "1", null))).Should().BeFalse("другому товару не хватает — разрешать минус нельзя");
        NegativeStockPolicy.PackTailShortage(Body((Guid.NewGuid().ToString(), "1", "pk6"))).Should().BeFalse("товар не известен кассе");
        NegativeStockPolicy.PackTailShortage(Body((Tile(0.165), "1", "pkX"))).Should().BeFalse("упаковка не совпала");
    }

    [Fact]
    public void PackAndPiecesOfSameProduct_SummedInPacks()
    {
        var id = Tile(1.165);
        NegativeStockPolicy.PackTailShortage(Body((id, "1", null), (id, "1", "pk6"))).Should().BeTrue("1 уп. + 1 шт = 1,1667 при 1,165");
    }

    [Fact]
    public void TryBuild_SetsAllowNegative_OnlyForTail_AndNotForQueueReplay()
    {
        var id = Tile(0.165);
        var cart = new JsonObject
        {
            ["items"] = new JsonArray(new JsonObject
            {
                ["product_id"] = id, ["sale_package_id"] = "pk6", ["server_is_weight"] = false, ["product_name"] = "Сигареты шт", ["quantity"] = 1, ["unit_price"] = 20, ["line_total"] = 20,
            }),
        }.ToJsonString();
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PosCheckoutSalePackage);
        try
        {
            var live = QuickCheckoutBody.TryBuild(cart, "cash", "20", null, null, Guid.NewGuid().ToString(), null, false, null, false, out var why);
            live.Should().NotBeNull(why);
            // 2026-12-23 (аудит №3 кассы, п. 5): флаг ставит оплата после сверки свежих серверных остатков (PackTailShortageVerifiedAsync), а не сборка тела по местному остатку.
            live![NegativeStockPolicy.BodyField].Should().BeNull();
            NegativeStockPolicy.PackTailShortage(live).Should().BeTrue("по местному остатку не хватает лишь хвоста");
            live[NegativeStockPolicy.BodyField] = true;
            QuickCheckoutBody.Fingerprint(live.ToJsonString()).Should().NotContain(NegativeStockPolicy.BodyField, "ключ повтора от поля не зависит");

            var replay = QuickCheckoutBody.TryBuild(cart, "cash", "20", null, null, Guid.NewGuid().ToString(), null, false, null, false, out _, keepExpenseLines: true);
            replay![NegativeStockPolicy.BodyField].Should().BeNull("досылка очереди — местный остаток уже уменьшен, тело как раньше");

            _tiles[id] = _tiles[id].With(1.0);
            QuickCheckoutBody.TryBuild(cart, "cash", "20", null, null, Guid.NewGuid().ToString(), null, false, null, false, out _)![NegativeStockPolicy.BodyField]
                .Should().BeNull("остатка хватает");
        }
        finally
        {
            ServerCapabilities.ResetMemoryForTests();
        }
    }

    [Fact]
    public void InsufficientStock400_FriendlyText()
    {
        var lang = UserPreferences.Instance.Language;
        UserPreferences.Instance.Language = AppLanguage.Russian;
        try
        {
            var payload = JsonDocument.Parse("""{"code":"insufficient_stock","detail":"Недостаточно остатка","errors":[{"product_name":"Сигареты","available":"0.165","requested":"0.167"}]}""").RootElement.Clone();
            var ex = new ApiException("Недостаточно остатка", 400, payload);
            var text = PaymentErrorMessages.ForCashier(ex);
            text.Should().Contain("не хватает товара").And.Contain("«Сигареты»").And.Contain("есть 0.165").And.Contain("нужно 0.167").And.Contain("Товары в чеке сохранены");
            ServerErrorCodes.Friendly(ex).Should().Be(text);
            ServerErrorCodes.InsufficientStockText(new ApiException("x", 400, JsonDocument.Parse("""{"code":"duplicate_line"}""").RootElement.Clone())).Should().BeNull();
        }
        finally
        {
            UserPreferences.Instance.Language = lang;
        }
    }
}

internal static class PackTailTileExtensions
{
    public static CatalogProductTileVm With(this CatalogProductTileVm t, double quantity) =>
        new(t.Id, t.Title, t.PriceLine, false) { Unit = t.Unit, Quantity = quantity, PieceOption = t.PieceOption };
}
