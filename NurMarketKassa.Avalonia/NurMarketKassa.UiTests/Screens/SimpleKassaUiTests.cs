using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels.Main;
using SkiaSharp;
using Xunit;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04 («Простая касса», отзывы клиентов): режим по умолчанию выключен и обычную кассу не меняет; на 1920×1080, 1366×768 и
/// 1024×768 ничего не налезает и не выходит за окно, цели не меньше 44; кнопки работают с выделенной строкой теми же командами; сканер и клавиши —
/// как раньше; из режима легко выйти. Окно кассы закрывается (прячется) без открытой смены. Снимки — NURMARKET_SIMPLE_DIR.</summary>
[Collection("UiScenarios")]
public sealed class SimpleKassaUiTests
{
    private static string Dir => Environment.GetEnvironmentVariable("NURMARKET_SIMPLE_DIR") is { Length: > 0 } s ? s : Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-simple");

    private static readonly (string Name, string Price, bool Weight)[] Goods =
    [
        ("Хлеб «Бородинский» нарезной", "45.00", false),
        ("Яблоки Голден", "120.00", true),
        ("Молоко 3,2 % 1 л", "89.00", false),
        ("Кока-Кола 1 л", "95.00", false),
        ("Стиральный порошок автомат «Альпийская свежесть» 3 кг", "12500.00", false),
        ("Шоколад молочный", "135.50", false),
        ("Вода питьевая 5 л", "70.00", false),
    ];

    private static string GoodsJson()
    {
        var items = Goods.Select((g, i) => new Dictionary<string, object?>
        {
            ["id"] = "simple-" + (i + 1),
            ["name"] = g.Name,
            ["barcode"] = (4710000000000 + i + 1).ToString(),
            ["price"] = g.Price,
            ["quantity"] = "500",
            ["is_weight"] = g.Weight,
            ["category"] = "Товары",
        });
        return JsonSerializer.Serialize(new Dictionary<string, object?> { ["count"] = Goods.Length, ["next"] = null, ["previous"] = null, ["results"] = items });
    }

    private sealed record Till(MainWindow Main, MainWindowViewModel Vm, UiSize Size)
    {
        public SimpleKassaView? View => Main.GetVisualDescendants().OfType<SimpleKassaView>().FirstOrDefault(v => v.IsEffectivelyVisible);
    }

    private static void SetShift(string? id)
    {
        PosApp.ActiveShiftId = id;
        TestHost.Services.GetRequiredService<IAppSession>().ActiveShiftId = id;
    }

    private static void Settle(Till till)
    {
        UiShot.Settle(8, 30);
        using (UiShot.Render(till.Main, till.Size)) { }
        UiShot.Settle(6, 30);
    }

    private static void ScanInClassic(Window main, string code)
    {
        var search = main.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && t.Name == "ProductSearchBox");
        UiDrive.Type(main, search, code);
        Thread.Sleep(400);
        main.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        main.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        UiShot.Settle(8, 40);
    }

    private static void Press(Window w, PhysicalKey key)
    {
        w.KeyPressQwerty(key, RawInputModifiers.None);
        w.KeyReleaseQwerty(key, RawInputModifiers.None);
        UiShot.Settle(6, 30);
    }

    /// <summary>Касса с чеком из нескольких строк; <paramref name="simple"/> — настройки «Простой кассы» (null — режим не включаем и настроек нет).
    /// Включается так же, как у кассира: тумблером карточки настроек.</summary>
    private static async Task WithTill(UiSize size, SimpleKassaSettings? simple, Func<Till, Task> body, AppLanguage language = AppLanguage.Russian, UiTheme theme = UiTheme.Light)
    {
        await TestHost.WarmAsync();
        TouchFit.Register();
        ScreenProfile.TouchForTests = false;
        var savedShift = PosApp.ActiveShiftId;
        var savedLayout = UserPreferences.Instance.MainLayoutMode;
        var savedSimple = UserPreferences.Instance.SimpleKassa;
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
        UiShot.Setup(theme, language);
        UserPreferences.Instance.SimpleKassa = null;
        UserPreferences.Instance.MainLayoutMode = KassaLayouts.Standard;
        var main = TestHost.Services.GetRequiredService<MainWindow>();
        UiRobot.Reset(main);
        using var guard = UiRobot.Guard();
        var till = new Till(main, (MainWindowViewModel)main.DataContext!, size);
        try
        {
            NurMarketKassa.AvaloniaHost.App.ApplyMainLayoutMode(KassaLayouts.Standard);
            using (UiShot.Render(main, size)) { }
            main.Activate();
            UiShot.Settle(10, 40);
            till.Vm.Basket.ClearTrainingReceipt();
            UiShot.Settle(4, 30);
            ScanInClassic(main, "3*4710000000001");
            ScanInClassic(main, "4710000000003");
            ScanInClassic(main, "2*4710000000004");
            ScanInClassic(main, "4710000000005");
            if (simple is not null)
            {
                simple.Enabled = false;
                UserPreferences.Instance.SimpleKassa = simple;
                new SimpleKassaSettingsCard().Toggle.IsChecked = true;
                Assert.True(UserPreferences.Instance.SimpleKassa!.Enabled, "тумблер настроек включает режим");
            }
            Settle(till);
            await body(till);
        }
        finally
        {
            SetShift(null); // окно кассы прячем без открытой смены — иначе прогон ждёт вопрос о незакрытой смене
            try { till.Vm.Basket.ClearTrainingReceipt(); } catch { /* чек теста не оставляем */ }
            UserPreferences.Instance.SimpleKassa = savedSimple;
            UserPreferences.Instance.MainLayoutMode = savedLayout;
            NurMarketKassa.AvaloniaHost.App.ApplyMainLayoutMode(KassaLayouts.Normalize(savedLayout));
            UiRobot.CloseAll();
            UiRobot.Main = null;
            main.Hide(); // не Close: после него тестовый хост Headless зависает
            UiShot.Pump();
            UiFake.Reset();
            await Task.Run(() => CatalogCacheService.SyncCatalogFullAsync());
            SetShift(savedShift);
            TouchFit.ResetForTests();
        }
    }

    private static void Save(Window window, string name, UiSize? size = null)
    {
        Directory.CreateDirectory(Dir);
        using var shot = UiShot.Render(window, size);
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        File.WriteAllBytes(Path.Combine(Dir, name + ".png"), data.ToArray());
    }

    private static string Label(Control c)
    {
        var text = Avalonia.Automation.AutomationProperties.GetName(c);
        if (string.IsNullOrWhiteSpace(text))
            text = string.IsNullOrWhiteSpace(c.Name) ? UiDrive.TextOf(c) : c.Name;
        return (text ?? "?").Replace('\n', ' ');
    }

    private static List<string> SmallTargets(Window window) =>
        window.GetVisualDescendants().OfType<Control>()
            .Where(c => c is Button or ToggleButton or TextBox or ComboBox && c.TemplatedParent is null && c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c.Bounds.Width > 0)
            .Where(c => (c.Bounds.Height < 43.5 && c.Bounds.Height >= (c is TextBox ? 14 : 24)) || (c is Button && c.Bounds.Width < 43.5 && c.Bounds.Width >= 24 && c.Bounds.Width <= c.Bounds.Height + 8))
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
                found.Add($"{a.Name} ({a.Rect}) ⨯ {b.Name} ({b.Rect}) — {inter.Width:0}×{inter.Height:0}");
            }
        return found;
    }

    private static Rect In(Control c, Window w) => new Rect(c.Bounds.Size).TransformToAABB(c.TransformToVisual(w)!.Value);

    private static void AssertClean(Till till, string where)
    {
        var small = SmallTargets(till.Main);
        Assert.True(small.Count == 0, $"{where}: цели нажатия меньше 44:\n  " + string.Join("\n  ", small));
        var overlaps = PartialOverlaps(till.Main);
        Assert.True(overlaps.Count == 0, $"{where}: налезающие элементы:\n  " + string.Join("\n  ", overlaps.Take(12)));
        var view = till.View!;
        foreach (var id in view.ButtonIds)
        {
            var key = view.KeyButton(id)!;
            var r = In(key, till.Main);
            Assert.True(r.Left >= -0.5 && r.Top >= 0 && r.Right <= till.Main.Bounds.Width + 0.5 && r.Bottom <= till.Main.Bounds.Height + 0.5,
                $"{where}: кнопка {id} выходит за окно: {r}, окно {till.Main.Bounds.Size}");
            // подпись помещается в кнопку целиком
            foreach (var text in key.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible))
            {
                var t = In(text, till.Main);
                Assert.True(r.Inflate(0.5).Contains(t.TopLeft) && r.Inflate(0.5).Contains(t.BottomRight), $"{where}: подпись «{text.Text}» выходит за кнопку {id}: {t} / {r}");
            }
        }
        // итог крупный на любом языке: длинная подпись не ужимает сумму
        var total = In(view.FindControl<TextBlock>("TotalValue")!, till.Main);
        Assert.True(total.Height >= 28, $"{where}: сумма «ИТОГО» ужата до {total.Height:0} точек по высоте");
        var clipped = TextClipChecker.Find(till.Main, "simple", where).Select(v => v.Detail).Where(d => d.Contains("SimpleKassaView")).ToList();
        Assert.True(clipped.Count == 0, $"{where}: обрезанный текст:\n  " + string.Join("\n  ", clipped.Take(10)));
    }

    // ───────────── выключено по умолчанию ─────────────

    [AvaloniaFact]
    public async Task OffByDefault_KassaAndHeaderMenuUnchanged()
    {
        await WithTill(new UiSize(1366, 768), null, till =>
        {
            Assert.Null(UserPreferences.Instance.SimpleKassa);
            Assert.Null(till.View);
            Assert.True(till.Main.FindControl<Grid>("MainContentGrid")!.IsVisible);
            var menu = (MenuFlyout)till.Main.FindControl<Button>("HeaderMoreButton")!.Flyout!;
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), i => i.IsVisible && (i.Header as string) is "Простая касса" or "Обычная касса");
            return Task.CompletedTask;
        });
    }

    // ───────────── вид на трёх экранах ─────────────

    private static SimpleKassaSettings Rich() => new()
    {
        ShowKeys = true,
        Panel =
        [
            new() { Kind = SimpleKassaPanelItem.ProductKind, Id = "simple-1", Title = "Хлеб" },
            new() { Kind = SimpleKassaPanelItem.ProductKind, Id = "simple-5", Title = "Порошок" },
            new() { Kind = SimpleKassaPanelItem.ActionKind, Id = SimpleKassaRules.History },
            new() { Kind = SimpleKassaPanelItem.ActionKind, Id = SimpleKassaRules.LastReceipt },
            new() { Kind = SimpleKassaPanelItem.ProductKind, Id = "нет-такого", Title = "Снятый с продажи товар" },
        ],
    };

    [AvaloniaTheory]
    [InlineData(1920, 1080, false, false)]
    [InlineData(1366, 768, false, false)]
    [InlineData(1024, 768, false, false)]
    [InlineData(1920, 1080, true, false)]
    [InlineData(1024, 768, true, false)]
    [InlineData(1024, 768, true, true)]
    public async Task Layout_NothingOverlapsOrClips_PagesToo(int w, int h, bool rich, bool kyrgyz)
    {
        var settings = rich ? Rich() : new SimpleKassaSettings();
        if (kyrgyz)
            settings.Buttons = SimpleKassaRules.DefaultButtons.Concat([SimpleKassaRules.Discount, SimpleKassaRules.PayDebt, SimpleKassaRules.Return, SimpleKassaRules.Cash]).ToList(); // 4 ряда
        var tag = $"{w}x{h}{(rich ? "-panel" : "")}{(kyrgyz ? "-ky" : "")}";
        await WithTill(new UiSize(w, h), settings, till =>
        {
            var view = till.View!;
            Assert.NotNull(view);
            Assert.False(till.Main.FindControl<Grid>("MainContentGrid")!.IsVisible);
            TouchFit.Walk(till.Main);
            Settle(till);
            Save(till.Main, "simple-" + tag, till.Size);
            AssertClean(till, tag);

            var pay = view.KeyButton(SimpleKassaRules.Pay)!;
            Assert.Same(till.Vm.Basket.PayCommand, pay.Command);
            Assert.All(view.ButtonIds, id => Assert.True(view.KeyButton(id)!.Bounds.Height >= 44));
            var list = view.FindControl<ListBox>("LinesList")!;
            Assert.True(list.Bounds.Height >= 140, $"{tag}: под чек осталось {list.Bounds.Height:0} точек — видно меньше трёх строк");
            Assert.Equal(rich, view.FindControl<Border>("PanelCard")!.IsVisible);

            foreach (var page in new[] { SimpleKassaRules.Quick, SimpleKassaRules.Edit, SimpleKassaRules.More })
            {
                UiDrive.Click(till.Main, view.KeyButton(page)!);
                Settle(till);
                Assert.Equal(page, view.OpenedPage);
                TouchFit.Walk(till.Main);
                Settle(till);
                Save(till.Main, $"simple-{tag}-{page}", till.Size);
                AssertClean(till, $"{tag} {page}");
                Press(till.Main, PhysicalKey.Escape);
                Assert.Null(view.OpenedPage);
            }
            return Task.CompletedTask;
        }, kyrgyz ? AppLanguage.Kyrgyz : AppLanguage.Russian);
    }

    // ───────────── кнопки, клавиши, сканер, выход ─────────────

    [AvaloniaFact]
    public async Task ButtonsAndKeys_WorkWithSelectedLine_ScannerStillWorks_ExitReturnsClassic()
    {
        await WithTill(new UiSize(1366, 768), new SimpleKassaSettings(), till =>
        {
            var view = till.View!;
            var basket = till.Vm.Basket;
            Assert.Equal(4, basket.Lines.Count);
            Assert.Same(basket.Lines[0], view.SelectedLine);

            // стрелкой вниз — следующая строка; «+» и Num + прибавляют именно ей
            Press(till.Main, PhysicalKey.ArrowDown);
            Assert.Same(basket.Lines[1], view.SelectedLine);
            var id = view.SelectedLine!.ItemId;
            double Quantity() => basket.Lines.First(l => l.ItemId == id).Quantity;
            var before = Quantity();
            UiDrive.Click(till.Main, view.KeyButton(SimpleKassaRules.Plus)!);
            Settle(till);
            Assert.Equal(before + 1, Quantity());
            Assert.Equal(id, view.SelectedLine!.ItemId);
            Press(till.Main, PhysicalKey.NumPadAdd);
            Assert.Equal(before + 2, Quantity());
            UiDrive.Click(till.Main, view.KeyButton(SimpleKassaRules.Minus)!);
            Settle(till);
            Assert.Equal(before + 1, Quantity());

            // клавиши кнопок: F2 — быстрые товары, F8 — «Доп. функции», Esc — назад к чеку
            Press(till.Main, PhysicalKey.F2);
            Assert.Equal(SimpleKassaView.QuickPage, view.OpenedPage);
            Press(till.Main, PhysicalKey.F8);
            Assert.Equal(SimpleKassaView.MorePage, view.OpenedPage);
            Press(till.Main, PhysicalKey.Escape);
            Assert.Null(view.OpenedPage);

            // сканер — как в обычной кассе, фокус никуда ставить не нужно
            var count = basket.Lines.Count;
            using (var clock = new VirtualKeyClock())
            {
                foreach (var digit in "4710000000006")
                {
                    clock.Tick();
                    var key = PhysicalKey.Digit0 + (digit - '0');
                    till.Main.KeyPressQwerty(key, RawInputModifiers.None);
                    till.Main.KeyReleaseQwerty(key, RawInputModifiers.None);
                }
                clock.Tick();
                Press(till.Main, PhysicalKey.Enter);
                Settle(till);
            }
            Assert.Equal(count + 1, basket.Lines.Count);
            Assert.Same(basket.Lines[0], view.SelectedLine); // выделен только что пробитый

            // «Удалить» — двумя нажатиями: первое только спрашивает
            var delete = view.KeyButton(SimpleKassaRules.Delete)!;
            UiDrive.Click(till.Main, delete);
            Settle(till);
            Assert.Equal(count + 1, basket.Lines.Count);
            Assert.Contains("Удалить?", string.Join(" ", delete.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)));

            // выход — кнопкой вверху; возвращается «Классика», в «⋯» появляется пункт для обратного включения
            UiDrive.Click(till.Main, view.FindControl<Button>("ExitButton")!);
            Settle(till);
            Assert.False(UserPreferences.Instance.SimpleKassa!.Enabled);
            Assert.Null(till.View);
            Assert.True(till.Main.FindControl<Grid>("MainContentGrid")!.IsVisible);
            Assert.Equal(KassaLayouts.Standard, UserPreferences.Instance.MainLayoutMode);
            var menu = (MenuFlyout)till.Main.FindControl<Button>("HeaderMoreButton")!.Flyout!;
            Assert.Contains(menu.Items.OfType<MenuItem>(), i => i.IsVisible && (i.Header as string) == "Простая касса");

            // выбор вида кассы тоже выключает режим
            new SimpleKassaSettingsCard().Toggle.IsChecked = true;
            Settle(till);
            Assert.NotNull(till.View);
            NurMarketKassa.AvaloniaHost.App.ApplyMainLayoutMode(KassaLayouts.Standard);
            Settle(till);
            Assert.False(UserPreferences.Instance.SimpleKassa!.Enabled);
            Assert.Null(till.View);
            return Task.CompletedTask;
        });
    }

    // ───────────── скрытые разделы не получают обходной кнопки ─────────────

    [AvaloniaFact]
    public async Task HiddenSection_HasNoButtonAnywhere()
    {
        var wasHidden = SectionVisibility.IsHidden("kassa.return");
        try
        {
            SectionVisibility.Set("kassa.return", true);
            var settings = new SimpleKassaSettings
            {
                Buttons = [SimpleKassaRules.Return, SimpleKassaRules.More, SimpleKassaRules.Pay],
                Keys = new() { [SimpleKassaRules.Return] = "F9" },
                Panel = [new() { Kind = SimpleKassaPanelItem.ActionKind, Id = SimpleKassaRules.Return }],
            };
            await WithTill(new UiSize(1366, 768), settings, till =>
            {
                var view = till.View!;
                till.Vm.SideMenu.RefreshEntitlements();
                view.Rebuild();
                Settle(till);
                Assert.Equal([SimpleKassaRules.More, SimpleKassaRules.Pay], view.ButtonIds);
                Assert.False(view.FindControl<Border>("PanelCard")!.IsVisible);
                UiDrive.Click(till.Main, view.KeyButton(SimpleKassaRules.More)!);
                Settle(till);
                Assert.DoesNotContain(view.GetVisualDescendants().OfType<Button>(), b => b.Tag as string == SimpleKassaRules.Return);
                Press(till.Main, PhysicalKey.F9);
                Assert.DoesNotContain(UiRobot.Opened, x => x.IsVisible);
                return Task.CompletedTask;
            });
        }
        finally
        {
            SectionVisibility.Set("kassa.return", wasHidden);
        }
    }

    /// <summary>2026-12-04 (живая проверка): клавиша кнопки занята группой быстрых товаров (группа важнее) — настройка об этом предупреждает.</summary>
    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task SetupWindow_WarnsWhenKeyIsTakenByProductGroup(AppLanguage language)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, language);
        var saved = UserPreferences.Instance.SimpleKassa;
        UserPreferences.Instance.SimpleKassa = new SimpleKassaSettings { Keys = new() { [SimpleKassaRules.Quantity] = "F2" } };
        ModalShell.WorkingAreaForTests = new Size(1024, 728);
        try
        {
            foreach (var taken in new[] { true, false })
            {
                var window = new SimpleKassaSetupWindow(728, key => taken && key == "F2");
                try
                {
                    using var _ = UiShot.Render(window);
                    UiShot.Settle(8, 30);
                    var warnings = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name == "GroupKeyWarning" && t.IsEffectivelyVisible).ToList();
                    if (!taken)
                    {
                        Assert.Empty(warnings);
                        continue;
                    }
                    var warning = Assert.Single(warnings);
                    Assert.Contains("F2", warning.Text);
                    Assert.Contains(SimpleKassaActions.Title(SimpleKassaRules.Quantity), warning.Text);
                    Save(window, $"simple-setup-groupkey-{language}");
                    var overlaps = PartialOverlaps(window);
                    Assert.True(overlaps.Count == 0, "налезающие элементы:\n  " + string.Join("\n  ", overlaps.Take(12)));
                }
                finally
                {
                    window.Close();
                    UiShot.Pump();
                }
            }
        }
        finally
        {
            ModalShell.WorkingAreaForTests = null;
            UserPreferences.Instance.SimpleKassa = saved;
        }
    }

    // ───────────── 2026-12-04, живая проверка: «Универсальный товар» и подписи «Моей панели» ─────────────

    [AvaloniaFact]
    public async Task CustomItem_BecomesSelected_ButtonsActOnIt()
    {
        await WithTill(new UiSize(1366, 768), new SimpleKassaSettings(), till =>
        {
            var view = till.View!;
            var basket = till.Vm.Basket;
            Press(till.Main, PhysicalKey.ArrowDown); // выделена старая строка
            var old = view.SelectedLine!.ItemId;
            var oldQuantity = view.SelectedLine!.Quantity;

            Assert.True(basket.AddCustomItem("Пакет-майка", 5, 1, false));
            Settle(till);
            var added = view.SelectedLine!;
            Assert.Equal("Пакет-майка", added.Title.Trim());
            Assert.NotEqual(old, added.ItemId);

            UiDrive.Click(till.Main, view.KeyButton(SimpleKassaRules.Plus)!);
            Settle(till);
            Assert.Equal(added.ItemId, view.SelectedLine!.ItemId);
            Assert.Equal(2, view.SelectedLine!.Quantity);
            Assert.Equal(oldQuantity, basket.Lines.First(l => l.ItemId == old).Quantity);
            UiDrive.Click(till.Main, view.KeyButton(SimpleKassaRules.Minus)!);
            Settle(till);
            Assert.Equal(1, view.SelectedLine!.Quantity);

            // вторая такая же услуга — отдельная строка, выделяется она
            Assert.True(basket.AddCustomItem("Пакет-майка", 5, 1, false));
            Settle(till);
            Assert.NotEqual(added.ItemId, view.SelectedLine!.ItemId);
            return Task.CompletedTask;
        });
    }

    [AvaloniaTheory]
    [InlineData(1920, 1080, AppLanguage.Russian)]
    [InlineData(1366, 768, AppLanguage.Russian)]
    [InlineData(1024, 768, AppLanguage.Russian)]
    [InlineData(1920, 1080, AppLanguage.Kyrgyz)]
    [InlineData(1024, 768, AppLanguage.Uzbek)]
    public async Task Panel_ActionCaptions_ShownInFull(int w, int h, AppLanguage language)
    {
        var settings = new SimpleKassaSettings
        {
            Panel = new[]
                {
                    SimpleKassaRules.Quick, SimpleKassaRules.Edit, SimpleKassaRules.More, SimpleKassaRules.Universal, SimpleKassaRules.Discount,
                    SimpleKassaRules.DeferredList, SimpleKassaRules.LastReceipt, SimpleKassaRules.NewReceipt, SimpleKassaRules.ClearReceipt,
                }
                .Select(id => new SimpleKassaPanelItem { Kind = SimpleKassaPanelItem.ActionKind, Id = id }).ToList(),
        };
        await WithTill(new UiSize(w, h), settings, till =>
        {
            var view = till.View!;
            var panel = view.FindControl<UniformGrid>("PanelGrid")!;
            Save(till.Main, $"simple-panel-{w}x{h}-{language}", till.Size);
            var bad = new List<string>();
            foreach (var button in panel.Children.OfType<Button>())
            foreach (var text in button.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible))
            {
                var layout = text.TextLayout;
                var shown = layout.TextLines.Sum(l => l.Length - l.NewLineLength);
                var collapsed = layout.TextLines.Any(l => l.HasCollapsed);
                if (collapsed || shown < (text.Text?.Length ?? 0) || layout.Height > text.Bounds.Height + 0.5)
                    bad.Add($"«{text.Text}»: строк {layout.TextLines.Count}, текст {layout.Height:0.#}, поле {text.Bounds.Width:0.#}×{text.Bounds.Height:0.#}, желаемое {text.DesiredSize}, обрезано={collapsed}");
            }
            // слово не рвётся посередине («Универсальны | й товар»)
            foreach (var text in panel.Children.OfType<Button>().Select(b => b.Content).OfType<TextBlock>())
            foreach (var line in text.TextLayout.TextLines)
            {
                var end = line.FirstTextSourceIndex + line.Length;
                if (end > 0 && end < text.Text!.Length && !char.IsWhiteSpace(text.Text[end - 1]) && !char.IsWhiteSpace(text.Text[end]) && text.Text[end - 1] != '-')
                    bad.Add($"«{text.Text}»: слово разорвано после {end} знаков, шрифт {text.FontSize}, поле {text.Bounds.Width:0.#}");
            }
            Assert.True(bad.Count == 0, "подписи «Моей панели» не помещаются:\n  " + string.Join("\n  ", bad));
            return Task.CompletedTask;
        }, language);
    }

    // ───────────── 2026-12-13: кнопка камеры-сканера в «Простой кассе» ─────────────

    [AvaloniaTheory]
    [InlineData(1366, 768, AppLanguage.Russian, UiTheme.Light)]
    [InlineData(1024, 768, AppLanguage.Russian, UiTheme.Light)]
    [InlineData(1024, 768, AppLanguage.Kyrgyz, UiTheme.Touch)]
    [InlineData(1024, 768, AppLanguage.Uzbek, UiTheme.Light)]
    public async Task CameraButton_InCodeFieldAndQuickSearch_NotOverlapping_AndScansIntoReceipt(int w, int h, AppLanguage language, UiTheme theme)
    {
        var mode = UserPreferences.Instance.CameraScanButtonMode;
        var scanner = CameraScan.Scanner;
        UserPreferences.Instance.CameraScanButtonMode = 1; // «Всегда»: проверка не зависит от камеры в этом компьютере
        CameraScan.Scanner = () => Task.FromResult<string?>(null); // кнопка видна только при установленном сканере камеры
        CameraScanUi.Instance.SetPresentForTests(true);
        CameraScanUi.Instance.Refresh();
        try
        {
            await WithTill(new UiSize(w, h), new SimpleKassaSettings(), till =>
            {
                var view = till.View!;
                var basket = till.Vm.Basket;
                TouchFit.Walk(till.Main);
                Settle(till);
                var top = view.GetVisualDescendants().OfType<CameraScanButton>().First(b => b.Name == "CodeCameraButton"); // имя задано кодом — вне области имён разметки
                Assert.True(top.IsEffectivelyVisible && top.Bounds.Width >= 43.5 && top.Bounds.Height >= 43.5, $"кнопка камеры у поля кода видна и не мельче 44: {top.Bounds}");
                var field = view.FindControl<Border>("CodeField")!;
                Assert.False(In(top, till.Main).Intersects(In(field, till.Main).Deflate(1)), "кнопка камеры не налезает на поле кода");
                Assert.False(In(top, till.Main).Intersects(In(view.FindControl<Button>("ExitButton")!, till.Main).Deflate(1)), "кнопка камеры не налезает на «Обычная касса»");
                AssertClean(till, $"{w}x{h} camera top");

                // код с камеры уходит в чек, как скан сканера
                CameraScan.Scanner = () => Task.FromResult<string?>("4710000000007");
                var before = basket.Lines.Count;
                top.RunCameraAsync().GetAwaiter().GetResult();
                Assert.True(UiRobot.WaitFor(() => basket.Lines.Count == before + 1, 6000), "код с камеры добавил товар в чек");
                Settle(till);

                // страница «Быстрые товары»: камера внутри поля поиска
                UiDrive.Click(till.Main, view.KeyButton(SimpleKassaRules.Quick)!);
                Settle(till);
                var search = till.Main.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && t.Name == "ProductSearchBox");
                var inSearch = search.GetVisualDescendants().OfType<CameraScanButton>().FirstOrDefault(b => b.Name == "SearchCameraButton");
                Assert.NotNull(inSearch);
                Assert.True(inSearch!.IsEffectivelyVisible && inSearch.Bounds.Width >= 43.5, $"камера в поиске видна: {inSearch.Bounds}");
                AssertClean(till, $"{w}x{h} camera quick");
                Press(till.Main, PhysicalKey.Escape);
                return Task.CompletedTask;
            }, language, theme);
        }
        finally
        {
            UserPreferences.Instance.CameraScanButtonMode = mode;
            CameraScan.Scanner = scanner;
            CameraScanUi.Instance.SetPresentForTests(true);
        }
    }

    // ───────────── окно настройки кнопок ─────────────

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    public async Task SetupWindow_Fits1024x768_NoOverlap_SavesOrder(AppLanguage language)
    {
        await TestHost.WarmAsync();
        TouchFit.Register();
        TouchFit.ForcedForTests = true;
        UiShot.Setup(UiTheme.Light, language);
        var saved = UserPreferences.Instance.SimpleKassa;
        UserPreferences.Instance.SimpleKassa = Rich();
        ModalShell.WorkingAreaForTests = new Size(1024, 728);
        var owner = new Window { Width = 1024, Height = 728 };
        owner.Show();
        UiShot.Pump();
        var window = new SimpleKassaSetupWindow(728);
        try
        {
            window.Show(owner);
            UiShot.Settle(10, 40);
            TouchFit.Walk(window);
            UiShot.Settle(6, 40);
            Save(window, $"simple-setup-1024x768-{language}");
            Assert.True(window.Bounds.Height <= 729, $"окно настройки выше экрана: {window.Bounds.Height}");
            var small = SmallTargets(window);
            Assert.True(small.Count == 0, "цели нажатия меньше 44:\n  " + string.Join("\n  ", small));
            var overlaps = PartialOverlaps(window);
            Assert.True(overlaps.Count == 0, "налезающие элементы:\n  " + string.Join("\n  ", overlaps.Take(12)));
            foreach (var b in window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("modal-primary") || b.Classes.Contains("modal-cancel")))
                Assert.True(In(b, window).Bottom <= window.Bounds.Height + 0.5, "кнопки подвала видны");

            if (language == AppLanguage.Russian)
            {
                var up = window.GetVisualDescendants().OfType<Button>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Выше: Количество");
                up.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                UiShot.Settle(4, 30);
                var save = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("modal-primary"));
                save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                UiShot.Settle(4, 30);
                var buttons = UserPreferences.Instance.SimpleKassa!.Buttons!;
                Assert.Equal([SimpleKassaRules.Quantity, SimpleKassaRules.Quick], buttons.Take(2));
                Assert.False(UserPreferences.Instance.SimpleKassa.Enabled, "сохранение настройки кнопок режим не включает");
            }
        }
        finally
        {
            ModalShell.WorkingAreaForTests = null;
            TouchFit.ResetForTests();
            try { window.Close(); } catch { /* уже закрыто */ }
            owner.Close();
            UserPreferences.Instance.SimpleKassa = saved;
            UiShot.Pump();
        }
    }
}
