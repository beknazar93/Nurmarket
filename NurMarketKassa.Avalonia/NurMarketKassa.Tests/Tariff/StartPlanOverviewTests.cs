using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-13 (аудит 12.12, «Старт» глазами клиента): данные экрана «Ваш тариф «Старт»» (StartPlanOverview) не расходятся с правилами кода на «Старте»:
/// что в списке «входит бесплатно» — действительно бесплатно (нет замка), что в «подключается» — действительно закрыто, цены только с сервера, у каждой строки плитка или поддержка.
/// Кэш модулей и addons — временная папка, сети нет.</summary>
[Collection("ServerAddonsStatic")]
public sealed class StartPlanOverviewTests : IDisposable
{
    private const string CompanyId = "c-start-overview";
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;

    private readonly CompanyDto? _previousCompany = CompanyInfoService.LastCompany;
    private readonly string? _previousAccount = UserPreferences.Instance.LastDataAccountKey;
    private readonly string? _previousPlan = UserPreferences.Instance.LastKnownPlanName;
    private readonly string? _previousSeen = UserPreferences.Instance.StandardPlanCompanyKey;
    private readonly List<string> _previousPacks = UserPreferences.Instance.UnlockedPacks.ToList();
    private readonly TariffCatalog? _previousCatalog = TariffApi.CachedCatalog;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-startoverview-" + Guid.NewGuid().ToString("N")[..8]);

    public StartPlanOverviewTests()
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
        FuncModuleAccess.AppVersionOverride = new Version(1, 18, 7);
        FuncModuleAccess.TodayOverride = () => new DateTime(2026, 12, 13);
        PublicModules.SetForTests(null);
    }

    public void Dispose()
    {
        var prefs = UserPreferences.Instance;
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

    private static void SetPlan(string code, string name)
    {
        UserPreferences.Instance.LastKnownPlanName = name;
        LastCompany.SetValue(null, new CompanyDto { Id = CompanyId, SubscriptionPlanName = name, Features = new List<string>() });
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null,
            new PlanLimits(null, null, null), null, null));
    }

    /// <summary>Ответ users/func-modules/: (id, enabled, source, monthly).</summary>
    private static void Modules(params (string Id, bool Enabled, string Source, string? Monthly)[] items)
    {
        var json = "{\"plan\":\"start\",\"items\":[" + string.Join(",", items.Select(i =>
            "{\"id\":\"" + i.Id + "\",\"name\":{\"ru\":\"Модуль " + i.Id + "\"},\"enabled\":" + (i.Enabled ? "true" : "false") + ",\"source\":\"" + i.Source + "\",\"free_on_plan\":false"
            + (i.Monthly is null ? "" : ",\"monthly\":\"" + i.Monthly + "\"") + "}")) + "]}";
        using var doc = JsonDocument.Parse(json);
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(doc.RootElement.Clone()));
    }

    private static string[] AllFuncIds() => FuncModuleIds.All.ToArray();

    // ───────────── «входит бесплатно» = правила кода ─────────────

    [Fact]
    public void Included_lists_the_matrix_base_the_one_scale_rule_and_the_staff_limit()
    {
        SetPlan("start", "Старт");
        var included = StartPlanOverview.Included();
        foreach (var row in PlanMatrix.Rows().Where(r => r.Kind == PlanMatrix.Kind.Base))
            included.Should().Contain(row.Feature, "база таблицы тарифа — та же, что в Настройки → Аккаунт");
        included.Should().Contain(StartPlanOverview.OneScaleText);
        included.Should().Contain(l => l.StartsWith("Сотрудники") && l.Contains("до 3"));
        var text = string.Join("\n", included).ToLowerInvariant();
        foreach (var word in new[] { "x- и z-отчёт", "внесение и изъятие", "расход", "списание", "приёмка", "в долг" })
            text.Should().Contain(word, $"«{word}» бесплатно на «Старте»");
    }

    [Fact]
    public void Free_items_have_no_lock_on_strict_start_and_the_scale_rule_matches_the_gate()
    {
        SetPlan("start", "Старт");
        Modules(AllFuncIds().Select(id => (id, false, "off", (string?)"100.00")).ToArray());
        StartPlanPolicy.StrictStart.Should().BeTrue();
        // X-отчёт, «Внесение / изъятие», «Расход», «Списание» — не платные инструменты вовсе
        Enum.GetNames<PaidTool>().Should().NotContain(["XReport", "CashOps", "WhWriteOff"], "решение владельца 12.12: бесплатно на всех тарифах");
        // одни весы бесплатно, второе и следующие — модуль
        TariffGate.ScalesOneFreePlan.Should().BeTrue();
        TariffGate.CanAddScale(0).Should().BeTrue("первые весы — без покупки");
        TariffGate.CanAddScale(1).Should().BeFalse("второе весы — модуль «Этикетки и весы»");
        PaidTools.IsOpen(PaidTool.MultiScales).Should().BeFalse();
        // сотрудники до 3
        StartStaffLimit.Max.Should().Be(3);
        // база (продажа в долг, оплата долга) бесплатна
        TariffGate.CanUseDebtBasics.Should().BeTrue();
    }

    [Fact]
    public void Every_paid_tool_of_a_paid_row_is_locked_on_strict_start_until_connected()
    {
        SetPlan("start", "Старт");
        Modules(AllFuncIds().Select(id => (id, false, "off", (string?)"100.00")).ToArray());
        var paidTools = PlanMatrix.Rows().Where(r => r.Kind == PlanMatrix.Kind.Paid).SelectMany(r => r.Tools).Distinct().ToList();
        paidTools.Should().NotBeEmpty();
        foreach (var tool in paidTools)
            PaidTools.IsLocked(tool).Should().BeTrue($"{tool}: строка «подключается в Маркетплейсе» должна быть действительно закрыта на «Старте»");
        // и наоборот: ни один инструмент базы не числится платным
        foreach (var tool in Enum.GetValues<PaidTool>())
            paidTools.Should().Contain(tool, $"{tool}: инструмент с замком стоит в платной строке таблицы");
    }

    // ───────────── «подключается»: цены только с сервера, плитка или поддержка ─────────────

    [Fact]
    public void Offers_take_price_only_from_the_server_and_say_so_when_there_is_none()
    {
        SetPlan("start", "Старт");
        Modules(("stock_pro", false, "off", "300.00"));
        var offers = StartPlanOverview.Offers();
        // 2026-12-13: строки, которые сервер не продаёт и которые открыты (акции, купоны, QR, электронный чек), — не «платно», а «пока бесплатно» (FreeForNow)
        (offers.Count + StartPlanOverview.FreeForNow().Count).Should().Be(PlanMatrix.Rows().Count(r => r.Kind == PlanMatrix.Kind.Paid));
        offers.First(o => o.Feature.StartsWith("Склад")).Price.Should().Be("+300 сом/мес");
        offers.First(o => o.Feature.StartsWith("Табель и зарплата")).Price.Should().Be("Платно — цена уточняется", "сервер цену не прислал — свою не придумываем");
        foreach (var o in offers)
            o.Price.Should().NotContain("Бесплатно").And.NotContain("Входит", o.Feature);
    }

    [Fact]
    public void Offers_point_to_a_marketplace_tile_when_there_is_one_and_to_support_when_there_is_not()
    {
        SetPlan("start", "Старт");
        Modules(("stock_pro", false, "off", "300.00"), ("kassa_plus", false, "off", "100.00"));
        var offers = StartPlanOverview.Offers();
        offers.First(o => o.Feature.StartsWith("Склад")).TileId.Should().Be("func:stock_pro", "сервер модуль прислал — карточка модуля");
        offers.First(o => o.Feature.StartsWith("Касса Плюс")).TileId.Should().Be("func:kassa_plus");
        offers.First(o => o.Feature.StartsWith("Перенос данных")).TileId.Should().Be("module:import_goods", "местная плитка «Перенос данных» есть всегда");
        offers.First(o => o.Feature.StartsWith("Операции")).TileId.Should().BeNull("сервер operations_pro не присылает — плитки нет, кнопка «Написать в поддержку»");
        offers.First(o => o.Feature.StartsWith("Роли, доступы")).TileId.Should().BeNull();
        offers.First(o => o.Feature.StartsWith("Разделы меню")).TileId.Should().BeNull();
        foreach (var o in offers.Where(o => o.TileId is { } t && t.StartsWith("func:")))
            FuncModules.Snapshot!.Item(o.TileId![5..]).Should().NotBeNull($"{o.Feature}: ведём только на существующую карточку");
    }

    [Fact]
    public void Rows_the_server_does_not_sell_are_free_for_now_not_paid()
    {
        SetPlan("start", "Старт");
        Modules(AllFuncIds().Select(id => (id, false, "off", (string?)"100.00")).ToArray());
        var free = StartPlanOverview.FreeForNow();
        foreach (var name in new[] { "Конструктор акций", "Скидочные купоны", "QR на сумму", "электронный чек" })
            free.Should().Contain(f => f.Contains(name), $"«{name}» сервер не продаёт — функция открыта, платной её не называем");
        var offers = StartPlanOverview.Offers();
        offers.Should().NotContain(o => free.Contains(o.Feature), "то, что бесплатно пока, в «подключается» не стоит");
        offers.Should().Contain(o => o.Feature.StartsWith("Склад"), "модуль сервера — по-прежнему платный");
        // сервер стал продавать модуль — строка возвращается в «подключается»
        PublicModules.SetForTests(new[] { new PublicModule("promotions", "Акции", "sales", 150m, 0m, Array.Empty<string>()) });
        StartPlanOverview.FreeForNow().Should().NotContain(f => f.Contains("Конструктор акций"));
        StartPlanOverview.Offers().Should().Contain(o => o.Feature.StartsWith("Конструктор акций"));
    }

    [Fact]
    public void Connected_offer_is_marked_connected()
    {
        SetPlan("start", "Старт");
        Modules(("stock_pro", true, "added", "300.00"), ("analytics_pro", false, "off", "300.00"));
        var offers = StartPlanOverview.Offers();
        offers.First(o => o.Feature.StartsWith("Склад")).Connected.Should().BeTrue();
        offers.First(o => o.Feature.StartsWith("Расширенные итоги")).Connected.Should().BeFalse();
    }

    // ───────────── «Стандарт» ─────────────

    [Fact]
    public void Standard_price_comes_from_the_server_catalog_only()
    {
        StartPlanOverview.StandardPrice.Should().BeNull("каталога нет — цены нет");
        StartPlanOverview.StandardPriceLabel().Should().Contain("Подписка");
        TariffApi.SetCatalogForTests(new TariffCatalog(new[] { new TariffPlan("standard", "Стандарт", 4321m, null) }, Array.Empty<TariffPack>()));
        StartPlanOverview.StandardPrice.Should().Be(4321m);
        StartPlanOverview.StandardPriceLabel().Should().Be("4321 сом/мес");
        TariffApi.SetCatalogForTests(new TariffCatalog(new[] { new TariffPlan("standard", "Стандарт", 0m, null) }, Array.Empty<TariffPack>()));
        StartPlanOverview.StandardPrice.Should().BeNull("0 — сервер цену не прислал");
    }

    [Fact]
    public void Standard_only_rows_are_listed_separately()
    {
        var only = StartPlanOverview.StandardOnly();
        only.Should().NotBeEmpty();
        only.Should().Contain(PlanMatrix.Rows().First(r => r.Cards.Contains("shop_qr")).Feature);
    }
}
