using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Meat;

/// <summary>2026-12-20 (недочёты «Мясного отдела»): строгий разбор поля количества в окне набора, единое округление поля и чека, отчёт «добавлено N из M». Без окон и без записи на диск.</summary>
public sealed class MeatSetsInputAndReportTests
{
    [Theory]
    [InlineData("2,5", true, 2.5)]
    [InlineData("2.5", true, 2.5)]
    [InlineData("  1  ", true, 1)]
    [InlineData("0,001", true, 0.001)]
    [InlineData("1.2345", true, 1.235)] // три знака, от нуля
    [InlineData("999", true, 999)]
    [InlineData("3", false, 3)]
    [InlineData("3,0", false, 3)]
    public void Valid_quantity_is_accepted_and_rounded(string text, bool weighed, double expected)
    {
        MeatSets.TryParseQuantity(text, weighed, out var value, out var error).Should().BeTrue();
        value.Should().Be((decimal)expected);
        error.Should().BeEmpty();
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData(null, true)]
    [InlineData("abc", true)]
    [InlineData("1,2,3", true)]
    [InlineData("0", true)]
    [InlineData("0,0004", true)] // после округления до 3 знаков — ноль
    [InlineData("-1", true)]
    [InlineData("1000", true)]
    [InlineData("2,5", false)]   // штучный — только целые
    [InlineData("0", false)]
    [InlineData("", false)]
    public void Bad_quantity_is_rejected_with_a_reason(string? text, bool weighed)
    {
        MeatSets.TryParseQuantity(text, weighed, out var value, out var error).Should().BeFalse();
        value.Should().Be(0m);
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(0.5, false, 1)]   // штучный не бывает меньше одной штуки
    [InlineData(2.4, false, 2)]
    [InlineData(2.5, false, 3)]
    [InlineData(0.25, true, 0.25)]
    public void Normalize_matches_what_the_plan_puts_into_the_receipt(double quantity, bool weighed, double expected)
    {
        MeatSets.NormalizeQuantity((decimal)quantity, weighed).Should().Be((decimal)expected);

        var set = new MeatSet { Name = "Т", Lines = { new MeatSetLine { ProductId = "p", Name = "Товар", Quantity = (decimal)quantity } } };
        var plan = MeatSets.BuildPlan(set, _ => new MeatSetProduct("p", "Товар", 100m, weighed, null));
        plan.Lines[0].Quantity.Should().Be((decimal)expected); // поле окна и строка чека — одно число
    }

    [Fact]
    public void Report_complete_when_every_line_landed()
    {
        var report = new MeatAddReport(2);
        report.MarkAdded("Баранина");
        report.MarkAdded("Зира");
        report.IsComplete.Should().BeTrue();
        report.Notice().Should().BeNull();
        report.AddedCount.Should().Be(2);
    }

    [Fact]
    public void Report_counts_only_real_additions_and_names_skipped_lines()
    {
        var report = new MeatAddReport(3);
        report.MarkAdded("Баранина");
        report.MarkSkipped("Курдюк");   // например «нет в наличии»
        report.MarkSkipped("Зира");     // просрочка
        report.AddedCount.Should().Be(1);
        report.Skipped.Should().Equal("Курдюк", "Зира");
        report.IsComplete.Should().BeFalse();
        var notice = report.Notice();
        notice.Should().NotBeNull().And.Contain("1").And.Contain("3").And.Contain("Курдюк").And.Contain("Зира");
        report.LogText().Should().Contain("добавлено 1 из 3").And.Contain("Курдюк");
    }

    [Fact]
    public void Report_aborted_by_shift_is_never_complete_and_says_so_in_the_log()
    {
        var report = new MeatAddReport(4);
        report.MarkSkipped("Баранина");
        report.Abort();
        report.Aborted.Should().BeTrue();
        report.IsComplete.Should().BeFalse();
        report.AddedCount.Should().Be(0);
        report.Notice().Should().NotBeNullOrWhiteSpace();
        report.LogText().Should().Contain("добавлено 0 из 4").And.Contain("остановлен");
    }

    [Fact]
    public void Report_long_skipped_list_is_shortened_in_the_notice_but_full_in_the_log()
    {
        var report = new MeatAddReport(8);
        for (var i = 1; i <= 8; i++)
            report.MarkSkipped("Товар" + i);
        report.Notice().Should().Contain("Товар5").And.NotContain("Товар6").And.Contain("…");
        report.LogText().Should().Contain("Товар8");
    }

    // 2026-12-20: ClampQuantity — защита сохранённых данных; ввод пользователя ≤ 0 отклоняет TryParseQuantity (проверка выше).
    [Theory]
    [InlineData(0, 0.001)]
    [InlineData(-5, 0.001)]
    [InlineData(2.5, 2.5)]
    [InlineData(5000, 999)]
    public void ClampQuantity_is_a_storage_guard_not_a_user_input_path(double input, double expected)
    {
        MeatSets.ClampQuantity((decimal)input).Should().Be((decimal)expected);
        if (input <= 0)
            MeatSets.TryParseQuantity(input.ToString(System.Globalization.CultureInfo.InvariantCulture), true, out _, out _).Should().BeFalse("ввод пользователя — отказ, а не молчаливое 0,001");
    }
}
