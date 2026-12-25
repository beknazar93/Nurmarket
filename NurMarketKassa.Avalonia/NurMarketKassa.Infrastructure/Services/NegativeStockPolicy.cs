using System.Text.Json.Nodes;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-11-21, владелец: «если товара нет на складе, сделай так, чтобы кассир мог продавать в минус».
/// Одно место правды для настройки «Продавать товар без остатка (в минус)» (<see cref="UserPreferences.SellWithoutStock"/>; 2026-12-25: с 1.18.15 по умолчанию выключено).
/// Включено: касса не блокирует добавление товара без остатка / сверх остатка, не открывает окна «Нет в наличии» и «Пополнить склад», не снимает лимит «+» в строке чека
/// и не блокирует оплату; чек уходит на сервер с <c>allow_negative_stock: true</c> (ответ Умара 30.10, п. 11: продажа проходит, остаток уходит в минус,
/// в ответе <c>stock_negative</c> / warnings <c>negative_stock</c> — их уже показывает «Неотправленное», см. OutboxSentNotes). Выключено — всё как раньше.
/// Услуги остатка не требуют ни при какой настройке (см. StockAvailabilityService.IsService).
/// </summary>
public static class NegativeStockPolicy
{
    /// <summary>Поле тела pos/checkout/ (быстрый путь). Старый путь (sales/start → позиции → checkout) его не передаёт.</summary>
    public const string BodyField = "allow_negative_stock";

    /// <summary>Разрешена ли продажа без остатка (настройка магазина).</summary>
    public static bool Enabled => UserPreferences.Instance.SellWithoutStock;

    /// <summary>2026-12-25 (ответ бэкенда #0019a, negative_sale_pin): магазин требует PIN на продажу в минус, а вошёл кассир (не владелец/админ) — allow_negative_stock
    /// от него сервер без PIN не принимает. Настройка выключена / не прочитана / владелец или админ — false (как раньше).</summary>
    public static bool CashierNeedsPin => ServerStock.NegativeSalePinKnownOn && !EmployeeAccessGate.CurrentUserIsOwnerOrAdmin();

    /// <summary>2026-12-25 (negative_sale_pin): «Продавать без остатка» действует при ОПЛАТЕ без PIN — настройка кассы включена и сервер не требует PIN от этого кассира.
    /// При <see cref="CashierNeedsPin"/> оплата ведёт себя как при выключенной настройке: без тихого автоповтора и без фона при возможной нехватке (иначе досылка с offline: true
    /// прошла бы без PIN). Добавление товара в чек (<see cref="CanAdd"/>, <see cref="LineLimit"/>) от этого не меняется.</summary>
    public static bool EnabledWithoutPin => Enabled && !CashierNeedsPin;

    /// <summary>2026-12-25 (аудит кассы №16, п. 5): кассиру МОЖЕТ понадобиться PIN — настройка известна и включена, ИЛИ признак negative_sale_pin у сервера есть, а settings/stock/
    /// ещё не прочитаны (запуск, смена аккаунта, сбой чтения). Только для осторожных решений без окон: фон при возможной нехватке и запись «продано без PIN» в журнал владельца.
    /// Окно PIN по-прежнему — только когда сервер ответил pin_required (<see cref="CashierNeedsPin"/>). Признака нет / владелец или админ — как <see cref="CashierNeedsPin"/>.</summary>
    public static bool CashierMayNeedPin =>
        (ServerStock.NegativeSalePinKnownOn || ServerStock.NegativeSalePinUnknown) && !EmployeeAccessGate.CurrentUserIsOwnerOrAdmin();

    /// <summary>2026-12-25 (аудит кассы №16, п. 5): как <see cref="EnabledWithoutPin"/>, но для решения «фон или ждать сервер»: пока настройки не прочитаны — осторожно (ждать сервер).</summary>
    public static bool EnabledWithoutPinForBackground => Enabled && !CashierMayNeedPin;

    /// <summary>2026-12-25 (аудит кассы №16, п. 2, 3, 5): чек кассира уходит в очередь без проверки остатка сервером (нет связи, срок ответа, 429, авария, автономно) — досылка
    /// с offline: true пройдёт и без PIN. Если кассиру может понадобиться PIN и подтверждения на этот чек не было, — что по местному остатку не хватает (иначе пусто).
    /// Продажу это не останавливает: список нужен для записи в «Некорректные чеки», чтобы владелец увидел продажу в минус без PIN.</summary>
    // 2026-12-25 (аудит кассы №17, п. 1): запись — только когда настройка PIN ИЗВЕСТНА и включена (CashierNeedsPin). «Неизвестно» (первый запуск без связи)
    // записи не даёт: признак negative_sale_pin сервер отдаёт всем, и у магазинов без PIN журнал засорялся ложными «продано без PIN». «Неизвестно» — только для осторожного фона.
    public static IReadOnlyList<string> ShortageSoldWithoutPin(string? cartJson, bool allowNegativeStock)
    {
        if (allowNegativeStock || !CashierNeedsPin)
            return [];
        try
        {
            var body = QuickCheckoutBody.TryBuild(cartJson, "cash", "0", null, null, PosApp.ActiveShiftId, null, false, null, false, out _);
            return body is null ? [] : LocalShortage(body);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Склад: нехватка для журнала «продано без PIN» не посчитана: {ex.Message}", "WARNING");
            return [];
        }
    }

    /// <summary>Плашка «товар добавлен сверх остатка» (окно кассы). 2026-12-25 (аудит кассы №16, п. 4): магазин требует PIN на продажу кассиром в минус — сразу сказать,
    /// что при оплате понадобится PIN владельца или администратора (раньше кассир узнавал об этом только у кассы с покупателем). Иначе — текст как раньше.</summary>
    public static string OverStockAddedToast(string? title)
    {
        var text = Tr.T($"«{title}»: остаток будет в минусе.", $"«{title}»: калдык минуста болот.", $"“{title}”: stock will go negative.",
            $"«{title}»: stok eksiye düşecek.", $"«{title}»: qoldiq minusda bo'ladi.");
        if (!CashierNeedsPin)
            return text;
        return text + " " + Tr.T("При оплате понадобится PIN владельца или администратора.", "Төлөөдө ээсинин же администратордун PIN коду керек болот.",
            "Payment will need the owner's or administrator's PIN.", "Ödemede sahibin veya yöneticinin PIN'i gerekecek.",
            "To'lovda egasi yoki administrator PIN kodi kerak bo'ladi.");
    }

    /// <summary>Хватает ли остатка: <paramref name="available"/> — свободно к добавлению (склад − резервы − уже в чеке). Услуге остаток не нужен.
    /// 2026-12-22 (В-1): <paramref name="pieceOption"/> — упаковка товара «поштучно из упаковки»: допуск полштуки (см. <see cref="Tolerance"/>).</summary>
    public static bool HasStock(double available, double qtyToAdd, bool isService, Models.Pos.ProductPackageOption? pieceOption = null) =>
        qtyToAdd <= 0 || isService || available + Tolerance(pieceOption) >= qtyToAdd;

    /// <summary>2026-12-22 (приёмка Fable В-1): сервер округляет списание каждого чека до 0,001 пачки — у товара «поштучно из упаковки» (пачка 6, 7, 16) после продажи
    /// всех штук по одной остаётся 0,165 при нужных 0,1667, и последнюю штуку нельзя добавить при выключенной продаже в минус. Хвост меньше полштуки — округление,
    /// а не нехватка: допуск 0,5 штуки (0,5 / штук в пачке). Обычный товар — как раньше (1e-6). Само значение остатка не меняется.</summary>
    public static double Tolerance(Models.Pos.ProductPackageOption? pieceOption) =>
        Models.Pos.PackStockText.Applies(pieceOption) ? StockTolerance.PieceTail(pieceOption!.QuantityInPackage) : StockTolerance.Exact; // 2026-12-24 (аудит №8, п. 8)

    /// <summary>2026-12-22 (приёмка Fable Н-16/Н-17): предел количества с тем же допуском, что <see cref="HasStock"/>: хвост до целого не больше <paramref name="tolerance"/>
    /// (в тех же единицах, что <paramref name="limit"/>) — предел целый: 0,99 шт → 1, 1,992 шт → 2. Иначе — как было (2,3 шт остаётся 2,3).</summary>
    public static double LimitWithTolerance(double limit, double tolerance)
    {
        if (!double.IsFinite(limit) || !(tolerance > 0))
            return limit;
        var up = Math.Ceiling(limit - 1e-9);
        return up > limit && up - limit <= tolerance + 1e-9 ? up : limit;
    }

    /// <summary>Можно ли добавить количество в чек: остатка хватает ИЛИ продажа в минус разрешена настройкой.</summary>
    public static bool CanAdd(double available, double qtyToAdd, bool isService) =>
        Enabled || HasStock(available, qtyToAdd, isService);

    /// <summary>Лимит количества в строке чека («+», ручной ввод): при разрешённой продаже в минус лимита нет (null), иначе — остаток как был.</summary>
    public static double? LineLimit(double? stockLimit) => Enabled ? null : stockLimit;

    /// <summary>2026-12-22 (ответ бэкенда #0012a): поиск карточки товара (остаток в пачках и упаковка) для <see cref="PackTailShortage"/>; для проверок — подменяется.</summary>
    internal static Func<string, Models.Pos.CatalogProductTileVm?> TileLookup { get; set; } = id => LocalProductRepository.Instance.TryGetTileBySku(id);

    /// <summary>2026-12-22 (ответ бэкенда #0012a): сервер сравнивает остаток строго, без допуска — последняя штука пачки (остаток 0,165 при нужных 0,1667) получает 400 insufficient_stock,
    /// хотя касса её пропустила (допуск полштуки, <see cref="Tolerance"/>). До решения бэкенда: тело с такой нехваткой уходит с allow_negative_stock — ТОЛЬКО если у каждого товара тела
    /// со строкой штук из пачки (<c>sale_package</c>) нехватка меньше полштуки, а у всех остальных товаров остатка хватает. Реальная нехватка, неизвестный товар или упаковка — false (тело как раньше).</summary>
    public static bool PackTailShortage(JsonObject body) =>
        !Api.ServerCapabilities.Has(Api.ServerCapabilities.PackPiecesTail) // 2026-12-23: при pack_pieces_tail хвост решает сервер
        && TryReadNeeds(body, out var need, out var tiles) && IsTailOnly(need, tiles, id => (decimal)tiles[id].Quantity);

    /// <summary>2026-12-23 (аудит №3 кассы, п. 5): свежий остаток товара с сервера (в единицах плитки: пачки / кг); null — не получен. Для проверок — подменяется.</summary>
    internal static Func<string, CancellationToken, Task<double?>> ServerStockFetch { get; set; } = DefaultServerStockAsync;

    /// <summary>2026-12-23: сколько остатков читать с сервера одновременно и сколько ждать всех (как в мобилке: параллельно с пределом).</summary>
    internal static int ServerStockParallel { get; set; } = 4;
    internal static TimeSpan ServerStockBudget { get; set; } = TimeSpan.FromSeconds(4);

    private static async Task<double?> DefaultServerStockAsync(string productId, CancellationToken ct)
    {
        var detail = await PosApp.CatalogApi.ProductsDetailAsync(productId, ct).ConfigureAwait(false);
        return detail is { } el ? StockSyncService.ResolveStockQuantity(el, TileLookup(productId)?.MustWeigh ?? false) : null;
    }

    /// <summary>2026-12-24 (аудит №10, П2/Ф1): свежие остатки товаров чека ОДНИМ запросом products/list/?ids= (признак products_list_ids) вместо до 4 параллельных products/{id}/
    /// в момент оплаты. Товара нет в ответе — удалён/в архиве: его в словаре нет. null — пачкой нельзя (нет признака / не UUID / запрос не удался): тогда по одному, как раньше.
    /// Для проверок — подменяется.</summary>
    internal static Func<IReadOnlyList<string>, CancellationToken, Task<Dictionary<string, double>?>> ServerStockBatchFetch { get; set; } = DefaultServerStockBatchAsync;

    private static async Task<Dictionary<string, double>?> DefaultServerStockBatchAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        if (!Api.ServerCapabilities.Has(Api.ServerCapabilities.ProductsListIds) || PosApp.CatalogApi is not Api.ICatalogFeedApi feed)
            return null;
        if (!ServerStockFetch.Equals((Func<string, CancellationToken, Task<double?>>)DefaultServerStockAsync))
            return null; // одиночный источник подменён (проверки) — пачкой к настоящему серверу не ходим
        if (await feed.ProductsByIdsAsync(ids, ct).ConfigureAwait(false) is not { } cards)
            return null;
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var card in cards)
            if (ProductCatalogMapper.TryId(card) is { Length: > 0 } id)
                result[id] = StockSyncService.ResolveStockQuantity(card, TileLookup(id)?.MustWeigh ?? false);
        return result;
    }

    /// <summary>2026-12-23 (аудит №3 кассы, п. 5, Б-1в): <see cref="PackTailShortage"/> сверял остальные товары чека с МЕСТНЫМ остатком, а флаг allow_negative_stock действует на весь чек:
    /// «последняя сигарета + 3 колы» при коле 3 в кассе и 1 на сервере — кола уходила в −2 без PIN. Теперь флаг ставится, только если по местному остатку не хватает лишь хвоста пачки
    /// И по СВЕЖЕМУ серверному остатку всех товаров чека (читаются параллельно, не больше <see cref="ServerStockParallel"/> сразу, всего не дольше <see cref="ServerStockBudget"/>)
    /// у остальных товаров остатка хватает, а у штук из пачки нехватка — только хвост меньше полштуки. Не прочитался хоть один остаток — флаг не ставится (сервер откажет, дальше — PIN владельца).</summary>
    public static async Task<bool> PackTailShortageVerifiedAsync(JsonObject body, CancellationToken ct = default)
    {
        // 2026-12-23 (выкатка сервера 24.12, признак pack_pieces_tail): сервер сам пропускает последнюю штуку при хвосте меньше полштуки — флаг ради хвоста не нужен
        // (а он снял бы и запреты expired_batch / reserved_stock). Без признака — прежняя проверка.
        if (Api.ServerCapabilities.Has(Api.ServerCapabilities.PackPiecesTail))
            return false;
        if (!TryReadNeeds(body, out var need, out var tiles) || !IsTailOnly(need, tiles, id => (decimal)tiles[id].Quantity))
            return false;
        if (!TailFlagAllowedByStockPolicies())
            return false;
        // 2026-12-23 (аудит №7, Д-3): флаг действует на весь чек, а между чтением остатков и оплатой соседняя касса может продать другой товар этого чека —
        // поэтому автофлаг хвоста только когда в чеке, кроме услуг, нет ничего, кроме товаров с этим хвостом (другие товары с остатком — без флага, дальше PIN).
        if (!OnlyTailProducts(need, tiles, id => (decimal)tiles[id].Quantity))
        {
            PosLogger.Log("PAY: хвост пачки — в чеке есть другие товары с остатком — allow_negative_stock не ставится (окно гонки с соседней кассой).", "PAYMENT");
            return false;
        }
        var ids = need.Keys.Where(id => !tiles[id].IsService).ToList();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(ServerStockBudget);
        using var gate = new SemaphoreSlim(Math.Max(1, ServerStockParallel));
        var fresh = new System.Collections.Concurrent.ConcurrentDictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // 2026-12-24 (аудит №10, П2): при products_list_ids — один запрос на весь чек; товара нет в ответе — «сервер не вернул» (флаг не ставится, как и раньше)
            if (await ServerStockBatchFetch(ids, budget.Token).ConfigureAwait(false) is { } batch)
            {
                foreach (var (id, q) in batch)
                    if (double.IsFinite(q))
                        fresh[id] = (decimal)q;
            }
            else
            {
                await Task.WhenAll(ids.Select(async id =>
                {
                    await gate.WaitAsync(budget.Token).ConfigureAwait(false);
                    try
                    {
                        if (await ServerStockFetch(id, budget.Token).ConfigureAwait(false) is { } q && double.IsFinite(q))
                            fresh[id] = (decimal)q;
                    }
                    finally
                    {
                        gate.Release();
                    }
                })).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"PAY: хвост пачки — остатки чека с сервера не прочитаны ({ex.GetType().Name}) — allow_negative_stock не ставится.", "PAYMENT");
            return false;
        }
        if (ids.Any(id => !fresh.ContainsKey(id)))
        {
            PosLogger.Log("PAY: хвост пачки — остаток части товаров чека сервер не вернул — allow_negative_stock не ставится.", "PAYMENT");
            return false;
        }
        var ok = IsTailOnly(need, tiles, id => fresh[id]) && OnlyTailProducts(need, tiles, id => fresh[id]);
        PosLogger.Log(ok
            ? "PAY: хвост пачки подтверждён свежими остатками сервера — allow_negative_stock только на хвост округления."
            : "PAY: хвост пачки — по свежим остаткам сервера нехватка не только хвоста (или её нет) — allow_negative_stock не ставится.", "PAYMENT");
        return ok;
    }

    /// <summary>2026-12-23 (ответ бэкенда #0019a): allow_negative_stock снимает и запреты продажи просроченной партии (expired_batch) и резерва (reserved_stock).
    /// Автофлаг хвоста пачки — только когда эти запреты в магазине не включены: политики settings/stock/ (ServerStock, читаются в фоне) не «block».
    /// Признак политик есть, а политики ещё не прочитаны — флаг не ставится (сервер откажет insufficient_stock, дальше — PIN владельца).</summary>
    internal static bool TailFlagAllowedByStockPolicies() => FlagAllowedByStockPolicies("хвост пачки");

    /// <summary>2026-12-24 (аудит №8, п. 2): автоповтор с allow_negative_stock при включённой «Продавать без остатка» — те же условия, что у хвоста пачки:
    /// сервер мог вернуть только insufficient_stock, а флаг заодно снял бы запрет просрочки/резерва без вопроса. false — без автоповтора: дальше явное решение
    /// владельца/админа или PIN владельца.</summary>
    public static bool AutoRetryFlagAllowed() => FlagAllowedByStockPolicies("автоповтор «Продавать без остатка»");

    /// <summary>2026-12-24 (аудит кассы №9, Б-1): открыто для ручной продажи в минус (владелец/PIN) — там флаг ставится по явному решению, а false значит
    /// «флаг снимет и запрет просрочки/резерва» (в вопросе об этом предупреждаем). <paramref name="log"/> = false — без записи «не ставится» (флаг поставят после вопроса).</summary>
    public static bool FlagAllowedByStockPolicies(string why, bool log = true)
    {
        var policiesExpected = Api.ServerCapabilities.Has(Api.ServerCapabilities.ExpiredSalePolicy) || Api.ServerCapabilities.Has(Api.ServerCapabilities.Reservations);
        if (!policiesExpected)
            return true; // запретов просрочки/резерва у компании нет — флаг их не снимает
        if (ServerStock.CachedPolicies is not { } p)
        {
            if (log)
                PosLogger.Log($"PAY: {why} — политики склада (settings/stock/) ещё не прочитаны — allow_negative_stock не ставится.", "PAYMENT");
            return false;
        }
        if (string.Equals(p.ExpiredSalePolicy, StockPolicies.Block, StringComparison.OrdinalIgnoreCase)
            || string.Equals(p.ReservedSalePolicy, StockPolicies.Block, StringComparison.OrdinalIgnoreCase))
        {
            if (log)
                PosLogger.Log($"PAY: {why} — в магазине запрещена продажа просрочки или резерва (block): allow_negative_stock снял бы запрет — не ставится.", "PAYMENT");
            return false;
        }
        return true;
    }

    /// <summary>2026-12-24 (аудит №10, Б4): итог разбора одной строки тела pos/checkout — общий для <see cref="TryReadNeeds"/>, <see cref="LocalShortage"/> и <see cref="WhyWaitForServerStock"/>.</summary>
    private enum BodyLineError { None, NoProduct, UnknownProduct, BadQty, BadPackage }

    /// <summary>2026-12-24 (аудит №10, Б4): строка тела — товар, его карточка, нужное количество в единицах остатка (пачки / кг) и признаки «штуки из пачки» и «туша».</summary>
    private readonly record struct BodyLine(string ProductId, Models.Pos.CatalogProductTileVm? Tile, decimal Packs, bool Piece, bool Carcass);

    /// <summary>2026-12-24 (аудит №10, Б4): ОДИН разборщик строки тела (product / qty / sale_package → пачки) вместо трёх почти одинаковых копий: правило пересчёта меняется
    /// в одном месте. Карточки кешируются в <paramref name="tiles"/>. <paramref name="packageIdMustMatch"/> — id упаковки строки должен совпасть с упаковкой «поштучно» карточки.
    /// При <see cref="BodyLineError.BadPackage"/> в <paramref name="line"/> — количество без пересчёта (как раньше в <see cref="LocalShortage"/>).</summary>
    private static BodyLineError ReadBodyLine(JsonNode? node, Dictionary<string, Models.Pos.CatalogProductTileVm> tiles, bool packageIdMustMatch, out BodyLine line)
    {
        line = default;
        if (node is not JsonObject obj || obj["product"] is not JsonValue pv || !pv.TryGetValue<string>(out var pid) || string.IsNullOrWhiteSpace(pid))
            return BodyLineError.NoProduct;
        var carcass = obj[QuickCheckoutBody.CarcassIdField] is not null;
        line = new BodyLine(pid, null, 0m, false, carcass);
        if (!tiles.TryGetValue(pid, out var tile))
        {
            if (TileLookup(pid) is not { } found)
                return BodyLineError.UnknownProduct;
            tiles[pid] = tile = found;
        }
        line = line with { Tile = tile };
        if (!decimal.TryParse(obj["qty"]?.ToString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var qty) || qty < 0m)
            return BodyLineError.BadQty;
        line = line with { Packs = qty };
        var spId = obj[QuickCheckoutBody.SalePackageField] is JsonValue sp && sp.TryGetValue<string>(out var s) ? s : null;
        if (string.IsNullOrWhiteSpace(spId))
            return BodyLineError.None;
        if (!Models.Pos.PackStockText.Applies(tile.PieceOption)
            || (packageIdMustMatch && !string.Equals(tile.PieceOption!.Id?.Trim(), spId.Trim(), StringComparison.OrdinalIgnoreCase)))
            return BodyLineError.BadPackage;
        line = line with { Packs = qty / (decimal)tile.PieceOption!.QuantityInPackage, Piece = true };
        return BodyLineError.None;
    }

    /// <summary>2026-12-23: что нужно по каждому товару тела (в пачках / кг) и карточки товаров; false — тело не подходит (нет строк штук из пачки, неизвестный товар или упаковка).</summary>
    private static bool TryReadNeeds(JsonObject body, out Dictionary<string, (decimal Packs, bool Piece)> need, out Dictionary<string, Models.Pos.CatalogProductTileVm> tiles)
    {
        need = new Dictionary<string, (decimal Packs, bool Piece)>(StringComparer.OrdinalIgnoreCase);
        tiles = new Dictionary<string, Models.Pos.CatalogProductTileVm>(StringComparer.OrdinalIgnoreCase);
        if (body["items"] is not JsonArray items || !items.OfType<JsonObject>().Any(l => l[QuickCheckoutBody.SalePackageField] is not null))
            return false; // строк штук из пачки нет — каталог не трогаем
        foreach (var node in items)
        {
            if (ReadBodyLine(node, tiles, packageIdMustMatch: true, out var line) != BodyLineError.None) // 2026-12-24 (аудит №10, Б4): общий разборщик
                return false;
            var prev = need.TryGetValue(line.ProductId, out var p) ? p : (Packs: 0m, Piece: false);
            need[line.ProductId] = (prev.Packs + line.Packs, prev.Piece || line.Piece);
        }
        return true;
    }

    /// <summary>2026-12-23 (аудит №7, Д-3): все товары чека, кроме услуг, — штуки из пачки, которым не хватает именно хвоста (остальных товаров с остатком в чеке нет).</summary>
    private static bool OnlyTailProducts(Dictionary<string, (decimal Packs, bool Piece)> need, Dictionary<string, Models.Pos.CatalogProductTileVm> tiles, Func<string, decimal> stockOf) =>
        need.Where(n => !tiles[n.Key].IsService).All(n => n.Value.Piece && n.Value.Packs > stockOf(n.Key));

    /// <summary>2026-12-23: не хватает только хвоста пачки (меньше полштуки) при остатке <paramref name="stockOf"/>; у остальных товаров остатка хватает.</summary>
    private static bool IsTailOnly(Dictionary<string, (decimal Packs, bool Piece)> need, Dictionary<string, Models.Pos.CatalogProductTileVm> tiles, Func<string, decimal> stockOf)
    {
        var tail = false;
        foreach (var (pid, n) in need)
        {
            var tile = tiles[pid];
            if (tile.IsService)
                continue;
            var stock = stockOf(pid);
            if (n.Packs <= stock)
                continue;
            if (!n.Piece || n.Packs > stock + (decimal)Tolerance(tile.PieceOption))
                return false; // реальная нехватка — тело как раньше, сервер откажет понятным текстом
            tail = true;
        }
        return tail;
    }

    /// <summary>2026-12-23 (аудит №4 кассы, п. 2, Б-2): по МЕСТНОМУ остатку кассы — каких товаров тела pos/checkout не хватает («Кола (есть 1, нужно 3)»). Для предупреждения кассиру,
    /// когда связи нет и чек уходит в очередь без проверки остатка сервером. Штуки из пачки считаются в пачках, допуск полштуки — как <see cref="HasStock"/>. Неизвестный товар и услуги пропускаются.</summary>
    public static IReadOnlyList<string> LocalShortage(JsonObject body)
    {
        var result = new List<string>();
        if (body["items"] is not JsonArray items)
            return result;
        // 2026-12-24 (аудит кассы №11, п. 1, Б-1): товары одной группы туш «общий вес» держат ОДИН общий остаток (у сервера quantity каждого = остаток группы).
        // Раньше нужное складывалось по товару: 6 кг вырезки + 6 кг грудинки при группе 10 кг проходили по отдельности, и без связи чек уходил без предупреждения.
        // Теперь нужное складывается по группе (ключ — наименьший id группы), сравнивается с остатком группы, в тексте — названия всех товаров группы из чека.
        var need = new Dictionary<string, (decimal Packs, List<string> Ids)>(StringComparer.OrdinalIgnoreCase);
        var tiles = new Dictionary<string, Models.Pos.CatalogProductTileVm>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in items)
        {
            // 2026-12-24 (аудит №10, Б4): общий разборщик; неразобранная упаковка — количество без пересчёта, как раньше
            var error = ReadBodyLine(node, tiles, packageIdMustMatch: false, out var line);
            if ((error != BodyLineError.None && error != BodyLineError.BadPackage) || line.Packs <= 0m)
                continue;
            var key = StockGroupKey(line.ProductId);
            if (!need.TryGetValue(key, out var prev))
                prev = (0m, new List<string>());
            if (!prev.Ids.Contains(line.ProductId, StringComparer.OrdinalIgnoreCase))
                prev.Ids.Add(line.ProductId);
            need[key] = (prev.Packs + line.Packs, prev.Ids);
        }
        foreach (var (_, (n, ids)) in need)
        {
            var tile = tiles[ids[0]];
            if (HasStock(tile.Quantity, (double)n, tile.IsService, tile.PieceOption))
                continue;
            var title = string.Join(" + ", ids.Select(id => tiles[id].Title));
            var have = ProductActions.Qty(tile.Quantity);
            var want = ProductActions.Qty((double)n);
            result.Add(Tr.T($"{title} (есть {have}, нужно {want})", $"{title} (бар {have}, керек {want})", $"{title} (have {have}, need {want})",
                $"{title} (var {have}, gerekli {want})", $"{title} (bor {have}, kerak {want})"));
        }
        return result;
    }

    /// <summary>2026-12-24 (аудит кассы №11, п. 1, Б-1): ключ общего остатка товара — у туш «общий вес» наименьший id группы (одинаков для всех её товаров), иначе сам товар.</summary>
    internal static string StockGroupKey(string productId)
    {
        var group = ServerCarcasses.SharedGroupOf(productId);
        return group.Count <= 1 ? productId : group.Min(StringComparer.OrdinalIgnoreCase)!;
    }

    /// <summary>2026-12-23 (аудит №5 кассы, О-1): насколько свежим должен быть местный остаток, чтобы при выключенной «Продавать без остатка» чек ушёл в фон без ожидания сервера.</summary>
    internal static TimeSpan LocalStockMaxAge { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>2026-12-23 (О-1): когда каталог (и остатки) последний раз сверялся с сервером (UTC); для проверок — подменяется.</summary>
    internal static Func<DateTime?> LocalStockSyncedUtc { get; set; } = () => CatalogCacheService.LastSyncTime?.ToUniversalTime();

    /// <summary>2026-12-23 (О-1): товар ведётся по тушам (остаток — у туши, сервер выбирает её сам); для проверок — подменяется.</summary>
    internal static Func<string, bool> IsCarcassProduct { get; set; } = id => ServerCarcasses.HasFor(id);

    /// <summary>2026-12-23 (аудит №5 кассы, О-1): при выключенной «Продавать без остатка» каждый чек ждал ответ сервера до 5 с. Теперь в фон (без ожидания) чек уходит,
    /// если по СВЕЖЕМУ местному остатку (каталог сверен не раньше <see cref="LocalStockMaxAge"/>) хватает всех товаров С ЗАПАСОМ: остаток ≥ нужно + max(2 шт / 1 кг, 25 % нужного).
    /// Сервер ждём, если: остаток на грани или не хватает, каталог не свежий, товар не найден в кассе, туша, комплект, весовой без известного остатка.
    /// Возвращает причину ожидания (для журнала) или null — местного остатка точно хватает.</summary>
    public static string? WhyWaitForServerStock(JsonObject? body)
    {
        if (body?["items"] is not JsonArray items || items.Count == 0)
            return "состав чека не разобран";
        if (LocalStockSyncedUtc() is not { } synced || DateTime.UtcNow - synced > LocalStockMaxAge || synced > DateTime.UtcNow.AddMinutes(5))
            return "остаток кассы не свежий";
        var need = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var tiles = new Dictionary<string, Models.Pos.CatalogProductTileVm>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in items)
        {
            // 2026-12-24 (аудит №10, Б4): общий разборщик строки тела
            var error = ReadBodyLine(node, tiles, packageIdMustMatch: false, out var line);
            if (error == BodyLineError.NoProduct)
                return "строка без товара";
            if (line.Carcass)
                return "туша";
            switch (error)
            {
                case BodyLineError.UnknownProduct: return "товар не найден в кассе";
                case BodyLineError.BadQty: return "количество не разобрано";
                case BodyLineError.BadPackage: return "упаковка не разобрана";
            }
            need[line.ProductId] = (need.TryGetValue(line.ProductId, out var prev) ? prev : 0m) + line.Packs;
        }
        foreach (var (pid, n) in need)
        {
            var tile = tiles[pid];
            if (tile.IsService)
                continue;
            if (tile.IsBundle)
                return "комплект";
            if (IsCarcassProduct(pid))
                return "туша";
            var stock = tile.Available is { } free ? Math.Min(free, tile.Quantity) : tile.Quantity;
            if (!double.IsFinite(stock) || (tile.IsWeighted && stock <= 0))
                return "весовой: остаток неизвестен";
            var margin = Math.Max(tile.IsWeighted ? 1m : 2m, n * 0.25m);
            if ((decimal)stock < n + margin)
                return "остаток на грани";
        }
        return null;
    }

    /// <summary>Добавляет allow_negative_stock в тело pos/checkout. Выключено — тело прежнее. Уже заданное поле не трогает.</summary>
    public static void ApplyTo(JsonObject body)
    {
        if (Enabled && body[BodyField] is null)
            body[BodyField] = true;
    }
}
