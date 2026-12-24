using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-10-22 (аналитика по категориям): расчёт вкладки «По категориям» раздела «Аналитика» и её выгрузки Word/Excel.
///
/// Откуда цифры (проверено GET на тестовом аккаунте NBS 22.10):
///  • товары периода — analytics/market/?tab=products&amp;limit=500 (название, категория, проданное количество, выручка, закупочная цена
///    карточки, остаток). Фильтра по категории у этого отчёта нет (ТЗ ч.30, п. 30.30), поэтому категория выбирается здесь, по
///    названию категории строки; выручка и «чеки» категории — из таблицы categories того же ответа;
///  • себестоимость = проданное количество × ЗАКУПОЧНАЯ ЦЕНА КАРТОЧКИ СЕЙЧАС (сервер не отдаёт цену закупки на момент продажи по
///    строкам — п. 30.31); итоги компании по сервису analytics/pnl считаются точнее, и в окне это подписано;
///  • склад категории — analytics/market/?tab=stock&amp;category=&lt;id&gt; (остаток по закупке, число товаров, остаток для списка
///    «не продавались»);
///  • расходы магазина — analytics/pnl (opex.total). По категориям сервер расходы не делит, поэтому «доля расходов» — только
///    пропорционально выручке и с явной подписью.
/// Считается только по серверу: без связи вкладка показывает «нет связи» (запасного расчёта по истории кассы нет — она знает
/// лишь свои продажи и разошлась бы с «Сводкой»). Деньги кассы не затрагиваются: только чтение.</summary>
public sealed class CategoryAnalyticsData
{
    /// <summary>Код псевдокатегории «Без категории» (у товаров без категории в ответе сервера category_id = null).</summary>
    public const string NoneId = "none";

    public sealed record Node(string Id, string Name, string? ParentId, int Depth);

    /// <summary>2026-12-20 (ответ Умара): <c>Cogs</c> — себестоимость проданного по сервису (по чекам периода); нет — запасной вариант по ТЕКУЩЕЙ цене карточки (≈).</summary>
    /// <remarks>2026-12-22 (приёмка Fable Н-21): <c>PieceOption</c>/<c>PackPrice</c> — поштучная упаковка и цена пачки из каталога: у такого товара закупка карточки — за пачку,
    /// и запасной расчёт идёт через <see cref="SaleLineCost.CatalogQtyCost(double, decimal, decimal, NurMarketKassa.Models.Pos.ProductPackageOption?, double)"/> (единица — по цене; не определить — себестоимость неизвестна).</remarks>
    public sealed record ProductRow(string? ProductId, string Name, string Category, double Qty, decimal Revenue, decimal PurchasePrice, double Stock, decimal? Cogs = null,
        NurMarketKassa.Models.Pos.ProductPackageOption? PieceOption = null, double PackPrice = 0, bool Weighed = false,
        // 2026-12-24 (аудит владельца №13, п. 3): единица товара (строка отчёта или карточка каталога) — литры, метры и граммы не считаются «шт.»
        string Unit = "")
    {
        private decimal? Fallback => SaleLineCost.CatalogQtyCost(Qty, Revenue, PurchasePrice, PieceOption, PackPrice);
        /// <summary>2026-12-22 (повторный аудит 22.12): одно правило с чеком (<see cref="SaleLineCost"/>): cogs = 0 у ПРОДАННОГО товара — «не посчитано», а не бесплатный товар
        /// (без этого прибыль была равна выручке без «≈»); дальше — запасной расчёт по закупке карточки.</summary>
        private decimal? ServerCogs => OwnerReportRules.KnownCogs(Cogs, Qty); // 2026-12-23: одно правило с ABC (OwnerReportRules.KnownCogs)
        public decimal Cost => ServerCogs ?? Fallback ?? 0m;
        /// <summary>Себестоимость известна: cogs сервера или закупка карточки (у товара из пачки — если единица количества определилась).</summary>
        public bool HasCost => ServerCogs is not null || Fallback is not null;
        /// <summary>Себестоимость оценочная (по текущей закупке карточки, не по cogs сервера).</summary>
        public bool CostApprox => ServerCogs is null && Fallback is not null;
    }

    /// <param name="CostApprox">Себестоимость (хоть часть) посчитана по ТЕКУЩЕЙ закупке карточки, а не по cost/cogs сервера — цифры подписываются «≈».</param>
    /// <param name="CostRevenue">2026-12-22 (повторный аудит 22.12, п. 1): выручка товаров, у которых себестоимость ИЗВЕСТНА; null — известна у всей выручки.
    /// Прибыль и маржа считаются только по ней: раньше при покрытии 50–99 % выручка шла полная, а себестоимость — только известная, и маржа завышалась.</param>
    /// <param name="FromServerReport">2026-12-23 (фото владельца 22.12): «Все категории» — выручка, себестоимость, прибыль и чеки взяты из отчёта сервера магазина
    /// (те же цифры, что верхние плитки «Аналитики»), а не суммой категорий.</param>
    /// <param name="FromPnl">2026-12-23 (аудит владельца №3, п. 10): итоги взяты из запасного отчёта прибылей (pnl, с продажами в долг) — подпись честная, не «как верхние плитки».</param>
    /// <param name="FromAbc">2026-12-23 (ответ бэкенда #0018a): выручка и прибыль — из analytics/market tab=abc by=category metric=profit (себестоимость — снимок закупки в строке чека), точные, без «≈».</param>
    public sealed record Totals(decimal Revenue, decimal Cost, double Qty, int Receipts, double CostCoverage, bool CostApprox = false, decimal? CostRevenue = null, bool FromServerReport = false, bool FromPnl = false, bool FromAbc = false)
    {
        /// <summary>Выручка, по которой считается прибыль (с известной себестоимостью).</summary>
        public decimal ProfitBase => CostRevenue ?? Revenue;
        /// <summary>2026-12-22: себестоимость известна у всей выручки (покрытие от 99,5 %) — прибыль и маржа точные, без «≈ по N %».</summary>
        public bool CostComplete => CostCoverage >= FullCoverage;
        /// <summary>Показывать ли себестоимость/прибыль вообще (известна хотя бы у половины выручки).</summary>
        public bool CostShown => CostCoverage >= 0.5;
        public decimal Gross => ProfitBase - Cost;
        public double MarginPct => ProfitBase > 0 ? (double)(Gross / ProfitBase * 100m) : 0;
        public double MarkupPct => Cost > 0 ? (double)(Gross / Cost * 100m) : 0;
        /// <summary>2026-12-23 (аудит владельца №4, п. 1): деньги и штуки/чеки — из РАЗНЫХ наборов чеков: выручка из ABC или отчёта прибылей (продажи в долг входят),
        /// а штуки и чеки — из отчёта товаров / «Продаж» (только оплаченные). Делить одно на другое нельзя — средний чек вышел бы завышенным.</summary>
        public bool MixedBasis => FromAbc || FromPnl;
        /// <summary>2026-12-23 (аудит владельца №4, п. 1): средний чек — только когда выручка и чеки из одного набора; иначе или чеков нет — null («—»).</summary>
        public decimal? AvgReceipt => !MixedBasis && Receipts > 0 ? Revenue / Receipts : null;
        public static Totals Empty { get; } = new(0m, 0m, 0, 0, 1);
    }

    /// <summary>2026-12-22: с какого покрытия себестоимость считается полной.</summary>
    public const double FullCoverage = 0.995;

    public sealed record StockRow(string Name, double Qty);

    /// <summary>2026-12-24 (аудит владельца №12, п. 1): продано за период раздельно — штуки и килограммы (по строкам товаров отчёта); раньше «Продано, шт.»
    /// складывал кг фарша с палками колбасы. <see cref="Known"/> = false — в выборе есть весовые товары, а список товаров сервера неполный: разделить нельзя («—»).</summary>
    /// <remarks>2026-12-24 (аудит владельца №13, п. 3): <c>Other</c> — проданное в прочих дробных единицах (л, м, м², м³), каждая единица отдельно; null — таких нет.
    /// Граммы и тонны переводятся в кг, миллилитры — в литры; литры и метры со штуками и между собой не складываются.</remarks>
    public sealed record SoldSplit(decimal Pieces, decimal Kg, bool Known, IReadOnlyList<SoldOther>? Other = null)
    {
        public static SoldSplit Empty { get; } = new(0m, 0m, true);

        /// <summary>Прочие единицы строкой на языке интерфейса: «40 л · 12,5 м»; пусто — их нет.</summary>
        public string OtherText => Other is { Count: > 0 } o ? string.Join(" · ", o.Select(x => MoneyText.Qty(x.Qty) + "\u00A0" + UnitCatalog.Display(x.Unit))) : "";
    }

    /// <summary>2026-12-24 (аудит владельца №13, п. 3): проданное в одной прочей единице (Unit — как хранит справочник: «л», «м», «м²», «м³»).</summary>
    public sealed record SoldOther(string Unit, decimal Qty);

    /// <summary>2026-12-24 (аудит владельца №13, п. 3): куда относится строка: кг (весовой, кг, г→кг, т→кг), прочая дробная единица (л, мл→л, м, м², м³) или штуки
    /// (шт, уп, своя единица). Единица важнее признака «весовой»: товар в литрах на весах — литры.</summary>
    internal static (int Kind, decimal Qty, string Unit) ClassifySold(ProductRow p)
    {
        var q = (decimal)p.Qty;
        var unit = UnitCatalog.Find(p.Unit);
        return unit?.Storage switch
        {
            "кг" => (1, q, "кг"),
            "г" => (1, q / 1000m, "кг"),
            "т" => (1, q * 1000m, "кг"),
            "мл" => (2, q / 1000m, "л"),
            { } s when unit!.Fractional => (2, q, s),
            _ when p.Weighed => (1, q, "кг"),
            _ => (0, q, ""),
        };
    }

    /// <summary>2026-12-24 (аудит владельца №12, п. 1): разделить проданное на шт. и кг. Весовых строк нет — штуки = qty_sold категорий (полная таблица, как раньше).
    /// 2026-12-24 (аудит владельца №13, п. 3): литры, метры, граммы — не «шт.»: граммы — в кг, литры и метры — отдельной строкой «другие единицы».</summary>
    internal static SoldSplit SplitSold(ProductsReport? r, Func<string, bool> pickProd, double categoriesQty)
    {
        if (r is null)
            return SoldSplit.Empty;
        var rows = r.Rows.Where(p => pickProd(p.Category) && double.IsFinite(p.Qty) && Math.Abs(p.Qty) < 7.9e27).Select(ClassifySold).ToList();
        if (!rows.Any(x => x.Kind != 0))
            return new SoldSplit(double.IsFinite(categoriesQty) && Math.Abs(categoriesQty) < 7.9e27 ? (decimal)categoriesQty : 0m, 0m, true);
        if (r.Truncated)
            return new SoldSplit(0m, 0m, false);
        var other = rows.Where(x => x.Kind == 2).GroupBy(x => x.Unit).Select(g => new SoldOther(g.Key, g.Sum(x => x.Qty))).Where(o => o.Qty != 0).ToList();
        return new SoldSplit(rows.Where(x => x.Kind == 0).Sum(x => x.Qty), rows.Where(x => x.Kind == 1).Sum(x => x.Qty), true, other.Count > 0 ? other : null);
    }

    /// <summary>2026-12-23 (фото владельца 22.12: «Все категории» — себестоимость 154 654 против серверных 136 863, чеков 143 против 105): итоги магазина
    /// из отчёта сервера. Выручка, валовая прибыль и чеки — cards вкладки «Продажи» (analytics/market tab=sales, ровно верхние плитки «Аналитики»);
    /// нет прибыли там — analytics/pnl (revenue, gross_profit или revenue − cogs). Receipts null — сервер число чеков не прислал.</summary>
    public sealed record ServerFigures(decimal Revenue, decimal Gross, int? Receipts, bool FromPnl = false)
    {
        public decimal Cost => Revenue - Gross;
    }

    /// <summary>2026-12-23: разбор итогов магазина (см. <see cref="ServerFigures"/>); null — ни один отчёт не дал выручку и прибыль.</summary>
    internal static ServerFigures? ParseServerFigures(JsonElement? sales, JsonElement? pnl)
    {
        decimal? revenue = null, gross = null;
        int? receipts = null;
        var fromPnl = false;
        if (sales is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty("cards", out var cards) && cards.ValueKind == JsonValueKind.Object)
        {
            revenue = OptDec(cards, "revenue");
            gross = OptDec(cards, "gross_profit");
            if (OptNum(cards, "transactions") is { } t)
                receipts = (int)Math.Round(t);
        }
        if ((revenue is null || gross is null) && pnl is { ValueKind: JsonValueKind.Object } p)
        {
            var pr = OptDec(p, "revenue");
            var pg = OptDec(p, "gross_profit") ?? (pr is { } r && OptDec(p, "cogs") is { } cogs ? r - cogs : null);
            if (pr is not null && pg is not null)
            {
                revenue = pr;
                gross = pg;
                fromPnl = true;
            }
        }
        return revenue is { } rv && gross is { } g ? new ServerFigures(rv, g, receipts, fromPnl) : null;
    }

    /// <summary>2026-12-23: «Все категории» = итоги сервера магазина. Отчёт не ответил — сумма категорий, как раньше, но с «≈».</summary>
    internal static Totals WithServer(Totals categories, ServerFigures? server) => server is null
        ? categories with { CostApprox = true }
        : new Totals(server.Revenue, server.Cost, categories.Qty, server.Receipts ?? categories.Receipts, 1.0, FromServerReport: true, FromPnl: server.FromPnl);

    /// <summary>2026-12-23 (ответ бэкенда #0018a): строка ABC по категориям — id (null — «Без категории»), название, выручка, прибыль; себестоимость = выручка − прибыль.</summary>
    public sealed record AbcCategory(string? Id, string Name, decimal Revenue, decimal Profit);

    /// <summary>2026-12-23 (ответ бэкенда #0018a): разбор GET analytics/market/?tab=abc&amp;by=category&amp;metric=profit → items[] {id, name, revenue, profit}. Нет items или в строке нет денег — null (запасной путь с «≈»).</summary>
    internal static List<AbcCategory>? ParseAbcCategories(JsonElement? json)
    {
        if (json is not { ValueKind: JsonValueKind.Object } j || !j.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            return null;
        var list = new List<AbcCategory>();
        foreach (var r in items.EnumerateArray())
        {
            if (OptDec(r, "revenue") is not { } rev || OptDec(r, "profit") is not { } pr)
                return null;
            var id = r.TryGetProperty("id", out var idEl) ? idEl.ValueKind switch { JsonValueKind.String => idEl.GetString(), JsonValueKind.Number => idEl.GetRawText(), _ => null } : null;
            list.Add(new AbcCategory(string.IsNullOrEmpty(id) ? null : id, (Text(r, "name") ?? "").Trim(), rev, pr));
        }
        return list;
    }

    /// <summary>2026-12-23 (выкатка сервера 24.12, признак pnl_by_category): разбор GET analytics/pnl/?by=category — строки отчёта прибылей по категориям (суммы строк = итог отчёта).
    /// Форма ответа терпимая: массив в by_category / categories / rows / items / results / groups (в корне или в breakdown); строка — id (id | category_id | key), название
    /// (name | category_name | category | title), выручка (revenue), прибыль (gross_profit | profit | revenue − cogs). Нет массива или в строке нет денег — null (запасной путь ABC).</summary>
    internal static List<AbcCategory>? ParsePnlCategories(JsonElement? json)
    {
        if (json is not { ValueKind: JsonValueKind.Object } j)
            return null;
        var names = new[] { "by_category", "categories", "rows", "items", "results", "groups" };
        JsonElement rows = default;
        foreach (var holder in new[] { j, j.TryGetProperty("breakdown", out var bd) && bd.ValueKind == JsonValueKind.Object ? bd : default })
        {
            if (holder.ValueKind != JsonValueKind.Object)
                continue;
            foreach (var n in names)
                if (holder.TryGetProperty(n, out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    rows = arr;
                    break;
                }
            if (rows.ValueKind == JsonValueKind.Array)
                break;
        }
        if (rows.ValueKind != JsonValueKind.Array)
            return null;
        var list = new List<AbcCategory>();
        foreach (var r in rows.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object || OptDec(r, "revenue") is not { } rev)
                return null;
            var profit = OptDec(r, "gross_profit") ?? OptDec(r, "profit") ?? (OptDec(r, "cogs") is { } cogs ? rev - cogs : null);
            if (profit is not { } pr)
                return null;
            string? id = null;
            foreach (var key in new[] { "id", "category_id", "key" })
                if (r.TryGetProperty(key, out var idEl) && idEl.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                {
                    id = idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : idEl.GetRawText();
                    break;
                }
            var name = Text(r, "name") ?? Text(r, "category_name") ?? Text(r, "category") ?? Text(r, "title") ?? "";
            list.Add(new AbcCategory(string.IsNullOrEmpty(id) ? null : id, name.Trim(), rev, pr));
        }
        return list;
    }

    /// <summary>2026-12-23 (аудит владельца №8, деньги п. 4–6): строки pnl ?by=category берутся, только если их выручка сходится с итогом отчёта
    /// (Σ строк = revenue, допуск — копейки округления; или Σ строк + «Без товара» = revenue). Не сходится (иерархия «родитель + подкатегории» удвоила бы «Все категории»,
    /// или строк не хватает) — null: запасной путь ABC. Итога нет — проверить нечем, тоже null.</summary>
    internal static List<AbcCategory>? CheckedPnlCategories(List<AbcCategory>? rows, JsonElement? pnl)
    {
        if (rows is null || pnl is not { ValueKind: JsonValueKind.Object } p || OptDec(p, "revenue") is not { } total)
            return null;
        var sum = rows.Sum(r => r.Revenue);
        var tolerance = Math.Max(1m, Math.Abs(total) * 0.0005m);
        if (Math.Abs(sum - total) <= tolerance)
            return rows;
        if (p.TryGetProperty("breakdown", out var b) && b.ValueKind == JsonValueKind.Object && b.TryGetProperty("custom_services", out var cs) && cs.ValueKind == JsonValueKind.Object
            && OptDec(cs, "revenue") is { } custom && Math.Abs(sum + custom - total) <= tolerance)
            return rows;
        PosLogger.Log($"Аналитика по категориям: строки pnl by=category ({sum:0.##}) не сходятся с итогом отчёта ({total:0.##}) — деньги категорий из ABC.", "WARNING");
        return null;
    }

    /// <summary>2026-12-23 (ответ бэкенда #0018a): деньги выбранных категорий из ABC по прибыли (тот же набор чеков, что в pnl); штуки и чеки — из <paramref name="basis"/> (tab=products).</summary>
    internal static Totals FromAbcItems(Totals basis, IEnumerable<AbcCategory> items, Func<string?, string, bool> pick)
    {
        var picked = items.Where(i => pick(i.Id, i.Name)).ToList();
        var revenue = picked.Sum(i => i.Revenue);
        var profit = picked.Sum(i => i.Profit);
        return new Totals(revenue, revenue - profit, basis.Qty, basis.Receipts, 1.0, FromAbc: true);
    }

    /// <summary>2026-12-23 (ответ бэкенда #0018a): сведение с отчётом прибылей: Σ прибыль категорий + «Без товара» (pnl.breakdown.custom_services) + «Скидки на чек, возвраты, долг (не разложено по категориям)»
    /// (= pnl.revenue − (Σ выручка категорий + выручка «Без товара»), обычно меньше нуля) = pnl.gross_profit. <see cref="Difference"/> до 1 сом — копейки округления.</summary>
    public sealed record AbcReconcile(decimal CategoriesRevenue, decimal CategoriesProfit, decimal CustomRevenue, decimal CustomProfit, decimal ChequeDiscounts, decimal PnlRevenue, decimal PnlGross)
    {
        public decimal Explained => CategoriesProfit + CustomProfit + ChequeDiscounts;
        public decimal Difference => PnlGross - Explained;
        public bool Matches => Math.Abs(Difference) <= 1m;
    }

    /// <summary>Сведение ABC категорий с pnl; pnl не ответил или в нём нет revenue / gross_profit — null.</summary>
    internal static AbcReconcile? Reconcile(IReadOnlyList<AbcCategory>? cats, JsonElement? pnl)
    {
        if (cats is null || pnl is not { ValueKind: JsonValueKind.Object } p || OptDec(p, "revenue") is not { } pr)
            return null;
        var pg = OptDec(p, "gross_profit") ?? (OptDec(p, "cogs") is { } cogs ? pr - cogs : null);
        if (pg is not { } gross)
            return null;
        decimal csRev = 0m, csProfit = 0m;
        if (p.TryGetProperty("breakdown", out var b) && b.ValueKind == JsonValueKind.Object && b.TryGetProperty("custom_services", out var cs) && cs.ValueKind == JsonValueKind.Object)
        {
            csRev = OptDec(cs, "revenue") ?? 0m;
            csProfit = OptDec(cs, "gross_profit") ?? csRev - (OptDec(cs, "cogs") ?? 0m);
        }
        var catRev = cats.Sum(c => c.Revenue);
        // 2026-12-23 (независимый аудит владельца №7, п. а): остаток «выручка отчёта − категории − без товара» — не только скидки на чек: туда же попадают возвраты и долг,
        // которые сервер по категориям не разложил. Подпись на экране честная («скидки на чек, возвраты, долг — не разложено»); при признаке pnl_by_category строки берутся
        // из самого отчёта прибылей (суммы строк = итог), и остаток — копейки.
        return new AbcReconcile(catRev, cats.Sum(c => c.Profit), csRev, csProfit, pr - (catRev + csRev), pr, gross);
    }

    /// <summary>2026-12-23 (выкатка сервера 24.12): деньги категорий взяты из analytics/pnl/?by=category (признак pnl_by_category), а не из ABC.</summary>
    public bool CategoriesFromPnl { get; init; }

    /// <summary>2026-12-23 (ответ бэкенда #0018a): сведение с отчётом прибылей (null — ABC или pnl не ответили).</summary>
    public AbcReconcile? AbcSummary { get; init; }

    /// <summary>2026-12-23: сверка для выбранных категорий — валовая прибыль суммой всех категорий (как считает это окно) и по отчёту сервера; null — сравнивать нечего.</summary>
    public decimal? CategoriesGross { get; init; }
    public decimal? ReportGross { get; init; }
    public decimal? GrossDifference => CategoriesGross is { } c && ReportGross is { } r ? c - r : null;

    /// <summary>2026-12-23 (аудит владельца №4, п. 1): выручка плитки «Выручка и оплаты» / верхних плиток «Аналитики» (отчёт «Продажи», только оплаченные чеки); null — не пришла.</summary>
    public decimal? PaidRevenue { get; init; }

    /// <summary>2026-12-23 (аудит владельца №4, п. 1): разница «выручка всех категорий» − «Выручка и оплаты»; null — сравнивать нечего.</summary>
    public decimal? PaidRevenueDifference => Current.FromAbc && SelectedIds.Count == 0 && PaidRevenue is { } y ? Current.Revenue - y : null;

    /// <summary>2026-12-23 (аудит владельца №4, п. 1): продажи в долг за период = выручка отчёта прибылей (все чеки) − «Выручка и оплаты» (оплаченные); null — нет одного из чисел.</summary>
    public decimal? DebtSales => AbcSummary is { } a && PaidRevenue is { } y ? a.PnlRevenue - y : null;

    /// <summary>2026-12-23 (аудит владельца №4, п. 1): строка сведения «Все категории» с плиткой «Выручка и оплаты» числом. Есть сведение с отчётом прибылей —
    /// по шагам: выручка категорий + «Без товара» + «Скидки на чек, возвраты, долг (не разложено по категориям)» = выручка отчёта прибылей; − продажи в долг = «Выручка и оплаты».</summary>
    private string? PaidRevenueLine()
    {
        if (PaidRevenueDifference is not { } diff || PaidRevenue is not { } y)
            return null;
        string S(decimal v) => MoneyText.Som(v);
        var x = Current.Revenue;
        if (AbcSummary is { } a && DebtSales is { } debt)
            return Tr.T($"Сведение с плиткой «Выручка и оплаты»: выручка всех категорий {S(x)} + «Без товара» {S(a.CustomRevenue)} + «Скидки на чек, возвраты, долг (не разложено по категориям)» {S(a.ChequeDiscounts)} = {S(a.PnlRevenue)} (все чеки); − продажи в долг и прочие неоплаченные чеки {S(debt)} = {S(y)} «Выручка и оплаты» (только оплаченные). Разница {S(diff)}.",
                $"«Түшүм жана төлөмдөр» плиткасы менен салыштыруу: бардык категориялардын түшүмү {S(x)} + «Товарсыз» {S(a.CustomRevenue)} + «Чекке арзандатуу, кайтаруу, карыз (категорияларга бөлүнгөн эмес)» {S(a.ChequeDiscounts)} = {S(a.PnlRevenue)} (бардык чектер); − карызга сатуулар жана башка төлөнбөгөн чектер {S(debt)} = {S(y)} «Түшүм жана төлөмдөр» (төлөнгөндөр гана). Айырма {S(diff)}.",
                $"Reconciliation with the “Revenue & payments” tile: revenue of all categories {S(x)} + “No product” {S(a.CustomRevenue)} + “Receipt discounts, returns, credit (not split by category)” {S(a.ChequeDiscounts)} = {S(a.PnlRevenue)} (all receipts); − credit sales and other unpaid receipts {S(debt)} = {S(y)} “Revenue & payments” (paid only). Difference {S(diff)}.",
                $"«Ciro ve ödemeler» kutucuğuyla mutabakat: tüm kategorilerin cirosu {S(x)} + «Ürünsüz» {S(a.CustomRevenue)} + «Fiş indirimleri, iadeler, veresiye (kategorilere ayrılmamış)» {S(a.ChequeDiscounts)} = {S(a.PnlRevenue)} (tüm fişler); − veresiye ve diğer ödenmemiş fişler {S(debt)} = {S(y)} «Ciro ve ödemeler» (yalnızca ödenmiş). Fark {S(diff)}.",
                $"«Tushum va to'lovlar» plitkasi bilan solishtirish: barcha kategoriyalar tushumi {S(x)} + «Mahsulotsiz» {S(a.CustomRevenue)} + «Chekka chegirmalar, qaytarishlar, qarz (kategoriyalarga ajratilmagan)» {S(a.ChequeDiscounts)} = {S(a.PnlRevenue)} (barcha cheklar); − qarzga sotuvlar va boshqa to'lanmagan cheklar {S(debt)} = {S(y)} «Tushum va to'lovlar» (faqat to'langanlar). Farq {S(diff)}.");
        return Tr.T($"Сведение с плиткой «Выручка и оплаты»: выручка всех категорий {S(x)} (с продажами в долг), «Выручка и оплаты» {S(y)} (только оплаченные чеки); разница {S(diff)} — продажи в долг, скидки на чек и услуги без карточки.",
            $"«Түшүм жана төлөмдөр» плиткасы менен салыштыруу: бардык категориялардын түшүмү {S(x)} (карызга сатуулар менен), «Түшүм жана төлөмдөр» {S(y)} (төлөнгөн чектер гана); айырма {S(diff)} — карызга сатуулар, чекке арзандатуулар жана карточкасыз кызматтар.",
            $"Reconciliation with the “Revenue & payments” tile: revenue of all categories {S(x)} (including credit sales), “Revenue & payments” {S(y)} (paid receipts only); difference {S(diff)} — credit sales, receipt discounts and services without a card.",
            $"«Ciro ve ödemeler» kutucuğuyla mutabakat: tüm kategorilerin cirosu {S(x)} (veresiye dahil), «Ciro ve ödemeler» {S(y)} (yalnızca ödenmiş fişler); fark {S(diff)} — veresiye satışlar, fiş indirimleri ve kartsız hizmetler.",
            $"«Tushum va to'lovlar» plitkasi bilan solishtirish: barcha kategoriyalar tushumi {S(x)} (qarzga sotuvlar bilan), «Tushum va to'lovlar» {S(y)} (faqat to'langan cheklar); farq {S(diff)} — qarzga sotuvlar, chekka chegirmalar va kartochkasiz xizmatlar.");
    }

    /// <summary>2026-12-23 (аудит владельца №4, п. 1): честная пометка об источниках: деньги и штуки/чеки из разных наборов — так и пишем (одна строка для окна и выгрузки).</summary>
    public string? MixedBasisNote() => Current.MixedBasis
        ? Tr.T("Выручка и прибыль — с продажами в долг; штуки и чеки — только по оплаченным чекам (сервер не даёт их по всем чекам), поэтому «Средний чек» не считается («—»).",
            "Түшүм жана пайда — карызга сатуулар менен; даана жана чектер — төлөнгөн чектер боюнча гана (сервер аларды бардык чектер боюнча бербейт), ошондуктан «Орточо чек» эсептелбейт («—»).",
            "Revenue and profit include credit sales; units and receipts are paid receipts only (the server does not give them for all receipts), so “Average receipt” is not calculated (“—”).",
            "Ciro ve kâr veresiye satışları içerir; adet ve fişler yalnızca ödenmiş fişlerden (sunucu tüm fişler için vermiyor), bu yüzden «Ortalama fiş» hesaplanmaz («—»).",
            "Tushum va foyda — qarzga sotuvlar bilan; dona va cheklar — faqat to'langan cheklar bo'yicha (server ularni barcha cheklar bo'yicha bermaydi), shuning uchun «O'rtacha chek» hisoblanmaydi («—»).")
        : null;

    /// <summary>2026-12-23: выбрано несколько категорий с продажами — чек с товарами разных категорий посчитан в каждой (сервер не даёт чеки без повторов).</summary>
    public bool ReceiptsMayRepeat { get; init; }

    /// <summary>2026-12-23 (фото владельца 22.12): пояснения под плитками — откуда «Все категории», сверка выбранных категорий с отчётом сервера, повтор чеков.
    /// Те же строки — в окне и в выгрузке.</summary>
    public IReadOnlyList<string> ReconcileLines()
    {
        var lines = new List<string>();
        // 2026-12-23 (ответ бэкенда #0018a): деньги категорий — из ABC по прибыли (снимок закупки в строке чека) — точные; ниже — две строки сведения с отчётом прибылей
        if (Current.FromAbc)
        {
            if (CategoriesFromPnl)
                lines.Add(Tr.T("Выручка и прибыль категорий — из отчёта прибылей сервера по категориям: суммы категорий равны итогу отчёта, продажи в долг входят, частичные возвраты вычтены.",
                    "Категориялардын түшүмү жана пайдасы — сервердин категориялар боюнча пайда отчётунан: категориялардын суммалары отчёттун жыйынтыгына барабар, карызга сатуулар кирет, жарым-жартылай кайтаруулар кемитилген.",
                    "Category revenue and profit come from the server's profit report by category: category sums equal the report total, credit sales are included, partial returns deducted.",
                    "Kategori cirosu ve kârı sunucunun kategoriye göre kâr raporundan: kategori toplamları rapor toplamına eşit, veresiye satışlar dahil, kısmi iadeler düşülmüş.",
                    "Kategoriyalar tushumi va foydasi — serverning kategoriyalar bo'yicha foyda hisobotidan: kategoriyalar yig'indisi hisobot jamiga teng, qarzga sotuvlar kiradi, qisman qaytarishlar ayirilgan."));
            else
            lines.Add(Tr.T("Выручка и прибыль категорий — из ABC-отчёта сервера по прибыли: себестоимость — закупка, записанная в строке чека (партии), продажи в долг входят, частичные возвраты вычтены.",
                "Категориялардын түшүмү жана пайдасы — сервердин пайда боюнча ABC отчётунан: өздүк нарк — чек сабында жазылган сатып алуу (партиялар), карызга сатуулар кирет, жарым-жартылай кайтаруулар кемитилген.",
                "Category revenue and profit come from the server's ABC-by-profit report: cost is the purchase recorded in the receipt line (batches), credit sales are included, partial returns deducted.",
                "Kategori cirosu ve kârı sunucunun kâra göre ABC raporundan: maliyet fiş satırına yazılan alıştır (partiler), veresiye satışlar dahil, kısmi iadeler düşülmüş.",
                "Kategoriyalar tushumi va foydasi — serverning foyda bo'yicha ABC hisobotidan: tannarx — chek qatoriga yozilgan xarid (partiyalar), qarzga sotuvlar kiradi, qisman qaytarishlar ayirilgan."));
            if (AbcSummary is { } a)
            {
                string S(decimal v) => MoneyText.Som(v);
                lines.Add(Tr.T($"Сведение с отчётом прибылей: прибыль всех категорий {S(a.CategoriesProfit)} + «Без товара» (услуги без карточки) {S(a.CustomProfit)} (выручка {S(a.CustomRevenue)}) + «Скидки на чек, возвраты, долг (не разложено по категориям)» {S(a.ChequeDiscounts)} = {S(a.Explained)}; валовая прибыль отчёта прибылей — {S(a.PnlGross)}.",
                    $"Пайда отчёту менен салыштыруу: бардык категориялардын пайдасы {S(a.CategoriesProfit)} + «Товарсыз» (карточкасыз кызматтар) {S(a.CustomProfit)} (түшүм {S(a.CustomRevenue)}) + «Чекке арзандатуу, кайтаруу, карыз (категорияларга бөлүнгөн эмес)» {S(a.ChequeDiscounts)} = {S(a.Explained)}; пайда отчётунун дүң пайдасы — {S(a.PnlGross)}.",
                    $"Reconciliation with the profit report: profit of all categories {S(a.CategoriesProfit)} + “No product” (services without a card) {S(a.CustomProfit)} (revenue {S(a.CustomRevenue)}) + “Receipt discounts, returns, credit (not split by category)” {S(a.ChequeDiscounts)} = {S(a.Explained)}; the profit report's gross profit is {S(a.PnlGross)}.",
                    $"Kâr raporuyla mutabakat: tüm kategorilerin kârı {S(a.CategoriesProfit)} + «Ürünsüz» (kartsız hizmetler) {S(a.CustomProfit)} (ciro {S(a.CustomRevenue)}) + «Fiş indirimleri, iadeler, veresiye (kategorilere ayrılmamış)» {S(a.ChequeDiscounts)} = {S(a.Explained)}; kâr raporunun brüt kârı {S(a.PnlGross)}.",
                    $"Foyda hisoboti bilan solishtirish: barcha kategoriyalar foydasi {S(a.CategoriesProfit)} + «Mahsulotsiz» (kartochkasiz xizmatlar) {S(a.CustomProfit)} (tushum {S(a.CustomRevenue)}) + «Chekka chegirmalar, qaytarishlar, qarz (kategoriyalarga ajratilmagan)» {S(a.ChequeDiscounts)} = {S(a.Explained)}; foyda hisobotining yalpi foydasi — {S(a.PnlGross)}."));
                lines.Add(a.Matches
                    ? Tr.T("Сходится (разница до 1 сом — копейки округления).", "Дал келет (1 сомго чейинки айырма — тыйындарды тегеректөө).", "Matches (a difference up to 1 som is rounding).", "Tutuyor (1 soma kadar fark yuvarlamadır).", "Mos keladi (1 so'mgacha farq — yaxlitlash).")
                    : Tr.T($"Расхождение {S(a.Difference)} — сообщите в поддержку NurCRM.", $"Айырма {S(a.Difference)} — NurCRM колдоосуна кабарлаңыз.", $"Mismatch of {S(a.Difference)} — tell NurCRM support.", $"{S(a.Difference)} fark — NurCRM desteğine bildirin.", $"{S(a.Difference)} farq — NurCRM yordamiga xabar bering."));
            }
            // 2026-12-23 (аудит владельца №4, п. 1; жалоба владельца 22.12): «Все категории» против плитки «Выручка и оплаты» — числом, а не словами
            if (SelectedIds.Count == 0 && PaidRevenueLine() is { } paid)
                lines.Add(paid);
            if (ReceiptsMayRepeat)
                lines.Add(Tr.T("≈ Чеки: чек с товарами разных категорий считается в каждой.", "≈ Чектер: ар түрдүү категориядагы товарлары бар чек ар биринде эсептелет.",
                    "≈ Receipts: a receipt with goods from different categories is counted in each.", "≈ Fişler: farklı kategorilerden ürün içeren fiş her birinde sayılır.",
                    "≈ Cheklar: turli kategoriyadagi mahsulotli chek har birida hisoblanadi."));
            return lines;
        }
        if (SelectedIds.Count == 0)
        {
            // 2026-12-23 (аудит владельца №3, п. 10): «Продажи» не дали прибыль — итоги из отчёта прибылей (с продажами в долг); так и подписываем
            if (Current.FromServerReport && Current.FromPnl)
            {
                lines.Add(Tr.T("≈ Отчёт «Продажи» не дал прибыль — выручка, себестоимость и прибыль «Всех категорий» взяты из отчёта прибылей сервера, где учтены продажи в долг; они могут отличаться от верхних плиток.",
                    "≈ «Сатуулар» отчёту пайданы берген жок — «Бардык категориялардын» түшүмү, өздүк наркы жана пайдасы сервердин пайда отчётунан алынды, анда карызга сатуулар эсепке алынган; үстүңкү плиткалардан айырмаланышы мүмкүн.",
                    "≈ The “Sales” report gave no profit — revenue, cost and profit of “All categories” come from the server profit report, which includes credit sales; they may differ from the top tiles.",
                    "≈ «Satışlar» raporu kâr vermedi — «Tüm kategoriler» cirosu, maliyeti ve kârı veresiye satışları içeren sunucu kâr raporundan alındı; üst kutucuklardan farklı olabilir.",
                    "≈ «Sotuvlar» hisoboti foyda bermadi — «Barcha kategoriyalar» tushumi, tannarxi va foydasi qarzga sotuvlar hisobga olingan server foyda hisobotidan olindi; yuqori plitkalardan farq qilishi mumkin."));
                return lines;
            }
            lines.Add(Current.FromServerReport
                ? Tr.T("Выручка, себестоимость, прибыль и чеки «Всех категорий» — из отчёта сервера магазина, как верхние плитки «Аналитики».",
                    "«Бардык категориялардын» түшүмү, өздүк наркы, пайдасы жана чектери — дүкөндүн сервер отчётунан, «Аналитиканын» үстүңкү плиткаларындай.",
                    "Revenue, cost, profit and receipts for “All categories” come from the shop's server report, like the top tiles of “Analytics”.",
                    "«Tüm kategoriler» için ciro, maliyet, kâr ve fişler mağazanın sunucu raporundan, «Analiz» üst kutucukları gibi.",
                    "«Barcha kategoriyalar» tushumi, tannarxi, foydasi va cheklari — do'konning server hisobotidan, «Tahlil» yuqori plitkalari kabi.")
                : Tr.T("≈ Отчёт сервера магазина не ответил — «Все категории» посчитаны суммой категорий (себестоимость по закупочной цене карточки) и могут не совпасть с верхними плитками.",
                    "≈ Дүкөндүн сервер отчёту жооп берген жок — «Бардык категориялар» категориялардын суммасы менен эсептелди (өздүк нарк карточканын сатып алуу баасы боюнча) жана үстүңкү плиткалар менен дал келбеши мүмкүн.",
                    "≈ The shop's server report did not answer — “All categories” is a sum of categories (cost at the card's purchase price) and may differ from the top tiles.",
                    "≈ Mağazanın sunucu raporu yanıt vermedi — «Tüm kategoriler» kategori toplamıyla hesaplandı (maliyet kart alış fiyatıyla) ve üst kutucuklardan farklı olabilir.",
                    "≈ Do'konning server hisoboti javob bermadi — «Barcha kategoriyalar» kategoriyalar yig'indisi bilan hisoblandi (tannarx kartochka xarid narxi bo'yicha) va yuqori plitkalardan farq qilishi mumkin."));
            return lines;
        }
        if (CategoriesGross is { } cg && ReportGross is { } rg && GrossDifference is { } diff && Math.Abs(diff) >= 1m)
        {
            string x = MoneyText.Som(cg), y = MoneyText.Som(rg), z = MoneyText.Som(diff);
            lines.Add(Tr.T($"Сумма по всем категориям: валовая {x}; отчёт прибылей: {y}; разница {z} — потому что себестоимость категорий считается по закупочной цене карточки, а отчёт прибылей — по партиям.",
                $"Бардык категориялар боюнча сумма: дүң пайда {x}; пайда отчёту: {y}; айырма {z} — анткени категориялардын өздүк наркы карточканын сатып алуу баасы боюнча, ал эми пайда отчёту партиялар боюнча эсептелет.",
                $"Sum of all categories: gross {x}; profit report: {y}; difference {z} — category cost uses the card's purchase price, while the profit report uses batches.",
                $"Tüm kategorilerin toplamı: brüt {x}; kâr raporu: {y}; fark {z} — kategori maliyeti kart alış fiyatıyla, kâr raporu ise partilerle hesaplanır.",
                $"Barcha kategoriyalar yig'indisi: yalpi {x}; foyda hisoboti: {y}; farq {z} — kategoriyalar tannarxi kartochka xarid narxi bo'yicha, foyda hisoboti esa partiyalar bo'yicha hisoblanadi."));
        }
        if (ReceiptsMayRepeat)
            lines.Add(Tr.T("≈ Чеки: чек с товарами разных категорий считается в каждой.", "≈ Чектер: ар түрдүү категориядагы товарлары бар чек ар биринде эсептелет.",
                "≈ Receipts: a receipt with goods from different categories is counted in each.", "≈ Fişler: farklı kategorilerden ürün içeren fiş her birinde sayılır.",
                "≈ Cheklar: turli kategoriyadagi mahsulotli chek har birida hisoblanadi."));
        return lines;
    }

    public DateTime From { get; init; }
    public DateTime To { get; init; }
    public DateTime PrevFrom { get; init; }
    public DateTime PrevTo { get; init; }

    /// <summary>Все категории каталога деревом (родитель → дети), для списка выбора.</summary>
    public IReadOnlyList<Node> Nodes { get; init; } = [];

    /// <summary>Выбранные категории вместе с подкатегориями; пусто — «Все категории».</summary>
    public IReadOnlyCollection<string> SelectedIds { get; init; } = [];

    public string SelectionTitle { get; init; } = "";

    public Totals Current { get; init; } = Totals.Empty;
    public Totals Previous { get; init; } = Totals.Empty;

    /// <summary>2026-12-23 (аудит владельца №3, п. 10): отчёт прошлого периода не загрузился — сравнения нет («—»), а не «▲ новое» на всех плитках.</summary>
    public bool PreviousFailed { get; init; }
    public Totals Company { get; init; } = Totals.Empty;
    public Totals CompanyPrevious { get; init; } = Totals.Empty;

    /// <summary>Выручка компании за период — по таблице categories (то же число, что «Сводка» по товарам).</summary>
    public decimal CompanyRevenue => Company.Revenue;

    public double SharePct => CompanyRevenue > 0 ? (double)(Current.Revenue / CompanyRevenue * 100m) : 0;

    /// <summary>Расходы магазина за период (analytics/pnl → opex.total); null — сервер не ответил.</summary>
    public decimal? Opex { get; init; }

    /// <summary>Прибыль компании по pnl (маржа %, точнее нашей оценки по цене карточки); null — не ответил.</summary>
    public double? CompanyPnlMarginPct { get; init; }

    /// <summary>Доля общих расходов, приходящаяся на категорию ПРОПОРЦИОНАЛЬНО ВЫРУЧКЕ (подписывается в окне).</summary>
    public decimal? AllocatedOpex => Opex is { } o ? o * (CompanyRevenue > 0 ? Current.Revenue / CompanyRevenue : 0m) : null;

    public decimal? NetAfterOpex => AllocatedOpex is { } a ? Current.Gross - a : null;

    // ---- склад
    public bool StockKnown { get; init; }
    public decimal StockCost { get; init; }
    /// <summary>2026-12-22 (повторный аудит 22.12): сервер прислал inventory_value (без права на закупку — null): иначе «Остаток по закупке» — «—», а не «0 сом».</summary>
    public bool StockCostKnown { get; init; } = true;

    /// <summary>2026-12-22: когда отчёт собран (подпись «данные на ЧЧ:мм»).</summary>
    public DateTime BuiltAt { get; init; } = DateTime.Now;
    public int StockProducts { get; init; }
    /// <summary>Сумма total_stock_quantity сервера — все единицы вместе (кг + шт); на экран не выводится, только для сведения.</summary>
    public double StockQty { get; init; }

    /// <summary>2026-12-24 (аудит владельца №11, п. 3): остаток раздельно — штуки и килограммы (по строкам products_stock); раньше «Остаток сейчас, шт.» складывал кг со штуками.
    /// <see cref="StockSplitKnown"/> = false — сервер не прислал строки товаров, разделить нельзя (на экране «—»).</summary>
    public decimal StockPieces { get; init; }
    public decimal StockKg { get; init; }
    public bool StockSplitKnown { get; init; }

    /// <summary>2026-12-24 (аудит владельца №12, п. 1): продано за период и за прошлый период — шт. и кг раздельно.</summary>
    public SoldSplit Sold { get; init; } = SoldSplit.Empty;
    public SoldSplit SoldPrevious { get; init; } = SoldSplit.Empty;

    /// <summary>Хватит дней = остаток по закупке / (себестоимость проданного за день); null — продаж нет.</summary>
    // 2026-12-22 (повторный аудит 22.12): оборачиваемость и запас — только при полной себестоимости (иначе «себестоимость проданного» занижена)
    public double? DaysOfStock => Current.Cost > 0 && StockKnown && StockCostKnown && Current.CostComplete ? (double)StockCost / ((double)Current.Cost / Math.Max(1, (To.Date - From.Date).TotalDays + 1)) : null;

    /// <summary>Оборачиваемость = себестоимость проданного / остаток по закупке (раз за период).</summary>
    public double? Turnover => StockKnown && StockCostKnown && StockCost > 0 && Current.Cost > 0 && Current.CostComplete ? (double)(Current.Cost / StockCost) : null;

    public IReadOnlyList<ProductRow> Top { get; init; } = [];
    public IReadOnlyList<StockRow> NotSold { get; init; } = [];
    public int NotSoldTotal { get; init; }

    /// <summary>Сервер отдал не все товары (упёрлись в limit) — себестоимость/топ могут быть неполными.</summary>
    public bool Truncated { get; init; }

    // ------------------------------------------------------------------ загрузка

    private static async Task<JsonElement?> GetAsync(string path, IReadOnlyDictionary<string, string> query, CancellationToken ct)
    {
        var client = NurCrmReportsApi.ClientResolver?.Invoke();
        if (client is not { AccessToken.Length: > 0 })
            return null;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                // 2026-12-23 (аудит владельца №6, п. 2): pnl — через общий кэш на 60 с (тот же отчёт уже мог скачать «Финансы» или «Прибыль и деньги»)
                if (path == PnlCache.Path)
                    return await PnlCache.GetAsync(client, query, ct).ConfigureAwait(false);
                return await client.RequestAsync(HttpMethod.Get, path, null, query, ct).ConfigureAwait(false);
            }
            catch (ApiException e) when (e.StatusCode == 429 && attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                PosLogger.Log($"Аналитика по категориям: {path}: {e.Message}", "WARNING");
                return null;
            }
        }
    }

    private static string D(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>2026-12-22 (аудит программы владельца 22.12, п. 3 топа): параметры <c>analytics/pnl/</c>. Было только <c>period_start/period_end</c>, а все остальные вызовы
    /// этого адреса (Финансы, <c>FinanceWindow.ServerExpenses</c>) шлют <c>date_from/date_to</c> — если сервер незнакомые имена пропускает, расходы категории считались бы
    /// за период по умолчанию. Шлём оба набора: какой сервер понимает, тот и сработает, второй он пропустит.</summary>
    internal static Dictionary<string, string> PnlQuery(DateTime from, DateTime to) => new()
    {
        ["date_from"] = D(from),
        ["date_to"] = D(to),
        ["period_start"] = D(from),
        ["period_end"] = D(to),
    };

    private static string? Text(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // 2026-12-24 (аудит владельца №12, п. 9): общий разборщик денег OwnerJsonMoney (запятая — не разделитель: «450,5» не станет 4505)
    private static double Num(JsonElement o, string name) => (double)OwnerJsonMoney.Num(o, name);

    /// <summary>Число поля; нет поля, JSON null или не число — null («неизвестно»: без права на закупку сервер присылает null, а это не 0).</summary>
    private static double? OptNum(JsonElement o, string name)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var v))
            return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDouble(),
            JsonValueKind.String when double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d, // 2026-12-21: Float, не Any — «450,5» не должно стать 4505 (Any разрешает запятую как разделитель тысяч)
            _ => null,
        };
    }

    /// <summary>2026-12-21 (аудит, деньги): то же, что <see cref="Num"/>, но decimal — суммы отчёта без ошибок двоичной дроби (0,1 + 0,2 = 0,3) и без потери копеек на больших суммах.</summary>
    private static decimal Dec(JsonElement o, string name) => OptDec(o, name) ?? 0m;

    /// <summary>2026-12-21: <see cref="OptNum"/> в decimal; нет поля, JSON null или не число — null («неизвестно», не 0).</summary>
    // 2026-12-24 (аудит владельца №11, п. 7): общий разборщик денег OwnerJsonMoney вместо своей копии
    private static decimal? OptDec(JsonElement o, string name) => OwnerJsonMoney.NumOrNull(o, name);

    /// <summary>2026-12-24 (аудит владельца №11, п. 3): весовой ли товар строки остатка — по полям строки (is_weight / unit «кг»), иначе по карточке
    /// из каталога (<see cref="WeighedById"/>). Неизвестно — штучный (как в списке «Все товары» «Финансов»).</summary>
    internal static bool IsWeighedStockRow(JsonElement r, string id)
    {
        foreach (var f in new[] { "is_weight", "is_weight_product", "must_weigh" })
            if (r.ValueKind == JsonValueKind.Object && r.TryGetProperty(f, out var b) && b.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return b.ValueKind == JsonValueKind.True;
        if (Text(r, "unit") is { } u)
        {
            var unit = u.Trim().TrimEnd('.').ToLowerInvariant();
            return unit is "кг" or "kg" or "килограмм" or "kilogram";
        }
        return id.Length > 0 && (WeighedById?.Invoke(id) ?? false);
    }

    /// <summary>Весовой ли товар по id карточки каталога; null — неизвестно. Ставит окно (каталог кассы), в тестах — подмена.</summary>
    public static Func<string, bool?>? WeighedById { get; set; } = id => CatalogCacheService.FindProductById(id)?.MustWeigh;

    /// <summary>2026-12-24 (аудит владельца №13, п. 3): единица товара по id карточки каталога (сервер не прислал unit в строке отчёта); null — неизвестно. В тестах — подмена.</summary>
    public static Func<string, string?>? UnitById { get; set; } = id => CatalogCacheService.FindProductById(id)?.Unit;

    private static decimal SumStock(Dictionary<string, (string Name, double Qty)> rows, HashSet<string> weighedIds, bool weighed) =>
        rows.Where(kv => weighedIds.Contains(kv.Key) == weighed && double.IsFinite(kv.Value.Qty) && Math.Abs(kv.Value.Qty) < 7.9e27)
            .Sum(kv => (decimal)kv.Value.Qty);

    /// <summary>Первая из таблиц, где есть непустой массив (имя таблицы у сервера менялось).</summary>
    private static IEnumerable<JsonElement> RowsAny(JsonElement parent, params string[] names)
    {
        foreach (var n in names)
            if (parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(n, out var l) && l.ValueKind == JsonValueKind.Array && l.GetArrayLength() > 0)
                return l.EnumerateArray();
        return [];
    }

    private static IEnumerable<JsonElement> Rows(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var l) && l.ValueKind == JsonValueKind.Array ? l.EnumerateArray() : [];

    /// <summary>Справочник категорий (GET categories/, постранично) деревом: порядок «родитель, затем его дети», Depth — вложенность.</summary>
    public static async Task<IReadOnlyList<Node>?> LoadNodesAsync(CancellationToken ct)
    {
        var raw = new List<(string Id, string Name, string? Parent)>();
        for (var page = 1; page <= 20; page++)
        {
            var json = await GetAsync("api/main/categories/", new Dictionary<string, string> { ["page"] = page.ToString(CultureInfo.InvariantCulture) }, ct).ConfigureAwait(false);
            if (json is not { } j)
                return raw.Count > 0 ? Build(raw) : null;
            var list = j.ValueKind == JsonValueKind.Array ? j : j.TryGetProperty("results", out var r) ? r : default;
            if (list.ValueKind != JsonValueKind.Array)
                break;
            foreach (var row in list.EnumerateArray())
            {
                var id = Text(row, "id");
                var name = Text(row, "name");
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrWhiteSpace(name))
                    raw.Add((id!, name!.Trim(), Text(row, "parent")));
            }
            if (j.ValueKind != JsonValueKind.Object || !j.TryGetProperty("next", out var next) || next.ValueKind != JsonValueKind.String)
                break;
        }
        return Build(raw);

        static List<Node> Build(List<(string Id, string Name, string? Parent)> all)
        {
            var ids = all.Select(a => a.Id).ToHashSet();
            var result = new List<Node>();
            void Walk(string? parent, int depth, HashSet<string> seen)
            {
                foreach (var c in all.Where(a => parent == null ? (a.Parent == null || !ids.Contains(a.Parent)) : a.Parent == parent)
                             .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    if (!seen.Add(c.Id))
                        continue;
                    result.Add(new Node(c.Id, c.Name, c.Parent, depth));
                    Walk(c.Id, depth + 1, seen);
                }
            }
            Walk(null, 0, []);
            return result;
        }
    }

    /// <summary>2026-12-23 (аудит владельца №8): id товаров ответа tab=stock (таблица products_stock); null — ответа нет.</summary>
    private static HashSet<string>? StockProductIds(JsonElement? stock)
    {
        if (stock is not { ValueKind: JsonValueKind.Object } s)
            return null;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (s.TryGetProperty("tables", out var st))
            foreach (var r in Rows(st, "products_stock"))
                if (Text(r, "id") is { Length: > 0 } pid)
                    set.Add(pid);
        return set;
    }

    /// <summary>2026-12-23 (аудит владельца №8, деньги п. 3): ответ tab=stock подкатегории, чьи товары уже есть в ответе её выбранного предка, обнуляется (сервер по родителю
    /// отдал и подкатегории — иначе «Склад» удваивался). Товары не пересекаются (сервер подкатегории не включает) — все ответы остаются.</summary>
    internal static void DropNestedStocks(IReadOnlyList<string?> queries, JsonElement?[] stocks, IReadOnlyList<Node> nodes)
    {
        var productSets = stocks.Select(StockProductIds).ToList();
        var parentOf = nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First().ParentId);
        var indexOf = new Dictionary<string, int>();
        for (var i = 0; i < queries.Count; i++)
            if (queries[i] is { } qid)
                indexOf[qid] = i;
        var drop = new bool[stocks.Length];
        for (var i = 0; i < stocks.Length; i++)
        {
            if (queries[i] is not { } qid || stocks[i] is null)
                continue;
            for (var anc = parentOf.GetValueOrDefault(qid); anc is not null; anc = parentOf.GetValueOrDefault(anc))
            {
                if (indexOf.TryGetValue(anc, out var ai) && productSets[ai] is { Count: > 0 } parentSet && productSets[i] is { } own && own.IsSubsetOf(parentSet))
                {
                    drop[i] = true; // уже вошла в ответ предка
                    break;
                }
            }
        }
        for (var i = 0; i < stocks.Length; i++)
            if (drop[i])
                stocks[i] = null;
    }

    /// <summary>Выбранные категории + все их подкатегории.</summary>
    public static HashSet<string> Expand(IReadOnlyList<Node> nodes, IEnumerable<string> picked)
    {
        var result = new HashSet<string>(picked);
        var grew = true;
        while (grew)
        {
            grew = false;
            foreach (var n in nodes)
            {
                if (n.ParentId != null && result.Contains(n.ParentId) && result.Add(n.Id))
                    grew = true;
            }
        }
        return result;
    }

    internal sealed record ProductsReport(List<ProductRow> Rows, List<(string? Id, string Name, decimal Revenue, double Qty, int Receipts, decimal? Cost)> Categories, bool Truncated);

    /// <summary>2026-12-20 (ответ Умара): по умолчанию сервер отдаёт 20 строк, полный список — limit=all (раньше 500).</summary>
    private const string ProductLimit = "all";

    /// <summary>2026-12-22 (повторный аудит 22.12, п. 10): отчёт товаров периода — в памяти: смена выбора категорий не перекачивает его (раньше — при каждом закрытии
    /// списка два полных отчёта limit=all). Прошедший период — 10 минут, период по сегодня — 30 с; «Обновить» сбрасывает (<see cref="InvalidateCache"/>).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime AtUtc, ProductsReport Report)> ProductsCache = new();

    public static void InvalidateCache() => ProductsCache.Clear();

    private static async Task<ProductsReport?> LoadProductsAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var key = D(from) + "|" + D(to);
        var ttl = to.Date >= DateTime.Today ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(10);
        if (ProductsCache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.AtUtc < ttl)
            return hit.Report;
        var loaded = await LoadProductsUncachedAsync(from, to, ct).ConfigureAwait(false);
        if (loaded is not null)
        {
            ProductsCache[key] = (DateTime.UtcNow, loaded);
            foreach (var old in ProductsCache.Where(kv => DateTime.UtcNow - kv.Value.AtUtc > TimeSpan.FromMinutes(10)).ToList())
                ProductsCache.TryRemove(old);
        }
        return loaded;
    }

    private static async Task<ProductsReport?> LoadProductsUncachedAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var json = await GetAsync("api/main/analytics/market/", new Dictionary<string, string>
        {
            ["tab"] = "products", ["period_start"] = D(from), ["period_end"] = D(to), ["date_from"] = D(from), ["date_to"] = D(to), ["limit"] = ProductLimit, // 2026-12-23 (#0018a): период — одинаковыми параметрами во всех запросах
        }, ct).ConfigureAwait(false);
        if (json is not { } j || ParseProducts(j) is not { } report)
            return null;
        // 2026-12-22 (Н-21): упаковка и цена пачки из каталога — для запасной себестоимости товара «поштучно из упаковки»
        for (var i = 0; i < report.Rows.Count; i++)
        {
            var r = report.Rows[i];
            if (r.Cogs is null && r.ProductId is { Length: > 0 } pid && LocalProductRepository.Instance.TryGetTileBySku(pid) is { PieceOption: not null } card)
                report.Rows[i] = r with { PieceOption = card.PieceOption, PackPrice = LocalCartService.ParsePrice(card.PriceLine) };
        }
        return report;
    }

    /// <summary>Разбор ответа tab=products (отдельно от сети — для тестов).</summary>
    internal static ProductsReport? ParseProducts(JsonElement j)
    {
        if (j.ValueKind != JsonValueKind.Object || !j.TryGetProperty("tables", out var tables) || tables.ValueKind != JsonValueKind.Object)
            return null;
        // cogs по товару: из самой строки выручки, иначе из таблицы top_products_by_profit (если сервер её отдал)
        var profitCogs = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var pr in Rows(tables, "top_products_by_profit"))
            if ((Text(pr, "product_id") ?? Text(pr, "name")) is { Length: > 0 } pk && OptDec(pr, "cogs") is { } pc)
                profitCogs[pk] = pc;
        var rows = RowsAny(tables, "top_products_by_revenue", "top_by_revenue")
            .Where(r => !string.IsNullOrWhiteSpace(Text(r, "name")))
            .Select(r =>
            {
                var id = Text(r, "product_id");
                var cogs = OptDec(r, "cogs") ?? (profitCogs.TryGetValue(id is { Length: > 0 } ? id : Text(r, "name")!, out var pc) ? pc : (decimal?)null);
                return new ProductRow(id, Text(r, "name")!, (Text(r, "category") ?? "").Trim(),
                    Num(r, "qty_sold"), Dec(r, "revenue"), Dec(r, "purchase_price"), Num(r, "current_stock"), cogs,
                    Weighed: IsWeighedStockRow(r, id ?? ""), // 2026-12-24 (аудит владельца №12, п. 1): весовой ли товар — для «Продано, кг»
                    Unit: Text(r, "unit") is { Length: > 0 } u ? u.Trim() : id is { Length: > 0 } ? UnitById?.Invoke(id) ?? "" : ""); // 2026-12-24 (аудит №13, п. 3)
            })
            .ToList();
        // себестоимость категорий: categories_performance[].cost (cost_basis — на чём она посчитана); нет — по товарам
        var catCost = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in Rows(tables, "categories_performance"))
            if (OptDec(r, "cost") is { } cc && (Text(r, "category_id") ?? (Text(r, "category") ?? "").Trim()) is { Length: > 0 } ck)
                catCost[ck] = cc;
        var cats = RowsAny(tables, "categories", "categories_performance")
            .Select(r =>
            {
                var cid = Text(r, "category_id");
                var cname = (Text(r, "category") ?? "").Trim();
                decimal? cost = OptDec(r, "cost") ?? (cid is { Length: > 0 } && catCost.TryGetValue(cid, out var k1) ? k1 : cname.Length > 0 && catCost.TryGetValue(cname, out var k2) ? k2 : (decimal?)null);
                return (Id: cid, Name: cname, Revenue: Dec(r, "revenue"), Qty: Num(r, "qty_sold"), Receipts: (int)Math.Round(Num(r, "transactions")), Cost: cost);
            })
            .ToList();
        // со «всеми» строками список не обрезан; если сервер всё же отдал меньше (выручка товаров заметно ниже выручки категорий) — пометка «неполный»
        var rowsRevenue = rows.Sum(r => r.Revenue);
        var catsRevenue = cats.Sum(c => c.Revenue);
        return new ProductsReport(rows, cats, catsRevenue > 0 && rowsRevenue < catsRevenue * 0.97m);
    }

    internal static Totals Sum(ProductsReport r, Func<string?, string, bool> pickCat, Func<string, bool> pickProd)
    {
        var cats = r.Categories.Where(c => pickCat(c.Id, c.Name)).ToList();
        var rows = r.Rows.Where(p => pickProd(p.Category)).ToList();
        // Выручка/штуки/чеки категории — из таблицы categories (полная). 2026-12-20 (ответ Умара): себестоимость — cost категорий сервера (categories_performance), если он есть у всех выбранных;
        // иначе по товарам: cogs сервера, а где его нет — закупка карточки СЕЙЧАС (≈).
        var revenue = cats.Sum(c => c.Revenue);
        var qty = cats.Sum(c => c.Qty);
        // 2026-12-22: cost = 0 у категории с выручкой — «не посчитано» (то же правило, что cogs = 0 у товара), идём по товарам
        if (cats.Count > 0 && cats.All(c => c.Cost is { } k && (k > 0m || c.Revenue <= 0m)))
            return new Totals(revenue, cats.Sum(c => c.Cost!.Value), qty, cats.Sum(c => c.Receipts), 1.0);
        var cost = rows.Where(p => p.HasCost).Sum(p => p.Cost);
        var covered = rows.Where(p => p.HasCost).Sum(p => p.Revenue);
        var rowsRevenue = rows.Sum(p => p.Revenue);
        var approx = rows.Any(p => p.CostApprox);
        // Товары без закупочной цены: себестоимость неизвестна — не считаем её нулём, а показываем покрытие.
        double coverage = rowsRevenue > 0 ? (double)(covered / rowsRevenue) : 1;
        if (revenue > 0 && rowsRevenue < revenue * 0.97m)
            coverage *= (double)(rowsRevenue / revenue);
        // 2026-12-22 (повторный аудит 22.12, п. 1): покрытие неполное — прибыль считается по выручке товаров с известной себестоимостью (CostRevenue), а не по всей
        return new Totals(revenue, cost, qty, cats.Sum(c => c.Receipts), coverage, approx, coverage >= FullCoverage ? null : covered);
    }

    /// <summary>Собирает отчёт. <paramref name="picked"/> пусто — все категории. null — нет связи с сервером.</summary>
    public static async Task<CategoryAnalyticsData?> BuildAsync(DateTime from, DateTime to, IReadOnlyList<Node> nodes, IReadOnlyCollection<string> picked, CancellationToken ct)
    {
        from = from.Date;
        to = to.Date;
        var days = Math.Max(1, (int)(to - from).TotalDays + 1);
        var prevTo = from.AddDays(-1);
        var prevFrom = prevTo.AddDays(-(days - 1));

        // 2026-12-22 (повторный аудит 22.12, п. 10): текущий и прошлый период — одновременно, а не один за другим
        var currentTask = LoadProductsAsync(from, to, ct);
        var previousTask = LoadProductsAsync(prevFrom, prevTo, ct);
        var current = await currentTask.ConfigureAwait(false);
        if (current is null)
            return null;
        var previous = await previousTask.ConfigureAwait(false);

        var ids = Expand(nodes, picked);
        var names = nodes.Where(n => ids.Contains(n.Id)).Select(n => n.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var none = ids.Contains(NoneId);
        // Выбор: по id в таблице categories; у товаров — по названию категории (в строке товара id нет). «Без категории» — id null.
        bool PickCat(string? id, string name) => ids.Count == 0 || (id != null ? ids.Contains(id) : none);
        bool PickProd(string name) => ids.Count == 0 || (string.IsNullOrEmpty(name) ? none : names.Contains(name));
        bool All(string? id, string name) => true;
        bool AllProd(string name) => true;
        var cur = Sum(current, PickCat, PickProd);
        var company = Sum(current, All, AllProd);
        var prev = previous is null ? Totals.Empty : Sum(previous, PickCat, PickProd);
        var companyPrev = previous is null ? Totals.Empty : Sum(previous, All, AllProd);
        // 2026-12-23 (фото владельца 22.12): итоги магазина — из отчёта сервера (те же, что верхние плитки), за оба периода, одновременно
        Dictionary<string, string> SalesQuery(DateTime f, DateTime t) => new() { ["tab"] = "sales", ["period_start"] = D(f), ["period_end"] = D(t) };
        var salesTask = GetAsync("api/main/analytics/market/", SalesQuery(from, to), ct);
        var salesPrevTask = GetAsync("api/main/analytics/market/", SalesQuery(prevFrom, prevTo), ct);
        // 2026-12-23 (ответ бэкенда #0018a): деньги категорий — ABC по прибыли (все категории, без лимита), тот же период и те же параметры, что pnl
        Dictionary<string, string> AbcQuery(DateTime f, DateTime t)
        {
            var q = PnlQuery(f, t);
            q["tab"] = "abc";
            q["by"] = "category";
            q["metric"] = "profit";
            return q;
        }
        // 2026-12-23 (выкатка сервера 24.12, признак pnl_by_category): разрез по категориям — из самого отчёта прибылей (через общий кэш pnl), ABC — только если он не ответил
        Dictionary<string, string> PnlByCategoryQuery(DateTime f, DateTime t)
        {
            var q = PnlQuery(f, t);
            q["by"] = "category";
            return q;
        }
        var pnlByCategory = Api.ServerCapabilities.Has(Api.ServerCapabilities.PnlByCategory);
        var catTask = pnlByCategory ? GetAsync(PnlCache.Path, PnlByCategoryQuery(from, to), ct) : Task.FromResult<JsonElement?>(null);
        var catPrevTask = pnlByCategory ? GetAsync(PnlCache.Path, PnlByCategoryQuery(prevFrom, prevTo), ct) : Task.FromResult<JsonElement?>(null);
        // 2026-12-24 (независимый аудит владельца №10, п. 1): итог для сверки строк by=category — ОБЫЧНЫЙ pnl (тот, что показывают «Финансы», общий кэш PnlCache),
        // а не revenue того же ответа by=category: иначе ответ сверялся сам с собой и другая выборка сервера проходила проверку. «Финансы» его уже скачали — лишнего запроса нет.
        var pnlTask = GetAsync(PnlCache.Path, PnlQuery(from, to), ct);
        var pnlPrevTask = GetAsync(PnlCache.Path, PnlQuery(prevFrom, prevTo), ct);
        var abcTask = pnlByCategory ? Task.FromResult<JsonElement?>(null) : GetAsync("api/main/analytics/market/", AbcQuery(from, to), ct);
        var abcPrevTask = pnlByCategory ? Task.FromResult<JsonElement?>(null) : GetAsync("api/main/analytics/market/", AbcQuery(prevFrom, prevTo), ct);
        await Task.WhenAll(salesTask, salesPrevTask, pnlTask, pnlPrevTask, abcTask, abcPrevTask, catTask, catPrevTask).ConfigureAwait(false);
        var fromPnl = CheckedPnlCategories(ParsePnlCategories(catTask.Result), pnlTask.Result); // 2026-12-23 (аудит №8): только если Σ строк = итог
        var fromPnlPrev = CheckedPnlCategories(ParsePnlCategories(catPrevTask.Result), pnlPrevTask.Result);
        if (pnlByCategory && (fromPnl is null || fromPnlPrev is null))
        {
            // признак есть, а строк не разобрали — прежний путь ABC (только недостающий период)
            if (fromPnl is null)
                abcTask = GetAsync("api/main/analytics/market/", AbcQuery(from, to), ct);
            if (fromPnlPrev is null)
                abcPrevTask = GetAsync("api/main/analytics/market/", AbcQuery(prevFrom, prevTo), ct);
            await Task.WhenAll(abcTask, abcPrevTask).ConfigureAwait(false);
        }
        var server = ParseServerFigures(salesTask.Result, pnlTask.Result);
        var serverPrev = ParseServerFigures(salesPrevTask.Result, pnlPrevTask.Result);
        var categoriesGross = company.CostShown ? company.Gross : (decimal?)null;
        company = WithServer(company, server);
        if (previous is not null)
            companyPrev = WithServer(companyPrev, serverPrev);
        if (ids.Count == 0)
        {
            cur = company;
            prev = companyPrev;
        }
        // 2026-12-23 (ответ бэкенда #0018a): ABC по прибыли ответил — деньги категорий из него (точные, без «≈»); не ответил — прежний запасной путь
        var abc = fromPnl ?? ParseAbcCategories(abcTask.Result);
        var abcPrev = fromPnlPrev ?? ParseAbcCategories(abcPrevTask.Result);
        if (abc is not null)
        {
            cur = FromAbcItems(cur, abc, ids.Count == 0 ? All : PickCat);
            company = FromAbcItems(company, abc, All);
        }
        if (abcPrev is not null && previous is not null)
        {
            prev = FromAbcItems(prev, abcPrev, ids.Count == 0 ? All : PickCat);
            companyPrev = FromAbcItems(companyPrev, abcPrev, All);
        }
        var abcSummary = abc is null ? null : Reconcile(abc, pnlTask.Result);
        var receiptsMayRepeat = ids.Count > 0 && current.Categories.Count(c => PickCat(c.Id, c.Name) && c.Receipts > 0) > 1;
        // Расходы магазина (pnl).
        decimal? opex = null;
        double? pnlMargin = null;
        var pnl = pnlTask.Result;
        if (pnl is { } p && p.ValueKind == JsonValueKind.Object)
        {
            if (p.TryGetProperty("opex", out var o))
                opex = OptDec(o, "total"); // 2026-12-22: null — «не ответил», а не 0
            pnlMargin = OptNum(p, "margin_percent");
        }

        // Склад выбранных категорий.
        var stockCost = 0m;
        var stockQty = 0.0;
        var stockKnown = false;
        var stockCostKnown = true;
        var stockIds = new Dictionary<string, (string Name, double Qty)>();
        var stockWeighed = new HashSet<string>(); // 2026-12-24 (аудит владельца №11, п. 3): весовые товары остатка — кг отдельно от штук
        var queries = ids.Count == 0 ? new List<string?> { null } : ids.Where(i => i != NoneId).Cast<string?>().ToList();
        // 2026-12-22 (повторный аудит 22.12, п. 10): склад категорий — по 4 запроса одновременно, а не по одному
        using var gate = new SemaphoreSlim(4);
        var stocks = await Task.WhenAll(queries.Select(async id =>
        {
            var q = new Dictionary<string, string> { ["tab"] = "stock", ["period_start"] = D(from), ["period_end"] = D(to) };
            if (id != null)
                q["category"] = id;
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try { return await GetAsync("api/main/analytics/market/", q, ct).ConfigureAwait(false); }
            finally { gate.Release(); }
        })).ConfigureAwait(false);
        // 2026-12-23 (аудит владельца №8, деньги п. 3): уходят запросы и по родителю, и по его подкатегориям. Если сервер по родителю уже отдаёт товары подкатегорий
        // (товары подкатегории — подмножество товаров родителя), её ответ в сумму не идёт — иначе «Склад» удваивался. Сервер подкатегории не включает — складываем, как раньше.
        DropNestedStocks(queries, stocks, nodes);
        foreach (var stock in stocks)
        {
            if (stock is not { } s || s.ValueKind != JsonValueKind.Object)
                continue;
            stockKnown = true;
            if (s.TryGetProperty("cards", out var cards))
            {
                // 2026-12-22: inventory_value = null (нет права видеть закупку) — «неизвестно», а не 0
                if (OptDec(cards, "inventory_value") is { } iv)
                    stockCost += iv;
                else
                    stockCostKnown = false;
                stockQty += Num(cards, "total_stock_quantity");
            }
            if (s.TryGetProperty("tables", out var st))
            {
                foreach (var r in Rows(st, "products_stock"))
                {
                    var pid = Text(r, "id");
                    if (pid != null && Text(r, "kind") is null or "product")
                    {
                        stockIds[pid] = (Text(r, "name") ?? "", Num(r, "quantity"));
                        if (IsWeighedStockRow(r, pid))
                            stockWeighed.Add(pid);
                    }
                }
            }
        }

        var soldIds = current.Rows.Where(r => PickProd(r.Category) && r.ProductId != null && r.Qty > 0).Select(r => r.ProductId!).ToHashSet();
        var notSold = stockIds.Where(kv => !soldIds.Contains(kv.Key) && kv.Value.Qty > 0)
            .OrderByDescending(kv => kv.Value.Qty).ToList();

        string title = ids.Count == 0 ? "" : string.Join(", ", picked.Select(i => i == NoneId ? "—" : nodes.FirstOrDefault(n => n.Id == i)?.Name ?? i));

        return new CategoryAnalyticsData
        {
            From = from, To = to, PrevFrom = prevFrom, PrevTo = prevTo,
            Nodes = nodes, SelectedIds = ids, SelectionTitle = title,
            Current = cur, Previous = prev, Company = company, CompanyPrevious = companyPrev, PreviousFailed = previous is null || (abc is not null && abcPrev is null), // 2026-12-23 (аудит владельца №4): ABC прошлого периода не ответил — его база другая (без долга), сравнения нет
            Opex = opex, CompanyPnlMarginPct = pnlMargin,
            CategoriesFromPnl = fromPnl is not null, // 2026-12-23 (выкатка 24.12): pnl_by_category
            CategoriesGross = categoriesGross, ReportGross = server?.Gross, ReceiptsMayRepeat = receiptsMayRepeat, AbcSummary = abcSummary,
            PaidRevenue = server is { FromPnl: false } ? server.Revenue : null, // 2026-12-23 (аудит владельца №4, п. 1): выручка плитки «Выручка и оплаты» — для сведения числом
            StockKnown = stockKnown, StockCost = stockCost, StockCostKnown = stockCostKnown, StockQty = stockQty, StockProducts = stockIds.Count,
            // 2026-12-24 (аудит владельца №11, п. 3): шт и кг раздельно; строк товаров нет, а остаток есть — разделить нельзя («—»)
            StockPieces = SumStock(stockIds, stockWeighed, weighed: false), StockKg = SumStock(stockIds, stockWeighed, weighed: true),
            StockSplitKnown = stockIds.Count > 0 || stockQty == 0,
            // 2026-12-24 (аудит владельца №12, п. 1): «Продано» — шт. и кг раздельно (как остаток)
            Sold = SplitSold(current, PickProd, cur.Qty), SoldPrevious = SplitSold(previous, PickProd, prev.Qty),
            Top = current.Rows.Where(r => PickProd(r.Category) && r.Revenue > 0).OrderByDescending(r => r.Revenue).Take(10).ToList(),
            NotSold = notSold.Take(10).Select(kv => new StockRow(kv.Value.Name, kv.Value.Qty)).ToList(),
            NotSoldTotal = notSold.Count,
            Truncated = current.Truncated,
        };
    }
}
