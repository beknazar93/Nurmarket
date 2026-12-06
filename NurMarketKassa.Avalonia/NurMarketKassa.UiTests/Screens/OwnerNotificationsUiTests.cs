using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-03 (задача D): колокольчик программы владельца — число непрочитанных, группы сроков и остатков, три числа «Требует внимания», переходы на «Склад»
/// с товаром и фильтром, «Прочитать все», и раскладка панели на 1024×600 и 1366×768 (ru/ky/uz) без наложений и обрезанного текста.</summary>
[Collection("UiScenarios")]
public sealed class OwnerNotificationsUiTests : IDisposable
{
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly bool _wasOwner = AppMode.IsOwner;
    private readonly List<CatalogProductTileVm> _saved = CatalogCacheService.Products.ToList();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bell-" + Guid.NewGuid().ToString("N")[..8]);

    // 2026-12-05: в общем прогоне окно кассы прежнего теста остаётся живым и на CatalogChanged перечитывает каталог из базы, затирая товары этого сценария
    // (3 красных: нет «Остаток в минусе» и товара p-out; воспроизводится открытым окном кассы). На время сценария прежние подписчики отключаются, потом возвращаются.
    private static readonly FieldInfo CatalogChangedField = typeof(CatalogCacheService).GetField("CatalogChanged", BindingFlags.NonPublic | BindingFlags.Static)!;
    private readonly Delegate? _foreignCatalogListeners;

    public OwnerNotificationsUiTests()
    {
        TestHost.Ensure();
        _foreignCatalogListeners = (Delegate?)CatalogChangedField.GetValue(null);
        CatalogChangedField.SetValue(null, null);
        UiFake.Reset();
        IsOwnerProp.SetValue(null, true);
        Directory.CreateDirectory(_dir);
        StockNotificationCenter.PathOverride = Path.Combine(_dir, "owner-notifications.json");
        ProductExpiryIndex.Clear();
    }

    public void Dispose()
    {
        IsOwnerProp.SetValue(null, _wasOwner);
        StockNotificationCenter.PathOverride = null;
        UiFake.Reset(); // свои сроки годности в поддельном сервере следующим сценариям не оставляем
        ProductExpiryIndex.Clear();
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
        CatalogChangedField.SetValue(null, Delegate.Combine(_foreignCatalogListeners, (Delegate?)CatalogChangedField.GetValue(null)));
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static CatalogProductTileVm P(string id, string title, double qty, double? min = null)
    {
        var t = new CatalogProductTileVm(id, title, "10.00 сом", false) { Unit = "шт" };
        t.MinQuantity = min;
        t.Quantity = qty;
        return t;
    }

    private static void FillCatalog()
    {
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(
        [
            P("p-low", "Сахар-песок высшего сорта в бумажной упаковке по одному килограмму", 3, min: 5),
            P("p-min", "Мука", 40, min: 50),
            P("p-out", "Хлеб", 0),
            P("p-neg", "Масло", -1),
            P("p-ok", "Соль", 100),
            P("p-exp", "Нан", 200),
            P("p-soon", "Кефир", 100),
        ]);
    }

    private static void StubExpiry() => UiFake.Server.Json("GET", "/api/main/analytics/market/", 200,
        "{\"tables\":{\"expiring_products\":["
        + "{\"id\":\"p-exp\",\"name\":\"Нан\",\"quantity\":\"4\",\"expiration_date\":\"" + DateTime.Today.AddDays(-3).ToString("yyyy-MM-dd") + "\",\"status\":\"expired\"},"
        + "{\"id\":\"p-soon\",\"name\":\"Кефир\",\"quantity\":\"6\",\"expiration_date\":\"" + DateTime.Today.AddDays(5).ToString("yyyy-MM-dd") + "\",\"status\":\"expiring\"}]}}");

    private static bool RunUntil(Func<bool> condition, int ms = 15000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            using var cts = new CancellationTokenSource();
            using var stop = DispatcherTimer.RunOnce(() => cts.Cancel(), TimeSpan.FromMilliseconds(80));
            Dispatcher.UIThread.MainLoop(cts.Token);
        }
        return condition();
    }

    private static void Press(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Button Bell(OwnerShellWindow shell) => shell.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "NotificationsBell");

    private static Button? Chip(OwnerShellWindow shell, string name) => shell.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == name);

    private static string BadgeText(OwnerShellWindow shell) =>
        Bell(shell).GetVisualDescendants().OfType<Border>().Single(b => b.Name == "NotificationsBadge") is { IsVisible: true } badge ? ((TextBlock)badge.Child!).Text ?? "" : "";

    private static DockPanel OpenPanel(OwnerShellWindow shell)
    {
        var bell = Bell(shell);
        var flyout = (Flyout)bell.Flyout!;
        flyout.ShowAt(bell);
        UiShot.Settle(4);
        return (DockPanel)flyout.Content!;
    }

    private static List<Button> Rows(DockPanel panel) => panel.GetVisualDescendants().OfType<Button>().Where(b => b.Name == "NoticeRow").ToList();

    private static WarehouseWindow? Warehouse(OwnerShellWindow shell) => shell.OwnedWindows.OfType<WarehouseWindow>().FirstOrDefault(w => w.IsVisible);

    private static async Task<OwnerShellWindow> OpenShellAsync(UiSize size)
    {
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("owner@test.kg", "12345678");
        FillCatalog();
        StubExpiry();
        var shell = new OwnerShellWindow { Width = size.Width, Height = size.Height };
        shell.Show();
        FillCatalog();
        CatalogCacheService.NotifyCatalogChanged();
        RunUntil(() => Chip(shell, "AttnChipExpiry") is { } c && Texts(c).Contains("2") && BadgeText(shell) == "6")
            .Should().BeTrue("сроки с сервера и остатки из каталога: колокольчик {0}, чипы {1}", BadgeText(shell), UiDrive.AllText(shell));
        UiShot.Settle(3);
        return shell;
    }

    private static string Texts(Control c) => string.Join(" ", c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    [AvaloniaFact]
    public async Task Bell_ShowsUnread_Groups_ReadAll_AndSummaryChips()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var shell = await OpenShellAsync(UiSize.Large);
        try
        {
            Texts(Chip(shell, "AttnChipExpiry")!).Should().Be("Сроки: 2");
            Texts(Chip(shell, "AttnChipLow")!).Should().Be("Заканчивается: 2");
            Texts(Chip(shell, "AttnChipOut")!).Should().Be("Нет в наличии: 2");

            var panel = OpenPanel(shell);
            var text = Texts(panel);
            text.Should().Contain("Просрочено · 1").And.Contain("Срок истекает за 7 дней · 1").And.Contain("Остаток в минусе · 1")
                .And.Contain("Нет в наличии · 1").And.Contain("Заканчивается · 2").And.Contain("порог 50");
            Rows(panel).Should().HaveCount(6);

            Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "NotificationsReadAll"));
            UiShot.Settle(3);
            BadgeText(shell).Should().BeEmpty("всё прочитано");
            CatalogCacheService.NotifyCatalogChanged();
            UiShot.Settle(5);
            BadgeText(shell).Should().BeEmpty("повторно не шумит");
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    // 2026-12-06 (живая проверка): «тёплый старт» кладёт каталог в память без событий — числа остатков не должны оставаться прочерком.
    [AvaloniaFact]
    public async Task SummaryChips_FillWhenCatalogArrivesWithoutEvents()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("owner@test.kg", "12345678");
        CatalogCacheService.Products.Clear();
        StubExpiry();
        var shell = new OwnerShellWindow { Width = UiSize.Large.Width, Height = UiSize.Large.Height };
        shell.Show();
        try
        {
            RunUntil(() => Chip(shell, "AttnChipLow") is { } c && Texts(c) == "Заканчивается: —").Should().BeTrue("каталога ещё нет: {0}", UiDrive.AllText(shell));
            FillCatalog();
            RunUntil(() => Chip(shell, "AttnChipLow") is { } c && Texts(c) == "Заканчивается: 2").Should().BeTrue("каталог появился без событий: {0}", UiDrive.AllText(shell));
            Texts(Chip(shell, "AttnChipOut")!).Should().Be("Нет в наличии: 2");
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Click_Notice_OpensWarehouseWithProduct_AndChipOpensFilter()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var shell = await OpenShellAsync(UiSize.Large);
        try
        {
            var panel = OpenPanel(shell);
            var row = Rows(panel).Single(b => ((StockNotice)b.Tag!).ProductId == "p-out");
            Press(row);
            RunUntil(() => Warehouse(shell) is not null).Should().BeTrue("нажатие открывает «Склад»");
            var search = Warehouse(shell)!.FindControl<TextBox>("ProductSearchBox")!;
            search.Text.Should().Be("Хлеб");
            ((Flyout)Bell(shell).Flyout!).IsOpen.Should().BeFalse();
            BadgeText(shell).Should().Be("5", "нажатое уведомление прочитано");

            // первый переход открывает «Склад» впервые: фильтр ставится, когда кнопки «Наличие» построены
            var vm = (WarehouseViewModel)Warehouse(shell)!.DataContext!;
            RunUntil(() => vm.FilteredProducts.Count > 0);
            search.Text.Should().Be("Хлеб", "товар остаётся в поиске и после загрузки склада");
            Press(Chip(shell, "AttnChipLow")!);
            RunUntil(() => vm.StockFilter == "low").Should().BeTrue("число «Заканчивается» открывает фильтр, а не {0}", vm.StockFilter);
            search.Text.Should().BeNullOrEmpty();
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task GroupOpen_BeforeWarehouseEverOpened_AppliesFilter()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var shell = await OpenShellAsync(UiSize.Large);
        try
        {
            var panel = OpenPanel(shell);
            Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "NoticeGroupOpen" && (StockNoticeKind)b.Tag! == StockNoticeKind.OutOfStock));
            RunUntil(() => Warehouse(shell) is not null).Should().BeTrue();
            var vm = (WarehouseViewModel)Warehouse(shell)!.DataContext!;
            RunUntil(() => vm.StockFilter == "out").Should().BeTrue("фильтр «Нет в наличии», а не {0}", vm.StockFilter);
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian, 1024, 600)]
    [InlineData(AppLanguage.Kyrgyz, 1024, 600)]
    [InlineData(AppLanguage.Uzbek, 1024, 600)]
    [InlineData(AppLanguage.Russian, 1366, 768)]
    [InlineData(AppLanguage.Kyrgyz, 1366, 768)]
    [InlineData(AppLanguage.Uzbek, 1366, 768)]
    public async Task Bell_Panel_And_Summary_FitWithoutOverlap(AppLanguage lang, int width, int height)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var size = new UiSize(width, height);
        var shell = await OpenShellAsync(size);
        try
        {
            var header = shell.FindControl<Grid>("HeaderGrid")!;
            OverlapProbe.Find(header).Should().BeEmpty("шапка с колокольчиком");
            var title = shell.FindControl<TextBlock>("DashboardTitle")!;
            var full = new Avalonia.Media.FormattedText(title.Text!, System.Globalization.CultureInfo.CurrentUICulture, Avalonia.Media.FlowDirection.LeftToRight,
                new Avalonia.Media.Typeface(title.FontFamily, title.FontStyle, title.FontWeight), title.FontSize, null).Width;
            title.Bounds.Width.Should().BeGreaterOrEqualTo(full - 1, "колокольчик не сжимает заголовок «Сводки»");
            var ask = shell.FindControl<Button>("AskAiButton")!;
            var tools = shell.FindControl<WrapPanel>("OverviewTools")!;
            tools.Bounds.Height.Should().BeLessThan(70, "инструменты шапки — одной строкой, Советник {0}", ask.Bounds);
            var bell = Bell(shell);
            var corner = bell.TranslatePoint(new Point(bell.Bounds.Width, 0), shell)!.Value;
            corner.X.Should().BeLessOrEqualTo(shell.Bounds.Width + 0.5, "колокольчик в окне");
            OverlapProbe.Find(shell.FindControl<Border>("AttentionCard")!).Should().BeEmpty("числа «Требует внимания»");
            Save($"bell-shell-{lang}-{width}.png", UiShot.Render(shell, size));

            var before = TextClipChecker.Find(shell, "bell", lang.ToString()).Select(v => v.Key).ToHashSet();
            var panel = OpenPanel(shell);
            OverlapProbe.Find(panel).Should().BeEmpty("панель уведомлений");
            panel.Bounds.Height.Should().BeLessThan(height - 60, "панель помещается по высоте");
            panel.Bounds.Width.Should().BeLessOrEqualTo(420);
            TextClipChecker.Find(shell, "bell", lang.ToString()).Where(v => !before.Contains(v.Key)).Select(v => v.Detail)
                .Should().BeEmpty("тексты панели не обрезаны");
            Save($"bell-panel-{lang}-{width}.png", UiShot.Render(shell, size));
            ((Flyout)bell.Flyout!).Hide();
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    /// <summary>Снимки для глаз — только когда задана папка NURMARKET_UI_SHOTS.</summary>
    private static void Save(string name, SkiaSharp.SKBitmap bitmap)
    {
        using (bitmap)
        {
            if (Environment.GetEnvironmentVariable("NURMARKET_UI_SHOTS") is not { Length: > 0 } dir)
                return;
            Directory.CreateDirectory(dir);
            using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
            File.WriteAllBytes(Path.Combine(dir, name), data.ToArray());
        }
    }
}
