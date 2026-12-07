using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-06 (второе ревью консигнации): журнал записи долгов и сервер сделок — настоящий SupplierDebtRecorder против подставного сервера (WireMock) и временной папки.
/// Номера начислений из журнала долгов (п. 4), снятие открытой строки очереди (п. 2), дубль сделки после создания (п. 6).</summary>
[Collection("SupplierDebtRecorderStatic")]
public sealed class ConsignmentRecorderReview2Tests : IDisposable
{
    private const string DealsPath = "/api/main/clients/sup1/deals/";
    private readonly FakeNurCrmServer _fake = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "debts-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string? _oldDir = SupplierDebtRecorder.DataDirOverride;
    private readonly string? _oldCompany = SupplierDebtRecorder.CompanyIdOverride;
    private readonly TimeSpan _oldDelay = SupplierDebtRecorder.UnknownRecheckDelay;

    public ConsignmentRecorderReview2Tests()
    {
        SupplierDebtRecorder.DataDirOverride = _dir;
        SupplierDebtRecorder.CompanyIdOverride = "company-1";
        SupplierDebtRecorder.UnknownRecheckDelay = TimeSpan.Zero;
    }

    public void Dispose()
    {
        SupplierDebtRecorder.DataDirOverride = _oldDir;
        SupplierDebtRecorder.CompanyIdOverride = _oldCompany;
        SupplierDebtRecorder.UnknownRecheckDelay = _oldDelay;
        _fake.Dispose();
        try
        {
            Directory.Delete(_dir, true);
        }
        catch
        {
            // временная папка — не критично
        }
    }

    private static readonly DateTime T0 = new(2026, 12, 1, 10, 0, 0);

    private static SupplierDebtRequest Req(string marker, double amount) => new("sup1", "Альфа", marker, "", amount, T0, T0.AddDays(30), 30, "consignment");

    private async Task<NurMarketApiClient> ApiAsync()
    {
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = _fake.Url });
        await api.LoginAsync("cashier@test.kg", "12345678");
        return api;
    }

    private static string Deal(string id, string marker, double amount) =>
        "{\"id\":\"" + id + "\",\"title\":\"Долги Альфа\",\"kind\":\"debt\",\"amount\":\"" + amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "\",\"note\":\"" + marker + " · приход\"}";

    private void Stub(string method, string path, int status, string body) => _fake.Json(method, path, status, body);

    // ------------------------------------------------------------------ п. 4: номера из журнала долгов

    [Fact]
    public async Task ConsignNumbers_ReadsAllStatuses_OfThisReceiptOnly()
    {
        var api = await ApiAsync();
        Stub("GET", DealsPath, 200, "{\"results\":[]}");
        Stub("POST", DealsPath, 201, "{\"id\":\"d1\",\"note\":\"consign:A-1\"}");
        (await SupplierDebtRecorder.RecordCoreAsync(api, Req("consign:A-1", 100))).Recorded.Should().BeTrue();
        _fake.Server.ResetMappings();
        Stub("GET", DealsPath, 200, "{\"results\":[]}");
        Stub("POST", DealsPath, 500, "{\"detail\":\"boom\"}");
        (await SupplierDebtRecorder.RecordCoreAsync(api, Req("consign:A-2", 50))).Recorded.Should().BeFalse();
        (await SupplierDebtRecorder.RecordCoreAsync(api, Req("consign:AB-7", 50))).Recorded.Should().BeFalse();

        SupplierDebtRecorder.ConsignNumbers("A").Should().BeEquivalentTo(new[] { 1, 2 }, "и записанный, и неудавшийся; чужой приход AB — нет");
        SupplierDebtRecorder.ConsignNumbers("AB").Should().BeEquivalentTo(new[] { 7 });
        SupplierDebtRecorder.ConsignNumbers("нет").Should().BeEmpty();
        ConsignmentRules.NextChargeNumber(new ConsignmentDoc { Id = "A" }, null, SupplierDebtRecorder.ConsignNumbers("A")).Should().Be(3);
    }

    // ------------------------------------------------------------------ п. 2: снятие строки очереди

    [Fact]
    public async Task CancelOpen_RemovesFailedRow_AndRefusesDoneAndFreshPending()
    {
        var api = await ApiAsync();
        Stub("GET", DealsPath, 200, "{\"results\":[]}");
        Stub("POST", DealsPath, 400, "{\"detail\":\"отказ\"}");
        (await SupplierDebtRecorder.RecordCoreAsync(api, Req("consign:A-1", 100))).Kind.Should().Be(SupplierDebtResultKind.Failed);
        SupplierDebtRecorder.LoadQueue().Open.Should().ContainSingle();
        (await SupplierDebtRecorder.CancelOpenAsync("consign:A-1")).Should().Be(DebtQueueCancel.Removed);
        SupplierDebtRecorder.LoadQueue().Open.Should().BeEmpty();
        (await SupplierDebtRecorder.CancelOpenAsync("consign:A-1")).Should().Be(DebtQueueCancel.NotFound);

        _fake.Server.ResetMappings();
        Stub("GET", DealsPath, 200, "{\"results\":[]}");
        Stub("POST", DealsPath, 201, "{\"id\":\"d2\",\"note\":\"consign:A-2\"}");
        (await SupplierDebtRecorder.RecordCoreAsync(api, Req("consign:A-2", 100))).Recorded.Should().BeTrue();
        (await SupplierDebtRecorder.CancelOpenAsync("consign:A-2")).Should().Be(DebtQueueCancel.AlreadyDone, "долг записан — строку не трогаем");

        // исход создания неизвестен (обрыв после отправки): строка pending, запрос ушёл только что — снимать рано
        _fake.Server.ResetMappings();
        Stub("GET", DealsPath, 200, "{\"results\":[]}");
        _fake.Server.Given(Request.Create().WithPath(DealsPath).UsingPost()).RespondWith(Response.Create().WithStatusCode(200).WithDelay(TimeSpan.FromSeconds(3)).WithBody("{}"));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var cut = await SupplierDebtRecorder.RecordCoreAsync(api, Req("consign:A-3", 70), cts.Token);
        cut.Recorded.Should().BeFalse();
        (await SupplierDebtRecorder.CancelOpenAsync("consign:A-3")).Should().Be(DebtQueueCancel.MaybeInFlight);
        SupplierDebtRecorder.LoadQueue().Open.Should().ContainSingle("строка не снята");
    }

    // ------------------------------------------------------------------ п. 6: дубль сделки с той же меткой после создания

    /// <summary>Сервер сделок: первое чтение — пусто, после POST — то, что в <paramref name="afterPost"/>.</summary>
    private void StubDealsAfterPost(string afterPost)
    {
        var posted = false;
        _fake.Server.Given(Request.Create().WithPath(DealsPath).UsingGet()).RespondWith(Response.Create().WithCallback(_ => new WireMock.ResponseMessage
        {
            StatusCode = 200,
            Headers = new Dictionary<string, WireMock.Types.WireMockList<string>> { ["Content-Type"] = new("application/json") },
            BodyData = new WireMock.Util.BodyData { DetectedBodyType = WireMock.Types.BodyType.String, BodyAsString = posted ? afterPost : "{\"results\":[]}" },
        }));
        _fake.Server.Given(Request.Create().WithPath(DealsPath).UsingPost()).RespondWith(Response.Create().WithCallback(_ =>
        {
            posted = true;
            return new WireMock.ResponseMessage
            {
                StatusCode = 201,
                Headers = new Dictionary<string, WireMock.Types.WireMockList<string>> { ["Content-Type"] = new("application/json") },
                BodyData = new WireMock.Util.BodyData { DetectedBodyType = WireMock.Types.BodyType.String, BodyAsString = "{\"id\":\"mine\",\"note\":\"consign:A-1\"}" },
            };
        }));
    }

    [Fact]
    public async Task Duplicate_TwoDealsWithOneMarker_AfterCreate_IsReportedNotHidden()
    {
        var api = await ApiAsync();
        // первое чтение сделок — пусто; после нашего POST — уже две сделки с одной меткой (другая касса создала в то же окно)
        StubDealsAfterPost("{\"results\":[" + Deal("other", "consign:A-1", 100) + "," + Deal("mine", "consign:A-1", 100) + "]}");

        var result = await SupplierDebtRecorder.RecordCoreAsync(api, Req("consign:A-1", 100));

        result.Kind.Should().Be(SupplierDebtResultKind.Duplicate, result.Error);
        result.Recorded.Should().BeTrue("долг записан — но задвоен");
        result.DealId.Should().Be("mine");
        SupplierDebtRecorder.ResultText(result).Should().Contain("ВНИМАНИЕ");
        SupplierDebtRecorder.LoadQueue().Open.Should().BeEmpty("журнал отметил долг записанным");
    }

    [Fact]
    public async Task NoDuplicate_SingleDeal_StaysCreated()
    {
        var api = await ApiAsync();
        StubDealsAfterPost("{\"results\":[" + Deal("mine", "consign:A-1", 100) + "]}");
        var one = await SupplierDebtRecorder.RecordCoreAsync(api, Req("consign:A-1", 100));
        one.Kind.Should().Be(SupplierDebtResultKind.Created, one.Error);
    }
}
