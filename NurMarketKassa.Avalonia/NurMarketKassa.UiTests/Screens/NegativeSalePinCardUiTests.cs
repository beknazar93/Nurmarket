using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-26 (аудит владельца): карточка «PIN владельца на продажу в минус кассиром» в «Настройки → Операции» —
/// недоступна, пока выключена «Продажа в минус» (с пояснением); при сбое чтения settings/stock/ переключатель не включается; при удачном чтении — доступен.</summary>
[Collection("UiScenarios")]
public sealed class NegativeSalePinCardUiTests : IDisposable
{
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly bool _savedIsOwner = AppMode.IsOwner;
    private readonly bool _savedSell = UserPreferences.Instance.SellWithoutStock;

    public NegativeSalePinCardUiTests() => TestHost.Ensure();

    public void Dispose()
    {
        IsOwnerProp.SetValue(null, _savedIsOwner);
        UserPreferences.Instance.SellWithoutStock = _savedSell;
        ServerCapabilities.SetFeaturesForTests();
    }

    private static async Task<(CheckBox Pin, TextBlock Status, PosSettingsWindow Window)> OpenAsync(bool sellMinus, int stockStatus, string stockBody)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var s = UiFake.Reset();
        s.Json("GET", "/api/main/settings/stock/", stockStatus, stockBody);
        await Task.Run(() => TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678"));
        IsOwnerProp.SetValue(null, true);
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.NegativeSalePin);
        UserPreferences.Instance.SellWithoutStock = sellMinus;
        var window = TestHost.Services.GetRequiredService<PosSettingsWindow>();
        window.Width = 1024;
        window.Height = 600;
        window.Show();
        UiShot.Settle(6);
        window.SelectNavTab("operations").Should().BeTrue();
        var pin = window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "NegativeSalePinCheck");
        var status = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "NegativeSalePinStatus");
        // ждём ответа заглушки (чтение идёт в фоне)
        var until = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < until && !status.IsVisible && !pin.IsEnabled)
        {
            await Task.Delay(25);
            UiShot.Pump();
        }
        await Task.Delay(100);
        UiShot.Settle(4);
        return (pin, status, window);
    }

    [AvaloniaFact]
    public async Task Pin_Disabled_While_SellIntoMinus_Off()
    {
        var (pin, status, window) = await OpenAsync(false, 200, "{\"negative_sale_pin\":false}");
        try
        {
            window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "NegativeSalePinCard").IsVisible.Should().BeTrue();
            pin.IsEnabled.Should().BeFalse("«Продажа в минус» выключена — PIN не нужен");
            status.IsVisible.Should().BeTrue();
            status.Text.Should().Be(PosSettingsWindow.NegativeSalePinNeedsMinusText());
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Pin_Stays_Disabled_When_Server_Settings_Not_Read()
    {
        var (pin, status, window) = await OpenAsync(true, 500, "{\"detail\":\"boom\"}");
        try
        {
            pin.IsEnabled.Should().BeFalse("настройку не прочитали — значение по памяти могло устареть");
            status.Text.Should().Be(PosSettingsWindow.NegativeSalePinReadFailedText());
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Pin_Enabled_When_Read_And_SellIntoMinus_On()
    {
        var (pin, status, window) = await OpenAsync(true, 200, "{\"negative_sale_pin\":true}");
        try
        {
            pin.IsEnabled.Should().BeTrue();
            pin.IsChecked.Should().BeTrue("значение с сервера");
            status.IsVisible.Should().BeFalse();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
