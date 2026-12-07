using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-07: сервер принимает приход одной суммой (kind:"quick") и сам записывает расход и долг — тогда касса их не пишет (Channel="server"). Нет связи или сервер не умеет —
// прежний путь ниже (Channel="local"). Документы, записанные до этой правки (Channel пуст), на сервер не отправляются.
// 2026-12-06 (ТЗ «склад лучше UMAG», волна 3): «Быстрая приёмка» — проведение прихода одной суммой. Новых денежных путей нет: долг — тот же SupplierDebtRecorder
// (сделка-долг, метка receipt:<Id документа>, защита от двойного долга), оплаченная часть — те же шаги, что у приёмки с товарами (PurchasePaymentService.DrawerWithdrawal /
// CompanyExpenseAsync). Повтор после обрыва не задвоит деньги: Id документа — единый ключ (метка долга, номер изъятия, source_id расхода + поиск готовой операции),
// выполненные шаги отмечены в документе (DebtDone / PaidDone). Остатки не меняются.

/// <summary>Итог проведения. NotSaved — документ не удалось записать в журнал: деньги НЕ проводились (2026-12-06, ревью денег, п. 1).</summary>
public sealed record QuickReceiptOutcome(QuickReceiptDoc Doc, string Summary, bool Warning, bool NotSaved = false);

public static class QuickReceiptService
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static readonly HashSet<string> InFlight = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Провести документ. Doc уже проверен <see cref="QuickReceiptPlan.Build"/> (Paid / Debt заполнены). Исключений по деньгам не бросает — итог с предупреждениями.
    /// Порядок (ревью денег 06.12): права → документ записывается в журнал И ПРОВЕРЯЕТСЯ → только потом деньги; не записался — деньги не проводятся. Тот же документ можно
    /// провести повторно (шаги с отметкой DebtDone / PaidDone пропускаются, остальные идут с тем же Id — второго долга и расхода не будет).</summary>
    public static async Task<QuickReceiptOutcome> PostAsync(QuickReceiptDoc doc)
    {
        lock (InFlight)
        {
            if (!InFlight.Add(doc.Id))
                return new QuickReceiptOutcome(doc, T("Этот документ уже проводится — подождите.", "Бул документ азыр өткөрүлүп жатат — күтө туруңуз.", "This document is already being posted — please wait.",
                    "Bu belge zaten işleniyor — bekleyin.", "Bu hujjat allaqachon o'tkazilmoqda — kuting."), true);
        }
        try
        {
            return await PostCoreAsync(doc).ConfigureAwait(true);
        }
        finally
        {
            lock (InFlight)
                InFlight.Remove(doc.Id);
        }
    }

    /// <summary>Повтор из истории: незавершённые шаги документа с тем же Id. null — такого документа нет (в журнале этой компании).</summary>
    public static async Task<QuickReceiptOutcome?> RetryAsync(string docId)
    {
        var doc = PurchasesStore.QuickReceipts().FirstOrDefault(q => string.Equals(q.Id, docId, StringComparison.OrdinalIgnoreCase));
        if (doc is null)
            return null;
        if (!doc.IsPending)
            return new QuickReceiptOutcome(doc, "", false);
        PosLogger.Log($"Быстрая приёмка {doc.Number}: повтор незавершённых шагов (долг {(doc.DebtDone ? "есть" : "нет")}, оплата {(doc.PaidDone ? "есть" : "нет")}).", "PAYMENT");
        return await PostAsync(doc).ConfigureAwait(true);
    }

    private static string FromDrawerPayKind(QuickReceiptDoc doc) => doc.PayKind == "drawer" || (doc.PayKind == "partial" && doc.PartialFromDrawer) ? "drawer" : "company";

    private static async Task<QuickReceiptOutcome> PostCoreAsync(QuickReceiptDoc doc)
    {
        var supplier = new PurchaseReceivingService.Supplier(doc.SupplierId, doc.SupplierName);
        // Права: открыть — как обычная приёмка; оплата из кассы компании — владелец / админ (шаг ещё не сделан).
        if (QuickReceiptAccess.OpenRefusal() is { } denied)
            return new QuickReceiptOutcome(doc, denied, true);
        if (doc.Paid > 0.004 && !doc.PaidDone && FromDrawerPayKind(doc) == "company" && QuickReceiptAccess.CompanyCashRefusal(doc.CashboxName ?? "", doc.Paid, null) is { } cashDenied)
            return new QuickReceiptOutcome(doc, cashDenied, true);
        var firstTime = doc.CreatedAt == default;
        if (firstTime)
        {
            var now = DateTime.Now;
            doc.CreatedAt = now;
            doc.At = doc.At.Date + now.TimeOfDay; // дата — выбранная кассиром, время — сейчас
            doc.Cashier = PosApp.CurrentUserDisplayName ?? PosApp.CurrentUserId ?? "";
            if (doc.Debt > 0.004)
                doc.DueDate = doc.At.Date.AddDays(doc.DueDays);
            if (doc.Paid > 0.004 && FromDrawerPayKind(doc) == "drawer")
                doc.ShiftId = PosApp.ActiveShiftId ?? ""; // изъятие при повторе — только в эту смену
            // 2026-12-07: без связи — прежний путь (ничего не ухудшаем); оплата из ящика без открытой смены — тоже, там понятный отказ и повтор.
            var noDrawer = doc.Paid > 0.004 && FromDrawerPayKind(doc) == "drawer" && !PurchasePaymentService.DrawerAvailable;
            doc.Channel = OfflineModeHelper.SellLocally || noDrawer || doc.DebtDone || doc.PaidDone ? "local" : "server";
        }
        // Документ — в журнал ДО денег и с проверкой записи: не записался — деньги не проводим (иначе деньги ушли бы, а документа не было бы).
        if (!PurchasesStore.TrySaveQuickReceipt(doc, out var saveError))
        {
            if (firstTime)
            {
                doc.CreatedAt = default; // следующая попытка — как первая
                doc.Number = "";
            }
            return new QuickReceiptOutcome(doc, T($"Документ не записан в журнал закупок этого компьютера ({saveError}) — деньги НЕ проведены. Закройте другие программы, которые могут занимать папку данных кассы, и нажмите «Принять» ещё раз.",
                $"Документ ушул компьютердин сатып алуу журналына жазылган жок ({saveError}) — акча ӨТКӨРҮЛГӨН ЭМЕС. Кассанын маалымат папкасын ээлеп турган башка программаларды жаап, «Кабыл алуу» баскычын кайра басыңыз.",
                $"The document was not written to this computer's purchases journal ({saveError}) — no money was posted. Close other programs that may be holding the till's data folder and press “Accept” again.",
                $"Belge bu bilgisayarın satın alma defterine yazılamadı ({saveError}) — para İŞLENMEDİ. Kasanın veri klasörünü tutabilecek diğer programları kapatıp «Kabul et»e tekrar basın.",
                $"Hujjat shu kompyuterning xarid jurnaliga yozilmadi ({saveError}) — pul O'TKAZILMADI. Kassaning ma'lumot papkasini band qilishi mumkin bo'lgan boshqa dasturlarni yopib, «Qabul qilish»ni qayta bosing."),
                true, NotSaved: true);
        }
        PosLogger.Log($"Быстрая приёмка {doc.Number}: «{doc.SupplierName}» ({doc.SupplierId}), сумма {doc.Total:0.00}, оплата {doc.PayKind}, сразу {doc.Paid:0.00}, в долг {doc.Debt:0.00}.", "PAYMENT");

        var lines = new List<string>();
        var warning = false;
        var problem = false;

        // 2026-12-07: приход, деньги и долг одним запросом на сервере. false — сервер не умеет, идём прежним путём.
        if (doc.Channel == "server" && doc.IsPending && await PostOnServerAsync(doc, supplier, lines, firstTime).ConfigureAwait(true))
        {
            warning = problem = doc.IsPending || doc.MoneyProblem;
        }
        else if (doc.Debt > 0.004 && !doc.DebtDone)
        {
            var debt = await RecordDebtAsync(doc, supplier).ConfigureAwait(true);
            lines.Add(SupplierDebtRecorder.ResultText(debt));
            if (debt.Recorded)
                doc.DebtDone = true;
            else
            {
                warning = true;
                problem = true;
            }
        }
        if (doc.Channel != "server" && doc.Paid > 0.004 && !doc.PaidDone)
        {
            var (ok, text) = await PayNowAsync(doc, supplier).ConfigureAwait(true);
            lines.Add(text);
            doc.MoneyNote = text;
            if (ok)
                doc.PaidDone = true;
            else
            {
                warning = true;
                problem = true;
            }
        }
        doc.MoneyProblem = problem;
        if (!PurchasesStore.TrySaveQuickReceipt(doc, out var finalError))
        {
            // Деньги уже проведены, отметки шагов в журнал не легли: повтор их не задвоит (метка долга, номер изъятия, source_id расхода), но человек должен знать.
            warning = true;
            lines.Add(T($"Деньги проведены, но отметка об этом в журнале закупок не записана ({finalError}). Нажмите «Повторить» — второй долг и второй расход не создадутся.",
                $"Акча өткөрүлдү, бирок бул тууралуу белги сатып алуу журналына жазылган жок ({finalError}). «Кайталоо» баскычын басыңыз — экинчи карыз жана чыгым түзүлбөйт.",
                $"The money was posted, but the mark of it was not written to the purchases journal ({finalError}). Press “Retry” — no second debt or expense will be created.",
                $"Para işlendi, ancak bunun işareti satın alma defterine yazılamadı ({finalError}). «Tekrar dene»ye basın — ikinci borç ve gider oluşmaz.",
                $"Pul o'tkazildi, lekin bu haqda belgi xarid jurnaliga yozilmadi ({finalError}). «Qayta urinish»ni bosing — ikkinchi qarz va xarajat yaratilmaydi."));
        }
        return new QuickReceiptOutcome(doc, string.Join("\n", lines), warning);
    }

    /// <summary>2026-12-07: приход одной суммой на сервере. true — путь сервера (принят, отказ или исход неизвестен: касса сама денег не пишет); false — сервер не умеет, doc.Channel="local".</summary>
    private static async Task<bool> PostOnServerAsync(QuickReceiptDoc doc, PurchaseReceivingService.Supplier supplier, List<string> lines, bool firstTime)
    {
        var fromDrawer = doc.Paid > 0.004 && FromDrawerPayKind(doc) == "drawer";
        var paymentType = doc.Paid <= 0.004 ? "debt" : doc.Debt <= 0.004 ? "cash" : "prepayment";
        var api = App.GetRequiredService<NurMarketApiClient>();
        QuickReceiptServerAnswer? answer = null;
        var adopted = false;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            if (OfflineModeHelper.SellLocally)
                throw new TimeoutException(T("нет связи с сервером", "сервер менен байланыш жок", "no connection to the server", "sunucu bağlantısı yok", "server bilan aloqa yo'q"));
            // Повтор: прошлый запрос мог пройти без ответа — сначала ищем уже принятый приход этого документа.
            if (!firstTime)
            {
                answer = await QuickReceiptApi.FindAsync(api, supplier.Id, doc.Id, cts.Token).ConfigureAwait(true);
                adopted = answer is not null;
            }
            if (answer is null)
            {
                if (fromDrawer && (!PurchasePaymentService.DrawerAvailable || !string.Equals(doc.ShiftId, PosApp.ActiveShiftId ?? "", StringComparison.OrdinalIgnoreCase)))
                {
                    lines.Add(T($"Смена сменилась или закрыта — приход и оплата {MoneyText.Som(doc.Paid)} из ящика не записаны. Оформите «Изъятие» и долг вручную.",
                        $"Смена өзгөрдү же жабылды — кирүү жана кассадан {MoneyText.Som(doc.Paid)} төлөм жазылган жок. «Акча алууну» жана карызды кол менен жасаңыз.",
                        $"The shift changed or is closed — the delivery and the {MoneyText.Som(doc.Paid)} drawer payment were not recorded. Make the “Cash out” and the debt manually.",
                        $"Vardiya değişti veya kapandı — giriş ve kasadan {MoneyText.Som(doc.Paid)} ödeme kaydedilmedi. «Para çıkışı»nı ve borcu elle yapın.",
                        $"Smena almashdi yoki yopilgan — kirim va kassadan {MoneyText.Som(doc.Paid)} to'lov yozilmadi. «Chiqim» va qarzni qo'lda bajaring."));
                    return true;
                }
                answer = await QuickReceiptApi.PostAsync(api, new QuickReceiptServerRequest(supplier.Id, doc.Id, doc.Number, doc.Total, paymentType, doc.Paid, doc.DueDate, doc.At,
                    doc.SupplierDocNumber, doc.Comment, fromDrawer ? PosApp.PosCashboxId : doc.CashboxId, fromDrawer ? doc.ShiftId : null, fromDrawer), cts.Token).ConfigureAwait(true);
                if (answer is null)
                {
                    doc.Channel = "local";
                    return false;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Быстрая приёмка {doc.Number}: сервер не принял приход ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            var unknown = ex is OperationCanceledException || PendingIdempotencyKey.IsOutcomeUnknown(ex);
            lines.Add(doc.MoneyNote = unknown
                ? T("Связь с сервером прервалась — неизвестно, принят ли приход. Нажмите «Повторить» в истории закупок: второй расход и долг не создадутся. Вручную не оформляйте.",
                    "Сервер менен байланыш үзүлдү — кирүү кабыл алынганы белгисиз. Сатып алуулар тарыхында «Кайталоону» басыңыз: экинчи чыгым жана карыз түзүлбөйт. Кол менен жазбаңыз.",
                    "The connection was lost — it is unknown whether the delivery was accepted. Press “Retry” in the purchase history: no second expense or debt will be created. Do not enter it manually.",
                    "Sunucu bağlantısı koptu — girişin kabul edilip edilmediği bilinmiyor. Satın alma geçmişinde «Tekrar dene»ye basın: ikinci gider ve borç oluşmaz. Elle girmeyin.",
                    "Server bilan aloqa uzildi — kirim qabul qilinganmi noma'lum. Xaridlar tarixida «Qayta urinish»ni bosing: ikkinchi xarajat va qarz yaratilmaydi. Qo'lda kiritmang.")
                : T("Приход не записан, деньги не проведены: ", "Кирүү жазылган жок, акча өткөрүлгөн жок: ", "The delivery was not recorded, no money was posted: ",
                    "Giriş kaydedilmedi, para işlenmedi: ", "Kirim yozilmadi, pul o'tkazilmadi: ") + ServerOutageMonitor.FriendlyError(ex, showServerText: true));
            return true;
        }

        doc.ServerReceiptId = answer.ReceiptId;
        doc.DealId = answer.DealId;
        PosLogger.Log($"Быстрая приёмка {doc.Number}: приход {answer.ReceiptId} записан сервером{(adopted ? " (найден после обрыва)" : "")}, расход {answer.CashflowId}, долг {answer.DealId}.", "PAYMENT");
        var noExpense = false;
        if (doc.Paid > 0.004)
        {
            doc.PaidDone = true;
            noExpense = !adopted && answer.CashflowId.Length == 0;
            lines.Add(doc.MoneyNote = noExpense
                ? T($"Приход записан, но сервер не показал расход {MoneyText.Som(doc.Paid)} — проверьте «Деньги» на сайте NurCRM; повторно не проводите.",
                    $"Кирүү жазылды, бирок сервер {MoneyText.Som(doc.Paid)} чыгымды көрсөткөн жок — NurCRM сайтында «Акчаны» текшериңиз; кайра өткөрбөңүз.",
                    $"The delivery is recorded, but the server showed no expense of {MoneyText.Som(doc.Paid)} — check “Money” on the NurCRM website; do not post it again.",
                    $"Giriş kaydedildi, ancak sunucu {MoneyText.Som(doc.Paid)} gideri göstermedi — NurCRM sitesinde «Para»yı kontrol edin; tekrar işlemeyin.",
                    $"Kirim yozildi, lekin server {MoneyText.Som(doc.Paid)} xarajatni ko'rsatmadi — NurCRM saytida «Pul»ni tekshiring; qayta o'tkazmang.")
                : fromDrawer
                    ? T($"Из ящика смены выдано поставщику: {MoneyText.Som(doc.Paid)}.", $"Сменанын кассасынан жеткирүүчүгө берилди: {MoneyText.Som(doc.Paid)}.",
                        $"Paid to the supplier from the shift drawer: {MoneyText.Som(doc.Paid)}.", $"Vardiya kasasından tedarikçiye ödendi: {MoneyText.Som(doc.Paid)}.",
                        $"Smena kassasidan yetkazib beruvchiga berildi: {MoneyText.Som(doc.Paid)}.")
                    : T($"Оплачено поставщику {MoneyText.Som(doc.Paid)} из кассы «{doc.CashboxName}».", $"Жеткирүүчүгө {MoneyText.Som(doc.Paid)} «{doc.CashboxName}» кассасынан төлөндү.",
                        $"Paid {MoneyText.Som(doc.Paid)} to the supplier from the “{doc.CashboxName}” till.", $"Tedarikçiye «{doc.CashboxName}» kasasından {MoneyText.Som(doc.Paid)} ödendi.",
                        $"Yetkazib beruvchiga «{doc.CashboxName}» kassasidan {MoneyText.Som(doc.Paid)} to'landi."));
        }
        if (doc.Debt > 0.004)
        {
            if (answer.DealId.Length == 0 && !adopted)
            {
                // Сервер принял приход, но долг не назвал — прежняя запись долга (она сначала ищет сделку, созданную сервером, второй не создаст).
                var debt = await RecordDebtAsync(doc, supplier, DateTime.Now).ConfigureAwait(true);
                lines.Add(SupplierDebtRecorder.ResultText(debt));
                doc.DebtDone = debt.Recorded;
                doc.DealId = debt.DealId ?? "";
            }
            else
            {
                doc.DebtDone = true;
                lines.Add(SupplierDebtRecorder.ResultText(new SupplierDebtResult(SupplierDebtResultKind.ServerCreated, answer.DealId, doc.Debt, null)));
            }
        }
        doc.MoneyProblem = noExpense || doc.IsPending;
        SupplierApiService.InvalidateSummaries();
        if (fromDrawer)
            PosDataEvents.RaiseSalesChanged(); // остаток ящика на экране — перечитать
        return true;
    }

    private static async Task<SupplierDebtResult> RecordDebtAsync(QuickReceiptDoc doc, PurchaseReceivingService.Supplier supplier, DateTime? receiptAt = null)
    {
        try
        {
            var api = App.GetRequiredService<NurMarketApiClient>();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var days = Math.Clamp(doc.DueDays, 1, 3650);
            var receiptId = doc.ServerReceiptId.Length > 0 ? doc.ServerReceiptId : doc.Id; // 2026-12-07: метка по номеру прихода на сервере, если он есть
            return await SupplierDebtRecorder.RecordAsync(api, new SupplierDebtRequest(supplier.Id, supplier.Name, SupplierDebtRecorder.MarkerForReceipt(receiptId), receiptId, doc.Debt,
                receiptAt ?? doc.At, doc.At.Date.AddDays(days), days, "quick"), cts.Token).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Быстрая приёмка {doc.Number}: долг {doc.Debt:0.00} «{supplier.Name}» не записан ({ex.GetType().Name}: {ex.Message}).", "ERROR");
            return new SupplierDebtResult(SupplierDebtResultKind.Failed, null, doc.Debt, ServerOutageMonitor.UserText(ex));
        }
    }

    /// <summary>Оплаченная часть: из ящика смены (изъятие; номер операции = Id документа, готовая операция второй раз не пишется) или расходом из кассы компании
    /// (source_id = Id документа, перед отправкой и после обрыва — поиск готового расхода).</summary>
    private static async Task<(bool Ok, string Text)> PayNowAsync(QuickReceiptDoc doc, PurchaseReceivingService.Supplier supplier)
    {
        var fromDrawer = FromDrawerPayKind(doc) == "drawer";
        if (!fromDrawer)
            return await PurchasePaymentService.CompanyExpenseAsync(supplier, doc.Id, doc.Paid, doc.CashboxId, doc.CashboxName).ConfigureAwait(true);
        if (ShiftCashOperationsStore.LoadAll().Any(o => string.Equals(o.Id, doc.Id, StringComparison.OrdinalIgnoreCase)))
        {
            PosLogger.Log($"Быстрая приёмка {doc.Number}: изъятие {doc.Id} уже записано — второй раз не пишем.", "PAYMENT");
            return (true, T($"Из ящика смены выдано поставщику: {MoneyText.Som(doc.Paid)} (изъятие в смене).", $"Сменанын кассасынан жеткирүүчүгө берилди: {MoneyText.Som(doc.Paid)} (сменада акча алуу).",
                $"Paid to the supplier from the shift drawer: {MoneyText.Som(doc.Paid)} (cash out in the shift).", $"Vardiya kasasından tedarikçiye ödendi: {MoneyText.Som(doc.Paid)} (vardiyada para çıkışı).",
                $"Smena kassasidan yetkazib beruvchiga berildi: {MoneyText.Som(doc.Paid)} (smenada chiqim)."));
        }
        if (!PurchasePaymentService.DrawerAvailable)
            return (false, T($"Смена не открыта — оплата {MoneyText.Som(doc.Paid)} из ящика не записана. Откройте смену и нажмите «Принять» ещё раз.",
                $"Смена ачык эмес — кассадан {MoneyText.Som(doc.Paid)} төлөм жазылган жок. Сменаны ачып, «Кабыл алуу» баскычын кайра басыңыз.",
                $"The shift isn't open — the {MoneyText.Som(doc.Paid)} payment from the drawer wasn't recorded. Open the shift and press “Accept” again.",
                $"Vardiya açık değil — kasadan {MoneyText.Som(doc.Paid)} ödeme kaydedilmedi. Vardiyayı açıp «Kabul et»e tekrar basın.",
                $"Smena ochiq emas — kassadan {MoneyText.Som(doc.Paid)} to'lov yozilmadi. Smenani ochib, «Qabul qilish»ni qayta bosing."));
        // Смена документа известна (ShiftId) — изъятие только в неё: сменилась — не пишем автоматически, а просим оформить вручную (так же, как у фонового прихода).
        var bg = doc.ShiftId.Length > 0 ? new PurchaseFinishContext(doc.Id, doc.ShiftId) : null;
        return PurchasePaymentService.DrawerWithdrawal(supplier, doc.Id, doc.Paid, bg);
    }
}
