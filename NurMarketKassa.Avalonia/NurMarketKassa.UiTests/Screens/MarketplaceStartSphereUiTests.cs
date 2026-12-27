using System.Reflection;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-11 (схема «Старт», хвост 4): в Маркетплейсе на «Старте» вместо «Входит в вашу сферу» — цена «+N сом/мес» (или «Платно — цена уточняется»): на «Старте» всё небазовое платное.
/// «Стандарт» не меняется. Данные модулей — временные, сети нет, эталоны не трогаются.</summary>
[Collection("UiScenarios")]
public sealed class MarketplaceStartSphereUiTests : IDisposable
{
    private const string Json = """
        {"profile":"electronics","profile_base":"grocery","version":"5",
         "modules":["serials","warranty","repair","trade_in","rental"],
         "items":[{"id":"serials","enabled":true,"source":"default"},{"id":"warranty","enabled":true,"source":"default"},
                  {"id":"repair","enabled":true,"source":"default"},{"id":"trade_in","enabled":true,"source":"default"},
                  {"id":"rental","enabled":true,"source":"added"},{"id":"estimate","enabled":false,"source":"off"},{"id":"variants","enabled":false,"source":"off"},{"id":"haggle","enabled":false,"source":"off"}],
         "flags":["electronics_2026_11"],
         "catalog":[{"id":"serials","name":"Серийные номера","names":{"ru":"Серийные номера","en":"Serial numbers"},"group":"electronics","default_in":["electronics"]},
                    {"id":"warranty","name":"Гарантия","names":{"ru":"Гарантия","en":"Warranty"},"group":"electronics","default_in":["electronics","autoparts"]},
                    {"id":"repair","name":"Ремонт","names":{"ru":"Ремонт","en":"Repair"},"group":"electronics","default_in":["electronics"]},
                    {"id":"trade_in","name":"Trade-in","names":{"ru":"Trade-in","en":"Trade-in"},"group":"electronics","default_in":["electronics"]},
                    {"id":"rental","name":"Прокат","names":{"ru":"Прокат","en":"Rental"},"group":"stroymag","default_in":["stroymag"]},
                    {"id":"estimate","name":"Смета","names":{"ru":"Смета","en":"Estimate"},"group":"stroymag","default_in":["stroymag"]},
                    {"id":"variants","name":"Размеры и цвета","names":{"ru":"Размеры и цвета","en":"Sizes and colours"},"group":"clothing","default_in":["clothing"]},
                    {"id":"haggle","name":"Торг","names":{"ru":"Торг","en":"Haggling"},"group":"bazaar","default_in":["bazaar_retail","bazaar_wholesale"]}],
         "profiles":[{"id":"electronics","name":"Электроника","names":{"ru":"Электроника"},"base":"grocery","modules":["serials","warranty","repair","trade_in"],"flags":[]},
                     {"id":"stroymag","name":"Строймаг","names":{"ru":"Строймаг"},"base":"grocery","modules":["estimate","rental"],"flags":[]}]}
        """;

    private const string Prices = """
        {"currency":"KGS","modules":[{"id":"serials","name":{"ru":"Серийные номера"},"group":"electronics","monthly":"200.00","once":"0.00","default_in":["electronics"]},
                                      {"id":"estimate","name":{"ru":"Смета"},"group":"stroymag","monthly":"300.00","once":"0.00","default_in":["stroymag"]},
                                      {"id":"rental","name":{"ru":"Прокат"},"group":"stroymag","monthly":"300.00","once":"0.00","default_in":["stroymag"]},
                                      {"id":"repair","name":{"ru":"Ремонт"},"group":"electronics","monthly":"300.00","once":"0.00","default_in":["electronics"]},
                                      {"id":"variants","name":{"ru":"Размеры и цвета"},"group":"clothing","monthly":"200.00","once":"0.00","default_in":["clothing"]},
                                      {"id":"haggle","name":{"ru":"Торг"},"group":"bazaar","monthly":"100.00","once":"0.00","default_in":["bazaar_retail"]}]}
        """;

    private static readonly PropertyInfo LastCompanyProp = typeof(CompanyInfoService).GetProperty(nameof(CompanyInfoService.LastCompany))!;

    private readonly object? _company = LastCompanyProp.GetValue(null);
    private readonly string? _account = UserPreferences.Instance.LastDataAccountKey;
    private readonly string _sphere = UserPreferences.Instance.MarketSphere;
    private readonly string? _detail = UserPreferences.Instance.MarketSphereDetail;
    private readonly IDisposable _plan = SavedPlan.Keep(); // 2026-12-27 (Б1): имя, код и ключ компании тарифа и ключ данных ПК
    private readonly bool _estimate = UserPreferences.Instance.EstimateEnabled;
    private readonly bool _rental = UserPreferences.Instance.RentalEnabled;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "start-sphere-ui-" + Guid.NewGuid().ToString("N")[..8]);

    public MarketplaceStartSphereUiTests()
    {
        TestHost.Ensure();
        Directory.CreateDirectory(_dir);
        CompanyModules.DirOverride = _dir;
        UserPreferences.Instance.LastDataAccountKey = "c:ui-start-sphere";
        UserPreferences.Instance.MarketSphere = "grocery";
        UserPreferences.Instance.MarketSphereDetail = "electronics";
        UserPreferences.Instance.EstimateEnabled = false;
        UserPreferences.Instance.RentalEnabled = false;
        LastCompanyProp.SetValue(null, null);
        CompanyModules.ResetForTests();
        using var doc = JsonDocument.Parse(Json);
        CompanyModules.SetForTests(CompanyModulesSnapshot.Parse(doc.RootElement), seenProfile: "electronics");
        using var prices = JsonDocument.Parse(Prices);
        PublicModules.SetForTests(PublicModules.Parse(prices.RootElement, out _));
    }

    public void Dispose()
    {
        CompanyModules.ResetForTests();
        CompanyModules.DirOverride = null;
        PublicModules.SetForTests(null);
        LastCompanyProp.SetValue(null, _company);
        var p = UserPreferences.Instance;
        _plan.Dispose();
        p.LastDataAccountKey = _account;
        p.MarketSphere = _sphere;
        p.MarketSphereDetail = _detail;
        p.EstimateEnabled = _estimate;
        p.RentalEnabled = _rental;
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    [AvaloniaFact]
    public async Task Start_ShowsPriceInsteadOfIncludedInYourSphere()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SavedPlan.Set("Старт"); // 2026-12-27 (Б1): сохранённый тариф — имя, код и ключ этой компании
        var items = new LocalMarketplaceCatalogSource(_ => { }).GetItems();
        var repair = items.Single(i => i.Id == "repair");
        repair.StatusText.Should().Be("+300 сом/мес", "на «Старте» всё платное: цена вместо «Входит в вашу сферу»");
        var serials = items.Single(i => i.Id == "module:serials");
        serials.StatusText.Should().Be("+200 сом/мес");
        items.Where(i => i.Kind is MarketplaceKind.Feature or MarketplaceKind.Service).Select(i => i.StatusText)
            .Should().NotContain("Входит в вашу сферу");
    }

    [AvaloniaFact]
    public async Task Standard_StillShowsIncludedInYourSphere()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SavedPlan.Set("Стандарт");
        var items = new LocalMarketplaceCatalogSource(_ => { }).GetItems();
        items.Single(i => i.Id == "repair").StatusText.Should().Be("Входит в вашу сферу");
        items.Single(i => i.Id == "module:serials").StatusText.Should().Be("Входит в вашу сферу");
    }
}
