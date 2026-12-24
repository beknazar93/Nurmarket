using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-10-20 (живой аудит кассы, К1/К6): строка чека, как она была в продаже до возвратов.</summary>
public sealed class SaleLedgerLine
{
    /// <summary>id строки продажи на сервере (sale_item_id); у снимка из окна оплаты — пусто.</summary>
    public string? LineId { get; set; }
    public string Name { get; set; } = "";
    public double Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    /// <summary>Сумма строки после скидки на позицию, но до скидки на весь чек.</summary>
    public decimal Total { get; set; }
}

/// <summary>2026-12-22 (аудит Д-1): строка продажи товара «поштучно из упаковки», как её пробила касса. В GET pos/sales/{id}/ у строки нет sale_package / sale_package_id
/// (ответ бэкенда #0012a), поэтому окно возврата узнаёт по этой записи, штуки строка или целые пачки (возврат 3 шт из пачки 12 = +0,25 пачки, а не +3).</summary>
public sealed class SaleLedgerPackLine
{
    public string ProductId { get; set; } = "";
    /// <summary>true — штуки из упаковки (sale_package_id или метка piece_sale); false — целые пачки того же товара.</summary>
    public bool Piece { get; set; }
    /// <summary>id упаковки штук (может быть пустым у штук без id).</summary>
    public string? PackageId { get; set; }
    /// <summary>Штук в упаковке на момент продажи (0 — неизвестно).</summary>
    public double PerPack { get; set; }
    /// <summary>Цена за единицу строки (штуки или пачки).</summary>
    public decimal UnitPrice { get; set; }
    public double Quantity { get; set; }
}

/// <summary>2026-10-20: один возврат по чеку, как его посчитала касса (сколько стоили возвращённые товары с долей
/// скидки на чек и чем их вернули покупателю).</summary>
public sealed class SaleLedgerRefund
{
    public DateTimeOffset At { get; set; }
    /// <summary>Стоимость возвращённого (с долей скидки на чек) — никогда не больше остатка оплаченного.</summary>
    public decimal Amount { get; set; }
    public decimal Cash { get; set; }
    public decimal NonCash { get; set; }
    /// <summary>На сколько уменьшен долг клиента (продажа «в долг»).</summary>
    public decimal DebtReduced { get; set; }
    /// <summary>Сумма документа возврата сервера (если её прочитали) — для сверки.</summary>
    public decimal? ServerAmount { get; set; }
    /// <summary>id документа возврата сервера — следующий возврат не примет его за свой.</summary>
    public string? ServerDocId { get; set; }
    /// <summary>2026-11-13 (проверка денег, риск «обмен»): откуда запись. <see cref="SourceReturn"/> — обычный возврат от клиента (документ в списке возвратов сервера, сумма = <see cref="ServerAmount"/>),
    /// <see cref="SourceExchange"/> — возврат-часть обмена товара (сумма и деньги там считаются иначе: в ящик уходит только сдача). Сверка с сервером (CustomerReturnReconciler) трогает только
    /// «return»; пусто — запись старше этой пометки, её происхождение неизвестно, сверка её не трогает.</summary>
    public string? Source { get; set; }
    public const string SourceReturn = "return";
    public const string SourceExchange = "exchange";
    public bool Whole { get; set; }
    public List<SaleLedgerLine> Lines { get; set; } = new();
}

/// <summary>2026-11-12 (аудит К-1): итог изменения записи возврата в журнале — копии записи до и после (After = null: запись убрана).</summary>
public sealed record LedgerRefundChange(string SaleId, SaleLedgerRefund Before, SaleLedgerRefund? After);

/// <summary>2026-10-20, владелец (долг Д5): платёж графика долга — дата и сумма.</summary>
public sealed class SaleLedgerDuePayment
{
    public DateTime Date { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>2026-10-20: продажа, как её заплатили, и все возвраты по ней с этой кассы.</summary>
public sealed class SaleLedgerEntry
{
    public string SaleId { get; set; } = "";
    public string? Number { get; set; }
    public DateTimeOffset RecordedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? SoldAt { get; set; }
    /// <summary>cash / transfer / mixed / debt (как в окне оплаты или payment_method сервера).</summary>
    public string Method { get; set; } = "";
    /// <summary>Итог продажи (к оплате, со всеми скидками) — потолок суммы всех возвратов.</summary>
    public decimal Total { get; set; }
    /// <summary>Сумма строк до скидки на весь чек (0 — неизвестна): доля скидки = Total / LinesTotal.</summary>
    public decimal LinesTotal { get; set; }
    /// <summary>Сколько денег заплачено при продаже наличными и безналом (у долга — предоплата).</summary>
    public decimal PaidCash { get; set; }
    public decimal PaidNonCash { get; set; }
    /// <summary>Получено от покупателя и сдача (наличные) — для «Истории чеков» после возврата.</summary>
    public decimal? Received { get; set; }
    public decimal? Change { get; set; }
    /// <summary>Снимок строк продажи до первого возврата (из окна возврата; у снимка из оплаты — пусто).</summary>
    public List<SaleLedgerLine> Lines { get; set; } = new();
    public List<SaleLedgerRefund> Refunds { get; set; } = new();
    /// <summary>2026-12-22 (аудит Д-1): строки товаров «поштучно из упаковки» из чека этой кассы (штуки и целые пачки) — поле JSON файла, у старых записей пусто.</summary>
    public List<SaleLedgerPackLine> PackLines { get; set; } = new();

    /// <summary>2026-10-20, владелец (долг Д5): срок возврата долга и график рассрочки — для копии чека и «Истории чеков»
    /// (у сервера в продаже этих полей нет). Клиент долга — имя и телефон, как их выбрали в окне оплаты.</summary>
    public DateTime? DebtDueDate { get; set; }
    public List<SaleLedgerDuePayment> DebtSchedule { get; set; } = new();
    public string? ClientName { get; set; }
    public string? ClientPhone { get; set; }

    /// <summary>2026-10-30 (приёмка 1.17.65): смена, в которой проведена продажа, — Z-отчёт без связи строится из этого журнала. Поле лежит в JSON файла;
    /// у старых записей пусто (тогда продажа относится к смене по времени).</summary>
    public string? ShiftId { get; set; }

    /// <summary>2026-10-30 (приёмка 1.17.66, «Важно» 6): продажа проведена ЭТОЙ кассой (запись сделана при оплате или при досылке её очереди — RememberPayment). Запись, созданная окном
    /// возврата по чужому чеку (соседняя касса, сайт — RememberFromSale), в выручку Z-отчёта этой кассы не входит, даже если продана сегодня после открытия смены.</summary>
    public bool Own { get; set; }

    /// <summary>2026-11-13 (проверка денег 1.17.86, «возврат из программы владельца не виден журналу кассы»): когда касса последний раз сверила возвраты этого чека со списком возвратов
    /// сервера; null — не сверяла. Для возврата без связи: возвраты, сделанные в программе владельца, на сайте или другой кассе, журналу кассы неизвестны.</summary>
    public DateTimeOffset? ServerReturnsCheckedAt { get; set; }

    /// <summary>2026-11-13: сумма действующих возвратов этого чека на сервере сверх записанных журналом этой кассы (сделаны не здесь), на момент <see cref="ServerReturnsCheckedAt"/>.</summary>
    public decimal ForeignReturns { get; set; }

    public decimal Refunded => Refunds.Sum(r => r.Amount);
    public decimal Remaining => Math.Max(0m, Total - Refunded);
    /// <summary>Доля скидки на весь чек: стоимость строки × Factor = сколько за неё заплатили.</summary>
    public decimal Factor => LinesTotal > 0.005m && Total > 0m ? Math.Min(1m, Total / LinesTotal) : 1m;
    /// <summary>Неоплаченная часть при продаже (долг клиента по этому чеку).</summary>
    public decimal Debt => Math.Max(0m, Total - PaidCash - PaidNonCash);
    /// <summary>Долг по чеку минус уменьшения долга возвратами с этой кассы. 2026-10-21 (ревью денег, п. 2): оплат долга
    /// журнал не знает — окно возврата берёт текущий остаток с сервера (remaining_debt сделки) и уменьшает долг не больше
    /// него; без ответа сервера — предупреждение кассиру проверить долг.</summary>
    public decimal DebtLeft => Math.Max(0m, Debt - Refunds.Sum(r => r.DebtReduced));
    public decimal CashLeft => Math.Max(0m, PaidCash - Refunds.Sum(r => r.Cash));
    public decimal NonCashLeft => Math.Max(0m, PaidNonCash - Refunds.Sum(r => r.NonCash));
}

/// <summary>2026-10-20 (живой аудит кассы, К1–К3, К6). Сервер NurCRM считает возврат по строкам без доли скидки на
/// чек и после первого частичного возврата убирает скидку из продажи (чек 001837: оплачено 75,00, вернул 30,00 + 50,00
/// = 80,00), а у продажи после возврата пересчитывает «Получено/Сдача». Касса запоминает продажу, как её заплатили
/// (при оплате — деньги, при первом открытии в окне возврата — строки), и каждый свой возврат: сумма возврата строки —
/// её доля с учётом скидки на чек, все возвраты чека вместе — не больше оплаченного, «к выдаче» — только деньги, которые
/// покупатель реально внёс (долг уменьшается, а не выдаётся). Файл общий для кассы и программы владельца на этом ПК
/// (%LOCALAPPDATA%\NurMarketKassa\sale-returns.json), хранится 45 дней и не больше 4000 продаж.</summary>
public static class SaleReturnLedger
{
    private const int MaxEntries = 4000;
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(45);

    private static readonly string FilePath = Path.Combine(
        NurMarketKassa.Services.AppPaths.KassaLocal, "sale-returns.json");

    /// <summary>2026-10-21 (ревью денег, п. 3): копия прошлой версии журнала — читается, если основной файл не прочитан.</summary>
    private static readonly string BackupPath = FilePath + ".bak";

    private static readonly object Gate = new();
    private static Dictionary<string, SaleLedgerEntry>? _cache;
    /// <summary>2026-11-06: В2 Л4-18 — отпечаток файла (время записи + длина), с которым прочитан кэш: запись другой программы (владелец) или стирание
    /// файла (смена компании) меняют его, и кэш перечитывается, а не держит старые возвраты.</summary>
    private static string? _cacheStamp;

    private static string FileStamp()
    {
        try
        {
            var info = new FileInfo(FilePath);
            return info.Exists ? info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) + ":" + info.Length.ToString(CultureInfo.InvariantCulture) : "none";
        }
        catch
        {
            return "?" + Guid.NewGuid().ToString("N"); // не прочитали отпечаток — не доверяем кэшу
        }
    }

    public static SaleLedgerEntry? Get(string? saleId)
    {
        if (string.IsNullOrWhiteSpace(saleId))
            return null;
        lock (Gate)
            return Load().TryGetValue(saleId.Trim(), out var entry) ? entry : null;
    }

    /// <summary>2026-10-29 (возврат без связи): строки чека, ушедшего на сервер из очереди, — под серверным id, даже если по чеку уже есть возвраты (RememberFromSale
    /// в этом случае ничего не пишет). Уже записанные строки не затираются.</summary>
    public static void RememberLinesIfMissing(string saleId, IReadOnlyList<SaleLedgerLine> lines, decimal linesTotal, DateTimeOffset soldAt)
    {
        if (string.IsNullOrWhiteSpace(saleId) || lines.Count == 0)
            return;
        Update(saleId, entry =>
        {
            if (entry.Lines.Count == 0)
                entry.Lines = lines.ToList();
            if (entry.LinesTotal <= 0m && linesTotal > 0m)
                entry.LinesTotal = linesTotal;
            entry.SoldAt ??= soldAt;
        });
    }

    /// <summary>2026-12-22 (аудит Д-1): строки «поштучно из упаковки» проданного чека (ReturnLinePack.FromCart) — для возврата; уже записанные не затираются.</summary>
    public static void RememberPackLines(string? saleId, IReadOnlyList<SaleLedgerPackLine> lines)
    {
        if (string.IsNullOrWhiteSpace(saleId) || lines.Count == 0)
            return;
        Update(saleId, entry =>
        {
            if (entry.PackLines.Count == 0)
                entry.PackLines = lines.ToList();
        });
    }

    /// <summary>2026-10-29 (возврат без связи): недавние продажи, которые касса помнит (оплата записана), новые первыми — список для возврата без сервера.</summary>
    public static List<SaleLedgerEntry> Recent(TimeSpan within, int max)
    {
        var since = DateTimeOffset.Now - within;
        lock (Gate)
            return Load().Values.Where(e => e.Total > 0m && e.RecordedAt >= since).OrderByDescending(e => e.SoldAt ?? e.RecordedAt).Take(Math.Max(1, max)).ToList();
    }

    /// <summary>2026-10-30 (приёмка 1.17.65): продажи смены, которые касса помнит по оплате, — для Z-отчёта без связи. Продажа относится к смене по записанной
    /// смене, а у старых записей (без смены) — по времени продажи не раньше открытия смены. Только оплаченные (Total больше нуля).</summary>
    public static List<SaleLedgerEntry> ForShift(string? shiftId, DateTime? openedAt)
    {
        if (string.IsNullOrWhiteSpace(shiftId))
            return new List<SaleLedgerEntry>();
        var id = shiftId.Trim();
        lock (Gate)
            return Load().Values.Where(e => e.Total > 0m && !string.IsNullOrEmpty(e.Method) && (
                string.Equals(e.ShiftId, id, StringComparison.OrdinalIgnoreCase)
                // 2026-10-30 (приёмка 1.17.66, «Важно» 6): без смены — только СВОИ продажи (Own). Возврат по чужому сегодняшнему чеку создаёт запись без смены
                // (RememberFromSale), и по времени она попадала в выручку этой кассы. Запись с нашей сменой — своя всегда (ShiftId ставит только RememberPayment).
                || (e.Own && string.IsNullOrWhiteSpace(e.ShiftId) && openedAt is { } from && (e.SoldAt ?? e.RecordedAt).LocalDateTime >= from))).ToList();
    }

    /// <summary>Продажа только что оплачена (MainWindow после оплаты): деньги — как их приняли в окне оплаты.</summary>
    public static void RememberPayment(string saleId, decimal total, string method, decimal paidCash, decimal paidNonCash,
        decimal? received, decimal? change, decimal linesTotal, DateTimeOffset soldAt,
        DateTime? debtDueDate = null, IReadOnlyList<SaleLedgerDuePayment>? debtSchedule = null, string? clientName = null, string? clientPhone = null,
        string? shiftId = null)
    {
        if (string.IsNullOrWhiteSpace(saleId) || total < 0m)
            return;
        Update(saleId, entry =>
        {
            entry.Own = true; // 2026-10-30 (приёмка 1.17.66): продажа этой кассы — только такие идут в Z без связи
            if (!string.IsNullOrWhiteSpace(shiftId))
                entry.ShiftId ??= shiftId.Trim(); // 2026-10-30: смена продажи — для Z-отчёта без связи
            // 2026-10-20 (долг Д5): срок и график долга, клиент — для копии чека.
            entry.DebtDueDate ??= debtDueDate;
            if (debtSchedule is { Count: > 0 } && entry.DebtSchedule.Count == 0)
                entry.DebtSchedule = debtSchedule.ToList();
            entry.ClientName ??= clientName;
            entry.ClientPhone ??= clientPhone;
            // Повторная запись той же продажи (повтор события) — деньги не трогаем, если уже были возвраты.
            if (entry.Refunds.Count > 0)
                return;
            entry.Total = total;
            entry.Method = method ?? "";
            entry.PaidCash = Math.Max(0m, paidCash);
            entry.PaidNonCash = Math.Max(0m, paidNonCash);
            entry.Received = received;
            entry.Change = change;
            if (linesTotal > 0m)
                entry.LinesTotal = linesTotal;
            entry.SoldAt = soldAt;
        });
    }

    /// <summary>Чек открыт в окне возврата, по нему ещё не было возвратов: строки и итог — с сервера (у сервера id строк).
    /// Деньги из оплаты (если касса их запомнила) не трогаем; иначе — из полей продажи сервера.</summary>
    public static SaleLedgerEntry RememberFromSale(string saleId, string? number, decimal total, decimal linesTotal,
        IReadOnlyList<SaleLedgerLine> lines, string? method, decimal? cashReceived, decimal? change, DateTimeOffset? soldAt)
    {
        return Update(saleId, entry =>
        {
            if (entry.Refunds.Count > 0)
                return;
            entry.Number = number ?? entry.Number;
            entry.Lines = lines.ToList();
            if (linesTotal > 0m)
                entry.LinesTotal = linesTotal;
            entry.SoldAt ??= soldAt;
            var knownFromPayment = !string.IsNullOrEmpty(entry.Method) && entry.Total > 0m;
            if (knownFromPayment)
                return;
            entry.Total = total;
            entry.Method = (method ?? "").Trim().ToLowerInvariant();
            var received = cashReceived is > 0m ? cashReceived.Value : 0m;
            switch (entry.Method)
            {
                case "cash":
                    entry.PaidCash = total;
                    entry.Received = cashReceived is > 0m ? cashReceived : null;
                    entry.Change = change;
                    break;
                case "mixed" or "split":
                    entry.PaidCash = Math.Min(total, received);
                    entry.PaidNonCash = Math.Max(0m, total - entry.PaidCash);
                    break;
                case "debt":
                    entry.PaidCash = Math.Min(total, received);
                    break;
                default:
                    entry.PaidNonCash = total;
                    break;
            }
        });
    }

    public static void AddRefund(string saleId, SaleLedgerRefund refund)
    {
        if (string.IsNullOrWhiteSpace(saleId))
            return;
        Update(saleId, entry => entry.Refunds.Add(refund));
    }

    /// <summary>2026-11-12 (аудит К-1): возврат, уже записанный журналом, изменили или аннулировали на сервере (правка/аннулирование возврата от клиента за 24 ч).
    /// Находит запись возврата по id документа сервера (<see cref="SaleLedgerRefund.ServerDocId"/>); у записи без id (документ не успели прочитать) — единственную
    /// запись этого же чека без id с той же суммой документа. <paramref name="change"/> меняет запись на месте (true — убрать запись из журнала). Возвращает копии «до» и
    /// «после» (после = null, если запись убрана) или null, если возврата в журнале нет (сделан не этой кассой) либо файл не прочитан — тогда журнал не тронут.</summary>
    /// <param name="dryRun">2026-11-13 (проверка денег, п. 3): только посчитать «до/после» на копии записи, ничего не меняя и не сохраняя — когда смены нет (программа владельца, смена закрыта) и
    /// запись возврата в журнале кассы поправит сверка с сервером (<see cref="CustomerReturnReconciler"/>) уже со сменой.</param>
    public static LedgerRefundChange? ChangeRefundByDoc(string? saleId, string? docId, decimal docAmount, Func<SaleLedgerEntry, SaleLedgerRefund, bool> change, bool dryRun = false)
    {
        if (string.IsNullOrWhiteSpace(docId))
            return null;
        var doc = docId.Trim();
        lock (Gate)
        {
            using var crossProcess = CrossProcessLock.Take();
            _cache = null;
            var all = Load(out var readOk);
            if (!readOk)
            {
                PosLogger.Log($"Журнал возвратов по чекам не прочитан — изменение возврата {doc} в нём не записано (файл не тронут).", "WARNING");
                return null;
            }

            SaleLedgerEntry? entry = null;
            SaleLedgerRefund? refund = null;
            if (!string.IsNullOrWhiteSpace(saleId) && all.TryGetValue(saleId.Trim(), out var known))
            {
                entry = known;
                refund = FindRefund(known, doc, docAmount);
            }

            if (refund is null)
                foreach (var other in all.Values)
                    if (FindRefund(other, doc, 0m) is { } byId)
                    {
                        entry = other;
                        refund = byId;
                        break;
                    }

            if (entry is null || refund is null)
                return null;
            var before = CloneRefund(refund);
            if (dryRun)
            {
                var copy = CloneRefund(refund);
                var removed = change(entry, copy);
                return new LedgerRefundChange(entry.SaleId, before, removed ? null : copy);
            }
            var remove = change(entry, refund);
            if (remove)
                entry.Refunds.Remove(refund);
            else
                refund.ServerDocId ??= doc;
            Save(all);
            return new LedgerRefundChange(entry.SaleId, before, remove ? null : CloneRefund(refund));
        }
    }

    /// <summary>2026-11-13 (проверка денег, п. 2/п. 3): возвраты, сделанные этой кассой онлайн (есть id документа сервера, не «offline:…»), не старше <paramref name="within"/> — их сумму на сервере
    /// могли изменить (правка/аннулирование за 24 ч). Копии записей с id чека; журнал не меняется.</summary>
    public static List<(string SaleId, SaleLedgerRefund Refund)> ServerDocRefunds(TimeSpan within)
    {
        var since = DateTimeOffset.Now - within;
        lock (Gate)
            return Load().Values
                .SelectMany(e => e.Refunds.Where(r => r.At >= since && r.Source == SaleLedgerRefund.SourceReturn && !string.IsNullOrWhiteSpace(r.ServerDocId)
                                                      && !r.ServerDocId!.StartsWith("offline:", StringComparison.Ordinal)).Select(r => (e.SaleId, CloneRefund(r))))
                .ToList();
    }

    /// <summary>2026-12-23 (аудит №4 кассы, п. 6, Б-6): строки возвратов покупателей (и возврат-части обмена), сделанных на этой кассе в промежутке [<paramref name="from"/>; <paramref name="to"/>), —
    /// название, количество и сумма строки с долей скидки на чек (сумма возврата делится на строки пропорционально их сумме). Для отчёта «Мясо» кассы.</summary>
    public static List<(string ProductName, double Quantity, decimal Amount)> RefundLinesBetween(DateTimeOffset from, DateTimeOffset to)
    {
        var result = new List<(string, double, decimal)>();
        lock (Gate)
        {
            foreach (var refund in Load().Values.SelectMany(e => e.Refunds).Where(r => r.At >= from && r.At < to && r.Lines.Count > 0))
            {
                var linesSum = refund.Lines.Sum(l => l.Total);
                var factor = linesSum > 0m && refund.Amount > 0m ? Math.Min(1m, refund.Amount / linesSum) : 1m;
                foreach (var line in refund.Lines.Where(l => l.Quantity > 0))
                    result.Add((line.Name, line.Quantity, Math.Round(line.Total * factor, 2)));
            }
        }
        return result;
    }

    /// <summary>2026-11-13: чеки, которые касса помнит (оплата записана), проданные не раньше <paramref name="since"/> — для сверки возвратов «сделанных не здесь».</summary>
    public static List<SaleLedgerEntry> SoldSince(DateTimeOffset since)
    {
        lock (Gate)
            return Load().Values.Where(e => e.Total > 0m && (e.SoldAt ?? e.RecordedAt) >= since).ToList();
    }

    /// <summary>2026-11-13 (проверка денег, «возврат из программы владельца не виден журналу кассы»): итог сверки возвратов чека с сервером — время и сумма возвратов «не отсюда». Чека в журнале нет — ничего не пишем.</summary>
    public static void NoteServerReturns(string saleId, DateTimeOffset checkedAt, decimal foreign)
    {
        if (string.IsNullOrWhiteSpace(saleId) || Get(saleId) is null)
            return;
        Update(saleId, entry =>
        {
            entry.ServerReturnsCheckedAt = checkedAt;
            entry.ForeignReturns = Math.Max(0m, foreign);
        });
    }

    private static SaleLedgerRefund? FindRefund(SaleLedgerEntry entry, string docId, decimal docAmount)
    {
        var byId = entry.Refunds.FirstOrDefault(r => string.Equals(r.ServerDocId, docId, StringComparison.OrdinalIgnoreCase));
        if (byId is not null || docAmount <= 0m)
            return byId;
        var candidates = entry.Refunds.Where(r => string.IsNullOrEmpty(r.ServerDocId) && Math.Abs((r.ServerAmount ?? r.Amount) - docAmount) < 0.015m).ToList();
        return candidates.Count == 1 ? candidates[0] : null;
    }

    private static SaleLedgerRefund CloneRefund(SaleLedgerRefund r) => new()
    {
        At = r.At, Amount = r.Amount, Cash = r.Cash, NonCash = r.NonCash, DebtReduced = r.DebtReduced, ServerAmount = r.ServerAmount, ServerDocId = r.ServerDocId, Source = r.Source, Whole = r.Whole,
        Lines = r.Lines.Select(l => new SaleLedgerLine { LineId = l.LineId, Name = l.Name, Quantity = l.Quantity, UnitPrice = l.UnitPrice, Total = l.Total }).ToList(),
    };

    /// <summary>2026-10-29 (возврат без связи): чек очереди получил id продажи на сервере — запись журнала (оплата, возвраты), сделанная под
    /// локальным id, переезжает на серверный: «История чеков» и окно возврата найдут её по новому id. Уже есть запись под новым id — возвраты
    /// переносятся к ней.</summary>
    public static void Rekey(string fromId, string toId)
    {
        if (string.IsNullOrWhiteSpace(fromId) || string.IsNullOrWhiteSpace(toId)
            || string.Equals(fromId.Trim(), toId.Trim(), StringComparison.OrdinalIgnoreCase))
            return;
        var from = fromId.Trim();
        var to = toId.Trim();
        lock (Gate)
        {
            using var crossProcess = CrossProcessLock.Take();
            _cache = null;
            var all = Load(out var readOk);
            if (!readOk || !all.Remove(from, out var entry))
                return;
            if (all.TryGetValue(to, out var existing))
            {
                existing.Refunds.AddRange(entry.Refunds);
                existing.Own |= entry.Own;
                if (existing.Total <= 0m)
                    existing.Total = entry.Total;
            }
            else
            {
                entry.SaleId = to;
                all[to] = entry;
            }
            Save(all);
        }
    }

    /// <summary>2026-11-03 (аудит №3, Д3-04): номер чека из ответа оплаты (PAY … number=…) — «История чеков» без ответа сервера показывает его вместо порядкового «№1».</summary>
    public static void RememberNumber(string saleId, string number)
    {
        if (string.IsNullOrWhiteSpace(saleId) || string.IsNullOrWhiteSpace(number))
            return;
        Update(saleId, entry => entry.Number = number.Trim());
    }

    private static SaleLedgerEntry Update(string saleId, Action<SaleLedgerEntry> change)
    {
        var id = saleId.Trim();
        lock (Gate)
        {
            // 2026-10-21 (ревью денег, п. 3): межпроцессный замок — касса и программа владельца пишут один файл,
            // без него две одновременные записи теряли одну из них.
            using var crossProcess = CrossProcessLock.Take();
            // Касса и программа владельца пишут один файл — перед записью перечитываем, чтобы не потерять чужую запись.
            _cache = null;
            var all = Load(out var readOk);
            if (!all.TryGetValue(id, out var entry))
            {
                entry = new SaleLedgerEntry { SaleId = id };
                all[id] = entry;
            }

            change(entry);
            // 2026-10-21 (ревью денег, п. 3): файл не прочитался (занят антивирусом/другой программой) — не перезаписываем
            // его одной записью: все сохранённые продажи пропали бы. Эта запись остаётся только в ответе вызывающему.
            if (readOk)
                Save(all);
            else
                PosLogger.Log($"Журнал возвратов по чекам не прочитан — запись по продаже {id} на диск не сохранена (файл не тронут).", "WARNING");
            return entry;
        }
    }

    private static Dictionary<string, SaleLedgerEntry> Load() => Load(out _);

    /// <summary>2026-10-21 (ревью денег, п. 3): основной файл не прочитан — для расчёта берём копию .bak (прошлая запись).
    /// readOk = false — файл занят или ошибка ввода-вывода: результат нельзя записывать поверх файла (копия на одну запись
    /// старше — потерялась бы последняя) и нельзя кэшировать. Файл испорчен (не JSON) — откладываем его рядом (.broken-…,
    /// не стираем), журнал продолжается с копии (или пустой) — иначе он не записывался бы больше никогда.</summary>
    private static Dictionary<string, SaleLedgerEntry> Load(out bool readOk)
    {
        readOk = true;
        var stamp = FileStamp(); // до чтения: запись, пришедшая во время чтения, увидится при следующем обращении
        if (_cache is not null && string.Equals(stamp, _cacheStamp, StringComparison.Ordinal))
            return _cache;
        _cache = null;
        var result = new Dictionary<string, SaleLedgerEntry>(StringComparer.OrdinalIgnoreCase);
        if (!TryRead(FilePath, result, out var mainError, out var mainBroken))
        {
            result.Clear();
            var bakOk = TryRead(BackupPath, result, out var bakError, out _);
            if (!bakOk)
                result.Clear();
            readOk = false;
            if (mainBroken)
            {
                try
                {
                    File.Move(FilePath, FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture), true);
                    readOk = true;
                }
                catch (Exception ex)
                {
                    mainError += "; не отложен: " + ex.Message;
                }
            }

            PosLogger.Log($"Журнал возвратов по чекам не прочитан: {mainError}; копия .bak: {(bakOk ? "взята" : bakError)}"
                          + (readOk ? " — испорченный файл отложен (.broken-…), журнал продолжен." : " — запись в файл пропущена."), "WARNING");
        }

        if (readOk)
        {
            _cache = result;
            _cacheStamp = stamp;
        }
        return result;
    }

    /// <summary>Нет основного файла — успех (пустой журнал); нет копии — неуспех. broken — файл прочитан, но это не JSON журнала.</summary>
    private static bool TryRead(string path, Dictionary<string, SaleLedgerEntry> into, out string? error, out bool broken)
    {
        error = null;
        broken = false;
        try
        {
            if (!File.Exists(path))
            {
                if (path == FilePath)
                    return true;
                error = "нет копии";
                return false;
            }

            var list = JsonSerializer.Deserialize<List<SaleLedgerEntry>>(File.ReadAllText(path)) ?? new();
            foreach (var e in list.Where(e => !string.IsNullOrWhiteSpace(e.SaleId)))
                into[e.SaleId] = e;
            return true;
        }
        catch (JsonException ex)
        {
            broken = true;
            error = ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void Save(Dictionary<string, SaleLedgerEntry> all)
    {
        try
        {
            var cutoff = DateTimeOffset.Now - KeepFor;
            foreach (var old in all.Values.Where(e => e.RecordedAt < cutoff).Select(e => e.SaleId).ToList())
                all.Remove(old);
            if (all.Count > MaxEntries)
            {
                foreach (var extra in all.Values.OrderBy(e => e.RecordedAt).Take(all.Count - MaxEntries).Select(e => e.SaleId).ToList())
                    all.Remove(extra);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(all.Values.ToList())); // 2026-11-01 (Н2-01): сброс на диск + .bak (его читает Load при сбое)
        }
        catch (Exception ex)
        {
            // Журнал — подсказка для расчёта, не повод ломать возврат или оплату.
            PosLogger.Log($"Журнал возвратов по чекам не записан: {ex.Message}", "WARNING");
        }
    }

    /// <summary>2026-10-21 (ревью денег, п. 3): именованный Mutex на сеанс пользователя — общий у кассы и программы
    /// владельца. Где именованный Mutex не поддерживается (Android) или он занят дольше 5 с — пишем как раньше,
    /// под замком процесса (журнал — подсказка, возврат из-за него не ждёт).</summary>
    private sealed class CrossProcessLock : IDisposable
    {
        private Mutex? _mutex;

        public static CrossProcessLock Take()
        {
            var holder = new CrossProcessLock();
            Mutex? mutex = null;
            try
            {
                mutex = new Mutex(false, @"Local\NurMarketKassaSaleReturns");
                bool taken;
                try
                {
                    taken = mutex.WaitOne(TimeSpan.FromSeconds(5));
                }
                catch (AbandonedMutexException)
                {
                    taken = true; // другая программа упала, держа замок, — замок наш
                }

                if (taken)
                {
                    holder._mutex = mutex;
                    return holder;
                }

                PosLogger.Log("Журнал возвратов по чекам: замок занят другой программой дольше 5 с — пишем без него.", "WARNING");
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Журнал возвратов по чекам: межпроцессный замок недоступен ({ex.GetType().Name}).", "INFO");
            }

            mutex?.Dispose();
            return holder;
        }

        public void Dispose()
        {
            if (_mutex is null)
                return;
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // уже освобождён
            }

            _mutex.Dispose();
            _mutex = null;
        }
    }

    /// <summary>«40,00» — для журнала и примечаний (точка, без разрядов).</summary>
    public static string Inv(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
}
