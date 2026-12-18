using System.Reflection;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Tests.Infrastructure;

namespace NurMarketKassa.Tests.Updates;

/// <summary>2026-12-16 (аудит 16.12, п. 2.2а, автообновление): правила «можно ли ставить сейчас», значение настройки по умолчанию, фоновая закачка и заголовки версии. Сеть и Velopack — поддельные.</summary>
public sealed class AutoUpdateGateTests
{
    private static AutoUpdateContext Ctx(bool enabled = true, bool downloaded = true, bool cart = false, bool dialog = false, int queue = 0, bool shift = false, bool other = false) =>
        new(enabled, downloaded, cart, dialog, queue, shift, other);

    [Fact]
    public void CanInstallNow_AllClear_True() => AutoUpdateGate.CanInstallNow(Ctx()).Should().BeTrue();

    [Fact]
    public void CanInstallNow_OpenShift_StillTrue_ShiftLivesOnServer() => AutoUpdateGate.CanInstallNow(Ctx(shift: true)).Should().BeTrue();

    [Theory]
    [InlineData(false, false, false, 0)] // не скачано
    [InlineData(true, true, false, 0)]   // в чеке есть товары
    [InlineData(true, false, true, 0)]   // открыто окно оплаты / диалог
    [InlineData(true, false, false, 1)]  // есть неотправленные продажи
    [InlineData(true, false, false, 7)]
    public void CanInstallNow_Blockers_False(bool downloaded, bool cart, bool dialog, int queue)
    {
        AutoUpdateGate.CanInstallNow(Ctx(downloaded: downloaded, cart: cart, dialog: dialog, queue: queue)).Should().BeFalse();
    }

    [Fact]
    public void CanInstallNow_ReceivingInBackground_False_AndOfferWaits()
    {
        // 2026-12-17: приход в фоне отправляется — перезапуск оборвал бы попытку
        AutoUpdateGate.CanInstallNow(Ctx() with { ReceivingBusy = true }).Should().BeFalse();
        AutoUpdateGate.ShouldOfferAfterShiftClose(Ctx() with { ReceivingBusy = true }).Should().BeFalse();
        AutoUpdateGate.CanInstallNow(Ctx() with { ReceivingBusy = false }).Should().BeTrue();
        AutoUpdateGate.ShouldScheduleOnExit(Ctx() with { ReceivingBusy = true }).Should().BeTrue("при выходе приход всё равно остановлен, он лежит на диске");
    }

    [Theory]
    [InlineData(25, 11, true)]    // ждёт больше суток, касса простаивает
    [InlineData(24, 10, true)]    // ровно на границе
    [InlineData(23, 30, false)]   // ещё не 24 часа
    [InlineData(48, 9, false)]    // кто-то работал меньше 10 минут назад
    public void QuietMoment_NeedsDayOfWaitingAndTenMinutesOfIdle(int waitedHours, int idleMinutes, bool expected) =>
        AutoUpdateGate.ShouldInstallInQuietMoment(Ctx(), TimeSpan.FromHours(waitedHours), TimeSpan.FromMinutes(idleMinutes)).Should().Be(expected);

    [Fact]
    public void QuietMoment_Blockers_False()
    {
        var wait = TimeSpan.FromHours(30);
        var idle = TimeSpan.FromMinutes(30);
        AutoUpdateGate.ShouldInstallInQuietMoment(Ctx(cart: true), wait, idle).Should().BeFalse("в чеке есть товары");
        AutoUpdateGate.ShouldInstallInQuietMoment(Ctx(dialog: true), wait, idle).Should().BeFalse("открыто окно оплаты/приёмки");
        AutoUpdateGate.ShouldInstallInQuietMoment(Ctx(queue: 1), wait, idle).Should().BeFalse("есть неотправленные чеки");
        AutoUpdateGate.ShouldInstallInQuietMoment(Ctx() with { ReceivingBusy = true }, wait, idle).Should().BeFalse("приход отправляется");
        AutoUpdateGate.ShouldInstallInQuietMoment(Ctx(enabled: false), wait, idle).Should().BeFalse("автообновление выключено");
        AutoUpdateGate.ShouldInstallInQuietMoment(Ctx(other: true), wait, idle).Should().BeFalse("установщик закрыл бы вторую копию");
        AutoUpdateGate.ShouldInstallInQuietMoment(Ctx(downloaded: false), wait, idle).Should().BeFalse("нечего ставить");
        AutoUpdateGate.ShouldInstallInQuietMoment(Ctx(shift: true), wait, idle).Should().BeTrue("открытая смена — не помеха: она на сервере");
    }

    [Fact]
    public void OfferAfterShiftClose_NeedsEnabled_ClosedShift_NoOtherCopy()
    {
        AutoUpdateGate.ShouldOfferAfterShiftClose(Ctx()).Should().BeTrue();
        AutoUpdateGate.ShouldOfferAfterShiftClose(Ctx(enabled: false)).Should().BeFalse();
        AutoUpdateGate.ShouldOfferAfterShiftClose(Ctx(shift: true)).Should().BeFalse();
        AutoUpdateGate.ShouldOfferAfterShiftClose(Ctx(other: true)).Should().BeFalse();
        AutoUpdateGate.ShouldOfferAfterShiftClose(Ctx(cart: true)).Should().BeFalse();
        AutoUpdateGate.ShouldOfferAfterShiftClose(Ctx(queue: 2)).Should().BeFalse();
        AutoUpdateGate.ShouldOfferAfterShiftClose(Ctx(dialog: true)).Should().BeFalse();
    }

    [Fact]
    public void ScheduleOnExit_NeedsEnabledAndDownloaded_AndIgnoresQueueAndCart()
    {
        AutoUpdateGate.ShouldScheduleOnExit(Ctx(queue: 5, cart: true, shift: true)).Should().BeTrue(); // очередь лежит в базе на диске
        AutoUpdateGate.ShouldScheduleOnExit(Ctx(enabled: false)).Should().BeFalse();
        AutoUpdateGate.ShouldScheduleOnExit(Ctx(downloaded: false)).Should().BeFalse();
        AutoUpdateGate.ShouldScheduleOnExit(Ctx(other: true)).Should().BeFalse(); // установщик закрыл бы вторую копию
    }

    [Theory]
    [InlineData(true, true, "1.18.9", null, false, true)]
    [InlineData(true, true, "1.18.9", "1.18.9", false, false)]  // эта версия уже скачана
    [InlineData(true, true, "v1.18.9", "1.18.9", false, false)]
    [InlineData(true, true, "1.18.10", "1.18.9", false, true)]  // вышла ещё новее
    [InlineData(true, true, null, "1.18.9", false, true)]       // версия неизвестна (значок) — качаем последнюю
    [InlineData(false, true, "1.18.9", null, false, false)]     // автообновление выключено
    [InlineData(true, false, "1.18.9", null, false, false)]     // Android, Linux-архив, запуск из папки
    [InlineData(true, true, "1.18.9", null, true, false)]       // уже идёт закачка
    public void ShouldDownload(bool allowed, bool supported, string? latest, string? downloaded, bool downloading, bool expected) =>
        AutoUpdateGate.ShouldDownload(allowed, supported, latest, downloaded, downloading).Should().Be(expected);

    [Fact]
    public void Preference_DefaultsToOn_ForNewSettings() => new UserPreferences().AutoUpdateEnabled.Should().BeTrue();

    [Fact]
    public void Preference_IsKept_WhenCompanyIsSwitched_ItIsAPcSetting()
    {
        var target = new UserPreferences { AutoUpdateEnabled = false };
        CompanyScopedSettings.ResetForAccountSwitch(target);
        target.AutoUpdateEnabled.Should().BeFalse("настройка относится к этому компьютеру, а не к компании");
    }
}

[Collection("UserPreferences")]
public sealed class AutoUpdateCoordinatorTests : IDisposable
{
    private readonly bool _was = UserPreferences.Instance.AutoUpdateEnabled;

    public void Dispose() => UserPreferences.Instance.AutoUpdateEnabled = _was;

    /// <summary>2026-12-17: очередь прихода в фоне — подмена (настоящая очередь — общий синглтон, стенды других тестов её не должны задевать).</summary>
    private static AutoUpdateCoordinator NewCoordinator(IAppUpdateService update, int activeReceivings = 0) =>
        new(update) { ActiveReceivings = () => activeReceivings };

    private sealed class FakeUpdate : IAppUpdateService
    {
        public bool Supported = true;
        public bool Available = true;
        public bool Fail;
        public int Downloads;
        public int ExitSchedules;
        public int Restarts;
        public string Version = "1.18.9";
        public string? Downloaded;

        public bool HasPendingUpdate => Available;
        public bool SupportsBackgroundInstall => Supported;
        public bool IsUpdateDownloaded => Downloaded != null;
        string? IAppUpdateService.DownloadedVersion => Downloaded;
        public Task<AppUpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AppUpdateCheckResult(true, Available, "1.18.8", Available ? Version : null, null));
        public Task DownloadAsync(Action<int> onProgress, CancellationToken cancellationToken = default)
        {
            Downloads++;
            if (Fail)
                throw new InvalidOperationException("нет сети");
            Downloaded = Version;
            return Task.CompletedTask;
        }
        public void ApplyUpdateAndRestart() => Restarts++;
        public bool ScheduleApplyOnExit() { ExitSchedules++; return true; }
        public Task<IReadOnlyList<AppReleaseVersion>> ListVersionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AppReleaseVersion>>(Array.Empty<AppReleaseVersion>());
        public bool PrepareRollback(string version) => false;
        public Task<string?> GetReleaseNotesAsync(string version, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    [Fact]
    public async Task Download_Silent_WhenEnabled_AndMarksDownloaded()
    {
        UserPreferences.Instance.AutoUpdateEnabled = true;
        var fake = new FakeUpdate();
        var c = NewCoordinator(fake);

        (await c.EnsureDownloadedAsync("1.18.9")).Should().BeTrue();

        fake.Downloads.Should().Be(1);
        c.IsDownloaded.Should().BeTrue();
        c.DownloadedVersion.Should().Be("1.18.9");
        // повтор той же версии — второй закачки нет
        (await c.EnsureDownloadedAsync("1.18.9")).Should().BeTrue();
        fake.Downloads.Should().Be(1);
    }

    [Fact]
    public async Task Download_Disabled_DoesNothing_ButManualClickStillDownloads()
    {
        UserPreferences.Instance.AutoUpdateEnabled = false;
        var fake = new FakeUpdate();
        var c = NewCoordinator(fake);

        (await c.EnsureDownloadedAsync("1.18.9")).Should().BeFalse();
        fake.Downloads.Should().Be(0);

        (await c.EnsureDownloadedAsync(null, manual: true)).Should().BeTrue();
        fake.Downloads.Should().Be(1);
    }

    [Fact]
    public async Task Download_Error_DoesNotThrow_AndLeavesNotDownloaded()
    {
        UserPreferences.Instance.AutoUpdateEnabled = true;
        var fake = new FakeUpdate { Fail = true };
        var c = NewCoordinator(fake);

        (await c.EnsureDownloadedAsync("1.18.9")).Should().BeFalse();

        c.IsDownloaded.Should().BeFalse();
        c.IsDownloading.Should().BeFalse("флаг закачки снят — следующая проверка попробует снова");
    }

    [Fact]
    public async Task Download_NotSupported_Android_Linux_Skipped()
    {
        UserPreferences.Instance.AutoUpdateEnabled = true;
        var fake = new FakeUpdate { Supported = false };
        var c = NewCoordinator(fake);

        (await c.EnsureDownloadedAsync("1.18.9")).Should().BeFalse();
        fake.Downloads.Should().Be(0);
    }

    [Fact]
    public async Task ExitSchedule_OnlyWhenEnabledAndDownloaded()
    {
        UserPreferences.Instance.AutoUpdateEnabled = true;
        var fake = new FakeUpdate();
        var c = NewCoordinator(fake);

        c.ScheduleInstallOnExit();
        fake.ExitSchedules.Should().Be(0, "ничего не скачано");

        await c.EnsureDownloadedAsync("1.18.9");
        c.ScheduleInstallOnExit();
        fake.ExitSchedules.Should().Be(1);

        UserPreferences.Instance.AutoUpdateEnabled = false;
        c.ScheduleInstallOnExit();
        fake.ExitSchedules.Should().Be(1, "автообновление выключено");
    }

    [Fact]
    public async Task BuildContext_ReceivingBusy_FollowsQueue_AndFailsSafe()
    {
        UserPreferences.Instance.AutoUpdateEnabled = true;
        var c = NewCoordinator(new FakeUpdate(), activeReceivings: 0);
        c.BuildContext(false).ReceivingBusy.Should().BeFalse();
        c.ActiveReceivings = () => 2;
        c.BuildContext(false).ReceivingBusy.Should().BeTrue("идёт отправка прихода");
        c.ActiveReceivings = () => throw new InvalidOperationException("файл очереди недоступен");
        c.BuildContext(false).ReceivingBusy.Should().BeTrue("не смогли прочитать — считаем «отправляется»");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task QuietInstall_DecidedAfterDayOfWaiting_AndPostponeHoldsFourHours()
    {
        UserPreferences.Instance.AutoUpdateEnabled = true;
        var now = new DateTime(2026, 12, 17, 3, 0, 0, DateTimeKind.Utc);
        var cartBusy = false;
        var active = 0;
        var c = NewCoordinator(new FakeUpdate());
        c.UtcNow = () => now;
        c.CartBusy = () => cartBusy;
        c.ActiveReceivings = () => active;
        var idle = TimeSpan.FromMinutes(15);

        c.IsQuietInstallMoment(false, idle).Should().BeFalse("ничего не скачано");
        await c.EnsureDownloadedAsync("1.18.9");
        c.DownloadedFor().Should().Be(TimeSpan.Zero);
        c.IsQuietInstallMoment(false, idle).Should().BeFalse("только что скачано");

        now = now.AddHours(23);
        c.IsQuietInstallMoment(false, idle).Should().BeFalse("ещё нет суток");
        now = now.AddHours(2);
        c.DownloadedFor().Should().Be(TimeSpan.FromHours(25));
        c.IsQuietInstallMoment(false, idle).Should().BeTrue("ждёт больше суток, касса простаивает");
        c.IsQuietInstallMoment(false, TimeSpan.FromMinutes(3)).Should().BeFalse("кассир только что работал");
        c.IsQuietInstallMoment(true, idle).Should().BeFalse("открыто окно");

        cartBusy = true;
        c.IsQuietInstallMoment(false, idle).Should().BeFalse("в чеке есть товары");
        cartBusy = false;
        active = 1;
        c.IsQuietInstallMoment(false, idle).Should().BeFalse("приход отправляется");
        active = 0;
        c.IsQuietInstallMoment(false, idle).Should().BeTrue();

        c.PostponeQuietInstall(); // кассир нажал «Позже»
        c.IsQuietInstallMoment(false, idle).Should().BeFalse();
        now = now.AddHours(3);
        c.IsQuietInstallMoment(false, idle).Should().BeFalse("до конца четырёх часов");
        now = now.AddHours(2);
        c.IsQuietInstallMoment(false, idle).Should().BeTrue("пауза «Позже» прошла");
    }

    [Fact]
    public async Task QuietInstall_NewVersionRestartsTheDayOfWaiting()
    {
        UserPreferences.Instance.AutoUpdateEnabled = true;
        var now = new DateTime(2026, 12, 17, 3, 0, 0, DateTimeKind.Utc);
        var fake = new FakeUpdate();
        var c = NewCoordinator(fake);
        c.UtcNow = () => now;
        await c.EnsureDownloadedAsync("1.18.9");
        now = now.AddHours(30);
        c.DownloadedFor().Should().Be(TimeSpan.FromHours(30));

        fake.Version = "1.18.10";
        await c.EnsureDownloadedAsync("1.18.10"); // вышла ещё новее — скачана новая
        c.DownloadedFor().Should().Be(TimeSpan.Zero, "сутки считаются заново для новой версии");
    }

    [Fact]
    public async Task OfferAfterShiftClose_RaisedOnlyWhenEnabledAndDownloaded()
    {
        UserPreferences.Instance.AutoUpdateEnabled = true;
        var c = NewCoordinator(new FakeUpdate());
        var raised = 0;
        c.OfferRequested += () => raised++;

        c.RequestOfferAfterShiftClose();
        raised.Should().Be(0);

        await c.EnsureDownloadedAsync("1.18.9");
        c.RequestOfferAfterShiftClose();
        raised.Should().Be(1);
    }
}

/// <summary>2026-12-16: касса шлёт версию и вид программы в каждом запросе («список версий касс у владельца», запрос Умару 16.12).</summary>
[Collection("OwnerModeSerial")]
public sealed class AppVersionHeadersTests : IDisposable
{
    private static readonly PropertyInfo IsOwner = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly bool _was = AppMode.IsOwner;
    private readonly FakeNurCrmServer _fake = new();

    public void Dispose()
    {
        IsOwner.SetValue(null, _was);
        _fake.Dispose();
    }

    [Theory]
    [InlineData(false, "kassa")]
    [InlineData(true, "owner")]
    public async Task Request_Carries_AppVersion_And_AppKind(bool owner, string kind)
    {
        IsOwner.SetValue(null, owner);
        _fake.StubLogin();
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = _fake.Url });

        await api.LoginAsync("cashier@test.kg", "12345678");

        var entry = _fake.Server.LogEntries.First(e => e.RequestMessage.Path.Contains("/auth/login/"));
        entry.RequestMessage.Headers!["X-App-Version"].First().Should().Be(AppVersionInfo.CurrentVersionLabel);
        entry.RequestMessage.Headers!["X-App-Kind"].First().Should().Be(kind);
        entry.RequestMessage.Headers!["X-NurMarket-Client"].First().Should().NotBeNullOrEmpty("прежний заголовок не пропал");
    }
}
