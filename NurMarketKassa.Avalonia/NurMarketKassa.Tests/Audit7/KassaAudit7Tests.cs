using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Packages;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace NurMarketKassa.Tests.Audit7;

/// <summary>2026-12-23 (независимый аудит кассы №7, Д-2): чек из «Некорректных чеков», проведённый в минус по PIN, досылается с X-Confirm-Token —
/// токен привязан к ключу чека (досылка идёт из очереди, а не из окна), живёт только для вошедшего пользователя и забывается после попытки.</summary>
[Collection("ServerFeatures")]
public sealed class QueuedNegativePinTokenTests
{
    private static JsonObject NegativeBody() => new()
    {
        ["items"] = new JsonArray(new JsonObject { ["product"] = Guid.NewGuid().ToString(), ["qty"] = "1" }),
        [NegativeStockPolicy.BodyField] = true,
    };

    [Fact]
    public void TokenForKey_BoundToKeyAndUser_AndForgotten()
    {
        var oldUser = PosApp.CurrentUserId;
        try
        {
            PosApp.CurrentUserId = "cashier-1";
            OwnerPinConfirm.SetForKey("q-1", "tok-q1");
            OwnerPinConfirm.ForKey("q-1").Should().Be("tok-q1");
            OwnerPinConfirm.ForKey("q-2").Should().BeNull("токен только для своего чека");
            OwnerPinConfirm.Current.Should().BeNull("общий токен основного пути не задан");

            PosApp.CurrentUserId = "cashier-2";
            OwnerPinConfirm.ForKey("q-1").Should().BeNull("сменился кассир — токен не годится");
            PosApp.CurrentUserId = "cashier-1";
            OwnerPinConfirm.ForKey("q-1").Should().BeNull("и не возвращается");

            OwnerPinConfirm.SetForKey("q-3", "tok-q3");
            OwnerPinConfirm.ClearForKey("q-3");
            OwnerPinConfirm.ForKey("q-3").Should().BeNull("после попытки досылки токен забыт");
        }
        finally
        {
            OwnerPinConfirm.ClearForKey("q-1");
            OwnerPinConfirm.ClearForKey("q-3");
            PosApp.CurrentUserId = oldUser;
        }
    }

    [Fact]
    public async Task QueueReplay_SendsConfirmTokenOfThatReceipt()
    {
        using var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/api/users/auth/login/").UsingMethod("POST"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"access\":\"a\",\"refresh\":\"r\",\"user\":{\"id\":\"u\"}}"));
        server.Given(Request.Create().WithPath("/api/main/pos/checkout/").UsingMethod("POST"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"id\":\"s1\"}"));
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url! });
        await api.LoginAsync("a@b.kg", "12345678");
        var sales = new SalesApiService(api);
        var oldUser = PosApp.CurrentUserId;
        try
        {
            PosApp.CurrentUserId = "cashier-1";
            OwnerPinConfirm.SetForKey("queue-key-1", "tok-queue");
            await sales.PosQuickCheckoutAsync(NegativeBody(), "queue-key-1", TimeSpan.FromSeconds(10));
            await sales.PosQuickCheckoutAsync(NegativeBody(), "queue-key-2", TimeSpan.FromSeconds(10));

            var reqs = server.LogEntries.Where(e => e.RequestMessage.Path == "/api/main/pos/checkout/").ToList();
            reqs.Should().HaveCount(2);
            reqs[0].RequestMessage.Headers!["X-Confirm-Token"].Single().Should().Be("tok-queue");
            reqs[1].RequestMessage.Headers!.ContainsKey("X-Confirm-Token").Should().BeFalse("у другого чека подтверждения нет");
        }
        finally
        {
            OwnerPinConfirm.ClearForKey("queue-key-1");
            PosApp.CurrentUserId = oldUser;
        }
    }
}

/// <summary>2026-12-23 (аудит №7, п. 3 и 4): «общий вес» — только у товаров из туш mode=shared (флаг компании carcasses_shared сам по себе товар общим не делает);
/// группа транзитивная; у товара общего веса выбора туши нет.</summary>
[Collection("ServerFeatures")]
public sealed class SharedCarcassScopeTests : IDisposable
{
    private readonly string _a = Guid.NewGuid().ToString(), _b = Guid.NewGuid().ToString(), _c = Guid.NewGuid().ToString(), _old = Guid.NewGuid().ToString();

    public SharedCarcassScopeTests()
    {
        ServerCarcasses.ResetForTests();
        ServerCarcasses.ModuleOverrideForTests = true;
        ServerStock.SetPoliciesForTests(new StockPolicies("", false, "allow", "warn", CarcassesShared: true));
        ServerCarcasses.SetForTests(ServerCarcasses.Parse(JsonDocument.Parse(
            "[{\"id\":\"s1\",\"mode\":\"shared\",\"left\":30,\"products\":[\"" + _a + "\",\"" + _b + "\"]}," +
            "{\"id\":\"s2\",\"mode\":\"shared\",\"left\":20,\"products\":[\"" + _b + "\",\"" + _c + "\"]}," +
            "{\"id\":\"o1\",\"left\":15,\"products\":[\"" + _old + "\"]}]").RootElement.Clone()));
    }

    public void Dispose()
    {
        ServerCarcasses.ResetForTests();
        ServerStock.SetPoliciesForTests(null);
    }

    [Fact]
    public void CompanyFlag_DoesNotMakeOldCarcassProductsShared()
    {
        ServerCarcasses.IsSharedProduct(_a).Should().BeTrue();
        ServerCarcasses.IsSharedProduct(_old).Should().BeFalse("товар старой туши «по туше» — выбор туши у него работает");
    }

    [Fact]
    public void SharedGroup_IsTransitive()
    {
        ServerCarcasses.SharedGroupOf(_a).Should().BeEquivalentTo(new[] { _a, _b, _c }, "А–Б в туше 1, Б–В в туше 2 → одна группа");
        ServerCarcasses.SharedGroupOf(_c).Should().BeEquivalentTo(new[] { _a, _b, _c });
        ServerCarcasses.SharedGroupOf(_c)[0].Should().Be(_c, "сам товар — первым");
        ServerCarcasses.SharedGroupOf(_old).Should().Equal(_old);
    }

    [Fact]
    public void SharedProduct_HasNoCarcassPicker_OldCarcassKeepsIt()
    {
        ServerCarcasses.HasFor(_a).Should().BeTrue("товар продаётся с туш (для проверок остатка)");
        ServerCarcasses.CanPickFor(_a).Should().BeFalse("общий вес — сервер списывает по очереди туш, выбора нет");
        ServerCarcasses.PickableFor(_a).Should().BeEmpty();
        ServerCarcasses.CanPickFor(_old).Should().BeTrue();
        ServerCarcasses.PickableFor(_old).Select(c => c.Id).Should().Equal("o1");
    }
}

/// <summary>2026-12-23 (аудит №7, Д-4): отрицательный остаток сервера (продажа в минус по PIN) не прячется за нулём.</summary>
public sealed class NegativeStockRereadTests
{
    [Theory]
    [InlineData(5, 0, 5)]
    [InlineData(5, 2, 3)]
    [InlineData(1, 3, 0)]   // сервер в плюсе, неотправленного больше — ноль (сервер мог уже учесть часть очереди)
    [InlineData(-3, 0, -3)] // продали в минус по PIN — показываем −3, а не 0
    [InlineData(-3, 2, -5)]
    public void ServerMinusUnsent(double server, double unsent, double expected) =>
        StockSyncService.WithUnsent(server, unsent).Should().Be(expected);
}

/// <summary>2026-12-23 (аудит №7, п. 7): неотправленные количества — из снимка очереди: один разбор очереди на её изменение, а не на каждый товар.</summary>
[Collection("Outbox")]
public sealed class FeedStockGuardSnapshotTests : IDisposable
{
    private readonly List<string> _ids = new();

    public void Dispose()
    {
        try { OfflineDatabase.RemoveIds(_ids); } catch (Exception) { /* временная база */ }
        FeedStockGuard.InvalidateSnapshot();
    }

    private void Add(string productId, double qty)
    {
        var e = new OfflineSaleEntry
        {
            Id = Guid.NewGuid().ToString("N"), PaymentMethod = "cash", CashReceived = "100", CreatedAt = DateTimeOffset.Now,
            CartJson = new JsonObject { ["items"] = new JsonArray(new JsonObject { ["product_id"] = productId, ["product_name"] = "Хлеб", ["quantity"] = qty, ["unit_price"] = 30.0 }) }.ToJsonString(),
        };
        OfflinePendingSalesStore.Append(e);
        _ids.Add(e.Id);
    }

    [Fact]
    public void ManyProducts_OneQueueParse_RebuiltOnQueueChange()
    {
        var products = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid().ToString()).ToList();
        foreach (var p in products)
            Add(p, 2);
        FeedStockGuard.InvalidateSnapshot();
        var before = FeedStockGuard.SnapshotBuildsForTests;

        foreach (var p in products)
        {
            FeedStockGuard.UnsentQuantity(p).Should().Be(2);
            FeedStockGuard.IsSendingNow(p).Should().BeFalse();
        }
        (FeedStockGuard.SnapshotBuildsForTests - before).Should().Be(1, "20 товаров × 2 вопроса — один разбор очереди");

        Add(products[0], 3); // очередь изменилась — снимок перестраивается
        FeedStockGuard.UnsentQuantity(products[0]).Should().Be(5);
        (FeedStockGuard.SnapshotBuildsForTests - before).Should().Be(2);
    }
}

/// <summary>2026-12-23 (аудит №7, Д-5/Д-6): повтор неизвестной оплаты долга — закрытая смена не тупик, а 409 idempotency_conflict выясняется по журналу ключей.</summary>
public sealed class DebtRetryOutcomeTests
{
    private static ApiException Api(int status, string code) => new($"HTTP {status}", status, JsonDocument.Parse("{\"code\":\"" + code + "\"}").RootElement.Clone());

    private static readonly PayDebtResult Ok = new(100, 0, 1, false);

    [Fact]
    public async Task ShiftClosed_RetriedWithoutShift_SameCall()
    {
        var shifts = new List<string?>();
        var result = await ClientDebtsApiService.PayRetryAwareAsync(shift =>
        {
            shifts.Add(shift);
            return shift is null ? Task.FromResult(Ok) : Task.FromException<PayDebtResult>(Api(400, "shift_closed"));
        }, () => Task.FromResult<IdempotencyRecord?>(null), "sh-old", isRetry: true, amount: 100);
        result.Should().Be(Ok);
        shifts.Should().Equal("sh-old", null);
    }

    [Fact]
    public async Task ConflictAfterBodyChange_RecordSuccess_IsPaid()
    {
        var calls = 0;
        var result = await ClientDebtsApiService.PayRetryAwareAsync(shift =>
        {
            calls++;
            return Task.FromException<PayDebtResult>(shift is null ? Api(409, "idempotency_conflict") : Api(400, "shift_closed"));
        }, () => Task.FromResult<IdempotencyRecord?>(new IdempotencyRecord(true, "done", 200, null, "POST /main/clients/x/pay-debt/")), "sh-old", isRetry: true, amount: 250);
        result.Paid.Should().Be(250);
        result.Replayed.Should().BeTrue("оплата уже проведена первой отправкой — второй раз не шлём");
        result.Left.Should().BeLessThan(0, "остаток неизвестен — перечитать с сервера");
        calls.Should().Be(2);
    }

    [Fact]
    public async Task ConflictAfterBodyChange_RecordFailure_NotApplied()
    {
        var act = () => ClientDebtsApiService.PayRetryAwareAsync(_ => Task.FromException<PayDebtResult>(Api(409, "idempotency_conflict")),
            () => Task.FromResult<IdempotencyRecord?>(new IdempotencyRecord(true, "done", 400, "shift_closed", null)), null, isRetry: true, amount: 100);
        await act.Should().ThrowAsync<ClientDebtsApiService.KeyRecordFailedException>();
    }

    [Fact]
    public async Task ConflictAfterBodyChange_RecordUnknown_StaysUnknown()
    {
        var act = () => ClientDebtsApiService.PayRetryAwareAsync(_ => Task.FromException<PayDebtResult>(Api(409, "idempotency_conflict")),
            () => throw new HttpRequestException("нет сети"), null, isRetry: true, amount: 100);
        (await act.Should().ThrowAsync<ApiException>()).Which.StatusCode.Should().Be(409, "исход не узнан — «исход неизвестен», не «не прошло»");
    }

    [Fact]
    public async Task NewPayment_NoFallbacks()
    {
        var calls = 0;
        var act = () => ClientDebtsApiService.PayRetryAwareAsync(_ => { calls++; return Task.FromException<PayDebtResult>(Api(400, "shift_closed")); },
            () => Task.FromResult<IdempotencyRecord?>(null), "sh", isRetry: false, amount: 100);
        await act.Should().ThrowAsync<ApiException>();
        calls.Should().Be(1, "новая оплата идёт как раньше");
    }
}

/// <summary>2026-12-23 (аудит №7, М-1, М-2, М-3): откат версии модуля — только из доверенного каталога; запасной ключ подписи; имена устройств Windows.</summary>
public sealed class ModuleSecurityAudit7Tests
{
    private static ModuleCatalogEntry Entry(string version, bool rollback) => new()
    {
        Module = "meat_counter", PackageId = "meat_counter.content", Version = version, Sha256 = new string('a', 64), Size = 10,
        Url = "api/main/marketplace/modules/packages/x/download/", Paid = false, Rollback = rollback,
    };

    [Fact]
    public void Rollback_OnlyFromTrustedCatalog()
    {
        var list = new List<ModuleCatalogEntry> { Entry("1.0.0", rollback: true), Entry("1.0.1", rollback: false) };
        ModulePackages.ApplyRollbackTrust(list, trusted: true).Should().BeSameAs(list);
        ModulePackages.ApplyRollbackTrust(list, trusted: false).Should().OnlyContain(e => !e.Rollback, "кэш без подписи / чужой сервер — откат не разрешаем");

        ModulePackages.IsTrustedCatalogServer(new Uri("https://app.nurcrm.kg/")).Should().BeTrue();
        ModulePackages.IsTrustedCatalogServer(new Uri("https://test.nurcrm.kg/")).Should().BeTrue();
        ModulePackages.IsTrustedCatalogServer(new Uri("http://app.nurcrm.kg/")).Should().BeFalse("не HTTPS");
        ModulePackages.IsTrustedCatalogServer(new Uri("https://nurcrm.kg.evil.com/")).Should().BeFalse("чужой хост");
        ModulePackages.IsTrustedCatalogServer(new Uri("https://localhost:5001/")).Should().BeFalse();
    }

    [Fact]
    public void ReserveSigningKey_IsEmbedded()
    {
        ModuleSigningKeys.Trusted.Should().HaveCount(2, "основной и запасной ключи");
        ModuleSigningKeys.Trusted.Select(ModuleSigningKeys.KeyId).Should().Contain("nurcrm-mod-56bf59db4df30fba");
    }

    [Theory]
    [InlineData("con.json")]
    [InlineData("NUL.png")]
    [InlineData("media/aux.svg")]
    [InlineData("prn.txt")]
    [InlineData("com1.json")]
    [InlineData("LPT9.png")]
    [InlineData("media/con.tar.png")]
    [InlineData("media/x.png.")]
    [InlineData("media/x.png ")]
    public void WindowsDeviceAndTrailingNames_Rejected(string path) =>
        ModulePackageFormat.IsSafeRelativePath(path).Should().BeFalse();

    [Theory]
    [InlineData("card.json")]
    [InlineData("media/console.png")]
    [InlineData("media/com10.png")]
    [InlineData("media/icon.svg")]
    public void NormalNames_Accepted(string path) =>
        ModulePackageFormat.IsSafeRelativePath(path).Should().BeTrue();
}
