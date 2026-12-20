namespace NurMarketKassa.Services;

// 2026-12-19 (ТЗ «ИИ-закупщик», docs/ТЗ/ТЗ-ИИ-закупщик-2026-12-19.md, п. 2): ядро расчёта потребности — чистые функции поверх PlannerV2Math и PurchasePlanner
// (скорость продаж, потерянный спрос, TSB, веса дней недели, упаковка — те же формулы, что в «Автозаказе v2», но ВСЕ включены и со своими настройками
// ProcurementSettings; настройки «Рекомендуемого заказа» не затрагиваются). Сети, окон и диска нет. На больших каталогах (5 000 товаров × 40 поставщиков) вызывать в фоне.
// Что считает (по порядку ТЗ): d (скорость) → k (сезонность) → горизонт H = L + C → страховой запас SS → потребность
// Need = d·k·H(веса) + SS − (остаток − резерв) − в пути → скоропорт (потолок по сроку годности) → упаковка/мин. партия → мин. сумма поставщика → объяснение строки.

public static class ProcurementPlanner
{
    private const double Eps = 0.0005;
    /// <summary>Дней «до скорого окончания» сверх интервала заказа C: кого добавлять к заказу, чтобы дотянуть до мин. суммы (п. 2.10 «а»).</summary>
    public const int MinSumLookAheadDays = 7;
    /// <summary>Сезонность по продажам прошлого года включается, только если истории не меньше стольких дней (≈ 13 месяцев).</summary>
    public const int SeasonHistoryDays = 395;
    public const double SeasonMin = 0.5;
    public const double SeasonMax = 2.0;

    /// <summary>Автор черновиков агента (метка в <see cref="PurchaseOrder.Author"/>, по ней находятся черновики, которые можно обновлять).</summary>
    public const string DraftAuthor = "ИИ-закупщик";

    // ------------------------------------------------------------------ заказы «в пути» (п. 2.7)

    /// <summary>«Едет»: товар → сумма <see cref="PurchaseOrderLine.Left"/> по отправленным (sent) и не отменённых заказам. Черновики и отменённые не считаются; принятые полностью дают 0.</summary>
    public static Dictionary<string, double> InTransit(IEnumerable<PurchaseOrder> orders)
    {
        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in orders)
        {
            // 2026-12-19 (ответ Умара: заказы на сервере sent/partial): серверный статус «partial» тоже едет
            if (o.Status is not ("sent" or "partial") || o.State is "cancelled" or "received")
                continue;
            foreach (var l in o.Lines)
                if (l.ProductId.Length > 0 && l.Left > 0)
                    map[l.ProductId] = Math.Round(map.GetValueOrDefault(l.ProductId) + l.Left, 3);
        }
        return map;
    }

    /// <summary>«Едет» по журналу закупок этой компании на этом ПК.</summary>
    public static Dictionary<string, double> InTransitNow() => InTransit(PurchasesStore.Orders());

    // ------------------------------------------------------------------ вспомогательные данные

    /// <summary>Поставщик для расчёта: срок поставки и мин. сумма — из <see cref="ShopAutomationData"/> (как в «Рекомендуемом заказе»), «заказываю раз в X дней» — из <see cref="ProcurementSettings"/>.</summary>
    public static ProcurementSupplier SupplierOf(string id, string name, string phone, ShopAutomationData shop, ProcurementSettings settings)
    {
        shop.Suppliers.TryGetValue(id, out var rule);
        return new ProcurementSupplier(id, name, Math.Max(0, rule?.LeadDays ?? 0), settings.OrderEveryOf(id), Math.Max(0, rule?.MinOrderSum ?? 0), phone);
    }

    /// <summary>Срок годности товара: свой из настроек → срок по партиям склада (<paramref name="batchShelfDays"/>) → оценка по категории (с пометкой «оценка»). null — не скоропорт.
    /// <paramref name="expiringBeforeArrivalQty"/> — сколько штук партий истечёт до приезда заказа (из <c>batches</c>/<c>stock/expiring</c>).</summary>
    public static ProcurementShelfLife? ShelfLifeOf(ProcurementSettings settings, string productId, string? category, int? batchShelfDays = null, double expiringBeforeArrivalQty = 0)
    {
        if (settings.ProductShelfLifeDays.TryGetValue(productId, out var own) && own > 0)
            return new ProcurementShelfLife(own, false, expiringBeforeArrivalQty);
        if (batchShelfDays is { } b && b > 0)
            return new ProcurementShelfLife(b, false, expiringBeforeArrivalQty);
        var (days, _, known) = ExpiryEstimator.EstimateShelfLife(category);
        // Оценка по категории — только для быстро портящихся (до 30 дней): «бытовая химия 730 дней» заказ не ограничивает, а «по умолчанию 30» не показываем (known = false).
        return known && days <= 30 ? new ProcurementShelfLife(days, true, expiringBeforeArrivalQty) : null;
    }

    /// <summary>Сколько штук данного товара можно заказать «за раз» — округление вверх до единицы (весовые — до 0,001).</summary>
    public static double RoundUpQty(double qty, bool weighted) =>
        weighted ? Math.Ceiling(Math.Round(qty * 1000, 6)) / 1000 : Math.Ceiling(Math.Round(qty, 6));

    // ------------------------------------------------------------------ расчёт

    /// <summary>План по всем поставщикам. Поставщики без строк к заказу тоже возвращаются (пустой <see cref="ProcurementSupplierPlan.Lines"/>) — окну решать, показывать ли.
    /// Порядок: больше критичных — выше, потом по сумме.</summary>
    public static List<ProcurementSupplierPlan> Plan(ProcurementContext ctx, IEnumerable<ProcurementSupplierInput> suppliers) =>
        suppliers.Select(s => PlanSupplier(ctx, s)).OrderByDescending(p => p.CriticalCount).ThenByDescending(p => p.Total).ToList();

    public static ProcurementSupplierPlan PlanSupplier(ProcurementContext ctx, ProcurementSupplierInput input)
    {
        var sup = input.Supplier;
        var evals = new List<Eval>(input.Products.Count);
        foreach (var p in input.Products)
        {
            if (p.Archived || string.IsNullOrEmpty(p.Id))
                continue;
            evals.Add(Evaluate(ctx, sup, p));
        }

        var lines = evals.Where(e => e.Base.Qty > Eps).Select(e => e.Base).ToList();
        lines = lines.OrderByDescending(l => l.IsCritical).ThenBy(l => l.DaysLeft ?? double.MaxValue).ThenBy(l => l.Product.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var total = SumOf(lines);
        return new ProcurementSupplierPlan(sup, lines, total, lines.Count(l => l.IsCritical), BuildMinSumOffer(ctx, sup, evals, lines, total));
    }

    /// <summary>Итоговые строки заказа после выбора владельца по мин. сумме: AsIs — как посчитано; Fill — плюс добавочные строки («а»); Wait — ничего (подождать).</summary>
    public static IReadOnlyList<ProcurementLine> Resolve(ProcurementSupplierPlan plan, ProcurementMinSumChoice choice) => choice switch
    {
        ProcurementMinSumChoice.Wait => Array.Empty<ProcurementLine>(),
        ProcurementMinSumChoice.Fill => plan.Lines.Concat(plan.MinSum.AddLines).ToList(),
        _ => plan.Lines,
    };

    /// <summary>Сумма строк по закупочным ценам (каждая строка — количество × цена, до копеек по итогу, как в заказе).</summary>
    public static double SumOf(IEnumerable<ProcurementLine> lines) => Math.Round(lines.Sum(l => l.Sum), 2, MidpointRounding.AwayFromZero);

    // ------------------------------------------------------------------ один товар

    private sealed class Eval
    {
        public required ProcurementProduct Product;
        public required Rate Rate;
        public required List<PlannerSale> Sales;
        public required ProcurementLine Base;
        public required ProcurementSupplier Supplier;
    }

    private sealed record Rate(double PerDay, double Sold, double Sold30, int PeriodDays, int StockoutDays, bool Rare, bool FromServer)
    {
        public bool NoSales => Sold30 <= Eps && !FromServer;
    }

    private static Eval Evaluate(ProcurementContext ctx, ProcurementSupplier sup, ProcurementProduct p)
    {
        var list = ctx.SalesOf(p.Id);
        var rate = RateOf(ctx, p, list);
        var line = Calc(ctx, sup, p, list, rate, 0);
        return new Eval { Product = p, Rate = rate, Sales = list, Base = line, Supplier = sup };
    }

    /// <summary>Скорость продаж d (п. 2.1–2.2): средняя за период по дням, когда товар мог продаваться (потерянный спрос, рост не больше 1,5×), для редких — TSB;
    /// истории кассы меньше 14 дней и есть серверная <c>per_day</c> — берём её.</summary>
    private static Rate RateOf(ProcurementContext ctx, ProcurementProduct p, List<PlannerSale> list)
    {
        var period = ctx.Settings.PeriodDays;
        var today = ctx.NowLocal.Date;
        DateTime From(int days) => today.AddDays(-(days - 1)).ToUniversalTime();
        var fromPeriod = From(period);
        var from30 = From(30);
        var periodDays = (double)period;
        if (ctx.HistoryStartUtc is { } start && start > fromPeriod)
            periodDays = Math.Max(1, Math.Ceiling((ctx.NowLocal.ToUniversalTime() - start).TotalDays));
        var sold = list.Where(s => s.SoldAtUtc >= fromPeriod).Sum(s => s.Qty);
        var sold30 = list.Where(s => s.SoldAtUtc >= from30).Sum(s => s.Qty);
        var perDay = sold / periodDays;
        var stockout = 0;
        var rare = false;
        if (sold > 0)
        {
            stockout = PlannerV2Math.StockoutDays(p.Stock, list, ctx.ReceiptsOf(p.Id), ctx.NowLocal, period, ctx.HistoryStartUtc);
            if (stockout > 0)
                perDay = Math.Min(sold / Math.Max(periodDays - stockout, Math.Max(1.0, periodDays / 3)), perDay * PlannerV2Math.LostDemandMaxBoost);
            var series = PlannerV2Math.DailySeries(list, ctx.NowLocal, Math.Min(60, period * 2), ctx.HistoryStartUtc);
            // 2026-12-19 (ТЗ п. 2.2, 8.7): «редкий» — продажи реже чем в 30 % дней ПЕРИОДА (3 дня из 28), а не из удвоенного окна TSB; сам прогноз — по длинному ряду
            var recent = series.Skip(Math.Max(0, series.Length - period)).ToArray();
            if (recent.Length >= 14 && (double)recent.Count(x => x > 0) / recent.Length < PlannerV2Math.RareShare)
            {
                perDay = PlannerV2Math.Tsb(series);
                rare = true;
            }
        }
        var historyDays = ctx.HistoryStartUtc is { } hs ? Math.Ceiling((ctx.NowLocal.ToUniversalTime() - hs).TotalDays) : double.MaxValue;
        var fromServer = false;
        if (historyDays < 14 && p.ServerPerDay is { } sp && sp > 0)
        {
            perDay = sp;
            fromServer = true;
            stockout = 0;
            rare = false;
        }
        return new Rate(perDay, sold, sold30, (int)Math.Round(periodDays), stockout, rare, fromServer);
    }

    /// <summary>Сезонный коэффициент k (п. 2.4): продажи ТОГО ЖЕ окна год назад (на горизонт H дней вперёд) в среднем за день / продажи за N дней до этой даты год назад в среднем за день,
    /// ограничение 0,5…2,0; истории меньше ≈13 месяцев или базы нет — 1. (В ТЗ сравниваются суммы; здесь — в среднем за день, чтобы окна разной длины были сопоставимы.)
    /// Плюс ручные коэффициенты по категории на даты горизонта (<see cref="SeasonRule"/>).</summary>
    public static double SeasonFactor(ProcurementContext ctx, ProcurementProduct p, List<PlannerSale> list, double horizonDays)
    {
        var k = 1.0;
        var today = ctx.NowLocal.Date;
        var earliest = ctx.HistoryStartUtc is { } hs ? hs.ToLocalTime().Date : list.Count > 0 ? list.Min(s => s.SoldAtUtc).ToLocalTime().Date : today;
        if ((today - earliest).Days >= SeasonHistoryDays && horizonDays > 0)
        {
            var h = (int)Math.Ceiling(horizonDays);
            var n = ctx.Settings.PeriodDays;
            var yearAgo = today.AddDays(-365);
            var winFrom = yearAgo.AddDays(1);
            var winTo = yearAgo.AddDays(h);
            var baseFrom = yearAgo.AddDays(-(n - 1));
            double inWin = 0, inBase = 0;
            foreach (var s in list)
            {
                var d = s.SoldAtUtc.ToLocalTime().Date;
                if (d >= winFrom && d <= winTo)
                    inWin += s.Qty;
                else if (d >= baseFrom && d <= yearAgo)
                    inBase += s.Qty;
            }
            if (inBase > Eps)
                k = Math.Clamp((inWin / h) / (inBase / n), SeasonMin, SeasonMax);
        }
        if (ctx.Settings.SeasonRules.Count > 0 && horizonDays > 0)
        {
            var days = Math.Max(1, (int)Math.Ceiling(horizonDays));
            var sum = 0.0;
            for (var i = 1; i <= days; i++)
            {
                var date = today.AddDays(i);
                var f = 1.0;
                foreach (var r in ctx.Settings.SeasonRules)
                    if (r.Applies(date, p.Category))
                    {
                        f = r.Factor;
                        break;
                    }
                sum += f;
            }
            k *= sum / days;
        }
        return k;
    }

    /// <summary>Строка по товару. <paramref name="extraDays"/> — сколько дней вперёд сверх L + C (для добавочных строк «а» — ещё один интервал заказа).</summary>
    private static ProcurementLine Calc(ProcurementContext ctx, ProcurementSupplier sup, ProcurementProduct p, List<PlannerSale> list, Rate rate, double extraDays)
    {
        var s = ctx.Settings;
        var lead = Math.Max(0, sup.LeadDays);
        var every = Math.Max(1, sup.OrderEveryDays);
        var inTransit = ctx.InTransitOf(p.Id);
        var rule = p.Rule;
        var noPrice = p.PurchasePrice <= 0;
        var price = noPrice ? 0 : p.PurchasePrice;
        double? daysLeft = rate.PerDay > 0 ? Math.Max(0, p.Stock) / rate.PerDay : null;
        var notes = ProcurementNotes.None;
        if (noPrice)
            notes |= ProcurementNotes.NoPrice;
        if (rate.FromServer)
            notes |= ProcurementNotes.FromServerRate;
        if (rate.Rare)
            notes |= ProcurementNotes.Rare;

        // п. 2.11: нет продаж за 30 дней — не заказываем, кроме «минимального остатка» карточки (как «Заказ по минимуму»)
        if (rate.NoSales)
        {
            double qtyMin = 0;
            if (MinStockOrder.IsBelow(p.Stock, p.MinQuantity) && extraDays <= 0)
                qtyMin = MinStockOrder.Need(new MinStockProduct(p.Id, p.Name, "", "", p.Unit, p.Stock, p.MinQuantity, p.PurchasePrice, p.IsWeighted), rule);
            if (qtyMin > Eps)
                notes |= ProcurementNotes.MinCard;
            var exMin = new ProcurementExplanation(p.Unit, 0, rate.PeriodDays, 0, lead, every, 0, 1, 0, p.Stock, p.Reserved, inTransit, rule?.Pack > 0 ? rule.Pack : null, rule?.MinQty ?? 0,
                qtyMin, qtyMin, false, false, null, false, null, qtyMin > Eps);
            return new ProcurementLine(p, 0, 1, qtyMin, price, LineSum(qtyMin, price), null, inTransit, qtyMin, null, null, false, notes, exMin);
        }

        var perDay = rate.PerDay;
        var horizon = lead + every + extraDays;
        var k = SeasonFactor(ctx, p, list, horizon);
        if (Math.Abs(k - 1) > 0.0005)
            notes |= ProcurementNotes.Seasonal;
        var demandDays = PlannerV2Math.HorizonDays(ctx.Weights, ctx.NowLocal, horizon);
        var safetyDays = s.SafetyDays * (p.AbcXyzClass is { Length: > 0 } cls ? AbcXyz.SafetyMultiplier(cls) : 1.0);
        var safetyStock = perDay * safetyDays;
        var demand = perDay * k * demandDays + safetyStock;
        var expiring = p.ShelfLife?.ExpiringBeforeArrivalQty ?? 0;
        var effStock = Math.Max(0, p.Stock - Math.Max(0, p.Reserved) - Math.Max(0, expiring));
        var rawNeed = demand - effStock - inTransit;

        double? shelfMax = null;
        int? hint = null;
        if (p.ShelfLife is { Days: > 0 } sl)
        {
            notes |= ProcurementNotes.Perishable;
            if (sl.IsEstimate)
                notes |= ProcurementNotes.ShelfLifeEstimate;
            // п. 2.8: R — остаток к приезду; потолок Max = d·(S−1) − R (минус уже едущее: оно тоже встанет на полку); S < C + L — «заказывать чаще»
            var arrival = Math.Max(0, effStock - perDay * lead);
            shelfMax = perDay * (sl.Days - 1) - arrival - inTransit;
            if (sl.Days < every + lead)
                hint = Math.Max(1, sl.Days - lead - 1);
        }

        double qty = 0;
        if (rawNeed > Eps)
        {
            var q = rawNeed;
            if (shelfMax is { } cap && q > cap)
            {
                q = cap;
                notes |= ProcurementNotes.ShelfCapped;
            }
            if (q > Eps)
            {
                q = RoundUpQty(q, p.IsWeighted);
                q = PlannerV2Math.ApplyRule(q, rule, p.IsWeighted);
                if (shelfMax is { } max && q > max + Eps)
                {
                    q = RoundDownQty(max, rule, p.IsWeighted);
                    notes |= ProcurementNotes.PackRoundedDown;
                }
            }
            qty = q > Eps ? q : 0;
        }

        var critical = qty > Eps && daysLeft is { } dl && dl <= Math.Max(1, lead);
        var ex = new ProcurementExplanation(p.Unit, perDay, rate.PeriodDays, rate.StockoutDays, lead, every, safetyDays, k, demand, p.Stock, Math.Max(0, p.Reserved), inTransit,
            rule?.Pack > 0 ? rule.Pack : null, rule?.MinQty ?? 0, Math.Max(0, rawNeed), qty, rate.FromServer, rate.Rare, p.ShelfLife?.Days, p.ShelfLife?.IsEstimate ?? false, shelfMax, false);
        return new ProcurementLine(p, perDay, k, qty, price, LineSum(qty, price), daysLeft, inTransit, rawNeed, shelfMax, hint, critical, notes, ex);
    }

    /// <summary>Округление ВНИЗ до упаковки (или единицы), не ниже мин. партии: если после округления меньше мин. партии — 0 (заказывать нельзя, срок годности не позволяет).</summary>
    private static double RoundDownQty(double max, PlannerOrderRule? rule, bool weighted)
    {
        if (max <= Eps)
            return 0;
        double q;
        if (rule is { Pack: > 0 })
            q = Math.Floor(Math.Round(max / rule.Pack, 6)) * rule.Pack;
        else
            q = weighted ? Math.Floor(Math.Round(max * 1000, 6)) / 1000 : Math.Floor(Math.Round(max, 6));
        q = weighted ? Math.Round(q, 3) : q;
        if (rule is { MinQty: > 0 } && q < rule.MinQty)
            return 0;
        return q;
    }

    private static double LineSum(double qty, double price) =>
        qty > 0 && price > 0 ? Math.Round(ReceivingPricing.LineTotal(qty, price), 2, MidpointRounding.AwayFromZero) : 0;

    // ------------------------------------------------------------------ мин. сумма (п. 2.10)

    private static ProcurementMinSumOffer BuildMinSumOffer(ProcurementContext ctx, ProcurementSupplier sup, List<Eval> evals, List<ProcurementLine> lines, double total)
    {
        var min = sup.MinOrderSum;
        var none = new ProcurementMinSumOffer(ProcurementMinSumKind.None, min, 0, Array.Empty<ProcurementLine>(), total, 0, null);
        if (min <= 0 || lines.Count == 0 || total + 0.004 >= min)
            return none;

        var every = Math.Max(1, sup.OrderEveryDays);
        var shortfall = Math.Round(min - total, 2);
        var inOrder = new HashSet<string>(lines.Select(l => l.Product.Id), StringComparer.OrdinalIgnoreCase);

        // «а»: товары, которые кончатся в ближайшие C + 7 дней (по возрастанию «дней хватит»); количество — на ещё один интервал заказа вперёд
        var candidates = evals
            .Where(e => !inOrder.Contains(e.Product.Id) && e.Base.Qty <= Eps && !e.Rate.NoSales && e.Base.DaysLeft is { } d && d <= every + MinSumLookAheadDays)
            .OrderBy(e => e.Base.DaysLeft!.Value).ThenBy(e => e.Product.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var added = new List<ProcurementLine>();
        var sum = total;
        foreach (var e in candidates)
        {
            if (sum + 0.004 >= min)
                break;
            var ext = Calc(ctx, sup, e.Product, e.Sales, e.Rate, every);
            if (ext.Qty <= Eps)
                continue;
            added.Add(ext with { Notes = ext.Notes | ProcurementNotes.AddedForMinSum });
            sum = Math.Round(sum + ext.Sum, 2, MidpointRounding.AwayFromZero);
        }
        if (sum + 0.004 >= min)
            return new ProcurementMinSumOffer(ProcurementMinSumKind.Fill, min, shortfall, added, sum, 0, null);

        // «а» не помогает. Есть критичные строки — «в»: заказываем как есть; нет — «б»: подождать до ближайшего «кончится»
        if (lines.Any(l => l.IsCritical))
            return new ProcurementMinSumOffer(ProcurementMinSumKind.AsIs, min, shortfall, added, sum, 0, null);
        var nearest = evals.Where(e => e.Base.DaysLeft is not null).Select(e => e.Base.DaysLeft!.Value).DefaultIfEmpty(0).Min();
        var wait = Math.Max(0, (int)Math.Floor(nearest + 1e-9));
        var lead = Math.Max(0, sup.LeadDays);
        // следующая проверка — когда у ближайшего товара останется срок поставки (L дней): уже пора заказывать
        var next = ctx.NowLocal.Date.AddDays(Math.Max(1, wait - lead));
        return new ProcurementMinSumOffer(ProcurementMinSumKind.Wait, min, shortfall, added, sum, wait, next);
    }
}
