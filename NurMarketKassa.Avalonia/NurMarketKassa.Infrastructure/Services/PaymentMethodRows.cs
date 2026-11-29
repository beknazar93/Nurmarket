namespace NurMarketKassa.Services;

/// <summary>2026-11-27 (живой проход): разбор строк charts.payment_methods сводной аналитики сервера.</summary>
public static class PaymentMethodRows
{
    /// <summary>Сервер отдаёт способ «debt» двумя строками: долговые чеки, оплаченные потом (входят в выручку «без долга»),
    /// и «продано в долг целиком» (= cards.credit_sales_total, в выручку не входит). Пока строк «debt» больше одной,
    /// убираем ту, что равна credit_sales_total (одну) — иначе «Способы оплаты» показывают «В долг» дважды и итог больше выручки.
    /// Одна строка «debt» не трогается.</summary>
    public static List<(string Method, double Count, double Total)> DropCreditSalesDuplicate(
        List<(string Method, double Count, double Total)> methods, double creditSalesTotal)
    {
        static bool IsDebt(string? m) => string.Equals(m?.Trim(), "debt", StringComparison.OrdinalIgnoreCase);
        if (creditSalesTotal <= 0 || methods.Count(m => IsDebt(m.Method)) < 2)
            return methods;
        // последняя подходящая: сервер ставит строку «в долг целиком» после остальных способов
        var idx = methods.FindLastIndex(m => IsDebt(m.Method) && Math.Abs(m.Total - creditSalesTotal) < 0.005);
        if (idx < 0)
            return methods;
        var copy = new List<(string Method, double Count, double Total)>(methods);
        copy.RemoveAt(idx);
        return copy;
    }

    /// <summary>2026-11-29 (сервер принимает способы «card» и «qr» и присылает их отдельными строками; владелец: «В безнал входит оплата по QR и переводом — не разделяй!»):
    /// строки card, qr и transfer — одной строкой «transfer» (число чеков и суммы складываются, место — первой из них); банки и прочие способы не трогаются.
    /// Сумма всех строк не меняется.</summary>
    public static List<(string Method, double Count, double Total)> MergeCardQrTransfer(List<(string Method, double Count, double Total)> methods)
    {
        if (methods.Count(m => NurMarketKassa.Core.Application.PaymentMethodKinds.IsCardQrOrTransfer(m.Method)) < 2)
            return methods;
        var result = new List<(string Method, double Count, double Total)>();
        var at = -1;
        foreach (var m in methods)
        {
            if (!NurMarketKassa.Core.Application.PaymentMethodKinds.IsCardQrOrTransfer(m.Method))
            {
                result.Add(m);
                continue;
            }
            if (at < 0)
            {
                at = result.Count;
                result.Add(("transfer", m.Count, m.Total));
            }
            else
                result[at] = ("transfer", result[at].Count + m.Count, result[at].Total + m.Total);
        }
        return result;
    }

    /// <summary>Безнал «Продаж и финансов» = выручка − наличные − смешанная − оплаченные потом долговые чеки.
    /// Оплаченная часть долга = все строки «debt» − credit_sales_total (то, что ещё «в долг целиком», в выручку не входит).
    /// Раньше безнал = выручка − наличные − смешанная: долговой чек, погашенный наличными, попадал в безнал (85 → 150).</summary>
    public static decimal NonCash(decimal revenue, decimal cash, decimal mixed, decimal debtRowsTotal, decimal? creditSalesTotal)
    {
        // старый сервер без credit_sales_total — как раньше (не знаем, какая часть долга оплачена)
        if (creditSalesTotal is not { } credit)
            return revenue - cash - mixed;
        var paidDebt = Math.Max(0m, debtRowsTotal - Math.Max(0m, credit));
        return revenue - cash - mixed - paidDebt;
    }
}
