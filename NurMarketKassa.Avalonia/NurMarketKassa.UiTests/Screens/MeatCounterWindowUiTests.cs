using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Controls;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-20 (ТЗ «Мясной отдел», М4/М5): окно «Мясной отдел» программы владельца на подставных данных. (1) Раскладка на 1024×768, 1366×768 и 1920×1080 в пяти языках на всех вкладках:
/// поля и подписи не налезают и не обрезаны — с данными, без частей туши, без данных, без выбранных категорий, без права на закупку, без модуля. (2) Без модуля цифр нет. (3) Без права на закупку нет прибыли и себестоимости.
/// (4) Схема разделки есть у туши с частями, у туши без частей — «Части ещё не внесены»; ползунок меняет «разбор». (5) «Сохранить» пишет настройки, неверные кнопки — ошибка и не пишет.</summary>
[Collection("UiScenarios")]
public sealed class MeatCounterWindowUiTests
{
    private static readonly UiSize[] Sizes = [new(1024, 768), new(1366, 768), new(1920, 1080)];
    private static readonly DateTime Today = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Local);

    public MeatCounterWindowUiTests() => TestHost.Ensure();

    public static IEnumerable<object[]> Matrix() =>
        new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek }
            .SelectMany(l => new[] { "data", "noparts", "empty", "nocats", "nopurchase", "locked" }
                .SelectMany(s => new[] { 0, 1, 2 }.Select(tab => new object[] { s, tab, l })));

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", AppLanguage.English => "en", AppLanguage.Turkish => "tr", _ => "ru" };

    private static readonly MeatProductInfo[] Products =
    [
        new("p1", "Говядина лопатка на кости длинное название для проверки", "Мясо", true, 42.5m, 420m),
        new("p2", "Баранина охлаждённая", "Мясо", true, 18.25m, 520m),
        new("p3", "Фарш говяжий (лоток)", "Мясо", false, 12m, 310m),
        new("p4", "Молоко", "Молочка", false, 30m, 70m),
    ];

    private static MeatCarcassFigures Carcass(bool withParts) => new(
        "c1", "Т-17", "Говяжья туша", Today.Date, false, 210m, 88_000m, 150m, 120_000m, 70_000m, 48m, 12m, 5_000m, 5.7m, 37_000m,
        withParts
            ?
            [
                new("Вырезка", 6m, MeatZone.Pulp), new("Лопатка без кости", 40m, MeatZone.Pulp), new("Окорок на кости", 60m, MeatZone.OnBone),
                new("Рёбра", 30m, MeatZone.OnBone), new("Кости", 38m, MeatZone.BonesFatLoss), new("Жир", 22m, MeatZone.BonesFatLoss),
            ]
            : []);

    private static MeatReportInput Input(string state, bool canSee) => state switch
    {
        "empty" => new(Products, [], 0, ["Мясо"], [], canSee),
        "nocats" => new(Products, [new("p1", "Говядина лопатка на кости длинное название для проверки", 25.5m, 14_000m, 420m)], 6, [], [Carcass(true)], canSee),
        "noparts" => new(Products, Sales(), 18, ["Мясо"], [Carcass(false)], canSee),
        _ => new(Products, Sales(), 18, ["Мясо"], [Carcass(true)], canSee),
    };

    private static List<MeatSaleLine> Sales() =>
    [
        new("p1", "Говядина лопатка на кости длинное название для проверки", 25.5m, 14_000m, 420m),
        new("p2", "Баранина охлаждённая", 9.75m, 7_800m, 520m),
        new("p3", "Фарш говяжий (лоток)", 14m, 6_300m, 310m),
        new("p4", "Молоко", 5m, 400m, 70m),
    ];

    private static (MeatCounterWindow Window, MemoryMeatSettings Settings) Create(string state)
    {
        var settings = new MemoryMeatSettings();
        if (state != "nocats")
            settings.Save(["Мясо"], MeatPresetsText.DefaultSums, MeatPresetsText.DefaultWeights);
        var canSee = state != "nopurchase";
        var options = new MeatCounterOptions(
            () => state != "locked",
            () => canSee,
            settings,
            () => Products,
            (_, _) => Task.FromResult(Input(state, canSee)),
            () => Today,
            _ => { });
        return (new MeatCounterWindow(options), settings);
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public void Window_FitsWithoutOverlapOrClipping(string state, int tab, AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var found = new List<string>();
        foreach (var size in Sizes)
        {
            var (window, _) = Create(state);
            try
            {
                if (state != "locked")
                    window.SelectedTab = tab;
                using (UiShot.Render(window, size)) { }
                UiShot.Settle(8);
                if (tab == 0 && state is ("data" or "noparts" or "nopurchase"))
                {
                    // 2026-12-20: проверяем и раскладку со схемой выбранной туши (разобранной)
                    SelectCarcass(window);
                    if (window.GetVisualDescendants().OfType<Slider>().FirstOrDefault() is { } slider)
                        slider.Value = 1d;
                    UiShot.Settle(6);
                }
                var scope = $"meat-{state}-{tab}|{size.Width}x{size.Height}";
                found.AddRange(FormFieldsOverlapUiTests.FindViolations(window, scope).Select(v => v.Detail));
                found.AddRange(TextClipChecker.Find(window, scope, Code(lang)).Select(v => v.Detail));
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
        found.Should().BeEmpty("поля и подписи не налезают, текст не обрезан (" + state + ", вкладка " + tab + ", " + Code(lang) + "):\n" + string.Join("\n", found.Take(20)));
    }

    private static List<string> Texts(Window w) => w.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();

    // 2026-12-20: окно собрано в коде и не имеет NameScope — FindControl кидает «Could not find parent name scope»; ищем по Name среди потомков.
    private static T? ByName<T>(Window w, string name) where T : Control => w.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    // 2026-12-20: схема рисуется для выбранной туши — как в программе, выбираем карточку нажатием.
    private static void SelectCarcass(Window w)
    {
        var card = w.GetVisualDescendants().OfType<Button>().First(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => (t.Text ?? "").Contains("Т-17")));
        card.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(4);
    }

    private static void Show(Window w)
    {
        using (UiShot.Render(w, new UiSize(1366, 768))) { }
        UiShot.Settle(8);
    }

    [AvaloniaFact]
    public void Without_the_module_only_the_explanation_is_shown()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (window, _) = Create("locked");
        try
        {
            Show(window);
            ByName<TextBlock>(window, "LockedNote").Should().NotBeNull();
            Texts(window).Should().NotContain(t => t.Contains("Говядина") || t.Contains("Т-17"), "без модуля цифр и туш нет");
            window.GetVisualDescendants().OfType<CarcassSchemeControl>().Should().BeEmpty();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Without_the_purchase_right_cost_and_profit_are_hidden()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (withRight, _) = Create("data");
        string[] withRightTexts;
        try
        {
            Show(withRight);
            withRightTexts = Texts(withRight).ToArray();
        }
        finally
        {
            withRight.Close();
            UiShot.Pump();
        }
        withRightTexts.Should().Contain("Прибыль", "с правом прибыль видна");

        var (window, _) = Create("nopurchase");
        try
        {
            Show(window);
            var texts = Texts(window);
            texts.Should().NotContain("Прибыль", "без права колонки и ячейки прибыли нет");
            texts.Should().NotContain("По прибыли");
            texts.Should().NotContain(t => t.StartsWith("Итого") && (t.Contains("прибыль") || t.Contains("закуплено")), "итоги туш без денег закупки и прибыли");
            texts.Should().Contain(t => t.Contains("нет права видеть закупку"), "объяснение, почему денег по тушам нет");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Scheme_is_shown_for_a_carcass_with_parts_and_the_slider_explodes_it()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (window, _) = Create("data");
        try
        {
            Show(window);
            SelectCarcass(window);
            var scheme = window.GetVisualDescendants().OfType<CarcassSchemeControl>().Single();
            scheme.Scheme.Should().NotBeNull();
            scheme.Explode.Should().Be(0d);
            var slider = window.GetVisualDescendants().OfType<Slider>().Single();
            slider.Value = 1d;
            UiShot.Settle(3);
            scheme.Explode.Should().BeApproximately(1d, 0.001, "ползунок «части» разбирает схему");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Carcass_without_parts_says_parts_are_not_entered_yet()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (window, _) = Create("noparts");
        try
        {
            Show(window);
            SelectCarcass(window);
            Texts(window).Should().Contain(t => t.Contains("Части ещё не внесены"));
            window.GetVisualDescendants().OfType<CarcassSchemeControl>().Should().OnlyContain(c => c.Scheme == null, "рисовать нечего: схемы нет");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Unselected_categories_show_the_banner_instead_of_guessing()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (window, settings) = Create("nocats");
        try
        {
            Show(window);
            ByName<TextBlock>(window, "NoCategoriesText").Should().NotBeNull();
            ByName<TextBlock>(window, "NoCategoriesText")!.IsEffectivelyVisible.Should().BeTrue();
            settings.Saves.Should().Be(0, "предложение не сохраняется молча");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Save_writes_the_settings_and_wrong_presets_show_an_error_without_saving()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (window, settings) = Create("data");
        try
        {
            window.SelectedTab = 2;
            Show(window);
            var save = ByName<Button>(window, "SaveSettingsButton")!;
            save.Should().NotBeNull();
            var boxes = window.GetVisualDescendants().OfType<TextBox>().ToList();
            boxes.Should().HaveCount(1, "2026-12-20: поле «Кнопки веса» убрано — окно взвешивания его не читало; осталось только поле суммы");

            boxes[0].Text = "100; abc";
            save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(3);
            settings.Saves.Should().Be(1, "неверная кнопка суммы — ошибка, новой записи нет (одна запись — при создании)");

            boxes[0].Text = "100; 200; 500";
            save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(3);
            settings.Saves.Should().Be(2);
            settings.SumPresets.Should().Equal(100m, 200m, 500m);
            settings.WeightPresets.Should().Equal(MeatPresetsText.DefaultWeights, "кнопки веса окно больше не меняет — остаются как были");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    private static MeatCounterWindow CreateWith(MeatReportInput input, IReadOnlyList<MeatSetSummary>? sets = null, MemoryMeatSettings? settings = null)
    {
        settings ??= new MemoryMeatSettings();
        settings.Save(["Мясо"], MeatPresetsText.DefaultSums, MeatPresetsText.DefaultWeights);
        return new MeatCounterWindow(new MeatCounterOptions(() => true, () => true, settings, () => Products, (_, _) => Task.FromResult(input), () => Today, _ => { },
            ListSets: sets is null ? null : () => sets));
    }

    [AvaloniaFact]
    public void Receipts_tiles_are_hidden_when_the_source_has_no_receipt_count_and_shown_when_it_has()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        // 2026-12-20: у владельца (сервер) число чеков с мясом неизвестно — плиток «Чеков» и «Средний чек» нет, вместо них не «—» и не неверная подпись; в кассе (история) — есть.
        var owner = CreateWith(new MeatReportInput(Products, Sales(), null, ["Мясо"], [], true));
        try
        {
            Show(owner);
            var texts = Texts(owner);
            texts.Should().Contain("Выручка");
            texts.Should().NotContain("Чеков");
            texts.Should().NotContain("Средний чек");
            texts.Should().NotContain(t => t.Contains("по истории самой кассы"), "неверная подпись убрана");
        }
        finally
        {
            owner.Close();
            UiShot.Pump();
        }

        var till = CreateWith(new MeatReportInput(Products, Sales(), 18, ["Мясо"], [], true));
        try
        {
            Show(till);
            var texts = Texts(till);
            texts.Should().Contain("Чеков");
            texts.Should().Contain("Средний чек");
        }
        finally
        {
            till.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Carcass_block_says_the_figures_are_for_the_whole_life_of_the_carcass()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (window, _) = Create("data");
        try
        {
            Show(window);
            var texts = Texts(window);
            texts.Should().Contain("Туши: цифры за всё время туши");
            texts.Should().Contain(t => t.StartsWith("Итого по тушам за всё время"), "«Итого» не выдаёт себя за цифры периода");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Window_size_fits_a_1024x768_screen()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (window, _) = Create("data");
        try
        {
            // 2026-12-20: было 1100×720 — шире и выше рабочей области 1024×768 (минус рамка и панель задач).
            window.Width.Should().BeLessOrEqualTo(1024 - 24);
            window.Height.Should().BeLessOrEqualTo(768 - 60);
            window.MinWidth.Should().BeLessOrEqualTo(window.Width);
            window.MinHeight.Should().BeLessOrEqualTo(window.Height);
            Show(window);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Sets_tab_lists_the_sets_with_product_counts_and_has_an_edit_button()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = CreateWith(new MeatReportInput(Products, [], null, ["Мясо"], [], true), [new MeatSetSummary("Для плова", 3), new MeatSetSummary("Для шашлыка", 1)]);
        try
        {
            window.SelectedTab = 1;
            Show(window);
            var texts = Texts(window);
            texts.Should().Contain("Для плова");
            texts.Should().Contain("Товаров: 3");
            texts.Should().Contain("Для шашлыка");
            texts.Should().Contain("Товаров: 1");
            var edit = ByName<Button>(window, "OpenSetsButton")!;
            edit.Should().NotBeNull();
            edit.Content.Should().Be("Править…");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Sets_tab_without_sets_says_there_are_none_yet()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = CreateWith(new MeatReportInput(Products, [], null, ["Мясо"], [], true), []);
        try
        {
            window.SelectedTab = 1;
            Show(window);
            Texts(window).Should().Contain(t => t.StartsWith("Наборов пока нет"));
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Payback_switch_is_on_by_default_and_saves_the_hidden_flag()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var settings = new MemoryMeatSettings();
        var window = CreateWith(new MeatReportInput(Products, [], null, ["Мясо"], [], true), settings: settings);
        try
        {
            window.SelectedTab = 2;
            Show(window);
            var toggle = ByName<CheckBox>(window, "PaybackShownSwitch")!;
            toggle.Should().NotBeNull();
            toggle.IsChecked.Should().BeTrue("полоса показывается, пока владелец её не скрыл");
            Texts(window).Should().Contain("Показывать полосу «Окупаемость» в кассе");

            toggle.IsChecked = false;
            ByName<Button>(window, "SaveSettingsButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(3);
            settings.PaybackHidden.Should().BeTrue();

            toggle.IsChecked = true;
            ByName<Button>(window, "SaveSettingsButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(3);
            settings.PaybackHidden.Should().BeFalse();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Take_apart_button_label_follows_the_slider()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (window, _) = Create("data");
        try
        {
            Show(window);
            SelectCarcass(window);
            var slider = window.GetVisualDescendants().OfType<Slider>().Single();
            Texts(window).Should().Contain("Разобрать");
            slider.Value = 1d; // ползунок двигают руками, кнопку не нажимали
            UiShot.Settle(3);
            Texts(window).Should().Contain("Собрать").And.NotContain("Разобрать");
            slider.Value = 0d;
            UiShot.Settle(3);
            Texts(window).Should().Contain("Разобрать");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
