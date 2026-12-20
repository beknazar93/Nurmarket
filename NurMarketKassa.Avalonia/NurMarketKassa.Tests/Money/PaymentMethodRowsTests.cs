using FluentAssertions;
using NurMarketKassa.Services;
using Xunit;

namespace NurMarketKassa.Tests.Money;

// 2026-11-27 (живой проход на NBS): «Сводка» владельца показывала «В долг 65 · В долг 65», итог способов 478 при выручке 413 —
// сервер отдаёт «debt» второй строкой «продано в долг целиком» (= cards.credit_sales_total).
public class PaymentMethodRowsTests
{
    [Fact]
    public void TwoDebtRows_CreditSalesRowDropped_SumEqualsRevenue()
    {
        var rows = new List<(string Method, decimal Count, decimal Total)>
        {
            ("cash", 3, 263), ("transfer", 1, 85), ("debt", 1, 65), ("debt", 1, 65),
        };

        var result = PaymentMethodRows.DropCreditSalesDuplicate(rows, 65);

        result.Count(r => r.Method == "debt").Should().Be(1);
        result.Sum(r => r.Total).Should().Be(413);
    }

    [Fact]
    public void DifferentDebtRows_DropsOnlyTheCreditSalesOne()
    {
        var rows = new List<(string Method, decimal Count, decimal Total)>
        {
            ("cash", 55, 206718.98m), ("debt", 8, 1095), ("offset", 2, 3), ("debt", 12, 7637),
        };

        var result = PaymentMethodRows.DropCreditSalesDuplicate(rows, 7637);

        result.Should().ContainSingle(r => r.Method == "debt").Which.Total.Should().Be(1095);
    }

    // «Продажи и финансы» → «Безнал»: 413 − 263 наличные − 65 погашенный наличными долг = 85 (было 150).
    [Fact]
    public void NonCash_ExcludesRepaidDebt()
    {
        PaymentMethodRows.NonCash(413m, 263m, 0m, debtRowsTotal: 130m, creditSalesTotal: 65m).Should().Be(85m);
        PaymentMethodRows.NonCash(213470.07m, 206718.98m, 0m, 8732m, 7637m).Should().Be(5656.09m);
        PaymentMethodRows.NonCash(413m, 263m, 0m, 65m, creditSalesTotal: null).Should().Be(150m, "старый сервер — как раньше");
    }

    // 2026-12-04 (живая проверка 1.18.3): чек 50 = 10 наличными + 40 в долг, долг погашен наличными — безналичных строк нет, «Безнал» 0 (было 40).
    [Fact]
    public void NonCash_RepaidDebtWithoutCashlessRows_IsZero_EvenWhenCreditSalesStillCountsIt()
    {
        PaymentMethodRows.NonCash(25546m, 25506m, 0m, debtRowsTotal: 40m, creditSalesTotal: 40m, cashlessRowsTotal: 0m).Should().Be(0m);
        PaymentMethodRows.NonCash(25546m, 25506m, 0m, debtRowsTotal: 40m, creditSalesTotal: null, cashlessRowsTotal: 0m).Should().Be(0m, "старый сервер без credit_sales_total");
    }

    [Fact]
    public void NonCash_WithCashlessRows_KeepsRealCashlessMoney()
    {
        // 27.11 (NBS): перевод 85, погашенный долг 65
        PaymentMethodRows.NonCash(413m, 263m, 0m, debtRowsTotal: 130m, creditSalesTotal: 65m, cashlessRowsTotal: 85m).Should().Be(85m);
        // долг в выручку не входит — безнал остаётся целиком
        PaymentMethodRows.NonCash(2000m, 433.40m, 0m, debtRowsTotal: 45m, creditSalesTotal: 45m, cashlessRowsTotal: 1566.60m).Should().Be(1566.60m);
        // выручка без строк способа (безнал, которого нет в charts): не вычитаем больше, чем всего долга
        PaymentMethodRows.NonCash(500m, 100m, 0m, debtRowsTotal: 40m, creditSalesTotal: 40m, cashlessRowsTotal: 0m).Should().Be(360m);
    }

    // 2026-12-05 (живая проверка: «Выручка (без долга)» в «Сводке» 228,20, в окне смены под той же подписью 198,20 — разница 30, долг, погашенный в тот же день):
    // выручку сервера не меняем, но говорим, что погашенный долг в ней есть.
    private static System.Text.Json.JsonElement Report(string revenue, string credit, params (string Method, string Total)[] rows) =>
        System.Text.Json.JsonDocument.Parse("{\"cards\":{\"revenue\":\"" + revenue + "\",\"credit_sales_total\":\"" + credit + "\"},\"charts\":{\"payment_methods\":["
            + string.Join(",", rows.Select(r => "{\"method\":\"" + r.Method + "\",\"total\":\"" + r.Total + "\"}")) + "]}}").RootElement.Clone();

    [Fact]
    public void RepaidDebtInsideRevenue_IsFoundAndNamed()
    {
        var repaid = PaymentMethodRows.RepaidDebtIncluded(Report("228.20", "30.00", ("cash", "113.20"), ("transfer", "85.00"), ("debt", "30.00")));

        repaid.Should().Be(30m);
        PaymentMethodRows.RevenueLabel(repaid, "Выручка (без долга)").Should().Be("Выручка (с погашенными долгами)");
        PaymentMethodRows.ReceiptsLabel(repaid, "Чеки (без долга)").Should().Be("Чеки (с погашенными долгами)");
        PaymentMethodRows.RepaidDebtNote(repaid).Should().Contain("погашенный долг").And.Contain(MoneyText.Som(30m)).And.Contain("Выручке (без долга)");
    }

    [Fact]
    public void UnpaidDebtOnly_RevenueKeepsOldCaption()
    {
        var repaid = PaymentMethodRows.RepaidDebtIncluded(Report("198.20", "30.00", ("cash", "113.20"), ("transfer", "85.00"), ("debt", "30.00")));

        repaid.Should().Be(0m);
        PaymentMethodRows.RevenueLabel(repaid, "Выручка (без долга)").Should().Be("Выручка (без долга)");
        PaymentMethodRows.RepaidDebtIncluded(System.Text.Json.JsonDocument.Parse("{}").RootElement).Should().Be(0m);
    }

    // 2026-12-05: без сводки сервера выручка складывается из чеков кассы вместе с непогашенным долгом — подпись не должна говорить «без долга».
    [Theory]
    [InlineData("", "debt", "a1b2", true)]       // автономный режим: чек «в долг» без статуса
    [InlineData("", "", "local-638000", true)]   // локальная история проданных строк: способ неизвестен
    [InlineData("", "cash", "a1b2", false)]      // автономный чек наличными
    [InlineData("paid", "debt", "s-1", false)]   // долг уже погашен — это не открытый долг
    [InlineData("paid", "", "s-2", false)]
    [InlineData("", "", "s-3", false)]
    public void MayBeOpenDebt_OnlyForTillsOwnReceipts(string status, string method, string id, bool expected) =>
        PaymentMethodRows.MayBeOpenDebt(status, method, id).Should().Be(expected);

    [Fact]
    public void OpenDebtInside_CaptionSaysWithDebt()
    {
        PaymentMethodRows.RevenueLabel(0m, "Выручка (без долга)", openDebtInside: true).Should().Be("Выручка (с долгом)");
        PaymentMethodRows.ReceiptsLabel(0m, "Чеки (без долга)", openDebtInside: true).Should().Be("Чеки (с долгом)");
        PaymentMethodRows.ReceiptsLabel(0m, "Чеки (без долга)").Should().Be("Чеки (без долга)");
    }

    [Fact]
    public void SingleDebtRow_IsKept()
    {
        var rows = new List<(string Method, decimal Count, decimal Total)> { ("cash", 1, 100), ("debt", 1, 65) };

        PaymentMethodRows.DropCreditSalesDuplicate(rows, 65).Should().HaveCount(2);
    }
}
