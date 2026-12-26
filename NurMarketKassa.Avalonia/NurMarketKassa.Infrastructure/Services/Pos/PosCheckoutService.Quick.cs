using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-09-28, BE-11: быстрый путь оплаты — продажа одним запросом POST api/main/pos/checkout/
/// с заголовком Idempotency-Key. Раньше одна продажа = sales/start → очистка корзины → позиции
/// по одной → скидка → checkout (4–5 запросов, 1,5–2 с на хорошем интернете, по журналу кассы
/// 28.09: «PAY API checkout» → «Checkout API OK» 1,5–1,9 с на 1–2 позиции).
///
/// Правила (проверены на тестовом аккаунте 28.09, продажи 1116–1118):
/// • повтор с тем же ключом → 200 и та же продажа ("replayed": true), дубля нет;
/// • тело при повторе сервер НЕ сравнивает, поэтому ключ живёт ровно столько, сколько не
///   меняется состав запроса (<see cref="_quickKeyFingerprint"/>): тот же чек повторно — тот же
///   ключ, изменили чек/оплату — новый ключ;
/// • 4xx — сервер отказал по существу, ничего не создано → идём старым путём, который умеет
///   больше (раскладка скидки по строкам, продажа при нехватке остатка, если её пропускает
///   старый адрес) и даёт кассиру привычные сообщения;
/// • 500 дважды подряд с тем же ключом → тоже старый путь: продажа, прошедшая в первый раз,
///   вернулась бы на втором запросе как повтор (200), значит её нет;
/// • таймаут / 502–504 / 429 → повтор с ТЕМ ЖЕ ключом вместо сверки корзины; не помогло или
///   нет сети → чек в офлайн-очередь с id записи = ключ, досылка идёт тем же ключом
///   (SyncService.TryQuickReplayAsync) — двойного чека не будет, даже если первый запрос дошёл.
/// • 2026-09-29: всё это — в пределах окна ожидания оплаты (ServerAnswerBudget, 1,8 с): кассир
///   не ждёт дольше, остальное делает досылка тем же ключом.
/// </summary>
public sealed partial class PosCheckoutService
{
    /// <summary>Ключ идемпотентности текущего чека и «отпечаток» тела, для которого он выдан.</summary>
    private string? _quickKey;
    private string? _quickKeyFingerprint;

    /// <summary>2026-11-06 (аудит №5, Л5-01): поля устройства (device_key / device_name / branch), с которыми тело ушло в ПЕРВЫЙ раз под этим ключом. Повтор той же оплаты берёт ровно их,
    /// даже если признак сервера checkout_branch в это время «мигнул»: ключ повтора не зависит от этих полей (см. <see cref="QuickCheckoutBody.Fingerprint(string)"/>).</summary>
    private Dictionary<string, System.Text.Json.Nodes.JsonNode?>? _quickKeyDevice;

    /// <summary>2026-12-05: первая отправка под этим ключом ушла без payment.prepayment_method (запись с диска до обновления) — повтор идёт без него.</summary>
    private bool _quickKeyWithoutPrepayMethod;

    /// <summary>Ключ, на который сервер дважды ответил 500 в этой оплате (см. TryQuickCheckoutAsync).</summary>
    private string? _quickKeyAbandonedOn500;

    /// <summary>2026-10-27: ключ, с которым запрос уже уходил на сервер (исход мог остаться неизвестным). 409 price_changed на такой ключ
    /// не доказывает «ничего не создано» (повтор мог прийти после проведённой продажи), поэтому ему не верим — см. TryQuickCheckoutAsync.</summary>
    private string? _quickKeyMaybeSent;

    /// <summary>2026-12-19: сервер отказал по выбранной туше (carcass_not_found / carcass_conflict) на первую отправку ключа — касса ушла на старый путь без carcass_id (FIFO).
    /// Текст-тост для кассира; кладётся в результат оплаты (<see cref="PosCheckoutResult.ServerWarningNote"/>) в FinishOnlineCheckoutAsync. Сбрасывается в начале каждой оплаты.</summary>
    private string? _quickCarcassFallbackNote;

    /// <summary>2026-12-23 (аудит №6, Н-1): чек (жетон или корзина), по которому сервер уже отказал по туше. Повтор этого же чека (в том числе «в минус по PIN») собирается
    /// без carcass_id и идёт быстрым путём с FIFO; раньше carcass_id снова брался из строки, повтор снова уходил старым путём, и PIN владельца оказывался напрасным.</summary>
    private string? _quickNoCarcassCheck;

    private string CurrentCheckKey => !string.IsNullOrEmpty(_checkoutToken) ? _checkoutToken : _cart.CartId ?? "";

    private bool CarcassAllowedForThisCheck =>
        _quickNoCarcassCheck is null || !string.Equals(_quickNoCarcassCheck, CurrentCheckKey, StringComparison.Ordinal);

    /// <summary>2026-12-23 (аудит №6, Н-1): уйдёт ли повтор этого чека с allow_negative_stock быстрым путём (флаг понимает только он). Нет — PIN спрашивать незачем,
    /// кассиру сразу текст «что убрать». Проверки — как в начале <see cref="TryQuickCheckoutAsync"/>: настройка, смена с серверным id, тело собирается, итог тела = итог окна.</summary>
    internal bool QuickRetryCanSellIntoMinus(PosCheckoutRequest request)
    {
        try
        {
            if (!UserPreferences.Instance.QuickCheckoutEnabled || OfflineModeHelper.SellLocally || _salesApi is not IPosQuickCheckoutApi
                || _quickBlockedByLegacyUnknown // 2026-12-25: после неясного старого пути повтор только старым путём
                || !_cart.HasCart || _cart.LineCount == 0)
                return false;
            var shiftId = PosApp.ActiveShiftId;
            if (!Guid.TryParse(shiftId, out _))
                return false;
            var body = QuickCheckoutBody.TryBuild(_cart.GetRawText(), request.PaymentMethod, request.CashReceived, request.NonCashReceived, request.ClientId, shiftId,
                request.ConsultantId, request.ConsultantCommissionEnabled, request.ConsultantCommissionPercent, request.PrintReceipt, out var unsupported,
                request.ClientObjectId, request.OverrideCreditLimit, allowNegativeStock: true, allowCarcass: CarcassAllowedForThisCheck);
            if (body is null)
            {
                PosLogger.Log($"PAY: повтор «в минус» быстрым путём невозможен ({unsupported}) — PIN не спрашиваем.", "PAYMENT");
                return false;
            }
            if (body.ContainsKey(QuickCheckoutBody.PromoCodeField))
                return true; // итог с купоном сверяет сам быстрый путь
            var total = CartTotalsCalculator.Calculate(_cart.Root).TotalDue;
            return Math.Abs(QuickCheckoutBody.ComputeTotal(body) - (request.ExpectedTotal ?? total)) <= TotalTolerance;
        }
        catch (Exception ex)
        {
            PosLogger.Log("PAY: проверка повтора «в минус» не удалась — оставляем PIN: " + ex.Message, "WARNING");
            return true;
        }
    }

    /// <summary>2026-10-29: жетон чека, для которого выдан ключ. Другой чек с тем же составом (следующий покупатель «в долг») получает новый ключ,
    /// иначе сервер вернул бы ему продажу прошлого покупателя как повтор.</summary>
    private string? _quickKeyCheckToken;

    private void ForgetQuickKey()
    {
        _quickKey = null;
        _quickKeyFingerprint = null;
        _quickKeyDevice = null;
        _quickKeyMaybeSent = null;
        _quickKeyWithoutPrepayMethod = false;
    }

    /// <summary>2026-12-10: в снимке чека лежит promo_code серверного купона (его кладёт касса на время оплаты) — чек можно провести только быстрым путём, где сервер сам считает скидку.</summary>
    private bool HasServerCoupon => _cart.HasCart && QuickCheckoutBody.PromoCodeFrom(_cart.Root) is not null;

    private static string CouponStopPrefix() => Tr.T("Оплата не проведена, купон снят из чека. ", "Төлөм өткөрүлгөн жок, купон чектен алынды. ",
        "The payment was not made; the coupon was removed from the receipt. ", "Ödeme yapılmadı, kupon fişten kaldırıldı. ", "To'lov o'tkazilmadi, kupon chekdan olib tashlandi. ");

    /// <summary>2026-12-10 (аудит 10.12, дыра 1): быстрый путь чек с серверным купоном не взял (нет связи/смена без сервера/выключатель/итог не сошёлся) — старый путь скидку купона провёл бы как ручную.
    /// Продажа не проводится: купон снимается из чека, кассир решает, продавать ли без него.</summary>
    private PosCheckoutResult CouponNeedsServerFailure() =>
        PosCheckoutResult.CouponFailure(CouponStopPrefix() + Tr.T("Скидочный купон проверяет только сервер, а сейчас оплата с ним невозможна (нет связи или быстрая оплата недоступна). Продайте без купона или повторите, когда связь появится.",
            "Арзандатуу купонун сервер гана текшерет, азыр аны менен төлөө мүмкүн эмес (байланыш жок же ылдам төлөм жеткиликсиз). Купонсуз сатыңыз же байланыш пайда болгондо кайталаңыз.",
            "Only the server can verify a discount coupon, and paying with it is not possible right now (no connection or fast payment is unavailable). Sell without the coupon or retry when the connection is back.",
            "İndirim kuponunu yalnızca sunucu doğrular ve şu anda onunla ödeme mümkün değil (bağlantı yok veya hızlı ödeme kullanılamıyor). Kuponsuz satın veya bağlantı gelince tekrar deneyin.",
            "Chegirma kuponini faqat server tekshiradi, hozir u bilan to'lash mumkin emas (aloqa yo'q yoki tezkor to'lov mavjud emas). Kuponsiz soting yoki aloqa tiklanganda qayta urining."));

    /// <summary>null — быстрый путь не применим или сервер отказал по существу: вызывающий идёт
    /// старым путём. Иначе — окончательный результат оплаты.</summary>
    /// <param name="cancellationToken">Отмена кассиром/окном.</param>
    /// <param name="serverWait">2026-09-29: то же плюс окно ожидания ответа сервера
    /// (ServerAnswerBudget): истекло — чек в очередь с этим же ключом.</param>
    private async Task<PosCheckoutResult?> TryQuickCheckoutAsync(
        PosCheckoutRequest request,
        CancellationToken cancellationToken,
        CancellationToken serverWait,
        TimeSpan answerBudget)
    {
        _quickShiftRefusal = null; // 2026-12-17: данные «смена закрыта» от прошлой оплаты не переносятся
        _quickCarcassFallbackNote = null; // 2026-12-19: тост «туша не найдена» — только для этой оплаты
        if (!UserPreferences.Instance.QuickCheckoutEnabled
            || OfflineModeHelper.SellLocally
            || _quickBlockedByLegacyUnknown // 2026-12-25 (ответ сервера #0024a): исход прошлой попытки старым путём неизвестен — повтор только старым путём (см. ResolveUnknownCheckoutAsync)
            || _salesApi is not IPosQuickCheckoutApi quickApi
            || !_cart.HasCart
            || _cart.LineCount == 0)
            return null;

        // Смена должна быть серверной: «offline-shift-…» сервер не знает, такой чек — старым путём
        // (он же решит, в очередь или нет).
        var shiftId = PosApp.ActiveShiftId;
        if (!Guid.TryParse(shiftId, out _))
            return null;

        var cartJson = _cart.GetRawText();
        var body = QuickCheckoutBody.TryBuild(
            cartJson,
            request.PaymentMethod,
            request.CashReceived,
            request.NonCashReceived,
            request.ClientId,
            shiftId,
            request.ConsultantId,
            request.ConsultantCommissionEnabled,
            request.ConsultantCommissionPercent,
            request.PrintReceipt,
            out var unsupported,
            request.ClientObjectId,
            request.OverrideCreditLimit,
            allowNegativeStock: request.AllowNegativeStock, // 2026-12-23: «Продать по PIN владельца» после insufficient_stock
            allowCarcass: CarcassAllowedForThisCheck, // 2026-12-23 (аудит №6, Н-1): после отказа по туше этот чек — без carcass_id
            includeDeletedItems: true); // 2026-12-25: строки, убранные из чека до оплаты, — в серверный журнал (CartDeletions)
        if (body == null)
        {
            PosLogger.Log($"PAY quick: не подходит ({unsupported}) — старый путь.", "PAYMENT");
            return null;
        }

        // 2026-12-23 (аудит №3 кассы, п. 5): продажа в минус выключена, а не хватает лишь хвоста округления пачки — allow_negative_stock только если свежий серверный остаток
        // ВСЕХ товаров чека это подтверждает (иначе флаг на весь чек пропустил бы в минус соседний товар с устаревшим местным остатком). В ключ повтора поле не входит.
        if (CheckoutRetryPolicy.ShouldCheckPackTail(request.AllowNegativeStock, body) // 2026-12-24 (аудит кассы №11, п. 5): условие — в CheckoutRetryPolicy
            && await NegativeStockPolicy.PackTailShortageVerifiedAsync(body, cancellationToken).ConfigureAwait(false))
            body[NegativeStockPolicy.BodyField] = true;

        // 2026-12-24 (аудит кассы №12, Б-3): итог быстрого пути — decimal (TotalDueMoney); сверки итогов ниже — в decimal, double — только для подписей и старых сигнатур.
        var totalMoney = CartTotalsCalculator.Calculate(_cart.Root).TotalDueMoney;
        var total = (double)totalMoney;

        // 2026-09-28, денежный баг продажи №1136: окно оплаты показало 50,00, кассир взял 50, а
        // продажа ушла на 42,50 (акцию товара сервер применил сам, касса её не видела). Теперь
        // итог, который получится у сервера из ЭТОГО тела, сверяется с итогом окна оплаты ДО
        // отправки. Не сошлось больше чем на 0,01 — быстрым путём не отправляем: старый путь
        // перенесёт чек в серверную корзину и сверит её итог с окном оплаты ещё до проведения
        // продажи (CheckoutAsync), а при расхождении остановит оплату с понятным кассиру текстом.
        var bodyTotal = QuickCheckoutBody.ComputeTotal(body);
        // 2026-12-10 (аудит 10.12, дыра 1): с promo_code скидки на чек в теле нет (её считает сервер), и итог тела всегда больше итога окна оплаты — проверка ниже отправляла КАЖДЫЙ чек с серверным
        // купоном старым путём со скидкой как с ручной. Итог со скидкой купона — итог снимка чека; расхождение с сервером ловит expected_total (409 total_mismatch).
        // 2026-12-11 (аудит 11.12, блокер 6): без признака pos_quote (нет expected_total) итог с купоном никто не сверял — теперь сверяем итог тела со скидкой купона, посчитанный кассой
        // (QuickCheckoutBody.TryGetCouponLocalTotal: позиции тела, их скидки и акции + скидка купона), с итогом окна оплаты. Не сошлось — продажа не уходит (ниже).
        var couponInBody = body.ContainsKey(QuickCheckoutBody.PromoCodeField);
        if (couponInBody)
            bodyTotal = QuickCheckoutBody.TryGetCouponLocalTotal(body, out var couponLocalTotal) ? couponLocalTotal : total;
        var expectedMoney = request.ExpectedTotal is { } windowTotal ? QuantityRules.ToMoneyDecimal(windowTotal) : totalMoney;
        var expectedTotal = (double)expectedMoney;
        if (couponInBody && MoneyDiffers(bodyTotal, expectedMoney))
        {
            // Старый путь чек с купоном не проводит (PosCheckoutService: HasServerCoupon), поэтому сразу понятный отказ: оплата не проведена, купон снимается, деньги не берём.
            PosLogger.Log($"PAY quick: итог с купоном {bodyTotal:0.00} ≠ итог окна оплаты {expectedTotal:0.00} (снимок чека {total:0.00}) — продажа с купоном не отправлена.", "WARNING");
            return PosCheckoutResult.CouponFailure(CouponStopPrefix() + Tr.T(
                $"Итог чека с купоном ({bodyTotal:0.00} сом) не совпал с итогом окна оплаты ({expectedTotal:0.00} сом). Отсканируйте купон заново и повторите оплату.",
                $"Купон менен чектин жыйынтыгы ({bodyTotal:0.00} сом) төлөм терезесиндеги жыйынтыкка ({expectedTotal:0.00} сом) дал келген жок. Купонду кайра сканерлеп, төлөмдү кайталаңыз.",
                $"The receipt total with the coupon ({bodyTotal:0.00} som) does not match the payment window total ({expectedTotal:0.00} som). Scan the coupon again and repeat the payment.",
                $"Kuponlu fiş toplamı ({bodyTotal:0.00} som) ödeme penceresindeki toplamla ({expectedTotal:0.00} som) uyuşmadı. Kuponu yeniden okutup ödemeyi tekrarlayın.",
                $"Kuponli chek jami ({bodyTotal:0.00} so'm) to'lov oynasidagi jamiga ({expectedTotal:0.00} so'm) mos kelmadi. Kuponni qayta skanerlab, to'lovni takrorlang."));
        }
        if (MoneyDiffers(bodyTotal, expectedMoney))
        {
            PosLogger.Log(
                $"PAY quick: итог запроса {bodyTotal:0.00} ≠ итог окна оплаты {expectedTotal:0.00} (снимок чека {total:0.00}) — " +
                $"быстрым путём не отправлено, сверка через серверную корзину. Тело: {body.ToJsonString()}",
                "WARNING");
            return null;
        }

        // 2026-11-06 (аудит №5, Л5-01): ключ повтора привязан к составу/суммам/способу оплаты, а НЕ к полям устройства: признак checkout_branch мог «мигнуть» между
        // первой попыткой с неясным исходом и повтором — тело менялось, ключ становился новым, «в долг» могло пройти дважды.
        var normalized = QuickCheckoutBody.Fingerprint(body);
        if (_quickKey == null || !string.Equals(_quickKeyFingerprint, normalized, StringComparison.Ordinal)
            || !string.Equals(_quickKeyCheckToken, _checkoutToken, StringComparison.Ordinal))
        {
            _quickKeyCheckToken = _checkoutToken;
            // 2026-10-29 (аварийный аудит, п. 2): тот же платёж «в долг»/смешанный с неясным исходом (в том числе до перезапуска кассы) —
            // повтор уходит прежним ключом, сервер вернёт прежнюю продажу (replayed). Только для ТОГО ЖЕ чека: у следующего покупателя
            // с таким же составом ключ должен быть новым, иначе его продажа «превратится» в повтор чужой.
            if (_unknownCheckout is { QuickKey: { Length: > 0 } restoredKey } pendingQuick
                && pendingQuick.QuickBody is { Length: > 0 } pendingBody
                && string.Equals(QuickCheckoutBody.Fingerprint(pendingBody), normalized, StringComparison.Ordinal)
                && IsSameCheckAsUnknown(pendingQuick))
            {
                _quickKey = restoredKey;
                _quickKeyMaybeSent = restoredKey;
                _quickKeyDevice = QuickCheckoutBody.DeviceFields(pendingBody); // поля устройства — как в первой попытке (с диска)
                _quickKeyWithoutPrepayMethod = QuickCheckoutBody.LacksPrepaymentMethod(pendingBody); // 2026-12-05
                PosLogger.Log($"PAY quick: повтор неясной оплаты ({pendingQuick.Method}) тем же ключом {restoredKey}.", "PAYMENT");
            }
            else
            {
                _quickKey = Guid.NewGuid().ToString("N");
                _quickKeyDevice = QuickCheckoutBody.DeviceFields(body.ToJsonString());
                _quickKeyWithoutPrepayMethod = false;
            }
            _quickKeyFingerprint = normalized;
        }

        // Тело уходит с теми полями устройства, что были при создании ключа (а не с теми, что дал признак в эту секунду).
        if (_quickKeyDevice is not null)
            QuickCheckoutBody.ReplaceDeviceFields(body, _quickKeyDevice);
        if (_quickKeyWithoutPrepayMethod && body["payment"] is System.Text.Json.Nodes.JsonObject paymentNode)
            paymentNode.Remove(PrepaymentMethod.Field); // 2026-12-05: тем же телом, что и первая отправка этого ключа
        var fingerprint = body.ToJsonString(); // записывается на диск вместе с ключом; сравнивается всегда через QuickCheckoutBody.Fingerprint

        var key = _quickKey;

        // 2026-12-03 (владелец: «верни отправку чеков как было! сразу падает на офлайн! делай отправку фоново, чтобы оплата проходила моментально»): чек оформляется локально
        // СРАЗУ — атомарная запись в очередь с ключом = Idempotency-Key, остатки/смена/долг учитываются как у чека в очереди; отправка начинается немедленно в фоне
        // (SyncService.SendInBackground) тем же ключом, повторы с паузами; «офлайн» не объявляется. Где без сервера нельзя — прежний путь с ожиданием (см. BackgroundBlocker).
        if (request.BackgroundSend && BackgroundBlocker(request, cartJson, total, key, body) is null)
        {
            PosLogger.Log($"PAY background: чек оформлен локально, отправка в фоне, ключ {key}, method={request.PaymentMethod}, total={total:0.00}.", "PAYMENT");
            DisarmServerWait();
            request.Wait?.End();
            var bg = await CompleteOfflineCheckoutAsync(request, cartJson, total, null, entryId: key, quickAttempted: true, background: true).ConfigureAwait(false);
            if (bg.SavedOffline)
            {
                ForgetQuickKey();
                ClearInFlight(key);
            }

            return bg;
        }
        else if (request.BackgroundSend)
            PosLogger.Log($"PAY background: не применим ({BackgroundBlocker(request, cartJson, total, key, body)}) — ждём сервер прежним путём.", "PAYMENT");

        // 2026-10-29 (приёмка 1.17.65, В-1): ключ и тело — на диск ДО отправки (атомарно, с fsync) для ВСЕХ способов оплаты. Раньше запись была только при
        // неясном исходе: сбой процесса через 150 мс после «Оплатить» не оставлял следов, и повторное «Оплатить» уходило с новым ключом — вторая продажа.
        // Запись снимается при определённом исходе (успех, отказ по существу, чек в очереди с этим ключом).
        MarkQuickInFlight(request, key, fingerprint);
        var lines = CartDisplayHelper.EnumerateItems(_cart.Root).Count();
        // Первая попытка — по размеру чека; повтор короче: при «чёрной дыре» в сети кассир не
        // должен ждать дольше, чем ждал раньше подготовку корзины (25 с), до ухода в очередь.
        var timeout = TimeSpan.FromSeconds(Math.Min(60, 15 + 0.1 * lines));
        var sw = Stopwatch.StartNew();
        PosLogger.Log(
            $"PAY quick checkout: key={key}, lines={lines}, method={request.PaymentMethod}, total={total:0.00}",
            "PAYMENT");

        JsonElement response = default;
        var done = false;
        Exception? transient = null;
        var server500 = 0;
        var budgetExpired = false;
        // 2026-10-27 (Б-03 сервера, PRICE_SYNC): строгая проверка цены — сервер не проведёт чек с устаревшей ценой строки (409 price_changed).
        // Сервер без Б-03 заголовок не знает и ведёт себя как раньше.
        var strictPrice = ServerPriceContract.StrictPriceEnabled;
        var keyMaybeSentBefore = string.Equals(_quickKeyMaybeSent, key, StringComparison.Ordinal);
        // 2026-10-30 (приёмка 1.17.66, «Важно» 1): 429 — сервер ЖИВ и просит паузу, а не «молчит». throttled429 — сколько раз подряд ответил 429; maybeProcessed — был ли
        // за эту оплату исход, после которого продажа МОГЛА пройти (таймаут, 5xx…): чистый 429 сервер отклоняет до обработки, продажи нет. deferNow — кассир уже выбрал «Отложить в очередь».
        var throttled429 = 0;
        var busyGiveUp = false;
        var maybeProcessed = keyMaybeSentBefore;
        var deferNow = request.DeferToQueue && IsQueueablePayment(request.PaymentMethod);
        if (deferNow)
            PosLogger.Log($"PAY quick: кассир отложил чек в очередь после «Сервер занят» — на сервер не идём, ключ {key}.", "PAYMENT");
        // 2026-11-28 (ответ Умара 28.11): 409 in_progress (+ Retry-After: 1) — сервер ещё выполняет первый запрос с этим ключом. Повторяем тем же ключом через Retry-After, до трёх раз сверх обычных
        // попыток; это не авария сервера и не повод класть чек в очередь сразу (см. CheckoutIdempotency).
        var inProgressGiveUp = false;
        var couponRefusedOnRetry = false; // 2026-12-11 (аудит 11.12, блокер 2)
        for (var attempt = 1; attempt <= 3 && !done && !deferNow; attempt++)
        {
            // 409 price_changed верим только на самую первую отправку этого ключа: на повтор после обрыва/таймаута продажа с ним уже могла пройти.
            var priceRefusalIsFinal = !keyMaybeSentBefore && attempt == 1;
            _quickKeyMaybeSent = key;
            try
            {
                // 2026-10-30 (приёмка 1.17.66, «Важно» 1): пауза 429 (щит ждёт её внутри запроса) входит в срок запроса, иначе таймаут срабатывает раньше паузы.
                var attemptTimeout = (attempt == 1 ? timeout : TimeSpan.FromSeconds(Math.Min(15, timeout.TotalSeconds))) + ApiThrottle.RemainingBlock;
                response = await quickApi.PosQuickCheckoutAsync(body, key, attemptTimeout, strictPrice, serverWait).ConfigureAwait(false);
                done = true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            // 2026-12-25 (ответ бэкенда #0028a): 400 из-за списка удалений (fields: deleted_items[N]…) — продажа не записана, ключ не занят. Продажу не теряем и на старый путь не уходим:
            // тот же чек ТЕМ ЖЕ ключом без списка (попытка не считается), список — из чека убирается (очередь/повтор его не пошлют) и уходит отдельным POST один раз, в фоне.
            catch (ApiException ex) when (body.ContainsKey(CartDeletions.BodyField) && CartDeletions.IsBodyError(ex))
            {
                PosLogger.Log($"PAY quick: 400 по deleted_items ({DescribeQuickError(ex)}) — повтор тем же ключом {key} без списка, удаления — отдельно.", "WARNING");
                var deleted = body[CartDeletions.BodyField] as System.Text.Json.Nodes.JsonArray;
                body.Remove(CartDeletions.BodyField);
                cartJson = CartDeletions.StripFromCartJson(cartJson) ?? cartJson;
                try
                {
                    if (_cart.HasCart)
                        ReceiptSnapshotCartEditor.PatchDeletedItems(_cart, null);
                }
                catch (Exception stripEx)
                {
                    PosLogger.Log("PAY quick: список удалений из чека не убран: " + stripEx.Message, "WARNING");
                }

                if (deleted is { Count: > 0 })
                    CartDeletions.SendInBackground(_salesApi as IPosCartDeletionsApi, (System.Text.Json.Nodes.JsonArray)deleted.DeepClone(), shiftId, "оплата " + key);
                attempt--;
            }
            catch (ApiException ex) when (priceRefusalIsFinal && ServerPriceContract.IsPriceChanged(ex))
            {
                // 2026-10-27: 409 price_changed — продажа НЕ проведена (сервер ничего не создал). Это не «запрос с этим ключом ещё выполняется»
                // (409 ниже повторяет тем же ключом) и не отказ «в старый путь»: старый путь отправил бы те же устаревшие цены без строгой
                // проверки. Ключ забываем — после обновления цен тело изменится, и это уже другая продажа с новым ключом. Кассир возвращается
                // в окно оплаты (BasketPanelViewModel) с актуальными ценами.
                ForgetQuickKey();
                ClearInFlight(key); // 2026-10-29 (В-1): исход определён — продажи нет
                var changes = ServerPriceContract.ParseMismatch(ex.Payload);
                PosLogger.Log(
                    $"PRICE_SYNC: сервер отклонил чек (409 price_changed) за {sw.ElapsedMilliseconds} мс — продажа не проведена. "
                    + (changes.Count > 0 ? ServerPriceContract.Describe(changes) : "список price_mismatch не пришёл — цены будут запрошены."),
                    "PRICE_SYNC");
                return PosCheckoutResult.PriceChangedFailure(
                    Tr.T("Цена товара изменилась с момента добавления в чек. Продажа НЕ проведена — чек обновляется по актуальным ценам.",
                        "Товардын баасы чекке кошулгандан бери өзгөрдү. Сатуу ӨТКӨРҮЛГӨН ЖОК — чек азыркы баалар боюнча жаңыртылууда.",
                        "The product price has changed since it was added to the receipt. The sale was NOT recorded — the receipt is being updated with the current prices.",
                        "Ürün fiyatı fişe eklendiğinden beri değişti. Satış KAYDEDİLMEDİ — fiş güncel fiyatlarla yenileniyor.",
                        "Mahsulot narxi chekka qo'shilganidan beri o'zgardi. Sotuv O'TKAZILMADI — chek joriy narxlar bo'yicha yangilanmoqda."),
                    changes);
            }
            catch (ApiException ex) when (priceRefusalIsFinal && PosQuoteService.IsTotalMismatch(ex))
            {
                // 2026-11-27 (expected_total, ответ Умара «pos/quote/»): 409 total_mismatch — продажа НЕ создана (итог сервера другой: акции/цены изменились).
                // Это не «ключ ещё выполняется» (409 ниже повторяет тем же ключом): верим только первой отправке ключа. Ключ забываем — после пересчёта тело другое.
                ForgetQuickKey();
                ClearInFlight(key);
                PosLogger.Log($"PROMO_V2: сервер отклонил чек (409 total_mismatch) за {sw.ElapsedMilliseconds} мс — продажа не проведена. {ex.Payload?.GetRawText()}", "WARNING");
                return PosCheckoutResult.TotalMismatchFailure(PosQuoteService.MismatchText(ex.Payload!.Value, cartJson), ex.Payload?.Clone());
            }
            // 2026-12-19 (аудит 19.12): carcass_not_found / carcass_conflict — выбранной туши уже нет или она занята. Верим отказу только на ПЕРВУЮ отправку ключа (как price_changed): продажи нет (иначе пришёл бы 200-повтор),
            // поэтому уходим на старый путь БЕЗ carcass_id — сервер спишет по FIFO — и показываем кассиру тост. 409 carcass_conflict без этой ветки считался бы «временным» и крутился бы тем же ключом.
            // Ключ уже мог уйти (повтор/неясный исход) — сюда не попадаем: чек остаётся с тем же ключом и телом, в очереди его разберёт досылка (на проверку, без повторной продажи с другим телом).
            catch (ApiException ex) when (priceRefusalIsFinal && ServerCarcasses.IsRefusal(ex))
            {
                ForgetQuickKey();
                ClearInFlight(key);
                ServerCarcasses.Invalidate();
                if (HasServerCoupon)
                {
                    PosLogger.Log($"PAY quick: сервер отказал по туше ({ex.StatusCode}) при купоне в чеке — продажа не проведена, на старый путь со скидкой не уходим. {DescribeQuickError(ex)}", "WARNING");
                    return FailedFor(ex);
                }

                _quickCarcassFallbackNote = ServerCarcasses.FallbackToast();
                _quickNoCarcassCheck = CurrentCheckKey; // 2026-12-23 (аудит №6, Н-1): повтор этого чека — без carcass_id
                PosLogger.Log($"PAY quick: сервер отказал по туше ({ex.StatusCode}) — продажи нет, старый путь без carcass_id (по FIFO), кассиру тост. {DescribeQuickError(ex)}", "PAYMENT");
                return null;
            }
            catch (ApiException ex) when (BelowCostGuard.IsServerDenial(ex))
            {
                // 2026-11-13 (сервер bc1112): скидка ниже закупки без права can_sell_below_cost — отказ ДО записи продажи (даже на повтор ключа: проведённая продажа вернулась бы 200).
                // Ни старым путём, ни очередью это не лечится: чек остаётся в кассе, кассиру — понятный текст (уменьшить скидку / позвать старшего).
                ForgetQuickKey();
                ClearInFlight(key);
                PosLogger.Log($"PAY quick: сервер отказал — продажа ниже закупки без права can_sell_below_cost ({ex.StatusCode}). {DescribeQuickError(ex)}", "WARNING");
                return PosCheckoutResult.Failed(BelowCostGuard.ServerDeniedText(ex, cartJson));
            }
            // 2026-12-23 (решение владельца): 400 insufficient_stock на ПЕРВУЮ отправку ключа — продажа НЕ создана (проведённая вернулась бы 200-повтором). Раньше уходили на старый путь,
            // который без allow_negative_stock получал тот же отказ, и кассир видел только текст. Теперь — понятный отказ с признаком: окно кассы предложит «Продать по PIN владельца»
            // и повторит оплату с allow_negative_stock: true ТЕМ ЖЕ ключом (ответ бэкенда #0019a: отказ ключ не занимает, allow_negative_stock в отпечаток ключа не входит).
            // Повтор после неясного исхода (keyMaybeSentBefore / attempt > 1) сюда не попадает — там сначала журнал ключей (ниже).
            // 2026-12-23 (аудит №5 кассы, п. 5): в том же отказе есть запрет просрочки (expired_batch) или резерва (reserved_stock) — allow_negative_stock снял бы и их,
            // поэтому PIN не предлагаем: честный список товаров с причинами, продажа не проведена.
            catch (ApiException ex) when (priceRefusalIsFinal && ServerErrorCodes.IsMixedStockRefusal(ex))
            {
                ForgetQuickKey();
                ClearInFlight(key);
                PosLogger.Log($"PAY quick: сервер отказал — нехватка вместе с запретом просрочки/резерва ({string.Join(", ", ServerErrorCodes.AllCodes(ex))}), PIN «в минус» не предлагается. {DescribeQuickError(ex)}", "WARNING");
                return PosCheckoutResult.Failed(ServerErrorCodes.MixedStockRefusalText(ex));
            }
            // 2026-12-25 (ответ бэкенда #0019a, negative_sale_pin): флаг уже стоял (автоповтор «Продавать без остатка»), а сервер ответил pin_required — флаг от кассира без PIN
            // не принят, продажи нет. Тот же отказ с признаком: окно кассы спросит PIN один раз (CheckoutRetryPolicy.AfterAutoRetry), а не общий текст ошибки.
            catch (ApiException ex) when (priceRefusalIsFinal && (!request.AllowNegativeStock || ServerErrorCodes.IsStockPinRequired(ex)) && ServerErrorCodes.Is(ex, ServerErrorCodes.InsufficientStock))
            {
                // 2026-12-23 (ответ бэкенда #0019a): отказ insufficient_stock ключ НЕ занимает — повтор после подтверждения уходит ПРЕЖНИМ Idempotency-Key (allow_negative_stock
                // в отпечаток ключа не входит). Ключ остаётся, но «мог уйти» снимается: повтор — снова первая отправка, отказы на него однозначны.
                _quickKeyMaybeSent = null;
                ClearInFlight(key);
                var note = ServerErrorCodes.InsufficientStockJournal(ex);
                PosLogger.Log($"PAY quick: сервер отказал — не хватает товара (400 insufficient_stock), продажа не проведена. Нехватка: {(string.IsNullOrEmpty(note) ? "список не пришёл" : note)}. {DescribeQuickError(ex)}", "PAYMENT");
                // 2026-12-23 (аудит №5 кассы, У-1): текст для окна PIN — без совета «включите в настройках» (кассиру он бесполезен), на языке кассы.
                return PosCheckoutResult.InsufficientStockFailure(ServerErrorCodes.InsufficientStockText(ex, settingsHint: false) ?? PaymentErrorMessages.ForCashier(ex), note,
                    ServerErrorCodes.IsStockPinRequired(ex));
            }
            catch (ApiException ex) when (ServerErrorCodes.IsHardwareError(ex))
            {
                // 2026-11-14 (ответ Умара 13.11 вечер, строймаркет): упаковка не найдена / конфликт единиц / шаг и минимум количества / чужой объект / лимит долга клиента — отказ ДО записи продажи.
                // Старым путём это не лечится (он продал бы без этих проверок — в том числе мимо лимита долга), очередью тоже: чек остаётся в кассе, кассиру — понятный текст.
                // credit_limit_exceeded: владелец/админ может повторить оплату с override_credit_limit (BasketPanelViewModel спрашивает).
                ForgetQuickKey();
                ClearInFlight(key);
                PosLogger.Log($"PAY quick: сервер отказал по строймаркету ({ex.StatusCode}). {DescribeQuickError(ex)}", "WARNING");
                var ownerCanOverride = EmployeeAccessGate.CurrentUserIsOwnerOrAdmin();
                var text = ServerErrorCodes.HardwareFriendly(ex, ownerCanOverride) ?? PaymentErrorMessages.ForCashier(ex);
                return ServerErrorCodes.IsCreditLimitExceeded(ex) ? PosCheckoutResult.CreditLimitFailure(text) : PosCheckoutResult.Failed(text);
            }
            // 2026-12-11 (аудит 11.12, блокер 2): отказу по купону верим только на самую первую отправку ключа — как отказу по цене (priceRefusalIsFinal).
            catch (ApiException ex) when (priceRefusalIsFinal && HasServerCoupon && CouponsApi.CouponReason(ex) is not null)
            {
                // 2026-12-10 (аудит 10.12, дыра 1): сервер отказал по купону (coupon_used/expired/wrong_client…, в том числе 409 — иначе он считался бы «временным» и чек ушёл бы в очередь со скидкой купона).
                // Продажа не проведена (проведённая вернулась бы 200-повтором), на старый путь и в очередь не уходим: купон снимается из чека, кассир решает, продавать ли без него.
                var couponReason = CouponsApi.CouponReason(ex)!;
                ForgetQuickKey();
                ClearInFlight(key);
                PosLogger.Log($"PAY quick: сервер отказал по купону ({ex.StatusCode}, {couponReason}) — продажа не проведена, купон снимается из чека. {DescribeQuickError(ex)}", "WARNING");
                return PosCheckoutResult.CouponFailure(CouponStopPrefix() + CouponsApi.MessageFor(couponReason));
            }
            catch (ApiException ex) when (HasServerCoupon && CouponsApi.CouponReason(ex) is not null)
            {
                // 2026-12-11 (аудит 11.12, блокер 2): «купон использован» на ПОВТОРЕ ключа не доказывает «продажи нет»: первая отправка могла пройти (ответ потерялся) и сама погасить купон,
                // а сервер проверил купон раньше ключа. Раньше касса писала «оплата не проведена, купон снят» — кассир продавал второй раз. Теперь как у остальных 4xx на повторе:
                // исход неизвестен, тот же ключ — в очередь (досылка получит «replayed» или отдаст чек на проверку) или запись «неясная оплата» для «в долг»/смешанной. Второй продажи нет.
                transient = ex;
                maybeProcessed = true;
                couponRefusedOnRetry = true;
                PosLogger.Log($"PAY quick: отказ по купону ({ex.StatusCode}, {CouponsApi.CouponReason(ex)}) на повтор уже отправленного ключа — исход неизвестен, только тот же ключ. {DescribeQuickError(ex)}", "WARNING");
                break;
            }
            catch (ApiException ex) when (ServerErrorCodes.IsSerialError(ex))
            {
                // 2026-11-13 (сервер sn1311, «Электроника»): серийный номер не принят (уже продан / больше, чем штук / повтор в строке / слишком длинный) — отказ ДО записи продажи
                // (проведённая продажа с этим ключом вернулась бы 200). Ни старым путём, ни очередью это не лечится: чек остаётся в кассе, кассиру — понятный текст.
                ForgetQuickKey();
                ClearInFlight(key);
                PosLogger.Log($"PAY quick: сервер отказал по серийному номеру ({ex.StatusCode}). {DescribeQuickError(ex)}", "WARNING");
                return PosCheckoutResult.Failed(ServerErrorCodes.SerialFriendly(ex) ?? PaymentErrorMessages.ForCashier(ex));
            }
            catch (ApiException ex) when (ex.StatusCode == 500)
            {
                transient = ex;
                maybeProcessed = true;
                PosLogger.Log($"PAY quick: 500 (попытка {attempt}): {DescribeQuickError(ex)}", "WARNING");
                if (++server500 >= 2)
                {
                    // 2026-10-29 (аварийный аудит, п. 3): раньше после двух 500 касса уходила старым путём БЕЗ ключа — если 500 пришёл уже после
                    // записи продажи, получался дубль. Теперь ключ остаётся за чеком: наличные/безнал встают в очередь с этим же ключом (досылка
                    // получит «replayed» или проведёт), «в долг»/смешанная — запись «неясная оплата» на диске (см. блок !done ниже).
                    PosLogger.Log("PAY quick: сервер дважды ответил 500 — не уходим на путь без ключа, чек в очередь/сверку с тем же ключом.", "PAYMENT");
                    break;
                }
            }
            catch (ApiException ex) when (CheckoutIdempotency.IsInProgress(ex))
            {
                // 2026-11-28 (ответ Умара): «запрос с этим ключом ещё выполняется» — продажа МОГЛА пройти (maybeProcessed), поэтому только тот же ключ, никакого старого пути.
                transient = ex;
                maybeProcessed = true;
                // 2026-12-03 (оплата не ждёт сервер): «ещё выполняется» — не ждём Retry-After на пути кассира, чек сразу в очередь с тем же ключом; досылка повторит через Retry-After сама
                // (SyncService.QuickReplay), а при одновременной досылке и первом запросе «ещё выполняется» остаётся временным ответом (не «Требует проверки»).
                inProgressGiveUp = true;
                PosLogger.Log($"PAY quick: 409 in_progress — чек сразу в очередь с тем же ключом {key} (досылка повторит). {CheckoutIdempotency.DescribeForLog(ex, key)}", "PAYMENT");
                break;
            }
            catch (ApiException ex) when (CheckoutIdempotency.IsConflict(ex))
            {
                // 2026-11-28 (ответ Умара): idempotency_conflict — этот ключ сервер уже видел с ДРУГИМ телом (сравнивается всё, кроме source/device_key/device_name). Тот же запрос вслепую не повторяем:
                // ответ будет тем же. Продажа с первым телом могла пройти — на путь без ключа не уходим; чек в очередь с этим ключом, где досылка сверит исход по ключу и при необходимости отдаст человеку.
                transient = ex;
                maybeProcessed = true;
                PosLogger.Log($"PAY quick: 409 idempotency_conflict — ключ уже занят запросом с другим телом, повторно не шлём. {CheckoutIdempotency.DescribeForLog(ex, key)}", "WARNING");
                break;
            }
            catch (ApiException ex) when (IsQuickTransientStatus(ex.StatusCode))
            {
                transient = ex;
                if (ex.StatusCode == 429)
                {
                    // 2026-10-30 (приёмка 1.17.66, «Важно» 1): сервер отклонил запрос ДО обработки (ограничение частоты) — продажи нет. Срок ответа уже продлён на паузу
                    // (ServerOutageMonitor.NoteThrottled → CheckoutAsync), повтор щит выдержит сам. Второй 429 подряд — не крутим дальше: «Сервер занят», выбор кассира.
                    PosLogger.Log($"PAY quick: 429 «сервер занят» (попытка {attempt}), пауза {ApiThrottle.RemainingBlock.TotalSeconds:0} с, повтор тем же ключом.", "WARNING");
                    // 2026-12-03 (оплата не ждёт сервер): первый же 429 — не крутим повтор и не спрашиваем кассира, чек сразу в очередь с тем же ключом.
                    throttled429++;
                    busyGiveUp = true;
                    break;
                }
                else
                {
                    maybeProcessed = true;
                    PosLogger.Log($"PAY quick: {ex.StatusCode} (попытка {attempt}), повтор тем же ключом.", "WARNING");
                }
            }
            // 2026-12-23 (аудит №5 кассы, п. 4, Б-2): insufficient_stock на ПОВТОР уже отправленного ключа — отказу самому по себе не верим (первая отправка могла пройти),
            // но и в очередь сразу не ставим: досылка с offline: true увела бы остаток в минус без PIN. Сначала журнал ключей сервера: продажи с этим ключом нет
            // (ключа нет / прошлая попытка не удалась / сохранён отказ) — исход известен, кассе отказ с признаком → окно PIN владельца. Журнал молчит или продажа есть — как раньше (ниже).
            catch (ApiException ex) when (keyMaybeSentBefore || attempt > 1)
            {
                // 2026-12-23 (аудит №5 кассы, п. 4, Б-2): insufficient_stock на ПОВТОР уже отправленного ключа — отказу самому по себе не верим (первая отправка могла пройти),
                // но и в очередь сразу не ставим: досылка с offline: true увела бы остаток в минус без PIN. Сначала журнал ключей сервера: продажи с этим ключом нет
                // (ключа нет / прошлая попытка не удалась / сохранён отказ) — исход известен, кассе отказ с признаком → окно PIN владельца. Журнал молчит или продажа есть — как раньше.
                if ((!request.AllowNegativeStock || ServerErrorCodes.IsStockPinRequired(ex)) // 2026-12-25 (negative_sale_pin): флаг без PIN не принят — тоже окно PIN
                    && ServerErrorCodes.Is(ex, ServerErrorCodes.InsufficientStock) && !ServerErrorCodes.IsMixedStockRefusal(ex)
                    && await NoSaleByKeyAsync(quickApi, key, cancellationToken).ConfigureAwait(false))
                {
                    _quickKeyMaybeSent = null;
                    ClearInFlight(key);
                    var shortNote = ServerErrorCodes.InsufficientStockJournal(ex);
                    PosLogger.Log($"PAY quick: insufficient_stock на повтор ключа {key}, журнал ключей: продажи нет — окно PIN владельца, не очередь. Нехватка: {(string.IsNullOrEmpty(shortNote) ? "список не пришёл" : shortNote)}.", "PAYMENT");
                    return PosCheckoutResult.InsufficientStockFailure(ServerErrorCodes.InsufficientStockText(ex, settingsHint: false) ?? PaymentErrorMessages.ForCashier(ex), shortNote,
                        ServerErrorCodes.IsStockPinRequired(ex));
                }
                // 2026-10-29 (аварийный аудит, п. 3): ключ с этим телом уже мог дойти до сервера (прошлый таймаут/обрыв). Отказ 4xx на повтор не
                // доказывает «ничего не создано»: сервер мог проверить остаток/смену раньше ключа, уже после проведённой продажи. Старый путь
                // без ключа создал бы вторую — поэтому как при таймауте: очередь с тем же ключом или запись «неясная оплата».
                transient = ex;
                maybeProcessed = true;
                PosLogger.Log($"PAY quick: отказ {ex.StatusCode} на повтор уже отправленного ключа — на путь без ключа не уходим. {DescribeQuickError(ex)}", "PAYMENT");
                break;
            }
            catch (ApiException ex)
            {
                // Отказ по существу (нет товара, мало остатка, смена не открыта, сессия…). Ничего
                // не создано: при уже проведённом ключе сервер ответил бы 200-повтором.
                ForgetQuickKey();
                ClearInFlight(key); // 2026-10-29 (В-1): исход определён — отказ по существу
                // 2026-12-19: carcass_not_found / carcass_conflict — выбранной туши уже нет или она не подходит: продажу это не блокирует (старый путь ниже идёт без carcass_id, сервер спишет по FIFO),
                // список туш перечитается при следующем показе строки.
                if (ServerCarcasses.IsRefusal(ex))
                    ServerCarcasses.Invalidate();
                _quickShiftRefusal = ShiftRefusal.LastShiftOf(ex); // 2026-12-17: сервер сказал, когда и почему закрыта смена — старый путь отказывает так же, данные понадобятся окну кассы
                // 2026-12-10 (аудит 10.12, дыра 1): в чеке серверный купон (promo_code), отказ не про купон (отказ про купон разобран выше) — старый путь потерял бы promo_code и провёл бы скидку
                // как ручную. Продажу не проводим: кассиру — понятный текст, купон остаётся.
                if (HasServerCoupon)
                {
                    PosLogger.Log($"PAY quick: сервер отказал ({ex.StatusCode}) при купоне в чеке — продажа не проведена, на старый путь со скидкой не уходим. {DescribeQuickError(ex)}", "WARNING");
                    return FailedFor(ex);
                }

                PosLogger.Log(
                    $"PAY quick: отказ {ex.StatusCode} за {sw.ElapsedMilliseconds} мс — старый путь. {DescribeQuickError(ex)}",
                    "PAYMENT");
                return null;
            }
            catch (HttpRequestException ex)
            {
                // Нет сети — повтор сейчас не поможет, очередь дошлёт тем же ключом.
                transient = ex;
                // 2026-11-02 (К2-14, аудит №2): отказ соединения ДО отправки (DNS, отказ, сеть/узел недоступны) — запрос на сервер точно не уходил; «оплата могла пройти» тут неправда.
                if (!DefinitelyNotSent(ex))
                    maybeProcessed = true;
                break;
            }
            catch (OperationCanceledException ex)
            {
                // Истёк наш таймаут запроса или окно ожидания оплаты. Продажа могла пройти —
                // повторяем тем же ключом (если есть время) или ставим в очередь с ним же.
                transient = ex;
                maybeProcessed = true;
                if (serverWait.IsCancellationRequested)
                {
                    budgetExpired = true;
                    PosLogger.Log($"PAY quick: сервер не ответил за {answerBudget.TotalSeconds:0.0} с (попытка {attempt}).", "WARNING");
                    break;
                }

                PosLogger.Log($"PAY quick: таймаут (попытка {attempt}).", "WARNING");
                if (attempt >= 2)
                    break;
            }

            if (!done && attempt < 3)
            {
                // 2026-09-29: паузы между повторами — 0,25 и 0,5 с вместо 1 и 2 с: при сбое сервера
                // все три попытки укладываются в окно ожидания оплаты (владелец: не больше 2 с).
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), serverWait).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    budgetExpired = true;
                    break;
                }
            }
        }

        if (!done)
        {
            PosLogger.Log(
                $"PAY quick: сервер не ответил ({transient?.GetType().Name}: {transient?.Message}) — в очередь с ключом {key}.",
                "PAYMENT");
            // 2026-09-29: оплата исчерпала повторы или окно ожидания — сервер объявляется
            // недоступным сразу (ServerOutageMonitor): следующие чеки уйдут в очередь без ожидания.
            // 2026-10-29: отказ 4xx на повтор ключа — не авария сервера (сервер жив и ответил), аварию не объявляем.
            // 2026-10-30 (приёмка 1.17.66, «Важно» 1): 429 — тоже не авария: сервер жив, просил паузу. Срок мог выйти ПОСЛЕ паузы 429 (budgetExpired) — это «занят», а не «молчит».
            var throttledOnly = deferNow || busyGiveUp || ApiThrottle.IsThrottled(transient)
                                || (budgetExpired && ApiThrottle.ThrottledSince(_payStartedUtc));
            // 2026-12-03 (оплата не ждёт сервер): вопрос «Сервер занят: повторить / отложить» на пути оплаты больше не показывается — чек сразу встаёт в очередь с тем же ключом
            // (ниже); у «в долг» без связи — существующий путь офлайн-долга. Здесь только снимаем «в полёте», если запрос не уходил.
            var queueNow = throttledOnly || budgetExpired || inProgressGiveUp;
            if (throttledOnly && !deferNow)
            {
                // Чистый 429 (продажи нет): запись «в полёте» не нужна, ключ остаётся для повтора (кассир выбирает «Повторить» или «Отложить в очередь»).
                if (!maybeProcessed)
                {
                    ClearInFlight(key);
                    _quickKeyMaybeSent = null;
                }
                else if (_unknownCheckout is { InFlight: true, Warned: false, QuickKey: { Length: > 0 } busyKey } busyRecord && string.Equals(busyKey, key, StringComparison.Ordinal))
                {
                    // 2026-10-30 (приёмка 1.17.67, «Важно» 2): срок мог выйти в щите (запрос не уходил), и запись осталась «в полёте». Кассир только что получил вопрос
                    // «Сервер занят… деньги не принимайте» — он предупреждён: повтор/«Отложить» не должны снова показывать «Оплата могла пройти», сверка по ключу решит исход.
                    _unknownCheckout = busyRecord with { Warned = true };
                    PendingUnknownCheckoutStore.Save(UnknownToEntry(_unknownCheckout));
                }

                PosLogger.Log($"PAY quick: сервер занят (429) ({sw.ElapsedMilliseconds} мс) — аварию не объявляем, чек в очередь с тем же ключом {key}.", "PAYMENT");
            }

            // 2026-11-28 (ответ Умара): 409 in_progress / idempotency_conflict — сервер жив и ответил по существу (занят нашим же прошлым запросом / не принял другое тело): аварию не объявляем.
            if (!throttledOnly && !CheckoutIdempotency.IsIdempotency409(transient) && !couponRefusedOnRetry // 2026-12-11: отказ по купону — сервер жив, не авария
                && (transient is not ApiException { StatusCode: >= 400 and < 500 } refused || IsQuickTransientStatus(refused.StatusCode)))
                ServerOutageMonitor.ReportFailure(Tr.T("оплата", "төлөм", "payment", "ödeme", "to'lov"),
                    budgetExpired
                        ? Tr.T($"сервер не ответил за {answerBudget.TotalSeconds:0.0} с",
                            $"сервер {answerBudget.TotalSeconds:0.0} с ичинде жооп берген жок",
                            $"the server did not answer within {answerBudget.TotalSeconds:0.0} s",
                            $"sunucu {answerBudget.TotalSeconds:0.0} sn içinde yanıt vermedi",
                            $"server {answerBudget.TotalSeconds:0.0} s ichida javob bermadi")
                        : ServerOutageMonitor.Describe(transient ?? new TimeoutException()),
                    hard: true);
            // 2026-10-29 (аварийный аудит, п. 2): «в долг» и смешанную очередь не принимает, а продажа с этим ключом МОГЛА пройти. Раньше кассира
            // отправляли «взять наличные» (вторая продажа + ложный долг), а ключ жил только в памяти. Теперь ключ и тело — на диск, оплата
            // повторяется только тем же составом и тем же ключом (сервер вернёт прежнюю продажу).
            // 2026-12-03: срок вышел / «занят» / «ещё выполняется» — сервер не ответил по существу, ключ на диске: «в долг» идёт тем же путём офлайн-долга с ЭТИМ ключом
            // (как в CheckoutAsync для повтора после неясной оплаты) — если продажа на сервере уже есть, досылка получит «replayed». Остальные неясные исходы (500, конфликт ключа) — как раньше.
            if (!IsQueueablePayment(request.PaymentMethod) && maybeProcessed && !queueNow)
                return SaveUnknownQuickCheckout(request, key, fingerprint);
            // 2026-11-02 (К2-14): «в долг» при отказе соединения (запрос точно не уходил) — сразу офлайн-долг по кэшу клиентов; «смешанная» получит своё понятное «недоступна без связи».
            var notSentDebt = !IsQueueablePayment(request.PaymentMethod) && !maybeProcessed;
            var reason = couponRefusedOnRetry
                ? Tr.T("Сервер ответил отказом по купону на повторную отправку, но первая отправка этого чека могла пройти. Чек поставлен в очередь тем же ключом: второй продажи не будет, если исход не подтвердится — чек попадёт в «Требует проверки».",
                    "Сервер кайра жөнөтүүгө купон боюнча баш тартты, бирок бул чектин биринчи жөнөтүлүшү өтүп кетиши мүмкүн. Чек ошол эле ачкыч менен кезекке коюлду: экинчи сатуу болбойт, натыйжа такталбаса — чек «Текшерүү керек» бөлүмүнө түшөт.",
                    "The server refused the coupon on the repeated submission, but the first submission of this receipt may have gone through. The receipt was queued with the same key: there will be no second sale; if the outcome is not confirmed, the receipt goes to “Needs review”.",
                    "Sunucu tekrar gönderimde kuponu reddetti, ancak bu fişin ilk gönderimi geçmiş olabilir. Fiş aynı anahtarla kuyruğa alındı: ikinci satış olmayacak; sonuç doğrulanmazsa fiş «Kontrol gerekli» bölümüne düşer.",
                    "Server takroriy yuborishda kuponni rad etdi, lekin bu chekning birinchi yuborilishi o'tgan bo'lishi mumkin. Chek o'sha kalit bilan navbatga qo'yildi: ikkinchi sotuv bo'lmaydi; natija tasdiqlanmasa, chek «Tekshirish kerak» bo'limiga tushadi.")
                : deferNow
                ? Tr.T("Сервер был занят (429) — чек отложен в очередь по выбору кассира.", "Сервер бош эмес болчу (429) — чек кассирдин тандоосу боюнча кезекке коюлду.",
                    "The server was busy (429) — the receipt was deferred to the queue at the cashier's choice.", "Sunucu meşguldü (429) — fiş kasiyerin tercihiyle kuyruğa alındı.",
                    "Server band edi (429) — chek kassir tanloviga ko'ra navbatga qo'yildi.")
                : throttledOnly || inProgressGiveUp
                ? Tr.T("Сервер занят или ещё обрабатывает чек — чек поставлен в очередь и отправится сам.", "Сервер бош эмес же чекти али иштетип жатат — чек кезекке коюлду, өзү жөнөтүлөт.",
                    "The server is busy or still processing the receipt — the receipt was queued and will be sent automatically.", "Sunucu meşgul veya fişi hâlâ işliyor — fiş kuyruğa alındı ve kendiliğinden gönderilecek.",
                    "Server band yoki chekni hali ishlamoqda — chek navbatga qo'yildi va o'zi yuboriladi.")
                : Tr.T("Таймаут оплаты или потеря сети.", "Төлөмдү күтүү убактысы бүттү же тармак үзүлдү.",
                "Payment timed out or the connection was lost.", "Ödeme zaman aşımına uğradı veya ağ bağlantısı koptu.",
                "To'lov vaqti tugadi yoki tarmoq uzildi.");
            // 2026-12-23 (аудит №4 кассы, п. 2): связи нет — чек уйдёт из очереди с offline: true, сервер остаток не проверит. При выключенной «Продавать без остатка»
            // (и без согласия владельца на этот чек) сверяем с остатком кассы ДО постановки в очередь: не хватает — запись в журнал и заметное предупреждение кассиру.
            var offlineShortage = !NegativeStockPolicy.EnabledWithoutPin && !request.AllowNegativeStock ? NegativeStockPolicy.LocalShortage(body) : []; // 2026-12-25 (negative_sale_pin): и при PIN на минус
            var offline = await CompleteOfflineCheckoutAsync(request, cartJson, total, reason, entryId: key, quickAttempted: true)
                .ConfigureAwait(false);
            if (offline.SavedOffline && offlineShortage.Count > 0)
            {
                var shortList = string.Join(", ", offlineShortage);
                PosLogger.Log($"PAY quick: связи нет, чек {key} поставлен в очередь без проверки остатка сервером; по остатку кассы не хватает: {shortList}. «Продавать без остатка» выключена — проверить склад.", "WARNING");
                // 2026-12-24 (аудит №10, У2): на плашке — одна короткая строка (на 1024×600 было 2–3 строки); первые 2 товара и «ещё N», полный список и пояснение — в журнале
                var shown = string.Join(", ", offlineShortage.Take(2));
                var more = offlineShortage.Count - 2;
                var tail = more > 0 ? Tr.T($" и ещё {more}", $" жана дагы {more}", $" and {more} more", $" ve {more} tane daha", $" va yana {more}") : "";
                var shortNote = Tr.T($"Без связи, остаток не проверен: не хватает {shown}{tail}.",
                    $"Байланышсыз, калдык текшерилген жок: жетишпейт {shown}{tail}.",
                    $"Offline, stock not checked: short {shown}{tail}.",
                    $"Bağlantısız, stok kontrol edilmedi: eksik {shown}{tail}.",
                    $"Aloqasiz, qoldiq tekshirilmadi: yetishmaydi {shown}{tail}.");
                offline.ServerWarningNote = string.IsNullOrWhiteSpace(offline.ServerWarningNote) ? shortNote : offline.ServerWarningNote + "\n" + shortNote; // 2026-12-23 (аудит №7, дизайн п. 4): каждое предупреждение — своей строкой, а не одним абзацем
            }
            // 2026-11-27: смешанная теперь встаёт в очередь с этим ключом; если записать её не вышло (дата ПК, база), а продажа с ключом МОГЛА пройти —
            // как раньше: ключ и тело на диск, повтор тем же ключом (второй продажи нет).
            // 2026-12-03: то же для «в долг» (офлайн-долг не записан — отказ по кэшу клиента, дата ПК, база): продажа с ключом МОГЛА пройти — ключ и тело на диск, повтор тем же ключом. Вопрос «подтвердить долг» остаётся вопросом.
            if (!offline.SavedOffline && maybeProcessed && !offline.OfflineDebtConfirmRequired
                && (IsMixedPayment(request.PaymentMethod) || !IsQueueablePayment(request.PaymentMethod)))
                return SaveUnknownQuickCheckout(request, key, fingerprint);
            // Долг и смешанную очередь не принимает — ключ остаётся за чеком: повтор оплаты тем же
            // составом вернёт уже проведённую продажу, а не создаст вторую.
            if (offline.SavedOffline || notSentDebt)
            {
                ForgetQuickKey();
                ClearInFlight(key); // 2026-10-29 (В-1): чек в очереди с этим же ключом — очередь сверит исход сама (2026-11-02: или запрос не уходил — сверять нечего)
            }

            return offline;
        }

        // Сервер провёл продажу — окно ожидания больше не нужно (см. CheckoutAsync).
        DisarmServerWait();
        request.Wait?.End(); // 2026-11-01 (К-08): дальше печать/устройства — не «сервер отвечает медленно»
        ForgetQuickKey();
        // 2026-10-29: продажа с ключом из записи «неясная оплата» подтверждена сервером.
        // 2026-10-30 (приёмка 1.17.65, «Важно»: двойная продажа при сбое): запись НЕ стираем до сброса корзины — помечаем «оплата подтверждена» и сохраняем на диск.
        // Если процесс упадёт после ответа сервера, но до очистки чека, повторное «Оплатить» не создаст вторую продажу (QuickUnknownGuard покажет «уже прошла»).
        // Запись снимается, когда чек стал другим (жетон исчез/новый) — см. QuickUnknownGuard.
        MarkQuickPaid(request, key, fingerprint);
        // 2026-10-27 (Б-03): сервер мог провести чек и сообщить price_mismatch (цена строки отличалась от текущей). Нет поля — ничего не делаем.
        var priceMismatch = ServerPriceContract.ParseMismatch(response);
        if (priceMismatch.Count > 0)
            PosLogger.Log($"PRICE_SYNC: продажа проведена, но сервер сообщил price_mismatch: {ServerPriceContract.Describe(priceMismatch)}.", "PRICE_SYNC");
        var replayed = response.ValueKind == JsonValueKind.Object
            && response.TryGetProperty("replayed", out var rp) && rp.ValueKind == JsonValueKind.True;
        var serverTotal = TryReadQuickDecimal(response, "total");
        PosLogger.Log(
            $"PAY quick OK за {sw.ElapsedMilliseconds} мс: number={TryReadQuickText(response, "number") ?? "—"}, " +
            $"total={serverTotal?.ToString("0.00", CultureInfo.InvariantCulture) ?? "—"} (касса {total:0.00}), replayed={replayed}",
            "PAYMENT");

        // 2026-09-28, продажа №1136: продажа уже проведена. Если сервер всё-таки насчитал другую
        // сумму (например, акцию или цену товара поменяли на сайте за минуты до оплаты и касса ещё
        // не подтянула каталог), молчать нельзя: кассир взял деньги по окну оплаты.
        string? mismatchWarning = null;
        if (couponInBody && serverTotal is null)
            PosLogger.Log("PAY quick: продажа с купоном проведена, но сервер не прислал total — итог со скидкой купона сверить нельзя (сверено до отправки).", "WARNING"); // 2026-12-11: аудит 11.12, блокер 6
        if (serverTotal is { } serverSum && Math.Abs(serverSum - expectedMoney) > TotalToleranceMoney)
        {
            var server = (double)serverSum;
            var diff = (double)Math.Abs(serverSum - expectedMoney);
            var number = TryReadQuickText(response, "number") ?? "—";
            PosLogger.Log(
                $"PAY quick: СУММА НЕ СОШЛАСЬ после продажи №{number}: сервер {server:0.00}, окно оплаты {expectedTotal:0.00}, " +
                $"тело {bodyTotal:0.00}. Тело: {body.ToJsonString()}. Ответ: {response.GetRawText()}",
                "WARNING");
            mismatchWarning = server < expectedTotal
                ? Tr.T(
                    $"Внимание: сервер провёл чек №{number} на {server:0.00} сом, а в окне оплаты было {expectedTotal:0.00} сом. Верните покупателю {diff:0.00} сом. Скорее всего, на сайте изменили акцию или цену товара.",
                    $"Көңүл буруңуз: сервер №{number} чекти {server:0.00} сомго өткөрдү, ал эми төлөм терезесинде {expectedTotal:0.00} сом болчу. Сатып алуучуга {diff:0.00} сом кайтарыңыз. Сайтта товардын акциясы же баасы өзгөртүлгөн болушу мүмкүн.",
                    $"Attention: the server recorded receipt No. {number} for {server:0.00} som, but the payment window showed {expectedTotal:0.00} som. Give the customer back {diff:0.00} som. Most likely the product's promotion or price was changed on the website.",
                    $"Dikkat: sunucu {number} numaralı fişi {server:0.00} som olarak kaydetti, ödeme penceresinde ise {expectedTotal:0.00} som vardı. Müşteriye {diff:0.00} som iade edin. Büyük olasılıkla sitede ürünün kampanyası veya fiyatı değiştirildi.",
                    $"Diqqat: server №{number} chekni {server:0.00} so'mga o'tkazdi, to'lov oynasida esa {expectedTotal:0.00} so'm edi. Xaridorga {diff:0.00} so'm qaytaring. Ehtimol, saytda mahsulot aksiyasi yoki narxi o'zgartirilgan.")
                : Tr.T(
                    $"Внимание: сервер провёл чек №{number} на {server:0.00} сом, а в окне оплаты было {expectedTotal:0.00} сом. Не хватает {diff:0.00} сом — доберите у покупателя. Скорее всего, на сайте изменили акцию или цену товара.",
                    $"Көңүл буруңуз: сервер №{number} чекти {server:0.00} сомго өткөрдү, ал эми төлөм терезесинде {expectedTotal:0.00} сом болчу. {diff:0.00} сом жетишпейт — сатып алуучудан алыңыз. Сайтта товардын акциясы же баасы өзгөртүлгөн болушу мүмкүн.",
                    $"Attention: the server recorded receipt No. {number} for {server:0.00} som, but the payment window showed {expectedTotal:0.00} som. {diff:0.00} som is missing — collect it from the customer. Most likely the product's promotion or price was changed on the website.",
                    $"Dikkat: sunucu {number} numaralı fişi {server:0.00} som olarak kaydetti, ödeme penceresinde ise {expectedTotal:0.00} som vardı. {diff:0.00} som eksik — müşteriden tahsil edin. Büyük olasılıkla sitede ürünün kampanyası veya fiyatı değiştirildi.",
                    $"Diqqat: server №{number} chekni {server:0.00} so'mga o'tkazdi, to'lov oynasida esa {expectedTotal:0.00} so'm edi. {diff:0.00} so'm yetishmaydi — xaridordan oling. Ehtimol, saytda mahsulot aksiyasi yoki narxi o'zgartirilgan.");
        }

        var finished = await FinishOnlineCheckoutAsync(
                request,
                cartJson,
                serverTotal is { } st ? (double)st : total,
                response,
                null,
                cancellationToken,
                quickBody: replayed ? null : body) // 2026-12-21: ответ-повтор (replayed) относится к телу ПЕРВОГО запроса — его index/indexes с этим телом не сверяем
            .ConfigureAwait(false);
        finished.TotalMismatchWarning = mismatchWarning;
        if (priceMismatch.Count > 0)
            finished.PriceMismatchNote = ServerPriceContract.MismatchToast(priceMismatch);
        // 2026-11-05 (сервер ceba67c): warnings ответа — продажа уже проведена, чек не ломаем. lines_merged — тост, остальное — журнал.
        var serverWarnings = CheckoutWarnings.Parse(response);
        if (serverWarnings.Count > 0)
        {
            PosLogger.Log($"PAY quick: предупреждения сервера: {CheckoutWarnings.Describe(serverWarnings)}.", "PAYMENT");
            if (CheckoutWarnings.Has(serverWarnings, CheckoutWarnings.LinesMerged))
                finished.ServerWarningNote = ServerErrorCodes.LinesMergedToast();
            // 2026-12-19 (ответ Умара 18–19.12, «Учёт мяса по тушам»): на выбранной туше не хватило — строка целиком ушла по FIFO. Продажа проведена; ненавязчивая подсказка кассиру (тост) и журнал выше.
            if (CheckoutWarnings.CarcassFallbackNote(serverWarnings) is { } carcassNote)
                finished.ServerWarningNote = string.IsNullOrWhiteSpace(finished.ServerWarningNote) ? carcassNote : finished.ServerWarningNote + "\n" + carcassNote; // 2026-12-23 (аудит №7, дизайн п. 4): каждое предупреждение — своей строкой, а не одним абзацем
            // 2026-12-23 (выкатка сервера 24.12): below_cost вместо 400 price_below_cost — продажа проведена, только мягкая подсказка кассиру (без повтора и «нерешённых»)
            if (CheckoutWarnings.BelowCostToast(serverWarnings) is { } belowCostNote)
                finished.ServerWarningNote = string.IsNullOrWhiteSpace(finished.ServerWarningNote) ? belowCostNote : finished.ServerWarningNote + "\n" + belowCostNote; // 2026-12-23 (аудит №7, дизайн п. 4): каждое предупреждение — своей строкой, а не одним абзацем
        }
        return finished;
    }

    /// <summary>2026-12-23 (аудит №5 кассы, п. 4): журнал ключей сервера (GET idempotency/{ключ}/) говорит, что продажи с этим ключом НЕТ: ключа нет, прошлая попытка не удалась
    /// или сохранён отказ. Сбой, старый сервер, «ещё выполняется», «проведена» — false (исход неизвестен, решает очередь тем же ключом). Не дольше 3 с.</summary>
    private static async Task<bool> NoSaleByKeyAsync(IPosQuickCheckoutApi api, string key, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var record = await api.PosIdempotencyRecordAsync(key, cts.Token).ConfigureAwait(false);
            if (record is null)
                return false;
            if (record.IsFailure)
                return true;
            return Api.IdempotencyJournal.Decide(record) is Api.IdempotencyVerdict.NotSent or Api.IdempotencyVerdict.FailedRetry;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
        {
            PosLogger.Log($"PAY quick: журнал ключей не ответил ({ex.GetType().Name}) — исход повтора неизвестен.", "WARNING");
            return false;
        }
    }

    /// <summary>2026-12-03: почему этот чек НЕЛЬЗЯ оформить с отправкой в фоне (null — можно). Такие чеки идут прежним путём с ожиданием ответа сервера (до 2 с, потом очередь):
    /// eKassa (фискальный чек выдаёт сервер), автономный режим/авария (свой офлайн-путь), объект прораба и «сверх лимита» (досылка их не передаёт), ключ уже мог уйти на сервер,
    /// «в долг», который по кэшу клиентов нельзя провести без вопроса/отказа, смешанная с проблемой разбивки, неверная дата ПК.</summary>
    private string? BackgroundBlocker(PosCheckoutRequest request, string cartJson, double total, string key, System.Text.Json.Nodes.JsonObject? body)
    {
        if (NurMarketKassa.Services.Fiscal.FiscalSettings.ServerFiscalizes)
            return "eKassa: фискальный чек выдаёт сервер";
        // 2026-12-23 (аудит №4 кассы, п. 2, Б-2; решение владельца 23.12): «Продавать без остатка» ВЫКЛЮЧЕНА — в минус только по PIN владельца. Фоновая досылка уходит с offline: true,
        // и сервер такой чек на остаток не проверяет (две кассы, последняя единица — вторая продавала её ещё раз без PIN). Поэтому при связи чек ждёт ответа сервера быстрым путём
        // (как «в долг»): отказ insufficient_stock → окно PIN владельца. Без связи (срок ответа вышел, авария) — очередь, как раньше, с предупреждением кассиру о нехватке по остатку кассы.
        // Включённая настройка — всё как было.
        // 2026-12-23 (аудит №5 кассы, О-1): ждать сервер (до 5 с на каждом чеке) — только если местного остатка может не хватить. Свежий местный остаток покрывает все товары
        // с запасом (не туша, не комплект, не весовой с неизвестным остатком) — чек уходит в фон как обычно (NegativeStockPolicy.WhyWaitForServerStock).
        // 2026-12-25 (ответ бэкенда #0019a, negative_sale_pin): магазин требует PIN на продажу кассиром в минус — для этого решения настройка считается выключенной
        // (досылка с offline: true прошла бы без PIN). Владелец/админ и магазины без настройки — как было.
        // 2026-12-25 (аудит кассы №16, п. 5): и пока settings/stock/ не прочитаны при признаке negative_sale_pin — осторожно, ждём сервер (EnabledWithoutPinForBackground).
        if (!NegativeStockPolicy.EnabledWithoutPinForBackground && NegativeStockPolicy.WhyWaitForServerStock(body) is { } stockWait)
            return (NegativeStockPolicy.Enabled ? "продажа в минус только по PIN владельца" : "«Продавать без остатка» выключена") + " — остаток проверяет сервер до приёма денег (" + stockWait + ")";
        if (_autonomous.IsCurrentSessionAutonomous || ServerOutageMonitor.IsOutage || OfflineModeHelper.SellLocally)
            return "автономно/авария — офлайн-путь";
        if (request.DeferToQueue)
            return "кассир отложил чек";
        if (HasServerCoupon)
            return "серверный купон: ответ сервера нужен до приёма денег"; // 2026-12-10: отказ купона при фоновой досылке оставил бы оплаченный чек без продажи
        // 2026-12-11 (аудит 11.12, п. 2): запись фоновой отправки создаётся с QuickCheckoutAttempted ДО запроса — отказ сервера по формату sale_package на первой отправке
        // ушёл бы в «Требует проверки» вместо старого пути. Пока путь «поштучно из пачки одним запросом» не проверен вживую — такие чеки ждут ответ сервера прежним путём.
        if (QuickCheckoutBody.HasSalePackageLine(cartJson))
            return "поштучно из пачки — ответ сервера нужен до приёма денег";
        if (!string.IsNullOrWhiteSpace(request.ClientObjectId) || request.OverrideCreditLimit)
            return "объект прораба / сверх лимита — только онлайн";
        if (request.AllowNegativeStock)
            return "продажа в минус по подтверждению владельца — только онлайн"; // 2026-12-23: ответ сервера нужен сразу (повтор после insufficient_stock)
        if (string.Equals(_quickKeyMaybeSent, key, StringComparison.Ordinal))
            return "ключ уже мог уйти на сервер";
        if (!IsQueueablePayment(request.PaymentMethod) && CheckOfflineDebt(request, total, out _, out _) is { } debtGate)
            return "долг по кэшу клиентов: " + (debtGate.OfflineDebtConfirmRequired ? "нужно подтверждение" : "отказ");
        if (IsMixedPayment(request.PaymentMethod) && MixedOfflineProblem(request, cartJson, total) is { } mixed)
            return "смешанная: " + mixed;
        if (ServerClock.OfflineSaleBlockedByDeviceDate(out _))
            return "дата ПК";
        return null;
    }

    /// <summary>2026-10-29: снимок чека и его итог на момент нажатия «Оплатить» (до скидки окна оплаты) — по ним запись «неясная оплата»
    /// узнаёт «тот же чек» (CheckoutAsync выставляет их в начале).</summary>
    private string _checkoutFallbackJson = "";
    private double _checkoutFallbackTotal;

    /// <summary>2026-10-29: тот же ли чек, что в записи «неясная оплата»: жетон (если есть у обоих), иначе состав и срок — как в
    /// ResolveUnknownCheckoutAsync.</summary>
    private bool IsSameCheckAsUnknown(UnknownCheckout unknown)
    {
        var age = DateTimeOffset.Now - unknown.At;
        if (!string.IsNullOrEmpty(unknown.CheckToken) && !string.IsNullOrEmpty(_checkoutToken))
            return string.Equals(unknown.CheckToken, _checkoutToken, StringComparison.Ordinal);
        return unknown.Signature.Length > 0
               && string.Equals(unknown.Signature, CartSignature(_checkoutFallbackJson, _checkoutFallbackTotal), StringComparison.Ordinal)
               && age <= UnknownCheckoutSameWindow;
    }

    /// <summary>2026-10-29: тело запроса быстрого пути для этой оплаты (как в TryQuickCheckoutAsync); null — быстрый путь чеку не подходит.</summary>
    private string? QuickBodyFingerprint(PosCheckoutRequest request)
    {
        var shiftId = PosApp.ActiveShiftId;
        if (!_cart.HasCart || !Guid.TryParse(shiftId, out _))
            return null;
        return QuickCheckoutBody.TryBuild(
                _cart.GetRawText(), request.PaymentMethod, request.CashReceived, request.NonCashReceived, request.ClientId, shiftId,
                request.ConsultantId, request.ConsultantCommissionEnabled, request.ConsultantCommissionPercent, request.PrintReceipt, out _,
                request.ClientObjectId, request.OverrideCreditLimit, allowNegativeStock: request.AllowNegativeStock)
            ?.ToJsonString();
    }

    /// <summary>2026-10-29 (аварийный аудит, п. 2): ответ на «в долг»/смешанную быстрым путём не дошёл. Ключ и тело — на диск; чек остаётся в кассе.</summary>
    private UnknownCheckout BuildQuickRecord(PosCheckoutRequest request, string key, string fingerprint, bool inFlight) =>
        new(
            "quick:" + key, CartSignature(_checkoutFallbackJson, _checkoutFallbackTotal), CartLineParts(_checkoutFallbackJson), _checkoutToken,
            DateTimeOffset.Now, request.PaymentMethod ?? "",
            double.TryParse(request.CashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var cashPart) && cashPart > 0.005,
            request.ClientId, request.CashReceived, request.NonCashReceived, request.ExpectedTotal,
            QuickKey: key, QuickBody: fingerprint, InFlight: inFlight);

    /// <summary>2026-10-29 (В-1): запись «в полёте» — ключ и тело на диск до отправки.</summary>
    private void MarkQuickInFlight(PosCheckoutRequest request, string key, string fingerprint)
    {
        _unknownCheckout = BuildQuickRecord(request, key, fingerprint, inFlight: true);
        PendingUnknownCheckoutStore.Save(UnknownToEntry(_unknownCheckout));
    }

    /// <summary>2026-10-30: сервер провёл продажу с этим ключом, а корзина ещё не сброшена — запись остаётся на диске как «оплата подтверждена».</summary>
    private void MarkQuickPaid(PosCheckoutRequest request, string key, string fingerprint)
    {
        if (string.IsNullOrEmpty(_checkoutToken))
        {
            // Без жетона «тот же чек» определяется только по составу и времени — подтверждённой записью можно заблокировать следующего покупателя. Как раньше.
            if (_unknownCheckout is { QuickKey: { Length: > 0 } doneKey } && string.Equals(doneKey, key, StringComparison.Ordinal))
                ClearUnknown();
            return;
        }

        var record = _unknownCheckout is { QuickKey: { Length: > 0 } k } existing && string.Equals(k, key, StringComparison.Ordinal)
            ? existing
            : BuildQuickRecord(request, key, fingerprint, inFlight: false);
        _unknownCheckout = record with { InFlight = false, PaidConfirmed = true };
        PendingUnknownCheckoutStore.Save(UnknownToEntry(_unknownCheckout));
    }

    /// <summary>2026-10-29 (В-1): исход определён — запись «в полёте» этого ключа больше не нужна.</summary>
    private void ClearInFlight(string key)
    {
        if (_unknownCheckout is { InFlight: true, QuickKey: { Length: > 0 } k } && string.Equals(k, key, StringComparison.Ordinal))
            ClearUnknown();
    }

    /// <summary>2026-12-05: сколько оплата ждёт сверку прерванной оплаты по ключу.</summary>
    private static readonly TimeSpan InFlightLookupBudget = TimeSpan.FromSeconds(2);

    /// <summary>2026-10-29 (В-1): запись «в полёте» осталась с прошлого запуска кассы (или от прерванной оплаты) — сверяем исход по ключу
    /// (api/main/idempotency/{key}/). null — оплату можно продолжать (запись снята либо кассир уже предупреждён, а повтор пойдёт тем же ключом,
    /// поэтому второй продажи не будет). Иначе — отказ с предупреждением кассиру.</summary>
    private async Task<PosCheckoutResult?> ReconcileInFlightAsync(UnknownCheckout record, CancellationToken ct)
    {
        var same = IsSameCheckAsUnknown(record);
        var outcome = IdempotencyOutcome.Unknown;
        if (_salesApi is IPosQuickCheckoutApi lookupApi && !OfflineModeHelper.SellLocally)
        {
            // 2026-12-05 (ТЗ «оплата на плохой связи», п. 3): сверка идёт до окна ожидания — кассир ждёт её не дольше 2 с (было 8 с); не успела — исход «неизвестен», как без связи.
            using var lookupBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lookupBudget.CancelAfter(InFlightLookupBudget);
            try { outcome = await lookupApi.PosIdempotencyLookupAsync(record.QuickKey!, lookupBudget.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { PosLogger.Log($"PAY: сверка прерванной оплаты по ключу {record.QuickKey} не удалась: {ex.Message}", "WARNING"); }
        }

        PosLogger.Log($"PAY: сверка прерванной оплаты, ключ {record.QuickKey}: {outcome}, тот же чек: {same}.", "PAYMENT");

        if (!same)
        {
            // Касса уже перешла к другому чеку: этот чек блокировать нечем, а если продажа прошла — она в истории.
            if (outcome == IdempotencyOutcome.Found)
                PosLogger.Log($"PAY: прерванная оплата (ключ {record.QuickKey}) на сервере проведена — смотрите историю чеков.", "WARNING");
            ClearUnknown();
            return null;
        }

        switch (InFlightReconcile.Decide(outcome, DateTimeOffset.Now - record.At, record.Warned, UnknownCheckoutSettle))
        {
            case InFlightAction.ReportPaid:
                _unknownCheckout = record with { InFlight = false, PaidConfirmed = true };
                PendingUnknownCheckoutStore.Save(UnknownToEntry(_unknownCheckout));
                return PosCheckoutResult.Failed(InFlightPaidMessage());
            case InFlightAction.Forget:
                // Сервер знает ключи и этого не знает, запрос давно не может «дорабатываться» — продажи нет; новая попытка пойдёт с новым ключом.
                ClearUnknown();
                return null;
            case InFlightAction.WarnOnce:
                // Исход неясен (старый сервер, нет связи) или запрос ещё мог дорабатываться: кассира предупреждаем один раз, повтор пойдёт
                // ТЕМ ЖЕ ключом и тем же составом (сервер вернёт прежнюю продажу, а не создаст вторую).
                _unknownCheckout = record with { Warned = true };
                PendingUnknownCheckoutStore.Save(UnknownToEntry(_unknownCheckout));
                return PosCheckoutResult.Failed(InFlightMaybeMessage());
            default:
                return null;
        }
    }

    /// <summary>2026-10-30 (приёмка 1.17.66, «Важно» 1): вопрос кассиру, когда сервер дольше срока отвечает 429.</summary>
    private static string ServerBusyQuestion(bool canQueue) => canQueue
        ? Tr.T("Сервер занят (слишком много запросов), оплата пока не прошла. Деньги пока не принимайте как «оплачено». Повторить оплату сейчас или отложить чек в очередь (он уйдёт на сервер сам, когда тот освободится; чек не потеряется и не задвоится)?",
            "Сервер бош эмес (өтүнмөлөр өтө көп), төлөм азырынча өткөн жок. Азыр кайра аракет кылыңызбы же чекти кезекке койосузбу (сервер бошогондо өзү жөнөтүлөт; чек жоголбойт жана эки жолу өтпөйт)?",
            "The server is busy (too many requests), the payment has not gone through yet. Retry the payment now, or defer the receipt to the queue (it will be sent by itself when the server is free; it will not be lost or duplicated)?",
            "Sunucu meşgul (çok fazla istek), ödeme henüz geçmedi. Ödemeyi şimdi tekrar deneyin mi, yoksa fişi kuyruğa mı alalım (sunucu boşalınca kendiliğinden gider; kaybolmaz ve çift olmaz)?",
            "Server band (so'rovlar juda ko'p), to'lov hali o'tmadi. To'lovni hozir qaytaramizmi yoki chekni navbatga qo'yamizmi (server bo'shaganda o'zi yuboriladi; yo'qolmaydi va ikki marta o'tmaydi)?")
        : Tr.T("Сервер занят (слишком много запросов), оплата пока не прошла. Чек остаётся в кассе. Повторить оплату сейчас?",
            "Сервер бош эмес (өтүнмөлөр өтө көп), төлөм азырынча өткөн жок. Чек кассада калат. Азыр кайра аракет кылыңызбы?",
            "The server is busy (too many requests), the payment has not gone through yet. The receipt stays in the till. Retry the payment now?",
            "Sunucu meşgul (çok fazla istek), ödeme henüz geçmedi. Fiş kasada kalıyor. Ödemeyi şimdi tekrar deneyin mi?",
            "Server band (so'rovlar juda ko'p), to'lov hali o'tmadi. Chek kassada qoladi. To'lovni hozir qaytaramizmi?");

    private static string InFlightPaidMessage() => Tr.T(
        "Оплата этого чека уже прошла на сервере (найдена по ключу) — повторно НЕ пробивайте. Проверьте продажу в «Истории чеков» и очистите корзину.",
        "Бул чектин төлөмү серверде өтүп кеткен (ачкыч боюнча табылды) — кайра ЧЫКПАҢЫЗ. «Чектер тарыхынан» сатууну текшерип, себетти тазалаңыз.",
        "Payment for this receipt has already gone through on the server (found by its key) — do NOT ring it up again. Check the sale in “Receipt history” and clear the cart.",
        "Bu fişin ödemesi sunucuda zaten gerçekleşti (anahtarla bulundu) — tekrar VURMAYIN. «Fiş geçmişi»nde satışı kontrol edin ve sepeti temizleyin.",
        "Bu chekning to'lovi serverda allaqachon o'tgan (kalit bo'yicha topildi) — qayta URMANG. «Cheklar tarixi»da sotuvni tekshiring va savatni tozalang.");

    private static string InFlightMaybeMessage() => Tr.T(
        "Оплата могла пройти — проверьте в «Истории чеков»: касса была закрыта или оплата прервана, пока шла отправка. Если продажи нет, нажмите «Оплатить» ещё раз с теми же данными: касса отправит её прежним ключом и второй продажи не создаст.",
        "Төлөм өтүп кетиши мүмкүн — «Чектер тарыхын» текшериңиз: жөнөтүү учурунда касса жабылды же төлөм үзгүлтүккө учурады. Сатуу жок болсо, «Төлөө» баскычын ошол эле маалыматтар менен кайра басыңыз: касса аны мурунку ачкыч менен жөнөтөт, экинчи сатуу түзүлбөйт.",
        "The payment may have gone through — check “Receipt history”: the till was closed or the payment interrupted while it was being sent. If there is no sale, click “Pay” again with the same details: the till will send it with the same key and will not create a second sale.",
        "Ödeme gerçekleşmiş olabilir — «Fiş geçmişi»ni kontrol edin: gönderim sırasında kasa kapandı veya ödeme kesildi. Satış yoksa «Öde»ye aynı bilgilerle tekrar tıklayın: kasa aynı anahtarla gönderir, ikinci satış oluşturmaz.",
        "To'lov o'tib ketgan bo'lishi mumkin — «Cheklar tarixi»ni tekshiring: yuborish paytida kassa yopildi yoki to'lov to'xtatildi. Sotuv bo'lmasa, «To'lash»ni xuddi shu ma'lumotlar bilan yana bosing: kassa uni oldingi kalit bilan yuboradi, ikkinchi sotuv yaratilmaydi.");

    /// <summary>2026-11-02 (К2-14): запрос ТОЧНО не ушёл — ошибка соединения до отправки (DNS, отказ, сеть/узел недоступны). Сомнение — «исход неизвестен».</summary>
    internal static bool DefinitelyNotSent(Exception ex) // 2026-12-26: internal — то же правило у досылки журнала удалений (CartDeletions)
    {
        if (ex is not HttpRequestException http)
            return false;
        // 2026-11-05 (аудит №3, Д3-07): NetworkUnreachable/HostUnreachable/TryAgain бывают и на уже открытом соединении — после отправки тела (запрос мог дойти). Точно «не ушло» —
        // только ошибки установки соединения: .NET сам отмечает их HttpRequestError (имя не найдено, соединение не установлено) и отказ/«хост не найден» сокета при подключении.
        if (http.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError)
            return true;
        for (var e = ex.InnerException; e is not null; e = e.InnerException)
            if (e is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.HostNotFound or System.Net.Sockets.SocketError.ConnectionRefused })
                return true;
        return false;
    }

    private PosCheckoutResult SaveUnknownQuickCheckout(PosCheckoutRequest request, string key, string fingerprint)
    {
        _unknownCheckout = BuildQuickRecord(request, key, fingerprint, inFlight: false);
        PendingUnknownCheckoutStore.Save(UnknownToEntry(_unknownCheckout));
        PosLogger.Log($"PAY quick: исход оплаты ({request.PaymentMethod}) неизвестен, ключ {key} сохранён на диск — повтор только этим составом и ключом.", "PAYMENT");
        return PosCheckoutResult.Failed(QuickUnknownMessage());
    }

    /// <summary>2026-10-29: пока исход прошлой оплаты «в долг»/смешанной этого чека не подтверждён, другой способ оплаты и другой состав не
    /// проводим: сервер мог уже записать продажу или долг. <paramref name="quickDeclined"/>: быстрый путь чек не взял (null) — старый путь
    /// без ключа запрещён вовсе. null — оплату можно продолжать.</summary>
    private PosCheckoutResult? QuickUnknownGuard(PosCheckoutRequest request, bool quickDeclined)
    {
        if (_unknownCheckout is not { QuickKey: { Length: > 0 } } unknown || !IsSameCheckAsUnknown(unknown))
        {
            // 2026-10-30: чек стал другим (прошлый оплачен и сброшен) — запись «оплата подтверждена» больше не нужна.
            if (_unknownCheckout is { PaidConfirmed: true, InFlight: false })
                ClearUnknown();
            return null;
        }
        // 2026-10-29 (В-1): сервер подтвердил оплату этого чека по ключу — тот же чек повторно не пробиваем ни при каких данных.
        if (unknown.PaidConfirmed)
            return PosCheckoutResult.Failed(InFlightPaidMessage());
        if (!quickDeclined && unknown.QuickBody is { } savedBody && QuickBodyFingerprint(request) is { } currentBody
            && string.Equals(QuickCheckoutBody.Fingerprint(savedBody), QuickCheckoutBody.Fingerprint(currentBody), StringComparison.Ordinal))
            return null; // 2026-11-06 (Л5-01): без полей устройства — «мигание» признака не меняет решение
        PosLogger.Log(
            $"PAY: чек с неясной оплатой «{unknown.Method}» (ключ {unknown.QuickKey}) — другой способ/состав не проводим, пока исход не подтверждён.", "WARNING");
        return PosCheckoutResult.Failed(unknown.InFlight ? InFlightMaybeMessage() : QuickUnknownMessage());
    }

    private static string QuickUnknownMessage() => Tr.T(
        "Ответ сервера не получен: продажа «в долг» или смешанная могла пройти. НЕ берите наличные и не меняйте чек. Нажмите «Оплатить» ещё раз с теми же данными — касса сверит продажу по ключу и не создаст вторую. Не получается — проверьте раздел «Продажи»: если продажи нет, откройте новый чек и пробейте заново.",
        "Сервердин жообу алынган жок: «карызга» же аралаш сатуу өтүп кетиши мүмкүн. Накталай акча АЛБАҢЫЗ, чекти өзгөртпөңүз. «Төлөө» баскычын ошол эле маалыматтар менен кайра басыңыз — касса сатууну ачкыч боюнча текшерет, экинчисин түзбөйт. Болбосо «Сатуулар» бөлүмүн текшериңиз: сатуу жок болсо, жаңы чек ачып, кайра кириңиз.",
        "No reply from the server: the “on credit” or mixed sale may have gone through. Do NOT take cash and do not change the receipt. Click “Pay” again with the same details — the till will check the sale by its key and will not create a second one. If that fails, check the “Sales” section: if there is no sale, open a new receipt and ring it up again.",
        "Sunucudan yanıt alınmadı: «veresiye» veya karışık satış gerçekleşmiş olabilir. Nakit ALMAYIN ve fişi değiştirmeyin. «Öde» düğmesine aynı bilgilerle tekrar tıklayın — kasa satışı anahtarıyla kontrol eder ve ikincisini oluşturmaz. Olmazsa «Satışlar» bölümüne bakın: satış yoksa yeni fiş açıp yeniden okutun.",
        "Serverdan javob olmadi: «qarzga» yoki aralash sotuv o'tib ketgan bo'lishi mumkin. Naqd pul OLMANG va chekni o'zgartirmang. «To'lash» tugmasini xuddi shu ma'lumotlar bilan yana bosing — kassa sotuvni kalit bo'yicha tekshiradi va ikkinchisini yaratmaydi. Bo'lmasa «Sotuvlar» bo'limini tekshiring: sotuv bo'lmasa, yangi chek ochib qaytadan kiriting.");

    /// <summary>Допуск сверки итога кассы с сервером — копейка (плюс запас на двоичную погрешность).</summary>
    private const double TotalTolerance = 0.01 + 1e-6;

    /// <summary>2026-12-24 (аудит кассы №12, Б-3): допуск сверки итогов в decimal — ровно копейка (шум double не нужен).</summary>
    private const decimal TotalToleranceMoney = 0.01m;

    /// <summary>Итог тела (double из позиций) расходится с итогом окна оплаты больше чем на копейку — сверка в decimal.</summary>
    private static bool MoneyDiffers(double bodyTotal, decimal expected) => Math.Abs(QuantityRules.ToMoneyDecimal(bodyTotal) - expected) > TotalToleranceMoney;

    /// <summary>2026-10-04, стенд «сбои сервера»: ответы, после которых продажа с этим ключом МОГЛА
    /// пройти или ещё выполняется, — повтор только тем же ключом (или очередь с ним же), но не старый
    /// путь. Раньше сюда попадали лишь 408/429/502/503/504, а 520–524 (Cloudflare: запрос мог дойти до
    /// сервера и провестись) и 409/423/425 («запрос с этим ключом ещё выполняется») считались отказом
    /// по существу — касса уходила старым путём и создавала вторую продажу: на стенде 520 после
    /// проведённой продажи давал 2 продажи на один чек.</summary>
    internal static bool IsQuickTransientStatus(int? statusCode) =>
        statusCode is 408 or 409 or 423 or 425 or 429 || statusCode is >= 501 and <= 599;

    private static string DescribeQuickError(ApiException ex)
    {
        var text = ex.Payload is { } payload ? payload.GetRawText() : ex.Message;
        text = (text ?? "").Replace('\r', ' ').Replace('\n', ' ');
        return text.Length > 400 ? text[..400] + "…" : text;
    }

    private static decimal? TryReadQuickDecimal(JsonElement root, string property) =>
        root.ValueKind == JsonValueKind.Object && TryReadDecimal(root, property, out var value) ? value : null;

    private static string? TryReadQuickText(JsonElement root, string property) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(property, out var el)
            ? el.ValueKind switch
            {
                JsonValueKind.String => el.GetString(),
                JsonValueKind.Number => el.GetRawText(),
                _ => null,
            }
            : null;
}
