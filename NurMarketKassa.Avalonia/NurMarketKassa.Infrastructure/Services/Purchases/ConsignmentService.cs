using System.Globalization;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

// 2026-12-06 (ТЗ «склад лучше UMAG», волна 5): консигнация — чтение, «Начислить долг за проданное» и «Вернуть непроданное». Новых денежных путей нет: долг — тот же SupplierDebtRecorder
// (сделка-долг поставщику с меткой consign:<приход>-<n>, защита от двойной записи и журнал «долг не записан»), возврат — тот же POST suppliers/{id}/returns/ с Idempotency-Key.
// Порядок для денег (урок ревью волны 3): права → запись начисления / возврата в журнал закупок И ПРОВЕРКА записи → только потом деньги; не записалось — деньги не проводятся.
// Не законченный шаг повторяется с теми же меткой, суммой и ключом — второго долга и второго возврата не будет. Журнал не читается — не затираем его.
// 2026-12-06 (ревью денег): «уже начислено» берётся с СЕРВЕРА (сделки-долги поставщика с меткой прихода), а не из журнала этого ПК — две кассы и потеря журнала не дают недоначисления
// и двойного долга; номер начисления — следующий после журнала И сервера; непроданное, за которое долг уже начислен, вернуть нельзя; неотправленные продажи и обрезанный список приходов
// закрывают деньги с понятной причиной.

/// <summary>Приходы одним чтением: Complete = false — список обрезан по лимиту страниц (старые приходы с меткой могли не попасть в расчёт).</summary>
public sealed record ConsignmentReceipts(IReadOnlyList<SupplierReceipt> Items, bool Complete = true);

/// <summary>Что нужно консигнации от сервера. Настоящая реализация — <see cref="ConsignmentGateway"/>; в проверках подменяется.</summary>
public interface IConsignmentGateway
{
    /// <summary>Приходы (все поставщики), все страницы до лимита.</summary>
    Task<ConsignmentReceipts> ReceiptsAsync(CancellationToken ct);

    /// <summary>Один приход; null — сервер его не знает (404).</summary>
    Task<SupplierReceipt?> ReceiptAsync(string id, CancellationToken ct);

    /// <summary>Продажи (+) и возвраты покупателей (−) товара с момента <paramref name="since"/>. null — прочитано не полностью (нельзя считать «продано»).</summary>
    Task<IReadOnlyList<ConsignmentSaleEvent>?> SaleEventsAsync(string productId, DateTime since, CancellationToken ct);

    /// <summary>2026-12-07: партии товара сервера, если по ним можно считать «продано» с момента <paramref name="since"/>; null — партий нет или были списания / недостачи / перемещения.</summary>
    Task<IReadOnlyList<StockBatch>?> BatchesAsync(string productId, DateTime since, CancellationToken ct) => Task.FromResult<IReadOnlyList<StockBatch>?>(null);

    /// <summary>Сделки-долги поставщика (все страницы). Исключение — не прочитано (начислять нельзя).</summary>
    Task<IReadOnlyList<SupplierDeal>> DealsAsync(string supplierId, CancellationToken ct);

    /// <summary>Сколько каждого товара ждёт отправки в офлайн-очереди продаж этой кассы (сервер этих продаж ещё не знает). null — очередь не прочиталась.</summary>
    Task<IReadOnlyDictionary<string, double>?> PendingSalesAsync(CancellationToken ct);

    Task<SupplierReturnPosted> PostReturnAsync(string supplierId, IDictionary<string, object?> body, string idempotencyKey, CancellationToken ct);

    Task<SupplierDebtResult> RecordDebtAsync(SupplierDebtRequest request, CancellationToken ct);

    /// <summary>2026-12-06 (второе ревью, п. 4): номера начислений «consign:&lt;приход&gt;-n», которые уже есть в журнале записи долгов этого ПК (любой статус) — следующий номер не должен их повторять.</summary>
    IReadOnlyList<int> QueuedChargeNumbers(string receiptId);

    /// <summary>2026-12-06 (второе ревью, п. 2): убрать незаконченную строку «долг не записан» с этой меткой из журнала записи долгов (чтобы её не повторили позже).</summary>
    Task<DebtQueueCancel> CancelQueuedChargeAsync(string marker, CancellationToken ct);
}

/// <summary>Исход снятия строки очереди «долг не записан»: Removed — снята; AlreadyDone — строка уже «записана» (сделка есть, отменять нельзя); NotFound — такой открытой строки нет; MaybeInFlight — запрос создания сделки ушёл только что, исход мог не дойти — снимать рано; Failed — журнал не записан.</summary>
public enum DebtQueueCancel { Removed, NotFound, MaybeInFlight, Failed, AlreadyDone }

/// <summary>2026-12-06 (второе ревью, п. 7): сколько по каждой строке прихода консигнации можно вернуть поставщику (непроданное, без начисленного). Known = false — посчитать нельзя, Problem — причина; вернуть ничего нельзя.</summary>
public sealed record ConsignmentReturnLimit(bool Known, string Problem, IReadOnlyDictionary<string, double> UnsoldByLine);

/// <summary>Настоящий обмен с NurCRM: приходы (suppliers/receipts/), продажи (products/{id}/history/), сделки поставщика, возврат поставщику, долг через SupplierDebtRecorder.</summary>
public sealed class ConsignmentGateway(NurMarketApiClient api) : IConsignmentGateway
{
    private const int ReceiptPages = 40;
    private const int HistoryPages = 30;

    public async Task<ConsignmentReceipts> ReceiptsAsync(CancellationToken ct)
    {
        var svc = new SupplierApiService(api);
        var all = new List<SupplierReceipt>();
        for (var page = 1; page <= ReceiptPages; page++)
        {
            var (receipts, _, _, hasNext) = await svc.GetReceiptsPageAsync(page, 100, null, null, null, ct).ConfigureAwait(false);
            all.AddRange(receipts);
            if (!hasNext)
                return new ConsignmentReceipts(all);
        }
        return new ConsignmentReceipts(all, Complete: false); // 2026-12-06 (ревью денег, п. 8): дочитали до лимита, а страницы ещё есть
    }

    public async Task<SupplierReceipt?> ReceiptAsync(string id, CancellationToken ct)
    {
        try
        {
            return await new SupplierApiService(api).GetReceiptAsync(id, ct).ConfigureAwait(false);
        }
        catch (ApiException ex) when (ex.StatusCode == 404)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<ConsignmentSaleEvent>?> SaleEventsAsync(string productId, DateTime since, CancellationToken ct)
    {
        var source = new ProductHistoryApi(api);
        var events = new List<ConsignmentSaleEvent>();
        foreach (var group in new[] { ProductMovementGroup.Sale, ProductMovementGroup.Return })
        {
            var loaded = 0;
            var complete = false;
            for (var page = 1; page <= HistoryPages; page++)
            {
                var p = await source.MovementsAsync(productId, page, 200, since.Date, group, ct).ConfigureAwait(false);
                foreach (var m in p.Rows)
                {
                    if (m.At.LocalDateTime < since)
                        continue;
                    if (m.Quantity is not { } qty)
                        return null; // количество скрыто или не пришло — «продано» считать нельзя
                    // 2026-12-07 (аудит 07.12, дыра №3): без остатка «до продажи» нельзя понять, чей товар продан (свой или консигнация) — расчёт закрыт с причиной «продажи не прочитаны полностью».
                    if (group == ProductMovementGroup.Sale && m.Before is not { })
                        return null;
                    events.Add(new ConsignmentSaleEvent(m.At.LocalDateTime, group == ProductMovementGroup.Sale ? Math.Abs(qty) : -Math.Abs(qty), group == ProductMovementGroup.Sale ? m.Before : null));
                }
                var before = loaded;
                loaded += p.Received;
                if (!p.HasMore(before))
                {
                    complete = true;
                    break;
                }
            }
            if (!complete)
                return null; // операций слишком много — прочитаны не все
        }
        return events;
    }

    public async Task<IReadOnlyList<StockBatch>?> BatchesAsync(string productId, DateTime since, CancellationToken ct)
    {
        if (!ServerStock.BatchesOn)
            return null;
        try
        {
            var batches = await StockServerApi.BatchesAsync(productId, false, api, ct).ConfigureAwait(false);
            if (batches.All(b => b.ReceiptItemId.Length == 0 || b.SoldQty is null))
                return null; // партии без связи со строками прихода (приняты раньше)
            // «ушло из партии» включает списания, недостачи ревизии и перемещения — отдельно сервер их по партиям не показывает: были такие операции — не опираемся.
            var source = new ProductHistoryApi(api);
            foreach (var group in new[] { ProductMovementGroup.WriteOff, ProductMovementGroup.Count, ProductMovementGroup.Transfer })
            {
                var page = await source.MovementsAsync(productId, 1, 200, since.Date, group, ct).ConfigureAwait(false);
                if (page.HasMore(0) || page.Rows.Any(m => m.At.LocalDateTime >= since && ProductHistoryText.GroupOf(m.Type, m.MovementType) == group
                        && (group == ProductMovementGroup.WriteOff || !(m.Before is { } b && m.After is { } a ? a >= b : m.Quantity >= 0))))
                    return null;
            }
            return batches;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            PosLogger.Log($"Консигнация: партии товара {productId} не прочитаны ({ex.GetType().Name}: {ex.Message}) — считаем по продажам.", "WARNING");
            return null;
        }
    }

    public async Task<IReadOnlyList<SupplierDeal>> DealsAsync(string supplierId, CancellationToken ct) =>
        await SupplierDebtRecorder.LoadDealsAsync(api, supplierId, ct).ConfigureAwait(false);

    public Task<IReadOnlyDictionary<string, double>?> PendingSalesAsync(CancellationToken ct) => Task.Run<IReadOnlyDictionary<string, double>?>(() =>
    {
        try
        {
            var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            // ждут отправки, отправляются сейчас и отклонённые сервером, но уже проданные покупателю — сервер всех их ещё не знает
            foreach (var entry in OfflinePendingSalesStore.LoadPendingForSync().Concat(OfflinePendingSalesStore.LoadAllUnsynced().Where(e => OfflinePendingSalesStore.IsRejectedNotAccepted(e) || OfflinePendingSalesStore.IsOutcomeUnknown(e)))) // 2026-12-07: и «исход неизвестен» — возврат закрыт, пока не ясно
            {
                try
                {
                    using var doc = JsonDocument.Parse(entry.CartJson);
                    foreach (var line in CartDisplayHelper.EnumerateItems(doc.RootElement))
                        if (CartDisplayHelper.TryProductId(line) is { Length: > 0 } id)
                            result[id] = result.GetValueOrDefault(id) + Math.Max(0, CartDisplayHelper.LineQuantity(line));
                }
                catch (JsonException)
                {
                    return null; // чек с нечитаемым составом: что в нём, неизвестно — считать нельзя
                }
            }
            return result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Консигнация: офлайн-очередь продаж не прочитана ({ex.Message}).", "WARNING");
            return null;
        }
    }, ct);

    public Task<SupplierReturnPosted> PostReturnAsync(string supplierId, IDictionary<string, object?> body, string idempotencyKey, CancellationToken ct) =>
        new SupplierApiService(api).PostReturnDetailedAsync(supplierId, body, idempotencyKey, ct);

    public Task<SupplierDebtResult> RecordDebtAsync(SupplierDebtRequest request, CancellationToken ct) =>
        SupplierDebtRecorder.RecordCoreAsync(api, request, ct);

    public IReadOnlyList<int> QueuedChargeNumbers(string receiptId) => SupplierDebtRecorder.ConsignNumbers(receiptId);

    public Task<DebtQueueCancel> CancelQueuedChargeAsync(string marker, CancellationToken ct) => SupplierDebtRecorder.CancelOpenAsync(marker, ct);
}

/// <summary>Все приходы на реализации: состояния и признак «сервер не прочитан».</summary>
public sealed record ConsignmentSnapshot(IReadOnlyList<ConsignmentStatus> Items, string ServerProblem);

/// <summary>Итог действия. NotSaved — запись в журнал не удалась: деньги НЕ проводились. Done — действие закончено полностью.</summary>
public sealed record ConsignmentOutcome(string Text, bool Warning, bool NotSaved = false, bool Done = false);

public sealed class ConsignmentService
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static readonly HashSet<string> InFlight = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>На сколько дней раньше прихода читаются продажи товара (для «своего» запаса, см. LoadAsync).</summary>
    public const int OwnLookbackDays = 180;

    private readonly IConsignmentGateway _gateway;
    private readonly Func<string?> _moneyRefusal;

    /// <param name="moneyRefusal">null — денежные действия разрешены (владелец / администратор); иначе текст отказа. Проверяется в каждом действии (повтор тоже ничего не обходит).</param>
    public ConsignmentService(IConsignmentGateway gateway, Func<string?> moneyRefusal)
    {
        _gateway = gateway;
        _moneyRefusal = moneyRefusal;
    }

    // ------------------------------------------------------------------ после приёмки

    /// <summary>После прихода «на реализацию»: запись в журнал закупок этого ПК (товары — как в приёмке; настоящие строки сервера подставятся при первом чтении). null — записано
    /// (или уже была); иначе текст причины. Повтор финишера запись не затирает.</summary>
    public static string? Register(string receiptId, string supplierId, string supplierName, DateTime at, string number, IEnumerable<ConsignmentLine> lines)
    {
        if (string.IsNullOrWhiteSpace(receiptId))
            return T("сервер не вернул номер прихода", "сервер кириштин номерин кайтарган жок", "the server didn't return the delivery number", "sunucu giriş numarasını döndürmedi", "server kirim raqamini qaytarmadi");
        if (PurchasesStore.Consignments().Any(c => string.Equals(c.Id, receiptId, StringComparison.OrdinalIgnoreCase)))
            return null;
        var doc = new ConsignmentDoc { Id = receiptId.Trim(), SupplierId = supplierId, SupplierName = supplierName, Number = number, ReceivedAt = at, Lines = lines.ToList() };
        return PurchasesStore.TrySaveConsignment(doc, out var error) ? null : error;
    }

    // ------------------------------------------------------------------ тексты причин

    private static string ChargesUnreadableText => T("Долги этого поставщика не прочитались — начисление закрыто, чтобы не задвоить долг. Проверьте связь и нажмите «Обновить».",
        "Бул жеткирүүчүнүн карыздары окулган жок — карызды эки эсе кылбаш үчүн эсептөө жабык. Байланышты текшерип, «Жаңыртуу» баскычын басыңыз.",
        "This supplier's debts could not be read — charging is closed so the debt is not doubled. Check the connection and press “Refresh”.",
        "Bu tedarikçinin borçları okunamadı — borç ikilenmesin diye tahakkuk kapalı. Bağlantıyı kontrol edip «Yenile»ye basın.",
        "Bu yetkazib beruvchining qarzlari o'qilmadi — qarz ikkilanmasligi uchun hisoblash yopiq. Aloqani tekshirib, «Yangilash»ni bosing.");

    private static string IncompleteReceiptsText => T("Прочитаны не все приходы (их слишком много) — приходы «на реализацию» могли не попасть в расчёт. Начисление и возврат закрыты.",
        "Бардык кирүүлөр окулган жок (өтө көп) — «сатууга» кирүүлөр эсепке алынбай калышы мүмкүн. Эсептөө жана кайтаруу жабык.",
        "Not all deliveries were read (there are too many) — deliveries “on consignment” may be missing from the calculation. Charging and returning are closed.",
        "Tüm girişler okunamadı (çok fazla) — «konsinyasyon» girişleri hesaba katılmamış olabilir. Tahakkuk ve iade kapalı.",
        "Barcha kirimlar o'qilmadi (juda ko'p) — «sotuvga» kirimlar hisobga olinmagan bo'lishi mumkin. Hisoblash va qaytarish yopiq.");

    private static string ConflictText(ConsignmentCharge local, ConsignmentServerCharge server) => T(
        $"На сервере уже есть начисление {local.Marker} на {MoneyText.Som(server.Amount)}, а в журнале этой кассы — на {MoneyText.Som(local.Amount)} (другая касса начислила своё под тем же номером). Начисление закрыто: нажмите «Сверить с сервером» (принять сумму сервера) или проверьте долги поставщика на сайте NurCRM.",
        $"Серверде {local.Marker} эсептөөсү {MoneyText.Som(server.Amount)} болуп бар, ал эми бул кассанын журналында — {MoneyText.Som(local.Amount)} (башка касса ошол эле номер менен өзүнүкүн эсептеген). Эсептөө жабык: «Серверге салыштыруу» баскычын басыңыз (сервердин суммасын кабыл алуу) же жеткирүүчүнүн карыздарын NurCRM сайтынан текшериңиз.",
        $"The server already has the charge {local.Marker} for {MoneyText.Som(server.Amount)}, while this till's journal says {MoneyText.Som(local.Amount)} (another till charged its own under the same number). Charging is closed: press “Reconcile with server” (accept the server's amount) or check the supplier's debts on the NurCRM website.",
        $"Sunucuda {local.Marker} tahakkuku {MoneyText.Som(server.Amount)} olarak var, bu kasanın defterinde ise {MoneyText.Som(local.Amount)} (başka kasa aynı numarayla kendi tahakkukunu yaptı). Tahakkuk kapalı: «Sunucuyla eşitle»ye basın (sunucunun tutarını kabul et) veya tedarikçi borçlarını NurCRM sitesinde kontrol edin.",
        $"Serverda {local.Marker} hisoblash {MoneyText.Som(server.Amount)} bo'lib turibdi, bu kassa jurnalida esa — {MoneyText.Som(local.Amount)} (boshqa kassa o'sha raqam bilan o'zinikini hisoblagan). Hisoblash yopiq: «Server bilan solishtirish»ni bosing (server summasini qabul qilish) yoki yetkazib beruvchi qarzlarini NurCRM saytida tekshiring.");

    private static string PendingSalesText(string name, double qty) => T(
        $"Есть неотправленные продажи товара «{name}» ({MoneyText.Weight(qty, "0.###")}) — «продано» может быть занижено, а непроданное завышено. Возврат закрыт, пока очередь не отправится: дождитесь отправки и нажмите «Обновить».",
        $"«{name}» товарынын жөнөтүлө элек сатуулары бар ({MoneyText.Weight(qty, "0.###")}) — «сатылганы» аз, «сатылбаганы» көп көрүнүшү мүмкүн. Кезек жөнөтүлгөнгө чейин кайтаруу жабык: жөнөтүлгөнүн күтүп, «Жаңыртуу» баскычын басыңыз.",
        $"There are unsent sales of “{name}” ({MoneyText.Weight(qty, "0.###")}) — “sold” may be too low and the unsold too high. Returning is closed until the queue is sent: wait for it and press “Refresh”.",
        $"«{name}» ürününün gönderilmemiş satışları var ({MoneyText.Weight(qty, "0.###")}) — «satılan» düşük, «satılmayan» yüksek görünebilir. Kuyruk gönderilene kadar iade kapalı: gönderilmesini bekleyip «Yenile»ye basın.",
        $"«{name}» mahsulotining yuborilmagan sotuvlari bor ({MoneyText.Weight(qty, "0.###")}) — «sotilgani» kam, «sotilmagani» ko'p ko'rinishi mumkin. Navbat yuborilguncha qaytarish yopiq: yuborilishini kutib, «Yangilash»ni bosing.");

    private static string PendingQueueUnreadableText => T("Очередь неотправленных продаж не прочиталась — возврат закрыт: непроданное могло быть посчитано неверно. Нажмите «Обновить».",
        "Жөнөтүлө элек сатуулардын кезеги окулган жок — кайтаруу жабык: сатылбаганы туура эмес эсептелген болушу мүмкүн. «Жаңыртуу» баскычын басыңыз.",
        "The queue of unsent sales could not be read — returning is closed: the unsold quantity may be wrong. Press “Refresh”.",
        "Gönderilmemiş satış kuyruğu okunamadı — iade kapalı: satılmayan miktar yanlış hesaplanmış olabilir. «Yenile»ye basın.",
        "Yuborilmagan sotuvlar navbati o'qilmadi — qaytarish yopiq: sotilmagani noto'g'ri hisoblangan bo'lishi mumkin. «Yangilash»ni bosing.");

    /// <summary>Начислено за единицы, которые покупатель потом вернул: вернуть их поставщику нельзя, пока долг не поправлен.</summary>
    public static string OverchargedText(double qty, double money) => T(
        $"За {MoneyText.Weight(qty, "0.###")} уже начислен долг ({MoneyText.Som(money)}), но покупатель вернул этот товар после начисления: вернуть его поставщику нельзя, пока долг не поправлен на сайте NurCRM («Поставщики» → долг). Само ничего не списывается.",
        $"{MoneyText.Weight(qty, "0.###")} үчүн карыз эсептелген ({MoneyText.Som(money)}), бирок сатып алуучу бул товарды эсептегенден кийин кайтарды: карыз NurCRM сайтында оңдолмоюнча аны жеткирүүчүгө кайтарууга болбойт («Жеткирүүчүлөр» → карыз). Өзү эч нерсе чыгарылбайт.",
        $"A debt was already charged for {MoneyText.Weight(qty, "0.###")} ({MoneyText.Som(money)}), but the customer returned these goods after the charge: they cannot be returned to the supplier until the debt is fixed on the NurCRM website (“Suppliers” → debt). Nothing is taken back automatically.",
        $"{MoneyText.Weight(qty, "0.###")} için borç zaten tahakkuk etti ({MoneyText.Som(money)}), ancak müşteri tahakkuktan sonra bu ürünü iade etti: borç NurCRM sitesinde düzeltilene kadar tedarikçiye iade edilemez («Tedarikçiler» → borç). Kendiliğinden bir şey düşülmez.",
        $"{MoneyText.Weight(qty, "0.###")} uchun qarz allaqachon hisoblangan ({MoneyText.Som(money)}), lekin xaridor hisoblangandan keyin bu tovarni qaytardi: qarz NurCRM saytida to'g'rilanmaguncha uni yetkazib beruvchiga qaytarib bo'lmaydi («Yetkazib beruvchilar» → qarz). O'zi hech narsa yechilmaydi.");

    // ------------------------------------------------------------------ чтение

    /// <summary>Приходы на реализации: журнал этого ПК + приходы сервера с меткой «[Консигнация]». «Продано» — по продажам товара (products/{id}/history/) с распределением FIFO
    /// по приходам; не прочиталось полностью — суммы нет и денежные кнопки закрыты (причина в <see cref="ConsignmentStatus.SoldProblem"/>). «Уже начислено» — по сделкам-долгам
    /// поставщика на сервере; не прочитались — начислять нельзя (<see cref="ConsignmentStatus.ChargesProblem"/>). Неотправленные продажи товара закрывают возврат.</summary>
    public async Task<ConsignmentSnapshot> LoadAsync(CancellationToken ct = default)
    {
        var local = PurchasesStore.Consignments();
        IReadOnlyList<SupplierReceipt>? receipts = null;
        var receiptsComplete = true;
        var serverProblem = "";
        try
        {
            var read = await _gateway.ReceiptsAsync(ct).ConfigureAwait(false);
            receipts = read.Items;
            receiptsComplete = read.Complete;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            serverProblem = ServerOutageMonitor.UserText(ex);
            PosLogger.Log($"Консигнация: приходы не получены ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
        var byId = receipts is null ? new Dictionary<string, SupplierReceipt>() : receipts.Where(r => r.Id.Length > 0).GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var docs = new List<(ConsignmentDoc Doc, bool OnServer)>();
        foreach (var d in local)
        {
            SupplierReceipt? r = null;
            if (receipts is not null && !byId.TryGetValue(d.Id, out r))
            {
                try
                {
                    r = await _gateway.ReceiptAsync(d.Id, ct).ConfigureAwait(false); // старше списка — читаем сам приход: удалённый на сайте приход не начисляем
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    PosLogger.Log($"Консигнация: приход {d.Id} не прочитан ({ex.GetType().Name}: {ex.Message}) — действия закрыты.", "WARNING");
                }
            }
            if (r is not null)
                Refresh(d, r);
            docs.Add((d, r is not null));
        }
        if (receipts is not null)
            foreach (var r in receipts.Where(r => r.Id.Length > 0 && (r.Consignment || ConsignmentRules.HasMarker(r.Comment)) && ConsignmentDoc.LinesOf(r).Count > 0
                                                  && !local.Any(c => string.Equals(c.Id, r.Id, StringComparison.OrdinalIgnoreCase))))
                docs.Add((ConsignmentDoc.FromReceipt(r), true));

        // 2026-12-07 (аудит 07.12, дыра №4): товар, который склад ведёт упаковками, — строки прихода и цена за упаковку, а продажи в истории — штуками: приводим к штукам по правилам приёмки.
        foreach (var line in docs.SelectMany(x => x.Doc.Lines))
            line.PackSize = ConsignmentRules.PackSizeOf(line.ProductId);

        // 2026-12-06 (ревью денег, п. 1): «уже начислено» — по сделкам-долгам поставщика на сервере, один раз на поставщика.
        var dealsBySupplier = new Dictionary<string, IReadOnlyList<SupplierDeal>?>(StringComparer.OrdinalIgnoreCase);
        foreach (var supplierId in docs.Where(x => x.OnServer && x.Doc.SupplierId.Length > 0).Select(x => x.Doc.SupplierId).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                dealsBySupplier[supplierId] = await _gateway.DealsAsync(supplierId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                dealsBySupplier[supplierId] = null;
                PosLogger.Log($"Консигнация: долги поставщика {supplierId} не прочитаны ({ex.GetType().Name}: {ex.Message}) — начисление закрыто.", "WARNING");
            }
        }

        // 2026-12-06 (ревью денег, п. 6): неотправленные продажи (офлайн-очередь, фоновая отправка) сервер не знает.
        IReadOnlyDictionary<string, double>? pendingSales = null;
        try
        {
            pendingSales = await _gateway.PendingSalesAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            PosLogger.Log($"Консигнация: очередь неотправленных продаж не прочитана ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }

        // Продажи по товарам, у которых в приходе ещё есть что продавать.
        var sold = new Dictionary<string, Dictionary<string, double>>(StringComparer.OrdinalIgnoreCase);
        var problems = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pendingProblems = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!receiptsComplete)
            foreach (var x in docs.Where(x => x.OnServer))
                problems.TryAdd(x.Doc.Id, IncompleteReceiptsText);
        var products = docs.Where(x => x.OnServer && ConsignmentCalc.NeedsSales(x.Doc)).SelectMany(x => ConsignmentCalc.Products(x.Doc)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var p in products)
        {
            ct.ThrowIfCancellationRequested();
            // 2026-12-06 (второе ревью, п. 5): приходы, которых нет на сервере (удалены на сайте), в распределение не входят — иначе они забирали бы чужие продажи и поздние приходы недоначислялись.
            var lots = docs.Where(x => x.OnServer && ConsignmentCalc.Products(x.Doc).Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
            var openIds = lots.Where(x => x.OnServer && ConsignmentCalc.NeedsSales(x.Doc)).Select(x => x.Doc.Id).ToList();
            void Fail(string text)
            {
                foreach (var id in openIds)
                    problems.TryAdd(id, text);
            }
            var name = lots.SelectMany(x => x.Doc.Lines).FirstOrDefault(l => string.Equals(l.ProductId, p, StringComparison.OrdinalIgnoreCase))?.Name ?? p;
            if (pendingSales is null)
                foreach (var id in openIds)
                    pendingProblems.TryAdd(id, PendingQueueUnreadableText);
            else if (pendingSales.GetValueOrDefault(p) > ConsignmentRules.Eps)
                foreach (var id in openIds)
                    pendingProblems.TryAdd(id, PendingSalesText(name, pendingSales[p]));
            if (lots.Any(x => x.Doc.ReceivedAt is null))
            {
                Fail(T("Дата прихода неизвестна — «продано» не посчитано.", "Кириштин датасы белгисиз — «сатылганы» эсептелген жок.", "The delivery date is unknown — “sold” was not calculated.",
                    "Giriş tarihi bilinmiyor — «satılan» hesaplanmadı.", "Kirim sanasi noma'lum — «sotilgani» hisoblanmadi."));
                continue;
            }
            IReadOnlyList<ConsignmentSaleEvent>? events = null;
            try
            {
                // 2026-12-06 (второе ревью, п. 8): продажи читаем и ДО прихода (OwnLookbackDays): то, что продано из своего товара до прихода, — «свой» запас; без него возврат покупателя после прихода
                // списывался бы с консигнации и занижал «продано». Дальше окна — не видно (продажа и её возврат больше чем через OwnLookbackDays — вне расчёта).
                events = await _gateway.SaleEventsAsync(p, lots.Min(x => x.Doc.ReceivedAt!.Value).AddDays(-OwnLookbackDays), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                PosLogger.Log($"Консигнация: продажи товара {p} не прочитаны ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            }
            if (events is null)
            {
                Fail(T($"Продажи товара «{name}» не удалось прочитать полностью — «продано» не посчитано. Проверьте связь и нажмите «Обновить».",
                    $"«{name}» товарынын сатуулары толук окулган жок — «сатылганы» эсептелген жок. Байланышты текшерип, «Жаңыртуу» баскычын басыңыз.",
                    $"The sales of “{name}” could not be read in full — “sold” was not calculated. Check the connection and press “Refresh”.",
                    $"«{name}» ürününün satışları tam okunamadı — «satılan» hesaplanmadı. Bağlantıyı kontrol edip «Yenile»ye basın.",
                    $"«{name}» mahsulotining sotuvlarini to'liq o'qib bo'lmadi — «sotilgani» hisoblanmadi. Aloqani tekshirib, «Yangilash»ni bosing."));
                continue;
            }
            var alloc = ConsignmentFifo.Allocate(lots.Select(x => new ConsignmentLot(x.Doc.Id, x.Doc.ReceivedAt!.Value, ConsignmentRules.R3(ConsignmentCalc.Capacities(x.Doc, p).Sum()))).ToList(), events);
            // 2026-12-07: сервер знает, из какой партии (строки прихода) ушёл товар — берём это вместо распределения «по порядку».
            if (await _gateway.BatchesAsync(p, lots.Min(x => x.Doc.ReceivedAt!.Value), ct).ConfigureAwait(false) is { } batches
                && ConsignmentBatches.Sold(lots.Select(x => x.Doc).ToList(), p, batches, events, alloc) is { } byBatches)
                alloc = byBatches;
            foreach (var x in lots)
            {
                if (!sold.TryGetValue(x.Doc.Id, out var map))
                    sold[x.Doc.Id] = map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                map[p] = alloc.GetValueOrDefault(x.Doc.Id);
            }
        }

        var items = new List<ConsignmentStatus>();
        foreach (var (doc, onServer) in docs)
        {
            if (!onServer)
            {
                items.Add(ConsignmentCalc.Build(doc, false, null, receipts is null
                    ? serverProblem
                    : T("Приход не найден на сервере — действия закрыты. Проверьте приход на сайте NurCRM.", "Кирүү серверден табылган жок — аракеттер жабык. Кирүүнү NurCRM сайтынан текшериңиз.",
                        "The delivery was not found on the server — actions are closed. Check the delivery on the NurCRM website.", "Giriş sunucuda bulunamadı — işlemler kapalı. Girişi NurCRM sitesinde kontrol edin.",
                        "Kirim serverda topilmadi — amallar yopiq. Kirimni NurCRM saytida tekshiring.")));
                continue;
            }
            var (serverCharges, chargesProblem, chargesConflict) = ChargesOf(doc, dealsBySupplier);
            pendingProblems.TryGetValue(doc.Id, out var pendingProblem);
            if (problems.TryGetValue(doc.Id, out var problem))
            {
                items.Add(ConsignmentCalc.Build(doc, true, null, problem, serverCharges, chargesProblem, pendingProblem ?? "", chargesConflict));
                continue;
            }
            if (sold.TryGetValue(doc.Id, out var map))
                items.Add(ConsignmentCalc.Build(doc, true, map, "", serverCharges, chargesProblem, pendingProblem ?? "", chargesConflict));
            else
            {
                // Продавать нечего (всё возвращено поставщику): «продано» нет.
                var none = ConsignmentCalc.Products(doc).ToDictionary(p => p, _ => 0.0, StringComparer.OrdinalIgnoreCase);
                items.Add(ConsignmentCalc.Build(doc, true, none, "", serverCharges, chargesProblem, pendingProblem ?? "", chargesConflict));
            }
        }
        return new ConsignmentSnapshot(items.OrderByDescending(i => i.Doc.ReceivedAt ?? i.Doc.CreatedAt).ToList(), serverProblem);
    }

    /// <summary>Начисления прихода на сервере. (null, причина) — сделки поставщика не прочитались или метка начисления журнала на сервере стоит на другую сумму: начислять нельзя.
    /// Не законченное начисление журнала, чья сделка уже на сервере (ответ потерялся), в этом состоянии отмечается законченным (на диск пишет следующее действие).</summary>
    private static (IReadOnlyList<ConsignmentServerCharge>? Charges, string Problem, bool Conflict) ChargesOf(ConsignmentDoc doc, IReadOnlyDictionary<string, IReadOnlyList<SupplierDeal>?> dealsBySupplier)
    {
        if (doc.SupplierId.Length == 0 || !dealsBySupplier.TryGetValue(doc.SupplierId, out var deals) || deals is null)
            return (null, ChargesUnreadableText, false);
        var server = ConsignmentRules.ServerCharges(deals, doc.Id);
        if (ConsignmentRules.FindConflict(doc, server) is { } conflict)
            return (server, ConflictText(conflict.Local, conflict.Server), true);
        foreach (var pending in doc.Charges.Where(c => !c.Done))
            if (server.FirstOrDefault(s => s.N == pending.N) is { } found)
            {
                pending.Done = true;
                pending.DealId = found.DealId;
                pending.Error = "";
            }
        return (server, "", false);
    }

    private static void Refresh(ConsignmentDoc d, SupplierReceipt r)
    {
        if (r.SupplierName.Length > 0)
            d.SupplierName = r.SupplierName;
        if (r.SupplierId.Length > 0)
            d.SupplierId = r.SupplierId;
        if (r.CreatedAt is { } at)
            d.ReceivedAt = at;
        d.Number = ConsignmentDoc.NumberOf(r);
        if (ConsignmentDoc.LinesOf(r) is { Count: > 0 } lines)
            d.Lines = lines;
    }

    // ------------------------------------------------------------------ «Начислить долг за проданное»

    /// <summary>Начислить долг поставщику за проданное из прихода. Состояние перечитывается заново (деньги считаются по свежим данным, «уже начислено» — по серверу). Незаконченное
    /// начисление повторяется с той же меткой и суммой — второй долг не создаётся.</summary>
    /// <param name="expectedAmount">Сумма, которую владелец видел на подтверждении: пересчёт дал другую (продали ещё, вернули товар) — ничего не начисляем, просим проверить.</param>
    public async Task<ConsignmentOutcome> ChargeAsync(string docId, double? expectedAmount = null, CancellationToken ct = default)
    {
        if (_moneyRefusal() is { } denied)
            return new ConsignmentOutcome(denied, true);
        lock (InFlight)
        {
            if (!InFlight.Add(docId))
                return new ConsignmentOutcome(Busy, true);
        }
        try
        {
            var (st, early) = await FreshAsync(docId, ct).ConfigureAwait(false);
            if (early is not null)
                return early;
            if (!st!.ChargesKnown)
                return new ConsignmentOutcome(st.ChargesProblem.Length > 0 ? st.ChargesProblem : ChargesUnreadableText, true);
            var doc = st.Doc;
            var charge = doc.Charges.FirstOrDefault(c => !c.Done);
            if (charge is not null && charge.Amount > st.ToChargeAmount + ConsignmentRules.MoneyEps)
                return new ConsignmentOutcome(T($"Не законченное начисление {ConsignmentRules.ChargeNumber(doc.Number, charge.N)} на {MoneyText.Som(charge.Amount)} больше, чем сейчас к начислению ({MoneyText.Som(st.ToChargeAmount)}): часть проданного уже начислена с другой кассы или покупатель вернул товар. Ничего не начислено — нажмите «Отменить начисление» (потом «Начислить» посчитает заново) или проверьте долги поставщика на сайте NurCRM.",
                    $"{ConsignmentRules.ChargeNumber(doc.Number, charge.N)} аякталбаган эсептөөсү {MoneyText.Som(charge.Amount)} азыр эсептелүүчүдөн ({MoneyText.Som(st.ToChargeAmount)}) көп: сатылгандын бир бөлүгү башка кассадан эсептелген же сатып алуучу товарды кайтарды. Эч нерсе эсептелген жок — «Эсептөөнү жокко чыгаруу» баскычын басыңыз (кийин «Эсептөө» кайра эсептейт) же жеткирүүчүнүн карыздарын NurCRM сайтынан текшериңиз.",
                    $"The unfinished charge {ConsignmentRules.ChargeNumber(doc.Number, charge.N)} of {MoneyText.Som(charge.Amount)} is larger than what is to be charged now ({MoneyText.Som(st.ToChargeAmount)}): part of what was sold is already charged from another till, or the customer returned goods. Nothing was charged — press “Cancel charge” (then “Charge” recalculates) or check the supplier's debts on the NurCRM website.",
                    $"Tamamlanmamış {ConsignmentRules.ChargeNumber(doc.Number, charge.N)} tahakkuku {MoneyText.Som(charge.Amount)}, şu an tahakkuk edecek tutardan ({MoneyText.Som(st.ToChargeAmount)}) büyük: satılanın bir kısmı başka kasadan tahakkuk etti veya müşteri ürünü iade etti. Hiçbir şey tahakkuk ettirilmedi — «Tahakkuku iptal et»e basın (sonra «Tahakkuk» yeniden hesaplar) veya tedarikçi borçlarını NurCRM sitesinde kontrol edin.",
                    $"Tugallanmagan {ConsignmentRules.ChargeNumber(doc.Number, charge.N)} hisoblash {MoneyText.Som(charge.Amount)}, hozir hisoblanadigan summadan ({MoneyText.Som(st.ToChargeAmount)}) katta: sotilganning bir qismi boshqa kassadan hisoblangan yoki xaridor tovarni qaytargan. Hech narsa hisoblanmadi — «Hisoblashni bekor qilish»ni bosing (keyin «Hisoblash» qaytadan hisoblaydi) yoki yetkazib beruvchi qarzlarini NurCRM saytida tekshiring."), true);
            var planned = charge?.Amount ?? st.ToChargeAmount;
            if (expectedAmount is { } expected && Math.Abs(planned - expected) > 0.005)
                return new ConsignmentOutcome(T($"Сумма изменилась: было {MoneyText.Som(expected)}, теперь {MoneyText.Som(planned)} (продажи или возвраты после открытия окна). Ничего не начислено — проверьте и нажмите ещё раз.",
                    $"Сумма өзгөрдү: {MoneyText.Som(expected)} болчу, азыр {MoneyText.Som(planned)} (терезе ачылгандан кийинки сатуулар же кайтаруулар). Эч нерсе эсептелген жок — текшерип, кайра басыңыз.",
                    $"The amount changed: it was {MoneyText.Som(expected)}, now {MoneyText.Som(planned)} (sales or returns after the window was opened). Nothing was charged — check and press again.",
                    $"Tutar değişti: {MoneyText.Som(expected)} idi, şimdi {MoneyText.Som(planned)} (pencere açıldıktan sonraki satışlar veya iadeler). Hiçbir şey tahakkuk ettirilmedi — kontrol edip tekrar basın.",
                    $"Summa o'zgardi: {MoneyText.Som(expected)} edi, hozir {MoneyText.Som(planned)} (oyna ochilgandan keyingi sotuvlar yoki qaytarishlar). Hech narsa hisoblanmadi — tekshirib, qayta bosing."), true);
            if (charge is null)
            {
                if (st.ToChargeAmount <= 0.004)
                    return new ConsignmentOutcome(T("Начислять нечего: проданное уже начислено.", "Эсептей турган эч нерсе жок: сатылганы мурунтан эле эсептелген.", "Nothing to charge: everything sold is already charged.",
                        "Tahakkuk ettirilecek bir şey yok: satılan zaten tahakkuk etti.", "Hisoblanadigan narsa yo'q: sotilgani allaqachon hisoblangan."), false);
                // Номер — следующий после журнала И сервера: другая касса могла начислить под тем же номером (метка не повторяется).
                charge = new ConsignmentCharge
                {
                    N = ConsignmentRules.NextChargeNumber(doc, st.ServerCharges, QueuedNumbers(doc.Id)), Amount = st.ToChargeAmount, At = DateTime.Now,
                    Lines = st.Lines.Where(l => l.ToChargeQty > ConsignmentRules.Eps).GroupBy(l => l.Line.ProductId, StringComparer.OrdinalIgnoreCase)
                        .Select(g => new ConsignmentQty { ProductId = g.Key, Qty = ConsignmentRules.R3(g.Sum(x => x.ToChargeQty)) }).ToList(),
                };
                charge.Marker = ConsignmentRules.DebtMarker(doc.Id, charge.N);
                doc.Charges.Add(charge);
            }
            // Начисление — в журнал ДО денег и с проверкой записи: не записалось — долг не создаём.
            if (!PurchasesStore.TrySaveConsignment(doc, out var saveError))
                return new ConsignmentOutcome(NotSavedText(saveError), true, NotSaved: true);
            PosLogger.Log($"Консигнация {doc.Number}: начисление {charge.N} на {charge.Amount:0.00}, метка {charge.Marker}, поставщик «{doc.SupplierName}» ({doc.SupplierId}).", "PAYMENT");

            SupplierDebtResult debt;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(120));
                debt = await _gateway.RecordDebtAsync(new SupplierDebtRequest(doc.SupplierId, doc.SupplierName, charge.Marker, "", charge.Amount, charge.At,
                    charge.At.Date.AddDays(ConsignmentRules.DebtDays), ConsignmentRules.DebtDays, "consignment"), cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Консигнация {doc.Number}: долг {charge.Amount:0.00} не записан ({ex.GetType().Name}: {ex.Message}).", "ERROR");
                debt = new SupplierDebtResult(SupplierDebtResultKind.Failed, null, charge.Amount, ServerOutageMonitor.UserText(ex));
            }
            if (debt.Kind == SupplierDebtResultKind.Conflict)
            {
                // Сделка с этой меткой уже есть на другую сумму — это чужое начисление (другая касса, гонка): наше убираем, следующее чтение посчитает «уже начислено» заново.
                doc.Charges.Remove(charge);
                if (!PurchasesStore.TrySaveConsignment(doc, out var dropError, dropChargeN: charge.N))
                    PosLogger.Log($"Консигнация {doc.Number}: начисление {charge.N} (конфликт) не убрано из журнала ({dropError}) — «Сверить с сервером» уберёт его.", "WARNING");
                return new ConsignmentOutcome(SupplierDebtRecorder.ResultText(debt) + "\n" + T("Ничего не создано. Нажмите «Обновить»: начисленное на сервере посчитается заново.",
                    "Эч нерсе түзүлгөн жок. «Жаңыртуу» баскычын басыңыз: серверде эсептелгени кайра эсептелет.", "Nothing was created. Press “Refresh”: what is charged on the server will be counted again.",
                    "Hiçbir şey oluşturulmadı. «Yenile»ye basın: sunucudaki tahakkuk yeniden hesaplanır.", "Hech narsa yaratilmadi. «Yangilash»ni bosing: serverda hisoblangani qaytadan hisoblanadi."), true);
            }
            if (!debt.Recorded)
            {
                charge.Error = debt.Error ?? "";
                PurchasesStore.TrySaveConsignment(doc, out _);
                var failText = debt.Kind == SupplierDebtResultKind.Closed
                    ? SupplierDebtRecorder.ResultText(debt)
                    : T("Долг не записан.", "Карыз жазылган жок.", "The debt was not recorded.", "Borç kaydedilmedi.", "Qarz yozilmadi.")
                      + (string.IsNullOrWhiteSpace(debt.Error) ? "" : " " + T("Причина: ", "Себеби: ", "Reason: ", "Neden: ", "Sabab: ") + debt.Error);
                return new ConsignmentOutcome(failText + "\n" + T("Начисление сохранено: нажмите «Повторить начисление» — второй долг не создастся.",
                    "Эсептөө сакталды: «Эсептөөнү кайталоо» баскычын басыңыз — экинчи карыз түзүлбөйт.", "The charge is saved: press “Retry charge” — no second debt will be created.",
                    "Tahakkuk kaydedildi: «Tahakkuku tekrarla»ya basın — ikinci borç oluşmaz.", "Hisoblash saqlandi: «Hisoblashni qayta urinish»ni bosing — ikkinchi qarz yaratilmaydi."), true);
            }
            charge.Done = true;
            charge.DealId = debt.DealId ?? "";
            charge.Error = "";
            var text = SupplierDebtRecorder.ResultText(debt) + " " + T($"Начисление {ConsignmentRules.ChargeNumber(doc.Number, charge.N)}: за проданное.", $"Эсептөө {ConsignmentRules.ChargeNumber(doc.Number, charge.N)}: сатылган үчүн.",
                $"Charge {ConsignmentRules.ChargeNumber(doc.Number, charge.N)}: for the goods sold.", $"Tahakkuk {ConsignmentRules.ChargeNumber(doc.Number, charge.N)}: satılan için.", $"Hisoblash {ConsignmentRules.ChargeNumber(doc.Number, charge.N)}: sotilgani uchun.");
            if (!PurchasesStore.TrySaveConsignment(doc, out var finalError))
                return new ConsignmentOutcome(text + "\n" + T($"Долг записан, но отметка об этом в журнале закупок не записана ({finalError}). Нажмите «Обновить» — «уже начислено» берётся с сервера, второй долг не создастся.",
                    $"Карыз жазылды, бирок бул тууралуу белги сатып алуу журналына жазылган жок ({finalError}). «Жаңыртуу» баскычын басыңыз — «мурун эсептелгени» серверден алынат, экинчи карыз түзүлбөйт.",
                    $"The debt is recorded, but the mark of it was not written to the purchases journal ({finalError}). Press “Refresh” — “already charged” is taken from the server, no second debt will be created.",
                    $"Borç kaydedildi, ancak bunun işareti satın alma defterine yazılamadı ({finalError}). «Yenile»ye basın — «daha önce tahakkuk» sunucudan alınır, ikinci borç oluşmaz.",
                    $"Qarz yozildi, lekin bu haqda belgi xarid jurnaliga yozilmadi ({finalError}). «Yangilash»ni bosing — «avval hisoblangani» serverdan olinadi, ikkinchi qarz yaratilmaydi."), true);
            return new ConsignmentOutcome(text, debt.Kind == SupplierDebtResultKind.Duplicate, Done: true); // Duplicate — две сделки с одной меткой (гонка двух ПК): текст в ResultText
        }
        finally
        {
            lock (InFlight)
                InFlight.Remove(docId);
        }
    }

    // ------------------------------------------------------------------ 2026-12-06 (второе ревью): сверить с сервером, отменить, повтор из очереди, лимит возврата

    private IReadOnlyList<int> QueuedNumbers(string receiptId)
    {
        try
        {
            return _gateway.QueuedChargeNumbers(receiptId);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Консигнация: журнал записи долгов не прочитан для номеров начислений ({ex.Message}).", "WARNING");
            return Array.Empty<int>();
        }
    }

    private static ConsignmentOutcome NoDoc => new(T("Этот приход не найден в журнале этой кассы — нажмите «Обновить».", "Бул кирүү бул кассанын журналынан табылган жок — «Жаңыртуу» баскычын басыңыз.",
        "This delivery is not in this till's journal — press “Refresh”.", "Bu giriş bu kasanın defterinde yok — «Yenile»ye basın.", "Bu kirim bu kassa jurnalida yo'q — «Yangilash»ni bosing."), true);

    /// <summary>«Сверить с сервером»: не законченное начисление журнала, чья метка есть на сервере на другую сумму (владелец поправил сделку на сайте или другая касса начислила своё под тем же
    /// номером), принимается как фактическое — берётся сумма сервера, начисление помечается законченным, строка очереди «долг не записан» снимается. Денег не создаёт и не списывает.
    /// Подтверждение владельцем/администратором — в окне (здесь проверка прав). Запись в журнал проверяется.</summary>
    public async Task<ConsignmentOutcome> ReconcileAsync(string docId, CancellationToken ct = default)
    {
        if (_moneyRefusal() is { } denied)
            return new ConsignmentOutcome(denied, true);
        lock (InFlight)
        {
            if (!InFlight.Add(docId))
                return new ConsignmentOutcome(Busy, true);
        }
        try
        {
            var doc = PurchasesStore.Consignments().FirstOrDefault(c => string.Equals(c.Id, docId, StringComparison.OrdinalIgnoreCase));
            if (doc is null)
                return NoDoc;
            IReadOnlyList<SupplierDeal> deals;
            try
            {
                deals = await _gateway.DealsAsync(doc.SupplierId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                PosLogger.Log($"Консигнация {doc.Number}: сверка — долги поставщика не прочитаны ({ex.GetType().Name}: {ex.Message}).", "WARNING");
                return new ConsignmentOutcome(ChargesUnreadableText, true);
            }
            var server = ConsignmentRules.ServerCharges(deals, doc.Id);
            var adopted = new List<(ConsignmentCharge Charge, double Was, ConsignmentServerCharge Server)>();
            foreach (var c in doc.Charges.Where(c => !c.Done).ToList())
                if (server.FirstOrDefault(s => s.N == c.N) is { } s0)
                    adopted.Add((c, c.Amount, s0));
            if (adopted.Count == 0)
                return new ConsignmentOutcome(T("Расхождений нет: незаконченных начислений, которые уже есть на сервере, не найдено. Нажмите «Обновить».", "Айырма жок: серверде бар аякталбаган эсептөөлөр табылган жок. «Жаңыртуу» баскычын басыңыз.",
                    "No discrepancy: no unfinished charges that are already on the server were found. Press “Refresh”.", "Fark yok: sunucuda zaten bulunan tamamlanmamış tahakkuk bulunamadı. «Yenile»ye basın.",
                    "Farq yo'q: serverda allaqachon bor tugallanmagan hisoblash topilmadi. «Yangilash»ni bosing."), false);
            foreach (var (c, _, s) in adopted)
            {
                c.Amount = s.Amount;
                c.Done = true;
                c.DealId = s.DealId;
                c.Error = "";
            }
            if (!PurchasesStore.TrySaveConsignment(doc, out var saveError, adoptChargeNs: adopted.Select(a => a.Charge.N).ToList()))
                return new ConsignmentOutcome(NotSavedText(saveError), true, NotSaved: true);
            foreach (var (c, was, s) in adopted)
            {
                PosLogger.Log($"Консигнация {doc.Number}: начисление {c.N} сверено с сервером — было {was:0.00}, принято {s.Amount:0.00} (сделка {s.DealId}).", "PAYMENT");
                try
                {
                    await _gateway.CancelQueuedChargeAsync(c.Marker, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    PosLogger.Log($"Консигнация {doc.Number}: строка очереди {c.Marker} не снята ({ex.Message}).", "WARNING");
                }
            }
            return new ConsignmentOutcome(T($"Сверено с сервером: принято {MoneyText.Som(adopted.Sum(a => a.Server.Amount))} вместо {MoneyText.Som(adopted.Sum(a => a.Was))}. Новые деньги не создавались.",
                $"Сервер менен салыштырылды: {MoneyText.Som(adopted.Sum(a => a.Was))} ордуна {MoneyText.Som(adopted.Sum(a => a.Server.Amount))} кабыл алынды. Жаңы акча түзүлгөн жок.",
                $"Reconciled with the server: {MoneyText.Som(adopted.Sum(a => a.Server.Amount))} accepted instead of {MoneyText.Som(adopted.Sum(a => a.Was))}. No new money was created.",
                $"Sunucuyla eşitlendi: {MoneyText.Som(adopted.Sum(a => a.Was))} yerine {MoneyText.Som(adopted.Sum(a => a.Server.Amount))} kabul edildi. Yeni para oluşturulmadı.",
                $"Server bilan solishtirildi: {MoneyText.Som(adopted.Sum(a => a.Was))} o'rniga {MoneyText.Som(adopted.Sum(a => a.Server.Amount))} qabul qilindi. Yangi pul yaratilmadi."), false, Done: true);
        }
        finally
        {
            lock (InFlight)
                InFlight.Remove(docId);
        }
    }

    /// <summary>«Отменить начисление»: не законченное начисление, до сервера не дошедшее (сделки с этой меткой нет), убирается из журнала и из очереди «долг не записан»; потом «Начислить» посчитает по свежим данным
    /// (например, после возврата покупателя «к начислению» стало меньше). Если сервер не прочитан или сделка с меткой уже есть — отмены нет (сначала «Сверить с сервером»). Запись в журнал проверяется.</summary>
    public async Task<ConsignmentOutcome> CancelChargeAsync(string docId, CancellationToken ct = default)
    {
        if (_moneyRefusal() is { } denied)
            return new ConsignmentOutcome(denied, true);
        lock (InFlight)
        {
            if (!InFlight.Add(docId))
                return new ConsignmentOutcome(Busy, true);
        }
        try
        {
            var doc = PurchasesStore.Consignments().FirstOrDefault(c => string.Equals(c.Id, docId, StringComparison.OrdinalIgnoreCase));
            if (doc is null)
                return NoDoc;
            var pending = doc.Charges.FirstOrDefault(c => !c.Done);
            if (pending is null)
                return new ConsignmentOutcome(T("Незаконченного начисления нет — отменять нечего.", "Аякталбаган эсептөө жок — жокко чыгара турган нерсе жок.", "There is no unfinished charge — nothing to cancel.",
                    "Tamamlanmamış tahakkuk yok — iptal edilecek bir şey yok.", "Tugallanmagan hisoblash yo'q — bekor qilinadigan narsa yo'q."), false);
            IReadOnlyList<SupplierDeal> deals;
            try
            {
                deals = await _gateway.DealsAsync(doc.SupplierId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                PosLogger.Log($"Консигнация {doc.Number}: отмена начисления — долги поставщика не прочитаны ({ex.GetType().Name}: {ex.Message}).", "WARNING");
                return new ConsignmentOutcome(ChargesUnreadableText + " " + T("Пока долги не прочитаны, начисление не отменяется: сделка могла уже создаться.", "Карыздар окулмайынча эсептөө жокко чыгарылбайт: бүтүм түзүлүп калган болушу мүмкүн.",
                    "The charge is not cancelled while the debts can't be read: the deal may already exist.", "Borçlar okunana kadar tahakkuk iptal edilmez: işlem zaten oluşmuş olabilir.", "Qarzlar o'qilmaguncha hisoblash bekor qilinmaydi: bitim allaqachon yaratilgan bo'lishi mumkin."), true);
            }
            if (ConsignmentRules.ServerCharges(deals, doc.Id).Any(s => s.N == pending.N))
                return new ConsignmentOutcome(T($"Начисление {pending.Marker} уже есть на сервере — отменять нельзя. Нажмите «Сверить с сервером» или «Обновить».", $"{pending.Marker} эсептөөсү серверде бар — жокко чыгарууга болбойт. «Серверге салыштыруу» же «Жаңыртуу» баскычын басыңыз.",
                    $"The charge {pending.Marker} is already on the server — it cannot be cancelled. Press “Reconcile with server” or “Refresh”.", $"{pending.Marker} tahakkuku sunucuda zaten var — iptal edilemez. «Sunucuyla eşitle» veya «Yenile»ye basın.",
                    $"{pending.Marker} hisoblash serverda allaqachon bor — bekor qilib bo'lmaydi. «Server bilan solishtirish» yoki «Yangilash»ni bosing."), true);
            var queue = await _gateway.CancelQueuedChargeAsync(pending.Marker, ct).ConfigureAwait(false);
            if (queue == DebtQueueCancel.AlreadyDone)
                return new ConsignmentOutcome(T($"Долг по начислению {pending.Marker} уже записан — отменять нельзя. Нажмите «Обновить».", $"{pending.Marker} эсептөөсү боюнча карыз жазылып калган — жокко чыгарууга болбойт. «Жаңыртуу» баскычын басыңыз.",
                    $"The debt for the charge {pending.Marker} is already recorded — it cannot be cancelled. Press “Refresh”.", $"{pending.Marker} tahakkuku için borç zaten kaydedildi — iptal edilemez. «Yenile»ye basın.",
                    $"{pending.Marker} hisoblash bo'yicha qarz allaqachon yozilgan — bekor qilib bo'lmaydi. «Yangilash»ni bosing."), true);
            if (queue is DebtQueueCancel.MaybeInFlight or DebtQueueCancel.Failed)
                return new ConsignmentOutcome(queue == DebtQueueCancel.MaybeInFlight
                    ? T("Запрос на создание долга ушёл совсем недавно, ответ мог не дойти — подождите пару минут, нажмите «Обновить» и повторите.", "Карыз түзүү суроосу жаңы эле кеткен, жооп келбей калышы мүмкүн — бир нече мүнөт күтүп, «Жаңыртуу» басып, кайталаңыз.",
                        "The request to create the debt was sent very recently and the answer may not have arrived — wait a couple of minutes, press “Refresh” and try again.", "Borç oluşturma isteği çok yakın zamanda gitti, yanıt gelmemiş olabilir — birkaç dakika bekleyip «Yenile»ye basın ve tekrar deneyin.", "Qarz yaratish so'rovi yaqinda yuborilgan, javob kelmagan bo'lishi mumkin — bir necha daqiqa kutib, «Yangilash»ni bosing va qayta urining.")
                    : T("Журнал записи долгов не сохранился — начисление не отменено.", "Карыз жазуу журналы сакталган жок — эсептөө жокко чыгарылган жок.", "The debt log could not be saved — the charge was not cancelled.",
                        "Borç kayıt günlüğü kaydedilemedi — tahakkuk iptal edilmedi.", "Qarz yozish jurnali saqlanmadi — hisoblash bekor qilinmadi."), true);
            doc.Charges.Remove(pending);
            if (!PurchasesStore.TrySaveConsignment(doc, out var saveError, dropChargeN: pending.N))
                return new ConsignmentOutcome(NotSavedText(saveError), true, NotSaved: true);
            PosLogger.Log($"Консигнация {doc.Number}: незаконченное начисление {pending.N} ({pending.Amount:0.00}, метка {pending.Marker}) отменено, на сервере сделки с такой меткой нет.", "PAYMENT");
            return new ConsignmentOutcome(T($"Начисление {ConsignmentRules.ChargeNumber(doc.Number, pending.N)} на {MoneyText.Som(pending.Amount)} отменено. Деньги не создавались; «Начислить» посчитает заново.",
                $"{ConsignmentRules.ChargeNumber(doc.Number, pending.N)} эсептөөсү {MoneyText.Som(pending.Amount)} жокко чыгарылды. Акча түзүлгөн жок; «Эсептөө» кайра эсептейт.",
                $"The charge {ConsignmentRules.ChargeNumber(doc.Number, pending.N)} of {MoneyText.Som(pending.Amount)} was cancelled. No money was created; “Charge” will recalculate.",
                $"{ConsignmentRules.ChargeNumber(doc.Number, pending.N)} tahakkuku {MoneyText.Som(pending.Amount)} iptal edildi. Para oluşturulmadı; «Tahakkuk» yeniden hesaplar.",
                $"{ConsignmentRules.ChargeNumber(doc.Number, pending.N)} hisoblash {MoneyText.Som(pending.Amount)} bekor qilindi. Pul yaratilmadi; «Hisoblash» qaytadan hisoblaydi."), false, Done: true);
        }
        finally
        {
            lock (InFlight)
                InFlight.Remove(docId);
        }
    }

    private static readonly System.Text.RegularExpressions.Regex QueuedMarker = new(@"^consign:(?<id>.+)-(?<n>\d+)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>2026-12-06 (второе ревью, п. 3): повтор строки «consign:X-n» из очереди «долг не записан» проходит ТЕ ЖЕ проверки консигнации, что и «Начислить» (серверные начисления, сумма не больше «к начислению»,
    /// права, запись в журнал до денег). Начисления в журнале нет — строка не повторяется вслепую: есть сделка на сервере → строка снимается как записанная; нет → строка снимается, начисление делается заново в окне «Консигнация».</summary>
    public async Task<SupplierDebtResult> RetryQueuedAsync(SupplierDebtRequest req, CancellationToken ct = default)
    {
        var m = QueuedMarker.Match(req.Marker);
        if (!m.Success)
            return new SupplierDebtResult(SupplierDebtResultKind.Failed, null, req.Amount, T("не разобрать метку начисления", "эсептөө белгисин ажыратуу мүмкүн эмес", "can't parse the charge mark", "tahakkuk işareti çözülemedi", "hisoblash belgisini ajratib bo'lmadi"));
        var id = m.Groups["id"].Value;
        var n = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
        var doc = PurchasesStore.Consignments().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        var charge = doc?.Charges.FirstOrDefault(c => c.N == n);
        if (doc is null || charge is null)
        {
            if (_moneyRefusal() is { } denied)
                return new SupplierDebtResult(SupplierDebtResultKind.Failed, null, req.Amount, denied);
            IReadOnlyList<SupplierDeal> deals;
            try
            {
                deals = await _gateway.DealsAsync(req.SupplierId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return new SupplierDebtResult(SupplierDebtResultKind.Failed, null, req.Amount, ChargesUnreadableText);
            }
            var onServer = ConsignmentRules.ServerCharges(deals, id).FirstOrDefault(s => s.N == n);
            await _gateway.CancelQueuedChargeAsync(req.Marker, ct).ConfigureAwait(false);
            if (onServer is not null)
                return new SupplierDebtResult(SupplierDebtResultKind.AlreadyRecorded, onServer.DealId, onServer.Amount, null);
            PosLogger.Log($"Консигнация: строка очереди {req.Marker} снята — начисления нет в журнале этой кассы, на сервере сделки нет.", "PAYMENT");
            return new SupplierDebtResult(SupplierDebtResultKind.Failed, null, req.Amount, T("записи начисления нет в журнале этой кассы — строка снята, чтобы не создать долг мимо проверок. Откройте «Консигнацию» и начислите заново",
                "бул кассанын журналында эсептөө жазуусу жок — тизме саптары алынды, текшерүүсүз карыз түзүлбөсүн үчүн. «Консигнацияны» ачып, кайра эсептеңиз", "there is no charge record in this till's journal — the queue line was removed so a debt is not created bypassing the checks. Open “Consignment” and charge again",
                "bu kasanın defterinde tahakkuk kaydı yok — kontrolleri atlayarak borç oluşmasın diye satır kaldırıldı. «Konsinyasyon»u açıp yeniden tahakkuk ettirin", "bu kassa jurnalida hisoblash yozuvi yo'q — tekshiruvlarni chetlab qarz yaratilmasin deb qator olib tashlandi. «Konsignatsiya»ni ochib qaytadan hisoblang"));
        }
        if (charge.Done)
            return await _gateway.RecordDebtAsync(req, ct).ConfigureAwait(false); // долг уже записан — журнал долгов найдёт сделку по метке
        var outcome = await ChargeAsync(id, charge.Amount, ct).ConfigureAwait(false);
        var done = PurchasesStore.Consignments().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase))?.Charges.FirstOrDefault(c => c.N == n);
        return outcome.Done || done is { Done: true }
            ? new SupplierDebtResult(SupplierDebtResultKind.Created, done?.DealId, charge.Amount, null)
            : new SupplierDebtResult(SupplierDebtResultKind.Failed, null, charge.Amount, outcome.Text);
    }

    /// <summary>2026-12-06 (второе ревью, п. 7): сколько по каждой строке прихода консигнации можно вернуть поставщику (общий «Возврат поставщику» по такому приходу не должен отдавать проданное и начисленное).
    /// Ключ — id строки прихода (и «p:&lt;товар&gt;» для строк без id). Посчитать нельзя (сервер, продажи, начисления, очередь продаж) — Known = false и причина.</summary>
    public async Task<ConsignmentReturnLimit> ReturnLimitAsync(string receiptId, CancellationToken ct = default)
    {
        var empty = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        ConsignmentSnapshot snap;
        try
        {
            snap = await LoadAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            PosLogger.Log($"Консигнация: лимит возврата по приходу {receiptId} не посчитан ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            return new ConsignmentReturnLimit(false, ServerOutageMonitor.UserText(ex), empty);
        }
        var st = snap.Items.FirstOrDefault(i => string.Equals(i.Doc.Id, receiptId, StringComparison.OrdinalIgnoreCase));
        if (st is null)
            return new ConsignmentReturnLimit(false, snap.ServerProblem.Length > 0 ? snap.ServerProblem : NoDoc.Text, empty);
        if (!st.OnServer || !st.SoldKnown)
            return new ConsignmentReturnLimit(false, st.SoldProblem.Length > 0 ? st.SoldProblem : snap.ServerProblem, empty);
        if (!st.ChargesKnown)
            return new ConsignmentReturnLimit(false, st.ChargesProblem.Length > 0 ? st.ChargesProblem : ChargesUnreadableText, empty);
        if (st.PendingSalesProblem.Length > 0)
            return new ConsignmentReturnLimit(false, st.PendingSalesProblem, empty);
        if (st.Doc.HasPendingReturn)
            return new ConsignmentReturnLimit(false, T("По этому приходу есть не завершённый возврат непроданного — завершите его в окне «Консигнация» («Повторить возврат»).", "Бул кирүү боюнча аякталбаган кайтаруу бар — аны «Консигнация» терезесинде аягына чыгарыңыз («Кайтарууну кайталоо»).",
                "This delivery has an unfinished return of unsold goods — finish it in the “Consignment” window (“Retry return”).", "Bu giriş için tamamlanmamış bir iade var — «Konsinyasyon» penceresinde bitirin («İadeyi tekrarla»).",
                "Bu kirim bo'yicha tugallanmagan qaytarish bor — uni «Konsignatsiya» oynasida tugating («Qaytarishni qayta urinish»)."), empty);
        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in st.Lines)
        {
            var key = l.Line.ReceiptLineId.Length > 0 ? l.Line.ReceiptLineId : "p:" + l.Line.ProductId;
            map[key] = map.GetValueOrDefault(key) + ConsignmentRules.R3(l.Unsold / l.Line.Factor); // 2026-12-07: лимит — в единицах сервера (упаковки), как строка прихода
        }
        var over = st.OverchargedQty > ConsignmentRules.Eps || st.OverchargedAmount > ConsignmentRules.MoneyEps;
        return new ConsignmentReturnLimit(true, over ? OverchargedText(st.OverchargedQty, st.OverchargedAmount) : "", map);
    }

    // ------------------------------------------------------------------ «Вернуть непроданное»

    /// <summary>Вернуть поставщику непроданное: существующий возврат со строками на остаток консигнации, без денежной компенсации (долг за непроданное не начислялся). Единицы, за которые долг уже
    /// начислен (покупатель вернул товар после начисления), не возвращаются — их сначала поправляют в долге. Операция пишется в журнал ДО отправки, ключ повтора хранится в ней; повтор
    /// после обрыва проверяет, не вырос ли «возвращено» на сервере, и шлёт тот же ключ.</summary>
    /// <param name="expectedQty">Количество, которое владелец видел на подтверждении: пересчёт дал другое — ничего не возвращаем, просим проверить.</param>
    public async Task<ConsignmentOutcome> ReturnAsync(string docId, double? expectedQty = null, CancellationToken ct = default)
    {
        if (_moneyRefusal() is { } denied)
            return new ConsignmentOutcome(denied, true);
        lock (InFlight)
        {
            if (!InFlight.Add(docId))
                return new ConsignmentOutcome(Busy, true);
        }
        try
        {
            var (st, early) = await FreshAsync(docId, ct).ConfigureAwait(false);
            if (early is not null)
                return early;
            var doc = st!.Doc;
            var op = doc.Returns.FirstOrDefault(r => !r.Done);
            // 2026-12-07 (аудит 07.12, дыра №2): повтор незаконченного возврата не шлёт старое количество вслепую. Если прошлая попытка на сервер не дошла («возвращено» не выросло), а непроданного стало меньше
            // (после обрыва что-то продали), старое количество увело бы остаток в минус, а проданное не начислилось бы. Такой возврат снимается и считается заново по свежему «непроданному» (как новый).
            if (op is not null && !ReturnReachedServer(op, st) && op.Lines.Any(l => st.Lines.FirstOrDefault(v => SameLine(v.Line, l)) is not { } v || v.Unsold + ConsignmentRules.Eps * v.Line.Factor < l.Qty * v.Line.Factor))
            {
                if (DateTime.Now - op.At < StaleReturnWait)
                    return new ConsignmentOutcome(StaleReturnWaitText, true);
                doc.Returns.Remove(op);
                if (!PurchasesStore.TrySaveConsignment(doc, out var dropError, dropReturnKey: op.Key))
                    return new ConsignmentOutcome(NotSavedText(dropError), true, NotSaved: true);
                PosLogger.Log($"Консигнация {doc.Number}: возврат {op.N} не дошёл до сервера, а непроданного стало меньше — старое количество не отправляется, считаем заново.", "STOCK");
                op = null;
            }
            if (op is null)
            {
                // Новый возврат — только когда «уже начислено» прочитано с сервера (иначе непроданное могло быть посчитано без учёта начисленного) и очередь продаж пуста.
                if (!st.ChargesKnown)
                    return new ConsignmentOutcome(st.ChargesProblem.Length > 0 ? st.ChargesProblem : ChargesUnreadableText, true);
                if (st.PendingSalesProblem.Length > 0)
                    return new ConsignmentOutcome(st.PendingSalesProblem, true);
            }
            var plannedQty = op is not null ? ConsignmentRules.R3(op.Lines.Sum(l => l.Qty * FactorOf(doc, l))) : st.UnsoldQty; // 2026-12-07: в штуках (op.Lines — в единицах сервера)
            if (expectedQty is { } expected && Math.Abs(plannedQty - expected) > ConsignmentRules.Eps)
            {
                var was = expected.ToString("0.###", CultureInfo.CurrentCulture);
                var now = plannedQty.ToString("0.###", CultureInfo.CurrentCulture);
                return new ConsignmentOutcome(T($"Непроданное изменилось: было {was}, теперь {now} (продажи или возвраты после открытия окна). Ничего не возвращено — проверьте и нажмите ещё раз.",
                    $"Сатылбаганы өзгөрдү: {was} болчу, азыр {now} (терезе ачылгандан кийинки сатуулар же кайтаруулар). Эч нерсе кайтарылган жок — текшерип, кайра басыңыз.",
                    $"The unsold quantity changed: it was {was}, now {now} (sales or returns after the window was opened). Nothing was returned — check and press again.",
                    $"Satılmayan miktar değişti: {was} idi, şimdi {now} (pencere açıldıktan sonraki satışlar veya iadeler). Hiçbir şey iade edilmedi — kontrol edip tekrar basın.",
                    $"Sotilmagani o'zgardi: {was} edi, hozir {now} (oyna ochilgandan keyingi sotuvlar yoki qaytarishlar). Hech narsa qaytarilmadi — tekshirib, qayta bosing."), true);
            }
            if (op is not null)
            {
                // Прошлая попытка могла дойти до сервера: «возвращено» по строкам уже выросло — повторно не отправляем.
                if (ReturnReachedServer(op, st))
                {
                    op.Done = true;
                    op.Error = "";
                    PosLogger.Log($"Консигнация {doc.Number}: возврат {op.N} уже проведён на сервере — второй раз не отправляем.", "PAYMENT");
                    var saved = PurchasesStore.TrySaveConsignment(doc, out var markError);
                    return new ConsignmentOutcome(ReturnedText(op) + (saved ? "" : "\n" + MarkNotSavedText(markError)), !saved, Done: true);
                }
            }
            else
            {
                var lines = st.Lines.Where(l => l.Unsold > ConsignmentRules.Eps).ToList();
                if (lines.Count == 0)
                    return new ConsignmentOutcome(st.OverchargedQty > ConsignmentRules.Eps
                        ? OverchargedText(st.OverchargedQty, st.OverchargedAmount)
                        : T("Возвращать нечего: непроданного остатка нет.", "Кайтарууга эч нерсе жок: сатылбаган калдык жок.", "Nothing to return: there is no unsold stock.",
                            "İade edilecek bir şey yok: satılmamış stok yok.", "Qaytariladigan narsa yo'q: sotilmagan qoldiq yo'q."), st.OverchargedQty > ConsignmentRules.Eps);
                op = new ConsignmentReturnOp
                {
                    N = doc.Returns.Select(r => r.N).DefaultIfEmpty(0).Max() + 1, Key = Guid.NewGuid().ToString("D"), At = DateTime.Now,
                    Lines = lines.Select(l => new ConsignmentReturnLine { ProductId = l.Line.ProductId, ReceiptLineId = l.Line.ReceiptLineId, Qty = ConsignmentRules.R3(l.Unsold / l.Line.Factor), Price = l.Line.Price, BaseReturned = l.Line.Returned }).ToList(), // 2026-12-07: штуки → единицы сервера (упаковки)
                };
                doc.Returns.Add(op);
            }
            if (!PurchasesStore.TrySaveConsignment(doc, out var saveError))
                return new ConsignmentOutcome(NotSavedText(saveError), true, NotSaved: true);
            PosLogger.Log($"Консигнация {doc.Number}: возврат непроданного {op.N}, строк {op.Lines.Count}, ключ {op.Key}, поставщик «{doc.SupplierName}» ({doc.SupplierId}).", "STOCK");

            var body = new Dictionary<string, object?>
            {
                ["reason"] = "other",
                ["comment"] = $"{ConsignmentRules.Marker} возврат непроданного, приход {doc.Number}",
                ["compensation"] = "none",
                ["receipt_id"] = doc.Id,
                ["items"] = op.Lines.Select(l =>
                {
                    var item = new Dictionary<string, object?>
                    {
                        ["product_id"] = l.ProductId,
                        ["qty"] = l.Qty.ToString("0.###", CultureInfo.InvariantCulture),
                        ["purchase_price"] = l.Price.ToString("0.####", CultureInfo.InvariantCulture),
                    };
                    if (l.ReceiptLineId.Length > 0)
                        item["receipt_item_id"] = l.ReceiptLineId;
                    return item;
                }).ToList(),
            };
            SupplierReturnPosted posted;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(60));
                posted = await _gateway.PostReturnAsync(doc.SupplierId, body, op.Key, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Консигнация {doc.Number}: возврат {op.N} не оформлен ({ex.GetType().Name}: {ex.Message}).", "WARNING");
                if (ex is ApiException { StatusCode: >= 400 and < 500 and not 408 and not 429 and not 423 and not 425 })
                {
                    // Сервер ответил отказом — возврата нет; запись убираем, следующая попытка посчитает остаток заново.
                    doc.Returns.Remove(op);
                    PurchasesStore.TrySaveConsignment(doc, out _, dropReturnKey: op.Key);
                    return new ConsignmentOutcome(T("Сервер отказал в возврате: ", "Сервер кайтарууга уруксат берген жок: ", "The server refused the return: ", "Sunucu iadeyi reddetti: ", "Server qaytarishni rad etdi: ")
                        + ReceivingServerMessages.Describe(ex), true);
                }
                op.Error = ServerOutageMonitor.UserText(ex);
                PurchasesStore.TrySaveConsignment(doc, out _);
                return new ConsignmentOutcome(T("Ответ сервера не получен — возврат мог пройти. ", "Сервердин жообу алынган жок — кайтаруу өтүп кетиши мүмкүн. ", "No answer from the server — the return may have gone through. ",
                    "Sunucudan yanıt alınmadı — iade geçmiş olabilir. ", "Serverdan javob olinmadi — qaytarish o'tgan bo'lishi mumkin. ")
                    + T("Нажмите «Обновить», затем «Повторить возврат» — второй возврат не оформится.", "«Жаңыртуу», андан кийин «Кайтарууну кайталоо» баскычын басыңыз — экинчи кайтаруу түзүлбөйт.",
                        "Press “Refresh”, then “Retry return” — a second return will not be created.", "«Yenile», sonra «İadeyi tekrarla»ya basın — ikinci iade oluşmaz.",
                        "«Yangilash», keyin «Qaytarishni qayta urinish»ni bosing — ikkinchi qaytarish yaratilmaydi."), true);
            }
            op.Done = true;
            op.ReturnId = posted.Id ?? "";
            op.Error = "";
            var ok = PurchasesStore.TrySaveConsignment(doc, out var finalError);
            return new ConsignmentOutcome(ReturnedText(op) + (ok ? "" : "\n" + MarkNotSavedText(finalError)), !ok, Done: true);
        }
        finally
        {
            lock (InFlight)
                InFlight.Remove(docId);
        }
    }

    /// <summary>2026-12-07: «возвращено» по всем строкам операции уже выросло на сервере — прошлая попытка дошла.</summary>
    private static bool ReturnReachedServer(ConsignmentReturnOp op, ConsignmentStatus st) =>
        op.Lines.All(l => st.Lines.FirstOrDefault(v => SameLine(v.Line, l)) is { } v && v.Line.Returned + ConsignmentRules.Eps >= l.BaseReturned + l.Qty);

    private static double FactorOf(ConsignmentDoc doc, ConsignmentReturnLine l) =>
        doc.Lines.FirstOrDefault(x => SameLine(x, l))?.Factor ?? 1;

    /// <summary>2026-12-07: незавершённый возврат моложе этого срока ещё мог идти на сервере (ответ запаздывает) — заново его не считаем.</summary>
    private static readonly TimeSpan StaleReturnWait = TimeSpan.FromMinutes(5);

    private static string StaleReturnWaitText => T("Прошлая отправка этого возврата была меньше 5 минут назад и могла ещё дойти до сервера. Подождите, нажмите «Обновить» и повторите — количество будет пересчитано по свежим продажам.",
        "Бул кайтаруунун мурунку жөнөтүлүшү 5 мүнөттөн аз мурун болгон, сервердин жообу кечигиши мүмкүн. Күтүп, «Жаңыртуу» баскычын басып, кайталаңыз — саны жаңы сатуулар боюнча кайра эсептелет.",
        "The previous sending of this return was less than 5 minutes ago and may still reach the server. Wait, press “Refresh” and retry — the quantity will be recalculated from the fresh sales.",
        "Bu iadenin önceki gönderimi 5 dakikadan kısa süre önceydi ve hâlâ sunucuya ulaşabilir. Bekleyin, «Yenile»ye basıp tekrar deneyin — miktar güncel satışlara göre yeniden hesaplanır.",
        "Bu qaytarishning oldingi yuborilishi 5 daqiqadan kam oldin edi va serverga hali yetib borishi mumkin. Kuting, «Yangilash»ni bosib qayta urining — miqdor yangi sotuvlar bo'yicha qayta hisoblanadi.");

    private static bool SameLine(ConsignmentLine line, ConsignmentReturnLine l) =>
        l.ReceiptLineId.Length > 0 ? string.Equals(line.ReceiptLineId, l.ReceiptLineId, StringComparison.OrdinalIgnoreCase) : string.Equals(line.ProductId, l.ProductId, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ общее

    /// <summary>Свежее состояние прихода для денежного действия. Второе значение — готовый отказ (приход не найден на сервере, «продано» не посчитано).</summary>
    private async Task<(ConsignmentStatus? Status, ConsignmentOutcome? Early)> FreshAsync(string docId, CancellationToken ct)
    {
        var snap = await LoadAsync(ct).ConfigureAwait(false);
        var st = snap.Items.FirstOrDefault(i => string.Equals(i.Doc.Id, docId, StringComparison.OrdinalIgnoreCase));
        if (st is null)
            return (null, new ConsignmentOutcome(T("Этот приход не найден — нажмите «Обновить».", "Бул кирүү табылган жок — «Жаңыртуу» баскычын басыңыз.", "This delivery was not found — press “Refresh”.",
                "Bu giriş bulunamadı — «Yenile»ye basın.", "Bu kirim topilmadi — «Yangilash»ni bosing."), true));
        if (!st.OnServer || !st.SoldKnown)
            return (null, new ConsignmentOutcome(st.SoldProblem.Length > 0 ? st.SoldProblem : snap.ServerProblem, true));
        return (st, null);
    }

    private static string Busy => T("Этот приход уже обрабатывается — подождите.", "Бул кирүү азыр иштелип жатат — күтө туруңуз.", "This delivery is already being processed — please wait.",
        "Bu giriş zaten işleniyor — bekleyin.", "Bu kirim allaqachon ishlanmoqda — kuting.");

    private static string NotSavedText(string error) => T($"Не удалось записать в журнал закупок этого компьютера ({error}) — деньги НЕ проведены. Закройте другие программы, которые могут занимать папку данных кассы, и повторите.",
        $"Ушул компьютердин сатып алуу журналына жазуу мүмкүн болгон жок ({error}) — акча ӨТКӨРҮЛГӨН ЭМЕС. Кассанын маалымат папкасын ээлеп турган башка программаларды жаап, кайталаңыз.",
        $"Could not write to this computer's purchases journal ({error}) — no money was posted. Close other programs that may be holding the till's data folder and try again.",
        $"Bu bilgisayarın satın alma defterine yazılamadı ({error}) — para İŞLENMEDİ. Kasanın veri klasörünü tutabilecek diğer programları kapatıp tekrar deneyin.",
        $"Shu kompyuterning xarid jurnaliga yozib bo'lmadi ({error}) — pul O'TKAZILMADI. Kassaning ma'lumot papkasini band qilishi mumkin bo'lgan boshqa dasturlarni yopib, qayta urining.");

    private static string MarkNotSavedText(string error) => T($"Отметка об этом в журнале закупок не записана ({error}). Нажмите «Обновить».", $"Бул тууралуу белги сатып алуу журналына жазылган жок ({error}). «Жаңыртуу» баскычын басыңыз.",
        $"The mark of it was not written to the purchases journal ({error}). Press “Refresh”.", $"Bunun işareti satın alma defterine yazılamadı ({error}). «Yenile»ye basın.",
        $"Bu haqda belgi xarid jurnaliga yozilmadi ({error}). «Yangilash»ni bosing.");

    private static string ReturnedText(ConsignmentReturnOp op)
    {
        var qty = ConsignmentRules.R3(op.Lines.Sum(l => l.Qty)).ToString("0.###", CultureInfo.CurrentCulture);
        return T($"Непроданное возвращено поставщику: {qty}. Остаток на складе уменьшен.", $"Сатылбаганы жеткирүүчүгө кайтарылды: {qty}. Кампадагы калдык азайды.", $"Unsold goods returned to the supplier: {qty}. The stock was reduced.",
            $"Satılmayan ürün tedarikçiye iade edildi: {qty}. Stok azaldı.", $"Sotilmagani yetkazib beruvchiga qaytarildi: {qty}. Ombordagi qoldiq kamaydi.");
    }
}
