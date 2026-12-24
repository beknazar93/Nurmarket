namespace NurMarketKassa.Services;

public static class OfflinePendingSalesStore
{
    private static readonly object UpdateGate = new();
    public static List<OfflineSaleEntry> LoadAll() => OfflineDatabase.LoadAll();

    public static void SaveAll(List<OfflineSaleEntry> items)
    {
        OfflineDatabase.SaveAll(items);
        InvalidatePendingCache(); // 2026-11-01 (Н-02)
    }

    /// <summary>2026-10-29: чек поставлен в очередь — SyncService досылает его почти сразу (если есть связь), а не ждёт очередного такта.</summary>
    public static event Action? Appended;

    public static void Append(OfflineSaleEntry entry)
    {
        // 2026-11-13 (Н-1): учебный режим — в очередь ничего не пишется (страховка: учебная оплата сюда и не доходит).
        if (TrainingMode.IsActive)
        {
            PosLogger.Log("Учебный режим: запись чека в офлайн-очередь отклонена.", "TRAINING");
            return;
        }
        // 2026-11-05 (аудит №3, Н2-04): счётчик «В очереди» в пути оплаты без сети перечитывал всю очередь из базы после КАЖДОГО чека (сброс кэша). Если до записи кэш был верным
        // (версия совпадала) и никто другой очередь не менял, добавленный чек просто прибавляется к числу — кэш остаётся верным, база не читается. Срок жизни кэша — от настоящего чтения.
        var versionBefore = Volatile.Read(ref _pendingVersion);
        var cachedBefore = Volatile.Read(ref _pendingCache);
        OfflineDatabase.Append(entry);
        InvalidatePendingCache(); // 2026-11-01 (Н-02)
        if (cachedBefore is not null && cachedBefore.Version == versionBefore && Volatile.Read(ref _pendingVersion) == versionBefore + 1
            && Environment.TickCount64 - cachedBefore.AtMs is >= 0 and < 60_000)
            Volatile.Write(ref _pendingCache, new PendingCountCache(cachedBefore.Value + (IsPendingLike(entry) ? 1 : 0), versionBefore + 1, cachedBefore.AtMs));
        PosLogger.Log($"OFFLINE queue append: id={entry.Id}, receipt={entry.CreatedAt:yyyyMMdd-HHmmss}", "OFFLINE");
        try { Appended?.Invoke(); }
        catch (Exception ex) { PosLogger.Log($"OFFLINE: обработчик постановки в очередь не отработал: {ex.Message}", "WARNING"); }
    }

    /// <summary>Статусы, которые вообще могут оказаться "ждущими" — ими же фильтруется выборка в
    /// SQL, чтобы не разбирать JSON уже выгруженных продаж. Признак автономности живёт внутри
    /// json_data (колонки под него нет), поэтому его по-прежнему проверяет <see cref="IsPendingLike"/>
    /// уже в памяти — но только на этой короткой выборке, а не на всей таблице.</summary>
    private static readonly string[] PendingStatuses = [OfflineSaleEntry.PendingSync, OfflineSaleEntry.Syncing];

    // 2026-10-29: в счётчик «В очереди» входят и операции без связи (возврат, оплата долга) — владелец видит всё, что ещё не дошло до сервера.
    public static int PendingCount => SalesPendingCount(0) + SafeOpsCount(() => OfflineOperationsStore.PendingCount);

    /// <summary>2026-11-01 (Н-02, аудит «10 из 10»): число ждущих чеков считалось полным разбором JSON всех ждущих записей при КАЖДОМ чтении
    /// (5 000 чеков — 262 мс; подсказка индикатора читала это на UI-потоке каждые 20 с, а досылка — после каждого чека, 85 % времени досылки).
    /// Теперь результат запоминается: любая запись очереди через это хранилище сбрасывает его, плюс страховка по времени (5 с).
    /// Схема базы не меняется.</summary>
    private sealed record PendingCountCache(int Value, int Version, long AtMs);

    private static PendingCountCache? _pendingCache;
    private static int _pendingVersion;

    private static void InvalidatePendingCache() => Interlocked.Increment(ref _pendingVersion);

    /// <summary>Ждущих чеков (без операций «возврат/долг без связи»). <paramref name="maxAgeMs"/> &gt; 0 — можно вернуть значение не старше этого срока,
    /// даже если очередь менялась (подсказка в шапке, шаги досылки: точность до секунды не нужна, а UI-поток не ждёт базу).</summary>
    private static int SalesPendingCount(int maxAgeMs)
    {
        var version = Volatile.Read(ref _pendingVersion);
        var cached = Volatile.Read(ref _pendingCache);
        if (cached is not null)
        {
            var age = Environment.TickCount64 - cached.AtMs;
            if (age >= 0 && (age < maxAgeMs || (cached.Version == version && age < 5000)))
                return cached.Value;
        }

        var value = OfflineDatabase.LoadByStatus(PendingStatuses).Count(IsPendingLike);
        Volatile.Write(ref _pendingCache, new PendingCountCache(value, version, Environment.TickCount64));
        return value;
    }

    /// <summary>2026-11-01 (Н-02): то же число, но допускает значение старше изменений очереди на <paramref name="maxAgeMs"/> мс — для UI-потока и частых вызовов.</summary>
    public static int PendingCountCached(int maxAgeMs) => SalesPendingCount(maxAgeMs) + SafeOpsCount(() => OfflineOperationsStore.PendingCount);

    // 2026-11-06: В5 24.2 — считаем в SQL (COUNT по индексу статуса), а не разбором JSON всех продаж за всё время работы кассы.
    public static int SyncedCount => OfflineDatabase.CountByStatus([OfflineSaleEntry.Synced]);

    /// <summary>2026-11-06: В5 24.2 — очередь без доставленных на сервер продаж (JSON выгруженных не разбирается). Для вызывающих, которым нужны только
    /// ждущие, отклонённые и «в отправке»: вместо <see cref="LoadAll"/> с последующим отсевом по статусу.</summary>
    public static List<OfflineSaleEntry> LoadAllUnsynced() => OfflineDatabase.LoadAllExceptStatus(OfflineSaleEntry.Synced);

    // 2026-10-29 (аварийный аудит кассы, п. 8): считается и показывается в шапке («Отклонено: M»), поэтому выборка по статусу, а не вся таблица.
    // 2026-12-23 (аудит №3 кассы, Б-8): + записи очереди в карантине (не читаются) — красная плашка «Отклонено» и «Неотправленное» их показывают, а не только журнал.
    public static int FailedCount => OfflineDatabase.LoadByStatus([OfflineSaleEntry.Failed]).Count(s => !s.IsAutonomous) + SafeOpsCount(() => OfflineOperationsStore.FailedCount)
        + SafeOpsCount(QuarantinedCount);

    /// <summary>2026-12-23 (аудит №3 кассы, Б-8): записи очереди, которые касса не может прочитать (карантин) и которые ещё лежат в базе.</summary>
    public static int QuarantinedCount() => DatabaseService.Instance.CountQuarantinedOfflineSales();

    private static int SafeOpsCount(Func<int> count)
    {
        try { return count(); }
        catch (Exception ex) { PosLogger.Log($"OFFLINE: счётчик операций без связи не прочитан: {ex.Message}", "WARNING"); return 0; }
    }

    /// <summary>2026-10-29: чеки «в долг», оформленные без связи, по клиенту — для долга клиента в кэше, пока они не дошли до сервера.
    /// includeRejected — считать и отклонённые («Требует проверки»): они могут вернуться в очередь.</summary>
    public static IReadOnlyList<OfflineSaleEntry> LoadDebtSalesForClient(string clientId, bool includeRejected)
    {
        var statuses = includeRejected
            ? new[] { OfflineSaleEntry.PendingSync, OfflineSaleEntry.Syncing, OfflineSaleEntry.Failed }
            : PendingStatuses;
        return OfflineDatabase.LoadByStatus(statuses)
            .Where(e => e.OfflineDebt && !e.IsAutonomous && string.Equals(e.ClientId, clientId, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>2026-12-06 (аудит 06.12, дыра №1): чек, который сервер НЕ принял (статус «Ошибка отправки» / «Требует проверки»), но деньги покупателем уже отданы и лежат в ящике.
    /// Такие чеки раньше выпадали из «должно быть в ящике», из итогов смены без связи и из предупреждения при закрытии смены. Проведённые на сервере (CheckoutCompleted),
    /// автономные и закрытые вручную без отправки (у них статус Synced) сюда не входят.</summary>
    /// <summary>2026-12-07 (аудит 07.12, дыра №1): состояние «отклонён сервером» (точно НЕ проведён) отделено от «исход неизвестен» (<see cref="IsOutcomeUnknown"/>) — второй мог быть проведён.</summary>
    public static bool IsRejectedNotAccepted(OfflineSaleEntry entry) =>
        IsFailedUnsettled(entry) && !IsOutcomeUnknown(entry);

    private static bool IsFailedUnsettled(OfflineSaleEntry entry) =>
        string.Equals(entry.Status, OfflineSaleEntry.Failed, StringComparison.OrdinalIgnoreCase)
        && !entry.IsAutonomous && !entry.CheckoutCompleted && entry.ClosedWithoutSendAt is null;

    /// <summary>2026-12-07 (аудит 07.12, дыра №1; ревью денег): «Требует проверки», и исход отправки по-настоящему не определён — сервер мог провести продажу, а ответ не получен (обрыв/таймаут, 409 idempotency_conflict,
    /// сервер так и не подтвердил оплату корзины). Только по ЯВНОЙ отметке <see cref="OfflineSaleEntry.OutcomeUnknown"/>: следы отправки старого пути (<see cref="HasSendMark"/>) сами по себе ничего не значат —
    /// их оставляет и ясный отказ сервера (400 «корзина не оплачена», 409 total_mismatch), такой чек «отклонён». Неизвестный чек: наличные не прибавляются к остатку смены (иначе дважды),
    /// закрытие смены не утверждает «в Z не будет», а говорит «возможно проведён — проверьте на сайте».</summary>
    public static bool IsOutcomeUnknown(OfflineSaleEntry entry) =>
        IsFailedUnsettled(entry) && entry.OutcomeUnknown;

    /// <summary>2026-12-07 (ревью денег): у записи остались следы отправки (старый путь: корзина/checkout, пакет). Для «отклонённого» чека это лишь повод не обещать «в Z не будет»: отказ сервера мог быть
    /// не по всей цепочке, поэтому в закрытии смены такой чек назван нейтрально — «проверьте на сайте».</summary>
    public static bool HasSendMark(OfflineSaleEntry entry) =>
        entry.CheckoutSubmittedAt is not null || !string.IsNullOrWhiteSpace(entry.SyncCartId) || entry.BatchCheckoutAttempted;

    /// <summary>2026-12-06: отклонённые сервером чеки смены <paramref name="shiftId"/> (см. <see cref="IsRejectedNotAccepted"/>).</summary>
    public static IReadOnlyList<OfflineSaleEntry> LoadRejectedForShift(string? shiftId) => LoadFailedForShift(shiftId, IsRejectedNotAccepted);

    /// <summary>2026-12-07: чеки смены <paramref name="shiftId"/> с неизвестным исходом (см. <see cref="IsOutcomeUnknown"/>).</summary>
    public static IReadOnlyList<OfflineSaleEntry> LoadOutcomeUnknownForShift(string? shiftId) => LoadFailedForShift(shiftId, IsOutcomeUnknown);

    private static IReadOnlyList<OfflineSaleEntry> LoadFailedForShift(string? shiftId, Func<OfflineSaleEntry, bool> predicate)
    {
        if (string.IsNullOrWhiteSpace(shiftId))
            return [];
        return OfflineDatabase.LoadByStatus([OfflineSaleEntry.Failed])
            .Where(e => predicate(e) && string.Equals(e.ShiftId, shiftId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.CreatedAt)
            .ToList();
    }

    public static IReadOnlyList<OfflineSaleEntry> LoadPendingForSync() =>
        OfflineDatabase.LoadByStatus(PendingStatuses)
            .Where(IsPendingLike)
            .OrderBy(x => x.CreatedAt)
            .ToList();

    public static OfflineSaleEntry? TryGetById(string id) => OfflineDatabase.TryGetById(id);

    public static void Update(string id, Action<OfflineSaleEntry> update)
    {
        lock (UpdateGate)
        {
            var entry = TryGetById(id);
            if (entry == null)
                return;
            update(entry);
            OfflineDatabase.UpdateEntry(entry);
            InvalidatePendingCache(); // 2026-11-01 (Н-02)
        }
    }

    /// <summary>2026-12-22 (аудит №2, Б-1): отметка «Отправляется» — только если запись под замком ещё ждёт отправки. Проход берёт снимок очереди заранее;
    /// чек, который за это время очистили без отправки (Synced + ClosedWithoutSendAt), провели или удалили, больше не уходит на сервер. false — не слать.</summary>
    public static bool MarkSyncing(string id) => TryClaimForSend(id, entry =>
    {
        entry.Status = OfflineSaleEntry.Syncing;
        entry.LastError = null;
    });

    /// <summary>2026-12-22 (аудит №2, Б-1): «взять чек в отправку» — перечитать запись под <c>UpdateGate</c>, проверить, что она всё ещё в очереди
    /// (ждёт или отправляется, не автономная, не закрыта без отправки), отметить <paramref name="mark"/> и время попытки. false — чек слать нельзя.</summary>
    public static bool TryClaimForSend(string id, Action<OfflineSaleEntry> mark)
    {
        lock (UpdateGate)
        {
            var entry = TryGetById(id);
            if (entry == null || !IsPendingLike(entry) || entry.ClosedWithoutSendAt is not null)
                return false;
            mark(entry);
            entry.LastAttemptAt = DateTimeOffset.Now;
            OfflineDatabase.UpdateEntry(entry);
            InvalidatePendingCache();
            return true;
        }
    }

    public static void MarkSynced(string id, string? saleId = null)
    {
        // 2026-10-29 (ревью, В-1): серверный id чека записывается в карту ДО отметки «Synced» и ДО снятия записи из очереди; ошибка записи карты не глотается —
        // чек остаётся в очереди (повтор вернёт «replayed»), а зависимый возврат не зависает навсегда.
        var knownServerId = !string.IsNullOrWhiteSpace(saleId) ? saleId : TryGetById(id)?.SyncedSaleId;
        OfflineOperationsStore.NoteSaleSynced(id, knownServerId);
        OfflineSaleEntry? snapshot = null;
        Update(id, entry =>
        {
            entry.Status = OfflineSaleEntry.Synced;
            entry.SyncedAt = DateTimeOffset.Now;
            entry.LastAttemptAt = entry.SyncedAt;
            entry.LastError = null;
            if (!string.IsNullOrWhiteSpace(saleId))
                entry.SyncedSaleId = saleId.Trim();
            snapshot = entry;
        });

        // 2026-10-29 (возврат / оплата долга без связи): чек очереди ушёл — запоминаем его серверный id (по нему отправятся возврат и оплата долга),
        // долг клиента в кэше становится подтверждённым, график долга уходит на сервер. Любой сбой здесь — только в журнал: чек уже на сервере.
        try
        {
            if (snapshot is { IsAutonomous: false } sold)
            {
                RememberSyncedSaleForReturns(sold, saleId ?? sold.SyncedSaleId);
                // 2026-12-03: скидка отчёта смены, история продаж, баллы, «в убыток», допродажа, серийники — с временной ссылки на номер продажи
                if (!string.IsNullOrWhiteSpace(knownServerId))
                    QueuedSaleRef.Relink(id, knownServerId!);
            }
            if (snapshot is { OfflineDebt: true } debt)
            {
                OfflineClientCache.ApplyConfirmed(debt.ClientId, debt.Id, debt.DebtAmount);
                ApplyDebtScheduleAfterSync(debt, saleId ?? debt.SyncedSaleId);
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"OFFLINE: после отправки чека {id} не обновлены связанные данные (карта чеков/долг клиента): {ex.Message}", "WARNING");
        }
    }

    /// <summary>2026-10-29: чек очереди ушёл на сервер — касса запоминает его (итог, оплата, строки) в журнале возвратов под серверным id, как для чека, проведённого
    /// со связью: возврат по нему можно оформить и без связи (запись очереди после отправки удаляется, а строк чека больше нигде нет).</summary>
    private static void RememberSyncedSaleForReturns(OfflineSaleEntry entry, string? serverSaleId)
    {
        if (string.IsNullOrWhiteSpace(serverSaleId))
            return;
        var snap = OfflineRefundPlanner.FromQueueEntry(entry);
        if (snap is null)
            return;
        var id = serverSaleId!.Trim();
        SaleReturnLedger.RememberPayment(id, snap.Total, snap.Method, snap.PaidCash, snap.PaidNonCash, null, null, snap.LinesTotal, entry.CreatedAt,
            clientName: entry.DebtClientName, clientPhone: entry.DebtClientPhone, shiftId: entry.ShiftId); // 2026-10-30: смена — для Z-отчёта без связи
        SaleReturnLedger.RememberLinesIfMissing(id,
            snap.Lines.Select(l => new SaleLedgerLine { LineId = l.Key, Name = l.Name, Quantity = l.Quantity, UnitPrice = l.UnitPrice, Total = l.LineTotal }).ToList(),
            snap.LinesTotal, entry.CreatedAt);
        SaleReturnLedger.RememberPackLines(id, ReturnLinePack.FromCart(entry.CartJson)); // 2026-12-22 (аудит Д-1): штуки/пачки строк — для возврата
    }

    private static void ApplyDebtScheduleAfterSync(OfflineSaleEntry entry, string? saleId)
    {
        if (string.IsNullOrWhiteSpace(entry.DebtScheduleJson) || string.IsNullOrWhiteSpace(saleId) || string.IsNullOrWhiteSpace(entry.ClientId))
            return;
        try
        {
            var plan = System.Text.Json.JsonSerializer.Deserialize<NurMarketKassa.Core.Contracts.DebtSchedulePlan>(entry.DebtScheduleJson);
            if (plan is null)
                return;
            var clientId = entry.ClientId!;
            var sale = saleId!;
            // Как и после обычной продажи в долг: график ставится отдельным запросом, ошибки — только в журнал (DebtDueDateSync).
            Task.Run(() => DebtDueDateSync.ApplyAsync(clientId, sale, plan)).FireAndForget("очередь продаж: срок долга"); // 2026-12-17
        }
        catch (Exception ex)
        {
            PosLogger.Log($"OFFLINE: график долга чека {entry.Id} не разобран: {ex.Message}", "WARNING");
        }
    }

    /// <summary>Возвращает отклонённые чеки в очередь на выгрузку.
    ///
    /// До 2026-09-23 выхода из статуса failed не было вообще: MarkFailed(retryable: false)
    /// ставил его, LoadPendingForSync такие записи не выбирал, и ни одна строка кода их оттуда
    /// не доставала. Отказ сервера один раз — и деньги взяты, а продажи в NurCRM нет никогда,
    /// причём молча. Отказ бывает и временным по сути (товар удалили на сайте, а потом вернули),
    /// поэтому решение о повторе принимает владелец кнопкой, а не автоматика: молча повторять
    /// то, что сервер уже отверг, — прямой путь к дублям.</summary>
    /// <returns>Сколько чеков вернулось в очередь.</returns>
    public static int RequeueFailed()
    {
        var failed = OfflineDatabase.LoadByStatus([OfflineSaleEntry.Failed]);
        var count = 0;
        foreach (var entry in failed)
        {
            // Уже проведённые на сервере не трогаем: их повтор и есть дубль.
            if (entry.CheckoutCompleted)
                continue;
            // 2026-11-01: «старше 7 суток» сервер снова отклонит (и владельцу уйдёт второе оповещение) — такие чеки проводятся только кнопкой «Провести по PIN владельца».
            if (entry.TooOldForServer)
                continue;

            Update(entry.Id, e =>
            {
                e.Status = OfflineSaleEntry.PendingSync;
                e.LastError = null;
                e.ReviewNeeded = false;
                e.OutcomeUnknown = false; // 2026-12-07: повтор тем же ключом сам выяснит исход
                // 2026-10-29 (аварийный аудит кассы, п. 4 и 8): новый круг — счётчик отложений и признак оповещения владельца заново.
                e.ReplayDeferrals = 0;
                e.OwnerNotified = false;
                e.AutoRetries = 0;
            });
            count++;
        }

        if (count > 0)
            PosLogger.Log($"OFFLINE: {count} отклонённых чек(ов) возвращены в очередь вручную.", "OFFLINE");

        return count;
    }

    /// <summary>2026-10-29: кнопка «Повторить отправку» в «Истории чеков» — один чек из «Ошибки отправки» обратно в очередь (то же, что
    /// <see cref="RequeueFailed"/>, но по одному). false — чека нет, он не в «Ошибке отправки» или уже проведён на сервере.</summary>
    public static bool RequeueFailedById(string id)
    {
        var entry = TryGetById(id);
        if (entry == null || entry.IsAutonomous || entry.CheckoutCompleted
            || !string.Equals(entry.Status, OfflineSaleEntry.Failed, StringComparison.OrdinalIgnoreCase))
            return false;

        Update(id, e =>
        {
            e.Status = OfflineSaleEntry.PendingSync;
            e.ReplayDeferrals = 0;
            e.OwnerNotified = false;
            e.AutoRetries = 0;
            e.ReviewNeeded = false;
            e.OutcomeUnknown = false; // 2026-12-07: повтор тем же ключом сам выяснит исход
        });
        PosLogger.Log($"OFFLINE: чек {id} возвращён в очередь кнопкой «Повторить отправку».", "OFFLINE");
        return true;
    }

    /// <summary>2026-10-29 (жалоба «чеки сами не уходят при возвращении связи»): «Ошибка отправки» раньше была тупиком — только руками из
    /// «Некорректных чеков». Теперь касса сама возвращает такой чек в очередь до трёх раз (паузы 3 мин / 15 мин / 1 час, см.
    /// <see cref="ReplayErrorPolicy"/>): повтор безопасен — досылка идёт тем же ключом, проведённую продажу сервер вернёт как повтор, а не
    /// создаст вторую. «Требует проверки» (неясно, прошла ли оплата) и проведённые чеки не трогаем. Причина прошлого отказа остаётся в записи
    /// до следующей попытки.</summary>
    /// <returns>Сколько чеков возвращено в очередь.</returns>
    public static int AutoRequeueFailed(int needsReviewDeferrals)
    {
        var count = 0;
        var now = DateTimeOffset.Now;
        foreach (var entry in OfflineDatabase.LoadByStatus([OfflineSaleEntry.Failed]))
        {
            if (entry.IsAutonomous || entry.CheckoutCompleted)
                continue;

            // 2026-10-29: «Требует проверки» (долг без связи: лимит, клиент удалён…) сам не повторяется — решает человек кнопкой.
            if (entry.ReviewNeeded)
                continue;

            // 2026-10-29 (приёмка 1.17.65, Б-1): старый чек (старше суток или из закрытой смены) молча не повторяем — остаётся
            // «Ошибкой отправки»; один раз дописываем пояснение, дальше решает человек кнопкой «Повторить отправку».
            if (IsStaleForAutoRetry(entry, now))
            {
                if (entry.AutoRetries < ReplayErrorPolicy.AutoRetryDelays.Length
                    && entry.LastError?.Contains(StaleNoteMarker, StringComparison.Ordinal) != true)
                {
                    var note = StaleNote;
                    Update(entry.Id, e => e.LastError = string.IsNullOrWhiteSpace(e.LastError) ? note : e.LastError.Trim() + " " + note);
                }
                continue;
            }

            if (!ReplayErrorPolicy.ShouldAutoRequeue(entry.AutoRetries, entry.LastAttemptAt ?? entry.CreatedAt, now,
                    entry.CheckoutCompleted, entry.ReplayDeferrals, needsReviewDeferrals,
                    entry.CreatedAt, entry.CheckoutSubmittedAt, IsShiftClosed(entry)))
                continue;

            // Не больше одного чека за проход: пачка отклонённых чеков не занимает очередь разом.
            if (count >= ReplayErrorPolicy.AutoRetryMaxPerPass)
                break;

            Update(entry.Id, e =>
            {
                e.Status = OfflineSaleEntry.PendingSync;
                e.AutoRetries++;
                e.OutcomeUnknown = false; // 2026-12-07: повтор тем же ключом сам выяснит исход
            });
            count++;
        }

        if (count > 0)
            PosLogger.Log($"OFFLINE: {count} чек(ов) из «Ошибки отправки» возвращены в очередь автоматически.", "OFFLINE");

        return count;
    }

    private const string StaleNoteMarker = "[авто-стоп]";

    private static string StaleNote => StaleNoteMarker + " " + Tr.T(
        "Автоповтор не выполнен: чек старше суток или из закрытой смены. Проверьте, нет ли такой продажи на сервере, и нажмите «Повторить отправку».",
        "Автоматтык кайталоо жасалган жок: чек бир суткадан эски же жабылган сменадан. Серверде мындай сатуу жок экенин текшерип, «Жөнөтүүнү кайталоо» баскычын басыңыз.",
        "Automatic retry skipped: the receipt is over a day old or from a closed shift. Check that the sale is not on the server, then press “Retry sending”.",
        "Otomatik tekrar yapılmadı: fiş bir günden eski veya kapalı vardiyadan. Satışın sunucuda olmadığını kontrol edip «Göndermeyi tekrarla» düğmesine basın.",
        "Avtomatik qayta urinish bajarilmadi: chek bir kundan eski yoki yopilgan smenadan. Sotuv serverda yo'qligini tekshirib, «Yuborishni takrorlash» tugmasini bosing.");

    /// <summary>2026-10-29 (Б-1): смена чека известна и уже не текущая (закрыта). Неизвестная смена (нет id или нет открытой смены) — не «закрыта».</summary>
    private static bool IsShiftClosed(OfflineSaleEntry entry)
    {
        var shiftId = entry.ShiftId;
        if (string.IsNullOrWhiteSpace(shiftId))
            return false;
        if (shiftId.StartsWith("offline-closed-", StringComparison.OrdinalIgnoreCase))
            return true;
        var active = PosApp.ActiveShiftId;
        return !string.IsNullOrWhiteSpace(active) && !string.Equals(active, shiftId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>2026-10-29 (Б-1): чек не годится для автоповтора (старше суток или из закрытой смены) — окно «История чеков» по этому признаку
    /// пишет «автоповтора не будет», а не «касса попробует ещё раз».</summary>
    public static bool IsStaleForAutoRetry(OfflineSaleEntry entry, DateTimeOffset? now = null) =>
        !ReplayErrorPolicy.IsFreshForAutoRetry(entry.CreatedAt, entry.CheckoutSubmittedAt, now ?? DateTimeOffset.Now, IsShiftClosed(entry));

    /// <param name="errorCodes">2026-12-23 (аудит №6, Н-2): коды отказа сервера (<see cref="ServerErrorCodes.AllCodes"/>); null — кодов нет, прежние стираются.</param>
    public static void MarkFailed(string id, string error, bool retryable, bool outcomeUnknown = false, IEnumerable<string>? errorCodes = null)
    {
        var codes = errorCodes?.ToList();
        Update(id, entry =>
        {
            entry.LastErrorCodes = codes is { Count: > 0 } ? codes : null; // 2026-12-23 (аудит №6, Н-2)
            entry.Status = retryable ? OfflineSaleEntry.PendingSync : OfflineSaleEntry.Failed;
            // 2026-12-07 (аудит 07.12, дыра №1; ревью денег): отметка ставится только при реально неопределённом исходе, а ясный отказ сервера её снимает — «отклонён», а не «возможно проведён»
            entry.OutcomeUnknown = outcomeUnknown && !retryable;
            // 2026-10-29: «в долг» без связи, отклонённый сервером, — «Требует проверки» (не «Ошибка отправки»): автоповтора нет, решает человек.
            // 2026-12-03: и чек фоновой отправки (покупатель уже ушёл) — отказ сервера по существу = «Требует проверки» с действиями, а не тихая «Ошибка отправки».
            if (!retryable && (entry.OfflineDebt || entry.BackgroundSend))
                entry.ReviewNeeded = true;
            entry.LastAttemptAt = DateTimeOffset.Now;
            entry.LastError = string.IsNullOrWhiteSpace(error) ? "Неизвестная ошибка синхронизации." : error.Trim();
        });
    }

    /// <summary>2026-10-30: закрыть отклонённый чек без отправки: статус Synced (очередь и счётчики его не считают), запись и причина остаются.
    /// false — чека нет или он не «Ошибка отправки» (ждущие и проведённые не закрываем).</summary>
    public static bool CloseWithoutSending(string id, string reason)
    {
        var entry = TryGetById(id);
        if (entry == null || entry.IsAutonomous || !string.Equals(entry.Status, OfflineSaleEntry.Failed, StringComparison.OrdinalIgnoreCase))
            return false;
        Update(id, e =>
        {
            e.Status = OfflineSaleEntry.Synced;
            e.ClosedWithoutSendAt = DateTimeOffset.Now;
            e.ClosedReason = reason;
            e.ReviewNeeded = false;
            e.CartJson = StripPromoCode(e.CartJson); // 2026-12-11 (раунд 4): закрытый без отправки чек не хранит полный код купона (купон не погашен и ещё может действовать)
        });
        PosLogger.Log($"OFFLINE: чек {id} закрыт без отправки на сервер; причина: {reason}; последняя ошибка: {entry.LastError}", "OFFLINE");
        StockSyncService.ScheduleStockRereadForCart(entry.CartJson, TimeSpan.Zero); // 2026-11-01 (приёмка С-5): решение по чеку принято — остаток его товаров перечитывается с сервера
        QueuedSaleRef.Discard(id); // 2026-12-06: баллы по закрытому без отправки чеку не начисляются (аудит 06.12)
        FraudMonitor.OnVoidAfterPay(id, reason); // 2026-12-18: чек оплачен и закрыт без продажи — «ИИ-контроль кассы» (правило void_after_pay)
        return true;
    }

    /// <summary>2026-12-07 (ревью денег): кассир сверил чек «Требует проверки» с продажами на сайте и видит, что продажа ЕСТЬ. В отличие от <see cref="CloseWithoutSending"/> это не «продажи не будет»:
    /// чек считается проведённым на сервере — наличные уже в остатке сервера и больше не прибавляются, баллы остаются и уходят на сервер как после обычной отправки (без Discard), запись как у принятого чека
    /// снимается с очереди. <paramref name="saleId"/> — номер продажи, если известен (по нему чек попадает в журнал возвратов и привязки переносятся на номер); без номера баллы и привязки закрываются как «сервер номер
    /// не вернул» (то же, что при сверке по ключу без номера). false — чека нет, он автономный или не в «Требует проверки».</summary>
    public static bool MarkPostedOnServer(string id, string? saleId, string reason)
    {
        var entry = TryGetById(id);
        if (entry == null || entry.IsAutonomous || !string.Equals(entry.Status, OfflineSaleEntry.Failed, StringComparison.OrdinalIgnoreCase))
            return false;
        Update(id, e =>
        {
            e.CheckoutCompleted = true;
            e.OutcomeUnknown = false;
            e.ReviewNeeded = false;
            e.ClosedReason = reason;
        });
        PosLogger.Log($"OFFLINE: чек {id} отмечен вручную как проведённый на сервере (продажа {(string.IsNullOrWhiteSpace(saleId) ? "без номера" : saleId)}); причина: {reason}; последняя ошибка: {entry.LastError}", "OFFLINE");
        StockSyncService.ScheduleStockRereadForCart(entry.CartJson, TimeSpan.Zero);
        MarkSynced(id, saleId);
        RemoveSynced(id);
        Lan.LanJournal.PublishUploaded(id, saleId);
        return true;
    }

    /// <summary>2026-12-07 (ревью денег): записи «Требует проверки» из прежних версий не имеют отметки <see cref="OfflineSaleEntry.OutcomeUnknown"/>. Отказ «idempotency_conflict» (ключ уже занят запросом с другим
    /// составом — первая отправка могла пройти) раньше считался «отклонён»: наличные добавлялись к ящику, а закрытие смены обещало «в Z не будет». Один раз при запуске ставим таким записям «исход неизвестен»;
    /// остальные «Ошибки отправки» остаются «отклонён» (консервативно). Возвращает, сколько записей помечено.</summary>
    public static int MigrateOutcomeUnknown()
    {
        var marked = 0;
        foreach (var entry in OfflineDatabase.LoadByStatus([OfflineSaleEntry.Failed]).ToList())
        {
            if (!IsFailedUnsettled(entry) || entry.OutcomeUnknown
                || entry.LastError?.Contains("idempotency_conflict", StringComparison.OrdinalIgnoreCase) != true)
                continue;
            Update(entry.Id, e => e.OutcomeUnknown = true);
            marked++;
        }
        if (marked > 0)
            PosLogger.Log($"OFFLINE: {marked} чек(ов) с отказом idempotency_conflict помечены «исход неизвестен» (запись создана до этой отметки).", "OFFLINE");
        return marked;
    }

    /// <summary>2026-11-21 (просьба владельца «Очистить неотправленные чеки»): закрыть НЕОТПРАВЛЕННЫЙ чек без отправки — и ждущий, и «Ошибку отправки». Как <see cref="CloseWithoutSending"/>:
    /// статус Synced, запись остаётся (ClosedWithoutSendAt, ClosedReason), очередь, счётчики, итоги смены и сверка её больше не считают. Не трогает «Отправляется» (чек прямо сейчас уходит),
    /// автономные и уже проведённые на сервере (CheckoutCompleted). Проверка статуса и запись — под замком <c>UpdateGate</c>, как у <see cref="Update"/>.
    /// Права, PIN и резервная копия — на вызывающем (UnsentReceiptsCleaner). false — чек нельзя закрыть.</summary>
    public static bool CloseUnsentWithoutSending(string id, string reason)
    {
        OfflineSaleEntry? entry;
        lock (UpdateGate)
        {
            entry = TryGetById(id);
            if (entry == null || entry.IsAutonomous || entry.CheckoutCompleted)
                return false;
            var pending = string.Equals(entry.Status, OfflineSaleEntry.PendingSync, StringComparison.OrdinalIgnoreCase);
            var failed = string.Equals(entry.Status, OfflineSaleEntry.Failed, StringComparison.OrdinalIgnoreCase);
            if (!pending && !failed)
                return false;
            entry.Status = OfflineSaleEntry.Synced;
            entry.ClosedWithoutSendAt = DateTimeOffset.Now;
            entry.ClosedReason = reason;
            entry.ReviewNeeded = false;
            entry.CartJson = StripPromoCode(entry.CartJson); // 2026-12-11 (раунд 4): см. CloseWithoutSending
            OfflineDatabase.UpdateEntry(entry);
            InvalidatePendingCache();
        }
        PosLogger.Log($"OFFLINE: чек {id} очищен из неотправленных без отправки; причина: {reason}; последняя ошибка: {entry.LastError}", "OFFLINE");
        StockSyncService.ScheduleStockRereadForCart(entry.CartJson, TimeSpan.Zero); // как в CloseWithoutSending: остаток товаров чека перечитывается с сервера
        QueuedSaleRef.Discard(id); // 2026-12-06: баллы по закрытому без отправки чеку не начисляются (аудит 06.12)
        FraudMonitor.OnVoidAfterPay(id, reason); // 2026-12-18: см. CloseWithoutSending
        return true;
    }

    /// <summary>2026-12-11 (раунд 4): снимок чека без поля promo_code (полный код купона нужен только для досылки; у закрытого без отправки чека он больше не нужен). Не удалось разобрать — без изменений.</summary>
    internal static string StripPromoCode(string? cartJson)
    {
        if (string.IsNullOrWhiteSpace(cartJson) || !cartJson.Contains(QuickCheckoutBody.PromoCodeField, StringComparison.Ordinal))
            return cartJson ?? "";
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(cartJson) is System.Text.Json.Nodes.JsonObject root && root.Remove(QuickCheckoutBody.PromoCodeField))
                return root.ToJsonString();
        }
        catch (System.Text.Json.JsonException)
        {
            // оставляем как есть
        }
        return cartJson;
    }

    public static void RemoveSynced(string id)
    {
        OfflineDatabase.RemoveIds(new[] { id });
        InvalidatePendingCache(); // 2026-11-01 (Н-02)
    }

    // 2026-09-10: автономные продажи (см. OfflineSaleEntry.IsAutonomous) никогда не считаются
    // "ждущими" — им некуда синхронизироваться, и они не должны ни попадать в PendingCount
    // (баннер "В очереди" вводит в заблуждение), ни подхватываться SyncService.LoadPendingForSync
    // (иначе они могли бы однажды выгрузиться в чужой NurCRM-аккаунт, если тот же ПК потом
    // войдёт онлайн). Они остаются доступны для повторной печати через LoadAll().
    private static bool IsPendingLike(OfflineSaleEntry sale) =>
        !sale.IsAutonomous
        && (string.Equals(sale.Status, OfflineSaleEntry.PendingSync, StringComparison.OrdinalIgnoreCase)
            || string.Equals(sale.Status, OfflineSaleEntry.Syncing, StringComparison.OrdinalIgnoreCase));
}
