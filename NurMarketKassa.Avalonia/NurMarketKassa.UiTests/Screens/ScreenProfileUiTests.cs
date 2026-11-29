using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels;
using NurMarketKassa.ViewModels.Main;
using SkiaSharp;
using Xunit;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-28 (владелец: «а квадратные как? Изучи экраны моноблоков и других сенсорных устройств… сделай максимально адаптивным и удобным»): матрица экранов
/// для профиля экрана (ScreenProfile) — 15 размеров в эффективных точках (DIP: 800×600 … 1920×1080, книжные 768×1024, 800×1280, 1080×1920) × шесть видов кассы, и диалоги
/// кассы на 1024×768, 1280×1024, 768×1024. Проверки программой: «Оплатить» и итог видны без прокрутки, ничего не налезает (OverlapProbe), ничто не вылезает за окно,
/// в сенсорном режиме цели ≥ 44, кегль ≥ 12; на больших широких мониторах без сенсора кадр пиксель в пиксель такой же, как без профиля («как раньше»).
/// Снимки — NURMARKET_SCREEN_DIR (иначе %TEMP%\nurmarket-tests\ui-screens), имена «вид-ширинаxвысота.png».</summary>
[Collection("UiScenarios")]
public sealed class ScreenProfileUiTests
{
    private static string Dir => Environment.GetEnvironmentVariable("NURMARKET_SCREEN_DIR") is { Length: > 0 } s ? s : Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-screens");

    private const double MinTarget = 44;

    // ───────────── чистые правила профиля ─────────────

    [Theory]
    // ширина/высота окна, монитор (0 — как окно), сенсор → класс ширины, высоты, форма, сенсорный режим, компоновка
    [InlineData(1920, 1080, 0, 0, false, "Wide", "Normal", "Wide", false, "Horizontal")]
    [InlineData(1600, 900, 0, 0, false, "Wide", "Normal", "Wide", false, "Horizontal")]
    [InlineData(1440, 900, 0, 0, false, "Wide", "Normal", "Standard", false, "Horizontal")]
    [InlineData(1366, 768, 0, 0, false, "Medium", "Low", "Wide", false, "Horizontal")]
    [InlineData(1280, 800, 0, 0, false, "Medium", "Low", "Standard", false, "Horizontal")]
    [InlineData(1280, 720, 0, 0, false, "Medium", "Low", "Wide", false, "Horizontal")]
    [InlineData(1280, 1024, 0, 0, false, "Medium", "Normal", "Square", false, "Horizontal")]
    [InlineData(1280, 1024, 0, 0, true, "Medium", "Normal", "Square", true, "Horizontal")]
    [InlineData(1280, 960, 0, 0, false, "Medium", "Normal", "Square", false, "Horizontal")]
    [InlineData(1152, 864, 0, 0, false, "Medium", "Normal", "Square", false, "Horizontal")]
    [InlineData(1024, 768, 0, 0, false, "Compact", "Low", "Square", true, "Horizontal")]
    [InlineData(1024, 728, 1024, 768, false, "Compact", "Low", "Square", true, "Horizontal")] // развёрнутое окно 1024×768 без панели задач — форма по монитору
    [InlineData(1024, 600, 0, 0, false, "Compact", "Short", "Wide", true, "Horizontal")] // 1024×600 = 1,71 — широкий
    [InlineData(1024, 819, 1024, 819, false, "Compact", "Normal", "Square", false, "Horizontal")] // 1280×1024 при 125 %: окно выше 800 — не «малый», без сенсора обычный
    [InlineData(800, 600, 0, 0, false, "Tiny", "Short", "Square", true, "Tabs")]
    [InlineData(768, 1024, 0, 0, false, "Tiny", "Normal", "Portrait", true, "Stacked")]
    [InlineData(800, 1280, 0, 0, false, "Tiny", "Normal", "Portrait", true, "Stacked")]
    [InlineData(1080, 1920, 0, 0, false, "Compact", "Normal", "Portrait", true, "Stacked")]
    [InlineData(600, 960, 0, 0, false, "Tiny", "Normal", "Portrait", true, "Tabs")]
    public void Compute_Classes(double w, double h, double sw, double sh, bool touch, string width, string height, string shape, bool touchMode, string arrangement)
    {
        var p = ScreenProfile.Compute(w, h, sw, sh, 1, touch);
        Assert.Equal(width, p.WidthClass.ToString());
        Assert.Equal(height, p.HeightClass.ToString());
        Assert.Equal(shape, p.Shape.ToString());
        Assert.Equal(touchMode, p.IsTouchMode);
        Assert.Equal(arrangement, p.Arrangement.ToString());
    }

    [Fact]
    public void Compute_BigWideMonitorWithoutTouch_IsDefault()
    {
        foreach (var (w, h) in new[] { (1920, 1080), (1600, 900), (1366, 768), (1440, 900) })
        {
            var p = ScreenProfile.Compute(w, h, w, h, 1, false);
            Assert.True(p.IsDefault, $"{w}×{h}: {p}");
            Assert.Equal(ScreenDensity.Normal, p.Density);
            Assert.DoesNotContain("lx-touch", p.CssClasses);
            Assert.DoesNotContain("lx-square", p.CssClasses);
        }
    }

    [Fact]
    public void Compute_Hysteresis_NoFlickerAtBoundary()
    {
        var compact = ScreenProfile.Compute(1100, 700, 0, 0, 1, false);
        Assert.Equal(ScreenWidthClass.Compact, compact.WidthClass);
        // окно чуть шире порога — остаётся Compact (запас 24), заметно шире — Medium
        Assert.Equal(ScreenWidthClass.Compact, ScreenProfile.Compute(1110, 700, 0, 0, 1, false, compact).WidthClass);
        Assert.Equal(ScreenWidthClass.Medium, ScreenProfile.Compute(1130, 700, 0, 0, 1, false, compact).WidthClass);
        Assert.Equal(ScreenWidthClass.Medium, ScreenProfile.Compute(1110, 700, 0, 0, 1, false).WidthClass);
    }

    // ───────────── обвязка (как в Tovi1024UiTests) ─────────────

    private static readonly (string Name, string Price, string Qty, bool Weight, string Category)[] Goods =
    [
        ("Хлеб «Бородинский» нарезной", "45.00", "10", false, "Хлеб"),
        ("Яблоки Голден", "120.00", "5.5", true, "Фрукты"),
        ("Молоко 3,2 % 1 л", "89.00", "24", false, "Молочные"),
        ("Кока-Кола 1 л", "95.00", "3", false, "Напитки"),
        ("Сыр Российский", "640.00", "12.4", true, "Молочные"),
        ("Чай чёрный листовой 100 пакетиков", "310.00", "0", false, "Чай, кофе"),
        ("Шоколад молочный", "135.50", "48", false, "Сладости"),
        ("Масло подсолнечное 1 л", "210.00", "17", false, "Бакалея"),
        ("Сахар 1 кг", "98.00", "150", false, "Бакалея"),
        ("Курица охлаждённая", "385.00", "8.2", true, "Мясо"),
        ("Стиральный порошок 3 кг", "12500.00", "6", false, "Бытовая химия"),
        ("Вода питьевая 5 л", "70.00", "32", false, "Напитки"),
    ];

    private static string GoodsJson()
    {
        var items = Goods.Select((g, i) => new Dictionary<string, object?>
        {
            ["id"] = "look-" + (i + 1),
            ["name"] = g.Name,
            ["barcode"] = (4700000000000 + i + 1).ToString(),
            ["price"] = g.Price,
            ["quantity"] = g.Qty,
            ["is_weight"] = g.Weight,
            ["category"] = g.Category,
        });
        return JsonSerializer.Serialize(new Dictionary<string, object?> { ["count"] = Goods.Length, ["next"] = null, ["previous"] = null, ["results"] = items });
    }

    private static void SetShift(string? id)
    {
        PosApp.ActiveShiftId = id;
        TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>().ActiveShiftId = id;
    }

    private static SKBitmap Shot(Window window, string name, bool save = true)
    {
        var shot = UiShot.Render(window);
        if (save)
        {
            Directory.CreateDirectory(Dir);
            using var image = SKImage.FromBitmap(shot);
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            File.WriteAllBytes(Path.Combine(Dir, name + ".png"), data.ToArray());
        }
        return shot;
    }

    private static void Scan(Window main, string code)
    {
        var search = main.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.IsEffectivelyVisible && t.Name == "ProductSearchBox");
        if (search is null)
            return;
        UiDrive.Type(main, search, code);
        Thread.Sleep(400);
        main.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        main.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        UiShot.Settle(8, 40);
    }

    private static bool IsTarget(Control c) =>
        c is Button or ToggleButton or TextBox or ComboBox or CalendarDatePicker
        && c.TemplatedParent is null && c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c.Bounds.Width > 0 && c.Bounds.Height > 0;

    private static string Label(Control c)
    {
        var text = string.IsNullOrWhiteSpace(c.Name) ? UiDrive.TextOf(c) : c.Name;
        if (string.IsNullOrWhiteSpace(text) && c is TextBox box)
            text = box.Watermark;
        text = (text ?? "").Replace('\n', ' ').Trim();
        return text.Length == 0 ? "?" : text.Length > 30 ? text[..30] : text;
    }

    private static Rect RectIn(Control c, Visual root) => new Rect(c.Bounds.Size).TransformToAABB(c.TransformToVisual(root)!.Value);

    private static bool InScroller(Control c, Visual root)
    {
        foreach (var a in c.GetVisualAncestors())
        {
            if (ReferenceEquals(a, root))
                return false;
            if (a is Avalonia.Controls.Presenters.ScrollContentPresenter or ScrollViewer)
                return true;
        }
        return false;
    }

    private static List<string> SmallTargets(Window window) =>
        window.GetVisualDescendants().OfType<Control>().Where(IsTarget)
            .Where(c => (c.Bounds.Height < MinTarget - 0.5 && c.Bounds.Height >= (c is TextBox ? 14 : 24))
                        || (c is Button && c.Bounds.Width < MinTarget - 0.5 && c.Bounds.Width >= 24 && c.Bounds.Width <= c.Bounds.Height + 8))
            .Select(c => $"{c.GetType().Name} «{Label(c)}» {c.Bounds.Width:0}×{c.Bounds.Height:0}")
            .Distinct().ToList();

    private static List<string> PartialOverlaps(Window window)
    {
        var items = OverlapProbe.Collect(window);
        var found = new List<string>();
        for (var i = 0; i < items.Count; i++)
            for (var j = i + 1; j < items.Count; j++)
            {
                var a = items[i];
                var b = items[j];
                if (a.Control.GetVisualAncestors().Contains(b.Control) || b.Control.GetVisualAncestors().Contains(a.Control))
                    continue;
                var inter = a.Rect.Intersect(b.Rect);
                if (inter.Width <= 2 || inter.Height <= 2)
                    continue;
                bool Contains(Rect outer, Rect inner) => outer.Inflate(1.5).Contains(inner.TopLeft) && outer.Inflate(1.5).Contains(inner.BottomRight);
                if (Contains(a.Rect, b.Rect) || Contains(b.Rect, a.Rect))
                    continue;
                found.Add($"{a.Name} ({a.Rect.X:0},{a.Rect.Y:0} {a.Rect.Width:0}×{a.Rect.Height:0}) ⨯ {b.Name} ({b.Rect.X:0},{b.Rect.Y:0} {b.Rect.Width:0}×{b.Rect.Height:0})");
            }
        return found;
    }

    /// <summary>Цели нажатия (не в прокрутке) целиком внутри окна: ничего не обрезано краем.</summary>
    private static List<string> OutOfWindow(Window window)
    {
        var bounds = new Rect(window.Bounds.Size).Inflate(0.5);
        return window.GetVisualDescendants().OfType<Control>().Where(IsTarget).Where(c => !InScroller(c, window))
            .Select(c => (c, r: RectIn(c, window)))
            .Where(x => !(bounds.Contains(x.r.TopLeft) && bounds.Contains(x.r.BottomRight)))
            .Select(x => $"{x.c.GetType().Name} «{Label(x.c)}» {x.r}").Distinct().ToList();
    }

    /// <summary>Видимый текст мельче 12 (бейджи-счётчики из одной-двух цифр — исключение).</summary>
    private static List<string> TinyFonts(Window window) =>
        window.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 1 && !string.IsNullOrWhiteSpace(t.Text) && t.FontSize < ScreenProfile.MinFontSize - 0.01)
            .Where(t => t.Text!.Trim().Length > 2)
            .Select(t => $"«{(t.Text!.Length > 24 ? t.Text[..24] : t.Text)}» {t.FontSize:0.#}").Distinct().ToList();

    // ───────────── окно кассы: 15 размеров × 6 видов ─────────────

    private static readonly string[] Layouts = [KassaLayouts.Standard, KassaLayouts.Table, KassaLayouts.Cards, KassaLayouts.Minimal, KassaLayouts.Pro, KassaLayouts.OneC];

    public static IEnumerable<object[]> Sizes() => new[]
    {
        (800, 600), (1024, 600), (1024, 768), (1152, 864), (1280, 720), (1280, 800), (1280, 960), (1280, 1024),
        (1366, 768), (1440, 900), (1600, 900), (1920, 1080), (768, 1024), (800, 1280), (1080, 1920),
    }.Select(x => new object[] { x.Item1, x.Item2 });

    private static async Task WithMainWindow(UiSize size, Func<MainWindow, Task> body)
    {
        await TestHost.WarmAsync();
        TouchFit.Register();
        ScreenProfile.TouchForTests = false; // сенсор не подставляем: режим «палец» здесь — только от размера/формы экрана
        ScreenProfile.ScreenForTests = new Size(size.Width, size.Height);
        var savedShift = PosApp.ActiveShiftId;
        var savedLayout = UserPreferences.Instance.MainLayoutMode;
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
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.Instance.MainLayoutMode = KassaLayouts.Standard;
        NurMarketKassa.AvaloniaHost.App.ApplyMainLayoutMode(KassaLayouts.Standard);
        var main = TestHost.Services.GetRequiredService<MainWindow>();
        UiRobot.Reset(main);
        using var guard = UiRobot.Guard();
        try
        {
            // Чек набираем на широком окне (поле сканера видно во всех видах), потом окно — нужного размера.
            using (UiShot.Render(main, new UiSize(1366, 768))) { }
            main.Activate();
            UiShot.Settle(10, 40);
            Scan(main, "3*4700000000001");
            Scan(main, "4700000000003");
            Scan(main, "2*4700000000004");
            Scan(main, "4700000000011");
            Scan(main, "4700000000007");
            using (UiShot.Render(main, size)) { }
            UiShot.Settle(10, 40);
            ScreenProfile.RefreshAll();
            UiShot.Settle(6, 40);
            await body(main);
        }
        finally
        {
            try { ((MainWindowViewModel)main.DataContext!).Basket.ClearTrainingReceipt(); } catch { /* чек теста не оставляем */ }
            UserPreferences.Instance.MainLayoutMode = savedLayout;
            NurMarketKassa.AvaloniaHost.App.ApplyMainLayoutMode(KassaLayouts.Normalize(savedLayout));
            UiRobot.CloseAll();
            UiRobot.Main = null;
            main.Hide();
            UiShot.Pump();
            UiFake.Reset();
            await Task.Run(() => CatalogCacheService.SyncCatalogFullAsync());
            SetShift(savedShift);
            TouchFit.ResetForTests();
        }
    }

    private static void SwitchLayout(MainWindow main, string layout)
    {
        UserPreferences.Instance.MainLayoutMode = layout;
        NurMarketKassa.AvaloniaHost.App.ApplyMainLayoutMode(layout);
        UiShot.Settle(8, 40);
        using (UiShot.Render(main)) { }
        ScreenProfile.RefreshAll();
        UiShot.Settle(8, 40);
    }

    private static string Slug(string layout) => layout switch
    {
        "standard" => "классика",
        "table" => "табличная",
        "cards" => "карточки",
        "minimal" => "минимал",
        "pro" => "профи",
        "onec" => "1С",
        _ => layout,
    };

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task Main_AllLooks_Matrix(int w, int h)
    {
        var size = new UiSize(w, h);
        var problems = new List<string>();
        await WithMainWindow(size, main =>
        {
            var profile = ScreenProfile.Compute(w, h, w, h, 1, false);
            var basket = ((MainWindowViewModel)main.DataContext!).Basket;
            foreach (var layout in Layouts)
            {
                SwitchLayout(main, layout);
                var touch = TouchFit.IsActive(main);
                Assert.Equal(profile.IsTouchMode, touch);
                if (touch)
                {
                    TouchFit.Walk(main);
                    UiShot.Settle(6, 40);
                }
                using (Shot(main, $"{Slug(layout)}-{w}x{h}")) { }
                var tag = $"{Slug(layout)} {w}×{h}";

                // «Оплатить» целиком в окне и видна
                var pay = main.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && ReferenceEquals(b.Command, basket.PayCommand) && b.Bounds.Height > 0);
                if (pay is null)
                    problems.Add($"{tag}: нет видимой «Оплатить»");
                else
                {
                    var r = RectIn(pay, main);
                    if (r.Top < -0.5 || r.Left < -0.5 || r.Bottom > main.Bounds.Height + 0.5 || r.Right > main.Bounds.Width + 0.5)
                        problems.Add($"{tag}: «Оплатить» за краем окна {r}");
                }
                // итог чека виден (текст суммы в окне, не в прокрутке)
                var total = basket.TotalDisplay;
                var totalShown = main.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Bounds.Width > 1 && !string.IsNullOrEmpty(t.Text)
                    && t.Text.Contains(total.Split(' ')[0], StringComparison.Ordinal) && new Rect(main.Bounds.Size).Inflate(0.5).Contains(RectIn(t, main).BottomRight));
                if (!totalShown)
                    problems.Add($"{tag}: итог «{total}» не виден");

                if (touch)
                    problems.AddRange(SmallTargets(main).Select(s => $"{tag}: цель < 44: {s}"));
                problems.AddRange(PartialOverlaps(main).Take(8).Select(s => $"{tag}: налезание: {s}"));
                problems.AddRange(OutOfWindow(main).Take(8).Select(s => $"{tag}: за краем окна: {s}"));
                if (touch)
                    problems.AddRange(TinyFonts(main).Take(8).Select(s => $"{tag}: кегль < 12: {s}"));

                // компоновка «каталог | чек» по профилю
                var arrangement = main.GetVisualDescendants().OfType<KassaLayoutBase>().FirstOrDefault(v => v.IsEffectivelyVisible)?.SplitArrangement
                    ?? main.GetVisualDescendants().OfType<OneCLayoutView>().FirstOrDefault(v => v.IsEffectivelyVisible)?.SplitArrangement;
                if (arrangement is { } a && layout != KassaLayouts.Standard)
                {
                    var expected = layout == KassaLayouts.OneC && profile.Arrangement == ScreenArrangement.Tabs ? ScreenArrangement.Stacked : profile.Arrangement;
                    // вид меряет свою область (окно без шапки) — у 1080×1920 и 768×1024 она тоже книжная
                    if (a != expected)
                        problems.Add($"{tag}: компоновка {a}, ожидалась {expected}");
                }
            }
            return Task.CompletedTask;
        });
        File.AppendAllText(Path.Combine(Dir, "_matrix.txt"), $"{w}×{h}: {(problems.Count == 0 ? "OK" : problems.Count + " замечаний")}\n" + string.Join("\n", problems.Select(p => "  " + p)) + "\n");
        Assert.True(problems.Count == 0, $"{w}×{h}:\n  " + string.Join("\n  ", problems.Take(60)));
    }

    /// <summary>Большой широкий монитор без сенсора: кадр каждого вида пиксель в пиксель как без профиля экрана (ScreenProfile.DisabledForTests) — «как раньше».</summary>
    [AvaloniaTheory]
    [InlineData(1920, 1080)]
    [InlineData(1366, 768)]
    [InlineData(1600, 900)]
    public async Task Main_BigWideMonitor_SameAsBefore(int w, int h)
    {
        var diffs = new List<string>();
        await WithMainWindow(new UiSize(w, h), main =>
        {
            Assert.False(TouchFit.IsActive(main), "большой монитор без сенсора — режим «палец» не включается");
            foreach (var layout in Layouts)
            {
                SwitchLayout(main, layout);
                using var after = Shot(main, $"{Slug(layout)}-{w}x{h}", save: false);
                ScreenProfile.DisabledForTests = true;
                ScreenProfile.RefreshAll();
                UiShot.Settle(8, 40);
                using var before = Shot(main, $"{Slug(layout)}-{w}x{h}-до", save: false);
                ScreenProfile.DisabledForTests = false;
                ScreenProfile.RefreshAll();
                UiShot.Settle(6, 40);
                var differ = 0;
                if (before.Width != after.Width || before.Height != after.Height)
                    differ = int.MaxValue;
                else
                    for (var y = 0; y < before.Height; y++)
                        for (var x = 0; x < before.Width; x++)
                            if (before.GetPixel(x, y) != after.GetPixel(x, y))
                                differ++;
                var share = differ == int.MaxValue ? 1 : differ / (double)(before.Width * before.Height);
                if (share > 0.002) // мигающий курсор/часы — не больше 0,2 % кадра
                    diffs.Add($"{Slug(layout)} {w}×{h}: отличается {share:P2} кадра");
            }
            return Task.CompletedTask;
        });
        Assert.True(diffs.Count == 0, string.Join("\n", diffs));
    }

    // ───────────── диалоги кассы на квадратном, малом и книжном экране ─────────────

    public static IEnumerable<object[]> DialogCases()
    {
        foreach (var name in new[] { "checkout", "checkout-cash", "checkout-debt", "checkout-mixed", "open-shift", "close-shift", "return-sale", "pay-debt", "deferred-carts", "cash-history", "shift-details", "login", "receipt-history", "debts", "cash-in-out" })
        foreach (var (w, h) in new[] { (1024, 768), (1280, 1024), (768, 1024) })
            yield return [name, w, h];
    }

    [AvaloniaTheory]
    [MemberData(nameof(DialogCases))]
    public async Task Dialogs_Matrix(string name, int w, int h)
    {
        await TestHost.WarmAsync();
        TouchFit.Register();
        var profile = ScreenProfile.Compute(w, h, w, h, 1, false);
        // В Headless нет главного окна кассы нужного размера — режим «палец» задаём, как его решил бы профиль экрана (1280×1024 без сенсора — обычный; с сенсором — проверяет 1024×768).
        TouchFit.ForcedForTests = profile.IsTouchMode;
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var working = new Size(w, h - 40);
        ModalShell.WorkingAreaForTests = working;
        var owner = new Window { Width = w, Height = h - 40 };
        owner.Show();
        UiShot.Pump();
        Window? dialog = null;
        try
        {
            if (name.StartsWith("checkout", StringComparison.Ordinal))
            {
                var cartJson = CartJson([("Хлеб «Бородинский» нарезной", 3, 45, 0), ("Стиральный порошок 3 кг", 1, 12500, 0)]);
                var totals = CartTotalsCalculator.Calculate(JsonDocument.Parse(cartJson).RootElement);
                var vm = new CheckoutViewModel(totals, "", "") { IsPrintReceiptEnabled = false };
                var cd = new CheckoutDialog(vm, TestHost.Services.GetRequiredService<IDialogService>());
                cd.DockTo(owner);
                dialog = cd;
                cd.Show(owner);
                UiShot.Settle(8, 40);
                if (name == "checkout-cash" && cd.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "CashReceivedBox") is { } cash)
                    UiDrive.Type(cd, cash, "13000");
                if (name == "checkout-debt")
                    vm.IsDebt = true;
                if (name == "checkout-mixed")
                    vm.IsMixed = true;
            }
            else
            {
                dialog = name switch
                {
                    "receipt-history" => (Window)Activator.CreateInstance(typeof(ReceiptHistoryWindow), true)!,
                    "debts" => (Window)Activator.CreateInstance(typeof(DebtsWindow), true)!,
                    "login" => (LoginWindow?)TestHost.Services.GetService(typeof(LoginWindow)) ?? new LoginWindow(),
                    "cash-in-out" => new NewOperationDialog(isDeposit: true),
                    _ => ScreenCatalog.Get(name).Create(),
                };
                dialog.Show(owner);
            }
            UiShot.Settle(10, 40);
            typeof(NurMarketKassa.AvaloniaHost.App).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.DialogScreenFit")!
                .GetMethod("OnWindowOpened", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [dialog]);
            UiShot.Settle(10, 40);
            if (profile.IsTouchMode)
                TouchFit.Walk(dialog);
            UiShot.Settle(6, 40);
            using (Shot(dialog, $"диалог-{name}-{w}x{h}")) { }

            var problems = new List<string>();
            if (dialog.WindowState == WindowState.Normal)
            {
                if (dialog.Bounds.Height > working.Height + 1)
                    problems.Add($"окно выше экрана: {dialog.Bounds.Height} > {working.Height}");
                if (dialog.Bounds.Width > working.Width + 1)
                    problems.Add($"окно шире экрана: {dialog.Bounds.Width} > {working.Width}");
            }
            var footer = dialog.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled
                && (b.Classes.Contains("modal-primary") || b.Classes.Contains("modal-cancel") || b.IsDefault || b.IsCancel)).ToList();
            foreach (var b in footer)
            {
                var r = RectIn(b, dialog);
                if (!(r.Bottom <= dialog.Bounds.Height + 0.5 && r.Right <= dialog.Bounds.Width + 0.5 && r.Top >= -0.5 && r.Left >= -0.5))
                    problems.Add($"кнопка «{Label(b)}» за краем окна: {r}");
            }
            if (profile.IsTouchMode)
                problems.AddRange(SmallTargets(dialog).Select(s => "цель < 44: " + s));
            problems.AddRange(PartialOverlaps(dialog).Take(10).Select(s => "налезание: " + s));
            problems.AddRange(OutOfWindow(dialog).Take(10).Select(s => "за краем окна: " + s));
            if (profile.IsTouchMode)
                problems.AddRange(TinyFonts(dialog).Take(10).Select(s => "кегль < 12: " + s));
            Directory.CreateDirectory(Dir);
            File.AppendAllText(Path.Combine(Dir, "_dialogs.txt"), $"{name} {w}×{h}: {(problems.Count == 0 ? "OK" : problems.Count + " замечаний")}\n" + string.Join("\n", problems.Select(p => "  " + p)) + "\n");
            Assert.True(problems.Count == 0, $"{name} {w}×{h}:\n  " + string.Join("\n  ", problems));
        }
        finally
        {
            ModalShell.WorkingAreaForTests = null;
            TouchFit.ResetForTests();
            try { dialog?.Close(); } catch { /* уже закрыто */ }
            owner.Close();
            UiShot.Pump();
        }
    }
}
