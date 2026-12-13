using System.Reflection;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-11 (владелец про «Своё»: «абонплата 500 сом начинается, остальное собирается вручную, после сборки образуется абонплата»): окно «Тариф «Своё»» показывает основу с сервера
/// и итог «основа + выбранные функции» сразу после галочки; нет цены функции — «цена уточняется» и пометка в итоге; нет цены основы — тоже пометка. Плитки Маркетплейса на «Своё»:
/// «+N сом/мес к абонплате», а не «выберите тариф «Своё»». Цены в тестах — только «ответ сервера» (каталог и public/modules), в коде их нет.</summary>
[Collection("UiScenarios")]
public sealed class TariffCustomBuildUiTests : IDisposable
{
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "tariff-custom-build-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly CompanyDto? _company = CompanyInfoService.LastCompany;
    private readonly string? _plan = UserPreferences.Instance.LastKnownPlanName;
    private readonly string? _account = UserPreferences.Instance.LastDataAccountKey;
    private IDisposable? _fixture;

    public TariffCustomBuildUiTests() => TestHost.Ensure();

    public void Dispose()
    {
        _fixture?.Dispose();
        TariffDraft.ResetForTests();
        ServerCapabilities.SetPlanForTests(null);
        FuncModules.SetForTests(null);
        ServerAddons.DirOverride = null;
        ServerAddons.ResetMemory();
        LastCompany.SetValue(null, _company);
        UserPreferences.Instance.LastKnownPlanName = _plan;
        UserPreferences.Instance.LastDataAccountKey = _account;
    }

    /// <summary>Заглушка сервера: каталог с ценой базы «Своё» (или без неё), расчёт нулевой — проверяется мгновенный итог окна, а не расчёт сервера.</summary>
    private sealed class CustomBaseApi(decimal? customPrice) : ITariffApi
    {
        public Task<TariffCatalog> GetCatalogAsync(CancellationToken ct = default)
        {
            var baseCatalog = TariffBuilderFixture.Catalog(includedInStandard: false);
            var plans = baseCatalog.Plans.Select(p => p.Code == "custom" ? p with { Price = customPrice } : p).ToList();
            return Task.FromResult(new TariffCatalog(plans, baseCatalog.Packs));
        }

        public Task<TariffQuote> QuoteAsync(IReadOnlyList<string> packs, CancellationToken ct = default) => QuoteAsync(packs, null, null, null, "month", ct);

        public Task<TariffQuote> QuoteAsync(IReadOnlyList<string> packs, IReadOnlyList<string>? modules, string? sphere, IReadOnlyList<string>? remove, string period, CancellationToken ct = default) =>
            Task.FromResult(new TariffQuote(0m, 0m, 1300m, new List<TariffQuotePack>(), false, 3600m));

        public Task<TariffOrder> SubmitCustomAsync(IReadOnlyList<string> packs, string idempotencyKey, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private static string Norm(string text) => text.Replace((char)0x00A0, ' ').Replace((char)0x202F, ' ');

    private async Task<TariffCustomWindow> OpenAsync(decimal? customPrice)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        TariffDraft.CanBuildOverride = () => true;
        var window = new TariffCustomWindow(new CustomBaseApi(customPrice), "Старт");
        using (UiShot.Render(window, new UiSize(1366, 768))) { }
        await window.LoadAsync();
        UiShot.Settle(8);
        return window;
    }

    [AvaloniaFact]
    public async Task Dialog_shows_server_base_and_recalculates_total_at_once()
    {
        _fixture = TariffBuilderFixture.Apply(_dir);
        var window = await OpenAsync(500m);

        Norm(window.BaseTitleText).Should().Contain("500 сом/мес").And.Contain("с сервера");
        window.BaseContentsText.Should().Contain("Касса + склад").And.Contain("приёмка");
        Norm(window.BuildLineText).Should().Contain("= 500 сом/мес", "ничего не выбрано — одна основа");
        window.AfterNoteText.Should().BeEmpty("сборки ещё нет");

        window.SetModuleChecked("haggle", true); // 100 сом по public/modules
        Norm(window.BuildLineText).Should().Contain("= 600 сом/мес", "итог пересчитан сразу, без ожидания расчёта сервера");
        window.SetModuleChecked("currencies", true); // 200 сом
        Norm(window.BuildLineText).Should().Contain("500").And.Contain("300").And.Contain("= 800 сом/мес");
        window.AfterNoteText.Should().Contain("станет вашей абонплатой").And.Contain("после оплаты");

        window.SetModuleChecked("haggle", false);
        Norm(window.BuildLineText).Should().Contain("= 700 сом/мес");
    }

    [AvaloniaFact]
    public async Task Module_without_server_price_says_price_is_pending_and_is_left_out_of_total()
    {
        _fixture = TariffBuilderFixture.Apply(_dir);
        using (var doc = JsonDocument.Parse(TariffBuilderFixture.PricesJson().Replace("\"id\":\"haggle\",\"name\":{\"ru\":\"Торг\"},\"group\":\"bazaar\",\"monthly\":\"100.00\"", "\"id\":\"haggle\",\"name\":{\"ru\":\"Торг\"},\"group\":\"bazaar\",\"monthly\":\"0.00\"")))
            PublicModules.SetForTests(PublicModules.Parse(doc.RootElement, out _));
        var window = await OpenAsync(500m);

        window.SetModuleChecked("haggle", true);
        window.SetModuleChecked("currencies", true);
        var line = Norm(window.BuildLineText);
        line.Should().Contain("= 700 сом/мес", "«Торг» без цены в итог не входит").And.Contain("Торг").And.Contain("уточняется");
        Norm(UiDrive.AllText(window)).Should().Contain("цена уточняется", "в строке функции без цены — не «0 сом»");
    }

    [AvaloniaFact]
    public async Task Base_without_server_price_is_marked_and_not_invented()
    {
        _fixture = TariffBuilderFixture.Apply(_dir);
        var window = await OpenAsync(null);

        window.BaseTitleText.Should().Contain("цена уточняется");
        window.SetModuleChecked("haggle", true);
        Norm(window.BuildLineText).Should().Contain("= 100 сом/мес").And.Contain("не получена", "итог только по известному и с пометкой");
    }

    // ───────────── Маркетплейс на «Своё» ─────────────

    [AvaloniaFact]
    public async Task Custom_plan_tiles_say_plus_per_month_to_the_fee_and_never_offer_to_choose_Custom()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        Directory.CreateDirectory(_dir);
        var account = AppPaths.CompanyKey("c-custom-tiles");
        UserPreferences.Instance.LastDataAccountKey = account;
        UserPreferences.Instance.LastKnownPlanName = "Своё";
        LastCompany.SetValue(null, new CompanyDto { Id = "c-custom-tiles", SubscriptionPlanName = "Своё", Features = new List<string>() });
        ServerCapabilities.SetPlanForTests(new PlanInfo("custom", "Своё", new Dictionary<string, string>(), new Dictionary<string, string>(), null, new PlanLimits(null, null, null), null, null));
        ServerAddons.DirOverride = _dir;
        ServerAddons.ResetMemory();
        File.WriteAllText(Path.Combine(_dir, "server-addons.json"),
            "{\"v\":1,\"account\":\"" + account + "\",\"loadedAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\",\"items\":[]}");
        ServerAddons.ReloadFromDiskForStand();
        TariffGate.PaidOnlyIfBought.Should().BeTrue("на «Своё» платное открыто только купленное — правила плиток действуют");
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(JsonDocument.Parse(
            "{\"plan\":\"custom\",\"items\":[" + string.Join(",", FuncModuleIds.All.Select(id => "{\"id\":\"" + id + "\",\"enabled\":false,\"source\":\"off\",\"free_on_plan\":false,\"monthly\":\"150.00\"}")) + "]}").RootElement.Clone()));

        var items = new LocalMarketplaceCatalogSource(_ => { }).GetItems();
        var priced = items.Single(i => i.Id == "module:day_summary");
        priced.StatusText.Should().Be("+150 сом/мес к абонплате");

        foreach (var code in new[] { "shop_qr", "client_mailing" })
        {
            var tile = items.Single(i => i.Id == "module:" + code);
            tile.StatusText.Should().NotContain("выберите тариф «Своё»", code).And.Contain("Пока нет в сборке «Своё»", code);
            tile.Note.Should().NotContain("выберите тариф «Своё»", code);
        }
        items.Where(i => i.StatusText is { Length: > 0 }).Select(i => i.StatusText).Should().NotContain(s => s.Contains("выберите тариф «Своё»"));
    }
}
