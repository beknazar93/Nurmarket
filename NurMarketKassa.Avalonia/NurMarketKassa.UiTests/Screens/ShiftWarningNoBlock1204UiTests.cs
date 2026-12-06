using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04 (живая проверка 1.18.2): предупреждение перед автозакрытием смены в 23:59 было модальным окном — отсчёт стоял, пока не нажмут «ОК»
/// (никого за кассой — смена не закрывалась), и само это окно считалось «открытым окном» (ждать ещё до 15 минут). Те же окна были у предупреждений за 30/15/5 минут
/// до серверного закрытия, у итога серверного закрытия и у предупреждения перед автовыходом. Предупреждения теперь — плашки в углу: ничего не останавливают.</summary>
[Collection("UiScenarios")]
public sealed class ShiftWarningNoBlock1204UiTests : IDisposable
{
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly string _sphere = UserPreferences.Instance.MarketSphere;
    private readonly string? _detail = UserPreferences.Instance.MarketSphereDetail;
    private readonly bool? _autoClose = UserPreferences.Instance.ShiftAutoCloseMidnight;
    private readonly Func<DateTime> _midnightClock = MidnightShiftRule.NowProvider;
    private readonly Func<DateTime> _ageClock = ShiftAgeWarning.NowProvider;
    private readonly string _shiftId = Guid.NewGuid().ToString();

    public ShiftWarningNoBlock1204UiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
    }

    public void Dispose()
    {
        MidnightShiftRule.NowProvider = _midnightClock;
        ShiftAgeWarning.NowProvider = _ageClock;
        ShiftAgeWarning.Remember(null, null);
        ServerShiftClosedState.Clear();
        var p = UserPreferences.Instance;
        p.MarketSphere = _sphere;
        p.MarketSphereDetail = _detail;
        p.ShiftAutoCloseMidnight = _autoClose;
        PosApp.ActiveShiftId = _savedShift;
        Session.ActiveShiftId = _savedShift;
        SuccessToast.CloseAll();
        UiShot.Pump();
    }

    private static IAppSession Session => TestHost.Services.GetRequiredService<IAppSession>();

    private static T Field<T>(MainWindow main, string name) =>
        (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;

    private static object? Call(MainWindow main, string name, params object?[] args) =>
        typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, args);

    private static bool WorkTimeBusy(MainWindow main) => (bool)Call(main, "WorkTimeBusy")!;

    private async Task<MainWindow> OpenMainAsync(bool grocery)
    {
        await TestHost.WarmAsync();
        var p = UserPreferences.Instance;
        p.MarketSphere = MarketSpheres.Grocery;
        p.MarketSphereDetail = null;
        p.ShiftAutoCloseMidnight = grocery ? null : false;
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        using (UiShot.Render(main, new UiSize(1366, 768))) { }
        main.Activate();
        UiShot.Settle(10, 40);
        await TestHost.QuiesceAsync();
        // Свои такты вместо таймеров окна: часы в тесте подменены.
        Call(main, "StopMidnightShiftWatch");
        Call(main, "StopWorkTimeWatch");
        PosApp.ActiveShiftId = _shiftId;
        Session.ActiveShiftId = _shiftId;
        UiShot.Settle(3, 20);
        UiRobot.Reset(main);
        return main;
    }

    private static void CloseMain(MainWindow main)
    {
        UiRobot.CloseAll();
        UiRobot.Main = null;
        PosApp.ActiveShiftId = null; // с открытой сменой закрытие окна кассы спрашивает подтверждение — в тесте ответить некому
        Session.ActiveShiftId = null;
        main.Close();
        UiShot.Pump();
    }

    private static bool ToastShown(string text) =>
        UiRobot.Opened.Any(w => w.IsVisible && !w.ShowActivated && AutomationProperties.GetName(w) == text);

    [AvaloniaFact]
    public async Task MidnightWarning_DoesNotStopCountdown_AndClosingIsNotDelayed()
    {
        var main = await OpenMainAsync(grocery: true);
        try
        {
            var clock = new DateTime(2026, 12, 4, 23, 57, 0);
            MidnightShiftRule.NowProvider = () => clock;
            ShiftAgeWarning.Remember(_shiftId, new DateTime(2026, 12, 4, 9, 0, 0));
            ShiftCashOperationsStore.Append(new CashOperationModel // движение в смене
            {
                Type = "Внесение", Kind = CashOperationModel.ResolveKind("Внесение"), Amount = 100m, Cashier = "тест", Reason = "Прочее", Comment = "тест",
            });
            using var guard = UiRobot.Guard(4000);

            await (Task)Call(main, "MidnightShiftTickAsync")!;
            UiShot.Settle(3, 20);
            UiRobot.Problems.Should().BeEmpty("предупреждение не должно быть окном, ждущим «ОК»");
            var first = Field<string>(main, "_midnightWarnLine");
            first.Should().Contain("2:00");
            ToastShown(first).Should().BeTrue("предупреждение показано плашкой");
            WorkTimeBusy(main).Should().BeFalse("своё предупреждение не считается открытым окном");

            clock = clock.AddSeconds(30);
            await (Task)Call(main, "MidnightShiftTickAsync")!;
            Field<string>(main, "_midnightWarnLine").Should().Contain("1:30", "отсчёт идёт, никто ничего не нажимал");

            clock = new DateTime(2026, 12, 4, 23, 59, 0);
            await (Task)Call(main, "MidnightShiftTickAsync")!;
            Field<int>(main, "_midnightAttempts").Should().Be(1, "в 23:59 закрытие начинается сразу, а не через 15 минут ожидания окна");
            var until = Environment.TickCount64 + 40000;
            while (Field<int>(main, "_midnightClosing") != 0 && Environment.TickCount64 < until)
            {
                await Task.Delay(50);
                UiShot.Pump();
            }
            Field<int>(main, "_midnightClosing").Should().Be(0, "закрытие не ждёт нажатий: " + string.Join("; ", UiRobot.Problems) + " " + UiRobot.OpenNames());
        }
        finally
        {
            CloseMain(main);
        }
    }

    /// <summary>2026-12-05 (живая проверка): смену закрыли в 08:14, а в тексте было 08:16 (время бралось после окна Z); писал «чек в корзине сохранён» при пустой
    /// корзине; плашка висела и после открытия следующей смены.</summary>
    [AvaloniaFact]
    public async Task MidnightClosedNotice_CloseTime_NoCartForEmptyCart_GoneWhenNextShiftOpens()
    {
        var main = await OpenMainAsync(grocery: true);
        try
        {
            var clock = new DateTime(2026, 12, 5, 8, 12, 0);
            MidnightShiftRule.NowProvider = () => clock;
            ShiftAgeWarning.Remember(_shiftId, new DateTime(2026, 12, 4, 9, 0, 0));
            var deposit = new CashOperationModel
            {
                Type = "Внесение", Kind = CashOperationModel.ResolveKind("Внесение"), Amount = 100m, Cashier = "тест", Reason = "Прочее", Comment = "тест",
            };
            ShiftCashOperationsStore.Append(deposit); // движение в смене
            ShiftCashOperationsStore.MarkSynced(deposit.Id, "flow-1"); // уже на сервере — перед закрытием досылать нечего
            UiFake.Server.Json("POST", $"/api/construction/shifts/{_shiftId}/close/", 200, "{\"id\":\"" + _shiftId + "\",\"status\":\"closed\"}");
            var reportShown = false;
            UiRobot.WhenOpened<NurMarketKassa.AvaloniaHost.Views.Dialogs.ShiftDetailsDialog>(report =>
            {
                reportShown = true;
                clock = new DateTime(2026, 12, 5, 8, 16, 0); // окно отчёта простояло две минуты
                report.Close();
            });
            using var guard = UiRobot.Guard(8000);

            await (Task)Call(main, "MidnightShiftTickAsync")!;
            clock = new DateTime(2026, 12, 5, 8, 14, 0);
            await (Task)Call(main, "MidnightShiftTickAsync")!;
            var until = Environment.TickCount64 + 40000;
            while (Field<int>(main, "_midnightClosing") != 0 && Environment.TickCount64 < until)
            {
                await Task.Delay(50);
                UiShot.Pump();
            }
            Session.IsShiftOpen.Should().BeFalse("смена закрылась сама: " + string.Join("; ", UiRobot.Problems) + " " + UiRobot.OpenNames());
            reportShown.Should().BeTrue("после закрытия показан отчёт");
            var expected = MidnightShiftTexts.Closed(new DateTime(2026, 12, 5, 8, 14, 0), cartKept: false);
            Field<string?>(main, "_midnightClosedNotice").Should().Be(expected, "время — когда закрыли, корзина пуста");
            expected.Should().Contain("08:14").And.NotContain("корзин");
            ToastShown(expected).Should().BeTrue("уведомление ждёт кассира");

            await (Task)Call(main, "MidnightShiftTickAsync")!;
            ToastShown(expected).Should().BeTrue("пока смену не открыли, уведомление остаётся");

            var next = Guid.NewGuid().ToString();
            PosApp.ActiveShiftId = next;
            Session.ActiveShiftId = next;
            await (Task)Call(main, "MidnightShiftTickAsync")!;
            UiShot.Settle(3, 20);
            ToastShown(expected).Should().BeFalse("открыта следующая смена — уведомление о прежней убрано");
        }
        finally
        {
            CloseMain(main);
        }
    }

    [AvaloniaFact]
    public async Task ServerCloseWarnings_30_15_5_AreNotModal()
    {
        var main = await OpenMainAsync(grocery: false);
        try
        {
            var clock = new DateTime(2026, 12, 4, 23, 30, 0);
            ShiftAgeWarning.NowProvider = () => clock;
            ShiftAgeWarning.Remember(_shiftId, new DateTime(2026, 12, 4, 9, 0, 0));
            using var guard = UiRobot.Guard(4000);
            foreach (var minute in new[] { 30, 45, 55 })
            {
                clock = new DateTime(2026, 12, 4, 23, minute, 0);
                Call(main, "ApplyShiftAgeUi");
                UiShot.Settle(3, 20);
                UiRobot.Problems.Should().BeEmpty($"предупреждение в 23:{minute} не должно быть окном, ждущим «ОК»");
                ToastShown(MidnightShiftTexts.CloseWarning(new DateTime(2026, 12, 4, 23, 59, 0))).Should().BeTrue($"в 23:{minute} кассир предупреждён");
                WorkTimeBusy(main).Should().BeFalse();
                SuccessToast.CloseAll();
                UiShot.Pump();
            }
        }
        finally
        {
            CloseMain(main);
        }
    }

    [AvaloniaFact]
    public async Task IdleLogoutWarning_IsNotModal()
    {
        var main = await OpenMainAsync(grocery: false);
        try
        {
            var now = new DateTime(2026, 12, 4, 12, 0, 0);
            var monitor = new WorkTimeMonitor(() => now, () => TimeSpan.FromMinutes(59.5),
                () => new WorkRule(TimeSpan.Zero, TimeSpan.FromHours(23), 127), () => 60);
            typeof(MainWindow).GetField("_workTime", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(main, monitor);
            using var guard = UiRobot.Guard(4000);
            await (Task)Call(main, "WorkTimeTickAsync")!;
            UiShot.Settle(3, 20);
            UiRobot.Problems.Should().BeEmpty("окно «ОК» останавливало такты — автовыход не наступал, если за кассой никого");
            ToastShown(WorkSchedule.IdleWarningText()).Should().BeTrue();
        }
        finally
        {
            typeof(MainWindow).GetField("_workTime", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(main, null);
            CloseMain(main);
        }
    }
}
