namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-28 (аудит денег/остатков, п. 1): одно правило «хватает ли веса открытых туш» и при добавлении в чек, и перед оплатой.
/// Раньше добавление учитывало остаток туши (StockAvailabilityService.CarcassCovers), а проверка перед оплатой — только остаток карточки части:
/// карточка 0, туша 10 кг, продажа в минус выключена → 1,5 кг добавились, а «Оплатить» говорило «не хватает товара».
/// Остаток ведётся только у туши: суммарный вес ВСЕХ частей этих туш в чеке не больше остатка туш. Вес туши сервер не прислал — решает сервер (как раньше).
/// </summary>
public static class CarcassStockRule
{
    /// <summary>Товар — часть открытой туши (остаток ведётся у туши).</summary>
    public static bool IsCarcassPart(string? productId) =>
        !string.IsNullOrWhiteSpace(productId) && ServerCarcasses.ForProduct(productId!).Count > 0;

    /// <summary>
    /// Хватает ли веса открытых туш товара <paramref name="productId"/> на все строки чека этих туш плюс <paramref name="extraKg"/>.
    /// Открытых туш нет — false (проверяется остаток карточки). <paramref name="cartLines"/> — строки чека (товар, количество в единицах остатка, кг).
    /// Туши связываются через общие части: часть А в тушах 1 и 2, часть Б в туше 2 — вес А и Б делит остаток туш 1+2.
    /// </summary>
    public static bool Covers(string productId, double extraKg, IEnumerable<(string ProductId, double Kg)> cartLines)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return false;
        var first = ServerCarcasses.ForProduct(productId);
        if (first.Count == 0)
            return false;

        // замыкание: туши товара → их части → туши этих частей …
        var carcasses = new Dictionary<string, ServerCarcass>(StringComparer.OrdinalIgnoreCase);
        var products = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { productId.Trim() };
        var queue = new Queue<ServerCarcass>(first);
        while (queue.Count > 0)
        {
            var c = queue.Dequeue();
            if (!carcasses.TryAdd(c.Id ?? "", c))
                continue;
            foreach (var p in c.ProductIds)
            {
                if (string.IsNullOrWhiteSpace(p) || !products.Add(p.Trim()))
                    continue;
                foreach (var more in ServerCarcasses.ForProduct(p.Trim()))
                    if (!carcasses.ContainsKey(more.Id ?? ""))
                        queue.Enqueue(more);
            }
        }

        if (carcasses.Values.Any(c => c.RemainingKg is null))
            return true;

        var needed = (decimal)Math.Max(0, extraKg);
        foreach (var (pid, kg) in cartLines)
            if (!string.IsNullOrWhiteSpace(pid) && products.Contains(pid.Trim()) && kg > 0)
                needed += (decimal)kg;
        return carcasses.Values.Sum(c => c.RemainingKg ?? 0m) + 0.0005m >= needed;
    }
}
