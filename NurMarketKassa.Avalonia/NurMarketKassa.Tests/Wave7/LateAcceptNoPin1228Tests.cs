using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace NurMarketKassa.Tests.Wave7;

/// <summary>2026-12-28 (решение владельца: «если нет PIN, то дай доступ без PIN — отправку чеков, даже если старше 7 дней»): has_pin=false или verify → pin_not_set —
/// окно PIN не нужно, чек уходит с accept_late без X-Confirm-Token; сервер всё равно отказал — чек в «Требует проверки» с понятным текстом. Сервер — WireMock.</summary>
[Collection("ServerFeatures")]
public sealed class LateAcceptNoPin1228Tests : IDisposable
{
    private readonly List<string> _log = new();
    private readonly Action<string, string>? _oldMirror = PosLogger.Mirror;
    private readonly List<string> _entries = new();

    public LateAcceptNoPin1228Tests()
    {
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.OfflineAcceptLate);
        PosLogger.Mirror = (cat, msg) => { lock (_log) _log.Add(cat + " " + msg); };
        SyncService.ResetLatePinLockForTests();
    }

    public void Dispose()
    {
        PosLogger.Mirror = _oldMirror;
        ServerCapabilities.SetFeaturesForTests();
        OutboxSentNotes.Clear();
        foreach (var id in _entries)
        {
            OfflinePendingSalesStore.MarkSynced(id, null);
            OfflinePendingSalesStore.RemoveSynced(id);
        }
    }

    private static async Task<(WireMockServer Server, SyncService Sync)> StartAsync(int status, string body)
    {
        var server = WireMockServer.Start();
        Json(server, "/api/users/auth/login/", 200, "{\"access\":\"a\",\"refresh\":\"r\",\"user\":{\"id\":\"u\"}}");
        Json(server, "/api/main/pos/checkout/", status, body);
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url! });
        await api.LoginAsync("a@b.kg", "12345678");
        return (server, new SyncService(new SalesApiService(api), null!, null!, null!, null!, null!));
    }

    private static void Json(WireMockServer server, string path, int status, string body) =>
        server.Given(Request.Create().WithPath(path).UsingMethod("POST"))
            .RespondWith(Response.Create().WithStatusCode(status).WithHeader("Content-Type", "application/json").WithBody(body));

    private OfflineSaleEntry OldEntry(int daysOld = 10)
    {
        var e = new OfflineSaleEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            PaymentMethod = "cash",
            CashReceived = "100",
            CartJson = new JsonObject
            {
                ["items"] = new JsonArray(new JsonObject { ["product_id"] = Guid.NewGuid().ToString(), ["product_name"] = "Хлеб", ["quantity"] = 2, ["unit_price"] = 30.0 }),
            }.ToJsonString(),
            CreatedAt = DateTimeOffset.Now.AddDays(-daysOld),
            Status = OfflineSaleEntry.Failed,
            ReviewNeeded = true,
            TooOldForServer = true,
        };
        OfflinePendingSalesStore.Append(e);
        _entries.Add(e.Id);
        return e;
    }

    [Fact]
    public async Task PinMissing_PinIsNeverAsked()
    {
        var asked = false;
        var approval = await SyncService.ApproveLateAsync(true, () => { asked = true; return Task.FromResult<LatePinResult?>(null); });
        asked.Should().BeFalse("PIN не задан — окно PIN не показываем");
        approval.Should().Be(new LateApproval(null, null, true));
    }

    [Fact]
    public async Task VerifyAnsweredPinNotSet_GoesWithoutPin_CancelStops_OkKeepsToken()
    {
        (await SyncService.ApproveLateAsync(false, () => Task.FromResult<LatePinResult?>(new LatePinResult(LatePinStatus.Error, null, "x", PinNotSet: true))))
            .Should().Be(new LateApproval(null, null, true));
        (await SyncService.ApproveLateAsync(false, () => Task.FromResult<LatePinResult?>(null))).Should().BeNull("отмена — ничего не шлём");
        (await SyncService.ApproveLateAsync(false, () => Task.FromResult<LatePinResult?>(new LatePinResult(LatePinStatus.Ok, "t", "", 300))))
            .Should().Be(new LateApproval("t", 300, false));
    }

    [Fact]
    public async Task NoPin_ServerAccepts_SentWithAcceptLateWithoutToken_AndLogged()
    {
        var (server, sync) = await StartAsync(201, "{\"id\":\"sale-1\"}");
        using var _ = server;
        var entry = OldEntry();

        var result = await sync.SendLateAcceptedAsync(entry.Id, null, "Айгуль", pinNotSet: true);

        result.Ok.Should().BeTrue(result.Message);
        var req = server.LogEntries.Single(e => e.RequestMessage.Path == "/api/main/pos/checkout/");
        req.RequestMessage.Headers!.ContainsKey("X-Confirm-Token").Should().BeFalse();
        req.RequestMessage.Headers["Idempotency-Key"].Single().Should().Be(entry.Id);
        var body = JsonNode.Parse(req.RequestMessage.Body!)!;
        body["accept_late"]!.GetValue<bool>().Should().BeTrue();
        body["sold_at"].Should().NotBeNull();
        OfflinePendingSalesStore.TryGetById(entry.Id).Should().BeNull();
        lock (_log) _log.Should().Contain(l => l.Contains("старый чек отправлен без PIN — PIN владельца не задан") && l.Contains("Айгуль"));
    }

    [Theory]
    [InlineData(400, "{\"code\":\"offline_too_old\",\"max_days\":7,\"late_max_days\":90}")]
    [InlineData(400, "{\"code\":\"pin_required\"}")]
    [InlineData(400, "{\"accept_late\":[\"confirm needed\"]}")]
    [InlineData(403, "{\"detail\":\"forbidden\"}")]
    public async Task NoPin_ServerRefuses_StaysForReview_ClearText_BatchStops(int status, string body)
    {
        var (server, sync) = await StartAsync(status, body);
        using var _ = server;
        var first = OldEntry(12);
        var second = OldEntry(10);

        var batch = await sync.SendLateAcceptedBatchAsync(new[] { first.Id, second.Id }, null, null, "Кассир", pinNotSet: true);

        batch.Sent.Should().Be(0);
        batch.TokenExpired.Should().BeFalse("PIN не спрашиваем — вводить нечего");
        batch.Remaining.Should().Be(1);
        batch.Message.Should().Contain("Сервер требует PIN владельца для чеков старше 7 суток").And.NotContain("введите PIN ещё раз");
        server.LogEntries.Count(e => e.RequestMessage.Path == "/api/main/pos/checkout/").Should().Be(1, "повторов нет");
        var left = OfflinePendingSalesStore.TryGetById(first.Id)!;
        left.CheckoutCompleted.Should().BeFalse();
        left.ReviewNeeded.Should().BeTrue("фоновая отправка такие чеки не берёт");
        left.LastError.Should().Be(SyncService.ServerRequiresOwnerPinText());
    }

    [Fact]
    public async Task NoPin_OtherRefusal_KeepsItsOwnReason()
    {
        var (server, sync) = await StartAsync(400, "{\"detail\":\"shift closed\"}");
        using var _ = server;
        var entry = OldEntry();

        var result = await sync.SendLateAcceptedAsync(entry.Id, null, "Кассир", pinNotSet: true);

        result.Ok.Should().BeFalse();
        result.PinRequired.Should().BeFalse();
        result.Message.Should().Contain("смена");
    }

    [Fact]
    public async Task NoPin_OlderThan90Days_StillNotSent()
    {
        var (server, sync) = await StartAsync(201, "{\"id\":\"s\"}");
        using var _ = server;
        var entry = OldEntry(100);

        (await sync.SendLateAcceptedAsync(entry.Id, null, "Кассир", pinNotSet: true)).Ok.Should().BeFalse();
        server.LogEntries.Count(e => e.RequestMessage.Path == "/api/main/pos/checkout/").Should().Be(0);
    }
}
