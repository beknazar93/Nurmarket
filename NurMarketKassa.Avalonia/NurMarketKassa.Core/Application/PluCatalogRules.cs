using System.Globalization;
using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Core.Application;

/// <summary>
/// 2026-11-28 (владелец: «доп. функция в Маркетплейс — в каталоге с весовыми товарами отображать PLU весовых товаров»; кассир не знает PLU и название весового
/// товара, смотрит по фото и набирает PLU на весах): чистые правила модуля «PLU весовых товаров в каталоге» — без интерфейса и без настроек.
/// Включён модуль или нет, решает вызывающий (Infrastructure: PluCatalogFeature); здесь только «у какого товара есть что показать», текст бейджа и разбор запроса поиска.
/// «Весовой с PLU» — то же правило, что в окне весов (ScalesPluWindow): товар в кг (или явно помечен) и PLU больше нуля.
/// </summary>
public static class PluCatalogRules
{
    /// <summary>Самое длинное число, которое поиск считает PLU: штрихкоды (8+ цифр) и длинные артикулы так не разбираются — сканирование не меняется.</summary>
    public const int MaxQueryDigits = 5;

    /// <summary>У товара есть PLU для показа: он весовой и PLU задан (больше нуля). Штучный товар или товар без PLU — нет.</summary>
    public static bool HasPlu(CatalogProductTileVm? product) => product is { IsWeighted: true, Plu: > 0 };

    /// <summary>Подпись бейджа: «PLU 12». У товара без PLU или невесового — пусто.</summary>
    public static string BadgeText(CatalogProductTileVm? product) =>
        HasPlu(product) ? Format(product!.Plu!.Value) : "";

    /// <summary>«PLU 12» для заданного номера.</summary>
    public static string Format(int plu) => "PLU " + plu.ToString(CultureInfo.InvariantCulture);

    /// <summary>Запрос поиска как номер PLU: только цифры, не больше <see cref="MaxQueryDigits"/>, значение больше нуля («12» → 12, «012» → 12, «05» → 5).
    /// Не число (название, штрихкод из 8+ цифр, артикул с буквами или дефисом) — null: поиск идёт как обычно.</summary>
    public static int? ParseQuery(string? query)
    {
        var text = (query ?? "").Trim();
        if (text.Length == 0 || text.Length > MaxQueryDigits)
            return null;
        foreach (var ch in text)
            if (!char.IsAsciiDigit(ch))
                return null;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;
    }

    /// <summary>Товар — весовой с ровно этим PLU (точное совпадение, а не «содержит»).</summary>
    public static bool MatchesExact(CatalogProductTileVm product, int plu) => HasPlu(product) && product.Plu == plu;
}
