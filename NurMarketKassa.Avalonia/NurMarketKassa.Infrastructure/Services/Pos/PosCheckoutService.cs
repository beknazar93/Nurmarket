using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using MediatR;
using NurMarketKassa.Core.Application.Notifications;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Core.Domain;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;

namespace NurMarketKassa.Services;

/// <summary>
/// Общая реализация оплаты POS: онлайн checkout, офлайн-очередь, печать и новый чек.
/// </summary>
public sealed partial class PosCheckoutService : IPosCheckoutService
{
    private readonly ICartService _cart;
    private readonly ISalesApiService _salesApi;
    private readonly IShiftApiService _shiftApi;
    private readonly IShiftStateService _shiftStateService;
    private readonly IReceiptPrinterService _receiptPrinter;
    private readonly IMediator _mediator;
    private readonly IAutonomousAuthService _autonomous;

    public PosCheckoutService(
        ICartService cart,
        ISalesApiService salesApi,
        IShiftApiService shiftApi,
        IShiftStateService shiftStateService,
        IReceiptPrinterService receiptPrinter,
        IMediator mediator,
        IAutonomousAuthService autonomous)
    {
        _cart = cart;
        _salesApi = salesApi;
        _shiftApi = shiftApi;
        _shiftStateService = shiftStateService;
        _receiptPrinter = receiptPrinter;
        _mediator = mediator;
        _autonomous = autonomous;
    }

    public async Task PrepareCartForCheckoutAsync(CancellationToken cancellationToken = default) =>
        await PrepareCartForCheckoutAsync(forceMaterialize: false, cancellationToken).ConfigureAwait(false);

    /// <param name="forceMaterialize">Перенести снимок заново, даже если корзина уже на
    /// сервере. Нужно, когда в снимок только что добавили скидку оплаты: иначе она осталась бы
    /// только в кассе, а сервер посчитал бы чек без неё.</param>
    public async Task PrepareCartForCheckoutAsync(bool forceMaterialize, CancellationToken cancellationToken = default)
    {
        if (!_cart.HasCart || _cart.LineCount == 0)
            throw new ApiException(Tr.T("Добавьте товары в корзину.", "Себетке товар кошуңуз.", "Add products to the cart.", "Sepete ürün ekleyin.", "Savatga mahsulot qo'shing."), 400);

        // 2026-09-29: и в аварии сервера (ServerOutageMonitor) — чек уйдёт в очередь, переносить некуда.
        if (OfflineModeHelper.SellLocally)
            return;

        if (_cart.IsLocalOffline)
        {
            // 2026-09-28, стресс-тест: касса запустилась без своей смены (открыта смена другого
            // кассира), товар лёг в локальную корзину, потом кассир открыл смену — а чек так и
            // остался локальным: при живой связи ушёл в офлайн-очередь, и «в долг»/смешанная
            // оплата для него были бы запрещены. Если связь есть и смена серверная — переносим
            // локальный чек на сервер тем же путём, что отложенные чеки. Не вышло — возвращаем
            // чек как был, и оплата идёт офлайн, как раньше.
            if (!Guid.TryParse(PosApp.ActiveShiftId, out _))
                return;
            var localSnapshot = _cart.Root.GetRawText();
            try
            {
                PosLogger.Log("PAY prepare: local cart while online — moving it to the server", "PAYMENT");
                await StagingCartService.MaterializeSnapshotOnServerAsync(
                    _salesApi, _cart, PosApp.PosCashboxId, cancellationToken, force: true).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PosLogger.Log($"PAY prepare: local cart stays offline ({ex.GetType().Name}: {ex.Message})", "WARNING");
                _cart.SetLocalOfflineCart(localSnapshot);
            }
            return;
        }

        if (forceMaterialize || _cart.IsStaging || ! _cart.CanRefresh)
        {
            PosLogger.Log(
                $"PAY prepare: cart needs materialization (staging={_cart.IsStaging}, canRefresh={_cart.CanRefresh})",
                "PAYMENT");
            await StagingCartService.MaterializeSnapshotOnServerAsync(
                _salesApi,
                _cart,
                PosApp.PosCashboxId,
                cancellationToken,
                force: forceMaterialize).ConfigureAwait(false);
        }
    }

    /// <summary>Гасит то из двух полей скидки, которое мы сейчас НЕ выставляем, если оно
    /// сейчас непустое. Иначе сервер получит корзину, где заданы оба, и упадёт с 500.</summary>
    private async Task ClearOppositeDiscountFieldAsync(
        Dictionary<string, string> discountBody, CancellationToken cancellationToken)
    {
        string opposite;
        if (discountBody.ContainsKey("order_discount_total") && !discountBody.ContainsKey("order_discount_percent"))
            opposite = "order_discount_percent";
        else if (discountBody.ContainsKey("order_discount_percent") && !discountBody.ContainsKey("order_discount_total"))
            opposite = "order_discount_total";
        else
            return;

        // Если противоположное поле и так нулевое — лишний запрос не нужен. Когда прочитать
        // корзину не удалось, гасим на всякий случай: лишний PATCH нулём безвреден, а
        // непогашенное поле роняет оплату целиком.
        if (TryReadDecimal(_cart.Root, opposite, out var current) && Math.Abs(current) < 0.005m)
            return;

        try
        {
            await _salesApi
                .PosCartPatchAsync(_cart.CartId!, new Dictionary<string, string> { [opposite] = "0" }, cancellationToken)
                .ConfigureAwait(false);
            PosLogger.Log($"Скидка на чек: поле {opposite} обнулено перед выставлением второго.", "PAYMENT");
        }
        catch (Exception ex)
        {
            // Не смогли обнулить — пусть основной запрос попробует сам и, если не выйдет,
            // сообщит кассиру. Глушить оплату здесь не за что.
            PosLogger.Log($"Не удалось обнулить {opposite}: {ex.GetType().Name}: {ex.Message}", "WARNING");
        }
    }

    /// <summary>Скидку только что проставила материализация этой же корзины. Это надёжнее
    /// разбора ответа сервера: не зависит от того, под каким именем и в каком виде сервер
    /// вернёт поле в GET-корзине.</summary>
    private bool DiscountJustAppliedOnMaterialize(Dictionary<string, string> discountBody)
    {
        if (StagingCartService.LastAppliedOrderDiscount is not { } applied)
            return false;
        if (!string.Equals(applied.CartId, _cart.CartId, StringComparison.OrdinalIgnoreCase))
            return false;
        if (applied.Body.Count != discountBody.Count)
            return false;

        foreach (var (key, requested) in discountBody)
        {
            if (!applied.Body.TryGetValue(key, out var already))
                return false;
            if (!decimal.TryParse(OrderDiscountHelper.NormalizeDecimal(requested),
                    NumberStyles.Any, CultureInfo.InvariantCulture, out var wanted)
                || !decimal.TryParse(OrderDiscountHelper.NormalizeDecimal(already),
                    NumberStyles.Any, CultureInfo.InvariantCulture, out var done)
                || Math.Abs(wanted - done) > 0.005m)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Совпадает ли запрошенная скидка с той, что уже лежит в серверной корзине.
    /// Сравниваем ЧИСЛА, а не строки: сервер возвращает «10.00», а касса могла отправить «10».
    /// Если в запросе есть поле, которого в корзине нет (например, сумма после списания
    /// бонусов), считаем, что применять надо — и отправляем.</summary>
    private bool DiscountAlreadyApplied(Dictionary<string, string> discountBody)
    {
        try
        {
            var root = _cart.Root;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            foreach (var (key, requested) in discountBody)
            {
                if (!TryReadDecimal(root, key, out var applied))
                    return false;
                if (!decimal.TryParse(OrderDiscountHelper.NormalizeDecimal(requested),
                        NumberStyles.Any, CultureInfo.InvariantCulture, out var wanted))
                    return false;
                if (Math.Abs(applied - wanted) > 0.005m)
                    return false;
            }

            return discountBody.Count > 0;
        }
        catch (Exception)
        {
            // Не смогли разобрать корзину — ведём себя как раньше и отправляем PATCH.
            return false;
        }
    }

    private static bool TryReadDecimal(JsonElement root, string property, out decimal value)
    {
        value = 0m;
        if (!root.TryGetProperty(property, out var element))
            return false;

        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                value = element.GetDecimal();
                return true;
            case JsonValueKind.String:
                return decimal.TryParse(OrderDiscountHelper.NormalizeDecimal(element.GetString() ?? ""),
                    NumberStyles.Any, CultureInfo.InvariantCulture, out value);
            default:
                return false;
        }
    }

    public async Task<bool> ApplyOrderDiscountAsync(
        Dictionary<string, string> discountBody,
        CancellationToken cancellationToken = default)
    {
        if (discountBody.Count == 0)
            return true;

        if (OfflineModeHelper.SellLocally || _cart.IsLocalOffline || string.IsNullOrWhiteSpace(_cart.CartId))
        {
            var percent = discountBody.TryGetValue("order_discount_percent", out var pct) ? pct : null;
            var total = discountBody.TryGetValue("order_discount_total", out var sum) ? sum : null;
            ReceiptSnapshotCartEditor.PatchOrderDiscount(_cart, percent, total);
            return true;
        }

        // Скидка на чек к этому моменту УЖЕ могла быть проставлена на сервере: материализация
        // корзины (StagingCartService.ApplyOrderDiscountFromSnapshotAsync) переносит её из
        // снимка сразу после выгрузки строк. Повторный PATCH с тем же значением сервер не
        // переживает — отвечает 500, и касса показывает «Проверьте параметры скидки» на
        // совершенно корректной скидке (живой лог владельца 2026-09-22: материализация
        // «discount applied», следом checkout с тем же order_discount_total=10.00 → 500).
        // Поэтому: то, что уже стоит в корзине, повторно не отправляем.
        if (DiscountJustAppliedOnMaterialize(discountBody) || DiscountAlreadyApplied(discountBody))
        {
            PosLogger.Log("Скидка на чек уже проставлена при материализации — повторный PATCH пропущен.", "PAYMENT");
            return true;
        }

        try
        {
            // Сервер хранит скидку на чек В ДВУХ полях и принимает ровно ОДНО из них за раз.
            // Если в корзине уже стоит процент, а мы выставляем сумму (или наоборот), он не
            // отвечает внятной ошибкой — он ПАДАЕТ с 500, и кассир видит «Проверьте параметры
            // скидки» на совершенно нормальной скидке.
            //
            // Живой случай владельца 2026-09-22: кассир поставил 10% на чек, затем списал
            // 5 бонусов. Бонусы серверу неизвестны, поэтому они уходят суммой
            // (order_discount_total=5.00) — а в корзине к этому моменту уже лежит
            // order_discount_percent=10.00. Прочитано прямо с сервера: subtotal 160.00,
            // order_discount_percent 10.00, order_discount_total 0.00.
            //
            // Поэтому противоположное поле сначала гасим ОТДЕЛЬНЫМ запросом: два ключа в одном
            // теле сервер тоже не принимает («Выберите либо фиксированную скидку, либо скидку
            // в процентах») — даже когда второй ключ нулевой.
            await ClearOppositeDiscountFieldAsync(discountBody, cancellationToken).ConfigureAwait(false);

            await _salesApi
                .PosCartPatchAsync(_cart.CartId!, discountBody, cancellationToken)
                .ConfigureAwait(false);
            // 2026-09-29: названия строк (варианты по доп. штрихкоду) — прежние, как видел кассир
            // (см. StagingCartService.WithSnapshotLineNames).
            var namesSource = _cart.GetRawText();
            _cart.SetCart(StagingCartService.WithSnapshotLineNames(
                await _salesApi.PosCartGetAsync(_cart.CartId!, cancellationToken).ConfigureAwait(false), namesSource));
            return true;
        }
        catch (Exception ex)
        {
            // 2026-09-21: раньше здесь не было видно, ЧТО именно отправили серверу — только
            // текст ответа. Живой случай ("Внутренняя ошибка сервера (500)") без тела запроса в
            // логе невозможно было понять, сервер ли сломался сам по себе или касса прислала
            // некорректное значение (например, скидку больше суммы чека).
            var bodyDump = string.Join(", ", discountBody.Select(kv => $"{kv.Key}={kv.Value}"));
            // 2026-09-21: живой случай с ПРАВИЛЬНЫМ (одно поле) телом всё равно получил 500 —
            // сервер отвечает своим собственным телом ответа (Django обычно кладёт traceback/
            // detail даже в 500), но ApiException.ToString() его не печатает — только Message.
            // Логируем Payload отдельно, иначе при повторе бага снова нечем будет объяснить,
            // ломается сервер сам по себе или ему что-то конкретное не нравится в значении.
            var payloadDump = ex is ApiException { Payload: { } payload } ? payload.GetRawText() : "(нет)";
            PosLogger.Log($"Checkout discount failed: cartId={_cart.CartId}, body=[{bodyDump}], serverPayload={payloadDump}: {ex}", "PAYMENT");
            return false;
        }
    }

    /// <summary>
    /// Оплата чека.
    ///
    /// 2026-09-29, авария сервера NurCRM (ServerOutageMonitor, требование владельца «не выводи
    /// ошибку — предупреди и работай автономно до исправления бэка»). Что можно в аварии:
    /// <code>
    /// Операция              | В аварии                              | Почему так
    /// ----------------------|---------------------------------------|-------------------------------------------
    /// Продажа нал/безнал    | сразу в офлайн-очередь, чек печатается | досылка одним запросом с Idempotency-Key =
    ///                       | с пометкой «ОФФЛАЙН», остаток — местно | id записи: повтор не создаёт второй продажи
    /// Оплата, упавшая 5xx/  | сначала сверка «не прошла ли уже»;    | быстрый путь: запись очереди = тот же ключ;
    ///   таймаут/обрыв       | нет — в очередь, авария объявляется   | старый путь: запись с корзиной и отметкой
    ///                       |                                       | отправки — досылка сперва сверит корзину
    /// Сервер не ответил за  | в очередь без сверки, авария          | то же: ключ / отметка отправленной корзины
    ///   1,8 с (нал/безнал)  | объявляется (ServerAnswerBudget)      | (сверку делает досылка)
    /// Продажа «в долг»      | недоступна («пока сервер не отвечает») | клиент и сделка живут только на сервере
    /// Смешанная оплата      | недоступна                            | очередь не хранит безналичную часть
    /// Возврат               | недоступен                            | нужна продажа сервера; деньги без записи
    /// Оплата долга          | недоступна                            | список долгов только на сервере
    /// Внесение / изъятие    | записывается в кассе, на сервер — при | ShiftCashFlowSync сверяет source_id перед
    ///                       | восстановлении связи                  | записью — дубля нет
    /// Открытие смены        | офлайн-смена (как без интернета)      | сервер откроет смену при восстановлении
    /// Закрытие смены        | закрыта в кассе + очередь закрытия    | повторное закрытие сервер отклоняет
    ///                       | (после досылки продаж)                | «уже закрыта» — очередь это понимает
    /// Каталог, поиск, скан  | из локальной базы; остатки — местные  | синхронизации ждут восстановления
    ///                       | и соседних касс по сети               |
    /// </code>
    /// </summary>
    public async Task<PosCheckoutResult> CheckoutAsync(
        PosCheckoutRequest request,
        CancellationToken cancellationToken = default)
    {
        // 2026-11-13 (Н-1): учебный режим — настоящая оплата запрещена (страховка: учебная продажа идёт мимо службы оплаты, BasketPanelViewModel.TrainingPayAsync).
        if (TrainingMode.IsActive)
        {
            PosLogger.Log("Учебный режим: настоящая оплата отклонена службой оплаты.", "TRAINING");
            return PosCheckoutResult.Failed(TrainingMode.BlockedText);
        }
        if (!_cart.HasCart || _cart.LineCount == 0)
            return PosCheckoutResult.Failed(Tr.T("Добавьте товары в корзину.", "Себетке товар кошуңуз.", "Add products to the cart.", "Sepete ürün ekleyin.", "Savatga mahsulot qo'shing."));

        using var perfSlow = PerfSummary.MeasureSlow("Оплата: CheckoutAsync", 3000); // 2026-12-18: замер, только строка в журнал при > 3 с
        using var critical = ApiThrottle.BeginCritical(); // 2026-10-30: оплата — критичный запрос: при «Сервер занят» (429) выходит первой после паузы, фоновые ждут
        _payStartedUtc = DateTime.UtcNow; // 2026-10-30 (приёмка 1.17.66, «Важно» 1): с какого момента считать 429 «в этой оплате»

        // Materialization replaces a staging cart before its network work is
        // complete. Keep a recoverable copy for an offline fallback.
        var fallbackCartJson = _cart.GetRawText();
        var fallbackTotal = CartTotalsCalculator.Calculate(_cart.Root).TotalDue;
        // 2026-09-29: корзина, на которую старый путь уже ОТПРАВИЛ checkout (без ключа
        // идемпотентности). Если ответ потерялся, запись очереди несёт эту корзину и отметку
        // отправки — досылка сперва спросит сервер о её статусе и второй продажи не создаст.
        _legacyCheckoutPostedCartId = null;
        _quickBlockedByLegacyUnknown = false; // 2026-12-25: запрет быстрого пути — только на ту оплату, где его выставила сверка
        _quickKeyAbandonedOn500 = null;
        // 2026-10-27 (ревью денег, К-1/К-2): жетон этого чека — по нему сверка отличает «тот же чек» от другого покупателя с тем же составом.
        _checkoutToken = CartJsonHelper.ReadCheckToken(fallbackCartJson);
        _checkoutFallbackJson = fallbackCartJson;
        _checkoutFallbackTotal = fallbackTotal;
        // 2026-10-27 (ревью денег, К-3): неясная оплата прошлого запуска кассы — с диска (один раз на запуск).
        if (!_unknownLoaded)
        {
            _unknownLoaded = true;
            _unknownCheckout ??= UnknownFromEntry(PendingUnknownCheckoutStore.Load());
        }

        // 2026-10-27 (аудит кассы, В-4): прошлая попытка «в долг»/смешанной на старом пути осталась без ответа — перед повтором
        // сверяем её корзину с сервером, иначе второе нажатие создаёт вторую продажу (у долга — двойной долг клиента).
        // 2026-10-29: запись быстрого пути (QuickKey) серверной корзины не имеет — её сверяет повтор тем же ключом (QuickUnknownGuard).
        if (_unknownCheckout is { QuickKey: null } unknownBefore)
        {
            var settled = await ResolveUnknownCheckoutAsync(unknownBefore, request, fallbackCartJson, fallbackTotal, cancellationToken).ConfigureAwait(false);
            if (settled != null)
                return settled;
        }

        // 2026-10-29 (приёмка 1.17.65, В-1): запись «в полёте» (ключ записан до отправки, ответа не было — касса упала или оплату прервали):
        // исход сверяется с сервером по ключу, а не угадывается; провёденный чек повторно не пробиваем.
        // 2026-10-30 (приёмка 1.17.67, «Важно» 2): «Отложить в очередь» на сервер не идёт — чек встаёт в очередь с ТЕМ ЖЕ ключом, исход сверит досылка (replayed). Сверка здесь под 429
        // давала Unknown и «Оплата могла пройти» вместо откладывания.
        if (_unknownCheckout is { QuickKey: { Length: > 0 }, InFlight: true } inFlightRecord && !(request.DeferToQueue && IsQueueablePayment(request.PaymentMethod)))
        {
            var inFlightBlock = await ReconcileInFlightAsync(inFlightRecord, cancellationToken).ConfigureAwait(false);
            if (inFlightBlock != null)
                return inFlightBlock;
        }

        if (QuickUnknownGuard(request, quickDeclined: false) is { } quickUnknownBlock)
            return quickUnknownBlock;

        // 2026-09-29, требование владельца: «если сеть есть (галочка "онлайн"), а продажа в базу не
        // уходит — анимация максимум 2 секунды, дальше в фон и обслуживать следующего». Наличные и
        // безнал ждут ответа сервера не дольше ServerAnswerBudget: не ответил — чек в офлайн-очередь
        // с тем же ключом идемпотентности (быстрый путь) или с отметкой отправленной корзины (старый
        // путь), касса объявляет аварию сервера, досылка идёт в фоне. Раньше ожидание доходило до
        // 31 с (молчащий сервер: два запроса по 15 с) и 3 с на ответах 5xx/429.
        //
        // Каждый ответ сервера в ЭТОЙ оплате (успех или отказ 4xx) отсчитывает окно заново: старый
        // путь переносит чек несколькими запросами, и большой чек при живом сервере не должен уходить
        // в очередь. «В долг» и смешанная в очередь не ставятся — для них ожидание прежнее.
        // 2026-12-05 (ТЗ «старые ошибки», п. 2): чек на 0 (скидка 100 %) сервер не принимает (400 empty_sale) — отказ до отправки и до очереди, чек остаётся в кассе.
        // Автономный режим проводит такие чеки только в кассе, там сервера нет — как раньше. Чеку с «Расходом» — свой текст ниже.
        if (!_autonomous.IsCurrentSessionAutonomous && !ExpenseLines.Has(_cart.Root) && AmountDue(request, fallbackTotal) < 0.005)
        {
            PosLogger.Log("PAY: чек на 0,00 не отправляется (сервер отклоняет пустую продажу).", "PAYMENT");
            return PosCheckoutResult.Failed(ZeroReceiptText());
        }

        var queueable = IsQueueablePayment(request.PaymentMethod);
        // 2026-11-01 (К-08, code-review): срок и признаки — свойства КОНКРЕТНОЙ оплаты (локальная переменная и request.Wait), а не поля сервиса/статика:
        // параллельная оплата не меняет срок и текст окна уже идущей.
        var answerBudget = ChooseServerAnswerBudget(); // 5 с, если сервер недавно отвечал; иначе 1,8 с
        if (request.Wait is { } paymentWait)
        {
            paymentWait.CanQueue = queueable; // окно обещает «чек сохранится и отправится сам» только для способов, которые встают в очередь
            paymentWait.ServerWait = true;    // «сервер отвечает медленно» — только пока идёт запрос к серверу (не печать/устройства)
        }
        using var serverWait = new CancellationTokenSource();
        // 2026-10-30 (приёмка 1.17.67, «Важно» 1): пауза 429, полученная ДО нажатия «Оплатить» (лента, пульс), уже идёт — щит ждёт её внутри запроса.
        // Срок = 1,8 с + остаток паузы, иначе он истекал внутри чужой паузы и включалось «Автономно» при живом сервере.
        // 2026-12-03 (жалоба владельца «оплата грузится долго, если сервер не отвечает»): срок ответа ЖЁСТКИЙ и для «в долг» тоже, паузу 429 в него не добавляем —
        // не ответил за срок (или ответил «занят»/«ещё выполняется») → чек в очередь с тем же ключом, досылка в фоне.
        serverWait.CancelAfter(answerBudget);
        using var netCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, serverWait.Token);
        var net = netCts.Token;
        // 2026-10-30 (приёмка 1.17.66, «Важно» 1): 429 — сервер ЖИВ и просит паузу (Retry-After). Срок ответа на эту паузу = Retry-After + запас (до ~24 с), а не 1,8 с:
        // раньше щит ждал паузу внутри 1,8 с, срок истекал и объявлялась авария («Автономно») при живом сервере. Всего на паузы — не больше ThrottleTotalCap.
        var throttleSpent = TimeSpan.Zero;
        // 2026-12-03: пока идёт быстрый путь (один запрос pos/checkout), срок НЕ продлевается ответами сервера — это был главный источник «долгой» оплаты (каждый 500/409 давал ещё 2–5 с,
        // 429 — до 30 с). На 429 быстрый путь уходит в очередь сразу. Старый путь (перенос корзины несколькими запросами) продлевает срок, как раньше.
        var quickPhase = 1;
        var watch = ServerOutageMonitor.BeginResponseWatch(
            () =>
            {
                if (Volatile.Read(ref quickPhase) == 0)
                    serverWait.CancelAfter(answerBudget + ApiThrottle.RemainingBlock); // 2026-10-30 (приёмка 1.17.67): и после ответа учитываем идущую паузу
            },
            wait =>
            {
                if (Volatile.Read(ref quickPhase) == 1)
                {
                    PosLogger.Log($"PAY: сервер занят (429), пауза {wait.TotalSeconds:0} с — не ждём, чек в очередь с тем же ключом.", "PAYMENT");
                    serverWait.CancelAfter(TimeSpan.FromMilliseconds(1));
                    return;
                }

                // 2026-10-30 (приёмка 1.17.66, «Важно» 1): 429 — сервер ЖИВ и просит паузу. На старом пути срок ответа = Retry-After + запас (до ~24 с). Всего на паузы — не больше ThrottleTotalCap.
                if (throttleSpent >= ThrottleTotalCap)
                    return;
                throttleSpent += wait;
                serverWait.CancelAfter(ApiThrottle.CriticalBudget(wait));
                PosLogger.Log($"PAY: сервер занят (429), пауза {wait.TotalSeconds:0} с — срок ответа продлён до {ApiThrottle.CriticalBudget(wait).TotalSeconds:0} с, автономный режим не включается.", "PAYMENT");
            });
        _serverWait = serverWait;
        _responseWatch = watch;
        var paymentStartedMs = Environment.TickCount64;

        // 2026-12-05 (ТЗ «оплата на плохой связи», п. 1): серверная корзина старого пути (общая с досылкой очереди, см. ServerCartGate) и признак
        // «сервер отвечает, но медленно» — чек ушёл в очередь по сроку подготовки, аварию не объявляем.
        IDisposable? cartLease = null;
        var serverSlowButAlive = false;

        try
        {
            // 2026-09-15, по просьбе пользователя ("при зависании или отказе сервера программа
            // должна работать автономно и в фоне делать отправку") — живой случай: сервер не
            // падал с ошибкой, а просто ОЧЕНЬ долго отвечал на каждый шаг подготовки корзины
            // (sales/start/ensure-empty/пуш товаров) — 14-40+ секунд вместо обычных сотен
            // миллисекунд, оставаясь в пределах общего 55с таймаута HttpClient. Раньше касса
            // в этом случае просто молча ждала до конца вместо того, чтобы раньше уйти в уже
            // существующий безопасный офлайн-режим (см. catch (TaskCanceledException) ниже —
            // он уже умеет проверять WasCheckoutAlreadyAppliedAsync и не задваивать продажу).
            // Свой, более короткий бюджет времени именно на ЭТАП ПОДГОТОВКИ — чтобы при заметно
            // замедлившемся сервере кассир не ждал минуту+ за один чек, а получал управление
            // (локально/офлайн для наличных и карты — долг офлайн всё равно недоступен, честно
            // сообщит об этом дальше по коду) заметно раньше.
            // Скидку, выбранную в окне оплаты (в том числе списанные бонусы), кладём В СНИМОК
            // ЧЕКА ДО переноса корзины на сервер. Тогда она уезжает тем же путём, что и обычная
            // скидка, — внутри материализации (StagingCartService.ApplyOrderDiscountFromSnapshotAsync),
            // который годами работает.
            //
            // Раньше она отправлялась ОТДЕЛЬНЫМ запросом уже ПОСЛЕ переноса, и именно этот
            // запрос сервер стабильно заваливал с 500 («Оплата не прошла. Проверьте параметры
            // скидки»). Проверено 2026-09-22: то же самое поле тем же значением на ту же
            // корзину через API проходит с 200 — то есть запрос кассы корректен, а падает
            // сервер. Почему падает именно вызов из оплаты — со стороны кассы не видно, но
            // обходить его целиком надёжнее, чем угадывать причину чужой ошибки.
            //
            // Обычная скидка (не тронутая в окне оплаты) сюда не попадает: у неё
            // OrderDiscountBody пуст, потому что она уже лежит в снимке.
            //
            // ВАЖНО: в снимок скидка пишется ВСЕГДА, в том числе офлайн. Раньше здесь стояла
            // проверка «только если работаем с сервером», и офлайн-чек уходил в очередь БЕЗ
            // скидки, хотя сумма наличных в нём была уже уменьшена на неё. При выгрузке сервер
            // складывал позиции по полной цене и отвечал «Сумма, полученная наличными, меньше
            // суммы продажи» — чек навсегда оседал в «Некорректных чеках». Живой случай
            // 2026-09-22: три чека подряд, все с оплатой бонусами.
            var discountForSnapshot = request.OrderDiscountBody;
            var discountWentIntoSnapshot = false;
            if (discountForSnapshot is { Count: > 0 })
            {
                var snapshotPercent = discountForSnapshot.TryGetValue("order_discount_percent", out var pct) ? pct : null;
                var snapshotTotal = discountForSnapshot.TryGetValue("order_discount_total", out var sum) ? sum : null;
                ReceiptSnapshotCartEditor.PatchOrderDiscount(_cart, snapshotPercent, snapshotTotal);

                // Флаг влияет только на серверный путь: он говорит «отдельный запрос скидки
                // больше не нужен». Офлайн туда не идёт вовсе, поэтому его не поднимаем.
                discountWentIntoSnapshot = !OfflineModeHelper.UseLocalOperations && !_cart.IsLocalOffline;
            }

            // 2026-12-05 (строгий режим сервера, negative_price): «Расход» / Trade-in уходят на сервер скидкой на чек (ExpenseLines). Чек, где минус не меньше суммы товаров,
            // не отправляется. expenseSnapshot — чек кассира со строками как на экране: он печатается, ложится в очередь и в историю вместо серверной корзины без этих строк.
            var expense = ExpenseLines.Has(_cart.Root);
            if (expense && !_autonomous.IsCurrentSessionAutonomous && ExpenseLines.IsUnpayable(_cart.Root))
            {
                RestoreCartAfterFailedCheckout(fallbackCartJson);
                return PosCheckoutResult.Failed(ExpenseLines.UnpayableText());
            }

            var expenseSnapshot = expense ? _cart.GetRawText() : null;
            double? expenseDue = expense ? CartTotalsCalculator.Calculate(_cart.Root).TotalDue : null;

            // 2026-09-28, BE-11: сначала — продажа одним запросом (PosCheckoutService.Quick.cs):
            // снимок чека уже со скидкой уходит на сервер целиком, без переноса корзины. null —
            // этот чек новый адрес не берёт (или выключатель в настройках), дальше старый путь.
            var quickResult = await TryQuickCheckoutAsync(request, cancellationToken, net, answerBudget).ConfigureAwait(false);
            if (quickResult != null)
                return quickResult;
            // 2026-12-10 (аудит 10.12, дыра 1): серверный купон в чеке, а быстрый путь его не взял (офлайн-смена, нет связи, выключатель, итог не сошёлся) — старый путь провёл бы скидку купона как ручную.
            if (HasServerCoupon)
            {
                PosLogger.Log("PAY: в чеке серверный купон, а быстрый путь недоступен — продажа не проведена (старый путь потерял бы купон).", "WARNING");
                return CouponNeedsServerFailure();
            }
            // 2026-12-03: быстрый путь чек не взял — дальше старый путь, где ответы сервера продлевают срок (см. quickPhase выше).
            Interlocked.Exchange(ref quickPhase, 0);
            serverWait.CancelAfter(answerBudget + ApiThrottle.RemainingBlock);

            // 2026-10-29 (аварийный аудит, п. 2): быстрый путь этот чек не взял, а прошлая оплата «в долг»/смешанная с этим же чеком неясна —
            // старый путь (без ключа) мог бы создать вторую продажу. Чек возвращается в кассу.
            if (QuickUnknownGuard(request, quickDeclined: true) is { } quickUnknownAfter)
            {
                RestoreCartAfterFailedCheckout(fallbackCartJson);
                return quickUnknownAfter;
            }

            // 2026-10-27 (аудит кассы, С-1): старый путь не умеет передать, что предоплата долга внесена безналом (transfer_received для долга
            // не отправляется, довнесение идёт как оплата долга наличными) — «в ящике должно быть» завысилось бы на эту сумму. Лучше отказ
            // с понятным текстом, чем деньги не в той графе: повтор пойдёт быстрым путём, либо предоплата — наличными.
            if (string.Equals(request.PaymentMethod, "debt", StringComparison.OrdinalIgnoreCase)
                && !OfflineModeHelper.SellLocally && !_cart.IsLocalOffline
                && double.TryParse(request.NonCashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var nonCashPrepay) && nonCashPrepay > 0.005)
            {
                PosLogger.Log($"PAY: предоплата долга безналом {nonCashPrepay:0.00} не проведена — быстрый путь не сработал, старый путь записал бы её наличными.", "PAYMENT");
                RestoreCartAfterFailedCheckout(fallbackCartJson);
                return PosCheckoutResult.Failed(Tr.T(
                    "Предоплата долга безналом сейчас не может быть проведена: быстрая оплата не сработала, а запасной способ записал бы её как наличные. Продажа НЕ проведена. Повторите оплату или внесите предоплату наличными.",
                    "Карыздын алдын ала төлөмүн накталайсыз өткөрүү азыр мүмкүн эмес: ылдам төлөм иштеген жок, ал эми камдык жол аны накталай катары жазат. Сатуу ӨТКӨРҮЛГӨН ЖОК. Төлөмдү кайталаңыз же алдын ала төлөмдү накталай киргизиңиз.",
                    "A cashless debt prepayment can't be recorded right now: the fast payment did not work, and the fallback would record it as cash. The sale was NOT recorded. Retry the payment or take the prepayment in cash.",
                    "Borç ön ödemesi şu anda nakitsiz olarak işlenemiyor: hızlı ödeme çalışmadı, yedek yol bunu nakit olarak kaydederdi. Satış KAYDEDİLMEDİ. Ödemeyi tekrarlayın veya ön ödemeyi nakit alın.",
                    "Qarz oldindan to'lovini naqdsiz o'tkazib bo'lmaydi: tezkor to'lov ishlamadi, zaxira yo'l uni naqd deb yozardi. Sotuv O'TKAZILMADI. To'lovni takrorlang yoki oldindan to'lovni naqd oling."));
            }

            using var prepareCts = CancellationTokenSource.CreateLinkedTokenSource(net);
            // Перенос позиций на сервер идёт по одной, ~0,2 с на позицию. 2026-09-26, стресс-тест:
            // чек на 144 позиции не успевал за прежние фиксированные 25 с и уходил в офлайн-очередь
            // при живой связи. Даём время по размеру чека: 25 с + 0,35 с на позицию, не больше 3 мин.
            var prepareLines = _cart.HasCart ? CartDisplayHelper.EnumerateItems(_cart.Root).Count() : 0;
            // 2026-12-05 (ТЗ «оплата на плохой связи», п. 1): наличные и безнал можно поставить в очередь — подготовку корзины ждём не дольше LegacyPrepareBudget всего,
            // а не «пока сервер отвечает хоть иногда» (чек на 100 строк держал кассира минуту). «В долг», смешанная и eKassa — прежний срок: в очередь отсюда им нельзя.
            var hardPrepare = queueable && !IsMixedPayment(request.PaymentMethod)
                              && !NurMarketKassa.Services.Fiscal.FiscalSettings.ServerFiscalizes && !OfflineModeHelper.SellLocally;
            prepareCts.CancelAfter(hardPrepare ? LegacyPrepareBudget : TimeSpan.FromSeconds(Math.Min(180, 25 + 0.35 * prepareLines)));
            try
            {
                if (!OfflineModeHelper.SellLocally)
                {
                    // Досылка очереди может в этот миг отправлять свой чек из той же корзины — ждём её; это ожидание кассы, а не молчание сервера.
                    serverWait.CancelAfter(Timeout.InfiniteTimeSpan);
                    try
                    {
                        cartLease = await ServerCartGate.EnterPaymentAsync(prepareCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        serverSlowButAlive = !serverWait.IsCancellationRequested;
                        throw;
                    }

                    serverWait.CancelAfter(answerBudget + ApiThrottle.RemainingBlock);
                }

                // Корзина уже на сервере (например, это повтор после неудачной попытки) —
                // переносим заново, иначе добавленная в снимок скидка туда не доедет.
                await PrepareCartForCheckoutAsync(discountWentIntoSnapshot, prepareCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Срок подготовки вышел, а срок ответа ещё идёт — сервер отвечал, просто медленно.
                serverSlowButAlive |= hardPrepare && !serverWait.IsCancellationRequested;
                throw new TaskCanceledException("Подготовка чека заняла слишком долго — сервер отвечает медленно.");
            }

            if (!discountWentIntoSnapshot
                && request.OrderDiscountBody != null
                // 2026-12-05: чек с «Расходом», перенесённый на сервер, уже несёт скидку окна внутри общей суммы — второй PATCH заменил бы её и потерял «Расход».
                && !(expense && !_cart.IsLocalOffline && !OfflineModeHelper.SellLocally)
                && !await ApplyOrderDiscountAsync(request.OrderDiscountBody, hardPrepare ? prepareCts.Token : net).ConfigureAwait(false))
            {
                // 2026-09-29: скидка «не прошла», потому что сервер не ответил вовремя, — это не
                // ошибка скидки, а тот же уход в очередь, что и ниже (ApplyOrderDiscountAsync
                // глушит исключения и возвращает false).
                serverWait.Token.ThrowIfCancellationRequested();
                if (hardPrepare && prepareCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    serverSlowButAlive = true; // 2026-12-05: скидка не успела за тот же срок подготовки
                    throw new TaskCanceledException("Подготовка чека заняла слишком долго — сервер отвечает медленно.");
                }

                return PosCheckoutResult.Failed(PaymentErrorMessages.DiscountFailure);
            }

            // Capture the authoritative receipt only after server refresh and
            // after the final discount selected in the payment dialog.
            var cartJsonSnapshot = expenseSnapshot ?? _cart.GetRawText();
            var total = expenseDue ?? CartTotalsCalculator.Calculate(_cart.Root).TotalDue;

            // 2026-09-28, денежный баг продажи №1136 (окно оплаты 50,00 — продажа 42,50): итог
            // серверной корзины сверяется с итогом окна оплаты ДО проведения продажи в ОБЕ
            // стороны. Раньше ловилась только нехватка наличных, а если сервер насчитал МЕНЬШЕ
            // (акция товара, о которой касса не знала), продажа молча проходила на меньшую сумму,
            // а кассир уже взял деньги по окну оплаты. Сверяем с полем total самой корзины сервера —
            // это ровно та сумма, на которую он проведёт продажу.
            double? serverCartTotalField = null; // 2026-12-21 (ревью денег В-1/В-2): поле total серверной корзины — после сверки это сумма чека
            if (!OfflineModeHelper.SellLocally && !_cart.IsLocalOffline
                && (request.ExpectedTotal ?? expenseDue) is { } expectedTotal)
            {
                var hasServerTotalField = TryReadDecimal(_cart.Root, "total", out var serverTotalValue);
                var serverCartTotal = hasServerTotalField
                    ? (double)serverTotalValue
                    : CartTotalsCalculator.Calculate(_cart.Root).TotalDue;
                if (hasServerTotalField)
                    serverCartTotalField = serverCartTotal;
                if (Math.Abs(serverCartTotal - expectedTotal) > 0.01 + 1e-6)
                {
                    var diff = Math.Abs(serverCartTotal - expectedTotal);
                    // 2026-12-17 (аудит 16–17.12, «Сумма чека на сервере другая» без причины): разбор по строкам — какая строка и на сколько разошлась (кассир видит, журнал хранит полную разбивку).
                    var why = CheckoutTotalExplainer.Explain(fallbackCartJson, _cart.Root, (decimal)expectedTotal, (decimal)serverCartTotal);
                    PosLogger.Log(
                        $"PAY mismatch: окно оплаты {expectedTotal:0.00}, серверная корзина {serverCartTotal:0.00} " +
                        $"(касса по корзине {total:0.00}) — продажа не проведена. Причина: {why.LogText}. Корзина: {cartJsonSnapshot}",
                        "PAYMENT");
                    if (expense)
                    {
                        RestoreCartAfterFailedCheckout(fallbackCartJson); // 2026-12-05: в кассе остаётся чек со строкой «Расход», а не серверная корзина со скидкой
                        return PosCheckoutResult.Failed(ExpenseLines.ServerTotalDiffersText(serverCartTotal, expectedTotal));
                    }

                    return PosCheckoutResult.FailedServerTotal(Tr.T( // 2026-12-21: + итог сервера — повторная оплата откроется с ним, а не с пересчётом кассы (петля отказов)
                        $"Сумма чека на сервере {serverCartTotal:0.00} сом, а в окне оплаты было {expectedTotal:0.00} сом (разница {diff:0.00}). "
                        + why.CashierText + " "
                        + "Продажа НЕ проведена. Чек обновлён по данным сервера (например, акция товара) — проверьте сумму и нажмите «Оплатить» ещё раз.",
                        $"Сервердеги чектин суммасы {serverCartTotal:0.00} сом, ал эми төлөм терезесинде {expectedTotal:0.00} сом болчу (айырмасы {diff:0.00}). "
                        + why.CashierText + " "
                        + "Сатуу ӨТКӨРҮЛГӨН ЖОК. Чек сервердин маалыматы боюнча жаңыртылды (мисалы, товардын акциясы) — сумманы текшерип, «Төлөө» баскычын кайра басыңыз.",
                        $"The receipt total on the server is {serverCartTotal:0.00} som, but the payment window showed {expectedTotal:0.00} som (difference {diff:0.00}). "
                        + why.CashierText + " "
                        + "The sale was NOT recorded. The receipt has been updated from the server (for example, a product promotion) — check the total and click “Pay” again.",
                        $"Sunucudaki fiş tutarı {serverCartTotal:0.00} som, ödeme penceresinde ise {expectedTotal:0.00} som vardı (fark {diff:0.00}). "
                        + why.CashierText + " "
                        + "Satış KAYDEDİLMEDİ. Fiş sunucu verilerine göre güncellendi (örneğin ürün kampanyası) — tutarı kontrol edip «Öde» düğmesine tekrar tıklayın.",
                        $"Serverdagi chek summasi {serverCartTotal:0.00} so'm, to'lov oynasida esa {expectedTotal:0.00} so'm edi (farq {diff:0.00}). "
                        + why.CashierText + " "
                        + "Sotuv O'TKAZILMADI. Chek server ma'lumotlari bo'yicha yangilandi (masalan, mahsulot aksiyasi) — summani tekshirib, «To'lash» tugmasini yana bosing."),
                        serverCartTotal);
                }
            }

            // 2026-12-21 (ревью денег В-1/В-2): сверка прошла — сумма чека та, на которую сервер проведёт продажу (поле total его корзины), а не пересчёт кассы по строкам.
            // Иначе при итоге сервера меньше кассы наличные «не сходились» (петля отказов), а после продажи по итогу сервера чек, сдача, история и долг шли по расчёту кассы.
            // Итог 0 не берём (Н-3); у чека с «Расходом» сумма своя (expenseDue).
            if (expenseDue is null && serverCartTotalField is { } serverSum && double.IsFinite(serverSum) && serverSum > 0.005)
                total = Math.Round(serverSum, 2, MidpointRounding.AwayFromZero);

            // Сверяем наличные с итогом ПОСЛЕ переноса чека на сервер.
            //
            // Кассир вводит деньги по сумме, которую показала касса ДО переноса. Если серверная
            // корзина после переноса стоит дороже — из-за скидки, не доехавшей до сервера, или
            // из-за копейки на весовом товаре, — сервер отвечает «Сумма, полученная наличными,
            // меньше суммы продажи», и кассир видит отказ без единой цифры: ни сколько не
            // хватило, ни почему. Ловим это здесь и называем обе суммы.
            if (string.Equals(request.PaymentMethod, "cash", StringComparison.OrdinalIgnoreCase)
                && double.TryParse(request.CashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var cashGiven)
                && cashGiven + 0.005 < total)
            {
                var shortfall = total - cashGiven;
                PosLogger.Log(
                    $"PAY mismatch: наличные {cashGiven:0.00}, итог после переноса {total:0.00}, "
                    + $"не хватает {shortfall:0.00}. Корзина: {cartJsonSnapshot}",
                    "PAYMENT");
                if (expense)
                    RestoreCartAfterFailedCheckout(fallbackCartJson); // 2026-12-05

                var shortText = Tr.T(
                    $"Сумма чека изменилась при переносе на сервер: касса показала {cashGiven:0.00} сом, "
                    + $"сервер посчитал {total:0.00} сом (не хватает {shortfall:0.00}). "
                    + "Чаще всего это скидка, которую сервер не принял. Проверьте скидку и повторите оплату.",
                    $"Чектин суммасы серверге өткөрүүдө өзгөрдү: касса {cashGiven:0.00} сом көрсөттү, "
                    + $"сервер {total:0.00} сом эсептеди ({shortfall:0.00} жетишпейт). "
                    + "Көбүнчө бул сервер кабыл албаган арзандатуу. Арзандатууну текшерип, төлөмдү кайталаңыз.",
                    $"The receipt total changed when it was sent to the server: the till showed {cashGiven:0.00} som, "
                    + $"the server calculated {total:0.00} som ({shortfall:0.00} short). "
                    + "This is usually a discount the server didn't accept. Check the discount and retry the payment.",
                    $"Fiş tutarı sunucuya aktarılırken değişti: kasa {cashGiven:0.00} som gösterdi, "
                    + $"sunucu {total:0.00} som hesapladı ({shortfall:0.00} eksik). "
                    + "Bu genellikle sunucunun kabul etmediği bir indirimdir. İndirimi kontrol edip ödemeyi tekrarlayın.",
                    $"Chek summasi serverga o'tkazilganda o'zgardi: kassa {cashGiven:0.00} so'm ko'rsatdi, "
                    + $"server {total:0.00} so'm hisobladi ({shortfall:0.00} yetishmaydi). "
                    + "Odatda bu server qabul qilmagan chegirma. Chegirmani tekshirib, to'lovni takrorlang.");
                // 2026-12-21 (приёмка Fable, Н-1): итог сервера уже взят (поле total корзины, сверка с допуском 0,01 прошла) — отказ несёт его: следующее окно оплаты откроется
                // на сумме сервера (ServerTotalHint.ForDialog принимает и разницу 0,01), а не снова на сумме кассы. Иначе «без сдачи» 100,00 при сервере 100,01 — отказ по кругу.
                return expenseDue is null && serverCartTotalField is { } hintTotal && hintTotal > 0.005
                    ? PosCheckoutResult.FailedServerTotal(shortText, total)
                    : PosCheckoutResult.Failed(shortText);
            }

            if (OfflineModeHelper.SellLocally || _cart.IsLocalOffline)
            {
                // 2026-09-29: в аварии сервера — свой, не пугающий текст (чек остаётся в кассе).
                if (OfflineModeHelper.IsServerOutage && OutageUnavailablePaymentMessage(request.PaymentMethod) is { } outageMessage)
                    return PosCheckoutResult.Failed(outageMessage);

                // 2026-10-29: «в долг» без связи разрешена (владелец): клиент и лимит проверяются по кэшу кассы в CompleteOfflineCheckoutAsync.
                // 2026-11-27 (жалоба владельца «смешанная оплата не работает, сервер не отвечает»): смешанная без связи тоже встаёт в очередь
                // (разбивка нал/безнал хранится в записи, досылка — только быстрым путём с ключом), проверка — в CompleteOfflineCheckoutAsync.

                // 2026-10-29: «в долг» после неясной быстрой оплаты (ответ не пришёл, ключ записан на диск) встаёт в очередь С ТЕМ ЖЕ КЛЮЧОМ: если сервер
                // продажу уже записал, досылка получит «replayed», а не второй долг клиента.
                string? reuseKey = null;
                if (string.Equals(request.PaymentMethod, "debt", StringComparison.OrdinalIgnoreCase)
                    && _unknownCheckout is { QuickKey: { Length: > 0 } unknownKey } unknownRec && IsSameCheckAsUnknown(unknownRec))
                    reuseKey = unknownKey;
                var offlineResult = await CompleteOfflineCheckoutAsync(request, cartJsonSnapshot, total,
                        entryId: reuseKey, quickAttempted: reuseKey != null)
                    .ConfigureAwait(false);
                if (offlineResult.SavedOffline && reuseKey != null)
                {
                    ClearUnknown();
                    ClearInFlight(reuseKey);
                }

                return offlineResult;
            }

            return await CompleteOnlineCheckoutAsync(request, cartJsonSnapshot, total, net, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ApiException ex)
        {
            PaymentErrorMessages.Log("Checkout API error", ex);

            // 2026-09-28, стресс-тест (сервер ответил 502): шлюз мог отдать 5xx уже ПОСЛЕ того, как
            // продажа провелась. Как и при таймауте, сначала спрашиваем сервер о судьбе этой
            // продажи — иначе кассир повторит оплату и получит двойной чек.
            // Текущий ID корзины: после переноса отложенного чека на сервер он уже не тот, что был.
            // 2026-12-05 (ТЗ «оплата на плохой связи», п. 4): спрашиваем только про корзину, на которую checkout УЖЕ отправлялся: сбой при подготовке ничего провести не мог,
            // а лишний запрос на молчащем сервере держал кассира ещё до 5 с.
            if (ex.StatusCode is >= 500 and <= 599
                && await WasCheckoutAlreadyAppliedAsync(_legacyCheckoutPostedCartId, serverWait.Token).ConfigureAwait(false))
                return CompleteAlreadyAppliedCheckout(request, fallbackCartJson, fallbackTotal);

            // 2026-09-29: сбой сервера (5xx, 408, 429, повреждённый ответ) — не ошибка для кассира:
            // сервер объявлен недоступным, чек уходит в офлайн-очередь, как при обрыве сети.
            if (ServerOutageMonitor.IsServerFailureStatus(ex.StatusCode))
                return await SaveOfflineAfterServerFailureAsync(request, fallbackCartJson, fallbackTotal, ex).ConfigureAwait(false);

            RestoreCartAfterFailedCheckout(fallbackCartJson);

            // 2026-12-23 (аудит №5 кассы, п. 3, Б-1): старый путь (серверная корзина: туша не найдена, смена без серверного id, особые строки) при нехватке отдавал только текст —
            // без «Продать по PIN владельца» и без автоповтора при включённой настройке. Теперь тот же признак, что у быстрого пути: окно кассы повторит оплату с
            // allow_negative_stock (повтор идёт быстрым путём). Если продажа в минус уже подтверждена, а чек снова ушёл старым путём (он флаг не передаёт) — понятный текст,
            // что убрать. Нехватка вместе с запретом просрочки/резерва — список товаров, без PIN (флаг снял бы и эти запреты).
            // 2026-12-23 (аудит №6, Н-1): PIN предлагаем, только если повтор с флагом уйдёт быстрым путём (туша без carcass_id, тело собирается); иначе сразу «что убрать».
            if (LegacyStockRefusal(ex, request.AllowNegativeStock, () => QuickRetryCanSellIntoMinus(request)) is { } stockRefusal)
                return stockRefusal;

            // 2026-09-14, живой баг: "cashbox_id: Касса не найдена или не принадлежит этому
            // филиалу" повторялся даже после того, как PosApp.PosCashboxId стал сверяться со
            // списком касс компании при входе (MainWindow.RefreshShiftStateAsync) — этот список
            // (ConstructionCashboxesListAsync) не фильтруется по филиалу, поэтому касса из
            // ДРУГОГО филиала той же компании проходила проверку "есть в списке" и оставалась
            // выбранной навсегда. Сервер — единственный, кто реально знает правильную привязку
            // к филиалу, поэтому при ЭТОЙ конкретной ошибке сбрасываем и заново подбираем ID
            // кассы прямо здесь, а не полагаемся на клиентскую сверку списком.
            if (IsCashboxRejectedError(ex.Message))
            {
                var reassigned = await TryReassignCashboxAsync(cancellationToken).ConfigureAwait(false);
                return PosCheckoutResult.Failed(reassigned
                    ? Tr.T("Касса была переназначена (старая не подходит для вашего филиала). Нажмите «Оплатить» ещё раз.",
                        "Касса алмаштырылды (мурункусу филиалыңызга туура келбейт). «Төлөө» баскычын дагы бир жолу басыңыз.",
                        "The till was reassigned (the old one doesn't match your branch). Click “Pay” again.",
                        "Kasa yeniden atandı (eskisi şubenize uymuyor). «Öde» düğmesine tekrar tıklayın.",
                        "Kassa qayta tayinlandi (eskisi filialingizga mos emas). «To'lash» tugmasini yana bir bor bosing.")
                    : Tr.T("Ни одна касса компании не подходит для вашего филиала. Обратитесь к администратору NurCRM — " +
                      "проверьте привязку кассы к филиалу в веб-версии.",
                        "Компаниянын бир да кассасы филиалыңызга туура келбейт. NurCRM администраторуна кайрылыңыз — " +
                        "веб-версияда кассанын филиалга байланышын текшериңиз.",
                        "None of the company's tills match your branch. Contact your NurCRM administrator — " +
                        "check the till's branch assignment in the web version.",
                        "Şirketin hiçbir kasası şubenize uymuyor. NurCRM yöneticinize başvurun — " +
                        "web sürümünde kasanın şubeye bağlantısını kontrol edin.",
                        "Kompaniyaning birorta kassasi filialingizga mos emas. NurCRM administratoriga murojaat qiling — " +
                        "veb-versiyada kassaning filialga bog'lanishini tekshiring."));
            }

            return FailedFor(ex); // 2026-12-17: + данные смены (data.last_shift) при отказе shift_closed
        }
        catch (HttpRequestException ex)
        {
            PosLogger.Log($"Checkout network error, saving offline: {ex}", "PAYMENT");
            if (await WasCheckoutAlreadyAppliedAsync(_legacyCheckoutPostedCartId, serverWait.Token).ConfigureAwait(false))
                return CompleteAlreadyAppliedCheckout(request, fallbackCartJson, fallbackTotal);
            // 2026-09-29: общий путь с 5xx — авария объявляется, чек с отметкой отправленной корзины.
            return await SaveOfflineAfterServerFailureAsync(request, fallbackCartJson, fallbackTotal, ex).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            PosLogger.Log("Checkout canceled by caller.", "DEBUG");
            throw;
        }
        catch (OperationCanceledException ex) when (serverWait.IsCancellationRequested)
        {
            // 2026-09-29: сервер не ответил за ServerAnswerBudget (см. начало метода). Сверку «не
            // прошла ли уже» здесь не делаем — на неё нет времени; её сделает досылка: быстрый путь
            // повторит тот же ключ, старый путь сперва спросит статус отправленной корзины.
            PosLogger.Log(
                $"PAY: сервер не ответил за {answerBudget.TotalSeconds:0.0} с (ответов сервера в этой оплате: {watch.Answers}, " +
                $"прошло {Environment.TickCount64 - paymentStartedMs} мс) — чек в очередь, досылка в фоне" +
                (_legacyCheckoutPostedCartId != null ? $", checkout корзины {_legacyCheckoutPostedCartId} уже отправлен." : "."),
                "PAYMENT");
            return await SaveOfflineAfterServerFailureAsync(request, fallbackCartJson, fallbackTotal, ex).ConfigureAwait(false);
        }
        catch (TaskCanceledException ex)
        {
            PosLogger.Log($"Checkout HTTP timeout: {ex.GetType().Name}", "WARNING");
            // 2026-09-13, живой баг: таймаут ответа НЕ означает, что checkout не выполнился —
            // запрос мог реально дойти и провестись на сервере, просто ответ не успел вернуться.
            // Раньше касса в любом случае считала это провалом: списывала остаток локально ЕЩЁ
            // РАЗ (сервер его уже списал) и ставила чек в офлайн-очередь — при восстановлении
            // связи очередь реплеится ЧЕРЕЗ /pos/sales/start/, создавая СОВЕРШЕННО НОВУЮ продажу
            // (не тот же ID) поверх уже прошедшей — задвоенный чек и задвоенное списание остатка.
            // Перед тем как считать checkout неудавшимся, спрашиваем у сервера настоящий статус
            // ЭТОЙ ЖЕ продажи по её ID (WasCheckoutAlreadyAppliedAsync) — если он уже не "new",
            // checkout прошёл, и втоое списание/реплей делать нельзя.
            if (await WasCheckoutAlreadyAppliedAsync(_legacyCheckoutPostedCartId, serverWait.Token).ConfigureAwait(false))
                return CompleteAlreadyAppliedCheckout(request, fallbackCartJson, fallbackTotal);
            // 2026-09-29: общий путь с 5xx — авария объявляется, чек с отметкой отправленной корзины.
            return await SaveOfflineAfterServerFailureAsync(request, fallbackCartJson, fallbackTotal, ex, serverSlowButAlive).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PaymentErrorMessages.Log("Checkout unexpected error", ex);
            RestoreCartAfterFailedCheckout(fallbackCartJson);
            return PosCheckoutResult.Failed(PaymentErrorMessages.ForCashier(ex));
        }
        finally
        {
            cartLease?.Dispose(); // 2026-12-05: серверная корзина снова свободна для досылки очереди
            ClearLegacyInFlight(); // 2026-10-30
            request.Wait?.End(); // 2026-11-01 (К-08): оплата кончилась — «сервер отвечает медленно» больше не показывать
            watch.Stop();
            _serverWait = null;
            _responseWatch = null;
        }
    }

    /// <summary>2026-09-29: сколько касса ждёт ответа сервера при оплате наличными/безналом,
    /// прежде чем отдать чек в очередь (владелец: «максимум 2 секунды»). 1,8 с — чтобы вместе с
    /// записью в очередь и окном результата кассир ждал не больше двух секунд.</summary>
    internal static readonly TimeSpan ServerAnswerBudgetFast = TimeSpan.FromSeconds(1.8);

    /// <summary>2026-11-01 (К-08, аудит «10 из 10»; «Касса Пальма»: 42 лишних ухода в офлайн за неделю): сервер ЖИВ, но отвечает медленно (2–3 с на запрос,
    /// слабый мобильный интернет) — на стенде 6 оплат из 6 уходили в очередь, «авария» объявлялась в каждой, касса почти всё время «Автономно» (нет «в долг»,
    /// нет сверки цен, номера чеков позже). Пока сервер недавно отвечал (состояние «Онлайн», успешный ответ не старше 2 минут), оплата ждёт его до 5 с;
    /// кассир видит в окне оплаты «сервер отвечает медленно» уже со 2-й секунды (PaymentStatusDialog). Двойной продажи нет: чек в очередь уходит с ТЕМ ЖЕ
    /// ключом идемпотентности, что и запрос. Сервер не отвечал/в аварии — прежние 1,8 с. Решение владельца: «максимум 2 секунды» (29.09) смягчено до 5 с по
    /// ответу Умара 31.10. ОДНА константа. Решение владельца 01.11.2026: 5 с. Вернуть «2 секунды» = приравнять значение к <see cref="ServerAnswerBudgetFast"/>.</summary>
    // 2026-12-03 (жалоба владельца «оплата грузится долго, если сервер не отвечает»): срок ЖЁСТКИЕ 2 с суммарно (без продления ответами) — как решено 29.09; 5 с (01.11) отменено.
    internal static readonly TimeSpan ServerAnswerBudgetSlow = TimeSpan.FromSeconds(2);

    private static TimeSpan ChooseServerAnswerBudget()
    {
        if (ServerOutageMonitor.State != ServerLinkState.Online)
            return ServerAnswerBudgetFast;
        // 2026-12-03: eKassa (фискальный чек выдаёт сервер, в фон не уходит) — срок 1.18.1 (5 с при живом сервере), чтобы фискальный чек не уходил в очередь из-за 2 с.
        if (NurMarketKassa.Services.Fiscal.FiscalSettings.ServerFiscalizes)
            return ServerOutageMonitor.LastSuccessAt is { } lastFiscal && DateTimeOffset.Now - lastFiscal < TimeSpan.FromMinutes(2)
                ? TimeSpan.FromSeconds(5)
                : ServerAnswerBudgetFast;
        return ServerOutageMonitor.LastSuccessAt is { } last && DateTimeOffset.Now - last < TimeSpan.FromMinutes(2)
            ? ServerAnswerBudgetSlow
            : ServerAnswerBudgetFast;
    }

    /// <summary>2026-10-30 (приёмка 1.17.66, «Важно» 1): сколько всего секунд пауз 429 оплата готова ждать (после — «Сервер занят: повторить / отложить в очередь»).</summary>
    internal static readonly TimeSpan ThrottleTotalCap = TimeSpan.FromSeconds(30);

    /// <summary>2026-12-05 (ТЗ «оплата на плохой связи», п. 1): сколько всего кассир ждёт подготовку серверной корзины на старом пути (наличные, безнал).</summary>
    internal static readonly TimeSpan LegacyPrepareBudget = TimeSpan.FromSeconds(6);

    /// <summary>2026-12-05: сколько кассир берёт по этому чеку: итог окна оплаты, а если его не передали — итог чека со скидкой окна.</summary>
    private double AmountDue(PosCheckoutRequest request, double cartTotal)
    {
        if (request.ExpectedTotal is { } expected)
            return expected;
        if (request.OrderDiscountBody is not { Count: > 0 } discount)
            return cartTotal;
        var preview = CartJsonHelper.ParseObjectOrEmpty(_cart.GetRawText());
        foreach (var (key, value) in discount)
            preview[key] = value;
        using var doc = JsonDocument.Parse(preview.ToJsonString());
        return CartTotalsCalculator.Calculate(doc.RootElement).TotalDue;
    }

    private static string ZeroReceiptText() => Tr.T(
        "Итог чека 0 — сервер такую продажу не принимает. Уменьшите скидку (итог должен быть хотя бы 0,01 сом). Чек остался в кассе.",
        "Чектин жыйынтыгы 0 — сервер мындай сатууну кабыл албайт. Арзандатууну азайтыңыз (жыйынтык кеминде 0,01 сом болушу керек). Чек кассада калды.",
        "The receipt total is 0 — the server does not accept such a sale. Reduce the discount (the total must be at least 0.01 som). The receipt stays in the till.",
        "Fiş toplamı 0 — sunucu böyle bir satışı kabul etmiyor. İndirimi azaltın (toplam en az 0,01 som olmalı). Fiş kasada kaldı.",
        "Chek jami 0 — server bunday sotuvni qabul qilmaydi. Chegirmani kamaytiring (jami kamida 0,01 so'm bo'lishi kerak). Chek kassada qoldi.");

    private DateTime _payStartedUtc = DateTime.MinValue;

    private CancellationTokenSource? _serverWait;
    private ServerOutageMonitor.ResponseWatch? _responseWatch;

    /// <summary>Наличные, безнал и (2026-11-27) смешанную можно поставить в офлайн-очередь; «в долг» — нет (у неё свой путь без связи).
    /// 2026-11-27 (жалоба владельца «смешанная оплата не работает, сервер не отвечает»): смешанная ждёт сервер тем же сроком, что наличные, и при молчании
    /// сервера встаёт в очередь с ТЕМ ЖЕ ключом идемпотентности (разбивка нал/безнал — в записи очереди, NonCashReceived). Раньше — отказ «недоступна, пока сервер не отвечает».</summary>
    private static bool IsQueueablePayment(string? paymentMethod) =>
        !string.Equals(paymentMethod, "debt", StringComparison.OrdinalIgnoreCase);

    private static bool IsMixedPayment(string? paymentMethod) =>
        string.Equals(paymentMethod, "mixed", StringComparison.OrdinalIgnoreCase);

    /// <summary>Сервер провёл продажу — окно ожидания больше не нужно: дальнейшая работа (номер
    /// чека, печать) не должна увести уже проведённую продажу в очередь.</summary>
    private void DisarmServerWait()
    {
        _responseWatch?.Stop();
        try
        {
            _serverWait?.CancelAfter(Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// MaterializeSnapshotOnServerAsync clears the cart before its network work
    /// completes; a non-network failure must not leave the cashier staring at an
    /// empty receipt after they already rang up a full basket.
    /// </summary>
    private void RestoreCartAfterFailedCheckout(string fallbackCartJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(fallbackCartJson) ? "{}" : fallbackCartJson);
            _cart.SetCart(doc.RootElement);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Checkout cart restore after failure skipped: {ex}", "PAYMENT");
        }
    }

    /// <summary>См. CheckoutAsync: корзина, на которую старый путь уже отправил checkout.</summary>
    private string? _legacyCheckoutPostedCartId;

    /// <summary>2026-10-30 (приёмка 1.17.65, «Важно»: двойная продажа при сбое): запись «в полёте» старого пути. Старый путь идёт без ключа идемпотентности,
    /// его «ключ» — id серверной корзины. Раньше id попадал на диск только ПОСЛЕ неясного исхода: сбой процесса через миг после отправки не оставлял следов,
    /// и повторное «Оплатить» создавало вторую продажу (поштучная из пачки, «Доп. услуга», товар с id не UUID, отказ 4xx быстрого пути).
    /// Теперь запись пишется до отправки; при следующей оплате ResolveUnknownCheckoutAsync сверит статус корзины. Нормальный исход снимает её (finally в CheckoutAsync).</summary>
    private UnknownCheckout? _legacyInFlight;

    private void MarkLegacyInFlight(PosCheckoutRequest request, string cartId)
    {
        // Чужую неясность (запись быстрого пути или прошлой попытки) не затираем.
        if (_unknownCheckout is not null && !ReferenceEquals(_unknownCheckout, _legacyInFlight))
            return;
        var record = new UnknownCheckout(
            cartId, CartSignature(_checkoutFallbackJson, _checkoutFallbackTotal), CartLineParts(_checkoutFallbackJson), _checkoutToken,
            DateTimeOffset.Now,
            request.PaymentMethod ?? "",
            double.TryParse(request.CashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var cashPart) && cashPart > 0.005,
            request.ClientId, request.CashReceived, request.NonCashReceived, request.ExpectedTotal);
        _unknownCheckout = record;
        _legacyInFlight = record;
        PendingUnknownCheckoutStore.Save(UnknownToEntry(record));
    }

    /// <summary>2026-10-30: оплата дошла до определённого исхода (проведена, отказ, чек в очереди) — запись «в полёте» старого пути больше не нужна.
    /// Если при неясном исходе её заменила другая запись (долг/смешанная), не трогаем.</summary>
    private void ClearLegacyInFlight()
    {
        var mine = _legacyInFlight;
        _legacyInFlight = null;
        if (mine is not null && ReferenceEquals(_unknownCheckout, mine))
            ClearUnknown();
    }

    /// <summary>2026-09-29: оплата упала из-за сервера (5xx/408/429, таймаут, обрыв, повреждённый
    /// ответ) и сверка «не прошла ли уже» ответила «нет или неизвестно». Раньше на 5xx кассир видел
    /// «Оплата не прошла … повторите через минуту», а сеть/таймаут уходили в очередь с причиной
    /// сбоя в тексте. Теперь одинаково: сервер объявляется недоступным (дальше касса работает
    /// автономно без ожидания таймаутов), чек — в офлайн-очередь. Если checkout старого пути уже
    /// ушёл на сервер, запись очереди несёт его корзину (см. CompleteOfflineCheckoutAsync).
    /// «В долг» и смешанную очередь не принимает — чек возвращается в кассу с понятным текстом.</summary>
    private async Task<PosCheckoutResult> SaveOfflineAfterServerFailureAsync(
        PosCheckoutRequest request,
        string fallbackCartJson,
        double fallbackTotal,
        Exception failure,
        bool serverSlowButAlive = false)
    {
        // 2026-10-30 (приёмка 1.17.66, «Важно» 1): если в этой оплате сервер отвечал 429 («занят»), срок вышел из-за паузы, а не из-за молчания — аварию не объявляем.
        // 2026-12-05: и когда сервер отвечал, но подготовка не уложилась в срок (serverSlowButAlive) — он жив, «Автономно» не включаем.
        if (!serverSlowButAlive && !ApiThrottle.IsThrottled(failure) && !ApiThrottle.ThrottledSince(_payStartedUtc))
            ServerOutageMonitor.ReportFailure(
                Tr.T("оплата", "төлөм", "payment", "ödeme", "to'lov"), failure, hard: true);

        var unavailable = OutageUnavailablePaymentMessage(request.PaymentMethod);
        // 2026-10-29: «в долг» после сбоя сервера — в очередь только если оплата ещё не уходила на сервер старым путём (без ключа); иначе исход неизвестен.
        if (unavailable == null && string.Equals(request.PaymentMethod, "debt", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(_legacyCheckoutPostedCartId))
            unavailable = DebtOutcomeUnknownText;
        // 2026-11-27: смешанная, уже отправленная старым путём (без ключа), в очередь не идёт: досылка такой записи шла бы старым путём, а он безналичную часть
        // не передаёт. Чек остаётся в кассе, повтор сначала сверит прошлую попытку (ResolveUnknownCheckoutAsync) — второй продажи нет.
        if (unavailable == null && IsMixedPayment(request.PaymentMethod) && !string.IsNullOrWhiteSpace(_legacyCheckoutPostedCartId))
            unavailable = MixedOutcomeUnknownText;
        if (unavailable != null)
        {
            // 2026-10-27 (аудит кассы, В-4): checkout этой корзины на старом пути МОГ дойти до сервера (ответ потерян). Чек возвращается
            // в кассу, а следующая оплата сначала сверит эту корзину (CheckoutAsync → ResolveUnknownCheckoutAsync), а не создаст вторую продажу.
            if (!string.IsNullOrWhiteSpace(_legacyCheckoutPostedCartId))
            {
                _unknownCheckout = new UnknownCheckout(
                    _legacyCheckoutPostedCartId!, CartSignature(fallbackCartJson, fallbackTotal), CartLineParts(fallbackCartJson), _checkoutToken,
                    DateTimeOffset.Now,
                    request.PaymentMethod ?? "",
                    double.TryParse(request.CashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var cashPart) && cashPart > 0.005,
                    request.ClientId, request.CashReceived, request.NonCashReceived, request.ExpectedTotal);
                // 2026-10-27 (ревью денег, К-3): на диск — перезапуск кассы между попытками не должен стирать защиту от второй продажи.
                PendingUnknownCheckoutStore.Save(UnknownToEntry(_unknownCheckout));
                PosLogger.Log($"PAY: исход оплаты ({request.PaymentMethod}) неизвестен, корзина {_legacyCheckoutPostedCartId} — повтор будет сверен с сервером.", "PAYMENT");
            }

            RestoreCartAfterFailedCheckout(fallbackCartJson);
            PosLogger.Log($"Checkout: сервер не отвечает, способ оплаты {request.PaymentMethod} в очередь не ставится — чек оставлен в кассе.", "PAYMENT");
            return PosCheckoutResult.Failed(unavailable);
        }

        var fallback = BuildOfflineFallback(fallbackCartJson, fallbackTotal, request.OrderDiscountBody);
        PosLogger.Log(
            $"Checkout: сервер не отвечает ({ServerOutageMonitor.Describe(failure)}) — чек в офлайн-очередь" +
            (_legacyCheckoutPostedCartId != null ? $", checkout корзины {_legacyCheckoutPostedCartId} уже отправлялся — досылка сверит её статус." : "."),
            "PAYMENT");
        // Быстрый путь в этой оплате уже отправлял чек и получил 500 дважды — запись очереди
        // получает тот же ключ: если продажа всё же прошла, досылка получит «replayed», а не дубль.
        var quickKey = _legacyCheckoutPostedCartId == null ? _quickKeyAbandonedOn500 : null;
        return await CompleteOfflineCheckoutAsync(
                request, fallback.CartJson, fallback.Total,
                serverSlowButAlive
                    ? Tr.T("сервер NurCRM отвечает медленно", "NurCRM сервери жай жооп берүүдө", "the NurCRM server is responding slowly",
                        "NurCRM sunucusu yavaş yanıt veriyor", "NurCRM serveri sekin javob bermoqda")
                    : Tr.T("сервер NurCRM не отвечает", "NurCRM сервери жооп бербей жатат", "the NurCRM server is not responding",
                        "NurCRM sunucusu yanıt vermiyor", "NurCRM serveri javob bermayapti"),
                entryId: quickKey,
                quickAttempted: quickKey != null,
                submittedCartId: _legacyCheckoutPostedCartId)
            .ConfigureAwait(false);
    }

    /// <summary>2026-10-29: оплата «в долг» ушла на сервер старым путём и ответа нет — чек возвращён в кассу, повтор сперва сверит прошлую попытку с сервером.</summary>
    private static string DebtOutcomeUnknownText => Tr.T(
        "Связь пропала в момент оплаты «в долг». Чек сохранён в кассе. Нажмите «Оплатить» ещё раз: касса сверит прошлую попытку и оформит продажу без связи, не создав вторую.",
        "«Карызга» төлөө учурунда байланыш үзүлдү. Чек кассада сакталды. «Төлөө» баскычын дагы бир жолу басыңыз: касса мурунку аракетти салыштырып, экинчисин түзбөстөн байланышсыз жасайт.",
        "The connection dropped during the credit payment. The receipt is kept in the till. Press “Pay” again: the till will check the previous attempt and record the sale without a connection, without creating a second one.",
        "«Veresiye» ödeme sırasında bağlantı koptu. Fiş kasada tutuluyor. «Öde»ye tekrar basın: kasa önceki denemeyi kontrol eder ve ikincisini oluşturmadan satışı bağlantısız kaydeder.",
        "«Qarzga» to'lov paytida aloqa uzildi. Chek kassada saqlandi. «To'lash»ni yana bosing: kassa oldingi urinishni tekshiradi va ikkinchisini yaratmasdan sotuvni aloqasiz rasmiylashtiradi.");

    /// <summary>Способы оплаты, которые без сервера провести нельзя (см. таблицу у CheckoutAsync).
    /// null — способ проводится и в аварии.</summary>
    private static string? OutageUnavailablePaymentMessage(string? paymentMethod)
    {
        // 2026-10-29: «в долг» в аварии сервера больше не запрещена — оформляется без связи (проверка по кэшу клиентов, см. CompleteOfflineCheckoutAsync).
        // Если оплата уже ушла на сервер старым путём и исход неизвестен — см. DebtOutcomeUnknownText (SaveOfflineAfterServerFailureAsync).
        // 2026-11-27 (жалоба владельца, фото кассы 11:22: «Смешанная оплата недоступна, пока сервер NurCRM не отвечает» при живом сервере — касса была в «аварии»
        // после ложного срабатывания): смешанная в аварии больше не запрещена — встаёт в очередь с разбивкой (CompleteOfflineCheckoutAsync, MixedOfflineProblem).
        _ = paymentMethod;
        return null;
    }

    /// <summary>2026-11-27: смешанная оплата ушла на сервер старым путём (без ключа) и ответа нет — чек возвращён в кассу, повтор сперва сверит прошлую попытку.</summary>
    private static string MixedOutcomeUnknownText => Tr.T(
        "Связь пропала в момент смешанной оплаты. Чек сохранён в кассе, деньги пока не выдавайте сдачей и не берите повторно. Нажмите «Оплатить» ещё раз: касса сверит прошлую попытку и не создаст вторую продажу.",
        "Аралаш төлөө учурунда байланыш үзүлдү. Чек кассада сакталды, акчаны кайра албаңыз. «Төлөө» баскычын дагы бир жолу басыңыз: касса мурунку аракетти салыштырып, экинчи сатууну түзбөйт.",
        "The connection dropped during the mixed payment. The receipt is kept in the till; do not take the money again. Press “Pay” again: the till will check the previous attempt and will not create a second sale.",
        "Karışık ödeme sırasında bağlantı koptu. Fiş kasada tutuluyor; parayı tekrar almayın. «Öde»ye tekrar basın: kasa önceki denemeyi kontrol eder ve ikinci satış oluşturmaz.",
        "Aralash to'lov paytida aloqa uzildi. Chek kassada saqlandi, pulni qayta olmang. «To'lash»ni yana bosing: kassa oldingi urinishni tekshiradi va ikkinchi sotuv yaratmaydi.");

    /// <summary>2026-11-27: можно ли поставить смешанную оплату в офлайн-очередь. null — можно; иначе текст для кассира (чек остаётся в кассе).
    /// Досылка смешанной идёт ТОЛЬКО быстрым путём (pos/checkout с ключом = id записи, cash_amount/card_amount) — старый путь безналичную часть не передаёт.
    /// Поэтому: чек должен собираться в тело быстрого пути, а наличная и безналичная части — сходиться с итогом до копейки.</summary>
    internal static string? MixedOfflineProblem(PosCheckoutRequest request, string cartJson, double total)
    {
        var cash = decimal.TryParse(request.CashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var c) ? c : -1m;
        var card = decimal.TryParse(request.NonCashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var n) ? n : -1m;
        var totalDec = Math.Round((decimal)total, 2, MidpointRounding.AwayFromZero);
        var bodyOk = QuickCheckoutBody.TryBuild(cartJson, "mixed", request.CashReceived, request.NonCashReceived, request.ClientId, null,
            request.ConsultantId, request.ConsultantCommissionEnabled, request.ConsultantCommissionPercent, false, out var unsupported) != null;
        if (cash >= 0m && card > 0m && Math.Abs(cash + card - totalDec) <= 0.01m && bodyOk)
            return null;
        PosLogger.Log($"OFFLINE mixed: в очередь не ставится (нал {request.CashReceived}, безнал {request.NonCashReceived}, итог {totalDec:0.00}, тело быстрого пути: {(bodyOk ? "да" : unsupported)}).", "PAYMENT");
        return Tr.T(
            "Смешанную оплату этого чека нельзя сохранить без связи с сервером. Чек сохранён в кассе — примите оплату только наличными или только картой либо повторите, когда связь вернётся.",
            "Бул чектин аралаш төлөмүн сервер менен байланышсыз сактоого болбойт. Чек кассада сакталды — төлөмдү накталай гана же карта менен гана алыңыз же байланыш калыбына келгенде кайталаңыз.",
            "This receipt's mixed payment cannot be saved without a server connection. The receipt is kept in the till — take cash only or card only, or retry when the connection is back.",
            "Bu fişin karışık ödemesi sunucu bağlantısı olmadan kaydedilemez. Fiş kasada tutuluyor — yalnızca nakit veya yalnızca kartla ödeme alın ya da bağlantı gelince tekrar deneyin.",
            "Bu chekning aralash to'lovini server bilan aloqasiz saqlab bo'lmaydi. Chek kassada saqlandi — faqat naqd yoki faqat karta orqali oling yoki aloqa tiklanganda qayta urinib ko'ring.");
    }

    public async Task<string?> RestartSaleSessionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _shiftStateService.RefreshAsync(cancellationToken).ConfigureAwait(false);

            if (string.IsNullOrEmpty(PosApp.ActiveShiftId))
            {
                _cart.ResetForNewReceipt();
                return "Новый чек не открыт: смена не открыта. Откройте смену и нажмите «Новый чек».";
            }

            if (OfflineModeHelper.SellLocally)
            {
                LocalCartService.StartNewLocalCart(_cart);
                return null;
            }

            var serverCart = await _salesApi
                .PosSalesStartAsync(PosApp.PosCashboxId, cancellationToken)
                .ConfigureAwait(false);
            _cart.SetCart(serverCart);

            // Defensive: a freshly started sale must never inherit the previous
            // receipt's order-level discount. Some server responses for
            // "start sale" have been observed to echo it back from cashbox state.
            ReceiptSnapshotCartEditor.PatchOrderDiscount(_cart, null, null);
            return null;
        }
        catch (ApiException ex) when (OfflineModeHelper.CanOperateWithoutServer
                                      || ServerOutageMonitor.IsServerFailureStatus(ex.StatusCode))
        {
            // 2026-09-29: и при сбое сервера (5xx/429) — новый чек локально, без ошибки кассиру.
            PosLogger.Log($"Restart sale offline after API error: {ex}", "PAYMENT");
            LocalCartService.StartNewLocalCart(_cart);
            return null;
        }
        catch (HttpRequestException ex)
        {
            // 2026-09-29: обрыв связи — всегда локальный новый чек (раньше только в офлайн-входе,
            // иначе кассир видел текст сетевой ошибки вместо пустого чека).
            LocalCartService.StartNewLocalCart(_cart);
            PosLogger.Log($"Restart sale offline after network error: {ex}", "PAYMENT");
            return null;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Restart sale failed: {ex}", "PAYMENT");
            return ex.Message;
        }
    }

    /// <summary>Спрашивает у сервера, не провёлся ли ЭТОТ ЖЕ checkout, несмотря на то что клиент
    /// не дождался ответа (см. катч-блоки CheckoutAsync выше). GET /pos/sales/{id}/ (тот же
    /// эндпоинт, что уже использует диалог возврата) возвращает status: один из
    /// new/paid/debt/canceled/partially_returned — "new" держится только пока продажа не
    /// оплачена, поэтому любой другой статус однозначно значит "checkout уже применился".
    /// Короткий собственный таймаут и любая ошибка здесь — false (обычное поведение, offline-
    /// очередь как раньше): связь и так плохая, вешать кассира на вторую долгую попытку не
    /// стоит — риск "не узнали, что успело пройти" гораздо безопаснее риска задвоить продажу.</summary>
    /// <param name="serverWait">2026-09-29: окно ожидания оплаты (см. CheckoutAsync). Истекло — не
    /// спрашиваем вовсе: чек уйдёт в очередь, и досылка сверит статус корзины сама.</param>
    private async Task<bool> WasCheckoutAlreadyAppliedAsync(string? cartId, CancellationToken serverWait = default)
    {
        if (string.IsNullOrWhiteSpace(cartId) || serverWait.IsCancellationRequested)
            return false;

        // Статус корзины, а не продажи — см. CartSaleSessionHelper.GetCheckoutStateAsync: прежний
        // запрос sales/{cartId} всегда давал 404, и оплата после тайм-аута считалась непрошедшей.
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(serverWait);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        var state = await CartSaleSessionHelper.GetCheckoutStateAsync(_salesApi, cartId, cts.Token).ConfigureAwait(false);
        return state == CartSaleSessionHelper.CartCheckoutState.Paid;
    }

    /// <summary>Sale уже проведена на сервере (см. WasCheckoutAlreadyAppliedAsync) — НЕ трогаем
    /// остаток (сервер его уже списал) и НЕ ставим в офлайн-очередь (реплей создал бы новую,
    /// дублирующую продажу): просто открываем кассиру новый чек локально, т.к. в этот момент
    /// связь всё ещё под вопросом (мы здесь именно потому, что предыдущий запрос не дождались) —
    /// обычный серверный RestartSaleSessionAsync рискует так же зависнуть.</summary>
    /// <summary>2026-10-27 (аудит кассы, С-5): снимок для «оплата уже прошла на сервере» раньше брался до того, как скидка и бонусы окна
    /// оплаты легли в чек, — плашка «Продажа прошла», копия чека и сумма в LAN-журнале показывали сумму без скидки. Теперь скидка окна
    /// оплаты накладывается на снимок так же, как для офлайн-очереди (BuildOfflineFallback): сумма = сколько кассир реально взял.</summary>
    private PosCheckoutResult CompleteAlreadyAppliedCheckout(PosCheckoutRequest request, string cartJsonSnapshot, double total, string? extraInfo = null)
    {
        var applied = BuildOfflineFallback(cartJsonSnapshot, total, request.OrderDiscountBody);
        return CompleteAlreadyAppliedCheckout(applied.CartJson, applied.Total, extraInfo);
    }

    private PosCheckoutResult CompleteAlreadyAppliedCheckout(string cartJsonSnapshot, double total, string? extraInfo = null)
    {
        var appliedCartId = _cart.CartId;
        StockSyncService.ResyncCartStockFromServerInBackground(cartJsonSnapshot); // 2026-11-01 (П-5): остаток с сервера, без локального вычитания
        if (!string.IsNullOrWhiteSpace(appliedCartId))
            Lan.LanSalePublisher.Publish($"cart:{appliedCartId}", null, uploaded: true, cartJsonSnapshot, total, null);
        LocalCartService.StartNewLocalCart(_cart);
        return PosCheckoutResult.Succeeded(
            total,
            cartJsonSnapshot,
            info: JoinInfo(Tr.T("Оплата уже прошла на сервере (ответ не успел дойти вовремя) — повторно не проводим. " +
                  "Чек можно распечатать ещё раз из раздела «Продажи».",
                "Төлөм серверде мурунтан эле өткөн (жооп убагында келген жок) — кайра өткөрбөйбүз. " +
                "Чекти «Сатуулар» бөлүмүнөн кайра басып чыгарса болот.",
                "The payment already went through on the server (the response didn't arrive in time) — not charging again. " +
                "You can reprint the receipt from the “Sales” section.",
                "Ödeme sunucuda zaten gerçekleşti (yanıt zamanında gelmedi) — tekrar işlenmeyecek. " +
                "Fişi «Satışlar» bölümünden yeniden yazdırabilirsiniz.",
                "To'lov serverda allaqachon o'tgan (javob o'z vaqtida kelmadi) — qayta o'tkazilmaydi. " +
                "Chekni «Sotuvlar» bo'limidan qayta chop etish mumkin."), extraInfo));
    }

    private static string JoinInfo(string info, string? extra) => string.IsNullOrWhiteSpace(extra) ? info : info + "\n" + extra;

    /// <summary>2026-10-27 (аудит кассы, В-4): прошлая попытка оплаты «в долг» / смешанной на старом пути осталась без ответа.
    /// Корзина, которую касса отправила тогда, и «отпечаток» чека — по ним повтор решает, что делать.
    /// 2026-10-27 (ревью денег, К-1/К-2/К-3): в отпечаток добавлены жетон чека, клиент, суммы и итог окна оплаты; запись хранится на диске.</summary>
    private sealed record UnknownCheckout(
        string CartId, string Signature, IReadOnlyList<string> Lines, string? CheckToken, DateTimeOffset At, string Method, bool HadCashPart,
        string? ClientId, string? CashReceived, string? NonCashReceived, double? ExpectedTotal, bool Warned = false,
        string? QuickKey = null, string? QuickBody = null, bool InFlight = false, bool PaidConfirmed = false);

    private UnknownCheckout? _unknownCheckout;
    private bool _unknownLoaded;

    /// <summary>2026-12-25 (ответ сервера #0024a): исход прошлой попытки старым путём по этому чеку так и не узнали (<see cref="UnknownCheckoutGiveUp"/>), повтор разрешён —
    /// но только старым путём: старый путь ключ идемпотентности в продаже не хранит, и быстрый путь с новым ключом создал бы вторую продажу. Только на эту оплату.</summary>
    private bool _quickBlockedByLegacyUnknown;

    /// <summary>2026-12-17: <c>data.last_shift</c> отказа shift_closed от быстрого пути — после него касса идёт старым путём, а тот отказывает так же; данные не должны потеряться.
    /// Сбрасывается в начале каждой попытки быстрой оплаты, используется только при отказе «смена закрыта» (<see cref="FailedFor"/>).</summary>
    private LastShiftInfo? _quickShiftRefusal;

    /// <summary>Отказ сервера для кассира: текст как раньше (<see cref="PaymentErrorMessages.ForCashier"/>) + данные «смена закрыта в … / почему» (data.last_shift), если сервер их прислал.</summary>
    private PosCheckoutResult FailedFor(ApiException ex)
    {
        var text = PaymentErrorMessages.ForCashier(ex);
        var shift = ShiftRefusal.LastShiftOf(ex);
        if (shift is null && _quickShiftRefusal is not null && (ShiftRefusal.IsShiftClosedCode(ex) || ShiftRefusal.LooksLikeShiftNotOpen(text)))
            shift = _quickShiftRefusal;
        return PosCheckoutResult.Failed(text, shift);
    }

    /// <summary>Жетон чека, который сейчас оплачивается (CartJsonHelper.CheckTokenField); null — у чека жетона нет.</summary>
    private string? _checkoutToken;

    private void ClearUnknown()
    {
        _unknownCheckout = null;
        PendingUnknownCheckoutStore.Clear();
    }

    private static UnknownCheckout? UnknownFromEntry(PendingUnknownCheckoutStore.Entry? e) =>
        e == null
            ? null
            : new UnknownCheckout(e.CartId, e.Signature, e.Lines, e.CheckToken, new DateTimeOffset(DateTime.SpecifyKind(e.AtUtc, DateTimeKind.Utc)).ToLocalTime(),
                e.Method, e.HadCashPart, e.ClientId, e.CashReceived, e.NonCashReceived, e.ExpectedTotal, e.Warned, e.QuickKey, e.QuickBody,
                e.InFlight, e.PaidConfirmed);

    private static PendingUnknownCheckoutStore.Entry UnknownToEntry(UnknownCheckout u) =>
        new()
        {
            CartId = u.CartId, Signature = u.Signature, Lines = u.Lines.ToList(), CheckToken = u.CheckToken, AtUtc = u.At.UtcDateTime,
            Method = u.Method, HadCashPart = u.HadCashPart, ClientId = u.ClientId, CashReceived = u.CashReceived, NonCashReceived = u.NonCashReceived,
            ExpectedTotal = u.ExpectedTotal, Warned = u.Warned, QuickKey = u.QuickKey, QuickBody = u.QuickBody,
            InFlight = u.InFlight, PaidConfirmed = u.PaidConfirmed,
        };

    /// <summary>Сколько после неудачи сервер ещё может «дорабатывать» запрос: пока не прошло, статус «открыта» — не доказательство.
    /// 2026-10-27 (ревью денег, К-3): было 30 с, а HTTP-таймаут запроса checkout 55 с и сервер за Cloudflare отвечает до ~100 с — на 31-й секунде
    /// повтор уходил, пока первый ещё проводился (две продажи). Теперь таймаут запроса 55 с + 15 с.
    /// 2026-12-25 (ответ сервера #0024a): 70 с мало — запрос за Cloudflare живёт до ~100 с, а повтор после снятия записи шёл быстрым путём с новым ключом (вторая продажа).
    /// Срок — как у досылки очереди (<see cref="SyncService.LegacyCheckoutSettleTime"/>, 3 мин).</summary>
    internal static readonly TimeSpan UnknownCheckoutSettle = SyncService.LegacyCheckoutSettleTime;

    /// <summary>Сколько держим повтор, пока статус прошлой попытки вообще не удаётся узнать (нет связи со сверкой).</summary>
    internal static readonly TimeSpan UnknownCheckoutGiveUp = TimeSpan.FromMinutes(5);

    /// <summary>2026-10-27 (ревью денег, К-1): у чека без жетона «тот же чек» подтверждается только в течение этого срока и только при полном
    /// совпадении состава, способа оплаты, клиента и сумм; позже — «похожая продажа», решает кассир.</summary>
    internal static readonly TimeSpan UnknownCheckoutSameWindow = TimeSpan.FromMinutes(10);

    /// <summary>«Отпечаток» чека для сравнения «тот же чек»: товары, количества, цены и итог. Пусто — не удалось разобрать.</summary>
    internal static string CartSignature(string cartJson, double total)
    {
        var parts = CartLineParts(cartJson);
        return parts.Count == 0 ? "" : string.Join(";", parts) + "#" + total.ToString("0.00", CultureInfo.InvariantCulture);
    }

    /// <summary>Строки чека «товар|количество|цена», по порядку символов. Пусто — не удалось разобрать.</summary>
    internal static IReadOnlyList<string> CartLineParts(string cartJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(cartJson) ? "{}" : cartJson);
            return CartDisplayHelper.EnumerateItems(doc.RootElement)
                .Select(it => (CartDisplayHelper.TryProductId(it) is { Length: > 0 } id ? id : CartDisplayHelper.ItemName(it))
                              + "|" + CartDisplayHelper.LineQuantity(it).ToString("0.###", CultureInfo.InvariantCulture)
                              + "|" + CartDisplayHelper.UnitPrice(it).ToString("0.00", CultureInfo.InvariantCulture))
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    private static string LinePartProduct(string part)
    {
        var last = part.LastIndexOf('|');
        var prev = last > 0 ? part.LastIndexOf('|', last - 1) : -1;
        return prev > 0 ? part[..prev] : part;
    }

    private static bool SameMoneyText(string? a, string? b)
    {
        static double Parse(string? s) =>
            double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0;
        return Math.Abs(Parse(a) - Parse(b)) < 0.005;
    }

    /// <summary>null — можно продолжать обычную оплату; иначе результат, которым оплата заканчивается (повторно не проводим / подождите).
    /// Никогда не бросает: сверка — защита от дубля, а не новая причина сломать оплату.
    ///
    /// 2026-10-27 (ревью денег, К-1/К-2): раньше «тот же чек» = только состав и итог, поэтому ЧУЖОЙ чек того же состава (следующий покупатель
    /// с таким же хлебом за наличные) объявлялся «уже проведённым» и не записывался; а к восстановленному чеку, где часть позиций уже проведена,
    /// можно было добавить товар и провести ВЕСЬ чек второй раз. Теперь «тот же чек» = жетон чека + способ оплаты + клиент + суммы + состав.
    /// Любая неоднозначность — не «оплата уже прошла», а понятное сообщение кассиру (и запись в журнал); проводить повторно старые позиции нельзя.</summary>
    private async Task<PosCheckoutResult?> ResolveUnknownCheckoutAsync(
        UnknownCheckout unknown, PosCheckoutRequest request, string cartJson, double total, CancellationToken cancellationToken)
    {
        CartSaleSessionHelper.CartCheckoutState state;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            state = await CartSaleSessionHelper.GetCheckoutStateAsync(_salesApi, unknown.CartId, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"PAY: сверка прошлой оплаты не удалась: {ex.Message}", "PAYMENT");
            state = CartSaleSessionHelper.CartCheckoutState.Unknown;
        }

        var age = DateTimeOffset.Now - unknown.At;
        var sameComposition = unknown.Signature.Length > 0 && string.Equals(unknown.Signature, CartSignature(cartJson, total), StringComparison.Ordinal);
        var ageText = Math.Max(1, (int)age.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        var ageMinutes = Math.Max(1, (int)Math.Round(age.TotalMinutes)).ToString(CultureInfo.InvariantCulture);
        // Тот же ли это чек: у обоих есть жетон — сравниваем жетоны (точно); иначе null — решает состав и срок.
        bool? sameToken = !string.IsNullOrEmpty(unknown.CheckToken) && !string.IsNullOrEmpty(_checkoutToken)
            ? string.Equals(unknown.CheckToken, _checkoutToken, StringComparison.Ordinal)
            : null;
        var sameCheck = sameToken ?? (sameComposition && age <= UnknownCheckoutSameWindow);
        // 2026-12-25 (ответ сервера #0024a): неясная попытка старым путём висит на ЭТОЙ серверной корзине — держим повтор, даже если чек «другой» по жетону/составу
        // (кассир добавил товар в тот же чек без жетона): быстрый путь провёл бы старые позиции второй раз.
        var holdCart = sameCheck || (!string.IsNullOrWhiteSpace(_cart.CartId) && string.Equals(unknown.CartId, _cart.CartId, StringComparison.OrdinalIgnoreCase));
        var oldProducts = unknown.Lines.Select(LinePartProduct).ToHashSet(StringComparer.Ordinal);
        var overlap = CartLineParts(cartJson).Any(p => oldProducts.Contains(LinePartProduct(p)));
        var samePayment = string.Equals(unknown.Method, request.PaymentMethod ?? "", StringComparison.OrdinalIgnoreCase)
                          && string.Equals((unknown.ClientId ?? "").Trim(), (request.ClientId ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
                          && SameMoneyText(unknown.CashReceived, request.CashReceived)
                          && SameMoneyText(unknown.NonCashReceived, request.NonCashReceived)
                          && (unknown.ExpectedTotal is not { } was || request.ExpectedTotal is not { } now || Math.Abs(was - now) < 0.01);
        var tokenText = sameToken switch { true => "тот же", false => "другой", _ => "нет жетона" };
        switch (state)
        {
            case CartSaleSessionHelper.CartCheckoutState.Paid:
                PosLogger.Log(
                    $"PAY: прошлая попытка ({unknown.Method}, корзина {unknown.CartId}) оказалась проведённой на сервере; чек: {tokenText}, состав совпал: {sameComposition}, " +
                    $"способ/клиент/суммы совпали: {samePayment}, общие товары: {overlap}, прошло {ageText} с.",
                    "PAYMENT");
                if (sameComposition && samePayment && sameCheck)
                {
                    // Только полное совпадение (тот же чек, тот же способ, клиент и суммы): оплата уже прошла, вторую не проводим.
                    ClearUnknown();
                    return CompleteAlreadyAppliedCheckout(request, cartJson, total,
                        unknown.HadCashPart && string.Equals(unknown.Method, "debt", StringComparison.OrdinalIgnoreCase)
                            ? Tr.T("Касса не отправляла предоплату долга отдельно.",
                                "Касса карыздын алдын ала төлөмүн өзүнчө жөнөткөн жок.",
                                "The till did not send the debt prepayment separately.",
                                "Kasa borç ön ödemesini ayrıca göndermedi.",
                                "Kassa qarz oldindan to'lovini alohida yubormadi.") + " " + DebtPrepaymentTexts.CheckDebtFirst() // 2026-12-05
                            : null);
                }

                if (sameToken == true && !overlap)
                {
                    // Тот же чек, но проведённых позиций в нём уже нет (кассир убрал их и пробил другое): запись больше ничего не защищает.
                    ClearUnknown();
                    PosLogger.Log("PAY: проведённые позиции убраны из чека — оплата нового состава продолжается.", "PAYMENT");
                    return null;
                }

                if (sameToken == true)
                {
                    // К-2: тот же чек (жетон совпал), но он не совпал полностью (добавили товар, поменяли способ оплаты, клиента или сумму). Часть позиций уже
                    // проведена на сервере — провести чек целиком значит провести их второй раз. Блокируем, пока проведённые позиции в чеке.
                    PosLogger.Log(
                        $"PAY: чек со своими уже проведёнными позициями ({unknown.Method}, корзина {unknown.CartId}) повторно не проводим — кассиру показано, что делать.",
                        "WARNING");
                    var warned = unknown with { Warned = true };
                    _unknownCheckout = warned;
                    PendingUnknownCheckoutStore.Save(UnknownToEntry(warned));
                    return PosCheckoutResult.Failed(Tr.T(
                        "Прошлая попытка оплаты этого чека уже проведена на сервере (ответ тогда потерялся). Повторно НЕ проводим, чтобы не продать и не записать в долг те же товары дважды. Проверьте раздел «Продажи». Если нужны другие товары — откройте новый чек и пробейте только их.",
                        "Бул чектин мурунку төлөмү серверде өткөрүлгөн (жооп жоголгон). Бирдей товарларды эки жолу сатпаш же карызга жазбаш үчүн кайра өткөрбөйбүз. «Сатуулар» бөлүмүн текшериңиз. Башка товарлар керек болсо — жаңы чек ачып, ошолорду гана кошуңуз.",
                        "The earlier payment attempt for this receipt has already gone through on the server (its reply was lost). We do NOT record it again, so the same goods are not sold or put on credit twice. Check the “Sales” section. If you need other goods, open a new receipt and ring up only them.",
                        "Bu fişin önceki ödeme denemesi sunucuda zaten gerçekleşti (yanıtı kayboldu). Aynı ürünler iki kez satılmasın veya veresiyeye yazılmasın diye tekrar İŞLENMEYECEK. «Satışlar» bölümünü kontrol edin. Başka ürünler gerekiyorsa yeni fiş açıp yalnızca onları okutun.",
                        "Bu chekning oldingi to'lov urinishi serverda allaqachon o'tgan (javobi yo'qolgan). Bir xil mahsulotlar ikki marta sotilmasligi yoki qarzga yozilmasligi uchun qayta o'tkazilmaydi. «Sotuvlar» bo'limini tekshiring. Boshqa mahsulotlar kerak bo'lsa — yangi chek ochib, faqat ularni kiriting."));
                }

                // Другой чек (кассир ушёл дальше). Сообщение показывается один раз: запись снимается, следующее «Оплатить» проводит этот чек.
                ClearUnknown();
                if (unknown.Warned && !(sameComposition && samePayment))
                {
                    // Кассиру уже объяснили (блокировка выше) и он открыл другой чек — второй раз тем же не пугаем.
                    PosLogger.Log("PAY: проведённые позиции прошлой попытки остались в старом чеке — новый чек оплачивается.", "PAYMENT");
                    return null;
                }

                if (sameComposition && samePayment)
                {
                    // К-1: состав, способ, клиент и суммы те же, но чек другой (или давний) — это может быть и повтор той же покупки, и новый покупатель
                    // с тем же товаром. Не объявляем «оплата уже прошла» — выбор за кассиром.
                    PosLogger.Log("PAY: похожая продажа уже проведена на сервере, но чек другой — кассиру показан выбор, оплата этого чека не проводилась.", "WARNING");
                    return PosCheckoutResult.Failed(Tr.T(
                        $"Похожая продажа (тот же состав, способ оплаты и клиент) уже проведена на сервере {ageMinutes} мин назад — ответ тогда потерялся. Проверьте раздел «Продажи». Если это та же покупка — оплачивать повторно НЕ нужно. Если это новая покупка другого человека — нажмите «Оплатить» ещё раз: этот чек пока не проведён.",
                        $"Окшош сатуу (бирдей курам, төлөм ыкмасы жана кардар) серверде {ageMinutes} мүн мурун өткөрүлгөн — жооп жоголгон. «Сатуулар» бөлүмүн текшериңиз. Бул ошол эле сатып алуу болсо — кайра төлөөнүн кереги жок. Бул башка адамдын жаңы сатып алуусу болсо — «Төлөө» баскычын дагы бир жолу басыңыз: бул чек азырынча өткөрүлгөн жок.",
                        $"A similar sale (same goods, payment method and client) already went through on the server {ageMinutes} min ago — its reply was lost. Check the “Sales” section. If it is the same purchase, do NOT pay again. If this is a new purchase by another person, click “Pay” again: this receipt has not been recorded yet.",
                        $"Benzer bir satış (aynı ürünler, ödeme yöntemi ve müşteri) sunucuda {ageMinutes} dk önce gerçekleşti — yanıtı kayboldu. «Satışlar» bölümünü kontrol edin. Aynı alışverişse tekrar ödeme almayın. Başka birinin yeni alışverişiyse «Öde» düğmesine tekrar tıklayın: bu fiş henüz kaydedilmedi.",
                        $"O'xshash sotuv (bir xil tarkib, to'lov usuli va mijoz) serverda {ageMinutes} daqiqa oldin o'tgan — javobi yo'qolgan. «Sotuvlar» bo'limini tekshiring. Agar bu o'sha xarid bo'lsa — qayta to'lash KERAK EMAS. Agar bu boshqa odamning yangi xaridi bo'lsa — «To'lash» tugmasini yana bosing: bu chek hali o'tkazilmagan."));
                }

                return PosCheckoutResult.Failed(Tr.T(
                    "Прошлая попытка оплаты на старом чеке уже проведена на сервере (ответ тогда потерялся). Проверьте раздел «Продажи». Этот чек не проведён — если он нужен, нажмите «Оплатить» ещё раз.",
                    "Мурунку чектин төлөмү серверде өткөрүлгөн (жооп жоголгон). «Сатуулар» бөлүмүн текшериңиз. Бул чек өткөрүлгөн жок — керек болсо «Төлөө» баскычын дагы бир жолу басыңыз.",
                    "The earlier payment attempt on the previous receipt already went through on the server (its reply was lost). Check the “Sales” section. This receipt was not recorded — if you need it, click “Pay” again.",
                    "Önceki fişteki ödeme denemesi sunucuda zaten gerçekleşti (yanıtı kayboldu). «Satışlar» bölümünü kontrol edin. Bu fiş kaydedilmedi — gerekirse «Öde» düğmesine tekrar tıklayın.",
                    "Oldingi chekdagi to'lov urinishi serverda allaqachon o'tgan (javobi yo'qolgan). «Sotuvlar» bo'limini tekshiring. Bu chek o'tkazilmadi — kerak bo'lsa «To'lash» tugmasini yana bosing."));

            case CartSaleSessionHelper.CartCheckoutState.Open or CartSaleSessionHelper.CartCheckoutState.Missing:
                // Держим повтор только для ТОГО ЖЕ чека: другой чек (кассир ушёл дальше) не должен ждать из-за старой неясности.
                if (holdCart && age < UnknownCheckoutSettle)
                {
                    PosLogger.Log($"PAY: прошлая попытка ({unknown.Method}, корзина {unknown.CartId}) {ageText} с назад, статус {state} — ждём, повтор не пускаем.", "PAYMENT");
                    return PosCheckoutResult.Failed(Tr.T(
                        $"Прошлая попытка оплаты этого чека ещё проверяется (прошло {ageText} с). Подождите немного и нажмите «Оплатить» снова — так чек не будет проведён дважды.",
                        $"Бул чектин мурунку төлөм аракети дагы текшерилүүдө ({ageText} с өттү). Бир аз күтүп, «Төлөө» баскычын кайра басыңыз — чек эки жолу өткөрүлбөйт.",
                        $"The earlier payment attempt for this receipt is still being checked ({ageText} s ago). Wait a little and click “Pay” again — the receipt will not be recorded twice.",
                        $"Bu fişin önceki ödeme denemesi hâlâ kontrol ediliyor ({ageText} sn önce). Biraz bekleyip «Öde» düğmesine tekrar tıklayın — fiş iki kez kaydedilmez.",
                        $"Bu chekning oldingi to'lov urinishi hali tekshirilmoqda ({ageText} s oldin). Biroz kutib «To'lash» tugmasini yana bosing — chek ikki marta o'tkazilmaydi."));
                }

                if (!holdCart && age < UnknownCheckoutSettle)
                {
                    // Другой чек: не ждёт, а запись остаётся — если прошлая попытка ещё дойдёт, следующая оплата скажет кассиру.
                    PosLogger.Log($"PAY: прошлая попытка ({unknown.Method}, корзина {unknown.CartId}) ещё может дойти ({ageText} с), но чек другой — оплата продолжается, запись оставлена.", "PAYMENT");
                    return null;
                }

                ClearUnknown();
                PosLogger.Log($"PAY: прошлая попытка ({unknown.Method}, корзина {unknown.CartId}) не проведена (статус {state}, {ageText} с) — оплата продолжается.", "PAYMENT");
                return null;

            default:
                if (holdCart && age < UnknownCheckoutGiveUp)
                {
                    PosLogger.Log($"PAY: статус прошлой попытки ({unknown.Method}, корзина {unknown.CartId}) узнать не удалось ({ageText} с) — повтор не пускаем.", "PAYMENT");
                    return PosCheckoutResult.Failed(Tr.T(
                        "Не удалось проверить, прошла ли прошлая оплата этого чека. Проверьте связь и раздел «Продажи», затем повторите — иначе возможна двойная продажа.",
                        "Бул чектин мурунку төлөмү өткөнүн текшерүү мүмкүн болбоду. Байланышты жана «Сатуулар» бөлүмүн текшерип, кайталаңыз — болбосо эки жолу сатылышы мүмкүн.",
                        "Could not check whether the earlier payment of this receipt went through. Check the connection and the “Sales” section, then retry — otherwise the sale may be recorded twice.",
                        "Bu fişin önceki ödemesinin gerçekleşip gerçekleşmediği kontrol edilemedi. Bağlantıyı ve «Satışlar» bölümünü kontrol edip tekrarlayın — aksi halde çift satış olabilir.",
                        "Bu chekning oldingi to'lovi o'tgan-o'tmaganini tekshirib bo'lmadi. Aloqani va «Sotuvlar» bo'limini tekshirib, takrorlang — aks holda ikki marta sotilishi mumkin."));
                }

                if (!holdCart && age < UnknownCheckoutGiveUp)
                {
                    PosLogger.Log($"PAY: статус прошлой попытки ({unknown.Method}, корзина {unknown.CartId}) узнать не удалось ({ageText} с), чек другой — оплата продолжается, запись оставлена.", "PAYMENT");
                    return null;
                }

                ClearUnknown();
                if (holdCart)
                {
                    // 2026-12-25 (ответ сервера #0024a): после неясного исхода старого пути повтор — только старым путём. Быстрый путь в этой оплате не идёт,
                    // а если и старый путь не дождётся сервера, запись очереди несёт прежнюю корзину: досылка сначала сверит её статус (оплачена → повтора нет).
                    _quickBlockedByLegacyUnknown = true;
                    _legacyCheckoutPostedCartId = unknown.CartId;
                }
                PosLogger.Log($"PAY: статус прошлой попытки ({unknown.Method}, корзина {unknown.CartId}) не удалось узнать за {ageText} с — повтор разрешён{(holdCart ? " только старым путём" : "")}, возможен дубль.", "WARNING");
                return null;
        }
    }

    /// <summary>Узнаёт именно ту ошибку сервера ("cashbox_id: Касса не найдена или не
    /// принадлежит этому филиалу"), а не любую ApiException — иначе, например, обычное "нет
    /// связи" тоже пыталось бы переподобрать кассу без нужды.</summary>
    private static bool IsCashboxRejectedError(string? message) =>
        !string.IsNullOrEmpty(message)
        && message.Contains("cashbox", StringComparison.OrdinalIgnoreCase)
        && (message.Contains("не найдена", StringComparison.OrdinalIgnoreCase)
            || message.Contains("не принадлежит", StringComparison.OrdinalIgnoreCase));

    /// <summary>Заново запрашивает список касс и выбирает первую доступную, отличную от той,
    /// что сервер только что отверг — сам список не фильтруется по филиалу (см. комментарий
    /// в catch(ApiException) выше), поэтому единственный надёжный сигнал "эта касса не
    /// подходит" — реальный отказ сервера, а не клиентская сверка списком.
    ///
    /// Возвращает false, когда кандидатов не осталось (все кассы компании уже отвергнуты за
    /// эту сессию) — 2026-09-14, живой баг: "каждый раз при продаже такое выходит!" — раньше
    /// в этом случае PosCashboxId просто оставался как есть (последней ОТВЕРГНУТОЙ кассой),
    /// следующая продажа отправляла ЕЁ ЖЕ, сервер отвергал её снова, и кассир видел одно и то
    /// же "переназначено, нажмите ещё раз" бесконечно. Возврат false даёт вызывающему коду
    /// показать другое, честное сообщение вместо повторения того же самого.</summary>
    private async Task<bool> TryReassignCashboxAsync(CancellationToken cancellationToken)
    {
        try
        {
            var rejectedId = PosApp.PosCashboxId;
            if (!string.IsNullOrWhiteSpace(rejectedId))
                PosApp.RejectedCashboxIds.Add(rejectedId);

            var rawList = await _shiftApi.ConstructionCashboxesListAsync(cancellationToken).ConfigureAwait(false);
            var candidates = CartDisplayHelper.ListCashboxes(rawList)
                .Where(c => !PosApp.RejectedCashboxIds.Contains(c.Id))
                .ToList();

            var next = candidates.FirstOrDefault(c => c.IsActive);
            if (next.Id == null)
                next = candidates.FirstOrDefault();

            if (next.Id == null)
            {
                PosLogger.Log("Cashbox reassignment: no alternative (unrejected) cashbox found in list.", "PAYMENT");
                return false;
            }

            PosApp.PosCashboxId = next.Id;
            PosApp.PosCashboxDisplayName = next.DisplayName;
            PosLogger.Log($"Cashbox reassigned after server rejection: {rejectedId} -> {next.Id}", "PAYMENT");
            return true;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Cashbox reassignment failed: {ex}", "PAYMENT");
            return false;
        }
    }

    /// <summary>2026-10-29: проверка «в долг» без связи. null — можно ставить в очередь; иначе готовый отказ (или просьба подтвердить).</summary>
    private PosCheckoutResult? CheckOfflineDebt(PosCheckoutRequest request, double total, out decimal debtAmount, out OfflineDebtVerdict? verdict)
    {
        verdict = null;
        debtAmount = 0m;
        if (_autonomous.IsCurrentSessionAutonomous)
            return PosCheckoutResult.Failed(Tr.T("В автономном режиме нет клиентов — «в долг» недоступна.", "Автономдук режимде кардарлар жок — «карызга» жеткиликсиз.",
                "There are no clients in autonomous mode — “on credit” is unavailable.", "Otonom modda müşteri yok — «veresiye» kullanılamaz.", "Avtonom rejimda mijozlar yo'q — «qarzga» mavjud emas."));
        if (string.IsNullOrWhiteSpace(request.ClientId))
            return PosCheckoutResult.Failed(Tr.T("Для продажи «в долг» выберите клиента.", "«Карызга» сатуу үчүн кардарды тандаңыз.", "Choose a client for a credit sale.",
                "Veresiye satış için müşteri seçin.", "«Qarzga» sotuv uchun mijozni tanlang."));
        // 2026-12-01: безналичная предоплата долга без связи теперь ставится в очередь (как смешанная оплата 27.11): безнал хранится в записи (NonCashReceived),
        // досылка быстрым путём с cash_amount/card_amount; раньше здесь был отказ «безналичную предоплату долга без связи принять нельзя».
        decimal.TryParse(request.CashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var prepaid);
        var totalDec = Math.Round((decimal)total, 2, MidpointRounding.AwayFromZero);
        debtAmount = Math.Max(0m, totalDec - Math.Min(Math.Max(0m, prepaid), totalDec));
        if (debtAmount <= 0.004m)
            return PosCheckoutResult.Failed(Tr.T("Вся сумма уплачена сразу — оформите чек как обычную оплату (наличными/картой), а не «в долг».",
                "Бардык сумма дароо төлөндү — чекти «карызга» эмес, кадимки төлөм (накталай/карта) катары жасаңыз.",
                "The whole amount is paid at once — make the receipt a normal payment (cash/card), not “on credit”.",
                "Tutarın tamamı hemen ödendi — fişi «veresiye» değil, normal ödeme (nakit/kart) olarak yapın.",
                "Butun summa darhol to'langan — chekni «qarzga» emas, oddiy to'lov (naqd/karta) sifatida rasmiylashtiring."));

        var rec = OfflineClientCache.Get(request.ClientId);
        decimal? known = rec is null ? null : OfflineClientCache.KnownDebt(rec, includeRejectedSales: true);
        verdict = OfflineDebtRules.CheckSale(rec, debtAmount, known, (decimal)UserPreferences.Instance.OfflineDebtMaxPerClient, request.OfflineDebtConfirmed, DateTimeOffset.Now);
        PosLogger.Log($"OFFLINE debt: проверка клиента {request.ClientId}: {verdict.Kind}, в долг {debtAmount:0.00}, известный долг {(known is { } k ? k.ToString("0.00", CultureInfo.InvariantCulture) : "—")}, {verdict.DataNote}.", "PAYMENT");
        return verdict.Kind switch
        {
            OfflineDebtVerdictKind.Block => PosCheckoutResult.Failed(verdict.Message),
            OfflineDebtVerdictKind.NeedConfirm => PosCheckoutResult.OfflineDebtNeedsConfirm(verdict.Message),
            _ => null,
        };
    }

    /// <summary>2026-12-25 (аудит кассы №16, п. 2, 3, 5): запись «продано в минус без PIN» в «Некорректные чеки» — владелец видит, кто, когда и чего не хватало по остатку кассы.
    /// Сбой записи — только журнал программы (продажа уже записана в очередь).</summary>
    internal static void NoteSoldWithoutPin(string entryId, IReadOnlyList<string> shortage, double total, string cartJson, string? reason)
    {
        var list = string.Join(", ", shortage);
        var known = ServerStock.NegativeSalePinKnownOn;
        PosLogger.Log($"PAY: чек {entryId} кассира ушёл в очередь без проверки сервера при нехватке ({list}); " +
                      (known ? "магазин требует PIN на продажу в минус" : "настройки склада ещё не прочитаны (PIN мог требоваться)") + " — запись в «Некорректные чеки».", "WARNING");
        try
        {
            IrregularReceiptsStore.Append(new IrregularReceiptEntry
            {
                Tag = IrregularReceiptEntry.SoldWithoutPin,
                CashierName = !string.IsNullOrWhiteSpace(PosApp.CurrentUserDisplayName) ? PosApp.CurrentUserDisplayName : PosApp.CurrentUserId,
                Note = $"Продано в минус без PIN владельца: чек ушёл в очередь без связи с сервером ({(string.IsNullOrWhiteSpace(reason) ? "нет связи" : reason)})"
                       + (known ? "" : ", настройки склада ещё не были прочитаны") + $"; по остатку кассы не хватает: {list}; чек {entryId}",
                Total = total,
                CartJson = string.IsNullOrWhiteSpace(cartJson) ? "{}" : cartJson,
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"PAY: запись «продано без PIN» в «Некорректные чеки» не удалась: {ex.Message}", "WARNING");
        }
    }

    private async Task<PosCheckoutResult> CompleteOfflineCheckoutAsync(
        PosCheckoutRequest request,
        string cartJsonSnapshot,
        double total,
        string? reason = null,
        string? entryId = null,
        bool quickAttempted = false,
        string? submittedCartId = null,
        bool background = false)
    {
        // Проверка стоит здесь, в единственной точке постановки чека в очередь, а не только на
        // ветке «мы заранее знаем, что офлайн». В очередь чек попадает ещё двумя путями — из
        // catch(HttpRequestException) и catch(TaskCanceledException), — и там этой проверки не
        // было: долг и смешанная оплата проскакивали в очередь, а повтор не умеет ни привязать
        // клиента к долгу, ни передать безналичную часть (её просто негде хранить), поэтому
        // смешанный чек 3000 нал + 7000 карта выгрузился бы как 3000.
        if (OfflineModeHelper.IsServerOutage && OutageUnavailablePaymentMessage(request.PaymentMethod) is { } outageMessage)
            return PosCheckoutResult.Failed(outageMessage);

        // 2026-10-29: «в долг» без связи (владелец разрешил). Клиент и лимит — по кэшу клиентов кассы; сервер проверит чек при отправке.
        OfflineDebtVerdict? debtVerdict = null;
        var debtAmount = 0m;
        var isDebt = string.Equals(request.PaymentMethod, "debt", StringComparison.OrdinalIgnoreCase);
        if (isDebt)
        {
            var gate = CheckOfflineDebt(request, total, out debtAmount, out debtVerdict);
            if (gate != null)
            {
                RestoreCartAfterFailedCheckout(cartJsonSnapshot);
                return gate;
            }
        }

        // 2026-11-27 (жалоба владельца «смешанная оплата не работает, сервер не отвечает»): смешанная без связи встаёт в очередь — безналичная часть
        // хранится в записи (NonCashReceived), досылка только быстрым путём (QuickCheckoutAttempted) с cash_amount/card_amount. Раньше здесь был отказ:
        // очередь не хранила безналичную часть, и смешанный чек 3000 нал + 7000 карта выгрузился бы как 3000.
        var isMixed = IsMixedPayment(request.PaymentMethod);
        if (isMixed && MixedOfflineProblem(request, cartJsonSnapshot, total) is { } mixedProblem)
        {
            RestoreCartAfterFailedCheckout(cartJsonSnapshot);
            return PosCheckoutResult.Failed(mixedProblem);
        }

        // 2026-11-06: В2 А5-07 — часы устройства раньше даты сборки программы и поправки по серверу нет: время продажи было бы неверным (сервер: «старше 7 суток»).
        if (ServerClock.OfflineSaleBlockedByDeviceDate(out var wrongDateText))
        {
            RestoreCartAfterFailedCheckout(cartJsonSnapshot);
            return PosCheckoutResult.Failed(wrongDateText);
        }

        // 2026-12-25 (аудит кассы №16, п. 2, 3, 5): магазин требует PIN на продажу кассиром в минус (или настройки ещё не прочитаны), а чек уходит в очередь мимо проверки сервера
        // (нет связи, срок ответа, 429, авария, автономно) — досылка с offline: true пройдёт без PIN. Нехватка по остатку кассы считается ДО записи (запись уменьшает остаток),
        // после записи — строка в «Некорректные чеки» для владельца. Продажа не останавливается. Фон сюда с нехваткой не попадает (BackgroundBlocker), настройки нет — пусто.
        IReadOnlyList<string> soldWithoutPin = background ? [] : NegativeStockPolicy.ShortageSoldWithoutPin(cartJsonSnapshot, request.AllowNegativeStock);

        var isAutonomous = _autonomous.IsCurrentSessionAutonomous;
        var entry = new OfflineSaleEntry
        {
            ClockSkewAtSaleSeconds = ServerClock.Skew.TotalSeconds, // 2026-11-05 (ревью волн 0–3, п. 4): поправка часов запоминается в момент продажи
            PaymentMethod = request.PaymentMethod ?? "",
            CashReceived = request.CashReceived,
            CartJson = cartJsonSnapshot,
            CartId = _cart.CartId,
            ShiftId = PosApp.ActiveShiftId,
            BranchId = PosApp.AuthApi.ActiveBranchId,
            CashboxId = PosApp.PosCashboxId,
            IsAutonomous = isAutonomous,
            ConsultantId = request.ConsultantId,
            ConsultantCommissionEnabled = request.ConsultantCommissionEnabled,
            ConsultantCommissionPercent = request.ConsultantCommissionPercent,
            // 2026-10-27 (аудит кассы, Н-6): клиент окна оплаты едет с чеком в очередь и на сервер при досылке.
            ClientId = request.ClientId,
            // 2026-12-05 (ТЗ «оплата на плохой связи», «проверить отдельно»): объект прораба и подтверждённое «сверх лимита» — в запись очереди, досылка шлёт их тем же ключом.
            ClientObjectId = request.ClientObjectId,
            OverrideCreditLimit = request.OverrideCreditLimit,
            AllowNegativeStock = request.AllowNegativeStock, // 2026-12-23: неясный исход повтора «по PIN владельца» — досылка тем же телом
            QuickCheckoutAttempted = quickAttempted,
            BackgroundSend = background, // 2026-12-03: оплата моментальная — «Отправляется…», а не «офлайн»
        };
        if (isDebt)
        {
            // 2026-10-29: «в долг» без связи — только быстрым способом отправки (с ключом идемпотентности = id записи; старый путь не умеет клиента и график долга).
            // Метка QuickCheckoutAttempted включает этот способ независимо от настройки; отказ сервера по существу не уходит в обход.
            var rec = OfflineClientCache.Get(request.ClientId);
            entry.OfflineDebt = true;
            entry.QuickCheckoutAttempted = true;
            entry.DebtAmount = debtAmount;
            entry.DebtClientName = request.ClientNameForReceipt ?? rec?.Name;
            entry.DebtClientPhone = request.ClientPhoneForReceipt ?? rec?.Phone;
            entry.ClientDataAt = rec?.DebtAt ?? rec?.UpdatedAt;
            entry.DebtConfirmedByCashier = request.OfflineDebtConfirmed;
            // 2026-12-01: безналичная часть предоплаты долга — в записи очереди (досылка card_amount, остаток смены, возврат)
            if (decimal.TryParse(request.NonCashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var debtNonCash) && debtNonCash > 0.005m)
                entry.NonCashReceived = request.NonCashReceived;
            if (request.DebtSchedule is { } plan)
                entry.DebtScheduleJson = JsonSerializer.Serialize(plan);
        }
        if (isMixed)
        {
            // 2026-11-27: безналичная часть смешанной — в записи; досылка только быстрым путём (ключ = id записи), старым путём не уходит (SyncService).
            entry.NonCashReceived = request.NonCashReceived;
            entry.QuickCheckoutAttempted = true;
        }
        // 2026-09-28, BE-11: после неудачной быстрой оплаты id записи = её Idempotency-Key, и
        // досылка идёт тем же ключом: если первый запрос всё-таки дошёл, сервер вернёт ту же продажу.
        if (!string.IsNullOrWhiteSpace(entryId))
            entry.Id = entryId;

        // 2026-09-29: старый путь уже отправил checkout этой корзины и не дождался ответа (5xx,
        // таймаут, обрыв). Запись несёт корзину и отметку отправки: досылка (SyncService.
        // ReplayOfflineSaleAsync) сначала спросит сервер о статусе корзины — оплачена → повтора
        // нет. Без этого досылка шла бы одним запросом с новым ключом и создала бы вторую продажу.
        if (!string.IsNullOrWhiteSpace(submittedCartId))
        {
            entry.SyncCartId = submittedCartId;
            entry.CheckoutSubmittedAt = DateTimeOffset.Now;
        }

        // 2026-10-29 (аварийный аудит кассы, п. 9): база занята/диск полон — запись чека не удалась. Эта точка вызывается и из catch
        // «аварийных» веток, где исключение уходило мимо RestoreCartAfterFailedCheckout и корзина могла пропасть. Теперь корзина
        // возвращается, а кассир видит понятный текст («деньги не принимайте») вместо «SQLite Error 5».
        try
        {
            OfflinePendingSalesStore.Append(entry);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PaymentErrorMessages.Log("Offline queue append failed", ex);
            RestoreCartAfterFailedCheckout(cartJsonSnapshot);
            return PosCheckoutResult.Failed(PaymentErrorMessages.ForCashier(ex));
        }
        ApplyOfflineStockDecrement(cartJsonSnapshot);
        if (soldWithoutPin.Count > 0)
            NoteSoldWithoutPin(entry.Id, soldWithoutPin, total, cartJsonSnapshot, reason); // 2026-12-25 (аудит кассы №16, п. 2, 3, 5)
        SerialJournal.RecordSale(entry.Id, null, DateTime.Now, cartJsonSnapshot); // 2026-11-12 (ЭЛ2, «Электроника»): серийники офлайн-чека в журнал кассы
        if (isDebt)
            PosLogger.Log($"OFFLINE debt: чек {entry.Id} «в долг» без связи: клиент {entry.ClientId} ({entry.DebtClientName}), в долг {debtAmount:0.00} из {total:0.00}, " +
                          $"{debtVerdict?.DataNote}, подтверждение кассира: {(request.OfflineDebtConfirmed ? "да" : "нет")}, ключ {entry.Id}.", "PAYMENT");
        // Соседние кассы и программа владельца узнают о чеке по локальной сети, пока он в очереди.
        if (!isAutonomous)
            Lan.LanSalePublisher.Publish(entry.Id, null, uploaded: false, cartJsonSnapshot, total, request.PaymentMethod);

        // Ящик открывается и в офлайне тоже: наличные кассир берёт независимо от того, дошла ли
        // продажа до сервера. Не завязано на PrintReceipt — ящик нужен и когда чек не печатают.
        // 2026-10-11: сам импульс — ниже, после печати чека (см. TryOpenCashDrawerAfterSale с printTask).

        // The completed receipt must disappear before the cashier can start
        // another operation; a delayed background reset could erase new items.
        LocalCartService.StartNewLocalCart(_cart);

        // 2026-10-04, отчёт о производительности (п. 9): как и при оплате онлайн — печать в фоне после
        // сброса чека; «чек не напечатан» кассир увидит по результату печати (ReceiptPrintTask).
        // 2026-10-11, владелец: «кассовый ящик открывает один раз и больше не открывает». Импульс уходил в фоне одновременно
        // с печатью чека на тот же принтер — посреди печати многие термопринтеры команду ящика пропускают. Теперь — через очередь принтера (PrinterGate).
        // 2026-12-03: ящик — сразу после записи чека, до печати (как в онлайн-ветке выше).
        ReceiptPrintService.TryOpenCashDrawerAfterSale(request.PaymentMethod, request.CashReceived);
        var printTask = request.PrintReceipt
            ? PrintReceiptInBackground(
                WithDebtDueForReceipt(WithConsultantForReceipt(cartJsonSnapshot, request), request),
                ReceiptPaymentMethodKey(request),
                request.CashReceived,
                offlineNote: background ? null : isAutonomous ? "АВТОНОМНЫЙ РЕЖИМ" : "ОФФЛАЙН (ожидает выгрузку)") // 2026-12-03: фоновая отправка — обычный чек без «офлайн» (номера и QR ещё нет)
            : null;

        // 2026-12-03: отправка начинается сразу (без 5 с ожидания очереди), повторы с паузами — SyncService.SendInBackground.
        if (background)
            SyncService.Current?.SendInBackground(entry.Id);

        // 2026-09-10: автономная продажа никуда не "выгружается" (нет сервера/аккаунта, на
        // который выгружать) — "В очереди: N" тут вводит в заблуждение, как будто чек чего-то
        // ждёт. Обычный офлайн-режим (временная потеря связи с NurCRM) ниже не тронут.
        var pending = isAutonomous ? 0 : OfflinePendingSalesStore.PendingCount;
        var info = isAutonomous
            ? Tr.T("Оплата сохранена (автономный режим).", "Төлөм сакталды (автономдук режим).",
                "Payment saved (offline mode).", "Ödeme kaydedildi (çevrimdışı mod).", "To'lov saqlandi (oflayn rejim).")
            // 2026-09-29: авария сервера — кассиру не причина сбоя, а что будет с чеком.
            : OfflineModeHelper.IsServerOutage && !OfflineModeHelper.UseLocalOperations
                ? Tr.T($"Чек сохранён, отправится автоматически. В очереди: {pending}.",
                    $"Чек сакталды, автоматтык түрдө жөнөтүлөт. Кезекте: {pending}.",
                    $"Receipt saved, it will be sent automatically. Queued: {pending}.",
                    $"Fiş kaydedildi, otomatik olarak gönderilecek. Sırada: {pending}.",
                    $"Chek saqlandi, avtomatik ravishda yuboriladi. Navbatda: {pending}.")
            : reason != null
                ? Tr.T($"Оплата сохранена локально ({reason}). В очереди: {pending}.",
                    $"Төлөм ушул кассада сакталды ({reason}). Кезекте: {pending}.",
                    $"Payment saved locally ({reason}). Queued: {pending}.",
                    $"Ödeme yerel olarak kaydedildi ({reason}). Sırada: {pending}.",
                    $"To'lov shu kompyuterda saqlandi ({reason}). Navbatda: {pending}.")
                : Tr.T($"Оплата сохранена локально. В очереди: {pending}.",
                    $"Төлөм ушул кассада сакталды. Кезекте: {pending}.",
                    $"Payment saved locally. Queued: {pending}.",
                    $"Ödeme yerel olarak kaydedildi. Sırada: {pending}.",
                    $"To'lov shu kompyuterda saqlandi. Navbatda: {pending}.");

        // 2026-10-29: «в долг» без связи — кассиру прямо: оформлено, ждёт отправки, на каких данных клиента.
        if (isDebt && !isAutonomous)
            info = Tr.T($"Продажа «в долг» оформлена без связи ({debtVerdict?.DataNote}) и ждёт отправки. Долг клиента на сервере появится после отправки. В очереди: {pending}.",
                $"«Карызга» сатуу байланышсыз жасалды ({debtVerdict?.DataNote}) жана жөнөтүүнү күтөт. Кардардын карызы серверде жөнөтүүдөн кийин пайда болот. Кезекте: {pending}.",
                $"The credit sale was made without a connection ({debtVerdict?.DataNote}) and is waiting to be sent. The client's debt appears on the server after sending. Queued: {pending}.",
                $"Veresiye satış bağlantısız yapıldı ({debtVerdict?.DataNote}) ve gönderilmeyi bekliyor. Müşterinin borcu gönderimden sonra sunucuda görünür. Sırada: {pending}.",
                $"«Qarzga» sotuv aloqasiz rasmiylashtirildi ({debtVerdict?.DataNote}) va yuborilishini kutmoqda. Mijoz qarzi yuborilgandan keyin serverda paydo bo'ladi. Navbatda: {pending}.");

        // 2026-12-03: фоновая отправка — кассиру нейтрально (не «сохранено локально»/«без связи»): чек оформлен, уходит на сервер сам.
        if (background)
            info = Tr.T("Оплата выполнена. Чек отправляется на сервер.", "Төлөм аткарылды. Чек серверге жөнөтүлүүдө.", "Payment completed. The receipt is being sent to the server.",
                "Ödeme tamamlandı. Fiş sunucuya gönderiliyor.", "To'lov amalga oshirildi. Chek serverga yuborilmoqda.");

        // 2026-10-04: «чек не напечатан» добавляет к этому сообщению BasketPanelViewModel, когда фоновая
        // печать закончится неудачей (ReceiptPrintTask) — раньше здесь, после ожидания принтера.
        var saved = PosCheckoutResult.OfflineSaved(
            total,
            cartJsonSnapshot,
            info,
            request.PrintReceipt,
            receiptPrinted: false,
            receiptPrintTask: printTask,
            queueEntryId: isAutonomous ? null : entry.Id); // 2026-12-03: к чеку очереди касса привязывает скидку/баллы/историю (QueuedSaleRef)
        if (!background)
            return saved;
        return new PosCheckoutResult
        {
            IsSuccess = true, SavedOffline = true, SentInBackground = true, QueueEntryId = entry.Id, TotalAmount = saved.TotalAmount, CartJsonSnapshot = saved.CartJsonSnapshot,
            InfoMessage = saved.InfoMessage, ReceiptPrintAttempted = saved.ReceiptPrintAttempted, ReceiptPrintTask = saved.ReceiptPrintTask,
        };
    }

    /// <summary>2026-12-23 (аудит №5 кассы, п. 3, Б-1): отказ старого пути по остатку → результат для окна кассы; null — это не отказ по остатку.
    /// Нехватка + запрет просрочки/резерва — список без PIN; нехватка — признак InsufficientStock (PIN / автоповтор быстрым путём); нехватка, когда минус уже подтверждён, — что убрать.</summary>
    /// <param name="quickRetryPossible">2026-12-23 (аудит №6, Н-1): уйдёт ли повтор с флагом быстрым путём; false — PIN не предлагаем, сразу «что убрать». null — считаем, что уйдёт.</param>
    internal static PosCheckoutResult? LegacyStockRefusal(Exception ex, bool allowNegativeStock, Func<bool>? quickRetryPossible = null)
    {
        if (ServerErrorCodes.IsMixedStockRefusal(ex))
            return PosCheckoutResult.Failed(ServerErrorCodes.MixedStockRefusalText(ex));
        if (!ServerErrorCodes.Is(ex, ServerErrorCodes.InsufficientStock))
            return null;
        var retryOk = allowNegativeStock || quickRetryPossible is null || quickRetryPossible();
        PosLogger.Log($"PAY: старый путь — сервер отказал insufficient_stock (в минус уже подтверждено: {allowNegativeStock}; повтор быстрым путём возможен: {retryOk}).", "PAYMENT");
        return allowNegativeStock || !retryOk
            ? PosCheckoutResult.Failed(ServerErrorCodes.NegativeStockNotOnLegacyPathText())
            : PosCheckoutResult.InsufficientStockFailure(ServerErrorCodes.InsufficientStockText(ex, settingsHint: false) ?? PaymentErrorMessages.ForCashier(ex),
                ServerErrorCodes.InsufficientStockJournal(ex));
    }

    private async Task<PosCheckoutResult> CompleteOnlineCheckoutAsync(
        PosCheckoutRequest request,
        string cartJsonSnapshot,
        double total,
        CancellationToken cancellationToken,
        CancellationToken callerToken)
    {
        // cancellationToken — с окном ожидания ответа сервера (см. CheckoutAsync), callerToken —
        // без него: после ответа сервера продажа уже проведена, и её завершение (номер, печать)
        // не должно уводить её в очередь.
        var cartId = _cart.CartId;
        if (string.IsNullOrWhiteSpace(cartId))
            return PosCheckoutResult.Failed(Tr.T("Корзина не привязана к серверу. Начните продажу заново.",
                "Себет серверге байланган эмес. Сатууну кайрадан баштаңыз.",
                "The cart isn't linked to the server. Start the sale again.",
                "Sepet sunucuya bağlı değil. Satışı yeniden başlatın.",
                "Savat serverga bog'lanmagan. Sotuvni qaytadan boshlang."));

        var body = BuildCheckoutRequestBody(
            request.PaymentMethod, request.CashReceived, request.PrintReceipt, request.ClientId, request.NonCashReceived);
        AddConsultant(body, request.ConsultantId, request.ConsultantCommissionEnabled, request.ConsultantCommissionPercent);
        var checkoutIds = CartDisplayHelper.CollectCheckoutTargetIds(_cart.Root, cartId);

        PosLogger.Log(
            $"Checkout API: ids=[{string.Join(", ", checkoutIds)}], method={body.GetValueOrDefault("payment_method")}, " +
            $"cash={body.GetValueOrDefault("cash_received")}, transfer={body.GetValueOrDefault("transfer_received")}, " +
            $"shift={body.GetValueOrDefault("shift_id")}, " +
            $"cashbox={body.GetValueOrDefault("cashbox_id")}, client={body.GetValueOrDefault("client_id")}, " +
            $"consultant={body.GetValueOrDefault("consultant_id")} {body.GetValueOrDefault("consultant_commission_percent")}",
            "PAYMENT");

        JsonElement checkoutResponse;
        try
        {
            MarkLegacyInFlight(request, cartId); // 2026-10-30: идентификатор попытки — на диск ДО отправки
            _legacyCheckoutPostedCartId = cartId;
            checkoutResponse = await _salesApi
                .PosCheckoutAsync(checkoutIds, body, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ApiException ex) when (IsRecoverableCheckoutCartError(ex))
        {
            PosLogger.Log(
                $"Checkout cart is stale or empty; rebuilding server cart once. " +
                $"Status={ex.StatusCode}, old ids=[{string.Join(", ", checkoutIds)}]",
                "PAYMENT");

            // 2026-12-05: чек с «Расходом» собирается заново из чека кассира (в серверной корзине этих строк нет), и итог сверяется до проведения.
            var expense = ExpenseLines.Has(cartJsonSnapshot);
            if (expense)
                RestoreCartAfterFailedCheckout(cartJsonSnapshot);

            await StagingCartService.MaterializeSnapshotOnServerAsync(
                    _salesApi,
                    _cart,
                    PosApp.PosCashboxId,
                    cancellationToken,
                    force: true)
                .ConfigureAwait(false);

            var recoveredCartId = _cart.CartId;
            if (string.IsNullOrWhiteSpace(recoveredCartId))
                throw;
            if (expense && ExpenseLines.ServerTotalDiffers(_cart.Root, total, out var rebuiltTotal))
                throw new ApiException(ExpenseLines.ServerTotalDiffersText(rebuiltTotal, total), 400);

            var recoveredIds = CartDisplayHelper.CollectCheckoutTargetIds(_cart.Root, recoveredCartId);
            PosLogger.Log(
                $"Checkout retry after cart rebuild: ids=[{string.Join(", ", recoveredIds)}]",
                "PAYMENT");
            MarkLegacyInFlight(request, recoveredCartId);
            _legacyCheckoutPostedCartId = recoveredCartId;
            checkoutResponse = await _salesApi
                .PosCheckoutAsync(recoveredIds, body, cancellationToken)
                .ConfigureAwait(false);
        }

        DisarmServerWait();
        CheckoutResponseHelper.FormatSuccess(checkoutResponse);

        return await FinishOnlineCheckoutAsync(request, cartJsonSnapshot, total, checkoutResponse, cartId, callerToken)
            .ConfigureAwait(false);
    }

    /// <summary>Всё, что делается после того, как сервер провёл продажу. 2026-09-28: вынесено
    /// из CompleteOnlineCheckoutAsync без изменений, чтобы им же завершалась и продажа одним
    /// запросом (PosCheckoutService.Quick.cs). <paramref name="fallbackSaleId"/> — id корзины
    /// старого пути (null у быстрого: там id продажи всегда есть в ответе).</summary>
    private async Task<PosCheckoutResult> FinishOnlineCheckoutAsync(
        PosCheckoutRequest request,
        string cartJsonSnapshot,
        double total,
        JsonElement checkoutResponse,
        string? fallbackSaleId,
        CancellationToken cancellationToken,
        System.Text.Json.Nodes.JsonObject? quickBody = null) // 2026-12-21 (pos_lines_index): тело быстрой оплаты — строки ответа сопоставляются по его index/indexes; null — старый путь или повтор ключа
    {
        var saleId = CheckoutResponseHelper.TrySaleId(checkoutResponse) ?? fallbackSaleId ?? "";
        PosLogger.Log($"Checkout API OK: saleId={saleId}", "PAYMENT");

        // 2026-10-04, клиент: «после продажи количество минусуется через некоторое время». Остаток
        // проданных товаров уменьшаем здесь, сразу после ответа сервера и ДО возврата к кассе: раньше
        // это делалось в фоне, а касса тем временем перечитывала каталог из базы (RepublishFromLocalAsync)
        // со старым остатком — и до следующей синхронизации (до 2 минут) на плитке было прежнее число.
        IReadOnlyDictionary<string, double>? soldStockExpected = null;
        try
        {
            soldStockExpected = StockSyncService.ApplySoldItemsDecrement(_cart.Root);
            StockSyncService.ApplyCheckoutResponseStock(checkoutResponse); // 2026-12-24 (ответ бэкенда 24.12): при pack_pieces_exact остаток — из stock[] ответа, а не своё вычитание
            // 2026-10-04, владелец: «при продаже одежды количество не уменьшается» — окно размеров брало
            // остаток размера из кеша на 2 минуты. Теперь остаток проданного размера/цвета уменьшается сразу.
            ProductVariantCache.ApplySale(_cart.Root);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Checkout: остаток проданных товаров сразу не уменьшен: {ex.Message}", "STOCK");
        }

        // 2026-09-15, живой баг ("Максимум: 5.33" — совершенно одинаковое число при трёх разных
        // клиентах/сменах/суммах подряд): сразу после создания продажи «в долг» сумма остатка по
        // новой сделке клиента на сервере ЕЩЁ НЕ ПОСЧИТАНА (похоже на асинхронный пересчёт на
        // стороне сервера) — единственная повторная попытка через 1.5с (первая версия этого фикса)
        // тоже упала с той же самой "5.33" оба раза подряд, то есть 1.5с server'у не хватает.
        // Ждать неизвестно сколько секунд, блокируя кассира на экране оплаты — плохой UX; поэтому
        // сама попытка довнесения полностью уходит в фон (кассир получает "оплата прошла" сразу
        // же).
        // 2026-12-05: сервер записывает предоплату из checkout сразу — чем кончилась фоновая проверка, кассир теперь видит (DebtPrepaymentTask);
        // прежнее «если долг не уменьшится, введите оплату вручную» толкало принять деньги второй раз.
        double debtPartialAmount = 0;
        Task<DebtPrepaymentOutcome>? debtPrepaymentTask = null;
        var debtPartialAmountRequested =
            string.Equals(request.PaymentMethod, "debt", StringComparison.OrdinalIgnoreCase)
            && double.TryParse(request.CashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out debtPartialAmount)
            && debtPartialAmount > 0.005;
        if (debtPartialAmountRequested)
        {
            var saleIdForDebtPayment = saleId;
            var cashReceivedForDebtPayment = request.CashReceived;
            var salesApiForDebtPayment = _salesApi;
            // 2026-10-27 (аудит кассы, С-3): запись на диск ДО фоновой попытки — закрыли кассу, не дождавшись довнесения, предоплата
            // досылается при следующем проходе синхронизации (ResumePendingDebtPrepaymentsAsync), а не пропадает.
            PendingDebtPrepaymentStore.Add(saleIdForDebtPayment, cashReceivedForDebtPayment);
            var amountForCashier = debtPartialAmount;
            var receiptDebt = Math.Max(0, total - debtPartialAmount);
            debtPrepaymentTask = Task.Run(async () =>
            {
                var applied = await TryApplyInitialDebtPaymentAsync(
                    salesApiForDebtPayment, saleIdForDebtPayment, cashReceivedForDebtPayment, CancellationToken.None).ConfigureAwait(false);
                if (applied != false)
                    PendingDebtPrepaymentStore.Remove(saleIdForDebtPayment);
                return DebtPrepaymentTexts.Outcome(applied, amountForCashier, receiptDebt);
            });
        }

        // Сервер возвращает номер продажи только в отдельном поле ответа checkout, а не внутри
        // самой корзины. Кладём его в снимок корзины, чтобы печать чека и повторный предпросмотр
        // после оплаты могли найти "Чек №" через тот же TryReceiptNumber, что уже используется
        // в Продажах/Финансах для поиска receipt_number/sale_id/order_id.
        //
        // 2026-09-28, BE-08: постоянный номер продажи (sale.number) печатается на чеке сразу после
        // оплаты. Раньше чек при оплате выходил без «Чек №»: номер сервера в снимок корзины не
        // попадал, и номер был только у копии из «Истории чеков». Быстрый путь получает номер в
        // ответе POST pos/checkout/; старый checkout может его не прислать — тогда один короткий
        // GET продажи. Кладём под «receipt_number» — первое поле, которое ищет
        // CartReceiptTextBuilder.TryReceiptNumber (оттуда же предпросмотр чека после оплаты).
        // 2026-12-05 (ТЗ «оплата на плохой связи», п. 7): номера в ответе нет — кассира не держим (запрос шёл до 3 с): номер спрашиваем в фоне, он попадёт в печатаемый чек.
        var saleNumber = TryReadCheckoutSaleNumber(checkoutResponse);
        // 2026-12-11 (слабые моноблоки): начало запроса (сборка заголовков, холодный код) тоже уходит в пул потоков — кассира оно не задерживает.
        var lateNumber = saleNumber is null ? Task.Run(() => TryFetchSaleNumberAsync(saleId, CancellationToken.None)) : null;
        if (!string.IsNullOrWhiteSpace(saleId) || saleNumber is not null)
        {
            var enrichedCart = CartJsonHelper.ParseObjectOrEmpty(cartJsonSnapshot);
            if (!string.IsNullOrWhiteSpace(saleId))
                enrichedCart["sale_id"] = saleId;
            if (saleNumber is { } number)
                enrichedCart["receipt_number"] = number.ToString(CultureInfo.InvariantCulture);
            if (checkoutResponse is { } answered && SaleReceiptCardData.ShiftNo(answered) is { Length: > 0 } shiftNo)
                enrichedCart["shift_no"] = shiftNo; // 2026-12-04: «Смена №» в компактном чеке
            cartJsonSnapshot = enrichedCart.ToJsonString();
        }
        cartJsonSnapshot = WithServerTotalDiff(cartJsonSnapshot, total); // 2026-12-21 (ревью денег В-2): продажа по итогу сервера — чек, история, Telegram по нему же
        cartJsonSnapshot = WithConsultantForReceipt(cartJsonSnapshot, request);
        cartJsonSnapshot = WithDebtDueForReceipt(cartJsonSnapshot, request);
        cartJsonSnapshot = ServerSerials.WithServerLines(cartJsonSnapshot, checkoutResponse, quickBody); // 2026-11-14: serial_numbers и warranty_until из ответа pos/checkout/ — талон и чек печатаются из них (2026-12-21: строки — по index/indexes тела)
        // 2026-11-12 (ЭЛ2, сфера «Электроника»): продажа прошла — серийники строк в журнал этой кассы (в других сферах — ничего).
        SerialJournal.RecordSale(saleId, saleNumber?.ToString(CultureInfo.InvariantCulture), DateTime.Now, cartJsonSnapshot);
        if (lateNumber is not null)
            _ = lateNumber.ContinueWith(t =>
            {
                if (t.Result is { } late)
                    SerialJournal.SetReceiptNo(saleId, late.ToString(CultureInfo.InvariantCulture));
            }, TaskContinuationOptions.OnlyOnRanToCompletion);

        // 2026-10-06: срок долга, названный клиентом, или рассрочка — на сервер (сервер при продаже ставит 1 платёж через 30 дней).
        if (request.DebtSchedule is { } debtPlan
            && string.Equals(request.PaymentMethod, "debt", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(request.ClientId) && !string.IsNullOrWhiteSpace(saleId))
            Task.Run(() => DebtDueDateSync.ApplyAsync(request.ClientId!, saleId!, debtPlan)).FireAndForget("продажа: срок долга"); // 2026-12-17: ошибка фона — в журнал

        var cartSnapshot = _cart.Root.Clone();
        // 2026-12-11 (слабые моноблоки «3 в 1»; замер: на J1900-подобном ЦП между «Checkout API OK» и «stock commit published» уходило до 0,9 с, окно «Проводим оплату» всё это время
        // висело): журнал остатка в MySQL и аудит (SaleFinalizedNotification) — необязательная запись, отключённая по умолчанию; кассира она не ждёт. Остаток на плитках и в базе уже
        // уменьшен выше синхронно. Ошибка — только в журнал (чек уже проведён, повторно оплачивать не предлагаем).
        _ = Task.Run(async () =>
        {
            try
            {
                await PublishSaleFinalizedAsync(saleId, cartSnapshot).ConfigureAwait(false);
                PosLogger.Log("Checkout stock commit published", "PAYMENT");
            }
            catch (Exception ex)
            {
                // Checkout already succeeded on the server. A local projection failure
                // must never invite the cashier to charge the same sale again.
                PosLogger.Log($"Checkout stock commit skipped after successful sale: {ex}", "STOCK");
            }
        });

        // 2026-10-04, отчёт о производительности (п. 8): остаток проданных товаров уже уменьшен сразу
        // (ApplySoldItemsDecrement выше) — сверять его запросом products/{id} по каждому товару чека не нужно:
        // настоящий остаток сервера принесёт синхронизация каталога (не реже раза в 15 минут). Сверка с
        // сервером осталась только если сразу уменьшить не удалось (тогда она же и уменьшает).
        if (soldStockExpected is null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await StockSyncService.RefreshSoldItemsStockAsync(cartSnapshot, CancellationToken.None, soldStockExpected)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"Background stock refresh failed: {ex}", "STOCK");
                }
            });
        }

        try
        {
            PosApp.AuditDb.LogSale(saleId, total, request.PaymentMethod ?? "", PosApp.CurrentUserId);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Checkout audit skipped after successful sale: {ex}", "AUDIT");
        }

        Lan.LanSalePublisher.Publish(saleId, saleId, uploaded: true, cartJsonSnapshot, total, request.PaymentMethod);

        // 2026-10-11: импульс ящика — после печати чека, ниже (TryOpenCashDrawerAfterSale с printTask).

        // Чек уже оплачен и напечатан — кассир должен увидеть "готово" СЕЙЧАС, а не ждать ещё
        // два сетевых похода подряд (полный список смен + sales/start) просто чтобы завести
        // пустую корзину заранее (2026-09-05, по просьбе пользователя: "оплату делай
        // мгновенно, а на сервер если есть сеть отправляй фоном" — раньше это было самой
        // тяжёлой частью оплаты, api/construction/shifts/ отдаёт ВЕСЬ список смен магазина).
        // ResetForNewReceipt() — тот же самый локальный, без обращения к серверу, приём,
        // которым по всему проекту уже открывают новый чек (кнопка "Новый чек" и т.п.);
        // корзина полностью рабочая сразу и сама зарегистрируется на сервере при следующей
        // реальной оплате (см. PrepareCartForCheckoutAsync → StagingCartService.
        // MaterializeSnapshotOnServerAsync — тот же механизм годами работает для отложенных
        // чеков), так что явный вызов sales/start здесь ничего не даёт, кроме задержки.
        _cart.ResetForNewReceipt();
        PosLogger.Log("Checkout: next receipt started locally, server registration deferred.", "PAYMENT");
        // 2026-10-04, отчёт о производительности (п. 9): печать чека — в фоне, уже после сброса чека. Раньше
        // касса ждала принтер до окна «Платёж принят» (на ПК с принтером в ошибке — 1,6 с на каждой продаже,
        // при зависшем принтере — до 8 с). Ящик открывается сразу (выше), чек печатается следом; не
        // напечатался — кассиру показывается то же «чек не напечатан» (BasketPanelViewModel, ReceiptPrintTask).
        // 2026-10-11, владелец: «кассовый ящик открывает один раз и больше не открывает». Импульс уходил в фоне одновременно
        // с печатью чека на тот же принтер — посреди печати многие термопринтеры команду ящика пропускают. Теперь — через очередь принтера (PrinterGate).
        // 2026-12-03 (оплата не ждёт сервер, «не могу дать сдачу»): ящик открывается СРАЗУ после записи чека — не ждёт ни печать, ни сеть (eKassa, ссылка QR). Сеть печати вынесена
        // ЗА очередь принтера (PrintReceiptInBackground), поэтому импульс получает очередь первым; импульс идёт без сброса принтера, с DLE DC4 (OpenCashDrawer afterSale).
        // 2026-10-27 (аудит кассы, Н-11): ключ с разбивкой («debt-cash» — предоплата долга наличными), а не голый «debt»: ящик открывается
        // и при продаже в долг с наличной предоплатой; безналичная предоплата («debt-noncash») и долг без предоплаты — по-прежнему нет.
        // 2026-10-27 (ревью денег, К-10): долг с наличной И безналичной предоплатой — для чека ключ «debt-noncash», а ящик открывается: наличные взяты.
        ReceiptPrintService.TryOpenCashDrawerAfterSale(DrawerPaymentMethodKey(request), request.CashReceived);
        var printTask = request.PrintReceipt
            ? PrintReceiptInBackground(cartJsonSnapshot, ReceiptPaymentMethodKey(request), request.CashReceived,
                checkoutResponse: checkoutResponse, lateNumber: lateNumber)
            : null;
        // 2026-10-04, п. 8: остаток смены после продажи шапка кассы возьмёт из ответа этой же проверки смены
        // (ShiftApiService.OpenShiftsListAfterSaleAsync), а не отдельным вторым запросом.
        _shiftApi.NoteSaleRecorded();
        Task.Run(() => RefreshShiftStateInBackgroundAsync()).FireAndForget("продажа: обновление смены"); // 2026-12-17

        var info = debtPartialAmountRequested ? DebtPrepaymentTexts.Checking(debtPartialAmount) : null; // 2026-12-05

        var succeeded = PosCheckoutResult.Succeeded(
            total,
            cartJsonSnapshot,
            checkoutResponse,
            info,
            request.PrintReceipt,
            receiptPrinted: false,
            receiptPrintTask: printTask,
            debtPrepaymentTask: debtPrepaymentTask);
        // 2026-12-19 (аудит 19.12, п. 4): быстрый путь получил отказ по выбранной туше и чек проведён старым путём без carcass_id (FIFO) — кассиру тост «Туша не найдена — продано по порядку (FIFO)».
        if (_quickCarcassFallbackNote is { Length: > 0 } carcassFallbackNote)
        {
            _quickCarcassFallbackNote = null;
            succeeded.ServerWarningNote = string.IsNullOrWhiteSpace(succeeded.ServerWarningNote) ? carcassFallbackNote : succeeded.ServerWarningNote + " " + carcassFallbackNote;
        }
        return succeeded;
    }

    /// <summary>2026-10-04, п. 9: фоновые печати чеков идут строго по одной и по порядку продаж — два чека
    /// подряд не должны перемешаться в одном принтере.</summary>
    // 2026-10-15: та же очередь, что у импульса денежного ящика (ReceiptPrintService.PrinterGate) — импульс
    // больше не попадает в печать следующего чека.
    private static SemaphoreSlim BackgroundPrintGate => ReceiptPrintService.PrinterGate;

    private Task<bool> PrintReceiptInBackground(
        string cartJson,
        string? paymentMethod,
        string? cashReceived,
        string? offlineNote = null,
        JsonElement? checkoutResponse = null,
        Task<long?>? lateNumber = null) =>
        Task.Run(async () =>
        {
            // 2026-12-05: номер продажи, которого не было в ответе оплаты, — ждём здесь, кассир уже свободен.
            if (lateNumber is not null && await lateNumber.ConfigureAwait(false) is { } number)
            {
                var enriched = CartJsonHelper.ParseObjectOrEmpty(cartJson);
                enriched["receipt_number"] = number.ToString(CultureInfo.InvariantCulture);
                cartJson = enriched.ToJsonString();
            }

            // 2026-12-03 (оплата не ждёт сервер): сеть печати (eKassa до 60 с, ссылка QR до 1 с) — ДО очереди принтера: раньше она держала очередь, и импульс ящика/следующий чек ждали сервер.
            string? receiptText = null;
            try
            {
                receiptText = await PrepareReceiptTextAsync(checkoutResponse, ownLines: ExpenseLines.Has(cartJson)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Текст чека с сервера не получен — печатаю обычный чек: {ex.Message}", "PRINTER");
            }

            await BackgroundPrintGate.WaitAsync().ConfigureAwait(false);
            try
            {
                return await TryPrintReceiptAsync(cartJson, paymentMethod, cashReceived, offlineNote, receiptText)
                    .ConfigureAwait(false);
            }
            finally
            {
                BackgroundPrintGate.Release();
            }
        });

    /// <summary>Проверка "не закрылась ли смена удалённо" после оплаты — раньше блокировала
    /// завершение оплаты, пока не придёт ответ на api/construction/shifts/ (весь список смен
    /// магазина). Теперь чисто фоновая и ничего не возвращает кассиру: если смена правда
    /// закрылась, это всё равно всплывёт на следующей реальной оплате (серверу нечего будет
    /// подставить в shift_id) — небольшая задержка обнаружения ради мгновенной оплаты во всех
    /// остальных случаях.</summary>
    private async Task RefreshShiftStateInBackgroundAsync()
    {
        try
        {
            await _shiftStateService.RefreshAsync(CancellationToken.None).ConfigureAwait(false);
            if (string.IsNullOrEmpty(PosApp.ActiveShiftId))
                PosLogger.Log("Post-checkout background check: смена закрыта.", "PAYMENT");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Post-checkout background shift refresh failed: {ex}", "PAYMENT");
        }
    }

    /// <summary>Продажа с payment_method=debt на сервере всегда уходит в долг ЦЕЛИКОМ —
    /// поле cash_received в теле checkout сервер для этого случая игнорирует (кассир вводит
    /// "получено сейчас" 100 из 200, но в долг всё равно уходит 200). Реальный, рабочий способ
    /// сразу частично погасить только что созданный долг — тот же эндпоинт, что использует
    /// "Оплата долга" (clientdeals/{deal_id}/pay/, найден через DevTools в браузере): сразу
    /// после успешного создания продажи довносим эту сумму отдельным вызовом (теперь фоновым —
    /// см. вызов в CheckoutAsync — и с длинной серией повторов, см. комментарий ниже). Если все
    /// попытки не удались — продажа всё равно уже проведена, просто откатывать/спорить с кассиром
    /// не из-за чего, поэтому только логируем.
    /// Возвращает null, если частичная оплата не запрашивалась (получено сейчас = 0 — обычная
    /// продажа в долг целиком); true/false — была ли она реально применена.</summary>
    private static async Task<bool?> ApplyInitialDebtPaymentCoreAsync(
        ISalesApiService salesApi, string saleId, string? cashReceived, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(saleId))
            return null;

        if (!double.TryParse(cashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount)
            || amount <= 0.005)
            return null;

        try
        {
            var sale = await salesApi.PosSaleGetAsync(saleId, cancellationToken).ConfigureAwait(false);
            var dealId = sale.ValueKind == JsonValueKind.Object
                && sale.TryGetProperty("deal_id", out var dealIdEl)
                && dealIdEl.ValueKind == JsonValueKind.String
                    ? dealIdEl.GetString()
                    : null;
            var clientId = sale.ValueKind == JsonValueKind.Object
                && sale.TryGetProperty("client", out var clientIdEl)
                && clientIdEl.ValueKind == JsonValueKind.String
                    ? clientIdEl.GetString()
                    : null;

            if (string.IsNullOrWhiteSpace(dealId) || string.IsNullOrWhiteSpace(clientId))
            {
                PosLogger.Log(
                    $"Initial debt payment skipped: missing deal_id/client on sale {saleId}.", "PAYMENT");
                return false;
            }

            // 2026-09-15, живой баг: изначально здесь звали PosPayDebtAsync по СТАРОМУ (неверному)
            // плоскому адресу api/main/clientdeals/{dealId}/pay/, потом — по верному вложенному
            // (api/main/clients/{clientId}/deals/{dealId}/pay/), но БЕЗ installment_id — оба раза
            // сервер отвечал 200, но отклонял сумму с "Максимум: <копейки>", ни разу не совпадавшим
            // с реальным остатком (5.33 / 5.00 / 1.41 подряд на разных клиентах/суммах). Причина
            // нашлась только после точного захвата DevTools реальной успешной оплаты: долг в
            // NurCRM хранится как график ПЛАТЕЖЕЙ-ВЗНОСОВ (installments), и оплата обязательно
            // идёт по конкретному installment_id — берём его из сделки (ClientDealGetAsync) заново
            // на каждой попытке (не один раз до цикла), т.к. график может ещё не быть готов сразу
            // после checkout.
            var delays = new[] { 3, 8, 15, 30 };
            // 2026-10-15, ревью: ключ идемпотентности — ОДИН на все попытки этой предоплаты. Раньше PosPayDebtAsync
            // создавал новый на каждый вызов: ответ потерялся (таймаут) — следующая попытка гасила долг второй раз.
            // 2026-10-16, ревью: один ключ на ВСЕ попытки ломал сами повторы — они нужны, чтобы пережить ранний отказ
            // (график ещё не готов → 400, «Максимум: …»), а installment_id каждый раз читается заново: тот же ключ с
            // другим телом сервер мог отвергнуть или вернуть сохранённый 400 — деньги так и не зачлись. Теперь прежний
            // ключ — только для того же тела (взнос + сумма) и только если исход прошлой попытки неизвестен (таймаут,
            // обрыв, 5xx/408/429); после отказа по существу (4xx) или с другим телом — новый (см. PendingIdempotencyKey).
            var payKey = new PendingIdempotencyKey();
            // 2026-10-16, ревью: прошлая оплата осталась без ответа — какой был взнос и остаток долга перед ней. Новый
            // ключ на изменившееся тело не должен провести вторую оплату, если первая дошла (взнос после неё уже
            // погашен — тело и меняется): перед следующей попыткой сверяем сделку (DebtPaymentLooksApplied).
            (string? InstallmentId, decimal? DebtBefore)? unknownPayment = null;
            // 2026-10-27 (К-8): попытка без ответа старше 10 минут — остатку долга не верим, повторяем ТОЛЬКО с тем же ключом и тем же телом.
            string? sameBodyOnly = null;
            // 2026-10-27 (аудит кассы, С-3): попытка оплаты взноса, начатая до перезапуска кассы и оставшаяся без известного исхода, —
            // тот же ключ идемпотентности (сервер вернёт прежний итог) и сверка сделки по остатку долга «до» (DebtPaymentLooksApplied).
            if (PendingDebtPrepaymentStore.Get(saleId) is { PayKey: { Length: > 0 } savedKey, PaySignature: { Length: > 0 } savedSignature } saved)
            {
                // 2026-10-27 (ревью денег, К-8): сверка «остаток долга уменьшился — значит прошла» верна только вскоре после попытки. Через часы
                // и дни остаток меняют другие платежи клиента (оплатил долг сам) — предоплата ложно считалась внесённой, а наличные лежали без операции.
                // До 10 минут — как раньше (тот же ключ + сверка остатка). До суток — ТОЛЬКО тот же ключ (сервер вернёт прежний итог или проведёт) и только
                // с тем же телом; тело изменилось (взнос уже погашен) — не угадываем. Старше суток ключ мог устареть на сервере — ручная проверка
                // (запись остаётся, в журнал и тост кассиру).
                var attemptAge = saved.AttemptUtc is { } attemptAt ? DateTime.UtcNow - attemptAt : TimeSpan.MaxValue;
                if (attemptAge > PendingDebtPrepaymentStore.UnknownAttemptKeyLifetime)
                {
                    PendingDebtPrepaymentStore.MarkManualCheck(saleId);
                    var manualText = Tr.T(
                        $"Предоплата долга {amount:0.00} сом по продаже не внесена автоматически: прошлая попытка осталась без ответа, а исход через время установить нельзя.",
                        $"Сатуу боюнча карыздын алдын ала төлөмү {amount:0.00} сом автоматтык түрдө киргизилген жок: мурунку аракеттин жообу келген жок, убакыт өткөндөн кийин натыйжаны аныктоо мүмкүн эмес.",
                        $"The debt prepayment of {amount:0.00} som for the sale was not entered automatically: the earlier attempt got no reply and its outcome cannot be established after this much time.",
                        $"Satışın {amount:0.00} som borç ön ödemesi otomatik girilmedi: önceki denemeden yanıt gelmedi ve aradan geçen sürede sonucu belirlemek mümkün değil.",
                        $"Sotuvning {amount:0.00} so'm qarz oldindan to'lovi avtomatik kiritilmadi: oldingi urinishga javob kelmadi, oradan vaqt o'tgach natijani aniqlab bo'lmaydi.")
                        + " " + DebtPrepaymentTexts.CheckDebtFirst(); // 2026-12-05
                    PosLogger.Log(
                        $"Initial debt payment NOT repeated: sale={saleId}, amount={amount:0.00}, прошлая попытка старше {PendingDebtPrepaymentStore.UnknownAttemptKeyLifetime.TotalHours:0} ч и без ответа — нужна ручная проверка долга клиента.",
                        "WARNING");
                    CatalogCacheService.RaiseToast(manualText, true);
                    return false;
                }

                payKey.Restore(savedKey, savedSignature);
                if (attemptAge <= PendingDebtPrepaymentStore.UnknownAttemptWindow)
                    unknownPayment = (saved.InstallmentId, saved.DebtBefore);
                else
                    sameBodyOnly = savedSignature;
            }

            for (var attempt = 1; attempt <= delays.Length + 1; attempt++)
            {
                try
                {
                    var deal = await salesApi.ClientDealGetAsync(clientId, dealId, cancellationToken).ConfigureAwait(false);

                    if (unknownPayment is { } unknown
                        && DebtPaymentLooksApplied(deal, unknown.InstallmentId, unknown.DebtBefore, amount))
                    {
                        PosLogger.Log(
                            $"Initial debt payment applied by an earlier attempt (its reply was lost): sale={saleId}, deal={dealId}, installment={unknown.InstallmentId ?? "(none)"}, amount={amount:0.00}",
                            "PAYMENT");
                        return true;
                    }

                    // 2026-09-26, найдено при стресс-тесте: сервер сам записывает предоплату из
                    // checkout (cash_received) в сделку — «prepayment: 23, debt_amount: 128» при
                    // сумме 151 — и уже не считает её долгом. Второй платёж той же суммы зачёл бы
                    // клиенту предоплату дважды. До сих пор этого не случалось только потому, что
                    // сервер отклонял сумму больше одного взноса («Максимум: 4.26»); при предоплате
                    // меньше взноса деньги ушли бы. Сервер без поля prepayment — прежний путь.
                    if (deal.ValueKind == JsonValueKind.Object
                        && TryReadDecimal(deal, "prepayment", out var recorded)
                        && (double)recorded >= amount - 0.005)
                    {
                        PosLogger.Log(
                            $"Initial debt payment skipped: server already recorded prepayment {recorded:0.00} for sale {saleId}.",
                            "PAYMENT");
                        return true;
                    }

                    var installmentId = TryFindPayableInstallmentId(deal);
                    var paySignature = installmentId + "|" + amount.ToString("0.00", CultureInfo.InvariantCulture);
                    if (sameBodyOnly != null && !string.Equals(sameBodyOnly, paySignature, StringComparison.Ordinal))
                    {
                        // 2026-10-27 (К-8): взнос той попытки уже погашен (или тело иное) — дошла ли она, спустя время не определить. Новый ключ
                        // провёл бы вторую оплату, поэтому запись ждёт ручной проверки.
                        PendingDebtPrepaymentStore.MarkManualCheck(saleId);
                        PosLogger.Log(
                            $"Initial debt payment NOT repeated: sale={saleId}, amount={amount:0.00}, взнос прошлой попытки изменился ({sameBodyOnly} → {paySignature}) — нужна ручная проверка долга клиента.",
                            "WARNING");
                        CatalogCacheService.RaiseToast(Tr.T(
                            $"Предоплата долга {amount:0.00} сом не внесена автоматически: прошлая попытка осталась без ответа, взнос уже изменился.",
                            $"Карыздын алдын ала төлөмү {amount:0.00} сом автоматтык түрдө киргизилген жок: мурунку аракеттин жообу келген жок, төлөм өзгөргөн.",
                            $"The debt prepayment of {amount:0.00} som was not entered automatically: the earlier attempt got no reply and the instalment has changed since.",
                            $"{amount:0.00} som borç ön ödemesi otomatik girilmedi: önceki denemeden yanıt gelmedi ve taksit değişti.",
                            $"{amount:0.00} so'm qarz oldindan to'lovi avtomatik kiritilmadi: oldingi urinishga javob kelmadi, bo'lak o'zgargan.")
                            + " " + DebtPrepaymentTexts.CheckDebtFirst(), true); // 2026-12-05
                        return false;
                    }

                    var payIdempotencyKey = payKey.Get(paySignature);
                    // 2026-10-27 (С-3): ключ, взнос и остаток долга «до» — на диск ДО запроса (переживут перезапуск кассы).
                    PendingDebtPrepaymentStore.NoteAttempt(saleId, payIdempotencyKey, paySignature, installmentId,
                        deal.ValueKind == JsonValueKind.Object && TryReadDecimal(deal, "remaining_debt", out var debtNow) ? debtNow : (decimal?)null);
                    try
                    {
                        await salesApi.PosPayDebtAsync(clientId, dealId, installmentId, amount, cancellationToken, payIdempotencyKey).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        // 2026-10-16, ревью: отказ по существу (4xx) — ключ забыт, этой оплаты не было. Исход неизвестен —
                        // запоминаем взнос и остаток долга перед ПЕРВОЙ такой попыткой: сверка ловит любую дошедшую.
                        if (payKey.OnError(ex))
                            unknownPayment ??= (installmentId,
                                deal.ValueKind == JsonValueKind.Object && TryReadDecimal(deal, "remaining_debt", out var debtBefore)
                                    ? debtBefore
                                    : (decimal?)null);
                        else
                            PendingDebtPrepaymentStore.ClearAttempt(saleId); // 2026-10-27 (С-3): отказ по существу — прежний ключ не переносим
                        if (ServerErrorCodes.IsShiftRequired(ex) && DebtPrepaymentShiftTold.TryAdd(saleId, 0)) // 2026-12-05: что делать — один раз на продажу
                            CatalogCacheService.RaiseToast(DebtPrepaymentTexts.NeedsShift(amount), true);
                        throw;
                    }
                    PosLogger.Log(
                        $"Initial debt payment applied: sale={saleId}, deal={dealId}, installment={installmentId ?? "(none)"}, amount={amount:0.00}, attempt={attempt}",
                        "PAYMENT");
                    return true;
                }
                catch (Exception ex) when (attempt <= delays.Length)
                {
                    var delaySeconds = delays[attempt - 1];
                    PosLogger.Log(
                        $"Initial debt payment attempt {attempt} failed for sale {saleId}, retrying in {delaySeconds}s: {ex.Message}",
                        "PAYMENT");
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken).ConfigureAwait(false);
                }
            }

            return false;
        }
        catch (Exception ex)
        {
            // Продажа уже проведена на сервере — только логируем, не проваливаем checkout.
            PosLogger.Log($"Initial debt payment failed for sale {saleId}: {ex}", "PAYMENT");
            return false;
        }
    }

    /// <summary>Продажи, предоплату которых сейчас довносит фоновая задача или досылка: вторую параллельную попытку не запускаем.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> ActiveDebtPrepayments = new(StringComparer.OrdinalIgnoreCase);

    internal static async Task<bool?> TryApplyInitialDebtPaymentAsync(
        ISalesApiService salesApi, string saleId, string? cashReceived, CancellationToken cancellationToken)
    {
        // 2026-10-27 (аудит кассы, С-3): одна продажа — одна попытка за раз (фон продажи и досылка очереди не пересекаются).
        if (string.IsNullOrWhiteSpace(saleId) || !ActiveDebtPrepayments.TryAdd(saleId, 0))
            return string.IsNullOrWhiteSpace(saleId) ? null : false;
        try
        {
            return await ApplyInitialDebtPaymentCoreAsync(salesApi, saleId, cashReceived, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ActiveDebtPrepayments.TryRemove(saleId, out _);
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> DebtPrepaymentExpiryTold = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> DebtPrepaymentShiftTold = new(StringComparer.OrdinalIgnoreCase);
    private static int _debtPrepaymentResumeRunning;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> DebtPrepaymentLastTry = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>2026-10-27 (аудит кассы, С-3): довносит предоплаты долга, не дошедшие до сервера (касса закрыта, связи не было). Вызывается
    /// при каждом проходе SyncService при живой связи; не бросает.</summary>
    internal static async Task ResumePendingDebtPrepaymentsAsync(ISalesApiService salesApi, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _debtPrepaymentResumeRunning, 1) == 1)
            return;
        try
        {
            // 2026-12-05: снятие предоплаты с очереди — с сообщением кассиру ДО снятия, и ещё одно за сутки до срока.
            PendingDebtPrepaymentStore.DropExpired(e => CatalogCacheService.RaiseToast(DebtPrepaymentTexts.QueueExpiry(e.CashReceived, e.CreatedUtc, removing: true), true));
            foreach (var old in PendingDebtPrepaymentStore.LoadAll())
                if (DateTime.UtcNow - old.CreatedUtc > PendingDebtPrepaymentStore.MaxAge - TimeSpan.FromDays(1) && DebtPrepaymentExpiryTold.TryAdd(old.SaleId, 0))
                    CatalogCacheService.RaiseToast(DebtPrepaymentTexts.QueueExpiry(old.CashReceived, old.CreatedUtc, removing: false), true);
            foreach (var entry in PendingDebtPrepaymentStore.LoadAll())
            {
                if (cancellationToken.IsCancellationRequested)
                    return;
                // 2026-10-27 (ревью денег, К-8): исход прошлой попытки не установить — запись ждёт ручной проверки, касса её не трогает.
                if (entry.ManualCheck)
                    continue;
                // 2026-10-27 (К-9): запись другой компании (кассу переключили на другой аккаунт) — не трогаем: чужая продажа даёт только 404 и шум в журнале.
                if (!string.IsNullOrWhiteSpace(entry.CompanyId) && CompanyInfoService.LastCompany?.Id is { Length: > 0 } currentCompany
                    && !string.Equals(entry.CompanyId, currentCompany, StringComparison.OrdinalIgnoreCase))
                    continue;
                // Свежую запись (до 2 мин) ещё ведёт фоновая задача самой продажи.
                if (DateTime.UtcNow - entry.CreatedUtc < TimeSpan.FromMinutes(2))
                    continue;
                // Не чаще раза в 5 минут на продажу: безнадёжная запись не должна спамить журнал и сервер каждые 45 с.
                if (DebtPrepaymentLastTry.TryGetValue(entry.SaleId, out var lastTry) && DateTime.UtcNow - lastTry < TimeSpan.FromMinutes(5))
                    continue;
                DebtPrepaymentLastTry[entry.SaleId] = DateTime.UtcNow;
                var applied = await TryApplyInitialDebtPaymentAsync(salesApi, entry.SaleId, entry.CashReceived, cancellationToken).ConfigureAwait(false);
                if (applied != false)
                {
                    PendingDebtPrepaymentStore.Remove(entry.SaleId);
                    PosLogger.Log($"Предоплата долга по продаже {entry.SaleId} довнесена из очереди ({entry.CashReceived}).", "PAYMENT");
                }
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Довнесение предоплат долга из очереди прервано: {ex.Message}", "WARNING");
        }
        finally
        {
            Interlocked.Exchange(ref _debtPrepaymentResumeRunning, 0);
        }
    }

    /// <summary>2026-10-16, ревью: оплата, ответ на которую не дошёл (таймаут, обрыв, 5xx), всё-таки прошла? Да, если
    /// остаток долга сделки с тех пор уменьшился хотя бы на сумму оплаты или взнос той попытки уже погашен (paid_on).
    /// Без этого повтор с новым телом (взнос уже погашен — касса берёт следующий) и новым ключом гасил бы долг дважды.</summary>
    private static bool DebtPaymentLooksApplied(JsonElement deal, string? installmentId, decimal? debtBefore, double amount)
    {
        if (deal.ValueKind != JsonValueKind.Object)
            return false;
        if (debtBefore is { } before && TryReadDecimal(deal, "remaining_debt", out var debtNow)
            && (double)(before - debtNow) >= amount - 0.005)
            return true;
        if (string.IsNullOrWhiteSpace(installmentId)
            || !deal.TryGetProperty("installments", out var installments)
            || installments.ValueKind != JsonValueKind.Array)
            return false;
        return installments.EnumerateArray().Any(installment =>
            installment.ValueKind == JsonValueKind.Object
            && installment.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
            && string.Equals(idEl.GetString(), installmentId, StringComparison.OrdinalIgnoreCase)
            && installment.TryGetProperty("paid_on", out var paidOn) && paidOn.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(paidOn.GetString()));
    }

    /// <summary>2026-09-15: подтверждено живым захватом DevTools реального успешного платежа
    /// (200 OK) в веб-CRM — долг в NurCRM хранится как график ПЛАТЕЖЕЙ-ВЗНОСОВ (installments)
    /// внутри сделки, и оплата всегда идёт по конкретному installment_id, а не "по сделке в
    /// целом". Возвращает id первого ещё не погашенного взноса (paid_on пуст) — продажи из кассы
    /// создаются без явного графика, поэтому у сделки обычно один взнос на всю сумму.</summary>
    private static string? TryFindPayableInstallmentId(JsonElement deal)
    {
        if (deal.ValueKind != JsonValueKind.Object
            || !deal.TryGetProperty("installments", out var installments)
            || installments.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var installment in installments.EnumerateArray())
        {
            if (installment.ValueKind != JsonValueKind.Object)
                continue;

            if (installment.TryGetProperty("paid_on", out var paidOn)
                && paidOn.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(paidOn.GetString()))
                continue;

            if (installment.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(idEl.GetString()))
                return idEl.GetString();
        }

        return null;
    }

    private static bool IsRecoverableCheckoutCartError(ApiException exception)
    {
        if (exception.StatusCode == 404)
            return true;

        if (exception.StatusCode != 400 || string.IsNullOrWhiteSpace(exception.Message))
            return false;

        return exception.Message.Contains("пуст", StringComparison.OrdinalIgnoreCase)
               && (exception.Message.Contains("корзин", StringComparison.OrdinalIgnoreCase)
                   || exception.Message.Contains("cart", StringComparison.OrdinalIgnoreCase));
    }

    private async Task PublishSaleFinalizedAsync(string saleId, JsonElement cartSnapshot)
    {
        var saleLines = CartDisplayHelper.EnumerateItems(cartSnapshot)
            .Select(it =>
            {
                var productId = CartDisplayHelper.TryProductId(it);
                var qty = CartDisplayHelper.LineQuantity(it);
                return string.IsNullOrEmpty(productId) ? null : new CartLineDto(productId, qty);
            })
            .Where(line => line != null)
            .Cast<CartLineDto>()
            .ToList();

        if (saleLines.Count > 0)
        {
            await _mediator.Publish(new SaleFinalizedNotification(saleId, saleLines), CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    /// <summary>2026-09-28, BE-08: постоянный номер продажи из ответа оплаты — «number» на верхнем
    /// уровне (быстрый путь, проверено: 1123–1136) или внутри «sale»/«data». null — не прислан.</summary>
    private static long? TryReadCheckoutSaleNumber(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object)
            return null;
        if (NurCrmReportsApi.TryReadSaleNumber(response) is { } number)
            return number;
        foreach (var key in new[] { "sale", "data" })
        {
            if (response.TryGetProperty(key, out var nested)
                && nested.ValueKind == JsonValueKind.Object
                && NurCrmReportsApi.TryReadSaleNumber(nested) is { } nestedNumber)
                return nestedNumber;
        }

        return null;
    }

    /// <summary>2026-09-28, BE-08: номер продажи, если ответ checkout его не прислал (старый путь) —
    /// GET api/main/pos/sales/{id}/. Не дольше 3 с: продажа уже проведена, и чек без номера лучше,
    /// чем кассир, который ждёт сеть. Любая ошибка — null (чек печатается как раньше).</summary>
    private async Task<long?> TryFetchSaleNumberAsync(string saleId, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(saleId, out _))
            return null;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var sale = await _salesApi.PosSaleGetAsync(saleId, timeout.Token).ConfigureAwait(false);
            return NurCrmReportsApi.TryReadSaleNumber(sale);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Номер продажи {saleId} для чека не получен: {ex.Message}", "PAYMENT");
            return null;
        }
    }

    /// <summary>Имя консультанта в снимок корзины — чек печатается из снимка
    /// (CartReceiptTextBuilder), а сайт печатает строку «Консультант» в чеке.</summary>
    private static string WithConsultantForReceipt(string cartJson, PosCheckoutRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ConsultantId) || string.IsNullOrWhiteSpace(request.ConsultantName))
            return cartJson;
        var cart = CartJsonHelper.ParseObjectOrEmpty(cartJson);
        cart["consultant_display"] = request.ConsultantName.Trim();
        return cart.ToJsonString();
    }

    /// <summary>2026-12-21 (ревью денег В-2): сервер провёл продажу на сумму, отличную от расчёта кассы по строкам (акция сервера, копейки округления), —
    /// разница кладётся в снимок отдельным полем (<see cref="CartTotalsCalculator.ServerTotalDiffField"/>). Итог снимка (чек «ИТОГО», сдача, «В долг», история,
    /// Telegram, журнал возвратов) тогда равен проведённой сумме, а на бумаге видна строка разницы — сумма строк сходится с итогом. Чек с «Расходом» не трогаем.</summary>
    internal static string WithServerTotalDiff(string cartJsonSnapshot, double soldTotal)
    {
        try
        {
            if (!double.IsFinite(soldTotal) || soldTotal <= 0.005 || ExpenseLines.Has(cartJsonSnapshot))
                return cartJsonSnapshot;
            var root = CartJsonHelper.ParseObjectOrEmpty(cartJsonSnapshot);
            root.Remove(CartTotalsCalculator.ServerTotalDiffField);
            using var doc = JsonDocument.Parse(root.ToJsonString());
            var calc = CartTotalsCalculator.Calculate(doc.RootElement);
            if (calc.LineCount == 0)
                return cartJsonSnapshot;
            var diff = Math.Round((decimal)soldTotal - calc.TotalDueMoney, 2, MidpointRounding.AwayFromZero);
            if (Math.Abs(diff) < 0.005m)
                return cartJsonSnapshot;
            root[CartTotalsCalculator.ServerTotalDiffField] = diff;
            PosLogger.Log($"PAY: продажа проведена на {soldTotal:0.00} (итог сервера), расчёт кассы {calc.TotalDue:0.00} — разница {diff:0.00} в снимок чека.", "PAYMENT");
            return root.ToJsonString();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return cartJsonSnapshot;
        }
    }

    /// <summary>2026-10-06: график долга — в снимок для чека (CartReceiptTextBuilder печатает срок или платежи рассрочки).</summary>
    private static string WithDebtDueForReceipt(string cartJson, PosCheckoutRequest request)
    {
        if (request.DebtSchedule is not { } plan || !string.Equals(request.PaymentMethod, "debt", StringComparison.OrdinalIgnoreCase))
            return cartJson;
        var cart = CartJsonHelper.ParseObjectOrEmpty(cartJson);
        cart["debt_due_date"] = plan.LastDueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        // 2026-10-20, владелец (долг Д5): клиент долга — в чек (CartReceiptTextBuilder) и в журнал продажи кассы.
        if (!string.IsNullOrWhiteSpace(request.ClientNameForReceipt))
            cart["debt_client_name"] = request.ClientNameForReceipt.Trim();
        if (!string.IsNullOrWhiteSpace(request.ClientPhoneForReceipt))
            cart["debt_client_phone"] = request.ClientPhoneForReceipt.Trim();
        var payments = new System.Text.Json.Nodes.JsonArray();
        foreach (var p in plan.Payments)
            payments.Add(new System.Text.Json.Nodes.JsonObject
            {
                ["number"] = p.Number,
                ["due_date"] = p.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["amount"] = p.Amount.ToString("0.00", CultureInfo.InvariantCulture),
            });
        cart["debt_schedule"] = new System.Text.Json.Nodes.JsonObject
        {
            ["unit"] = plan.Unit,
            ["count"] = plan.Count,
            ["interval"] = plan.Interval,
            ["payments"] = payments,
        };
        return cart.ToJsonString();
    }

    /// <summary>Консультант продажи — те же поля, что отправляет сайт (CashierPage, marketSaleConsultant):
    /// consultant_id, consultant_commission_enabled, consultant_commission_percent («0.00» без процента).</summary>
    internal static void AddConsultant(Dictionary<string, string> body, string? consultantId, bool commissionEnabled, string? commissionPercent)
    {
        if (string.IsNullOrWhiteSpace(consultantId))
            return;
        body["consultant_id"] = consultantId.Trim();
        body["consultant_commission_enabled"] = commissionEnabled ? "true" : "false";
        body["consultant_commission_percent"] = commissionEnabled && !string.IsNullOrWhiteSpace(commissionPercent)
            ? commissionPercent.Trim()
            : "0.00";
    }

    private static Dictionary<string, string> BuildCheckoutRequestBody(
        string paymentMethod,
        string cashReceived,
        bool printReceipt,
        string? clientId = null,
        string? nonCashReceived = null)
    {
        var body = new Dictionary<string, string>
        {
            ["payment_method"] = paymentMethod ?? "",
            ["print_receipt"] = printReceipt ? "true" : "false",
            ["cash_received"] = cashReceived ?? "",
        };

        if (!string.IsNullOrWhiteSpace(clientId))
            body["client_id"] = clientId.Trim();

        // 2026-10-03: у продажи «в долг» безналичная предоплата идёт только быстрым путём (cash_amount/card_amount);
        // старому пути transfer_received для долга не отправляем — сервер понял бы его как смешанную оплату.
        if (!string.IsNullOrWhiteSpace(nonCashReceived) && !string.Equals(paymentMethod, "debt", StringComparison.OrdinalIgnoreCase))
            body["transfer_received"] = nonCashReceived.Trim();
        PrepaymentMethod.AddTo(body, paymentMethod, nonCashReceived); // 2026-12-05: предоплата долга безналом (перенесённый на сервер локальный чек)

        // 2026-09-28, BE-07: разбивка смешанной оплаты полями, которые NurCRM теперь хранит в
        // продаже (cash_amount/card_amount). Раньше сервер записывал смешанную целиком без разбивки,
        // и Z-отчёт/сайт относили её к безналу.
        if (string.Equals(paymentMethod, "mixed", StringComparison.OrdinalIgnoreCase))
        {
            body["cash_amount"] = string.IsNullOrWhiteSpace(cashReceived) ? "0.00" : cashReceived.Trim();
            body["card_amount"] = string.IsNullOrWhiteSpace(nonCashReceived) ? "0.00" : nonCashReceived.Trim();
        }

        if (!string.IsNullOrWhiteSpace(PosApp.PosCashboxId))
            body["cashbox_id"] = PosApp.PosCashboxId.Trim();

        var shiftId = PosApp.ActiveShiftId;
        if (!string.IsNullOrWhiteSpace(shiftId)
            && !shiftId.StartsWith("offline-", StringComparison.OrdinalIgnoreCase))
            body["shift_id"] = shiftId.Trim();

        return body;
    }

    internal static void ApplyOfflineStockDecrement(string cartJson) // 2026-12-22: internal — для теста Н-12
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(cartJson) ? "{}" : cartJson);
            // 2026-12-22 (проверка Fable Н-12): stockLeft — остаток, уже уменьшенный в этом чеке (и своей строкой товара, и составом комплекта): плитка обновится в UI-потоке позже,
            // поэтому каждое списание считается от stockLeft, а не от плитки, — иначе компонент комплекта, проданный ещё и своей строкой, терял одно из списаний.
            var stockLeft = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var ownLinesDone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // 2026-12-22 (проверка Fable Н-1): списание по товару — как сервер и онлайн-оплата (SoldStockByProduct: одинаковые строки вместе, позиция до 3 знаков ROUND_HALF_UP, затем сумма по товару).
            var soldByProduct = StockSyncService.SoldStockByProduct(doc.RootElement);
            foreach (var item in CartDisplayHelper.EnumerateItems(doc.RootElement))
            {
                var productId = CartDisplayHelper.TryProductId(item);
                if (string.IsNullOrEmpty(productId))
                    continue;

                var tile = CatalogCacheService.FindProductById(productId); // 2026-11-06 (шаг 17, ядро): по индексу, а не проходом по всему каталогу на каждую строку чека
                if (tile == null)
                    continue;

                var soldQty = CartDisplayHelper.LineQuantityInStockUnits(item, tile);
                if (soldQty <= 0)
                    continue;

                // 2026-09-29: у товара бывает несколько строк (основной штрихкод и варианты по доп.
                // штрихкодам, пачка и поштучно). Плитка обновляется в UI-потоке позже, и вторая строка
                // считала остаток от старого значения плитки, затирая списание первой, — поэтому
                // остаток уменьшаем от уже уменьшенного в этом чеке.
                // 2026-12-22 (Н-1): остаток товара уменьшаем один раз — на сумму всех его строк (soldByProduct); следующие строки того же товара его не трогают.
                if (ownLinesDone.Add(productId))
                {
                    var total = soldByProduct.TryGetValue(productId, out var sum) && sum > 0 ? sum : soldQty;
                    var next = StockSyncService.AfterSale(stockLeft.TryGetValue(productId, out var left) ? left : tile.Quantity, total, tile.IsService); // 2026-12-22 (Н-12): от уже уменьшенного комплектом // 2026-11-22: офлайн-продажа в минус — остаток ниже нуля (было Math.Max(0, …))
                    stockLeft[productId] = next;
                    LocalProductRepository.Instance.UpdateStock(productId, next, tile.MustWeigh);
                    // 2026-09-23: OnUi, а не прямой вызов. Этот код выполняется в продолжении
                    // после ConfigureAwait(false), то есть в потоке пула, а плитка уже
                    // привязана к каталогу на экране: смена Quantity поднимает PropertyChanged,
                    // который Avalonia принимает только с UI-потока. Соседний DecrementLocalStock
                    // делает правильно — расхождение было непреднамеренным.
                    StockSyncService.ApplyQuantityToTileOnUi(tile, next, tile.MustWeigh);
                }

                // 2026-09-13, живой баг: продажа комплекта офлайн не трогала остатки товаров,
                // из которых он состоит — только (нередко фиктивный, локальный) SKU самого
                // комплекта. Онлайн это делает сервер по составу BundleItems, но офлайн-продажа
                // ставится в очередь и сервер её пока не видит — единственный источник состава
                // здесь тот же BundleItems (для локально созданных комплектов вообще ничего,
                // кроме него, серверу и не сообщить). Возможный риск повторного списания
                // компонентов у СЕРВЕРНОГО комплекта, когда очередь потом реплеится — самоисправится
                // ближайшей полной синхронизацией каталога, как и любое другое оптимистичное
                // офлайн-значение остатка.
                if (tile.IsBundle && tile.BundleItems is { Count: > 0 } bundleItems)
                {
                    foreach (var component in bundleItems)
                    {
                        if (string.IsNullOrEmpty(component.ProductId))
                            continue;

                        var componentTile = CatalogCacheService.FindProductById(component.ProductId); // 2026-11-06 (шаг 17)
                        if (componentTile == null)
                            continue;

                        // 2026-12-22 (Н-12): от уже уменьшенного в этом чеке (своя строка компонента, другой комплект с ним же)
                        var componentBefore = stockLeft.TryGetValue(component.ProductId, out var cLeft) ? cLeft : componentTile.Quantity;
                        var componentNext = StockSyncService.AfterSale(componentBefore, component.Quantity * soldQty, componentTile.IsService); // 2026-11-22
                        stockLeft[component.ProductId] = componentNext;
                        LocalProductRepository.Instance.UpdateStock(component.ProductId, componentNext, componentTile.MustWeigh);
                        StockSyncService.ApplyQuantityToTileOnUi(componentTile, componentNext, componentTile.MustWeigh);
                    }
                }
            }

            // 2026-10-04: и остаток проданного размера/цвета одежды — в окне выбора размера сразу.
            ProductVariantCache.ApplySale(doc.RootElement);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Offline stock decrement skipped: {ex}", "STOCK");
        }
    }

    /// <summary>2026-10-04, клиент: «предоплата в долг — наличкой или безнал — в чеке тоже должно отображаться».
    /// Для чека «в долг» с предоплатой: «debt-noncash» (безналом — NonCashReceived) или «debt-cash»;
    /// CartReceiptTextBuilder печатает «ВНЕСЕНО БЕЗНАЛОМ/НАЛИЧНЫМИ». Серверу уходит прежний «debt».</summary>
    private static string? ReceiptPaymentMethodKey(PosCheckoutRequest request)
    {
        if (!string.Equals(request.PaymentMethod, "debt", StringComparison.OrdinalIgnoreCase))
            return request.PaymentMethod;
        static double Amount(string? s) =>
            double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0;
        if (Amount(request.NonCashReceived) > 0.005)
            return "debt-noncash";
        return Amount(request.CashReceived) > 0.005 ? "debt-cash" : request.PaymentMethod;
    }

    /// <summary>2026-10-27 (К-10): ключ для денежного ящика — «debt-cash», если в долг взята хоть какая-то наличная предоплата (даже вместе с безналичной).</summary>
    private static string? DrawerPaymentMethodKey(PosCheckoutRequest request) =>
        string.Equals(request.PaymentMethod, "debt", StringComparison.OrdinalIgnoreCase)
        && double.TryParse(request.CashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var cash) && cash > 0.005
            ? "debt-cash"
            : ReceiptPaymentMethodKey(request);

    /// <summary>2026-12-03: сетевая часть чека (фискальный текст eKassa, ссылка QR) — вне очереди принтера. Логика прежняя, срок ссылки QR — 1 с (было 5 с): не дождались — чек без QR.</summary>
    private async Task<string?> PrepareReceiptTextAsync(JsonElement? checkoutResponse, bool ownLines = false)
    {
        {
            // 2026-12-05: чек с «Расходом» / Trade-in печатается из чека кассира — в тексте сервера вместо строки стоит скидка. Фискальный текст eKassa (ниже) не заменяется.
            var receiptText = checkoutResponse.HasValue && !ownLines
                ? CheckoutResponseHelper.TryReceiptTextFromCheckout(checkoutResponse.Value)
                : null;
            // 2026-11-19 (eKassa): сервер пробивает чек сам — печатаем его фискальный текст; не получился — обычный чек и запись в журнал.
            if (NurMarketKassa.Services.Fiscal.FiscalSettings.ServerFiscalizes && checkoutResponse.HasValue && _salesApi is SalesApiService fiscalApi
                && CheckoutResponseHelper.TrySaleId(checkoutResponse.Value) is { Length: > 0 } fiscalSaleId)
            {
                try
                {
                    var answer = await fiscalApi.PosFiscalReceiptAsync(fiscalSaleId).ConfigureAwait(false);
                    var fiscalText = FiscalServerReceipt.ParseReady(answer, out var fiscalStatus);
                    if (fiscalText is not null)
                        receiptText = EkassaCompactReceipt.Compose(fiscalText, answer); // 2026-12-04: вид «Компактный» и есть ekassa_print — компактный; иначе текст сервера, как был
                    else
                        PosLogger.Log($"eKassa: фискальный чек продажи {fiscalSaleId} не получен (статус {fiscalStatus ?? "—"}) — печатаю обычный чек, сервер отправит повторно.", "WARNING");
                        if (fiscalText is null) FiscalServerReceipt.RaiseNotSent(false);
                }
                catch (Exception fx) when (fx is not OperationCanceledException)
                {
                    PosLogger.Log($"eKassa: фискальный чек продажи {fiscalSaleId} не получен: {fx.Message} — печатаю обычный чек.", "WARNING");
                    FiscalServerReceipt.RaiseNotSent(false);
                }
            }
            // 2026-11-26 (красивый чек по QR): обычному (не фискальному) чеку — QR со ссылкой на страницу чека (share_url из ответа продажи или
            // POST share-link; нет ссылки/связи — чек без QR). Фискальный чек несёт свой QR от eKassa и не трогается.
            if (checkoutResponse.HasValue && UserPreferences.Instance.PrintReceiptLinkQr
                && receiptText?.StartsWith(FiscalServerReceipt.Marker, StringComparison.Ordinal) != true)
            {
                try
                {
                    using var linkCts = new CancellationTokenSource(TimeSpan.FromSeconds(1)); // 2026-12-03: было 5 с — оплата и ящик не ждут ссылку
                    var shareUrl = await ReceiptShareLink.EnsureAsync(_salesApi, CheckoutResponseHelper.TrySaleId(checkoutResponse.Value), checkoutResponse, linkCts.Token).ConfigureAwait(false);
                    receiptText = ReceiptShareLink.Attach(receiptText ?? "", shareUrl);
                }
                catch (Exception lx)
                {
                    PosLogger.Log($"Ссылка на чек не приложена: {lx.Message}", "PRINTER");
                }
            }
            return receiptText;
        }
    }

    private async Task<bool> TryPrintReceiptAsync(
        string cartJson,
        string? paymentMethod,
        string? cashReceived,
        string? offlineNote,
        string? receiptText)
    {
        try
        {
            var printed = await _receiptPrinter.PrintReceiptAsync(new CartSnapshot
            {
                CartJson = cartJson,
                OfflineNote = offlineNote,
                PaymentMethodKey = paymentMethod,
                CashReceived = cashReceived,
                ReceiptText = receiptText,
            }, CancellationToken.None).ConfigureAwait(false);
            PosLogger.Log(printed ? "Receipt printed." : "Receipt printer returned failure.",
                printed ? "PRINTER" : "WARNING");
            return printed;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Print failed: {ex}", "PRINTER");
            return false;
        }
    }

    private static (string CartJson, double Total) BuildOfflineFallback(
        string cartJson,
        double originalTotal,
        Dictionary<string, string>? discountBody)
    {
        if (discountBody is null || discountBody.Count == 0)
            return (cartJson, originalTotal);

        using var fallbackCart = new CartService();
        fallbackCart.SetLocalOfflineCart(cartJson);
        var percent = discountBody.TryGetValue("order_discount_percent", out var pct) ? pct : null;
        var total = discountBody.TryGetValue("order_discount_total", out var sum) ? sum : null;
        ReceiptSnapshotCartEditor.PatchOrderDiscount(fallbackCart, percent, total);
        return (fallbackCart.GetRawText(), CartTotalsCalculator.Calculate(fallbackCart.Root).TotalDue);
    }
}
