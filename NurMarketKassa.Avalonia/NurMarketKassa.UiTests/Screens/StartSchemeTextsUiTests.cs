using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-11 (схема «Старт», хвост 6): «Операции» → оплата долга — подпункт «В программе владельца» на «Старте» убран (программы владельца там нет); на «Стандарте» остаётся.
/// Временные данные, эталоны не трогаются.</summary>
[Collection("UiScenarios")]
public sealed class StartSchemeTextsUiTests : IDisposable
{
    private static readonly PropertyInfo LastCompanyProp = typeof(CompanyInfoService).GetProperty(nameof(CompanyInfoService.LastCompany))!;
    private readonly object? _company = LastCompanyProp.GetValue(null);
    private readonly IDisposable _plan = SavedPlan.Keep(); // 2026-12-27 (Б1): имя, код и ключ компании тарифа и ключ данных ПК

    public StartSchemeTextsUiTests()
    {
        TestHost.Ensure();
        LastCompanyProp.SetValue(null, null);
    }

    public void Dispose()
    {
        LastCompanyProp.SetValue(null, _company);
        _plan.Dispose();
    }

    private static List<TextBlock> OwnerSubtitles(DebtPaymentSettingsCard card) =>
        card.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Text == "В программе владельца" || t.Text == "Ээсинин программасында").ToList();

    [AvaloniaFact]
    public async Task DebtPaymentCard_Start_HasNoOwnerAppSubsection()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SavedPlan.Set("Старт"); // 2026-12-27 (Б1): сохранённый тариф — имя, код и ключ этой компании
        var card = new DebtPaymentSettingsCard();
        var subs = OwnerSubtitles(card);
        subs.Should().ContainSingle();
        subs[0].IsVisible.Should().BeFalse("программы владельца на «Старте» нет — подпункт убран");
        card.GetLogicalDescendants().OfType<CheckBox>().Count(c => !c.IsVisible).Should().Be(2, "и два его переключателя");
    }

    [AvaloniaFact]
    public async Task DebtPaymentCard_Standard_KeepsOwnerAppSubsection()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SavedPlan.Set("Стандарт");
        var card = new DebtPaymentSettingsCard();
        OwnerSubtitles(card).Single().IsVisible.Should().BeTrue();
        card.GetLogicalDescendants().OfType<CheckBox>().Should().OnlyContain(c => c.IsVisible);
    }
}
