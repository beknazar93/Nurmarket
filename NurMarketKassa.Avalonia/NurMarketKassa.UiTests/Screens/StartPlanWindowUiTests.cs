using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-13 (аудит 12.12, «Старт» глазами клиента): экран «Ваш тариф «Старт»: что входит и что можно подключить» (StartPlanWindow):
/// на 1024×600 и 1366×768, обычная и сенсорная тема, 5 языков — окно вписывается в экран, поля и подписи не налезают, текст не обрезан; кнопки «Подключить» / «Написать в поддержку» / «Перейти на «Стандарт»»
/// выбирают нужное действие; кассиру — «Обратитесь к владельцу» и ни одной кнопки действия. Временные данные, эталоны не создаются.</summary>
[Collection("UiScenarios")]
public sealed class StartPlanWindowUiTests : IDisposable
{
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;
    private readonly CompanyDto? _company = CompanyInfoService.LastCompany;
    private readonly string? _plan = UserPreferences.Instance.LastKnownPlanName;
    private readonly TariffCatalog? _catalog = TariffApi.CachedCatalog;
    private readonly Action<string> _openMarketplace = PaidToolGate.OpenMarketplace;
    private readonly Action<Window?, string, string> _support = StartPlanWindow.SupportAction;
    private readonly Action<Window?> _standard = StartPlanWindow.StandardAction;

    public StartPlanWindowUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        FuncModules.Reset();
        TariffApi.SetCatalogForTests(_catalog);
        LastCompany.SetValue(null, _company);
        UserPreferences.Instance.LastKnownPlanName = _plan;
        ServerCapabilities.SetPlanForTests(null);
        PaidToolGate.OpenMarketplace = _openMarketplace;
        StartPlanWindow.SupportAction = _support;
        StartPlanWindow.StandardAction = _standard;
    }

    /// <summary>Сервер прислал часть модулей с ценой; «Операции» (operations_pro) и другие — нет (плитки нет). Каталог тарифов с «Стандартом».</summary>
    private static void Server()
    {
        UserPreferences.Instance.LastKnownPlanName = "Старт";
        LastCompany.SetValue(null, new CompanyDto { Id = "c-start-plan-ui", SubscriptionPlanName = "Старт", Features = new List<string>() });
        var json = "{\"plan\":\"start\",\"items\":[" + string.Join(",", new[] { "stock_pro", "kassa_plus", "analytics_pro", "labels_scales" }.Select(i =>
            "{\"id\":\"" + i + "\",\"enabled\":false,\"source\":\"off\",\"free_on_plan\":false,\"monthly\":\"200.00\"}")) + "]}";
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(doc.RootElement.Clone()));
        TariffApi.SetCatalogForTests(new TariffCatalog(new[] { new TariffPlan("standard", "Стандарт", 3600m, null) }, Array.Empty<TariffPack>()));
    }

    public static IEnumerable<object[]> Matrix() =>
        from s in new[] { new UiSize(1024, 600), new UiSize(1366, 768) }
        from v in new (UiTheme Theme, AppLanguage Lang)[]
        {
            (UiTheme.Light, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Kyrgyz), (UiTheme.Touch, AppLanguage.Uzbek),
            (UiTheme.Light, AppLanguage.English), (UiTheme.Light, AppLanguage.Turkish),
        }
        select new object[] { s.Width, s.Height, v.Theme, v.Lang };

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Owner_Window_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        Server();
        await NewWindowCheck.Check(() => new StartPlanWindow(mayConnect: true), "start-plan-owner", theme, lang, new UiSize(w, h));
    }

    [AvaloniaTheory]
    [InlineData(1024, 600, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1024, 600, UiTheme.Touch, AppLanguage.Uzbek)]
    [InlineData(1366, 768, UiTheme.Light, AppLanguage.Kyrgyz)]
    public async Task Cashier_Window_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        Server();
        await NewWindowCheck.Check(() => new StartPlanWindow(mayConnect: false), "start-plan-cashier", theme, lang, new UiSize(w, h));
    }

    private static async Task<StartPlanWindow> ShowAsync(bool mayConnect)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Server();
        var window = new StartPlanWindow(mayConnect);
        using var _ = UiShot.Render(window, new UiSize(1366, 768));
        UiShot.Settle(4);
        return window;
    }

    [AvaloniaFact]
    public async Task Owner_SeesThreeBlocks_WithServerPricesAndStandardPrice()
    {
        var w = await ShowAsync(mayConnect: true);
        var all = UiDrive.AllText(w);
        all.Should().Contain("Входит бесплатно").And.Contain("Подключается в Маркетплейсе").And.Contain("Перейти на «Стандарт»");
        all.Should().Contain("Одни весы").And.Contain("списание").And.Contain("до 3");
        all.Should().Contain("+200 сом/мес", "цена модуля — с сервера");
        all.Should().Contain("Платно — цена уточняется", "модуль, которого сервер не прислал, — без выдуманной цены");
        all.Should().Contain("3600 сом/мес", "цена «Стандарта» — из каталога тарифов");
        all.Should().NotContain("Доп. функции").And.NotContain("по старым условиям");
        w.OfferButtons.Should().NotBeEmpty();
        w.StandardButton.Should().NotBeNull();
    }

    [AvaloniaFact]
    public async Task Connect_Button_ChoosesTheTile_AndSupportButtonIsUsedWhereThereIsNoTile()
    {
        var w = await ShowAsync(mayConnect: true);
        var overview = StartPlanOverview.Offers();
        var withTile = overview.Select((o, i) => (o, i)).First(x => x.o.TileId is not null && !x.o.Connected);
        var withoutTile = overview.Select((o, i) => (o, i)).First(x => x.o.TileId is null);
        UiDrive.TextOf(w.OfferButtons[withTile.i]).Should().Be("Подключить");
        UiDrive.TextOf(w.OfferButtons[withoutTile.i]).Should().Be("Написать в поддержку", "плитки нет — подключает NurCRM через поддержку");

        w.OfferButtons[withTile.i].BringIntoView(); // 2026-12-13: «входит бесплатно (пока)» удлинил верх списка — первая кнопка ниже края прокрутки, как её пролистал бы человек
        UiShot.Settle(3);
        UiDrive.Click(w, w.OfferButtons[withTile.i]);
        w.Chosen.Kind.Should().Be(StartPlanWindow.Kind.Connect);
        w.Chosen.TileId.Should().Be(withTile.o.TileId);

        string? opened = null;
        PaidToolGate.OpenMarketplace = tile => opened = tile;
        StartPlanWindow.Act(w.Chosen, null);
        opened.Should().Be(withTile.o.TileId, "кнопка ведёт на плитку этой функции");

        var w2 = await ShowAsync(mayConnect: true);
        w2.OfferButtons[withoutTile.i].BringIntoView(); // кнопка внизу списка — за краем прокрутки, как её пролистал бы человек
        UiShot.Settle(3);
        UiDrive.Click(w2, w2.OfferButtons[withoutTile.i]);
        w2.Chosen.Kind.Should().Be(StartPlanWindow.Kind.Support);
        (string Name, string Text)? support = null;
        StartPlanWindow.SupportAction = (_, name, text) => support = (name, text);
        StartPlanWindow.Act(w2.Chosen, null);
        support.Should().NotBeNull();
        support!.Value.Text.Should().Contain("Хочу подключить");
    }

    [AvaloniaFact]
    public async Task GoStandard_Button_OpensTheSubscriptionWindow()
    {
        var w = await ShowAsync(mayConnect: true);
        UiDrive.Click(w, w.StandardButton!);
        w.Chosen.Kind.Should().Be(StartPlanWindow.Kind.Standard);
        var opened = false;
        StartPlanWindow.StandardAction = _ => opened = true;
        StartPlanWindow.Act(w.Chosen, null);
        opened.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Cashier_SeesAskOwner_AndNoActionButtons()
    {
        var w = await ShowAsync(mayConnect: false);
        w.OfferButtons.Should().BeEmpty("кассир подключать не вправе");
        w.StandardButton.Should().BeNull();
        UiDrive.Find<TextBlock>(w, "StartPlanAskOwnerText").Text.Should().Be("Обратитесь к владельцу.");
        var all = UiDrive.AllText(w);
        all.Should().NotContain("Подключить").And.NotContain("Написать в поддержку").And.NotContain("Перейти на «Стандарт»");
        all.Should().Contain("Входит бесплатно").And.Contain("+200 сом/мес", "кассир видит, что есть и сколько стоит");
        w.CloseButton.Should().NotBeNull();
    }

    [AvaloniaFact]
    public async Task TariffStrip_OnStart_HasTheLink_OnStandard_DoesNot()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Server();
        ServerCapabilities.SetPlanForTests(new PlanInfo("start", "Старт", new Dictionary<string, string>(), new Dictionary<string, string>(), null, new PlanLimits(null, null, null), null, null));
        var strip = new NurMarketKassa.AvaloniaHost.Views.Settings.TariffStrip(new TariffBuilderUiTests.BuilderTariffApi());
        UiShot.Settle(2);
        strip.StartInfoButton.IsVisible.Should().BeTrue("на «Старте» под названием тарифа — переход к экрану «что входит»");
        UiDrive.TextOf(strip.StartInfoButton).Should().Contain("Старт");

        ServerCapabilities.SetPlanForTests(new PlanInfo("standard", "Стандарт", new Dictionary<string, string>(), new Dictionary<string, string>(), null, new PlanLimits(null, null, null), null, null));
        UserPreferences.Instance.LastKnownPlanName = "Стандарт";
        LastCompany.SetValue(null, new CompanyDto { Id = "c-start-plan-ui", SubscriptionPlanName = "Стандарт", Features = new List<string>() });
        var strip2 = new NurMarketKassa.AvaloniaHost.Views.Settings.TariffStrip(new TariffBuilderUiTests.BuilderTariffApi());
        strip2.StartInfoButton.IsVisible.Should().BeFalse("на «Стандарте» ссылки нет");
    }
}
