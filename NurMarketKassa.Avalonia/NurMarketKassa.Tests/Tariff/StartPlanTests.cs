using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-11 (решения владельца 11.12, схема «Старт» = самый минимум): правила плиток бывших «Доп. функций» (PaidTools.Card*), льгота «по старым условиям» и «бесплатно с сервера» на «Старте»,
/// таблица «Старт / Стандарт» (PlanMatrix) и список «Подключённые доп. услуги». «Стандарт» не меняется. Цен в тестах нет — только то, что «прислал сервер».</summary>
[Collection("ServerAddonsStatic")]
public sealed class StartPlanTests : IDisposable
{
    private const string CompanyId = "c-start-plan";
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;

    private readonly CompanyDto? _previousCompany = CompanyInfoService.LastCompany;
    private readonly string? _previousAccount = UserPreferences.Instance.LastDataAccountKey;
    private readonly string? _previousPlan = UserPreferences.Instance.LastKnownPlanName;
    private readonly string? _previousSeen = UserPreferences.Instance.StandardPlanCompanyKey;
    private readonly List<string> _previousPacks = UserPreferences.Instance.UnlockedPacks.ToList();
    private readonly TariffCatalog? _previousCatalog = TariffApi.CachedCatalog;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-startplan-" + Guid.NewGuid().ToString("N")[..8]);

    public StartPlanTests()
    {
        var prefs = UserPreferences.Instance;
        Directory.CreateDirectory(_dir);
        ServerAddons.DirOverride = _dir;
        FuncModules.DirOverride = _dir;
        prefs.LastDataAccountKey = AppPaths.CompanyKey(CompanyId);
        prefs.UnlockedPacks.Clear();
        prefs.StandardPlanCompanyKey = null;
        TariffApi.SetCatalogForTests(null);
        ServerAddons.ResetMemory();
        File.WriteAllText(Path.Combine(_dir, "server-addons.json"),
            "{\"v\":1,\"account\":\"" + AppPaths.CompanyKey(CompanyId) + "\",\"loadedAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\",\"items\":[]}");
        ServerAddons.ReloadFromDiskForStand();
        FuncModuleAccess.AppVersionOverride = new Version(1, 18, 6);
        FuncModuleAccess.TodayOverride = () => new DateTime(2026, 12, 10);
        PublicModules.SetForTests(null);
    }

    public void Dispose()
    {
        var prefs = UserPreferences.Instance;
        StartPlanPolicy.SetForTests(null);
        FuncModuleAccess.AppVersionOverride = null;
        FuncModuleAccess.TodayOverride = null;
        FuncModules.Reset();
        FuncModules.DirOverride = null;
        PublicModules.SetForTests(null);
        CompanyModules.SetForTests(null);
        ServerAddons.DirOverride = null;
        ServerAddons.ResetMemory();
        ServerCapabilities.SetPlanForTests(null);
        TariffApi.SetCatalogForTests(_previousCatalog);
        LastCompany.SetValue(null, _previousCompany);
        prefs.LastDataAccountKey = _previousAccount;
        prefs.LastKnownPlanName = _previousPlan;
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

    private static void SetPlan(string code, string name)
    {
        UserPreferences.Instance.LastKnownPlanName = name;
        LastCompany.SetValue(null, new CompanyDto { Id = CompanyId, SubscriptionPlanName = name, Features = new List<string>() });
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null,
            new PlanLimits(null, null, null), null, null));
    }

    /// <summary>Ответ users/func-modules/: (id, enabled, source, monthly, free_on_plan, until).</summary>
    private static void Modules(params (string Id, bool Enabled, string Source, string? Monthly, bool Free, string? Until)[] items)
    {
        var json = "{\"plan\":\"start\",\"legacy_days\":60,\"items\":[" + string.Join(",", items.Select(i =>
            "{\"id\":\"" + i.Id + "\",\"name\":{\"ru\":\"Модуль " + i.Id + "\"},\"enabled\":" + (i.Enabled ? "true" : "false") + ",\"source\":\"" + i.Source + "\",\"free_on_plan\":" + (i.Free ? "true" : "false")
            + (i.Monthly is null ? "" : ",\"monthly\":\"" + i.Monthly + "\"") + (i.Until is null ? "" : ",\"until\":\"" + i.Until + "\"") + "}")) + "]}";
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(Json(json)));
    }

    // ───────────────────────────── плитки: правила PaidTools.Card* ─────────────────────────────

    [Fact]
    public void Every_card_rule_points_to_a_module_or_none_and_standard_only_has_no_module()
    {
        PaidTools.CardCodes.Should().NotBeEmpty();
        foreach (var code in PaidTools.CardCodes)
        {
            var rule = PaidTools.RuleOf(code);
            rule.Should().NotBeNull(code);
            if (rule == PaidTools.CardRule.Module)
                PaidTools.CardModule(code).Should().NotBeNullOrWhiteSpace($"{code}: платной плитке нужен модуль сервера");
            else
                PaidTools.CardModule(code).Should().BeNull($"{code}: база и «только Стандарт» модуля не имеют");
        }
        foreach (var code in new[] { "day_summary", "import_goods", "import_clients", "import_invoice", "price_calc", "cart_removals", "site_orders", "site_settings" })
            PaidTools.RuleOf(code).Should().Be(PaidTools.CardRule.Module, $"{code}: бывшая «Доп. функция» — платный модуль на «Старте»");
        foreach (var code in new[] { "payment_qr", "receipt_link", "promotions", "coupons" })
            PaidTools.RuleOf(code).Should().Be(PaidTools.CardRule.Module, $"{code}: платно с ценой на «Старте»");
        PaidTools.RuleOf("shop_qr").Should().Be(PaidTools.CardRule.StandardOnly);
        PaidTools.RuleOf("client_mailing").Should().Be(PaidTools.CardRule.StandardOnly);
    }

    [Fact]
    public void Start_card_without_server_module_is_not_locked_standard_only_is_closed_base_is_open()
    {
        SetPlan("start", "Старт");
        FuncModules.SetForTests(null);
        PaidTools.CardOpen("day_summary").Should().BeTrue("сервер модуль не прислал — купить нечего, не закрываем");
        PaidTools.CardOpen("shop_qr").Should().BeFalse("«только Стандарт» на «Старте» закрыто");
        PaidTools.CardOpen("esf").Should().BeTrue("база");
    }

    [Fact]
    public void Start_card_locked_until_its_module_is_connected_and_price_is_only_from_server()
    {
        SetPlan("start", "Старт");
        Modules(("analytics_pro", false, "off", "300.00", false, null), ("online_store", false, "off", null, false, null));
        PaidTools.CardBuyable("day_summary").Should().BeTrue();
        PaidTools.CardOpen("day_summary").Should().BeFalse();
        PaidTools.CardPrice("day_summary").Should().Be(300m);
        PaidTools.CardPrice("site_orders").Should().BeNull("сервер цену не прислал — свою не придумываем");
        Modules(("analytics_pro", true, "added", "300.00", false, null));
        PaidTools.CardOpen("day_summary").Should().BeTrue();
        PaidTools.CardOpen("cart_removals").Should().BeTrue("тот же модуль «Аналитика Pro»");
    }

    [Fact]
    public void Standard_everything_is_open_unchanged()
    {
        SetPlan("standard", "Стандарт");
        Modules(("analytics_pro", false, "off", "300.00", false, null));
        foreach (var code in PaidTools.CardCodes)
            PaidTools.CardOpen(code).Should().BeTrue($"{code}: на «Стандарте» ничего не меняется");
    }

    // ───────────────────────────── льгота legacy и «бесплатно с сервера» ─────────────────────────────

    // 2026-12-11 (вечер, решение владельца): льгота снимается только на «Старте»; на «Мини» и «Своё» — см. Legacy_benefit_is_kept_on_mini_and_custom.
    [Theory]
    [InlineData("start", "Старт")]
    public void Legacy_benefit_is_ignored_on_paid_plans_and_module_costs_money(string code, string name)
    {
        SetPlan(code, name);
        Modules(("debts_pro", true, "legacy", "200.00", false, "2027-02-05"));
        FuncModuleAccess.IsOn("debts_pro").Should().BeFalse("льгота «по старым условиям» не действует");
        StartPlanPolicy.LegacyModules().Select(m => m.Id).Should().Equal("debts_pro");
        PlanMatrix.ConnectedServices().Should().BeEmpty("льготный модуль не показываем подключённым");
        StartPlanPolicy.SetForTests(false);
        FuncModuleAccess.IsOn("debts_pro").Should().BeTrue("флаг выключен — льгота действует, как раньше");
    }

    [Theory]
    [InlineData("mini", "Мини")]
    [InlineData("custom", "Своё")]
    public void Legacy_benefit_is_kept_on_mini_and_custom(string code, string name)
    {
        SetPlan(code, name);
        Modules(("debts_pro", true, "legacy", "200.00", false, "2027-02-05"));
        FuncModuleAccess.IsOn("debts_pro").Should().BeTrue($"на «{name}» обещанные 60 дней льготы сохраняются");
    }

    [Fact]
    public void Standard_keeps_legacy_benefit()
    {
        SetPlan("standard", "Стандарт");
        Modules(("debts_pro", true, "legacy", "200.00", false, "2027-02-05"));
        FuncModuleAccess.IsOn("debts_pro").Should().BeTrue();
    }

    [Fact]
    public void Server_free_on_plan_is_not_trusted_on_start_only_and_is_listed_for_umar()
    {
        SetPlan("start", "Старт");
        Modules(("branches", true, "default", null, true, null), ("staff_pay", false, "off", "150.00", true, null));
        FuncModuleAccess.IsOn("branches").Should().BeFalse("на «Старте» «бесплатно» с сервера не принимается");
        StartPlanPolicy.ServerFreeModules().Should().BeEquivalentTo("branches", "staff_pay");
        SetPlan("mini", "Мини");
        FuncModuleAccess.IsOn("branches").Should().BeTrue("на «Мини» и «Своё» состав задаёт конструктор тарифа — доступ не трогаем");
        SetPlan("standard", "Стандарт");
        FuncModuleAccess.IsOn("branches").Should().BeTrue();
    }

    // ───────────────────────────── таблица «Старт / Стандарт» ─────────────────────────────

    [Fact]
    public void Matrix_covers_every_lock_and_every_priced_card_so_it_cannot_drift_from_the_code()
    {
        var rows = PlanMatrix.Rows();
        var tools = rows.SelectMany(r => r.Tools).ToHashSet();
        foreach (var tool in Enum.GetValues<PaidTool>())
            tools.Should().Contain(tool, $"{tool}: инструмент с замком должен стоять в таблице тарифа");
        var cards = rows.SelectMany(r => r.Cards).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 2026-12-19: старая модель мяса («Выход мяса», carcass_yield) скрыта у всех по решению владельца и убрана из таблицы тарифа
        foreach (var code in PaidTools.CardCodes.Where(c => PaidTools.RuleOf(c) != PaidTools.CardRule.Base && c != ModuleIds.CarcassYield))
            cards.Should().Contain(code, $"{code}: плитка с правилом должна стоять в таблице тарифа");
        foreach (var row in rows.Where(r => r.Kind == PlanMatrix.Kind.Paid))
            row.Modules.Should().NotBeEmpty(row.Feature);
        rows.Where(r => r.Kind == PlanMatrix.Kind.Base).Should().HaveCount(5, "база: продажи, товары и приёмка, долг-минимум, клиенты-база, финансы и Z");
    }

    [Fact]
    public void Matrix_cells_show_server_price_or_ask_and_never_free_words_for_paid_rows()
    {
        SetPlan("start", "Старт");
        Modules(("stock_pro", false, "off", "300.00", false, null));
        var warehouse = PlanMatrix.Rows().First(r => r.Modules.Contains("stock_pro"));
        PlanMatrix.StartCell(warehouse).Should().Be("+300 сом/мес");
        var staffPay = PlanMatrix.Rows().First(r => r.Modules.Contains("staff_pay"));
        PlanMatrix.StartCell(staffPay).Should().Be("Платно — цена уточняется", "сервер цену не прислал");
        foreach (var row in PlanMatrix.Rows().Where(r => r.Kind == PlanMatrix.Kind.Paid))
            PlanMatrix.StartCell(row).Should().NotContain("Бесплатно").And.NotContain("Входит").And.NotContain("Доступно", row.Feature);
        PlanMatrix.StartCell(PlanMatrix.Rows().First(r => r.Kind == PlanMatrix.Kind.Base)).Should().Be("✓");
        var staff = PlanMatrix.Rows().Single(r => r.Kind == PlanMatrix.Kind.Text);
        PlanMatrix.StartCell(staff).Should().Be("до 3 (1 владелец, 1 администратор, 1 кассир), доступы — платно");
        PlanMatrix.StandardCell(staff).Should().Be("больше");
        PlanMatrix.StartCell(PlanMatrix.Rows().First(r => r.Cards.Contains("shop_qr"))).Should().Be("только «Стандарт»");
    }

    // ───────────────────────────── «Подключённые доп. услуги» ─────────────────────────────

    [Fact]
    public void Connected_services_show_only_real_enabled_modules_with_price_and_until_or_nothing()
    {
        SetPlan("start", "Старт");
        FuncModules.SetForTests(null);
        PlanMatrix.ConnectedServices().Should().BeEmpty();
        PlanMatrix.NothingConnected.Should().Be("Ничего не подключено");
        Modules(("branches", false, "off", "100.00", false, null), ("staff_pay", true, "purchased", "150.00", false, "2027-01-15"));
        var list = PlanMatrix.ConnectedServices();
        list.Should().HaveCount(1);
        list[0].Name.Should().Contain("staff_pay");
        list[0].Detail.Should().Contain("150 сом/мес").And.Contain("до 15.01.2027");
    }

    [Fact]
    public void Standard_marks_modules_included_in_the_plan()
    {
        SetPlan("standard", "Стандарт");
        Modules(("branches", true, "default", null, true, null));
        var list = PlanMatrix.ConnectedServices();
        list.Should().HaveCount(1);
        list[0].Detail.Should().Be("входит в тариф");
    }
}
