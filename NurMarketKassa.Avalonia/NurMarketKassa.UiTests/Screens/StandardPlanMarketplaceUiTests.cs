using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-03 (решение владельца: «в тарифе Стандарт открыть всё»): плитки Маркетплейса на «Стандарте» — «Входит в ваш тариф», без цены и ключа; окна покупки не открываются;
/// на «Старте» всё как раньше. «Лояльность» и модули сами не включаются — на плитке «Включить».</summary>
[Collection("UiScenarios")]
public sealed class StandardPlanMarketplaceUiTests : IDisposable
{
    private const string CompanyId = "c-standard-ui";
    private const string InPlan = "Входит в ваш тариф";

    private const string Modules = """
        {"profile":"grocery","version":"7","modules":[],
         "items":[{"id":"repair","enabled":false,"source":"off"},{"id":"trade_in","enabled":false,"source":"off"},{"id":"rental","enabled":false,"source":"off"},
                  {"id":"estimate","enabled":false,"source":"off"},{"id":"variants","enabled":false,"source":"off"}],
         "catalog":[{"id":"repair","names":{"ru":"Ремонт"},"group":"electronics","default_in":["electronics"]},
                    {"id":"trade_in","names":{"ru":"Trade-in"},"group":"electronics","default_in":["electronics"]},
                    {"id":"rental","names":{"ru":"Прокат"},"group":"stroymag","default_in":["stroymag"]},
                    {"id":"estimate","names":{"ru":"Смета"},"group":"stroymag","default_in":["stroymag"]},
                    {"id":"variants","names":{"ru":"Размеры и цвета"},"group":"clothing","default_in":["clothing"]}],
         "profiles":[{"id":"grocery","names":{"ru":"Продуктовый"},"base":"grocery","modules":[],"flags":[]}]}
        """;

    private const string Prices = """
        {"currency":"KGS","modules":[{"id":"repair","name":{"ru":"Ремонт"},"group":"electronics","monthly":"300.00","trial_days":7,"default_in":["electronics"]},
                                      {"id":"estimate","name":{"ru":"Смета"},"group":"stroymag","monthly":"300.00","trial_days":7,"default_in":["stroymag"]},
                                      {"id":"variants","name":{"ru":"Размеры и цвета"},"group":"clothing","monthly":"200.00","default_in":["clothing"]}]}
        """;

    private static readonly string[] Opened = ["timesheet", "analytics", "pricetag", "bulktag", "labeleditor", "language"]; // ключи доступа (по старым ключам доступ остаётся)
    /// <summary>2026-12-11 (решение владельца): карточки убраны — их заменяют модули-функции (loyalty → clients_loyalty, timesheet → staff_pay, analytics → analytics_pro, pricetag/bulktag/labeleditor → labels_scales).</summary>
    private static readonly string[] Retired = ["loyalty", "timesheet", "analytics", "pricetag", "bulktag", "labeleditor"];
    private static readonly string[] Keys = [.. Opened, "loyalty", "repair", "trade_in", "scales", "export", "telegram", "shiftstats"];

    private static readonly PropertyInfo LastCompanyProp = typeof(CompanyInfoService).GetProperty(nameof(CompanyInfoService.LastCompany))!;

    private readonly object? _savedCompany = LastCompanyProp.GetValue(null);
    private readonly string? _savedAccount = UserPreferences.Instance.LastDataAccountKey;
    private readonly string? _savedPlanName = UserPreferences.Instance.LastKnownPlanName;
    private readonly string _savedSphere = UserPreferences.Instance.MarketSphere;
    private readonly string? _savedDetail = UserPreferences.Instance.MarketSphereDetail;
    private readonly bool _savedLoyaltyByPlan = UserPreferences.Instance.LoyaltyOnByPlan;
    private readonly Dictionary<string, bool> _savedKeys = Keys.ToDictionary(k => k, UserPreferences.Instance.IsKeyUnlocked);
    private readonly string? _savedSeen = UserPreferences.Instance.StandardPlanCompanyKey;
    private readonly string? _savedDesigns = UserPreferences.Instance.LabelDesignsJson;
    private readonly TariffCatalog? _savedCatalog = TariffApi.CachedCatalog;
    private readonly Func<Window?, string, string?> _savedSerial = PaidFeatureGate.SerialPrompt;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "standard-ui-" + Guid.NewGuid().ToString("N")[..8]);

    public StandardPlanMarketplaceUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        Directory.CreateDirectory(_dir);
        ServerAddons.DirOverride = _dir;
        ServerAddons.ResetMemory();
        CompanyModules.DirOverride = _dir;
        CompanyModules.ResetForTests();
        UserPreferences.Instance.LastDataAccountKey = AppPaths.CompanyKey(CompanyId);
        UserPreferences.Instance.MarketSphere = "grocery";
        UserPreferences.Instance.MarketSphereDetail = "grocery";
        SetKeys(_ => false);
        UserPreferences.Instance.LoyaltyOnByPlan = false;
        // 2026-12-03: свои шаблоны ценников, оставленные соседними тестами, открывают редактор и на «Старте» — проверка плиток зависела от порядка тестов
        UserPreferences.Instance.LabelDesignsJson = null;
        TariffApi.SetCatalogForTests(null);
        File.WriteAllText(Path.Combine(_dir, "server-addons.json"),
            "{\"v\":1,\"account\":\"" + AppPaths.CompanyKey(CompanyId) + "\",\"loadedAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\",\"items\":[]}");
        ServerAddons.ReloadFromDiskForStand();
    }

    public void Dispose()
    {
        ServerAddons.DirOverride = null;
        ServerAddons.ResetMemory();
        CompanyModules.ResetForTests();
        CompanyModules.DirOverride = null;
        PublicModules.SetForTests(null);
        ServerCapabilities.SetPlanForTests(null);
        TariffApi.SetCatalogForTests(_savedCatalog);
        LastCompanyProp.SetValue(null, _savedCompany);
        var p = UserPreferences.Instance;
        p.LastDataAccountKey = _savedAccount;
        p.LastKnownPlanName = _savedPlanName;
        p.MarketSphere = _savedSphere;
        p.MarketSphereDetail = _savedDetail;
        p.LoyaltyOnByPlan = _savedLoyaltyByPlan;
        p.StandardPlanCompanyKey = _savedSeen;
        p.LabelDesignsJson = _savedDesigns;
        SetKeys(k => _savedKeys[k]);
        PaidFeatureGate.SerialPrompt = _savedSerial;
        ModalShell.WorkingAreaForTests = null;
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static void SetKeys(Func<string, bool> value)
    {
        var p = UserPreferences.Instance;
        p.StaffTimesheetUnlocked = value("timesheet");
        p.WarehouseAnalyticsUnlocked = value("analytics");
        p.PriceTagEditorUnlocked = value("pricetag");
        p.BulkPriceTagUnlocked = value("bulktag");
        p.LabelEditorUnlocked = value("labeleditor");
        p.LanguagePackUnlocked = value("language");
        p.LoyaltyEnabled = value("loyalty");
        p.RepairUnlocked = value("repair");
        p.TradeInUnlocked = value("trade_in");
        p.ScalesUnlocked = value("scales");
        p.AnalyticsExportUnlocked = value("export");
        p.TelegramBotUnlocked = value("telegram");
        p.ShiftAnalyticsUnlocked = value("shiftstats");
    }

    private static void SetPlan(string code, string name)
    {
        LastCompanyProp.SetValue(null, new CompanyDto { Id = CompanyId, SubscriptionPlanName = name });
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null, new PlanLimits(null, null, null), null, null));
    }

    private static void ServerModules()
    {
        using var doc = JsonDocument.Parse(Modules);
        CompanyModules.SetForTests(CompanyModulesSnapshot.Parse(doc.RootElement), seenProfile: "grocery");
        using var prices = JsonDocument.Parse(Prices);
        PublicModules.SetForTests(PublicModules.Parse(prices.RootElement, out _));
    }

    [AvaloniaFact]
    public async Task Standard_tiles_say_included_in_your_plan_without_price_or_key()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetPlan("standard", "Стандарт");
        ServerModules();
        var commands = new List<string>();
        var items = new LocalMarketplaceCatalogSource(commands.Add).GetItems();

        items.Select(i => i.Id).Should().NotIntersectWith(Retired, "старые карточки убраны: их заменяют модули-функции");
        foreach (var id in new[] { "export", "telegram", "shiftstats" })
        {
            var card = items.Single(i => i.Id == id);
            card.StatusText.Should().Be(InPlan, id);
            card.Status.Should().Be(MarketplaceStatus.Installed, id);
            card.Price.Should().BeNull(id);
            card.ConnectedByServer.Should().BeFalse(id);
            card.Secondary.Should().BeEmpty($"{id}: ни «Подключить», ни «Купить на сайте»");
            (card.Primary?.Label ?? "").Should().NotBe("Активировать", id);
        }
        var language = items.Single(i => i.Id == "language");
        language.Price.Should().BeNull("языки бесплатны на всех тарифах");
        language.Status.Should().Be(MarketplaceStatus.Installed);

        foreach (var id in new[] { "repair", "trade_in", "estimate", "rental", "module:variants" })
        {
            var card = items.Single(i => i.Id == id);
            card.StatusText.Should().Be(InPlan, id);
            card.Status.Should().Be(MarketplaceStatus.Available, id);
            card.Price.Should().BeNull($"{id}: цены на «Стандарте» нет");
            card.Primary!.Label.Should().Be("Включить", id);
            card.Secondary.Should().BeEmpty($"{id}: проба не нужна");
            commands.Clear();
            card.Primary.Run();
            commands.Should().Equal("module-on:" + (id.StartsWith("module:", StringComparison.Ordinal) ? id["module:".Length..] : id));
        }
    }

    [AvaloniaFact]
    public async Task Standard_repair_without_server_needs_no_key()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetPlan("standard", "Стандарт");
        UserPreferences.Instance.LoyaltyOnByPlan = true;
        var commands = new List<string>();
        var items = new LocalMarketplaceCatalogSource(commands.Add).GetItems(); // реестра модулей нет

        items.Should().NotContain(i => i.Id == "loyalty", "карточка убрана: баллы — в модуле «Клиенты и лояльность»");
        var repair = items.Single(i => i.Id == "repair");
        repair.Price.Should().BeNull();
        repair.StatusText.Should().Be(InPlan);
        repair.Primary!.Label.Should().Be("Включить");
    }

    [AvaloniaFact]
    public async Task Start_tiles_stay_paid()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetPlan("start", "Старт");
        ServerModules();
        UserPreferences.Instance.LoyaltyOnByPlan = true; // признак «Стандарта» на «Старте» не действует
        var items = new LocalMarketplaceCatalogSource(_ => { }).GetItems();

        items.Select(i => i.Id).Should().NotIntersectWith(Retired);
        items.Single(i => i.Id == "language").Price.Should().BeNull("языки бесплатны и на «Старте»");
        items.Single(i => i.Id == "estimate").Price!.Label.Should().Be("300 сом/мес");
        items.Single(i => i.Id == "module:variants").Price!.Label.Should().Be("200 сом/мес");
    }

    private static readonly string[] StartPaidIds =
        ["export", "telegram", "shiftstats", "pack:ai", "pack:clients", "pack:salesanalytics", "pack:restock", "pack:salary", "pack:debts", "pack:service"];

    /// <summary>2026-12-10 (решение владельца 21.11, подтверждено 10.12: «только серверные цены»): сервер цену не прислал — на «Старте» у платных карточек нет суммы
    /// (раньше вшитые 1500 сом и 1500 + 400 сом/мес): «Платно» и «Цена — у менеджера»; доступ (статус «Платно», кнопка «Активировать») прежний.</summary>
    [AvaloniaFact]
    public async Task Start_tiles_show_no_hardcoded_price_when_server_sent_none()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetPlan("start", "Старт");
        ServerModules();
        TariffApi.SetCatalogForTests(null);
        var items = new LocalMarketplaceCatalogSource(_ => { }).GetItems();

        foreach (var id in StartPaidIds)
        {
            var card = items.Single(i => i.Id == id);
            card.Status.Should().Be(MarketplaceStatus.Paid, id);
            card.Price.Should().NotBeNull(id);
            card.Price!.Amount.Should().BeNull($"{id}: сумму не выдумываем");
            card.Price.Label.Should().Be("Платно", id);
            card.PriceTerms.Should().NotContain("1500", id).And.NotContain("400", id);
        }
        foreach (var id in new[] { "export", "telegram", "shiftstats", "pack:ai", "pack:clients" })
            items.Single(i => i.Id == id).PriceTerms.Should().Contain("Цена — у менеджера", id);
    }

    /// <summary>Сервер прислал цены пакетов (public/tariffs → packs[]) — берём их, а не вшитые; валюта — «сом» (KGS).</summary>
    [AvaloniaFact]
    public async Task Start_tiles_take_the_price_from_the_server_catalog()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetPlan("start", "Старт");
        ServerModules();
        TariffApi.SetCatalogForTests(new TariffCatalog([],
        [
            new TariffPack("analytics_export", "Выгрузка", null, 2100m, 350m, ["standard"]),
            new TariffPack("telegram_bot", "Бот", null, 0m, 500m, ["standard"]),
            new TariffPack("shift_analytics", "Итоги смены", null, 900m, 0m, ["standard"]),
            new TariffPack("ai", "ИИ", null, 700m, 90m, ["standard"]),
            new TariffPack("loyalty", "Лояльность", null, 1800m, 0m, ["standard"]),
        ]));
        var items = new LocalMarketplaceCatalogSource(_ => { }).GetItems();

        items.Single(i => i.Id == "export").Price!.Label.Should().Be("2100 сом + 350 сом/мес");
        items.Single(i => i.Id == "export").PriceTerms.Should().StartWith("Подключение 2100 сом + 350 сом/мес.");
        items.Single(i => i.Id == "telegram").Price!.Label.Should().Be("500 сом/мес");
        items.Single(i => i.Id == "shiftstats").Price!.Label.Should().Be("900 сом");
        items.Single(i => i.Id == "pack:ai").Price!.Label.Should().Be("700 сом + 90 сом/мес");
        items.Select(i => i.Id).Should().NotIntersectWith(Retired);
        foreach (var id in new[] { "export", "telegram", "shiftstats", "pack:ai" })
            items.Single(i => i.Id == id).Status.Should().Be(MarketplaceStatus.Paid, $"{id}: цена доступ не открывает");
    }

    [AvaloniaFact]
    public async Task Price_currency_comes_from_the_server_and_defaults_to_som()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        new MarketplacePrice(100m, MarketplacePricePeriod.PerMonth).Label.Should().Be("100 сом/мес");
        new MarketplacePrice(100m, MarketplacePricePeriod.PerMonth, null, "KGS").Label.Should().Be("100 сом/мес");
        new MarketplacePrice(100m, MarketplacePricePeriod.PerMonth, null, "USD").Label.Should().Be("100 USD/мес");
    }

    [AvaloniaFact]
    public async Task Paid_feature_gate_does_not_ask_for_a_key_on_standard_and_asks_on_start()
    {
        await TestHost.WarmAsync();
        var asked = 0;
        PaidFeatureGate.SerialPrompt = (_, _) => { asked++; return null; };

        SetPlan("standard", "Стандарт");
        foreach (var feature in Enum.GetValues<PaidFeature>())
            PaidFeatureGate.EnsureUnlocked(feature, null).Should().BeTrue(feature.ToString());
        asked.Should().Be(0);

        SetPlan("start", "Старт");
        PaidFeatureGate.EnsureUnlocked(PaidFeature.BulkPriceTag, null).Should().BeFalse();
        asked.Should().Be(1);
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task Standard_store_and_pages_do_not_overlap_or_clip_at_1024(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        SetPlan("standard", "Стандарт");
        ServerModules();
        ModalShell.WorkingAreaForTests = new Size(1024, 600);
        var window = new MarketplaceWindow();
        try
        {
            using (UiShot.Render(window, new UiSize(1024, 600))) { }
            Check(window, "standard-store", lang);
            var store = window.GetVisualDescendants().OfType<MarketplaceStoreView>().First();
            foreach (var id in new[] { "language", "estimate" }) // 2026-12-11: «loyalty» и «analytics» убраны
            {
                store.OpenItem(id);
                UiShot.Settle();
                Check(window, "standard-" + id, lang);
            }
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    private static void Check(Window window, string name, AppLanguage lang)
    {
        using (UiShot.Render(window)) { }
        var full = name + "-" + lang;
        FormFieldsOverlapUiTests.FindViolations(window, full).Select(v => v.Key + " — " + v.Detail).ToList().Should().BeEmpty($"поля и подписи не налезают ({full})");
        TextClipChecker.Find(window, full, lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", _ => "ru" })
            .Select(v => v.Key + " — " + v.Detail).ToList().Should().BeEmpty($"текст не обрезан ({full})");
    }
}
