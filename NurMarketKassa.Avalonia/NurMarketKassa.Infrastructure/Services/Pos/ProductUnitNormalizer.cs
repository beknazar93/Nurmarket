using System.Globalization;
using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Services;

public enum ProductUnitKind
{
    Kilogram,
    Piece
}

/// <summary>Нормализация единиц измерения: «кг» (весовые) и «шт» (штучные); некорректные единицы не скрываются.</summary>
public static class ProductUnitNormalizer
{
    private static readonly HashSet<string> PerfectUnits = new(StringComparer.OrdinalIgnoreCase)
    {
        "кг", "kg", "шт", "sht"
    };

    public static bool IsPerfectUnit(string? rawUnit)
    {
        var unit = (rawUnit ?? string.Empty).Trim().ToLowerInvariant();
        return PerfectUnits.Contains(unit);
    }

    /// <summary>Вкладка «Весовые (кг)»: единица «кг»/«kg» или флаг MustWeigh.</summary>
    public static bool IsWeightCatalogTab(string? rawUnit, bool mustWeigh)
    {
        var unit = (rawUnit ?? string.Empty).Trim().ToLowerInvariant();
        return unit is "кг" or "kg" || mustWeigh;
    }

    /// <summary>Товар продаётся на вес — открываем диалог взвешивания вместо мгновенного добавления в чек.</summary>
    public static bool RequiresWeighing(CatalogProductTileVm product)
    {
        if (product.MustWeigh)
            return true;

        var unit = (product.Unit ?? string.Empty).Trim().ToLowerInvariant();
        return unit is "кг" or "kg" or "г" or "g";
    }

    /// <summary>2026-10-19: единица из накладной (ИИ) — килограммы в любом написании: «кг», «Кг.», «kg», «килограмм», «kilogram», «кило».
    /// Граммы («г», «гр») весовыми не считаются: в накладной это вес упаковки штучного товара, а весовой товар кассы — в кг.</summary>
    public static bool IsKilogramWord(string? rawUnit)
    {
        var unit = new string((rawUnit ?? string.Empty).ToLowerInvariant().Where(c => !char.IsWhiteSpace(c) && c != '.').ToArray());
        // 2026-10-31: добавлены «кгр», «kgr», «kilogramm» (как в справочнике UnitCatalog) — раньше такая единица из накладной оставалась штучной.
        return unit is "кг" or "kg" or "kgs" or "kг" or "кило" or "kilo" or "kilogram" or "kilograms" or "kilogramme" or "кгр" or "kgr" or "kilogramm"
            || unit.StartsWith("килограм", StringComparison.Ordinal);
    }

    public static ProductUnitKind Classify(string? rawUnit, bool apiMustWeigh = false) =>
        IsWeightCatalogTab(rawUnit, apiMustWeigh)
            ? ProductUnitKind.Kilogram
            : ProductUnitKind.Piece;

    public static string DisplayUnit(ProductUnitKind kind) =>
        kind == ProductUnitKind.Kilogram ? "кг" : "шт";

    /// <summary>Единица, которую кладём в локальную базу. «кг»/«шт» и их латинские варианты
    /// приводятся к виду кассы, а всё остальное с сервера — «м», «л», «оп», «уп» — сохраняется
    /// как есть. 2026-09-24, живой баг: «1м пишет как 1шт» — плитка каталога показывала
    /// единицу сервера, но в базу уходило DisplayUnit(kind), то есть «шт», и после первого же
    /// перечитывания базы метры превращались в штуки.</summary>
    public static string StorageUnit(string? rawUnit, ProductUnitKind kind)
    {
        var unit = (rawUnit ?? string.Empty).Trim();
        if (kind == ProductUnitKind.Kilogram || unit.Length == 0 || IsPerfectUnit(unit))
            return DisplayUnit(kind);
        return unit;
    }

    /// <summary>Строгая классификация: только «кг»/kg и «шт»/sht; мусорные значения отклоняются.</summary>
    public static bool TryClassifyStrict(string? rawUnit, bool apiMustWeigh, out ProductUnitKind kind)
    {
        if (IsPerfectUnit(rawUnit))
        {
            var unit = (rawUnit ?? string.Empty).Trim().ToLowerInvariant();
            kind = unit is "кг" or "kg" ? ProductUnitKind.Kilogram : ProductUnitKind.Piece;
            return true;
        }

        if (string.IsNullOrEmpty((rawUnit ?? string.Empty).Trim()) && apiMustWeigh)
        {
            kind = ProductUnitKind.Kilogram;
            return true;
        }

        kind = default;
        return false;
    }

    public static void ApplyToTile(CatalogProductTileVm vm) => TryPrepareCatalogTile(vm);

    /// <summary>Подготавливает товар для отображения в каталоге; false — при пустом Id/Title или нераспознанной цене.</summary>
    public static bool TryPrepareCatalogTile(CatalogProductTileVm vm)
    {
        if (string.IsNullOrWhiteSpace(vm.Id) || string.IsNullOrWhiteSpace(vm.Title))
            return false;

        // Товар без распознаваемой цены («—») нельзя пускать в продаваемый каталог:
        // ниже по потоку ParsePrice дал бы 0 и товар ушёл бы бесплатно, а нулевая цена
        // ещё и попала бы в локальную БД.
        if (!HasSellablePrice(vm.PriceLine))
            return false;

        var rawUnit = (vm.Unit ?? string.Empty).Trim();
        var isWeightTab = IsWeightCatalogTab(rawUnit, vm.MustWeigh);

        vm.IsUnitInvalid = !IsPerfectUnit(rawUnit);
        vm.MustWeigh = isWeightTab;

        if (vm.IsUnitInvalid && !string.IsNullOrEmpty(rawUnit))
        {
            vm.Unit = rawUnit;
            ApplyStockWithRawUnit(vm, rawUnit, isWeightTab);
        }
        else
        {
            var kind = isWeightTab ? ProductUnitKind.Kilogram : ProductUnitKind.Piece;
            vm.Unit = DisplayUnit(kind);
            StockSyncService.ApplyQuantityToTile(vm, vm.Quantity, isWeightTab);
        }

        return true;
    }

    /// <summary>Цена карточки распознаётся так же, как в ParsePrice потребителей каталога.</summary>
    private static bool HasSellablePrice(string? priceLine)
    {
        if (string.IsNullOrWhiteSpace(priceLine))
            return false;

        var digits = new string(priceLine.Where(c => char.IsDigit(c) || c is '.' or ',').ToArray())
            .Replace(',', '.');

        // Отбраковываем только нераспознанную цену: цена 0, пришедшая с сервера явно,
        // остаётся легитимной карточкой.
        return double.TryParse(digits, NumberStyles.Any, CultureInfo.InvariantCulture, out var price)
               && double.IsFinite(price)
               && price >= 0;
    }

    /// <summary>2026-12-23 (аудит №6): подпись остатка заново на текущем языке — та же ветка, что в <see cref="TryPrepareCatalogTile"/> (подготовленная плитка).
    /// Раньше «10 шт.» оставалось русским после смены языка до следующей загрузки каталога («даана» на ky).</summary>
    public static void RelabelStock(CatalogProductTileVm vm)
    {
        if (vm.IsUnitInvalid && !string.IsNullOrEmpty(vm.Unit))
            ApplyStockWithRawUnit(vm, vm.Unit!, vm.MustWeigh);
        else
            vm.StockInfo = StockSyncService.FormatStockInfo(vm.Quantity, vm.MustWeigh, vm.Unit, vm.PieceOption);
    }

    private static void ApplyStockWithRawUnit(CatalogProductTileVm vm, string unitDisplay, bool isWeightTab)
    {
        var qtyCulture = CultureInfo.GetCultureInfo("ru-RU");
        var shown = StockLabel.Shown(vm.Quantity); // 2026-11-22: товар в минусе — «Минус −3 шт» (модуль + слово), см. StockLabel
        var qtyStr = isWeightTab
            ? shown.ToString("0.###", qtyCulture) // 2026-10-31: весовой остаток без потери до 3 знаков (было F2 → 12,345 показывалось «12,35»)
            : QuantityRules.ForUnit(unitDisplay) != null
                ? shown.ToString("0.###", qtyCulture) // 2026-10-26 (ХМ2): остаток м/м²/л «Хозтоваров» не до целого
                // 2026-12-21 (баг «5.75 шт»): было F0 — дробный остаток (5,75 упаковки) округлялся до «6» и завышал остаток на экране; теперь без округления (только подпись, Quantity не меняется)
                : shown.ToString("0.###", qtyCulture);
        // 2026-12-21: товар «поштучно из упаковки» с нестандартной единицей («комплект») — тоже «5 уп. + 3 шт»
        if (!isWeightTab && PackStockText.TryFormat(shown, vm.PieceOption, qtyCulture) is { } packText)
        {
            vm.StockInfo = StockLabel.Wrap(vm.Quantity, packText, vm.PieceOption); // 2026-12-22 (В-1): хвост округления пачки — не «Минус −0 шт»
            vm.IsLowStock = CatalogProductTileVm.IsLow(vm.Quantity, vm.MinQuantity);
            return;
        }
        vm.StockInfo = StockLabel.Wrap(vm.Quantity, $"{qtyStr} {UnitCatalog.Display(unitDisplay)}"); // 2026-11-01 (Д-5): единица на языке интерфейса (шт/кг/л/м/уп), «своя» — как есть
        vm.IsLowStock = CatalogProductTileVm.IsLow(vm.Quantity, vm.MinQuantity); // 2026-11-06 (В12, Б-8)
    }
}
