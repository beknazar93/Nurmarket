using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Audit3;
using NurMarketKassa.Tests.Basket;
using NurMarketKassa.Tests.Checkout;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Audit4;

/// <summary>2026-12-23 (независимый аудит кассы №4, п. 1, Б-1): пополнение при поштучной продаже — в акт уходят ПАЧКИ (штуки ÷ штук в пачке), а не штуки как пачки.</summary>
public sealed class ReplenishPiecesToPacksTests
{
    [Fact]
    public void Pieces_GoToStock_AsPacks()
    {
        ReplenishOnSaleGate.ToStockUnits(5, 20).Should().Be(0.25, "5 шт из пачки 20 = 0,25 пачки, а не 5 пачек (100 шт)");
        ReplenishOnSaleGate.ToStockUnits(6, 6).Should().Be(1);
        ReplenishOnSaleGate.ToStockUnits(1, 6).Should().Be(0.167, "3 знака — как хранит сервер");
        ReplenishOnSaleGate.ToStockUnits(3, 0).Should().Be(3, "не поштучно — количество как есть");
        ReplenishOnSaleGate.ToStockUnits(2.5, 1).Should().Be(2.5);
    }
}

/// <summary>2026-12-23 (аудит №4, п. 5, Б-5): «Поштучно» — только целые штуки.</summary>
public sealed class WholePiecesRuleTests
{
    [Fact]
    public void OnlyWholePieces()
    {
        QuantityRules.IsWholeCount(3).Should().BeTrue();
        QuantityRules.IsWholeCount(2.5).Should().BeFalse("на экране 37,50, а в чек ушло бы 2 шт (30,00)");
        QuantityRules.IsWholeCount(0.999999999).Should().BeTrue("хвост двоичной дроби — целое");
        QuantityRules.IsWholeCount(0).Should().BeFalse();
        QuantityRules.IsWholeCount(double.NaN).Should().BeFalse();
    }
}

/// <summary>2026-12-23 (аудит №4, п. 2, Б-2; решение владельца 23.12): «Продавать без остатка» ВЫКЛЮЧЕНА — наличный/карточный чек при связи идёт быстрым путём с ожиданием
/// ответа сервера (отказ insufficient_stock → окно PIN владельца), а не в фон с offline:true. Включена — всё как раньше. Настройку меняет тест.</summary>
// 2026-12-23: коллекция ServerFeatures (как InsufficientStockOwnerPinTests): ServerOutageMonitor не сбрасывается — сброс посреди чужого теста очереди приходов отправлял приход «без связи».
[Collection("ServerFeatures")]
public sealed class SellWithoutStockOffNoBackgroundTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-a4bg-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;
    private readonly bool _oldSell = UserPreferences.Instance.SellWithoutStock;
    private readonly Func<string, CatalogProductTileVm?> _lookup = NegativeStockPolicy.TileLookup;

    public SellWithoutStockOffNoBackgroundTests()
    {
        UserPreferences.Instance.Language = AppLanguage.Russian;
        ServerCapabilities.DirOverride = _dir;
        ServerCapabilities.SetFeaturesForTests();
        ServerCapabilities.Reset();
        DeviceIdentity.DirOverride = _dir;
        DeviceIdentity.ResetForTests();
    }

    public void Dispose()
    {
        UserPreferences.Instance.Language = _oldLanguage;
        UserPreferences.Instance.SellWithoutStock = _oldSell;
        NegativeStockPolicy.TileLookup = _lookup;
        ServerCapabilities.DirOverride = null;
        ServerCapabilities.SetFeaturesForTests();
        DeviceIdentity.DirOverride = null;
        DeviceIdentity.ResetForTests();
        PosApp.ActiveShiftId = null;
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static ApiException Shortage() => new("Недостаточно остатка", 400, JsonDocument.Parse(
        """{"code":"insufficient_stock","errors":[{"code":"insufficient_stock","product_name":"Сахар","available":"1","requested":"3"}]}""").RootElement.Clone());

    private static (PosCheckoutService Svc, InsufficientStockOwnerPinTests.ApiProxy Api, string CartJson) Service()
    {
        PosApp.ActiveShiftId = Guid.NewGuid().ToString();
        var cart = System.Reflection.DispatchProxy.Create<ICartService, InsufficientStockOwnerPinTests.CartProxy>();
        var json = new JsonObject
        {
            ["items"] = new JsonArray(new JsonObject { ["product_id"] = Guid.NewGuid().ToString(), ["product_name"] = "Сахар", ["quantity"] = 3, ["unit_price"] = 10.0 }),
        }.ToJsonString();
        ((InsufficientStockOwnerPinTests.CartProxy)(object)cart).Json = json;
        var api = System.Reflection.DispatchProxy.Create<InsufficientStockOwnerPinTests.ITestSalesApi, InsufficientStockOwnerPinTests.ApiProxy>();
        ((InsufficientStockOwnerPinTests.ApiProxy)(object)api).Refuse = _ => Shortage();
        return (new PosCheckoutService(cart, api, null!, null!, null!, null!, Null<IAutonomousAuthService>()), (InsufficientStockOwnerPinTests.ApiProxy)(object)api, json);
    }

    private static PosCheckoutRequest Cash() => new() { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30, BackgroundSend = true };

    private static string? Blocker(PosCheckoutService svc, string cartJson) =>
        (string?)typeof(PosCheckoutService).GetMethod("BackgroundBlocker", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(svc, [Cash(), cartJson, 30.0, Guid.NewGuid().ToString("N"), null]);

    [Fact]
    public void Blocker_OnlyWhenSettingIsOff()
    {
        var (svc, _, json) = Service();
        UserPreferences.Instance.SellWithoutStock = false;
        Blocker(svc, json).Should().Contain("Продавать без остатка", "выключена — ждём сервер, он проверит остаток");
        UserPreferences.Instance.SellWithoutStock = true;
        (Blocker(svc, json) ?? "").Should().NotContain("Продавать без остатка", "включена — фон как раньше");
    }

    [Fact]
    public async Task SettingOff_CashWaitsForServer_ShortageGoesToOwnerPin()
    {
        UserPreferences.Instance.SellWithoutStock = false;
        var (svc, api, _) = Service();
        var m = typeof(PosCheckoutService).GetMethod("TryQuickCheckoutAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var task = (Task)m.Invoke(svc, [Cash(), CancellationToken.None, CancellationToken.None, TimeSpan.FromSeconds(30)])!;
        await task;
        var result = (PosCheckoutResult?)task.GetType().GetProperty("Result")!.GetValue(task);

        result.Should().NotBeNull();
        result!.IsSuccess.Should().BeFalse();
        result.SentInBackground.Should().BeFalse("при выключенной настройке чек не оформляется в фоне");
        result.InsufficientStock.Should().BeTrue("сервер проверил остаток — касса предложит PIN владельца");
        api.Bodies.Should().ContainSingle();
        api.Bodies[0].ContainsKey(NegativeStockPolicy.BodyField).Should().BeFalse();
    }

    /// <summary>2026-12-23 (ответ бэкенда #0019a): флаг снимает и запреты просрочки/резерва — онлайн-тело по настройке его больше не несёт; досылка очереди (продажа уже была) — несёт.</summary>
    [Fact]
    public void SettingOn_OnlineBodyHasNoFlag_QueueReplayAndPinRetryHaveIt()
    {
        UserPreferences.Instance.SellWithoutStock = true;
        var cart = new JsonObject
        {
            ["items"] = new JsonArray(new JsonObject { ["product_id"] = Guid.NewGuid().ToString(), ["product_name"] = "Сахар", ["quantity"] = 3, ["unit_price"] = 10.0 }),
        }.ToJsonString();
        var shift = Guid.NewGuid().ToString();
        QuickCheckoutBody.TryBuild(cart, "cash", "30", null, null, shift, null, false, null, false, out _)!
            .ContainsKey(NegativeStockPolicy.BodyField).Should().BeFalse("онлайн — флаг только после отказа insufficient_stock");
        QuickCheckoutBody.TryBuild(cart, "cash", "30", null, null, shift, null, false, null, false, out _, keepExpenseLines: true)!
            [NegativeStockPolicy.BodyField]!.GetValue<bool>().Should().BeTrue("досылка очереди — продажа уже состоялась, как раньше");
        QuickCheckoutBody.TryBuild(cart, "cash", "30", null, null, shift, null, false, null, false, out _, allowNegativeStock: true)!
            [NegativeStockPolicy.BodyField]!.GetValue<bool>().Should().BeTrue("повтор после отказа");
        UserPreferences.Instance.SellWithoutStock = false;
        QuickCheckoutBody.TryBuild(cart, "cash", "30", null, null, shift, null, false, null, false, out _, keepExpenseLines: true)!
            .ContainsKey(NegativeStockPolicy.BodyField).Should().BeFalse("выключено — тело прежнее");
    }

    [Fact]
    public async Task SettingOn_FirstSendWithoutFlag_RefusalComesBackForRetry()
    {
        UserPreferences.Instance.SellWithoutStock = true;
        var (svc, api, _) = Service();
        var m = typeof(PosCheckoutService).GetMethod("TryQuickCheckoutAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var request = new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30 };
        var task = (Task)m.Invoke(svc, [request, CancellationToken.None, CancellationToken.None, TimeSpan.FromSeconds(30)])!;
        await task;
        var result = (PosCheckoutResult?)task.GetType().GetProperty("Result")!.GetValue(task);

        result.Should().NotBeNull();
        result!.InsufficientStock.Should().BeTrue("отказ возвращается кассе — она повторит с флагом без вопроса");
        api.Bodies.Should().ContainSingle();
        api.Bodies[0].ContainsKey(NegativeStockPolicy.BodyField).Should().BeFalse("флаг не уходит заранее");
    }

    [Fact]
    public void LocalShortage_NamesWhatIsShort()
    {
        var tiles = new Dictionary<string, CatalogProductTileVm>
        {
            ["cola"] = new("cola", "Кола", "80.00 сом", false) { Unit = "шт", Quantity = 1 },
            ["tea"] = new("tea", "Чай", "50.00 сом", false) { Unit = "шт", Quantity = 5 },
        };
        NegativeStockPolicy.TileLookup = id => tiles.TryGetValue(id, out var t) ? t : null;
        var body = new JsonObject
        {
            ["items"] = new JsonArray(
                new JsonObject { ["product"] = "cola", ["qty"] = "3", ["price"] = "80.00" },
                new JsonObject { ["product"] = "tea", ["qty"] = "2", ["price"] = "50.00" }),
        };
        NegativeStockPolicy.LocalShortage(body).Should().ContainSingle().Which.Should().Contain("Кола");
        tiles["cola"].Quantity = 3;
        NegativeStockPolicy.LocalShortage(body).Should().BeEmpty();
    }
}

/// <summary>2026-12-23 (аудит №4, п. 3, Б-3): «провести» дошло без ответа, запрос состояния акта падает — касса не предлагает «Пересчитать» (иначе расхождение применилось бы дважды),
/// а говорит «исход неизвестен». Удалось узнать со второго раза — проводит как есть.</summary>
[Collection("RevisionDraftFile")]
public sealed class RevisionUnknownOutcomeTests
{
    private sealed class FakeInventory : IInventoryApiService
    {
        public readonly Dictionary<string, (IReadOnlyList<InventorySessionItem> Items, bool Applied)> Sessions = new();
        public int Created;
        public int FailGets;
        public Exception? FailApplyAfterServerDidIt;

        public Task<string?> CreateSessionAsync(string note, IReadOnlyList<InventorySessionItem> items, CancellationToken ct = default)
        {
            var id = "act" + (++Created);
            Sessions[id] = (items.ToList(), false);
            return Task.FromResult<string?>(id);
        }

        public Task ApplySessionAsync(string sessionId, bool allowNegative, CancellationToken ct = default)
        {
            Sessions[sessionId] = (Sessions[sessionId].Items, true);
            if (FailApplyAfterServerDidIt is { } e)
            {
                FailApplyAfterServerDidIt = null;
                return Task.FromException(e); // сервер провёл, ответ потерялся
            }
            return Task.CompletedTask;
        }

        public Task<InventorySessionInfo?> GetSessionAsync(string sessionId, CancellationToken ct = default)
        {
            if (FailGets > 0)
            {
                FailGets--;
                return Task.FromException<InventorySessionInfo?>(new HttpRequestException("нет связи"));
            }
            return Task.FromResult<InventorySessionInfo?>(new InventorySessionInfo(sessionId, Sessions[sessionId].Applied ? "applied" : "draft", Sessions[sessionId].Applied));
        }
    }

    private static CatalogProductTileVm Cola(double qty) => new("cola-rev4", "Кола 1 л", "80.00 сом", false) { Unit = "шт", Quantity = qty };

    private static Func<CancellationToken, Task<IReadOnlyList<CatalogProductTileVm>>> Fresh(double qty) =>
        _ => Task.FromResult<IReadOnlyList<CatalogProductTileVm>>(new[] { Cola(qty) });

    /// <summary>Учёт 20, факт 15. «Провести» прошло на сервере (остаток 15), ответ и все запросы состояния потерялись.</summary>
    private static async Task<(RevisionSession S, FakeInventory Api)> AppliedButAnswerLost()
    {
        var s = RevisionSession.Start(new[] { Cola(20) }, new RevisionOptions { PersistDraft = false });
        s.SetFact(s.FindById("cola-rev4")!, 15).Should().BeTrue();
        var api = new FakeInventory { FailApplyAfterServerDidIt = new HttpRequestException("обрыв"), FailGets = 100 };
        (await s.ApplyAsync(api)).Status.Should().Be(RevisionApplyStatus.Failed);
        api.Sessions["act1"].Applied.Should().BeTrue("сервер провёл");
        return (s, api);
    }

    [Fact]
    public async Task StateUnknown_NoRecountOffer_OutcomeUnknown()
    {
        var (s, api) = await AppliedButAnswerLost();
        RevisionStaleActs? asked = null;
        var result = await s.ApplyAsync(api, staleRefresh: Fresh(15), confirmStale: info => { asked = info; return Task.FromResult(true); });

        result.Status.Should().Be(RevisionApplyStatus.Failed);
        asked.Should().BeNull("«Пересчитать» не предлагается, пока исход прошлого «провести» неизвестен");
        result.ErrorMessage.Should().Contain("неизвест");
        api.Created.Should().Be(1, "второго акта нет — расхождение не применится дважды (15 → 10)");
    }

    [Fact]
    public async Task StateKnownOnSecondAsk_AppliedAct_IsNotRepeated()
    {
        var (s, api) = await AppliedButAnswerLost();
        api.FailGets = 1; // первый запрос состояния падает, повтор отвечает
        RevisionStaleActs? asked = null;
        var result = await s.ApplyAsync(api, staleRefresh: Fresh(15), confirmStale: info => { asked = info; return Task.FromResult(true); });

        result.Status.Should().Be(RevisionApplyStatus.Done, result.ErrorMessage);
        asked.Should().BeNull("акт уже проведён — пересчитывать нечего");
        api.Created.Should().Be(1);
    }
}

/// <summary>2026-12-23 (аудит №4, п. 7, Б-7): «−2» оборвалось (на сервере проведено), кассир вводит «−3» — касса сначала сообщает, что прошлое прошло, и не списывает вслепую.</summary>
[Collection("BackgroundReceivingQueue")]
public sealed class StockChangeOtherNumberAfterLossTests : IDisposable
{
    private readonly List<CatalogProductTileVm> _saved = CatalogCacheService.Products.ToList();
    private readonly ICatalogApiService? _catalog = PosApp.CatalogApi;
    private readonly IInventoryApiService? _inventory = ProductActions.InventoryApi;
    private readonly FakeInventory _inv = new();
    private readonly PendingStockActsRestartTests.Stocks _stocks;
    private readonly string _file = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "psa4-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly string _run = Guid.NewGuid().ToString("N")[..8];

    private sealed class FakeInventory : IInventoryApiService
    {
        public readonly Dictionary<string, (IReadOnlyList<InventorySessionItem> Items, bool Applied)> Sessions = new();
        public int Created;
        public Exception? FailApplyAfterServerDidIt;
        public Action<string>? OnApplied;

        public Task<string?> CreateSessionAsync(string note, IReadOnlyList<InventorySessionItem> items, CancellationToken ct = default)
        {
            var id = "act" + (++Created);
            Sessions[id] = (items.ToList(), false);
            return Task.FromResult<string?>(id);
        }

        public Task ApplySessionAsync(string sessionId, bool allowNegative, CancellationToken ct = default)
        {
            Sessions[sessionId] = (Sessions[sessionId].Items, true);
            OnApplied?.Invoke(sessionId);
            if (FailApplyAfterServerDidIt is { } e)
            {
                FailApplyAfterServerDidIt = null;
                return Task.FromException(e);
            }
            return Task.CompletedTask;
        }

        public Task<InventorySessionInfo?> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult<InventorySessionInfo?>(new InventorySessionInfo(sessionId, Sessions[sessionId].Applied ? "applied" : "draft", Sessions[sessionId].Applied));
    }

    public StockChangeOtherNumberAfterLossTests()
    {
        PendingStockActsStore.FileOverride = _file;
        PendingStockActsStore.CompanyIdProbe = () => null;
        var api = System.Reflection.DispatchProxy.Create<ICatalogApiService, PendingStockActsRestartTests.Stocks>();
        _stocks = (PendingStockActsRestartTests.Stocks)(object)api;
        PosApp.CatalogApi = api;
        ProductActions.InventoryApi = _inv;
        _inv.OnApplied = id => { foreach (var item in _inv.Sessions[id].Items) _stocks.Values[item.ProductId] = item.QuantityFact; };
        CatalogCacheService.Products.Clear();
        ServerOutageMonitor.ResetForTests();
        ProductActions.SimulateRestartForTests();
    }

    public void Dispose()
    {
        ProductActions.SimulateRestartForTests();
        ProductActions.InventoryApi = _inventory;
        PosApp.CatalogApi = _catalog!;
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
        ServerOutageMonitor.ResetForTests();
        PendingStockActsStore.FileOverride = null;
        PendingStockActsStore.CompanyIdProbe = () => CompanyInfoService.LastCompany?.Id;
        try { File.Delete(_file); } catch { /* не важно */ }
    }

    [Fact]
    public async Task OtherNumber_AfterLostAnswer_TellsPreviousWentThrough_ThenAppliesOnlyOnRepeat()
    {
        var id = "a4-" + _run;
        CatalogCacheService.Products.Add(new CatalogProductTileVm(id, "Товар " + id, "100.00 сом", false) { Unit = "шт", PurchasePrice = 10, Quantity = 10 });
        _stocks.Values[id] = 10;

        _inv.FailApplyAfterServerDidIt = new HttpRequestException("обрыв");
        (await ProductActions.ChangeStockAsync(id, -2, null, "Списание: бой", "Айгуль")).Ok.Should().BeFalse();
        _stocks.Values[id].Should().Be(8, "сервер провёл, ответ потерялся");

        var other = await ProductActions.ChangeStockAsync(id, -3, null, "Списание: бой", "Айгуль");
        other.Ok.Should().BeFalse("другое число — сначала сказать, что прошлое прошло, а не списывать вслепую");
        other.Message.Should().NotBeNullOrWhiteSpace();
        _inv.Created.Should().Be(1);
        _stocks.Values[id].Should().Be(8, "−3 не применено");

        var again = await ProductActions.ChangeStockAsync(id, -3, null, "Списание: бой", "Айгуль");
        again.Ok.Should().BeTrue(again.Message);
        _stocks.Values[id].Should().Be(5, "кассир повторил −3 осознанно");
    }
}

/// <summary>2026-12-23 (аудит №4, п. 4, Б-4): списание без связи пишется в смену ПЛЮСОМ — как онлайн (WriteOffAct, ProductActions).</summary>
[Collection("StockOpsQueue")]
public sealed class OfflineWriteOffShiftSignTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "a4-wo-" + Guid.NewGuid().ToString("N"));
    private readonly string? _shift = PosApp.ActiveShiftId;

    public OfflineWriteOffShiftSignTests()
    {
        Directory.CreateDirectory(_dir);
        StockOpsQueue.DataDirOverride = _dir;
        StockOpsQueue.CompanyIdOverride = "co-a4";
    }

    public void Dispose()
    {
        StockOpsQueue.DataDirOverride = null;
        StockOpsQueue.CompanyIdOverride = null;
        PosApp.ActiveShiftId = _shift;
        try { Directory.Delete(_dir, true); } catch { /* не важно */ }
    }

    [Fact]
    public void OfflineWriteOff_IsPositive_InTheShift()
    {
        var shift = Guid.NewGuid().ToString();
        PosApp.ActiveShiftId = shift;
        var tile = new CatalogProductTileVm("wo-" + Guid.NewGuid().ToString("N")[..8], "Товар списания", "100.00 сом", false) { Unit = "шт", PurchasePrice = 50, Quantity = 10 };
        OfflineWriteOff.TryQueue(tile, 3, "Списание: бой", null, "Айгуль").Ok.Should().BeTrue();
        ShiftEventsStore.TotalsForShift(shift).Should().ContainKey(ShiftEventsStore.KindWriteOff)
            .WhoseValue.Should().Be(150, "3 × 50 — плюсом, как онлайн-списание (раньше −150: «онлайн 500 + офлайн 300» показывало 200)");
    }
}

/// <summary>2026-12-23 (аудит №4, п. 10, У-1): продажа в минус кассиром — вопрос и PIN в ОДНОМ окне (окно PIN с пояснением), без отдельного вопроса перед ним.</summary>
public sealed class SaleIntoMinusOneWindowTests
{
    [Fact]
    public async Task Cashier_QuestionGoesIntoThePinWindow()
    {
        using var h = new BasketVmHarness();
        string? reason = null;
        h.Vm.AskOwnerPin = r => { reason = r; return Task.FromResult(true); };
        var m = typeof(NurMarketKassa.ViewModels.Main.BasketPanelViewModel).GetMethod("ConfirmSaleIntoMinusAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var approver = await (Task<string?>)m.Invoke(h.Vm, ["Не хватает товара: Сахар (есть 1, нужно 3)."])!;

        approver.Should().Be("PIN владельца или администратора"); // 2026-12-23 (аудит №6, Н-5)
        h.Prompts.Questions.Should().BeEmpty("отдельного окна-вопроса перед PIN больше нет");
        reason.Should().Contain("Сахар").And.Contain("владел");

        h.Vm.AskOwnerPin = _ => Task.FromResult(false);
        (await (Task<string?>)m.Invoke(h.Vm, [null])!).Should().BeNull("PIN не введён — отказ");
    }
}

/// <summary>2026-12-23 (аудит №4, функционал): список туш — по страницам, если сервер их отдаёт (next).</summary>
[Collection("MeatCounter")]
public sealed class CarcassListPagingTests : IDisposable
{
    public void Dispose()
    {
        MeatCarcassSource.LoadOverride = null;
        MeatCarcassSource.PageOverride = null;
        ServerCarcasses.ResetForTests();
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public async Task ReadsAllPages_UntilNextIsNull()
    {
        ServerCarcasses.ModuleOverrideForTests = true;
        var pages = new List<int>();
        MeatCarcassSource.PageOverride = (page, _) =>
        {
            pages.Add(page);
            return Task.FromResult(page switch
            {
                1 => Json("""{"count":3,"next":"https://app.nurcrm.kg/api/main/carcasses/?page=2","results":[{"id":"c1","number":"ТУША-1"},{"id":"c2","number":"ТУША-2"}]}"""),
                _ => Json("""{"count":3,"next":null,"results":[{"id":"c3","number":"ТУША-3"}]}"""),
            });
        };
        var list = await MeatCarcassSource.LoadAsync(CancellationToken.None);
        pages.Should().Equal(1, 2);
        list!.Select(c => c.Id).Should().Equal("c1", "c2", "c3");
    }
}

/// <summary>2026-12-23 (аудит №4, дизайн): шрифты главного экрана кассы — из ресурсов темы (DynamicResource NurFont…), а не числами.</summary>
public sealed class MainScreenFontTokensTests
{
    [Fact]
    public void BasketAndCatalog_HaveNoLiteralFontSizes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? controls = null;
        while (dir is not null && controls is null)
        {
            var c = Path.Combine(dir.FullName, "NurMarketKassa.Avalonia", "Views.axaml", "Controls");
            if (Directory.Exists(Path.Combine(dir.FullName, "NurMarketKassa.Infrastructure")) && Directory.Exists(c))
                controls = c;
            dir = dir.Parent;
        }
        if (controls is null)
            return; // исходников рядом нет (сборка в другом месте) — проверять нечего
        var literal = new Regex(@"FontSize=""\d|Property=""FontSize""\s+Value=""\d");
        foreach (var name in new[] { "BasketPanelView.axaml", "CatalogPanelView.axaml" })
            literal.Matches(File.ReadAllText(Path.Combine(controls, name))).Count.Should().Be(0, name + ": размер шрифта — ключом темы (NurFont…)");
    }
}

/// <summary>2026-12-23 (ответ бэкенда #0019a): автофлаг хвоста пачки снял бы запрет продажи просрочки/резерва — ставится, только когда этих запретов (block) нет.</summary>
[Collection("ServerFeatures")]
public sealed class PackTailFlagStockPolicyTests : IDisposable
{
    public PackTailFlagStockPolicyTests()
    {
        ServerCapabilities.SetFeaturesForTests();
        ServerStock.SetPoliciesForTests(null);
    }

    public void Dispose()
    {
        ServerCapabilities.SetFeaturesForTests();
        ServerStock.SetPoliciesForTests(null);
    }

    [Fact]
    public void TailFlag_OnlyWithoutExpiredOrReservedBlock()
    {
        NegativeStockPolicy.TailFlagAllowedByStockPolicies().Should().BeTrue("у компании нет политик просрочки/резерва");
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.ExpiredSalePolicy, ServerCapabilities.Reservations);
        NegativeStockPolicy.TailFlagAllowedByStockPolicies().Should().BeFalse("политики ещё не прочитаны");
        ServerStock.SetPoliciesForTests(new StockPolicies("fifo", true, StockPolicies.Allow, StockPolicies.Warn));
        NegativeStockPolicy.TailFlagAllowedByStockPolicies().Should().BeTrue();
        ServerStock.SetPoliciesForTests(new StockPolicies("fifo", true, StockPolicies.Block, StockPolicies.Warn));
        NegativeStockPolicy.TailFlagAllowedByStockPolicies().Should().BeFalse("просрочка запрещена — флаг снял бы запрет");
        ServerStock.SetPoliciesForTests(new StockPolicies("fifo", true, StockPolicies.Allow, StockPolicies.Block));
        NegativeStockPolicy.TailFlagAllowedByStockPolicies().Should().BeFalse("резерв запрещён — флаг снял бы запрет");
    }
}

/// <summary>2026-12-23 (ответ бэкенда #0019a): токен PIN для X-Confirm-Token повтора продажи в минус — только для того же вошедшего пользователя, забывается по Clear.</summary>
[Collection("ServerFeatures")]
public sealed class OwnerPinConfirmTokenTests
{
    [Fact]
    public void Token_BoundToSignedInUser_AndForgotten()
    {
        var oldUser = PosApp.CurrentUserId;
        try
        {
            PosApp.CurrentUserId = "cashier-1";
            OwnerPinConfirm.Set("tok");
            OwnerPinConfirm.Current.Should().Be("tok");
            OwnerPinConfirm.Clear();
            OwnerPinConfirm.Current.Should().BeNull("после повтора чека токен забыт");

            OwnerPinConfirm.Set("tok2");
            PosApp.CurrentUserId = "cashier-2";
            OwnerPinConfirm.Current.Should().BeNull("сменился кассир — токен не годится");
            PosApp.CurrentUserId = "cashier-1";
            OwnerPinConfirm.Current.Should().BeNull("и не возвращается");
        }
        finally
        {
            OwnerPinConfirm.Clear();
            PosApp.CurrentUserId = oldUser;
        }
    }
}
