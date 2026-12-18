using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-11-26, отчёт «Проверка сфер»: Д2 (хранилища сфер в реестре компании), Д4 (серверная сфера autoparts / bazaar без вопроса «Какой у вас магазин?»),
/// Д1 (причина отказа 403 вместо одной общей фразы). Без сети; настройки — общий UserPreferences.Instance, значения возвращаются.</summary>
[Collection("UserPreferences")]
public sealed class SphereReportFixesTests : IDisposable
{
    private readonly string _sphere;
    private readonly string? _detail;
    private readonly string? _seen;
    private readonly bool _wasInFile;
    private readonly AppLanguage _language;

    public SphereReportFixesTests()
    {
        var p = UserPreferences.Instance;
        _sphere = p.MarketSphere;
        _detail = p.MarketSphereDetail;
        _seen = p.MarketSphereServerSeen;
        _wasInFile = p.MarketSphereWasInFile;
        _language = p.Language;
        p.Language = AppLanguage.Russian;
    }

    public void Dispose()
    {
        var p = UserPreferences.Instance;
        p.MarketSphere = _sphere;
        p.MarketSphereDetail = _detail;
        p.MarketSphereServerSeen = _seen;
        SetWasInFile(_wasInFile);
        p.Language = _language;
        Remember("co-reset", null);
        MarketSphereSync.ResetForTests(); // 2026-11-29: признак «облако применило точную сферу» живёт весь запуск — тесты его не наследуют
    }

    private static void SetWasInFile(bool value) =>
        typeof(UserPreferences).GetProperty(nameof(UserPreferences.MarketSphereWasInFile), BindingFlags.Public | BindingFlags.Instance)!
            .GetSetMethod(nonPublic: true)!.Invoke(UserPreferences.Instance, [value]);

    private static void Remember(string company, string? sphere)
    {
        using var doc = JsonDocument.Parse(sphere is null ? "{}" : "{\"data\":{\"market_sphere\":\"" + sphere + "\"}}");
        MarketSphereSync.RememberFromCompanyJson(company, doc.RootElement);
    }

    /// <summary>2026-11-29: ответ компании целиком, как он приходит с сайта (market_sphere и market_profile).</summary>
    private static void RememberJson(string company, string json, long? readStarted = null)
    {
        using var doc = JsonDocument.Parse(json);
        MarketSphereSync.RememberFromCompanyJson(company, doc.RootElement, readStarted);
    }

    // ───────── 2026-12-04, баг С1: «Хозмаг» и «Электроника» из веба приходят отметками в features ─────────

    private static string WebJson(string marketSphere, params string[] features) =>
        "{\"market_sphere\":\"" + marketSphere + "\",\"market_profile\":null,\"features\":[" + string.Join(",", features.Select(x => "\"" + x + "\"")) + "]}";

    /// <summary>Касса уже настроена: стоит <paramref name="till"/>, от сервера в прошлый раз видела <paramref name="seen"/>.</summary>
    private static void ConfiguredTill(string till, string? seen)
    {
        FreshInstall();
        MarketSpheres.Set(till);
        UserPreferences.Instance.MarketSphereServerSeen = seen;
        SetWasInFile(true);
        MarketSphereSync.ResetForTests();
    }

    [Theory]
    [InlineData("hardware", "hozmag")]
    [InlineData("electronics", "electronics")]
    public void Web_kind_from_features_is_applied_instead_of_grocery(string kind, string profile)
    {
        ConfiguredTill("grocery", "grocery"); // сюда касса и скатывалась из-за бага
        RememberJson("co-web-" + kind, WebJson("grocery", "clients", kind + "_2026_11", "kind-main-" + kind));

        MarketSphereSync.ServerSphere.Should().Be(MarketSpheres.Grocery, "база обоих видов — grocery");
        MarketSphereSync.ServerDetail.Should().Be(profile);
        MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue();
        MarketSpheres.Profile.Id.Should().Be(profile);

        // возврат на сайте в «Продукты»: старые отметки вид не удерживают (в том числе оставшийся включённым флаг)
        MarketSphereSync.ResetForTests();
        RememberJson("co-web-" + kind, WebJson("grocery", kind + "_2026_11", "kind-main-grocery"));
        MarketSphereSync.ServerDetail.Should().BeNull();
        MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue();
        MarketSpheres.Profile.Id.Should().Be(MarketSpheres.Grocery);
    }

    [Theory]
    [InlineData("electronics_2026_11")]              // флаг без главного вида (серийные номера у обычного магазина)
    [InlineData("hardware_2026_11")]
    [InlineData("kind-main-hardware")]               // отметка без флага — вид на сайте выключен
    [InlineData("kind-main-electronics")]
    [InlineData("clients")]
    public void Without_both_marks_the_till_does_not_change(string feature)
    {
        ConfiguredTill("grocery", "grocery");
        RememberJson("co-web-none", WebJson("grocery", feature));

        MarketSphereSync.ServerDetail.Should().BeNull();
        MarketSphereSync.ApplyServerValueIfNew().Should().BeFalse();
        MarketSpheres.Profile.Id.Should().Be(MarketSpheres.Grocery);
    }

    [Fact]
    public void Web_hardware_keeps_the_chosen_stroymag()
    {
        ConfiguredTill("stroymag", "grocery");
        RememberJson("co-web-stroy", WebJson("grocery", "hardware_2026_11", "kind-main-hardware"));

        MarketSphereSync.ApplyServerValueIfNew().Should().BeFalse();
        MarketSpheres.Profile.Id.Should().Be("stroymag");

        ConfiguredTill("stroymag", "autoparts"); // и после смены на сайте «Автозапчасти → Хозмаг»
        RememberJson("co-web-stroy", WebJson("grocery", "hardware_2026_11", "kind-main-hardware"));
        MarketSphereSync.ApplyServerValueIfNew().Should().BeFalse();
        MarketSpheres.Profile.Id.Should().Be("stroymag");
    }

    [Fact]
    public void Kind_chosen_on_the_till_survives_the_first_reading_of_the_marks()
    {
        ConfiguredTill("bazaar", "grocery");
        RememberJson("co-web-manual", WebJson("grocery", "electronics_2026_11", "kind-main-electronics"));

        MarketSphereSync.ApplyServerValueIfNew().Should().BeFalse();
        MarketSpheres.Profile.Id.Should().Be("bazaar");
    }

    [Fact]
    public void Market_sphere_other_than_grocery_wins_over_old_marks()
    {
        ConfiguredTill("grocery", "grocery");
        RememberJson("co-web-clothing", WebJson("clothing", "electronics_2026_11", "kind-main-electronics"));

        MarketSphereSync.ServerSphere.Should().Be(MarketSpheres.Clothing);
        MarketSphereSync.ServerDetail.Should().BeNull();
    }

    private static void FreshInstall()
    {
        var p = UserPreferences.Instance;
        p.MarketSphere = MarketSpheres.Grocery;
        p.MarketSphereDetail = null;
        p.MarketSphereServerSeen = null;
        SetWasInFile(false);
    }

    // ───────── Д2: реестр хранилищ ─────────

    [Theory]
    [InlineData("autopart-meta.json", CompanyStoreRegistry.StoreKind.Company)]
    [InlineData("pharmacy-meta.json", CompanyStoreRegistry.StoreKind.Company)] // 2026-12-17: сфера «Аптека»
    [InlineData("volume-prices.json", CompanyStoreRegistry.StoreKind.Company)]
    [InlineData("currency-rates.json", CompanyStoreRegistry.StoreKind.Company)]
    [InlineData("receiving-pack-sizes.json", CompanyStoreRegistry.StoreKind.Company)]
    [InlineData("receiving-carcass-yield.json", CompanyStoreRegistry.StoreKind.Company)]
    [InlineData("phone-print-journal.json", CompanyStoreRegistry.StoreKind.Company)]
    [InlineData("product-merge", CompanyStoreRegistry.StoreKind.Company)]
    [InlineData("receiving-view.json", CompanyStoreRegistry.StoreKind.Terminal)]
    [InlineData("offline_auth_session.dat", CompanyStoreRegistry.StoreKind.Terminal)]
    [InlineData("CrashReports", CompanyStoreRegistry.StoreKind.Terminal)]
    public void Sphere_stores_are_in_registry(string name, CompanyStoreRegistry.StoreKind expected) =>
        CompanyStoreRegistry.Classify(name).Should().Be(expected);

    // ───────── Д4: сфера с сервера ─────────

    [Theory]
    [InlineData("autoparts", "autoparts")]
    [InlineData("bazaar", "bazaar")]
    [InlineData("bazaar_retail", "bazaar_retail")]
    [InlineData("bazaar_wholesale", "bazaar_wholesale")]
    public void Server_detail_sphere_is_remembered_on_grocery_base(string server, string detail)
    {
        Remember("co-d4-remember", server);
        MarketSphereSync.ServerSphere.Should().Be(MarketSpheres.Grocery, "по ServerSphere касса не спрашивает «Какой у вас магазин?» и держит замок вида");
        MarketSphereSync.ServerDetail.Should().Be(detail);
    }

    [Fact]
    public void Unknown_server_sphere_is_still_not_set()
    {
        Remember("co-d4-unknown", "spaceships");
        MarketSphereSync.ServerSphere.Should().BeNull();
        MarketSphereSync.ServerDetail.Should().BeNull();
    }

    [Theory]
    [InlineData("autoparts", "autoparts", AutoPartsProfile.Id)]
    [InlineData("pharmacy", "pharmacy", PharmacyProfile.Id)] // 2026-12-17: сфера «Аптека»
    [InlineData("bazaar", "bazaar", BazaarProfile.Id)]
    [InlineData("bazaar_wholesale", "bazaar_wholesale", BazaarProfile.Id)]
    public void Fresh_install_takes_detail_sphere_from_server_without_question(string server, string expectedDetail, string profileId)
    {
        FreshInstall();
        Remember("co-d4-" + server, server);

        MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue();

        var p = UserPreferences.Instance;
        p.MarketSphere.Should().Be(MarketSpheres.Grocery);
        p.MarketSphereDetail.Should().Be(expectedDetail);
        MarketSpheres.Profile.Id.Should().Be(profileId);
        p.MarketSphereServerSeen.Should().Be(server);
        if (server == "bazaar_wholesale")
            SphereSettings.GetBazaarMode().Should().Be(BazaarMode.Wholesale);
    }

    [Fact]
    public void Configured_till_keeps_its_own_choice_on_first_sight_of_detail_sphere()
    {
        FreshInstall();
        SetWasInFile(true); // касса уже настроена клиентом: выбор не затираем
        UserPreferences.Instance.MarketSphere = MarketSpheres.Clothing;
        Remember("co-d4-configured", "autoparts");

        MarketSphereSync.ApplyServerValueIfNew().Should().BeFalse();
        UserPreferences.Instance.MarketSphere.Should().Be(MarketSpheres.Clothing);
    }

    // ───────── 2026-11-29: «смена сферы магазина в вебе NurCRM не влияет в десктопе» ─────────

    [Fact]
    public void Web_hozmag_with_null_market_sphere_is_read_from_market_profile_and_applied()
    {
        FreshInstall();
        RememberJson("co-f1-hozmag", """{"market_sphere":null,"market_profile":"hozmag"}""");

        MarketSphereSync.ServerSphere.Should().Be(MarketSpheres.Grocery, "база Хозмага — grocery");
        MarketSphereSync.ServerDetail.Should().Be("hozmag");
        MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue();

        MarketSpheres.Profile.Id.Should().Be("hozmag");
        UserPreferences.Instance.MarketSphereServerSeen.Should().Be("hozmag", "«виденная» сфера — полный профиль, а не база");
        MarketSpheres.IsGroceryShop.Should().BeFalse("касса Хозмага не «Продуктовый» — автозакрытие смены в 23:59 для неё не включается");
    }

    [Theory]
    [InlineData("hozmag", "grocery", "hozmag", "hozmag")]
    [InlineData("stroymag", "grocery", "stroymag", "stroymag")]
    [InlineData("hardware", "grocery", "stroymag", "stroymag")]            // старое значение — Строймаг
    [InlineData("electronics", "grocery", "electronics", "electronics")]
    [InlineData("stationery", "grocery", "stationery", "stationery")]
    [InlineData("autoparts", "grocery", "autoparts", "autoparts")]
    [InlineData("bazaar_retail", "grocery", "bazaar_retail", "bazaar")]    // розница / опт хранятся как есть
    [InlineData("bazaar_wholesale", "grocery", "bazaar_wholesale", "bazaar")]
    [InlineData("clothing", "clothing", null, "clothing")]
    [InlineData("services", "services", null, "services")]
    public void Market_profile_gives_base_sphere_and_exact_profile(string profile, string expectedBase, string? expectedDetail, string expectedProfileId)
    {
        FreshInstall();
        RememberJson("co-f1-" + profile, "{\"market_sphere\":null,\"market_profile\":\"" + profile + "\"}");

        MarketSphereSync.ServerSphere.Should().Be(expectedBase);
        MarketSphereSync.ServerDetail.Should().Be(expectedDetail);
        MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue();
        MarketSpheres.Profile.Id.Should().Be(expectedProfileId);
    }

    [Fact]
    public void Market_profile_is_read_first_and_market_sphere_stays_the_fallback()
    {
        FreshInstall();
        // профиль и сфера не совпадают — профиль главнее (как у мобилки)
        RememberJson("co-f1-first", """{"data":{"market_sphere":"clothing","market_profile":"hozmag"}}""");
        MarketSphereSync.ServerDetail.Should().Be("hozmag");

        // старый ответ без market_profile работает как раньше
        RememberJson("co-f1-old", """{"data":{"market_sphere":"clothing"}}""");
        MarketSphereSync.ServerSphere.Should().Be(MarketSpheres.Clothing);
        MarketSphereSync.ServerDetail.Should().BeNull();
        RememberJson("co-f1-old2", """{"market_sphere":"grocery"}""");
        MarketSphereSync.ServerSphere.Should().Be(MarketSpheres.Grocery);
        RememberJson("co-f1-old3", """{"market_sphere":"autoparts"}""");
        MarketSphereSync.ServerDetail.Should().Be("autoparts");
    }

    [Theory]
    [InlineData("""{"market_sphere":null,"market_profile":"spaceships"}""", null)]          // незнакомый профиль, сферы нет — «не задан», ничего не ломается
    [InlineData("""{"market_sphere":"clothing","market_profile":"spaceships"}""", "clothing")] // незнакомый профиль — прежний путь через market_sphere
    [InlineData("""{"market_sphere":null,"market_profile":""}""", null)]
    [InlineData("""{"market_sphere":null,"market_profile":123}""", null)]
    [InlineData("""{"market_sphere":null,"market_profile":"Hoz Mag!"}""", null)]
    public void Unknown_or_broken_market_profile_does_not_break_anything(string json, string? expectedSphere)
    {
        FreshInstall();
        RememberJson("co-f1-unknown", json);
        MarketSphereSync.ServerSphere.Should().Be(expectedSphere);
        MarketSphereSync.ServerDetail.Should().BeNull();
        MarketSphereSync.ApplyServerValueIfNew().Should().Be(expectedSphere == "clothing");
    }

    [Fact]
    public void Chain_grocery_to_hozmag_and_back_to_grocery_reaches_the_till()
    {
        FreshInstall();
        // 1) сайт: «Продуктовый» — касса уже такая
        RememberJson("co-f2-chain", """{"market_sphere":"grocery","market_profile":"grocery"}""");
        MarketSphereSync.ApplyServerValueIfNew().Should().BeFalse();
        UserPreferences.Instance.MarketSphereServerSeen.Should().Be("grocery");

        // 2) сайт сменили на Хозмаг (market_sphere = null)
        RememberJson("co-f2-chain", """{"market_sphere":null,"market_profile":"hozmag"}""");
        MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue();
        MarketSpheres.Profile.Id.Should().Be("hozmag");
        UserPreferences.Instance.MarketSphereServerSeen.Should().Be("hozmag");

        // 3) сайт вернули на «Продуктовый»: база у Хозмага тоже grocery — раньше возврат пропускался
        RememberJson("co-f2-chain", """{"market_sphere":"grocery","market_profile":"grocery"}""");
        MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue();
        MarketSpheres.Profile.Id.Should().Be("grocery");
        UserPreferences.Instance.MarketSphereServerSeen.Should().Be("grocery");
        MarketSpheres.IsGroceryShop.Should().BeTrue();
    }

    [Fact]
    public void Back_to_grocery_works_even_when_the_site_answers_market_sphere_null_after_a_non_grocery_sphere()
    {
        FreshInstall();
        RememberJson("co-f2-null", """{"market_sphere":null,"market_profile":"stroymag"}""");
        MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue();
        MarketSpheres.Profile.Id.Should().Be("stroymag");

        RememberJson("co-f2-null", """{"market_sphere":null,"market_profile":"grocery"}""");
        MarketSphereSync.ServerSphere.Should().Be(MarketSpheres.Grocery, "касса уже видела не-«Продуктовый» вид — grocery без market_sphere считается возвратом");
        MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue();
        MarketSpheres.Profile.Id.Should().Be("grocery");
    }

    [Fact]
    public void Plain_grocery_profile_on_a_fresh_install_is_still_not_a_choice()
    {
        FreshInstall(); // касса ничего не видела от сервера: «grocery» без market_sphere — значение по умолчанию, окно первого выбора спрашивает, как раньше
        RememberJson("co-f2-default", """{"market_sphere":null,"market_profile":"grocery"}""");
        MarketSphereSync.ServerSphere.Should().BeNull();
        MarketSphereSync.ApplyServerValueIfNew().Should().BeFalse();
    }

    [Fact]
    public void Hozmag_stays_after_restart_when_the_server_still_says_hozmag()
    {
        FreshInstall();
        RememberJson("co-f2-restart", """{"market_sphere":null,"market_profile":"hozmag"}""");
        MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue();

        MarketSphereSync.ResetForTests(); // перезапуск: ключ применения забыт, «виденное» на диске
        RememberJson("co-f2-restart", """{"market_sphere":null,"market_profile":"hozmag"}""");
        MarketSphereSync.ApplyServerValueIfNew().Should().BeFalse("то же значение, что касса уже видела — ничего не трогаем");
        MarketSpheres.Profile.Id.Should().Be("hozmag");
    }

    [Fact]
    public void Configured_till_keeps_its_choice_on_first_sight_of_a_market_profile()
    {
        FreshInstall();
        SetWasInFile(true); // касса уже настроена клиентом: при первом знакомстве выбор не затираем (правило не менялось)
        UserPreferences.Instance.MarketSphere = MarketSpheres.Clothing;
        RememberJson("co-f1-configured", """{"market_sphere":null,"market_profile":"hozmag"}""");
        MarketSphereSync.ApplyServerValueIfNew().Should().BeFalse();
        UserPreferences.Instance.MarketSphere.Should().Be(MarketSpheres.Clothing);
        UserPreferences.Instance.MarketSphereServerSeen.Should().Be("hozmag");
    }

    [Fact]
    public void Server_sphere_wins_over_a_cloud_exact_sphere_that_the_cashier_cannot_overwrite()
    {
        FreshInstall();
        RememberJson("co-f3-cloud", """{"market_sphere":null,"market_profile":"hozmag"}""");
        MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue();
        MarketSpheres.Profile.Id.Should().Be("hozmag");

        // перезапуск: облачные общие настройки (старое значение) вернули точную сферу, касса записать своё не может (403)
        UserPreferences.Instance.MarketSphereDetail = "stroymag";
        MarketSpheres.Profile.Id.Should().Be("stroymag");
        MarketSphereSync.NoteCloudDetailApplied().Should().BeTrue("расходится с компанией — компанию надо перечитать");
        MarketSpheres.Profile.Id.Should().Be("stroymag", "2026-12-04: по прежнему ответу компании не откатываем");
        RememberJson("co-f3-cloud", """{"market_sphere":null,"market_profile":"hozmag"}""");
        MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue("свежий ответ: сервер сообщил hozmag — касса верит серверу");
        MarketSpheres.Profile.Id.Should().Be("hozmag");
    }

    [Fact] // 2026-12-04 (живая проверка 10:58): смена в вебе «Хозмаг → Электроника» — облако пришло раньше перечитанной компании
    public async Task Cloud_that_is_newer_than_the_company_is_not_rolled_back()
    {
        FreshInstall();
        RememberJson("co-f3-newer", """{"market_sphere":null,"market_profile":"hozmag"}""");
        MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue();
        var staleRead = MarketSphereSync.CompanyReadStarted(); // запрос компании ушёл до облака
        var asked = new TaskCompletionSource();
        var refresher = AccessSync.CompanyRefresher;
        AccessSync.CompanyRefresher = _ => { asked.TrySetResult(); return Task.CompletedTask; }; // «без связи»: ничего нового не пришло
        var announced = new List<string>();
        void OnApplied(string s) => announced.Add(s);
        MarketSphereSync.AppliedFromServer += OnApplied;
        try
        {
            UserPreferences.Instance.MarketSphereDetail = "electronics";
            MarketSphereSync.NoteCloudDetailApplied().Should().BeTrue();
            await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
            MarketSpheres.Profile.Id.Should().Be("electronics", "без свежей компании остаётся новое значение");

            RememberJson("co-f3-newer", """{"market_sphere":null,"market_profile":"hozmag"}""", staleRead);
            MarketSphereSync.ApplyServerValueIfNew().Should().BeFalse("ответ на запрос, начатый до облака, не откатывает");
            MarketSpheres.Profile.Id.Should().Be("electronics");

            RememberJson("co-f3-newer", """{"market_sphere":"grocery","market_profile":"electronics"}""");
            MarketSphereSync.ApplyServerValueIfNew().Should().BeFalse("касса уже в этом виде");
            MarketSpheres.Profile.Id.Should().Be("electronics");
            announced.Should().Equal(new[] { "electronics" }, "меню пересобирается и кассиру сообщается");
        }
        finally
        {
            MarketSphereSync.AppliedFromServer -= OnApplied;
            AccessSync.CompanyRefresher = refresher;
        }
    }

    [Fact]
    public void Server_sphere_wins_over_cloud_when_the_cloud_arrives_before_the_company()
    {
        FreshInstall();
        RememberJson("co-f3-first", """{"market_sphere":null,"market_profile":"hozmag"}""");
        MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue(); // запомнено «виденное» = hozmag
        MarketSphereSync.ResetForTests();                           // новый запуск

        UserPreferences.Instance.MarketSphereDetail = "stroymag";   // вход: облако применило старую точную сферу раньше, чем пришла компания
        MarketSphereSync.NoteCloudDetailApplied().Should().BeFalse("компания ещё не загружена — сравнивать не с чем");
        RememberJson("co-f3-first", """{"market_sphere":null,"market_profile":"hozmag"}""");

        MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue("то же значение, но облако его откатило — верим серверу");
        MarketSpheres.Profile.Id.Should().Be("hozmag");
    }

    [Fact]
    public void Cloud_detail_is_kept_when_the_server_has_no_explicit_sphere()
    {
        FreshInstall();
        UserPreferences.Instance.MarketSphereDetail = "stroymag";
        RememberJson("co-f3-none", """{"market_sphere":"grocery"}""");
        MarketSphereSync.NoteCloudDetailApplied().Should().BeFalse("сервер сказал «Продуктовый» (значение по умолчанию) — облачный Строймаг не трогаем");
        MarketSpheres.Profile.Id.Should().Be("stroymag");
    }

    [Fact]
    public void Applying_from_server_raises_pack_change_and_the_event_so_menus_rebuild()
    {
        FreshInstall();
        var packs = 0;
        string? announced = null;
        void OnPacks() => packs++;
        void OnApplied(string s) => announced = s;
        TariffGate.PacksChanged += OnPacks;
        MarketSphereSync.AppliedFromServer += OnApplied;
        try
        {
            RememberJson("co-f4-menu", """{"market_sphere":null,"market_profile":"stroymag"}""");
            MarketSphereSync.ApplyServerValueIfNew().Should().BeTrue();
            packs.Should().BeGreaterThan(0, "меню (Смета, Прокат, разделы сферы) пересобирается сразу — программа владельца слушает PacksChanged");
            announced.Should().Be("stroymag");
        }
        finally
        {
            TariffGate.PacksChanged -= OnPacks;
            MarketSphereSync.AppliedFromServer -= OnApplied;
        }
    }

    [Fact]
    public void Hozmag_till_is_not_a_grocery_shop_for_midnight_shift_close()
    {
        FreshInstall();
        MarketSpheres.IsGroceryShop.Should().BeTrue();
        RememberJson("co-f4-midnight", """{"market_sphere":null,"market_profile":"hozmag"}""");
        MarketSphereSync.ApplyServerValueIfNew();
        MarketSpheres.IsGroceryShop.Should().BeFalse("автозакрытие смены в 23:59 — только у «Продуктового» (решение владельца)");
    }

    // ───────── Д1: причина отказа 403 ─────────

    private static ApiException Forbidden(string json) => new("raw", 403, JsonDocument.Parse(json).RootElement.Clone());

    [Fact]
    public void Forbidden_without_reason_keeps_general_text()
    {
        var general = ServerOutageMonitor.FriendlyError(new ApiException("raw", 403));
        general.Should().StartWith("Нет права на это действие").And.NotContain("Причина");
        ServerOutageMonitor.FriendlyError(Forbidden("""{"code":"permission_denied"}""")).Should().Be(general);
    }

    [Fact]
    public void Forbidden_with_server_detail_shows_reason()
    {
        var text = ServerOutageMonitor.FriendlyError(Forbidden("""{"code":"permission_denied","detail":"Возврат по этому чеку закрыт правилом компании."}"""));
        text.Should().StartWith("Нет права на это действие").And.Contain("Причина: Возврат по этому чеку закрыт правилом компании.");
    }

    [Fact]
    public void Forbidden_hides_technical_detail()
    {
        var text = ServerOutageMonitor.FriendlyError(Forbidden("""{"code":"permission_denied","detail":"NullReferenceException at Return.cs:42"}"""));
        text.Should().NotContain("Exception").And.NotContain("Причина");
    }

    [Theory]
    [InlineData("plan_limit")]
    [InlineData("plan_client_not_allowed")]
    public void Forbidden_by_plan_shows_plan_reason_in_all_languages(string code)
    {
        var ex = Forbidden("{\"code\":\"" + code + "\",\"detail\":\"Plan blocked\"}");
        var ru = ServerOutageMonitor.FriendlyError(ex);
        ru.Should().Contain("тариф").And.NotContain("Нет права на это действие");
        var seen = new HashSet<string> { ru };
        foreach (var lang in new[] { AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UserPreferences.Instance.Language = lang;
            var text = ServerOutageMonitor.FriendlyError(ex);
            text.Should().NotBeNullOrWhiteSpace();
            seen.Add(text).Should().BeTrue("текст для " + lang + " должен отличаться от остальных");
        }
    }
}
