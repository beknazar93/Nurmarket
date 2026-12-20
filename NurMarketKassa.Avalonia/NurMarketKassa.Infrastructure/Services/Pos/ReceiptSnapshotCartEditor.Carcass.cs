using System.Text.Json;
using System.Text.Json.Nodes;
using NurMarketKassa.Interfaces;

namespace NurMarketKassa.Services;

/// <summary>2026-12-19 (ответ Умара 18–19.12, модуль «Учёт мяса по тушам»): кассир выбрал тушу для строки чека — в строке лежит <see cref="CarcassIdField"/> (уходит в pos/checkout как carcass_id)
/// и <see cref="CarcassNumberField"/> (только для показа на кнопке строки). Нет метки — тушу выбирает сервер (FIFO), поле в запрос не попадает. Цену и сумму строки метка не меняет.</summary>
public static partial class ReceiptSnapshotCartEditor
{
    public const string CarcassIdField = "carcass_id";
    public const string CarcassNumberField = "carcass_number";

    /// <summary>Выбранная тушу строки; null — не выбрана (по FIFO).</summary>
    public static string? CarcassIdOf(JsonElement it) => TextField(it, CarcassIdField);

    /// <summary>Номер выбранной туши для показа; null — нет.</summary>
    public static string? CarcassNumberOf(JsonElement it) => TextField(it, CarcassNumberField);

    private static string? TextField(JsonElement it, string name) =>
        it.ValueKind == JsonValueKind.Object && it.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim()
            : null;

    /// <summary>Выбрать тушу для строки (id и номер для показа) или вернуть «Авто (FIFO)» (<paramref name="carcassId"/> = null). false — строки нет или ничего не изменилось.</summary>
    public static bool SetLineCarcass(ICartService cart, string itemId, string? carcassId, string? number)
    {
        EnsureCart(cart);
        var root = ParseRoot(cart);
        var items = root["items"] as JsonArray ?? new JsonArray();
        RepairMissingProductIds(items);
        root["items"] = items;
        var line = FindLineByItemId(items, itemId);
        if (line == null)
            return false;

        var wasId = line[CarcassIdField] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        var nextId = string.IsNullOrWhiteSpace(carcassId) ? null : carcassId.Trim();
        if (string.Equals(wasId, nextId, StringComparison.Ordinal))
            return false;
        if (nextId is null)
        {
            line.Remove(CarcassIdField);
            line.Remove(CarcassNumberField);
        }
        else
        {
            line[CarcassIdField] = nextId;
            if (string.IsNullOrWhiteSpace(number))
                line.Remove(CarcassNumberField);
            else
                line[CarcassNumberField] = number.Trim();
        }
        ApplyRoot(cart, root);
        return true;
    }
}
