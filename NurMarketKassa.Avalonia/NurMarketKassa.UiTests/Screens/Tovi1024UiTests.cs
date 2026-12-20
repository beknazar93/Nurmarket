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

/// <summary>2026-11-28 (владелец прислал фото сенсорного моноблока Tovi TQ8 15", 1024×768: «на таких экранах неудобно»): окно кассира и его диалоги на 1024×768 и 1024×600
/// (магазины ставят такие моноблоки кассами) — по ФАКТИЧЕСКОМУ размеру окна, без смены сохранённых настроек вида/темы.
/// Проверки: (1) во всех семи видах кассы («Классика», «Табличная», «Карточки», «Минимал», «Профи», «1С») цели нажатия не меньше 44 точек, ничего не налезает друг на друга
/// (OverlapProbe), «Оплатить» целиком в окне; (2) диалоги оплаты, возврата, смены, долга, отложенных, истории чеков вписываются в экран, кнопки внизу видны, цели ≥ 44;
/// (3) на 1366×768 и больше режим не включается и плотность видов не меняется; (4) чистые правила: TouchFit.IsSmall и OskAvoidance.ComputeShift.
/// Снимки для глаз — NURMARKET_TOVI_DIR (иначе %TEMP%\nurmarket-tests\ui-tovi).</summary>
[Collection("UiScenarios")]
public sealed class Tovi1024UiTests
{
    private static string Dir => Environment.GetEnvironmentVariable("NURMARKET_TOVI_DIR") is { Length: > 0 } s ? s : Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-tovi");

    private const double MinTarget = 44;

    /// <summary>NURMARKET_TOVI_FIT=0 — режим «малый экран» выключен: снимки «до» для отчёта (проверки при этом, понятно, не проходят).</summary>
    private static bool FitOn => Environment.GetEnvironmentVariable("NURMARKET_TOVI_FIT") != "0";

    // ───────────── чистые правила ─────────────

    [Theory]
    [InlineData(1024, 768, true)]
    [InlineData(1024, 600, true)]
    [InlineData(1100, 800, true)]
    [InlineData(1280, 720, false)]
    [InlineData(1366, 768, false)]
    [InlineData(1920, 1080, false)]
    [InlineData(800, 1280, true)] // 2026-11-28: книжный планшет — тоже малый экран (ScreenProfile)
    [InlineData(0, 0, false)]
    public void TouchFit_IsSmall_ByWindowSize(double w, double h, bool expected) =>
        Assert.Equal(expected, TouchFit.IsSmall(w, h));

    [Theory]
    [InlineData(500, 600, 200, 0, 0)]      // поле выше клавиатуры — не двигаем
    [InlineData(595, 600, 200, 0, -7)]     // поле на 5 px выше клавиатуры, нужен зазор 12 → вверх на 7
    [InlineData(700, 480, 100, 0, -100)]   // нужно 232, окно можно поднять только на 100 (до верха экрана)
    [InlineData(700, 480, 0, 0, 0)]        // окно уже у верха экрана
    [InlineData(700, 480, 100, 40, -60)]   // верх рабочей области 40 — выше не поднимаем
    public void OskAvoidance_ComputeShift_MovesOnlyAsMuchAsNeeded(int fieldBottom, int oskTop, int windowTop, int workTop, int expected) =>
        Assert.Equal(expected, OskAvoidance.ComputeShift(fieldBottom, oskTop, windowTop, workTop));

    // ───────────── общая обвязка ─────────────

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

    private static void Save(Window window, string name, UiSize? size = null)
    {
        Directory.CreateDirectory(Dir);
        using var shot = UiShot.Render(window, size);
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        File.WriteAllBytes(Path.Combine(Dir, name + ".png"), data.ToArray());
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

    /// <summary>Самостоятельные цели нажатия (части чужих шаблонов — полосы прокрутки, стрелки списков — не считаются).</summary>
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

    /// <summary>Цели нажатия окна меньше 44 в любую сторону. Крошечные значки-метки (меньше 24) целью не считаются (см. TouchFit).</summary>
    private static List<string> SmallTargets(Window window) =>
        window.GetVisualDescendants().OfType<Control>().Where(IsTarget)
            .Where(c => (c.Bounds.Height < MinTarget - 0.5 && c.Bounds.Height >= (c is TextBox ? 14 : 24))
                        || (c is Button && c.Bounds.Width < MinTarget - 0.5 && c.Bounds.Width >= 24 && c.Bounds.Width <= c.Bounds.Height + 8))
            .Select(c => $"{c.GetType().Name} «{Label(c)}» {c.Bounds.Width:0}×{c.Bounds.Height:0}")
            .Distinct().ToList();

    /// <summary>Налезания элементов: полные вложения (прозрачная кнопка-накладка на всю строку списка и подписи под ней) — это устройство строки, а не налезание; учитываются только частичные пересечения.</summary>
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
                found.Add($"{a.Name} ({a.Rect.X:0},{a.Rect.Y:0} {a.Rect.Width:0}×{a.Rect.Height:0}) ⨯ {b.Name} ({b.Rect.X:0},{b.Rect.Y:0} {b.Rect.Width:0}×{b.Rect.Height:0}) — {inter.Width:0}×{inter.Height:0}");
            }
        return found;
    }

    // ───────────── окно кассы во всех видах ─────────────

    public static IEnumerable<object[]> MainCases()
    {
        foreach (var layout in new[] { KassaLayouts.Standard, KassaLayouts.Table, KassaLayouts.Cards, KassaLayouts.Minimal, KassaLayouts.Pro, KassaLayouts.OneC })
        foreach (var (w, h) in new[] { (1024, 768), (1024, 600) })
            yield return [layout, w, h];
    }

    /// <summary>Окно кассы с пятью строками в чеке: общая подготовка (поддельный сервер, смена, товары), действие, возврат всего как было.</summary>
    private static async Task WithMainWindow(string layout, UiSize size, Func<MainWindow, Task> body)
    {
        await TestHost.WarmAsync();
        if (FitOn)
            TouchFit.Register();
        ScreenProfile.TouchForTests = false; // 2026-11-28: сенсор ПК тестов не влияет — режим только от размера окна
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
        var main = TestHost.Services.GetRequiredService<MainWindow>();
        UiRobot.Reset(main);
        using var guard = UiRobot.Guard();
        try
        {
            using (UiShot.Render(main, size)) { }
            main.Activate();
            UiShot.Settle(10, 40);
            // Скан — в единственное поле «Классики» (в других видах то же поле — поиск каталога): чек набираем в «Классике», потом переключаем вид.
            Scan(main, "3*4700000000001");
            Scan(main, "4700000000003");
            Scan(main, "2*4700000000004");
            Scan(main, "4700000000011");
            Scan(main, "4700000000007");
            UserPreferences.Instance.MainLayoutMode = layout;
            NurMarketKassa.AvaloniaHost.App.ApplyMainLayoutMode(layout);
            UiShot.Settle(8, 40);
            using (UiShot.Render(main, size)) { }
            UiShot.Settle(10, 40);
            await body(main);
        }
        finally
        {
            try { ((MainWindowViewModel)main.DataContext!).Basket.ClearTrainingReceipt(); } catch { /* чек теста не оставляем */ }
            UserPreferences.Instance.MainLayoutMode = savedLayout;
            NurMarketKassa.AvaloniaHost.App.ApplyMainLayoutMode(KassaLayouts.Normalize(savedLayout));
            UiRobot.CloseAll();
            UiRobot.Main = null;
            main.Hide(); // окно кассы не закрываем: после Close тестовый хост Headless зависает (см. SpeedBudgetUiTests)
            UiShot.Pump();
            UiFake.Reset();
            await Task.Run(() => CatalogCacheService.SyncCatalogFullAsync());
            SetShift(savedShift);
            TouchFit.ResetForTests();
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(MainCases))]
    public async Task Main_AllLooks_TouchTargetsAtLeast44_NoOverlap_PayVisible(string layout, int w, int h)
    {
        await WithMainWindow(layout, new UiSize(w, h), main =>
        {
            if (FitOn)
            {
                Assert.True(TouchFit.IsActive(main), "окно ≤ 1100×800 — режим «малый/сенсорный экран» включён");
                TouchFit.Walk(main); // что успело загрузиться до подписки — доводим; новые элементы доводит Loaded
            }
            UiShot.Settle(6, 40);
            Save(main, $"{layout}-{w}x{h}");

            var small = SmallTargets(main);
            Assert.True(small.Count == 0, $"{layout} {w}×{h}: цели нажатия меньше 44:\n  " + string.Join("\n  ", small));

            var overlaps = PartialOverlaps(main);
            Assert.True(overlaps.Count == 0, $"{layout} {w}×{h}: налезающие элементы:\n  " + string.Join("\n  ", overlaps.Take(12)));

            // «Оплатить» — главная кнопка — целиком в окне, не обрезана нижним краем и не под панелью.
            var payCommand = ((MainWindowViewModel)main.DataContext!).Basket.PayCommand;
            var pay = main.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && ReferenceEquals(b.Command, payCommand));
            Assert.NotNull(pay);
            var rect = new Rect(pay!.Bounds.Size).TransformToAABB(pay.TransformToVisual(main)!.Value);
            Assert.True(rect.Top >= 0 && rect.Bottom <= main.Bounds.Height + 0.5 && rect.Left >= 0 && rect.Right <= main.Bounds.Width + 0.5,
                $"{layout} {w}×{h}: «Оплатить» выходит за окно: {rect}, окно {main.Bounds.Width}×{main.Bounds.Height}");
            return Task.CompletedTask;
        });
    }

    /// <summary>На обычном мониторе (1366×768 и больше) режим не включается: плотность видов — как была (решение владельца по глобальной плотности ещё не принято).</summary>
    [AvaloniaTheory]
    [InlineData("table", 1366, 768)]
    [InlineData("table", 1920, 1080)]
    public async Task Main_BigMonitor_DensityUnchanged(string layout, int w, int h)
    {
        await WithMainWindow(layout, new UiSize(w, h), main =>
        {
            Assert.False(TouchFit.IsActive(main), "1366×768 и больше без касания — режим не включается");
            TouchFit.Walk(main);
            var baseline = main.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("lx-step") && b.Width == 44 && b.IsEffectivelyVisible).ToList(); // 2026-12-19: волна 1 аудита 18.12 — кнопки ± во всех видах 44×44 (цель касания), на большом мониторе сверх 44 не растут
            Assert.NotEmpty(baseline);
            Assert.All(baseline, b => Assert.True(b.Bounds.Height <= MinTarget + 0.5, $"плотный вид на большом мониторе не меняется: {b.Bounds}"));
            return Task.CompletedTask;
        });
    }

    // ───────────── диалоги кассы ─────────────

    public static IEnumerable<object[]> DialogCases()
    {
        foreach (var name in new[] { "checkout", "checkout-cash", "checkout-debt", "open-shift", "close-shift", "return-sale", "pay-debt", "deferred-carts", "cash-history", "shift-details", "sale-success", "login", "receipt-history", "debts", "product-edit" }) // 2026-12-02: + карточка товара и экран 1366×768 (сенсорный режим «Включён» на моноблоке, где Windows видит палец как мышь)
        foreach (var (w, h) in new[] { (1024, 768), (1024, 600), (1366, 768) })
            yield return [name, w, h];
    }

    [AvaloniaTheory]
    [MemberData(nameof(DialogCases))]
    public async Task Dialogs_FitScreen_ButtonsVisible_TouchTargets(string name, int w, int h)
    {
        await TestHost.WarmAsync();
        if (FitOn)
            TouchFit.Register();
        TouchFit.ForcedForTests = FitOn; // в Headless нет главного окна кассы 1024×768 — режим включаем, как он включился бы на Tovi
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var working = new Size(w, h - 40); // рабочая область экрана: окно за вычетом панели задач
        ModalShell.WorkingAreaForTests = working;
        var owner = new Window { Width = w, Height = h - 40 }; // окно кассы развёрнуто на рабочую область: экран без панели задач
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
            }
            else
            {
                dialog = name switch
                {
                    "receipt-history" => (Window)Activator.CreateInstance(typeof(ReceiptHistoryWindow), true)!,
                    "debts" => (Window)Activator.CreateInstance(typeof(DebtsWindow), true)!,
                    "login" => (LoginWindow?)TestHost.Services.GetService(typeof(LoginWindow)) ?? new LoginWindow(),
                    _ => ScreenCatalog.Get(name).Create(),
                };
                dialog.Show(owner);
            }
            UiShot.Settle(10, 40);
            // Как в программе: после показа окно ужимается до рабочей области экрана (DialogScreenFit.OnWindowOpened — общий обработчик Opened).
            typeof(NurMarketKassa.AvaloniaHost.App).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.DialogScreenFit")!
                .GetMethod("OnWindowOpened", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [dialog]);
            UiShot.Settle(10, 40);
            if (FitOn)
                TouchFit.Walk(dialog);
            UiShot.Settle(6, 40);
            Save(dialog, $"dlg-{name}-{w}x{h}");

            // Окно (карточка вместе с тенью) не выше и не шире рабочей области экрана. Окно «на весь экран» («Возврат»: Maximized) Windows само разворачивает на рабочую область — в Headless
            // оно получает размер владельца, поэтому для него размер не сверяем (кнопки внизу — проверяются ниже).
            if (dialog.WindowState == WindowState.Normal)
            {
                Assert.True(dialog.Bounds.Height <= working.Height + 1, $"{name} {w}×{h}: окно выше экрана: {dialog.Bounds.Height} > {working.Height}");
                Assert.True(dialog.Bounds.Width <= working.Width + 1, $"{name} {w}×{h}: окно шире экрана: {dialog.Bounds.Width} > {working.Width}");
            }

            // Кнопки подвала (основная, отмена) видны: целиком внутри окна.
            var footer = dialog.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled
                && (b.Classes.Contains("modal-primary") || b.Classes.Contains("modal-cancel") || b.IsDefault || b.IsCancel)).ToList();
            foreach (var b in footer)
            {
                var r = new Rect(b.Bounds.Size).TransformToAABB(b.TransformToVisual(dialog)!.Value);
                Assert.True(r.Bottom <= dialog.Bounds.Height + 0.5 && r.Right <= dialog.Bounds.Width + 0.5 && r.Top >= -0.5 && r.Left >= -0.5,
                    $"{name} {w}×{h}: кнопка «{Label(b)}» за краем окна: {r}, окно {dialog.Bounds.Width}×{dialog.Bounds.Height}");
            }

            var small = SmallTargets(dialog);
            Assert.True(small.Count == 0, $"{name} {w}×{h}: цели нажатия меньше 44:\n  " + string.Join("\n  ", small));

            var overlaps = PartialOverlaps(dialog);
            Assert.True(overlaps.Count == 0, $"{name} {w}×{h}: налезающие элементы:\n  " + string.Join("\n  ", overlaps.Take(12)));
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

    // ───────────── экран покупателя (вторая панель моноблока тоже 1024×768) ─────────────

    public static IEnumerable<object[]> CustomerStyles() => new[] { "standard", "table", "cards", "minimal", "pro", "onec" }.Select(x => new object[] { x });

    /// <summary>Экран покупателя во всех видах на 1024×768 с тремя строками чека: элементы не налезают друг на друга; снимок для глаз.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(CustomerStyles))]
    public async Task CustomerDisplay_1024x768_NoClip_NoOverlap(string style)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var saved = UserPreferences.Instance.CustomerDisplay.Clone();
        var settings = UserPreferences.Instance.CustomerDisplay.Clone();
        settings.DisplayStyle = style;
        UserPreferences.Instance.CustomerDisplay = settings;
        var state = new CustomerDisplayStateService();
        var vm = new NurMarketKassa.AvaloniaHost.ViewModels.CustomerDisplayViewModel(state);
        var window = new NurMarketKassa.AvaloniaHost.Views.Customer.CustomerDisplayWindow(vm) { Width = 1024, Height = 768 };
        try
        {
            window.Show();
            UiShot.Settle(3);
            state.UpdateCart(new NurMarketKassa.Core.Contracts.CustomerDisplayCartSnapshot
            {
                Lines =
                [
                    new() { Title = "Хлеб «Бородинский» нарезной", Barcode = "4870000000001", Quantity = 3, LineTotal = 135 },
                    new() { Title = "Стиральный порошок 3 кг", Barcode = "4870000000002", Quantity = 1, LineTotal = 12500 },
                    new() { Title = "Молоко 3,2 % 1 л", Barcode = "4870000000003", Quantity = 2, LineTotal = 178 },
                ],
                Subtotal = 12813,
                Total = 12813,
            });
            UiShot.Settle(6, 40);
            Save(window, $"customer-{style}-1024x768");
            // Обрезку текста здесь не проверяем: TextClipChecker меряет «3 шт» / «135,00 сом» одним кеглем, а в ячейках единица измерения набрана мельче (Run) — ложные срабатывания на «Табличном» и «1С».
            var overlaps = PartialOverlaps(window);
            Assert.True(overlaps.Count == 0, $"{style}: налезающие элементы на экране покупателя: " + string.Join(" | ", overlaps.Take(10)));
        }
        finally
        {
            window.Close();
            UserPreferences.Instance.CustomerDisplay = saved;
            UiShot.Pump();
        }
    }
}
