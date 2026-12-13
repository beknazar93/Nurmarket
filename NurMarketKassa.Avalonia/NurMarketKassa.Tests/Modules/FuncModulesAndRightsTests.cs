using System.Net.Http;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;

namespace NurMarketKassa.Tests.Modules;

/// <summary>2026-12-07: платные модули-функции (users/func-modules/), новые права (users/permissions/me/ и catalog/), 403 module_off. Заглушка WireMock, формы — по описанию сервера.</summary>
[Collection("UserPreferences")]
public sealed class FuncModulesAndRightsTests : IDisposable
{
    private const string FuncJson = """
        {"plan":"start","legacy_days":60,"free_features":[],"items":[
          {"id":"stock_pro","name":{"ru":"Склад Pro","en":"Warehouse Pro","ky":"Склад Pro","tr":"Depo Pro","uz":"Ombor Pro"},"description":{"ru":"Ревизия","en":"Stock count"},
           "monthly":0,"price_start":200,"free_on_plan":false,"enabled":false,"source":"off","until":null,"permissions":["can_count_blind","can_store_check"]},
          {"id":"purchasing","name":{"ru":"Закупки"},"monthly":"300.00","price_start":300,"free_on_plan":false,"enabled":true,"source":"legacy","until":"2027-02-05","permissions":[]},
          {"id":"ai_nur","name":{"ru":"ИИ Нур"},"free_on_plan":true,"enabled":true,"source":"default"}]}
        """;

    private const string MeJson = """
        {"privileged":false,"modules":{"stock_pro":{"enabled":false,"source":"off","until":null}},"permissions":{
          "can_store_check":{"granted":false,"explicit":true,"module":"stock_pro","module_on":true,"allowed":false},
          "can_consignment":{"granted":false,"explicit":false,"module":"purchasing","module_on":true,"allowed":false},
          "can_use_ai":{"granted":true,"explicit":false,"module":"ai_nur","module_on":false,"allowed":false}}}
        """;

    private readonly FakeNurCrmServer _server = new();
    private readonly string? _account = UserPreferences.Instance.LastDataAccountKey;
    private readonly AppLanguage _lang = UserPreferences.Instance.Language;
    private readonly Func<JsonElement>? _user = EmployeeAccessGate.CurrentUserProvider;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-funcmod-" + Guid.NewGuid().ToString("N")[..8]); // 2026-12-11: кэш на диске — во временной папке

    public FuncModulesAndRightsTests()
    {
        UserPreferences.Instance.Language = AppLanguage.Russian;
        UserPreferences.Instance.LastDataAccountKey = "c:func-modules-test";
        User("""{"id":"u2","role":"cashier"}""");
        Directory.CreateDirectory(_dir);
        FuncModules.DirOverride = _dir;
        FuncModules.Reset();
        FuncRights.Reset();
    }

    public void Dispose()
    {
        FuncModules.Reset();
        FuncModules.DirOverride = null;
        FuncRights.Reset();
        try { Directory.Delete(_dir, true); } catch { }
        EmployeeAccessGate.CurrentUserProvider = _user;
        UserPreferences.Instance.LastDataAccountKey = _account;
        UserPreferences.Instance.Language = _lang;
        _server.Dispose();
    }

    private static JsonElement Json(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static void User(string json)
    {
        var user = Json(json);
        EmployeeAccessGate.CurrentUserProvider = () => user;
    }

    private async Task<NurMarketApiClient> LoginAsync()
    {
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = _server.Url });
        await api.LoginAsync("owner@test.kg", "12345678");
        return api;
    }

    // ───────────── модули-функции ─────────────

    [Fact]
    public void FuncModules_Parse_ReadsPriceSourceUntilAndNamesByLanguage()
    {
        var snap = FuncModulesSnapshot.Parse(Json(FuncJson))!;

        snap.LegacyDays.Should().Be(60);
        snap.Items.Should().HaveCount(3);
        var stock = snap.Item("stock_pro")!;
        stock.Price.Should().Be(200m, "monthly = 0 — берём price_start");
        stock.Enabled.Should().BeFalse();
        stock.Permissions.Should().Equal("can_count_blind", "can_store_check");
        stock.Name.Should().Be("Склад Pro");
        UserPreferences.Instance.Language = AppLanguage.English;
        stock.Name.Should().Be("Warehouse Pro");
        stock.Description.Should().Be("Stock count");
        snap.Item("purchasing")!.Source.Should().Be("legacy");
        snap.Item("purchasing")!.Until!.Value.Date.Should().Be(new DateTime(2027, 2, 5));
        snap.Item("purchasing")!.Price.Should().Be(300m);
        snap.Item("ai_nur")!.Price.Should().BeNull("цену не придумываем");
    }

    // 2026-12-11 (ответ Умара 11.12): поле payment_required у модуля; нет поля (старый сервер) — false.
    [Fact]
    public void FuncModules_Parse_ReadsPaymentRequired()
    {
        var snap = FuncModulesSnapshot.Parse(Json("""
            {"plan":"start","items":[
              {"id":"stock_pro","monthly":"100.00","free_on_plan":false,"enabled":false,"source":"off","payment_required":true},
              {"id":"purchasing","monthly":"300.00","free_on_plan":false,"enabled":false,"source":"off","payment_required":false},
              {"id":"branches","monthly":"300.00","enabled":true,"source":"purchased","until":"2027-01-10"}]}
            """))!;

        snap.Item("stock_pro")!.PaymentRequired.Should().BeTrue();
        snap.Item("purchasing")!.PaymentRequired.Should().BeFalse();
        snap.Item("branches")!.PaymentRequired.Should().BeFalse("поля нет — не требуем оплату");
        snap.Item("branches")!.Source.Should().Be("purchased");
    }

    [Fact]
    public async Task FuncModules_OldServer_GivesNothing_AndErrorKeepsLastAnswer()
    {
        var api = await LoginAsync();
        (await FuncModules.RefreshAsync(api, force: true)).Should().BeFalse("адреса нет — 404");
        FuncModules.Snapshot.Should().BeNull();

        _server.Json("GET", "/api/users/func-modules/", 200, FuncJson);
        (await FuncModules.RefreshAsync(api, force: true)).Should().BeTrue();
        FuncModules.Snapshot!.Items.Should().HaveCount(3);

        _server.Server.Reset();
        _server.Error("GET", "/api/users/func-modules/", 500);
        await FuncModules.RefreshAsync(api, force: true);
        FuncModules.Snapshot.Should().NotBeNull("сбой сервера не прячет уже показанное");

        UserPreferences.Instance.LastDataAccountKey = "c:other";
        FuncModules.Snapshot.Should().BeNull("другая компания");
    }

    // 2026-12-11: кэш на диске — без интернета при запуске включённый модуль не пропадает.
    [Fact]
    public async Task FuncModules_DiskCache_SurvivesRestartWithoutInternet_AndStaysPerCompany()
    {
        var api = await LoginAsync();
        _server.Json("GET", "/api/users/func-modules/", 200, FuncJson);
        (await FuncModules.RefreshAsync(api, force: true)).Should().BeTrue();

        FuncModules.Reset(); // «перезапуск»: память пуста, ответа сервера ещё нет
        var cached = FuncModules.Snapshot;
        cached.Should().NotBeNull("ответ прочитан с диска");
        cached!.Items.Should().HaveCount(3);
        cached.Item("purchasing")!.Enabled.Should().BeTrue();
        cached.Item("purchasing")!.Until!.Value.Date.Should().Be(new DateTime(2027, 2, 5));
        cached.Item("stock_pro")!.Price.Should().Be(200m);

        FuncModules.Reset();
        UserPreferences.Instance.LastDataAccountKey = "c:other";
        FuncModules.Snapshot.Should().BeNull("кэш — по компании, чужая его не видит");
    }

    [Fact]
    public async Task FuncModules_OldServer404_ErasesDiskCache()
    {
        var api = await LoginAsync();
        _server.Json("GET", "/api/users/func-modules/", 200, FuncJson);
        await FuncModules.RefreshAsync(api, force: true);

        _server.Server.Reset();
        _server.Error("GET", "/api/users/func-modules/", 404);
        (await FuncModules.RefreshAsync(api, force: true)).Should().BeFalse();
        FuncModules.Snapshot.Should().BeNull();

        FuncModules.Reset();
        FuncModules.Snapshot.Should().BeNull("сервер модулей не знает — старый кэш не воскресает");
    }

    // ───────────── новые права ─────────────

    private static bool Denied(string me, string user, string code) => FuncRights.Decide(FuncRights.Me.Parse(Json(me)), Json(user), code);

    [Fact]
    public void Rights_OnlyExplicitFalseForbids()
    {
        const string cashier = """{"id":"u2","role":"cashier"}""";
        Denied(MeJson, cashier, "can_store_check").Should().BeTrue("явный запрет");
        Denied(MeJson, cashier, "can_consignment").Should().BeFalse("не задано — берётся из старого права");
        Denied(MeJson, cashier, "can_use_ai").Should().BeFalse("выключенный модуль ничего не закрывает");
        Denied(MeJson, cashier, "can_merge_duplicates").Should().BeFalse("права нет в ответе");
        FuncRights.Decide(null, Json(cashier), "can_store_check").Should().BeFalse("ответа нет");
        Denied(MeJson, """{"id":"u2","role":"cashier","can_consignment":false}""", "can_consignment").Should().BeTrue("в профиле поле явно false");
    }

    [Fact]
    public void Rights_ExplicitAsValue_IsUnderstoodToo()
    {
        const string me = """{"privileged":false,"permissions":{"can_store_check":{"granted":false,"explicit":false},"can_consignment":{"granted":false,"explicit":null}}}""";
        Denied(me, """{"role":"cashier"}""", "can_store_check").Should().BeTrue();
        Denied(me, """{"role":"cashier"}""", "can_consignment").Should().BeFalse();
    }

    [Theory]
    [InlineData("""{"role":"owner"}""")]
    [InlineData("""{"role":"admin"}""")]
    [InlineData("""{"user":{"id":"u1","role":"owner"}}""")]
    public void Rights_OwnerAndAdminAreNeverLocked(string user) => Denied(MeJson, user, "can_store_check").Should().BeFalse();

    [Fact]
    public void Rights_PrivilegedAnswer_NeverForbids() =>
        Denied(MeJson.Replace("\"privileged\":false", "\"privileged\":true"), """{"role":"cashier"}""", "can_store_check").Should().BeFalse();

    [Fact]
    public async Task Rights_FromServer_AndOldServer_AndOtherUser()
    {
        var api = await LoginAsync();
        await FuncRights.RefreshAsync(api, force: true);
        FuncRights.IsDenied(FuncRights.StoreCheck).Should().BeFalse("старый сервер — 404");

        _server.Json("GET", "/api/users/permissions/me/", 200, MeJson);
        await FuncRights.RefreshAsync(api, force: true);
        FuncRights.IsDenied(FuncRights.StoreCheck).Should().BeTrue();
        FuncRights.DeniedMessage(FuncRights.StoreCheck).Should().Contain("Проверка магазина");

        _server.Server.Reset();
        _server.Error("GET", "/api/users/permissions/me/", 500);
        await FuncRights.RefreshAsync(api, force: true);
        FuncRights.IsDenied(FuncRights.StoreCheck).Should().BeTrue("обрыв связи последний запрет не снимает");

        User("""{"id":"u3","role":"cashier"}""");
        FuncRights.IsDenied(FuncRights.StoreCheck).Should().BeFalse("ответ получен для другого сотрудника");
    }

    [Fact]
    public async Task Rights_OwnerIsNotEvenAsked()
    {
        var api = await LoginAsync();
        User("""{"id":"u1","role":"owner"}""");
        await FuncRights.RefreshAsync(api, force: true);
        _server.Server.LogEntries.Should().NotContain(e => e.RequestMessage.Path == "/api/users/permissions/me/");
    }

    // ───────────── каталог прав ─────────────

    [Fact]
    public void Catalog_ReadsGroupedAndFlatShapes()
    {
        var grouped = FuncRightsCatalog.Parse(Json("""
            {"groups":[{"code":"base","name":{"ru":"Основное (бесплатно)","en":"Basic"},"permissions":[{"code":"can_view_document","name":{"ru":"Документы"}}]},
                       {"code":"stock_pro","permissions":[{"code":"can_count_blind","names":{"ru":"Слепая ревизия"},"legacy_from":"can_view_document"}]}]}
            """))!;
        grouped.Groups.Select(g => g.Name).Should().Equal("Основное (бесплатно)", "Склад Pro");
        grouped.Find("can_count_blind")!.LegacyFrom.Should().Be("can_view_document");
        grouped.Find("can_count_blind")!.Name.Should().Be("Слепая ревизия");

        var flat = FuncRightsCatalog.Parse(Json("""[{"code":"can_use_ai","module":"ai_nur"},{"code":"can_manage_site","module":"online_store","name":"Сайт"}]"""))!;
        flat.Groups.Should().HaveCount(2);
        flat.Groups[0].Rights[0].Name.Should().Be("ИИ-советник", "названия нет — наше");
        flat.Groups[1].Rights[0].Name.Should().Be("Сайт");

        FuncRightsCatalog.Parse(Json("""{"detail":"x"}""")).Should().BeNull();
    }

    [Fact]
    public void Rights_All27_HaveModuleAndFiveNames()
    {
        FuncRights.All.Should().HaveCount(27);
        FuncRights.All.Select(r => r.Code).Should().OnlyHaveUniqueItems();
        FuncRights.All.Should().OnlyContain(r => FuncModuleIds.IsFunc(r.Module) && r.Ru.Length > 0 && r.Ky.Length > 0 && r.En.Length > 0 && r.Turkish.Length > 0 && r.Uz.Length > 0);
    }

    // ───────────── 403 module_off и сохранение прав ─────────────

    [Fact]
    public async Task ModuleOff403_GivesClearMessage()
    {
        var api = await LoginAsync();
        _server.Json("GET", "/api/main/something/", 403, """{"code":"module_off","module":"purchasing","detail":"Module is off"}""");

        var act = async () => await api.RequestAsync(HttpMethod.Get, "api/main/something/", null, null, CancellationToken.None, TimeSpan.FromSeconds(10));

        var error = (await act.Should().ThrowAsync<ApiException>()).Which;
        error.StatusCode.Should().Be(403);
        error.Message.Should().Contain("Закупки").And.Contain("Маркетплейс");
    }

    [Fact]
    public async Task EmployeePatch_SendsNullTrueFalse_AndReadsFlagsBack()
    {
        var api = await LoginAsync();
        _server.Json("PATCH", "/api/users/employees/e1/", 200, """{"id":"e1","can_count_blind":null,"can_use_ai":false,"can_store_check":true,"can_view_sale":true}""");

        var back = await api.PatchEmployeeAsync("e1", new Dictionary<string, object?> { ["can_count_blind"] = null, ["can_use_ai"] = false, ["can_store_check"] = true });

        var body = Json(_server.Server.LogEntries.Single(e => e.RequestMessage.Path == "/api/users/employees/e1/").RequestMessage.Body!);
        body.GetProperty("can_count_blind").ValueKind.Should().Be(JsonValueKind.Null);
        body.GetProperty("can_use_ai").ValueKind.Should().Be(JsonValueKind.False);
        body.GetProperty("can_store_check").ValueKind.Should().Be(JsonValueKind.True);
        back!.CanFlags["can_count_blind"].Should().BeNull();
        back.CanFlags["can_use_ai"].Should().BeFalse();
        back.CanFlags["can_store_check"].Should().BeTrue();
    }
}
