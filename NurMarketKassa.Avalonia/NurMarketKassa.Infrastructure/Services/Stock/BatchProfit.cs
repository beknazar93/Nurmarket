using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>Продажа товара одной строкой чека: количество (за вычетом возврата), сумма строки (за вычетом возврата) и куски из партий (<c>allocations</c>).
/// <see cref="ReturnUncertain"/> — чек частично возвращён, а количество возврата в строке не пришло (цифры приблизительные); <see cref="OnCredit"/> — продажа в долг.</summary>
public sealed record BatchSaleSlice(decimal Qty, decimal LineTotal, IReadOnlyList<SaleAllocation> Allocations, bool ReturnUncertain = false, bool OnCredit = false);

/// <summary>Одна партия в отчёте «По партиям» за период. <see cref="Unassigned"/> — продано без партии (до включения партий): себестоимость неизвестна.</summary>
public sealed record BatchProfitRow(string BatchId, string LotNo, DateTime? ReceivedAt, string Supplier, decimal? UnitCost,
    decimal QtySold, decimal Revenue, decimal? Cost, bool Unassigned = false, bool RevenueUnknown = false)
{
    /// <summary>2026-12-21: <see cref="RevenueUnknown"/> — сервер не прислал выручку (нет права «Аналитика»): ни выручка, ни прибыль, ни маржа не показываются («—»).</summary>
    public decimal? Profit => !RevenueUnknown && Cost is { } c ? Revenue - c : null;
    public decimal? MarginPercent => Profit is { } p && Revenue > 0m ? Math.Round(p / Revenue * 100m, 1, MidpointRounding.AwayFromZero) : null;
}

/// <summary>Итоги отчёта сервера (<c>totals</c>); null в поле — сервер его не прислал.</summary>
public sealed record BatchProfitServerTotals(decimal? Qty, decimal? Revenue, decimal? Cogs, decimal? Profit);

/// <summary>Итог по партиям. Прибыль и маржа — только по строкам с известной себестоимостью.</summary>
public sealed class BatchProfitReport
{
    public IReadOnlyList<BatchProfitRow> Rows { get; init; } = Array.Empty<BatchProfitRow>();
    public bool Truncated { get; init; }
    public int Receipts { get; init; }
    /// <summary>Есть частично возвращённые чеки без количества возврата в строке: возврат не вычтен точно.</summary>
    public bool ReturnsApproximate { get; init; }
    /// <summary>В расчёте есть продажи в долг (это продажа товара — учтены, но подписываются).</summary>
    public bool IncludesDebtSales { get; init; }
    /// <summary>Строк чека по товару всего и сколько из них целиком покрыто партиями (для «По партиям: X из Y продаж»).</summary>
    public int LinesTotal { get; init; }
    public int LinesWithBatches { get; init; }
    /// <summary>Итоги пришли от сервера (поля партии sales_qty / revenue / cogs), а не собраны из чеков: лимита чеков нет.</summary>
    public bool FromServer { get; init; }
    /// <summary>2026-12-21: отчёт сервера analytics/batches/ — комплекты и услуги в него не входят, итог может быть меньше, чем в «Прибыли и убытках».</summary>
    public bool ExcludesBundles { get; init; }
    /// <summary>2026-12-21: сервер ответил 403 — у человека нет права «Аналитика»; цифры не показываются, запасной путь из чеков не запускается.</summary>
    public bool AccessDenied { get; init; }
    /// <summary>2026-12-21: отчёт сервера не вместил все страницы — итоги ниже могут быть неполными (свой текст, не «Учтены последние N чеков»).</summary>
    public bool ServerTruncated { get; init; }
    /// <summary>Итоги сервера (<c>totals</c>) по ВСЕМ строкам отчёта: если пришли, итоговые плитки берутся из них, а не из суммы показанных строк.</summary>
    public BatchProfitServerTotals? ServerTotals { get; init; }
    /// <summary>Есть строка, где сервер не прислал выручку (нет права): плитка «Выручка» показывает «—», а не 0.</summary>
    public bool RevenueUnknown => Rows.Any(r => r.RevenueUnknown && r.QtySold != 0m);
    public bool HasUnassigned => Rows.Any(r => r.Unassigned && r.QtySold != 0m);
    public bool HasUnknownCost => Rows.Any(r => r.QtySold != 0m && r.Cost is null);
    /// <summary>Итог по партиям можно считать полной прибылью товара: нет «Без партии», нет неизвестной себестоимости, ничего не обрезано, возвраты точные.</summary>
    public bool IsComplete => (FromServer || !HasUnassigned) && !HasUnknownCost && !Truncated && !ServerTruncated && !AccessDenied && !RevenueUnknown && !ReturnsApproximate;
    public decimal TotalQty => ServerTotals?.Qty ?? Rows.Sum(r => r.QtySold);
    public decimal TotalRevenue => ServerTotals?.Revenue ?? Rows.Sum(r => r.Revenue);
    public decimal? TotalProfit => ServerTotals is { Profit: { } sp } ? sp : Rows.Any(r => r.Profit is not null) ? Rows.Sum(r => r.Profit ?? 0m) : null;
    /// <summary>Себестоимость итога: cogs из totals сервера, иначе сумма известных себестоимостей строк; нет ни одной — null.</summary>
    public decimal? TotalCost => ServerTotals?.Cogs ?? (Rows.Any(r => r.Cost is not null) ? Rows.Sum(r => r.Cost ?? 0m) : null);
    public decimal? TotalMarginPercent
    {
        get
        {
            var costed = ServerTotals is { Profit: not null, Revenue: { } sr } ? sr : Rows.Where(r => r.Profit is not null).Sum(r => r.Revenue);
            return TotalProfit is { } p && costed > 0m ? Math.Round(p / costed * 100m, 1, MidpointRounding.AwayFromZero) : null;
        }
    }
    /// <summary>Есть ли хоть одна партия с продажей и известной себестоимостью — иначе блок «По партиям» бессмыслен и показывается прежний расчёт.</summary>
    public bool HasCostedBatches => Rows.Any(r => !r.Unassigned && r.QtySold != 0m && r.Cost is not null);
}

/// <summary>2026-12-20 (баг владельца): прибыль ПО ПАРТИЯМ. Себестоимость каждой продажи — unit_cost её партии из allocations, зафиксированный при продаже,
/// поэтому приход новой партии с другой ценой старые партии не меняет. Выручка строки делится между партиями пропорционально количеству.</summary>
public static class BatchProfit
{
    private const decimal Eps = 0.0005m;

    public static BatchProfitReport Build(IEnumerable<StockBatch> batches, IEnumerable<BatchSaleSlice> sales, bool truncated = false, int receipts = 0)
    {
        var map = new Dictionary<string, Acc>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in batches)
            if (b.Id.Length > 0)
                map[b.Id] = new Acc { Batch = b };

        Acc? loose = null;
        int linesTotal = 0, linesWithBatches = 0;
        bool approx = false, credit = false;
        foreach (var s in sales)
        {
            if (s.Qty <= 0m)
                continue;
            linesTotal++;
            approx |= s.ReturnUncertain;
            credit |= s.OnCredit;

            // куски строки: партии из allocations + остаток без партии
            var parts = new List<(Acc Acc, decimal Qty, SaleAllocation? A)>();
            decimal allocated = 0m;
            foreach (var a in s.Allocations)
            {
                if (a.BatchId.Length == 0 || a.Qty <= 0)
                    continue;
                if (!map.TryGetValue(a.BatchId, out var acc))
                    map[a.BatchId] = acc = new Acc { LotNo = a.LotNo };
                parts.Add((acc, (decimal)a.Qty, a));
                allocated += (decimal)a.Qty;
            }
            var rest = s.Qty - allocated;
            if (rest > Eps)
            {
                loose ??= new Acc { Unassigned = true };
                parts.Add((loose, rest, null));
            }
            else
                linesWithBatches++;
            if (parts.Count == 0)
                continue;

            // 2026-12-20 (проверка): доли выручки округляются до 0,01, остаток копейки — последнему куску: сумма по строкам ровно равна сумме строки
            var denom = parts.Sum(p => p.Qty);
            decimal given = 0m;
            for (var i = 0; i < parts.Count; i++)
            {
                var (acc, q, a) = parts[i];
                var share = i == parts.Count - 1 ? s.LineTotal - given : Math.Round(s.LineTotal * q / denom, 2, MidpointRounding.AwayFromZero);
                given += share;
                acc.Qty += q;
                acc.Revenue += share;
                if (a is null)
                {
                    acc.CostUnknown = true;
                    continue;
                }
                // unit_cost <= 0 или нет — стоимость неизвестна (не «бесплатно»): берём стоимость самой партии, если она есть, иначе строка без себестоимости
                var unit = a.UnitCost is > 0 ? (decimal?)a.UnitCost.Value : acc.Batch?.UnitCost is > 0 ? (decimal)acc.Batch.UnitCost.Value : null;
                if (unit is { } cu)
                    acc.Cost += q * cu;
                else
                    acc.CostUnknown = true;
            }
        }

        var rows = map.Select(kv => kv.Value.ToRow(kv.Key))
            .OrderBy(r => r.ReceivedAt ?? DateTime.MaxValue).ThenBy(r => r.LotNo, StringComparer.OrdinalIgnoreCase).ToList();
        if (loose is not null)
            rows.Add(loose.ToRow(""));
        return new BatchProfitReport
        {
            Rows = rows, Truncated = truncated, Receipts = receipts, ReturnsApproximate = approx, IncludesDebtSales = credit,
            LinesTotal = linesTotal, LinesWithBatches = linesWithBatches,
        };
    }

    /// <summary>Сервер отдал итоги за период в самих партиях (sales_qty / revenue / cogs / gross_profit): их берём вместо сборки из чеков.</summary>
    public static bool HasServerFigures(IEnumerable<StockBatch> batches) =>
        batches.Any(b => b.SalesQty is not null || b.Revenue is not null || b.Cogs is not null || b.GrossProfit is not null);

    /// <summary>Отчёт из полей партий сервера ЗА ВСЁ ВРЕМЯ (products/{id}/batches/). Себестоимость партии — cogs, иначе выручка − gross_profit, иначе неизвестна (нет права видеть закупку).
    /// Выручка null (нет права «Аналитика») — выручка и прибыль неизвестны, не 0.</summary>
    public static BatchProfitReport FromServerBatches(IEnumerable<StockBatch> batches)
    {
        var rows = new List<BatchProfitRow>();
        foreach (var b in batches)
        {
            var qty = (decimal)(b.SalesQty ?? 0);
            var revenue = b.Revenue ?? 0m; // 2026-12-21 (аудит): деньги партии — decimal, без double
            // 2026-12-21 (проверка): пропускается только строка, где все числа нули; отрицательные (возврат в периоде без продаж) остаются — иначе итог больше, чем у сервера
            if (qty == 0m && revenue == 0m && (b.Cogs ?? 0m) == 0m && (b.GrossProfit ?? 0m) == 0m)
                continue;
            // выручка − прибыль — только когда выручка пришла (null = нет права: тогда себестоимость неизвестна, а не «0 − прибыль»)
            // 2026-12-23 (аудит владельца №4, п. 8): cogs = 0 у проданного — «неизвестно», а не бесплатно (общее правило OwnerReportRules.KnownCogs, как в ABC и «По категориям»)
            decimal? cost = OwnerReportRules.KnownCogs(b.Cogs is { } cg ? cg : b.GrossProfit is { } gp && b.Revenue is not null ? revenue - gp : null, (double)qty);
            rows.Add(new BatchProfitRow(b.Id, b.LotNo, b.ReceivedAt, b.Supplier, b.UnitCost is { } u ? (decimal)u : null, qty, revenue, cost, RevenueUnknown: b.Revenue is null));
        }
        rows = rows.OrderBy(r => r.ReceivedAt ?? DateTime.MaxValue).ThenBy(r => r.LotNo, StringComparer.OrdinalIgnoreCase).ToList();
        return new BatchProfitReport { Rows = rows, FromServer = true, ExcludesBundles = true, LinesTotal = rows.Count, LinesWithBatches = rows.Count };
    }

    /// <summary>2026-12-21 (ответ Умара): отчёт из строк <c>analytics/batches/</c> за период. Строка без batch_id — «Без партии» (закупка из чека, себестоимость сервер берёт сам).
    /// Свои вычеты возвратов и лимит чеков не нужны: сервер уже вычел возврат из партии, откуда ушёл товар. Одна партия может прийти несколькими строками в ОДНОМ ответе (фильтры) — суммируется здесь; при постраничной загрузке повтор строки между страницами отбрасывается — берётся последняя (StockServerApi.BatchProfitAsync, 2026-12-21: комментарий приведён к коду).</summary>
    public static BatchProfitReport FromAnalyticsRows(IEnumerable<BatchProfitServerRow> serverRows, bool truncated = false, BatchProfitServerTotals? totals = null, IEnumerable<StockBatch>? knownBatches = null)
    {
        // 2026-12-21: поставщик и номер партии (lot_no) в отчёте сервера не приходят (только supplier_id) — берём из products/{id}/batches/ по batch_id
        var known = new Dictionary<string, StockBatch>(StringComparer.OrdinalIgnoreCase);
        foreach (var kb in knownBatches ?? [])
            if (kb.Id.Length > 0)
                known[kb.Id] = kb;
        var byKey = new Dictionary<string, BatchProfitRow>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var r in serverRows)
        {
            var qty = (decimal)r.SalesQty;
            var revenue = r.Revenue ?? 0m; // 2026-12-21 (аудит): деньги отчёта — decimal, без double
            // 2026-12-21: отрицательные строки (возврат в периоде без продаж) остаются со знаком минус; пропускаются только строки из одних нулей
            if (qty == 0m && revenue == 0m && (r.Cogs ?? 0m) == 0m && (r.GrossProfit ?? 0m) == 0m)
                continue;
            var unassigned = r.BatchId is null;
            var key = unassigned ? "#unassigned" : r.BatchId!;
            // себестоимость: cogs, иначе выручка − прибыль; нет — неизвестна (null)
            // 2026-12-23 (аудит владельца №4, п. 8): cogs = 0 у проданного — «неизвестно» (OwnerReportRules.KnownCogs), прибыль не равна выручке без «≈»
            decimal? cost = OwnerReportRules.KnownCogs(r.Cogs is { } cg ? cg : r.GrossProfit is { } gp && r.Revenue is not null ? revenue - gp : null, (double)qty);
            StockBatch? kb2 = null;
            if (!unassigned)
                known.TryGetValue(r.BatchId!, out kb2);
            var unit = unassigned ? null : r.UnitCost is { } u ? u : kb2?.UnitCost is { } ku ? (decimal)ku : (decimal?)null;
            var row = new BatchProfitRow(unassigned ? "" : r.BatchId!, kb2?.LotNo ?? "", r.ReceivedAt ?? kb2?.ReceivedAt, kb2?.Supplier ?? "", unit, qty, revenue, cost, unassigned, r.Revenue is null);
            if (byKey.TryGetValue(key, out var prev))
            {
                byKey[key] = prev with
                {
                    QtySold = prev.QtySold + row.QtySold, Revenue = prev.Revenue + row.Revenue,
                    Cost = prev.Cost is { } pc && row.Cost is { } rc ? pc + rc : null,
                    RevenueUnknown = prev.RevenueUnknown || row.RevenueUnknown,
                };
            }
            else
            {
                byKey[key] = row;
                order.Add(key);
            }
        }
        var rows = order.Select(k => byKey[k]).Where(r => !r.Unassigned)
            .OrderBy(r => r.ReceivedAt ?? DateTime.MaxValue).ThenBy(r => r.BatchId, StringComparer.OrdinalIgnoreCase).ToList();
        if (byKey.TryGetValue("#unassigned", out var loose))
            rows.Add(loose);
        return new BatchProfitReport
        {
            Rows = rows, FromServer = true, ExcludesBundles = true, ServerTruncated = truncated, ServerTotals = totals,
            LinesTotal = rows.Count, LinesWithBatches = rows.Count(r => !r.Unassigned),
        };
    }

    /// <summary>Строки одного товара из чека <c>GET pos/sales/{id}/</c>: совпавший product_id, количество, line_total и allocations. Частичный возврат вычитается:
    /// qty_net = quantity − returned_qty; выручка строки — пропорционально qty_net/quantity; количество по партиям уменьшается с последней аллокации (обратный FIFO).
    /// <paramref name="partiallyReturned"/> — чек частично возвращён: если в строке нет returned_qty (и returnable_qty), срез помечается «приблизительно».</summary>
    /// <param name="pieceOption">2026-12-22 (приёмка Fable Н-20): поштучная упаковка товара из каталога — строка «штуки из пачки» (sale_package) считается в ПАЧКАХ, как партии
    /// (штуки / штук в пачке, то же правило, что <see cref="SaleLineCost.Resolve(JsonElement, decimal, decimal, NurMarketKassa.Models.Pos.ProductPackageOption?)"/>); штук в пачке не узнать — как раньше.</param>
    public static IEnumerable<BatchSaleSlice> SlicesOf(JsonElement sale, string productId, bool partiallyReturned = false, bool onCredit = false,
        NurMarketKassa.Models.Pos.ProductPackageOption? pieceOption = null)
    {
        if (sale.ValueKind != JsonValueKind.Object || !sale.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            yield break;
        foreach (var line in items.EnumerateArray())
        {
            if (!string.Equals(CartDisplayHelper.TryProductId(line), productId, StringComparison.OrdinalIgnoreCase))
                continue;
            var q = (decimal)(ServerStock.Num(line, "quantity") ?? ServerStock.Num(line, "qty") ?? 0);
            if (q <= 0m)
                continue;
            var total = decimal.TryParse(CartDisplayHelper.LineTotal(line), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : 0m;
            var allocations = ServerStock.ParseAllocations(line);

            var returned = ReturnedQtyOf(line, q);
            // 2026-12-22 (Н-20): штуки из пачки → пачки (количество и возврат строки — в штуках, allocations — в пачках). Иначе 1 шт из пачки по 4: 0,25 в партию, 0,75 и 75 % выручки — в «Без партии».
            // 2026-12-22 (#0012a): в GET pos/sales sale_package нет — строка штук узнаётся по партиям (их сумма в пачках ≈ штуки / штук в пачке)
            if (SaleLineCost.IsPieceLine(line, pieceOption, q, out var perPack) && perPack is > 0m and var per)
            {
                q /= per;
                returned /= per;
                // сервер округляет списание чека до 0,001 пачки (1 шт из 6 = 0,167): разница с партиями в пределах округления — не «Без партии»
                var allocatedPacks = allocations.Where(a => a.Qty > 0 && a.BatchId.Length > 0).Sum(a => (decimal)a.Qty);
                if (allocatedPacks > 0m && Math.Abs(allocatedPacks - q) <= 0.0011m)
                    q = allocatedPacks;
            }
            var uncertain = returned is null && partiallyReturned;
            var back = Math.Clamp(returned ?? 0m, 0m, q);
            if (back >= q - Eps)
                continue; // строка возвращена целиком — продажи нет
            if (back > Eps)
            {
                allocations = TrimFromEnd(allocations, back);
                total = Math.Round(total * (q - back) / q, 2, MidpointRounding.AwayFromZero);
                q -= back;
            }
            yield return new BatchSaleSlice(q, total, allocations, uncertain, onCredit);
        }
    }

    private static readonly string[] ReturnedKeys = { "returned_qty", "quantity_refunded", "returned_quantity", "qty_returned", "refunded_quantity" };

    /// <summary>Сколько по строке уже возвращено: returned_qty (и его варианты, как в <see cref="CartDisplayHelper"/>), иначе quantity − returnable_qty; нет данных — null.</summary>
    internal static decimal? ReturnedQtyOf(JsonElement line, decimal qty)
    {
        foreach (var k in ReturnedKeys)
            if (ServerStock.Num(line, k) is { } v)
                return (decimal)v;
        if (ServerStock.Num(line, "returnable_qty") is { } left)
            return Math.Max(0m, qty - (decimal)left);
        return null;
    }

    /// <summary>Убрать <paramref name="remove"/> штук с конца списка аллокаций (последняя партия отдаёт первой — обратный FIFO).</summary>
    internal static List<SaleAllocation> TrimFromEnd(IReadOnlyList<SaleAllocation> allocations, decimal remove)
    {
        var list = allocations.ToList();
        for (var i = list.Count - 1; i >= 0 && remove > Eps; i--)
        {
            var q = (decimal)list[i].Qty;
            var cut = Math.Min(q, remove);
            remove -= cut;
            list[i] = list[i] with { Qty = (double)(q - cut) };
        }
        return list.Where(a => a.Qty > (double)Eps).ToList();
    }

    private sealed class Acc
    {
        public StockBatch? Batch;
        public string LotNo = "";
        public bool Unassigned, CostUnknown;
        public decimal Qty, Revenue, Cost;

        public BatchProfitRow ToRow(string id) => new(id, Batch?.LotNo is { Length: > 0 } l ? l : LotNo, Batch?.ReceivedAt, Batch?.Supplier ?? "",
            Batch?.UnitCost is { } u ? (decimal)u : null, Qty, Revenue,
            Unassigned || CostUnknown ? null : Cost, Unassigned);
    }
}

/// <summary>Подписи ячеек «По партиям»: деньги себестоимости, прибыли и маржи без права на закупку не показываются («—»).</summary>
public static class BatchProfitText
{
    public const string Dash = "—";

    public static string Sold(BatchProfitRow r) => r.QtySold != 0m ? MoneyText.Weight(r.QtySold) : Dash;
    public static string Revenue(BatchProfitRow r) => r.QtySold != 0m && !r.RevenueUnknown ? MoneyText.Som(r.Revenue) : Dash;
    public static string UnitCost(BatchProfitRow r, bool showCost) => showCost && r.UnitCost is { } c ? MoneyText.Som(c) : Dash;
    public static string Cost(BatchProfitRow r, bool showCost) => showCost && r.QtySold != 0m && r.Cost is { } c ? MoneyText.Som(c) : Dash;
    public static string Profit(BatchProfitRow r, bool showCost) => showCost && r.QtySold != 0m && r.Profit is { } p ? MoneyText.Som(p) : Dash;
    public static string Margin(BatchProfitRow r, bool showCost) => showCost && r.QtySold != 0m && r.MarginPercent is { } m ? MoneyText.Weight(m, "0.#") + " %" : Dash;

    /// <summary>2026-12-23 (аудит владельца №6, п. 9): выгрузка «Разбор товара → По партиям» в Excel — те же строки и правила «—», что в таблице окна
    /// (без права на закупку — без денег закупки, неизвестное — пусто), подписи под таблицей — строкой пояснения.</summary>
    public static SectionTable ExportTable(BatchProfitReport report, string productName, DateTime from, DateTime to, bool showCost, IEnumerable<string>? notes = null)
    {
        var rows = report.Rows.Select(r => new object?[]
        {
            r.Unassigned ? null : r.ReceivedAt,
            r.Unassigned ? Tr.T("Без партии (до учёта партий)", "Партиясыз (партия эсебине чейин)", "No batch (before batch tracking)", "Partisiz (parti takibinden önce)", "Partiyasiz (partiya hisobigacha)")
                : string.Join(" · ", new[] { r.Supplier, r.LotNo.Length > 0 ? "№ " + r.LotNo : "" }.Where(x => x.Length > 0)),
            showCost ? r.UnitCost : null,
            r.QtySold,
            r.QtySold != 0m && !r.RevenueUnknown ? r.Revenue : null,
            showCost && r.QtySold != 0m ? r.Cost : null,
            showCost && r.QtySold != 0m ? r.Profit : null,
            showCost && r.QtySold != 0m ? r.MarginPercent : null,
        }).ToList();
        return new SectionTable(Tr.T("Прибыль по партиям", "Партиялар боюнча пайда", "Profit by batch", "Partilere göre kâr", "Partiyalar bo'yicha foyda") + " — " + productName,
            from.ToString("dd.MM.yyyy") + " — " + to.ToString("dd.MM.yyyy"),
        [
            new XlColumn(Tr.T("Приход", "Кирүү", "Received", "Giriş", "Kirim"), XlKind.Date),
            new XlColumn(Tr.T("Поставщик", "Жеткирүүчү", "Supplier", "Tedarikçi", "Yetkazuvchi")),
            new XlColumn(Tr.T("Закупка", "Сатып алуу", "Cost price", "Alış", "Xarid"), XlKind.Money),
            new XlColumn(Tr.T("Продано", "Сатылды", "Sold", "Satılan", "Sotildi"), XlKind.Quantity, XlTotal.Sum),
            new XlColumn(Tr.T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), XlKind.Money, XlTotal.Sum),
            new XlColumn(Tr.T("Себестоимость", "Өздүк баа", "Cost", "Maliyet", "Tannarx"), XlKind.Money, XlTotal.Sum),
            new XlColumn(Tr.T("Прибыль", "Пайда", "Profit", "Kâr", "Foyda"), XlKind.Money, XlTotal.Sum),
            new XlColumn(Tr.T("Маржа, %", "Маржа, %", "Margin, %", "Marj, %", "Marja, %"), XlKind.Decimal2),
        ], rows)
        {
            Note = notes is null ? null : string.Join(" · ", notes.Where(n => !string.IsNullOrWhiteSpace(n))) is { Length: > 0 } n ? n : null,
        };
    }

    /// <summary>Текст при 403 от сервера: нет права «Аналитика».</summary>
    public static string NoRightText() => Tr.T(
        "Нет права «Аналитика»", "«Аналитика» укугу жок", "No \"Analytics\" permission", "\"Analitik\" yetkisi yok", "«Analitika» huquqi yo'q");

    // 2026-12-21: итоги (окно «Партии»: строка «Итого»; плитки «Разбора товара»). Деньги закупки без права — «—».
    public static string TotalSold(BatchProfitReport r) => MoneyText.Weight(r.TotalQty);
    public static string TotalRevenue(BatchProfitReport r) => r.RevenueUnknown ? Dash : MoneyText.Som(r.TotalRevenue);
    public static string TotalCost(BatchProfitReport r, bool showCost) => showCost && r.TotalCost is { } c ? MoneyText.Som(c) : Dash;
    public static string TotalProfit(BatchProfitReport r, bool showCost) => showCost && !r.RevenueUnknown && r.TotalProfit is { } p ? MoneyText.Som(p) : Dash;
    public static string TotalMargin(BatchProfitReport r, bool showCost) => showCost && !r.RevenueUnknown && r.TotalMarginPercent is { } m ? MoneyText.Weight(m, "0.#") + " %" : Dash;

    /// <summary>Текст «комплекты и услуги не входят» (отчёт сервера считает только товары).</summary>
    public static string BundlesText() => Tr.T(
        "Комплекты и услуги в отчёт по партиям не входят — итог может быть меньше, чем в «Прибыли и убытках».",
        "Комплекттер жана кызматтар партиялар отчетуна кирбейт — жыйынтык «Пайда жана чыгым» бөлүмүнөн азыраак болушу мүмкүн.",
        "Bundles and services are not in the batch report — the total can be lower than in Profit and Loss.",
        "Setler ve hizmetler parti raporuna dahil değildir — toplam Kâr ve Zarar'dan düşük olabilir.",
        "Komplektlar va xizmatlar partiyalar hisobotiga kirmaydi — jami «Foyda va zarar»dagidan kam bo'lishi mumkin.");

    /// <summary>Текст «продажи в долг учтены».</summary>
    public static string DebtText() => Tr.T(
        "Продажи в долг учтены — это тоже продажа товара.",
        "Карызга сатуулар эсепке алынды — бул да товардын сатылышы.",
        "Sales on credit are included — they are sales of the product too.",
        "Veresiye satışlar dahil — bunlar da ürün satışıdır.",
        "Qarzga sotuvlar hisobga olingan — bu ham tovar sotuvidir.");

    /// <summary>2026-12-21 (аудит): подписи под таблицей одного товара — только то, что к делу. Всегда показываются важные (нет права, обрезано, возвраты приблизительные, продажи в долг в сборке из чеков).
    /// «Комплекты не входят» и «долг учтён» у отчёта сервера показываются, только если итог расходится с <paramref name="compareRevenue"/> (выручка рядом в плитке): меньше — комплекты/услуги, больше — долг.
    /// Остальное — одна короткая подсказка «ⓘ» (<see cref="Hint"/>).</summary>
    public static List<string> Notes(BatchProfitReport report, decimal? compareRevenue = null)
    {
        var notes = new List<string>();
        if (report.Truncated)
            notes.Add(Tr.T(
                $"Учтены последние {report.Receipts} чеков периода — выберите период короче, чтобы увидеть всё.",
                $"Мезгилдин акыркы {report.Receipts} чеги эсепке алынды — баарын көрүү үчүн кыска мезгил тандаңыз.",
                $"Only the latest {report.Receipts} receipts of the period are counted — pick a shorter period to see everything.",
                $"Dönemin son {report.Receipts} fişi hesaba katıldı — hepsini görmek için daha kısa dönem seçin.",
                $"Davrning oxirgi {report.Receipts} cheki hisobga olindi — hammasini ko'rish uchun qisqaroq davr tanlang."));
        if (report.AccessDenied)
            notes.Add(NoRightText());
        if (report.ServerTruncated)
            notes.Add(Tr.T(
                "Отчёт сервера слишком большой — показана только часть строк, итоги по строкам могут быть неполными.",
                "Сервердин отчету өтө чоң — саптардын бир бөлүгү гана көрсөтүлдү, жыйынтыктар толук эмес болушу мүмкүн.",
                "The server report is too large — only part of the rows is shown, so the row totals may be incomplete.",
                "Sunucu raporu çok büyük — satırların yalnızca bir kısmı gösteriliyor, toplamlar eksik olabilir.",
                "Server hisoboti juda katta — qatorlarning faqat bir qismi ko'rsatilgan, jami raqamlar to'liq bo'lmasligi mumkin."));
        if (report.ReturnsApproximate)
            notes.Add(Tr.T(
                "Есть частично возвращённые чеки, где сервер не прислал количество возврата, — цифры приблизительные.",
                "Кайтарылган санын сервер жөнөтпөгөн жарым-жартылай кайтарылган чектер бар — сандар болжолдуу.",
                "Some partly returned receipts have no returned quantity from the server — the figures are approximate.",
                "Sunucunun iade miktarını göndermediği kısmen iade edilmiş fişler var — rakamlar yaklaşıktır.",
                "Server qaytarilgan miqdorni yubormagan qisman qaytarilgan cheklar bor — raqamlar taxminiy."));
        if (report.IncludesDebtSales)
            notes.Add(DebtText()); // сборка из чеков: долг в периоде есть наверняка
        if (report.FromServer && report.ExcludesBundles && compareRevenue is { } cmp && !report.RevenueUnknown && !report.AccessDenied)
        {
            var diff = report.TotalRevenue - cmp;
            if (diff < -0.01m)
                notes.Add(BundlesText());
            else if (diff > 0.01m)
                notes.Add(DebtText());
        }
        return notes;
    }

    /// <summary>Короткая подсказка «ⓘ» с всплывающим текстом: у отчёта сервера — что в нём учтено (комплекты не входят, долг учтён), когда эти подписи не вынесены под таблицу. Нет подсказки — null.</summary>
    public static string? Hint(BatchProfitReport report, decimal? compareRevenue = null)
    {
        if (!report.FromServer || !report.ExcludesBundles || report.AccessDenied)
            return null;
        var shown = Notes(report, compareRevenue);
        var parts = new List<string>();
        if (!shown.Contains(BundlesText()))
            parts.Add(BundlesText());
        if (!shown.Contains(DebtText()))
            parts.Add(DebtText());
        return parts.Count == 0 ? null : string.Join("\n", parts);
    }

    /// <summary>Знак подсказки.</summary>
    public const string HintMark = "ⓘ";
}
