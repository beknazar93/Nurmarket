using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Catalog;

/// <summary>2026-12-04 (1.18.2, задача 5 «массовые действия над товарами склада»): расчёт новых цен, защита от двойного «+10 %», потерянный ответ, остановка без связи,
/// архив только без остатка, выгрузка в Excel (закупка — только по праву). Сервер — подставной в памяти.</summary>
[Collection("BackgroundReceivingQueue")] // каталог в памяти и ServerOutageMonitor — общие
public sealed class ProductBulkTests : IDisposable
{
    private readonly List<CatalogProductTileVm> _saved = CatalogCacheService.Products.ToList();
    private readonly Action<IReadOnlyList<string>> _refresh = ProductBulk.Refresh;
    private readonly TimeSpan _pause = ProductBulk.RetryPause;
    private readonly List<string> _refreshed = [];
    private readonly ICatalogApiService _api;
    private readonly Server _server;

    public class Server : DispatchProxy
    {
        public Dictionary<string, (double Price, double Purchase, double Stock)> Cards = new();
        public List<(string Id, IReadOnlyDictionary<string, object?> Fields)> Patched = [];
        public List<string> Archived = [];
        public List<string> Categories = [];
        public Queue<(Exception Error, bool Reached)> PatchFailures = new();
        public Dictionary<string, string?> CategoryOf = new();
        public bool IgnoresNullCategory;
        public List<string> Cleared = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case nameof(ICatalogApiService.ProductsDetailAsync):
                    var c = Cards[(string)args![0]!];
                    var json = JsonSerializer.Serialize(new { price = c.Price.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture), purchase_price = c.Purchase, quantity = c.Stock,
                        category = CategoryOf.GetValueOrDefault((string)args![0]!) });
                    return Task.FromResult<JsonElement?>(JsonDocument.Parse(json).RootElement.Clone());
                case nameof(ICatalogApiService.PatchProductFieldsAsync):
                    var id = (string)args![0]!;
                    var fields = (IReadOnlyDictionary<string, object?>)args[1]!;
                    var failure = PatchFailures.Count > 0 ? PatchFailures.Dequeue() : ((Exception Error, bool Reached)?)null;
                    if (failure is null || failure.Value.Reached)
                    {
                        Patched.Add((id, fields));
                        if (fields.TryGetValue("price", out var p))
                            Cards[id] = Cards[id] with { Price = double.Parse((string)p!, System.Globalization.CultureInfo.InvariantCulture) };
                    }
                    return failure is null ? Task.FromResult(default(JsonElement)) : Task.FromException<JsonElement>(failure.Value.Error);
                case nameof(ICatalogApiService.ClearProductCategoryAsync): // 2026-12-04: bulk-update {ids, category: null}
                    var ids = (IReadOnlyList<string>)args![0]!;
                    Cleared.Add(string.Join(",", ids));
                    if (!IgnoresNullCategory)
                        foreach (var cleared in ids)
                            CategoryOf.Remove(cleared);
                    return Task.CompletedTask;
                case nameof(ICatalogApiService.CreateCategoryAsync):
                    Categories.Add((string)args![0]!);
                    return Task.CompletedTask;
                case nameof(ICatalogApiService.ArchiveProductAsync):
                    Archived.Add((string)args![0]!);
                    return Task.CompletedTask;
                default:
                    throw new NotSupportedException(targetMethod.Name);
            }
        }
    }

    public ProductBulkTests()
    {
        _api = DispatchProxy.Create<ICatalogApiService, Server>();
        _server = (Server)(object)_api;
        CatalogCacheService.Products.Clear();
        ServerOutageMonitor.ResetForTests();
        ProductBulk.Refresh = ids => _refreshed.AddRange(ids);
        ProductBulk.RetryPause = TimeSpan.Zero;
    }

    public void Dispose()
    {
        ProductBulk.Refresh = _refresh;
        ProductBulk.RetryPause = _pause;
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
        ServerOutageMonitor.ResetForTests();
    }

    private CatalogProductTileVm Product(string id, double price, double purchase = 0, double stock = 0, string? category = null)
    {
        var tile = new CatalogProductTileVm("bulk-" + id, "Товар " + id, price.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " сом", false)
        { Unit = "шт", PurchasePrice = purchase, Quantity = stock, Category = category };
        CatalogCacheService.Products.Add(tile);
        _server.Cards[tile.Id] = (price, purchase, stock);
        return tile;
    }

    [Fact] // 2026-12-04: «Без категории» — bulk-update category: null (PATCH товара сервер игнорирует) и проверка по перечитанной карточке
    public async Task Clearing_the_category_is_confirmed_by_the_card()
    {
        var a = Product("a", 10, category: "Напитки");
        var b = Product("b", 10);
        _server.CategoryOf[a.Id] = "c1";
        LocalProductRepository.Instance.UpsertFromTiles([a]);

        var report = await ProductBulk.SetCategoryAsync(_api, [a, b], ProductBulk.ClearCategory, create: false, "тест");

        report.DoneIds.Should().Equal(a.Id);
        report.Skipped.Should().ContainSingle().Which.Title.Should().Be(b.Title);
        _server.Cleared.Should().Equal(a.Id);
        _server.Patched.Should().BeEmpty("PATCH товара категорию не снимает");
        _server.Categories.Should().BeEmpty("служебный выбор не создаёт категорию");
        a.Category.Should().BeNull("локальный каталог обновляется сразу");
        LocalProductRepository.Instance.LoadTileCopy(a.Id)!.Category.Should().BeNull();
        LocalProductRepository.Instance.DeleteProduct(a.Id);
    }

    [Fact]
    public async Task Clearing_the_category_the_server_ignores_is_reported_and_not_repeated()
    {
        var a = Product("a", 10, category: "Напитки");
        var b = Product("b", 10, category: "Напитки");
        _server.CategoryOf[a.Id] = _server.CategoryOf[b.Id] = "c1";
        _server.IgnoresNullCategory = true;

        var report = await ProductBulk.SetCategoryAsync(_api, [a, b], ProductBulk.ClearCategory, create: false, "тест");

        report.DoneIds.Should().BeEmpty();
        report.Skipped.Should().HaveCount(2).And.OnlyContain(s => s.Why.Contains("NurCRM"));
        _server.Cleared.Should().ContainSingle("остальные товары не отправляются, раз сервер не снял у первого");
        a.Category.Should().Be("Напитки", "сервер не снял — в кассе категория остаётся");
    }

    [Fact] // 2026-12-04: во 2-й строке файла — «Категория: …», а не «Период: …»
    public void Export_subtitle_names_the_category_not_a_period()
    {
        var meta = new ReportMeta("Товары", "Магазин", "Напитки", DateTime.Now, null, null);

        (meta with { PeriodLabel = "Категория" }).Subtitle.Should().Contain("Категория: Напитки").And.NotContain("Период");
        (meta with { PeriodLabel = "" }).Subtitle.Should().EndWith("Напитки").And.NotContain(":");
        meta.Subtitle.Should().Contain(ReportLabels.Period + ": Напитки", "остальные отчёты не меняются");
    }

    private static ProductBulk.PriceRule Rule(ProductBulk.PriceMode mode, double value, double step = 1) => new(mode, value, step);

    [Fact]
    public void New_price_by_percent_amount_markup_and_one_for_all()
    {
        var p = Product("a", 99, 60);

        ProductBulk.Plan(p, Rule(ProductBulk.PriceMode.Percent, 10)).NewPrice.Should().Be(109);
        ProductBulk.Plan(p, Rule(ProductBulk.PriceMode.Percent, 10, 0)).NewPrice.Should().Be(108.9);
        ProductBulk.Plan(p, Rule(ProductBulk.PriceMode.Percent, 10, 5)).NewPrice.Should().Be(110);
        ProductBulk.Plan(p, Rule(ProductBulk.PriceMode.Amount, -4.5, 0)).NewPrice.Should().Be(94.5);
        ProductBulk.Plan(p, Rule(ProductBulk.PriceMode.Markup, 25, 10)).NewPrice.Should().Be(80);
        ProductBulk.Plan(p, Rule(ProductBulk.PriceMode.Same, 55.55, 10)).NewPrice.Should().Be(55.55, "одну цену всем не округляем");
        ProductBulk.Plan(p, Rule(ProductBulk.PriceMode.Same, 50)).BelowPurchase.Should().BeTrue();
        ProductBulk.Plan(p, Rule(ProductBulk.PriceMode.Percent, 10)).BelowPurchase.Should().BeFalse();

        ProductBulk.Plan(p, Rule(ProductBulk.PriceMode.Same, 99)).Skip.Should().Be(ProductBulk.Skip.Unchanged);
        ProductBulk.Plan(p, Rule(ProductBulk.PriceMode.Amount, -200)).Skip.Should().Be(ProductBulk.Skip.NotPositive);
        ProductBulk.Plan(p, Rule(ProductBulk.PriceMode.Same, 100_000_000)).Skip.Should().Be(ProductBulk.Skip.TooBig);
        ProductBulk.Plan(Product("b", 0), Rule(ProductBulk.PriceMode.Percent, 10)).Skip.Should().Be(ProductBulk.Skip.NoPrice);
        ProductBulk.Plan(Product("c", 10), Rule(ProductBulk.PriceMode.Markup, 10)).Skip.Should().Be(ProductBulk.Skip.NoPurchase);
    }

    [Fact]
    public async Task Prices_are_written_with_markup_and_a_price_changed_on_the_server_is_left_alone()
    {
        var a = Product("a", 100, 80);
        var b = Product("b", 100, 50);
        _server.Cards[b.Id] = (130, 50, 0); // на сервере цену уже поменяли
        var rows = new[] { a, b }.Select(p => ProductBulk.Plan(p, Rule(ProductBulk.PriceMode.Percent, 10))).ToList();

        var report = await ProductBulk.SetPricesAsync(_api, rows, "Айгуль");

        report.DoneIds.Should().Equal(a.Id);
        report.Skipped.Should().ContainSingle().Which.Why.Should().Contain("130");
        report.StoppedWhy.Should().BeNull();
        _server.Patched.Single().Fields["price"].Should().Be("110");
        _server.Patched.Single().Fields["markup_percent"].Should().Be("37.5");
        _refreshed.Should().Equal(a.Id);

        // повторный запуск того же плана (каталог ещё не обновился) второй раз не поднимает
        var again = await ProductBulk.SetPricesAsync(_api, rows, "Айгуль");
        again.DoneIds.Should().BeEmpty();
        _server.Patched.Should().HaveCount(1);
    }

    [Fact]
    public async Task Lost_answer_is_checked_and_too_many_requests_are_repeated()
    {
        var a = Product("a", 100);
        var b = Product("b", 100);
        _server.PatchFailures.Enqueue((new HttpRequestException("обрыв"), true)); // записалось, ответ потерялся
        _server.PatchFailures.Enqueue((new ApiException("слишком часто", 429), false));
        var rows = new[] { a, b }.Select(p => ProductBulk.Plan(p, Rule(ProductBulk.PriceMode.Amount, 5))).ToList();

        var report = await ProductBulk.SetPricesAsync(_api, rows, null);

        report.DoneIds.Should().Equal(a.Id, b.Id);
        report.Skipped.Should().BeEmpty();
        _server.Cards[a.Id].Price.Should().Be(105);
        _server.Cards[b.Id].Price.Should().Be(105);
    }

    [Fact]
    public async Task A_refused_product_does_not_stop_the_rest_but_a_broken_connection_does()
    {
        var items = Enumerable.Range(1, 6).Select(i => Product("p" + i, 100)).ToList();
        _server.PatchFailures.Enqueue((new ApiException("неверное значение", 400), false));
        var one = await ProductBulk.SetCategoryAsync(_api, items.Take(2).ToList(), "Напитки", create: true, null);
        one.DoneIds.Should().Equal(items[1].Id);
        one.StoppedWhy.Should().BeNull();
        _server.Categories.Should().Equal("Напитки");

        for (var i = 0; i < 6; i++)
            _server.PatchFailures.Enqueue((new HttpRequestException("нет сети"), false));
        var broken = await ProductBulk.SetCategoryAsync(_api, items, "Сладости", create: false, null);
        broken.DoneIds.Should().BeEmpty();
        broken.Skipped.Should().HaveCount(3);
        broken.StoppedWhy.Should().NotBeNull();

        _server.PatchFailures.Clear();
        _server.PatchFailures.Enqueue((new ApiException("нет прав", 403), false));
        var forbidden = await ProductBulk.SetCategoryAsync(_api, items, "Сладости", create: false, null);
        forbidden.Skipped.Should().HaveCount(1);
        forbidden.StoppedWhy.Should().NotBeNull();
    }

    [Fact]
    public async Task Without_connection_and_above_the_limit_nothing_is_sent()
    {
        var a = Product("a", 100);
        var many = Enumerable.Range(0, ProductBulk.MaxProducts + 1).Select(i => a).ToList();
        (await ProductBulk.SetCategoryAsync(_api, many, "Х", create: false, null)).StoppedWhy.Should().Contain(ProductBulk.MaxProducts.ToString());

        ServerOutageMonitor.ReportFailure("тест", "нет связи", hard: true);
        var offline = await ProductBulk.ArchiveAsync(_api, [a], null);
        offline.StoppedWhy.Should().Contain("Нет связи");
        _server.Patched.Should().BeEmpty();
        _server.Archived.Should().BeEmpty();
    }

    [Fact]
    public async Task Only_products_without_stock_and_outside_sets_go_to_the_archive()
    {
        var empty = Product("empty", 100);
        var stocked = Product("stocked", 100, stock: 3);
        var staleZero = Product("stale", 100); // в кассе 0, а на сервере уже пришёл товар
        _server.Cards[staleZero.Id] = (100, 0, 7);
        var part = Product("part", 100);
        CatalogCacheService.Products.Add(new CatalogProductTileVm("bulk-set", "Набор", "500.00 сом", false)
        { IsBundle = true, BundleItems = [new BundleComponent { ProductId = part.Id, ProductName = part.Title, Quantity = 1 }] });

        var report = await ProductBulk.ArchiveAsync(_api, [empty, stocked, staleZero, part], "Айгуль");

        report.DoneIds.Should().Equal(empty.Id);
        _server.Archived.Should().Equal(empty.Id);
        report.Skipped.Should().HaveCount(3);
        report.Skipped.Should().Contain(s => s.Title == part.Title && s.Why.Contains("Набор"));
        report.Skipped.Should().Contain(s => s.Title == staleZero.Title && s.Why.Contains("7"));
    }

    [Fact]
    public void Excel_export_by_category_hides_cost_without_the_right()
    {
        Product("a", 100, 70, 2, "Напитки");
        Product("b", 50, 20, 1, "Напитки");
        Product("c", 10);

        ProductBulk.Categories(CatalogCacheService.Products).Select(c => (c.Key, c.Count)).Should().Equal(("Напитки", 2), ("", 1));
        var drinks = CatalogCacheService.Products.Where(p => p.Category == "Напитки").ToList();
        var without = ProductBulk.ExportTable(drinks, "Напитки", withPurchase: false);
        without.Columns.Should().HaveCount(9);
        without.Columns.Select(c => c.Title).Should().NotContain(t => t.Contains("закуп", StringComparison.OrdinalIgnoreCase));
        var with = ProductBulk.ExportTable(drinks, "Напитки", withPurchase: true);
        with.Columns.Should().HaveCount(11);
        with.Rows.Should().HaveCount(2).And.OnlyContain(r => r.Length == 11);
        with.Rows[0][8].Should().Be(200.0);
        with.Rows[0][10].Should().Be(140.0);

        var path = Path.Combine(Path.GetTempPath(), "bulk-export-" + Guid.NewGuid().ToString("N")[..8] + ".xlsx");
        try
        {
            SectionTableExport.ExportToExcel(path, with, "Тест");
            new FileInfo(path).Length.Should().BeGreaterThan(1000);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
