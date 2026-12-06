using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-11-27 (живой проход, A — деньги): из чего строится Z-отчёт сразу после закрытия смены (вынесено из MainWindow.ShowShiftClosedReport, чтобы проверять тестом).
/// Живой случай: сервер не ответил на закрытие за 3 с, касса закрыла смену у себя, а Z собрался из журнала кассы — выручка 423 вместо 1 189,75, «Остаток долга 65» (долг уже оплачен),
/// «Корректировка +838,98». При этом окно «Закрыть смену» уже держало полные итоги сервера (список смен и отчёт смены). Порядок теперь такой:
/// 1) ответ самого закрытия (fresh) — как раньше, отчёт окончательный;
/// 2) нет ответа, смена серверная, а итоги сервера до закрытия есть — цифры из них (отчёт смены сервера применяет окно Z), отчёт помечен «предварительный»
///    и сам обновится, когда сервер отдаст отчёт закрытой смены;
/// 3) ничего с сервера нет — данные кассы (LocalShiftTotals + журналы смены в окне), тоже с пометкой; остаток долга при оплатах долга в смене неизвестен (null), а не «долг целиком».</summary>
public static class ShiftClosedReportBuilder
{
    public sealed record Result(ShiftModel Shift, ServerShiftReport? PreCloseReport, bool Provisional, bool LocalReport);

    public static bool IsServerShift(string? id) =>
        !string.IsNullOrWhiteSpace(id) && !id.StartsWith("offline-", StringComparison.OrdinalIgnoreCase);

    /// <summary>2026-12-05 (X без ответа сервера: автономный режим и таймаут давали выручку 0): открытая смена по данным кассы — продажи из LocalShiftTotals,
    /// долги, внесения и возвраты — из журналов смены. Итоги сервера из памяти (<paramref name="before"/>) берутся, только если чеков в них больше, чем помнит касса.</summary>
    /// <param name="drawerCash">«Касса:» в шапке (EffectiveShiftCashBalance, уже с поправками ExchangeCashCorrections); null — неизвестна.</param>
    public static ShiftModel BuildOpen(string shiftId, ShiftBalanceHelper.ShiftTotals? before, LocalShiftTotals.Result? local, DateTime? openedAt, string cashier, decimal? drawerCash)
    {
        var useLocal = local is not null && local.SalesCount >= (before?.SalesCount ?? 0);
        var events = ShiftEventsStore.TotalsForShift(shiftId);
        var debtPaidCash = (decimal)events.GetValueOrDefault(ShiftEventsStore.KindDebtPayment);
        var debtPaid = debtPaidCash + (decimal)events.GetValueOrDefault(ShiftEventsStore.KindDebtPaymentNonCash);
        var cashSales = useLocal ? local!.CashSales : before?.CashSales;
        var opening = before?.OpeningCash;
        if (opening is null && drawerCash is { } drawer)
        {
            // Начальная сумма без сервера — обратным счётом от «Касса:» по общей формуле (как у Z после закрытия без связи).
            var (deposits, withdrawals) = ShiftCashOperationsStore.SumsForShift(shiftId);
            var cashReturns = ShiftEventsStore.ListForShift(shiftId, ShiftEventsStore.KindReturn)
                .Sum(e => (decimal)(CloseShiftDialog.ParseNote(e.Note, "cash") ?? e.Amount));
            var derived = drawer - ((cashSales ?? 0m) + debtPaidCash + deposits - withdrawals - cashReturns);
            if (derived >= 0m)
                opening = derived;
        }

        return new ShiftModel
        {
            Id = shiftId,
            ShiftNumber = shiftId,
            OpenedAt = openedAt,
            Cashier = cashier,
            Status = "Активна", // 2026-10-27 (Н-12): один признак статуса с ShiftHistoryService (ShiftModel.IsActive), иначе значок серый
            Revenue = (useLocal ? local!.TotalSales : before?.TotalSales) ?? 0m,
            OpeningCash = opening,
            CashSales = cashSales,
            NonCashSales = useLocal ? local!.NonCashSales : before?.NonCashSales,
            DebtSales = useLocal ? debtPaid > 0.005m ? null : local!.DebtSales : before?.DebtSales, // долг могли погасить в этой же смене — без сервера остаток неизвестен
            SalesCount = useLocal ? local!.SalesCount : before?.SalesCount,
            ExpenseTotal = useLocal ? null : before?.ExpenseTotal,
            IncomeTotal = useLocal ? null : before?.IncomeTotal,
            // Окно X прибавляет поправки само (ShiftDetailsDialog.ServerExpectedWithFix) — здесь они вычитаются.
            ExpectedCash = drawerCash - ExchangeCashCorrections.ForShift(shiftId),
        };
    }

    /// <param name="expectedForReport">«В ящике должно быть» из окна закрытия уже БЕЗ поправок ExchangeCashCorrections (окно Z прибавит их само).</param>
    /// <param name="localDebtPaid">Оплаты долгов в смене по журналу кассы (наличные + безнал) — только для запасного пути 3.</param>
    public static Result Build(string? shiftId, ShiftBalanceHelper.ShiftTotals? before, CashShiftClosingTotals? fresh, ServerShiftReport? preCloseReport,
        LocalShiftTotals.Result? local, DateTime? openedAt, DateTime closedAt, string cashier, decimal actualClosingCash, decimal? expectedForReport,
        decimal? localOpening, decimal localDebtPaid)
    {
        var serverShift = IsServerShift(shiftId);
        // Отчёт сервера другой смены (касса успела сменить смену) не подставляем.
        if (preCloseReport is not null && !string.IsNullOrWhiteSpace(preCloseReport.ShiftId) && !string.Equals(preCloseReport.ShiftId, shiftId, StringComparison.OrdinalIgnoreCase))
            preCloseReport = null;
        // code-review 27.11: только отчёт смены сервера, полученный окном закрытия; снимок списка смен (before) мог устареть без связи — им цифры продаж не подменяем.
        var hasServerBefore = fresh is null && serverShift && preCloseReport is not null;
        var useLocal = fresh is null && !hasServerBefore && local is not null;

        decimal? debt;
        if (fresh is not null)
            debt = fresh.DebtSales ?? before?.DebtSales;
        else if (hasServerBefore)
            debt = preCloseReport?.Debt ?? before?.DebtSales;
        else if (useLocal)
            debt = localDebtPaid > 0.005m ? null : local!.DebtSales; // долг могли погасить в этой же смене — без сервера остаток неизвестен
        else
            debt = before?.DebtSales;

        var shift = new ShiftModel
        {
            Id = shiftId ?? "",
            ShiftNumber = shiftId ?? "",
            OpenedAt = openedAt,
            ClosedAt = closedAt,
            Cashier = cashier,
            Status = "Закрыта",
            Revenue = fresh?.TotalSales ?? (useLocal ? local!.TotalSales : null as decimal?) ?? before?.TotalSales ?? 0m,
            ClosingCash = actualClosingCash,
            OpeningCash = fresh?.OpeningCash ?? before?.OpeningCash ?? preCloseReport?.OpeningCash ?? (useLocal ? localOpening : null as decimal?),
            CashSales = fresh?.CashSales ?? (useLocal ? local!.CashSales : null as decimal?) ?? before?.CashSales,
            NonCashSales = fresh?.NonCashSales ?? (useLocal ? local!.NonCashSales : null as decimal?) ?? before?.NonCashSales,
            DebtSales = debt,
            SalesCount = fresh?.SalesCount ?? (useLocal ? local!.SalesCount : null as int?) ?? before?.SalesCount,
            // Расход и приход — с сервера (см. MainWindow.ShowShiftClosedReport).
            ExpenseTotal = before?.ExpenseTotal,
            IncomeTotal = before?.IncomeTotal,
            ExpectedCash = expectedForReport,
        };
        var provisional = fresh is null && serverShift;
        return new Result(shift, hasServerBefore ? preCloseReport : null, provisional, useLocal);
    }
}
