using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>
/// Выгрузка аналитики продаж и склада в Excel (.xlsx) и Word (.docx) с графиками.
///
/// Формат пишется напрямую через DocumentFormat.OpenXml (лицензия MIT, библиотека Microsoft) —
/// без Excel и Word на компьютере: на кассе офиса обычно нет, а файл нужен.
///
/// Excel — рабочая книга: на каждом листе шапка отчёта, таблица с закреплённой шапкой,
/// автофильтром и строкой «Итого» (формулами), рядом — настоящие диаграммы Excel по этим же
/// ячейкам. Word — документ для чтения и печати: титульный блок, оглавление, разделы с
/// графиками-картинками (см. AnalyticsChartRenderer) и таблицами.
///
/// Подписи — на языке интерфейса (как и названия ABC-срезов, которые уже переводятся в
/// AnalyticsReportData): отчёт на смеси русского и кыргызского выглядел бы небрежно.
/// </summary>
[SupportedOSPlatform("windows")]
public static class AnalyticsExportService
{
    /// <summary>Сколько строк среза ABC попадает в Word: дальше таблица перестаёт читаться на
    /// бумаге, а полный список всегда есть в Excel-выгрузке.</summary>
    private const int WordAbcRows = 40;

    private static string ReportTitle => Tr.T("Аналитика продаж и склада", "Сатуу жана кампа аналитикасы", "Sales and stock analytics", "Satış ve stok analizi", "Savdo va ombor tahlili");

    /// <summary>Название отчёта для имени файла.</summary>
    public static string FileTitle => Tr.T("Аналитика продаж", "Сатуу аналитикасы", "Sales analytics", "Satış analizi", "Savdo tahlili");

    /// <summary>Готовое имя файла: «Аналитика продаж 01.09.2026-28.09.2026 Магазин.xlsx».</summary>
    public static string SuggestFileName(string report, DateTime from, DateTime to, string? shopName, string extension) =>
        ExportFileName.Build(report, ExportFileName.Period(from, to), shopName, extension);

    private static string Period(AnalyticsReportData d) =>
        (d.FromLocal.Date == d.ToLocal.Date
            ? ReportFormat.Date(d.FromLocal)
            : $"{ReportFormat.Date(d.FromLocal)} — {ReportFormat.Date(d.ToLocal)}")
        // 2026-12-23 (аудит владельца №3, п. 2): сервер не ответил — файл построен по истории ЭТОЙ кассы; пометка в шапке, а не «как будто полный».
        + (d.ServerFailed ? " · " + LocalOnlyNote : "");

    /// <summary>2026-12-23: пометка отчёта, построенного без сервера.</summary>
    public static string LocalOnlyNote => Tr.T("сервер не ответил — по истории этой кассы, НЕПОЛНО", "сервер жооп берген жок — ушул касанын тарыхы боюнча, ТОЛУК ЭМЕС",
        "the server did not respond — from this register's history, INCOMPLETE", "sunucu yanıt vermedi — bu kasanın geçmişine göre, EKSİK", "server javob bermadi — shu kassa tarixi bo'yicha, TO'LIQ EMAS");

    // ------------------------------------------------------------------ подписи

    private static string Currency => ReportLabels.Currency;
    private static string LRevenue => Tr.T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum");
    private static string LReceipts => Tr.T("Чеков", "Чектер", "Receipts", "Fiş sayısı", "Cheklar");
    private static string LAverage => Tr.T("Средний чек", "Орточо чек", "Average receipt", "Ortalama fiş", "O'rtacha chek");
    private static string LDiscounts => Tr.T("Скидки", "Арзандатуулар", "Discounts", "İndirimler", "Chegirmalar");

    /// <summary>2026-11-01 (В-03): «Скидки» с пометкой, если сумму с сервера дочитать не удалось (чеков слишком много) — цифра неполная.</summary>
    private static string LDiscountsFor(AnalyticsReportData data) => data.DiscountsIncomplete
        ? LDiscounts + " — " + Tr.T("данные неполные", "маалымат толук эмес", "data incomplete", "veriler eksik", "ma'lumotlar to'liq emas")
        : LDiscounts;
    private static string LBonuses => Tr.T("из них бонусами", "анын ичинен бонустар менен", "of which paid with bonuses", "bunun bonusla ödenen kısmı", "shundan bonuslar bilan");
    private static string LReturns => Tr.T("Возвраты", "Кайтаруулар", "Returns", "İadeler", "Qaytarishlar");
    private static string LWriteOffs => Tr.T("Списания", "Эсептен чыгаруулар", "Write-offs", "Zayiatlar", "Hisobdan chiqarishlar");
    private static string LExpenses => Tr.T("Расход", "Чыгым", "Expenses", "Giderler", "Xarajatlar");
    // 06.12.2026 (владелец: «оплата долга — наличными или безналом»): вместо одной строки «Оплата долгов» (сумма журнала этой кассы; у владельца — 0)
    // — наличные, безнал и всего отдельными строками (DebtRepaymentsReport: сервер, без него — «только эта касса» или «нет данных»).
    private static IReadOnlyList<(string Label, decimal? Value)> DebtLines(AnalyticsReportData data) =>
        (data.DebtRepayments ?? DebtRepaymentsReport.Local(data.FromLocal, data.ToLocal)).ExportLines();
    private static string LCatalogItems => Tr.T("Позиций в каталоге", "Каталогдогу позициялар", "Catalog items", "Katalogdaki ürünler", "Katalogdagi pozitsiyalar");
    private static string LStockValue => Tr.T("Склад по ценам продажи", "Кампа сатуу баасы менен", "Stock at selling prices", "Satış fiyatlarıyla stok", "Ombor sotish narxlarida");
    private static string LIndicator => Tr.T("Показатель", "Көрсөткүч", "Indicator", "Gösterge", "Ko'rsatkich");
    private static string LValue => Tr.T("Значение", "Мааниси", "Value", "Değer", "Qiymati");
    private static string LDate => Tr.T("Дата", "Күнү", "Date", "Tarih", "Sana");
    private static string LProduct => Tr.T("Товар", "Товар", "Product", "Ürün", "Mahsulot");
    private static string LQuantity => Tr.T("Количество", "Саны", "Quantity", "Miktar", "Miqdor");
    private static string LAmount => Tr.T("Сумма", "Сумма", "Amount", "Tutar", "Summa");
    private static string LGroup => Tr.T("Группа", "Топ", "Group", "Grup", "Guruh");
    private static string LName => Tr.T("Название", "Аталышы", "Name", "Ad", "Nomi");
    private static string LShare => Tr.T("Доля", "Үлүшү", "Share", "Pay", "Ulush");
    private static string LCumulative => Tr.T("Накопительно", "Топтолгон үлүш", "Cumulative", "Kümülatif", "Jamlangan");
    private static string LItems => Tr.T("Позиций", "Позициялар", "Items", "Kalem", "Pozitsiyalar");
    private static string LSlice => Tr.T("Срез", "Кесим", "Slice", "Kesit", "Kesim");
    private static string LUnit => Tr.T("Ед.", "Бирдик", "Unit", "Birim", "Birlik");
    private static string LStock => Tr.T("Остаток", "Калдык", "In stock", "Stok", "Qoldiq");
    private static string LPerDay => Tr.T("Продаж в день", "Күнүнө сатуу", "Sales per day", "Günlük satış", "Kunlik sotuv");
    private static string LDaysLeft => Tr.T("Хватит на, дн.", "Канча күнгө жетет", "Days left", "Kalan gün", "Necha kunga yetadi");
    private static string LItemsShort => Tr.T("поз.", "поз.", "items", "kalem", "poz.");

    private static string SheetSummary => Tr.T("Сводка", "Жыйынтык", "Summary", "Özet", "Xulosa");
    private static string SheetByDay => Tr.T("По дням", "Күндөр боюнча", "By day", "Günlere göre", "Kunlar bo'yicha");
    private static string SheetTop => Tr.T("Топ товаров", "Топ товарлар", "Top products", "En çok satanlar", "Top mahsulotlar");
    private static string SheetAbcSummary => Tr.T("ABC-сводка", "ABC жыйынтыгы", "ABC summary", "ABC özeti", "ABC xulosasi");
    private static string SheetStock => Tr.T("Склад", "Кампа", "Stock", "Stok", "Ombor");

    private static string TitleByDay => Tr.T("Выручка по дням", "Күндөр боюнча түшүм", "Revenue by day", "Günlük ciro", "Kunlik tushum");
    private static string TitleTop => Tr.T("Топ товаров по сумме", "Сумма боюнча топ товарлар", "Top products by amount", "Tutara göre en çok satanlar", "Summa bo'yicha top mahsulotlar");

    // 2026-10-28: «Топ товаров» показывает первые 20 строк, как раньше, но теперь подписано «первые 20 из N» (AnalyticsReportData.TopProductsTotal).
    private const int TopRows = 20;
    private static string TopOf(AnalyticsReportData d) => d.TopProductsTotal > TopRows
        ? Tr.T($" — первые {TopRows} из {d.TopProductsTotal}", $" — алгачкы {TopRows} / {d.TopProductsTotal}", $" — first {TopRows} of {d.TopProductsTotal}", $" — ilk {TopRows} / {d.TopProductsTotal}", $" — birinchi {TopRows} / {d.TopProductsTotal}")
        : "";
    private static string TitleStructure => Tr.T("Структура за период", "Мезгилдин түзүмү", "Period structure", "Dönem yapısı", "Davr tuzilmasi");
    private static string TitleAbcShare => Tr.T("Доля групп в выручке", "Түшүмдөгү топтордун үлүшү", "Group share of revenue", "Grupların ciro payı", "Guruhlarning tushumdagi ulushi");
    private static string TitleAbcSummary => Tr.T("ABC-анализ: сводка по группам", "ABC-анализ: топтор боюнча жыйынтык", "ABC analysis: group summary", "ABC analizi: grup özeti", "ABC tahlili: guruhlar bo'yicha xulosa");
    private static string TitleRestock => Tr.T("Что пора заказать", "Эмнени буйрутма кылуу керек", "What to reorder", "Sipariş edilmesi gerekenler", "Nimani buyurtma qilish kerak");
    // 2026-10-21: без слова «Парето» — те же названия, что у диаграмм на экране (AbcSectionView), простыми словами (пакет 2, п. 73, 86).
    private static string TitlePareto => Tr.T("Вклад каждого в итог", "Ар биринин жыйынтыкка салымы", "Each item's contribution", "Her birinin toplama katkısı", "Har birining jamiga hissasi");
    private static string TitleParetoColumns => Tr.T("Накопленная доля столбцами", "Топтолгон үлүш мамылар менен", "Cumulative share as bars", "Sütunlarla kümülatif pay", "To'plangan ulush ustunlarda");
    private static string TitleGroupShare => Tr.T("доля групп", "топтордун үлүшү", "group shares", "grup payları", "guruh ulushlari");

    private static string AbcExplanation => Tr.T(
        "Группа A даёт первые 80 % результата, B — следующие 15 %, C — оставшиеся 5 %. Срезы считаются независимо: товар из группы A по выручке легко оказывается в C по прибыли.",
        "A тобу натыйжанын алгачкы 80 %ын берет, B — кийинки 15 %ын, C — калган 5 %ын. Кесимдер өз-өзүнчө эсептелет: түшүм боюнча A тобундагы товар пайда боюнча оңой эле C тобуна түшүшү мүмкүн.",
        "Group A delivers the first 80 % of the result, B the next 15 %, C the remaining 5 %. Slices are calculated independently: a product in group A by revenue can easily be in group C by profit.",
        "A grubu sonucun ilk %80'ini, B sonraki %15'ini, C ise kalan %5'ini sağlar. Kesitler bağımsız hesaplanır: ciroda A grubundaki bir ürün kârda kolayca C grubunda olabilir.",
        "A guruhi natijaning dastlabki 80 % ini, B — keyingi 15 % ini, C — qolgan 5 % ini beradi. Kesimlar mustaqil hisoblanadi: tushum bo'yicha A guruhidagi mahsulot foyda bo'yicha osongina C guruhida bo'lishi mumkin.");

    private static string RestockNote => Tr.T(
        "Скорость продаж — с первой известной продажи. Красным — запаса меньше чем на 3 дня, жёлтым — меньше чем на неделю.",
        "Сатуу ылдамдыгы — биринчи белгилүү сатуудан баштап. Кызыл — запас 3 күнгө жетпейт, сары — бир жумага жетпейт.",
        "Sales rate is counted from the first known sale. Red — less than 3 days of stock left, yellow — less than a week.",
        "Satış hızı ilk bilinen satıştan itibaren hesaplanır. Kırmızı — 3 günden az stok, sarı — bir haftadan az.",
        "Sotuv tezligi birinchi ma'lum sotuvdan hisoblanadi. Qizil — zaxira 3 kundan kam, sariq — bir haftadan kam.");

    private static string TruncatedNote(int shown, int total) => Tr.T(
        $"Показаны первые {shown} позиций из {total}; полный список — в выгрузке Excel.",
        $"{total} позициянын алгачкы {shown}и көрсөтүлдү; толук тизме — Excel файлында.",
        $"Showing the first {shown} of {total} items; the full list is in the Excel export.",
        $"{total} kalemden ilk {shown} tanesi gösteriliyor; tam liste Excel dosyasında.",
        $"{total} ta pozitsiyadan dastlabki {shown} tasi ko'rsatildi; to'liq ro'yxat — Excel faylida.");

    /// <summary>Мера среза для заголовка колонки: «Выручка», «Прибыль», «Продано».</summary>
    private static string SliceMeasure(AnalyticsReportData.AbcSlice slice) => slice.Key switch
    {
        "profit" => Tr.T("Прибыль", "Пайда", "Profit", "Kâr", "Foyda"),
        "quantity" => Tr.T("Продано", "Сатылды", "Sold", "Satılan", "Sotildi"),
        // 2026-10-20, аудит программы владельца: у «Склада по стоимости остатка» столбец был «Выручка, сом».
        AnalyticsReportData.KeyStock => Tr.T("Стоимость остатка", "Калдыктын наркы", "Stock value", "Stok değeri", "Qoldiq qiymati"),
        _ => LRevenue,
    };

    /// <summary>Что лежит в строке среза: товар, категория или бренд.</summary>
    private static string SliceSubject(AnalyticsReportData.AbcSlice slice) => slice.Key switch
    {
        "category" => Tr.T("Категория", "Категория", "Category", "Kategori", "Kategoriya"),
        "brand" => Tr.T("Бренд", "Бренд", "Brand", "Marka", "Brend"),
        _ => LProduct,
    };

    private static string MeasureHeader(AnalyticsReportData.AbcSlice slice) =>
        ReportLabels.WithUnit(SliceMeasure(slice), slice.IsMoney ? Currency : slice.Unit);

    /// <summary>Подсветка остатка: меньше трёх дней — красным, меньше недели — жёлтым.</summary>
    private static ReportTone DaysTone(double daysLeft) =>
        daysLeft < 3 ? ReportTone.Bad : daysLeft < 7 ? ReportTone.Warn : ReportTone.None;

    private static ReportTone GroupTone(string group) => group switch
    {
        "A" => ReportTone.Good,
        "B" => ReportTone.Warn,
        _ => ReportTone.Info,
    };

    private static readonly string[] GroupColors =
    [
        ReportPalette.GroupChartColor("A"),
        ReportPalette.GroupChartColor("B"),
        ReportPalette.GroupChartColor("C"),
    ];

    // ------------------------------------------------------------------ Excel

    public static void ExportToExcel(string path, AnalyticsReportData data, string? shopName)
    {
        var meta = ReportMeta.Create(ReportTitle, shopName, Period(data));
        // 2026-10-21: расходы магазина с сервера — до открытия файла, чтобы долгий запрос не держал его (пакет 2, п. 91).
        var expenses = ShopExpenses(data);
        using var book = new ExcelWorkbookBuilder(path, meta);

        var summary = book.AddSheet(SheetSummary, ReportTitle);
        summary.AddKeyValues(
        [
            new XlKeyValue(ReportLabels.WithUnit(LRevenue, Currency), data.Revenue, XlKind.Money),
            new XlKeyValue(LReceipts, data.ReceiptCount, XlKind.Integer),
            new XlKeyValue(ReportLabels.WithUnit(LAverage, Currency), data.AverageReceipt, XlKind.Money),
            new XlKeyValue(ReportLabels.WithUnit(LDiscountsFor(data), Currency), data.Discounts, XlKind.Money),
            new XlKeyValue("      " + LBonuses, data.PointsRedeemed, XlKind.Money),
            new XlKeyValue(ReportLabels.WithUnit(LReturns, Currency), data.Returns, XlKind.Money),
            new XlKeyValue(ReportLabels.WithUnit(LWriteOffs, Currency), data.WriteOffs, XlKind.Money),
            new XlKeyValue(ReportLabels.WithUnit(expenses.Label, Currency), expenses.Value, XlKind.Money),
            // 2026-11-26: внесения в кассу — строкой рядом с расходом, когда они были (иначе в сводке виден только расход).
            .. expenses.DepositsValue > 0.005
                ? new[] { new XlKeyValue(ReportLabels.WithUnit(expenses.DepositsLabel, Currency), expenses.DepositsValue, XlKind.Money) }
                : Array.Empty<XlKeyValue>(),
            .. DebtLines(data).Select(l => l.Value is { } v
                ? new XlKeyValue(ReportLabels.WithUnit(l.Label, Currency), (double)v, XlKind.Money)
                : new XlKeyValue(l.Label, "—", XlKind.Text)),
            new XlKeyValue(LCatalogItems, data.StockPositions, XlKind.Integer),
            new XlKeyValue(ReportLabels.WithUnit(LStockValue, Currency), data.StockValue, XlKind.Money),
        ], LIndicator, LValue);

        var linked = new List<(string, XlSheet)>();

        // ---- По дням
        var byDaySheet = book.AddSheet(SheetByDay, TitleByDay);
        var periodTotal = data.ByDay.Sum(x => x.Revenue);
        var byDay = byDaySheet.AddTable(
        [
            new XlColumn(LDate, XlKind.Date),
            new XlColumn(ReportLabels.WithUnit(LRevenue, Currency), XlKind.Money, XlTotal.Sum),
            new XlColumn(ReportLabels.WithUnit(LShare, "%"), XlKind.Percent, XlTotal.Sum),
        ],
        data.ByDay.Select(d => new object?[] { d.Day, d.Revenue, Share(d.Revenue, periodTotal) }));
        byDaySheet.AddBarChart(TitleByDay, byDay, categoryColumn: 0, valueColumn: 1, maxPoints: 62, categoryFormat: "dd.mm");
        linked.Add((TitleByDay, byDaySheet));

        // ---- Топ товаров
        var topSheet = book.AddSheet(SheetTop, TitleTop + TopOf(data), landscape: true);
        var top = topSheet.AddTable(
        [
            new XlColumn(ReportLabels.Number, XlKind.Index),
            new XlColumn(LProduct, MaxWidth: 50),
            new XlColumn(LQuantity, XlKind.Quantity, XlTotal.Sum),
            new XlColumn(ReportLabels.WithUnit(LAmount, Currency), XlKind.Money, XlTotal.Sum),
        ],
        data.TopProducts.Take(TopRows).Select((p, i) => new object?[] { i + 1, p.Name, p.Quantity, p.Sum }));
        topSheet.AddBarChart(TitleTop, top, categoryColumn: 1, valueColumn: 3, maxPoints: 10, horizontal: true);
        linked.Add((TitleTop, topSheet));

        // ---- ABC: сводка по всем срезам (одна таблица — её можно фильтровать по срезу)
        var abcSlices = data.AbcSlices.Where(s => s.Rows.Count > 0).ToList();
        if (abcSlices.Count > 0)
        {
            var abcSheet = book.AddSheet(SheetAbcSummary, TitleAbcSummary, AbcExplanation, landscape: true);
            var summaryRows = abcSlices
                .SelectMany(slice => slice.Summary.Select(g => new object?[]
                {
                    slice.Title,
                    g.Group,
                    g.Count,
                    new XlCell((double)g.Sum, Kind: slice.IsMoney ? XlKind.Money : XlKind.Quantity), // 2026-12-24 (аудит владельца №12, п. 9): ABC в decimal, в таблицу — на краю
                    slice.IsMoney ? Currency : slice.Unit,
                    g.Share,
                }))
                .ToList();
            var abcSummary = abcSheet.AddTable(
            [
                new XlColumn(LSlice, MaxWidth: 36),
                new XlColumn(LGroup, XlKind.Group),
                new XlColumn(LItems, XlKind.Integer),
                new XlColumn(LValue, XlKind.Money),
                new XlColumn(LUnit),
                new XlColumn(ReportLabels.WithUnit(LShare, "%"), XlKind.Percent),
            ], summaryRows, totals: false);

            // Круговая — по первому срезу (выручка): его строки идут в таблице первыми.
            abcSheet.AddPieChart(TitleAbcShare, abcSummary, categoryColumn: 1, valueColumn: 3,
                points: abcSlices[0].Summary.Count, GroupColors);
            linked.Add((TitleAbcSummary, abcSheet));

            // ---- По листу на срез
            foreach (var slice in abcSlices)
            {
                var sheet = book.AddSheet("ABC " + slice.Title, "ABC: " + slice.Title, slice.Hint, landscape: true);
                var columns = new List<XlColumn>
                {
                    new(ReportLabels.Number, XlKind.Index),
                    new(LGroup, XlKind.Group),
                    new(SliceSubject(slice), MaxWidth: 50),
                };
                if (slice.IsMoney)
                    columns.Add(new XlColumn(LQuantity, XlKind.Quantity, XlTotal.Sum));
                columns.Add(new XlColumn(MeasureHeader(slice), slice.IsMoney ? XlKind.Money : XlKind.Quantity, XlTotal.Sum));
                columns.Add(new XlColumn(ReportLabels.WithUnit(LShare, "%"), XlKind.Percent, XlTotal.Sum));
                columns.Add(new XlColumn(ReportLabels.WithUnit(LCumulative, "%"), XlKind.Percent));

                var table = sheet.AddTable(columns, slice.Rows.Select((r, i) => slice.IsMoney
                    ? new object?[] { i + 1, r.Group, r.Name, r.Quantity, (double)r.Sum, r.Share, r.Cumulative }
                    : new object?[] { i + 1, r.Group, r.Name, (double)r.Sum, r.Share, r.Cumulative }));

                var shareColumn = columns.Count - 2;
                sheet.AddParetoChart(TitlePareto + ": " + slice.Title, table, categoryColumn: 2, shareColumn: shareColumn,
                    cumulativeColumn: shareColumn + 1, groupColumn: 1, maxPoints: 20);
                linked.Add(("ABC: " + slice.Title, sheet));
            }
        }

        // ---- 2026-10-22 (статьи изъятия): расходы по статьям — статьи отчёта NurCRM и изъятия из кассы смен по статьям.
        var expenseRows = ExpenseArticleRows(expenses);
        if (expenseRows.Count > 0)
        {
            var expenseSheet = book.AddSheet(SheetExpenseArticles, TitleExpenseArticles,
                expenses.Articles?.Any(a => a.IsCollection) == true ? CashArticles.CollectionNote : null);
            expenseSheet.AddTable(
            [
                new XlColumn(LSection, MaxWidth: 30),
                new XlColumn(LArticle, MaxWidth: 50),
                new XlColumn(LOperations, XlKind.Integer),
                new XlColumn(ReportLabels.WithUnit(LAmount, Currency), XlKind.Money),
            ],
            expenseRows.Select(r => new object?[] { r.Section, r.Title, r.Count, r.Amount }), totals: false);
            linked.Add((TitleExpenseArticles, expenseSheet));
        }

        // ---- Склад
        var stockSheet = book.AddSheet(SheetStock, TitleRestock, RestockNote);
        stockSheet.AddTable(
        [
            new XlColumn(ReportLabels.Number, XlKind.Index),
            new XlColumn(LProduct, MaxWidth: 50),
            new XlColumn(LStock, XlKind.Quantity),
            new XlColumn(LPerDay, XlKind.Decimal2),
            new XlColumn(LDaysLeft, XlKind.Days),
        ],
        data.Restock.Select((r, i) => new object?[]
        {
            i + 1, r.Name, r.Stock, r.DailyRate, new XlCell(r.DaysLeft, DaysTone(r.DaysLeft)),
        }), totals: false);
        linked.Add((TitleRestock, stockSheet));

        summary.AddHeading(ReportLabels.Contents);
        summary.AddLinks(linked);

        book.Save();
    }

    private static double Share(double value, double total) => total > 0 ? value / total * 100 : 0;

    // 2026-12-24 (аудит владельца №9, п. 2): доля дня от decimal-итога периода
    private static double Share(decimal value, decimal total) => total > 0m ? (double)(value / total * 100m) : 0;

    // 2026-10-21: «Расход» в Word/Excel — расходы магазина в NurCRM (GET api/main/analytics/pnl/: opex.total), как плитка
    // «Расходы» в «Аналитике» (FinanceWindow.ServerExpenses.cs) и «Прибыль и деньги». Раньше — изъятия из кассы ЭТОГО
    // компьютера (у программы владельца их нет — 0 при расходах магазина 1 055 071 за октябрь). Сервер не ответил — как
    // раньше, изъятия из кассы, и подпись об этом прямо в строке (пакет 2, п. 91).
    private static string LExpensesTillOnly => Tr.T(
        "Расход (NurCRM не ответил — только изъятия из кассы этого компьютера)",
        "Чыгым (NurCRM жооп берген жок — ушул компьютердин кассасынан алынганы гана)",
        "Expenses (NurCRM did not respond — only cash taken from this computer's till)",
        "Giderler (NurCRM yanıt vermedi — yalnızca bu bilgisayarın kasasından alınan para)",
        "Xarajatlar (NurCRM javob bermadi — faqat shu kompyuter kassasidan olingan pul)");

    /// <summary>2026-10-22 (статьи изъятия): расходы NurCRM по статьям отчёта pnl (opex) — зарплата, аренда, налоги, коммунальные, прочие.</summary>
    private sealed record ServerOpex(double Total, double Salaries, double Rent, double Taxes, double Utilities, double Other);

    /// <summary>Расход периода, подпись строки и (2026-10-22, статьи изъятия) разбивка: статьи NurCRM и изъятия из кассы по статьям.
    /// 2026-11-26: и внесения в кассу — по статьям с сервера (Deposits) или, если сервер не ответил, одной суммой по журналу этой кассы (DepositsValue).</summary>
    private sealed record ShopExpenseInfo(double Value, string Label, ServerOpex? Opex, IReadOnlyList<CashArticles.ArticleTotal>? Articles,
        IReadOnlyList<CashArticles.ArticleTotal>? Deposits, double DepositsValue, string DepositsLabel);

    /// <summary>Расход периода для отчёта и подпись строки. Вызывается из фонового потока выгрузки (Task.Run у всех окон).</summary>
    private static ShopExpenseInfo ShopExpenses(AnalyticsReportData data)
    {
        if (FetchServerExpenses(data.FromLocal, data.ToLocal) is { } server)
        {
            var deposits = FetchDrawerArticles(data.FromLocal, data.ToLocal, withdrawal: false);
            return new ShopExpenseInfo(server.Total, LExpenses, server, FetchDrawerArticles(data.FromLocal, data.ToLocal, withdrawal: true),
                deposits, deposits?.Sum(d => d.Amount) ?? (double)data.CashDeposits, deposits is null ? LCashDepositsTillOnly : LCashDeposits);
        }

        return new ShopExpenseInfo((double)data.Expenses, LExpensesTillOnly, null, null, null, (double)data.CashDeposits, LCashDepositsTillOnly); // 2026-12-24: итоги отчёта теперь decimal
    }

    // 2026-11-26 («внесение на аналитике исчезает»): внесения в кассу — рядом с расходом, не выручка и не расход.
    private static string LCashDeposits => Tr.T("Внесения в кассу", "Кассага салынган акча", "Cash put into the till", "Kasaya konan para", "Kassaga kiritilgan pul");
    private static string LCashDepositsTillOnly => Tr.T(
        "Внесения в кассу (только этой кассы)",
        "Кассага салынган акча (ушул касса гана)",
        "Cash put into the till (this till only)",
        "Kasaya konan para (yalnızca bu kasa)",
        "Kassaga kiritilgan pul (faqat shu kassa)");

    /// <summary>2026-10-22 (статьи изъятия): изъятия из кассы смен по статьям (тот же расчёт, что в «Прибыль и деньги»); 2026-11-26: и внесения (<paramref name="withdrawal"/> = false).</summary>
    private static IReadOnlyList<CashArticles.ArticleTotal>? FetchDrawerArticles(DateTime from, DateTime to, bool withdrawal)
    {
        try
        {
            if (NurMarketKassa.Services.Api.NurCrmReportsApi.ClientResolver?.Invoke() is not { AccessToken.Length: > 0 } api)
                return null;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            return Task.Run(() => withdrawal
                    ? CashArticles.WithdrawalsByArticleAsync(api, from, to, cts.Token)
                    : CashArticles.DepositsByArticleAsync(api, from, to, cts.Token))
                .GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Выгрузка аналитики: {(withdrawal ? "изъятия" : "внесения")} по статьям не получены: {ex.Message}", "WARNING");
            return null;
        }
    }

    /// <summary>Строки «Расходы по статьям»: статьи отчёта NurCRM (больше нуля) и изъятия из кассы по статьям.</summary>
    private static List<(string Section, string Title, int? Count, double Amount)> ExpenseArticleRows(ShopExpenseInfo info)
    {
        var rows = new List<(string Section, string Title, int? Count, double Amount)>();
        if (info.Opex is { } o)
        {
            var section = Tr.T("Расходы NurCRM", "NurCRM чыгымдары", "NurCRM expenses", "NurCRM giderleri", "NurCRM xarajatlari");
            foreach (var (title, value) in new[]
                     {
                         (Tr.T("Зарплата", "Эмгек акы", "Salaries", "Maaşlar", "Ish haqi"), o.Salaries),
                         (Tr.T("Аренда", "Ижара", "Rent", "Kira", "Ijara"), o.Rent),
                         (Tr.T("Налоги", "Салыктар", "Taxes", "Vergiler", "Soliqlar"), o.Taxes),
                         (Tr.T("Коммунальные", "Коммуналдык", "Utilities", "Faturalar", "Kommunal"), o.Utilities),
                         (Tr.T("Прочие расходы", "Башка чыгымдар", "Other expenses", "Diğer giderler", "Boshqa xarajatlar"), o.Other),
                     })
            {
                if (value > 0.004)
                    rows.Add((section, title, null, value));
            }
            rows.Add((section, Tr.T("Расходы всего", "Бардык чыгымдар", "Total expenses", "Toplam giderler", "Jami xarajatlar"), null, o.Total));
        }
        if (info.Articles is { Count: > 0 } articles)
        {
            var section = Tr.T("Изъятия из кассы", "Кассадан алынганы", "Cash taken from the till", "Kasadan çıkan", "Kassadan olingan");
            foreach (var a in articles)
                rows.Add((section, a.IsCollection ? a.Title + Tr.T(" — не расход", " — чыгым эмес", " — not an expense", " — gider değil", " — xarajat emas") : a.Title,
                    a.Count, a.Amount));
        }
        // 2026-11-26: внесения в кассу по статьям — отдельным разделом (не расход и не выручка), чтобы рядом с изъятием была и вторая половина.
        if (info.Deposits is { Count: > 0 } deposits)
        {
            var section = LCashDeposits;
            foreach (var d in deposits)
                rows.Add((section, d.Title, d.Count, d.Amount));
        }
        return rows;
    }

    private static string SheetExpenseArticles => Tr.T("Расходы по статьям", "Чыгымдар беренелер боюнча", "Expenses by category", "Kalemlere göre giderler", "Moddalar bo'yicha xarajat");
    private static string TitleExpenseArticles => SheetExpenseArticles;
    private static string LSection => Tr.T("Раздел", "Бөлүм", "Section", "Bölüm", "Bo'lim");
    private static string LArticle => Tr.T("Статья", "Берене", "Category", "Kalem", "Modda");
    private static string LOperations => Tr.T("Операций", "Операциялар", "Operations", "İşlem", "Amallar");

    private static ServerOpex? FetchServerExpenses(DateTime from, DateTime to)
    {
        try
        {
            if (NurMarketKassa.Services.Api.NurCrmReportsApi.ClientResolver?.Invoke() is not { AccessToken.Length: > 0 } api)
                return null;
            var query = new Dictionary<string, string>
            {
                ["date_from"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["date_to"] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            // Через Task.Run — без контекста синхронизации: ожидание здесь не может зависнуть.
            var d = Task.Run(() => PnlCache.GetAsync(api, query, cts.Token)) // 2026-12-23 (аудит владельца №6, п. 2): общий кэш pnl
                .GetAwaiter().GetResult();
            if (d.ValueKind != JsonValueKind.Object || !d.TryGetProperty("opex", out var opex) || opex.ValueKind != JsonValueKind.Object
                || !opex.TryGetProperty("total", out _))
                return null;
            double? Opex(string key)
            {
                if (!opex.TryGetProperty(key, out var v))
                    return null;
                var text = v.ValueKind switch
                {
                    JsonValueKind.Number => v.GetRawText(),
                    JsonValueKind.String => v.GetString(),
                    _ => null,
                };
                return double.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;
            }
            return Opex("total") is { } value
                ? new ServerOpex(value, Opex("salaries") ?? 0, Opex("rent") ?? 0, Opex("taxes") ?? 0, Opex("utilities") ?? 0, Opex("other") ?? 0)
                : null;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Выгрузка аналитики: расходы с сервера (pnl) не получены — в отчёте изъятия из кассы: {ex.Message}", "WARNING");
            return null;
        }
    }

    // ------------------------------------------------------------------- Word

    public static void ExportToWord(string path, AnalyticsReportData data, string? shopName)
    {
        var meta = ReportMeta.Create(ReportTitle, shopName, Period(data));
        // 2026-10-21: расходы магазина с сервера, а не изъятия из кассы этого ПК (пакет 2, п. 91).
        var expenses = ShopExpenses(data);
        using var doc = new WordReportBuilder(path, meta);

        doc.TitleBlock();
        doc.ContentsPlaceholder();
        doc.PageBreak();

        // 1. Итоги
        doc.Heading1("1. " + Tr.T("Итоги периода", "Мезгилдин жыйынтыгы", "Period summary", "Dönem özeti", "Davr yakunlari"));
        doc.Table(
            [new WColumn(LIndicator, 3), new WColumn(LValue, 1.4, Numeric: true)],
            [
                [ReportLabels.WithUnit(LRevenue, Currency), ReportFormat.Money(data.Revenue)],
                [LReceipts, ReportFormat.Integer(data.ReceiptCount)],
                [ReportLabels.WithUnit(LAverage, Currency), ReportFormat.Money(data.AverageReceipt)],
                [ReportLabels.WithUnit(LDiscountsFor(data), Currency), ReportFormat.Money(data.Discounts)],
                ["      " + LBonuses, ReportFormat.Money(data.PointsRedeemed)],
                [ReportLabels.WithUnit(LReturns, Currency), ReportFormat.Money(data.Returns)],
                [ReportLabels.WithUnit(LWriteOffs, Currency), ReportFormat.Money(data.WriteOffs)],
                [ReportLabels.WithUnit(expenses.Label, Currency), ReportFormat.Money(expenses.Value)],
                // 2026-11-26: внесения в кассу — строкой рядом с расходом, когда они были.
                .. expenses.DepositsValue > 0.005
                    ? new[] { new[] { ReportLabels.WithUnit(expenses.DepositsLabel, Currency), ReportFormat.Money(expenses.DepositsValue) } }
                    : Array.Empty<string[]>(),
                .. DebtLines(data).Select(l => l.Value is { } v
                    ? new[] { ReportLabels.WithUnit(l.Label, Currency), ReportFormat.Money((double)v) }
                    : new[] { l.Label, "—" }),
                [LCatalogItems, ReportFormat.Integer(data.StockPositions)],
                [ReportLabels.WithUnit(LStockValue, Currency), ReportFormat.Money(data.StockValue)],
            ]);

        // 2026-10-22 (статьи изъятия): расходы по статьям — статьи отчёта NurCRM и изъятия из кассы смен по статьям.
        var expenseRows = ExpenseArticleRows(expenses);
        if (expenseRows.Count > 0)
        {
            doc.Heading2(TitleExpenseArticles);
            doc.Table(
                [new WColumn(LSection, 1.6), new WColumn(LArticle, 3), new WColumn(LOperations, 1, Numeric: true), new WColumn(ReportLabels.WithUnit(LAmount, Currency), 1.4, Numeric: true)],
                expenseRows.Select(r => new[]
                {
                    r.Section, r.Title, r.Count is { } c ? ReportFormat.Integer(c) : "", ReportFormat.Money(r.Amount),
                }).ToList());
            if (expenses.Articles?.Any(a => a.IsCollection) == true)
                doc.Note(CashArticles.CollectionNote);
        }

        // Круговая строится только по тому, что реально было: нули в легенде только мешают.
        var structure = new List<(string, double)>
        {
            (LRevenue, (double)data.Revenue), // 2026-12-24 (аудит владельца №9): итоги — decimal, круговой диаграмме — double (только доли)
            (LDiscounts, (double)data.Discounts),
            (LReturns, (double)data.Returns),
            (LWriteOffs, (double)data.WriteOffs),
            (LExpenses, expenses.Value),
        }.Where(x => x.Item2 > 0.005).ToList();
        doc.Heading2(TitleStructure);
        // Пустой период — не пустая картинка на полстраницы, а одна строка «нет данных».
        if (structure.Count > 0)
            doc.TryChart(() => AnalyticsChartRenderer.RenderPie(TitleStructure, structure), TitleStructure);
        else
            doc.Note(ReportLabels.NoData);

        // 2. Динамика
        doc.Heading1("2. " + TitleByDay);
        if (data.ByDay.Count > 0)
        {
            doc.TryChart(() => AnalyticsChartRenderer.RenderBars(TitleByDay,
                data.ByDay.Select(d => (d.Day.ToString("dd.MM"), (double)d.Revenue)).ToList()), TitleByDay);
        }
        else
        {
            doc.Note(ReportLabels.NoData);
        }

        // 3. Топ товаров
        doc.Heading1("3. " + SheetTop + TopOf(data));
        if (data.TopProducts.Count > 0)
        {
            doc.TryChart(() => AnalyticsChartRenderer.RenderBars(TitleTop,
                data.TopProducts.Take(10).Select(p => (p.Name, (double)p.Sum)).ToList()), TitleTop);
        }
        doc.Table(
            [
                new WColumn(ReportLabels.Number, 0.5, Center: true),
                new WColumn(LProduct, 5.5),
                new WColumn(LQuantity, 1.4, Numeric: true),
                new WColumn(ReportLabels.WithUnit(LAmount, Currency), 1.8, Numeric: true),
            ],
            data.TopProducts.Take(TopRows).Select((p, i) => new[]
            {
                (i + 1).ToString(ReportFormat.Culture), p.Name, ReportFormat.Quantity(p.Quantity), ReportFormat.Money(p.Sum),
            }).ToList(),
            ["", ReportLabels.Total, ReportFormat.Quantity(data.TopProducts.Take(TopRows).Sum(p => p.Quantity)),
                ReportFormat.Money(data.TopProducts.Take(TopRows).Sum(p => p.Sum))]);

        // 4. ABC
        doc.Heading1("4. " + Tr.T("ABC-анализ", "ABC-анализ", "ABC analysis", "ABC analizi", "ABC tahlili"));
        doc.Paragraph(AbcExplanation);

        foreach (var slice in data.AbcSlices)
        {
            if (slice.Rows.Count == 0)
                continue;

            string Value(double v) => slice.IsMoney ? ReportFormat.Money(v) : ReportFormat.Quantity(v);

            doc.Heading2(slice.Title);
            doc.Note(slice.Hint);
            doc.Table(
                [
                    new WColumn(LGroup, 1, Center: true),
                    new WColumn(LItems, 1.2, Numeric: true),
                    new WColumn(MeasureHeader(slice), 2, Numeric: true),
                    new WColumn(ReportLabels.WithUnit(LShare, "%"), 1.2, Numeric: true),
                ],
                slice.Summary.Select(g => new[]
                {
                    g.Group, ReportFormat.Integer(g.Count), Value((double)g.Sum), ReportFormat.Percent(g.Share), // 2026-12-24 (аудит владельца №12, п. 9): ABC в decimal, в документ — на краю
                }).ToList(),
                [ReportLabels.Total, ReportFormat.Integer(slice.Summary.Sum(g => g.Count)), Value((double)slice.Summary.Sum(g => g.Sum)), ReportFormat.Percent(100)],
                (row, column) => column == 0 ? GroupTone(slice.Summary[row].Group) : ReportTone.None);

            var top = slice.Rows.Take(20).ToList();
            doc.TryChart(() => AnalyticsChartRenderer.RenderPie(
                $"ABC: {slice.Title} — {TitleGroupShare}",
                slice.Summary.Select(g => ($"{LGroup} {g.Group} ({g.Count} {LItemsShort})", (double)g.Sum)).ToList()), slice.Title);
            doc.TryChart(() => AnalyticsChartRenderer.RenderParetoClassic(
                $"{TitlePareto}: {slice.Title}",
                top.Select(r => (r.Name, r.Share, r.Cumulative, r.Group)).ToList()), TitlePareto + ": " + slice.Title);
            doc.TryChart(() => AnalyticsChartRenderer.RenderPareto(
                $"{TitleParetoColumns}: {slice.Title}",
                top.Select(r => (r.Name, (double)r.Sum, r.Cumulative)).ToList(),
                SliceMeasure(slice)), TitleParetoColumns + ": " + slice.Title);

            var rows = slice.Rows.Take(WordAbcRows).ToList();
            doc.Table(
                [
                    new WColumn(ReportLabels.Number, 0.5, Center: true),
                    new WColumn(LGroup, 0.8, Center: true),
                    new WColumn(SliceSubject(slice), 4.5),
                    new WColumn(MeasureHeader(slice), 1.7, Numeric: true),
                    new WColumn(ReportLabels.WithUnit(LShare, "%"), 1.1, Numeric: true),
                    new WColumn(ReportLabels.WithUnit(LCumulative, "%"), 1.4, Numeric: true),
                ],
                rows.Select((r, i) => new[]
                {
                    (i + 1).ToString(ReportFormat.Culture), r.Group, r.Name, Value((double)r.Sum),
                    ReportFormat.Percent(r.Share), ReportFormat.Percent(r.Cumulative),
                }).ToList(),
                tone: (row, column) => column == 1 ? GroupTone(rows[row].Group) : ReportTone.None);
            if (slice.Rows.Count > rows.Count)
                doc.Note(TruncatedNote(rows.Count, slice.Rows.Count));
        }

        // 5. Склад
        doc.Heading1("5. " + TitleRestock);
        doc.Note(RestockNote);
        doc.Table(
            [
                new WColumn(ReportLabels.Number, 0.5, Center: true),
                new WColumn(LProduct, 5),
                new WColumn(LStock, 1.3, Numeric: true),
                new WColumn(LPerDay, 1.4, Numeric: true),
                new WColumn(LDaysLeft, 1.4, Numeric: true),
            ],
            data.Restock.Select((r, i) => new[]
            {
                (i + 1).ToString(ReportFormat.Culture), r.Name, ReportFormat.Quantity(r.Stock),
                r.DailyRate.ToString("#,##0.00", ReportFormat.Culture), ReportFormat.Days(r.DaysLeft),
            }).ToList(),
            tone: (row, column) => column == 4 ? DaysTone(data.Restock[row].DaysLeft) : ReportTone.None);

        doc.Save();
    }
}
