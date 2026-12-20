using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using NurMarketKassa.Models;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

// 2026-12-19: часть приёмки вынесена из PurchaseReceivingService.cs без изменений логики (оптимизация, аудит 19.12).
public sealed partial class PurchaseReceivingService
{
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
}
