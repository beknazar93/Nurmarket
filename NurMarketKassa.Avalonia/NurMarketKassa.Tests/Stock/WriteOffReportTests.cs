using System.IO.Compression;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-06 (владелец: «итог на какую сумму было списание, сверху фильтр, чекбокс спереди, выгрузка в Excel и Word»): отчёт «История списаний» —
/// сумма по закупочной цене («—», а не 0, если цены нет), фильтр, причины, содержимое файлов Excel и Word. Без сети; остатки и деньги не меняются.</summary>
public sealed class WriteOffReportTests
{
    private static readonly DateTime Day = new(2026, 12, 4, 10, 0, 0);

    private static WriteOffReportRow Row(string name, double qty, double? cost, string reason = "Подарок", string cashier = "Айгуль", int addDays = 0, string id = "p") =>
        new(id + name, name, qty, cost, reason, cashier, Day.AddDays(addDays));

    private static readonly WriteOffReportRow[] Sample =
    [
        Row("Молоко", 2, 60),
        Row("Хлеб", 3, 25, "Порча — зацвёл", "Бакыт", addDays: -2),
        Row("Конфеты", 1.5, null, "Подарок — к 8 марта", addDays: -10),
        Row("Сок", 4, 0, "Другое", "Айгуль", addDays: -40),
    ];

    [Fact]
    public void RowTotal_IsQuantityTimesPurchasePrice_AndDashWhenNoPrice()
    {
        Sample[0].Total.Should().Be(120);
        Sample[1].Total.Should().Be(75);
        Sample[2].Total.Should().BeNull("цены нет — сумма неизвестна, не ноль");
        Sample[3].Total.Should().BeNull("цена 0 — тоже нет цены");
    }

    [Fact]
    public void TotalCost_SkipsRowsWithoutPrice_AndIsNullWhenNoRowHasPrice()
    {
        WriteOffReport.TotalCost(Sample).Should().Be(195);
        WriteOffReport.UnknownCostCount(Sample).Should().Be(2);
        WriteOffReport.TotalCost(new[] { Sample[2], Sample[3] }).Should().BeNull("ни у одной строки нет цены — «—», а не 0");
        WriteOffReport.TotalCost(Array.Empty<WriteOffReportRow>()).Should().BeNull();
        WriteOffReport.TotalQuantity(Sample).Should().Be(10.5);
    }

    [Fact]
    public void Filter_ByDates_IsInclusive_AndOpenEnded()
    {
        WriteOffReport.Filter(Sample, Day.Date, Day.Date, null, null).Select(r => r.ProductName).Should().Equal("Молоко");
        WriteOffReport.Filter(Sample, Day.AddDays(-2), Day, null, null).Select(r => r.ProductName).Should().Equal("Молоко", "Хлеб");
        WriteOffReport.Filter(Sample, null, Day.AddDays(-10), null, null).Select(r => r.ProductName).Should().Equal("Конфеты", "Сок");
        WriteOffReport.Filter(Sample, Day.AddDays(1), null, null, null).Should().BeEmpty();
        WriteOffReport.Filter(Sample, null, null, null, null).Should().HaveCount(4);
    }

    [Fact]
    public void Filter_BySearchAndReason()
    {
        WriteOffReport.Filter(Sample, null, null, "хлеб", null).Select(r => r.ProductName).Should().Equal("Хлеб");
        WriteOffReport.Filter(Sample, null, null, "бакыт", null).Select(r => r.ProductName).Should().Equal("Хлеб");
        WriteOffReport.Filter(Sample, null, null, "зацвёл", null).Select(r => r.ProductName).Should().Equal("Хлеб");
        WriteOffReport.Filter(Sample, null, null, null, "Подарок").Select(r => r.ProductName).Should().Equal("Молоко", "Конфеты");
        WriteOffReport.Filter(Sample, null, null, "молоко", "Порча").Should().BeEmpty("условия складываются");
        WriteOffReport.Filter(Sample, Day.AddDays(-12), null, null, "Подарок").Should().HaveCount(2);
    }

    [Fact]
    public void Reasons_AreTheOnesInTheData_WithoutComments()
    {
        WriteOffReport.Reasons(Sample).Should().BeEquivalentTo(new[] { "Подарок", "Порча", "Другое" });
        WriteOffReport.Reasons(new[] { Row("Х", 1, 1, "") }).Should().BeEmpty("причина не записана — в список не идёт");
    }

    [Fact]
    public void BasisNote_SaysWhichPriceWasUsed_AndHowManyRowsHaveNone()
    {
        WriteOffReport.BasisNote(new[] { Sample[0] }).Should().NotContain("№").And.NotBeNullOrWhiteSpace();
        WriteOffReport.BasisNote(Sample).Length.Should().BeGreaterThan(WriteOffReport.BasisNote(new[] { Sample[0] }).Length, "про строки без цены сказано отдельно");
        WriteOffReport.BasisNote(Sample).Should().Contain("2");
    }

    [Fact]
    public void PeriodText_NoBorders_OneDay_Range_OneSide()
    {
        WriteOffReport.PeriodText(null, null).Should().NotBeNullOrWhiteSpace();
        WriteOffReport.PeriodText(Day, Day).Should().Be("04.12.2026");
        WriteOffReport.PeriodText(Day.AddDays(-6), Day).Should().Be("28.11.2026 — 04.12.2026");
        WriteOffReport.PeriodText(Day, null).Should().Be("04.12.2026 — …");
        WriteOffReport.PeriodText(null, Day).Should().Be("… — 04.12.2026");
    }

    [Fact]
    public void ExcelTable_HasEveryRow_TotalsColumns_AndDashInsteadOfZero()
    {
        var table = WriteOffReport.ToTable(Sample, null, null);
        table.Rows.Should().HaveCount(4).And.OnlyContain(r => r.Length == table.Columns.Count);
        var totalColumn = table.Columns.ToList().FindIndex(c => c.Total == XlTotal.Sum && c.Kind == XlKind.Money);
        totalColumn.Should().BeGreaterThan(0, "колонка суммы есть и итожится формулой");
        table.Rows[0][totalColumn].Should().Be(120d);
        table.Rows[2][totalColumn].Should().Be("—");
        table.Rows[3][totalColumn].Should().Be("—");
        table.Columns.Select(c => c.Title).Should().Contain(c => c.StartsWith(WriteOffReport.UnitCostHeader));
    }

    [Fact]
    public void ExcelFile_ContainsRowsAndTheTotalFormula()
    {
        var path = Path.Combine(Path.GetTempPath(), "nurmarket-tests", $"writeoff-{Guid.NewGuid():N}.xlsx");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            WriteOffReport.ExportToExcel(path, Sample.Take(2).ToList(), Day.AddDays(-2), Day, "Тест");
            var xml = AllXml(path);
            xml.Should().Contain("Молоко").And.Contain("Хлеб").And.NotContain("Конфеты", "выгружены только переданные строки");
            xml.Should().Contain("SUM(", "строка «Итого» — формула СУММ");
            xml.Should().Contain("Бакыт");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WordRows_HaveTotalsRow_WithSum_AndDashForUnknownPrice()
    {
        var (lines, totals) = WriteOffReport.WordRows(Sample);
        lines.Should().HaveCount(4);
        lines[0][4].Should().Be(ReportFormat.Money(120));
        lines[2][4].Should().Be("—");
        lines[2][3].Should().Be("—");
        totals[0].Should().Be(ReportLabels.Total);
        totals[2].Should().Be(ReportFormat.Quantity(10.5));
        totals[4].Should().Be(ReportFormat.Money(195));
        WriteOffReport.WordRows(new[] { Sample[2] }).Totals[4].Should().Be("—", "у выборки нет ни одной цены — итог «—», не 0");
    }

    [Fact]
    public void WordFile_ContainsSelectedRows_AndTotal()
    {
        var path = Path.Combine(Path.GetTempPath(), "nurmarket-tests", $"writeoff-{Guid.NewGuid():N}.docx");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            WriteOffReport.ExportToWord(path, new[] { Sample[0], Sample[1] }, null, null, "Тест");
            var xml = AllXml(path);
            xml.Should().Contain("Молоко").And.Contain("Хлеб").And.NotContain("Конфеты");
            xml.Should().Contain(ReportFormat.Money(195), "в таблице итог по выбранным строкам");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SuggestedNames_HaveExtension_AndPeriod()
    {
        WriteOffReport.SuggestExcelName(Sample, Day, Day, "Магазин").Should().EndWith(".xlsx");
        WriteOffReport.SuggestWordName(Day, Day, "Магазин").Should().EndWith(".docx").And.Contain("2026");
    }

    // 2026-12-06 (живая проверка): шапка файла — выбранные фильтры отдельной строкой.
    [Fact]
    public void FilterLine_NamesReasonSearchAndWhatIsExported()
    {
        var all = WriteOffReport.FilterLine(null, null, 0, 4);
        all.Should().Contain("4").And.NotContain("«", "поиска нет — его в строке нет").And.NotContain("Подарок");
        var picked = WriteOffReport.FilterLine("Подарок", " молоко ", 3, 4);
        picked.Should().Contain("Подарок").And.Contain("«молоко»").And.Contain("3").And.NotBe(all);
        picked.Should().NotContain("(4)", "отмечено 3 — «все по фильтру» не пишем");
    }

    [Fact]
    public void ExcelAndWordHeader_CarryTheFilterLine_AndPeriod()
    {
        var line = WriteOffReport.FilterLine("Подарок", "мол", 2, 5);
        var excel = Path.Combine(Path.GetTempPath(), "nurmarket-tests", $"writeoff-{Guid.NewGuid():N}.xlsx");
        var word = Path.ChangeExtension(excel, ".docx");
        Directory.CreateDirectory(Path.GetDirectoryName(excel)!);
        try
        {
            WriteOffReport.ExportToExcel(excel, Sample.Take(2).ToList(), Day.AddDays(-2), Day, "Тест", line);
            WriteOffReport.ExportToWord(word, Sample.Take(2).ToList(), Day.AddDays(-2), Day, "Тест", line);
            foreach (var xml in new[] { AllXml(excel), AllXml(word) })
            {
                xml.Should().Contain(line, "строка фильтров в шапке");
                xml.Should().Contain("02.12.2026 — 04.12.2026", "период — отдельной строкой, как был");
            }
            // без фильтров (старый вызов) строки нет
            WriteOffReport.ExportToWord(word, Sample.Take(2).ToList(), null, null, "Тест");
            AllXml(word).Should().NotContain(WriteOffReport.FilterLine(null, null, 0, 0).Split(':')[0] + ":");
        }
        finally
        {
            File.Delete(excel);
            File.Delete(word);
        }
    }

    [Fact]
    public void SuggestedNames_UseRealDates_ForRealPeriod()
    {
        WriteOffReport.SuggestWordName(Day.AddDays(-6), Day, "Магазин").Should().Contain("28.11.2026-04.12.2026").And.NotContain("—");
        WriteOffReport.SuggestExcelName(Sample, Day.AddDays(-6), Day, "Магазин").Should().Contain("28.11.2026-04.12.2026").And.EndWith(".xlsx");
        WriteOffReport.SuggestWordName(Day, Day, "Магазин").Should().Contain("04.12.2026").And.NotContain("04.12.2026-");
        WriteOffReport.SuggestExcelName(Sample, null, null, "Магазин").Should().Contain(WriteOffReport.PeriodText(null, null));
    }

    private static string AllXml(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return string.Concat(zip.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).Select(e =>
        {
            using var reader = new StreamReader(e.Open());
            return reader.ReadToEnd();
        }));
    }
}
