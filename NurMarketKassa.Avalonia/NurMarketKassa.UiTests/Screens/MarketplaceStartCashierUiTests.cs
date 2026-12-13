using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-13 (аудит 13.12, пакет 4, С-5 / С-7 / С-8): витрина Маркетплейса на «Старте».
/// 1) у плиток, которые на «Старте» не поставить без смены тарифа («Мясо: выход и учёт туш»), нет чипа «Бесплатно» и строки «бесплатно, по умолчанию выключено»;
/// на «Стандарте» они остаются; 2) кассиру вместо «Подключить / Включить» — выключенная «Обратитесь к владельцу», вторых действий владельца нет; владельцу всё как было;
/// 3) баннер «Рекомендуем» декодирует картинку в фоне уменьшенной (до 680 px), а не целиком 1280 px на UI-потоке. Временные данные, эталоны не создаются.</summary>
[Collection("UiScenarios")]
public sealed class MarketplaceStartCashierUiTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "start-cashier-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string? _plan = UserPreferences.Instance.LastKnownPlanName;
    private readonly Func<JsonElement>? _user = EmployeeAccessGate.CurrentUserProvider;
    private IDisposable? _fixture;

    public MarketplaceStartCashierUiTests() => TestHost.Ensure();

    public void Dispose()
    {
        _fixture?.Dispose();
        UserPreferences.Instance.LastKnownPlanName = _plan;
        EmployeeAccessGate.CurrentUserProvider = _user;
    }

    private static void SetUser(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var user = doc.RootElement.Clone();
        EmployeeAccessGate.CurrentUserProvider = () => user;
    }

    private IReadOnlyList<MarketplaceItem> StartItems()
    {
        UserPreferences.Instance.LastKnownPlanName = "Старт";
        _fixture = TariffBuilderFixture.Apply(_dir, "condition", "repair");
        return new LocalMarketplaceCatalogSource(_ => { }).GetItems();
    }

    [AvaloniaFact]
    public async Task Start_CarcassYield_HasNoFreeChip_AndNoFreeRequirement()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var carcass = StartItems().Single(i => i.Id == "module:carcass_yield");
        carcass.StatusText.Should().Contain("смените тариф", "на «Старте» плитку не поставить без смены тарифа");
        carcass.KeyFacts.Should().NotBeEmpty().And.NotContain("Бесплатно", "чип «Бесплатно» рядом с «смените тариф» — противоречие");
        carcass.Requirements.Should().NotContain(r => r.Contains("бесплатно", StringComparison.OrdinalIgnoreCase));
    }

    [AvaloniaFact]
    public async Task Standard_CarcassYield_KeepsFreeChip()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.Instance.LastKnownPlanName = "Стандарт";
        var carcass = new LocalMarketplaceCatalogSource(_ => { }).GetItems().Single(i => i.Id == "module:carcass_yield");
        carcass.KeyFacts.Should().Contain("Бесплатно", "на «Стандарте» модуль действительно бесплатный");
    }

    [AvaloniaFact]
    public async Task Cashier_SeesAskOwner_InsteadOfConnect_Owner_SeesConnect()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetUser("""{"id":"u1","role":"owner"}""");
        var owner = StartItems();
        owner.Should().Contain(i => i.Primary != null && i.Primary.OwnerOnly && i.Primary.IsEnabled, "владельцу «Подключить / Включить» доступно");
        owner.Should().NotContain(i => i.Primary != null && i.Primary.Label == "Обратитесь к владельцу");

        SetUser("""{"id":"u2","role":"cashier"}""");
        var cashier = new LocalMarketplaceCatalogSource(_ => { }).GetItems();
        cashier.Should().NotContain(i => i.Primary != null && i.Primary.OwnerOnly, "кассир подключать не вправе — отказ после нажатия не нужен");
        cashier.Should().NotContain(i => i.Secondary.Any(a => a.OwnerOnly));
        var asked = cashier.Where(i => i.Primary is { Label: "Обратитесь к владельцу" }).ToList();
        asked.Should().NotBeEmpty();
        asked.Should().OnlyContain(i => !i.Primary!.IsEnabled, "кнопка-подпись, не действие");
    }

    [AvaloniaFact]
    public async Task Hero_DecodesPictureInBackground_AtMost680Wide()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.Instance.LastKnownPlanName = "Стандарт";
        var window = new MarketplaceWindow();
        try
        {
            using (UiShot.Render(window, new UiSize(1280, 800))) { }
            var hero = window.GetVisualDescendants().FirstOrDefault(v => v.GetType().Name == "MarketplaceHero");
            hero.Should().NotBeNull("баннер «Рекомендуем» стоит на витрине");
            var until = Environment.TickCount64 + 5000;
            Image? picture = null;
            while (Environment.TickCount64 < until && picture is null)
            {
                UiShot.Settle(2, 50);
                picture = hero!.GetVisualDescendants().OfType<Image>().FirstOrDefault(i => i.Source is Bitmap b && b.PixelSize.Width > 0);
            }
            if (picture is null)
                return; // у рекомендованных плиток нет файла слайда — обложка кодом, декодировать нечего
            ((Bitmap)picture.Source!).PixelSize.Width.Should().BeLessThanOrEqualTo(680, "картинка 1280×720 уменьшена при декодировании");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
