using System.Diagnostics;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-09-28, BE-11: досылка офлайн-чека одним запросом POST api/main/pos/checkout/ с
/// Idempotency-Key = id записи очереди. Старая досылка (sales/start → позиции → checkout)
/// защищалась от двойного чека сверкой корзины и при «не удалось проверить» откладывала чек;
/// с ключом повтор безопасен сам по себе: проведённую продажу сервер вернёт ещё раз (200,
/// "replayed": true), а не создаст вторую.
/// </summary>
public sealed partial class SyncService
{
    /// <summary>Handled=false — чек идёт старым путём (быстрый выключен, чек ему не подходит или
    /// сервер отказал по существу 4xx — значит, продажи с этим ключом нет). Ошибки связи и 5xx
    /// пробрасываются как есть: SyncBatchAsync оставит чек в очереди, следующий цикл пошлёт тот же ключ.</summary>
    private async Task<(bool Handled, string? SaleId)> TryQuickReplayAsync(OfflineSaleEntry entry, CancellationToken ct)
    {
        // Чек, который старый путь уже начал проводить (есть корзина/отметка отправки), доводит
        // старый путь — у него своя сверка по корзине.
        if (entry.CheckoutCompleted
            || entry.CheckoutSubmittedAt is not null
            || !string.IsNullOrWhiteSpace(entry.SyncCartId))
            return (false, null);

        // Если чек уже уходил этим адресом (ответ мог потеряться), дослать его можно только им же —
        // даже при выключенном в настройках быстром пути.
        // 2026-11-01 (приёмка Ф-6, К2-07): чек старше суток старый путь провёл бы без даты продажи (сегодняшним числом), поэтому для него быстрый путь (с sold_at)
        // используется и при выключенной настройке; на проверку уходят только чеки, которые сервер реально отклонил.
        if (!entry.QuickCheckoutAttempted && !UserPreferences.Instance.QuickCheckoutEnabled
            && DateTimeOffset.Now - entry.CreatedAt <= DatelessReplayMaxAge)
            return (false, null);

        if (_sales is not IPosQuickCheckoutApi quickApi)
            return (false, null);

        // 2026-10-06: сбор тела вынесен в BuildQuickReplayBody — им же пользуется пакетная досылка (SyncService.BatchReplay.cs).
        var body = BuildQuickReplayBody(entry);
        if (body == null)
            return (false, null);

        // 2026-10-29 (аварийный аудит, п. 3): ключ чека мог уйти на сервер раньше (оплата упала по таймауту/500 или прошлая досылка не получила ответа).
        var keyMaybeSent = entry.QuickCheckoutAttempted;

        // Отметка ДО запроса и переживает перезапуск: следующий цикл пошлёт тот же ключ.
        OfflinePendingSalesStore.Update(entry.Id, e => e.QuickCheckoutAttempted = true);

        var sw = Stopwatch.StartNew();
        JsonElement response = default;
        var inProgressRetries = 0; // 2026-11-28 (ответ Умара): 409 in_progress — повтор тем же ключом через Retry-After, до трёх раз
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                response = await quickApi.PosQuickCheckoutAsync(body, entry.Id, TimeSpan.FromSeconds(45), ct)
                    .ConfigureAwait(false);
                break;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                // SyncBatchAsync ловит именно TaskCanceledException: чек остаётся в очереди.
                throw new TaskCanceledException("Таймаут досылки чека.");
            }
            catch (ApiException ex) when (ex.StatusCode == 500 && attempt == 1)
            {
                // Один повтор тем же ключом: прошедшую продажу он вернёт как повтор (200).
                PosLogger.Log($"OFFLINE replay quick: чек {entry.Id} — 500, повтор тем же ключом.", "OFFLINE");
            }
            // 2026-11-28 (ответ Умара 28.11): 409 in_progress + Retry-After: 1 — первая отправка этого ключа ещё выполняется на сервере. Ждём указанный срок и шлём тот же ключ ещё раз (до трёх раз),
            // а не бросаем чек сразу до следующего прохода. Три раза подряд «ещё выполняется» — исключение уходит в SyncBatchAsync, как у любого 409: чек остаётся в очереди, следующий проход повторит.
            catch (ApiException ex) when (CheckoutIdempotency.IsInProgress(ex) && inProgressRetries < CheckoutIdempotency.MaxInProgressRetries)
            {
                inProgressRetries++;
                var pause = CheckoutIdempotency.InProgressWait(ex);
                PosLogger.Log($"OFFLINE replay quick: чек {entry.Id} — 409 in_progress (повтор {inProgressRetries} из {CheckoutIdempotency.MaxInProgressRetries}), пауза {pause.TotalSeconds:0.#} с, тот же ключ.", "OFFLINE");
                await Task.Delay(pause, ct).ConfigureAwait(false);
            }
            // 2026-11-28 (ответ Умара): 409 idempotency_conflict — ключ чека уже занят запросом с ДРУГИМ телом (досылка добавляет offline / sold_at / cashbox, а первая отправка при оплате их не несла). Повторять то же самое
            // вслепую бессмысленно (раньше 409 считался «временным», и чек вставал в очереди навсегда, останавливая проход). Смотрим исход по ключу: продажа проведена — чек закрыт без повторной отправки;
            // иначе — «Требует проверки» с понятным текстом (деньги и чек сохранены), владельцу оповещение. Тело чека в журнал не пишется.
            catch (ApiException ex) when (CheckoutIdempotency.IsConflict(ex))
            {
                PosLogger.Log($"OFFLINE replay quick: чек {entry.Id} — 409 idempotency_conflict (ключ уже занят запросом с другим телом), повторно не шлём. {CheckoutIdempotency.DescribeForLog(ex, entry.Id)}", "WARNING");
                IdempotencyRecord? record = null;
                try
                {
                    record = await quickApi.PosIdempotencyRecordAsync(entry.Id, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception lookupEx)
                {
                    PosLogger.Log($"OFFLINE replay quick: чек {entry.Id} — исход по ключу не удалось узнать после idempotency_conflict: {lookupEx.Message}", "WARNING");
                }

                if (record is { IsSuccess: true } && (record.Endpoint is null || record.Endpoint.Contains("checkout", StringComparison.OrdinalIgnoreCase)))
                {
                    PosLogger.Log($"OFFLINE replay quick: чек {entry.Id} — по ключу продажа на сервере уже проведена (первая отправка прошла) — чек закрыт без повторной отправки.", "OFFLINE");
                    OfflinePendingSalesStore.Update(entry.Id, e => e.CheckoutCompleted = true);
                    await ResyncStockAfterReplayAsync(entry, ct).ConfigureAwait(false);
                    return (true, record.SaleId); // 2026-12-07: номер продажи — если сервер отдал его в записи ключа (иначе чек закрывается без номера)
                }

                OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true);
                // 2026-12-07: ключ занят, а исход по нему не узнали (или он не успех) — продажа могла быть проведена первой отправкой: «исход неизвестен», не «отклонён»
                throw new ReplayDeferredException(CheckoutIdempotency.ConflictReviewText()) { NeedsReview = true, OutcomeUnknown = record is not { IsFailure: true } };
            }
            // 2026-10-04: 409/423/425 — «запрос с этим ключом ещё выполняется» (первая отправка ещё
            // обрабатывается сервером): это не отказ по существу, старым путём идти нельзя — он создал
            // бы вторую продажу. Такие ответы, как и 5xx, кроме 500, уходят в SyncBatchAsync — чек
            // остаётся в очереди и досылается тем же ключом.
            // 2026-11-01 (К-06, аудит «10 из 10»): сервер отказал «чек старше 7 суток» (400 offline_too_old / offline_created_at). Раньше такой чек уходил
            // старым путём БЕЗ даты продажи, и CRM записывала его сегодняшним числом (16 чеков 31.10): выручка не в тот день и не в ту смену, Z-отчёт
            // сегодняшней смены искажён. Теперь чек не проводится «сегодняшним» молча: он остаётся в кассе со статусом «Требует проверки» и понятной
            // причиной, владельцу уходит оповещение. Продажи с этим ключом на сервере нет (отказ до записи), потерь и дублей нет.
            catch (ApiException ex) when (IsOfflineTooOld(ex, entry))
            {
                PosLogger.Log($"OFFLINE replay quick: чек {entry.Id} от {entry.CreatedAt:yyyy-MM-dd HH:mm} старше срока сервера — {ex.Message}. На проверку (без даты не проводим).", "WARNING");
                OfflinePendingSalesStore.Update(entry.Id, e => { e.ReviewNeeded = true; e.TooOldForServer = true; }); // 2026-11-01: признак для кнопки «Провести по PIN владельца»
                // 2026-11-19 (ответ Умара 19.11): сервер принимает такой чек по подтверждению PIN (offline_accept_late) — статус «Старше 7 суток — нужно подтверждение»; старше 90 суток — в поддержку.
                var tooOldText = !LateAcceptEnabled ? TooOldReviewText(entry)
                    : DateTimeOffset.Now - entry.CreatedAt > LateAcceptMaxAge ? TooOldSupportText() : NeedsConfirmText(entry);
                throw new ReplayDeferredException(tooOldText) { NeedsReview = true };
            }
            // 2026-11-19 (ответ Умара 19.11, п. 5): payment.received длиннее 12 цифр → 400 validation_error, ничего не записано. Старым путём не идём (то же значение даст то же): чек остаётся
            // в очереди «Проверьте сумму оплаты» с понятным текстом, деньги и чек сохранены.
            catch (ApiException ex) when (ServerErrorCodes.IsPaymentReceivedError(ex))
            {
                PosLogger.Log($"OFFLINE replay quick: чек {entry.Id} — 400 validation_error по payment.received (сумма оплаты длиннее 12 цифр). На проверку.", "WARNING");
                OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true);
                throw new ReplayDeferredException(ServerErrorCodes.PaymentReceivedText()) { NeedsReview = true };
            }
            // 2026-11-13 (сервер bc1112): отказ «скидка ниже закупки без права can_sell_below_cost» — отказ до записи, повтор и старый путь дадут то же самое.
            // Чек не висит в очереди бесконечно и не «ждёт сервер» (403 иначе считался бы «подождём прав»): «Требует проверки» с причиной, владельцу — оповещение.
            // Кнопка «Повторить отправку» вернёт чек в очередь, когда владелец выдаст право.
            catch (ApiException ex) when (BelowCostGuard.IsServerDenial(ex))
            {
                PosLogger.Log($"OFFLINE replay quick: чек {entry.Id} — отказ {ex.StatusCode}, продажа ниже закупки без права can_sell_below_cost: {ex.Message}. На проверку.", "WARNING");
                OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true);
                throw new ReplayDeferredException(BelowCostGuard.ReplayRejectedText(ex, entry.CartJson)) { NeedsReview = true };
            }
            // 2026-12-05: 403 по праву can_* — продажи нет; старым путём не идём (то же право), чек не держит очередь: «Требует проверки».
            catch (ApiException ex) when (ServerErrorCodes.DeniedRight(ex) is { } right)
            {
                PosLogger.Log($"OFFLINE replay quick: чек {entry.Id} — 403 по праву {right}: {ex.Message}. На проверку.", "WARNING");
                OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true);
                throw new ReplayDeferredException(ServerErrorCodes.RightDeniedReviewText(right, ex.Message)) { NeedsReview = true };
            }
            // 2026-11-13 (сервер sn1311): офлайн-чек сервер по серийнику не отклоняет (повтор помечает duplicate), но если отказ всё же пришёл (чек старше срока офлайна,
            // проверки включены) — продажи нет; старым путём не идём: чек на проверку с понятным текстом, деньги и номера сохранены.
            catch (ApiException ex) when (ServerErrorCodes.IsSerialError(ex))
            {
                PosLogger.Log($"OFFLINE replay quick: чек {entry.Id} — отказ {ex.StatusCode} по серийному номеру: {ex.Message}. На проверку.", "WARNING");
                OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true);
                throw new ReplayDeferredException(ServerErrorCodes.SerialFriendly(ex) ?? ex.Message) { NeedsReview = true };
            }
            // 2026-12-05 (строгий режим сервера): 409 total_mismatch — сервер насчитал другую сумму и продажу не провёл. Тот же ключ с тем же телом даст то же самое (раньше чек повторялся бесконечно,
            // держал все чеки новее и закрытие смены). «Требует проверки», владельцу — оповещение, очередь идёт дальше; старым путём (без сверки суммы) не отправляется.
            catch (ApiException ex) when (PosQuoteService.IsTotalMismatch(ex))
            {
                PosLogger.Log($"OFFLINE replay quick: чек {entry.Id} — 409 total_mismatch: {ex.Message}. На проверку.", "WARNING");
                OfflinePendingSalesStore.Update(entry.Id, e => e.ReviewNeeded = true);
                throw new ReplayDeferredException(TotalMismatchReviewText(ex.Payload)) { NeedsReview = true };
            }
            // 2026-10-29 (аварийный аудит, п. 3): второй 500 подряд и 4xx на ключ, который МОГ уже дойти до сервера (keyMaybeSent), больше не
            // отправляют чек старым путём без ключа — сервер мог записать продажу до сбоя, и старый путь создал бы дубль. Исключение уходит
            // в SyncBatchAsync: 500 — чек остаётся в очереди и досылается тем же ключом, 4xx — «Некорректные чеки» (решает человек).
            // Старый путь остаётся только для чека, чей ключ ещё ни разу не отправлялся.
            catch (ApiException ex) when (keyMaybeSent == false
                                          && ex.StatusCode is >= 400 and < 500 and not 426 // 2026-12-05: «сборка устарела» старым путём не обходим — чек ждёт обновления
                                          && !PosCheckoutService.IsQuickTransientStatus(ex.StatusCode))
            {
                // Продажи с этим ключом нет (иначе был бы 200-повтор) — пробуем старым путём.
                PosLogger.Log(
                    $"OFFLINE replay quick: чек {entry.Id} — отказ {ex.StatusCode}: {ex.Message} — старый путь.",
                    "OFFLINE");
                return (false, null);
            }
            // 2026-11-05 (сервер ceba67c): 400 duplicate_line на ключ, который уже уходил, — одна и та же вещь двумя строками с разной ценой/единицей. Продажи нет (отказ до записи);
            // старым путём без ключа не идём — чек на проверку с понятным текстом.
            catch (ApiException ex) when (ex.StatusCode == 400 && ServerErrorCodes.Is(ex, ServerErrorCodes.DuplicateLine))
            {
                PosLogger.Log($"OFFLINE replay quick: чек {entry.Id} — 400 duplicate_line: {ex.Message}. На проверку.", "WARNING");
                throw new ReplayDeferredException(ServerErrorCodes.DuplicateLineText()) { NeedsReview = true };
            }
        }

        var saleId = CheckoutResponseHelper.TrySaleId(response);
        var replayed = response.ValueKind == JsonValueKind.Object
                       && response.TryGetProperty("replayed", out var rp) && rp.ValueKind == JsonValueKind.True;
        OfflinePendingSalesStore.Update(entry.Id, e =>
        {
            e.CheckoutCompleted = true;
            if (!string.IsNullOrWhiteSpace(saleId))
                e.SyncedSaleId = saleId;
        });
        PosLogger.Log(
            $"OFFLINE replay quick: чек {entry.Id} проведён за {sw.ElapsedMilliseconds} мс, продажа {saleId ?? "—"}, replayed={replayed}.",
            "OFFLINE");
        if (!replayed)
            CheckoutWarnings.HandleReplayResponse(entry.Id, saleId, response); // 2026-11-05: below_cost → «Некорректные чеки», остальное — в журнал

        await ResyncStockAfterReplayAsync(entry, ct).ConfigureAwait(false);
        return (true, saleId);
    }

    /// <summary>2026-11-01 (К-06): максимальный возраст офлайн-продажи, которую сервер принимает без подтверждения владельца (max_days в ответе Умара 31.10).</summary>
    internal static readonly TimeSpan ServerOfflineMaxAge = TimeSpan.FromDays(7);

    /// <summary>2026-11-01 (К2-07): чек старше суток старым путём (без sold_at) не проводим — попал бы в CRM сегодняшним числом и в чужую смену.</summary>
    internal static readonly TimeSpan DatelessReplayMaxAge = TimeSpan.FromHours(24);

    /// <summary>2026-11-01 (К-06): отказ «продажа старше 7 суток» (400, code offline_too_old; у старой версии сервера — текст про offline_created_at).</summary>
    internal static bool IsOfflineTooOld(ApiException ex, OfflineSaleEntry entry)
    {
        if (ex.StatusCode != 400)
            return false;
        string text;
        try
        {
            text = ((ex.Payload is { } p ? p.GetRawText() : "") + " " + ex.Message).ToLowerInvariant();
        }
        catch (InvalidOperationException)
        {
            text = ex.Message.ToLowerInvariant();
        }

        // 2026-11-01 (приёмка, НИЗКАЯ-5): код offline_too_old — однозначно; слабый признак offline_created_at (старая версия сервера, ошибка поля) — только если чек и вправду старше ~6 суток.
        return text.Contains("offline_too_old")
               || (text.Contains("offline_created_at") && DateTimeOffset.Now - entry.CreatedAt > ServerOfflineMaxAge - TimeSpan.FromDays(1));
    }

    /// <summary>2026-11-01 (К-06): причина для кассира и владельца — чек «Требует проверки», а не проведённый сегодняшним числом.</summary>
    private static string TooOldReviewText(OfflineSaleEntry entry)
    {
        var date = entry.CreatedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm");
        // 2026-11-01 (К2-07, контрольный аудит): чек 1–7 суток, который быстрый путь (с датой продажи) не принял, а старый путь даты не передаёт, — свой текст.
        if (DateTimeOffset.Now - entry.CreatedAt <= ServerOfflineMaxAge)
            return Tr.T(
                $"Требует проверки: чек от {date} старше суток, а быстрый способ отправки (с датой продажи) сервер не принял; старый способ дату не передаёт — продажа попала бы в CRM сегодняшним числом. Чек и деньги сохранены. Проведите продажу на сайте с нужной датой и закройте этот чек кнопкой «Закрыть без отправки» либо нажмите «Повторить отправку», если причина отказа устранена.",
                $"Текшерүү керек: {date} чеги бир суткадан эски, сервер сатуу датасы менен тез жөнөтүүнү кабыл албады; эски ыкма датаны бербейт — сатуу CRM'ге бүгүнкү күн менен түшмөк. Чек жана акча сакталды. Сатууну сайтта керектүү датасы менен өткөрүп, бул чекти «Жөнөтпөй жабуу» баскычы менен жабыңыз, же себеп жоюлса «Жөнөтүүнү кайталоо» басыңыз.",
                $"Needs review: the receipt from {date} is more than a day old; the server did not accept the fast submission (with the sale date) and the old method does not pass the date — the sale would land in the CRM with today's date. The receipt and the money are kept. Post the sale on the website with the right date and close this receipt with “Close without sending”, or press “Retry sending” if the cause of the refusal is fixed.",
                $"Kontrol gerekli: {date} tarihli fiş bir günden eski; sunucu satış tarihli hızlı gönderimi kabul etmedi, eski yöntem tarihi iletmiyor — satış CRM'e bugünün tarihiyle düşerdi. Fiş ve para saklandı. Satışı sitede doğru tarihle işleyin ve bu fişi «Göndermeden kapat» ile kapatın veya red nedeni giderildiyse «Göndermeyi tekrarla»'ya basın.",
                $"Tekshirish kerak: {date} dagi chek bir kundan eski; server sotuv sanasi bilan tez yuborishni qabul qilmadi, eski usul sanani uzatmaydi — sotuv CRMga bugungi sana bilan tushardi. Chek va pul saqlandi. Sotuvni saytda kerakli sana bilan o'tkazing va bu chekni «Yubormasdan yopish» bilan yoping, yoki rad sababi bartaraf etilgan bo'lsa «Yuborishni takrorlash»ni bosing.");
        return Tr.T(
            $"Требует проверки: чек от {date} старше 7 суток, сервер не принимает такие продажи автоматически. Провести его «сегодняшним числом» нельзя — выручка попала бы не в тот день и не в ту смену. Чек и деньги сохранены. Проведите продажу на сайте с нужной датой (владелец/администратор) и закройте этот чек кнопкой «Закрыть без отправки».",
            $"Текшерүү керек: {date} чеги 7 суткадан эски, сервер мындай сатууларды автоматтык кабыл албайт. Аны «бүгүнкү күн менен» өткөрүүгө болбойт — түшүм башка күнгө жана башка сменага түшөт. Чек жана акча сакталды. Сатууну сайтта керектүү датасы менен өткөрүңүз (ээси/администратор) жана бул чекти «Жөнөтпөй жабуу» баскычы менен жабыңыз.",
            $"Needs review: the receipt from {date} is older than 7 days and the server does not accept such sales automatically. It cannot be posted “with today's date” — the revenue would land on the wrong day and in the wrong shift. The receipt and the money are kept. Post the sale on the website with the right date (owner/administrator) and close this receipt with “Close without sending”.",
            $"Kontrol gerekli: {date} tarihli fiş 7 günden eski, sunucu bu tür satışları otomatik kabul etmiyor. «Bugünün tarihiyle» işlenemez — gelir yanlış güne ve yanlış vardiyaya düşer. Fiş ve para saklandı. Satışı sitede doğru tarihle işleyin (sahip/yönetici) ve bu fişi «Göndermeden kapat» ile kapatın.",
            $"Tekshirish kerak: {date} dagi chek 7 kundan eski, server bunday sotuvlarni avtomatik qabul qilmaydi. Uni «bugungi sana bilan» o'tkazib bo'lmaydi — tushum boshqa kunga va boshqa smenaga tushadi. Chek va pul saqlandi. Sotuvni saytda kerakli sana bilan o'tkazing (egasi/administrator) va bu chekni «Yubormasdan yopish» tugmasi bilan yoping.");
    }

    /// <summary>2026-11-01 (К-06): чек, который быстрый путь не взял, старше срока сервера — старым путём (он не передаёт sold_at) не проводим.</summary>
    private static bool IsTooOldForDatelessReplay(OfflineSaleEntry entry) =>
        DateTimeOffset.Now - entry.CreatedAt > DatelessReplayMaxAge
        && entry.CheckoutSubmittedAt is null
        && string.IsNullOrWhiteSpace(entry.SyncCartId);

    /// <summary>2026-12-05: причина «Требует проверки» для чека очереди, не принятого из-за расхождения суммы (409 total_mismatch); суммы — из ответа сервера, если он их прислал.</summary>
    internal static string TotalMismatchReviewText(JsonElement? payload)
    {
        var sums = "";
        if (payload is { ValueKind: JsonValueKind.Object } p
            && ServerErrorCodes.Number(p, "server_total") is { } server && ServerErrorCodes.Number(p, "expected_total") is { } expected)
            sums = Tr.T($" Касса: {expected:0.00} сом, сервер: {server:0.00} сом.", $" Касса: {expected:0.00} сом, сервер: {server:0.00} сом.",
                $" Till: {expected:0.00} som, server: {server:0.00} som.", $" Kasa: {expected:0.00} som, sunucu: {server:0.00} som.", $" Kassa: {expected:0.00} so'm, server: {server:0.00} so'm.");
        return Tr.T(
            "Требует проверки: сумма чека на сервере не совпала с суммой кассы (изменились цена, акция или скидка), сервер продажу не провёл." + sums + " Деньги уже приняты, чек сохранён: сверьте его на сайте и проведите вручную или верните в очередь.",
            "Текшерүү керек: сервердеги чектин суммасы кассаныкына дал келген жок (баа, акция же арзандатуу өзгөргөн), сервер сатууну өткөргөн жок." + sums + " Акча алынган, чек сакталды: аны сайтта салыштырып, кол менен өткөрүңүз же кезекке кайтарыңыз.",
            "Needs review: the server's receipt total did not match the till's (price, promotion or discount changed), and the server did not record the sale." + sums + " The money has been taken and the receipt is kept: check it on the website and post it by hand, or return it to the queue.",
            "Kontrol gerekli: sunucudaki fiş tutarı kasadakiyle uyuşmadı (fiyat, kampanya veya indirim değişti), sunucu satışı kaydetmedi." + sums + " Para alındı, fiş saklandı: sitede kontrol edip elle işleyin veya kuyruğa geri alın.",
            "Tekshirish kerak: serverdagi chek summasi kassanikiga mos kelmadi (narx, aksiya yoki chegirma o'zgargan), server sotuvni o'tkazmadi." + sums + " Pul olingan, chek saqlandi: uni saytda solishtirib, qo'lda o'tkazing yoki navbatga qaytaring.");
    }

    /// <summary>Тело pos/checkout/ для чека очереди — для одиночной и пакетной досылки. null — чек этому пути не подходит.</summary>
    internal static System.Text.Json.Nodes.JsonObject? BuildQuickReplayBody(OfflineSaleEntry entry)
    {
        // Смена, в которой чек пробит (см. комментарий в SubmitReplayCheckoutAsync): «offline-…»
        // сервер не знает — тогда без смены, сервер возьмёт открытую, как и старый путь.
        var shiftId = !string.IsNullOrWhiteSpace(entry.ShiftId)
                      && !entry.ShiftId!.StartsWith("offline-", StringComparison.OrdinalIgnoreCase)
            ? entry.ShiftId
            : null;

        var body = QuickCheckoutBody.TryBuild(
            entry.CartJson,
            entry.PaymentMethod,
            entry.CashReceived,
            nonCashReceived: entry.NonCashReceived, // 2026-11-27: безналичная часть смешанной оплаты без связи → payment.card_amount (у остальных чеков null — как раньше)
            clientId: entry.ClientId, // 2026-10-27 (Н-6): клиент офлайн-чека не теряется при досылке
            shiftId,
            entry.ConsultantId,
            entry.ConsultantCommissionEnabled,
            entry.ConsultantCommissionPercent,
            printReceipt: false,
            out var unsupported,
            entry.ClientObjectId, // 2026-12-05: объект прораба и «сверх лимита» едут с чеком очереди (раньше досылка их теряла: долг без объекта или отказ credit_limit_exceeded)
            entry.OverrideCreditLimit,
            keepExpenseLines: true); // 2026-12-05: офлайн-досылка («offline»: true) — строку с минусом сервер принимает сам
        if (body == null)
        {
            PosLogger.Log($"OFFLINE replay quick: чек {entry.Id} не подходит ({unsupported}) — старый путь.", "OFFLINE");
            return null;
        }

        // 2026-10-05, ТЗ ч.12, п. 2.4 (сервер выложил 05.10): время продажи и касса. Сервер относит чек к смене этой кассы,
        // открытой в момент продажи, даже если она уже закрыта (раньше — 400 «Смена не открыта», деньги получены, а продажи
        // на сервере нет). Проверено 05.10: sold_at в закрытой смене → 201 в ту смену, повтор тем же ключом → 200 replayed.
        // 2026-11-05 (аудит №4, Л4-06): + поправка часов ПК к серверным (ServerClock; 0, если разница < 2 с или > суток или не известна).
        // 2026-11-05 (ревью волн 0–3, п. 4): поправка берётся ТА, что была в момент продажи (entry.ClockSkewAtSaleSeconds), не на момент досылки; не больше 30 мин и не позже «сейчас» по серверу.
        // 2026-11-14 (ответ Умара 13.11, П0-2): настоящую дату сервер берёт только вместе с "offline": true (до 7 суток; 7–90 — с accept_late). Раньше слали один sold_at.
        body["offline"] = true;
        body["sold_at"] = ServerClock.SoldAt(entry.CreatedAt, entry.ClockSkewAtSaleSeconds, ServerClock.Now).ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture);
        if (Guid.TryParse(entry.CashboxId, out _))
            body["cashbox"] = entry.CashboxId!.Trim();
        return body;
    }

    /// <summary>2026-12-07 (аудит 07.12, дыра №1; ревью денег): чек с неизвестным исходом («возможно проведён», см. <see cref="OfflineSaleEntry.OutcomeUnknown"/>) сверяется с сервером по ключу повтора (GET idempotency/{key}, ключ = id записи).
    /// Продажа есть — чек закрывается как после обычной отправки (номер продажи — если сервер отдал его; баллы, журнал соседних касс, оповещение фоновой отправки; повторной отправки и двойного счёта наличных нет).
    /// Сохранён отказ сервера — исход известен: «отклонён». Ключа нет («found: false») — НЕ окончательный ответ: после 409 idempotency_conflict ключ мог не сохраниться (сервер хранит ключи ограниченно или по пользователю),
    /// поэтому чек остаётся «исход неизвестен» с честным текстом, решает человек. Нет ответа — то же. Только чеки быстрого пути: у старого (корзина) и пакетного путей ключ другой, их по этому ключу не сверить.</summary>
    internal async Task ReconcileOutcomeUnknownAsync(CancellationToken ct)
    {
        if (_sales is not IPosQuickCheckoutApi quickApi)
            return;
        var now = DateTimeOffset.Now;
        var asked = 0;
        foreach (var entry in OfflineDatabase.LoadByStatus([OfflineSaleEntry.Failed]).Where(OfflinePendingSalesStore.IsOutcomeUnknown).ToList())
        {
            if (!entry.QuickCheckoutAttempted || entry.CheckoutSubmittedAt is not null || !string.IsNullOrWhiteSpace(entry.SyncCartId) || entry.BatchCheckoutAttempted)
                continue;
            // «ключа нет» уже слышали недавно — не спрашиваем каждый проход (и не даём таким чекам занять все 5 мест)
            if (entry.OutcomeCheckedAt is { } checkedAt && now - checkedAt < OutcomeRecheckEvery)
                continue;
            if (++asked > 5)
                break;
            IdempotencyRecord? record;
            try { record = await quickApi.PosIdempotencyRecordAsync(entry.Id, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { PosLogger.Log($"OFFLINE reconcile: чек {entry.Id} — исход по ключу не узнали: {ex.Message}", "WARNING"); continue; }

            if (record is { IsSuccess: true } && (record.Endpoint is null || record.Endpoint.Contains("checkout", StringComparison.OrdinalIgnoreCase)))
            {
                PosLogger.Log($"OFFLINE reconcile: чек {entry.Id} — по ключу продажа на сервере уже проведена (продажа {record.SaleId ?? "без номера"}), чек закрыт без повторной отправки.", "OFFLINE");
                OfflinePendingSalesStore.Update(entry.Id, e => { e.CheckoutCompleted = true; e.OutcomeUnknown = false; e.ReviewNeeded = false; });
                await ResyncStockAfterReplayAsync(entry, ct).ConfigureAwait(false);
                OfflinePendingSalesStore.MarkSynced(entry.Id, record.SaleId);
                OfflinePendingSalesStore.RemoveSynced(entry.Id);
                Interlocked.Increment(ref _replayedCount);
                if (entry.BackgroundSend)
                    BackgroundCheckoutNotice.RaiseSent(entry.Id, record.SaleId);
                Lan.LanJournal.PublishUploaded(entry.Id, record.SaleId);
            }
            else if (record is { IsFailure: true })
            {
                PosLogger.Log($"OFFLINE reconcile: чек {entry.Id} — по ключу сохранён отказ сервера — исход известен, чек отклонён.", "OFFLINE");
                OfflinePendingSalesStore.Update(entry.Id, e => e.OutcomeUnknown = false);
            }
            else if (record is { Found: false })
            {
                PosLogger.Log($"OFFLINE reconcile: чек {entry.Id} — по ключу продажи не нашли, но ключ ранее давал конфликт: исход остаётся неизвестным, решает человек.", "OFFLINE");
                OfflinePendingSalesStore.Update(entry.Id, e =>
                {
                    e.OutcomeCheckedAt = DateTimeOffset.Now;
                    if (e.LastError?.Contains(NotFoundNoteMarker, StringComparison.Ordinal) != true)
                        e.LastError = NotFoundNote() + " " + e.LastError;
                });
            }
        }
    }

    private static readonly TimeSpan OutcomeRecheckEvery = TimeSpan.FromMinutes(10);

    private const string NotFoundNoteMarker = "[key not found]";

    private static string NotFoundNote() => Tr.T(
        "[key not found] Сервер по ключу чека продажу не нашёл, но ключ уже занимал другой запрос — окончательно сказать, что продажи нет, нельзя. Проверьте «Продажи» на сайте: есть продажа — «Проведён на сервере», нет — «Отправить».",
        "[key not found] Сервер чектин ачкычы боюнча сатууну таппады, бирок ачкычты башка өтүнүч ээлеп турган — сатуу жок деп так айтууга болбойт. Сайттагы «Сатууларды» текшериңиз: сатуу бар болсо — «Серверде өткөрүлгөн», жок болсо — «Жөнөтүү».",
        "[key not found] The server found no sale under the receipt key, but the key was already taken by another request — it cannot be said for certain that there is no sale. Check “Sales” on the website: if the sale is there — “Posted on the server”, if not — “Send”.",
        "[key not found] Sunucu fiş anahtarıyla satış bulamadı ama anahtar başka bir istek tarafından alınmıştı — satış olmadığı kesin söylenemez. Sitedeki «Satışlar»ı kontrol edin: satış varsa «Sunucuda işlendi», yoksa «Gönder».",
        "[key not found] Server chek kaliti bo'yicha sotuvni topmadi, lekin kalitni boshqa so'rov band qilgan edi — sotuv yo'q deb aniq aytib bo'lmaydi. Saytdagi «Sotuvlar»ni tekshiring: sotuv bor bo'lsa — «Serverda o'tkazilgan», yo'q bo'lsa — «Yuborish».");

}
