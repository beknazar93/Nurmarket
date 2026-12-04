using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-04 (1.18.2, задача 2): акт списания из нескольких товаров — один серверный документ, свежий остаток, журнал по строкам,
/// повтор после обрыва не списывает второй раз. Сервер остатков и документов — подставной в памяти.</summary>
[Collection("BackgroundReceivingQueue")] // меняет PosApp.CatalogApi, ProductActions.InventoryApi и каталог в памяти
public sealed class WriteOffActTests : IDisposable
{
    [Theory] // 2026-12-04: итоги «Истории списаний» — по причине, без комментария
    [InlineData("Подарок — Живая проверка 04.12 (акт)", "Подарок")]
    [InlineData("Другое — откат прихода — 1 шт", "Другое")]
    [InlineData("Списание для себя", "Списание для себя")]
    [InlineData("", "")]
    public void ReasonOnly_DropsTheComment(string reason, string expected) => WriteOffAct.ReasonOnly(reason).Should().Be(expected);

    private readonly List<CatalogProductTileVm> _saved = CatalogCacheService.Products.ToList();
    private readonly ICatalogApiService? _catalog = PosApp.CatalogApi;
    private readonly IInventoryApiService? _inventory = ProductActions.InventoryApi;
    private readonly FakeInventory _inv = new();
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
        public readonly Dictionary<string, (string Note, IReadOnlyList<InventorySessionItem> Items, bool Applied)> Sessions = new();
        public int Created;
        public int Applied;
        public Exception? FailApply;
        public bool ReachedServerBeforeFailure;

        public Task<string?> CreateSessionAsync(string note, IReadOnlyList<InventorySessionItem> items, CancellationToken ct = default)
        {
            var id = "act" + (++Created);
            Sessions[id] = (note, items.ToList(), false);
            return Task.FromResult<string?>(id);
        }

        public Task ApplySessionAsync(string sessionId, bool allowNegative, CancellationToken ct = default)
        {
            allowNegative.Should().BeFalse();
            if (FailApply is { } e)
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
        }

        public Task<InventorySessionInfo?> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult<InventorySessionInfo?>(new InventorySessionInfo(sessionId, Sessions[sessionId].Applied ? "applied" : "draft", Sessions[sessionId].Applied));
    }

    public WriteOffActTests()
    {
        var api = DispatchProxy.Create<ICatalogApiService, Stocks>();
        _stocks = (Stocks)(object)api;
        PosApp.CatalogApi = api;
        ProductActions.InventoryApi = _inv;
        CatalogCacheService.Products.Clear();
        ServerOutageMonitor.ResetForTests();
        WriteOffAct.Reset();
    }

    public void Dispose()
    {
        WriteOffAct.Reset();
        ProductActions.InventoryApi = _inventory;
        PosApp.CatalogApi = _catalog!;
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
        ServerOutageMonitor.ResetForTests();
    }

    private string Product(string name, double stock, double purchase)
    {
        var id = name + "-" + _run;
        CatalogCacheService.Products.Add(new CatalogProductTileVm(id, "Товар " + id, "100.00 сом", false) { Unit = "шт", PurchasePrice = purchase, Quantity = stock });
        _stocks.Values[id] = stock;
        return id;
    }

    private List<(string Name, double Quantity, string Reason, double? Cost)> History() =>
        WriteOffHistoryStore.LoadReport(2000).Where(r => r.ProductId.EndsWith(_run)).Select(r => (r.ProductName, r.Quantity, r.Reason, r.UnitCost)).ToList();

    private static Task<WriteOffAct.Result> Post(string? comment, params (string Id, double Qty)[] lines) =>
        WriteOffAct.PostAsync(lines.Select(l => new WriteOffAct.Item(l.Id, l.Qty)).ToList(), "Подарок", "Подарок", comment, "Айгуль");

    [Fact]
    public async Task Several_products_go_as_one_document_with_fresh_stock_and_a_log_line_each()
    {
        var a = Product("a", 10, 20);
        var b = Product("b", 5.5, 40);
        _stocks.Values[a] = 8; // в кэше 10, на сервере уже 8 — считаем от серверного

        var result = await Post("клиентам\nна праздник", (a, 2), (b, 1.5), (a, 1));

        result.Ok.Should().BeTrue(result.Message);
        result.Lines.Should().Be(2);
        result.Cost.Should().BeApproximately(3 * 20 + 1.5 * 40, 0.001);
        _inv.Created.Should().Be(1);
        _inv.Applied.Should().Be(1);
        var document = _inv.Sessions.Values.Single();
        document.Note.Should().Be("Списание: Подарок — клиентам на праздник (4,5)");
        document.Items.Select(i => (i.ProductId, i.QuantityFact)).Should().BeEquivalentTo(new[] { (a, 5.0), (b, 4.0) });
        History().Should().HaveCount(2).And.OnlyContain(h => h.Reason == "Подарок — клиентам на праздник");
        History().Single(h => h.Name.Contains("a-")).Quantity.Should().Be(3);
        // «История списаний» других компьютеров отрезает хвост с количеством тем же выражением (WarehouseViewModel.MergeServerWriteOffsAsync).
        Regex.Replace(document.Note[(document.Note.IndexOf(':') + 1)..].Trim(), @"\s*\([\d.,\s]+\)\s*$", "").Should().Be("Подарок — клиентам на праздник");
    }

    [Fact]
    public async Task More_than_in_stock_or_unavailable_server_changes_nothing()
    {
        var a = Product("a", 10, 20);
        var b = Product("b", 1, 40);

        var over = await Post(null, (a, 2), (b, 3));
        over.Ok.Should().BeFalse();
        over.Message.Should().Contain("Товар " + b).And.Contain("Ничего не списано");

        _stocks.Down = true;
        (await Post(null, (a, 1))).Ok.Should().BeFalse();

        (await Post(null, (a, 0))).Ok.Should().BeFalse();
        (await Post(null)).Ok.Should().BeFalse();
        _inv.Created.Should().Be(0);
        History().Should().BeEmpty();
    }

    [Fact]
    public async Task Lost_answer_after_the_document_went_through_does_not_write_off_twice()
    {
        var a = Product("a", 10, 20);
        var b = Product("b", 10, 40);
        _inv.FailApply = new HttpRequestException("обрыв");
        _inv.ReachedServerBeforeFailure = true;

        var first = await Post(null, (a, 2), (b, 3));
        first.Ok.Should().BeFalse();
        first.Unknown.Should().BeTrue();
        History().Should().BeEmpty("исход неизвестен");
        _stocks.Values[a] = 8;
        _stocks.Values[b] = 7;

        var again = await Post(null, (a, 2), (b, 3));

        again.Ok.Should().BeTrue(again.Message);
        _inv.Created.Should().Be(1);
        _inv.Applied.Should().Be(1);
        History().Should().HaveCount(2);
    }

    [Fact]
    public async Task Lost_request_is_finished_with_the_same_document()
    {
        var a = Product("a", 10, 20);
        _inv.FailApply = new HttpRequestException("обрыв");

        (await Post(null, (a, 2))).Unknown.Should().BeTrue();
        var again = await Post(null, (a, 2));

        again.Ok.Should().BeTrue(again.Message);
        _inv.Created.Should().Be(1);
        _inv.Applied.Should().Be(1);
        History().Should().ContainSingle();
    }

    [Fact]
    public async Task Changed_lines_after_a_posted_document_with_lost_answer_ask_to_check_first()
    {
        var a = Product("a", 10, 20);
        var b = Product("b", 10, 40);
        _inv.FailApply = new HttpRequestException("обрыв");
        _inv.ReachedServerBeforeFailure = true;
        (await Post(null, (a, 2))).Unknown.Should().BeTrue();
        _stocks.Values[a] = 8;

        var changed = await Post(null, (a, 2), (b, 1));
        changed.Ok.Should().BeFalse("прошлый акт проведён — сначала человек проверяет строки");
        _inv.Created.Should().Be(1);
        History().Should().ContainSingle("проведённый прошлый акт записан в журнал");

        (await Post(null, (b, 1))).Ok.Should().BeTrue();
        _inv.Created.Should().Be(2);
        History().Should().HaveCount(2);
    }

    [Fact]
    public async Task Server_refusal_is_reported_and_the_next_try_makes_a_new_document()
    {
        var a = Product("a", 10, 20);
        _inv.FailApply = new ApiException("нельзя", 400);

        var refused = await Post(null, (a, 2));
        refused.Ok.Should().BeFalse();
        refused.Unknown.Should().BeFalse();

        (await Post(null, (a, 2))).Ok.Should().BeTrue();
        _inv.Created.Should().Be(2);
        History().Should().ContainSingle();
    }

    [Fact]
    public async Task Without_connection_the_multi_product_document_is_not_accepted()
    {
        var a = Product("a", 10, 20);
        ServerOutageMonitor.ReportFailure("тест", "нет связи", hard: true);

        var result = await Post(null, (a, 1));

        result.Ok.Should().BeFalse();
        result.Message.Should().Contain("Нет связи");
        _inv.Created.Should().Be(0);
    }
}
