using System.Text.RegularExpressions;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-10 (решение владельца 21.11, подтверждено 10.12: «касса показывает только серверные цены»): вшитых сумм 1500 / 400 сом в кассе нет.
/// Цена пакета и старого платного дополнения — только из каталога сервера (public/tariffs → packs[]); сервер цену не прислал — «Цена — у менеджера», числа нет.
/// Цена в доступ и списания не входит: проверяем и это (доступ решают ключ, функция компании и тариф, а не каталог цен).</summary>
[Collection("ServerAddonsStatic")]
public sealed class ServerOnlyPackPriceTests : IDisposable
{
    private readonly TariffCatalog? _previousCatalog = TariffApi.CachedCatalog;
    private readonly AppLanguage _previousLanguage = UserPreferences.Instance.Language;

    public ServerOnlyPackPriceTests()
    {
        UserPreferences.Instance.Language = AppLanguage.Russian;
        TariffApi.SetCatalogForTests(null);
    }

    public void Dispose()
    {
        TariffApi.SetCatalogForTests(_previousCatalog);
        UserPreferences.Instance.Language = _previousLanguage;
    }

    private static TariffCatalog Catalog(params (string Code, decimal Once, decimal Monthly)[] packs) =>
        new([], packs.Select(p => new TariffPack(p.Code, p.Code, null, p.Once, p.Monthly, ["standard"])).ToList());

    [Theory]
    [InlineData("loyalty")]
    [InlineData("timesheet")]
    [InlineData("analytics")]
    [InlineData("pricetag")]
    [InlineData("bulktag")]
    [InlineData("labeleditor")]
    [InlineData("export")]
    [InlineData("telegram")]
    [InlineData("shiftstats")]
    [InlineData("ai")]
    public void Without_server_price_there_is_no_number(string slug)
    {
        TariffGate.ServerPackPrice(slug).Should().BeNull();
        TariffGate.PackPriceText(slug).Should().BeEmpty();
        foreach (var label in new[] { TariffGate.ActivateLabelFor(slug), TariffGate.PackPriceLabelFor(slug) })
        {
            label.Should().Contain("цена у менеджера");
            label.Should().NotMatchRegex(@"\d", "вшитых сумм нет");
        }
    }

    [Fact]
    public void Catalog_without_prices_is_the_same_as_no_catalog()
    {
        TariffApi.SetCatalogForTests(Catalog(("analytics_export", 0m, 0m)));
        TariffGate.ServerPackPrice("export").Should().BeNull();
        TariffGate.PackPriceLabelFor("export").Should().Contain("цена у менеджера");
    }

    [Fact]
    public void Server_price_is_taken_from_the_catalog_by_pack_code()
    {
        TariffApi.SetCatalogForTests(Catalog(("analytics_export", 2100m, 350m), ("telegram_bot", 0m, 500m), ("shift_analytics", 900m, 0m), ("sales_analytics", 1100m, 150m), ("ai", 700m, 90m)));

        TariffGate.PackPriceText("export").Should().Be("2100 сом + 350 сом/мес");
        TariffGate.PackPriceText("telegram").Should().Be("500 сом/мес");
        TariffGate.PackPriceText("shiftstats").Should().Be("900 сом");
        TariffGate.PackPriceText("salesanalytics").Should().Be("1100 сом + 150 сом/мес");
        TariffGate.PackPriceText("ai").Should().Be("700 сом + 90 сом/мес");
        TariffGate.PackPriceLabelFor("export").Should().EndWith("2100 сом + 350 сом/мес");
        TariffGate.PackPriceLabelFor("ai").Should().EndWith("700 сом + 90 сом/мес");
        TariffGate.PackPriceText("clients").Should().BeEmpty("пакета clients в каталоге нет — цену не выдумываем");
    }

    [Fact]
    public void Price_does_not_take_part_in_access()
    {
        var prefs = UserPreferences.Instance;
        var before = TariffGate.CanUseAnalyticsExport;
        TariffApi.SetCatalogForTests(Catalog(("analytics_export", 2100m, 350m)));
        TariffGate.CanUseAnalyticsExport.Should().Be(before, "каталог цен доступ не открывает и не закрывает");
        TariffApi.SetCatalogForTests(null);
        TariffGate.CanUseAnalyticsExport.Should().Be(before);
        prefs.UnlockedPacks.Should().NotBeNull();
    }

    [Fact]
    public void Ask_the_manager_phrase_is_on_all_five_languages()
    {
        var seen = new HashSet<string>();
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UserPreferences.Instance.Language = lang;
            TariffGate.PriceAskManager.Should().NotBeNullOrWhiteSpace();
            TariffGate.ActivateLabelFor("loyalty").Should().NotMatchRegex(@"\d");
            TariffGate.PackPriceLabelFor("loyalty").Should().NotMatchRegex(@"\d");
            seen.Add(TariffGate.PriceAskManager);
        }
        seen.Should().HaveCount(5, "по надписи на каждый язык");
    }

    /// <summary>Страховка от возврата вшитых цен: в Маркетплейсе, окнах покупки и тарифе нет ни констант 1500/400, ни «1500 сом» в подписях.</summary>
    [Fact]
    public void Sources_have_no_hardcoded_marketplace_prices()
    {
        var root = RepoRoot();
        var app = Path.Combine(root, "NurMarketKassa.Avalonia", "NurMarketKassa.Avalonia");
        var files = new[]
        {
            Path.Combine(app, "Services", "MarketplaceCatalog.cs"),
            Path.Combine(app, "Services", "MarketplaceContent.cs"),
            Path.Combine(app, "Services", "MarketplaceContent.Features.cs"),
            Path.Combine(app, "Services", "MarketplaceContent.Looks.cs"),
            Path.Combine(app, "Views", "Settings", "MarketplaceView.FeatureCards.cs"),
            Path.Combine(app, "Views", "Settings", "MarketplaceView.PackCards.cs"),
            Path.Combine(app, "Views", "Settings", "AccountView.axaml.cs"),
            Path.Combine(app, "Views.axaml", "Dialogs", "BarcodePrintWindow.Shell.cs"),
            Path.Combine(root, "NurMarketKassa.Avalonia", "NurMarketKassa.Infrastructure", "Services", "TariffGate.cs"),
        };
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            text.Should().NotContain("PackActivationFee", file);
            text.Should().NotContain("PackMonthlyFee", file);
            Regex.IsMatch(text, @"new MarketplacePrice\(\s*\d").Should().BeFalse($"{file}: сумма вписана в код");
            Regex.IsMatch(text, @"(?:—|-|\+)\s*1\s?500\s*(?:сом|som|so'm)").Should().BeFalse($"{file}: «1500 сом» в подписи");
        }
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "CLAUDE.md")))
                return dir.FullName;
        throw new InvalidOperationException("Корень репозитория (CLAUDE.md) не найден");
    }
}
