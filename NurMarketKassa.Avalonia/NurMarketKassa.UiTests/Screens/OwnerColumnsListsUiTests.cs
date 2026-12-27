using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-26 (аудит владельца, п. 8): «Колонки ▾» (общий OwnerColumnsMenu) у «Поставщиков» и «Клиентов» — снятая галочка прячет колонку в шапке,
/// выбор запоминается, «Показать все» возвращает; кнопка помещается на 1024×600 и не налезает на соседей.</summary>
[Collection("UiScenarios")]
public sealed class OwnerColumnsListsUiTests : IDisposable
{
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly bool _savedIsOwner = AppMode.IsOwner;

    public OwnerColumnsListsUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        IsOwnerProp.SetValue(null, _savedIsOwner);
        OwnerColumnPrefs.Reset(SuppliersWindow.SuppliersColumnsKey);
        OwnerColumnPrefs.Reset(ClientsWindow.ClientsColumnsKey);
    }

    private static void ButtonFits(Window w, Button button, string tag)
    {
        button.IsEffectivelyVisible.Should().BeTrue(tag);
        var p = button.TranslatePoint(default, w)!.Value;
        (p.X + button.Bounds.Width).Should().BeLessThanOrEqualTo(w.Bounds.Width + 0.5, "«Колонки ▾» не за краем окна " + tag);
        OverlapProbe.Find(w).Should().BeEmpty("кнопки и поля не налезают " + tag);
    }

    private static StackPanel OpenMenu(Button button)
    {
        var flyout = (Flyout)button.Flyout!;
        flyout.ShowAt(button);
        UiShot.Settle(6);
        return (StackPanel)((ScrollViewer)flyout.Content!).Content!;
    }

    private static TextBlock? HeadCell(Window w, string text) =>
        w.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == text);

    [AvaloniaTheory]
    [InlineData(1024, 600, UiTheme.Touch, AppLanguage.Kyrgyz)]
    [InlineData(1366, 768, UiTheme.Light, AppLanguage.Russian)]
    public async Task Suppliers_Columns_HideAndShowAll(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        OwnerColumnPrefs.ResetForTests();
        IsOwnerProp.SetValue(null, true);
        var window = new SuppliersWindow();
        var tag = $"{w}x{h}-{theme}-{lang}";
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            UiShot.Settle(10, 30);
            var button = window.ColumnsButton!;
            ButtonFits(window, button, tag);
            var phoneTitle = Tr.T("Телефон", "Телефон", "Phone", "Telefon", "Telefon");
            HeadCell(window, phoneTitle)!.IsEffectivelyVisible.Should().BeTrue(tag);

            var panel = OpenMenu(button);
            var boxes = panel.Children.OfType<CheckBox>().ToList();
            boxes.Select(b => (string)b.Tag!).Should().Equal("phone", "next", "last");
            boxes.Single(b => Equals(b.Tag, "phone")).IsChecked = false;
            UiShot.Settle(6);
            HeadCell(window, phoneTitle)!.IsVisible.Should().BeFalse("снятая галочка прячет колонку " + tag);
            OwnerColumnPrefs.ResetForTests();
            OwnerColumnPrefs.IsHidden(SuppliersWindow.SuppliersColumnsKey, "phone").Should().BeTrue("выбор запоминается в файле");

            panel.Children.OfType<Button>().Single(b => b is not CheckBox).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(6);
            HeadCell(window, phoneTitle)!.IsVisible.Should().BeTrue("«Показать все» возвращает колонку");
            ((Flyout)button.Flyout!).Hide();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(1024, 600, UiTheme.Touch, AppLanguage.Kyrgyz)]
    [InlineData(1366, 768, UiTheme.Light, AppLanguage.Russian)]
    public async Task Clients_Columns_HideAndShowAll(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        OwnerColumnPrefs.ResetForTests();
        IsOwnerProp.SetValue(null, true);
        var window = TestHost.Services.GetRequiredService<ClientsWindow>();
        var tag = $"{w}x{h}-{theme}-{lang}";
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            UiShot.Settle(10, 30);
            var button = window.ClientsColumnsButton!;
            button.Should().NotBeNull("в программе владельца есть «Колонки ▾»");
            ButtonFits(window, button, tag);
            var head = window.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "ClientsHeadGrid");
            var phone = head.Children.OfType<TextBlock>().Single(t => Grid.GetColumn(t) == 1);
            phone.IsVisible.Should().BeTrue();

            var panel = OpenMenu(button);
            var boxes = panel.Children.OfType<CheckBox>().ToList();
            boxes.Select(b => (string)b.Tag!).Should().Equal("phone", "bonus", "added");
            boxes.Single(b => Equals(b.Tag, "phone")).IsChecked = false;
            UiShot.Settle(6);
            phone.IsVisible.Should().BeFalse("снятая галочка прячет колонку " + tag);
            head.ColumnDefinitions[1].Width.Value.Should().Be(0, "место отдаётся остальным колонкам");

            panel.Children.OfType<Button>().Single(b => b is not CheckBox).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(6);
            phone.IsVisible.Should().BeTrue("«Показать все» возвращает колонку");
            ((Flyout)button.Flyout!).Hide();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-28: «Старт» без пакета долгов — переключение колонок не возвращает «Долг» и телефон ничем не перекрыт.</summary>
    [AvaloniaFact]
    public async Task Clients_Columns_Start_Without_Debts_Keeps_Debt_Hidden()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        OwnerColumnPrefs.ResetForTests();
        IsOwnerProp.SetValue(null, true);
        var lastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;
        var company = CompanyInfoService.LastCompany;
        var packs = UserPreferences.Instance.UnlockedPacks.ToList();
        ClientsWindow? window = null;
        try
        {
            lastCompany.SetValue(null, new CompanyDto { Id = "fake-company-1", SubscriptionPlanName = "Старт", Features = new List<string>() });
            UserPreferences.Instance.UnlockedPacks.Clear();
            TariffGate.CanUseDebts.Should().BeFalse();
            window = TestHost.Services.GetRequiredService<ClientsWindow>();
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(10, 30);
            var head = window.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "ClientsHeadGrid");
            var debt = head.Children.OfType<TextBlock>().Single(t => Grid.GetColumn(t) == 2);
            var panel = OpenMenu(window.ClientsColumnsButton!);
            var bonus = panel.Children.OfType<CheckBox>().Single(b => Equals(b.Tag, "bonus"));
            bonus.IsChecked = false;
            UiShot.Settle(6);
            bonus.IsChecked = true;
            UiShot.Settle(6);
            debt.IsVisible.Should().BeFalse("без пакета долгов колонки «Долг» нет");
            foreach (var row in window.GetVisualDescendants().OfType<Grid>().Where(g => g.Parent is Button b && b.Classes.Contains("client-row")))
                row.Children.Where(c => Grid.GetColumn(c) == 2).Should().OnlyContain(c => !c.IsVisible, "«—» не налезает на телефон");
            head.ColumnDefinitions[2].Width.Value.Should().BeGreaterThan(0, "телефон растянут и на место долга");
            ((Flyout)window.ClientsColumnsButton!.Flyout!).Hide();
        }
        finally
        {
            window?.Close();
            UiShot.Pump();
            lastCompany.SetValue(null, company);
            UserPreferences.Instance.UnlockedPacks.Clear();
            UserPreferences.Instance.UnlockedPacks.AddRange(packs);
        }
    }

    [AvaloniaFact]
    public async Task Clients_No_Columns_Button_In_Kassa()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, false);
        var window = TestHost.Services.GetRequiredService<ClientsWindow>();
        try
        {
            window.ClientsColumnsButton.Should().BeNull("касса — без изменений");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
