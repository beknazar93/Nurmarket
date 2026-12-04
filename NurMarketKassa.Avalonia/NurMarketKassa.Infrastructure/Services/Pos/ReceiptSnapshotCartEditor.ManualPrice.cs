using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NurMarketKassa.Interfaces;

namespace NurMarketKassa.Services;

/// <summary>2026-12-03 (задача «правка цены на кассе по праву сотрудника»): кассир меняет цену товара ТОЛЬКО в этом чеке (цена на складе не меняется).
/// Строка получает метку <see cref="ManualPriceField"/>: цену не перетирает сверка с каталогом, на сервер она уходит как намеренная (price_override),
/// цены клиента и «опт по количеству» к ней не применяются. Вернули цену товара — метка снимается, строка снова обычная.</summary>
public static partial class ReceiptSnapshotCartEditor
{
    /// <summary>Метка строки: цену ввёл кассир.</summary>
    public const string ManualPriceField = "manual_price";

    /// <summary>Цена строки до ручной правки (для подписи «было X» и возврата). Только для кассы.</summary>
    public const string ManualPriceWasField = "manual_price_was";

    public static bool IsManualPriceLine(JsonElement it) =>
        it.ValueKind == JsonValueKind.Object && it.TryGetProperty(ManualPriceField, out var m) && m.ValueKind == JsonValueKind.True;

    /// <summary>Цена товара до ручной правки; null — строка не менялась.</summary>
    public static double? ManualPriceWas(JsonElement it) =>
        IsManualPriceLine(it) && it.TryGetProperty(ManualPriceWasField, out var v) && JsonNumericReader.TryToDouble(v, out var was) && was > 0 ? was : null;

    /// <summary>Можно ли менять цену строки: обычный товар. «Доп. услуга», упаковки, поштучно из пачки, размер/цвет и строки «по сумме» — нет:
    /// их цену ставит сервер или сумма уже напечатана на этикетке.</summary>
    public static bool CanSetManualPrice(JsonElement it) =>
        !CartDisplayHelper.IsCustomLine(it) && !string.IsNullOrEmpty(CartDisplayHelper.TryProductId(it))
        && ProductSaleUnits.LineKey(it) is null
        && string.IsNullOrWhiteSpace(CartDisplayHelper.SalePackageId(it)) && string.IsNullOrWhiteSpace(CartDisplayHelper.ServerVariantId(it))
        && !(it.TryGetProperty(PieceSaleField, out var piece) && piece.ValueKind == JsonValueKind.True)
        && !(it.TryGetProperty(LabelAmountField, out var label) && label.ValueKind != JsonValueKind.Null)
        && WeighedAmount.Of(it) is null;

    /// <summary>Строка чека по id, если её цену можно менять сейчас (чек кассы, обычный товар, без акции NurCRM).</summary>
    public static JsonElement? ManualPriceLine(ICartService cart, string? itemId)
    {
        if (!cart.HasCart || string.IsNullOrEmpty(itemId) || (!cart.IsLocalOffline && !cart.IsStaging) || LineHasPromotion(cart, itemId))
            return null;
        foreach (var it in CartDisplayHelper.EnumerateItems(cart.Root))
            if (string.Equals(CartDisplayHelper.TryItemId(it), itemId, StringComparison.Ordinal))
                return CanSetManualPrice(it) ? it : null;
        return null;
    }

    /// <param name="LineBefore">Строка до правки (JSON) — для отмены, если кассир не подтвердил продажу в убыток.</param>
    public sealed record ManualPriceChange(string ItemId, string ProductId, string Name, double OldPrice, double NewPrice, double Quantity, string LineBefore);

    /// <summary>Поставить строке цену кассира. null — строку менять нельзя, цена не годится или не изменилась.</summary>
    public static ManualPriceChange? SetLineManualPrice(ICartService cart, string itemId, decimal price)
    {
        if (price <= 0m || ServerPriceLimits.LineUnitPriceExceeds((double)price) || ManualPriceLine(cart, itemId) is not { } element)
            return null;
        var productId = CartDisplayHelper.TryProductId(element) ?? "";
        var name = CartDisplayHelper.ItemName(element);
        var quantity = CartDisplayHelper.LineQuantity(element);

        EnsureCart(cart);
        var root = ParseRoot(cart);
        var items = root["items"] as JsonArray ?? new JsonArray();
        RepairMissingProductIds(items);
        root["items"] = items;
        var line = FindLineByItemId(items, itemId);
        if (line == null)
            return null;

        var current = JsonNumericReader.ToDouble(line["unit_price"]);
        var next = (double)price;
        if (Math.Abs(current - next) < 0.005)
            return null;
        var before = line.ToJsonString();
        var wholesale = line["is_wholesale"] is JsonValue w && w.TryGetValue<bool>(out var was) && was;
        var original = line[ManualPriceWasField] is { } stored ? JsonNumericReader.ToDouble(stored)
            : wholesale && line["retail_price"] is { } retail ? JsonNumericReader.ToDouble(retail) : current;

        // цена кассира главнее опта, уровня клиента и ступени «от N шт» — их метки со строки снимаются
        line.Remove("is_wholesale");
        line.Remove("retail_price");
        line.Remove(PriceLevelField);
        line.Remove(VolumeMinField);
        if (Math.Abs(next - original) < 0.005)
        {
            line.Remove(ManualPriceField);
            line.Remove(ManualPriceWasField);
        }
        else
        {
            line[ManualPriceField] = true;
            line[ManualPriceWasField] = original;
        }
        line["unit_price"] = next;
        ClampLineDiscountToGross(line);
        RecalcLine(line);
        RecalcCartTotals(root);
        ApplyRoot(cart, root);
        return new ManualPriceChange(itemId, productId, name, current, next, quantity, before);
    }

    /// <summary>Отмена правки цены: строка возвращается в прежний вид.</summary>
    public static void UndoManualPrice(ICartService cart, ManualPriceChange change)
    {
        EnsureCart(cart);
        var root = ParseRoot(cart);
        if (root["items"] is not JsonArray items || FindLineByItemId(items, change.ItemId) is not { } line || JsonNode.Parse(change.LineBefore) is not JsonObject before)
            return;
        items[items.IndexOf(line)] = before;
        RecalcCartTotals(root);
        ApplyRoot(cart, root);
    }

    /// <summary>Подпись под строкой: «цена изменена, было 120».</summary>
    public static string ManualPriceNote(double was)
    {
        var w = was.ToString("0.##", CultureInfo.CurrentCulture);
        return Tr.T($"цена изменена, было {w}", $"баасы өзгөртүлдү, {w} болчу", $"price changed, was {w}", $"fiyat değişti, önceki {w}", $"narx o'zgartirildi, avval {w}");
    }
}
