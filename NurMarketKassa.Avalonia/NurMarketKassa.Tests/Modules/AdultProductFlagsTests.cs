using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Modules;

/// <summary>2026-12-27 (признак product_changes_adult): отметка «18+» товара с сервера — разбор ленты, одно чтение с начала, запрет 18+, старый сервер. Без сети.</summary>
[Collection("ServerFeatures")]
public sealed class AdultProductFlagsTests : IDisposable
{
    private readonly string _oldPath = AdultProductFlags.StorePath;
    private readonly string _path = Path.Combine(Path.GetTempPath(), "nm-adult-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly string? _previousRules = UserPreferences.Instance.SaleRestrictionsJson;

    public AdultProductFlagsTests()
    {
        AdultProductFlags.StorePath = _path;
        AdultProductFlags.PagePause = TimeSpan.Zero;
        AdultProductFlags.ResetForTests();
        SaleRestrictionFeature.ForTests = true;
        UserPreferences.Instance.SaleRestrictionsJson = null;
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.ProductChangesAdult, ServerCapabilities.ProductChangesCodes);
    }

    public void Dispose()
    {
        AdultProductFlags.StorePath = _oldPath;
        AdultProductFlags.ResetForTests();
        SaleRestrictionFeature.ForTests = null;
        UserPreferences.Instance.SaleRestrictionsJson = _previousRules;
        ServerCapabilities.SetFeaturesForTests();
        if (File.Exists(_path))
            File.Delete(_path);
    }

    private sealed class Feed : ICatalogFeedApi
    {
        public readonly List<string?> Since = new();
        public readonly Queue<string> Pages = new();
        public string ScopeKey => "";

        public Task<CatalogFeedPage> ProductsChangesAsync(string? since, int limit, string? etag, CancellationToken ct = default) =>
            throw new InvalidOperationException("обычная лента не нужна");

        public Task<CatalogFeedPage> ProductsChangesWithCodesAsync(string? since, int limit, CancellationToken ct = default)
        {
            Since.Add(since);
            var json = Pages.Count > 0 ? Pages.Dequeue() : "{\"results\":[],\"cursor\":\"c9\",\"has_more\":false}";
            return Task.FromResult(CatalogApiService.ParseFeed(JsonDocument.Parse(json).RootElement.Clone(), null));
        }
    }

    private static string Page(string rows, string cursor, bool more = false) =>
        "{\"results\":[" + rows + "],\"cursor\":\"" + cursor + "\",\"has_more\":" + (more ? "true" : "false") + "}";

    [Fact]
    public async Task FirstRead_FromStart_Once_ThenIncremental_AlsoAfterRestart()
    {
        var feed = new Feed();
        feed.Pages.Enqueue(Page("{\"id\":\"a\",\"is_adult\":true},{\"id\":\"b\",\"is_adult\":false}", "c1", more: true));
        feed.Pages.Enqueue(Page("{\"id\":\"c\",\"is_adult\":true},{\"id\":\"d\"}", "c2"));

        await AdultProductFlags.SyncAsync(feed, "http://x");

        feed.Since.Should().Equal(null, "c1");
        AdultProductFlags.IsAdult("a").Should().BeTrue();
        AdultProductFlags.IsAdult("b").Should().BeFalse();
        AdultProductFlags.IsAdult("c").Should().BeTrue();
        AdultProductFlags.IsAdult("d").Should().BeFalse("сервер не прислал is_adult");

        AdultProductFlags.ResetForTests(); // перезапуск
        feed.Pages.Enqueue(Page("{\"id\":\"a\",\"is_adult\":false},{\"id\":\"d\"}", "c3"));
        await AdultProductFlags.SyncAsync(feed, "http://x");

        feed.Since.Should().Equal(null, "c1", "c2");
        AdultProductFlags.IsAdult("a").Should().BeFalse("отметку сняли");
        AdultProductFlags.IsAdult("c").Should().BeTrue("не менялся — отметка осталась");
    }

    [Fact]
    public async Task WithoutCapability_NothingRead_OldBehaviour()
    {
        var feed = new Feed();
        feed.Pages.Enqueue(Page("{\"id\":\"a\",\"is_adult\":true}", "c1"));
        await AdultProductFlags.SyncAsync(feed, "http://x");
        SaleRestrictions.CheckNow("a", "Хлеб").Adult.Should().BeTrue();

        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.ProductChangesCodes);
        await AdultProductFlags.SyncAsync(feed, "http://x");
        feed.Since.Should().HaveCount(1, "без product_changes_adult отметки не читаются");
        SaleRestrictions.CheckNow("a", "Хлеб").Any.Should().BeFalse("без признака — только правила магазина");
        UserPreferences.Instance.SaleRestrictionsJson = SaleRestrictions.Serialize(new SaleRestrictionSettings { AdultCategories = { "Табак" } });
        SaleRestrictions.CheckNow("z", "Табак").Adult.Should().BeTrue("категории 18+ по названию — как раньше");
    }

    [Fact]
    public async Task ServerFlag_AddsAdult_ToShopRules_OnlyWithModule()
    {
        var feed = new Feed();
        feed.Pages.Enqueue(Page("{\"id\":\"a\",\"is_adult\":true}", "c1"));
        await AdultProductFlags.SyncAsync(feed, "http://x");
        UserPreferences.Instance.SaleRestrictionsJson = SaleRestrictions.Serialize(new SaleRestrictionSettings { AdultCategories = { "Табак" } });

        SaleRestrictions.CheckNow("a", "Напитки").Adult.Should().BeTrue();
        SaleRestrictions.CheckNow("b", "Напитки").Any.Should().BeFalse();

        SaleRestrictionFeature.ForTests = false;
        SaleRestrictions.CheckNow("a", "Напитки").Any.Should().BeFalse("модуль «Касса Плюс» выключен");
    }
}
