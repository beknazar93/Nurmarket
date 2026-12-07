using System.Globalization;
using NurMarketKassa.Core.Application;

namespace NurMarketKassa.Services;

/// <summary>2026-12-06 (владелец: «по поводу списаний добавь рядом поле итог на какую сумму было списание и создание отчетов, сверху фильтр и чекбокс спереди, чтобы можно было
/// выделить и экспортировать в Excel или в Word»): расчёт и выгрузка отчёта «История списаний». Только показ и файлы — остатки и деньги не меняются.
/// Сумма строки = количество × себестоимость (закупочная цена на момент списания; у старых записей и у актов других касс — текущая закупочная цена товара).
/// Цены нет — сумма «—» (не ноль), в итог такая строка не входит, и об этом сказано.</summary>
/// <summary>2026-12-06 (волна 4, отмена актов): ActId — номер акта на сервере (пусто — запись только в журнале этой кассы); Cancelled — акт отменён обратным актом: строка показана
/// зачёркнутой и в итоги и выгрузку не входит; CancelNote — «Отменён дата, кто».</summary>
public sealed record WriteOffReportRow(string ProductId, string ProductName, double Quantity, double? UnitCost, string Reason, string Cashier, DateTime When,
    string ActId = "", bool Cancelled = false, string CancelNote = "")
{
    /// <summary>Сумма списания по себестоимости; null — закупочной цены нет.</summary>
    public double? Total => UnitCost is > 0 ? UnitCost.Value * Quantity : null;

    /// <summary>Причина без комментария («Подарок — к 8 марта» → «Подарок»); пусто — причина не записана.</summary>
    public string ReasonKey => string.IsNullOrWhiteSpace(Reason) ? "" : WriteOffAct.ReasonOnly(Reason);
}

public static class WriteOffReport
{
    /// <summary>Подпись колонки суммы: по какой цене считано (коротко — на 1024×600 колонка узкая; полностью — в итоге под таблицей и в строке под заголовком файла).</summary>
    public static string TotalHeader => Tr.T("Сумма по закупке", "Сатып алуу боюнча сумма", "Total at cost", "Alış tutarı", "Xarid bo'yicha summa");

    public static string UnitCostHeader => Tr.T("Цена закупки", "Сатып алуу баасы", "Purchase price", "Alış fiyatı", "Xarid narxi");

    public static string Title => Tr.T("Списания", "Эсептен чыгаруулар", "Write-offs", "Zayiat", "Hisobdan chiqarishlar");

    /// <summary>Фильтр: даты — включительно, по местному времени записи (null — без границы); поиск — общий для программы (товар, причина, кассир);
    /// причина — по <see cref="WriteOffReportRow.ReasonKey"/> (null или пусто — любая).</summary>
    public static List<WriteOffReportRow> Filter(IEnumerable<WriteOffReportRow> rows, DateTime? from, DateTime? to, string? query, string? reason)
    {
        var text = (query ?? "").Trim();
        var result = new List<WriteOffReportRow>();
        foreach (var row in rows)
        {
            if (from is { } f && row.When.Date < f.Date)
                continue;
            if (to is { } t && row.When.Date > t.Date)
                continue;
            if (!string.IsNullOrEmpty(reason) && !string.Equals(row.ReasonKey, reason, StringComparison.OrdinalIgnoreCase))
                continue;
            if (text.Length > 0 && !SearchMatch.Matches(text, row.ProductName, row.Reason, row.Cashier))
                continue;
            result.Add(row);
        }
        return result;
    }

    /// <summary>Причины, которые есть в данных, — для списка «Все причины / …».</summary>
    public static List<string> Reasons(IEnumerable<WriteOffReportRow> rows) =>
        rows.Select(r => r.ReasonKey).Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(r => r, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Итог по строкам с известной ценой; null — ни у одной строки цены нет (показывать «—», а не 0).</summary>
    public static double? TotalCost(IEnumerable<WriteOffReportRow> rows)
    {
        double? sum = null;
        foreach (var row in rows)
            if (!row.Cancelled && row.Total is { } v)
                sum = (sum ?? 0) + v;
        return sum;
    }

    public static int UnknownCostCount(IEnumerable<WriteOffReportRow> rows) => rows.Count(r => !r.Cancelled && r.Total is null);

    public static double TotalQuantity(IEnumerable<WriteOffReportRow> rows) => rows.Where(r => !r.Cancelled).Sum(r => r.Quantity);

    /// <summary>Период для шапки файла: «с — по»; нет границ — «Всё время».</summary>
    public static string PeriodText(DateTime? from, DateTime? to)
    {
        static string D(DateTime d) => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        if (from is null && to is null)
            return Tr.T("Всё время", "Бардык убакыт", "All time", "Tüm zamanlar", "Butun davr");
        if (from is { } f && to is { } t)
            return f.Date == t.Date ? D(f) : D(f) + " — " + D(t);
        return from is { } only ? D(only) + " — …" : "… — " + D(to!.Value); // граница одна — язык не нужен
    }

    /// <summary>2026-12-06 (живая проверка): строка фильтров для шапки Excel и Word — причина, поиск и что выгружено («отмеченные N строк» или «все по фильтру»). Даты — в строке «Период».</summary>
    public static string FilterLine(string? reason, string? search, int pickedCount, int totalCount)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(reason))
            parts.Add(Tr.T("Причина", "Себеби", "Reason", "Neden", "Sabab") + ": " + reason.Trim());
        if (!string.IsNullOrWhiteSpace(search))
            parts.Add(Tr.T("Поиск", "Издөө", "Search", "Arama", "Qidiruv") + ": «" + search.Trim() + "»");
        parts.Add(pickedCount > 0
            ? Tr.T($"отмечено строк: {pickedCount}", $"белгиленген саптар: {pickedCount}", $"ticked rows: {pickedCount}", $"işaretli satır: {pickedCount}", $"belgilangan qatorlar: {pickedCount}")
            : Tr.T($"все по фильтру ({totalCount})", $"чыпка боюнча бардыгы ({totalCount})", $"all rows of the filter ({totalCount})", $"filtredeki tümü ({totalCount})", $"filtr bo'yicha hammasi ({totalCount})"));
        return Tr.T("Фильтры", "Чыпкалар", "Filters", "Filtreler", "Filtrlar") + ": " + string.Join("   ·   ", parts);
    }

    /// <summary>Период для имени файла: настоящие даты — «с-по» (как у остальных выгрузок); «Всё время» и одна граница — как в шапке.</summary>
    private static string FilePeriod(DateTime? from, DateTime? to) =>
        from is { } f && to is { } t ? ExportFileName.Period(f, t) : PeriodText(from, to);

    /// <summary>Строка под таблицей: по какой цене считано и сколько строк без цены (пусто — все с ценой).</summary>
    public static string BasisNote(IEnumerable<WriteOffReportRow> rows)
    {
        var unknown = UnknownCostCount(rows);
        var basis = Tr.T("Сумма = количество × закупочная цена на момент списания.", "Сумма = саны × эсептен чыгарган учурдагы сатып алуу баасы.",
            "Total = quantity × purchase price at the time of the write-off.", "Tutar = miktar × düşüm anındaki alış fiyatı.", "Summa = miqdor × hisobdan chiqarish paytidagi xarid narxi.");
        if (unknown == 0)
            return basis;
        return basis + " " + Tr.T($"Без цены закупки: {unknown} — их сумма «—», в итог они не входят.", $"Сатып алуу баасы жок: {unknown} — суммасы «—», жыйынтыкка кирген жок.",
            $"No purchase price: {unknown} — their total is “—”, not included in the total.", $"Alış fiyatı yok: {unknown} — tutarları «—», toplama dahil değil.", $"Xarid narxi yo'q: {unknown} — summasi «—», jamiga kirmaydi.");
    }

    /// <summary>Таблица для Excel (общая выгрузка разделов): дата, товар, количество, цена, сумма, причина, кассир и строка «Итого» (формула СУММ).</summary>
    public static SectionTable ToTable(IReadOnlyList<WriteOffReportRow> rows, DateTime? from, DateTime? to, string? filterLine = null)
    {
        var cur = ReportLabels.Currency;
        var columns = new List<XlColumn>
        {
            new(Tr.T("Дата и время", "Күнү жана убактысы", "Date and time", "Tarih ve saat", "Sana va vaqt"), XlKind.DateTime),
            new(Tr.T("Товар", "Товар", "Product", "Ürün", "Mahsulot"), MaxWidth: 50),
            new(Tr.T("Количество", "Саны", "Quantity", "Miktar", "Miqdor"), XlKind.Quantity, XlTotal.Sum),
            new(ReportLabels.WithUnit(UnitCostHeader, cur), XlKind.Money),
            new(ReportLabels.WithUnit(TotalHeader, cur), XlKind.Money, XlTotal.Sum),
            new(Tr.T("Причина", "Себеби", "Reason", "Neden", "Sabab"), MaxWidth: 50),
            new(Tr.T("Кассир", "Кассир", "Cashier", "Kasiyer", "Kassir")),
        };
        var data = rows.Select(r => new object?[]
        {
            r.When == DateTime.MinValue ? null : r.When,
            r.ProductName,
            r.Quantity,
            r.UnitCost is > 0 ? r.UnitCost : "—",
            r.Total is { } total ? total : "—",
            r.Reason,
            r.Cashier,
        }).ToList();
        return new SectionTable(Title, PeriodText(from, to), columns, data) { Note = filterLine }; // 2026-12-06: строка фильтров — под шапкой Excel
    }

    public static void ExportToExcel(string path, IReadOnlyList<WriteOffReportRow> rows, DateTime? from, DateTime? to, string? shopName, string? filterLine = null) =>
        SectionTableExport.ExportToExcel(path, ToTable(rows, from, to, filterLine), shopName);

    // 2026-12-06: в имени файла — настоящие даты периода, а не «04.12.2026 — 06.12.2026» с длинным тире.
    public static string SuggestExcelName(IReadOnlyList<WriteOffReportRow> rows, DateTime? from, DateTime? to, string? shopName) =>
        ExportFileName.Build(Title, FilePeriod(from, to), shopName, "xlsx");

    public static string SuggestWordName(DateTime? from, DateTime? to, string? shopName) =>
        ExportFileName.Build(Title, FilePeriod(from, to), shopName, "docx");

    /// <summary>Строки таблицы Word и строка «Итого» — текстом в культуре языка интерфейса (см. <see cref="ReportFormat"/>).</summary>
    public static (List<string[]> Rows, string[] Totals) WordRows(IReadOnlyList<WriteOffReportRow> rows)
    {
        var lines = rows.Select(r => new[]
        {
            r.When == DateTime.MinValue ? "" : r.When.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
            r.ProductName,
            ReportFormat.Quantity(r.Quantity),
            r.UnitCost is > 0 ? ReportFormat.Money(r.UnitCost.Value) : "—",
            r.Total is { } total ? ReportFormat.Money(total) : "—",
            r.Reason,
            r.Cashier,
        }).ToList();
        var sum = TotalCost(rows);
        var totals = new[] { ReportLabels.Total, "", ReportFormat.Quantity(TotalQuantity(rows)), "", sum is { } s ? ReportFormat.Money(s) : "—", "", "" };
        return (lines, totals);
    }

    public static void ExportToWord(string path, IReadOnlyList<WriteOffReportRow> rows, DateTime? from, DateTime? to, string? shopName, string? filterLine = null)
    {
        var meta = ReportMeta.Create(Title, shopName, PeriodText(from, to));
        var cur = ReportLabels.Currency;
        using var doc = new WordReportBuilder(path, meta, landscape: true);
        doc.TitleBlock();
        if (!string.IsNullOrWhiteSpace(filterLine))
            doc.Note(filterLine); // 2026-12-06: строка фильтров — отдельной строкой под шапкой
        doc.Note(BasisNote(rows));
        var (lines, totals) = WordRows(rows);
        doc.Table(
            [
                new WColumn(Tr.T("Дата и время", "Күнү жана убактысы", "Date and time", "Tarih ve saat", "Sana va vaqt"), 1.5),
                new WColumn(Tr.T("Товар", "Товар", "Product", "Ürün", "Mahsulot"), 3.2),
                new WColumn(Tr.T("Кол-во", "Саны", "Qty", "Adet", "Soni"), 1, Numeric: true),
                new WColumn(ReportLabels.WithUnit(UnitCostHeader, cur), 1.4, Numeric: true),
                new WColumn(ReportLabels.WithUnit(TotalHeader, cur), 1.6, Numeric: true),
                new WColumn(Tr.T("Причина", "Себеби", "Reason", "Neden", "Sabab"), 2.4),
                new WColumn(Tr.T("Кассир", "Кассир", "Cashier", "Kasiyer", "Kassir"), 1.6),
            ],
            lines, rows.Count == 0 ? null : totals);
        doc.Save();
    }
}
