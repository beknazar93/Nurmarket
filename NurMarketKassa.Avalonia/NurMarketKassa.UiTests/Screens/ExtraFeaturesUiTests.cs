using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels.Main;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-11: пункт «Доп. функции» убран, функции — плитки Маркетплейса (тесты переделаны). Прежнее описание: «Доп. функции» кассы на «Старте», «Мини» и «Своё» — только владелец
/// и администратор; окна разделов владельца помещаются на 1024×768 и 1366×768 без наложений; без права окно не открывается; вкладка «Сотрудники» в настройках кассы.
/// Снимки: %TEMP%\nurmarket-tests\ui-actual\new1204-extra*.png.</summary>
[Collection("UiScenarios")]
public sealed class ExtraFeaturesUiTests : IDisposable
{
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly CompanyDto? _company = CompanyInfoService.LastCompany;
    private readonly string? _plan = UserPreferences.Instance.LastKnownPlanName;
    private readonly bool _isOwner = AppMode.IsOwner;
    private readonly bool _sections = AppMode.OwnerSectionsInKassa;
    private readonly Func<JsonElement>? _user = EmployeeAccessGate.CurrentUserProvider;
    private readonly bool _timesheetKey = UserPreferences.Instance.IsKeyUnlocked("timesheet");

    public ExtraFeaturesUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        WindowSingleton.ResetForTests();
    }

    public void Dispose()
    {
        ServerCapabilities.SetPlanForTests(null); // 2026-12-11: код тарифа из SetPlanCode не должен тянуться в соседние тесты
        FuncModules.SetForTests(null);
        EmployeeAccessGate.CurrentUserProvider = _user;
        IsOwnerProp.SetValue(null, _isOwner);
        AppMode.OwnerSectionsInKassa = _sections;
        UserPreferences.Instance.LastKnownPlanName = _plan;
        LastCompany.SetValue(null, _company);
        UserPreferences.Instance.StaffTimesheetUnlocked = _timesheetKey;
        WindowSingleton.ResetForTests();
    }

    private static void Role(string role)
    {
        var payload = JsonDocument.Parse("{\"role\":\"" + role + "\",\"email\":\"u@test.kg\"}").RootElement.Clone();
        EmployeeAccessGate.CurrentUserProvider = () => payload;
    }

    private static async Task StartPlanOwnerAsync(UiTheme theme = UiTheme.Light, AppLanguage language = AppLanguage.Russian)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, language);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        IsOwnerProp.SetValue(null, false);
        AppMode.OwnerSectionsInKassa = false;
        Plan("Старт");
        Role("owner");
        UserPreferences.Instance.StaffTimesheetUnlocked = true; // 2026-12-04: «Табель» в «Доп. функциях» — только купленный
    }

    private static void Plan(string name)
    {
        UserPreferences.Instance.LastKnownPlanName = name;
        LastCompany.SetValue(null, new CompanyDto { Id = "fake-company-1", SubscriptionPlanName = name, Features = new List<string>(), CanViewShowcase = true });
    }

    private static void ForgetKnownDebts() =>
        typeof(NurMarketKassa.AvaloniaHost.Views.DebtsView).GetProperty("LastExact", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, null);

    private static void StubDay(string analytics = """
        {"cards":{"revenue":"12345.50","transactions":7,"credit_sales_total":"0"},
         "charts":{"payment_methods":[{"method":"cash","count":4,"total":"10000.00"},{"method":"card","count":2,"total":"2000.00"},{"method":"qr","count":1,"total":"345.50"}]}}
        """, int status = 200)
    {
        NurMarketKassa.Services.Api.SalesApiService.InvalidateReportCache();
        UiFake.Server.Json("GET", "/api/main/analytics/market/", status, analytics);
        UiFake.Server.Json("GET", "/api/main/pos/sales/", status, """
            {"count":1,"next":null,"results":[{"id":"d1","status":"debt","client":"c1","client_name":"Тестов Покупатель","total":"500.00","debt_remaining":"350.00","created_at":"2026-12-01T10:00:00"}]}
            """);
    }

    private static async Task<DaySummaryDialog> OpenDayAsync(Window kassa)
    {
        var dialog = new DaySummaryDialog();
        dialog.Show(kassa);
        UiShot.Settle(4);
        await WaitAsync(dialog);
        return dialog;
    }

    private static async Task WaitAsync(Window window)
    {
        var dialog = (DaySummaryDialog)window;
        var until = Environment.TickCount64 + 20000;
        while (!dialog.Loading.IsCompleted && Environment.TickCount64 < until)
        {
            await Task.Delay(30);
            UiShot.Settle(1);
        }
        dialog.Loading.IsCompleted.Should().BeTrue("«Итог дня» загрузился");
        UiShot.Settle(4);
    }

    private static List<string> AllText(Window window) => window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task DaySummary_fits_without_overlaps(int w, int h, UiTheme theme, AppLanguage language)
    {
        await StartPlanOwnerAsync(theme, language);
        ForgetKnownDebts();
        StubDay();
        await NewWindowCheck.Check(() => new DaySummaryDialog(), "day-summary", theme, language, new UiSize(w, h), after: WaitAsync);
    }

    [AvaloniaFact]
    public async Task DaySummary_shows_server_figures()
    {
        await StartPlanOwnerAsync();
        ForgetKnownDebts();
        StubDay();
        var kassa = new Window();
        kassa.Show();
        try
        {
            var dialog = await OpenDayAsync(kassa);
            UiDrive.Find<TextBlock>(dialog, "DayRevenue").Text.Should().Be(MoneyText.Som(12345.50m));
            UiDrive.Find<TextBlock>(dialog, "DayChecks").Text.Should().Be("7");
            dialog.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name == "DayPayment").Select(t => t.Text)
                .Should().Equal(MoneyText.Som(10000m), MoneyText.Som(2345.50m)); // карта и QR — одной строкой «Безналичные», как в «Сводке»
            UiDrive.Find<TextBlock>(dialog, "DayDebtTotal").Text.Should().Contain(MoneyText.Som(350m));
            dialog.Close();
        }
        finally
        {
            kassa.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(503, "{\"detail\":\"x\"}")]
    [InlineData(200, "{}")]
    public async Task DaySummary_without_server_data_shows_message_not_zeros(int status, string body)
    {
        await StartPlanOwnerAsync();
        ForgetKnownDebts();
        StubDay(body, status);
        var kassa = new Window();
        kassa.Show();
        try
        {
            var dialog = await OpenDayAsync(kassa);
            UiDrive.Find<TextBlock>(dialog, "DaySalesProblem").Text.Should().Contain("Нет данных с сервера NurCRM");
            dialog.GetVisualDescendants().OfType<TextBlock>().Should().NotContain(t => t.Name == "DayRevenue" || t.Name == "DayPayment");
            if (status != 200)
            {
                UiDrive.Find<TextBlock>(dialog, "DayDebtsProblem").IsVisible.Should().BeTrue();
                AllText(dialog).Should().NotContain(t => t.Contains(MoneyText.Som(0m)) || t.StartsWith("Долгов нет", StringComparison.Ordinal));
            }
            ServiceFormsFitUiTests.Save(dialog, $"new1204-day-summary-nodata-{status}.png");
            dialog.Close();
        }
        finally
        {
            kassa.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-04 (этап 2): перенос данных — те же окна, что в программе владельца. 2026-12-11: открываются плитками Маркетплейса через ExtraFeaturesDialog.TryOpen (окна и права прежние).</summary>
    [AvaloniaFact]
    public async Task Import_opens_for_owner_through_the_shared_entry()
    {
        await StartPlanOwnerAsync();
        var wizardField = typeof(NurMarketKassa.AvaloniaHost.Views.BulkImportWizardWindow).GetField("_openWizard", BindingFlags.NonPublic | BindingFlags.Static)!;
        var kassa = new Window { Width = 1024, Height = 700 };
        kassa.Show();
        try
        {
            ExtraFeaturesDialog.TryOpen(kassa, new Rights(true), "transfer").Should().BeNull();
            var wizard = (Window?)wizardField.GetValue(null);
            wizard.Should().NotBeNull();
            wizard!.Close();
            UiShot.Settle(4);

            ExtraFeaturesDialog.TryOpen(kassa, new Rights(true), "clients").Should().BeNull();
            UiShot.Settle(4);
            var clients = kassa.OwnedWindows.OfType<NurMarketKassa.AvaloniaHost.Views.ClientsImportWindow>().Single();
            clients.Close();
            UiShot.Settle(4);

            var warehouse = TestHost.Services.GetRequiredService<NurMarketKassa.AvaloniaHost.Views.WarehouseWindow>();
            // 2026-12-11: на «Старте» загрузка накладной — платный «Перенос данных» (PaidTool.DataTransfer); тест проверяет общий вход, поэтому схему «Старта» на время выключаем.
            var scheme = PaidTools.StartSchemeEnabled;
            PaidTools.StartSchemeEnabled = false;
            try
            {
                warehouse.Show();
                UiShot.Settle(6);
                warehouse.StartInvoiceImport();
                UiShot.Settle(6);
                warehouse.FindControl<TabControl>("WarehouseTabs")!.SelectedItem.Should().BeSameAs(warehouse.FindControl<TabItem>("ReceivingTabItem"));
                warehouse.FindControl<Button>("ReceivingInvoiceImportButton")!.Parent.Should().NotBeNull("кнопка «Загрузить накладную» в приёмке есть");
            }
            finally
            {
                PaidTools.StartSchemeEnabled = scheme;
                warehouse.Close();
                UiShot.Pump();
            }
        }
        finally
        {
            kassa.Close();
            UiShot.Pump();
        }
    }

    private sealed class Rights(bool allow) : IPermissionService
    {
        public bool HasPermission(string permission) => allow;
        public void Demand(string permission) { if (!allow) throw new PermissionDeniedException(permission); }
    }

    private static IReadOnlyList<MarketplaceItem> Tiles() => new LocalMarketplaceCatalogSource(_ => { }).GetItems();

    private static MarketplaceItem Tile(string code) => Tiles().Single(i => i.Id == "module:" + code);

    /// <summary>Прежние пункты окна «Доп. функции» → плитки Маркетплейса (ни одна функция не потерялась).</summary>
    private static readonly (string Key, string Tile)[] Moved =
    [
        ("daysummary", "module:day_summary"), ("transfer", "module:import_goods"), ("clients", "module:import_clients"), ("invoice", "module:import_invoice"),
        ("calculator", "module:price_calc"), ("timesheet", "func:staff_pay"), ("promotions", "module:promotions"), ("coupons", "module:coupons"),
        ("siteorders", "module:site_orders"), ("sitesettings", "module:site_settings"), ("removals", "module:cart_removals"),
    ];

    private static void SetPlanCode(string code, string name)
    {
        Plan(name);
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null, new PlanLimits(null, null, null), null, null));
    }

    private static string[] Banned() => ["Бесплатно", "Входит в программу", "Доступно", "Входит в тариф", "Входит в ваш тариф"];

    /// <summary>2026-12-11: пункт «Доп. функции» убран, а на «Стандарте» ни одна функция из него не потерялась — каждая есть плиткой с кнопкой «Открыть» (и прежним окном за ней).</summary>
    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Turkish)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task Standard_keeps_every_former_extra_function_as_a_tile_with_open_button(AppLanguage language)
    {
        await StartPlanOwnerAsync(UiTheme.Light, language);
        SetPlanCode("standard", "Стандарт");
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PromotionsV2);
        try
        {
            OwnerExtras.MenuAvailable.Should().BeFalse("пункт меню убран");
            ExtraFeaturesDialog.Items().Select(i => i.Key).Should().BeEquivalentTo(Moved.Select(m => m.Key), "каждый прежний пункт перенесён");
            // 2026-12-11: карточка «Табель» убрана — её заменяет модуль-функция «Табель и зарплата» (func:staff_pay); плитка есть, когда сервер прислал модули.
            using (var funcDoc = System.Text.Json.JsonDocument.Parse("""{"items":[{"id":"staff_pay","monthly":300,"free_on_plan":true,"enabled":true,"source":"default"}]}"""))
                FuncModules.SetForTests(FuncModulesSnapshot.Parse(funcDoc.RootElement.Clone()));
            var items = Tiles();
            // «Табель» на «Стандарте» открывается кнопкой «Открыть» на плитке модуля «Табель и зарплата» (команда прежней карточки — open:timesheet).
            var commands = new List<string>();
            var staff = new LocalMarketplaceCatalogSource(commands.Add).GetItems().Single(i => i.Id == "func:staff_pay");
            staff.Primary.Should().NotBeNull("на «Стандарте» табель открывается с плитки модуля");
            staff.Primary!.Label.Should().Be(Tr.T("Открыть", "Ачуу", "Open", "Aç", "Ochish"));
            staff.Primary.Run();
            commands.Should().Equal("open:timesheet");
            foreach (var (key, tile) in Moved)
            {
                var item = items.SingleOrDefault(i => i.Id == tile);
                item.Should().NotBeNull($"{key}: плитка {tile}");
                item!.Primary.Should().NotBeNull($"{key}: на «Стандарте» у плитки есть главная кнопка");
                item.IconKey.Should().NotBeNullOrEmpty($"{key}: свой значок");
                item.BlurbText.Should().NotBeNullOrWhiteSpace($"{key}: «что делает»");
                if (MarketplaceToolCards.IsTool(tile["module:".Length..]))
                {
                    item.Primary!.Label.Should().Be(Tr.T("Открыть", "Ачуу", "Open", "Aç", "Ochish"));
                    item.StatusText.Should().Be(TariffGate.IncludedInPlanText);
                    MarketplaceIcons.Has(item.IconKey).Should().BeTrue(key);
                    item.IconKey.Should().NotBe(MarketplaceModuleContent.FallbackIcon).And.NotBe("puzzle-outline");
                }
            }
        }
        finally
        {
            ServerCapabilities.ResetMemoryForTests();
            FuncModules.SetForTests(null);
        }
    }

    /// <summary>Описание «что делает» у каждой плитки — настоящий текст на каждом из 5 языков (не копия русского).</summary>
    [AvaloniaFact]
    public async Task Tool_tiles_have_distinct_texts_in_five_languages()
    {
        await TestHost.WarmAsync();
        var seen = new Dictionary<string, string>();
        foreach (var language in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UiShot.Setup(UiTheme.Light, language);
            foreach (var id in MarketplaceToolCards.Ids)
            {
                var text = MarketplaceModuleContent.TextOf(id)!;
                text.What.Length.Should().BeGreaterThan(80, id);
                text.Steps.Length.Should().BeGreaterThanOrEqualTo(2, id);
                text.Audience.Should().NotBeEmpty(id);
                var line = MarketplaceModuleContent.LineOf(id)!;
                line.Length.Should().BeInRange(25, 160, $"{id} {language}");
                seen[id + "|" + language] = line + text.What;
            }
        }
        foreach (var id in MarketplaceToolCards.Ids)
            seen.Where(kv => kv.Key.StartsWith(id + "|")).Select(kv => kv.Value).Should().OnlyHaveUniqueItems($"{id}: пять языков — пять разных текстов");
    }

    /// <summary>«Старт»: платные плитки пишут «+N сом/мес» (цена с сервера) или «Платно — цена уточняется», ни одна небазовая не пишет «Бесплатно / Входит в программу / Доступно / Входит в тариф».</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Start_tiles_show_server_price_or_ask_and_no_free_words(bool serverPrices)
    {
        await StartPlanOwnerAsync();
        SetPlanCode("start", "Старт");
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PromotionsV2);
        try
        {
            if (serverPrices)
                FuncModules.SetForTests(FuncModulesSnapshot.Parse(JsonDocument.Parse(
                    "{\"plan\":\"start\",\"items\":[" + string.Join(",", FuncModuleIds.All.Select(id => "{\"id\":\"" + id + "\",\"enabled\":false,\"source\":\"off\",\"free_on_plan\":true,\"monthly\":\"150.00\"}")) + "]}").RootElement.Clone()));
            var items = Tiles();
            foreach (var code in MarketplaceToolCards.Ids.Concat(["payment_qr", "receipt_link", "promotions", "coupons"]))
            {
                var tile = items.Single(i => i.Id == "module:" + code);
                var module = PaidTools.CardModule(code)!;
                var expected = serverPrices && FuncModuleIds.IsFunc(module) ? "+150 сом/мес" : "Платно — цена уточняется";
                if (code == "promotions") // признак сервера promotions_v2 включён выше — плитка не «Скоро»
                    tile.IsComingSoon.Should().BeFalse();
                tile.StatusText.Should().Be(expected, code);
                tile.TileStatusLine.Should().Be(expected, code);
                Banned().Should().NotContain(tile.StatusText, code);
            }
            foreach (var code in new[] { "shop_qr", "client_mailing" })
            {
                var tile = items.Single(i => i.Id == "module:" + code);
                tile.StatusText.Should().Be("Чтобы установить — смените тариф на «Стандарт» или выберите тариф «Своё»", code);
                tile.Primary!.Label.Should().Be("Сменить тариф", code);
            }
            foreach (var tile in items.Where(i => i.Kind == MarketplaceKind.Feature && !i.IsComingSoon))
            {
                var code = tile.Id.StartsWith("module:") ? tile.Id["module:".Length..] : tile.Id;
                if (PaidTools.RuleOf(code) == PaidTools.CardRule.Base)
                    continue;
                Banned().Should().NotContain(tile.StatusText, $"{tile.Id}: на «Старте» небазовая плитка не «бесплатная»");
            }
        }
        finally
        {
            ServerCapabilities.ResetMemoryForTests();
            FuncModules.SetForTests(null);
        }
    }

    public static IEnumerable<object[]> Matrix() => NewWindowCheck.Matrix();

    public static IEnumerable<object[]> Sections() =>
        from key in new[] { "calculator", "timesheet", "promotions", "siteorders", "sitesettings", "removals" }
        from size in new (int W, int H)[] { (1024, 768), (1366, 768) }
        select new object[] { key, size.W, size.H };

    [AvaloniaTheory]
    [MemberData(nameof(Sections))]
    public async Task Moved_window_fits_kassa_screen(string key, int w, int h)
    {
        await StartPlanOwnerAsync();
        var item = ExtraFeaturesDialog.Items().Single(i => i.Key == key);
        await NewWindowCheck.Check(item.Create, "extra-" + key, UiTheme.Light, AppLanguage.Russian, new UiSize(w, h),
            after: async _ => { for (var i = 0; i < 10; i++) { await Task.Delay(60); UiShot.Settle(1); } }, sized: true);
    }

    [AvaloniaTheory]
    [InlineData("calculator")]
    [InlineData("timesheet")]
    [InlineData("siteorders")]
    [InlineData("sitesettings")]
    public async Task Owner_opens_section_once(string key)
    {
        await StartPlanOwnerAsync();
        var kassa = new Window { Width = 1024, Height = 700 };
        kassa.Show();
        try
        {
            for (var i = 0; i < 2; i++)
                ExtraFeaturesDialog.TryOpen(kassa, new Rights(true), key).Should().BeNull(key);
            UiShot.Settle(4);
            WindowSingleton.Count.Should().Be(1, "второе открытие не создаёт второе окно");
            var window = WindowSingleton.Find("extra:" + key);
            window.Should().NotBeNull();
            window!.Close();
        }
        finally
        {
            kassa.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-04 (решение владельца «требовать покупку»): некупленный «Табель» не открывается; 2026-12-11: у него своя плитка («timesheet»), а не пункт окна.</summary>
    [AvaloniaTheory]
    [InlineData("Старт")]
    [InlineData("Мини")]
    [InlineData("Своё")]
    public async Task Timesheet_requires_purchase_same_as_menu_item(string plan)
    {
        await StartPlanOwnerAsync();
        Plan(plan);
        foreach (var bought in new[] { false, true })
        {
            UserPreferences.Instance.StaffTimesheetUnlocked = bought;
            ExtraFeaturesDialog.Items().Single(i => i.Key == "timesheet").Visible.Should().Be(bought);
            ExtraFeaturesDialog.Items().Single(i => i.Key == "calculator").Visible.Should().BeTrue("остальные пункты не меняются");
            var menu = new SideMenuViewModel(TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>(), () => { });
            menu.RefreshEntitlements();
            menu.CanViewStaffTimesheet.Should().Be(bought);
        }
    }

    [AvaloniaFact]
    public async Task Without_right_or_role_nothing_opens()
    {
        await StartPlanOwnerAsync();
        var kassa = new Window();
        kassa.Show();
        try
        {
            foreach (var item in ExtraFeaturesDialog.Items().Where(i => i.Visible && i.Permission is not null))
            {
                ExtraFeaturesDialog.TryOpen(kassa, new Rights(false), item.Key).Should().NotBeNullOrWhiteSpace($"{item.Key}: без права открыть нельзя");
                WindowSingleton.Count.Should().Be(0, item.Key);
            }
        }
        finally
        {
            kassa.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-11: пункта «Доп. функции» в боковом меню нет ни на одном тарифе и ни у какой роли.</summary>
    [AvaloniaTheory]
    [InlineData("Старт", "owner")]
    [InlineData("Мини", "admin")]
    [InlineData("Своё", "owner")]
    [InlineData("Старт", "cashier")]
    [InlineData("Стандарт", "owner")]
    public async Task Side_menu_has_no_extras_item(string plan, string role)
    {
        await StartPlanOwnerAsync();
        Plan(plan);
        Role(role);
        var view = new SideMenuView { DataContext = new SideMenuViewModel(TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>(), () => { }) };
        var window = new Window { Width = 1024, Height = 700, Content = view };
        window.Show();
        try
        {
            UiShot.Settle(4);
            view.FindControl<Button>("MiExtras")!.IsVisible.Should().BeFalse();
            view.FindControl<Button>("OldExtrasButton")!.IsVisible.Should().BeFalse();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData("Мини", "owner", true)]
    [InlineData("Старт", "cashier", false)]
    [InlineData("Стандарт", "owner", false)]
    public async Task Settings_have_employees_tab_only_for_owner_on_these_plans(string plan, string role, bool visible)
    {
        await StartPlanOwnerAsync();
        Plan(plan);
        Role(role);
        var settings = TestHost.Services.GetRequiredService<PosSettingsWindow>();
        settings.Width = 1024;
        settings.Height = 700;
        try
        {
            settings.Show();
            UiShot.Settle(6);
            var tab = settings.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "NavEmployees");
            (tab is { IsVisible: true }).Should().Be(visible);
            if (visible)
            {
                settings.SelectNavTab("employees").Should().BeTrue();
                UiShot.Settle(8);
                ServiceFormsFitUiTests.Save(settings, "new1204-extra-employees.png");
                OverlapProbe.Find(settings).Should().BeEmpty();
            }
        }
        finally
        {
            settings.Close();
            UiShot.Pump();
        }
    }
}
