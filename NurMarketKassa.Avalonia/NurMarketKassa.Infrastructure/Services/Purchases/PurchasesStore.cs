using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services;

// 2026-10-22 (закупки как в вебе, docs/«Закупки в вебе NurCRM — исследование 2026-10-22.md»): у сервера NurCRM нет «заказа поставщику» и
// способа оплаты в приходе (suppliers/receipts/ отдаёт только товары и сумму). Чтобы в «Закупках» были понятные статусы — заказ отправлен /
// принят частично / принят, оплачено / в долг / частично — касса и программа владельца на этом ПК ведут свой небольшой журнал. Сам приход,
// склад и долг — на сервере, как раньше; журнал только подписывает их. Потеря журнала денег не трогает (статусы станут «—»).

/// <summary>Строка заказа поставщику: товар, сколько заказали и почём, сколько уже принято приходами.</summary>
public sealed class PurchaseOrderLine
{
    public string ProductId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public string Unit { get; set; } = "";
    public double Qty { get; set; }
    public double Price { get; set; }
    public double ReceivedQty { get; set; }

    public double Left => Math.Max(0, Math.Round(Qty - ReceivedQty, 3));
}

/// <summary>Заказ поставщику (из «Рекомендуемого заказа» или вручную). Status — draft / sent / cancelled; «принят частично» и «принят»
/// считаются по строкам (ReceivedQty), см. <see cref="State"/>.</summary>
public sealed class PurchaseOrder
{
    public string Id { get; set; } = "";
    public string CompanyId { get; set; } = "";
    public string Number { get; set; } = "";
    public string SupplierId { get; set; } = "";
    public string SupplierName { get; set; } = "";
    public string SupplierPhone { get; set; } = "";
    public string Status { get; set; } = "draft";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public string Author { get; set; } = "";
    public string Note { get; set; } = "";
    public List<PurchaseOrderLine> Lines { get; set; } = new();
    public List<string> ReceiptIds { get; set; } = new();

    // 2026-10-28 (дробные цены): сумма заказа = сумма строк, каждая округлена до копеек по итогу (AwayFromZero)
    public double Total => Math.Round(Lines.Sum(l => NurMarketKassa.Services.ReceivingPricing.LineTotal(l.Qty, l.Price)), 2, MidpointRounding.AwayFromZero);

    /// <summary>draft, sent, partial, received, cancelled.</summary>
    public string State
    {
        get
        {
            if (Status == "cancelled")
                return "cancelled";
            var withQty = Lines.Where(l => l.Qty > 0).ToList();
            if (withQty.Count > 0 && withQty.All(l => l.ReceivedQty + 0.0005 >= l.Qty))
                return "received";
            if (Lines.Any(l => l.ReceivedQty > 0.0005))
                return "partial";
            return Status == "sent" ? "sent" : "draft";
        }
    }

    public bool IsOpen => State is "draft" or "sent" or "partial";
}

/// <summary>Подпись прихода, проведённого «Закупками» на этом ПК: как оплачен (cash — из кассы расходов, drawer — из ящика смены,
/// partial — часть сразу, остальное в долг, debt — в долг), сколько оплачено, сколько в долг и до какого числа, по какому заказу.</summary>
public sealed class PurchaseReceiptNote
{
    public string ReceiptId { get; set; } = "";
    public string CompanyId { get; set; } = "";
    public string SupplierId { get; set; } = "";
    public string SupplierName { get; set; } = "";
    public string PayKind { get; set; } = "";
    public double Total { get; set; }
    public double Paid { get; set; }
    public double Debt { get; set; }
    public DateTime? DueDate { get; set; }
    public string? OrderId { get; set; }
    /// <summary>Куда ушли деньги по ответу сервера (касса, смена) или что пошло не так — для подсказки в строке.</summary>
    public string MoneyNote { get; set; } = "";
    public bool MoneyProblem { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class PurchasesData
{
    public List<PurchaseOrder> Orders { get; set; } = new();
    public List<PurchaseReceiptNote> Receipts { get; set; } = new();
    /// <summary>2026-12-06 (ТЗ «склад лучше UMAG», волна 3): документы «Быстрой приёмки» (приход одной суммой, без строк) — только на этом ПК; деньги и долг по ним видны везде.</summary>
    public List<QuickReceiptDoc> QuickReceipts { get; set; } = new();
    /// <summary>2026-12-06 (ТЗ «склад лучше UMAG», волна 5): приходы «на реализацию» (консигнация) — начисления долга за проданное и возвраты непроданного; только на этом ПК, приход и долг — на сервере.</summary>
    public List<ConsignmentDoc> Consignments { get; set; } = new();
    /// <summary>Настройки «Рекомендуемого заказа» (период анализа, запас до закупки, страховой запас) — общие для ПК.</summary>
    // 2026-10-24 (аудит, круг 8, С-10): у нового пользователя период 30 дней (как «Пополнение»); сохранённые настройки не меняются.
    public int PeriodDays { get; set; } = 30;
    public int CoverDays { get; set; } = 14;
    public int SafetyDays { get; set; } = 3;
}

/// <summary>2026-10-22 (закупки как в вебе): журнал «Закупок» на этом ПК — %APPDATA%\NurMarketKassa\purchases\purchases.json, один для кассы и
/// программы владельца (как журнал долгов поставщикам). Строки — с компанией. Запись атомарная (временный файл + замена); файл не читается —
/// переименовывается в purchases.bad-&lt;время&gt;.json и журнал начинается заново (денег в нём нет).</summary>
public static class PurchasesStore
{
    /// <summary>Только для стенда проверки: другая папка (не %APPDATA%) и запрет записи.</summary>
    public static string? DataDirOverride { get; set; }
    public static bool ReadOnly { get; set; }

    private static string DataDir => DataDirOverride
        ?? Path.Combine(NurMarketKassa.Services.AppPaths.KassaRoaming, "purchases");

    /// <summary>2026-10-30: папка журнала закупок — рядом лежат индекс нумерации документов и журнал наценок приходов.</summary>
    public static string StorageDir => DataDir;

    private static string FilePath => Path.Combine(DataDir, "purchases.json");
    private static readonly object Sync = new();
    private const int KeepReceipts = 2000;
    private const int KeepClosedOrders = 300;

    public static event Action? Changed;

    public static string CurrentCompany => CompanyInfoService.LastCompany?.Id ?? "";

    private static bool Mine(string company) => company.Length == 0 || CurrentCompany.Length == 0
        || string.Equals(company, CurrentCompany, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ чтение

    public static PurchasesData Load()
    {
        lock (Sync)
            return Read();
    }

    public static List<PurchaseOrder> Orders() => Load().Orders.Where(o => Mine(o.CompanyId)).OrderByDescending(o => o.UpdatedAt).ToList();

    public static PurchaseOrder? Order(string id) => Load().Orders.FirstOrDefault(o => o.Id == id && Mine(o.CompanyId));

    public static Dictionary<string, PurchaseReceiptNote> ReceiptNotes() =>
        Load().Receipts.Where(r => Mine(r.CompanyId) && r.ReceiptId.Length > 0)
            .GroupBy(r => r.ReceiptId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreatedAt).First(), StringComparer.OrdinalIgnoreCase);

    /// <summary>2026-12-06: документы быстрой приёмки этой компании, новые сверху.</summary>
    public static List<QuickReceiptDoc> QuickReceipts() => Load().QuickReceipts.Where(q => Mine(q.CompanyId)).OrderByDescending(q => q.At).ThenByDescending(q => q.CreatedAt).ToList();

    /// <summary>2026-12-06 (волна 5): приходы на реализации этой компании, новые сверху.</summary>
    public static List<ConsignmentDoc> Consignments() => Load().Consignments.Where(c => Mine(c.CompanyId)).OrderByDescending(c => c.ReceivedAt ?? c.CreatedAt).ToList();

    // ------------------------------------------------------------------ запись

    /// <summary>2026-12-06 (волна 5): записать приход на реализации (тот же Id — обновляется, а не дублируется) и ПРОВЕРИТЬ запись: деньги по начислению и возврату проводятся только после true.
    /// Журнал читается строго (как у быстрой приёмки): не прочитался — не перезаписываем, false; после записи файл читается заново, документ должен лежать с теми же шагами денег.</summary>
    /// <summary>2026-12-06 (ревью денег, п. 5): запись идёт под межпроцессным замком (касса и программа владельца на одном ПК пишут один файл) и СЛИВАЕТСЯ с тем, что уже лежит в журнале по этому Id:
    /// чужое начисление или возврат (другая программа дописала после того, как этот документ был прочитан) не теряется, а то же начисление/возврат с другой суммой или ключом — конфликт, false
    /// (деньги не проводятся). <paramref name="dropReturnKey"/> / <paramref name="dropChargeN"/> — операция, которую вызывающий убрал намеренно (отказ сервера): из журнала она тоже уходит.</summary>
    /// <param name="adoptChargeNs">2026-12-06 (второе ревью, п. 1): номера начислений, которые «Сверить с сервером» принимает с суммой сервера — для них расхождение суммы с журналом не конфликт, берётся наша (сверенная) запись.</param>
    public static bool TrySaveConsignment(ConsignmentDoc doc, out string error, string? dropReturnKey = null, int? dropChargeN = null, IReadOnlyCollection<int>? adoptChargeNs = null)
    {
        error = "";
        bool ok;
        // 2026-12-06 (второе ревью, п. 9): ожидание замка между программами (до 10 с) — ДО lock(Sync): чтения журнала из окон (Load) не висят, пока другая программа пишет.
        using (var gate = AcquireGate(out error))
        {
            if (gate is null)
            {
                PosLogger.Log($"Закупки: консигнация {doc.Number} не записана — {error}.", "ERROR");
                return false;
            }
            ok = SaveConsignmentLocked(doc, out error, dropReturnKey, dropChargeN, adoptChargeNs);
        }
        if (ok)
            RaiseChanged();
        return ok;
    }

    private static void RaiseChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Закупки: обработчик изменения журнала упал ({ex.Message}).", "WARNING");
        }
    }

    private static bool SaveConsignmentLocked(ConsignmentDoc doc, out string error, string? dropReturnKey, int? dropChargeN, IReadOnlyCollection<int>? adoptChargeNs)
    {
        error = "";
        lock (Sync)
        {
            if (!TryReadStrict(out var data, out error))
            {
                PosLogger.Log($"Закупки: консигнация {doc.Number} не записана — журнал не прочитан ({error}); журнал не тронут.", "ERROR");
                return false;
            }
            doc.CompanyId = CurrentCompany;
            if (doc.CreatedAt == default)
                doc.CreatedAt = DateTime.Now;
            bool Same(ConsignmentDoc c) => string.Equals(c.Id, doc.Id, StringComparison.OrdinalIgnoreCase) && (c.CompanyId.Length == 0 || doc.CompanyId.Length == 0 || string.Equals(c.CompanyId, doc.CompanyId, StringComparison.OrdinalIgnoreCase));
            if (data.Consignments.FirstOrDefault(Same) is { } existing && !MergeConsignment(existing, doc, dropReturnKey, dropChargeN, adoptChargeNs, out error))
            {
                PosLogger.Log($"Закупки: консигнация {doc.Number} не записана — {error}; журнал не тронут.", "ERROR");
                return false;
            }
            data.Consignments.RemoveAll(Same);
            data.Consignments.Add(doc);
            try
            {
                WriteStrict(data);
                if (!ReadOnly)
                {
                    if (!TryReadStrict(out var check, out error))
                        return false;
                    var saved = check.Consignments.FirstOrDefault(c => string.Equals(c.Id, doc.Id, StringComparison.OrdinalIgnoreCase));
                    if (saved is null || saved.Signature() != doc.Signature())
                    {
                        error = "документ не найден в журнале после записи";
                        PosLogger.Log($"Закупки: консигнация {doc.Number} — проверка после записи не прошла.", "ERROR");
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                PosLogger.Log($"Закупки: консигнация {doc.Number} не записана ({ex.Message}).", "ERROR");
                return false;
            }
        }
        return true;
    }

    /// <summary>2026-12-06 (волна 3): записать документ быстрой приёмки (новый — с номером БП-ГГГГ-NNNNNN; тот же Id — обновляется, а не дублируется).
    /// Ошибку записи не показывает (пишет в журнал программы) — для проведения денег есть <see cref="TrySaveQuickReceipt"/>.</summary>
    public static QuickReceiptDoc SaveQuickReceipt(QuickReceiptDoc doc)
    {
        TrySaveQuickReceipt(doc, out _);
        return doc;
    }

    /// <summary>2026-12-06 (ревью денег, п. 1): записать документ быстрой приёмки и ПРОВЕРИТЬ запись — деньги проводятся только после true. Журнал сначала читается строго:
    /// не прочитался (файл занят, нет доступа) — журнал НЕ перезаписывается (иначе пропали бы заказы, подписи приходов, а номер БП снова стал бы 000001), возвращается false;
    /// после записи файл читается заново, и документ в нём должен быть с теми же отметками шагов. <paramref name="error"/> — причина для журнала программы (экрану нужен
    /// понятный текст — его даёт вызывающий).</summary>
    public static bool TrySaveQuickReceipt(QuickReceiptDoc doc, out string error)
    {
        error = "";
        bool ok;
        using (var gate = AcquireGate(out error)) // 2026-12-06 (второе ревью, п. 9): замок до lock(Sync)
        {
            if (gate is null)
            {
                PosLogger.Log($"Закупки: документ {doc.Number} не записан — {error}.", "ERROR");
                return false;
            }
            ok = SaveQuickReceiptLocked(doc, out error);
        }
        if (ok)
            RaiseChanged();
        return ok;
    }

    private static bool SaveQuickReceiptLocked(QuickReceiptDoc doc, out string error)
    {
        error = "";
        lock (Sync)
        {
            if (!TryReadStrict(out var data, out error))
            {
                PosLogger.Log($"Закупки: документ {doc.Number} не записан — журнал не прочитан ({error}); журнал не тронут.", "ERROR");
                return false;
            }
            doc.CompanyId = CurrentCompany;
            if (doc.CreatedAt == default)
                doc.CreatedAt = DateTime.Now;
            if (data.QuickReceipts.FirstOrDefault(q => q.Id == doc.Id) is { } old && doc.Number.Length == 0)
                doc.Number = old.Number;
            if (doc.Number.Length == 0)
                doc.Number = QuickReceiptPlan.NumberText(doc.At.Year, QuickReceiptPlan.NextSeq(data.QuickReceipts.Select(q => q.Number), doc.At.Year));
            data.QuickReceipts.RemoveAll(q => q.Id == doc.Id);
            data.QuickReceipts.Add(doc);
            try
            {
                WriteStrict(data);
                if (!ReadOnly)
                {
                    // Проверка перечитыванием: документ на диске, с теми же шагами денег.
                    if (!TryReadStrict(out var check, out error))
                        return false;
                    var saved = check.QuickReceipts.FirstOrDefault(q => q.Id == doc.Id);
                    if (saved is null || saved.DebtDone != doc.DebtDone || saved.PaidDone != doc.PaidDone || Math.Abs(saved.Total - doc.Total) > 0.004)
                    {
                        error = "документ не найден в журнале после записи";
                        PosLogger.Log($"Закупки: документ {doc.Number} — проверка после записи не прошла.", "ERROR");
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                PosLogger.Log($"Закупки: документ {doc.Number} не записан ({ex.Message}).", "ERROR");
                return false;
            }
        }
        return true;
    }

    /// <summary>Сохранить заказ (новый — с номером З-ГГММДД-N и id).</summary>
    public static PurchaseOrder SaveOrder(PurchaseOrder order)
    {
        Change(data =>
        {
            var now = DateTime.Now;
            if (order.Id.Length == 0)
            {
                order.Id = Guid.NewGuid().ToString("N");
                order.CompanyId = CurrentCompany;
                order.CreatedAt = now;
                // 2026-10-30: «ЗП-2026-000123» — единая нумерация закупок (тип-год-порядок, DocumentNumbering); прежние «ЗП-2210-1» у старых заказов остаются.
                order.Number = DocumentNumbering.Store.NextOrderNumber();
            }
            order.UpdatedAt = now;
            data.Orders.RemoveAll(o => o.Id == order.Id);
            data.Orders.Add(order);
        });
        return order;
    }

    public static void SetOrderStatus(string orderId, string status)
    {
        Change(data =>
        {
            if (data.Orders.FirstOrDefault(o => o.Id == orderId) is not { } o)
                return;
            o.Status = status;
            if (status == "sent")
                o.SentAt ??= DateTime.Now;
            o.UpdatedAt = DateTime.Now;
        });
    }

    public static void DeleteOrder(string orderId) => Change(data => data.Orders.RemoveAll(o => o.Id == orderId));

    /// <summary>Приход проведён: подпись прихода и, если он по заказу, — принятое количество в строки заказа.</summary>
    public static void AddReceipt(PurchaseReceiptNote note, IReadOnlyDictionary<string, double>? receivedByProduct)
    {
        Change(data =>
        {
            note.CompanyId = CurrentCompany;
            if (note.CreatedAt == default)
                note.CreatedAt = DateTime.Now;
            data.Receipts.RemoveAll(r => r.ReceiptId.Length > 0 && string.Equals(r.ReceiptId, note.ReceiptId, StringComparison.OrdinalIgnoreCase));
            data.Receipts.Add(note);
            if (note.OrderId is { Length: > 0 } orderId && data.Orders.FirstOrDefault(o => o.Id == orderId) is { } order && receivedByProduct is not null)
            {
                foreach (var line in order.Lines)
                    if (receivedByProduct.TryGetValue(line.ProductId, out var qty))
                        line.ReceivedQty = Math.Round(line.ReceivedQty + qty, 3);
                if (note.ReceiptId.Length > 0 && !order.ReceiptIds.Contains(note.ReceiptId))
                    order.ReceiptIds.Add(note.ReceiptId);
                if (order.Status == "draft")
                    order.Status = "sent";
                order.UpdatedAt = DateTime.Now;
            }
        });
    }

    public static void SaveSettings(int periodDays, int coverDays, int safetyDays) => Change(data =>
    {
        data.PeriodDays = periodDays;
        data.CoverDays = coverDays;
        data.SafetyDays = safetyDays;
    });

    private static void Change(Action<PurchasesData> change)
    {
        using (var gate = AcquireGate(out var gateError)) // 2026-12-06 (второе ревью, п. 9): замок до lock(Sync)
        {
            if (gate is null)
            {
                PosLogger.Log($"Закупки: изменение не записано — {gateError}.", "ERROR");
                return;
            }
            lock (Sync)
            {
                var data = ReadCore(out var readFailed);
                if (readFailed)
                {
                    // 2026-12-06 (ревью денег, п. 1): журнал не прочитался (файл занят) — не перезаписываем его пустым поверх заказов и подписей.
                    PosLogger.Log("Закупки: изменение не записано — журнал не прочитался, файл не тронут.", "ERROR");
                    return;
                }
                change(data);
                Write(data);
            }
        }
        RaiseChanged();
    }

    /// <summary>Слияние документа консигнации с тем, что уже лежит в журнале. Начисления и возвраты сливаются по номеру: чужие (которых нет в <paramref name="doc"/>) добавляются,
    /// «законченное» из журнала переносится в наш документ. Тот же номер с другой суммой (начисление) или другим ключом (возврат) — конфликт: две программы создали разные операции под одним номером.</summary>
    private static bool MergeConsignment(ConsignmentDoc existing, ConsignmentDoc doc, string? dropReturnKey, int? dropChargeN, IReadOnlyCollection<int>? adoptChargeNs, out string error)
    {
        error = "";
        foreach (var ec in existing.Charges.ToList())
        {
            if (dropChargeN is { } dropN && ec.N == dropN)
                continue;
            var mine = doc.Charges.FirstOrDefault(c => c.N == ec.N);
            if (mine is null)
            {
                doc.Charges.Add(ec);
                continue;
            }
            if (adoptChargeNs is not null && adoptChargeNs.Contains(ec.N))
                continue; // сверка с сервером: берётся наша запись с суммой сервера
            if (Math.Abs(mine.Amount - ec.Amount) >= 0.01 || (mine.Marker.Length > 0 && ec.Marker.Length > 0 && !string.Equals(mine.Marker, ec.Marker, StringComparison.Ordinal)))
            {
                error = $"начисление {ec.N} уже есть в журнале на другую сумму ({ec.Amount:0.00} вместо {mine.Amount:0.00}) — его создала другая программа";
                return false;
            }
            if (ec.Done && !mine.Done)
            {
                mine.Done = true;
                mine.DealId = ec.DealId;
                mine.Error = "";
            }
        }
        foreach (var er in existing.Returns.ToList())
        {
            if (dropReturnKey is { } dropKey && string.Equals(er.Key, dropKey, StringComparison.Ordinal))
                continue;
            var mine = doc.Returns.FirstOrDefault(r => r.N == er.N);
            if (mine is null)
            {
                doc.Returns.Add(er);
                continue;
            }
            if (!string.Equals(mine.Key, er.Key, StringComparison.Ordinal))
            {
                error = $"возврат {er.N} уже есть в журнале с другим ключом — его создала другая программа";
                return false;
            }
            if (er.Done && !mine.Done)
            {
                mine.Done = true;
                mine.ReturnId = er.ReturnId;
                mine.Error = "";
            }
        }
        doc.Charges = doc.Charges.OrderBy(c => c.N).ToList();
        doc.Returns = doc.Returns.OrderBy(r => r.N).ToList();
        return true;
    }

    // 2026-12-06 (ревью денег, п. 5): межпроцессный замок журнала — именованный Mutex (касса и программа владельца на одном ПК пишут один purchases.json; lock внутри процесса их не разделял,
    // и побеждала последняя запись). Не получили за GateWait — запись не делается (деньги не проводятся), а не идёт «без замка».
    private sealed class FileGate(Mutex? mutex) : IDisposable
    {
        public void Dispose()
        {
            if (mutex is null)
                return;
            try { mutex.ReleaseMutex(); } catch (Exception) { /* не владеем — ничего не делаем */ }
            mutex.Dispose();
        }
    }

    /// <summary>Сколько ждать замок журнала (стенд проверки ставит меньше).</summary>
    public static TimeSpan GateWait { get; set; } = TimeSpan.FromSeconds(10);

    private static bool _gateFallbackLogged;

    private static string GateName => AtomicFile.CrossProcessGateName(FilePath) + "-purchases";

    private static FileGate? AcquireGate(out string error)
    {
        error = "";
        if (ReadOnly)
            return new FileGate(null);
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(false, GateName);
            try
            {
                if (mutex.WaitOne(GateWait))
                    return new FileGate(mutex);
            }
            catch (AbandonedMutexException)
            {
                return new FileGate(mutex); // прошлый владелец упал — замок теперь наш
            }
            mutex.Dispose();
            error = "журнал закупок занят другой программой (замок не освободился)";
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Именованные замки недоступны (ограничения системы) — остаётся замок внутри процесса.
            try { mutex?.Dispose(); } catch (Exception) { /* уже освобождён */ }
            // 2026-12-06 (второе ревью, п. 9): откат без межпроцессного замка не тихий — касса и программа владельца на этом ПК могут перезаписать друг друга; пишем в журнал (один раз за запуск).
            if (!_gateFallbackLogged)
            {
                _gateFallbackLogged = true;
                PosLogger.Log($"Закупки: межпроцессный замок журнала недоступен ({ex.GetType().Name}: {ex.Message}) — запись идёт только с замком внутри программы; касса и программа владельца одновременно могут перезаписать друг друга.", "WARNING");
            }
            return new FileGate(null);
        }
    }

    /// <summary>Только для проверок: удерживать замок журнала с другого потока, пока не вызван Dispose.</summary>
    public static IDisposable HoldGateForTests()
    {
        var held = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            using var gate = AcquireGate(out _);
            held.Set();
            release.Wait();
        }) { IsBackground = true };
        thread.Start();
        held.Wait();
        return new HeldGate(release, thread);
    }

    private sealed class HeldGate(ManualResetEventSlim release, Thread thread) : IDisposable
    {
        public void Dispose()
        {
            release.Set();
            thread.Join();
        }
    }

    // ------------------------------------------------------------------ файл

    private static PurchasesData? _memory;

    /// <summary>2026-12-06 (ревью денег, п. 1): чтение без «молчаливого пустого журнала». Нет файла — это честно пустой журнал (true); файл есть, но не прочитался или
    /// повреждён — false (файл не трогаем и не переименовываем: исправит обычное чтение при открытии «Закупок», потом можно повторить).</summary>
    private static bool TryReadStrict(out PurchasesData data, out string error)
    {
        error = "";
        if (ReadOnly)
        {
            data = _memory ??= new PurchasesData();
            return true;
        }
        data = new PurchasesData();
        try
        {
            if (!File.Exists(FilePath))
                return true;
            string text;
            using (var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(fs))
                text = reader.ReadToEnd();
            data = JsonSerializer.Deserialize<PurchasesData>(text) ?? new PurchasesData();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            data = new PurchasesData();
            return false;
        }
    }

    private static PurchasesData Read() => ReadCore(out _);

    private static PurchasesData ReadCore(out bool readFailed)
    {
        readFailed = false;
        if (ReadOnly)
            return _memory ??= new PurchasesData();
        try
        {
            if (!File.Exists(FilePath))
                return new PurchasesData();
            string text;
            using (var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(fs))
                text = reader.ReadToEnd();
            return JsonSerializer.Deserialize<PurchasesData>(text) ?? new PurchasesData();
        }
        catch (JsonException ex)
        {
            var bad = Path.Combine(DataDir, $"purchases.bad-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            try
            {
                File.Move(FilePath, bad);
            }
            catch
            {
                // не переименовать — просто начнём заново поверх
            }
            // 2026-12-06 (ревью денег, п. 5): в журнале теперь есть начисления и возвраты консигнации — сначала пробуем целую копию прошлой записи (.bak), и только потом «начат новый».
            try
            {
                if (File.Exists(FilePath + ".bak") && JsonSerializer.Deserialize<PurchasesData>(File.ReadAllText(FilePath + ".bak")) is { } restored)
                {
                    PosLogger.Log($"Закупки: журнал повреждён ({ex.Message}) — сохранён как {bad}, данные восстановлены из копии .bak.", "WARNING");
                    try { File.Copy(FilePath + ".bak", FilePath, overwrite: true); } catch (Exception) { /* копия останется в памяти до следующей записи */ }
                    return restored;
                }
            }
            catch (Exception)
            {
                // копия тоже не читается — как раньше
            }
            PosLogger.Log($"Закупки: журнал повреждён ({ex.Message}) — сохранён как {bad}, начат новый (заказы и подписи приходов пропали; начисления консигнации восстановит чтение с сервера).", "WARNING");
            return new PurchasesData();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Закупки: журнал не прочитан ({ex.Message}).", "WARNING");
            readFailed = true;
            return new PurchasesData();
        }
    }

    private static void Write(PurchasesData data)
    {
        try
        {
            WriteStrict(data);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Закупки: журнал не записан ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>Запись с пробросом ошибки (2026-12-06: нужна проведению денег — «записано» должно быть правдой).</summary>
    private static void WriteStrict(PurchasesData data)
    {
        // Подписи приходов — последние KeepReceipts; закрытые заказы — последние KeepClosedOrders; открытые — все.
        data.Receipts = data.Receipts.OrderByDescending(r => r.CreatedAt).Take(KeepReceipts).OrderBy(r => r.CreatedAt).ToList();
        data.QuickReceipts = data.QuickReceipts.OrderByDescending(q => q.CreatedAt).Take(KeepReceipts).OrderBy(q => q.CreatedAt).ToList();
        data.Orders = data.Orders.Where(o => o.IsOpen)
            .Concat(data.Orders.Where(o => !o.IsOpen).OrderByDescending(o => o.UpdatedAt).Take(KeepClosedOrders))
            .OrderBy(o => o.CreatedAt).ToList();
        if (ReadOnly)
        {
            _memory = data;
            return;
        }
        Directory.CreateDirectory(DataDir);
        AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(data)); // 2026-11-01 (Н2-01/Н-07): сброс на диск + копия .bak
    }
}
