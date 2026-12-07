using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-06 (ТЗ «Склад лучше UMAG», волна 4; решение владельца — отменяют владелец и администратор): отмена проведённого акта списания/ревизии обратным актом.
/// Новый акт с фактом «свежий остаток − разница исходного», примечание «Отмена акта &lt;id&gt;»; повторная отмена и отмена отмены запрещены; уход в минус — отказ без изменений;
/// большой акт — частями, повтор дописывает недостающие; отчёты не считают пару. Сервер остатков и актов — подставной в памяти.</summary>
[Collection("BackgroundReceivingQueue")] // меняет PosApp.CatalogApi, ProductActions.InventoryApi и каталог в памяти
public sealed class StockActReversalTests : IDisposable
{
    private readonly List<CatalogProductTileVm> _saved = CatalogCacheService.Products.ToList();
    private readonly ICatalogApiService? _catalog = PosApp.CatalogApi;
    private readonly IInventoryApiService? _inventory = ProductActions.InventoryApi;
    private readonly FakeInventory _inv;
    private readonly string _run = Guid.NewGuid().ToString("N")[..8];
    private readonly Stocks _stocks;

    public class Stocks : DispatchProxy
    {
        public Dictionary<string, double> Values = new(StringComparer.OrdinalIgnoreCase);
        public bool Down;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name != nameof(ICatalogApiService.ProductsDetailAsync))
                throw new NotSupportedException(targetMethod.Name);
            if (Down)
                return Task.FromException<JsonElement?>(new HttpRequestException("нет сети"));
            var json = JsonSerializer.Serialize(new { quantity = Values[(string)args![0]!] });
            return Task.FromResult<JsonElement?>(JsonDocument.Parse(json).RootElement.Clone());
        }
    }

    private sealed class FakeInventory : IInventoryApiService
    {
        private readonly Stocks _stocks;
        public readonly List<InventoryAct> Seed = new();
        public readonly Dictionary<string, (string Note, IReadOnlyList<InventorySessionItem> Items, bool Applied)> Sessions = new();
        public int Created;
        public int Applied;
        public int FailOnApplyNumber; // 1-я, 2-я… попытка проведения (0 — не падать)
        public Exception? FailApply;
        public bool ReachedServerBeforeFailure;
        private int _applyCalls;

        public FakeInventory(Stocks stocks) => _stocks = stocks;

        public Task<string?> CreateSessionAsync(string note, IReadOnlyList<InventorySessionItem> items, CancellationToken ct = default)
        {
            var id = "rev" + (++Created);
            Sessions[id] = (note, items.ToList(), false);
            return Task.FromResult<string?>(id);
        }

        public Task ApplySessionAsync(string sessionId, bool allowNegative, CancellationToken ct = default)
        {
            allowNegative.Should().BeFalse();
            _applyCalls++;
            if (FailApply is { } e && (FailOnApplyNumber == 0 || FailOnApplyNumber == _applyCalls))
            {
                FailApply = null;
                if (ReachedServerBeforeFailure)
                    Mark(sessionId);
                return Task.FromException(e);
            }
            Mark(sessionId);
            return Task.CompletedTask;
        }

        private void Mark(string id)
        {
            Sessions[id] = (Sessions[id].Note, Sessions[id].Items, true);
            Applied++;
            foreach (var item in Sessions[id].Items) // сервер приводит остаток к факту
                _stocks.Values[item.ProductId] = item.QuantityFact;
        }

        public Task<InventorySessionInfo?> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult<InventorySessionInfo?>(new InventorySessionInfo(sessionId, Sessions[sessionId].Applied ? "applied" : "draft", Sessions[sessionId].Applied));

        // 2026-12-07: отмена самим сервером; null — сервер не умеет (остальные проверки идут старым путём).
        public Func<string, InventoryVoidResult?>? Void;
        public readonly List<(string Id, string Reason)> Voids = new();

        public Task<InventoryVoidResult?> VoidSessionAsync(string sessionId, string reason, CancellationToken ct = default)
        {
            Voids.Add((sessionId, reason));
            return Task.FromResult(Void?.Invoke(sessionId));
        }

        public Task<IReadOnlyList<InventoryAct>?> ListActsAsync(CancellationToken ct = default)
        {
            var list = Seed.Concat(Sessions.Select(s => new InventoryAct(s.Key, s.Value.Note, s.Value.Applied ? "applied" : "draft", s.Value.Applied, DateTime.UtcNow, "u1", "Админ", Array.Empty<InventoryActLine>())))
                .OrderByDescending(a => a.CreatedUtc).ToList();
            return Task.FromResult<IReadOnlyList<InventoryAct>?>(list);
        }
    }

    public StockActReversalTests()
    {
        var api = DispatchProxy.Create<ICatalogApiService, Stocks>();
        _stocks = (Stocks)(object)api;
        _inv = new FakeInventory(_stocks);
        PosApp.CatalogApi = api;
        ProductActions.InventoryApi = _inv;
        CatalogCacheService.Products.Clear();
        ServerOutageMonitor.ResetForTests();
        StockActReversal.Reset();
        StockActReversal.AllowedOverride = () => true;
    }

    public void Dispose()
    {
        StockActReversal.Reset();
        StockActReversal.AllowedOverride = null;
        ProductActions.InventoryApi = _inventory;
        PosApp.CatalogApi = _catalog!;
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
        ServerOutageMonitor.ResetForTests();
    }

    private string Product(string name, double stockNow)
    {
        var id = name + "-" + _run;
        CatalogCacheService.Products.Add(new CatalogProductTileVm(id, "Товар " + id, "100.00 сом", false) { Unit = "шт", PurchasePrice = 20, Quantity = stockNow });
        _stocks.Values[id] = stockNow;
        return id;
    }

    private static InventoryAct Act(string id, string note, bool applied, params (string Product, double Delta)[] lines) =>
        new(id, note, applied ? "applied" : "draft", applied, new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), "u1", "Айгуль",
            lines.Select(l => new InventoryActLine(l.Product, "Товар " + l.Product, 100, 100 + l.Delta, l.Delta)).ToList());

    // ── разбор примечания и состояния ──

    [Theory]
    [InlineData("Отмена акта abc-1: ошибся", "abc-1", 1, 1)]
    [InlineData("отмена акта abc-1 2/3: ошибся", "abc-1", 2, 3)]
    [InlineData("  Отмена акта 4f2e9c10-aaaa-bbbb-cccc-1234567890ab:причина", "4f2e9c10-aaaa-bbbb-cccc-1234567890ab", 1, 1)]
    public void The_note_of_a_reverse_document_is_recognised(string note, string id, int part, int parts) =>
        StockActReversal.ParseReversal(note).Should().Be(new StockActReversal.Mark(id, part, parts));

    [Theory]
    [InlineData("Списание: Подарок (3)")]
    [InlineData("Ревизия 05.12 (1/2)")]
    [InlineData("Отмена акта без двоеточия")]
    [InlineData("")]
    public void Other_notes_are_not_reversals(string note) => StockActReversal.ParseReversal(note).Should().BeNull();

    [Fact]
    public void The_note_round_trips_and_a_long_reason_is_cut()
    {
        var note = StockActReversal.ReverseNote("A1", 2, 3, new string('я', 300));
        var mark = StockActReversal.ParseReversal(note)!;
        mark.Should().Be(new StockActReversal.Mark("A1", 2, 3));
        note.Length.Should().BeLessThan(130);
        StockActReversal.ReverseNote("A1", 1, 1, "ошибка").Should().Be("Отмена акта A1: ошибка");
    }

    [Fact]
    public void State_of_an_act_follows_the_applied_reverse_documents()
    {
        var src = Act("S1", "Списание: Подарок (3)", true, ("p", -3));
        var draft = Act("S2", "Списание: Подарок (3)", false, ("p", -3));
        var part1 = Act("R1", "Отмена акта S3 1/2: x", true);
        var part2 = Act("R2", "Отмена акта S3 2/2: x", true);
        var s3 = Act("S3", "Ревизия (1/1)", true, ("p", 5));

        var none = new StockActReversal.CancelIndex(new[] { src, draft, s3 });
        none.StateOf(src).Should().Be(StockActReversal.ActState.Active);
        none.StateOf(draft).Should().Be(StockActReversal.ActState.NotApplied);

        var part = new StockActReversal.CancelIndex(new[] { src, s3, part1 });
        part.StateOf(s3).Should().Be(StockActReversal.ActState.PartlyCancelled);
        part.DoneParts("S3").Should().BeEquivalentTo(new[] { 1 });
        part.StateOf(part1).Should().Be(StockActReversal.ActState.Reversal);

        var full = new StockActReversal.CancelIndex(new[] { src, s3, part1, part2 });
        full.StateOf(s3).Should().Be(StockActReversal.ActState.Cancelled);
        full.CancelInfo("S3").Should().NotBeNull();

        var undrafted = new StockActReversal.CancelIndex(new[] { s3, Act("R3", "Отмена акта S3: x", false) });
        undrafted.StateOf(s3).Should().Be(StockActReversal.ActState.Active, "обратный акт не проведён — отмены ещё нет");
    }

    // ── расчёт ──

    [Fact]
    public void Plan_uses_fresh_stock_so_sales_after_the_act_are_kept_and_negative_is_a_problem()
    {
        var act = Act("S1", "Ревизия (1/1)", true, ("a", +10), ("b", +10), ("c", -4), ("z", 0));
        var plan = StockActReversal.BuildPlan(new[] { act }, new StockActReversal.CancelIndex(new[] { act }),
            new Dictionary<string, double> { ["a"] = 25, ["b"] = 7, ["c"] = 1, ["z"] = 3 });

        plan.Sources.Single().Pending.Single().Lines.Select(l => (l.ProductId, l.Target)).Should().BeEquivalentTo(new[] { ("a", 15.0), ("c", 5.0) });
        plan.Problems.Should().ContainSingle().Which.Should().Contain("Товар b");
    }

    [Fact]
    public void A_big_act_is_cut_into_parts_and_done_parts_are_skipped()
    {
        var lines = Enumerable.Range(0, 1100).Select(i => ("p" + i, 1.0)).ToArray();
        var act = Act("S1", "Ревизия (1/1)", true, lines);
        var stocks = lines.ToDictionary(l => l.Item1, _ => 5.0);
        var done = Act("R1", "Отмена акта S1 2/3: x", true);

        var plan = StockActReversal.BuildPlan(new[] { act }, new StockActReversal.CancelIndex(new[] { act, done }), stocks, new HashSet<(string, int)> { ("S1", 3) });

        var source = plan.Sources.Single();
        source.Parts.Should().Be(3);
        source.Pending.Select(p => (p.Number, p.Lines.Count)).Should().Equal((1, 500));
        StockActReversal.PartCount(act).Should().Be(3);
    }

    [Fact]
    public void Reports_do_not_count_a_cancelled_act_or_its_reverse_document()
    {
        var gift = Act("S1", "Списание: Подарок (3)", true, ("a", -3));
        var other = Act("S2", "Списание: Бой (1)", true, ("b", -1));
        var reverse = Act("R1", "Отмена акта S1: ошибся", true, ("a", +3));

        var visible = WriteOffAct.ServerLines(new[] { gift, other, reverse }).ToList();
        visible.Should().ContainSingle().Which.ActId.Should().Be("S2");

        var all = WriteOffAct.ServerLines(new[] { gift, other, reverse }, includeCancelled: true).ToList();
        all.Should().HaveCount(2);
        all.Single(l => l.ActId == "S1").Cancelled.Should().BeTrue();
        all.Single(l => l.ActId == "S1").CancelledBy.Should().Be("Айгуль");

        var rows = all.Select(l => new WriteOffReportRow(l.ProductId, l.Name, l.Quantity, 20, l.Reason, l.Cashier, l.CreatedUtc, l.ActId, l.Cancelled)).ToList();
        WriteOffReport.TotalQuantity(rows).Should().Be(1);
        WriteOffReport.TotalCost(rows).Should().Be(20);
    }

    // ── проведение ──

    [Fact]
    public async Task Cancelling_a_write_off_restores_the_stock_marks_it_cancelled_and_cannot_be_repeated()
    {
        var a = Product("a", 6); // было 10, акт списал 3 (стало 7), потом продали 1
        _inv.Seed.Add(Act("S1", "Списание: Подарок (3)", true, (a, -3)));

        var result = await StockActReversal.CancelAsync(new[] { "S1" }, "ошибся\nв количестве", "Админ");

        result.Ok.Should().BeTrue(result.Message);
        result.Lines.Should().Be(1);
        _inv.Created.Should().Be(1);
        _inv.Applied.Should().Be(1);
        var doc = _inv.Sessions.Values.Single();
        doc.Note.Should().Be("Отмена акта S1: ошибся в количестве");
        doc.Items.Select(i => (i.ProductId, i.QuantityFact)).Should().Equal((a, 9.0));
        _stocks.Values[a].Should().Be(9);

        var acts = (await _inv.ListActsAsync())!;
        new StockActReversal.CancelIndex(acts).StateOf(acts.Single(x => x.Id == "S1")).Should().Be(StockActReversal.ActState.Cancelled);

        var again = await StockActReversal.CancelAsync(new[] { "S1" }, "ещё раз", "Админ");
        again.Ok.Should().BeFalse();
        again.Message.Should().Be(StockActReversal.AlreadyText());
        _inv.Created.Should().Be(1);

        var undo = await StockActReversal.CancelAsync(new[] { "rev1" }, "отменить отмену", "Админ");
        undo.Ok.Should().BeFalse();
        undo.Message.Should().Contain("отмену");
        _inv.Created.Should().Be(1);
    }

    [Fact]
    public async Task The_server_void_is_used_and_no_reverse_document_is_created()
    {
        var a = Product("a", 7);
        _inv.Seed.Add(Act("S1", "Списание: Подарок (3)", true, (a, -3)));
        _inv.Void = _ => new InventoryVoidResult(false, new[] { a });

        var result = await StockActReversal.CancelAsync(new[] { "S1" }, "ошибся", "Админ");

        result.Ok.Should().BeTrue(result.Message);
        _inv.Voids.Should().Equal(("S1", "ошибся"));
        _inv.Created.Should().Be(0, "остаток возвращает сервер");
    }

    [Fact]
    public async Task An_expired_void_window_is_explained_and_nothing_is_changed()
    {
        var a = Product("a", 7);
        _inv.Seed.Add(Act("S1", "Списание: Подарок (3)", true, (a, -3)));
        _inv.Void = _ => throw new ApiException("поздно", 400, JsonDocument.Parse("{\"code\":\"void_window_expired\"}").RootElement.Clone());

        var result = await StockActReversal.CancelAsync(new[] { "S1" }, "ошибся", "Админ");

        result.Ok.Should().BeFalse();
        result.Message.Should().Contain(StockActReversal.WindowExpiredText());
        _inv.Created.Should().Be(0, "обратным актом 7 суток не обходим");
        _stocks.Values[a].Should().Be(7);
    }

    [Fact]
    public void An_act_voided_by_the_server_is_shown_as_cancelled()
    {
        var voided = Act("S1", "Списание: Подарок (3)", true, ("a", -3)) with { VoidedUtc = DateTime.UtcNow, VoidedByName = "Админ" };

        new StockActReversal.CancelIndex(new[] { voided }).StateOf(voided).Should().Be(StockActReversal.ActState.Cancelled);
    }

    [Fact]
    public async Task A_cashier_or_an_empty_reason_changes_nothing()
    {
        var a = Product("a", 7);
        _inv.Seed.Add(Act("S1", "Списание: Подарок (3)", true, (a, -3)));

        StockActReversal.AllowedOverride = () => false;
        var denied = await StockActReversal.CancelAsync(new[] { "S1" }, "причина", "Кассир");
        denied.Ok.Should().BeFalse();
        denied.Message.Should().Be(StockActReversal.Denied());

        StockActReversal.AllowedOverride = () => true;
        (await StockActReversal.CancelAsync(new[] { "S1" }, "  \n ", "Админ")).Ok.Should().BeFalse();
        (await StockActReversal.CancelAsync(new[] { "нет-такого" }, "причина", "Админ")).Message.Should().Be(StockActReversal.NotFoundText());
        _inv.Created.Should().Be(0);
        _stocks.Values[a].Should().Be(7);
    }

    [Fact]
    public async Task A_product_that_would_go_negative_stops_the_whole_cancellation()
    {
        var a = Product("a", 50);
        var b = Product("b", 4); // ревизия добавила 10, 7 уже продали
        _inv.Seed.Add(Act("S1", "Ревизия (1/1)", true, (a, +10), (b, +10)));

        var result = await StockActReversal.CancelAsync(new[] { "S1" }, "ошибка пересчёта", "Админ");

        result.Ok.Should().BeFalse();
        result.Message.Should().Contain("Товар " + b);
        _inv.Created.Should().Be(0);
        _stocks.Values[a].Should().Be(50);
    }

    [Fact]
    public async Task Lost_answer_after_it_went_through_does_not_restore_twice()
    {
        var a = Product("a", 7);
        _inv.Seed.Add(Act("S1", "Списание: Подарок (3)", true, (a, -3)));
        _inv.FailApply = new HttpRequestException("обрыв");
        _inv.ReachedServerBeforeFailure = true;

        var first = await StockActReversal.CancelAsync(new[] { "S1" }, "ошибся", "Админ");
        first.Ok.Should().BeFalse();
        first.Unknown.Should().BeTrue();
        _stocks.Values[a].Should().Be(10); // сервер провёл

        var again = await StockActReversal.CancelAsync(new[] { "S1" }, "ошибся", "Админ");

        again.Ok.Should().BeFalse("акт уже отменён");
        _inv.Created.Should().Be(1);
        _inv.Applied.Should().Be(1);
        _stocks.Values[a].Should().Be(10);
    }

    [Fact]
    public async Task Lost_request_that_never_reached_the_server_is_posted_again_once()
    {
        var a = Product("a", 7);
        _inv.Seed.Add(Act("S1", "Списание: Подарок (3)", true, (a, -3)));
        _inv.FailApply = new HttpRequestException("обрыв");

        (await StockActReversal.CancelAsync(new[] { "S1" }, "ошибся", "Админ")).Unknown.Should().BeTrue();
        var again = await StockActReversal.CancelAsync(new[] { "S1" }, "ошибся", "Админ");

        again.Ok.Should().BeTrue(again.Message);
        _inv.Applied.Should().Be(1);
        _stocks.Values[a].Should().Be(10);
    }

    [Fact]
    public async Task A_big_act_is_cancelled_in_parts_and_a_retry_finishes_the_rest()
    {
        var ids = Enumerable.Range(0, 1100).Select(i => Product("p" + i, 5)).ToList();
        _inv.Seed.Add(Act("S1", "Ревизия (1/1)", true, ids.Select(id => (id, 1.0)).ToArray()));
        _inv.FailApply = new InvalidOperationException("сервер отказал");
        _inv.FailOnApplyNumber = 2;

        var first = await StockActReversal.CancelAsync(new[] { "S1" }, "ошибка", "Админ");

        first.Ok.Should().BeFalse();
        first.Partial.Should().BeTrue();
        first.Message.Should().Contain("1 из 3");
        _inv.Applied.Should().Be(1);
        _inv.Sessions.Values.First().Note.Should().Be("Отмена акта S1 1/3: ошибка");

        var second = await StockActReversal.CancelAsync(new[] { "S1" }, "ошибка", "Админ");

        second.Ok.Should().BeTrue(second.Message);
        _inv.Applied.Should().Be(3, "часть 1 не повторяется");
        _inv.Sessions.Values.Count(s => s.Applied).Should().Be(3);
        ids.Should().OnlyContain(id => Math.Abs(_stocks.Values[id] - 4) < 0.0001);
        var acts = (await _inv.ListActsAsync())!;
        new StockActReversal.CancelIndex(acts).StateOf(acts.Single(x => x.Id == "S1")).Should().Be(StockActReversal.ActState.Cancelled);
    }
}
