using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Ui.Shared;

namespace NurMarketKassa.Services;

/// <summary>Синхронизация остатков каталога с API и корректировка после продаж.
/// <para>2026-12-24 (аудит №10, О3): порядок источников остатка плитки (одно место — держать в голове только его):
/// 1) лента products/changes и сверка каталога (CatalogFeedSync) — серверный остаток, но товар, который здесь «трогали» недавно, отправляется сейчас,
///    в битом неотправленном чеке или продан соседней кассой по LAN, лента не перезаписывает (<see cref="FeedStockGuard.IsHeldByLocalActivity"/>);
/// 2) сразу после продажи/возврата — своё вычитание/прибавление (<see cref="ApplySoldItemsDecrement"/>, <see cref="ApplyReturnedItemsIncrement"/>),
///    при pack_pieces_exact — поверх него stock[] ответа оплаты (<see cref="ApplyCheckoutResponseStock"/>);
/// 3) сверка с сервером после продажи/прихода и отложенное перечитывание через окно защиты (<see cref="ScheduleStockReread"/>; пачкой при products_list_ids);
/// 4) во всех местах, где пишется число сервера, из него вычитаются неотправленные чеки этого ПК (<see cref="WithUnsent"/>, <see cref="FeedStockGuard.UnsentQuantity"/>).</para>
/// <para>2026-12-24 (аудит кассы №11, п. 5, О-3): таблица источников целиком (сверху вниз — кто перезаписывает кого; «− неотпр.» = через <see cref="WithUnsent"/>):
/// <code>
/// №  источник                                   когда                                    − неотпр.  кто защищает
/// 1  лента products/changes, сверка каталога    фоном, раз в N секунд                    да         FeedStockGuard.IsHeldByLocalActivity (отправка, битые, LAN)
/// 2  RememberedStock (последнее число сервера)  ответ карточки ≤ 3 мин назад              да         RememberedSlack 30 с, стирается свежей лентой
/// 3  своё вычитание / прибавление               сразу после продажи / возврата           —          ApplySoldItemsDecrement / ApplyReturnedItemsIncrement
/// 4  stock[] ответа оплаты (pack_pieces_exact)  первый ответ 201 (и пакет), product_id+quantity  да  #0022a; товар в отправке не трогается; группа туши — всем
/// 5  перечитывание с сервера                    после продажи/прихода через окно защиты  да         ScheduleStockReread (пачкой ?ids= при products_list_ids)
/// </code>
/// Туши «общий вес»: число сервера одно на группу (<see cref="ServerCarcasses.SharedGroupOf"/>) — источники 1–5 пишут его всем товарам группы, а проверки нехватки
/// (NegativeStockPolicy.LocalShortage) складывают нужное по группе. Новый источник остатка — строка в этой таблице и вычитание неотправленных.</para></summary>
public static class StockSyncService
{

    /// <summary>
    /// Читает остаток из JSON товара. Поддерживает плоские поля и массив stocks[] с привязкой к кассе.
    /// </summary>
    public static double ResolveStockQuantity(JsonElement product, bool mustWeigh) =>
        ResolveStockQuantity(product, mustWeigh, null);

    /// <param name="props">2026-10-04, отчёт о производительности (п. 16): поля товара, заранее собранные
    /// одним проходом (ProductCatalogMapper.TryTile, JsonProps) — те же правила, без перебора всех полей
    /// товара на каждое из ~15 имён остатка.</param>
    internal static double ResolveStockQuantity(JsonElement product, bool mustWeigh, IReadOnlyDictionary<string, JsonElement>? props)
    {
        if (product.ValueKind != JsonValueKind.Object)
            return 0;

        // 1) Остатки по кассам/складам — приоритет для POS.
        if (TryResolveFromStocksArray(product, mustWeigh, props) is { } fromStocks)
            return fromStocks;

        // 2) Весовые плоские поля.
        if (mustWeigh)
        {
            if (TryReadDouble(product, "stock_weight", props) is { } sw)
                return sw;
            if (TryReadDouble(product, "weight", props) is { } w)
                return w;
        }

        // 3) Плоские поля остатка.
        foreach (var key in new[]
                 {
                     "stock_quantity",
                     "available_quantity",
                     "available",
                     "current_stock",
                     "balance",
                     "remains",
                     "remain",
                     "stock",
                     "qty",
                     "quantity",
                 })
        {
            if (TryReadDouble(product, key, props) is { } value)
                return value;
        }

        // 4) Вложенный объект stock: { quantity / ... }
        if (JsonProps.TryGet(product, props, "stock", out var stockObj) && stockObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "stock_quantity", "quantity", "qty", "amount", "value" })
            {
                if (TryReadDouble(stockObj, key) is { } nested)
                    return nested;
            }
        }

        return 0;
    }

    /// <summary>
    /// Синхронно выставляет Quantity/StockInfo (для маппинга и записи в SQLite до привязки к UI).
    /// </summary>
    public static void ApplyQuantityToTile(CatalogProductTileVm vm, double quantity, bool mustWeigh)
    {
        ApplyQuantityCore(vm, quantity, mustWeigh);
    }

    /// <summary>
    /// Обновление уже отображаемой плитки: PropertyChanged только на UI-потоке.
    /// </summary>
    public static void ApplyQuantityToTileOnUi(CatalogProductTileVm vm, double quantity, bool mustWeigh) =>
        UiDispatcherHolder.Post(() => ApplyQuantityCore(vm, quantity, mustWeigh));

    private static void ApplyQuantityCore(CatalogProductTileVm vm, double quantity, bool mustWeigh)
    {
        vm.Quantity = quantity;
        vm.StockInfo = FormatStockInfo(quantity, mustWeigh, vm.Unit, vm.PieceOption);
        vm.IsLowStock = CatalogProductTileVm.IsLow(quantity, vm.MinQuantity); // 2026-11-06 (В12, Б-8): «Минимальный остаток» карточки, иначе общий порог 10
    }

    /// <summary>Подпись остатка плитки: «5 шт.», «12,345 кг», в минусе — «Минус −3 шт.» (2026-11-22, <see cref="StockLabel"/>). Строка та же, что считалась в ApplyQuantityCore.</summary>
    public static string FormatStockInfo(double quantity, bool mustWeigh, string? unit) => FormatStockInfo(quantity, mustWeigh, unit, null);

    /// <summary>2026-12-21 (баг «5.75 шт»): у товара «поштучно из упаковки» остаток лежит в упаковках — пишем «5 уп. + 3 шт» (<see cref="PackStockText"/>), а не «5,75 шт.».
    /// Только подпись: <c>Quantity</c> плитки, расчёты и запросы к серверу остаются в упаковках как раньше.</summary>
    public static string FormatStockInfo(double quantity, bool mustWeigh, string? unit, ProductPackageOption? pieceOption)
    {
        var qtyCulture = CultureInfo.GetCultureInfo("ru-RU");
        var shown = StockLabel.Shown(quantity); // 2026-11-22: в минусе считаем по модулю, знак и слово «Минус» добавляет StockLabel.Wrap
        if (!mustWeigh && PackStockText.TryFormat(shown, pieceOption, qtyCulture) is { } packText)
            return StockLabel.Wrap(quantity, packText, pieceOption); // 2026-12-22 (В-1): хвост −0,002 пачки — «0 шт», без «Минус −0 шт»
        var text = mustWeigh
            // 2026-10-31: «Не округляй» — остаток весового до 3 знаков без потери (12,345 кг, не «12,35»; сервер хранит до 3 знаков).
            ? $"{shown.ToString("0.###", qtyCulture)} {Tr.T("кг", "кг", "kg", "kg", "kg")}"
            : QuantityRules.ForUnit(unit) != null
                // 2026-10-26 (ХМ2): остаток дробной единицы «Хозтоваров» (37.4 м) — не до целого и в своей единице.
                ? $"{shown.ToString("0.###", qtyCulture)} {UnitCatalog.Display(unit)}" // 2026-11-01 (Д-5): единица по языку интерфейса
                // 2026-11-01 (расследование, П-5): штучный товар с дробным остатком (поштучная продажа из упаковки: 49,875) — без округления до «50».
                : $"{(Math.Abs(shown - Math.Round(shown)) < 0.0005 ? shown.ToString("F0", qtyCulture) : shown.ToString("0.###", qtyCulture))} {Tr.T("шт.", "даана", "pcs", "adet", "dona")}";
        return StockLabel.Wrap(quantity, text);
    }

    /// <summary>2026-11-22: остаток после продажи. Продажа в минус разрешена настройкой (<see cref="NegativeStockPolicy"/>) — остаток уходит ниже нуля, как на сервере
    /// (раньше обрезался до 0, и плитка показывала «0 шт.», хотя долг по остатку был). Услуге остаток не нужен — 0. Настройка выключена — как раньше, не ниже нуля.</summary>
    public static double AfterSale(double current, double soldQty, bool isService = false)
    {
        var next = current - soldQty;
        if (next >= 0 || isService || !NegativeStockPolicy.Enabled)
            return Math.Max(0, Math.Round(next, 3)); // 2026-12-21: остаток на сервере хранится с 3 знаками — без хвоста 8,6669999
        next = Math.Round(next, 3);
        return next > -StockLabel.Epsilon ? 0 : next;
    }

    /// <summary>2026-12-21 (ответ бэкенда 22.12): остаток на сервере — 3 знака, списание склеенной строки = qty3(кол-во / quantity_in_package), qty3 = quantize(0.001, ROUND_HALF_UP)
    /// = MidpointRounding.AwayFromZero (1 шт из пачки по 16 = 0,0625 → 0,063). Режим округления — только здесь.</summary>
    // 2026-12-22 (проверка Fable Н-3): в decimal — в double половина тысячной (1/80 = 0,0125) могла уйти вниз.
    internal static double RoundStockLikeServer(double qty) =>
        double.IsFinite(qty) && Math.Abs(qty) < 1e15 ? (double)Math.Round((decimal)qty, 3, MidpointRounding.AwayFromZero) : Math.Round(qty, 3, MidpointRounding.AwayFromZero);

    /// <summary>2026-12-21 (ответ бэкенда 22.12, проверка Fable И-3): сколько чек списывает с остатка каждого товара (в единицах остатка; штуки из пачки — доля пачки) — как сервер:
    /// одинаковые строки (товар + упаковка + вариант; цена у склеиваемых одна, иначе 400 duplicate_line) он списывает одной позицией, поэтому сначала складываем такие строки,
    /// округляем позицию до 3 знаков и только потом складываем позиции товара (пачка + штуки, разные упаковки и варианты). Две строки по 1 шт из пачки по 6 → 2/6 = 0,333,
    /// а не 0,167 + 0,167. Строка в единице продажи (sale_unit, кол-во × factor) — без округления, как раньше: его бэкенд не проверял.</summary>
    internal static Dictionary<string, double> SoldStockByProduct(JsonElement cart)
    {
        var raw = new Dictionary<string, (string ProductId, double Qty)>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in CartDisplayHelper.EnumerateItems(cart))
        {
            var productId = CartDisplayHelper.TryProductId(line);
            if (string.IsNullOrEmpty(productId))
                continue;
            var tile = CatalogCacheService.FindProductById(productId);
            var key = productId + "|" + CartDisplayHelper.ServerVariantId(line) + "|" + CartDisplayHelper.SalePackageId(line)
                      + "|" + CartDisplayHelper.UnitPrice(line).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            if (ProductSaleUnits.LineKey(line) is not null)
                key = "su#" + raw.Count; // единица продажи — своя позиция, без округления
            var qty = CartDisplayHelper.LineQuantityInStockUnits(line, tile);
            raw[key] = raw.TryGetValue(key, out var before) ? (productId, before.Qty + qty) : (productId, qty);
        }
        var sold = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, (productId, qty)) in raw)
            sold[productId] = (sold.TryGetValue(productId, out var before) ? before : 0) + (key.StartsWith("su#", StringComparison.Ordinal) ? qty : RoundStockLikeServer(qty));
        return sold;
    }

    public static async Task OverlayAgentStockAsync(
        IEnumerable<CatalogProductTileVm> products,
        CancellationToken ct = default)
    {
        List<JsonElement> agentProducts;
        try
        {
            agentProducts = await PosApp.CatalogApi.GetAgentProductsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"OverlayAgentStock failed: {ex}", "STOCK");
            return;
        }

        if (agentProducts.Count == 0)
        {
            PosLogger.Log("OverlayAgentStock: empty agent stock payload", "STOCK");
            return;
        }

        var qtyMap = BuildQuantityMap(agentProducts);
        var applied = 0;
        foreach (var vm in products)
        {
            if (!qtyMap.TryGetValue(vm.Id, out var qty))
                continue;

            // Синхронно: иначе SyncReplaceAllWithDiff сохранит Quantity=0 до Post.
            ApplyQuantityToTile(vm, qty, vm.MustWeigh);
            applied++;
        }

        PosLogger.Log($"OverlayAgentStock: applied={applied}, map={qtyMap.Count}", "STOCK");
    }

    // 2026-10-29: когда остаток товара последний раз менялся на этом ПК (продажа, возврат, ревизия, приход) — лента каталога
    // не применяет к такому товару серверный остаток ещё ~90 с (FeedStockGuard): сервер мог не успеть учесть операцию.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> LocalTouches = new(StringComparer.OrdinalIgnoreCase);

    internal static void MarkLocallyTouched(string productId)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return;
        LocalTouches[productId.Trim()] = Environment.TickCount64;
        Interlocked.Exchange(ref _lastAnyTouch, Environment.TickCount64);
        if (LocalTouches.Count > 2000)
            foreach (var kv in LocalTouches.Where(kv => Environment.TickCount64 - kv.Value > 600_000).ToList())
                LocalTouches.TryRemove(kv.Key, out _);
    }

    private static long _lastAnyTouch;

    /// <summary>2026-10-29: остаток какого-нибудь товара менялся на этом ПК за последнее время (признак «своя продажа» для RemoteSalesPulse).</summary>
    public static bool LocalActivityWithin(TimeSpan window)
    {
        var at = Interlocked.Read(ref _lastAnyTouch);
        return at != 0 && Environment.TickCount64 - at < window.TotalMilliseconds;
    }

    /// <summary>2026-11-01 (расследование «остаток не меняется», П-4): остаток товара менялся на этом ПК ПОСЛЕ указанного момента (начала загрузки каталога) —
    /// страницы, скачанные до этого, несут остаток без этой операции.</summary>
    public static bool TouchedSince(string productId, DateTime sinceUtc) =>
        IsReceiptHeld(productId) // 2026-11-11 (Д-4): приход товара в пути — серверный остаток мог уже включать его
        || LocalTouches.TryGetValue(productId, out var at) && Environment.TickCount64 - at <= (DateTime.UtcNow - sinceUtc).TotalMilliseconds;

    /// <summary>2026-11-12 (Л-23): остаток менялся на этом ПК после <paramref name="sinceUtc"/> — только местные операции, без защиты «приход в пути».</summary>
    internal static bool LocalTouchedSince(string productId, DateTime sinceUtc) =>
        LocalTouches.TryGetValue(productId.Trim(), out var at) && Environment.TickCount64 - at <= (DateTime.UtcNow - sinceUtc).TotalMilliseconds;

    /// <summary>2026-11-12 (Л-23): товар продан соседней кассой по LAN, сервер ещё не знает (как в FeedStockGuard.IsHeldByLocalActivity).</summary>
    private static bool LanPending(string productId)
    {
        try
        {
            return UserPreferences.Instance.LanSyncEnabled
                && Lan.LanStockAdjuster.PendingProductIds().Any(p => string.Equals(p, productId, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return true;
        }
    }

    public static bool WasLocallyTouched(string productId, TimeSpan window) =>
        IsReceiptHeld(productId) // 2026-11-11 (Д-4): приход товара в пути
        || LocalTouches.TryGetValue(productId, out var at) && Environment.TickCount64 - at < window.TotalMilliseconds;

    /// <summary>2026-11-13: защита остатков перед записью полной загрузки (общая для AvaloniaCatalogCacheService и запасного пути CatalogCacheService.SyncCatalogFullAsync): товар, чей остаток менялся
    /// на этом ПК за последние 90 с или после начала загрузки (<paramref name="snapshotStartedUtc"/>), или чей приход стоит в очереди («приход в пути»), сохраняет локальный остаток вместо серверного снимка;
    /// потом его перечитают с сервера.</summary>
    public static void KeepLocalStockForTouched(IEnumerable<CatalogProductTileVm> list, DateTime snapshotStartedUtc)
    {
        foreach (var vm in list)
        {
            // 2026-11-01 (П-4): и всё, что менялось ПОСЛЕ начала загрузки (долгая загрузка 2–6 мин): страницы до продажи несут остаток без неё.
            if (vm.Id is null || !(WasLocallyTouched(vm.Id, FeedStockGuard.LocalTouchWindow) || TouchedSince(vm.Id, snapshotStartedUtc)))
                continue;
            if (LocalProductRepository.Instance.LoadTileCopy(vm.Id) is { } keep)
                ApplyQuantityToTile(vm, keep.Quantity, vm.MustWeigh);
            ScheduleStockReread(vm.Id, FeedStockGuard.LocalTouchWindow + TimeSpan.FromSeconds(5)); // 2026-11-01 (С-4): оставили локальный — потом перечитаем с сервера
        }
    }

    // 2026-11-11 (Д-4, живая проверка на NBS: приход упаковками 2 × 5 — в «Склад → Товары» 20 шт вместо 10, журнал «лента: остаток … не применён»): очередь фоновых приходов
    // прибавляет принятое к ТЕКУЩЕМУ остатку плитки после ответа сервера (BackgroundReceivingQueue.ApplyStockToTileAsync). Между записью на сервере и этой прибавкой лента
    // (опрос ~3 с), точечное обновление или полная загрузка успевали положить на плитку серверный остаток, УЖЕ включающий приход (0 → 10), — очередь прибавляла 10 второй раз (20),
    // а защита «трогали недавно» (90 с) после этого не пускала верное число из ленты. Теперь товары, чей приход стоит в очереди и ещё не прибавлен к плитке, для ленты, точечного
    // обновления, полной загрузки и перечитывания считаются «трогали сейчас» (WasLocallyTouched/TouchedSince) — с постановки в очередь до прибавки или до завершения строки без прихода.
    // Наборы — по владельцу (очередь), после публикации не меняются: читаются без замка на каждом товаре ленты.
    private static readonly Dictionary<object, HashSet<string>> ReceiptHoldOwners = new(ReferenceEqualityComparer.Instance);
    private static HashSet<string>[] _receiptHolds = [];

    /// <summary>2026-11-11 (Д-4): заменить набор товаров «приход в пути» владельца <paramref name="owner"/> (пустой набор — снять все его товары).</summary>
    public static void SetReceiptHolds(object owner, IEnumerable<string?> productIds)
    {
        var set = new HashSet<string>(productIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id!.Trim()), StringComparer.OrdinalIgnoreCase);
        lock (ReceiptHoldOwners)
        {
            if (set.Count == 0)
                ReceiptHoldOwners.Remove(owner);
            else
                ReceiptHoldOwners[owner] = set;
            Volatile.Write(ref _receiptHolds, ReceiptHoldOwners.Values.ToArray());
        }
    }

    /// <summary>2026-11-11 (Д-4): приход этого товара стоит в очереди и ещё не прибавлен к плитке.</summary>
    public static bool IsReceiptHeld(string? productId)
    {
        var sets = Volatile.Read(ref _receiptHolds);
        if (sets.Length == 0 || string.IsNullOrWhiteSpace(productId))
            return false;
        var id = productId.Trim();
        foreach (var s in sets)
            if (s.Contains(id))
                return true;
        return false;
    }

    /// <summary>2026-11-11 (Д-4): остаток товара после ЕГО прихода — с сервера (источник правды) на плитку и в базу, минус неотправленные чеки этого ПК. Для строк, где
    /// «остаток плитки + принятое» посчитать нельзя: «упаковка с поштучной продажей» у товара склада — приход в упаковках, а плитка до перевода (convert-to-packages) в штуках.
    /// Защиту «приход в пути» не спрашивает: её держит сам этот приход, а сервер его уже учёл. true — записано.</summary>
    public static async Task<bool> ApplyServerStockAfterReceiptAsync(string productId, CancellationToken ct = default)
    {
        try
        {
            var startedUtc = DateTime.UtcNow; // 2026-11-12 (Л-23): отметка начала запроса — как в RefreshStockFromServerAsync
            var detail = await PosApp.CatalogApi.ProductsDetailAsync(productId, ct).ConfigureAwait(false);
            if (detail is not { } el)
                return false;
            var tile = CatalogCacheService.FindProductById(productId);
            if (tile is null)
                return false;
            // 2026-11-12 (Л-23, аудит Fable): продажа/возврат этого товара на этой кассе за время запроса — ответ мог быть построен до неё, запись затёрла бы её. Не пишем, вызывающий
            // поставит перечитывание (оно ждёт окно защиты «трогали недавно»). «Приход в пути» не спрашиваем: его держит сам этот приход (TouchedSince здесь не годится).
            if (LocalTouchedSince(productId, startedUtc) || LanPending(productId)
                || FeedStockGuard.IsHeldByBrokenUnsent(productId)) // 2026-12-24 (аудит №8, п. 1): товар в битом неотправленном чеке — не завышаем
            {
                PosLogger.Log($"STOCK: остаток товара {productId} менялся здесь во время запроса после прихода — серверное значение не записано, повтор позже.", "STOCK");
                return false;
            }
            var server = ResolveStockQuantity(el, tile.MustWeigh);
            var unsent = FeedStockGuard.UnsentQuantity(productId);
            var qty = WithUnsent(server, unsent); // 2026-12-23 (аудит №7, Д-4)
            PosLogger.Log($"STOCK: остаток товара {productId} после прихода — с сервера: {tile.Quantity:0.###} → {qty:0.###}" + (unsent > 0 ? $" (сервер {server:0.###} минус неотправленные чеки {unsent:0.###})." : "."), "STOCK");
            UiDispatcherHolder.Post(() => ApplyQuantityCore(tile, qty, tile.MustWeigh));
            CatalogCacheService.PersistProductStock(productId, qty, tile.MustWeigh);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"STOCK: остаток товара {productId} после прихода не прочитан с сервера ({ex.GetType().Name}: {ex.Message}) — перечитаем позже.", "STOCK");
            return false;
        }
    }

    /// <summary>2026-12-23 (аудит №7, Д-4): серверный остаток минус неотправленные чеки этого ПК. Отрицательный остаток сервера (продажа в минус по PIN) показываем честно,
    /// с вычетом неотправленного; ноль — только когда сервер сам в плюсе, а вычет неотправленного ушёл бы ниже нуля (сервер мог уже учесть часть очереди).</summary>
    internal static double WithUnsent(double server, double unsent)
    {
        if (unsent <= 0)
            return server;
        return server < 0 ? server - unsent : Math.Max(0, server - unsent);
    }

    /// <summary>2026-12-23 (выкатка сервера 24.12, туши «общий вес»): у товаров группы туш mode=shared сервер отдаёт один общий остаток (кг), поэтому продажа/возврат
    /// любого товара группы меняет остаток ВСЕХ её товаров на то же количество. Количества товаров одной группы складываются; товар без туш «общего веса» — как был.
    /// Каждое число списывается один раз на товар (двойного вычитания нет: сумма по группе, а не по строкам).</summary>
    internal static Dictionary<string, double> ExpandSharedCarcassGroups(IReadOnlyDictionary<string, double> byProduct)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (productId, qty) in byProduct)
        {
            var group = ServerCarcasses.SharedGroupOf(productId);
            if (group.Count <= 1)
            {
                result[productId] = (result.TryGetValue(productId, out var own) ? own : 0) + qty;
                continue;
            }
            foreach (var member in group)
                result[member] = (result.TryGetValue(member, out var prev) ? prev : 0) + qty;
        }
        return result;
    }

    public static void DecrementLocalStock(string productId, double soldQty)
    {
        if (string.IsNullOrWhiteSpace(productId) || soldQty <= 0)
            return;

        var id = productId.Trim();
        MarkLocallyTouched(id);
        foreach (var vm in CatalogCacheService.Products)
        {
            if (!string.Equals(vm.Id, id, StringComparison.OrdinalIgnoreCase))
                continue;

            // Авторитетное значение считаем и персистим синхронно; UI-плитка обновится отложенно.
            var next = AfterSale(vm.Quantity, soldQty, vm.IsService); // 2026-11-22: при продаже в минус остаток уходит ниже нуля (было Math.Max(0, …) → «0 шт.»)
            ApplyQuantityToTileOnUi(vm, next, vm.MustWeigh);
            CatalogCacheService.PersistProductStock(id, next, vm.MustWeigh);
            break;
        }
    }

    /// <summary>2026-10-04: сразу после оплаты — остаток проданных товаров уменьшается синхронно (и в базе, и
    /// на плитках). Строки одного товара складываются: плитка обновляется отложенно, и второе вычитание по
    /// той же vm.Quantity потеряло бы первое. Возвращает ожидаемый остаток после продажи — по нему фоновая
    /// сверка с сервером (RefreshSoldItemsStockAsync) не даст запоздавшему ответу вернуть старое число.</summary>
    public static IReadOnlyDictionary<string, double> ApplySoldItemsDecrement(JsonElement cart)
    {
        var sold = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in CartDisplayHelper.EnumerateItems(cart))
        {
            var productId = CartDisplayHelper.TryProductId(line);
            if (string.IsNullOrEmpty(productId))
                continue;
            var tile = CatalogCacheService.FindProductById(productId); // 2026-11-06 (шаг 17): по индексу, а не проходом по всему каталогу
            if (tile is null)
                PosLogger.Log($"STOCK: проданный товар {productId} не найден в каталоге кассы — плитка не уменьшена (остаток придёт из ленты/сверки).", "STOCK"); // 2026-11-01 (расследование, п. 6)
        }
        // 2026-12-21 (проверка Fable И-3): строки товара (пачка + штуки) складываются, каждая позиция списания округлена до 3 знаков, как на сервере (SoldStockByProduct)
        foreach (var (productId, qty) in SoldStockByProduct(cart))
            sold[productId] = qty;
        sold = ExpandSharedCarcassGroups(sold); // 2026-12-23 (выкатка 24.12, туши «общий вес»): продажа товара группы уменьшает общий остаток всех её товаров

        var expected = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (productId, qty) in sold)
        {
            if (FindExpectedPostSaleQuantity(productId, qty) is { } max)
                expected[productId] = max;
            DecrementLocalStock(productId, qty);
        }
        PosLogger.Log($"Остаток после продажи уменьшен сразу: товаров {expected.Count}.", "STOCK");
        return expected;
    }

    /// <summary>2026-12-24 (ответ бэкенда 24.12, штуки из пачки): при признаке pack_pieces_exact остаток после чека берётся из <c>stock[]</c> ответа оплаты, а не из своего вычитания —
    /// сервер держит остаток на целом числе штук, и последняя штука может списать 0,165 вместо 0,167. Строки без числа или товары, которых нет в каталоге кассы, — без изменений
    /// (остаётся местное вычитание <see cref="ApplySoldItemsDecrement"/>). Без признака или без <c>stock[]</c> — ничего не делает. Возвращает, сколько остатков взято с сервера.</summary>
    public static int ApplyCheckoutResponseStock(JsonElement response)
    {
        if (!Api.ServerCapabilities.Has(Api.ServerCapabilities.PackPiecesExact))
            return 0;
        var rows = ParseCheckoutStock(response);
        if (rows.Count == 0)
            return 0; // 2026-12-24 (ответ бэкенда #0022a, п. 3): повтор по ключу (200, replayed) stock[] не несёт — остаток не трогаем и не обнуляем
        // 2026-12-24 (#0022a, п. 6): туши «общий вес» — в stock[] только товары чека, а у сервера quantity каждого товара группы = общий остаток группы.
        // Тем же числом обновляем и остальные товары группы, которых нет в stock[] (иначе их плитки ждали бы ленты products/changes).
        var expanded = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (productId, server) in rows)
            expanded[productId] = server;
        foreach (var (productId, server) in rows)
            foreach (var member in ServerCarcasses.SharedGroupOf(productId))
                expanded.TryAdd(member, server);
        var applied = 0;
        foreach (var (productId, server) in expanded)
        {
            if (CatalogCacheService.FindProductById(productId) is not { IsService: false } vm)
                continue;
            // 2026-12-24 (аудит №10, Б1): как во всех остальных местах — товар в чеке, который сейчас отправляется, в битом неотправленном чеке или в продаже
            // соседней кассы (LAN) не трогаем: остаётся местное вычитание. Остальным — остаток сервера минус неотправленные чеки этого товара, иначе плитка завышена,
            // и следующий чек ушёл бы в фон без проверки сервером (WhyWaitForServerStock).
            if (FeedStockGuard.IsSendingNow(productId) || FeedStockGuard.IsHeldByBrokenUnsent(productId) || LanPending(productId))
                continue;
            var qty = WithUnsent(server, FeedStockGuard.UnsentQuantity(productId));
            MarkLocallyTouched(productId);
            ApplyQuantityToTileOnUi(vm, qty, vm.MustWeigh);
            CatalogCacheService.PersistProductStock(productId, qty, vm.MustWeigh);
            applied++;
        }
        if (applied > 0)
            PosLogger.Log($"Остаток после продажи взят из ответа сервера (stock[]): товаров {applied}.", "STOCK");
        return applied;
    }

    /// <summary>2026-12-24 (ответ бэкенда #0022a, заменяет догадки аудита №10, Б2): строка <c>stock[]</c> ответа pos/checkout/ — ровно
    /// <c>{"product_id": "&lt;uuid&gt;", "quantity": "124.688"}</c>: quantity — остаток ПОСЛЕ чека в учётной единице товара (как quantity в products/list),
    /// строка с 3 знаками, бывает отрицательной; берётся как пришёл. Проданное количество лежит в другом массиве (items[].quantity) — его не читаем.
    /// Других полей в строке нет. Одна строка на товар, порядок не совпадает с items[]. <c>stock_variants</c> (варианты) не читаем: остаток вариантов
    /// касса ведёт своим вычитанием (ProductVariantCache.ApplySale).</summary>
    internal const string CheckoutStockQuantityField = "quantity";

    private static int _unknownStockFieldsLogged;

    /// <summary>2026-12-24 (#0022a): строки <c>stock[]</c> ответа оплаты: в корне, в <c>data</c> или в <c>sale</c> (строка results[] пакета pos/checkout/batch/ — <c>results[].sale.stock</c>).
    /// Только <c>product_id</c> и <c>quantity</c> (число или строка); остальное — пропуск.</summary>
    internal static List<(string ProductId, double Quantity)> ParseCheckoutStock(JsonElement response)
    {
        var list = new List<(string, double)>();
        if (response.ValueKind != JsonValueKind.Object)
            return list;
        var scopes = new List<JsonElement> { response };
        foreach (var inner in new[] { "data", "sale" })
            if (response.TryGetProperty(inner, out var nested) && nested.ValueKind == JsonValueKind.Object)
                scopes.Add(nested);
        foreach (var scope in scopes)
        {
            if (!scope.TryGetProperty("stock", out var arr) || arr.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var row in arr.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object)
                    continue;
                var id = row.TryGetProperty("product_id", out var pv) && pv.ValueKind == JsonValueKind.String ? pv.GetString() : null;
                double? qty = null;
                if (row.TryGetProperty(CheckoutStockQuantityField, out var v))
                {
                    if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n))
                        qty = n;
                    else if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var sv))
                        qty = sv;
                }
                if (!string.IsNullOrWhiteSpace(id) && qty is { } q && double.IsFinite(q))
                    list.Add((id.Trim(), q));
                else if (Interlocked.Exchange(ref _unknownStockFieldsLogged, 1) == 0)
                    // 2026-12-24 (аудит кассы №11, Б-4): строка stock[] не по формату #0022a — касса молча вернулась бы к своему вычитанию. Один WARNING за запуск с именами полей.
                    PosLogger.Log($"Ответ оплаты: строка stock[] не по формату (ждём product_id и quantity; поля: {string.Join(", ", row.EnumerateObject().Select(x => x.Name).Take(12))}). Остаток — по своему вычитанию.", "WARNING");
            }
            if (list.Count > 0)
                break;
        }
        return list;
    }

    /// <summary>2026-10-20 (живой аудит кассы, К8): после возврата остаток в каталоге не возвращался до «Обновить каталог»
    /// (продажа уменьшает сразу — ApplySoldItemsDecrement). Возвращённое количество (в единицах остатка каталога) —
    /// сразу на плитки и в базу. Возвращает ожидаемый остаток после возврата — для сверки с сервером
    /// (RefreshReturnedItemsStockAsync).</summary>
    public static IReadOnlyDictionary<string, double> ApplyReturnedItemsIncrement(IReadOnlyDictionary<string, double> returned)
    {
        returned = ExpandSharedCarcassGroups(returned); // 2026-12-23 (туши «общий вес»): возврат поднимает общий остаток всех товаров группы
        var expected = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (productId, qty) in returned)
        {
            if (string.IsNullOrWhiteSpace(productId) || qty <= 0)
                continue;
            var id = productId.Trim();
            // 2026-12-22 (аудит В-6): плитка по индексу id, а не проходом по каталогу
            if (CatalogCacheService.FindProductById(id) is { } vm)
            {
                // 2026-10-31 (стресс-тест 1.17.68, В-6): у услуги остатка нет (продажа его не уменьшает) — возврат не должен «поднимать» его с 0 до 1–2.
                if (vm.IsService)
                    continue;
                var next = vm.Quantity + qty;
                MarkLocallyTouched(id);
                expected[id] = next;
                ApplyQuantityToTileOnUi(vm, next, vm.MustWeigh);
                CatalogCacheService.PersistProductStock(id, next, vm.MustWeigh);
            }
        }
        PosLogger.Log($"Остаток после возврата увеличен сразу: товаров {expected.Count}.", "STOCK");
        return expected;
    }

    /// <summary>2026-10-20 (К8): сверка остатка вернувшихся товаров с сервером. Сервер мог ещё не учесть возврат и отдать
    /// старое (меньшее) число — тогда оставляем увеличенный остаток, как при продаже.</summary>
    public static async Task RefreshReturnedItemsStockAsync(IReadOnlyDictionary<string, double> expectedMin, CancellationToken ct = default)
    {
        foreach (var (productId, min) in expectedMin)
        {
            try
            {
                var detail = await PosApp.CatalogApi.ProductsDetailAsync(productId, ct).ConfigureAwait(false);
                if (detail is not { } el)
                    continue;
                var tile = CatalogCacheService.FindProductById(productId); // 2026-11-06 (шаг 17)
                var mustWeigh = tile?.MustWeigh ?? CartDisplayHelper.ProductMustWeigh(el);
                var qty = ResolveStockQuantity(el, mustWeigh);
                if (qty < min - StockTolerance.Exact)
                {
                    // 2026-12-22 (аудит Д-1): меньшее число сервера держим не навсегда — через окно защиты остаток перечитывается и кладётся как есть
                    // (если местное увеличение было завышено, сервер его поправит, а не ждёт ленты изменений или сверки).
                    PosLogger.Log($"RefreshReturnedItemsStock: stale server qty for {productId} ({qty} < expected {min}) — keeping optimistic value, reread scheduled", "STOCK");
                    ScheduleStockReread(productId, FeedStockGuard.LocalTouchWindow + TimeSpan.FromSeconds(5));
                    continue;
                }

                if (tile != null)
                    UiDispatcherHolder.Post(() => ApplyQuantityCore(tile, qty, tile.MustWeigh));
                CatalogCacheService.PersistProductStock(productId, qty, mustWeigh);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"RefreshReturnedItemsStock failed for {productId}: {ex.Message}", "STOCK");
            }
        }
    }

    // ---- 2026-11-01 (приёмка 1.17.72, С-4/С-5): отложенное перечитывание остатка ----
    // Защита остатка (FeedStockGuard: очередь неотправленных чеков, «трогали недавно») отбрасывает изменения товара из ленты, а курсор ленты уходит вперёд —
    // пропущенное законное изменение (приход с другого ПК) больше не повторяется. Поэтому такие товары ставятся в очередь: когда защита с них
    // снята, остаток читается с сервера (ProductsDetailAsync) и кладётся на плитку и в базу. Срок жизни записи — 30 минут.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Due, long Since)> RereadQueue = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object RereadLoopGate = new();
    private static bool _rereadLoopRunning;
    // 2026-11-12 (Л-6): срок жизни записи, шаг цикла и пауза «защита действует» — поля для тестов (по умолчанию 30 минут, 5 с и 30 с, как раньше).
    internal static TimeSpan RereadMaxAge = TimeSpan.FromMinutes(30);
    internal static TimeSpan RereadTick = TimeSpan.FromSeconds(5);
    internal static TimeSpan RereadRetryDelay = TimeSpan.FromSeconds(30);

    /// <summary>2026-11-12 (Л-6): товар стоит в очереди перечитывания остатка (для тестов).</summary>
    internal static bool IsRereadScheduled(string productId) => RereadQueue.ContainsKey(productId.Trim());

    /// <summary>2026-11-12 (Л-6): через сколько перечитывание товара (null — не стоит в очереди); для тестов.</summary>
    internal static TimeSpan? RereadDueIn(string productId) =>
        RereadQueue.TryGetValue(productId.Trim(), out var e) ? TimeSpan.FromMilliseconds(e.Due - Environment.TickCount64) : null;

    // ── 2026-12-23 (вопрос бэкенда №19: касса раз в ~3 минуты читает карточки products/{id}/ по одной) ──
    // Сверка недавних (каждые 150 с, 100 товаров) и лента для товаров под защитой остатка (FeedStockGuard) ставили перечитывание карточки каждого такого товара.
    // Теперь: (1) если остаток из ответа (минус неотправленные чеки) уже равен кассовому — перечитывать нечего; (2) иначе остаток из ответа запоминается и, когда
    // защита снимется, применяется без запроса — если с момента ответа здесь не было продаж/возвратов/прихода, очередь чеков не менялась и чек не отправляется;
    // (3) только в остальных случаях — карточка с сервера (через ApiThrottle). Смысл остатка тот же: сервер минус неотправленные чеки этого ПК.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (double Server, DateTime AtUtc, long QueueVersion)> RememberedStock = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Запас по времени на сам запрос ленты: изменения на кассе за это время до ответа считаются «после ответа».</summary>
    internal static readonly TimeSpan RememberedSlack = TimeSpan.FromSeconds(30);
    // 2026-12-24 (аудит №8, п. 7): было 10 минут — за это время продажи других касс учла бы только следующая лента. Защита (90 с + повтор) снимается за 2–3 минуты;
    // старше 3 минут — карточка с сервера (через ApiThrottle). И свежий остаток из ленты сразу стирает запомненное (ForgetRememberedStock).
    internal static readonly TimeSpan RememberedMaxAge = TimeSpan.FromMinutes(3);

    /// <summary>2026-12-24 (аудит №8, п. 7): лента применила остаток товара — запомненный из прежнего ответа больше не нужен (иначе перечитывание затёрло бы новый старым).</summary>
    public static void ForgetRememberedStock(string productId)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return;
        RememberedStock.TryRemove(productId.Trim(), out _);
        // 2026-12-25 (бэкенд, журнал 23.12: products/{id}/ каждые 90–180 с на товар): лента уже принесла свежий остаток сервера и он применён —
        // отложенное перечитывание карточки этого товара больше не нужно (раньше оно всё равно шло запросом products/{id}/ через ~95 с).
        RereadQueue.TryRemove(productId.Trim(), out _);
    }

    // 2026-12-25 (бэкенд, журнал 23.12): фоновое перечитывание спрашивает карточку одного товара не чаще раза в RereadMinGap. Ходовой товар, проданный здесь
    // каждые 1–2 минуты, раньше перечитывался после каждой сверки недавних (150 с) и ленты. Запись не снимается, а откладывается — остаток всё равно придёт с сервера.
    internal static TimeSpan RereadMinGap = TimeSpan.FromMinutes(5);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> LastCardReread = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>2026-12-25: true — карточку товара фоновое перечитывание спрашивало меньше <see cref="RereadMinGap"/> назад; <paramref name="dueTick"/> — когда можно снова.
    /// false — можно спрашивать сейчас. 2026-12-26 (аудит кассы): отметка «спросили» — только после успешного запроса (<see cref="MarkCardReread"/>);
    /// раньше ставилась здесь, и сбой сети откладывал перечитывание на 5 минут.</summary>
    internal static bool DeferCardReread(string productId, long nowTick, out long dueTick)
    {
        var id = productId.Trim();
        var gap = (long)RereadMinGap.TotalMilliseconds;
        if (LastCardReread.TryGetValue(id, out var last) && nowTick - last >= 0 && nowTick - last < gap)
        {
            dueTick = last + gap;
            return true;
        }
        dueTick = nowTick;
        return false;
    }

    /// <summary>2026-12-26: сервер ответил на запрос карточки товара — следующий не раньше <see cref="RereadMinGap"/>.</summary>
    internal static void MarkCardReread(string productId, long nowTick)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return;
        if (LastCardReread.Count > 5000)
            LastCardReread.Clear();
        LastCardReread[productId.Trim()] = nowTick;
    }

    internal static int RereadHttpCountForTests;

    private static readonly string[] StockFieldNames =
        ["stocks", "stock_weight", "weight", "stock_quantity", "available_quantity", "available", "current_stock", "balance", "remains", "remain", "stock", "qty", "quantity"];

    /// <summary>В карточке ленты есть поле остатка.</summary>
    public static bool HasStockField(JsonElement item) =>
        item.ValueKind == JsonValueKind.Object && StockFieldNames.Any(n => item.TryGetProperty(n, out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined));

    /// <summary>Остаток товара из ленты/сверки не применён (защита). true — нужно перечитывание (остаток из ответа отличается от кассового; он запомнен);
    /// false — перечитывать нечего (тот же остаток, или в карточке нет остатка).</summary>
    public static bool NoteSkippedFeedStock(string productId, JsonElement item)
    {
        try
        {
            var tile = CatalogCacheService.FindProductById(productId);
            if (tile is null)
                return true; // плитки нет — как раньше
            if (!HasStockField(item))
                return false;
            var server = ResolveStockQuantity(item, tile.MustWeigh);
            var expected = WithUnsent(server, FeedStockGuard.UnsentQuantity(productId));
            if (Math.Abs(expected - tile.Quantity) <= StockTolerance.Exact) // 2026-12-24 (аудит №8, п. 8): допуски — StockTolerance
            {
                RememberedStock.TryRemove(productId.Trim(), out _);
                return false;
            }
            RememberedStock[productId.Trim()] = (server, DateTime.UtcNow, DatabaseService.OfflineSalesVersion);
            if (RememberedStock.Count > 5000)
                RememberedStock.Clear();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"STOCK: остаток товара {productId} из ленты не сверен ({ex.GetType().Name}) — перечитаем.", "STOCK");
            return true;
        }
    }

    /// <summary>Применить запомненный остаток из ответа ленты без запроса. false — нельзя (менялось здесь, очередь чеков изменилась, отправляется, старый) — нужен запрос.</summary>
    internal static bool TryApplyRememberedStock(string productId)
    {
        if (!RememberedStock.TryRemove(productId.Trim(), out var r))
            return false;
        try
        {
            if (DateTime.UtcNow - r.AtUtc > RememberedMaxAge
                || r.QueueVersion != DatabaseService.OfflineSalesVersion
                || LocalTouchedSince(productId, r.AtUtc - RememberedSlack) || IsReceiptHeld(productId) || LanPending(productId)
                || FeedStockGuard.IsSendingNow(productId))
                return false;
            var tile = CatalogCacheService.FindProductById(productId);
            if (tile is null)
                return false;
            var unsent = FeedStockGuard.UnsentQuantity(productId);
            var qty = WithUnsent(r.Server, unsent);
            if (Math.Abs(qty - tile.Quantity) > StockTolerance.Exact)
                PosLogger.Log($"STOCK: остаток товара {productId} из ответа ленты применён после снятия защиты (без запроса): {tile.Quantity:0.###} → {qty:0.###}" + (unsent > 0 ? $" (сервер {r.Server:0.###} минус неотправленные чеки {unsent:0.###})." : "."), "STOCK");
            UiDispatcherHolder.Post(() => ApplyQuantityCore(tile, qty, tile.MustWeigh));
            CatalogCacheService.PersistProductStock(productId, qty, tile.MustWeigh);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"STOCK: запомненный остаток товара {productId} не применён ({ex.GetType().Name}) — перечитаем.", "STOCK");
            return false;
        }
    }

    internal static void ResetRememberedForTests()
    {
        RememberedStock.Clear();
        LastCardReread.Clear(); // 2026-12-25
        RereadQueue.Clear();
        RereadHttpCountForTests = 0;
    }

    /// <summary>Поставить товар в очередь перечитывания остатка через <paramref name="delay"/> (если он уже в очереди — срок не сдвигается).</summary>
    public static void ScheduleStockReread(string productId, TimeSpan delay)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return;
        var now = Environment.TickCount64;
        RereadQueue.AddOrUpdate(productId.Trim(), (now + (long)delay.TotalMilliseconds, now), (_, old) => (old.Due, now)); // 2026-11-12 (Л-6): срок не сдвигается, возраст считается с последнего запроса
        lock (RereadLoopGate)
        {
            if (_rereadLoopRunning)
                return;
            _rereadLoopRunning = true;
        }
        Task.Run(RereadLoopAsync).FireAndForget("остатки: перечитывание"); // 2026-12-17
    }

    /// <summary>Товары чека (JSON корзины) — в очередь перечитывания (после решения по чеку: «Отклонить», досылка).</summary>
    public static void ScheduleStockRereadForCart(string cartJson, TimeSpan delay)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(cartJson) ? "{}" : cartJson);
            foreach (var line in CartDisplayHelper.EnumerateItems(doc.RootElement))
                if (CartDisplayHelper.TryProductId(line) is { Length: > 0 } id)
                    ScheduleStockReread(id, delay);
        }
        catch (JsonException)
        {
            // чек с битым JSON — перечитывать нечего
        }
    }

    private static async Task RereadLoopAsync()
    {
        try
        {
            while (!RereadQueue.IsEmpty)
            {
                await Task.Delay(RereadTick).ConfigureAwait(false);
                var now = Environment.TickCount64;
                var due = RereadQueue.Where(kv => kv.Value.Due <= now).Select(kv => kv.Key).ToList();
                if (due.Count == 0)
                    continue;

                var batch = new List<string>(); // 2026-12-24 (ответ бэкенда к №19): при products_list_ids — одним запросом products/list/?ids=, а не по одной карточке
                var canBatch = Api.ServerCapabilities.Has(Api.ServerCapabilities.ProductsListIds) && PosApp.CatalogApi is Api.ICatalogFeedApi;
                foreach (var id in due)
                {
                    if (!RereadQueue.TryGetValue(id, out var entry))
                        continue;
                    // 2026-11-12 (Л-6, аудит Fable): пока приход товара ждёт в очереди (защита «приход в пути»), запись не стареет — иначе после 30 минут ожидания перечитывание
                    // снималось, и чужие продажи за это время так и не подтягивались. Возраст отсчитывается заново с момента снятия защиты.
                    if (IsReceiptHeld(id))
                    {
                        RereadQueue[id] = (now + (long)RereadRetryDelay.TotalMilliseconds, now);
                        continue;
                    }
                    if (now - entry.Since > (long)RereadMaxAge.TotalMilliseconds)
                    {
                        RereadQueue.TryRemove(id, out _);
                        continue;
                    }
                    if (FeedStockGuard.IsHeldByLocalActivity(id))
                    {
                        RereadQueue[id] = (now + (long)RereadRetryDelay.TotalMilliseconds, entry.Since); // защита ещё действует — позже
                        continue;
                    }
                    RereadQueue.TryRemove(id, out _);
                    // 2026-12-23 (вопрос бэкенда №19, нагрузка): сначала — остаток, запомненный из ответа ленты/сверки (без запроса), если с тех пор здесь ничего не менялось;
                    // иначе карточка по одной через общий ограничитель массовых запросов (ApiThrottle: пауза между запросами и уважение 429), а не залпом.
                    if (TryApplyRememberedStock(id))
                        continue;
                    // 2026-12-25 (бэкенд, журнал 23.12): карточку этого товара спрашивали меньше 5 минут назад — откладываем, а не спрашиваем снова.
                    if (DeferCardReread(id, now, out var dueAt))
                    {
                        RereadQueue[id] = (dueAt, entry.Since);
                        continue;
                    }
                    if (canBatch && Guid.TryParse(id, out _))
                    {
                        batch.Add(id);
                        continue;
                    }
                    await Api.ApiThrottle.RunBulkAsync(() => RefreshStockFromServerAsync(id)).ConfigureAwait(false);
                    Interlocked.Increment(ref RereadHttpCountForTests);
                }
                if (batch.Count > 0)
                    await RefreshStockBatchAsync(batch).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"STOCK: перечитывание остатков остановлено ({ex.GetType().Name}: {ex.Message}).", "STOCK");
        }
        finally
        {
            lock (RereadLoopGate)
                _rereadLoopRunning = false;
            if (!RereadQueue.IsEmpty)
                ScheduleStockReread(RereadQueue.Keys.First(), TimeSpan.FromSeconds(5));
        }
    }

    /// <summary>Остаток товара с сервера — на плитку и в базу (без вычитания), безопасно по отношению к локальным операциям (контрольное ревью):
    /// (1) запрос стартует с отметкой времени; (2) после ответа — если за время запроса остаток товара менялся здесь (продажа/правка), ответ мог быть построен
    /// до неё: не пишем, повтор позже; то же при недавней операции (окно защиты) и продаже соседней кассы по LAN; (3) если у товара есть неотправленные чеки
    /// (очередь, свежие «Ошибка отправки»), сервер о них не знает — пишем серверный остаток минус эти количества. true — записано.</summary>
    private static async Task<bool> RefreshStockFromServerAsync(string productId)
    {
        try
        {
            var startedUtc = DateTime.UtcNow;
            var detail = await PosApp.CatalogApi.ProductsDetailAsync(productId, CancellationToken.None).ConfigureAwait(false);
            MarkCardReread(productId, Environment.TickCount64); // 2026-12-26: сервер ответил — отметка «спросили»
            if (detail is not { } el)
                return false;
            return ApplyRereadStock(productId, el, startedUtc);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"STOCK: остаток товара {productId} не перечитан ({ex.GetType().Name}: {ex.Message}).", "STOCK");
            return false;
        }
    }

    /// <summary>2026-12-24 (ответ бэкенда к №19, признак products_list_ids): перечитывание остатков пачкой — products/list/?ids= (до 100 за запрос) вместо products/{id}/ по одной.
    /// Товара нет в ответе — он удалён/в архиве (как 404 карточки): ничего не пишем. Пачка не прочиталась (null) — по одной, как раньше.</summary>
    internal static async Task RefreshStockBatchAsync(IReadOnlyList<string> ids, Api.ICatalogFeedApi? feedOverride = null)
    {
        List<JsonElement>? cards = null;
        var startedUtc = DateTime.UtcNow;
        try
        {
            if ((feedOverride ?? PosApp.CatalogApi as Api.ICatalogFeedApi) is { } feed) // feedOverride — только для проверок
                cards = await Api.ApiThrottle.RunBulkAsync(() => feed.ProductsByIdsAsync(ids, CancellationToken.None)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"STOCK: остатки пачкой не перечитаны ({ex.GetType().Name}: {ex.Message}) — по одной.", "STOCK");
        }
        if (cards is null)
        {
            foreach (var id in ids)
            {
                await Api.ApiThrottle.RunBulkAsync(() => RefreshStockFromServerAsync(id)).ConfigureAwait(false);
                Interlocked.Increment(ref RereadHttpCountForTests);
            }
            return;
        }
        Interlocked.Add(ref RereadHttpCountForTests, (ids.Count + Api.CatalogApiService.ProductsByIdsMax - 1) / Api.CatalogApiService.ProductsByIdsMax);
        var answeredAt = Environment.TickCount64;
        foreach (var askedId in ids)
            MarkCardReread(askedId, answeredAt); // 2026-12-26: пачка прочитана — отметка «спросили» у всех товаров пачки
        foreach (var card in cards)
        {
            if (ProductCatalogMapper.TryId(card) is not { Length: > 0 } id)
                continue;
            try { ApplyRereadStock(id, card, startedUtc); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"STOCK: остаток товара {id} не перечитан ({ex.GetType().Name}: {ex.Message}).", "STOCK");
            }
        }
    }

    /// <summary>Свежая карточка сервера — на плитку и в базу с теми же защитами, что и в <see cref="RefreshStockFromServerAsync"/>. true — записано.</summary>
    private static bool ApplyRereadStock(string productId, JsonElement el, DateTime startedUtc)
    {
        try
        {
            var tile = CatalogCacheService.FindProductById(productId); // 2026-11-06 (шаг 17)
            if (tile is null)
                return false;
            if (TouchedSince(productId, startedUtc) || FeedStockGuard.IsHeldByLocalActivity(productId))
            {
                PosLogger.Log($"STOCK: остаток товара {productId} менялся здесь во время запроса — серверное значение не записано, повтор позже.", "STOCK");
                ScheduleStockReread(productId, FeedStockGuard.LocalTouchWindow + TimeSpan.FromSeconds(5));
                return false;
            }
            var server = ResolveStockQuantity(el, tile.MustWeigh);
            var unsent = FeedStockGuard.UnsentQuantity(productId);
            var qty = WithUnsent(server, unsent); // 2026-12-23 (аудит №7, Д-4)
            if (Math.Abs(qty - tile.Quantity) > StockTolerance.Exact)
                PosLogger.Log($"STOCK: перечитан остаток товара {productId}: {tile.Quantity:0.###} → {qty:0.###}" + (unsent > 0 ? $" (сервер {server:0.###} минус неотправленные чеки {unsent:0.###})." : "."), "STOCK");
            UiDispatcherHolder.Post(() => ApplyQuantityCore(tile, qty, tile.MustWeigh));
            CatalogCacheService.PersistProductStock(productId, qty, tile.MustWeigh);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"STOCK: остаток товара {productId} не перечитан ({ex.GetType().Name}: {ex.Message}).", "STOCK");
            return false;
        }
    }

    /// <summary>2026-11-01 (расследование «остаток не меняется», П-5): «оплата уже прошла на сервере (ответ потерялся)» — локально остаток НЕ вычитаем
    /// (лента могла уже принести серверный, было бы двойное списание); в фоне читаем остаток проданных товаров с сервера и кладём его на плитки и в базу.
    /// Ошибки не мешают завершению чека.</summary>
    public static void ResyncCartStockFromServerInBackground(string cartJson)
    {
        if (string.IsNullOrWhiteSpace(cartJson))
            return;
        Task.Run(async () =>
        {
            try
            {
                using var doc = JsonDocument.Parse(cartJson);
                var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in CartDisplayHelper.EnumerateItems(doc.RootElement))
                {
                    var productId = CartDisplayHelper.TryProductId(line);
                    if (string.IsNullOrEmpty(productId) || !done.Add(productId))
                        continue;
                    await RefreshStockFromServerAsync(productId).ConfigureAwait(false); // контрольное ревью: с проверкой локальных операций и неотправленных чеков
                }
                ProductVariantCache.ApplySale(doc.RootElement);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"STOCK: остаток после «оплата уже прошла на сервере» не прочитан ({ex.GetType().Name}: {ex.Message}).", "STOCK");
            }
        }).FireAndForget("остатки: фоновая задача"); // 2026-12-17: ошибка фона — в журнал
    }

    /// <param name="alreadyDecremented">2026-10-04: остаток уже уменьшен ApplySoldItemsDecrement — здесь только
    /// сверка с сервером (значения — ожидаемый остаток после продажи).</param>
    public static async Task RefreshSoldItemsStockAsync(JsonElement cart, CancellationToken ct = default,
        IReadOnlyDictionary<string, double>? alreadyDecremented = null)
    {
        var verified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in CartDisplayHelper.EnumerateItems(cart))
        {
            var productId = CartDisplayHelper.TryProductId(line);
            if (string.IsNullOrEmpty(productId))
                continue;

            // 2026-09-13: конвертация в единицы остатка каталога (см. CartDisplayHelper.
            // LineQuantityInStockUnits) — раньше здесь бралось сырое количество ШТУК строки и
            // напрямую вычиталось из остатка в УПАКОВКАХ для поштучной продажи из упаковки.
            var tile = CatalogCacheService.FindProductById(productId); // 2026-11-06 (шаг 17)
            double? expectedMax;
            if (alreadyDecremented is not null)
            {
                // Одна сверка на товар, даже если он в чеке несколькими строками.
                if (!verified.Add(productId))
                    continue;
                expectedMax = alreadyDecremented.TryGetValue(productId, out var known) ? known : null;
            }
            else
            {
                var soldQty = CartDisplayHelper.LineQuantityInStockUnits(line, tile);
                if (ProductSaleUnits.LineKey(line) is null)
                    soldQty = RoundStockLikeServer(soldQty); // 2026-12-21: до 3 знаков, как на сервере (единица продажи — как раньше)
                // Captured before DecrementLocalStock (whose UI-side effect is posted, not
                // synchronous) so it reflects the real pre-sale quantity, not a racy read.
                expectedMax = FindExpectedPostSaleQuantity(productId, soldQty);
                DecrementLocalStock(productId, soldQty);
            }

            try
            {
                var detail = await PosApp.CatalogApi.ProductsDetailAsync(productId, ct).ConfigureAwait(false);
                if (detail is not { } el)
                    continue;

                // 2026-09-16, живой баг ("штучные превращаются в весовые и наоборот") — раньше
                // здесь классификация товара (весовой/штучный) пересчитывалась заново из ответа
                // /products/detail и применялась к плитке (CatalogProductClassifier.ApplyWeightFlags,
                // теперь удалён как неиспользуемый). Эта функция
                // должна только обновлять ОСТАТОК после продажи — а классификация уже верно
                // выставлена полной синхронизацией каталога. Если detail-ответ по какой-то
                // причине не содержит те же поля unit/is_weight, что и каталог (на сайте эта
                // проблема не воспроизводилась — там классификация не пересчитывается на лету),
                // товар молча переклассифицировался. Берём mustWeigh с уже загруженной плитки
                // (tile), а не заново из detail — она не трогается этим путём.
                var mustWeigh = tile?.MustWeigh ?? CartDisplayHelper.ProductMustWeigh(el);
                var qty = ResolveStockQuantity(el, mustWeigh);

                // The server sometimes still returns the pre-sale (higher) quantity here —
                // stock decrement can be processed asynchronously with a short delay. Applying
                // that stale reading would silently undo the correct optimistic decrement above,
                // which is exactly what was happening: sales succeeded but the displayed stock
                // never dropped. Skip the overwrite when the server hasn't caught up yet.
                if (expectedMax is { } max && qty > max + StockTolerance.Thousandth) // 2026-12-21: остаток с 3 знаками — разница меньше половины тысячной не «устаревший ответ»
                {
                    PosLogger.Log(
                        $"RefreshSoldItemsStock: stale server qty for {productId} ({qty} > expected {max}) — keeping optimistic value",
                        "STOCK");
                    continue;
                }

                foreach (var vm in CatalogCacheService.Products)
                {
                    if (!string.Equals(vm.Id, productId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    UiDispatcherHolder.Post(() => ApplyQuantityCore(vm, qty, vm.MustWeigh));
                    CatalogCacheService.PersistProductStock(productId, qty, mustWeigh);
                    break;
                }
            }
            catch (Exception ex)
            {
                PosLogger.Log($"RefreshSoldItemsStock failed for {productId}: {ex}", "STOCK");
            }
        }

        // Финальный проход по vm.Quantity убран намеренно: остаток уже персистится
        // синхронно в DecrementLocalStock (списание) и по детали товара из API.
        // Перечитывание VM после факта могло затереть корректное значение старым,
        // т.к. плитки обновляются отложенным UiDispatcherHolder.Post.
    }

    private static double? FindExpectedPostSaleQuantity(string productId, double soldQty)
    {
        foreach (var vm in CatalogCacheService.Products)
        {
            if (string.Equals(vm.Id, productId, StringComparison.OrdinalIgnoreCase))
                return AfterSale(vm.Quantity, soldQty, vm.IsService); // 2026-11-22: как в DecrementLocalStock
        }

        return null;
    }

    private static double? TryResolveFromStocksArray(JsonElement product, bool mustWeigh,
        IReadOnlyDictionary<string, JsonElement>? props = null)
    {
        foreach (var arrayName in new[] { "stocks", "stock_items", "warehouses", "balances" })
        {
            if (!JsonProps.TryGet(product, props, arrayName, out var arr) || arr.ValueKind != JsonValueKind.Array)
                continue;

            var cashboxId = (PosApp.PosCashboxId ?? "").Trim();
            double? matched = null;
            double sum = 0;
            var any = false;

            foreach (var row in arr.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object)
                    continue;

                var qty = ResolveStockRowQuantity(row, mustWeigh);
                if (qty is null)
                    continue;

                any = true;
                sum += qty.Value;

                if (cashboxId.Length > 0 && StockRowMatchesCashbox(row, cashboxId))
                    matched = qty.Value;
            }

            if (!any)
                continue;

            if (matched is not null)
                return matched.Value;

            // Нет привязки к кассе — суммируем остатки по всем складам/точкам.
            return sum;
        }

        return null;
    }

    private static bool StockRowMatchesCashbox(JsonElement row, string cashboxId)
    {
        foreach (var key in new[] { "cashbox_id", "cashbox", "pos_cashbox_id", "warehouse_id", "store_id" })
        {
            if (!row.TryGetProperty(key, out var idEl))
                continue;

            var id = idEl.ValueKind switch
            {
                JsonValueKind.String => idEl.GetString()?.Trim() ?? "",
                JsonValueKind.Number => idEl.GetRawText(),
                _ => "",
            };

            if (string.Equals(id, cashboxId, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static double? ResolveStockRowQuantity(JsonElement row, bool mustWeigh)
    {
        if (mustWeigh && TryReadDouble(row, "stock_weight") is { } sw)
            return sw;

        foreach (var key in new[] { "stock_quantity", "quantity", "qty", "amount", "balance", "remains" })
        {
            if (TryReadDouble(row, key) is { } q)
                return q;
        }

        return null;
    }

    private static Dictionary<string, double> BuildQuantityMap(IEnumerable<JsonElement> items)
    {
        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var el in items)
        {
            if (!el.TryGetProperty("id", out var idEl)
                && !el.TryGetProperty("product_id", out idEl)
                && !el.TryGetProperty("product", out idEl))
                continue;

            // product: { id: ... }
            if (idEl.ValueKind == JsonValueKind.Object && idEl.TryGetProperty("id", out var nestedId))
                idEl = nestedId;

            var id = idEl.ValueKind switch
            {
                JsonValueKind.Number => idEl.GetRawText(),
                JsonValueKind.String => idEl.GetString() ?? "",
                _ => "",
            };
            if (string.IsNullOrEmpty(id))
                continue;

            var mustWeigh = CartDisplayHelper.ProductMustWeigh(el);
            map[id] = ResolveStockQuantity(el, mustWeigh);
        }

        return map;
    }

    private static double? TryReadDouble(JsonElement obj, string prop, IReadOnlyDictionary<string, JsonElement>? props = null)
    {
        if (!JsonProps.TryGet(obj, props, prop, out var v))
            return null;

        return v.ValueKind switch
        {
            JsonValueKind.Number => v.TryGetDouble(out var d) ? d : null,
            JsonValueKind.String => double.TryParse(
                v.GetString()?.Replace(',', '.'),
                NumberStyles.Any,
                CultureInfo.InvariantCulture,
                out var x)
                ? x
                : null,
            _ => null,
        };
    }
}
