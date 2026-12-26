using System.Reflection;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-04 (решение владельца: «Своё» и «Мини» открывают только купленное): раньше всё, что называлось не «Старт», получало платные пакеты без покупки.
/// Теперь на «Мини» и «Своё» открыто только купленное по данным сервера (company.features, дополнения kassa-…, ключи), базовое — как на «Старте» (долг бесплатно);
/// пока списки не получены — не закрываем. «Старт», «Стандарт» и неизвестный тариф — как раньше. Список addons — файл кэша во временной папке, сети нет.</summary>
[Collection("ServerAddonsStatic")]
public sealed class PaidOnlyIfBoughtTariffTests : IDisposable
{
    private const string CompanyId = "c-paid-only";

    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;

    private static readonly string[] Keys =
    {
        nameof(UserPreferences.TelegramBotUnlocked), nameof(UserPreferences.ShiftAnalyticsUnlocked), nameof(UserPreferences.AnalyticsExportUnlocked),
        nameof(UserPreferences.LabelEditorUnlocked), nameof(UserPreferences.ScalesUnlocked),
    };

    private readonly CompanyDto? _previousCompany = CompanyInfoService.LastCompany;
    private readonly string? _previousAccount = UserPreferences.Instance.LastDataAccountKey;
    private readonly string? _previousPlan = UserPreferences.Instance.LastKnownPlanName;
    private readonly string? _previousPlanCode = UserPreferences.Instance.LastKnownPlanCode; // 2026-12-26 (Б1): тариф прошлого входа — по компании
    private readonly string? _previousPlanKey = UserPreferences.Instance.LastKnownPlanCompanyKey;
    private readonly string? _previousSeen = UserPreferences.Instance.StandardPlanCompanyKey;
    private readonly string? _previousDesigns = UserPreferences.Instance.LabelDesignsJson;
    private readonly DateTime? _previousGrace = UserPreferences.Instance.ScalesGraceUntil;
    private readonly List<string> _previousPacks = UserPreferences.Instance.UnlockedPacks.ToList();
    private readonly Dictionary<string, bool> _previousKeys;
    private readonly TariffCatalog? _previousCatalog = TariffApi.CachedCatalog;
    private readonly List<string>? _previousKnownFeatures = UserPreferences.Instance.LastKnownFeatures;
    private readonly string? _previousKnownFeaturesKey = UserPreferences.Instance.LastKnownFeaturesCompanyKey;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-paid-" + Guid.NewGuid().ToString("N")[..8]);

    public PaidOnlyIfBoughtTariffTests()
    {
        var prefs = UserPreferences.Instance;
        _previousKeys = Keys.ToDictionary(k => k, k => prefs.IsKeyUnlocked(Slug(k)));
        Directory.CreateDirectory(_dir);
        ServerAddons.DirOverride = _dir;
        prefs.LastDataAccountKey = AppPaths.CompanyKey(CompanyId);
        foreach (var key in Keys)
            Flag(key).SetValue(prefs, false);
        prefs.UnlockedPacks.Clear();
        prefs.StandardPlanCompanyKey = null;
        prefs.LastKnownPlanName = null; // 2026-12-26 (Б1): тариф, сохранённый прошлым тестом, не наследуется
        prefs.LastKnownPlanCode = null;
        prefs.LastKnownPlanCompanyKey = null;
        prefs.LabelDesignsJson = null;
        prefs.ScalesGraceUntil = new DateTime(2020, 1, 1);
        TariffApi.SetCatalogForTests(null);
        Addons();
    }

    private static string Slug(string property) => property switch
    {
        nameof(UserPreferences.TelegramBotUnlocked) => "telegram",
        nameof(UserPreferences.ShiftAnalyticsUnlocked) => "shiftstats",
        nameof(UserPreferences.AnalyticsExportUnlocked) => "export",
        nameof(UserPreferences.LabelEditorUnlocked) => "labeleditor",
        _ => "scales",
    };

    private static PropertyInfo Flag(string name) => typeof(UserPreferences).GetProperty(name)!;

    private void Addons(params string[] codes)
    {
        ServerAddons.ResetMemory();
        var items = string.Join(",", codes.Select(c => "{\"code\":\"" + c + "\",\"active\":true}"));
        File.WriteAllText(Path.Combine(_dir, "server-addons.json"),
            "{\"v\":1,\"account\":\"" + AppPaths.CompanyKey(CompanyId) + "\",\"loadedAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\",\"items\":[" + items + "]}");
        ServerAddons.ReloadFromDiskForStand();
    }

    /// <summary>2026-12-26 (Б1): запуск без связи — компании и capabilities нет, тариф сохранён прошлым входом ЭТОЙ компании (имя, код и ключ, как пишет TariffGate.RememberPlan).</summary>
    private static void OfflineWithSavedPlan(string name)
    {
        UserPreferences.Instance.LastKnownPlanName = name;
        UserPreferences.Instance.LastKnownPlanCode = TariffGate.PlanCodeByName(name);
        UserPreferences.Instance.LastKnownPlanCompanyKey = AppPaths.CompanyKey(CompanyId);
        LastCompany.SetValue(null, null);
        ServerCapabilities.SetPlanForTests(null);
    }

    private static void SetPlan(string code, string name, List<string>? features, bool showcase = false)
    {
        UserPreferences.Instance.LastKnownPlanName = name;
        LastCompany.SetValue(null, new CompanyDto { Id = CompanyId, SubscriptionPlanName = name, Features = features, CanViewShowcase = showcase });
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null,
            new PlanLimits(null, null, null), null, null));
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
        ["scales"] = TariffGate.ScalesOneFreePlan ? TariffGate.ScalesMultiOpen : TariffGate.CanUseScales, // 2026-12-12: на «Старте» одни весы бесплатны — платная часть «несколько весов» (ScalesMultiOpen)
        ["showcase"] = ShowcaseApiService.IsShowcaseConnected,
    };

    private static string[] Open() => Gates().Where(g => g.Value).Select(g => g.Key).ToArray();

    [Theory]
    [InlineData("custom", "Своё")]
    [InlineData("custom", "Прайм")]
    [InlineData("mini", "Мини")]
    [InlineData("start", "Старт")]
    public void Nothing_bought_means_nothing_paid_but_basic_debt_stays(string code, string name)
    {
        SetPlan(code, name, new List<string>());

        TariffGate.PaidOnlyIfBought.Should().BeTrue();
        Open().Should().BeEmpty();
        TariffGate.CanUseDebtBasics.Should().BeTrue("облегчённый долг бесплатен на любом тарифе");
    }

    [Theory]
    [InlineData("custom", "Своё")]
    [InlineData("mini", "Мини")]
    public void Server_features_open_exactly_what_was_bought(string code, string name)
    {
        SetPlan(code, name, new List<string> { "clients", "sales_analytics", "debts", "telegram_bot", "shift_analytics", "analytics_export", "scales" }, showcase: true);

        Open().Should().BeEquivalentTo("clients", "sales_analytics", "debts", "telegram_bot", "shift_analytics", "analytics_export", "scales", "showcase");
    }

    [Fact]
    public void Server_addons_and_keys_open_on_custom_too()
    {
        Addons("kassa-export", "kassa-labeleditor");
        UserPreferences.Instance.UnlockedPacks.Add(TariffGate.Packs.Salary);
        UserPreferences.Instance.TelegramBotUnlocked = true;
        SetPlan("custom", "Своё", new List<string>());

        Open().Should().BeEquivalentTo("salary", "telegram_bot", "analytics_export", "labeleditor");
    }

    [Theory]
    [InlineData("custom", "Своё")]
    [InlineData("mini", "Мини")]
    public void Without_the_lists_from_the_server_nothing_is_closed(string code, string name)
    {
        // компания не загружена (запуск без связи), кэша признаков нет: известно только название тарифа.
        // 2026-12-19 (аудит тарифов): раньше здесь открывалось ВСЁ платное; теперь без кэша платное закрыто (продажа не блокируется — закрывается только платное).
        OfflineWithSavedPlan(name);
        UserPreferences.Instance.LastKnownFeatures = null;
        UserPreferences.Instance.LastKnownFeaturesCompanyKey = null;
        TariffGate.CurrentPlanCode.Should().Be(code);
        TariffGate.PaidOnlyIfBought.Should().BeTrue("компания не получена и кэша признаков нет — платное закрыто");
        TariffGate.CanUseTelegramBot.Should().BeFalse();
        TariffGate.CanUseDebtBasics.Should().BeTrue("облегчённый долг и продажа бесплатны");
        TariffGate.CanViewClients.Should().BeFalse("пакет «Клиенты» не куплен и не известен");

        // компания пришла без поля features
        SetPlan(code, name, null);
        TariffGate.PaidOnlyIfBought.Should().BeFalse("сервер не прислал список функций");

        // список дополнений ещё не получен
        File.Delete(Path.Combine(_dir, "server-addons.json"));
        ServerAddons.ResetMemory();
        ServerAddons.ReloadFromDiskForStand();
        SetPlan(code, name, new List<string>());
        TariffGate.PaidOnlyIfBought.Should().BeFalse("список дополнений не получен");
        TariffGate.CanUseSalary.Should().BeTrue();
        TariffGate.LabelEditorAvailable.Should().BeTrue();
    }

    // 2026-12-19 (аудит тарифов): без сети «Мини» и «Своё» решают по признакам, сохранённым с прошлой загрузки компании.
    [Theory]
    [InlineData("custom", "Своё")]
    [InlineData("mini", "Мини")]
    public void Offline_uses_the_saved_features_and_opens_only_what_was_bought(string code, string name)
    {
        OfflineWithSavedPlan(name);
        UserPreferences.Instance.LastKnownFeatures = new List<string> { "clients", "telegram_bot" };
        UserPreferences.Instance.LastKnownFeaturesCompanyKey = AppPaths.CompanyKey(CompanyId);

        TariffGate.PaidOnlyIfBought.Should().BeTrue();
        Open().Should().BeEquivalentTo("clients", "telegram_bot");
        TariffGate.CanUseDebtBasics.Should().BeTrue();
    }

    [Fact]
    public void Offline_ignores_features_saved_for_another_company()
    {
        OfflineWithSavedPlan("Своё"); // тариф сохранён для этой компании, а признаки — для другой
        UserPreferences.Instance.LastKnownFeatures = new List<string> { "clients", "salary" };
        UserPreferences.Instance.LastKnownFeaturesCompanyKey = AppPaths.CompanyKey("other-company");

        Open().Should().BeEmpty("чужой кэш признаков не применяется, платное закрыто");
    }

    [Fact]
    public void Features_are_remembered_on_company_load_and_only_when_changed()
    {
        var prefs = UserPreferences.Instance;
        prefs.LastKnownFeatures = null;
        prefs.LastKnownFeaturesCompanyKey = null;
        var company = new CompanyDto { Id = CompanyId, Features = new List<string> { "debts" } };

        CompanyInfoService.RememberFeatures(prefs, company);
        prefs.LastKnownFeatures.Should().Equal("debts");
        prefs.LastKnownFeaturesCompanyKey.Should().Be(AppPaths.CompanyKey(CompanyId));

        var saved = prefs.LastKnownFeatures;
        CompanyInfoService.RememberFeatures(prefs, new CompanyDto { Id = CompanyId, Features = new List<string> { "debts" } });
        prefs.LastKnownFeatures.Should().BeSameAs(saved, "список не изменился — не перезаписываем");

        CompanyInfoService.RememberFeatures(prefs, new CompanyDto { Id = CompanyId, Features = null });
        prefs.LastKnownFeatures.Should().BeNull("сервер поле не прислал — кэш очищается");
    }

    [Theory]
    [InlineData("standard", "Стандарт")]
    [InlineData("business", "Бизнес")]
    public void Standard_and_unknown_plans_are_not_closed(string code, string name)
    {
        SetPlan(code, name, new List<string>());

        TariffGate.PaidOnlyIfBought.Should().BeFalse();
        TariffGate.CanViewClients.Should().BeTrue();
        TariffGate.CanUseTelegramBot.Should().BeTrue();
        TariffGate.CanUseShiftAnalytics.Should().BeTrue();
        TariffGate.CanUseAnalyticsExport.Should().BeTrue();
        TariffGate.LabelEditorAvailable.Should().BeTrue();
        ShowcaseApiService.IsShowcaseConnected.Should().BeTrue();
    }

    [Fact]
    public void Own_saved_label_templates_keep_the_editor_on_custom()
    {
        UserPreferences.Instance.LabelDesignsJson = "[{}]";
        SetPlan("custom", "Своё", new List<string>());

        TariffGate.LabelEditorAvailable.Should().BeTrue("правило «не отнимать сохранённое у клиентов»");
    }

    public void Dispose()
    {
        var prefs = UserPreferences.Instance;
        ServerAddons.DirOverride = null;
        ServerAddons.ResetMemory();
        ServerCapabilities.SetPlanForTests(null);
        TariffApi.SetCatalogForTests(_previousCatalog);
        LastCompany.SetValue(null, _previousCompany);
        prefs.LastDataAccountKey = _previousAccount;
        prefs.LastKnownFeatures = _previousKnownFeatures;
        prefs.LastKnownFeaturesCompanyKey = _previousKnownFeaturesKey;
        prefs.LastKnownPlanName = _previousPlan;
        prefs.LastKnownPlanCode = _previousPlanCode;
        prefs.LastKnownPlanCompanyKey = _previousPlanKey;
        prefs.StandardPlanCompanyKey = _previousSeen;
        prefs.LabelDesignsJson = _previousDesigns;
        prefs.ScalesGraceUntil = _previousGrace;
        prefs.UnlockedPacks.Clear();
        prefs.UnlockedPacks.AddRange(_previousPacks);
        foreach (var key in Keys)
            Flag(key).SetValue(prefs, _previousKeys[key]);
        try { Directory.Delete(_dir, true); } catch { }
    }
}
