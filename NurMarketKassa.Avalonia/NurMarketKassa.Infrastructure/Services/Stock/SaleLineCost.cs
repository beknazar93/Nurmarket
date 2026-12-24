using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>Откуда взята себестоимость строки чека.</summary>
public enum SaleLineCostSource
{
    /// <summary>2026-12-20 (ответ Умара): <c>cogs</c> строки — готовая себестоимость строки (сумма), сервер считает сам.</summary>
    Cogs,
    /// <summary>2026-12-20 (ответ Умара): <c>unit_cost</c> строки (4 знака) × количество.</summary>
    UnitCost,
    /// <summary><c>allocations</c> строки: qty × unit_cost по партиям (зафиксировано при продаже).</summary>
    Allocations,
    /// <summary><c>cost_price</c> строки чека (за единицу, зафиксирована сервером при продаже).</summary>
    LineCostPrice,
    /// <summary>Запасной вариант: ТЕКУЩАЯ закупка из каталога. Меняется с новым приходом — для старых продаж это приближение.</summary>
    Catalog,
    /// <summary>Ничего не известно — себестоимость 0.</summary>
    Unknown,
}

/// <summary>Себестоимость строки; <see cref="Approximate"/> — хоть часть взята по текущей закупке каталога («≈ по текущей закупке»).</summary>
public readonly record struct SaleLineCostResult(decimal Cost, SaleLineCostSource Source, bool Approximate);

/// <summary>2026-12-20 (баг владельца: «себестоимость старой партии меняется после прихода новой»): себестоимость строки чека берётся из САМОГО чека,
/// а не из текущей закупки товара. Порядок: 1) сумма allocations (qty × unit_cost), 2) cost_price строки (за единицу), 3) закупка из каталога (запасной).
/// Один чистый метод на «Продажи», «Финансы» и разбор товара.</summary>
public static class SaleLineCost
{
    private const decimal Eps = 0.0005m;

    public static SaleLineCostResult Resolve(IReadOnlyList<SaleAllocation>? allocations, decimal qty, decimal? lineCostPrice, decimal catalogPurchasePrice,
        decimal? lineCogs = null, decimal? lineUnitCost = null, decimal? chainQty = null)
    {
        // 2026-12-20 (ответ Умара, сервер в бою): порядок — cogs (сумма по строке) → unit_cost × qty → allocations → cost_price (за единицу, округлён до 2 знаков) → каталог.
        // Без права видеть закупку cogs и unit_cost приходят null — это «неизвестно», а не 0: идём дальше по порядку.
        // 2026-12-21 (проверка): ноль при проданном количестве — тоже «не посчитано» (как unit_cost <= 0 в allocations), а не бесплатный товар: идём дальше по цепочке, результат «≈».
        var zeroSuspect = false;
        if (lineCogs is { } cg)
        {
            if (cg > 0m || (cg == 0m && qty <= 0m))
                return new SaleLineCostResult(cg, SaleLineCostSource.Cogs, false);
            if (cg == 0m)
                zeroSuspect = true;
        }
        if (lineUnitCost is { } uc)
        {
            if (uc > 0m || (uc == 0m && qty <= 0m))
                return new SaleLineCostResult(uc * qty, SaleLineCostSource.UnitCost, false);
            if (uc == 0m)
                zeroSuspect = true;
        }
        // 2026-12-22 (В-2): chainQty — количество в единице партий/закупки (пачки у строки «штуки из пачки»); cogs/unit_cost выше — за штуку, от qty.
        var chain = ResolveChain(allocations, chainQty ?? qty, lineCostPrice, catalogPurchasePrice);
        return zeroSuspect && !chain.Approximate ? chain with { Approximate = true } : chain;
    }

    private static SaleLineCostResult ResolveChain(IReadOnlyList<SaleAllocation>? allocations, decimal qty, decimal? lineCostPrice, decimal catalogPurchasePrice)
    {
        // Единица для остатка, не покрытого партиями: сначала cost_price чека, потом каталог.
        var fallbackUnit = lineCostPrice is > 0m ? lineCostPrice : catalogPurchasePrice > 0m ? catalogPurchasePrice : (decimal?)null;
        var fallbackSource = lineCostPrice is > 0m ? SaleLineCostSource.LineCostPrice : SaleLineCostSource.Catalog;

        // 2026-12-20 (проверка): unit_cost <= 0 или нет — стоимость партии НЕИЗВЕСТНА (ноль от сервера — «не посчитано», а не бесплатный товар): такой кусок добирается как остаток, молча по 0 не считается.
        decimal cost = 0m, allocated = 0m;
        var anyBad = false;
        if (allocations is { Count: > 0 })
        {
            foreach (var a in allocations)
            {
                if (a.UnitCost is > 0)
                {
                    cost += (decimal)a.Qty * (decimal)a.UnitCost.Value;
                    allocated += (decimal)a.Qty;
                }
                else if (a.Qty > 0)
                    anyBad = true;
            }
        }

        if (allocated > 0m)
        {
            var rest = qty - allocated;
            if (rest > Eps)
            {
                if (fallbackUnit is { } u)
                    return new SaleLineCostResult(cost + rest * u, SaleLineCostSource.Allocations, fallbackSource == SaleLineCostSource.Catalog || anyBad);
                // остаток не покрыт ни партиями, ни cost_price, ни каталогом — он посчитан по 0: честно «≈»
                return new SaleLineCostResult(cost, SaleLineCostSource.Allocations, true);
            }
            return new SaleLineCostResult(cost, SaleLineCostSource.Allocations, anyBad);
        }

        if (lineCostPrice is > 0m)
            return new SaleLineCostResult(lineCostPrice.Value * qty, SaleLineCostSource.LineCostPrice, anyBad);
        if (catalogPurchasePrice > 0m)
            return new SaleLineCostResult(catalogPurchasePrice * qty, SaleLineCostSource.Catalog, true);
        return new SaleLineCostResult(0m, SaleLineCostSource.Unknown, qty > 0m);
    }

    /// <summary>То же по строке чека <c>GET pos/sales/{id}/</c>: allocations и cost_price читаются из самой строки.
    /// 2026-12-22 (приёмка Fable В-2): строка «штуки из пачки» (<c>sale_package</c>) — количество в штуках, а партии, cost_price и закупка каталога — за ПАЧКУ:
    /// запасные ветки считаются от количества в пачках (штуки / штук в пачке, как <see cref="NurMarketKassa.Models.Pos.PackSaleMath"/> в «Разборе товара»).
    /// cogs и unit_cost сервер даёт за штуку/строку — как есть. Штук в пачке не узнать — себестоимость неизвестна (как без права видеть закупку), а не «штуки × пачка».</summary>
    /// <param name="pieceOption">Поштучная упаковка товара из каталога (<c>PieceOption</c> плитки); по ней узнаётся, сколько штук в пачке строки.</param>
    /// <remarks>2026-12-22 (ответ бэкенда #0012a, сверено с кодом сервера; закрывает Н-18/Н-19): в строке <c>GET pos/sales/{id}/</c> полей sale_package/sale_package_id НЕТ;
    /// quantity — в ШТУКАХ, cost_price и unit_cost — за ШТУКУ, cogs = unit_cost × quantity; allocations[].qty — в ПАЧКАХ, allocations[].unit_cost — за ПАЧКУ (Σ qty × unit_cost = себестоимость строки).
    /// Поэтому: cost_price на штук в пачке НЕ делится (для цепочки в пачках он умножается на штук в пачке), партии — Σ qty × unit_cost; строка штук узнаётся по sale_package (pos/sale-items),
    /// а в pos/sales — по партиям (их сумма ≈ штуки / штук в пачке). Закупка каталога — за пачку: у неопознанной строки товара из пачки единица берётся по цене строки.</remarks>
    public static SaleLineCostResult Resolve(JsonElement line, decimal qty, decimal catalogPurchasePrice, NurMarketKassa.Models.Pos.ProductPackageOption? pieceOption = null)
    {
        var cogs = NumberOf(line, "cogs");
        var unitCost = NumberOf(line, "unit_cost");
        var allocations = ServerStock.ParseAllocations(line);
        var costPrice = CostPriceOf(line);
        if (!IsPieceLine(line, pieceOption, qty, out var perPack))
            return Resolve(allocations, qty, costPrice, CatalogPerLineUnit(line, catalogPurchasePrice, pieceOption), cogs, unitCost);
        if (perPack is > 0m and var per)
            return Resolve(allocations, qty, costPrice * per, catalogPurchasePrice, cogs, unitCost, chainQty: PacksOf(allocations, qty, per));
        // штук в пачке не узнать: cost_price (за штуку) — как есть; без него — полные партии (Σ qty × unit_cost = строка); закупку пачки не делим наугад — «неизвестно»
        if (costPrice is not > 0m && cogs is null && unitCost is null && allocations.Count > 0 && allocations.All(a => a.UnitCost is > 0))
            return new SaleLineCostResult(allocations.Sum(a => (decimal)a.Qty * (decimal)a.UnitCost!.Value), SaleLineCostSource.Allocations, false);
        return Resolve(null, qty, costPrice, 0m, cogs, unitCost);
    }

    /// <summary>2026-12-22 (#0012a): штуки строки в пачках для цепочки партий; сервер округляет списание до 0,001 пачки — разница с суммой партий в пределах округления берётся по партиям (не «остаток без партии»).</summary>
    private static decimal PacksOf(IReadOnlyList<SaleAllocation> allocations, decimal qty, decimal per)
    {
        var packs = qty / per;
        var allocated = allocations.Where(a => a.Qty > 0 && a.UnitCost is > 0).Sum(a => (decimal)a.Qty);
        return allocated > 0m && Math.Abs(allocated - packs) <= PackRounding ? allocated : packs;
    }

    /// <summary>Округление сервера при списании пачек одного чека (0,001) с запасом.</summary>
    private const decimal PackRounding = 0.0011m;

    /// <summary>2026-12-22 (#0012a): закупка каталога (за пачку) в единицах строки, которая не опознана как штуки: обычный товар — как есть; товар из пачки — по цене строки
    /// (≈ цена штуки — закупка / штук в пачке, ≈ цена пачки — как есть, иначе 0 = «неизвестно»). Цены в строке нет — как раньше.</summary>
    private static decimal CatalogPerLineUnit(JsonElement line, decimal catalogPurchasePrice, NurMarketKassa.Models.Pos.ProductPackageOption? pieceOption)
    {
        if (!(catalogPurchasePrice > 0m) || !NurMarketKassa.Models.Pos.PackStockText.Applies(pieceOption)
            || (NumberOf(line, "unit_price") ?? NumberOf(line, "price")) is not { } unitPrice)
            return catalogPurchasePrice;
        var per = NurMarketKassa.Models.Pos.PackSaleMath.PerPack(pieceOption);
        return NurMarketKassa.Models.Pos.PackSaleMath.PiecesOfLine(1, (double)unitPrice, 0, pieceOption!.PieceUnitPrice, per) switch
        {
            1 => catalogPurchasePrice / (decimal)per,
            { } p when Math.Abs(p - per) < 1e-9 => catalogPurchasePrice,
            _ => 0m,
        };
    }

    /// <summary>2026-12-22 (приёмка Fable Н-20; #0012a): строка чека — «штуки из пачки»? По <c>sale_package</c>/<c>sale_package_id</c> (pos/sale-items), а в GET pos/sales (этих полей нет) —
    /// по партиям: их сумма (в пачках) ≈ количество строки / штук в пачке, а не количеству. <paramref name="perPack"/> — штук в пачке строки; null — не узнать.</summary>
    public static bool IsPieceLine(JsonElement line, NurMarketKassa.Models.Pos.ProductPackageOption? pieceOption, decimal qty, out decimal? perPack)
    {
        perPack = null;
        // 2026-12-23 (выкатка сервера 24.12): карточка чека несёт sale_package у каждой строки — null значит «не штуки» (как в ReturnLinePack), гадать по партиям не нужно
        if (line.ValueKind == JsonValueKind.Object && line.TryGetProperty("sale_package", out var spNull) && spNull.ValueKind == JsonValueKind.Null
            && !line.TryGetProperty("sale_package_id", out _))
            return false;
        if (SalePackageOf(line) is { } pack)
        {
            perPack = PerPackOf(pack, pieceOption);
            // 2026-12-23: штук в пачке — units_per_pack строки карточки чека, если каталог не подсказал
            if (perPack is null && NumberOf(line, "units_per_pack") is > 1m and var fromCard)
                perPack = fromCard;
            return true;
        }
        if (!NurMarketKassa.Models.Pos.PackStockText.Applies(pieceOption) || qty <= 0m)
            return false;
        var per = (decimal)NurMarketKassa.Models.Pos.PackSaleMath.PerPack(pieceOption);
        var allocations = ServerStock.ParseAllocations(line);
        var allocated = allocations.Where(a => a.Qty > 0).Sum(a => (decimal)a.Qty);
        // 2026-12-22 (ревью Н-26): партии покрыли только часть строки (продажа в минус) — их сумма меньше и «штук / в пачке», и самих штук. Тогда штуки опознаём
        // по цене строки (≈ цена штуки) или по партиям (unit_cost партии ≈ cost_price × штук в пачке): иначе остаток считался «штуки − пачки» × cost_price (6 шт: 300 + 5,5 × 100 = 850 вместо 600).
        if (allocated > 0m && allocated < qty / per - PackRounding && allocated < qty - PackRounding && LooksLikePieces(line, allocations, pieceOption!, per))
        {
            perPack = per;
            return true;
        }
        if (allocated <= 0m || Math.Abs(allocated - qty / per) > PackRounding || Math.Abs(allocated - qty) <= PackRounding)
            return false;
        perPack = per;
        return true;
    }

    /// <summary>2026-12-22 (ревью Н-26): строка с частично покрытыми партиями — в штуках? Цена строки ≈ цена штуки (как <see cref="CatalogPerLineUnit"/>);
    /// цены нет или она неоднозначна — средняя закупка партий (за пачку) ≈ cost_price строки (за штуку) × штук в пачке, а не ≈ cost_price. Не узнать — false (как раньше).</summary>
    private static bool LooksLikePieces(JsonElement line, IReadOnlyList<SaleAllocation> allocations, NurMarketKassa.Models.Pos.ProductPackageOption pieceOption, decimal per)
    {
        if ((NumberOf(line, "unit_price") ?? NumberOf(line, "price")) is { } unitPrice
            && NurMarketKassa.Models.Pos.PackSaleMath.PiecesOfLine(1, (double)unitPrice, 0, pieceOption.PieceUnitPrice, (double)per) is { } pieces)
            return Math.Abs(pieces - 1) < 1e-9;
        var priced = allocations.Where(a => a.Qty > 0 && a.UnitCost is > 0).ToList();
        if (CostPriceOf(line) is not { } cp || cp <= 0m || priced.Count == 0)
            return false;
        var avgPack = priced.Sum(a => (decimal)a.Qty * (decimal)a.UnitCost!.Value) / priced.Sum(a => (decimal)a.Qty);
        return Math.Abs(avgPack - cp * per) <= cp * per * 0.25m && Math.Abs(avgPack - cp) > cp * 0.25m;
    }

    /// <summary>2026-12-22 (приёмка Fable Н-21): запасная себестоимость сводной строки товара (analytics/market, без cogs) — «количество × закупка карточки».
    /// Товар «поштучно из упаковки»: закупка карточки — за ПАЧКУ, а в каких единицах сервер отдал количество (штуки или пачки, или смесь) — не известно.
    /// Единица определяется по средней цене строки (<see cref="NurMarketKassa.Models.Pos.PackSaleMath.PiecesOfLine"/>): ≈ цена штуки — штуки (делим на штук в пачке),
    /// ≈ цена пачки — пачки; иначе null (себестоимость неизвестна, а не «штуки × пачка»). Обычный товар — количество × закупка, как было. Закупки нет — null.</summary>
    /// <param name="packPrice">Цена пачки (цена товара в каталоге); 0 — из цены штуки × штук в пачке.</param>
    public static decimal? CatalogQtyCost(double qty, decimal revenue, decimal purchasePerPack, NurMarketKassa.Models.Pos.ProductPackageOption? pieceOption, double packPrice)
    {
        if (!(purchasePerPack > 0m) || !double.IsFinite(qty))
            return null;
        if (!NurMarketKassa.Models.Pos.PackStockText.Applies(pieceOption) || qty == 0)
            return (decimal)qty * purchasePerPack;
        if (qty < 0)
            return null; // возврат без продаж: единицу по цене не узнать
        var per = NurMarketKassa.Models.Pos.PackSaleMath.PerPack(pieceOption);
        var pieces = NurMarketKassa.Models.Pos.PackSaleMath.PiecesOfLine(qty, (double)revenue / qty, packPrice, pieceOption!.PieceUnitPrice, per);
        return pieces is { } pc ? (decimal)pc * purchasePerPack / (decimal)per : null;
    }

    /// <summary>То же по карточке каталога (закупка — <paramref name="purchasePerPack"/>, упаковка и цена пачки — из <paramref name="card"/>); карточки нет — как обычный товар.</summary>
    public static decimal? CatalogQtyCost(double qty, decimal revenue, decimal purchasePerPack, NurMarketKassa.Models.Pos.CatalogProductTileVm? card) =>
        CatalogQtyCost(qty, revenue, purchasePerPack, card?.PieceOption, card is null ? 0 : LocalCartService.ParsePrice(card.PriceLine));

    /// <summary>2026-12-22: упаковка строки — <c>sale_package</c> (id строкой/числом или объект с id) либо <c>sale_package_id</c>; нет — null.</summary>
    private static JsonElement? SalePackageOf(JsonElement line)
    {
        if (line.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var name in new[] { "sale_package", "sale_package_id" })
        {
            if (line.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.Object
                && !(v.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(v.GetString())))
                return v;
        }
        return null;
    }

    /// <summary>2026-12-22: штук в пачке строки — из самого поля (<c>quantity_in_package</c> у объекта), иначе из каталога, если id упаковки совпал; не узнать — null.</summary>
    private static decimal? PerPackOf(JsonElement pack, NurMarketKassa.Models.Pos.ProductPackageOption? pieceOption)
    {
        string? id;
        if (pack.ValueKind == JsonValueKind.Object)
        {
            if (NumberOf(pack, "quantity_in_package") is > 0m and var own)
                return own;
            id = pack.TryGetProperty("id", out var idEl) && idEl.ValueKind is JsonValueKind.String or JsonValueKind.Number ? idEl.ToString() : null;
        }
        else
            id = pack.ToString();
        if (pieceOption is null || string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(pieceOption.Id)
            || !string.Equals(id.Trim(), pieceOption.Id.Trim(), StringComparison.OrdinalIgnoreCase))
            return null;
        var per = NurMarketKassa.Models.Pos.PackSaleMath.PerPack(pieceOption);
        return per > 1 && double.IsFinite(per) ? (decimal)per : null;
    }

    /// <summary><c>cost_price</c> строки (число или строка); нет поля — null.</summary>
    public static decimal? CostPriceOf(JsonElement line) => NumberOf(line, "cost_price");

    /// <summary>Число из поля строки (число или строка); нет поля, JSON null или не число — null («неизвестно»).</summary>
    public static decimal? NumberOf(JsonElement line, string name)
    {
        if (line.ValueKind != JsonValueKind.Object || !line.TryGetProperty(name, out var v))
            return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d))
            return d;
        return v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var s) ? s : null;
    }
}
