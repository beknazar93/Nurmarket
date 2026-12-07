using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-06 (ТЗ «Склад лучше UMAG», волна 4; решение владельца — отменяют владелец и администратор, кассир нет): «Отменить акт» в «Истории списаний».
/// Кнопка видна только владельцу/администратору; окно подтверждения просит причину и ничего не налезает (все экраны, обычная и сенсорная тема, ru/ky/uz); отменённый акт — бледная строка
/// с пометкой «Отменён …», в итоги не входит; отмена по отмеченной строке создаёт обратный акт и перечитывает список. Сервер остатков и актов — подставной в памяти.</summary>
[Collection("UiScenarios")]
public sealed class StockActCancelUiTests : IDisposable
{
    private const string Tag = "Отм1206";
    private readonly ICatalogApiService? _catalog = PosApp.CatalogApi;
    private readonly IInventoryApiService? _inventory = ProductActions.InventoryApi;
    private readonly List<CatalogProductTileVm> _saved;
    private readonly Stocks _stocks;
    private readonly FakeInventory _inv;

    public class Stocks : DispatchProxy
    {
        public Dictionary<string, double> Values = new(StringComparer.OrdinalIgnoreCase);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name != nameof(ICatalogApiService.ProductsDetailAsync))
                throw new NotSupportedException(targetMethod.Name);
            var json = JsonSerializer.Serialize(new { quantity = Values.TryGetValue((string)args![0]!, out var v) ? v : 0 });
            return Task.FromResult<JsonElement?>(JsonDocument.Parse(json).RootElement.Clone());
        }
    }

    private sealed class FakeInventory : IInventoryApiService
    {
        private readonly Stocks _stocks;
        public readonly List<InventoryAct> Seed = new();
        public readonly Dictionary<string, (string Note, IReadOnlyList<InventorySessionItem> Items, bool Applied)> Sessions = new();

        public FakeInventory(Stocks stocks) => _stocks = stocks;

        public Task<string?> CreateSessionAsync(string note, IReadOnlyList<InventorySessionItem> items, CancellationToken ct = default)
        {
            var id = "uirev" + (Sessions.Count + 1);
            Sessions[id] = (note, items.ToList(), false);
            return Task.FromResult<string?>(id);
        }

        public Task ApplySessionAsync(string sessionId, bool allowNegative, CancellationToken ct = default)
        {
            Sessions[sessionId] = (Sessions[sessionId].Note, Sessions[sessionId].Items, true);
            foreach (var item in Sessions[sessionId].Items)
                _stocks.Values[item.ProductId] = item.QuantityFact;
            return Task.CompletedTask;
        }

        public Task<InventorySessionInfo?> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult<InventorySessionInfo?>(new InventorySessionInfo(sessionId, Sessions[sessionId].Applied ? "applied" : "draft", Sessions[sessionId].Applied));

        public Task<IReadOnlyList<InventoryAct>?> ListActsAsync(CancellationToken ct = default)
        {
            var list = Seed.Concat(Sessions.Select(s => new InventoryAct(s.Key, s.Value.Note, s.Value.Applied ? "applied" : "draft", s.Value.Applied, DateTime.UtcNow, "u1", "Админ", Array.Empty<InventoryActLine>())))
                .OrderByDescending(a => a.CreatedUtc).ToList();
            return Task.FromResult<IReadOnlyList<InventoryAct>?>(list);
        }
    }

    public StockActCancelUiTests()
    {
        TestHost.Ensure();
        _saved = CatalogCacheService.Products.ToList();
        var api = DispatchProxy.Create<ICatalogApiService, Stocks>();
        _stocks = (Stocks)(object)api;
        _inv = new FakeInventory(_stocks);
        PosApp.CatalogApi = api;
        ProductActions.InventoryApi = _inv;
        StockActReversal.Reset();
        StockActReversal.AllowedOverride = () => true;
    }

    public void Dispose()
    {
        StockActReversal.AllowedOverride = null;
        StockActReversal.Reset();
        StockActCancelFlow.DialogOverride = null;
        StockActCancelFlow.MessageOverride = null;
        ProductActions.InventoryApi = _inventory;
        PosApp.CatalogApi = _catalog!;
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
    }

    private static InventoryAct Act(string id, string note, params (string Product, string Name, double Delta)[] lines) =>
        new(id, note, "applied", true, DateTime.UtcNow, "u1", "Айгуль", lines.Select(l => new InventoryActLine(l.Product, l.Name, 100, 100 + l.Delta, l.Delta)).ToList());

    private static List<CheckBox> RowChecks(Window w) =>
        w.GetVisualDescendants().OfType<CheckBox>().Where(c => Equals(c.Tag, "writeoff-row-check")).ToList();

    private static string Product(Stocks stocks, string id, string name, double stock)
    {
        CatalogCacheService.Products.Add(new CatalogProductTileVm(id, name, "100.00 сом", false) { Unit = "шт", PurchasePrice = 20, Quantity = stock });
        stocks.Values[id] = stock;
        return id;
    }

    /// <summary>Две записи журнала этой кассы с актами на «сервере»: молоко (акт S1 уже отменён) и хлеб (акт S2 в силе).</summary>
    private void SeedTwoActs()
    {
        var milk = Product(_stocks, "can-milk-" + Guid.NewGuid().ToString("N")[..6], Tag + " Молоко", 10);
        var bread = Product(_stocks, "can-bread-" + Guid.NewGuid().ToString("N")[..6], Tag + " Хлеб", 7);
        WriteOffHistoryStore.Append(milk, Tag + " Молоко", 2, "Подарок", "Айгуль", 60, notify: false);
        WriteOffHistoryStore.Append(bread, Tag + " Хлеб", 3, "Порча", "Бакыт", 25, notify: false);
        _inv.Seed.Add(Act("S1", "Списание: Подарок (2)", (milk, Tag + " Молоко", -2)));
        _inv.Seed.Add(Act("R1", "Отмена акта S1: ошибся", (milk, Tag + " Молоко", +2)));
        _inv.Seed.Add(Act("S2", "Списание: Порча (3)", (bread, Tag + " Хлеб", -3)));
    }

    // ── окно подтверждения ──

    public static IEnumerable<object[]> Matrix() => NewWindowCheck.Matrix();

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Dialog_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var acts = new List<InventoryAct>
        {
            Act("A1", "Ревизия 05.12.2026 (1/2) — длинное примечание, которое занимает не одну строку и проверяет перенос текста в окне",
                Enumerable.Range(1, 12).Select(i => ("p" + i, $"Товар с длинным названием для проверки переноса строки номер {i}", i % 2 == 0 ? -i : (double)i)).ToArray()),
            Act("A2", "Ревизия 05.12.2026 (2/2)", ("q1", "Ещё товар", 4)),
        };
        await NewWindowCheck.Check(() => new StockActCancelDialog(acts), "stock-act-cancel", theme, lang, new UiSize(w, h));
    }

    [AvaloniaFact]
    public async Task Dialog_NeedsAReason_BeforeItCloses()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var dialog = new StockActCancelDialog(new[] { Act("A1", "Списание: Подарок (2)", ("p1", "Молоко", -2)) });
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(dialog, new UiSize(1366, 768));
            UiShot.Settle(6);
            UiDrive.Find<TextBlock>(dialog, "CancelReasonError").IsVisible.Should().BeFalse();

            UiDrive.Click(dialog, UiDrive.Find<Button>(dialog, "CancelActConfirm"));
            UiShot.Settle(4);
            UiDrive.Find<TextBlock>(dialog, "CancelReasonError").IsVisible.Should().BeTrue("без причины окно остаётся и подсказывает");
            dialog.IsVisible.Should().BeTrue();
            dialog.Reason.Should().BeEmpty();

            UiDrive.Find<TextBox>(dialog, "CancelReasonBox").Text = "  ошибся\nв количестве ";
            UiDrive.Click(dialog, UiDrive.Find<Button>(dialog, "CancelActConfirm"));
            UiShot.Settle(4);
            dialog.Reason.Should().Be("ошибся в количестве");
        }
        finally
        {
            dialog.Close();
            UiShot.Pump();
        }
    }

    // ── «История списаний» ──

    [AvaloniaFact]
    public async Task History_ShowsCancelButtonOnlyForOwnerOrAdmin()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        foreach (var allowed in new[] { true, false })
        {
            StockActReversal.AllowedOverride = () => allowed;
            var window = new WriteOffHistoryWindow();
            try
            {
                UiShot.Render(window, new UiSize(1366, 768));
                UiShot.Settle(6);
                UiDrive.Find<Button>(window, "CancelActButton").IsVisible.Should().Be(allowed);
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
    }

    [AvaloniaFact]
    public async Task Cashier_CannotCancel_AndNothingIsCreated()
    {
        await TestHost.WarmAsync();
        StockActReversal.AllowedOverride = () => false;
        var said = new List<string>();
        StockActCancelFlow.MessageOverride = said.Add;
        StockActCancelFlow.DialogOverride = _ => throw new InvalidOperationException("окно не должно открываться");
        _inv.Seed.Add(Act("S9", "Списание: Подарок (1)", ("p9", "Молоко", -1)));

        (await StockActCancelFlow.RunAsync(null, new[] { "S9" })).Should().BeFalse();

        said.Should().ContainSingle().Which.Should().Be(StockActReversal.Denied());
        _inv.Sessions.Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task History_CancelledActIsDimmedMarkedAndLeftOutOfTheTotals_ThenCancelWorksFromTheRow()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SeedTwoActs();
        var said = new List<string>();
        StockActCancelFlow.MessageOverride = said.Add;
        IReadOnlyList<InventoryAct>? shown = null;
        StockActCancelFlow.DialogOverride = acts =>
        {
            shown = acts;
            return Task.FromResult<string?>("ошибся в количестве");
        };
        var window = new WriteOffHistoryWindow();
        try
        {
            ServiceFormsFitUiTests.ApplyKassaScreenLimits(window, new UiSize(1366, 768));
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiDrive.Find<TextBox>(window, "SearchBox").Text = Tag;
            await window.Pending;
            UiShot.Settle(8);

            // молоко — отменено актом S1: показано, но в итоге его нет; хлеб в силе
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            texts.Should().Contain(t => t.StartsWith("Отменён") && t.Contains("Подарок"), "у отменённого акта пометка «Отменён …»");
            UiDrive.Find<TextBlock>(window, "TotalText").Text.Should().Contain("3 ед").And.NotContain("5 ед");
            window.ExportRows().Should().ContainSingle().Which.ProductName.Should().Contain("Хлеб", "отменённый акт в файл не идёт");
            window.GetVisualDescendants().OfType<DataGridRow>().Count(r => r.Opacity < 1).Should().Be(1);

            // хлеб: отметили строку → причина → обратный акт, остаток возвращён, список перечитан
            var breadCheck = RowChecks(window).First(c => c.DataContext!.GetType().GetProperty("ProductName")!.GetValue(c.DataContext) is string n && n.Contains("Хлеб"));
            UiDrive.Click(window, breadCheck);
            UiShot.Settle(4);
            UiDrive.Click(window, UiDrive.Find<Button>(window, "CancelActButton"));
            for (var i = 0; i < 100 && _inv.Sessions.Count == 0; i++)
                UiShot.Settle(2, 30);
            UiShot.Settle(10, 30);

            shown.Should().NotBeNull();
            shown!.Single().Id.Should().Be("S2");
            _inv.Sessions.Should().ContainSingle();
            _inv.Sessions.Values.Single().Note.Should().Be("Отмена акта S2: ошибся в количестве");
            _stocks.Values.Where(kv => kv.Key.StartsWith("can-bread-")).Single().Value.Should().Be(10, "было 7 после списания 3 — вернулось 3");
            said.Should().ContainSingle().Which.Should().Contain("Акт отменён");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
