using System.Text.Json;

namespace NurMarketKassa.Core.Contracts;

/// <summary>
/// Контракт завершения продажи: онлайн-оплата, офлайн-сохранение, печать чека и новый чек.
/// </summary>
public interface IPosCheckoutService
{
    Task<PosCheckoutResult> CheckoutAsync(PosCheckoutRequest request, CancellationToken cancellationToken = default);

    Task<bool> ApplyOrderDiscountAsync(
        Dictionary<string, string> discountBody,
        CancellationToken cancellationToken = default);

    Task PrepareCartForCheckoutAsync(CancellationToken cancellationToken = default);

    Task<string?> RestartSaleSessionAsync(CancellationToken cancellationToken = default);
}

/// <summary>2026-12-05: чем закончилась проверка предоплаты долга: <paramref name="Confirmed"/> — на сервере она учтена.</summary>
public sealed record DebtPrepaymentOutcome(bool Confirmed, string Message);

/// <summary>Параметры оплаты из диалога Checkout.</summary>
public sealed class PosCheckoutRequest
{
    public required string PaymentMethod { get; init; }
    public required string CashReceived { get; init; }
    public required bool PrintReceipt { get; init; }
    public Dictionary<string, string>? OrderDiscountBody { get; init; }
    /// <summary>UUID клиента из клиентской базы — обязателен для продажи «в долг».</summary>
    public string? ClientId { get; init; }
    /// <summary>Безналичная часть смешанной оплаты (PaymentMethod == "mixed") — CashReceived тогда несёт наличную часть.</summary>
    public string? NonCashReceived { get; init; }
    /// <summary>Консультант продажи (сфера «Одежда», 2026-09-25) — id пользователя-сотрудника;
    /// null — без консультанта. Поля те же, что отправляет сайт.</summary>
    public string? ConsultantId { get; init; }
    public bool ConsultantCommissionEnabled { get; init; }
    /// <summary>Процент консультанта строкой «0.00» (0–100).</summary>
    public string? ConsultantCommissionPercent { get; init; }
    /// <summary>Имя консультанта — только для строки «Консультант» в печатном чеке.</summary>
    public string? ConsultantName { get; init; }
    /// <summary>2026-09-28, продажа №1136: итог, который кассир видел в окне оплаты и по которому
    /// взял деньги. Перед отправкой на сервер с ним сверяется итог запроса (быстрый путь) или
    /// серверной корзины (старый путь): расхождение больше 0,01 — продажа молча не уходит.
    /// null — сверки нет (старые вызовы).</summary>
    public double? ExpectedTotal { get; init; }
    /// <summary>2026-10-06: график долга (оплата «В долг») — одним платежом на дату, названную клиентом, или рассрочка
    /// по дням / месяцам, как «Отсрочка» на сайте NurCRM. На сервер (DebtDueDateSync) и в чек.</summary>
    public DebtSchedulePlan? DebtSchedule { get; init; }
    /// <summary>2026-10-20, владелец (долг Д5): имя и телефон клиента — только для печатного чека продажи «в долг».</summary>
    public string? ClientNameForReceipt { get; init; }
    public string? ClientPhoneForReceipt { get; init; }
    /// <summary>2026-10-29: «в долг» без связи — кассир подтвердил продажу после предупреждения кассы (лимит клиента неизвестен, данные старые). Ставит окно
    /// кассы после вопроса; сервис оплаты без него не оформит такую продажу (OfflineDebtRules).</summary>
    public bool OfflineDebtConfirmed { get; set; }
    /// <summary>2026-10-30 (приёмка 1.17.66, «Важно» 1): кассир выбрал «Отложить в очередь» после «Сервер занят» — чек ставится в офлайн-очередь с прежним ключом без обращения к серверу
    /// (и без объявления аварии). Только для наличных/безнала.</summary>
    public bool DeferToQueue { get; set; }
    /// <summary>2026-11-14 (ответ Умара 13.11 вечер): объект клиента-прораба (id из GET clients/&lt;id&gt;/objects/) — поле <c>object</c> в pos/checkout/; null — без объекта. Только быстрый путь (pos/checkout/).</summary>
    public string? ClientObjectId { get; init; }
    /// <summary>2026-11-14: владелец/админ подтвердил продажу «в долг» сверх лимита клиента — <c>override_credit_limit: true</c> в pos/checkout/ (после 409 credit_limit_exceeded).</summary>
    public bool OverrideCreditLimit { get; set; }
    /// <summary>2026-12-23 (решение владельца): после 400 insufficient_stock на оплате владелец/админ подтвердил (кассир — PIN владельца) продажу в минус —
    /// <c>allow_negative_stock: true</c> в pos/checkout/ только для этой оплаты. Только онлайн (фоновая отправка не применяется).</summary>
    public bool AllowNegativeStock { get; set; }
    /// <summary>2026-11-01 (К-08, code-review): состояние ожидания ЭТОЙ оплаты для окна «Проводим оплату…» (создаёт окно кассы; сервис оплаты заполняет).</summary>
    public PaymentWaitState? Wait { get; init; }
    /// <summary>2026-12-03 (владелец: «оплата моментальная, отправка в фоне»): чек оформляется локально сразу (атомарная запись с тем же Idempotency-Key),
    /// на сервер уходит в фоне. Ставит окно кассы; сервис сам откажется от фона там, где без сервера нельзя (eKassa, особые строки, лимит долга по кэшу неизвестен и т. п.).
    /// false (по умолчанию, прочие вызовы) — прежний путь с ожиданием ответа сервера.</summary>
    public bool BackgroundSend { get; init; }
}

/// <summary>2026-11-01 (К-08, code-review): что сейчас ждёт конкретная оплата — окно оплаты показывает «сервер отвечает медленно» только пока идёт запрос к серверу
/// и обещает «чек сохранится и отправится сам» только для способов, которые встают в очередь. Один объект на одну оплату (не статика и не поле сервиса).</summary>
public sealed class PaymentWaitState
{
    private volatile bool _serverWait;
    private volatile bool _canQueue = true;

    public bool ServerWait { get => _serverWait; set => _serverWait = value; }
    public bool CanQueue { get => _canQueue; set => _canQueue = value; }

    /// <summary>Запрос к серверу закончен (или оплата завершилась).</summary>
    public void End() => _serverWait = false;

    public (bool ServerWait, bool CanQueue) Snapshot() => (_serverWait, _canQueue);
}

/// <summary>2026-10-06: график погашения долга. Unit — "day" или "month"; Count — число платежей; Interval — через сколько
/// дней / месяцев следующий платёж. Одним платежом — Count = 1, срок — FirstDueDate.</summary>
public sealed record DebtSchedulePlan(string Unit, int Count, int Interval, DateTime FirstDueDate, IReadOnlyList<DebtSchedulePayment> Payments)
{
    public bool IsMonths => string.Equals(Unit, "month", StringComparison.OrdinalIgnoreCase);
    public DateTime LastDueDate => Payments.Count > 0 ? Payments[^1].DueDate : FirstDueDate;
}

public sealed record DebtSchedulePayment(int Number, DateTime DueDate, decimal Amount);

/// <summary>Результат оплаты для UI.</summary>
public sealed class PosCheckoutResult
{
    public bool IsSuccess { get; init; }
    public bool SavedOffline { get; init; }
    public string? ErrorMessage { get; init; }
    public string? InfoMessage { get; init; }
    public double TotalAmount { get; init; }
    public JsonElement? CheckoutResponse { get; init; }
    public string? CartJsonSnapshot { get; init; }
    public bool ReceiptPrintAttempted { get; init; }
    public bool ReceiptPrinted { get; init; }

    /// <summary>2026-10-04, отчёт о производительности (п. 9): печать чека идёт в фоне уже после сброса
    /// чека — касса готова к следующему покупателю, не дожидаясь принтера (на ПК с принтером в ошибке —
    /// 1,6 с на каждой продаже). Результат печати: false — чек не напечатан, кассиру показывается то же
    /// «чек не напечатан; используйте повторную печать». null — печать не запрашивалась (или прошла до
    /// возврата, тогда смотрите <see cref="ReceiptPrinted"/>).</summary>
    public Task<bool>? ReceiptPrintTask { get; init; }

    /// <summary>2026-12-05: продажа «в долг» с предоплатой — касса в фоне узнаёт, учтена ли она на сервере; по итогу кассиру показывается
    /// <see cref="DebtPrepaymentOutcome.Message"/> вместо <see cref="InfoMessage"/> («проверяется»). null — предоплаты не было.</summary>
    public Task<DebtPrepaymentOutcome>? DebtPrepaymentTask { get; init; }
    /// <summary>2026-09-28, продажа №1136: сервер провёл продажу на сумму, отличную от итога окна
    /// оплаты (например, акцию товара поменяли на сайте в последние минуты). Продажа уже есть —
    /// кассиру показывается это сообщение с разницей, чтобы вернуть или добрать деньги.</summary>
    public string? TotalMismatchWarning { get; set; }

    /// <summary>2026-10-27 (Б-03 сервера, PRICE_SYNC): сервер ответил 409 price_changed — продажа НЕ проведена, цена строки в чеке устарела.
    /// Здесь — актуальные цены из ответа сервера (может быть пусто, если сервер их не прислал: тогда цены берутся запросом товара).</summary>
    public bool PriceChanged { get; init; }
    public IReadOnlyList<ServerPriceMismatch>? PriceChanges { get; init; }

    /// <summary>2026-10-29: «в долг» без связи не оформлена — касса просит подтверждение кассира (ErrorMessage — вопрос с причинами). Подтвердил —
    /// оплата повторяется с OfflineDebtConfirmed = true.</summary>
    public bool OfflineDebtConfirmRequired { get; init; }

    /// <summary>2026-10-30 (приёмка 1.17.66, «Важно» 1): сервер отвечает 429 дольше срока оплаты — сервер ЖИВ, но занят. Продажа не потеряна, ключ повтора сохранён:
    /// кассир выбирает «Повторить» или (если <see cref="CanDeferToQueue"/>) «Отложить в очередь» — оплата повторяется с <see cref="PosCheckoutRequest.DeferToQueue"/>.</summary>
    public bool ServerBusy { get; init; }
    public bool CanDeferToQueue { get; init; }

    /// <summary>2026-10-27: продажа проведена, но сервер сообщил price_mismatch (цена в чеке отличалась от текущей) — короткий текст для тоста
    /// (журнал PRICE_SYNC пишется в сервисе оплаты). null — расхождений нет или сервер поле не прислал.</summary>
    public string? PriceMismatchNote { get; set; }

    /// <summary>2026-11-05 (сервер ceba67c, warnings.lines_merged): продажа проведена, сервер объединил одинаковые строки чека — ненавязчивый тост «одинаковые строки объединены». null — нет.</summary>
    public string? ServerWarningNote { get; set; }

    /// <summary>2026-11-14 (ответ Умара 13.11 вечер): сервер ответил 409 credit_limit_exceeded — продажа «в долг» НЕ проведена, клиент превысил лимит долга. Владелец/админ может провести с
    /// <see cref="PosCheckoutRequest.OverrideCreditLimit"/>; ErrorMessage — понятный текст.</summary>
    public bool CreditLimitExceeded { get; init; }

    /// <summary>2026-12-23 (решение владельца): сервер ответил 400 insufficient_stock на ПЕРВУЮ отправку ключа — продажа НЕ создана (проведённая вернулась бы 200-повтором).
    /// Окно кассы предлагает «Продать по PIN владельца» (<see cref="PosCheckoutRequest.AllowNegativeStock"/>). <see cref="InsufficientStockNote"/> — нехватка для журнала (по-русски).</summary>
    public bool InsufficientStock { get; init; }
    public string? InsufficientStockNote { get; init; }
    /// <summary>2026-12-25 (ответ бэкенда #0019a, negative_sale_pin): в отказе insufficient_stock сервер прислал <c>pin_required: true</c> — магазин требует PIN владельца/админа
    /// на продажу кассиром в минус (allow_negative_stock без X-Confirm-Token не принят).</summary>
    public bool StockPinRequired { get; init; }

    /// <summary>2026-12-03: чек оформлен локально и отправляется на сервер в фоне (это не «офлайн»: сервер жив, ответа просто не ждали). SavedOffline при этом тоже true —
    /// номера и id продажи ещё нет, учёт остатков/долга — как у чека в очереди.</summary>
    public bool SentInBackground { get; init; }

    /// <summary>2026-12-03: id записи очереди (= Idempotency-Key) чека, ждущего отправки (фон или без связи; в автономном режиме null) — по нему окно кассы узнаёт, что чек
    /// уже проведён сервером, и привязывает к нему скидку, баллы и историю до получения номера продажи (<c>QueuedSaleRef</c>).</summary>
    public string? QueueEntryId { get; init; }

    public static PosCheckoutResult Succeeded(
        double total,
        string? cartJson,
        JsonElement? response = null,
        string? info = null,
        bool receiptPrintAttempted = false,
        bool receiptPrinted = false,
        Task<bool>? receiptPrintTask = null,
        Task<DebtPrepaymentOutcome>? debtPrepaymentTask = null) =>
        new()
        {
            DebtPrepaymentTask = debtPrepaymentTask,
            IsSuccess = true,
            TotalAmount = total,
            CartJsonSnapshot = cartJson,
            CheckoutResponse = response,
            InfoMessage = info,
            ReceiptPrintAttempted = receiptPrintAttempted,
            ReceiptPrinted = receiptPrinted,
            ReceiptPrintTask = receiptPrintTask,
        };

    public static PosCheckoutResult OfflineSaved(
        double total,
        string cartJson,
        string? info = null,
        bool receiptPrintAttempted = false,
        bool receiptPrinted = false,
        Task<bool>? receiptPrintTask = null,
        string? queueEntryId = null) =>
        new()
        {
            QueueEntryId = queueEntryId,
            IsSuccess = true,
            SavedOffline = true,
            TotalAmount = total,
            CartJsonSnapshot = cartJson,
            InfoMessage = info,
            ReceiptPrintAttempted = receiptPrintAttempted,
            ReceiptPrinted = receiptPrinted,
            ReceiptPrintTask = receiptPrintTask,
        };

    public static PosCheckoutResult Failed(string error) =>
        new() { IsSuccess = false, ErrorMessage = error };

    /// <summary>2026-12-21 (страховка от петли отказов при оплате): итог серверной корзины (поле total), с которым не сошёлся итог окна оплаты. Продажа НЕ проведена; повторное окно оплаты
    /// берёт этот итог и показывает его кассиру (сам чек уже обновлён по данным сервера). null — отказ не из-за суммы.</summary>
    public double? ServerTotalHint { get; init; }

    public static PosCheckoutResult FailedServerTotal(string error, double serverTotal) =>
        new() { IsSuccess = false, ErrorMessage = error, ServerTotalHint = serverTotal };

    /// <summary>2026-12-17 (ответ Умара 16–17.12): отказ <c>shift_closed</c> несёт <c>data.last_shift</c> — какая смена закрылась, когда и почему. Окно «Открыть смену и провести этот чек»
    /// показывает это кассиру. null — сервер данных не прислал (текст отказа как раньше).</summary>
    public LastShiftInfo? LastShift { get; init; }

    public static PosCheckoutResult Failed(string error, LastShiftInfo? lastShift) =>
        new() { IsSuccess = false, ErrorMessage = error, LastShift = lastShift };

    /// <summary>2026-10-29: «в долг» без связи ждёт подтверждения кассира (см. <see cref="OfflineDebtConfirmRequired"/>).</summary>
    public static PosCheckoutResult OfflineDebtNeedsConfirm(string question) =>
        new() { IsSuccess = false, ErrorMessage = question, OfflineDebtConfirmRequired = true };

    /// <summary>2026-10-30: сервер занят (429) — вопрос кассиру «Повторить / Отложить в очередь» (см. <see cref="ServerBusy"/>).</summary>
    public static PosCheckoutResult ServerBusyFailure(string question, bool canDeferToQueue) =>
        new() { IsSuccess = false, ErrorMessage = question, ServerBusy = true, CanDeferToQueue = canDeferToQueue };

    /// <summary>2026-11-14: отказ сервера 409 credit_limit_exceeded (см. <see cref="CreditLimitExceeded"/>).</summary>
    public static PosCheckoutResult CreditLimitFailure(string error) =>
        new() { IsSuccess = false, ErrorMessage = error, CreditLimitExceeded = true };

    /// <summary>2026-12-23: отказ сервера 400 insufficient_stock на первую отправку ключа (см. <see cref="InsufficientStock"/>).</summary>
    public static PosCheckoutResult InsufficientStockFailure(string error, string? note, bool pinRequired = false) =>
        new() { IsSuccess = false, ErrorMessage = error, InsufficientStock = true, InsufficientStockNote = note, StockPinRequired = pinRequired };

    /// <summary>2026-10-27: отказ сервера 409 price_changed (заголовок X-NurMarket-Strict-Price).</summary>
    public static PosCheckoutResult PriceChangedFailure(string error, IReadOnlyList<ServerPriceMismatch> changes) =>
        new() { IsSuccess = false, ErrorMessage = error, PriceChanged = true, PriceChanges = changes };

    /// <summary>2026-11-27 (expected_total): сервер ответил 409 total_mismatch — продажа НЕ проведена, итог сервера другой (акции/цены изменились).
    /// <see cref="TotalMismatchPayload"/> — ответ сервера (server_total, expected_total, lines[]): касса накладывает строки на чек и возвращает кассира к оплате.</summary>
    public bool TotalMismatchRejected { get; init; }
    public JsonElement? TotalMismatchPayload { get; init; }

    public static PosCheckoutResult TotalMismatchFailure(string error, JsonElement? payload) =>
        new() { IsSuccess = false, ErrorMessage = error, TotalMismatchRejected = true, TotalMismatchPayload = payload };

    /// <summary>2026-12-10 (аудит 10.12, дыра 1): сервер отказал по скидочному купону чека (погашен, истёк, чужой клиент…) либо серверную проверку купона сейчас провести нельзя — продажа НЕ проведена,
    /// скидка купона не должна уйти «ручной». Окно кассы снимает купон со скидкой из чека; продать без купона кассир решает сам.</summary>
    public bool CouponRejected { get; init; }

    public static PosCheckoutResult CouponFailure(string error) =>
        new() { IsSuccess = false, ErrorMessage = error, CouponRejected = true };
}

/// <summary>2026-12-17 (ответ Умара 16–17.12): <c>data.last_shift</c> отказа <c>shift_closed</c> — <c>shift_id</c>, <c>closed_at</c> (UTC), <c>close_reason</c>
/// (manual | auto_midnight | auto_24h | employee_deleted), <c>closed_by</c> (user | system). Любое поле может отсутствовать.</summary>
public sealed record LastShiftInfo(string? ShiftId, DateTime? ClosedAtUtc, string? CloseReason, string? ClosedBy)
{
    public const string Manual = "manual";
    public const string AutoMidnight = "auto_midnight";
    public const string Auto24h = "auto_24h";
    public const string EmployeeDeleted = "employee_deleted";

    /// <summary>Есть ли хоть что-то, что можно показать кассиру (время или причина).</summary>
    public bool HasDetails => ClosedAtUtc is not null || !string.IsNullOrWhiteSpace(CloseReason) || !string.IsNullOrWhiteSpace(ClosedBy);

    /// <summary>Достать <c>last_shift</c> из тела ответа: <c>data.last_shift</c>, запасной вариант — <c>last_shift</c> в корне. null — нет блока или в нём ничего полезного.</summary>
    public static LastShiftInfo? TryParse(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object)
            return null;
        JsonElement block = default;
        if (payload.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("last_shift", out var nested) && nested.ValueKind == JsonValueKind.Object)
            block = nested;
        else if (payload.TryGetProperty("last_shift", out var root) && root.ValueKind == JsonValueKind.Object)
            block = root;
        if (block.ValueKind != JsonValueKind.Object)
            return null;

        static string? Text(JsonElement o, string name) =>
            o.TryGetProperty(name, out var v)
                ? v.ValueKind switch
                {
                    JsonValueKind.String => v.GetString() is { Length: > 0 } s ? s.Trim() : null,
                    JsonValueKind.Number => v.GetRawText(),
                    _ => null,
                }
                : null;

        DateTime? closedAt = null;
        if (Text(block, "closed_at") is { } raw
            && DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed))
            closedAt = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);

        var info = new LastShiftInfo(Text(block, "shift_id") ?? Text(block, "id"), closedAt, Text(block, "close_reason")?.ToLowerInvariant(), Text(block, "closed_by")?.ToLowerInvariant());
        return info.HasDetails ? info : null;
    }
}

/// <summary>2026-10-27: строка price_mismatch сервера — позиция чека, цена которой отличается от текущей цены товара.</summary>
public sealed record ServerPriceMismatch(int Index, string ProductId, string Name, double Sent, double Current);
