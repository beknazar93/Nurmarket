namespace NurMarketKassa.Services;

/// <summary>2026-12-23 (аудит владельца №6, п. 7): круговая «Все товары» в «Финансах». Было — доли по КОЛИЧЕСТВУ: 50 кг мяса сравнивались с 50 пачками,
/// «Остальные» складывали кг и шт без единицы, а «{0:N0}» показывал 0,4 кг как «0 кг». Теперь доли — по стоимости остатка в сомах (остаток × цена продажи),
/// в подписи — сумма и остаток со своей единицей («0,4 кг»), у «Остальных» — отдельно штуки и килограммы. Товары без цены в доли не входят (их число — в <see cref="Result.NoPrice"/>).</summary>
public static class StockValuePie
{
    public readonly record struct Item(string Title, double Quantity, bool Weighed, double Price);

    public sealed record Slice(string Label, double Value, string Caption);

    public sealed record Result(IReadOnlyList<Slice> Slices, int NoPrice);

    public static Result Build(IEnumerable<Item> items, int topSlices, string kg, string pcs, string others)
    {
        var inStock = items.Where(i => i.Quantity > 0).ToList();
        var priced = inStock.Where(i => i.Price > 0)
            .Select(i => (Item: i, Value: (decimal)i.Quantity * (decimal)i.Price))
            .OrderByDescending(x => x.Value)
            .ToList();
        string Qty(double q, bool weighed) => MoneyText.Qty(q) + " " + (weighed ? kg : pcs);
        var slices = priced.Take(topSlices)
            .Select(x => new Slice(x.Item.Title, (double)x.Value, MoneyText.SomWhole(x.Value) + " · " + Qty(x.Item.Quantity, x.Item.Weighed)))
            .ToList();
        var rest = priced.Skip(topSlices).ToList();
        if (rest.Count > 0)
        {
            var value = rest.Sum(x => x.Value);
            var pieces = rest.Where(x => !x.Item.Weighed).Sum(x => x.Item.Quantity);
            var weight = rest.Where(x => x.Item.Weighed).Sum(x => x.Item.Quantity);
            var units = new List<string>();
            if (pieces > 0)
                units.Add(Qty(pieces, false));
            if (weight > 0)
                units.Add(Qty(weight, true));
            slices.Add(new Slice(others, (double)value, MoneyText.SomWhole(value) + (units.Count > 0 ? " · " + string.Join(" + ", units) : "")));
        }
        return new Result(slices, inStock.Count - priced.Count);
    }
}
