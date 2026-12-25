using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using MediatR;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.Tests.ServerAnswers2811;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-25 (ответ сервера #0024a): старый путь (pos/sales/{id}/checkout/) ключ идемпотентности в продаже не хранит. Чек, ушедший старым путём с неясным исходом,
/// повторяется только старым путём — иначе быстрый путь (pos/checkout/) с новым ключом создаёт второй чек.
/// 1) досылка: корзины нет (404), а сборка новой сорвалась — отметка отправки остаётся, чек не уходит быстрым путём и досылается старым;
/// 2) оплата в кассе: неясная запись старого пути держит повтор не меньше 3 мин и по той же серверной корзине; исход так и не узнали — повтор только старым путём;
/// 3) досылка не смотрит на настройку «быстрая оплата» (она для оплаты в кассе).</summary>
[Collection("ServerFeatures")]
public sealed class LegacyUnknownDoubleReceiptTests : IDisposable
{
    private readonly FakeNurCrmServer _fake = new();
    private readonly string _shiftId = Guid.NewGuid().ToString();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly AppLanguage _savedLanguage = UserPreferences.Instance.Language;
    private readonly bool _savedQuick = UserPreferences.Instance.QuickCheckoutEnabled;
    private readonly string _savedUnknownFile = PendingUnknownCheckoutStore.FilePath;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-legacy-unknown-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<string> _names = new();

    private const string Paid = "{\"id\":\"sale-q\",\"number\":901,\"status\":\"paid\",\"total\":\"30.00\"}";

    public LegacyUnknownDoubleReceiptTests()
    {
        Directory.CreateDirectory(_dir);
        PendingUnknownCheckoutStore.FilePath = Path.Combine(_dir, "pending_unknown_checkout.json");
        PendingUnknownCheckoutStore.Clear();
        PosApp.ActiveShiftId = _shiftId;
        PosApp.AuthApi ??= Null<IAuthApiService>();
        UserPreferences.Instance.Language = AppLanguage.Russian;
        ServerOutageMonitor.ResetForTests();
    }

    public void Dispose()
    {
        try
        {
            OfflineDatabase.RemoveIds(OfflinePendingSalesStore.LoadAll()
                .Where(e => _names.Any(n => e.CartJson.Contains(n, StringComparison.Ordinal))).Select(e => e.Id).ToList());
        }
        catch (Exception) { }
        typeof(SyncService).GetField("_batchMissing", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, false);
        UserPreferences.Instance.QuickCheckoutEnabled = _savedQuick;
        UserPreferences.Instance.Language = _savedLanguage;
        PendingUnknownCheckoutStore.Clear();
        PendingUnknownCheckoutStore.FilePath = _savedUnknownFile;
        ServerOutageMonitor.ResetForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        _fake.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private string NewName(string prefix)
    {
        var name = prefix + "-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        return name;
    }

    private async Task ReplayAsync()
    {
        ServerOutageMonitor.ResetForTests();
        var api = await LoggedInAsync(_fake);
        var sync = new SyncService(new SalesApiService(api), DispatchProxy.Create<IAuthApiService, CheckoutIdempotencyTests.AuthOnlineStub>(), null!, null!, null!, null!);
        try
        {
            try { await sync.ProbeNowAsync(); await sync.TriggerSyncNowAsync(); }
            catch (Exception) { /* у подставных служб нет каталога и т. п. — важен итог по чеку */ }
        }
        finally
        {
            sync.Dispose();
        }
    }

    private async Task<PosCheckoutService> ServiceAsync(ICartService cart)
    {
        var api = await LoggedInAsync(_fake);
        return new PosCheckoutService(cart, new SalesApiService(api), new ShiftApiService(api),
            Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
    }

    /// <summary>Серверная корзина старого пути: sales/start → add-item → checkout.</summary>
    private string StubLegacy(int total)
    {
        var cartId = Guid.NewGuid().ToString();
        var cart = "{\"id\":\"" + cartId + "\",\"status\":\"open\",\"items\":[],\"total\":\"" + total + ".00\",\"subtotal\":\"" + total + ".00\"}";
        _fake.Json("POST", "/api/main/pos/sales/start/", 200, cart);
        _fake.Json("GET", $"/api/main/pos/carts/{cartId}/", 200, cart);
        _fake.Json("POST", $"/api/main/pos/sales/{cartId}/add-item/", 200, "{}");
        _fake.Json("POST", $"/api/main/pos/sales/{cartId}/checkout/", 200,
            "{\"id\":\"sale-leg\",\"number\":77,\"status\":\"paid\",\"total\":\"" + total + ".00\"}");
        return cartId;
    }

    private void StubQuickAndBatch()
    {
        _fake.Json("POST", "/api/main/pos/checkout/", 200, Paid);
        _fake.Json("POST", "/api/main/pos/checkout/batch/", 200, "{\"results\":[]}");
    }

    private string Queue(string name, Action<OfflineSaleEntry>? setup = null)
    {
        var entry = new OfflineSaleEntry
        {
            PaymentMethod = "cash", CashReceived = "30", CartJson = CartJson([(name, 3, 10, 0)]),
            ShiftId = _shiftId, CreatedAt = DateTimeOffset.Now.AddMinutes(-10),
        };
        setup?.Invoke(entry);
        OfflineDatabase.Append(entry);
        return entry.Id;
    }

    private static PosCheckoutRequest Cash30() => new() { PaymentMethod = "cash", CashReceived = "30.00", PrintReceipt = false, ExpectedTotal = 30 };

    private static string TokenCart(string name, string token, string? serverCartId = null, bool staging = false)
    {
        var root = JsonNode.Parse(CartJson([(name, 3, 10, 0)]))!.AsObject();
        root["check_token"] = token;
        if (serverCartId != null)
            root["id"] = serverCartId;
        if (staging)
            root["is_staging"] = true;
        return root.ToJsonString();
    }

    private static CartService RealCart(string json)
    {
        var cart = new CartService();
        using var doc = JsonDocument.Parse(json);
        cart.SetCart(doc.RootElement);
        return cart;
    }

    /// <summary>Неясная запись старого пути (QuickKey нет): корзина <paramref name="cartId"/>, <paramref name="age"/> назад.</summary>
    private static void SaveLegacyUnknown(string cartId, string? token, string cartJson, TimeSpan age) =>
        PendingUnknownCheckoutStore.Save(new PendingUnknownCheckoutStore.Entry
        {
            CartId = cartId, CheckToken = token, Method = "cash", CashReceived = "30.00", ExpectedTotal = 30, HadCashPart = true,
            Signature = PosCheckoutService.CartSignature(cartJson, 30), Lines = PosCheckoutService.CartLineParts(cartJson).ToList(),
            AtUtc = DateTime.UtcNow - age,
        });

    // ───────────── 1. досылка: корзины нет, сборка новой сорвалась ─────────────

    [Fact]
    public async Task Replay_CartMissing_RebuildFails_KeepsSubmittedMark_NoQuickOrBatch_ThenSentOnceByLegacy()
    {
        var oldCart = Guid.NewGuid().ToString();
        var a = Queue(NewName("missing-a"), e => { e.SyncCartId = oldCart; e.CheckoutSubmittedAt = DateTimeOffset.Now.AddMinutes(-10); });
        var b = Queue(NewName("missing-b"), e => { e.SyncCartId = Guid.NewGuid().ToString(); e.CheckoutSubmittedAt = DateTimeOffset.Now.AddMinutes(-10); });
        _fake.Json("GET", "/api/main/pos/carts/*", 404, "{\"detail\":\"Not found.\"}");
        _fake.Json("POST", "/api/main/pos/sales/start/", 500, "{\"detail\":\"boom\"}"); // сборка новой корзины падает до checkout
        StubQuickAndBatch();

        await ReplayAsync();

        var entry = OfflinePendingSalesStore.TryGetById(a)!;
        entry.SyncCartId.Should().BeNull("прежней корзины нет");
        entry.CheckoutSubmittedAt.Should().NotBeNull("отметка отправки старым путём остаётся — без неё чек ушёл бы быстрым путём с новым ключом");
        OfflinePendingSalesStore.TryGetById(b)!.CheckoutSubmittedAt.Should().NotBeNull();

        // Следующий проход: корзины снова «нет» — ни быстрого пути, ни пакета; чек собирается старым путём и проводится один раз.
        await ReplayAsync();
        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().BeEmpty("чек с отметкой старого пути быстрым путём и пакетом не идёт");

        _fake.Server.Reset();
        _fake.StubLogin();
        _fake.Json("GET", "/api/main/pos/carts/*", 404, "{\"detail\":\"Not found.\"}");
        StubQuickAndBatch();
        var newCart = StubLegacy(30);
        OfflinePendingSalesStore.Update(b, e => e.Status = OfflineSaleEntry.Failed); // второй чек — только чтобы проверить, что пакет не собрался; дальше не мешает
        await ReplayAsync();
        await ReplayAsync();

        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().BeEmpty("и после пересборки — только старый путь");
        Requests(_fake, "POST", $"/pos/sales/{newCart}/checkout/").Should().ContainSingle("чек не застревает: досылается старым путём ровно один раз");
    }

    // ───────────── 2. оплата в кассе: неясная попытка старым путём ─────────────

    [Fact]
    public void UnknownCheckoutSettle_IsNotShorterThanLegacySettle()
    {
        PosCheckoutService.UnknownCheckoutSettle.Should().BeGreaterThanOrEqualTo(SyncService.LegacyCheckoutSettleTime,
            "запрос старого пути за Cloudflare живёт до ~100 с — раньше 70 с повтор уходил, пока первый ещё проводился");
    }

    [Fact]
    public async Task LegacyUnknown_100SecondsAgo_CartOpen_SameCheck_RetryIsHeld_NoQuickPath()
    {
        var name = NewName("held-100");
        var token = "tok-" + name;
        var json = TokenCart(name, token);
        var oldCart = Guid.NewGuid().ToString();
        SaveLegacyUnknown(oldCart, token, json, TimeSpan.FromSeconds(100));
        _fake.Json("GET", $"/api/main/pos/carts/{oldCart}/", 200, "{\"id\":\"" + oldCart + "\",\"status\":\"open\",\"items\":[]}");
        StubQuickAndBatch();
        var service = await ServiceAsync(MakeCart(json));

        var result = await service.CheckoutAsync(Cash30());

        result.IsSuccess.Should().BeFalse("через 100 с сервер ещё может проводить первый checkout");
        result.ErrorMessage.Should().Contain("ещё проверяется");
        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().BeEmpty("быстрый путь с новым ключом создал бы второй чек");
        PendingUnknownCheckoutStore.Load().Should().NotBeNull("запись не снята");
    }

    [Fact]
    public async Task LegacyUnknown_OnTheSameServerCart_OtherToken_RetryIsHeld_NoQuickPath()
    {
        var name = NewName("held-cart");
        var oldCart = Guid.NewGuid().ToString();
        var json = TokenCart(name, "tok-new-" + name, serverCartId: oldCart);
        // Прошлая попытка — та же серверная корзина, но жетон другой и состав другой (кассир добавил товар): «тот же чек» по жетону не узнать.
        SaveLegacyUnknown(oldCart, "tok-old-" + name, CartJson([(name + " старое", 1, 10, 0)]), TimeSpan.FromSeconds(30));
        _fake.Json("GET", $"/api/main/pos/carts/{oldCart}/", 200, "{\"id\":\"" + oldCart + "\",\"status\":\"open\",\"items\":[]}");
        StubQuickAndBatch();
        var cart = RealCart(json);
        cart.CartId.Should().Be(oldCart, "чек кассы привязан к той же серверной корзине");
        var service = await ServiceAsync(cart);

        var result = await service.CheckoutAsync(Cash30());

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("ещё проверяется");
        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().BeEmpty("по корзине висит неясная попытка старым путём");
    }

    [Fact]
    public async Task LegacyUnknown_OutcomeNeverLearned_RetryGoesOnlyByLegacyPath()
    {
        var name = NewName("giveup");
        var token = "tok-" + name;
        var json = TokenCart(name, token, staging: true);
        var oldCart = Guid.NewGuid().ToString();
        SaveLegacyUnknown(oldCart, token, json, PosCheckoutService.UnknownCheckoutGiveUp + TimeSpan.FromMinutes(1));
        _fake.Json("GET", $"/api/main/pos/carts/{oldCart}/", 500, "{\"detail\":\"boom\"}"); // статус прошлой попытки узнать нельзя
        StubQuickAndBatch();
        var newCart = StubLegacy(30);
        var service = await ServiceAsync(RealCart(json));

        var result = await service.CheckoutAsync(Cash30());

        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().BeEmpty("после неясного исхода старого пути повтор только старым путём");
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Requests(_fake, "POST", $"/pos/sales/{newCart}/checkout/").Should().ContainSingle("повтор ушёл старым путём");
    }

    // ───────────── 3. досылка не смотрит на настройку «быстрая оплата» ─────────────

    [Fact]
    public async Task Replay_QuickSettingOff_StillSendsByQuickPath_WithItsKey_NotByLegacy()
    {
        UserPreferences.Instance.QuickCheckoutEnabled = false;
        typeof(SyncService).GetField("_batchMissing", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, true); // один чек — одиночная досылка
        var id = Queue(NewName("setting-off"));
        StubQuickAndBatch();
        var legacyCart = StubLegacy(30);

        await ReplayAsync();

        var quick = Requests(_fake, "POST", "/api/main/pos/checkout/");
        quick.Should().ContainSingle("настройка «быстрая оплата» — для оплаты в кассе, досылку она не выключает");
        Header(quick.Single(), "Idempotency-Key").Should().Be(id);
        BodyOf(quick.Single()).ContainsKey("sold_at").Should().BeTrue("быстрый путь несёт дату продажи — старый её теряет");
        Requests(_fake, "POST", "/api/main/pos/sales/start/").Should().BeEmpty();
        Requests(_fake, "POST", $"/pos/sales/{legacyCart}/checkout/").Should().BeEmpty();
    }

    [Fact]
    public async Task Replay_QuickSettingOff_TwoReceipts_GoAsBatch()
    {
        UserPreferences.Instance.QuickCheckoutEnabled = false;
        var a = Queue(NewName("batch-off-a"));
        var b = Queue(NewName("batch-off-b"));
        StubQuickAndBatch();
        StubLegacy(30);

        await ReplayAsync();

        var batch = Requests(_fake, "POST", "/api/main/pos/checkout/batch/");
        batch.Should().NotBeEmpty("пакет тоже не смотрит на настройку");
        var sent = batch.First().RequestMessage.Body ?? "";
        sent.Should().Contain(a).And.Contain(b);
        Requests(_fake, "POST", "/api/main/pos/sales/start/").Should().BeEmpty();
    }

    [Fact]
    public async Task Replay_QuickSettingOn_ReceiptWithLegacyMarks_StaysOnLegacyPath()
    {
        UserPreferences.Instance.QuickCheckoutEnabled = true;
        var oldCart = Guid.NewGuid().ToString();
        Queue(NewName("marks-on"), e => { e.SyncCartId = oldCart; e.CheckoutSubmittedAt = DateTimeOffset.Now.AddMinutes(-10); });
        _fake.Json("GET", $"/api/main/pos/carts/{oldCart}/", 200, "{\"id\":\"" + oldCart + "\",\"status\":\"checked_out\",\"items\":[]}");
        StubQuickAndBatch();

        await ReplayAsync();

        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().BeEmpty("чек с отметками старого пути быстрым путём не шлём");
        Requests(_fake, "POST", "/api/main/pos/sales/start/").Should().BeEmpty("корзина уже оплачена — повтора нет");
    }
}
