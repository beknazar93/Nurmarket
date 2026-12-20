// 2026-12-18 (волна 2 аудита): вынесено из BasketPanelViewModel.cs без изменений — продажа в убыток, оптовые цены и уровни цен, прораб, режим опта
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Core.Domain;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels;

namespace NurMarketKassa.ViewModels.Main;

public sealed partial class BasketPanelViewModel
{
    // ------------------------------------------------------------------ продажа в убыток

    /// <summary>2026-10-03, владелец: «если в убыток даёт скидку — предупреждение на экране; рядом с товаром
    /// показывать, сколько убытка, и фиксировать в админке». Убыток строки = закупка × количество − сумма
    /// строки после скидки на позицию и её доли скидки на весь чек. Только если на чеке есть скидка и
    /// у товара указана закупочная цена: без скидки «цена ниже закупки» — это вопрос цен, не кассира.</summary>
    public void UpdateLossMarks()
    {
        try
        {
            double orderDiscount = 0;
            if (_cart.HasCart && _cart.Root.ValueKind == JsonValueKind.Object)
                orderDiscount = CartTotalsCalculator.Calculate(_cart.Root).OrderDiscount;
            var gross = Lines.Sum(l => Math.Max(0, l.LineTotal));
            var share = gross > 0 ? Math.Clamp(orderDiscount / gross, 0, 1) : 0;
            foreach (var line in Lines)
            {
                double loss = 0;
                var cost = UnitCostOf(line);
                line.UnitCost = cost;
                line.CanWholesale = !line.IsManualPrice && (line.IsWholesale || WholesalePriceOf(line) > 0); // 2026-12-03: цену кассира опт не перебивает
                if (cost > 0 && (line.HasDiscount || line.IsManualPrice || share > 0)) // 2026-12-03: цена, введённая кассиром, тоже может уйти ниже закупки
                {
                    var net = Math.Max(0, line.LineTotal) * (1 - share);
                    loss = Math.Round(Math.Max(0, cost * line.Quantity - net), 2);
                }
                line.LossAmount = loss;
            }
            OnPropertyChanged(nameof(LossTotal));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Убыток по строкам не посчитан: {ex.Message}", "WARNING");
        }
    }

    public double LossTotal => Lines.Sum(l => l.LossAmount);

    // ------------------------------------------------------------------ опт

    /// <summary>Оптовая цена товара строки (за единицу строки); 0 — у товара её нет.</summary>
    private double WholesalePriceOf(CartLineItemVm line)
    {
        // 2026-11-13: у строки в упаковке своя оптовая цена упаковки (wholesale_price единицы продажи), а не оптовая цена базовой единицы.
        if (SaleUnitOfLine(line.ProductId, line.SalePackageId) is { } saleUnit)
            return saleUnit.WholesalePrice is > 0m ? (double)saleUnit.WholesalePrice.Value : 0;
        if (string.IsNullOrWhiteSpace(line.ProductId) || _catalogLookup?.Invoke(line.ProductId) is not { } tile || tile.WholesalePrice <= 0)
            return 0;
        if (!string.IsNullOrWhiteSpace(line.SalePackageId) && tile.PieceOption is { QuantityInPackage: > 0 } piece
            && string.Equals(piece.Id, line.SalePackageId, StringComparison.OrdinalIgnoreCase))
            return Math.Round(tile.WholesalePrice / piece.QuantityInPackage, 2);
        return tile.WholesalePrice;
    }

    /// <summary>2026-11-13: строка в единице продажи (упаковка) — единица товара по «условному id» sale_unit:… проекции строки; null — обычная строка.</summary>
    private static ProductSaleUnits.Unit? SaleUnitOfLine(string? productId, string? salePackageId) =>
        !string.IsNullOrWhiteSpace(salePackageId) && salePackageId.StartsWith(ProductSaleUnits.LinePrefix, StringComparison.Ordinal)
            ? ProductSaleUnits.Find(productId, salePackageId[ProductSaleUnits.LinePrefix.Length..])
            : null;

    /// <summary>Строка ↔ оптовая цена. Только у локального (ещё не отправленного) чека — серверную корзину
    /// касса так не правит.</summary>
    private void ToggleWholesale(CartLineItemVm? line, bool refresh = true)
    {
        if (line is null || string.IsNullOrWhiteSpace(line.ItemId) || !(_cart.IsStaging || _cart.IsLocalOffline))
            return;
        try
        {
            if (ReceiptSnapshotCartEditor.SetLineWholesale(_cart, line.ItemId, !line.IsWholesale, WholesalePriceOf(line)) && refresh)
            {
                RefreshFromCart();
                CartMessage = !line.IsWholesale
                    ? Tr.T($"«{line.Title}» — по оптовой цене.", $"«{line.Title}» — дүң баада.", $"“{line.Title}” — at the wholesale price.", $"«{line.Title}» — toptan fiyatla.", $"«{line.Title}» — ulgurji narxda.")
                    : Tr.T($"«{line.Title}» — снова по розничной цене.", $"«{line.Title}» — кайра чекене баада.", $"“{line.Title}” — back to the retail price.", $"«{line.Title}» — yeniden perakende fiyatla.", $"«{line.Title}» — yana chakana narxda.");
                PosLogger.Log($"Опт: строка «{line.Title}» → {(line.IsWholesale ? "розница" : "опт")}.", "CART");
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Опт: строку не переключить ({ex.Message}).", "WARNING");
        }
    }

    // ── 2026-11-12 (ХМ8, ТЗ хозмаг): «цена прораба» — клиент, отмеченный «Покупает по оптовой цене (прораб)» (ClientPriceGroups), в чеке даёт опт по всем
    // строкам, у которых есть оптовая цена (остальные остаются в рознице). Только «Хозтовары»; до ответа сервера по Б-55 (уровни цен) — локальная отметка.
    // 2026-11-20 (Автозапчасти, часть Б): та же механика и для сферы «Автозапчасти» — уровень называется «СТО / мастер».
    private static bool ForemanPriceOn => CompanyModules.IsOn(ModuleIds.ClientPrice, MarketSpheres.Profile.ForemanPriceAvailable) || AutoPartsRules.Active; // 2026-11-21: модуль client_price (Хозмаг, Строймаг, Канцтовары) вместо «только Хозмаг / Строймаг»

    /// <summary>2026-11-13 (проверка, находка «высокая»): у кассира есть право «Изменение цены в кассе» (владелец/админ — всегда), без запроса и сообщения. Опт по ЛОКАЛЬНОЙ отметке «прораб»
    /// меняет цену продажи, поэтому без права отметка цены не меняет — как тумблер «Оптовый» (<see cref="DemandPriceRight"/>). Цены серверного уровня (price_level) назначает владелец на сервере —
    /// их это правило не затрагивает.</summary>
    private bool HasPriceRightQuiet => _permissions is null || _permissions.HasPermission(PosPermissions.EditPrice);

    /// <summary>Уровень цен клиента с сервера (поле price_level списка клиентов, память кассы) или null.</summary>
    private static string? PriceLevelOf(ClientOption? client) => client is null ? null : PriceLevelPricing.LevelOf(client.Id);

    /// <summary>2026-11-13 (ответ Умара, строймаркет): сначала серверный уровень цен клиента (в чеке есть строки без цены этого уровня); иначе локальная отметка «прораб» — только у кассира с правом
    /// на цену и если есть строки с оптовой ценой, ещё не по опту (после перевода таких строк нет — повторного перевода не будет).</summary>
    private bool ForemanRepriceNeeded(ClientOption? client)
    {
        if (client == null || !ForemanPriceOn)
            return false;
        if (PriceLevelOf(client) is { } level)
            return ReceiptSnapshotCartEditor.HasLinesWithoutPriceLevel(_cart, level);
        return HasPriceRightQuiet && ClientPriceGroups.IsForeman(client.Id) && Lines.Any(l => l.CanWholesale && !l.IsWholesale);
    }

    /// <summary>2026-11-13: цены клиента в чеке — по серверному уровню (quote; нет связи — последние полученные цены уровня; цены нет — обычная, с предупреждением) либо по локальной отметке (с правом на цену).</summary>
    private async Task ApplyClientPricesAsync(ClientOption client)
    {
        if (PriceLevelOf(client) is { } level)
        {
            await ApplyPriceLevelAsync(client, level).ConfigureAwait(false);
            return;
        }
        if (!HasPriceRightQuiet)
        {
            PosLogger.Log($"Цена прораба: клиент {client.Id} отмечен, но у кассира нет права «Изменение цены» — опт не включён.", "WARNING");
            return;
        }
        await RunOnUiThreadAsync(() => ApplyForemanPrice(client)).ConfigureAwait(false);
    }

    private async Task ApplyPriceLevelAsync(ClientOption client, string level)
    {
        var lines = new List<PriceLevelLine>();
        await RunOnUiThreadAsync(() =>
        {
            foreach (var it in CartDisplayHelper.EnumerateItems(_cart.Root))
            {
                var productId = CartDisplayHelper.TryProductId(it);
                var itemId = CartDisplayHelper.TryItemId(it);
                if (string.IsNullOrEmpty(productId) || string.IsNullOrEmpty(itemId) || !ReceiptSnapshotCartEditor.IsPriceLevelEligible(it)) // 2026-11-14: и упаковки/варианты — не в quote
                    continue;
                if (it.TryGetProperty(ReceiptSnapshotCartEditor.PriceLevelField, out var mark) && mark.ValueKind == JsonValueKind.String && mark.GetString() == level)
                    continue;
                lines.Add(new PriceLevelLine(itemId, productId, CartDisplayHelper.LineQuantity(it)));
            }
        }).ConfigureAwait(false);
        if (lines.Count == 0)
            return;

        var result = await PriceLevelPricing.ResolveAsync(client.Id, level, lines).ConfigureAwait(false);
        await RunOnUiThreadAsync(() =>
        {
            var applied = 0;
            foreach (var (itemId, price) in result.PriceByItem)
                if (ReceiptSnapshotCartEditor.SetLinePriceLevel(_cart, itemId, level, price))
                    applied++;
            if (applied > 0)
                RefreshFromCart();
            PosLogger.Log($"Цена по уровню {level}: клиент {client.Id}, строк {applied}, из памяти={result.FromCache}, без цены={result.Missing}.", "CART");
            if (result.Missing > 0 || result.FromCache)
            {
                var missing = result.Missing;
                _prompts.ShowWarning(result.FromCache
                    ? Tr.T($"Нет связи с сервером: цены уровня клиента «{client.Name}» — последние полученные. Строк без цены уровня (останутся по обычной цене): {missing}.",
                        $"Сервер менен байланыш жок: «{client.Name}» кардарынын деңгээл баалары — акыркы алынгандар. Деңгээл баасы жок саптар (кадимки баада калат): {missing}.",
                        $"No connection to the server: price-level prices for “{client.Name}” are the last received ones. Lines without a level price (they stay at the usual price): {missing}.",
                        $"Sunucuyla bağlantı yok: «{client.Name}» müşterisinin seviye fiyatları son alınanlardır. Seviye fiyatı olmayan satırlar (normal fiyatta kalır): {missing}.",
                        $"Server bilan aloqa yo'q: «{client.Name}» mijozining daraja narxlari — oxirgi olinganlar. Daraja narxi yo'q qatorlar (oddiy narxda qoladi): {missing}.")
                    : Tr.T($"Для {missing} поз. цены уровня клиента «{client.Name}» нет — они остаются по обычной цене.",
                        $"«{client.Name}» кардарынын деңгээл баасы {missing} саптар үчүн жок — алар кадимки баада калат.",
                        $"There is no price-level price for {missing} lines for “{client.Name}” — they stay at the usual price.",
                        $"«{client.Name}» müşterisi için {missing} satırın seviye fiyatı yok — normal fiyatta kalır.",
                        $"«{client.Name}» mijozi uchun {missing} qatorning daraja narxi yo'q — oddiy narxda qoladi."));
            }
            else if (applied > 0)
            {
                CartMessage = Tr.T($"Цены клиента «{client.Name}» (уровень цен): {applied} поз.", $"«{client.Name}» кардарынын баалары (баа деңгээли): {applied} саптар.",
                    $"Prices for “{client.Name}” (price level): {applied} lines.", $"«{client.Name}» müşterisinin fiyatları (fiyat seviyesi): {applied} satır.",
                    $"«{client.Name}» mijozining narxlari (narx darajasi): {applied} qator.");
            }
        }).ConfigureAwait(false);
    }

    private void ApplyForemanPrice(ClientOption client)
    {
        var candidates = Lines.Where(l => l.CanWholesale && !l.IsWholesale).ToList();
        if (candidates.Count == 0)
        {
            // 2026-11-20 (Автозапчасти): у деталей чека нет цены СТО — остаются по рознице, кассиру подсказка (продажу не блокируем).
            if (AutoPartsRules.Active && Lines.Any(l => !l.CanWholesale))
                CartMessage = Tr.T($"Клиент «{client.Name}» ({AutoPartsRules.PriceLevelName}): у товаров нет цены СТО — по рознице.",
                    $"«{client.Name}» кардары ({AutoPartsRules.PriceLevelName}): товарларда СТО баасы жок — чекене баада.",
                    $"Customer “{client.Name}” ({AutoPartsRules.PriceLevelName}): no garage price on these items — retail price.",
                    $"Müşteri «{client.Name}» ({AutoPartsRules.PriceLevelName}): ürünlerde servis fiyatı yok — perakende fiyat.",
                    $"Mijoz «{client.Name}» ({AutoPartsRules.PriceLevelName}): mahsulotlarda STO narxi yo'q — chakana narxda.");
            return;
        }
        _applyingWholesaleMode = true;
        try
        {
            foreach (var line in candidates)
                ToggleWholesale(line, refresh: false);
            RefreshFromCart();
        }
        finally
        {
            _applyingWholesaleMode = false;
        }
        // Режим «Оптовый» чека включается тоже: товары, отсканированные дальше, сразу по цене прораба.
        _isWholesaleMode = true;
        OnPropertyChanged(nameof(IsWholesaleMode));
        RememberWholesaleModeLines();
        if (AutoPartsRules.Active)
            CartMessage = Tr.T($"Цена «{AutoPartsRules.PriceLevelName}»: {client.Name} — по {candidates.Count} поз.", $"«{AutoPartsRules.PriceLevelName}» баасы: {client.Name} — {candidates.Count} позиция.",
                $"“{AutoPartsRules.PriceLevelName}” price: {client.Name} — {candidates.Count} lines.", $"«{AutoPartsRules.PriceLevelName}» fiyatı: {client.Name} — {candidates.Count} satır.",
                $"«{AutoPartsRules.PriceLevelName}» narxi: {client.Name} — {candidates.Count} ta qator.");
        else
        CartMessage = Tr.T($"Цена прораба: {client.Name} — опт по {candidates.Count} поз.", $"Прораб баасы: {client.Name} — {candidates.Count} позиция дүң баада.",
            $"Foreman price: {client.Name} — wholesale on {candidates.Count} lines.", $"Usta fiyatı: {client.Name} — {candidates.Count} satır toptan.",
            $"Prorab narxi: {client.Name} — {candidates.Count} ta qator ulgurji narxda.");
        PosLogger.Log($"Цена прораба: клиент {client.Id} отмечен как «прораб» — опт по строкам: {candidates.Count}.", "CART");
    }

    /// <summary>«Опт на весь чек»: если хоть одна строка с оптовой ценой ещё в рознице — все такие на опт,
    /// иначе все обратно в розницу.</summary>
    private void ToggleWholesaleAll()
    {
        if (!DemandPriceRight())
            return;
        var candidates = Lines.Where(l => l.CanWholesale).ToList();
        if (candidates.Count == 0)
        {
            _prompts.ShowWarning(Tr.T("У товаров этого чека не указана оптовая цена (карточка товара → «Оптовая цена»).",
                "Бул чектеги товарлардын дүң баасы көрсөтүлгөн эмес (товардын карточкасы → «Дүң баа»).",
                "The products in this receipt have no wholesale price (product card → “Wholesale price”).",
                "Bu fişteki ürünlerin toptan fiyatı yok (ürün kartı → «Toptan fiyat»).",
                "Bu chekdagi mahsulotlarning ulgurji narxi ko'rsatilmagan (mahsulot kartasi → «Ulgurji narx»)."));
            return;
        }
        var toWholesale = candidates.Any(l => !l.IsWholesale);
        foreach (var line in candidates.Where(l => l.IsWholesale != toWholesale).ToList())
            ToggleWholesale(line, refresh: false);
        RefreshFromCart();
        CartMessage = toWholesale
            ? Tr.T("Чек — по оптовым ценам.", "Чек — дүң бааларда.", "Receipt at wholesale prices.", "Fiş toptan fiyatlarla.", "Chek ulgurji narxlarda.")
            : Tr.T("Чек — снова по розничным ценам.", "Чек — кайра чекене бааларда.", "Receipt back at retail prices.", "Fiş yeniden perakende fiyatlarla.", "Chek yana chakana narxlarda.");
    }

    // 2026-10-04, клиент: «поставить тумблер сверху (Оптовый/Розничный) для продажи оптовой ценой или по
    // розничной; место, чтобы поставить галочку оптовой продажи определённого товара». Тумблер действует на
    // текущий чек: включили — все строки с оптовой ценой и всё, что отсканируют дальше, по опту; галочка «Опт»
    // у строки по-прежнему меняет один товар. Новый (пустой) или другой чек — снова «Розничный», чтобы
    // следующего покупателя случайно не пробить по оптовым ценам.
    private bool _isWholesaleMode;
    private bool _applyingWholesaleMode;

    public bool IsWholesaleMode
    {
        get => _isWholesaleMode;
        set
        {
            if (_isWholesaleMode == value)
                return;
            // 2026-11-01 (К2-06): включить «Оптовый» может только сотрудник с правом «Изменение цены в кассе»; без права тумблер возвращается.
            if (value && !_applyingWholesaleMode && !DemandPriceRight())
            {
                OnPropertyChanged();
                return;
            }
            _isWholesaleMode = value;
            OnPropertyChanged();
            if (_applyingWholesaleMode)
                return;
            var candidates = Lines.Where(l => l.CanWholesale && l.IsWholesale != value).ToList();
            _applyingWholesaleMode = true;
            try
            {
                foreach (var line in candidates)
                    ToggleWholesale(line, refresh: false);
                if (candidates.Count > 0)
                    RefreshFromCart();
            }
            finally
            {
                _applyingWholesaleMode = false;
            }
            RememberWholesaleModeLines();
            CartMessage = value
                ? Tr.T("Оптовая продажа: товары с оптовой ценой — по опту.", "Дүң сатуу: дүң баасы бар товарлар — дүң баада.", "Wholesale sale: items with a wholesale price at wholesale.", "Toptan satış: toptan fiyatı olan ürünler toptan fiyatla.", "Ulgurji savdo: ulgurji narxi bor mahsulotlar ulgurji narxda.")
                : Tr.T("Розничная продажа.", "Чекене сатуу.", "Retail sale.", "Perakende satış.", "Chakana savdo.");
            PosLogger.Log($"Опт: тумблер чека → {(value ? "оптовый" : "розничный")}, строк переключено {candidates.Count}.", "CART");
        }
    }

    private void RememberWholesaleModeLines()
    {
        _wholesaleModeSessionId = _activeSessionId;
        _wholesaleModeSeenLines.Clear();
        foreach (var line in Lines)
            if (!string.IsNullOrEmpty(line.ItemId))
                _wholesaleModeSeenLines.Add(line.ItemId);
    }

    /// <summary>После каждого обновления строк: другой или пустой чек — тумблер в «Розничный»; в оптовом
    /// режиме новые строки с оптовой ценой сразу по опту (уже бывшие строки не трогаем — их могли
    /// снять галочкой вручную).</summary>
    private void ApplyWholesaleModeToNewLines()
    {
        if (_applyingWholesaleMode)
            return;
        // Пустой чек сбрасывает режим, только если в нём уже были строки (чек оплачен или очищен):
        // включить «Оптовый» до первого скана можно.
        var newReceipt = (Lines.Count == 0 && _wholesaleModeSeenLines.Count > 0) || _wholesaleModeSessionId != _activeSessionId;
        // 2026-11-21 («Базар», режим «Опт», пункт 6 задания): оптовая цена по умолчанию — новый чек начинается «Оптовым» (только у кассира с правом на цену; кассир может снять тумблер на этом чеке).
        // Вне «Базара» и в режиме «Розница» умолчание — «Розничный», как всегда.
        var wholesaleDefault = BazaarModules.WholesaleMode && HasPriceRightQuiet;
        if (newReceipt)
        {
            if (_isWholesaleMode != wholesaleDefault)
            {
                _isWholesaleMode = wholesaleDefault;
                OnPropertyChanged(nameof(IsWholesaleMode));
            }
            RememberWholesaleModeLines(); // чек и его строки учтены: тумблер, который кассир потом снимет, больше не возвращается
        }
        if (!_isWholesaleMode)
        {
            RememberWholesaleModeLines();
            return;
        }

        var fresh = Lines.Where(l => !string.IsNullOrEmpty(l.ItemId) && !_wholesaleModeSeenLines.Contains(l.ItemId)).ToList();
        foreach (var line in fresh)
            _wholesaleModeSeenLines.Add(line.ItemId);
        var toWholesale = fresh.Where(l => l.CanWholesale && !l.IsWholesale).ToList();
        if (toWholesale.Count == 0)
            return;
        _applyingWholesaleMode = true;
        try
        {
            foreach (var line in toWholesale)
                ToggleWholesale(line, refresh: false);
            RefreshFromCart();
        }
        finally
        {
            _applyingWholesaleMode = false;
        }
        RememberWholesaleModeLines();
    }

    private double UnitCostOf(CartLineItemVm line) => UnitCostOf(line.ProductId, line.SalePackageId);

    private double UnitCostOf(string? productId, string? salePackageId)
    {
        if (string.IsNullOrWhiteSpace(productId) || _catalogLookup?.Invoke(productId) is not { } tile || tile.PurchasePrice <= 0)
            return 0;
        // 2026-11-13: закупка упаковки = закупка базовой единицы × множитель (для проверки «ниже закупки» и убытка).
        if (SaleUnitOfLine(productId, salePackageId) is { Factor: > 0m } saleUnit)
            return tile.PurchasePrice * (double)saleUnit.Factor;
        if (!string.IsNullOrWhiteSpace(salePackageId) && tile.PieceOption is { QuantityInPackage: > 0 } piece
            && string.Equals(piece.Id, salePackageId, StringComparison.OrdinalIgnoreCase))
            return tile.PurchasePrice / piece.QuantityInPackage;
        return tile.PurchasePrice;
    }

    /// <summary>2026-11-13 (сервер bc1112): есть ли у кассира право «Продажа ниже закупки» (can_sell_below_cost). Нет сервиса прав (тесты, автономный режим) — не ограничиваем.</summary>
    public bool CanSellBelowCost => _permissions is null || _permissions.HasPermission(PosPermissions.SellBelowCost);

    private static decimal ToMoney(double v) => double.IsFinite(v) ? (decimal)v : 0m;

    /// <summary>2026-11-13: строки чека, проданные после скидки (на строку и/или на чек — <paramref name="orderDiscount"/>) ниже закупки. Закупочной цены нет — не проверяем. Вызывать на UI-потоке.</summary>
    private IReadOnlyList<BelowCostHit> FindBelowCostHits(double orderDiscount) =>
        BelowCostGuard.Find(
            Lines.Select(l => new BelowCostLine(l.Title, ToMoney(UnitCostOf(l)), ToMoney(l.Quantity), ToMoney(l.LineTotal), l.HasDiscount || l.IsManualPrice)).ToList(),
            ToMoney(orderDiscount));

    /// <summary>2026-10-20 (живой аудит кассы, К5): тот же расчёт убытка, что LossWarningText, но прямо по чеку (корзине), а не по
    /// строкам экрана. Окно кассы записывает скидку в чек БЕЗ обновления экрана и экрана покупателя, спрашивает «Продажа в
    /// убыток… применить?» по этому тексту и только после «Да» показывает скидку (раньше покупатель видел её до ответа).
    /// null — убытка нет.</summary>
    public string? LossWarningTextFromCart(bool afterPriceChange = false)
    {
        try
        {
            if (!_cart.HasCart || _cart.Root.ValueKind != JsonValueKind.Object)
                return null;
            var root = _cart.Root;
            var items = CartDisplayHelper.EnumerateItems(root).ToList();
            static double TotalOf(JsonElement it) =>
                double.TryParse(CartDisplayHelper.LineTotal(it), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0;
            var orderDiscount = CartTotalsCalculator.Calculate(root).OrderDiscount;
            var gross = items.Sum(it => Math.Max(0, TotalOf(it)));
            var share = gross > 0 ? Math.Clamp(orderDiscount / gross, 0, 1) : 0;
            var loss = new List<(string Title, double Loss)>();
            foreach (var it in items)
            {
                var cost = UnitCostOf(CartDisplayHelper.TryProductId(it), CartDisplayHelper.SalePackageId(it));
                var qty = CartDisplayHelper.LineQuantity(it);
                var lineTotal = TotalOf(it);
                var hasDiscount = CartDisplayHelper.EffectiveLineDiscount(it) > 1e-6 || ReceiptSnapshotCartEditor.IsManualPriceLine(it) // 2026-12-03
                                  || lineTotal + 1e-6 < CartDisplayHelper.UnitPrice(it) * qty;
                if (cost <= 0 || !(hasDiscount || share > 0))
                    continue;
                var net = Math.Max(0, lineTotal) * (1 - share);
                var value = Math.Round(Math.Max(0, cost * qty - net), 2);
                if (value > 0.005)
                    loss.Add((CartDisplayHelper.ItemName(it), value));
            }
            if (loss.Count == 0)
                return null;
            var total = loss.Sum(l => l.Loss);
            var lossWord = Tr.T("убыток", "зыян", "loss", "zarar", "zarar");
            var list = string.Join("\n", loss.Take(5).Select(l => $"• {l.Title}: {lossWord} {MoneyText.Som(l.Loss)}"));
            PosLogger.Log($"{(afterPriceChange ? "Цена" : "Скидка")} в убыток: {total:0.00} сом по {loss.Count} поз. (до применения).", "CART");
            if (afterPriceChange) // 2026-12-03: правка цены, а не скидка
                return Tr.T($"С такой ценой товар продаётся дешевле закупки — убыток {MoneyText.Amount(total)} сом.\n{list}",
                    $"Мындай баа менен товар сатып алуу баасынан арзан сатылат — зыян {MoneyText.Amount(total)} сом.\n{list}",
                    $"At this price the item sells below cost — loss {MoneyText.Amount(total)} som.\n{list}",
                    $"Bu fiyatla ürün alış fiyatının altında satılıyor — zarar {MoneyText.Amount(total)} som.\n{list}",
                    $"Bunday narxda mahsulot xarid narxidan arzon sotiladi — zarar {MoneyText.Amount(total)} so'm.\n{list}");
            return Tr.T(
                $"Со скидкой товар продаётся дешевле закупки — убыток {MoneyText.Amount(total)} сом.\n{list}",
                $"Арзандатуу менен товар сатып алуу баасынан арзан сатылат — зыян {MoneyText.Amount(total)} сом.\n{list}",
                $"With this discount the item sells below cost — loss {MoneyText.Amount(total)} som.\n{list}",
                $"Bu indirimle ürün alış fiyatının altında satılıyor — zarar {MoneyText.Amount(total)} som.\n{list}",
                $"Chegirma bilan mahsulot xarid narxidan arzon sotilmoqda — zarar {MoneyText.Amount(total)} so'm.\n{list}");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Убыток по чеку до применения скидки не посчитан: {ex.Message}", "WARNING");
            return null;
        }
    }

    /// <summary>Скидка увела чек в убыток — предупреждение кассиру (после скидки на чек или на позицию).</summary>
    public void WarnIfSellingAtLoss()
    {
        if (LossWarningText() is { } text)
            _prompts.ShowWarning(text);
    }

    /// <summary>2026-10-04, клиент: «если скидку случайно выдать в убыток — предупреждающий экран, и только
    /// после подтверждения (кнопка «Я знаю что делаю») добавить скидку». Текст предупреждения или null,
    /// если после скидки убытка нет.</summary>
    public string? LossWarningText()
    {
        UpdateLossMarks();
        var loss = Lines.Where(l => l.HasLoss).ToList();
        if (loss.Count == 0)
            return null;
        var total = loss.Sum(l => l.LossAmount);
        var list = string.Join("\n", loss.Take(5).Select(l => $"• {l.Title}: {l.LossDisplayText}"));
        PosLogger.Log($"Скидка в убыток: {total:0.00} сом по {loss.Count} поз.", "CART");
        return Tr.T(
            $"Со скидкой товар продаётся дешевле закупки — убыток {MoneyText.Amount(total)} сом.\n{list}",
            $"Арзандатуу менен товар сатып алуу баасынан арзан сатылат — зыян {MoneyText.Amount(total)} сом.\n{list}",
            $"With this discount the item sells below cost — loss {MoneyText.Amount(total)} som.\n{list}",
            $"Bu indirimle ürün alış fiyatının altında satılıyor — zarar {MoneyText.Amount(total)} som.\n{list}",
            $"Chegirma bilan mahsulot xarid narxidan arzon sotilmoqda — zarar {MoneyText.Amount(total)} so'm.\n{list}");
    }

    /// <summary>2026-10-15: снимок убыточных строк чека ДО оплаты. Раньше журнал убытков писался после
    /// CheckoutAsync(...).ConfigureAwait(false): UpdateLossMarks правил свойства строк не с UI-потока
    /// («Call from invalid thread» глотался try/catch — запись терялась), а _cart.Root к тому моменту
    /// уже новая пустая корзина — скидка на весь чек терялась, убыток занижался. Вызывать на UI-потоке;
    /// строки не меняет. <paramref name="orderDiscount"/> — скидка на чек из окна оплаты (с бонусами).</summary>
    private List<LossSaleLine> CaptureLossLines(double orderDiscount)
    {
        var result = new List<LossSaleLine>();
        try
        {
            var gross = Lines.Sum(l => Math.Max(0, l.LineTotal));
            var share = gross > 0 ? Math.Clamp(orderDiscount / gross, 0, 1) : 0;
            foreach (var line in Lines)
            {
                var cost = UnitCostOf(line);
                if (cost <= 0 || !(line.HasDiscount || line.IsManualPrice || share > 0))
                    continue;
                var net = Math.Max(0, line.LineTotal) * (1 - share);
                var loss = Math.Round(Math.Max(0, cost * line.Quantity - net), 2);
                if (loss <= 0.005)
                    continue;
                result.Add(new LossSaleLine
                {
                    Title = line.Title,
                    Quantity = line.Quantity,
                    Unit = line.Unit,
                    UnitPrice = line.UnitPrice,
                    UnitCost = cost,
                    Net = Math.Round(cost * line.Quantity - loss, 2),
                    Loss = loss,
                });
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Убыток по чеку не посчитан: {ex.Message}", "WARNING");
        }
        return result;
    }

    /// <summary>Оплаченный чек с убытком — в журнал для программы владельца (LossSalesStore).
    /// 2026-10-15: пишет из снимка <see cref="CaptureLossLines"/>, снятого до оплаты, — UI не трогает,
    /// можно вызывать с любого потока.</summary>
    private static void RecordLossSale(string? saleId, IReadOnlyList<LossSaleLine>? lossLines)
    {
        try
        {
            if (lossLines is not { Count: > 0 })
                return;
            LossSalesStore.Append(new LossSaleRecord
            {
                At = DateTimeOffset.Now,
                SaleId = saleId,
                Cashier = PosApp.CurrentUserDisplayName ?? "",
                Lines = lossLines.ToList(),
            });
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Продажа в убыток не записана: {ex.Message}", "WARNING");
        }
    }
}
