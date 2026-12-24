using System.Runtime.Versioning;

namespace NurMarketKassa.Services;

/// <summary>2026-10-22 (аналитика по категориям): выгрузка вкладки «По категориям» в Excel и Word теми же построителями, что
/// <see cref="AnalyticsExportService"/> (раздел «по категориям»). Цифры — те, что на экране (<see cref="CategoryAnalyticsData"/>):
/// отчёт не пересчитывается заново, поэтому файл и экран не разойдутся.</summary>
[SupportedOSPlatform("windows")]
public static class CategoryAnalyticsExport
{
    public static string FileTitle => Tr.T("Аналитика по категориям", "Категориялар боюнча аналитика", "Category analytics", "Kategori analizi", "Kategoriyalar tahlili");

    private static string Cur => ReportLabels.Currency;
    private static string L(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static string Period(CategoryAnalyticsData d) => $"{ReportFormat.Date(d.From)} — {ReportFormat.Date(d.To)}";

    private static string Subject(CategoryAnalyticsData d) =>
        d.SelectedIds.Count == 0 ? L("Все категории", "Бардык категориялар", "All categories", "Tüm kategoriler", "Barcha kategoriyalar") : d.SelectionTitle;

    private static string Delta(double cur, double prev) =>
        prev <= 0 ? "" : $"{(cur >= prev ? "▲" : "▼")} {Math.Abs((cur - prev) / prev * 100):0.#} %";

    /// <summary>2026-12-24 (аудит владельца №12, п. 1): продано — шт. или кг; разделить нельзя — пусто (в Excel) / «—» (в Word).</summary>
    private static object? SoldCell(CategoryAnalyticsData.SoldSplit s, bool kg) => s.Known ? (double)(kg ? s.Kg : s.Pieces) : null;

    private static string SoldText(CategoryAnalyticsData.SoldSplit s, bool kg) => s.Known ? ReportFormat.Quantity((double)(kg ? s.Kg : s.Pieces)) : "—";

    /// <summary>2026-12-24 (аудит владельца №13, п. 3): прочие единицы (л, м, м², м³) — отдельной строкой на каждую: «Продано, л». Единицы из обоих периодов.</summary>
    private static IEnumerable<(string Label, decimal? Now, decimal? Before)> OtherSold(CategoryAnalyticsData d) =>
        !d.Sold.Known ? [] : (d.Sold.Other ?? []).Concat(d.SoldPrevious.Other ?? []).Select(o => o.Unit).Distinct().Select(u =>
            (L("Продано, ", "Сатылды, ", "Sold, ", "Satılan, ", "Sotildi, ") + UnitCatalog.Display(u),
             (decimal?)(d.Sold.Other?.FirstOrDefault(o => o.Unit == u)?.Qty ?? 0m),
             d.SoldPrevious.Known ? d.SoldPrevious.Other?.FirstOrDefault(o => o.Unit == u)?.Qty ?? 0m : (decimal?)null));

    private static string SoldDelta(CategoryAnalyticsData d, bool kg) =>
        d.Sold.Known && d.SoldPrevious.Known ? Delta((double)(kg ? d.Sold.Kg : d.Sold.Pieces), (double)(kg ? d.SoldPrevious.Kg : d.SoldPrevious.Pieces)) : "";

    // 2026-12-22 (аудит): без служебных слов «cogs/cost» в пометке
    // 2026-12-23 (аудит владельца №4, п. 1): деньги из ABC/отчёта прибылей (с долгом) — без ложного «только оплаченные»; источники штук и чеков — MixedBasisNote
    private static string Hint(CategoryAnalyticsData d) => d.Current.MixedBasis ? L(
        "Себестоимость — закупка, записанная в строке каждого чека (партии), а не текущая закупка карточки. Расходы по категориям сервер не отдаёт: общие расходы магазина показаны отдельно, а их доля — только пропорционально выручке (оценка). " + d.MixedBasisNote(),
        "Өздүк баа — ар бир чектин сабында жазылган сатып алуу (партиялар), карточканын азыркы сатып алуу баасы эмес. Чыгымдарды категория боюнча сервер бербейт: дүкөндүн жалпы чыгымдары өзүнчө, алардын үлүшү — түшүмгө пропорционалдуу гана (баалоо). " + d.MixedBasisNote(),
        "Cost is the purchase recorded in each receipt line (batches), not the card's current purchase price. The server does not give expenses by category: shop-wide expenses are shown separately and their share is only proportional to revenue (an estimate). " + d.MixedBasisNote(),
        "Maliyet her fiş satırına yazılan alıştır (partiler), kartın güncel alış fiyatı değil. Sunucu giderleri kategoriye göre vermiyor: mağaza genel giderleri ayrı gösterilir, payı yalnızca ciroya orantılıdır (tahmin). " + d.MixedBasisNote(),
        "Tannarx — har bir chek qatoriga yozilgan xarid (partiyalar), kartochkaning joriy xarid narxi emas. Server xarajatlarni kategoriya bo'yicha bermaydi: do'konning umumiy xarajatlari alohida, ulushi esa faqat tushumga mos (baho). " + d.MixedBasisNote())
        : !d.Current.CostApprox ? L(
        "Себестоимость — по данным сервера за период (себестоимость каждого чека), а не по текущей закупке карточки. Расходы по категориям сервер не отдаёт: общие расходы магазина показаны отдельно, а их доля — только пропорционально выручке (оценка). Выручка — только оплаченные чеки (без продаж в долг).",
        "Өздүк баа — мезгил үчүн сервердин берилиштери боюнча (ар бир чектин өздүк наркы), карточканын азыркы сатып алуу баасы боюнча эмес. Чыгымдарды категория боюнча сервер бербейт: дүкөндүн жалпы чыгымдары өзүнчө, алардын үлүшү — түшүмгө пропорционалдуу гана (баалоо). Түшүм — төлөнгөн чектер гана (карызга сатуусуз).",
        "Cost comes from the server for the period (the cost of each receipt), not from the card's current purchase price. The server does not give expenses by category: shop-wide expenses are shown separately and their share is only proportional to revenue (an estimate). Revenue is paid receipts only (no sales on credit).",
        "Maliyet dönem için sunucudan gelir (her fişin maliyeti), kartın güncel alış fiyatından değil. Sunucu giderleri kategoriye göre vermiyor: mağaza genel giderleri ayrı gösterilir, payı yalnızca ciroya orantılıdır (tahmin). Ciro yalnızca ödenmiş fişlerdir (veresiye satışlar hariç).",
        "Tannarx davr uchun serverdan olinadi (har bir chekning tannarxi), kartochkaning joriy xarid narxidan emas. Server xarajatlarni kategoriya bo'yicha bermaydi: do'konning umumiy xarajatlari alohida, ulushi esa faqat tushumga mos (baho). Tushum — faqat to'langan cheklar (qarzga sotuvlarsiz).")
        : L(
        "≈ Себестоимость = проданное количество × закупочная цена из карточки товара на сегодня. Расходы по категориям сервер не отдаёт: общие расходы магазина показаны отдельно, а их доля — только пропорционально выручке (оценка). Приход, возвраты, списания и перемещения по категории сервер пока не отдаёт.",
        "Өздүк баа = сатылган саны × товар карточкасындагы бүгүнкү сатып алуу баасы. Чыгымдарды категория боюнча сервер бербейт: дүкөндүн жалпы чыгымдары өзүнчө, алардын үлүшү — түшүмгө пропорционалдуу гана (баалоо). Киреше, кайтаруулар, эсептен чыгаруулар жана жылдырууларды сервер азырынча бербейт.",
        "Cost = sold quantity × the product card's purchase price today. The server does not give expenses by category: shop-wide expenses are shown separately and their share is only proportional to revenue (an estimate). Receipts, returns, write-offs and transfers by category are not provided by the server yet.",
        "Maliyet = satılan miktar × ürün kartındaki bugünkü alış fiyatı. Sunucu giderleri kategoriye göre vermiyor: mağaza genel giderleri ayrı gösterilir, payı yalnızca ciroya orantılıdır (tahmin). Kategoriye göre giriş, iade, zayiat ve transferler henüz sunucudan gelmiyor.",
        "Tannarx = sotilgan miqdor × mahsulot kartochkasidagi bugungi xarid narxi. Server xarajatlarni kategoriya bo'yicha bermaydi: do'konning umumiy xarajatlari alohida, ulushi esa faqat tushumga mos (baho). Kategoriya bo'yicha kirim, qaytarish, hisobdan chiqarish va ko'chirishni server hozircha bermaydi.");

    /// <summary>2026-12-20: « ≈» к подписи, когда себестоимость хоть частично по ТЕКУЩЕЙ закупке карточки, а не по cost/cogs сервера.</summary>
    // 2026-12-22 (повторный аудит 22.12, п. 1): « ≈» и при неполной себестоимости (прибыль — только по товарам с известной себестоимостью, как на экране)
    private static string Approx(CategoryAnalyticsData.Totals t) => t.CostApprox || !t.CostComplete ? " ≈" : "";

    /// <summary>2026-12-22: строка «себестоимость известна у N % выручки» — та же пометка, что на экране; полная — пусто.</summary>
    private static string Coverage(CategoryAnalyticsData.Totals t) => t.CostShown && !t.CostComplete
        ? L($"Себестоимость известна у {t.CostCoverage * 100:0.#} % выручки — прибыль и маржа только по этим товарам.", $"Өздүк нарк түшүмдүн {t.CostCoverage * 100:0.#} % үчүн белгилүү — пайда жана маржа ушул товарлар боюнча гана.",
            $"Cost is known for {t.CostCoverage * 100:0.#} % of revenue — profit and margin cover only those products.", $"Maliyet cironun %{t.CostCoverage * 100:0.#} kadarı için biliniyor — kâr ve marj yalnızca bu ürünlerle.",
            $"Tannarx tushumning {t.CostCoverage * 100:0.#} % qismi uchun ma'lum — foyda va marja faqat shu mahsulotlar bo'yicha.")
        : "";

    /// <summary>2026-12-22: сумма для таблицы сравнения — себестоимость/прибыль, если её показывают; иначе пусто (на экране «—»).</summary>
    private static object? Shown(CategoryAnalyticsData.Totals t, decimal v) => t.CostShown ? (double)v : null;

    private static List<(string Label, double Value, XlKind Kind)> Indicators(CategoryAnalyticsData d)
    {
        var c = d.Current;
        var known = c.CostShown;
        var list = new List<(string, double, XlKind)>
        {
            (ReportLabels.WithUnit(L("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), Cur), (double)c.Revenue, XlKind.Money), // 2026-12-21: деньги отчёта — decimal, в таблицу выгрузки — на краю
        };
        if (known)
        {
            list.Add((ReportLabels.WithUnit(L("Себестоимость", "Өздүк баа", "Cost of goods", "Maliyet", "Tannarx") + Approx(c), Cur), (double)c.Cost, XlKind.Money));
            list.Add((ReportLabels.WithUnit(L("Валовая прибыль", "Дүң пайда", "Gross profit", "Brüt kâr", "Yalpi foyda") + Approx(c), Cur), (double)c.Gross, XlKind.Money));
            list.Add((L("Маржа, %", "Маржа, %", "Margin, %", "Marj, %", "Marja, %") + Approx(c), c.MarginPct, XlKind.Decimal2));
            list.Add((L("Наценка, %", "Үстөк, %", "Markup, %", "Kâr (maliyete göre), %", "Ustama, %") + Approx(c), c.MarkupPct, XlKind.Decimal2));
        }
        // 2026-12-24 (аудит владельца №12, п. 1): продано — шт. и кг раздельно; разделить нельзя — строки нет (на экране «—»)
        if (d.Sold.Known)
        {
            list.Add((L("Продано, шт.", "Сатылды, даана", "Units sold", "Satılan adet", "Sotildi, dona"), (double)d.Sold.Pieces, XlKind.Quantity));
            if (d.Sold.Kg != 0)
                list.Add((L("Продано, кг", "Сатылды, кг", "Sold, kg", "Satılan, kg", "Sotildi, kg"), (double)d.Sold.Kg, XlKind.Quantity));
            foreach (var other in d.Sold.Other ?? []) // 2026-12-24 (аудит владельца №13, п. 3): литры, метры — своей строкой, не в «шт.»
                list.Add((L("Продано, ", "Сатылды, ", "Sold, ", "Satılan, ", "Sotildi, ") + UnitCatalog.Display(other.Unit), (double)other.Qty, XlKind.Quantity));
        }
        list.Add((L("Чеков с этими товарами", "Бул товарлар менен чектер", "Receipts with these goods", "Bu ürünlerle fişler", "Bu mahsulotlar bilan cheklar") + (d.ReceiptsMayRepeat ? " ≈" : ""), c.Receipts, XlKind.Integer)); // 2026-12-23: чек с товарами разных категорий — в каждой
        if (c.AvgReceipt is { } avg) // 2026-12-23 (аудит владельца №4, п. 1): выручка и чеки из разных наборов — строки нет (на экране «—»)
            list.Add((ReportLabels.WithUnit(L("Средний чек", "Орточо чек", "Average receipt", "Ortalama fiş", "O'rtacha chek"), Cur), (double)avg, XlKind.Money));
        list.Add((L("Доля в выручке компании, %", "Компаниянын түшүмүндөгү үлүшү, %", "Share of company revenue, %", "Şirket cirosundaki pay, %", "Kompaniya tushumidagi ulushi, %"), d.SharePct, XlKind.Decimal2));
        if (known && d.Company.CostShown)
            list.Add((L("Маржа всей компании (та же оценка), %", "Бүт компаниянын маржасы (ошол баа), %", "Whole company margin (same estimate), %", "Tüm şirket marjı (aynı tahmin), %", "Butun kompaniya marjasi (shu baho), %"), d.Company.MarginPct, XlKind.Decimal2));
        if (d.Opex is { } o)
        {
            list.Add((ReportLabels.WithUnit(L("Общие расходы магазина (не относятся к категории)", "Дүкөндүн жалпы чыгымдары (категорияга таандык эмес)", "Shop-wide expenses (not tied to the category)", "Mağaza genel giderleri (kategoriye ait değil)", "Do'konning umumiy xarajatlari (kategoriyaga tegishli emas)"), Cur), (double)o, XlKind.Money));
            if (known && d.AllocatedOpex is { } a && d.NetAfterOpex is { } n)
            {
                list.Add((ReportLabels.WithUnit(L("Доля расходов пропорционально выручке (оценка)", "Чыгымдардын түшүмгө пропорционалдуу үлүшү (баалоо)", "Expense share proportional to revenue (estimate)", "Ciroya orantılı gider payı (tahmin)", "Tushumga mos xarajat ulushi (baho)"), Cur), (double)a, XlKind.Money));
                list.Add((ReportLabels.WithUnit(L("Чистая прибыль категории после доли расходов (оценка)", "Үлүштөн кийинки категориянын таза пайдасы (баалоо)", "Category net profit after the share (estimate)", "Pay sonrası kategori net kârı (tahmin)", "Ulushdan keyingi kategoriya sof foydasi (baho)"), Cur), (double)n, XlKind.Money));
            }
        }
        if (d.StockKnown)
        {
            // 2026-12-24 (аудит владельца №11, п. 3): штуки и килограммы раздельно, как на экране; разделить нельзя — строк нет
            if (d.StockSplitKnown)
            {
                list.Add((L("Остаток сейчас, шт.", "Азыр калдык, даана", "In stock now, units", "Şu an stok, adet", "Hozir qoldiq, dona"), (double)d.StockPieces, XlKind.Quantity));
                if (d.StockKg != 0)
                    list.Add((L("Остаток сейчас, кг", "Азыр калдык, кг", "In stock now, kg", "Şu an stok, kg", "Hozir qoldiq, kg"), (double)d.StockKg, XlKind.Quantity));
            }
            if (d.StockCostKnown) // 2026-12-22: без права на закупку — строки нет (на экране «—»)
                list.Add((ReportLabels.WithUnit(L("Остаток по закупочной цене", "Калдык сатып алуу баасы боюнча", "Stock at purchase price", "Alış fiyatıyla stok", "Qoldiq xarid narxida"), Cur), (double)d.StockCost, XlKind.Money));
            if (d.Turnover is { } t)
                list.Add((L("Оборачиваемость, раз за период", "Айлануу, мезгилде жолу", "Turnover, times per period", "Devir hızı, dönemde kez", "Aylanish, davrda marta"), t, XlKind.Decimal2));
            if (d.DaysOfStock is { } ds)
                list.Add((L("Запаса хватит, дней", "Запас канча күнгө жетет", "Days of stock", "Stok kaç gün yeter", "Zaxira necha kunga yetadi"), ds, XlKind.Days));
        }
        return list;
    }

    public static void ExportToExcel(string path, CategoryAnalyticsData d, string? shopName)
    {
        var meta = ReportMeta.Create(FileTitle, shopName, Period(d));
        using var book = new ExcelWorkbookBuilder(path, meta);

        var sum = book.AddSheet(L("Сводка", "Жыйынтык", "Summary", "Özet", "Xulosa"), FileTitle + ": " + Subject(d), (Hint(d) + " " + Coverage(d.Current) + " " + string.Join(" ", d.ReconcileLines())).Trim()); // 2026-12-23: источник «Всех категорий» и сверка с отчётом сервера
        var p = d.Previous;
        sum.AddKeyValues(Indicators(d).Select(i => new XlKeyValue(i.Label, i.Value, i.Kind)).ToList(),
            L("Показатель", "Көрсөткүч", "Indicator", "Gösterge", "Ko'rsatkich"), L("Значение", "Мааниси", "Value", "Değer", "Qiymati"));

        var cmpSheet = book.AddSheet(L("К прошлому периоду", "Мурунку мезгилге", "Vs previous period", "Önceki dönem", "Oldingi davr"),
            L("Сравнение с прошлым периодом", "Мурунку мезгил менен салыштыруу", "Comparison with the previous period", "Önceki dönemle karşılaştırma", "Oldingi davr bilan solishtirish"),
            $"{ReportFormat.Date(d.PrevFrom)} — {ReportFormat.Date(d.PrevTo)}");
        cmpSheet.AddTable(
        [
            new XlColumn(L("Показатель", "Көрсөткүч", "Indicator", "Gösterge", "Ko'rsatkich")),
            new XlColumn(L("Сейчас", "Азыр", "Now", "Şimdi", "Hozir"), XlKind.Money),
            new XlColumn(L("Прошлый период", "Мурунку мезгил", "Previous", "Önceki", "Oldingi"), XlKind.Money),
            new XlColumn(L("Изменение", "Өзгөрүү", "Change", "Değişim", "O'zgarish")),
        ],
        new[]
        {
            new object?[] { L("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), (double)d.Current.Revenue, (double)p.Revenue, Delta((double)d.Current.Revenue, (double)p.Revenue) },
            // 2026-12-22 (повторный аудит 22.12, п. 1): себестоимость и прибыль — только там, где они показаны на экране (иначе пусто), с « ≈» при неполной себестоимости
            new object?[] { L("Себестоимость", "Өздүк баа", "Cost of goods", "Maliyet", "Tannarx") + Approx(d.Current), Shown(d.Current, d.Current.Cost), Shown(p, p.Cost), d.Current.CostShown && p.CostShown ? Delta((double)d.Current.Cost, (double)p.Cost) : "" },
            new object?[] { L("Валовая прибыль", "Дүң пайда", "Gross profit", "Brüt kâr", "Yalpi foyda") + Approx(d.Current), Shown(d.Current, d.Current.Gross), Shown(p, p.Gross), d.Current.CostShown && p.CostShown ? Delta((double)d.Current.Gross, (double)p.Gross) : "" },
            // 2026-12-24 (аудит владельца №12, п. 1): шт. и кг раздельно
            new object?[] { L("Продано, шт.", "Сатылды, даана", "Units sold", "Satılan adet", "Sotildi, dona"), SoldCell(d.Sold, kg: false), SoldCell(d.SoldPrevious, kg: false), SoldDelta(d, kg: false) },
            new object?[] { L("Продано, кг", "Сатылды, кг", "Sold, kg", "Satılan, kg", "Sotildi, kg"), SoldCell(d.Sold, kg: true), SoldCell(d.SoldPrevious, kg: true), SoldDelta(d, kg: true) },
        }.Concat(OtherSold(d).Select(o => new object?[] { o.Label, (double?)o.Now, (double?)o.Before, // 2026-12-24 (аудит №13, п. 3): прочие единицы
            o.Now is { } n && o.Before is { } b ? Delta((double)n, (double)b) : "" })).ToArray(), totals: false);

        var topSheet = book.AddSheet(L("Топ товаров", "Топ товарлар", "Top products", "En çok satanlar", "Top mahsulotlar"),
            L("Топ-10 товаров категории по выручке", "Категориянын түшүм боюнча топ-10 товары", "Top 10 products of the category by revenue", "Kategorinin ciroya göre en iyi 10 ürünü", "Kategoriyaning tushum bo'yicha top-10 mahsuloti"), landscape: true);
        var top = topSheet.AddTable(
        [
            new XlColumn(ReportLabels.Number, XlKind.Index),
            new XlColumn(L("Товар", "Товар", "Product", "Ürün", "Mahsulot"), MaxWidth: 50),
            new XlColumn(L("Количество", "Саны", "Quantity", "Miktar", "Miqdor"), XlKind.Quantity, XlTotal.Sum),
            new XlColumn(ReportLabels.WithUnit(L("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), Cur), XlKind.Money, XlTotal.Sum),
            new XlColumn(L("Маржа, %", "Маржа, %", "Margin, %", "Marj, %", "Marja, %"), XlKind.Decimal2),
        ],
        d.Top.Select((t, i) => new object?[] { i + 1, t.Name, t.Qty, (double)t.Revenue, t.HasCost && t.Revenue > 0 ? (double)((t.Revenue - t.Cost) / t.Revenue * 100m) : null }));
        if (d.Top.Count > 0)
            topSheet.AddBarChart(L("Топ-10 товаров", "Топ-10 товар", "Top 10 products", "En iyi 10 ürün", "Top-10 mahsulot"), top, categoryColumn: 1, valueColumn: 3, maxPoints: 10, horizontal: true);

        if (d.StockKnown)
        {
            var outSheet = book.AddSheet(L("Не продавались", "Сатылган жок", "Not sold", "Satılmayanlar", "Sotilmaganlar"),
                L("Есть остаток, но не продавались за период", "Калдыгы бар, бирок мезгилде сатылган эмес", "In stock but not sold in the period", "Stokta var ama dönemde satılmadı", "Qoldig'i bor, lekin davrda sotilmagan") + $" ({d.NotSoldTotal})");
            outSheet.AddTable(
            [
                new XlColumn(L("Товар", "Товар", "Product", "Ürün", "Mahsulot"), MaxWidth: 50),
                new XlColumn(L("Остаток", "Калдык", "In stock", "Stok", "Qoldiq"), XlKind.Quantity),
            ],
            d.NotSold.Select(n => new object?[] { n.Name, n.Qty }), totals: false);
        }

        book.Save();
    }

    public static void ExportToWord(string path, CategoryAnalyticsData d, string? shopName)
    {
        var meta = ReportMeta.Create(FileTitle, shopName, Period(d));
        using var doc = new WordReportBuilder(path, meta);
        doc.TitleBlock([(L("Категория", "Категория", "Category", "Kategori", "Kategoriya"), Subject(d))]);
        doc.Note((Hint(d) + " " + Coverage(d.Current) + " " + string.Join(" ", d.ReconcileLines())).Trim()); // 2026-12-23: как в окне

        doc.Heading1("1. " + L("Итоги по категории", "Категория боюнча жыйынтык", "Category summary", "Kategori özeti", "Kategoriya xulosasi"));
        doc.Table(
            [new WColumn(L("Показатель", "Көрсөткүч", "Indicator", "Gösterge", "Ko'rsatkich"), 3), new WColumn(L("Значение", "Мааниси", "Value", "Değer", "Qiymati"), 1.4, Numeric: true)],
            Indicators(d).Select(i => new[]
            {
                i.Label,
                i.Kind switch
                {
                    XlKind.Money => ReportFormat.Money(i.Value),
                    XlKind.Integer => ReportFormat.Integer(i.Value),
                    XlKind.Quantity => ReportFormat.Quantity(i.Value),
                    XlKind.Days => ReportFormat.Days(i.Value),
                    _ => i.Value.ToString("0.##", ReportFormat.Culture),
                },
            }).ToList());

        doc.Heading1("2. " + L("К прошлому периоду", "Мурунку мезгилге карата", "Versus the previous period", "Önceki döneme göre", "Oldingi davrga nisbatan"));
        var p = d.Previous;
        doc.Table(
            [new WColumn(L("Показатель", "Көрсөткүч", "Indicator", "Gösterge", "Ko'rsatkich"), 2.4), new WColumn(L("Сейчас", "Азыр", "Now", "Şimdi", "Hozir"), 1.4, Numeric: true),
             new WColumn(L("Прошлый период", "Мурунку мезгил", "Previous", "Önceki", "Oldingi"), 1.4, Numeric: true), new WColumn(L("Изменение", "Өзгөрүү", "Change", "Değişim", "O'zgarish"), 1.2, Numeric: true)],
            [
                [L("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), ReportFormat.Money((double)d.Current.Revenue), ReportFormat.Money((double)p.Revenue), Delta((double)d.Current.Revenue, (double)p.Revenue)],
                [L("Валовая прибыль", "Дүң пайда", "Gross profit", "Brüt kâr", "Yalpi foyda") + Approx(d.Current), d.Current.CostShown ? ReportFormat.Money((double)d.Current.Gross) : "—", p.CostShown ? ReportFormat.Money((double)p.Gross) : "—", d.Current.CostShown && p.CostShown ? Delta((double)d.Current.Gross, (double)p.Gross) : ""],
                // 2026-12-24 (аудит владельца №12, п. 1): шт. и кг раздельно
                [L("Продано, шт.", "Сатылды, даана", "Units sold", "Satılan adet", "Sotildi, dona"), SoldText(d.Sold, kg: false), SoldText(d.SoldPrevious, kg: false), SoldDelta(d, kg: false)],
                [L("Продано, кг", "Сатылды, кг", "Sold, kg", "Satılan, kg", "Sotildi, kg"), SoldText(d.Sold, kg: true), SoldText(d.SoldPrevious, kg: true), SoldDelta(d, kg: true)],
                // 2026-12-24 (аудит владельца №13, п. 3): литры, метры — своими строками
                .. OtherSold(d).Select(o => new[] { o.Label, o.Now is { } n ? ReportFormat.Quantity((double)n) : "—", o.Before is { } b ? ReportFormat.Quantity((double)b) : "—",
                    o.Now is { } n2 && o.Before is { } b2 ? Delta((double)n2, (double)b2) : "" }),
            ]);

        doc.Heading1("3. " + L("Топ-10 товаров по выручке", "Түшүм боюнча топ-10 товар", "Top 10 products by revenue", "Ciroya göre en iyi 10 ürün", "Tushum bo'yicha top-10 mahsulot"));
        if (d.Top.Count > 0)
        {
            // 2026-11-06 (В13, заметка В4 АЛ-1): график рисует System.Drawing — на Linux/Android его нет; TryChart пропускает график, а не роняет выгрузку.
            doc.TryChart(() => AnalyticsChartRenderer.RenderBars(L("Топ-10 товаров", "Топ-10 товар", "Top 10 products", "En iyi 10 ürün", "Top-10 mahsulot"),
                d.Top.Select(t => (t.Name, (double)t.Revenue)).ToList()), L("Топ-10 товаров", "Топ-10 товар", "Top 10 products", "En iyi 10 ürün", "Top-10 mahsulot"));
            doc.Table(
                [new WColumn(L("Товар", "Товар", "Product", "Ürün", "Mahsulot"), 3), new WColumn(L("Кол-во", "Саны", "Qty", "Adet", "Soni"), 1, Numeric: true),
                 new WColumn(ReportLabels.WithUnit(L("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), Cur), 1.4, Numeric: true), new WColumn(L("Маржа", "Маржа", "Margin", "Marj", "Marja"), 1, Numeric: true)],
                d.Top.Select(t => new[]
                {
                    t.Name, ReportFormat.Quantity(t.Qty), ReportFormat.Money((double)t.Revenue),
                    t.HasCost && t.Revenue > 0 ? (t.CostApprox ? "≈ " : "") + ReportFormat.Percent((double)((t.Revenue - t.Cost) / t.Revenue * 100m)) : "—",
                }).ToList());
        }
        else
            doc.Note(ReportLabels.NoData);

        if (d.StockKnown)
        {
            doc.Heading1("4. " + L("Есть остаток, но не продавались", "Калдыгы бар, бирок сатылган эмес", "In stock but not sold", "Stokta var ama satılmadı", "Qoldig'i bor, lekin sotilmagan") + $" ({d.NotSoldTotal})");
            if (d.NotSold.Count > 0)
                doc.Table(
                    [new WColumn(L("Товар", "Товар", "Product", "Ürün", "Mahsulot"), 3), new WColumn(L("Остаток", "Калдык", "In stock", "Stok", "Qoldiq"), 1, Numeric: true)],
                    d.NotSold.Select(n => new[] { n.Name, ReportFormat.Quantity(n.Qty) }).ToList());
            else
                doc.Note(ReportLabels.NoData);
        }

        doc.Save();
    }
}
