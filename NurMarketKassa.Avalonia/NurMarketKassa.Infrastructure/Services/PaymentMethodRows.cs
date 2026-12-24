using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-11-27 (живой проход): разбор строк charts.payment_methods сводной аналитики сервера.</summary>
public static class PaymentMethodRows
{
    /// <summary>Сервер отдаёт способ «debt» двумя строками: долговые чеки, оплаченные потом (входят в выручку «без долга»),
    /// и «продано в долг целиком» (= cards.credit_sales_total, в выручку не входит). Пока строк «debt» больше одной,
    /// убираем ту, что равна credit_sales_total (одну) — иначе «Способы оплаты» показывают «В долг» дважды и итог больше выручки.
    /// Одна строка «debt» не трогается.</summary>
    public static List<(string Method, decimal Count, decimal Total)> DropCreditSalesDuplicate(
        List<(string Method, decimal Count, decimal Total)> methods, decimal creditSalesTotal) // 2026-12-19: decimal вместо double (аудит владельца)
    {
        static bool IsDebt(string? m) => string.Equals(m?.Trim(), "debt", StringComparison.OrdinalIgnoreCase);
        if (creditSalesTotal <= 0 || methods.Count(m => IsDebt(m.Method)) < 2)
            return methods;
        // последняя подходящая: сервер ставит строку «в долг целиком» после остальных способов
        var idx = methods.FindLastIndex(m => IsDebt(m.Method) && Math.Abs(m.Total - creditSalesTotal) < 0.005m);
        if (idx < 0)
            return methods;
        var copy = new List<(string Method, decimal Count, decimal Total)>(methods);
        copy.RemoveAt(idx);
        return copy;
    }

    /// <summary>2026-11-29 (сервер принимает способы «card» и «qr» и присылает их отдельными строками; владелец: «В безнал входит оплата по QR и переводом — не разделяй!»):
    /// строки card, qr и transfer — одной строкой «transfer» (число чеков и суммы складываются, место — первой из них); банки и прочие способы не трогаются.
    /// Сумма всех строк не меняется.</summary>
    public static List<(string Method, decimal Count, decimal Total)> MergeCardQrTransfer(List<(string Method, decimal Count, decimal Total)> methods)
    {
        if (methods.Count(m => NurMarketKassa.Core.Application.PaymentMethodKinds.IsCardQrOrTransfer(m.Method)) < 2)
            return methods;
        var result = new List<(string Method, decimal Count, decimal Total)>();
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
    // 2026-12-04 (живая проверка 1.18.3: «Безнал 40» без единой безналичной оплаты): долг 40, выданный и погашенный в тот же день, — одна строка «debt» в выручке,
    // а credit_sales_total («выдано в долг») при погашении не уменьшается, поэтому «строки долга − credit_sales_total» давали 0 оплаченного долга.
    // Теперь учитываются и сами строки: то, что в выручке не объяснено наличными, смешанной и безналичными строками, — оплаченный долг (не больше строк «debt»).
    /// <param name="cashlessRowsTotal">Сумма строк всех прочих способов (не наличные, не смешанная, не долг); null — не известна, расчёт только по credit_sales_total.</param>
    public static decimal NonCash(decimal revenue, decimal cash, decimal mixed, decimal debtRowsTotal, decimal? creditSalesTotal,
        decimal? cashlessRowsTotal = null)
    {
        var rest = revenue - cash - mixed;
        // старый сервер без credit_sales_total — по нему оплаченную часть долга не знаем
        var paidDebt = creditSalesTotal is { } credit ? Math.Max(0m, debtRowsTotal - Math.Max(0m, credit)) : 0m;
        if (cashlessRowsTotal is { } cashless)
            paidDebt = Math.Max(paidDebt, Math.Clamp(rest - cashless, 0m, Math.Max(0m, debtRowsTotal)));
        return rest - paidDebt;
    }

    // 2026-12-05 (живая проверка: «Выручка (без долга)» в «Сводке» 228,20, а в окне смены под той же подписью 198,20): выручка сервера включает долг по чекам, уже
    // погашенный потом, а «Выручка (без долга)» смены — только деньги, принятые при продаже. Суммы не меняются — где погашенный долг внутри, это написано в подписи.

    /// <summary>Сколько в выручке сервера погашенного долга: выручка − наличные − смешанная − безнал (тем же разбором, что <see cref="NonCash"/>).</summary>
    public static decimal RepaidDebtIncluded(decimal revenue, decimal cash, decimal mixed, decimal nonCash)
    {
        var repaid = revenue - cash - mixed - nonCash;
        return repaid > 0.005m ? repaid : 0m;
    }

    /// <summary>То же по ответу analytics/market/?tab=sales целиком (для «Сводки» и «Итога дня»); нет выручки или строк оплат — 0.</summary>
    public static decimal RepaidDebtIncluded(JsonElement report)
    {
        if (report.ValueKind != JsonValueKind.Object || !report.TryGetProperty("cards", out var cards) || cards.ValueKind != JsonValueKind.Object
            || Number(cards, "revenue") is not { } revenue
            || !report.TryGetProperty("charts", out var charts) || charts.ValueKind != JsonValueKind.Object
            || !charts.TryGetProperty("payment_methods", out var methods) || methods.ValueKind != JsonValueKind.Array)
            return 0m;
        decimal cash = 0m, mixed = 0m, debt = 0m, cashless = 0m;
        var any = false;
        foreach (var row in methods.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || Number(row, "total") is not { } total)
                continue;
            var method = row.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String ? (m.GetString() ?? "").Trim().ToLowerInvariant() : "";
            any = true;
            if (NurMarketKassa.Core.Application.PaymentMethodCode.IsCash(method)) // 2026-12-22: по коду способа, «безнал» — не наличные
                cash += total;
            else if (method is "mixed" or "split")
                mixed += total;
            else if (method == "debt")
                debt += total;
            else
                cashless += total;
        }
        if (!any)
            return 0m;
        return RepaidDebtIncluded(revenue, cash, mixed, NonCash(revenue, cash, mixed, debt, Number(cards, "credit_sales_total"), cashless));
    }

    // 2026-12-05: без сводки сервера «Продажи» и «Финансы» складывают чеки самой кассы, и непогашенный долг сидит в этой сумме, а подпись оставалась «без долга».
    // Формулы не менялись — меняется только подпись.

    /// <summary>Чек из данных самой кассы, в котором может быть непогашенный долг: у него нет статуса сервера и это продажа «в долг» (автономный режим)
    /// либо способ оплаты неизвестен вовсе (локальная история проданных строк, Id «local-…»). Чек сервера всегда со статусом: открытый долг («debt») в выручку не входит.</summary>
    public static bool MayBeOpenDebt(string? status, string? method, string? id) =>
        string.IsNullOrEmpty(status)
        && (string.Equals(method?.Trim(), "debt", StringComparison.OrdinalIgnoreCase)
            || (string.IsNullOrWhiteSpace(method) && id?.StartsWith("local-", StringComparison.Ordinal) == true));

    /// <summary>Подпись плитки выручки: долга внутри нет — <paramref name="withoutDebt"/> (прежняя), есть погашенный или (без сводки сервера)
    /// непогашенный — так и написано.</summary>
    public static string RevenueLabel(decimal repaidDebt, string withoutDebt, bool openDebtInside = false) => openDebtInside
        ? Tr.T("Выручка (с долгом)", "Түшүм (карыз менен)", "Revenue (incl. credit)", "Ciro (veresiye dahil)", "Tushum (qarz bilan)")
        : repaidDebt > 0m
            ? Tr.T("Выручка (с погашенными долгами)", "Түшүм (төлөнгөн карыздар менен)", "Revenue (incl. repaid debt)", "Ciro (ödenen borçlar dahil)", "Tushum (to'langan qarzlar bilan)")
            : withoutDebt;

    /// <summary>То же для плитки числа чеков.</summary>
    public static string ReceiptsLabel(decimal repaidDebt, string withoutDebt, bool openDebtInside = false) => openDebtInside
        ? Tr.T("Чеки (с долгом)", "Чектер (карыз менен)", "Receipts (incl. credit)", "Fişler (veresiye dahil)", "Cheklar (qarz bilan)")
        : repaidDebt > 0m
            ? Tr.T("Чеки (с погашенными долгами)", "Чектер (төлөнгөн карыздар менен)", "Receipts (incl. repaid debt)", "Fişler (ödenen borçlar dahil)", "Cheklar (to'langan qarzlar bilan)")
            : withoutDebt;

    /// <summary>Строка под выручкой: сколько погашенного долга в ней и почему в смене под «Выручкой (без долга)» меньше.</summary>
    public static string RepaidDebtNote(decimal repaidDebt)
    {
        var sum = MoneyText.Som(repaidDebt);
        return Tr.T($"в т.ч. погашенный долг по чекам: {sum} — в «Выручке (без долга)» смены его нет",
            $"анын ичинде чектер боюнча төлөнгөн карыз: {sum} — сменанын «Түшүм (карызсыз)» суммасында ал жок",
            $"incl. repaid receipt debt: {sum} — the shift's “Revenue (excl. debt)” does not include it",
            $"ödenen fiş borcu dahil: {sum} — vardiyanın «Ciro (borç hariç)» tutarında yok",
            $"shu jumladan chek bo'yicha to'langan qarz: {sum} — smenaning «Tushum (qarzsiz)» summasida u yo'q");
    }

    private static decimal? Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v)
        && decimal.TryParse(v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null,
            NumberStyles.Number, CultureInfo.InvariantCulture, out var d)
            ? d
            : null;
}
