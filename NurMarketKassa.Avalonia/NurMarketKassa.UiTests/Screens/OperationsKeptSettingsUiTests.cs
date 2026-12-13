using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-12 (решение владельца, аудит 12.12, п. 1): на «Старте» без покупки «Операций» уже включённые слепой пересчёт, ревизия вслепую и контроль удалений остаются в Настройках (их можно выключить),
/// а включить их заново или впервые нельзя — тумблер возвращается и открывается окно «подключите». Автотабель и остальное без покупки скрыты. Временные данные, эталоны не трогаются.</summary>
[Collection("UiScenarios")]
public sealed class OperationsKeptSettingsUiTests : IDisposable
{
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly CompanyDto? _company = CompanyInfoService.LastCompany;
    private readonly string? _plan = UserPreferences.Instance.LastKnownPlanName;
    private readonly bool _isOwner = AppMode.IsOwner;
    private readonly bool _sections = AppMode.OwnerSectionsInKassa;
    private readonly Func<Window?, PaidTool, bool> _prompt = PaidToolGate.LockedPrompt;
    private readonly bool _blind = UserPreferences.Instance.BlindCashCount;
    private readonly bool _revision = UserPreferences.Instance.RevisionBlind;
    private readonly bool _askRemoval = UserPreferences.Instance.AskCartRemovalReason;
    private readonly bool _badge = UserPreferences.Instance.RemovalBadgeApproval;

    public OperationsKeptSettingsUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        var p = UserPreferences.Instance;
        p.BlindCashCount = _blind;
        p.RevisionBlind = _revision;
        p.AskCartRemovalReason = _askRemoval;
        p.RemovalBadgeApproval = _badge;
        PaidToolGate.LockedPrompt = _prompt;
        FuncModules.Reset();
        IsOwnerProp.SetValue(null, _isOwner);
        AppMode.OwnerSectionsInKassa = _sections;
        p.LastKnownPlanName = _plan;
        LastCompany.SetValue(null, _company);
        ServerCapabilities.SetPlanForTests(null);
        StartSchemeGrandfather.Capture(freshInstall: true); // 2026-12-13: вернуть снимок (читается из временной папки, где его взял хост)
    }

    private static void StartPlan()
    {
        // 2026-12-13: хост тестов (TestHost.Ensure) уже взял снимок «до схемы Старт» с пустыми настройками; тест проверяет правило «по живому значению» — снимок забываем
        StartSchemeGrandfather.ResetForTests();
        IsOwnerProp.SetValue(null, false);
        AppMode.OwnerSectionsInKassa = false;
        UserPreferences.Instance.LastKnownPlanName = "Старт";
        LastCompany.SetValue(null, new CompanyDto { Id = "fake-company-1", SubscriptionPlanName = "Старт", Features = new List<string>(), CanViewShowcase = true });
        ServerCapabilities.SetPlanForTests(new PlanInfo("start", "Старт", new Dictionary<string, string>(), new Dictionary<string, string>(), null, new PlanLimits(null, null, null), null, null));
        using var doc = System.Text.Json.JsonDocument.Parse("{\"plan\":\"start\",\"items\":[{\"id\":\"operations_pro\",\"enabled\":false,\"source\":\"off\",\"free_on_plan\":false,\"monthly\":\"200.00\"}]}");
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(doc.RootElement.Clone()));
    }

    private static (Window Window, OperationsSettingsView View) Open()
    {
        var view = new OperationsSettingsView();
        view.LoadBankQrSettings();
        return (new Window { Content = view, Width = 1100, Height = 800 }, view);
    }

    [AvaloniaFact]
    public async Task Start_KeptCardsStay_OthersHidden_NewEnableIsRefused_TurningOffIsAllowed()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        StartPlan();
        var p = UserPreferences.Instance;
        p.BlindCashCount = true;
        p.RevisionBlind = false;
        p.AskCartRemovalReason = false;
        p.RemovalBadgeApproval = false;
        var prompts = new List<PaidTool>();
        PaidToolGate.LockedPrompt = (_, tool) => { prompts.Add(tool); return false; };
        var (window, view) = Open();
        try
        {
            window.Show();
            UiShot.Settle(3);
            view.FindControl<Border>("ShiftCloseCard")!.IsVisible.Should().BeTrue("слепой пересчёт уже включён — карточка остаётся");
            view.FindControl<Border>("RevisionBlindCard")!.IsVisible.Should().BeFalse("ревизия вслепую не включалась — без покупки карточки нет");
            view.FindControl<Border>("CartRemovalCard")!.IsVisible.Should().BeFalse("контроль удалений не включался — карточки нет");
            view.FindControl<Border>("AutoMarkCard")!.IsVisible.Should().BeFalse("автотабель без покупки скрыт");
            OperationsGate.BlindCashCount.Should().BeTrue("включённый раньше слепой пересчёт работает без покупки");

            var check = view.FindControl<CheckBox>("BlindCashCountCheck")!;
            check.IsChecked = false; // как клик владельца: выключить можно
            UiShot.Settle(2);
            p.BlindCashCount.Should().BeFalse();
            prompts.Should().BeEmpty("выключение не требует покупки");

            check.IsChecked = true; // включить заново без покупки нельзя
            UiShot.Settle(2);
            p.BlindCashCount.Should().BeFalse("без покупки «Операций» заново не включается");
            check.IsChecked.Should().BeFalse("тумблер вернулся");
            prompts.Should().Contain(PaidTool.Operations, "открыто окно «подключите»");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
