using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Helpers;

namespace NurMarketKassa.Tests.Audit10;

/// <summary>2026-12-24 (независимый аудит кассы №10, Б1/Б2): остаток из stock[] ответа оплаты — только из явного поля «после чека» и с вычетом неотправленных чеков;
/// товар в чеке, который сейчас отправляется, не трогаем. Тесты — на временной папке данных (tools/qa/test-safe.ps1).</summary>
[Collection("ServerFeatures")]
public sealed class KassaAudit10CheckoutStockTests : IDisposable
{
    private readonly List<string> _tiles = new();
    private readonly List<string> _queue = new();

    public KassaAudit10CheckoutStockTests()
    {
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PackPiecesExact);
        StockSyncService.ResetRememberedForTests();
    }

    public void Dispose()
    {
        CatalogCacheService.Products.RemoveAll(t => _tiles.Contains(t.Id));
        try { OfflineDatabase.RemoveIds(_queue); } catch (Exception) { /* временная база */ }
        FeedStockGuard.InvalidateSnapshot();
        StockSyncService.ResetRememberedForTests();
        ServerCapabilities.SetFeaturesForTests();
    }

    private CatalogProductTileVm Tile(double qty)
    {
        var id = Guid.NewGuid().ToString();
        _tiles.Add(id);
        var tile = new CatalogProductTileVm(id, "Пирожок", "30.00 сом", false) { Unit = "шт", Quantity = qty };
        CatalogCacheService.Products.Add(tile);
        return tile;
    }

    private OfflineSaleEntry Queue(string productId, double qty)
    {
        var e = new OfflineSaleEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            PaymentMethod = "cash",
            CashReceived = "100",
            CartJson = new JsonObject { ["items"] = new JsonArray(new JsonObject { ["product_id"] = productId, ["product_name"] = "Пирожок", ["quantity"] = qty, ["unit_price"] = 30.0 }) }.ToJsonString(),
            CreatedAt = DateTimeOffset.Now,
        };
        OfflinePendingSalesStore.Append(e);
        _queue.Add(e.Id);
        FeedStockGuard.InvalidateSnapshot();
        return e;
    }

    private static JsonElement Answer(string id, string field, string value) =>
        JsonDocument.Parse("{\"stock\":[{\"product_id\":\"" + id + "\",\"" + field + "\":" + value + "}]}").RootElement.Clone();

    // 2026-12-24 (ответ бэкенда #0022a): формат stock[] согласован — строка ровно {product_id, quantity}, quantity — остаток ПОСЛЕ чека. Прежняя проверка
    // «quantity не читаем» (догадка аудита №10, Б2) заменена: читается только quantity, догадочные поля (qty_after, stock_after…) больше не читаются.
    [Fact]
    public void StockRow_OnlyProductIdAndQuantity()
    {
        StockSyncService.CheckoutStockQuantityField.Should().Be("quantity");
        StockSyncService.ParseCheckoutStock(JsonDocument.Parse(
                "{\"items\":[{\"product_id\":\"a\",\"quantity\":\"2.000\"}],\"stock\":[{\"product_id\":\"a\",\"quantity\":\"124.688\"},{\"product_id\":\"b\",\"quantity\":\"-1.500\"},{\"product_id\":\"c\",\"stock_after\":\"4.5\"},{\"id\":\"d\",\"quantity\":3}],\"stock_variants\":[{\"variant_id\":\"v\",\"quantity\":\"1\"}]}").RootElement)
            .Should().BeEquivalentTo(new[] { ("a", 124.688), ("b", -1.5) }, "только product_id + quantity; отрицательный — как пришёл; items[] и stock_variants не читаются");

        var tile = Tile(10);
        StockSyncService.ApplyCheckoutResponseStock(Answer(tile.Id, "quantity", "\"2.000\"")).Should().Be(1);
        tile.Quantity.Should().Be(2);
        StockSyncService.ApplyCheckoutResponseStock(JsonDocument.Parse("{\"replayed\":true,\"sale\":{\"id\":\"s\"}}").RootElement).Should().Be(0, "повтор (200) без stock[] — остаток не трогаем");
        tile.Quantity.Should().Be(2);
    }

    [Fact]
    public void StockAfterCheckout_MinusUnsentReceiptsOfSameProduct()
    {
        var tile = Tile(10);
        Queue(tile.Id, 2);

        StockSyncService.ApplyCheckoutResponseStock(Answer(tile.Id, "quantity", "\"7.000\"")).Should().Be(1); // 2026-12-24 (#0022a): поле quantity
        tile.Quantity.Should().Be(5, "сервер 7 минус 2 в неотправленном чеке этого ПК — как во всех остальных местах (WithUnsent)");
    }

    [Fact]
    public void StockAfterCheckout_ProductInReceiptBeingSent_LeftAlone()
    {
        var tile = Tile(10);
        var e = Queue(tile.Id, 2);
        OfflinePendingSalesStore.MarkSyncing(e.Id).Should().BeTrue();
        FeedStockGuard.InvalidateSnapshot();

        StockSyncService.ApplyCheckoutResponseStock(Answer(tile.Id, "quantity", "\"7.000\"")).Should().Be(0, "чек этого товара сейчас отправляется — остаётся местное вычитание"); // 2026-12-24 (#0022a)
        tile.Quantity.Should().Be(10);
    }

    [Fact]
    public void QueueSnapshot_ConcurrentCalls_BuildOnce()
    {
        FeedStockGuard.InvalidateSnapshot();
        var before = Volatile.Read(ref FeedStockGuard.SnapshotBuildsForTests);
        Parallel.For(0, 8, _ => FeedStockGuard.QueueSnapshot());
        (Volatile.Read(ref FeedStockGuard.SnapshotBuildsForTests) - before).Should().BeLessThanOrEqualTo(2,
            "одновременные вызовы (лента и путь оплаты) ждут один снимок, а не читают очередь каждый (П1); запас 1 — на изменение очереди соседним тестом");
    }
}

/// <summary>2026-12-24 (аудит №10, П2/Ф1, Б4): свежие остатки хвоста пачки — одним запросом ?ids=; общий разборщик тела чека.</summary>
[Collection("UserPreferences")]
public sealed class KassaAudit10PackTailTests : IDisposable
{
    private readonly bool _sell = UserPreferences.Instance.SellWithoutStock;
    private readonly Func<string, CatalogProductTileVm?> _lookup = NegativeStockPolicy.TileLookup;
    private readonly Func<string, CancellationToken, Task<double?>> _fetch = NegativeStockPolicy.ServerStockFetch;
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<Dictionary<string, double>?>> _batch = NegativeStockPolicy.ServerStockBatchFetch;
    private readonly Dictionary<string, CatalogProductTileVm> _tiles = new();
    private int _single;

    public KassaAudit10PackTailTests()
    {
        UserPreferences.Instance.SellWithoutStock = false;
        NegativeStockPolicy.TileLookup = id => _tiles.TryGetValue(id, out var t) ? t : null;
        NegativeStockPolicy.ServerStockFetch = (_, _) =>
        {
            Interlocked.Increment(ref _single);
            return Task.FromResult<double?>(null);
        };
    }

    public void Dispose()
    {
        UserPreferences.Instance.SellWithoutStock = _sell;
        NegativeStockPolicy.TileLookup = _lookup;
        NegativeStockPolicy.ServerStockFetch = _fetch;
        NegativeStockPolicy.ServerStockBatchFetch = _batch;
    }

    private string Cigarettes(double packs)
    {
        var id = Guid.NewGuid().ToString();
        _tiles[id] = new CatalogProductTileVm(id, "Сигареты", "120.00 сом", false)
        {
            Unit = "шт", Quantity = packs, PieceOption = new ProductPackageOption { Id = "pk6", QuantityInPackage = 6, PieceUnitPrice = 20 },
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
    public async Task PackTail_FreshStocks_OneBatchRequest()
    {
        var a = Cigarettes(0.165);
        var b = Cigarettes(0.165);
        var batches = 0;
        NegativeStockPolicy.ServerStockBatchFetch = (ids, _) =>
        {
            Interlocked.Increment(ref batches);
            ids.Should().BeEquivalentTo([a, b]);
            return Task.FromResult<Dictionary<string, double>?>(new Dictionary<string, double> { [a] = 0.165, [b] = 0.165 });
        };

        (await NegativeStockPolicy.PackTailShortageVerifiedAsync(Body((a, "1", "pk6"), (b, "1", "pk6")))).Should().BeTrue();
        batches.Should().Be(1, "остатки всего чека — одним запросом products/list/?ids=");
        _single.Should().Be(0, "по одной карточке не ходим");
    }

    [Fact]
    public async Task PackTail_ProductMissingInBatch_NoFlag_AndWithoutBatch_OldPath()
    {
        var a = Cigarettes(0.165);
        var b = Cigarettes(0.165);
        NegativeStockPolicy.ServerStockBatchFetch = (_, _) => Task.FromResult<Dictionary<string, double>?>(new Dictionary<string, double> { [a] = 0.165 });
        (await NegativeStockPolicy.PackTailShortageVerifiedAsync(Body((a, "1", "pk6"), (b, "1", "pk6")))).Should().BeFalse("товара нет в ответе — удалён/в архиве: флаг не ставим");

        NegativeStockPolicy.ServerStockBatchFetch = (_, _) => Task.FromResult<Dictionary<string, double>?>(null);
        (await NegativeStockPolicy.PackTailShortageVerifiedAsync(Body((a, "1", "pk6")))).Should().BeFalse("одиночный источник вернул null");
        _single.Should().Be(1, "пачкой нельзя (нет признака) — прежний путь по одной");
    }

    [Fact]
    public void BodyParser_SameRulesInAllThreeChecks()
    {
        NegativeStockPolicy.LocalStockSyncedUtc = () => DateTime.UtcNow;
        try
        {
            var cig = Cigarettes(0.165);
            // упаковка строки не совпадает с упаковкой «поштучно» карточки
            var wrongPack = Body((cig, "6", "other")); // 6 штук = целая пачка при остатке 0,165
            NegativeStockPolicy.PackTailShortage(wrongPack).Should().BeFalse("хвост пачки — только при совпадении id упаковки");
            NegativeStockPolicy.LocalShortage(wrongPack).Should().ContainSingle("предупреждение без связи считает штуки в пачках, как раньше");
            NegativeStockPolicy.WhyWaitForServerStock(wrongPack).Should().NotBeNull();

            NegativeStockPolicy.WhyWaitForServerStock(Body(("", "1", null))).Should().Contain("без товара");
            NegativeStockPolicy.WhyWaitForServerStock(Body((Guid.NewGuid().ToString(), "1", null))).Should().Contain("не найден");
            NegativeStockPolicy.WhyWaitForServerStock(Body((cig, "x", null))).Should().Contain("количество");
            NegativeStockPolicy.LocalShortage(Body((cig, "x", null), (Guid.NewGuid().ToString(), "1", null))).Should().BeEmpty("неразобранные строки предупреждение пропускает");
        }
        finally
        {
            NegativeStockPolicy.LocalStockSyncedUtc = () => CatalogCacheService.LastSyncTime?.ToUniversalTime();
        }
    }
}

/// <summary>2026-12-24 (аудит №10, Ф1): сверка цен перед оплатой — одним запросом ?ids= на все товары чека; без пачки — по одному, как раньше.</summary>
[Collection("UserPreferences")]
public sealed class KassaAudit10PriceSyncTests
{
    private static CartService CartWith(params string[] ids)
    {
        var cart = new CartService();
        CartTestHelper.StartEmptyCart(cart);
        foreach (var id in ids)
            cart.AddItem(CartTestHelper.CreateProduct(id, "Товар " + id, 100m), 1);
        return cart;
    }

    private static JsonElement Card(string id, double price) =>
        JsonDocument.Parse("{\"id\":\"" + id + "\",\"price\":\"" + price.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"}").RootElement.Clone();

    [Fact]
    public async Task PriceSync_Batch_OneRequestForAllLines()
    {
        CartPriceSync.Invalidate();
        var a = Guid.NewGuid().ToString();
        var b = Guid.NewGuid().ToString();
        using var cart = CartWith(a, b);
        var single = 0;
        var batches = 0;
        var outcome = await CartPriceSync.RefreshAsync(cart,
            (_, _) => { Interlocked.Increment(ref single); return Task.FromResult<JsonElement?>(null); },
            offline: false, budget: TimeSpan.FromSeconds(3), force: true,
            batchFetch: (ids, _) =>
            {
                Interlocked.Increment(ref batches);
                return Task.FromResult<List<JsonElement>?>([Card(a, 120), Card(b, 100)]);
            });

        batches.Should().Be(1);
        single.Should().Be(0, "по одной карточке не ходим");
        outcome.Changes.Should().ContainSingle(c => c.ProductId == a && c.NewPrice == 120);
    }

    [Fact]
    public async Task PriceSync_BatchUnavailable_FallsBackToSingle()
    {
        CartPriceSync.Invalidate();
        var a = Guid.NewGuid().ToString();
        var b = Guid.NewGuid().ToString();
        using var cart = CartWith(a, b);
        var single = 0;
        var outcome = await CartPriceSync.RefreshAsync(cart,
            (id, _) => { Interlocked.Increment(ref single); return Task.FromResult<JsonElement?>(Card(id, id == a ? 90 : 100)); },
            offline: false, budget: TimeSpan.FromSeconds(3), force: true,
            batchFetch: (_, _) => Task.FromResult<List<JsonElement>?>(null));

        single.Should().Be(2, "пачкой нельзя — по одной, как раньше");
        outcome.Changes.Should().ContainSingle(c => c.ProductId == a && c.NewPrice == 90);
    }
}

/// <summary>2026-12-24 (аудит №10, О4/О5): снятие отметки «кодов нет» сохраняется на диск; отметка полного прохода с кодами живёт 30 дней.</summary>
[Collection("UserPreferences")]
public sealed class KassaAudit10CodeBackfillTests : IDisposable
{
    private readonly TimeSpan _delay = ProductCodeBackfill.SaveDelay;

    public KassaAudit10CodeBackfillTests()
    {
        ProductCodeBackfill.ResetDiskForTests();
        ProductCodeBackfill.SaveDelay = TimeSpan.Zero;
    }

    public void Dispose()
    {
        ProductCodeBackfill.SaveDelay = _delay;
        ProductCodeBackfill.ResetDiskForTests();
    }

    [Fact]
    public async Task DroppedMark_IsSavedToDisk_WithoutPieceBackfill()
    {
        var id = Guid.NewGuid().ToString();
        ProductCodeBackfill.RememberOnDiskForTests(id, JsonDocument.Parse("{\"id\":\"" + id + "\",\"updated_at\":\"2026-12-24T10:00:00Z\"}").RootElement);
        ProductCodeBackfill.SaveDisk();

        ProductCodeBackfill.NoteServerUpdatedAt(id, "2026-12-24T11:00:00Z");
        for (var i = 0; i < 50 && (AtomicFile.ReadAllText(ProductCodeBackfill.DiskPath) ?? "").Contains(id, StringComparison.Ordinal); i++)
            await Task.Delay(40);

        ProductCodeBackfill.ResetDiskForTests(); // «перезапуск»
        ProductCodeBackfill.TriedOnDisk(id).Should().BeFalse("снятие отметки лентой записано на диск — после перезапуска она не возвращается");
    }

    [Fact]
    public void FullWalkMark_Lives30Days_OtherMarks7()
    {
        ProductCodeBackfill.FullWalkTtl.Should().Be(TimeSpan.FromDays(30));
        var id = Guid.NewGuid().ToString();
        var tenDaysAgo = DateTime.UtcNow.AddDays(-10).ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        var account = ServerCapabilities.AccountKey();
        var root = new JsonObject
        {
            ["v"] = 1,
            ["accounts"] = new JsonObject
            {
                [account] = new JsonObject
                {
                    [ProductCodeBackfill.FullWalkKey] = new JsonObject { ["u"] = null, ["at"] = tenDaysAgo },
                    [id] = new JsonObject { ["u"] = null, ["at"] = tenDaysAgo },
                },
            },
        };
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ProductCodeBackfill.DiskPath)!);
        AtomicFile.WriteAllText(ProductCodeBackfill.DiskPath, root.ToJsonString());
        ProductCodeBackfill.ResetDiskForTests();

        ProductCodeBackfill.TriedOnDisk(ProductCodeBackfill.FullWalkKey).Should().BeTrue("проход 10 дней назад — каталог заново не листаем (срок 30 дней)");
        ProductCodeBackfill.TriedOnDisk(id).Should().BeFalse("отметка «кодов нет» у товара — прежние 7 дней");
    }
}
