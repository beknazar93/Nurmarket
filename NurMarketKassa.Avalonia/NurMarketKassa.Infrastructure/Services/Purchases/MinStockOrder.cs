using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

// 2026-12-06 (ТЗ «склад лучше UMAG», волна 2): заказ поставщику по «Минимальному остатку» карточки товара. Чистые правила без экрана и сети:
// какие товары ниже минимума, сколько заказать до минимума, как сгруппировать по поставщику. Заказ потом сохраняется обычным PurchasesStore.SaveOrder
// (вкладка «Заказы поставщикам»); сервер не меняется.

/// <summary>Товар для расчёта «ниже минимума»: остаток, минимум карточки, последняя закупка и поставщик (из карточки или прихода; пусто — не известен).</summary>
public sealed record MinStockProduct(string Id, string Name, string Barcode, string Code, string Unit, double Stock, double MinQuantity, double PurchasePrice, bool IsWeighted,
    string SupplierId = "", string SupplierName = "");

/// <summary>Строка заказа: товар и сколько заказать (кассир может поменять).</summary>
public sealed record MinStockLine(MinStockProduct Product, double Qty)
{
    public double Sum => Math.Round(ReceivingPricing.LineTotal(Qty, Product.PurchasePrice), 2, MidpointRounding.AwayFromZero);
}

/// <summary>Один поставщик и его товары ниже минимума. SupplierId и SupplierName пустые — «Без поставщика» (поставщика выбирают вручную).</summary>
public sealed record MinStockGroup(string SupplierId, string SupplierName, IReadOnlyList<MinStockLine> Lines)
{
    public bool HasSupplier => SupplierId.Length > 0 || SupplierName.Length > 0;
}

public static class MinStockOrder
{
    /// <summary>Ниже минимума: минимум задан (&gt; 0) и остаток строго меньше (при равенстве заказывать нечего — до минимума ноль).</summary>
    public static bool IsBelow(double stock, double minQuantity) => minQuantity > 0 && Math.Max(0, stock) < minQuantity;

    /// <summary>Сколько заказать до минимума: минимум − остаток (отрицательный остаток считается нулём, как в «Рекомендуемом заказе»),
    /// вверх до целого (весовые — до 0,001), затем кратность упаковки и минимальная партия по правилам «Автозаказа v2» (если переданы).</summary>
    public static double Need(MinStockProduct p, PlannerOrderRule? rule = null)
    {
        if (!IsBelow(p.Stock, p.MinQuantity))
            return 0;
        var raw = Math.Round(p.MinQuantity - Math.Max(0, p.Stock), 6);
        var qty = p.IsWeighted ? Math.Ceiling(raw * 1000 - 1e-9) / 1000 : Math.Ceiling(raw);
        return PlannerV2Math.ApplyRule(qty, rule, p.IsWeighted);
    }

    /// <summary>Группы по поставщику: поставщики по алфавиту, «Без поставщика» последним; в группе — товары по названию. Товары, которым заказывать нечего, не входят.</summary>
    public static List<MinStockGroup> Build(IEnumerable<MinStockProduct> products, IReadOnlyDictionary<string, PlannerOrderRule>? rules = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = new List<MinStockLine>();
        foreach (var p in products)
        {
            if (p.Id.Length == 0 || !seen.Add(p.Id))
                continue;
            PlannerOrderRule? rule = null;
            rules?.TryGetValue(p.Id, out rule);
            var qty = Need(p, rule);
            if (qty > 0)
                lines.Add(new MinStockLine(p, qty));
        }
        return lines
            .GroupBy(l => l.Product.SupplierId.Length > 0 ? "id:" + l.Product.SupplierId : l.Product.SupplierName.Trim().Length > 0 ? "name:" + l.Product.SupplierName.Trim().ToLowerInvariant() : "", StringComparer.Ordinal)
            .Select(g =>
            {
                var first = g.First().Product;
                return new MinStockGroup(first.SupplierId, first.SupplierName.Trim(), g.OrderBy(l => l.Product.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
            })
            .OrderBy(g => g.HasSupplier ? 0 : 1)
            .ThenBy(g => g.SupplierName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Товары каталога → входные данные. Поставщик — по названию из карточки товара (ClientName) среди поставщиков сервера; нет в карточке — из
    /// <paramref name="supplierByProduct"/> (товар → поставщик по его списку товаров/приходам), иначе «Без поставщика». Услуги и товары без минимума пропускаются.</summary>
    public static List<MinStockProduct> FromTiles(IEnumerable<CatalogProductTileVm> tiles, IReadOnlyList<SupplierInfo> suppliers, IReadOnlyDictionary<string, SupplierInfo>? supplierByProduct = null)
    {
        var byName = new Dictionary<string, SupplierInfo>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var s in suppliers)
            if (s.Name.Trim().Length > 0)
                byName.TryAdd(s.Name.Trim(), s);
        var list = new List<MinStockProduct>();
        foreach (var t in tiles)
        {
            if (t.IsService || string.IsNullOrWhiteSpace(t.Id) || !IsBelow(t.Quantity, t.MinQuantity ?? 0))
                continue;
            SupplierInfo? supplier = null;
            var cardName = (t.ClientName ?? "").Trim();
            if (cardName.Length > 0)
                byName.TryGetValue(cardName, out supplier);
            if (supplier is null && supplierByProduct is not null)
                supplierByProduct.TryGetValue(t.Id, out supplier);
            list.Add(new MinStockProduct(t.Id, t.Title, t.Barcode ?? "", t.ProductCode ?? "", string.IsNullOrWhiteSpace(t.Unit) ? "шт" : t.Unit!, t.Quantity, t.MinQuantity ?? 0, t.PurchasePrice, t.IsWeighted,
                supplier?.Id ?? "", supplier?.Name ?? cardName));
        }
        return list;
    }

    /// <summary>Введённое количество — до 0,001 (как поле «Заказать» в «Рекомендуемом заказе»).</summary>
    public static double NormalizeQty(double v) => Math.Round(v, 3);

    /// <summary>Сумма заказа группы по закупочным ценам с учётом правок количества (нет правки — как посчитано). Деньги считает не окно, а здесь.</summary>
    public static double Total(MinStockGroup group, IReadOnlyDictionary<string, double>? qty) =>
        Math.Round(group.Lines.Sum(l => ReceivingPricing.LineTotal(QtyOf(l, qty), l.Product.PurchasePrice)), 2, MidpointRounding.AwayFromZero);

    /// <summary>Сколько строк группы попадёт в заказ (количество больше нуля).</summary>
    public static int Positions(MinStockGroup group, IReadOnlyDictionary<string, double>? qty) => group.Lines.Count(l => QtyOf(l, qty) > 0);

    private static double QtyOf(MinStockLine line, IReadOnlyDictionary<string, double>? qty) =>
        qty is not null && qty.TryGetValue(line.Product.Id, out var edited) ? edited : line.Qty;

    /// <summary>Заказ поставщику из группы (черновик): строки с количеством &gt; 0. <paramref name="qty"/> — правки кассира по товару (нет — как посчитано).</summary>
    public static PurchaseOrder ToOrder(MinStockGroup group, SupplierInfo? supplier, IReadOnlyDictionary<string, double>? qty, string author)
    {
        var order = new PurchaseOrder
        {
            SupplierId = supplier?.Id ?? group.SupplierId,
            SupplierName = supplier?.Name ?? group.SupplierName,
            SupplierPhone = supplier?.Phone ?? "",
            Author = author,
            Note = Tr.T("Создан по минимальному остатку", "Минималдуу калдык боюнча түзүлдү", "Created from minimum stock", "Minimum stoğa göre oluşturuldu", "Minimal qoldiq bo'yicha yaratildi"),
        };
        foreach (var l in group.Lines)
        {
            var q = QtyOf(l, qty);
            if (q > 0)
                order.Lines.Add(new PurchaseOrderLine { ProductId = l.Product.Id, Name = l.Product.Name, Code = l.Product.Code.Length > 0 ? l.Product.Code : l.Product.Barcode, Unit = l.Product.Unit, Qty = q, Price = l.Product.PurchasePrice });
        }
        return order;
    }
}
