using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-20 (ТЗ «Мясной отдел», М1–М3): окно набора, редактор наборов, кнопки суммы в «Взвесить» (вкладка «По сумме») и полоса «Окупаемость» над каталогом.
/// Поля не налезают и не обрезаются: 1024×768, 1366×768, 1920×1080; обычная и сенсорная тема, ru / ky / uz / en / tr; состояния «пусто / с данными / модуль выключен».
/// Наборы и настройки — во временной папке, настоящие файлы не трогаем.</summary>
[Collection("UiScenarios")]
public sealed class MeatCounterUiTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "meat-counter-ui-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly Func<bool> _exact = WeighedAmount.Enabled;

    public MeatCounterUiTests()
    {
        TestHost.Ensure();
        Directory.CreateDirectory(_dir);
        MeatCounterSettings.ResetForTests();
        MeatCounterSettings.DirOverride = _dir;
        MeatCounterSettings.CompanyIdOverride = "ui-meat";
        MeatCounterFeature.ResetForTests();
        MeatPaybackFeed.ResetForTests();
        MeatSets.ResetChangedForTests();
        MeatCounterStrip.ResetSessionForTests();
        ServerCarcasses.ResetForTests();
        WeighedAmount.Enabled = () => true;
    }

    public void Dispose()
    {
        WeighedAmount.Enabled = _exact;
        MeatCounterSettings.ResetForTests();
        MeatCounterFeature.ResetForTests();
        MeatPaybackFeed.ResetForTests();
        MeatSets.ResetChangedForTests();
        MeatCounterStrip.ResetSessionForTests();
        ServerCarcasses.ResetForTests();
        TouchFit.ResetForTests(); // 2026-12-21: после теста режим «выключен», как у остальных тестов сенсорного режима
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    /// <summary>Три размера × обычная/сенсорная тема × ru, ky, uz (длинные подписи), en, tr.</summary>
    public static IEnumerable<object[]> Matrix() =>
        from s in NewWindowCheck.Screens
        from v in new (UiTheme Theme, AppLanguage Lang)[]
        {
            (UiTheme.Light, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Kyrgyz), (UiTheme.Touch, AppLanguage.Uzbek),
            (UiTheme.Light, AppLanguage.English), (UiTheme.Light, AppLanguage.Turkish),
        }
        select new object[] { s.Width, s.Height, v.Theme, v.Lang };

    private static readonly Dictionary<string, MeatSetProduct> Catalog = new()
    {
        ["lamb"] = new("lamb", "Баранина мякоть на косточке для плова", 650.55m, true, 12m),
        ["fat"] = new("fat", "Курдюк", 300m, true, 0.1m),
        ["pcs"] = new("pcs", "Зира", 45m, false, 20m),
    };

    private static MeatSetProduct? Find(string id) => Catalog.GetValueOrDefault(id);

    private static MeatSet Pilaf(bool withMissing = true)
    {
        var set = new MeatSet
        {
            Id = "s1",
            Name = "Набор для плова на большую семью с длинным названием",
            Lines =
            {
                new MeatSetLine { ProductId = "lamb", Name = "Баранина мякоть на косточке для плова", Quantity = 1.5m },
                new MeatSetLine { ProductId = "fat", Name = "Курдюк", Quantity = 0.2m },
                new MeatSetLine { ProductId = "pcs", Name = "Зира", Quantity = 2m },
            },
        };
        if (withMissing)
            set.Lines.Add(new MeatSetLine { ProductId = "gone", Name = "Удалённый товар с очень длинным названием для проверки обрезания", Quantity = 0.5m });
        return set;
    }

    private static void Save(params MeatSet[] sets) => MeatSets.Save(sets);

    private static MeatCarcassFigures Carcass(decimal bought, decimal soldRevenue) =>
        new("c1", "Т-1", "Говядина", new DateTime(2026, 12, 1), true, 250m, bought, 120m, soldRevenue, 30000m, 130m, 0m, 0m, 0m, soldRevenue - 30000m, []);

    // ------------------------------------------------------------------ окно набора

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task SetWindow_WithMissingProduct_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => new MeatSetWindow(Pilaf(), Find, canEdit: true), "meat-set", theme, lang, new UiSize(w, h), after: async window =>
        {
            // убавили/прибавили и ввели свой вес — суммы пересчитались, поля не налезают
            var set = (MeatSetWindow)window;
            set.NudgeForTests(0, +1);
            set.SetQuantityForTests(1, "12,345");
            UiShot.Settle(4);
            await Task.CompletedTask;
        });
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task SetWindow_AllMissing_And_ManyLines_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var gone = new MeatSet { Id = "s2", Name = "Пустой", Lines = { new MeatSetLine { ProductId = "x", Name = "Нет такого", Quantity = 1m } } };
        await NewWindowCheck.Check(() => new MeatSetWindow(gone, Find, canEdit: false), "meat-set-missing", theme, lang, new UiSize(w, h));
        var many = new MeatSet { Id = "s3", Name = "Большой набор" };
        for (var i = 0; i < 18; i++)
            many.Lines.Add(new MeatSetLine { ProductId = i % 2 == 0 ? "lamb" : "pcs", Name = "Строка " + i, Quantity = 1m });
        await NewWindowCheck.Check(() => new MeatSetWindow(many, Find, canEdit: true), "meat-set-many", theme, lang, new UiSize(w, h));
    }

    // ------------------------------------------------------------------ редактор наборов

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task SetsEditor_WithSets_AndEmpty_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => new MeatSetsEditorDialog(new[] { Pilaf(), new MeatSet { Id = "s9", Name = "Для шашлыка" } }), "meat-sets-editor", theme, lang, new UiSize(w, h));
        await NewWindowCheck.Check(() => new MeatSetsEditorDialog(Array.Empty<MeatSet>()), "meat-sets-editor-empty", theme, lang, new UiSize(w, h));
    }

    // ------------------------------------------------------------------ кнопки суммы в «Взвесить»

    private static void OpenAmountTab(WeighedProductDialog window)
    {
        window.FindControl<Button>("ByAmountTab")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(6, 30);
    }

    private static List<Button> PresetButtons(Window window) =>
        window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("NumBtn") && b.Tag is string t && (t is "100" or "300" or "500" or "1000" or "2000")).ToList();

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task WeighDialog_AmountPresets_ModuleOn_FitsAndFill(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        MeatCounterFeature.ForTests = true;
        await NewWindowCheck.Check(() => new WeighedProductDialog("Баранина мякоть", "650,55 сом", null), "meat-presets", theme, lang, new UiSize(w, h), after: async window =>
        {
            var dialog = (WeighedProductDialog)window;
            OpenAmountTab(dialog);
            var presets = PresetButtons(dialog).Where(b => b.IsVisible).ToList();
            presets.Count.Should().Be(5, "пять кнопок суммы по умолчанию: 100 300 500 1000 2000");
            presets.Should().OnlyContain(b => b.Bounds.Height >= 47.5 && b.Bounds.Width >= 40, "сенсорная цель не меньше 48 px по высоте");
            presets[2].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(6, 30);
            dialog.FindControl<TextBox>("WeightBox")!.Text.Should().Be("500", "кнопка подставила сумму в поле");
            await Task.CompletedTask;
        });
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task WeighDialog_AmountPresets_ModuleOff_NoPresetRow(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        MeatCounterFeature.ForTests = false;
        await NewWindowCheck.Check(() => new WeighedProductDialog("Баранина мякоть", "650,55 сом", null), "meat-presets-off", theme, lang, new UiSize(w, h), after: async window =>
        {
            var dialog = (WeighedProductDialog)window;
            OpenAmountTab(dialog);
            PresetButtons(dialog).Should().BeEmpty("модуль выключен — окно как раньше");
            await Task.CompletedTask;
        });
    }

    // ------------------------------------------------------------------ полоса над каталогом

    private static Window Host(Func<bool> canSeePurchase)
    {
        var strip = new MeatCounterStrip(canSeePurchase);
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 8 };
        panel.Children.Add(strip);
        panel.Children.Add(new TextBlock { Text = "Каталог товаров" });
        return new Window { Content = panel, Title = "meat-strip" };
    }

    /// <summary>2026-12-20: подставляем цифры туш так, чтобы <see cref="MeatPaybackFeed.RefreshAsync"/> их не стирал: модуль «Учёт мяса по тушам» включён, цифры свежие (3 минуты).
    /// Раньше <c>ServerCarcasses.IsAvailable</c> был ложным, RefreshAsync сразу чистил данные, и проверки полосы проходили вхолостую.</summary>
    private static void ShowPayback(params MeatCarcassFigures[] carcasses)
    {
        MeatCounterFeature.ForTests = true;
        ServerCarcasses.ModuleOverrideForTests = true;
        MeatPaybackFeed.SetForTests(carcasses.Length == 0 ? new[] { Carcass(52000m, 31200m) } : carcasses);
    }

    private static string Flat(string text) => new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray());

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Strip_WithSetsAndPayback_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        MeatCounterFeature.ForTests = true;
        Save(Pilaf(), new MeatSet { Id = "s2", Name = "Для шашлыка", Lines = { new MeatSetLine { ProductId = "lamb", Name = "Баранина", Quantity = 1m } } },
            new MeatSet { Id = "s3", Name = "Суповой набор очень длинное название набора", Lines = { new MeatSetLine { ProductId = "pcs", Name = "Зира", Quantity = 1m } } });
        ShowPayback();
        TouchFit.Register(); // 2026-12-21: сосед по прогону мог оставить режим «выключен» (TouchFit.ResetForTests) — включаем явно, иначе ForcedForTests игнорируется и кнопки 32 px
        TouchFit.ForcedForTests = theme == UiTheme.Touch; // 2026-12-20: сенсорный режим — кнопки ≥ 48 px, с мышью строки по 32 px
        await NewWindowCheck.Check(() => Host(() => true), "meat-strip", theme, lang, new UiSize(w, h), after: async window =>
        {
            var strip = window.GetVisualDescendants().OfType<MeatCounterStrip>().Single();
            strip.IsVisible.Should().BeTrue();
            window.GetVisualDescendants().OfType<Button>().Count(b => b.Classes.Contains("main-outline")).Should().Be(3, "плитка на каждый набор");
            var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("main-outline") || b.Classes.Contains("main-ghost")).ToList();
            buttons.Should().NotBeEmpty();
            buttons.Should().OnlyContain(b => b.Bounds.Height >= (theme == UiTheme.Touch ? 47.5 : 31.5), "палец — не меньше 48 px, мышь — 32 px");
            if (theme != UiTheme.Touch)
                strip.Bounds.Height.Should().BeLessThan(90, "с мышью полоса не съедает больше ~70 px над каталогом (было ~110)");
            await Task.CompletedTask;
        });
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Strip_NoPurchaseRight_ShowsKilogramsOnly(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        ShowPayback();
        TouchFit.Register(); // 2026-12-21: см. выше
        TouchFit.ForcedForTests = theme == UiTheme.Touch;
        await NewWindowCheck.Check(() => Host(() => false), "meat-strip-cashier", theme, lang, new UiSize(w, h), after: async window =>
        {
            window.GetVisualDescendants().OfType<MeatCounterStrip>().Single().IsVisible.Should().BeTrue("строка окупаемости с килограммами показана (данные не стёрты)");
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => Flat(t.Text ?? "")).ToList();
            texts.Should().Contain(t => t.Contains("120кг") || t.Contains("120kg") || t.Contains("130кг") || t.Contains("130kg"), "кассир видит килограммы: на складе 130, продано 120");
            texts.Should().NotContain(t => t.Contains("52000") || t.Contains("31200"), "кассир не видит денег закупки");
            window.GetVisualDescendants().OfType<ProgressBar>().Should().BeEmpty();
            await Task.CompletedTask;
        });
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Strip_Owner_SeesPurchaseSum(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        ShowPayback();
        TouchFit.Register(); // 2026-12-21: см. выше
        TouchFit.ForcedForTests = theme == UiTheme.Touch;
        await NewWindowCheck.Check(() => Host(() => true), "meat-strip-owner", theme, lang, new UiSize(w, h), after: async window =>
        {
            window.GetVisualDescendants().OfType<MeatCounterStrip>().Single().IsVisible.Should().BeTrue();
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => Flat(t.Text ?? "")).ToList();
            texts.Should().Contain(t => t.Contains("52000"), "владелец видит сумму закупки");
            texts.Should().Contain(t => t.Contains("31200"), "и сколько продано");
            window.GetVisualDescendants().OfType<ProgressBar>().Should().HaveCount(1, "индикатор Y/X");
            await Task.CompletedTask;
        });
    }

    /// <summary>2026-12-20: «✕» кассира прячет строку только до перезапуска кассы и настройку компании не пишет; постоянное скрытие — настройка модуля (<see cref="MeatCounterSettings.PaybackHidden"/>).</summary>
    [AvaloniaFact]
    public async Task Strip_CloseButton_HidesOnlyInMemory_NotForTheCompany()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        ShowPayback();
        var window = Host(() => true);
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
            window.GetVisualDescendants().OfType<ProgressBar>().Should().HaveCount(1);
            var close = window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("main-ghost"));

            close.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(4);

            window.GetVisualDescendants().OfType<ProgressBar>().Should().BeEmpty("строка спрятана");
            MeatCounterSettings.PaybackHidden.Should().BeFalse("для компании ничего не записано — после перезапуска кассы строка вернётся");
            File.Exists(MeatCounterSettings.FilePath).Should().BeFalse("файл настроек «✕» не трогает");

            // владелец переключил настройку модуля туда-обратно — строка снова видна
            MeatCounterSettings.PaybackHidden = true;
            MeatCounterSettings.PaybackHidden = false;
            UiShot.Settle(4);
            window.GetVisualDescendants().OfType<ProgressBar>().Should().HaveCount(1, "владелец вернул строку настройкой модуля");

            MeatCounterSettings.PaybackHidden = true; // постоянное скрытие — полоса реагирует на смену настройки
            UiShot.Settle(4);
            window.GetVisualDescendants().OfType<ProgressBar>().Should().BeEmpty();
        }
        finally { window.Close(); UiShot.Pump(); }
    }

    [AvaloniaFact]
    public async Task Strip_ModuleOff_And_NoData_AreInvisible()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Save(Pilaf());
        MeatPaybackFeed.SetForTests([Carcass(52000m, 31200m)]);
        MeatCounterFeature.ForTests = false;
        var window = Host(() => true);
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
            var strip = window.GetVisualDescendants().OfType<MeatCounterStrip>().Single();
            strip.IsVisible.Should().BeFalse("модуль выключен — полосы нет");

            MeatCounterFeature.ForTests = true;
            Save();
            MeatPaybackFeed.SetForTests(null);
            strip.Rebuild();
            UiShot.Settle(4);
            strip.IsVisible.Should().BeFalse("нет наборов и нет данных по тушам — полосы нет");

            Save(Pilaf());
            strip.Rebuild();
            strip.IsVisible.Should().BeTrue("наборы есть — плитки показаны");

            MeatCounterSettings.SetPaybackHidden(true);
            MeatPaybackFeed.SetForTests([Carcass(52000m, 31200m)]);
            strip.Rebuild();
            window.GetVisualDescendants().OfType<ProgressBar>().Should().BeEmpty("«скрыть» запомнено — окупаемости нет");
        }
        finally { window.Close(); UiShot.Pump(); }
    }
}
