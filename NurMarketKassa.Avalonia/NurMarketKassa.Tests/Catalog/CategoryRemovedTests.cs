using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;

namespace NurMarketKassa.Tests.Catalog;

/// <summary>2026-12-04 (живая проверка 1.18.3): у товара сняли категорию, а касса 10+ минут держала старую. Полная карточка (по id и из products/list/)
/// при снятой категории приходит БЕЗ ключа category — это «категории нет»; в сокращённой карточке ленты ключа нет всегда — там локальная категория остаётся.
/// Настоящая база во временной папке (test-safe.ps1) и поддельный сервер WireMock.</summary>
[Collection(nameof(CatalogMemoryIndexTests))]
public sealed class CategoryRemovedTests : IDisposable
{
    private const string ApiBase = "https://app.nurcrm.kg/";
    private readonly LocalProductRepository _repo = LocalProductRepository.Instance;

    public CategoryRemovedTests()
    {
        _repo.EnsureSchema();
        _repo.ClearAll();
        ServerOutageMonitor.ResetForTests();
        NewProductCardBackfill.AutoRun = false;
        NewProductCardBackfill.ResetForTests();
        ProductCodeBackfill.ResetForTests();
        CatalogFeedSync.ResetHiddenSeenForTests();
    }

    public void Dispose()
    {
        NewProductCardBackfill.AutoRun = true;
        NewProductCardBackfill.ResetForTests();
        CatalogFeedSync.ResetHiddenSeenForTests();
        ServerOutageMonitor.ResetForTests();
        _repo.ClearAll();
    }

    private static CatalogFeedPage Page(bool full, params string[] cards) => new()
    {
        Status = CatalogFeedStatus.Ok, Items = cards.Select(c => JsonDocument.Parse(c).RootElement.Clone()).ToList(), NextCursor = "c-1", FullCards = full,
    };

    private static string Full(string extra, string updatedAt = "2026-12-04T09:00:00Z") =>
        "{\"id\":\"c-1\",\"name\":\"Печенье\",\"price\":\"50.00\",\"purchase_price\":\"30.00\",\"quantity\":\"5\",\"unit\":\"шт\",\"is_weight\":false,\"kind\":\"product\","
        + "\"barcode\":\"4600000000024\",\"article\":\"77\",\"code\":\"77\"," + extra + "\"updated_at\":\"" + updatedAt + "\"}";

    private static string Short(string price) =>
        "{\"id\":\"c-1\",\"name\":\"Печенье\",\"price\":\"" + price + "\",\"purchase_price\":\"30.00\",\"quantity\":\"5\",\"discount_percent\":\"0\","
        + "\"markup_percent\":\"0\",\"wholesale_price\":\"0\",\"updated_at\":\"2026-12-04T09:10:00Z\"}";

    private void Seed()
    {
        CatalogFeedSync.Apply(Page(false, Full("\"category\":\"Сладости\",")), ApiBase, allowStock: true).Added.Should().Be(1);
        _repo.LoadTileCopy("c-1")!.Category.Should().Be("Сладости");
    }

    [Fact]
    public async Task Point_read_of_card_without_category_removes_local_category()
    {
        Seed();
        using var server = new FakeNurCrmServer();
        server.Json("GET", "/api/main/products/c-1/", 200, Full("", "2026-12-04T09:20:00Z"));
        var client = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url });
        await client.LoginAsync("cashier@test.kg", "12345678");

        await CatalogPointRefresh.ApplyByIdsAsync(new CatalogApiService(client), ["c-1"], ApiBase, _ => true);

        _repo.LoadTileCopy("c-1")!.Category.Should().BeNullOrEmpty();
    }

    [Fact]
    public void Recent_reconcile_full_card_removes_local_category()
    {
        Seed();
        CatalogFeedSync.Apply(Page(true, Full("", "2026-12-04T09:20:00Z")), ApiBase, allowStock: true).Changed.Should().Be(1);
        _repo.LoadTileCopy("c-1")!.Category.Should().BeNullOrEmpty();
    }

    [Fact]
    public void Short_feed_card_keeps_category()
    {
        Seed();
        CatalogFeedSync.Apply(Page(false, Short("55.00")), ApiBase, allowStock: true).Changed.Should().Be(1);
        _repo.LoadTileCopy("c-1")!.Category.Should().Be("Сладости");
        // даже если сокращённая запись пришла «как полная» (без barcode) — не стираем
        CatalogFeedSync.Apply(Page(true, Short("60.00")), ApiBase, allowStock: true);
        _repo.LoadTileCopy("c-1")!.Category.Should().Be("Сладости");
    }

    [Fact]
    public void Full_card_that_names_category_in_another_key_keeps_category()
    {
        Seed();
        CatalogFeedSync.Apply(Page(true, Full("\"category_name\":\"Сладости\",", "2026-12-04T09:20:00Z")), ApiBase, allowStock: true);
        _repo.LoadTileCopy("c-1")!.Category.Should().Be("Сладости");
    }
}
