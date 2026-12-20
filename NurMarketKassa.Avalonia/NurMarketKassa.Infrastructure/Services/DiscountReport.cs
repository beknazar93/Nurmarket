using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-12-05 (идея из UMAG, одобрена владельцем): отчёт по всем скидкам — разбор чеков и расчёты, без интерфейса. Деньги — decimal.
/// Определения сервера NurCRM (сверка с чеками 01.11.2026): discount_total чека уже включает скидки строк, total = subtotal − discount_total;
/// скидка на весь чек = discount_total − Σ line_discount и по товарам НЕ размазывается. Бонусы касса передаёт скидкой чека — они внутри discount_total.
/// «Скидок всего» — Σ discount_total оплаченных и частично возвращённых чеков, как «Кассиры и часы», «Аналитика» и утренний отчёт;
/// чеки «в долг» — в списке с пометкой и отдельной суммой; отменённые и полностью возвращённые не входят.</summary>
public static class DiscountReport
{
    public const int ListPageSize = 200;
    /// <summary>Как у отчётов владельца (<c>OwnerSalesReportData</c>): 12 000 чеков; дальше — надпись «показаны первые N чеков» (<see cref="SalesListPager.TruncatedNote"/>).</summary>
    public const int MaxListPages = 60;
    /// <summary>Состав чека сервер отдаёт только по одному — читаем не больше стольких чеков со скидкой (самые новые).</summary>
    public const int MaxDetailReceipts = 600;
    private const int Parallelism = 3;
    private const int StopAfterFailuresInRow = 12;
    private const decimal Kopeck = 0.005m;

    /// <summary>Чек из списка продаж (только то, что нужно отчёту).</summary>
    public sealed record Receipt(string Id, string Number, DateTime At, string Status, string Cashier, string Client,
        decimal Subtotal, decimal Total, decimal Discount, decimal BonusUsed)
    {
        public bool InRevenue => SalesExportService.CountsAsRevenue(Status);
        public bool IsDebt => Status == "debt";
        public bool IsPartlyReturned => Status == "partially_returned";
        /// <summary>Отменён или возвращён целиком — в отчёт не входит (как в «Кассирах и часах»).</summary>
        public bool IsDropped => OwnerReportsMath.IsReturn(Status);
        public bool HasDiscount => Discount >= Kopeck;
        /// <summary>Показываем в отчёте: есть скидка, и чек в выручке или «в долг».</summary>
        public bool Counted => HasDiscount && (InRevenue || IsDebt);
    }

    [Flags]
    public enum Mark
    {
        None = 0,
        Debt = 1,
        PartlyReturned = 2,
        Promotion = 4,
        /// <summary>Строки чека на сервере не сходятся с суммой чека (старый возврат переписал чек) — остаток скидки не разделён.</summary>
        LinesChanged = 8,
        Bonus = 16,
        LineReturned = 32,
    }

    /// <summary>Строка отчёта: скидка на товар или (WholeReceipt) на весь чек. Before/After — цена за единицу у товара и сумма чека у скидки на чек.</summary>
    public sealed record Row(Receipt Receipt, bool WholeReceipt, string Product, decimal? Quantity, bool Weighed, string Unit,
        decimal? Before, decimal? After, decimal Discount, decimal? Percent, Mark Marks);

    /// <summary>Разобранный чек. LinesExceedReceipt — скидки строк больше скидки чека (сервер переписал чек): строки показаны как есть.</summary>
    public sealed record ReceiptLines(IReadOnlyList<Row> Rows, bool LinesExceedReceipt);

    public enum Show
    {
        All,
        Lines,
        Receipt,
    }

    public sealed record Totals(decimal Discount, int Receipts, decimal OnLines, decimal OnReceipt, decimal DebtDiscount, int DebtReceipts, decimal Bonus, bool FromRows);

    /// <summary>Чего в строках нет: непрочитанные чеки, отменённые/возвращённые (не входят), чеки с несходящимися строками.</summary>
    public sealed record Gaps(int Unread, decimal UnreadDiscount, int Dropped, decimal DroppedDiscount, int Mismatched);

    public sealed record View(IReadOnlyList<Row> Rows, Totals Totals, Gaps Gaps);

    public sealed record LinesLoad(IReadOnlyDictionary<string, ReceiptLines> Lines, int Wanted, int Failed, int OverLimit, bool Cancelled, bool GaveUp);

    // ── Список чеков ──

    /// <summary>Строка списка продаж → чек. Черновики («new») и чеки вне периода — null.</summary>
    public static Receipt? Parse(JsonElement row, DateTime from, DateTime toExclusive)
    {
        var id = PosSaleRowFormatter.TrySaleId(row);
        if (string.IsNullOrEmpty(id))
            return null;
        var status = (Str(row, "status") ?? "").ToLowerInvariant();
        if (status == "new" || SaleTime(row) is not { } at || at < from || at >= toExclusive)
            return null;
        return new Receipt(id, Str(row, "number") ?? "", at, status, OwnerReportsMath.CashierName(CartDisplayHelper.TryCashierName(row)),
            Str(row, "client_name") ?? Str(row, "client_phone") ?? "", Dec(row, "subtotal") ?? 0m, Dec(row, "total") ?? 0m,
            Dec(row, "discount_total") ?? 0m, Dec(row, "bonus_used") ?? 0m);
    }

    /// <summary>Чеки периода (оба дня включительно), только со скидкой; Checked — сколько чеков периода просмотрено.
    /// <paramref name="page"/> — страница списка продаж сервера (с 1). Truncated — список оборван пределом страниц.
    /// 2026-12-19 (аудит 19.12): страницы читаются по 3 сразу (<see cref="SalesListPager"/>), а не по 60 одна за другой; повторы чеков отбрасываются по id.</summary>
    public static async Task<(IReadOnlyList<Receipt> Receipts, int Checked, bool Truncated)> LoadReceiptsAsync(
        Func<int, CancellationToken, Task<IReadOnlyList<JsonElement>>> page, DateTime from, DateTime to, CancellationToken ct, IProgress<int>? progress = null)
    {
        var fromDay = from.Date;
        var toExclusive = to.Date.AddDays(1);
        var result = new List<Receipt>();
        var viewed = 0;
        var loaded = await SalesListPager.LoadAsync(page, ListPageSize, MaxListPages, ct,
            wavePassed: progress is null ? null : n => progress.Report(n)).ConfigureAwait(false); // прогресс — сколько чеков прочитано волнами
        foreach (var row in loaded.Rows)
        {
            if (Parse(row, fromDay, toExclusive) is not { } receipt)
                continue;
            viewed++;
            if (receipt.HasDiscount)
                result.Add(receipt);
        }
        progress?.Report(viewed);
        return (result, viewed, loaded.Truncated);
    }

    private static readonly ReportCache<(IReadOnlyList<Receipt> Receipts, int Checked, bool Truncated)> ReceiptsCache = new(TimeSpan.FromMinutes(10));

    /// <summary>То же, но готовый список по компании и периоду берётся из памяти (10 минут): смена фильтров и повторное открытие не листают сервер заново.
    /// <paramref name="fresh"/> — «Обновить»: читать с сервера. Ошибка и обрыв по отмене в память не попадают.</summary>
    public static async Task<(IReadOnlyList<Receipt> Receipts, int Checked, bool Truncated)> LoadReceiptsCachedAsync(
        Func<int, CancellationToken, Task<IReadOnlyList<JsonElement>>> page, DateTime from, DateTime to, CancellationToken ct, bool fresh = false, IProgress<int>? progress = null)
    {
        var key = $"{CompanyInfoService.LastCompany?.Id}|{from.Date:yyyyMMdd}|{to.Date:yyyyMMdd}";
        if (!fresh && ReceiptsCache.TryGet(key, out var cached))
        {
            progress?.Report(cached.Checked);
            return cached;
        }
        var list = await LoadReceiptsAsync(page, from, to, ct, progress).ConfigureAwait(false);
        ReceiptsCache.Set(key, list);
        return list;
    }

    // ── Строки чека ──

    /// <summary>Детали чека → строки со скидкой. null — в ответе нет списка товаров (считаем чек непрочитанным).</summary>
    public static ReceiptLines? Split(Receipt receipt, JsonElement detail)
    {
        if (detail.ValueKind != JsonValueKind.Object
            || !new[] { "items", "cart_items", "lines", "sale_items" }.Any(k => detail.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array))
            return null;
        var rows = new List<Row>();
        var receiptMarks = (receipt.IsDebt ? Mark.Debt : Mark.None) | (receipt.IsPartlyReturned ? Mark.PartlyReturned : Mark.None);
        decimal onLines = 0, gross = 0;
        var count = 0;
        foreach (var it in CartDisplayHelper.EnumerateSaleLineItems(detail))
        {
            count++;
            var quantity = Dec(it, "quantity") ?? 0m;
            var discount = Math.Max(0m, Dec(it, "line_discount") ?? Dec(it, "discount") ?? 0m);
            var unitPrice = Dec(it, "unit_price") ?? Dec(it, "price");
            var total = Dec(it, "line_total") ?? Dec(it, "amount") ?? (unitPrice ?? 0m) * quantity - discount;
            var lineGross = total + discount;
            onLines += discount;
            gross += lineGross;
            if (discount < Kopeck)
                continue;
            // Цена до скидки — цена строки; если она не сходится с суммой строки (упаковки, подгонка веса) — сумма до скидки / количество.
            var before = unitPrice is { } u && u > 0 && quantity > 0 && Math.Abs(u * quantity - lineGross) <= 0.02m ? u
                : quantity > 0 ? lineGross / quantity : lineGross;
            var after = Math.Max(0m, total) / (quantity > 0 ? quantity : 1m);
            var percent = lineGross > 0 ? Math.Min(100m, discount / lineGross * 100m) : 100m;
            var weighed = CartDisplayHelper.LineMustWeigh(it);
            var unit = Str(it, "unit") ?? (weighed ? "кг" : "");
            var marks = receiptMarks
                        | (Str(it, "promotion_id") is not null ? Mark.Promotion : Mark.None)
                        | ((Dec(it, "returned_qty") ?? Dec(it, "quantity_refunded") ?? 0m) > 0 ? Mark.LineReturned : Mark.None);
            var name = CartDisplayHelper.ItemTitle(it);
            rows.Add(new Row(receipt, false, name.Length == 0 ? "?" : name, quantity, weighed, unit,
                Round2(before), Round2(after), discount, Round1(percent), marks));
        }

        var subtotal = receipt.Subtotal > 0 ? receipt.Subtotal : Dec(detail, "subtotal") ?? 0m;
        var changed = subtotal > 0 && Math.Abs(gross - subtotal) > 0.05m + 0.01m * count;
        var onReceipt = receipt.Discount - onLines;
        if (onReceipt >= Kopeck)
        {
            var marks = receiptMarks | (changed ? Mark.LinesChanged : Mark.None) | (receipt.BonusUsed >= Kopeck ? Mark.Bonus : Mark.None);
            decimal? before = changed ? null : receipt.Total + onReceipt;
            decimal? after = changed ? null : receipt.Total;
            decimal? percent = before is > 0 ? Round1(Math.Min(100m, onReceipt / before.Value * 100m)) : null;
            rows.Add(new Row(receipt, true, "", null, false, "", before, after, onReceipt, percent, marks));
        }
        return new ReceiptLines(rows, onLines - receipt.Discount > 0.01m);
    }

    /// <summary>Состав чеков со скидкой по одному: не больше <paramref name="limit"/> самых новых, по три сразу, с прогрессом и отменой.
    /// Отмена не теряет прочитанное; двенадцать отказов подряд (нет связи) — дальше не спрашиваем.</summary>
    public static async Task<LinesLoad> LoadLinesAsync(IReadOnlyList<Receipt> receipts, Func<string, CancellationToken, Task<JsonElement>> detail,
        CancellationToken ct, IProgress<(int Done, int Total)>? progress = null, int limit = MaxDetailReceipts)
    {
        var wanted = receipts.Where(r => r.Counted).OrderByDescending(r => r.At).ToList();
        var take = wanted.Take(limit).ToList();
        var lines = new ConcurrentDictionary<string, ReceiptLines>(StringComparer.OrdinalIgnoreCase);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        int next = -1, done = 0, failed = 0, inRow = 0;
        var gaveUp = false;

        void Fail(Receipt r, string why)
        {
            if (Interlocked.Increment(ref failed) <= 3)
                PosLogger.Log($"Отчёт «Скидки»: чек {r.Number} не прочитан: {why}", "WARNING");
            if (Interlocked.Increment(ref inRow) >= StopAfterFailuresInRow)
            {
                gaveUp = true;
                stop.Cancel();
            }
        }

        async Task WorkAsync()
        {
            while (!stop.IsCancellationRequested)
            {
                var i = Interlocked.Increment(ref next);
                if (i >= take.Count)
                    return;
                var receipt = take[i];
                try
                {
                    var json = await detail(receipt.Id, stop.Token).ConfigureAwait(false);
                    if (Split(receipt, json) is { } split)
                    {
                        lines[receipt.Id] = split;
                        Interlocked.Exchange(ref inRow, 0);
                    }
                    else
                        Fail(receipt, "в ответе нет товаров");
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    Fail(receipt, ex.Message);
                }
                progress?.Report((Interlocked.Increment(ref done), take.Count));
            }
        }

        await Task.WhenAll(Enumerable.Range(0, Math.Min(Parallelism, take.Count)).Select(_ => Task.Run(WorkAsync, CancellationToken.None))).ConfigureAwait(false);
        return new LinesLoad(lines, wanted.Count, failed, wanted.Count - take.Count, ct.IsCancellationRequested, gaveUp);
    }

    // ── Фильтры и итоги ──

    /// <summary>Кассиры, у которых есть чеки со скидкой.</summary>
    public static IReadOnlyList<string> Cashiers(IReadOnlyList<Receipt> receipts) =>
        receipts.Where(r => r.Counted).Select(r => r.Cashier).Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Строки и итоги по фильтрам. Без поиска и с «Все» итог берётся из списка чеков (точный, даже если прочитаны не все составы);
    /// с поиском по товару или «только на чек / на строки» — из показанных строк. При поиске по товару скидки на весь чек не показываются.</summary>
    public static View Build(IReadOnlyList<Receipt> receipts, IReadOnlyDictionary<string, ReceiptLines> lines, string? cashier, string? search, Show show)
    {
        var text = (search ?? "").Trim();
        var mine = receipts.Where(r => r.HasDiscount && (cashier is null || string.Equals(r.Cashier, cashier, StringComparison.CurrentCultureIgnoreCase))).ToList();
        var scope = mine.Where(r => r.Counted).ToList();
        var rows = new List<Row>();
        var unread = new List<Receipt>();
        var mismatched = 0;
        foreach (var r in scope)
        {
            if (!lines.TryGetValue(r.Id, out var split))
            {
                unread.Add(r);
                continue;
            }
            if (split.LinesExceedReceipt)
                mismatched++;
            rows.AddRange(split.Rows.Where(row =>
                (show != Show.Lines || !row.WholeReceipt)
                && (show != Show.Receipt || row.WholeReceipt)
                && (text.Length == 0 || (!row.WholeReceipt && row.Product.Contains(text, StringComparison.CurrentCultureIgnoreCase)))));
        }
        var ordered = rows.OrderByDescending(r => r.Receipt.At).ThenBy(r => r.Receipt.Id, StringComparer.Ordinal).ThenBy(r => r.WholeReceipt).ToList();

        var fromRows = text.Length > 0 || show != Show.All;
        var revenueRows = ordered.Where(r => r.Receipt.InRevenue).ToList();
        var debtRows = ordered.Where(r => r.Receipt.IsDebt).ToList();
        var revenue = scope.Where(r => r.InRevenue).ToList();
        var debt = scope.Where(r => r.IsDebt).ToList();
        var totals = new Totals(
            fromRows ? revenueRows.Sum(r => r.Discount) : revenue.Sum(r => r.Discount),
            fromRows ? revenueRows.Select(r => r.Receipt.Id).Distinct().Count() : revenue.Count,
            revenueRows.Where(r => !r.WholeReceipt).Sum(r => r.Discount),
            revenueRows.Where(r => r.WholeReceipt).Sum(r => r.Discount),
            fromRows ? debtRows.Sum(r => r.Discount) : debt.Sum(r => r.Discount),
            fromRows ? debtRows.Select(r => r.Receipt.Id).Distinct().Count() : debt.Count,
            fromRows ? 0m : revenue.Sum(r => Math.Min(Math.Max(0m, r.BonusUsed), r.Discount)),
            fromRows);
        var dropped = mine.Where(r => r.IsDropped).ToList();
        return new View(ordered, totals, new Gaps(unread.Count, unread.Sum(r => r.Discount), dropped.Count, dropped.Sum(r => r.Discount), mismatched));
    }

    // ── Надписи и Excel ──

    public static string TitleText => Tr.T("Скидки", "Арзандатуулар", "Discounts", "İndirimler", "Chegirmalar");

    public static string WholeReceiptText => Tr.T("Скидка на весь чек", "Бүт чекке арзандатуу", "Discount on the whole receipt", "Tüm fişe indirim", "Butun chekka chegirma");

    public static string ProductText(Row row) => row.WholeReceipt ? WholeReceiptText : row.Product;

    public static string QuantityText(Row row) => row.Quantity is not { } q ? "" :
        row.Unit.Length > 0 ? (row.Weighed ? MoneyText.Weight(q) : MoneyText.Qty(q)) + " " + row.Unit
        : Tr.T("кол-во ", "саны ", "qty ", "adet ", "soni ") + (row.Weighed ? MoneyText.Weight(q) : MoneyText.Qty(q));

    public static string MarkText(Mark marks)
    {
        var parts = new List<string>();
        if (marks.HasFlag(Mark.Debt))
            parts.Add(Tr.T("в долг", "карызга", "on credit", "veresiye", "qarzga"));
        if (marks.HasFlag(Mark.PartlyReturned))
            parts.Add(Tr.T("по чеку был частичный возврат", "чек боюнча жарым-жартылай кайтаруу болгон", "receipt partially returned", "fişte kısmi iade var", "chek qisman qaytarilgan"));
        if (marks.HasFlag(Mark.LineReturned))
            parts.Add(Tr.T("товар возвращали", "товар кайтарылган", "item was returned", "ürün iade edildi", "tovar qaytarilgan"));
        if (marks.HasFlag(Mark.Promotion))
            parts.Add(Tr.T("по акции", "акция боюнча", "promotion", "kampanya", "aksiya bo'yicha"));
        if (marks.HasFlag(Mark.Bonus))
            parts.Add(Tr.T("в т. ч. бонусы", "анын ичинде бонустар", "includes bonus points", "bonus puanlar dahil", "shu jumladan bonuslar"));
        if (marks.HasFlag(Mark.LinesChanged))
            parts.Add(Tr.T("не разделена: состав чека изменён возвратом", "бөлүнгөн жок: чектин курамы кайтаруу менен өзгөргөн", "not split: receipt lines were changed by a return",
                "ayrılamadı: fiş satırları iadeyle değişti", "ajratilmadi: chek tarkibi qaytarish bilan o'zgargan"));
        return string.Join(", ", parts);
    }

    /// <summary>Таблица для Excel: показанные строки. Скидки «в долг» — своей колонкой, чтобы «Итого» совпадало с плиткой.
    /// <paramref name="incomplete"/> — приписка к периоду, если показано не всё.</summary>
    public static SectionTable ExportTable(View view, DateTime from, DateTime to, string? incomplete = null)
    {
        var som = ReportLabels.Currency;
        var hasDebt = view.Rows.Any(r => r.Receipt.IsDebt);
        var discount = Tr.T("Скидка", "Арзандатуу", "Discount", "İndirim", "Chegirma");
        var columns = new List<XlColumn>
        {
            new(Tr.T("Дата и время", "Күнү жана убактысы", "Date and time", "Tarih ve saat", "Sana va vaqt"), XlKind.DateTime),
            new(Tr.T("Чек №", "Чек №", "Receipt #", "Fiş no", "Chek №"), XlKind.Code),
            new(Tr.T("Товар", "Товар", "Product", "Ürün", "Tovar"), XlKind.Text, MaxWidth: 48),
            new(Tr.T("Количество", "Саны", "Quantity", "Miktar", "Miqdor"), XlKind.Quantity),
            new(Tr.T("Ед.", "Бирд.", "Unit", "Birim", "Birlik")),
            new(ReportLabels.WithUnit(Tr.T("Цена до скидки", "Арзандатууга чейинки баа", "Price before", "İndirimsiz fiyat", "Chegirmagacha narx"), som), XlKind.Money),
            new(ReportLabels.WithUnit(Tr.T("Цена после", "Кийинки баа", "Price after", "İndirimli fiyat", "Keyingi narx"), som), XlKind.Money),
            new(ReportLabels.WithUnit(discount, som), XlKind.Money, XlTotal.Sum),
        };
        if (hasDebt)
            columns.Add(new XlColumn(ReportLabels.WithUnit(Tr.T("Скидка в долг", "Карызга арзандатуу", "Discount on credit", "Veresiye indirimi", "Qarzga chegirma"), som), XlKind.Money, XlTotal.Sum));
        columns.Add(new XlColumn(discount + " %", XlKind.Percent));
        columns.Add(new XlColumn(ReportLabels.Cashier));
        columns.Add(new XlColumn(Tr.T("Клиент", "Кардар", "Customer", "Müşteri", "Mijoz")));
        columns.Add(new XlColumn(Tr.T("Пометка", "Белги", "Note", "Not", "Belgi")));

        var data = view.Rows.Select(r =>
        {
            var line = new List<object?>
            {
                r.Receipt.At, r.Receipt.Number, ProductText(r), r.Quantity, r.Unit, r.Before, r.After,
                r.Receipt.IsDebt ? null : r.Discount,
            };
            if (hasDebt)
                line.Add(r.Receipt.IsDebt ? r.Discount : null);
            line.Add(r.Percent);
            line.Add(r.Receipt.Cashier);
            line.Add(r.Receipt.Client);
            line.Add(MarkText(r.Marks));
            return line.ToArray();
        }).ToList();
        var period = $"{from:dd.MM.yyyy} — {to:dd.MM.yyyy}" + (string.IsNullOrWhiteSpace(incomplete) ? "" : " · " + incomplete);
        return new SectionTable(Tr.T("Отчёт по скидкам", "Арзандатуулар боюнча отчёт", "Discount report", "İndirim raporu", "Chegirmalar hisoboti"), period, columns, data);
    }

    // ── Разбор полей ──

    private static DateTime? SaleTime(JsonElement row)
    {
        foreach (var key in new[] { "paid_at", "closed_at", "created_at", "date" })
        {
            if (Str(row, key) is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at))
                return at.LocalDateTime;
        }
        return null;
    }

    private static decimal? Dec(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var v))
            return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d))
            return d;
        return v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : null;
    }

    private static string? Str(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var v))
            return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(v.GetString()) ? null : v.GetString()!.Trim(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };
    }

    private static decimal Round2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    private static decimal Round1(decimal v) => Math.Round(v, 1, MidpointRounding.AwayFromZero);
}
