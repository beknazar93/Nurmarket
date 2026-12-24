using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Services;

/// <summary>Разбор корзины и строк чека по полям API (как в main.py).</summary>
public static class CartDisplayHelper
{
    /// <summary>Имя кассира из ответа сервера о продаже. Поля называются по-разному в
    /// зависимости от эндпоинта, поэтому перебираем известные: «cashier_display» —
    /// подтверждённое имя в ответе смен, остальные встречаются в ответах по продажам.
    /// Возвращает null, если ни одного нет — вызывающий подставит текущего кассира.</summary>
    public static string? TryCashierName(System.Text.Json.JsonElement sale)
    {
        if (sale.ValueKind != System.Text.Json.JsonValueKind.Object)
            return null;

        foreach (var key in new[] { "user_display", "cashier_display", "cashier_name", "cashier", "user_name", "created_by_name" })
        {
            if (!sale.TryGetProperty(key, out var value) || value.ValueKind != System.Text.Json.JsonValueKind.String)
                continue;

            var text = value.GetString();
            if (!string.IsNullOrWhiteSpace(text) && !System.Guid.TryParse(text, out _))
                return text;
        }

        return null;
    }

    /// <summary>Товары, добавленные через весовой диалог каталога: API иногда не отдаёт is_weight/unit в строке.</summary>
    private static readonly ConcurrentDictionary<string, byte> WeighedProductDisplayHints = new(StringComparer.OrdinalIgnoreCase);

    public static void HintProductWeighedForDisplay(string? productId)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return;
        WeighedProductDisplayHints[productId.Trim()] = 1;
    }

    public static void ClearWeighedProductDisplayHints() => WeighedProductDisplayHints.Clear();
    public static string? TryCartId(JsonElement cart)
    {
        if (cart.ValueKind != JsonValueKind.Object)
            return null;
        if (!cart.TryGetProperty("id", out var id))
            return null;
        return JsonScalarToString(id);
    }

    /// <summary>
    /// Идентификаторы для POST checkout: cart id, sale id, cart_id из JSON (как в PosRefundService).
    /// </summary>
    public static IReadOnlyList<string> CollectCheckoutTargetIds(JsonElement cart, string? primaryCartId)
    {
        var ids = new List<string>();
        void Add(string? id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return;
            id = id.Trim();
            if (!ids.Contains(id, StringComparer.OrdinalIgnoreCase))
                ids.Add(id);
        }

        Add(primaryCartId);
        if (cart.ValueKind != JsonValueKind.Object)
            return ids;

        Add(TryCartId(cart));
        Add(TryResolveCartIdFromSale(cart));
        if (cart.TryGetProperty("sale_id", out var saleIdProp))
            Add(JsonScalarToString(saleIdProp));

        return ids;
    }

    /// <summary>cart_id из ответа продажи (вложенный cart или поле cart_id), без подмены id продажи.</summary>
    public static string? TryResolveCartIdFromSale(JsonElement sale)
    {
        if (sale.ValueKind != JsonValueKind.Object)
            return null;

        if (sale.TryGetProperty("cart_id", out var cartIdProp))
        {
            var cartId = JsonScalarToString(cartIdProp);
            if (!string.IsNullOrEmpty(cartId))
                return cartId;
        }

        if (sale.TryGetProperty("cart", out var cart) && cart.ValueKind == JsonValueKind.Object)
        {
            var nestedId = TryCartId(cart);
            if (!string.IsNullOrEmpty(nestedId))
                return nestedId;
        }

        return null;
    }

    /// <summary>shift_id или shift.id из корзины POS.</summary>
    public static string? TryShiftIdFromCart(JsonElement cart)
    {
        if (cart.ValueKind != JsonValueKind.Object)
            return null;
        if (cart.TryGetProperty("shift_id", out var sid))
        {
            var s = JsonScalarToString(sid);
            if (!string.IsNullOrEmpty(s))
                return s;
        }

        if (!cart.TryGetProperty("shift", out var sh))
            return null;
        if (sh.ValueKind == JsonValueKind.Object && sh.TryGetProperty("id", out var id))
            return JsonScalarToString(id);
        return JsonScalarToString(sh);
    }

    /// <summary>Ответ POST …/shifts/open/.</summary>
    public static string? TryShiftIdFromOpenResponse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        if (root.TryGetProperty("id", out var id))
        {
            var s = JsonScalarToString(id);
            if (!string.IsNullOrEmpty(s))
                return s;
        }

        if (root.TryGetProperty("shift", out var sh) && sh.ValueKind == JsonValueKind.Object &&
            sh.TryGetProperty("id", out var sid))
            return JsonScalarToString(sid);

        return null;
    }

    public static IEnumerable<JsonElement> EnumerateItems(JsonElement cart)
    {
        if (cart.ValueKind != JsonValueKind.Object)
            yield break;

        if (cart.TryGetProperty("items", out var it) && it.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in it.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.Object)
                    yield return el;
            }

            yield break;
        }

        if (cart.TryGetProperty("cart_items", out var ci) && ci.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in ci.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.Object)
                    yield return el;
            }
        }
    }

    /// <summary>Строки готовой продажи/чека: items, cart_items, lines, sale_items (первый непустой массив).</summary>
    public static IEnumerable<JsonElement> EnumerateSaleLineItems(JsonElement sale)
    {
        if (sale.ValueKind != JsonValueKind.Object)
            yield break;

        foreach (var key in new[] { "items", "cart_items", "lines", "sale_items" })
        {
            if (!sale.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array)
                continue;
            var n = 0;
            foreach (var el in arr.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object)
                    continue;
                n++;
                yield return el;
            }

            if (n > 0)
                yield break;
        }
    }

    /// <summary>2026-11-01 (сверка контракта с NBS): реальные значения return_status чека — «none» (не возвращался) / «partial» (частично, остальное вернуть можно) / «full» (целиком).
    /// «Целиком» = «full» + прежние «returned», «fully_returned», «fully_refunded», «refunded» (на случай других версий сервера). «complete / completed» НЕ добавлять — могут значить
    /// «чек завершён». Неизвестное значение игнорируется. Регистр не важен. Статус сам по себе блокирует возврат только если количество не говорит обратного
    /// (см. LineLooksFullyReturned: есть returnable_qty — решает он).</summary>
    private static readonly HashSet<string> FullyReturnedStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "full", "returned", "fully_returned", "fully_refunded", "refunded",
    };

    /// <summary>2026-11-01 (сверка контракта с NBS, п. 5): чек возвращён целиком (return_status = full или status = canceled). У такого долгового чека сервер оставляет старые
    /// remaining_debt / debt_remaining / debt_amount — «долг по чеку» не показываем (остаток долга по нему 0).</summary>
    public static bool IsSaleFullyReturned(JsonElement sale)
    {
        if (sale.ValueKind != JsonValueKind.Object)
            return false;
        if (sale.TryGetProperty("return_status", out var rs) && rs.ValueKind == JsonValueKind.String && IsFullyReturnedStatus(rs.GetString()))
            return true;
        return sale.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String
               && st.GetString()?.Trim().ToLowerInvariant() is "canceled" or "cancelled";
    }

    public static bool IsFullyReturnedStatus(string? status) =>
        !string.IsNullOrWhiteSpace(status) && FullyReturnedStatuses.Contains(status.Trim());

    /// <summary>Позиция полностью возвращена — кнопку «Возврат» скрываем.</summary>
    public static bool LineLooksFullyReturned(JsonElement it)
    {
        if (it.ValueKind != JsonValueKind.Object)
            return true;

        if (TruthyBool(it, "is_returned") || TruthyBool(it, "fully_returned") || TruthyBool(it, "fully_refunded"))
            return true;

        // 2026-11-01 (ответ Умара: в строке чека есть returnable_qty и return_status): сколько можно вернуть — ноль при ненулевом количестве, или статус «возвращено».
        if (TryDouble(it, "returnable_qty") is { } returnableLeft && returnableLeft <= 1e-6 && TryDouble(it, "quantity") is > 0)
            return true;
        // Статус блокирует, только если у строки нет ни returnable_qty, ни данных о возвращённом количестве (иначе решает количество: returnable_qty > 0 — статус игнорируется).
        if (it.TryGetProperty("return_status", out var rst) && rst.ValueKind == JsonValueKind.String && IsFullyReturnedStatus(rst.GetString())
            && TryDouble(it, "returnable_qty") is null
            && (TryDouble(it, "returned_qty") ?? TryDouble(it, "quantity_refunded") ?? TryDouble(it, "returned_quantity") ?? TryDouble(it, "qty_returned") ?? TryDouble(it, "refunded_quantity")) is null)
            return true;

        if (it.TryGetProperty("refund_status", out var rs) && rs.ValueKind == JsonValueKind.String)
        {
            var s = rs.GetString()?.Trim().ToLowerInvariant() ?? "";
            if (s is "full" or "complete" or "done" or "returned")
                return true;
        }

        var q = TryDouble(it, "quantity");
        var qr = TryDouble(it, "returned_qty")
                 ?? TryDouble(it, "quantity_refunded")
                 ?? TryDouble(it, "returned_quantity")
                 ?? TryDouble(it, "qty_returned")
                 ?? TryDouble(it, "refunded_quantity");
        if (q is > 0 && qr is > 0 && qr >= q - 1e-5)
            return true;

        return false;
    }

    public static string? FirstCashboxId(JsonElement data) =>
        TryFirstCashbox(data, out var id, out _) ? id : null;

    /// <summary>Слова в названии кассы, по которым угадываем "основную" — сервер не отдаёт
    /// явного флага (см. комментарий ниже), но на практике компании часто буквально называют
    /// главную кассу так.</summary>
    private static readonly string[] MainCashboxNameHints =
        ["основн", "главн", "центральн", "main", "default", "primary"];

    /// <summary>Основная касса: среди активных (is_active=true) — та, чьё название похоже на
    /// "основная"/"главная" (см. <see cref="MainCashboxNameHints"/>), иначе первая активная по
    /// порядку ответа API; если активных нет вообще — первая в списке. Сервер не отдаёт явного
    /// флага "основная/главная", поэтому это лучшее доступное приближение — для точного выбора
    /// см. <see cref="ListCashboxes"/> и ручной выбор кассы в настройках.</summary>
    public static bool TryFirstCashbox(JsonElement data, out string? id, out string? displayName)
    {
        id = null;
        displayName = null;
        var chosen = PreferMainCashbox(ListCashboxes(data));
        if (chosen is not { } c)
            return false;

        id = c.Id;
        displayName = c.DisplayName;
        return true;
    }

    /// <summary>2026-09-17: тот же выбор "основной" кассы, что и <see cref="TryFirstCashbox"/>,
    /// но из уже разобранного и отфильтрованного списка — раньше автовыбор кассы при запуске
    /// кассы (MainWindow) делал свой отдельный "первая активная по порядку ответа сервера"
    /// без учёта имени "Основная"/"Главная" вообще, потому что дублировал эту логику вручную
    /// вместо вызова TryFirstCashbox — из-за этого правка сентября 2026-09-14/30 (добавление
    /// подсказок по имени) на реальный автовыбор при перезапуске кассы не влияла.</summary>
    public static (string Id, string DisplayName, bool IsActive)? PreferMainCashbox(
        IEnumerable<(string Id, string DisplayName, bool IsActive)> candidates)
    {
        (string Id, string DisplayName, bool IsActive)? firstActive = null;
        (string Id, string DisplayName, bool IsActive)? namedMain = null;
        (string Id, string DisplayName, bool IsActive)? fallback = null;

        foreach (var c in candidates)
        {
            fallback ??= c;
            if (!c.IsActive)
                continue;

            firstActive ??= c;
            if (namedMain is null && MainCashboxNameHints.Any(h => c.DisplayName.Contains(h, StringComparison.OrdinalIgnoreCase)))
                namedMain = c;
        }

        return namedMain ?? firstActive ?? fallback;
    }

    /// <summary>Все кассы из ответа API (id, отображаемое имя, активна ли) — для выбора
    /// вручную в настройках, когда автоопределение выбирает не ту кассу.</summary>
    public static List<(string Id, string DisplayName, bool IsActive)> ListCashboxes(JsonElement data)
    {
        var result = new List<(string, string, bool)>();
        var unnamed = 0;
        foreach (var el in UnwrapListElements(data))
        {
            if (el.ValueKind != JsonValueKind.Object)
                continue;
            var i = TryCashboxId(el);
            if (string.IsNullOrEmpty(i))
                continue;

            // 2026-12-05: касса без названия — понятная подпись (с порядковым номером, чтобы две такие различались), а не служебный номер
            var name = StaffNames.Clean(TryCashboxDisplayName(el)) ?? ReadableNames.Till(null) + (++unnamed > 1 ? $" ({unnamed})" : "");
            var isActive = !el.TryGetProperty("is_active", out var activeEl) ||
                           activeEl.ValueKind != JsonValueKind.False;
            result.Add((i, name, isActive));
        }

        return result;
    }

    public static string? TryCashboxDisplayName(JsonElement c)
    {
        if (c.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var key in new[]
                 {
                     "name", "title", "label", "display_name", "code", "cashbox_name", "number", "short_name",
                 })
        {
            if (c.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
            {
                var s = v.GetString()?.Trim();
                if (!string.IsNullOrEmpty(s))
                    return s;
            }
        }

        return null;
    }

    private static IEnumerable<JsonElement> UnwrapListElements(JsonElement data)
    {
        if (data.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in data.EnumerateArray())
                yield return el;
            yield break;
        }

        if (data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty("results", out var r) &&
            r.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in r.EnumerateArray())
                yield return el;
        }
    }

    private static string? TryCashboxId(JsonElement c)
    {
        foreach (var key in new[] { "id", "pk", "uuid" })
        {
            if (!c.TryGetProperty(key, out var v))
                continue;
            var s = JsonScalarToString(v);
            if (!string.IsNullOrEmpty(s))
                return s;
        }

        return null;
    }

    /// <summary>2026-11-21 (ответ Умара 21.11, п. 6; миграция 0200): название строки для показа и печати — название товара (name_snapshot) + variant_name строки чека/прихода: «Асу» + «Клубничный» → «Асу Клубничный».
    /// Сервер сливает два варианта одного товара в одну строку («Клубничный ×1, Лимонный ×2») — показываем как пришло, в скобках: «Асу (Клубничный ×1, Лимонный ×2)»; суммы и количества не трогаются.
    /// Название уже содержит вариант (строки самой кассы: «Асу Клубничный») — ничего не дописывается. Для сопоставления строк по названию использовать <see cref="ItemName"/>, не это.</summary>
    public static string ItemTitle(JsonElement it)
    {
        var name = ItemName(it);
        if (it.ValueKind != JsonValueKind.Object || !it.TryGetProperty("variant_name", out var v) || v.ValueKind != JsonValueKind.String)
            return name;
        return WithVariant(name, v.GetString());
    }

    /// <summary>2026-11-21: «Асу» + «Клубничный» → «Асу Клубничный»; слитый вариант («Клубничный ×1, Лимонный ×2») — в скобках; вариант уже в названии или пуст — название как есть.</summary>
    public static string WithVariant(string? name, string? variantName)
    {
        var n = (name ?? "").Trim();
        var variant = (variantName ?? "").Trim();
        if (variant.Length == 0 || n.Contains(variant, StringComparison.OrdinalIgnoreCase))
            return n;
        return variant.Contains('×') || variant.Contains(',') ? $"{n} ({variant})" : $"{n} {variant}";
    }

    public static string ItemName(JsonElement it)
    {
        if (it.TryGetProperty("product", out var p) && p.ValueKind == JsonValueKind.Object)
        {
            var n = NameFromProductDict(p);
            if (!string.IsNullOrEmpty(n))
                return n;
        }

        if (it.TryGetProperty("product_snapshot", out var snap) && snap.ValueKind == JsonValueKind.Object)
        {
            var n = NameFromProductDict(snap);
            if (!string.IsNullOrEmpty(n))
                return n;
        }

        foreach (var key in new[]
                 {
                     "product_name", "name", "title", "display_name", "label", "item_name", "description",
                 })
        {
            if (it.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
            {
                var s = v.GetString();
                if (!string.IsNullOrWhiteSpace(s))
                    return s.Trim();
            }
        }

        if (it.TryGetProperty("product_id", out var pid))
        {
            var ps = JsonScalarToString(pid);
            if (!string.IsNullOrEmpty(ps))
                return StaffNames.IsServiceId(ps) ? ReadableNames.ProductById(ps) : $"Товар #{ps}"; // 2026-12-05: служебный номер товара не показываем
        }

        return "—";
    }

    public static string? TryBarcode(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return null;

        foreach (var key in new[] { "barcode", "bar_code", "product_barcode", "ean", "ean13" })
        {
            if (item.TryGetProperty(key, out var value) && JsonScalarToString(value) is { } barcode)
                return barcode;
        }

        foreach (var container in new[] { "product", "product_snapshot" })
        {
            if (!item.TryGetProperty(container, out var product) || product.ValueKind != JsonValueKind.Object)
                continue;
            foreach (var key in new[] { "barcode", "bar_code", "product_barcode", "ean", "ean13" })
            {
                if (product.TryGetProperty(key, out var value) && JsonScalarToString(value) is { } barcode)
                    return barcode;
            }
        }

        return null;
    }

    private static string? NameFromProductDict(JsonElement p)
    {
        foreach (var key in new[] { "name", "title", "display_name", "label" })
        {
            if (p.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
            {
                var s = v.GetString();
                if (!string.IsNullOrWhiteSpace(s))
                    return s.Trim();
            }
        }

        return null;
    }

    /// <summary>2026-10-02, владелец: «скидка у размера есть, а в корзине и в чеке не указана».
    /// Обычная цена товара, записанная при добавлении варианта по акционной цене; null — акции нет.</summary>
    public static double? VariantBasePrice(JsonElement it)
    {
        if (TryDouble(it, "variant_base_price") is not { } basePrice)
            return null;
        return basePrice > UnitPrice(it) + 0.005 ? basePrice : null;
    }

    public static string QuantityPriceLine(JsonElement it)
    {
        var qty = TryDouble(it, "quantity") ?? 1;
        var up = TryDouble(it, "unit_price") ?? 0;
        // 2026-10-20, живая проверка: в окне возврата строка была «1.00 × 15.00 сом» — теперь как в чеке кассы:
        // «1 × 15,00 сом» (MoneyText). Только показ — эта строка нигде не разбирается и не печатается.
        return $"{qty.ToString("0.###", CultureInfo.InvariantCulture)} × {MoneyText.Som(up)}";
    }

    /// <summary>2026-09-13, живой баг: повторная печать чека показывала "2,000 x 0,00 = 0,00"
    /// для всех строк — раньше здесь было только одно поле "unit_price" без запасных
    /// вариантов (в отличие от LineTotal ниже, у которого их 8). Для поштучных/пакетных строк
    /// сервер присылает sale_package_id ВМЕСТО unit_price (см. SalePackageId) — прямого поля
    /// цены там может не быть вовсе, хотя сумма строки (line_total/amount/...) есть. Теперь при
    /// отсутствии unit_price цена восстанавливается делением найденной суммы строки на
    /// количество — тем же способом, каким LineTotal ниже устойчив к разным именам полей.</summary>
    public static double UnitPrice(JsonElement it)
    {
        if (TryDouble(it, "unit_price") is { } direct)
            return direct;

        var qty = TryDouble(it, "quantity") ?? 0;
        if (qty <= 1e-9)
            return 0;

        foreach (var key in new[]
                 {
                     "line_total", "line_total_amount", "line_amount", "amount", "total", "sum",
                     "total_price", "line_total_display", "subtotal", "line_sum", "total_sum",
                 })
        {
            if (TryDouble(it, key) is { } total)
                return total / qty;
        }

        return 0;
    }

    /// <summary>ID упаковки для поштучной продажи (см. ProductPackageOption.Id) — если задан,
    /// StagingCartService при оформлении отправляет его серверу как "sale_package_id" ВМЕСТО
    /// unit_price, как это делает сайт: сервер сам подставляет цену пачки и не спотыкается
    /// о проверку "цена не ниже закупочной", которая иначе применяется при ручном оверрайде
    /// unit_price на базовом товаре.</summary>
    /// <summary>2026-10-01, магазин одежды: вариант товара NurCRM (размер/цвет) в строке чека —
    /// уходит на сервер как "variant_id" (StagingCartService), сервер берёт цену и остаток варианта.</summary>
    public static string? ServerVariantId(JsonElement it) =>
        it.TryGetProperty("server_variant_id", out var el) && el.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(el.GetString())
            ? el.GetString()
            : null;

    public static string? SalePackageId(JsonElement it) =>
        it.TryGetProperty("sale_package_id", out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    public static string LineTotal(JsonElement it)
    {
        foreach (var key in new[]
                 {
                     "line_total", "line_total_amount", "line_amount", "amount", "total", "sum",
                     "total_price", "line_total_display", "subtotal", "line_sum", "total_sum",
                 })
        {
            if (TryDouble(it, key) is { } v)
                return FormatMoney(v);
        }

        try
        {
            var q = TryDouble(it, "quantity") ?? 0;
            var up = TryDouble(it, "unit_price") ?? 0;
            // 2026-09-28: та же скидка строки, что и в итоге чека (EffectiveLineDiscount).
            var disc = EffectiveLineDiscount(it);
            if (q > 0 && up >= 0)
                return FormatMoney(q * up - disc);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Cart line total fallback used: {ex.GetType().Name}", "DEBUG");
        }

        return FormatMoney(0);
    }

    public static double TotalDue(JsonElement cart) =>
        CartTotalsCalculator.Calculate(cart).TotalDue;

    private static JsonElement TryTotals(JsonElement cart) =>
        cart.TryGetProperty("totals", out var t) && t.ValueKind == JsonValueKind.Object ? t : default;

    public static string FormatMoney(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    private static double? TryDouble(JsonElement obj, string prop)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(prop, out var v))
            return null;
        return JsonNumericReader.TryToDouble(v, out var d) ? d : null;
    }

    private static string? JsonScalarToString(JsonElement v) =>
        v.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(v.GetString()) ? null : v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };

    public static string? TryItemId(JsonElement it) =>
        it.ValueKind == JsonValueKind.Object && it.TryGetProperty("id", out var id) ? JsonScalarToString(id) : null;

    /// <summary>Идентификатор строки продажи (id, line_id, sale_line_id, cart_item_id).</summary>
    public static string? TrySaleLineRecordId(JsonElement it)
    {
        if (it.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var key in new[] { "id", "line_id", "sale_line_id", "cart_item_id" })
        {
            if (!it.TryGetProperty(key, out var v))
                continue;
            var s = JsonScalarToString(v);
            if (!string.IsNullOrEmpty(s))
                return s;
        }

        return null;
    }

    /// <summary>ID строки возврата по product_id в ответе продажи/корзины.</summary>
    public static string? TryRefundLineIdForProduct(JsonElement sale, string? productId)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return null;

        foreach (var line in EnumerateSaleLineItems(sale))
        {
            var pid = TryProductId(line);
            if (!string.Equals(pid, productId.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;
            var lineId = TryRefundLineId(line);
            if (!string.IsNullOrEmpty(lineId))
                return lineId;
        }

        return null;
    }

    /// <summary>ID строки для возврата: cart_item_id / sale_line_id, не путать с product_id.</summary>
    public static string? TryRefundLineId(JsonElement it)
    {
        if (it.ValueKind != JsonValueKind.Object)
            return null;

        var productId = TryProductId(it);
        foreach (var key in new[]
                 {
                     "cart_item_id", "sale_line_id", "line_id", "item_id", "pos_line_id", "sale_item_id",
                 })
        {
            if (!it.TryGetProperty(key, out var v))
                continue;
            var s = JsonScalarToString(v);
            if (!string.IsNullOrEmpty(s))
                return s;
        }

        if (it.TryGetProperty("id", out var idEl))
        {
            var id = JsonScalarToString(idEl);
            if (!string.IsNullOrEmpty(id)
                && (string.IsNullOrEmpty(productId)
                    || !string.Equals(id, productId, StringComparison.OrdinalIgnoreCase)))
                return id;
        }

        return null;
    }

    /// <summary>Количество, доступное к возврату (с учётом уже возвращённого).</summary>
    public static double RefundableQuantity(JsonElement it)
    {
        var qty = LineQuantity(it);
        // 2026-11-01 (ответ Умара): сервер сам называет остаток к возврату — returnable_qty точнее, чем разность количеств.
        if (TryDouble(it, "returnable_qty") is { } serverReturnable)
            return serverReturnable > 1e-6 ? serverReturnable : 0;
        var returned = TryDouble(it, "returned_qty")
                       ?? TryDouble(it, "quantity_refunded")
                       ?? TryDouble(it, "returned_quantity")
                       ?? TryDouble(it, "qty_returned")
                       ?? TryDouble(it, "refunded_quantity")
                       ?? 0;
        var left = qty - returned;
        return left > 1e-6 ? left : 0;
    }

    /// <summary>ID товара для POST add-item: product_id или product.id.</summary>
    /// <summary>Строка «Доп. услуга» без товара (2026-09-07, см. ReceiptSnapshotCartEditor.AddCustomItem):
    /// при переносе чека на сервер уходит запросом custom-item, а не add-item.</summary>
    public static bool IsCustomLine(JsonElement it) =>
        it.ValueKind == JsonValueKind.Object
        && it.TryGetProperty("is_custom", out var flag)
        && (flag.ValueKind == JsonValueKind.True
            || (flag.ValueKind == JsonValueKind.String
                && string.Equals(flag.GetString(), "true", StringComparison.OrdinalIgnoreCase)));

    public static string? TryProductId(JsonElement it)
    {
        if (it.ValueKind != JsonValueKind.Object)
            return null;
        if (it.TryGetProperty("product_id", out var pid))
        {
            var s = JsonScalarToString(pid);
            if (!string.IsNullOrEmpty(s))
                return s;
        }

        if (!it.TryGetProperty("product", out var p))
            return null;

        // В некоторых ответах API product — это сразу UUID строкой.
        if (p.ValueKind is JsonValueKind.String or JsonValueKind.Number)
        {
            var s = JsonScalarToString(p);
            return string.IsNullOrEmpty(s) ? null : s;
        }

        if (p.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "id", "pk", "uuid" })
            {
                if (!p.TryGetProperty(key, out var id))
                    continue;
                var s = JsonScalarToString(id);
                if (!string.IsNullOrEmpty(s))
                    return s;
            }
        }

        return null;
    }

    public static double LineQuantity(JsonElement it) => TryDouble(it, "quantity") ?? 1.0;

    /// <summary>2026-09-13, живой баг: строка продана ШТУКАМИ (sale_package_id — поштучно из
    /// упаковки, см. SalePackageId), а остаток товара в каталоге хранится в УПАКОВКАХ. Списание
    /// напрямую вычитало число проданных штук из остатка в упаковках — продажа 3 шт из упаковки
    /// по 12 шт съедала 3 "упаковки" (36 фантомных штук) вместо правильных 3/12 упаковки. Эта
    /// функция — единственное место конвертации количества строки в единицы остатка каталога;
    /// используется и при списании (PosCheckoutService/StockSyncService), и при подсчёте
    /// зарезервированного количества (StockAvailabilityService), чтобы не разойтись.</summary>
    public static double LineQuantityInStockUnits(JsonElement it, CatalogProductTileVm? tile)
    {
        var qty = LineQuantity(it);
        // 2026-11-13 (ответ Умара, строймаркет): строка в единице продажи (sale_unit: упаковка 1,44 м²) — количество в УПАКОВКАХ, остаток товара в базовых единицах (м²):
        // списывается qty × factor — как на сервере. Одна точка пересчёта на списание, резерв, возврат и офлайн-очередь.
        if (ProductSaleUnits.LineKey(it) is not null)
            return (double)(QuantityRules.ToMoneyDecimal(qty) * ProductSaleUnits.LineFactor(it, tile?.Id ?? TryProductId(it)));
        var packageId = SalePackageId(it);
        if (string.IsNullOrEmpty(packageId))
            return qty;
        if (tile?.PieceOption is { } piece && string.Equals(piece.Id, packageId, StringComparison.OrdinalIgnoreCase) && piece.QuantityInPackage > 0)
            return qty / piece.QuantityInPackage;
        // 2026-12-22 (аудит Д-3): плитки нет (каталог в эту секунду заменяется в фоне) или у неё другая упаковка — штук в пачке из самой строки (pack_units, ставится при добавлении);
        // раньше штуки из пачки списывались с остатка как целые пачки.
        if (TryDouble(it, ReceiptSnapshotCartEditor.PackUnitsField) is > 1 and var own && double.IsFinite(own))
            return qty / own;
        return qty;
    }

    /// <summary>Параметр discount_total для add-item, если в строке была скидка.</summary>
    public static string? OptionalDiscountTotalParam(JsonElement it)
    {
        // Скидка в процентах лежит в строке как discount_percent, а сервер при добавлении
        // строки принимает только сумму. 2026-09-24, живой баг: «Оплата не прошла — касса
        // показала 36,00, сервер посчитал 40,00» — скидка 10% на строку молча терялась при
        // переносе чека на сервер, и оплата останавливалась на сверке суммы.
        //
        // 2026-09-28, продажа №1136: раньше здесь был СВОЙ разбор скидки (первое поле, даже
        // нулевое), а итог чека (CartTotalsCalculator) читал скидку по-своему, и акции товара
        // (PromotionRules) не видел никто. Теперь тело запроса, экран и окно оплаты берут скидку
        // строки из одной функции — EffectiveLineDiscount.
        // 2026-11-27 (акции v2): у строки с акцией v2 скидку акции сервер считает сам — передаём только ручную скидку, которую он примет (PromoV2Cart).
        var d = PromoV2Cart.Of(it) is { } v2 ? v2.Manual : EffectiveLineDiscount(it);
        return d > 1e-6 ? FormatMoney(d) : null;
    }

    /// <summary>2026-09-28: скидка строки, которую поставил кассир (кнопка % у строки, раскладка
    /// бонусов, перенос из отложенного чека): первое положительное из discount_total /
    /// line_discount / discount, иначе discount_percent от суммы строки — до копейки.
    /// Раньше та же логика жила в CartTotalsCalculator.ReadDiscount.</summary>
    public static double ManualLineDiscount(JsonElement it)
    {
        var d = ManualLineDiscountUncapped(it);
        // 2026-11-29 (деньги, весовой товар со скидкой 100 %): скидка весовой строки не выше суммы строки по правилу сервера (вниз) — иначе 16 860,05 при строке 16 860,04, итог −0,01 и блок оплаты.
        // Меняется только скидка, дошедшая до суммы строки; обычные строки и неполные скидки — как были.
        if (d > 0 && LineIsWeightProduct(it))
        {
            var cap = QuantityRules.WeighedLineDiscountCap(WeighedAmount.Gross(it, LineQuantity(it), UnitPrice(it)));
            if (QuantityRules.ToMoneyDecimal(d) > cap)
                return (double)cap;
        }
        return d;
    }

    private static double ManualLineDiscountUncapped(JsonElement it)
    {
        foreach (var key in new[] { "discount_total", "line_discount", "discount" })
        {
            if (TryDouble(it, key) is { } v && v > 0)
                return v;
        }

        if (TryDouble(it, "discount_percent") is { } pct && pct > 0)
        {
            // 2026-11-01 (ответ Умара, округление): процент — от НЕокруглённой суммы строки (количество × цена), а не от суммы, уже
            // округлённой до копейки; сама скидка уходит на сервер суммой, поэтому её округляем до копейки (половина вверх).
            var grossExact = QuantityRules.GrossExact(LineQuantity(it), UnitPrice(it));
            return (double)Math.Round(grossExact * QuantityRules.ToMoneyDecimal(Math.Min(pct, 100)) / 100m, 2, MidpointRounding.AwayFromZero);
        }

        return 0;
    }

    /// <summary>2026-09-28, денежный баг продажи №1136 (касса взяла 50,00, сервер провёл 42,50):
    /// ЕДИНСТВЕННОЕ место, где решается скидка строки чека, — для итога на экране, в окне оплаты,
    /// в теле запроса на сервер, в печатном чеке. Если у товара есть акции NurCRM
    /// (PromotionRules), скидку строки назначает сервер по акции, а скидку кассира не принимает, —
    /// поэтому и касса считает ровно так же. Иначе — скидка кассира (ManualLineDiscount).</summary>
    public static double EffectiveLineDiscount(JsonElement it)
    {
        if (it.ValueKind != JsonValueKind.Object)
            return 0;
        // 2026-11-27 (акции v2): метка расчёта акций в строке (PromoV2Cart) — скидка по акциям + ручная, которую примет сервер.
        if (PromoV2Cart.Of(it) is { } v2)
            return v2.Promo + v2.Manual;
        return PromotionRules.LineDiscount(it, LineQuantity(it), UnitPrice(it)) ?? ManualLineDiscount(it);
    }

    /// <summary>2026-11-01 (опыты на сервере NBS): «весовая» для ПОДЫТОГА чека — только товар с признаком <c>is_weight</c> (так считает сервер:
    /// сумму таких строк он округляет вниз). НЕ по единице «кг», НЕ по названию и НЕ по дробному количеству — «Доп. услуга» без товара
    /// и «Алма» в кг с <c>is_weight: false</c> весовыми не считаются. Признак строка получает при добавлении (LocalCartService.BuildLine → is_weight).</summary>
    public static bool LineIsWeightProduct(JsonElement it)
    {
        if (it.ValueKind != JsonValueKind.Object || string.IsNullOrEmpty(TryProductId(it)))
            return false;

        // 2026-11-01 (владелец «10 из 10», is_weight): признак товара с сервера, записанный в строку при добавлении (tile.ServerIsWeight), — главный:
        // «Алма» в кг с is_weight=false весовой не считается. Нет признака (старая запись базы, строка с сервера) — прежняя эвристика ниже.
        if (it.TryGetProperty("server_is_weight", out var serverFlag) && serverFlag.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return serverFlag.ValueKind == JsonValueKind.True;

        if (TruthyBool(it, "is_weight") || TruthyBool(it, "is_weigh") || TruthyBool(it, "is_wait") || TruthyBool(it, "is_weight_product"))
            return true;

        foreach (var key in new[] { "product", "product_snapshot" })
        {
            if (it.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Object
                && (TruthyBool(p, "is_weight") || TruthyBool(p, "is_weight_product") || TruthyBool(p, "must_weigh")))
                return true;
        }

        return false;
    }

    /// <summary>Шаг 0.05 (кг) или 1 (шт).</summary>
    public static bool LineMustWeigh(JsonElement it)
    {
        if (it.ValueKind != JsonValueKind.Object)
            return false;

        if (TruthyBool(it, "is_wait") || TruthyBool(it, "is_weigh") || TruthyBool(it, "is_weight"))
            return true;

        // Частые имена полей в ответах API для весовой строки
        if (TruthyBool(it, "is_weight_product") || TruthyBool(it, "sale_as_weight") ||
            TruthyBool(it, "sells_by_weight") || TruthyBool(it, "by_weight") ||
            TruthyBool(it, "weight_product") || TruthyBool(it, "is_kg"))
            return true;

        if (SaleModeImpliesWeight(it))
            return true;

        if (DictHasKgUnit(it))
            return true;

        if (it.TryGetProperty("product", out var p) && p.ValueKind == JsonValueKind.Object && ProductMustWeigh(p))
            return true;

        if (it.TryGetProperty("product_snapshot", out var s) && s.ValueKind == JsonValueKind.Object && ProductMustWeigh(s))
            return true;

        var pid = TryProductId(it);
        if (!string.IsNullOrEmpty(pid) && WeighedProductDisplayHints.ContainsKey(pid))
            return true;

        return NameLooksWeighed(ItemName(it));
    }

    private static readonly string[] WeightNameHints =
    {
        "карто", "картоф", "помид", "томат", "огур", "лук", "морков", "капуст",
        "яблок", "банан", "апельсин", "груш", "перец", "свекл", "свёкл",
    };

    /// <summary>
    /// Подсказка должна совпасть с началом отдельного слова и допускать только короткое
    /// словоизменительное окончание («яблок+и», «морков+ь»). Иначе «Сок апельсиновый»
    /// или «Лукошко» ошибочно считались бы весовыми из-за случайной подстроки.
    /// </summary>
    private static readonly Regex[] WeightNameHintPatterns = WeightNameHints
        .Select(h => new Regex(
            $@"(?<![\p{{L}}\p{{Nd}}]){Regex.Escape(h)}\p{{L}}{{0,3}}(?![\p{{L}}])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant))
        .ToArray();

    private static bool NameLooksWeighed(string name)
    {
        var raw = name.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(raw))
            return false;
        return WeightNameHintPatterns.Any(p => p.IsMatch(raw));
    }

    /// <summary>Как _product_must_weigh в main.py — для каталога и диалога взвешивания.</summary>
    public static bool ProductMustWeigh(JsonElement p) => ProductMustWeigh(p, null);

    /// <param name="props">2026-10-04, отчёт о производительности (п. 16): поля товара, заранее собранные
    /// одним проходом (ProductCatalogMapper.TryTile, JsonProps) — те же правила, без ~25 переборов полей.</param>
    internal static bool ProductMustWeigh(JsonElement p, IReadOnlyDictionary<string, JsonElement>? props) =>
        TruthyBool(p, "is_wait", props) || TruthyBool(p, "is_weigh", props) || TruthyBool(p, "is_weight", props) ||
        TruthyBool(p, "is_weight_product", props) ||
        TruthyBool(p, "sale_as_weight", props) || TruthyBool(p, "sells_by_weight", props) || DictHasKgUnit(p, props) ||
        ProductTypeImpliesWeight(p, props);

    private static bool DictHasKgUnit(JsonElement d, IReadOnlyDictionary<string, JsonElement>? props = null)
    {
        if (d.ValueKind != JsonValueKind.Object)
            return false;
        foreach (var key in new[]
                 {
                     "unit", "unit_display", "measure_unit", "sale_unit", "uom", "unit_code", "uom_code",
                     "sale_unit_code", "measurement_unit", "primary_unit", "default_unit", "base_unit",
                     "pricing_unit", "stock_unit", "weight_unit",
                 })
        {
            if (JsonProps.TryGet(d, props, key, out var u) && UnitIsKg(u))
                return true;
        }

        return false;
    }

    /// <summary>Режим продажи строкой: weight / kg / вес и т.п.</summary>
    private static bool ProductTypeImpliesWeight(JsonElement p, IReadOnlyDictionary<string, JsonElement>? props = null)
    {
        if (p.ValueKind != JsonValueKind.Object)
            return false;
        foreach (var key in new[] { "type", "product_type", "kind", "sale_kind" })
        {
            if (!JsonProps.TryGet(p, props, key, out var v) || v.ValueKind != JsonValueKind.String)
                continue;
            var s = v.GetString()?.Trim().ToLowerInvariant() ?? "";
            if (s.Length == 0)
                continue;
            if (s.Contains("weight", StringComparison.Ordinal) || s.Contains("weigh", StringComparison.Ordinal))
                return true;
            if (s.Contains("вес", StringComparison.Ordinal) || s is "kg" or "weighable" or "weighted")
                return true;
        }

        return false;
    }

    private static bool SaleModeImpliesWeight(JsonElement it)
    {
        if (it.ValueKind != JsonValueKind.Object)
            return false;
        foreach (var key in new[] { "sale_mode", "sale_type", "pricing_mode", "quantity_mode", "unit_mode" })
        {
            if (!it.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.String)
                continue;
            var s = v.GetString()?.Trim().ToLowerInvariant() ?? "";
            if (s.Length == 0)
                continue;
            if (s.Contains("weight", StringComparison.Ordinal) || s.Contains("weigh", StringComparison.Ordinal))
                return true;
            if (s.Contains("кг", StringComparison.Ordinal) || s is "kg" or "кg")
                return true;
            if (s.Contains("вес", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static bool UnitIsKg(JsonElement unit) =>
        unit.ValueKind switch
        {
            JsonValueKind.String => UnitStringIsKg(unit.GetString()),
            JsonValueKind.Object => UnitObjectLooksLikeKg(unit),
            _ => false,
        };

    private static bool UnitObjectLooksLikeKg(JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object)
            return false;
        foreach (var p in o.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.String && UnitStringIsKg(p.Value.GetString()))
                return true;
            if (p.Value.ValueKind == JsonValueKind.Object && UnitObjectLooksLikeKg(p.Value))
                return true;
        }

        return false;
    }

    private static bool UnitStringIsKg(string? raw)
    {
        raw = (raw ?? "").Trim().ToLowerInvariant();
        if (raw.Length == 0)
            return false;
        var compact = raw.Replace(" ", "", StringComparison.Ordinal).Replace(".", "", StringComparison.Ordinal);
        // Граммы — не считаем «весовой позицией в кг» для подписи в корзине
        if (compact is "г" or "гр" or "gram" or "grams")
            return false;
        if (compact is "кг" or "kg" or "kг" or "kilogram" or "kilograms")
            return true;
        if (raw.Contains("килограм", StringComparison.Ordinal))
            return true;
        if (compact.EndsWith("кг", StringComparison.Ordinal) || raw.EndsWith(" kg", StringComparison.Ordinal))
            return true;
        return false;
    }

    private static bool TruthyBool(JsonElement obj, string prop, IReadOnlyDictionary<string, JsonElement>? props = null)
    {
        if (obj.ValueKind != JsonValueKind.Object || !JsonProps.TryGet(obj, props, prop, out var v))
            return false;
        if (v.ValueKind == JsonValueKind.True)
            return true;
        if (v.ValueKind == JsonValueKind.False)
            return false;
        if (v.ValueKind == JsonValueKind.String)
        {
            var s = v.GetString()?.Trim().ToLowerInvariant();
            return s is "1" or "true" or "yes" or "on";
        }

        if (v.ValueKind == JsonValueKind.String)
        {
            var s = v.GetString()?.Trim().ToLowerInvariant();
            return s is "1" or "true" or "yes" or "on";
        }

        if (v.ValueKind == JsonValueKind.Number)
            return JsonNumericReader.TryToDouble(v, out var d) && Math.Abs(d) > double.Epsilon;

        return false;
    }

    public static double WeightStepKg => (double)JsonNumericReader.WeightStepKg;

    public static string FormatWeightQuantity(double kg) => JsonNumericReader.FormatWeightDisplay(kg);
}
