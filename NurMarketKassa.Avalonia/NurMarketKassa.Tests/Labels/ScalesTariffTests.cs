using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Labels;

/// <summary>2026-11-30 (задача I, решение владельца): «Весы» (отправка цен/PLU на весы) входят в «Стандарт»; на «Старте», «Мини» и «Своё» — отдельное дополнение. Решаем по КОДУ тарифа (capabilities.plan.code),
/// не по имени: у «Своё» имя «Прайм» — по имени оно «Старт» не было и весы там были бесплатными. Открыто, если: тариф «Стандарт» или неизвестный код; куплено (ключ, kassa-scales на сервере, пакет scales у компании);
/// список дополнений ещё не получен (не закрываем — как у редактора этикеток); идёт льгота 30 дней для тех, кто уже пользовался. Образец — LabelEditorTariffTests.
/// Список addons подаётся через файл кэша server-addons.json во временной папке (как после перезапуска), сети нет.</summary>
[Collection("ServerAddonsStatic")]
public sealed class ScalesTariffTests : IDisposable
{
    private const string CompanyId = "c-scales-tariff";
    private static readonly DateTime Today = new(2026, 12, 1);

    private readonly CompanyDto? _previousCompany = CompanyInfoService.LastCompany;
    private readonly string? _previousAccount = UserPreferences.Instance.LastDataAccountKey;
    private readonly string? _previousPlan = UserPreferences.Instance.LastKnownPlanName;
    private readonly string? _previousPlanCode = UserPreferences.Instance.LastKnownPlanCode; // 2026-12-26 (Б1): тариф прошлого входа — по компании
    private readonly string? _previousPlanKey = UserPreferences.Instance.LastKnownPlanCompanyKey;
    private readonly bool _previousKey = UserPreferences.Instance.IsKeyUnlocked("scales");
    private readonly DateTime? _previousGrace = UserPreferences.Instance.ScalesGraceUntil;
    private readonly TariffCatalog? _previousCatalog = TariffApi.CachedCatalog;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-scl-" + Guid.NewGuid().ToString("N")[..8]);

    public ScalesTariffTests()
    {
        Directory.CreateDirectory(_dir);
        ServerAddons.DirOverride = _dir;
        ServerAddons.ResetMemory(); // «списка addons ещё нет»
        UserPreferences.Instance.LastDataAccountKey = AppPaths.CompanyKey(CompanyId);
        // 2026-12-26 (Б1): тариф, сохранённый прошлым тестом этой же компании (RememberPlan пишет имя, код и ключ), не наследуется.
        UserPreferences.Instance.LastKnownPlanName = null;
        UserPreferences.Instance.LastKnownPlanCode = null;
        UserPreferences.Instance.LastKnownPlanCompanyKey = null;
        UserPreferences.Instance.ScalesUnlocked = false; // только ключ; серверная часть берётся из списка
        UserPreferences.Instance.ScalesGraceUntil = null;
        TariffGate.TodayOverride = () => Today;
        TariffGate.SaveSettings = () => { }; // файл настроек тестового прогона не трогаем
        TariffGate.ScalesInUseProbe = null; // «приложение ещё не сказало» — льготу не решаем
        TariffApi.SetCatalogForTests(null);
    }

    private static void SetCompany(string? planName, params string[] features) =>
        typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!
            .SetValue(null, new CompanyDto { Id = CompanyId, SubscriptionPlanName = planName, Features = features.ToList() });

    /// <summary>Тариф по КОДУ сервера (capabilities.plan); имя — как отдаёт сервер (у custom — «Прайм»).</summary>
    private static void SetPlan(string code, string name)
    {
        SetCompany(name);
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null, new PlanLimits(null, null, null), null, null));
    }

    private void LoadAddons(string itemsJson)
    {
        var json = "{\"v\":1,\"account\":\"" + AppPaths.CompanyKey(CompanyId) + "\",\"loadedAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\",\"items\":[" + itemsJson + "]}";
        File.WriteAllText(Path.Combine(_dir, "server-addons.json"), json);
        ServerAddons.ReloadFromDiskForStand();
    }

    // ── код тарифа × куплено / нет / ответа сервера нет ────────────────────────────

    [Theory]
    [InlineData("standard", "Стандарт")]
    [InlineData("business", "Бизнес")] // неизвестный код — как «Стандарт»
    public void Standard_and_unknown_code_include_the_scales(string code, string name)
    {
        SetPlan(code, name);
        LoadAddons(""); // список загружен, kassa-scales в нём нет

        TariffGate.ScalesIncludedInPlan.Should().BeTrue();
        TariffGate.CanUseScales.Should().BeTrue($"весы входят в тариф «{name}»");
    }

    [Theory]
    [InlineData("mini", "Мини")]
    [InlineData("custom", "Прайм")] // у «Своё» сервер отдаёт имя «Прайм»
    public void Start_mini_custom_without_the_addon_are_closed(string code, string name)
    {
        SetPlan(code, name);
        LoadAddons("{\"code\":\"kassa-loyalty\",\"active\":true}"); // список есть, весов в нём нет

        TariffGate.ScalesIncludedInPlan.Should().BeFalse();
        TariffGate.CanUseScales.Should().BeFalse($"на тарифе «{name}» весы — отдельное дополнение");
    }

    [Theory]
    [InlineData("mini", "Мини")]
    [InlineData("custom", "Прайм")]
    public void Paid_plans_with_the_server_addon_or_key_or_pack_are_open(string code, string name)
    {
        SetPlan(code, name);
        foreach (var source in new[] { "tariff", "addon", "trial", "key", "gift", "support" })
        {
            LoadAddons("{\"code\":\"kassa-scales\",\"active\":true,\"source\":\"" + source + "\"}");
            TariffGate.CanUseScales.Should().BeTrue($"kassa-scales активен (source={source}, тариф {code})");
        }

        LoadAddons("{\"code\":\"kassa-loyalty\",\"active\":true}");
        TariffGate.CanUseScales.Should().BeFalse();
        UserPreferences.Instance.ScalesUnlocked = true; // серийный ключ
        TariffGate.CanUseScales.Should().BeTrue($"куплено ключом (тариф {code})");
        UserPreferences.Instance.ScalesUnlocked = false;
        SetCompany(name, "scales"); // пакет scales у компании на сервере («Своё»)
        TariffGate.CanUseScales.Should().BeTrue($"пакет scales у компании (тариф {code})");
    }

    [Theory]
    [InlineData("mini", "Мини")]
    [InlineData("custom", "Прайм")]
    public void Paid_plans_with_inactive_or_expired_addon_are_closed(string code, string name)
    {
        SetPlan(code, name);
        LoadAddons("{\"code\":\"kassa-scales\",\"active\":false}");
        TariffGate.CanUseScales.Should().BeFalse("addon выключен");

        LoadAddons("{\"code\":\"kassa-scales\",\"active\":true,\"until\":\"2020-01-01\"}");
        TariffGate.CanUseScales.Should().BeFalse("срок addon вышел");
    }

    [Theory]
    [InlineData("start", "Старт")]
    [InlineData("mini", "Мини")]
    [InlineData("custom", "Прайм")]
    public void Paid_plans_without_the_addons_list_are_open_so_offline_clients_are_not_blocked(string code, string name)
    {
        SetPlan(code, name); // список не загружен (ResetMemory в конструкторе)

        TariffGate.CanUseScales.Should().BeTrue("нет ответа сервера — не блокируем (как у редактора этикеток)");
    }

    [Fact]
    public void Addons_list_of_another_company_does_not_count_as_loaded()
    {
        SetPlan("start", "Старт");
        var json = "{\"v\":1,\"account\":\"" + AppPaths.CompanyKey("c-other") + "\",\"loadedAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\",\"items\":[]}";
        File.WriteAllText(Path.Combine(_dir, "server-addons.json"), json);
        ServerAddons.ReloadFromDiskForStand();

        TariffGate.CanUseScales.Should().BeTrue("чужой кэш — для этой компании списка нет");
    }

    // ── 2026-12-16 (решение владельца «верни весы в программу кассира»): весы в кассе ─────────────────

    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;

    private static void ModuleLabelsScales(bool enabled)
    {
        var json = "{\"plan\":\"start\",\"items\":[{\"id\":\"labels_scales\",\"enabled\":" + (enabled ? "true" : "false") + ",\"source\":\"purchased\",\"free_on_plan\":false}]}";
        using var doc = JsonDocument.Parse(json);
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(doc.RootElement.Clone()));
    }

    [Fact]
    public void Standard_has_the_scales_in_the_kassa_without_buying_the_module()
    {
        SetPlan("standard", "Стандарт");
        LoadAddons("{\"code\":\"kassa-loyalty\",\"active\":true}"); // модуль «Этикетки и весы» не куплен

        TariffGate.ScalesInKassa.Should().BeTrue("«Стандарт»: весы входят в тариф и работают и в кассе");
        TariffGate.ScalesSendingHere.Should().BeTrue();
        TariffGate.ScalesStandardInKassa.Should().BeTrue();
        TariffGate.ScalesPlanForKassa.Should().BeFalse("покупать нечего");
        TariffGate.ScalesTextsNameKassa.Should().BeTrue("страница Маркетплейса называет и кассу");
    }

    [Fact]
    public void Standard_scales_in_the_kassa_wait_until_the_plan_is_known()
    {
        ServerCapabilities.SetPlanForTests(null);
        typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!.SetValue(null, null);
        UserPreferences.Instance.LastKnownPlanName = null;
        var seen = UserPreferences.Instance.StandardPlanCompanyKey;
        UserPreferences.Instance.StandardPlanCompanyKey = null;
        try
        {
            TariffGate.CurrentPlanCode.Should().BeNull();
            TariffGate.CanUseScales.Should().BeTrue("тариф не получен — не закрываем (как было)");
            TariffGate.ScalesInKassa.Should().BeFalse("но «касса на Старте» не должна на миг получить окно отправки, пока тариф не известен");

            UserPreferences.Instance.StandardPlanCompanyKey = UserPreferences.Instance.LastDataAccountKey; // в прошлый вход компания была на «Стандарте»
            TariffGate.ScalesInKassa.Should().BeTrue();
        }
        finally
        {
            UserPreferences.Instance.StandardPlanCompanyKey = seen;
        }
    }

    [Theory]
    [InlineData("mini", "Мини")]
    [InlineData("custom", "Прайм")]
    public void Paid_plans_have_the_scales_in_the_kassa_only_with_the_labels_scales_module(string code, string name)
    {
        var dir = Path.Combine(_dir, "modules");
        Directory.CreateDirectory(dir);
        FuncModules.DirOverride = dir;
        try
        {
            SetPlan(code, name);
            LoadAddons("{\"code\":\"kassa-loyalty\",\"active\":true}");

            ModuleLabelsScales(enabled: false);
            TariffGate.ScalesInKassa.Should().BeFalse($"«{name}» без модуля «Этикетки и весы» — окна отправки в кассе нет");
            TariffGate.ScalesPlanForKassa.Should().BeTrue("значит, пункт меню ведёт на плитку модуля");

            ModuleLabelsScales(enabled: true);
            TariffGate.ScalesInKassa.Should().BeTrue($"«{name}» с модулем «Этикетки и весы» — окно «Весы» открывается и в кассе");
            TariffGate.ScalesSendingHere.Should().BeTrue();
        }
        finally
        {
            FuncModules.Reset();
            FuncModules.DirOverride = null;
        }
    }

    [Fact]
    public void Owner_program_is_unchanged_scales_there_follow_the_tariff_only()
    {
        var was = AppMode.IsOwner;
        IsOwnerProp.SetValue(null, true);
        try
        {
            SetPlan("standard", "Стандарт");
            LoadAddons("");
            TariffGate.ScalesInKassa.Should().BeFalse("«в кассе» — понятие кассы; программа владельца считает свой путь");
            TariffGate.ScalesStandardInKassa.Should().BeFalse();
            TariffGate.ScalesSendingHere.Should().BeTrue("в программе владельца отправка есть всегда");
            TariffGate.ScalesSetupHere.Should().BeTrue();

            SetPlan("mini", "Мини");
            LoadAddons("{\"code\":\"kassa-loyalty\",\"active\":true}");
            TariffGate.ScalesSendingHere.Should().BeTrue();
            TariffGate.CanUseScales.Should().BeFalse("на «Мини» без дополнения окно в программе владельца по-прежнему закрыто — замок как был");
        }
        finally
        {
            IsOwnerProp.SetValue(null, was);
        }
    }

    // ── код важнее имени; запасной путь по имени ─────────────────────────────────────

    [Fact]
    public void Plan_code_wins_over_the_plan_name()
    {
        SetPlan("standard", "Старт"); // код — «Стандарт», имя — «Старт» (так не бывает, но решает код)
        LoadAddons("");
        TariffGate.CurrentPlanCode.Should().Be("standard");
        TariffGate.CanUseScales.Should().BeTrue();

        SetPlan("custom", "Стандарт"); // имя «Стандарт», код — «Своё»
        TariffGate.CurrentPlanCode.Should().Be("custom");
        TariffGate.CanUseScales.Should().BeFalse("по имени «Стандарт» весы были бы бесплатны — решает код");
    }

    [Theory]
    [InlineData("Старт", "start", true)]
    [InlineData("Мини", "mini", false)]
    [InlineData("Своё", "custom", false)]
    [InlineData("Прайм", "custom", false)]
    [InlineData("Стандарт", "standard", true)]
    [InlineData("Бизнес", null, true)] // незнакомое имя — тариф неизвестен, не закрываем
    public void Without_capabilities_plan_the_code_comes_from_the_known_names(string name, string? expectedCode, bool open)
    {
        ServerCapabilities.SetPlanForTests(null); // capabilities ещё нет
        SetCompany(name);
        LoadAddons("");

        TariffGate.CurrentPlanCode.Should().Be(expectedCode);
        TariffGate.CanUseScales.Should().Be(open);
    }

    [Fact]
    public void Unknown_tariff_is_open_when_neither_company_nor_plan_is_loaded()
    {
        ServerCapabilities.SetPlanForTests(null);
        typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!.SetValue(null, null);
        UserPreferences.Instance.LastKnownPlanName = null;

        TariffGate.CurrentPlanCode.Should().BeNull();
        TariffGate.CanUseScales.Should().BeTrue("тариф ещё не получен — не закрываем");
    }

    [Fact]
    public void Plan_name_comes_from_the_server_catalog_when_it_is_known()
    {
        TariffApi.SetCatalogForTests(new TariffCatalog(
            new[] { new TariffPlan("custom", "Своё", 2100m, "start") }, Array.Empty<TariffPack>()));
        SetPlan("custom", "Прайм");

        TariffGate.CurrentPlanDisplayName.Should().Be("Своё", "в окнах — название из каталога тарифов (у «Своё» сервер отдаёт «Прайм» в capabilities)");
    }

    // ── льгота 30 дней ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("mini", "Мини")]
    [InlineData("custom", "Прайм")]
    public void Grace_is_today_plus_30_days_for_those_who_already_use_scales(string code, string name)
    {
        SetPlan(code, name);
        LoadAddons("{\"code\":\"kassa-loyalty\",\"active\":true}"); // дополнение не куплено
        TariffGate.ScalesInUseProbe = () => true; // label-scales.json: адрес / автоотправка / отправленные товары

        TariffGate.CanUseScales.Should().BeTrue("льгота выдана при первой же проверке");

        UserPreferences.Instance.ScalesGraceUntil.Should().Be(Today.AddDays(30));
        TariffGate.ScalesGraceActive.Should().BeTrue();
        TariffGate.ScalesGraceUntilDate.Should().Be(Today.AddDays(30));
    }

    [Fact]
    public void Grace_works_until_its_date_inclusive_and_then_the_scales_are_closed()
    {
        SetPlan("mini", "Мини");
        LoadAddons("{\"code\":\"kassa-loyalty\",\"active\":true}");
        TariffGate.ScalesInUseProbe = () => true;
        TariffGate.CanUseScales.Should().BeTrue();
        var until = UserPreferences.Instance.ScalesGraceUntil!.Value;

        TariffGate.TodayOverride = () => until;
        TariffGate.CanUseScales.Should().BeTrue("в последний день льготы всё ещё работает");

        TariffGate.TodayOverride = () => until.AddDays(1);
        TariffGate.CanUseScales.Should().BeFalse("после даты закрыто");
        TariffGate.ScalesGraceActive.Should().BeFalse();
        TariffGate.ScalesGraceUntilDate.Should().BeNull();
    }

    [Fact]
    public void Grace_is_not_repeated_after_it_ends()
    {
        SetPlan("mini", "Мини");
        LoadAddons("{\"code\":\"kassa-loyalty\",\"active\":true}");
        TariffGate.ScalesInUseProbe = () => true;
        TariffGate.CanUseScales.Should().BeTrue();
        var until = UserPreferences.Instance.ScalesGraceUntil!.Value;

        TariffGate.TodayOverride = () => until.AddDays(5);
        TariffGate.CanUseScales.Should().BeFalse();
        TariffGate.EnsureScalesGraceDecided().Should().BeFalse("решено один раз");
        UserPreferences.Instance.ScalesGraceUntil.Should().Be(until, "дата не сдвигается и не выдаётся заново");
    }

    [Fact]
    public void Those_who_never_used_scales_get_no_grace_and_it_does_not_appear_later()
    {
        SetPlan("mini", "Мини");
        LoadAddons("{\"code\":\"kassa-loyalty\",\"active\":true}");
        TariffGate.ScalesInUseProbe = () => false; // весы не настроены

        TariffGate.CanUseScales.Should().BeFalse("новым клиентам — замок сразу");
        TariffGate.ScalesGraceActive.Should().BeFalse();
        UserPreferences.Instance.ScalesGraceUntil.Should().NotBeNull("«решено: льготы нет» записано — повторно не решаем");

        TariffGate.ScalesInUseProbe = () => true; // потом настроили весы — льготы всё равно нет
        TariffGate.CanUseScales.Should().BeFalse();
        TariffGate.EnsureScalesGraceDecided().Should().BeFalse();
    }

    [Fact]
    public void Standard_gets_no_grace_and_nothing_is_written()
    {
        SetPlan("standard", "Стандарт");
        LoadAddons("");
        TariffGate.ScalesInUseProbe = () => true;

        TariffGate.CanUseScales.Should().BeTrue();
        TariffGate.EnsureScalesGraceDecided().Should().BeFalse();
        UserPreferences.Instance.ScalesGraceUntil.Should().BeNull("«Стандарт» льготу не получает и настройки не меняет");
    }

    [Fact]
    public void Purchased_addon_needs_no_grace()
    {
        SetPlan("custom", "Прайм");
        LoadAddons("{\"code\":\"kassa-scales\",\"active\":true,\"source\":\"addon\"}");
        TariffGate.ScalesInUseProbe = () => true;

        TariffGate.CanUseScales.Should().BeTrue();
        TariffGate.EnsureScalesGraceDecided().Should().BeFalse();
        UserPreferences.Instance.ScalesGraceUntil.Should().BeNull();
    }

    [Fact]
    public void Grace_is_not_decided_while_the_addons_list_or_the_app_probe_is_missing()
    {
        SetPlan("start", "Старт"); // список addons не получен
        TariffGate.ScalesInUseProbe = () => true;
        TariffGate.EnsureScalesGraceDecided().Should().BeFalse("не знаем, куплено ли дополнение");
        UserPreferences.Instance.ScalesGraceUntil.Should().BeNull();
        TariffGate.CanUseScales.Should().BeTrue("и при этом не закрываем");

        LoadAddons("{\"code\":\"kassa-loyalty\",\"active\":true}");
        TariffGate.ScalesInUseProbe = null; // приложение ещё не сказало, настроены ли весы
        TariffGate.EnsureScalesGraceDecided().Should().BeFalse();
        UserPreferences.Instance.ScalesGraceUntil.Should().BeNull();
    }

    // ── поле в user-settings.json необязательное ────────────────────────────────────────

    [Fact]
    public void Old_settings_file_without_the_grace_field_reads_as_null_and_the_new_field_roundtrips()
    {
        var dtoType = typeof(UserPreferences).GetNestedType("UserPreferencesDto", BindingFlags.NonPublic)!;
        var options = (JsonSerializerOptions)typeof(UserPreferences).GetField("JsonOpt", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var prop = dtoType.GetProperty("ScalesGraceUntil")!;

        var old = JsonSerializer.Deserialize("{\"ScalesUnlocked\":true}", dtoType, options)!;
        prop.GetValue(old).Should().BeNull("в файле от прежней версии поля нет — льгота ещё не решалась");

        var withField = JsonSerializer.Deserialize("{\"ScalesGraceUntil\":\"2026-12-31T00:00:00\"}", dtoType, options)!;
        ((DateTime?)prop.GetValue(withField)).Should().Be(new DateTime(2026, 12, 31));
    }

    public void Dispose()
    {
        ServerAddons.DirOverride = null;
        ServerAddons.ResetMemory();
        ServerCapabilities.SetPlanForTests(null);
        TariffGate.TodayOverride = null;
        TariffGate.ScalesInUseProbe = null;
        TariffGate.SaveSettings = () => UserPreferences.Instance.SaveToDisk();
        TariffApi.SetCatalogForTests(_previousCatalog);
        typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!.SetValue(null, _previousCompany);
        UserPreferences.Instance.LastDataAccountKey = _previousAccount;
        UserPreferences.Instance.LastKnownPlanName = _previousPlan;
        UserPreferences.Instance.LastKnownPlanCode = _previousPlanCode;
        UserPreferences.Instance.LastKnownPlanCompanyKey = _previousPlanKey;
        UserPreferences.Instance.ScalesUnlocked = _previousKey;
        UserPreferences.Instance.ScalesGraceUntil = _previousGrace;
        try { Directory.Delete(_dir, true); } catch { }
    }
}
