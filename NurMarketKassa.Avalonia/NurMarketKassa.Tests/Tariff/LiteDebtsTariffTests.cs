using System.Reflection;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels;
using NurMarketKassa.ViewModels.Main;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Tariff;

// 2026-12-04: тесты тарифа меняют общие статики (тариф, сфера магазина, настройки) и в полном прогоне мешали друг другу с «UserPreferences» (сфера, рассрочка) —
// идут без параллели с остальными.
[CollectionDefinition("ServerAddonsStatic", DisableParallelization = true)]
public sealed class ServerAddonsStaticCollection { }

/// <summary>2026-12-03 (задача владельца «Добавь долг в тарифе старт облегченную»): на «Старте» без пакета долгов бесплатны оплата долга и список должников
/// (права сотрудника соблюдаются); отложенные чеки — по-прежнему только с пакетом; с пакетом и на «Стандарте» всё открыто. Рассрочка зависит не от тарифа, а от сферы
/// магазина: «Электроника», «Одежда», «Строймаг» — есть, остальные — нет.</summary>
[Collection("ServerAddonsStatic")]
public sealed class LiteDebtsTariffTests : IDisposable
{
    private const string CompanyId = "c-lite-debts";

    private readonly CompanyDto? _previousCompany = CompanyInfoService.LastCompany;
    private readonly string? _previousPlan = UserPreferences.Instance.LastKnownPlanName;
    private readonly string? _previousSeen = UserPreferences.Instance.StandardPlanCompanyKey;
    private readonly List<string> _previousPacks = UserPreferences.Instance.UnlockedPacks.ToList();
    private readonly string _previousSphere = UserPreferences.Instance.MarketSphere;
    private readonly string? _previousSphereDetail = UserPreferences.Instance.MarketSphereDetail;

    private sealed class Rights : IPermissionService
    {
        public HashSet<string> Denied { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool HasPermission(string permission) => !Denied.Contains(permission);

        public void Demand(string permission)
        {
            if (!HasPermission(permission))
                throw new PermissionDeniedException(permission);
        }
    }

    public void Dispose()
    {
        UserPreferences.Instance.UnlockedPacks.Clear();
        UserPreferences.Instance.UnlockedPacks.AddRange(_previousPacks);
        SetCompany(_previousCompany);
        ServerCapabilities.SetPlanForTests(null);
        UserPreferences.Instance.LastKnownPlanName = _previousPlan;
        UserPreferences.Instance.StandardPlanCompanyKey = _previousSeen;
        UserPreferences.Instance.MarketSphere = _previousSphere;
        UserPreferences.Instance.MarketSphereDetail = _previousSphereDetail;
    }

    private static void SetSphere(string baseSphere, string? detail)
    {
        UserPreferences.Instance.MarketSphere = baseSphere;
        UserPreferences.Instance.MarketSphereDetail = detail;
    }

    private static void SetCompany(CompanyDto? company) =>
        typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!.SetValue(null, company);

    private static void SetPlan(string code, string name)
    {
        SetCompany(new CompanyDto { Id = CompanyId, SubscriptionPlanName = name, Features = new List<string>() });
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null,
            new PlanLimits(null, null, null), null, null));
    }

    private static CheckoutViewModel Checkout() =>
        new(new CartTotalsCalculator.CartTotals { Subtotal = 100, TotalDue = 100, LineCount = 1 }, "", "");

    [Fact]
    public void Start_without_the_pack_gets_basic_debts_only()
    {
        UserPreferences.Instance.UnlockedPacks.Clear();
        SetPlan("start", "Старт");

        TariffGate.CanUseDebtBasics.Should().BeTrue("долг в облегчённом виде бесплатен");
        TariffGate.CanUseDebts.Should().BeFalse("полный пакет не подключён");
        TariffGate.CanViewClients.Should().BeFalse("раздел «Клиенты» этим не открывается");

        var rights = new Rights();
        var menu = new SideMenuViewModel(Null<IAppSession>(), () => { }, permissions: rights);
        menu.CanViewPayDebt.Should().BeTrue("«Оплата долга» есть на «Старте»");
        menu.CanViewDeferredReceipts.Should().BeFalse("отложенные чеки не менялись");

        rights.Denied.Add(PosPermissions.ViewSales);
        menu.RefreshEntitlements();
        menu.CanViewPayDebt.Should().BeFalse("без права на продажи пункта нет");
    }

    [Theory]
    [InlineData("start", "Старт", true)]
    [InlineData("standard", "Стандарт", false)]
    public void Pack_or_standard_keeps_everything(string code, string name, bool withPack)
    {
        UserPreferences.Instance.UnlockedPacks.Clear();
        if (withPack)
            UserPreferences.Instance.UnlockedPacks.Add(TariffGate.Packs.Debts);
        SetPlan(code, name);

        TariffGate.CanUseDebtBasics.Should().BeTrue();
        TariffGate.CanUseDebts.Should().BeTrue();
        var menu = new SideMenuViewModel(Null<IAppSession>(), () => { }, permissions: new Rights());
        menu.CanViewPayDebt.Should().BeTrue();
        menu.CanViewDeferredReceipts.Should().BeTrue();
    }

    // 2026-12-03 (владелец: «верни флажок рассрочки! в сфере электроника одежда строймаг а в других убери!»)
    [Theory]
    [InlineData("grocery", "electronics", true)]
    [InlineData("clothing", null, true)]
    [InlineData("grocery", "stroymag", true)]
    [InlineData("grocery", "hardware", true)] // старое значение — это Строймаг
    [InlineData("grocery", null, false)]
    [InlineData("grocery", "hozmag", false)]
    [InlineData("grocery", "bazaar", false)]
    [InlineData("grocery", "stationery", false)]
    [InlineData("grocery", "autoparts", false)]
    [InlineData("services", null, false)]
    public void Installment_depends_on_the_shop_sphere_only(string baseSphere, string? detail, bool allowed)
    {
        SetSphere(baseSphere, detail);
        foreach (var (code, name, withPack) in new[] { ("start", "Старт", false), ("start", "Старт", true), ("standard", "Стандарт", false) })
        {
            UserPreferences.Instance.UnlockedPacks.Clear();
            if (withPack)
                UserPreferences.Instance.UnlockedPacks.Add(TariffGate.Packs.Debts);
            SetPlan(code, name);

            TariffGate.CanSellOnInstallment.Should().Be(allowed, $"{baseSphere}/{detail}, {name}, пакет: {withPack}");
            var vm = Checkout();
            vm.CanUseInstallment.Should().Be(allowed);
            vm.IsInstallment = true;
            vm.IsInstallment.Should().Be(allowed);
            vm.IsSinglePayment.Should().Be(!allowed);
        }
    }
}
