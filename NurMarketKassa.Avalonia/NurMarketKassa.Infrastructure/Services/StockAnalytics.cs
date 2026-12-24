using NurMarketKassa.Core.Application;
using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Services;

/// <summary>2026-11-27 (владелец: «Аналитика товаров в десктоп тоже добавь! Общее количество товаров, категории, общее количество, заканчивается — подробнее»):
/// ОДИН расчёт аналитики склада/товаров по каталогу (<see cref="CatalogCacheService.Products"/>) — для вкладки «Склад» раздела «Аналитика» программы владельца и
/// для выгрузки в Excel (<see cref="StockAnalyticsExport"/>). Формулы те же, что у итогов «Склад → Товары» (WarehouseWindow.RefreshWarehouseTotals): позиции — все товары каталога,
/// единицы — сумма остатков, стоимость по закупке и по продаже — остаток × цена, «заканчивается» — <see cref="CatalogProductTileVm.IsLowStock"/> при остатке больше нуля
/// (минимум карточки или общий порог 10), «нет в наличии» — остаток ноль и меньше. Деньги не округляются (показ — MoneyText), закупка без права на неё в отчёт не попадает вовсе.
/// 2026-12-21 («Стоимость остатков», решение как в мобилке): в стоимость идут только остатки больше нуля (минусовые не вычитаются, их число — Negative); товар без закупки не входит в сумму закупки и в прибыль (число — NoPurchase).</summary>
public static class StockAnalytics
{
    /// <summary>Сколько товаров в списке «Самые дорогие остатки».</summary>
    public const int TopCount = 20;

    /// <summary>Ключ категории «Без категории» в фильтре (пустая строка); null в фильтре — все категории.</summary>
    public const string NoCategoryKey = "";

    public static string NoCategoryLabel => Tr.T("Без категории", "Категориясыз", "No category", "Kategorisiz", "Kategoriyasiz");

    /// <summary>Название категории товара без пробелов по краям; пусто — «Без категории».</summary>
    public static string CategoryKeyOf(CatalogProductTileVm p) => (p.Category ?? "").Trim();

    /// <summary>Категории каталога для выбора (по алфавиту, без «Без категории» — её добавляет окно, если такие товары есть) и признак, что такие товары есть.</summary>
    public static (IReadOnlyList<string> Names, bool HasNone) CategoryOptions(IEnumerable<CatalogProductTileVm> products)
    {
        var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var none = false;
        foreach (var p in products)
        {
            var key = CategoryKeyOf(p);
            if (key.Length == 0)
                none = true;
            else
                names.Add(key);
        }

        return (names.ToList(), none);
    }

    /// <param name="category">null — все; <see cref="NoCategoryKey"/> — только без категории; иначе название категории.</param>
    /// <param name="search">Единый поиск (<see cref="SearchMatch"/>) по названию, штрихкоду, артикулу, категории, бренду.</param>
    /// <param name="showPurchase">Есть ли у роли право видеть закупку (<c>WarehouseWindow.RevisionShowPurchase</c>). Нет — закупочные суммы и наценка пустые (null).</param>
    public static StockAnalyticsReport Build(IEnumerable<CatalogProductTileVm> products, bool showPurchase, string? category = null, string? search = null)
    {
        // Копия массивом: каталог обновляется в UI-потоке, а расчёт может идти в фоне.
        var source = products.ToArray().AsEnumerable();
        if (category is not null)
            source = source.Where(p => string.Equals(CategoryKeyOf(p), category, StringComparison.CurrentCultureIgnoreCase));
        if (!string.IsNullOrWhiteSpace(search))
            source = source.Where(p => SearchMatch.Matches(search, p.SearchKey));

        var rows = new List<StockProductRow>();
        int noPrice = 0, noBarcode = 0, noCategory = 0, negative = 0, noPurchase = 0;
        foreach (var p in source)
        {
            // 2026-12-22 (аудит программы владельца 22.12, п. 4 топа): деньги — decimal (было double: суммы тысяч товаров давали «хвосты»); количество остаётся double, как в каталоге
            var salePrice = OwnerJsonMoney.FromDouble(LocalCartService.ParsePrice(p.PriceLine ?? ""));
            var purchasePrice = OwnerJsonMoney.FromDouble(p.PurchasePrice);
            var qty = OwnerJsonMoney.FromDouble(p.Quantity);
            var min = p.MinQuantity is > 0 ? p.MinQuantity.Value : 0;
            // 2026-12-21 («Стоимость остатков»): в суммы идут только товары с остатком больше нуля (минус и ноль — не стоимость, минус считается отдельно в Negative);
            // услуга остатка не имеет. Товар из упаковки: Quantity — упаковки, цена карточки — цена упаковки, формула та же. Нет закупки — в сумму закупки и в прибыль не входит.
            var counted = p.Quantity > 0 && !p.IsService;
            var hasPurchase = counted && purchasePrice > 0;
            var row = new StockProductRow(
                p.Id, p.Title, CategoryKeyOf(p), p.Unit ?? "", p.Quantity, min,
                min, // 2026-12-05: порог — только «Минимальный остаток» карточки (как на сервере)
                salePrice, showPurchase ? purchasePrice : null,
                counted ? qty * salePrice : 0m, showPurchase ? (hasPurchase ? qty * purchasePrice : 0m) : null,
                p.IsRunningLow, // 2026-12-03: то же правило, что у «Склада» и колокольчика
                PackSize: p.MustWeigh ? 0 : p.PieceOption?.QuantityInPackage ?? 0); // 2026-12-21 (баг «5.75 шт»): остаток в упаковках — для подписи «5 уп. + 3 шт»
            rows.Add(row);

            if (showPurchase && counted && !hasPurchase)
                noPurchase++;
            if (salePrice <= 0)
                noPrice++;
            // Штрихкод: услуга его не имеет, у весового товара вместо него PLU весов — они в «без штрихкода» не считаются.
            if (string.IsNullOrWhiteSpace(p.Barcode) && !p.IsService && p.Plu is not > 0)
                noBarcode++;
            if (row.Category.Length == 0)
                noCategory++;
            if (p.IsNegativeStock)
                negative++;
        }

        var saleValue = rows.Sum(r => r.SaleValue);
        decimal? purchaseValue = showPurchase ? rows.Sum(r => r.PurchaseValue ?? 0m) : null;
        decimal? profit = showPurchase ? rows.Sum(r => r.Profit ?? 0m) : null; // 2026-12-21: прибыль — только по товарам с закупкой
        var positiveTotal = rows.Where(r => r.SaleValue > 0).Sum(r => r.SaleValue);

        var categories = rows
            .GroupBy(r => r.Category, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new StockCategoryRow(
                g.Key.Length == 0 ? NoCategoryLabel : g.Key,
                g.Key.Length == 0,
                g.Count(),
                g.Sum(r => r.Quantity),
                g.Sum(r => r.SaleValue),
                showPurchase ? g.Sum(r => r.PurchaseValue ?? 0m) : null,
                g.Count(r => r.Low),
                g.Count(r => r.IsOut),
                positiveTotal > 0 ? (double)(Math.Max(0m, g.Sum(r => r.SaleValue)) / positiveTotal * 100m) : 0, // доля — процент, не деньги
                g.OrderByDescending(r => r.SaleValue).ThenBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ToList(),
                showPurchase ? g.Sum(r => r.Profit ?? 0m) : null))
            .OrderByDescending(c => c.SaleValue)
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return new StockAnalyticsReport
        {
            ShowPurchase = showPurchase,
            Positions = rows.Count,
            Units = rows.Sum(r => r.Quantity),
            SaleValue = saleValue,
            PurchaseValue = purchaseValue,
            Markup = profit,
            MarkupPercent = purchaseValue is > 0 && profit is { } pf ? (double)(pf / purchaseValue.Value * 100m) : null,
            BuiltAt = DateTime.Now,
            NoPurchase = noPurchase,
            OutOfStock = rows.Count(r => r.IsOut),
            Low = rows.Count(r => r.Low),
            Negative = negative,
            NoPrice = noPrice,
            NoBarcode = noBarcode,
            NoCategory = noCategory,
            Categories = categories,
            LowItems = rows.Where(r => r.Low).OrderBy(r => r.Quantity / r.Threshold).ThenBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ToList(),
            OutItems = rows.Where(r => r.IsOut).OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ToList(),
            TopByValue = rows.Where(r => r.SaleValue > 0).OrderByDescending(r => r.SaleValue).Take(TopCount).ToList(),
        };
    }
}

/// <summary>Один товар в аналитике склада. <c>PurchasePrice</c> и <c>PurchaseValue</c> — null, если у роли нет права видеть закупку.</summary>
/// <param name="MinQuantity">«Минимальный остаток» карточки; 0 — не задан.</param>
/// <param name="Threshold">Порог «заканчивается»: минимум карточки; 0 — порога нет.</param>
/// <param name="PackSize">2026-12-21: штук в упаковке у товара «поштучно из упаковки» (остаток тогда в упаковках); 0 — обычный товар. Только для подписи остатка, расчёты по Quantity.</param>
public sealed record StockProductRow(
    string Id, string Title, string Category, string Unit, double Quantity, double MinQuantity, double Threshold,
    decimal SalePrice, decimal? PurchasePrice, decimal SaleValue, decimal? PurchaseValue, bool Low, double PackSize = 0)
{
    /// <summary>Нет в наличии: остаток ноль и меньше (минус тоже).</summary>
    public bool IsOut => Quantity <= 0;

    /// <summary>2026-12-21: будущая прибыль по товару (продажа − закупка); null — закупка скрыта правом или не указана (товар в прибыль не входит).</summary>
    public decimal? Profit => PurchaseValue is > 0 ? SaleValue - PurchaseValue : null;
}

/// <summary>Категория в аналитике склада: сколько товаров, единиц, денег, сколько заканчивается и нет в наличии.</summary>
public sealed record StockCategoryRow(
    string Name, bool IsNone, int Positions, double Units, decimal SaleValue, decimal? PurchaseValue, int Low, int OutOfStock, double Share,
    IReadOnlyList<StockProductRow> Products, decimal? Profit = null);

/// <summary>Итоги аналитики склада (<see cref="StockAnalytics.Build"/>).</summary>
public sealed class StockAnalyticsReport
{
    public bool ShowPurchase { get; init; }
    public int Positions { get; init; }
    public double Units { get; init; }
    public decimal SaleValue { get; init; }
    public decimal? PurchaseValue { get; init; }
    public decimal? Markup { get; init; }
    /// <summary>2026-12-22 (аудит 22.12): когда посчитано — «на момент …» на экране и в Excel (данные — каталог этой кассы на это время).</summary>
    public DateTime BuiltAt { get; init; } = DateTime.Now;
    public double? MarkupPercent { get; init; }
    public int OutOfStock { get; init; }
    public int Low { get; init; }
    public int Negative { get; init; }
    /// <summary>2026-12-21: товаров с остатком, у которых закупка не указана (в закупку и прибыль не входят); без права на закупку — 0.</summary>
    public int NoPurchase { get; init; }
    public int NoPrice { get; init; }
    public int NoBarcode { get; init; }
    public int NoCategory { get; init; }
    public IReadOnlyList<StockCategoryRow> Categories { get; init; } = [];
    public IReadOnlyList<StockProductRow> LowItems { get; init; } = [];
    public IReadOnlyList<StockProductRow> OutItems { get; init; } = [];
    public IReadOnlyList<StockProductRow> TopByValue { get; init; } = [];
}
