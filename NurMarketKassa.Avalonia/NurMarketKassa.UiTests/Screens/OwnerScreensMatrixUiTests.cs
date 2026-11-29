using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-29, адаптация экранов, часть 2 — программа владельца (вопрос владельца «а квадратные как?»). Матрица «ключевые экраны владельца × размеры окна»:
/// 1024×768 (15" 4:3), 1280×1024 (17" 5:4), 1280×960, 768×1024 (книжный), 1366×768 и 1920×1080 (широкие, «как раньше»). Проверки: ничего не обрезано и достижимо, у раздела нет
/// горизонтальной прокрутки, кнопки/поля/подписи не налезают друг на друга (OverlapProbe — правило владельца о полях форм), выдвижное меню на малых/квадратных/книжных экранах
/// не сдвигает раздел и закрывается выбором пункта, нажатием мимо и Esc; на широких — как раньше. Кнопка «Обновить» в строке над разделом; правило масштаба «пол 100 %» и то,
/// что сохранённый «Масштаб интерфейса» не перезаписывается. Снимки для отчёта — в папку из NURMARKET_OWNER_DOCSHOTS (имена «вид-ширинаxвысота.png»).</summary>
[Collection("UiScenarios")]
public sealed class OwnerScreensMatrixUiTests : IDisposable
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly bool _savedIsOwner = AppMode.IsOwner;
    private readonly bool _savedUnlocked = UserPreferences.Instance.BulkPriceTagUnlocked;
    private readonly double _savedScale = UserPreferences.Instance.UiScalePercent;
    private readonly bool _savedCollapsed = UserPreferences.Instance.OwnerSidebarCollapsed;
    private readonly string? _savedMenuStyle = UserPreferences.Instance.OwnerMenuStyle;
    private List<CatalogProductTileVm>? _savedProducts;

    public OwnerScreensMatrixUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        ScreenProfile.TouchForTests = false; // без сенсора: решение «выдвижное меню» — только по размеру и форме окна (не зависит от ПК, где идут тесты)
    }

    public void Dispose()
    {
        ScreenProfile.TouchForTests = null;
        ScreenProfile.ScreenForTests = null;
        IsOwnerProp.SetValue(null, _savedIsOwner);
        UserPreferences.Instance.BulkPriceTagUnlocked = _savedUnlocked;
        UserPreferences.Instance.UiScalePercent = _savedScale;
        UserPreferences.Instance.OwnerSidebarCollapsed = _savedCollapsed;
        UserPreferences.Instance.OwnerMenuStyle = _savedMenuStyle;
        if (_savedProducts != null)
        {
            CatalogCacheService.Products.Clear();
            CatalogCacheService.Products.AddRange(_savedProducts);
        }
    }

    // ------------------------------------------------------------------ правило масштаба (чистая формула)

    /// <summary>Пол подгонки программы владельца — 100 %: на 1024×768 при 125 % (819×614), книжном 768×1024 и 1280×1024 при 125 % масштаб 100 %, а не 90 %.
    /// Сохранённый выбор владельца ниже (80/90 %) действует как раньше; касса (общий пол 90 %) не меняется.</summary>
    [Theory]
    [InlineData(100, 819, 614, 100)]   // 1024×768 при 125 %: было 90
    [InlineData(100, 768, 1024, 100)]  // книжный
    [InlineData(100, 1024, 819, 100)]  // 1280×1024 при 125 %
    [InlineData(100, 1920, 1040, 100)] // широкий — как было
    [InlineData(90, 819, 614, 90)]     // сохранённый выбор 90 % — остаётся 90
    [InlineData(80, 1920, 1040, 80)]   // сохранённый выбор 80 % — остаётся 80
    [InlineData(120, 819, 614, 100)]   // 120 % на малом экране: «под экран», но не мельче 100
    public void OwnerScale_FloorIs100_SavedChoiceRespected(double preferred, double screenW, double screenH, double expected)
    {
        var scale = UiScaleHelper.ComputeScale(preferred, screenW - 24, screenH - 24, ScreenClasses.OwnerDesignWidth, ScreenClasses.OwnerDesignHeight, UiScaleHelper.OwnerFitFloor);
        Assert.Equal(expected / 100.0, scale, 3);
    }

    [Fact]
    public void KassaScale_DefaultFloorUnchanged()
    {
        // касса (1280×840) на 1024×600: как и раньше — 90 %
        Assert.Equal(UiScaleHelper.FitFloor, UiScaleHelper.ComputeScale(100, 1000, 576, 1280, 840), 3);
        Assert.Equal(0.9, UiScaleHelper.FitFloor, 3);
    }

    /// <summary>Программа владельца при открытии и смене размера не перезаписывает сохранённый «Масштаб интерфейса» и «меню свёрнуто» (правило «обновление не трогает настройки клиентов»).</summary>
    [AvaloniaTheory]
    [InlineData(85)]
    [InlineData(100)]
    public async Task Shell_DoesNotOverwriteSavedScale(double saved)
    {
        UserPreferences.Instance.UiScalePercent = saved;
        var collapsed = UserPreferences.Instance.OwnerSidebarCollapsed;
        var shell = await OpenShellAsync(1024, 768);
        try
        {
            shell.Width = 768;
            shell.Height = 1024;
            UiShot.Settle(6, 30);
            Assert.Equal(saved, UserPreferences.Instance.UiScalePercent);
            Assert.Equal(collapsed, UserPreferences.Instance.OwnerSidebarCollapsed);
            Assert.Equal(Math.Min(saved, 100), UiScaleHelper.GetAppliedPercent(shell) ?? 0, 0);
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ окружение

    private async Task<OwnerShellWindow> OpenShellAsync(int w, int h)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UiFake.Server.Json("POST", "/api/users/auth/login/", 200,
            "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"owner\",\"can_view_settings\":true}}");
        UiFake.Server.Json("GET", "/api/users/profile/", 200,
            "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"owner\",\"can_view_settings\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        IsOwnerProp.SetValue(null, true);
        UserPreferences.Instance.BulkPriceTagUnlocked = true;
        UserPreferences.Instance.OwnerMenuStyle = null; // вид меню по умолчанию («Новое»)
        UserPreferences.Instance.OwnerSidebarCollapsed = false;
        _savedProducts ??= CatalogCacheService.Products.ToList();
        CatalogCacheService.Products.Clear();
        for (var i = 0; i < 40; i++)
            CatalogCacheService.Products.Add(new CatalogProductTileVm("om" + i, $"Товар {i} для проверки экранов", (10 + i * 7) + ".00 сом", false)
            {
                Barcode = (4600000003000L + i).ToString(),
                Article = "M" + i,
                Unit = "шт",
                Quantity = i % 30,
                PurchasePrice = 5 + i,
                Category = "Категория " + i % 6,
            });
        // На настоящем мониторе 768 точек UiScaleHelper сам опускает MinWidth окна (800) до ширины экрана (FitMinSizeToScreen); в Headless монитора нет — делаем то же.
        ScreenProfile.ScreenForTests = new Size(w, h); // «монитор» того же размера, что окно (форма экрана — по монитору, как в программе)
        var shell = new OwnerShellWindow { Width = w, Height = h };
        shell.MinWidth = Math.Min(shell.MinWidth, w);
        shell.MinHeight = Math.Min(shell.MinHeight, h);
        shell.Show();
        UiShot.Settle(4, 30);
        return shell;
    }

    private static Window? Open(OwnerShellWindow shell, string key, Func<Window> create)
    {
        Window? section = null;
        typeof(OwnerShellWindow).GetMethod("OpenSection", Flags, null, [typeof(string), typeof(Func<Window>)], null)!
            .Invoke(shell, [key, (Func<Window>)(() => section = create())]);
        UiShot.Settle(8, 30);
        return section;
    }

    private static T Svc<T>() where T : class => TestHost.Services.GetService<T>() ?? Activator.CreateInstance<T>();

    private static bool DrawerOn(OwnerShellWindow shell) => (bool)typeof(OwnerShellWindow).GetField("_navDrawerOn", Flags)!.GetValue(shell)!;

    private static void Call(OwnerShellWindow shell, string method, params object[] args)
    {
        typeof(OwnerShellWindow).GetMethod(method, Flags)!.Invoke(shell, args);
        UiShot.Settle(6, 30);
    }

    private static string? DocDir()
    {
        var dir = Environment.GetEnvironmentVariable("NURMARKET_OWNER_DOCSHOTS");
        if (string.IsNullOrWhiteSpace(dir))
            return null;
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static SKBitmap Decode(Window w)
    {
        using var frame = w.CaptureRenderedFrame();
        if (frame is null)
            return new SKBitmap(1, 1);
        using var ms = new MemoryStream();
        frame.Save(ms);
        ms.Position = 0;
        return SKBitmap.Decode(ms);
    }

    /// <summary>Снимок «как на экране»: окно владельца + окно раздела поверх своей области.</summary>
    private static void Shot(OwnerShellWindow shell, Window? section, string name)
    {
        if (DocDir() is not { } dir)
            return;
        try
        {
            using var shellBmp = Decode(shell);
            using var canvasBmp = new SKBitmap(shellBmp.Width, shellBmp.Height);
            using (var canvas = new SKCanvas(canvasBmp))
            {
                canvas.DrawBitmap(shellBmp, 0, 0);
                if (section != null && section.IsVisible)
                {
                    using var secBmp = Decode(section);
                    var host = shell.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "SectionHost");
                    var p = host?.TranslatePoint(default, shell) ?? new Point(0, 0);
                    canvas.DrawBitmap(secBmp, (float)(p.X * shell.RenderScaling), (float)(p.Y * shell.RenderScaling));
                }
            }
            using var image = SKImage.FromBitmap(canvasBmp);
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            File.WriteAllBytes(Path.Combine(dir, name + ".png"), data.ToArray());
        }
        catch (Exception)
        {
            // снимок — только иллюстрация к отчёту
        }
    }

    // ------------------------------------------------------------------ матрица

    public static IEnumerable<object[]> Sizes() =>
    [
        [1024, 768, true],
        [1280, 1024, true],
        [1280, 960, true],
        [768, 1024, true],
        [1366, 768, false],
        [1920, 1080, false],
    ];

    /// <summary>Ключевые разделы владельца: Склад (все вкладки), Закупки, Продажи и финансы, Аналитика, Клиенты, Зарплата, Настройки (страницы «Экран», «Сотрудники», «Печать»).</summary>
    private static IEnumerable<(string Key, string Name, Func<Window> Create)> KeySections()
    {
        yield return ("warehouse", "склад", () => Svc<WarehouseWindow>());
        yield return ("purchases", "закупки", () => new PurchasesWindow());
        yield return ("sales-finance", "продажи", () => (Window)typeof(FinanceWindow).GetMethod("AsSalesAndFinance", Flags)!.Invoke(Svc<FinanceWindow>(), null)!);
        yield return ("analytics", "отчёты", () => Svc<FinanceWindow>().AsAnalyticsSection());
        yield return ("clients", "клиенты", () => Svc<ClientsWindow>());
        yield return ("salary", "сотрудники", () => new SalaryWindow());
        yield return ("settings", "настройки", () => Svc<PosSettingsWindow>());
    }

    private static List<(string Label, Action Activate)> Modes(string key, Window section)
    {
        var all = OwnerSectionsSmallScreensUiTests.Modes(key, section);
        if (key == "settings")
            return all.Where(m => m.Label is "настройки: screen" or "настройки: employees" or "настройки: print").ToList();
        return all;
    }

    /// <summary>Осознанные исключения матрицы: «размер|раздел/вкладка|вид». Склад → ABC на 1920×1080: подписи оси графика (108×42 через 42 точки) — было и до адаптации
    /// (на широких экранах ничего не менялось); передано отдельной задачей.</summary>
    private static readonly HashSet<string> KnownMatrix = new(StringComparer.Ordinal) { "1920x1080|warehouse/ABC|overlap" };

    /// <summary>Главные экраны владельца на квадратных, книжном и широких окнах: Сводка, ключевые разделы с вкладками — без обрезки, недостижимых кнопок,
    /// горизонтальной прокрутки и наложений; исключения — общий список <see cref="OwnerSectionsSmallScreensUiTests.Known"/> (те же осознанно отложенные места).</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task KeyScreens_NoClip_NoOverlap(int w, int h, bool drawerScreen)
    {
        _ = drawerScreen;
        var shell = await OpenShellAsync(w, h);
        var size = $"{w}x{h}";
        var fresh = new List<string>();
        var lines = new List<string>();
        try
        {
            if (Math.Abs(shell.ClientSize.Width - w) > 2)
                fresh.Add($"окно владельца не сжимается до {w}: {shell.ClientSize.Width:0}");
            // «Сводка»: окно владельца само — ничего не налезает, ничего не выходит за правый край окна.
            var overviewIssues = OverlapProbe.Find(shell).Select(o => "Сводка, перекрытие: " + o).ToList();
            foreach (var c in shell.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Opacity > 0.01 && b.Bounds.Width > 0))
            {
                if (c.TranslatePoint(new Point(c.Bounds.Width, 0), shell) is { } right && right.X > shell.ClientSize.Width + 2
                    && !c.GetVisualAncestors().OfType<ScrollViewer>().Any(sv => sv.HorizontalScrollBarVisibility != Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled))
                    overviewIssues.Add($"Сводка: кнопка {c.Name} «{UiDrive.TextOf(c)}» за правым краем ({right.X:0} > {shell.ClientSize.Width:0})");
            }
            fresh.AddRange(overviewIssues);
            lines.Add($"{size}|сводка|{(overviewIssues.Count == 0 ? "OK" : string.Join("; ", overviewIssues.Take(4)))}");
            Shot(shell, null, $"сводка-{size}");

            foreach (var (key, name, create) in KeySections())
            {
                Window? section = null;
                try
                {
                    section = Open(shell, key, create);
                    if (section is null)
                    {
                        fresh.Add($"{key}: не открылся");
                        continue;
                    }
                    void Check(string label)
                    {
                        var found = OwnerSectionsSmallScreensUiTests.Analyze(section!, label.Split('/')[0], "ru");
                        found.AddRange(OverlapProbe.Find(section!).Select(o => ("overlap", o)));
                        var bad = found.Where(f => !OwnerSectionsSmallScreensUiTests.Known.Contains($"{label}|{f.Kind}") && !OwnerSectionsSmallScreensUiTests.Known.Contains($"{label}|{f.Kind}|{f.Detail}")
                                                   && !KnownMatrix.Contains($"{size}|{label}|{f.Kind}")).ToList();
                        lines.Add($"{size}|{label}|{(bad.Count == 0 ? "OK" : string.Join("; ", bad.Select(f => f.Kind + ": " + f.Detail).Take(4)))}");
                        fresh.AddRange(bad.Select(f => $"{label}: {f.Kind}: {f.Detail}"));
                    }
                    Check(key);
                    Shot(shell, section, $"{name}-{size}");
                    foreach (var (label, act) in Modes(key, section))
                    {
                        act();
                        UiShot.Settle(4, 30);
                        Check($"{key}/{label}");
                    }
                }
                catch (Exception ex)
                {
                    var inner = ex is TargetInvocationException { InnerException: { } ie } ? ie : ex;
                    fresh.Add($"{key}: исключение {inner.GetType().Name}: {inner.Message}");
                }
                finally
                {
                    section?.Close();
                    UiShot.Settle(2, 20);
                }
            }
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
        try
        {
            var dir = DocDir() ?? Path.Combine(Path.GetTempPath(), "nurmarket-tests");
            Directory.CreateDirectory(dir);
            lock (typeof(OwnerScreensMatrixUiTests))
                File.AppendAllLines(Path.Combine(dir, "_matrix.txt"), lines);
        }
        catch (IOException)
        {
        }
        Assert.True(fresh.Count == 0, $"{size}:\n" + string.Join("\n", fresh.Take(40)) + (fresh.Count > 40 ? $"\n… и ещё {fresh.Count - 40}" : ""));
    }

    /// <summary>Выдвижное меню: на 1024×768, 1280×1024, 1280×960 и 768×1024 нажатие на группу открывает пункты поверх раздела (ширина раздела та же, колонка меню — только тёмная
    /// рейка 84), нажатие мимо меню, Esc и выбор пункта закрывают его и возвращают раздел. На 1366×768 — как раньше (колонка пунктов сдвигает раздел), на 1920×1080 колонка раскрыта всегда.
    /// Настройка «меню свёрнуто» не меняется.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task NavDrawer_OverlaysOnSmallSquarePortrait_AsBeforeOnWide(int w, int h, bool drawerScreen)
    {
        var shell = await OpenShellAsync(w, h);
        var size = $"{w}x{h}";
        var collapsed = UserPreferences.Instance.OwnerSidebarCollapsed;
        try
        {
            var section = Open(shell, "calculator", () => new CalculatorWindow());
            Assert.NotNull(section);
            var host = UiDrive.Find<Border>(shell, "SectionHost");
            var column = UiDrive.Find<Border>(shell, "NavItemsColumn");
            var hostWidth = host.Bounds.Width;
            var expand = UiDrive.Find<Button>(shell, "ExpandNavButton");
            if (drawerScreen)
            {
                Assert.False(column.IsVisible, $"{size}: колонка пунктов свёрнута в рейку");
                Assert.True(expand.Height >= 40, $"{size}: кнопка меню {expand.Height}");
                Call(shell, "SelectNavGroup", "products");
                Assert.True(DrawerOn(shell), $"{size}: нажатие на группу открывает выдвижное меню");
                Assert.True(column.IsVisible);
                Assert.Equal(hostWidth, host.Bounds.Width, 0);
                Assert.Equal(84, ((Grid)shell.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "RootGrid")).ColumnDefinitions[0].ActualWidth, 0);
                Assert.False(section!.IsVisible, "окно раздела спрятано под меню (виден снимок)");
                Assert.True(UiDrive.Find<Border>(shell, "BurgerScrim").IsVisible, "затемнение под меню");
                Shot(shell, null, $"меню-{size}");

                // нажатие мимо меню
                Call(shell, "CloseNavDrawer");
                Assert.False(DrawerOn(shell));
                Assert.False(column.IsVisible);
                Assert.True(section.IsVisible, "раздел вернулся");
                Assert.Equal(hostWidth, host.Bounds.Width, 0);

                // выбор пункта закрывает меню
                Call(shell, "SelectNavGroup", "products");
                Assert.True(DrawerOn(shell));
                var next = Open(shell, "estimate", () => new EstimatesWindow());
                Assert.False(DrawerOn(shell), "выбор пункта закрывает меню");
                Assert.True(next!.IsVisible);
                Assert.False(UiDrive.Find<Border>(shell, "BurgerScrim").IsVisible);
                next.Close();
                UiShot.Settle(2, 20);
            }
            else
            {
                Call(shell, "SelectNavGroup", "products");
                Assert.False(DrawerOn(shell), $"{size}: на широком экране — без выдвижного меню, как раньше");
                Assert.True(column.IsVisible);
                Assert.True(section!.IsVisible);
            }
            Assert.Equal(collapsed, UserPreferences.Instance.OwnerSidebarCollapsed);
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    /// <summary>Тестовый раздел с перечитыванием по <see cref="IOwnerSectionReload"/>.</summary>
    private sealed class ReloadProbeWindow : Window, IOwnerSectionReload
    {
        public int Reloads;

        public ReloadProbeWindow() => Content = new TextBlock { Text = "Раздел с обновлением" };

        public void ReloadNow() => Reloads++;
    }

    /// <summary>Тестовый раздел со своей кнопкой «Обновить» (Refresh…Button).</summary>
    private sealed class OwnButtonWindow : Window
    {
        public int Clicks;

        public OwnButtonWindow()
        {
            var b = new Button { Name = "RefreshButton", Content = "Обновить" };
            b.Click += (_, _) => Clicks++;
            Content = new StackPanel { Children = { new TextBlock { Text = "Раздел" }, b } };
        }
    }

    /// <summary>Кнопка «Обновить» в строке над разделом (у вида «Вкладки» — в полосе вкладок): есть у раздела с <see cref="IOwnerSectionReload"/> или своей кнопкой «Обновить»,
    /// нажатие перечитывает раздел; у раздела без обновления кнопки нет; в «Сводке» — прежняя ⟳ шапки.</summary>
    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("tabs")]
    public async Task RefreshButton_InTabsRow_ReloadsSection(string? menuStyle)
    {
        var shell = await OpenShellAsync(1024, 768);
        try
        {
            if (menuStyle != null)
            {
                UserPreferences.Instance.OwnerMenuStyle = menuStyle;
                Call(shell, "ApplyMenuStyle");
            }
            var probe = (ReloadProbeWindow)Open(shell, "losssales", () => new ReloadProbeWindow())!;
            var button = shell.GetVisualDescendants().OfType<Button>().First(b => b.Name == "SectionRefreshButton");
            Assert.True(button.IsEffectivelyVisible, "у раздела с IOwnerSectionReload кнопка «Обновить» видна");
            Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(button) as string));
            if (menuStyle == "tabs")
                Assert.Contains(button.GetVisualAncestors(), a => a is Control { Name: "TabsBar" });
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(2, 20);
            Assert.Equal(1, probe.Reloads);
            probe.Close();

            var own = (OwnButtonWindow)Open(shell, "investments", () => new OwnButtonWindow())!;
            Assert.True(button.IsEffectivelyVisible, "у раздела со своей кнопкой «Обновить» кнопка видна");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(2, 20);
            Assert.Equal(1, own.Clicks);
            own.Close();

            var plain = Open(shell, "kb", () => new Window { Content = new TextBlock { Text = "Без обновления" } })!;
            UiShot.Settle(4, 30);
            Assert.False(button.IsVisible, "у раздела без обновления кнопки нет");
            plain.Close();
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }
}
