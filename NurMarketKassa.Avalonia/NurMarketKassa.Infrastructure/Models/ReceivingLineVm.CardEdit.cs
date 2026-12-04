using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Models;

// 2026-12-03 (отзыв клиента: «приёмку сделал, потом в Склад → Номенклатура долго ищешь тот же товар и исправляешь название»):
// карточку товара можно открыть прямо из строки приёмки («✎ Изменить товар»); здесь — как строка принимает сохранённую карточку, не теряя набранного в приёмке.
public sealed partial class ReceivingLineVm
{
    /// <summary>Перенести в строку сохранённую карточку товара. <paramref name="before"/> — карточка, с которой открылось окно, <paramref name="after"/> — что в нём сохранили.
    /// Изменённое в карточке (название, штрихкод, единица, цены) берётся из карточки; не изменённое в карточке, но набранное в приёмке, остаётся. Количество и цена закупки накладной не теряются.
    /// <paramref name="written"/> = false — запись на сервер ещё не подтверждена (медленный сервер, автономный режим): «прежние» значения не трогаем, и проведение прихода отправит новые ещё раз.</summary>
    public void ApplyCardEdit(CatalogProductTileVm before, CatalogProductTileVm after, bool written)
    {
        ForgetCellEdit();
        CommitText();

        static string Code(string? c) => (c ?? "").Trim();
        static string UnitOf(CatalogProductTileVm t) => string.IsNullOrWhiteSpace(t.Unit) ? "шт" : t.Unit!.Trim();
        static bool SameCode(string a, string? b) => string.Equals(a, Code(b), StringComparison.OrdinalIgnoreCase);
        static bool HasAlternate(CatalogProductTileVm t, string code) =>
            code.Length > 0 && t.AlternateBarcodeVariants?.Any(v => SameCode(code, v.Barcode)) == true;

        var nameChanged = !string.Equals(before.Title.Trim(), after.Title.Trim(), StringComparison.Ordinal);
        var namePending = NameRenamed;
        var unitChanged = !string.Equals(UnitOf(before), UnitOf(after), StringComparison.Ordinal);
        var unitPending = OriginalUnit.Length > 0 && !string.Equals(Unit, OriginalUnit, StringComparison.Ordinal);
        if (written)
        {
            _originalName = after.Title;
            _originalUnit = UnitOf(after);
        }
        if (!string.IsNullOrWhiteSpace(after.Title) && (nameChanged || !namePending))
            ProductName = after.Title;

        // Штрихкод строки — тот, что сканировали: дополнительный код, оставшийся в карточке, не подменяем основным.
        if (Barcode.Length == 0 || SameCode(Barcode, before.Barcode) || (HasAlternate(before, Barcode) && !HasAlternate(after, Barcode) && !SameCode(Barcode, after.Barcode)))
            Barcode = Code(after.Barcode);

        // «Упаковка с поштучной продажей» из этой приёмки: единица, цены и остаток строки считаются за упаковку — карточка (за штуку) их не подменяет.
        if (!PackSale)
        {
            if (unitChanged || !unitPending)
                Unit = UnitOf(after);

            var purchaseChanged = Math.Abs(before.PurchasePrice - after.PurchasePrice) > 0.00005;
            var purchaseUntouched = !IsBonus && (PurchasePrice <= 0 || (!_purchaseManual && Math.Abs(PurchasePrice - OriginalPurchasePrice) < 0.00005)); // 2026-12-03: бонус цену из карточки не берёт
            var saleChanged = Math.Abs(before.PriceValue - after.PriceValue) > 0.004;
            var saleEntered = SalePrice > 0 && Math.Abs(SalePrice - OriginalSalePrice) > 0.004;
            if (written)
            {
                _stockBefore = after.Quantity;
                _originalSalePrice = after.PriceValue;
                if (purchaseChanged)
                    _originalPurchasePrice = after.PurchasePrice;
                if (purchaseChanged || saleChanged)
                    _originalMarkupPercent = after.MarkupPercent;
            }
            if (purchaseChanged && purchaseUntouched && after.PurchasePrice > 0)
                PurchasePrice = after.PurchasePrice;
            if ((saleChanged || !saleEntered) && after.PriceValue > 0)
            {
                if (saleChanged && _saleMode != SalePriceMode.None)
                {
                    _saleMode = SalePriceMode.Card; // цену только что задали в карточке — общая наценка её не пересчитывает
                    _saleFromHistory = false;
                }
                SalePrice = after.PriceValue;
            }
            // Оптовая цена в строке — только если её набрали в приёмке; поменяли в карточке — строка берёт карточную (иначе проведение вернуло бы старую).
            if (WholesalePrice > 0 && Math.Abs(before.WholesalePrice - after.WholesalePrice) > 0.004)
                WholesalePrice = after.WholesalePrice;
        }

        OnPropertyChanged(nameof(StockBefore));
        OnPropertyChanged(nameof(Unit));
        OnPropertyChanged(nameof(NameRenamed));
        OnPropertyChanged(nameof(NameWasHint));
        OnPropertyChanged(nameof(NameTip));
        OnPropertyChanged(nameof(NameSubText));
        OnPropertyChanged(nameof(ProductName));
        NotifyPricing();
        NotifyMode();
    }
}
