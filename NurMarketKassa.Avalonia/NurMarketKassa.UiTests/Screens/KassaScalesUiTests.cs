using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04 (этап 4 «касса и программа владельца вместе»): весы в кассе на «Старте», «Мини» и «Своё». Не куплено — в кассе ничего нового; куплено или льгота — вкладка, отправка,
/// автоотправка и плитка; настройки из программы владельца — только копией по кнопке: без согласия ничего не перезаписывается, автоотправку копия не включает, папка владельца не меняется;
/// включение автоотправки в кассе спрашивает подтверждение и стоит на паузе, пока на те же весы пишет программа владельца. Папка владельца и список дополнений — временные, сети и весов нет.
/// 2026-12-04 (решение владельца): не купившим — плитка «Весы» с замком и ценой с сервера; вкладка и копия настроек — только владельцу и администратору, автоотправка от роли не зависит.</summary>
[Collection("UiScenarios")]
public sealed class KassaScalesUiTests : IDisposable
{
    private const string CompanyId = "c-kassa-scales";
    private const string OwnerIp = "10.255.7.7";
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private static readonly PropertyInfo LastCompanyProp = typeof(CompanyInfoService).GetProperty(nameof(CompanyInfoService.LastCompany))!;

    private static readonly string[] ScalePrefs =
    [
        "ScaleBrand", "ScaleNetworkIp", "ScaleLanPort", "ScaleLanPassword", "ShtrikhDirectLan", "RongtaDataSource", "RongtaServerPort", "RongtaScaleIp", "RongtaScalePort",
        "TmScaleIp", "TmScalePort", "TmScaleBarcodePrefix", "TmScaleShelfLifeDays", "ShtrikhPcConfig", "ShtrikhPcPassword", "CasScaleConfig", "MassaKScaleIp", "MassaKScalePort",
        "ScaleKeyCount", "ScaleEnabled",
    ];

    private readonly bool _wasOwner = AppMode.IsOwner;
    private readonly bool _wasAutonomous = AppMode.OwnerSectionsInKassa;
    private readonly Func<JsonElement>? _savedUser = EmployeeAccessGate.CurrentUserProvider;
    private readonly TariffCatalog? _savedCatalog = TariffApi.CachedCatalog;
    private readonly object? _savedCompany = LastCompanyProp.GetValue(null);
    private readonly string _savedAccount = UserPreferences.Instance.LastDataAccountKey;
    private readonly string? _savedPlanName = UserPreferences.Instance.LastKnownPlanName;
    private readonly bool _savedKey = UserPreferences.Instance.IsKeyUnlocked("scales");
    private readonly DateTime? _savedGrace = UserPreferences.Instance.ScalesGraceUntil;
    private readonly Func<Window?, ScalesQuestion, Task<bool>> _savedAsk = OwnerScalesCopy.Ask;
    private readonly Dictionary<string, object?> _savedPrefs = ScalePrefs.ToDictionary(n => n, n => Prop(n).GetValue(UserPreferences.Instance));
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-kassa-scales-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly byte[]? _savedList;
    private readonly Action _savedOpenMarketplace = ScalesGate.OpenMarketplace;
    private int _marketplaceOpened; // 2026-12-16: сколько раз «Весы с этикетками» без модуля повели на плитку Маркетплейса

    private static PropertyInfo Prop(string name) => typeof(UserPreferences).GetProperty(name)!;

    private string OwnerDir => Path.Combine(_dir, "owner");
    private static string KassaList => Path.Combine(AppPaths.Roaming, "NurMarketKassa", "label-scales.json");

    public KassaScalesUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        IsOwnerProp.SetValue(null, false);
        AppMode.OwnerSectionsInKassa = false;
        Role("owner");
        TariffApi.SetCatalogForTests(null);
        _savedList = File.Exists(KassaList) ? File.ReadAllBytes(KassaList) : null;
        Directory.CreateDirectory(OwnerDir);
        ServerAddons.DirOverride = _dir;
        ServerAddons.ResetMemory();
        UserPreferences.OwnerDirOverride = OwnerDir;
        UserPreferences.Instance.LastDataAccountKey = AppPaths.CompanyKey(CompanyId);
        UserPreferences.Instance.ScalesUnlocked = false;
        UserPreferences.Instance.ScalesGraceUntil = new DateTime(2020, 1, 1); // «решено: льготы нет»
        TariffGate.ScalesInUseProbe = null;
        ScaleAutoSendService.ResetForTests();
        EmptyKassaScales();
        ScalesGate.OpenMarketplace = () => _marketplaceOpened++; // настоящий Маркетплейс в тестах не открываем
    }

    public void Dispose()
    {
        ScalesGate.OpenMarketplace = _savedOpenMarketplace;
        ScaleAutoSendService.ResetForTests();
        OwnerScalesCopy.Ask = _savedAsk;
        UserPreferences.OwnerDirOverride = null;
        ServerAddons.DirOverride = null;
        ServerAddons.ResetMemory();
        ServerCapabilities.SetPlanForTests(null);
        LastCompanyProp.SetValue(null, _savedCompany);
        UserPreferences.Instance.LastDataAccountKey = _savedAccount;
        UserPreferences.Instance.LastKnownPlanName = _savedPlanName;
        UserPreferences.Instance.ScalesUnlocked = _savedKey;
        UserPreferences.Instance.ScalesGraceUntil = _savedGrace;
        foreach (var (name, value) in _savedPrefs)
            Prop(name).SetValue(UserPreferences.Instance, value);
        TariffGate.TodayOverride = null;
        TariffGate.ScalesInUseProbe = null;
        if (_savedList is null)
            File.Delete(KassaList);
        else
            File.WriteAllBytes(KassaList, _savedList);
        foreach (var backup in Directory.Exists(Path.GetDirectoryName(KassaList)) ? Directory.GetFiles(Path.GetDirectoryName(KassaList)!, LabelScaleStore.BackupPrefix + "*") : [])
            File.Delete(backup);
        LabelScaleStore.ResetMemory();
        IsOwnerProp.SetValue(null, _wasOwner);
        AppMode.OwnerSectionsInKassa = _wasAutonomous;
        EmployeeAccessGate.CurrentUserProvider = _savedUser;
        TariffApi.SetCatalogForTests(_savedCatalog);
        try { Directory.Delete(_dir, true); } catch (IOException) { /* временная папка */ }
    }

    // ── подготовка ───────────────────────────────────────────────────────────

    private static void Role(string role)
    {
        var payload = JsonDocument.Parse("{\"role\":\"" + role + "\",\"email\":\"u@test.kg\"}").RootElement.Clone();
        EmployeeAccessGate.CurrentUserProvider = () => payload;
    }

    private static void SetPlan(string code, string name)
    {
        LastCompanyProp.SetValue(null, new CompanyDto { Id = CompanyId, SubscriptionPlanName = name });
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null, new PlanLimits(null, null, null), null, null));
    }

    private void Addons(bool scalesBought)
    {
        var item = scalesBought ? "kassa-scales" : "kassa-loyalty";
        var json = "{\"v\":1,\"account\":\"" + AppPaths.CompanyKey(CompanyId) + "\",\"loadedAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\",\"items\":[{\"code\":\"" + item + "\",\"active\":true}]}";
        File.WriteAllText(Path.Combine(_dir, "server-addons.json"), json);
        ServerAddons.ReloadFromDiskForStand();
    }

    /// <summary>В кассе весов не настраивали: пустой список, как у новой установки.</summary>
    private static void EmptyKassaScales()
    {
        foreach (var name in new[] { "ScaleNetworkIp", "RongtaScaleIp", "TmScaleIp", "MassaKScaleIp", "ShtrikhPcConfig", "CasScaleConfig" })
            Prop(name).SetValue(UserPreferences.Instance, null);
        UserPreferences.Instance.ScaleBrand = "shtrikh";
        Directory.CreateDirectory(Path.GetDirectoryName(KassaList)!);
        File.WriteAllText(KassaList, """{"activeId":"k1","scales":[{"id":"k1","name":"Весы 1","brand":"shtrikh","autoSend":true,"autoSendByDefault":true}]}""");
        LabelScaleStore.ResetMemory();
    }

    /// <summary>В кассе остались настроенные весы (например, с времён до 29.11) с галочкой автоотправки.</summary>
    private static void ConfiguredKassaScales(string ip = "10.255.1.1", bool inKassa = false)
    {
        File.WriteAllText(KassaList, "{\"activeId\":\"k1\",\"scales\":[{\"id\":\"k1\",\"name\":\"Весы кассы\",\"brand\":\"tm\",\"ip\":\"" + ip + "\",\"port\":4001,\"autoSend\":true,"
                                     + (inKassa ? "\"autoSendInKassa\":true," : "") + "\"pluNumbers\":{\"p1\":3},\"sentPlus\":{\"p1\":{\"plu\":3,\"code\":\"3\",\"name\":\"Сыр\",\"sig\":\"old\"}}}]}");
        UserPreferences.Instance.TmScaleIp = ip;
        UserPreferences.Instance.ScaleBrand = "tm";
        LabelScaleStore.ResetMemory();
    }

    private void OwnerProgram(string companyId = CompanyId, bool autoSend = true, DateTime? grace = null, string extraScales = "")
    {
        var graceJson = grace is { } g ? ",\"ScalesGraceUntil\":\"" + g.ToString("yyyy-MM-dd") + "T00:00:00\"" : "";
        File.WriteAllText(Path.Combine(OwnerDir, "user-settings.json"),
            "{\"LastDataAccountKey\":\"" + AppPaths.CompanyKey(companyId) + "\",\"ScaleBrand\":\"tm\",\"TmScaleIp\":\"" + OwnerIp + "\",\"TmScalePort\":4001,\"TmScaleShelfLifeDays\":7" + graceJson + "}");
        File.WriteAllText(Path.Combine(OwnerDir, "label-scales.json"),
            "{\"activeId\":\"o1\",\"scales\":[{\"id\":\"o1\",\"name\":\"Весы мясного отдела\",\"brand\":\"tm\",\"ip\":\"" + OwnerIp + "\",\"port\":4001,\"categories\":[\"Мясо и полуфабрикаты\",\"Сыры\"],"
            + "\"autoSend\":" + (autoSend ? "true" : "false") + ",\"autoSendAt\":\"2026-12-01T10:00:00\",\"autoSendCount\":4,\"pluNumbers\":{\"p1\":5},\"sentPlus\":{\"p1\":{\"plu\":5,\"code\":\"5\",\"name\":\"Сыр\",\"sig\":\"x\"}}}"
            + extraScales + "]}");
    }

    private string OwnerHashes() => string.Join(";", Directory.GetFiles(OwnerDir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(f => Path.GetFileName(f) + "=" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))) + "@" + File.GetLastWriteTimeUtc(f).Ticks));

    private static MarketplaceItem? ScalesTile() => new LocalMarketplaceCatalogSource(_ => { }).GetItems().FirstOrDefault(i => i.Id == "scales");

    private static (Window Window, ScaleSettingsView View) SettingsPage()
    {
        var view = new ScaleSettingsView();
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        UiShot.Settle(4, 30);
        view.RefreshPluCardVisibility();
        view.ShowSection(1);
        UiShot.Settle(3, 30);
        return (window, view);
    }

    private static Control? Named(Window window, string name) => window.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == name && c.IsEffectivelyVisible);

    private static void OpenScalesWindowFromBrandWindow(Window current) =>
        typeof(PosSettingsWindow).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.ScaleUi")!
            .GetMethod("OpenScalesWindow", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [current, "tm"]);

    // ── не куплено — только плитка с замком ──────────────────────────────────

    [AvaloniaTheory]
    [InlineData("mini", "Мини", true)]
    [InlineData("custom", "Прайм", true)]
    [InlineData("custom", "Прайм", false)]
    public async Task NotBought_NothingAppearsInTheTill(string code, string planName, bool addonsLoaded)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetPlan(code, planName);
        if (addonsLoaded)
            Addons(scalesBought: false);
        OwnerProgram(); // у владельца весы настроены — всё равно не покупка
        ConfiguredKassaScales(inKassa: true);
        var before = File.ReadAllBytes(KassaList);

        TariffGate.ScalesInKassa.Should().BeFalse();
        TariffGate.ScalesSendingHere.Should().BeFalse();
        var tile = ScalesTile();
        tile.Should().NotBeNull("2026-12-04: купить весы можно из Маркетплейса кассы");
        tile!.Status.Should().Be(MarketplaceStatus.Paid, "не куплено — плитка с замком");
        tile.Price!.Amount.Should().BeNull("серверной цены нет — суммы нет");
        OwnerScalesCopy.Available.Should().BeFalse();
        OwnerScalesCopy.Copy(replaceConfirmed: true).Should().Be(OwnerScalesCopyResult.Unavailable);
        ScaleAutoSendService.Start();
        ScaleAutoSendService.IsRunning.Should().BeFalse();

        var (window, view) = SettingsPage();
        UiRobot.Reset(window);
        try
        {
            // 2026-12-16 (решение владельца): без модуля пункт «Весы с этикетками» (владельцу и администратору) ведёт на плитку Маркетплейса — не пустая страница и не ошибка
            view.FindControl<RadioButton>("TabLabelButton")!.IsVisible.Should().BeTrue("вкладка-ссылка на плитку модуля");
            view.FindControl<Control>("PluCard")!.IsVisible.Should().BeFalse("страницы весов с отправкой без модуля нет");
            _marketplaceOpened.Should().Be(1, "ShowSection(1) из SettingsPage — один переход на плитку");
            view.FindControl<RadioButton>("TabLabelButton")!.IsChecked.Should().NotBe(true, "остаёмся на прежнем разделе");
            Named(window, "OwnerScalesCopyCard").Should().BeNull();
            Named(window, "ScalesNotice").Should().BeNull();
            OpenScalesWindowFromBrandWindow(window);
            UiShot.Settle(3, 20);
            UiRobot.Opened.Any(w => w is ScalesPluWindow).Should().BeFalse();
        }
        finally
        {
            UiRobot.CloseAll();
            window.Close();
            UiShot.Pump();
        }
        File.ReadAllBytes(KassaList).Should().Equal(before, "файл весов кассы не тронут");
    }

    [AvaloniaTheory]
    [InlineData("mini", "Мини")]
    [InlineData("custom", "Прайм")]
    public async Task NotBought_ScalesMenuLeadsToTheModuleTile_NotToAnError(string code, string planName)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetPlan(code, planName);
        Addons(scalesBought: false);
        var (window, view) = SettingsPage();
        UiRobot.Reset(window);
        try
        {
            var tab = view.FindControl<RadioButton>("TabLabelButton")!;
            tab.IsVisible.Should().BeTrue();
            _marketplaceOpened = 0;

            tab.IsChecked = true; // нажатие на «Весы с этикетками»
            UiShot.Settle(3, 20);
            _marketplaceOpened.Should().Be(1, "одно нажатие — один переход на плитку модуля, окно ошибки не показано");
            UiRobot.Opened.Any(w => w is ScalesPluWindow).Should().BeFalse();
            view.FindControl<Control>("PluCard")!.IsVisible.Should().BeFalse();

            // кассир (не владелец и не администратор) вкладки-ссылки не видит
            Role("cashier");
            view.RefreshKassaScalesTab();
            UiShot.Settle(2, 20);
            view.FindControl<RadioButton>("TabLabelButton")!.IsVisible.Should().BeFalse();
        }
        finally
        {
            UiRobot.CloseAll();
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Standard_HasScalesInTheTill_AutonomousTillKeepsScales()
    {
        await TestHost.WarmAsync();
        // 2026-12-16 (решение владельца: «верни весы в программу кассира»): на «Стандарте» окно «Весы», отправка и автоотправка есть и в кассе — без покупки модуля
        SetPlan("standard", "Стандарт");
        Addons(scalesBought: false);
        OwnerProgram(grace: DateTime.Today.AddDays(10));
        TariffGate.ScalesInKassa.Should().BeTrue("на «Стандарте» весы входят в тариф и работают и в кассе");
        TariffGate.ScalesSetupHere.Should().BeTrue("владельцу и администратору");
        ScalesTile().Should().NotBeNull("плитка «Входит в ваш тариф»");
        ScalesTile()!.Status.Should().NotBe(MarketplaceStatus.Paid);
        OwnerScalesCopy.Available.Should().BeTrue("копия настроек владельца — по кнопке, как на других тарифах");
        Role("cashier");
        TariffGate.ScalesSetupHere.Should().BeFalse("кассиру настройка не открыта");
        Role("owner");

        SetPlan("start", "Старт");
        TariffGate.ScalesInKassa.Should().BeTrue();

        // 2026-12-05 (решение владельца): в автономном режиме весы с этикетками — в кассе, тарифа и дополнения нет
        SetPlan("standard", "Стандарт");
        Addons(scalesBought: false);
        AppMode.OwnerSectionsInKassa = true;
        TariffGate.ScalesInKassa.Should().BeTrue();
        TariffGate.CanUseScales.Should().BeTrue();
        TariffGate.ScalesSetupHere.Should().BeTrue();
        var tile = ScalesTile()!;
        tile.Status.Should().NotBe(MarketplaceStatus.Paid, "замка и цены у автономной кассы нет");
    }

    [AvaloniaTheory]
    [InlineData("start", "Старт")]
    [InlineData("mini", "Мини")]
    [InlineData("custom", "Прайм")]
    public async Task NotBought_TileShowsServerPriceOnly_AndPageNamesTheTill(string code, string planName)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetPlan(code, planName);
        Addons(scalesBought: false);
        TariffApi.SetCatalogForTests(new TariffCatalog(
            new[] { new TariffPlan("start", "Старт", 1300m, null) },
            new[] { new TariffPack("scales", "Весы", null, 2500m, 650m, new[] { "standard" }) }));

        var tile = ScalesTile()!;

        tile.Status.Should().Be(MarketplaceStatus.Paid);
        tile.Price!.Amount.Should().Be(2500m);
        tile.Price.MonthlyFee.Should().Be(650m);
        tile.Primary!.Label.Should().Be("Активировать");
        tile.Secondary.Select(a => a.Label).Should().Contain("Подключить");
        tile.LongDescription.Should().Contain("в кассе или программе владельца", "после покупки весы настраиваются и в кассе");
    }

    // ── роль: настройка — владельцу и администратору ─────────────────────────

    [AvaloniaTheory]
    [InlineData("owner", true)]
    [InlineData("admin", true)]
    [InlineData("cashier", false)]
    public async Task ScalesTab_AndCopyButton_OnlyForOwnerOrAdmin_AutoSendDoesNotDependOnRole(string role, bool allowed)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetPlan("start", "Старт");
        Addons(scalesBought: true);
        OwnerProgram(autoSend: false);
        ConfiguredKassaScales(inKassa: true); // автоотправку включил владелец в кассе
        Role(role);

        TariffGate.ScalesInKassa.Should().BeTrue("куплено — от роли не зависит");
        TariffGate.ScalesSetupHere.Should().Be(allowed);
        OwnerScalesCopy.Available.Should().Be(allowed);
        ScaleAutoSendService.Start();
        ScaleAutoSendService.IsRunning.Should().BeTrue("автоотправка, включённая владельцем, работает и при вошедшем кассире");
        ScaleAutoSendService.AutoSendHere(LabelScaleStore.Active).Should().BeTrue();

        var (window, view) = SettingsPage();
        UiRobot.Reset(window);
        try
        {
            view.FindControl<RadioButton>("TabLabelButton")!.IsVisible.Should().Be(allowed);
            view.FindControl<Control>("PluCard")!.IsVisible.Should().Be(allowed);
            (Named(window, "OwnerScalesCopyCard") is not null).Should().Be(allowed);
            view.FindControl<RadioButton>("TabWeighingButton")!.IsVisible.Should().BeTrue("весы у кассы кассиру — как были");
            view.FindControl<RadioButton>("TabBarcodeButton")!.IsVisible.Should().BeTrue();
            if (!allowed)
            {
                (await OwnerScalesCopy.RunAsync(window)).Should().BeFalse();
                OpenScalesWindowFromBrandWindow(window);
                UiShot.Settle(3, 20);
                UiRobot.Opened.Any(w => w is ScalesPluWindow).Should().BeFalse();
            }
        }
        finally
        {
            UiRobot.CloseAll();
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Cashier_OnStandard_AndInOwnerProgram_NothingChanges()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetPlan("standard", "Стандарт");
        Addons(scalesBought: true);
        Role("cashier");
        TariffGate.ScalesPlanForKassa.Should().BeFalse();
        TariffGate.ScalesSetupHere.Should().BeFalse("2026-12-16: на «Стандарте» весы в кассе есть, но настраивает владелец или администратор");
        ScalesTile().Should().NotBeNull("2026-12-16: на «Стандарте» плитка «Входит в ваш тариф» есть и в кассе");

        SetPlan("start", "Старт");
        AppMode.OwnerSectionsInKassa = true; // 2026-12-05: в автономном режиме ролей NurCRM нет — настройка весов открыта
        TariffGate.ScalesPlanForKassa.Should().BeFalse("тарифные тексты — не для автономной кассы");
        TariffGate.ScalesSetupHere.Should().BeTrue();
        ScalesTile().Should().NotBeNull();

        AppMode.OwnerSectionsInKassa = false;
        IsOwnerProp.SetValue(null, true);
        TariffGate.ScalesPlanForKassa.Should().BeFalse();
        TariffGate.ScalesSetupHere.Should().BeTrue("в программе владельца роль не проверяется — как раньше");
    }

    // ── куплено или льгота ───────────────────────────────────────────────────

    [AvaloniaTheory]
    // 2026-12-12 (решение владельца): «Старт» убран — одни весы там открыты без покупки (см. ScalesGateUiTests.StartPlan_*)
    [InlineData("mini", "Мини")]
    [InlineData("custom", "Прайм")]
    public async Task Bought_TabSendingTileAndAutoSendAppearInTheTill(string code, string planName)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetPlan(code, planName);
        Addons(scalesBought: true);

        TariffGate.ScalesInKassa.Should().BeTrue();
        ScalesTile().Should().NotBeNull();
        ScaleAutoSendService.Start();
        ScaleAutoSendService.IsRunning.Should().BeTrue();
        var (window, view) = SettingsPage();
        try
        {
            view.FindControl<RadioButton>("TabLabelButton")!.IsVisible.Should().BeTrue();
            view.FindControl<Control>("PluCard")!.IsVisible.Should().BeTrue();
            window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(UiDrive.LabelOf).Should().Contain("Отправить товары");
            Named(window, "OwnerScalesCopyCard").Should().BeNull("в программе владельца ничего нет — копировать нечего");

            // дополнение отключили при открытой странице — страница весов прячется; вкладка остаётся ссылкой на плитку модуля (владельцу/администратору, 2026-12-16)
            Addons(scalesBought: false);
            view.RefreshKassaScalesTab();
            UiShot.Settle(2, 20);
            view.FindControl<RadioButton>("TabLabelButton")!.IsVisible.Should().BeTrue();
            view.FindControl<Control>("PluCard")!.IsVisible.Should().BeFalse();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task OwnerProgramGrace_OpensScalesInTheTill_AndIsNotGivenTwice()
    {
        await TestHost.WarmAsync();
        SetPlan("mini", "Мини"); // 2026-12-12: на «Старте» одни весы бесплатны без льготы — льготу проверяем на «Мини»
        Addons(scalesBought: false);
        UserPreferences.Instance.ScalesGraceUntil = null; // касса сама ещё не решала
        TariffGate.ScalesInUseProbe = () => true;

        OwnerProgram(grace: DateTime.Today.AddDays(10));
        TariffGate.ScalesInKassa.Should().BeTrue("льготу уже дала программа владельца");
        TariffGate.ScalesGraceUntilDate.Should().Be(DateTime.Today.AddDays(10));
        UserPreferences.Instance.ScalesGraceUntil.Should().BeNull("свою льготу касса заново не выдаёт");

        OwnerProgram(autoSend: false, grace: DateTime.Today.AddDays(-3));
        TariffGate.ScalesInKassa.Should().BeFalse("срок вышел — второй раз 30 дней не начинаются");
        UserPreferences.Instance.ScalesGraceUntil.Should().BeNull();

        OwnerProgram(companyId: "c-other", grace: DateTime.Today.AddDays(10));
        TariffGate.ScalesInUseProbe = () => false;
        TariffGate.ScalesInKassa.Should().BeFalse("льгота другой компании не действует");
    }

    // ── копия из программы владельца ─────────────────────────────────────────

    [AvaloniaFact]
    public async Task Copy_DoesNotOverwriteTillSettingsWithoutConsent()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetPlan("start", "Старт");
        Addons(scalesBought: true);
        OwnerProgram();
        ConfiguredKassaScales();
        _ = LabelScaleStore.All;
        var list = File.ReadAllBytes(KassaList);
        var owner = OwnerHashes();

        void Unchanged(string why)
        {
            File.ReadAllBytes(KassaList).Should().Equal(list, why);
            UserPreferences.Instance.TmScaleIp.Should().Be("10.255.1.1", why);
        }

        OwnerScalesCopy.Available.Should().BeTrue();
        OwnerScalesCopy.Copy(replaceConfirmed: false).Should().Be(OwnerScalesCopyResult.NeedsReplaceConsent);
        Unchanged("без согласия на замену");

        var asked = new List<ScalesQuestion>();
        OwnerScalesCopy.Ask = (_, q) => { asked.Add(q); return Task.FromResult(false); };
        (await OwnerScalesCopy.RunAsync(null)).Should().BeFalse();
        asked.Should().HaveCount(1);
        asked[0].Message.Should().Contain("Весы мясного отдела").And.Contain(OwnerIp).And.Contain("Автоотправка в кассе останется выключенной");
        Unchanged("отказ на первом вопросе");

        asked.Clear();
        OwnerScalesCopy.Ask = (_, q) => { asked.Add(q); return Task.FromResult(!q.Danger); }; // «Скопировать» — да, «Заменить» — нет
        (await OwnerScalesCopy.RunAsync(null)).Should().BeFalse();
        asked.Should().HaveCount(2);
        asked[1].Message.Should().Contain("Весы кассы").And.Contain("10.255.1.1");
        Unchanged("отказ от замены");
        OwnerHashes().Should().Be(owner);
    }

    [AvaloniaFact]
    public async Task Copy_WithConsent_ReplacesList_KeepsBackup_DoesNotSwitchOnAutoSend_AndOnlyReadsOwnerFolder()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetPlan("mini", "Мини");
        Addons(scalesBought: true);
        OwnerProgram();
        ConfiguredKassaScales(inKassa: true);
        _ = LabelScaleStore.All;
        var before = File.ReadAllText(KassaList);
        var owner = OwnerHashes();
        OwnerScalesCopy.Ask = (_, _) => Task.FromResult(true);

        (await OwnerScalesCopy.RunAsync(null)).Should().BeTrue();

        var copied = LabelScaleStore.All.Should().ContainSingle().Subject;
        copied.Name.Should().Be("Весы мясного отдела");
        copied.Ip.Should().Be(OwnerIp);
        copied.Categories.Should().Equal("Мясо и полуфабрикаты", "Сыры");
        copied.PluNumbers.Should().ContainKey("p1").WhoseValue.Should().Be(5);
        copied.SentPlus.Should().ContainKey("p1");
        copied.AutoSend.Should().BeFalse("копия не включает автоотправку");
        copied.AutoSendInKassa.Should().BeFalse();
        copied.AutoSendDespiteOwner.Should().BeFalse();
        copied.AutoSendAt.Should().BeNull();
        ScaleAutoSendService.AutoSendHere(copied).Should().BeFalse();
        File.ReadAllText(KassaList).Should().NotContain("\"autoSend\": true");
        UserPreferences.Instance.TmScaleIp.Should().Be(OwnerIp);
        UserPreferences.Instance.TmScaleShelfLifeDays.Should().Be(7);
        var backup = Directory.GetFiles(Path.GetDirectoryName(KassaList)!, LabelScaleStore.BackupPrefix + "*.json").Should().ContainSingle().Subject;
        File.ReadAllText(backup).Should().Be(before);
        CompanyStoreRegistry.CompanyPatterns.Should().Contain(LabelScaleStore.BackupPrefix + "*.json", "при смене компании запасной список уносится вместе с её данными");
        OwnerHashes().Should().Be(owner, "папка программы владельца только читается");
    }

    [AvaloniaFact]
    public async Task Copy_IntoUntouchedTill_AsksOnce_AndOtherCompanyIsRefused()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetPlan("start", "Старт");
        Addons(scalesBought: true);

        OwnerProgram(companyId: "c-other");
        OwnerScalesCopy.Available.Should().BeFalse("весы другой компании не копируются");
        OwnerScalesCopy.Copy(replaceConfirmed: true).Should().Be(OwnerScalesCopyResult.Unavailable);

        OwnerProgram();
        var asked = new List<ScalesQuestion>();
        OwnerScalesCopy.Ask = (_, q) => { asked.Add(q); return Task.FromResult(true); };
        var (window, _) = SettingsPage();
        try
        {
            var button = (Button)Named(window, "OwnerScalesCopyButton")!;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(4, 30);
            asked.Should().HaveCount(1, "в кассе своих настроек не было — спрашивать о замене не о чем");
            LabelScaleStore.Active.Ip.Should().Be(OwnerIp);
            LabelScaleStore.Active.AutoSend.Should().BeFalse();
            AllText(window).Should().Contain("Весы мясного отдела");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    private static string AllText(Window w) => UiDrive.AllText(w);

    // ── автоотправка из кассы ────────────────────────────────────────────────

    [AvaloniaFact]
    public async Task OldTickInTillFile_IsNotResumed_AndOwnerOverlapPausesTheTill()
    {
        await TestHost.WarmAsync();
        SetPlan("start", "Старт");
        Addons(scalesBought: true);
        OwnerProgram();

        ConfiguredKassaScales(OwnerIp);
        ScaleAutoSendService.AutoSendHere(LabelScaleStore.Active).Should().BeFalse("прежняя галочка в файле кассы сама не оживает");

        ConfiguredKassaScales(OwnerIp, inKassa: true);
        ScaleAutoSendService.PausedByOwner(LabelScaleStore.Active).Should().BeTrue("на эти же весы пишет программа владельца");
        ScaleAutoSendService.AutoSendHere(LabelScaleStore.Active).Should().BeFalse();
        LabelScaleStore.Active.AutoSendDespiteOwner = true;
        ScaleAutoSendService.AutoSendHere(LabelScaleStore.Active).Should().BeTrue("человек подтвердил");
        LabelScaleStore.Active.AutoSendDespiteOwner = false;

        OwnerProgram(autoSend: false);
        ScaleAutoSendService.AutoSendHere(LabelScaleStore.Active).Should().BeTrue("в программе владельца выключили — пауза снята");

        IsOwnerProp.SetValue(null, true);
        LabelScaleStore.Active.AutoSendInKassa = false;
        ScaleAutoSendService.AutoSendHere(LabelScaleStore.Active).Should().BeTrue("в программе владельца всё как было");
    }

    /// <summary>2026-12-16: «Стандарт» — та же защита от двойной автоотправки на одни весы из кассы и из программы владельца.</summary>
    [AvaloniaFact]
    public async Task Standard_OwnerOverlapPausesTheTill_SameAsOnOtherPlans()
    {
        await TestHost.WarmAsync();
        SetPlan("standard", "Стандарт");
        Addons(scalesBought: false);
        OwnerProgram();
        TariffGate.ScalesInKassa.Should().BeTrue();

        ConfiguredKassaScales(OwnerIp);
        ScaleAutoSendService.AutoSendHere(LabelScaleStore.Active).Should().BeFalse("прежняя галочка в файле кассы сама не оживает");

        ConfiguredKassaScales(OwnerIp, inKassa: true);
        ScaleAutoSendService.PausedByOwner(LabelScaleStore.Active).Should().BeTrue("на эти же весы пишет программа владельца");
        ScaleAutoSendService.AutoSendHere(LabelScaleStore.Active).Should().BeFalse();
        LabelScaleStore.Active.AutoSendDespiteOwner = true;
        ScaleAutoSendService.AutoSendHere(LabelScaleStore.Active).Should().BeTrue("человек подтвердил");
        LabelScaleStore.Active.AutoSendDespiteOwner = false;

        OwnerProgram(autoSend: false);
        ScaleAutoSendService.AutoSendHere(LabelScaleStore.Active).Should().BeTrue("в программе владельца выключили — пауза снята");

        ScaleAutoSendService.Start();
        ScaleAutoSendService.IsRunning.Should().BeTrue("на «Стандарте» служба в кассе работает");
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TickingAutoSendInTheTill_AsksFirst(bool ownerSends)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SetPlan("start", "Старт");
        Addons(scalesBought: true);
        OwnerProgram(autoSend: ownerSends);
        ConfiguredKassaScales(OwnerIp);
        var window = new ScalesPluWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1024, 768));
            UiShot.Settle(8, 30);
            var check = window.FindControl<CheckBox>("AutoSendCheck")!;
            check.IsChecked.Should().BeFalse("прежняя галочка кассы без согласия не отмечена");

            ScalesQuestion? asked = null;
            var answer = false;
            OwnerScalesCopy.Ask = (_, q) => { asked = q; return Task.FromResult(answer); };
            void Click()
            {
                check.IsChecked = true;
                check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                UiShot.Settle(4, 30);
            }

            Click();
            asked.Should().NotBeNull();
            asked!.Message.Should().Contain("только в одной программе на одном компьютере");
            asked.Danger.Should().Be(ownerSends);
            asked.Message.Contains("включена и в программе владельца на этом компьютере").Should().Be(ownerSends);
            check.IsChecked.Should().BeFalse("отказались — галочки нет");
            LabelScaleStore.Active.AutoSendInKassa.Should().BeFalse();

            answer = true;
            Click();
            check.IsChecked.Should().BeTrue();
            LabelScaleStore.Active.AutoSendInKassa.Should().BeTrue();
            LabelScaleStore.Active.AutoSendDespiteOwner.Should().Be(ownerSends);
            ScaleAutoSendService.AutoSendHere(LabelScaleStore.Active).Should().BeTrue();

            asked = null;
            check.IsChecked = false;
            check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(3, 30);
            asked.Should().BeNull("выключение вопросов не задаёт");
            LabelScaleStore.Active.AutoSend.Should().BeFalse();
            LabelScaleStore.Active.AutoSendInKassa.Should().BeFalse();
            LabelScaleStore.Active.AutoSendDespiteOwner.Should().BeFalse();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task TillAutoSend_PausedOrStopped_WarnsOnceInsteadOfStoppingSilently()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var field = typeof(NurMarketKassa.ViewModels.Main.MainStatusViewModel).GetField("InfoToastRequested", BindingFlags.NonPublic | BindingFlags.Static)!;
        var saved = field.GetValue(null);
        var toasts = new List<string>();
        field.SetValue(null, (Action<string, bool>)((text, _) => toasts.Add(text)));
        var tick = typeof(ScaleAutoSendService).GetMethod("TickSafeAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        Task Tick() => (Task)tick.Invoke(null, null)!;
        try
        {
            SetPlan("start", "Старт");
            Addons(scalesBought: true);
            OwnerProgram();

            ScaleAutoSendService.Start();
            ConfiguredKassaScales(OwnerIp); // галочку в кассе не включали — молчим
            await Tick();
            toasts.Should().BeEmpty();

            ConfiguredKassaScales(OwnerIp, inKassa: true);
            await Tick();
            await Tick();
            toasts.Should().ContainSingle().Which.Should().Contain("на паузе");

            toasts.Clear();
            ScaleAutoSendService.ResetForTests();
            ScaleAutoSendService.Start();
            SetPlan("mini", "Мини"); // 2026-12-16: перешли на «Мини» без модуля (на «Стандарте» весы теперь и в кассе): отправка из кассы остановлена
            Addons(scalesBought: false);
            await Tick();
            await Tick();
            toasts.Should().ContainSingle().Which.Should().Contain("остановлена");
            ScaleAutoSendService.IsRunning.Should().BeFalse();
        }
        finally
        {
            field.SetValue(null, saved);
        }
    }

    // ── 2026-12-05: обновление с 1.17.99 ─────────────────────────────────────

    /// <summary>Автономная касса: галочка из файла 1.17.99 (без autoSendInKassa) продолжает работать; «по умолчанию» сама ничего не отправляет; предупреждения нет.</summary>
    [AvaloniaFact]
    public async Task Autonomous_AutoSendFrom11799_KeepsWorking_DefaultOnDoesNot()
    {
        await TestHost.WarmAsync();
        SetPlan("standard", "Стандарт");
        Addons(scalesBought: false);
        AppMode.OwnerSectionsInKassa = true;
        OwnerProgram(); // даже оставшаяся папка владельца с тем же адресом не ставит паузу
        ConfiguredKassaScales(OwnerIp);

        var scale = LabelScaleStore.All.Single();
        scale.AutoSendByDefault.Should().BeFalse("файл 1.17.99 при чтении не помечается «по умолчанию»");
        ScaleAutoSendService.AutoSendHere(scale).Should().BeTrue();
        ScaleAutoSendService.PausedByOwner(scale).Should().BeFalse();
        ScaleAutoSendService.Start();
        ScaleAutoSendService.IsRunning.Should().BeTrue();

        EmptyKassaScales(); // новые весы с галочкой «по умолчанию»
        ScaleAutoSendService.AutoSendHere(LabelScaleStore.All.Single()).Should().BeFalse();
    }

    [AvaloniaTheory]
    [InlineData("standard", "Стандарт", "Включите галочку")] // 2026-12-16: на «Стандарте» весы теперь и в кассе — подсказка та же, что на «Старте»
    [InlineData("start", "Старт", "Включите галочку")]
    public async Task Cloud_AutoSendFrom11799_WarnsOncePerRun(string code, string planName, string expected)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var field = typeof(NurMarketKassa.ViewModels.Main.MainStatusViewModel).GetField("InfoToastRequested", BindingFlags.NonPublic | BindingFlags.Static)!;
        var saved = field.GetValue(null);
        var toasts = new List<string>();
        field.SetValue(null, (Action<string, bool>)((text, _) => toasts.Add(text)));
        var tick = typeof(ScaleAutoSendService).GetMethod("TickSafeAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        Task Tick() => (Task)tick.Invoke(null, null)!;
        try
        {
            SetPlan(code, planName);
            Addons(scalesBought: true);
            OwnerProgram();
            ScaleAutoSendService.Start();

            EmptyKassaScales(); // «по умолчанию» — молчим
            await Tick();
            ConfiguredKassaScales(OwnerIp); // на эти весы шлёт программа владельца — молчим
            await Tick();
            toasts.Should().BeEmpty();

            ConfiguredKassaScales(); // файл 1.17.99: галочка в кассе, на эти весы никто не шлёт
            var before = File.ReadAllBytes(KassaList);
            await Tick();
            await Tick();
            toasts.Should().ContainSingle().Which.Should().Contain(expected);
            LabelScaleStore.All.Single().AutoSendInKassa.Should().BeFalse("галочку сами не включаем");
        }
        finally
        {
            field.SetValue(null, saved);
        }
    }

    // ── 1024×768 ─────────────────────────────────────────────────────────────

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task At1024x768_TillScalesPage_ScalesWindow_AndQuestions_AreNotClipped(AppLanguage language)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, language);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        UserPreferences.Instance.LastDataAccountKey = AppPaths.CompanyKey(CompanyId);
        SetPlan("start", "Старт");
        Addons(scalesBought: true);
        OwnerProgram(extraScales: ",{\"id\":\"o2\",\"name\":\"Весы овощного отдела\",\"brand\":\"rongta\",\"ip\":\"10.255.7.8\",\"port\":5001,\"rongtaSource\":\"lan\"}"
                                  + ",{\"id\":\"o3\",\"name\":\"Весы у кассы\",\"brand\":\"shtrikh\",\"ip\":\"10.255.7.9\",\"port\":1111,\"shtrikhDirect\":true}");
        ConfiguredKassaScales(OwnerIp, inKassa: true);
        var problems = new List<string>();

        var settings = TestHost.Services.GetRequiredService<PosSettingsWindow>();
        try
        {
            settings.Show();
            UiShot.Settle(3, 30);
            settings.SelectNavTab("scales").Should().BeTrue();
            var view = settings.GetVisualDescendants().OfType<ScaleSettingsView>().Single();
            view.RefreshPluCardVisibility();
            view.ShowSection(1);
            UiShot.Settle(4, 30);
            Save(settings, $"kassa-scales-settings-{language}");
            var button = (Button)Named(settings, "OwnerScalesCopyButton")!;
            var right = button.TranslatePoint(new Point(button.Bounds.Width, 0), settings)!.Value.X;
            right.Should().BeLessThanOrEqualTo(1025);
            var mine = new[] { OwnerScalesCopy.CardText, OwnerScalesCopy.ButtonText };
            problems.AddRange(TextClipChecker.Find(settings, "settings", language.ToString())
                .Where(v => mine.Any(t => v.Key.Contains(t[..Math.Min(30, t.Length)]))).Select(v => v.Detail));
        }
        finally
        {
            settings.Close();
            UiShot.Pump();
        }

        var scales = new ScalesPluWindow();
        try
        {
            using var _ = UiShot.Render(scales, new UiSize(1024, 768));
            UiShot.Settle(8, 30);
            Save(scales, $"kassa-scales-window-paused-{language}");
            foreach (var name in new[] { "AutoSendCheck", "AutoSendInfoText", "SendButton" })
            {
                var control = scales.FindControl<Control>(name)!;
                control.IsEffectivelyVisible.Should().BeTrue(name);
                var corner = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), scales)!.Value;
                corner.X.Should().BeLessThanOrEqualTo(1025, name);
                corner.Y.Should().BeLessThanOrEqualTo(769, name);
            }
            var info = scales.FindControl<TextBlock>("AutoSendInfoText")!.Text!;
            problems.AddRange(TextClipChecker.Find(scales, "scales", language.ToString()).Where(v => v.Key.Contains(info[..30])).Select(v => v.Detail));
        }
        finally
        {
            scales.Close();
            UiShot.Pump();
        }

        var questions = new List<ScalesQuestion>();
        OwnerScalesCopy.Ask = (_, q) => { questions.Add(q); return Task.FromResult(!q.Danger); };
        await OwnerScalesCopy.RunAsync(null); // два вопроса: что копируется и замена
        OwnerScalesCopy.Ask = (_, q) => { questions.Add(q); return Task.FromResult(false); };
        var check = new ScalesPluWindow();
        try
        {
            using var _ = UiShot.Render(check, new UiSize(1024, 768));
            UiShot.Settle(6, 30);
            var box = check.FindControl<CheckBox>("AutoSendCheck")!;
            LabelScaleStore.Active.AutoSendInKassa = false;
            box.IsChecked = true;
            box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(3, 30);
        }
        finally
        {
            check.Close();
            UiShot.Pump();
        }
        questions.Should().HaveCount(3);

        var number = 0;
        foreach (var q in questions)
        {
            var dialog = new PosConfirmDialog(q.Title, q.Message, q.Yes, q.No, q.Danger ? PosConfirmAccent.Danger : PosConfirmAccent.Primary, true);
            try
            {
                dialog.Show();
                UiShot.Settle(5, 30);
                dialog.Bounds.Height.Should().BeLessThanOrEqualTo(728, $"вопрос {++number} помещается на экране 1024×768");
                Save(dialog, $"kassa-scales-question-{number}-{language}");
                foreach (var name in new[] { "ConfirmButton", "CancelButton" })
                {
                    var b = dialog.GetVisualDescendants().OfType<Button>().Single(x => x.Name == name);
                    b.TranslatePoint(new Point(b.Bounds.Width, b.Bounds.Height), dialog)!.Value.Y.Should().BeLessThanOrEqualTo(dialog.Bounds.Height + 1, name);
                }
                problems.AddRange(TextClipChecker.Find(dialog, "question" + number, language.ToString()).Select(v => v.Detail));
            }
            finally
            {
                dialog.Close();
                UiShot.Pump();
            }
        }
        problems.Should().BeEmpty();
    }

    private static void Save(Window window, string name)
    {
        using var shot = window is PosConfirmDialog ? UiShot.Render(window) : UiShot.Render(window, new UiSize(1024, 768));
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, name + ".png"), data.ToArray());
    }
}
