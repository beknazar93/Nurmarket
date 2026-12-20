namespace NurMarketKassa.Services;

/// <summary>2026-12-18 (ТЗ «ИИ-контроль кассы», п. 3.5): выгрузка окна «Контроль кассы» в Excel — те же числа, что на экране. Лист «Кассиры» (светофор и нормы по видам),
/// лист «Необычные действия» (событие за событием, без данных покупателей). Формат и шапка — общие с другими отчётами (<see cref="ExcelWorkbookBuilder"/>).</summary>
public static class CashControlExport
{
    public static string FileTitle => Tr.T("Контроль кассы", "Касса көзөмөлү", "Cash control", "Kasa kontrolü", "Kassa nazorati");

    public static string SuggestFileName(string? shopName, DateTime from, DateTime to) =>
        ExportFileName.Build(FileTitle, $"{from:dd.MM.yyyy}-{to:dd.MM.yyyy}", shopName, "xlsx");

    private static string StatusText(NormStatus s) => s switch
    {
        NormStatus.Check => Tr.T("Проверьте", "Текшериңиз", "Please check", "Kontrol edin", "Tekshiring"),
        NormStatus.Attention => Tr.T("Обратите внимание", "Көңүл буруңуз", "Attention", "Dikkat", "E'tibor bering"),
        _ => Tr.T("В норме", "Нормада", "Normal", "Normal", "Me'yorda"),
    };

    public static void ExportToExcel(string path, IReadOnlyList<CashierNormRow> rows, IReadOnlyList<FraudReview> reviews, DateTime from, DateTime to, string? shopName)
    {
        var period = $"{from:dd.MM.yyyy} — {to:dd.MM.yyyy}";
        var meta = ReportMeta.Create(FileTitle, shopName, period);
        using var book = new ExcelWorkbookBuilder(path, meta);
        var note = Tr.T("Данные — журнал этого компьютера. «Необычно» — не обвинение: проверьте чеки.", "Маалымат — ушул компьютердин журналы. «Адаттан тыш» — айыптоо эмес: чектерди текшериңиз.",
            "The data is this computer's journal. “Unusual” is not an accusation: check the receipts.", "Veriler bu bilgisayarın günlüğünden. «Alışılmadık» suçlama değildir: fişleri kontrol edin.", "Ma'lumot — shu kompyuter jurnali. «Odatiy emas» — ayblov emas: cheklarni tekshiring.");

        var sheet = book.AddSheet(Tr.T("Кассиры", "Кассирлер", "Cashiers", "Kasiyerler", "Kassirlar"), FileTitle, $"{period}. {note}", landscape: true);
        var columns = new List<XlColumn>
        {
            new(Tr.T("Кассир", "Кассир", "Cashier", "Kasiyer", "Kassir"), MaxWidth: 30),
            new(Tr.T("Статус", "Абалы", "Status", "Durum", "Holat"), MaxWidth: 22),
            new(Tr.T("Чеков", "Чек", "Receipts", "Fiş", "Chek"), XlKind.Integer),
            new(Tr.T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), XlKind.Money),
            new(Tr.T("Вид действия", "Аракеттин түрү", "Kind of action", "İşlem türü", "Harakat turi"), MaxWidth: 34),
            new(Tr.T("За период", "Мезгилде", "For the period", "Dönemde", "Davrda"), XlKind.Quantity),
            new(Tr.T("На 100 чеков", "100 чекке", "Per 100 receipts", "100 fişte", "100 chekka"), XlKind.Quantity),
            new(Tr.T("Обычно на 100 чеков", "Адатта 100 чекке", "Usually per 100 receipts", "Olağan 100 fişte", "Odatda 100 chekka"), XlKind.Quantity),
            new(Tr.T("У остальных на 100 чеков", "Калгандарда 100 чекке", "Others per 100 receipts", "Diğerlerinde 100 fişte", "Boshqalarda 100 chekka"), XlKind.Quantity),
            new(Tr.T("Необычно", "Адаттан тыш", "Unusual", "Alışılmadık", "Odatiy emas")),
        };
        var lines = new List<object?[]>();
        foreach (var r in rows)
        {
            var who = StaffNames.Show(r.Cashier) ?? r.Cashier;
            var cells = r.Cells.Where(c => c.Recent > 0 || c.Base > 0).ToList();
            if (cells.Count == 0)
                lines.Add([who, StatusText(r.Status), r.RecentReceipts, r.RecentRevenue, "", "", "", "", "", ""]);
            foreach (var c in cells)
                lines.Add([who, StatusText(r.Status), r.RecentReceipts, r.RecentRevenue, CashierNorm.GroupName(c.Group), Math.Round(c.Recent, 1), Math.Round(c.RecentPer100, 1), Math.Round(c.BasePer100, 1), Math.Round(c.StorePer100, 1),
                    c.Deviates ? Tr.T("да", "ооба", "yes", "evet", "ha") : ""]);
        }
        sheet.AddTable(columns, lines, totals: false);

        var events = rows.SelectMany(r => r.RecentEvents).OrderByDescending(e => e.At).ToList();
        if (events.Count > 0)
        {
            var evSheet = book.AddSheet(Tr.T("Необычные действия", "Адаттан тыш аракеттер", "Unusual actions", "Alışılmadık işlemler", "Odatiy bo'lmagan harakatlar"), FileTitle, period, landscape: true);
            var evColumns = new List<XlColumn>
            {
                new(Tr.T("Время", "Убакыт", "Time", "Zaman", "Vaqt"), XlKind.DateTime),
                new(Tr.T("Кассир", "Кассир", "Cashier", "Kasiyer", "Kassir"), MaxWidth: 30),
                new(Tr.T("Что произошло", "Эмне болду", "What happened", "Ne oldu", "Nima bo'ldi"), MaxWidth: 80),
                new(Tr.T("Чек", "Чек", "Receipt", "Fiş", "Chek"), MaxWidth: 16),
                new(Tr.T("Проверено", "Текшерилди", "Reviewed", "Kontrol edildi", "Tekshirildi")),
            };
            var evLines = events.Select(e => new object?[]
            {
                e.At.LocalDateTime, StaffNames.Show(e.Cashier) ?? e.Cashier, FraudText.Describe(e), e.Receipt ?? "",
                FraudReviewStore.Factor(e, reviews) <= 0 ? Tr.T("да", "ооба", "yes", "evet", "ha") : "",
            }).ToList();
            evSheet.AddTable(evColumns, evLines, totals: false);
        }
        book.Save();
    }
}
