using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-10-29, «остатки обновляются очень медленно»: лента изменений каталога раньше вообще не применяла остаток, если включена
/// локальная сеть касс ИЛИ есть хоть один неотправленный офлайн-чек (общий выключатель на все товары). Теперь решение — по товару:
/// остаток из ленты НЕ применяется только к товарам, у которых на этом ПК есть незавершённые операции —
/// (1) в очереди неотправленных офлайн-чеков есть строка этого товара (сервер ещё не знает продажу — остаток «откатился» бы);
/// (2) соседние кассы по локальной сети продали его, а сервер ещё не знает (LanStockAdjuster);
/// (3) остаток товара менялся на этом ПК за последние <see cref="LocalTouchWindow"/> (продажа/возврат/ревизия/приход ушли на сервер, но
///     ответ ленты мог быть построен до того, как сервер их учёл).
/// Остальные товары получают серверный остаток сразу — приход, списание и ревизия владельца доходят до кассы за период ленты (~8 с).
/// Деньги не затрагиваются: это только показ и проверка остатка при продаже.
/// </summary>
public static class FeedStockGuard
{
    /// <summary>Окно «остаток менялся здесь недавно»: за это время запрос продажи/возврата успевает дойти до сервера.</summary>
    public static readonly TimeSpan LocalTouchWindow = TimeSpan.FromSeconds(90);

    /// <summary>2026-11-01 (приёмка 1.17.72, С-5): сколько после отказа сервера чек «Ошибка отправки» ещё защищает остаток своих товаров. Дольше (дни) нельзя:
    /// из ленты терялись бы законные изменения (приход владельца). Потом остаток читается с сервера заново (StockSyncService.ScheduleStockReread).</summary>
    public static readonly TimeSpan FailedBlockWindow = TimeSpan.FromMinutes(10);

    /// <summary>Контрольное ревью: остаток товара держит локальная активность — менялся здесь недавно (<see cref="LocalTouchWindow"/>) или продан соседней кассой по LAN
    /// (сервер ещё не знает). Очередь неотправленных чеков сюда НЕ входит: для неё серверный остаток уменьшается на <see cref="UnsentQuantity"/>.</summary>
    public static bool IsHeldByLocalActivity(string id)
    {
        if (StockSyncService.WasLocallyTouched(id, LocalTouchWindow))
            return true;
        try
        {
            // 2026-12-23 (жалоба «последняя штука — нет в наличии»): чек этого товара сейчас отправляется (Syncing) — сервер мог уже списать его, а запись ещё в очереди:
            // перечитанный «сервер минус неотправленные» вычел бы продажу второй раз (касса показывала меньше, чем на сервере). Ждём окончания отправки.
            if (IsSendingNow(id))
                return true;
            // 2026-12-24 (аудит №8, п. 1): товар есть в неотправленном чеке с битым JSON — его количество не посчитать, «сервер минус неотправленные» завысил бы остаток
            if (IsHeldByBrokenUnsent(id))
                return true;
            return UserPreferences.Instance.LanSyncEnabled
                && Lan.LanStockAdjuster.PendingProductIds().Any(p => string.Equals(p, id, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return true;
        }
    }

    /// <summary>Контрольное ревью: сколько единиц остатка товара продано в неотправленных чеках (очередь + свежие «Ошибка отправки»): сервер о них не знает.</summary>
    public static double UnsentQuantity(string productId)
    {
        var total = 0.0;
        try
        {
            // 2026-12-23 (выкатка сервера 24.12, туши «общий вес»): у товаров одной группы туш сервер отдаёт ОДИН общий остаток — неотправленная продажа любого товара группы
            // уменьшает его у всех. Не туши / старый сервер — группа из одного товара, как раньше.
            // 2026-12-23 (аудит №7, п. 7): количества берутся из снимка очереди (один разбор JSON на изменение очереди), а не из чтения всей очереди на каждый товар.
            var snap = QueueSnapshot();
            foreach (var member in ServerCarcasses.SharedGroupOf(productId))
                if (snap.Unsent.TryGetValue(member, out var qty))
                    total += qty;
            if (snap.Error is { } error)
                PosLogger.Log($"STOCK: неотправленные количества товара {productId} не посчитаны ({error}).", "STOCK");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"STOCK: неотправленные количества товара {productId} не посчитаны ({ex.Message}).", "STOCK");
        }
        return total;
    }

    /// <summary>2026-12-23: в очереди есть чек этого товара в состоянии «Отправляется» (запрос мог уже дойти до сервера).</summary>
    internal static bool IsSendingNow(string productId)
    {
        var snap = QueueSnapshot();
        if (snap.SendingBroken)
            return true; // битый чек в отправке — не знаем, чьи товары: осторожно ждём
        // 2026-12-23 (туши «общий вес»): отправка чека любого товара группы держит общий остаток
        return ServerCarcasses.SharedGroupOf(productId).Any(snap.Sending.Contains);
    }

    /// <summary>2026-12-24 (аудит №8, п. 1): товар (или его группа туш) упомянут в неотправленном чеке, JSON которого не разбирается: сколько в нём продано — неизвестно,
    /// поэтому остаток с сервера к нему не применяем (оставляем кассовый, он уже уменьшен этой продажей).</summary>
    internal static bool IsHeldByBrokenUnsent(string productId)
    {
        var snap = QueueSnapshot();
        return snap.BrokenHeld.Count > 0 && ServerCarcasses.SharedGroupOf(productId).Any(snap.BrokenHeld.Contains);
    }

    // 2026-12-24 (аудит №8, п. 1): id товаров из битого JSON чека — по тексту (product_id, product строкой или product.id). Лучше удержать лишнее, чем завысить остаток.
    private static readonly System.Text.RegularExpressions.Regex BrokenIdRx = new(
        "\"product(?:_id)?\"\\s*:\\s*(?:\\{[^{}]*?\"(?:id|pk|uuid)\"\\s*:\\s*)?\"?(?<id>[A-Za-z0-9-]{1,64})",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    internal static HashSet<string> ProductIdsFromBrokenJson(string? raw)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(raw))
            return ids;
        try
        {
            foreach (System.Text.RegularExpressions.Match m in BrokenIdRx.Matches(raw))
                if (m.Groups["id"].Value is { Length: > 0 } id && !string.Equals(id, "null", StringComparison.OrdinalIgnoreCase))
                    ids.Add(id);
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            // огромный мусор — что успели найти, то и держим
        }
        return ids;
    }

    // ── 2026-12-23 (аудит №7, п. 7): снимок очереди для перечитывания остатков ──
    // Раньше UnsentQuantity и IsSendingNow на КАЖДЫЙ товар читали из SQLite всю очередь и «Ошибки отправки» и разбирали JSON каждого чека
    // (после аварии — сотни чеков × десятки товаров). Теперь снимок строится один раз и живёт, пока очередь не изменилась
    // (DatabaseService.OfflineSalesVersion) и не старше SnapshotMaxAge (окно «свежих» отказов и единицы товара зависят от времени и каталога).
    internal static readonly TimeSpan SnapshotMaxAge = TimeSpan.FromSeconds(5);

    internal sealed record QueueSnap(long Version, string DbPath, DateTime BuiltUtc,
        Dictionary<string, double> Unsent, HashSet<string> Sending, bool SendingBroken, string? Error)
    {
        /// <summary>2026-12-24 (аудит №8, п. 1): товары неотправленных чеков с битым JSON (количество не известно — остаток с сервера не применяем).</summary>
        public HashSet<string> BrokenHeld { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly object SnapGate = new();
    private static QueueSnap? _snap;

    /// <summary>Сколько раз снимок строился заново (только для тестов).</summary>
    internal static int SnapshotBuildsForTests;

    internal static void InvalidateSnapshot()
    {
        lock (SnapGate)
            _snap = null;
    }

    internal static QueueSnap QueueSnapshot()
    {
        var version = DatabaseService.OfflineSalesVersion; // до чтения очереди: запись во время чтения поднимет счётчик, и следующий вызов перестроит снимок
        var dbPath = OfflineDatabase.DatabasePath;
        if (Fresh(version, dbPath) is { } cur)
            return cur;
        // 2026-12-24 (аудит №10, П1): строит снимок один поток — одновременные вызовы (лента и путь оплаты) ждут его и берут готовый, а не читают очередь из SQLite дважды
        lock (BuildGate)
        {
            if (Fresh(version, dbPath) is { } ready)
                return ready;
            var built = BuildSnapshot(version, dbPath);
            lock (SnapGate)
                _snap = built;
            return built;
        }
    }

    private static readonly object BuildGate = new();

    private static QueueSnap? Fresh(long version, string dbPath)
    {
        lock (SnapGate)
            return _snap is { } cur && cur.Version == version && string.Equals(cur.DbPath, dbPath, StringComparison.Ordinal)
                && DateTime.UtcNow - cur.BuiltUtc < SnapshotMaxAge ? cur : null;
    }

    private static QueueSnap BuildSnapshot(long version, string dbPath)
    {
        Interlocked.Increment(ref SnapshotBuildsForTests);
        var unsent = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var brokenHeld = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? error = null;
        try
        {
            foreach (var entry in OfflinePendingSalesStore.LoadPendingForSync().Concat(OfflineDatabase.LoadByStatus([OfflineSaleEntry.Failed])
                         .Where(e => !e.IsAutonomous && DateTimeOffset.Now - (e.LastAttemptAt ?? e.CreatedAt) < FailedBlockWindow)))
            {
                if (entry.CheckoutCompleted)
                    continue; // 2026-12-23: сервер уже провёл этот чек (запись ещё не закрыта) — его продажа уже в серверном остатке, второй раз не вычитаем
                // 2026-12-24 (аудит №8, п. 1): раньше один try на всю очередь — битый чек обрывал подсчёт, и все следующие чеки не вычитались (остаток завышался).
                // Теперь ошибка разбора — на каждый чек отдельно: остальные считаются, товары битого чека держатся (IsHeldByBrokenUnsent).
                try
                {
                    using var doc = JsonDocument.Parse(entry.CartJson);
                    foreach (var line in CartDisplayHelper.EnumerateItems(doc.RootElement))
                        if (CartDisplayHelper.TryProductId(line) is { Length: > 0 } lineProduct)
                            unsent[lineProduct] = (unsent.TryGetValue(lineProduct, out var prev) ? prev : 0)
                                                  + CartDisplayHelper.LineQuantityInStockUnits(line, CatalogCacheService.FindProductById(lineProduct) /* 2026-12-22 (аудит В-6): индекс по id */);
                }
                catch (JsonException ex)
                {
                    var ids = ProductIdsFromBrokenJson(entry.CartJson);
                    brokenHeld.UnionWith(ids);
                    PosLogger.LogThrottled("feed-unsent-broken-" + entry.Id,
                        $"STOCK: чек {entry.Id} в очереди не читается (битый JSON: {ex.Message}) — его не вычитаем; остаток с сервера не применяем к его товарам ({ids.Count}).", "WARNING");
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex.Message; // очередь не прочитана — посчитанное до сбоя остаётся
        }

        var sending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var broken = false;
        try
        {
            foreach (var entry in OfflineDatabase.LoadByStatus([OfflineSaleEntry.Syncing]))
            {
                try
                {
                    using var doc = JsonDocument.Parse(entry.CartJson);
                    foreach (var line in CartDisplayHelper.EnumerateItems(doc.RootElement))
                        if (CartDisplayHelper.TryProductId(line) is { Length: > 0 } id)
                            sending.Add(id);
                }
                catch (JsonException)
                {
                    broken = true;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            broken = true; // очередь не прочитана — осторожно: «отправляется»
            error ??= ex.Message;
        }
        return new QueueSnap(version, dbPath, DateTime.UtcNow, unsent, sending, broken, error) { BrokenHeld = brokenHeld };
    }

    /// <summary>Строит предикат «остаток этого товара из ленты применять можно» на один проход ленты (очередь и журнал LAN читаются один раз).</summary>
    public static Func<string, bool> Create()
    {
        HashSet<string> blocked = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            // 2026-11-01 (расследование «остаток не меняется», П-3): и чеки, которые сервер отклонил (статус Failed, ждут решения; автономные закрытые
            // не считаем) — сервер о такой продаже не знает, и серверный остаток из ленты откатил бы плитку, пока чек не решён («Удалить»/«Провести»).
            var unsent = OfflinePendingSalesStore.LoadPendingForSync().Concat(OfflineDatabase.LoadByStatus([OfflineSaleEntry.Failed]).Where(e => !e.IsAutonomous && DateTimeOffset.Now - (e.LastAttemptAt ?? e.CreatedAt) < FailedBlockWindow));
            foreach (var entry in unsent)
            {
                try
                {
                    using var doc = JsonDocument.Parse(entry.CartJson);
                    foreach (var line in CartDisplayHelper.EnumerateItems(doc.RootElement))
                        if (CartDisplayHelper.TryProductId(line) is { Length: > 0 } id)
                            foreach (var member in ServerCarcasses.SharedGroupOf(id)) // 2026-12-23 (туши «общий вес»): общий остаток группы держат все её товары
                                blocked.Add(member);
                }
                catch (JsonException)
                {
                    // 2026-12-23 (вопрос бэкенда №19, нагрузка): раньше чек с битым JSON блокировал остаток ВСЕХ товаров ленты — и каждый пропуск ставил перечитывание
                    // карточки (до 100 запросов products/{id}/ каждые 2–3 минуты, пока чек в очереди).
                    // 2026-12-24 (аудит №8, п. 1): но и «не держать ничего» завышало остаток его товаров. Держим товары, чьи id видны в тексте чека; WARNING в журнал.
                    var ids = ProductIdsFromBrokenJson(entry.CartJson);
                    foreach (var id in ids)
                        foreach (var member in ServerCarcasses.SharedGroupOf(id))
                            blocked.Add(member);
                    PosLogger.LogThrottled("feed-guard-broken-" + entry.Id, $"STOCK: чек {entry.Id} в очереди не читается (битый JSON) — держим остаток его товаров по тексту чека ({ids.Count}).", "WARNING");
                }
            }

            if (UserPreferences.Instance.LanSyncEnabled)
                foreach (var id in Lan.LanStockAdjuster.PendingProductIds())
                    blocked.Add(id);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 2026-12-23 (№19): раньше — «не применять ни одного остатка» (и перечитывание карточек всех товаров страницы). Теперь держим уже собранное
            // и всё, что менялось здесь недавно; WARNING в журнал.
            PosLogger.LogThrottled("feed-guard-build", $"STOCK: защита остатка ленты построена не полностью ({ex.Message}) — держим недавно изменённые здесь товары.", "WARNING");
        }

        return id => !blocked.Contains(id) && !StockSyncService.WasLocallyTouched(id, LocalTouchWindow);
    }
}
