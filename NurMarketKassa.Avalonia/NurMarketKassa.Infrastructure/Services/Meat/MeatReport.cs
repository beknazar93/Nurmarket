using System.Globalization;

namespace NurMarketKassa.Services;

/// <summary>2026-12-20 (ТЗ «Мясной отдел», М4): период отчёта «Мясо» у владельца.</summary>
public enum MeatPeriodKind
{
    Today,
    Yesterday,
    Week,
    Month,
    Custom,
}

/// <summary>2026-12-20: даты периодов. «Неделя» — последние 7 дней по сегодня включительно, «Месяц» — с 1-го числа по сегодня; «Свой» — как выбрал владелец (перепутанные даты меняются местами).</summary>
public static class MeatPeriods
{
    public static (DateTime From, DateTime To) Resolve(MeatPeriodKind kind, DateTime today, DateTime? customFrom = null, DateTime? customTo = null)
    {
        var d = today.Date;
        switch (kind)
        {
            case MeatPeriodKind.Today:
                return (d, d);
            case MeatPeriodKind.Yesterday:
                return (d.AddDays(-1), d.AddDays(-1));
            case MeatPeriodKind.Week:
                return (d.AddDays(-6), d);
            case MeatPeriodKind.Month:
                return (new DateTime(d.Year, d.Month, 1), d);
            default:
                var from = (customFrom ?? d).Date;
                var to = (customTo ?? d).Date;
                return from <= to ? (from, to) : (to, from);
        }
    }

    public static string Title(MeatPeriodKind kind) => kind switch
    {
        MeatPeriodKind.Today => Tr.T("Сегодня", "Бүгүн", "Today", "Bugün", "Bugun"),
        MeatPeriodKind.Yesterday => Tr.T("Вчера", "Кечээ", "Yesterday", "Dün", "Kecha"),
        MeatPeriodKind.Week => Tr.T("Неделя", "Жума", "Week", "Hafta", "Hafta"),
        MeatPeriodKind.Month => Tr.T("Месяц", "Ай", "Month", "Ay", "Oy"),
        _ => Tr.T("Свой", "Өзүм тандайм", "Custom", "Özel", "Boshqa"),
    };
}

/// <summary>Товар каталога для отчёта «Мясо» (чистые данные: окно берёт их из каталога, тест подставляет свои).</summary>
public sealed record MeatProductInfo(string Id, string Name, string Category, bool Weighted, decimal Stock, decimal Purchase);

/// <summary>Продажа одного товара за период (строка серверного отчёта «Товары» или итог локальной истории). <paramref name="Purchase"/> — закупка за единицу (0 — не известна).</summary>
/// <remarks>2026-12-20 (ответ Умара): <paramref name="Cogs"/> — себестоимость проданного по этой строке (сервер, по чекам периода); null — нет (старый сервер / нет права), тогда прибыль по закупке <paramref name="Purchase"/> (ТЕКУЩАЯ цена карточки) и «≈».</remarks>
public sealed record MeatSaleLine(string? ProductId, string Name, decimal Qty, decimal Revenue, decimal Purchase, decimal? Cogs = null);

/// <param name="Sales">null — продажи не получены (нет связи); пустой список — продаж нет.</param>
/// <param name="Receipts">Число чеков с мясом; null — источник его не даёт (серверный отчёт «Товары» чеки по товарам не отдаёт).</param>
/// <param name="MeatCategories">Категории, отмеченные владельцем как «мясные» (настройки модуля). Пусто — владелец ещё не выбрал: цифры не показываем.</param>
/// <param name="Carcasses">null — модуль туш выключен или сервер не прислал.</param>
/// <param name="CanSeePurchase">Есть право видеть закупочные цены. Нет — закупка, себестоимость и прибыль в результате пустые.</param>
public sealed record MeatReportInput(
    IReadOnlyList<MeatProductInfo> Products,
    IReadOnlyList<MeatSaleLine>? Sales,
    int? Receipts,
    IReadOnlyCollection<string> MeatCategories,
    IReadOnlyList<MeatCarcassFigures>? Carcasses,
    bool CanSeePurchase);

public sealed record MeatSummary(decimal SoldKg, decimal Revenue, int? Receipts, decimal? AverageReceipt, decimal StockKg, decimal? StockCost);

/// <param name="Weighted">Весовой товар (количество — кг) или штучный (шт).</param>
/// <param name="ProfitApprox">Прибыль (хоть часть) посчитана по ТЕКУЩЕЙ закупке карточки, а не по себестоимости сервера — подписывается «≈».</param>
public sealed record MeatBestRow(string Name, bool Weighted, decimal Qty, decimal Revenue, decimal? Profit, bool ProfitApprox = false);

public enum MeatBestSort
{
    Revenue,
    Qty,
    Profit,
}

public sealed record MeatCarcassBlock(
    IReadOnlyList<MeatCarcassFigures> Rows,
    decimal? PurchaseSum,
    decimal? SoldKg,
    decimal? SoldRevenue,
    decimal? LossKg,
    decimal? LossCost,
    decimal? Profit,
    int TotalOnServer = 0)
{
    /// <summary>2026-12-23 (аудит владельца №3, п. 7): у скольких туш число неизвестно — итог по нему сложен без них («без N туш»), а не выдан за полный.</summary>
    public int Missing(Func<MeatCarcassFigures, decimal?> field) => Rows.Count(r => field(r) is null);

    /// <summary>2026-12-23 (независимый аудит владельца №7, п. б): итог сложен не по всем тушам (у N туш числа нет — нет прибыли/закупки) — перед числом «≈ », чтобы сумма не выглядела полной.</summary>
    public static string ApproxMark(int n) => n <= 0 ? "" : "≈ ";

    /// <summary>« (без N туш)» к итогу; все известны — пусто.</summary>
    public static string WithoutText(int n) => n <= 0 ? "" : Tr.T($" (без {n} туш)", $" ({n} союшсуз)", $" (without {n} carcasses)", $" ({n} karkas hariç)", $" ({n} ta tushasiz)");
}

/// <param name="SalesAvailable">false — продажи не получены (нет связи): цифры «Мяса» не показываем, а не рисуем нули.</param>
/// <param name="NoCategories">Мясные категории ещё не выбраны.</param>
public sealed record MeatReportResult(MeatSummary Summary, IReadOnlyList<MeatBestRow> Best, MeatCarcassBlock? Carcasses, bool SalesAvailable, bool NoCategories);

/// <summary>2026-12-20 (ТЗ «Мясной отдел», М4): чистая логика отчёта «Мясо» — без окна и сети, весь счёт в decimal.
/// Продажи берём как есть из источника (серверный отчёт «Товары» — тот же, что в ABC-анализе, <see cref="OwnerProductSales"/>); «мясное» — только то, что лежит в категориях, отмеченных владельцем.
/// Прибыль куска — как в «Разборе товара» (<c>ProductAnalyticsWindow</c>): выручка − количество × закупка; закупки нет — прибыли нет (пусто, не ноль).
/// Блок «Туши» — значения сервера (продано, остаток, потери, прибыль) без пересчёта; здесь они только отбираются по периоду и при отсутствии права скрываются.</summary>
public static class MeatReportBuilder
{
    public static string Norm(string? text) => (text ?? "").Trim();

    public static MeatReportResult Build(MeatReportInput input, DateTime fromLocal, DateTime toLocal)
    {
        var carcasses = BuildCarcasses(input.Carcasses, fromLocal.Date, toLocal.Date, input.CanSeePurchase);
        var categories = new HashSet<string>(input.MeatCategories.Select(Norm).Where(c => c.Length > 0), StringComparer.CurrentCultureIgnoreCase);
        if (categories.Count == 0)
            return new MeatReportResult(Empty, [], carcasses, input.Sales is not null, NoCategories: true);

        var meat = input.Products.Where(p => categories.Contains(Norm(p.Category))).ToList();
        var byId = new Dictionary<string, MeatProductInfo>(StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, MeatProductInfo>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var p in meat)
        {
            if (Norm(p.Id).Length > 0)
                byId.TryAdd(Norm(p.Id), p);
            if (Norm(p.Name).Length > 0)
                byName.TryAdd(Norm(p.Name), p);
        }

        // Остаток: только положительный (отрицательный остаток не уменьшает общий).
        var stockKg = meat.Where(p => p.Weighted).Sum(p => Math.Max(0m, p.Stock));
        // 2026-12-20: себестоимость остатка — по тому же набору, что и «Остаток, кг» (только весовые): раньше штучные (фарш в лотках, колбаса) входили в рубли, но не в килограммы.
        var weighedMeat = meat.Where(p => p.Weighted).ToList();
        decimal? stockCost = input.CanSeePurchase && weighedMeat.Any(p => p.Purchase > 0)
            ? Money(weighedMeat.Sum(p => Math.Max(0m, p.Stock) * Math.Max(0m, p.Purchase)))
            : null;

        if (input.Sales is null)
            return new MeatReportResult(Empty with { StockKg = stockKg, StockCost = stockCost }, [], carcasses, SalesAvailable: false, NoCategories: false);

        // Продажи по куску: строки одного товара складываются, закупка — среднее по количеству из строк, где она известна, иначе из каталога.
        var groups = new Dictionary<string, (MeatProductInfo Product, decimal Qty, decimal Revenue, decimal KnownPurchaseQty, decimal KnownPurchaseSum, decimal CogsQty, decimal CogsSum)>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var line in input.Sales)
        {
            var product = (line.ProductId is { } id && Norm(id).Length > 0 && byId.TryGetValue(Norm(id), out var byIdHit) ? byIdHit : null)
                          ?? (byName.TryGetValue(Norm(line.Name), out var byNameHit) ? byNameHit : null);
            if (product is null)
                continue;
            var key = Norm(product.Id).Length > 0 ? product.Id : product.Name;
            groups.TryGetValue(key, out var acc);
            var withPurchase = line.Purchase > 0 && line.Qty > 0;
            // 2026-12-22 (повторный аудит 22.12): одно правило с чеком (SaleLineCost) — cogs = 0 у проданного куска «не посчитано», идём к закупке
            var withCogs = line.Cogs is > 0m && line.Qty > 0;
            groups[key] = (product, acc.Qty + line.Qty, acc.Revenue + line.Revenue,
                acc.KnownPurchaseQty + (withPurchase ? line.Qty : 0m), acc.KnownPurchaseSum + (withPurchase ? line.Qty * line.Purchase : 0m),
                acc.CogsQty + (withCogs ? line.Qty : 0m), acc.CogsSum + (withCogs ? line.Cogs!.Value : 0m));
        }

        var best = new List<MeatBestRow>();
        foreach (var g in groups.Values)
        {
            var unitPurchase = g.KnownPurchaseQty > 0 ? g.KnownPurchaseSum / g.KnownPurchaseQty : Math.Max(0m, g.Product.Purchase);
            // 2026-12-20 (ответ Умара): где сервер прислал cogs — берём его; остаток количества (строки без cogs) — по закупке карточки с пометкой «≈»; ни того ни другого — прибыли нет (не ноль)
            var restQty = Math.Max(0m, g.Qty - g.CogsQty);
            decimal? profit = null;
            var approx = false;
            if (input.CanSeePurchase && (restQty <= 0m || unitPurchase > 0))
            {
                if (g.CogsQty > 0 || unitPurchase > 0)
                {
                    profit = Money(g.Revenue - g.CogsSum - restQty * (restQty > 0m ? unitPurchase : 0m));
                    approx = restQty > 0m;
                }
            }
            best.Add(new MeatBestRow(g.Product.Name, g.Product.Weighted, g.Qty, Money(g.Revenue), profit, approx));
        }

        var soldKg = best.Where(b => b.Weighted).Sum(b => b.Qty);
        var revenue = best.Sum(b => b.Revenue);
        decimal? average = input.Receipts is > 0 ? Money(revenue / input.Receipts.Value) : null;
        var summary = new MeatSummary(soldKg, revenue, input.Receipts, average, stockKg, stockCost);
        return new MeatReportResult(summary, Sort(best, MeatBestSort.Revenue), carcasses, SalesAvailable: true, NoCategories: false);
    }

    private static readonly MeatSummary Empty = new(0m, 0m, null, null, 0m, null);

    /// <summary>Сортировка «что продаётся лучше»: по выбранной мере по убыванию, при равенстве — по названию; кусок без прибыли (нет закупки) при сортировке по прибыли — в конце.</summary>
    public static IReadOnlyList<MeatBestRow> Sort(IEnumerable<MeatBestRow> rows, MeatBestSort sort)
    {
        var ordered = sort switch
        {
            MeatBestSort.Qty => rows.OrderByDescending(r => r.Qty),
            MeatBestSort.Profit => rows.OrderByDescending(r => r.Profit.HasValue).ThenByDescending(r => r.Profit ?? 0m),
            _ => rows.OrderByDescending(r => r.Revenue),
        };
        return ordered.ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Туши за период: поступившие в этот период и ещё открытые (по ним идут продажи). Цифры — сервера, без пересчёта; суммы по строкам — простое сложение.
    /// 2026-12-20: цифры каждой туши — за ВСЁ время туши, а не за выбранный период (сервер не режет их по датам): открытая туша прошлых месяцев попадает в «Итого» целиком, поэтому окно подписывает блок именно так.
    /// Без права видеть закупку деньги (закупка, себестоимость, потери в сомах, прибыль) убираются — остаются килограммы и выручка.</summary>
    public static MeatCarcassBlock? BuildCarcasses(IReadOnlyList<MeatCarcassFigures>? all, DateTime from, DateTime to, bool canSeePurchase)
    {
        if (all is null)
            return null;
        var rows = all
            .Where(c => c.IsOpen || c.Date is null || (c.Date.Value.Date >= from.Date && c.Date.Value.Date <= to.Date))
            .OrderByDescending(c => c.Date ?? DateTime.MinValue)
            .ThenBy(c => c.Number, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => canSeePurchase ? c : c with { PurchaseSum = null, SoldCost = null, LossCost = null, Profit = null, ExpensesTotal = null, PricePerKg = null })
            .ToList();

        static decimal? Sum(IEnumerable<decimal?> values)
        {
            var known = values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
            return known.Count == 0 ? null : known.Sum();
        }

        return new MeatCarcassBlock(rows, Sum(rows.Select(r => r.PurchaseSum)), Sum(rows.Select(r => r.SoldKg)), Sum(rows.Select(r => r.SoldRevenue)),
            Sum(rows.Select(r => r.LossKg)), Sum(rows.Select(r => r.LossCost)), Sum(rows.Select(r => r.Profit)), all.Count); // 2026-12-26: сколько туш всего прислал сервер — для честной надписи «нет туш»
    }

    /// <summary>Деньги — копейки, «от нуля» (как в кассе).</summary>
    public static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>Предложение «мясных» категорий (владелец подтверждает сам, молча ничего не выбираем): категории, где есть весовые товары или товары-части туш (по названиям частей из ответа сервера).</summary>
    public static IReadOnlyList<string> SuggestCategories(IEnumerable<MeatProductInfo> products, IEnumerable<string>? carcassPartNames)
    {
        var carcass = new HashSet<string>((carcassPartNames ?? []).Select(Norm), StringComparer.CurrentCultureIgnoreCase);
        return products
            .Where(p => Norm(p.Category).Length > 0 && (p.Weighted || carcass.Contains(Norm(p.Name))))
            .Select(p => Norm(p.Category))
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }
}

/// <summary>2026-12-20 (ТЗ М2): кнопки-пресеты суммы (сом) и веса (кг) из строки вида «100, 300, 500» — до 6 значений, больше нуля, без повторов, по возрастанию.
/// Ошибка — понятный текст на языке интерфейса, а не исключение.</summary>
public static class MeatPresetsText
{
    public const int MaxPresets = 6;

    public static IReadOnlyList<decimal> DefaultSums => [100m, 300m, 500m, 1000m, 2000m];

    public static IReadOnlyList<decimal> DefaultWeights => [0.1m, 0.5m, 1m, 2m, 5m];

    public static bool TryParse(string? text, out IReadOnlyList<decimal> values, out string error, bool allowFraction = true, decimal max = 100_000m)
    {
        values = [];
        error = "";
        // 2026-12-20: запятая — и десятичный знак («0,5»), и привычный разделитель («100, 300»): значения разделяют «;» и пробелы, запятая в конце слова отбрасывается.
        // «100,300» без пробела — это одно число 100,3, поэтому в подсказке окна значения разделены «;».
        var tokens = (text ?? "").Split([';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim().TrimEnd(','));
        var list = new List<decimal>();
        foreach (var token in tokens.Where(t => t.Length > 0))
        {
            if (!decimal.TryParse(token.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) || v <= 0m)
            {
                error = Tr.T($"«{token}» — не число больше нуля.", $"«{token}» — нөлдөн чоң сан эмес.", $"“{token}” is not a number above zero.", $"«{token}» sıfırdan büyük bir sayı değil.", $"«{token}» — noldan katta son emas.");
                return false;
            }
            v = allowFraction ? Math.Round(v, 3, MidpointRounding.AwayFromZero) : Math.Round(v, 0, MidpointRounding.AwayFromZero);
            if (v <= 0m || v > max)
            {
                error = Tr.T($"«{token}» — допустимо от {(allowFraction ? "0,001" : "1")} до {MoneyText.Qty(max)}.", $"«{token}» — {(allowFraction ? "0,001" : "1")} жана {MoneyText.Qty(max)} ортосунда болушу керек.", $"“{token}” — allowed from {(allowFraction ? "0.001" : "1")} to {MoneyText.Qty(max)}.", $"«{token}» — {(allowFraction ? "0,001" : "1")} ile {MoneyText.Qty(max)} arasında olmalı.", $"«{token}» — {(allowFraction ? "0,001" : "1")} dan {MoneyText.Qty(max)} gacha bo'lishi kerak.");
                return false;
            }
            list.Add(v);
        }
        if (list.Count == 0)
        {
            error = Tr.T("Впишите хотя бы одно значение.", "Жок дегенде бир маани жазыңыз.", "Enter at least one value.", "En az bir değer girin.", "Kamida bitta qiymat kiriting.");
            return false;
        }
        var distinct = list.Distinct().OrderBy(v => v).ToList();
        if (distinct.Count > MaxPresets)
        {
            error = Tr.T($"Не больше {MaxPresets} значений.", $"{MaxPresets} мааниден көп эмес.", $"No more than {MaxPresets} values.", $"En fazla {MaxPresets} değer.", $"{MaxPresets} tadan ko'p emas.");
            return false;
        }
        values = distinct;
        return true;
    }

    /// <summary>Значения обратно в строку для поля ввода: «0,1, 0,5, 1».</summary>
    public static string Format(IEnumerable<decimal> values) => string.Join("; ", values.Select(v => MoneyText.Qty(v)));
}
