using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-12-22 (ТЗ «Туши по описанию владельца», п. 9): часть туши из ответа <c>GET api/main/carcasses/{id}/</c> (ответ сервера на #0013a): товар, вес части (qty), продано (sold, кг), остаток (left),
/// выручка (revenue), средняя цена (avg_price), списано (written_off), брак (defect), перемещено (moved), возврат поставщику (returned_to_supplier). Любое число может не прийти — null.</summary>
public sealed record MeatCarcassPartFigures(
    string ProductId,
    string Name,
    decimal? Qty,
    decimal? SoldKg,
    decimal? LeftKg,
    decimal? Revenue,
    decimal? AvgPrice,
    decimal? WrittenOff,
    decimal? Defect,
    decimal? Moved,
    decimal? Returned,
    // 2026-12-23 (выкатка сервера 24.12): parts[] детали туши несут себестоимость и прибыль товара (по закупке ИМЕННО этой туши) — null, если сервер не прислал (старый сервер)
    decimal? Cost = null,
    decimal? Profit = null);

/// <summary>2026-12-23 (выкатка сервера 24.12): строка days[] детали туши — день, товар (может не прийти), кг, выручка, себестоимость, прибыль.</summary>
public sealed record MeatCarcassServerDay(DateTime Day, string Product, decimal Kg, decimal Revenue, decimal? Cost, decimal? Profit);

/// <summary>2026-12-22: туша с частями (шапка — как в списке, <see cref="MeatCarcassFigures"/>).</summary>
/// <param name="PartsUnknown">2026-12-22 (ревью Н-27): детали туши не загрузились (сбой или сверх лимита) — части только из шапки, продаж по товарам нет; показывать не «0 кг», а «детали не загрузились».</param>
/// <param name="Days">2026-12-23 (выкатка сервера 24.12): days[] детали туши; null — сервер не прислал (старый сервер, «По дням» — из чеков).</param>
public sealed record MeatCarcassDetail(MeatCarcassFigures Head, IReadOnlyList<MeatCarcassPartFigures> Parts, bool PartsUnknown = false, IReadOnlyList<MeatCarcassServerDay>? Days = null);

/// <summary>2026-12-22: терпимый разбор <c>GET api/main/carcasses/{id}/</c>: сама туша или обёртка {data|carcass|result: {...}}; часть — число или строка с числом, несколько вероятных имён;
/// товар части — строкой (id) или объектом {id, name}. Ничего не падает: непонятное пропускается.</summary>
public static class MeatCarcassDetailParser
{
    public static MeatCarcassDetail? Parse(JsonElement root)
    {
        var el = root;
        if (el.ValueKind == JsonValueKind.Object && !el.TryGetProperty("id", out _))
            foreach (var name in new[] { "data", "carcass", "result" })
                if (root.TryGetProperty(name, out var inner) && inner.ValueKind == JsonValueKind.Object)
                {
                    el = inner;
                    break;
                }
        if (MeatCarcassParser.ParseOne(el) is not { } head)
            return null;
        return new MeatCarcassDetail(head, PartsOf(el), Days: DaysOf(el));
    }

    /// <summary>2026-12-23 (выкатка сервера 24.12): days[] — день (date | day), кг (kg | qty | sold_kg), выручка (revenue | sum), себестоимость (cost | cogs), прибыль (profit | gross_profit);
    /// день с разбивкой по товарам (parts | items | products) даёт строку на каждый товар. Поля days нет или это не массив — null. Строка без даты пропускается.</summary>
    public static IReadOnlyList<MeatCarcassServerDay>? DaysOf(JsonElement carcass)
    {
        if (carcass.ValueKind != JsonValueKind.Object || !carcass.TryGetProperty("days", out var days) || days.ValueKind != JsonValueKind.Array)
            return null;
        var list = new List<MeatCarcassServerDay>();
        foreach (var d in days.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
        {
            var dayText = MeatCarcassParser.Str(d, "date", "day");
            if (dayText is null || !DateTime.TryParse(dayText.Length >= 10 ? dayText[..10] : dayText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                continue;
            JsonElement nested = default;
            foreach (var name in new[] { "parts", "items", "products" })
                if (d.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    nested = arr;
                    break;
                }
            if (nested.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in nested.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
                    list.Add(DayRow(day.Date, p));
            }
            else
                list.Add(DayRow(day.Date, d));
        }
        return list;
    }

    private static MeatCarcassServerDay DayRow(DateTime day, JsonElement o)
    {
        var name = MeatCarcassParser.Str(o, "product_name", "name", "title");
        if (name is null && o.TryGetProperty("product", out var product))
            name = product.ValueKind == JsonValueKind.Object ? MeatCarcassParser.Str(product, "name", "title") : MeatCarcassParser.Str(o, "product");
        return new MeatCarcassServerDay(day, name ?? "",
            MeatCarcassParser.Num(o, "kg", "qty", "sold_kg", "weight") ?? 0m,
            MeatCarcassParser.Num(o, "revenue", "sum", "amount") ?? 0m,
            MeatCarcassParser.Num(o, "cost", "cogs"),
            MeatCarcassParser.Num(o, "profit", "gross_profit"));
    }

    /// <summary>Из шапки списка (без запроса деталей): части только с весом — продажи по частям неизвестны.</summary>
    public static MeatCarcassDetail FromHead(MeatCarcassFigures head) =>
        new(head, head.Parts.Select(p => new MeatCarcassPartFigures("", p.Name, p.Kg, null, null, null, null, null, null, null, null)).ToList(), PartsUnknown: true);

    public static IReadOnlyList<MeatCarcassPartFigures> PartsOf(JsonElement carcass)
    {
        var list = new List<MeatCarcassPartFigures>();
        if (carcass.ValueKind != JsonValueKind.Object || !carcass.TryGetProperty("parts", out var array) || array.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var p in array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
        {
            var productId = MeatCarcassParser.Str(p, "product_id") ?? "";
            var name = MeatCarcassParser.Str(p, "product_name", "name", "title");
            if (p.TryGetProperty("product", out var product))
            {
                if (product.ValueKind == JsonValueKind.Object)
                {
                    productId = productId.Length > 0 ? productId : MeatCarcassParser.Str(product, "id", "uuid") ?? "";
                    name ??= MeatCarcassParser.Str(product, "name", "title");
                }
                else if (productId.Length == 0)
                    productId = MeatCarcassParser.Str(p, "product") ?? "";
            }
            name ??= productId.Length > 0 ? productId : "?";

            decimal? soldKg = null;
            decimal? revenue = MeatCarcassParser.Num(p, "revenue", "sold_revenue", "sum");
            if (p.TryGetProperty("sold", out var sold) && sold.ValueKind == JsonValueKind.Object)
            {
                soldKg = MeatCarcassParser.Num(sold, "kg", "qty", "weight");
                revenue ??= MeatCarcassParser.Num(sold, "revenue", "sum", "amount");
            }
            else
                soldKg = MeatCarcassParser.Num(p, "sold", "sold_kg", "sold_qty");
            decimal? left = p.TryGetProperty("left", out var l) && l.ValueKind == JsonValueKind.Object
                ? MeatCarcassParser.Num(l, "kg", "qty", "weight")
                : MeatCarcassParser.Num(p, "left", "left_kg", "remaining", "rest");

            list.Add(new MeatCarcassPartFigures(productId, name,
                MeatCarcassParser.Num(p, "qty", "kg", "weight", "weight_kg", "quantity"),
                soldKg, left, revenue,
                MeatCarcassParser.Num(p, "avg_price", "average_price"),
                MeatCarcassParser.Num(p, "written_off", "write_off", "writeoff"),
                MeatCarcassParser.Num(p, "defect", "defects"),
                MeatCarcassParser.Num(p, "moved", "transferred"),
                MeatCarcassParser.Num(p, "returned_to_supplier", "returned"),
                MeatCarcassParser.Num(p, "cost", "cogs"), // 2026-12-23 (выкатка 24.12): себестоимость и прибыль товара — с сервера
                MeatCarcassParser.Num(p, "profit", "gross_profit")));
        }
        return list;
    }
}

/// <summary>Строка «товар туши» отчёта: продано кг, выручка, себестоимость = продано × цена за кг ЭТОЙ туши, прибыль, остаток, списания/брак/перемещения/возврат.
/// Себестоимость и прибыль null — цена за кг туши неизвестна или нет права видеть закупку. <see cref="SharePercent"/> — доля проданного куска в проданном весе туши.</summary>
public sealed record MeatCarcassReportPart(
    string Name,
    decimal SoldKg,
    decimal? Revenue,
    decimal? Cost,
    decimal? Profit,
    decimal? LeftKg,
    decimal WrittenOffKg,
    decimal DefectKg,
    decimal MovedKg,
    decimal ReturnedKg,
    decimal? SharePercent);

/// <param name="CostFromServer">Себестоимость туши взята у сервера (sold.cost). 2026-12-22 (аудит 22.12, п. 1): раньше — только когда нет цены за кг; теперь сервер главнее всегда.</param>
/// <param name="PartsUnknown">2026-12-22 (ревью Н-27): детали туши не загрузились — цифры по товарам неизвестны (итог туши — из шапки, верный).</param>
/// <param name="ProfitFromServer">2026-12-22 (аудит 22.12, п. 1): прибыль туши — <c>profit</c> сервера (та же, что на вкладке «Мясо»). false — сервер не прислал: посчитана кассой
/// «выручка − себестоимость − потери − доп. расходы» и показывается с «≈».</param>
/// <param name="PartsGap">Прибыль туши − сумма прибыли товаров: потери разделки, списания, доп. расходы (и разница округления). null — разбивки по товарам нет.
/// Так разбивка по товарам сходится с итогом туши, а не спорит с ним.</param>
/// <param name="ExpensesTotal">Доп. расходы туши (expenses_total) — только с правом на закупку.</param>
public sealed record MeatCarcassReportRow(
    MeatCarcassFigures Head,
    IReadOnlyList<MeatCarcassReportPart> Parts,
    decimal SoldKg,
    decimal Revenue,
    decimal? Cost,
    decimal? Profit,
    decimal? LeftKg,
    decimal LossKg,
    bool CostFromServer,
    bool PartsUnknown = false,
    bool ProfitFromServer = false,
    decimal? PartsGap = null,
    decimal? ExpensesTotal = null,
    bool SalesUnknown = false)
{
    // 2026-12-23 (аудит владельца №4, п. 9): SalesUnknown — сервер не дал ни проданного, ни выручки туши (ни по шапке, ни по частям): «—», а не «0 кг / 0 сом», в итоги не входит.
    /// <summary>Есть себестоимость по товарам (известна цена за кг туши).</summary>
    public bool PartsCostKnown => Parts.Any(p => p.Cost is not null);
}

/// <summary>Сколько туш пришло в месяц (по дате прихода) и их общий вес.</summary>
/// <param name="WeightKg">2026-12-23 (аудит владельца №3, п. 7): null — вес не пришёл ни у одной туши месяца («—», а не ложные «0 кг»).</param>
/// <param name="WeightMissing">туш месяца без веса — вес сложен без них.</param>
public sealed record MeatCarcassMonth(int Year, int Month, int Count, decimal? WeightKg, int WeightMissing = 0)
{
    public string Title => new DateTime(Year, Month, 1).ToString("MMMM yyyy", CultureInfo.CurrentUICulture);
}

/// <param name="Cost">null — себестоимость не известна ни по одной туше или нет права видеть закупку.</param>
/// <param name="Profit">2026-12-22 (аудит 22.12, п. 1): прибыль — сумма прибыли туш так, как её считает сервер (поле <c>profit</c>; то же число, что на вкладке «Мясо»).
/// Было «валовая прибыль» = выручка − себестоимость проданного — без потерь разделки, списаний и доп. расходов, и она расходилась с вкладкой «Мясо».</param>
/// <param name="LossAndExpenses">Выручка − себестоимость − прибыль (по тушам с известной прибылью): потери разделки, списания, доп. расходы. null — посчитать нельзя.</param>
/// <param name="ProfitApprox">Туш, у которых сервер прибыль не прислал (касса посчитала сама, «≈»).</param>
/// <param name="Truncated">Деталей туш больше лимита — часть туш показана без разбивки по товарам.</param>
/// <param name="WithoutCost">2026-12-22 (ревью Н-28): туш без известной прибыли — себестоимость и прибыль посчитаны без них (≈), выручка — по всем.</param>
/// <param name="RevenueWithoutCost">Выручка этих туш (в прибыль не вошла).</param>
public sealed record MeatCarcassReport(
    IReadOnlyList<MeatCarcassReportRow> Rows,
    int Count,
    decimal SoldKg,
    decimal Revenue,
    decimal? Cost,
    decimal? Profit,
    IReadOnlyList<MeatCarcassMonth> Months,
    bool Truncated,
    int WithoutCost = 0,
    decimal RevenueWithoutCost = 0m,
    decimal? LossAndExpenses = null,
    int ProfitApprox = 0,
    int SalesMissing = 0,
    int CostMissing = 0);
// 2026-12-23 (аудит владельца №4, п. 9): SalesMissing — туш без данных о продажах (не вошли в «Продано»/«Выручку» как 0, на экране «без N туш»);
// CostMissing — туш с прибылью, но без себестоимости («Себестоимость» сложена по меньшему набору — тоже «без N туш»).

/// <summary>Вход отчёта «По тушам»: туши с частями (null — модуль выключен/нет связи) и признак «не все детали получены».</summary>
public sealed record MeatCarcassReportInput(IReadOnlyList<MeatCarcassDetail>? Carcasses, bool Truncated = false);

/// <summary>2026-12-22 (ТЗ «Туши по описанию владельца», п. 9): отчёт «По тушам» — как «по категориям»: итог (выручка, себестоимость, прибыль туш с сервера), по туше — товары.
/// Себестоимость товара = продано кг × закупочная цена за кг ИМЕННО этой туши (у каждой туши своя цена). Итог туши (продано, выручка, себестоимость, прибыль) — с сервера, как на вкладке «Мясо»;
/// разница между прибылью туши и суммой прибыли товаров — отдельной строкой (потери разделки, списания, доп. расходы). Весь счёт в decimal, деньги до копеек «от нуля».
/// Цифры по туше — за всё время туши (сервер по датам не режет); туши отбираются как в блоке «Туши» (<see cref="MeatReportBuilder.BuildCarcasses"/>): пришедшие в период и ещё открытые.</summary>
public static class MeatCarcassReportBuilder
{
    public static MeatCarcassReport Build(IReadOnlyList<MeatCarcassDetail> all, DateTime from, DateTime to, bool canSeePurchase, bool truncated = false)
    {
        var picked = all
            .Where(c => c.Head.IsOpen || c.Head.Date is null || (c.Head.Date.Value.Date >= from.Date && c.Head.Date.Value.Date <= to.Date))
            .OrderByDescending(c => c.Head.Date ?? DateTime.MinValue)
            .ThenBy(c => c.Head.Number, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var rows = picked.Select(c => Row(c, canSeePurchase)).ToList();

        // 2026-12-22 (аудит 22.12, п. 1): итог — по прибыли туш (сервер), а не «выручка − продано × цена за кг»; туши без известной прибыли — отдельно («≈ без N туш»)
        var known = rows.Where(r => r.Profit is not null).ToList();
        decimal? profit = canSeePurchase && known.Count > 0 ? MeatReportBuilder.Money(known.Sum(r => r.Profit!.Value)) : null;
        var costRows = known.Where(r => r.Cost is not null).ToList();
        decimal? cost = profit is not null && costRows.Count > 0 ? MeatReportBuilder.Money(costRows.Sum(r => r.Cost!.Value)) : null;
        var costMissing = cost is null ? 0 : known.Count - costRows.Count;
        // 2026-12-23 (аудит владельца №4, п. 9): туши без данных о продажах в итоги не входят нулями
        var sold = rows.Where(r => !r.SalesUnknown).ToList();
        var salesMissing = rows.Count - sold.Count;
        var revenue = MeatReportBuilder.Money(sold.Sum(r => r.Revenue));
        // потери и доп. расходы — то, что отделяет «выручка − себестоимость» от прибыли сервера; только когда у всех туш с прибылью известна себестоимость
        decimal? lossAndExpenses = profit is { } pf && cost is { } cs && costRows.Count == known.Count ? MeatReportBuilder.Money(known.Sum(r => r.Revenue) - cs - pf) : null;
        // 2026-12-22 (ревью Н-28): выручка — по всем тушам, себестоимость и прибыль — без туш с неизвестной прибылью: на экране «≈ без N туш»
        // 2026-12-23 (аудит владельца №5): туши без данных о продажах уже посчитаны в salesMissing — во «без N туш» прибыли их не считаем второй раз
        var withoutCost = profit is null ? 0 : rows.Count(r => r.Profit is null && !r.SalesUnknown);
        var revenueWithoutCost = withoutCost > 0 ? MeatReportBuilder.Money(rows.Where(r => r.Profit is null && !r.SalesUnknown).Sum(r => r.Revenue)) : 0m;
        var approx = profit is null ? 0 : known.Count(r => !r.ProfitFromServer);

        // туш за месяц — по дате прихода, месяцы периода (с 1-го числа месяца начала)
        var monthStart = new DateTime(from.Year, from.Month, 1);
        var months = all
            .Where(c => c.Head.Date is { } d && d.Date >= monthStart && d.Date <= to.Date)
            .GroupBy(c => (c.Head.Date!.Value.Year, c.Head.Date!.Value.Month))
            .OrderByDescending(g => g.Key.Year).ThenByDescending(g => g.Key.Month)
            .Select(g => new MeatCarcassMonth(g.Key.Year, g.Key.Month, g.Count(),
                g.Any(c => c.Head.WeightKg is not null) ? g.Sum(c => c.Head.WeightKg ?? 0m) : null, g.Count(c => c.Head.WeightKg is null)))
            .ToList();

        return new MeatCarcassReport(rows, rows.Count, sold.Sum(r => r.SoldKg), revenue, cost, profit, months, truncated, withoutCost, revenueWithoutCost, lossAndExpenses, approx, salesMissing, costMissing);
    }

    public static MeatCarcassReportRow Row(MeatCarcassDetail c, bool canSeePurchase)
    {
        var price = canSeePurchase && c.Head.PricePerKg is > 0m ? c.Head.PricePerKg : null;
        var soldTotal = c.Parts.Sum(p => Math.Max(0m, p.SoldKg ?? 0m));
        var parts = new List<MeatCarcassReportPart>();
        foreach (var p in c.Parts)
        {
            var sold = p.SoldKg ?? 0m;
            var revenue = p.Revenue ?? (p.AvgPrice is { } avg && sold != 0m ? MeatReportBuilder.Money(avg * sold) : null);
            // 2026-12-23 (выкатка сервера 24.12): сервер прислал себестоимость/прибыль товара — берём их (по закупке той туши, с которой ушло мясо); нет — как раньше
            decimal? cost = !canSeePurchase ? null : p.Cost is { } serverCost ? MeatReportBuilder.Money(serverCost) : price is { } pr ? MeatReportBuilder.Money(sold * pr) : null;
            decimal? profit = !canSeePurchase ? null : p.Profit is { } serverProfit ? MeatReportBuilder.Money(serverProfit) : cost is { } cs && revenue is { } rv ? MeatReportBuilder.Money(rv - cs) : null;
            decimal? share = soldTotal > 0m ? Math.Round(Math.Max(0m, sold) / soldTotal * 100m, 1, MidpointRounding.AwayFromZero) : null;
            parts.Add(new MeatCarcassReportPart(p.Name, sold, revenue is { } r ? MeatReportBuilder.Money(r) : null, cost, profit, p.LeftKg,
                p.WrittenOff ?? 0m, p.Defect ?? 0m, p.Moved ?? 0m, p.Returned ?? 0m, share));
        }
        parts = parts.OrderByDescending(p => p.SoldKg).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        var hasPartSales = c.Parts.Any(p => p.SoldKg is not null || p.Revenue is not null);
        // 2026-12-22 (аудит 22.12, п. 1): итог туши — цифры сервера (sold.kg / sold.revenue / sold.cost / profit), как на вкладке «Мясо»; товары — пояснение к нему
        var soldKg = c.Head.SoldKg ?? (hasPartSales ? parts.Sum(p => p.SoldKg) : 0m);
        var rowRevenue = c.Head.SoldRevenue ?? (hasPartSales && parts.Any(p => p.Revenue is not null) ? parts.Sum(p => p.Revenue ?? 0m) : 0m);
        decimal? rowCost = null;
        var fromServer = false;
        if (canSeePurchase)
        {
            if (c.Head.SoldCost is { } sc)
            {
                rowCost = sc;
                fromServer = true;
            }
            else if (price is { } pp)
                rowCost = MeatReportBuilder.Money(soldKg * pp);
        }
        decimal? rowProfit = null;
        var profitFromServer = false;
        if (canSeePurchase)
        {
            if (c.Head.Profit is { } sp)
            {
                rowProfit = MeatReportBuilder.Money(sp);
                profitFromServer = true;
            }
            else if (rowCost is { } rc)
                // сервер прибыль не прислал — считаем как он: выручка − себестоимость − потери (в сомах) − доп. расходы; на экране «≈»
                rowProfit = MeatReportBuilder.Money(rowRevenue - rc - (c.Head.LossCost ?? 0m) - (c.Head.ExpensesTotal ?? 0m));
        }
        // разница «прибыль туши − сумма прибыли товаров» — отдельной строкой, чтобы разбивка сходилась с итогом
        decimal? gap = rowProfit is { } rp && hasPartSales && parts.Count > 0 && parts.Where(p => p.SoldKg != 0m || p.Revenue is not null).All(p => p.Profit is not null)
            ? MeatReportBuilder.Money(rp - parts.Sum(p => p.Profit ?? 0m))
            : null;
        decimal? left = c.Parts.Any(p => p.LeftKg is not null) ? c.Parts.Sum(p => p.LeftKg ?? 0m) : c.Head.LeftKg;
        var loss = parts.Sum(p => p.WrittenOffKg + p.DefectKg);
        // 2026-12-22 (ревью Н-27): детали не загрузились и продаж по частям нет — товары помечаются «детали не загрузились», а не «0 кг / 0»
        return new MeatCarcassReportRow(c.Head, parts, soldKg, MeatReportBuilder.Money(rowRevenue), rowCost, rowProfit, left, loss, fromServer, c.PartsUnknown && !hasPartSales,
            profitFromServer, gap, canSeePurchase ? c.Head.ExpensesTotal : null,
            SalesUnknown: c.Head.SoldKg is null && c.Head.SoldRevenue is null && !hasPartSales); // 2026-12-23 (аудит владельца №4, п. 9)
    }
}

/// <summary>Продажа куска туши за день: день, партия (lot_no «ТУША-N»), товар, кг, выручка (доля строки чека по весу), себестоимость (qty × unit_cost партии).</summary>
public sealed record MeatCarcassDayRow(DateTime Day, string Lot, string Product, decimal Kg, decimal Revenue, decimal? Cost)
{
    public decimal? Profit => Cost is { } c ? MeatReportBuilder.Money(Revenue - c) : null;
}

/// <param name="AllocationsSeen">Хоть в одной строке чека сервер прислал allocations — иначе разбивку по дням сделать нельзя («сервер пока не отдаёт»).</param>
/// <param name="Truncated">Чеков за период больше лимита — учтены самые свежие.</param>
/// <param name="Failed">2026-12-22 (ревью Н-29): чеков, чей состав не загрузился (пропущены) — на экране «не загружено N чеков», иначе день выглядел бы полным.</param>
/// <param name="Interrupted">2026-12-23 (аудит владельца №6, п. 1): загрузка остановлена (кнопка «Остановить» или обрыв связи) — дни собраны по уже скачанным чекам, отчёт неполный.</param>
/// <param name="Planned">2026-12-23: сколько чеков собирались скачать (для «загружено N из M»).</param>
public sealed record MeatCarcassDays(IReadOnlyList<MeatCarcassDayRow> Rows, bool AllocationsSeen, int SalesRead, bool Truncated, int Failed = 0, bool Interrupted = false, int Planned = 0)
{
    public static readonly MeatCarcassDays Empty = new([], false, 0, false);
}

/// <summary>Чек для разбивки по дням: время продажи (местное), ответ <c>GET pos/sales/{id}/</c>, частично возвращён, в долг.</summary>
public sealed record MeatCarcassSaleInput(DateTime SoldAtLocal, JsonElement Sale, bool PartiallyReturned = false, bool OnCredit = false);

/// <summary>2026-12-22 (ТЗ «Туши по описанию владельца», п. 9 «по дням»): сервер по дням туши не режет и carcass_id в строках продаж не отдаёт, но в строке чека есть allocations[]
/// (batch_id, qty, unit_cost, lot_no), а у партий туши lot_no = «ТУША-N». По ним касса сама собирает «день → туша → товар». Возврат в строке вычитается тем же правилом, что в «Прибыли по партиям»
/// (<see cref="BatchProfit.SlicesOf"/>: обратный FIFO по allocations). Себестоимость — unit_cost партии, зафиксированный при продаже (у каждой туши свой).</summary>
public static class MeatCarcassDaysBuilder
{
    private static readonly string[] LotPrefixes = ["ТУША-", "ТУША ", "TUSHA-", "CARCASS-"];

    /// <summary>Партия — туша: номер начинается с «ТУША-» (как ставит сервер) или совпадает с номером известной туши.</summary>
    public static bool IsCarcassLot(string? lot, IReadOnlyCollection<string>? carcassNumbers)
    {
        var t = (lot ?? "").Trim();
        if (t.Length == 0)
            return false;
        if (LotPrefixes.Any(p => t.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            return true;
        return carcassNumbers is not null && carcassNumbers.Any(n => string.Equals((n ?? "").Trim(), t, StringComparison.OrdinalIgnoreCase));
    }

    /// <param name="carcassNumberById">2026-12-23 (выкатка сервера 24.12): строка чека (или её партия) несёт carcass_id — номер туши по id; null — показываем сам id.</param>
    public static MeatCarcassDays Build(IEnumerable<MeatCarcassSaleInput> sales, IReadOnlyCollection<string>? carcassNumbers, bool canSeePurchase, bool truncated = false,
        Func<string, string?>? carcassNumberById = null)
    {
        var acc = new Dictionary<(DateTime Day, string Lot, string Product), (decimal Kg, decimal Revenue, decimal Cost, bool CostUnknown)>();
        var seen = false;
        var read = 0;
        foreach (var s in sales)
        {
            read++;
            if (s.Sale.ValueKind != JsonValueKind.Object || !s.Sale.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                continue;
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // 2026-12-23 (выкатка сервера 24.12): carcass_id у строки чека (pos/sales/?allocations=1) или у её партии — туша известна и без номера «ТУША-N» в lot_no
            var lineCarcass = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var batchCarcass = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in items.EnumerateArray())
            {
                if (line.ValueKind != JsonValueKind.Object)
                    continue;
                if (line.TryGetProperty("allocations", out var al) && al.ValueKind == JsonValueKind.Array)
                {
                    seen = true;
                    foreach (var a in al.EnumerateArray())
                        if (a.ValueKind == JsonValueKind.Object && MeatCarcassParser.Str(a, "carcass_id") is { } ac && MeatCarcassParser.Str(a, "batch_id", "batch", "id") is { } ab)
                            batchCarcass.TryAdd(ab, ac);
                }
                if (MeatCarcassParser.Str(line, "carcass_id") is { } lc && CartDisplayHelper.TryProductId(line) is { Length: > 0 } lp)
                {
                    seen = true;
                    lineCarcass.TryAdd(lp, lc);
                }
                if (CartDisplayHelper.TryProductId(line) is { Length: > 0 } pid && !names.ContainsKey(pid))
                    names[pid] = MeatCarcassParser.Str(line, "product_name", "name", "title") ?? (line.TryGetProperty("product", out var pr) && pr.ValueKind == JsonValueKind.Object
                        ? MeatCarcassParser.Str(pr, "name", "title") : null) ?? pid;
            }
            foreach (var (pid, name) in names)
                foreach (var slice in BatchProfit.SlicesOf(s.Sale, pid, s.PartiallyReturned, s.OnCredit))
                {
                    var lineQty = slice.Qty;
                    foreach (var a in slice.Allocations)
                    {
                        if (a.Qty == 0)
                            continue;
                        var lot = (a.LotNo ?? "").Trim();
                        if (!IsCarcassLot(lot, carcassNumbers))
                        {
                            // 2026-12-23: партия не «ТУША-N», но сервер сказал, с какой туши (carcass_id партии или строки)
                            var cid = a.BatchId is { Length: > 0 } bid && batchCarcass.TryGetValue(bid, out var byBatch) ? byBatch
                                : lineCarcass.TryGetValue(pid, out var byLine) ? byLine : null;
                            if (cid is null)
                                continue;
                            lot = carcassNumberById?.Invoke(cid) is { Length: > 0 } number ? number : cid;
                        }
                        var kg = (decimal)a.Qty;
                        var revenue = lineQty != 0m ? slice.LineTotal * kg / lineQty : 0m;
                        var costKnown = canSeePurchase && a.UnitCost is > 0;
                        var cost = costKnown ? kg * (decimal)a.UnitCost!.Value : 0m;
                        var key = (s.SoldAtLocal.Date, lot, name);
                        acc.TryGetValue(key, out var prev);
                        acc[key] = (prev.Kg + kg, prev.Revenue + revenue, prev.Cost + cost, prev.CostUnknown || !costKnown);
                    }
                }
        }
        var rows = acc
            .Select(kv => new MeatCarcassDayRow(kv.Key.Day, kv.Key.Lot, kv.Key.Product, Math.Round(kv.Value.Kg, 3, MidpointRounding.AwayFromZero),
                MeatReportBuilder.Money(kv.Value.Revenue), kv.Value.CostUnknown ? null : MeatReportBuilder.Money(kv.Value.Cost)))
            .OrderByDescending(r => r.Day).ThenBy(r => r.Lot, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(r => r.Kg)
            .ToList();
        return new MeatCarcassDays(rows, seen, read, truncated);
    }

    /// <summary>2026-12-23 (выкатка сервера 24.12): «По дням» прямо из days[] деталей туш — без запроса на каждый чек. null — хоть у одной туши периода (с деталями) days нет
    /// или детали не загрузились (тогда — прежний путь по чекам). Дни вне периода [from; to] не входят. Партия строки — номер туши.</summary>
    public static MeatCarcassDays? FromServerDays(IReadOnlyList<MeatCarcassDetail> carcasses, DateTime from, DateTime to, bool canSeePurchase)
    {
        var picked = carcasses.Where(c => c.Head.IsOpen || c.Head.Date is null || (c.Head.Date.Value.Date >= from.Date && c.Head.Date.Value.Date <= to.Date)).ToList();
        if (picked.Count == 0 || picked.Any(c => c.PartsUnknown || c.Days is null))
            return null;
        var rows = new List<MeatCarcassDayRow>();
        foreach (var c in picked)
            foreach (var d in c.Days!.Where(d => d.Day >= from.Date && d.Day <= to.Date))
                rows.Add(new MeatCarcassDayRow(d.Day, c.Head.Number, d.Product, Math.Round(d.Kg, 3, MidpointRounding.AwayFromZero), MeatReportBuilder.Money(d.Revenue),
                    canSeePurchase && d.Cost is { } cost ? MeatReportBuilder.Money(cost) : null));
        rows = rows.OrderByDescending(r => r.Day).ThenBy(r => r.Lot, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(r => r.Kg).ToList();
        // SalesRead — не число чеков (их не качали), а «данные есть»: при 0 экран написал бы «за период чеков нет» вместо «с туш ничего не продано»
        return new MeatCarcassDays(rows, AllocationsSeen: true, SalesRead: Math.Max(1, rows.Count), Truncated: false);
    }

    /// <summary>Итог дня: кг, выручка, себестоимость (null — хоть у одной строки неизвестна).</summary>
    public static (decimal Kg, decimal Revenue, decimal? Cost) DayTotal(IEnumerable<MeatCarcassDayRow> rows)
    {
        var list = rows.ToList();
        decimal? cost = list.Count > 0 && list.All(r => r.Cost is not null) ? list.Sum(r => r.Cost!.Value) : null;
        return (list.Sum(r => r.Kg), list.Sum(r => r.Revenue), cost);
    }
}
