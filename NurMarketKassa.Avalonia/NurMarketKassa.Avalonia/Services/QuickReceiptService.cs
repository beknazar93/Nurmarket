using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-06 (ТЗ «склад лучше UMAG», волна 3): «Быстрая приёмка» — проведение прихода одной суммой. Новых денежных путей нет: долг — тот же SupplierDebtRecorder
// (сделка-долг, метка receipt:<Id документа>, защита от двойного долга), оплаченная часть — те же шаги, что у приёмки с товарами (PurchasePaymentService.DrawerWithdrawal /
// CompanyExpenseAsync). Повтор после обрыва не задвоит деньги: Id документа — единый ключ (метка долга, номер изъятия, source_id расхода + поиск готовой операции),
// выполненные шаги отмечены в документе (DebtDone / PaidDone). Остатки не меняются, на сервер как приход документ не уходит (нужен ответ Умара, п. 5 ТЗ).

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

        if (doc.Debt > 0.004 && !doc.DebtDone)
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
        if (doc.Paid > 0.004 && !doc.PaidDone)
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

    private static async Task<SupplierDebtResult> RecordDebtAsync(QuickReceiptDoc doc, PurchaseReceivingService.Supplier supplier)
    {
        try
        {
            var api = App.GetRequiredService<NurMarketApiClient>();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var days = Math.Clamp(doc.DueDays, 1, 3650);
            return await SupplierDebtRecorder.RecordAsync(api, new SupplierDebtRequest(supplier.Id, supplier.Name, SupplierDebtRecorder.MarkerForReceipt(doc.Id), doc.Id, doc.Debt,
                doc.At, doc.At.Date.AddDays(days), days, "quick"), cts.Token).ConfigureAwait(true);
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
