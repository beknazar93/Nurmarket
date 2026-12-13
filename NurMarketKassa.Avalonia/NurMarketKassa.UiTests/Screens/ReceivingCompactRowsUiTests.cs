using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-11 (владелец, снимки «Склад → Приёмка» 1582×1036 и 1470×800: «верхние настройки должны скрываться, список товаров очень маленький: на больших экранах 3–4 товара, на маленьких один»):
/// компактный вид приёмки — сверху один ряд (скан, количество, «Выбрать из списка», «+ Новый товар», поставщик, «Параметры ▾»), остальное в раскрывающейся панели; строка товара — одна линия ≈ 52 px,
/// редкие поля («+ Опт. цена», «Как у всех», «Срок годности и партия», «База · остаток · цена») только в раскрытой строке. Проверяем: сколько строк видно на 1024×640, 1366×768 и 1920×1080
/// (касса и программа владельца), поля строки не налезают друг на друга, строка с ошибкой раскрыта, «Параметры» скрывает/показывает панель и значок о нестандартном, F4 при скрытой панели.
/// Снимки для глаз (не эталоны): %TEMP%\nurmarket-tests\ui-actual\receiving-compact-*.png.</summary>
[Collection("UiScenarios")]
public sealed class ReceivingCompactRowsUiTests
{
    private static string _dir = "";

    private static ReceivingLineVm Known(int i, double purchase = 100, double sale = 130)
    {
        var tile = new CatalogProductTileVm("cr" + i, "Товар для проверки списка приёмки № " + i + " (длинное название)", "130 сом", false) { Barcode = (4600000100000 + i).ToString(), Unit = "шт", Quantity = 3, PurchasePrice = purchase };
        var line = PurchaseReceivingService.FromTile(tile, 1);
        line.EnableReceivingPricing();
        line.PurchasePrice = purchase;
        line.SalePrice = sale;
        return line;
    }

    private static void IsolatePrefs()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "rcv-compact-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
        ReceivingViewPrefs.FileOverride = Path.Combine(_dir, "receiving-view.json");
        ReceivingViewPrefs.ResetForTests();
    }

    private static void RestorePrefs()
    {
        ReceivingViewPrefs.FileOverride = null;
        ReceivingViewPrefs.ReloadForTests();
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static (WarehouseWindow Window, WarehouseViewModel Vm) OpenKassa(int width, int height, int lines)
    {
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        UiShot.Render(window, new UiSize(width, height)).Dispose();
        UiDrive.Find<TabControl>(window, "WarehouseTabs").SelectedItem = UiDrive.Find<TabItem>(window, "ReceivingTabItem");
        UiShot.Settle();
        var vm = (WarehouseViewModel)window.DataContext!;
        vm.ReceivingLines.Clear();
        for (var i = 1; i <= lines; i++)
            vm.ReceivingLines.Add(Known(i));
        UiShot.Settle(10);
        return (window, vm);
    }

    /// <summary>Строки, видимые в списке целиком (не обрезаны краем прокрутки).</summary>
    private static List<Avalonia.Controls.Border> FullyVisibleRows(Window window)
    {
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "ReceivingCardsScroll");
        var top = scroll.TranslatePoint(default, window)!.Value.Y;
        var bottom = top + scroll.Bounds.Height;
        return RcvCards.Cards(window)
            .Where(c => c.TranslatePoint(default, window)!.Value.Y >= top - 0.5 && c.TranslatePoint(default, window)!.Value.Y + c.Bounds.Height <= bottom + 0.5)
            .ToList();
    }

    private static void Shot(Window window, string name)
    {
        using var shot = UiShot.Render(window);
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "receiving-compact-" + name + ".png"), data.ToArray());
    }

    // ------------------------------------------------------------------ сколько строк видно

    [AvaloniaTheory]
    [InlineData(1024, 640, 3)]
    [InlineData(1366, 768, 6)]
    [InlineData(1920, 1080, 10)]
    public async Task Kassa_ManyRowsVisible_AndTopIsOneRow(int width, int height, int min)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsolatePrefs();
        var (window, vm) = OpenKassa(width, height, 30);
        try
        {
            var rows = FullyVisibleRows(window);
            rows.Count.Should().BeGreaterThanOrEqualTo(min, $"на {width}×{height} в списке видно не меньше {min} строк (видно {rows.Count})");
            rows[0].Bounds.Height.Should().BeLessThanOrEqualTo(60, "строка — одна компактная линия");
            // сверху один ряд: панель «Параметры» скрыта, наценка для всех и способ приёма не на виду
            UiDrive.Find<Border>(window, "ReceivingParamsPanel").IsVisible.Should().BeFalse("по умолчанию скрыта");
            UiDrive.Find<TextBox>(window, "ReceivingMarkupBox").IsEffectivelyVisible.Should().BeFalse();
            var scanY = UiDrive.Find<TextBox>(window, "ReceivingScanBox").TranslatePoint(default, window)!.Value.Y;
            var listY = rows[0].TranslatePoint(default, window)!.Value.Y;
            (listY - scanY).Should().BeLessThan(200, "над списком только шапка окна/вкладок и один ряд управления");
            Shot(window, $"kassa-{width}x{height}");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            RestorePrefs();
        }
    }

    [AvaloniaTheory]
    [InlineData(1470, 800, 6)]
    [InlineData(1366, 768, 5)]
    [InlineData(1920, 1080, 10)]
    public async Task Owner_ManyRowsVisible(int width, int height, int min)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Dark, AppLanguage.Russian);
        IsolatePrefs();
        var shell = new OwnerShellWindow { Width = width, Height = height };
        shell.Show();
        UiShot.Settle(3, 30);
        WarehouseWindow? wh = null;
        try
        {
            var open = typeof(OwnerShellWindow).GetMethod("OpenSection", BindingFlags.NonPublic | BindingFlags.Instance, null, [typeof(string), typeof(Func<Window>)], null)!;
            open.Invoke(shell, ["warehouse", (Func<Window>)(() => wh = TestHost.Services.GetRequiredService<WarehouseWindow>())]);
            UiShot.Settle(8, 30);
            UiDrive.Find<TabControl>(wh!, "WarehouseTabs").SelectedItem = UiDrive.Find<TabItem>(wh!, "ReceivingTabItem");
            UiShot.Settle(4, 20);
            var vm = (WarehouseViewModel)wh!.DataContext!;
            vm.ReceivingLines.Clear();
            for (var i = 1; i <= 30; i++)
                vm.ReceivingLines.Add(Known(i));
            UiShot.Settle(10, 20);
            var rows = FullyVisibleRows(wh!);
            UiShot.Settle(6, 30);
            Shot(wh!, $"owner-{width}x{height}");
            rows.Count.Should().BeGreaterThanOrEqualTo(min, $"в программе владельца {width}×{height} видно не меньше {min} строк (видно {rows.Count})");
        }
        finally
        {
            wh?.Close();
            shell.Close();
            UiShot.Settle(2, 20);
            RestorePrefs();
        }
    }

    // ------------------------------------------------------------------ поля не налезают

    [AvaloniaTheory]
    [InlineData(1024, 640, AppLanguage.Russian)]
    [InlineData(1024, 640, AppLanguage.Kyrgyz)]
    [InlineData(1366, 768, AppLanguage.Russian)]
    [InlineData(1366, 768, AppLanguage.Uzbek)]
    [InlineData(1920, 1080, AppLanguage.Russian)]
    public async Task Rows_And_TopRow_DoNotOverlap_InAllStates(int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        IsolatePrefs();
        var (window, vm) = OpenKassa(width, height, 12);
        var tag = $"{width}x{height} {lang}";
        try
        {
            var tab = UiDrive.Find<Border>(window, "ReceivingTabBorder");
            OverlapProbe.Find(tab).Should().BeEmpty($"сверху и в строках ничего не налезает (панель скрыта, {tag})");

            // панель раскрыта
            UiDrive.Click(window, UiDrive.Find<Button>(window, "ReceivingParamsButton"));
            UiShot.Settle(6);
            OverlapProbe.Find(tab).Should().BeEmpty($"панель «Параметры» раскрыта ({tag})");
            UiDrive.Find<Border>(window, "ReceivingParamsPanel").IsVisible.Should().BeTrue();
            UiDrive.Click(window, UiDrive.Find<Button>(window, "ReceivingParamsButton"));
            UiShot.Settle(4);

            // первая строка раскрыта «›» (+ опт. цена, срок годности, «Как у всех» — если включены) и строка нового товара (штрихкод, категория, поиск в интернете)
            var first = vm.ReceivingLines[0];
            var fresh = new ReceivingLineVm { Barcode = "", ProductName = "", Source = ReceivingSource.Unknown, Quantity = 1 };
            vm.ReceivingLines.Insert(0, fresh);
            UiShot.Settle(8);
            RcvCards.Expand(RcvCards.Card(window, first));
            UiShot.Settle(4);
            foreach (var card in RcvCards.Cards(window))
            {
                OverlapProbe.Find(card).Should().BeEmpty($"поля строки не налезают друг на друга ({tag})");
                // поля 44 px (цель касания) и не выше строки
                foreach (var box in card.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsEffectivelyVisible && t.Tag is "qty" or "purchase" or "sale"))
                    (box.TranslatePoint(new Point(0, box.Bounds.Height), card)!.Value.Y).Should().BeLessThanOrEqualTo(card.Bounds.Height + 0.5, $"поле «{box.Tag}» внутри строки ({tag})");
            }
            OverlapProbe.Find(tab).Should().BeEmpty($"раскрытая строка и строка нового товара ({tag})");
            Shot(window, $"expanded-{width}x{height}-{(lang == AppLanguage.Kyrgyz ? "ky" : lang == AppLanguage.Uzbek ? "uz" : "ru")}");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            RestorePrefs();
        }
    }

    // ------------------------------------------------------------------ раскрытие строки

    [AvaloniaFact]
    public async Task Row_WithWarning_Or_NewWithoutName_IsExpanded_NormalRow_Collapsed_ChevronToggles()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsolatePrefs();
        var (window, vm) = OpenKassa(1366, 768, 0);
        try
        {
            var normal = Known(1);
            var below = Known(2, purchase: 100, sale: 80); // цена продажи ниже закупки — предупреждение
            var fresh = new ReceivingLineVm { Barcode = "", ProductName = "", Source = ReceivingSource.Unknown, Quantity = 1 };
            vm.ReceivingLines.Add(normal);
            vm.ReceivingLines.Add(below);
            vm.ReceivingLines.Add(fresh);
            UiShot.Settle(10);
            var cNormal = RcvCards.Card(window, normal);
            var cBelow = RcvCards.Card(window, below);
            var cFresh = RcvCards.Card(window, fresh);
            // раскрытая часть — вторая ячейка стопки строки (StackPanel details) — её высота прибавляется к линии
            var line = cNormal.Bounds.Height;
            line.Should().BeLessThanOrEqualTo(60, "обычная строка свёрнута: одна линия");
            cBelow.Bounds.Height.Should().BeGreaterThan(line + 20, "строка с предупреждением (цена ниже закупки) раскрыта сама");
            cFresh.Bounds.Height.Should().BeGreaterThan(line + 20, "новый товар без названия раскрыт сам (штрихкод, категория, поиск)");
            RcvCards.Field(window, fresh, "barcode").IsEffectivelyVisible.Should().BeTrue();

            // «›» раскрывает и сворачивает обычную строку
            var more = cNormal.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Tag, "rcv-more"));
            UiDrive.Click(window, more);
            UiShot.Settle(4);
            RcvCards.Card(window, normal).Bounds.Height.Should().BeGreaterThan(line + 20, "«›» раскрыла строку");
            UiDrive.Click(window, RcvCards.Card(window, normal).GetVisualDescendants().OfType<Button>().First(b => Equals(b.Tag, "rcv-more")));
            UiShot.Settle(4);
            RcvCards.Card(window, normal).Bounds.Height.Should().BeLessThanOrEqualTo(60, "повторное нажатие свернуло");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            RestorePrefs();
        }
    }

    // ------------------------------------------------------------------ «Параметры»

    private static void Press(Window w, Key key, PhysicalKey physical)
    {
        w.KeyPress(key, RawInputModifiers.None, physical, null);
        w.KeyRelease(key, RawInputModifiers.None, physical, null);
        UiShot.Settle(6);
    }

    [AvaloniaFact]
    public async Task Params_HideAndShow_Remembered_BadgeForNonDefault_F4WorksWhenHidden()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsolatePrefs();
        var (window, _) = OpenKassa(1366, 768, 3);
        try
        {
            var panel = UiDrive.Find<Border>(window, "ReceivingParamsPanel");
            var button = UiDrive.Find<Button>(window, "ReceivingParamsButton");
            var markup = UiDrive.Find<TextBox>(window, "ReceivingMarkupBox");
            panel.IsVisible.Should().BeFalse("по умолчанию скрыта");
            markup.IsEffectivelyVisible.Should().BeFalse();
            UiDrive.AllText(window).Should().Contain("Параметры");

            // нестандартное: «Сразу к скану» включён — на кнопке значок «1», панель скрыта
            var fast = UiDrive.Find<CheckBox>(window, "ReceivingFastNextCheck");
            fast.IsChecked = true;
            UiShot.Settle(4);
            button.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == "1").Should().BeTrue("значок «нестандартное включено» на кнопке «Параметры»");
            fast.IsChecked = false;
            UiShot.Settle(4);
            button.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == "1").Should().BeFalse("выключили — значка нет");

            // F4 при скрытой панели переключает способ приёма («Упаковками») — значок появляется
            UiDrive.Find<TextBox>(window, "ReceivingScanBox").Focus();
            UiShot.Pump();
            Press(window, Key.F4, PhysicalKey.F4);
            button.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == "1").Should().BeTrue("F4 работает при скрытой панели: способ приёма сменился, на кнопке значок");
            panel.IsVisible.Should().BeFalse("панель F4 не раскрывает");
            Press(window, Key.F4, PhysicalKey.F4);
            Press(window, Key.F4, PhysicalKey.F4); // по кругу: Упаковками → Поштучная продажа → В штуках
            button.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == "1").Should().BeFalse("после круга снова «В штуках» — значка нет");

            // показать
            UiDrive.Click(window, button);
            UiShot.Settle(6);
            panel.IsVisible.Should().BeTrue();
            markup.IsEffectivelyVisible.Should().BeTrue("в раскрытой панели «Наценка для всех»");
            ReceivingViewPrefs.ParamsOpen.Should().BeTrue("выбор запомнен для этого ПК");
            // скрыть
            UiDrive.Click(window, button);
            UiShot.Settle(6);
            panel.IsVisible.Should().BeFalse();
            markup.IsEffectivelyVisible.Should().BeFalse();
            ReceivingViewPrefs.ParamsOpen.Should().BeFalse();
            // после «перезапуска» выбор читается из файла
            UiDrive.Click(window, button);
            UiShot.Settle(4);
            ReceivingViewPrefs.ReloadForTests();
            ReceivingViewPrefs.ParamsOpen.Should().BeTrue("файл receiving-view.json хранит раскрытое состояние");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            RestorePrefs();
        }
    }

    [AvaloniaTheory]
    [InlineData(1024, 640)]
    [InlineData(1366, 768)]
    public async Task TouchMode_RowIsOneLine_TargetsAtLeast44_NoKeysHint(int width, int height)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsolatePrefs();
        TouchFit.Register();
        TouchFit.ForcedForTests = true;
        var (window, _) = OpenKassa(width, height, 20);
        TouchFit.Walk(window);
        UiShot.Settle(8, 30);
        var tag = $"{width}x{height}";
        try
        {
            window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && (t.Text ?? "").Contains("F9 / Ctrl+Enter")).Should().BeFalse($"в сенсорном режиме подсказок клавиш нет ({tag})");
            var rows = FullyVisibleRows(window);
            rows.Count.Should().BeGreaterThanOrEqualTo(3, $"в сенсорном режиме видно не меньше 3 строк ({tag})");
            rows[0].Bounds.Height.Should().BeLessThanOrEqualTo(74, $"строка в одну линию, около 60–70 px ({tag})");
            foreach (var c in rows[0].GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && (c is Button || c is TextBox { Tag: "qty" or "purchase" or "sale" or "name" }) && c.TemplatedParent is null))
                c.Bounds.Height.Should().BeGreaterThanOrEqualTo(43.5, $"цель касания не меньше 44 px: {c.GetType().Name} ({tag})");
            OverlapProbe.Find(rows[0]).Should().BeEmpty($"поля строки не налезают ({tag})");
        }
        finally
        {
            TouchFit.ResetForTests();
            window.Close();
            UiShot.Pump();
            RestorePrefs();
        }
    }

    [AvaloniaFact]
    public async Task KeysHint_OneLine_And_HiddenInTouchMode()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsolatePrefs();
        var (window, _) = OpenKassa(1366, 768, 3);
        try
        {
            var hint = window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => (t.Text ?? "").Contains("F9"));
            hint.Should().NotBeNull("строка подсказок клавиш есть на обычном экране");
            hint!.TextWrapping.Should().Be(Avalonia.Media.TextWrapping.NoWrap, "одна строка с обрезкой");
            hint.Bounds.Height.Should().BeLessThan(22, "высота одной строки");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            RestorePrefs();
        }
    }
}

/// <summary>2026-12-11 (решение владельца): компактная «Приёмка» — для ВСЕХ тарифов («Старт», «Мини», «Своё», «Стандарт»), а платные пункты на «Старте» без купленного модуля скрыты (не с замком):
/// загрузка накладной из файла (перенос данных), «Ценники» (этикетки и весы), «Срок годности и партия» (stock_pro). С модулем и на «Стандарте» — на месте.</summary>
[Collection("UiScenarios")]
public sealed class ReceivingCompactTariffUiTests : IDisposable
{
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly CompanyDto? _company = CompanyInfoService.LastCompany;
    private readonly string? _plan = UserPreferences.Instance.LastKnownPlanName;
    private readonly string? _account = UserPreferences.Instance.LastDataAccountKey;
    private readonly bool _isOwner = AppMode.IsOwner;
    private readonly bool _sections = AppMode.OwnerSectionsInKassa;

    public ReceivingCompactTariffUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        IsolatePrefs();
    }

    public void Dispose()
    {
        RestorePrefs();
        ServerAddons.DirOverride = null;
        ServerAddons.ResetMemory();
        UserPreferences.Instance.LastDataAccountKey = _account;
        try { Directory.Delete(_addonsDir, true); } catch { /* временная папка */ }
        FuncModules.Reset();
        IsOwnerProp.SetValue(null, _isOwner);
        AppMode.OwnerSectionsInKassa = _sections;
        UserPreferences.Instance.LastKnownPlanName = _plan;
        LastCompany.SetValue(null, _company);
        ServerCapabilities.SetPlanForTests(null);
        ServerCapabilities.ResetMemoryForTests();
    }

    private static string _dir = "";

    private static void IsolatePrefs()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "rcv-tariff-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
        ReceivingViewPrefs.FileOverride = Path.Combine(_dir, "receiving-view.json");
        ReceivingViewPrefs.ResetForTests();
    }

    private static void RestorePrefs()
    {
        ReceivingViewPrefs.FileOverride = null;
        ReceivingViewPrefs.ReloadForTests();
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static void Plan(string code, string name)
    {
        IsOwnerProp.SetValue(null, false);
        AppMode.OwnerSectionsInKassa = false;
        UserPreferences.Instance.LastKnownPlanName = name;
        LastCompany.SetValue(null, new CompanyDto { Id = "fake-company-1", SubscriptionPlanName = name, Features = new List<string>(), CanViewShowcase = true });
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null, new PlanLimits(null, null, null), null, null));
        // «Мини» и «Своё» закрывают платное, только когда список купленного получен с сервера (TariffGate.PaidOnlyIfBought) — пустой список, как у нового клиента
        _addonsDir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "rcv-addons-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_addonsDir);
        ServerAddons.DirOverride = _addonsDir;
        UserPreferences.Instance.LastDataAccountKey = AppPaths.CompanyKey("fake-company-1");
        File.WriteAllText(Path.Combine(_addonsDir, "server-addons.json"),
            "{\"v\":1,\"account\":\"" + AppPaths.CompanyKey("fake-company-1") + "\",\"loadedAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\",\"items\":[]}");
        ServerAddons.ReloadFromDiskForStand();
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.ExpiryBatches); // после смены ключа аккаунта: признак «срок годности и партия» включён на сервере
    }

    private static string _addonsDir = "";

    /// <summary>Модули сервера: <paramref name="source"/> — «added» (куплен), «legacy» (льгота по старым условиям: на «Старте» не действует, на «Мини»/«Своё» действует), для выключенного — «off».</summary>
    private static void Modules(bool stockPro, bool labels, string source = "added")
    {
        string Item(string id, bool on) => "{\"id\":\"" + id + "\",\"enabled\":" + (on ? "true" : "false") + ",\"source\":\"" + (on ? source : "off") + "\",\"free_on_plan\":false,\"monthly\":\"200.00\"}";
        using var doc = System.Text.Json.JsonDocument.Parse("{\"plan\":\"start\",\"items\":[" + Item("stock_pro", stockPro) + "," + Item("labels_scales", labels) + "]}");
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(doc.RootElement.Clone()));
    }

    [AvaloniaTheory]
    [InlineData("start", "Старт", false, false, true)]
    [InlineData("mini", "Мини", false, false, true)]
    [InlineData("custom", "Своё", false, false, true)]
    [InlineData("start", "Старт", true, true, false)]
    [InlineData("standard", "Стандарт", false, false, false)]
    // льгота legacy: на «Старте» не действует (пункты скрыты), на «Мини» и «Своё» — открывает пункты
    [InlineData("start", "Старт", true, true, true, "legacy")]
    [InlineData("mini", "Мини", true, true, false, "legacy")]
    [InlineData("custom", "Своё", true, true, false, "legacy")]
    public async Task CompactLayout_AllPlans_PaidItemsHiddenOnStartWithoutModules(string code, string name, bool stockPro, bool labels, bool hidden, string source = "added")
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Plan(code, name);
        Modules(stockPro, labels, source);
        var tag = $"{name} stock_pro={stockPro} labels={labels} source={source}";
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiDrive.Find<TabControl>(window, "WarehouseTabs").SelectedItem = UiDrive.Find<TabItem>(window, "ReceivingTabItem");
            UiShot.Settle();
            var vm = (WarehouseViewModel)window.DataContext!;
            vm.ReceivingLines.Clear();
            for (var i = 1; i <= 20; i++)
                vm.ReceivingLines.Add(Known(i));
            UiShot.Settle(10);
            // компактная раскладка есть на любом тарифе: «Параметры», панель скрыта, строки в одну линию, много строк видно
            UiDrive.Find<Button>(window, "ReceivingParamsButton").IsEffectivelyVisible.Should().BeTrue(tag);
            UiDrive.Find<Border>(window, "ReceivingParamsPanel").IsVisible.Should().BeFalse(tag);
            FullyVisibleRows(window).Count.Should().BeGreaterThanOrEqualTo(6, $"на любом тарифе видно не меньше 6 строк ({tag})");
            RcvCards.Cards(window)[0].Bounds.Height.Should().BeLessThanOrEqualTo(60, tag);

            UiDrive.Click(window, UiDrive.Find<Button>(window, "ReceivingParamsButton"));
            UiShot.Settle(6);
            var labelsBtn = UiDrive.Find<Button>(window, "ReceivingOpenLabelsButton");
            var invoiceVisible = window.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "ReceivingInvoiceImportButton" && b.IsEffectivelyVisible);
            if (hidden)
            {
                labelsBtn.IsEffectivelyVisible.Should().BeFalse($"«Ценники» скрыты без «Этикетки и весы» / «Склад Pro» ({tag})");
                invoiceVisible.Should().BeFalse($"загрузки накладной из файла нет ({tag})");
            }
            else if (code == "standard" || labels)
                labelsBtn.IsEffectivelyVisible.Should().Be(ReceiptLabelsUi.Supported, $"«Ценники» на месте ({tag})");
            UiDrive.AllText(window).Should().NotContain(PaidToolGate.LockMark, $"в «Параметрах» нет замков — платное скрыто, а не закрыто ({tag})");

            // «Срок годности и партия» — только в раскрытой строке и только если открыт
            var line = vm.ReceivingLines[0];
            RcvCards.Expand(RcvCards.Card(window, line));
            UiShot.Settle(4);
            var batch = RcvCards.Card(window, line).GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Tag, "rcv-batch") && b.IsEffectivelyVisible);
            if (hidden)
                batch.Should().BeFalse($"«Срок годности и партия» скрыта без «Склада Pro» ({tag})");
            else
                batch.Should().BeTrue($"«Срок годности и партия» на месте ({tag})");
            OverlapProbe.Find(UiDrive.Find<Border>(window, "ReceivingTabBorder")).Should().BeEmpty(tag);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    private static ReceivingLineVm Known(int i)
    {
        var tile = new CatalogProductTileVm("tr" + i, "Товар тарифной проверки № " + i, "130 сом", false) { Barcode = (4600000200000 + i).ToString(), Unit = "шт", Quantity = 3, PurchasePrice = 100 };
        var line = PurchaseReceivingService.FromTile(tile, 1);
        line.EnableReceivingPricing();
        line.PurchasePrice = 100;
        line.SalePrice = 130;
        return line;
    }

    private static List<Border> FullyVisibleRows(Window window)
    {
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "ReceivingCardsScroll");
        var top = scroll.TranslatePoint(default, window)!.Value.Y;
        var bottom = top + scroll.Bounds.Height;
        return RcvCards.Cards(window)
            .Where(c => c.TranslatePoint(default, window)!.Value.Y >= top - 0.5 && c.TranslatePoint(default, window)!.Value.Y + c.Bounds.Height <= bottom + 0.5)
            .ToList();
    }
}
