using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels.Main;
using Xunit;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-03 (жалоба клиента: «касса не отвечает 2–3 минуты, окно белеет», слабый сенсорный моноблок): без блокирующих полных сборок мусора по своей инициативе,
/// клавиатура Windows запускается не на потоке интерфейса, подсказка поиска не закрывает плитки, версия проверяется и без перезапуска, сторож подвисаний называет, чем занят был ПК.</summary>
[Collection("UiScenarios")]
public sealed class FreezeFixes1203UiTests
{
    public FreezeFixes1203UiTests() => TestHost.Ensure();

    /// <summary>Действие не запускает блокирующую полную сборку (GCKind.FullBlocking). Три попытки: сборку мог запустить параллельный тест.</summary>
    private static void ShouldNotBlockWithFullGc(Action act, string because)
    {
        for (var i = 0; i < 3; i++)
        {
            var before = GC.GetGCMemoryInfo(GCKind.FullBlocking).Index;
            act();
            if (GC.GetGCMemoryInfo(GCKind.FullBlocking).Index == before)
                return;
        }
        Assert.Fail("Запущена блокирующая полная сборка мусора: " + because);
    }

    [Fact]
    public void MemoryOverLimit_IsOnlyLogged_WithoutBlockingFullCollection() =>
        ShouldNotBlockWithFullGc(() => MemoryDiagnostics.ReportOverLimit(1), "замер памяти не должен подтягивать всю кучу из подкачки");

    [Fact]
    public void AfterFullCatalogLoad_NoBlockingFullCollection()
    {
        var method = typeof(AvaloniaCatalogCacheService).GetMethod("CompactMemoryAfterFullLoad", BindingFlags.NonPublic | BindingFlags.Static)!;
        ShouldNotBlockWithFullGc(() => method.Invoke(null, null), "после загрузки каталога кассир уже печатает");
    }

    [AvaloniaFact]
    public async Task WindowsKeyboard_IsStartedOffTheUiThread_AndRepeatedTapsDoNotPileUp()
    {
        UserPreferences.Instance.OwnScreenKeyboard = false;
        var saved = WindowsOperatingSystemKeyboardService.ShowWork;
        using var release = new ManualResetEventSlim(false);
        var calls = 0;
        var workThread = 0;
        try
        {
            // вместо настоящей osk.exe — «зависший» запуск
            WindowsOperatingSystemKeyboardService.ShowWork = () =>
            {
                Interlocked.Increment(ref calls);
                workThread = Environment.CurrentManagedThreadId;
                release.Wait(TimeSpan.FromSeconds(3));
            };
            var service = new WindowsOperatingSystemKeyboardService();
            var ui = Environment.CurrentManagedThreadId;
            var watch = Stopwatch.StartNew();
            service.ShowSystemKeyboard();
            service.ShowSystemKeyboard();
            watch.ElapsedMilliseconds.Should().BeLessThan(1500, "поток интерфейса не ждёт запуска клавиатуры");
            release.Set();
            await WindowsOperatingSystemKeyboardService.Pending;
            workThread.Should().NotBe(ui, "запуск и подъём osk — не на потоке интерфейса");
            calls.Should().Be(1, "пока прежний запуск не кончился, второй не начинается");
        }
        finally
        {
            release.Set();
            WindowsOperatingSystemKeyboardService.ShowWork = saved;
        }
    }

    /// <summary>Поддельная проверка версии: первый раз «новой нет», потом — «есть».</summary>
    private sealed class LaterRelease : IUpdateCheckService
    {
        public int Calls;

        public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
        {
            var n = Interlocked.Increment(ref Calls);
            return Task.FromResult(new UpdateCheckResult(true, n > 1, "1.18.2", n > 1 ? "v1.19.0" : "v1.18.2", null, null));
        }
    }

    [AvaloniaFact]
    public async Task UpdateIsCheckedAgainWhileTheTillStaysOpen_AndOnlyShowsTheBadge()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        var saved = UserPreferences.Instance.LastUpdateCheckUtc;
        MainWindowViewModel? second = null;
        try
        {
            var vm = (MainWindowViewModel)main.DataContext!;
            var check = new LaterRelease();
            second = new MainWindowViewModel(vm.Toolbar, vm.Catalog, vm.Basket, vm.SideMenu,
                TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>(), check);
            // касса только что проверяла версию — повтор по таймеру всё равно идёт
            UserPreferences.Instance.LastUpdateCheckUtc = DateTime.UtcNow;
            second.StartUpdateRecheck(TimeSpan.FromMilliseconds(60));
            second.StartUpdateRecheck(TimeSpan.FromMilliseconds(60));
            UiRobot.WaitFor(() => check.Calls >= 2 && vm.Toolbar.HasUpdateAvailable, 6000).Should().BeTrue("новая версия замечена без перезапуска кассы");
            vm.Toolbar.UpdateNoticeText.Should().Contain("v1.19.0");
            second.StopUpdateRecheck();
            UiShot.Settle(6, 30);
            var after = check.Calls;
            UiShot.Settle(10, 40);
            check.Calls.Should().Be(after, "после остановки проверок нет");
            MainWindowViewModel.UpdateRecheckInterval(new UpdateSettings()).Should().Be(TimeSpan.FromHours(4));
            MainWindowViewModel.UpdateRecheckInterval(new UpdateSettings { MinHoursBetweenChecks = 0 }).Should().Be(TimeSpan.FromHours(4), "не чаще раза в несколько часов");
        }
        finally
        {
            second?.StopUpdateRecheck();
            UserPreferences.Instance.LastUpdateCheckUtc = saved;
            UiRobot.CloseTill(main);
        }
    }

    [Fact]
    public void StallLine_SaysWhatThePcWasBusyWith()
    {
        var before = new DeviceDiagnostics.StallSample(10, 5, 1, 100, 2000, 1000, 1000);
        var after = new DeviceDiagnostics.StallSample(13, 6, 2, 1300, 2500, 1040, 91000);
        DeviceDiagnostics.StallDetails(before, after, 150L << 20, 3900L << 20, 600L << 20, 120L << 20, "MainWindow/TextBox «ProductSearchBox»")
            .Should().Contain("пауза сборщика мусора 1200 мс").And.Contain("gen2 +1")
            .And.Contain("касса 500 мс").And.Contain("поток интерфейса 40 мс")
            .And.Contain("(подкачка) +90000").And.Contain("свободно ОЗУ 150 из 3900 МБ")
            .And.Contain("в ОЗУ 120 МБ").And.Contain("ProductSearchBox");
        DeviceDiagnostics.ShouldReportOngoing(4999, false).Should().BeFalse();
        DeviceDiagnostics.ShouldReportOngoing(5000, false).Should().BeTrue("пишем, не дожидаясь конца подвисания");
        DeviceDiagnostics.ShouldReportOngoing(60000, true).Should().BeFalse("одна строка на подвисание");
    }

    [Fact]
    public void StallWatchdog_ReadsCountersAndThreadStateFromWindows()
    {
        var sample = DeviceDiagnostics.Capture();
        sample.ProcessCpuMs.Should().BeGreaterThan(0);
        sample.PageFaults.Should().BeGreaterThan(0u);
        using var done = new ManualResetEventSlim(false);
        var id = 0;
        using var started = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            id = (int)CurrentThreadId();
            started.Set();
            done.Wait(TimeSpan.FromSeconds(10));
        });
        thread.Start();
        started.Wait(TimeSpan.FromSeconds(5));
        Thread.Sleep(100);
        var (state, _) = DeviceDiagnostics.DescribeThread(id);
        done.Set();
        thread.Join();
        state.Should().StartWith("ждёт", "поток стоит на событии");
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "GetCurrentThreadId")]
    private static extern uint CurrentThreadId();

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void SearchHint_NeverCoversTiles(bool touchScreen)
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        ScreenProfile.TouchForTests = touchScreen;
        var window = new Window { Width = 1024, Height = 768 };
        try
        {
            var view = new CatalogPanelView();
            window.Content = view;
            window.Show();
            UiShot.Pump();
            var box = view.FindControl<TextBox>("ProductSearchBox")!;
            if (touchScreen)
                ToolTip.GetTip(box).Should().BeNull("на сенсорном экране подсказка «висит» после касания и закрывает первый ряд плиток");
            else
            {
                (ToolTip.GetTip(box) as string).Should().Contain("Ctrl+F");
                ToolTip.GetPlacement(box).Should().Be(PlacementMode.Top, "под полем — плитки");
            }
        }
        finally
        {
            ScreenProfile.TouchForTests = null;
            window.Close();
        }
    }
}
