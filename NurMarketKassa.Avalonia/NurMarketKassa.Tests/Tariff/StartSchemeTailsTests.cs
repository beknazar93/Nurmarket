using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-11 (хвосты живой проверки «Старта»): отложенные чеки (debts_pro), экран покупателя и меню смены (kassa_plus), цена «Расширенных итогов смены» (analytics_pro), срок годности в приёмке. Три случая: «Старт» без модуля, с модулем, «Стандарт». Деньги не меняются — только видимость и доступ. // было: решение владельца, часть «Настройки, сотрудники, устройства, меню»: на «Старте», «Мини» и «Своё» платны «Сотрудники и доступы», «Разделы меню», «Перенос данных», «Выгрузка в 1С»,
/// раздел «Операции», принтер этикеток и пункты меню (Пополнение, ABC, Зарплата, Табель); «Продажи и финансы» и «Клиенты» бесплатны. Три случая: «Старт» без модуля, «Старт» с модулем, «Стандарт».
/// Модули и addons — временные (кэш во временной папке), сети нет, эталоны не трогаются.</summary>
[Collection("ServerAddonsStatic")]
public sealed class StartSchemeTailsTests : IDisposable
{
    private const string CompanyId = "c-start-tails";
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;

    private readonly CompanyDto? _previousCompany = CompanyInfoService.LastCompany;
    private readonly string? _previousAccount = UserPreferences.Instance.LastDataAccountKey;
    private readonly string? _previousPlan = UserPreferences.Instance.LastKnownPlanName;
    private readonly string? _previousDesigns = UserPreferences.Instance.LabelDesignsJson;
    private readonly DateTime? _previousGrace = UserPreferences.Instance.ScalesGraceUntil;
    private readonly List<string> _previousPacks = UserPreferences.Instance.UnlockedPacks.ToList();
    private readonly List<string> _previousHidden = UserPreferences.Instance.HiddenSections.ToList();
    private readonly bool _previousBlind = UserPreferences.Instance.BlindCashCount;
    private readonly bool _previousRevisionBlind = UserPreferences.Instance.RevisionBlind;
    private readonly bool _previousAskRemoval = UserPreferences.Instance.AskCartRemovalReason;
    private readonly bool _previousBadge = UserPreferences.Instance.RemovalBadgeApproval;
    private readonly bool? _previousMidnight = UserPreferences.Instance.ShiftAutoCloseMidnight;
    private readonly string? _previousAutoMark = UserPreferences.Instance.StaffAutoMarkMode;
    private readonly string? _previousLabelPrinter = UserPreferences.Instance.LabelPrinterDevicePath;
    private readonly bool _previousDisplayEnabled = UserPreferences.Instance.CustomerDisplay.IsEnabled;
    private readonly string? _previousDisplayScreen = UserPreferences.Instance.CustomerDisplay.SelectedScreenId;
    private readonly int? _previousDisplayWindowX = UserPreferences.Instance.CustomerDisplay.WindowX;
    private readonly AppLanguage _previousLanguage = UserPreferences.Instance.Language;
    private readonly TariffCatalog? _previousCatalog = TariffApi.CachedCatalog;
    private readonly Func<JsonElement>? _previousUser = EmployeeAccessGate.CurrentUserProvider;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-startscheme-tails-" + Guid.NewGuid().ToString("N")[..8]);

    public StartSchemeTailsTests()
    {
        var prefs = UserPreferences.Instance;
        Directory.CreateDirectory(_dir);
        ServerAddons.DirOverride = _dir;
        FuncModules.DirOverride = _dir;
        OperationsGate.FolderOverride = _dir; // плашка «один раз» — во временную папку
        CustomerDisplayGate.FolderOverride = _dir;
        prefs.Language = AppLanguage.Russian;
        prefs.LastDataAccountKey = AppPaths.CompanyKey(CompanyId);
        prefs.UnlockedPacks.Clear();
        prefs.HiddenSections.Clear();
        prefs.LabelDesignsJson = null;
        prefs.LabelPrinterDevicePath = null;
        prefs.CustomerDisplay.SelectedScreenId = null; // 2026-12-12: «экран настроен раньше» решают эти два поля — каждый тест начинает с нуля
        prefs.CustomerDisplay.WindowX = null;
        prefs.ScalesGraceUntil = new DateTime(2020, 1, 1);
        TariffApi.SetCatalogForTests(null);
        ServerAddons.ResetMemory();
        File.WriteAllText(Path.Combine(_dir, "server-addons.json"),
            "{\"v\":1,\"account\":\"" + AppPaths.CompanyKey(CompanyId) + "\",\"loadedAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\",\"items\":[]}");
        ServerAddons.ReloadFromDiskForStand();
        FuncModuleAccess.AppVersionOverride = new Version(1, 18, 6);
        FuncModuleAccess.TodayOverride = () => new DateTime(2026, 12, 10);
        PaidTools.StartSchemeEnabled = true;
        User("owner");
    }

    public void Dispose()
    {
        var prefs = UserPreferences.Instance;
        PaidTools.StartSchemeEnabled = true;
        OperationsGate.FolderOverride = null;
        CustomerDisplayGate.FolderOverride = null;
        prefs.CustomerDisplay.IsEnabled = _previousDisplayEnabled;
        prefs.CustomerDisplay.SelectedScreenId = _previousDisplayScreen;
        prefs.CustomerDisplay.WindowX = _previousDisplayWindowX;
        prefs.Language = _previousLanguage;
        TariffApi.SetCatalogForTests(_previousCatalog);
        FuncModuleAccess.AppVersionOverride = null;
        FuncModuleAccess.TodayOverride = null;
        FuncModules.Reset();
        FuncModules.DirOverride = null;
        CompanyModules.SetForTests(null);
        ServerAddons.DirOverride = null;
        ServerAddons.ResetMemory();
        ServerCapabilities.SetPlanForTests(null);
        TariffApi.SetCatalogForTests(_previousCatalog);
        EmployeeAccessGate.CurrentUserProvider = _previousUser;
        LastCompany.SetValue(null, _previousCompany);
        prefs.LastDataAccountKey = _previousAccount;
        prefs.LastKnownPlanName = _previousPlan;
        prefs.LabelDesignsJson = _previousDesigns;
        prefs.LabelPrinterDevicePath = _previousLabelPrinter;
        prefs.ScalesGraceUntil = _previousGrace;
        prefs.BlindCashCount = _previousBlind;
        prefs.RevisionBlind = _previousRevisionBlind;
        prefs.AskCartRemovalReason = _previousAskRemoval;
        prefs.RemovalBadgeApproval = _previousBadge;
        prefs.ShiftAutoCloseMidnight = _previousMidnight;
        prefs.StaffAutoMarkMode = _previousAutoMark;
        prefs.UnlockedPacks.Clear();
        prefs.UnlockedPacks.AddRange(_previousPacks);
        prefs.HiddenSections.Clear();
        prefs.HiddenSections.AddRange(_previousHidden);
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static void User(string role)
    {
        var payload = JsonDocument.Parse("{\"role\":\"" + role + "\",\"email\":\"u@test.kg\"}").RootElement.Clone();
        EmployeeAccessGate.CurrentUserProvider = () => payload;
    }

    private static JsonElement Json(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static void SetPlan(string code, string name, List<string>? features = null)
    {
        UserPreferences.Instance.LastKnownPlanName = name;
        LastCompany.SetValue(null, new CompanyDto { Id = CompanyId, SubscriptionPlanName = name, Features = features ?? new List<string>() });
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null,
            new PlanLimits(null, null, null), null, null));
    }

    private static void Modules(params (string Id, bool Enabled)[] items)
    {
        var json = "{\"plan\":\"start\",\"items\":[" + string.Join(",", items.Select(i =>
            "{\"id\":\"" + i.Id + "\",\"enabled\":" + (i.Enabled ? "true" : "false") + ",\"source\":\"" + (i.Enabled ? "purchased" : "off") + "\",\"free_on_plan\":false,\"monthly\":\"200.00\"}")) + "]}";
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(Json(json)));
    }

    private static TariffCatalog Catalog(params (string Code, decimal Once, decimal Monthly)[] packs) =>
        new([], packs.Select(p => new TariffPack(p.Code, p.Code, null, p.Once, p.Monthly, ["standard"])).ToList());

    // ───────────── 1. отложенные чеки (debts_pro) ─────────────

    [Fact]
    public void Parked_Start_WithoutModule_HidesButtonAndMenu_EvenIfServerListsDebtsFeature()
    {
        SetPlan("start", "Старт", new List<string> { "debts" }); // сервер присылает пакет долгов в списке функций компании
        Modules(("debts_pro", false));
        PaidTools.IsLocked(PaidTool.ParkedReceipts).Should().BeTrue("не куплено — кнопка «Отложить» и пункт меню скрыты");
        PaidTools.ShowParkedList(hasHeld: false).Should().BeFalse();
        TariffGate.CanUseDebts.Should().BeTrue("прежний пакет долгов (некорректные чеки, долги в «Клиентах») этим не меняется");
    }

    [Fact]
    public void Parked_Start_WithoutModule_StillShowsListWhileHeldReceiptsExist()
    {
        SetPlan("start", "Старт", new List<string>());
        Modules(("debts_pro", false));
        PaidTools.ShowParkedList(hasHeld: true).Should().BeTrue("уже отложенные чеки не теряются: открыть и провести можно, один путь — пункт «Отложенные чеки» / «Список отлож.»");
        PaidTools.IsLocked(PaidTool.ParkedReceipts).Should().BeTrue("а новую «Отложить» всё равно скрыта");
    }

    [Fact]
    public void Parked_Start_WithModule_Opens_AndStandardAndMiniAreAsBefore()
    {
        SetPlan("start", "Старт", new List<string>());
        Modules(("debts_pro", true));
        PaidTools.IsOpen(PaidTool.ParkedReceipts).Should().BeTrue();
        PaidTools.ShowParkedList(false).Should().BeTrue();
        SetPlan("standard", "Стандарт");
        Modules(("debts_pro", false));
        PaidTools.IsOpen(PaidTool.ParkedReceipts).Should().BeTrue("«Стандарт» без изменений");
        SetPlan("mini", "Мини", new List<string>());
        PaidTools.IsOpen(PaidTool.ParkedReceipts).Should().BeTrue("«Мини» без изменений: схема решает только «Старт»");
    }

    // ───────────── 2. экран покупателя (kassa_plus) ─────────────

    [Fact]
    public void CustomerDisplay_Start_WithoutModule_NewDisplay_DoesNotOpen_NoNotice_KeepsSavedValue()
    {
        SetPlan("start", "Старт");
        Modules(("kassa_plus", false));
        UserPreferences.Instance.CustomerDisplay.IsEnabled = true; // 2026-12-12: экран ни разу не показывался (ни монитор, ни окно не запомнены) — новый, до покупки не открывается
        CustomerDisplayGate.ConfiguredBefore.Should().BeFalse();
        CustomerDisplayGate.Available.Should().BeFalse();
        CustomerDisplayGate.Active.Should().BeFalse("новый экран — только после покупки: окно не открывается, Ctrl+M и клавиша молчат");
        UserPreferences.Instance.CustomerDisplay.IsEnabled.Should().BeTrue("сохранённое значение не меняется");
        CustomerDisplayGate.NoticeDue().Should().BeFalse("нечему «продолжать работать» — плашка не нужна");
        new SideMenuViewModel(null!, () => { }).ShowCustomerDisplay.Should().BeFalse("пункта «Экран покупателя» в меню нет");
    }

    [Theory]
    [InlineData("screen")]
    [InlineData("window")]
    public void CustomerDisplay_Start_WithoutModule_AlreadyConfigured_KeepsWorking_NoticeOnce(string how)
    {
        // 2026-12-12 (решение владельца 11.12, аудит 12.12): экран, уже настроенный до платности, при обновлении не выключается.
        SetPlan("start", "Старт");
        Modules(("kassa_plus", false));
        var display = UserPreferences.Instance.CustomerDisplay;
        display.IsEnabled = true;
        if (how == "screen")
            display.SelectedScreenId = "\\\\.\\DISPLAY2";
        else
            display.WindowX = 1920;
        CustomerDisplayGate.ConfiguredBefore.Should().BeTrue();
        CustomerDisplayGate.Available.Should().BeTrue();
        CustomerDisplayGate.Active.Should().BeTrue("уже настроенный экран продолжает открываться сам");
        new SideMenuViewModel(null!, () => { }).ShowCustomerDisplay.Should().BeTrue("пункт меню и клавиша остаются");
        CustomerDisplayGate.NoticeDue().Should().BeTrue("одноразовая плашка «теперь платный, ваш работает»");
        CustomerDisplayGate.MarkNoticeShown();
        CustomerDisplayGate.NoticeDue().Should().BeFalse("плашка «подключите» — один раз");
        display.IsEnabled = false;
        CustomerDisplayGate.Active.Should().BeFalse("выключенное владельцем остаётся выключенным");
        display.IsEnabled = true;
        CustomerDisplayGate.Active.Should().BeTrue("а включённое обратно — снова работает без покупки");
    }

    [Fact]
    public void Notices_OnlyForOwnerOrAdmin_NotForCashier()
    {
        // 2026-12-12 (аудит 12.12): плашки «Операции» и «Экран покупателя» видит владелец или администратор; кассир не видит, и «показано» за него не ставится.
        SetPlan("start", "Старт");
        Modules(("kassa_plus", false), ("operations_pro", false));
        UserPreferences.Instance.CustomerDisplay.IsEnabled = true;
        UserPreferences.Instance.CustomerDisplay.SelectedScreenId = "DISPLAY2";
        UserPreferences.Instance.BlindCashCount = true;
        CustomerDisplayGate.NoticeDue().Should().BeTrue();
        OperationsGate.NoticeDue().Should().BeTrue();
        User("cashier");
        CustomerDisplayGate.NoticeDueForCurrentUser().Should().BeFalse();
        OperationsGate.NoticeDueForCurrentUser().Should().BeFalse();
        User("admin");
        CustomerDisplayGate.NoticeDueForCurrentUser().Should().BeTrue();
        OperationsGate.NoticeDueForCurrentUser().Should().BeTrue();
        User("owner");
        CustomerDisplayGate.NoticeDueForCurrentUser().Should().BeTrue("кассир плашку не «съел»: владелец её ещё увидит");
        OperationsGate.NoticeDueForCurrentUser().Should().BeTrue();
    }

    [Fact]
    public void PaidToolConnectAction_TileMissing_Support_Cashier_AskOwner_TilePresent_Connect()
    {
        // 2026-12-12 (аудит 12.12, п. 4–5): сервер модуль не прислал — «Написать в поддержку»; кассиру — «Обратитесь к владельцу»; есть плитка — «Подключить».
        SetPlan("start", "Старт");
        Modules(("kassa_plus", false)); // staff_access, operations_pro, menu_sections, data_transfer, export_1c сервер не присылает
        foreach (var tool in new[] { PaidTool.Employees, PaidTool.MenuSections, PaidTool.DataTransfer, PaidTool.Export1C, PaidTool.Operations })
        {
            PaidTools.HasMarketplaceTile(tool).Should().BeFalse(tool.ToString());
            PaidTools.ActionFor(tool, mayConnect: true).Should().Be(PaidTools.ConnectAction.Support, tool.ToString());
            PaidTools.ActionFor(tool, mayConnect: false).Should().Be(PaidTools.ConnectAction.AskOwner, tool.ToString());
        }
        PaidTools.HasMarketplaceTile(PaidTool.CustomerDisplay).Should().BeTrue();
        PaidTools.ActionFor(PaidTool.CustomerDisplay, mayConnect: true).Should().Be(PaidTools.ConnectAction.Connect);
        PaidTools.ActionFor(PaidTool.CustomerDisplay, mayConnect: false).Should().Be(PaidTools.ConnectAction.AskOwner);
        PaidTools.HasMarketplaceTile(PaidTool.MenuAbc).Should().BeTrue("плитка пакета ABC-анализа есть всегда");
        Modules(("staff_access", false), ("operations_pro", false));
        PaidTools.ActionFor(PaidTool.Employees, mayConnect: true).Should().Be(PaidTools.ConnectAction.Connect, "сервер модуль прислал — плитка есть");
        PaidTools.ActionFor(PaidTool.Operations, mayConnect: true).Should().Be(PaidTools.ConnectAction.Connect);
    }

    [Fact]
    public void CustomerDisplay_Start_WithModule_OpensAgainBySavedValue_AndStandardIsOpen()
    {
        SetPlan("start", "Старт");
        Modules(("kassa_plus", true));
        UserPreferences.Instance.CustomerDisplay.IsEnabled = true;
        CustomerDisplayGate.Active.Should().BeTrue("после покупки экран снова открывается сам");
        CustomerDisplayGate.NoticeDue().Should().BeFalse();
        SetPlan("standard", "Стандарт");
        Modules(("kassa_plus", false));
        CustomerDisplayGate.Active.Should().BeTrue("«Стандарт» без изменений");
        UserPreferences.Instance.CustomerDisplay.IsEnabled = false;
        CustomerDisplayGate.Active.Should().BeFalse("выключенное владельцем остаётся выключенным");
    }

    // ───────────── 3. меню смены: X-отчёт и внесение/изъятие — бесплатно на всех тарифах (решение владельца 12.12) ─────────────

    [Fact]
    public void ShiftMenu_Start_XReportAndCashOps_AreAlwaysThere_ExtendedAnalyticsStaysPaid()
    {
        SetPlan("start", "Старт");
        Modules(("analytics_pro", false), ("kassa_plus", false));
        Enum.GetNames<PaidTool>().Should().NotContain(n => n == "XReport" || n == "CashOps", "платного замка у X-отчёта и «Внесения / изъятия» нет");
        KassaMainViewRules.ShiftPillTooltip(null).Should().Contain("X-отчёт").And.Contain("внесение", "без покупки пункты меню смены на месте");
        TariffGate.CanUseShiftAnalytics.Should().BeFalse("платна только расширенная аналитика смены");
        Modules(("analytics_pro", true), ("kassa_plus", false));
        TariffGate.CanUseShiftAnalytics.Should().BeTrue();
    }

    // ───────────── 5. одна серверная цена «Расширенных итогов смены» ─────────────

    [Fact]
    public void ShiftStats_Price_IsTheModulePrice_NotTheOldPack()
    {
        SetPlan("start", "Старт");
        TariffApi.SetCatalogForTests(Catalog(("shift_analytics", 1500m, 400m)));
        Modules(("analytics_pro", false)); // monthly = 200 в тестовом ответе
        TariffGate.ServerPackPrice("shiftstats").Should().Be((0m, 200m), "цена модуля analytics_pro, как в окне X-отчёта");
        TariffGate.PackPriceText("shiftstats").Should().NotContain("1500").And.NotContain("400").And.Contain("200");
        FuncModules.SetForTests(null);
        TariffGate.ServerPackPrice("shiftstats").Should().Be((1500m, 400m), "сервер модуль не прислал — прежняя цена пакета из каталога (вписанных сумм нет)");
    }

    // ───────────── 7. срок годности и партия в приёмке ─────────────

    [Fact]
    public void ReceivingBatchButton_Start_NeedsStockPro()
    {
        SetPlan("start", "Старт");
        Modules(("stock_pro", false));
        PaidTools.IsLocked(PaidTool.WhExpiry).Should().BeTrue("кнопка «Срок годности и партия» в строке приёмки скрыта (WarehouseWindow.BatchFieldsOn и «Закупки»)");
        Modules(("stock_pro", true));
        PaidTools.IsLocked(PaidTool.WhExpiry).Should().BeFalse();
        SetPlan("standard", "Стандарт");
        Modules(("stock_pro", false));
        PaidTools.IsLocked(PaidTool.WhExpiry).Should().BeFalse("«Стандарт» без изменений");
    }
}
