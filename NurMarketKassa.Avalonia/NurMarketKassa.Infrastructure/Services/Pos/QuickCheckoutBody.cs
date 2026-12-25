using System.Globalization;
using System.Runtime.CompilerServices;
using NurMarketKassa.Services.Api;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NurMarketKassa.Services;

/// <summary>2026-12-05: чем внесена безналичная предоплата долга — payment.prepayment_method (mbank | optima | obank | bakai | transfer). Банк в окне «В долг» кассир
/// не выбирает, поэтому всегда transfer. Наличная предоплата поле не несёт.</summary>
public static class PrepaymentMethod
{
    public const string Field = "prepayment_method";
    public const string Bank = "transfer";

    /// <summary>Тело старого пути (pos/sales/{id}/checkout/).</summary>
    public static void AddTo(IDictionary<string, string> body, string? paymentMethod, string? nonCashReceived)
    {
        if (string.Equals(paymentMethod, "debt", StringComparison.OrdinalIgnoreCase)
            && decimal.TryParse(nonCashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var card) && card > 0.005m)
            body[Field] = Bank;
    }
}

/// <summary>
/// 2026-09-28, BE-11: тело запроса «продажа одним запросом» (POST api/main/pos/checkout/) из
/// снимка чека кассы. Формат выяснен у сервера запросами с неполным телом (400 перечисляет поля)
/// и проверен настоящими продажами на тестовом аккаунте:
/// <code>
/// { "shift": uuid, "client": uuid|null,
///   "items": [ { "product": uuid, "qty": "1", "price": "50.00", "discount": "2.00" },
///              { "custom": true, "name": "Доставка", "price": "5.00", "qty": "1" } ],
///   "order_discount_total": "1.00"  |  "order_discount_percent": "10",
///   "payment": { "method": "cash|transfer|mixed|debt|…", "received": "100.00",
///                "cash_amount": "30.00", "card_amount": "22.00" },
///   "consultant_id": uuid, "consultant_commission_enabled": true,
///   "consultant_commission_percent": "5.00", "print_receipt": false }
/// </code>
/// price — цена за единицу, discount — скидка на строку суммой. Кассу сервер берёт из смены.
/// Размер/цвет одежды (2026-10-04) — "variant": uuid варианта в позиции; сервер списывает остаток и товара, и размера.
/// Всё, чего новый адрес не умеет, возвращает null — такой чек идёт старым путём
/// (sales/start → позиции → скидка → checkout):
/// строка без товара,
/// которая не «Доп. услуга», товар с не-UUID id (локальные комплекты), нулевое количество.
/// 2026-12-11 (ответ Умара 11.12): поштучная продажа из пачки идёт этим же запросом — в строке "sale_package": id упаковки, qty в штуках, price за штуку
/// (раньше — только старым путём в 4 запроса, ~1,15 с). Отказ сервера по формату на первой отправке → старый путь, как у любого 4xx (PosCheckoutService.Quick).
/// 2026-12-11 (аудит 11.12, п. 1): сервер поддержку ещё НЕ выкатил — путь включается только признаком сервера pos_checkout_sale_package (<see cref="SalePackageSupported"/>;
/// признак нужно попросить у бэкенда). Без признака строка из пачки — прежний отказ (null), чек идёт старым путём, как до 11.12.
/// 2026-12-21 (ответ Умара 21.12): отдельного признака sale_package сервер так и не завёл («оба поля работают»); поддержку подразумевает pos_lines_index (выложен позже).
/// 2026-12-05 (negative_price): «Доп. услуга» с минусом («Расход», Trade-in) строкой не уходит — её сумма идёт скидкой на чек (<see cref="ExpenseLines"/>).
/// </summary>
public static class QuickCheckoutBody
{
    // 2026-11-01: какие строки тела — весовые (на сервере сумма весовой строки округляется вниз до 0,01). Не сериализуется.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonObject, object> WeighedLines = new();
    private static readonly object WeighedMark = new();
    // 2026-11-27 (акции v2): скидка по акции v2 строки тела — её сервер считает сам (в теле её нет), но итог для сверки (ComputeTotal) и expected_total её учитывает. Не сериализуется.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonObject, StrongBox<decimal>> PromoV2Lines = new();

    public static JsonObject? TryBuild(
        string? cartJson,
        string? paymentMethod,
        string? cashReceived,
        string? nonCashReceived,
        string? clientId,
        string? shiftId,
        string? consultantId,
        bool consultantCommissionEnabled,
        string? consultantCommissionPercent,
        bool printReceipt,
        out string? unsupportedReason,
        string? objectId = null,
        bool overrideCreditLimit = false,
        bool keepExpenseLines = false,
        bool allowNegativeStock = false,
        bool allowCarcass = true, // 2026-12-23 (аудит №6, Н-1): false — сервер уже отказал по туше этого чека, повтор без carcass_id (FIFO)
        bool includeDeletedItems = false) // 2026-12-25 (deleted_items): только тело продажи (оплата и досылка); quote / проверки остатка — без списка удалений
    {
        unsupportedReason = null;
        var salePackageOk = SalePackageSupported(); // 2026-12-11 (аудит 11.12, п. 1): sale_package — только по признаку сервера
        if (string.IsNullOrWhiteSpace(paymentMethod))
        {
            unsupportedReason = "нет способа оплаты";
            return null;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(cartJson) ? "{}" : cartJson);
        }
        catch (JsonException)
        {
            unsupportedReason = "снимок чека не читается";
            return null;
        }

        using (doc)
        {
            var root = doc.RootElement;
            var items = new JsonArray();
            // 2026-09-29: строки одного товара по одной цене (основной штрихкод и варианты по доп.
            // штрихкодам — в чеке кассы это разные строки, см. ReceiptSnapshotCartEditor.AddProduct)
            // уходят одной позицией: так сервер получает ровно то же, что и до разделения строк.
            var byProductAndPrice = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
            // 2026-12-05 (строгий режим сервера, negative_price): строки с минусом уходят скидкой на чек. Досылка очереди (keepExpenseLines, "offline": true) оставляет строку
            // как есть — сервер сам делает из неё скидку, — но только если своей скидки на чек нет: иначе минус и скидка шли бы вместе.
            var expense = ExpenseLines.Has(root);
            var keepNegative = expense && keepExpenseLines && CartTotalsCalculator.Calculate(root).OrderDiscount < 0.005;
            var expenseAsDiscount = expense && !keepNegative;
            if (expenseAsDiscount && ExpenseLines.IsUnpayable(root))
            {
                unsupportedReason = "«Расход» не меньше суммы товаров (итог чека не больше нуля)";
                return null;
            }

            var cartIndex = -1; // 2026-12-21 (ответ Умара 21.12, pos_lines_index): номер строки чека кассы — какие строки чека слиты в строку тела (CartLinesOf)
            foreach (var it in CartDisplayHelper.EnumerateItems(root))
            {
                cartIndex++;
                if (expenseAsDiscount && ExpenseLines.IsExpense(it))
                    continue;
                var line = TryBuildLine(it, out unsupportedReason, keepNegative, allowSalePackage: salePackageOk, allowCarcass: allowCarcass);
                if (line == null)
                    return null;
                SourceLines.AddOrUpdate(line, new List<int> { cartIndex });
                if (line["product"] is JsonValue productValue && productValue.TryGetValue<string>(out var product)
                    && line["price"] is JsonValue priceValue && priceValue.TryGetValue<string>(out var price))
                {
                    // 2026-10-04: разные размеры/цвета одного товара по одной цене — разные позиции.
                    var variant = line["variant"] is JsonValue variantValue && variantValue.TryGetValue<string>(out var v) ? v : "";
                    // 2026-10-27 (Б-03 сервера): строка с намеренно изменённой ценой (price_override) не сливается с обычной строкой той же цены —
                    // иначе обычная строка потеряла бы строгую проверку устаревшей цены.
                    var key = product + "|" + price + "|" + variant + "|" + (line["price_override"] is not null ? "o" : "") + (line["line_total"] is not null ? "|lt" : "")
                              + (line[SalePackageField] is JsonValue sp && sp.TryGetValue<string>(out var spId) ? "|sp:" + spId : ""); // 2026-12-11: штуки из пачки не сливаются с обычной строкой той же цены и с другой упаковкой
                    // 2026-12-19 (ответ Умара 19.12, п. 1): туша в ключ НЕ входит — две строки одного товара с разными carcass_id сервер отклоняет (400 carcass_conflict),
                    // а одинаковые по цене он и так склеивает (lines_merged). Поэтому строки одной цены сливаются, а carcass_id остаётся у первой строки, где он был.
                    if (byProductAndPrice.TryGetValue(key, out var first))
                    {
                        if (first[CarcassIdField] is null && line[CarcassIdField] is JsonValue mergedCarcass && mergedCarcass.TryGetValue<string>(out var mergedCarcassId))
                            first[CarcassIdField] = mergedCarcassId;
                        first["qty"] = SumDecimalText(first["qty"], line["qty"]);
                        if (line["line_total"] is not null)
                            first["line_total"] = SumDecimalText(first["line_total"], line["line_total"], money: true); // 2026-11-26: две строки «По сумме» одного товара — одной позицией, суммы складываются
                        // 2026-11-13 (сервер sn1311): одинаковые строки склеиваются — серийники тоже, без повторов (как у сервера).
                        if (line["serial_numbers"] is JsonArray mergedSerials)
                            first["serial_numbers"] = ServerSerials.ToJson(
                                ServerSerials.Merge(ReadSerialNodes(first["serial_numbers"]), ReadSerialNodes(mergedSerials)));
                        if (line["discount"] is not null)
                            first["discount"] = SumDecimalText(first["discount"], line["discount"], money: true);
                        if (PromoV2Lines.TryGetValue(line, out var mergedPromo))
                            PromoV2Lines.AddOrUpdate(first, new StrongBox<decimal>((PromoV2Lines.TryGetValue(first, out var firstPromo) ? firstPromo.Value : 0m) + mergedPromo.Value));
                        if (SourceLines.TryGetValue(first, out var firstSources))
                            firstSources.Add(cartIndex); // 2026-12-21: строка тела = несколько строк чека (indexes ответа pos/checkout/ относятся к телу)
                        continue;
                    }

                    byProductAndPrice[key] = line;
                }

                items.Add(line);
            }

            if (items.Count == 0)
            {
                unsupportedReason = "в чеке нет позиций";
                return null;
            }

            // 2026-12-11 (аудит 11.12, п. 2) → 2026-12-21 (ответ Умара 21.12): пачку и штуки того же товара (sale_package) сервер принимает одним чеком, и при offline=true тоже, —
            // это разные позиции (ключ склейки выше различает упаковку, строки не сливаются). duplicate_line сервер даёт, только если товар + вариант + упаковка совпали,
            // а цена/опт разные: такие штуки одной пачки двумя строками — по-прежнему старым путём.
            if (SalePackageLineRepeated(items))
            {
                unsupportedReason = "поштучно из одной пачки двумя строками по разной цене";
                return null;
            }

            // 2026-12-19 (ответ Умара 19.12, п. 1): тот же товар другой строкой (другая цена) — carcass_id только у первой строки товара, у остальных поля нет (их сервер спишет по FIFO).
            // Две строки с разными carcass_id дали бы 400 carcass_conflict; сама разница цен — 400 duplicate_line (кассиру понятный текст, см. ServerErrorCodes.DuplicateLineText).
            var carcassSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in items)
                if (node is JsonObject o && o[CarcassIdField] is not null && o["product"] is JsonValue pv && pv.TryGetValue<string>(out var carcassProduct) && !carcassSeen.Add(carcassProduct))
                    o.Remove(CarcassIdField);

            var body = new JsonObject();
            if (Guid.TryParse(shiftId, out _))
                body["shift"] = shiftId!.Trim();
            if (Guid.TryParse(clientId, out _))
                body["client"] = clientId!.Trim();
            body["items"] = items;

            // Скидка на чек — как в материализации (StagingCartService.ApplyOrderDiscountFromSnapshotAsync):
            // только одно поле из двух, иначе сервер отказывает.
            var discount = new Dictionary<string, string>();
            foreach (var field in new[] { "order_discount_percent", "order_discount_total" })
            {
                if (!root.TryGetProperty(field, out var el))
                    continue;
                var raw = el.ValueKind == JsonValueKind.Number
                    ? el.GetDouble().ToString(CultureInfo.InvariantCulture)
                    : el.ValueKind == JsonValueKind.String ? el.GetString() : null;
                if (!OrderDiscountHelper.IsEmptyOrZeroLike(raw))
                    discount[field] = OrderDiscountHelper.NormalizeDecimal(raw!);
            }

            foreach (var (key, value) in OrderDiscountHelper.SanitizePatchBody(discount))
            {
                if (!decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var number) || number < 0)
                {
                    unsupportedReason = $"скидка на чек «{value}» не число";
                    return null;
                }

                body[key] = number.ToString("0.00", CultureInfo.InvariantCulture);
            }

            // 2026-12-05: «Расход» / Trade-in и скидка чека — одной суммой order_discount_total, ровно до итога, который видит кассир (процент заменяется суммой).
            if (expenseAsDiscount)
            {
                body.Remove("order_discount_percent");
                body.Remove("order_discount_total");
                var replaced = QuantityRules.RoundMoney((decimal)ComputeTotal(body) - CartTotalsCalculator.Calculate(root).TotalDueMoney);
                if (replaced > 0m)
                    body["order_discount_total"] = replaced.ToString("0.00", CultureInfo.InvariantCulture);
            }

            var method = paymentMethod.Trim();
            var payment = new JsonObject { ["method"] = method };
            var received = Money(cashReceived);
            if (received != null)
                payment["received"] = received;
            if (string.Equals(method, "mixed", StringComparison.OrdinalIgnoreCase))
            {
                // BE-07: разбивка смешанной оплаты. Сервер хранит её в cash_amount/card_amount
                // продажи (проверено: продажа 1117 — 30 нал + 22 безнал).
                payment["cash_amount"] = received ?? "0.00";
                payment["card_amount"] = Money(nonCashReceived) ?? "0.00";
            }
            else if (string.Equals(method, "debt", StringComparison.OrdinalIgnoreCase)
                     && decimal.TryParse(received, NumberStyles.Any, CultureInfo.InvariantCulture, out var prepaid) && prepaid > 0m)
            {
                // 2026-10-01, ТЗ-BE-2026-04 AN-01 (сервер сделал): внесённое сразу при продаже в долг —
                // с разбивкой. Касса принимает предоплату долга наличными, поэтому всё — в cash_amount:
                // сервер кладёт её в «Наличные» продажи и в ожидаемую наличность смены (AN-02).
                // 2026-10-03: если кассир выбрал «Безнал» (настройка DebtPrepaymentChooseMethod), безналичная
                // часть приходит в nonCashReceived — она идёт в card_amount и в наличность смены не попадает.
                var card = Math.Min(prepaid, decimal.TryParse(Money(nonCashReceived), NumberStyles.Any, CultureInfo.InvariantCulture, out var nc) ? nc : 0m);
                payment["cash_amount"] = (prepaid - card).ToString("0.00", CultureInfo.InvariantCulture);
                payment["card_amount"] = card.ToString("0.00", CultureInfo.InvariantCulture);
                // 2026-12-05 (ответ бэкенда): без prepayment_method сервер считает предоплату долга наличной (чек №2198 записан как cash 20 + debt 30) и завышает наличные смены.
                if (card > 0m)
                    payment[PrepaymentMethod.Field] = PrepaymentMethod.Bank;
            }

            // 2026-11-21 («Базар», модуль currencies; ответ сервера 20.11 В.19): наличные приняты в валюте (USD/RUB/CNY) — payment.payments[] с amount в сомах и currency / amount_currency / rate.
            // Валюта лежит в снимке чека (fx_payment) — так она доходит и до офлайн-очереди. Только если принятое в сомах сходится с суммой наличных окна оплаты.
            if (string.Equals(method, "cash", StringComparison.OrdinalIgnoreCase) && BazaarCurrencies.FromCart(root) is { } fx
                && decimal.TryParse(received, NumberStyles.Any, CultureInfo.InvariantCulture, out var receivedSom) && Math.Abs(fx.TotalSom - receivedSom) <= 0.01m)
                payment["payments"] = BazaarCurrencies.ToPayments(fx);

            body["payment"] = payment;

            // Консультант — те же поля и правила, что у старого пути (PosCheckoutService.AddConsultant).
            if (Guid.TryParse(consultantId, out _))
            {
                body["consultant_id"] = consultantId!.Trim();
                body["consultant_commission_enabled"] = consultantCommissionEnabled;
                body["consultant_commission_percent"] =
                    consultantCommissionEnabled && Money(consultantCommissionPercent) is { } pct ? pct : "0.00";
            }

            body["print_receipt"] = printReceipt;
            // 2026-11-14 (ответ Умара 13.11 вечер): объект клиента-прораба (поле object, id) — только вместе с клиентом; чужой объект сервер отклонит (404 object_not_found).
            if (!string.IsNullOrWhiteSpace(objectId) && body["client"] is not null)
                body["object"] = objectId.Trim();
            // 2026-11-14: владелец подтвердил превышение лимита долга клиента (иначе 409 credit_limit_exceeded). Только «в долг».
            if (overrideCreditLimit && string.Equals(method, "debt", StringComparison.OrdinalIgnoreCase))
                body["override_credit_limit"] = true;
            // 2026-11-27 (ответ Умара «pos/quote/», п. 0): expected_total — итог, который видел кассир; сервер при расхождении > 0,01 отвечает 409 total_mismatch и продажу не создаёт.
            // Только при признаке pos_quote (без него тело прежнее байт в байт). В ключ повтора не входит (Fingerprint).
            if (ServerCapabilities.Has(ServerCapabilities.PosQuote))
                body[ExpectedTotalField] = ComputeTotal(body).ToString("0.00", CultureInfo.InvariantCulture);
            // 2026-12-10 (ответ Умара 10.12, купоны на сервере): в снимке чека лежит promo_code (кассир отсканировал купон) — скидку купона считает СЕРВЕР: скидка на чек из тела убирается
            // (expected_total выше уже посчитан с ней и включает скидку купона), вместо неё уходит promo_code. «Расход» как скидка — не трогаем.
            if (!expenseAsDiscount && PromoCodeFrom(root) is { } promoCode)
            {
                // 2026-12-11 (аудит 11.12, блокер 6): итог тела со скидкой купона (как у кассы) — до того, как скидка уходит из тела. По нему касса сверяет итог чека с купоном и без признака pos_quote.
                CouponLocalTotals.AddOrUpdate(body, new StrongBox<double>(ComputeTotal(body)));
                body.Remove("order_discount_percent");
                body.Remove("order_discount_total");
                body[PromoCodeField] = promoCode;
            }
            // 2026-12-22 (ответ бэкенда #0012a): продажа в минус выключена, но не хватает лишь хвоста округления пачки (меньше полштуки) — сервер без допуска отказал бы 400 insufficient_stock.
            // Только онлайн-оплата: у досылки очереди (keepExpenseLines) местный остаток уже уменьшен этой продажей — сравнивать не с чем, тело как раньше.
            // 2026-12-23 (аудит №3 кассы, п. 5): флаг больше не ставится здесь по местному остатку — его ставит оплата (PosCheckoutService.TryQuickCheckoutAsync) после сверки
            // СВЕЖИХ серверных остатков всех товаров чека (NegativeStockPolicy.PackTailShortageVerifiedAsync): местный остаток соседних товаров мог устареть.
            // 2026-12-23 (решение владельца): после 400 insufficient_stock владелец подтвердил (кассир — PIN владельца) продажу в минус именно этого чека.
            if (allowNegativeStock)
                body[NegativeStockPolicy.BodyField] = true;
            // 2026-12-23 (ответ бэкенда #0019a): токен PIN при allow_negative_stock сервер не проверяет, а флаг перебивает политику forbid из settings/stock/ и снимает запреты
            // expired_batch и reserved_stock. Поэтому онлайн-оплата флаг по настройке БОЛЬШЕ НЕ ставит: только после отказа 400 insufficient_stock (настройка включена — повтор сразу,
            // выключена — после PIN владельца, BasketPanelViewModel.Checkout). По настройке флаг остаётся лишь у досылки очереди (keepExpenseLines, offline: true): продажа уже состоялась.
            // 2026-12-23 (аудит №6, Н-3, решение): досылка с offline:true сервер на остаток не проверяет, поэтому флаг ей по остатку ничего не добавляет — он снимает только запреты
            // expired_batch и reserved_stock. Оставляем сознательно: деньги с покупателя уже взяты, товар отдан, и отказ досылки по просрочке/резерву хуже (чек повис бы в очереди);
            // просрочку касса останавливает раньше — при добавлении товара (ExpiredSaleGuard). Флаг ставится только при включённой «Продавать без остатка».
            else if (keepExpenseLines)
                NegativeStockPolicy.ApplyTo(body); // 2026-11-21: «Продавать товар без остатка (в минус)» включено — allow_negative_stock (без него сервер откажет 409 insufficient_stock); до полей устройства: те дописываются в конец (ReplaceDeviceFields)
            // 2026-12-25 (ответ бэкенда #0028a): строки, убранные из этого чека до оплаты, — в серверный журнал pos/cart-item-deletions/. Каждая проверена (CartDeletions.SanitizeLine):
            // ошибка в списке отменила бы весь чек. Пустой список — поля нет (тело как раньше). В ключ повтора не входит (Fingerprint).
            if (includeDeletedItems && CartDeletions.FromSnapshot(root, "тело чека") is { Count: > 0 } deleted)
                body[CartDeletions.BodyField] = deleted;
            DeviceIdentity.ApplyTo(body); // 2026-11-05: device_key / device_name / branch — только при признаке сервера checkout_branch
            ServerStock.ApplyReservationIds(body); // 2026-11-19 (склад К-8): reservation_ids — только при признаке reservations и выбранном резерве (иначе тело прежнее)
            return body;
        }
    }

    private static readonly string[] DeviceFieldNames = { "device_key", "device_name", "branch" };
    public const string ExpectedTotalField = "expected_total";
    public const string PromoCodeField = "promo_code";
    /// <summary>2026-12-11 (ответ Умара 11.12): id упаковки в строке pos/checkout/ — поштучная продажа из пачки (qty в штуках, price за штуку).</summary>
    public const string SalePackageField = "sale_package";
    /// <summary>2026-12-19 (ответ Умара 18–19.12, модуль «Учёт мяса по тушам»): id выбранной туши в строке pos/checkout/ — сервер списывает сначала с неё, нехватка — по FIFO (warnings[carcass_fallback]). Без выбора поля нет.</summary>
    public const string CarcassIdField = "carcass_id";

    /// <summary>2026-12-21 (ответ Умара 21.12, pos_lines_index): какие строки чека кассы (номера с нуля, порядок CartDisplayHelper.EnumerateItems) слиты в строку тела. Не сериализуется.</summary>
    private static readonly ConditionalWeakTable<JsonObject, List<int>> SourceLines = new();

    /// <summary>2026-12-21: номера строк чека кассы, из которых собрана строка тела <paramref name="bodyLine"/> (<see cref="TryBuild"/>). null — тело собрано не здесь
    /// (например, прочитано с диска) — тогда строки ответа сопоставляются по товару и упаковке, без номеров.</summary>
    public static IReadOnlyList<int>? CartLinesOf(JsonObject bodyLine) => SourceLines.TryGetValue(bodyLine, out var list) ? list : null;

    /// <summary>2026-12-21 (ответ Умара 21.12): pos/quote/ понимает sale_package (sale_package_id — нет; касса его в теле и не шлёт). Строка из пачки уходит в quote только при
    /// признаке pos_lines_index: с ним index ответа учитывает упаковку и строка ответа несёт sale_package; без него пачку и штуки одного товара в ответе quote не различить.</summary>
    public static bool QuoteSalePackageSupported() =>
        ServerCapabilities.Has(ServerCapabilities.PosLinesIndex);

    /// <summary>2026-12-11 (аудит 11.12, п. 1): сервер объявил поддержку sale_package в pos/checkout/ (признак pos_checkout_sale_package или синоним checkout_sale_package).
    /// 2026-12-21 (ответ Умара 21.12, проверка Fable Б-1): признака pos_checkout_sale_package на сервере нет — «оба поля работают»; признак pos_lines_index (выложен позже
    /// поддержки sale_package) её подразумевает. false — поведение до 11.12 (старый сервер).</summary>
    public static bool SalePackageSupported() =>
        ServerCapabilities.Has(ServerCapabilities.PosCheckoutSalePackage) || ServerCapabilities.Has(ServerCapabilities.CheckoutSalePackage)
        || ServerCapabilities.Has(ServerCapabilities.PosLinesIndex);

    /// <summary>2026-12-11 (аудит 11.12, п. 2): в снимке чека есть строка «поштучно из пачки» (с id упаковки).</summary>
    public static bool HasSalePackageLine(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return false;
        foreach (var it in CartDisplayHelper.EnumerateItems(root))
            if (!string.IsNullOrWhiteSpace(CartDisplayHelper.SalePackageId(it)))
                return true;
        return false;
    }

    /// <summary>2026-12-11: то же по тексту снимка чека; снимок не читается — false.</summary>
    public static bool HasSalePackageLine(string? cartJson)
    {
        if (string.IsNullOrWhiteSpace(cartJson))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(cartJson);
            return HasSalePackageLine(doc.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>2026-12-21 (ответ Умара 21.12): строка с sale_package встречается в теле дважды — тот же товар, вариант и упаковка, но другая цена/опт (400 duplicate_line у сервера).
    /// Пачка (строка без sale_package) и штуки того же товара — разные позиции, это не повтор.</summary>
    private static bool SalePackageLineRepeated(JsonArray items)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in items)
        {
            if (node is not JsonObject o || o[SalePackageField] is not JsonValue sp || !sp.TryGetValue<string>(out var pack)
                || o["product"] is not JsonValue pv || !pv.TryGetValue<string>(out var product))
                continue;
            var variant = o["variant"] is JsonValue vv && vv.TryGetValue<string>(out var v) ? v : "";
            if (!seen.Add(product + "|" + variant + "|" + pack))
                return true;
        }
        return false;
    }

    /// <summary>2026-12-11 (аудит 11.12, блокер 6): итог тела с купоном, посчитанный кассой (скидка купона как скидка на чек). Не сериализуется.</summary>
    private static readonly ConditionalWeakTable<JsonObject, StrongBox<double>> CouponLocalTotals = new();

    /// <summary>2026-12-11: итог тела с promo_code по расчёту кассы (позиции тела + скидка купона из снимка). false — тело без купона или собрано не через <see cref="TryBuild"/>.</summary>
    public static bool TryGetCouponLocalTotal(JsonObject body, out double total)
    {
        total = 0;
        if (!CouponLocalTotals.TryGetValue(body, out var box))
            return false;
        total = box.Value;
        return true;
    }

    /// <summary>2026-12-18: итог тела, который взяла касса (деньги кассира): с купоном — по расчёту кассы, иначе по самому телу. Для сверки с итогом сервера после досылки чека из очереди.
    /// Не зависит от поля expected_total, поэтому работает и после его удаления из тела досылки.</summary>
    public static double LocalTotal(JsonObject body) =>
        TryGetCouponLocalTotal(body, out var coupon) ? coupon : ComputeTotal(body);

    /// <summary>2026-12-10: код скидочного купона из снимка чека (поле promo_code ставит касса только на время оплаты). null — купона нет.</summary>
    public static string? PromoCodeFrom(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(PromoCodeField, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim()
            : null;

    /// <summary>2026-11-27 (pos/quote/): позиции запроса БЕЗ склейки одинаковых строк — index ответа quote = порядок строк чека (PromoV2Cart.ApplyServerLines).
    /// null — чек этим путём не отправить (как <see cref="TryBuild"/>).</summary>
    public static JsonArray? TryBuildUnmerged(JsonElement root, out string? unsupportedReason)
    {
        unsupportedReason = null;
        var items = new JsonArray();
        foreach (var it in CartDisplayHelper.EnumerateItems(root))
        {
            var line = TryBuildLine(it, out unsupportedReason, allowSalePackage: QuoteSalePackageSupported()); // 2026-12-21: sale_package в quote — при pos_lines_index
            if (line == null)
                return null;
            items.Add(line);
        }
        return items.Count == 0 ? null : items;
    }

    private static IEnumerable<string?> ReadSerialNodes(JsonNode? node) =>
        node is JsonArray arr ? arr.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null) : Enumerable.Empty<string?>();

    /// <summary>2026-11-06 (аудит №5, Л5-01): «отпечаток» тела для ключа повтора — тело БЕЗ device_key / device_name / branch. Эти поля зависят от признака сервера checkout_branch и имени кассы,
    /// а признак мог «мигнуть» между первой оплатой с неясным исходом и повтором: тогда отпечаток менялся, ключ становился новым, и оплата «в долг» могла пройти дважды. Состав чека,
    /// суммы и способ оплаты в отпечатке остаются. Принимает текст тела (в том числе записанный на диск до этого изменения).</summary>
    public static string Fingerprint(string bodyJson)
    {
        try
        {
            if (JsonNode.Parse(bodyJson) is JsonObject o)
            {
                foreach (var name in DeviceFieldNames)
                    o.Remove(name);
                o.Remove(NegativeStockPolicy.BodyField);
                o.Remove(CartDeletions.BodyField); // 2026-12-25: список удалений — не состав продажи; после 400 по нему чек повторяется тем же ключом без списка
                o.Remove(ExpectedTotalField); // 2026-11-27: признак pos_quote мог «мигнуть» между попытками — ключ повтора от него не зависит // 2026-11-21: настройку могли переключить между первой попыткой и повтором — ключ повтора от неё не зависит
                // 2026-12-05: prepayment_method в отпечаток не входит — запись «неясная оплата», сделанная до обновления без этого поля, должна повториться тем же ключом (нал/безнал различают cash_amount/card_amount).
                if (o["payment"] is JsonObject paid)
                    paid.Remove(PrepaymentMethod.Field);
                // 2026-11-13 (сервер sn1311): серийники в отпечаток не входят — флаг electronics_2026_11 мог «мигнуть» между первой попыткой и повтором, ключ повтора от него не зависит.
                if (o["items"] is JsonArray items)
                    foreach (var item in items)
                        if (item is JsonObject line)
                            line.Remove("serial_numbers");
                return o.ToJsonString();
            }
        }
        catch (JsonException) { /* не JSON — сравнивается как есть */ }
        return bodyJson;
    }

    /// <summary>См. <see cref="Fingerprint(string)"/>.</summary>
    public static string Fingerprint(JsonObject body) => Fingerprint(body.ToJsonString());

    /// <summary>2026-11-06: поля устройства из тела (или из записанного текста тела) — их фиксируют вместе с ключом повтора, чтобы повтор ушёл с теми же, что и первая попытка.</summary>
    public static Dictionary<string, JsonNode?> DeviceFields(string? bodyJson)
    {
        var result = new Dictionary<string, JsonNode?>();
        if (string.IsNullOrWhiteSpace(bodyJson))
            return result;
        try
        {
            if (JsonNode.Parse(bodyJson) is JsonObject o)
                foreach (var name in DeviceFieldNames)
                    if (o[name] is { } v)
                        result[name] = v.DeepClone();
        }
        catch (JsonException) { /* нечитаемая запись — полей нет */ }
        return result;
    }

    /// <summary>2026-12-05: повтор ключа, первая отправка которого шла ещё без prepayment_method (запись с диска до обновления): тело повторяется как было — иначе
    /// сервер ответил бы 409 idempotency_conflict вместо прежней продажи.</summary>
    public static bool LacksPrepaymentMethod(string? bodyJson)
    {
        if (string.IsNullOrWhiteSpace(bodyJson))
            return false;
        try
        {
            return JsonNode.Parse(bodyJson) is JsonObject o && o["payment"] is JsonObject paid && !paid.ContainsKey(PrepaymentMethod.Field);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>2026-11-06: ставит в тело ровно зафиксированные поля устройства (лишние убирает): повтор оплаты тем же ключом уходит с тем же телом, даже если признак сервера «мигнул».</summary>
    public static void ReplaceDeviceFields(JsonObject body, IReadOnlyDictionary<string, JsonNode?> fields)
    {
        foreach (var name in DeviceFieldNames)
        {
            body.Remove(name);
            if (fields.TryGetValue(name, out var v) && v is not null)
                body[name] = v.DeepClone();
        }
    }

    private static JsonObject? TryBuildLine(JsonElement it, out string? unsupportedReason, bool allowNegativeCustom = false, bool allowSalePackage = false, bool allowCarcass = false)
    {
        unsupportedReason = null;
        var name = CartDisplayHelper.ItemName(it);
        var qty = CartDisplayHelper.LineQuantity(it);
        if (!(qty > 0) || double.IsInfinity(qty))
        {
            unsupportedReason = $"«{name}»: количество {qty}";
            return null;
        }

        var productId = CartDisplayHelper.TryProductId(it);
        if (string.IsNullOrEmpty(productId))
        {
            if (!CartDisplayHelper.IsCustomLine(it))
            {
                unsupportedReason = $"«{name}»: строка без товара";
                return null;
            }

            var customPrice = CartDisplayHelper.UnitPrice(it);
            if (customPrice < 0 && !allowNegativeCustom) // 2026-12-05: строка с минусом — только в досылке "offline": true
            {
                unsupportedReason = $"«{name}»: «Доп. услуга» с отрицательной ценой";
                return null;
            }

            return new JsonObject
            {
                ["custom"] = true,
                ["name"] = name,
                ["price"] = CartDisplayHelper.FormatMoney(customPrice),
                ["qty"] = QuantityText(it, qty),
            };
        }

        if (!Guid.TryParse(productId, out _))
        {
            unsupportedReason = $"«{name}»: id товара не UUID";
            return null;
        }

        // 2026-12-11 (ответ Умара 11.12): поштучно из пачки — в pos/checkout/ полем sale_package. 2026-12-21: pos/quote/ (TryBuildUnmerged) его понимает — только при pos_lines_index (QuoteSalePackageSupported).
        // Пачка вместе с размером/цветом или единицей продажи — как раньше, старым путём (он выбирает один из признаков, не будем гадать).
        var salePackageId = CartDisplayHelper.SalePackageId(it);
        var hasSalePackage = !string.IsNullOrWhiteSpace(salePackageId);
        if (hasSalePackage && (!allowSalePackage || !string.IsNullOrWhiteSpace(CartDisplayHelper.ServerVariantId(it)) || ProductSaleUnits.LineKey(it) is not null))
        {
            unsupportedReason = $"«{name}»: поштучно из пачки";
            return null;
        }

        // 2026-11-13 (ответ Умара, строймаркет): единица продажи (sale_unit) быстрый путь продажи не знает — такой чек идёт обычным путём (add-item с sale_unit).
        if (ProductSaleUnits.LineKey(it) is not null)
        {
            unsupportedReason = $"«{name}»: единица продажи (упаковка)";
            return null;
        }

        var line = new JsonObject
        {
            ["product"] = productId.Trim(),
            ["qty"] = QuantityText(it, qty),
            ["price"] = CartDisplayHelper.FormatMoney(CartDisplayHelper.UnitPrice(it)),
        };
        // 2026-11-01: признак «весовая» нужен только для сверки итога (ComputeTotal) и в тело запроса не попадает.
        if (CartDisplayHelper.LineIsWeightProduct(it))
            WeighedLines.AddOrUpdate(line, WeighedMark);
        // 2026-12-11: штука из пачки — id упаковки; цену штуки сервер сверяет с ценой упаковки, поэтому price_override у такой строки не ставится (ниже).
        if (hasSalePackage)
            line[SalePackageField] = salePackageId!.Trim();
        // 2026-10-01: вариант (размер/цвет) шёл только старым путём (add-item с variant_id).
        // 2026-10-04, владелец: «по одеждам очень тормозит» — каждый чек с одеждой шёл старым путём
        // (открыть продажу, каждая позиция, провести). Сервер принимает вариант и здесь — полем "variant":
        // проверено продажей на тестовом аккаунте (0,79 с против 1,34 с; списались и товар, и размер).
        if (CartDisplayHelper.ServerVariantId(it) is { Length: > 0 } variantId)
            line["variant"] = variantId.Trim();
        // 2026-11-21 (ответ Умара 21.11, п. 6; миграция 0200): строка — вариант товара (вкус «Клубничный», размер/цвет) — название варианта уходит в items[].variant_name (до 128 знаков), name_snapshot остаётся названием товара.
        // Два варианта одного товара сервер сольёт в одну строку чека («Клубничный ×1, Лимонный ×2») — итоги от этого не меняются. Строка без поля variant_part (чек, начатый до обновления) уходит как раньше.
        if (it.TryGetProperty(ReceiptSnapshotCartEditor.VariantPartField, out var variantPart) && variantPart.ValueKind == JsonValueKind.String
            && ReceiptSnapshotCartEditor.VariantPart(variantPart.GetString(), null) is { } variantName)
            line["variant_name"] = variantName;
        // 2026-11-26 («По сумме» в окне «Взвесить», ответ Умара): весовая строка с точной суммой — line_total (признак сервера weight_line_total) вместе с qty до грамма: сервер сам ставит цену за кг,
        // чек ровно на введённую сумму. Скидку в такой строке не передаём (400 line_total_with_discount); сумма обязана сходиться с вес × цена в пределах 1 г (иначе 400 line_total_mismatch).
        if (CartDisplayHelper.LineIsWeightProduct(it) && WeighedAmount.Of(it) is { } exactTotal
            && WeighedAmount.WithinTolerance(exactTotal, (decimal)qty, (decimal)CartDisplayHelper.UnitPrice(it)))
            line["line_total"] = exactTotal.ToString("0.00", CultureInfo.InvariantCulture);
        else if (CartDisplayHelper.OptionalDiscountTotalParam(it) is { } lineDiscount)
            line["discount"] = lineDiscount;
        // 2026-11-27 (акции v2): скидка по акции в тело не идёт (её считает сервер), но участвует в сверке итога.
        if (PromoV2Cart.Of(it) is { Promo: > 0 } v2)
            PromoV2Lines.AddOrUpdate(line, new StrongBox<decimal>(QuantityRules.ToMoneyDecimal(v2.Promo)));
        // 2026-10-27 (Б-03 сервера, PRICE_SYNC): цена строки изменена кассиром намеренно — серверу не считать её устаревшей.
        // Скидка строки и чека сюда НЕ входят: цена товара прежняя, скидка уходит отдельно (discount / order_discount_*).
        // 2026-12-11 (аудит 11.12, п. 3): у штуки из пачки price_override снимается, только если цена — обычная цена штуки; опт и цена, введённая кассиром, остаются «намеренными».
        if (hasSalePackage
                ? (it.TryGetProperty("is_wholesale", out var wholesale) && wholesale.ValueKind == JsonValueKind.True) || ReceiptSnapshotCartEditor.IsManualPriceLine(it)
                : IsIntentionalPrice(it))
            line["price_override"] = true;
        // 2026-11-13 (сервер sn1311, «Электроника»): серийники строки (поле serials строки чека кассы) уходят как serial_numbers — только при флаге компании electronics_2026_11.
        // Без флага (и у других сфер, где номеров нет) тело прежнее байт в байт: номера остаются в местном журнале.
        // 2026-11-14 (ответ Умара 13.11 вечер): сервер сохраняет serial_numbers ВСЕГДА, флаг electronics_2026_11 включает только проверки (количество, «уже продан») — поэтому номера шлём без флага.
        if (ServerSerials.ToJson(SerialJournal.ReadSerials(it)) is { } serialNumbers)
            line["serial_numbers"] = serialNumbers;
        // 2026-12-19 (ответ Умара 18–19.12, «Учёт мяса по тушам»): кассир выбрал тушу — carcass_id в строке (цену и итог не меняет). Нет выбора — поля нет, тушу выберет сервер (FIFO).
        // Сервер ответил, что модуль «Учёт мяса по тушам» выключен, — поле не шлём (старая метка в чеке не должна ломать продажу). pos/quote/ (allowCarcass = false) поля не получает.
        // 2026-12-23 (выкатка сервера 24.12, туши «общий вес»): товар туш mode=shared — сервер списывает строго по очереди туш, carcass_id не шлём (даже из старого отложенного чека).
        if (allowCarcass && ReceiptSnapshotCartEditor.CarcassIdOf(it) is { } carcassId && !ServerCarcasses.KnownOff
            && !ServerCarcasses.IsSharedProduct(CartDisplayHelper.TryProductId(it)))
            line[CarcassIdField] = carcassId;
        return line;
    }

    /// <summary>2026-10-27: строка, цена которой по замыслу отличается от цены товара в каталоге: оптовая (переключатель «опт» на строке),
    /// размер/цвет одежды (у варианта своя цена), поштучно из пачки (цена пачки; в быстрый путь не попадает, но признак тот же).
    /// Обычная строка — в том числе весовая, с доп. штрихкодом и со скидкой — НЕ «намеренная»: её устаревшую цену сервер должен отклонить.
    /// «Доп. услуга» (нет товара) сервер с каталогом не сверяет.</summary>
    internal static bool IsIntentionalPrice(JsonElement it)
    {
        if (it.TryGetProperty("is_wholesale", out var w) && w.ValueKind == JsonValueKind.True)
            return true;
        if (ReceiptSnapshotCartEditor.IsManualPriceLine(it))
            return true; // 2026-12-03: цену строки ввёл кассир по праву «Изменение цены в кассе»
        // 2026-10-27 (ревью денег, К-4/К-5): штука из пачки без id упаковки и весовая строка с этикетки «по сумме» — цена выбрана не по карточке товара.
        if (it.TryGetProperty(ReceiptSnapshotCartEditor.PieceSaleField, out var piece) && piece.ValueKind == JsonValueKind.True)
            return true;
        if (it.TryGetProperty(ReceiptSnapshotCartEditor.LabelAmountField, out var labelAmount) && labelAmount.ValueKind != JsonValueKind.Null)
            return true;
        if (WeighedAmount.Of(it) is not null)
            return true; // 2026-11-26: «По сумме» — цену за кг ставит сервер из суммы строки
        return !string.IsNullOrWhiteSpace(CartDisplayHelper.ServerVariantId(it))
               || !string.IsNullOrWhiteSpace(CartDisplayHelper.SalePackageId(it));
    }

    /// <summary>2026-09-28, продажа №1136: итог продажи, который получится у сервера из ЭТОГО тела
    /// запроса, — считается по самому телу, а не по снимку чека: Σ(цена × кол-во − скидка строки),
    /// затем скидка на чек (процент — от суммы после скидок строк, до копейки; сумма — не больше
    /// остатка). Так сервер посчитал продажи 1116–1118 и 1143–1144. Скидка строки по акции товара
    /// в теле уже стоит явно (CartDisplayHelper.OptionalDiscountTotalParam), поэтому тело
    /// «самоописательное». Сверяется с итогом окна оплаты перед отправкой (PosCheckoutService.Quick).</summary>
    public static double ComputeTotal(JsonObject body)
    {
        // 2026-11-01 (ответ Умара + живая сверка с NBS): как у сервера и как CartTotalsCalculator — обычные строки без округления,
        // весовая — вниз до 0,01; подытог округляется один раз (половина вверх); скидка чека процентом — от ОКРУГЛЁННОГО подытога
        // и сама округляется отдельно; итог = подытог − скидка.
        var weighedLines = new List<decimal>(); // 2026-11-05: каждая весовая строка отдельно (weight_line_total_floor)
        decimal otherSum = 0;
        decimal lineDiscounts = 0;
        if (body["items"] is JsonArray items)
        {
            foreach (var node in items)
            {
                if (node is not JsonObject line)
                    continue;
                var qty = ReadMoney(line["qty"]);
                var price = ReadMoney(line["price"]);
                var exact = line["line_total"] is not null ? (decimal)ReadMoney(line["line_total"]) : QuantityRules.GrossExact(qty, price); // 2026-11-26: точная сумма строки «По сумме»
                if (WeighedLines.TryGetValue(line, out _))
                    weighedLines.Add(exact);
                else
                    otherSum += exact;
                lineDiscounts += QuantityRules.ToMoneyDecimal(ReadMoney(line["discount"]));
                if (PromoV2Lines.TryGetValue(line, out var promo))
                    lineDiscounts += promo.Value; // 2026-11-27: скидка акции v2 (сервер посчитает её сам)
            }
        }

        // 2026-11-01 (опыты на сервере NBS): подытог = вниз(Σ весовых) + вверх(Σ остальных), как в CartTotalsCalculator.
        var subtotal = QuantityRules.Subtotal(weighedLines, otherSum);
        var discountBase = Math.Max(0m, QuantityRules.RoundMoney(subtotal - lineDiscounts));
        decimal orderDiscount = 0;
        if (body["order_discount_percent"] is { } pct)
            orderDiscount = QuantityRules.RoundMoney(discountBase * QuantityRules.ToMoneyDecimal(Math.Clamp(ReadMoney(pct), 0, 100)) / 100m);
        else if (body["order_discount_total"] is { } sum)
            orderDiscount = Math.Min(discountBase, QuantityRules.ToMoneyDecimal(ReadMoney(sum)));

        return (double)Math.Max(0m, discountBase - orderDiscount);
    }

    private static double ReadMoney(JsonNode? node) =>
        JsonNumericReader.TryToDouble(node, out var v) && double.IsFinite(v) ? v : 0;

    /// <summary>Как в StagingCartService.PushItemsFromSnapshotAsync: весовой — до граммов,
    /// штучный — целым (без TrimEnd, см. там живой баг «10.000 кг ушло как 1»).</summary>
    private static string QuantityText(JsonElement it, double qty) =>
        CartDisplayHelper.LineMustWeigh(it)
            ? qty.ToString("0.###", CultureInfo.InvariantCulture)
            : QuantityRules.PieceText(it, qty); // 2026-10-26 (ХМ2): дробные м/м² в «Хозтоварах», иначе прежнее Math.Round(qty, 0)

    /// <summary>2026-09-29: сумма двух чисел тела запроса («2» + «1» → «3», «1.50» + «0.50» → «2.00»)
    /// для строк одного товара, объединённых в одну позицию. Количество — без хвостовых нулей
    /// (штучное остаётся целым, весовое — до граммов), деньги — до копейки.</summary>
    private static string SumDecimalText(JsonNode? a, JsonNode? b, bool money = false)
    {
        static decimal Read(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue<string>(out var text)
            && decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var number)
                ? number
                : 0m;

        var sum = Read(a) + Read(b);
        return money
            ? sum.ToString("0.00", CultureInfo.InvariantCulture)
            : sum.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static string? Money(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        return decimal.TryParse(OrderDiscountHelper.NormalizeDecimal(raw), NumberStyles.Any,
            CultureInfo.InvariantCulture, out var value)
            ? value.ToString("0.00", CultureInfo.InvariantCulture)
            : null;
    }
}
