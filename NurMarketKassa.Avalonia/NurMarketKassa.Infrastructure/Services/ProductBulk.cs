using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-12-04 (1.18.2, задача 5 «массовые действия над товарами склада»): цена, категория и архив сразу у отмеченных товаров, выгрузка товаров в Excel.
/// Отдельного массового запроса у сервера нет — товары идут по одному обычными запросами (PATCH products/{id}/, POST products/{id}/archive/), без связи не выполняется.
/// Цена перед записью перечитывается: если на сервере она уже не та, что показана в окне (изменили на сайте, другой кассе или повторный запуск после обрыва), товар пропускается —
/// «+10 %» не применится дважды. В архив идут только товары с нулевым остатком (остаток сначала списывается актом); удаления здесь нет.</summary>
public static class ProductBulk
{
    /// <summary>Не больше стольких товаров за один раз (по запросу на товар — сервер иначе отвечает «слишком часто»).</summary>
    public const int MaxProducts = 300;

    public enum PriceMode
    {
        /// <summary>Изменить цену на процент (отрицательный — снизить).</summary>
        Percent,
        /// <summary>Изменить цену на сумму.</summary>
        Amount,
        /// <summary>Закупка плюс наценка в процентах.</summary>
        Markup,
        /// <summary>Одна цена всем.</summary>
        Same,
    }

    /// <param name="Step">Округление: 0 — до копеек, иначе кратно этому числу сомов (1, 5, 10).</param>
    public sealed record PriceRule(PriceMode Mode, double Value, double Step);

    public enum Skip { None, NoPrice, NoPurchase, NotPositive, Unchanged, TooBig }

    public sealed record PriceRow(CatalogProductTileVm Product, double OldPrice, double NewPrice, Skip Skip, bool BelowPurchase);

    /// <summary>Итог: id изменённых, что пропущено и почему, и почему остановились (null — прошли весь список).</summary>
    public sealed record Report(IReadOnlyList<string> DoneIds, IReadOnlyList<(string Title, string Why)> Skipped, string? StoppedWhy);

    /// <summary>Обновить в кассе изменённые товары (в тестах подменяется).</summary>
    public static Action<IReadOnlyList<string>> Refresh { get; set; } = DefaultRefresh;

    /// <summary>Пауза перед повтором после «слишком часто» (в тестах — без паузы).</summary>
    public static TimeSpan RetryPause { get; set; } = TimeSpan.FromSeconds(3);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static string Money(double v) => v.ToString("0.###", Ru);

    public static PriceRow Plan(CatalogProductTileVm product, PriceRule rule)
    {
        var old = product.PriceValue;
        var purchase = product.PurchasePrice;
        PriceRow Skipped(Skip why) => new(product, old, old, why, false);

        double value;
        switch (rule.Mode)
        {
            case PriceMode.Percent:
            case PriceMode.Amount:
                if (old <= 0)
                    return Skipped(Skip.NoPrice);
                value = rule.Mode == PriceMode.Percent ? old * (1 + rule.Value / 100) : old + rule.Value;
                break;
            case PriceMode.Markup:
                if (purchase <= 0)
                    return Skipped(Skip.NoPurchase);
                value = purchase * (1 + rule.Value / 100);
                break;
            default:
                value = rule.Value;
                break;
        }

        // «Одну цену всем» не округляем — берём ровно то, что ввели.
        value = rule.Step > 0 && rule.Mode != PriceMode.Same
            ? Math.Round(Math.Round(value / rule.Step, 6), MidpointRounding.AwayFromZero) * rule.Step
            : Math.Round(value, 2, MidpointRounding.AwayFromZero);
        if (value <= 0)
            return Skipped(Skip.NotPositive);
        if (ServerPriceLimits.SaleExceeds(value))
            return Skipped(Skip.TooBig);
        if (Math.Abs(value - old) < 0.0005)
            return Skipped(Skip.Unchanged);
        return new PriceRow(product, old, value, Skip.None, purchase > 0 && value < purchase - 0.0005);
    }

    public static string SkipText(Skip skip) => skip switch
    {
        Skip.NoPrice => T("нет цены", "баасы жок", "no price", "fiyat yok", "narx yo'q"),
        Skip.NoPurchase => T("нет закупки", "сатып алуу баасы жок", "no cost price", "alış fiyatı yok", "xarid narxi yo'q"),
        Skip.NotPositive => T("цена стала бы 0 или меньше", "баа 0 же андан аз болуп калмак", "price would be 0 or less", "fiyat 0 veya altı olurdu", "narx 0 yoki undan kam bo'lardi"),
        Skip.TooBig => ServerPriceLimits.SaleTooBigText,
        Skip.Unchanged => T("не меняется", "өзгөрбөйт", "no change", "değişmiyor", "o'zgarmaydi"),
        _ => "",
    };

    public static Task<Report> SetPricesAsync(ICatalogApiService api, IReadOnlyList<PriceRow> rows, string? actor, IProgress<int>? progress = null, CancellationToken ct = default) =>
        RunAsync(rows.Where(r => r.Skip == Skip.None).ToList(), r => r.Product, async (row, token) =>
        {
            var id = row.Product.Id;
            if (await api.ProductsDetailAsync(id, token).ConfigureAwait(false) is not { ValueKind: JsonValueKind.Object } card || Number(card, "price") is not { } current)
                return T("карточка не получена с сервера", "карточка серверден алынган жок", "the card was not received from the server", "kart sunucudan alınamadı", "karta serverdan olinmadi");
            if (Math.Abs(current - row.OldPrice) > 0.005)
                return T($"цена на сервере уже {Money(current)} — не меняли", $"серверде баа буга чейин эле {Money(current)} — өзгөртүлгөн жок", $"the server price is already {Money(current)} — left as is",
                    $"sunucudaki fiyat zaten {Money(current)} — değiştirilmedi", $"serverdagi narx allaqachon {Money(current)} — o'zgartirilmadi");
            var fields = new Dictionary<string, object?> { ["price"] = row.NewPrice.ToString("0.###", CultureInfo.InvariantCulture) };
            // как массовая загрузка карточек: вместе с ценой — наценка, чтобы в карточке они не расходились
            if (Number(card, "purchase_price") is { } purchase && ReceivingPricing.MarkupPercent(purchase, row.NewPrice) is { } markup)
                fields["markup_percent"] = markup.ToString("0.##", CultureInfo.InvariantCulture);
            try
            {
                await api.PatchProductFieldsAsync(id, fields, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsConnection(ex, token))
            {
                // ответ потерялся — смотрим, записалась ли цена, прежде чем считать товар неизменённым
                if (await api.ProductsDetailAsync(id, token).ConfigureAwait(false) is not { ValueKind: JsonValueKind.Object } after
                    || Number(after, "price") is not { } now || Math.Abs(now - row.NewPrice) > 0.005)
                    throw;
            }
            PosLogger.Log($"Склад, массово ({actor ?? "—"}): «{row.Product.Title}» цена {Money(row.OldPrice)} → {Money(row.NewPrice)}.", "STOCK");
            return null;
        }, progress, ct);

    /// <summary>2026-12-04: выбор «Без категории» в «Сменить категорию» — снять категорию у товаров.</summary>
    public const string ClearCategory = "none";

    /// <summary>В карточке сервера есть категория (поле category — id или объект, либо название).</summary>
    private static bool HasCategory(JsonElement card) =>
        card.TryGetProperty("category", out var c) && c.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            && !(c.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(c.GetString()))
        || card.TryGetProperty("category_name", out var n) && n.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(n.GetString());

    /// <summary>2026-12-04 (ответ бэкенда): снять категорию — PATCH products/bulk-update/ {ids, category: null} (в PATCH товара сервер category игнорирует).
    /// Карточка перечитывается: категория осталась — честно говорим, что сервер её не снял, и остальные товары не отправляем.</summary>
    private static async Task<Report> ClearCategoryAsync(ICatalogApiService api, IReadOnlyList<CatalogProductTileVm> products, string? actor, IProgress<int>? progress, CancellationToken ct)
    {
        string? refused = null;
        var report = await RunAsync(products, p => p, async (product, token) =>
        {
            if (string.IsNullOrWhiteSpace(product.Category))
                return T("уже без категории", "буга чейин эле категориясыз", "already has no category", "zaten kategorisiz", "allaqachon kategoriyasiz");
            if (refused is not null)
                return refused;
            await api.ClearProductCategoryAsync([product.Id], token).ConfigureAwait(false);
            if (await api.ProductsDetailAsync(product.Id, token).ConfigureAwait(false) is not { ValueKind: JsonValueKind.Object } card)
                return T("карточка не получена с сервера", "карточка серверден алынган жок", "the card was not received from the server", "kart sunucudan alınamadı", "karta serverdan olinmadi");
            if (HasCategory(card))
                return refused = T("сервер не снял категорию — уберите на сайте NurCRM", "сервер категорияны алган жок — NurCRM сайтынан алыңыз",
                    "the server did not remove the category — remove it on the NurCRM site", "sunucu kategoriyi kaldırmadı — NurCRM sitesinden kaldırın",
                    "server kategoriyani olib tashlamadi — NurCRM saytida olib tashlang");
            PosLogger.Log($"Склад, массово ({actor ?? "—"}): «{product.Title}» категория «{product.Category}» снята.", "STOCK");
            return null;
        }, progress, ct).ConfigureAwait(false);
        ForgetCategoryLocally(report.DoneIds);
        return report;
    }

    /// <summary>2026-12-04: сервер снял категорию — локальный каталог (база и память) обновляется сразу, не дожидаясь карточки или ленты изменений.</summary>
    public static void ForgetCategoryLocally(IReadOnlyCollection<string> ids)
    {
        if (ids.Count == 0)
            return;
        try
        {
            LocalProductRepository.Instance.ClearCategories(ids);
            var set = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var tile in CatalogCacheService.Products.ToArray())
                if (set.Contains(tile.Id))
                    tile.Category = null;
            CatalogCacheService.NotifyCatalogChanged();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Склад: категория снята на сервере, но локальный каталог не обновлён ({ex.Message}) — донесёт лента.", "WARNING");
        }
    }

    /// <param name="create">Категории ещё нет — сначала создать её на сервере.</param>
    public static async Task<Report> SetCategoryAsync(ICatalogApiService api, IReadOnlyList<CatalogProductTileVm> products, string category, bool create, string? actor,
        IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (category == ClearCategory)
            return await ClearCategoryAsync(api, products, actor, progress, ct).ConfigureAwait(false);
        var name = category.Trim();
        if (name.Length == 0)
            return new Report([], [], T("Не выбрана категория.", "Категория тандалган жок.", "No category chosen.", "Kategori seçilmedi.", "Kategoriya tanlanmagan."));
        if (create && !OfflineModeHelper.SellLocally)
        {
            try
            {
                await api.CreateCategoryAsync(name, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                PosLogger.Log($"Склад, массово: категория «{name}» не создана ({ex.Message}).", "WARNING");
                return new Report([], [], T("Категория не создана: ", "Категория түзүлгөн жок: ", "The category was not created: ", "Kategori oluşturulamadı: ", "Kategoriya yaratilmadi: ")
                    + ServerOutageMonitor.FriendlyError(ex, showServerText: true));
            }
        }

        return await RunAsync(products, p => p, async (product, token) =>
        {
            if (string.Equals(product.Category?.Trim(), name, StringComparison.CurrentCultureIgnoreCase))
                return T("уже в этой категории", "бул категорияда эле турат", "already in this category", "zaten bu kategoride", "allaqachon shu kategoriyada");
            await api.PatchProductFieldsAsync(product.Id, new Dictionary<string, object?> { ["category_name"] = name }, token).ConfigureAwait(false);
            PosLogger.Log($"Склад, массово ({actor ?? "—"}): «{product.Title}» категория «{product.Category}» → «{name}».", "STOCK");
            return null;
        }, progress, ct).ConfigureAwait(false);
    }

    public static Task<Report> ArchiveAsync(ICatalogApiService api, IReadOnlyList<CatalogProductTileVm> products, string? actor, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var bundles = BundleParts(); // до первой отправки: каждое удаление из кассы перечитывает каталог
        return RunAsync(products, p => p, async (product, token) =>
        {
            if (bundles.TryGetValue(product.Id, out var bundle))
                return T($"входит в комплект «{bundle}»", $"«{bundle}» комплектине кирет", $"is part of the set “{bundle}”", $"«{bundle}» setinin parçası", $"«{bundle}» to'plamiga kiradi");
            if (await api.ProductsDetailAsync(product.Id, token).ConfigureAwait(false) is not { ValueKind: JsonValueKind.Object } card)
                return T("карточка не получена с сервера", "карточка серверден алынган жок", "the card was not received from the server", "kart sunucudan alınamadı", "karta serverdan olinmadi");
            var stock = StockSyncService.ResolveStockQuantity(card, product.MustWeigh);
            if (Math.Abs(stock) > 0.0005)
            {
                var text = ProductActions.QtyWithUnit(stock, product.Unit, product.MustWeigh);
                return T($"остаток {text} — сначала спишите", $"калдык {text} — алгач эсептен чыгарыңыз", $"stock {text} — write it off first", $"stok {text} — önce düşün", $"qoldiq {text} — avval hisobdan chiqaring");
            }
            await api.ArchiveProductAsync(product.Id, token).ConfigureAwait(false);
            PosLogger.Log($"AUDIT: товар «{product.Title}» ({product.Id}) отправлен в архив (массово, {actor ?? "—"}).", "INFO");
            try
            {
                RemovedProductMemory.Remember(product, archived: true);
                VariantBarcodeIndex.Update(product.Id, Array.Empty<ProductVariantDto>());
                LocalProductEditor.DeleteLocally(product.Id);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Склад, массово: «{product.Title}» в архиве, но из кассы убран не полностью ({ex.Message}) — донесёт лента.", "WARNING");
            }
            return null;
        }, progress, ct, refresh: false);
    }

    /// <summary>Товар → название комплекта, в который он входит (по составу, известному этой кассе).</summary>
    private static Dictionary<string, string> BundleParts()
    {
        var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var set in CatalogCacheService.Products.ToArray())
                foreach (var item in set.BundleItems ?? [])
                    parts.TryAdd(item.ProductId, set.Title);
        }
        catch (InvalidOperationException ex)
        {
            PosLogger.Log($"Склад, массово: составы комплектов не прочитаны ({ex.Message}).", "WARNING");
        }
        return parts;
    }

    private static async Task<Report> RunAsync<TItem>(IReadOnlyList<TItem> items, Func<TItem, CatalogProductTileVm> productOf, Func<TItem, CancellationToken, Task<string?>> one,
        IProgress<int>? progress, CancellationToken ct, bool refresh = true)
    {
        var done = new List<string>();
        var skipped = new List<(string, string)>();
        if (OfflineModeHelper.SellLocally)
            return new Report(done, skipped, T("Нет связи с сервером — массовые действия выполняются только со связью.", "Сервер менен байланыш жок — массалык аракеттер байланыш менен гана аткарылат.",
                "No connection to the server — bulk actions work only online.", "Sunucu bağlantısı yok — toplu işlemler yalnızca bağlantıyla yapılır.", "Server bilan aloqa yo'q — ommaviy amallar faqat aloqa bilan bajariladi."));
        if (items.Count > MaxProducts)
            return new Report(done, skipped, T($"Не больше {MaxProducts} товаров за раз.", $"Бир жолу {MaxProducts} товардан ашпашы керек.", $"No more than {MaxProducts} products at a time.",
                $"Bir seferde en fazla {MaxProducts} ürün.", $"Bir martada {MaxProducts} tadan ko'p mahsulot bo'lmaydi."));
        if (!await Gate.WaitAsync(0, ct).ConfigureAwait(false))
            return new Report(done, skipped, T("Уже выполняется другое массовое действие.", "Башка массалык аракет аткарылып жатат.", "Another bulk action is still running.",
                "Başka bir toplu işlem sürüyor.", "Boshqa ommaviy amal bajarilmoqda."));

        string? stopped = null;
        try
        {
            var failuresInRow = 0;
            for (var i = 0; i < items.Count && stopped is null; i++)
            {
                var product = productOf(items[i]);
                progress?.Report(i + 1);
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        if (await one(items[i], ct).ConfigureAwait(false) is { } why)
                            skipped.Add((product.Title, why));
                        else
                            done.Add(product.Id);
                        failuresInRow = 0;
                    }
                    catch (ApiException ex) when (ex.StatusCode == 429 && attempt < 4)
                    {
                        await Task.Delay(RetryPause * attempt, ct).ConfigureAwait(false);
                        continue;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        stopped = T("Остановлено.", "Токтотулду.", "Stopped.", "Durduruldu.", "To'xtatildi.");
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        PosLogger.Log($"Склад, массово: «{product.Title}» не изменён ({ex.GetType().Name}: {ex.Message}).", "WARNING");
                        var text = ServerOutageMonitor.FriendlyError(ex, showServerText: true);
                        skipped.Add((product.Title, text));
                        var refused = ex is ApiException { StatusCode: >= 400 and < 500 and not 429 } api && api.StatusCode is not (401 or 403);
                        // отказ по одному товару не мешает остальным; нет прав, обрыв связи и ошибки сервера подряд — останавливаемся
                        if (ex is ApiException { StatusCode: 401 or 403 } || !refused && ++failuresInRow >= 3)
                            stopped = T("Остановлено: ", "Токтотулду: ", "Stopped: ", "Durduruldu: ", "To'xtatildi: ") + text;
                    }
                    break;
                }
            }
        }
        finally
        {
            Gate.Release();
        }

        if (refresh && done.Count > 0)
            Refresh(done);
        return new Report(done, skipped, stopped);
    }

    private static void DefaultRefresh(IReadOnlyList<string> ids)
    {
        Task.Run(async () =>
        {
            try
            {
                // мало товаров — читаем их карточки; много — лента изменений (полную загрузку она не начинает без нужды)
                if (ids.Count <= CatalogPointRefresh.MaxIds)
                    await CatalogCacheService.RefreshProductsAsync(ids).ConfigureAwait(false);
                else
                    await CatalogCacheService.SyncCatalogFullAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Склад, массово: каталог после изменения не обновлён ({ex.Message}) — донесёт лента.", "WARNING");
            }
        }).FireAndForget("товары: массовая операция в фоне"); // 2026-12-17: ошибка фона — в журнал
    }

    private static bool IsConnection(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException || ex is TaskCanceledException && !ct.IsCancellationRequested || ex is ApiException { StatusCode: 0 or >= 500 };

    private static double? Number(JsonElement card, string name)
    {
        if (!card.TryGetProperty(name, out var v))
            return null;
        if (v.ValueKind == JsonValueKind.Number)
            return v.GetDouble();
        return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    // ---------- выгрузка в Excel ----------

    public static string NoCategoryText => T("Без категории", "Категориясыз", "No category", "Kategorisiz", "Kategoriyasiz");

    /// <summary>Категории каталога с числом товаров (пустая — под названием «Без категории», ключ "").</summary>
    public static IReadOnlyList<(string Key, string Name, int Count)> Categories(IEnumerable<CatalogProductTileVm> products) =>
        products.GroupBy(p => p.Category?.Trim() ?? "", StringComparer.CurrentCultureIgnoreCase)
            .Select(g => (g.Key, g.Key.Length == 0 ? NoCategoryText : g.Key, g.Count()))
            .OrderBy(c => c.Key.Length == 0).ThenBy(c => c.Item2, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <param name="withPurchase">Право видеть закупку — без него столбцов закупки в файле нет.</param>
    public static SectionTable ExportTable(IEnumerable<CatalogProductTileVm> products, string subtitle, bool withPurchase)
    {
        var columns = new List<XlColumn>
        {
            new(T("Название", "Аталышы", "Name", "Ad", "Nomi")),
            new(T("Штрихкод", "Штрихкод", "Barcode", "Barkod", "Shtrix-kod")),
            new(T("Артикул", "Артикул", "Article", "Stok kodu", "Artikul")),
            new(T("Категория", "Категория", "Category", "Kategori", "Kategoriya")),
            new(T("Бренд", "Бренд", "Brand", "Marka", "Brend")),
            new(T("Единица", "Бирдик", "Unit", "Birim", "Birlik")),
            new(T("Остаток", "Калдык", "Stock", "Stok", "Qoldiq"), XlKind.Quantity),
            new(T("Цена продажи, сом", "Сатуу баасы, сом", "Sale price, som", "Satış fiyatı, som", "Sotuv narxi, so'm"), XlKind.Money),
            new(T("Сумма по продаже, сом", "Сатуу боюнча сумма, сом", "Sale value, som", "Satış tutarı, som", "Sotuv summasi, so'm"), XlKind.Money, XlTotal.Sum),
        };
        if (withPurchase)
        {
            columns.Add(new(T("Закупочная цена, сом", "Сатып алуу баасы, сом", "Cost price, som", "Alış fiyatı, som", "Xarid narxi, so'm"), XlKind.Money));
            columns.Add(new(T("Сумма по закупке, сом", "Сатып алуу боюнча сумма, сом", "Cost value, som", "Alış tutarı, som", "Xarid summasi, so'm"), XlKind.Money, XlTotal.Sum));
        }

        var rows = new List<object?[]>();
        foreach (var p in products.OrderBy(p => p.Category ?? "", StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            var stock = p.Quantity;
            var row = new List<object?> { p.Title, p.Barcode, p.Article, p.Category, p.Brand, p.Unit, stock, p.PriceValue, Math.Round(Math.Max(0, stock) * p.PriceValue, 2) };
            if (withPurchase)
            {
                row.Add(p.PurchasePrice);
                row.Add(Math.Round(Math.Max(0, stock) * p.PurchasePrice, 2));
            }
            rows.Add(row.ToArray());
        }

        return new SectionTable(T("Товары", "Товарлар", "Products", "Ürünler", "Mahsulotlar"), subtitle, columns, rows);
    }
}
