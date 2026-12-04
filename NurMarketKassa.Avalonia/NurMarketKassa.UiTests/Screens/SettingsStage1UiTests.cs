using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04 (настройки «убрать повторы», этап 1): «Горячие» и пункт ☰ открывают Настройки → Клавиши (одно окно); на «Мониторе» вместо «Открыть / Показать /
/// Закрыть / Просмотр» — одна кнопка «Показать / Скрыть».</summary>
[Collection("UiScenarios")]
public sealed class SettingsStage1UiTests : IDisposable
{
    public SettingsStage1UiTests() => TestHost.Ensure();

    public void Dispose() => WindowSingleton.ResetForTests();

    /// <summary>Входа в этом стенде нет — даём окну кассы все права (проверка права «Настройки» в самом коде осталась).</summary>
    private sealed class AllRights : IPermissionService
    {
        public bool HasPermission(string permission) => true;

        public void Demand(string permission) { }
    }

    [AvaloniaFact]
    public async Task Hotkeys_OpenSettingsOnTheKeysPage_AndMonitorHasOneButton()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        WindowSingleton.ResetForTests();
        var main = ScreenCatalog.Get("main-kassa").Create();
        Window? settings = null;
        try
        {
            using (var _ = UiShot.Render(main, new UiSize(1366, 768))) { }
            UiShot.Settle(3);
            main.GetType().GetField("_permissions", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(main, new AllRights());
            var open = main.GetType().GetMethod("NavigateSettingsHotkeys", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

            open.Invoke(main, null);
            UiShot.Settle(4);
            var key = WindowSingleton.KeyOf<NurMarketKassa.AvaloniaHost.Views.PosSettingsWindow>();
            settings = WindowSingleton.Find(key);
            settings.Should().NotBeNull("открылось окно настроек");
            settings!.GetLogicalDescendants().OfType<KeyBindingsSettingsView>().Should().ContainSingle("сразу страница «Клавиши»");

            open.Invoke(main, null);
            UiShot.Settle(2);
            WindowSingleton.Find(key).Should().BeSameAs(settings, "второе окно не создаётся");

            var navMonitor = settings.FindControl<Button>("NavMonitor");
            navMonitor.Should().NotBeNull();
            UiDrive.Click(settings, navMonitor!);
            UiShot.Settle(4);
            var page = settings.GetLogicalDescendants().OfType<MonitorSettingsView>().Single();
            var buttons = page.GetLogicalDescendants().OfType<Button>().ToList();
            buttons.Count(b => b.Name == "DisplayToggleButton").Should().Be(1);
        }
        finally
        {
            settings?.Close();
            main.Close();
            UiShot.Pump();
        }
    }
}
