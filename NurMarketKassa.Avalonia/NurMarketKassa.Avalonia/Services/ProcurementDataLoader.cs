using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>
/// 2026-12-19 (ТЗ «ИИ-закупщик», исполнитель C, п. 6 «Оптимизация»): собирает данные для окна «ИИ-закупщик» и считает план. Источники — каталог кассы (остатки, цены, минимум), продажи этого ПК
/// (SoldLineItemsStore, 70 дней; 13+ месяцев — только если история есть, для сезонности), приходы поставщиков (книга цен SupplierPriceBook догружает только новые), список поставщиков сервера
/// и «последний поставщик товара» (products/last-suppliers/ пачками по 150, не больше 4 запросов сразу — как в «Заказе по минимуму»). Расчёт идёт в фоне, а не на потоке интерфейса.
/// Готовый снимок кешируется на 10 минут (повторное открытие окна — 0 запросов); кнопка «Собрать заказы» пересчитывает заново. Ничего не отправляется и не меняется.
/// </summary>
public static class ProcurementDataLoader
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);
    private const int ReceiptPages = 10;
    private const int ReceiptPageSize = 100;

    private static readonly object Gate = new();
    private static (DateTime At, string Company, ProcurementSnapshot Snapshot)? _cache;

    public static void Invalidate()
    {
        lock (Gate)
            _cache = null;
    }

    public static async Task<ProcurementSnapshot> LoadAsync(bool force, CancellationToken ct)
    {
        var company = PurchasesStore.CurrentCompany;
        lock (Gate)
            if (!force && _cache is { } c && c.Company == company && DateTime.Now - c.At < CacheFor)
                return c.Snapshot;
        var snapshot = await BuildAsync(ct).ConfigureAwait(true);
        lock (Gate)
            _cache = (DateTime.Now, company, snapshot);
        return snapshot;
    }

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static async Task<ProcurementSnapshot> BuildAsync(CancellationToken ct)
    {
        var now = DateTime.Now;
        var settings = ProcurementSettingsStore.Load();
        var shop = ShopAutomationSettings.Current;
        var notes = new List<string>();
        var tiles = CatalogCacheService.Products.Where(t => !t.IsService && !string.IsNullOrWhiteSpace(t.Id)).ToList(); // снимок на потоке интерфейса, пока список не изменили
        if (tiles.Count == 0)
            notes.Add(T("Каталог товаров пока не загружен — план появится, когда он загрузится.", "Товарлардын каталогу али жүктөлгөн жок — ал жүктөлгөндө план пайда болот.",
                "The product catalog is not loaded yet — the plan appears when it loads.", "Ürün kataloğu henüz yüklenmedi — yüklenince plan görünür.", "Mahsulotlar katalogi hali yuklanmagan — yuklangach reja paydo bo'ladi."));

        // 1. поставщики сервера
        SupplierApiService? svc = null;
        var suppliers = new List<SupplierInfo>();
        try
        {
            svc = new SupplierApiService(App.GetRequiredService<NurMarketApiClient>());
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            suppliers = await svc.ListAsync(cts.Token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ct.ThrowIfCancellationRequested();
            PosLogger.Log($"ИИ-закупщик: список поставщиков не получен ({ex.GetType().Name}).", "WARNING");
            notes.Add(T("Список поставщиков не получен — берём только то, что уже известно кассе.", "Жеткирүүчүлөрдүн тизмеси алынган жок — кассага белгилүү маалымат гана колдонулат.",
                "The supplier list was not received — only what the till already knows is used.", "Tedarikçi listesi alınamadı — yalnızca kasanın bildikleri kullanılır.", "Yetkazib beruvchilar ro'yxati olinmadi — faqat kassaga ma'lum narsa ishlatiladi."));
        }

        // 2. книга цен: догружаем только новые приходы
        var book = SupplierPriceBook.Open();
        if (svc is not null)
            await RefreshBookAsync(svc, book, now, notes, ct).ConfigureAwait(true);

        // 3. продажи этого ПК
        var sold = new List<PlannerSale>();
        DateTime? historyStart = null;
        Dictionary<string, string>? classes = null;
        var salesOk = true;
        try
        {
            historyStart = await Task.Run(SoldLineItemsStore.GetEarliestDate, ct).ConfigureAwait(true);
            var seasonal = historyStart is { } h && h <= now.Date.AddDays(-ProcurementPlanner.SeasonHistoryDays).ToUniversalTime();
            var since = now.Date.AddDays(seasonal ? -(ProcurementPlanner.SeasonHistoryDays + 30) : -70).ToUniversalTime();
            var rows = await Task.Run(() => SoldLineItemsStore.LoadSince(since), ct).ConfigureAwait(true);
            sold = rows.Select(r => new PlannerSale(r.ProductId, r.Quantity, r.SoldAt)).ToList();
            classes = await Task.Run(() => AbcXyz.Compute(SoldLineItemsStore.LoadWithPriceSince(now.Date.AddDays(-83).ToUniversalTime())
                    .Select(l => (l.ProductId, l.ProductName, l.Quantity, l.Quantity * l.UnitPrice, l.SoldAt.ToLocalTime())), now.Date)
                .Items.Where(i => i.Xyz is not null).ToDictionary(i => i.Key, i => i.Cell, StringComparer.OrdinalIgnoreCase), ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            salesOk = false;
            PosLogger.Log($"ИИ-закупщик: история продаж не прочитана ({ex.Message}).", "WARNING");
            notes.Add(T("История продаж на этом компьютере недоступна — по товарам без продаж заказ считается только до минимального остатка.", "Бул компьютерде сатуу тарыхы жеткиликсиз — сатуусу жок товарлар боюнча заказ минималдуу калдыкка чейин гана эсептелет.",
                "Sales history on this computer is unavailable — items without sales are ordered only up to the minimum stock.", "Bu bilgisayarda satış geçmişi yok — satışsız ürünler yalnızca asgari stoğa kadar sipariş edilir.", "Bu kompyuterda sotuv tarixi mavjud emas — sotuvsiz mahsulotlar faqat minimal qoldiqqacha buyurtma qilinadi."));
        }
        if (salesOk && historyStart is { } start && start > now.AddDays(-settings.PeriodDays).ToUniversalTime())
            notes.Add(T($"Продажи на этом компьютере — с {start.ToLocalTime():dd.MM.yyyy}: средняя в день считается по этим дням.", $"Бул компьютердеги сатуулар — {start.ToLocalTime():dd.MM.yyyy} баштап: күнүнө орточо ушул күндөр боюнча.",
                $"Sales on this computer since {start.ToLocalTime():dd.MM.yyyy}: the daily average uses these days.", $"Bu bilgisayardaki satışlar {start.ToLocalTime():dd.MM.yyyy} tarihinden: günlük ortalama bu günlere göre.", $"Bu kompyuterdagi sotuvlar {start.ToLocalTime():dd.MM.yyyy} dan: kunlik o'rtacha shu kunlar bo'yicha."));

        // 4. кому какие товары: из карточки (ClientName), иначе последний поставщик по приходам
        var soldIds = sold.Select(s => s.ProductId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = tiles.Where(t => soldIds.Contains(t.Id) || (t.MinQuantity ?? 0) > 0).ToList();
        var byName = new Dictionary<string, SupplierInfo>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var s in suppliers.Where(s => s.Name.Trim().Length > 0))
            byName.TryAdd(s.Name.Trim(), s);
        var supplierOf = new Dictionary<string, SupplierInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in candidates)
            if ((t.ClientName ?? "").Trim() is { Length: > 0 } cn && byName.TryGetValue(cn, out var found))
                supplierOf[t.Id] = found;
        var unknown = candidates.Where(t => !supplierOf.ContainsKey(t.Id)).Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (svc is not null && suppliers.Count > 0 && unknown.Count > 0)
            foreach (var (product, supplier) in await MinStockOrderDialog.SupplierByProductAsync(svc, suppliers, unknown).ConfigureAwait(true))
                supplierOf.TryAdd(product, supplier);
        var withoutSupplier = candidates.Count(t => !supplierOf.ContainsKey(t.Id));
        if (withoutSupplier > 0)
            notes.Add(T($"Товаров без поставщика: {withoutSupplier} — в заказ они не вошли (укажите поставщика в карточке товара).", $"Жеткирүүчүсү жок товарлар: {withoutSupplier} — заказга кирген жок (товардын карточкасында жеткирүүчүнү көрсөтүңүз).",
                $"Products without a supplier: {withoutSupplier} — not included (set the supplier in the product card).", $"Tedarikçisiz ürün: {withoutSupplier} — siparişe dahil edilmedi (ürün kartında tedarikçi belirtin).", $"Yetkazib beruvchisiz mahsulotlar: {withoutSupplier} — buyurtmaga kiritilmadi (mahsulot kartasida yetkazib beruvchini belgilang)."));

        // 5. расчёт — в фоне
        var rules = PlannerV2Math.RulesFrom(shop);
        var ids = candidates.Where(t => supplierOf.ContainsKey(t.Id)).Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plannerSales = sold.Where(s => ids.Contains(s.ProductId)).ToList();
        var plannerReceipts = book.ReceiptsBetween(now.Date.AddDays(-60), now).Where(p => ids.Contains(p.ProductId) && p.Qty > 0)
            .Select(p => new PlannerReceipt(p.ProductId, p.Qty, p.At.ToUniversalTime())).ToList();
        var inTransit = ProcurementPlanner.InTransitNow();
        var allSuppliers = suppliers.Select(s => ProcurementPlanner.SupplierOf(s.Id, s.Name, s.Phone, shop, settings)).ToList();
        var inputs = new List<ProcurementSupplierInput>();
        foreach (var group in candidates.Where(t => supplierOf.ContainsKey(t.Id)).GroupBy(t => supplierOf[t.Id].Id, StringComparer.OrdinalIgnoreCase))
        {
            var info = supplierOf[group.First().Id];
            var supplier = allSuppliers.FirstOrDefault(s => string.Equals(s.Id, info.Id, StringComparison.OrdinalIgnoreCase)) ?? ProcurementPlanner.SupplierOf(info.Id, info.Name, info.Phone, shop, settings);
            var products = group.Select(t => new ProcurementProduct(t.Id, t.Title, string.IsNullOrWhiteSpace(t.Unit) ? "шт" : t.Unit!, t.IsWeighted, t.Quantity,
                t.PurchasePrice > 0 ? t.PurchasePrice : book.LastReceipt(t.Id, supplier.Id)?.Price ?? 0, 0, t.Category, t.MinQuantity ?? 0, false,
                rules.TryGetValue(t.Id, out var rule) ? rule : null, classes is not null && classes.TryGetValue(t.Id, out var cell) ? cell : null,
                ProcurementPlanner.ShelfLifeOf(settings, t.Id, t.Category), null)).ToList();
            inputs.Add(new ProcurementSupplierInput(supplier, products));
        }
        var ctx = new ProcurementContext(now, plannerSales, plannerReceipts, inTransit, settings, historyStart);
        var plans = await Task.Run(() => ProcurementPlanner.Plan(ctx, inputs), ct).ConfigureAwait(true);

        // 6. подорожания и наценка (цену продажи не меняем — только совет)
        var rises30 = PurchasePriceWatch.RisesBetween(book, now.Date.AddDays(-30), now, settings);
        var rises90 = PurchasePriceWatch.RisesBetween(book, now.Date.AddDays(-90), now, settings);
        var markups = new Dictionary<string, MarkupAdvice>(StringComparer.OrdinalIgnoreCase);
        var receiving = ReceivingMarkupSettingsStore.Current;
        foreach (var rise in rises30)
            if (tiles.FirstOrDefault(t => string.Equals(t.Id, rise.ProductId, StringComparison.OrdinalIgnoreCase)) is { } tile
                && PurchasePriceWatch.Markup(rise.After, tile.PriceValue, PurchasePriceWatch.TargetMarkup(tile.Category, shop, receiving), shop.PriceNiceStep) is { } advice)
                markups[rise.ProductId] = advice;
        PosLogger.Log($"ИИ-закупщик: поставщиков в плане {plans.Count(p => p.Lines.Count > 0)}, товаров {candidates.Count}, подорожаний за 30 дн. {rises30.Count}.", "INFO");
        return new ProcurementSnapshot(now, plans, settings, book, rises30, rises90, markups, notes, candidates.Count, allSuppliers);
    }

    /// <summary>Книга цен: догрузить только новые приходы (со дня последнего учтённого, а в первый раз — за 180 дней), не больше 10 страниц по 100. Сеть не ответила — остаётся то, что в книге.</summary>
    private static async Task RefreshBookAsync(SupplierApiService svc, SupplierPriceBook book, DateTime now, List<string> notes, CancellationToken ct)
    {
        try
        {
            var from = book.LastReceiptAt is { } last ? last.Date.AddDays(-1) : now.Date.AddDays(-SupplierPriceBook.KeepDays);
            var added = 0;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(40));
            for (var page = 1; page <= ReceiptPages; page++)
            {
                var (receipts, _, _, hasNext) = await svc.GetReceiptsPageAsync(page, ReceiptPageSize, null, from, null, cts.Token).ConfigureAwait(true);
                added += book.AddReceipts(receipts, now);
                if (!hasNext)
                    break;
            }
            book.Prune(now);
            if (added > 0)
                await Task.Run(book.Save, ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ct.ThrowIfCancellationRequested();
            PosLogger.Log($"ИИ-закупщик: приходы для книги цен не догружены ({ex.GetType().Name}).", "WARNING");
            notes.Add(T("Приходы поставщиков не догрузились — цены и подорожания по тому, что уже накоплено.", "Жеткирүүчүлөрдүн кирешелери жүктөлгөн жок — баалар жана кымбаттоолор топтолгон маалымат боюнча.",
                "Supplier receipts were not loaded — prices and rises use what has been accumulated.", "Tedarikçi girişleri yüklenemedi — fiyatlar ve zamlar birikmiş verilere göre.", "Yetkazib beruvchilar kirimlari yuklanmadi — narxlar va qimmatlashlar to'plangan ma'lumot bo'yicha."));
        }
    }
}
