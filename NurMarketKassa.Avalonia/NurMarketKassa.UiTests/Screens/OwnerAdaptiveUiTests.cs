using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-28 (сенсорный моноблок Tovi TQ8, 1024×768): проверки адаптации программы владельца под узкий экран.</summary>
[Collection("UiScenarios")]
public sealed class OwnerAdaptiveUiTests : IDisposable
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly bool _savedIsOwner = AppMode.IsOwner;
    private readonly bool _savedUnlocked = UserPreferences.Instance.BulkPriceTagUnlocked;
    private readonly double _savedScale = UserPreferences.Instance.UiScalePercent;
    private List<CatalogProductTileVm>? _savedProducts;

    public OwnerAdaptiveUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        IsOwnerProp.SetValue(null, _savedIsOwner);
        UserPreferences.Instance.BulkPriceTagUnlocked = _savedUnlocked;
        UserPreferences.Instance.UiScalePercent = _savedScale;
        if (_savedProducts != null)
        {
            CatalogCacheService.Products.Clear();
            CatalogCacheService.Products.AddRange(_savedProducts);
        }
    }

    private static async Task LoginOwnerAsync()
    {
        UiFake.Server.Json("POST", "/api/users/auth/login/", 200,
            "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"owner\",\"can_view_settings\":true}}");
        UiFake.Server.Json("GET", "/api/users/profile/", 200,
            "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"owner\",\"can_view_settings\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
    }

    private void SeedCatalog(int count = 60)
    {
        _savedProducts ??= CatalogCacheService.Products.ToList();
        CatalogCacheService.Products.Clear();
        for (var i = 0; i < count; i++)
            CatalogCacheService.Products.Add(new CatalogProductTileVm("ad" + i, $"Товар {i} для проверки малых экранов", (10 + i * 7) + ".00 сом", false)
            {
                Barcode = (4600000002000L + i).ToString(),
                Article = "S" + i,
                Unit = "шт",
                Quantity = i % 30,
                PurchasePrice = 5 + i,
                Category = "Категория " + i % 6,
            });
    }

    private static string OutDir()
    {
        var dir = Environment.GetEnvironmentVariable("NURMARKET_ADAPT_SHOTS") ?? Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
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

    /// <summary>Снимок «как на экране»: окно владельца (меню слева) + окно раздела поверх своей области (в программе раздел — отдельное встроенное окно).</summary>
    private static void SaveShot(Window shell, Window? section, string name)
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
                var scale = shell.RenderScaling;
                canvas.DrawBitmap(secBmp, (float)(p.X * scale), (float)(p.Y * scale));
            }
        }
        using var image = SKImage.FromBitmap(canvasBmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        File.WriteAllBytes(Path.Combine(OutDir(), name + ".png"), data.ToArray());
    }

    private static string Lang(AppLanguage l) => l switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", _ => "ru" };

    private async Task<(OwnerShellWindow Shell, Window Section)> OpenAsync(int w, int h, AppLanguage lang, string key, Func<Window> create)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        await LoginOwnerAsync();
        IsOwnerProp.SetValue(null, true);
        UserPreferences.Instance.BulkPriceTagUnlocked = true;
        SeedCatalog();
        var shell = new OwnerShellWindow { Width = w, Height = h };
        shell.Show();
        UiShot.Settle(3, 30);
        Window? section = null;
        typeof(OwnerShellWindow).GetMethod("OpenSection", Flags, null, [typeof(string), typeof(Func<Window>)], null)!
            .Invoke(shell, [key, (Func<Window>)(() => section = create())]);
        UiShot.Settle(8, 30);
        return (shell, section!);
    }

    private static void SetPeek(OwnerShellWindow shell, bool peek)
    {
        typeof(OwnerShellWindow).GetField("_navPeek", Flags)!.SetValue(shell, peek);
        typeof(OwnerShellWindow).GetMethod("ApplySidebarLayout", Flags)!.Invoke(shell, null);
        UiShot.Settle(8, 30);
    }

    /// <summary>Видимые кнопки, поля и флажки раздела ниже порога (логических точек; масштаб в тестах 100 %) и подписи мельче 12.</summary>
    private static (List<string> SmallTargets, List<string> TinyText) Density(Window section, double minTarget = 38)
    {
        var targets = section.GetVisualDescendants().OfType<Control>()
            .Where(c => c is Button or TextBox or ComboBox or CheckBox or RadioButton or NumericUpDown && c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c.TemplatedParent is null && c.Bounds.Width > 24 && c.Bounds.Height >= 24 && c.Bounds.Height < minTarget)
            .Select(c => $"{c.GetType().Name}#{c.Name} «{UiDrive.TextOf(c)}» {c.Bounds.Width:0}×{c.Bounds.Height:0} (MinHeight {c.MinHeight:0}, enabled {c.IsEffectivelyEnabled}, tl {TopLevel.GetTopLevel(c)?.GetType().Name} compact {(TopLevel.GetTopLevel(c) is Window ww && ScreenClasses.IsCompact(ww))})").ToList();
        var tiny = section.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 0 && !string.IsNullOrWhiteSpace(t.Text) && t.FontSize < 12)
            .Select(t => $"{t.FontSize}: {t.Text}").ToList();
        return (targets, tiny);
    }

    public static IEnumerable<object[]> BarcodeCases()
    {
        foreach (var (w, h) in new[] { (1024, 768), (1366, 768), (1024, 600) })
            foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek })
                foreach (var peek in new[] { false, true })
                    yield return [w, h, lang, peek];
    }

    /// <summary>Фото Tovi TQ8 (Склад → Штрихкоды → Подробная печать → Плитки): ни одна кнопка, поле и подпись не налезает на другую (панель действий переносится, карточки — в сетке),
    /// страницы и «Массовая печать ценников…» закреплены под областью прокрутки, цели нажатия не ниже 38 точек, шрифт не мельче 12. В двух состояниях: колонка меню свёрнута и раскрыта
    /// (раздел сжат до ~700 точек), у первой карточки отмечена галочка (включается настоящее поле «Копий»); после возврата меню — снова без наложений.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(BarcodeCases))]
    public async Task Barcodes_DetailedPrint_Tiles_NoOverlap_PagerBelowScroll(int w, int h, AppLanguage lang, bool peek)
    {
        var (shell, section) = await OpenAsync(w, h, lang, "warehouse", () => TestHost.Services.GetService<WarehouseWindow>() ?? Activator.CreateInstance<WarehouseWindow>());
        var name = $"barcodes-print-{w}x{h}-{Lang(lang)}-{(peek ? "menu-open" : "menu-rail")}";
        try
        {
            var tabs = UiDrive.Find<TabControl>(section, "WarehouseTabs");
            tabs.SelectedItem = tabs.Items.OfType<TabItem>().First(t => t.Header is StackPanel sp && sp.Children.OfType<TextBlock>().Any(x => x.Text != null && x.Text.Contains("штрих", StringComparison.OrdinalIgnoreCase) || x.Text == "Shtrix-kodlar" || x.Text == "Штрих-коддор"));
            UiShot.Settle(6, 30);
            section.GetVisualDescendants().OfType<LabelsHubView>().First().ShowMode(LabelsHubMode.Print);
            UiShot.Settle(8, 30);
            if (peek)
                SetPeek(shell, true);
            // 2026-11-29: на малом/квадратном окне пункты меню выезжают поверх раздела (раздел спрятан под снимком и не сжимается) — раздел проверяем после закрытия меню.
            if (peek && (bool)typeof(OwnerShellWindow).GetField("_navDrawerOn", Flags)!.GetValue(shell)!)
                SetPeek(shell, false);
            var cardChecks = section.GetVisualDescendants().OfType<CheckBox>().Where(c => c.IsEffectivelyVisible).ToList();
            if (cardChecks.Count > 1)
                cardChecks[1].IsChecked = true; // первая — «Сканер → в печать», дальше — «В печать» у карточек
            UiShot.Settle(6, 30);
            SaveShot(shell, section, name);

            var problems = new List<string>();
            problems.AddRange(OverlapProbe.Find(section).Select(o => "перекрытие: " + o));

            // страницы и «Массовая печать…» — под областью прокрутки карточек, а не поверх неё
            var scroll = section.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(sv => sv.IsEffectivelyVisible && sv.Content is WrapPanel);
            var pager = section.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.IsEffectivelyVisible && t.Text is { } x && (x.StartsWith("Стр.") || x.Contains("-бет") || x.Contains("-sahifa")));
            if (scroll == null || pager == null)
                problems.Add("нет области плиток или строки страниц");
            else
            {
                var sy = scroll.TranslatePoint(new Point(0, scroll.Bounds.Height), section)?.Y ?? 0;
                var py = pager.TranslatePoint(default, section)?.Y ?? 0;
                if (py < sy - 1)
                    problems.Add($"строка страниц ({py:0}) выше нижнего края области плиток ({sy:0}) — перекрывает карточки");
            }

            var (smallTargets, tinyText) = Density(section);
            problems.AddRange(smallTargets.Select(t => "цель мельче 38: " + t));
            problems.AddRange(tinyText.Select(t => "шрифт мельче 12: " + t));

            if (peek)
            {
                SetPeek(shell, false);
                SaveShot(shell, section, name + "-back");
                problems.AddRange(OverlapProbe.Find(section).Select(o => "после возврата меню, перекрытие: " + o));
            }
            Assert.True(problems.Count == 0, name + ":\n" + string.Join("\n", problems.Take(20)));
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    /// <summary>Решение владельца 21.11 («при каждом нажатии меняет размер»): раскрытая нажатием на группу колонка пунктов остаётся раскрытой после выбора раздела на любой ширине окна,
    /// в том числе на моноблоке 1024 и 1100 (проверка и в OwnerShellNoResizeUiTests). Выбор «свёрнуто/развёрнуто» при этом в настройки не пишется. Узкая иконочная рейка на таких окнах
    /// включается сама (NavAutoCollapse ≤ 1366), пока колонку не раскрыли.</summary>
    // 2026-11-29 (адаптация экранов, часть 2): на малом экране (1024×768, 1100×700) раскрытая колонка — выдвижное меню поверх раздела: ширина раздела не меняется вообще,
    // а выбор пункта меню закрывает (решение 21.11 «не менять размер от клика» соблюдено и так). На 1300×800 (не малый, не квадратный) — как раньше: остаётся раскрытой.
    [AvaloniaTheory]
    [InlineData(1024, 768, true)]
    [InlineData(1100, 700, true)]
    [InlineData(1300, 800, false)]
    public async Task NavMenu_StaysOpenAfterPick_PrefsUntouched_RailByDefault(int w, int h, bool drawer)
    {
        var collapsedBefore = UserPreferences.Instance.OwnerSidebarCollapsed;
        ScreenProfile.TouchForTests = false; // 2026-11-29: без сенсора — результат не зависит от ПК, где идут тесты
        var (shell, section) = await OpenAsync(w, h, AppLanguage.Russian, "calculator", () => new CalculatorWindow());
        try
        {
            if (drawer)
            {
                var host = UiDrive.Find<Border>(shell, "SectionHost");
                var hostWidth = host.Bounds.Width;
                var col = UiDrive.Find<Border>(shell, "NavItemsColumn");
                Assert.False(col.IsVisible, "на малом окне колонка пунктов сама свёрнута в узкую рейку");
                typeof(OwnerShellWindow).GetMethod("SelectNavGroup", Flags, null, [typeof(string)], null)!.Invoke(shell, ["products"]);
                UiShot.Settle(6, 30);
                Assert.True(col.IsVisible, "нажатие на группу раскрывает пункты (поверх раздела)");
                Assert.Equal(hostWidth, host.Bounds.Width, 0);
                Window? picked = null;
                typeof(OwnerShellWindow).GetMethod("OpenSection", Flags, null, [typeof(string), typeof(Func<Window>)], null)!
                    .Invoke(shell, ["estimate", (Func<Window>)(() => picked = new EstimatesWindow())]);
                UiShot.Settle(8, 30);
                Assert.False(col.IsVisible, "выбор пункта закрывает выдвижное меню");
                Assert.Equal(hostWidth, host.Bounds.Width, 0);
                Assert.Equal(collapsedBefore, UserPreferences.Instance.OwnerSidebarCollapsed);
                picked?.Close();
                return;
            }
            var column = UiDrive.Find<Border>(shell, "NavItemsColumn");
            Assert.False(column.IsVisible, "на окне до 1366 колонка пунктов сама свёрнута в узкую рейку");
            Assert.True(shell.GetVisualDescendants().OfType<Control>().Any(c => c.Name == "NavRail" && c.Bounds.Width is > 40 and < 100), "иконочная рейка на месте");
            typeof(OwnerShellWindow).GetMethod("SelectNavGroup", Flags, null, [typeof(string)], null)!.Invoke(shell, ["products"]);
            UiShot.Settle(6, 30);
            Assert.True(column.IsVisible, "нажатие на группу раскрывает колонку пунктов");
            Window? next = null;
            typeof(OwnerShellWindow).GetMethod("OpenSection", Flags, null, [typeof(string), typeof(Func<Window>)], null)!
                .Invoke(shell, ["estimate", (Func<Window>)(() => next = new EstimatesWindow())]);
            UiShot.Settle(8, 30);
            Assert.True(column.IsVisible, "после выбора пункта раскрытая колонка не меняет ширину (решение 21.11)");
            Assert.Equal(collapsedBefore, UserPreferences.Instance.OwnerSidebarCollapsed);
            next?.Close();
        }
        finally
        {
            ScreenProfile.TouchForTests = null;
            shell.Close();
            UiShot.Pump();
        }
    }

    /// <summary>Классы экрана выставляются по фактическому размеру: окно владельца 1024 — «screen-compact screen-short», раздел внутри — тоже; 1366×768 — только «screen-short».</summary>
    [AvaloniaTheory]
    [InlineData(1024, 768, true)]
    [InlineData(1366, 768, false)]
    public async Task Sections_GetScreenClasses_ByActualSize(int w, int h, bool compact)
    {
        var (shell, section) = await OpenAsync(w, h, AppLanguage.Russian, "calculator", () => new CalculatorWindow());
        try
        {
            Assert.Equal(compact, ScreenClasses.IsCompact(shell));
            Assert.Equal(compact, ScreenClasses.IsCompact(section));
            Assert.True(ScreenClasses.IsShort(section));
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    public static IEnumerable<object[]> SweepCases() => [[1024, 768], [1366, 768]];

    /// <summary>Все разделы программы владельца и их вкладки на 1024×768 и 1366×768: ни одной пары кнопок/полей/подписей с наложением, цели нажатия не ниже 38 точек
    /// (на компактном окне их подгоняет <see cref="ScreenClasses.FitTargets"/>), шрифт не мельче 12. Исключения — только в <see cref="KnownSweep"/> с причиной.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(SweepCases))]
    public async Task AllOwnerSections_NoOverlap_Targets_Fonts(int w, int h)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginOwnerAsync();
        IsOwnerProp.SetValue(null, true);
        UserPreferences.Instance.BulkPriceTagUnlocked = true;
        SeedCatalog();
        var fresh = new List<string>();
        var shell = new OwnerShellWindow { Width = w, Height = h };
        var open = typeof(OwnerShellWindow).GetMethod("OpenSection", Flags, null, [typeof(string), typeof(Func<Window>)], null)!;
        try
        {
            shell.Show();
            UiShot.Settle(3, 30);
            var only = Environment.GetEnvironmentVariable("NURMARKET_ADAPT_ONLY");
            foreach (var (key, create) in OwnerSectionsSmallScreensUiTests.Sections())
            {
                if (only is { Length: > 0 } && !only.Split(',').Contains(key))
                    continue;
                Window? section = null;
                try
                {
                    open.Invoke(shell, [key, (Func<Window>)(() => section = create())]);
                    UiShot.Settle(8, 30);
                    if (section is null)
                        continue;
                    var modes = new List<(string Label, Action Activate)> { (key, () => { }) };
                    modes.AddRange(OwnerSectionsSmallScreensUiTests.Modes(key, section).Select(m => ($"{key}/{m.Label}", m.Activate)));
                    foreach (var (label, act) in modes)
                    {
                        act();
                        UiShot.Settle(4, 30);
                        var found = new List<string>();
                        found.AddRange(OverlapProbe.Find(section).Select(o => "перекрытие: " + o));
                        var (small, tiny) = Density(section);
                        if (ScreenClasses.IsCompact(section)) // цели нажатия подгоняются только на компактном окне; на широком — прежний дизайн
                            found.AddRange(small.Select(t => "цель мельче 38: " + t));
                        found.AddRange(tiny.Select(t => "шрифт мельче 12: " + t));
                        foreach (var f in found.Where(f => !KnownSweep.Any(k => label.StartsWith(k.Section, StringComparison.Ordinal) && f.Contains(k.Part, StringComparison.Ordinal))))
                            fresh.Add($"{w}x{h} {label}: {f}");
                        if (found.Count > 0)
                            SaveShot(shell, section, $"sweep-{label.Replace('/', '-').Replace(' ', '_').Replace(':', '_')}-{w}x{h}");
                    }
                }
                catch (Exception ex)
                {
                    var inner = ex is TargetInvocationException { InnerException: { } ie } ? ie : ex;
                    fresh.Add($"{w}x{h} {key}: исключение {inner.GetType().Name}: {inner.Message}");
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
        Assert.True(fresh.Count == 0, $"{w}x{h}:\n" + string.Join("\n", fresh.Take(40)) + (fresh.Count > 40 ? $"\n… и ещё {fresh.Count - 40}" : ""));
    }

    /// <summary>Осознанные исключения: (раздел или «раздел/вкладка», часть текста замечания). Пока пусто.</summary>
    private static readonly (string Section, string Part)[] KnownSweep = [];


    public static IEnumerable<object[]> DocShotCases() =>
    [
        [1024, 768, 90, "до"],   // как было: подгонка 1180 → масштаб 90 %
        [1024, 768, 100, "после"],
        [1366, 768, 100, "после"],
    ];

    /// <summary>Снимки для отчёта владельцу (docs/Отчеты/Адаптация 1024x768 — владелец): ключевые экраны «до» (масштаб 90 %, как было на Tovi) и «после». Работает только при
    /// NURMARKET_ADAPT_DOCSHOTS=1 (иначе сразу выходит) и кладёт PNG в NURMARKET_ADAPT_SHOTS.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(DocShotCases))]
    public async Task DocShots_KeyScreens(int w, int h, int scale, string tag)
    {
        if (Environment.GetEnvironmentVariable("NURMARKET_ADAPT_DOCSHOTS") != "1")
            return;
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginOwnerAsync();
        IsOwnerProp.SetValue(null, true);
        UserPreferences.Instance.BulkPriceTagUnlocked = true;
        UserPreferences.Instance.UiScalePercent = scale;
        SeedCatalog(32);
        var shell = new OwnerShellWindow { Width = w, Height = h };
        var open = typeof(OwnerShellWindow).GetMethod("OpenSection", Flags, null, [typeof(string), typeof(Func<Window>)], null)!;
        var prefix = $"{w}x{h}-{tag}";
        try
        {
            shell.Show();
            UiShot.Settle(6, 40);
            SaveShot(shell, null, $"{prefix}-0-summary");
            async Task Section(string key, Func<Window> create, string name, Action<Window>? prepare = null)
            {
                Window? section = null;
                open.Invoke(shell, [key, (Func<Window>)(() => section = create())]);
                UiShot.Settle(8, 40);
                prepare?.Invoke(section!);
                UiShot.Settle(8, 40);
                SaveShot(shell, section, $"{prefix}-{name}");
                section!.Close();
                UiShot.Settle(2, 20);
                await Task.CompletedTask;
            }
            void Tab(Window s, string title)
            {
                var tabs = UiDrive.Find<TabControl>(s, "WarehouseTabs");
                tabs.SelectedItem = tabs.Items.OfType<TabItem>().First(t => LayoutStabilityProbe.TabTitle(t).Contains(title, StringComparison.OrdinalIgnoreCase));
            }
            Func<Window> wh = () => TestHost.Services.GetService<WarehouseWindow>() ?? Activator.CreateInstance<WarehouseWindow>();
            await Section("warehouse", wh, "1-warehouse-products");
            await Section("warehouse", wh, "2-warehouse-receiving", s => Tab(s, "Приёмка"));
            await Section("warehouse", wh, "3-barcodes-print-tiles", s =>
            {
                Tab(s, "штрих");
                UiShot.Settle(6, 40);
                s.GetVisualDescendants().OfType<LabelsHubView>().First().ShowMode(LabelsHubMode.Print);
            });
            await Section("sales-finance", () => (Window)typeof(FinanceWindow).GetMethod("AsSalesAndFinance", Flags)!.Invoke(TestHost.Services.GetService<FinanceWindow>() ?? Activator.CreateInstance<FinanceWindow>(), null)!, "4-sales-finance");
            await Section("clients", () => TestHost.Services.GetService<ClientsWindow>() ?? Activator.CreateInstance<ClientsWindow>(), "5-clients");
            await Section("settings", () => TestHost.Services.GetService<PosSettingsWindow>() ?? Activator.CreateInstance<PosSettingsWindow>(), "6-settings");
            // меню раскрыто нажатием на группу (раздел сжат) — «до» остаётся открытым после выбора пункта, «после» сворачивается
            typeof(OwnerShellWindow).GetMethod("SelectNavGroup", Flags, null, [typeof(string)], null)!.Invoke(shell, ["manage"]);
            UiShot.Settle(6, 40);
            SaveShot(shell, null, $"{prefix}-7-menu-open");
        }
        finally
        {
            UserPreferences.Instance.UiScalePercent = _savedScale;
            shell.Close();
            UiShot.Pump();
        }
    }
}
