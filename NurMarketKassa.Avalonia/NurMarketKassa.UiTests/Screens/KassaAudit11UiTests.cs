using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-24 (независимый аудит кассы №11): кнопка «Оплатить» в телефонной раскладке крупнее и растёт с сенсорной темой (Д-1/Д-2);
/// плашка «Вход истекает» с кнопкой «Войти заново» (Д-3); раскладка оплаты долга в decimal (Б-3).</summary>
[Collection("UiScenarios")]
public sealed class KassaAudit11UiTests
{
    public KassaAudit11UiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    [Fact]
    public void PayPhoneSizes_GrowWithTouchTheme()
    {
        AccentThemeService.PayPhoneSizes(36, 14).Should().Be((52d, 13d, 18d), "обычные темы: 52 / 13 / 18 (было 44 / 12 / 15)");
        AccentThemeService.PayPhoneSizes(52, 16).Should().Be((60d, 15d, 20d), "«Сенсорная»: выше и крупнее");
        AccentThemeService.PayPhoneSizes(32, 13).Height.Should().BeGreaterThanOrEqualTo(52, "и в плотной теме не меньше 52");
    }

    [Fact]
    public void DebtAllocation_Decimal_ExactCents()
    {
        var flow = typeof(AccentThemeService).Assembly.GetType("NurMarketKassa.AvaloniaHost.Services.DebtPaymentFlow")!;
        var allocate = flow.GetMethod("AllocateMoney", BindingFlags.Public | BindingFlags.Static)!;
        var rows = new[]
        {
            new DebtSaleRow { Id = "a", Amount = 100.10, CreatedAt = DateTimeOffset.Now.AddDays(-2) },
            new DebtSaleRow { Id = "b", Amount = 0.20, CreatedAt = DateTimeOffset.Now.AddDays(-1) },
            new DebtSaleRow { Id = "c", Amount = 50, CreatedAt = DateTimeOffset.Now },
        };
        var parts = ((System.Collections.IEnumerable)allocate.Invoke(null, [rows, 100.30m])!).Cast<object>()
            .Select(p => ((ValueTuple<DebtSaleRow, decimal, bool>)p)).ToList();
        parts.Select(p => p.Item2).Should().Equal(100.10m, 0.20m);
        parts.Should().OnlyContain(p => p.Item3, "оба чека закрыты полностью — без допуска 0,005");
    }

    [AvaloniaFact]
    public async Task PortraitPhone_PayButton_TallerOnTouch_LoginBarHasButton()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Touch, AppLanguage.Russian);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        var main = TestHost.Services.GetRequiredService<MainWindow>();
        UiRobot.Reset(main);
        using var guard = UiRobot.Guard();
        var apply = typeof(MainWindow).GetMethod("ApplyPortraitLayout", BindingFlags.NonPublic | BindingFlags.Instance)!;
        try
        {
            using (UiShot.Render(main, new UiSize(600, 960))) { }
            main.Activate();
            main.Width = 600;
            main.Height = 960;
            UiShot.Settle(6, 40);
            apply.Invoke(main, null);
            UiShot.Settle(6, 40);
            var pay = main.FindControl<Button>("PhonePayButton")!;
            pay.MinHeight.Should().BeGreaterThanOrEqualTo(60, "«Сенсорная» тема: кнопка оплаты телефона растёт вместе с темой");

            var bar = main.FindControl<Border>("LoginExpiryBar")!;
            bar.Should().NotBeNull();
            var button = main.FindControl<Button>("LoginExpiryReloginButton")!;
            button.Content.Should().Be(RefreshExpiryWatcher.PromptSignInText());
        }
        finally
        {
            main.Width = 1280;
            main.Height = 800;
            UiShot.Settle(6, 40);
            apply.Invoke(main, null);
            UiRobot.CloseAll();
            UiRobot.Main = null;
            main.Hide(); // не Close: после него тестовый хост Headless зависает
            UiShot.Pump();
        }
    }
}
