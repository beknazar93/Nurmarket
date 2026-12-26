using System.Globalization;
using System.Text.Json.Serialization;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

// 2026-12-06 (ТЗ «склад лучше UMAG», волна 3): «Быстрая приёмка» — приход одной суммой, без строк товара (как у UMAG). Остатки не меняются, сервер приход не
// создаёт (приход без строк `suppliers/{id}/receipt/` сервер пока не принимает — вопрос Умару, п. 5 ТЗ): документ живёт в журнале закупок этого ПК
// (PurchasesStore.QuickReceipts), а деньги и долг — существующими путями (сделка-долг поставщику, изъятие из ящика смены, расход кассы компании) и поэтому
// видны на всех кассах и на сайте. Здесь — только чистые правила (без экрана и сети): документ журнала, разбиение суммы, номер, колонки «Оплачено / Остаток».

/// <summary>Документ быстрой приёмки в журнале закупок. Id — GUID, заводится один раз при открытии окна: он же ключ повтора (метка долга receipt:&lt;Id&gt;, номер изъятия,
/// source_id расхода) — повторное нажатие после обрыва не задвоит долг и расход. DebtDone / PaidDone — шаги денег, которые уже выполнены.</summary>
public sealed class QuickReceiptDoc
{
    public string Id { get; set; } = "";
    public string CompanyId { get; set; } = "";
    /// <summary>БП-ГГГГ-NNNNNN — своя серия: номера ПР сервер считает по своей истории приходов, этот документ в неё не входит.</summary>
    public string Number { get; set; } = "";
    public string SupplierId { get; set; } = "";
    public string SupplierName { get; set; } = "";
    public double Total { get; set; }
    public double Paid { get; set; }
    public double Debt { get; set; }
    /// <summary>cash — из кассы компании, drawer — из ящика смены, partial — часть сразу, остальное в долг, debt — в долг.</summary>
    public string PayKind { get; set; } = "";
    public bool PartialFromDrawer { get; set; }
    public string? CashboxId { get; set; }
    public string? CashboxName { get; set; }
    public int DueDays { get; set; }
    public DateTime? DueDate { get; set; }
    public string SupplierDocNumber { get; set; } = "";
    public string Comment { get; set; } = "";
    /// <summary>Дата документа (выбирает кассир, по умолчанию сегодня).</summary>
    public DateTime At { get; set; }
    public DateTime CreatedAt { get; set; }
    public string Cashier { get; set; } = "";
    public bool DebtDone { get; set; }
    public bool PaidDone { get; set; }
    public string MoneyNote { get; set; } = "";
    public bool MoneyProblem { get; set; }
    /// <summary>2026-12-06 (ревью денег, п. 2): смена, в которой документ начат — изъятие из ящика при повторе пишется только в неё (сменилась — вручную).</summary>
    public string ShiftId { get; set; } = "";
    /// <summary>2026-12-07: каким путём проводится документ. "server" — приход пишет сервер вместе с деньгами и долгом; "local" — сервер недоступен или не умеет, деньги идут прежними путями;
    /// пусто — документ до этой правки (на сервер как приход не отправляется).</summary>
    public string Channel { get; set; } = "";
    /// <summary>2026-12-07: номер прихода на сервере и сделки-долга, если сервер их создал.</summary>
    public string ServerReceiptId { get; set; } = "";
    public string DealId { get; set; } = "";

    // 2026-12-06 (ревью денег, п. 3): колонки истории — по ФАКТУ шагов (DebtDone / PaidDone), а не по плану: упавший шаг не должен выглядеть оплаченным.
    /// <summary>Оплачено сразу по факту (шаг оплаты выполнен).</summary>
    [JsonIgnore] public double FactPaid => PaidDone && Paid > 0.004 ? Paid : 0;
    /// <summary>В долг по факту (долг записан).</summary>
    [JsonIgnore] public double FactDebt => DebtDone && Debt > 0.004 ? Debt : 0;
    /// <summary>Есть шаг денег, который ещё не выполнен (повторить можно из истории).</summary>
    [JsonIgnore] public bool IsPending => (Debt > 0.004 && !DebtDone) || (Paid > 0.004 && !PaidDone);

    /// <summary>Остаток к оплате поставщику: сумма минус оплаченное по факту. Долг записан и известен его текущий остаток по сделке поставщика
    /// (с учётом погашений) — берём его; иначе это остаток «на момент прихода» (погашения и возвраты не учтены).</summary>
    public double Rest(double? dealRemaining = null)
    {
        if (DebtDone && Debt > 0.004 && dealRemaining is { } now)
            return Math.Round(Math.Max(0, now), 2);
        return Math.Round(Math.Max(0, Total - FactPaid), 2);
    }
}

/// <summary>Что не так с вводом быстрой приёмки (None — всё хорошо).</summary>
public enum QuickReceiptError
{
    None,
    NoSupplier,
    TotalNotPositive,
    PaidNotPositive,
    PaidNotBelowTotal,
    BadTerm,
    FutureDate,
}

/// <summary>Что не так с текстом суммы (None — разобрана).</summary>
public enum AmountProblem
{
    None,
    Empty,
    NotNumber,
    /// <summary>«1,000» / «12.500»: тысяча или одна целая — не угадываем.</summary>
    Ambiguous,
    TooManyDecimals,
    TooBig,
}

public readonly record struct ParsedAmount(double? Value, AmountProblem Problem);

/// <summary>Разбиение суммы быстрой приёмки: сколько оплачено сразу и сколько в долг.</summary>
public sealed record QuickReceiptPlan(QuickReceiptError Error, double Paid, double Debt)
{
    public bool Ok => Error == QuickReceiptError.None;

    /// <summary>Проверка и разбиение. Cash / Drawer — вся сумма сразу; Debt — вся в долг; Partial — часть сразу (строго больше 0 и меньше суммы), остальное в долг.
    /// Срок нужен, когда есть долг (Partial / Debt). Дата документа — не позже сегодняшней (будущим числом долг не записываем).</summary>
    public static QuickReceiptPlan Build(string payKind, double total, double paidNow, int dueDays, DateTime documentDate, DateTime today, bool hasSupplier = true)
    {
        if (!hasSupplier)
            return new QuickReceiptPlan(QuickReceiptError.NoSupplier, 0, 0);
        total = Math.Round(total, 2, MidpointRounding.AwayFromZero);
        if (!(total > 0) || double.IsInfinity(total) || double.IsNaN(total))
            return new QuickReceiptPlan(QuickReceiptError.TotalNotPositive, 0, 0);
        if (documentDate.Date > today.Date)
            return new QuickReceiptPlan(QuickReceiptError.FutureDate, 0, 0);
        var hasDebt = payKind is "partial" or "debt";
        if (hasDebt && dueDays is < 1 or > 3650)
            return new QuickReceiptPlan(QuickReceiptError.BadTerm, 0, 0);
        switch (payKind)
        {
            case "debt":
                return new QuickReceiptPlan(QuickReceiptError.None, 0, total);
            case "partial":
            {
                var paid = Math.Round(paidNow, 2, MidpointRounding.AwayFromZero);
                if (!(paid > 0))
                    return new QuickReceiptPlan(QuickReceiptError.PaidNotPositive, 0, 0);
                if (paid >= total)
                    return new QuickReceiptPlan(QuickReceiptError.PaidNotBelowTotal, 0, 0);
                return new QuickReceiptPlan(QuickReceiptError.None, paid, Math.Round(total - paid, 2, MidpointRounding.AwayFromZero));
            }
            default:
                return new QuickReceiptPlan(QuickReceiptError.None, total, 0);
        }
    }

    /// <summary>Сумма от этого значения требует отдельного подтверждения (опечатка в лишнем нуле — деньги уходят из кассы / в долг).</summary>
    public const double LargeAmount = 10_000_000;

    public static bool IsLarge(double total) => total >= LargeAmount - 0.004;

    /// <summary>Сумма из поля ввода: пробелы (и неразрывные) допустимы; запятая или точка — десятичный знак (до 2 знаков) либо разделитель тысяч группами по 3
    /// («1 000 000», «1,000,000», «1.234,56»). «1,000» и «12.500» — неоднозначно (тысяча или 1,00?) → Ambiguous: человек пишет без разделителя. Экспонента («5e3»),
    /// буквы и знаки кроме цифр — не число. Больше 1e12 — TooBig.</summary>
    public static ParsedAmount TryParse(string? text)
    {
        var t = new string((text ?? "").Where(c => c is not (' ' or '\u00A0' or '\u202F' or '\u2009')).ToArray());
        if (t.Length == 0)
            return new ParsedAmount(null, AmountProblem.Empty);
        var negative = t[0] == '-';
        if (negative)
            t = t[1..];
        static bool Sep(char c) => c is '.' or ',';
        static bool Digit(char c) => c is >= '0' and <= '9';
        if (t.Length == 0 || t.Any(c => !Digit(c) && !Sep(c)) || Sep(t[0]) || Sep(t[^1]))
            return new ParsedAmount(null, AmountProblem.NotNumber);
        for (var k = 1; k < t.Length; k++)
            if (Sep(t[k]) && Sep(t[k - 1]))
                return new ParsedAmount(null, AmountProblem.NotNumber);
        static bool Grouped(string[] groups) => groups.Length > 0 && groups[0].Length is >= 1 and <= 3 && groups.Skip(1).All(g => g.Length == 3);
        string whole, frac = "";
        var kinds = t.Where(Sep).Distinct().ToList();
        if (kinds.Count == 0)
            whole = t;
        else if (kinds.Count == 2)
        {
            // Оба знака: десятичный — последний, другой — разделитель тысяч.
            var last = Math.Max(t.LastIndexOf('.'), t.LastIndexOf(','));
            var dec = t[last];
            var thousand = dec == '.' ? ',' : '.';
            if (t.Count(c => c == dec) != 1)
                return new ParsedAmount(null, AmountProblem.NotNumber);
            var groups = t[..last].Split(thousand);
            if (!Grouped(groups))
                return new ParsedAmount(null, AmountProblem.NotNumber);
            whole = string.Concat(groups);
            frac = t[(last + 1)..];
        }
        else
        {
            var c = kinds[0];
            var parts = t.Split(c);
            if (parts.Length > 2)
            {
                // Несколько одинаковых знаков — только тысячи («1,000,000»).
                if (!Grouped(parts))
                    return new ParsedAmount(null, AmountProblem.NotNumber);
                whole = string.Concat(parts);
            }
            else
            {
                whole = parts[0];
                frac = parts[1];
                if (frac.Length == 3 && whole.Length is >= 1 and <= 3 && whole[0] != '0')
                    return new ParsedAmount(null, AmountProblem.Ambiguous);
            }
        }
        if (frac.Length > 2)
            return new ParsedAmount(null, AmountProblem.TooManyDecimals);
        if (whole.Length > 13)
            return new ParsedAmount(null, AmountProblem.TooBig);
        if (!double.TryParse(whole + (frac.Length > 0 ? "." + frac : ""), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) || double.IsNaN(v) || double.IsInfinity(v) || v > 1e12)
            return new ParsedAmount(null, AmountProblem.TooBig);
        return new ParsedAmount(Math.Round(negative ? -v : v, 2, MidpointRounding.AwayFromZero), AmountProblem.None);
    }

    /// <summary>Сумма из поля ввода; null — не получилось разобрать (причина — <see cref="TryParse"/>).</summary>
    public static double? ParseAmount(string? text) => TryParse(text).Value;

    /// <summary>Уже записанный документ быстрой приёмки с теми же поставщиком, № накладной поставщика, суммой и датой — вероятный повторный ввод (null — такого нет).</summary>
    public static QuickReceiptDoc? FindDuplicate(IEnumerable<QuickReceiptDoc> existing, string supplierId, string supplierDocNumber, double total, DateTime documentDate, string? exceptId = null)
    {
        var number = (supplierDocNumber ?? "").Trim();
        return existing.FirstOrDefault(q => !string.Equals(q.Id, exceptId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(q.SupplierId, supplierId, StringComparison.Ordinal)
            && string.Equals(q.SupplierDocNumber.Trim(), number, StringComparison.OrdinalIgnoreCase)
            && Math.Abs(q.Total - total) < 0.005 && q.At.Date == documentDate.Date);
    }

    /// <summary>БП-ГГГГ-NNNNNN (порядковый номер среди документов быстрой приёмки этого ПК и года).</summary>
    public static string NumberText(int year, int seq) => "БП-" + year.ToString("0000", CultureInfo.InvariantCulture) + "-" + seq.ToString("000000", CultureInfo.InvariantCulture);

    /// <summary>Следующий порядковый номер для года: наибольший уже выданный + 1.</summary>
    public static int NextSeq(IEnumerable<string> existingNumbers, int year)
    {
        var prefix = "БП-" + year.ToString("0000", CultureInfo.InvariantCulture) + "-";
        var max = 0;
        foreach (var n in existingNumbers)
            if (n.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(n.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v > max)
                max = v;
        return max + 1;
    }
}

/// <summary>Колонки «Оплачено» и «Остаток» строки истории закупок. Источник по порядку: ответ сервера (paid_amount / debt_amount, если сервер прислал и там что-то есть) →
/// подпись «Закупок» этого ПК → долг, записанный журналом по метке прихода → неизвестно (null, в списке «—»). AtReceiptTime — остаток «на момент прихода» (из подписи или
/// журнала: погашения и возвраты в нём не учтены); у ответа сервера — текущий.</summary>
public sealed record ReceiptPaymentColumns(double? Paid, double? Rest, string Source, bool AtReceiptTime = false)
{
    public static ReceiptPaymentColumns Resolve(SupplierReceipt r, PurchaseReceiptNote? note, double? recordedDebt)
    {
        var total = Math.Round(r.Total, 2);
        // 2026-12-06 (ревью денег, п. 5): «оплачено» и «остаток» приходят отдельно — настоящий 0 в одном поле не подменяем расчётом из другого.
        // Оба поля 0 при ненулевой сумме — сервер ничего не посчитал (не «оплачено 0, долг 0»): падаем дальше на подпись/журнал.
        var paidSent = r.PaidKnown && r.PaidAmount > 0.004;
        var debtSent = r.DebtKnown && r.DebtAmount > 0.004;
        if (paidSent || debtSent || ((r.PaidKnown || r.DebtKnown) && total < 0.005))
        {
            var paid = r.PaidKnown ? Math.Round(Math.Max(0, r.PaidAmount), 2) : Math.Round(Math.Max(0, total - Math.Max(0, r.DebtAmount)), 2);
            var rest = r.DebtKnown ? Math.Round(Math.Max(0, r.DebtAmount), 2) : Math.Round(Math.Max(0, total - paid), 2);
            return new ReceiptPaymentColumns(paid, rest, "server");
        }
        if (note is not null)
            return new ReceiptPaymentColumns(Math.Round(note.Paid, 2), Math.Round(Math.Max(0, note.Debt), 2), "note", true);
        if (recordedDebt is > 0.004)
            return new ReceiptPaymentColumns(null, Math.Round(recordedDebt.Value, 2), "journal", true);
        return new ReceiptPaymentColumns(null, null, "none");
    }

    /// <summary>2026-12-26 (живая проверка: колонка «Оплата» у всех приходов «—» при «Оплачено 0 · Остаток 195 000»): вид оплаты по полям сервера paid_amount / debt_amount —
    /// cash (оплачено полностью), partial (часть оплачена, есть остаток), debt (ничего не оплачено, есть остаток); пусто — сервер не прислал сумм.</summary>
    public static string ServerPayKind(SupplierReceipt r)
    {
        var c = Resolve(r, null, null);
        if (c.Source != "server" || c.Paid is not { } paid || c.Rest is not { } rest)
            return "";
        if (rest > 0.004)
            return paid > 0.004 ? "partial" : "debt";
        return paid > 0.004 ? "cash" : "";
    }
}
