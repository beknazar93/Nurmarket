using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using NurMarketKassa.Models;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>Приёмка товара на склад — по образцу «Массового сканирования» сайта (2026-09-24).
///
/// Раньше приёмка кассы проводилась актом инвентаризации: остаток прибавлялся, но ни цены
/// закупки, ни поставщика, ни следа в истории товара не оставалось. Теперь:
///  • штрихкод ищется по своему складу, затем по общей базе CRM (товар узнан, но у магазина
///    его ещё нет), и только потом считается неизвестным — те же три колонки, что на сайте;
///  • у каждой строки обязательны цена закупки и цена продажи;
///  • с поставщиком приход проводится документом «Закупки» сайта (сервер сам прибавляет
///    остаток и помнит цену закупки), без поставщика — как у сайта: остаток и цены пишутся
///    прямо в товар;
///  • каждая принятая строка ложится в историю закупок товара — её видно в карточке.</summary>
public sealed class PurchaseReceivingService
{
    public static PurchaseReceivingService Instance { get; } = new();

    /// <param name="Inn">2026-10-19: ИНН поставщика из NurCRM, если сервер его отдаёт (поле inn), — сверка с распознанной накладной.</param>
    /// <param name="Phone">2026-10-20: телефон поставщика (поле phone) — поиск поставщика в карточке товара по номеру.</param>
    public sealed record Supplier(string Id, string Name, string? Inn = null, string? Phone = null);

    public sealed record HistoryEntry(
        DateTime At,
        double Quantity,
        string? Unit,
        double PurchasePrice,
        double? SalePrice,
        string? SupplierName,
        string? Employee,
        string Source,
        string? ReceiptId);

    /// <param name="ReceiptId">2026-10-20, этап П3: id прихода от поставщика из ответа сервера (для записи долга «в долг»); без поставщика — null.</param>
    /// <param name="ReceiptTotal">2026-10-20, этап П3: сумма прихода по ответу сервера (total_amount), если сервер её вернул.</param>
    /// <param name="ReceiptAt">2026-10-20, этап П3: время прихода по ответу сервера (created_at, местное), если вернул.</param>
    /// <param name="ReceiptKey">2026-10-20, этап П3: ключ идемпотентности прихода — метка долга, если сервер не вернул id.</param>
    /// <param name="ReceiptNumber">2026-11-06 (живой тест, Б-3): серверный номер прихода (number_display из ответа POST) — единственный номер для показа, печати и PDF; null — сервер его не вернул (тогда номер кассы только предварительный).</param>
    public sealed record PostResult(IReadOnlyList<ReceivingLineVm> PostedLines, double TotalAmount, int Created, IReadOnlyList<string> Errors,
        string? ReceiptId = null, double? ReceiptTotal = null, DateTime? ReceiptAt = null, string? ReceiptKey = null, string? ReceiptNumber = null);

    private bool _tableReady;

    /// <summary>2026-10-15, ревью: ключ идемпотентности документа прихода от поставщика. Живёт до ответа сервера: таймаут —
    /// строки остаются в списке, кассир жмёт «Провести» ещё раз, и тот же приход (тот же поставщик, товары, количества,
    /// цены) уходит с тем же ключом, а не вторым документом с двойным остатком и двойным долгом поставщику.
    /// Новый ключ — после успеха, отказа сервера по существу (4xx) или если состав прихода изменился.
    /// 2026-10-16, ревью: общий PendingIdempotencyKey вместо скопированной логики (то же правило 4xx, кроме 408/429).</summary>
    private readonly PendingIdempotencyKey _pendingReceiptKey = new();

    /// <summary>2026-10-15, ревью: приёмка без поставщика — какой остаток касса записала в товар последним PATCH.
    /// Если ответ потерялся (таймаут), строка осталась в списке, и повторное «Провести» прибавляло количество ещё раз
    /// (остаток читается свежий, уже с прибавкой). Теперь при повторе: остаток на сервере равен записанному — PATCH дошёл,
    /// количество второй раз не прибавляется.
    /// 2026-10-16, ревью: сравнение только с записанным остатком ломалось от любой продажи в это время (остаток уже не
    /// равен ни прежнему, ни записанному) — количество прибавлялось второй раз. Теперь помним и остаток ДО прибавки:
    /// свежий = прежний — PATCH не дошёл, прибавляем; = записанный — дошёл, не прибавляем; иначе исход не понять —
    /// количество НЕ прибавляем, строка остаётся в списке с предупреждением проверить остаток вручную.</summary>
    private sealed record PendingStockPatch(double PreStock, double Target);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ReceivingLineVm, PendingStockPatch> _pendingStockPatches = new();

    /// <summary>2026-10-19, ревью: цена продажи, с которой касса создала новый товар строки. Она уже в карточке — отдельный PATCH
    /// цены после прихода нужен, только если её поправили позже (повтор после обрыва).</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ReceivingLineVm, StrongBox<double>> _createdSalePrice = new();

    /// <summary>2026-10-22 (закупки как в вебе): цена продажи товара строки на сервере до первой попытки прихода — какой ей остаться.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ReceivingLineVm, StrongBox<double>> _priceBefore = new();

    private static ICatalogApiService Api => PosApp.CatalogApi;

    // ------------------------------------------------------------------ 2026-10-25 (ТЗ «оприходование в фоне», Q1): состояние повторов

    /// <summary>Понятный текст вместо английского «The request was canceled due to the configured HttpClient.Timeout…» (TaskCanceledException).</summary>
    public static string NoAnswerText => Tr.T(
        "сервер не ответил вовремя или нет связи — операция будет повторена",
        "сервер өз убагында жооп берген жок же байланыш жок — операция кайталанат",
        "the server did not answer in time or there is no connection — the operation will be retried",
        "sunucu zamanında yanıt vermedi veya bağlantı yok — işlem tekrarlanacak",
        "server o'z vaqtida javob bermadi yoki aloqa yo'q — amal qayta bajariladi");

    private static string VariantsCheckText(string productName) => Tr.T(
        $"{productName}: товар принят, но остатки размеров могли не обновиться — проверьте в «Размеры и цвета».",
        $"{productName}: товар кабыл алынды, бирок өлчөмдөрдүн калдыгы жаңырбай калган болушу мүмкүн — «Өлчөмдөр жана түстөр» бөлүмүн текшериңиз.",
        $"{productName}: received, but the size stock may not have been updated — check “Sizes and colors”.",
        $"{productName}: kabul edildi ancak beden stokları güncellenmemiş olabilir — «Bedenler ve renkler»i kontrol edin.",
        $"{productName}: qabul qilindi, lekin o'lchamlar qoldig'i yangilanmagan bo'lishi mumkin — «O'lchamlar va ranglar»ni tekshiring.");

    private bool PatchTryGet(ReceivingPostState? st, ReceivingLineVm l, out PendingStockPatch patch)
    {
        if (st is null)
            return _pendingStockPatches.TryGetValue(l, out patch!);
        var ok = st.TryGetPatch(l, out var p);
        patch = new PendingStockPatch(p.PreStock, p.Target);
        return ok;
    }

    private void PatchSet(ReceivingPostState? st, ReceivingLineVm l, double preStock, double target)
    {
        if (st is null)
            _pendingStockPatches.AddOrUpdate(l, new PendingStockPatch(preStock, target));
        else
            st.SetPatch(l, preStock, target);
    }

    private void PatchRemove(ReceivingPostState? st, ReceivingLineVm l)
    {
        if (st is null)
            _pendingStockPatches.Remove(l);
        else
            st.RemovePatch(l);
    }

    private bool CreatedPriceTryGet(ReceivingPostState? st, ReceivingLineVm l, out double price)
    {
        if (st is not null)
            return st.TryGetCreatedPrice(l, out price);
        var ok = _createdSalePrice.TryGetValue(l, out var box);
        price = box?.Value ?? 0;
        return ok;
    }

    private void CreatedPriceSet(ReceivingPostState? st, ReceivingLineVm l, double price)
    {
        if (st is null)
            _createdSalePrice.AddOrUpdate(l, new StrongBox<double>(price));
        else
            st.SetCreatedPrice(l, price);
    }

    private bool PriceBeforeTryGet(ReceivingPostState? st, ReceivingLineVm l, out double price)
    {
        if (st is not null)
            return st.TryGetPriceBefore(l, out price);
        var ok = _priceBefore.TryGetValue(l, out var box);
        price = box?.Value ?? 0;
        return ok;
    }

    private void PriceBeforeSet(ReceivingPostState? st, ReceivingLineVm l, double price)
    {
        if (st is null)
            _priceBefore.AddOrUpdate(l, new StrongBox<double>(price));
        else
            st.SetPriceBefore(l, price);
    }

    private static bool IsLineOutcome(ReceivingPostState st, ReceivingLineVm l, string outcome)
    {
        lock (st.Gate)
            return st.LineOutcome.TryGetValue(st.KeyOf(l), out var o) && o == outcome;
    }

    /// <summary>Отказ по строке в приходе из очереди: сеть/таймаут/5xx/429 — «исход неизвестен» (повторим), 4xx — «отказ» (не повторяем сами).</summary>
    private static void NoteLineFailure(ReceivingPostState? st, ReceivingLineVm line, Exception ex)
    {
        line.RefusalCode = ProductRefusals.CodeOf(ex); // 2026-12-05: окно спросит «сохранить всё равно?»
        if (st is null)
            return;
        st.NoteFailure(ex);
        st.SetOutcome(line, IsQueueRetryable(ex) ? "unknown" : "rejected");
        if (ex is OperationCanceledException)
            st.Interrupted = true;
    }

    /// <summary>Приход от поставщика из очереди: если прошлая отправка осталась без ответа (исход неизвестен) — сперва ищем этот приход на
    /// сервере (тот же поставщик, не раньше первой отправки минус 2 мин, тот же набор «товар:количество:цена закупки»); нашли — считаем
    /// проведённым и НЕ шлём второй раз (сервер может не смотреть idempotency_key). Список не прочитали — не шлём, повтор позже.
    /// Иначе — POST с ключом задачи (создаётся и записывается на диск до отправки).</summary>
    private async Task<(bool Ok, string? Id, double? Total, DateTime? At, bool? PriceChanged)> SendReceiptWithStateAsync(ReceivingPostState st, Supplier supplier,
        Dictionary<string, object?> body, List<ReceivingLineVm> ready, List<string> errors, CancellationToken ct)
    {
        if (st.ReceiptOutcome == ReceivingReceiptOutcome.Posted)
            return (true, st.ReceiptId, st.ReceiptTotal, st.ReceiptAt, null);

        if (st.ReceiptOutcome == ReceivingReceiptOutcome.Unknown)
        {
            st.SetStep("сверка прихода с сервером (журнал ключа, список приходов)"); // 2026-12-16
            try
            {
                // 2026-11-06: офлайн-приход — исход неизвестен: сперва спрашиваем журнал идемпотентности сервера по ключу прихода (idempotency/{ключ}/):
                // in_progress — сервер ещё выполняет, ждём (НЕ шлём второй); done — приход уже создан, переходим к дозавершению; failed / не найден — повтор с тем же ключом.
                var verdict = IdempotencyVerdict.Unknown;
                if (st.IdempotencyCheck is { } check && st.ReceiptKey is { Length: > 0 } knownKey)
                    verdict = await check(knownKey, ct).ConfigureAwait(false);
                PosLogger.Log($"Приход из очереди: сверка по ключу {st.ReceiptKey} — {verdict}.", "STOCK");
                if (verdict == IdempotencyVerdict.InProgress)
                {
                    st.LastStatusCode = 0; // как «нет ответа»: очередь подождёт и спросит снова, попытки не тратятся до отказа
                    st.Interrupted = true;
                    errors.Add(Tr.T("Сервер ещё проводит этот приход — подождём и сверим снова.", "Сервер бул кирүүнү дагы өткөрүп жатат — күтүп, кайра салыштырабыз.",
                        "The server is still posting this delivery — we will wait and check again.", "Sunucu bu mal kabulünü hâlâ işliyor — bekleyip tekrar kontrol edeceğiz.",
                        "Server bu kirimni hali o'tkazmoqda — kutib, qayta tekshiramiz."));
                    return (false, null, null, null, null);
                }
                if (await FindPostedReceiptAsync(st, supplier, ready, ct).ConfigureAwait(false) is { } found)
                {
                    PosLogger.Log($"Приход из очереди: приход {found.Id} уже есть на сервере — второй раз не отправляем.", "STOCK");
                    st.MarkPosted(found.Id, found.Total, found.At, found.Number);
                    return (true, found.Id, found.Total, found.At, null);
                }
                if (verdict == IdempotencyVerdict.Done)
                {
                    PosLogger.Log("Приход из очереди: журнал сервера говорит «проведён», но приход в списке не найден — второй раз не отправляем, шаги после прихода доделаем.", "STOCK");
                    st.MarkPosted(null, null, null);
                    return (true, null, null, null, null);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !st.IsStopping(ct))
            {
                st.NoteFailure(ex);
                if (ex is OperationCanceledException)
                    st.Interrupted = true;
                errors.Add(Tr.T("Не удалось проверить, проведён ли приход (повторим): ", "Кабыл алуу өткөрүлгөнүн текшерүү мүмкүн болгон жок (кайталайбыз): ",
                    "Could not check whether the delivery was posted (will retry): ", "Mal kabulünün işlenip işlenmediği kontrol edilemedi (tekrarlanacak): ",
                    "Kirim o'tkazilganini tekshirib bo'lmadi (qayta uriniladi): ") + Msg2(ex));
                return (false, null, null, null, null);
            }
        }

        // 2026-12-07: расход «оплачено сразу» — с названной кассой компании; выбирается до первой отправки и хранится в задаче (повтор — то же тело).
        if (CompanyCashbox.Needed(body))
        {
            if (st.ReceiptOutcome is ReceivingReceiptOutcome.NotSent or ReceivingReceiptOutcome.Rejected)
                st.ExpenseCashboxId = await CompanyCashbox.CurrentIdAsync(ct).ConfigureAwait(false);
            if (st.ExpenseCashboxId is { Length: > 0 } cashbox)
                body["cashbox"] = cashbox;
        }
        var sendKey = st.BeginSend(ready.Select(st.KeyOf));
        body["idempotency_key"] = sendKey;
        if (st.AllowDuplicate)
            body[ReceiptDuplicate.AllowField] = true; // 2026-12-05: кассир подтвердил повторную накладную
        await AddDocumentFieldsAsync(body, sendKey, st, ct).ConfigureAwait(false);
        AppendVariantNotes(body, ready); // 2026-11-20
        AppendCarcassNotes(body, ready); // 2026-11-26: «Выход мяса при приходе»
        // 2026-11-14 (ответ Умара 13.11, П0-2): приход, принятый заметно раньше отправки (без связи), уходит с "offline": true и "received_at" — сервер ставит эту дату в приход,
        // историю закупок, расход из кассы и срок долга поставщику. Время приёма у задачи фиксировано (CreatedAt + поправка часов), поэтому повтор уходит с тем же телом.
        var offlineStamp = ReceivedAtStamp(st);
        if (offlineStamp is not null)
        {
            body["offline"] = true;
            body["received_at"] = offlineStamp;
        }
        st.SetStep("отправка документа прихода (ждём ответ сервера)"); // 2026-12-16
        try
        {
            JsonElement response;
            try
            {
                response = await Api.CreateSupplierReceiptAsync(supplier.Id, body, ct).ConfigureAwait(false);
            }
            catch (ApiException ex) when (ex.StatusCode == 423 && IsShiftClosed(ex) && body.Remove("shift"))
            {
                // Смена прихода уже закрыта (reason=shift_closed): по ответу Умара проводим без смены, тем же ключом (прошлый отказ в журнале ключей не остаётся).
                PosLogger.Log("Приход из очереди: смена закрыта (423 shift_closed) — повтор без поля shift.", "STOCK");
                response = await Api.CreateSupplierReceiptAsync(supplier.Id, body, ct).ConfigureAwait(false);
            }
            var id = Str(response, "id");
            double? total = Num(response, "total_amount") is > 0 and var serverTotal ? serverTotal : null;
            var at = SupplierApiService.Date(Str(response, "created_at") ?? "");
            st.MarkPosted(id, total, at, Str(response, "number_display")); // 2026-11-06 (Б-3): серверный номер — источник истины
            // 2026-10-27 (Б-06 сервера): price_changed в ответе прихода (если сервер его присылает) — нужен, чтобы решить, возвращать ли цену.
            ServerPriceContract.Observe(response);
            LogReceiptPriceEcho(response, ready);
            return (true, id, total, at, ServerPriceContract.PriceChangedOf(response));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !st.IsStopping(ct))
        {
            st.NoteFailure(ex);
            if (ex is OperationCanceledException)
                st.Interrupted = true;
            else if (!IsQueueRetryable(ex))
            {
                DocumentNumbering.Store.Release(DocSeries.Receipt, sendKey); // 2026-10-30: отказ сервера — номер не использован
                if (ReceiptDuplicate.Is(ex)) // 2026-12-05: такая накладная уже есть — запоминаем, какая, и ждём решения кассира
                    lock (st.Gate)
                    {
                        st.Duplicate = ReceiptDuplicate.Parse(ex);
                        st.AllowDuplicate = false;
                    }
                st.MarkRejected();
            }
            errors.Add(Tr.T("Приход от поставщика не проведён: ", "Жеткирүүчүдөн келген товар кабыл алынган жок: ",
                "The supplier delivery was not posted: ", "Tedarikçiden mal kabulü yapılamadı: ",
                "Yetkazib beruvchidan kirim o'tkazilmadi: ") + (ReceiptDuplicate.Is(ex) ? ReceiptDuplicate.Describe(st.Duplicate) : Msg2(ex)));
            return (false, null, null, null, null);
        }
    }

    /// <summary>2026-11-14: время приёма для поля received_at (ISO со смещением) — только если приход принят больше 2 минут назад; иначе null (обычный приход, как раньше).</summary>
    internal static string? ReceivedAtStamp(ReceivingPostState st) =>
        st.ReceivedAt is { } r && DateTime.Now - r > TimeSpan.FromMinutes(2)
            ? new DateTimeOffset(DateTime.SpecifyKind(r, DateTimeKind.Local)).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)
            : null;

    /// <summary>2026-11-14: 423 period_closed с reason=shift_closed — смена закрыта, приход проводят без поля shift.</summary>
    internal static bool IsShiftClosed(ApiException ex) =>
        (ex.Payload is { ValueKind: JsonValueKind.Object } p && p.ToString().Contains("shift_closed", StringComparison.OrdinalIgnoreCase))
        || ex.Message.Contains("shift_closed", StringComparison.OrdinalIgnoreCase);

    /// <summary>2026-11-07 (Б-П1): ответ прихода показывает цену продажи по каждой строке; не совпала с введённой — сервер пересчитал её по карточке (Н-04) и накладная на сервере покажет не то, что ввели.
    /// В журнал — одна строка; окна накладной тогда берут цену и наценку из журнала кассы (ReceiptPriceView).</summary>
    private static void LogReceiptPriceEcho(JsonElement response, IReadOnlyList<ReceivingLineVm> ready)
    {
        try
        {
            if (response.ValueKind != JsonValueKind.Object || !response.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return;
            var ignored = 0;
            foreach (var item in items.EnumerateArray())
            {
                var pid = Str(item, "product_id") ?? Str(item, "product");
                var line = ready.FirstOrDefault(l => string.Equals(l.ProductId, pid, StringComparison.OrdinalIgnoreCase));
                if (line is { SalePrice: > 0 } && Num(item, "sale_price") is > 0 and var echoed && Math.Abs(echoed - line.SalePrice) > 0.004)
                    ignored++;
            }
            if (ignored > 0)
                PosLogger.Log($"PRICE_SYNC: сервер записал в строки прихода цену продажи, отличную от введённой ({ignored} стр.) — накладная покажет цену из журнала кассы.", "PRICE_SYNC");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"PRICE_SYNC: ответ прихода не разобран ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>2026-11-20 («в один товар и доп. штрихкоды»): сервер остаток по доп. штрихкодам не делит (поле alternate_barcodes — только код, название и «штук в упаковке»), поэтому у объединённого
    /// товара накладной (вкусы) приход идёт одной строкой на сумму вариантов, а разбивка — «Асу: Клубничный 10, Лимонный 5» — дописывается в комментарий документа прихода. Тело то же при повторе (строки те же).</summary>
    private static void AppendVariantNotes(Dictionary<string, object?> body, IEnumerable<ReceivingLineVm> lines)
    {
        var notes = lines.Select(l => l.VariantNote).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList();
        if (notes.Count == 0)
            return;
        var text = Tr.T("по вкусам: ", "даамдар боюнча: ", "by flavor: ", "tatlara göre: ", "ta'mlar bo'yicha: ") + string.Join("; ", notes);
        // 2026-11-21 (ответ Умара): comment прихода сохраняется на сервере, до 2000 знаков — разбивка вкусов режется на 1500 (было 600), весь комментарий — на 2000.
        if (text.Length > 1500)
            text = text[..1500] + "…";
        var comment = body.TryGetValue("comment", out var old) && old is string s && s.Length > 0 ? s + "; " + text : text;
        body["comment"] = comment.Length > 2000 ? comment[..1999] + "…" : comment;
    }

    /// <summary>2026-11-26 («Выход мяса при приходе», просьба владельца): у строк, принятых с выходом, в примечание документа прихода (comment) добавляется «Брутто 300 кг, выход 75 %, отходы 75 кг»;
    /// строк с выходом несколько — с названием товара («Говядина: Брутто …; Баранина: Брутто …»). Сервер хранит comment до 2000 знаков — режем так же, как у вкусов. Приход без поставщика документа не создаёт — там примечания нет.</summary>
    internal static void AppendCarcassNotes(Dictionary<string, object?> body, IEnumerable<ReceivingLineVm> lines)
    {
        var withNote = lines.Where(l => !string.IsNullOrWhiteSpace(l.CarcassNote)).ToList();
        if (withNote.Count == 0)
            return;
        var text = string.Join("; ", withNote.Select(l => withNote.Count > 1 && !string.IsNullOrWhiteSpace(l.ProductName) ? l.ProductName.Trim() + ": " + l.CarcassNote.Trim() : l.CarcassNote.Trim()));
        if (text.Length > 1500)
            text = text[..1500] + "…";
        var comment = body.TryGetValue("comment", out var old) && old is string s && s.Length > 0 ? s + "; " + text : text;
        body["comment"] = comment.Length > 2000 ? comment[..1999] + "…" : comment;
    }

    /// <summary>2026-10-30 (нумерация закупок): номер документа и номер накладной поставщика уходят с приходом в служебном комментарии
    /// («№ ПР-2026-000123; накладная поставщика: 45 от 29.10.2026») и, на будущее, в document_number / document_date (сервер лишние поля пропускает).
    /// Номер резервируется по ключу прихода: повтор отправки получает тот же. Нет связи для сверки истории — номер временный («ПР-2026-ч5»),
    /// в комментарий он не пишется и заменяется постоянным при следующей отправке.</summary>
    private async Task AddDocumentFieldsAsync(Dictionary<string, object?> body, string key, ReceivingPostState? st, CancellationToken ct)
    {
        try
        {
            var store = DocumentNumbering.Store;
            var settings = store.Settings;
            var res = await store.ReserveAsync(DocSeries.Receipt, key,
                async (page, limit, token) => SupplierApiService.ParseDocPage(await Api.ListSupplierReceiptsAsync(page, limit, token).ConfigureAwait(false), DocSeries.Receipt, settings), ct)
                .ConfigureAwait(false);
            var text = store.Format(res);
            if (st is not null)
                lock (st.Gate)
                    st.DocNumber = text;
            var parts = new List<string>();
            if (!res.Draft)
                parts.Add("№ " + text);
            AddSupplierDocParts(body, st, parts);
            if (parts.Count > 0)
                body["comment"] = string.Join("; ", parts);
            PosLogger.Log($"Закупки: приходу присвоен номер {text}{(res.Draft ? " (временный, нет сверки с историей сервера)" : "")}.", "STOCK");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Номер — служебная пометка: сбой нумерации приход не блокирует.
            PosLogger.Log($"Закупки: номер прихода не присвоен ({ex.Message}).", "WARNING");
            // 2026-11-26 (стресс-тест): раньше при сбое нумерации вместе с номером терялись № накладной поставщика и № ЭСФ — приход уходил без них.
            if (!body.ContainsKey("comment"))
            {
                var parts = new List<string>();
                try
                {
                    AddSupplierDocParts(body, st, parts);
                }
                catch (Exception inner) when (inner is not OperationCanceledException)
                {
                    PosLogger.Log($"Закупки: № накладной/ЭСФ не добавлены ({inner.Message}).", "WARNING");
                }
                if (parts.Count > 0)
                    body["comment"] = string.Join("; ", parts);
            }
        }
    }

    /// <summary>Накладная поставщика, № ЭСФ и пометка офлайн-прихода — в служебный комментарий и отдельные поля тела прихода (не зависят от нумерации документа).</summary>
    internal static void AddSupplierDocParts(Dictionary<string, object?> body, ReceivingPostState? st, List<string> parts)
    {
        if (st?.SupplierDocNumber is { Length: > 0 } supplierNo)
        {
            parts.Add("накладная поставщика: " + supplierNo + (st.SupplierDocDate is { } d ? " от " + d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : ""));
            body["document_number"] = supplierNo;
            if (st.SupplierDocDate is { } dd)
                body["document_date"] = dd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        // 2026-11-26 (ТОП-15 п. 4): номер ЭСФ поставщика — в комментарий прихода (читается обратно DocumentNumberingCore.EsfFromText) и в поле esf_number на будущее (сервер лишние поля пропускает).
        if (st?.EsfNumber is { Length: > 0 } esf)
        {
            parts.Add("ЭСФ №: " + esf);
            body["esf_number"] = esf;
        }
        // 2026-12-04 (В12): комментарий кассира к приходу.
        if (st?.UserComment is { Length: > 0 } note)
        {
            parts.Add("комментарий: " + note);
            // 2026-12-07: у прихода на сервере появился признак консигнации; метка в комментарии остаётся (старые кассы и сайт).
            if (ConsignmentRules.HasMarker(note))
                body["consignment"] = true;
        }
        // 2026-11-06: офлайн-приход — сервер сам ставит дату документа (поля «время прихода» в POST suppliers/{id}/receipt/ нет, вопрос Умару), поэтому настоящее время
        // приёма сохраняем в комментарии документа. Пометка считается один раз на ключ — повтор уходит с тем же телом.
        if (st?.GetOrMakeDelayNote(DateTime.Now) is { } delayNote)
            parts.Add(delayNote);
    }

    /// <summary>Сбой, после которого очередь повторит попытку: исход неизвестен (сеть, таймаут, 5xx, 408, 429) или нет входа (401 — ждём вход).</summary>
    private static bool IsQueueRetryable(Exception ex) => PendingIdempotencyKey.IsOutcomeUnknown(ex) || ex is ApiException { StatusCode: 401 };

    // 2026-10-29: типичные отказы сервера (например «не более 3 цифры после запятой») — понятным текстом (ReceivingServerMessages).
    private static string Msg2(Exception ex) => IsNoAnswer(ex) ? NoAnswerText : ReceivingServerMessages.Describe(ex);

    /// <summary>Таймаут, обрыв, нет связи — один понятный текст вместо английского «The request was canceled due to the configured HttpClient.Timeout…».</summary>
    private static bool IsNoAnswer(Exception ex) => ex is OperationCanceledException or System.Net.Http.HttpRequestException or IOException or TimeoutException;

    private async Task<(string? Id, double? Total, DateTime? At, string? Number)?> FindPostedReceiptAsync(ReceivingPostState st, Supplier supplier,
        List<ReceivingLineVm> ready, CancellationToken ct)
    {
        string Sig(string? product, double qty, double price) =>
            product + ":" + qty.ToString("0.###", CultureInfo.InvariantCulture) + ":" + price.ToString("0.####", CultureInfo.InvariantCulture); // 2026-11-02: закупка до 4 знаков
        var wanted = ready.Select(l => Sig(l.ProductId, l.Quantity, l.PurchasePrice)).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var since = (st.ReceiptFirstSentUtc ?? DateTime.UtcNow).ToLocalTime().AddMinutes(-2);
        for (var page = 1; page <= 3; page++)
        {
            var data = await Api.ListSupplierReceiptsAsync(page, 50, ct).ConfigureAwait(false);
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("results", out var receipts) || receipts.ValueKind != JsonValueKind.Array)
                break;
            foreach (var receipt in receipts.EnumerateArray())
            {
                var id = Str(receipt, "id");
                if (id is null || st.ReceiptClaimed?.Invoke(id) == true)
                    continue;
                // 2026-12-05: уже существовавшую накладную (о ней сказал receipt_duplicate) не принимаем за свою повторную отправку.
                if (string.Equals(id, st.Duplicate?.ReceiptId, StringComparison.OrdinalIgnoreCase))
                    continue;
                var supplierId = Str(receipt, "supplier") ?? Str(receipt, "supplier_id");
                var supplierName = Str(receipt, "supplier_name");
                var ours = supplierId is not null
                    ? string.Equals(supplierId, supplier.Id, StringComparison.OrdinalIgnoreCase)
                    : supplierName is null || string.Equals(supplierName.Trim(), supplier.Name.Trim(), StringComparison.CurrentCultureIgnoreCase);
                if (!ours || SupplierApiService.Date(Str(receipt, "created_at") ?? "") is not { } at || at < since)
                    continue;
                if (!receipt.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                    continue;
                var have = items.EnumerateArray()
                    .Select(i => Sig(Str(i, "product_id") ?? Str(i, "product"), Num(i, "qty"), Num(i, "purchase_price")))
                    .OrderBy(x => x, StringComparer.Ordinal).ToList();
                if (have.SequenceEqual(wanted, StringComparer.Ordinal))
                    return (id, Num(receipt, "total_amount") is > 0 and var total ? total : null, at, Str(receipt, "number_display"));
            }
            if (!data.TryGetProperty("next", out var next) || next.ValueKind != JsonValueKind.String)
                break;
        }
        return null;
    }

    // ------------------------------------------------------------------ поставщики

    public async Task<List<Supplier>> LoadSuppliersAsync(CancellationToken ct = default) => (await LoadSuppliersWithSourceAsync(ct).ConfigureAwait(false)).Suppliers;

    /// <summary>2026-11-28 (владелец: «если интернет пропал, поставщики не грузятся»): список поставщиков и, если он взят из сохранённой копии (нет связи), — время этой копии (null — свежий, с сервера).
    /// Политика одна на все окна (<see cref="SuppliersLoadPolicy"/>): при любом сбое сервера — копия сразу (не ждём сеть дольше 8 с), копии нет — ошибка. Успешный список ещё и пишется
    /// в прежнюю память приёмки (suppliers-cache.json), как и раньше.</summary>
    public async Task<(List<Supplier> Suppliers, DateTimeOffset? CachedAt)> LoadSuppliersWithSourceAsync(CancellationToken ct = default)
    {
        // 2026-11-06 (баг 3 журнала клиента): сессия уже объявлена недействительной — на сервер не ходим (раньше 11 запросов за 2 с, каждый с отказом и записью в журнал):
        // берём сохранённый список, а без него — понятный отказ «Сессия недействительна»; в журнал — раз в 10 минут.
        if (SessionExpiryMonitor.IsExpired)
        {
            SessionExpiryMonitor.LogOnce("suppliers-list", "Поставщики: сессия недействительна — запрос списка не отправляю, беру сохранённый (если есть).");
            if (SuppliersSnapshotStore.Load() is { Items.Count: > 0 } offline)
                return (offline.Items.Select(ToSupplier).ToList(), offline.SavedAt);
            throw new ApiException(NurMarketApiClient.AuthInvalidHintRu, 401);
        }
        // 2026-11-06: офлайн-приход — список поставщиков запоминается на диск (по компании); без связи окно приёма берёт последний удачный, а не падает.
        // 2026-11-28: при ЛЮБОМ отказе (нет сети, таймаут 8 с, 4xx/5xx, 401, «предохранитель») — сохранённая копия (SuppliersLoadPolicy); нет копии — ошибка, как раньше.
        var load = await SuppliersLoadPolicy.LoadAsync(LoadSupplierInfosFromServerAsync, ct).ConfigureAwait(false);
        var list = load.Items.Select(ToSupplier).ToList();
        if (!load.FromCache)
            SaveSuppliersCache(list);
        return (list, load.CachedAt);
    }

    private static Supplier ToSupplier(SupplierInfo s) =>
        new(s.Id, s.Name, string.IsNullOrWhiteSpace(s.Inn) ? null : s.Inn, string.IsNullOrWhiteSpace(s.Phone) ? null : s.Phone);

    /// <summary>2026-11-06 (живой тест, Б-5): сохранённый список поставщиков этой компании (память кассы) для окон, у которых свой запрос списка («Закупки»); null — списка нет.</summary>
    public static List<Supplier>? CachedSuppliers() => LoadSuppliersCache() is { Count: > 0 } list ? list : null;

    /// <summary>2026-11-06 (Б-5): окно «Закупки» загрузило список поставщиков своим запросом — запоминаем его в память кассы, чтобы без интернета приём не оставался с пустым списком.</summary>
    public static void RememberSuppliers(IEnumerable<SupplierInfo> suppliers) =>
        SaveSuppliersCache(suppliers.Where(s => !string.IsNullOrWhiteSpace(s.Id) && !string.IsNullOrWhiteSpace(s.Name))
            .Select(s => new Supplier(s.Id, s.Name, string.IsNullOrWhiteSpace(s.Inn) ? null : s.Inn, string.IsNullOrWhiteSpace(s.Phone) ? null : s.Phone)).ToList());

    internal static string SuppliersCachePath => Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "suppliers-cache.json"); // 2026-11-28: internal — читает SuppliersSnapshotStore

    private sealed class SuppliersCacheFile
    {
        public string CompanyId { get; set; } = "";
        public List<Supplier> Items { get; set; } = new();
    }

    /// <summary>2026-11-06 (Б-5): настоящий id компании для файла памяти. LastCompany может быть ещё не загружен (раньше в файл писалось пусто) — тогда берём компанию из ключа данных
    /// аккаунта («c:{id}», его ставит AccountDataIsolation), чтобы список чужой компании не показался после смены аккаунта.</summary>
    internal static string CurrentCompanyId() // 2026-11-28: internal — общий id компании для SuppliersSnapshotStore
    {
        var id = CompanyInfoService.LastCompany?.Id ?? "";
        if (id.Length > 0)
            return id;
        var key = UserPreferences.Instance.LastDataAccountKey ?? "";
        var at = key.LastIndexOf("c:", StringComparison.Ordinal);
        return at >= 0 ? key[(at + 2)..].Trim() : "";
    }

    private static void SaveSuppliersCache(List<Supplier> list)
    {
        try
        {
            if (list.Count == 0)
                return;
            Directory.CreateDirectory(Path.GetDirectoryName(SuppliersCachePath)!);
            AtomicFile.WriteAllTextWithRetry(SuppliersCachePath, JsonSerializer.Serialize(new SuppliersCacheFile { CompanyId = CurrentCompanyId(), Items = list }));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Поставщики: список не сохранён на диск ({ex.Message}).", "WARNING");
        }
    }

    private static List<Supplier>? LoadSuppliersCache()
    {
        try
        {
            if (!File.Exists(SuppliersCachePath))
                return null;
            var file = JsonSerializer.Deserialize<SuppliersCacheFile>(File.ReadAllText(SuppliersCachePath));
            var company = CurrentCompanyId();
            // Старые записи с пустой компанией (до этой правки) читаем для текущей компании; чужую — нет (при смене компании файл ещё и уносится в карантин: CompanyStoreRegistry).
            if (file is null || (file.CompanyId.Length > 0 && company.Length > 0 && !string.Equals(file.CompanyId, company, StringComparison.OrdinalIgnoreCase)))
                return null; // чужая компания — не показываем
            return file.Items;
        }
        catch
        {
            return null;
        }
    }

    // 2026-11-28: отдаёт SupplierInfo со всеми реквизитами (раньше — укороченный Supplier): полная копия для SuppliersSnapshotStore; разбор строки — тот же, что у «Поставщиков» (ParseSupplier:
    // название — full_name, иначе name, llc, телефон).
    private async Task<List<SupplierInfo>> LoadSupplierInfosFromServerAsync(CancellationToken ct)
    {
        var data = await Api.ListSuppliersAsync(ct).ConfigureAwait(false);
        var rows = data.ValueKind == JsonValueKind.Array
            ? data.EnumerateArray()
            : data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array
                ? r.EnumerateArray()
                : default;

        var list = new List<SupplierInfo>();
        foreach (var row in rows)
            if (SupplierApiService.ParseSupplier(row) is { } info && !string.IsNullOrWhiteSpace(info.Id) && !string.IsNullOrWhiteSpace(info.Name))
                list.Add(info);

        return list.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>2026-10-20, владелец: «+ Новый поставщик» в карточке товара — создаёт поставщика в NurCRM (clients/, type=suppliers,
    /// как сайт). Возвращает созданного (id из ответа сервера); null — сервер не вернул id.</summary>
    public async Task<Supplier?> CreateSupplierAsync(string name, string phone, CancellationToken ct = default)
    {
        var row = await Api.CreateSupplierAsync(name, phone, ct).ConfigureAwait(false);
        var id = Str(row, "id");
        if (string.IsNullOrWhiteSpace(id))
            return null;
        return new Supplier(id!, (Str(row, "full_name") ?? name).Trim(), Str(row, "inn")?.Trim(), (Str(row, "phone") ?? phone).Trim());
    }

    /// <summary>2026-10-19: поставщик из списка NurCRM, похожий на распознанного в накладной: сначала по ИНН (цифры совпали), затем
    /// по названию без кавычек и формы (ОсОО, ООО, ИП…). Только предложение — выбирает владелец. null — похожего нет.</summary>
    public static Supplier? MatchSupplier(IEnumerable<Supplier> suppliers, string? name, string? inn)
    {
        var list = suppliers.Where(s => !string.IsNullOrEmpty(s.Id)).ToList();
        var innDigits = new string((inn ?? "").Where(char.IsDigit).ToArray());
        if (innDigits.Length >= 6 && list.FirstOrDefault(s => new string((s.Inn ?? "").Where(char.IsDigit).ToArray()) == innDigits) is { } byInn)
            return byInn;
        var key = SupplierNameKey(name);
        if (key.Length < 3)
            return null;
        return list.FirstOrDefault(s => SupplierNameKey(s.Name) == key)
               ?? (list.Where(s => SupplierNameKey(s.Name) is { Length: >= 4 } k && (k.Contains(key, StringComparison.Ordinal) || key.Contains(k, StringComparison.Ordinal)))
                   .Take(2).ToList() is { Count: 1 } one ? one[0] : null);
    }

    /// <summary>2026-10-19: название поставщика для сверки — без регистра, кавычек, знаков и организационно-правовой формы.</summary>
    public static string SupplierNameKey(string? name)
    {
        // 2026-10-31: «L.T.D.» / «L.L.C.» (буквы через точки) схлопываются в «ltd» / «llc», а форма «OcOO» (латинские O и c, как её читает ИИ с фото) —
        // в «осоо»: раньше такие слова не отбрасывались и поставщик из накладной не находился в списке.
        var lower = System.Text.RegularExpressions.Regex.Replace((name ?? "").ToLowerInvariant().Replace('ё', 'е'), @"(?<=\b\p{L})\.(?=\p{L}\b)", "");
        static string Fold(string w) => w.Replace('o', 'о').Replace('c', 'с').Replace('a', 'а').Replace('p', 'р').Replace('e', 'е').Replace('x', 'х').Replace('k', 'к');
        var words = System.Text.RegularExpressions.Regex.Split(lower, @"[^\p{L}\p{N}]+")
            .Where(w => w.Length > 0 && Fold(w) is not ("осоо" or "ооо" or "оао" or "зао" or "ао" or "пао" or "ип" or "чп" or "тоо" or "фх") && w is not ("llc" or "ltd"))
            .ToList();
        return string.Join(" ", words);
    }

    /// <summary>2026-10-19: итог проведения для кассира — тот же текст у «Приёмки» склада и закупки по скану накладной.</summary>
    public static string SummaryText(PostResult result)
    {
        var summary = Tr.T($"Принято позиций: {result.PostedLines.Count} на {result.TotalAmount:0.##} сом.",
            $"Кабыл алынды: {result.PostedLines.Count} позиция, {result.TotalAmount:0.##} сом.",
            $"Received {result.PostedLines.Count} items worth {result.TotalAmount:0.##} som.",
            $"Kabul edildi: {result.PostedLines.Count} kalem, {result.TotalAmount:0.##} som.",
            $"Qabul qilingan pozitsiyalar: {result.PostedLines.Count}, jami {result.TotalAmount:0.##} so'm.");
        if (result.Created > 0)
            summary += " " + Tr.T($"Новых товаров создано: {result.Created}.", $"Жаңы товар түзүлдү: {result.Created}.",
                $"New products created: {result.Created}.", $"Oluşturulan yeni ürün: {result.Created}.",
                $"Yaratilgan yangi mahsulotlar: {result.Created}.");
        return summary;
    }

    // ------------------------------------------------------------------ скан

    /// <summary>Строка приёмки по штрихкоду: свой склад (сначала локальный каталог, он мгновенный,
    /// потом сервер — вдруг товар добавили на сайте минуту назад), общая база CRM, неизвестный.</summary>
    public async Task<ReceivingLineVm> LookupAsync(string barcode, double quantity, CancellationToken ct = default)
    {
        var code = barcode.Trim();

        // 2026-10-21: этот компьютер — тем же поиском, что касса (ProductCodeLookup: штрихкод в базе кассы, id, доп.
        // штрихкод пока индекс не прогрет, размер, артикул), без весовой этикетки (склад не находит товар по скану).
        var tile = ProductCodeLookup.FindLocal(code, allowWeightLabel: false)?.Product;
        if (tile is not null)
        {
            LogScan(code, "база кассы", $"товар {tile.Id}");
            return FromTile(tile, quantity);
        }

        // 2026-11-06: офлайн-приход — связи нет: сервер не спрашиваем (раньше каждый скан ждал таймаут запроса до 55 с). Неизвестный штрихкод встаёт как новый товар,
        // приход сохранится в очередь; если товар на самом деле есть на складе — сервер отклонит дубль штрихкода, и приход покажет «Требует внимания».
        if (BackgroundReceivingQueue.NoConnectionNow)
        {
            LogScan(code, "нет связи", "неизвестно");
            return new ReceivingLineVm { Barcode = code, ProductName = "", Source = ReceivingSource.Unknown, Quantity = quantity };
        }

        var forms = ProductCodeLookup.Candidates(code);
        try
        {
            var product = await Api.FindWarehouseProductByBarcodeAsync(code, ct).ConfigureAwait(false);
            // 2026-11-11 (владелец: «многие товары показывает как ВЕСОВОЙ»): сервер по коду «20…29» мог вернуть ЧУЖОЙ товар (весовой по PLU внутри кода).
            // Берём товар склада, только если у него именно этот штрихкод (основной или дополнительный), иначе ответ отбрасываем и ищем дальше.
            if (product is { } other && !ServerAnswerHasCode(other, forms, requireField: true))
            {
                LogScan(code, "склад на сервере", $"отброшен товар {Str(other, "id") ?? "?"} — у него другой штрихкод");
                product = null;
            }
            if (product is { } p)
            {
                LogScan(code, "склад на сервере", $"товар {Str(p, "id") ?? "?"}");
                var price = Num(p, "price");
                var purchase = Num(p, "purchase_price");
                var name = Str(p, "name") ?? code;
                var unit = Str(p, "unit") ?? "шт";
                return new ReceivingLineVm
                {
                    ProductId = Str(p, "id"),
                    Barcode = Str(p, "barcode") ?? code,
                    ProductName = name,
                    Unit = unit,
                    OriginalName = name,
                    OriginalUnit = unit,
                    Source = ReceivingSource.Warehouse,
                    StockBefore = Num(p, "quantity"),
                    Quantity = quantity,
                    PurchasePrice = purchase,
                    SalePrice = price,
                    OriginalPurchasePrice = purchase,
                    OriginalSalePrice = price,
                    OriginalMarkupPercent = Num(p, "markup_percent"),
                };
            }

            var global = await Api.FindGlobalProductByBarcodeAsync(code, ct).ConfigureAwait(false);
            // 2026-10-03: UPC-A из сканера (12 цифр) ↔ EAN-13 с нулём в общей базе — см. BarcodeForms.
            if (global is null && BarcodeForms.Alternate(code) is { } alternate)
                global = await Api.FindGlobalProductByBarcodeAsync(alternate, ct).ConfigureAwait(false);
            // 2026-11-11: и из общей базы — только товар с этим штрихкодом (поля штрихкода в ответе нет — ответ на точный запрос по коду принимаем).
            if (global is { } otherGlobal && !ServerAnswerHasCode(otherGlobal, forms, requireField: false))
            {
                LogScan(code, "общая база NurCRM", "отброшен ответ — другой штрихкод");
                global = null;
            }
            if (global is { } g)
            {
                LogScan(code, "общая база NurCRM", "найден");
                var fromBase = new ReceivingLineVm
                {
                    Barcode = Str(g, "barcode") ?? code,
                    ProductName = Str(g, "name") ?? "",
                    Source = ReceivingSource.GlobalBase,
                    Quantity = quantity,
                };
                GlobalProducts.GlobalProductFields.ApplyTo(fromBase, g); // 2026-12-04: категория и единица общей базы, если есть в ответе
                return fromBase;
            }
        }
        catch (AmbiguousBarcodeException)
        {
            // 2026-11-11 (ответ Умара): один штрихкод у нескольких товаров — НЕ «новый товар» и не случайный: окно показывает понятное сообщение, строки не добавляет.
            LogScan(code, "склад на сервере", "неоднозначный штрихкод (у нескольких товаров)");
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Нет связи — не повод терять скан: строка встанет как новая, и название можно
            // вписать руками. При проведении сервер всё равно ещё раз увидит штрихкод.
            PosLogger.Log($"Приёмка: поиск штрихкода {MaskCode(code)} на сервере не удался: {ex.Message}", "WARNING");
        }

        LogScan(code, "нигде не найден", "неизвестно (новый товар)");
        return new ReceivingLineVm
        {
            Barcode = code,
            ProductName = "",
            Source = ReceivingSource.Unknown,
            Quantity = quantity,
        };
    }

    /// <summary>2026-11-11: штрихкод в журнале — без середины («46…11»), чтобы журнал не хранил полные коды.</summary>
    public static string MaskCode(string? code)
    {
        var c = (code ?? "").Trim();
        return c.Length <= 4 ? new string('*', c.Length) : c[..2] + new string('*', c.Length - 4) + c[^2..];
    }

    /// <summary>2026-11-11 (владелец: «криво работает определение штрихкодов»): запись в журнал о каждом скане приёмки — код (маска), путь решения, результат. Без персональных данных.</summary>
    public static void LogScan(string code, string path, string result) =>
        PosLogger.Log($"Приёмка: скан {MaskCode(code)} → {path} → {result}.", "STOCK");

    /// <summary>2026-11-11: у товара из ответа сервера именно этот штрихкод — основной («barcode») или среди дополнительных («alternate_barcodes»: строки или объекты с «barcode»).
    /// <paramref name="requireField"/> = false — если штрихкода в ответе нет вовсе, ответ принимается (общая база отвечает на точный запрос по коду).</summary>
    public static bool ServerAnswerHasCode(JsonElement product, IReadOnlyCollection<string> forms, bool requireField)
    {
        if (product.ValueKind != JsonValueKind.Object)
            return false;
        var any = false;
        bool Match(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;
            any = true;
            return forms.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase);
        }
        if (product.TryGetProperty("barcode", out var main) && main.ValueKind == JsonValueKind.String && Match(main.GetString()))
            return true;
        if (product.TryGetProperty("alternate_barcodes", out var alts) && alts.ValueKind == JsonValueKind.Array)
            foreach (var a in alts.EnumerateArray())
            {
                var value = a.ValueKind == JsonValueKind.String ? a.GetString()
                    : a.ValueKind == JsonValueKind.Object && a.TryGetProperty("barcode", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null;
                if (Match(value))
                    return true;
            }
        return !requireField && !any;
    }

    /// <summary>2026-11-11 (разбор «Кыргызстанские штрихкоды», п. 4): ответ сервера по штрихкоду — только если в нём именно этот код (основной или доп., формы — ProductCodeLookup.Candidates),
    /// иначе null. Для карточки товара, массовой загрузки, фоновых новых товаров и проверки «товар уже есть» — чтобы чужой товар не подставлялся и не считался найденным.</summary>
    public static JsonElement? OnlyIfHasCode(JsonElement? answer, string? code, bool requireField)
    {
        if (answer is not { } a)
            return null;
        if (ServerAnswerHasCode(a, ProductCodeLookup.Candidates(code), requireField))
            return a;
        PosLogger.Log($"Штрихкод {MaskCode(code)}: ответ сервера отброшен — у товара {Str(a, "id") ?? "?"} другой штрихкод.", "CATALOG");
        return null;
    }

    public static ReceivingLineVm FromTile(NurMarketKassa.Models.Pos.CatalogProductTileVm tile, double quantity)
    {
        var price = LocalCartService.ParsePrice(tile.PriceLine ?? "");
        var unit = string.IsNullOrWhiteSpace(tile.Unit) ? "шт" : tile.Unit!;
        return new ReceivingLineVm
        {
            ProductId = tile.Id,
            Barcode = tile.Barcode ?? "",
            ProductName = tile.Title,
            Unit = unit,
            OriginalName = tile.Title,
            OriginalUnit = unit,
            Source = ReceivingSource.Warehouse,
            StockBefore = tile.Quantity,
            Quantity = quantity,
            PurchasePrice = tile.PurchasePrice,
            SalePrice = price,
            OriginalPurchasePrice = tile.PurchasePrice,
            OriginalSalePrice = price,
            OriginalMarkupPercent = tile.MarkupPercent,
        };
    }

    // ------------------------------------------------------------------ проведение

    /// <summary>Проверка перед проведением: названия у новых товаров, количество и обе цены.
    /// Пустой список — можно проводить.
    /// 2026-11-06: <paramref name="requireSalePrice"/> = false — экран сам спросит цены окном «У N позиций нет цены продажи» (ReceivingPricing.MissingSalePrice) и разрешит
    /// «Оставить без цены»; тогда отсутствие цены продажи не ошибка (цена товара не трогается). По умолчанию true — как раньше (массовые загрузки, сканирование).</summary>
    public static List<string> Validate(IReadOnlyList<ReceivingLineVm> lines, bool requireSalePrice = true)
    {
        var problems = new List<string>();
        var newBarcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            // Строка «+ Новый товар» может быть без штрихкода — тогда в сообщении нечем её назвать.
            var label = string.IsNullOrWhiteSpace(line.Barcode)
                ? Tr.T("новый товар", "жаңы товар", "new product", "yeni ürün", "yangi mahsulot")
                : line.Barcode;
            var name = string.IsNullOrWhiteSpace(line.ProductName) ? label : line.ProductName;
            if (string.IsNullOrWhiteSpace(line.ProductName) && !line.IsNew)
                // 2026-11-09: название товара склада можно править, но пустым оно быть не может (в окнах прежнее возвращается само — это страховка).
                problems.Add(Tr.T($"{label}: название товара не может быть пустым",
                    $"{label}: товардын аты бош болбошу керек", $"{label}: the product name cannot be empty",
                    $"{label}: ürün adı boş olamaz", $"{label}: mahsulot nomi bo'sh bo'lmasligi kerak"));
            else if (string.IsNullOrWhiteSpace(line.ProductName))
                problems.Add(Tr.T($"{label}: впишите название нового товара",
                    $"{label}: жаңы товардын атын жазыңыз", $"{label}: enter a name for the new product",
                    $"{label}: yeni ürünün adını girin", $"{label}: yangi mahsulot nomini kiriting"));

            // Штрихкод, вписанный руками у нового товара, не должен совпасть с уже существующим —
            // иначе на складе появятся два товара с одним кодом (2026-09-26).
            if (line.IsNew && !string.IsNullOrWhiteSpace(line.Barcode))
            {
                if (!newBarcodes.Add(line.Barcode))
                    problems.Add(Tr.T($"{name}: штрихкод {line.Barcode} встречается в приёмке дважды",
                        $"{name}: {line.Barcode} штрихкоду кабыл алууда эки жолу кездешет", $"{name}: barcode {line.Barcode} appears twice in this receiving",
                        $"{name}: barkod {line.Barcode} mal kabulde iki kez geçiyor", $"{name}: {line.Barcode} shtrix-kodi qabul qilishda ikki marta uchraydi"));
                // 2026-10-19, ревью: товар строки уже создан прошлой попыткой (ProductId задан, ответ на приход потерялся) — после
                // обновления каталога его штрихкод находит ЭТОТ же товар: это не чужой товар, а приход к нему (повтор не блокируем).
                else if (line.Source is ReceivingSource.Unknown or ReceivingSource.Internet // 2026-11-09: «Из интернета» — тоже новый товар без своей карточки
                         && CatalogCacheService.Products.FirstOrDefault(p =>
                             string.Equals(p.Barcode, line.Barcode, StringComparison.OrdinalIgnoreCase)
                             && !string.Equals(p.Id, line.ProductId, StringComparison.OrdinalIgnoreCase)) is { } owner
                         && string.IsNullOrWhiteSpace(line.ProductId))
                    problems.Add(Tr.T($"{name}: штрихкод {line.Barcode} уже есть у товара «{owner.Title}» — отсканируйте его, чтобы принять",
                        $"{name}: {line.Barcode} штрихкоду «{owner.Title}» товарында мурунтан бар — кабыл алуу үчүн аны сканерлеңиз",
                        $"{name}: barcode {line.Barcode} already belongs to “{owner.Title}” — scan that product to receive it",
                        $"{name}: barkod {line.Barcode} zaten «{owner.Title}» ürününde var — kabul etmek için o ürünü okutun",
                        $"{name}: {line.Barcode} shtrix-kodi «{owner.Title}» mahsulotida allaqachon bor — qabul qilish uchun uni skanerlang"));
            }
            // 2026-10-06 (О-70): количество строки с размерами — сумма по размерам; поправили руками — пусть откроют «Размеры».
            if (line.VariantQuantities is { Count: > 0 } && Math.Abs(line.Quantity - line.VariantTotal) > 0.0005)
                problems.Add(Tr.T($"{name}: принято {line.Quantity:0.###}, а по размерам {line.VariantTotal:0.###} — поправьте в колонке «Размеры»",
                    $"{name}: {line.Quantity:0.###} кабыл алынды, ал эми өлчөмдөр боюнча {line.VariantTotal:0.###} — «Өлчөмдөр» тилкесинде оңдоңуз",
                    $"{name}: received {line.Quantity:0.###}, but {line.VariantTotal:0.###} by size — fix it in the “Sizes” column",
                    $"{name}: {line.Quantity:0.###} kabul edildi, bedenlere göre {line.VariantTotal:0.###} — «Bedenler» sütununda düzeltin",
                    $"{name}: {line.Quantity:0.###} qabul qilindi, o'lchamlar bo'yicha {line.VariantTotal:0.###} — «O'lchamlar» ustunida tuzating"));
            // 2026-10-31 («Не округляй»): больше 3 знаков после запятой не округляем молча — строку не проводим, пока не исправят.
            if (ReceivingLineVm.QuantityTooPrecise(line.Quantity))
                problems.Add($"{name}: {ReceivingLineVm.QuantityPrecisionText}");
            // 2026-11-07 («Принять упаковками»): режим включён, а сколько штук в упаковке — не указано: штуки и цену за штуку считать нечем, строку не проводим.
            if (line.PackNeedsSize)
                problems.Add($"{name}: {line.PackNote}");
            // 2026-11-26 («Выход мяса»): блок включён, а вес или выход не заданы / неверны — вес в продажу посчитать нельзя, строку не проводим
            if (line.CarcassOn && line.CarcassProblem != CarcassYieldProblem.None)
                problems.Add($"{name}: {CarcassYieldTexts.ProblemText(line.CarcassProblem)}");
            // 2026-11-07 («поштучная продажа» в приёмке): упаковку заводят только у НОВОГО товара, штук в упаковке — целое от 2 (как в карточке товара), цена продажи упаковки обязательна
            // (цена штуки = она ÷ штук). Строка, ставшая не-новой (товар нашёлся по штрихкоду), не проводится: у товара с остатком смена единицы остатка искажает склад.
            if (line.PackSale)
            {
                if (!line.CanPackSale)
                    problems.Add($"{name}: {ReceivingLineVm.PackSaleBlockedText}");
                else if (!line.PackNeedsSize && (line.PiecesPerPack < 2 || Math.Abs(line.PiecesPerPack - Math.Round(line.PiecesPerPack)) > 1e-9))
                    problems.Add(Tr.T($"{name}: «Штук в упаковке» — целое число от 2", $"{name}: «Таңгактагы штук саны» — 2ден баштап бүтүн сан",
                        $"{name}: “Pieces in a pack” must be a whole number, 2 or more", $"{name}: «Paketteki adet» 2 veya daha büyük bir tam sayı olmalı", $"{name}: «Qadoqdagi dona soni» 2 dan boshlab butun son bo'lishi kerak"));
                // 2026-11-10 (упаковка у товара склада): остаток пересчитывается из штук в упаковки — только если делится на ЦЕЛЫЕ упаковки (дробный остаток штучного товара
                // сервер не принимает, а округление исказило бы склад), и только при связи с сервером (карточку товара правит PATCH перед приходом).
                if (line.CanPackSale && line.PackSaleConvertsExisting)
                {
                    // 2026-11-11 (convert-to-packages): остаток, который не делится на целые упаковки, здесь больше не блокирует — перед подтверждением окно читает СВЕЖИЙ остаток
                    // и предлагает «Округлить» (allow_rounding) только по явному согласию (ReceivingPackConvertFlow); без согласия сервер ответит not_divisible, строка не проведётся.
                    if (OfflineModeHelper.UseLocalOperations)
                        problems.Add(Tr.T($"{name}: упаковку в карточку товара можно записать только при связи с сервером", $"{name}: таңгакты товардын картасына сервер менен байланышта гана жазууга болот",
                            $"{name}: the pack can be written to the product card only while connected to the server", $"{name}: koli ürün kartına yalnızca sunucuya bağlıyken yazılabilir", $"{name}: qadoqni mahsulot kartasiga faqat server bilan aloqada yozish mumkin"));
                }
                if (line.SalePrice <= 0)
                    problems.Add(Tr.T($"{name}: укажите цену продажи упаковки (цена штуки = она ÷ штук в упаковке)", $"{name}: таңгактын сатуу баасын жазыңыз (даананын баасы = ал ÷ таңгактагы даана)",
                        $"{name}: enter the sale price of the pack (the piece price = it ÷ pieces in a pack)", $"{name}: koli satış fiyatını girin (adet fiyatı = o ÷ koli başına adet)", $"{name}: qadoq sotuv narxini kiriting (dona narxi = u ÷ qadoqdagi dona)"));
            }
            if (line.Quantity <= 0)
                problems.Add(Tr.T($"{name}: не указано количество", $"{name}: саны көрсөтүлгөн эмес",
                    $"{name}: quantity missing", $"{name}: miktar belirtilmedi", $"{name}: miqdor ko'rsatilmagan"));
            // 2026-10-31 («Не округляй»): сервер хранит цену закупки товара с 2 знаками (PATCH с большим числом отклоняет, проверено на NBS 29.10) —
            // 12,345 из файла/накладной молча в 12,35 не превращаем: строка не проводится, пока цену не поправят явно.
            if (line.PurchasePrice > 0 && line.PurchasePrice < 1e9 && Math.Round((decimal)line.PurchasePrice, ReceivingPricing.PurchaseDecimals, MidpointRounding.AwayFromZero) != (decimal)line.PurchasePrice)
                problems.Add(Tr.T($"{name}: цена закупки {line.PurchasePrice:0.#########} — не больше {ReceivingPricing.PurchaseDecimals} знаков после запятой (сервер хранит {ReceivingPricing.PurchaseDecimals})",
                    $"{name}: сатып алуу баасы {line.PurchasePrice:0.#########} — үтүрдөн кийин {ReceivingPricing.PurchaseDecimals} цифрадан ашык эмес (сервер {ReceivingPricing.PurchaseDecimals} сактайт)",
                    $"{name}: purchase price {line.PurchasePrice:0.#########} — at most {ReceivingPricing.PurchaseDecimals} decimal places (the server stores {ReceivingPricing.PurchaseDecimals})",
                    $"{name}: alış fiyatı {line.PurchasePrice:0.#########} — virgülden sonra en fazla {ReceivingPricing.PurchaseDecimals} basamak (sunucu {ReceivingPricing.PurchaseDecimals} saklar)",
                    $"{name}: xarid narxi {line.PurchasePrice:0.#########} — verguldan keyin ko'pi bilan {ReceivingPricing.PurchaseDecimals} raqam (server {ReceivingPricing.PurchaseDecimals} saqlaydi)"));
            // 2026-11-11 (ответ Умара): цена продажи больше 9 999 999,999 или закупка больше 9 999 999 999,9999 — сервер такую не примет: не проводим, пока не исправят.
            // «Подозрительно большая» (больше 1 000 000) — только красная пометка в строке, проводить можно.
            if (ServerPriceLimits.SaleExceeds(line.SalePrice))
                problems.Add($"{name}: {ServerPriceLimits.SaleTooBigText}");
            if (ServerPriceLimits.PurchaseExceeds(line.PurchasePrice))
                problems.Add($"{name}: {ServerPriceLimits.PurchaseTooBigText}");
            if (line.PurchasePrice <= 0 && !line.IsBonus) // 2026-12-03: бонус поставщика приходит с закупкой 0
                problems.Add(Tr.T($"{name}: не указана цена закупки", $"{name}: сатып алуу баасы көрсөтүлгөн эмес",
                    $"{name}: purchase price missing", $"{name}: alış fiyatı belirtilmedi", $"{name}: xarid narxi ko'rsatilmagan"));
            if (requireSalePrice && line.SalePrice <= 0)
                problems.Add(Tr.T($"{name}: не указана цена продажи", $"{name}: сатуу баасы көрсөтүлгөн эмес",
                    $"{name}: sale price missing", $"{name}: satış fiyatı belirtilmedi", $"{name}: sotuv narxi ko'rsatilmagan"));
        }

        return problems;
    }

    /// <summary>2026-11-07: цена ШТУКИ упаковки с поштучной продажей = цена продажи упаковки ÷ штук в упаковке, до копеек (как кнопка «Авто» в карточке товара).</summary>
    public static double PackPieceSalePrice(ReceivingLineVm line) =>
        line.PackSaleSize >= 2 ? (double)Math.Round((decimal)line.SalePrice / (decimal)line.PackSaleSize, 2, MidpointRounding.AwayFromZero) : 0;

    /// <summary>2026-11-11 (Умар включил convert-to-packages на боевом): товар склада → упаковки ОДНОЙ атомарной операцией сервера (под блокировкой товара, без окна гонки с продажами):
    /// expected_quantity — остаток из подтверждения, ключ повтора — из строки (тот же при повторе очередью). Цену упаковки сервер считает сам (цена × штук) — сверяем после.
    /// Отказ по существу — понятная причина, строка не проводится (приход упаковок к остатку в штуках не прибавится). already_has_packages — свежая карточка: упаковка того же размера
    /// (прошлая попытка дошла) — проводим, другого — нет. 404/405 — сервер не умеет: прежний путь (чтение + PATCH) и предупреждение. Сеть/5xx — исключение (очередь повторит тем же ключом).</summary>
    private static async Task<bool> ConvertToPacksAsync(ReceivingLineVm line, Action<string> addError, CancellationToken ct)
    {
        var outcome = await ReceivingPackConvert.ConvertAsync(Api, line, ct).ConfigureAwait(false);
        var per = line.PiecesPerPack;
        switch (outcome.Kind)
        {
            case ReceivingPackConvert.Kind.Ok:
            {
                var expectedPrice = line.OriginalSalePrice > 0 ? Math.Round(line.OriginalSalePrice * per, 2, MidpointRounding.AwayFromZero) : 0;
                PosLogger.Log($"Приёмка: товар {line.ProductId} переведён в упаковки по {per:0.###} шт сервером (convert-to-packages), остаток {line.PackConvertStockSeen:0.###} → {(outcome.NewQuantity is { } q ? q.ToString("0.###", CultureInfo.InvariantCulture) : "?")}" +
                              (line.PackConvertAllowRounding ? " (с округлением по согласию кассира)" : "") + ".", "STOCK");
                if (outcome.NewPrice is { } serverPrice && expectedPrice > 0 && Math.Abs(serverPrice - expectedPrice) > 0.005)
                    PosLogger.Log($"Приёмка: цена упаковки товара {line.ProductId} после перевода {serverPrice:0.00}, ожидали {expectedPrice:0.00} (цена штуки × {per:0.###}) — дальше приход запишет цену строки.", "WARNING");
                if (!line.PackConvertAllowRounding && outcome.NewQuantity is { } nq && line.ConvertedStock is { } want && Math.Abs(nq - want) > 0.0005)
                    PosLogger.Log($"Приёмка: остаток товара {line.ProductId} после перевода {nq:0.###} упак., ожидали {want:0.###}.", "WARNING");
                RefreshProductLater(line.ProductId);
                return true;
            }
            case ReceivingPackConvert.Kind.NotSupported:
                PosLogger.Log($"Приёмка: сервер не знает convert-to-packages (код {outcome.Status}) — товар {line.ProductId} переводим прежним способом (чтение остатка + PATCH).", "WARNING");
                if (!await ConvertExistingToPackSaleAsync(line, addError, ct).ConfigureAwait(false))
                    return false;
                addError(ReceivingPackConvert.FallbackWarning(line));
                return true;
            case ReceivingPackConvert.Kind.AlreadyHasPackages:
                // Повтор после обрыва (сервер без повтора ответа) или упаковку завели в другом месте: та же упаковка — переводить нечего, приход упаковок можно.
                if (await ReceivingPackConvert.ReadFreshAsync(Api, line.ProductId!, ct).ConfigureAwait(false) is { PackSize: > 0 } fresh && Math.Abs(fresh.PackSize - per) < 1e-9)
                {
                    PosLogger.Log($"Приёмка: у товара {line.ProductId} упаковка по {per:0.###} шт уже есть (прошлая попытка дошла) — второй раз не переводим.", "STOCK");
                    return true;
                }
                addError(ReceivingPackConvert.Describe(outcome, line));
                RefreshProductLater(line.ProductId);
                return false;
            default:
                PosLogger.Log($"Приёмка: сервер отказал в переводе товара {line.ProductId} в упаковки: {outcome.Kind} ({outcome.Status}) {outcome.ServerMessage}", "WARNING");
                addError(ReceivingPackConvert.Describe(outcome, line));
                if (outcome.Kind is ReceivingPackConvert.Kind.StockChanged or ReceivingPackConvert.Kind.NegativeStock) // 2026-11-11: и остаток в минусе
                    RefreshProductLater(line.ProductId); // перечитать карточку: следующее подтверждение покажет новый остаток
                return false;
        }
    }

    /// <summary>2026-11-11: точечно перечитать товар в каталоге кассы (в фоне, только в программе — на стендах хоста нет и базу не трогаем).</summary>
    private static void RefreshProductLater(string? productId)
    {
        if (string.IsNullOrWhiteSpace(productId) || CatalogCacheService.SharedRefreshProducts is null)
            return;
        Task.Run(async () =>
        {
            try { await CatalogCacheService.RefreshProductsAsync(new[] { productId }).ConfigureAwait(false); }
            catch (Exception ex) { PosLogger.Log($"Приёмка: товар {productId} не перечитан после перевода в упаковки: {ex.Message}", "WARNING"); }
        }).FireAndForget("приход: фоновая задача"); // 2026-12-17: ошибка фона — в журнал
    }

    /// <summary>2026-11-10: товар склада → «упаковка с поштучной продажей» перед приходом. Свежая карточка с сервера: упаковка того же размера уже есть (прошлая попытка дошла) — ничего
    /// не меняем; иначе остаток (штуки или упаковки прежнего размера) пересчитывается в упаковки по <see cref="ReceivingLineVm.PiecesPerPack"/> — только если делится на ЦЕЛЫЕ
    /// упаковки — и одним PATCH уходят packages_input (как окно товара), остаток и цены упаковки. false — строку не проводить (причина уже в <paramref name="addError"/>).</summary>
    private static async Task<bool> ConvertExistingToPackSaleAsync(ReceivingLineVm line, Action<string> addError, CancellationToken ct)
    {
        var per = line.PiecesPerPack;
        if (await Api.ProductsDetailAsync(line.ProductId!, ct).ConfigureAwait(false) is not { ValueKind: JsonValueKind.Object } card)
        {
            addError(Tr.T($"{line.ProductName}: сервер не вернул карточку товара — упаковку не записали, строка не проведена. Попробуйте ещё раз.",
                $"{line.ProductName}: сервер товардын картасын кайтарган жок — таңгак жазылган жок, сап өткөрүлгөн жок. Кайра аракет кылыңыз.",
                $"{line.ProductName}: the server did not return the product card — the pack was not written, the line was not posted. Try again.",
                $"{line.ProductName}: sunucu ürün kartını döndürmedi — koli yazılmadı, satır işlenmedi. Tekrar deneyin.",
                $"{line.ProductName}: server mahsulot kartasini qaytarmadi — qadoq yozilmadi, qator o'tkazilmadi. Qayta urinib ko'ring."));
            return false;
        }
        var stock = Num(card, "quantity");
        double cardPer = 0;
        if (card.TryGetProperty("packages", out var pkgs) && pkgs.ValueKind == JsonValueKind.Array)
            foreach (var pkg in pkgs.EnumerateArray())
                if (pkg.ValueKind == JsonValueKind.Object && Num(pkg, "quantity_in_package") is > 0 and var q && Num(pkg, "piece_unit_price") > 0)
                {
                    cardPer = q; // касса, как и чтение каталога (ProductCatalogMapper), берёт первую упаковку
                    break;
                }
        if (cardPer > 0 && Math.Abs(cardPer - per) < 1e-9)
        {
            PosLogger.Log($"Приёмка: у товара {line.ProductId} упаковка по {per:0.###} шт уже есть (прошлая попытка дошла) — карточку не меняем.", "STOCK");
            return true;
        }
        if (!ReceivingPacks.TryConvertStock(stock, cardPer, per, out var newStock))
        {
            var pieces = stock * (cardPer > 0 ? cardPer : 1);
            addError(Tr.T($"{line.ProductName}: остаток на сервере сейчас {pieces:0.###} шт — не делится на упаковки по {per:0.###} шт. Упаковку не записали, строка не проведена: поправьте остаток (ревизия) или «шт в упак.».",
                $"{line.ProductName}: сервердеги калдык азыр {pieces:0.###} даана — {per:0.###} даанадан таңгакка бөлүнбөйт. Таңгак жазылган жок, сап өткөрүлгөн жок: калдыкты (ревизия) же «даана/таңгакты» оңдоңуз.",
                $"{line.ProductName}: the stock on the server is now {pieces:0.###} pcs — it does not divide into packs of {per:0.###}. The pack was not written, the line was not posted: fix the stock (stocktake) or “pcs/pack”.",
                $"{line.ProductName}: sunucudaki stok şu an {pieces:0.###} adet — {per:0.###} adetlik kolilere bölünmüyor. Koli yazılmadı, satır işlenmedi: stoğu (sayım) veya «adet/koli»yi düzeltin.",
                $"{line.ProductName}: serverdagi qoldiq hozir {pieces:0.###} dona — {per:0.###} donalik qadoqlarga bo'linmaydi. Qadoq yozilmadi, qator o'tkazilmadi: qoldiqni (inventarizatsiya) yoki «dona/qadoq»ni tuzating."));
            return false;
        }
        var fields = new Dictionary<string, object?>
        {
            ["packages_input"] = CatalogApiService.PackagesInput(line.PackName, per, line.Unit, PackPieceSalePrice(line)),
            ["purchase_price"] = Math.Round(line.PurchasePrice, ReceivingPricing.PurchaseDecimals, MidpointRounding.AwayFromZero), // за упаковку
        };
        if (line.SalePrice > 0)
        {
            fields["price"] = line.SalePrice; // за упаковку
            if (ReceivingPricing.MarkupPercent(line.PurchasePrice, line.SalePrice) is { } markup)
                fields["markup_percent"] = markup;
        }
        if (Math.Abs(newStock - stock) > 0.0005)
            fields["quantity"] = newStock;
        if (Math.Abs(stock - line.StockBefore) > 0.0005)
            PosLogger.Log($"Приёмка: остаток товара {line.ProductId} изменился с начала приёмки ({line.StockBefore:0.###} → {stock:0.###}) — пересчитан свежий.", "STOCK");
        line.ApplyAllows(fields); // 2026-12-05
        await Api.PatchProductFieldsAsync(line.ProductId!, fields, ct).ConfigureAwait(false);
        PosLogger.Log($"Приёмка: товар {line.ProductId} переведён на упаковку по {per:0.###} шт (было {(cardPer > 0 ? $"упаковка по {cardPer:0.###}" : "штуки")}), остаток {stock:0.###} → {newStock:0.###}.", "STOCK");
        return true;
    }

    /// <summary>2026-11-06 (жалоба «Орук маркет», приход №48): уходит ли цена продажи строки в товар при приходе БЕЗ поставщика (прямой PATCH товара). Только если цена есть (> 0) и она
    /// новая (новый товар), изменена в этом приходе, либо закупка изменилась / есть доп. расходы / товар из общей базы (цена пишется вместе с закупкой, чтобы сервер не пересчитал её
    /// от наценки сам). «Оставить без цены» (0) и нетронутая цена существующего товара в PATCH не попадают.</summary>
    public static bool ShouldWriteSalePrice(ReceivingLineVm line) =>
        line.SalePrice > 0 && (line.IsNew || line.Source == ReceivingSource.GlobalBase || line.LandedExtraPerUnit > 0
                               || Math.Abs(line.SalePrice - line.OriginalSalePrice) > 0.004
                               || (!line.IsBonus && Math.Abs(line.PurchasePrice - line.OriginalPurchasePrice) > 0.00005)); // 2026-12-03: у бонуса закупка карточки не меняется

    /// <summary>2026-10-31: дробное количество у НОВОГО штучного товара («2,5 шт») — ошибка строки, как в карточке товара и массовом добавлении
    /// (UnitCatalog.QuantityProblem). В Validate не входит: массовое сканирование и загрузка из файла проверяют это сами. «кг» (весовой), «л», «м» — можно.</summary>
    public static List<string> FractionalProblems(IReadOnlyList<ReceivingLineVm> lines)
    {
        var problems = new List<string>();
        foreach (var line in lines)
        {
            if (!line.IsNew || line.Quantity <= 0 || UnitCatalog.QuantityProblem(line.Quantity, line.Unit, line.IsWeight) is not { } problem)
                continue;
            var name = string.IsNullOrWhiteSpace(line.ProductName) ? (string.IsNullOrWhiteSpace(line.Barcode) ? "—" : line.Barcode) : line.ProductName;
            problems.Add($"{name}: {problem}");
        }
        return problems;
    }

    /// <summary>2026-11-07 (живой тест, Б-П1): цена продажи и наценка, введённые владельцем, уходят В СТРОКУ прихода (sale_price, markup_percent — поля из ТЗ Умару п. 13, в ответах GET они уже есть).
    /// Раньше строка шла только с закупкой, и сервер записывал в накладную цену и наценку ПО СТАРОЙ КАРТОЧКЕ (закупка 40 × 1,2 = 48 / 20 %, хотя введено 60 / 50 %), а введённая цена уходила
    /// в товар отдельным PATCH уже после прихода. Сервер, не знающий этих полей, их пропускает (как document_number) — тогда накладную дополняет журнал кассы (ReceiptMarkupLog, см. ReceiptPriceView).
    /// Цена не задана («Оставить без цены», 0) — полей нет, цена товара не трогается. Наценка — от закупки по накладной, как в журнале (ReceiptMarkupLog.FromLine).</summary>
    /// <summary>2026-11-21 (ответ Умара 20.11): строка идёт с единицей продажи (sale_unit_id), а не в базовых единицах.</summary>
    internal static bool UsesSaleUnit(ReceivingLineVm l) => !string.IsNullOrWhiteSpace(l.SaleUnitId) && l.SaleUnitFactor > 0 && double.IsFinite(l.SaleUnitFactor);

    /// <summary>2026-11-21: количество и закупка для тела прихода. Есть единица продажи — упаковки и цена ЗА УПАКОВКУ (Quantity ÷ коэффициент, PurchasePrice × коэффициент; сумма строки та же), сервер сам умножит.
    /// Нет — базовые единицы и цена за единицу, как раньше. Смешивать нельзя: упаковки без sale_unit_id сервер принял бы за штуки.</summary>
    internal static (double Qty, double Price) ServerQtyPrice(ReceivingLineVm l) =>
        UsesSaleUnit(l) ? (l.Quantity / l.SaleUnitFactor, l.PurchasePrice * l.SaleUnitFactor) : (l.Quantity, l.PurchasePrice);

    /// <summary>2026-11-21 (ответ Умара 21.11, п. 6; миграция 0200): название варианта/вкуса строки прихода для items[].variant_name (до 128 знаков) из разбивки объединённого товара накладной
    /// («Асу: Клубничный 10, Лимонный 5» → «Клубничный ×10, Лимонный ×5», как сервер подписывает слитые варианты); у обычной строки — null (поле не отправляется). name_snapshot остаётся названием товара.</summary>
    internal static string? VariantNameOf(ReceivingLineVm l)
    {
        var note = (l.VariantNote ?? "").Trim();
        if (note.Length == 0)
            return null;
        var prefix = (l.ProductName ?? "").Trim() + ": ";
        var body = prefix.Length > 2 && note.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? note[prefix.Length..]
            : note.IndexOf(": ", StringComparison.Ordinal) is var colon and >= 0 ? note[(colon + 2)..] : note;
        var parts = body.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0)
            .Select(p => System.Text.RegularExpressions.Regex.Match(p, @"^(.*\S)\s+(\d+(?:[.,]\d+)?)$") is { Success: true } m ? $"{m.Groups[1].Value} ×{m.Groups[2].Value}" : p).ToList();
        var text = string.Join(", ", parts);
        if (text.Length > 128)
        {
            var cut = text.LastIndexOf(", ", 126, StringComparison.Ordinal);
            text = cut > 0 ? text[..cut] : text[..128].TrimEnd();
        }
        return text.Length > 0 ? text : null;
    }

    private static Dictionary<string, object?> WithVariantName(Dictionary<string, object?> item, ReceivingLineVm l)
    {
        if (VariantNameOf(l) is { } variant)
            item["variant_name"] = variant;
        return item;
    }

    private static Dictionary<string, object?> WithSaleUnit(Dictionary<string, object?> item, ReceivingLineVm l)
    {
        if (UsesSaleUnit(l))
            item["sale_unit_id"] = l.SaleUnitId!.Trim();
        return item;
    }

    private static Dictionary<string, object?> WithEnteredSalePrice(Dictionary<string, object?> item, ReceivingLineVm l)
    {
        if (l.SalePrice > 0)
        {
            item["sale_price"] = l.SalePrice;
            if (ReceivingPricing.MarkupPercent(l.PurchasePrice, l.SalePrice) is { } markup)
                item["markup_percent"] = markup;
        }
        ServerStock.ApplyReceiptBatchFields(item, l.ExpiresAt, l.ProducedAt, l.ShelfLifeDays, l.LotNo); // 2026-11-19 (склад К-5): срок и № партии — только при признаке сервера
        return item;
    }

    /// <summary>Провести приёмку. <paramref name="paidNow"/> — только с поставщиком: true — оплачено
    /// сразу (деньги уходят из кассы расходов, как у сайта), false — в долг поставщику.</summary>
    /// <param name="paymentFields">2026-10-22 (закупки как в вебе): «Оплачено сразу» не из кассы расходов — поля кассы для прихода
    /// (cashbox_role, cashbox, shift: «Я заплатил из ящика смены», как галочка сайта). null — как раньше (expense_variable).</param>
    /// <param name="state">2026-10-25 (ТЗ «оприходование в фоне», Q1): состояние повторов задачи очереди фоновых приходов (BackgroundReceivingQueue):
    /// свой ключ прихода, прошлые PATCH остатка, созданные товары; таймаут/авария не выпускаются исключением. null — поведение прежнее.</param>
    public async Task<PostResult> PostAsync(
        IReadOnlyList<ReceivingLineVm> lines,
        Supplier? supplier,
        bool paidNow,
        string? employee,
        CancellationToken ct = default,
        IReadOnlyDictionary<string, string>? paymentFields = null,
        ReceivingPostState? state = null)
    {
        var errors = new List<string>();
        var created = 0;

        // 2026-10-25 (ТЗ «оприходование в фоне», Q1): state != null — состояние повторов хранит очередь фоновых приходов на диске (свой ключ
        // прихода у каждой задачи, прошлые PATCH остатка, созданные товары), таймаут/авария не выпускаются исключением, а помечают шаг
        // «исход неизвестен». state == null — всё как раньше.
        var st = state;
        bool Soft(Exception ex) => ex is not OperationCanceledException || (st is not null && !st.IsStopping(ct));
        string Msg(Exception ex) => st is not null && IsNoAnswer(ex) ? NoAnswerText : ReceivingServerMessages.Describe(ex);

        // 2026-11-06: товар, заведённый в кассе без интернета, ещё мог не дойти до сервера (PendingProductQueue) — в строке его временный id, которого на сервере нет.
        // Создан — подставляем настоящий id; не создан (нет связи) — приход ждёт (исключение «нет ответа» → очередь приходов повторит); сервер отказал — строка пойдёт как новый товар.
        if (PendingProductQueue.Instance.HasAny)
            foreach (var line in lines.Where(l => !string.IsNullOrWhiteSpace(l.ProductId)))
            {
                var resolved = await PendingProductQueue.Instance.ResolveAsync(line.ProductId!, ct).ConfigureAwait(false);
                switch (resolved.Kind)
                {
                    case PendingProductResolveKind.Resolved:
                        line.ProductId = resolved.RealId;
                        break;
                    case PendingProductResolveKind.Waiting:
                        throw new System.Net.Http.HttpRequestException(Tr.T(
                            $"Новый товар «{line.ProductName}» ещё не создан на сервере — приход отправится, когда он будет создан.",
                            $"Жаңы «{line.ProductName}» товары серверде али түзүлө элек — ал түзүлгөндө кирүү жөнөтүлөт.",
                            $"The new product “{line.ProductName}” is not created on the server yet — the receiving will be sent once it is.",
                            $"Yeni «{line.ProductName}» ürünü sunucuda henüz oluşturulmadı — oluşturulunca mal kabul gönderilecek.",
                            $"Yangi «{line.ProductName}» mahsuloti serverda hali yaratilmagan — yaratilgach kirim yuboriladi."));
                    case PendingProductResolveKind.Rejected:
                        line.ProductId = null;
                        line.Source = ReceivingSource.Unknown;
                        break;
                }
            }

        // 1. Новые товары заводим на складе. Товар из общей базы — тем же запросом, что сайт
        //    (создаётся по его шаблону), неизвестный — обычной карточкой.
        // 2026-10-30 (скорость массовой загрузки прихода): задача из мастера загрузки (st.Parallelism > 1) создаёт товары и пишет остатки по несколько строк сразу
        // (раньше — строго по одной: 100 строк × 3–4 запроса × задержка сервера). Строки одного штрихкода/товара идут друг за другом; состояние повторов уже
        // потокобезопасно (под st.Gate). У обычной приёмки Parallelism = 1 — порядок и поведение прежние.
        var degree = st?.Parallelism ?? 1;
        void AddErr(string e) { lock (errors) errors.Add(e); }
        var createdNow = new HashSet<ReceivingLineVm>(ReferenceEqualityComparer.Instance); // созданные ЭТИМ вызовом (остаток заведомо 0)
        // 2026-12-16: документ прихода уже ушёл/проведён, а этой строки в нём нет — товар для неё не создаём (иначе на складе появится товар с остатком 0, а строка так и не придёт).
        bool LeftOut(ReceivingLineVm l) => st is not null && supplier is not null && st.IsLeftOut(st.KeyOf(l), !string.IsNullOrWhiteSpace(l.ProductId));
        await ForEachLineAsync(lines.Where(l => string.IsNullOrWhiteSpace(l.ProductId) && !LeftOut(l)).ToList(), degree,
            l => string.IsNullOrWhiteSpace(l.Barcode) ? Guid.NewGuid().ToString("N") : l.Barcode.Trim(), ct, async line =>
        {
            if (st is { Interrupted: true })
                return;
            line.RefusalCode = null; // 2026-12-05
            st?.SetStep($"создание товара «{line.ProductName}»"); // 2026-12-16: для журнала долгой попытки
            try
            {
                // 2026-10-25: прошлая попытка уже посылала создание этого товара, а ответа мы не видели — не создаём второй: ищем
                // на складе по штрихкоду; нет штрихкода — искать нечем, строка ждёт проверки кассиром.
                if (st is not null && st.WasCreateAttempted(line))
                {
                    if (string.IsNullOrWhiteSpace(line.Barcode))
                    {
                        AddErr(Tr.T($"{line.ProductName}: товар мог быть создан при прошлой попытке — проверьте склад и добавьте строку заново, если его там нет",
                            $"{line.ProductName}: товар мурунку аракетте түзүлгөн болушу мүмкүн — кампаны текшериңиз, жок болсо сапты кайра кошуңуз",
                            $"{line.ProductName}: the product may have been created on the previous attempt — check the warehouse and add the line again if it is not there",
                            $"{line.ProductName}: ürün önceki denemede oluşturulmuş olabilir — depoyu kontrol edin, yoksa satırı yeniden ekleyin",
                            $"{line.ProductName}: mahsulot oldingi urinishda yaratilgan bo'lishi mumkin — omborni tekshiring, yo'q bo'lsa qatorni qayta qo'shing"));
                        st.SetOutcome(line, "check");
                        return;
                    }
                    // 2026-11-11: «товар уже создан прошлой попыткой» — только если у найденного именно этот штрихкод.
                    if (OnlyIfHasCode(await Api.FindWarehouseProductByBarcodeAsync(line.Barcode, ct).ConfigureAwait(false), line.Barcode, requireField: true) is { } existing
                        && Str(existing, "id") is { Length: > 0 } existingId)
                    {
                        line.ProductId = existingId;
                        st.SetCreatedPrice(line, line.SalePrice);
                        Interlocked.Increment(ref created);
                        return;
                    }
                }
                st?.MarkCreateAttempt(line);
                JsonElement response;
                if (line.Source == ReceivingSource.GlobalBase)
                {
                    var allow = new Dictionary<string, object?>();
                    line.ApplyAllows(allow); // 2026-12-05
                    response = await Api.CreateProductFromGlobalBarcodeAsync(line.Barcode, line.ProductName, line.SalePrice, ct, allow)
                        .ConfigureAwait(false);
                }
                else
                {
                    response = await Api.CreateProductAsync(new ProductEditRequest
                    {
                        Name = line.ProductName.Trim(),
                        Barcode = line.Barcode,
                        // 2026-11-20 («при создании накладных штрихкоды тоже добавь»): доп. штрихкоды строки (название варианта и «штук в упаковке») создаются вместе с товаром.
                        AlternateBarcodes = line.ExtraBarcodes.Count > 0 ? string.Join("\n", line.ExtraBarcodes.Select(v => v.Barcode.Trim())) : null,
                        KnownAlternateBarcodeVariants = line.ExtraBarcodes.Count > 0 ? line.ExtraBarcodes.ToList() : null,
                        Unit = line.Unit,
                        // 2026-10-19: накладная — категория и весовой товар (у «Приёмки» пусто/false, как раньше).
                        CategoryName = line.CategoryName,
                        IsWeight = line.IsWeight,
                        Quantity = 0,
                        PurchasePrice = line.PurchasePrice,
                        Price = line.SalePrice,
                        WholesalePrice = line.WholesalePrice > 0 ? line.WholesalePrice : null, // 2026-11-27: оптовая цена строки — в карточку нового товара (не задана — как раньше)
                        // 2026-10-24 (Б0): наценка вместе с ценами, как карточка товара, — иначе на сервере остаётся 0, а следующая правка закупки
                        // из карточки/другой приёмки пересчитает цену продажи от неё.
                        MarkupPercent = ReceivingPricing.MarkupPercent(line.PurchasePrice, line.SalePrice),
                        // 2026-11-07 («поштучная продажа» в приёмке): новый товар создаётся сразу с упаковкой (как «Поштучная продажа из упаковки» в карточке товара: packages_input,
                        // цена штуки = цена упаковки ÷ штук, до копеек); остаток приходит в УПАКОВКАХ (qty прихода — число упаковок, закупка — цена упаковки).
                        EnablePieceSale = line.PackSaleSize >= 2,
                        PackageQuantity = line.PackSaleSize >= 2 ? line.PackSaleSize : null,
                        PackagePiecePrice = line.PackSaleSize >= 2 ? PackPieceSalePrice(line) : null,
                        PackageName = line.PackName, // 2026-11-10: «Пачка»/«Упаковка» (пусто — «упаковка», как раньше)
                        AllowInvalidBarcode = line.AllowInvalidBarcode, // 2026-12-05: подтверждено пользователем
                        AllowZeroPrice = line.AllowZeroPrice,
                        AllowBelowCost = line.AllowBelowCost,
                    }, ct).ConfigureAwait(false);
                }

                var id = Str(response, "id") ?? (response.TryGetProperty("product", out var pr) ? Str(pr, "id") : null);
                if (string.IsNullOrWhiteSpace(id))
                {
                    AddErr(Tr.T($"{line.ProductName}: сервер не вернул номер созданного товара",
                        $"{line.ProductName}: сервер түзүлгөн товардын номерин кайтарган жок",
                        $"{line.ProductName}: the server didn't return the ID of the created product",
                        $"{line.ProductName}: sunucu oluşturulan ürünün numarasını döndürmedi",
                        $"{line.ProductName}: server yaratilgan mahsulot raqamini qaytarmadi"));
                    st?.SetOutcome(line, "unknown");
                    return;
                }

                line.ProductId = id;
                // 2026-11-20: товар из общей базы создаётся по штрихкоду без тела — доп. штрихкоды строки дописываем отдельным PATCH (не получилось — только журнал, приход не страдает).
                // 2026-12-04: тем же PATCH — единица и категория строки (раньше выбранные «кг» и категория у такой строки молча терялись). Сразу после создания, до прихода:
                // дробное количество сервер принимает только у весовых и мерных товаров.
                if (line.Source == ReceivingSource.GlobalBase)
                {
                    var extra = new Dictionary<string, object?>();
                    if (line.ExtraBarcodes.Count > 0)
                        extra["alternate_barcodes"] = InvoiceBarcodeRules.ToServerList(line.ExtraBarcodes);
                    if (line.Unit != "шт")
                    {
                        extra["unit"] = line.Unit;
                        extra["is_weight"] = line.IsWeight;
                    }
                    if (!string.IsNullOrWhiteSpace(line.CategoryName))
                        extra["category_name"] = line.CategoryName.Trim();
                    if (extra.Count > 0)
                    {
                        line.ApplyAllows(extra); // 2026-12-05
                        try
                        {
                            await Api.PatchProductFieldsAsync(id, extra, ct).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (Soft(ex))
                        {
                            PosLogger.Log($"Приёмка: доп. поля товара из общей базы ({string.Join(", ", extra.Keys)}) не записаны ({ex.Message}).", "WARNING");
                            if (extra.ContainsKey("unit") || extra.ContainsKey("category_name"))
                                AddErr(Tr.T($"{line.ProductName}: товар создан, но единица и категория не записаны — поправьте их в карточке товара.",
                                    $"{line.ProductName}: товар түзүлдү, бирок бирдиги жана категориясы жазылган жок — товардын карточкасында оңдоңуз.",
                                    $"{line.ProductName}: the product was created, but the unit and category were not saved — fix them in the product card.",
                                    $"{line.ProductName}: ürün oluşturuldu ama birim ve kategori kaydedilmedi — ürün kartında düzeltin.",
                                    $"{line.ProductName}: mahsulot yaratildi, lekin birlik va kategoriya yozilmadi — mahsulot kartasida tuzating."));
                        }
                    }
                }
                if (line.Source != ReceivingSource.GlobalBase)
                    lock (createdNow)
                        createdNow.Add(line);
                CreatedPriceSet(st, line, line.SalePrice);
                Interlocked.Increment(ref created);
                // 2026-11-07: сервер мог поставить цену продажи сам (по наценке 20 % от закупки вместо введённой) — сверяем с ответом создания, расхождение чиним сразу.
                if (line.SalePrice > 0)
                    await EnsureSalePriceAsync(line, line.SalePrice, line.PurchasePrice, response, errors, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (Soft(ex))
            {
                var why = Msg(ex);
                AddErr(Tr.T($"{line.ProductName}: не удалось создать товар — {why}",
                    $"{line.ProductName}: товарды түзүү мүмкүн болгон жок — {why}",
                    $"{line.ProductName}: could not create the product — {why}",
                    $"{line.ProductName}: ürün oluşturulamadı — {why}",
                    $"{line.ProductName}: mahsulotni yaratib bo'lmadi — {why}"));
                NoteLineFailure(st, line, ex);
            }
        });

        var ready = lines.Where(l => !string.IsNullOrWhiteSpace(l.ProductId)).ToList();
        // 2026-12-16: состав отправленного документа не меняется — строки, которых в нём нет, из прихода убираем (их примет кассир: «нужна проверка»).
        if (supplier is not null && st is not null)
            ready.RemoveAll(l => st.IsLeftOut(st.KeyOf(l), true));
        // 2026-11-01 (контрольный аудит, С2-10): с поставщиком дробное количество принимается только у весовых и мерных товаров (ответ Умара; PATCH прихода отвечал
        // 422 fractional_not_allowed) — иначе сервер отвергнет ВЕСЬ приход. Штучные строки с дробью не отправляем, показываем по строкам, корректные идут как обычно.
        if (supplier is not null)
            foreach (var bad in ready.Where(l => l.Quantity > 0 && UnitCatalog.QuantityProblem(l.Quantity, l.Unit, l.IsWeight) is not null).ToList())
            {
                ready.Remove(bad);
                var shown = UnitCatalog.Display(bad.Unit);
                AddErr(Tr.T($"{bad.ProductName}: количество {bad.Quantity:0.###} дробное, а единица «{shown}» штучная — в приход от поставщика не отправлено (сервер принимает дробное только у весовых и мерных: кг, л, м). Сделайте количество целым, выберите весовую единицу или примите без поставщика.",
                    $"{bad.ProductName}: {bad.Quantity:0.###} саны бөлчөк, ал эми «{shown}» бирдиги данабай — жеткирүүчүнүн кирүүсүнө жөнөтүлгөн жок (сервер бөлчөктү салмактуу жана өлчөмдүү товарларга гана кабыл алат: кг, л, м). Санды бүтүн кылыңыз, салмактуу бирдикти тандаңыз же жеткирүүчүсүз кабыл алыңыз.",
                    $"{bad.ProductName}: the quantity {bad.Quantity:0.###} is fractional but the unit “{shown}” is a piece unit — not sent in the supplier receipt (the server accepts fractions only for weighed and measured goods: kg, l, m). Make it a whole number, choose a weight unit or receive without a supplier.",
                    $"{bad.ProductName}: miktar {bad.Quantity:0.###} ondalık ama «{shown}» birimi adetli — tedarikçi girişine gönderilmedi (sunucu ondalığı yalnızca tartılı ve ölçülü ürünlerde kabul eder: kg, l, m). Tam sayı yapın, ağırlık birimi seçin veya tedarikçisiz kabul edin.",
                    $"{bad.ProductName}: miqdor {bad.Quantity:0.###} kasr, «{shown}» birligi esa donali — yetkazib beruvchi kirimiga yuborilmadi (server kasrni faqat vaznli va o'lchovli mahsulotlarda qabul qiladi: kg, l, m). Butun qiling, vazn birligini tanlang yoki yetkazib beruvchisiz qabul qiling."));
            }
        if (ready.Count == 0)
            return new PostResult(Array.Empty<ReceivingLineVm>(), 0, created, errors);

        // 2026-10-25: приход документом — одно целое. Если создание какого-то товара не удалось по причине «исход неизвестен» (сеть, таймаут),
        // документ сейчас не отправляем — очередь повторит все создания, а затем отправит приход одним документом (второго не будет).
        if (st is not null && (st.Interrupted || (supplier is not null && lines.Any(l => string.IsNullOrWhiteSpace(l.ProductId) && !LeftOut(l) && IsLineOutcome(st, l, "unknown")))))
            return new PostResult(Array.Empty<ReceivingLineVm>(), 0, created, errors);

        // 2026-11-10 (владелец: «В приёмке как в вебе — как упаковка, продажа поштучно!»): товар склада, принимаемый «упаковкой с поштучной продажей», сначала получает в карточке
        // упаковку (тот же PATCH с packages_input, что окно товара) и остаток, пересчитанный из штук в упаковки; только потом приход (он прибавляет уже упаковки).
        // Не получилось — строка в приход НЕ идёт (иначе упаковки прибавились бы к остатку в штуках), остальные строки проводятся.
        foreach (var line in ready.Where(l => l.PackSaleConvertsExisting && !createdNow.Contains(l)).ToList())
        {
            if (st is { Interrupted: true })
                break;
            st?.SetStep($"перевод в упаковки «{line.ProductName}»"); // 2026-12-16
            try
            {
                // 2026-11-11: атомарный convert-to-packages (Умар); старый сервер (404/405) — прежний PATCH с предупреждением.
                if (!await ConvertToPacksAsync(line, AddErr, ct).ConfigureAwait(false))
                    ready.Remove(line);
            }
            catch (Exception ex) when (Soft(ex))
            {
                ready.Remove(line);
                var why = Msg(ex);
                AddErr(Tr.T($"{line.ProductName}: упаковку в карточку товара записать не удалось — {why}. Строка не проведена.",
                    $"{line.ProductName}: таңгакты товардын картасына жазуу мүмкүн болгон жок — {why}. Сап өткөрүлгөн жок.",
                    $"{line.ProductName}: could not write the pack to the product card — {why}. The line was not posted.",
                    $"{line.ProductName}: koli ürün kartına yazılamadı — {why}. Satır işlenmedi.",
                    $"{line.ProductName}: qadoqni mahsulot kartasiga yozib bo'lmadi — {why}. Qator o'tkazilmadi."));
                NoteLineFailure(st, line, ex);
            }
        }
        // 2026-12-13 (аудит Т-2): строки одной туши проводятся «всё или ничего». Если хоть одна категория туши выпала (товар не создался, дробь у штучного, упаковка не записалась),
        // остальные категории этой туши в приход не идут — иначе запись туши в журнале собралась бы из части строк, а второй приход потерял бы первый.
        var droppedCarcasses = lines.Where(l => l.CarcassSplit is not null && l.Quantity > 0 && !ready.Contains(l) && !LeftOut(l)).Select(l => l.CarcassSplit!.CarcassId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (droppedCarcasses.Count > 0)
        {
            var held = ready.Where(l => l.CarcassSplit is { } tag && droppedCarcasses.Contains(tag.CarcassId)).ToList();
            foreach (var l in held)
                ready.Remove(l);
            if (held.Count > 0)
                AddErr(Tr.T("Туша не проведена: часть её категорий не прошла (см. ошибки выше), поэтому остальные категории этой туши тоже не отправлены — исправьте строки и проведите тушу целиком.",
                    "Туша өткөрүлгөн жок: анын айрым категориялары өткөн жок (жогорудагы каталарды караңыз), ошондуктан бул туштун калган категориялары да жөнөтүлгөн жок — саптарды оңдоп, тушаны толугу менен өткөрүңүз.",
                    "The carcass was not posted: some of its categories failed (see the errors above), so the other categories of this carcass were not sent either — fix the rows and post the carcass as a whole.",
                    "Karkas işlenmedi: bazı kategorileri geçmedi (yukarıdaki hatalara bakın), bu yüzden karkasın diğer kategorileri de gönderilmedi — satırları düzeltin ve karkası bütün olarak işleyin.",
                    "Tusha o'tkazilmadi: uning ba'zi kategoriyalari o'tmadi (yuqoridagi xatolarga qarang), shuning uchun shu tushaning qolgan kategoriyalari ham yuborilmadi — qatorlarni tuzating va tushani butunlay o'tkazing."));
        }
        if (ready.Count == 0)
            return new PostResult(Array.Empty<ReceivingLineVm>(), 0, created, errors);

        var posted = new List<ReceivingLineVm>();
        string? receiptId = null;
        // 2026-10-20, этап П3: что вернул сервер о приходе — для записи долга (сам приход не меняется).
        double? receiptTotal = null;
        DateTime? receiptAt = null;
        string? receiptKey = null;
        string? receiptNumber = null; // 2026-11-06 (Б-3): номер прихода из ответа сервера (number_display)
        // 2026-10-27 (Б-06 сервера, PRICE_SYNC): сказал ли сервер в ответе прихода, менялась ли цена продажи (null — поля нет, старый сервер).
        bool? receiptPriceChanged = null;

        if (supplier is not null)
        {
            // 2. С поставщиком — документ прихода. Остаток прибавляет сервер.
            var body = new Dictionary<string, object?>
            {
                ["items"] = ready.Select(l => WithVariantName(WithSaleUnit(WithEnteredSalePrice(new Dictionary<string, object?>
                {
                    ["product"] = l.ProductId,
                    // 2026-10-29: сервер принимает не больше 3 знаков после запятой. 2026-10-31 («Не округляй»): ввод с лишними знаками не проводится
                    // (Validate), поэтому здесь убираем только шум double (0,1+0,2 = 0,30000000000000004), а не округляем введённое количество.
                    ["qty"] = Math.Round(ServerQtyPrice(l).Qty, 6, MidpointRounding.AwayFromZero),
                    ["purchase_price"] = Math.Round(ServerQtyPrice(l).Price, ReceivingPricing.PurchaseDecimals, MidpointRounding.AwayFromZero), // 2026-11-01: сервер хранит 4 знака
                }, l), l), l)).ToList(), // 2026-11-21: sale_unit_id — только вместе с количеством и ценой в упаковках; variant_name — вкусы/варианты объединённого товара накладной
                ["payment_type"] = paidNow ? "cash" : "debt",
            };
            // Как у сайта: оплата «сразу» уходит из кассы переменных расходов.
            if (paidNow)
                body["cashbox_role"] = "expense_variable";
            // 2026-10-22 (закупки как в вебе): оплачено из ящика смены — касса и смена прихода (поля в ключ повтора тоже входят).
            if (paidNow && paymentFields is { Count: > 0 })
                foreach (var (key, value) in paymentFields)
                    body[key] = value;

            // 2026-10-15, ревью: тот же приход при повторе — тот же ключ (см. _pendingReceiptKey). Поле в теле — как в
            // остальных денежных POST NurCRM (возврат, оплата долга); сервер, не знающий поля, его просто пропускает.
            var signature = supplier.Id + "|" + paidNow + "|"
                + (paidNow && paymentFields is { Count: > 0 } ? string.Join(",", paymentFields.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + "=" + x.Value)) + "|" : "")
                + string.Join(";", ready
                .Select(l => l.ProductId + ":" + l.Quantity.ToString("0.###", CultureInfo.InvariantCulture)
                             + ":" + l.PurchasePrice.ToString("0.####", CultureInfo.InvariantCulture)
                             + (UsesSaleUnit(l) ? ":u" + l.SaleUnitId!.Trim() : ""))
                .OrderBy(x => x, StringComparer.Ordinal));
            // 2026-10-25: с состоянием задачи ключ свой у каждого прихода и создаётся перед самой отправкой (BeginSend), а не один на приложение.
            if (st is null)
            {
                body["idempotency_key"] = _pendingReceiptKey.Get(signature);
                receiptKey = body["idempotency_key"] as string;
                if (CompanyCashbox.Needed(body) && await CompanyCashbox.CurrentIdAsync(ct).ConfigureAwait(false) is { } cashbox)
                    body["cashbox"] = cashbox; // 2026-12-07
                await AddDocumentFieldsAsync(body, receiptKey!, null, ct).ConfigureAwait(false);
                AppendVariantNotes(body, ready); // 2026-11-20
                AppendCarcassNotes(body, ready); // 2026-11-26: «Выход мяса при приходе»
            }

            // 2026-10-22 (закупки как в вебе): приход пишет в товар цену закупки, а сервер у товара с наценкой (markup_percent) может
            // пересчитать от неё и цену продажи. Цены продажи товаров со склада — свежие с сервера ДО прихода (сравнивать после).
            // Повтор после обрыва: цена «до» — из первой попытки (прошлый приход мог уже дойти и сменить цену).
            // Пересчитать цену продажи сервер может только у товара с наценкой: у товара каталога с наценкой 0 цену не читаем (большая
            // накладная — без лишних запросов); товара нет в каталоге этого ПК — читаем.
            static bool MayRecalculate(ReceivingLineVm l)
            {
                // 2026-10-27 (цена склад-касса): прежняя проверка (нет в каталоге или наценка > 0) осталась, но плитки из SQLite наценку не несут
                // (MarkupPercent у них всегда 0) — сервер, пересчитавший цену от новой закупки (205 вместо 195), оставался без возврата.
                // Поэтому цену «до прихода» читаем ещё и у товара, у которого в этой приёмке реально изменилась закупка (сервер пересчитывает
                // цену только от закупки); без смены закупки лишних запросов на большой накладной нет.
                if (Math.Abs(l.PurchasePrice - l.OriginalPurchasePrice) > 0.00005)
                    return true;
                try
                {
                    return CatalogCacheService.Products.FirstOrDefault(p => string.Equals(p.Id, l.ProductId, StringComparison.OrdinalIgnoreCase)) is not { } tile || tile.MarkupPercent > 0;
                }
                catch (InvalidOperationException)
                {
                    return true; // каталог обновлялся в этот момент — проверим цену
                }
            }
            // 2026-10-25: приход уже проведён или отправлялся (исход неизвестен) — цену «до» заново не читаем: она могла измениться самим приходом.
            var fresh = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            // 2026-10-27 (Б-06): сервер уже показал, что приход цену продажи не меняет (price_changed в ответах) — цену «до» читать незачем.
            // 2026-11-07 (жалоба «закупка 40, продажа 60 → 48»): признак «сервер присылает price_changed» залипает на весь запуск и раньше полностью отключал чтение цены «до»;
            // но price_changed мог прийти от PATCH товара, а приход (другой адрес) всё ещё пересчитывал цену по наценке товара — тогда после прихода «сохраняли» уже пересчитанные 48.
            // Поэтому у строк, где закупка изменилась (только они и пересчитываются), цену «до» читаем всегда; у остальных — как раньше.
            var serverKeeps = ServerPriceContract.ServerKeepsSalePrice;
            if (st is null || st.ReceiptOutcome is ReceivingReceiptOutcome.NotSent or ReceivingReceiptOutcome.Rejected)
            {
                st?.SetStep("чтение цен продажи до прихода"); // 2026-12-16
                try
                {
                    fresh = await ReadSalePricesAsync(ready.Where(l => !l.IsNew && !PriceBeforeTryGet(st, l, out _) && (serverKeeps ? PurchaseDiffers(l) : MayRecalculate(l))).Select(l => l.ProductId!), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (st is not null && !st.IsStopping(ct))
                {
                    st.Interrupted = true;
                    errors.Add(NoAnswerText);
                    return new PostResult(Array.Empty<ReceivingLineVm>(), 0, created, errors);
                }
            }
            foreach (var l in ready.Where(l => !l.IsNew && fresh.ContainsKey(l.ProductId!)))
                PriceBeforeSet(st, l, fresh[l.ProductId!]);

            if (st is null)
            {
                try
                {
                    var response = await Api.CreateSupplierReceiptAsync(supplier.Id, body, ct).ConfigureAwait(false);
                    _pendingReceiptKey.OnSuccess();
                    receiptId = Str(response, "id");
                    receiptNumber = Str(response, "number_display");
                    if (Num(response, "total_amount") is > 0 and var serverTotal)
                        receiptTotal = serverTotal;
                    receiptAt = SupplierApiService.Date(Str(response, "created_at") ?? "");
                    ServerPriceContract.Observe(response);
                    LogReceiptPriceEcho(response, ready);
                    receiptPriceChanged = ServerPriceContract.PriceChangedOf(response);
                    posted.AddRange(ready);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _pendingReceiptKey.OnError(ex);
                    if (receiptKey is { Length: > 0 } rejectedKey && !PendingIdempotencyKey.IsOutcomeUnknown(ex))
                        DocumentNumbering.Store.Release(DocSeries.Receipt, rejectedKey); // 2026-10-30: отказ сервера — номер не использован
                    errors.Add(Tr.T("Приход от поставщика не проведён: ", "Жеткирүүчүдөн келген товар кабыл алынган жок: ",
                        "The supplier delivery was not posted: ", "Tedarikçiden mal kabulü yapılamadı: ",
                        "Yetkazib beruvchidan kirim o'tkazilmadi: ") + (ReceivingServerMessages.Describe(ex)));
                    return new PostResult(Array.Empty<ReceivingLineVm>(), 0, created, errors);
                }
            }
            else
            {
                // 2026-10-25: приход из очереди — сверка с сервером, потом отправка с ключом задачи (см. SendReceiptWithStateAsync).
                var sent = await SendReceiptWithStateAsync(st, supplier, body, ready, errors, ct).ConfigureAwait(false);
                if (!sent.Ok)
                    return new PostResult(Array.Empty<ReceivingLineVm>(), 0, created, errors);
                receiptId = sent.Id;
                receiptTotal = sent.Total;
                receiptAt = sent.At;
                receiptPriceChanged = sent.PriceChanged;
                receiptKey = st.ReceiptKey;
                receiptNumber = st.ServerNumber;
                posted.AddRange(ready);
            }

            // 2026-10-30 (нумерация закупок и наценка в накладной): приход проведён — закрепляем номер за документом и запоминаем по строкам закупку,
            // наценку, цену продажи и прошлую цену продажи (сервер их в строке прихода не хранит).
            if (!string.IsNullOrEmpty(receiptId))
            {
                if (receiptKey is { Length: > 0 })
                    DocumentNumbering.Store.Bind(DocSeries.Receipt, receiptKey, receiptId, receiptNumber); // 2026-11-06 (Б-3): закрепляется серверный номер, а не номер кассы
                ReceiptMarkupLog.Record(receiptId, ready);
                CarcassJournal.OnReceiptPosted(receiptId, receiptNumber ?? "", receiptAt, supplier.Id, supplier.Name, ready); // 2026-12-12: «Учёт мяса» — строки с меткой туши попадают в журнал туш
            }

            // Цена продажи в документ прихода не входит — у сайта она тоже пишется в товар
            // отдельным запросом, и только если её поменяли. Так же — поправленные в приёмке
            // название и единица товара со склада.
            // 2026-10-19, ревью: у нового товара цена задана при создании — сравниваем с ней, а не с OriginalSalePrice (0), иначе
            // каждый новый товар получал лишний PATCH цены.
            bool PriceChanged(ReceivingLineVm l) => l.IsNew
                ? CreatedPriceTryGet(st, l, out var createdAt) && Math.Abs(l.SalePrice - createdAt) > 0.004
                : Math.Abs(l.SalePrice - l.OriginalSalePrice) > 0.004;
            // 2026-10-22 (закупки как в вебе): какой должна остаться цена продажи — поправленная в приёмке (явный выбор), у нового товара —
            // заданная при создании, иначе — та, что была на сервере до прихода.
            var priceTargets = new List<(ReceivingLineVm Line, double Target)>();
            // 2026-10-27 (Ск-7): цели «цена до прихода» (не выбор кассира) — возврат такой цены сверяется с тем, что сервер сделал сам (см. RestoreSalePricesAsync).
            var priceBeforeTargets = new HashSet<ReceivingLineVm>();
            foreach (var l in ready)
            {
                if (PriceChanged(l))
                    priceTargets.Add((l, l.SalePrice));
                else if (l.IsNew && CreatedPriceTryGet(st, l, out var createdPrice))
                    priceTargets.Add((l, createdPrice));
                else if (!l.IsNew && PriceBeforeTryGet(st, l, out var before))
                {
                    priceTargets.Add((l, before));
                    priceBeforeTargets.Add(l);
                }
            }
            // 2026-10-24 (Б0, ТЗ «Склад» 4.2): цена продажи и наценка уходят вместе ({price, markup_percent}, как карточка товара), чтобы закупка,
            // продажа и наценка на сервере были согласованы. Строка попадает сюда, если цену продажи поправили, закупка изменилась (цена
            // продажи остаётся прежней, наценка пересчитывается под новую закупку) или это товар из общей базы CRM (его закупка пришла только
            // документом прихода, наценки на сервере нет). Новый товар «своей» карточкой наценку получил при создании.
            bool PurchaseChanged(ReceivingLineVm l) => !l.IsNew && Math.Abs(l.PurchasePrice - l.OriginalPurchasePrice) > 0.00005;
            // 2026-11-05 (функция 11): доп. расходы прихода — себестоимость пишется в карточку отдельным PATCH (документ и долг поставщику остаются по накладной).
            bool NeedsPricePatch(ReceivingLineVm l) => PriceChanged(l) || PurchaseChanged(l) || l.Source == ReceivingSource.GlobalBase || l.LandedExtraPerUnit > 0
                                                       || (l.IsBonus && !l.IsNew);
            // 2026-12-03: приход с бонусной строкой записал бы в карточку закупку 0 — возвращаем себестоимость: цену платной строки того же товара из этого прихода,
            // а если все строки товара бонусные — прежнюю закупку карточки.
            double BonusCardCost(ReceivingLineVm bonus) =>
                ready.LastOrDefault(o => !o.IsBonus && string.Equals(o.ProductId, bonus.ProductId, StringComparison.OrdinalIgnoreCase)) is { } paid ? paid.CostPrice : bonus.OriginalPurchasePrice;
            double SaleToWrite(ReceivingLineVm l) =>
                priceTargets.FirstOrDefault(t => ReferenceEquals(t.Line, l)) is { Line: not null, Target: > 0 } t ? t.Target : l.SalePrice;
            var verifiedSale = new HashSet<ReceivingLineVm>(ReferenceEqualityComparer.Instance); // 2026-11-07: строки, у которых ответ PATCH уже показал нужную цену — повторно не читаем
            foreach (var line in ready.Where(l => NeedsPricePatch(l) || l.NameOrUnitChanged))
            {
                if (st is { Interrupted: true })
                    break;
                if (st is not null && st.IsPriceStepDone(line))
                    continue; // 2026-11-06: офлайн-приход — этот PATCH прошёл при прошлой попытке, делаем только недоделанное
                st?.SetStep($"запись цены/себестоимости «{line.ProductName}»"); // 2026-12-16
                try
                {
                    var fields = new Dictionary<string, object?>();
                    if (NeedsPricePatch(line))
                    {
                        var sale = SaleToWrite(line);
                        // 2026-10-27 (ревью Ск-7): у товара, у которого менялась только закупка, цены «до» и явного выбора нет (сервер с price_changed цену «до» не читали) —
                        // раньше сюда уходила l.SalePrice, то есть цена из каталога ЭТОГО ПК, и затирала более новую цену с сайта/из программы владельца. Теперь пишем ту цену,
                        // что на сервере СЕЙЧАС (GET товара): цена продажи не меняется, обновляется только наценка под новую закупку. Не прочиталась — цену не пишем вовсе.
                        if (!line.IsNew && line.Source != ReceivingSource.GlobalBase && !priceTargets.Any(t => ReferenceEquals(t.Line, line) && t.Target > 0))
                        {
                            var nowPrices = await ReadSalePricesAsync([line.ProductId!], ct).ConfigureAwait(false);
                            sale = nowPrices.TryGetValue(line.ProductId!, out var serverNow) && serverNow > 0 ? serverNow : 0;
                            if (sale <= 0)
                                PosLogger.Log($"PRICE_SYNC: цена продажи товара {line.ProductId} на сервере не прочитана — после прихода цену и наценку не пишем (цена из каталога ПК могла устареть).", "PRICE_SYNC");
                        }
                        var cardCost = line.IsBonus ? BonusCardCost(line) : line.CostPrice;
                        if (line.IsBonus && cardCost > 0)
                            fields["purchase_price"] = Math.Round(cardCost, ReceivingPricing.PurchaseDecimals, MidpointRounding.AwayFromZero);
                        if (sale > 0)
                        {
                            fields["price"] = sale;
                            // 2026-11-05 (функция 11): с доп. расходами в карточку пишется себестоимость (накладная + доля расходов) и наценка от неё;
                            // только вместе с ценой продажи, чтобы сервер не пересчитал цену от новой закупки сам.
                            if (line.LandedExtraPerUnit > 0 && !line.IsBonus)
                                fields["purchase_price"] = Math.Round(line.CostPrice, ReceivingPricing.PurchaseDecimals, MidpointRounding.AwayFromZero);
                            if (ReceivingPricing.MarkupPercent(cardCost, sale) is { } markup)
                                fields["markup_percent"] = markup;
                        }
                        else if (line.LandedExtraPerUnit > 0)
                            errors.Add(Tr.T($"{line.ProductName}: приход проведён, но себестоимость с доставкой не записана (цена продажи на сервере не прочитана) — поправьте закупку в карточке товара.",
                                $"{line.ProductName}: кирүү өткөрүлдү, бирок жеткирүү менен өздүк баа жазылган жок (сервердеги сатуу баасы окулган жок) — товар карточкасындагы сатып алуу баасын оңдоңуз.",
                                $"{line.ProductName}: the delivery is posted, but the landed cost was not saved (the selling price could not be read from the server) — fix the purchase price in the product card.",
                                $"{line.ProductName}: giriş işlendi ancak nakliye dahil maliyet yazılmadı (sunucudaki satış fiyatı okunamadı) — ürün kartında alış fiyatını düzeltin.",
                                $"{line.ProductName}: kirim o'tkazildi, lekin yetkazib berish bilan tannarx yozilmadi (serverdagi sotuv narxi o'qilmadi) — mahsulot kartasida xarid narxini to'g'rilang."));
                    }
                    AddNameAndUnit(line, fields);
                    if (fields.Count == 0)
                    {
                        st?.MarkPriceStepDone(line);
                        continue; // 2026-10-27 (Ск-7): цену не пишем, названия/единицы менять нечего — пустой PATCH не шлём
                    }
                    line.ApplyAllows(fields); // 2026-12-05
                    var patchResponse = await Api.PatchProductFieldsAsync(line.ProductId!, fields, ct).ConfigureAwait(false);
                    ServerPriceContract.Observe(patchResponse);
                    // 2026-11-07: ответ PATCH показывает цену продажи — совпала с записанной (проверено), нет — второй запрос и запись в итог приёмки.
                    if (fields.TryGetValue("price", out var sentPrice) && sentPrice is double sentSale
                        && await EnsureSalePriceAsync(line, sentSale, line.IsBonus ? BonusCardCost(line) : line.CostPrice, patchResponse, errors, ct).ConfigureAwait(false) == true)
                        verifiedSale.Add(line);
                    st?.MarkPriceStepDone(line);
                }
                catch (Exception ex) when (Soft(ex))
                {
                    // 2026-11-06: офлайн-приход — сеть/таймаут/5xx: шаг повторит очередь (приход уже создан, повторяется только PATCH); отказ сервера по существу (4xx) — не повторяем.
                    if (st is not null)
                    {
                        if (IsQueueRetryable(ex))
                        {
                            st.NoteFailure(ex);
                            st.Interrupted = true;
                        }
                        else
                            st.MarkPriceStepDone(line);
                    }
                    var why = Msg(ex);
                    errors.Add(Tr.T($"{line.ProductName}: товар принят, но цена продажи не обновилась — {why}",
                        $"{line.ProductName}: товар кабыл алынды, бирок сатуу баасы жаңырган жок — {why}",
                        $"{line.ProductName}: the product was received, but the selling price wasn't updated — {why}",
                        $"{line.ProductName}: ürün kabul edildi ancak satış fiyatı güncellenmedi — {why}",
                        $"{line.ProductName}: mahsulot qabul qilindi, lekin sotuv narxi yangilanmadi — {why}"));
                    if (st is not null && ex is OperationCanceledException)
                        st.Interrupted = true;
                }
            }

            st?.SetStep("проверка цен продажи после прихода"); // 2026-12-16
            // 2026-10-22 (закупки как в вебе): цена продажи после прихода не должна смениться без явного выбора — возвращаем.
            // 2026-10-25: приход в фоне — оборвалась связь на полпути: приход уже проведён, возврат цены не проверен (предупреждение, не повтор).
            if (st is { Interrupted: true })
                errors.Add(Tr.T("Приход проведён, но цены продажи после него не проверены (нет ответа сервера) — проверьте цены в карточках товаров.",
                    "Кабыл алуу өткөрүлдү, бирок андан кийинки сатуу баалары текшерилген жок (сервер жооп берген жок) — баасын товар карточкаларынан текшериңиз.",
                    "The delivery is posted, but selling prices after it were not checked (no answer from the server) — check the prices in the product cards.",
                    "Mal kabulü işlendi ancak sonraki satış fiyatları kontrol edilemedi (sunucu yanıt vermedi) — fiyatları ürün kartlarından kontrol edin.",
                    "Kirim o'tkazildi, lekin undan keyingi sotuv narxlari tekshirilmadi (server javob bermadi) — narxlarni mahsulot kartalarida tekshiring."));
            else if (receiptPriceChanged == false || (receiptPriceChanged is null && ServerPriceContract.ServerKeepsSalePrice))
            {
                // 2026-10-27 (Б-06 сервера, PRICE_SYNC): сервер сам сказал, что приход цену продажи не менял, — «возврат цены» опасен: он вернул бы
                // «прежнюю» цену, которую кто-то мог законно поменять за время приёмки (на сайте, в программе владельца). Поле price_changed нет —
                // прежнее поведение (else ниже).
                // 2026-11-07: но слепо верить флагу нельзя (см. выше) — у строк с изменившейся закупкой (единственный случай пересчёта) цену на сервере сверяем с целью и при расхождении возвращаем.
                PosLogger.Log("PRICE_SYNC: сервер сообщил price_changed=false — возврат цен продажи после прихода пропущен (сверка только у строк с новой закупкой).", "PRICE_SYNC");
                try
                {
                    var recheck = priceTargets.Where(t => PurchaseDiffers(t.Line) && !verifiedSale.Contains(t.Line)).ToList();
                    if (recheck.Count > 0)
                        await RestoreSalePricesAsync(recheck, errors, ct, priceBeforeTargets, announce: true).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (st is not null && !st.IsStopping(ct))
                {
                    st.Interrupted = true;
                    errors.Add(NoAnswerText);
                }
            }
            else
            {
                try
                {
                    await RestoreSalePricesAsync(priceTargets.Where(t => !verifiedSale.Contains(t.Line)).ToList(), errors, ct, priceBeforeTargets, announce: true).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (st is not null && !st.IsStopping(ct))
                {
                    st.Interrupted = true;
                    errors.Add(NoAnswerText);
                }
            }
            // 2026-11-06: офлайн-приход — документ создан, а шаги после него прервала сеть: очередь вернётся и сделает только их (PostStepsPending сохраняется на диск).
            if (st is not null)
            {
                st.SetPostStepsPending(st.Interrupted);
                if (st.Interrupted)
                    PosLogger.Log($"Приход из очереди: приход {receiptId} создан, но шаги после него (цены/себестоимость) не завершены — повторим только их.", "STOCK");
            }
        }
        else
        {
            // 3. Без поставщика — как у сайта: остаток и цены пишутся в сам товар. Остаток
            //    берётся свежий с сервера, а не из каталога кассы: за время приёмки товар могли
            //    продать на другой кассе.
            await ForEachLineAsync(ready, degree, l => l.ProductId!, ct, async line =>
            {
                if (st is { Interrupted: true })
                    return;
                st?.SetStep($"запись остатка «{line.ProductName}»"); // 2026-12-16
                try
                {
                    // 2026-10-30: товар только что создан этим же вызовом с остатком 0 и прошлых записей остатка у него нет — читать остаток незачем (был GET на каждую новую строку).
                    bool justCreated;
                    lock (createdNow)
                        justCreated = degree > 1 && line.IsNew && createdNow.Contains(line); // только в задачах мастера загрузки: обычная приёмка читает остаток, как раньше
                    justCreated &= !PatchTryGet(st, line, out _);
                    var current = justCreated ? null : await Api.ProductsDetailAsync(line.ProductId!, ct).ConfigureAwait(false);
                    var stock = justCreated ? 0 : current is { } c ? Num(c, "quantity") : line.StockBefore;

                    // 2026-10-15, ревью: прошлое «Провести» уже записало этот остаток (ответ потерялся) — не прибавляем
                    // количество второй раз, только цены/название (см. _pendingStockPatches).
                    // 2026-10-16, ревью: три исхода по свежему остатку (см. PendingStockPatch). Прибавка — всегда к остатку
                    // до первой попытки: и поправленное после таймаута количество строки не задвоится.
                    var preStock = stock;
                    if (PatchTryGet(st, line, out var pending))
                    {
                        if (current is not null && Math.Abs(stock - pending.Target) < 0.0005)
                            preStock = pending.PreStock;
                        else if (current is null || Math.Abs(stock - pending.PreStock) >= 0.0005)
                        {
                            var stockText = current is null ? "?" : stock.ToString("0.###", CultureInfo.CurrentCulture);
                            PosLogger.Log($"Приёмка: товар {line.ProductId} — прошлый PATCH остатка без ответа, остаток сейчас {stockText} (до прибавки {pending.PreStock:0.###}, записывали {pending.Target:0.###}) — количество не прибавляем, нужна проверка.", "WARNING");
                            AddErr(Tr.T(
                                $"{line.ProductName}: прошлая попытка провести строку осталась без ответа сервера, а остаток с тех пор изменился (сейчас {stockText}, до прибавки было {pending.PreStock:0.###}, записывали {pending.Target:0.###}) — не понять, прибавилось ли количество. Повторно НЕ прибавлено, чтобы не задвоить. Проверьте остаток товара (например, ревизией): если количество прибавилось — удалите строку (✕), если нет — удалите строку и добавьте товар заново.",
                                $"{line.ProductName}: сапты өткөрүүнүн мурунку аракети сервердин жообусуз калды, ал эми калдык андан бери өзгөрдү (азыр {stockText}, кошууга чейин {pending.PreStock:0.###} болчу, {pending.Target:0.###} жазылган) — саны кошулганы белгисиз. Эки эсе болбосун деп кайра КОШУЛГАН ЖОК. Товардын калдыгын текшериңиз (мисалы, ревизия менен): саны кошулган болсо — сапты өчүрүңүз (✕), кошулбаса — сапты өчүрүп, товарды кайра кошуңуз.",
                                $"{line.ProductName}: the previous attempt to post this line got no reply from the server, and the stock has changed since then (now {stockText}, before adding it was {pending.PreStock:0.###}, {pending.Target:0.###} was written) — it is unclear whether the quantity was added. It was NOT added again to avoid doubling. Check the product stock (e.g. with a stocktake): if the quantity was added, remove the line (✕); if not, remove the line and add the product again.",
                                $"{line.ProductName}: bu satırı işlemeye yönelik önceki deneme sunucudan yanıt alamadı ve stok o zamandan beri değişti (şu an {stockText}, eklemeden önce {pending.PreStock:0.###} idi, {pending.Target:0.###} yazılmıştı) — miktarın eklenip eklenmediği belli değil. İki katına çıkmasın diye tekrar EKLENMEDİ. Ürün stoğunu kontrol edin (ör. sayımla): miktar eklendiyse satırı silin (✕), eklenmediyse satırı silip ürünü yeniden ekleyin.",
                                $"{line.ProductName}: qatorni o'tkazishning oldingi urinishi serverdan javobsiz qoldi, qoldiq esa o'shandan beri o'zgardi (hozir {stockText}, qo'shishdan oldin {pending.PreStock:0.###} edi, {pending.Target:0.###} yozilgan) — miqdor qo'shilgan-qo'shilmagani noma'lum. Ikki baravar bo'lmasligi uchun qayta QO'SHILMADI. Mahsulot qoldig'ini tekshiring (masalan, inventarizatsiya bilan): miqdor qo'shilgan bo'lsa — qatorni o'chiring (✕), qo'shilmagan bo'lsa — qatorni o'chirib, mahsulotni qayta qo'shing."));
                            st?.SetOutcome(line, "check");
                            return;
                        }
                    }
                    var target = Math.Round(preStock + line.Quantity, 6); // 2026-10-31: только шум double (оба слагаемых уже до 3 знаков)

                    var fields = new Dictionary<string, object?>();
                    // 2026-11-05 (функция 11): без поставщика долга нет — в карточку сразу идёт себестоимость (CostPrice = закупка + доля расходов; без расходов = закупка).
                    if (!line.IsBonus) // 2026-12-03: бонус себестоимость карточки не меняет
                        fields["purchase_price"] = Math.Round(line.CostPrice, ReceivingPricing.PurchaseDecimals, MidpointRounding.AwayFromZero); // 2026-11-01: PATCH товара принимает 4 знака (проверка бэкенда)
                    // 2026-11-06 (жалоба «Орук маркет»): цена продажи уходит в товар только если она есть, и только у строк, где она новая / изменена в этом приходе / нужна вместе с новой
                    // закупкой (чтобы сервер не пересчитал её сам). «Оставить без цены» (0) и нетронутая цена существующего товара в PATCH не попадают.
                    if (ShouldWriteSalePrice(line))
                    {
                        fields["price"] = line.SalePrice;
                        // 2026-10-24 (Б0, ТЗ «Склад» 4.2): наценка вместе с закупкой и продажей, как карточка товара.
                        if (ReceivingPricing.MarkupPercent(line.CardCost, line.SalePrice) is { } markupPercent)
                            fields["markup_percent"] = markupPercent;
                    }
                    if (Math.Abs(stock - target) < 0.0005)
                        PosLogger.Log($"Приёмка: остаток товара {line.ProductId} уже {stock:0.###} — прошлая попытка дошла, количество повторно не прибавляем.", "CATALOG");
                    else
                    {
                        fields["quantity"] = target;
                        PatchSet(st, line, preStock, target);
                    }
                    AddNameAndUnit(line, fields);
                    line.ApplyAllows(fields); // 2026-12-05
                    JsonElement noSupplierResponse = default;
                    try
                    {
                        noSupplierResponse = await Api.PatchProductFieldsAsync(line.ProductId!, fields, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (fields.ContainsKey("quantity") && !PendingIdempotencyKey.IsOutcomeUnknown(ex))
                    {
                        // 2026-10-16, ревью: отказ сервера по существу (4xx, кроме 408/429) — этот остаток не записан, на
                        // сервере по-прежнему stock: без прошлой дошедшей прибавки помнить нечего, с ней — помним её.
                        if (Math.Abs(stock - preStock) < 0.0005)
                            PatchRemove(st, line);
                        else
                            PatchSet(st, line, preStock, stock);
                        throw;
                    }
                    PatchRemove(st, line);
                    // 2026-11-07: ответ PATCH показал не ту цену продажи, что записали (сервер пересчитал по наценке товара) — вернуть введённую и сказать об этом (остаток к этому моменту уже записан).
                    if (fields.TryGetValue("price", out var writtenPrice) && writtenPrice is double writtenSale)
                        await EnsureSalePriceAsync(line, writtenSale, line.CardCost, noSupplierResponse, errors, ct).ConfigureAwait(false);
                    lock (posted)
                        posted.Add(line);
                    st?.SetOutcome(line, "posted");
                }
                catch (Exception ex) when (Soft(ex))
                {
                    var why = Msg(ex);
                    NoteLineFailure(st, line, ex);
                    // 2026-10-03, живой случай: у товара есть дубль с тем же штрихкодом — сервер на любое
                    // изменение дубля отвечает 500. Говорим кассиру, что делать, а не «внутренняя ошибка».
                    if (DuplicateOf(line) is { } dup)
                    {
                        if (ex is not OperationCanceledException)
                            st?.SetOutcome(line, "rejected");
                        AddErr(Tr.T($"{line.ProductName}: не принят — на складе два товара со штрихкодом {line.Barcode} (второй: «{dup}»). Удалите лишний на складе и повторите.",
                            $"{line.ProductName}: кабыл алынган жок — кампада {line.Barcode} штрихкоддуу эки товар бар (экинчиси: «{dup}»). Ашыкчасын өчүрүп, кайталаңыз.",
                            $"{line.ProductName}: not received — the warehouse has two products with barcode {line.Barcode} (the other: “{dup}”). Delete the extra one and retry.",
                            $"{line.ProductName}: kabul edilmedi — depoda {line.Barcode} barkodlu iki ürün var (diğeri: «{dup}»). Fazlasını silip tekrar deneyin.",
                            $"{line.ProductName}: qabul qilinmadi — omborda {line.Barcode} shtrix-kodli ikkita mahsulot bor (ikkinchisi: «{dup}»). Ortiqchasini o'chirib, qayta urining."));
                        return;
                    }
                    AddErr(Tr.T($"{line.ProductName}: не принят — {why}",
                        $"{line.ProductName}: кабыл алынган жок — {why}",
                        $"{line.ProductName}: not received — {why}",
                        $"{line.ProductName}: kabul edilmedi — {why}",
                        $"{line.ProductName}: qabul qilinmadi — {why}"));
                }
            });
        }

        // 3а. 2026-10-06 (О-70): приёмка сеткой — прибавляем остатки размеров. Сервер сам выравнивает остаток товара по сумме
        //     размеров, поэтому это делается после прихода и правки товара выше (иначе их остаток перезаписал бы размеры).
        foreach (var line in posted.Where(l => l.VariantQuantities is { Count: > 0 }))
        {
            // 2026-10-25: размеры прибавляются один раз: начато в прошлой попытке (оборвалась) или связь пропала — только предупреждение.
            if (st is not null)
            {
                if (st.VariantsTouched(line, out var variantsDone))
                {
                    if (!variantsDone)
                        errors.Add(VariantsCheckText(line.ProductName));
                    continue;
                }
                if (st.Interrupted)
                {
                    errors.Add(VariantsCheckText(line.ProductName));
                    continue;
                }
                st.MarkVariants(line, false);
            }
            st?.SetStep($"остатки размеров «{line.ProductName}»"); // 2026-12-16
            try
            {
                var fresh = await Api.GetProductVariantsAsync(line.ProductId!, ct).ConfigureAwait(false);
                foreach (var (variantId, qty) in line.VariantQuantities!)
                {
                    var v = fresh.FirstOrDefault(x => string.Equals(x.Id, variantId, StringComparison.OrdinalIgnoreCase));
                    if (v is null || qty <= 0)
                        continue;
                    v.Quantity = Math.Round(v.Quantity + qty, 6); // 2026-10-31: только шум double
                    await Api.SaveProductVariantAsync(line.ProductId!, v, ct).ConfigureAwait(false);
                }
                ProductVariantCache.Put(line.ProductId!, await Api.GetProductVariantsAsync(line.ProductId!, ct).ConfigureAwait(false));
                PosLogger.Log($"Приёмка: размеры товара {line.ProductId} пополнены ({line.VariantSummary}).", "CATALOG");
                st?.MarkVariants(line, true);
            }
            catch (Exception ex) when (Soft(ex))
            {
                var why = Msg(ex);
                errors.Add(Tr.T($"{line.ProductName}: товар принят, но остатки размеров не обновились — {why}. Проверьте в «Размеры и цвета».",
                    $"{line.ProductName}: товар кабыл алынды, бирок өлчөмдөрдүн калдыгы жаңырган жок — {why}.",
                    $"{line.ProductName}: received, but the size stock was not updated — {why}.",
                    $"{line.ProductName}: kabul edildi ancak beden stokları güncellenmedi — {why}.",
                    $"{line.ProductName}: qabul qilindi, lekin o'lchamlar qoldig'i yangilanmadi — {why}."));
                if (st is not null && ex is OperationCanceledException)
                    st.Interrupted = true;
            }
        }

        // 2026-11-27 (владелец: «при приёмке добавь возможность добавлять оптовую цену тоже»): оптовая цена строки пишется в карточку отдельным PATCH {wholesale_price}.
        // Только у строк, где она задана (>0): пустая оптовая цена товар не трогает. Новый товар «своей» карточкой получил её при создании (createdNow) — второй раз не пишем;
        // товар из общей базы CRM и существующий товар склада — PATCH. Не записалась — приход проведён, строка в итоге с пометкой (как цена продажи).
        foreach (var line in posted.Where(l => l.WholesalePrice > 0 && !string.IsNullOrWhiteSpace(l.ProductId) && !createdNow.Contains(l)))
        {
            if (st is { Interrupted: true })
                break;
            st?.SetStep($"оптовая цена «{line.ProductName}»"); // 2026-12-16
            try
            {
                var wholesale = new Dictionary<string, object?> { ["wholesale_price"] = line.WholesalePrice };
                line.ApplyAllows(wholesale); // 2026-12-05
                await Api.PatchProductFieldsAsync(line.ProductId!, wholesale, ct).ConfigureAwait(false);
                PosLogger.Log($"Приёмка: оптовая цена товара {line.ProductId} записана ({line.WholesalePrice:0.###}).", "CATALOG");
            }
            catch (Exception ex) when (Soft(ex))
            {
                var why = Msg(ex);
                errors.Add(Tr.T($"{line.ProductName}: товар принят, но оптовая цена не записана — {why}",
                    $"{line.ProductName}: товар кабыл алынды, бирок көтөрмө баасы жазылган жок — {why}",
                    $"{line.ProductName}: the product was received, but the wholesale price wasn't saved — {why}",
                    $"{line.ProductName}: ürün kabul edildi ancak toptan fiyat yazılmadı — {why}",
                    $"{line.ProductName}: mahsulot qabul qilindi, lekin ulgurji narx yozilmadi — {why}"));
                if (st is not null && ex is OperationCanceledException)
                    st.Interrupted = true;
            }
        }

        // 4. История закупок товара — локально. С поставщиком она есть и на сервере (документ
        //    «Закупки»), но цену продажи на момент приёмки помнит только касса.
        // 2026-11-06: В5 Л-4 (шаг 3) — вся история прихода одной транзакцией (раньше — соединение и fsync на каждую строку: 50 строк ≈ 41–48 мс, на HDD до 2 с).
        try
        {
            // 2026-11-06: повтор дозавершения не задваивает историю — каждая строка пишется один раз (отметка в состоянии задачи).
            var historyLines = st is null ? posted : posted.Where(st.TryMarkHistory).ToList();
            AppendHistoryBatch(historyLines, supplier?.Name, employee, receiptId, st?.ReceivedAt);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Приёмка: история закупок не записана: {ex.Message}", "WARNING");
        }

        return new PostResult(posted, posted.Sum(l => l.LineTotal), created, errors, receiptId, receiptTotal, receiptAt, receiptKey, receiptNumber);
    }

    /// <summary>2026-10-30: строки прихода — по одной (degree ≤ 1, как раньше) или по несколько сразу. Строки с одним ключом (штрихкод / товар) идут друг за другом:
    /// остаток пишется абсолютным числом «прочитанное + принятое», две такие записи параллельно потеряли бы одну прибавку. Пока сервер просит паузу (429) — ждём её.</summary>
    private static async Task ForEachLineAsync(IReadOnlyList<ReceivingLineVm> items, int degree, Func<ReceivingLineVm, string> key, CancellationToken ct, Func<ReceivingLineVm, Task> body)
    {
        if (degree <= 1 || items.Count <= 1)
        {
            foreach (var item in items)
                await body(item).ConfigureAwait(false);
            return;
        }
        var groups = items.GroupBy(key, StringComparer.OrdinalIgnoreCase).Select(g => g.ToList()).ToList();
        await Parallel.ForEachAsync(groups, new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = ct }, async (group, token) =>
        {
            foreach (var item in group)
            {
                var block = ApiThrottle.RemainingBlock;
                if (block > TimeSpan.Zero)
                    await Task.Delay(block, token).ConfigureAwait(false);
                await body(item).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
    }

    /// <summary>2026-10-22 (закупки как в вебе): цены продажи товаров на сервере (GET товара, до 4 запросов сразу). Не прочитанные —
    /// не в словаре (проверки после прихода для них не будет, только журнал).</summary>
    private async Task<Dictionary<string, double>> ReadSalePricesAsync(IEnumerable<string> productIds, CancellationToken ct)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        using var gate = new SemaphoreSlim(4, 4);
        var tasks = productIds.Distinct(StringComparer.OrdinalIgnoreCase).Select(async id =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (await Api.ProductsDetailAsync(id, ct).ConfigureAwait(false) is { ValueKind: JsonValueKind.Object } c && c.TryGetProperty("price", out _))
                    lock (result)
                        result[id] = Num(c, "price");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PosLogger.Log($"Приход: цена продажи товара {id} до прихода не прочитана: {ex.Message}", "WARNING");
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return result;
    }

    /// <summary>2026-10-22 (закупки как в вебе): после прихода от поставщика — цена продажи каждого принятого товара на сервере
    /// (GET товара, до 4 запросов сразу). Отличается от нужной (поправленной в приёмке или прежней) — сервер пересчитал её сам
    /// (наценка от новой цены закупки): PATCH нужной цены и запись в журнал. Не прочитать — предупреждение (приход уже проведён).</summary>
    public async Task<int> RestoreSalePricesAsync(IReadOnlyList<(ReceivingLineVm Line, double Target)> targets, List<string>? errors, CancellationToken ct = default,
        IReadOnlySet<ReceivingLineVm>? priceBeforeTargets = null, bool announce = false)
    {
        var restored = 0;
        using var gate = new SemaphoreSlim(4, 4);
        var tasks = targets.Where(x => !string.IsNullOrWhiteSpace(x.Line.ProductId) && x.Target > 0).Select(async x =>
        {
            var line = x.Line;
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var current = await Api.ProductsDetailAsync(line.ProductId!, ct).ConfigureAwait(false);
                if (current is not { } c || c.ValueKind != JsonValueKind.Object || !c.TryGetProperty("price", out _))
                    return;
                var serverPrice = Num(c, "price");
                if (Math.Abs(serverPrice - x.Target) <= 0.004)
                    return;
                // 2026-10-27 (ревью Ск-7): цель — цена «до прихода», а не выбор кассира. Возвращаем её, только если цену мог пересчитать сам сервер (закупка реально изменилась,
                // цена сдвинулась в ту же сторону). Закупка не менялась или цена пошла в другую сторону — её поменяли на сайте/в программе владельца за время приёма: не затираем.
                if (priceBeforeTargets is not null && priceBeforeTargets.Contains(line) && !ServerCouldHaveRecalculated(line, x.Target, serverPrice))
                {
                    PosLogger.Log($"PRICE_SYNC: у товара {line.ProductId} цена на сервере {serverPrice:0.##} отличается от «до прихода» {x.Target:0.##}, но не из-за новой закупки ({line.OriginalPurchasePrice:0.##} → {line.PurchasePrice:0.##}) — цену не возвращаем.", "PRICE_SYNC");
                    return;
                }
                // 2026-11-07: вместе с ценой уходит и наценка ({price, markup_percent}, как карточка товара) — иначе на сервере оставались пересчитанные «20 %» от прошлой наценки.
                var restoreFields = new Dictionary<string, object?> { ["price"] = x.Target };
                if (ReceivingPricing.MarkupPercent(line.CardCost, x.Target) is { } restoreMarkup)
                    restoreFields["markup_percent"] = restoreMarkup;
                line.ApplyAllows(restoreFields); // 2026-12-05
                var restoreResponse = await Api.PatchProductFieldsAsync(line.ProductId!, restoreFields, ct).ConfigureAwait(false);
                Interlocked.Increment(ref restored);
                PosLogger.Log($"Приход: у товара {line.ProductId} цена продажи после прихода {serverPrice:0.##} вместо {x.Target:0.##} (сервер пересчитал от цены закупки {line.PurchasePrice:0.##}) — возвращена {x.Target:0.##}.", "STOCK");
                // 2026-11-07: владельцу — «Сервер изменил цену продажи с 60 на 48 — исправлено / не удалось» (ответ PATCH сверяется с целью).
                if (announce && errors is not null)
                {
                    var after = CardPrice(restoreResponse) ?? x.Target;
                    var to = x.Target.ToString("0.##");
                    var from = serverPrice.ToString("0.##");
                    var done = Math.Abs(after - x.Target) <= 0.004;
                    lock (gate)
                        errors.Add(done
                            ? Tr.T($"{line.ProductName}: сервер изменил цену продажи с {to} на {from} — исправлено, цена {to}.",
                                $"{line.ProductName}: сервер сатуу баасын {to} дан {from} га өзгөрттү — оңдолду, баасы {to}.",
                                $"{line.ProductName}: the server changed the selling price from {to} to {from} — fixed, the price is {to}.",
                                $"{line.ProductName}: sunucu satış fiyatını {to} değerinden {from} değerine değiştirdi — düzeltildi, fiyat {to}.",
                                $"{line.ProductName}: server sotuv narxini {to} dan {from} ga o'zgartirdi — to'g'rilandi, narx {to}.")
                            : Tr.T($"{line.ProductName}: сервер изменил цену продажи с {to} на {from}, вернуть не удалось (сейчас {after:0.##}) — поправьте цену в карточке товара.",
                                $"{line.ProductName}: сервер сатуу баасын {to} дан {from} га өзгөрттү, кайтаруу мүмкүн болгон жок (азыр {after:0.##}) — баасын товар карточкасынан оңдоңуз.",
                                $"{line.ProductName}: the server changed the selling price from {to} to {from} and it could not be restored (now {after:0.##}) — fix the price in the product card.",
                                $"{line.ProductName}: sunucu satış fiyatını {to} değerinden {from} değerine değiştirdi ve geri alınamadı (şu an {after:0.##}) — fiyatı ürün kartında düzeltin.",
                                $"{line.ProductName}: server sotuv narxini {to} dan {from} ga o'zgartirdi, qaytarib bo'lmadi (hozir {after:0.##}) — narxni mahsulot kartasida to'g'rilang."));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PosLogger.Log($"Приход: цена продажи товара {line.ProductId} после прихода не проверена: {ex.Message}", "WARNING");
                lock (gate)
                    errors?.Add(Tr.T($"{line.ProductName}: принят; проверьте цену продажи в карточке — сервер мог пересчитать её от цены закупки ({ex.Message}).",
                        $"{line.ProductName}: кабыл алынды; карточкадан сатуу баасын текшериңиз — сервер аны сатып алуу баасынан кайра эсептеши мүмкүн ({ex.Message}).",
                        $"{line.ProductName}: received; check the selling price in the card — the server may have recalculated it from the purchase price ({ex.Message}).",
                        $"{line.ProductName}: kabul edildi; karttaki satış fiyatını kontrol edin — sunucu onu alış fiyatından yeniden hesaplamış olabilir ({ex.Message}).",
                        $"{line.ProductName}: qabul qilindi; kartadagi sotuv narxini tekshiring — server uni xarid narxidan qayta hisoblagan bo'lishi mumkin ({ex.Message})."));
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return restored;
    }

    /// <summary>2026-10-27 (Ск-7): цена на сервере после прихода отличается от «до прихода» — могла ли её пересчитать сам сервер от новой закупки: закупка реально изменилась
    /// и цена сдвинулась в ту же сторону. Иначе цену поменял кто-то другой.</summary>
    public static bool ServerCouldHaveRecalculated(ReceivingLineVm line, double priceBefore, double serverPrice)
    {
        var purchaseDelta = line.PurchasePrice - line.OriginalPurchasePrice;
        if (Math.Abs(purchaseDelta) <= 0.004)
            return false;
        var priceDelta = serverPrice - priceBefore;
        return purchaseDelta > 0 ? priceDelta > 0 : priceDelta < 0;
    }

    // ------------------------------------------------------------------ 2026-10-24 (Б0): «Обновить цены продажи» (расчёт — ReceivingPricing)

    /// <summary>Сколько строк может поправить «Обновить цены продажи (N)»: закупка подорожала, цену продажи не трогали.</summary>
    public static int CountRaisableSalePrices(IEnumerable<ReceivingLineVm> lines) => ReceivingPricing.CountRaisable(lines);

    /// <summary>Превью кнопки «Обновить цены продажи»: закупка было → стало, продажа было → станет, наценка. Ничего не меняет, на сервер не ходит.</summary>
    public static List<SalePriceUpdateRow> PreviewSalePriceUpdate(IEnumerable<ReceivingLineVm> lines, SalePriceRaiseMode mode) =>
        ReceivingPricing.PreviewRaise(lines, mode);

    /// <summary>«Применить к N строкам»: новая цена продажи — в строки приёмки (на сервер уходит только при PostAsync, вместе с markup_percent).</summary>
    public static int ApplySalePriceUpdate(IEnumerable<SalePriceUpdateRow> rows) => ReceivingPricing.ApplyRaise(rows);

    /// <summary>Перед «Провести»: товары, у которых цена продажи изменится («Цена продажи изменится у K товаров»).</summary>
    public static List<ReceivingLineVm> SalePriceChanges(IEnumerable<ReceivingLineVm> lines) => ReceivingPricing.SalePriceChanges(lines);

    /// <summary>Название и единица, поправленные в приёмке у товара со склада, — в карточку.</summary>
    private static void AddNameAndUnit(ReceivingLineVm line, Dictionary<string, object?> fields)
    {
        if (!line.NameOrUnitChanged)
            return;
        if (!string.IsNullOrWhiteSpace(line.ProductName))
            fields["name"] = line.ProductName.Trim();
        fields["unit"] = line.Unit;
    }

    // ------------------------------------------------------------------ история закупок

    private void EnsureTable(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        if (_tableReady)
            return;

        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS ProductPurchaseHistory (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                company_id TEXT,
                product_id TEXT NOT NULL,
                product_name TEXT,
                barcode TEXT,
                quantity REAL NOT NULL,
                unit TEXT,
                purchase_price REAL NOT NULL,
                sale_price REAL,
                supplier_name TEXT,
                receipt_id TEXT,
                employee TEXT,
                at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_purchase_history_product ON ProductPurchaseHistory(product_id);
            """;
        command.ExecuteNonQuery();
        _tableReady = true;
    }

    private void AppendHistory(ReceivingLineVm line, string? supplierName, string? employee, string? receiptId) =>
        AppendHistoryBatch(new[] { line }, supplierName, employee, receiptId);

    /// <summary>2026-11-06: В5 Л-4 (шаг 3, п. 8; замер «Волна 1 — В5»): запись истории закупок всего прихода ОДНОЙ транзакцией, одной подготовленной командой.
    /// Раньше на каждую строку — своё соединение, замок записи и отдельная фиксация при synchronous=FULL (fsync на строку): 50 строк ≈ 41–48 мс, на HDD до 2 с.
    /// Время строк — общая отметка + по одному «тику» на строку, чтобы порядок «позже — новее» (ORDER BY at DESC) остался, как при записи по одной.
    /// Ошибку записи истории вызывающий по-прежнему только журналирует; при сбое пачки строки пробуются по одной, чтобы одна плохая не потеряла остальные.</summary>
    internal void AppendHistoryBatch(IReadOnlyList<ReceivingLineVm> lines, string? supplierName, string? employee, string? receiptId, DateTime? receivedAt = null)
    {
        if (lines.Count == 0)
            return;
        var company = DatabaseService.Instance.CurrentCompany();
        var stamp = receivedAt ?? DateTime.Now; // 2026-11-06: офлайн-приход — в истории закупок время ПРИЁМА, а не отправки
        try
        {
            DatabaseService.Instance.WithConnection(connection =>
            {
                EnsureTable(connection);
                using var transaction = connection.BeginTransaction();
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO ProductPurchaseHistory
                        (company_id, product_id, product_name, barcode, quantity, unit, purchase_price,
                         sale_price, supplier_name, receipt_id, employee, at)
                    VALUES ($company, $product, $name, $barcode, $qty, $unit, $purchase,
                            $sale, $supplier, $receipt, $employee, $at);
                    """;
                var pCompany = command.Parameters.Add("$company", Microsoft.Data.Sqlite.SqliteType.Text);
                var pProduct = command.Parameters.Add("$product", Microsoft.Data.Sqlite.SqliteType.Text);
                var pName = command.Parameters.Add("$name", Microsoft.Data.Sqlite.SqliteType.Text);
                var pBarcode = command.Parameters.Add("$barcode", Microsoft.Data.Sqlite.SqliteType.Text);
                var pQty = command.Parameters.Add("$qty", Microsoft.Data.Sqlite.SqliteType.Real);
                var pUnit = command.Parameters.Add("$unit", Microsoft.Data.Sqlite.SqliteType.Text);
                var pPurchase = command.Parameters.Add("$purchase", Microsoft.Data.Sqlite.SqliteType.Real);
                var pSale = command.Parameters.Add("$sale", Microsoft.Data.Sqlite.SqliteType.Real);
                var pSupplier = command.Parameters.Add("$supplier", Microsoft.Data.Sqlite.SqliteType.Text);
                var pReceipt = command.Parameters.Add("$receipt", Microsoft.Data.Sqlite.SqliteType.Text);
                var pEmployee = command.Parameters.Add("$employee", Microsoft.Data.Sqlite.SqliteType.Text);
                var pAt = command.Parameters.Add("$at", Microsoft.Data.Sqlite.SqliteType.Text);
                pCompany.Value = (object?)company ?? DBNull.Value;
                pSupplier.Value = (object?)supplierName ?? DBNull.Value;
                pReceipt.Value = (object?)receiptId ?? DBNull.Value;
                pEmployee.Value = (object?)employee ?? DBNull.Value;
                for (var i = 0; i < lines.Count; i++)
                {
                    var line = lines[i];
                    pProduct.Value = (object?)line.ProductId ?? DBNull.Value; // как раньше: пустой код товара даст NOT NULL-ошибку этой строки
                    pName.Value = (object?)line.ProductName ?? DBNull.Value;
                    pBarcode.Value = (object?)line.Barcode ?? DBNull.Value;
                    pQty.Value = line.Quantity;
                    pUnit.Value = (object?)line.Unit ?? DBNull.Value;
                    pPurchase.Value = line.PurchasePrice;
                    pSale.Value = line.SalePrice;
                    pAt.Value = stamp.AddTicks(i).ToString("o", CultureInfo.InvariantCulture);
                    command.ExecuteNonQuery();
                }
                transaction.Commit();
            });
        }
        catch (Exception ex) when (lines.Count > 1)
        {
            // Пачка откатилась целиком (например, у одной строки нет кода товара): пишем по одной, плохая строка не должна терять остальные.
            PosLogger.Log($"Приёмка: пачка истории закупок не записана ({ex.Message}), пишу строки по одной.", "WARNING");
            for (var i = 0; i < lines.Count; i++)
            {
                try
                {
                    AppendHistoryBatch(new[] { lines[i] }, supplierName, employee, receiptId, receivedAt);
                }
                catch (Exception lineEx)
                {
                    PosLogger.Log($"Приёмка: строка истории закупок не записана: {lineEx.Message}", "WARNING");
                }
            }
        }
    }

    /// <summary>2026-11-06: В5 25.4 — таблица истории создаётся под замком ЗАПИСИ один раз, чтения после этого идут через WithReadConnection (без замка записи, не ждут запись продажи).</summary>
    private void EnsureTableReady()
    {
        if (!_tableReady)
            DatabaseService.Instance.WithConnection(EnsureTable);
    }

    public List<HistoryEntry> LoadLocalHistory(string productId)
    {
        // 2026-11-06: В5 25.4 — чтение через WithReadConnection (раньше WithConnection брал замок ЗАПИСИ: окно «Пополнение» и накладная ждали продажу и наоборот).
        var map = LoadLocalHistoryMany(new[] { productId });
        return map.TryGetValue(productId, out var list) ? list : new List<HistoryEntry>();
    }

    /// <summary>2026-11-06: В5 Л-3 (шаг 3, п. 8): история закупок СРАЗУ для многих товаров — «Пополнение» (до 300 товаров) и накладная вызывали LoadLocalHistory на каждый товар:
    /// соединение, два PRAGMA, замок записи на каждый (300 захватов, пока продажа ждёт). Здесь пачками по 500 кодов одним <c>IN (…)</c>, замок чтения берётся один раз.
    /// Результат — словарь «код товара → записи, новые первыми» (как у <see cref="LoadLocalHistory"/>); товары без истории в словаре отсутствуют.</summary>
    public Dictionary<string, List<HistoryEntry>> LoadLocalHistoryMany(IReadOnlyCollection<string> productIds)
    {
        var result = new Dictionary<string, List<HistoryEntry>>(StringComparer.Ordinal);
        var ids = productIds.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
            return result;
        EnsureTableReady();
        const int batchSize = 500;
        var tillName = Tr.T("Касса", "Касса", "Till", "Kasa", "Kassa"); // 2026-11-06: В5 — один раз на вызов, а не на каждую строку
        DatabaseService.Instance.WithReadConnection(connection =>
        {
            for (var offset = 0; offset < ids.Count; offset += batchSize)
            {
                var batch = ids.Skip(offset).Take(batchSize).ToList();
                using var command = connection.CreateCommand();
                var names = new string[batch.Count];
                for (var i = 0; i < batch.Count; i++)
                {
                    names[i] = "$p" + i;
                    command.Parameters.AddWithValue(names[i], batch[i]);
                }
                command.CommandText = "SELECT product_id, at, quantity, unit, purchase_price, sale_price, supplier_name, employee, receipt_id "
                    + "FROM ProductPurchaseHistory WHERE product_id IN (" + string.Join(",", names) + ")"
                    + DatabaseService.Instance.OwnRowsClauseFor(command)
                    + " ORDER BY at DESC;";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    // 2026-11-06: В5 — время записано как «o» (ToString("o")): точный разбор формата втрое быстрее общего TryParse, а на тысячах строк это основная часть чтения
                    var atText = reader.GetString(1);
                    if (!DateTime.TryParseExact(atText, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
                        DateTime.TryParse(atText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out at);
                    var productId = reader.GetString(0);
                    if (!result.TryGetValue(productId, out var list))
                        result[productId] = list = new List<HistoryEntry>();
                    list.Add(new HistoryEntry(
                        at,
                        reader.GetDouble(2),
                        reader.IsDBNull(3) ? null : reader.GetString(3),
                        reader.GetDouble(4),
                        reader.IsDBNull(5) ? null : reader.GetDouble(5),
                        reader.IsDBNull(6) ? null : reader.GetString(6),
                        reader.IsDBNull(7) ? null : reader.GetString(7),
                        tillName,
                        reader.IsDBNull(8) ? null : reader.GetString(8)));
                }
            }
        });
        return result;
    }

    /// <summary>История закупок товара: приёмки этой кассы плюс приходы от поставщиков с сервера
    /// (в том числе сделанные на сайте). Приход, который провела сама касса, есть в обоих
    /// местах — показываем его один раз, из кассы: там помнится ещё и цена продажи.</summary>
    public async Task<List<HistoryEntry>> LoadHistoryAsync(string productId, CancellationToken ct = default)
    {
        var local = LoadLocalHistory(productId);
        var known = local.Where(h => !string.IsNullOrWhiteSpace(h.ReceiptId)).Select(h => h.ReceiptId!).ToHashSet();
        var result = new List<HistoryEntry>(local);

        try
        {
            for (var page = 1; page <= 3; page++)
            {
                var data = await Api.ListSupplierReceiptsAsync(page, 100, ct).ConfigureAwait(false);
                if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("results", out var receipts)
                    || receipts.ValueKind != JsonValueKind.Array)
                    break;

                foreach (var receipt in receipts.EnumerateArray())
                {
                    var receiptId = Str(receipt, "id");
                    if (receiptId is not null && known.Contains(receiptId))
                        continue;
                    if (!receipt.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                        continue;

                    DateTime.TryParse(Str(receipt, "created_at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at);
                    foreach (var item in items.EnumerateArray())
                    {
                        if (!string.Equals(Str(item, "product_id") ?? Str(item, "product"), productId, StringComparison.OrdinalIgnoreCase))
                            continue;

                        result.Add(new HistoryEntry(
                            at,
                            Num(item, "qty"),
                            Str(item, "unit"),
                            Num(item, "purchase_price"),
                            null,
                            Str(receipt, "supplier_name"),
                            Str(receipt, "created_by_name"),
                            Tr.T("Закупки на сайте", "Сайттагы сатып алуулар", "Website purchases", "Sitedeki alımlar", "Saytdagi xaridlar"),
                            receiptId));
                    }
                }

                if (!data.TryGetProperty("next", out var next) || next.ValueKind != JsonValueKind.String)
                    break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PosLogger.Log($"История закупок: приходы с сервера не загружены: {ex.Message}", "WARNING");
        }

        return result.OrderByDescending(h => h.At).ToList();
    }

    /// <summary>Товар, который раньше приходовали от поставщика: последняя цена закупки и количество.</summary>
    public sealed record SupplierProduct(string ProductId, string Name, double LastPurchasePrice, double LastQuantity, DateTime LastAt);

    /// <summary>2026-10-11, тестировщик (склад.md, 2.2.1): «при выборе поставщика не отображаются товары, которые
    /// оприходовались на его имя (как на сайте)». Приходы с сервера (suppliers/receipts — и сделанные на сайте, и кассой),
    /// только этого поставщика: каждый товар один раз, с последней ценой закупки; свежие первыми.</summary>
    public async Task<List<SupplierProduct>> LoadSupplierProductsAsync(Supplier supplier, CancellationToken ct = default)
    {
        var byProduct = new Dictionary<string, SupplierProduct>(StringComparer.OrdinalIgnoreCase);
        for (var page = 1; page <= 5; page++)
        {
            var data = await Api.ListSupplierReceiptsAsync(page, 100, ct).ConfigureAwait(false);
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("results", out var receipts)
                || receipts.ValueKind != JsonValueKind.Array)
                break;
            foreach (var receipt in receipts.EnumerateArray())
            {
                var supplierId = Str(receipt, "supplier") ?? Str(receipt, "supplier_id");
                var supplierName = Str(receipt, "supplier_name");
                var ours = (supplierId is not null && string.Equals(supplierId, supplier.Id, StringComparison.OrdinalIgnoreCase))
                           || (supplierId is null && supplierName is not null && string.Equals(supplierName.Trim(), supplier.Name.Trim(), StringComparison.CurrentCultureIgnoreCase));
                if (!ours || !receipt.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                    continue;
                DateTime.TryParse(Str(receipt, "created_at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at);
                foreach (var item in items.EnumerateArray())
                {
                    var productId = Str(item, "product_id") ?? Str(item, "product");
                    if (productId is null || (byProduct.TryGetValue(productId, out var known) && known.LastAt >= at))
                        continue;
                    byProduct[productId] = new SupplierProduct(productId, Str(item, "product_name") ?? Str(item, "name") ?? "",
                        Num(item, "purchase_price"), Num(item, "qty"), at);
                }
            }
            if (!data.TryGetProperty("next", out var next) || next.ValueKind != JsonValueKind.String)
                break;
        }
        PosLogger.Log($"Приёмка: товары поставщика «{supplier.Name}» — {byProduct.Count}.", "STOCK");
        return byProduct.Values.OrderByDescending(p => p.LastAt).ToList();
    }

    // ------------------------------------------------------------------ 2026-11-07: цена продажи после ответа сервера

    /// <summary>2026-11-07: закупка строки изменилась против карточки — только в этом случае сервер (Н-04) мог пересчитать цену продажи сам.</summary>
    private static bool PurchaseDiffers(ReceivingLineVm l) => !l.IsNew && Math.Abs(l.PurchasePrice - l.OriginalPurchasePrice) > 0.00005;

    /// <summary>2026-11-07: цена продажи из ответа сервера (товар верхнего уровня или вложенный product/data); null — в ответе цены нет.</summary>
    private static double? CardPrice(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object)
            return null;
        if (response.TryGetProperty("price", out var direct) && JsonNumericReader.TryToDouble(direct, out var d))
            return d;
        foreach (var key in new[] { "product", "data" })
            if (response.TryGetProperty(key, out var nested) && nested.ValueKind == JsonValueKind.Object
                && nested.TryGetProperty("price", out var inner) && JsonNumericReader.TryToDouble(inner, out var d2))
                return d2;
        return null;
    }

    /// <summary>2026-11-07, жалоба владельца «закупка 40, продажа 60, после сохранения программа ставит 20 % и показывает 48»: сверка цены продажи с ответом сервера.
    /// Сервер ответил ценой, отличной от введённой (<paramref name="target"/>) — второй запрос {price, markup_percent} возвращает введённую цену и наценку, ответ сверяется ещё раз;
    /// в итог приёмки пишется «Сервер изменил цену продажи с 60 на 48 — исправлено / не удалось». В ответе цены нет — null (сверит последующая проверка).
    /// true — цена на сервере равна введённой. Исключений не бросает (приход / остаток к этому моменту уже записаны), кроме отмены.</summary>
    private async Task<bool?> EnsureSalePriceAsync(ReceivingLineVm line, double target, double costBase, JsonElement response, List<string> errors, CancellationToken ct)
    {
        if (target <= 0 || CardPrice(response) is not { } got)
            return null;
        if (Math.Abs(got - target) <= 0.004)
            return true;
        var fields = new Dictionary<string, object?> { ["price"] = target };
        if (ReceivingPricing.MarkupPercent(costBase, target) is { } markup)
            fields["markup_percent"] = markup;
        line.ApplyAllows(fields); // 2026-12-05
        double? after = null;
        string? failure = null;
        try
        {
            ServerPriceContract.Observe(response);
            var patched = await Api.PatchProductFieldsAsync(line.ProductId!, fields, ct).ConfigureAwait(false);
            after = CardPrice(patched);
            if (after is null && await Api.ProductsDetailAsync(line.ProductId!, ct).ConfigureAwait(false) is { ValueKind: JsonValueKind.Object } card)
                after = CardPrice(card);
        }
        catch (Exception ex)
        {
            failure = ex.Message; // отмена тоже: приход/товар уже записаны, остальное доделают следующие шаги
        }
        var fixedNow = after is { } a && Math.Abs(a - target) <= 0.004;
        PosLogger.Log($"PRICE_SYNC: у товара {line.ProductId} после приёма цена продажи {got:0.##} вместо введённой {target:0.##} (сервер пересчитал по своей наценке) — "
                      + (fixedNow ? "возвращена введённая." : $"вернуть не удалось ({failure ?? (after is { } z ? z.ToString("0.##") : "нет ответа")}).") , "PRICE_SYNC");
        var from = got.ToString("0.##");
        var to = target.ToString("0.##");
        var shown = (after ?? got).ToString("0.##");
        lock (errors)
            errors.Add(fixedNow
                ? Tr.T($"{line.ProductName}: сервер изменил цену продажи с {to} на {from} — исправлено, цена {to}.",
                    $"{line.ProductName}: сервер сатуу баасын {to} дан {from} га өзгөрттү — оңдолду, баасы {to}.",
                    $"{line.ProductName}: the server changed the selling price from {to} to {from} — fixed, the price is {to}.",
                    $"{line.ProductName}: sunucu satış fiyatını {to} değerinden {from} değerine değiştirdi — düzeltildi, fiyat {to}.",
                    $"{line.ProductName}: server sotuv narxini {to} dan {from} ga o'zgartirdi — to'g'rilandi, narx {to}.")
                : Tr.T($"{line.ProductName}: сервер изменил цену продажи с {to} на {from}, вернуть не удалось (сейчас {shown}) — поправьте цену в карточке товара.",
                    $"{line.ProductName}: сервер сатуу баасын {to} дан {from} га өзгөрттү, кайтаруу мүмкүн болгон жок (азыр {shown}) — баасын товар карточкасынан оңдоңуз.",
                    $"{line.ProductName}: the server changed the selling price from {to} to {from} and it could not be restored (now {shown}) — fix the price in the product card.",
                    $"{line.ProductName}: sunucu satış fiyatını {to} değerinden {from} değerine değiştirdi ve geri alınamadı (şu an {shown}) — fiyatı ürün kartında düzeltin.",
                    $"{line.ProductName}: server sotuv narxini {to} dan {from} ga o'zgartirdi, qaytarib bo'lmadi (hozir {shown}) — narxni mahsulot kartasida to'g'rilang."));
        return fixedNow;
    }

    // ------------------------------------------------------------------ JSON

    private static string? Str(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var v))
            return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(v.GetString()) ? null : v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };
    }

    /// <summary>2026-10-03: другой товар каталога с тем же штрихкодом (дубль) — его название; null — дубля нет.</summary>
    private static string? DuplicateOf(ReceivingLineVm line)
    {
        if (string.IsNullOrWhiteSpace(line.Barcode))
            return null;
        try
        {
            return CatalogCacheService.Products
                .Where(p => !string.Equals(p.Id, line.ProductId, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(p.Barcode?.Trim(), line.Barcode.Trim(), StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Title).FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static double Num(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var v)
        && JsonNumericReader.TryToDouble(v, out var d)
            ? d
            : 0;
}
