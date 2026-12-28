using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

#nullable disable

namespace NurMarketKassa.AvaloniaHost.Views
{
    /// <summary>2026-10-20, живой аудит владельца (КРИТИЧНО): «Аналитика» за октябрь показывала чистую прибыль +588 428
    /// (= валовой), а «Прибыль и деньги» — −466 643: расходы здесь брались из изъятий денежного ящика ЭТОГО компьютера
    /// (у программы владельца их нет — 0), а не из расходов NurCRM (зарплата 50 000 + прочие 1 005 071). Теперь расходы
    /// и чистая прибыль — из того же отчёта сервера, что «Прибыль и деньги» (GET api/main/analytics/pnl/: opex.total,
    /// operating_profit). Сервер не ответил — как раньше, изъятия из кассы, с подписью, что это только изъятия.</summary>
    public partial class FinanceWindow
    {
        /// <summary>Расходы периода с сервера: всего, зарплата, прочее (остальные статьи), чистая прибыль сервера.</summary>
        /// <param name="Deposits">2026-11-26: внесения в кассу за период с сервера (shift_drawer_inflow); 0 — не было или сервер не ответил. Не выручка и не расход.</param>
        /// <param name="Revenue">2026-12-23 (аудит владельца №6, п. 3): выручка pnl — маржа от валовой того же отчёта.</param>
        private sealed record ServerExpenses(decimal Total, decimal Salaries, decimal Other, decimal? OperatingProfit, decimal? GrossProfit, decimal Deposits = 0m, decimal? Revenue = null);

        private ServerExpenses _serverExpenses;
        /// <summary>Отчёт расходов запрошен, ответа ещё нет — в плитках «…».</summary>
        private bool _expensesPending;
        /// <summary>Последняя показанная валовая прибыль — чистая пересчитывается, когда придут расходы.</summary>
        private decimal? _shownGross;
        private bool _shownGrossApprox;

        private async Task ApplyServerExpensesAsync(Task<ServerExpenses> task, CancellationToken ct)
        {
            ServerExpenses result = null;
            try
            {
                result = await task.ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Аналитика: расходы не применены: {ex.Message}", "WARNING");
            }
            if (ct.IsCancellationRequested)
                return;
            if (result is null)
            {
                // 2026-12-23 (аудит владельца №7, п. 10): запасной путь — изъятия ящика этого ПК; SQLite читается в фоне, а не в ShowExpenses на UI-потоке
                var (opsFrom, opsTo) = (_displayFrom, _displayTo);
                var ops = await Task.Run(() => CashOperationsForPeriod(opsFrom, opsTo)).ConfigureAwait(true);
                _cashOpsCache = (opsFrom, opsTo, ops);
                if (ct.IsCancellationRequested)
                    return;
            }
            _serverExpenses = result;
            _expensesPending = false;
            ShowExpenses(_shownGross, _shownGrossApprox);
        }

        private static async Task<ServerExpenses> FetchServerExpensesAsync(DateTime from, DateTime to, CancellationToken ct)
        {
            try
            {
                var query = new Dictionary<string, string>
                {
                    ["date_from"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["date_to"] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                };
                var api = App.GetRequiredService<NurMarketApiClient>();
                // 2026-11-26 («при внесении и изъятии на аналитике покажется только изъятие, а внесение исчезает»): внесения в кассу за период — тем же заходом,
                // параллельно отчёту pnl. Сбой этого запроса (null) плитку не ломает — просто без строки про внесения.
                var depositsTask = CashArticles.DepositsByArticleAsync(api, from, to, ct);
                var data = await PnlCache.GetAsync(api, query, ct) // 2026-12-23 (аудит владельца №6, п. 2): общий кэш pnl на 60 с
                    .ConfigureAwait(true);
                if (data is not { ValueKind: JsonValueKind.Object } d
                    || !d.TryGetProperty("opex", out var opex) || opex.ValueKind != JsonValueKind.Object
                    || PnlNum(opex, "total") is not { } total)
                    return null;
                var salaries = PnlNum(opex, "salaries") ?? 0m;
                var deposits = await depositsTask.ConfigureAwait(true);
                return new ServerExpenses(total, salaries, total - salaries, PnlNum(d, "operating_profit"), PnlNum(d, "gross_profit"),
                    deposits is null ? 0m : (decimal)deposits.Sum(x => x.Amount), PnlNum(d, "revenue"));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Аналитика: расходы с сервера (pnl) не получены: {ex.Message}", "WARNING");
                return null;
            }
        }

        /// <summary>2026-10-20, аудит владельца («Сезонность» по неполной истории кассы с 16.09): выручка последних 12 месяцев
        /// с сервера — те же карточки, что «Сводка» за месяц (analytics/market/summary/ одним запросом; не знает адреса —
        /// отчёт на каждый месяц, по 3 одновременно). Индекс — номер месяца (0 = январь); null — за месяц ответа нет;
        /// весь результат null — сервер не ответил совсем (остаются столбики по истории кассы).</summary>
        private static async Task<decimal?[]> FetchServerMonthTotalsAsync(DateTime today, CancellationToken ct)
        {
            var ranges = new List<(DateTime From, DateTime To)>();
            var monthStart = new DateTime(today.Year, today.Month, 1);
            for (var back = 11; back >= 0; back--)
            {
                var start = monthStart.AddMonths(-back);
                ranges.Add((start, back == 0 ? today.Date : start.AddMonths(1).AddDays(-1)));
            }

            var result = new decimal?[12];
            try
            {
                if (await App.SalesApi.MarketSummaryCardsAsync(ranges, ct).ConfigureAwait(true) is { } cards && cards.Count == ranges.Count)
                {
                    for (var i = 0; i < ranges.Count; i++)
                        result[ranges[i].From.Month - 1] = PnlNum(cards[i], "revenue");
                    return result;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Сезонность: итоги месяцев одним запросом не получены ({ex.Message}) — по отчёту на месяц.", "WARNING");
            }

            using var gate = new SemaphoreSlim(3);
            var any = false;
            var tasks = ranges.Select(async r =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(true);
                try
                {
                    var report = await App.SalesApi.MarketSalesReportAsync(r.From, r.To, ct).ConfigureAwait(true);
                    if (report.ValueKind == JsonValueKind.Object && report.TryGetProperty("cards", out var c) && PnlNum(c, "revenue") is { } rev)
                    {
                        result[r.From.Month - 1] = rev;
                        any = true;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"Сезонность: выручка за {r.From:MM.yyyy} не получена: {ex.Message}", "WARNING");
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();
            await Task.WhenAll(tasks).ConfigureAwait(true);
            return any ? result : null;
        }

        /// <summary>2026-12-26 (живая проверка владельца: «не работает сезонность»): товары за каждый из 12 последних месяцев с сервера
        /// (вкладка «Товары» сайта — все проданные товары месяца). null у месяца — сервер не ответил; null целиком — не ответил ни за один.</summary>
        // 2026-12-28: 12 запросов по месяцам — не при каждом открытии вкладки: ответ на тот же день и аккаунт хранится 10 минут
        private static (string Key, DateTime At, List<(DateTime MonthStart, IReadOnlyList<AnalyticsReportData.ServerFigures.Product> Products)> Data)? _seasonProductsCache;

        private static async Task<List<(DateTime MonthStart, IReadOnlyList<AnalyticsReportData.ServerFigures.Product> Products)>> FetchServerMonthProductsAsync(DateTime today, CancellationToken ct)
        {
            var cacheKey = (NurMarketKassa.Services.UserPreferences.Instance.LastDataAccountKey ?? "") + "|" + today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (_seasonProductsCache is { } cached && cached.Key == cacheKey && DateTime.UtcNow - cached.At < TimeSpan.FromMinutes(10))
                return cached.Data;
            var monthStart = new DateTime(today.Year, today.Month, 1);
            var result = new List<(DateTime MonthStart, IReadOnlyList<AnalyticsReportData.ServerFigures.Product> Products)>();
            using var gate = new SemaphoreSlim(3);
            var any = false;
            // 2026-12-28 (повторный аудит владельца): текущий месяц не входит в расчёт (не закончился) — берём его и ещё 12 полных, иначе колонка этого месяца у товаров всегда пуста
            var tasks = Enumerable.Range(0, 13).Select(async back =>
            {
                var start = monthStart.AddMonths(-back);
                var end = back == 0 ? today.Date : start.AddMonths(1).AddDays(-1);
                IReadOnlyList<AnalyticsReportData.ServerFigures.Product> products = null;
                await gate.WaitAsync(ct).ConfigureAwait(true);
                try
                {
                    var figures = await AnalyticsReportData.ServerFigures.FetchAsync(App.SalesApi, start, end, false, ct).ConfigureAwait(true);
                    products = figures?.Products;
                    if (products != null)
                        any = true;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"Сезонность: товары за {start:MM.yyyy} не получены: {ex.Message}", "WARNING");
                }
                finally
                {
                    gate.Release();
                }
                return (start, products);
            }).ToList();
            foreach (var r in await Task.WhenAll(tasks).ConfigureAwait(true))
                result.Add(r);
            if (result.Count == 13 && result.All(r => r.Products != null))
                _seasonProductsCache = (cacheKey, DateTime.UtcNow, result); // неполный ответ не запоминаем — повторим при следующем открытии
            return any ? result : null;
        }

        private static decimal? PnlNum(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v))
                return null;
            var text = v.ValueKind switch
            {
                JsonValueKind.Number => v.GetRawText(),
                JsonValueKind.String => v.GetString(),
                _ => null,
            };
            return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var r) ? r : null;
        }

        /// <summary>2026-12-23 (аудит владельца №7, п. 2): подписи плиток валовой и маржи — из какого отчёта цифра. Валовая из отчёта прибылей (pnl) включает продажи в долг,
        /// а «Выручка (без долга)» рядом — нет: так и подписано, а у «Маржи» подсказкой — от какой выручки она посчитана (валовая / эта выручка сходится на экране).</summary>
        private void ApplyGrossSource(NurMarketKassa.Services.OwnerReportRules.FinanceProfitTiles tiles)
        {
            var withDebt = tiles.FromPnl;
            var grossLabel = withDebt
                ? Tr.T("Валовая прибыль (с долгом)", "Дүң пайда (карыз менен)", "Gross profit (incl. credit)", "Brüt kâr (veresiye dahil)", "Yalpi foyda (qarz bilan)")
                // 2026-12-24 (аудит владельца №12, п. 5): обе валовые подписаны всегда — эта (сводка сервера tab=sales или оплаченные чеки) без долга, как «Валовая (без долга)» в «Сводке»
                : Tr.T("Валовая прибыль (без долга)", "Дүң пайда (карызсыз)", "Gross profit (excl. credit)", "Brüt kâr (veresiyesiz)", "Yalpi foyda (qarzsiz)");
            if (NetProfitLabel != null)
            {
                NetProfitLabel.Text = grossLabel + NurMarketKassa.AvaloniaHost.Views.Controls.HintButton.InfoMark; // 2026-12-24 (аудит №10, п. 3; №12, п. 5): «ⓘ» — пояснение по касанию
                // 2026-12-23 (аудит владельца №8, п. 8): эта валовая — главная за период; почему «Сводка» показывает меньше
                Avalonia.Controls.ToolTip.SetTip(NetProfitLabel, withDebt ? Tr.T(
                    "Главная валовая за период: из отчёта прибылей, с продажами в долг. В «Сводке» — «Валовая (без долга)» только по оплаченным чекам, поэтому там меньше.",
                    "Мезгилдин негизги дүң пайдасы: пайда отчётунан, карызга сатуулар менен. «Жыйынтыкта» — төлөнгөн чектер боюнча гана «Дүң пайда (карызсыз)», ошондуктан ал жерде азыраак.",
                    "The main gross profit for the period: from the profit report, including credit sales. “Overview” shows “Gross (excl. debt)” on paid receipts only, so it is smaller there.",
                    "Dönemin ana brüt kârı: kâr raporundan, veresiye satışlar dahil. «Özet»te yalnızca ödenmiş fişlerle «Brüt kâr (borç hariç)» gösterilir, bu yüzden orada daha küçüktür.",
                    "Davrning asosiy yalpi foydasi: foyda hisobotidan, qarzga sotuvlar bilan. «Xulosa»da faqat to'langan cheklar bo'yicha «Yalpi foyda (qarzsiz)», shuning uchun u yerda kamroq.") : Tr.T(
                    // 2026-12-24 (аудит владельца №12, п. 5): пояснение и для валовой без долга
                    "Валовая по оплаченным чекам, без продаж в долг — та же, что «Валовая (без долга)» в «Сводке». Продажи в долг войдут, когда отчёт прибылей сервера ответит (подпись станет «с долгом»).",
                    "Төлөнгөн чектер боюнча дүң пайда, карызга сатуусуз — «Жыйынтыктагы» «Дүң пайда (карызсыз)» менен бирдей. Карызга сатуулар сервердин пайда отчёту жооп бергенде кошулат (жазуу «карыз менен» болот).",
                    "Gross profit on paid receipts, without credit sales — the same as “Gross (excl. debt)” in the Overview. Credit sales are included once the server profit report answers (the label then says “incl. credit”).",
                    "Ödenmiş fişlerle brüt kâr, veresiye satışlar hariç — «Özet»teki «Brüt kâr (borç hariç)» ile aynı. Sunucunun kâr raporu yanıt verince veresiye satışlar da girer (etiket «veresiye dahil» olur).",
                    "To'langan cheklar bo'yicha yalpi foyda, qarzga sotuvlarsiz — «Umumiy ko'rinish»dagi «Yalpi foyda (qarzsiz)» bilan bir xil. Server foyda hisoboti javob berganda qarzga sotuvlar ham kiradi (yozuv «qarz bilan» bo'ladi)."));
            }
            if (_anProfitLabel != null)
                _anProfitLabel.Text = grossLabel;
            if (MarginPercentLabel != null)
                MarginPercentLabel.Text = withDebt
                    ? Tr.T("Маржа % (с долгом)", "Маржа % (карыз менен)", "Margin % (incl. credit)", "Kâr marjı % (veresiye dahil)", "Marja % (qarz bilan)")
                    : Tr.T("Маржа %", "Маржа %", "Margin %", "Kâr marjı %", "Marja %");
            if (MarginPercentText != null)
                Avalonia.Controls.ToolTip.SetTip(MarginPercentText, tiles.MarginRevenue is { } rev
                    ? Tr.T($"Маржа = валовая / выручка отчёта прибылей сервера с продажами в долг ({MoneyText.Som(rev)}), а не «Выручка (без долга)» выше.",
                        $"Маржа = дүң пайда / сервердин пайда отчётундагы карызга сатуу менен түшүм ({MoneyText.Som(rev)}), жогорудагы «Түшүм (карызсыз)» эмес.",
                        $"Margin = gross / revenue of the server profit report including credit sales ({MoneyText.Som(rev)}), not “Revenue (excl. credit)” above.",
                        $"Marj = brüt / sunucu kâr raporunun veresiye dahil cirosu ({MoneyText.Som(rev)}), yukarıdaki «Ciro (veresiyesiz)» değil.",
                        $"Marja = yalpi / server foyda hisobotining qarzga sotuvlar bilan tushumi ({MoneyText.Som(rev)}), yuqoridagi «Tushum (qarzsiz)» emas.")
                    : null);
        }

        /// <summary>Плитки «Расходы» и «Чистая прибыль». grossProfit — уже показанная «Валовая прибыль» окна.</summary>
        /// <param name="grossProfit">2026-12-22 (повторный аудит 22.12, п. 2): null — валовая неизвестна, тогда и «Чистая» «—» (было «0 − расходы» красным); approx — «≈».</param>
        private void ShowExpenses(decimal? grossProfit, bool approx = false)
        {
            _shownGross = grossProfit;
            _shownGrossApprox = approx;
            if (_expensesPending)
            {
                if (ExpensesText != null)
                    ExpensesText.Text = "…";
                if (ExpensesBreakdownText != null)
                    ExpensesBreakdownText.Text = Tr.T("загружаю расходы NurCRM…", "NurCRM чыгымдары жүктөлүүдө…", "loading NurCRM expenses…",
                        "NurCRM giderleri yükleniyor…", "NurCRM xarajatlari yuklanmoqda…");
                if (ProfitAfterExpensesText != null)
                    ProfitAfterExpensesText.Text = "…";
                return;
            }

            decimal expenses;
            string breakdown;
            if (_serverExpenses is { } srv)
            {
                expenses = srv.Total;
                breakdown = srv.Total <= 0m
                    ? Tr.T("расходов в NurCRM нет", "NurCRMде чыгым жок", "no expenses in NurCRM", "NurCRM'de gider yok", "NurCRMda xarajat yo'q")
                    // 2026-12-23 (аудит владельца №5, дизайн): деньги — общим форматом MoneyText.Som, а не в культуре Windows (:N2)
                    : Tr.T($"зарплата {MoneyText.Som(srv.Salaries)} · прочие {MoneyText.Som(srv.Other)} (NurCRM)",
                        $"эмгек акы {MoneyText.Som(srv.Salaries)} · башка {MoneyText.Som(srv.Other)} (NurCRM)",
                        $"salaries {MoneyText.Som(srv.Salaries)} · other {MoneyText.Som(srv.Other)} (NurCRM)",
                        $"maaşlar {MoneyText.Som(srv.Salaries)} · diğer {MoneyText.Som(srv.Other)} (NurCRM)",
                        $"ish haqi {MoneyText.Som(srv.Salaries)} · boshqa {MoneyText.Som(srv.Other)} (NurCRM)");
                // 2026-11-26: изъятие уже внутри «прочих» (расход сервера), а внесение раньше не показывалось нигде — теперь отдельной подписью (не выручка и не расход).
                if (srv.Deposits > 0m)
                    breakdown += "\n" + Tr.T($"внесено в кассу: {MoneyText.Som(srv.Deposits)}", $"кассага салынды: {MoneyText.Som(srv.Deposits)}", $"put into the till: {MoneyText.Som(srv.Deposits)}",
                        $"kasaya konan: {MoneyText.Som(srv.Deposits)}", $"kassaga kiritildi: {MoneyText.Som(srv.Deposits)}");
            }
            else
            {
                // Сервер не ответил — как раньше: деньги, вынутые из кассы этого компьютера (честно подписано).
                var (deposits, withdrawals) = CashOperationsShown(); // 2026-12-23 (аудит №7, п. 10): из фонового кэша
                expenses = withdrawals;
                breakdown = Tr.T("расходы NurCRM не получены — показаны только изъятия из кассы этого компьютера",
                        "NurCRM чыгымдары алынган жок — ушул компьютердин кассасынан алынганы гана көрсөтүлдү",
                        "NurCRM expenses not received — only cash taken out of this computer's till is shown",
                        "NurCRM giderleri alınamadı — yalnızca bu bilgisayarın kasasından alınan para gösteriliyor",
                        "NurCRM xarajatlari olinmadi — faqat shu kompyuter kassasidan olingan pul ko'rsatildi")
                    + (deposits > 0m
                        ? "; " + Tr.T($"внесено: {MoneyText.Som(deposits)}", $"салынды: {MoneyText.Som(deposits)}", $"cash in: {MoneyText.Som(deposits)}", $"para girişi: {MoneyText.Som(deposits)}", $"kiritildi: {MoneyText.Som(deposits)}")
                        : "");
            }

            if (ExpensesText != null)
                ExpensesText.Text = MoneyText.Som(expenses); // 2026-12-23 (аудит владельца №3, дизайн): один формат денег (MoneyText)
            if (ExpensesBreakdownText != null)
                ExpensesBreakdownText.Text = breakdown;
            if (ProfitAfterExpensesText != null)
            {
                // 2026-11-06: В2 Л4-14 — чистая прибыль одна на все экраны: есть operating_profit сервера (analytics/pnl) — берём его (как «Прибыль и деньги»,
                // «Инвестиции», «Зарплата от прибыли»), иначе валовая − расходы; правило живёт в NetProfitCalculator.
                // 2026-12-23 (аудит владельца №6, п. 3): pnl прислал gross_profit — «Валовая» и «Чистая» обе из него (иначе при долге чистая выходила больше валовой);
                // валовая по оплаченным чекам — подписью. Нет gross_profit — как раньше, со строкой сверки (аудит №3, п. 5).
                // 2026-12-23 (аудит владельца №7, п. 3): сводка «Продажи» прибыль не дала (grossProfit null), а pnl прислал валовую — «Чистая» из pnl, а не «—»
                var tiles = NurMarketKassa.Services.OwnerReportRules.FinanceProfit(grossProfit, expenses, _serverExpenses?.GrossProfit, _serverExpenses?.OperatingProfit, _serverExpenses?.Revenue);
                ApplyGrossSource(tiles);
                if (!tiles.FromPnl && grossProfit is null)
                {
                    ProfitAfterExpensesText.Text = "—";
                    MarkLoss(ProfitAfterExpensesText, false);
                    if (NetReconcileText != null)
                        NetReconcileText.IsVisible = false;
                    return;
                }
                var net = tiles.Net ?? 0m;
                if (tiles.FromPnl && NetProfitText != null && tiles.Gross is { } pg)
                {
                    NetProfitText.Text = MoneyText.Som(pg);
                    MarkLoss(NetProfitText, pg < 0);
                    Avalonia.Controls.ToolTip.SetTip(NetProfitText, null);
                    if (MarginPercentText != null)
                        MarginPercentText.Text = tiles.Margin is { } m ? $"{m:F1}%" : "—"; // 2026-12-23 (аудит №7, п. 2): маржа — только от выручки того же отчёта
                    // 2026-12-23 (аудит владельца №7, п. 2): одна валовая на раздел — и плитка «Аналитики» из того же отчёта
                    if (_anProfit != null)
                    {
                        _anProfit.Text = MoneyText.Som(pg);
                        _anProfit.Classes.Set("danger", pg < 0);
                    }
                }
                ProfitAfterExpensesText.Text = (!tiles.FromPnl && approx && _serverExpenses?.OperatingProfit is null ? "≈ " : "") + MoneyText.Som(net);
                MarkLoss(ProfitAfterExpensesText, net < 0);
                if (NetReconcileText != null)
                {
                    NetReconcileText.Text = tiles.Note ?? "";
                    NetReconcileText.IsVisible = tiles.Note is not null;
                }
            }
        }
    }
}
