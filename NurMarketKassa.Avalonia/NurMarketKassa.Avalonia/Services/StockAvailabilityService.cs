using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Services;

public sealed class StockLineStatus
{
    public double Warehouse { get; init; }
    public double Reserved { get; init; }
    public double Available { get; init; }
    public double LineQty { get; init; }
    public bool IsInsufficient { get; init; }
}

/// <summary>Доступный остаток с учётом резерва в отложенных чеках (Avalonia).</summary>
public static class StockAvailabilityService
{
    /// <summary>2026-09-13: общий поиск плитки товара — раньше был только внутри
    /// GetWarehouseQuantity; теперь нужен и другим методам ниже, чтобы конвертировать строки
    /// поштучной продажи из упаковки в единицы остатка (см. CartDisplayHelper.
    /// LineQuantityInStockUnits) — иначе зарезервированное/находящееся в корзине количество
    /// считалось в штуках, а склад — в упаковках, что завышало "резерв" и могло ложно
    /// заблокировать добавление товара в чек.</summary>
    // 2026-12-22 (аудит В-6): плитка по готовому индексу id (CatalogCacheService.FindProductById), а не проходом по 15 тыс. плиток на каждую строку чека.
    private static CatalogProductTileVm? ResolveTile(string productId) =>
        CatalogCacheService.FindProductById(productId)
        ?? LocalProductRepository.Instance.TryGetTileBySku(productId);

    public static double GetWarehouseQuantity(string productId)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return 0;

        return ResolveTile(productId)?.Quantity ?? 0;
    }

    public static double CalculateReservedQuantity(string productId, string? excludeDeferredEntryId = null)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return 0;

        // 2026-10-20, живая проверка (большой чек медленный): при перестройке строк чека это считалось для
        // каждой строки — файл отложенных чеков читался и разбирался сотни раз за скан. В пакете перестройки
        // (LookupBatch) файл читается один раз; вне пакета — как раньше.
        var tile = LookupBatch.Memo("stock-tile|" + productId, () => ResolveTile(productId));
        double sum = 0;
        // 2026-12-22 (аудит В-5): строки отложенных чеков — из снимка в памяти (DeferredCartsStore.ReserveEntries): файл не читается и JSON не разбирается на каждый скан в UI-потоке.
        foreach (var entry in DeferredCartsStore.ReserveEntries())
        {
            if (!string.IsNullOrEmpty(excludeDeferredEntryId) &&
                string.Equals(entry.Id, excludeDeferredEntryId, StringComparison.Ordinal))
                continue;
            if (!entry.LinesByProduct.TryGetValue(productId, out var lines))
                continue;
            foreach (var line in lines)
                sum += CartDisplayHelper.LineQuantityInStockUnits(line, tile);
        }

        return sum;
    }

    public static double GetCurrentCartQuantity(string productId, ICartService cart)
    {
        if (string.IsNullOrWhiteSpace(productId) || !cart.HasCart)
            return 0;

        var tile = ResolveTile(productId);
        return CartDisplayHelper.EnumerateItems(cart.Root)
            .Where(it => string.Equals(CartDisplayHelper.TryProductId(it), productId, StringComparison.OrdinalIgnoreCase))
            .Sum(it => CartDisplayHelper.LineQuantityInStockUnits(it, tile));
    }

    public static double GetAvailableToAdd(
        string productId,
        ICartService cart,
        string? excludeDeferredEntryId = null,
        double additionalReserved = 0)
    {
        var warehouse = GetWarehouseQuantity(productId);
        var reserved = CalculateReservedQuantity(productId, excludeDeferredEntryId);
        var inCart = GetCurrentCartQuantity(productId, cart);
        return Math.Max(0, warehouse - reserved - Math.Max(0, additionalReserved) - inCart);
    }

    /// <summary>Услуга продаётся без остатка: «Аренда», «Распил», «Доставка» не лежат на полке.
    /// 2026-09-24, живой случай: «Тест услуги» с нулевым остатком не пробивалась — касса
    /// требовала остаток, как у товара.</summary>
    public static bool IsService(string productId) =>
        !string.IsNullOrWhiteSpace(productId) && ResolveTile(productId)?.IsService == true;

    public static bool CanAddQuantity(
        string productId,
        double qtyToAdd,
        ICartService cart,
        string? excludeDeferredEntryId = null,
        double additionalReserved = 0)
    {
        // 2026-11-21: «Продавать товар без остатка (в минус)» включено (по умолчанию) — остаток не блокирует; мягкая отметка — WouldGoNegative.
        if (qtyToAdd <= 0 || IsService(productId) || NegativeStockPolicy.Enabled)
            return true;
        // 2026-12-26 (живая проверка 1.18.15: продажа в минус выключена по умолчанию): товар — часть ОТКРЫТОЙ туши, остаток ведётся у туши, а не у карточки —
        //   нулевой остаток карточки не блокирует, пока у открытых туш хватает веса (вес неизвестен — решает сервер, как и при проведении чека: NegativeStockPolicy «туша»).
        // 2026-12-28 (аудит денег/остатков, п. 1): вес считается по ВСЕМ частям этих туш в чеке (раньше — только этого товара), то же правило — перед оплатой (EvaluateCurrentCart).
        if (CarcassStockRule.Covers(productId, qtyToAdd, CartLinesInStockUnits(cart)))
            return true;

        var available = GetAvailableToAdd(productId, cart, excludeDeferredEntryId, additionalReserved);
        return NegativeStockPolicy.HasStock(available, qtyToAdd, isService: false, PieceOptionOf(productId)); // 2026-12-22 (В-1): допуск полштуки у товара из пачки
    }

    /// <summary>2026-12-28 (аудит денег/остатков, п. 1): строки чека (товар, количество в единицах остатка) — для общего правила туш <see cref="CarcassStockRule.Covers"/>.</summary>
    private static List<(string ProductId, double Kg)> CartLinesInStockUnits(ICartService cart)
    {
        var lines = new List<(string, double)>();
        if (!cart.HasCart)
            return lines;
        foreach (var it in CartDisplayHelper.EnumerateItems(cart.Root))
        {
            var productId = CartDisplayHelper.TryProductId(it);
            if (!string.IsNullOrEmpty(productId))
                lines.Add((productId, CartDisplayHelper.LineQuantityInStockUnits(it, ResolveTile(productId))));
        }
        return lines;
    }

    /// <summary>2026-12-22 (приёмка Fable В-1): упаковка товара «поштучно из упаковки» — для допуска хвоста округления сервера (<see cref="NegativeStockPolicy.Tolerance"/>).</summary>
    private static ProductPackageOption? PieceOptionOf(string productId) =>
        string.IsNullOrWhiteSpace(productId) ? null : LookupBatch.Memo("stock-tile|" + productId, () => ResolveTile(productId))?.PieceOption;

    /// <summary>2026-11-21: после добавления остаток товара реально уйдёт в минус (настройка не учитывается — это чистая проверка, для мягкой отметки кассиру).</summary>
    public static bool WouldGoNegative(
        string productId,
        double qtyToAdd,
        ICartService cart,
        string? excludeDeferredEntryId = null,
        double additionalReserved = 0) =>
        !NegativeStockPolicy.HasStock(
            GetAvailableToAdd(productId, cart, excludeDeferredEntryId, additionalReserved), qtyToAdd, IsService(productId), PieceOptionOf(productId)); // 2026-12-22 (В-1): хвост округления пачки — не минус

    public static StockLineStatus EvaluateCartLine(
        string productId,
        double lineQty,
        string? excludeDeferredEntryId = null,
        double additionalReserved = 0)
    {
        var warehouse = GetWarehouseQuantity(productId);
        var reserved = CalculateReservedQuantity(productId, excludeDeferredEntryId);
        var totalReserved = reserved + Math.Max(0, additionalReserved);
        var available = Math.Max(0, warehouse - totalReserved);
        var insufficient = lineQty > available + NegativeStockPolicy.Tolerance(PieceOptionOf(productId)); // 2026-12-22 (В-1): тот же допуск полштуки, что при добавлении — иначе последняя штука пачки не оплачивается

        return new StockLineStatus
        {
            Warehouse = warehouse,
            Reserved = totalReserved,
            Available = available,
            LineQty = lineQty,
            IsInsufficient = insufficient,
        };
    }

    public static IReadOnlyList<(string Title, StockLineStatus Status)> EvaluateCurrentCart(
        ICartService cart,
        string? excludeDeferredEntryId = null,
        Func<string, double>? additionalReservedLookup = null)
    {
        if (!cart.HasCart || NegativeStockPolicy.Enabled) // 2026-11-21: продажа в минус разрешена — оплату по остатку не блокируем
            return Array.Empty<(string, StockLineStatus)>();

        var issues = new List<(string, StockLineStatus)>();
        List<(string ProductId, double Kg)>? lines = null;
        foreach (var it in CartDisplayHelper.EnumerateItems(cart.Root))
        {
            var productId = CartDisplayHelper.TryProductId(it);
            if (string.IsNullOrEmpty(productId) || IsService(productId))
                continue;
            // 2026-12-28 (аудит денег/остатков, п. 1): часть открытой туши — то же правило, что при добавлении (CanAddQuantity): вес всех частей этих туш в чеке ≤ остатка туш.
            //   Раньше здесь смотрелся только остаток карточки (у части он 0) — «Оплатить» показывало «не хватает товара» на то, что добавилось без вопросов.
            if (CarcassStockRule.IsCarcassPart(productId) && CarcassStockRule.Covers(productId, 0, lines ??= CartLinesInStockUnits(cart)))
                continue;

            var qty = CartDisplayHelper.LineQuantityInStockUnits(it, ResolveTile(productId));
            var additionalReserved = additionalReservedLookup?.Invoke(productId) ?? 0;
            var status = EvaluateCartLine(productId, qty, excludeDeferredEntryId, additionalReserved);
            if (status.IsInsufficient)
                issues.Add((CartDisplayHelper.ItemName(it), status));
        }

        return issues;
    }

}
