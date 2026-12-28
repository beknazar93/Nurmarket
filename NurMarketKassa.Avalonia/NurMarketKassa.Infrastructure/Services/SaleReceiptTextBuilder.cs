using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>Чек по УЖЕ ПРОВЕДЁННОЙ продаже — для предпросмотра в «Продажах»/«Финансах»
/// и для повторной печати.
///
/// Зачем отдельно от <see cref="CartReceiptTextBuilder"/>: тот читает корзину, а здесь на входе
/// ответ сервера о продаже, где поля называются иначе (цена — «unit_price», не «price»), и
/// разбирать их умеет <see cref="CartDisplayHelper"/>. Вёрстка строк при этом общая
/// (<see cref="ReceiptLineLayout"/>), поэтому предпросмотр на экране выглядит так же, как то,
/// что выйдет из принтера.
///
/// 2026-09-23: до этого предпросмотр показывал маркированный список вида
/// «• товар — 1 × 95,00 = 95.00» — на чек это не походило совсем, и владелец не мог сверить
/// его с бумажным. Повторная печать при этом строила СВОЙ, третий по счёту формат.</summary>
public static class SaleReceiptTextBuilder
{
    /// <summary>Собирает текст чека.</summary>
    /// <param name="saleJson">Ответ сервера о продаже.</param>
    /// <param name="receiptNumber">Номер чека в том виде, в каком его показывает список продаж.</param>
    /// <param name="discount">Скидка по чеку (включая оплату бонусами), уже посчитанная вызывающим.</param>
    /// <param name="total">Итог к оплате. Если null — считается как сумма строк минус скидка.</param>
    /// <param name="isReprint">Повторная печать: на бумаге это обязательно помечается.</param>
    public static string Build(
        string? saleJson,
        string? receiptNumber,
        decimal discount,
        decimal? total,
        bool isReprint = false)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(saleJson) ? "{}" : saleJson);
        return Build(doc.RootElement, receiptNumber, discount, total, isReprint);
    }

    /// <summary>Та же сборка, когда ответ сервера уже разобран: вызывающий код обычно
    /// держит JsonElement и повторный разбор строки ему не нужен.</summary>
    public static string Build(
        JsonElement sale,
        string? receiptNumber,
        decimal discount,
        decimal? total,
        bool isReprint = false)
    {
        var w = ReceiptLayout.CharWidth;
        var prefs = UserPreferences.Instance;
        var sb = new StringBuilder(700);
        var compact = ReceiptStyle.IsCompact; // 2026-12-04: вид чека «Компактный» (CompactReceipt); false — копия строка в строку как раньше
        var fiscal = compact ? CompactReceipt.AcceptedFiscal(sale) : null; // фискальные реквизиты — только у принятого чека при включённом фискальном шаблоне
        // 2026-12-04: в компактном чеке все суммы пишутся одинаково («1485.12»), в обычном — как раньше.
        string Amt(decimal v) => compact ? v.ToString("0.00", CultureInfo.InvariantCulture) : v.ToString("N2", CultureInfo.CurrentCulture);

        void Line(string s = "") => sb.Append(s).Append('\n');
        void Dash() => Line(new string('-', w));
        void Mark(string id) => Line(ReceiptTemplateEngine.Section(id)); // 2026-11-21 (редактор чека): метка раздела для движка шаблона

        // 2026-10-16, решение владельца: чек нефискальный (ККМ не подключена) — «Контрольно-кассовый чек»
        // выдавал его за фискальный документ, это риск для магазина перед ГНС.
        Mark(ReceiptTemplate.Title);
        Line(ReceiptLineLayout.Center(fiscal is null ? "Товарный чек" : "Кассовый чек", w));
        Line();

        Mark(ReceiptTemplate.Store);
        if (compact)
            CompactReceipt.StoreHeader(sb, ReceiptHeader.From(prefs), w);
        else
        {
            if (prefs.ShowStoreName)
                foreach (var nameLine in ReceiptLineLayout.WrapCenter($"Маркет - {prefs.StoreName ?? "MARKET PLUS"}", w))
                    Line(nameLine); // 2026-12-28: название по центру (как в предпросмотре), а не слева

            if (prefs.ShowInn && !string.IsNullOrWhiteSpace(prefs.StoreInn))
                Line($"ИНН: {prefs.StoreInn.Trim()}");

            if (prefs.ShowAddress && !string.IsNullOrWhiteSpace(prefs.StoreAddress))
            {
                foreach (var addr in ReceiptLineLayout.WrapCenter(prefs.StoreAddress.Trim(), w))
                    Line(addr);
            }
        }

        // Кассир. В чеке, который печатается сразу после продажи, эта строка есть
        // (CartReceiptTextBuilder), а в предпросмотре и повторной печати её не было — один и
        // тот же чек выглядел по-разному, и по бумаге из «Продаж» нельзя было понять, кто
        // пробил. Берём из самой продажи, если сервер вернул, иначе — текущего кассира.
        Mark(ReceiptTemplate.Meta);
        var cashier = CartDisplayHelper.TryCashierName(sale) ?? PosApp.CurrentUserDisplayName;
        DateTime? soldAt = prefs.ShowDate && Str(sale, "created_at") is { } createdText
                           && DateTime.TryParse(createdText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var created)
            ? created
            : null;
        if (compact)
            CompactReceipt.Meta(sb, receiptNumber, soldAt, cashier, w);
        else if (!string.IsNullOrWhiteSpace(cashier))
            Line($"Кассир - {cashier.Trim()}");

        // Консультант продажи — сервер отдаёт его имя в consultant_display.
        if (sale.ValueKind == JsonValueKind.Object
            && sale.TryGetProperty("consultant_display", out var consultant)
            && consultant.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(consultant.GetString()))
            Line($"Консультант - {consultant.GetString()!.Trim()}");

        if (!compact && !string.IsNullOrWhiteSpace(receiptNumber))
            Line($"Чек №: {receiptNumber.Trim()}");

        // 2026-09-25: дата, время, способ оплаты, «Внесено/Сдача» и долг — как в чеке, который
        // печатается сразу при продаже (CartReceiptTextBuilder). Раньше в предпросмотре и
        // повторной печати их не было, и один и тот же чек на бумаге выглядел по-разному.
        if (!compact && soldAt is { } sold)
        {
            Line($"Дата - {sold:dd.MM.yyyy}");
            Line($"Время - {sold:HH:mm}");
        }

        if (Str(sale, "client_name") is { } client)
            Line($"Клиент - {client}");

        Dash();

        Mark(ReceiptTemplate.Items);
        // Позиции. Сумму строки берём ту же, что показывает список: пересчёт qty × price заново
        // разошёлся бы со строкой при скидке на позицию или при пакетной продаже.
        decimal linesTotal = 0;
        var lineCount = 0; // 2026-11-02 (К3-07)
        var anyWeighed = false;
        List<SerialRecord>? serialRecords = null; // 2026-11-12 (ЭЛ3): читается из журнала один раз, и только в сфере «Электроника»
        var compactItems = compact ? CartDisplayHelper.EnumerateSaleLineItems(sale).Select(CompactItem).ToList() : null;
        if (compactItems != null)
            CompactReceipt.ItemsHeader(sb, compactItems, w);
        foreach (var line in CartDisplayHelper.EnumerateSaleLineItems(sale))
        {
            lineCount++;
            anyWeighed |= CartDisplayHelper.LineMustWeigh(line);
            var name = CartDisplayHelper.ItemTitle(line); // 2026-11-21: название товара + variant_name
            var qty = CartDisplayHelper.LineQuantity(line);
            var price = (decimal)CartDisplayHelper.UnitPrice(line);
            var sum = CartDisplayHelper.LineTotal(line);

            if (!decimal.TryParse(sum, NumberStyles.Any, CultureInfo.InvariantCulture, out var sumDec))
                sumDec = (decimal)qty * price;
            linesTotal += sumDec;

            // Название целиком с переносом — обрезать нельзя, кассир по нему сверяет товар.
            // 2026-11-27 (чек Умага): штрихкод товара по опции «Печатать штрихкод товара в чеке» (выключена — строка прежняя).
            foreach (var part in ReceiptItemBarcode.NameLines(compact ? $"{lineCount}. {name}" : name, ReceiptItemBarcode.ForLine(line), w, ReceiptLineLayout.WrapLeft))
                Line(part);

            if (compactItems != null)
                CompactReceipt.ItemRow(sb, compactItems[lineCount - 1], compactItems, w);
            else
                foreach (var part in ReceiptLineLayout.FormatItemBlock(
                             $"{qty.ToString("0.###", CultureInfo.InvariantCulture)} x {price:N2}",
                             sumDec.ToString("N2", CultureInfo.CurrentCulture),
                             w))
                {
                    Line(part);
                }

            // 2026-11-12 (ЭЛ3, сфера «Электроника»): серийники и гарантия этой продажи из журнала кассы (повторная печать с сервера); у других сфер — ничего.
            // 2026-11-13 (сервер sn1311): сервер вернул serial_numbers / warranty_until строки — печатаем их; нет (старый сервер, флаг выключен) — журнал кассы, как раньше.
            if (ElectronicsProfile.IsActive)
            {
                var fromServer = WarrantyCard.ItemLinesFromServer(line, w);
                foreach (var serialLine in fromServer.Count > 0
                             ? fromServer
                             : WarrantyCard.ItemLinesFromRecords(
                                 serialRecords ??= SerialJournal.ForSale(Str(sale, "id")), CartDisplayHelper.TryProductId(line), name, w))
                    Line(serialLine);
            }

            // 2026-11-20 (Автозапчасти, часть Б): «Гарантия N дн.» под позицией; у других сфер null — чек прежний.
            if (AutoPartsRules.WarrantyLine(CartDisplayHelper.TryProductId(line)) is { } autoPartsWarranty)
                Line(autoPartsWarranty);
        }

        Dash();

        var due = total ?? linesTotal - discount;
        Mark(ReceiptTemplate.Totals);

        // Скидка приходит от сервера отдельным числом, но попасть в чек она могла двумя
        // разными путями, и от этого зависит, что считать строкой «Сумма».
        //
        // 1) Обычный путь: сервер принял скидку на весь чек. Цены позиций остались полными,
        //    итог уже уменьшен: сумма строк − скидка = итог.
        // 2) Наш обходной путь: скидку суммой сервер у кассира отбивает ошибкой 500, поэтому
        //    касса раскладывает её по позициям. Цены строк тогда УЖЕ уменьшены, и сумма строк
        //    равна итогу.
        //
        // Во втором случае показывать «Сумма = сумма строк» нельзя: получался чек, где
        // «Сумма 6 114,70 / Скидка −15,00 / ИТОГО 6 114,70» — скидка есть, а итог от неё не
        // изменился. Правильная «Сумма» там — итог ПЛЮС скидка, то есть цена до скидки.
        // 2026-11-02 (К3-07): разность «итог − (сумма строк − скидка)» на копейки — округление весовых (сервер округляет их сумму вниз, а строки
        // показывает половиной вверх). Печатаем отдельной строкой, чтобы сумма строк + округление − скидка = итог.
        var rounding = CartTotalsCalculator.SaleRoundingAdjustment(linesTotal, discount, due, lineCount);
        var roundingLabel = anyWeighed ? "Округление весовых" : "Округление";
        void RoundingLine() =>
            Line(ReceiptLineLayout.FormatLabelAmount(
                roundingLabel, (rounding < 0 ? "-" : "+") + Amt(Math.Abs(rounding)), w));

        if (discount > 0.005m)
        {
            decimal? subtotal = null;
            // 2026-11-02: сначала «цены строк уже со скидкой» (путь 2): иначе допуск на округление принял бы за путь 1 чек со скидкой в копейку.
            if (Math.Abs(linesTotal - due) < 0.01m)
                subtotal = due + discount;             // путь 2
            else if (Math.Abs(linesTotal - discount - due) <= 0.01m * Math.Max(1, lineCount) + 0.001m)
                subtotal = linesTotal;                 // путь 1 (с допуском на округление весовых — копейка на строку)

            // Если не сходится ни так, ни так — печатаем только итог. Три числа, которые
            // противоречат друг другу, хуже одного честного.
            if (subtotal is { } sum)
            {
                Line(ReceiptLineLayout.FormatLabelAmount(
                    compact ? "Итого без скидки:" : "Сумма", compact ? ReceiptLineLayout.WithSom(Amt(sum)) : Amt(sum), w));
                Line(ReceiptLineLayout.FormatLabelAmount(
                    compact ? "Ваша скидка:" : "Скидка", compact ? ReceiptLineLayout.WithSom("-" + Amt(discount)) : "-" + Amt(discount), w));
                if (rounding != 0m && subtotal == linesTotal)
                    RoundingLine();
            }
        }
        else if (rounding != 0m)
            RoundingLine();

        var paymentStart = sb.Length; // 2026-12-04: у компактного чека всё про оплату переносится под «ИТОГО»
        var method = (Str(sale, "payment_method") ?? "").ToLowerInvariant();
        // 2026-10-27 (аудит кассы, С-6, С-15): копия чека после возврата печаталась с «Внесено/Сдача», которые сервер уже пересчитал
        // (70,59 / 20,19 вместо 100 / 28,60), и без пометки «возврат»; смешанная — без долей нал/безнал. Берём то, что касса записала
        // при оплате (SaleReturnLedger); записи нет — «Внесено/Сдача» после возврата не печатаем, лучше пусто, чем выдуманные цифры.
        var saleLedger = SaleReturnLedger.Get(Str(sale, "id"));
        var saleStatus = (Str(sale, "status") ?? "").ToLowerInvariant();
        var fullyReturned = saleStatus is "canceled" or "cancelled" or "returned" or "refunded";
        var anyReturn = fullyReturned || saleStatus == "partially_returned" || saleLedger is { Refunds.Count: > 0 };
        var received = Money(sale, "cash_received");
        decimal? serverChange = Money(sale, "change");
        var paidTotal = due;
        if (anyReturn)
        {
            if (saleLedger is { Total: > 0m } known && known.Received is > 0m)
            {
                received = known.Received;
                serverChange = known.Change;
                paidTotal = known.Total;
            }
            else
            {
                received = null;
                serverChange = null;
            }
        }

        // 2026-12-04: компактный чек — «Оплачено / Сдача» одной строкой вместо «Способ оплаты», «Внесено» и «Сдача»; чего не знаем — не печатаем.
        var compactPaid = compact && ((method == "cash" && received is > 0)
                                      || (CompactReceipt.IsNonCash(method) && !anyReturn)
                                      || (method is "mixed" or "split" && saleLedger is { Total: > 0m } paidParts && paidParts.PaidCash + paidParts.PaidNonCash > 0.005m));
        if (CartReceiptTextBuilder.FormatPaymentMethodLine(method) is { } methodLine && !compactPaid)
            sb.Insert(paymentStart, methodLine + "\n");

        if (compactPaid)
        {
            if (method == "cash")
                CompactReceipt.Paid(sb, received!.Value, serverChange ?? Math.Max(0, received.Value - paidTotal), received.Value, null, w);
            else if (CompactReceipt.IsNonCash(method))
                CompactReceipt.Paid(sb, due, 0m, null, due, w);
            else
                CompactReceipt.Paid(sb, saleLedger!.PaidCash + saleLedger.PaidNonCash, null, saleLedger.PaidCash, saleLedger.PaidNonCash, w);
        }
        else if (method == "cash" && received is > 0)
        {
            Line(ReceiptLineLayout.FormatLabelAmount(
                "Внесено", ReceiptLineLayout.WithSom(Amt(received.Value)), w));
            var change = serverChange ?? Math.Max(0, received.Value - paidTotal);
            Line(ReceiptLineLayout.FormatLabelAmount(
                "Сдача", ReceiptLineLayout.WithSom(Amt(change)), w));
        }
        if (!compactPaid && method is "mixed" or "split" && saleLedger is { Total: > 0m } mixedLedger && mixedLedger.PaidCash + mixedLedger.PaidNonCash > 0.005m)
        {
            Line(ReceiptLineLayout.FormatLabelAmount(
                "Наличными", ReceiptLineLayout.WithSom(Amt(mixedLedger.PaidCash)), w));
            Line(ReceiptLineLayout.FormatLabelAmount(
                "Безналичными", ReceiptLineLayout.WithSom(Amt(mixedLedger.PaidNonCash)), w));
        }
        if (method == "debt")
        {
            // 2026-10-20, владелец (долг Д5): в копии чека продажи «в долг» — «Оплачено» (если вносили), «В долг», «Вернуть до»
            // или график рассрочки, клиент с телефоном маской. Срок и график у сервера в продаже не хранятся — берём их из
            // журнала кассы (SaleReturnLedger, запись при оплате); нет записи — как раньше, только остаток долга.
            var ledger = SaleReturnLedger.Get(Str(sale, "id"));
            var paidNow = ledger is { Total: > 0m } ? ledger.PaidCash + ledger.PaidNonCash : received ?? 0m;
            if (paidNow > 0.005m)
                Line(ReceiptLineLayout.FormatLabelAmount(
                    "Оплачено", ReceiptLineLayout.WithSom(Amt(paidNow)), w));
            var debtNow = ledger is { Total: > 0m } ? ledger.Debt : Math.Max(0m, due - paidNow);
            Line(ReceiptLineLayout.FormatLabelAmount(
                "В долг", ReceiptLineLayout.WithSom(Amt(debtNow)), w));
            if (ledger is { DebtSchedule.Count: > 1 })
            {
                Line($"Рассрочка: {ledger.DebtSchedule.Count} плат.");
                var no = 0;
                foreach (var p in ledger.DebtSchedule)
                    Line(ReceiptLineLayout.FormatLabelAmount($"{++no}) {p.Date:dd.MM.yyyy}",
                        Amt(p.Amount), w));
            }
            else if (ledger?.DebtDueDate is { } dueDate)
            {
                Line($"Вернуть до: {dueDate:dd.MM.yyyy}");
            }
            if (!CartDisplayHelper.IsSaleFullyReturned(sale) && Money(sale, "remaining_debt") is { } remaining) // 2026-11-01: возвращённый целиком чек — долг 0
            {
                Line(ReceiptLineLayout.FormatLabelAmount(
                    "Остаток долга", ReceiptLineLayout.WithSom(Amt(remaining)), w));
            }
            if (ledger?.ClientPhone is { Length: > 0 } phone && CartReceiptTextBuilder.MaskPhone(phone) is { Length: > 0 } masked)
                Line($"Телефон клиента: {masked}");
        }

        var paymentText = "";
        if (compact)
        {
            paymentText = sb.ToString(paymentStart, sb.Length - paymentStart);
            sb.Length = paymentStart;
        }

        Mark(ReceiptTemplate.Total);
        if (compact)
        {
            CompactReceipt.Total(sb, ReceiptLineLayout.WithSom(due.ToString("0.00", CultureInfo.InvariantCulture)), w);
            Mark(CompactReceipt.PaymentSection);
            Dash();
            if (paymentText.Length > 0)
            {
                sb.Append(paymentText);
                Dash();
            }
        }
        else
            Line(ReceiptLineLayout.FormatLabelAmount(
                "ИТОГО", ReceiptLineLayout.WithSom(due.ToString("N2", CultureInfo.CurrentCulture)), w));

        // 2026-11-20 (Автозапчасти, часть Б): блок «Гарантия и возврат»; у других сфер пусто.
        Mark(ReceiptTemplate.Warranty);
        foreach (var returnLine in AutoPartsRules.ReceiptReturnBlock(w))
            Line(returnLine);

        Mark(ReceiptTemplate.Status);
        if (anyReturn)
        {
            // 2026-10-27 (С-6): чек с возвратом на бумаге помечен; сколько вернули — по журналу кассы (если он есть).
            Line();
            Line(ReceiptLineLayout.Center(fullyReturned ? "ЧЕК ВОЗВРАЩЁН ПОЛНОСТЬЮ" : "ЧАСТИЧНЫЙ ВОЗВРАТ", w));
            if (saleLedger is { Refunds.Count: > 0 } withRefunds)
            {
                Line(ReceiptLineLayout.FormatLabelAmount(
                    "Возвращено", ReceiptLineLayout.WithSom(Amt(withRefunds.Refunded)), w));
                if (!fullyReturned)
                    Line(ReceiptLineLayout.FormatLabelAmount(
                        "Итого после возврата", ReceiptLineLayout.WithSom(Amt(Math.Max(0m, withRefunds.Total - withRefunds.Refunded))), w));
            }
        }

        if (isReprint)
        {
            // Копия отличается от оригинала на бумаге: пометка и когда её напечатали (2026-09-28).
            Line();
            Line(ReceiptLineLayout.Center("ПОВТОРНАЯ ПЕЧАТЬ", w));
            Line(ReceiptLineLayout.Center(DateTime.Now.ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture), w));
        }

        if (compact)
        {
            // 2026-12-04: QR и реквизиты перед благодарностью (у обычного чека благодарность копии добавляет принтерный конвейер — у компактного пишем сами).
            CompactReceipt.AppendRequisites(sb, CompactReceipt.Requisites(receiptNumber,
                Str(sale, "cashbox_name") ?? Str(sale, "cashbox_display"), SaleReceiptCardData.ShiftNo(sale), fiscal));
            Mark(ReceiptTemplate.Footer);
            Line(ReceiptLineLayout.Center("СПАСИБО ЗА ПОКУПКУ!", w));
            return CompactReceipt.Finish(sb.ToString()).TrimEnd('\n');
        }

        return ReceiptTemplateEngine.Apply(sb.ToString()).TrimEnd('\n');
    }

    /// <summary>2026-12-04 (компактный чек): суммы строки проданного чека с сервера — только его поля, ничего не пересчитывается в итоге.</summary>
    private static CompactReceipt.Item CompactItem(JsonElement line)
    {
        var qty = CartDisplayHelper.LineQuantity(line);
        var price = (decimal)CartDisplayHelper.UnitPrice(line);
        if (!decimal.TryParse(CartDisplayHelper.LineTotal(line), NumberStyles.Any, CultureInfo.InvariantCulture, out var net))
            net = (decimal)qty * price;
        var discount = 0m;
        foreach (var key in new[] { "discount_total", "line_discount", "discount" })
            if (Money(line, key) is { } d && d > 0.005m)
            {
                discount = d;
                break;
            }
        return new CompactReceipt.Item($"{qty.ToString("0.###", CultureInfo.InvariantCulture)} x {price.ToString("0.00", CultureInfo.InvariantCulture)}",
            QuantityRules.RoundMoney((decimal)qty * price), discount, net, net.ToString("0.00", CultureInfo.InvariantCulture));
    }

    private static string? Str(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var v)
            && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim()
            : null;

    private static decimal? Money(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var v))
            return null;
        var text = v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };
        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}
