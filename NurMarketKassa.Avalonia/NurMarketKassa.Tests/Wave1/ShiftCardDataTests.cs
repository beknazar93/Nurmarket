using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Wave1;

/// <summary>2026-12-05 (карточка смены вкладками): отбор данных вкладок — продажи по часам, прошлая смена, долговые чеки, приходы, возвраты,
/// движения ящика, раскладка сервера и журналы удалений. Общая статика поправок ящика — тесты в одной коллекции с ShiftExpectedCash.</summary>
[Collection("ServerFeatures")]
public sealed class ShiftCardDataTests : IDisposable
{
    private readonly Func<string?, decimal> _saved = ShiftExpectedCash.CorrectionProvider;

    public ShiftCardDataTests() => ShiftExpectedCash.CorrectionProvider = _ => 0m;

    public void Dispose() => ShiftExpectedCash.CorrectionProvider = _saved;

    private static DateTime At(int hour, int minute = 0, int day = 4) => new(2026, 12, day, hour, minute, 0, DateTimeKind.Local);

    private static IReadOnlyList<JsonElement> Rows(string json) => JsonDocument.Parse(json).RootElement.EnumerateArray().Select(e => e.Clone()).ToList();

    [Fact]
    public void SalesByHour_CountsOnlyRevenueReceipts_AndKeepsEmptyHours()
    {
        var hours = ShiftCardData.SalesByHour(
        [
            new(At(9, 5), "paid", 100),
            new(At(9, 59), "partially_returned", 50.5),
            new(At(10, 1), "debt", 999),
            new(At(10, 2), "canceled", 999),
            new(At(12, 0), "paid", 20),
        ], openedLocal: At(8, 30), closedLocal: At(13, 15));

        hours.Select(h => h.Start.Hour).Should().Equal(8, 9, 10, 11, 12, 13);
        hours.Select(h => h.Count).Should().Equal(0, 2, 0, 0, 1, 0);
        hours[1].Total.Should().Be(150.5);
        hours.Sum(h => h.Total).Should().Be(170.5, "долг и отмена в график не входят");
    }

    /// <summary>2026-12-05 (живая проверка): погашенный чек «в долг» получает статус paid — график всё равно берёт из него только внесённое при продаже, как выручка.</summary>
    [Fact]
    public void SalesByHour_CreditReceipt_EvenRepaid_CountsOnlyPaidAtSale()
    {
        var hours = ShiftCardData.SalesByHour(
        [
            new(At(9), "paid", 600),
            new(At(9, 10), "paid", 50, OnCredit: true, PaidAtSale: 10),   // «в долг» 50, долг 40, погашен
            new(At(10), "paid", 388, OnCredit: true, PaidAtSale: 0),      // долг целиком, погашен
            new(At(10, 5), "debt", 100, OnCredit: true, PaidAtSale: 30),  // ещё не погашен, предоплата входит в выручку
            new(At(11), "debt", 70, OnCredit: true),                      // внесённое неизвестно — не выдумываем
            new(At(11, 5), "canceled", 80, OnCredit: true, PaidAtSale: 80),
            new(At(11, 6), "paid", 20, OnCredit: true, PaidAtSale: 900),  // больше суммы чека не берём
        ], openedLocal: At(9), closedLocal: At(11, 30));

        hours.Select(h => h.Total).Should().Equal(610, 30, 20);
        hours.Select(h => h.Count).Should().Equal(2, 1, 1);
        ShiftCardData.IsCreditReceipt("paid", "debt").Should().BeTrue();
        ShiftCardData.IsCreditReceipt("debt", "cash").Should().BeTrue();
        ShiftCardData.IsCreditReceipt("paid", "cash").Should().BeFalse();
    }

    [Fact]
    public void ExplainHourly_SaysOnlyWhatTheChartDoesNotHold()
    {
        ShiftCardData.ExplainHourly(610m, 610m, 10m, 10m).Should().BeNull("предоплата уже в графике — разницы нет");
        ShiftCardData.ExplainHourly(610m, 600m, 10m, 0m).Should().Be(new ShiftCardData.HourlyGap(10m, 10m, 0m), "чек с предоплатой не прочитан");
        ShiftCardData.ExplainHourly(560m, 600m, 10m, 10m).Should().Be(new ShiftCardData.HourlyGap(-40m, 0m, -40m));
    }

    [Fact]
    public void SalesByHour_NoRevenueReceipts_IsEmpty()
    {
        ShiftCardData.SalesByHour([new(At(9), "canceled", 10), new(default, "paid", 10)], At(8), At(20)).Should().BeEmpty();
    }

    [Fact]
    public void SalesByHour_VeryLongShift_SkipsEmptyHours()
    {
        var hours = ShiftCardData.SalesByHour([new(At(9, day: 1), "paid", 1), new(At(15, day: 4), "paid", 2)], At(8, day: 1), null);
        hours.Should().HaveCount(2);
    }

    private static ShiftHistoryEntry Entry(string id, int day, string cashbox, string cashier, bool closed = true) => new()
    {
        ShiftNumber = id, OpenedAt = At(9, day: day), ClosedAt = closed ? At(18, day: day) : null, CashboxId = cashbox, CashierId = cashier,
    };

    [Fact]
    public void FindPrevious_SameCashbox_NearestClosedEarlier()
    {
        var list = new[] { Entry("now", 10, "box1", "a"), Entry("open", 9, "box1", "a", closed: false), Entry("other", 8, "box2", "a"), Entry("prev", 7, "box1", "b"), Entry("old", 5, "box1", "a") };

        var (shift, basis) = ShiftCardData.FindPrevious(list, "now", At(9, day: 10), "box1", "a");

        shift!.ShiftNumber.Should().Be("prev");
        basis.Should().Be(ShiftCardData.PreviousBasis.Cashbox);
    }

    [Fact]
    public void FindPrevious_UnknownCashbox_FallsBackToCashier()
    {
        var list = new[] { Entry("p1", 7, "box1", "b"), Entry("p2", 6, "box2", "a"), Entry("later", 12, "box2", "a") };

        var (shift, basis) = ShiftCardData.FindPrevious(list, "now", At(9, day: 10), null, "a");

        shift!.ShiftNumber.Should().Be("p2");
        basis.Should().Be(ShiftCardData.PreviousBasis.Cashier);
    }

    [Fact]
    public void FindPrevious_KnownCashboxWithoutMatch_DoesNotSilentlyTakeAnotherTill()
    {
        ShiftCardData.FindPrevious([Entry("p", 7, "box2", "a")], "now", At(9, day: 10), "box1", "a").Shift.Should().BeNull();
        ShiftCardData.FindPrevious([Entry("p", 7, "box2", "a")], "now", null, "box2", "a").Shift.Should().BeNull("без времени открытия прошлую не выбрать");
        ShiftCardData.FindPrevious([Entry("p", 7, "box2", "a")], "now", At(9, day: 10), "", "").Shift.Should().BeNull();
    }

    [Theory]
    [InlineData("debt", "debt", 0, true)]
    [InlineData("paid", "cash", 12.5, true)]
    [InlineData("paid", "debt", 0, true)]
    [InlineData("paid", "cash", 0.001, false)]
    [InlineData("paid", "mixed", 0, false)]
    public void IsDebtSale_SameRuleAsDebtTile(string status, string method, double debt, bool expected) =>
        ShiftCardData.IsDebtSale(status, method, debt).Should().Be(expected);

    private static SupplierReceipt Receipt(string id, DateTime at, string shift) =>
        new(id, "s", "Поставщик", "Кассир", at, 1, 100, 0, [], ShiftId: shift);

    [Fact]
    public void SplitPurchases_BoundByShift_UnboundByTime_ForeignShiftDropped()
    {
        var split = ShiftCardData.SplitPurchases(
        [
            Receipt("mine", At(22), "shift-1"),
            Receipt("foreign", At(12), "shift-2"),
            Receipt("unbound-in", At(12), ""),
            Receipt("unbound-out", At(21), ""),
        ], "shift-1", At(9), At(18), At(23));

        split.Bound.Select(r => r.Id).Should().Equal("mine");
        split.ByTime.Select(r => r.Id).Should().Equal("unbound-in");
    }

    [Fact]
    public void RemovalsForShift_OnlyThisShiftAndCompany()
    {
        CartRemovalRecord R(string title, string shift, string? company) => new() { Title = title, ShiftId = shift, CompanyId = company, At = new DateTimeOffset(At(10)) };

        var rows = ShiftCardData.RemovalsForShift([R("a", "s1", "c1"), R("b", "s2", "c1"), R("c", "s1", "c2"), R("d", "s1", null)], "s1", "c1");
        rows.Select(r => r.Title).Should().BeEquivalentTo("a", "d");

        ShiftCardData.RemovalsForShift([R("c", "s1", "c2")], "s1", null).Should().BeEmpty("компания неизвестна — чужие записи не показываются");
    }

    [Fact]
    public void DrawerFlows_OnlyDrawerOfThisShift_WithoutRejected()
    {
        var flows = ShiftCardData.ParseDrawerFlows(Rows("""
            [{"source_kind":"shift_drawer_inflow","shift":"s1","amount":"100.00","name":"Внесение: размен","created_at":"2026-12-04T10:00:00+06:00","cashier_display":"Тест"},
             {"source_kind":"shift_drawer_outflow","shift":"s1","amount":30,"name":"Изъятие: Аренда — декабрь","created_at":"2026-12-04T11:00:00+06:00"},
             {"source_kind":"shift_drawer_outflow","shift":"s1","amount":"40","status":"rejected"},
             {"source_kind":"shift_drawer_outflow","shift":"s2","amount":"50"},
             {"source_kind":"sale","shift":"s1","amount":"60"}]
            """), "s1");

        flows.Should().HaveCount(2);
        flows[0].IsDeposit.Should().BeTrue();
        flows[0].Amount.Should().Be(100);
        flows[0].Cashier.Should().Be("Тест");
        flows[1].IsDeposit.Should().BeFalse();
        flows[1].Title.Should().NotBeNullOrWhiteSpace();
    }

    private static ServerShiftReport Report(string json) => ServerShiftReport.TryParse(JsonDocument.Parse(json).RootElement)!;

    [Fact]
    public void ServerDrawer_RowsSumToExpected_NothingUnexplained()
    {
        var drawer = ShiftCardData.BuildServerDrawer(Report("""
            {"sales_total":"0","expected_cash":"950.00","cash_in_drawer_breakdown":[
              {"code":"opening","amount":"1000.00"},{"code":"supplier_payments_cash","amount":"-40.00"},{"code":"salary_payouts_cash","amount":"0"},
              {"code":"other_cash","amount":"-10.00"},{"code":"expected_cash","amount":"950.00"}]}
            """), "s1")!;

        drawer.Rows.Select(r => r.Code).Should().Equal("opening", "supplier_payments_cash", "other_cash");
        drawer.Unexplained.Should().Be(0m, "строка итога — не слагаемое");
        drawer.TillFix.Should().Be(0m);
    }

    [Fact]
    public void ServerDrawer_Gap_IsShownAsUnexplained_AndTillFixSeparately()
    {
        ShiftExpectedCash.CorrectionProvider = id => id == "s1" ? -2m : 0m;

        var drawer = ShiftCardData.BuildServerDrawer(Report("""
            {"sales_total":"0","expected_cash":"1005.00","cash_in_drawer_breakdown":[{"code":"opening","amount":"1000.00"},{"code":"future_code","amount":"3.00"}]}
            """), "s1")!;

        drawer.Unexplained.Should().Be(2m, "сервер: 1005, слагаемые: 1003 — разница не подгоняется");
        drawer.TillFix.Should().Be(-2m);
        ShiftCardData.DrawerRowTitle("future_code").Should().Contain("future_code");
    }

    [Fact]
    public void ServerDrawer_OldServer_IsNull()
    {
        ShiftCardData.BuildServerDrawer(Report("""{"sales_total":"0","expected_cash":"5"}"""), "s1").Should().BeNull();
        ShiftCardData.BuildServerDrawer(null, "s1").Should().BeNull();
    }

    private static IReadOnlyList<JsonElement> Deletions(params string[] times) =>
        Rows("[" + string.Join(",", times.Select(t => $$"""{"product_name":"Хлеб","quantity":"2","deleted_by_display":"Тест","created_at":"{{t}}"}""")) + "]");

    private static string Server(DateTime local) => new DateTimeOffset(local).ToString("yyyy-MM-ddTHH:mm:sszzz");

    [Fact]
    public void Deletions_FilteredByShiftHours()
    {
        var journal = ShiftCardData.DeletionsForShift(Deletions(Server(At(20)), Server(At(12)), Server(At(7))), At(9), At(18), At(23), pageSize: 200);

        journal.Items.Should().ContainSingle().Which.Quantity.Should().Be(2);
        journal.OutOfReach.Should().BeFalse();
        journal.Partial.Should().BeFalse();
    }

    [Fact]
    public void Deletions_FullPageNewerThanShift_IsNoData_NotZero()
    {
        var rows = Deletions(Server(At(20)), Server(At(19)));
        ShiftCardData.DeletionsForShift(rows, At(9), At(18), At(23), pageSize: 2).OutOfReach.Should().BeTrue();

        var partial = ShiftCardData.DeletionsForShift(Deletions(Server(At(20)), Server(At(12))), At(9), At(18), At(23), pageSize: 2);
        partial.OutOfReach.Should().BeFalse();
        partial.Partial.Should().BeTrue("страница заполнена и не доходит до открытия смены");
    }

    private static NurCrmReportsApi.PosReturn Return(string id, string? shift, string? cashier, DateTime at) =>
        new(id, null, null, 10m, false, cashier, shift, new DateTimeOffset(at));

    [Fact]
    public void PickShiftReturns_ByShiftWhenServerFillsIt_ElseByCashierAndTime()
    {
        var report = Report("""{"sales_total":"0","shift":"s1","cashier":"a"}""");
        var opened = new DateTimeOffset(At(9));
        var closed = new DateTimeOffset(At(18));

        NurCrmReportsApi.PickShiftReturns([Return("1", "s1", "b", At(20)), Return("2", "s2", "a", At(10)), Return("3", null, "a", At(10))], report, opened, closed)
            .Select(r => r.Id).Should().Equal("1");

        NurCrmReportsApi.PickShiftReturns([Return("3", null, "a", At(10)), Return("4", null, "a", At(20)), Return("5", null, "b", At(10))], report, opened, closed)
            .Select(r => r.Id).Should().Equal("3");
    }
}
