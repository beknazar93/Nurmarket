using System.Text.Json;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels.Main;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-11 (аудит Android 11.12, п. 2.1 и 6.2): эталоны окна кассы в раскладке Android-ТЕРМИНАЛА (Sunmi T2 Mini: 1366×768 при 160 dpi и 1920×1080 при 240 dpi = 1280×720 dp)
/// с полным чеком на 16 строк — доказывают, что после порога «плотного» чека 800 видно больше 2–3 строк, а каталог и чек стоят рядом.
/// Раскладка Android включается флагом DeviceForm.AndroidLayoutForTests (на Windows иначе не воспроизвести), аппарат — настольный (IsHandheld=false).
/// Имена эталонов: android-terminal-basket-…; создать (только эти): test-safe.ps1 -Phase ui -Filter "FullyQualifiedName~AndroidTerminalSnapshotTests" -UpdateSnapshots.</summary>
[Collection("UiScenarios")]
public sealed class AndroidTerminalSnapshotTests : IDisposable
{
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly bool _savedHandheld = DeviceForm.IsHandheld;
    private readonly double _savedShort = DeviceForm.ScreenShortDp;
    private readonly double _savedLong = DeviceForm.ScreenLongDp;
    private readonly bool _savedKeyboard = DeviceForm.HasHardwareKeyboard;

    public AndroidTerminalSnapshotTests() => TestHost.Ensure();

    public void Dispose()
    {
        DeviceForm.AndroidLayoutForTests = false;
        DeviceForm.IsHandheld = _savedHandheld;
        DeviceForm.ScreenShortDp = _savedShort;
        DeviceForm.ScreenLongDp = _savedLong;
        DeviceForm.HasHardwareKeyboard = _savedKeyboard;
        SetShift(_savedShift);
    }

    private static void SetShift(string? id)
    {
        PosApp.ActiveShiftId = id;
        TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>().ActiveShiftId = id;
    }

    private static readonly (string Name, string Price, string Qty, string Category)[] Goods =
    [
        ("Хлеб «Бородинский» нарезной", "45.00", "40", "Хлеб"), ("Молоко 3,2 % 1 л", "89.00", "24", "Молочные"), ("Кефир 1 % 0,9 л", "78.00", "18", "Молочные"),
        ("Кока-Кола 1 л", "95.00", "30", "Напитки"), ("Вода питьевая 5 л", "70.00", "32", "Напитки"), ("Сок яблочный 1 л", "110.00", "20", "Напитки"),
        ("Шоколад молочный", "135.50", "48", "Сладости"), ("Печенье овсяное 300 г", "86.00", "25", "Сладости"), ("Масло подсолнечное 1 л", "210.00", "17", "Бакалея"),
        ("Сахар 1 кг", "98.00", "150", "Бакалея"), ("Макароны спагетти 500 г", "64.00", "60", "Бакалея"), ("Чай чёрный 100 пакетиков", "310.00", "12", "Чай, кофе"),
        ("Яйца куриные 10 шт", "132.00", "28", "Яйца"), ("Стиральный порошок 3 кг", "1250.00", "6", "Бытовая химия"),
        ("Рис девзира 1 кг", "180.00", "40", "Бакалея"), ("Сметана 20 % 400 г", "115.00", "15", "Молочные"),
    ];

    private static string GoodsJson()
    {
        var items = Goods.Select((g, i) => new Dictionary<string, object?>
        {
            ["id"] = "at-" + (i + 1), ["name"] = g.Name, ["barcode"] = (4720000000000 + i + 1).ToString(), ["price"] = g.Price, ["quantity"] = g.Qty,
            ["is_weight"] = false, ["category"] = g.Category,
        });
        return JsonSerializer.Serialize(new Dictionary<string, object?> { ["count"] = Goods.Length, ["next"] = null, ["previous"] = null, ["results"] = items });
    }

    public static IEnumerable<object[]> Cases() =>
        new[] { new object[] { 1366, 768 }, new object[] { 1280, 720 } };

    /// <summary>2026-12-11 (жалоба по Pixel Tablet 1280×800): сумма строки чека пряталась под кнопками «+» и корзиной. Проверяем геометрию: сумма целиком левее кнопок и внутри строки,
    /// кнопки не вылезают за строку — и в раскладке Android (1280×800, 1280×720, 1366×768), и на Windows (1024×768, 1366×768). Без снимков — эталоны не трогает.</summary>
    [AvaloniaTheory]
    [InlineData(true, 1280, 800, false)]
    [InlineData(true, 1280, 800, true)]
    [InlineData(true, 1280, 760, false)] // Pixel Tablet: окно ниже 800 после системных панелей — «shortscreen» и «oneline»
    [InlineData(true, 1280, 760, true)]  // то же, окно в плотном виде «compact» (так было на настоящем эмуляторе)
    [InlineData(true, 1280, 720, false)]
    [InlineData(true, 1280, 720, true)]
    [InlineData(true, 1366, 768, false)]
    [InlineData(false, 1024, 768, false)]
    [InlineData(false, 1366, 768, false)]
    public async Task BasketLine_AmountDoesNotOverlapButtons(bool android, int width, int height, bool compact)
    {
        await TestHost.WarmAsync();
        var size = new UiSize(width, height);
        UiShot.ResetPersistedStateForSnapshots();
        UiFake.Reset();
        UiFake.Server.Server.Reset();
        UiFake.Server.StubLogin();
        UiFake.Server.StubProfile();
        UiFake.Server.Json("GET", "/api/main/products/list/", 200, GoodsJson());
        UiFake.Server.StubCheckout();
        UiFake.Server.StubShiftOpen();
        await Task.Run(() => CatalogCacheService.SyncCatalogFullAsync());
        SetShift(Guid.NewGuid().ToString());
        TrainingMode.Exit();
        DeviceForm.AndroidLayoutForTests = android;
        DeviceForm.IsHandheld = false;
        DeviceForm.ScreenShortDp = height;
        DeviceForm.ScreenLongDp = width;
        DeviceForm.HasHardwareKeyboard = !android;
        UiShot.Setup(android ? UiTheme.Touch : UiTheme.Light, AppLanguage.Russian);
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        using var guard = UiRobot.Guard();
        try
        {
            using (var _ = UiShot.Render(main, size, exactSize: true)) { }
            main.Activate();
            UiShot.Settle(10, 40);
            var basket = ((MainWindowViewModel)main.DataContext!).Basket;
            foreach (var i in new[] { 13, 0, 8 }) // самая дорогая сумма (1250), хлеб, масло
                basket.EnqueueBarcode((4720000000000 + i + 1).ToString());
            UiRobot.WaitFor(() => basket.Lines.Count >= 3, 15000).Should().BeTrue();
            UiShot.Settle(50, 40);
            using (var _ = UiShot.Render(main, size, exactSize: true)) { }
            UiShot.Settle(10, 40);
            if (compact)
            {
                main.Classes.Set("compact", true); // плотный вид окна включает подгонка масштаба; в headless не срабатывает — включаем сами
                UiShot.Settle(10, 40);
            }
            var lines = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(main).OfType<Avalonia.Controls.Border>().Where(b => b.Classes.Contains("cart-line")).ToList();
            lines.Should().NotBeEmpty();
            foreach (var line in lines)
            {
                var all = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(line).ToList();
                var amount = all.OfType<Avalonia.Controls.StackPanel>().First(p => p.Classes.Contains("line-amount"));
                var controls = all.OfType<Avalonia.Controls.Grid>().First(g => g.Classes.Contains("line-controls"));
                var a = Avalonia.VisualExtensions.TranslatePoint(amount, new Avalonia.Point(0, 0), line)!.Value;
                var c = Avalonia.VisualExtensions.TranslatePoint(controls, new Avalonia.Point(0, 0), line)!.Value;
                var buttons = all.OfType<Avalonia.Controls.Button>().Where(b => b.IsVisible && b.Bounds.Width > 0).ToList();
                var info = $"{width}x{height} android={android} compact={main.Classes.Contains("compact")} short={main.Classes.Contains("shortscreen")}: amount x={a.X:0.#} w={amount.Bounds.Width:0.#} y={a.Y:0.#}, controls x={c.X:0.#} w={controls.Bounds.Width:0.#} y={c.Y:0.#}, line w={line.Bounds.Width:0.#}";
                if (Math.Abs(a.Y - c.Y) < amount.Bounds.Height + 1 && c.Y >= a.Y - 1 && c.Y < a.Y + amount.Bounds.Height) // в одном ряду
                    (a.X + amount.Bounds.Width).Should().BeLessThanOrEqualTo(c.X + 0.5, "сумма не под кнопками: " + info);
                (a.X + amount.Bounds.Width).Should().BeLessThanOrEqualTo(line.Bounds.Width + 0.5, "сумма внутри строки: " + info);
                foreach (var b in buttons)
                    (Avalonia.VisualExtensions.TranslatePoint(b, new Avalonia.Point(b.Bounds.Width, 0), line)!.Value.X).Should().BeLessThanOrEqualTo(line.Bounds.Width + 0.5, "кнопка внутри строки: " + info);
            }
        }
        finally
        {
            try { ((MainWindowViewModel)main.DataContext!).Basket.ClearTrainingReceipt(); } catch { /* чек теста не оставляем */ }
            UiRobot.CloseAll();
            UiRobot.Main = null;
            main.Hide();
            UiShot.Pump();
            DeviceForm.AndroidLayoutForTests = false;
            UiFake.Reset();
            await Task.Run(() => CatalogCacheService.SyncCatalogFullAsync());
        }
    }

    /// <summary>2026-12-24 (аудит кассы №14, Д-10): в одну линию («shortscreen» + «oneline») у невыбранной строки нет «#N.»; при повторном скане (классы fresh + fresh-repeat,
    /// строка остаётся в одну линию) номер тоже не появляется — название не прыгает «Хлеб» → «#14. Хлеб» → «Хлеб». Первое добавление (только fresh, две линии) — с номером, как было.
    /// Без снимков — эталоны не трогает.</summary>
    [AvaloniaTheory]
    [InlineData(1280, 760)]
    public async Task OneLine_RepeatScan_TitleKeepsNoNumber(int width, int height)
    {
        await TestHost.WarmAsync();
        var size = new UiSize(width, height);
        UiShot.ResetPersistedStateForSnapshots();
        UiFake.Reset();
        UiFake.Server.Server.Reset();
        UiFake.Server.StubLogin();
        UiFake.Server.StubProfile();
        UiFake.Server.Json("GET", "/api/main/products/list/", 200, GoodsJson());
        UiFake.Server.StubCheckout();
        UiFake.Server.StubShiftOpen();
        await Task.Run(() => CatalogCacheService.SyncCatalogFullAsync());
        SetShift(Guid.NewGuid().ToString());
        TrainingMode.Exit();
        DeviceForm.AndroidLayoutForTests = true;
        DeviceForm.IsHandheld = false;
        DeviceForm.ScreenShortDp = height;
        DeviceForm.ScreenLongDp = width;
        DeviceForm.HasHardwareKeyboard = false;
        UiShot.Setup(UiTheme.Touch, AppLanguage.Russian);
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        using var guard = UiRobot.Guard();
        try
        {
            using (var _ = UiShot.Render(main, size, exactSize: true)) { }
            main.Activate();
            UiShot.Settle(10, 40);
            var basket = ((MainWindowViewModel)main.DataContext!).Basket;
            foreach (var i in new[] { 0, 8, 13 })
                basket.EnqueueBarcode((4720000000000 + i + 1).ToString());
            UiRobot.WaitFor(() => basket.Lines.Count >= 3, 15000).Should().BeTrue();
            UiShot.Settle(50, 40); // подсветка новой строки гаснет ~1 с
            using (var _ = UiShot.Render(main, size, exactSize: true)) { }
            UiShot.Settle(10, 40);
            var cartList = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(main).OfType<Avalonia.Controls.ListBox>().First(x => x.Classes.Contains("cart-list"));
            main.Classes.Should().Contain("shortscreen", $"{width}x{height}: низкое окно Android-терминала");
            cartList.Classes.Should().Contain("oneline", $"{width}x{height}: чек шире 480 — строки в одну линию");
            cartList.SelectedIndex = -1;
            UiShot.Settle(5, 30);
            var item = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(cartList).OfType<Avalonia.Controls.ListBoxItem>().First(i => !i.IsSelected && i.IsEffectivelyVisible);
            var row = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(item).OfType<Avalonia.Controls.Border>().First(b => b.Classes.Contains("cart-line"));
            var title = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(row).OfType<Avalonia.Controls.TextBlock>().First(t => t.Classes.Contains("line-title"));
            (title.Text ?? "").Should().NotStartWith("#", "в одну линию — название без номера");
            row.Classes.Add("fresh");
            row.Classes.Add("fresh-repeat");
            UiShot.Settle(3, 20);
            (title.Text ?? "").Should().NotStartWith("#", "повторный скан (fresh-repeat) — строка в одну линию, номер не мигает");
            row.Classes.Remove("fresh-repeat");
            UiShot.Settle(3, 20);
            (title.Text ?? "").Should().StartWith("#", "первое добавление (только fresh) — две линии с номером, как раньше");
            row.Classes.Remove("fresh");
            UiShot.Settle(3, 20);
            (title.Text ?? "").Should().NotStartWith("#", "после подсветки — снова без номера");
        }
        finally
        {
            try { ((MainWindowViewModel)main.DataContext!).Basket.ClearTrainingReceipt(); } catch { /* чек теста не оставляем */ }
            UiRobot.CloseAll();
            UiRobot.Main = null;
            main.Hide();
            UiShot.Pump();
            DeviceForm.AndroidLayoutForTests = false;
            UiFake.Reset();
            await Task.Run(() => CatalogCacheService.SyncCatalogFullAsync());
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task AndroidTerminal_WithFullBasket_MatchesBaseline(int width, int height)
    {
        await TestHost.WarmAsync();
        var size = new UiSize(width, height);
        UiShot.ResetPersistedStateForSnapshots();
        UiFake.Reset();
        UiFake.Server.Server.Reset();
        UiFake.Server.StubLogin();
        UiFake.Server.StubProfile();
        UiFake.Server.Json("GET", "/api/main/products/list/", 200, GoodsJson());
        UiFake.Server.StubCheckout();
        UiFake.Server.StubShiftOpen();
        await Task.Run(() => CatalogCacheService.SyncCatalogFullAsync());
        SetShift(Guid.NewGuid().ToString());
        TrainingMode.Exit();
        // настольный Android-терминал без физической клавиатуры
        DeviceForm.AndroidLayoutForTests = true;
        DeviceForm.IsHandheld = false;
        DeviceForm.ScreenShortDp = height;
        DeviceForm.ScreenLongDp = width;
        DeviceForm.HasHardwareKeyboard = false;
        UiShot.Setup(UiTheme.Touch, AppLanguage.Russian);
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        using var guard = UiRobot.Guard();
        try
        {
            using (var _ = UiShot.Render(main, size, exactSize: true)) { }
            main.Activate();
            UiShot.Settle(10, 40);
            var basket = ((MainWindowViewModel)main.DataContext!).Basket;
            for (var i = 0; i < Goods.Length; i++)
            {
                var code = (4720000000000 + i + 1).ToString();
                basket.EnqueueBarcode(code);
                if (i % 5 == 2)
                    basket.EnqueueBarcode(code);
            }
            UiRobot.WaitFor(() => basket.Lines.Count >= Goods.Length, 15000).Should().BeTrue($"в чек добавлены все {Goods.Length} товаров (сейчас {basket.Lines.Count})");
            UiShot.Settle(50, 40); // подсветка новой строки гаснет ~1 с
            // окно кассы при запуске само разворачивается на весь экран Headless (1920×1280) — возвращаем заявленный размер ДО проверок класса «shortscreen» (иначе второй случай серии иногда видит 1920×1280)
            using (var _ = UiShot.Render(main, size, exactSize: true)) { }
            UiShot.Settle(10, 40);
            // 2026-12-11 (аудит Android, раунд 4, п. 1): выбранная строка (третья сверху) показывает название в две строки, высота строк при этом не меняется
            var cartList = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(main).OfType<Avalonia.Controls.ListBox>().First(x => x.Classes.Contains("cart-list"));
            var heightBefore = cartList.Bounds.Height;
            cartList.SelectedIndex = 2;
            UiShot.Settle(10, 40);
            var rowHeights = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(cartList).OfType<Avalonia.Controls.Border>().Where(b => b.Classes.Contains("cart-line")).Take(5).Select(b => Math.Round(b.Bounds.Height)).Distinct().ToList();
            rowHeights.Should().HaveCount(1, "выбор строки не меняет высоту строк (одна линия 40 ≤ 44, две строки названия по 20)");
            main.Classes.Contains("shortscreen").Should().BeTrue("на Android-терминале высотой < 800 чек плотный (порог 800)");
            var name = $"android-terminal-basket-{UiShot.Slug(UiTheme.Touch, AppLanguage.Russian, size)}";
            var problem = UiShot.Shoot(main, name, size);
            Assert.True(problem is null, $"{name}: {problem}");
        }
        finally
        {
            try { ((MainWindowViewModel)main.DataContext!).Basket.ClearTrainingReceipt(); } catch { /* чек теста не оставляем */ }
            UiRobot.CloseAll();
            UiRobot.Main = null;
            main.Hide();
            UiShot.Pump();
            DeviceForm.AndroidLayoutForTests = false;
            UiFake.Reset();
            await Task.Run(() => CatalogCacheService.SyncCatalogFullAsync());
        }
    }
}
