namespace NurMarketKassa.Services;

/// <summary>2026-12-06 (аудит 06.12, дыра №1: чек отклонён сервером ПОСЛЕ оплаты — деньги взяты, чек напечатан, а в смене продажи нет): сводка по отклонённым чекам смены
/// для предупреждения при закрытии смены. Список с кнопками «Повторить отправку» / «Закрыть без отправки» — окно «Некорректные чеки» и «История кассы» (там же причина сервера).
/// Чистое чтение очереди кассы, сети нет; суммы — тем же расчётом, что итоги смены без связи (<see cref="LocalShiftTotals"/>).
/// 2026-12-07 (аудит 07.12, дыра №1): чеки с неизвестным исходом (<see cref="OfflinePendingSalesStore.IsOutcomeUnknown"/>) считаются отдельно — сервер мог их уже провести.</summary>
public static class RejectedReceiptsSummary
{
    /// <param name="Count">Все отклонённые (включая <paramref name="MarkedCount"/>).</param>
    /// <param name="MarkedCount">2026-12-07 (ревью денег): из отклонённых — те, у кого остались следы начатой отправки (старый путь/пакет, <see cref="OfflinePendingSalesStore.HasSendMark"/>); про них нельзя обещать «в Z не будет».</param>
    public sealed record Result(int Count, decimal Total, decimal Cash, int UnknownCount = 0, decimal UnknownTotal = 0m, decimal UnknownCash = 0m,
        int MarkedCount = 0, decimal MarkedTotal = 0m, decimal MarkedCash = 0m)
    {
        public static Result None { get; } = new(0, 0m, 0m);

        /// <summary>Есть и отклонённые, и «возможно проведённые» чеки — закрытие смены об этом предупреждает.</summary>
        public bool Any => Count + UnknownCount > 0;
    }

    /// <summary>Отклонённые сервером чеки смены; ошибка чтения очереди — «нет» (закрытие смены из-за этого не блокируем), причина в журнале.</summary>
    public static Result ForShift(string? shiftId)
    {
        try
        {
            return Of(shiftId, OfflinePendingSalesStore.LoadRejectedForShift(shiftId), OfflinePendingSalesStore.LoadOutcomeUnknownForShift(shiftId));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Отклонённые чеки смены не прочитаны: {ex.GetType().Name}: {ex.Message}", "WARNING");
            return Result.None;
        }
    }

    public static Result Of(string? shiftId, IReadOnlyList<OfflineSaleEntry> rejected, IReadOnlyList<OfflineSaleEntry>? outcomeUnknown = null)
    {
        outcomeUnknown ??= [];
        if (string.IsNullOrWhiteSpace(shiftId) || rejected.Count + outcomeUnknown.Count == 0)
            return Result.None;
        var totals = rejected.Count == 0 ? null : LocalShiftTotals.Aggregate(shiftId!, rejected, []);
        var unknownTotals = outcomeUnknown.Count == 0 ? null : LocalShiftTotals.Aggregate(shiftId!, outcomeUnknown, []);
        var marked = rejected.Where(OfflinePendingSalesStore.HasSendMark).ToList();
        var markedTotals = marked.Count == 0 ? null : LocalShiftTotals.Aggregate(shiftId!, marked, []);
        return new Result(rejected.Count, totals?.TotalSales ?? 0m, totals?.CashSales ?? 0m,
            outcomeUnknown.Count, unknownTotals?.TotalSales ?? 0m, unknownTotals?.CashSales ?? 0m,
            marked.Count, markedTotals?.TotalSales ?? 0m, markedTotals?.CashSales ?? 0m);
    }

    /// <summary>Фраза для предупреждения: «чеков, не принятых сервером: N на сумму S (наличные C)» и/или «чеков с неизвестным исходом: M …».</summary>
    public static string Phrase(Result r)
    {
        var parts = new List<string>();
        if (r.Count - r.MarkedCount > 0)
            parts.Add(RejectedPhrase(r with { Count = r.Count - r.MarkedCount, Total = r.Total - r.MarkedTotal, Cash = r.Cash - r.MarkedCash }));
        if (r.MarkedCount > 0)
            parts.Add(MarkedPhrase(r));
        if (r.UnknownCount > 0)
            parts.Add(UnknownPhrase(r));
        return string.Join("; ", parts);
    }

    private static string RejectedPhrase(Result r)
    {
        var sum = r.Total.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var cash = r.Cash.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        return Tr.T($"чеков, не принятых сервером: {r.Count} на сумму {sum} (наличные {cash}) — деньги по ним взяты, но в отчёте Z этих продаж не будет",
            $"сервер кабыл албаган чектер: {r.Count}, суммасы {sum} (накталай {cash}) — акчасы алынган, бирок Z отчётунда бул сатуулар болбойт",
            $"receipts the server did not accept: {r.Count}, total {sum} (cash {cash}) — the money was taken, but these sales will not be in the Z report",
            $"sunucunun kabul etmediği fişler: {r.Count}, toplam {sum} (nakit {cash}) — para alındı ama bu satışlar Z raporunda olmayacak",
            $"server qabul qilmagan cheklar: {r.Count} ta, jami {sum} (naqd {cash}) — pul olingan, lekin bu sotuvlar Z hisobotida bo'lmaydi");
    }

    /// <summary>2026-12-07: честная фраза про чеки, которые сервер, возможно, уже провёл: не утверждает «в Z не будет», просит сверить на сайте и ведёт на кнопку «Проведён на сервере» (не «Закрыть без отправки»:
    /// та снимает баллы и считает, что продажи нет).</summary>
    private static string UnknownPhrase(Result r)
    {
        var sum = r.UnknownTotal.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var cash = r.UnknownCash.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        return Tr.T($"чеков с неизвестным исходом: {r.UnknownCount} на сумму {sum} (наличные {cash}) — сервер мог их уже провести; проверьте «Продажи» на сайте: если продажа есть — в «Некорректных чеках» нажмите «Проведён на сервере», если нет — «Отправить»",
            $"натыйжасы белгисиз чектер: {r.UnknownCount}, суммасы {sum} (накталай {cash}) — сервер аларды өткөрүп койгон болушу мүмкүн; сайттагы «Сатуулардан» текшериңиз: сатуу бар болсо — «Туура эмес чектерде» «Серверде өткөрүлгөн» баскычын басыңыз, жок болсо — «Жөнөтүү»",
            $"receipts with an unknown outcome: {r.UnknownCount}, total {sum} (cash {cash}) — the server may have posted them already; check “Sales” on the website: if the sale is there, press “Posted on the server” in “Irregular receipts”, if not — “Send”",
            $"sonucu belirsiz fişler: {r.UnknownCount}, toplam {sum} (nakit {cash}) — sunucu bunları zaten işlemiş olabilir; sitedeki «Satışlar»ı kontrol edin: satış varsa «Hatalı fişler»de «Sunucuda işlendi»ye basın, yoksa «Gönder»",
            $"natijasi noma'lum cheklar: {r.UnknownCount} ta, jami {sum} (naqd {cash}) — server ularni allaqachon o'tkazgan bo'lishi mumkin; saytdagi «Sotuvlar»ni tekshiring: sotuv bor bo'lsa — «Noto'g'ri cheklar»da «Serverda o'tkazilgan»ni bosing, yo'q bo'lsa — «Yuborish»");
    }

    /// <summary>2026-12-07 (ревью денег): сервер чек не принял, но следы начатой отправки остались (старый путь: корзина/checkout; пакет) — отказ мог быть не по всей цепочке. Нейтрально: не обещаем «в Z не будет».</summary>
    private static string MarkedPhrase(Result r)
    {
        var sum = r.MarkedTotal.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var cash = r.MarkedCash.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        return Tr.T($"чеков, не принятых сервером, но их отправка начиналась: {r.MarkedCount} на сумму {sum} (наличные {cash}) — проверьте «Продажи» на сайте: если продажа есть — «Проведён на сервере», если нет — «Отправить»",
            $"сервер кабыл албаган, бирок жөнөтүлүшү башталган чектер: {r.MarkedCount}, суммасы {sum} (накталай {cash}) — сайттагы «Сатуулардан» текшериңиз: сатуу бар болсо — «Серверде өткөрүлгөн», жок болсо — «Жөнөтүү»",
            $"receipts the server did not accept, but whose sending had started: {r.MarkedCount}, total {sum} (cash {cash}) — check “Sales” on the website: if the sale is there — “Posted on the server”, if not — “Send”",
            $"sunucunun kabul etmediği ama gönderimi başlamış fişler: {r.MarkedCount}, toplam {sum} (nakit {cash}) — sitedeki «Satışlar»ı kontrol edin: satış varsa «Sunucuda işlendi», yoksa «Gönder»",
            $"server qabul qilmagan, lekin yuborilishi boshlangan cheklar: {r.MarkedCount} ta, jami {sum} (naqd {cash}) — saytdagi «Sotuvlar»ni tekshiring: sotuv bor bo'lsa — «Serverda o'tkazilgan», yo'q bo'lsa — «Yuborish»");
    }
}
