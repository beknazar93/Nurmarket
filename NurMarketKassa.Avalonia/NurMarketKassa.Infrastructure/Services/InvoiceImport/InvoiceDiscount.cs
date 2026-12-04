namespace NurMarketKassa.Services.InvoiceImport;

// 2026-12-03 (проверка по видео клиента Umag 30.11): столбцы «скидка» в накладной раньше пропускались — закупка и долг поставщику выходили
// по цене ДО скидки. Здесь скидка строки применяется к цене и суммам: цена закупки и итог — уже со скидкой; 100 % — бонус (закупка 0).
// Порядок доверия: «Цена со скидкой» → «Сумма со скидкой» → «Скидка %» → «Скидка (сумма)». Непонятное значение не угадывается — строка помечается.

/// <summary>Ячейки скидки одной строки накладной (текстом) и что известно о столбцах.</summary>
public sealed class InvoiceDiscountCells
{
    public string PriceDiscounted { get; init; } = "";
    public bool PriceDiscountedWithVat { get; init; }
    public string SumDiscounted { get; init; } = "";
    public bool SumDiscountedWithVat { get; init; }
    public string Percent { get; init; } = "";
    /// <summary>В заголовке столбца процента есть знак «%»: число меньше 1 — доля (0,1 = 10 %), как у ставки НДС.</summary>
    public bool PercentHeaderHasPercent { get; init; }
    public string Amount { get; init; } = "";
    /// <summary>Столбец суммы подписан «без скидки» / «до скидки» — значит, сумму точно надо уменьшить.</summary>
    public bool SumIsBeforeDiscount { get; init; }
}

public static class InvoiceDiscount
{
    /// <summary>Применить скидку строки. true — цена строки изменилась (или строка стала бонусной).</summary>
    public static bool Apply(InvoiceItem item, InvoiceDiscountCells cells)
    {
        var priceAfter = Number(cells.PriceDiscounted);
        var sumAfter = Number(cells.SumDiscounted);
        var percent = Number(cells.Percent);
        var amount = Number(cells.Amount);
        if (percent is { } p0)
            percent = Math.Abs(p0);
        if (amount is { } a0)
            amount = Math.Abs(a0);
        var qty = item.Quantity;

        // 1. Готовая цена со скидкой.
        if (priceAfter is { } pa && pa >= 0 && (pa > 0 || ZeroMeansBonus(item, percent, sumAfter)))
        {
            if (pa == 0)
                return MakeBonus(item);
            var vatBasis = cells.PriceDiscountedWithVat && item.PriceWithVat is > 0
                           || item.Price is > 0 && item.PriceWithVat is > 0 && pa > item.Price.Value + 0.005 && pa <= item.PriceWithVat.Value + 0.005;
            var before = vatBasis ? item.PriceWithVat : item.Price ?? (cells.PriceDiscountedWithVat ? item.PriceWithVat : null);
            if (before is > 0)
            {
                if (pa > before.Value + 0.005)
                    return Warn(item, Tr.T($"цена со скидкой {Num(pa)} больше обычной {Num(before.Value)} — взята обычная, проверьте", $"арзандатылган баа {Num(pa)} кадимкиден {Num(before.Value)} жогору — кадимкиси алынды, текшериңиз",
                        $"discounted price {Num(pa)} is above the regular {Num(before.Value)} — the regular one is used, check it", $"indirimli fiyat {Num(pa)} normal fiyattan {Num(before.Value)} yüksek — normal fiyat alındı, kontrol edin",
                        $"chegirmali narx {Num(pa)} odatdagidan {Num(before.Value)} yuqori — odatdagisi olindi, tekshiring"));
                return Scale(item, pa / before.Value, cells);
            }
            // Обычной цены в файле нет — цена со скидкой и есть цена.
            if (cells.PriceDiscountedWithVat)
                item.PriceWithVat = pa;
            else
                item.Price = pa;
            ReplaceSums(item, pa, cells.PriceDiscountedWithVat);
            return true;
        }

        // 2. Готовая сумма строки со скидкой.
        if (sumAfter is { } sa && sa > 0 && qty > 0)
        {
            var unit = Math.Round(sa / qty, 4);
            var before = cells.SumDiscountedWithVat ? item.PriceWithVat ?? (item.SumWithVat is > 0 ? item.SumWithVat.Value / qty : null)
                : item.Price ?? (item.Sum is > 0 ? item.Sum.Value / qty : null);
            if (before is > 0)
            {
                if (unit > before.Value + 0.005)
                    return Warn(item, Tr.T($"сумма со скидкой {Num(sa)} больше суммы без скидки — взята обычная цена, проверьте", $"арзандатылган сумма {Num(sa)} арзандатуусуздан чоң — кадимки баа алынды, текшериңиз",
                        $"discounted amount {Num(sa)} is above the undiscounted one — the regular price is used, check it", $"indirimli tutar {Num(sa)} indirimsiz tutardan yüksek — normal fiyat alındı, kontrol edin",
                        $"chegirmali summa {Num(sa)} chegirmasizdan katta — odatdagi narx olindi, tekshiring"));
                if (unit >= before.Value - 0.00005)
                    return false;
                return Scale(item, sa / (before.Value * qty), cells);
            }
            if (cells.SumDiscountedWithVat)
            {
                item.SumWithVat = sa;
                item.PriceWithVat = unit;
            }
            else
            {
                item.Sum = sa;
                item.Price = unit;
            }
            return true;
        }

        // 3. Процент. 4. Сумма скидки.
        var gross = item.Price is > 0 && qty > 0 ? item.Price.Value * qty
            : item.PriceWithVat is > 0 && qty > 0 ? item.PriceWithVat.Value * qty
            : item.Sum is > 0 ? item.Sum : item.SumWithVat;
        var lineSum = item.Price is > 0 ? item.Sum : item.PriceWithVat is > 0 ? item.SumWithVat : null; // сумма из файла рядом с ценой — по ней видно, что значит скидка

        if (percent is > 0)
        {
            var v = percent.Value;
            var hasSign = cells.Percent.Contains('%');
            if (hasSign)
                return v <= 100 ? ByPercent(item, v, cells) : WarnUnclear(item, cells.Percent);

            // Скидка без знака «%»: если сумма строки в файле уже со скидкой — по ней видно, процент это, доля или сомы.
            if (gross is > 0 && lineSum is > 0 && lineSum.Value < gross.Value - Tolerance(gross.Value))
            {
                var tol = Tolerance(gross.Value);
                foreach (var candidate in new[] { v <= 1 ? v * 100 : double.NaN, v <= 100 ? v : double.NaN })
                {
                    if (!double.IsNaN(candidate) && Math.Abs(gross.Value * (1 - candidate / 100) - lineSum.Value) <= tol)
                        return ByPercent(item, candidate, cells);
                }
                if (Math.Abs(gross.Value - v - lineSum.Value) <= tol || qty > 0 && Math.Abs(gross.Value - v * qty - lineSum.Value) <= tol)
                    return Scale(item, lineSum.Value / gross.Value, cells);
            }

            if (v < 1)
                return ByPercent(item, v * 100, cells); // 0,1 в ячейке процента Excel — это 10 %
            if (v <= 100)
            {
                if (!cells.PercentHeaderHasPercent)
                    item.Warnings.Add(Tr.T($"скидка «{Num(v)}» прочитана как {Num(v)} % — проверьте", $"арзандатуу «{Num(v)}» {Num(v)} % деп окулду — текшериңиз",
                        $"discount “{Num(v)}” is read as {Num(v)}% — check it", $"indirim «{Num(v)}» %{Num(v)} olarak okundu — kontrol edin", $"chegirma «{Num(v)}» {Num(v)} % deb o'qildi — tekshiring"));
                return ByPercent(item, v, cells);
            }
            if (!cells.PercentHeaderHasPercent && amount is null)
                return ByAmount(item, v, gross, lineSum, cells); // «Скидка» 150 — это сомы
            return WarnUnclear(item, cells.Percent);
        }

        if (amount is > 0)
            return ByAmount(item, amount.Value, gross, lineSum, cells);

        return false;
    }

    private static bool ByAmount(InvoiceItem item, double amount, double? gross, double? lineSum, InvoiceDiscountCells cells)
    {
        if (gross is not > 0)
            return WarnUnclear(item, Num(amount));
        var g = gross.Value;
        var tol = Tolerance(g);
        // сумма строки в файле уже уменьшена — берём её
        if (lineSum is > 0 && lineSum.Value < g - tol && (Math.Abs(g - amount - lineSum.Value) <= tol || item.Quantity > 0 && Math.Abs(g - amount * item.Quantity - lineSum.Value) <= tol))
            return Scale(item, lineSum.Value / g, cells);
        if (amount > g + tol)
            return Warn(item, Tr.T($"скидка {Num(amount)} больше суммы строки {Num(g)} — не применена, проверьте", $"арзандатуу {Num(amount)} саптын суммасынан {Num(g)} чоң — колдонулган жок, текшериңиз",
                $"discount {Num(amount)} is above the line amount {Num(g)} — not applied, check it", $"indirim {Num(amount)} satır tutarından {Num(g)} büyük — uygulanmadı, kontrol edin",
                $"chegirma {Num(amount)} qator summasidan {Num(g)} katta — qo'llanmadi, tekshiring"));
        if (amount >= g - 0.005)
            return MakeBonus(item);
        return Scale(item, (g - amount) / g, cells);
    }

    private static bool ByPercent(InvoiceItem item, double percent, InvoiceDiscountCells cells) =>
        percent >= 99.995 ? MakeBonus(item) : Scale(item, 1 - percent / 100, cells);

    /// <summary>Уменьшить цену и ещё не уменьшенные суммы строки в <paramref name="factor"/> раз.</summary>
    private static bool Scale(InvoiceItem item, double factor, InvoiceDiscountCells cells)
    {
        if (!(factor > 0) || factor >= 1 - 1e-9)
            return false;
        var qty = item.Quantity;
        var price = item.Price;
        var priceVat = item.PriceWithVat;
        if (price is not > 0 && priceVat is not > 0)
        {
            // Цены за единицу нет, только суммы: уменьшаем, только если столбец прямо подписан «без скидки» — иначе неизвестно, учтена ли она уже.
            if (!cells.SumIsBeforeDiscount)
                return Warn(item, Tr.T("в файле есть скидка, но нет цены за единицу — сумма взята как есть, проверьте цену закупки", "файлда арзандатуу бар, бирок бирдиктин баасы жок — сумма ошол бойдон алынды, сатып алуу баасын текшериңиз",
                    "the file has a discount but no unit price — the amount is taken as is, check the purchase price", "dosyada indirim var ama birim fiyat yok — tutar olduğu gibi alındı, alış fiyatını kontrol edin",
                    "faylda chegirma bor, lekin birlik narxi yo'q — summa o'zicha olindi, xarid narxini tekshiring"));
            item.PriceBeforeDiscount = qty > 0 && item.Sum is > 0 ? Math.Round(item.Sum.Value / qty, 4) : null;
            item.DiscountFactor = factor;
            item.Sum = Money(item.Sum * factor);
            item.SumWithVat = Money(item.SumWithVat * factor);
            item.VatSum = Money(item.VatSum * factor);
            return true;
        }

        var scaledSum = false;
        if (item.Sum is > 0 && qty > 0 && IsUndiscounted(item.Sum.Value, price ?? (priceVat / (1 + (item.VatPercent ?? 0) / 100)), qty))
        {
            item.Sum = Money(item.Sum * factor);
            scaledSum = true;
        }
        if (item.SumWithVat is > 0 && qty > 0)
        {
            var unitWithVat = priceVat ?? (price is > 0 ? price * (1 + (item.VatPercent ?? 0) / 100) : null);
            if (IsUndiscounted(item.SumWithVat.Value, unitWithVat, qty)
                || price is > 0 && item.VatSum is > 0 && IsUndiscounted(item.SumWithVat.Value - item.VatSum.Value, price, qty))
            {
                item.SumWithVat = Money(item.SumWithVat * factor);
                scaledSum = true;
            }
        }
        if (scaledSum)
            item.VatSum = Money(item.VatSum * factor);

        item.PriceBeforeDiscount = price ?? priceVat;
        item.DiscountFactor = factor;
        if (price is > 0)
            item.Price = Math.Round(price.Value * factor, 4);
        if (priceVat is > 0)
            item.PriceWithVat = Math.Round(priceVat.Value * factor, 4);
        return true;
    }

    /// <summary>Обычной цены в файле нет, есть только «цена со скидкой»: суммы, посчитанные не от неё, приводим к ней.</summary>
    private static void ReplaceSums(InvoiceItem item, double unit, bool withVat)
    {
        if (item.Quantity <= 0)
            return;
        var total = Money(unit * item.Quantity);
        if (withVat)
        {
            if (item.SumWithVat is > 0)
                item.SumWithVat = total;
        }
        else if (item.Sum is > 0)
            item.Sum = total;
    }

    private static bool MakeBonus(InvoiceItem item)
    {
        item.PriceBeforeDiscount = item.Price ?? item.PriceWithVat;
        item.IsBonus = true;
        item.Price = 0;
        item.PriceWithVat = null;
        item.Sum = 0;
        item.SumWithVat = null;
        item.VatSum = null;
        item.Warnings.Add(Tr.T("бонус: скидка 100 %, закупка 0", "бонус: арзандатуу 100 %, сатып алуу 0", "bonus: 100% discount, purchase price 0",
            "bonus: %100 indirim, alış 0", "bonus: 100 % chegirma, xarid 0"));
        return true;
    }

    /// <summary>0 в «цене со скидкой» — бонус, только если файл это не опровергает (обычно пустую скидку заполняют нулём).</summary>
    private static bool ZeroMeansBonus(InvoiceItem item, double? percent, double? sumAfter) =>
        percent is >= 99.995 || percent is null && sumAfter is null or 0 && item.Sum is null or 0 && item.SumWithVat is null or 0;

    private static bool IsUndiscounted(double sum, double? unit, double qty) => unit is > 0 && Math.Abs(unit.Value * qty - sum) <= Tolerance(sum);

    private static double Tolerance(double sum) => Math.Max(0.06, Math.Abs(sum) * 0.001);

    private static double? Money(double? v) => v is { } x ? Math.Round(x, 2, MidpointRounding.AwayFromZero) : null;

    private static double? Number(string text) => InvoiceText.ParseNumberOrNull(text);

    private static string Num(double v) => InvoiceText.Num(v);

    private static bool Warn(InvoiceItem item, string text)
    {
        item.Warnings.Add(text);
        return false;
    }

    private static bool WarnUnclear(InvoiceItem item, string value) => Warn(item, Tr.T($"скидка «{value}» не понята — не применена, проверьте цену", $"арзандатуу «{value}» түшүнүксүз — колдонулган жок, бааны текшериңиз",
        $"discount “{value}” is unclear — not applied, check the price", $"indirim «{value}» anlaşılamadı — uygulanmadı, fiyatı kontrol edin", $"chegirma «{value}» tushunarsiz — qo'llanmadi, narxni tekshiring"));
}
