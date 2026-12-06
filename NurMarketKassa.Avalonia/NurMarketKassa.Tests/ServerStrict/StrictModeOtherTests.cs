using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace NurMarketKassa.Tests.ServerStrict;

/// <summary>2026-12-05 (строгий режим сервера), пункты 7 и 8: оплата долга поставщику (cashbox_unresolvable), shift_required, страницы проката, last_admin / open_shift,
/// ключ функции key_used, 426 «обновите программу», снятие предоплаты долга с очереди — с сообщением. Сервер — WireMock.</summary>
[Collection("ServerFeatures")]
public sealed class StrictModeOtherTests
{
    private static async Task<NurMarketApiClient> LoginAsync(FakeNurCrmServer server)
    {
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url });
        await api.LoginAsync("cashier@test.kg", "12345678");
        return api;
    }

    private static ApiException Error(int status, string body) => new("server text", status, JsonDocument.Parse(body).RootElement.Clone());

    [Fact]
    public async Task Item7_SupplierPayment_NoTill_SaysWhatToDo_AndSendsNoCashboxRole()
    {
        using var server = new FakeNurCrmServer();
        server.Json("POST", "/api/main/clients/s1/pay-supplier-debt/", 400, "{\"code\":\"cashbox_unresolvable\",\"detail\":\"Cashbox not resolved\"}");
        var suppliers = new SupplierApiService(await LoginAsync(server));

        var refused = (await FluentActions.Awaiting(() => suppliers.PaySupplierDebtAsync("s1", 100, "cash", "key-1", "тест")).Should().ThrowAsync<ApiException>()).Which;

        var shown = ServerTelegramBotApi.DescribeFields(refused);
        shown.Should().Contain("переменные расходы").And.Contain("не проведена").And.NotContain("Cashbox not resolved");
        refused.Message.Should().Contain("переменные расходы");
        PendingIdempotencyKey.IsOutcomeUnknown(refused).Should().BeFalse("деньги не двигались");
        var sent = server.Server.LogEntries.Single(e => e.RequestMessage.Path.Contains("pay-supplier-debt")).RequestMessage.Body!;
        var body = (JsonObject)JsonNode.Parse(sent)!;
        body.ContainsKey("cashbox_role").Should().BeFalse();
        body.ContainsKey("cashbox").Should().BeFalse("на экране кассу не выбирают — сервер берёт «переменные расходы»");
        body.ContainsKey("shift").Should().BeFalse();
    }

    [Fact]
    public void Item8_ShiftRequired_HasPlainText()
    {
        var refusal = Error(409, "{\"code\":\"shift_required\"}");
        CustomerOrderErrors.Text(refusal).Should().Contain("Нет открытой смены");
        ServerErrorCodes.IsShiftRequired(refusal).Should().BeTrue();
        ServerErrorCodes.IsShiftRequired(Error(400, "{\"code\":\"no_debt\"}")).Should().BeFalse();
        DebtPrepaymentTexts.PaymentNeedsShift().Should().Contain("смен");
        DebtPrepaymentTexts.NeedsShift(25).Should().Contain("25.00").And.Contain("повторно не берите");
    }

    [Fact]
    public async Task Item8_Rentals_AllPagesAreRead()
    {
        using var server = new FakeNurCrmServer();
        server.Server.Given(Request.Create().WithPath("/api/rentals/").UsingGet().WithParam("page", "2")).AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json")
                .WithBody("{\"count\":2,\"next\":null,\"results\":[{\"id\":\"b\",\"number\":2,\"status\":\"active\"}]}"));
        server.Server.Given(Request.Create().WithPath("/api/rentals/").UsingGet()).AtPriority(10)
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json")
                .WithBody("{\"count\":2,\"next\":\"https://example.invalid/api/rentals/?page=2&status=active\",\"results\":[{\"id\":\"a\",\"number\":1,\"status\":\"active\"}]}"));

        var list = await new RentalsApi(await LoginAsync(server)).ListAsync("active");

        list.Select(r => r.Id).Should().Equal("a", "b");
        server.Server.LogEntries.Count(e => e.RequestMessage.Path.Contains("rentals")).Should().Be(2);
    }

    [Theory]
    [InlineData("last_admin", "администратор")]
    [InlineData("open_shift", "открыта смена")]
    public void Item8_EmployeeDeleteConflicts_HavePlainText(string code, string expected)
    {
        var refusal = Error(409, "{\"code\":\"" + code + "\"}");
        EmployeeApiMessages.IsKnownConflict(refusal).Should().BeTrue();
        EmployeeApiMessages.Describe(refusal).Should().Contain(expected).And.NotContain(code);
        EmployeeApiMessages.IsKnownConflict(new ApiException("Сотрудник всё ещё числится", 409)).Should().BeFalse("своё сообщение проверки удаления не подменяем");
    }

    [Theory]
    [InlineData(409, "{\"code\":\"key_used\",\"company\":\"other\"}", true)]
    [InlineData(400, "{\"code\":\"key_used\"}", true)]
    [InlineData(409, "{\"code\":\"key_already_used\"}", true)]
    [InlineData(429, "{\"code\":\"too_many_attempts\"}", true)]
    [InlineData(400, "{\"code\":\"invalid_key\"}", false)]
    [InlineData(500, "{\"detail\":\"error\"}", false)]
    public void Item8_FeatureKey_TakenByAnotherCompany_IsFinal(int status, string body, bool final)
    {
        FeatureKeyRefusal.IsFinal(Error(status, body)).Should().Be(final);
        FeatureKeyRefusal.IsFinal(new HttpRequestException("нет связи")).Should().BeFalse("без связи — проверка кассой, как раньше");
    }

    [Fact]
    public async Task Item8_426_SaysUpdateTheApp()
    {
        using var server = new FakeNurCrmServer();
        server.Server.Given(Request.Create().WithPath("/api/main/clients/").UsingGet())
            .RespondWith(Response.Create().WithStatusCode(426).WithBody("<html>Upgrade Required</html>"));
        var api = await LoginAsync(server);

        var refused = (await FluentActions.Awaiting(() => api.RequestAsync(HttpMethod.Get, "api/main/clients/", null, null)).Should().ThrowAsync<ApiException>()).Which;

        refused.StatusCode.Should().Be(426);
        refused.Message.Should().Be(ServerErrorCodes.ClientOutdatedText());
        ServerOutageMonitor.FriendlyError(refused).Should().Be(ServerErrorCodes.ClientOutdatedText());
        ServerTelegramBotApi.DescribeFields(refused).Should().Be(ServerErrorCodes.ClientOutdatedText());
        ReplayErrorPolicy.Classify(426, hasJsonPayload: false).Should().Be(ReplayVerdict.RetryNotifyOwner);
        ReplayErrorPolicy.Classify(426, hasJsonPayload: true).Should().Be(ReplayVerdict.RetryNotifyOwner);
    }

    [Fact]
    public void Item8_ExpiredDebtPrepayment_IsAnnouncedBeforeRemoval()
    {
        var saved = PendingDebtPrepaymentStore.FilePath;
        var dir = Path.Combine(Path.GetTempPath(), "nm-strict-prepay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            PendingDebtPrepaymentStore.FilePath = Path.Combine(dir, "pending.json");
            File.WriteAllText(PendingDebtPrepaymentStore.FilePath,
                JsonSerializer.Serialize(new[] { new PendingDebtPrepaymentStore.Entry { SaleId = "old", CashReceived = "20.00", CreatedUtc = DateTime.UtcNow.AddDays(-8) } }));
            var told = new List<string>();

            PendingDebtPrepaymentStore.DropExpired(e =>
            {
                PendingDebtPrepaymentStore.Get("old").Should().NotBeNull("сообщаем до снятия");
                told.Add(DebtPrepaymentTexts.QueueExpiry(e.CashReceived, e.CreatedUtc, removing: true));
            });

            told.Should().ContainSingle().Which.Should().Contain("20.00").And.Contain("снимается с очереди");
            PendingDebtPrepaymentStore.Get("old").Should().BeNull();
        }
        finally
        {
            PendingDebtPrepaymentStore.FilePath = saved;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
