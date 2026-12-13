using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-11 (решение владельца, часть «Настройки, сотрудники, устройства, меню»): на «Старте», «Мини» и «Своё» платны «Сотрудники и доступы», «Разделы меню», «Перенос данных», «Выгрузка в 1С»,
/// раздел «Операции», принтер этикеток и пункты меню (Пополнение, ABC, Зарплата, Табель); «Продажи и финансы» и «Клиенты» бесплатны. Три случая: «Старт» без модуля, «Старт» с модулем, «Стандарт».
/// Модули и addons — временные (кэш во временной папке), сети нет, эталоны не трогаются.</summary>
[Collection("ServerAddonsStatic")]
public sealed class StartSchemeSettingsTests : IDisposable
{
    private const string CompanyId = "c-start-scheme";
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
    private readonly TariffCatalog? _previousCatalog = TariffApi.CachedCatalog;
    private readonly Func<JsonElement>? _previousUser = EmployeeAccessGate.CurrentUserProvider;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-startscheme-" + Guid.NewGuid().ToString("N")[..8]);

    public StartSchemeSettingsTests()
    {
        var prefs = UserPreferences.Instance;
        Directory.CreateDirectory(_dir);
        ServerAddons.DirOverride = _dir;
        FuncModules.DirOverride = _dir;
        OperationsGate.FolderOverride = _dir; // плашка «один раз» — во временную папку
        prefs.LastDataAccountKey = AppPaths.CompanyKey(CompanyId);
        prefs.UnlockedPacks.Clear();
        prefs.HiddenSections.Clear();
        prefs.LabelDesignsJson = null;
        prefs.LabelPrinterDevicePath = null;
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

    private static readonly (PaidTool Tool, string Module)[] SettingsTools =
    {
        (PaidTool.Employees, PaidTools.StaffAccessModule),
        (PaidTool.MenuSections, PaidTools.MenuSectionsModule),
        (PaidTool.DataTransfer, PaidTools.DataTransferModule),
        (PaidTool.Export1C, PaidTools.Export1CModule),
        (PaidTool.Operations, PaidTools.OperationsModule),
        (PaidTool.LabelPrinter, FuncModuleIds.LabelsScales),
    };

    // ------------------------------------------------------------------ «Старт» без модуля / с модулем / «Стандарт»

    [Fact]
    public void Start_ModulesOfferedNotConnected_SettingsToolsAreLocked()
    {
        SetPlan("start", "Старт");
        Modules(SettingsTools.Select(t => (t.Module, false)).ToArray());
        foreach (var (tool, _) in SettingsTools)
            PaidTools.IsLocked(tool).Should().BeTrue($"{tool}: на «Старте» без покупки платно");
    }

    [Theory]
    [InlineData("mini", "Мини")]
    [InlineData("custom", "Своё")]
    public void MiniAndCustom_FollowTheSameRule(string code, string name)
    {
        SetPlan(code, name);
        Modules(SettingsTools.Select(t => (t.Module, false)).ToArray());
        foreach (var (tool, _) in SettingsTools)
            PaidTools.IsLocked(tool).Should().BeTrue($"{tool}: «{name}» — то же правило, что «Старт»");
    }

    [Fact]
    public void Start_ModuleConnected_EachToolOpens()
    {
        SetPlan("start", "Старт");
        foreach (var (tool, module) in SettingsTools)
        {
            Modules(SettingsTools.Select(t => (t.Module, t.Module == module)).ToArray());
            PaidTools.IsOpen(tool).Should().BeTrue($"{tool}: модуль {module} подключён");
            foreach (var (other, _) in SettingsTools.Where(t => t.Module != module && t.Module != FuncModuleIds.LabelsScales))
                PaidTools.IsLocked(other).Should().BeTrue($"{other}: чужой модуль {tool} его не открывает");
        }
    }

    [Fact]
    public void Standard_NothingChanges()
    {
        SetPlan("standard", "Стандарт");
        Modules(SettingsTools.Select(t => (t.Module, false)).ToArray());
        foreach (var tool in Enum.GetValues<PaidTool>())
            PaidTools.IsOpen(tool).Should().BeTrue($"{tool}: на «Стандарте» ничего не закрывается");
        OperationsGate.Active.Should().BeTrue();
        StartStaffLimit.Applies.Should().BeFalse();
    }

    [Fact]
    public void Start_ServerSentNoModule_NothingToBuy_NotLocked()
    {
        SetPlan("start", "Старт");
        FuncModules.SetForTests(null);
        // 2026-12-11 (живая проверка): на самом «Старте» разделы Настроек закрыты и без модуля сервера — решение владельца «убрать из Настроек».
        foreach (var (tool, _) in SettingsTools)
            PaidTools.IsOpen(tool).Should().BeFalse($"{tool}: на «Старте» закрыто и без модуля сервера");
    }

    [Fact]
    public void KillSwitch_Off_OpensEverythingAgain()
    {
        SetPlan("start", "Старт");
        Modules(SettingsTools.Select(t => (t.Module, false)).ToArray());
        PaidTools.StartSchemeEnabled = false;
        foreach (var (tool, _) in SettingsTools)
            PaidTools.IsOpen(tool).Should().BeTrue();
    }

    [Fact]
    public void LabelPrinter_OldKeyKeepsItOpen()
    {
        SetPlan("start", "Старт");
        Modules((FuncModuleIds.LabelsScales, false));
        PaidTools.IsLocked(PaidTool.LabelPrinter).Should().BeTrue();
        UserPreferences.Instance.UnlockedPacks.Clear();
        Modules((FuncModuleIds.LabelsScales, true));
        PaidTools.IsOpen(PaidTool.LabelPrinter).Should().BeTrue("модуль «Ценники, этикетки и весы» подключён");
    }

    // ------------------------------------------------------------------ «Операции»: сохранённое не меняется, но не действует

    [Fact]
    public void Operations_Locked_AlreadyEnabledBlindRevisionRemoval_KeepWorking_MidnightAndTimesheetDoNot_ThenAllWorkAfterConnect()
    {
        // 2026-12-12 (решение владельца, аудит 12.12, п. 1): включённые до платности слепой пересчёт, ревизия вслепую и контроль удалений продолжают работать без покупки;
        // автозакрытие 23:59 и автоотметка в табеле — по-прежнему только после покупки.
        SetPlan("start", "Старт");
        var prefs = UserPreferences.Instance;
        prefs.BlindCashCount = true;
        prefs.RevisionBlind = true;
        prefs.AskCartRemovalReason = true;
        prefs.RemovalBadgeApproval = true;
        prefs.ShiftAutoCloseMidnight = true;
        prefs.StaffAutoMarkMode = StaffAutoMark.ModeShift;
        Modules((PaidTools.OperationsModule, false));

        OperationsGate.Active.Should().BeFalse();
        OperationsGate.BlindCashCount.Should().BeTrue("слепой пересчёт, включённый раньше, работает без покупки");
        OperationsGate.RevisionBlind.Should().BeTrue("ревизия вслепую, включённая раньше, работает без покупки");
        OperationsGate.AskCartRemovalReason.Should().BeTrue("причина удаления, включённая раньше, работает без покупки");
        OperationsGate.RemovalBadgeApproval.Should().BeTrue("бейдж старшего, включённый раньше, работает без покупки");
        OperationsGate.MidnightClose(true, true).Should().BeFalse();
        StaffAutoMark.Mode.Should().Be(StaffAutoMark.ModeOff);
        OperationsGate.HasSilencedSettings.Should().BeTrue("автозакрытие и автотабель не действуют");
        OperationsGate.KeptWithoutPurchase.Should().BeTrue();
        // сохранённые значения НЕ тронуты
        prefs.BlindCashCount.Should().BeTrue();
        prefs.RevisionBlind.Should().BeTrue();
        prefs.AskCartRemovalReason.Should().BeTrue();
        prefs.RemovalBadgeApproval.Should().BeTrue();
        prefs.ShiftAutoCloseMidnight.Should().BeTrue();
        prefs.StaffAutoMarkMode.Should().Be(StaffAutoMark.ModeShift);

        Modules((PaidTools.OperationsModule, true));
        OperationsGate.BlindCashCount.Should().BeTrue();
        OperationsGate.RevisionBlind.Should().BeTrue();
        OperationsGate.AskCartRemovalReason.Should().BeTrue();
        OperationsGate.RemovalBadgeApproval.Should().BeTrue();
        OperationsGate.MidnightClose(true, true).Should().BeTrue();
        StaffAutoMark.Mode.Should().Be(StaffAutoMark.ModeShift);
        OperationsGate.HasSilencedSettings.Should().BeFalse();
        OperationsGate.KeptWithoutPurchase.Should().BeFalse();
    }

    [Fact]
    public void Operations_Start_NothingEnabled_NewEnableNeedsPurchase_NoNotice()
    {
        // 2026-12-12: «включить заново или впервые на Старте — только после покупки»: раздел закрыт (Active = false), ничего не работает и плашки нет; после покупки — Active.
        SetPlan("start", "Старт");
        var prefs = UserPreferences.Instance;
        prefs.BlindCashCount = false;
        prefs.RevisionBlind = false;
        prefs.AskCartRemovalReason = false;
        prefs.RemovalBadgeApproval = false;
        prefs.ShiftAutoCloseMidnight = false;
        prefs.StaffAutoMarkMode = StaffAutoMark.ModeOff;
        Modules((PaidTools.OperationsModule, false));
        OperationsGate.Active.Should().BeFalse("включать новое можно только при открытом разделе");
        OperationsGate.BlindCashCount.Should().BeFalse();
        OperationsGate.KeptWithoutPurchase.Should().BeFalse();
        OperationsGate.NoticeDue().Should().BeFalse();
        Modules((PaidTools.OperationsModule, true));
        OperationsGate.Active.Should().BeTrue("после покупки модуля включать можно");
    }

    [Fact]
    public void Operations_Notice_OnlyKeptSettings_SaysItWorks_AndIsShownOnce()
    {
        SetPlan("start", "Старт");
        var prefs = UserPreferences.Instance;
        prefs.BlindCashCount = false;
        prefs.RevisionBlind = true; // только «работающая по-старому» — ни автозакрытия, ни автотабеля нет
        prefs.AskCartRemovalReason = false;
        prefs.RemovalBadgeApproval = false;
        prefs.ShiftAutoCloseMidnight = false;
        prefs.StaffAutoMarkMode = StaffAutoMark.ModeOff;
        Modules((PaidTools.OperationsModule, false));
        OperationsGate.HasSilencedSettings.Should().BeFalse();
        OperationsGate.NoticeDue().Should().BeTrue("плашка «теперь платно, ваша настройка работает» нужна и когда ничего не отключено");
        OperationsGate.NoticeTitle.Should().Contain("платный");
        OperationsGate.NoticeText.Should().Contain("продолжают работать");
        OperationsGate.MarkNoticeShown();
        OperationsGate.NoticeDue().Should().BeFalse("плашка — один раз");
    }

    [Fact]
    public void Operations_Standard_SavedSettingsWorkAsBefore()
    {
        SetPlan("standard", "Стандарт");
        UserPreferences.Instance.BlindCashCount = true;
        UserPreferences.Instance.StaffAutoMarkMode = StaffAutoMark.ModeLogin;
        OperationsGate.BlindCashCount.Should().BeTrue();
        StaffAutoMark.Mode.Should().Be(StaffAutoMark.ModeLogin);
    }

    [Fact]
    public void Operations_NoticeIsShownOnlyOnce()
    {
        SetPlan("start", "Старт");
        UserPreferences.Instance.BlindCashCount = true;
        Modules((PaidTools.OperationsModule, false));
        OperationsGate.NoticeDue().Should().BeTrue();
        OperationsGate.MarkNoticeShown();
        OperationsGate.NoticeDue().Should().BeFalse("плашка — один раз");
        OperationsGate.NoticeText.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Operations_NoSavedSettings_NoNotice()
    {
        SetPlan("start", "Старт");
        var prefs = UserPreferences.Instance;
        prefs.BlindCashCount = false;
        prefs.RevisionBlind = false;
        prefs.AskCartRemovalReason = false;
        prefs.RemovalBadgeApproval = false;
        prefs.ShiftAutoCloseMidnight = false;
        prefs.StaffAutoMarkMode = StaffAutoMark.ModeOff;
        Modules((PaidTools.OperationsModule, false));
        OperationsGate.NoticeDue().Should().BeFalse("нечего отключать — плашка не нужна");
    }

    // ------------------------------------------------------------------ «Разделы меню»

    [Fact]
    public void MenuSections_Locked_SavedHiddenSectionsAreIgnored_NotErased()
    {
        SetPlan("start", "Старт");
        UserPreferences.Instance.HiddenSections.Add("kassa.restock");
        Modules((PaidTools.MenuSectionsModule, false));
        SectionVisibility.IsHidden("kassa.restock").Should().BeFalse("без покупки скрытие не действует");
        UserPreferences.Instance.HiddenSections.Should().Contain("kassa.restock", "сохранённое не стирается");

        Modules((PaidTools.MenuSectionsModule, true));
        SectionVisibility.IsHidden("kassa.restock").Should().BeTrue();
    }

    [Fact]
    public void MenuSections_Standard_HidesAsBefore()
    {
        SetPlan("standard", "Стандарт");
        UserPreferences.Instance.HiddenSections.Add("kassa.restock");
        SectionVisibility.IsHidden("kassa.restock").Should().BeTrue();
    }

    // ------------------------------------------------------------------ сотрудники: лимит и минимальный режим

    [Fact]
    public void Employees_Start_WithoutModule_MinimalMode_WithModule_Full()
    {
        SetPlan("start", "Старт");
        Modules((PaidTools.StaffAccessModule, false));
        StartStaffLimit.Applies.Should().BeTrue();
        StartStaffLimit.MinimalMode.Should().BeTrue();
        Modules((PaidTools.StaffAccessModule, true));
        StartStaffLimit.MinimalMode.Should().BeFalse("модуль куплен — полный раздел");
        StartStaffLimit.Applies.Should().BeTrue("лимит 3 действует и с модулем (на «Стандарте» снимается)");
    }

    [Theory]
    [InlineData(new[] { "Владелец" }, "Кассир", StartStaffLimit.Verdict.Allowed)]
    [InlineData(new[] { "Администратор" }, "Кассир", StartStaffLimit.Verdict.Allowed)]
    [InlineData(new[] { "Администратор", "Кассир" }, "Кассир", StartStaffLimit.Verdict.LimitReached)]
    [InlineData(new[] { "Администратор", "Кассир" }, "Менеджер", StartStaffLimit.Verdict.LimitReached)]
    [InlineData(new[] { "Администратор" }, "Администратор", StartStaffLimit.Verdict.RoleTaken)]
    [InlineData(new[] { "Владелец", "Кассир" }, "Кассир", StartStaffLimit.Verdict.RoleTaken)]
    // 2026-12-12 (аудит 12.12, п. 9): любое другое название роли считается кассиром — «Продавец» лимит и «одна роль» не обходит
    [InlineData(new[] { "Владелец", "Кассир" }, "Продавец", StartStaffLimit.Verdict.RoleTaken)]
    [InlineData(new[] { "Владелец", "Продавец" }, "Кассир", StartStaffLimit.Verdict.RoleTaken)]
    [InlineData(new[] { "Администратор", "Продавец" }, "Менеджер", StartStaffLimit.Verdict.LimitReached)]
    [InlineData(new[] { "Администратор" }, "Продавец", StartStaffLimit.Verdict.Allowed)]
    [InlineData(new[] { "Продавец" }, "Администратор", StartStaffLimit.Verdict.Allowed)]
    [InlineData(new[] { "Продавец", "Менеджер" }, "Администратор", StartStaffLimit.Verdict.LimitReached)]
    [InlineData(new[] { "Владелец", "Администратор" }, null, StartStaffLimit.Verdict.Allowed)]
    public void StartStaffLimit_ThreePeople_OneOwnerOneAdminOneCashier(string[] existing, string? newRole, StartStaffLimit.Verdict expected)
    {
        SetPlan("start", "Старт");
        StartStaffLimit.Check(existing, newRole).Should().Be(expected);
    }

    [Fact]
    public void StartStaffLimit_Standard_NoLimit()
    {
        SetPlan("standard", "Стандарт");
        StartStaffLimit.Check(new[] { "Администратор", "Кассир", "Кассир", "Менеджер" }, "Кассир").Should().Be(StartStaffLimit.Verdict.Allowed);
        StartStaffLimit.LimitText(StartStaffLimit.Verdict.LimitReached).Should().Contain("Стандарт");
    }

    // ------------------------------------------------------------------ «Продажи и финансы» и «Клиенты» бесплатны

    [Fact]
    public void SalesFinanceAndClients_FreeOnStart_AbcAndOthersStayPaid()
    {
        SetPlan("start", "Старт");
        TariffGate.CanOpenSalesFinance.Should().BeTrue();
        TariffGate.CanOpenClients.Should().BeTrue();
        TariffGate.CanUseSalesAnalytics.Should().BeFalse("ABC и остальная аналитика — по-прежнему пакет");
        TariffGate.CanViewClients.Should().BeFalse("воронка, WhatsApp и рассылка — по-прежнему пакет «Клиенты»");

        var menu = new SideMenuViewModel(null!, () => { });
        menu.RefreshEntitlements();
        menu.CanViewFinance.Should().BeTrue();
        menu.CanViewSales.Should().BeTrue();
        menu.CanViewClients.Should().BeTrue();
        menu.CanViewAbc.Should().BeFalse();
        // 2026-12-11 (решение владельца «убери вообще из меню, если не куплено!»): платное без покупки в меню скрыто, а не с замком.
        menu.LockedAbc.Should().BeTrue();
        menu.ShowAbc.Should().BeFalse("ABC не куплен — пункта в меню нет");
        menu.LockedRestock.Should().BeTrue();
        menu.ShowRestock.Should().BeFalse();
        menu.LockedSalary.Should().BeTrue();
        menu.ShowSalary.Should().BeFalse();
        menu.LockedTimesheet.Should().BeTrue();
        menu.ShowTimesheet.Should().BeFalse();
    }

    [Fact]
    public void MenuItems_StartWithPacks_Open_NoLocks()
    {
        SetPlan("start", "Старт", new List<string> { "sales_analytics", "restock", "salary" });
        var menu = new SideMenuViewModel(null!, () => { });
        menu.RefreshEntitlements();
        menu.CanViewAbc.Should().BeTrue();
        menu.CanViewRestock.Should().BeTrue();
        menu.CanViewSalary.Should().BeTrue();
        menu.LockedAbc.Should().BeFalse();
        menu.LockedRestock.Should().BeFalse();
        menu.LockedSalary.Should().BeFalse();
        PaidTools.IsOpen(PaidTool.MenuAbc).Should().BeTrue();
        PaidTools.IsOpen(PaidTool.MenuTimesheet).Should().BeFalse("табель — отдельное дополнение, пакеты его не открывают");
    }

    [Fact]
    public void MenuItems_Standard_NoLocksAndNoOwnerSectionsInKassa()
    {
        SetPlan("standard", "Стандарт");
        var menu = new SideMenuViewModel(null!, () => { });
        menu.RefreshEntitlements();
        menu.LockedAbc.Should().BeFalse();
        menu.LockedRestock.Should().BeFalse();
        menu.LockedSalary.Should().BeFalse();
        menu.LockedTimesheet.Should().BeFalse();
        menu.CanViewFinance.Should().BeFalse("на «Стандарте» эти разделы — в программе владельца, как и раньше");
    }

    [Fact]
    public void MenuTools_ToolTextsExistInAllLanguages()
    {
        foreach (var tool in Enum.GetValues<PaidTool>())
        {
            PaidTools.Name(tool).Should().NotBeNullOrWhiteSpace();
            PaidTools.Benefit(tool).Should().NotBeNullOrWhiteSpace();
            PaidTools.TileOf(tool).Should().NotBeNullOrWhiteSpace();
            PaidTools.ModuleOf(tool).Should().NotBeNullOrWhiteSpace();
        }
    }
}
