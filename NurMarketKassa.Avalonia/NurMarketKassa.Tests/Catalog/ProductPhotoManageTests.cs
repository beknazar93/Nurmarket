using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.GlobalProducts;
using NurMarketKassa.Tests.Infrastructure;

namespace NurMarketKassa.Tests.Catalog;

/// <summary>2026-12-04 (1.18.2, задача 1): фото товара — «Сделать главным» и «Удалить» (адреса и тело запросов, «уже удалено», два главных у сервера);
/// единица и категория из общей базы товаров подставляются в строку и записываются в новый товар. Сервер — подставной.</summary>
[Collection("BackgroundReceivingQueue")] // меняет PosApp.CatalogApi — без параллельных соседей
public sealed class ProductPhotoManageTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private const string TwoPhotos =
        "[{\"id\":\"i1\",\"image_url\":\"/media/a.webp\",\"is_primary\":false,\"alt\":\"\"},{\"id\":\"i2\",\"image_url\":\"https://cdn.test/b.webp\",\"is_primary\":true}]";

    private static async Task<(FakeNurCrmServer Server, CatalogApiService Api)> StartAsync()
    {
        var server = new FakeNurCrmServer();
        server.Server.ResetMappings();
        server.StubLogin();
        server.StubProfile();
        var client = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url });
        await client.LoginAsync("cashier@test.kg", "12345678");
        return (server, new CatalogApiService(client));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"results\":[]}")]
    [InlineData("{\"id\":\"p1\"}")]
    [InlineData("null")]
    public void Parse_empty_answers_give_no_photos(string body) => ProductPhotos.Parse(Json(body), "https://x.test").Should().BeEmpty();

    [Fact]
    public void Parse_puts_the_main_photo_first_and_makes_links_absolute()
    {
        foreach (var body in new[] { TwoPhotos, "{\"results\":" + TwoPhotos + "}", "{\"images\":" + TwoPhotos + "}" })
        {
            var list = ProductPhotos.Parse(Json(body), "https://x.test/");
            list.Select(p => p.Id).Should().Equal("i2", "i1");
            list[0].IsPrimary.Should().BeTrue();
            list[1].Url.Should().Be("https://x.test/media/a.webp");
        }
        ProductPhotos.Parse(Json("[{\"image_url\":\"/a.webp\"}]"), "https://x.test").Should().BeEmpty("без id фото управлять нельзя");
        ProductPhotos.Parse(Json("[{\"id\":\"r\",\"alt\":\"nurmarket-ref\"}]"), null).Single().IsCameraReference.Should().BeTrue();
    }

    [Fact]
    public async Task Make_main_patches_the_photo_and_removes_a_second_main_left_by_the_server()
    {
        var (server, api) = await StartAsync();
        using (server)
        {
            // сервер «оставил» главным и прежнее фото
            server.Json("GET", "/api/main/products/p1/images/", 200, "[{\"id\":\"i1\",\"is_primary\":true},{\"id\":\"i2\",\"is_primary\":true}]");
            server.Json("PATCH", "/api/main/products/p1/images/*", 200, "{}");

            await ProductPhotos.MakePrimaryAsync(api, "p1", "i1", server.Url);

            var patches = server.Server.LogEntries.Where(e => e.RequestMessage.Method == "PATCH")
                .Select(e => (e.RequestMessage.Path, Primary: JsonNode.Parse(e.RequestMessage.Body!)!["is_primary"]!.GetValue<bool>())).ToList();
            patches.Should().Equal(("/api/main/products/p1/images/i1/", true), ("/api/main/products/p1/images/i2/", false));
        }
    }

    [Fact]
    public async Task Delete_already_removed_photo_is_not_an_error_and_other_errors_are_not_swallowed()
    {
        var (server, api) = await StartAsync();
        using (server)
        {
            server.Json("DELETE", "/api/main/products/p1/images/gone/", 404, "{\"detail\":\"Not found.\"}");
            server.Json("DELETE", "/api/main/products/p1/images/locked/", 403, "{\"detail\":\"forbidden\"}");

            await api.DeleteProductImageAsync("p1", "gone");
            await FluentActions.Awaiting(() => api.DeleteProductImageAsync("p1", "locked")).Should().ThrowAsync<ApiException>().Where(e => e.StatusCode == 403);
        }
    }

    [Fact]
    public async Task Delete_of_the_main_photo_appoints_the_next_ordinary_photo()
    {
        var (server, api) = await StartAsync();
        using (server)
        {
            server.Json("DELETE", "/api/main/products/p1/images/i1/", 204, "");
            server.Json("GET", "/api/main/products/p1/images/", 200, "[{\"id\":\"cam\",\"alt\":\"nurmarket-ref\",\"is_primary\":false},{\"id\":\"i2\",\"is_primary\":false}]");
            server.Json("PATCH", "/api/main/products/p1/images/*", 200, "{}");

            await ProductPhotos.DeleteAsync(api, "p1", new ProductPhotoItem("i1", null, null, true, null), server.Url);

            server.Server.LogEntries.Where(e => e.RequestMessage.Method == "PATCH").Select(e => e.RequestMessage.Path)
                .Should().Equal(new[] { "/api/main/products/p1/images/i2/" }, "снимок камеры главным не назначается");
        }
    }

    [Fact]
    public void Global_base_unit_and_category_fill_only_empty_line_fields()
    {
        var answer = Json("{\"name\":\"Сахар\",\"unit\":\"кг\",\"category\":{\"name\":\"Бакалея\"}}");
        var line = new ReceivingLineVm { Source = ReceivingSource.GlobalBase };
        GlobalProductFields.ApplyTo(line, answer);
        line.Unit.Should().Be("кг");
        line.CategoryName.Should().Be("Бакалея");

        var typed = new ReceivingLineVm { Source = ReceivingSource.GlobalBase, Unit = "л", CategoryName = "Своя" };
        GlobalProductFields.ApplyTo(typed, answer);
        typed.Unit.Should().Be("л");
        typed.CategoryName.Should().Be("Своя");

        var bare = new ReceivingLineVm { Source = ReceivingSource.GlobalBase };
        GlobalProductFields.ApplyTo(bare, Json("{\"id\":\"1\",\"name\":\"Сахар\",\"barcode\":\"4600000000011\",\"unit\":\"попугаи\"}"));
        bare.Unit.Should().Be("шт", "незнакомую единицу не подставляем");
        bare.CategoryName.Should().BeNull();
    }

    [Theory]
    [InlineData("кг", "Бакалея", true)]
    [InlineData("шт", null, false)]
    public async Task Posting_a_global_base_line_writes_unit_and_category_to_the_new_product(string unit, string? category, bool expectPatch)
    {
        var (server, api) = await StartAsync();
        var previous = PosApp.CatalogApi;
        using (server)
        {
            try
            {
                server.Json("POST", "/api/main/products/create-by-barcode/", 201, "{\"id\":\"new-1\",\"name\":\"Сахар\",\"price\":\"90.00\"}");
                server.Json("GET", "/api/main/products/new-1/", 200, "{\"id\":\"new-1\",\"name\":\"Сахар\",\"quantity\":0,\"price\":\"90.00\",\"purchase_price\":\"70.00\"}");
                server.Json("PATCH", "/api/main/products/new-1/", 200, "{\"id\":\"new-1\",\"price\":\"90.00\",\"purchase_price\":\"70.00\"}");
                PosApp.CatalogApi = api;
                var line = new ReceivingLineVm
                {
                    Barcode = "4600000000011", ProductName = "Сахар", Source = ReceivingSource.GlobalBase, Unit = unit, CategoryName = category,
                    Quantity = 2, PurchasePrice = 70, SalePrice = 90,
                };

                await PurchaseReceivingService.Instance.PostAsync(new[] { line }, null, false, "тест");

                var patches = server.Server.LogEntries.Where(e => e.RequestMessage.Method == "PATCH" && e.RequestMessage.Path == "/api/main/products/new-1/")
                    .Select(e => (JsonObject)JsonNode.Parse(e.RequestMessage.Body!)!).ToList();
                var withUnit = patches.Where(p => p.ContainsKey("unit") || p.ContainsKey("category_name")).ToList();
                if (!expectPatch)
                {
                    withUnit.Should().BeEmpty("«шт» без категории — запросов, как раньше, не прибавилось");
                    return;
                }
                withUnit.Should().ContainSingle();
                withUnit[0]["unit"]!.GetValue<string>().Should().Be("кг");
                withUnit[0]["is_weight"]!.GetValue<bool>().Should().BeTrue();
                withUnit[0]["category_name"]!.GetValue<string>().Should().Be("Бакалея");
            }
            finally
            {
                PosApp.CatalogApi = previous;
            }
        }
    }
}
