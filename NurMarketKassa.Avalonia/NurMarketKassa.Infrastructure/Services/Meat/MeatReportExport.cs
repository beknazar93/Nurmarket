namespace NurMarketKassa.Services;

/// <summary>2026-12-22 (аудит программы владельца 22.12, п. 7): выгрузка «Мясного отдела» в Excel — как у остальных отчётов (шапка, период, компания, итоги формулой).
/// Здесь только таблицы из уже посчитанных отчётов (<see cref="MeatReportResult"/>, <see cref="MeatCarcassReport"/>) — ничего не пересчитывается, поэтому в файле те же цифры, что на экране.
/// Без права видеть закупку колонок себестоимости и прибыли нет.</summary>
public static class MeatReportExport
{
    private static string Period(DateTime from, DateTime to) => from.Date == to.Date ? $"{from:dd.MM.yyyy}" : $"{from:dd.MM.yyyy} — {to:dd.MM.yyyy}";

    private static string Kg => Tr.T("кг", "кг", "kg", "kg", "kg");

    private static string Som => Tr.T("сом", "сом", "som", "som", "so'm");

    /// <summary>Вкладка «Отчёт»: «Что продаётся лучше» (все строки, не только первые 20) и сводка в пояснении.</summary>
    public static SectionTable? MeatTable(MeatReportResult? r, DateTime from, DateTime to, bool canSeePurchase)
    {
        if (r is null || r.NoCategories || !r.SalesAvailable)
            return null;
        var columns = new List<XlColumn>
        {
            new(Tr.T("Товар", "Товар", "Product", "Ürün", "Tovar"), XlKind.Text, MaxWidth: 50),
            new(Tr.T("Ед.", "Бирдик", "Unit", "Birim", "Birlik"), XlKind.Text, MaxWidth: 8),
            new(Tr.T("Продано", "Сатылды", "Sold", "Satılan", "Sotildi"), XlKind.Quantity),
            new(Tr.T("Выручка, ", "Түшүм, ", "Revenue, ", "Ciro, ", "Tushum, ") + Som, XlKind.Money, XlTotal.Sum),
        };
        if (canSeePurchase)
            columns.Add(new(Tr.T("Прибыль, ", "Пайда, ", "Profit, ", "Kâr, ", "Foyda, ") + Som, XlKind.Money, XlTotal.Sum));
        var rows = r.Best.Select(b =>
        {
            var row = new List<object?> { b.Name, b.Weighted ? Kg : Tr.T("шт", "даана", "pcs", "adet", "dona"), b.Qty, b.Revenue };
            if (canSeePurchase)
                row.Add(b.Profit);
            return row.ToArray();
        }).ToList();
        var s = r.Summary;
        var note = Tr.T("Продано ", "Сатылды ", "Sold ", "Satılan ", "Sotildi ") + MoneyText.Qty(s.SoldKg) + " " + Kg + " · "
                   + Tr.T("выручка ", "түшүм ", "revenue ", "ciro ", "tushum ") + MoneyText.Som(s.Revenue) + " · "
                   + Tr.T("остаток ", "калдык ", "in stock ", "stok ", "qoldiq ") + MoneyText.Qty(s.StockKg) + " " + Kg;
        if (canSeePurchase && r.Best.Any(b => b.ProfitApprox))
            note += ". " + Tr.T("Прибыль части товаров — по текущей закупке карточки (≈).", "Айрым товарлардын пайдасы — карточканын учурдагы сатып алуу баасы боюнча (≈).",
                "Some products' profit uses the card's current purchase price (≈).", "Bazı ürünlerin kârı kartın güncel alış fiyatına göre (≈).", "Ayrim tovarlar foydasi — kartochkaning joriy xarid narxi bo'yicha (≈).");
        return new SectionTable(Tr.T("Мясо", "Эт", "Meat", "Et", "Go'sht"), Period(from, to), columns, rows) { Note = note };
    }

    /// <summary>«По тушам»: одна строка на тушу — цифры сервера (как плитки сверху), итоги формулой совпадают с плитками.</summary>
    public static SectionTable? CarcassTable(MeatCarcassReport? r, DateTime from, DateTime to, bool canSeePurchase)
    {
        if (r is null || r.Rows.Count == 0)
            return null;
        var columns = new List<XlColumn>
        {
            new(Tr.T("Туша", "Союш", "Carcass", "Karkas", "Tusha"), XlKind.Text, MaxWidth: 40),
            new(Tr.T("Дата прихода", "Келген күнү", "Received", "Geliş tarihi", "Kelgan sana"), XlKind.Date),
            new(Tr.T("Состояние", "Абалы", "State", "Durum", "Holati"), XlKind.Text, MaxWidth: 12),
            new(Tr.T("Вес, ", "Салмак, ", "Weight, ", "Ağırlık, ", "Vazn, ") + Kg, XlKind.Quantity),
            new(Tr.T("Продано, ", "Сатылды, ", "Sold, ", "Satılan, ", "Sotildi, ") + Kg, XlKind.Quantity, XlTotal.Sum),
            new(Tr.T("Выручка, ", "Түшүм, ", "Revenue, ", "Ciro, ", "Tushum, ") + Som, XlKind.Money, XlTotal.Sum),
        };
        if (canSeePurchase)
        {
            columns.Add(new(Tr.T("Себестоимость, ", "Өздүк нарк, ", "Cost, ", "Maliyet, ", "Tannarx, ") + Som, XlKind.Money, XlTotal.Sum));
            columns.Add(new(Tr.T("Прибыль, ", "Пайда, ", "Profit, ", "Kâr, ", "Foyda, ") + Som, XlKind.Money, XlTotal.Sum));
            columns.Add(new(Tr.T("Прибыль посчитана", "Пайда эсептелди", "Profit source", "Kâr kaynağı", "Foyda manbai"), XlKind.Text, MaxWidth: 14));
        }
        columns.Add(new(Tr.T("Остаток, ", "Калдык, ", "Left, ", "Kalan, ", "Qoldiq, ") + Kg, XlKind.Quantity, XlTotal.Sum));
        var rows = r.Rows.Select(x =>
        {
            var row = new List<object?>
            {
                x.Head.Title, x.Head.Date?.Date, x.Head.IsOpen ? Tr.T("открыта", "ачык", "open", "açık", "ochiq") : Tr.T("закрыта", "жабык", "closed", "kapalı", "yopiq"),
                x.Head.WeightKg, x.SalesUnknown ? null : x.SoldKg, x.SalesUnknown ? null : x.Revenue, // 2026-12-23 (аудит владельца №4, п. 9): нет данных — пусто, а не 0
            };
            if (canSeePurchase)
            {
                row.Add(x.Cost);
                row.Add(x.Profit);
                row.Add(x.Profit is null ? "" : x.ProfitFromServer ? Tr.T("сервер", "сервер", "server", "sunucu", "server") : Tr.T("касса ≈", "касса ≈", "till ≈", "kasa ≈", "kassa ≈"));
            }
            row.Add(x.LeftKg);
            return row.ToArray();
        }).ToList();
        var note = Tr.T("Цифры туши — за всё время туши (сервер по датам их не делит). Прибыль — как у сервера: с потерями разделки, списаниями и доп. расходами.",
            "Союштун сандары — союштун бүт мезгили үчүн (сервер аларды күндөргө бөлбөйт). Пайда — сервердегидей: бөлүүдөгү жоготуу, эсептен чыгаруу жана кошумча чыгымдар менен.",
            "Carcass figures cover its whole life (the server does not split them by date). Profit is the server's: with cutting losses, write-offs and extra expenses.",
            "Karkas rakamları tüm süresini kapsar (sunucu tarihe göre bölmez). Kâr sunucununki: parçalama kaybı, silinenler ve ek giderlerle.",
            "Tusha raqamlari — butun davri uchun (server sanalarga bo'lmaydi). Foyda — serverdagidek: bo'laklash yo'qotishi, hisobdan chiqarish va qo'shimcha xarajatlar bilan.");
        // 2026-12-23 (аудит владельца №4, п. 6, 9): пределы и пропуски — и в Excel, как на экране
        if (r.SalesMissing > 0)
            note += " " + Tr.T($"У {r.SalesMissing} туш сервер не дал продажи — в итог они не вошли (пустые ячейки).", $"{r.SalesMissing} союштун сатуусун сервер берген жок — алар жыйынтыкка кирген жок (бош уячалар).",
                $"The server gave no sales for {r.SalesMissing} carcasses — they are not in the total (empty cells).", $"{r.SalesMissing} karkasın satışını sunucu vermedi — toplama dahil değiller (boş hücreler).",
                $"{r.SalesMissing} ta tushaning sotuvini server bermadi — ular jamiga kirmadi (bo'sh kataklar).");
        if (canSeePurchase && r.WithoutCost > 0)
            note += " " + Tr.T($"≈ Себестоимость и прибыль — без {r.WithoutCost} туш (прибыль неизвестна).", $"≈ Өздүк нарк жана пайда — {r.WithoutCost} союшсуз (пайда белгисиз).",
                $"≈ Cost and profit exclude {r.WithoutCost} carcasses (profit unknown).", $"≈ Maliyet ve kâr {r.WithoutCost} karkas hariç (kâr bilinmiyor).", $"≈ Tannarx va foyda — {r.WithoutCost} ta tushasiz (foyda noma'lum).");
        if (r.Truncated)
            note += " " + Tr.T($"Разбивка по товарам — только у первых {MeatCarcassSource.MaxDetails} туш (лист «Товары туш»), у остальных — только итог туши.",
                $"Товарлар боюнча бөлүү — алгачкы {MeatCarcassSource.MaxDetails} союште гана («Союштун товарлары» барагы), калгандарында — союштун жыйынтыгы гана.",
                $"Product breakdown only for the first {MeatCarcassSource.MaxDetails} carcasses (“Carcass products” sheet); the rest show only the carcass total.",
                $"Ürün dağılımı yalnızca ilk {MeatCarcassSource.MaxDetails} karkasta («Karkas ürünleri» sayfası), diğerlerinde yalnızca karkas toplamı.",
                $"Tovarlar bo'yicha bo'linish faqat birinchi {MeatCarcassSource.MaxDetails} ta tushada («Tusha tovarlari» varag'i), qolganlarida — faqat tusha jami.");
        return new SectionTable(Tr.T("По тушам", "Союштар боюнча", "By carcass", "Karkaslara göre", "Tushalar bo'yicha"), Period(from, to), columns, rows) { Note = note };
    }

    /// <summary>«По тушам», лист «Товары»: товары каждой туши и строка «Потери разделки, списания, доп. расходы» — прибыль по товарам вместе с ней равна прибыли туши.</summary>
    public static SectionTable? CarcassPartsTable(MeatCarcassReport? r, DateTime from, DateTime to, bool canSeePurchase)
    {
        if (r is null || r.Rows.All(x => x.Parts.Count == 0 || x.PartsUnknown))
            return null;
        var columns = new List<XlColumn>
        {
            new(Tr.T("Туша", "Союш", "Carcass", "Karkas", "Tusha"), XlKind.Text, MaxWidth: 40),
            new(Tr.T("Товар", "Товар", "Product", "Ürün", "Tovar"), XlKind.Text, MaxWidth: 50),
            new(Tr.T("Продано, ", "Сатылды, ", "Sold, ", "Satılan, ", "Sotildi, ") + Kg, XlKind.Quantity),
            new(Tr.T("Выручка, ", "Түшүм, ", "Revenue, ", "Ciro, ", "Tushum, ") + Som, XlKind.Money),
        };
        if (canSeePurchase)
        {
            columns.Add(new(Tr.T("Себестоимость, ", "Өздүк нарк, ", "Cost, ", "Maliyet, ", "Tannarx, ") + Som, XlKind.Money));
            columns.Add(new(Tr.T("Прибыль, ", "Пайда, ", "Profit, ", "Kâr, ", "Foyda, ") + Som, XlKind.Money));
        }
        columns.Add(new(Tr.T("Остаток, ", "Калдык, ", "Left, ", "Kalan, ", "Qoldiq, ") + Kg, XlKind.Quantity));
        var rows = new List<object?[]>();
        foreach (var x in r.Rows.Where(x => x.Parts.Count > 0 && !x.PartsUnknown))
        {
            foreach (var p in x.Parts)
            {
                var row = new List<object?> { x.Head.Title, p.Name, p.SoldKg, p.Revenue };
                if (canSeePurchase)
                {
                    row.Add(p.Cost);
                    row.Add(p.Profit);
                }
                row.Add(p.LeftKg);
                rows.Add(row.ToArray());
            }
            if (canSeePurchase && x.PartsGap is { } gap && gap != 0m)
                rows.Add([x.Head.Title, Tr.T("Потери разделки, списания, доп. расходы", "Бөлүүдөгү жоготуу, эсептен чыгаруу, кошумча чыгымдар", "Cutting losses, write-offs, extra expenses", "Parçalama kaybı, silinenler, ek giderler", "Bo'laklash yo'qotishi, hisobdan chiqarish, qo'shimcha xarajatlar"),
                    null, null, null, gap, null]);
        }
        return new SectionTable(Tr.T("Товары туш", "Союштун товарлары", "Carcass products", "Karkas ürünleri", "Tusha tovarlari"), Period(from, to), columns, rows);
    }

    /// <summary>2026-12-23 (аудит владельца №4, п. 6): «По дням» — в Excel тоже (раньше блока не было), с пометкой о пределе чеков и о незагруженных чеках.</summary>
    public static SectionTable? CarcassDaysTable(MeatCarcassDays? d, DateTime from, DateTime to, bool canSeePurchase, string? limitNote, string? failedNote)
    {
        if (d is null || !d.AllocationsSeen || d.Rows.Count == 0)
            return null;
        var columns = new List<XlColumn>
        {
            new(Tr.T("День", "Күн", "Day", "Gün", "Kun"), XlKind.Date),
            new(Tr.T("Туша", "Союш", "Carcass", "Karkas", "Tusha"), XlKind.Text, MaxWidth: 30),
            new(Tr.T("Товар", "Товар", "Product", "Ürün", "Tovar"), XlKind.Text, MaxWidth: 50),
            new(Tr.T("Продано, ", "Сатылды, ", "Sold, ", "Satılan, ", "Sotildi, ") + Kg, XlKind.Quantity, XlTotal.Sum),
            new(Tr.T("Выручка, ", "Түшүм, ", "Revenue, ", "Ciro, ", "Tushum, ") + Som, XlKind.Money, XlTotal.Sum),
        };
        if (canSeePurchase)
        {
            columns.Add(new(Tr.T("Себестоимость, ", "Өздүк нарк, ", "Cost, ", "Maliyet, ", "Tannarx, ") + Som, XlKind.Money, XlTotal.Sum));
            columns.Add(new(Tr.T("Прибыль, ", "Пайда, ", "Profit, ", "Kâr, ", "Foyda, ") + Som, XlKind.Money, XlTotal.Sum));
        }
        var rows = d.Rows.OrderByDescending(r => r.Day).ThenBy(r => r.Lot, StringComparer.CurrentCultureIgnoreCase).Select(r =>
        {
            var row = new List<object?> { r.Day.Date, r.Lot, r.Product, r.Kg, r.Revenue };
            if (canSeePurchase)
            {
                row.Add(r.Cost);
                row.Add(r.Profit);
            }
            return row.ToArray();
        }).ToList();
        var note = string.Join(" ", new[] { limitNote, failedNote }.Where(n => !string.IsNullOrWhiteSpace(n)));
        return new SectionTable(Tr.T("По дням", "Күндөр боюнча", "By day", "Günlere göre", "Kunlar bo'yicha"), Period(from, to), columns, rows) { Note = note.Length > 0 ? note : null };
    }

    /// <summary>Несколько таблиц — каждая на своём листе одной книги (шапка отчёта — по первой).</summary>
    public static void ExportToExcel(string path, IReadOnlyList<SectionTable> tables, string? shopName)
    {
        if (tables.Count == 0)
            return;
        if (tables.Count == 1)
        {
            SectionTableExport.ExportToExcel(path, tables[0], shopName);
            return;
        }
        var first = tables[0];
        var meta = ReportMeta.Create(first.Title, shopName, first.Period);
        using var book = new ExcelWorkbookBuilder(path, meta);
        foreach (var t in tables)
        {
            var name = t.Title.Length > 28 ? t.Title[..28] : t.Title;
            var sheet = book.AddSheet(name, t.Title, t.Note);
            sheet.AddTable(t.Columns, t.Rows, main: ReferenceEquals(t, first), totals: t.Columns.Any(c => c.Total == XlTotal.Sum));
        }
        book.Save();
    }
}
