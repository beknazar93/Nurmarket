#nullable enable
using System.Text.Json;
using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Services;

/// <summary>2026-11-27 (просьба владельца, «видишь чек у Умага»): штрихкод товара в строке позиции чека.
/// Умаг печатает «Название [штрихкод]» и ниже «160.00 x 2 кг … 320.00с». У нас — опция «Печатать штрихкод товара в чеке»
/// (<see cref="UserPreferences.ReceiptItemBarcode"/>, по умолчанию выключена — чеки действующих клиентов не меняются) и выбор места:
/// в скобках после названия (как у Умага) или отдельной строкой под названием. Строка суммы («кол-во x цена … сумма») не трогается.
/// Нет штрихкода (весовой без кода, пустой, запасной код вместо штрихкода) — скобки не печатаются.</summary>
public static class ReceiptItemBarcode
{
    public static bool Enabled => UserPreferences.Instance.ReceiptItemBarcode;

    /// <summary>Штрихкод — отдельной строкой под названием (иначе в скобках после названия).</summary>
    public static bool OwnLine => UserPreferences.Instance.ReceiptItemBarcodeOwnLine;

    /// <summary>Штрихкод строки чека/корзины: сначала поле самой строки (barcode, product.barcode…), иначе — из каталога по id товара. Опция выключена — null.</summary>
    internal static string? ForLine(JsonElement line)
    {
        if (!Enabled)
            return null;
        if (CartDisplayHelper.TryBarcode(line) is { } direct && Clean(direct) is { } code)
            return code;
        return ForProductId(CartDisplayHelper.TryProductId(line));
    }

    /// <summary>Основной штрихкод товара из каталога кассы; у товара с несколькими — основной, нет основного — первый дополнительный. Опция выключена или товара нет — null.</summary>
    public static string? ForProductId(string? productId)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(productId))
            return null;
        CatalogProductTileVm? tile = null;
        try
        {
            tile = CatalogCacheService.FindProductById(productId);
        }
        catch (InvalidOperationException)
        {
            // каталог как раз перезагружается — чек печатается без штрихкода, а не падает
        }
        return FromTile(tile);
    }

    internal static string? FromTile(CatalogProductTileVm? tile)
    {
        if (tile is null)
            return null;
        var primary = Clean(tile.Barcode);
        // «Запасной» код (ProductCatalogMapper кладёт в пустой штрихкод артикул/код) — не штрихкод: EAN/UPC из 8–14 цифр оставляем всегда.
        var isFallback = primary is not null
            && !(primary.Length is >= 8 and <= 14 && primary.All(char.IsAsciiDigit))
            && (string.Equals(primary, tile.Article?.Trim(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(primary, tile.ProductCode?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (primary is not null && !isFallback)
            return primary;
        var alt = tile.AlternateBarcodesRaw?.Split(new[] { '\n', '\r', ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return alt is { Length: > 0 } ? Clean(alt[0]) : null;
    }

    private static string? Clean(string? code)
    {
        var t = (code ?? "").Trim().Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal);
        return t.Length == 0 ? null : t;
    }

    /// <summary>Строки названия позиции с штрихкодом. Опция выключена или штрихкода нет — ровно <paramref name="wrap"/>(название), как раньше.
    /// В скобках: «Название [код]» переносится по пробелам, код целиком не режется (скобки с кодом — одно «слово»). Отдельной строкой — «[код]» под названием;
    /// код длиннее ленты (редкость) режется по ширине, колонка суммы ниже не страдает: сумма печатается своей строкой.</summary>
    internal static IEnumerable<string> NameLines(string name, string? barcode, int width, Func<string, int, IEnumerable<string>> wrap)
    {
        var code = Enabled ? Clean(barcode) : null;
        if (code is null)
        {
            foreach (var part in wrap(name, width))
                yield return part;
            yield break;
        }

        var tag = "[" + code + "]";
        var title = (name ?? "").Trim();
        if (OwnLine || tag.Length > width)
        {
            foreach (var part in wrap(title, width))
                yield return part;
            for (var i = 0; i < tag.Length; i += width)
                yield return tag.Substring(i, Math.Min(width, tag.Length - i));
            yield break;
        }

        foreach (var part in wrap(title.Length == 0 ? tag : title + " " + tag, width))
            yield return part;
    }
}
