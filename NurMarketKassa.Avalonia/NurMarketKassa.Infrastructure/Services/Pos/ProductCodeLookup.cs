using System.Text.Json;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Core.Domain;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-10-21: один поиск товара по отсканированному коду для кассы и всех мест склада (склад не находит
/// товар по скану). Владелец: «товар при сканере находит в кассе, но не находит в складе». Касса искала через базу
/// кассы (основной и доп. штрихкоды, UPC-A 12 ↔ EAN-13 13 цифр, id), потом штрихкод размера, весовую этикетку и
/// сервер, а склад — каждое окно по-своему: «Товары» — вхождение только в основной штрихкод (доп. штрихкоды — лишь
/// в «Одежде»/«Услугах»), ревизия и списание — только точный основной штрихкод в списке памяти, поиск в ревизии и
/// списании — вообще без штрихкода. Теперь все места спрашивают здесь.
/// Порядок как у кассы (BasketPanelViewModel.AddByBarcodeAsync): точный код в базе кассы → тот же код в каталоге
/// памяти (доп. штрихкоды, пока индекс базы не прогрет; артикул, код товара) → штрихкод размера → весовая этикетка
/// → сервер.</summary>
public static class ProductCodeLookup
{
    public enum HitKind
    {
        Barcode,
        Variant,
        WeightLabel,
        Article,
        Server,
        /// <summary>2026-12-04: ценник кассы с PLU весового товара (PluShelfBarcode) — веса в коде нет.</summary>
        PluTag,
    }

    public sealed record Hit(CatalogProductTileVm Product, HitKind Kind, ProductVariantDto? Variant = null);

    /// <summary>Hit — найден; Unavailable — сервер не ответил (связь), «не найден» говорить рано.</summary>
    public sealed record Result(Hit? Hit, bool Unavailable);

    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Код со сканера без мусора: пробелы и переводы строки по краям, управляющие символы (GS у кодов GS1),
    /// пробелы внутри цифрового кода («4870 2025 21261» — так вставляют из накладной).</summary>
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return "";
        var cleaned = new string(raw.Where(c => !char.IsControl(c)).ToArray()).Trim();
        var noSpaces = cleaned.Replace(" ", "");
        return noSpaces.Length > 0 && noSpaces.All(char.IsDigit) ? noSpaces : cleaned;
    }

    /// <summary>Точный поиск кассы (основной скан главного экрана — тот же код, см. MainViewModelRegistration):
    /// база кассы по штрихкоду (основной, доп., 12 ↔ 13 цифр), затем по id.</summary>
    public static CatalogProductTileVm? FindExact(string? code)
    {
        var key = (code ?? "").Trim();
        if (key.Length == 0)
            return null;
        var repo = LocalProductRepository.Instance;
        if ((repo.TryGetTileByBarcode(key) ?? repo.TryGetTileBySku(key)) is { } found)
            return found;
        // 2026-11-28 (аудит штрихкодов): касса искала только код «как пришёл» (и 12 ↔ 13 цифр), а склад (FindLocal) — ещё и без управляющих символов/пробелов
        // внутри цифр («4870 2025 21261», GS сканера маркировки) и GTIN-14 ↔ EAN-13 («04600682000130» с коробки ↔ «4600682000130» в каталоге). Теперь касса —
        // те же записи кода; раскладку и артикул по-прежнему не трогаем (короткий артикул не должен добавлять чужой товар со сканера).
        var clean = Normalize(key);
        var forms = new List<string>(3);
        if (!string.Equals(clean, key, StringComparison.Ordinal) && clean.Length > 0)
            forms.Add(clean);
        if (clean.Length == 14 && clean[0] == '0' && clean.All(char.IsAsciiDigit))
            forms.Add(clean[1..]);
        if (clean.Length == 13 && clean.All(char.IsAsciiDigit))
            forms.Add("0" + clean);
        foreach (var form in forms)
            if (repo.TryGetTileByBarcode(form) is { } byForm)
                return byForm;
        return null;
    }

    /// <summary>Только этот компьютер, без сети. <paramref name="allowWeightLabel"/> = false — весовую этикетку не
    /// разбирать (приёмка: этикетка с весов несёт вес одной покупки, а не товар поставки).</summary>
    public static Hit? FindLocal(string? raw, bool allowWeightLabel = true)
    {
        var key = Normalize(raw);
        if (key.Length == 0)
            return null;
        try
        {
            var candidates = Candidates(key);
            try
            {
                foreach (var code in candidates)
                {
                    if (FindExact(code) is { } exact)
                        return new Hit(exact, HitKind.Barcode);
                }
            }
            catch (Exception ex)
            {
                // База кассы не открылась (занята, повреждена) — каталог памяти всё равно проверяем.
                PosLogger.Log($"Поиск товара по коду {key}: база кассы недоступна ({ex.Message}), ищем в каталоге памяти.", "WARNING");
            }

            var snapshot = SnapshotCatalog();
            foreach (var code in candidates)
            {
                if (FindInCatalog(snapshot, code) is { } inMemory)
                    return inMemory;
            }

            // Штрихкод размера/цвета (этикетка «Платье — 44, Красный») — справочник ведёт касса.
            if (VariantBarcodeIndex.Find(key) is { } variant
                && (FindById(snapshot, variant.ProductId) ?? LocalProductRepository.Instance.TryGetTileById(variant.ProductId)) is { } variantProduct)
                return new Hit(variantProduct, HitKind.Variant, variant.Variant);

            // 2026-12-04 (владелец: «добавь возможность добавить плу весовых товаров в штрих коды»): ценник кассы с PLU (29 + PLU + 00000) — единственный весовой товар
            // с этим PLU. Веса в коде нет, поэтому находится и там, где этикетку весов не разбирают (приёмка).
            if (PluShelfBarcode.TryParse(key, out var shelfPlu)
                && PluLabels.FindWeighed(shelfPlu, snapshot, out _) is { } shelfProduct
                && ScalePluHistory.CheckLabel(shelfPlu.ToString("00000", System.Globalization.CultureInfo.InvariantCulture), shelfProduct) is null)
                return new Hit(shelfProduct, HitKind.PluTag);

            // Этикетка весов (префиксы 20–29): товар по коду внутри (PLU, артикул, код товара, коды, записанные на весы).
            if (allowWeightLabel && WeightLabelAllowedHere(key))
            {
                ScaleLabelCodeRegistry.ApplySharedAmountPrefixes();
                if (WeightBarcodeParser.TryParse(key, out var weighted)
                    && LocalCartService.FindByEmbeddedCode(weighted.ProductCode) is { } weighedProduct)
                    return new Hit(weighedProduct, HitKind.WeightLabel);
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Поиск товара по коду {key} не удался: {ex.Message}", "WARNING");
        }

        return null;
    }

    /// <summary>2026-10-31: весовая этикетка, прочитанная для ПРИЁМКИ (FindLocal её здесь не разбирает). Product == null — код устроен как этикетка
    /// весов (13 цифр, префикс 2x, верная контрольная цифра), но товара с таким PLU/артикулом/кодом нет. Quantity — вес в кг (на этикетке «по сумме» — вес,
    /// восстановленный из суммы по цене продажи, как в кассе). null — это не весовая этикетка.</summary>
    public sealed record WeightLabelHit(CatalogProductTileVm? Product, WeightBarcodeParseResult Label, double Quantity);

    /// <summary>2026-10-31 (владелец: «в приёмке весовые добавляются???»): приёмка не находила весовой товар по этикетке весов (allowWeightLabel: false) и
    /// заводила строку «новый товар» с кодом этикетки — на кассе такой код каждый раз другой, товар-двойник бесполезен. Теперь этикетку разбираем тем же
    /// парсером, что касса: код товара внутри → товар, вес внутри → количество. Звать ПОСЛЕ точного поиска по штрихкоду (FindLocal).</summary>
    public static WeightLabelHit? FindWeightLabel(string? raw)
    {
        var key = Normalize(raw);
        if (key.Length != 13 || !WeightLabelAllowedHere(key))
            return null;
        try
        {
            ScaleLabelCodeRegistry.ApplySharedAmountPrefixes();
            // 2026-11-11 (владелец: «на приёмке многие товары, которые не находит, показывает как ВЕСОВОЙ»): обычные штрихкоды магазина на «20…29» с верной контрольной цифрой
            // разбирались как этикетка весов, и код «товара» внутри совпадал с PLU/артикулом чужого весового товара. Теперь в приёмке этикеткой считается только код
            // с префиксом, НАСТРОЕННЫМ у магазина (Настройки → Весы: префиксы «вес»/«сумма» или своя раскладка); весы не настроены — код обычный.
            if (!ScalePrefixConfigured(key))
                return null;
            if (!WeightBarcodeParser.TryParse(key, out var label))
                return null;
            var product = LocalCartService.FindByEmbeddedCode(label.ProductCode);
            var price = product is null ? 0 : LocalCartService.ParsePrice(product.PriceLine);
            // На этикетке «по сумме» без цены товара вес не восстановить (ResolveWeightKg отдал бы сумму как килограммы) — количество пустое, впишут руками.
            var quantity = label.Kind == WeightBarcodeValueKind.Amount && price <= 0 ? 0 : label.ResolveWeightKg(price);
            return new WeightLabelHit(product, label, Math.Round(quantity, 3, MidpointRounding.AwayFromZero));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Весовая этикетка {key} в приёмке не разобрана: {ex.Message}", "WARNING");
            return null;
        }
    }

    /// <summary>Сначала этот компьютер, потом сервер — как касса при скане незнакомого кода.</summary>
    public static async Task<Result> FindAsync(string? raw, bool allowWeightLabel = true, CancellationToken ct = default)
    {
        if (FindLocal(raw, allowWeightLabel) is { } local)
            return new Result(local, false);
        return await FindOnServerAsync(raw, ct).ConfigureAwait(true);
    }

    /// <summary>Сервер по штрихкоду (как BasketPanelViewModel.TryFindProductOnServerAsync): найденный товар
    /// записывается в базу кассы и в каталог памяти — дальше он находится уже без сети.</summary>
    public static async Task<Result> FindOnServerAsync(string? raw, CancellationToken ct = default)
    {
        var code = Normalize(raw);
        if (code.Length == 0)
            return new Result(null, false);
        // Автономный режим: товары создаются на этом компьютере, сервер не спрашиваем — сразу «не найден».
        if (OfflineModeHelper.UseLocalOperations)
            return new Result(null, false);
        if (OfflineModeHelper.IsServerOutage || PosApp.CatalogApi is null)
            return new Result(null, true);

        try
        {
            var forms = Candidates(code);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(ServerTimeout);
            var results = await PosApp.CatalogApi.ProductsSearchAsync(code, limit: 5, cts.Token).ConfigureAwait(true);
            // 2026-11-06 (класс Б, Б-2): разбор ответа сервера и запись в базу — общие с кассой (ResolveServerResultsAsync): не затирает полную запись пустыми полями.
            var resolved = await ResolveServerResultsAsync(PosApp.CatalogApi, results, forms, PosApp.Settings?.ApiBaseUrl ?? "", ct).ConfigureAwait(true);
            if (resolved.Tile is null && !resolved.Unavailable && BarcodeForms.Alternate(code) is { } alternate)
            {
                results = await PosApp.CatalogApi.ProductsSearchAsync(alternate, limit: 5, cts.Token).ConfigureAwait(true);
                resolved = await ResolveServerResultsAsync(PosApp.CatalogApi, results, forms, PosApp.Settings?.ApiBaseUrl ?? "", ct).ConfigureAwait(true);
            }

            // 2026-11-20 (АЗ3): «Автозапчасти» — каталожный номер ищем на сервере по нормализованному виду (?search= по значениям атрибутов).
            if (resolved.Tile is null && !resolved.Unavailable && MarketSpheres.IsAutoParts && NurMarketKassa.Core.Application.PartNumbers.LooksLikePart(code))
                resolved = await ResolvePartOnServerAsync(PosApp.CatalogApi, code, PosApp.Settings?.ApiBaseUrl ?? "", cts.Token).ConfigureAwait(true);

            if (resolved.Tile is not { } tile)
                return new Result(null, resolved.Unavailable);
            PosLogger.Log($"Поиск по коду: '{code}' нет на этом компьютере, найден на сервере — товар {tile.Id}.", "CATALOG");
            return new Result(new Hit(tile, HitKind.Server), false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            PosLogger.Log($"Поиск по коду '{code}' на сервере: нет ответа за {ServerTimeout.TotalSeconds:0} с.", "WARNING");
            return new Result(null, true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PosLogger.Log($"Поиск по коду '{code}' на сервере не удался: {ex.GetType().Name}: {ex.Message}", "WARNING");
            return new Result(null, true);
        }
    }

    /// <summary>2026-11-21 (жалоба магазина «существующие товары сначала не находит — „такого товара нет“, через время находит, но без цены»): поиск по названию в каталоге кассы шёл
    /// только по локальной базе, и товар, только что заведённый на сервере (приход, сайт, другая касса) и ещё не доехавший до ленты, не находился до следующей синхронизации.
    /// Локальный поиск пуст — спрашиваем сервер (поиск по тексту), каждый найденный товар, которого нет в каталоге кассы, читаем ПОЛНОЙ карточкой (цена, штрихкоды, остаток) и записываем в базу
    /// и каталог памяти (как при скане штрихкода). Возвращает число добавленных товаров; 0 — на сервере тоже нет, связи нет или она не ответила (<paramref name="reachable"/> = false).</summary>
    public static async Task<(int Added, bool Reachable)> StoreTextSearchHitsAsync(string? text, CancellationToken ct = default)
    {
        var query = (text ?? "").Trim();
        if (query.Length < 3 || OfflineModeHelper.UseLocalOperations)
            return (0, true);
        if (OfflineModeHelper.IsServerOutage || PosApp.CatalogApi is not { } api)
            return (0, false);

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TextSearchTimeout);
            var results = await api.ProductsSearchAsync(query, limit: MaxTextSearchHits, cts.Token).ConfigureAwait(true);
            var known = new HashSet<string>(SnapshotCatalog().Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
            var fresh = results.Where(d => !string.IsNullOrEmpty(d.Id) && !known.Contains(d.Id!)).GroupBy(d => d.Id!, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Take(MaxTextSearchHits).ToList();
            if (fresh.Count == 0)
                return (0, true);

            var apiBase = PosApp.Settings?.ApiBaseUrl ?? "";
            var cards = await Task.WhenAll(fresh.Select(d => ReadCardAsync(api, d.Id!, cts.Token))).ConfigureAwait(true);
            var added = 0;
            for (var i = 0; i < fresh.Count; i++)
            {
                var card = cards[i];
                var tile = card is { } json ? ProductCatalogMapper.TryTile(json, apiBase) : ProductCatalogMapper.TryTile(fresh[i], apiBase);
                if (tile is null)
                    continue; // архивный товар или без id — в каталог кассы не берём
                StoreServerTile(tile, card, card is null ? fresh[i] : null);
                added++;
            }

            if (added > 0)
                PosLogger.Log($"Поиск по названию «{query}»: в каталоге кассы нет, на сервере найдено и добавлено товаров: {added}.", "CATALOG");
            return (added, true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            PosLogger.Log($"Поиск по названию «{query}» на сервере: нет ответа за {TextSearchTimeout.TotalSeconds:0} с.", "WARNING");
            return (0, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PosLogger.Log($"Поиск по названию «{query}» на сервере не удался: {ex.GetType().Name}: {ex.Message}", "WARNING");
            return (0, false);
        }
    }

    private static readonly TimeSpan TextSearchTimeout = TimeSpan.FromSeconds(6);
    private const int MaxTextSearchHits = 12;

    /// <summary>Tile — найденный на сервере и записанный в базу товар; Unavailable — ответ нельзя разобрать (товар есть, плитку не собрать), «не найден» говорить рано.</summary>
    public sealed record ServerResolve(CatalogProductTileVm? Tile, bool Unavailable);

    private const int MaxAlternateCardChecks = 5; // 2026-11-11: было 2 (см. ResolveServerResultsAsync)
    private static readonly TimeSpan CardTimeout = TimeSpan.FromSeconds(3);

    /// <summary>2026-11-06 (класс Б, Б-2): ответ серверного поиска по коду (<see cref="ProductDto"/>: только название, цена, штрихкод, категория, бренд, фото, единица, остаток)
    /// раньше писался в базу как плитка и ПЕРЕЗАПИСЫВАЛ полную запись пустыми PLU, артикулом, фасовкой, видом и закупкой=0. Теперь:
    /// 1) совпадение по основному штрихкоду — читаем полную карточку (products/{id}/); не прочитали — сливаем присланное с локальной записью, пустым локальное не затирается;
    /// 2) основного совпадения нет — до двух (<see cref="MaxAlternateCardChecks"/>) найденных карточек читаем целиком и ищем код среди доп. штрихкодов
    /// (раньше скан ДОП. штрихкода товара, которого нет в базе кассы, предлагал создать дубль). Остаток существующего товара остаётся локальным (его ведёт лента и продажи этого ПК).</summary>
    public static async Task<ServerResolve> ResolveServerResultsAsync(ICatalogApiService api, IReadOnlyList<ProductDto> results,
        IReadOnlyCollection<string> forms, string apiBaseUrl, CancellationToken ct = default)
    {
        var dto = results.FirstOrDefault(d => forms.Contains(d.Barcode?.Trim() ?? "", StringComparer.OrdinalIgnoreCase));
        if (dto is null)
        {
            // 2026-11-11 (разбор «Кыргызстанские штрихкоды», п. 6): раньше читались карточки только первых двух результатов — товар с нужным ДОП. кодом на 3–5 месте
            // (порядок поиска сервера не наш) не находился, и касса предлагала «новый товар». Теперь до пяти (столько отдаёт поиск, limit: 5) карточек читаются
            // ОДНОВРЕМЕННО (ожидание — как одного запроса, а не пяти подряд); выбирается первая по порядку поиска, у которой точно этот доп. штрихкод.
            var toCheck = results.Where(d => !string.IsNullOrEmpty(d.Id)).Select(d => d.Id!).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxAlternateCardChecks).ToList();
            var cards = await Task.WhenAll(toCheck.Select(id => ReadCardAsync(api, id, ct))).ConfigureAwait(true);
            foreach (var card in cards)
            {
                if (card is not { } c
                    || ProductCatalogMapper.TryTile(c, apiBaseUrl) is not { } byAlternate
                    || !forms.Any(f => HasAlternateBarcode(byAlternate, f)))
                    continue;
                return new ServerResolve(StoreServerTile(byAlternate, c, null), false);
            }

            return new ServerResolve(null, false);
        }

        var thin = ProductCatalogMapper.TryTile(dto, apiBaseUrl);
        if (thin is null)
            return new ServerResolve(null, true);
        var full = await ReadCardAsync(api, thin.Id, ct).ConfigureAwait(true);
        if (full is { } fullCard && ProductCatalogMapper.TryTile(fullCard, apiBaseUrl) is { } fullTile && string.Equals(fullTile.Id, thin.Id, StringComparison.OrdinalIgnoreCase))
            return new ServerResolve(StoreServerTile(fullTile, fullCard, null), false);
        return new ServerResolve(StoreServerTile(thin, null, dto), false);
    }

    /// <summary>Полная карточка товара за короткий срок; нет связи/ответа — null (вызывающий обходится присланным).</summary>
    private static async Task<JsonElement?> ReadCardAsync(ICatalogApiService api, string id, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(CardTimeout);
            var card = await api.ProductsDetailAsync(id, cts.Token).ConfigureAwait(true);
            return card is { ValueKind: JsonValueKind.Object } ? card : null;
        }
        catch (Exception ex) when (ex is OperationCanceledException && !ct.IsCancellationRequested
                                   || ex is System.Net.Http.HttpRequestException or ApiException)
        {
            return null;
        }
    }

    /// <summary>Записать найденный на сервере товар в базу и в каталог памяти, не затирая локальную запись пустым. <paramref name="card"/> — полная карточка (иначе <paramref name="dto"/>
    /// из поиска: из него известны только название, цена, штрихкод, категория, бренд, фото, единица и остаток).</summary>
    private static CatalogProductTileVm StoreServerTile(CatalogProductTileVm tile, JsonElement? card, ProductDto? dto)
    {
        var repo = LocalProductRepository.Instance;
        var local = repo.LoadTileCopy(tile.Id);
        if (local is not null)
        {
            if (card is { } json)
                CatalogFeedSync.KeepLocalForAbsentFields(json, tile, local);
            else
                MergeSearchHitWithLocal(tile, local, dto);
            StockSyncService.ApplyQuantityToTile(tile, local.Quantity, tile.MustWeigh);
        }

        repo.UpsertFromTiles([tile]);
        var index = CatalogCacheService.Products.FindIndex(p => p.Id == tile.Id);
        if (index >= 0)
            CatalogCacheService.Products[index] = tile;
        else
            CatalogCacheService.Products.Add(tile);
        CatalogCacheService.NotifyCatalogChanged();
        if (local is null && card is null)
            NewProductCardBackfill.Enqueue([tile.Id]); // полную карточку нового товара дочитаем фоном (единица, вид, фасовка, PLU)
        return tile;
    }

    /// <summary>Из поиска пришли только название, цена, штрихкод, категория, бренд, фото, единица и остаток — всё остальное берём из локальной записи.</summary>
    private static void MergeSearchHitWithLocal(CatalogProductTileVm tile, CatalogProductTileVm local, ProductDto? dto)
    {
        var hasUnit = dto is not null && (!string.IsNullOrWhiteSpace(dto.Unit) || dto.ResolvesMustWeigh());
        if (!hasUnit)
        {
            tile.MustWeigh = local.MustWeigh;
            tile.Unit = local.Unit;
        }

        if (string.IsNullOrWhiteSpace(tile.Category))
            tile.Category = local.Category;
        if (string.IsNullOrWhiteSpace(tile.Brand))
            tile.Brand = local.Brand;
        if (string.IsNullOrWhiteSpace(tile.ImageUrl))
            tile.ImageUrl = local.ImageUrl;
        tile.Plu = local.Plu;
        tile.Article = local.Article;
        tile.ProductCode = local.ProductCode;
        tile.AlternateBarcodesRaw = local.AlternateBarcodesRaw;
        tile.AlternateBarcodeVariants = local.AlternateBarcodeVariants;
        tile.PieceOption = local.PieceOption;
        tile.Kind = local.Kind;
        tile.IsBundle = local.IsBundle;
        tile.BundleItems = local.BundleItems;
        tile.Description = local.Description;
        tile.PurchasePrice = local.PurchasePrice;
        tile.MarkupPercent = local.MarkupPercent;
        tile.WholesalePrice = local.WholesalePrice;
        tile.DiscountPercent = local.DiscountPercent;
        tile.Country = local.Country;
        tile.WeightKg = local.WeightKg;
        tile.HotkeyGroup = local.HotkeyGroup;
        tile.ServerIsWeight = local.ServerIsWeight;
    }

    /// <summary>Записи одного кода: как пришёл; UPC-A 12 ↔ EAN-13 с нулём; GTIN-14 с нулём впереди → EAN-13;
    /// набранный в русской раскладке (сканер-клавиатура в поле при ЙЦУКЕН: «ФИ123» вместо «AB123»).</summary>
    public static IReadOnlyList<string> Candidates(string? raw)
    {
        var key = Normalize(raw);
        var list = new List<string>();
        void Add(string? code)
        {
            if (!string.IsNullOrEmpty(code) && !list.Contains(code, StringComparer.OrdinalIgnoreCase))
                list.Add(code);
        }

        if (key.Length == 0)
            return list;
        Add(key);
        Add(BarcodeForms.Alternate(key));
        if (key.Length == 14 && key[0] == '0' && key.All(char.IsDigit))
            Add(key[1..]);
        // 2026-11-11 (разбор «Кыргызстанские штрихкоды», п. 7): обратный ход — EAN-13 → GTIN-14 с нулём впереди (товар записан как «04700012060943», сканер даёт
        // «4700012060943»). Только точное совпадение этой записи; ни укорачивания, ни других дополнений.
        if (key.Length == 13 && key.All(char.IsDigit))
            Add("0" + key);
        if (SwapRussianLayout(key) is { } latin)
        {
            Add(latin);
            Add(BarcodeForms.Alternate(latin));
        }

        return list;
    }

    private const string RussianKeys = "йцукенгшщзфывапролдячсмить";
    private const string LatinKeys = "qwertyuiopasdfghjklzxcvbnm";

    private static string? SwapRussianLayout(string code)
    {
        if (!code.Any(c => RussianKeys.Contains(char.ToLowerInvariant(c))))
            return null;
        var chars = code.Select(c =>
        {
            var i = RussianKeys.IndexOf(char.ToLowerInvariant(c));
            if (i < 0)
                return c;
            return char.IsUpper(c) ? char.ToUpperInvariant(LatinKeys[i]) : LatinKeys[i];
        }).ToArray();
        return new string(chars);
    }

    /// <summary>Как у кассы (BasketPanelViewModel.WeightBarcodeAllowedHere): в «Одежде» внутренние штрихкоды тоже на «2»,
    /// там весовой код — только с явно настроенным префиксом весов.</summary>
    /// <summary>2026-11-11: префикс кода (первые 2 цифры) настроен у магазина как префикс этикеток весов: «по весу», «по сумме» или своя раскладка (Настройки → Весы).</summary>
    public static bool ScalePrefixConfigured(string? code)
    {
        var key = Normalize(code);
        if (key.Length < 2)
            return false;
        var prefix = key[..2];
        return WeightBarcodeParser.AmountPrefixes.Contains(prefix) || WeightBarcodeParser.WeightPrefixes.Contains(prefix) || WeightBarcodeParser.FindCustomLayout(prefix) is not null;
    }

    private static bool WeightLabelAllowedHere(string code)
    {
        if (!MarketSpheres.IsClothing)
            return true;
        if (code.Length < 2)
            return false;
        var prefix = code[..2];
        return WeightBarcodeParser.AmountPrefixes.Contains(prefix) || WeightBarcodeParser.WeightPrefixes.Contains(prefix);
    }

    private static CatalogProductTileVm[] SnapshotCatalog()
    {
        try
        {
            return CatalogCacheService.Products.ToArray();
        }
        catch (Exception)
        {
            // Каталог как раз перезаписывается — без него обойдёмся базой кассы.
            return [];
        }
    }

    private static CatalogProductTileVm? FindById(CatalogProductTileVm[] catalog, string id) =>
        catalog.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Каталог памяти — полный каталог компании. Нужен, пока индекс базы кассы не прогрет (тогда база
    /// ищет только основной штрихкод), и для артикула/кода товара, которых касса при скане не проверяет.</summary>
    private static Hit? FindInCatalog(CatalogProductTileVm[] catalog, string code)
    {
        if (catalog.Length == 0)
            return null;

        CatalogProductTileVm? byMain = null, byAlternate = null, byArticle = null;
        foreach (var p in catalog)
        {
            if (string.Equals(p.Barcode?.Trim(), code, StringComparison.OrdinalIgnoreCase))
            {
                // Дубль штрихкода — как в базе кассы: товар с остатком важнее.
                if (byMain is null || (byMain.Quantity <= 0 && p.Quantity > 0))
                    byMain = p;
                continue;
            }

            if (byAlternate is null && HasAlternateBarcode(p, code))
                byAlternate = p;
            if (byArticle is null && code.Length >= 3
                && (string.Equals(p.Article?.Trim(), code, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(p.ProductCode?.Trim(), code, StringComparison.OrdinalIgnoreCase)))
                byArticle = p;
        }

        if (byMain is not null)
            return new Hit(byMain, HitKind.Barcode);
        if (byAlternate is not null)
            return new Hit(byAlternate, HitKind.Barcode);
        if (byArticle is not null)
            return new Hit(byArticle, HitKind.Article);
        return FindByPartNumber(catalog, code);
    }

    /// <summary>2026-11-20 (ТЗ «Автозапчасти», АЗ3): сфера «Автозапчасти» — каталожный номер в любом написании («0 986-452 041», кириллические К/О) находит товар, у которого
    /// артикул или каталожный номер равен ему после нормализации. Берётся только ОДИН такой товар: с кросс-номерами и несколькими совпадениями решает список поиска, а не скан.</summary>
    private static Hit? FindByPartNumber(CatalogProductTileVm[] catalog, string code)
    {
        if (!MarketSpheres.IsAutoParts)
            return null;
        var q = NurMarketKassa.Core.Application.PartNumbers.Norm(code);
        if (q.Length < 3)
            return null;
        CatalogProductTileVm? found = null;
        foreach (var p in catalog)
        {
            var own = NurMarketKassa.Core.Application.PartNumbers.Norm(p.Article);
            var partNo = p.Part?.PartNo;
            if (!string.Equals(own, q, StringComparison.Ordinal) && !string.Equals(partNo, q, StringComparison.Ordinal))
                continue;
            if (found is not null)
                return null;
            found = p;
        }
        return found is null ? null : new Hit(found, HitKind.Article);
    }

    /// <summary>2026-11-20 (АЗ3): номера нет на этом компьютере — спрашиваем сервер: поиск <c>?search=</c> ищет и по значениям атрибутов (там номера хранятся без пробелов и дефисов,
    /// запрос тоже чистим). Берём карточку, у которой номер совпал целиком (артикул, каталожный номер, OEM, кросс), и записываем её в базу кассы.</summary>
    private static async Task<ServerResolve> ResolvePartOnServerAsync(ICatalogApiService api, string code, string apiBaseUrl, CancellationToken ct)
    {
        var q = NurMarketKassa.Core.Application.PartNumbers.Norm(code);
        var results = await api.ProductsSearchAsync(q, limit: 5, ct).ConfigureAwait(true);
        var ids = results.Where(d => !string.IsNullOrEmpty(d.Id)).Select(d => d.Id!).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxAlternateCardChecks).ToList();
        var cards = await Task.WhenAll(ids.Select(id => ReadCardAsync(api, id, ct))).ConfigureAwait(true);
        foreach (var card in cards)
        {
            if (card is not { } c || ProductCatalogMapper.TryTile(c, apiBaseUrl) is not { } tile)
                continue;
            var numbers = (tile.Part?.Numbers() ?? Enumerable.Empty<string>()).Append(NurMarketKassa.Core.Application.PartNumbers.Norm(tile.Article));
            if (NurMarketKassa.Core.Application.PartNumbers.Rank(q, numbers) == 0)
                return new ServerResolve(StoreServerTile(tile, c, null), false);
        }
        return new ServerResolve(null, false);
    }

    private static bool HasAlternateBarcode(CatalogProductTileVm p, string code)
    {
        if (!string.IsNullOrWhiteSpace(p.AlternateBarcodesRaw)
            && p.AlternateBarcodesRaw.Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(alt => string.Equals(alt, code, StringComparison.OrdinalIgnoreCase)))
            return true;
        return p.AlternateBarcodeVariants?.Any(v => string.Equals(v.Barcode?.Trim(), code, StringComparison.OrdinalIgnoreCase)) == true;
    }
}
