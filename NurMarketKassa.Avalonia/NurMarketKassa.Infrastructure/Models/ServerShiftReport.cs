using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Models;

/// <summary>Отчёт смены с сервера одним запросом — GET api/construction/shifts/{id}/report/
/// (2026-09-28, доработка NurCRM по ТЗ, пункт BE-10 / «2.5. Отчёт смены одним запросом»).
///
/// Раньше касса собирала отчёт смены из трёх мест: итоги смены с сервера (выручка, наличные,
/// безнал, расход), свои локальные счётчики (возвраты, внесения, изъятия, скидки — их видела
/// только та касса, где операцию сделали; у владельца на другом компьютере их не было вовсе)
/// и список чеков смены (скидки). Смешанная оплата уходила целиком в безнал.
///
/// Что проверено на тестовой компании NBS 2026-09-28:
/// <list type="bullet">
/// <item>sales_total = cash + transfer (и прочий безнал) + mixed_cash + mixed_card; долг в выручку
/// не входит (смена 314410e5: 10 787,60 + 440 = 11 227,60, долг 19 900 отдельно).</item>
/// <item>by_payment.debt — остаток долга по продажам смены (у продажи на 20 000 после взноса 100 —
/// 19 900), то есть то же, что касса считала по сделкам (CashShiftService.TryComputeDebtTotalAsync).</item>
/// <item>Ключей by_payment с нулём сервер иногда не присылает (нет «transfer», если безнала не было).</item>
/// <item>expected_cash = начало + наличные (в т.ч. наличная часть смешанной) + внесения
/// (shift_drawer_inflow) + прочие приходы наличными − изъятия: внесение 10 сом подняло его с 905 до 915,
/// изъятие 10 вернуло 905.</item>
/// <item>returns_total/returns_count пока 0 всегда: у возвратов на сервере поле shift пустое
/// (GET api/main/pos/returns/ → shift: null). Касса временно считает возвраты смены сама
/// по списку возвратов (NurCrmReportsApi.ReturnsForShiftAsync).</item>
/// </list></summary>
public sealed class ServerShiftReport
{
    public string ShiftId { get; init; } = "";
    public string Status { get; init; } = "";
    public string? CashierId { get; init; }
    public DateTimeOffset? OpenedAt { get; init; }
    public DateTimeOffset? ClosedAt { get; init; }
    public decimal? OpeningCash { get; init; }

    public int SalesCount { get; init; }
    public decimal SalesTotal { get; init; }

    /// <summary>by_payment как прислал сервер (cash, transfer, mixed_cash, mixed_card, debt, …).</summary>
    public IReadOnlyDictionary<string, decimal> ByPayment { get; init; } = new Dictionary<string, decimal>();

    /// <summary>2026-11-21 («Базар», модуль «Валюты», ответ сервера 20.11 В.19): <c>cash_by_currency</c> — сколько валюты наличными в ящике смены (код → сумма в валюте и её сомы,
    /// уже входящие в наличные). Пусто — валюту не принимали или старый сервер.</summary>
    public IReadOnlyDictionary<string, (decimal AmountCurrency, decimal AmountSom)> CashByCurrency { get; init; } = new Dictionary<string, (decimal, decimal)>();

    public decimal Cash => Get("cash");
    public decimal MixedCash => Get("mixed_cash");
    public decimal MixedCard => Get("mixed_card");
    public decimal Debt => Get("debt");

    /// <summary>Безнал без смешанной: transfer, card, qr, банки (mbank, optima, obank, bakai, …) — всё, что не
    /// наличные, не смешанная и не долг. 2026-11-29: сервер принимает «card» и «qr» и присылает их отдельными ключами by_payment (их шлют и другие устройства);
    /// все они — безнал и входят в эту сумму (владелец: «В безнал входит оплата по QR и переводом — не разделяй!»). Неизвестный ключ тоже безнал.</summary>
    public decimal OtherNonCash
    {
        get
        {
            var sum = 0m;
            foreach (var (key, value) in ByPayment)
            {
                if (key is "cash" or "mixed_cash" or "mixed_card" or "debt")
                    continue;
                sum += value;
            }
            return sum;
        }
    }

    /// <summary>Наличные всего — вместе с наличной частью смешанной оплаты.</summary>
    public decimal CashTotal => Cash + MixedCash;

    /// <summary>Безнал всего — вместе с безналичной частью смешанной оплаты.</summary>
    public decimal NonCashTotal => OtherNonCash + MixedCard;

    /// <summary>2026-10-04, стресс-тест (К4): cash_sales / noncash_sales отчёта сервера — продажи
    /// наличными и безналом ВМЕСТЕ с предоплатой долга (смена 7e33b63b: cash_sales 23 842,27 = cash
    /// 23 804,60 + смешанная 17,67 + предоплата 20). Ровно по ним считают окно закрытия смены, «Финансы»
    /// и история смен (поле cash_sales списка смен); null — старый сервер без этих полей.</summary>
    public decimal? ServerCashSales { get; init; }
    public decimal? ServerNonCashSales { get; init; }

    /// <summary>2026-10-04, К4: «Наличные» по одному правилу во всех окнах — наличные продажи (с наличной
    /// частью смешанной) плюс наличные, внесённые при продаже в долг. Тогда выручка = наличные + безнал +
    /// долг (остаток), как у сервера: sales_total = cash_sales + noncash_sales + debt.</summary>
    public decimal CashWithPrepayment => ServerCashSales ?? CashTotal + (DebtPrepaymentsCash ?? 0m);

    /// <summary>То же для безнала: безналичные продажи (со смешанной) плюс предоплата долга безналом.</summary>
    public decimal NonCashWithPrepayment => ServerNonCashSales ?? NonCashTotal + (DebtPrepaymentsNonCash ?? 0m);

    public decimal Discounts { get; init; }
    public decimal BonusRedeemed { get; init; }
    public decimal ReturnsTotal { get; init; }
    public int ReturnsCount { get; init; }

    /// <summary>2026-11-14 (ответ Умара 13.11 вечер, П0-3): возвраты смены, ушедшие в уменьшение долга клиента (<c>returns_debt_offset</c>) и их число (<c>returns_debt_offset_count</c>).
    /// В «ожидаемую наличность» (expected_cash) НЕ входят — деньги из ящика не выдавались. null — старый сервер без поля.</summary>
    public decimal? ReturnsDebtOffset { get; init; }
    public int? ReturnsDebtOffsetCount { get; init; }

    /// <summary>Внесения в ящик (cashflows с source_kind «shift_drawer_inflow»).</summary>
    public decimal Deposits { get; init; }

    /// <summary>Изъятия из ящика (source_kind «shift_drawer_outflow»).</summary>
    public decimal Withdrawals { get; init; }

    public decimal IncomeTotal { get; init; }
    /// <summary>2026-10-01, ТЗ-BE-2026-04 AN-02 (сервер сделал): внесено наличными при продаже в долг,
    /// внесено безналом при продаже в долг, оплата долгов наличными в смене. null — старый сервер.</summary>
    public decimal? DebtPrepaymentsCash { get; init; }
    public decimal? DebtPrepaymentsNonCash { get; init; }
    public decimal? DebtPaymentsCash { get; init; }

    /// <summary>2026-11-28 (ответ Умара 28.11): <c>debt_payments_noncash</c> — оплата долгов безналом в смене (пара к debt_payments_cash; то же, что debt_repaid_noncash). В «в ящике должно быть» не входит.
    /// null — старый сервер без ключа: тогда касса берёт журнал оплат долгов этой кассы, как раньше.</summary>
    public decimal? DebtPaymentsNonCash { get; init; }

    /// <summary>2026-11-28 (ответ Умара): оплата долгов безналом — серверная цифра, если она есть; из двух цифр (сервер и журнал этой кассы) берётся большая: журнал знает и оплаты без связи,
    /// ещё не дошедшие до сервера, а сервер — оплаты с других касс и из программы владельца. Нет ключа — только журнал, как раньше.</summary>
    public decimal DebtPaidNonCash(decimal journal) => DebtPaymentsNonCash is { } server ? Math.Max(server, journal) : journal;

    /// <summary>2026-11-28 (ответ Умара): выдано наличными в этой смене по чекам ДРУГИХ смен (<c>returns_other_shift_cash_out</c>, уменьшает ящик) и вернулось в эту смену
    /// (<c>returns_other_shift_cash_back</c>, увеличивает). null — ключа нет (старый сервер).</summary>
    public decimal? ReturnsOtherShiftCashOut { get; init; }
    public decimal? ReturnsOtherShiftCashBack { get; init; }

    /// <summary>2026-11-28: строки раскладки «в ящике должно быть» как прислал сервер (<c>cash_in_drawer_breakdown</c>: код → сумма со знаком; сумма строк = expected_cash).
    /// Неизвестные коды сохраняются как есть и на расчёт не влияют: касса показывает только строки, которые знает. Пусто — старый сервер.</summary>
    public IReadOnlyList<(string Code, decimal Amount)> DrawerBreakdown { get; init; } = [];

    /// <summary>Код строки раскладки сервера «возвраты по чекам других смен».</summary>
    public const string ReturnsOtherShiftRowCode = "returns_other_shift_cash";

    /// <summary>2026-11-28: «Возвраты по чекам других смен» двумя суммами (обе не отрицательные): выдано из ящика (−) и вернулось в смену (+). Берутся из ключей out/back; нет их — из строки
    /// <see cref="ReturnsOtherShiftRowCode"/> раскладки (сумма со знаком: минус — выдано, плюс — вернулось); ничего нет — (0, 0), строку не показываем.</summary>
    public (decimal Out, decimal Back) ReturnsOtherShiftParts
    {
        get
        {
            if (ReturnsOtherShiftCashOut is not null || ReturnsOtherShiftCashBack is not null)
                return (Math.Abs(ReturnsOtherShiftCashOut ?? 0m), Math.Abs(ReturnsOtherShiftCashBack ?? 0m));
            foreach (var (code, amount) in DrawerBreakdown)
                if (string.Equals(code, ReturnsOtherShiftRowCode, StringComparison.OrdinalIgnoreCase))
                    return amount < 0m ? (-amount, 0m) : (0m, amount);
            return (0m, 0m);
        }
    }

    /// <summary>Те же возвраты по чекам других смен одной суммой со знаком для ящика: вернулось (+) минус выдано (−).</summary>
    public decimal ReturnsOtherShiftNet
    {
        get
        {
            var (paidOut, cameBack) = ReturnsOtherShiftParts;
            return cameBack - paidOut;
        }
    }

    public decimal ExpenseTotal { get; init; }
    public decimal? ExpectedCash { get; init; }

    /// <summary>Пересчитанная кассиром сумма при закрытии; null у открытой смены.</summary>
    public decimal? CountedCash { get; init; }

    public decimal? Difference { get; init; }

    public bool IsOpen => string.Equals(Status, "open", StringComparison.OrdinalIgnoreCase);

    private decimal Get(string key) => ByPayment.TryGetValue(key, out var v) ? v : 0m;

    /// <summary>null — ответ не похож на отчёт смены (старый сервер, ошибка).</summary>
    public static ServerShiftReport? TryParse(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("sales_total", out _))
            return null;

        var byPayment = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        if (e.TryGetProperty("by_payment", out var bp) && bp.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in bp.EnumerateObject())
            {
                if (Dec(p.Value) is { } v)
                    byPayment[p.Name.Trim().ToLowerInvariant()] = v;
            }
        }

        var byCurrency = new Dictionary<string, (decimal AmountCurrency, decimal AmountSom)>(StringComparer.OrdinalIgnoreCase);
        if (e.TryGetProperty("cash_by_currency", out var cbc) && cbc.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in cbc.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Object && Num(p.Value, "amount_currency") is { } inCurrency && Num(p.Value, "amount") is { } inSom)
                    byCurrency[p.Name.Trim().ToUpperInvariant()] = (inCurrency, inSom);
        }

        // 2026-11-28 (ответ Умара): cash_in_drawer_breakdown — [{code, amount}]; строка без кода или суммы пропускается, неизвестный код сохраняется (на счёт не влияет).
        var breakdown = new List<(string Code, decimal Amount)>();
        if (e.TryGetProperty("cash_in_drawer_breakdown", out var cdb) && cdb.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in cdb.EnumerateArray())
                if (row.ValueKind == JsonValueKind.Object && Str(row, "code") is { } rowCode && Num(row, "amount") is { } rowAmount)
                    breakdown.Add((rowCode, rowAmount));
        }

        return new ServerShiftReport
        {
            DrawerBreakdown = breakdown,
            CashByCurrency = byCurrency,
            ShiftId = Str(e, "shift") ?? "",
            Status = Str(e, "status") ?? "",
            CashierId = Str(e, "cashier"),
            OpenedAt = Date(e, "opened_at"),
            ClosedAt = Date(e, "closed_at"),
            OpeningCash = Num(e, "opening_cash"),
            SalesCount = (int)(Num(e, "sales_count") ?? 0m),
            SalesTotal = Num(e, "sales_total") ?? 0m,
            ByPayment = byPayment,
            Discounts = Num(e, "discounts") ?? 0m,
            BonusRedeemed = Num(e, "bonus_redeemed") ?? 0m,
            ReturnsTotal = Num(e, "returns_total") ?? 0m,
            ReturnsCount = (int)(Num(e, "returns_count") ?? 0m),
            ReturnsDebtOffset = Num(e, "returns_debt_offset"),
            ReturnsDebtOffsetCount = Num(e, "returns_debt_offset_count") is { } debtOffsetCount ? (int)debtOffsetCount : null,
            Deposits = Num(e, "deposits") ?? 0m,
            Withdrawals = Num(e, "withdrawals") ?? 0m,
            IncomeTotal = Num(e, "income_total") ?? 0m,
            DebtPrepaymentsCash = Num(e, "debt_prepayments_cash"),
            DebtPrepaymentsNonCash = Num(e, "debt_prepayments_noncash"),
            DebtPaymentsCash = Num(e, "debt_payments_cash"),
            DebtPaymentsNonCash = Num(e, "debt_payments_noncash"),
            ReturnsOtherShiftCashOut = Num(e, "returns_other_shift_cash_out"),
            ReturnsOtherShiftCashBack = Num(e, "returns_other_shift_cash_back"),
            ServerCashSales = Num(e, "cash_sales"),
            ServerNonCashSales = Num(e, "noncash_sales"),
            ExpenseTotal = Num(e, "expense_total") ?? 0m,
            ExpectedCash = Num(e, "expected_cash"),
            CountedCash = Num(e, "counted_cash"),
            Difference = Num(e, "difference"),
        };
    }

    /// <summary>Смена с цифрами этого отчёта: выручка, чеки, наличные/безнал (со смешанной),
    /// долг, приход/расход, ожидаемый и пересчитанный остаток. Номер, кассир, статус и время
    /// остаются от <paramref name="shift"/> — их касса уже знает и показывает по-своему.</summary>
    /// <param name="keepShiftExpected">2026-11-27 (живой проход, A): отчёт сервера, полученный ДО закрытия (окно «Закрыть смену»), — его цифры продаж полные,
    /// а «в ящике должно быть» берётся то, с которым кассир сверял пересчёт (в shift.ExpectedCash), пока сервер не пришлёт отчёт закрытой смены.</param>
    public ShiftModel ApplyTo(ShiftModel shift, bool keepShiftExpected) => keepShiftExpected && shift.ExpectedCash is { } kept
        ? WithExpected(ApplyTo(shift), kept, shift.CashDiff)
        : ApplyTo(shift);

    private static ShiftModel WithExpected(ShiftModel s, decimal expected, decimal? diff) => new()
    {
        Id = s.Id, ShiftNumber = s.ShiftNumber, OpenedAt = s.OpenedAt, ClosedAt = s.ClosedAt, Cashier = s.Cashier, Status = s.Status,
        Revenue = s.Revenue, ClosingCash = s.ClosingCash, OpeningCash = s.OpeningCash, CashSales = s.CashSales, NonCashSales = s.NonCashSales,
        DebtSales = s.DebtSales, SalesCount = s.SalesCount, ExpenseTotal = s.ExpenseTotal, IncomeTotal = s.IncomeTotal,
        ExpectedCash = expected, CashDiff = diff,
    };

    public ShiftModel ApplyTo(ShiftModel shift) => new()
    {
        Id = shift.Id,
        ShiftNumber = shift.ShiftNumber,
        OpenedAt = shift.OpenedAt ?? OpenedAt?.LocalDateTime,
        ClosedAt = shift.ClosedAt ?? ClosedAt?.LocalDateTime,
        Cashier = shift.Cashier,
        Status = shift.Status,
        Revenue = SalesTotal,
        // Пересчитанную сумму при закрытии знает и сервер; пока смена открыта (или закрыта только
        // на кассе и ждёт сервера) — та, что ввёл кассир.
        ClosingCash = CountedCash ?? shift.ClosingCash,
        OpeningCash = OpeningCash ?? shift.OpeningCash,
        // 2026-10-04, стресс-тест (К4): было CashTotal/NonCashTotal — без предоплаты долга, и окно смены
        // показывало «Наличные» 16, а окно закрытия той же смены — 26; выручка не сходилась с нал + безнал +
        // долг ровно на предоплату. Теперь «Наличные» = как у сервера и во всех окнах (с предоплатой), а
        // сама предоплата показывается строкой «в т. ч. предоплата долга» (ShiftDetailsDialog).
        CashSales = CashWithPrepayment,
        NonCashSales = NonCashWithPrepayment,
        DebtSales = Debt,
        SalesCount = SalesCount,
        ExpenseTotal = ExpenseTotal,
        IncomeTotal = IncomeTotal,
        ExpectedCash = ExpectedCash ?? shift.ExpectedCash,
        CashDiff = Difference ?? shift.CashDiff,
    };

    private static string? Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim()
            : null;

    private static decimal? Num(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) ? Dec(v) : null;

    private static decimal? Dec(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Number when v.TryGetDecimal(out var d) => d,
        JsonValueKind.String when decimal.TryParse(v.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) => d,
        _ => null,
    };

    private static DateTimeOffset? Date(JsonElement e, string key) =>
        Str(e, key) is { } text
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? at
            : null;
}
