using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-12-22 (повторный независимый аудит программы владельца 22.12): чистые правила отчётов владельца — без окон и сети, проверяются тестами.
///  • запасная прибыль «Финансов» (сводка сервера прибыль не дала): «—», когда себестоимость не известна ни у одной строки (нет права видеть закупку,
///    вкладка «Товары» не ответила, чеки не скачались), а не «≈ 0,00» или прибыль, равная выручке; выручка незагруженных чеков в прибыль не входит;
///  • продажи касс по локальной сети в «Сводке»: долговые чеки — не в «Выручку (без долга)», возвраты (сумма меньше нуля) вычитаются, а не считаются чеком;
///  • сигнал продажи в «Сводке» откладывается до конца паузы, а не теряется;
///  • подпись «не загрузилось: …» при частичном сбое «Сводки».</summary>
public static class OwnerReportRules
{
    /// <summary>Строка продаж для запасной прибыли: выручка, себестоимость, себестоимость оценочная (по текущей закупке), себестоимость неизвестна.</summary>
    public readonly record struct ProfitLine(decimal Revenue, decimal Cost, bool Approx = false, bool Unknown = false);

    /// <summary>Итог запасной прибыли. <see cref="Profit"/> null — прибыль неизвестна («—»); <see cref="Approx"/> — «≈».</summary>
    /// <param name="UnknownRevenue">выручка строк без себестоимости (в прибыль не вошла).</param>
    /// <param name="MissingRevenue">выручка периода, которой нет в строках (чеки не скачались, вкладка «Товары» не ответила) — в прибыль не вошла.</param>
    public sealed record FallbackProfitResult(decimal? Profit, decimal? MarginPercent, bool Approx, decimal UnknownRevenue, decimal MissingRevenue);

    /// <summary>Запасная валовая прибыль по строкам. <paramref name="totalRevenue"/> — выручка периода (как на плитке «Выручка»); <paramref name="failedReceipts"/> — чеки, состав которых не загрузился.</summary>
    public static FallbackProfitResult FallbackProfit(decimal totalRevenue, IEnumerable<ProfitLine> lines, int failedReceipts = 0)
    {
        decimal linesRevenue = 0m, knownCost = 0m, unknown = 0m;
        var approx = false;
        foreach (var l in lines)
        {
            linesRevenue += l.Revenue;
            if (l.Unknown)
                unknown += l.Revenue;
            else
                knownCost += l.Cost;
            approx |= l.Approx || l.Unknown;
        }
        // Выручки строк меньше выручки периода больше чем на копейки округления — часть чеков без строк: их выручка в прибыль не входит (себестоимость неизвестна).
        var missing = totalRevenue - linesRevenue;
        if (missing <= Math.Max(1m, totalRevenue * 0.005m))
            missing = 0m;
        var basis = totalRevenue - unknown - missing;
        if (basis <= 0m)
            return new FallbackProfitResult(null, null, true, unknown, missing);
        var profit = basis - knownCost;
        approx |= unknown > 0m || missing > 0m || failedReceipts > 0;
        return new FallbackProfitResult(profit, profit / basis * 100m, approx, unknown, missing);
    }

    /// <summary>2026-12-23 (аудит владельца №3, п. 5): строка сверки «Финансов»: «Валовая» плитки — по оплаченным чекам (отчёт «Продажи», без долга),
    /// «Чистая» — operating_profit отчёта прибылей сервера (с продажами в долг). Расходятся больше чем на 1 сом — объяснить разницу; сходятся или «Чистой» сервера нет — null.</summary>
    public static string? NetReconcileText(decimal gross, decimal expenses, decimal? operatingProfit, decimal? pnlGross)
    {
        if (operatingProfit is not { } op)
            return null;
        var diff = op - (gross - expenses);
        if (Math.Abs(diff) < 1m)
            return null;
        var g = MoneyText.Som(gross - expenses);
        var n = MoneyText.Som(op);
        var d = (diff > 0 ? "+" : "−") + MoneyText.Som(Math.Abs(diff));
        var pg = pnlGross is { } p ? MoneyText.Som(p) : MoneyText.NotANumber;
        return Tr.T(
            $"Сверка: валовая − расходы = {g}, чистая = {n} (разница {d}). Валовая здесь — по оплаченным чекам (без долга), чистая — из отчёта прибылей сервера, где продажи в долг учтены (валовая там {pg}).",
            $"Салыштыруу: дүң пайда − чыгым = {g}, таза = {n} (айырма {d}). Бул жердеги дүң пайда — төлөнгөн чектер боюнча (карызсыз), таза — сервердин пайда отчётунан, анда карызга сатуу эсепке алынган (дүң пайда анда {pg}).",
            $"Check: gross − expenses = {g}, net = {n} (difference {d}). Gross here is from paid receipts (no credit sales); net comes from the server profit report, which includes credit sales (gross there is {pg}).",
            $"Mutabakat: brüt − giderler = {g}, net = {n} (fark {d}). Buradaki brüt ödenmiş fişlere göre (veresiye hariç); net sunucunun kâr raporundan, veresiye satışlar dahil (oradaki brüt {pg}).",
            $"Solishtirish: yalpi − xarajatlar = {g}, sof = {n} (farq {d}). Bu yerdagi yalpi — to'langan cheklar bo'yicha (qarzsiz), sof — server foyda hisobotidan, unda qarzga sotuvlar hisobga olingan (u yerdagi yalpi {pg}).");
    }

    /// <summary>2026-12-23 (аудит владельца №6, п. 3): «Валовая» и «Чистая» на плитках «Финансов» — из ОДНОГО отчёта.</summary>
    /// <param name="Gross">валовая на плитке; null — «—».</param>
    /// <param name="Net">чистая на плитке; null — «—».</param>
    /// <param name="FromPnl">обе цифры из отчёта прибылей сервера (pnl, с продажами в долг).</param>
    /// <param name="Margin">маржа от выручки того же отчёта; null — оставить прежнюю.</param>
    /// <param name="Note">подпись под «Чистой»: «по оплаченным чекам валовая …» или прежняя сверка; null — без подписи.</param>
    /// <param name="MarginRevenue">2026-12-23 (аудит владельца №7, п. 2): выручка, от которой посчитана маржа (pnl, с продажами в долг) — показывается подсказкой у «Маржи»,
    /// чтобы «валовая / выручка» сходилась на экране; null — маржа от выручки плитки.</param>
    public sealed record FinanceProfitTiles(decimal? Gross, decimal? Net, bool FromPnl, decimal? Margin, string? Note, decimal? MarginRevenue = null);

    /// <summary>2026-12-23 (аудит владельца №6, п. 3): было — «Валовая» из отчёта «Продажи» (только оплаченные чеки), «Чистая» — operating_profit pnl (с долгом):
    /// при продажах в долг «Чистая» выходила больше «Валовой». Теперь, если pnl прислал gross_profit, обе плитки из pnl (чистая — operating_profit, иначе валовая − расходы),
    /// а валовая по оплаченным чекам — подписью «из неё оплачено». gross_profit нет — как раньше (валовая продаж) со строкой сверки.</summary>
    public static FinanceProfitTiles FinanceProfit(decimal? salesGross, decimal expenses, decimal? pnlGross, decimal? operatingProfit, decimal? pnlRevenue)
    {
        if (pnlGross is { } pg)
        {
            var net = operatingProfit ?? pg - expenses;
            string? note = null;
            if (salesGross is { } sg && Math.Abs(sg - pg) >= 1m)
                note = Tr.T($"Валовая и чистая — из отчёта прибылей сервера (с продажами в долг). По оплаченным чекам валовая {MoneyText.Som(sg)}.",
                    $"Дүң жана таза пайда — сервердин пайда отчётунан (карызга сатуу менен). Төлөнгөн чектер боюнча дүң пайда {MoneyText.Som(sg)}.",
                    $"Gross and net come from the server profit report (credit sales included). By paid receipts, gross is {MoneyText.Som(sg)}.",
                    $"Brüt ve net sunucunun kâr raporundan (veresiye satışlar dahil). Ödenmiş fişlere göre brüt {MoneyText.Som(sg)}.",
                    $"Yalpi va sof — server foyda hisobotidan (qarzga sotuvlar bilan). To'langan cheklar bo'yicha yalpi {MoneyText.Som(sg)}.");
            var margin = pnlRevenue is > 0m ? pg / pnlRevenue.Value * 100m : (decimal?)null;
            return new FinanceProfitTiles(pg, net, true, margin, note, margin is null ? null : pnlRevenue);
        }
        if (salesGross is not { } gross)
            return new FinanceProfitTiles(null, null, false, null, null);
        return new FinanceProfitTiles(gross, NetProfitCalculator.Net(operatingProfit, gross, expenses), false, null, NetReconcileText(gross, expenses, operatingProfit, null));
    }

    /// <summary>2026-12-23 (аудит владельца №6, п. 8): плитка «Возвраты» «Продаж», когда сервер возвратов не дал: журнал этого ПК пуст или не прочитался — «—»,
    /// есть записи — «≈ … (эта касса)» (не выдаётся за итог магазина).</summary>
    public static string LocalReturnsTileText(decimal? localReturns) => localReturns is { } lr && lr > 0m
        ? "≈ " + MoneyText.Som(lr) + " " + Tr.T("(эта касса)", "(ушул касса)", "(this till)", "(bu kasa)", "(shu kassa)")
        : "—";

    /// <summary>2026-12-24 (независимый аудит владельца №14, Б-1): плитка «Возвраты» «Финансов» — сумма сервера (список возвратов, иначе cards.returns_total);
    /// сервер не дал — журнал этого ПК только как «≈ … (эта касса)», пустой — «—», а не ложный «0,00 сом».</summary>
    public static string FinanceReturnsTileText(decimal? serverReturns, decimal? localReturns) =>
        serverReturns is { } sr ? MoneyText.Som(sr) : LocalReturnsTileText(localReturns);

    /// <summary>2026-12-23 (аудит владельца №6, п. 8): проверка сверки отчётов («Прибыль и деньги» → analytics/reconcile/) сходится.
    /// ok:true — да; разница меньше копейки и без чеков-примеров — да (сервер отдавал ok:false при 0,00); ok:false БЕЗ поля diff — НЕТ (раньше diff ?? 0 давал «сходится»).</summary>
    public static bool ReconcileCheckOk(JsonElement c)
    {
        if (c.ValueKind != JsonValueKind.Object)
            return false;
        if (c.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True)
            return true;
        decimal? diff = c.TryGetProperty("diff", out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.Number when v.TryGetDecimal(out var d) => d,
                JsonValueKind.String when decimal.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
                _ => null,
            }
            : null;
        var zero = diff is { } x ? Math.Abs(x) < 0.01m : !(c.TryGetProperty("ok", out var f) && f.ValueKind == JsonValueKind.False);
        return zero && !(c.TryGetProperty("examples", out var e) && e.ValueKind == JsonValueKind.Array && e.GetArrayLength() > 0);
    }

    /// <summary>2026-12-23 (аудит владельца №7, п. 6): правая часть строки несошедшейся проверки сверки: «разница 12,50»; поля diff нет (или не число) — «разница неизвестна».</summary>
    public static string ReconcileDiffText(JsonElement c)
    {
        decimal? diff = c.ValueKind == JsonValueKind.Object && c.TryGetProperty("diff", out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.Number when v.TryGetDecimal(out var d) => d,
                JsonValueKind.String when decimal.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
                _ => null,
            }
            : null;
        return diff is { } x
            ? Tr.T("разница ", "айырма ", "diff ", "fark ", "farq ") + MoneyText.Amount(x)
            // 2026-12-26 (живая проверка): «разница неизвестна (сервер не прислал сумму)» — техническая фраза; пишем по-простому.
            : Tr.T("не сходится, сумма расхождения неизвестна", "дал келбейт, айырманын суммасы белгисиз", "does not match, the amount of the difference is unknown",
                "tutmuyor, farkın tutarı bilinmiyor", "mos kelmaydi, farq summasi noma'lum");
    }

    /// <summary>2026-12-23 (аудит владельца №6, п. 8): ранг пункта меню для Enter в поиске (меньше — лучше): название начинается с запроса — 0,
    /// слово названия начинается с запроса — 1, название содержит запрос — 2, остальные найденные (по ключевым словам) — 3.</summary>
    public static int NavSearchRank(string title, string query)
    {
        var q = (query ?? "").Trim();
        var t = title ?? "";
        if (q.Length == 0)
            return 3;
        if (t.StartsWith(q, StringComparison.CurrentCultureIgnoreCase))
            return 0;
        if (t.Split(' ', '-', '«', '»', '(', ')').Any(w => w.StartsWith(q, StringComparison.CurrentCultureIgnoreCase)))
            return 1;
        return t.Contains(q, StringComparison.CurrentCultureIgnoreCase) ? 2 : 3;
    }

    /// <summary>Лучший пункт меню для Enter: наименьший ранг, при равенстве — первый по порядку меню; null — пусто.</summary>
    public static T? NavSearchBest<T>(IEnumerable<T> visible, Func<T, string> title, string query) where T : class =>
        visible.Select((x, i) => (x, i, rank: NavSearchRank(title(x), query))).OrderBy(t => t.rank).ThenBy(t => t.i).Select(t => t.x).FirstOrDefault();

    /// <summary>2026-12-23 (аудит владельца №3, удобство): одна подпись «Данные на ЧЧ:мм.» для отчётов владельца.</summary>
    public static string DataAsOf(DateTime at) => Tr.T($"Данные на {at:HH:mm}.", $"Маалымат {at:HH:mm} боюнча.", $"Data as of {at:HH:mm}.", $"Veriler {at:HH:mm} itibarıyla.", $"Ma'lumotlar {at:HH:mm} holatiga.");

    /// <summary>2026-12-23 (аудит владельца №4, п. 3): «Данные на ЧЧ:мм» у «Продаж» — время, когда ФАКТИЧЕСКИ пришла сводка сервера (плитки), а не время пересчёта списка.
    /// Сводка при живом обновлении не пришла (<paramref name="summaryStale"/>) — прежнее время и пометка «сводка не обновилась». Сводки нет вовсе (данные кассы) — время расчёта.</summary>
    public static string SummaryAsOf(DateTime? summaryAt, bool summaryStale, DateTime now) =>
        DataAsOf(summaryAt ?? now) + (summaryAt is not null && summaryStale
            ? " " + Tr.T("Сводка не обновилась — плитки на это время, список чеков новее.", "Жыйынтык жаңыланган жок — плиткалар ушул убакытка, чектердин тизмеси жаңыраак.",
                "The summary did not refresh — the tiles are as of this time, the receipt list is newer.", "Özet yenilenmedi — kutucuklar bu saate ait, fiş listesi daha yeni.",
                "Xulosa yangilanmadi — plitkalar shu vaqtga, cheklar ro'yxati yangiroq.")
            : "");

    /// <summary>2026-12-23 (аудит владельца №4, п. 2): чем считать «Прибыль/Маржу» после живого обновления «Продаж»: сводка сервера дала прибыль — ею;
    /// нет — запасным расчётом по строкам чеков (как при полной загрузке, до 2000 чеков); чеков больше — «—», а не вечное «…».</summary>
    public enum LiveProfitSource { Server, Fallback, Unknown }

    /// <summary>2026-12-23 (аудит владельца №4, п. 10): «Продажи в убыток» показывают карточками первые <paramref name="shown"/> чеков — пометка «показаны первые N из M»
    /// (итоги и Excel — по всем); всё показано — null.</summary>
    public static string? ShownFirstNote(int total, int shown) => total > shown
        ? Tr.T($"Показаны первые {MoneyText.Count(shown)} из {MoneyText.Count(total)} чеков — итоги выше и выгрузка в Excel по всем.",
            $"{MoneyText.Count(total)} чектин алгачкы {MoneyText.Count(shown)} көрсөтүлдү — жогорудагы жыйынтыктар жана Excel бардыгы боюнча.",
            $"Showing the first {MoneyText.Count(shown)} of {MoneyText.Count(total)} receipts — the totals above and the Excel export cover all of them.",
            $"{MoneyText.Count(total)} fişin ilk {MoneyText.Count(shown)} tanesi gösteriliyor — yukarıdaki toplamlar ve Excel tümünü kapsar.",
            $"{MoneyText.Count(total)} ta chekdan birinchi {MoneyText.Count(shown)} tasi ko'rsatildi — yuqoridagi jami va Excel hammasi bo'yicha.")
        : null;

    /// <summary>2026-12-23 (аудит владельца №4, п. 10): выгрузка по журналу кассы при сбое сервера — пометка «НЕПОЛНО» (не весь магазин).</summary>
    public static string LocalJournalIncompleteNote => Tr.T("НЕПОЛНО: сервер не ответил — только журнал этой кассы, чеков других касс здесь нет.",
        "ТОЛУК ЭМЕС: сервер жооп берген жок — ушул кассанын журналы гана, башка кассалардын чектери жок.",
        "INCOMPLETE: the server did not respond — this till's log only, other tills' receipts are missing.",
        "EKSİK: sunucu yanıt vermedi — yalnızca bu kasanın günlüğü, diğer kasaların fişleri yok.",
        "TO'LIQ EMAS: server javob bermadi — faqat shu kassa jurnali, boshqa kassalar cheklari yo'q.");

    public static LiveProfitSource LiveProfit(bool serverProfitKnown, int receipts, int fallbackLimit = 2000) =>
        serverProfitKnown ? LiveProfitSource.Server : receipts <= fallbackLimit ? LiveProfitSource.Fallback : LiveProfitSource.Unknown;

    /// <summary>2026-12-23 (аудит владельца №3, п. 3): ЕДИНОЕ правило себестоимости сервера для отчётов владельца (как <see cref="SaleLineCost"/> в чеке):
    /// cogs = 0 у ПРОДАННОГО товара (количество &gt; 0) — «не посчитано» (null), а не бесплатный товар; null — неизвестно; иначе — как есть.</summary>
    public static decimal? KnownCogs(decimal? cogs, double quantity) => cogs is { } c && (c > 0m || quantity <= 0) ? c : null;

    /// <summary>2026-12-23 (аудит владельца №6, п. 4): строка чека кассы по сети для «Лучших товаров» «Сводки».</summary>
    public readonly record struct LanTopLine(string? ProductId, string Name, decimal Qty, decimal LineTotal);

    /// <summary>Товар для «Лучших товаров»: id (пусто — товар без id, склейка по названию), название, продано, выручка.</summary>
    public sealed record LanTopGroup(string? ProductId, string Name, decimal Sold, decimal Revenue);

    /// <summary>2026-12-23 (аудит владельца №6, п. 4): «Лучшие товары» касс по сети. Было: все чеки (и в долг, и возвраты), склейка по названию — товары с одинаковым
    /// названием сливались, переименованный не совпадал с серверной строкой, а выручка товаров не сходилась с плиткой «Выручка (без долга)» и серверным tab=products
    /// (#0018a: только оплаченные). Теперь — без чеков в долг и возвратов (как <see cref="LanTotals"/>), склейка по id товара; без id — по названию.</summary>
    public static List<LanTopGroup> LanTopProducts(IEnumerable<(decimal Total, string? Method, IEnumerable<LanTopLine> Lines)> sales)
    {
        var acc = new Dictionary<string, LanTopGroup>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var (total, method, lines) in sales)
        {
            if (IsDebtMethod(method) || total < 0m)
                continue;
            foreach (var l in lines)
            {
                var id = (l.ProductId ?? "").Trim();
                var name = (l.Name ?? "").Trim();
                if (id.Length == 0 && name.Length == 0)
                    continue;
                var key = id.Length > 0 ? "id:" + id : "name:" + name;
                if (acc.TryGetValue(key, out var g))
                    acc[key] = g with { Sold = g.Sold + l.Qty, Revenue = g.Revenue + l.LineTotal, Name = g.Name.Length > 0 ? g.Name : name };
                else
                {
                    acc[key] = new LanTopGroup(id.Length > 0 ? id : null, name, l.Qty, l.LineTotal);
                    order.Add(key);
                }
            }
        }
        return order.Select(k => acc[k]).ToList();
    }

    /// <summary>Продажи касс по локальной сети, ещё не видные серверу: что добавить к карточкам «Сводки».</summary>
    /// <param name="Revenue">к «Выручке (без долга)»: оплаченные чеки минус возвраты; долговые чеки не входят.</param>
    /// <param name="Checks">к «Чекам»: оплаченные чеки (не долг и не возврат).</param>
    /// <param name="DebtChecks">чеков в долг (в выручку не вошли).</param>
    /// <param name="Returns">сумма возвратов (вычтена из выручки).</param>
    public readonly record struct LanAddition(decimal Revenue, int Checks, int DebtChecks, decimal Returns);

    public static LanAddition LanTotals(IEnumerable<(decimal Total, string? Method)> sales)
    {
        decimal revenue = 0m, returns = 0m;
        int checks = 0, debt = 0;
        foreach (var (total, method) in sales)
        {
            if (string.Equals((method ?? "").Trim(), "debt", StringComparison.OrdinalIgnoreCase))
            {
                debt++;
                continue;
            }
            revenue += total;
            if (total < 0m)
                returns += -total;
            else
                checks++;
        }
        return new LanAddition(revenue, checks, debt, returns);
    }

    /// <summary>2026-12-24 (независимый аудит владельца №10, п. 6): сколько чеков касс по сети меняют выручку «Сводки» (оплаченные и возвраты, без долга) — от этого числа
    /// «≈» у прибыли и среднего чека. Чеки в долг выручку и чеки не меняют — ложного «≈» от них нет.</summary>
    public static int LanApproxCount(LanAddition add, int lanSales) => Math.Max(0, lanSales - add.DebtChecks);

    /// <summary>2026-12-24 (аудит владельца №12, п. 2): чеки касс по локальной сети за период [<paramref name="from"/>; <paramref name="to"/>] (дни по часам ПК),
    /// которые ещё НЕ на сервере (касса без интернета). «Финансы» их не прибавляют (там только сервер), а «Сводка» прибавляет со «≈» — поэтому «Финансы»
    /// показывают плашку «N чеков касс ещё не на сервере (≈ X сом)», и расхождение со «Сводкой» объяснено. Правило денег — <see cref="LanTotals"/> (без долга, возвраты вычитаются).</summary>
    public static LanAddition LanNotOnServer(IEnumerable<Lan.LanPeerSale> peerSales, DateTime from, DateTime to) =>
        LanTotals(peerSales
            .Where(s => !s.IsOnServer)
            .Where(s => LanSaleDay(s.Sale.CreatedAtUtc, s.Sale.ClockSkewSeconds) is var day && day >= from.Date && day <= to.Date) // 2026-12-24 (аудит владельца №13, п. 8): день — по часам магазина
            .Select(s => (OwnerJsonMoney.FromDouble(s.Sale.Total), (string?)s.Sale.PaymentMethod)));

    /// <summary>2026-12-24 (аудит владельца №13, п. 8): календарный день чека кассы по сети — по часам магазина (часы ПК плюс поправка к серверу, как <see cref="ServerClock.Today"/>
    /// и давность долгов), а не по голым часам ПК: иначе при ушедших часах чек около полуночи попадал в соседний день. Одно правило для «Сводки» и плашки «Финансов».</summary>
    /// <remarks>2026-12-24 (независимый аудит владельца №14, Б-2): поправка часов ПК ВЛАДЕЛЬЦА к чужому чеку не относится — <paramref name="createdAtUtc"/> записан по часам
    /// кассы (часы владельца отстают на 2 ч, чек кассы в 22:30 уходил в «завтра»). Берётся поправка кассы в момент продажи (<see cref="Lan.LanSalePayload.ClockSkewSeconds"/>);
    /// старая касса её не шлёт — время чека как есть, в часовом поясе этого ПК (пояс магазина; так было до №13).</remarks>
    public static DateTime LanSaleDay(DateTime createdAtUtc, double? kassaSkewSeconds = null) =>
        (createdAtUtc.ToLocalTime()
         + (kassaSkewSeconds is { } sec && !double.IsNaN(sec) && !double.IsInfinity(sec) && Math.Abs(sec) < TimeSpan.FromDays(3650).TotalSeconds
             ? TimeSpan.FromSeconds(sec) : TimeSpan.Zero)).Date;

    /// <summary>2026-12-24 (аудит владельца №12, п. 2): текст плашки «Финансов»; null — таких чеков нет.
    /// 2026-12-24 (аудит владельца №13, п. 7): число чеков и сумма согласованы — «≈ X сом» относится к оплаченным чекам (с вычетом возвратов), а чеки в долг названы отдельно
    /// и подписаны «в сумму не входят» (раньше «3 чек. ≈ 2 000» — третий был в долг, и откуда 3, было непонятно).</summary>
    public static string? LanNotOnServerNote(LanAddition add)
    {
        if (add.Checks <= 0 && add.DebtChecks <= 0 && add.Returns <= 0m)
            return null;
        var parts = new List<string>();
        var sum = MoneyText.Som(add.Revenue);
        var n = add.Checks;
        if (n > 0)
            parts.Add(Tr.T($"{n} {Tr.Plural(n, "оплаченный чек", "оплаченных чека", "оплаченных чеков")} ≈ {sum}", $"{n} төлөнгөн чек ≈ {sum}",
                $"{n} paid {Tr.PluralEn(n, "receipt", "receipts")} ≈ {sum}", $"{n} ödenmiş fiş ≈ {sum}", $"{n} ta to'langan chek ≈ {sum}")
                + (add.Returns > 0m ? Tr.T(" (с вычетом возвратов)", " (кайтаруулар чегерилген)", " (net of returns)", " (iadeler düşülmüş)", " (qaytarishlar ayirilgan)") : ""));
        else if (add.Returns > 0m)
            parts.Add(Tr.T($"возвраты ≈ {sum}", $"кайтаруулар ≈ {sum}", $"returns ≈ {sum}", $"iadeler ≈ {sum}", $"qaytarishlar ≈ {sum}"));
        var d = add.DebtChecks;
        if (d > 0)
            parts.Add(Tr.T($"{d} {Tr.Plural(d, "чек", "чека", "чеков")} в долг (в сумму не {Tr.Plural(d, "входит", "входят", "входят")})", $"{d} насыя чек (суммага кирбейт)",
                $"{d} on-credit {Tr.PluralEn(d, "receipt", "receipts")} (not in the amount)", $"{d} veresiye fiş (tutara dahil değil)", $"{d} ta nasiya chek (summaga kirmaydi)"));
        return Tr.T("+ ещё не на сервере (кассы без интернета): ", "+ серверде азырынча жок (интернетсиз кассалар): ", "+ not on the server yet (offline tills): ",
                "+ henüz sunucuda değil (çevrimdışı kasalar): ", "+ hali serverda yo'q (internetsiz kassalar): ")
            + string.Join(Tr.T(" и ", " жана ", " and ", " ve ", " va "), parts)
            + Tr.T(". В «Сводке» уже учтены", ". «Жыйынтыкта» эсептелген", ". Already in the Overview", ". «Özet»te zaten var", ". «Umumiy ko'rinish»da hisobga olingan");
    }

    /// <summary>2026-12-24 (аудит владельца №12, п. 2): подробное пояснение к плашке (подсказка и касание).</summary>
    public static string LanNotOnServerTip() => Tr.T(
        "Кассы без интернета уже продали, но их чеки ещё не дошли до сервера. «Продажи и финансы» показывают только сервер, а «Сводка» прибавляет такие чеки по локальной сети (со знаком «≈») — поэтому выручка в «Сводке» сейчас больше. Когда касса выгрузит чеки, цифры сойдутся.",
        "Интернети жок кассалар сатып койду, бирок алардын чектери серверге жете элек. «Сатуулар жана каржы» серверди гана көрсөтөт, ал эми «Жыйынтык» мындай чектерди жергиликтүү тармак аркылуу кошот («≈» белгиси менен) — ошондуктан «Жыйынтыктагы» түшүм азыр көбүрөөк. Касса чектерди жөнөткөндө сандар дал келет.",
        "Offline tills have already sold, but their receipts have not reached the server yet. “Sales and finance” shows only the server, while the Overview adds such receipts over the local network (marked “≈”), so the Overview revenue is higher for now. Once the till uploads them, the figures will match.",
        "Çevrimdışı kasalar satış yaptı ama fişleri henüz sunucuya ulaşmadı. «Satışlar ve finans» yalnızca sunucuyu gösterir, «Özet» ise bu fişleri yerel ağ üzerinden ekler («≈» ile) — bu yüzden «Özet»teki ciro şu an daha yüksek. Kasa fişleri yükleyince rakamlar eşitlenir.",
        "Internetsiz kassalar allaqachon sotdi, lekin cheklari hali serverga yetmadi. «Sotuvlar va moliya» faqat serverni ko'rsatadi, «Umumiy ko'rinish» esa bunday cheklarni mahalliy tarmoq orqali qo'shadi («≈» bilan) — shuning uchun u yerdagi tushum hozir ko'proq. Kassa cheklarni yuklaganda raqamlar mos keladi.");

    /// <summary>2026-12-24 (аудит владельца №12, п. 10): прогноз плана на месяц. Раньше сегодняшний день считался целым (продано / номер дня × дней в месяце) —
    /// утром 1-го числа карточка писала «Отстаём», хотя день только начался. Теперь прошедшие дни = полные дни + доля сегодняшнего:
    /// по вчерашним чекам к этому часу (<paramref name="todayShare"/>); доли нет — сегодня не считается (1-го числа — целым днём, делить не на что).</summary>
    public static decimal PlanForecast(decimal sold, int dayNo, int daysInMonth, double? todayShare)
    {
        var full = Math.Max(0, dayNo - 1);
        decimal elapsed = todayShare is { } s && double.IsFinite(s)
            ? full + (decimal)Math.Clamp(s, 0.0, 1.0)
            : full > 0 ? full : 1m;
        elapsed = Math.Max(elapsed, 0.25m); // до открытия магазина доля ≈ 0 — не делим на ноль и не раздуваем прогноз
        return sold / elapsed * daysInMonth;
    }

    /// <summary>2026-12-23 (аудит владельца №5, п. 3): чек в долг — тем же правилом, что в <see cref="LanTotals"/>.</summary>
    public static bool IsDebtMethod(string? method) => string.Equals((method ?? "").Trim(), "debt", StringComparison.OrdinalIgnoreCase);

    /// <summary>2026-12-23 (аудит владельца №5, п. 3): добавка касс по сети к графику «Сводки» по дням — то же правило, что у плитки «Выручка (без долга)»
    /// (<see cref="LanTotals"/>): чеки в долг не входят, возвраты вычитаются. Иначе график и плитка за один день расходились на сумму долга.</summary>
    public static Dictionary<DateTime, decimal> LanDailyRevenue(IEnumerable<(DateTime LocalDate, decimal Total, string? Method)> sales)
    {
        var res = new Dictionary<DateTime, decimal>();
        foreach (var (date, total, method) in sales)
        {
            if (IsDebtMethod(method))
                continue;
            res[date.Date] = (res.TryGetValue(date.Date, out var v) ? v : 0m) + total;
        }
        return res;
    }

    /// <summary>2026-12-23 (аудит владельца №7, п. 1): какие продажи касс по локальной сети добавить к отчёту сервера — ОДНО правило для живой связи и без неё
    /// (как остатки ленты, LanStockAdjuster). Было при связи: «касса ещё не сообщила, что выгрузила» (IsOnServer) — чек, который сервер уже посчитал, а сообщение
    /// по сети ещё не дошло, попадал в «Выручку» и «Чеки» второй раз; а чек, выгруженный ПОСЛЕ начала загрузки отчёта, пропадал. Теперь: не добавляется, если
    /// до начала загрузки отчёта точно было известно, что сервер его учитывает (<see cref="Lan.LanPeerSale.KnownOnServerSinceUtc"/>), или его id сервера уже есть
    /// среди строк отчёта (<paramref name="reportSaleIds"/> — «Последние продажи»). Отчёта нет (<paramref name="hasBase"/> false) — добавляются все.</summary>
    public static List<Lan.LanPeerSale> LanSalesToAdd(IEnumerable<Lan.LanPeerSale> peerSales, bool hasBase, DateTime fetchStartedUtc, ICollection<string>? reportSaleIds = null) =>
        peerSales.Where(s => !(hasBase
            && ((s.KnownOnServerSinceUtc is { } known && known <= fetchStartedUtc)
                || (reportSaleIds is { Count: > 0 } && s.Sale.ServerSaleId is { Length: > 0 } id && reportSaleIds.Contains(id)))))
            .ToList();

    /// <summary>2026-12-23 (аудит владельца №8, дизайн п. 2): сумма строки со знаком действия («− » вычесть / «+ » прибавить). Отрицательная сумма — знак переворачивается
    /// («− » и −123 → «+ 123 сом»), а не «− −123». null — «—» без знака.</summary>
    public static string SignedMoney(string sign, decimal? value)
    {
        if (value is not { } v)
            return MoneyText.NotANumber;
        if (v >= 0m)
            return sign + MoneyText.Som(v);
        var flipped = sign.TrimStart().StartsWith('−') || sign.TrimStart().StartsWith('-') ? "+ " : "− ";
        return flipped + MoneyText.Som(-v);
    }

    /// <summary>2026-12-23 (аудит владельца №8, деньги п. 2): есть чек кассы по сети, о выгрузке которого узнали ПОСЛЕ начала загрузки отчёта, и его id сервера нет
    /// среди строк отчёта — неизвестно, посчитал ли его отчёт (выгружен во время загрузки). Такой чек нельзя держать в «Выручке» до следующего планового обновления
    /// (за неделю — до 2 минут): «Сводка» сразу перечитывает отчёт с сервера, и после этого чек отсекается правилом «известно до начала загрузки» (<see cref="LanSalesToAdd"/>).</summary>
    public static bool LanNeedsServerRecheck(IEnumerable<Lan.LanPeerSale> peerSales, bool hasBase, DateTime fetchStartedUtc, ICollection<string>? reportSaleIds = null) =>
        hasBase && peerSales.Any(s => s.KnownOnServerSinceUtc is { } known && known > fetchStartedUtc
            && !(reportSaleIds is { Count: > 0 } && s.Sale.ServerSaleId is { Length: > 0 } id && reportSaleIds.Contains(id)));

    /// <summary>2026-12-23 (аудит владельца №7, п. 4): средний чек «Сводки» — с сервера (avg_check, как в «Финансах» и на сайте). Клиент пересчитывает его
    /// (выручка / чеки) только когда к отчёту добавлены чеки касс без интернета (<paramref name="lanSales"/> &gt; 0) — тогда «≈». Сервер поле не прислал — выручка / чеки сервера.</summary>
    public static (decimal Value, bool Approx) SummaryAvgCheck(decimal? serverAvg, decimal revenue, decimal checks, int lanSales)
    {
        if (lanSales > 0)
            return (checks > 0 ? revenue / checks : 0m, true);
        return (serverAvg ?? (checks > 0 ? revenue / checks : 0m), false);
    }

    /// <summary>2026-12-23 (аудит владельца №7, п. 9): подпись группы в тёмной колонке меню (ширина ~80 точек): длинная подпись из нескольких слов — в две строки
    /// по пробелу, ближайшему к середине («Bosh\nsahifa», «Web\nsitesi»); короткая или из одного слова — как есть (одно длинное слово уменьшается целиком, без «…»).</summary>
    public static string RailLabelText(string? title, int maxOneLine = 9)
    {
        var t = (title ?? "").Trim();
        if (t.Length <= maxOneLine || !t.Contains(' '))
            return t;
        var mid = t.Length / 2;
        var best = -1;
        for (var i = 0; i < t.Length; i++)
            if (t[i] == ' ' && (best < 0 || Math.Abs(i - mid) < Math.Abs(best - mid)))
                best = i;
        return t[..best].TrimEnd() + "\n" + t[(best + 1)..].TrimStart();
    }

    /// <summary>Через сколько обновить «Сводку» по сигналу продажи: пауза <paramref name="gate"/> после прошлого обновления ещё идёт — ждать её конца; прошла — сразу (0).</summary>
    public static TimeSpan SignalRefreshDelay(DateTime lastStartedUtc, DateTime nowUtc, TimeSpan gate)
    {
        var left = gate - (nowUtc - lastStartedUtc);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>Подпись под временем обновления «Сводки», когда часть запросов не ответила (а свежий отчёт показан); всё пришло — null.</summary>
    public static string? OverviewMissingText(bool compare, bool chart, bool recent, bool returns)
    {
        var parts = new List<string>();
        if (compare)
            parts.Add(Tr.T("сравнение с прошлым периодом", "мурунку мезгил менен салыштыруу", "comparison with the previous period", "önceki dönemle karşılaştırma", "oldingi davr bilan taqqoslash"));
        if (chart)
            parts.Add(Tr.T("график", "график", "chart", "grafik", "grafik"));
        if (recent)
            parts.Add(Tr.T("последние продажи", "акыркы сатуулар", "recent sales", "son satışlar", "so'nggi sotuvlar"));
        if (returns)
            parts.Add(Tr.T("возвраты", "кайтаруулар", "returns", "iadeler", "qaytarishlar"));
        if (parts.Count == 0)
            return null;
        return Tr.T("не загрузилось: ", "жүктөлгөн жок: ", "not loaded: ", "yüklenmedi: ", "yuklanmadi: ") + string.Join(", ", parts);
    }

    /// <summary>2026-12-24 (аудит владельца №9, п. 7): строка таблицы «Документы» отчёта продаж — это «Возврат продажи»? Сначала по коду/типу документа с сервера
    /// (code / type / kind / doc_type / slug: sale_return, pos_sale_return, return_sale, refund…), незнакомый код или его нет — по названию (раньше только по русскому
    /// «Возврат продажи»: переименуй сервер документ или переведи — возвраты молча стали бы 0).</summary>
    public static bool IsSaleReturnDocument(JsonElement doc)
    {
        if (doc.ValueKind != JsonValueKind.Object)
            return false;
        foreach (var key in new[] { "code", "type", "kind", "doc_type", "document_type", "slug" })
        {
            if (!doc.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetString()))
                continue;
            var code = v.GetString()!.Trim().ToLowerInvariant().Replace('-', '_');
            if (code is "sale_return" or "sales_return" or "pos_sale_return" or "return_sale" or "sale_refund" or "refund" or "customer_return")
                return true;
        }
        // кода нет или он незнакомый — запасной путь по названию (как было), чтобы не потерять возвраты
        var name = doc.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? (n.GetString() ?? "").Trim() : "";
        return name.Equals("Возврат продажи", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Возврат продаж", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Сатууну кайтаруу", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Sale return", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Sales return", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Satış iadesi", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Sotuvni qaytarish", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>2026-12-24 (аудит владельца №9, п. 5): «Долги» рисуют карточками не больше <paramref name="shown"/> клиентов — подпись «показаны первые N из M»
    /// (итог «Вам должны» сверху — по всем); всё показано — null.</summary>
    public static string? DebtorsShownNote(int total, int shown) => total > shown
        ? Tr.T($"Показаны первые {MoneyText.Count(shown)} из {MoneyText.Count(total)} клиентов — итог выше по всем. Уточните поиском.",
            $"{MoneyText.Count(total)} кардардын алгачкы {MoneyText.Count(shown)} көрсөтүлдү — жогорудагы жыйынтык бардыгы боюнча. Издөө менен тактаңыз.",
            $"Showing the first {MoneyText.Count(shown)} of {MoneyText.Count(total)} customers — the total above covers all of them. Narrow it down with search.",
            $"{MoneyText.Count(total)} müşterinin ilk {MoneyText.Count(shown)} tanesi gösteriliyor — yukarıdaki toplam tümünü kapsar. Aramayla daraltın.",
            $"{MoneyText.Count(total)} ta mijozdan birinchi {MoneyText.Count(shown)} tasi ko'rsatildi — yuqoridagi jami hammasi bo'yicha. Qidiruv bilan aniqlang.")
        : null;

    /// <summary>2026-12-24 (независимый аудит владельца №14, Б-3): какая доля вчерашней выручки набралась к <paramref name="timeOfDay"/> (по вчерашним чекам:
    /// время и сумма). null — чеков нет или сумма не положительная: сравнивать с целым днём и так и подписать.</summary>
    public static decimal? ShareByTimeOfDay(IEnumerable<(TimeSpan At, double Total)> sales, TimeSpan timeOfDay)
    {
        var list = sales.ToList();
        var total = list.Sum(x => OwnerJsonMoney.FromDouble(x.Total));
        if (total <= 0m)
            return null;
        return list.Where(x => x.At <= timeOfDay).Sum(x => OwnerJsonMoney.FromDouble(x.Total)) / total;
    }

    /// <summary>2026-12-24 (независимый аудит владельца №15, п. 5): ниже этой доли вчерашней выручки к этому часу сравнение «к этому часу» не показываем.</summary>
    public const decimal SameTimeMinShare = 0.10m;

    /// <summary>2026-12-24 (аудит владельца №15, п. 5): меньше стольких вчерашних чеков к этому часу — сравнение с целым днём.</summary>
    public const int SameTimeMinChecks = 3;

    /// <summary>2026-12-24 (независимый аудит владельца №15, п. 5): доля для сравнения «вчера к этому часу» — только если к этому часу вчера набралось не меньше 10 % вчерашней
    /// выручки и не меньше 3 чеков. Иначе null — сравнивать с целым вчерашним днём и так и писать (в 08:30 один вчерашний чек на 50 сом давал «на 3900% больше»).</summary>
    public static decimal? SameTimeShare(IEnumerable<(TimeSpan At, double Total)> sales, TimeSpan timeOfDay)
    {
        var list = sales as IReadOnlyCollection<(TimeSpan At, double Total)> ?? sales.ToList();
        if (list.Count(x => x.At <= timeOfDay) < SameTimeMinChecks)
            return null;
        return ShareByTimeOfDay(list, timeOfDay) is { } share && share >= SameTimeMinShare ? share : null;
    }

    /// <summary>2026-12-24 (независимый аудит владельца №15, п. 5): входит ли чек в выручку по статусу сервера — как у сайта: без статуса, оплаченный, частично возвращённый.
    /// Продажа в долг до оплаты (debt) и отменённая — нет. Одно правило для «Финансов» (SaleItem.CountsAsRevenue) и вчерашних чеков сравнения «к этому часу».</summary>
    public static bool StatusCountsAsRevenue(string? status) =>
        string.IsNullOrEmpty(status)
        || string.Equals(status, "paid", StringComparison.OrdinalIgnoreCase)
        || string.Equals(status, "partially_returned", StringComparison.OrdinalIgnoreCase);

    /// <summary>2026-12-24 (независимый аудит владельца №14, Б-3): сравнение в текстовой сводке «Финансов» («, это на N% больше, чем …»). <paramref name="period"/> 0 — день:
    /// <paramref name="sameTime"/> true — вчера к этому же часу, false — явно «вчера за весь день» (неполный сегодняшний день с полным вчерашним без пометки вводил
    /// в заблуждение: в 11:00 «на 80% меньше»). 1 — неделя, 2 — месяц. Разница меньше 0,5 % — «столько же», а не «на 0% больше». Нет прошлой выручки — null.</summary>
    public static string? SummaryCompareText(decimal current, decimal? previous, int period, bool sameTime)
    {
        if (previous is not { } prevValue || prevValue <= 0m)
            return null;
        var label = period switch
        {
            1 => Tr.T("за прошлую неделю", "өткөн жумага", "the previous week", "geçen haftaya", "oldingi haftaga"),
            2 => Tr.T("за прошлый месяц", "өткөн айга", "the previous month", "geçen aya", "oldingi oyga"),
            _ when sameTime => Tr.T("вчера к этому часу", "кечээ ушул саатка чейинкиге", "yesterday by this time", "dünün bu saatine", "kechaning shu vaqtigacha bo'lganiga"),
            // 2026-12-24 (независимый аудит владельца №15, п. 9): en/tr — естественно («yesterday's full day», «dünkü günün tamamına»), было «all of yesterday»
            _ => Tr.T("вчера за весь день", "кечээки толук күнгө", "yesterday's full day", "dünkü günün tamamına", "kechagi butun kunga"),
        };
        var prev = MoneyText.SomWhole(prevValue).Replace(" " + MoneyText.Currency, "");
        var changePercent = (current - prevValue) / prevValue * 100m;
        if (Math.Abs(changePercent) < 0.5m)
            return Tr.T($", столько же, сколько {label} ({prev} сом)",
                $", {label} ({prev} сом) караганда өзгөрүү жок",
                $", the same as {label} ({prev} som)",
                $", {label} göre değişiklik yok ({prev} som)",
                $", bu {label} ({prev} so'm) nisbatan o'zgarishsiz");
        var up = changePercent > 0m;
        var pct = Math.Abs(changePercent).ToString("F0", CultureInfo.InvariantCulture);
        return Tr.T($", это на {pct}% {(up ? "больше" : "меньше")}, чем {label} ({prev} сом)",
            $", бул {label} ({prev} сом) караганда {pct}% {(up ? "көп" : "аз")}",
            $", {(up ? "up" : "down")} {pct}% on {label} ({prev} som)",
            $", {label} göre %{pct} {(up ? "daha fazla" : "daha az")} ({prev} som)",
            $", bu {label} ({prev} so'm) nisbatan {pct}% {(up ? "ko'p" : "kam")}");
    }
}
