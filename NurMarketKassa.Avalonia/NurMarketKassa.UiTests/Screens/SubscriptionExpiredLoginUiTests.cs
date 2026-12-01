using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-30 (задача H, владелец): «истёк срок подписки → не выкидывать с ошибкой, а возвращать на экран логин/пароль». Касса и программа владельца: вход с истёкшей подпиской
/// даёт false без окна-«ошибки» (PosAlertDialog) и без закрытия программы; причина — в <see cref="SubscriptionLoginGate"/>; окно входа остаётся и показывает текст;
/// посреди работы — сверка с сервером (оплатили — не выходим), выход на вход БЕЗ стирания сохранённого входа (auth.dat), с текстом причины.</summary>
[Collection("UiScenarios")]
public sealed class SubscriptionExpiredLoginUiTests : IDisposable
{
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private static readonly PropertyInfo LastCompanyProp = typeof(CompanyInfoService).GetProperty(nameof(CompanyInfoService.LastCompany))!;
    private static readonly PropertyInfo LastLoadedProp = typeof(CompanyInfoService).GetProperty(nameof(CompanyInfoService.LastLoadedAtUtc))!;
    private static readonly BindingFlags Inst = BindingFlags.NonPublic | BindingFlags.Instance;

    private readonly bool _wasOwner = AppMode.IsOwner;
    private readonly string? _savedEnd = UserPreferences.Instance.SubscriptionEndDateRaw;
    private readonly string? _savedPlanName = UserPreferences.Instance.LastKnownPlanName;
    private readonly object? _savedCompany = LastCompanyProp.GetValue(null);
    private readonly object? _savedLoaded = LastLoadedProp.GetValue(null);
    private readonly List<string> _log = new();

    public SubscriptionExpiredLoginUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        SubscriptionLoginGate.Clear();
        AuthViewModel.StartupNotice = null;
        PosLogger.Mirror = (category, message) => { lock (_log) _log.Add(category + ": " + message); };
    }

    public void Dispose()
    {
        PosLogger.Mirror = null;
        IsOwnerProp.SetValue(null, _wasOwner);
        UserPreferences.Instance.SubscriptionEndDateRaw = _savedEnd;
        UserPreferences.Instance.LastKnownPlanName = _savedPlanName;
        LastCompanyProp.SetValue(null, _savedCompany);
        LastLoadedProp.SetValue(null, _savedLoaded);
        CompanyInfoService.ApplyLoadedOverride = null;
        SubscriptionLoginGate.Clear();
        AuthViewModel.StartupNotice = null;
    }

    private static async Task LoginAsync(string role = "owner")
    {
        UiFake.Server.Json("POST", "/api/users/auth/login/", 200,
            "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"" + role + "\",\"can_view_settings\":true}}");
        UiFake.Server.Json("GET", "/api/users/profile/", 200,
            "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"" + role + "\",\"can_view_settings\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
    }

    /// <summary>Сервер (подмена загрузки компании) отдаёт этот срок; сохранённая дата и «свежая» компания — тоже, чтобы запуск не взял кэш помимо подмены.</summary>
    private static void ServerSays(DateTimeOffset end)
    {
        UserPreferences.Instance.SubscriptionEndDateRaw = end.ToString("O");
        UiFake.Server.Json("GET", "/api/users/company/", 200, "{\"id\":\"fake-company-1\",\"name\":\"Тест\",\"end_date\":\"" + end.ToString("O") + "\"}");
        LastCompanyProp.SetValue(null, null);
        LastLoadedProp.SetValue(null, DateTime.MinValue);
        CompanyInfoService.ApplyLoadedOverride = (_, _) =>
        {
            var left = end - DateTimeOffset.Now;
            return new SubscriptionStatus(left <= TimeSpan.Zero, false, (int)Math.Ceiling(left.TotalDays), end);
        };
    }

    private bool LogHas(string part)
    {
        lock (_log)
            return _log.Any(l => l.Contains(part, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class FakeShell : IMainShell
    {
        public bool Abandoned;
        public Task<bool> InitializeApplicationAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public void PlaceOnPrimaryScreen() { }
        public void AbandonBeforeShow() => Abandoned = true;
    }

    private static UserSession SavedSession() => new()
    {
        AccessToken = "a",
        RefreshToken = "r",
        ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
        UserId = "u1",
        Login = "cashier@test.kg",
        DisplayName = "Тест Кассир",
        Role = "owner",
    };

    [AvaloniaFact]
    public async Task Text_NamesTheDate_AndIsDifferentOnAllFiveLanguages()
    {
        await TestHost.WarmAsync();
        var end = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var texts = new List<string>();
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UiShot.Setup(UiTheme.Light, lang);
            var text = SubscriptionLoginGate.Text(end);
            text.Should().Contain("15.11.2026", $"дата окончания видна ({lang})");
            text.Should().Contain("nurcrm.kg", $"куда продлевать ({lang})");
            texts.Add(text);
        }

        texts.Distinct().Should().HaveCount(5, "пять языков — пять разных текстов");
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        SubscriptionLoginGate.Text(end).Should().Be("Срок подписки истёк 15.11.2026. Продлите на nurcrm.kg и войдите снова. Данные и неотправленные продажи сохранены.");
    }

    // ── вход с истёкшей подпиской ─────────────────────────────────────────────────

    [AvaloniaFact]
    public async Task Owner_Startup_ExpiredSubscription_ReturnsFalse_NoErrorDialog_GateRaised()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginAsync();
        IsOwnerProp.SetValue(null, true);
        var end = DateTimeOffset.Now.AddDays(-3);
        ServerSays(end);

        var shell = new OwnerShellWindow();
        UiRobot.Reset(shell);
        using var guard = UiRobot.Guard();
        var closed = false;
        shell.Closed += (_, _) => closed = true;
        try
        {
            var canOpen = await shell.InitializeApplicationAsync();

            canOpen.Should().BeFalse("подписка истекла — окно владельца не открывается");
            SubscriptionLoginGate.IsRaised.Should().BeTrue("причина помечена для экрана входа");
            UiRobot.Opened.OfType<PosAlertDialog>().Should().BeEmpty("окно-«ошибка» с «Отложить ошибку» больше не показывается");
            LogHas("subscription alert failed").Should().BeFalse("и попытки показать его нет");
            UiRobot.Problems.Should().BeEmpty();

            ((IMainShell)shell).AbandonBeforeShow();
            UiShot.Pump();
            closed.Should().BeTrue("не показанное окно закрывается тихо и снимает подписки на события");
            SubscriptionLoginGate.TakePending().Should().Be(SubscriptionLoginGate.Text(end));
        }
        finally
        {
            UiRobot.CloseAll();
        }
    }

    [AvaloniaFact]
    public async Task Cashier_Startup_ExpiredSubscription_ReturnsFalse_NoErrorDialog_GateRaised()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginAsync("cashier");
        IsOwnerProp.SetValue(null, false);
        var end = DateTimeOffset.Now.AddDays(-1);
        ServerSays(end);

        var shell = TestHost.Services.GetRequiredService<MainWindow>();
        UiRobot.Reset(shell);
        using var guard = UiRobot.Guard();
        try
        {
            var canOpen = await shell.InitializeApplicationAsync();

            canOpen.Should().BeFalse("подписка истекла — касса не открывается");
            SubscriptionLoginGate.IsRaised.Should().BeTrue();
            UiRobot.Opened.OfType<PosAlertDialog>().Should().BeEmpty("окно-«ошибка» и открытие браузера убраны");
            LogHas("Subscription alert dialog failed").Should().BeFalse();
            UiRobot.Problems.Should().BeEmpty();
            SubscriptionLoginGate.TakePending().Should().Be(SubscriptionLoginGate.Text(end));

            ((IMainShell)shell).AbandonBeforeShow();
            UiShot.Pump();
            shell.IsVisible.Should().BeFalse();
        }
        finally
        {
            UiRobot.CloseAll();
        }
    }

    [AvaloniaFact]
    public async Task LoginWindow_StaysOnScreen_AndShowsNotice_WhenShellRefusedBecauseOfSubscription()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var login = (LoginWindow?)TestHost.Services.GetService(typeof(LoginWindow)) ?? new LoginWindow();
        UiRobot.Reset(login);
        UiShot.Render(login).Dispose();
        login.Show();
        UiShot.Settle(4, 20);
        try
        {
            var stay = typeof(LoginWindow).GetMethod("StayOnLoginWhenSubscriptionBlocked", Inst)!;
            var entering = typeof(LoginWindow).GetField("_enteringMain", Inst)!;
            var vm = (AuthViewModel)login.DataContext!;
            var shell = new FakeShell();

            // отказ не из-за подписки — окно входа ничего не делает (дальше работает прежний путь)
            entering.SetValue(login, true);
            ((bool)stay.Invoke(login, [shell])!).Should().BeFalse();
            shell.Abandoned.Should().BeFalse();

            var end = DateTimeOffset.Now.AddDays(-5);
            SubscriptionLoginGate.Block(new SubscriptionStatus(true, false, -5, end));
            ((bool)stay.Invoke(login, [shell])!).Should().BeTrue("отказ по подписке обработан");
            UiShot.Pump();

            shell.Abandoned.Should().BeTrue("созданное окно оболочки закрыто");
            ((bool)entering.GetValue(login)!).Should().BeFalse("можно войти снова после продления, не перезапуская программу");
            vm.ErrorMessage.Should().Be(SubscriptionLoginGate.Text(end), "на экране входа — понятная причина");
            vm.IsLoading.Should().BeFalse();
            login.IsVisible.Should().BeTrue("программа не закрылась (раньше — Shutdown)");
            SubscriptionLoginGate.IsRaised.Should().BeFalse();
        }
        finally
        {
            login.Close();
            UiShot.Pump();
        }
    }

    // ── во время работы ─────────────────────────────────────────────────────────────

    [AvaloniaFact]
    public async Task Owner_Monitor_ServerSaysPaid_DoesNotSignOut()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginAsync();
        IsOwnerProp.SetValue(null, true);
        ServerSays(DateTimeOffset.Now.AddDays(30)); // по подмене сервер отдаёт новую (оплаченную) дату
        UserPreferences.Instance.SubscriptionEndDateRaw = DateTimeOffset.Now.AddDays(-1).ToString("O"); // а в сохранённой — старая

        var shell = new OwnerShellWindow();
        UiRobot.Reset(shell);
        using var guard = UiRobot.Guard();
        try
        {
            shell.Show();
            UiShot.Settle(3, 30);

            var signedOut = await shell.CheckSubscriptionOnceAsync(CancellationToken.None);

            signedOut.Should().BeFalse("по старой дате не выкидываем: сервер уже знает про оплату");
            shell.IsVisible.Should().BeTrue();
            UiRobot.Opened.OfType<LoginWindow>().Should().BeEmpty();
        }
        finally
        {
            UiRobot.CloseAll();
            shell.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Owner_Monitor_ExpiredConfirmedByServer_ReturnsToLogin_KeepsSavedLogin_ShowsNotice()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginAsync();
        IsOwnerProp.SetValue(null, true);
        var end = DateTimeOffset.Now.AddDays(-2);
        ServerSays(end);
        var sessions = TestHost.Services.GetRequiredService<IAuthSessionManager>();
        await sessions.SaveSessionAsync(SavedSession());

        var shell = new OwnerShellWindow();
        UiRobot.Reset(shell);
        using var guard = UiRobot.Guard();
        try
        {
            shell.Show();
            UiShot.Settle(3, 30);

            var signedOut = await shell.CheckSubscriptionOnceAsync(CancellationToken.None);
            UiShot.Settle(4, 20);

            signedOut.Should().BeTrue("срок истёк по свежему ответу сервера — выход на экран входа");
            shell.IsVisible.Should().BeFalse("окно владельца закрыто");
            var login = UiRobot.Last<LoginWindow>();
            login.Should().NotBeNull("открыт экран входа");
            login!.IsVisible.Should().BeTrue();
            ((AuthViewModel)login.DataContext!).ErrorMessage.Should().Be(SubscriptionLoginGate.Text(end), "экран входа объясняет причину");
            (await sessions.LoadSessionAsync()).Should().NotBeNull("сохранённый вход (auth.dat) не стирается — после продления вход проходит без перезапуска");
            UiRobot.Opened.OfType<PosAlertDialog>().Should().BeEmpty();
        }
        finally
        {
            await sessions.ClearSessionAsync();
            UiRobot.CloseAll();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Owner_RegularSignOut_StillErasesSavedLogin()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginAsync();
        IsOwnerProp.SetValue(null, true);
        var sessions = TestHost.Services.GetRequiredService<IAuthSessionManager>();
        await sessions.SaveSessionAsync(SavedSession());

        var shell = new OwnerShellWindow();
        UiRobot.Reset(shell);
        using var guard = UiRobot.Guard();
        try
        {
            shell.Show();
            UiShot.Settle(3, 30);

            await shell.SignOutAsync();
            UiShot.Settle(4, 20);

            (await sessions.LoadSessionAsync()).Should().BeNull("обычный выход («Выйти») стирает сохранённый вход, как и раньше");
            ((AuthViewModel)UiRobot.Last<LoginWindow>()!.DataContext!).ErrorMessage.Should().BeNullOrEmpty("без причины — экран входа чистый");
        }
        finally
        {
            await sessions.ClearSessionAsync();
            UiRobot.CloseAll();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Cashier_ExpiredDuringSession_ReturnsToLogin_KeepsSavedLogin_ShowsNotice()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginAsync("cashier");
        IsOwnerProp.SetValue(null, false);
        var end = DateTimeOffset.Now.AddDays(-1);
        ServerSays(end);
        var sessions = TestHost.Services.GetRequiredService<IAuthSessionManager>();
        await sessions.SaveSessionAsync(SavedSession());

        var main = TestHost.Services.GetRequiredService<MainWindow>();
        UiRobot.Reset(main);
        using var guard = UiRobot.Guard();
        try
        {
            main.Show();
            UiShot.Settle(6, 30);

            var handle = typeof(MainWindow).GetMethod("HandleSubscriptionExpiredDuringSessionAsync", Inst)!;
            await (Task)handle.Invoke(main, [new SubscriptionStatus(true, false, -1, end)])!;
            UiShot.Settle(4, 20);

            var login = UiRobot.Last<LoginWindow>();
            login.Should().NotBeNull("касса вернула на экран входа");
            ((AuthViewModel)login!.DataContext!).ErrorMessage.Should().Be(SubscriptionLoginGate.Text(end), "кассир видит причину");
            (await sessions.LoadSessionAsync()).Should().NotBeNull("сохранённый вход не стирается (раньше NavigateToLoginAsync() стирал его)");
        }
        finally
        {
            await sessions.ClearSessionAsync();
            UiRobot.CloseAll();
            UiShot.Pump();
        }
    }
}
