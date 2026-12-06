using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-28 (владелец по фото Z-отчёта клиента 23.11: «В чеке нет, сколько безналичной оплаты было! В отчётах смены и вообще в отчётах»):
/// окно «Просмотр смены» (оно же Z после закрытия) показывает безнал с разбивкой по способам и смешанной, печатный X/Z-отчёт после конвейера принтера
/// (58 мм, 32 знака) содержит «Безналичные», способы, смешанную «(нал.)/(безнал)», возвраты наличными и не из ящика; «Способ оплаты: …» в отчёт не попадает.</summary>
[Collection("UiScenarios")]
public sealed class ShiftNonCashReportUiTests
{
    private static string N(string? s) => (s ?? "").Replace(' ', ' ').Replace(' ', ' ');

    private static string ReportJson(string shiftId, string status) => $$"""
        {"shift":"{{shiftId}}","status":"{{status}}","sales_count":303,"sales_total":"74598.81","opening_cash":"26280.00",
         "by_payment":{"cash":"13392.23","transfer":"56086.73","mixed_cash":"2280.60","mixed_card":"1119.00","debt":"1720.25"},
         "cash_sales":"15672.83","noncash_sales":"57205.73","deposits":"0","withdrawals":"0","expected_cash":"41952.83"{{(status == "closed" ? ",\"counted_cash\":\"40600.00\",\"difference\":\"-1352.83\"" : "")}}}
        """;

    private static ServerShiftReport Report(string shiftId, string status) => ServerShiftReport.TryParse(JsonDocument.Parse(ReportJson(shiftId, status)).RootElement)!;

    private static ShiftModel Shift(string id) => new()
    {
        Id = id, ShiftNumber = id, Status = "Закрыта", Cashier = "Тест", OpenedAt = new DateTime(2026, 11, 23, 8, 42, 0), ClosedAt = new DateTime(2026, 11, 23, 23, 6, 0),
        Revenue = 74598.81m, CashSales = 15672.83m, NonCashSales = 57205.73m, DebtSales = 1720.25m, SalesCount = 303, OpeningCash = 26280m, ClosingCash = 40600m,
        ExpectedCash = 41952.83m,
    };

    [AvaloniaFact]
    public async Task ShiftDetails_ShowsNonCash_WithMethodsAndMixed()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UiFake.Reset();
        var shiftId = Guid.NewGuid().ToString();
        UiFake.Server.Json("GET", $"/api/construction/shifts/{shiftId}/report/", 200, ReportJson(shiftId, "closed"));
        var savedDelay = ShiftDetailsDialog.ProvisionalRetryDelay;
        ShiftDetailsDialog.ProvisionalRetryDelay = TimeSpan.FromMilliseconds(100);
        var dialog = new ShiftDetailsDialog(Shift(shiftId)) { RefreshFromServer = false, Provisional = true, PreCloseReport = Report(shiftId, "open") };
        try
        {
            using var _ = UiShot.Render(dialog, new UiSize(1366, 768));
            UiShot.Settle(4);
            var until = DateTime.UtcNow.AddSeconds(15);
            while (dialog.IsProvisional && DateTime.UtcNow < until)
            {
                await Task.Delay(100);
                UiShot.Pump();
            }
            N(UiDrive.Find<TextBlock>(dialog, "CardText").Text).Should().Contain("57 205,73");
            N(UiDrive.Find<TextBlock>(dialog, "CashText").Text).Should().Contain("15 672,83");
            N(UiDrive.Find<TextBlock>(dialog, "RevenueText").Text).Should().Contain("72 878,56", "выручка без долга = наличные + безнал");
            var cardSub = UiDrive.Find<TextBlock>(dialog, "CardMixedText");
            cardSub.IsVisible.Should().BeTrue();
            N(cardSub.Text).Should().Contain("карта/QR/перевод: 56 086,73").And.Contain("смешанная: 1 119,00");
        }
        finally
        {
            ShiftDetailsDialog.ProvisionalRetryDelay = savedDelay;
            dialog.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task PrintedZ_ThroughPrinter58mm_HasNonCash_Methods_ReturnsSplit_NoPaymentMethodLine(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var id = "ncash-ui-" + Guid.NewGuid().ToString("N")[..10];
        // Возвраты смены: 300 наличными из ящика и 200 на карту (журнал кассы помечает наличную часть cash=…).
        ShiftEventsStore.Record(ShiftEventsStore.KindReturn, id, "ret:" + Guid.NewGuid().ToString("N")[..6], 300, "cash=300");
        ShiftEventsStore.Record(ShiftEventsStore.KindReturn, id, "ret:" + Guid.NewGuid().ToString("N")[..6], 200, "cash=0");
        var server = Report(id, "closed");
        var shift = server.ApplyTo(Shift(id));
        var type = typeof(ShiftDetailsDialog);
        var build = type.GetMethod("BuildPrintableReport", BindingFlags.NonPublic | BindingFlags.Static)!;
        var text = (string)build.Invoke(null, [shift, server, ((int Count, decimal Sum)?)(2, 500m), null, false])!;

        var printed = ReceiptPrintPipeline.Prepare(text, 32);
        var lines = printed.Split('\n');
        lines.Should().OnlyContain(l => l.Length <= 32, "лента 58 мм: строки не длиннее 32 знаков");
        printed.Should().NotContain("СПОСОБ ОПЛАТЫ");
        var nonCash = lang switch { AppLanguage.Kyrgyz => "НАКТАЛАЙ ЭМЕС: 57205.73", AppLanguage.Uzbek => "NAQD EMAS: 57205.73", _ => "БЕЗНАЛИЧНЫЕ: 57205.73" };
        printed.Should().Contain(nonCash);
        printed.Should().Contain("56086.73").And.Contain("1119.00").And.Contain("2280.60");
        if (lang == AppLanguage.Russian)
        {
            printed.Should().Contain("КАРТА/QR/ПЕРЕВОД: 56086.73 СОМ");
            printed.Should().Contain("СМЕШАННАЯ (НАЛ.): 2280.60 СОМ");
            printed.Should().Contain("СМЕШАННАЯ (БЕЗНАЛ): 1119.00 СОМ");
            printed.Should().Contain("ВОЗВРАТЫ НАЛИЧНЫМИ: 300.00 СОМ");
            lines.Should().Contain(l => l.Trim() == "ВОЗВРАТЫ НЕ ИЗ ЯЩИКА:");
            lines.Should().Contain(l => l.Trim() == "200.00 СОМ");
            printed.Should().Contain("ПРОДАЖИ В ДОЛГ: 1720.25 СОМ");
        }
        // «В ящике должно быть» — сумма сервера (начало + наличные), безнал в ящик не входит.
        printed.Should().Contain("41952.83");
    }
}
