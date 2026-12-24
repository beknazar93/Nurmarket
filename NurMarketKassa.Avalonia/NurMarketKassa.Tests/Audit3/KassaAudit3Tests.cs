using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Basket;
using NurMarketKassa.Tests.Helpers;
using NurMarketKassa.Tests.Perf;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Audit3;

/// <summary>2026-12-23 (независимый аудит кассы №3): п. 1 — пополнение при продаже только по праву «Склад» или PIN владельца.</summary>
public sealed class ReplenishOnSaleGateTests
{
    [Fact]
    public async Task SeniorOrStockRight_ConfirmsWithoutPin()
    {
        var asked = 0;
        var who = await ReplenishOnSaleGate.AuthorizeAsync(true, "Айгуль", "Кола", () => { asked++; return Task.FromResult(false); });
        who.Should().Be("Айгуль");
        asked.Should().Be(0, "владельцу/админу и сотруднику с правом «Склад» PIN не нужен");
    }

    [Fact]
    public async Task CashierWithoutRight_OnlyByOwnerPin()
    {
        (await ReplenishOnSaleGate.AuthorizeAsync(false, "Бакыт", "Кола", () => Task.FromResult(true))).Should().Contain("PIN владельца").And.Contain("Бакыт");
        (await ReplenishOnSaleGate.AuthorizeAsync(false, "Бакыт", "Кола", () => Task.FromResult(false))).Should().BeNull("PIN не принят — пополнения нет");
        (await ReplenishOnSaleGate.AuthorizeAsync(false, "Бакыт", "Кола", null)).Should().BeNull("PIN спросить нельзя — кассиру без права пополнять нельзя");
        (await ReplenishOnSaleGate.AuthorizeAsync(false, "Бакыт", "Кола", () => throw new HttpRequestException("нет сети"))).Should().BeNull("сбой проверки = отказ");
    }
}

/// <summary>2026-12-23 (аудит №3, п. 3): старый непроведённый акт ревизии — сверка с сервером и вопрос «за это время продано X — пересчитать?».
/// Коллекция черновика ревизии: проведённая ревизия удаляет черновик (общий файл) — не параллельно с тестами черновика.</summary>
[Collection("RevisionDraftFile")]
public sealed class RevisionStaleActTests
{
    private sealed class FakeInventory : IInventoryApiService
    {
        public readonly Dictionary<string, (IReadOnlyList<InventorySessionItem> Items, bool Applied)> Sessions = new();
        public int Created;
        public Exception? FailApply;

        public Task<string?> CreateSessionAsync(string note, IReadOnlyList<InventorySessionItem> items, CancellationToken ct = default)
        {
            var id = "act" + (++Created);
            Sessions[id] = (items.ToList(), false);
            return Task.FromResult<string?>(id);
        }

        public Task ApplySessionAsync(string sessionId, bool allowNegative, CancellationToken ct = default)
        {
            if (FailApply is { } e)
            {
                FailApply = null;
                return Task.FromException(e);
            }
            Sessions[sessionId] = (Sessions[sessionId].Items, true);
            return Task.CompletedTask;
        }

        public Task<InventorySessionInfo?> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult<InventorySessionInfo?>(new InventorySessionInfo(sessionId, Sessions[sessionId].Applied ? "applied" : "draft", Sessions[sessionId].Applied));
    }

    private static CatalogProductTileVm Cola(double qty) => new("cola-rev", "Кола 1 л", "80.00 сом", false) { Unit = "шт", Quantity = qty };

    private static Func<CancellationToken, Task<IReadOnlyList<CatalogProductTileVm>>> Fresh(double qty) =>
        _ => Task.FromResult<IReadOnlyList<CatalogProductTileVm>>(new[] { Cola(qty) });

    /// <summary>Акт «Кола = 20» создан, «провести» оборвалось. С тех пор на сервере продали 5 (учёт 15).</summary>
    private static async Task<(RevisionSession S, FakeInventory Api)> CreatedButNotApplied()
    {
        var s = RevisionSession.Start(new[] { Cola(20) }, new RevisionOptions { PersistDraft = false });
        s.SetFact(s.FindById("cola-rev")!, 20).Should().BeTrue();
        var api = new FakeInventory { FailApply = new HttpRequestException("обрыв") };
        var first = await s.ApplyAsync(api);
        first.Status.Should().Be(RevisionApplyStatus.Failed);
        api.Created.Should().Be(1);
        api.Sessions["act1"].Applied.Should().BeFalse();
        return (s, api);
    }

    [Fact]
    public async Task SoldAfterCreation_AskRecount_YesPostsTheDifference()
    {
        var (s, api) = await CreatedButNotApplied();
        RevisionStaleActs? asked = null;
        var result = await s.ApplyAsync(api, staleRefresh: Fresh(15), confirmStale: info => { asked = info; return Task.FromResult(true); });

        result.Status.Should().Be(RevisionApplyStatus.Done, result.ErrorMessage);
        asked.Should().NotBeNull("остатки изменились после создания акта — вопрос обязателен");
        asked!.Sold.Should().Be(5);
        asked.Changed.Should().Be(1);
        asked.CanRecount.Should().BeTrue();
        api.Sessions["act1"].Applied.Should().BeFalse("старый акт с устаревшим «20» не проводится");
        api.Sessions["act2"].Applied.Should().BeTrue();
        api.Sessions["act2"].Items.Single().QuantityFact.Should().Be(15, "факт 20 минус проданные после создания акта 5");
    }

    [Fact]
    public async Task SoldAfterCreation_Stop_NothingPosted()
    {
        var (s, api) = await CreatedButNotApplied();
        var result = await s.ApplyAsync(api, staleRefresh: Fresh(15), confirmStale: _ => Task.FromResult(false));
        result.Status.Should().Be(RevisionApplyStatus.Failed);
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
        api.Sessions.Values.Should().OnlyContain(v => !v.Applied, "ничего не проведено, молчаливого затирания нет");
        api.Created.Should().Be(1);
    }

    [Fact]
    public async Task NoQuestionWithoutConfirm_Stops_AndNoChange_PostsOldAct()
    {
        var (s, api) = await CreatedButNotApplied();
        (await s.ApplyAsync(api, staleRefresh: Fresh(15))).Status.Should().Be(RevisionApplyStatus.Failed, "спросить некому — старый акт не проводится молча");

        var asked = false;
        var same = await s.ApplyAsync(api, staleRefresh: Fresh(20), confirmStale: _ => { asked = true; return Task.FromResult(true); });
        same.Status.Should().Be(RevisionApplyStatus.Done, same.ErrorMessage);
        asked.Should().BeFalse("остаток не менялся — вопрос не нужен");
        api.Sessions["act1"].Applied.Should().BeTrue();
        api.Created.Should().Be(1);
    }

    [Fact]
    public void StaleRule_NotTodayOrOlderThanLimit()
    {
        var now = new DateTime(2026, 12, 23, 10, 0, 0);
        RevisionSession.IsStaleAct(now.AddMinutes(-30), now).Should().BeFalse();
        RevisionSession.IsStaleAct(now.AddHours(-5), now).Should().BeTrue();
        RevisionSession.IsStaleAct(new DateTime(2026, 12, 22, 23, 50, 0), new DateTime(2026, 12, 23, 0, 10, 0)).Should().BeTrue("создан вчера");
        RevisionSession.IsStaleAct(null, now).Should().BeTrue("черновик без даты");
    }
}

/// <summary>2026-12-23 (аудит №3, п. 4): ключ повтора возврата поставщику — на диске до выяснения исхода.</summary>
[Collection("SupplierReturnKeyStore")]
public sealed class SupplierReturnKeyStoreTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "srk-" + Guid.NewGuid().ToString("N") + ".json");

    public SupplierReturnKeyStoreTests() => SupplierReturnKeyStore.FileOverride = _file;

    public void Dispose()
    {
        SupplierReturnKeyStore.FileOverride = null;
        SupplierReturnKeyStore.UtcNow = () => DateTime.UtcNow;
        try { File.Delete(_file); } catch { /* не важно */ }
    }

    [Fact]
    public void UnknownOutcome_KeySurvivesRestart_SuccessForgets()
    {
        var key = SupplierReturnKeyStore.Get("sup1|p1:2:50|defect|debt_offset|");
        File.Exists(_file).Should().BeTrue("ключ на диске ДО отправки");
        SupplierReturnKeyStore.OnError("sup1|p1:2:50|defect|debt_offset|", new HttpRequestException("таймаут")).Should().BeTrue();
        // «Перезапуск кассы»: в памяти ничего нет, читаем файл заново.
        SupplierReturnKeyStore.Get("sup1|p1:2:50|defect|debt_offset|").Should().Be(key, "тот же возврат после перезапуска — тот же ключ, сервер не проведёт второй раз");
        SupplierReturnKeyStore.Get("sup1|p1:3:50|defect|debt_offset|").Should().NotBe(key, "другой состав — новый ключ");
        SupplierReturnKeyStore.OnSuccess("sup1|p1:2:50|defect|debt_offset|");
        SupplierReturnKeyStore.Get("sup1|p1:2:50|defect|debt_offset|").Should().NotBe(key, "после успеха следующий возврат — новый");
    }

    [Fact]
    public void BusinessRefusal_ForgetsKey_AndOldKeysExpire()
    {
        var key = SupplierReturnKeyStore.Get("sig-a");
        SupplierReturnKeyStore.OnError("sig-a", new ApiException("Нельзя", 400)).Should().BeFalse();
        SupplierReturnKeyStore.Get("sig-a").Should().NotBe(key);

        var kept = SupplierReturnKeyStore.Get("sig-b");
        SupplierReturnKeyStore.UtcNow = () => DateTime.UtcNow.AddDays(8);
        SupplierReturnKeyStore.Get("sig-b").Should().NotBe(kept, "ключ старше 7 суток сервер уже не помнит");
    }
}

/// <summary>2026-12-23 (аудит №3, п. 5): хвост пачки — allow_negative_stock только при достаточном СВЕЖЕМ серверном остатке всех товаров чека.</summary>
[Collection("UserPreferences")]
public sealed class PackTailServerVerifiedTests : IDisposable
{
    private readonly bool _sell = UserPreferences.Instance.SellWithoutStock;
    private readonly Func<string, CatalogProductTileVm?> _lookup = NegativeStockPolicy.TileLookup;
    private readonly Func<string, CancellationToken, Task<double?>> _fetch = NegativeStockPolicy.ServerStockFetch;
    private readonly Dictionary<string, CatalogProductTileVm> _tiles = new();
    private readonly Dictionary<string, double?> _server = new();

    public PackTailServerVerifiedTests()
    {
        UserPreferences.Instance.SellWithoutStock = false;
        NegativeStockPolicy.TileLookup = id => _tiles.TryGetValue(id, out var t) ? t : null;
        NegativeStockPolicy.ServerStockFetch = (id, _) => Task.FromResult(_server.TryGetValue(id, out var q) ? q : null);
    }

    public void Dispose()
    {
        UserPreferences.Instance.SellWithoutStock = _sell;
        NegativeStockPolicy.TileLookup = _lookup;
        NegativeStockPolicy.ServerStockFetch = _fetch;
    }

    private string Cigarettes(double packs)
    {
        var id = Guid.NewGuid().ToString();
        _tiles[id] = new CatalogProductTileVm(id, "Сигареты", "120.00 сом", false)
        {
            Unit = "шт", Quantity = packs, PieceOption = new ProductPackageOption { Id = "pk6", QuantityInPackage = 6, PieceUnitPrice = 20 },
        };
        _server[id] = packs;
        return id;
    }

    private string Cola(double local, double? server)
    {
        var id = Guid.NewGuid().ToString();
        _tiles[id] = new CatalogProductTileVm(id, "Кола", "80.00 сом", false) { Unit = "шт", Quantity = local };
        _server[id] = server;
        return id;
    }

    private static JsonObject Body(params (string Product, string Qty, string? Pack)[] lines)
    {
        var items = new JsonArray();
        foreach (var (p, q, pack) in lines)
        {
            var o = new JsonObject { ["product"] = p, ["qty"] = q, ["price"] = "20.00" };
            if (pack is not null)
                o[QuickCheckoutBody.SalePackageField] = pack;
            items.Add(o);
        }
        return new JsonObject { ["items"] = items };
    }

    [Fact]
    public async Task LastCigarettePlusCola_ServerColaShort_NoFlag()
    {
        var cig = Cigarettes(0.165);
        var cola = Cola(local: 3, server: 1);
        var body = Body((cig, "1", "pk6"), (cola, "3", null));
        NegativeStockPolicy.PackTailShortage(body).Should().BeTrue("по местному остатку колы хватает — раньше флаг ставился на весь чек");
        (await NegativeStockPolicy.PackTailShortageVerifiedAsync(body)).Should().BeFalse("на сервере колы 1 — кола ушла бы в −2 без PIN");

        _server[cola] = 3;
        // 2026-12-23 (аудит №7, Д-3): флаг на весь чек — при другом товаре с остатком в чеке (окно гонки с соседней кассой) автофлаг не ставится, дальше PIN.
        (await NegativeStockPolicy.PackTailShortageVerifiedAsync(body)).Should().BeFalse("в чеке есть кола — флаг на весь чек не ставим даже при свежем остатке");
        (await NegativeStockPolicy.PackTailShortageVerifiedAsync(Body((cig, "1", "pk6")))).Should().BeTrue("в чеке только хвост пачки — флаг только на хвост округления");
    }

    [Fact]
    public async Task ServerStockUnknown_NoFlag()
    {
        var cig = Cigarettes(0.165);
        var cola = Cola(local: 3, server: null);
        (await NegativeStockPolicy.PackTailShortageVerifiedAsync(Body((cig, "1", "pk6"), (cola, "1", null)))).Should().BeFalse("остаток не прочитался — флаг не ставим");
        NegativeStockPolicy.ServerStockFetch = (_, _) => Task.FromException<double?>(new HttpRequestException("нет сети"));
        (await NegativeStockPolicy.PackTailShortageVerifiedAsync(Body((cig, "1", "pk6")))).Should().BeFalse();
    }

    [Fact]
    public async Task ReadsStocksInParallel_WithLimit()
    {
        var running = 0;
        var peak = 0;
        NegativeStockPolicy.ServerStockFetch = async (id, ct) =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref peak, now);
            await Task.Delay(40, ct);
            Interlocked.Decrement(ref running);
            return _server[id];
        };
        // 2026-12-23 (аудит №7, Д-3): автофлаг — только когда в чеке одни хвосты пачек; параллельное чтение проверяем на 11 таких товарах.
        var lines = new List<(string, string, string?)> { (Cigarettes(0.165), "1", "pk6") };
        for (var i = 0; i < 10; i++)
            lines.Add((Cigarettes(0.165), "1", "pk6"));
        var w = Stopwatch.StartNew();
        (await NegativeStockPolicy.PackTailShortageVerifiedAsync(Body(lines.ToArray()))).Should().BeTrue();
        w.Stop();
        peak.Should().BeGreaterThan(1, "остатки читаются параллельно").And.BeLessOrEqualTo(4, "не больше 4 запросов сразу");
        w.ElapsedMilliseconds.Should().BeLessThan(11 * 40, "параллельно быстрее, чем по одному");
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen) { }
    }
}

/// <summary>2026-12-23 (аудит №3, п. 6): после продажи отбор каталога считается в фоне — на потоке интерфейса только применение.</summary>
[Collection("Wave5Database")]
public sealed class CatalogRepublishOffUiThreadTests
{
    private sealed class FakeCache : ICatalogCacheService
    {
        public List<CatalogProductTileVm> Items { get; } = new();
        public Task<CatalogSyncResult> SyncCatalogFullAsync(CancellationToken cancellationToken = default) => Task.FromResult(new CatalogSyncResult { Success = true });
        public bool TryLoadFromDatabase() => true;
        public IReadOnlyList<CatalogProductTileVm> GetProducts() => Items;
    }

    private sealed class Online : IConnectivityService
    {
        public Task<bool> IsOnlineAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    /// <summary>Выполняет сразу и считает время, проведённое «на потоке интерфейса» (внутри Post/InvokeAsync).</summary>
    private sealed class TimingDispatcher : IDispatcher
    {
        public double UiMs;
        public void Post(Action action) => Time(action);
        public Task InvokeAsync(Func<Task> action) { Time(() => action().GetAwaiter().GetResult()); return Task.CompletedTask; }
        public Task InvokeAsync(Action action) { Time(action); return Task.CompletedTask; }

        private void Time(Action action)
        {
            var w = Stopwatch.StartNew();
            action();
            w.Stop();
            UiMs += w.Elapsed.TotalMilliseconds;
        }
    }

    [Fact]
    public async Task AfterSale_15kCatalog_UiThreadTime_IsSmall()
    {
        using var weakPc = new WeakPcScope();
        var all = new List<CatalogProductTileVm>(15_000);
        for (var i = 0; i < 15_000; i++)
        {
            var t = CatalogTestHelper.CreateTile("rp" + i, $"Макаронные изделия «Макфа» спагетти длинное название партия {i:D5}", "46" + i.ToString("D11"), 10 + i % 90);
            t.Category = "Категория " + i % 40;
            all.Add(t);
        }
        var cache = new FakeCache();
        cache.Items.AddRange(all);
        var dispatcher = new TimingDispatcher();
        var vm = new CatalogPanelViewModel(cache, dispatcher, new Online());
        typeof(CatalogPanelViewModel).GetMethod("PublishProducts", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, [all, false]);
        vm.Products.Should().NotBeEmpty();
        var compute = typeof(CatalogPanelViewModel).GetMethod("ComputeFiltered", BindingFlags.NonPublic | BindingFlags.Instance)!;
        compute.Invoke(vm, [all, ""]); // прогрев JIT
        var computeMs = SpeedProbe.MedianMs(3, () => compute.Invoke(vm, [all, ""]));

        await vm.RepublishFromLocalAsync(); // прогрев
        var ui = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            dispatcher.UiMs = 0;
            await vm.RepublishFromLocalAsync();
            ui.Add(dispatcher.UiMs);
        }
        ui.Sort();
        vm.Products.Should().NotBeEmpty();
        // Полный отбор (computeMs) теперь не на потоке интерфейса: там только раскладка готового списка по страницам.
        SpeedProbe.Check($"После продажи, 15 тыс.: время на потоке интерфейса (отбор в фоне занял {computeMs:0} мс)", ui[ui.Count / 2], 20);
    }
}

/// <summary>2026-12-23 (аудит №3, п. 9): «акт в пути» переживает перезапуск кассы; остаток — 3 знака.</summary>
[Collection("BackgroundReceivingQueue")]
public sealed class PendingStockActsRestartTests : IDisposable
{
    private readonly List<CatalogProductTileVm> _saved = CatalogCacheService.Products.ToList();
    private readonly ICatalogApiService? _catalog = PosApp.CatalogApi;
    private readonly IInventoryApiService? _inventory = ProductActions.InventoryApi;
    private readonly FakeInventory _inv = new();
    private readonly Stocks _stocks;
    private readonly string _file = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "psa-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly string _run = Guid.NewGuid().ToString("N")[..8];

    public class Stocks : DispatchProxy
    {
        public Dictionary<string, double> Values = new(StringComparer.OrdinalIgnoreCase);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name != nameof(ICatalogApiService.ProductsDetailAsync))
                throw new NotSupportedException(targetMethod.Name);
            var json = JsonSerializer.Serialize(new { quantity = Values[(string)args![0]!] });
            return Task.FromResult<JsonElement?>(JsonDocument.Parse(json).RootElement.Clone());
        }
    }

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
                return Task.FromException(e); // сервер провёл, ответ потерялся
            }
            return Task.CompletedTask;
        }

        public Task<InventorySessionInfo?> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult<InventorySessionInfo?>(new InventorySessionInfo(sessionId, Sessions[sessionId].Applied ? "applied" : "draft", Sessions[sessionId].Applied));
    }

    public PendingStockActsRestartTests()
    {
        PendingStockActsStore.FileOverride = _file;
        PendingStockActsStore.CompanyIdProbe = () => null;
        var api = DispatchProxy.Create<ICatalogApiService, Stocks>();
        _stocks = (Stocks)(object)api;
        PosApp.CatalogApi = api;
        ProductActions.InventoryApi = _inv;
        // сервер провёл акт — его остаток стал итогом акта
        _inv.OnApplied = id => { foreach (var item in _inv.Sessions[id].Items) _stocks.Values[item.ProductId] = item.QuantityFact; };
        CatalogCacheService.Products.Clear();
        ServerOutageMonitor.ResetForTests();
        WriteOffAct.Reset();
        ProductActions.SimulateRestartForTests();
    }

    public void Dispose()
    {
        WriteOffAct.Reset();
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

    private string Product(string name, double stock)
    {
        var id = name + "-" + _run;
        CatalogCacheService.Products.Add(new CatalogProductTileVm(id, "Товар " + id, "100.00 сом", false) { Unit = "шт", PurchasePrice = 10, Quantity = stock });
        _stocks.Values[id] = stock;
        return id;
    }

    [Fact]
    public async Task SingleWriteOff_NoAnswer_Restart_DoesNotWriteOffTwice()
    {
        var id = Product("one", 10);
        _inv.FailApplyAfterServerDidIt = new HttpRequestException("обрыв");
        var first = await ProductActions.ChangeStockAsync(id, -2, null, "Списание: бой", "Айгуль");
        first.Ok.Should().BeFalse();
        _stocks.Values[id].Should().Be(8, "сервер провёл, ответ потерялся");
        File.Exists(_file).Should().BeTrue("«акт в пути» на диске");

        ProductActions.SimulateRestartForTests(); // перезапуск кассы: память пуста
        var again = await ProductActions.ChangeStockAsync(id, -2, null, "Списание: бой", "Айгуль");
        again.Ok.Should().BeTrue(again.Message);
        _inv.Created.Should().Be(1, "второго акта нет — касса проверила прошлый на сервере");
        _stocks.Values[id].Should().Be(8, "не 6: второй раз не списано");
    }

    [Fact]
    public async Task MultiLineWriteOff_NoAnswer_Restart_DoesNotWriteOffTwice()
    {
        var a = Product("wa", 10);
        var b = Product("wb", 4);
        _inv.FailApplyAfterServerDidIt = new HttpRequestException("обрыв");
        var items = new List<WriteOffAct.Item> { new(a, 1), new(b, 1) };
        var first = await WriteOffAct.PostAsync(items, "Бой", "Бой", null, "Айгуль");
        first.Unknown.Should().BeTrue(first.Message);

        WriteOffAct.SimulateRestartForTests();
        var again = await WriteOffAct.PostAsync(items, "Бой", "Бой", null, "Айгуль");
        again.Ok.Should().BeTrue(again.Message);
        _inv.Created.Should().Be(1);
        _stocks.Values[a].Should().Be(9);
        _stocks.Values[b].Should().Be(3);
    }

    [Fact]
    public async Task ThreeDecimals_AreSent_NotRoundedToTwo()
    {
        InventoryApiService.RoundForServer(12.3456).Should().Be(12.346);
        InventoryApiService.RoundingNote(11.845).Should().BeNull("3 знака сервер хранит — округлять нечего");
        var id = Product("kg", 12.345);
        var r = await ProductActions.ChangeStockAsync(id, -0.5, null, "Списание: усушка", "Айгуль");
        r.Ok.Should().BeTrue(r.Message);
        _inv.Sessions.Values.Single().Items.Single().QuantityFact.Should().Be(11.845, "12,345 − 0,5 = 11,845, а не 11,85");
    }

    [Fact]
    public void TwoDecimalsRefusal_IsRecognized()
    {
        InventoryApiService.IsTwoDecimalsRefusal(new ApiException("Убедитесь, что вы ввели не более 2 цифр после запятой.", 400)).Should().BeTrue();
        InventoryApiService.IsTwoDecimalsRefusal(new ApiException("Ensure that there are no more than 2 decimal places.", 400)).Should().BeTrue();
        InventoryApiService.IsTwoDecimalsRefusal(new ApiException("Товар не найден", 400)).Should().BeFalse();
        InventoryApiService.IsTwoDecimalsRefusal(new HttpRequestException("нет сети")).Should().BeFalse();
    }
}
