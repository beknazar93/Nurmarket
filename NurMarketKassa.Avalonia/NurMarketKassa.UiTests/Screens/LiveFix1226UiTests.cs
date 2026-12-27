using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-26 (живая проверка программы владельца на тестовом аккаунте NBS): дефекты разделов владельца в Avalonia.Headless без сервера.</summary>
[Collection("UiScenarios")]
public sealed class LiveFix1226UiTests
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;

    // ---------------------------------------------------------------- п. 1: «Инвестиции» — полоса прогресса по проценту

    [AvaloniaTheory]
    [InlineData(100d)]
    [InlineData(50d)]
    [InlineData(25d)]
    public async Task Investments_progress_bar_fill_matches_percent(double percent)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new InvestmentsWindow();
        var bar = (Control)typeof(InvestmentsWindow).GetMethod("Bar", Flags)!.Invoke(owner, [percent, "#3366FF", 10d])!;
        var host = new Window { Content = new Border { Width = 400, Child = bar, HorizontalAlignment = HorizontalAlignment.Left } };
        try
        {
            using var _ = UiShot.Render(host, new UiSize(500, 120));
            var fill = bar.GetVisualDescendants().OfType<Border>().First(b => b != bar);
            fill.Bounds.Width.Should().BeApproximately(400 * percent / 100, 2, $"заливка полосы {percent} % — {percent} % ширины (было 8 точек при любом проценте)");
        }
        finally
        {
            host.Close();
            owner.Close();
            UiShot.Pump();
        }
    }

    // ---------------------------------------------------------------- п. 5: «Табель» — строка сотрудника, плитки и легенда

    [AvaloniaFact]
    public async Task Timesheet_row_without_marks_shows_shift_days_and_tiles_say_by_marks()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-ui-livefix-ts-" + Guid.NewGuid().ToString("N")[..8]);
        IReadOnlyList<ShiftHistoryEntry> shifts =
        [
            new() { CashierId = "u1", Cashier = "Nur Test", OpenedAt = new DateTime(2026, 12, 2, 9, 0, 0), ClosedAt = new DateTime(2026, 12, 2, 18, 0, 0) },
            new() { CashierId = "u1", Cashier = "Nur Test", OpenedAt = new DateTime(2026, 12, 3, 9, 0, 0), ClosedAt = new DateTime(2026, 12, 3, 18, 0, 0) },
        ];
        var deps = new TimesheetDeps
        {
            Shifts = _ => Task.FromResult(shifts),
            Employees = _ => Task.FromResult<IReadOnlyList<(string Key, string Name)>>([("u1", "Nur Test")]),
            Marks = new TimesheetMarksService(Path.Combine(dir, "timesheet-marks.json")),
            Today = () => new DateTime(2026, 12, 5),
            CanEdit = true,
        };
        var window = new StaffTimesheetWindow(deps);
        window.AsOwnerSection();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            UiShot.Settle(6);
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            texts.Should().Contain(t => t.StartsWith("0 дн · 0 ч") && t.Contains("смены 2 дн"), "отметок нет, а смены есть — строка не должна противоречить клеткам «~9»");
            var tiles = window.FindControl<Panel>("SummaryTiles")!.Children.Select(c => ToolTip.GetTip(c)?.ToString() ?? "").ToList();
            tiles.Should().Contain(t => t.StartsWith("Часы по отметкам")).And.Contain(t => t.StartsWith("Дней по отметкам"));
            var legend = window.FindControl<WrapPanel>("LegendPanel")!.Children.OfType<Border>().ToList();
            legend.Should().NotBeEmpty();
            legend.Should().OnlyContain(b => b.VerticalAlignment == VerticalAlignment.Center, "значки легенды по центру строки, а не прижаты к верху");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    // ---------------------------------------------------------------- п. 6: «Мясной отдел» — вкладки как в разделах владельца, честная надпись «туш нет»

    [AvaloniaFact]
    public void Meat_counter_tabs_use_owner_tab_style_and_empty_carcasses_text_is_honest()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var settings = new MemoryMeatSettings();
        settings.Save(["Мясо"], MeatPresetsText.DefaultSums, MeatPresetsText.DefaultWeights);
        MeatProductInfo[] products = [new("p1", "Говядина лопатка", "Мясо", true, 42.5m, 420m)];
        var input = new MeatReportInput(products, [], 0, ["Мясо"], [], true);
        var today = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Local);
        var window = new MeatCounterWindow(new MeatCounterOptions(() => true, () => true, settings, () => products, (_, _) => Task.FromResult(input), () => today, _ => { }, null));
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(8);
            var tabs = window.GetVisualDescendants().OfType<TabItem>().ToList();
            tabs.Should().NotBeEmpty();
            tabs.Should().OnlyContain(t => Math.Abs(t.FontSize - 13) < 0.01 && t.FontWeight == Avalonia.Media.FontWeight.SemiBold, "вкладки — как вкладки «Продаж»/«Финансов» (ownerTabs), а не крупные тонкие Fluent");
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            texts.Should().NotContain("Туш за этот период нет.");
            texts.Should().Contain(t => t.StartsWith("Туш пока нет"), "сервер не прислал ни одной туши — так и пишем");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ---------------------------------------------------------------- п. 7: «Сверка отчётов» — названия проверок простыми словами

    [AvaloniaFact]
    public void Reconcile_check_names_are_plain_language()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var m = typeof(ProfitCashReconcileWindow).GetMethod("LocalizeCheckName", BindingFlags.NonPublic | BindingFlags.Static)!;
        string Name(string server) => (string)m.Invoke(null, [server])!;
        Name("Возвраты: документы = позиции").Should().Be("Сумма возвратов по чекам совпадает с суммой по товарам");
        Name("Финансовый доход = уникальные платежи").Should().NotContain("уникальные");
        Name("Неизвестная проверка").Should().Be("Неизвестная проверка", "незнакомое название показываем как есть");
    }

    // ---------------------------------------------------------------- туши: часть открытой туши не упирается в нулевой остаток карточки

    [AvaloniaFact]
    public void Carcass_part_with_zero_card_stock_is_sellable_while_an_open_carcass_has_weight()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var savedSell = UserPreferences.Instance.SellWithoutStock;
        var cart = TestHost.Services.GetRequiredService<NurMarketKassa.Interfaces.ICartService>();
        try
        {
            UserPreferences.Instance.SellWithoutStock = false; // 1.18.15: продажа в минус выключена по умолчанию
            ServerCarcasses.ModuleOverrideForTests = true;
            cart.ResetForNewReceipt();
            const string part = "lf-carcass-part-1";
            ServerCarcasses.SetForTests([]);
            StockAvailabilityService.CanAddQuantity(part, 2, cart).Should().BeFalse("открытых туш нет — решает остаток карточки (0)");
            ServerCarcasses.SetForTests([new ServerCarcass("c1", "1", DateTime.Today, 5m, [part], true)]);
            StockAvailabilityService.CanAddQuantity(part, 2, cart).Should().BeTrue("остаток ведётся у открытой туши (5 кг), а не у карточки");
            StockAvailabilityService.CanAddQuantity(part, 6, cart).Should().BeFalse("у туши всего 5 кг");
            ServerCarcasses.SetForTests([new ServerCarcass("c1", "1", DateTime.Today, 5m, [part], false)]);
            StockAvailabilityService.CanAddQuantity(part, 2, cart).Should().BeFalse("закрытая туша не в счёт");
        }
        finally
        {
            UserPreferences.Instance.SellWithoutStock = savedSell;
            ServerCarcasses.ResetForTests();
            ServerCarcasses.ModuleOverrideForTests = null;
        }
    }

    // 2026-12-28 (аудит денег/остатков, п. 1): перед оплатой — то же правило туш, что при добавлении; вес всех частей одной туши в чеке ≤ остатка туши.
    [AvaloniaFact]
    public void Carcass_parts_pass_payment_check_by_the_same_rule_as_adding()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var savedSell = UserPreferences.Instance.SellWithoutStock;
        var cart = TestHost.Services.GetRequiredService<NurMarketKassa.Interfaces.ICartService>();
        const string partA = "lf1228-carcass-part-a", partB = "lf1228-carcass-part-b";
        string Cart(double a, double b) =>
            $$"""{"items":[{"id":"l1","product_id":"{{partA}}","product_name":"Лопатка","quantity":{{a.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"unit_price":500,"line_total":0},{"id":"l2","product_id":"{{partB}}","product_name":"Грудинка","quantity":{{b.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"unit_price":500,"line_total":0}]}""";
        try
        {
            UserPreferences.Instance.SellWithoutStock = false;
            ServerCarcasses.ModuleOverrideForTests = true;
            ServerCarcasses.SetForTests([new ServerCarcass("c1", "1", DateTime.Today, 10m, [partA, partB], true)]);

            cart.SetLocalOfflineCart(Cart(1.5, 0.5));
            StockAvailabilityService.EvaluateCurrentCart(cart).Should().BeEmpty("карточки частей 0, но у открытой туши 10 кг — оплата не блокируется");
            StockAvailabilityService.CanAddQuantity(partA, 8, cart).Should().BeTrue("2 кг в чеке + 8 = 10 кг туши");
            StockAvailabilityService.CanAddQuantity(partA, 8.1, cart).Should().BeFalse("вес второй части той же туши тоже в счёт");

            cart.SetLocalOfflineCart(Cart(6, 5));
            StockAvailabilityService.EvaluateCurrentCart(cart).Should().HaveCount(2, "6 + 5 кг частей одной туши больше её 10 кг");

            ServerCarcasses.SetForTests([new ServerCarcass("c1", "1", DateTime.Today, null, [partA, partB], true)]);
            StockAvailabilityService.EvaluateCurrentCart(cart).Should().BeEmpty("вес туши сервер не прислал — решает сервер, как при добавлении");
        }
        finally
        {
            cart.ResetForNewReceipt();
            UserPreferences.Instance.SellWithoutStock = savedSell;
            ServerCarcasses.ResetForTests();
            ServerCarcasses.ModuleOverrideForTests = null;
        }
    }

    // ---------------------------------------------------------------- «Новая туша»: ошибка формы видна рядом с кнопками

    [AvaloniaFact]
    public async Task Carcass_create_error_is_in_the_footer_not_at_the_bottom_of_the_scroll()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var d = new CarcassCreateDialog([]);
        d.SetSuppliersForTests([new SupplierInfo("lf-s1", "Поставщик", "", "", "", "", "", "", "", "", null)], null);
        try
        {
            using var _ = UiShot.Render(d, new UiSize(1024, 600));
            await d.SubmitForTestsAsync();
            UiShot.Settle(4);
            d.ErrorText.Should().NotBeEmpty();
            var error = d.GetVisualDescendants().OfType<TextBlock>().First(t => Avalonia.Automation.AutomationProperties.GetAutomationId(t) == "carcass-create-error");
            error.IsEffectivelyVisible.Should().BeTrue();
            error.GetVisualAncestors().OfType<ScrollViewer>().Should().BeEmpty("ошибка — в подвале над кнопками, а не внизу прокрутки");
            var bounds = error.TranslatePoint(default, d)!.Value;
            bounds.Y.Should().BeLessThan(d.ClientSize.Height, "ошибка на экране");
        }
        finally
        {
            d.Close();
            UiShot.Pump();
        }
    }

    // ---------------------------------------------------------------- п. 9: «Бонусы» — день с 0 сом без полосы

    [AvaloniaFact]
    public void Time_series_zero_day_has_no_bar()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var chart = new StackPanel();
        BarChartRenderer.RenderTimeSeriesBars(chart, [("01.12", 14192, "14 192"), ("02.12", 130, "130"), ("09.12", 0, "0")]);
        var host = new Window { Content = new Border { Width = 900, Child = chart } };
        try
        {
            using var _ = UiShot.Render(host, new UiSize(1000, 300));
            double FillWidth(int row) => ((Grid)((Grid)chart.Children[row]).Children.OfType<Grid>().First()).Children.OfType<Border>().First().Bounds.Width;
            FillWidth(2).Should().Be(0, "день без продаж — пустая строка");
            FillWidth(1).Should().BeGreaterThan(0, "130 сом — видимая полоса");
        }
        finally
        {
            host.Close();
            UiShot.Pump();
        }
    }

    // ---------------------------------------------------------------- п. 10: «Отчёт по ТМЗ» — «Все категории» сразу

    [AvaloniaFact]
    public void Stock_turnover_category_list_has_all_categories_before_the_report_loads()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var never = new TaskCompletionSource<StockTurnoverReport?>();
        var window = new StockTurnoverWindow((_, _) => never.Task, _ => Task.FromResult<IReadOnlyList<PromotionRef>>([new PromotionRef("k1", "Мясо")]));
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(6);
            var combo = window.GetVisualDescendants().OfType<ComboBox>().First(c => Avalonia.Automation.AutomationProperties.GetName(c) == "Категория");
            combo.Items.Cast<object>().Select(o => o.ToString()).Should().Contain("Все категории");
            combo.SelectedItem.Should().Be("Все категории", "пока отчёт грузится, поле не пустое");
        }
        finally
        {
            never.TrySetResult(null);
            window.Close();
            UiShot.Pump();
        }
    }

    // ---------------------------------------------------------------- п. 8: «Логи и ошибки» у владельца — отступ между «Открыть папку» и «Отправить в поддержку»

    [AvaloniaFact]
    public void Logs_owner_section_keeps_gap_after_open_folder_button()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var isOwner = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
        var saved = AppMode.IsOwner;
        isOwner.SetValue(null, true);
        try
        {
            var window = new LogsAndErrorsWindow();
            window.AsOwnerSection();
            window.FindControl<Button>("OpenFolderButton")!.Margin.Right.Should().Be(10, "кнопка не последняя — справа отступ как у соседей");
        }
        finally
        {
            isOwner.SetValue(null, saved);
        }
    }

    // ---------------------------------------------------------------- К3: «Логи и ошибки» в кассе — дроби по языку, строка растёт под текст

    [AvaloniaFact]
    public void Logs_decimals_follow_language_and_rows_grow_with_text()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        LogsAndErrorsWindow.LocalDecimals("до первого окна кассира (автовход): 9.4 с от запуска процесса").Should().Be("до первого окна кассира (автовход): 9,4 с от запуска процесса");
        LogsAndErrorsWindow.LocalDecimals("экран 1920×1080 (масштаб 1.25), свободно 12.5 ГБ").Should().Be("экран 1920×1080 (масштаб 1,25), свободно 12,5 ГБ");
        LogsAndErrorsWindow.LocalDecimals("версия 1.18.15 от 26.12").Should().Be("версия 1.18.15 от 26.12", "версии и даты не трогаем");
        UiShot.Setup(UiTheme.Light, AppLanguage.English);
        LogsAndErrorsWindow.LocalDecimals("9.4 с").Should().Be("9.4 с", "в английском разделитель — точка");
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = new LogsAndErrorsWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1112, 680));
            double.IsNaN(window.FindControl<DataGrid>("LogGrid")!.RowHeight).Should().BeTrue("высота строки не жёсткая — перенос примечания не обрезается");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ---------------------------------------------------------------- К5: «Техподдержка NurCRM» одним словом

    [AvaloniaFact]
    public void Support_menu_title_is_one_word_in_russian()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Application.Current!.TryFindResource("csh.menu.remoteSupport", out var title).Should().BeTrue();
        title.Should().Be("Техподдержка NurCRM");
    }

    // ---------------------------------------------------------------- К4: «Клавиши» — поля одной высоты, даже если описание в 2 строки

    [AvaloniaFact]
    public void Key_capture_boxes_have_equal_height_even_with_a_two_line_description()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var view = new NurMarketKassa.AvaloniaHost.Views.Settings.KeyBindingsSettingsView();
        var window = new Window { Content = view };
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1024, 900));
            UiShot.Settle(3);
            var boxes = view.GetVisualDescendants().OfType<TextBox>().Where(t => t.Classes.Contains("KeyCaptureBox")).ToList();
            boxes.Should().HaveCountGreaterThan(3);
            boxes.Select(b => Math.Round(b.Bounds.Height)).Distinct().Should().ContainSingle("поле клавиши не растягивается на высоту строки с длинным описанием");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ---------------------------------------------------------------- К9: X-отчёт — из чего «В ящике должно быть»

    [AvaloniaFact]
    public void Drawer_expected_hint_names_opening_amount_and_cash_returns()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        string Norm(string s) => s.Replace((char)0x00A0, ' ').Replace((char)0x202F, ' ');
        Norm(NurMarketKassa.AvaloniaHost.Views.Dialogs.ShiftDetailsDialog.ExpectedHint(19885.80m, 75m))
            .Should().Be("в т. ч. начальная сумма 19 885,80 сом · возвраты наличными −75,00 сом учтены");
        NurMarketKassa.AvaloniaHost.Views.Dialogs.ShiftDetailsDialog.ExpectedHint(0m, 0m).Should().BeEmpty("нечего пояснять — строки нет");
    }

    // ---------------------------------------------------------------- К2: бейдж «PLU» не налезает на буквы-заглушку плитки

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Plu_badge_does_not_overlap_tile_monogram(bool withInfo)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var savedFlag = UserPreferences.Instance.PluCatalogEnabled;
        var savedAccount = UserPreferences.Instance.LastDataAccountKey;
        var savedMode = UserPreferences.Instance.CatalogViewMode;
        UserPreferences.Instance.LastDataAccountKey = null;
        CompanyModules.ResetForTests();
        UserPreferences.Instance.PluCatalogEnabled = true;
        var built = CatalogListFixture.Create(900, 760, 0, null, items =>
        {
            items.First(t => t.Id == "w1").Plu = 20;
            items.First(t => t.Id == "p1").Plu = 1234;
            if (withInfo)
                foreach (var t in items)
                    t.Description = "Описание товара";
        });
        try
        {
            built.View.GetType().GetMethod("CardView_Click", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(built.View, [null, null]);
            using var _ = UiShot.Render(built.Window);
            var cards = built.View.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "CardsListBox");
            var checkedTiles = 0;
            foreach (var item in cards.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.IsEffectivelyVisible && i.Bounds.Width > 1))
            {
                var badge = item.GetVisualDescendants().OfType<NurMarketKassa.AvaloniaHost.Views.Main.Controls.PluBadge>().FirstOrDefault(b => b.IsEffectivelyVisible);
                var mono = item.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Classes.Contains("tile-mono") && t.IsEffectivelyVisible);
                if (badge is null || mono is null)
                    continue;
                Rect Box(Visual v) => new(v.TranslatePoint(default, built.Window) ?? default, v.Bounds.Size);
                var inter = Box(badge).Intersect(Box(mono));
                (inter.Width > 1 && inter.Height > 1).Should().BeFalse($"бейдж {Box(badge)} и буквы {Box(mono)} не перекрываются (с «i»: {withInfo})");
                checkedTiles++;
            }
            checkedTiles.Should().BeGreaterThan(0, "есть плитка без фото с бейджем PLU");
        }
        finally
        {
            built.Dispose();
            UserPreferences.Instance.PluCatalogEnabled = savedFlag;
            UserPreferences.Instance.LastDataAccountKey = savedAccount;
            UserPreferences.Instance.CatalogViewMode = savedMode;
            CompanyModules.ResetForTests();
        }
    }

    // ---------------------------------------------------------------- К1: Маркетплейс в кассе — почти по размеру окна кассы; длинный статус плитки переносится (2026-12-28: раньше сокращался «…» и цена читалась не вся)

    [AvaloniaFact]
    public void Marketplace_window_fits_the_till_window_and_long_tile_status_wraps()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        var market = new MarketplaceWindow();
        try
        {
            using (UiShot.Render(owner, new UiSize(1920, 1040))) { }
            market.FitToOwner(owner);
            market.Width.Should().Be(1500, "касса 1920 — окно не 1000, а почти во весь экран (не шире 1500)");
            market.Height.Should().BeGreaterThan(900);
            owner.Width = 1024;
            owner.Height = 600;
            UiShot.Settle(2);
            market.FitToOwner(owner);
            market.Width.Should().BeLessThanOrEqualTo(1024).And.BeGreaterThanOrEqualTo(market.MinWidth);
            market.Height.Should().BeLessThanOrEqualTo(600);
        }
        finally
        {
            owner.Close();
            UiShot.Pump();
        }

        var item = new MarketplaceItem { Id = "rental", Title = "Прокат (аренда)", StatusText = "Входит в ваш тариф · включите" };
        var line = NurMarketKassa.AvaloniaHost.Views.Settings.MarketplaceStoreView.BuildStatusLine(item);
        var host = new Window { Content = new Border { Width = 140, Child = line, HorizontalAlignment = HorizontalAlignment.Left } };
        try
        {
            using var _ = UiShot.Render(host, new UiSize(300, 100));
            var text = line.GetVisualDescendants().OfType<TextBlock>().Single();
            text.Bounds.Width.Should().BeLessThanOrEqualTo(141, "статус не шире плитки");
            text.TextLayout.TextLines.Count.Should().BeInRange(2, 3, "длинный статус переносится");
            text.TextLayout.TextLines.Should().OnlyContain(l => !l.HasCollapsed, "и виден целиком, без многоточия");
        }
        finally
        {
            host.Close();
            UiShot.Pump();
        }
    }
}
