using NurMarketKassa.Interfaces;
using NurMarketKassa.Models.Pos;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NurMarketKassa.Services;

public static partial class ReceiptSnapshotCartEditor
{
    public static void AddProduct(ICartService cart, CatalogProductTileVm product, double qty) =>
        AddProduct(cart, product, qty, unitPriceOverride: null);

    /// <summary>Доп. штрихкод варианта товара (2026-09-21): nameOverride — комбинированное
    /// название строки («Название товара + название варианта»), см. BasketPanelViewModel.ResolveVariantLineName.</summary>
    public static void AddProduct(ICartService cart, CatalogProductTileVm product, double qty, string? nameOverride) =>
        AddProduct(cart, product, qty, unitPriceOverride: null, salePackageId: null, nameOverride: nameOverride);

    public static void AddProduct(ICartService cart, CatalogProductTileVm product, double qty, double? unitPriceOverride) =>
        AddProduct(cart, product, qty, unitPriceOverride, salePackageId: null);

    public static void AddProduct(
        ICartService cart, CatalogProductTileVm product, double qty, double? unitPriceOverride, string? salePackageId) =>
        AddProduct(cart, product, qty, unitPriceOverride, salePackageId, nameOverride: null);

    public static void AddProduct(
        ICartService cart, CatalogProductTileVm product, double qty, double? unitPriceOverride, string? salePackageId,
        string? nameOverride)
    {
        ArgumentNullException.ThrowIfNull(product);
        if (!double.IsFinite(qty) || qty <= 0)
            throw new ArgumentOutOfRangeException(nameof(qty), "Количество должно быть больше нуля.");

        EnsureCart(cart);
        var root = ParseRoot(cart);
        var items = root["items"] as JsonArray ?? new JsonArray();
        root["items"] = items;

        // Восстанавливаем product_id, если он отсутствует или повреждён
        RepairMissingProductIds(items);

        var unitPrice = unitPriceOverride ?? ParsePrice(product.PriceLine);
        var productId = product.Id;
        var title = string.IsNullOrWhiteSpace(nameOverride) ? product.Title : nameOverride;
        var variantName = string.IsNullOrWhiteSpace(nameOverride) ? null : nameOverride.Trim();

        // Сливаем только со строкой той же цены за единицу — иначе, например, продажа целой
        // упаковкой и поштучная продажа того же товара (или наоборот, в любом порядке
        // добавления) слились бы в одну строку по чужой цене и исказили сумму чека.
        //
        // 2026-09-29, жалоба магазина «при сканировании доп. штрихкода резко переходит на
        // основное»: скан доп. штрихкода варианта («Asu Клубничный») сливался в уже пробитую
        // строку основного товара («Asu» — количество +1, варианта в чеке нет), и наоборот.
        // Теперь вариант — своя строка: сливаются только строки того же варианта (у основного
        // товара варианта нет). Исключения — весовой товар и товар с акцией NurCRM: сервер
        // хранит такой товар одной строкой и считает акцию от её суммы, две строки дали бы
        // другую скидку, чем у сервера, — они сливаются, как раньше. На сервер строки одного
        // товара уходят одной позицией (QuickCheckoutBody / StagingCartService) — сервер
        // вариантов не различает (проверено на тестовом аккаунте: скан доп. штрихкода даёт строку
        // с названием основного товара, своё название строки add-item и PATCH не принимают).
        // 2026-12-21 (ответ Умара 21.12): пачка и штуки того же товара (sale_package_id) — разные строки и при одной цене; штуки одной упаковки сливаются.
        var existing = FindLineByProductIdAndPrice(items, productId, unitPrice, variantName, matchVariant: true, matchPackage: true, salePackageId: salePackageId);
        if (existing == null && (product.MustWeigh || PromotionRules.ApplyToLine(new JsonObject(), productId)))
            existing = FindLineByProductIdAndPrice(items, productId, unitPrice, variantName: null, matchVariant: false, matchPackage: true, salePackageId: salePackageId);

        if (existing != null)
        {
            // Если товар уже есть в чеке — просто увеличиваем количество, НЕ проверяя MustWeigh
            var oldQty = JsonNumericReader.ToDouble(existing["quantity"]);
            // 2026-10-26 (ХМ2): «Хозтовары» + дробная единица (м, м², л) — сумма по шагу единицы; иначе прежнее oldQty + qty.
            existing["quantity"] = QuantityRules.MergeQuantity(existing, product, salePackageId, oldQty, qty);
            // 2026-11-26: к строке «По сумме» добавили вес — точная сумма строки растёт на вес × цену (сервер принимает у такого товара одну строку, duplicate_line).
            if (existing[WeighedAmount.Field] is not null)
                AddWeightToAmountLine(existing, qty, unitPrice);

            // Исправляем потенциальный баг, когда is_weight ошибочно стало true после возврата в чек
            if (existing["is_weight"]?.GetValue<bool>() != product.MustWeigh)
            {
                existing["is_weight"] = product.MustWeigh;
                if (existing["product"] is JsonObject productObj)
                {
                    productObj["must_weigh"] = product.MustWeigh;
                }
            }

            // 2026-09-28: акции товара могли смениться с момента первого добавления.
            PromotionRules.ApplyToLine(existing, productId);
            RecalcLine(existing);
        }
        else
        {
            var line = BuildLine(productId, title, product.Barcode, unitPrice, qty, product.MustWeigh, salePackageId, product.ServerIsWeight);
            QuantityRules.StampLine(line, product, salePackageId); // 2026-10-26 (ХМ2): метка дробной строки (только «Хозтовары»)
            // 2026-12-22 (аудит Д-3): штук в упаковке — в самой строке (только для кассы, на сервер не уходит): если плитку в эту секунду не найти (каталог заменяется в фоне),
            // списание и резерв всё равно считают штуки долей пачки, а не целыми пачками (CartDisplayHelper.LineQuantityInStockUnits).
            if (!string.IsNullOrWhiteSpace(salePackageId) && product.PieceOption is { } pieceOpt && PackStockText.Applies(pieceOpt)
                && string.Equals(pieceOpt.Id?.Trim(), salePackageId.Trim(), StringComparison.OrdinalIgnoreCase))
                line[PackUnitsField] = pieceOpt.QuantityInPackage;
            // 2026-10-27 (ревью денег, К-5): строка с явной ценой (поштучно из пачки) помечается ВСЕГДА, а не только по id упаковки: id бывает пустым
            // (пачка из офлайн-карточки, id не строкой), и тогда сверка цен подставила бы цене штуки цену целой пачки.
            if (unitPriceOverride != null)
                line[PieceSaleField] = true;
            // 2026-09-29: метка варианта — по ней следующий скан того же варианта сливается в эту
            // строку, а скан основного штрихкода или другого варианта — нет.
            if (variantName != null)
            {
                line[VariantNameField] = variantName;
                if (VariantPart(variantName, product.Title) is { } part)
                    line[VariantPartField] = part; // 2026-11-21: на сервер — только название варианта (items[].variant_name)
            }
            items.Add(line);
        }

        if (product.MustWeigh)
            CartDisplayHelper.HintProductWeighedForDisplay(productId);

        RecalcCartTotals(root);
        ApplyRoot(cart, root);
    }

    /// <summary>2026-11-13 (ответ Умара, строймаркет): добавить товар в единице продажи (упаковка 1,44 м²). Количество — в УПАКОВКАХ; цена — цена упаковки
    /// (опт — <c>wholesale_price</c> упаковки). В строке: <c>sale_unit</c> (id/код — уходит на сервер), <c>sale_unit_factor</c> (сколько базовых единиц; по нему остаток
    /// списывается qty × factor, см. CartDisplayHelper.LineQuantityInStockUnits), метка piece_sale (цену не сверять с карточкой товара). Сливается только со строкой той же единицы.
    /// Цены упаковки нет в карточке — берём цену товара × множитель (как посчитал бы сервер).</summary>
    public static void AddSaleUnit(ICartService cart, CatalogProductTileVm product, ProductSaleUnits.Unit unit, double qty, bool wholesale = false)
    {
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(unit);
        if (!double.IsFinite(qty) || qty <= 0)
            throw new ArgumentOutOfRangeException(nameof(qty), "Количество должно быть больше нуля.");
        if (unit.Factor <= 0m)
            throw new ArgumentOutOfRangeException(nameof(unit), "Множитель единицы продажи должен быть больше нуля.");
        // 2026-11-14 (ответ Умара 13.11 вечер): сервер знает единицу только по id; без id упаковкой не продаём (код pack серверу не годится).
        if (!unit.HasServerId)
            throw new SaleUnitNotSavedException();

        EnsureCart(cart);
        var root = ParseRoot(cart);
        var items = root["items"] as JsonArray ?? new JsonArray();
        root["items"] = items;
        RepairMissingProductIds(items);

        var retail = unit.Price is > 0m
            ? (double)unit.Price.Value
            : (double)QuantityRules.RoundMoney(QuantityRules.ToMoneyDecimal(ParsePrice(product.PriceLine)) * unit.Factor);
        var useWholesale = wholesale && unit.WholesalePrice is > 0m;
        var unitPrice = useWholesale ? (double)unit.WholesalePrice!.Value : retail;
        var key = unit.Key;

        JsonObject? existing = null;
        foreach (var node in items)
        {
            if (node is JsonObject obj && string.Equals(ExtractId(obj["product_id"]) ?? (obj["product"] is JsonObject po ? ExtractId(po["id"]) : null), product.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(LineSaleUnitKey(obj), key, StringComparison.OrdinalIgnoreCase))
            {
                existing = obj;
                break;
            }
        }

        if (existing != null)
        {
            existing["quantity"] = JsonNumericReader.ToDouble(existing["quantity"]) + qty;
            RecalcLine(existing);
        }
        else
        {
            var title = $"{product.Title} · {unit.Label(product.Unit)}";
            var line = BuildLine(product.Id, title, string.IsNullOrWhiteSpace(unit.Barcode) ? product.Barcode : unit.Barcode, unitPrice, qty, false, null, product.ServerIsWeight);
            line["sale_unit"] = key;
            line["sale_unit_factor"] = (double)unit.Factor;
            line["unit"] = string.IsNullOrWhiteSpace(unit.Name) ? Tr.T("Упаковка", "Таңгак", "Pack", "Paket", "Qadoq") : unit.Name.Trim();
            line[PieceSaleField] = true;
            if (useWholesale)
            {
                line["retail_price"] = retail;
                line["is_wholesale"] = true;
            }
            items.Add(line);
        }

        RecalcCartTotals(root);
        ApplyRoot(cart, root);
    }

    /// <summary>Ключ единицы продажи строки (поле <c>sale_unit</c>), null — строка в базовой единице.</summary>
    private static string? LineSaleUnitKey(JsonObject line) =>
        line["sale_unit"] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    /// <summary>«Доп. услуга» (2026-09-07): строка чека без товара — product_id/product отсутствуют,
    /// is_custom = true (по нему StagingCartService при оплате отправляет её на сервер запросом
    /// custom-item, а не add-item). Каждая услуга — отдельная строка, с другими не сливается.
    /// Отрицательная unitPrice = «Расход» (вычитается из чека, см. RecalcLine). Имя кладём и в
    /// product_name, и в name — оба читает CartDisplayHelper.ItemName.</summary>
    public static void AddCustomItem(ICartService cart, string name, double unitPrice, double qty)
    {
        var title = (name ?? "").Trim();
        if (title.Length == 0)
            throw new ArgumentException("Не указано название услуги.", nameof(name));
        if (!double.IsFinite(qty) || qty <= 0)
            throw new ArgumentOutOfRangeException(nameof(qty), "Количество должно быть больше нуля.");
        if (!double.IsFinite(unitPrice) || Math.Abs(unitPrice) < 0.005)
            throw new ArgumentOutOfRangeException(nameof(unitPrice), "Сумма услуги должна быть отлична от нуля.");

        EnsureCart(cart);
        var root = ParseRoot(cart);
        var items = root["items"] as JsonArray ?? new JsonArray();
        root["items"] = items;
        RepairMissingProductIds(items);

        var line = new JsonObject
        {
            ["id"] = "line-" + Guid.NewGuid().ToString("N"),
            ["product_name"] = title,
            ["name"] = title,
            ["quantity"] = qty,
            ["unit_price"] = unitPrice,
            ["is_weight"] = false,
            ["is_custom"] = true,
        };
        RecalcLine(line);
        items.Add(line);

        RecalcCartTotals(root);
        ApplyRoot(cart, root);
    }

    private static bool PriceMatches(JsonObject existingLine, double unitPrice) =>
        Math.Abs(JsonNumericReader.ToDouble(existingLine["unit_price"]) - unitPrice) < 0.005;

    public static void UpdateLineQuantity(ICartService cart, string itemId, double qty)
    {
        if (!double.IsFinite(qty) || qty <= 0)
            throw new ArgumentOutOfRangeException(nameof(qty), "Количество должно быть больше нуля.");

        EnsureCart(cart);
        var root = ParseRoot(cart);
        var items = root["items"] as JsonArray ?? new JsonArray();
        RepairMissingProductIds(items);
        root["items"] = items;

        var line = FindLineByItemId(items, itemId);
        if (line == null)
            throw new InvalidOperationException("CartItem not found in this cart.");

        // 2026-10-26 (ХМ2): дробная единица «Хозтоваров» — по шагу и минимуму; иначе прежнее Math.Round(qty, 0).
        var fractionalRule = QuantityRules.ForLine(line);
        if (fractionalRule != null)
            line[QuantityRules.FractionalField] = true;
        line["quantity"] = IsWeighedLine(line)
            ? JsonNumericReader.RoundWeight(qty)
            : fractionalRule != null ? QuantityRules.Normalize(qty, fractionalRule) : Math.Round(qty, 0);
        line.Remove(WeighedAmount.Field); // 2026-11-26: вес изменён — точная сумма «По сумме» больше не верна, строка снова вес × цена
        // Скидка суммой была выставлена под прежний gross: после смены количества
        // её нужно переклампить, иначе «лишняя» скидка утечёт на другие строки чека.
        ClampLineDiscountToGross(line);
        TrimLineSerials(line); // 2026-11-12 (ЭЛ2): номеров не больше, чем штук в строке (только у строк с серийниками — «Электроника»)
        RecalcLine(line);
        RecalcCartTotals(root);
        ApplyRoot(cart, root);
    }

    /// <summary>2026-11-12 (ЭЛ2, сфера «Электроника»): после уменьшения количества лишние серийные номера строки отбрасываются (остаются первые N).
    /// У строки без серийников ничего не меняется.</summary>
    private static void TrimLineSerials(JsonObject line)
    {
        if (line[ElectronicsProfile.SerialsField] is not JsonArray serials || serials.Count == 0)
            return;
        var qty = (int)Math.Floor(JsonNumericReader.ToDouble(line["quantity"]) + 1e-9);
        while (serials.Count > Math.Max(0, qty))
            serials.RemoveAt(serials.Count - 1);
        if (serials.Count == 0)
            line.Remove(ElectronicsProfile.SerialsField);
    }

    /// <summary>2026-11-12 (ЭЛ2, сфера «Электроника»): дописать серийные номера в строку чека (поле serials) и поставить срок гарантии
    /// (warranty_months, 0 — убрать). Поля только для кассы: на сервер не уходят (тело продажи собирается по отдельным полям).
    /// false — строки с таким id нет.</summary>
    public static bool AddLineSerials(ICartService cart, string itemId, IReadOnlyCollection<string> serials, int warrantyMonths)
    {
        if (string.IsNullOrEmpty(itemId) || !cart.HasCart)
            return false;
        var root = ParseRoot(cart);
        var items = root["items"] as JsonArray;
        var line = FindLineByItemId(items, itemId);
        if (line == null)
            return false;
        var list = line[ElectronicsProfile.SerialsField] as JsonArray ?? new JsonArray();
        foreach (var s in serials)
            if (!string.IsNullOrWhiteSpace(s))
                list.Add(s);
        if (list.Count > 0)
            line[ElectronicsProfile.SerialsField] = list;
        if (warrantyMonths > 0)
            line[ElectronicsProfile.WarrantyMonthsField] = warrantyMonths;
        else
            line.Remove(ElectronicsProfile.WarrantyMonthsField);
        ApplyRoot(cart, root);
        return true;
    }

    private static void ClampLineDiscountToGross(JsonObject line)
    {
        if (!line.TryGetPropertyValue("discount_total", out var dt) || dt == null)
            return;

        var gross = JsonNumericReader.ToDouble(line["quantity"]) * JsonNumericReader.ToDouble(line["unit_price"]);
        line["discount_total"] = Math.Clamp(JsonNumericReader.ToDouble(dt), 0, gross);
    }

    private static bool IsWeighedLine(JsonObject line)
    {
        if (line["is_weight"] is JsonValue w && w.TryGetValue<bool>(out var weighed))
            return weighed;

        using var doc = JsonDocument.Parse(line.ToJsonString());
        return CartDisplayHelper.LineMustWeigh(doc.RootElement);
    }

    public static void RemoveLine(ICartService cart, string itemId)
    {
        EnsureCart(cart);
        var root = ParseRoot(cart);
        if (root["items"] is not JsonArray items)
            return;

        RepairMissingProductIds(items);

        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (string.Equals(items[i]?["id"]?.GetValue<string>(), itemId, StringComparison.Ordinal))
                items.RemoveAt(i);
        }

        RecalcCartTotals(root);
        ApplyRoot(cart, root);
    }

    /// <summary>2026-10-03, клиент: «облегчить продажу оптового и розничного: опт не только на весь чек, но и на сам
    /// товар — переключатель». Строка переходит на оптовую цену товара (wholesale_price) или обратно на розничную
    /// (запоминается в retail_price строки). Скидка суммой переклампливается под новую сумму строки.</summary>
    /// <summary>Метка строки: цена поставлена по уровню цен клиента (значение — id уровня).</summary>
    public const string PriceLevelField = "price_level";

    /// <summary>2026-11-13 (ответ Умара, строймаркет): цена строки по уровню цен клиента («цена прораба»). Строка получает цену уровня как явную цену (признак <c>is_wholesale</c> —
    /// сервер не считает её устаревшей, снятие опта возвращает обычную цену из <c>retail_price</c>) и метку <see cref="PriceLevelField"/>. Строки в упаковках, «Доп. услуги» и строки
    /// с уже стоящей меткой этого уровня не трогаются. false — строка не найдена или цена не годится.</summary>
    public static bool SetLinePriceLevel(ICartService cart, string itemId, string levelId, decimal price)
    {
        if (price <= 0m || string.IsNullOrWhiteSpace(levelId))
            return false;
        EnsureCart(cart);
        var root = ParseRoot(cart);
        var items = root["items"] as JsonArray ?? new JsonArray();
        RepairMissingProductIds(items);
        root["items"] = items;
        var line = FindLineByItemId(items, itemId);
        if (line == null || LineSaleUnitKey(line) is not null || line[ManualPriceField] != null // 2026-12-03: цена кассира главнее уровня клиента
            || (line["is_custom"] is JsonValue c && c.TryGetValue<bool>(out var custom) && custom))
            return false;
        if (line[PriceLevelField] is JsonValue marked && marked.TryGetValue<string>(out var current) && string.Equals(current, levelId, StringComparison.Ordinal))
            return false;

        var wasWholesale = line["is_wholesale"] is JsonValue w && w.TryGetValue<bool>(out var was) && was;
        if (!wasWholesale)
            line["retail_price"] = JsonNumericReader.ToDouble(line["unit_price"]);
        line["unit_price"] = (double)price;
        line["is_wholesale"] = true;
        line[PriceLevelField] = levelId;
        ClampLineDiscountToGross(line);
        RecalcLine(line);
        RecalcCartTotals(root);
        ApplyRoot(cart, root);
        return true;
    }

    /// <summary>2026-11-14 (ответ Умара 13.11 вечер): quote не знает единиц продажи, упаковок и вариантов («пересчёт только для строк без единицы/упаковки/варианта»), сервер такие строки по уровню тоже не пересчитывает.
    /// Строка подходит для цены уровня, если она обычная: с товаром, не «Доп. услуга», без sale_unit / sale_package_id / варианта.</summary>
    public static bool IsPriceLevelEligible(JsonElement it) =>
        !CartDisplayHelper.IsCustomLine(it) && ProductSaleUnits.LineKey(it) is null && !IsManualPriceLine(it) // 2026-12-03: цену ввёл кассир — уровни и ступени не трогают
        && string.IsNullOrWhiteSpace(CartDisplayHelper.SalePackageId(it)) && string.IsNullOrWhiteSpace(CartDisplayHelper.ServerVariantId(it))
        && !string.IsNullOrEmpty(CartDisplayHelper.TryProductId(it));

    /// <summary>В чеке есть строки, которым ещё не поставлена цена этого уровня (без упаковок, вариантов и «Доп. услуг»).</summary>
    public static bool HasLinesWithoutPriceLevel(ICartService cart, string levelId)
    {
        if (!cart.HasCart)
            return false;
        foreach (var it in CartDisplayHelper.EnumerateItems(cart.Root))
        {
            if (!IsPriceLevelEligible(it))
                continue;
            if (!(it.TryGetProperty(PriceLevelField, out var m) && m.ValueKind == JsonValueKind.String
                  && string.Equals(m.GetString(), levelId, StringComparison.Ordinal)))
                return true;
        }
        return false;
    }

    public static bool SetLineWholesale(ICartService cart, string itemId, bool wholesale, double wholesalePrice)
    {
        EnsureCart(cart);
        var root = ParseRoot(cart);
        var items = root["items"] as JsonArray ?? new JsonArray();
        RepairMissingProductIds(items);
        root["items"] = items;
        var line = FindLineByItemId(items, itemId);
        if (line == null)
            return false;

        var isWholesale = line["is_wholesale"] is JsonValue w && w.TryGetValue<bool>(out var was) && was;
        if (wholesale == isWholesale)
            return false;
        if (wholesale)
        {
            if (!(wholesalePrice > 0))
                return false;
            line["retail_price"] = JsonNumericReader.ToDouble(line["unit_price"]);
            line["unit_price"] = wholesalePrice;
            line["is_wholesale"] = true;
        }
        else
        {
            if (line["retail_price"] is { } retail)
                line["unit_price"] = JsonNumericReader.ToDouble(retail);
            line.Remove("retail_price");
            line.Remove("is_wholesale");
        }

        ClampLineDiscountToGross(line);
        RecalcLine(line);
        RecalcCartTotals(root);
        ApplyRoot(cart, root);
        return true;
    }

    public static void PatchLineDiscount(ICartService cart, string itemId, string? mode, string? value)
    {
        EnsureCart(cart);
        var root = ParseRoot(cart);
        var items = root["items"] as JsonArray ?? new JsonArray();
        RepairMissingProductIds(items);
        root["items"] = items;

        var line = FindLineByItemId(items, itemId);
        if (line == null)
            throw new InvalidOperationException("CartItem not found in this cart.");

        line.Remove("discount_percent");
        line.Remove("discount_total");
        line.Remove(BazaarHaggle.ReasonField); // 2026-11-21 («Базар»): причина «торг» относится к прежней скидке — новая скидка ставит свою
        if (mode == null)
        {
            RecalcLine(line);
            RecalcCartTotals(root);
            ApplyRoot(cart, root);
            return;
        }

        line.Remove(WeighedAmount.Field); // 2026-11-26: сервер не принимает скидку в строке с точной суммой (400 line_total_with_discount) — скидка кассира главнее, строка снова вес × цена
        if (mode == "percent" && double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var pct))
            line["discount_percent"] = Math.Clamp(pct, 0, 100);
        else if (double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var sum))
        {
            line["discount_total"] = sum;
            ClampLineDiscountToGross(line);
        }

        RecalcLine(line);
        RecalcCartTotals(root);
        ApplyRoot(cart, root);
    }

    /// <summary>2026-12-10: код скидочного купона в снимке чека на время оплаты (null — убрать). Серверный режим купонов: тело продажи несёт promo_code, а не скидку на чек (QuickCheckoutBody).
    /// Поле живёт в чеке только между началом оплаты и её концом; пока чек ждёт отправки в очереди, оно лежит в записи очереди.</summary>
    public static void PatchPromoCode(ICartService cart, string? code)
    {
        EnsureCart(cart);
        var root = ParseRoot(cart);
        if (string.IsNullOrWhiteSpace(code))
        {
            if (!root.Remove("promo_code"))
                return;
        }
        else
            root["promo_code"] = code.Trim();
        ApplyRoot(cart, root);
    }

    /// <summary>2026-12-25 (deleted_items): строки, убранные из этого чека до оплаты (<see cref="CartDeletions"/>), в корне снимка; пустой список/null — поле убирается.</summary>
    public static void PatchDeletedItems(ICartService cart, JsonArray? lines)
    {
        EnsureCart(cart);
        var root = ParseRoot(cart);
        if (lines is null || lines.Count == 0)
        {
            if (!root.Remove(CartDeletions.SnapshotField))
                return;
        }
        else
            root[CartDeletions.SnapshotField] = lines;
        ApplyRoot(cart, root);
    }

    public static void PatchOrderDiscount(ICartService cart, string? percent, string? total)
    {
        EnsureCart(cart);
        var root = ParseRoot(cart);
        root.Remove("order_discount_percent");
        root.Remove("order_discount_total");
        root.Remove(BazaarHaggle.ReasonField); // 2026-11-21 («Базар»): причина «торг» относится к прежней скидке

        if (!OrderDiscountHelper.IsEmptyOrZeroLike(percent)
            && double.TryParse(OrderDiscountHelper.NormalizeDecimal(percent!), NumberStyles.Any, CultureInfo.InvariantCulture, out var p)
            && p > 0)
        {
            root["order_discount_percent"] = Math.Clamp(p, 0, 100);
        }
        else if (!OrderDiscountHelper.IsEmptyOrZeroLike(total)
                 && double.TryParse(OrderDiscountHelper.NormalizeDecimal(total!), NumberStyles.Any, CultureInfo.InvariantCulture, out var t)
                 && t > 0)
        {
            using var beforeDiscount = JsonDocument.Parse(root.ToJsonString());
            var totals = CartTotalsCalculator.Calculate(beforeDiscount.RootElement);
            root["order_discount_total"] = Math.Clamp(t, 0, Math.Max(0, totals.Subtotal - totals.LineDiscounts));
        }

        RecalcCartTotals(root);
        ApplyRoot(cart, root);
    }

    public static bool ContainsItemId(ICartService cart, string itemId)
    {
        if (!cart.HasCart || string.IsNullOrEmpty(itemId))
            return false;

        return CartDisplayHelper.EnumerateItems(cart.Root)
            .Any(it => string.Equals(CartDisplayHelper.TryItemId(it), itemId, StringComparison.Ordinal));
    }

    private static void EnsureCart(ICartService cart)
    {
        if (!cart.HasCart)
            throw new InvalidOperationException("Чек не открыт.");
    }

    private static JsonObject ParseRoot(ICartService cart) =>
        CartJsonHelper.ParseCartRoot(cart);

    private static void ApplyRoot(ICartService cart, JsonObject root)
    {
        // These editor operations mutate only the in-memory receipt. A cart that
        // previously came from the server is no longer synchronized after such
        // a mutation, so it must be materialized again before checkout.
        //
        // Keeping the old server cart id here made the second sale look valid
        // locally while the corresponding server cart still had zero items.
        if (!cart.IsLocalOffline)
        {
            root["is_staging"] = true;
            root.Remove("is_local_offline");
        }

        CartJsonHelper.TryApplyObjectToCart(cart, root);
    }

    private static JsonObject? FindLineByItemId(JsonArray? items, string itemId)
    {
        if (items == null)
            return null;

        foreach (var node in items)
        {
            if (node is not JsonObject obj)
                continue;
            if (string.Equals(obj["id"]?.GetValue<string>(), itemId, StringComparison.Ordinal))
                return obj;
        }

        return null;
    }

    /// <summary>Совпадение по товару и цене за единицу — нужно, чтобы продажа целой упаковкой
    /// и поштучная продажа того же товара (в любом порядке добавления) не сливались в одну
    /// строку по чужой цене.</summary>
    private static JsonObject? FindLineByProductIdAndPrice(JsonArray items, string productId, double unitPrice) =>
        FindLineByProductIdAndPrice(items, productId, unitPrice, variantName: null, matchVariant: false);

    /// <summary>2026-09-29: то же, но строка должна быть того же варианта (доп. штрихкод):
    /// variantName = null — строка основного товара (без метки варианта).</summary>
    private static JsonObject? FindLineByProductIdAndPrice(
        JsonArray items, string productId, double unitPrice, string? variantName) =>
        FindLineByProductIdAndPrice(items, productId, unitPrice, variantName, matchVariant: true);

    private static JsonObject? FindLineByProductIdAndPrice(
        JsonArray items, string productId, double unitPrice, string? variantName, bool matchVariant, bool matchPackage = false, string? salePackageId = null)
    {
        if (items == null) return null;
        string normalizedSearchId = productId?.Trim() ?? "";
        if (string.IsNullOrEmpty(normalizedSearchId)) return null;

        foreach (var node in items)
        {
            if (node is not JsonObject obj) continue;

            string? pid = ExtractId(obj["product_id"]);
            if (string.IsNullOrEmpty(pid) && obj["product"] is JsonObject productObj)
                pid = ExtractId(productObj["id"]);

            if (string.Equals(pid?.Trim(), normalizedSearchId, StringComparison.OrdinalIgnoreCase)
                && LineSaleUnitKey(obj) is null // 2026-11-13: строка в упаковке (sale_unit) с обычной не сливается, даже при одинаковой цене
                && (!matchPackage || SameSalePackage(obj, salePackageId)) // 2026-12-21: пачка и штуки (sale_package_id) — разные строки
                && PriceMatchesOrVolume(obj, unitPrice) // 2026-11-21 («Базар», цена по количеству): строка со ступенью цены (volume_min_qty) — та же строка товара, сравниваем с розничной ценой
                && (!matchVariant || string.Equals(LineVariantName(obj), variantName, StringComparison.Ordinal)))
                return obj;
        }
        return null;
    }

    /// <summary>2026-12-21: строка той же упаковки штук (sale_package_id; пусто = целая пачка/обычный товар). Регистр и пробелы не важны.</summary>
    private static bool SameSalePackage(JsonObject line, string? salePackageId)
    {
        var own = ExtractId(line["sale_package_id"]);
        return string.Equals(string.IsNullOrWhiteSpace(own) ? null : own.Trim(),
            string.IsNullOrWhiteSpace(salePackageId) ? null : salePackageId.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>2026-09-29: поле строки чека с названием варианта (доп. штрихкод), с которым её
    /// пробили. Только для кассы: на сервер не уходит, сервер вариантов не хранит.</summary>
    public const string VariantNameField = "variant_name";

    /// <summary>2026-11-21 (ответ Умара 21.11, п. 6; миграция 0200): ТОЛЬКО название варианта («Клубничный», «M, Синий») без названия товара — оно уходит на сервер в pos/checkout items[].variant_name (до 128 знаков);
    /// сервер хранит его в строке чека, а name_snapshot остаётся названием товара. <see cref="VariantNameField"/> хранит полное название строки («Асу Клубничный») — для слияния строк и показа в кассе.</summary>
    public const string VariantPartField = "variant_part";

    /// <summary>Название варианта без названия товара: «Асу Клубничный» при товаре «Асу» → «Клубничный»; «Рубашка (M, Синий)» → «M, Синий». Не начинается с названия товара — как есть; пусто — null.</summary>
    public static string? VariantPart(string? full, string? productTitle)
    {
        var f = (full ?? "").Trim();
        var t = (productTitle ?? "").Trim();
        if (f.Length == 0)
            return null;
        if (t.Length > 0 && f.StartsWith(t, StringComparison.OrdinalIgnoreCase) && f.Length > t.Length)
            f = f[t.Length..].Trim().Trim('(', ')', '-', '–', ',', '/', ':').Trim();
        if (f.Length == 0)
            return null;
        return f.Length > 128 ? f[..128].TrimEnd() : f;
    }

    /// <summary>2026-10-27 (ревью денег, К-5): строка продана поштучно из пачки по явной цене штуки (с id упаковки или без него). Цену такой строки
    /// не сверяем с ценой товара (это цена пачки) и на сервер шлём как намеренную (price_override).</summary>
    public const string PieceSaleField = "piece_sale";

    /// <summary>2026-12-22 (аудит Д-3): штук в упаковке у строки «поштучно из упаковки» (sale_package_id) — запасной множитель, когда плитки товара нет под рукой. Только для кассы.</summary>
    public const string PackUnitsField = "pack_units";

    /// <summary>2026-10-27 (ревью денег, К-4): строка с весовой этикетки «по сумме» — на этикетке напечатана сумма (91 сом), вес восстановлен из неё
    /// по местной цене. Значение — напечатанная сумма. Цену такой строки не сверяем, на сервер шлём как намеренную.</summary>
    public const string LabelAmountField = "label_amount";

    /// <summary>2026-10-27 (К-4): помечает последнюю строку товара как добавленную по этикетке «по сумме» (amount — сумма с этикетки, сом).</summary>
    public static void MarkLabelAmountLine(ICartService cart, string productId, double amount)
    {
        if (!cart.HasCart || string.IsNullOrWhiteSpace(productId) || !double.IsFinite(amount) || amount <= 0)
            return;
        var root = ParseRoot(cart);
        if (root["items"] is not JsonArray items)
            return;
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (items[i] is not JsonObject line)
                continue;
            var pid = ExtractId(line["product_id"]) ?? (line["product"] is JsonObject productObj ? ExtractId(productObj["id"]) : null);
            if (!string.Equals(pid?.Trim(), productId.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;
            line[LabelAmountField] = amount;
            ApplyRoot(cart, root);
            return;
        }
    }

    /// <summary>2026-11-26: сумма «По сумме» растёт на «вес × цена» (вниз до шага весов, как считает сервер); не сходится с весом в пределах 1 г — поле снимается, строка снова вес × цена.</summary>
    private static void AddWeightToAmountLine(JsonObject line, double addedKg, double unitPrice)
    {
        var added = QuantityRules.FloorToStep(QuantityRules.GrossExact(addedKg, unitPrice), QuantityRules.WeightStep());
        var total = (decimal)JsonNumericReader.ToDouble(line[WeighedAmount.Field]) + added;
        var qty = (decimal)JsonNumericReader.ToDouble(line["quantity"]);
        if (WeighedAmount.WithinTolerance(total, qty, (decimal)unitPrice))
            line[WeighedAmount.Field] = (double)total;
        else
            line.Remove(WeighedAmount.Field);
    }

    private static bool LineHasDiscountFields(JsonObject line) =>
        line["discount_total"] != null || line["discount_percent"] != null || line["line_discount"] != null || line["discount"] != null;

    /// <summary>2026-11-26 («По сумме», ответ Умара): добавить весовой товар на введённую сумму — вес до грамма и ТОЧНАЯ сумма строки (на сервер уйдёт line_total). Одна строка на товар:
    /// такой товар уже в чеке (обычной строкой или «по сумме») — вес и суммы складываются. false — так нельзя (нет признака сервера, у товара акция, у строки скидка, сумма не сходится с
    /// весом в пределах 1 г): вызывающий добавляет вес обычным способом (вес × цена).</summary>
    public static bool AddWeighedAmount(ICartService cart, CatalogProductTileVm product, double kg, decimal amount)
    {
        ArgumentNullException.ThrowIfNull(product);
        if (!WeighedAmount.Enabled() || !double.IsFinite(kg) || kg <= 0 || amount <= 0m || !product.MustWeigh || product.ServerIsWeight == false)
            return false;
        var unitPrice = ParsePrice(product.PriceLine);
        if (!(unitPrice > 0) || PromotionRules.ApplyToLine(new JsonObject(), product.Id)
            || !WeighedAmount.WithinTolerance(amount, (decimal)kg, (decimal)unitPrice))
            return false;

        EnsureCart(cart);
        var root = ParseRoot(cart);
        var items = root["items"] as JsonArray ?? new JsonArray();
        root["items"] = items;
        RepairMissingProductIds(items);

        var existing = FindLineByProductIdAndPrice(items, product.Id, unitPrice);
        if (existing != null)
        {
            if (LineHasDiscountFields(existing))
                return false;
            var oldQty = JsonNumericReader.ToDouble(existing["quantity"]);
            var oldTotal = existing[WeighedAmount.Field] is not null
                ? (decimal)JsonNumericReader.ToDouble(existing[WeighedAmount.Field])
                : QuantityRules.FloorToStep(QuantityRules.GrossExact(oldQty, unitPrice), QuantityRules.WeightStep());
            var newQty = (decimal)oldQty + (decimal)kg;
            var newTotal = oldTotal + amount;
            if (!WeighedAmount.WithinTolerance(newTotal, newQty, (decimal)unitPrice))
                return false;
            existing["quantity"] = JsonNumericReader.RoundWeight((double)newQty);
            existing[WeighedAmount.Field] = (double)newTotal;
            RecalcLine(existing);
        }
        else
        {
            var line = BuildLine(product.Id, product.Title, product.Barcode, unitPrice, kg, product.MustWeigh, null, product.ServerIsWeight);
            line[WeighedAmount.Field] = (double)amount;
            RecalcLine(line);
            items.Add(line);
        }

        CartDisplayHelper.HintProductWeighedForDisplay(product.Id);
        RecalcCartTotals(root);
        ApplyRoot(cart, root);
        return true;
    }

    /// <summary>2026-11-26: «Взвесить заново» строку по сумме — новый вес и точная сумма строки (не складываются). false — так нельзя (нет признака, у строки скидка/акция, сумма не сходится с весом).</summary>
    public static bool SetLineWeighedAmount(ICartService cart, string itemId, double kg, decimal amount)
    {
        if (!WeighedAmount.Enabled() || !double.IsFinite(kg) || kg <= 0 || amount <= 0m)
            return false;
        EnsureCart(cart);
        var root = ParseRoot(cart);
        var items = root["items"] as JsonArray ?? new JsonArray();
        root["items"] = items;
        var line = FindLineByItemId(items, itemId);
        if (line == null || !IsWeighedLine(line) || LineHasDiscountFields(line))
            return false;
        var unitPrice = JsonNumericReader.ToDouble(line["unit_price"]);
        var pid = ExtractId(line["product_id"]);
        if (!(unitPrice > 0) || (!string.IsNullOrEmpty(pid) && PromotionRules.ApplyToLine(new JsonObject(), pid))
            || !WeighedAmount.WithinTolerance(amount, (decimal)kg, (decimal)unitPrice))
            return false;
        line["quantity"] = JsonNumericReader.RoundWeight(kg);
        line[WeighedAmount.Field] = (double)amount;
        RecalcLine(line);
        RecalcCartTotals(root);
        ApplyRoot(cart, root);
        return true;
    }

    /// <summary>2026-10-01, владелец: «магазин одежды — при выборе нужно выбрать размер, цвет, возможно
    /// изменение цены, если на какой-то размер или цвет есть скидка». Вариант NurCRM — своя строка
    /// чека: сливается только с тем же вариантом (никогда — с основным товаром или другим размером,
    /// даже при акции или одинаковой цене), несёт server_variant_id, размер и цвет. На сервер уходит
    /// variant_id — сервер сам ставит цену варианта (StagingCartService).</summary>
    public static void AddVariant(
        ICartService cart, CatalogProductTileVm product, double qty, double unitPrice,
        string variantId, string label, string? size, string? color)
    {
        ArgumentNullException.ThrowIfNull(product);
        if (!double.IsFinite(qty) || qty <= 0)
            throw new ArgumentOutOfRangeException(nameof(qty), "Количество должно быть больше нуля.");

        EnsureCart(cart);
        var root = ParseRoot(cart);
        var items = root["items"] as JsonArray ?? new JsonArray();
        root["items"] = items;
        RepairMissingProductIds(items);

        JsonObject? existing = null;
        foreach (var node in items)
        {
            if (node is JsonObject obj
                && obj["server_variant_id"] is JsonValue v && v.TryGetValue<string>(out var vid)
                && string.Equals(vid, variantId, StringComparison.OrdinalIgnoreCase))
            {
                existing = obj;
                break;
            }
        }

        if (existing != null)
        {
            existing["quantity"] = JsonNumericReader.ToDouble(existing["quantity"]) + qty;
            RecalcLine(existing);
        }
        else
        {
            var line = BuildLine(product.Id, label, product.Barcode, unitPrice, qty, mustWeigh: false);
            line[VariantNameField] = label;
            if (VariantPart(label, product.Title) is { } labelPart)
                line[VariantPartField] = labelPart; // 2026-11-21: items[].variant_name («M, Синий»)
            line["server_variant_id"] = variantId;
            if (!string.IsNullOrWhiteSpace(size))
                line["variant_size"] = size;
            if (!string.IsNullOrWhiteSpace(color))
                line["variant_color"] = color;
            // 2026-10-02: акционная цена варианта ниже обычной — запоминаем обычную для корзины и чека.
            var basePrice = LocalCartService.ParsePrice(product.PriceLine);
            if (basePrice > unitPrice + 0.005)
                line["variant_base_price"] = basePrice;
            RecalcLine(line);
            items.Add(line);
        }

        RecalcCartTotals(root);
        ApplyRoot(cart, root);
    }

    private static string? LineVariantName(JsonObject line) =>
        line[VariantNameField] is JsonValue value && value.TryGetValue<string>(out var name) && !string.IsNullOrWhiteSpace(name)
            ? name.Trim()
            : null;

    private static JsonObject BuildLine(
        string productId,
        string title,
        string? barcode,
        double unitPrice,
        double qty,
        bool mustWeigh,
        string? salePackageId = null,
        bool? serverIsWeight = null)
    {
        var line = new JsonObject
        {
            ["id"] = "line-" + Guid.NewGuid().ToString("N"),
            ["product_id"] = productId,
            ["product_name"] = title,
            ["barcode"] = barcode,
            ["quantity"] = qty,
            ["unit_price"] = unitPrice,
            ["is_weight"] = mustWeigh,
            ["product"] = new JsonObject
            {
                ["id"] = productId,
                ["name"] = title,
                ["barcode"] = barcode,
                ["must_weigh"] = mustWeigh,
            },
        };
        if (serverIsWeight is { } serverFlag)
            line["server_is_weight"] = serverFlag; // 2026-11-01 (is_weight): признак товара с сервера
        if (!string.IsNullOrWhiteSpace(salePackageId))
            line["sale_package_id"] = salePackageId;
        // 2026-09-28, продажа №1136: акции товара NurCRM едут в строке чека — сервер применит
        // их сам, и касса должна показать и взять ту же сумму (см. PromotionRules).
        PromotionRules.ApplyToLine(line, productId);
        RecalcLine(line);
        return line;
    }

    /// <summary>2026-09-28, продажа №1136: перед оплатой обновляет в локальном чеке акции товаров
    /// по последнему каталогу (строка могла попасть в чек до первой загрузки каталога или акцию
    /// поменяли на сайте, пока чек лежал отложенным). Серверную корзину не трогает — её строки
    /// сервер прислал уже со своими акциями. true — чек изменился (надо обновить экран).</summary>
    public static bool RefreshPromotionRules(ICartService cart)
    {
        if (!cart.HasCart || !(cart.IsStaging || cart.IsLocalOffline))
            return false;

        var root = ParseRoot(cart);
        if (root["items"] is not JsonArray items)
            return false;

        var changed = false;
        foreach (var node in items)
        {
            if (node is not JsonObject line)
                continue;
            var productId = ExtractId(line["product_id"])
                            ?? (line["product"] is JsonObject productObj ? ExtractId(productObj["id"]) : null);
            if (PromotionRules.ApplyToLine(line, productId))
            {
                RecalcLine(line);
                changed = true;
            }
        }

        // 2026-11-27 (акции v2): перед оплатой — акции на момент пробития (часы, дни недели), офлайн-чек уходит с расчётом на sold_at.
        if (PromoV2Cart.Apply(root))
        {
            foreach (var node in items)
                if (node is JsonObject v2Line)
                    RecalcLine(v2Line);
            changed = true;
        }

        if (!changed)
            return false;

        RecalcCartTotals(root);
        ApplyRoot(cart, root);
        return true;
    }

    /// <summary>2026-11-27 (pos/quote/, 409 total_mismatch): наложить на чек скидки строк, посчитанные сервером (lines[] с index = порядок строк чека).
    /// До следующего изменения состава чека экран, окно оплаты и expected_total показывают итог сервера. true — чек изменился.</summary>
    public static bool ApplyServerPromoLines(ICartService cart, JsonElement lines, JsonElement? hints = null, JsonElement? warnings = null, bool indexIsCartOrder = true) // 2026-12-21: false — index из тела pos/checkout/ (409)
    {
        if (!cart.HasCart || !(cart.IsStaging || cart.IsLocalOffline))
            return false;
        var root = ParseRoot(cart);
        if (root["items"] is not JsonArray items || lines.ValueKind != JsonValueKind.Array)
            return false; // 2026-12-22: нет строк чека или ответа; строки сопоставляет ServerLineMatcher (число строк может не совпадать)
        if (!PromoV2Cart.ApplyServerLines(root, lines, hints, warnings, indexIsCartOrder))
            return false;
        foreach (var node in items)
            if (node is JsonObject line)
                RecalcLine(line);
        RecalcCartTotals(root);
        ApplyRoot(cart, root);
        return true;
    }

    /// <summary>2026-10-27, жалоба «на складе 195, а касса продаёт за 205»: строка чека держит цену с момента добавления,
    /// а каталог кассы отстаёт от склада. Строка, цену которой можно сверять с актуальной ценой товара. Не сверяем то, где
    /// цену выбрал кассир или сервер ставит свою: «Доп. услуга» (нет товара), поштучно из пачки (цена пачки), размер/цвет
    /// (цена варианта), оптовая строка (опт). Обычная строка, в том числе с доп. штрихкодом и весовая, — сверяем.</summary>
    private static bool IsPriceSyncLine(JsonObject line, out string productId)
    {
        productId = "";
        if (line["is_custom"] is JsonValue c && c.TryGetValue<bool>(out var custom) && custom)
            return false;
        if (line["is_wholesale"] is JsonValue w && w.TryGetValue<bool>(out var wholesale) && wholesale)
            return false;
        if (line[ManualPriceField] is JsonValue mp && mp.TryGetValue<bool>(out var manual) && manual)
            return false; // 2026-12-03: цену ввёл кассир (по праву) — сверка с каталогом её не перетирает
        if (!string.IsNullOrWhiteSpace(ExtractId(line["sale_package_id"])) || !string.IsNullOrWhiteSpace(ExtractId(line["server_variant_id"])))
            return false;
        // 2026-10-27 (ревью денег, К-4/К-5): штука из пачки без id упаковки и весовая строка с этикетки «по сумме» — цену не сверяем:
        // первой цена пачки не годится, у второй сумма напечатана на этикетке (сверка 91 сом превратила бы в 101).
        if (line[PieceSaleField] is JsonValue ps && ps.TryGetValue<bool>(out var pieceSale) && pieceSale)
            return false;
        if (line[LabelAmountField] != null)
            return false;
        if (line[WeighedAmount.Field] != null)
            return false; // 2026-11-26: «По сумме» — сумма строки задана кассиром, сервер сам считает цену за кг
        if (!(JsonNumericReader.ToDouble(line["unit_price"]) > 0))
            return false;
        var pid = ExtractId(line["product_id"]) ?? (line["product"] is JsonObject productObj ? ExtractId(productObj["id"]) : null);
        if (string.IsNullOrWhiteSpace(pid))
            return false;
        productId = pid.Trim();
        return true;
    }

    /// <summary>2026-10-27: id товаров обычных строк чека, цену которых перед оплатой стоит сверить с сервером (без повторов).
    /// Серверную корзину (не staging) не трогаем: цены поставил сервер. Локальную офлайн-корзину — сверяем (2026-10-29, В-2).</summary>
    public static List<string> PriceSyncProductIds(ICartService cart)
    {
        var ids = new List<string>();
        // 2026-10-29 (приёмка 1.17.65, В-2): чек, начатый без связи, сверяется тоже (вызывающий сам не зовёт сверку при SellLocally).
        if (!cart.HasCart || (!cart.IsLocalOffline && !cart.IsStaging))
            return ids;
        if (ParseRoot(cart)["items"] is not JsonArray items)
            return ids;
        foreach (var node in items)
        {
            if (node is JsonObject line && IsPriceSyncLine(line, out var pid)
                && !ids.Contains(pid, StringComparer.OrdinalIgnoreCase))
                ids.Add(pid);
        }

        return ids;
    }

    /// <summary>Строка чека, у которой цена заменена на актуальную (для плашки и журнала).</summary>
    public sealed record LinePriceChange(string ProductId, string Name, double OldPrice, double NewPrice, bool DiscountRecalculated = false);

    /// <summary>2026-10-27: ставит обычным строкам чека актуальную цену товара (id → цена с сервера). Цена не больше нуля и не число —
    /// игнорируется (плохой ответ сервера не должен обнулить чек). Скидка строки суммой переклампливается под новую сумму,
    /// акции товара (promotion_rules) считаются от новой цены (RecalcLine → CartDisplayHelper.EffectiveLineDiscount).
    /// Возвращает изменённые строки; пусто — чек не менялся.</summary>
    public static List<LinePriceChange> ApplyCatalogPrices(ICartService cart, IReadOnlyDictionary<string, double> prices)
    {
        var changes = new List<LinePriceChange>();
        if (prices.Count == 0 || !cart.HasCart || (!cart.IsLocalOffline && !cart.IsStaging))
            return changes;

        var root = ParseRoot(cart);
        if (root["items"] is not JsonArray items)
            return changes;

        foreach (var node in items)
        {
            if (node is not JsonObject line || !IsPriceSyncLine(line, out var pid))
                continue;
            if (!prices.TryGetValue(pid, out var newPrice) || !double.IsFinite(newPrice) || !(newPrice > 0))
                continue;
            var oldPrice = JsonNumericReader.ToDouble(line["unit_price"]);
            if (Math.Abs(oldPrice - newPrice) < 0.005)
                continue;
            // 2026-10-27 (ревью денег, К-5): страховка — цена изменилась больше чем втрое (пачка вместо штуки и наоборот, опечатка в карточке):
            // молча не меняем, сервер при нужде сам откажет (409), а касса покажет кассиру. Строка остаётся по цене, которую видел кассир.
            if (oldPrice > 0 && (newPrice / oldPrice > 3 || oldPrice / newPrice > 3))
            {
                PosLogger.Log($"PRICE_SYNC: «{pid}» {oldPrice:0.##} → {newPrice:0.##} — разница больше чем втрое, строка не изменена.", "WARNING");
                continue;
            }

            // 2026-10-27, денежный риск: скидка кассира СУММОЙ при падении цены не должна сделать строку бесплатной — пересчитываем её в тот же
            // процент от новой суммы строки (скидка / старая сумма × новая сумма, до копейки). Процентная скидка остаётся процентной.
            var discountRecalculated = false;
            if (line["discount_total"] is { } dtNode && JsonNumericReader.ToDouble(dtNode) > 0)
            {
                var qty = JsonNumericReader.ToDouble(line["quantity"]);
                var oldGross = QuantityRules.Gross(qty, oldPrice);
                var newGross = QuantityRules.Gross(qty, newPrice);
                if (oldGross > 0 && newGross > 0)
                {
                    var oldDiscount = Math.Min(JsonNumericReader.ToDouble(dtNode), oldGross);
                    line["discount_total"] = Math.Round(oldDiscount / oldGross * newGross, 2, MidpointRounding.AwayFromZero);
                    discountRecalculated = true;
                }
            }
            line["unit_price"] = newPrice;
            ClampLineDiscountToGross(line);
            PromotionRules.ApplyToLine(line, pid);
            RecalcLine(line);
            var name = line["product_name"] is JsonValue n && n.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : pid;
            changes.Add(new LinePriceChange(pid, name, oldPrice, newPrice, discountRecalculated));
        }

        if (changes.Count == 0)
            return changes;

        RecalcCartTotals(root);
        ApplyRoot(cart, root);
        return changes;
    }

    /// <summary>Есть ли у строки чека акция товара NurCRM — тогда скидку строки назначает сервер
    /// (скидку кассира на такую строку он не принимает, см. PromotionRules).</summary>
    public static bool LineHasPromotion(ICartService cart, string? itemId)
    {
        if (!cart.HasCart || string.IsNullOrEmpty(itemId))
            return false;
        return CartDisplayHelper.EnumerateItems(cart.Root)
            .Any(it => string.Equals(CartDisplayHelper.TryItemId(it), itemId, StringComparison.Ordinal)
                       && (PromotionRules.LineHasRules(it) || PromoV2Cart.ManualBlocked(it))); // 2026-11-27: акция v2 без «сочетается с ручной»
    }

    private static void RecalcLine(JsonObject line)
    {
        var qty = JsonNumericReader.ToDouble(line["quantity"]);
        var unitPrice = JsonNumericReader.ToDouble(line["unit_price"]);
        var gross = WeighedAmount.Gross(line, qty, unitPrice); // 2026-11-01 (ответ Умара): без округления, округляется один раз — показываемая сумма строки; 2026-11-26: «По сумме» — точная сумма строки
        // 2026-09-28, продажа №1136: сумма строки — с той же скидкой, что в итоге чека и в запросе
        // на сервер (CartDisplayHelper.EffectiveLineDiscount: скидка кассира или акция товара).
        // Раньше здесь был свой разбор (только discount_total / discount_percent, без акций).
        double discountValue;
        using (var lineDoc = JsonDocument.Parse(line.ToJsonString()))
            discountValue = CartDisplayHelper.EffectiveLineDiscount(lineDoc.RootElement);

        var discount = QuantityRules.RoundMoney(QuantityRules.ToMoneyDecimal(discountValue));
        // Отрицательная строка = «Расход» (доп. услуга, 2026-09-07) — её сумму не обнуляем.
        line["line_total"] = gross < 0
            ? (double)QuantityRules.RoundMoney(gross)
            : (double)Math.Max(0m, QuantityRules.RoundMoney(gross - discount));
    }

    private static void RecalcCartTotals(JsonObject root)
    {
        // 2026-11-27 (акции v2): акции считаются по всему чеку (N+M по категории, лимит на чек) — после любой правки строки пересчитываются метки
        // всех строк (PromoV2Cart), и суммы строк, чьи скидки изменились. Без признака promotions_v2 — только снимаются старые метки.
        if (PromoV2Cart.Apply(root) && root["items"] is JsonArray v2Items)
            foreach (var node in v2Items)
                if (node is JsonObject v2Line)
                    RecalcLine(v2Line);
        using var doc = JsonDocument.Parse(root.ToJsonString());
        var totals = CartTotalsCalculator.Calculate(doc.RootElement);
        root["subtotal"] = totals.Subtotal;
        root["total"] = totals.TotalDue;
        root["total_due"] = totals.TotalDue;
        if (totals.LineCount == 0 && root["totals"] is JsonObject nested)
        {
            nested["total"] = 0;
            nested["grand_total"] = 0;
            nested["amount_due"] = 0;
        }
    }

    private static double ParsePrice(string priceLine)
    {
        if (string.IsNullOrWhiteSpace(priceLine))
            return 0;
        var digits = new string(priceLine.Where(c => char.IsDigit(c) || c == '.' || c == ',').ToArray())
            .Replace(',', '.');
        return double.TryParse(digits, NumberStyles.Any, CultureInfo.InvariantCulture, out var p) ? p : 0;
    }

    public static void RepairMissingProductIds(JsonArray items)
    {
        if (items == null) return;

        foreach (var node in items)
        {
            if (node is not JsonObject line) continue;

            string? pid = ExtractId(line["product_id"]);
            string? innerPid = null;

            if (line["product"] is JsonObject productObj)
            {
                innerPid = ExtractId(productObj["id"]);
            }

            // Сценарий 1: product_id пуст, но есть внутри product["id"]
            if (string.IsNullOrEmpty(pid) && !string.IsNullOrEmpty(innerPid))
            {
                line["product_id"] = innerPid;
            }
            // Сценарий 2: product["id"] пуст, но есть product_id (восстанавливаем вложенный)
            else if (!string.IsNullOrEmpty(pid) && string.IsNullOrEmpty(innerPid) && line["product"] is JsonObject productObj2)
            {
                productObj2["id"] = pid;
            }
            // Сценарий 3: Оба есть, но разные (например, один строка, другой число) - синхронизируем
            else if (!string.IsNullOrEmpty(pid) && !string.IsNullOrEmpty(innerPid)
                     && !string.Equals(pid, innerPid, StringComparison.OrdinalIgnoreCase))
            {
                // Принудительно ставим единый ID (берем из вложенного, как более достоверного)
                line["product_id"] = innerPid;
            }
        }
    }

    private static string? ExtractId(JsonNode? node)
    {
        if (node == null) return null;
        if (node is JsonValue val)
        {
            // Если ID записан как строка
            if (val.TryGetValue<string>(out var s) && !string.IsNullOrEmpty(s))
                return s.Trim();
            // Если ID записан как целое число (например, 12345)
            if (val.TryGetValue<long>(out var l))
                return l.ToString();
            // Если ID записан как число с плавающей точкой
            if (val.TryGetValue<double>(out var d))
                return d.ToString(CultureInfo.InvariantCulture);
        }
        return null;
    }
}
