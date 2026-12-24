using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-20 (ТЗ владельца, разделы 3, 4, 6): (1) окно выбора туши — вид и название, номер, дата, первоначальный вес, остаток; нехватка под вес строки: предупреждение «На туше №N осталось X кг»
/// с «Выбрать другую» / «Оставить эту», мягкое предупреждение «на всех не хватает»; поля не налезают в пяти языках. (2) Карточка туши в «Мясном отделе»: все цифры сервера, переключатель
/// «Все / Открытые / Закрытые», действия «Закрыть» и «Удалить» остались; деньги скрыты без права на закупку. Данные подставные, сервера нет.</summary>
[Collection("UiScenarios")]
public sealed class CarcassPickAndCardUiTests
{
    private static readonly DateTime Today = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Local);

    public CarcassPickAndCardUiTests() => TestHost.Ensure();

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", AppLanguage.English => "en", AppLanguage.Turkish => "tr", _ => "ru" };

    public static IEnumerable<object[]> Languages() =>
        new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek }.Select(l => new object[] { l });

    private static List<ServerCarcass> Carcasses() =>
    [
        new("c1", "12", new DateTime(2026, 12, 1), 3m, ["p"], true, "Бык — Алмаз длинное название для проверки переноса строки", 210.5m),
        new("c2", "13", new DateTime(2026, 12, 5), 84.5m, ["p"], true, "Корова — Зорька", 190m),
        new("c3", "14", new DateTime(2026, 12, 9), 1.25m, ["p"], true, null, null),
    ];

    private static T? ByName<T>(Window w, string name) where T : Control => w.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    private static List<string> Texts(Window w) => w.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();

    private static void Show(Window w, UiSize? size = null)
    {
        using (UiShot.Render(w, size)) { }
        UiShot.Settle(6);
    }

    private static void Click(Control c)
    {
        c.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(4);
    }

    private static Button Row(Window w, string contains) =>
        w.GetVisualDescendants().OfType<Button>().First(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => (t.Text ?? "").Contains(contains)));

    [AvaloniaFact]
    public void Pick_list_shows_kind_name_number_date_initial_weight_and_left()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var dlg = new CarcassPickDialog("Говядина мякоть", Carcasses(), null);
        try
        {
            Show(dlg);
            var texts = Texts(dlg);
            texts.Should().Contain(t => t.Contains("Бык — Алмаз"), "вид и название");
            texts.Should().Contain(t => t.Contains("№ 12") && t.Contains("01.12.2026") && t.Contains("начальный вес 210,5 кг") && t.Contains("остаток 3 кг"));
            texts.Should().Contain(t => t.Contains("№ 14") && !t.Contains("начальный вес"), "сервер вес не прислал — колонки нет");
            texts.Should().NotContain(t => t.Contains("не хватает"), "вес строки не передан — проверки нет");
            ByName<TextBlock>(dlg, "PickedShortWarning")!.IsEffectivelyVisible.Should().BeFalse();
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Choosing_a_short_carcass_warns_first_and_offers_another_one()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var dlg = new CarcassPickDialog("Говядина мякоть", Carcasses(), null, 5m);
        try
        {
            Show(dlg);
            Texts(dlg).Should().Contain(t => t.Contains("не хватает"), "туши 12 и 14 короче строки — помечены");
            Click(Row(dlg, "№ 12"));
            var warn = ByName<TextBlock>(dlg, "PickedShortWarning")!;
            warn.IsEffectivelyVisible.Should().BeTrue();
            warn.Text.Should().Be("На туше №12 осталось 3 кг");
            dlg.Picked.Should().BeNull("пока не подтвердили — туша не выбрана");
            ByName<Button>(dlg, "PickAnotherButton")!.IsEffectivelyVisible.Should().BeTrue();

            Click(ByName<Button>(dlg, "PickAnotherButton")!);
            warn.IsEffectivelyVisible.Should().BeFalse("«Выбрать другую» убирает предупреждение");
            Click(Row(dlg, "№ 13"));
            dlg.Picked!.Id.Should().Be("c2", "на другой туше хватает — выбирается сразу");
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Keeping_the_short_carcass_picks_it_and_the_server_decides()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var dlg = new CarcassPickDialog("Говядина мякоть", Carcasses(), null, 5m);
        try
        {
            Show(dlg);
            Click(Row(dlg, "№ 14"));
            Click(ByName<Button>(dlg, "KeepShortButton")!);
            dlg.Picked!.Id.Should().Be("c3", "кассир осознанно оставил эту тушу (остаток строки сервер спишет по FIFO)");
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Shortage_on_all_open_carcasses_is_a_soft_warning_and_Auto_still_works()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var dlg = new CarcassPickDialog("Говядина мякоть", Carcasses(), null, 500m);
        try
        {
            Show(dlg);
            var all = ByName<TextBlock>(dlg, "AllShortWarning");
            all.Should().NotBeNull();
            all!.Text.Should().Contain("500 кг").And.Contain("88,75 кг").And.Contain("Продажа может не пройти").And.NotContain("Сервер"); // 2026-12-22 (аудит №2, Д-2): без «сервер»
            Click(Row(dlg, "Авто (по очереди прихода)")); // 2026-12-22: без «FIFO»
            dlg.Picked.Should().BeNull();
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }
    }

    /// <summary>1024×600 с двумя предупреждениями (на всех тушах не хватает + выбранной не хватает): «Отмена» внизу окна, окно не выше экрана, список туш прокручивается.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Languages))]
    public void At_1024x600_with_both_warnings_the_cancel_button_stays_on_the_screen(AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Touch, lang);
        var screen = new UiSize(1024, 600);
        var many = Enumerable.Range(1, 8).Select(i => new ServerCarcass("c" + i, (10 + i).ToString(), new DateTime(2026, 12, 1).AddDays(i), 1m + i, ["p"], true, "Бык — Алмаз длинное название для проверки переноса строки " + i, 210m)).ToList();
        var dlg = new CarcassPickDialog("Говядина мякоть охлаждённая первой категории, лопаточная часть", many, "c2", 500m);
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(dlg, screen);
            Click(Row(dlg, "переноса строки 2")); // (текст «№» зависит от языка — ищем по названию) выбранной туши не хватает — рядом с «на всех не хватает»
            UiShot.Settle(6, 30);
            ByName<TextBlock>(dlg, "AllShortWarning")!.IsEffectivelyVisible.Should().BeTrue();
            ByName<TextBlock>(dlg, "PickedShortWarning")!.IsEffectivelyVisible.Should().BeTrue();

            dlg.Bounds.Height.Should().BeLessThanOrEqualTo(screen.Height - 16 + 1, "окно не выше экрана 1024×600");
            var cancel = dlg.GetVisualDescendants().OfType<Button>().First(b => b.IsCancel);
            var top = cancel.TranslatePoint(default, dlg)!.Value.Y;
            (top + cancel.Bounds.Height).Should().BeLessThanOrEqualTo(dlg.ClientSize.Height + 1, "«Отмена» целиком в окне");
            var keep = ByName<Button>(dlg, "KeepShortButton")!;
            (keep.TranslatePoint(default, dlg)!.Value.Y + keep.Bounds.Height).Should().BeLessThanOrEqualTo(dlg.ClientSize.Height + 1, "кнопки предупреждения тоже на виду");
            var list = dlg.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Content is StackPanel);
            list.Extent.Height.Should().BeGreaterThan(list.Viewport.Height, "8 туш не помещаются — список прокручивается");
            ServiceFormsFitUiTests.FitProblems(dlg, screen, formButtons: false).Should().BeEmpty();
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
            ModalShell.WorkingAreaForTests = null;
        }
    }

    [AvaloniaFact]
    public void Weight_already_taken_by_other_lines_of_the_receipt_counts_as_a_shortage()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        // на туше №13 осталось 84,5 кг; в этой строке 50 кг — одной ей хватает
        var alone = new CarcassPickDialog("Говядина мякоть", Carcasses(), null, 50m);
        try
        {
            Show(alone);
            Click(Row(alone, "№ 13"));
            alone.Picked!.Id.Should().Be("c2", "одной строке хватает — выбор сразу");
        }
        finally
        {
            alone.Close();
            UiShot.Pump();
        }

        // другие строки чека уже взяли с этой туши 40 кг: остаётся 44,5 кг — строке в 50 кг не хватает
        var reserved = CarcassShortage.ReservedByCarcass([("c2", 25m), ("c2", 15m), ("c1", 1m)]);
        var dlg = new CarcassPickDialog("Говядина мякоть", Carcasses(), null, 50m, reserved);
        try
        {
            Show(dlg);
            var row = Row(dlg, "№ 13");
            row.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").Should().Contain(t => t.Contains("в чеке уже 40 кг"), "в строке видно, сколько уже занято");
            Click(row);
            dlg.Picked.Should().BeNull("сразу не выбрана — сначала предупреждение");
            ByName<TextBlock>(dlg, "PickedShortWarning")!.Text.Should().Contain("№13").And.Contain("44,5 кг");
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Languages))]
    public void Pick_dialog_fields_do_not_overlap_in_every_language(AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var dlg = new CarcassPickDialog("Говядина мякоть охлаждённая первой категории, лопаточная часть", Carcasses(), "c2", 500m);
        try
        {
            Show(dlg);
            Click(Row(dlg, "12")); // короткая туша — виден и блок предупреждения с кнопками
            var scope = "carcass-pick-short-" + Code(lang);
            var found = FormFieldsOverlapUiTests.FindViolations(dlg, scope).Select(v => v.Detail).ToList();
            found.AddRange(TextClipChecker.Find(dlg, scope, Code(lang)).Select(v => v.Detail));
            found.Should().BeEmpty("поля и подписи не налезают, текст не обрезан:\n" + string.Join("\n", found.Take(15)));
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ карточка туши в «Мясном отделе»

    private static readonly MeatProductInfo[] Products = [new("p1", "Говядина лопатка", "Мясо", true, 42.5m, 420m)];

    private static MeatCarcassFigures Full(string id, string number, string label, bool open) => new(
        id, number, label, Today.Date.AddDays(-3), open, 210m, 94_500m, 100m, 70_000m, 45_000m, open ? 110m : 0m, 5m, 2_250m, 2.4m, 19_750m,
        [new("Вырезка", 6m, MeatZone.Pulp), new("Кости", 38m, MeatZone.BonesFatLoss)], 3_000m, 450m);

    private static MeatCounterWindow CreateWindow(bool canSee, MeatCarcassUi? ui = null)
    {
        var settings = new MemoryMeatSettings();
        settings.Save(["Мясо"], MeatPresetsText.DefaultSums, MeatPresetsText.DefaultWeights);
        var input = new MeatReportInput(Products, [new("p1", "Говядина лопатка", 25.5m, 14_000m, 420m)], 18, ["Мясо"],
            [Full("c1", "Т-17", "Бык — Алмаз", true), Full("c2", "Т-16", "Корова — Зорька", false)], canSee);
        return new MeatCounterWindow(new MeatCounterOptions(() => true, () => canSee, settings, () => Products, (_, _) => Task.FromResult(input), () => Today, _ => { }, ui));
    }

    [AvaloniaFact]
    public void Card_shows_every_figure_of_the_carcass_and_the_filter_lists_open_and_closed()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = CreateWindow(true);
        try
        {
            Show(window, new UiSize(1366, 768));
            var texts = Texts(window);
            foreach (var caption in new[] { "Дата поступления", "Первоначальный вес", "Закупка", "Продано", "Остаток", "Себестоимость проданного", "Доп. расходы", "Потери при разделке", "Прибыль" })
                texts.Should().Contain(caption, "в карточке туши есть «" + caption + "»");
            texts.Should().Contain(t => t.Contains("Т-17 · Бык — Алмаз"), "номер партии, вид и название");
            texts.Should().Contain(t => t.Contains("Т-16 · Корова — Зорька") && t.Contains("закрыта"));
            texts.Should().Contain(t => t.Contains("450") && t.Contains("94") && t.Contains("500"), "закупка: цена за кг и сумма");

            Click(ByName<Button>(window, "CarcassFilterClosed")!);
            var closed = Texts(window);
            closed.Should().Contain(t => t.Contains("Т-16"));
            closed.Should().NotContain(t => t.Contains("Т-17 · Бык"), "в списке «Закрытые» открытой туши нет");
            Click(ByName<Button>(window, "CarcassFilterOpen")!);
            var open = Texts(window);
            open.Should().Contain(t => t.Contains("Т-17 · Бык"));
            open.Should().NotContain(t => t.Contains("Т-16"));
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Loss_money_is_hidden_without_the_purchase_right_even_if_the_report_has_it()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var settings = new MemoryMeatSettings();
        settings.Save(["Мясо"], MeatPresetsText.DefaultSums, MeatPresetsText.DefaultWeights);
        // отчёт загружен с деньгами (право было), а окно сейчас без права на закупку — суммы потерь на экран не выводятся
        var input = new MeatReportInput(Products, [new("p1", "Говядина лопатка", 25.5m, 14_000m, 420m)], 18, ["Мясо"], [Full("c1", "Т-17", "Бык — Алмаз", true)], true);
        var window = new MeatCounterWindow(new MeatCounterOptions(() => true, () => false, settings, () => Products, (_, _) => Task.FromResult(input), () => Today, _ => { }, null));
        try
        {
            Show(window, new UiSize(1366, 768));
            var texts = Texts(window);
            texts.Should().Contain(t => t.Contains("Потери при разделке"), "кг и процент потерь остаются");
            texts.Should().NotContain(t => t.Contains(MoneyText.Som(2_250m)), "деньги потерь — только с правом на закупку");
            var total = texts.Single(t => t.StartsWith("Итого по тушам"));
            total.Should().Contain("потери 5 кг").And.NotContain("закуплено").And.NotContain("прибыль").And.NotContain(MoneyText.Som(2_250m), "в итоге — только килограммы потерь и выручка");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_new_carcass_button_is_shown_only_when_the_module_and_the_right_allow_it(bool allowed)
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var saved = CarcassCreateDialog.CanCreateProbe;
        CarcassCreateDialog.CanCreateProbe = () => allowed;
        var window = CreateWindow(true);
        try
        {
            Show(window, new UiSize(1366, 768));
            var button = ByName<Button>(window, "CreateCarcassButton");
            button.Should().NotBeNull("кнопка есть в блоке «Туши»");
            button!.IsEffectivelyVisible.Should().Be(allowed);
            if (allowed)
                Texts(window).Should().Contain(t => t.Contains("Новая туша"));
        }
        finally
        {
            CarcassCreateDialog.CanCreateProbe = saved;
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Without_the_purchase_right_the_card_has_no_purchase_cost_expenses_or_profit()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = CreateWindow(false);
        try
        {
            Show(window, new UiSize(1366, 768));
            var texts = Texts(window);
            texts.Should().Contain("Первоначальный вес").And.Contain("Остаток").And.Contain("Продано");
            texts.Should().NotContain("Закупка").And.NotContain("Себестоимость проданного").And.NotContain("Доп. расходы").And.NotContain("Прибыль");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Languages))]
    public void Card_and_list_fields_do_not_overlap_in_every_language(AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var found = new List<string>();
        foreach (var size in new[] { new UiSize(1024, 768), new UiSize(1366, 768) })
        {
            var window = CreateWindow(true);
            try
            {
                Show(window, size);
                Click(ByName<Button>(window, "CarcassFilterAll")!);
                var card = window.GetVisualDescendants().OfType<Button>().First(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => (t.Text ?? "").Contains("Т-17")));
                Click(card);
                var scope = $"carcass-card-{Code(lang)}|{size.Width}x{size.Height}";
                found.AddRange(FormFieldsOverlapUiTests.FindViolations(window, scope).Select(v => v.Detail));
                found.AddRange(TextClipChecker.Find(window, scope, Code(lang)).Select(v => v.Detail));
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
        found.Should().BeEmpty("поля и подписи карточки туши не налезают:\n" + string.Join("\n", found.Take(15)));
    }
}
