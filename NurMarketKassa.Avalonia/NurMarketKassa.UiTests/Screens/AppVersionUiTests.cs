using Avalonia.Headless.XUnit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-05 (живая проверка): серверу уходило «kassa/1.0.0» — бралась версия сборки Infrastructure. Должна уходить версия программы.</summary>
[Collection("UiScenarios")]
public sealed class AppVersionUiTests
{
    public AppVersionUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    [AvaloniaFact]
    public async Task ClientHeader_CarriesProgramVersion()
    {
        var expected = typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
        expected.Should().NotBe("1.0.0");

        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");

        var sent = UiFake.Server.Server.LogEntries
            .SelectMany(e => e.RequestMessage?.Headers?.Where(h => string.Equals(h.Key, "X-NurMarket-Client", StringComparison.OrdinalIgnoreCase))
                .SelectMany(h => h.Value) ?? Enumerable.Empty<string>())
            .ToList();
        sent.Should().NotBeEmpty();
        sent.Should().OnlyContain(v => v.Split(' ', StringSplitOptions.None)[0].EndsWith("/" + expected, StringComparison.Ordinal));
        AppVersionInfo.CurrentVersion.ToString(3).Should().Be(expected, "эту же версию берут темы Маркетплейса, обращения и проверка обновлений");
    }
}
