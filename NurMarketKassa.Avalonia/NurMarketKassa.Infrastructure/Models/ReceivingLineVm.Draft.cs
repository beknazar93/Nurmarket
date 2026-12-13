using NurMarketKassa.Services;

namespace NurMarketKassa.Models;

// 2026-11-11 (О-5 «Неоконченная приёмка пропадает»): снимок строки приёмки для ЧЕРНОВИКА (ReceivingDraft.cs) и обратная сборка строки.
// Строка собирается напрямую из полей (без сеттеров): никакие пересчёты (наценка, упаковки, цена по поставщику) при восстановлении не срабатывают —
// строка становится ровно такой, какой её оставили. Отдельный файл, чтобы не трогать остальной код строки.
public sealed partial class ReceivingLineVm
{
    /// <summary>Снимок всех значений строки (для записи в черновик).</summary>
    public ReceivingDraftLine ToDraft() => new()
    {
        LineNo = _lineNo,
        ProductId = _productId,
        Barcode = _barcode,
        ProductName = _productName,
        Unit = _unit,
        Source = _source,
        StockBefore = StockBefore,
        Quantity = _quantity,
        PurchasePrice = _purchasePrice,
        SalePrice = _salePrice,
        LandedExtraPerUnit = _landedExtraPerUnit,
        OriginalName = OriginalName,
        OriginalUnit = OriginalUnit,
        OriginalPurchasePrice = OriginalPurchasePrice,
        OriginalSalePrice = OriginalSalePrice,
        OriginalMarkupPercent = OriginalMarkupPercent,
        CategoryName = CategoryName,
        IsWeight = _isWeight,
        PackMode = _packMode,
        PackSale = _packSale,
        PackCount = _packCount,
        PiecesPerPack = _piecesPerPack,
        PackPrice = _packPrice,
        PackPriceTyped = _packPriceTyped,
        PackSaleTyped = _packSaleTyped,
        ScaleFromPiece = _scaleFromPiece,
        PiecePurchaseBase = _piecePurchaseBase,
        PieceSaleBase = _pieceSaleBase,
        PackName = string.IsNullOrEmpty(_packName) ? null : _packName,
        SaleMode = _saleMode,
        PurchaseManual = _purchaseManual,
        // 2026-12-03: бонус и скидка строки переживают перезапуск
        IsBonus = _isBonus ? true : null,
        ListPrice = _isBonus ? (_priceBeforeBonus > 0 ? _priceBeforeBonus : null) : HasDiscount ? _listPrice : null,
        DiscountPercent = HasDiscount ? _discountPercent : null,
        PurchaseSource = PurchaseSource,
        SaleFromHistory = _saleFromHistory,
        VariantQuantities = VariantQuantities is { Count: > 0 } vq ? new Dictionary<string, double>(vq) : null,
        VariantLabels = VariantLabels is { Count: > 0 } vl ? new Dictionary<string, string>(vl) : null,
        ExtraBarcodes = ExtraBarcodes.Count > 0 ? ExtraBarcodes.ToList() : null, // 2026-11-20
        VariantNote = VariantNote.Length > 0 ? VariantNote : null, // 2026-11-20
        ScanPackNote = ScanPackNote.Length > 0 ? ScanPackNote : null,
        ScannedQty = _scannedQty > 0 ? _scannedQty : null, // 2026-12-04: «Сверка сканером» переживает перезапуск
        // 2026-11-27: оптовая цена и «Срок годности и партия» переживают перезапуск
        WholesalePrice = _wholesalePrice > 0 ? _wholesalePrice : null,
        ExpiresAt = ExpiresAt,
        ProducedAt = ProducedAt,
        ShelfLifeDays = ShelfLifeDays,
        LotNo = LotNo.Length > 0 ? LotNo : null,
        // 2026-11-26 («Выход мяса при приходе»): состояние блока и примечание прихода переживают перезапуск
        CarcassOn = _carcassOn ? true : null,
        CarcassGross = _carcassOn ? _cGross : null,
        CarcassPrice = _carcassOn ? _cPrice : null,
        CarcassTotal = _carcassOn ? _cTotal : null,
        CarcassYield = _carcassOn ? _cYield : null,
        CarcassNet = _carcassOn ? _cNet : null,
        CarcassNote = CarcassNote.Length > 0 ? CarcassNote : null,
        CarcassSplit = CarcassSplit, // 2026-12-12: категория туши переживает перезапуск
    };

    private static double Finite(double v, double max = 1e12) => double.IsFinite(v) && Math.Abs(v) < max ? v : 0;

    /// <summary>Собрать строку из черновика. <paramref name="fresh"/> — свежая карточка товара склада из каталога (остаток и «прежние» цены/название перечитаны);
    /// null — товар не нашёлся (удалён или каталога ещё нет): остаются значения из черновика.</summary>
    public static ReceivingLineVm FromDraft(ReceivingDraftLine d, ReceivingLineVm? fresh = null)
    {
        var vm = new ReceivingLineVm
        {
            StockBefore = Finite(fresh?.StockBefore ?? d.StockBefore),
            OriginalName = fresh?.OriginalName is { Length: > 0 } fn ? fn : d.OriginalName ?? "",
            OriginalUnit = fresh?.OriginalUnit is { Length: > 0 } fu ? fu : d.OriginalUnit ?? "",
            OriginalPurchasePrice = Finite(fresh?.OriginalPurchasePrice ?? d.OriginalPurchasePrice),
            OriginalSalePrice = Finite(fresh?.OriginalSalePrice ?? d.OriginalSalePrice),
            OriginalMarkupPercent = Finite(fresh?.OriginalMarkupPercent ?? d.OriginalMarkupPercent),
        };
        vm._lineNo = Math.Max(0, d.LineNo);
        vm._productId = string.IsNullOrWhiteSpace(d.ProductId) ? null : d.ProductId;
        vm._barcode = (d.Barcode ?? "").Trim();
        vm._productName = d.ProductName ?? "";
        vm._unit = string.IsNullOrWhiteSpace(d.Unit) ? "шт" : d.Unit.Trim();
        vm._source = Enum.IsDefined(d.Source) ? d.Source : ReceivingSource.Unknown;
        vm._quantity = Finite(d.Quantity, 1e9);
        vm._purchasePrice = Finite(d.PurchasePrice, PriceHardMax);
        vm._salePrice = Finite(d.SalePrice, PriceHardMax);
        vm._landedExtraPerUnit = Finite(d.LandedExtraPerUnit, PriceHardMax);
        vm.CategoryName = d.CategoryName;
        vm._isWeight = d.IsWeight;
        vm._packMode = d.PackMode;
        vm._packSale = d.PackMode && d.PackSale;
        vm._packCount = Finite(d.PackCount, 1e9);
        vm._piecesPerPack = d.PiecesPerPack > 0 && d.PiecesPerPack < 1e9 ? d.PiecesPerPack : 0;
        vm._packPrice = Finite(d.PackPrice, PriceHardMax);
        vm._packPriceTyped = d.PackPriceTyped;
        vm._packSaleTyped = d.PackSaleTyped;
        vm._scaleFromPiece = d.ScaleFromPiece;
        vm._piecePurchaseBase = Finite(d.PiecePurchaseBase, PriceHardMax);
        vm._pieceSaleBase = Finite(d.PieceSaleBase, PriceHardMax);
        vm._packName = (d.PackName ?? "").Trim();
        vm._saleMode = Enum.IsDefined(d.SaleMode) ? d.SaleMode : SalePriceMode.None;
        vm._purchaseManual = d.PurchaseManual;
        // 2026-12-03: бонус и скидка — напрямую, без пересчётов
        vm._isBonus = d.IsBonus == true && vm._purchasePrice <= 0;
        if (vm._isBonus)
            vm._priceBeforeBonus = Finite(d.ListPrice ?? 0, PriceHardMax);
        else if (d.DiscountPercent is > 0 and < 100 && d.ListPrice is { } list && list > vm._purchasePrice)
        {
            vm._listPrice = Finite(list, PriceHardMax);
            vm._discountPercent = d.DiscountPercent.Value;
        }
        vm.PurchaseSource = Enum.IsDefined(d.PurchaseSource) ? d.PurchaseSource : PurchaseDefaultSource.None;
        vm._saleFromHistory = d.SaleFromHistory;
        if (d.VariantQuantities is { Count: > 0 })
        {
            vm.VariantQuantities = new Dictionary<string, double>(d.VariantQuantities, StringComparer.OrdinalIgnoreCase);
            vm.VariantLabels = new Dictionary<string, string>(d.VariantLabels ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        }
        if (d.ExtraBarcodes is { Count: > 0 })
            vm.ExtraBarcodes = d.ExtraBarcodes.Where(v => !string.IsNullOrWhiteSpace(v.Barcode)).ToList(); // 2026-11-20
        vm.ScanPackNote = d.ScanPackNote ?? "";
        vm.ScannedQty = d.ScannedQty ?? 0; // 2026-12-04
        vm.VariantNote = d.VariantNote ?? ""; // 2026-11-20
        vm.CarcassFromDraft(d); // 2026-11-26: «Выход мяса при приходе»
        vm.CarcassSplit = d.CarcassSplit; // 2026-12-12: «Учёт мяса» — метка категории туши
        vm._wholesalePrice = d.WholesalePrice is { } w ? Finite(w, PriceHardMax) : 0; // 2026-11-27: оптовая цена и срок/партия — напрямую, пересчётов нет
        vm.ExpiresAt = d.ExpiresAt;
        vm.ProducedAt = d.ProducedAt;
        vm.ShelfLifeDays = d.ShelfLifeDays is > 0 and <= 36500 ? d.ShelfLifeDays : null;
        vm.LotNo = d.LotNo ?? "";
        return vm;
    }
}
