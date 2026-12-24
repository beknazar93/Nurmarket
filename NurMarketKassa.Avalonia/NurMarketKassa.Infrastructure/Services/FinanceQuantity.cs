using System.Globalization;

namespace NurMarketKassa.Services;

/// <summary>2026-12-21 (аудит, Б5): количество проданного товара в «Финансах» хранится дробным. Раньше оно округлялось до целого (<c>(int)</c>), и весовой товар
/// по 0,4 кг превращался в 0 шт: «Топ товаров» и «лучший товар дня» не видели его продаж.</summary>
public static class FinanceQuantity
{
    /// <summary>Количество из ответа сервера (double) → decimal с точностью до грамма (3 знака), без потери дробной части.</summary>
    public static decimal FromServer(double quantity) =>
        double.IsFinite(quantity) && Math.Abs(quantity) < 1e15 ? Math.Round((decimal)quantity, 3, MidpointRounding.AwayFromZero) : 0m;

    /// <summary>Подпись количества: целые без дроби («5»), дробные до трёх знаков («0,4»).</summary>
    public static string Text(decimal quantity) => quantity.ToString("0.###", CultureInfo.CurrentCulture);
}
