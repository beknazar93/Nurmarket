using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Money;

/// <summary>06.12.2026 (владелец: «в аналитике оплата долга показать наличными или без наличными оплатили»): разделение оплат долгов по способу.
/// Что проверяется: «безналичные» не считаются наличными; незнакомый и пустой способ — отдельно «не указан», а не наличные; разница между итогом сервера
/// и разложенным по способам не теряется; в список идут только погашения долга за период без отклонённых; журнал кассы делит по виду события, а ждущие
/// отправки второй раз не прибавляются; в выгрузке наличные и безнал отдельными строками.</summary>
[Collection("ServerFeatures")]
public sealed class DebtRepaymentsReportTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Theory]
    [InlineData("cash", DebtPayWay.Cash)]
    [InlineData("Наличные", DebtPayWay.Cash)]
    [InlineData("transfer", DebtPayWay.NonCash)]
    [InlineData("card", DebtPayWay.NonCash)]
    [InlineData("mbank", DebtPayWay.NonCash)]
    [InlineData("Безналичные", DebtPayWay.NonCash)]
    [InlineData("mixed", DebtPayWay.Unknown)]
    [InlineData("", DebtPayWay.Unknown)]
    [InlineData(null, DebtPayWay.Unknown)]
    [InlineData("что-то новое", DebtPayWay.Unknown)]
    public void WayOf_NeverTreatsUnknownAsCash(string? method, DebtPayWay expected) =>
        DebtRepaymentsReport.WayOf(method).Should().Be(expected);

    [Fact]
    public void ParseTotals_SplitsByMethod_RestIsUnknown()
    {
        var totals = DebtRepaymentsReport.ParseTotals(Json(
            """{"income_total":"9000","debt_repayments":{"total":"1000.00","by_method":{"cash":"300.00","transfer":500,"card":"50","unknown":"100"}}}"""));
        totals.Should().NotBeNull();
        totals!.Value.Cash.Should().Be(300m);
        totals.Value.NonCash.Should().Be(550m);
        totals.Value.Unknown.Should().Be(150m, "всё, что не разложилось на наличные и безнал, — «способ не указан»");
    }

    [Fact]
    public void ParseTotals_TotalWithoutMethods_IsAllUnknown_AndMissingBlockIsNull()
    {
        var totals = DebtRepaymentsReport.ParseTotals(Json("""{"debt_repayments":{"total":700}}"""));
        totals!.Value.Should().Be((0m, 0m, 700m));
        DebtRepaymentsReport.ParseTotals(Json("""{"income_total":"9000"}""")).Should().BeNull("нет блока — это не «ноль оплат»");
        DebtRepaymentsReport.ParseTotals(Json("""{"debt_repayments":{"by_method":{}}}""")).Should().BeNull();
    }

    [Fact]
    public void ParseFlows_TakesOnlyDebtRepaymentsOfPeriod()
    {
        var day = new DateTime(2026, 12, 3);
        string At(DateTime local) => new DateTimeOffset(local).ToString("O");
        var rows = Json($$"""
            [
              {"source_kind":"debt_repayment","type":"income","status":"approved","amount":"300.00","payment_method":"cash","name":"Долг: Айбек","created_at":"{{At(day.AddHours(10))}}"},
              {"source_kind":"debt_repayment","type":"income","status":"pending","amount":200,"payment_method":"transfer","name":"Долг: Нурлан","created_at":"{{At(day.AddHours(11))}}"},
              {"source_kind":"debt_repayment","type":"income","status":"rejected","amount":"999","payment_method":"cash","created_at":"{{At(day.AddHours(12))}}"},
              {"source_kind":"sale","type":"income","status":"approved","amount":"999","payment_method":"cash","created_at":"{{At(day.AddHours(12))}}"},
              {"source_kind":"debt_repayment","type":"expense","status":"approved","amount":"999","payment_method":"cash","created_at":"{{At(day.AddHours(12))}}"},
              {"source_kind":"debt_repayment","type":"income","status":"approved","amount":"999","payment_method":"cash","created_at":"{{At(day.AddDays(-1).AddHours(12))}}"},
              {"source_kind":"debt_repayment","type":"income","status":"approved","amount":"40","payment_method":"","created_at":"{{At(day.AddHours(13))}}"}
            ]
            """).EnumerateArray().ToList();

        var list = DebtRepaymentsReport.ParseFlows(rows, day, day);

        list.Select(r => (r.Amount, r.Way)).Should().Equal((300m, DebtPayWay.Cash), (200m, DebtPayWay.NonCash), (40m, DebtPayWay.Unknown));
        list[0].Client.Should().Be("Долг: Айбек");
    }

    [Fact]
    public void Journal_SplitsByEventKind()
    {
        var shift = "debt-rep-" + Guid.NewGuid().ToString("N");
        var client = "Клиент " + shift;
        ShiftEventsStore.Record(ShiftEventsStore.KindDebtPayment, shift, shift + "-1", 300, client);
        ShiftEventsStore.Record(ShiftEventsStore.KindDebtPaymentNonCash, shift, shift + "-2", 70.5, client);
        ShiftEventsStore.Record(ShiftEventsStore.KindExpense, shift, shift + "-3", 15, client);

        var report = DebtRepaymentsReport.FromJournal(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1));

        report.Source.Should().Be(DebtRepaySource.TillJournal);
        var mine = report.Rows!.Where(r => r.Client == client).ToList();
        mine.Where(r => r.Way == DebtPayWay.Cash).Sum(r => r.Amount).Should().Be(300m);
        mine.Where(r => r.Way == DebtPayWay.NonCash).Sum(r => r.Amount).Should().Be(70.5m);
        mine.Should().HaveCount(2, "расход смены — не оплата долга");
        report.Total.Should().Be(report.Rows!.Sum(r => r.Amount), "ждущие отправки уже есть в журнале и второй раз не прибавляются");
        report.SourceText.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Journal_PendingQueueIsShownApart_NotAddedToTotals()
    {
        var day = new DateTime(2001, 3, 5); // давняя дата — чужие записи очереди сюда не попадают
        var op = new OfflineOperationEntry
        {
            Id = Guid.NewGuid().ToString(), Kind = OfflineOperationEntry.KindDebtPayment, Method = "transfer", Amount = 125m,
            CreatedAt = new DateTimeOffset(day.AddHours(12)),
        };
        OfflineOperationsStore.Add(op);
        try
        {
            var report = DebtRepaymentsReport.FromJournal(day, day);
            report.PendingNonCash.Should().Be(125m);
            report.PendingCash.Should().Be(0m);
            report.Total.Should().Be(0m);
            report.PendingText.Should().NotBeEmpty();
        }
        finally
        {
            OfflineOperationsStore.Update(op.Id, o => o.Status = OfflineOperationEntry.Synced);
        }
    }

    [Fact]
    public void ExportLines_CashAndNonCashAreSeparate_NoDataIsNotZero()
    {
        var server = new DebtRepaymentsReport { Source = DebtRepaySource.Server, Cash = 300m, NonCash = 500m };
        server.ExportLines().Select(l => l.Value).Should().Equal(300m, 500m, 800m);

        var withUnknown = new DebtRepaymentsReport { Source = DebtRepaySource.Server, Cash = 1m, Unknown = 4m, PendingCash = 9m };
        withUnknown.ExportLines().Select(l => l.Value).Should().Equal(1m, 0m, 4m, 5m, 9m, 0m);

        var none = new DebtRepaymentsReport().ExportLines();
        none.Should().ContainSingle().Which.Value.Should().BeNull();
    }

    [Fact]
    public void ListMismatch_IsReported()
    {
        var report = new DebtRepaymentsReport
        {
            Source = DebtRepaySource.Server, Cash = 300m,
            Rows = [new DebtRepayRow(DateTime.Now, "x", 100m, DebtPayWay.Cash, "cash")],
        };
        report.ListMismatch.Should().BeTrue();
        report.ListWarning.Should().NotBeEmpty();
        new DebtRepaymentsReport { Source = DebtRepaySource.Server, Cash = 300m }.ListWarning.Should().NotBeEmpty("список не получен — об этом сказано");
    }
}
