using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace NurMarketKassa.Tests.Returns;

/// <summary>2026-12-05 («По кассирам: 47e1e614-…»): сервер добавил в GET pos/returns/ поле cashier_name — имя берётся из него; ответ без поля разбирается
/// по-прежнему, имя тогда ищется по номеру в списке сотрудников. Поддельный сервер WireMock.</summary>
[Collection("ServerFeatures")]
public sealed class ReturnCashierNameTests : IDisposable
{
    private const string WithName = "47e1e614-43b6-4597-a040-e835f485360b";
    private const string WithoutName = "9b2d7c10-5f0a-4a8e-9d11-2f6f0c3a7e55";

    private readonly Func<NurMarketApiClient?>? _oldResolver = NurCrmReportsApi.ClientResolver;
    private readonly string _path = Path.Combine(Path.GetTempPath(), "staff-names-ret-" + Guid.NewGuid().ToString("N") + ".json");

    public ReturnCashierNameTests()
    {
        StaffNames.Reset();
        StaffNames.PathOverride = _path;
    }

    public void Dispose()
    {
        NurCrmReportsApi.ClientResolver = _oldResolver;
        StaffNames.PathOverride = null;
        StaffNames.Reset();
        if (File.Exists(_path))
            File.Delete(_path);
    }

    private static void Reply(WireMockServer server, string path, string method, string body) =>
        server.Given(Request.Create().WithPath(path).UsingMethod(method))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody(body));

    private static async Task<NurMarketApiClient> LoggedIn(WireMockServer server)
    {
        Reply(server, "/api/users/auth/login/", "POST", "{\"access\":\"a\",\"refresh\":\"r\",\"user\":{\"id\":\"u\"}}");
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url! });
        await api.LoginAsync("a@b.kg", "12345678");
        return api;
    }

    private static int EmployeeRequests(WireMockServer server) => server.LogEntries.Count(e => e.RequestMessage.Path == "/api/users/employees/lite/");

    [Fact]
    public async Task Cashier_name_from_answer_is_used_without_extra_requests()
    {
        using var server = WireMockServer.Start();
        var api = await LoggedIn(server);
        NurCrmReportsApi.ClientResolver = () => api;
        Reply(server, "/api/main/pos/returns/", "GET",
            "[{\"id\":\"r1\",\"sale\":\"s1\",\"amount\":\"58.50\",\"cashier\":\"" + WithName + "\",\"cashier_name\":\"Айгуль Сыдыкова\"}]");

        var row = (await NurCrmReportsApi.ListReturnsAsync(null, null))!.Single();
        await StaffNames.EnsureAsync(new[] { row }.Where(r => StaffNames.Clean(r.CashierName) is null).Select(r => r.CashierId));

        row.CashierId.Should().Be(WithName, "по номеру отбираются возвраты смены");
        row.CashierName.Should().Be("Айгуль Сыдыкова");
        StaffNames.Display(row.CashierId, row.CashierName).Should().Be("Айгуль Сыдыкова");
        StaffNames.Show(WithName).Should().Be("Айгуль Сыдыкова", "пара запомнена для других экранов");
        EmployeeRequests(server).Should().Be(0);
    }

    [Fact]
    public async Task Answer_without_cashier_name_falls_back_to_employee_list()
    {
        using var server = WireMockServer.Start();
        var api = await LoggedIn(server);
        NurCrmReportsApi.ClientResolver = () => api;
        Reply(server, "/api/main/pos/returns/", "GET",
            "[{\"id\":\"r1\",\"sale\":\"s1\",\"amount\":\"58.50\",\"cashier\":\"" + WithName + "\",\"cashier_name\":\"Айгуль Сыдыкова\"},"
            + "{\"id\":\"r2\",\"sale\":\"s2\",\"amount\":\"10.00\",\"cashier\":\"" + WithoutName + "\",\"cashier_name\":null}]");
        Reply(server, "/api/users/employees/lite/", "GET", "[{\"id\":\"" + WithoutName + "\",\"name\":\"Бекзат\"}]");

        var list = (await NurCrmReportsApi.ListReturnsAsync(null, null))!;
        await StaffNames.EnsureAsync(list.Where(r => StaffNames.Clean(r.CashierName) is null).Select(r => r.CashierId));
        var (_, byCashier) = ReturnReasonReport.Build(
            list.Select(r => new ReturnReasonRow(r.Reason, StaffNames.Display(r.CashierId, r.CashierName), r.Amount, r.CashierId)), "—", "—");

        byCashier.Select(g => g.Name).Should().Equal("Айгуль Сыдыкова", "Бекзат");
        EmployeeRequests(server).Should().Be(1);
    }
}
