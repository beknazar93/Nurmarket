using System.Reflection;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-11 (решение владельца): окно «Склад» на «Старте» без подключения — бесплатны только «Товары» и «Приёмка»; «Штрихкоды», «Ревизия», «Списание», «Перемещение», «Аналитика»
/// и кнопки «Архив», «Дубли и варианты» видны с замком, нажатие открывает окно «подключите» (замена — запись вызовов), вкладка не открывается. С модулем «Склад Pro» и на «Стандарте» — всё открыто.</summary>
[Collection("UiScenarios")]
public sealed class WarehouseToolsLockUiTests : IDisposable
{
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly CompanyDto? _company = CompanyInfoService.LastCompany;
    private readonly string? _plan = UserPreferences.Instance.LastKnownPlanName;
    private readonly bool _isOwner = AppMode.IsOwner;
    private readonly bool _sections = AppMode.OwnerSectionsInKassa;
    private readonly Func<Window?, PaidTool, bool> _prompt = PaidToolGate.LockedPrompt;
    private readonly Action<string> _market = PaidToolGate.OpenMarketplace;

    public WarehouseToolsLockUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        PaidToolGate.LockedPrompt = _prompt;
        PaidToolGate.OpenMarketplace = _market;
        FuncModules.Reset();
        IsOwnerProp.SetValue(null, _isOwner);
        AppMode.OwnerSectionsInKassa = _sections;
        UserPreferences.Instance.LastKnownPlanName = _plan;
        LastCompany.SetValue(null, _company);
        ServerCapabilities.SetPlanForTests(null);
    }

    private static void Plan(string code, string name)
    {
        IsOwnerProp.SetValue(null, false);
        AppMode.OwnerSectionsInKassa = false;
        UserPreferences.Instance.LastKnownPlanName = name;
        LastCompany.SetValue(null, new CompanyDto { Id = "fake-company-1", SubscriptionPlanName = name, Features = new List<string>(), CanViewShowcase = true });
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null, new PlanLimits(null, null, null), null, null));
    }

    private static void StockPro(bool enabled)
    {
        using var doc = System.Text.Json.JsonDocument.Parse("{\"plan\":\"start\",\"items\":[{\"id\":\"stock_pro\",\"enabled\":" + (enabled ? "true" : "false") + ",\"source\":\"" + (enabled ? "added" : "off") + "\",\"free_on_plan\":false,\"monthly\":\"200.00\"}]}");
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(doc.RootElement.Clone()));
    }

    private static string HeaderText(TabItem tab) => tab.Header switch
    {
        string s => s,
        StackPanel sp => string.Concat(sp.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text)),
        _ => "",
    };

    private static TabItem Tab(WarehouseWindow w, string name) => UiDrive.Find<TabItem>(w, name);

    // 2026-12-12 (решение владельца, аудит 12.12): «Списание» бесплатно на «Старте» — из платных вкладок убрано (отдельный тест ниже).
    private static readonly string[] ToolTabs = ["RevisionTabItem", "MovementsTabItem"];

    [AvaloniaFact]
    public async Task Start_WithoutModule_ToolTabsAreLocked_AndClickShowsConnectWindow_TabsStayOnProducts()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Plan("start", "Старт");
        StockPro(enabled: false);
        var prompts = new List<PaidTool>();
        var market = new List<string>();
        PaidToolGate.LockedPrompt = (_, tool) => { prompts.Add(tool); return true; };
        PaidToolGate.OpenMarketplace = id => market.Add(id);
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(6);
            var tabs = UiDrive.Find<TabControl>(window, "WarehouseTabs");
            // 2026-12-11 (решение владельца «не куплено — убрать совсем, без замков»): закрытые вкладки скрыты.
            foreach (var name in ToolTabs)
                Tab(window, name).IsVisible.Should().BeFalse($"{name}: на «Старте» без подключения — вкладки нет");
            window.LabelsTab!.IsVisible.Should().BeFalse("«Штрихкоды» скрыты");
            Tab(window, "ProductsTabItem").IsVisible.Should().BeTrue();
            Tab(window, "ReceivingTabItem").IsVisible.Should().BeTrue();
            HeaderText(Tab(window, "ProductsTabItem")).Should().NotContain("🔒", "«Товары» бесплатны");
            HeaderText(Tab(window, "ReceivingTabItem")).Should().NotContain("🔒", "«Приёмка» бесплатна");

            tabs.SelectedItem = Tab(window, "RevisionTabItem");
            UiShot.Settle(6);
            tabs.SelectedItem.Should().NotBeSameAs(Tab(window, "RevisionTabItem"), "закрытая вкладка не открывается");
            prompts.Should().Contain(PaidTool.WhRevision, "окно «подключите» показано");
            market.Should().Contain("func:stock_pro", "«Подключить» ведёт к плитке «Склад Pro»");

            tabs.SelectedItem = Tab(window, "ReceivingTabItem");
            UiShot.Settle(3);
            tabs.SelectedItem.Should().BeSameAs(Tab(window, "ReceivingTabItem"), "«Приёмка» открывается свободно");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Start_WithoutModule_WriteOffTab_IsFree_NoLock_AndOpensWithoutConnectWindow()
    {
        // 2026-12-12 (решение владельца, аудит 12.12, п. 7): «Списание» на «Старте» бесплатно; «Ревизия» остаётся платной.
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Plan("start", "Старт");
        StockPro(enabled: false);
        var prompts = new List<PaidTool>();
        PaidToolGate.LockedPrompt = (_, tool) => { prompts.Add(tool); return false; };
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(6);
            var tabs = UiDrive.Find<TabControl>(window, "WarehouseTabs");
            var writeOff = Tab(window, "WriteOffTabItem");
            writeOff.IsVisible.Should().BeTrue("«Списание» бесплатно на «Старте»");
            HeaderText(writeOff).Should().NotContain("🔒");
            Tab(window, "RevisionTabItem").IsVisible.Should().BeFalse("«Ревизия» остаётся платной");
            tabs.SelectedItem = writeOff;
            UiShot.Settle(4);
            tabs.SelectedItem.Should().BeSameAs(writeOff);
            prompts.Should().BeEmpty("окна «подключите» нет");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Start_WithoutModule_UnfinishedRevisionDraft_KeepsTheTab_NewRevisionCannotBeStarted_TabGoesWhenDraftIsGone()
    {
        // 2026-12-13 (аудит 13.12, п. 4): «Ревизия» на «Старте» без модуля скрыта, но начатая (черновик на диске) остаётся до проведения или удаления; новую начать нельзя.
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Plan("start", "Старт");
        StockPro(enabled: false);
        var prompts = new List<PaidTool>();
        PaidToolGate.LockedPrompt = (_, tool) => { prompts.Add(tool); return false; };
        RevisionDraftStore.Delete();
        var draft = new RevisionDraftDto { Id = Guid.NewGuid().ToString("N"), StartedAt = DateTime.Now, StockAt = DateTime.Now, SavedAt = DateTime.Now, Seq = RevisionDraftStore.NextSeq() };
        draft.Counts.Add(new RevisionDraftCount { P = "p1", F = 3, E = 2 });
        RevisionDraftStore.Save(draft);
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        const BindingFlags any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(6);
            var tabs = UiDrive.Find<TabControl>(window, "WarehouseTabs");
            var revision = Tab(window, "RevisionTabItem");
            revision.IsVisible.Should().BeTrue("незаконченная ревизия остаётся видна");
            tabs.SelectedItem = revision;
            UiShot.Settle(4);
            tabs.SelectedItem.Should().BeSameAs(revision, "вкладка открывается: подсчёт нужно довести до конца");
            prompts.Should().BeEmpty();

            // «Начать заново» (удалить черновик и начать новую) и «Начать» на закрытой «Ревизии» не работают
            await (Task)typeof(WarehouseWindow).GetMethod("RevisionRestartAsync", any)!.Invoke(window, null)!;
            await (Task)typeof(WarehouseWindow).GetMethod("RevisionBeginAsync", any)!.Invoke(window, new object[] { false })!;
            RevisionDraftStore.Peek().Should().NotBeNull("черновик не удалён");
            typeof(WarehouseWindow).GetField("_rev", any)!.GetValue(window).Should().BeNull("новая ревизия не начата");
            prompts.Should().Contain(PaidTool.WhRevision, "показано окно «подключите»");

            // черновик удалён (или ревизия проведена) — при следующем применении замков вкладка снова скрыта
            tabs.SelectedItem = Tab(window, "ProductsTabItem");
            RevisionDraftStore.Delete();
            typeof(WarehouseWindow).GetMethod("ApplyToolLocks", any)!.Invoke(window, null);
            UiShot.Settle(3);
            revision.IsVisible.Should().BeFalse("черновика нет — «Ревизия» снова закрыта");
        }
        finally
        {
            RevisionDraftStore.Delete();
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData("start", "Старт", true)]
    [InlineData("standard", "Стандарт", false)]
    public async Task ModuleConnectedOrStandard_NoLocks(string code, string name, bool needsModule)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Plan(code, name);
        StockPro(enabled: needsModule);
        var prompts = new List<PaidTool>();
        PaidToolGate.LockedPrompt = (_, tool) => { prompts.Add(tool); return false; };
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(6);
            var tabs = UiDrive.Find<TabControl>(window, "WarehouseTabs");
            foreach (var tab in ToolTabs.Select(n => Tab(window, n)).Append(window.LabelsTab!))
                HeaderText(tab).Should().NotContain("🔒");
            tabs.SelectedItem = Tab(window, "MovementsTabItem");
            UiShot.Settle(4);
            tabs.SelectedItem.Should().BeSameAs(Tab(window, "MovementsTabItem"));
            prompts.Should().BeEmpty("ничего не закрыто — окна «подключите» нет");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Start_WithoutModule_ArchiveAndDuplicatesButtons_AreLocked_AndAskToConnect()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Plan("start", "Старт");
        StockPro(enabled: false);
        var prompts = new List<PaidTool>();
        PaidToolGate.LockedPrompt = (_, tool) => { prompts.Add(tool); return false; };
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(6);
            // 2026-12-11: не куплено — кнопок нет (скрыты, а не с замком).
            var merge = UiDrive.Find<Button>(window, "WarehouseMergeButton");
            merge.IsVisible.Should().BeFalse("«Дубли и варианты» скрыты");
            var archive = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content is string s && s.Contains("Архив"));
            archive.Should().NotBeNull();
            archive!.IsVisible.Should().BeFalse("«Архив» скрыт");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
