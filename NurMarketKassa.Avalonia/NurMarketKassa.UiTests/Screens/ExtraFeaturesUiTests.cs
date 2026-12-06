using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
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

/// <summary>2026-12-04 (решение владельца, этап 1 плана «касса и программа владельца вместе»): «Доп. функции» кассы на «Старте», «Мини» и «Своё» — только владелец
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

    /// <summary>2026-12-04 (этап 2): перенос данных — из «Доп. функций» открываются те же окна, что в программе владельца; «Накладная» — приёмка склада.</summary>
    [AvaloniaFact]
    public async Task Import_opens_from_dialog_for_owner()
    {
        await StartPlanOwnerAsync();
        var wizardField = typeof(NurMarketKassa.AvaloniaHost.Views.BulkImportWizardWindow).GetField("_openWizard", BindingFlags.NonPublic | BindingFlags.Static)!;
        var kassa = new Window { Width = 1024, Height = 700 };
        kassa.Show();
        try
        {
            var dialog = new ExtraFeaturesDialog(kassa, new Rights(true));
            dialog.Show(kassa);
            UiShot.Settle(4);
            Press(Row(dialog, "transfer"));
            var wizard = (Window?)wizardField.GetValue(null);
            wizard.Should().NotBeNull();
            wizard!.Close();
            UiShot.Settle(4);

            dialog = new ExtraFeaturesDialog(kassa, new Rights(true));
            dialog.Show(kassa);
            UiShot.Settle(4);
            Press(Row(dialog, "clients"));
            var clients = kassa.OwnedWindows.OfType<NurMarketKassa.AvaloniaHost.Views.ClientsImportWindow>().Single();
            clients.Close();
            UiShot.Settle(4);

            var warehouse = TestHost.Services.GetRequiredService<NurMarketKassa.AvaloniaHost.Views.WarehouseWindow>();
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

    private static Button Row(Window dialog, string key) => UiDrive.Find<Button>(dialog, "Extra_" + key);

    private static void Press(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(6, 30);
    }

    public static IEnumerable<object[]> Matrix() => NewWindowCheck.Matrix();

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Dialog_fits_without_overlaps(int w, int h, UiTheme theme, AppLanguage language)
    {
        await StartPlanOwnerAsync(theme, language);
        var kassa = new Window();
        await NewWindowCheck.Check(() => new ExtraFeaturesDialog(kassa, new Rights(true)), "extra-dialog", theme, language, new UiSize(w, h), after: window =>
        {
            foreach (var key in new[] { "daysummary", "transfer", "clients", "invoice", "calculator", "timesheet", "siteorders", "sitesettings", "removals" })
                Row(window, key).IsEffectivelyVisible.Should().BeTrue(key);
            return Task.CompletedTask;
        });
    }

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
    public async Task Owner_opens_section_from_dialog_once(string key)
    {
        await StartPlanOwnerAsync();
        var kassa = new Window { Width = 1024, Height = 700 };
        kassa.Show();
        try
        {
            for (var i = 0; i < 2; i++)
            {
                var dialog = new ExtraFeaturesDialog(kassa, new Rights(true));
                dialog.Show(kassa);
                UiShot.Settle(4);
                Press(Row(dialog, key));
                dialog.IsVisible.Should().BeFalse("список закрылся");
            }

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

    /// <summary>2026-12-04 (решение владельца «требовать покупку»): некупленный «Табель» не виден ни в «Доп. функциях», ни в меню — правило одно.</summary>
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
            var kassa = new Window();
            kassa.Show();
            var dialog = new ExtraFeaturesDialog(kassa, new Rights(true));
            dialog.Show(kassa);
            UiShot.Settle(4);
            dialog.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "Extra_timesheet").Should().Be(bought);
            dialog.Close();
            kassa.Close();
            UiShot.Pump();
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
                var dialog = new ExtraFeaturesDialog(kassa, new Rights(false));
                dialog.Show(kassa);
                UiShot.Settle(3);
                Press(Row(dialog, item.Key));
                dialog.IsVisible.Should().BeTrue(item.Key);
                UiDrive.Find<TextBlock>(dialog, "ExtraStatus").IsVisible.Should().BeTrue(item.Key);
                WindowSingleton.Count.Should().Be(0, item.Key);
                dialog.Close();
            }

            // роль сменилась, пока окно было открыто (кассир вошёл вместо владельца)
            var open = new ExtraFeaturesDialog(kassa, new Rights(true));
            open.Show(kassa);
            UiShot.Settle(3);
            Role("cashier");
            Press(Row(open, "calculator"));
            open.IsVisible.Should().BeFalse();
            WindowSingleton.Count.Should().Be(0);
        }
        finally
        {
            kassa.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData("Старт", "owner", true)]
    [InlineData("Мини", "admin", true)]
    [InlineData("Своё", "owner", true)]
    [InlineData("Старт", "cashier", false)]
    [InlineData("Стандарт", "owner", false)]
    public async Task Side_menu_shows_item_only_to_owner_on_these_plans(string plan, string role, bool visible)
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
            view.FindControl<Button>("MiExtras")!.IsVisible.Should().Be(visible);
            view.FindControl<Button>("OldExtrasButton")!.IsVisible.Should().Be(visible);
            view.FindControl<Button>("MiRemovals")!.IsVisible.Should().Be(!visible, "пункт переезжает в «Доп. функции»");
            view.FindControl<TextBlock>("NewExtrasText")!.Text.Should().Be("Доп. функции");
            (view.FindControl<Button>("OldExtrasButton")!.IsEffectivelyVisible || view.FindControl<Button>("MiExtras")!.IsEffectivelyVisible)
                .Should().Be(visible, "пункт виден сразу, не в свёрнутом разделе");
            if (visible)
                foreach (var (language, code) in new[] { (AppLanguage.Russian, "ru"), (AppLanguage.Kyrgyz, "ky"), (AppLanguage.Uzbek, "uz") })
                {
                    UiShot.Setup(UiTheme.Light, language);
                    var shown = new SideMenuView { DataContext = view.DataContext };
                    window.Content = shown;
                    UiShot.Settle(4);
                    var tile = shown.FindControl<Button>("MiExtras")!.IsEffectivelyVisible ? shown.FindControl<Button>("MiExtras")! : shown.FindControl<Button>("OldExtrasButton")!;
                    tile.BringIntoView();
                    UiShot.Settle(4);
                    ServiceFormsFitUiTests.Save(window, $"new1204-extra-menu-{plan}-{code}.png");
                    var text = shown.FindControl<TextBlock>("OldExtrasText")!.Text!;
                    TextClipChecker.Find(window, "menu", code).Where(v => v.Detail.Contains(text)).Should().BeEmpty(code);
                }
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
