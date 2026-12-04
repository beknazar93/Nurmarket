using NurMarketKassa.Core.Application;
using NurMarketKassa.Core.Domain;
using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Services;

/// <summary>2026-12-03 (задача «проверка цены без чека», отзыв клиента: покупатель спрашивает «сколько стоит?», а кассир пробивал товар в чек и удалял):
/// что показать по товару — цена, за какую единицу, опт, упаковки, остаток, скидка из карточки, весовая этикетка. Только чтение: чек не трогается.</summary>
public static class PriceCheck
{
    /// <summary>Title — название; Price — цена крупно; PerUnit — «за 1 кг»; Notes — мелкие строки под ценой.</summary>
    public sealed record Card(string Title, string Price, string PerUnit, IReadOnlyList<string> Notes);

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    /// <summary>Похоже на код со сканера (только цифры, от 4) — название по нему не ищем «примерно».</summary>
    public static bool LooksLikeCode(string code) => code.Length >= 4 && code.All(char.IsAsciiDigit);

    /// <summary>Товары по названию / части кода — как поиск кассы.</summary>
    public static IReadOnlyList<CatalogProductTileVm> ByName(IEnumerable<CatalogProductTileVm> catalog, string text, int max = 6) =>
        string.IsNullOrWhiteSpace(text) ? [] : SearchMatch.Products(catalog, text).Take(max).ToList();

    /// <summary>Штрихкод упаковки (sale_units): товар и единица. null — не упаковка или товара нет в каталоге кассы.</summary>
    public static (CatalogProductTileVm Product, ProductSaleUnits.Unit Unit)? FindPack(IEnumerable<CatalogProductTileVm> catalog, string code)
    {
        if (ProductSaleUnits.FindByBarcode(code) is not { } hit)
            return null;
        var product = catalog.FirstOrDefault(p => string.Equals(p.Id, hit.ProductId, StringComparison.OrdinalIgnoreCase));
        return product is null ? null : (product, hit.Unit);
    }

    /// <summary>Цена единицы продажи (как в чеке): своя, а без неё — цена товара × множитель.</summary>
    private static decimal UnitPrice(CatalogProductTileVm product, ProductSaleUnits.Unit unit) =>
        unit.Price is > 0m ? unit.Price.Value : QuantityRules.RoundMoney(Base(product) * unit.Factor);

    private static decimal Base(CatalogProductTileVm product) => QuantityRules.ToMoneyDecimal(LocalCartService.ParsePrice(product.PriceLine));

    public static Card ForPack(CatalogProductTileVm product, ProductSaleUnits.Unit unit)
    {
        var notes = new List<string>();
        if (unit.WholesalePrice is > 0m)
            notes.Add(Wholesale(unit.WholesalePrice.Value));
        notes.Add(T($"Поштучно: {MoneyText.Som(Base(product))} {Per(product)}", $"Даанасы: {MoneyText.Som(Base(product))} {Per(product)}",
            $"Single: {MoneyText.Som(Base(product))} {Per(product)}", $"Tekil: {MoneyText.Som(Base(product))} {Per(product)}", $"Donalab: {MoneyText.Som(Base(product))} {Per(product)}"));
        notes.Add(Stock(product));
        return new Card($"{product.Title} · {unit.Label(product.Unit)}", MoneyText.Som(UnitPrice(product, unit)),
            T("за упаковку", "таңгагы үчүн", "per pack", "paket fiyatı", "qadoq narxi"), notes);
    }

    /// <summary>Карточка товара; <paramref name="code"/> — то, что отсканировали (доп. штрихкод, весовая этикетка, штрихкод размера).</summary>
    public static Card For(CatalogProductTileVm product, ProductCodeLookup.Hit? hit = null, string? code = null)
    {
        var title = product.Title;
        var price = Base(product);
        var notes = new List<string>();
        var scanned = ProductCodeLookup.Normalize(code);

        if (hit?.Variant is { } size)
        {
            var name = string.Join(", ", new[] { size.Size, size.Color }.Where(x => !string.IsNullOrWhiteSpace(x)));
            if (name.Length > 0)
                title += " · " + name;
            if (size.Price is > 0)
                price = QuantityRules.ToMoneyDecimal(size.Price.Value);
            var left = MoneyText.Qty(size.Quantity);
            notes.Add(T($"Остаток этого размера: {left}", $"Бул өлчөмдүн калдыгы: {left}", $"Stock of this size: {left}", $"Bu bedenin stoku: {left}", $"Shu o'lchamning qoldig'i: {left}"));
        }

        var extra = scanned.Length == 0 ? null : product.AlternateBarcodeVariants?.FirstOrDefault(v => string.Equals(v.Barcode?.Trim(), scanned, StringComparison.OrdinalIgnoreCase));
        if (extra is not null && PackScanRules.Find(product, scanned, out var inBox) is not null)
        {
            var sum = MoneyText.Som(QuantityRules.RoundMoney(price * (decimal)inBox));
            var label = PackScanRules.Label(extra, inBox);
            notes.Add($"{label}: {sum}");
        }
        else if (!string.IsNullOrWhiteSpace(extra?.Name))
            title += " " + extra!.Name!.Trim();

        if (hit?.Kind == ProductCodeLookup.HitKind.WeightLabel && WeightBarcodeParser.TryParse(scanned, out var label2) && price > 0)
        {
            var kg = label2.ResolveWeightKg((double)price);
            var sum = label2.Kind == WeightBarcodeValueKind.Amount
                ? QuantityRules.ToMoneyDecimal(label2.Value)
                : QuantityRules.RoundMoney(price * (decimal)kg);
            var weight = MoneyText.Weight(kg);
            notes.Add(T($"На этикетке весов: {weight} кг — {MoneyText.Som(sum)}", $"Тараза этикеткасында: {weight} кг — {MoneyText.Som(sum)}",
                $"On the scale label: {weight} kg — {MoneyText.Som(sum)}", $"Terazi etiketinde: {weight} kg — {MoneyText.Som(sum)}", $"Tarozi yorlig'ida: {weight} kg — {MoneyText.Som(sum)}"));
        }

        if (product.WholesalePrice > 0)
            notes.Add(Wholesale(QuantityRules.ToMoneyDecimal(product.WholesalePrice)));
        foreach (var unit in ProductSaleUnits.For(product.Id).Where(u => u.Factor > 0m).Take(4))
            notes.Add($"{unit.Label(product.Unit)}: {MoneyText.Som(UnitPrice(product, unit))}");
        if (product.HasDiscount)
        {
            var percent = MoneyText.Weight(product.DiscountPercent, "0.##");
            notes.Add(T($"В карточке товара отмечена скидка {percent} %", $"Товардын карточкасында {percent} % арзандатуу белгиленген", $"The product card has a {percent} % discount",
                $"Ürün kartında % {percent} indirim var", $"Tovar kartochkasida {percent} % chegirma belgilangan"));
        }

        if (hit?.Variant is null)
            notes.Add(Stock(product));
        var barcode = string.IsNullOrWhiteSpace(product.Barcode) ? "" : product.Barcode!.Trim();
        if (barcode.Length > 0)
            notes.Add(T($"Штрихкод: {barcode}", $"Штрихкод: {barcode}", $"Barcode: {barcode}", $"Barkod: {barcode}", $"Shtrix-kod: {barcode}"));

        return new Card(title, MoneyText.Som(price), Per(product), notes);
    }

    private static string Per(CatalogProductTileVm product)
    {
        var unit = product.MustWeigh && string.IsNullOrWhiteSpace(product.Unit) ? T("кг", "кг", "kg", "kg", "kg")
            : string.IsNullOrWhiteSpace(product.Unit) ? T("шт", "даана", "pc", "adet", "dona") : product.Unit!.Trim();
        return T($"за 1 {unit}", $"1 {unit} үчүн", $"per 1 {unit}", $"1 {unit} fiyatı", $"1 {unit} narxi");
    }

    private static string Wholesale(decimal price) =>
        T($"Оптовая цена: {MoneyText.Som(price)}", $"Дүң баа: {MoneyText.Som(price)}", $"Wholesale price: {MoneyText.Som(price)}",
            $"Toptan fiyat: {MoneyText.Som(price)}", $"Ulgurji narx: {MoneyText.Som(price)}");

    private static string Stock(CatalogProductTileVm product)
    {
        var left = product.StockWithUnitText;
        return T($"Остаток: {left}", $"Калдык: {left}", $"In stock: {left}", $"Stok: {left}", $"Qoldiq: {left}");
    }
}
