using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-30 (задача I, решение владельца): «Весы» — входят в «Стандарт»; на «Старте», «Мини» и «Своё» — отдельное дополнение. Окно «Весы — отдельное дополнение для тарифа «X»» (три кнопки, цена только с сервера),
/// проверка входа в окно «Весы» из окон марок, автоотправка не отправляет при закрытом, плашка на странице весов, плитка Маркетплейса (цена только серверная, «Входит в ваш тариф» на «Стандарте»), вкладка
/// «Штрих-код: вес / сумма» и взвешивание на кассе не затронуты. Список addons подаётся через файл кэша во временной папке (как после перезапуска), сети нет.</summary>
[Collection("UiScenarios")]
public sealed class ScalesGateUiTests : IDisposable
{
    private const string CompanyId = "c-scales-ui";
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private static readonly PropertyInfo LastCompanyProp = typeof(CompanyInfoService).GetProperty(nameof(CompanyInfoService.LastCompany))!;
    private static readonly Assembly App = typeof(PosSettingsWindow).Assembly;

    private readonly bool _wasOwner = AppMode.IsOwner;
    private readonly object? _savedCompany = LastCompanyProp.GetValue(null);
    private readonly string? _savedAccount = UserPreferences.Instance.LastDataAccountKey;
    private readonly string? _savedPlanName = UserPreferences.Instance.LastKnownPlanName; // IsStartTariff запоминает название тарифа — после теста возвращаем (иначе соседние тесты видят «Старт»)
    private readonly bool _savedKey = UserPreferences.Instance.IsKeyUnlocked("scales");
    private readonly DateTime? _savedGrace = UserPreferences.Instance.ScalesGraceUntil;
    private readonly TariffCatalog? _savedCatalog = TariffApi.CachedCatalog;
    private readonly Func<Window?, ScalesGateResult> _savedPrompt = ScalesGate.LockedPrompt;
    private readonly Action _savedOpenMarketplace = ScalesGate.OpenMarketplace;
    private readonly Func<Window?, string, string?> _savedSerial = PaidFeatureGate.SerialPrompt;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-scl-ui-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<string> _log = new();

    public ScalesGateUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        Directory.CreateDirectory(_dir);
        ServerAddons.DirOverride = _dir;
        ServerAddons.ResetMemory();
        UserPreferences.Instance.LastDataAccountKey = AppPaths.CompanyKey(CompanyId);
        UserPreferences.Instance.ScalesUnlocked = false;
        UserPreferences.Instance.ScalesGraceUntil = new DateTime(2020, 1, 1); // «решено: льготы нет» — льготу эти тесты не выдают
        TariffGate.ScalesInUseProbe = null;
        TariffApi.SetCatalogForTests(null);
        PosLogger.Mirror = (category, message) => { lock (_log) _log.Add(category + ": " + message); };
    }

    public void Dispose()
    {
        PosLogger.Mirror = null;
        IsOwnerProp.SetValue(null, _wasOwner);
        ServerAddons.DirOverride = null;
        ServerAddons.ResetMemory();
        ServerCapabilities.SetPlanForTests(null);
        LastCompanyProp.SetValue(null, _savedCompany);
        UserPreferences.Instance.LastDataAccountKey = _savedAccount;
        UserPreferences.Instance.LastKnownPlanName = _savedPlanName;
        UserPreferences.Instance.ScalesUnlocked = _savedKey;
        UserPreferences.Instance.ScalesGraceUntil = _savedGrace;
        TariffGate.TodayOverride = null;
        TariffGate.ScalesInUseProbe = null;
        TariffApi.SetCatalogForTests(_savedCatalog);
        ScalesGate.LockedPrompt = _savedPrompt;
        ScalesGate.OpenMarketplace = _savedOpenMarketplace;
        PaidFeatureGate.SerialPrompt = _savedSerial;
        ScaleAutoSendService.ResetForTests();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static void SetPlan(string code, string name)
    {
        LastCompanyProp.SetValue(null, new CompanyDto { Id = CompanyId, SubscriptionPlanName = name });
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null, new PlanLimits(null, null, null), null, null));
    }

    /// <summary>Список дополнений компании получен, весов (kassa-scales) в нём нет.</summary>
    private void AddonsWithoutScales()
    {
        var json = "{\"v\":1,\"account\":\"" + AppPaths.CompanyKey(CompanyId) + "\",\"loadedAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\",\"items\":[{\"code\":\"kassa-loyalty\",\"active\":true}]}";
        File.WriteAllText(Path.Combine(_dir, "server-addons.json"), json);
        ServerAddons.ReloadFromDiskForStand();
    }

    private static TariffCatalog CatalogWithScales(decimal fee, decimal month) => new(
        new[] { new TariffPlan("start", "Старт", 1300m, null), new TariffPlan("custom", "Своё", 2100m, "start") },
        new[] { new TariffPack("scales", "Весы", null, fee, month, new[] { "standard" }) });

    private static Window Host()
    {
        var host = new Window { Width = 900, Height = 600 };
        host.Show();
        UiShot.Settle(2, 20);
        return host;
    }

    private string AllTexts(Window w) => UiDrive.AllText(w);

    // ── окно блокировки ───────────────────────────────────────────────────────────

    [AvaloniaTheory]
    [InlineData("start", "Старт")]
    [InlineData("mini", "Мини")]
    [InlineData("custom", "Своё")]
    public async Task LockWindow_ShowsPlan_ThreeButtons_NoPrice_WhenServerHasNone(string code, string planName)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, true);
        SetPlan(code, code == "custom" ? "Прайм" : planName);
        AddonsWithoutScales();
        var host = Host();
        UiRobot.Reset(host);
        using var guard = UiRobot.Guard();
        string? text = null;
        string? title = null;
        var buttons = new List<string>();
        UiRobot.WhenOpened<ScalesLockedWindow>(w =>
        {
            title = w.Title;
            text = AllTexts(w);
            buttons.AddRange(w.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => UiDrive.LabelOf(b)!));
            UiDrive.Click(w, w.CloseButton);
        });
        try
        {
            var result = ScalesGate.Check(host);

            result.Should().Be(ScalesGateResult.Closed);
            title.Should().Be($"Весы — отдельное дополнение для тарифа «{planName}»");
            text.Should().Contain("входит в тариф «Стандарт»").And.Contain("Взвешивание на кассе и вкладка «Штрих-код: вес / сумма» работают бесплатно");
            text.Should().NotContain("сом", "серверной цены нет — суммы в окне нет (ничего не выдумываем)");
            buttons.Should().Contain(["Закрыть", "Ввести ключ", "Подключить"]);
            UiRobot.Problems.Should().BeEmpty();
        }
        finally
        {
            UiRobot.CloseAll();
            host.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task LockWindow_ShowsServerPrice_Only()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, true);
        SetPlan("start", "Старт");
        AddonsWithoutScales();
        TariffApi.SetCatalogForTests(CatalogWithScales(2500m, 650m)); // серверная цена, не та, что раньше была вписана в код (1500 + 400)
        var host = Host();
        UiRobot.Reset(host);
        using var guard = UiRobot.Guard();
        string? text = null;
        UiRobot.WhenOpened<ScalesLockedWindow>(w =>
        {
            text = AllTexts(w);
            UiDrive.Click(w, w.CloseButton);
        });
        try
        {
            ScalesGate.Check(host);

            text.Should().Contain("Подключение 2500 сом + 650 сом/мес.");
            text.Should().NotContain("1500").And.NotContain("400 сом");
        }
        finally
        {
            UiRobot.CloseAll();
            host.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task LockWindow_Connect_ReturnsConnect_AndOpensMarketplace_KeyCancel_StaysClosed()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, true);
        SetPlan("custom", "Прайм");
        AddonsWithoutScales();
        var marketplace = 0;
        ScalesGate.OpenMarketplace = () => marketplace++;
        string? serialAskedFor = null;
        PaidFeatureGate.SerialPrompt = (_, name) => { serialAskedFor = name; return null; }; // ключ не ввели
        var host = Host();
        UiRobot.Reset(host);
        using var guard = UiRobot.Guard();
        var step = 0;
        UiRobot.WhenOpened<ScalesLockedWindow>(w =>
        {
            if (step++ == 0)
            {
                UiDrive.Click(w, w.KeyButton); // «Ввести ключ» → отмена ввода: окно остаётся
                w.IsVisible.Should().BeTrue("без ключа окно не закрывается");
                UiDrive.Click(w, w.CloseButton);
            }
            else
                UiDrive.Click(w, w.ConnectButton);
        });
        try
        {
            ScalesGate.Check(host).Should().Be(ScalesGateResult.Closed);
            serialAskedFor.Should().Be("Весы");
            marketplace.Should().Be(0);

            ScalesGate.Check(host).Should().Be(ScalesGateResult.Connect);
            marketplace.Should().Be(1, "«Подключить» открывает Маркетплейс на плитке «Весы»");
            UiRobot.Problems.Should().BeEmpty();
        }
        finally
        {
            UiRobot.CloseAll();
            host.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Turkish)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task LockWindow_AllTextsTranslated(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        IsOwnerProp.SetValue(null, true);
        SetPlan("start", "Старт");
        AddonsWithoutScales();
        var host = Host();
        UiRobot.Reset(host);
        using var guard = UiRobot.Guard();
        string? title = null, text = null;
        UiRobot.WhenOpened<ScalesLockedWindow>(w =>
        {
            title = w.Title;
            text = AllTexts(w);
            UiDrive.Click(w, w.CloseButton);
        });
        try
        {
            ScalesGate.Check(host);

            title.Should().NotBeNullOrWhiteSpace();
            title.Should().NotContain("Весы — отдельное дополнение", $"заголовок переведён ({lang})");
            text.Should().NotContain("входит в тариф «Стандарт»", $"текст переведён ({lang})");
            text.Should().NotContain("Взвешивание на кассе", $"текст переведён ({lang})");
        }
        finally
        {
            UiRobot.CloseAll();
            host.Close();
            UiShot.Pump();
        }
    }

    // ── вход в окно «Весы» и «Отправить товары…» ──────────────────────────────────────

    private static void OpenScalesWindowFromBrand(Window current) =>
        App.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.ScaleUi")!.GetMethod("OpenScalesWindow", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [current, "tm"]);

    private static bool ShowScalesWindow(Window? owner) =>
        (bool)App.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.ScaleUi")!.GetMethod("ShowScalesWindow", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [owner])!;

    [AvaloniaFact]
    public async Task ScalesWindow_DoesNotOpen_OnPaidPlanWithoutAddon_AndOpens_OnStandard()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, true);
        var asked = 0;
        ScalesGate.LockedPrompt = _ => { asked++; return ScalesGateResult.Closed; };
        var prefs = UserPreferences.Instance;
        var savedBrand = prefs.ScaleBrand;
        var host = Host();
        UiRobot.Reset(host);
        using var guard = UiRobot.Guard();
        try
        {
            SetPlan("custom", "Прайм");
            AddonsWithoutScales();
            prefs.ScaleBrand = "shtrikh";
            OpenScalesWindowFromBrand(host); // «Отправить товары…» в окне марки
            UiShot.Settle(3, 20);
            asked.Should().Be(1, "вход в «Весы» проверен один раз");
            UiRobot.Opened.Any(w => w is ScalesPluWindow).Should().BeFalse("дополнение не подключено — окно «Весы» не открылось");
            prefs.ScaleBrand.Should().Be("shtrikh", "марка не переписана — ничего не изменено");
            ShowScalesWindow(host).Should().BeFalse("из списка весов / панели настройки — тоже закрыто");
            asked.Should().Be(2);

            SetPlan("standard", "Стандарт");
            ShowScalesWindow(host).Should().BeTrue("на «Стандарте» весы входят в тариф — окно открывается без вопросов");
            UiShot.Settle(3, 20);
            asked.Should().Be(2, "проверка не задавала вопроса");
            UiRobot.Opened.Any(w => w is ScalesPluWindow).Should().BeTrue();
        }
        finally
        {
            prefs.ScaleBrand = savedBrand;
            UiRobot.CloseAll();
            host.Close();
            UiShot.Pump();
        }
    }

    // ── автоотправка ──────────────────────────────────────────────────────────────

    [AvaloniaFact]
    public async Task AutoSend_IsBlocked_WhenClosed_Quietly_AndRuns_WhenOpen()
    {
        await TestHost.WarmAsync();
        IsOwnerProp.SetValue(null, true);
        var blocked = typeof(ScaleAutoSendService).GetMethod("Blocked", BindingFlags.NonPublic | BindingFlags.Static)!;
        bool IsBlocked() => (bool)blocked.Invoke(null, null)!;
        CatalogCacheService.Products.Should().NotBeEmpty("в каталоге стенда есть товары");

        SetPlan("start", "Старт");
        AddonsWithoutScales();
        IsBlocked().Should().BeTrue("дополнение не подключено — автоотправка стоит");
        IsBlocked().Should().BeTrue();
        lock (_log)
            _log.Count(l => l.Contains("Автоотправка на весы") && l.Contains("не подключено")).Should().Be(1, "в журнал — одна строка на остановку, не на каждый такт");

        UserPreferences.Instance.ScalesUnlocked = true; // купили
        IsBlocked().Should().BeFalse("куплено — автоотправка работает (на весы идут только изменённые товары)");

        UserPreferences.Instance.ScalesUnlocked = false;
        SetPlan("standard", "Стандарт");
        IsBlocked().Should().BeFalse("на «Стандарте» весы входят в тариф");
    }

    // ── страница весов (программа владельца) ───────────────────────────────────────

    [AvaloniaFact]
    public async Task ScalesPage_Owner_KeepsFreeTabs_AndShowsNotice_OnPaidPlanWithoutAddon()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, true);
        SetPlan("start", "Старт");
        AddonsWithoutScales();
        var view = new ScaleSettingsView { OwnerSectionMode = true };
        var window = new Window { Width = 1100, Height = 800, Content = view };
        window.Show();
        UiShot.Settle(4, 30);
        try
        {
            view.RefreshPluCardVisibility();
            view.BuildScaleList();
            UiShot.Settle(2, 20);
            view.FindControl<RadioButton>("TabLabelButton")!.IsVisible.Should().BeTrue("вкладка «Весы с этикетками» на месте — на ней плашка «Подключить»");
            view.FindControl<RadioButton>("TabBarcodeButton")!.IsVisible.Should().BeTrue("«Штрих-код: вес / сумма» бесплатна на любом тарифе");
            var notice = view.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Name == "ScalesNoticeText");
            notice.Should().NotBeNull("плашка о дополнении есть");
            notice!.Text.Should().Contain("Весы — отдельное дополнение для тарифа «Старт»");
            view.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "ScalesNoticeConnect").Should().BeTrue("и кнопка «Подключить»");

            SetPlan("standard", "Стандарт");
            view.BuildScaleList();
            UiShot.Settle(2, 20);
            view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Name == "ScalesNoticeText").Should().BeFalse("на «Стандарте» плашки нет");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task ScalesPage_Owner_Grace_ShowsBecomePaidNotice_WithDate()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, true);
        SetPlan("custom", "Прайм");
        AddonsWithoutScales();
        TariffGate.TodayOverride = () => new DateTime(2026, 12, 1);
        UserPreferences.Instance.ScalesGraceUntil = new DateTime(2026, 12, 31);
        var view = new ScaleSettingsView { OwnerSectionMode = true };
        var window = new Window { Width = 1100, Height = 800, Content = view };
        window.Show();
        UiShot.Settle(4, 30);
        try
        {
            view.RefreshPluCardVisibility();
            view.BuildScaleList();
            UiShot.Settle(2, 20);
            TariffGate.CanUseScales.Should().BeTrue("льгота идёт — функция работает");
            var notice = view.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Name == "ScalesNoticeText");
            notice.Should().NotBeNull();
            notice!.Text.Should().Contain("Весы станут платными — подключите дополнение до 31.12.2026");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ── Маркетплейс ─────────────────────────────────────────────────────────────

    private static MarketplaceItem? ScalesTile()
    {
        var source = new LocalMarketplaceCatalogSource(_ => { });
        return source.GetItems().FirstOrDefault(i => i.Id == "scales");
    }

    [AvaloniaTheory]
    [InlineData("start", "Старт")]
    [InlineData("mini", "Мини")]
    [InlineData("custom", "Прайм")]
    public async Task Marketplace_ScalesTile_IsConnectable_OnPaidPlans_WithServerPriceOnly(string code, string name)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, true);
        SetPlan(code, name);
        AddonsWithoutScales();

        var noPrice = ScalesTile();
        noPrice.Should().NotBeNull("плитка «Весы» в программе владельца на тарифе " + code);
        noPrice!.Status.Should().Be(MarketplaceStatus.Paid, "не подключено — «Платно»");
        noPrice.Price.Should().NotBeNull();
        noPrice.Price!.Amount.Should().BeNull("серверной цены нет — суммы нет (вписанных 1500 + 400 сом больше нет)");
        noPrice.Price.Label.Should().NotContain("1500").And.NotContain("400");
        noPrice.Secondary.Select(a => a.Label).Should().Contain("Подключить");
        noPrice.IconGlyph.Should().NotBeNullOrEmpty();
        noPrice.ShortDescription.Should().NotBeNullOrWhiteSpace();

        TariffApi.SetCatalogForTests(CatalogWithScales(2500m, 650m));
        var priced = ScalesTile()!;
        priced.Price!.Amount.Should().Be(2500m);
        priced.Price.MonthlyFee.Should().Be(650m);
        priced.Price.Label.Should().Contain("2500").And.Contain("650");
    }

    [AvaloniaFact]
    public async Task Marketplace_ScalesTile_OnStandard_SaysIncludedInYourPlan()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, true);
        SetPlan("standard", "Стандарт");
        AddonsWithoutScales();

        var tile = ScalesTile();
        tile.Should().NotBeNull();
        tile!.Status.Should().Be(MarketplaceStatus.Installed);
        tile.StatusText.Should().Be("Входит в ваш тариф");
        tile.Price.Should().BeNull("на «Стандарте» цены нет");

        IsOwnerProp.SetValue(null, false);
        ScalesTile().Should().BeNull("в кассе плитки нет — отправка цен на весы только в программе владельца");
    }

    [AvaloniaFact]
    public async Task Marketplace_ScalesTile_DuringGrace_NotesTheDate()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, true);
        SetPlan("start", "Старт");
        AddonsWithoutScales();
        TariffGate.TodayOverride = () => new DateTime(2026, 12, 1);
        UserPreferences.Instance.ScalesGraceUntil = new DateTime(2026, 12, 31);

        var tile = ScalesTile()!;
        tile.Status.Should().Be(MarketplaceStatus.Paid, "дополнение ещё не куплено — «Подключить» остаётся");
        tile.Note.Should().Contain("Весы станут платными — подключите дополнение до 31.12.2026");
    }

    // ── бесплатное не затронуто ───────────────────────────────────────────────────────

    [AvaloniaFact]
    public async Task WeighingAtTheTill_AndBarcodeTab_AreNotGated_OnAnyPlan()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, false);
        SetPlan("start", "Старт");
        AddonsWithoutScales();
        TariffGate.CanUseScales.Should().BeFalse("весы по сети закрыты…");

        var view = new ScaleSettingsView();
        var window = new Window { Width = 1100, Height = 800, Content = view };
        window.Show();
        UiShot.Settle(4, 30);
        try
        {
            view.RefreshPluCardVisibility();
            UiShot.Settle(2, 20);
            view.FindControl<RadioButton>("TabWeighingButton")!.IsVisible.Should().BeTrue("…а взвешивание на кассе (чтение веса со встроенных весов) работает бесплатно");
            view.FindControl<RadioButton>("TabBarcodeButton")!.IsVisible.Should().BeTrue("и «Штрих-код: вес / сумма» тоже");
            view.FindControl<RadioButton>("TabDisplayButton")!.IsVisible.Should().BeTrue();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
