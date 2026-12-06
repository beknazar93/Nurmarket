using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-05 (ТЗ «старые ошибки», раздел 4): X-отчёт сходится с шапкой и без сервера. «Ещё не на сервере» учитывает возвраты и оплаты долгов без связи;
/// без отчёта сервера раскладка берёт оплаты долгов из журнала кассы; X без ответа сервера строится по данным кассы, а не с нулевой выручкой.</summary>
[Collection("UiScenarios")]
public sealed class ShiftXReportLocalUiTests : IDisposable
{
    private readonly string _opsWas = OfflineOperationsStore.FilePath;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-xlocal-" + Guid.NewGuid().ToString("N")[..8]);

    public ShiftXReportLocalUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        Directory.CreateDirectory(_dir);
        OfflineOperationsStore.FilePath = Path.Combine(_dir, "offline-operations.json");
    }

    public void Dispose()
    {
        OfflineOperationsStore.FilePath = _opsWas;
        try { Directory.Delete(_dir, true); } catch (IOException) { /* временная папка */ }
    }

    private static void PendingOperations(string shiftId)
    {
        OfflineOperationsStore.Add(new OfflineOperationEntry { Kind = OfflineOperationEntry.KindDebtPayment, ShiftId = shiftId, Method = "cash", Amount = 50m });
        OfflineOperationsStore.Add(new OfflineOperationEntry { Kind = OfflineOperationEntry.KindRefund, ShiftId = shiftId, Cash = 20m, Amount = 20m });
    }

    private static ShiftModel Open(string id, decimal? expected) => new()
    {
        Id = id, ShiftNumber = id, Cashier = "Тест", Status = "Активна", OpenedAt = DateTime.Now.AddHours(-3),
        Revenue = 200m, SalesCount = 1, OpeningCash = 100m, CashSales = 200m, NonCashSales = 0m, ExpectedCash = expected,
    };

    private static string Print(ShiftModel shift, bool localReport)
    {
        var build = typeof(ShiftDetailsDialog).GetMethod("BuildPrintableReport", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (string)build.Invoke(null, [shift, null, null, null, localReport])!;
    }

    private static (string NotOnServer, bool Visible, string All) Screen(ShiftDetailsDialog dialog)
    {
        try
        {
            UiShot.Render(dialog);
            UiShot.Settle(5, 40);
            var note = dialog.FindControl<TextBlock>("DrawerNotOnServerText")!;
            return (note.Text ?? "", note.IsVisible, UiDrive.AllText(dialog));
        }
        finally
        {
            dialog.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task NotOnServer_IncludesOfflineReturnsAndDebtPayments_OnScreenAndPaper()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var id = Guid.NewGuid().ToString();
        PendingOperations(id);
        OfflineOperationsStore.PendingCashDelta(id).Should().Be(30m);

        var screen = Screen(new ShiftDetailsDialog(Open(id, 300m)) { RefreshFromServer = false });
        screen.Visible.Should().BeTrue();
        screen.NotOnServer.Should().Contain("+30,00").And.Contain("330,00").And.Contain("возвраты и оплаты долгов без связи");
        Print(Open(id, 300m), localReport: false).Should().Contain("+30.00").And.Contain("330.00");

        // Ожидаемой суммы сервера нет — запасная формула уже считает эти операции по журналу, второй раз не прибавляем.
        Screen(new ShiftDetailsDialog(Open(id, null)) { RefreshFromServer = false }).Visible.Should().BeFalse();
        Print(Open(id, null), localReport: false).Should().NotContain("Ещё не на сервере");
    }

    [AvaloniaFact]
    public async Task WithoutServerReport_BreakdownTakesDebtPaymentsFromTillJournal()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var id = "offline-" + Guid.NewGuid().ToString("N")[..10];
        ShiftEventsStore.Record(ShiftEventsStore.KindDebtPayment, id, "pay-debt:" + Guid.NewGuid().ToString("N")[..6], 70, "Нан");

        var screen = Screen(new ShiftDetailsDialog(Open(id, null)) { RefreshFromServer = false });

        screen.All.Should().Contain("370,00").And.Contain("70,00").And.NotContain("Корректировка");
    }

    [AvaloniaFact]
    public async Task XWithoutServer_IsBuiltFromTillData_AndSaysNothingAboutNotOnServer()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var id = Guid.NewGuid().ToString();
        ShiftEventsStore.Record(ShiftEventsStore.KindDebtPayment, id, "pay-debt:" + Guid.NewGuid().ToString("N")[..6], 70, "Нан");
        ShiftEventsStore.Record(ShiftEventsStore.KindReturn, id, "ret:" + Guid.NewGuid().ToString("N")[..6], 20, "cash=20");
        PendingOperations(id);
        var local = new LocalShiftTotals.Result(TotalSales: 500m, CashSales: 300m, NonCashSales: 200m, DebtSales: 0m, SalesCount: 4);

        var shift = ShiftClosedReportBuilder.BuildOpen(id, before: null, local, DateTime.Now.AddHours(-3), "Тест", drawerCash: 450m);

        shift.IsActive.Should().BeTrue();
        shift.Revenue.Should().Be(500m);
        shift.CashSales.Should().Be(300m);
        shift.SalesCount.Should().Be(4);
        shift.OpeningCash.Should().Be(100m, "обратным счётом: 450 − (300 + 70 − 20)");
        shift.ExpectedCash.Should().Be(450m);
        var screen = Screen(new ShiftDetailsDialog(shift) { LocalReport = true });
        screen.Visible.Should().BeFalse("отчёт по данным кассы это уже включает");
        screen.All.Should().Contain("500,00").And.Contain("450,00").And.NotContain("Ещё не на сервере");
        Print(shift, localReport: true).Should().Contain("450.00").And.NotContain("Ещё не на сервере");

        // Итоги сервера из памяти берутся, только когда чеков в них больше, чем помнит касса.
        var before = new ShiftBalanceHelper.ShiftTotals { OpeningCash = 100m, TotalSales = 900m, CashSales = 700m, NonCashSales = 200m, SalesCount = 13 };
        ShiftClosedReportBuilder.BuildOpen(id, before, local, null, "Тест", 450m).Revenue.Should().Be(900m);
        ShiftClosedReportBuilder.BuildOpen("offline-empty-" + Guid.NewGuid().ToString("N")[..6], null, null, null, "Тест", null).Revenue.Should().Be(0m);
    }
}
