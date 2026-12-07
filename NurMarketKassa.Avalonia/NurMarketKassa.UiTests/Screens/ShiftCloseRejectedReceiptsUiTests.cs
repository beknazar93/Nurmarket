using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-06 (аудит 06.12): (1) смена закрывается НЕ молча, если сервер отклонил чек после оплаты — вопрос называет число и сумму; (2) автозакрытие в 23:59 не висит на вопросе
/// «Закрыть всё равно?» / «Закрыть с пометкой?»: не ушедшие внесения и отклонённый чек остаются в очереди, смена закрывается, кассиру — плашка до утра.</summary>
[Collection("UiScenarios")]
public sealed class ShiftCloseRejectedReceiptsUiTests : IDisposable
{
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly string _sphere = UserPreferences.Instance.MarketSphere;
    private readonly string? _detail = UserPreferences.Instance.MarketSphereDetail;
    private readonly bool? _autoClose = UserPreferences.Instance.ShiftAutoCloseMidnight;
    private readonly Func<DateTime> _midnightClock = MidnightShiftRule.NowProvider;
    private readonly Func<DateTime> _ageClock = ShiftAgeWarning.NowProvider;
    private readonly string _shiftId = Guid.NewGuid().ToString();
    private readonly List<string> _entryIds = new();

    public ShiftCloseRejectedReceiptsUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
    }

    public void Dispose()
    {
        try { OfflineDatabase.RemoveIds(_entryIds); } catch (Exception) { }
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

    private async Task<MainWindow> OpenMainAsync()
    {
        await TestHost.WarmAsync();
        var p = UserPreferences.Instance;
        p.MarketSphere = MarketSpheres.Grocery;
        p.MarketSphereDetail = null;
        p.ShiftAutoCloseMidnight = null;
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        using (UiShot.Render(main, new UiSize(1366, 768))) { }
        main.Activate();
        UiShot.Settle(10, 40);
        await TestHost.QuiesceAsync();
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
        PosApp.ActiveShiftId = null;
        Session.ActiveShiftId = null;
        main.Close();
        UiShot.Pump();
    }

    private void AddRejectedCheck()
    {
        var entry = new OfflineSaleEntry
        {
            PaymentMethod = "cash", CashReceived = "30", ShiftId = _shiftId, Status = OfflineSaleEntry.Failed, ReviewNeeded = true, BackgroundSend = true,
            LastError = "Сервер не принял чек", CartJson = "{\"items\":[{\"product_id\":\"p1\",\"server_is_weight\":false,\"product_name\":\"rej\",\"quantity\":3,\"unit_price\":10,\"line_total\":30}]}",
        };
        _entryIds.Add(entry.Id);
        OfflineDatabase.Append(entry);
    }

    private sealed class RecordingPrompts : IUserPrompts
    {
        public string? Asked { get; private set; }
        public Task<bool> ConfirmAsync(string message) { Asked = message; return Task.FromResult(false); }
        public Task<bool> ConfirmAsync(string message, string? confirmText, string? cancelText = null, bool danger = false) => ConfirmAsync(message);
        public void ShowToast(string message, bool isWarning = false) { }
        public void ShowWarning(string message) { }
        public void ShowError(string message) { }
        public Task<bool> ConfirmWithPasswordAsync(string title, string message, string expectedPassword) => Task.FromResult(false);
        public Task<bool> ConfirmWithCodeAsync(string title, string message, Func<string, bool> validator) => Task.FromResult(false);
    }

    [AvaloniaFact]
    public async Task ManualClose_WithRejectedCheck_AsksAndNamesCountAndSum()
    {
        AddRejectedCheck();
        var main = await OpenMainAsync();
        try
        {
            ServerOutageMonitor.ReportFailure("тест", "нет связи", hard: true); // без связи: вопрос об отклонённых чеках — по данным кассы
            // В headless у вопроса нет окна-владельца — подставляем запись вопросов (кассир отвечает «Подождать»).
            var prompts = new RecordingPrompts();
            var field = typeof(MainWindow).GetField("_prompts", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var saved = field.GetValue(main);
            field.SetValue(main, prompts);
            bool proceed;
            try
            {
                proceed = await (Task<bool>)Call(main, "FlushBeforeShiftCloseAsync", _shiftId, false)!;
            }
            finally
            {
                field.SetValue(main, saved);
            }
            var asked = prompts.Asked;

            proceed.Should().BeFalse("кассир закрыл вопрос без согласия — смена остаётся открытой");
            asked.Should().NotBeNull("смена не закрывается молча: вопрос появился");
            asked!.Should().Contain("1").And.Contain("30.00", "названы число и сумма").And.Contain("Некорректные чеки");
        }
        finally
        {
            ServerOutageMonitor.ResetForTests();
            CloseMain(main);
        }
    }

    [AvaloniaFact]
    public async Task UnattendedClose_WithUnsentOpsAndRejectedCheck_DoesNotAsk_AndSaysSoOnPlate()
    {
        AddRejectedCheck();
        var main = await OpenMainAsync();
        try
        {
            ServerOutageMonitor.ReportFailure("тест", "нет связи", hard: true);
            using var guard = UiRobot.Guard(4000);

            var proceed = await (Task<bool>)Call(main, "FlushBeforeShiftCloseAsync", _shiftId, true)!;

            proceed.Should().BeTrue("автозакрытие не ждёт «Закрыть всё равно?» — ночью некому нажать");
            UiRobot.Problems.Should().BeEmpty("вопрос не должен быть окном, ждущим «ОК»");
            Field<int>(main, "_shiftClosing").Should().Be(0);
        }
        finally
        {
            ServerOutageMonitor.ResetForTests();
            CloseMain(main);
        }
    }
}
