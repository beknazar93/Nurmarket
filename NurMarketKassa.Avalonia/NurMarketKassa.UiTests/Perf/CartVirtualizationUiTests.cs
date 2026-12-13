using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.UiTests.Screens;
using NurMarketKassa.ViewModels.Main;
using Xunit;

namespace NurMarketKassa.UiTests.Perf;

/// <summary>2026-12-12 (Sunmi T2 Mini, «в 5–7 раз медленнее»): проверка гипотезы «список чека внутри внешнего ScrollViewer не виртуализируется». Замер показал: виртуализация РАБОТАЕТ (Avalonia VirtualizingStackPanel берёт
/// видимую область с учётом внешнего прокрутчика — EffectiveViewport), в чеке из 30–60 строк создано ровно столько строк, сколько видно. Тест — защита от регресса: мягкий порог по ЧИСЛУ созданных строк
/// (не по времени, видимые + запас 8); число и время добавления строки / прокрутки в конец пишутся в %TEMP%\nurmarket-tests\kassa-cost.txt.</summary>
[Collection("UiScenarios")]
public sealed class CartVirtualizationUiTests : IDisposable
{
    private readonly string? _savedShift = PosApp.ActiveShiftId;

    public CartVirtualizationUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        UserPreferences.SetLowPerformanceMode(false);
        UserPreferences.Instance.LowPerformanceMode = false;
        LowPerformanceLive.SyncLiteStyles(false);
        SetShift(_savedShift);
    }

    private static NurMarketKassa.Ui.Shared.IAppSession Session => TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>();

    private static void SetShift(string? shiftId)
    {
        PosApp.ActiveShiftId = shiftId;
        Session.ActiveShiftId = shiftId;
    }

    private static NurMarketKassa.Models.Pos.CatalogProductTileVm Tile(string id, string title, decimal price) =>
        new(id, title, price.ToString(CultureInfo.InvariantCulture) + " сом", false) { Unit = "шт" };

    private static async Task LoginOwnerAsync()
    {
        UiFake.Server.Json("POST", "/api/users/auth/login/", 200,
            "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"owner\",\"can_view_settings\":true,\"can_view_market_delete_cart_item\":true}}");
        UiFake.Server.Json("GET", "/api/users/profile/", 200,
            "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"owner\",\"can_view_settings\":true,\"can_view_market_delete_cart_item\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
    }

    private static async Task RestoreDefaultLoginAsync()
    {
        UiFake.Server.StubLogin();
        UiFake.Server.StubProfile();
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
    }

    private static async Task WithMainAsync(bool lite, Func<MainWindow, BasketPanelViewModel, BasketPanelView, ListBox, Task> body)
    {
        await TestHost.WarmAsync();
        await LoginOwnerAsync();
        SetShift(PosApp.ActiveShiftId is { Length: > 0 } open ? open : Guid.NewGuid().ToString());
        UiShot.Setup(UiTheme.Touch, AppLanguage.Russian);
        UserPreferences.Instance.LowPerformanceMode = lite;
        LowPerformanceLive.SyncLiteStyles(lite);
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        using (var _ = UiShot.Render(main, new UiSize(1366, 768))) { }
        main.Activate();
        UiShot.Settle(10, 40);
        using var guard = UiRobot.Guard();
        try
        {
            var view = main.GetVisualDescendants().OfType<BasketPanelView>().First();
            // список чека создаётся только когда в чеке есть строка (пока пусто, он скрыт) — кладём одну, потом ищем
            var basket = ((MainWindowViewModel)main.DataContext!).Basket;
            basket.AddProductFromCatalog(Tile("virt-0", "Товар для проверки 0", 5));
            UiShot.Settle(6, 30);
            var list = view.GetVisualDescendants().OfType<ListBox>().First(l => l.Classes.Contains("cart-list"));
            await body(main, basket, view, list);
        }
        finally
        {
            UiRobot.CloseAll();
            UiRobot.Main = null;
            main.Hide();
            UiShot.Pump();
            UserPreferences.Instance.LowPerformanceMode = false;
            LowPerformanceLive.SyncLiteStyles(false);
            await RestoreDefaultLoginAsync();
        }
    }

    private static int Realized(ListBox list) => list.GetRealizedContainers().Count();

    /// <summary>Строки, которые пересекаются с видимой областью списка (прокрутчик с классом cart-scroll: внешний «до», внутренний у самого списка «после»).</summary>
    private static int Visible(ListBox list)
    {
        var viewport = list.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault(s => s.Classes.Contains("cart-scroll"))
            ?? list.GetVisualDescendants().OfType<ScrollViewer>().First();
        var root = (Visual)list.GetVisualRoot()!;
        var vp = new Rect(viewport.TranslatePoint(new Point(0, 0), root) ?? default, viewport.Bounds.Size);
        return list.GetRealizedContainers().Count(c =>
        {
            var r = new Rect(c.TranslatePoint(new Point(0, 0), root) ?? default, c.Bounds.Size);
            return r.Intersects(vp);
        });
    }

    private static double Median(IEnumerable<double> values)
    {
        var l = values.OrderBy(x => x).ToList();
        return l[l.Count / 2];
    }

    [AvaloniaTheory]
    [InlineData(30, false)]
    [InlineData(60, false)]
    [InlineData(30, true)]
    [InlineData(60, true)]
    public async Task LongReceipt_RealizesOnlyVisibleRows(int lines, bool lite)
    {
        await WithMainAsync(lite, (main, basket, view, list) =>
        {
            var times = new List<double>();
            for (var i = 1; i < lines; i++)
            {
                var sw = Stopwatch.StartNew();
                basket.AddProductFromCatalog(Tile($"virt-{i}", $"Товар для проверки {i}", 10 + i));
                UiShot.Pump();
                UiShot.Pump();
                sw.Stop();
                if (i > lines - 12)
                    times.Add(sw.Elapsed.TotalMilliseconds);
            }
            UiShot.Settle(4, 20);
            basket.Lines.Count.Should().Be(lines);
            var realized = Realized(list);
            var visible = Visible(list);
            var sw2 = Stopwatch.StartNew();
            list.ScrollIntoView(lines - 1);
            UiShot.Settle(4, 20);
            sw2.Stop();
            var realizedEnd = Realized(list);
            var last = list.ContainerFromIndex(lines - 1);
            Log($"Список чека (1366×768 Touch, {lines} строк, {(lite ? "лёгкая" : "обычная")} строка): реализованных строк {realized}, видимых {visible} (после прокрутки в конец {realizedEnd}); добавление строки (медиана последних 12) {Median(times):0.0} мс; прокрутка в конец {sw2.Elapsed.TotalMilliseconds:0} мс");
            realized.Should().BeGreaterThan(0);
            realized.Should().BeLessThanOrEqualTo(visible + 8, "строки создаются только для видимой части списка и небольшого запаса, а не для всех (мягкий порог по числу строк)");
            last.Should().NotBeNull("прокрутка к последней строке показывает её");
            realizedEnd.Should().BeLessThanOrEqualTo(visible + 8);
            return Task.CompletedTask;
        });
    }

    private static void Log(string line)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "kassa-cost.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | {line}{Environment.NewLine}");
        }
        catch
        {
            // журнал замеров не должен ронять тест
        }
    }
}
