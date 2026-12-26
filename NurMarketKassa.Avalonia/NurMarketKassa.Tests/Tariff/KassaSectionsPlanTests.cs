using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-04 (решение владельца, этап 1 плана «касса и программа владельца вместе»): на «Старте», «Мини» и «Своё» разделы владельца, пункт «Доп. функции»
/// и вкладка «Сотрудники» — в кассе (владелец и администратор), платные пакеты — только купленные; без связи — по сохранённому тарифу. «Стандарт» и неизвестный
/// тариф не меняются. Сети нет.</summary>
[Collection("ServerAddonsStatic")]
public sealed class KassaSectionsPlanTests : IDisposable
{
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;

    private readonly CompanyDto? _previousCompany = CompanyInfoService.LastCompany;
    private const string CompanyId = "c-sections";
    private readonly string? _previousPlan = UserPreferences.Instance.LastKnownPlanName;
    // 2026-12-26 (Б1): сохранённый тариф теперь по компании — код, ключ компании тарифа и ключ данных ПК тоже возвращаем (иначе тесты наследуют чужое состояние).
    private readonly string? _previousPlanCode = UserPreferences.Instance.LastKnownPlanCode;
    private readonly string? _previousPlanKey = UserPreferences.Instance.LastKnownPlanCompanyKey;
    private readonly string? _previousAccount = UserPreferences.Instance.LastDataAccountKey;
    private readonly List<string> _previousPacks = UserPreferences.Instance.UnlockedPacks.ToList();
    private readonly TariffCatalog? _previousCatalog = TariffApi.CachedCatalog;
    private readonly Func<JsonElement>? _previousUser = EmployeeAccessGate.CurrentUserProvider;

    public KassaSectionsPlanTests()
    {
        UserPreferences.Instance.UnlockedPacks.Clear();
        TariffApi.SetCatalogForTests(null);
        // 2026-12-26 (Б1): на ПК лежат данные этой компании; тариф прошлого входа пока не сохранён.
        UserPreferences.Instance.LastDataAccountKey = AppPaths.CompanyKey(CompanyId);
        UserPreferences.Instance.LastKnownPlanName = null;
        UserPreferences.Instance.LastKnownPlanCode = null;
        UserPreferences.Instance.LastKnownPlanCompanyKey = null;
        User("owner");
    }

    private static void User(string role)
    {
        var payload = JsonDocument.Parse("{\"role\":\"" + role + "\",\"email\":\"u@test.kg\"}").RootElement.Clone();
        EmployeeAccessGate.CurrentUserProvider = () => payload;
    }

    /// <summary>Без связи: компания и план не загружены, известен только тариф, сохранённый при прошлом входе ЭТОЙ компании.</summary>
    private static void Offline(string name)
    {
        // 2026-12-26 (Б1): как пишет TariffGate.RememberPlan — имя, код и ключ компании; без ключа этой компании сохранённый тариф не действует.
        UserPreferences.Instance.LastKnownPlanName = name;
        UserPreferences.Instance.LastKnownPlanCode = TariffGate.PlanCodeByName(name);
        UserPreferences.Instance.LastKnownPlanCompanyKey = AppPaths.CompanyKey(CompanyId);
        LastCompany.SetValue(null, null);
        ServerCapabilities.SetPlanForTests(null);
    }

    private static void Online(string code, string name, List<string> features, bool showcase = false)
    {
        UserPreferences.Instance.LastKnownPlanName = name;
        LastCompany.SetValue(null, new CompanyDto { Id = CompanyId, SubscriptionPlanName = name, Features = features, CanViewShowcase = showcase });
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null,
            new PlanLimits(null, null, null), null, null));
    }

    private static SideMenuViewModel Menu()
    {
        var menu = new SideMenuViewModel(null!, () => { });
        menu.RefreshEntitlements();
        return menu;
    }

    [Theory]
    [InlineData("Старт")]
    [InlineData("Мини")]
    [InlineData("Своё")]
    [InlineData("Прайм")]
    public void Start_mini_custom_keep_owner_sections_in_kassa_even_offline(string name)
    {
        Offline(name);

        AppMode.ShowOwnerSectionsInKassa.Should().BeTrue();
        OwnerExtras.PlanAllowsTools.Should().BeTrue(); // 2026-12-11: правило прежнее (владелец/админ на «Старте», «Мини», «Своё»), но пункта меню «Доп. функции» больше нет
        OwnerExtras.MenuAvailable.Should().BeFalse("пункт «Доп. функции» убран: каждая функция — плитка Маркетплейса");
        OwnerOnlySettings.EmployeesAllowed.Should().BeTrue();
        var menu = Menu();
        menu.CanViewExtras.Should().BeFalse();
        // 2026-12-11: пункта «Доп. функции» нет; «Удалено из чека» теперь плитка Маркетплейса (платная на «Старте»), а пункт бокового меню (ShowCartRemovalsItem) решает исполнитель меню — здесь не проверяем.
        menu.CanViewWarehouse.Should().BeTrue();
    }

    [Theory]
    [InlineData("cashier")]
    [InlineData("manager")]
    public void Not_owner_nor_admin_gets_neither_extras_nor_employees(string role)
    {
        Offline("Мини");
        User(role);

        OwnerExtras.MenuAvailable.Should().BeFalse();
        OwnerExtras.PlanAllowsTools.Should().BeFalse();
        OwnerOnlySettings.EmployeesAllowed.Should().BeFalse();
        Menu().CanViewExtras.Should().BeFalse();
        OwnerOnlySettings.EmployeesPath("Настройки → Сотрудники").Should().Be("Настройки → Сотрудники", "вкладка есть в этой кассе — у владельца");
    }

    [Fact]
    public void Admin_gets_extras_tools()
    {
        Offline("Своё");
        User("admin");

        OwnerExtras.PlanAllowsTools.Should().BeTrue(); // 2026-12-11: плитки бывших «Доп. функций» открывает владелец и администратор
        OwnerExtras.MenuAvailable.Should().BeFalse();
    }

    [Theory]
    [InlineData("mini", "Мини")]
    [InlineData("custom", "Своё")]
    public void Mini_and_custom_open_only_bought_paid_sections_in_kassa(string code, string name)
    {
        Offline(name);
        var offline = Menu();
        new[] { offline.CanViewSalary, offline.CanViewRestock, offline.CanViewCrm, offline.CanViewPurchases, offline.CanViewAbc }
            .Should().AllBeEquivalentTo(false, "без связи платное не куплено — не открыто");
        // 2026-12-11 (решение владельца): «Продажи и финансы» и «Клиенты» бесплатны на любом тарифе.
        new[] { offline.CanViewFinance, offline.CanViewSales, offline.CanViewClients }.Should().AllBeEquivalentTo(true);

        Online(code, name, new List<string> { "sales_analytics", "clients" });
        var menu = Menu();
        menu.CanViewFinance.Should().BeTrue();
        menu.CanViewSales.Should().BeTrue();
        menu.CanViewClients.Should().BeTrue();
        menu.CanViewAbc.Should().BeTrue("пакет sales_analytics куплен — ABC открыт");
        menu.CanViewSalary.Should().BeFalse();
        menu.CanViewRestock.Should().BeFalse();
        menu.CanViewCrm.Should().BeFalse();
        menu.CanViewPurchases.Should().BeFalse();

        UserPreferences.Instance.UnlockedPacks.Add(TariffGate.Packs.Salary);
        Menu().CanViewSalary.Should().BeTrue("куплено ключом");
    }

    [Theory]
    [InlineData("standard", "Стандарт")]
    [InlineData("business", "Бизнес")]
    public void Standard_and_unknown_plans_do_not_change(string code, string name)
    {
        Online(code, name, new List<string>());

        TariffGate.IsKassaSectionsPlan.Should().BeFalse();
        AppMode.ShowOwnerSectionsInKassa.Should().BeFalse();
        OwnerExtras.MenuAvailable.Should().BeFalse();
        OwnerOnlySettings.EmployeesAllowed.Should().BeFalse();
        var menu = Menu();
        menu.CanViewExtras.Should().BeFalse();
        menu.ShowCartRemovalsItem.Should().Be(menu.CanViewSettings);
        menu.CanViewFinance.Should().BeFalse();
        menu.CanViewWarehouse.Should().BeFalse();
        OwnerOnlySettings.EmployeesPath("Настройки → Сотрудники").Should().NotBe("Настройки → Сотрудники");
    }

    /// <summary>2026-12-05 (живая проверка): «Код на удаление … — в в программе владельца: Настройки → Сотрудники» — предлог перед путём не удваивается ни на одном языке.</summary>
    [Theory]
    [InlineData(AppLanguage.Russian, "Код для кассиров — в Настройки → Сотрудники и на сайте.", "Код для кассиров — в программе владельца: Настройки → Сотрудники и на сайте.")]
    [InlineData(AppLanguage.Russian, "В Настройки → Сотрудники задайте коды.", "В программе владельца: Настройки → Сотрудники задайте коды.")]
    [InlineData(AppLanguage.Russian, "Код задаёт владелец: Настройки → Сотрудники.", "Код задаёт владелец: в программе владельца: Настройки → Сотрудники.")]
    [InlineData(AppLanguage.Kyrgyz, "Код — Жөндөөлөр → Кызматкерлер бөлүмүндө.", "Код — ээсинин программасында: Жөндөөлөр → Кызматкерлер бөлүмүндө.")]
    [InlineData(AppLanguage.English, "The code is in Settings → Staff and on the website.", "The code is in the owner program: Settings → Staff and on the website.")]
    [InlineData(AppLanguage.English, "The owner sets it in Settings → Employees.", "The owner sets it in the owner program: Settings → Employees.")]
    [InlineData(AppLanguage.Turkish, "Kod Ayarlar → Çalışanlar bölümündedir.", "Kod sahip programında: Ayarlar → Çalışanlar bölümündedir.")]
    [InlineData(AppLanguage.Uzbek, "Kod — Sozlamalar → Xodimlar bo'limida.", "Kod — egasi dasturida: Sozlamalar → Xodimlar bo'limida.")]
    public void Employees_path_does_not_double_the_preposition(AppLanguage language, string text, string expected)
    {
        Online("standard", "Стандарт", new List<string>());
        var previous = UserPreferences.Instance.Language;
        try
        {
            UserPreferences.Instance.Language = language;
            OwnerOnlySettings.EmployeesPath(text).Should().Be(expected);
        }
        finally
        {
            UserPreferences.Instance.Language = previous;
        }
    }

    [Fact]
    public void Showcase_items_need_connected_showcase()
    {
        Online("start", "Старт", new List<string>());
        OwnerExtras.ShowcaseConnected.Should().BeFalse();
        Online("start", "Старт", new List<string>(), showcase: true);
        OwnerExtras.ShowcaseConnected.Should().BeTrue();
    }

    public void Dispose()
    {
        EmployeeAccessGate.CurrentUserProvider = _previousUser;
        ServerCapabilities.SetPlanForTests(null);
        TariffApi.SetCatalogForTests(_previousCatalog);
        LastCompany.SetValue(null, _previousCompany);
        UserPreferences.Instance.LastKnownPlanName = _previousPlan;
        UserPreferences.Instance.LastKnownPlanCode = _previousPlanCode;
        UserPreferences.Instance.LastKnownPlanCompanyKey = _previousPlanKey;
        UserPreferences.Instance.LastDataAccountKey = _previousAccount;
        UserPreferences.Instance.UnlockedPacks.Clear();
        UserPreferences.Instance.UnlockedPacks.AddRange(_previousPacks);
    }
}
