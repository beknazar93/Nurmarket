namespace NurMarketKassa.Services;

/// <summary>2026-11-02 (аудит №2, В-07): простая таблица раздела программы владельца для выгрузки в Excel — заголовок, период, колонки и строки.
/// Раздел отдаёт её через IOwnerSectionExcel, оболочка владельца одной кнопкой «Excel» сохраняет файл (шапка отчёта, стили и «Итого» — как у
/// остальных выгрузок, <see cref="ExcelWorkbookBuilder"/>).</summary>
public sealed record SectionTable(string Title, string? Period, IReadOnlyList<XlColumn> Columns, IReadOnlyList<object?[]> Rows)
{
    /// <summary>2026-12-04: подпись перед строкой «период», если там не период (см. <see cref="ReportMeta.PeriodLabel"/>); null — «Период».</summary>
    public string? PeriodLabel { get; init; }

    /// <summary>2026-12-06: пояснение отдельной строкой под шапкой Excel (например, выбранные фильтры); null — без строки.</summary>
    public string? Note { get; init; }
}

public static class SectionTableExport
{
    /// <summary>Имя файла: «Название период Компания.xlsx», как у остальных выгрузок.</summary>
    public static string SuggestFileName(SectionTable table, string? shopName) =>
        ExportFileName.Build(table.Title, table.Period ?? DateTime.Today.ToString("dd.MM.yyyy"), shopName, "xlsx");

    public static void ExportToExcel(string path, SectionTable table, string? shopName)
    {
        // 2026-11-05: очень длинная таблица (больше ~5000 строк) — потоковая запись MiniExcel без стилей: память почти не растёт.
        if (LargeExcelWriter.IsLarge(table.Rows.Count))
        {
            LargeExcelWriter.Write(path, table.Title.Length > 28 ? table.Title[..28] : table.Title, table.Columns, table.Rows);
            return;
        }
        var meta = ReportMeta.Create(table.Title, shopName, table.Period) with { PeriodLabel = table.PeriodLabel };
        using var book = new ExcelWorkbookBuilder(path, meta);
        var name = table.Title.Length > 28 ? table.Title[..28] : table.Title;
        var sheet = book.AddSheet(name, table.Title, table.Note);
        sheet.AddTable(table.Columns, table.Rows, main: true, totals: table.Columns.Any(c => c.Total == XlTotal.Sum));
        book.Save();
    }
}
