using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Billing;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels.Main;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-17 (жалоба владельца: «чтобы оплатить, клиент идёт в Настройки → Аккаунт — слишком долго»): «Оплата тарифа» на виду и нажатие на сообщение о сроке ведёт сразу к оплате.
/// Программа владельца: пункт «Оплата тарифа» в группе «Главная» (выше «Маркетплейса»), виден владельцу/админу и БЕЗ признака сервера billing_elqr, кассиру/автономному режиму — нет; строка «Подписка заканчивается через N дн.»
/// в «Требует внимания» открывает оплату по нажатию на всю строку. Касса: плитка «Оплата тарифа» в меню ☰ — владельцу/админу; нажатие на отсчёт в шапке ведёт в оплату, кассиру — «Попросите владельца оплатить тариф».
/// Окно оплаты и подсказка кассиру заменены счётчиками (настоящие окна не открываются).</summary>
[Collection("UiScenarios")]
public sealed class SubscriptionPayEntryUiTests : IDisposable
{
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;
    private readonly NurMarketKassa.Models.CompanyDto? _savedCompany = CompanyInfoService.LastCompany;
    private readonly Func<(bool Autonomous, bool OwnerOrAdmin)> _role = SubscriptionPayment.RoleProvider;
    private readonly Action<Window?> _open = SubscriptionPayment.OpenPaymentWindow;
    private readonly Action<Window?, string> _ask = SubscriptionPayment.ShowAskOwner;
    private readonly bool _savedIsOwner = AppMode.IsOwner;
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;

    private int _opened;
    private string? _askedText;

    public SubscriptionPayEntryUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        SubscriptionPayment.OpenPaymentWindow = _ => _opened++;
        SubscriptionPayment.ShowAskOwner = (_, text) => _askedText = text;
    }

    public void Dispose()
    {
        SubscriptionPayment.RoleProvider = _role;
        SubscriptionPayment.OpenPaymentWindow = _open;
        SubscriptionPayment.ShowAskOwner = _ask;
        LastCompany.SetValue(null, _savedCompany);
        IsOwnerProp.SetValue(null, _savedIsOwner);
    }

    private static string Texts(Control c) => string.Join("\n", c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)));

    private static async Task LoginAsync()
    {
        var api = TestHost.Services.GetRequiredService<NurMarketApiClient>();
        await api.LoginAsync("cashier@test.kg", "12345678");
    }

    [Fact]
    public void Open_OwnerGetsPayment_CashierGetsAsk_AutonomousNothing()
    {
        SubscriptionPayment.RoleProvider = () => (false, true);
        SubscriptionPayment.CanShowEntry().Should().BeTrue();
        SubscriptionPayment.Open(null);
        _opened.Should().Be(1);
        _askedText.Should().BeNull();

        SubscriptionPayment.RoleProvider = () => (false, false);
        SubscriptionPayment.CanShowEntry().Should().BeFalse("кассиру пункта «Оплата тарифа» нет");
        SubscriptionPayment.Open(null);
        _opened.Should().Be(1, "кассиру оплата не открывается");
        _askedText.Should().Be("Попросите владельца оплатить тариф");

        _askedText = null;
        SubscriptionPayment.RoleProvider = () => (true, true);
        SubscriptionPayment.CanShowEntry().Should().BeFalse("автономный режим — сервера нет");
        SubscriptionPayment.Open(null);
        _opened.Should().Be(1);
        _askedText.Should().BeNull();
    }

    private static (Dictionary<string, Button> Buttons, List<(string Key, string? Group)> Entries) NavOf(OwnerShellWindow shell)
    {
        var buttons = (Dictionary<string, Button>)typeof(OwnerShellWindow).GetField("_navButtons", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shell)!;
        var raw = (System.Collections.IEnumerable)typeof(OwnerShellWindow).GetField("_navEntries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shell)!;
        var entries = new List<(string, string?)>();
        foreach (var e in raw)
        {
            var t = e.GetType();
            entries.Add(((string)t.GetProperty("Key")!.GetValue(e)!, (string?)t.GetProperty("GroupKey")!.GetValue(e)));
        }
        return (buttons, entries);
    }

    /// <summary>Программа владельца: «Оплата тарифа» — в группе «Главная» выше «Маркетплейса», видна без признака billing_elqr; клик — оплата; кассиру пункта нет.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OwnerShell_PayEntry_VisibleByRoleWithoutServerFlag(bool ownerOrAdmin)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginAsync();
        IsOwnerProp.SetValue(null, true);
        ServerCapabilities.Has(ServerCapabilities.BillingElqr).Should().BeFalse("в стенде признака billing_elqr нет — пункт всё равно должен быть виден владельцу");
        SubscriptionPayment.RoleProvider = () => (false, ownerOrAdmin);
        var shell = new OwnerShellWindow();
        try
        {
            shell.Show();
            UiShot.Settle(3, 30);
            var (buttons, entries) = NavOf(shell);
            if (!ownerOrAdmin)
            {
                buttons.Should().NotContainKey("subscription", "кассиру/сотруднику «Оплата тарифа» не показывается");
                return;
            }
            buttons.Should().ContainKey("subscription");
            entries.Single(e => e.Key == "subscription").Group.Should().Be("home", "пункт — на виду, в группе «Главная», а не внизу «Управления»");
            entries.FindIndex(e => e.Key == "subscription").Should().BeLessThan(entries.FindIndex(e => e.Key == "marketplace"), "выше «Маркетплейса»");
            Texts(buttons["subscription"]).Should().Contain("Оплата тарифа");
            buttons["subscription"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            _opened.Should().Be(1, "нажатие на пункт сразу открывает оплату тарифа");
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    /// <summary>«Требует внимания»: «Подписка заканчивается через 2 дн.» — нажатие на всю строку открывает оплату; кассиру (роль без прав) — подсказка, а не оплата.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OwnerShell_AttentionRow_ClickOpensPayment_OrAsksOwner(bool ownerOrAdmin)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginAsync();
        IsOwnerProp.SetValue(null, true);
        LastCompany.SetValue(null, new NurMarketKassa.Models.CompanyDto { Id = "fake-company-1", EndDate = DateTimeOffset.Now.AddDays(2).ToString("O"), Features = new List<string>() });
        SubscriptionPayment.RoleProvider = () => (false, ownerOrAdmin);
        var shell = new OwnerShellWindow();
        try
        {
            shell.Show();
            UiShot.Settle(3, 30);
            typeof(OwnerShellWindow).GetMethod("RenderAttention", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(shell, null);
            UiShot.Settle(2, 30);
            var list = shell.FindControl<StackPanel>("AttentionList")!;
            var row = list.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("attnRow") && Texts(b).Contains("Подписка заканчивается"));
            row.Should().NotBeNull("строка о сроке подписки есть в «Требует внимания»");
            Texts(row!).Should().Contain("Оплатить", "на строке — «Оплатить ›», а не «Продлить»");
            row!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (ownerOrAdmin)
            {
                _opened.Should().Be(1, "нажатие на строку сразу открывает оплату тарифа");
                _askedText.Should().BeNull();
            }
            else
            {
                _opened.Should().Be(0);
                _askedText.Should().Be("Попросите владельца оплатить тариф");
            }
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    /// <summary>Касса: плитка «Оплата тарифа» в меню ☰ — только владельцу/админу; нажатие — окно оплаты; нажатие на отсчёт в шапке — то же (кассиру — подсказка).</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Kassa_SideMenu_PayTile_ByRole(bool ownerOrAdmin)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginAsync();
        IsOwnerProp.SetValue(null, false);
        AppMode.OwnerSectionsInKassa = false;
        SubscriptionPayment.RoleProvider = () => (false, ownerOrAdmin);
        var savedLayout = UserPreferences.Instance.MainLayoutMode;
        UserPreferences.Instance.MainLayoutMode = KassaLayouts.Standard;
        var main = TestHost.Services.GetRequiredService<MainWindow>();
        UiRobot.Reset(main);
        using var guard = UiRobot.Guard();
        try
        {
            using (UiShot.Render(main, UiSize.Large)) { }
            main.Activate();
            UiShot.Settle(10, 40);
            var vm = (MainWindowViewModel)main.DataContext!;
            vm.Toolbar.ToggleSideMenuCommand.Execute(null);
            UiShot.Settle(10, 40);
            var menu = main.GetVisualDescendants().OfType<SideMenuView>().FirstOrDefault();
            menu.Should().NotBeNull("меню ☰ собрано");
            var tile = menu!.FindControl<Button>("MiPayment");
            var old = menu.FindControl<Button>("OldPaymentButton");
            tile.Should().NotBeNull("плитка нового вида меню");
            old.Should().NotBeNull("пункт старого вида меню");
            tile!.IsVisible.Should().Be(ownerOrAdmin, "плитка «Оплата тарифа» — только владельцу/админу");
            old!.IsVisible.Should().Be(ownerOrAdmin, "пункт старого вида — тоже");
            if (ownerOrAdmin)
            {
                var active = KassaMenuStyles.Current == KassaMenuStyles.New ? tile : old; // второй вид скрыт — его подписи не собираются в визуальное дерево
                Texts(active).Should().Contain("Оплата тарифа");
                active.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                _opened.Should().Be(1, "нажатие на пункт сразу открывает оплату тарифа");
            }
            vm.CloseSideMenu();
            UiShot.Settle(4, 30);

            // отсчёт в шапке виден только за 3 дня до конца — путь его нажатия (OnSubscriptionBadge_PointerPressed → SubscriptionPayment.Open) проверяем напрямую
            SubscriptionPayment.Open(main);
            if (ownerOrAdmin)
                _opened.Should().Be(2);
            else
            {
                _opened.Should().Be(0);
                _askedText.Should().Be("Попросите владельца оплатить тариф");
            }
        }
        finally
        {
            UserPreferences.Instance.MainLayoutMode = savedLayout;
            UiShot.Pump();
        }
    }
}
