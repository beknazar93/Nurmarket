using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace NurMarketKassa.Services;

public static class CartReceiptTextBuilder
{
    private static int W => ReceiptLayout.CharWidth;

    /// <param name="receiptTime">Время продажи для строк «Дата/Время»; null — сейчас (чек при оплате).</param>
    /// <param name="isReprint">Копия из «Истории чеков» (2026-09-27): внизу отметка
    /// «(повторная печать)», как у копии из «Продаж» (SaleReceiptTextBuilder).</param>
    public static string BuildSimpleReceipt(
        string cartJson,
        string? offlineNote = null,
        string? paymentMethodKey = null,
        string? cashReceived = null,
        DateTime? receiptTime = null,
        bool isReprint = false)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(cartJson) ? "{}" : cartJson);
            var root = doc.RootElement;
            var sb = new StringBuilder(900);

            void Line(string s = "") { sb.Append(s); sb.Append('\n'); }
            void Dash() => Line(new string('-', W));
            void Blank() => Line();
            // 2026-11-21 (редактор чека): метка начала раздела — по ней движок шаблона переставляет и оформляет блоки (по умолчанию метки просто убираются).
            void Mark(string id) => Line(ReceiptTemplateEngine.Section(id));

            // ─── Header ───────────────────────────────────────────────
            // 2026-09-21, по просьбе владельца: формат как у формального ККМ-чека — заголовок
            // "Контрольно-кассовый чек", явные подписи "Маркет"/"Кассир"/"Дата"/"Время" вместо
            // одной строки "Дата: ...". Кассир — из текущей сессии (PosApp.CurrentUserDisplayName,
            // тот же источник, что уже используют аудит/история списаний).
            var prefs = UserPreferences.Instance;
            var head = ReceiptSample.HeaderOverride ?? ReceiptHeader.From(prefs); // 2026-12-28: пробная печать — из полей настроек
            var store = head.StoreName ?? "MARKET PLUS";
            var compact = ReceiptStyle.IsCompact; // 2026-12-04: вид чека «Компактный» (CompactReceipt); false — чек строка в строку как раньше

            // 2026-10-16, решение владельца: чек нефискальный — заголовок «Товарный чек» вместо
            // «Контрольно-кассовый чек» (тот выдавал чек за фискальный документ — риск перед ГНС).
            Mark(ReceiptTemplate.Title);
            Line(ReceiptLineLayout.Center("Товарный чек", W));
            Blank();

            Mark(ReceiptTemplate.Store);
            if (compact)
                CompactReceipt.StoreHeader(sb, head, W);
            else
            {
                if (head.ShowStoreName)
                    foreach (var nameLine in ReceiptLineLayout.WrapCenter($"Маркет - {store}", W))
                        Line(nameLine); // 2026-12-28: название по центру (как в предпросмотре), а не слева

                if (head.ShowInn && !string.IsNullOrWhiteSpace(head.StoreInn))
                    Line($"ИНН: {head.StoreInn.Trim()}");

                if (head.ShowAddress && !string.IsNullOrWhiteSpace(head.StoreAddress))
                {
                    foreach (var addrLine in ReceiptLineLayout.WrapCenter(head.StoreAddress.Trim(), W))
                        Line(addrLine);
                }
            }

            Mark(ReceiptTemplate.Meta);
            var cashierName = PosApp.CurrentUserDisplayName;
            var receiptNo = TryReceiptNumber(root);
            var printedNo = head.ShowReceiptNumber && !string.IsNullOrEmpty(receiptNo) ? PrettyReceiptNumber(receiptNo) : null;
            if (compact)
                CompactReceipt.Meta(sb, printedNo, head.ShowDate ? receiptTime ?? DateTime.Now : null, cashierName, W);
            else if (!string.IsNullOrWhiteSpace(cashierName))
                Line($"Кассир - {cashierName.Trim()}");

            // Консультант продажи (сфера «Одежда») — PosCheckoutService кладёт его имя в снимок.
            if (root.TryGetProperty("consultant_display", out var consultant)
                && consultant.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(consultant.GetString()))
                Line($"Консультант - {consultant.GetString()!.Trim()}");

            if (!compact && printedNo != null)
                Line($"Чек №: {printedNo}");

            if (!compact && head.ShowDate)
            {
                var now = receiptTime ?? DateTime.Now;
                Line($"Дата - {now:dd.MM.yyyy}");
                Line($"Время - {now:HH:mm}");
            }

            if (!string.IsNullOrWhiteSpace(offlineNote))
            {
                Mark(ReceiptTemplate.Notes);
                Blank();
                Dash();
                Line(ReceiptLineLayout.Center("!! " + offlineNote.Trim() + " !!", W));
                Dash();
            }
            else
            {
                Dash();
                Mark(ReceiptTemplate.Notes);
            }
            Blank();

            // ─── 2026-10-06, владелец: прокат и долг — крупной надписью и с условиями ───────
            // «в чек при аренде/прокате — с надписью ПРОКАТ: сумма за день, итог, дата от и до, штраф за просрочку;
            // и в долге тоже». Условия проката — RentalReceiptInfoStore, срок долга — снимок (debt_due_date).
            var when = receiptTime ?? DateTime.Now;
            var rentals = CartDisplayHelper.EnumerateItems(root)
                .Select(it => (Info: RentalReceiptInfoStore.FromLineName(CartDisplayHelper.ItemName(it), when), Total: LineTotalDouble(it)))
                .Where(x => x.Info != null)
                // Условий на этой кассе нет (прокат оформлен на другой) — итог из строки чека, цена за сутки — итог / сутки.
                .Select(x => x.Info!.Total > 0.004 || x.Total <= 0.004
                    ? x.Info!
                    : x.Info! with { Total = x.Total, PricePerDay = x.Info!.Days > 0 ? Math.Round(x.Total / x.Info!.Days, 2) : 0 })
                .GroupBy(x => x.Number)
                .Select(g => g.First())
                .ToList();
            foreach (var rental in rentals)
                AppendRentalBlock(sb, rental);
            var isDebtSale = (paymentMethodKey ?? "").Trim().StartsWith("debt", StringComparison.OrdinalIgnoreCase);
            if (isDebtSale)
            {
                Line(ReceiptLineLayout.Center("*** ПРОДАЖА В ДОЛГ ***", W));
                Blank();
            }

            // ─── Items ────────────────────────────────────────────────
            Mark(ReceiptTemplate.Items);
            if (prefs.ShowItems)
            {
                var compactItems = compact ? CartDisplayHelper.EnumerateItems(root).Select(CompactItem).ToList() : null;
                if (compactItems != null)
                    CompactReceipt.ItemsHeader(sb, compactItems, W);
                else
                {
                    Line("Товарный чек:");
                    Blank();
                }
                int itemIndex = 0;
                foreach (var it in CartDisplayHelper.EnumerateItems(root))
                {
                    itemIndex++;
                    var name = CartDisplayHelper.ItemTitle(it).Trim(); // 2026-11-21: название товара + variant_name
                    var qty = CartDisplayHelper.LineQuantity(it);
                    var unitPrice = CartDisplayHelper.UnitPrice(it);
                    var lineTotal = LineTotalDouble(it);
                    var isWeight = CartDisplayHelper.LineMustWeigh(it);

                    // 2026-10-26 (ХМ2): дробная строка «Хозтоваров» (2.5 м) печатается как есть, а не «3»; иначе прежнее qty.ToString("0").
                    var qtyStr = isWeight || QuantityRules.IsFractionalLine(it) ? FormatQty(qty) : qty.ToString("0");
                    var unitStr = FormatMoney(unitPrice);
                    var totalStr = FormatMoney(lineTotal);

                    // 2026-11-27 (чек Умага): штрихкод товара — «Название [код]» или отдельной строкой (опция «Печатать штрихкод товара в чеке», по умолчанию выключена — строки как раньше).
                    foreach (var line in ReceiptItemBarcode.NameLines(compact ? $"{itemIndex}. {name}" : name, ReceiptItemBarcode.ForLine(it), W, WrapText))
                        Line(line);

                    if (compactItems != null)
                        CompactReceipt.ItemRow(sb, compactItems[itemIndex - 1], compactItems, W);
                    else
                        foreach (var itemLine in ReceiptLineLayout.FormatItemBlock($"{qtyStr} x {unitStr}", totalStr, W))
                            Line(itemLine);

                    // 2026-11-12 (ЭЛ3, сфера «Электроника»): серийный номер / IMEI и «Гарантия до» под строкой товара; у других сфер — ничего.
                    foreach (var serialLine in WarrantyCard.ItemLines(it, receiptTime ?? DateTime.Now, W))
                        Line(serialLine);
                    // 2026-11-20 (Автозапчасти, часть Б): «Гарантия N дн.» под позицией; у других сфер null — чек прежний.
                    if (AutoPartsRules.WarrantyLine(CartDisplayHelper.TryProductId(it)) is { } autoPartsWarranty)
                        Line(autoPartsWarranty);

                    // 2026-10-02: вариант по акции — обычная цена и сумма скидки (цену считает сервер).
                    if (CartDisplayHelper.VariantBasePrice(it) is { } promoBase)
                        AppendStackedAmountLine(sb, $"АКЦИЯ, было {FormatMoney(promoBase)}:", "-" + FormatMoney((promoBase - unitPrice) * qty));

                    Blank();

                    var disc = TryLineDiscount(it);
                    // 2026-11-27 (акции v2): разбор скидки строки — «АКЦИЯ «2+1»: -123.00», «СКИДКА КАССИРА: -5.00» (источник скидки виден на чеке).
                    var promoParts = PromoReceiptParts(it);
                    if (promoParts.Count > 0)
                        foreach (var (label, amount) in promoParts)
                            AppendStackedAmountLine(sb, label, "-" + FormatMoney((double)amount));
                    else if (disc > 1e-6 && !compact) // 2026-12-04: у компактного чека скидка строки — в самой строке суммы
                        AppendStackedAmountLine(sb, "СКИДКА:", "-" + FormatMoney(disc));
                }

                if (itemIndex == 0)
                    Line(ReceiptLineLayout.Center("(НЕТ ПОЗИЦИЙ)", W));

                Blank();
                Dash();
                Blank();
            }

            // ─── Итоги и оплата (внизу чека, перед «Спасибо») ─────────
            Mark(ReceiptTemplate.Totals);
            var totals = CartTotalsCalculator.Calculate(root);
            // 2026-11-02 (К3-07): сумма строк на чеке + округление = подытог (сервер округляет сумму весовых вниз, строки показывает половиной вверх).
            // Печать чека на русском (как весь остальной текст этого построителя); на экране подпись — на 5 языках.
            if (prefs.ShowItems && totals.RoundingAdjustment != 0m)
                AppendStackedAmountLine(sb, (totals.HasWeighedLines ? "ОКРУГЛЕНИЕ ВЕСОВЫХ:" : "ОКРУГЛЕНИЕ:"),
                    (totals.RoundingAdjustment < 0 ? "-" : "+") + FormatMoney((double)Math.Abs(totals.RoundingAdjustment)));
            if (compact)
            {
                if (totals.LineDiscounts > 1e-6 || totals.OrderDiscount > 1e-6)
                {
                    AppendStackedAmountLine(sb, "Итого без скидки:", FormatMoney(totals.Subtotal));
                    AppendStackedAmountLine(sb, "Ваша скидка:", "-" + FormatMoney(totals.LineDiscounts + totals.OrderDiscount));
                }
            }
            else
            {
                if (totals.LineDiscounts > 1e-6)
                    AppendStackedAmountLine(sb, "СКИДКА ПОЗИЦИЙ:", "-" + FormatMoney(totals.LineDiscounts));
                if (totals.OrderDiscount > 1e-6)
                    AppendStackedAmountLine(sb, "СКИДКА НА ЧЕК:", "-" + FormatMoney(totals.OrderDiscount));
                if (totals.LineDiscounts > 1e-6 || totals.OrderDiscount > 1e-6)
                    AppendStackedAmountLine(sb, "ПРОМЕЖУТОЧНЫЙ ИТОГ:", FormatMoney(totals.Subtotal));
            }

            // 2026-12-21 (ревью денег В-2): продажа проведена по итогу сервера (акция сервера, копейки) — разница отдельной строкой, «ИТОГО» = проведённая сумма.
            // 2026-12-22 (аудит №2, Д-1): покупателю — без слова «сервер»: скидка больше 1 сом — «СКИДКА ПО АКЦИИ», копейки и надбавка — «ОКРУГЛЕНИЕ» (чек остаётся на русском — решение владельца).
            if (totals.ServerTotalDiff != 0m)
                AppendStackedAmountLine(sb, totals.ServerTotalDiff <= -1m ? "СКИДКА ПО АКЦИИ:" : "ОКРУГЛЕНИЕ:",
                    (totals.ServerTotalDiff < 0 ? "-" : "+") + FormatMoney((double)Math.Abs(totals.ServerTotalDiff)));

            var pm = (paymentMethodKey ?? "").Trim().ToLowerInvariant();
            // 2026-10-04, клиент: предоплата долга — как её принял кассир (наличными/безналом) — видна и в чеке.
            // PosCheckoutService передаёт «debt-noncash» / «debt-cash», для остального это обычный «debt».
            string? debtPrepaymentLabel = pm switch
            {
                "debt-noncash" => "ВНЕСЕНО БЕЗНАЛОМ:",
                "debt-cash" => "ВНЕСЕНО НАЛИЧНЫМИ:",
                _ => null,
            };
            if (pm.StartsWith("debt-", StringComparison.Ordinal))
                pm = "debt";
            var paymentStart = sb.Length; // 2026-12-04: у компактного чека всё про оплату переносится под «ИТОГО»
            var cash = ParseMoneyOrNull(cashReceived);
            var compactPaid = compact && pm != "debt"
                              && (CompactReceipt.IsNonCash(pm) || (pm is "cash" or "mixed" && cash.HasValue));
            var paymentMethodLine = FormatPaymentMethodLine(pm);
            if (paymentMethodLine != null && !compactPaid)
                Line(paymentMethodLine);

            if (compactPaid)
            {
                var due = totals.TotalDueMoney;
                if (pm is "cash")
                    CompactReceipt.Paid(sb, (decimal)cash!.Value, CartTotalsCalculator.CalculateChange((decimal)cash.Value, totals.TotalDueMoney), (decimal)cash.Value, null, W);
                else if (pm is "mixed")
                    CompactReceipt.Paid(sb, due, null, (decimal)cash!.Value, Math.Max(0m, due - (decimal)cash.Value), W);
                else
                    CompactReceipt.Paid(sb, due, 0m, null, due, W);
                if (pm is "cash" && BazaarCurrencies.FromCart(root) is { } compactFx)
                    foreach (var part in WrapText($"Принято {compactFx.AmountCurrency.ToString("0.##", CultureInfo.InvariantCulture)} {compactFx.Currency} по курсу {compactFx.Rate.ToString("0.####", CultureInfo.InvariantCulture)}", W))
                        Line(part);
            }
            else if (pm is "mixed" && cash.HasValue)
            {
                // 2026-09-25: у смешанной оплаты cashReceived — только наличная часть; раньше она
                // печаталась как «ВНЕСЕНО», и по чеку нельзя было понять, где безнал.
                AppendStackedAmountLine(sb, "НАЛИЧНЫМИ:", FormatMoney(cash.Value));
                AppendStackedAmountLine(sb, "БЕЗНАЛИЧНЫМИ:", FormatMoney(Math.Max(0, totals.TotalDue - cash.Value)));
            }
            else if (pm is "debt")
            {
                // 2026-10-20, владелец (долг Д5): «Оплачено» — только если клиент что-то внёс (без «ВНЕСЕНО: 0.00»), «В долг»,
                // «Вернуть до» / график, клиент — имя и телефон маской.
                if (cash is > 0.005)
                    AppendStackedAmountLine(sb, debtPrepaymentLabel switch
                    {
                        "ВНЕСЕНО БЕЗНАЛОМ:" => "ОПЛАЧЕНО БЕЗНАЛОМ:",
                        "ВНЕСЕНО НАЛИЧНЫМИ:" => "ОПЛАЧЕНО НАЛИЧНЫМИ:",
                        _ => "ОПЛАЧЕНО:",
                    }, FormatMoney(cash.Value));
                AppendStackedAmountLine(sb, "В ДОЛГ:", FormatMoney(Math.Max(0, totals.TotalDue - (cash ?? 0))));
                var debtClient = DebtClientLine(
                    root.TryGetProperty("debt_client_name", out var dcn) && dcn.ValueKind == JsonValueKind.String ? dcn.GetString() : null,
                    root.TryGetProperty("debt_client_phone", out var dcp) && dcp.ValueKind == JsonValueKind.String ? dcp.GetString() : null);
                if (debtClient != null)
                    foreach (var part in WrapText(debtClient, W))
                        Line(part);
                // 2026-10-06: дата долга, срок возврата (названный клиентом) и штраф за просрочку.
                Line($"Дата долга: {when:dd.MM.yyyy}");
                var schedule = root.TryGetProperty("debt_schedule", out var ds) && ds.ValueKind == JsonValueKind.Object
                               && ds.TryGetProperty("payments", out var dp) && dp.ValueKind == JsonValueKind.Array ? dp : default;
                if (schedule.ValueKind == JsonValueKind.Array && schedule.GetArrayLength() > 1)
                {
                    // Рассрочка: каждый платёж — дата и сумма.
                    var months = ds.TryGetProperty("unit", out var unit) && unit.GetString() == "month";
                    var interval = ds.TryGetProperty("interval", out var iv) && iv.TryGetInt32(out var ivn) ? ivn : 1;
                    var every = months
                        ? interval == 1 ? "каждый месяц" : $"каждые {interval} мес."
                        : interval switch { 1 => "каждый день", 2 => "через день", 7 => "раз в неделю", _ => $"каждые {interval} дн." };
                    var count = schedule.GetArrayLength();
                    var word = count % 10 == 1 && count % 100 != 11 ? "платёж"
                        : count % 10 is >= 2 and <= 4 && count % 100 is < 12 or > 14 ? "платежа" : "платежей";
                    foreach (var part in WrapText($"Рассрочка: {count} {word}, {every}", W))
                        Line(part);
                    foreach (var pay in schedule.EnumerateArray())
                    {
                        var no = pay.TryGetProperty("number", out var nEl) ? nEl.ToString() : "";
                        var date = pay.TryGetProperty("due_date", out var dEl) && DateTime.TryParseExact(dEl.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dd)
                            ? dd.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "";
                        var amount = pay.TryGetProperty("amount", out var aEl) && double.TryParse(aEl.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var av) ? av : 0;
                        AppendStackedAmountLine(sb, $"{no}) {date}", FormatMoney(amount));
                    }
                }
                else if (TryDebtDueDate(root) is { } dueDate)
                    Line($"Вернуть до: {dueDate:dd.MM.yyyy} ({Math.Max(0, (dueDate.Date - when.Date).Days)} дн.)");
                if (UserPreferences.Instance.DebtLatePenaltyText is { Length: > 0 } debtPenalty)
                    foreach (var part in WrapText("Штраф за просрочку: " + debtPenalty.Trim(), W))
                        Line(part);
            }
            else if (pm.Length > 0 && cash.HasValue)
            {
                AppendStackedAmountLine(sb, "ВНЕСЕНО:", FormatMoney(cash.Value));
                if (pm is "cash")
                {
                    var change = CartTotalsCalculator.CalculateChange(cash.Value, totals.TotalDue);
                    AppendStackedAmountLine(sb, "СДАЧА:", FormatMoney(change));
                }
                // 2026-11-21 («Базар», модуль «Валюты»): наличные приняты в валюте — строка «Принято $20 по курсу 87,5» (деньги чека — в сомах, выше).
                if (pm is "cash" && BazaarCurrencies.FromCart(root) is { } fxPaid)
                    foreach (var part in WrapText($"Принято {fxPaid.AmountCurrency.ToString("0.##", CultureInfo.InvariantCulture)} {fxPaid.Currency} по курсу {fxPaid.Rate.ToString("0.####", CultureInfo.InvariantCulture)}", W))
                        Line(part);
            }

            var paymentText = "";
            if (compact)
            {
                paymentText = sb.ToString(paymentStart, sb.Length - paymentStart);
                sb.Length = paymentStart;
            }

            Mark(ReceiptTemplate.Total);
            if (prefs.ShowTotal)
            {
                Blank();
                if (compact)
                    CompactReceipt.Total(sb, ReceiptLineLayout.WithSom(FormatMoney(totals.TotalDue)), W);
                else
                    Line(ReceiptLineLayout.FormatLabelAmount(
                        "ИТОГО:",
                        ReceiptLineLayout.WithSom(FormatMoney(totals.TotalDue)),
                        W));
            }

            if (compact)
            {
                Mark(CompactReceipt.PaymentSection);
                Dash();
                if (paymentText.Length > 0)
                {
                    sb.Append(paymentText);
                    Dash();
                }
            }
            else
            {
                Blank();
                Dash();
                Blank();
            }

            Mark(ReceiptTemplate.Status);
            if (isReprint)
            {
                // Копия отличается от оригинала на бумаге: пометка и когда её напечатали (2026-09-28).
                Line(ReceiptLineLayout.Center("ПОВТОРНАЯ ПЕЧАТЬ", W));
                Line(ReceiptLineLayout.Center(DateTime.Now.ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture), W));
                Blank();
            }

            // 2026-11-20 (Автозапчасти, часть Б): блок «Гарантия и возврат» (срок и условия владельца); у других сфер пусто.
            Mark(ReceiptTemplate.Warranty);
            foreach (var returnLine in AutoPartsRules.ReceiptReturnBlock(W))
                Line(returnLine);

            // 2026-12-04: компактный чек — QR и реквизиты (касса, смена, номер чека) перед благодарностью.
            if (compact)
                CompactReceipt.AppendRequisites(sb, CompactReceipt.Requisites(printedNo,
                    root.TryGetProperty("cashbox_name", out var boxName) && boxName.ValueKind == JsonValueKind.String ? boxName.GetString() : PosApp.PosCashboxDisplayName,
                    SaleReceiptCardData.ShiftNo(root), fiscal: null));

            // ─── Footer ────────────────────────────────────────────────
            Mark(ReceiptTemplate.Footer);
            Line(ReceiptLineLayout.Center(compact ? "СПАСИБО ЗА ПОКУПКУ!" : "Спасибо за покупку! :)", W));
            // 2026-11-05 (волна 2-Б, функция 8): ссылка «Чеки и бонусы в Telegram» (по настройке; по умолчанию бумага как раньше).
            foreach (var telegramLine in TelegramReceiptLinks.PaperLines())
                Line(ReceiptLineLayout.Center(telegramLine, W));
            Blank();
            Blank();
            Blank();

            if (compact)
                return CompactReceipt.Finish(sb.ToString());
            return ReceiptTemplateEngine.Apply(sb.ToString()).ToUpperInvariant();
        }
        catch
        {
            return "NURCRM\n\n(НЕ УДАЛОСЬ РАЗОБРАТЬ КОРЗИНУ)\n\n".ToUpperInvariant();
        }
    }

    /// <summary>2026-12-04 (компактный чек): суммы строки корзины — до скидки, скидка и итог (сумма минус скидка, как на экране).</summary>
    private static CompactReceipt.Item CompactItem(JsonElement it)
    {
        var qty = CartDisplayHelper.LineQuantity(it);
        var unitPrice = CartDisplayHelper.UnitPrice(it);
        var qtyText = CartDisplayHelper.LineMustWeigh(it) || QuantityRules.IsFractionalLine(it) ? FormatQty(qty) : qty.ToString("0");
        var exact = WeighedAmount.Gross(it, qty, unitPrice);
        var discount = QuantityRules.RoundMoney(QuantityRules.ToMoneyDecimal(Math.Max(0, TryLineDiscount(it))));
        // 2026-12-04 (живая проверка: у товара со скидкой в «Итого» стояла сумма до скидки): у строки со скидкой итог — сумма минус скидка, тем же правилом,
        // что строка на экране и в итоге чека (ShownLineTotal), а не сохранённое в строке line_total (в нём может лежать сумма без скидки).
        var net = discount > 0m && exact >= 0m
            ? QuantityRules.ShownLineTotal(exact, discount, CartDisplayHelper.LineIsWeightProduct(it))
            : QuantityRules.ToMoneyDecimal(LineTotalDouble(it));
        return new CompactReceipt.Item($"{qtyText} x {FormatMoney(unitPrice)}",
            QuantityRules.RoundMoney(exact), discount, net, FormatMoney((double)net));
    }

    /// <summary>Строка «Способ оплаты» — общая для чека при продаже и чека из «Продаж».
    /// 2026-09-25: смешанная и «в долг» строки не получали вовсе.</summary>
    internal static string? FormatPaymentMethodLine(string paymentMethodKey) =>
        paymentMethodKey switch
        {
            "cash" => "Способ оплаты: Наличными",
            "transfer" or "card" or "qr" or "mbank" or "optima" or "obank" or "bakai" => "Способ оплаты: Безналичными", // 2026-11-29: qr и банки сервера — тоже безнал
            "mixed" => "Способ оплаты: Смешанная",
            "debt" => "Способ оплаты: В долг",
            _ => null,
        };

    private static string PrettyReceiptNumber(string raw)
    {
        var t = (raw ?? "").Trim();
        if (t.Length == 0)
            return t;
        if (t.All(char.IsAsciiDigit) && ulong.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var u))
            return u.ToString("D6", CultureInfo.InvariantCulture);
        return t;
    }

    private static double LineTotalDouble(JsonElement it)
    {
        foreach (var key in new[]
                 {
                     "line_total", "line_total_amount", "line_amount", "amount",
                     "total", "sum", "total_price", "subtotal", "line_sum",
                 })
        {
            if (it.TryGetProperty(key, out var v))
            {
                var d = v.ValueKind switch
                {
                    JsonValueKind.Number => v.TryGetDouble(out var x) ? x : (double?)null,
                    JsonValueKind.String => double.TryParse(
                        v.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var x) ? x : null,
                    _ => null,
                };
                if (d.HasValue) return d.Value;
            }
        }

        var qty = CartDisplayHelper.LineQuantity(it);
        var up = CartDisplayHelper.UnitPrice(it);
        return qty * up;
    }

    private static string FormatMoney(double v) =>
        v.ToString("0.00", CultureInfo.InvariantCulture);

    private static string FormatQty(double qty)
    {
        if (qty == Math.Floor(qty) && qty >= 0 && qty < 1_000_000)
            return ((long)qty).ToString(CultureInfo.InvariantCulture);
        return qty.ToString("0.000", CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.');
    }

    private static IEnumerable<string> WrapText(string text, int width)
    {
        if (string.IsNullOrWhiteSpace(text))
            yield break;

        while (text.Length > width)
        {
            int wrap = text.LastIndexOf(' ', width);

            if (wrap <= 0)
                wrap = width;

            yield return text[..wrap].TrimEnd();
            text = text[wrap..].TrimStart();
        }

        if (text.Length > 0)
            yield return text;
    }

    /// <summary>Блок «ПРОКАТ» в начале чека: номер, даты с/по, цена за сутки, итог, залог, штраф за просрочку.</summary>
    private static void AppendRentalBlock(StringBuilder sb, RentalReceiptInfo rental)
    {
        void Line(string s = "") { sb.Append(s); sb.Append('\n'); }
        Line(ReceiptLineLayout.Center("*** ПРОКАТ ***", W));
        Line($"Прокат №{rental.Number}");
        if (rental.To != default)
        {
            Line($"С:  {rental.From:dd.MM.yyyy}");
            Line($"По: {rental.To:dd.MM.yyyy}" + (rental.Days > 0 ? $" ({rental.Days} сут.)" : ""));
        }
        if (rental.PricePerDay > 0.004)
            AppendStackedAmountLine(sb, "Цена за сутки:", FormatMoney(rental.PricePerDay));
        if (rental.Total > 0.004)
            AppendStackedAmountLine(sb, "За прокат:", FormatMoney(rental.Total));
        if (rental.DepositAmount > 0.004)
            AppendStackedAmountLine(sb, "Залог:", FormatMoney(rental.DepositAmount));
        else if (!string.IsNullOrWhiteSpace(rental.DepositDocument))
            foreach (var part in WrapText("Залог: документ (" + rental.DepositDocument.Trim() + ")", W))
                Line(part);
        if (rental.LatePenaltyPerDay > 0.004)
            foreach (var part in WrapText($"Штраф за просрочку: {FormatMoney(rental.LatePenaltyPerDay)} сом за каждые сутки", W))
                Line(part);
        if (rental.To != default)
            Line($"Вернуть вещь до {rental.To:dd.MM.yyyy}");
        Line(new string('-', W));
        Line();
    }

    /// <summary>2026-10-20, владелец (долг Д5): «Клиент: Арслан, +996*****949» — телефон маской (видны код страны и
    /// последние 3 цифры), чек уносит покупатель. null — клиента нет.</summary>
    public static string? DebtClientLine(string? name, string? phone)
    {
        var n = (name ?? "").Trim();
        var p = MaskPhone(phone);
        if (n.Length == 0 && p.Length == 0)
            return null;
        return "Клиент: " + (n.Length > 0 && p.Length > 0 ? $"{n}, {p}" : n.Length > 0 ? n : p);
    }

    /// <summary>2026-10-20 (долг Д5): «+996509754949» → «+996*****949».</summary>
    public static string MaskPhone(string? phone)
    {
        var raw = (phone ?? "").Trim();
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.Length < 6)
            return digits.Length == 0 ? "" : new string('*', digits.Length);
        var head = digits.StartsWith("996", StringComparison.Ordinal) ? 3 : Math.Min(3, digits.Length - 3);
        return (raw.StartsWith('+') ? "+" : "") + digits[..head] + new string('*', digits.Length - head - 3) + digits[^3..];
    }

    /// <summary>Срок возврата долга из снимка чека (PosCheckoutService кладёт debt_due_date).</summary>
    private static DateTime? TryDebtDueDate(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("debt_due_date", out var v) && v.ValueKind == JsonValueKind.String
        && DateTime.TryParseExact(v.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : null;

    private static void AppendStackedAmountLine(StringBuilder sb, string label, string amount)
    {
        var line = ReceiptLineLayout.FormatLabelAmount(label, ReceiptLineLayout.WithSom(amount), W);
        sb.Append(line);
        sb.Append('\n');
    }

    private static double? ParseMoneyOrNull(string? s)
    {
        var t = (s ?? "").Trim();
        if (t.Length == 0)
            return null;
        return double.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out var x) ? x : null;
    }

    private static string? TryReceiptNumber(JsonElement cart)
    {
        if (cart.ValueKind != JsonValueKind.Object)
            return null;
        // sale_id/order_id/pos_sale_id намеренно не входят в список — это GUID сервера,
        // а не читаемый номер чека, печатать их на чеке не нужно (см. такое же решение в SalesWindow).
        foreach (var key in new[]
                 {
                     "receipt_number", "receipt_no", "check_number", "check_no", "sale_number", "number", "seq",
                 })
        {
            if (cart.TryGetProperty(key, out var v))
            {
                var s = v.ValueKind switch
                {
                    JsonValueKind.String => v.GetString(),
                    JsonValueKind.Number => v.GetRawText(),
                    _ => null,
                };
                s = (s ?? "").Trim();
                if (s.Length > 0)
                    return s;
            }
        }

        return null;
    }

    /// <summary>2026-11-27 (акции v2): строки разбора скидки из метки строки (PromoV2Cart, поле promo_v2.applied) — для печатного чека (по-русски, как весь чек).</summary>
    private static List<(string Label, decimal Amount)> PromoReceiptParts(JsonElement it)
    {
        var parts = new List<(string, decimal)>();
        if (it.ValueKind != JsonValueKind.Object || !it.TryGetProperty(PromoV2Cart.LineField, out var s) || s.ValueKind != JsonValueKind.Object
            || !s.TryGetProperty("applied", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return parts;
        foreach (var a in arr.EnumerateArray())
        {
            var amount = a.TryGetProperty("amount", out var am) && decimal.TryParse(am.ValueKind == JsonValueKind.String ? am.GetString() : am.GetRawText(),
                System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0m;
            if (amount <= 0)
                continue;
            var kind = a.TryGetProperty("kind", out var k) ? k.GetString() : null;
            var title = a.TryGetProperty("title", out var tt) && tt.ValueKind == JsonValueKind.String ? tt.GetString() : null;
            parts.Add((kind == "manual" ? "СКИДКА КАССИРА:" : string.IsNullOrWhiteSpace(title) ? "АКЦИЯ:" : $"АКЦИЯ «{title}»:", amount));
        }
        return parts;
    }

    private static double TryLineDiscount(JsonElement it)
    {
        // 2026-09-28, продажа №1136: скидка строки на чеке — та же, что в итоге и в запросе на
        // сервер (скидка кассира в процентах или акция товара NurCRM раньше сюда не попадали).
        if (it.ValueKind == JsonValueKind.Object)
            return CartDisplayHelper.EffectiveLineDiscount(it);

        foreach (var key in new[] { "discount_total", "line_discount", "discount" })
        {
            if (it.ValueKind == JsonValueKind.Object && it.TryGetProperty(key, out var v))
            {
                if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d))
                    return d;
                if (v.ValueKind == JsonValueKind.String &&
                    double.TryParse(v.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var x))
                    return x;
            }
        }
        return 0;
    }
}
