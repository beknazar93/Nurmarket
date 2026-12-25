using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-25 (независимый аудит программы владельца №16): предел max_qty в правке возврата поставщику — только при росте количества (п. 1);
/// общий остаток одного товара в нескольких строках (п. 2); переключатель negative_sale_pin — тело PATCH settings/stock/ и отказ pin_not_set (п. 3).</summary>
[Collection("UserPreferences")]
public sealed class OwnerAudit2512Round16Tests : IDisposable
{
    public OwnerAudit2512Round16Tests()
    {
        ServerCapabilities.SetFeaturesForTests();
        ServerStock.SetPoliciesForTests(null);
    }

    public void Dispose()
    {
        ServerCapabilities.SetFeaturesForTests();
        ServerStock.SetPoliciesForTests(null);
    }

    private static SupplierReturnEditLine Line(string id, string product, double qty, double? max) =>
        new(id, product, "Молоко", "шт", qty, 50, 0, "", MaxQty: max);

    private const string Reason = "пересчёт на складе";

    // ------------------------------------------------------------------ п. 1: предел только при росте

    [Fact]
    public void MaxQty_DecreaseBelowLimit_Passes_IncreaseAboveLimit_Rejected()
    {
        // минусовой остаток: в строке 3, max_qty сервера 1 — уменьшить до 2 можно (остаток только растёт)
        var original = new[] { Line("i1", "p1", 3, 1) };
        SupplierReturnEdit.Validate(new[] { Line("i1", "p1", 2, 1) }, Reason, original).Should().BeNull();
        // рост 3 → 4 при пределе 1 — отказ
        SupplierReturnEdit.Validate(new[] { Line("i1", "p1", 4, 1) }, Reason, original).Should().NotBeNull();
        // обычный случай: предел 10, рост 3 → 10 — можно, 3 → 11 — нельзя
        var normal = new[] { Line("i1", "p1", 3, 10) };
        SupplierReturnEdit.Validate(new[] { Line("i1", "p1", 10, 10) }, Reason, normal).Should().BeNull();
        SupplierReturnEdit.Validate(new[] { Line("i1", "p1", 11, 10) }, Reason, normal, out var bad).Should().NotBeNull();
        bad.Should().Be(0);
    }

    // ------------------------------------------------------------------ п. 2: один товар в нескольких строках

    [Fact]
    public void SameProductInTwoLines_SumOfIncreases_CheckedAgainstSharedRoom()
    {
        // две строки товара p1 по 2 шт.; max_qty у каждой 5 (запас общего остатка 3)
        var original = new[] { Line("a", "p1", 2, 5), Line("b", "p1", 2, 5) };
        // каждая строка +2 укладывается в свой предел, но вместе +4 > 3 — отказ, подсвечена первая растущая строка
        SupplierReturnEdit.Validate(new[] { Line("a", "p1", 4, 5), Line("b", "p1", 4, 5) }, Reason, original, out var bad).Should().NotBeNull();
        bad.Should().Be(0);
        // вместе +3 — можно
        SupplierReturnEdit.Validate(new[] { Line("a", "p1", 4, 5), Line("b", "p1", 3, 5) }, Reason, original).Should().BeNull();
        // растёт одна строка — решает её собственный предел, уменьшение другой не мешает
        SupplierReturnEdit.Validate(new[] { Line("a", "p1", 5, 5), Line("b", "p1", 1, 5) }, Reason, original).Should().BeNull();
        // разные товары не складываются
        var two = new[] { Line("a", "p1", 2, 5), Line("b", "p2", 2, 5) };
        SupplierReturnEdit.Validate(new[] { Line("a", "p1", 5, 5), Line("b", "p2", 5, 5) }, Reason, two).Should().BeNull();
    }

    [Fact]
    public void SameProduct_NoServerLimit_NoGroupCheck()
    {
        var original = new[] { Line("a", "p1", 2, null), Line("b", "p1", 2, null) };
        SupplierReturnEdit.Validate(new[] { Line("a", "p1", 40, null), Line("b", "p1", 40, null) }, Reason, original).Should().BeNull("предела нет — решает сервер (409)");
    }

    // ------------------------------------------------------------------ п. 3: negative_sale_pin

    [Fact]
    public void NegativeSalePinBody_OnlyThisField()
    {
        JsonSerializer.Serialize(StockServerApi.NegativeSalePinBody(true)).Should().Be("{\"negative_sale_pin\":true}");
        JsonSerializer.Serialize(StockServerApi.NegativeSalePinBody(false)).Should().Be("{\"negative_sale_pin\":false}");
    }

    private static async Task<NurMarketApiClient> LoggedIn(WireMockServer server)
    {
        server.Given(Request.Create().WithPath("/api/users/auth/login/").UsingMethod("POST"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"access\":\"a\",\"refresh\":\"r\",\"user\":{\"id\":\"u\"}}"));
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url! });
        await api.LoginAsync("a@b.kg", "12345678");
        return api;
    }

    [Fact]
    public async Task SetNegativeSalePin_SendsPatch_RereadsSettings_RemembersPolicy()
    {
        using var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/api/main/settings/stock/").UsingMethod("PATCH"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"negative_sale_pin\":true}"));
        server.Given(Request.Create().WithPath("/api/main/settings/stock/").UsingMethod("GET"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"negative_sale_pin\":true,\"expired_sale_policy\":\"warn\"}"));
        var api = await LoggedIn(server);

        (await StockServerApi.SetNegativeSalePinAsync(true, api)).Should().BeTrue();

        var patch = server.LogEntries.Single(e => e.RequestMessage.Method == "PATCH");
        patch.RequestMessage.Path.Should().Be("/api/main/settings/stock/");
        JsonDocument.Parse(patch.RequestMessage.Body!).RootElement.GetRawText().Replace(" ", "").Should().Be("{\"negative_sale_pin\":true}");
        ServerStock.NegativeSalePinKnownOn.Should().BeTrue("ответ сразу в памяти — правило действует без ожидания фона");
    }

    [Fact]
    public async Task SetNegativeSalePin_PinNotSet_RecognizedWithClearText()
    {
        using var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/api/main/settings/stock/").UsingMethod("PATCH"))
            .RespondWith(Response.Create().WithStatusCode(400).WithHeader("Content-Type", "application/json")
                .WithBody("{\"code\":\"pin_not_set\",\"detail\":\"Сначала задайте PIN владельца или администратора.\"}"));
        var api = await LoggedIn(server);

        var act = async () => await StockServerApi.SetNegativeSalePinAsync(true, api);
        var ex = (await act.Should().ThrowAsync<ApiException>()).Which;
        StockServerApi.IsPinNotSet(ex).Should().BeTrue();
        StockServerApi.IsPinNotSet(new ApiException("other", 400)).Should().BeFalse();
        StockServerApi.PinNotSetText().Should().Contain("PIN");
        ServerStock.NegativeSalePinKnownOn.Should().BeFalse("не сохранилось — в памяти прежнее");
    }
}
