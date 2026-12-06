using SkiaSharp;

namespace NurMarketKassa.Services;

/// <summary>2026-12-05 (жалоба владельца: «новый чек ведь минимальный!»): PDF при включённом «Компактном чеке» — плотный, как печатная компактная лента:
/// шапка по центру, «Чек № · дата · кассир» одной строкой, колонки товара подписаны один раз, ИТОГО по центру, наличные и сдача одной строкой,
/// внизу QR слева и реквизиты справа. Один вид для всех платформ (SkiaSharp). Товарный чек «в долг», оплаты долга и возвраты — теми же плотными строками.</summary>
public static partial class ReceiptSkiaPdf
{
    /// <summary>Байты компактного PDF чека (одна страница шириной 80 мм).</summary>
    public static byte[] RenderCompact(SaleReceiptCardData d)
    {
        var pageW = 80f * MmToPt;
        var margin = 3f * MmToPt;
        var w = pageW - 2 * margin;
        var ops = new List<Action<SKCanvas>>();
        var y = margin;

        void Line(string text, float x, float top, SkText st) => ops.Add(c => SkiaText.Draw(c, text, x, top, st));

        void Center(string text, SkText st)
        {
            foreach (var line in SkiaText.Wrap(text, w, st))
            {
                Line(line, margin + (w - SkiaText.Measure(line, st)) / 2f, y, st);
                y += SkiaText.LineHeight(st);
            }
        }

        void Right(string text, SkText st)
        {
            foreach (var line in SkiaText.Wrap(text, w, st))
            {
                Line(line, margin + w - SkiaText.Measure(line, st), y, st);
                y += SkiaText.LineHeight(st);
            }
        }

        // Слева перенос, справа сумма в первой строке.
        void LeftRight(string left, string right, SkText ls, SkText rs)
        {
            var rw = SkiaText.Measure(right, rs);
            var top = y;
            var yy = y;
            foreach (var line in SkiaText.Wrap(left, Math.Max(w - rw - 6, 20), ls))
            {
                Line(line, margin, yy, ls);
                yy += SkiaText.LineHeight(ls);
            }
            Line(right, margin + w - rw, top, rs);
            y = Math.Max(yy, top + SkiaText.LineHeight(rs));
        }

        // «Подпись …… значение»; не помещаются в одну строку — значение строкой ниже, справа.
        void Pair(string label, string value, uint? color = null)
        {
            var ls = T(8f, false, Soft);
            var vs = T(8f, true, color ?? Ink);
            if (SkiaText.Measure(label, ls) + SkiaText.Measure(value, vs) + 6 <= w)
            {
                LeftRight(label, value, ls, vs);
                return;
            }
            foreach (var line in SkiaText.Wrap(label, w, ls))
            {
                Line(line, margin, y, ls);
                y += SkiaText.LineHeight(ls);
            }
            if (value.Length > 0)
                Right(value, vs);
        }

        // Короткие части в одну строку по центру, пока помещаются.
        void Parts(IEnumerable<string> parts, SkText st)
        {
            var line = "";
            foreach (var part in parts)
            {
                if (line.Length > 0 && SkiaText.Measure(line + " · " + part, st) <= w)
                {
                    line += " · " + part;
                    continue;
                }
                if (line.Length > 0)
                    Center(line, st);
                line = part;
            }
            if (line.Length > 0)
                Center(line, st);
        }

        void Rule()
        {
            y += 2;
            var yy = y;
            ops.Add(c =>
            {
                using var dash = SKPathEffect.CreateDash(new[] { 2.5f, 2f }, 0);
                using var p = new SKPaint { Color = new SKColor(Soft), StrokeWidth = 0.6f, Style = SKPaintStyle.Stroke, PathEffect = dash };
                c.DrawLine(margin, yy, margin + w, yy, p);
            });
            y += 3;
        }

        // QR слева, подпись и реквизиты справа. QR не построился — только строки.
        void QrBlock(string url, string caption, IReadOnlyList<string> requisites)
        {
            y += 4;
            ZXing.Common.BitMatrix? matrix = null;
            try { matrix = QrPngWriter.Encode(url, 0); }
            catch (Exception ex) { PosLogger.Log($"QR для PDF не построен: {ex.GetType().Name}", "WARNING"); }
            var side = matrix is null ? 0f : 26f * MmToPt;
            var x = margin + (matrix is null ? 0 : side + 5);
            var column = margin + w - x;
            var top = y;
            if (matrix is { } m)
            {
                var cell = side / m.Width;
                ops.Add(c =>
                {
                    using var black = new SKPaint { Color = SKColors.Black, IsAntialias = false };
                    for (var row = 0; row < m.Height; row++)
                        for (var col = 0; col < m.Width; col++)
                            if (m[col, row])
                                c.DrawRect(x - side - 5 + col * cell, top + row * cell, cell, cell, black);
                });
            }
            var yy = top + (matrix is null ? 0 : 4);
            foreach (var (text, st) in new[] { (caption, T(7.5f, true)) }.Concat(requisites.Select(r => (r, T(7f)))).Append((url, T(6f, false, Soft))))
                foreach (var line in SkiaText.Wrap(text, column, st))
                {
                    Line(line, x, yy, st);
                    yy += SkiaText.LineHeight(st);
                }
            y = Math.Max(yy, top + side);
        }

        // Шапка
        Center(d.Shop, T(10.5f, true));
        if (d.Inn.Length > 0)
            Center(Tr.T("ИНН ", "ИНН ", "TIN ", "VKN ", "STIR ") + d.Inn, T(7f, false, Soft));
        if (d.Address.Length > 0)
            Center(d.Address, T(7f, false, Soft));
        Center(d.Title, T(7.5f, true));

        var cashbox = d.Cashbox.Length > 0 ? Tr.T("Касса: ", "Касса: ", "Till: ", "Kasa: ", "Kassa: ") + d.Cashbox : "";
        var shift = d.Shift.Length > 0 ? Tr.T("Смена №", "Смена №", "Shift №", "Vardiya №", "Smena №") + d.Shift : "";
        var meta = new List<string> { Tr.T("Чек №", "Чек №", "Receipt №", "Fiş №", "Chek №") + d.NumberText };
        if (d.DateTimeText.Length > 0) meta.Add(d.DateTimeText);
        if (d.Cashier.Length > 0) meta.Add(Tr.T("Кассир: ", "Кассир: ", "Cashier: ", "Kasiyer: ", "Kassir: ") + d.Cashier);
        if (d.QrUrl is null) // с QR касса и смена стоят справа от него
        {
            if (cashbox.Length > 0) meta.Add(cashbox);
            if (shift.Length > 0) meta.Add(shift);
        }
        Parts(meta, T(7.5f));
        if (d.Client.Length > 0) Parts(new[] { Tr.T("Покупатель: ", "Сатып алуучу: ", "Customer: ", "Müşteri: ", "Xaridor: ") + d.Client }, T(7.5f));
        if (d.Consultant.Length > 0) Parts(new[] { Tr.T("Консультант: ", "Консультант: ", "Consultant: ", "Danışman: ", "Maslahatchi: ") + d.Consultant }, T(7.5f));
        Rule();

        // Товары: колонки подписаны один раз
        LeftRight(Tr.T("№ Товар / кол-во × цена", "№ Товар / саны × баасы", "№ Item / qty × price", "№ Ürün / adet × fiyat", "№ Tovar / soni × narxi"),
            Tr.T("Сумма", "Сумма", "Amount", "Tutar", "Summa"), T(7f, false, Soft), T(7f, false, Soft));
        var n = 0;
        foreach (var l in d.Lines)
        {
            n++;
            var name = T(8f, true);
            foreach (var line in SkiaText.Wrap($"{n}. {l.Name}", w, name))
            {
                Line(line, margin, y, name);
                y += SkiaText.LineHeight(name);
            }
            var qty = l.Discount is { Length: > 0 } ? l.QtyPrice + " · " + l.Discount : l.QtyPrice;
            LeftRight(qty, l.Total, T(8f, false, l.Discount is { Length: > 0 } ? Ink : Soft), T(8f, true));
            if (l.Returned is { Length: > 0 })
                Right(l.Returned, T(7f, false, Warn));
        }
        Rule();

        foreach (var r in d.BeforeTotal)
            Pair(r.Label, r.Value, r.Accent == 2 ? Red : null);
        y += 2;
        Center(d.TotalLabel + ": " + d.TotalText, T(13f, true));
        y += 2;
        for (var i = 0; i < d.Payment.Count; i++)
        {
            var r = d.Payment[i];
            // «Наличными 500 … Сдача: 70» — одной строкой, как на компактной ленте
            if (i + 1 < d.Payment.Count && d.Payment[i + 1] is { Accent: 3 } change)
            {
                var st = T(8f, true);
                var left = r.Label + ": " + r.Value;
                var right = change.Label + ": " + change.Value;
                if (SkiaText.Measure(left, st) + SkiaText.Measure(right, st) + 10 <= w)
                {
                    LeftRight(left, right, st, st);
                    i++;
                    continue;
                }
            }
            Pair(r.Label, r.Value, r.Accent == 1 ? Warn : null);
        }

        if (d.Returns.Count > 0)
        {
            Rule();
            foreach (var line in SkiaText.Wrap(d.ReturnsCaption, w, T(8f, true, Warn)))
            {
                Line(line, margin, y, T(8f, true, Warn));
                y += SkiaText.LineHeight(T(8f, true, Warn));
            }
            foreach (var r in d.Returns)
                Pair(r.Label.Trim(), r.Value);
        }
        if (d.OfflineNote.Length > 0)
            Center(d.OfflineNote, T(6.5f, false, Warn));

        if (d.QrUrl is { } url)
            QrBlock(url, Tr.T("Электронный чек", "Электрондук чек", "E-receipt", "E-fiş", "Elektron chek"),
                new[] { cashbox, shift }.Where(x => x.Length > 0).ToList());
        if (d.ShowShopQr)
            QrBlock(d.ShopQrUrl!, StorefrontLink.Caption, Array.Empty<string>());

        y += 4;
        Center(Tr.T("Спасибо за покупку!", "Сатып алганыңыз үчүн рахмат!", "Thank you for your purchase!", "Alışveriş için teşekkürler!", "Xaridingiz uchun rahmat!"), T(8f, true));

        return Page(pageW, y + margin, ops);
    }
}
