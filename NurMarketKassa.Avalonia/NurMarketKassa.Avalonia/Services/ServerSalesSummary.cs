using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NurMarketKassa.AvaloniaHost;

namespace NurMarketKassa.Services;

/// <summary>Сводка продаж сервера за период — те же цифры, что у сайта (2026-09-25, «сверяй с
/// вебом»): GET api/main/analytics/market/?tab=sales.
///
/// Возвраты: сайт берёт их из «Документы» → «Возврат продажи» и учитывает возвраты, сделанные
/// где угодно — на сайте, на другой кассе. Локальный журнал кассы знает только свои, поэтому
/// «Продажи» и «Финансы» показывали 0, когда возврат делали на сайте. Списка возвратов у сервера нет.
/// 2026-09-28: теперь есть (GET api/main/pos/returns/, BE-09) — сумма берётся из него.
///
/// Прибыль: сайт считает себестоимость по своим данным о закупках. Касса умножала количество на
/// ТЕКУЩУЮ закупочную цену из каталога (а удалённые товары шли по нулю) — за сентябрь это дало
/// 25,4 % против 30,5 % у сайта даже при полностью загруженных чеках. Поэтому прибыль и маржа
/// берутся отсюда; локальный расчёт остаётся только на случай, когда сервер недоступен.</summary>
public sealed class ServerSalesSummary
{
    private const string SaleReturnDocument = "Возврат продажи";

    public decimal? Returns { get; private init; }
    public decimal? GrossProfit { get; private init; }
    public decimal? MarginPercent { get; private init; }

    /// <summary>2026-09-28, жалоба клиентов «аналитика не похожа на веб, грузится очень долго»:
    /// выручка и число чеков — ровно cards.revenue / cards.transactions сайта. Раньше окна складывали
    /// их сами из списка продаж, который листали по 80 строк и не дальше 60 страниц (4 800 чеков) —
    /// у магазина с сотнями чеков в день «Месяц» обрезался, а загрузка шла десятки секунд.</summary>
    public decimal? Revenue { get; private init; }
    public int? Transactions { get; private init; }

    /// <summary>2026-12-05: сколько в <see cref="Revenue"/> долга по чекам, уже погашенного (в выручке смены «без долга» его нет); 0 — нет.</summary>
    public decimal RepaidDebtInRevenue
    {
        get
        {
            var (cash, mixed, _, nonCash) = Split();
            return Revenue is { } revenue && PaymentTotals.Count > 0 ? PaymentMethodRows.RepaidDebtIncluded(revenue, cash, mixed, nonCash) : 0m;
        }
    }

    /// <summary>2026-11-27: cards.credit_sales_total — «продано в долг целиком» (в выручку не входит; null — сервер не прислал).</summary>
    public decimal? CreditSalesTotal { get; private init; }

    /// <summary>Сумма оплаченных чеков по способу оплаты (charts.payment_methods сайта: cash,
    /// transfer, mixed, mbank…); ключ — в нижнем регистре.</summary>
    public IReadOnlyDictionary<string, decimal> PaymentTotals { get; private init; } = new Dictionary<string, decimal>();

    /// <summary>Выручка по дням (charts.sales_dynamics сайта).</summary>
    public IReadOnlyList<(DateTime Day, decimal Revenue)> ByDay { get; private init; } = Array.Empty<(DateTime, decimal)>();

    /// <summary>Сводка за дни [from; to] включительно; null — сервер недоступен (окно считает само, как раньше).</summary>
    public static async Task<ServerSalesSummary?> FetchAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        try
        {
            // 2026-09-28: список возвратов запрашивается одновременно со сводкой, а не после неё.
            var returnsTask = NurMarketKassa.Services.Api.NurCrmReportsApi.ReturnsTotalsAsync(from.Date, to.Date, ct);
            // 2026-10-06: сводка упала или пустая — возвраты никто не ждёт; их ошибку помечаем просмотренной.
            _ = returnsTask.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            var data = await App.SalesApi.MarketSalesReportAsync(from.Date, to.Date, ct).ConfigureAwait(false);
            if (data.ValueKind != JsonValueKind.Object)
                return null;

            decimal? returns = null;
            if (data.TryGetProperty("tables", out var tables)
                && tables.TryGetProperty("documents", out var docs)
                && docs.ValueKind == JsonValueKind.Array)
            {
                foreach (var doc in docs.EnumerateArray())
                {
                    // 2026-12-24 (аудит владельца №9, п. 7): по коду документа, название — запасной путь (общее правило OwnerReportRules)
                    if (NurMarketKassa.Services.OwnerReportRules.IsSaleReturnDocument(doc)
                        && doc.TryGetProperty("sum", out var sum))
                        returns = Parse(sum);
                }
            }

            decimal? profit = null, margin = null, revenue = null, creditSales = null;
            int? transactions = null;
            if (data.TryGetProperty("cards", out var cards) && cards.ValueKind == JsonValueKind.Object)
            {
                if (cards.TryGetProperty("gross_profit", out var gp))
                    profit = Parse(gp);
                if (cards.TryGetProperty("margin_percent", out var mp))
                    margin = Parse(mp);
                if (cards.TryGetProperty("revenue", out var rv))
                    revenue = Parse(rv);
                if (cards.TryGetProperty("transactions", out var tx) && Parse(tx) is { } txCount)
                    transactions = (int)Math.Round(txCount);
                if (cards.TryGetProperty("credit_sales_total", out var cs))
                    creditSales = Parse(cs);
                // 2026-12-24 (независимый аудит владельца №14, Б-1): нет списка возвратов и строки «Возврат продажи» — cards.returns_total того же ответа,
                // а не журнал этого ПК (у владельца он пустой, и плитка уверенно показывала «0,00 сом» при 1 350 возвратов на сервере)
                if (returns is null && cards.TryGetProperty("returns_total", out var rt))
                    returns = Parse(rt);
            }

            var payments = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var byDay = new List<(DateTime Day, decimal Revenue)>();
            if (data.TryGetProperty("charts", out var charts) && charts.ValueKind == JsonValueKind.Object)
            {
                if (charts.TryGetProperty("payment_methods", out var methods) && methods.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in methods.EnumerateArray())
                    {
                        var key = m.TryGetProperty("method", out var mk) && mk.ValueKind == JsonValueKind.String
                            ? (mk.GetString() ?? "").Trim().ToLowerInvariant()
                            : "";
                        if (m.TryGetProperty("total", out var mt) && Parse(mt) is { } total)
                            payments[key] = payments.TryGetValue(key, out var was) ? was + total : total;
                    }
                }

                if (charts.TryGetProperty("sales_dynamics", out var days) && days.ValueKind == JsonValueKind.Array)
                {
                    foreach (var d in days.EnumerateArray())
                    {
                        if (d.TryGetProperty("date", out var dd) && dd.ValueKind == JsonValueKind.String
                            && DateTime.TryParse(dd.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                            && d.TryGetProperty("value", out var dv) && Parse(dv) is { } value)
                            byDay.Add((day.Date, value));
                    }
                }
            }

            // 2026-09-28 (BE-09): у сервера появился список возвратов — сумма за период из него
            // (сверено: те же число и сумма, что «Документы → Возврат продажи»). Не ответил —
            // остаётся цифра сводной аналитики выше.
            if (await returnsTask.ConfigureAwait(false) is { } listed)
                returns = listed.Sum;

            return new ServerSalesSummary
            {
                Returns = returns,
                GrossProfit = profit,
                MarginPercent = margin,
                Revenue = revenue,
                Transactions = transactions,
                CreditSalesTotal = creditSales,
                PaymentTotals = payments,
                ByDay = byDay,
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сводка продаж с сервера не получена: {ex.Message}", "WARNING");
            return null;
        }
    }

    /// <summary>Раскладка выручки сайта по плиткам окна (2026-09-28): наличные, смешанная, в долг и
    /// безнал = остальное — то же правило, что окна применяли к списку продаж.</summary>
    public (decimal Cash, decimal Mixed, decimal Debt, decimal NonCash) Split()
    {
        decimal cash = 0m, mixed = 0m, debt = 0m, cashless = 0m;
        foreach (var (method, total) in PaymentTotals)
        {
            if (NurMarketKassa.Core.Application.PaymentMethodCode.IsCash(method)) // 2026-12-22: по коду способа, «безнал» — не наличные
                cash += total;
            else if (method is "mixed" or "split")
                mixed += total;
            else if (method == "debt")
                debt += total;
            else
                cashless += total; // 2026-12-04: безналичные и прочие строки — см. PaymentMethodRows.NonCash
        }

        // 2026-10-31 (живой обход, В-5): cards.revenue — «без долга» (наличные + безнал = выручка, проверено на неделе: 4 411 + 1 566,60 = 5 977,60,
        // долг 45,00 лежит отдельно в payment_methods). Раньше долг вычитался из выручки второй раз, и безнал был занижен на сумму долга.
        // 2026-11-27 (живой проход): долговой чек, погашенный потом наличными, входит в выручку и строкой «debt» — его не в безнал
        // (было: наличные 263 + карта 85 + погашенный долг 65 → «Безнал 150»). Расчёт — PaymentMethodRows.NonCash.
        return (cash, mixed, debt, PaymentMethodRows.NonCash(Revenue ?? 0m, cash, mixed, debt, CreditSalesTotal,
            PaymentTotals.Count > 0 ? cashless : null));
    }

    private static decimal? Parse(JsonElement value)
    {
        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}
