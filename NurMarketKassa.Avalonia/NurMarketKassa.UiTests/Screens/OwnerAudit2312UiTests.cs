using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Analytics;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-23 (аудит программы владельца №3): право «Выгрузка отчётов» в выгрузках владельца; «Прибыль и деньги» на 1024×600 — 1–2 колонки;
/// F5 перечитывает раздел с IOwnerSectionReload; «Разбор товара» говорит о неполном периоде; «По дням» туш — пометка «по последним N чекам»;
/// ABC без сервера — предупреждение «по истории этой кассы, неполно».</summary>
[Collection("UiScenarios")]
public sealed class OwnerAudit2312UiTests : IDisposable
{
    private readonly Func<JsonElement>? _user = EmployeeAccessGate.CurrentUserProvider;
    private readonly Action<Window?, string, string> _rightAlert = FuncRightGate.Alert;

    public OwnerAudit2312UiTests()
    {
        TestHost.Ensure();
        FuncRights.Reset();
    }

    public void Dispose()
    {
        FuncRightGate.Alert = _rightAlert;
        FuncRights.Reset();
        EmployeeAccessGate.CurrentUserProvider = _user;
    }

    private static JsonElement Json(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static object? Call(Type type, string name, params object?[] args) =>
        type.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(null, args);

    [AvaloniaFact]
    public async Task SalesExport_IsBlocked_WhenExportReportsDenied()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var user = Json("""{"id":"u2","role":"cashier"}""");
        EmployeeAccessGate.CurrentUserProvider = () => user;
        var shown = new List<string>();
        FuncRightGate.Alert = (_, _, text) => shown.Add(text);
        FuncRights.SetForTests(Json("""{"privileged":false,"permissions":{"can_export_reports":{"granted":false,"explicit":true}}}"""));

        var type = typeof(OwnerShellWindow).Assembly.GetType("NurMarketKassa.AvaloniaHost.Services.SalesExcelExport")!;
        var window = new Window();
        string? message = "нет";
        var success = false;
        var task = (Task)Call(type, "RunAsync", window, DateTime.Today, DateTime.Today, (Action<string?>)(m => message = m), (Action)(() => success = true))!;
        await task;

        shown.Should().ContainSingle("отказ по праву «Выгрузка отчётов» — понятное окно, файл не пишется");
        success.Should().BeFalse();
        message.Should().Be("нет", "до выбора файла дело не дошло");
    }

    [AvaloniaFact]
    public void ProfitCash_Columns_At1024_AreTwo()
    {
        var f = (Func<double, int>)(w => (int)Call(typeof(ProfitCashReconcileWindow), "ColumnsFor", w)!);
        f(1024).Should().Be(2);
        f(600).Should().Be(1);
        f(1280).Should().Be(3);
    }

    private sealed class ReloadWindow : Window, IOwnerSectionReload
    {
        public int Reloads;
        public void ReloadNow() => Reloads++;
    }

    [AvaloniaFact]
    public void F5_ReloadsSectionWithReloadInterface()
    {
        var w = new ReloadWindow();
        ((bool)Call(typeof(OwnerShellWindow), "ClickRefreshIn", w)!).Should().BeTrue();
        w.Reloads.Should().Be(1);
    }

    [AvaloniaFact]
    public void ProductAnalysis_SaysPeriodIncomplete_WhenHistoryStartsLater()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var lines = new List<(string, string, double, double, DateTime)> { ("p1", "Сахар", 1, 100, new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc)) };
        var partial = (string)Call(typeof(ProductAnalyticsWindow), "SourceNote", lines, new DateTime(2026, 12, 1), new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc))!;
        partial.Should().Contain("НЕПОЛНЫЕ");
        var full = (string)Call(typeof(ProductAnalyticsWindow), "SourceNote", lines, new DateTime(2026, 12, 20), new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc))!;
        full.Should().NotContain("НЕПОЛНЫЕ");
    }

    [AvaloniaFact]
    public void MeatDays_TruncatedNote_SaysLastNReceipts()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var text = (string)Call(typeof(MeatCounterWindow), "DaysTruncatedText", (DateTime?)new DateTime(2026, 12, 10))!;
        text.Should().Contain(MeatCarcassDaysLoader.MaxReceipts.ToString()).And.Contain("10.12.2026");
    }

    [AvaloniaFact]
    public void Abc_WithoutServer_ShowsLocalOnlyWarning()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var view = new AbcSectionView();
        var window = new Window { Content = view };
        try
        {
            using (UiShot.Render(window, new UiSize(1024, 600))) { }
            var rows = new List<AnalyticsReportData.AbcRow> { new("Сахар", 1, 100, 100, 100, "A", "p1") };
            var slice = new AnalyticsReportData.AbcSlice(AnalyticsReportData.KeyRevenue, "Товары по выручке", "сом", true, "", rows, [("A", 1, 100, 100)]);
            view.Update(new AnalyticsReportData { ServerFailed = true, AbcSlices = [slice] });
            UiShot.Settle(4);
            view.LocalOnlyNoteShown.Should().BeTrue();
            view.Update(new AnalyticsReportData { ServerFailed = false, AbcSlices = [slice] });
            view.LocalOnlyNoteShown.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }
}
