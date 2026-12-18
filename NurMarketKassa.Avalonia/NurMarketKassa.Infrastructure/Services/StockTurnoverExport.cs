namespace NurMarketKassa.Services;

/// <summary>2026-12-17: подписи видов операций оборотной ведомости (ключи — как у сервера). Неизвестный вид показываем как есть.</summary>
public static class StockTurnoverLabels
{
    /// <summary>2026-12-17 (ответ Умара): complete=false — период начинается раньше журнала движений на сервере; остаток на начало до даты ledger_since может быть неточным.
    /// Один текст на экран и в Excel. Нет даты — текст без неё.</summary>
    /// <summary>Нужна ли плашка: сервер сказал complete=false, либо период начинается раньше ledger_since (Умар 17.12: журнал движений с 14.11.2026, раньше точных остатков нет).</summary>
    public static bool IsIncomplete(bool? complete, string? ledgerSince, DateTime from) =>
        complete == false
        || (ledgerSince is { Length: > 0 } && DateTime.TryParse(ledgerSince, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var since) && from.Date < since.Date);

    public static string IncompleteWarning(string? ledgerSince)
    {
        var d = ledgerSince is { Length: > 0 } && DateTime.TryParse(ledgerSince, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed.ToString("dd.MM.yyyy")
            : ledgerSince ?? "";
        return d.Length == 0
            ? Tr.T("Журнал движений на сервере ведётся не с начала выбранного периода. Остаток на начало периода может быть неточным.",
                "Серверде кыймыл журналы тандалган мезгилдин башталышынан жүргүзүлбөйт. Мезгилдин башталышындагы калдык так эмес болушу мүмкүн.",
                "The movement ledger on the server does not cover the start of the chosen period. The opening balance may be inaccurate.",
                "Sunucudaki hareket günlüğü seçilen dönemin başını kapsamıyor. Dönem başı stoku hatalı olabilir.",
                "Serverdagi harakatlar jurnali tanlangan davr boshini qamrab olmaydi. Davr boshidagi qoldiq noaniq bo'lishi mumkin.")
            : Tr.T($"Журнал движений на сервере ведётся с {d}. Остаток на начало периода до этой даты может быть неточным.",
                $"Серверде кыймыл журналы {d} күнүнөн бери жүргүзүлөт. Мезгилдин башталышындагы калдык ушул датага чейин так эмес болушу мүмкүн.",
                $"The movement ledger on the server has been kept since {d}. The opening balance for dates before that may be inaccurate.",
                $"Sunucuda hareket günlüğü {d} tarihinden beri tutuluyor. Bu tarihten önceki dönem başı stoku hatalı olabilir.",
                $"Serverda harakatlar jurnali {d} sanasidan boshlab yuritiladi. Shu sanagacha davr boshidagi qoldiq noaniq bo'lishi mumkin.");
    }

    public static string Kind(string kind) => kind switch
    {
        "receipt" => Tr.T("Поступление от поставщика", "Жеткирүүчүдөн кабыл алуу", "Supplier receipt", "Tedarikçiden giriş", "Yetkazib beruvchidan kirim"),
        "customer_return" => Tr.T("Возврат от покупателя", "Сатып алуучудан кайтаруу", "Customer return", "Müşteri iadesi", "Xaridordan qaytarish"),
        "transfer_in" => Tr.T("Перемещение (приход)", "Которуу (кириш)", "Transfer in", "Transfer (giriş)", "Ko'chirish (kirim)"),
        "inventory_surplus" => Tr.T("Излишек по инвентаризации", "Инвентаризация боюнча ашык", "Inventory surplus", "Sayım fazlası", "Inventarizatsiya ortig'i"),
        "sale" => Tr.T("Продажа", "Сатуу", "Sale", "Satış", "Sotuv"),
        "writeoff" => Tr.T("Списание", "Эсептен чыгаруу", "Write-off", "Zayiat", "Hisobdan chiqarish"),
        "supplier_return" => Tr.T("Возврат поставщику", "Жеткирүүчүгө кайтаруу", "Return to supplier", "Tedarikçiye iade", "Yetkazib beruvchiga qaytarish"),
        "transfer_out" => Tr.T("Перемещение (расход)", "Которуу (чыгым)", "Transfer out", "Transfer (çıkış)", "Ko'chirish (chiqim)"),
        "inventory_shortage" => Tr.T("Недостача по инвентаризации", "Инвентаризация боюнча жетишпөө", "Inventory shortage", "Sayım eksiği", "Inventarizatsiya kamomadi"),
        "manual" => Tr.T("Ручная правка остатка", "Калдыкты кол менен оңдоо", "Manual stock correction", "Stokun elle düzeltilmesi", "Qoldiqni qo'lda tuzatish"),
        "other" => Tr.T("Прочее", "Башкалар", "Other", "Diğer", "Boshqa"),
        _ => kind,
    };

    /// <summary>Нет права видеть закупочные цены (costs_hidden): все суммы с сервера пустые.</summary>
    public static string CostsHiddenText => Tr.T("Нет права видеть закупочные цены", "Сатып алуу баасын көрүүгө укук жок", "No permission to see purchase prices", "Alış fiyatlarını görme yetkisi yok", "Xarid narxlarini ko'rish huquqi yo'q");

    /// <summary>Удалённые товары с движением в отчёт не входят — их число сервер отдаёт отдельно.</summary>
    public static string DeletedText(int n) => Tr.T($"Ещё {n} удалённых товаров с движением в отчёт не вошли", $"Кыймылы бар дагы {n} өчүрүлгөн товар отчётко кирген жок", $"{n} more deleted products with movement are not included in the report",
        $"Hareketi olan {n} silinmiş ürün daha rapora girmedi", $"Harakati bor yana {n} ta o'chirilgan mahsulot hisobotga kirmadi");

    /// <summary>«Переоценка»: закупочная цена между движениями менялась; без неё суммы не сходятся (начало + приход − расход + переоценка = конец).</summary>
    public static string Revaluation => Tr.T("Переоценка", "Кайра баалоо", "Revaluation", "Yeniden değerleme", "Qayta baholash");

    public static string NoCostMark => Tr.T("нет закупочной цены", "сатып алуу баасы жок", "no purchase price", "alış fiyatı yok", "xarid narxi yo'q");

    public static string NegativeMark => Tr.T("отрицательный остаток", "терс калдык", "negative balance", "eksi stok", "manfiy qoldiq");
}

/// <summary>2026-12-17: выгрузка «Отчёта по ТМЗ» в Excel — те же числа, что на экране (все суммы с сервера, касса их не считает). Лист «Оборотная ведомость» + лист «Разбивка» (если сервер её прислал).
/// Строка «Итого» — итог сервера или (при отборе по категории/поиску) сложение показанных строк; это написано в примечании.</summary>
public static class StockTurnoverExport
{
    public static string FileTitle => Tr.T("Отчёт по ТМЗ", "ТМЗ боюнча отчёт", "Inventory turnover report", "Stok hareket raporu", "TMZ bo'yicha hisobot");

    public static string SuggestFileName(string? shopName, DateTime from, DateTime to) =>
        ExportFileName.Build(FileTitle, $"{from:dd.MM.yyyy}-{to:dd.MM.yyyy}", shopName, "xlsx");

    private static void AddFour(List<object?> line, TurnoverSums t, bool withCost)
    {
        static object Cost(decimal? v) => v is { } x ? x : "—";
        line.Add(t.OpeningQty);
        if (withCost) line.Add(Cost(t.OpeningCost));
        line.Add(t.IncomingQty);
        if (withCost) line.Add(Cost(t.IncomingCost));
        line.Add(t.OutgoingQty);
        if (withCost) line.Add(Cost(t.OutgoingCost));
        if (withCost) line.Add(Cost(t.RevaluationCost));
        line.Add(t.ClosingQty);
        if (withCost) line.Add(Cost(t.ClosingCost));
    }

    public static void ExportToExcel(string path, IReadOnlyList<StockTurnoverRow> rows, TurnoverSums totals, DateTime from, DateTime to, string? shopName, string? filterNote = null, string? warning = null)
    {
        var period = $"{from:dd.MM.yyyy} — {to:dd.MM.yyyy}";
        var meta = ReportMeta.Create(FileTitle, shopName, period);
        using var book = new ExcelWorkbookBuilder(path, meta);
        var cur = ReportLabels.Currency;
        string Qty(string t) => t;
        string Sum(string t) => ReportLabels.WithUnit(t, cur);
        var lOpen = Tr.T("Остаток на начало", "Башталгыч калдык", "Opening balance", "Dönem başı", "Boshlang'ich qoldiq");
        var lIn = Tr.T("Приход", "Кириш", "Incoming", "Giriş", "Kirim");
        var lOut = Tr.T("Расход", "Чыгыш", "Outgoing", "Çıkış", "Chiqim");
        var lClose = Tr.T("Остаток на конец", "Акыркы калдык", "Closing balance", "Dönem sonu", "Yakuniy qoldiq");
        var lQty = Tr.T("кол-во", "саны", "qty", "adet", "soni");
        var lCost = Tr.T("сумма", "суммасы", "sum", "tutar", "summa");

        var note = string.IsNullOrWhiteSpace(filterNote) ? period : $"{period}. {filterNote}";
        // 2026-12-17: журнал движений на сервере ведётся не с начала периода — остаток на начало может быть неточным; предупреждение — строкой в шапке листа
        if (!string.IsNullOrWhiteSpace(warning))
            note += ". " + warning;
        // суммы колонками — только если сервер их прислал (пока он отдаёт одно количество; себестоимость касса не считает)
        var withCost = totals.HasCost || rows.Any(r => r.Sums.HasCost);
        var sheet = book.AddSheet(Tr.T("Оборотная ведомость", "Жүгүртүү ведомосту", "Turnover statement", "Hareket çizelgesi", "Aylanma qaydnoma"), FileTitle, note, landscape: true);
        var columns = new List<XlColumn>
        {
            new(ReportLabels.Number, XlKind.Index),
            new(Tr.T("Товар", "Товар", "Product", "Ürün", "Mahsulot"), MaxWidth: 50),
            new(Tr.T("Категория", "Категория", "Category", "Kategori", "Kategoriya"), MaxWidth: 28),
            new(Tr.T("Ед.", "Бирдик", "Unit", "Birim", "Birlik")),
        };
        foreach (var (label, _) in new[] { (lOpen, 0), (lIn, 1), (lOut, 2), (lClose, 3) })
        {
            // «Переоценка» — между расходом и остатком на конец: начало + приход − расход + переоценка = конец
            if (withCost && label == lClose)
                columns.Add(new XlColumn(Sum(StockTurnoverLabels.Revaluation), XlKind.Money));
            columns.Add(new XlColumn(withCost ? Qty($"{label}, {lQty}") : label, XlKind.Quantity));
            if (withCost)
                columns.Add(new XlColumn(Sum($"{label}, {lCost}"), XlKind.Money));
        }
        var hasMarks = rows.Any(r => r.NoCost || r.Negative);
        if (hasMarks)
            columns.Add(new XlColumn(Tr.T("Примечание", "Эскертүү", "Note", "Not", "Izoh"), MaxWidth: 36));
        // суммы — «—», если сервер их не дал
        var lines = rows.Select((r, i) =>
        {
            var line = new List<object?> { i + 1, r.Name, r.Category.Length == 0 ? "—" : r.Category, r.Unit };
            AddFour(line, r.Sums, withCost);
            if (hasMarks)
                line.Add(string.Join("; ", new[] { r.NoCost ? StockTurnoverLabels.NoCostMark : null, r.Negative ? StockTurnoverLabels.NegativeMark : null }.Where(x => x is not null)));
            return line.ToArray();
        }).ToList();
        // «Итого» — обычной строкой с числами сервера (не формулой СУММ: итог должен совпасть с серверным)
        var totalLine = new List<object?> { "", Tr.T("Итого", "Жыйынтыгы", "Total", "Toplam", "Jami"), "", "" };
        AddFour(totalLine, totals, withCost);
        if (hasMarks)
            totalLine.Add("");
        lines.Add(totalLine.ToArray());
        sheet.AddTable(columns, lines, totals: false);

        // ---- Разбивка прихода и расхода по видам (только если сервер её прислал)
        var parts = new List<object?[]>();
        var kindCost = withCost && rows.Any(r => r.Incoming.Concat(r.Outgoing).Any(k => k.Cost != 0)); // сумм по видам нет — колонку не рисуем
        foreach (var r in rows)
        {
            foreach (var k in r.Incoming)
                parts.Add(kindCost ? [r.Name, lIn, StockTurnoverLabels.Kind(k.Kind), k.Qty, k.Cost] : [r.Name, lIn, StockTurnoverLabels.Kind(k.Kind), k.Qty]);
            foreach (var k in r.Outgoing)
                parts.Add(kindCost ? [r.Name, lOut, StockTurnoverLabels.Kind(k.Kind), k.Qty, k.Cost] : [r.Name, lOut, StockTurnoverLabels.Kind(k.Kind), k.Qty]);
        }
        if (parts.Count > 0)
        {
            var detail = book.AddSheet(Tr.T("Разбивка", "Бөлүштүрүү", "Breakdown", "Döküm", "Taqsimot"),
                Tr.T("Приход и расход по видам операций", "Операциялардын түрү боюнча кириш жана чыгыш", "Incoming and outgoing by operation kind", "İşlem türüne göre giriş ve çıkış", "Operatsiya turlari bo'yicha kirim va chiqim"), period, landscape: true);
            var detailColumns = new List<XlColumn>
            {
                new(Tr.T("Товар", "Товар", "Product", "Ürün", "Mahsulot"), MaxWidth: 50),
                new(Tr.T("Движение", "Кыймыл", "Movement", "Hareket", "Harakat")),
                new(Tr.T("Вид операции", "Операциянын түрү", "Operation kind", "İşlem türü", "Operatsiya turi"), MaxWidth: 36),
                new(lQty, XlKind.Quantity),
            };
            if (kindCost)
                detailColumns.Add(new XlColumn(Sum(lCost), XlKind.Money));
            detail.AddTable(detailColumns, parts, totals: false);
        }
        book.Save();
    }
}
