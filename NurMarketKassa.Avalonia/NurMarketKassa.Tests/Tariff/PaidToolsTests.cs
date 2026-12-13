using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-11 (решение владельца): платные инструменты склада, X-отчёт, «Проверка цены» и «Внесение / изъятие» на «Старте» — по модулю сервера (<see cref="PaidTools"/>);
/// «Стандарт» — всё открыто; сервер модуль не прислал — не закрываем; долг-минимум остаётся бесплатным. Кэш модулей и addons — временная папка, сети нет.</summary>
[Collection("ServerAddonsStatic")]
public sealed class PaidToolsTests : IDisposable
{
    private const string CompanyId = "c-paid-tools";
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;

    private readonly CompanyDto? _previousCompany = CompanyInfoService.LastCompany;
    private readonly string? _previousAccount = UserPreferences.Instance.LastDataAccountKey;
    private readonly string? _previousPlan = UserPreferences.Instance.LastKnownPlanName;
    private readonly string? _previousSeen = UserPreferences.Instance.StandardPlanCompanyKey;
    private readonly string? _previousDesigns = UserPreferences.Instance.LabelDesignsJson;
    private readonly DateTime? _previousGrace = UserPreferences.Instance.ScalesGraceUntil;
    private readonly List<string> _previousPacks = UserPreferences.Instance.UnlockedPacks.ToList();
    private readonly TariffCatalog? _previousCatalog = TariffApi.CachedCatalog;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-paidtools-" + Guid.NewGuid().ToString("N")[..8]);

    public PaidToolsTests()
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

    private static readonly PaidTool[] Warehouse =
    {
        PaidTool.WhBarcodes, PaidTool.WhRevision, PaidTool.WhMovements, PaidTool.WhAnalytics,
        PaidTool.WhShopCheck, PaidTool.WhBulkImport, PaidTool.WhDuplicates, PaidTool.WhArchive, PaidTool.WhExpiry,
    };

    /// <summary>Ответ users/func-modules/: модули (id, enabled, source) — остальные не присланы.</summary>
    private static void Modules(params (string Id, bool Enabled, string Source)[] items)
    {
        var json = "{\"plan\":\"start\",\"items\":[" + string.Join(",", items.Select(i =>
            "{\"id\":\"" + i.Id + "\",\"enabled\":" + (i.Enabled ? "true" : "false") + ",\"source\":\"" + i.Source + "\",\"free_on_plan\":false,\"monthly\":\"200.00\"}")) + "]}";
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(Json(json)));
    }

    [Fact]
    public void Start_ServerSentNoModules_NothingIsLocked_NothingToBuy()
    {
        SetPlan("start", "Старт", new List<string>());
        FuncModules.SetForTests(null);
        // 2026-12-11: пункты меню кассы (пакеты) и разделы Настроек (сотрудники, разделы меню, перенос, 1С, «Операции») на «Старте» закрыты и без ответа сервера по модулям
        foreach (var tool in Enum.GetValues<PaidTool>().Where(t => !PaidTools.UsesPack(t)
                     // 2026-12-12 (решение владельца): «Несколько весов» на «Старте» закрыты без модуля «Этикетки и весы» (как «Принтер этикеток»), одни весы бесплатны
                     && t is not (PaidTool.Employees or PaidTool.MenuSections or PaidTool.DataTransfer or PaidTool.Export1C or PaidTool.Operations or PaidTool.LabelPrinter or PaidTool.MultiScales)))
            PaidTools.IsOpen(tool).Should().BeTrue($"{tool}: модуля у сервера нет — купить нечего, закрывать нельзя");
    }

    [Fact]
    public void Start_StockProOffered_NotConnected_AllWarehouseToolsLocked()
    {
        SetPlan("start", "Старт", new List<string>());
        Modules(("stock_pro", false, "off"));
        foreach (var tool in Warehouse)
            PaidTools.IsLocked(tool).Should().BeTrue($"{tool}: на «Старте» без подключения закрыто");
    }

    [Theory]
    [InlineData("purchased")]
    [InlineData("added")]
    [InlineData("trial")]
    public void Start_StockProEnabled_AllWarehouseToolsOpen(string source)
    {
        SetPlan("start", "Старт", new List<string>());
        Modules(("stock_pro", true, source));
        foreach (var tool in Warehouse)
            PaidTools.IsOpen(tool).Should().BeTrue($"{tool}: модуль «Склад Pro» включён ({source})");
    }

    /// <summary>2026-12-11 (решение владельца): льгота «по старым условиям» на «Старте», «Мини» и «Своё» не действует — склад закрыт, как без модуля. Флаг выключен — льгота снова открывает.</summary>
    // 2026-12-11 (вечер): льгота снимается только на «Старте»; на «Мини» и «Своё» она открывает склад.
    [Theory]
    [InlineData("start", "Старт", true)]
    [InlineData("mini", "Мини", false)]
    [InlineData("custom", "Своё", false)]
    public void PaidPlans_LegacyStockPro_IsNotApplied_AndFlagBringsItBack(string code, string name, bool locked)
    {
        SetPlan(code, name, new List<string>());
        Modules(("stock_pro", true, "legacy"));
        foreach (var tool in Warehouse)
            PaidTools.IsLocked(tool).Should().Be(locked, $"{tool}: льгота legacy на {name}");
        StartPlanPolicy.SetForTests(false);
        try
        {
            PaidTools.IsOpen(PaidTool.WhRevision).Should().BeTrue("флаг выключен — прежнее поведение");
        }
        finally { StartPlanPolicy.SetForTests(null); }
    }

    [Fact]
    public void Standard_LegacyOrFreeFromServer_StaysOpen_Unchanged()
    {
        SetPlan("standard", "Стандарт", new List<string>());
        Modules(("stock_pro", true, "legacy"));
        PaidTools.IsOpen(PaidTool.WhRevision).Should().BeTrue("«Стандарт» открыт целиком");
    }

    [Fact]
    public void Start_BranchesOrAnalyticsOrLabelsModule_OpensOnlyTheirOwnTool()
    {
        SetPlan("start", "Старт", new List<string>());
        Modules(("stock_pro", false, "off"), ("branches", true, "added"), ("labels_scales", false, "off"));
        PaidTools.IsOpen(PaidTool.WhMovements).Should().BeTrue("«Филиалы» открывают перемещение");
        PaidTools.IsLocked(PaidTool.WhRevision).Should().BeTrue("ревизия по-прежнему платная");
        PaidTools.IsLocked(PaidTool.WhBarcodes).Should().BeTrue();
        Modules(("stock_pro", false, "off"), ("labels_scales", true, "purchased"), ("analytics_pro", true, "purchased"));
        PaidTools.IsOpen(PaidTool.WhBarcodes).Should().BeTrue("«Этикетки и весы» открывают штрихкоды: платить дважды не нужно");
        PaidTools.IsOpen(PaidTool.WhAnalytics).Should().BeTrue("«Аналитика Pro» открывает аналитику склада");
        PaidTools.IsLocked(PaidTool.WhArchive).Should().BeTrue();
    }

    // ───────────── 2026-12-12 (решение владельца): «Старт» — одни весы бесплатно, несколько — модуль «Этикетки и весы» ─────────────

    [Fact]
    public void Start_OneScaleIsFree_TheSecondNeedsTheLabelsAndScalesModule()
    {
        SetPlan("start", "Старт", new List<string>());
        Modules(("labels_scales", false, "off"));
        TariffGate.ScalesOneFreePlan.Should().BeTrue();
        TariffGate.CanUseScales.Should().BeTrue("одни весы на «Старте» работают без подключения: настройка, отправка PLU, вкладка «Весы»");
        TariffGate.ScalesInKassa.Should().BeTrue("и в кассе (настраивает владелец или администратор)");
        TariffGate.CanAddScale(0).Should().BeTrue("первые весы — всегда");
        TariffGate.CanAddScale(1).Should().BeFalse("второе весы без модуля — закрыто");
        TariffGate.CanAddScale(3).Should().BeFalse();
        PaidTools.IsOpen(PaidTool.MultiScales).Should().BeFalse();
        PaidTools.ModuleOf(PaidTool.MultiScales).Should().Be("labels_scales");
        PaidTools.TileOf(PaidTool.MultiScales).Should().Be("func:labels_scales");
        PaidTools.HasMarketplaceTile(PaidTool.MultiScales).Should().BeTrue("сервер модуль прислал — есть плитка «Подключить»");
        PaidTools.IsOpen(PaidTool.LabelPrinter).Should().BeFalse("этикетки и ценники остаются платными на «Старте»");
    }

    [Fact]
    public void Start_WithTheModuleKeyOrPack_AnyNumberOfScales()
    {
        SetPlan("start", "Старт", new List<string>());
        Modules(("labels_scales", true, "purchased"));
        TariffGate.CanAddScale(1).Should().BeTrue("модуль подключён");
        TariffGate.CanAddScale(10).Should().BeTrue();
        PaidTools.IsOpen(PaidTool.MultiScales).Should().BeTrue();

        Modules(("labels_scales", false, "off"));
        TariffGate.CanAddScale(1).Should().BeFalse();
        UserPreferences.Instance.ScalesUnlocked = true; // серийный ключ «Весы»
        try
        {
            TariffGate.CanAddScale(1).Should().BeTrue("куплено ключом");
        }
        finally
        {
            UserPreferences.Instance.ScalesUnlocked = false;
        }
        SetPlan("start", "Старт", new List<string> { "scales" }); // пакет scales у компании
        TariffGate.CanAddScale(1).Should().BeTrue("пакет scales у компании");
    }

    [Theory]
    [InlineData("mini", "Мини")]
    [InlineData("custom", "Прайм")]
    [InlineData("standard", "Стандарт")]
    public void NotStart_TheRuleIsUnchanged_NoLimitOfOneScale(string code, string name)
    {
        SetPlan(code, name, new List<string>());
        Modules(("labels_scales", false, "off"));
        TariffGate.ScalesOneFreePlan.Should().BeFalse("«Мини» и «Своё» — как было (весы платные целиком), «Стандарт» — входит");
        TariffGate.CanAddScale(5).Should().BeTrue("ограничение «одни весы» — только на «Старте»");
        PaidTools.IsOpen(PaidTool.MultiScales).Should().BeTrue();
        TariffGate.CanUseScales.Should().Be(code == "standard", "«Мини» и «Своё» без дополнения по-прежнему закрыты, «Стандарт» открыт");
    }

    [Fact]
    public void Start_AlreadyConfiguredSeveralScales_KeepWorking_OnlyAddingIsClosed()
    {
        // 2026-12-12: у кого до обновления на «Старте» уже настроено несколько весов — они работают (CanUseScales открыт), закрыто только добавление нового (CanAddScale).
        SetPlan("start", "Старт", new List<string>());
        Modules(("labels_scales", false, "off"));
        TariffGate.CanUseScales.Should().BeTrue();
        TariffGate.CanAddScale(3).Should().BeFalse("добавить четвёртые весы без модуля нельзя");
    }

    [Fact]
    public void Start_NoServerAddonsList_DoesNotCloseConfiguredScales_ButDoesNotAllowAddingNew()
    {
        SetPlan("start", "Старт", new List<string>());
        ServerAddons.ResetMemory(); // список дополнений не получен (нет связи)
        TariffGate.ScalesMultiOpen.Should().BeTrue("уже настроенные весы не закрываем");
        // 2026-12-13 (аудит 13.12, С-4): но ДОБАВИТЬ вторые весы без подтверждённого модуля нельзя — иначе при первом запуске без интернета они доставались бесплатно
        TariffGate.CanAddScale(2).Should().BeFalse();
    }

    [Fact]
    public void PlanMatrix_StartCell_SaysOneScaleIsIncluded_AndSeveralAreInTheModule()
    {
        SetPlan("start", "Старт", new List<string>());
        Modules(("labels_scales", false, "off"));
        var row = PlanMatrix.Rows().Single(r => r.Modules.Contains("labels_scales"));
        row.Tools.Should().Contain(PaidTool.MultiScales);
        var cell = PlanMatrix.StartCell(row);
        cell.Should().StartWith("1 весы").And.Contain("несколько весов").And.Contain("+200 сом/мес", "цена модуля — только из ответа сервера");
        cell.Should().NotContain("Бесплатно").And.NotContain("Входит");
        PlanMatrix.StandardCell(row).Should().Be("✓");
    }

    [Fact]
    public void MultiScales_LockedWindowTexts_NameTheModule()
    {
        PaidTools.Name(PaidTool.MultiScales).Should().Be("Несколько весов");
        PaidTools.Benefit(PaidTool.MultiScales).Should().Contain("«Этикетки и весы»").And.Contain("Старте");
    }

    [Theory]
    [InlineData("standard", "Стандарт")]
    public void Standard_EverythingIsOpen_EvenIfModulesAreOff(string code, string name)
    {
        SetPlan(code, name, new List<string>());
        Modules(("stock_pro", false, "off"), ("analytics_pro", false, "off"), ("kassa_plus", false, "off"));
        foreach (var tool in Enum.GetValues<PaidTool>())
            PaidTools.IsOpen(tool).Should().BeTrue($"{tool}: на «Стандарте» входит в тариф");
    }

    [Fact]
    public void Start_XReport_CashOps_Expense_WriteOff_AreFree_OnlyExtendedShiftAnalyticsStaysPaid()
    {
        // 2026-12-12 (решение владельца, аудит 12.12, п. 1, 3, 4, 7): X-отчёт, «Внесение / изъятие» и «Расход», «Списание» — не платные инструменты вообще (на любом тарифе).
        SetPlan("start", "Старт", new List<string>());
        Modules(("analytics_pro", false, "off"), ("kassa_plus", false, "off"), ("stock_pro", false, "off"));
        Enum.GetNames<PaidTool>().Should().NotContain(n => n == "XReport" || n == "CashOps" || n == "WhWriteOff", "этих инструментов с замком больше нет");
        TariffGate.CanUseShiftAnalytics.Should().BeFalse("расширенная аналитика смены внутри X-отчёта остаётся платной (shiftstats / analytics_pro)");
        Modules(("analytics_pro", true, "added"), ("kassa_plus", false, "off"), ("stock_pro", false, "off"));
        TariffGate.CanUseShiftAnalytics.Should().BeTrue("после покупки модуля расширенная аналитика открывается");
    }

    [Fact]
    public void Start_PriceCheck_FollowsKassaPlus_AndIsOpenWhenServerHasNoModule()
    {
        SetPlan("start", "Старт", new List<string>());
        Modules(("kassa_plus", false, "off"));
        PaidTools.IsLocked(PaidTool.PriceCheck).Should().BeTrue();
        Modules(("kassa_plus", true, "added"));
        PaidTools.IsOpen(PaidTool.PriceCheck).Should().BeTrue();
        Modules(("stock_pro", false, "off"));
        PaidTools.IsOpen(PaidTool.PriceCheck).Should().BeTrue("модуля «Касса Плюс» у сервера нет — не закрываем");
    }

    [Fact]
    public void DebtMinimum_StaysFreeOnStart_AndZReportIsNotATool()
    {
        SetPlan("start", "Старт", new List<string>());
        Modules(("stock_pro", false, "off"), ("debts_pro", false, "off"));
        TariffGate.CanUseDebtBasics.Should().BeTrue("долг-минимум (продажа в долг, «Оплата долга», должники) бесплатен");
        TariffGate.CanUseDebts.Should().BeFalse("расширенный долг платный, как и был");
        Enum.GetNames<PaidTool>().Should().NotContain(n => n.Contains("ZReport") || n.Contains("CloseShift"), "Z-отчёт и закрытие смены не закрываются");
    }

    [Fact]
    public void ModuleAndTile_PerTool_AreConsistent()
    {
        foreach (var tool in Warehouse)
        {
            PaidTools.ModuleOf(tool).Should().Be("stock_pro");
            PaidTools.TileOf(tool).Should().Be("func:stock_pro");
        }
        PaidTools.ModuleOf(PaidTool.PriceCheck).Should().Be("kassa_plus");
    }
}
