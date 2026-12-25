using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-10-06, ТЗ ч.12, п. 3.6 (сервер выложил 05.10): пакетная досылка очереди — POST api/main/pos/checkout/batch/,
/// до 50 продаж одним запросом, у каждой свой ключ (id записи очереди) и свой результат. После долгой работы без связи
/// сотня чеков уходит за 2–3 запроса, а не за сотню.
///
/// Пакет — только ускоритель перед обычной досылкой по одному (SyncBatchAsync): что пакет не провёл ясно (отказ 4xx по
/// существу, ошибка 500 этой продажи), идёт обычным путём. Чек, отправленный пакетом без ясного ответа (обрыв, таймаут,
/// 5xx), повторяется только пакетом и тем же ключом (OfflineSaleEntry.BatchCheckoutAttempted): ключи пакета и одиночной
/// продажи сервер может хранить раздельно — одиночная досылка такого чека могла бы провести его второй раз.
/// В пакет идут только чеки, которые одиночной быстрой досылкой ещё не отправлялись.
/// </summary>
public sealed partial class SyncService
{
    private const int BatchLimit = 50;
    private static bool _batchMissing;

    /// <summary>2026-12-11 (аудит 11.12, п. 4): повторы пакетом после coupon_exhausted — свой счётчик по ключу чека, не общий ReplayDeferrals (его растит и 500:
    /// после нескольких 500 coupon_exhausted сразу уходил бы на проверку без единого повтора). В памяти: после перезапуска — снова до трёх повторов тем же ключом (это безопасно).</summary>
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> BatchCouponExhaustedRetries = new(StringComparer.Ordinal);

    /// <summary>2026-12-11 (аудит 11.12, п. 4): пауза после пакета с coupon_exhausted — как у одиночной досылки («повторите через несколько секунд»).</summary>
    internal static TimeSpan BatchCouponExhaustedPause = TimeSpan.FromSeconds(3);

    /// <summary>Stop — связь пропала или сервер лёг: досылку на этом проходе прекратить.
    /// Skip — чеки, которые обычной досылке на этом проходе брать нельзя (проведены пакетом или ждут повтора пакетом).</summary>
    private async Task<(bool Stop, HashSet<string> Skip)> TryBatchReplayAsync(IReadOnlyList<OfflineSaleEntry> pending, CancellationToken ct)
    {
        var skip = new HashSet<string>(StringComparer.Ordinal);
        if (_batchMissing || _sales is not IPosQuickCheckoutApi api)
            return (false, skip);

        var candidates = new List<(OfflineSaleEntry Entry, JsonObject Body)>();
        foreach (var entry in pending)
        {
            if (entry.CheckoutCompleted || entry.CheckoutSubmittedAt is not null || !string.IsNullOrWhiteSpace(entry.SyncCartId))
                continue;
            // 2026-10-29: «в долг» без связи — только одиночной досылкой (клиент, предоплата, график долга, порядок с оплатами долга по нему).
            if (entry.OfflineDebt)
                continue;
            // 2026-12-23 (аудит №7, Д-2): чек «в минус по PIN» — только одиночной досылкой: пакет не несёт X-Confirm-Token отдельного чека.
            if (entry.AllowNegativeStock && !entry.BatchCheckoutAttempted)
                continue;
            // Уже уходил одиночной быстрой досылкой — только ей же (тем же ключом), см. TryQuickReplayAsync.
            // 2026-12-25 (ответ сервера #0026a): и чек, переданный из пакета одиночной досылке (HandOverToSingle: обе отметки) — тоже только по одному.
            if (entry.QuickCheckoutAttempted)
                continue;
            // 2026-12-25 (ответ сервера #0024a): настройка «быстрая оплата» пакет не выключает — она для оплаты в кассе (см. TryQuickReplayAsync).
            var body = BuildQuickReplayBody(entry);
            if (body == null)
                continue;
            candidates.Add((entry, body));
        }

        // Один новый чек — обычной досылкой, пакет ему ничего не даёт; чек, начатый пакетом, — только пакетом.
        if (candidates.Count < 2 && !candidates.Any(c => c.Entry.BatchCheckoutAttempted))
            return (false, skip);

        foreach (var chunk in candidates.Chunk(BatchLimit))
        {
            ct.ThrowIfCancellationRequested();
            if (!IsOnline || ServerOutageMonitor.IsOutage)
                return (true, skip);

            // Отметка ДО запроса и переживает перезапуск: без ясного ответа чек повторяется только пакетом.
            // 2026-12-22 (аудит №2, Б-1): отметка — под замком записи и только если чек ещё ждёт (его не очистили без отправки после снимка очереди); иначе в пакет не идёт.
            var claimed = new List<(OfflineSaleEntry Entry, JsonObject Body)>(chunk.Length);
            foreach (var (entry, body) in chunk)
            {
                if (!OfflinePendingSalesStore.TryClaimForSend(entry.Id, e => e.BatchCheckoutAttempted = true))
                {
                    PosLogger.Log($"OFFLINE batch: чек {entry.Id} больше не ждёт отправки (очищен или проведён) — в пакет не беру.", "OFFLINE");
                    skip.Add(entry.Id);
                    continue;
                }
                claimed.Add((entry, body));
                skip.Add(entry.Id);
            }
            if (claimed.Count == 0)
                continue;

            var items = new JsonArray();
            foreach (var (entry, body) in claimed)
                items.Add(new JsonObject { ["idempotency_key"] = entry.Id, ["body"] = body.DeepClone() });
            var started = DateTime.UtcNow;
            JsonElement response;
            try
            {
                response = await api.PosCheckoutBatchAsync(new JsonObject { ["items"] = items }, TimeSpan.FromSeconds(120), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                // Ответ не дошёл: продажи могли провестись. Чеки ждут следующего прохода — тем же пакетом и ключами.
                IsOnline = false;
                ServerOutageMonitor.ReportFailure(ReplayContext, ex, hard: true);
                PosLogger.Log($"OFFLINE batch: {claimed.Count} чек(ов) — нет ответа ({ex.Message}), повторим пакетом.", "OFFLINE");
                return (true, skip);
            }
            catch (ApiException ex) when (ex.StatusCode is 404 or 405 || (ex.StatusCode is >= 400 and < 500 && !PosCheckoutService.IsQuickTransientStatus(ex.StatusCode) && ex.StatusCode != 408))
            {
                // Сервер отверг запрос целиком (адреса нет или пакет неверный) — ни одна продажа не проведена:
                // чеки идут обычной досылкой.
                if (ex.StatusCode is 404 or 405)
                    _batchMissing = true;
                foreach (var (entry, _) in claimed)
                {
                    OfflinePendingSalesStore.Update(entry.Id, e => e.BatchCheckoutAttempted = false);
                    skip.Remove(entry.Id);
                }
                PosLogger.Log($"OFFLINE batch: отказ {ex.StatusCode} ({ex.Message}) — чеки идут по одному.", "OFFLINE");
                continue;
            }
            catch (ApiException ex) when (ex.StatusCode == 500)
            {
                // 2026-12-25 (ответ сервера #0026a): непредвиденный сбой роняет ВЕСЬ пакет — HTTP 500 без results. Продажи до сбойной проведены, сбойная под вопросом, следующие не начаты.
                // Повтор пакетом снова упал бы на том же чеке: все чеки пакета идут по одному, каждый со СВОИМ прежним ключом (проведённые вернут replayed). Ключ мог уйти — старым путём не идут.
                foreach (var (entry, _) in claimed)
                    HandOverToSingle(entry, skip);
                PosLogger.Log($"OFFLINE batch: {claimed.Count} чек(ов) — пакет упал целиком (500: {ex.Message}), шлю по одному с прежними ключами.", "OFFLINE");
                continue;
            }
            catch (ApiException ex)
            {
                // 5xx, 408, 409/429: часть продаж могла провестись (у каждой своя транзакция). Повтор — пакетом.
                if (ex.StatusCode is 408 or (>= 502 and <= 599))
                    ServerOutageMonitor.ReportFailure(ReplayContext, ex, hard: true);
                PosLogger.Log($"OFFLINE batch: {claimed.Count} чек(ов) — ошибка {ex.StatusCode} ({ex.Message}), повторим пакетом.", "OFFLINE");
                return (true, skip);
            }

            var results = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            if (response.ValueKind == JsonValueKind.Object && response.TryGetProperty("results", out var rows) && rows.ValueKind == JsonValueKind.Array)
                foreach (var row in rows.EnumerateArray())
                    if (row.TryGetProperty("idempotency_key", out var k) && k.GetString() is { Length: > 0 } key)
                        results[key] = row.Clone();

            int done = 0, single = 0, later = 0;
            var couponExhaustedRetry = false; // 2026-12-11 (аудит 11.12, п. 4)
            foreach (var (entry, sentBody) in claimed)
            {
                if (!results.TryGetValue(entry.Id, out var result) || !result.TryGetProperty("status", out var st) || !st.TryGetInt32(out var status))
                {
                    later++;
                    continue;
                }

                if (status is 200 or 201)
                {
                    var saleId = CheckoutResponseHelper.TrySaleId(result);
                    OfflinePendingSalesStore.Update(entry.Id, e =>
                    {
                        e.CheckoutCompleted = true;
                        if (!string.IsNullOrWhiteSpace(saleId))
                            e.SyncedSaleId = saleId;
                    });
                    await ResyncStockAfterReplayAsync(entry, ct).ConfigureAwait(false);
                    PosLogger.Log($"OFFLINE replay batch: чек {entry.Id} проведён, продажа {saleId ?? "—"}{(status == 200 ? ", повтор по ключу" : "")}.", "OFFLINE");
                    if (status == 201)
                        CheckoutWarnings.HandleReplayResponse(entry.Id, saleId, result, QuickCheckoutBody.LocalTotal(sentBody)); // 2026-11-05: предупреждения сервера (below_cost → «Некорректные чеки»); 2026-12-18: + сверка итога с сервером
                    OfflinePendingSalesStore.MarkSynced(entry.Id, saleId);
                    OfflinePendingSalesStore.RemoveSynced(entry.Id);
                    if (status == 201)
                    {
                        // 2026-12-24 (ответ бэкенда #0022a, п. 7): в пакете остаток после чека — results[].sale.stock (только у первого ответа 201). Чек уже убран из очереди —
                        // снимок неотправленных сбрасываем, чтобы «сервер минус неотправленные» не вычел его второй раз.
                        FeedStockGuard.InvalidateSnapshot();
                        StockSyncService.ApplyCheckoutResponseStock(result);
                    }
                    Interlocked.Increment(ref _replayedCount);
                    Lan.LanJournal.PublishUploaded(entry.Id, saleId);
                    done++;
                }
                // 2026-12-25 (ответ бэкенда #0028a): 400 из-за списка удалений — эта продажа не записана. Список убирается из снимка очереди и уходит отдельно (один раз), чек — по одному
                // тем же ключом уже без списка. Ключ уходил раньше (entry — снимок ДО отметки) — передаём как «исход неизвестен» (HandOverToSingle), иначе — как ясный отказ.
                else if (status == 400 && sentBody.ContainsKey(CartDeletions.BodyField) && CartDeletions.IsBodyErrorPayload(result))
                {
                    DetachDeletedItems(entry, sentBody);
                    if (entry.BatchCheckoutAttempted || entry.QuickCheckoutAttempted)
                        HandOverToSingle(entry, skip);
                    else
                    {
                        OfflinePendingSalesStore.Update(entry.Id, e => e.BatchCheckoutAttempted = false);
                        skip.Remove(entry.Id);
                    }
                    PosLogger.Log($"OFFLINE replay batch: чек {entry.Id} — 400 по deleted_items: {Detail(result)} — удаления отдельно, чек по одному тем же ключом без списка.", "WARNING");
                    single++;
                }
                // 2026-12-11 (ответ Умара 11.12): coupon_exhausted на ключ, который уже уходил, — первая отправка могла ещё идти и взять последнее применение купона. Не отказ: повтор пакетом
                // тем же ключом на следующем проходе (свой счётчик BatchCouponExhaustedRetries, не больше трёх раз, как in_progress); проведённая продажа вернётся 200. Счётчик кончился — ниже «Требует проверки», исход неизвестен.
                else if (status is >= 400 and < 500 && EntryHasPromoCode(entry) && (entry.BatchCheckoutAttempted || entry.QuickCheckoutAttempted)
                         && CouponsApi.IsExhaustedReason(CouponsApi.CouponReason(result))
                         && BatchCouponExhaustedRetries.GetValueOrDefault(entry.Id) < CheckoutIdempotency.MaxInProgressRetries)
                {
                    // 2026-12-11 (аудит 11.12, п. 4): свой счётчик (не ReplayDeferrals) и пауза перед следующим пакетом (ниже) — как у одиночной досылки.
                    var deferrals = BatchCouponExhaustedRetries.AddOrUpdate(entry.Id, 1, (_, n) => n + 1);
                    couponExhaustedRetry = true;
                    PosLogger.Log($"OFFLINE replay batch: чек {entry.Id} — {status} {CouponsApi.CouponReason(result)} на ключ, который уже уходил. Повтор пакетом тем же ключом ({deferrals} из {CheckoutIdempotency.MaxInProgressRetries}).", "OFFLINE");
                    later++;
                }
                else if (status is >= 400 and < 500 && EntryHasPromoCode(entry) && CouponsApi.CouponReason(result) is { } couponReason)
                {
                    // 2026-12-11 (аудит 11.12, блокер 1): отказ по купону (в том числе 409) — повтор пакетом даст то же самое, старым путём купон потерялся бы. «Требует проверки», очередь идёт дальше.
                    // 2026-12-11 (повторный аудит, P1): BatchCheckoutAttempted ставится ДО запроса (см. выше), а entry — снимок до отметки: true значит, пакет с этим ключом уже уходил раньше (ответ мог потеряться,
                    // купон мог погасить именно этот чек) — исход неизвестен, нужна «Проведён на сервере», а не только «Закрыть без отправки».
                    // 2026-12-11 (ревью денег): код отказа разбирается тем же CouponsApi.CouponReason, что и у одиночной досылки (раньше — поиск слова «coupon_» в тексте); причина — настоящая, не безымянная.
                    var wasAttempted = entry.BatchCheckoutAttempted || entry.QuickCheckoutAttempted;
                    var reason = CouponReplayReviewText(couponReason, wasAttempted);
                    PosLogger.Log($"OFFLINE replay batch: чек {entry.Id} — отказ {status} по купону ({couponReason}): {Detail(result)}. Повторно не шлём, на проверку{(wasAttempted ? " (ключ уходил раньше — исход неизвестен)" : "")}.", "WARNING");
                    OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true);
                    OfflinePendingSalesStore.MarkFailed(entry.Id, reason, retryable: false, outcomeUnknown: wasAttempted);
                    NotifyOwnerAboutRejected(entry, reason);
                }
                // 2026-12-11 (ревью денег): чек с купоном — 500 этой продажи или отказ НЕ по купону, а пакет с этим ключом уже уходил раньше. «Ясным отказом, по одному» это не называем (сброс BatchCheckoutAttempted
                // отправил бы чек одиночной досылкой как «ни разу не уходивший»): 500 — повтор пакетом тем же ключом; отказ — «Требует проверки», исход неизвестен.
                else if (EntryHasPromoCode(entry) && (entry.BatchCheckoutAttempted || entry.QuickCheckoutAttempted || status == 500)
                         && (status == 500 || (status is >= 400 and < 500 && !PosCheckoutService.IsQuickTransientStatus(status) && status != 408)))
                {
                    // 2026-12-11 (ревью): вход/тариф/право (401/402/403) и «смена закрыта» — не отказ по существу: чек ждёт, повтор пакетом тем же ключом (как общий обработчик одиночной досылки).
                    var waits = status is 401 or 402 or 403 || IsShiftRefusal(new ApiException(Detail(result), status, result));
                    if (status == 500 || waits)
                    {
                        // 2026-12-11 (ревью): стабильный 500 не повторяется вечно — после MaxUnknownStateDeferrals проходов «Требует проверки, исход неизвестен».
                        var deferrals = entry.ReplayDeferrals + 1;
                        if (status == 500 && deferrals >= MaxUnknownStateDeferrals)
                        {
                            var reason = CouponBatchErrorUnknownText();
                            PosLogger.Log($"OFFLINE replay batch: чек {entry.Id} с купоном — 500 уже {deferrals} раз подряд: {Detail(result)}. Повтор прекращён, на проверку, исход неизвестен.", "WARNING");
                            OfflinePendingSalesStore.Update(entry.Id, e => { e.ReviewNeeded = true; e.ReplayDeferrals = deferrals; });
                            OfflinePendingSalesStore.MarkFailed(entry.Id, reason, retryable: false, outcomeUnknown: true);
                            NotifyOwnerAboutRejected(entry, reason);
                        }
                        else
                        {
                            if (status == 500)
                                OfflinePendingSalesStore.Update(entry.Id, e => e.ReplayDeferrals = deferrals);
                            PosLogger.Log($"OFFLINE replay batch: чек {entry.Id} с купоном — {(status == 500 ? "500" : "ожидание (" + status + ")")}: {Detail(result)}. Повтор пакетом тем же ключом{(status == 500 ? $" ({deferrals} из {MaxUnknownStateDeferrals})" : "")}.", "OFFLINE");
                            later++;
                        }
                    }
                    else
                    {
                        var reason = CouponReceiptUnknownText();
                        PosLogger.Log($"OFFLINE replay batch: чек {entry.Id} с купоном — отказ {status} не по купону на ключ, который уже уходил: {Detail(result)}. На проверку, исход неизвестен.", "WARNING");
                        OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true);
                        OfflinePendingSalesStore.MarkFailed(entry.Id, reason, retryable: false, outcomeUnknown: true);
                        NotifyOwnerAboutRejected(entry, reason);
                    }
                }
                // 2026-12-19 (аудит 19.12, п. 3): отказ по выбранной туше (carcass_not_found / carcass_conflict, conflict — 409, раньше уходил в «повтор пакетом» бесконечно). Пакет с этим ключом уже уходил раньше
                // (entry — снимок ДО отметки) — исход неизвестен, с другим составом строк не шлём: «Требует проверки». Ключ ещё не уходил — ясный отказ, чек идёт по одному, а там — старым путём без carcass_id (FIFO).
                else if (status is >= 400 and < 500 && ServerCarcasses.IsRefusalPayload(result))
                {
                    ServerCarcasses.Invalidate();
                    if (entry.BatchCheckoutAttempted || entry.QuickCheckoutAttempted)
                    {
                        var reason = CarcassReviewText(maybeSent: true);
                        PosLogger.Log($"OFFLINE replay batch: чек {entry.Id} — отказ {status} по туше на ключ, который уже уходил: {Detail(result)}. Повторно не шлём, на проверку, исход неизвестен.", "WARNING");
                        OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true);
                        OfflinePendingSalesStore.MarkFailed(entry.Id, reason, retryable: false, outcomeUnknown: true);
                        NotifyOwnerAboutRejected(entry, reason);
                    }
                    else
                    {
                        OfflinePendingSalesStore.Update(entry.Id, e => e.BatchCheckoutAttempted = false);
                        skip.Remove(entry.Id);
                        PosLogger.Log($"OFFLINE replay batch: чек {entry.Id} — отказ {status} по туше: {Detail(result)} — по одному (старый путь без carcass_id, FIFO).", "OFFLINE");
                        single++;
                    }
                }
                else if (status == 500 || ((entry.BatchCheckoutAttempted || entry.QuickCheckoutAttempted)
                                           && status is >= 400 and < 500 && !PosCheckoutService.IsQuickTransientStatus(status) && status != 408))
                {
                    // 2026-12-25 (ответ сервера #0026a): 500 отката не гарантирует, а отказ 4xx на ключ, который уходил раньше (entry — снимок ДО отметки), мог прийти, пока первая
                    // отправка ещё шла. Исход неизвестен: по одному тем же ключом (сервер вернёт replayed или проведёт), старым путём — никогда.
                    HandOverToSingle(entry, skip);
                    PosLogger.Log($"OFFLINE replay batch: чек {entry.Id} — {status}: {Detail(result)} — исход неизвестен, по одному тем же ключом.", "OFFLINE");
                    single++;
                }
                else if (status is >= 400 and < 500 && !PosCheckoutService.IsQuickTransientStatus(status) && status != 408)
                {
                    // Ясный отказ этой продажи (её транзакция не прошла) — продажи с ключом нет, дальше обычной досылкой.
                    OfflinePendingSalesStore.Update(entry.Id, e => e.BatchCheckoutAttempted = false);
                    skip.Remove(entry.Id);
                    PosLogger.Log($"OFFLINE replay batch: чек {entry.Id} — отказ {status}: {Detail(result)} — по одному.", "OFFLINE");
                    single++;
                }
                else if (status == 409 && result.GetRawText().Contains(CheckoutIdempotency.ConflictCode, StringComparison.OrdinalIgnoreCase))
                {
                    // 2026-11-28 (ответ Умара): 409 idempotency_conflict — ключ уже занят запросом с другим телом. Повтор того же пакета ничего не изменит (раньше чек крутился в пакете бесконечно),
                    // а по одному такой чек слать нельзя (ключи пакета и одиночной продажи сервер может хранить раздельно). «Требует проверки» с понятным текстом, владельцу — оповещение.
                    PosLogger.Log($"OFFLINE replay batch: чек {entry.Id} — 409 idempotency_conflict (ключ уже занят запросом с другим телом): {Detail(result)}. Повторно не шлём, на проверку.", "WARNING");
                    OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true);
                    OfflinePendingSalesStore.MarkFailed(entry.Id, CheckoutIdempotency.ConflictReviewText(), retryable: false, outcomeUnknown: true); // 2026-12-07: исход неизвестен
                    NotifyOwnerAboutRejected(entry, CheckoutIdempotency.ConflictReviewText());
                }
                else if (status == 409 && result.GetRawText().Contains("total_mismatch", StringComparison.OrdinalIgnoreCase))
                {
                    // 2026-12-05 (строгий режим сервера): сумма не сошлась — повтор того же пакета ничего не изменит (раньше 409 уходил в «повторим пакетом» бесконечно). «Требует проверки», очередь идёт дальше.
                    var reason = TotalMismatchReviewText(result);
                    PosLogger.Log($"OFFLINE replay batch: чек {entry.Id} — 409 total_mismatch: {Detail(result)}. Повторно не шлём, на проверку.", "WARNING");
                    OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true);
                    OfflinePendingSalesStore.MarkFailed(entry.Id, reason, retryable: false);
                    NotifyOwnerAboutRejected(entry, reason);
                }
                else
                {
                    later++;
                }
            }

            PosLogger.Log(
                $"OFFLINE batch: {claimed.Count} чек(ов) за {(DateTime.UtcNow - started).TotalMilliseconds:0} мс — проведено {done}, по одному {single}, повтор пакетом {later}.",
                "OFFLINE");
            UpdateStatusText();
            RaiseStateChanged();
            // 2026-12-11 (аудит 11.12, п. 4): coupon_exhausted — «повторите через несколько секунд тем же ключом»: без паузы следующий проход мог прийти сразу.
            if (couponExhaustedRetry)
                await Task.Delay(BatchCouponExhaustedPause, ct).ConfigureAwait(false);
        }

        return (false, skip);
    }

    /// <summary>2026-12-25 (ответ сервера #0026a): чек пакета дальше идёт одиночной досылкой ТЕМ ЖЕ ключом. Обе отметки (и в базе, и в снимке очереди этого прохода): ключ мог уйти —
    /// одиночная досылка считает его ушедшим (keyMaybeSent) и на старый путь не переходит; пакет такой чек больше не берёт, обычная досылка — берёт.</summary>
    private static void HandOverToSingle(OfflineSaleEntry entry, HashSet<string> skip)
    {
        OfflinePendingSalesStore.Update(entry.Id, e => { e.BatchCheckoutAttempted = true; e.QuickCheckoutAttempted = true; });
        entry.BatchCheckoutAttempted = true;
        entry.QuickCheckoutAttempted = true;
        skip.Remove(entry.Id);
    }

    private static string Detail(JsonElement result)
    {
        if (!result.TryGetProperty("detail", out var d))
            return "—";
        var text = d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : d.GetRawText();
        return text.Length > 300 ? text[..300] + "…" : text;
    }
}
