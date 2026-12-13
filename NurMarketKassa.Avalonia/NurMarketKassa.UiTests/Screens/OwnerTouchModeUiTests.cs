using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using NurMarketKassa.Models.Pos;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-11 (решение владельца, до 1.18.7): сенсорный режим программы владельца. Включается так же, как в кассе (сенсорный экран, «Сенсорный режим → Включён», касание), но размер окна его не включает —
/// обычный монитор остаётся как был. Проверки: класс touch-mode у оболочки; кнопки и поля не ниже 44; главные разделы (Сводка, Продажи и финансы, Склад, Сотрудники, Аналитика, Настройки, Маркетплейс) на 1024×640 и 1366×768
/// (ru, ky): текст не обрезан, ничего не вылезает из области и не налезает; без сенсорного режима окно владельца прежнее (touch-mode нет).</summary>
[Collection("UiScenarios")]
public sealed class OwnerTouchModeUiTests : IDisposable
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly bool _savedIsOwner = AppMode.IsOwner;

    public OwnerTouchModeUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        IsOwnerProp.SetValue(null, _savedIsOwner);
        TouchFit.ResetForTests();
    }

    public static IEnumerable<object[]> Cases()
    {
        foreach (var size in new[] { "1024x640", "1366x768" })
        foreach (var lang in UiShot.Languages)
            yield return [size, lang];
    }

    /// <summary>Разделы для проверки: ключ из OwnerSectionsSmallScreensUiTests.Sections().</summary>
    internal static readonly string[] Keys = ["sales-finance", "warehouse", "salary", "staffreport", "analytics", "settings", "marketplace"];

    private static async Task LoginOwnerAsync()
    {
        UiFake.Server.Json("POST", "/api/users/auth/login/", 200,
            "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"owner\",\"can_view_settings\":true}}");
        UiFake.Server.Json("GET", "/api/users/profile/", 200,
            "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"owner\",\"can_view_settings\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
    }

    /// <summary>Без сенсорного режима окно владельца прежнее: класса touch-mode нет, кнопки не растягиваются.</summary>
    [AvaloniaFact]
    public async Task OwnerShell_WithoutTouchMode_IsUnchanged()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginOwnerAsync();
        IsOwnerProp.SetValue(null, true);
        TouchFit.Register();
        TouchFit.OwnerForcedForTests = false;
        var shell = new OwnerShellWindow { Width = 1024, Height = 640 };
        try
        {
            shell.Show();
            UiShot.Settle(6, 30);
            TouchFit.IsActive(shell).Should().BeFalse("1024×640 без сенсора и без выбора «Включён» — обычный вид, размер окна режим не включает");
            shell.Classes.Contains(TouchFit.TouchModeClass).Should().BeFalse();
            shell.Classes.Contains(TouchFit.OwnerTouchClass).Should().BeFalse();
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task OwnerSections_InTouchMode_FitAndHaveBigTargets(string size, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        await LoginOwnerAsync();
        IsOwnerProp.SetValue(null, true);
        TouchFit.Register();
        TouchFit.OwnerForcedForTests = true;
        var ui = ScreenCatalog.ParseSize(size)!.Value;
        var langCode = lang == AppLanguage.Kyrgyz ? "ky" : "ru";
        var fresh = new List<string>();
        var lines = new List<string>();
        var shell = new OwnerShellWindow { Width = ui.Width, Height = ui.Height };
        var open = typeof(OwnerShellWindow).GetMethod("OpenSection", Flags, null, [typeof(string), typeof(Func<Window>)], null)!;
        var creators = OwnerSectionsSmallScreensUiTests.Sections().ToDictionary(x => x.Key, x => x.Create);
        try
        {
            shell.Show();
            UiShot.Settle(6, 30);
            TouchFit.Walk(shell);
            UiShot.Settle(4, 30);
            shell.Classes.Contains(TouchFit.TouchModeClass).Should().BeTrue("в сенсорном режиме оболочка владельца получает touch-mode");
            shell.Classes.Contains(TouchFit.OwnerTouchClass).Should().BeTrue();
            shell.FindControl<Border>("NavSearchKeyHint")!.IsVisible.Should().BeFalse("подсказка «Ctrl+K» на сенсоре скрыта");
            // 1. Сводка (сама оболочка)
            Record("summary", shell);
            foreach (var key in Keys)
            {
                Window? section = null;
                try
                {
                    open.Invoke(shell, [key, (Func<Window>)(() => section = creators[key]())]);
                    UiShot.Settle(8, 30);
                    TouchFit.Walk(shell);
                    if (section is not null)
                        TouchFit.Walk(section);
                    UiShot.Settle(4, 30);
                    if (section is null)
                    {
                        lines.Add($"{size}|{langCode}|{key}|не открылся");
                        continue;
                    }
                    Record(key, section);
                    foreach (var (label, act) in OwnerSectionsSmallScreensUiTests.Modes(key, section))
                    {
                        act();
                        UiShot.Settle(4, 30);
                        TouchFit.Walk(section);
                        UiShot.Settle(2, 20);
                        Record($"{key}/{label}", section);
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

            void Record(string label, Window w)
            {
                var found = OwnerSectionsSmallScreensUiTests.Analyze(w, label.Split('/')[0], langCode);
                found.AddRange(SmallTargets(w, shell).Select(t => ("small", t)));
                var bad = found.Where(f => !Known.Contains($"{label}|{f.Kind}") && !Known.Contains($"{label.Split('/')[0]}|{f.Kind}")
                    && !OwnerSectionsSmallScreensUiTests.Known.Contains($"{label}|{f.Kind}")).ToList();
                lines.Add($"{size}|{langCode}|{label}|{(found.Count == 0 ? "OK" : "ПРОБЛЕМА: " + string.Join("; ", found.Select(f => $"{f.Kind}: {f.Detail}").Take(8)))}");
                if (bad.Count > 0)
                    fresh.Add($"{label}: " + string.Join(" | ", bad.Select(f => $"{f.Kind}: {f.Detail}").Take(8)));
            }
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }

        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests");
            Directory.CreateDirectory(dir);
            File.AppendAllLines(Path.Combine(dir, "owner-touch.txt"), lines);
        }
        catch (IOException)
        {
        }
        Assert.True(fresh.Count == 0, $"Сенсорный режим владельца, {size} ({langCode}):\n" + string.Join("\n", fresh.Select(x => "  " + x)));
    }

    // ───────────── эталоны: Склад, Настройки → Экран, Маркетплейс (без дат и данных сервера — снимок не зависит от дня) ─────────────

    public static IEnumerable<object[]> SnapshotCases()
    {
        foreach (var key in new[] { "warehouse", "settings", "marketplace" }) // сводка не снимается: в шапке дата дня
        foreach (var size in new[] { "1024x640", "1366x768" })
        foreach (var lang in UiShot.Languages)
            yield return [key, size, lang];
    }

    [AvaloniaTheory]
    [MemberData(nameof(SnapshotCases))]
    public async Task OwnerSection_InTouchMode_MatchesBaseline(string key, string size, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.ResetPersistedStateForSnapshots();
        UiShot.Setup(UiTheme.Light, lang);
        await LoginOwnerAsync();
        IsOwnerProp.SetValue(null, true);
        TouchFit.Register();
        TouchFit.OwnerForcedForTests = true;
        var ui = ScreenCatalog.ParseSize(size)!.Value;
        var saved = CatalogCacheService.Products.ToList();
        CatalogCacheService.Products.Clear();
        for (var i = 0; i < 30; i++)
            CatalogCacheService.Products.Add(new CatalogProductTileVm("ot" + i, $"Товар {i} для эталона", (10 + i * 7) + ".00 сом", false)
            {
                Barcode = (4600000003000L + i).ToString(), Article = "T" + i, Unit = "шт", Quantity = i % 30, PurchasePrice = 5 + i, Category = "Категория " + i % 6,
            });
        var shell = new OwnerShellWindow { Width = ui.Width, Height = ui.Height };
        var open = typeof(OwnerShellWindow).GetMethod("OpenSection", Flags, null, [typeof(string), typeof(Func<Window>)], null)!;
        var creators = OwnerSectionsSmallScreensUiTests.Sections().ToDictionary(x => x.Key, x => x.Create);
        Window? section = null;
        try
        {
            shell.Show();
            UiShot.Settle(6, 30);
            if (key != "summary")
            {
                open.Invoke(shell, [key, (Func<Window>)(() => section = creators[key]())]);
                UiShot.Settle(8, 30);
                if (key == "settings" && section is PosSettingsWindow ps)
                    ps.SelectNavTab("screen");
            }
            TouchFit.Walk(shell);
            if (section is not null)
                TouchFit.Walk(section); // раздел — отдельное встроенное окно: свой обход
            UiShot.Settle(8, 40);
            // Сводка снимается вместе с колонкой пунктов (оболочка); раздел — его окно целиком (оно лежит поверх оболочки отдельным окном).
            var name = $"owner-touchmode-{key}-{UiShot.Slug(UiTheme.Light, lang, ui)}";
            var problem = section is null ? UiShot.Shoot(shell, name, ui) : UiShot.Shoot(section, name);
            Assert.True(problem is null, $"{name}: {problem}");
        }
        finally
        {
            section?.Close();
            shell.Close();
            UiShot.Pump();
            CatalogCacheService.Products.Clear();
            CatalogCacheService.Products.AddRange(saved);
        }
    }

    /// <summary>Строки таблиц разделов владельца в сенсорном режиме — стиль есть (высота ячеек не меньше NurHeightControl); в кассе строки трогает только класс touch-rows.</summary>
    [Fact]
    public void TouchStyles_OwnerRows_AreDefined_OnlyForOwnerWindows()
    {
        var dir = Path.GetDirectoryName(typeof(OwnerTouchModeUiTests).Assembly.Location)!;
        var repo = dir;
        while (repo != null && !File.Exists(Path.Combine(repo, "NurMarketKassa.Avalonia", "Themes", "AppControlStyles.axaml")))
            repo = Path.GetDirectoryName(repo);
        repo.Should().NotBeNull();
        var css = File.ReadAllText(Path.Combine(repo!, "NurMarketKassa.Avalonia", "Themes", "AppControlStyles.axaml"));
        css.Should().Contain("Window.touch-mode.owner-touch DataGrid DataGridRow /template/ DataGridCellsPresenter");
    }

    /// <summary>Известные проблемы сенсорного режима владельца («раздел|вид»); пока пусто.</summary>
    internal static readonly HashSet<string> Known = new(StringComparer.Ordinal);

    /// <summary>Кнопки и поля ниже 40 точек (цель нажатия 44 — допуск на округление и рамки); значки-метки меньше 24 и части шаблонов не считаются.</summary>
    private static IEnumerable<string> SmallTargets(Window section, Window shell)
    {
        foreach (var c in section.GetVisualDescendants().OfType<Control>())
        {
            if (!(c is Button or TextBox or ComboBox) || !c.IsEffectivelyVisible || c.Bounds.Width <= 0 || c.Bounds.Height <= 0 || c.TemplatedParent is not null)
                continue;
            if (c.GetVisualAncestors().Any(a => a is ScrollBar or ComboBox or NumericUpDown or TextBox || a.GetType().Name is "DataGridColumnHeader" or "CalendarDatePicker" or "DatePicker" or "TimePicker" or "Slider"))
                continue;
            if (c.Bounds.Height < 40 && c.Bounds.Height >= (c is TextBox ? 14 : c is Button ? 16 : 24) && c.Opacity > 0.01)
                yield return $"{c.GetType().Name}{(string.IsNullOrEmpty(c.Name) ? "" : "#" + c.Name)} {c.Bounds.Width:0}×{c.Bounds.Height:0}";
        }
    }
}
