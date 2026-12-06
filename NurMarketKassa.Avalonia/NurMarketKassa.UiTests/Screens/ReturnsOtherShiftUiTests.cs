using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-28 (ответ Умара 28.11, п. Б, В): отчёт смены сервера отдаёт возвраты по чекам ДРУГИХ смен (returns_other_shift_cash_out / _back, строка returns_other_shift_cash раскладки) и debt_payments_noncash.
/// Раскладка «В ящике должно быть» показывает «Возвраты по чекам других смен» своими строками и сходится в сумму сервера без «Корректировки»; печатный Z/X-отчёт — те же строки и безнал по долгам из отчёта сервера;
/// без ключей (старый сервер) — ничего не появляется.</summary>
[Collection("UiScenarios")]
public sealed class ReturnsOtherShiftUiTests
{
    private static List<string> Texts(Panel panel) => panel.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();

    [AvaloniaFact]
    public void Breakdown_PaidOutAndCameBack_AreNamedRows_ColumnSumsToServerExpected_NoAdjustment()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var panel = new StackPanel();
        // 1000 + 400 (продажи) + 65 (оплата долгов) − 150 (выдано по чекам других смен) + 20 (вернулось в эту смену) = 1335; наличный возврат 150 касса уже знает по своему журналу.
        DrawerBreakdownBuilder.Fill(new Window(), panel, opening: 1000m, cashSales: 400m, debtPaidCash: 65m, deposits: 0m, withdrawals: 0m, returns: 150m, expected: 1335m,
            previousShiftReturns: 0m, otherShiftOut: 150m, otherShiftBack: 20m);

        var texts = Texts(panel);
        texts.Should().Contain("Возвраты по чекам других смен (выдано из ящика)");
        texts.Should().Contain("Возвраты по чекам других смен (вернулось в эту смену)");
        texts.Should().Contain(t => t.StartsWith("−150"), "выдано из ящика");
        texts.Should().Contain(t => t.StartsWith("+20"), "вернулось в смену");
        texts.Should().NotContain(t => t.Contains("Корректировка"), "сумма строк = expected_cash сервера");
        texts.Should().NotContain("Возвраты наличными", "наличный возврат перенесён в строку «по чекам других смен», а не посчитан дважды");
        texts.Should().Contain(t => t.StartsWith("1") && t.Contains("335"), "итог «В ящике должно быть» — сумма сервера");
    }

    [AvaloniaFact]
    public void Breakdown_OnlyCameBack_IsNamed_InsteadOfAdjustment()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var panel = new StackPanel();
        DrawerBreakdownBuilder.Fill(new Window(), panel, opening: 1000m, cashSales: 400m, debtPaidCash: 0m, deposits: 0m, withdrawals: 0m, returns: 0m, expected: 1420m,
            otherShiftBack: 20m);

        var texts = Texts(panel);
        texts.Should().Contain("Возвраты по чекам других смен (вернулось в эту смену)");
        texts.Should().NotContain(t => t.Contains("Корректировка"), "раньше эти 20 висели «Корректировкой по данным сервера»");
        texts.Should().NotContain("Возвраты по чекам других смен (выдано из ящика)");
    }

    [AvaloniaFact]
    public void Breakdown_PaidOutWithoutLocalJournal_StillSumsToExpected()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var panel = new StackPanel();
        // возврат оформлен на другой кассе: журнала этой кассы нет (returns = 0), а сервер уже вычел выданное из ожидаемой суммы
        DrawerBreakdownBuilder.Fill(new Window(), panel, opening: 1000m, cashSales: 0m, debtPaidCash: 0m, deposits: 0m, withdrawals: 0m, returns: 0m, expected: 850m,
            otherShiftOut: 150m);

        var texts = Texts(panel);
        texts.Should().Contain("Возвраты по чекам других смен (выдано из ящика)");
        texts.Should().NotContain(t => t.Contains("Корректировка"));
    }

    [AvaloniaFact]
    public void Breakdown_WithoutOtherShiftKeys_IsExactlyAsBefore()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var panel = new StackPanel();
        DrawerBreakdownBuilder.Fill(new Window(), panel, opening: 45m, cashSales: 50m, debtPaidCash: 0m, deposits: 0m, withdrawals: 0m, returns: 0m, expected: 95m);

        Texts(panel).Should().NotContain(t => t.Contains("других смен"));
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Kyrgyz, "Башка смендердин чектери боюнча кайтаруулар")]
    [InlineData(AppLanguage.English, "Returns on other shifts' receipts")]
    [InlineData(AppLanguage.Turkish, "Diğer vardiyaların fişlerine iadeler")]
    [InlineData(AppLanguage.Uzbek, "Boshqa smenalar cheklari bo'yicha qaytarishlar")]
    public void Breakdown_RowsAreTranslated(AppLanguage lang, string label)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var panel = new StackPanel();
        DrawerBreakdownBuilder.Fill(new Window(), panel, opening: 1000m, cashSales: 0m, debtPaidCash: 0m, deposits: 0m, withdrawals: 0m, returns: 0m, expected: 850m,
            otherShiftOut: 150m);

        Texts(panel).Should().Contain(t => t.StartsWith(label));
    }

    private static ServerShiftReport Report(string json) => ServerShiftReport.TryParse(JsonDocument.Parse(json).RootElement)!;

    private static string ReportJson(bool withNewKeys) => $$"""
        {"shift":"s-other","status":"closed","sales_count":5,"sales_total":"500.00","opening_cash":"1000.00",
         "by_payment":{"cash":"400.00","transfer":"100.00"},"cash_sales":"400.00","noncash_sales":"100.00","deposits":"0","withdrawals":"0",
         "debt_payments_cash":"65.00","expected_cash":"1335.00","counted_cash":"1335.00","difference":"0.00"{{(withNewKeys
            ? ",\"debt_payments_noncash\":\"70.00\",\"returns_other_shift_cash_out\":\"150.00\",\"returns_other_shift_cash_back\":\"20.00\","
              + "\"cash_in_drawer_breakdown\":[{\"code\":\"opening\",\"amount\":\"1000.00\"},{\"code\":\"returns_other_shift_cash\",\"amount\":\"-130.00\"},{\"code\":\"future_row\",\"amount\":\"1.00\"}]"
            : "")}}}
        """;

    private static string Printed(ServerShiftReport server)
    {
        var shift = server.ApplyTo(new ShiftModel
        {
            Id = "s-other", ShiftNumber = "s-other", Status = "Закрыта", Cashier = "Тест", OpenedAt = new DateTime(2026, 11, 28, 8, 0, 0), ClosedAt = new DateTime(2026, 11, 28, 20, 0, 0),
            OpeningCash = 1000m, ClosingCash = 1335m,
        });
        var build = typeof(ShiftDetailsDialog).GetMethod("BuildPrintableReport", BindingFlags.NonPublic | BindingFlags.Static)!;
        var text = (string)build.Invoke(null, [shift, server, ((int Count, decimal Sum)?)null, null, false])!;
        return ReceiptPrintPipeline.Prepare(text, 32);
    }

    [AvaloniaFact]
    public async Task PrintedZ_HasOtherShiftReturns_AndServerNonCashDebtPayments()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);

        var printed = Printed(Report(ReportJson(withNewKeys: true)));

        printed.Should().Contain("ВОЗВРАТЫ ПО ЧЕКАМ ДРУГИХ СМЕН:");
        printed.Should().Contain("ВЫДАНО ИЗ ЯЩИКА: -150.00 СОМ");
        printed.Should().Contain("+20.00 СОМ", "вернулось в эту смену — строка переносится на ленте, сумма целиком");
        printed.Should().Contain("ОПЛАТА ДОЛГОВ БЕЗНАЛОМ", "безнал по долгам — из debt_payments_noncash сервера (в журнале этой кассы его нет)");
        printed.Should().Contain("+70.00 СОМ");
        printed.Should().Contain("1335.00", "«В ящике должно быть» — expected_cash сервера, а не сумма строк");
        printed.Split('\n').Should().OnlyContain(l => l.Length <= 32, "лента 58 мм");
    }

    [AvaloniaFact]
    public async Task PrintedZ_OldServerWithoutKeys_HasNoOtherShiftBlock_AndNoServerNonCashDebt()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);

        var printed = Printed(Report(ReportJson(withNewKeys: false)));

        printed.Should().NotContain("ДРУГИХ СМЕН");
        printed.Should().NotContain("ОПЛАТА ДОЛГОВ БЕЗНАЛОМ", "ключа нет, журнал кассы пуст — как раньше");
        printed.Should().Contain("1335.00");
    }
}
