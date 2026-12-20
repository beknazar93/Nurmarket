using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-20 (владелец: «модуль мяса пока пусть локально делает и пусть проверяет сама»): пока сервер не знает meat_counter, карточка «Мясной отдел» —
/// «Установить» (бесплатно, на этом ПК), после установки модуль включён сразу, есть «Открыть «Наборы»» и «Удалить»; по умолчанию не установлен.</summary>
[Collection("UiScenarios")]
public sealed class MeatCounterLocalInstallUiTests : IDisposable
{
    private readonly bool _saved = UserPreferences.Instance.MeatCounterInstalled;

    public MeatCounterLocalInstallUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        MeatCounterFeature.ResetForTests();
        UserPreferences.Instance.MeatCounterInstalled = false;
    }

    public void Dispose()
    {
        UserPreferences.Instance.MeatCounterInstalled = _saved;
        MeatCounterFeature.ResetForTests();
    }

    private static MarketplaceItem Card(Action<string>? run = null) =>
        new LocalMarketplaceCatalogSource(run ?? (_ => { })).GetItems().Single(i => i.Id == "module:" + MarketplaceFeatureCards.MeatCounter);

    [Fact]
    public void Old_settings_file_has_meat_not_installed()
    {
        new UserPreferences().MeatCounterInstalled.Should().BeFalse("у клиентов после обновления ничего не появляется само");
    }

    [AvaloniaFact]
    public void Card_installs_locally_then_opens_and_removes()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        MeatCounterFeature.ServerKnowsModule.Should().BeFalse("сервер модуль пока не знает");
        MeatCounterFeature.IsAvailable.Should().BeFalse("не установлен — ничего нового не видно");

        var commands = new List<string>();
        var before = Card(commands.Add);
        before.Status.Should().Be(MarketplaceStatus.Available);
        before.StatusText.Should().Be("Бесплатно");
        before.PriceUnknown.Should().BeFalse("не «Цена уточняется»");
        before.Price.Should().BeNull();
        before.Primary!.Label.Should().Be("Установить");
        before.Secondary.Should().BeEmpty();
        before.PriceTerms.Should().Contain("Установить");
        before.Primary.Run();
        commands.Should().Equal("feature-install:" + MarketplaceFeatureCards.MeatCounter);

        MeatCounterFeature.SetInstalled(true);
        MeatCounterFeature.IsAvailable.Should().BeTrue("установлен — модуль включён сразу, без перезапуска");
        commands.Clear();
        var after = Card(commands.Add);
        after.Status.Should().Be(MarketplaceStatus.Installed);
        after.StatusText.Should().Be("Установлено");
        after.Primary!.Label.Should().Be("Открыть «Наборы»");
        after.Secondary.Should().ContainSingle().Which.Label.Should().Be("Удалить");
        after.Secondary[0].Run();
        commands.Should().Equal("feature-remove:" + MarketplaceFeatureCards.MeatCounter);

        MeatCounterFeature.SetInstalled(false);
        MeatCounterFeature.IsAvailable.Should().BeFalse("удалили — выключен сразу");
        Card().Primary!.Label.Should().Be("Установить");
    }
}
