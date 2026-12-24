using System.Globalization;
using System.Text.Json;
using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Services;

/// <summary>2026-12-22 (аудит Д-1): в чём продана строка чека при возврате — штуками из упаковки или целыми пачками. Остаток товара «поштучно из упаковки» хранится в ПАЧКАХ,
/// а в GET pos/sales/{id}/ у строки нет sale_package / sale_package_id (ответ бэкенда #0012a): раньше возврат 3 шт из пачки 12 поднимал остаток на +3 пачки вместо +0,25.
/// Порядок: (1) поле упаковки в самой строке (pos/checkout/, pos/sale-items/ — если когда-то придёт); (2) запись кассы о проданном чеке (SaleReturnLedger.PackLines);
/// (3) цена строки ≈ цене штуки / пачки; не понять — считаем штуками: заниженный остаток поправит сверка с сервером, а завышенный держался бы до ленты изменений.</summary>
public static class ReturnLinePack
{
    /// <summary>Строки товаров «поштучно из упаковки» из JSON корзины проданного чека: штуки (sale_package_id / piece_sale) и целые пачки тех же товаров. Остальные товары не пишутся.</summary>
    public static List<SaleLedgerPackLine> FromCart(string? cartJson)
    {
        var result = new List<SaleLedgerPackLine>();
        if (string.IsNullOrWhiteSpace(cartJson))
            return result;
        try
        {
            using var doc = JsonDocument.Parse(cartJson);
            var all = new List<SaleLedgerPackLine>();
            var withPieces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in CartDisplayHelper.EnumerateItems(doc.RootElement))
            {
                if (CartDisplayHelper.TryProductId(line) is not { Length: > 0 } productId || ProductSaleUnits.LineKey(line) is not null)
                    continue;
                var packageId = CartDisplayHelper.SalePackageId(line);
                var piece = !string.IsNullOrWhiteSpace(packageId)
                            || line.TryGetProperty(ReceiptSnapshotCartEditor.PieceSaleField, out var ps) && ps.ValueKind == JsonValueKind.True;
                var perPack = 0.0;
                if (line.TryGetProperty(ReceiptSnapshotCartEditor.PackUnitsField, out var pu) && pu.ValueKind == JsonValueKind.Number && pu.TryGetDouble(out var own) && own > 1)
                    perPack = own;
                else if (CatalogCacheService.FindProductById(productId)?.PieceOption is { } option && PackStockText.Applies(option))
                    perPack = option.QuantityInPackage;
                if (piece)
                    withPieces.Add(productId);
                all.Add(new SaleLedgerPackLine
                {
                    ProductId = productId.Trim(),
                    Piece = piece,
                    PackageId = string.IsNullOrWhiteSpace(packageId) ? null : packageId.Trim(),
                    PerPack = perPack,
                    UnitPrice = (decimal)Math.Round(CartDisplayHelper.UnitPrice(line), 4),
                    Quantity = CartDisplayHelper.LineQuantity(line),
                });
            }
            result.AddRange(all.Where(l => withPieces.Contains(l.ProductId)));
        }
        catch (JsonException)
        {
            // битый чек — без записи, возврат решит по цене
        }
        return result;
    }

    /// <summary>Сколько единиц остатка каталога (пачек) в одной единице строки продажи сервера: 1 — пачка/обычный товар, 1/12 — штука из пачки 12.</summary>
    public static double StockUnitsPerQty(JsonElement saleLine, CatalogProductTileVm? tile, SaleLedgerEntry? ledger)
    {
        var qty = CartDisplayHelper.LineQuantity(saleLine);
        if (!(qty > 0) || !double.IsFinite(qty))
            return 1.0;
        // единица продажи (sale_unit) — прежний общий пересчёт (кол-во × factor)
        if (ProductSaleUnits.LineKey(saleLine) is not null)
            return CartDisplayHelper.LineQuantityInStockUnits(saleLine, tile) / qty;
        return IsPieceLine(saleLine, tile, ledger, out var perPack) && perPack > 1 ? 1.0 / perPack : 1.0;
    }

    /// <summary>Строка продажи сервера — штуки из упаковки (<paramref name="perPack"/> — штук в упаковке). Обычный товар (без поштучной продажи) — false.</summary>
    public static bool IsPieceLine(JsonElement saleLine, CatalogProductTileVm? tile, SaleLedgerEntry? ledger, out double perPack)
    {
        perPack = tile?.PieceOption is { } option && PackStockText.Applies(option) ? option.QuantityInPackage : 0;
        var productId = CartDisplayHelper.TryProductId(saleLine);

        // (1) поле упаковки в строке. "sale_package" (ответ pos/checkout/) — id упаковки штук или null (не штуки). "sale_package_id" — у pos/sale-items/ и в чеке кассы это штуки,
        // а в ответе pos/checkout/ так помечены ЦЕЛЫЕ пачки (рядом packs_qty / units_per_pack) — их не путаем.
        if (saleLine.ValueKind == JsonValueKind.Object)
        {
            var wholePacks = saleLine.TryGetProperty("packs_qty", out _) || saleLine.TryGetProperty("units_per_pack", out _);
            foreach (var name in new[] { QuickCheckoutBody.SalePackageField, "sale_package_id" })
            {
                if (!saleLine.TryGetProperty(name, out var v))
                    continue;
                if (v.ValueKind == JsonValueKind.Null && name == QuickCheckoutBody.SalePackageField)
                    return false; // поле есть и пустое — строка не штуками
                var hasId = v.ValueKind is JsonValueKind.Number or JsonValueKind.Object
                            || v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString());
                if (!hasId)
                    continue;
                if (name == "sale_package_id" && wholePacks)
                    return false;
                if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("quantity_in_package", out var qip) && TryNumber(qip) is > 1 and var fromField)
                    perPack = fromField;
                // 2026-12-23 (выкатка сервера 24.12): карточка чека GET pos/sales/{id}/ несёт у строки штук sale_package и units_per_pack — штук в пачке прямо с сервера
                else if (name == QuickCheckoutBody.SalePackageField && saleLine.TryGetProperty("units_per_pack", out var upp) && TryNumber(upp) is > 1 and var fromCard)
                    perPack = fromCard;
                if (!(perPack > 1) && LedgerPerPack(ledger, productId) is > 1 and var fromLedger)
                    perPack = fromLedger;
                return perPack > 1;
            }
        }

        // (2) запись кассы о проданном чеке
        var unitPrice = (decimal)Math.Round(CartDisplayHelper.UnitPrice(saleLine), 4);
        if (ledger?.PackLines is { Count: > 0 } packLines && !string.IsNullOrWhiteSpace(productId))
        {
            var mine = packLines.Where(l => string.Equals(l.ProductId, productId.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (mine.Count > 0)
            {
                // ближайшая по цене строка (пачка и штуки одного товара — разные строки и у сервера, их цены различаются)
                var best = mine.Count == 1 || mine.All(l => l.Piece == mine[0].Piece)
                    ? mine[0]
                    : mine.OrderBy(l => Math.Abs(l.UnitPrice - unitPrice)).First();
                if (!best.Piece)
                    return false;
                if (!(perPack > 1) && best.PerPack > 1)
                    perPack = best.PerPack;
                return perPack > 1;
            }
        }

        // (3) по цене строки: у товара должна быть поштучная продажа из упаковки
        if (!(perPack > 1) || tile is null)
            return false;
        var packPrice = LocalCartService.ParsePrice(tile.PriceLine);
        var pieces = PackSaleMath.PiecesOfLine(1, (double)unitPrice, packPrice, tile.PieceOption!.PieceUnitPrice, perPack);
        // 1 → штука; perPack → пачка; null (цены близки / нет цены) → штуки: заниженный остаток сверка с сервером поднимет, завышенный — нет
        return pieces is not { } pc || Math.Abs(pc - 1) < 1e-9;
    }

    private static double? LedgerPerPack(SaleLedgerEntry? ledger, string? productId) =>
        ledger?.PackLines.FirstOrDefault(l => l.Piece && l.PerPack > 1 && string.Equals(l.ProductId, productId?.Trim(), StringComparison.OrdinalIgnoreCase))?.PerPack;

    private static double? TryNumber(JsonElement v) =>
        v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d
        : v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var s) ? s
        : null;
}
