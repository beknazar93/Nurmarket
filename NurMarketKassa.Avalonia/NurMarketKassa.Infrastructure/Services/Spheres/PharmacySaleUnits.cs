using System.Globalization;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-17 (сфера «Аптека», ответ Умара: доля пачки через packages_input округляется до 3 знаков и копит ошибку — 30 таблеток по 0,033 дают 0,99): в аптеке БАЗОВАЯ единица товара — таблетка
/// (капсула, штука), а блистер и упаковка — единицы продажи <c>sale_units</c> с множителем factor (10, 30). Продажа блистером шлёт <c>sale_unit</c> + количество блистеров, сервер списывает
/// qty × factor ровно (целое число таблеток). packages_input аптека не использует.
/// Здесь — чистая логика без окон: «Блистер» и «Упаковка» из карточки в поля окна и обратно в sale_units_input (полная замена списка на сервере, поэтому единицы,
/// заведённые на сайте — со своими id, штрихкодами, оптовой ценой, — переносятся без изменений), а также варианты «чем продавать» для кассира.
/// </summary>
public static class PharmacySaleUnits
{
    /// <summary>Блистер — не меньше 2 таблеток, упаковка — не меньше 2: единица в одну таблетку ничем не отличается от базовой.</summary>
    public const decimal MinFactor = 2m;

    public static string PackName => Tr.T("Упаковка", "Таңгак", "Pack", "Kutu", "Qadoq");
    public static string BlisterName => Tr.T("Блистер", "Блистер", "Blister", "Blister", "Blister");

    private static readonly string[] PackNames = { "Упаковка", "Таңгак", "Pack", "Kutu", "Paket", "Qadoq", "Пачка" };
    private static readonly string[] BlisterNames = { "Блистер", "Blister" };

    private static bool NameIn(string? name, string[] names) =>
        !string.IsNullOrWhiteSpace(name) && names.Any(n => string.Equals(n, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public static bool IsPack(ProductSaleUnits.Unit u) => NameIn(u.Name, PackNames);
    public static bool IsBlister(ProductSaleUnits.Unit u) => NameIn(u.Name, BlisterNames);

    /// <summary>Значения полей блока «Упаковка» в окне товара: сколько таблеток и сколько стоит. Цена null — считается сервером (таблетка × число).</summary>
    public sealed record Draft(decimal? PackQty, decimal? PackPrice, decimal? BlisterQty, decimal? BlisterPrice)
    {
        public static readonly Draft Empty = new(null, null, null, null);
        public bool IsEmpty => PackQty is not > 0 && BlisterQty is not > 0;
    }

    /// <summary>Что уже заведено у товара: первая «Упаковка» и первый «Блистер» из sale_units.</summary>
    public static Draft Read(IEnumerable<ProductSaleUnits.Unit> existing)
    {
        var list = existing.ToList();
        var pack = list.FirstOrDefault(IsPack);
        var blister = list.FirstOrDefault(IsBlister);
        return new Draft(pack?.Factor, pack?.Price, blister?.Factor, blister?.Price);
    }

    /// <summary>Проверка чисел: множитель — целое число таблеток от 2 до <see cref="ProductSaleUnits.MaxFactor"/> (упаковка с дробью таблеток бессмысленна). Ошибка — текст на языке кассы, иначе null.</summary>
    public static string? Validate(Draft d)
    {
        foreach (var f in new[] { d.PackQty, d.BlisterQty })
        {
            if (f is null or 0m)
                continue;
            if (f < MinFactor || f > ProductSaleUnits.MaxFactor || f != decimal.Truncate(f.Value))
                return Tr.T("Число таблеток в упаковке и в блистере — целое, от 2.", "Таңгактагы жана блистердеги таблеткалардын саны — бүтүн, 2ден баштап.",
                    "Tablets in a pack and in a blister must be a whole number, 2 or more.", "Kutudaki ve blisterdeki tablet sayısı tam sayı olmalı, en az 2.",
                    "Qadoq va blisterdagi tabletkalar soni butun son bo'lishi kerak, kamida 2.");
        }
        if (d.PackQty is > 0 && d.BlisterQty is > 0 && d.BlisterQty >= d.PackQty)
            return Tr.T("В блистере должно быть меньше таблеток, чем в упаковке.", "Блистерде таблетка таңгактагыдан аз болушу керек.",
                "A blister must hold fewer tablets than a pack.", "Blisterde kutudan daha az tablet olmalı.", "Blisterda tabletka qadoqdagidan kam bo'lishi kerak.");
        return null;
    }

    /// <summary>Список для sale_units_input: единицы, не относящиеся к «Упаковке» и «Блистеру» (с сайта), остаются как есть; «Упаковка» и «Блистер» — по значениям окна
    /// (id, штрихкод, оптовая цена и код единицы прежней записи сохраняются); множитель пуст или 0 — единица убирается.</summary>
    public static List<SaleUnitInput> BuildInput(IEnumerable<ProductSaleUnits.Unit> existing, Draft d)
    {
        var result = new List<SaleUnitInput>();
        var list = existing.ToList();
        var packDone = false;
        var blisterDone = false;
        foreach (var u in list)
        {
            if (IsPack(u) && !packDone)
            {
                packDone = true;
                if (d.PackQty is > 0)
                    result.Add(From(u, PackName, d.PackQty.Value, d.PackPrice));
            }
            else if (IsBlister(u) && !blisterDone)
            {
                blisterDone = true;
                if (d.BlisterQty is > 0)
                    result.Add(From(u, BlisterName, d.BlisterQty.Value, d.BlisterPrice));
            }
            else
                result.Add(From(u, u.Name, u.Factor, u.Price));
        }
        if (!blisterDone && d.BlisterQty is > 0)
            result.Add(new SaleUnitInput { Name = BlisterName, Factor = d.BlisterQty.Value, Price = PositiveOrNull(d.BlisterPrice) });
        if (!packDone && d.PackQty is > 0)
            result.Add(new SaleUnitInput { Name = PackName, Factor = d.PackQty.Value, Price = PositiveOrNull(d.PackPrice) });
        return result;
    }

    private static decimal? PositiveOrNull(decimal? v) => v is > 0m ? v : null;

    private static SaleUnitInput From(ProductSaleUnits.Unit u, string name, decimal factor, decimal? price) => new()
    {
        Id = string.IsNullOrWhiteSpace(u.Id) ? null : u.Id!.Trim(),
        Name = string.IsNullOrWhiteSpace(u.Name) ? name : u.Name.Trim(),
        UnitCode = string.IsNullOrWhiteSpace(u.UnitCode) ? null : u.UnitCode.Trim(),
        Factor = factor,
        Price = PositiveOrNull(price),
        WholesalePrice = PositiveOrNull(u.WholesalePrice),
        Barcode = string.IsNullOrWhiteSpace(u.Barcode) ? null : u.Barcode!.Trim(),
    };

    /// <summary>Тело sale_units_input: ключи сервера; factor — число (по умолчанию «ровно» — decimal), цены — строкой «350.00» как у остальных денежных полей.</summary>
    public static object[] ToWire(IEnumerable<SaleUnitInput> units) => units.Select(u =>
    {
        var item = new Dictionary<string, object?>();
        if (!string.IsNullOrWhiteSpace(u.Id))
            item["id"] = u.Id;
        item["name"] = u.Name;
        if (!string.IsNullOrWhiteSpace(u.UnitCode))
            item["unit_code"] = u.UnitCode;
        item["factor"] = u.Factor;
        if (u.Price is > 0m)
            item["price"] = u.Price.Value.ToString("0.00", CultureInfo.InvariantCulture);
        if (u.WholesalePrice is > 0m)
            item["wholesale_price"] = u.WholesalePrice.Value.ToString("0.00", CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(u.Barcode))
            item["barcode"] = u.Barcode;
        return (object)item;
    }).ToArray();

    /// <summary>Один вариант «чем продать» в окне выбора на кассе: таблетка (базовая единица, Unit = null) или блистер / упаковка (единица с id на сервере).</summary>
    public sealed record Choice(string Label, ProductSaleUnits.Unit? Unit, decimal Price, decimal Tablets);

    /// <summary>Варианты продажи товара: «таблетка», затем единицы по возрастанию множителя. Единицы без id (ещё не сохранены на сервере) не предлагаются.
    /// Цена единицы — её собственная, иначе таблетка × множитель (так считает сервер). Нет ни одной единицы — пусто (окно выбора не нужно).</summary>
    public static IReadOnlyList<Choice> Choices(string? productId, string? baseUnit, decimal basePrice)
    {
        var units = ProductSaleUnits.For(productId).Where(u => u.HasServerId && u.Factor > 0m).OrderBy(u => u.Factor).ToList();
        if (units.Count == 0)
            return Array.Empty<Choice>();
        var unit = string.IsNullOrWhiteSpace(baseUnit) ? Tr.T("таблетка", "таблетка", "tablet", "tablet", "tabletka") : baseUnit.Trim();
        var result = new List<Choice> { new($"1 {unit}", null, basePrice, 1m) };
        foreach (var u in units)
        {
            var price = u.Price is > 0m ? u.Price.Value : Math.Round(basePrice * u.Factor, 2);
            result.Add(new Choice($"{(string.IsNullOrWhiteSpace(u.Name) ? PackName : u.Name.Trim())} · {u.Factor:0.####} {unit}", u, price, u.Factor));
        }
        return result;
    }
}
