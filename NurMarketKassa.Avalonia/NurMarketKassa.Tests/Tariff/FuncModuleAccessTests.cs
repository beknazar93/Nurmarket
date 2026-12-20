using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-10 (просьба бэкенда, Умар): доступ = старое правило ИЛИ включённый модуль-функция. Таблица соответствия, ИЛИ-логика (старое / модуль / оба / ничего),
/// min_app_version (ниже / равно / выше / нет поля), legacy и срок. Список addons — файл кэша во временной папке, сети нет.</summary>
[Collection("ServerAddonsStatic")]
public sealed class FuncModuleAccessTests : IDisposable
{
    private const string CompanyId = "c-func-access";
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;

    private readonly CompanyDto? _previousCompany = CompanyInfoService.LastCompany;
    private readonly string? _previousAccount = UserPreferences.Instance.LastDataAccountKey;
    private readonly string? _previousPlan = UserPreferences.Instance.LastKnownPlanName;
    private readonly string? _previousSeen = UserPreferences.Instance.StandardPlanCompanyKey;
    private readonly string? _previousDesigns = UserPreferences.Instance.LabelDesignsJson;
    private readonly DateTime? _previousGrace = UserPreferences.Instance.ScalesGraceUntil;
    private readonly List<string> _previousPacks = UserPreferences.Instance.UnlockedPacks.ToList();
    private readonly TariffCatalog? _previousCatalog = TariffApi.CachedCatalog;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-funcaccess-" + Guid.NewGuid().ToString("N")[..8]);

    public FuncModuleAccessTests()
    {
        var prefs = UserPreferences.Instance;
        Directory.CreateDirectory(_dir);
        ServerAddons.DirOverride = _dir;
        FuncModules.DirOverride = _dir; // 2026-12-11: кэш модулей-функций — во временную папку
        prefs.LastDataAccountKey = AppPaths.CompanyKey(CompanyId);
        prefs.UnlockedPacks.Clear();
        prefs.StandardPlanCompanyKey = null;
        prefs.LabelDesignsJson = null;
        prefs.ScalesGraceUntil = new DateTime(2020, 1, 1);
        TariffApi.SetCatalogForTests(null);
        ServerAddons.ResetMemory();
        File.WriteAllText(Path.Combine(_dir, "server-addons.json"),
            "{\"v\":1,\"account\":\"" + AppPaths.CompanyKey(CompanyId) + "\",\"loadedAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\",\"items\":[]}");
        ServerAddons.ReloadFromDiskForStand();
        FuncModuleAccess.AppVersionOverride = new Version(1, 18, 6);
        FuncModuleAccess.TodayOverride = () => new DateTime(2026, 12, 10);
    }

    public void Dispose()
    {
        var prefs = UserPreferences.Instance;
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
        prefs.StandardPlanCompanyKey = _previousSeen;
        prefs.LabelDesignsJson = _previousDesigns;
        prefs.ScalesGraceUntil = _previousGrace;
        prefs.UnlockedPacks.Clear();
        prefs.UnlockedPacks.AddRange(_previousPacks);
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static JsonElement Json(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static void SetPlan(string code, string name, List<string>? features, bool showcase = false)
    {
        UserPreferences.Instance.LastKnownPlanName = name;
        LastCompany.SetValue(null, new CompanyDto { Id = CompanyId, SubscriptionPlanName = name, Features = features, CanViewShowcase = showcase });
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null,
            new PlanLimits(null, null, null), null, null));
    }

    /// <summary>Ответ users/func-modules/ с одним модулем.</summary>
    private static void Func(string id, bool enabled, string source = "purchased", string? until = null, string? minApp = null, bool freeOnPlan = false)
    {
        var json = "{\"plan\":\"start\",\"items\":[{\"id\":\"" + id + "\",\"enabled\":" + (enabled ? "true" : "false") + ",\"source\":\"" + source + "\",\"free_on_plan\":" + (freeOnPlan ? "true" : "false")
            + (until is null ? "" : ",\"until\":\"" + until + "\"") + (minApp is null ? "" : ",\"min_app_version\":\"" + minApp + "\"") + "}]}";
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(Json(json)));
    }

    private static Dictionary<string, bool> Gates() => new()
    {
        ["ai"] = TariffGate.CanUseAi,
        ["clients"] = TariffGate.CanViewClients,
        ["sales_analytics"] = TariffGate.CanUseSalesAnalytics,
        ["restock"] = TariffGate.CanUseRestock,
        ["salary"] = TariffGate.CanUseSalary,
        ["debts"] = TariffGate.CanUseDebts,
        ["service"] = TariffGate.CanUseService,
        ["telegram_bot"] = TariffGate.CanUseTelegramBot,
        ["shift_analytics"] = TariffGate.CanUseShiftAnalytics,
        ["analytics_export"] = TariffGate.CanUseAnalyticsExport,
        ["labeleditor"] = TariffGate.LabelEditorAvailable,
        ["scales"] = TariffGate.ScalesOneFreePlan ? TariffGate.ScalesMultiOpen : TariffGate.CanUseScales, // 2026-12-12: на «Старте» одни весы бесплатны (CanUseScales всегда true) — платная часть «несколько весов» (ScalesMultiOpen)
        ["showcase"] = ShowcaseApiService.IsShowcaseConnected,
    };

    private static string[] Open() => Gates().Where(g => g.Value).Select(g => g.Key).ToArray();

    // ───────────────────────────── таблица соответствия ─────────────────────────────

    [Fact]
    public void Map_covers_only_known_modules_and_has_expected_rows()
    {
        FuncModuleAccess.Map.Keys.Should().OnlyContain(k => FuncModuleIds.IsFunc(k));
        // без записи: в кассе по старым кодам не закрывались, только права сотрудника
        FuncModuleIds.All.Except(FuncModuleAccess.Map.Keys, StringComparer.OrdinalIgnoreCase)
            .Should().BeEquivalentTo(FuncModuleIds.StockPro, FuncModuleIds.Branches, FuncModuleIds.KassaPlus);
    }

    [Theory]
    [InlineData("purchasing", "restock", "")]
    [InlineData("labels_scales", "scales", "pricetag,bulktag,labeleditor,scales")]
    [InlineData("analytics_pro", "sales_analytics,analytics_export,shift_analytics", "analytics,export,shiftstats")]
    [InlineData("clients_loyalty", "clients", "loyalty")]
    [InlineData("debts_pro", "debts", "")]
    [InlineData("staff_pay", "salary", "timesheet")]
    [InlineData("ai_nur", "ai", "")]
    [InlineData("online_store", "telegram_bot", "telegram")]
    public void Map_rows(string module, string features, string addons)
    {
        var row = FuncModuleAccess.Map[module];
        row.Features.Should().BeEquivalentTo(features.Split(',', StringSplitOptions.RemoveEmptyEntries));
        row.Addons.Should().BeEquivalentTo(addons.Split(',', StringSplitOptions.RemoveEmptyEntries));
        FuncModuleAccess.Map["online_store"].Showcase.Should().BeTrue();
    }

    [Fact]
    public void Map_addons_are_real_server_slugs()
    {
        foreach (var slug in FuncModuleAccess.Map.Values.SelectMany(v => v.Addons))
            ServerAddons.Slugs.Should().Contain(slug);
    }

    // ───────────────────────────── ИЛИ: старое правило / модуль / оба / ничего ─────────────────────────────

    [Fact]
    public void Neither_old_rule_nor_module_closes_everything_on_start()
    {
        SetPlan("start", "Старт", new List<string>());
        Open().Should().BeEmpty();
    }

    [Fact]
    public void Module_alone_opens_its_functions_and_only_them()
    {
        SetPlan("start", "Старт", new List<string>());
        Func("analytics_pro", enabled: true);

        Open().Should().BeEquivalentTo("sales_analytics", "analytics_export", "shift_analytics");
        UserPreferences.Instance.WarehouseAnalyticsUnlocked.Should().BeTrue();
        UserPreferences.Instance.AnalyticsExportUnlocked.Should().BeTrue();
        UserPreferences.Instance.ShiftAnalyticsUnlocked.Should().BeTrue();
        UserPreferences.Instance.PriceTagEditorUnlocked.Should().BeFalse();
        TariffGate.HasPack(TariffGate.Packs.SalesAnalytics).Should().BeTrue();
    }

    [Fact]
    public void Old_rule_alone_still_opens_without_any_module()
    {
        SetPlan("start", "Старт", new List<string> { "sales_analytics", "ai" });

        Open().Should().BeEquivalentTo("sales_analytics", "ai");
        FuncModules.Snapshot.Should().BeNull();
    }

    [Fact]
    public void Old_rule_stays_open_when_module_is_off_or_answer_has_no_such_module()
    {
        SetPlan("start", "Старт", new List<string> { "sales_analytics" });
        Func("analytics_pro", enabled: false, source: "off");
        TariffGate.CanUseSalesAnalytics.Should().BeTrue("модуль выключен, но пакет куплен по-старому: ничего не отнимаем");

        Func("ai_nur", enabled: true);
        Open().Should().BeEquivalentTo("sales_analytics", "ai");
    }

    [Fact]
    public void Both_old_rule_and_module_open()
    {
        SetPlan("start", "Старт", new List<string> { "ai" });
        Func("ai_nur", enabled: true);
        TariffGate.CanUseAi.Should().BeTrue();
    }

    [Fact]
    public void Module_from_company_modules_response_opens_too()
    {
        SetPlan("start", "Старт", new List<string>());
        CompanyModules.SetForTests(CompanyModulesSnapshot.Parse(Json("""{"profile":"grocery","modules":["staff_pay"],"items":[{"id":"staff_pay","enabled":true,"source":"added"}]}""")));

        Open().Should().BeEquivalentTo("salary");
        UserPreferences.Instance.StaffTimesheetUnlocked.Should().BeTrue();
    }

    [Fact]
    public void Module_removed_by_owner_in_company_modules_does_not_open()
    {
        SetPlan("start", "Старт", new List<string>());
        CompanyModules.SetForTests(CompanyModulesSnapshot.Parse(Json("""{"profile":"grocery","modules":["staff_pay"],"items":[{"id":"staff_pay","enabled":true,"source":"removed"}]}""")));

        Open().Should().BeEmpty();
    }

    [Theory]
    [InlineData("purchasing", "restock")]
    [InlineData("debts_pro", "debts")]
    [InlineData("staff_pay", "salary")]
    [InlineData("clients_loyalty", "clients")]
    [InlineData("ai_nur", "ai")]
    public void Each_pack_module_opens_its_pack_on_mini_and_custom(string module, string gate)
    {
        foreach (var (code, name) in new[] { ("mini", "Мини"), ("custom", "Своё") })
        {
            SetPlan(code, name, new List<string>());
            FuncModules.Reset();
            Open().Should().BeEmpty();
            Func(module, enabled: true);
            Open().Should().BeEquivalentTo(gate);
            TariffGate.HasPackForKassaSection(gate == "sales_analytics" ? "salesanalytics" : gate).Should().BeTrue();
        }
    }

    [Fact]
    public void Labels_and_scales_module_opens_editor_and_scales()
    {
        UserPreferences.Instance.ScalesGraceUntil = new DateTime(2020, 1, 1);
        SetPlan("start", "Старт", new List<string>());
        Func("labels_scales", enabled: true);

        Open().Should().BeEquivalentTo("labeleditor", "scales");
        UserPreferences.Instance.PriceTagEditorUnlocked.Should().BeTrue();
        UserPreferences.Instance.BulkPriceTagUnlocked.Should().BeTrue();
        TariffGate.ScalesInKassa.Should().BeTrue();
    }

    [Fact]
    public void Online_store_module_opens_site_and_telegram_bot()
    {
        SetPlan("start", "Старт", new List<string>(), showcase: false);
        ShowcaseApiService.IsShowcaseConnected.Should().BeFalse();
        Func("online_store", enabled: true);

        Open().Should().BeEquivalentTo("showcase", "telegram_bot");
    }

    [Fact]
    public void Modules_without_old_gates_open_nothing_extra()
    {
        SetPlan("start", "Старт", new List<string>());
        foreach (var id in new[] { "stock_pro", "branches", "kassa_plus" })
        {
            Func(id, enabled: true);
            Open().Should().BeEmpty(id);
        }
    }

    [Fact]
    public void Loyalty_does_not_switch_on_by_itself_for_included_or_legacy_modules()
    {
        SetPlan("start", "Старт", new List<string>());
        var account = UserPreferences.Instance.LastDataAccountKey;

        foreach (var source in new[] { "default", "legacy" })
        {
            Func("clients_loyalty", enabled: true, source: source, freeOnPlan: source == "default");
            ServerAddons.IsGranted("loyalty", account).Should().BeFalse($"баллы меняют сумму чека — «{source}» их не включает");
            // 2026-12-11: на «Старте» «default» и «legacy» вообще не открывают модуль (StartPlanPolicy); «Клиенты-база» открываются отдельным правилом (TariffGate.CanOpenClients), а не этим модулем.
            FuncModuleAccess.IsOn("clients_loyalty").Should().BeFalse($"«{source}» на «Старте» не принимается");
        }

        Func("clients_loyalty", enabled: true, source: "added");
        ServerAddons.IsGranted("loyalty", account).Should().BeTrue("владелец подключил модуль сам");
        Func("clients_loyalty", enabled: true, source: "trial");
        ServerAddons.IsGranted("loyalty", account).Should().BeTrue();
    }

    [Fact]
    public void Standard_plan_stays_all_open_with_or_without_modules()
    {
        SetPlan("standard", "Стандарт", new List<string>());
        Open().Should().Contain(["ai", "clients", "sales_analytics", "restock", "salary", "debts", "telegram_bot", "labeleditor", "scales", "showcase"]);
        Func("ai_nur", enabled: false, source: "off");
        Open().Should().Contain("ai", "модуль выключен — «Стандарт» всё равно всё открыт");
    }

    [Fact]
    public void Server_without_func_modules_changes_nothing()
    {
        SetPlan("start", "Старт", new List<string> { "clients" });
        FuncModules.Reset();
        CompanyModules.SetForTests(null);

        Open().Should().BeEquivalentTo("clients");
    }

    // ───────────────────────────── min_app_version ─────────────────────────────

    [Theory]
    [InlineData("1.18.5", true)]    // версия кассы выше
    [InlineData("1.18.6", true)]    // равна
    [InlineData("1.18.7", false)]   // ниже
    [InlineData("1.19.0", false)]
    [InlineData("2.0.0", false)]
    [InlineData("1.18", true)]      // две цифры: 1.18.0 <= 1.18.6
    [InlineData("мусор", true)]     // непонятно — подходит
    [InlineData("", true)]
    public void Min_app_version_gates_the_module(string minApp, bool allowed)
    {
        SetPlan("start", "Старт", new List<string>());
        Func("ai_nur", enabled: true, minApp: minApp);

        FuncModules.Snapshot!.Item("ai_nur")!.MeetsMinAppVersion(new Version(1, 18, 6)).Should().Be(allowed);
        TariffGate.CanUseAi.Should().Be(allowed);
    }

    [Fact]
    public void No_min_app_version_field_means_any_version_fits()
    {
        SetPlan("start", "Старт", new List<string>());
        Func("ai_nur", enabled: true);

        FuncModules.Snapshot!.Item("ai_nur")!.MinAppVersion.Should().BeNull();
        TariffGate.CanUseAi.Should().BeTrue();
    }

    [Fact]
    public void Old_kassa_below_min_version_does_not_open_by_module_but_keeps_the_old_rule()
    {
        SetPlan("start", "Старт", new List<string>());
        CompanyModules.SetForTests(CompanyModulesSnapshot.Parse(Json("""{"profile":"grocery","modules":["ai_nur"],"items":[{"id":"ai_nur","enabled":true,"source":"added"}]}""")));
        Func("ai_nur", enabled: true, minApp: "1.19.0");
        TariffGate.CanUseAi.Should().BeFalse("модуль новее кассы — ни func-modules, ни company/modules его не открывают");

        SetPlan("start", "Старт", new List<string> { "ai" });
        TariffGate.CanUseAi.Should().BeTrue("а старое правило работает как раньше");
    }

    // ───────────────────────────── legacy и срок ─────────────────────────────

    [Fact]
    public void Legacy_module_is_on_until_its_date_inclusive()
    {
        // 2026-12-11: на «Старте», «Мини» и «Своё» льгота «по старым условиям» не действует (StartPlanPolicy) — срок проверяем с выключенным флагом, как работало раньше.
        SetPlan("start", "Старт", new List<string>());
        Func("debts_pro", enabled: true, source: "legacy", until: "2027-02-05");
        TariffGate.CanUseDebts.Should().BeFalse("льгота legacy на «Старте» не действует");
        StartPlanPolicy.SetForTests(false);
        try
        {
            TariffGate.CanUseDebts.Should().BeTrue();

            Func("debts_pro", enabled: true, source: "legacy"); // без срока
            TariffGate.CanUseDebts.Should().BeTrue();

            FuncModuleAccess.TodayOverride = () => new DateTime(2027, 2, 5);
            Func("debts_pro", enabled: true, source: "legacy", until: "2027-02-05");
            TariffGate.CanUseDebts.Should().BeTrue("в последний день ещё действует");

            FuncModuleAccess.TodayOverride = () => new DateTime(2027, 2, 6);
            TariffGate.CanUseDebts.Should().BeFalse("срок вышел, а старого правила нет");
        }
        finally { StartPlanPolicy.SetForTests(null); }
    }

    [Fact]
    public void Disabled_legacy_item_does_not_open()
    {
        SetPlan("start", "Старт", new List<string>());
        Func("debts_pro", enabled: false, source: "legacy", until: "2027-02-05");
        TariffGate.CanUseDebts.Should().BeFalse();
    }

    // ───────────────────────────── чистое правило ─────────────────────────────

    // 2026-12-19 (аудит тарифов): срок модуля по users/func-modules/ вышел — закрыто, даже если company/modules отдаёт модуль включённым без trial_until.
    [Fact]
    public void Expired_func_item_closes_the_module_even_if_company_modules_still_lists_it()
    {
        var func = FuncModulesSnapshot.Parse(Json("""{"plan":"standard","items":[{"id":"ai_nur","enabled":true,"source":"trial","until":"2026-12-01"}]}"""));
        var company = CompanyModulesSnapshot.Parse(Json("""{"profile":"grocery","modules":["ai_nur"],"items":[{"id":"ai_nur","enabled":true,"source":"added"}]}"""));
        var app = new Version(1, 18, 6);

        FuncModuleAccess.Decide(func, company, "ai_nur", false, app, new DateTime(2026, 12, 10)).Should().BeFalse("срок func-modules вышел");
        FuncModuleAccess.Decide(func, company, "ai_nur", false, app, new DateTime(2026, 12, 1)).Should().BeTrue("в последний день срока ещё открыт");
        FuncModuleAccess.Decide(null, company, "ai_nur", false, app, new DateTime(2026, 12, 10)).Should().BeTrue("ответа func-modules нет — как раньше, по company/modules");
    }

    [Fact]
    public void Decide_prefers_nothing_from_a_missing_snapshot()
    {
        FuncModuleAccess.Decide(null, null, "ai_nur", false, new Version(1, 18, 6), new DateTime(2026, 12, 10)).Should().BeFalse();
    }
}
