using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-26 (аудит «Старта», Б1–Б5): тариф прошлого входа по компании, программа владельца по правилу кассы, модули «Закупки»/«Филиалы»
/// у владельца, одно правило StartPlanPolicy для company/modules и kassa-*, ключи и льгота — по компании. Кэши — во временной папке, сети нет.</summary>
[Collection("ServerAddonsStatic")]
public sealed class StartFixes1226Tests : IDisposable
{
    private const string CompanyId = "c-start-1226";
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;
    private static readonly PropertyInfo IsOwner = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;

    private readonly bool _wasOwner = AppMode.IsOwner;
    private readonly CompanyDto? _previousCompany = CompanyInfoService.LastCompany;
    private readonly string? _previousAccount = UserPreferences.Instance.LastDataAccountKey;
    private readonly string? _previousPlan = UserPreferences.Instance.LastKnownPlanName;
    private readonly string? _previousPlanCode = UserPreferences.Instance.LastKnownPlanCode;
    private readonly string? _previousPlanKey = UserPreferences.Instance.LastKnownPlanCompanyKey;
    private readonly string? _previousSeen = UserPreferences.Instance.StandardPlanCompanyKey;
    private readonly List<string> _previousPacks = UserPreferences.Instance.UnlockedPacks.ToList();
    private readonly TariffCatalog? _previousCatalog = TariffApi.CachedCatalog;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-start1226-" + Guid.NewGuid().ToString("N")[..8]);

    public StartFixes1226Tests()
    {
        var prefs = UserPreferences.Instance;
        Directory.CreateDirectory(_dir);
        ServerAddons.DirOverride = _dir;
        FuncModules.DirOverride = _dir;
        prefs.LastDataAccountKey = AppPaths.CompanyKey(CompanyId);
        prefs.UnlockedPacks.Clear();
        prefs.StandardPlanCompanyKey = null;
        prefs.LastKnownPlanName = null;
        prefs.LastKnownPlanCode = null;
        prefs.LastKnownPlanCompanyKey = null;
        TariffApi.SetCatalogForTests(null);
        ServerAddons.ResetMemory();
        File.WriteAllText(Path.Combine(_dir, "server-addons.json"),
            "{\"v\":1,\"account\":\"" + AppPaths.CompanyKey(CompanyId) + "\",\"loadedAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\",\"items\":[]}");
        ServerAddons.ReloadFromDiskForStand();
        FuncModuleAccess.AppVersionOverride = new Version(1, 18, 15);
        FuncModuleAccess.TodayOverride = () => new DateTime(2026, 12, 26);
        PaidTools.StartSchemeEnabled = true;
    }

    public void Dispose()
    {
        var prefs = UserPreferences.Instance;
        IsOwner.SetValue(null, _wasOwner);
        FuncModuleAccess.AppVersionOverride = null;
        FuncModuleAccess.TodayOverride = null;
        FuncModules.Reset();
        FuncModules.DirOverride = null;
        CompanyModules.SetForTests(null);
        ServerAddons.DirOverride = null;
        ServerAddons.ResetMemory();
        ServerCapabilities.SetPlanForTests(null);
        TariffApi.SetCatalogForTests(_previousCatalog);
        LastCompany.SetValue(null, _previousCompany);
        prefs.LastDataAccountKey = _previousAccount;
        prefs.LastKnownPlanName = _previousPlan;
        prefs.LastKnownPlanCode = _previousPlanCode;
        prefs.LastKnownPlanCompanyKey = _previousPlanKey;
        prefs.StandardPlanCompanyKey = _previousSeen;
        prefs.UnlockedPacks.Clear();
        prefs.UnlockedPacks.AddRange(_previousPacks);
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static JsonElement Json(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static void SetPlan(string? code, string name)
    {
        LastCompany.SetValue(null, new CompanyDto { Id = CompanyId, SubscriptionPlanName = name, Features = new List<string>() });
        ServerCapabilities.SetPlanForTests(code is null ? null : new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null,
            new PlanLimits(null, null, null), null, null));
    }

    /// <summary>Перезапуск без сети: компании и capabilities нет, остаётся только сохранённое.</summary>
    private static void GoOffline()
    {
        LastCompany.SetValue(null, null);
        ServerCapabilities.SetPlanForTests(null);
    }

    private static void Modules(params (string Id, bool Enabled, string Source)[] items)
    {
        var json = "{\"plan\":\"start\",\"items\":[" + string.Join(",", items.Select(i =>
            "{\"id\":\"" + i.Id + "\",\"enabled\":" + (i.Enabled ? "true" : "false") + ",\"source\":\"" + i.Source + "\",\"free_on_plan\":false,\"monthly\":\"200.00\"}")) + "]}";
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(Json(json)));
    }

    // ---------------------------------------------------------------- Б1: тариф прошлого входа — по компании и на диске

    [Fact]
    public void B1_StartRemembered_OfflineRestart_StaysStart_PaidStaysClosed()
    {
        SetPlan("start", "Старт");
        TariffGate.IsStartTariff.Should().BeTrue();
        _ = TariffGate.AllIncludedInPlan;
        var prefs = UserPreferences.Instance;
        prefs.LastKnownPlanCompanyKey.Should().Be(AppPaths.CompanyKey(CompanyId));
        prefs.LastKnownPlanName.Should().Be("Старт");
        prefs.LastKnownPlanCode.Should().Be("start");

        GoOffline();
        TariffGate.IsStartTariff.Should().BeTrue("без сети касса помнит «Старт» этой компании");
        TariffGate.CurrentPlanCode.Should().Be("start");
        TariffGate.PaidOnlyIfBought.Should().BeTrue("раньше здесь было false — всё платное открыто");
        Modules((FuncModuleIds.StockPro, false, "off"));
        PaidTools.IsOpen(PaidTool.WhRevision).Should().BeFalse();
    }

    [Fact]
    public void B1_OtherCompanyOnThisPc_DoesNotInheritSavedPlan()
    {
        SetPlan("start", "Старт");
        _ = TariffGate.IsStartTariff;
        GoOffline();
        UserPreferences.Instance.LastDataAccountKey = AppPaths.CompanyKey("other-company");
        TariffGate.IsStartTariff.Should().BeFalse("тариф чужой компании не применяется");
        TariffGate.CurrentPlanCode.Should().BeNull();
    }

    [Fact]
    public void B1_SavedPlan_IsWrittenToSettingsFile()
    {
        var prefs = UserPreferences.Instance;
        prefs.LastKnownPlanName = "Старт";
        prefs.LastKnownPlanCode = "start";
        prefs.LastKnownPlanCompanyKey = AppPaths.CompanyKey(CompanyId);
        prefs.SaveToDisk();
        var file = Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "user-settings.json");
        var text = File.ReadAllText(file);
        text.Should().Contain("LastKnownPlanName").And.Contain("LastKnownPlanCode").And.Contain("LastKnownPlanCompanyKey");
        text.Should().Contain(AppPaths.CompanyKey(CompanyId));
    }

    [Fact]
    public void B1_KnownNonStandardPlan_ClearsStandardMarker()
    {
        var prefs = UserPreferences.Instance;
        prefs.StandardPlanCompanyKey = AppPaths.CompanyKey(CompanyId);
        SetPlan(null, "Бизнес Плюс"); // незнакомое название, кода нет
        TariffGate.AllIncludedInPlan.Should().BeFalse();
        prefs.StandardPlanCompanyKey.Should().BeNull("тариф известен и это не «Стандарт» — старая отметка не должна открыть всё без сети");
        GoOffline();
        TariffGate.AllIncludedInPlan.Should().BeFalse();
    }

    // ---------------------------------------------------------------- Б2: программа владельца — по правилу кассы

    [Fact]
    public void B2_OwnerProgramOnStart_PaidToolsLocked_StaffLimitApplies()
    {
        IsOwner.SetValue(null, true);
        SetPlan("start", "Старт");
        Modules((FuncModuleIds.StockPro, false, "off"), (FuncModuleIds.AnalyticsPro, false, "off"));
        PaidTools.IsOpen(PaidTool.WhRevision).Should().BeFalse("раньше AppMode.IsOwner открывал всё");
        PaidTools.IsOpen(PaidTool.MenuAbc).Should().BeFalse("вкладка ABC в «Продажах и финансах» закрыта, как пункт меню");
        PaidTools.IsOpen(PaidTool.Export1C).Should().BeFalse();
        StartStaffLimit.Applies.Should().BeTrue();

        Modules((FuncModuleIds.StockPro, true, "purchased"));
        PaidTools.IsOpen(PaidTool.WhRevision).Should().BeTrue("купленное открыто");
    }

    [Fact]
    public void B2_OwnerProgramOnStandard_EverythingOpen_NoStaffLimit()
    {
        IsOwner.SetValue(null, true);
        SetPlan("standard", "Стандарт");
        Modules((FuncModuleIds.StockPro, false, "off"));
        PaidTools.IsOpen(PaidTool.WhRevision).Should().BeTrue();
        PaidTools.IsOpen(PaidTool.Employees).Should().BeTrue();
        StartStaffLimit.Applies.Should().BeFalse();
    }

    [Fact]
    public void B2_OwnerProgram_PlanNotKnownYet_NothingLocked()
    {
        IsOwner.SetValue(null, true);
        GoOffline(); // ни компании, ни сохранённого тарифа
        Modules((FuncModuleIds.StockPro, false, "off"));
        PaidTools.IsOpen(PaidTool.WhRevision).Should().BeTrue("тариф неизвестен — как раньше, ничего не закрываем");
    }

    // ---------------------------------------------------------------- Б3: «Закупки» и «Филиалы» по модулям

    [Fact]
    public void B3_PurchasingAndBranchesModules_OpenOwnerSections_OnStart()
    {
        SetPlan("start", "Старт");
        Modules((FuncModuleIds.Purchasing, false, "off"), (FuncModuleIds.Branches, false, "off"));
        TariffGate.CanUsePurchasing.Should().BeFalse();
        TariffGate.CanUseBranches.Should().BeFalse();

        Modules((FuncModuleIds.Purchasing, true, "purchased"), (FuncModuleIds.Branches, false, "off"));
        TariffGate.CanUsePurchasing.Should().BeTrue("купленный модуль «Закупки» открывает Закупки, Поставщиков, Возвраты поставщикам");
        TariffGate.CanUseBranches.Should().BeFalse();

        Modules((FuncModuleIds.Purchasing, false, "off"), (FuncModuleIds.Branches, true, "trial"));
        TariffGate.CanUseBranches.Should().BeTrue();

        SetPlan("standard", "Стандарт");
        Modules((FuncModuleIds.Purchasing, false, "off"), (FuncModuleIds.Branches, false, "off"));
        TariffGate.CanUsePurchasing.Should().BeTrue();
        TariffGate.CanUseBranches.Should().BeTrue();
    }

    // ---------------------------------------------------------------- Б4: одно правило StartPlanPolicy

    private static CompanyModulesSnapshot Company(string id, string source) =>
        CompanyModulesSnapshot.Parse(Json("{\"profile\":\"grocery\",\"modules\":[\"" + id + "\"],\"items\":[{\"id\":\"" + id + "\",\"enabled\":true,\"source\":\"" + source + "\"}]}"))!;

    // 2026-12-28 (решение владельца «слушать сервер» и для модулей компании): правило Б4 снято — включённый сервером платный модуль открыт на «Старте» при любом source.
    [Theory]
    [InlineData("default")]
    [InlineData("legacy")]
    [InlineData("tariff")]
    [InlineData("purchased")]
    [InlineData("added")]
    [InlineData("trial")]
    public void B4_PaidCompanyModule_OnStart_ServerEnabledOpens(string source)
    {
        SetPlan("start", "Старт");
        StartPlanPolicy.StrictStart.Should().BeTrue();
        foreach (var id in PaidModules)
            CompanyModules.Decide(Company(id, source), id, false, false, profileInSync: true).Should().BeTrue($"{id}/{source}");
    }

    [Fact]
    public void B4_PaidCompanyModule_OnStart_DisabledOrRemovedStaysClosed()
    {
        SetPlan("start", "Старт");
        foreach (var id in PaidModules)
        {
            var off = CompanyModulesSnapshot.Parse(Json("{\"profile\":\"grocery\",\"modules\":[],\"items\":[{\"id\":\"" + id + "\",\"enabled\":false,\"source\":\"default\"}]}"))!;
            CompanyModules.Decide(off, id, false, false, profileInSync: true).Should().BeFalse($"{id}: выключен на сервере");
            CompanyModules.Decide(Company(id, "removed"), id, true, true, profileInSync: true).Should().BeFalse($"{id}: убран владельцем");
        }
    }

    private static readonly string[] PaidModules = { ModuleIds.MeatCounter, ModuleIds.Repair, ModuleIds.TradeIn, ModuleIds.AiCashControl, ModuleIds.AiProcurement };

    [Fact]
    public void B4_SphereBaseModule_OnStart_DefaultStillOn()
    {
        SetPlan("start", "Старт");
        CompanyModules.Decide(Company(ModuleIds.Variants, "default"), ModuleIds.Variants, false, false, profileInSync: true)
            .Should().BeTrue("базовые модули сферы открыты");
    }

    [Fact]
    public void B4_FuncModuleOnlyInCompanyModules_DefaultNotAcceptedOnStart()
    {
        var today = new DateTime(2026, 12, 26);
        var v = new Version(1, 18, 15);
        FuncModuleAccess.Decide(null, Company(FuncModuleIds.StockPro, "default"), FuncModuleIds.StockPro, false, v, today, ignoreLegacy: true, ignoreServerFree: true)
            .Should().BeFalse("в func-modules модуля нет, а «по умолчанию» на «Старте» — не покупка");
        FuncModuleAccess.Decide(null, Company(FuncModuleIds.StockPro, "added"), FuncModuleIds.StockPro, false, v, today, ignoreLegacy: true, ignoreServerFree: true)
            .Should().BeTrue();
        FuncModuleAccess.Decide(null, Company(FuncModuleIds.StockPro, "default"), FuncModuleIds.StockPro, false, v, today)
            .Should().BeTrue("не «Старт» — как раньше");
    }

    // 2026-12-27 (решение владельца «слушать сервер»): правило Б4 для kassa-* снято — активное на сервере дополнение открыто при любом source и на «Старте».
    [Fact]
    public void B4_KassaAddon_AnyActiveSource_OpensOnStart_InactiveStaysLocked()
    {
        File.WriteAllText(Path.Combine(_dir, "server-addons.json"),
            "{\"v\":1,\"account\":\"" + AppPaths.CompanyKey(CompanyId) + "\",\"loadedAtUtc\":\"" + DateTime.UtcNow.ToString("o")
            + "\",\"items\":[{\"code\":\"kassa-analytics\",\"active\":true,\"source\":\"tariff\"},{\"code\":\"kassa-export\",\"active\":true,\"source\":\"key\"},"
            + "{\"code\":\"kassa-pricetag\",\"active\":true,\"source\":\"default\"},{\"code\":\"kassa-timesheet\",\"active\":true,\"source\":\"legacy\"},"
            + "{\"code\":\"kassa-loyalty\",\"active\":false,\"source\":\"tariff\"}]}");
        ServerAddons.ResetMemory();
        ServerAddons.ReloadFromDiskForStand();
        SetPlan("start", "Старт");
        ServerAddons.IsGranted("analytics").Should().BeTrue("сервер включил тарифом — касса слушает сервер");
        ServerAddons.IsGranted("pricetag").Should().BeTrue("source default — тоже открыто");
        ServerAddons.IsGranted("timesheet").Should().BeTrue("source legacy — тоже открыто");
        ServerAddons.IsGranted("export").Should().BeTrue("по ключу — открыто");
        ServerAddons.IsGranted("loyalty").Should().BeFalse("неактивное на сервере платное закрыто");
        SetPlan("mini", "Мини");
        ServerAddons.IsGranted("analytics").Should().BeTrue();
    }

    // ---------------------------------------------------------------- Б5: ключи активации — по компании

    [Fact]
    public void B5_ActivationKeys_AreResetOnCompanySwitch()
    {
        var p = new UserPreferences();
        p.WarehouseAnalyticsUnlocked = true;
        p.PriceTagEditorUnlocked = true;
        p.LabelEditorUnlocked = true;
        p.StaffTimesheetUnlocked = true;
        p.LastKnownPlanName = "Стандарт";
        p.LastKnownPlanCompanyKey = "c:prev";
        CompanyScopedSettings.ResetForAccountSwitch(p);
        p.IsKeyUnlocked("analytics").Should().BeFalse();
        p.IsKeyUnlocked("pricetag").Should().BeFalse();
        p.IsKeyUnlocked("labeleditor").Should().BeFalse();
        p.IsKeyUnlocked("timesheet").Should().BeFalse();
        p.LastKnownPlanName.Should().BeNull("тариф прежней компании не переходит к новой");
        p.LastKnownPlanCompanyKey.Should().BeNull();
    }
}
