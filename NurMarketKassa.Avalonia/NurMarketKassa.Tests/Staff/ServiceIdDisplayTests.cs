using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Staff;

/// <summary>2026-12-05 (владелец: «По кассирам: 47e1e614-… — все где есть такие отображение номеров сделай нормальными!»): служебный номер на экран не попадает,
/// разные люди без имени не сливаются, кассир видит свои неотправленные записи, подписанные номером.</summary>
[Collection("Outbox")] // общая память имён и общая временная папка — без параллельного запуска
public sealed class ServiceIdDisplayTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "staff-names-test-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly string _first = Guid.NewGuid().ToString("D");
    private readonly string _second = Guid.NewGuid().ToString("D");

    public ServiceIdDisplayTests()
    {
        StaffNames.Reset();
        StaffNames.PathOverride = _path;
    }

    public void Dispose()
    {
        StaffNames.PathOverride = null;
        StaffNames.Reset();
        if (File.Exists(_path))
            File.Delete(_path);
    }

    [Fact]
    public void Service_id_is_replaced_and_ordinary_text_stays()
    {
        StaffNames.Show(_first).Should().Be(StaffNames.Unknown);
        StaffNames.Show("Айгуль").Should().Be("Айгуль");
        StaffNames.Show("—").Should().Be("—");
        StaffNames.Show(null).Should().BeNull();
        StaffNames.Display(_first, "Бекзат").Should().Be("Бекзат");
        StaffNames.Display(_first, _first).Should().Be(StaffNames.Unknown);
        StaffNames.Display(null, null).Should().BeEmpty();
    }

    [Fact]
    public void Remembered_name_survives_restart()
    {
        StaffNames.Remember(_first, "Жылдыз");
        StaffNames.Save();
        StaffNames.Reset();

        StaffNames.Show(_first).Should().Be("Жылдыз");
    }

    [Fact]
    public void Cashier_sees_own_unsent_records_signed_by_id()
    {
        var cashier = new OutboxAccess(false, "Айгуль", _first);

        cashier.CanSee(new OutboxItem { Owner = _first }).Should().BeTrue("внесения и изъятия помнят номер кассира");
        cashier.CanSee(new OutboxItem { Owner = "айгуль " }).Should().BeTrue();
        cashier.CanSee(new OutboxItem { Owner = null }).Should().BeTrue();
        cashier.CanSee(new OutboxItem { Owner = _second }).Should().BeFalse();
        cashier.CanSee(new OutboxItem { Owner = "Бекзат" }).Should().BeFalse();
        new OutboxAccess(false, "Айгуль").CanSee(new OutboxItem { Owner = _first }).Should().BeFalse();
        new OutboxAccess(true, "Владелец").CanSee(new OutboxItem { Owner = _second }).Should().BeTrue();
    }

    [Fact]
    public void Two_unnamed_cashiers_stay_separate_in_return_report()
    {
        var (_, byCashier) = ReturnReasonReport.Build(
            [new("Брак", StaffNames.Show(_first), 10m, _first), new("Брак", StaffNames.Show(_second), 5m, _second)], "—", "—");

        byCashier.Select(g => g.Name).Should().Equal(StaffNames.Unknown, StaffNames.Unknown + " (2)");
        byCashier.Select(g => g.Sum).Should().Equal(10m, 5m);
    }

    [Fact]
    public void Two_unnamed_cashiers_stay_separate_in_timesheet()
    {
        var shifts = new[] { Shift(_first, 9), Shift(_second, 10) };

        var employees = TimesheetMarksService.MergeEmployees([], shifts, []);

        employees.Select(e => e.Key).Should().BeEquivalentTo(new[] { _first, _second });
        employees.Select(e => e.Name).Should().OnlyHaveUniqueItems().And.OnlyContain(n => n.StartsWith(StaffNames.Unknown));
        foreach (var (key, name) in employees)
            shifts.Count(s => TimesheetMarksService.ShiftBelongsTo(s, key, name)).Should().Be(1);
    }

    [Fact]
    public void Cut_id_is_not_shown_as_document_number()
    {
        var id = Guid.NewGuid().ToString("D");

        DocumentNumbering.Shown(DocumentNumbering.ShortCode(id), id).Should().Be(ReadableNames.NoNumber());
        DocumentNumbering.Shown("ПР-2026-000073", id).Should().Be("ПР-2026-000073");
        DocumentNumbering.Shown(DocumentNumbering.ShortCode("r-srv-7781"), "r-srv-7781").Should().Be("R-SRV-77");
    }

    private static NurMarketKassa.Models.ShiftHistoryEntry Shift(string cashierId, int hour) => new()
    {
        CashierId = cashierId, Cashier = StaffNames.Unknown,
        OpenedAt = new DateTime(2026, 12, 1, hour, 0, 0), ClosedAt = new DateTime(2026, 12, 1, hour + 5, 0, 0),
    };
}
