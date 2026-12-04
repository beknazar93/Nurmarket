using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels.Main;
using Xunit;

namespace NurMarketKassa.UiTests.Perf;

/// <summary>2026-12-03 (жалоба клиентов «микрофризы при вводе и поиске товара»): настоящая панель каталога, 5 000 товаров — сколько поток интерфейса занят
/// на нажатие клавиши и на показ нового отбора. Цифры дописываются в %TEMP%\nurmarket-tests\catalog-typing.txt.
/// До исправления (этот ПК, Headless): замена страницы из 50 плиток ≈ 450–600 мс одним куском; после — ≈ 40–60 мс, новые плитки достраиваются порциями.</summary>
[Collection("UiScenarios")]
public sealed class CatalogTypingPerfUiTests
{
    private sealed class FakeCache : ICatalogCacheService
    {
        public Task<CatalogSyncResult> SyncCatalogFullAsync(CancellationToken cancellationToken = default) => Task.FromResult(new CatalogSyncResult { Success = true });

        public bool TryLoadFromDatabase() => true;

        public IReadOnlyList<CatalogProductTileVm> GetProducts() => [];
    }

    private sealed class Online : IConnectivityService
    {
        public Task<bool> IsOnlineAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class UiDispatcher : NurMarketKassa.Ui.Shared.IDispatcher
    {
        public void Post(Action action) => Dispatcher.UIThread.Post(action);

        public Task InvokeAsync(Func<Task> action) => Dispatcher.UIThread.InvokeAsync(action);

        public Task InvokeAsync(Action action) => Dispatcher.UIThread.InvokeAsync(action).GetTask();
    }

    private static readonly string[] Names =
    [
        "Молоко пастеризованное", "Молочный шоколад", "Макароны спагетти", "Мука пшеничная", "Масло сливочное", "Мороженое пломбир",
        "Минеральная вода", "Мёд горный", "Майонез провансаль", "Сок яблочный", "Сахар песок", "Соль поваренная", "Хлеб бородинский",
        "Хлебцы ржаные", "Чай чёрный", "Кофе молотый", "Колбаса докторская", "Сыр российский", "Рис круглозёрный", "Гречка ядрица",
    ];

    private static List<CatalogProductTileVm> Catalog(int count)
    {
        var list = new List<CatalogProductTileVm>(count);
        for (var i = 0; i < count; i++)
        {
            var weighted = i % 11 == 0;
            var tile = new CatalogProductTileVm("perf" + i, $"{Names[i % Names.Length]} партия {i:D5}", (20 + i % 900).ToString(CultureInfo.InvariantCulture) + ".00 сом", weighted)
            {
                Barcode = "46" + i.ToString("D11"),
                Unit = weighted ? "кг" : "шт",
                Quantity = i % 40,
            };
            tile.Category = "Категория " + i % 12;
            ProductUnitNormalizer.ApplyToTile(tile);
            list.Add(tile);
        }
        return list;
    }

    private static readonly string LogPath = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "catalog-typing.txt");

    private static void Log(string line)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
        File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | {line}\n");
    }

    private static double Median(List<double> v)
    {
        var s = v.OrderBy(x => x).ToList();
        return s.Count == 0 ? 0 : s[s.Count / 2];
    }

    private static double Factor =>
        double.TryParse(Environment.GetEnvironmentVariable("NURMARKET_SPEED_FACTOR"), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && f > 0 ? f : 1;

    /// <summary>Крутим очередь интерфейса, пока не будет готов отбор (пауза набора + фон + показ). Возвращает самый долгий кусок, во время которого ввод ждал:
    /// сначала выполняется всё, что в программе идёт раньше клавиш и касаний, потом фоновые порции (достройка плиток).</summary>
    private static double LongestBlockUntilIdle(Window window, int ms)
    {
        double longest = 0;
        var until = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < until)
        {
            var sw = Stopwatch.StartNew();
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Input);
            window.UpdateLayout();
            longest = Math.Max(longest, sw.Elapsed.TotalMilliseconds);
            UiShot.Pump();
            Thread.Sleep(8);
        }
        return longest;
    }

    private static CatalogPanelViewModel Model(List<CatalogProductTileVm> items)
    {
        var vm = new CatalogPanelViewModel(new FakeCache(), new UiDispatcher(), new Online()) { ServerTextSearch = null };
        typeof(CatalogPanelViewModel).GetMethod("PublishProducts", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, [items, false]);
        return vm;
    }

    private static Window Show(CatalogPanelView view, double width)
    {
        var window = new Window { Width = width, Height = 700, SizeToContent = SizeToContent.Manual, Content = view };
        window.Show();
        UiShot.Settle(8, 40);
        return window;
    }

    /// <summary>Все плитки списка показывают ровно те товары, что сейчас в модели (в том же порядке), — после замен «на месте».</summary>
    private static void TilesMatchModel(ListBox list, CatalogPanelViewModel vm)
    {
        var containers = list.GetRealizedContainers().Cast<ListBoxItem>().ToList();
        containers.Count.Should().Be(vm.Products.Count);
        for (var i = 0; i < containers.Count; i++)
        {
            var tile = list.ContainerFromIndex(i)!;
            tile.DataContext.Should().BeSameAs(vm.Products[i], "плитка {0}", i);
            if (list.IsEffectivelyVisible)
                tile.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Should().Contain(vm.Products[i].Title, "название на плитке {0}", i);
        }
    }

    [AvaloniaFact]
    public async Task TypingInSearch_On5kProducts_UiThreadStaysResponsive()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var vm = Model(Catalog(5000));
        var view = new CatalogPanelView { DataContext = vm };
        var window = Show(view, 1600);
        try
        {
            var search = view.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "ProductSearchBox");
            var cards = view.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "CardsListBox");
            cards.Should().BeOfType<RecyclingListBox>();
            search.Focus();
            UiShot.Settle(3, 30);
            var keys = new List<double>();
            var blocks = new List<double>();
            foreach (var word in new[] { "молоко", "сахар", "партия 00123", "хлебцы" })
            {
                vm.SearchText = "";
                blocks.Add(LongestBlockUntilIdle(window, 700));
                TilesMatchModel(cards, vm);
                for (var n = 0; n < word.Length; n++)
                {
                    var sw = Stopwatch.StartNew();
                    window.KeyTextInput(word[n].ToString());
                    UiShot.Pump();
                    window.UpdateLayout();
                    keys.Add(sw.Elapsed.TotalMilliseconds);
                    blocks.Add(LongestBlockUntilIdle(window, 450)); // набор с паузой дольше паузы отбора: каждый знак — новый отбор
                }
                vm.SearchText.Should().Be(word, "набранное дошло до модели");
                UiShot.Settle(4, 30);
                TilesMatchModel(cards, vm);
            }

            Log($"нажатие клавиши (медиана / макс): {Median(keys):0.0} / {keys.Max():0.0} мс; показ отбора — самый долгий кусок, пока ввод ждёт (медиана / макс): {Median(blocks):0.0} / {blocks.Max():0.0} мс");
            Median(keys).Should().BeLessThan(40 * Factor, "нажатие клавиши в поиске");
            Median(blocks).Should().BeLessThan(90 * Factor, "обычный показ нового отбора (было ≈ 450–600 мс)");
            blocks.OrderByDescending(x => x).Skip(1).First().Should().BeLessThan(250 * Factor, "почти худший показ отбора");
        }
        finally
        {
            window.Close();
            vm.Dispose();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(CatalogViewMode.Cards)]
    [InlineData(CatalogViewMode.Table)]
    public async Task RecycledTiles_KeepProductsSelectionAndKeyboardCursor(CatalogViewMode mode)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var savedMode = UserPreferences.Instance.CatalogViewMode;
        var items = Catalog(300);
        var picked = new List<CatalogProductTileVm>();
        var vm = new CatalogPanelViewModel(new FakeCache(), new UiDispatcher(), new Online(), picked.Add) { ServerTextSearch = null };
        typeof(CatalogPanelViewModel).GetMethod("PublishProducts", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, [items, false]);
        vm.SetViewMode(mode);
        var view = new CatalogPanelView { DataContext = vm };
        var window = Show(view, 1600);
        try
        {
            var list = view.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == (mode == CatalogViewMode.Cards ? "CardsListBox" : "TableListBox"));

            void Search(string text)
            {
                vm.SearchText = text;
                UiShot.Settle(14, 30);
            }

            var before = list.ContainerFromIndex(3);
            Search("сахар");
            vm.Products.Count.Should().BeGreaterThan(5);
            TilesMatchModel(list, vm);
            list.ContainerFromIndex(3).Should().BeSameAs(before, "плитка не строится заново");
            var few = vm.Products.Count;
            Search("партия 00123");
            vm.Products.Count.Should().BeLessThan(few);
            TilesMatchModel(list, vm);
            Search(""); // снова полная страница: недостающие плитки достраиваются порциями
            vm.Products.Count.Should().BeGreaterThan(40);
            TilesMatchModel(list, vm);

            // кнопка внутри переиспользованной плитки добавляет товар, который на ней сейчас показан
            Search("хлеб");
            var button = list.ContainerFromIndex(1)!.GetVisualDescendants().OfType<Button>().First(b => ReferenceEquals(b.CommandParameter, vm.Products[1]));
            button.Command!.Execute(button.CommandParameter);
            picked.Should().ContainSingle().Which.Title.Should().StartWith("Хлеб");
            UiShot.Settle(14, 30);

            // клавиатурная рамка и выделение не переезжают на другой товар
            CatalogKeyboardNavigation.FocusTile(list, 2).Should().BeTrue();
            var focused = list.ContainerFromIndex(2)!;
            Search("чай");
            list.ContainerFromIndex(2).Should().NotBeSameAs(focused, "плитка под рамкой заменяется целиком, как раньше");
            list.SelectedIndex.Should().Be(-1);
            TilesMatchModel(list, vm);

            // стрелка вниз с конца страницы листает дальше, и курсору сразу есть куда встать
            Search("");
            var page = vm.CurrentPage;
            CatalogKeyboardNavigation.FocusTile(list, list.ItemCount - 1).Should().BeTrue();
            CatalogKeyboardNavigation.MoveKeyboardCursor(list, vm, Key.Right, list.ContainerFromIndex(list.ItemCount - 1));
            vm.CurrentPage.Should().Be(page + 1);
            list.ItemCount.Should().Be(vm.Products.Count);
        }
        finally
        {
            window.Close();
            vm.Dispose();
            UserPreferences.Instance.CatalogViewMode = savedMode;
            UiShot.Pump();
        }
    }
}
