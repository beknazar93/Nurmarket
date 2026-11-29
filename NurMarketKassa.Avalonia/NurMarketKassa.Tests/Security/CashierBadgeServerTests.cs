using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Models;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels;
using WireMock;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WireMock.Util;

namespace NurMarketKassa.Tests.Security;

/// <summary>2026-11-28 (ответ Умара 28.11, «Вход по QR-бейджу — В БОЮ», сервер bdg2811): выбор схемы (серверная/локальная по признакам badge_login + badge_login_enabled), разбор ответов и ошибок auth/badge/,
/// тексты на 5 языках, тела запросов (вход, выпуск), выпуск/отзыв. Код бейджа в тексты не попадает. Сеть — только поддельный сервер (WireMock).</summary>
[Collection("ServerFeatures")]
public sealed class CashierBadgeServerSchemeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "badge-srv-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string? _savedAccount = UserPreferences.Instance.LastDataAccountKey;

    public CashierBadgeServerSchemeTests()
    {
        Directory.CreateDirectory(_dir);
        ServerCapabilities.DirOverride = _dir;
        ServerCapabilities.SetFeaturesForTests();
        CashierBadgeServer.LoginActiveOverride = null;
    }

    public void Dispose()
    {
        CashierBadgeServer.LoginActiveOverride = null;
        ServerCapabilities.DirOverride = null;
        UserPreferences.Instance.LastDataAccountKey = _savedAccount ?? "";
        ServerCapabilities.SetFeaturesForTests();
        ServerCapabilities.ResetMemoryForTests();
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    // ── выбор схемы ──────────────────────────────────────────────────────────

    [Fact]
    public void Scheme_ServerOnlyWhenServerAnnouncesBadgeLoginAndCompanyEnabledIt()
    {
        ServerCapabilities.SetFeaturesForTests("badge_login", "badge_login_enabled");
        CashierBadgeServer.LoginActive.Should().BeTrue("и признак сервера, и «включено у компании»");
        CashierBadgeServer.IssueSupported.Should().BeTrue();

        ServerCapabilities.SetFeaturesForTests("badge_login");
        CashierBadgeServer.LoginActive.Should().BeFalse("у компании вход по бейджу не включён — локальная схема");
        CashierBadgeServer.IssueSupported.Should().BeTrue("выпуск через сервер возможен: включит ли функцию компании — решит сервер (feature_off)");

        ServerCapabilities.SetFeaturesForTests("receipt_delete");
        CashierBadgeServer.LoginActive.Should().BeFalse("сервер бейджей не объявил — локальная схема");
        CashierBadgeServer.IssueSupported.Should().BeFalse();
    }

    [Fact]
    public void Scheme_NoFeatureListYet_IsLocal()
    {
        ServerCapabilities.ResetMemoryForTests();
        UserPreferences.Instance.LastDataAccountKey = "";
        CashierBadgeServer.LoginActive.Should().BeFalse("списка признаков ещё не было — по-старому, сеть не трогаем");
        CashierBadgeServer.IssueSupported.Should().BeFalse();
    }

    [Fact]
    public void Scheme_OnLoginScreen_UsesSavedListOfSameAccount_EvenThoughCompanyIsNotLoadedYet()
    {
        // После перезапуска компания ещё не загружена: ключ аккаунта в памяти «c:77|», а список сохранён под «c:77|77». Экран входа должен увидеть признаки.
        var prefix = AppPaths.ServerKeyPrefix;
        UserPreferences.Instance.LastDataAccountKey = "c:77";
        ServerCapabilities.ResetMemoryForTests();
        File.WriteAllText(Path.Combine(_dir, "server-capabilities.json"),
            "{\"accounts\":{\"" + prefix + "c:77|77\":{\"saved_at\":\"2026-11-28T08:00:00Z\",\"features\":[\"badge_login\",\"badge_login_enabled\"]}}}");

        ServerCapabilities.CachedLoose("badge_login").Should().BeTrue();
        CashierBadgeServer.LoginActive.Should().BeTrue();

        UserPreferences.Instance.LastDataAccountKey = "c:99"; // другой аккаунт чужой список не использует
        ServerCapabilities.ResetMemoryForTests();
        CashierBadgeServer.LoginActive.Should().BeFalse();
    }

    // ── код для сервера ──────────────────────────────────────────────────────

    [Fact]
    public void NormalizeCode_ReadsScannerInAnyLayout_AndRejectsGarbage()
    {
        var (code, _, _) = CashierBadgeCode.Generate();
        CashierBadgeServer.NormalizeCode(code).Should().Be(code);
        CashierBadgeServer.NormalizeCode("  " + code.ToUpperInvariant() + "\r").Should().Be(code, "регистр и пробелы сканера сводятся к виду сервера");
        CashierBadgeServer.NormalizeCode("NMBADGE:v1:abc").Should().BeNull("обрезанный бейдж — решает локальная схема");
        CashierBadgeServer.NormalizeCode("4600000000001").Should().BeNull();
        CashierBadgeServer.NormalizeCode(null).Should().BeNull();
    }

    // ── разбор ошибок ────────────────────────────────────────────────────────

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Theory]
    [InlineData(401, "{\"code\":\"badge_invalid\"}", "badge_invalid")]
    [InlineData(403, "{\"code\":\"badge_revoked\"}", "badge_revoked")]
    [InlineData(403, "{\"code\":\"badge_expired\"}", "badge_expired")]
    [InlineData(403, "{\"code\":\"badge_pin_not_set\"}", "badge_pin_not_set")]
    [InlineData(403, "{\"code\":\"badge_device_denied\"}", "badge_device_denied")]
    [InlineData(403, "{\"code\":\"pos_denied\"}", "pos_denied")]
    [InlineData(403, "{\"code\":\"company_blocked\"}", "company_blocked")]
    public void ParseError_ReadsCode(int status, string body, string expected) =>
        CashierBadgeServer.ParseError(status, Json(body)).Code.Should().Be(expected);

    [Fact]
    public void ParseError_ReadsExtras()
    {
        var pin = CashierBadgeServer.ParseError(403, Json("{\"code\":\"badge_pin_required\",\"employee_name\":\"Айгерим\"}"));
        pin.Code.Should().Be(BadgeLoginError.PinRequired);
        pin.EmployeeName.Should().Be("Айгерим");

        var bad = CashierBadgeServer.ParseError(401, Json("{\"code\":\"badge_pin_invalid\",\"attempts_left\":3}"));
        bad.AttemptsLeft.Should().Be(3);

        var off = CashierBadgeServer.ParseError(403, Json("{\"code\":\"feature_off\",\"addon\":\"kassa-badge\",\"feature\":\"badge_login\"}"));
        off.Addon.Should().Be("kassa-badge");

        CashierBadgeServer.ParseError(429, Json("{\"code\":\"badge_throttled\",\"retry_after\":45}")).RetryAfterSeconds.Should().Be(45);
        CashierBadgeServer.ParseError(429, Json("{\"code\":\"badge_throttled\",\"retry_after\":\"30\"}")).RetryAfterSeconds.Should().Be(30);
    }

    [Fact]
    public void ParseError_404_MeansServerHasNoSuchAddress_LocalScheme()
    {
        var e = CashierBadgeServer.ParseError(404, null);
        e.Code.Should().Be(BadgeLoginError.NotSupported);
        e.UseLocalScheme.Should().BeTrue();
        new BadgeLoginError(BadgeLoginError.ServerUnavailable).UseLocalScheme.Should().BeTrue();
        new BadgeLoginError("badge_invalid").UseLocalScheme.Should().BeFalse("настоящий отказ сервера локальной схемой не обходится");
    }

    [Fact]
    public void ParseError_BodyWithoutCode_429IsThrottled_OtherIsUnknown()
    {
        CashierBadgeServer.ParseError(429, null).Code.Should().Be("badge_throttled");
        CashierBadgeServer.ParseError(401, Json("{\"detail\":\"x\"}")).Code.Should().Be("unknown");
        CashierBadgeServer.Message(CashierBadgeServer.ParseError(401, null)).Should().NotBeNullOrWhiteSpace();
    }

    // ── тексты ───────────────────────────────────────────────────────────────

    private static readonly string[] AllCodes =
    {
        "badge_invalid", "badge_revoked", "badge_expired", "badge_pin_required", "badge_pin_invalid", "badge_pin_not_set",
        "badge_device_denied", "pos_denied", "feature_off", "company_blocked", "badge_throttled", "unknown",
    };

    [Fact]
    public void Messages_AreFilledInEveryLanguage_AndNeverContainABadgeCode()
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
            {
                UserPreferences.Instance.Language = lang;
                foreach (var code in AllCodes)
                {
                    var text = CashierBadgeServer.Message(new BadgeLoginError(code, "Айгерим", 2, 90));
                    text.Should().NotBeNullOrWhiteSpace($"{lang}/{code}");
                    text.Should().NotContain("NMBADGE", $"{lang}/{code}");
                }
            }
        }
        finally { UserPreferences.Instance.Language = saved; }
    }

    [Fact]
    public void Messages_CarryTheDetailsTheServerSent()
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            UserPreferences.Instance.Language = AppLanguage.Russian;
            CashierBadgeServer.Message(new BadgeLoginError("badge_pin_required", "Айгерим")).Should().Be("Введите PIN, Айгерим");
            CashierBadgeServer.Message(new BadgeLoginError("badge_pin_required")).Should().Contain("PIN");
            CashierBadgeServer.Message(new BadgeLoginError("badge_pin_invalid", AttemptsLeft: 3)).Should().Contain("Осталось попыток: 3");
            CashierBadgeServer.Message(new BadgeLoginError("badge_pin_invalid")).Should().NotContain("Осталось");
            CashierBadgeServer.Message(new BadgeLoginError("badge_throttled", RetryAfterSeconds: 45)).Should().Contain("45 с");
            CashierBadgeServer.Message(new BadgeLoginError("badge_throttled", RetryAfterSeconds: 120)).Should().Contain("2 мин");
            CashierBadgeServer.Message(new BadgeLoginError("feature_off", Addon: "kassa-badge")).Should().Contain("Маркетплейс");
            CashierBadgeServer.Message(new BadgeLoginError("badge_device_denied")).Should().Contain("другой кассе");
        }
        finally { UserPreferences.Instance.Language = saved; }
    }

    // ── тела запросов ────────────────────────────────────────────────────────

    [Fact]
    public void LoginBody_HasEveryFieldOfTheContract()
    {
        var body = Json(NurMarketApiClient.BuildBadgeLoginBody("NMBADGE:v1:aaaaaaaaaaaa:" + new string('b', 32), null, "kdevicekey123", "Касса 1", "desktop_pos", false));
        body.GetProperty("code").GetString().Should().StartWith("NMBADGE:v1:");
        body.GetProperty("pin").ValueKind.Should().Be(JsonValueKind.Null);
        body.GetProperty("device_key").GetString().Should().Be("kdevicekey123");
        body.GetProperty("device_name").GetString().Should().Be("Касса 1");
        body.GetProperty("client_type").GetString().Should().Be("desktop_pos");
        body.GetProperty("replace_device").ValueKind.Should().Be(JsonValueKind.False);
        body.GetProperty("replace_device_id").ValueKind.Should().Be(JsonValueKind.Null);

        var withPin = Json(NurMarketApiClient.BuildBadgeLoginBody("c", "1234", "kdevicekey123", null, "android_pos", true));
        withPin.GetProperty("pin").GetString().Should().Be("1234");
        withPin.GetProperty("replace_device").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public void IssueBody_PinAndExpiry()
    {
        var plain = Json(CashierBadgeServer.BuildIssueBody(null, null));
        plain.GetProperty("expires_at").ValueKind.Should().Be(JsonValueKind.Null);
        plain.GetProperty("require_pin").GetBoolean().Should().BeFalse();
        plain.TryGetProperty("pin", out var none).Should().BeTrue();
        none.ValueKind.Should().Be(JsonValueKind.Null);

        var withPin = Json(CashierBadgeServer.BuildIssueBody(new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero), "1234"));
        withPin.GetProperty("expires_at").GetString().Should().Be("2026-12-28T10:00:00Z");
        withPin.GetProperty("require_pin").GetBoolean().Should().BeTrue();
        withPin.GetProperty("pin").GetString().Should().Be("1234");
    }

    [Fact]
    public void ParseBadge_ReadsHistoryRow_AndIssueAnswerWithNestedBadge()
    {
        var row = CashierBadgeServer.ParseBadge(Json("{\"id\":12,\"employee_id\":\"u1\",\"status\":\"active\",\"created_at\":\"2026-11-28T08:00:00Z\",\"expires_at\":null,\"require_pin\":true,\"pin_set\":true}"));
        row.Should().NotBeNull();
        row!.Id.Should().Be("12");
        row.IsActive.Should().BeTrue();
        row.RequirePin.Should().BeTrue();
        row.ExpiresAt.Should().BeNull();

        var revoked = CashierBadgeServer.ParseBadge(Json("{\"id\":\"b7\",\"status\":\"revoked\"}"));
        revoked!.IsActive.Should().BeFalse();
        CashierBadgeServer.ParseBadge(Json("{\"badge\":{\"id\":5,\"status\":\"active\"},\"code\":\"x\"}"))!.Id.Should().Be("5");
        CashierBadgeServer.ParseBadge(Json("{\"status\":\"active\"}")).Should().BeNull("без id бейдж не отозвать");
    }

    [Fact]
    public void IssueError_FeatureOffAndNoRight_HaveHumanTexts()
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            UserPreferences.Instance.Language = AppLanguage.Russian;
            CashierBadgeServer.IssueErrorMessage(new ApiException("x", 403, Json("{\"code\":\"feature_off\",\"addon\":\"kassa-badge\"}"))).Should().Contain("Маркетплейс");
            CashierBadgeServer.IssueErrorMessage(new ApiException("x", 403, Json("{\"detail\":\"no\"}"))).Should().Contain("Редактирование сотрудников");
        }
        finally { UserPreferences.Instance.Language = saved; }
    }
}

/// <summary>Серверный вход по бейджу целиком — от запроса до результата: подделка NurCRM (WireMock), настоящая цепочка <see cref="CashierBadgeServerLogin"/> и сервис входа.</summary>
[Collection("SessionExpiry")]
public sealed class CashierBadgeServerLoginTests : IDisposable
{
    public CashierBadgeServerLoginTests() => SessionExpiryMonitor.ResetForTests();

    public void Dispose() => SessionExpiryMonitor.ResetForTests();

    private static readonly string Code = "NMBADGE:v1:a1b2c3d4e5f6:" + new string('c', 32);

    private sealed class BadgeServer : IDisposable
    {
        public WireMockServer Server { get; } = WireMockServer.Start();
        public string Url => Server.Url!;
        public List<JsonElement> Bodies { get; } = new();
        /// <summary>Ответ на очередной запрос: тело запроса → (статус, JSON). По умолчанию — успех.</summary>
        public Func<JsonElement, (int Status, string Body)> Answer { get; set; } = _ => (200, Ok());

        public static string Ok() =>
            "{\"access\":\"" + Jwt(DateTimeOffset.UtcNow.AddMinutes(15)) + "\",\"refresh\":\"" + Jwt(DateTimeOffset.UtcNow.AddDays(7)) +
            "\",\"user_id\":\"u1\",\"email\":\"aigerim@test.kg\",\"login_method\":\"badge\",\"badge_id\":12,\"user\":{\"id\":\"u1\",\"email\":\"aigerim@test.kg\",\"full_name\":\"Айгерим\",\"role\":\"cashier\"}}";

        private static string Jwt(DateTimeOffset exp)
        {
            static string B64(string json) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return B64("{\"alg\":\"HS256\",\"typ\":\"JWT\"}") + "." + B64("{\"exp\":" + exp.ToUnixTimeSeconds() + ",\"jti\":\"" + Guid.NewGuid().ToString("N") + "\"}") + ".sig";
        }

        public BadgeServer()
        {
            Server.Given(Request.Create().WithPath("/api/users/auth/badge/").UsingMethod("POST")).RespondWith(Response.Create().WithCallback(req =>
            {
                using var doc = JsonDocument.Parse(req.Body ?? "{}");
                var body = doc.RootElement.Clone();
                lock (Bodies) Bodies.Add(body);
                var (status, text) = Answer(body);
                var message = new ResponseMessage { StatusCode = status, BodyData = new BodyData { DetectedBodyType = WireMock.Types.BodyType.String, BodyAsString = text } };
                message.AddHeader("Content-Type", "application/json");
                return message;
            }));
            Server.Given(Request.Create().WithPath("/api/users/profile/").UsingMethod("GET")).RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json")
                .WithBody("{\"id\":\"u1\",\"email\":\"aigerim@test.kg\",\"full_name\":\"Айгерим\",\"role\":\"cashier\",\"company\":{\"id\":\"c1\",\"name\":\"Тест\"}}"));
        }

        public void Dispose() => Server.Stop();
    }

    private sealed class MemoryStore : IAuthSessionManager
    {
        public UserSession? Saved { get; private set; }
        public Task SaveSessionAsync(UserSession session) { lock (this) Saved = session; return Task.CompletedTask; }
        public Task<UserSession?> LoadSessionAsync() { lock (this) return Task.FromResult(Saved); }
        public Task ClearSessionAsync(CancellationToken cancellationToken = default) { lock (this) Saved = null; return Task.CompletedTask; }
    }

    private static (OnlineOfflineAuthenticationService Auth, NurMarketKassa.Services.NurMarketApiClient Api, MemoryStore Store) NewAuth(BadgeServer s)
    {
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = s.Url });
        var store = new MemoryStore();
        return (new OnlineOfflineAuthenticationService(new AuthApiService(api), store), api, store);
    }

    private static Func<string?, Task<string?>> NoPin(List<string?> asked) => name => { asked.Add(name); return Task.FromResult<string?>(null); };
    private static readonly Func<DeviceSlotInfo?, Task<bool>> NoReplace = _ => Task.FromResult(false);

    [Fact]
    public async Task Success_SignsInLikeThePassword_AndSendsTheDeviceSlotFields()
    {
        using var server = new BadgeServer();
        var (auth, api, store) = NewAuth(server);

        var result = await CashierBadgeServerLogin.RunAsync(auth, Code, rememberMe: true, NoPin(new()), NoReplace);

        result.Should().NotBeNull();
        result!.IsSuccess.Should().BeTrue();
        result.Mode.Should().Be(AuthenticationMode.Online);
        result.Session!.UserId.Should().Be("u1");
        result.Session.Login.Should().Be("aigerim@test.kg");
        api.AccessToken.Should().NotBeNullOrEmpty();
        store.Saved.Should().NotBeNull("«Запомнить меня» — как у входа по паролю");
        var body = server.Bodies.Single();
        body.GetProperty("code").GetString().Should().Be(Code);
        body.GetProperty("client_type").GetString().Should().Be("desktop_pos");
        body.GetProperty("device_key").GetString().Should().MatchRegex("^[A-Za-z0-9_-]{8,64}$");
        body.GetProperty("replace_device").GetBoolean().Should().BeFalse();
        body.GetProperty("pin").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Success_WithoutRememberMe_DoesNotKeepTheLogin()
    {
        using var server = new BadgeServer();
        var (auth, _, store) = NewAuth(server);

        var result = await CashierBadgeServerLogin.RunAsync(auth, Code, rememberMe: false, NoPin(new()), NoReplace);

        result!.IsSuccess.Should().BeTrue();
        store.Saved.Should().BeNull();
    }

    [Fact]
    public async Task PinRequired_AsksWithTheEmployeeName_AndRepeatsWithPin()
    {
        using var server = new BadgeServer
        {
            Answer = body => body.GetProperty("pin").ValueKind == JsonValueKind.String
                ? (200, BadgeServer.Ok())
                : (403, "{\"code\":\"badge_pin_required\",\"employee_name\":\"Айгерим\"}"),
        };
        var (auth, _, _) = NewAuth(server);
        var asked = new List<string?>();

        var result = await CashierBadgeServerLogin.RunAsync(auth, Code, true, name => { asked.Add(name); return Task.FromResult<string?>("1234"); }, NoReplace);

        result!.IsSuccess.Should().BeTrue();
        asked.Should().Equal("Айгерим");
        server.Bodies.Should().HaveCount(2);
        server.Bodies[1].GetProperty("pin").GetString().Should().Be("1234");
    }

    [Fact]
    public async Task PinRequired_WindowClosed_ShowsTheNamePrompt_AndStops()
    {
        using var server = new BadgeServer { Answer = _ => (403, "{\"code\":\"badge_pin_required\",\"employee_name\":\"Айгерим\"}") };
        var (auth, api, _) = NewAuth(server);

        var result = await CashierBadgeServerLogin.RunAsync(auth, Code, true, NoPin(new()), NoReplace);

        result.Should().NotBeNull("это не «сервера нет» — локальной схемой не обходим");
        result!.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Айгерим");
        server.Bodies.Should().HaveCount(1);
        api.AccessToken.Should().BeNull();
    }

    [Fact]
    public async Task WrongPin_ShowsAttemptsLeft_AndDoesNotFallBack()
    {
        using var server = new BadgeServer { Answer = _ => (401, "{\"code\":\"badge_pin_invalid\",\"attempts_left\":3}") };
        var (auth, _, _) = NewAuth(server);

        var result = await CashierBadgeServerLogin.RunAsync(auth, Code, true, name => Task.FromResult<string?>("0000"), NoReplace);

        result.Should().NotBeNull();
        result!.IsSuccess.Should().BeFalse();
        result.Failure.Should().Be(AuthenticationFailure.InvalidCredentials);
        result.BadgeError!.AttemptsLeft.Should().Be(3);
        result.ErrorMessage.Should().Contain("3");
    }

    [Fact]
    public async Task DeviceSlotTaken_AsksThenRepeatsWithReplaceDevice()
    {
        using var server = new BadgeServer
        {
            Answer = body => body.GetProperty("replace_device").GetBoolean()
                ? (200, BadgeServer.Ok())
                : (409, "{\"code\":\"device_slot_taken\",\"slot\":\"desktop_pos\",\"device\":{\"id\":\"d1\",\"name\":\"Касса у входа\"}}"),
        };
        var (auth, _, _) = NewAuth(server);
        DeviceSlotInfo? asked = null;

        var result = await CashierBadgeServerLogin.RunAsync(auth, Code, true, NoPin(new()), info => { asked = info; return Task.FromResult(true); });

        result!.IsSuccess.Should().BeTrue();
        asked!.DeviceName.Should().Be("Касса у входа");
        server.Bodies.Should().HaveCount(2);
        server.Bodies[1].GetProperty("replace_device").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task DeviceSlotTaken_Declined_KeepsTheOtherTill()
    {
        using var server = new BadgeServer { Answer = _ => (409, "{\"code\":\"device_slot_taken\",\"slot\":\"desktop_pos\"}") };
        var (auth, api, _) = NewAuth(server);

        var result = await CashierBadgeServerLogin.RunAsync(auth, Code, true, NoPin(new()), NoReplace);

        result!.IsSuccess.Should().BeFalse();
        result.Failure.Should().Be(AuthenticationFailure.DeviceSlotTaken);
        server.Bodies.Should().HaveCount(1, "без согласия чужую кассу не отключаем");
        api.AccessToken.Should().BeNull();
    }

    [Theory]
    [InlineData(401, "{\"code\":\"badge_invalid\"}", "badge_invalid")]
    [InlineData(403, "{\"code\":\"badge_revoked\"}", "badge_revoked")]
    [InlineData(403, "{\"code\":\"badge_expired\"}", "badge_expired")]
    [InlineData(403, "{\"code\":\"badge_pin_not_set\"}", "badge_pin_not_set")]
    [InlineData(403, "{\"code\":\"badge_device_denied\"}", "badge_device_denied")]
    [InlineData(403, "{\"code\":\"pos_denied\"}", "pos_denied")]
    [InlineData(403, "{\"code\":\"feature_off\",\"addon\":\"kassa-badge\"}", "feature_off")]
    [InlineData(403, "{\"code\":\"company_blocked\"}", "company_blocked")]
    public async Task ServerRefusals_AreShownWithTheirOwnTextAndNeverFallBackToLocal(int status, string body, string code)
    {
        using var server = new BadgeServer { Answer = _ => (status, body) };
        var (auth, api, _) = NewAuth(server);

        var result = await CashierBadgeServerLogin.RunAsync(auth, Code, true, NoPin(new()), NoReplace);

        result.Should().NotBeNull($"{code}: отказ сервера — не повод входить локальной схемой");
        result!.IsSuccess.Should().BeFalse();
        result.BadgeError!.Code.Should().Be(code);
        result.ErrorMessage.Should().Be(CashierBadgeServer.Message(result.BadgeError));
        result.ErrorMessage.Should().NotContain("NMBADGE").And.NotContain(Code[^32..], "секрет бейджа в сообщение не попадает");
        api.AccessToken.Should().BeNull();
    }

    [Fact]
    public async Task Throttled_ShowsWait_AndDoesNotPauseTheWholeTill()
    {
        using var server = new BadgeServer { Answer = _ => (429, "{\"code\":\"badge_throttled\",\"retry_after\":45}") };
        var (auth, _, _) = NewAuth(server);

        var result = await CashierBadgeServerLogin.RunAsync(auth, Code, true, NoPin(new()), NoReplace);

        result.Should().NotBeNull();
        result!.BadgeError!.RetryAfterSeconds.Should().Be(45);
        result.ErrorMessage.Should().Contain("45");
        ApiThrottle.RemainingBlock.Should().Be(TimeSpan.Zero, "429 на входе по бейджу — пауза этого входа, а не общая пауза кассы");
        server.Bodies.Should().HaveCount(1, "касса не повторяет запрос сама");
    }

    [Fact]
    public async Task Server404_MeansOldServer_LocalScheme()
    {
        using var server = new BadgeServer { Answer = _ => (404, "{\"detail\":\"Not found.\"}") };
        var (auth, api, _) = NewAuth(server);

        var result = await CashierBadgeServerLogin.RunAsync(auth, Code, true, NoPin(new()), NoReplace);

        result.Should().BeNull("404 на адресе — вход прежней локальной схемой");
        api.AccessToken.Should().BeNull();
    }

    // ── 2026-11-28: бейджи прежней локальной схемы переживают включение серверной ──

    private static string LocalRegistry(string code, out string id, long? revokedAt = null, long? expiresAt = null)
    {
        CashierBadgeCode.TryParse(code, out id, out var secret).Should().BeTrue();
        return CashierBadgeRegistry.Serialize(new[]
        {
            new CashierBadgeRecord { Id = id, EmployeeId = "u1", Name = "Айгерим", Hash = CashierBadgeCode.HashSecret(id, secret), CreatedAt = 1, RevokedAt = revokedAt, ExpiresAt = expiresAt },
        });
    }

    [Fact]
    public async Task BadgeInvalid_ButKnownInLocalRegistry_FallsBackToLocalScheme_AndRegistryIsNotTouched()
    {
        using var server = new BadgeServer { Answer = _ => (401, "{\"code\":\"badge_invalid\"}") };
        var (auth, api, _) = NewAuth(server);
        var registry = LocalRegistry(Code, out _);
        var before = registry;

        var result = await CashierBadgeServerLogin.RunAsync(auth, Code, true, NoPin(new()), NoReplace,
            localRegistryKnowsBadge: () => CashierBadgeServer.LocalRegistryKnows(Code, registry, DateTimeOffset.UtcNow));

        result.Should().BeNull("сервер бейдж не знает, а на кассе он выпущен прежней схемой — вход по локальному реестру");
        registry.Should().Be(before, "локальный реестр не стирается и не меняется");
        api.AccessToken.Should().BeNull();
    }

    [Fact]
    public async Task BadgeInvalid_UnknownLocally_StaysServerRefusal()
    {
        using var server = new BadgeServer { Answer = _ => (401, "{\"code\":\"badge_invalid\"}") };
        var (auth, _, _) = NewAuth(server);
        var other = "NMBADGE:v1:ffffffffffff:" + new string('d', 32);
        var registry = LocalRegistry(other, out _);

        var result = await CashierBadgeServerLogin.RunAsync(auth, Code, true, NoPin(new()), NoReplace,
            localRegistryKnowsBadge: () => CashierBadgeServer.LocalRegistryKnows(Code, registry, DateTimeOffset.UtcNow));

        result.Should().NotBeNull();
        result!.BadgeError!.Code.Should().Be("badge_invalid");
    }

    [Theory]
    [InlineData("badge_revoked")]
    [InlineData("badge_expired")]
    [InlineData("feature_off")]
    public async Task OtherServerRefusals_NeverFallBackEvenIfKnownLocally(string code)
    {
        using var server = new BadgeServer { Answer = _ => (403, "{\"code\":\"" + code + "\"}") };
        var (auth, _, _) = NewAuth(server);
        var registry = LocalRegistry(Code, out _);

        var result = await CashierBadgeServerLogin.RunAsync(auth, Code, true, NoPin(new()), NoReplace,
            localRegistryKnowsBadge: () => CashierBadgeServer.LocalRegistryKnows(Code, registry, DateTimeOffset.UtcNow));

        result.Should().NotBeNull($"{code}: отозванный на сервере бейдж по локальному реестру не открывается");
        result!.BadgeError!.Code.Should().Be(code);
    }

    [Fact]
    public void LocalRegistryKnows_OnlyForARecordWithTheRightSecret()
    {
        var now = DateTimeOffset.UtcNow;
        var ok = LocalRegistry(Code, out var id);
        CashierBadgeServer.LocalRegistryKnows(Code, ok, now).Should().BeTrue();
        CashierBadgeServer.LocalRegistryKnows("NMBADGE:v1:" + id + ":" + new string('e', 32), ok, now).Should().BeFalse("секрет не совпал — чужой код");
        CashierBadgeServer.LocalRegistryKnows("NMBADGE:v1:ffffffffffff:" + new string('c', 32), ok, now).Should().BeFalse("такого бейджа в реестре нет");
        CashierBadgeServer.LocalRegistryKnows(Code, null, now).Should().BeFalse("реестра нет");
        CashierBadgeServer.LocalRegistryKnows(Code, "", now).Should().BeFalse();
        CashierBadgeServer.LocalRegistryKnows("не бейдж", ok, now).Should().BeFalse();
        CashierBadgeServer.LocalRegistryKnows(Code, LocalRegistry(Code, out _, revokedAt: 5), now).Should().BeTrue("отозван локально — локальная схема сама покажет свой отказ");
    }

    [Fact]
    public async Task Server500_LocalScheme()
    {
        using var server = new BadgeServer { Answer = _ => (500, "{\"detail\":\"boom\"}") };
        var (auth, _, _) = NewAuth(server);

        (await CashierBadgeServerLogin.RunAsync(auth, Code, true, NoPin(new()), NoReplace)).Should().BeNull("сбой сервера — локальная схема (сохранённый вход кассира)");
    }

    [Fact]
    public async Task StubWithoutBadgeSupport_IsLocalScheme()
    {
        // Заглушки сервиса входа, не знающие про бейджи (интерфейсный метод по умолчанию): серверной схемы нет.
        var result = await CashierBadgeServerLogin.RunAsync(new OldAuth(), Code, true, NoPin(new()), NoReplace);
        result.Should().BeNull();
    }

    private sealed class OldAuth : IOnlineOfflineAuthenticationService
    {
        public Task<AuthenticationResult> LoginAsync(string u, string p, bool r, CancellationToken ct = default, bool replaceDevice = false) => throw new NotSupportedException();
        public Task<AuthenticationResult> AutoLoginAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task LogoutAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<AuthenticationResult> ContinueOfflineAsync(string u, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
