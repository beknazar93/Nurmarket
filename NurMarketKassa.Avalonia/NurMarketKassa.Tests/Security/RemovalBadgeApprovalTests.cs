using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Tests.Basket;
using NurMarketKassa.Tests.Helpers;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Security;

/// <summary>2026-12-05: подтверждение удаления из чека сканом бейджа администратора или владельца — что принимается и что нет (сервер, роль, PIN, отзыв, срок,
/// пауза после неудач, нет связи), настройки по умолчанию, запись «кто подтвердил» в журнал «Удалено из чека» и то, что при выключенной настройке всё по-старому.</summary>
[Collection("Wave5Database")]
public sealed class RemovalBadgeApprovalTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "rmbadge-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly CashierBadgeThrottle _throttle;
    private DateTimeOffset _now = Now;
    private string? _serverLogin;
    private string? _serverApproval;
    private string? _localLogin;
    private string? _localApproval;
    private readonly List<RemovalBadgeStaff> _staff = new()
    {
        new("adm-1", "Админ Тест", "admin"),
        new("own-1", "Владелец Тест", "Owner"),
        new("cash-1", "Кассир Тест", "cashier"),
        new("mgr-1", "Менеджер Тест", "manager"),
        new("none-1", "Без роли", null),
    };
    private Exception? _registryFailure;
    private Exception? _staffFailure;
    private int _pinAsked;

    public RemovalBadgeApprovalTests()
    {
        Directory.CreateDirectory(_dir);
        _throttle = new CashierBadgeThrottle(Path.Combine(_dir, "attempts.json"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private RemovalBadgeApproval Service() => new(
        _throttle,
        () => (_localLogin, _localApproval),
        _ => _registryFailure is { } ex ? throw ex : Task.FromResult((_serverLogin, _serverApproval)),
        _ => _staffFailure is { } ex ? throw ex : Task.FromResult<IReadOnlyList<RemovalBadgeStaff>>(_staff),
        () => _now);

    private static (string Code, string Json, CashierBadgeRecord Record) Issue(string employeeId, string? pin = null, TimeSpan? validFor = null, bool revoked = false)
    {
        var (list, code, record) = CashierBadgeRegistry.Issue(Array.Empty<CashierBadgeRecord>(), employeeId, "Имя из реестра", null, Now, validFor, pin);
        if (revoked)
            CashierBadgeRegistry.Revoke(list, employeeId, Now);
        return (code, CashierBadgeRegistry.Serialize(list), record);
    }

    private Task<RemovalBadgeResult> Approve(string raw, string? pin = null) =>
        Service().ApproveAsync(raw, _ => { _pinAsked++; return Task.FromResult(pin); });

    [Theory]
    [InlineData("adm-1", "Админ Тест")]
    [InlineData("own-1", "Владелец Тест")]
    public async Task ApprovalQr_OfAdminOrOwner_IsAccepted(string employee, string name)
    {
        var (code, json, _) = Issue(employee);
        _serverApproval = json;
        var result = await Approve(code);
        result.Status.Should().Be(RemovalBadgeStatus.Approved);
        result.Name.Should().Be(name, "имя берём из списка сотрудников сервера");
        _pinAsked.Should().Be(0);
    }

    [Fact]
    public async Task SignInBadge_OfAdmin_IsAccepted()
    {
        var (code, json, _) = Issue("adm-1");
        _serverLogin = json;
        (await Approve(code)).Approved.Should().BeTrue();
    }

    [Theory]
    [InlineData("cash-1")]
    [InlineData("mgr-1")]
    [InlineData("none-1")]
    [InlineData("fired-99")]
    public async Task ValidBadge_WithoutSeniorRole_OrNotAmongActiveStaff_IsRefused_AndCounts(string employee)
    {
        var (code, json, _) = Issue(employee, pin: "1234");
        _serverLogin = json;
        var result = await Approve(code, "1234");
        result.Status.Should().Be(RemovalBadgeStatus.NotSenior);
        _pinAsked.Should().Be(0, "PIN не спрашиваем у бейджа без права");
        _throttle.Failures.Should().Be(1);
    }

    [Fact]
    public async Task ForeignAndProductBarcodes_AreRefused()
    {
        var (_, json, _) = Issue("adm-1");
        _serverApproval = json;
        foreach (var barcode in new[] { "4700001234567", "2200125004503", "CLIENT:12345", "" })
            (await Approve(barcode)).Badge.Should().Be(CashierBadgeStatus.NotBadge, barcode);
        (await Approve("NMBADGE:v1:abc")).Badge.Should().Be(CashierBadgeStatus.Malformed);
        _throttle.Failures.Should().Be(0, "не бейдж и оборванный скан — не подбор");
        var foreign = await Approve(CashierBadgeCode.Generate().Code);
        foreign.Status.Should().Be(RemovalBadgeStatus.BadgeRejected);
        foreign.Badge.Should().Be(CashierBadgeStatus.Unknown);
        _throttle.Failures.Should().Be(1);
    }

    [Fact]
    public async Task WrongSecret_Revoked_Expired_AreRefused()
    {
        var (code, json, record) = Issue("adm-1", validFor: TimeSpan.FromDays(1));
        _serverApproval = json;
        var forged = CashierBadgeCode.Format(record.Id, new string('0', CashierBadgeCode.SecretHexLength));
        (await Approve(forged)).Badge.Should().Be(CashierBadgeStatus.WrongSecret);

        _now = Now.AddDays(2);
        (await Approve(code)).Badge.Should().Be(CashierBadgeStatus.Expired);

        var revoked = Issue("own-1", revoked: true);
        _serverApproval = revoked.Json;
        (await Approve(revoked.Code)).Badge.Should().Be(CashierBadgeStatus.Revoked);
        _throttle.Failures.Should().Be(3);
    }

    [Fact]
    public async Task RecordOnlyInTheLocalFile_IsRefused_LocalRevocationAlsoRefuses()
    {
        // Подложенная в user-settings.json запись без записи на сервере ничего не открывает.
        var planted = Issue("own-1");
        _localApproval = planted.Json;
        _localLogin = planted.Json;
        (await Approve(planted.Code)).Badge.Should().Be(CashierBadgeStatus.Unknown);

        // Отозвано на этой кассе, на сервере ещё действует — отказ.
        var (code, json, _) = Issue("adm-1");
        var list = CashierBadgeRegistry.Parse(json);
        _serverApproval = json;
        CashierBadgeRegistry.Revoke(list, "adm-1", Now);
        _localApproval = CashierBadgeRegistry.Serialize(list);
        _localLogin = null;
        (await Approve(code)).Badge.Should().Be(CashierBadgeStatus.Revoked);
    }

    [Fact]
    public async Task Pin_IsRequiredWhenTheBadgeHasIt()
    {
        var (code, json, _) = Issue("adm-1", pin: "2580");
        _serverApproval = json;

        (await Approve(code, null)).Status.Should().Be(RemovalBadgeStatus.Cancelled);
        _throttle.Failures.Should().Be(0);
        (await Approve(code, "0000")).Status.Should().Be(RemovalBadgeStatus.WrongPin);
        _throttle.Failures.Should().Be(1);
        (await Approve(code, "2580")).Status.Should().Be(RemovalBadgeStatus.Approved);
        _throttle.Failures.Should().Be(0, "удачное подтверждение обнуляет счётчик");
        _pinAsked.Should().Be(3);
    }

    [Fact]
    public async Task FiveFailures_LockTheBadge_EvenAValidOne()
    {
        var (code, json, _) = Issue("adm-1", pin: "2580");
        _serverApproval = json;
        for (var i = 0; i < CashierBadgeThrottle.FreeAttempts; i++)
            (await Approve(code, "1111")).Status.Should().Be(RemovalBadgeStatus.WrongPin);
        var locked = await Approve(code, "2580");
        locked.Status.Should().Be(RemovalBadgeStatus.BadgeRejected);
        locked.Badge.Should().Be(CashierBadgeStatus.LockedOut);
        locked.Wait.Should().NotBeNull();
        _now = Now.Add(CashierBadgeThrottle.FirstLock).AddSeconds(1);
        (await Approve(code, "2580")).Approved.Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoAnswerFromServer_MeansRefusal_WithoutCounting(bool registryFails)
    {
        var (code, json, _) = Issue("adm-1");
        _serverApproval = json;
        _localApproval = json; // своя копия есть — но по ней не подтверждаем
        if (registryFails)
            _registryFailure = new HttpRequestException("нет связи");
        else
            _staffFailure = new TaskCanceledException();
        var result = await Approve(code);
        result.Status.Should().Be(RemovalBadgeStatus.Unverifiable);
        _throttle.Failures.Should().Be(0);
    }

    [Fact]
    public void ServerAnswers_AreParsed_AndUnknownShapesAreNotTrusted()
    {
        static JsonElement J(string s) => JsonDocument.Parse(s).RootElement;
        var staff = RemovalBadgeApproval.ParseStaff(J("""[{"id":"a","name":"A","role":"admin"},{"id":"b","name":"B","role":null},{"id":"c","role":"owner","is_active":false}]"""));
        staff.Select(s => s.Id).Should().Equal("a", "b");
        RemovalBadgeApproval.ParseStaff(J("""{"results":[{"id":"a","role":"owner"}]}""")).Should().ContainSingle();
        FluentActions.Invoking(() => RemovalBadgeApproval.ParseStaff(J("""{"detail":"x"}"""))).Should().Throw<InvalidDataException>();

        var (login, approval) = RemovalBadgeApproval.ReadRegistries(J("""{"settings":{"CashierBadgesJson":"L","RemovalApprovalBadgesJson":"A"}}"""));
        (login, approval).Should().Be(("L", "A"));
        RemovalBadgeApproval.ReadRegistries(J("""{"settings":{}}""")).Should().Be(((string?)null, (string?)null));
        FluentActions.Invoking(() => RemovalBadgeApproval.ReadRegistries(J("""[]"""))).Should().Throw<InvalidDataException>();

        foreach (var role in new[] { "owner", "admin", "ADMIN" })
            RemovalBadgeApproval.IsSeniorRole(role).Should().BeTrue();
        foreach (var role in new[] { "cashier", "manager", "administrator", "", null })
            RemovalBadgeApproval.IsSeniorRole(role).Should().BeFalse();
    }

    [Fact]
    public void RefusalTexts_AreFilledInFiveLanguages()
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            var refusals = new[]
            {
                new RemovalBadgeResult(RemovalBadgeStatus.BadgeRejected, Badge: CashierBadgeStatus.Unknown),
                new RemovalBadgeResult(RemovalBadgeStatus.BadgeRejected, Badge: CashierBadgeStatus.Revoked),
                new RemovalBadgeResult(RemovalBadgeStatus.NotSenior),
                new RemovalBadgeResult(RemovalBadgeStatus.WrongPin),
                new RemovalBadgeResult(RemovalBadgeStatus.Unverifiable),
            };
            var seen = new HashSet<string>();
            foreach (var language in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
            {
                UserPreferences.Instance.Language = language;
                foreach (var refusal in refusals)
                    seen.Add(RemovalBadgeApproval.Message(refusal)).Should().BeTrue($"{refusal.Status}/{refusal.Badge} на {language} — свой текст");
            }
            seen.Should().NotContain("");
        }
        finally
        {
            UserPreferences.Instance.Language = saved;
        }
    }

    [Fact]
    public void PrintedApprovalQr_HasItsOwnHint_OnTheRibbonToo()
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            UserPreferences.Instance.Language = AppLanguage.Russian;
            var approval = new RemovalApprovalBadgeCard("NMBADGE:v1:x", "Админ Тест", "Администратор", "Магазин", null);
            var signIn = new CashierBadgeCard("NMBADGE:v1:x", "Админ Тест", "Администратор", "Магазин", null);
            CashierBadgeSkia.RibbonText(approval, 56).Should().Contain("Подтверждение удалений").And.NotContain("входа");
            CashierBadgeSkia.RibbonText(signIn, 56).Should().NotContain("Подтверждение удалений");
        }
        finally
        {
            UserPreferences.Instance.Language = saved;
        }
    }

    [Fact]
    public void Setting_IsOffByDefault_SharedByTheShop_AndResetOnAnotherCompany()
    {
        var fresh = new UserPreferences();
        fresh.RemovalBadgeApproval.Should().BeFalse();
        fresh.RemovalApprovalBadgesJson.Should().BeNull();
        var keys = (string[])typeof(SettingsCloudSync).GetField("CompanyKeys", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        keys.Should().Contain(nameof(UserPreferences.RemovalBadgeApproval)).And.Contain(RemovalBadgeApproval.CloudKey);
        RemovalBadgeApproval.CloudKey.Should().Be(nameof(UserPreferences.RemovalApprovalBadgesJson)).And.NotBe(CashierBadgeRegistry.CloudKey);
        var noFill = (HashSet<string>)typeof(SettingsCloudSync).GetField("NoAutoFillKeys", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        noFill.Should().Contain(new[] { nameof(UserPreferences.RemovalBadgeApproval), RemovalBadgeApproval.CloudKey });
        var other = new UserPreferences { RemovalBadgeApproval = true, RemovalApprovalBadgesJson = "{}" };
        CompanyScopedSettings.ResetForAccountSwitch(other);
        other.RemovalBadgeApproval.Should().BeFalse();
        other.RemovalApprovalBadgesJson.Should().BeNull();
    }

    [Fact]
    public void JournalField_KeepsBothConfirmations()
    {
        var badge = CartRemovalLogStore.BadgeConfirmation("Админ\nТест");
        CartRemovalLogStore.JoinConfirmations(null, null).Should().BeNull();
        CartRemovalLogStore.JoinConfirmations(badge, null).Should().Be(badge);
        CartRemovalLogStore.JoinConfirmations(null, "Айбек").Should().Be("Айбек");
        CartRemovalLogStore.JoinConfirmations(badge, badge).Should().Be(badge);
        CartRemovalLogStore.Confirmations(CartRemovalLogStore.JoinConfirmations(badge, CartRemovalLogStore.ConfirmedBySiteCode))
            .Should().Equal((true, "Админ Тест"), (false, "@site"));
        CartRemovalLogStore.Confirmations("Айбек").Should().Equal((false, "Айбек"));
        CartRemovalLogStore.Confirmations(null).Should().BeEmpty();
    }

    // ── касса: окно кода и журнал ───────────────────────────────────────────

    private sealed class CodePrompts : IUserPrompts
    {
        public int Plain, Removal;
        public string Code = "654321";
        public RemovalConfirmation RemovalAnswer;

        public Task<bool> ConfirmAsync(string message) => Task.FromResult(true);
        public void ShowToast(string message, bool isWarning = false) { }
        public void ShowWarning(string message) { }
        public void ShowError(string message) { }
        public Task<bool> ConfirmWithPasswordAsync(string title, string message, string expectedPassword) => Task.FromResult(true);

        public Task<bool> ConfirmWithCodeAsync(string title, string message, Func<string, bool> validator)
        {
            Plain++;
            return Task.FromResult(validator(Code));
        }

        public Task<RemovalConfirmation> ConfirmRemovalWithCodeAsync(string title, string message, Func<string, bool> validator)
        {
            Removal++;
            return Task.FromResult(RemovalAnswer);
        }
    }

    private sealed class CashierRights : IPermissionService
    {
        public bool HasPermission(string permission) => permission != PosPermissions.ViewSettings;
        public void Demand(string permission) { }
    }

    private async Task<(CodePrompts Prompts, List<CartRemovalRecord> Records, int LinesLeft)> RemoveOneLine(bool enabled, bool withAccessCode, RemovalConfirmation answer,
        CartRemovalReasonAnswer? reason = null)
    {
        var prefs = UserPreferences.Instance;
        var company = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;
        var savedCompany = company.GetValue(null);
        var saved = (prefs.RemovalBadgeApproval, prefs.AskCartRemovalReason, prefs.CartRemovalReasonThreshold, CartRemovalLogStore.FilePath);
        CartRemovalLogStore.FilePath = Path.Combine(_dir, "removals-" + Guid.NewGuid().ToString("N")[..6] + ".jsonl");
        prefs.RemovalBadgeApproval = enabled;
        prefs.AskCartRemovalReason = reason is not null;
        prefs.CartRemovalReasonThreshold = 0;
        company.SetValue(null, new CompanyDto { Id = "co-rmbadge", CartDeleteCode = withAccessCode ? "654321" : null });
        var prompts = new CodePrompts { RemovalAnswer = answer };
        using var cart = new CartService();
        CartTestHelper.StartEmptyCart(cart);
        var vm = new BasketPanelViewModel(cart, prompts, new FakeCheckout(), new FakeDeferred(), new FakeDisplay(), new FakeWindows(), new FakeDialogs(), new InlineDispatcher(),
            permissions: new CashierRights());
        try
        {
            if (reason is not null)
                vm.AskRemovalReason = _ => Task.FromResult<CartRemovalReasonAnswer?>(reason);
            vm.AddProductFromCatalogWithOverride(CartTestHelper.CreateProduct("p1", "Хлеб", 50), 1, 50);
            var line = vm.Lines.Single();
            vm.RemoveLineCommand.Execute(line);
            var until = DateTime.UtcNow.AddSeconds(5);
            while (!vm.RemoveLineCommand.CanExecute(line) && DateTime.UtcNow < until)
                await Task.Delay(20);
            await Task.Delay(50);
            await CartRemovalLogStore.FlushAsync();
            return (prompts, CartRemovalLogStore.ReadAll().ToList(), cart.Items.Count);
        }
        finally
        {
            vm.Dispose();
            company.SetValue(null, savedCompany);
            (prefs.RemovalBadgeApproval, prefs.AskCartRemovalReason, prefs.CartRemovalReasonThreshold, CartRemovalLogStore.FilePath) = saved;
        }
    }

    [Fact]
    public async Task SettingOff_UsesTheOldCodeWindow_AndWritesTheJournalAsBefore()
    {
        var (prompts, records, left) = await RemoveOneLine(enabled: false, withAccessCode: true, default);
        (prompts.Plain, prompts.Removal).Should().Be((1, 0));
        left.Should().Be(0);
        records.Should().ContainSingle().Which.ConfirmedBy.Should().Be(CartRemovalLogStore.ConfirmedBySiteCode);
    }

    [Fact]
    public async Task SettingOn_BadgeApproval_IsWrittenToTheJournal()
    {
        var (prompts, records, left) = await RemoveOneLine(enabled: true, withAccessCode: true, new RemovalConfirmation(true, "Админ Тест"));
        (prompts.Plain, prompts.Removal).Should().Be((0, 1));
        left.Should().Be(0);
        CartRemovalLogStore.Confirmations(records.Single().ConfirmedBy).Should().Equal((true, "Админ Тест"));
    }

    [Fact]
    public async Task SettingOn_Cancelled_KeepsTheLine()
    {
        var (_, records, left) = await RemoveOneLine(enabled: true, withAccessCode: true, new RemovalConfirmation(false, null));
        left.Should().Be(1);
        records.Should().BeEmpty();
    }

    [Fact]
    public async Task SettingOn_WithoutConfiguredCode_AddsNoNewWindow()
    {
        var (prompts, records, left) = await RemoveOneLine(enabled: true, withAccessCode: false, default);
        (prompts.Plain, prompts.Removal).Should().Be((0, 0));
        left.Should().Be(0);
        records.Single().ConfirmedBy.Should().BeNull();
    }

    [Fact]
    public async Task BadgeInThePinWindow_IsWrittenWithThatRemovalOnly()
    {
        var reason = new CartRemovalReasonAnswer("mistake", null, false) { SeniorConfirmedBy = CartRemovalLogStore.BadgeConfirmation("Владелец Тест") };
        var (_, records, _) = await RemoveOneLine(enabled: true, withAccessCode: false, default, reason);
        CartRemovalLogStore.Confirmations(records.Single().ConfirmedBy).Should().Equal((true, "Владелец Тест"));

        var (_, next, _) = await RemoveOneLine(enabled: true, withAccessCode: false, default);
        next.Single().ConfirmedBy.Should().BeNull("подтверждение не переходит на следующее удаление");
    }
}
