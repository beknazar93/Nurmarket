using System.Text.Json;

namespace NurMarketKassa.Services.GlobalProducts;

/// <summary>2026-12-04 (задача 1.18.2: «единица и категория подставляются из общей базы товаров, если сервер их отдаёт»; раньше из ответа брали только название,
/// и выбранные у такой строки единица и категория терялись при создании товара). Сейчас сервер отвечает {id, name, barcode}; категория есть у части кодов
/// встроенного справочника, единицу сервер пока не отдаёт — читаем, если появится.</summary>
public static class GlobalProductFields
{
    /// <summary>Категория из ответа общей базы: строка или объект с «name». Пусто — null.</summary>
    public static string? Category(JsonElement product) => Text(product, "category") ?? Text(product, "category_name");

    /// <summary>Единица из ответа общей базы — только известная кассе (UnitCatalog); незнакомую не подставляем, остаётся «шт».</summary>
    public static string? Unit(JsonElement product) =>
        UnitCatalog.Normalize(Text(product, "unit") ?? Text(product, "unit_name") ?? Text(product, "unit_display"));

    /// <summary>Категория и единица общей базы — в новую строку приёмки или массового добавления (то, что уже вписано в строке, не перетираем).</summary>
    public static void ApplyTo(NurMarketKassa.Models.ReceivingLineVm line, JsonElement product)
    {
        if (Unit(product) is { } unit && line.Unit == "шт")
            line.Unit = unit;
        if (Category(product) is { } category && string.IsNullOrWhiteSpace(line.CategoryName))
            line.CategoryName = category;
    }

    private static string? Text(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v))
            return null;
        var text = v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Object when v.TryGetProperty("name", out var inner) && inner.ValueKind == JsonValueKind.String => inner.GetString(),
            _ => null,
        };
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }
}
