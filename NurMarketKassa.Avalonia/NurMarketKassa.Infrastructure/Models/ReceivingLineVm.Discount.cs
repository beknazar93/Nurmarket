using System.Globalization;
using NurMarketKassa.Services;

namespace NurMarketKassa.Models;

// 2026-12-03 (видео клиента Umag 30.11: «Бонусы», «Скидка %» и «цена со скидкой» в приходе; накладные из файла со столбцом «скидка»):
// БОНУС — товар приходит на склад бесплатно: в приход и долг поставщику идёт закупка 0, себестоимость в карточке товара нулём не затирается (CardCost).
// СКИДКА — PurchasePrice строки уже СО скидкой (её читают проведение, итоги, долг); цена до скидки и процент хранятся только для показа и пересчёта.
// Цену закупки изменили любым другим способом (набрали, подставил поставщик, упаковка) — отметки «бонус» и «скидка» снимаются сами.
public sealed partial class ReceivingLineVm
{
    private bool _isBonus;
    private double _priceBeforeBonus;
    private double _listPrice;
    private double _discountPercent;
    private bool _inDiscountSet; // цену закупки сейчас меняет сам расчёт скидки/бонуса

    /// <summary>Бонус поставщика: закупка 0, в долг не входит, себестоимость товара не меняется.</summary>
    public bool IsBonus
    {
        get => _isBonus;
        set
        {
            if (_isBonus == value)
                return;
            if (value)
            {
                if (_carcassOn)
                    return; // «Выход мяса» считает себестоимость из суммы за тушу — бонуса там нет
                _priceBeforeBonus = _listPrice > 0 ? _listPrice : PurchasePrice;
                _isBonus = true;
                _listPrice = _discountPercent = 0;
                _purchaseManual = true; // смена поставщика не подставит цену в бесплатную строку
                SetPurchaseByDiscount(0);
            }
            else
            {
                _isBonus = false;
                if (PurchasePrice <= 0)
                    SetPurchaseByDiscount(_priceBeforeBonus > 0 ? _priceBeforeBonus : OriginalPurchasePrice);
                _priceBeforeBonus = 0;
            }
            NotifyDiscount();
        }
    }

    /// <summary>Цена закупки до скидки (0 — скидки нет).</summary>
    public double ListPrice => _discountPercent > 0 ? _listPrice : 0;

    /// <summary>Скидка строки в процентах (0 — нет).</summary>
    public double DiscountPercent => _discountPercent;

    public bool HasDiscount => _discountPercent > 0 && _listPrice > 0;

    /// <summary>Себестоимость для карточки товара: у бонуса — прежняя закупка карточки (нулём не затираем), иначе <see cref="CostPrice"/>.</summary>
    public double CardCost => _isBonus ? OriginalPurchasePrice : CostPrice;

    public static string BonusWord => Tr.T("Бонус", "Бонус", "Bonus", "Bonus", "Bonus");

    /// <summary>Пометка в строке: «Бонус — бесплатно» / «было 100 · скидка 10 %»; пусто — обычная строка.</summary>
    public string DiscountNoteText
    {
        get
        {
            if (_isBonus)
                return Tr.T("Бонус — бесплатно, в долг не идёт", "Бонус — акысыз, карызга кирбейт", "Bonus — free, not added to debt",
                    "Bonus — ücretsiz, borca eklenmez", "Bonus — bepul, qarzga qo'shilmaydi");
            if (!HasDiscount)
                return "";
            var was = _listPrice.ToString("0.####", CultureInfo.CurrentCulture);
            var pct = _discountPercent.ToString("0.##", CultureInfo.CurrentCulture);
            return Tr.T($"было {was} · скидка {pct} %", $"{was} болчу · арзандатуу {pct} %", $"was {was} · discount {pct}%",
                $"önceki {was} · indirim %{pct}", $"avval {was} · chegirma {pct} %");
        }
    }

    /// <summary>Поле «Скидка %»: пусто или 0 — скидки нет (цена возвращается), 100 — бонус.</summary>
    public bool SetDiscountPercentText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return ApplyDiscountPercent(0);
        var cleaned = text.Trim().TrimEnd('%').Trim();
        return CheckoutValidation.TryParseAmount(cleaned, out var percent, 2) == CheckoutValidation.AmountParse.Ok && ApplyDiscountPercent(percent);
    }

    /// <summary>Скидка в процентах от цены до скидки. false — процент не годится или не от чего считать (нет цены).</summary>
    public bool ApplyDiscountPercent(double percent)
    {
        if (_carcassOn || percent < 0 || percent > 100 || double.IsNaN(percent))
            return false;
        if (percent >= 100)
        {
            IsBonus = true;
            return true;
        }
        var list = _isBonus ? _priceBeforeBonus : _listPrice > 0 && _discountPercent > 0 ? _listPrice : PurchasePrice;
        if (list <= 0)
            return false;
        _isBonus = false;
        _priceBeforeBonus = 0;
        _listPrice = percent > 0 ? list : 0;
        _discountPercent = percent;
        _purchaseManual = true;
        SetPurchaseByDiscount((double)Math.Round((decimal)list * (1m - (decimal)percent / 100m), ReceivingPricing.PurchaseDecimals, MidpointRounding.AwayFromZero));
        ApplyAutoSale();
        NotifyDiscount();
        return true;
    }

    /// <summary>Поле «Цена со скидкой»: новая цена закупки; прежняя остаётся «ценой до скидки», процент считается сам. 0 — бонус.
    /// Цена не ниже прежней — это не скидка, а обычная цена закупки.</summary>
    public bool SetDiscountedPriceText(string? text)
    {
        if (_carcassOn || CheckoutValidation.TryParseAmount(text ?? "", out var price, ReceivingPricing.PurchaseDecimals) != CheckoutValidation.AmountParse.Ok)
            return false;
        if (price <= 0)
        {
            IsBonus = true;
            return true;
        }
        var list = _isBonus ? _priceBeforeBonus : _listPrice > 0 && _discountPercent > 0 ? _listPrice : PurchasePrice;
        if (list <= 0 || price >= list - 1e-9)
        {
            SetPurchaseText(text);
            return true;
        }
        _isBonus = false;
        _priceBeforeBonus = 0;
        _listPrice = list;
        _discountPercent = Math.Round((1 - price / list) * 100, 2);
        _purchaseManual = true;
        SetPurchaseByDiscount(price);
        ApplyAutoSale();
        NotifyDiscount();
        return true;
    }

    /// <summary>Скидка из накладной: цена закупки строки уже со скидкой, <paramref name="listPrice"/> — цена до неё (только для показа).</summary>
    public void SetImportedDiscount(double listPrice)
    {
        if (_isBonus || listPrice <= PurchasePrice + 1e-9 || PurchasePrice <= 0)
            return;
        _listPrice = listPrice;
        _discountPercent = Math.Round((1 - PurchasePrice / listPrice) * 100, 2);
        NotifyDiscount();
    }

    /// <summary>Поле «Сумма строки» (как в бумажной накладной): цена закупки = сумма ÷ количество, до 4 знаков.
    /// Возвращает пустую строку — принято; иначе причину / замечание о копейках для показа кассиру.</summary>
    public string SetLineTotalText(string? text)
    {
        if (Quantity <= 0)
            return Tr.T("Сначала впишите количество", "Адегенде санын жазыңыз", "Enter the quantity first", "Önce miktarı girin", "Avval miqdorni kiriting");
        if (CheckoutValidation.TryParseAmount(text ?? "", out var sum, 2) != CheckoutValidation.AmountParse.Ok || sum <= 0)
            return Tr.T("Сумма не принята — впишите число больше нуля", "Сумма кабыл алынган жок — нөлдөн чоң сан жазыңыз", "Amount not accepted — enter a number above zero",
                "Tutar kabul edilmedi — sıfırdan büyük bir sayı girin", "Summa qabul qilinmadi — noldan katta son kiriting");
        var price = (double)Math.Round((decimal)sum / (decimal)Quantity, ReceivingPricing.PurchaseDecimals, MidpointRounding.AwayFromZero);
        if (price <= 0 || ServerPriceLimits.PurchaseExceeds(price))
            return ServerPriceLimits.PurchaseTooBigText;
        SetPurchaseText(price.ToString("0.####", CultureInfo.CurrentCulture));
        var got = ReceivingPricing.LineTotal(Quantity, PurchasePrice);
        if (Math.Abs(got - sum) < 0.005)
            return "";
        var g = got.ToString("0.00", CultureInfo.CurrentCulture);
        return Tr.T($"Цена за единицу не делится ровно: сумма строки {g}", $"Бирдиктин баасы так бөлүнбөйт: саптын суммасы {g}", $"The unit price does not divide evenly: line amount {g}",
            $"Birim fiyat tam bölünmüyor: satır tutarı {g}", $"Birlik narxi teng bo'linmaydi: qator summasi {g}");
    }

    private void SetPurchaseByDiscount(double price)
    {
        _inDiscountSet = true;
        try
        {
            _purchaseRaw = null;
            PurchasePrice = price;
        }
        finally
        {
            _inDiscountSet = false;
        }
    }

    /// <summary>Цену закупки поменяли не расчётом скидки: «бонус» с ценой больше нуля и «скидка» с другой ценой больше не верны.</summary>
    private void NoteDiscountOnPurchaseChange()
    {
        if (_inDiscountSet)
            return;
        if (_isBonus && _purchasePrice > 0)
        {
            _isBonus = false;
            _priceBeforeBonus = 0;
            NotifyDiscount();
        }
        else if (_discountPercent > 0)
        {
            _listPrice = _discountPercent = 0;
            NotifyDiscount();
        }
    }

    private (bool Bonus, double Before, double List, double Percent) DiscountState() => (_isBonus, _priceBeforeBonus, _listPrice, _discountPercent);

    private void RestoreDiscountState((bool Bonus, double Before, double List, double Percent) s)
    {
        if (DiscountState() == s)
            return;
        (_isBonus, _priceBeforeBonus, _listPrice, _discountPercent) = s;
        NotifyDiscount();
    }

    private void NotifyDiscount()
    {
        OnPropertyChanged(nameof(IsBonus));
        OnPropertyChanged(nameof(DiscountPercent));
        OnPropertyChanged(nameof(ListPrice));
        OnPropertyChanged(nameof(HasDiscount));
        OnPropertyChanged(nameof(DiscountNoteText));
        OnPropertyChanged(nameof(NameSubText));
    }
}
