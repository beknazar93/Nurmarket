using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-11-28 (владелец по фото Z-отчёта клиента 23.11: «В чеке нет, сколько безналичной оплаты было!»): блок оплат X/Z-отчёта
/// (ShiftPaymentReportLines) и путь печати (ReceiptPrintPipeline). Причина на фото: строку «безналичные: 57205.73 сом» чистка текста чека
/// (ReceiptSanitizer) заменяла на «Способ оплаты: Наличными» — «БЕЗНАЛИЧНЫЕ» содержит «НАЛИЧ». Сценарии: данные с фото, только наличные,
/// только безнал по способам, смешанная, предоплата долга безналом, продажа в долг, старая смена без данных о безнале, пустая смена, закрытие без связи.</summary>
[Collection("UserPreferences")]
public sealed class ShiftNonCashReportTests : IDisposable
{
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;

    public ShiftNonCashReportTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose() => UserPreferences.Instance.Language = _oldLanguage;

    private static ServerShiftReport Report(string json) => ServerShiftReport.TryParse(JsonDocument.Parse(json).RootElement)!;

    /// <summary>Цифры с фото: чеков 303, выручка без долга 72 878,56, долг 1 720,25, наличные 15 672,83 (из них смешанная 2 280,60), безналичная часть смешанной 1 119,00.</summary>
    private static (ShiftModel Shift, ServerShiftReport Server) PhotoShift()
    {
        var server = Report("""
            {"shift":"s-photo","status":"closed","sales_count":303,"sales_total":"74598.81","opening_cash":"26280.00",
             "by_payment":{"cash":"13392.23","transfer":"56086.73","mixed_cash":"2280.60","mixed_card":"1119.00","debt":"1720.25"},
             "cash_sales":"15672.83","noncash_sales":"57205.73","expected_cash":"41952.83","counted_cash":"40600.00","difference":"-1352.83"}
            """);
        var shift = server.ApplyTo(new ShiftModel { Id = "s-photo", ShiftNumber = "s-photo", Cashier = "Тест", Status = "Закрыта",
            OpenedAt = new DateTime(2026, 11, 23, 8, 42, 0), ClosedAt = new DateTime(2026, 11, 23, 23, 6, 0) });
        return (shift, server);
    }

    [Fact]
    public void Photo_NonCashIsPrinted_WithMethods_AndMixedSplitIsUnambiguous()
    {
        var (shift, server) = PhotoShift();
        var lines = ShiftPaymentReportLines.Build(shift, server);

        lines.Should().Contain("Выручка (без долга): 72878.56 сом");
        lines.Should().Contain("  наличные: 15672.83 сом");
        lines.Should().Contain("    смешанная (нал.): 2280.60 сом");
        lines.Should().Contain("  безналичные: 57205.73 сом");
        lines.Should().Contain("    карта/QR/перевод: 56086.73 сом");
        lines.Should().Contain("    смешанная (безнал): 1119.00 сом");
        lines.Should().Contain("Продажи в долг: 1720.25 сом");
        lines.Should().Contain("  долг (остаток): 1720.25 сом");
        lines.Should().NotContain(l => l.Contains("в т.ч. смешанная"), "две одинаковые подписи с разными суммами путали владельца");
        // Выручка без долга = наличные + безнал; разбивка безнала сходится с безналом.
        (shift.CashSales!.Value + shift.NonCashSales!.Value).Should().Be(shift.RevenueNoDebt);
        (56086.73m + 1119.00m).Should().Be(shift.NonCashSales.Value);
    }

    [Fact]
    public void Photo_ThroughPrinterPipeline_58mm_NonCashSurvives_NoFakePaymentMethodLine_NothingCut()
    {
        var (shift, server) = PhotoShift();
        var text = "*** Z-ОТЧЁТ (смена закрыта) ***\nКассир: Тест\n------------------------------\nЧеков: 303\n"
                   + string.Join("\n", ShiftPaymentReportLines.Build(shift, server))
                   + "\nОплата долгов наличными: +300.00 сом\nОплата долгов безналом: +70.00 сом\n------------------------------\nNurCRM Kassa";

        var printed = ReceiptPrintPipeline.Prepare(text, 32);
        var lines = printed.Split('\n');

        printed.Should().NotContain("СПОСОБ ОПЛАТЫ", "в отчёте смены строки оплат не заменяются на «Способ оплаты: …»");
        printed.Should().Contain("БЕЗНАЛИЧНЫЕ: 57205.73 СОМ");
        printed.Should().Contain("КАРТА/QR/ПЕРЕВОД: 56086.73 СОМ");
        printed.Should().Contain("СМЕШАННАЯ (БЕЗНАЛ): 1119.00 СОМ");
        // длиннее ленты — подпись строкой, сумма под ней (раньше эти строки становились «Способ оплаты: Наличными/Безналичными» без суммы)
        lines.Should().Contain(l => l.Trim() == "ОПЛАТА ДОЛГОВ НАЛИЧНЫМИ:");
        lines.Should().Contain(l => l.Trim() == "+300.00 СОМ");
        lines.Should().Contain(l => l.Trim() == "ОПЛАТА ДОЛГОВ БЕЗНАЛОМ:");
        lines.Should().Contain(l => l.Trim() == "+70.00 СОМ");
        lines.Should().OnlyContain(l => l.Length <= 32, "на ленте 58 мм (32 знака) ничего не переносится принтером и не обрезается");
        // «Выручка (без долга): 72878.56 сом» длиннее ленты — подпись строкой выше, сумма целиком справа (раньше сумма обрезалась).
        lines.Should().Contain(l => l.Trim() == "72878.56 СОМ");
        lines.Should().Contain(l => l.Trim() == "ВЫРУЧКА (БЕЗ ДОЛГА):");
    }

    [Fact]
    public void SalesReceipt_NonCashLine_IsNoLongerTurnedIntoCash()
    {
        var printed = ReceiptPrintPipeline.Prepare("Чек №1\nХлеб 1 x 30\nИТОГО: 30.00\nБезналичными: 30.00 сом", 32);
        printed.Should().Contain("СПОСОБ ОПЛАТЫ: БЕЗНАЛИЧНЫМИ");
        printed.Should().NotContain("СПОСОБ ОПЛАТЫ: НАЛИЧНЫМИ");
    }

    [Fact]
    public void OnlyCash_NonCashZero_NoBreakdown()
    {
        var server = Report("""{"shift":"a","sales_count":2,"sales_total":"1000","by_payment":{"cash":"1000"},"cash_sales":"1000","noncash_sales":"0"}""");
        var lines = ShiftPaymentReportLines.Build(server.ApplyTo(new ShiftModel { Id = "a" }), server);
        lines.Should().Equal("Выручка (без долга): 1000.00 сом", "  наличные: 1000.00 сом", "  безналичные: 0.00 сом", "  долг (остаток): 0.00 сом");
    }

    [Fact]
    public void OnlyNonCash_TwoMethods_BothListed()
    {
        var server = Report("""{"shift":"b","sales_count":3,"sales_total":"800","by_payment":{"transfer":"500","mbank":"300"},"cash_sales":"0","noncash_sales":"800"}""");
        var lines = ShiftPaymentReportLines.Build(server.ApplyTo(new ShiftModel { Id = "b" }), server);
        lines.Should().ContainInOrder("  безналичные: 800.00 сом", "    карта/QR/перевод: 500.00 сом", "    MBank: 300.00 сом");
    }

    [Fact]
    public void Mixed_Only_CashAndNonCashParts_EachOnce()
    {
        var server = Report("""{"shift":"c","sales_count":1,"sales_total":"300","by_payment":{"mixed_cash":"100","mixed_card":"200"},"cash_sales":"100","noncash_sales":"200"}""");
        var lines = ShiftPaymentReportLines.Build(server.ApplyTo(new ShiftModel { Id = "c" }), server);
        lines.Should().Contain("    смешанная (нал.): 100.00 сом");
        lines.Should().Contain("  безналичные: 200.00 сом");
        lines.Should().NotContain(l => l.Contains("смешанная (безнал)"), "безнал целиком из смешанной — строка-разбивка повторила бы сумму");
    }

    [Fact]
    public void DebtSale_WithNonCashPrepayment_RevenueIsCashPlusNonCash_CreditSalesApart()
    {
        // Продажа 1000 в долг, внесено 300 безналом; плюс 200 переводом. sales_total = 1200, долг 700.
        var server = Report("""{"shift":"d","sales_count":2,"sales_total":"1200","by_payment":{"transfer":"200","debt":"700"},"debt_prepayments_noncash":"300","cash_sales":"0","noncash_sales":"500"}""");
        var shift = server.ApplyTo(new ShiftModel { Id = "d" });
        var lines = ShiftPaymentReportLines.Build(shift, server);
        lines.Should().Contain("Выручка (без долга): 500.00 сом");
        lines.Should().ContainInOrder("  безналичные: 500.00 сом", "    карта/QR/перевод: 200.00 сом", "    предоплата долга (безнал): 300.00 сом");
        lines.Should().Contain("Продажи в долг: 700.00 сом");
    }

    [Fact]
    public void OldShift_WithoutNonCashData_SaysNoData_NotZero()
    {
        var lines = ShiftPaymentReportLines.Build(new ShiftModel { Id = "old", Revenue = 500m, CashSales = 500m, NonCashSales = null }, null);
        lines.Should().Contain("  безналичные: нет данных");
        lines.Should().NotContain(l => l.Contains("безналичные: 0.00"));
    }

    [Fact]
    public void EmptyShift_ZeroLines()
    {
        var lines = ShiftPaymentReportLines.Build(new ShiftModel { Id = "e", Revenue = 0m, CashSales = 0m, NonCashSales = 0m }, null);
        lines.Should().Equal("Выручка (без долга): 0.00 сом", "  наличные: 0.00 сом", "  безналичные: 0.00 сом");
    }

    [Fact]
    public void OfflineClose_LocalTotals_CashNonCashAndDebt()
    {
        // Без связи: Z строится из журнала оплат кассы (LocalShiftTotals) — наличные 100, безнал 250 (смешанная 50 + карта 200), долг 400.
        var ledger = new[]
        {
            new SaleLedgerEntry { SaleId = "1", Method = "cash", Total = 100m, PaidCash = 100m, ShiftId = "off" },
            new SaleLedgerEntry { SaleId = "2", Method = "transfer", Total = 200m, PaidNonCash = 200m, ShiftId = "off" },
            new SaleLedgerEntry { SaleId = "3", Method = "debt", Total = 400m, ShiftId = "off" },
            new SaleLedgerEntry { SaleId = "4", Method = "mixed", Total = 50m, PaidCash = 0m, PaidNonCash = 50m, ShiftId = "off" },
        };
        var local = LocalShiftTotals.Aggregate("off", [], ledger)!;
        var shift = new ShiftModel { Id = "off", Revenue = local.TotalSales, CashSales = local.CashSales, NonCashSales = local.NonCashSales, DebtSales = local.DebtSales, SalesCount = local.SalesCount };
        var lines = ShiftPaymentReportLines.Build(shift, null);
        lines.Should().ContainInOrder("Выручка (без долга): 350.00 сом", "  наличные: 100.00 сом", "  безналичные: 250.00 сом", "Продажи в долг: 400.00 сом", "  долг (остаток): 400.00 сом");
    }

    [Fact]
    public void Labels_InAllFiveLanguages_AreTranslated()
    {
        var (shift, server) = PhotoShift();
        var russian = ShiftPaymentReportLines.Build(shift, server);
        foreach (var lang in new[] { AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UserPreferences.Instance.Language = lang;
            var other = ShiftPaymentReportLines.Build(shift, server);
            other.Should().HaveCount(russian.Count);
            other.Zip(russian).Should().OnlyContain(p => p.First != p.Second, $"все строки блока оплат переведены ({lang})");
        }
        UserPreferences.Instance.Language = AppLanguage.Russian;
    }
}
