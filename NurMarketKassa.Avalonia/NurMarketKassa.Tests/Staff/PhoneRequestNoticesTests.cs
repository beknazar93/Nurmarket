using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;

namespace NurMarketKassa.Tests.Staff;

/// <summary>2026-12-05 (задача бэкенда: «укажите номер телефона»): проверка номера, роли, разбор уведомлений и запросы (GET / PATCH профиля / DELETE)
/// на поддельном сервере. Номера вымышленные. Запускать только через tools/qa/test-safe.ps1.</summary>
public sealed class PhoneRequestNoticesTests : IDisposable
{
    private readonly FakeNurCrmServer _server = new();

    public void Dispose() => _server.Dispose();

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private async Task<NurMarketApiClient> ClientAsync()
    {
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = _server.Url });
        await api.LoginAsync("owner@test.kg", "12345678");
        return api;
    }

    private List<WireMock.Logging.ILogEntry> Hits(string method, string part) =>
        _server.Server.LogEntries.Where(e => e.RequestMessage.Method == method && e.RequestMessage.Path.Contains(part)).ToList();

    [Theory]
    [InlineData("+996 700 123 456", "+996700123456")]
    [InlineData("+996(700)12-34-56", "+996700123456")]
    [InlineData("0700 123 456", "+996700123456")]
    [InlineData("700123456", "+996700123456")]
    [InlineData("996700123456", "+996700123456")]
    [InlineData("00996700123456", "+996700123456")]
    [InlineData("+7 912 000-00-00", "+79120000000")]
    [InlineData("+123456789012345", "+123456789012345")]
    public void Phone_Valid_IsNormalized(string input, string expected)
    {
        PhoneRequestNotices.TryNormalize(input, out var phone).Should().BeTrue();
        phone.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345678")]
    [InlineData("+1234567890123456")]
    [InlineData("0700 12a 456")]
    [InlineData("996+700123456")]
    [InlineData("++996700123456")]
    [InlineData("0700.123.456")]
    public void Phone_Invalid_IsRejected(string input) => PhoneRequestNotices.TryNormalize(input, out _).Should().BeFalse();

    [Theory]
    [InlineData("owner", false, true)]
    [InlineData("admin", false, true)]
    [InlineData("cashier", false, false)]
    [InlineData("salesperson", false, false)]
    [InlineData("owner", true, false)]
    public void Role_OnlyOwnerAndAdmin_InCloudSession(string role, bool autonomous, bool allowed) =>
        PhoneRequestNotices.RoleAllows(J("{\"id\":\"u1\",\"role\":\"" + role + "\"}"), autonomous).Should().Be(allowed);

    [Fact]
    public void Parse_TakesOnlyPhoneRequest()
    {
        var list = PhoneRequestNotices.Parse(J("""
            {"count":3,"results":[{"id":"n1","type":"phone_request","title":"Укажите номер","message":"Нужен для связи","is_read":true},
            {"id":"n2","type":"system","title":"Другое","message":""},{"id":7,"type":"phone_request","title":"","message":""}]}
            """));

        list.Select(x => x.Id).Should().Equal("n1", "7");
        list[0].Title.Should().Be("Укажите номер");
    }

    [Fact]
    public async Task Load_ReturnsList_EmptyList_AndNullOnServerError()
    {
        var api = await ClientAsync();
        _server.Json("GET", "/api/main/notifications/", 200, "{\"results\":[{\"id\":\"n1\",\"type\":\"phone_request\",\"title\":\"t\",\"message\":\"m\"}]}");
        (await PhoneRequestNotices.LoadAsync(api)).Should().ContainSingle();
        Hits("GET", "/notifications/").Single().RequestMessage.Url.Should().Contain("type=phone_request").And.Contain("limit=10");

        _server.Server.Reset();
        _server.Json("GET", "/api/main/notifications/", 200, "{\"results\":[]}");
        (await PhoneRequestNotices.LoadAsync(api)).Should().BeEmpty();

        _server.Server.Reset();
        _server.Error("GET", "/api/main/notifications/", 500);
        (await PhoneRequestNotices.LoadAsync(api)).Should().BeNull();
    }

    [Fact]
    public async Task Save_SendsPhoneNumber_AndThrowsOnRefusal()
    {
        var api = await ClientAsync();
        _server.Json("PATCH", "/api/users/profile/", 200, "{\"id\":\"u1\"}");
        await PhoneRequestNotices.SavePhoneAsync(api, "+996700123456");
        Hits("PATCH", "/profile/").Single().RequestMessage.Body.Should().Contain("\"phone_number\"").And.Contain("996700123456");

        _server.Server.Reset();
        _server.Json("PATCH", "/api/users/profile/", 400, "{\"phone_number\":[\"Номер занят.\"]}");
        var save = () => PhoneRequestNotices.SavePhoneAsync(api, "+996700123456");
        await save.Should().ThrowAsync<ApiException>();
    }

    [Fact]
    public async Task Delete_RemovesEach_404IsFine_500IsNot()
    {
        var api = await ClientAsync();
        var notices = new[] { new PhoneRequestNotices.Notice("n1", "", ""), new PhoneRequestNotices.Notice("n2", "", "") };
        _server.Json("DELETE", "/api/main/notifications/n1/", 204, "");
        _server.Error("DELETE", "/api/main/notifications/n2/", 404);
        (await PhoneRequestNotices.DeleteAsync(api, notices)).Should().BeTrue();
        Hits("DELETE", "/notifications/").Should().HaveCount(2);

        _server.Server.Reset();
        _server.Json("DELETE", "/api/main/notifications/n1/", 204, "");
        _server.Error("DELETE", "/api/main/notifications/n2/", 500);
        (await PhoneRequestNotices.DeleteAsync(api, notices)).Should().BeFalse();
    }
}
