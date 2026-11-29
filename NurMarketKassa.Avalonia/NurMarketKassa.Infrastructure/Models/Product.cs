using System.Text.Json.Serialization;

namespace NurMarketKassa.Models;

// 2026-11-28: убраны атрибуты linq2db [Table]/[Column]/[PrimaryKey] вместе с пакетами linq2db и linq2db.PostgreSQL
// («да» владельца на замену библиотек, аудит 05.11.2026 п. 22.5): их никто не читал (нет DataConnection/MappingSchema,
// на JSON они не влияют), а пакеты с Npgsql добавляли ≈15 МБ к установке на каждой платформе.
/// <summary>Товар (модель в памяти: <c>LocalProductRepository.ToProduct</c>, аналитика).</summary>
public sealed class Product
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string? Barcode { get; set; }

    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    public decimal Price { get; set; }

    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    public double? Quantity { get; set; }

    /// <summary>true — весовые (кг), false — штучные.</summary>
    public bool IsWeight { get; set; }

    public string? ImageUrl { get; set; }

    public string? Category { get; set; }

    public string? Brand { get; set; }

    public string? Unit { get; set; }

    public bool IsFavorite { get; set; }
}
