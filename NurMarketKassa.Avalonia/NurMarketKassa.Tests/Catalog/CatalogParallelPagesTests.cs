using System.Reflection;
using System.Text;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace NurMarketKassa.Tests.Catalog;

/// <summary>2026-12-11 (ответ Умара 11.12): каталог — page_size 500 (сервер может отдать меньше), две страницы параллельно, порядок товаров прежний;
/// версия каталога — GET products/catalog-version/ (адресов catalog-meta, meta, catalog/version, products/version больше не спрашиваем).</summary>
[Collection(nameof(CatalogMemoryIndexTests))]
public sealed class CatalogParallelPagesTests
{
    private const int PerPage = 100;
    private const int Pages = 6;

    private static string PageBody(int page)
    {
        var sb = new StringBuilder();
        sb.Append("{\"count\":").Append(Pages * PerPage).Append(",\"next\":");
        sb.Append(page < Pages ? "\"http://x/api/main/products/list/?page=" + (page + 1) + "\"" : "null");
        sb.Append(",\"results\":[");
        for (var i = 0; i < PerPage; i++)
        {
            if (i > 0)
                sb.Append(',');
            var n = (page - 1) * PerPage + i + 1;
            sb.Append("{\"id\":\"p").Append(n).Append("\",\"name\":\"Товар ").Append(n).Append("\",\"price\":\"10.00\",\"quantity\":\"1\",\"unit\":\"шт\",\"is_weight\":false}");
        }
        return sb.Append("]}").ToString();
    }

    private static void ForgetServerPageCap() =>
        typeof(CatalogApiService).GetField("_serverPageCap", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, 0);

    private static void ForgetMissingPaths() =>
        ((System.Collections.IDictionary)typeof(CatalogApiService).GetField("MissingPaths", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!).Clear();

    private static async Task<(FakeNurCrmServer Server, CatalogApiService Catalog)> StartAsync()
    {
        var server = new FakeNurCrmServer();
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url });
        await api.LoginAsync("cashier@test.kg", "12345678");
        return (server, new CatalogApiService(api));
    }

    [Fact]
    public async Task FullLoad_Asks500_TakesWhatServerGives_AllProductsInPageOrder()
    {
        var (server, catalog) = await StartAsync();
        using var _ = server;
        ForgetServerPageCap();
        try
        {
            for (var page = 1; page <= Pages; page++)
                server.Server.Given(Request.Create().WithPath("/api/main/products/list/").UsingGet().WithParam("page", page.ToString()))
                    .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody(PageBody(page)));
            server.Server.ResetLogEntries();

            var got = new List<string>();
            var delivered = await catalog.ProductsCatalogStreamAsync(int.MaxValue, 100, batch => got.AddRange(batch.Select(b => b.GetProperty("id").GetString()!)));

            delivered.Should().Be(Pages * PerPage);
            got.Should().Equal(Enumerable.Range(1, Pages * PerPage).Select(n => "p" + n), "товары идут в порядке страниц, без повторов и пропусков");
            var calls = server.Server.LogEntries.Where(e => e.RequestMessage.Path == "/api/main/products/list/").Select(e => e.RequestMessage).ToList();
            calls.First().Query!["page_size"].Single().Should().Be("500", "сервер разрешает 500");
            calls.Select(c => int.Parse(c.Query!["page"][0])).Should().OnlyHaveUniqueItems().And.BeEquivalentTo(Enumerable.Range(1, Pages), "лишних страниц не просим");
            calls.Skip(1).Should().OnlyContain(c => c.Query!["page_size"].Single() == "100", "сервер отдал по 100 — дальше просим столько");
        }
        finally
        {
            ForgetServerPageCap();
        }
    }

    [Fact]
    public async Task CatalogVersion_ComesFromTheNewEndpoint_OldAddressesAreNotAsked()
    {
        var (server, catalog) = await StartAsync();
        using var _ = server;
        ForgetMissingPaths();
        server.Json("GET", "/api/main/products/catalog-version/", 200, """{"version":42,"updated_at":"2026-12-11T10:00:00Z","products_total":15461}""");
        server.Server.ResetLogEntries();

        var info = await catalog.ProductsCatalogVersionAsync();

        info.Should().NotBeNull();
        info!.Token.Should().Be("42|15461");
        info.Source.Should().Be(CatalogApiService.CatalogVersionPath);
        var paths = server.Server.LogEntries.Select(e => e.RequestMessage.Path).ToList();
        paths.Should().NotContain(p => p.Contains("catalog-meta") || p.EndsWith("/products/meta/") || p.Contains("/catalog/version/") || p.Contains("/products/version/"));
    }
}
