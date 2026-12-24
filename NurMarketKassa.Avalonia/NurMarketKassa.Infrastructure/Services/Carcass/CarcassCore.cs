using System.Globalization;
using System.Text.Json.Serialization;

#nullable enable

namespace NurMarketKassa.Services;

// 2026-12-12 (ТЗ владельца «Учёт мяса в мясных магазинах», доработка модуля «Выход мяса»): закупка туши целиком → разделение на категории-товары → продажа списывает остатки категорий,
// аналитика по каждой туше. Здесь — модели журнала туш и чистая арифметика (без сети, без окон; всё в decimal: вес до 3 знаков, деньги до копеек, цена за единицу до 4 знаков — как у сервера).
// Пример ТЗ: 250 кг × 800 = 200 000; разделено 210 кг (себестоимость категорий 800 сом/кг), отходы 40 кг; сумма прихода на склад 210 × 800 = 168 000.

/// <summary>Категория туши: обычный товар каталога + сколько кг от туши в него пошло. <see cref="Qty"/> — сколько принято на склад в ЕДИНИЦАХ товара (кг; граммы; штуки — у штучного товара).</summary>
public sealed class CarcassLine
{
    public string ProductId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    /// <summary>Вес категории, кг (до 3 знаков): у штучного товара — штуки × вес штуки.</summary>
    public decimal Weight { get; set; }
    /// <summary>Вес одной штуки, кг (у штучного товара; в схеме базы такого поля нет — хранится здесь, в журнале туши). 0 — весовой товар.</summary>
    public decimal PieceWeight { get; set; }
    /// <summary>Принято на склад, в единицах товара (то, что уходит в приход).</summary>
    public decimal Qty { get; set; }
    /// <summary>Себестоимость за кг: у всех категорий туши равная (цена закупки туши за кг, ТЗ 12.12).</summary>
    public decimal CostPerKg { get; set; }
    /// <summary>2026-12-13 (аудит Т-2): id прихода, которым принята эта категория (у старых записей пусто — это <see cref="CarcassDoc.ReceiptId"/>). Нужен, чтобы второй приход той же туши
    /// дополнял запись, а повтор того же прихода (после обрыва) заменял только свои строки.</summary>
    public string ReceiptId { get; set; } = "";

    /// <summary>Сколько кг в одной единице товара: кг — 1, г — 0,001, штука — её вес; 0 — вес штуки не задан (списание веса считать нельзя).</summary>
    [JsonIgnore] public decimal KgPerUnit => CarcassCalc.KgPerUnit(Unit, PieceWeight);
}

/// <summary>Дополнительный расход туши (разделка, доставка…): сумма и комментарий; только владелец и администратор.</summary>
public sealed class CarcassExpense
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime At { get; set; } = DateTime.Now;
    public decimal Amount { get; set; }
    public string Comment { get; set; } = "";
}

/// <summary>Туша в журнале. Появляется, когда проведён приход с её категориями (<see cref="CarcassJournal.OnReceiptPosted"/>); <see cref="At"/> — время прихода: от него считаются продажи (FIFO между тушами).</summary>
public sealed class CarcassDoc
{
    public string Id { get; set; } = "";
    public string CompanyId { get; set; } = "";
    public int Number { get; set; }
    public DateTime At { get; set; }
    /// <summary>2026-12-18 (ТЗ владельца): вид животного — устойчивый код (<see cref="CarcassKinds"/>: bull, cow, calf, yak, horse, ram, goat, other); пусто — у старых записей и когда не указан.</summary>
    public string Kind { get; set; } = "";
    /// <summary>2026-12-18: свой вид («Другое») — свободный текст; у остальных видов пусто.</summary>
    public string KindText { get; set; } = "";
    /// <summary>2026-12-18: название туши (необязательно, до <see cref="CarcassKinds.NameMax"/> знаков).</summary>
    public string Name { get; set; } = "";
    /// <summary>2026-12-18: дата поступления туши (отдельно от <see cref="At"/> — времени проведения прихода; правится в окне разделения и в карточке). null — как <see cref="At"/>.</summary>
    public DateTime? ArrivedAt { get; set; }
    public string SupplierId { get; set; } = "";
    public string SupplierName { get; set; } = "";
    public string ReceiptId { get; set; } = "";
    public string ReceiptNumber { get; set; } = "";
    /// <summary>Куплено, кг.</summary>
    public decimal Gross { get; set; }
    /// <summary>Цена закупки туши за кг, сом.</summary>
    public decimal PricePerKg { get; set; }
    /// <summary>Сумма закупки туши = <see cref="Gross"/> × <see cref="PricePerKg"/> (до копеек).</summary>
    public decimal Total { get; set; }
    /// <summary>Отходы вошли в цену категорий (приход на склад ровно на сумму закупки): себестоимость категорий выше цены за кг туши.</summary>
    public bool WasteInPrice { get; set; }
    public List<CarcassLine> Lines { get; set; } = new();
    public List<CarcassExpense> Expenses { get; set; } = new();

    [JsonIgnore] public decimal Divided => Math.Round(Lines.Sum(l => l.Weight), 3, MidpointRounding.AwayFromZero);
    /// <summary>Дата поступления для порядка FIFO и показа: <see cref="ArrivedAt"/>, если задана и это другой день, чем <see cref="At"/> (в тот же день остаётся время прихода — порядок внутри дня как раньше); иначе <see cref="At"/>.</summary>
    [JsonIgnore] public DateTime Arrived => ArrivedAt is { } a && a.Date != At.Date ? a.Date : At;
    [JsonIgnore] public string Title => CarcassTexts.Title(Number, Kind, KindText, Name);
}

/// <summary>2026-12-18 (ТЗ владельца, «Вид животного»): устойчивые коды видов (в журнале и очереди хранятся коды, подписи — <see cref="CarcassTexts.KindLabel"/> на 5 языках).</summary>
public static class CarcassKinds
{
    public const string Other = "other";
    public const int NameMax = 64;
    // 2026-12-22 (ТЗ «Туши по описанию владельца», п. 1: «говядина, баранина, конина, курица…»): + «Курица»; свои виды владельца помнятся в настройках модуля (MeatCounterSettings.CarcassKinds)
    public static readonly string[] Codes = { "bull", "cow", "calf", "yak", "horse", "ram", "goat", "chicken", Other };

    public static string CleanName(string? name)
    {
        var t = (name ?? "").Trim();
        return t.Length > NameMax ? t[..NameMax].TrimEnd() : t;
    }

    /// <summary>Свой текст нужен только у «Другое»; у остальных видов он сбрасывается.</summary>
    public static string CleanKindText(string? kind, string? text) => string.Equals(kind, Other, StringComparison.Ordinal) ? CleanName(text) : "";
}

/// <summary>Метка строки приёмки «эта строка — категория туши». Переживает перезапуск вместе с черновиком и очередью «Неотправленное»; при проведении прихода по ней создаётся запись журнала.
/// Каждая строка несёт шапку туши целиком (id, номер, вес, цена), поэтому запись собирается из любых проведённых строк.</summary>
public sealed record CarcassSplitTag(string CarcassId, int Number, decimal Gross, decimal PricePerKg, bool WasteInPrice, decimal CostPerKg, decimal PieceWeight)
{
    // 2026-12-18 (ТЗ владельца): вид, название и дата поступления — отдельные необязательные свойства, а не параметры конструктора: старые метки из черновика и очереди «Неотправленное» без них читаются как раньше.
    public string Kind { get; init; } = "";
    public string KindText { get; init; } = "";
    public string Name { get; init; } = "";
    public DateTime? ArrivedAt { get; init; }
}

public enum CarcassProblem
{
    None,
    NoGross,
    GrossPrecision,
    TooBig,
    NoPrice,
    NoLines,
    LineWeight,
    LinePrecision,
    LinePieceWeight,
    LinePieceCount,
    DividedOverGross,
}

public sealed record CarcassSplitLineInput(string Key, string Unit, decimal Weight, decimal PieceWeight);

/// <summary>Строка расчёта разделения: что принять на склад (<see cref="Qty"/> по <see cref="PurchasePerUnit"/>) и сколько кг это в туше (<see cref="Weight"/>).</summary>
public sealed record CarcassSplitLine(string Key, decimal Qty, decimal Weight, decimal PurchasePerUnit, decimal CostPerKg, decimal LineTotal);

/// <summary>Итог разделения: куплено, разделено, отходы, сумма закупки туши и сумма прихода на склад (они различаются на цену отходов, если отходы не вошли в цену).</summary>
public sealed record CarcassSplitResult(decimal Gross, decimal PricePerKg, decimal Total, decimal Divided, decimal Waste, decimal WastePercent, decimal CostPerKg, decimal ReceiptTotal,
    IReadOnlyList<CarcassSplitLine> Lines, decimal ReceiptTarget = 0m)
{
    /// <summary>2026-12-13: на сколько приход (количество × цена до 4 знаков по строкам) отличается от точной суммы (разделённый вес × себестоимость кг); 0 — сошлось до копейки.</summary>
    public decimal RoundingDelta => ReceiptTarget > 0 ? ReceiptTotal - ReceiptTarget : 0m;
}

/// <summary>Одна продажа (<see cref="Qty"/> &gt; 0) или возврат покупателем (&lt; 0) товара в единицах товара по цене <see cref="Price"/> за единицу.</summary>
public readonly record struct CarcassSale(DateTime At, decimal Qty, decimal Price);

/// <summary>Статистика по категории туши.</summary>
public sealed record CarcassLineStat(CarcassLine Line, decimal SoldUnits, decimal SoldKg, decimal RemainingKg, decimal Revenue, decimal Cogs);

/// <summary>Аналитика по туше (ТЗ 12.12, п. 4). <see cref="CurrentProfit"/> = выручка − себестоимость проданного − доп. расходы (пока туша не распродана);
/// <see cref="NetProfit"/> = выручка − сумма закупки туши − доп. расходы (итог «по факту» после распродажи всех частей; пока не распродана — ещё не итог).</summary>
public sealed record CarcassStat(CarcassDoc Doc, IReadOnlyList<CarcassLineStat> Lines, decimal Purchase, decimal Divided, decimal Waste, decimal SoldKg, decimal RemainingKg,
    decimal Revenue, decimal Cogs, decimal Expenses, decimal CurrentProfit, decimal NetProfit, bool SoldOut, bool Untracked);

/// <summary>Чистые правила: разделение туши и отнесение продаж к тушам.</summary>
public static class CarcassCalc
{
    public const int WeightDecimals = 3;
    public const decimal Eps = 0.0005m;
    private const decimal MaxWeight = 1_000_000m;
    private const decimal MaxMoney = 9_999_999_999m;

    /// <summary>Сумма закупки туши: вес × цена за кг, до копеек (окнам считать деньги не положено — берут отсюда).</summary>
    public static decimal PurchaseTotal(decimal gross, decimal pricePerKg) => Math.Round(gross * pricePerKg, 2, MidpointRounding.AwayFromZero);

    /// <summary>2026-12-22 (владелец: «должны быть оба способа»): знаков у цены за кг, посчитанной из суммы закупки (4 — чтобы вес × цена давали сумму до копейки).</summary>
    public const int PriceFromTotalDecimals = 4;

    /// <summary>2026-12-22: цена за кг из суммы закупки (сумма ÷ вес, 4 знака). null — вес или сумма не заданы (на ноль не делим).</summary>
    public static decimal? PricePerKgFromTotal(decimal gross, decimal total) =>
        gross > 0 && total > 0 ? Math.Round(total / gross, PriceFromTotalDecimals, MidpointRounding.AwayFromZero) : null;

    /// <summary>2026-12-22 (окно «Новая туша»): пара «цена за кг / сумма закупки», где <paramref name="totalLeads"/> — ведущее поле сумма (иначе цена).
    /// Ведомое значение пересчитывается из веса и ведущего; вес не задан (0, пусто) или ведущее пусто — ведомое null (поле пустое).</summary>
    public static (decimal? Price, decimal? Total) PriceAndTotal(bool totalLeads, decimal? gross, decimal? price, decimal? total)
    {
        if (totalLeads)
            return (gross is > 0 && total is > 0 ? PricePerKgFromTotal(gross.Value, total.Value) : null, total);
        return (price, gross is > 0 && price is > 0 ? PurchaseTotal(gross.Value, price.Value) : null);
    }

    /// <summary>Доля отходов от веса туши, % до 2 знаков (0 — вес туши не задан).</summary>
    public static decimal WastePercent(decimal gross, decimal waste) => gross > 0 ? Math.Round(waste / gross * 100m, 2, MidpointRounding.AwayFromZero) : 0m;

    /// <summary>Себестоимость категорий в окне разделения равна цене туши за кг (отходы не входят в цену), а не пересчитана «с отходами».</summary>
    public static bool IsPlainCost(CarcassSplitResult r) => r.CostPerKg == Math.Round(r.PricePerKg, CarcassYield.PriceDecimals, MidpointRounding.AwayFromZero);

    private static bool TooPrecise(decimal value, int decimals) => Math.Round(value, decimals, MidpointRounding.AwayFromZero) != value;

    // 2026-12-23 (check-money-in-views): окно «Новая туша» проверяло знаки и округляло предоплату само — правила перенесены сюда.
    /// <summary>Вес туши — больше <see cref="WeightDecimals"/> знаков после запятой.</summary>
    public static bool WeightTooPrecise(decimal weight) => TooPrecise(weight, WeightDecimals);

    /// <summary>Сумма (сом) — больше 2 знаков после запятой.</summary>
    public static bool MoneyTooPrecise(decimal amount) => TooPrecise(amount, 2);

    /// <summary>Цена за кг — больше <see cref="PriceFromTotalDecimals"/> знаков после запятой.</summary>
    public static bool PricePerKgTooPrecise(decimal price) => TooPrecise(price, PriceFromTotalDecimals);

    /// <summary>Деньги до копеек «от нуля» (предоплата туши).</summary>
    public static decimal Money(double amount) => Math.Round((decimal)amount, 2, MidpointRounding.AwayFromZero);

    /// <summary>Единица — килограммы или граммы (весовой товар; вес штуки не нужен).</summary>
    public static bool IsWeightUnit(string? unit) => UnitCatalog.Normalize(unit) is "кг" or "г";

    public static decimal KgPerUnit(string? unit, decimal pieceWeight) => UnitCatalog.Normalize(unit) switch
    {
        "кг" => 1m,
        "г" => 0.001m,
        _ => pieceWeight > 0 ? pieceWeight : 0m,
    };

    /// <summary>Разделение туши. null — посчитать нельзя; причина в <paramref name="problem"/>, ключ строки с ошибкой — в <paramref name="badKey"/>.
    /// Весовой товар: количество = вес (кг) или вес × 1000 (г). Штучный: штук = вес ÷ вес штуки, ЦЕЛЫХ вниз (остаток веса не приходуется и уходит в отходы), вес строки = штуки × вес штуки.
    /// Цена за единицу = себестоимость кг × кг в единице (4 знака); себестоимость кг — цена туши за кг, а при «отходы в цене» — сумма закупки ÷ разделённый вес.</summary>
    public static CarcassSplitResult? Split(decimal gross, decimal pricePerKg, bool wasteInPrice, IReadOnlyList<CarcassSplitLineInput> lines, out CarcassProblem problem, out string? badKey)
    {
        problem = CarcassProblem.None;
        badKey = null;
        if (gross <= 0)
        {
            problem = CarcassProblem.NoGross;
            return null;
        }
        if (gross > MaxWeight || pricePerKg > MaxWeight)
        {
            problem = CarcassProblem.TooBig;
            return null;
        }
        if (TooPrecise(gross, WeightDecimals))
        {
            problem = CarcassProblem.GrossPrecision;
            return null;
        }
        if (pricePerKg <= 0)
        {
            problem = CarcassProblem.NoPrice;
            return null;
        }
        if (lines.Count == 0)
        {
            problem = CarcassProblem.NoLines;
            return null;
        }
        var total = PurchaseTotal(gross, pricePerKg);
        if (total > MaxMoney)
        {
            problem = CarcassProblem.TooBig;
            return null;
        }

        var parts = new List<(CarcassSplitLineInput Input, decimal Qty, decimal Weight, decimal KgPerUnit)>();
        foreach (var input in lines)
        {
            if (input.Weight <= 0)
            {
                problem = CarcassProblem.LineWeight;
                badKey = input.Key;
                return null;
            }
            if (TooPrecise(input.Weight, WeightDecimals) || TooPrecise(input.PieceWeight, WeightDecimals))
            {
                problem = CarcassProblem.LinePrecision;
                badKey = input.Key;
                return null;
            }
            var kgPerUnit = KgPerUnit(input.Unit, input.PieceWeight);
            if (kgPerUnit <= 0)
            {
                problem = CarcassProblem.LinePieceWeight;
                badKey = input.Key;
                return null;
            }
            decimal qty, weight;
            if (IsWeightUnit(input.Unit))
            {
                qty = Math.Round(input.Weight / kgPerUnit, WeightDecimals, MidpointRounding.AwayFromZero);
                weight = input.Weight;
            }
            else
            {
                qty = Math.Floor(input.Weight / kgPerUnit + 1e-9m);
                if (qty < 1)
                {
                    problem = CarcassProblem.LinePieceCount;
                    badKey = input.Key;
                    return null;
                }
                weight = Math.Round(qty * kgPerUnit, WeightDecimals, MidpointRounding.AwayFromZero);
            }
            parts.Add((input, qty, weight, kgPerUnit));
        }

        var divided = Math.Round(parts.Sum(p => p.Weight), WeightDecimals, MidpointRounding.AwayFromZero);
        if (divided > gross)
        {
            problem = CarcassProblem.DividedOverGross;
            return null;
        }
        var waste = gross - divided;
        var wastePercent = WastePercent(gross, waste);
        var costPerKg = wasteInPrice && divided > 0 ? CarcassYield.PriceForTotal(divided, total) : Math.Round(pricePerKg, CarcassYield.PriceDecimals, MidpointRounding.AwayFromZero);
        // 2026-12-13 (аудит Т-3): цена за единицу хранится до 4 знаков, и у граммов (цена за грамм) округление давало расхождение (210 кг по 952,381 → приход 200 004 вместо 200 000).
        // Теперь каждая строка добирает накопленную ошибку предыдущих: нужная накопленная сумма — вес × точная себестоимость кг (до копеек), цена строки подбирается так, чтобы «количество × цена»
        // (как считает сервер) ближе всего подошло к нужному остатку; расхождение, которое цена в 4 знака уже не способна убрать, достаётся последней строке и показывается в окне.
        var exactCostPerKg = wasteInPrice && divided > 0 ? total / divided : pricePerKg;
        // Остаток достаётся строке с наименьшим количеством: у неё шаг цены (0,0001) даёт наименьший шаг суммы (у граммов шаг суммы — до десятков сом).
        var last = 0;
        for (var i = 1; i < parts.Count; i++)
            if (parts[i].Qty < parts[last].Qty)
                last = i;
        var order = Enumerable.Range(0, parts.Count).Where(i => i != last).Append(last).ToList();
        var computed = new CarcassSplitLine[parts.Count];
        decimal cumWeight = 0m, cumActual = 0m;
        foreach (var i in order)
        {
            var p = parts[i];
            cumWeight += p.Weight;
            var perUnit = Math.Round(costPerKg * p.KgPerUnit, CarcassYield.PriceDecimals, MidpointRounding.AwayFromZero);
            var needed = Math.Round(cumWeight * exactCostPerKg, 2, MidpointRounding.AwayFromZero) - cumActual;
            if (needed > 0 && p.Qty > 0 && CarcassYield.PriceForTotal(p.Qty, needed) is var fitted && fitted > 0)
                perUnit = fitted;
            var lineTotal = CarcassYield.LineTotal(p.Qty, perUnit);
            cumActual += lineTotal;
            computed[i] = new CarcassSplitLine(p.Input.Key, p.Qty, p.Weight, perUnit, costPerKg, lineTotal);
        }
        var result = computed.ToList();
        return new CarcassSplitResult(gross, pricePerKg, total, divided, waste, wastePercent, costPerKg, result.Sum(r => r.LineTotal), result, Math.Round(divided * exactCostPerKg, 2, MidpointRounding.AwayFromZero));
    }

    /// <summary>Отнесение продаж к тушам и итоги по каждой (ТЗ 12.12, п. 3–4). Продажа категории идёт в старшую тушу (по дате туши, при равенстве — по номеру), у которой категория ещё не распродана
    /// (FIFO); возврат покупателем возвращается в самую позднюю из тушей, откуда уже брали. Продажа сверх принятого (своего товара до туши) к тушам не относится.
    /// <paramref name="salesByProduct"/> — по товару (ключ — id без учёта регистра); продажи раньше даты туши в неё не идут. Деньги — decimal, округление по строке продажи до копеек.</summary>
    public static List<CarcassStat> Analyze(IReadOnlyList<CarcassDoc> docs, IReadOnlyDictionary<string, IReadOnlyList<CarcassSale>> salesByProduct)
    {
        var ordered = docs.OrderBy(d => d.Arrived).ThenBy(d => d.Number).ToList(); // 2026-12-18: порядок FIFO — по дате поступления (ArrivedAt), без неё — по времени прихода
        var sold = new Dictionary<(string Doc, int Line), (decimal Units, decimal Revenue)>();
        foreach (var group in ordered.SelectMany(d => d.Lines.Select((l, i) => (Doc: d, Line: l, Index: i))).GroupBy(x => x.Line.ProductId, StringComparer.OrdinalIgnoreCase))
        {
            var key = group.Key;
            if (string.IsNullOrWhiteSpace(key) || !salesByProduct.TryGetValue(key, out var events))
                continue;
            var lots = group.Select(x => (Key: (x.Doc.Id, x.Index), At: x.Doc.At, Cap: x.Line.Qty)).ToList(); // уже в порядке «старшая туша первой»
            var used = lots.ToDictionary(l => l.Key, _ => 0m);
            var revenue = lots.ToDictionary(l => l.Key, _ => 0m);
            foreach (var e in events.OrderBy(e => e.At))
            {
                if (e.Qty > 0)
                {
                    var left = e.Qty;
                    foreach (var lot in lots)
                    {
                        if (lot.At > e.At)
                            continue; // такой туши ещё не было
                        var free = lot.Cap - used[lot.Key];
                        if (free <= 0)
                            continue;
                        var take = Math.Min(free, left);
                        used[lot.Key] += take;
                        revenue[lot.Key] += Math.Round(take * e.Price, 2, MidpointRounding.AwayFromZero);
                        left -= take;
                        if (left <= 0)
                            break;
                    }
                }
                else if (e.Qty < 0)
                {
                    var back = -e.Qty;
                    for (var i = lots.Count - 1; i >= 0 && back > 0; i--)
                    {
                        if (lots[i].At > e.At || used[lots[i].Key] <= 0)
                            continue;
                        var take = Math.Min(used[lots[i].Key], back);
                        used[lots[i].Key] -= take;
                        revenue[lots[i].Key] -= Math.Round(take * e.Price, 2, MidpointRounding.AwayFromZero);
                        back -= take;
                    }
                }
            }
            foreach (var lot in lots)
                sold[(lot.Key.Item1, lot.Key.Item2)] = (used[lot.Key], revenue[lot.Key]);
        }

        var stats = new List<CarcassStat>();
        foreach (var doc in ordered)
        {
            var lines = new List<CarcassLineStat>();
            for (var i = 0; i < doc.Lines.Count; i++)
            {
                var line = doc.Lines[i];
                sold.TryGetValue((doc.Id, i), out var s);
                var soldKg = Math.Round(s.Units * line.KgPerUnit, WeightDecimals, MidpointRounding.AwayFromZero);
                var remaining = Math.Max(0m, Math.Round(line.Weight - soldKg, WeightDecimals, MidpointRounding.AwayFromZero));
                lines.Add(new CarcassLineStat(line, s.Units, soldKg, remaining, s.Revenue, Math.Round(soldKg * line.CostPerKg, 2, MidpointRounding.AwayFromZero)));
            }
            var purchase = doc.Total;
            var revenue = lines.Sum(l => l.Revenue);
            var cogs = lines.Sum(l => l.Cogs);
            var expenses = Math.Round(doc.Expenses.Sum(x => x.Amount), 2, MidpointRounding.AwayFromZero);
            var remainingKg = Math.Round(lines.Sum(l => l.RemainingKg), WeightDecimals, MidpointRounding.AwayFromZero);
            var untracked = doc.Lines.Any(l => l.KgPerUnit <= 0);
            stats.Add(new CarcassStat(doc, lines, purchase, doc.Divided, Math.Max(0m, doc.Gross - doc.Divided), Math.Round(lines.Sum(l => l.SoldKg), WeightDecimals, MidpointRounding.AwayFromZero), remainingKg,
                revenue, cogs, expenses, revenue - cogs - expenses, revenue - purchase - expenses, !untracked && doc.Lines.Count > 0 && remainingKg <= Eps, untracked));
        }
        return stats;
    }

    /// <summary>Журнал → строки метки → запись туши (для проведённого прихода). Строки без количества пропускаются; вес считается по ФАКТИЧЕСКОМУ количеству строки прихода
    /// (кассир мог поправить его после «разделить»). Туша из нескольких строк одного прихода собирается в одну запись.</summary>
    public static CarcassDoc? BuildDoc(IEnumerable<CarcassPostedLine> posted, string supplierId, string supplierName, string receiptId, string receiptNumber, DateTime at)
    {
        var list = posted.Where(p => p.Qty > 0 && !string.IsNullOrWhiteSpace(p.ProductId)).ToList();
        if (list.Count == 0)
            return null;
        var head = list[0].Tag;
        var doc = new CarcassDoc
        {
            Id = head.CarcassId, Number = head.Number, At = at, Kind = head.Kind, KindText = CarcassKinds.CleanKindText(head.Kind, head.KindText), Name = CarcassKinds.CleanName(head.Name), ArrivedAt = head.ArrivedAt?.Date,
            SupplierId = supplierId, SupplierName = supplierName, ReceiptId = receiptId, ReceiptNumber = receiptNumber,
            Gross = head.Gross, PricePerKg = head.PricePerKg, Total = Math.Round(head.Gross * head.PricePerKg, 2, MidpointRounding.AwayFromZero), WasteInPrice = head.WasteInPrice,
        };
        foreach (var p in list)
        {
            var kg = KgPerUnit(p.Unit, p.Tag.PieceWeight);
            doc.Lines.Add(new CarcassLine
            {
                ProductId = p.ProductId, Name = p.Name, Unit = p.Unit, PieceWeight = IsWeightUnit(p.Unit) ? 0m : p.Tag.PieceWeight, Qty = p.Qty,
                Weight = Math.Round(p.Qty * kg, WeightDecimals, MidpointRounding.AwayFromZero), CostPerKg = p.Tag.CostPerKg, ReceiptId = receiptId,
            });
        }
        return doc;
    }
}

/// <summary>Проведённая строка прихода с меткой туши (то, что нужно для записи журнала).</summary>
public sealed record CarcassPostedLine(CarcassSplitTag Tag, string ProductId, string Name, string Unit, decimal Qty);
