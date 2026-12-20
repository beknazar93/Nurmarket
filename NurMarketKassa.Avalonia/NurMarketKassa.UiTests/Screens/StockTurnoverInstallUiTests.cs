using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-18 (владелец: «Отчёт по ТМЗ» в «Отчётах» программы владельца — только если установил из Маркетплейса): карточка «Отчёт по ТМЗ» — «Установить» (бесплатно),
/// после установки «Открыть отчёт» и «Удалить»; пункт «Отчёт по ТМЗ» в меню «Отчёты» появляется и пропадает сразу, без перезапуска; находится поиском Ctrl+K; по умолчанию функция не установлена.</summary>
[Collection("UiScenarios")]
public sealed class StockTurnoverInstallUiTests : IDisposable
{
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private static readonly BindingFlags Inst = BindingFlags.NonPublic | BindingFlags.Instance;
    private readonly bool _savedInstalled = UserPreferences.Instance.StockTurnoverInstalled;
    private readonly bool _savedIsOwner = AppMode.IsOwner;

    public StockTurnoverInstallUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        UserPreferences.Instance.StockTurnoverInstalled = false;
    }

    public void Dispose()
    {
        UserPreferences.Instance.StockTurnoverInstalled = _savedInstalled;
        IsOwnerProp.SetValue(null, _savedIsOwner);
    }

    private static MarketplaceItem Card() =>
        new LocalMarketplaceCatalogSource(_ => { }).GetItems().Single(i => i.Id == "module:" + MarketplaceFeatureCards.StockTurnover);

    private static Dictionary<string, Button> NavButtons(OwnerShellWindow shell) =>
        (Dictionary<string, Button>)typeof(OwnerShellWindow).GetField("_navButtons", Inst)!.GetValue(shell)!;

    private static async Task LoginOwnerAsync()
    {
        UiFake.Server.Json("POST", "/api/users/auth/login/", 200,
            "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"owner@test.kg\",\"full_name\":\"Тест Владелец\",\"role\":\"owner\",\"can_view_settings\":true}}");
        UiFake.Server.Json("GET", "/api/users/profile/", 200,
            "{\"id\":\"u1\",\"email\":\"owner@test.kg\",\"full_name\":\"Тест Владелец\",\"role\":\"owner\",\"can_view_settings\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("owner@test.kg", "12345678");
    }

    private static void WaitFor(Func<bool> condition, int ms = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < deadline)
            UiShot.Settle(1, 30);
    }

    [Fact]
    public void New_company_and_old_settings_file_have_the_report_not_installed()
    {
        new UserPreferences().StockTurnoverInstalled.Should().BeFalse("у клиентов после обновления ничего не появляется само");
        StockTurnoverFeature.IsInstalled.Should().BeFalse();
    }

    [AvaloniaFact]
    public void Card_offers_free_install_then_open_and_remove()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var commands = new List<string>();
        var before = new LocalMarketplaceCatalogSource(commands.Add).GetItems().Single(i => i.Id == "module:" + MarketplaceFeatureCards.StockTurnover);
        before.Status.Should().Be(MarketplaceStatus.Available, "не установлена");
        before.Primary!.Label.Should().Be("Установить");
        before.Secondary.Should().BeEmpty("удалять пока нечего");
        before.Price.Should().BeNull("бесплатно");
        before.StatusText.Should().Be("Бесплатно"); // 2026-12-18: решение владельца — до установки «Бесплатно», после — «Установлено»
        before.PriceTerms.Should().Contain("Бесплатно").And.Contain("Установить");
        before.IconKey.Should().Be("chart-line", "значок и описание остались");
        before.LongDescription.Length.Should().BeGreaterThan(80);
        before.Primary.Run();
        commands.Should().Equal("feature-install:" + MarketplaceFeatureCards.StockTurnover);

        StockTurnoverFeature.SetInstalled(true);
        commands.Clear();
        var after = new LocalMarketplaceCatalogSource(commands.Add).GetItems().Single(i => i.Id == "module:" + MarketplaceFeatureCards.StockTurnover);
        after.Status.Should().Be(MarketplaceStatus.Installed);
        after.StatusText.Should().Be("Установлено");
        after.Primary!.Label.Should().Be("Открыть отчёт");
        after.Secondary.Should().ContainSingle().Which.Label.Should().Be("Удалить");
        after.Price.Should().BeNull();
        after.Primary.Run();
        after.Secondary[0].Run();
        commands.Should().Equal("open:" + MarketplaceFeatureCards.StockTurnover, "feature-remove:" + MarketplaceFeatureCards.StockTurnover);

        StockTurnoverFeature.SetInstalled(false);
        Card().Primary!.Label.Should().Be("Установить");
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Kyrgyz, "Орнотуу", "Өчүрүү")]
    [InlineData(AppLanguage.English, "Install", "Remove")]
    [InlineData(AppLanguage.Turkish, "Yükle", "Kaldır")]
    [InlineData(AppLanguage.Uzbek, "O'rnatish", "O'chirish")]
    public void Card_buttons_are_translated(AppLanguage lang, string install, string remove)
    {
        UiShot.Setup(UiTheme.Light, lang);
        Card().Primary!.Label.Should().Be(install);
        StockTurnoverFeature.SetInstalled(true);
        Card().Secondary.Single().Label.Should().Be(remove);
    }

    [AvaloniaFact]
    public async Task Marketplace_install_and_remove_commands_switch_the_flag()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginOwnerAsync();
        var window = new MarketplaceWindow();
        try
        {
            window.Show();
            UiShot.Settle(3, 30);
            var view = window.GetVisualDescendants().OfType<MarketplaceView>().First();
            var run = typeof(MarketplaceView).GetMethod("Run", Inst)!;
            run.Invoke(view, ["feature-install:" + MarketplaceFeatureCards.StockTurnover]);
            UserPreferences.Instance.StockTurnoverInstalled.Should().BeTrue("«Установить» ставит функцию");
            run.Invoke(view, ["feature-remove:" + MarketplaceFeatureCards.StockTurnover]);
            UserPreferences.Instance.StockTurnoverInstalled.Should().BeFalse("«Удалить» убирает");
            run.Invoke(view, ["feature-install:esf"]);
            UserPreferences.Instance.StockTurnoverInstalled.Should().BeFalse("чужие функции команда не трогает");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Owner_menu_item_appears_on_install_opens_the_report_and_disappears_on_remove()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, true);
        await LoginOwnerAsync();
        var shell = new OwnerShellWindow { Width = 1360, Height = 800 };
        try
        {
            shell.Show();
            UiShot.Settle(3, 30);
            NavButtons(shell).Should().NotContainKey(StockTurnoverFeature.NavKey, "не установлено — пункта нет");

            // поиск Ctrl+K тоже не находит
            typeof(OwnerShellWindow).GetMethod("FocusNavSearch", Inst)!.Invoke(shell, null);
            var search = shell.FindControl<TextBox>("NavSearchText")!;
            search.Text = "тмз";
            UiShot.Settle(3, 30);
            NavButtons(shell).Should().NotContainKey(StockTurnoverFeature.NavKey);
            search.Text = "";

            // «Установить» — пункт появился без перезапуска
            StockTurnoverFeature.SetInstalled(true);
            WaitFor(() => NavButtons(shell).ContainsKey(StockTurnoverFeature.NavKey));
            NavButtons(shell).Should().ContainKey(StockTurnoverFeature.NavKey, "установлено — пункт «Отчёт по ТМЗ» в «Отчётах»");
            var nav = (IEnumerable<object>)((System.Collections.IEnumerable)typeof(OwnerShellWindow).GetField("_navEntries", Inst)!.GetValue(shell)!).Cast<object>();
            var entry = nav.Single(e => (string)e.GetType().GetProperty("Key")!.GetValue(e)! == StockTurnoverFeature.NavKey);
            entry.GetType().GetProperty("GroupKey")!.GetValue(entry).Should().Be("reports", "пункт лежит в группе «Отчёты»");
            entry.GetType().GetProperty("Title")!.GetValue(entry).Should().Be("Отчёт по ТМЗ");

            // Ctrl+K находит его
            search.Text = "тмз";
            UiShot.Settle(3, 30);
            NavButtons(shell)[StockTurnoverFeature.NavKey].IsEffectivelyVisible.Should().BeTrue("поиск «тмз» находит пункт");
            search.Text = "оборотная ведомость";
            UiShot.Settle(3, 30);
            NavButtons(shell)[StockTurnoverFeature.NavKey].IsEffectivelyVisible.Should().BeTrue("и по привычным словам");
            search.Text = "";

            // нажатие открывает окно отчёта в программе владельца
            NavButtons(shell)[StockTurnoverFeature.NavKey].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => ActiveWindow(shell) is StockTurnoverWindow);
            ActiveWindow(shell).Should().BeOfType<StockTurnoverWindow>("пункт открывает «Отчёт по ТМЗ»");

            // «Удалить» — пункт пропал
            StockTurnoverFeature.SetInstalled(false);
            WaitFor(() => !NavButtons(shell).ContainsKey(StockTurnoverFeature.NavKey));
            NavButtons(shell).Should().NotContainKey(StockTurnoverFeature.NavKey, "удалено — пункт пропал без перезапуска");
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    private static Window? ActiveWindow(OwnerShellWindow shell)
    {
        var section = typeof(OwnerShellWindow).GetField("_activeSection", Inst)!.GetValue(shell);
        return section?.GetType().GetProperty("Window")?.GetValue(section) as Window ?? section?.GetType().GetField("Window")?.GetValue(section) as Window;
    }

    [AvaloniaFact]
    public async Task Section_can_be_hidden_in_menu_sections()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, true);
        await LoginOwnerAsync();
        SectionVisibility.Catalog.Select(c => c.Key).Should().Contain(StockTurnoverFeature.NavKey, "пункт можно скрыть в «Разделах меню»");
    }
}
