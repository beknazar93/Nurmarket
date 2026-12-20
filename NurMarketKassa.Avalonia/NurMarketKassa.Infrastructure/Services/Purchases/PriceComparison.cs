using System.Globalization;

namespace NurMarketKassa.Services;

// 2026-12-19 (ТЗ «ИИ-закупщик», п. 3.2, исполнитель B): сравнение поставщиков по цене для строки заказа. Только предложение: перенос строки к другому поставщику
// делает владелец кнопкой в окне (строки переезжают в черновик поставщика Б); здесь ничего не меняется и не отправляется.

/// <summary>Строка для сравнения: товар, сколько заказываем, у кого и по какой цене (цена текущего поставщика — из строки заказа; 0 — взять из книги цен).</summary>
public sealed record PriceCompareLine(string ProductId, string ProductName, double Qty, string CurrentSupplierId, double CurrentPrice);

/// <summary>Условия поставщика для переноса: срок поставки, мин. сумма и сколько уже набрано в его черновике (PlannedTotal; строка переносимого товара сюда НЕ входит).</summary>
public sealed record SupplierTerms(string SupplierId, string SupplierName, int LeadDays, double MinOrderSum, double PlannedTotal);

public enum PriceAdviceKind
{
    /// <summary>Предлагать нечего (у других не дешевле, экономия мелкая, цен нет).</summary>
    None,
    /// <summary>Предложение «Перенести к Б» — экономия ≥ 3 % и ≥ 100 сом, срок и мин. сумма Б не мешают.</summary>
    Move,
    /// <summary>Дешевле у Б, но Б везёт дольше (срок &gt; L + 2): только заметка «дешевле, но везёт N дней».</summary>
    CheaperButSlower,
    /// <summary>Дешевле у Б, но заказ Б после переноса не дотянет до его мин. суммы.</summary>
    CheaperBelowMinSum,
    /// <summary>Выгодная цена у Б устарела (старше 60 дней; ручная — 30): «Цена устарела — спросить».</summary>
    StalePrice,
}

/// <summary>Совет по строке. Saving — экономия в сомах на количество заказа, SavingPercent — в % к цене текущего поставщика; AskSupplierIds — у кого цена устарела и (по старой цене)
/// была бы выгоднее: кнопка «Спросить цены» → <c>AskPricesText</c>.</summary>
public sealed record PriceAdvice(string ProductId, string ProductName, PriceAdviceKind Kind, string TargetSupplierId, string TargetSupplierName, double CurrentPrice, double TargetPrice,
    double Qty, double Saving, double SavingPercent, DateTime? TargetPriceAt, int TargetLeadDays, IReadOnlyList<string> AskSupplierIds)
{
    public string Text => Kind switch
    {
        PriceAdviceKind.Move => Tr.T($"У «{TargetSupplierName}» дешевле на {F(Saving)} сом", $"«{TargetSupplierName}» {F(Saving)} сомго арзан", $"“{TargetSupplierName}” is cheaper by {F(Saving)} som",
            $"“{TargetSupplierName}” {F(Saving)} som daha ucuz", $"“{TargetSupplierName}” da {F(Saving)} so'm arzon"),
        PriceAdviceKind.CheaperButSlower => Tr.T($"Дешевле у «{TargetSupplierName}», но везёт {TargetLeadDays} дн.", $"«{TargetSupplierName}» арзан, бирок {TargetLeadDays} күндө жеткирет",
            $"Cheaper at “{TargetSupplierName}”, but delivery takes {TargetLeadDays} d", $"“{TargetSupplierName}” daha ucuz ama teslimat {TargetLeadDays} gün",
            $"“{TargetSupplierName}” da arzon, lekin {TargetLeadDays} kunda yetkazadi"),
        PriceAdviceKind.CheaperBelowMinSum => Tr.T($"Дешевле у «{TargetSupplierName}», но не хватит до их минимальной суммы", $"«{TargetSupplierName}» арзан, бирок алардын минималдуу суммасына жетпейт",
            $"Cheaper at “{TargetSupplierName}”, but below their minimum order sum", $"“{TargetSupplierName}” daha ucuz ama asgari tutara yetmez", $"“{TargetSupplierName}” da arzon, lekin ularning minimal summasiga yetmaydi"),
        PriceAdviceKind.StalePrice => Tr.T("Цена устарела — спросить", "Баа эскирди — сурап көрүңүз", "Price is out of date — ask", "Fiyat eski — sorun", "Narx eskirgan — so'rang"),
        _ => "",
    };

    private static string F(double v) => Math.Round(v).ToString("0", CultureInfo.InvariantCulture);
}

/// <summary>Предложение «Перенести N товаров к Б: экономия X сом» — по целевому поставщику, итог карточкой (кнопки «Перенести» / «Оставить»).</summary>
public sealed record PriceMoveOffer(string SupplierId, string SupplierName, IReadOnlyList<PriceAdvice> Items, double TotalSaving)
{
    public int Count => Items.Count;
}

public static class PriceComparison
{
    /// <summary>Совет по строке заказа. <paramref name="terms"/> — условия поставщиков (нет записи — ограничений нет: срок 0, мин. суммы нет). Лучшая цена — среди поставщиков с годной ценой
    /// (приход ≤ 60 дней, вручную ≤ 30). Предложение «Перенести» — только при экономии ≥ <see cref="ProcurementSettings.MovePercent"/> % И ≥ <see cref="ProcurementSettings.MoveMinSum"/> сом
    /// на количество заказа, сроке Б ≤ L + <see cref="ProcurementSettings.MoveLeadSlackDays"/> и если заказ Б не упрётся в его мин. сумму.</summary>
    public static PriceAdvice Advise(SupplierPriceBook book, PriceCompareLine line, IReadOnlyDictionary<string, SupplierTerms>? terms, ProcurementSettings settings, DateTime asOf)
    {
        PriceAdvice Empty(PriceAdviceKind kind = PriceAdviceKind.None, IReadOnlyList<string>? ask = null) =>
            new(line.ProductId, line.ProductName, kind, "", "", line.CurrentPrice, 0, line.Qty, 0, 0, null, 0, ask ?? Array.Empty<string>());

        if (line.Qty <= 0)
            return Empty();
        var offers = book.Offers(line.ProductId, asOf, settings);
        var current = line.CurrentPrice > 0
            ? line.CurrentPrice
            : offers.FirstOrDefault(o => string.Equals(o.SupplierId, line.CurrentSupplierId, StringComparison.OrdinalIgnoreCase))?.Price ?? 0;
        if (current <= 0)
            return Empty();

        var others = offers.Where(o => !string.Equals(o.SupplierId, line.CurrentSupplierId, StringComparison.OrdinalIgnoreCase) && o.Price < current).ToList();
        var stale = others.Where(o => !o.IsFresh && Passes(current, o.Price, line.Qty, settings)).Select(o => o.SupplierId).ToList();
        var fresh = others.Where(o => o.IsFresh).OrderBy(o => o.Price).ToList();

        terms ??= new Dictionary<string, SupplierTerms>();
        terms.TryGetValue(line.CurrentSupplierId, out var curTerms);
        var curLead = curTerms?.LeadDays ?? 0;

        PriceAdvice? firstBlocked = null;
        foreach (var o in fresh)
        {
            if (!Passes(current, o.Price, line.Qty, settings))
                continue; // мелкая экономия — не предлагаем
            var saving = Math.Round((current - o.Price) * line.Qty, 2);
            var percent = Math.Round((current - o.Price) / current * 100, 2);
            terms.TryGetValue(o.SupplierId, out var t);
            var lead = t?.LeadDays ?? 0;
            PriceAdvice Make(PriceAdviceKind kind) => new(line.ProductId, line.ProductName, kind, o.SupplierId, t?.SupplierName is { Length: > 0 } n ? n : o.SupplierName, current, o.Price, line.Qty, saving, percent,
                o.At, lead, stale);
            if (lead > curLead + settings.MoveLeadSlackDays)
            {
                firstBlocked ??= Make(PriceAdviceKind.CheaperButSlower);
                continue;
            }
            if (t is { MinOrderSum: > 0 } && t.PlannedTotal + ReceivingPricing.LineTotal(line.Qty, o.Price) + 0.004 < t.MinOrderSum)
            {
                firstBlocked ??= Make(PriceAdviceKind.CheaperBelowMinSum);
                continue;
            }
            return Make(PriceAdviceKind.Move);
        }
        if (firstBlocked is not null)
            return firstBlocked;
        return stale.Count > 0 ? Empty(PriceAdviceKind.StalePrice, stale) : Empty();
    }

    /// <summary>Экономия на количество заказа проходит оба порога (в % и в сомах).</summary>
    public static bool Passes(double currentPrice, double otherPrice, double qty, ProcurementSettings settings)
    {
        if (currentPrice <= 0 || otherPrice >= currentPrice || qty <= 0)
            return false;
        var saving = (currentPrice - otherPrice) * qty;
        var percent = (currentPrice - otherPrice) / currentPrice * 100;
        return percent + 1e-9 >= settings.MovePercent && saving + 1e-9 >= settings.MoveMinSum;
    }

    /// <summary>Итоговые карточки «Перенести N товаров к Б»: только советы <see cref="PriceAdviceKind.Move"/>, по целевому поставщику, самая большая экономия — первой.</summary>
    public static List<PriceMoveOffer> MoveOffers(IEnumerable<PriceAdvice> advices) =>
        advices.Where(a => a.Kind == PriceAdviceKind.Move).GroupBy(a => a.TargetSupplierId, StringComparer.OrdinalIgnoreCase)
            .Select(g => new PriceMoveOffer(g.Key, g.First().TargetSupplierName, g.ToList(), Math.Round(g.Sum(a => a.Saving), 2)))
            .OrderByDescending(o => o.TotalSaving).ToList();
}
