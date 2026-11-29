using System.Globalization;
using NurMarketKassa.Models;

namespace NurMarketKassa.Services;

/// <summary>2026-11-28 (владелец по фото Z-отчёта клиента 23.11: «В чеке нет, сколько безналичной оплаты было! В отчётах смены и вообще в отчётах»):
/// блок оплат X/Z-отчёта смены — выручка без долга, наличные, безналичные с разбивкой по способам (by_payment сервера), смешанная оплата одной понятной
/// строкой у наличных и у безнала, предоплата долга, продажи в долг и остаток долга. Только вывод: цифры берутся из ShiftModel и отчёта смены сервера,
/// ничего не пересчитывается и не записывается. На бумаге строки «… сом» выравниваются вправо и отступы не видны, поэтому каждая подпись понятна сама по себе.
/// Выручка (без долга) = наличные + безналичные (ShiftModel.RevenueNoDebt); смешанная и предоплата уже внутри этих сумм.</summary>
public static class ShiftPaymentReportLines
{
    private static string Som => Tr.T("сом", "сом", "som", "som", "so'm");

    private static string Money(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture) + " " + Som;

    /// <summary>Безнал по способам из by_payment сервера: всё, кроме наличных, смешанной и долга (transfer, card, mbank, …), с суммой больше нуля.
    /// Пусто — сервер разбивки не прислал (или безнала не было).</summary>
    public static IReadOnlyList<(string Key, decimal Amount)> NonCashMethods(ServerShiftReport? server)
    {
        if (server is null)
            return [];
        // 2026-11-29 (ответ Умара: сервер присылает card и qr отдельными ключами by_payment; владелец: «В безнал входит оплата по QR и переводом — не разделяй!»):
        // card, qr и transfer — одна строка «карта/QR/перевод» (суммы складываются); банки (mbank, optima …) — как были. Итог безнала от этого не меняется.
        return server.ByPayment
            .Where(p => p.Key is not ("cash" or "mixed_cash" or "mixed_card" or "debt") && p.Value > 0.005m)
            .GroupBy(p => NurMarketKassa.Core.Application.PaymentMethodKinds.ReportKey(p.Key))
            .Select(g => (Key: g.Key, Amount: g.Sum(p => p.Value)))
            .OrderByDescending(p => p.Amount)
            .ToList();
    }

    /// <summary>Способ оплаты словами. Касса отправляет любой безнал (карта терминалом, QR банка, перевод) одним способом «transfer» — поэтому одна подпись;
    /// card и qr от других устройств (2026-11-29) подписываются так же — отдельных «Карта» и «QR» в отчётах нет.</summary>
    public static string MethodLabel(string key) => NurMarketKassa.Core.Application.PaymentMethodKinds.ReportKey(key) switch
    {
        "transfer" => Tr.T("карта/QR/перевод", "карта/QR/которуу", "card/QR/transfer", "kart/QR/havale", "karta/QR/o'tkazma"), // коротко: строка с суммой влезает в 32 знака ленты 58 мм
        "mbank" => "MBank",
        "offset" => Tr.T("зачёт", "эсепке алуу", "offset", "mahsup", "hisobga olish"),
        "bonus" or "bonuses" => Tr.T("бонусы", "бонустар", "bonuses", "bonuslar", "bonuslar"),
        "" => "—",
        var other => char.ToUpperInvariant(other[0]) + other[1..],
    };

    /// <summary>Строки блока оплат (без «Чеков» и без возвратов). <paramref name="server"/> — отчёт смены сервера или null (данные кассы / список смен).</summary>
    public static List<string> Build(ShiftModel shift, ServerShiftReport? server)
    {
        var lines = new List<string>
        {
            $"{Tr.T("Выручка (без долга)", "Түшүм (карызсыз)", "Revenue (excl. debt)", "Ciro (borçsuz)", "Tushum (qarzsiz)")}: {Money(shift.RevenueNoDebt)}",
        };

        if (shift.CashSales is { } cash)
        {
            lines.Add($"  {Tr.T("наличные", "накталай", "cash", "nakit", "naqd")}: {Money(cash)}");
            if (server is { MixedCash: > 0m })
                lines.Add($"    {Tr.T("смешанная (нал.)", "аралаш (накт.)", "mixed (cash part)", "karışık (nakit kısmı)", "aralash (naqd qismi)")}: {Money(server.MixedCash)}");
            // 2026-11-21 («Базар», модуль «Валюты»): сколько валюты наличными в ящике; её сомы уже входят в «наличные».
            if (server is { CashByCurrency.Count: > 0 })
                foreach (var (code, sums) in server.CashByCurrency)
                    lines.Add($"    {Tr.T("в т.ч. валюта", "анын ичинде валюта", "incl. currency", "döviz dahil", "shu jumladan valyuta")} {code}: {sums.AmountCurrency.ToString("0.##", CultureInfo.InvariantCulture)} ({Money(sums.AmountSom)})");
            if (server is { DebtPrepaymentsCash: > 0m })
                lines.Add($"    {Tr.T("предоплата долга (нал.)", "карыз алдын ала (накт.)", "debt prepayment (cash)", "borç ön ödemesi (nakit)", "qarz oldindan (naqd)")}: {Money(server.DebtPrepaymentsCash!.Value)}");
        }

        // Безнал: нет данных — честно «нет данных», а не 0 (старые смены, список смен без поля noncash_sales).
        if (shift.NonCashSales is { } nonCash)
        {
            lines.Add($"  {Tr.T("безналичные", "накталай эмес", "non-cash", "nakitsiz", "naqd emas")}: {Money(nonCash)}");
            AddNonCashBreakdown(lines, nonCash, server);
        }
        else
            lines.Add($"  {Tr.T("безналичные", "накталай эмес", "non-cash", "nakitsiz", "naqd emas")}: {NoData}");

        if (shift.CreditSales > 0m)
            lines.Add($"{Tr.T("Продажи в долг", "Карызга сатуулар", "Credit sales", "Veresiye satışlar", "Qarzga sotuvlar")}: {Money(shift.CreditSales)}");
        if (shift.DebtSales is { } debt)
            lines.Add($"  {Tr.T("долг (остаток)", "карыз (калдык)", "debt (balance)", "borç (bakiye)", "qarz (qoldiq)")}: {Money(debt)}");
        return lines;
    }

    public static string NoData => Tr.T("нет данных", "маалымат жок", "no data", "veri yok", "ma'lumot yo'q");

    /// <summary>Разбивка безнала: способы by_payment, безналичная часть смешанной, предоплата долга безналом и остаток «прочий безнал», если части не сходятся
    /// с суммой. Печатается, только когда частей хотя бы две (одна часть равна самой сумме — строка ничего не добавила бы).</summary>
    private static void AddNonCashBreakdown(List<string> lines, decimal nonCash, ServerShiftReport? server)
    {
        if (server is null)
            return;
        var parts = new List<(string Label, decimal Amount)>();
        foreach (var (key, amount) in NonCashMethods(server))
            parts.Add((MethodLabel(key), amount));
        if (server.MixedCard > 0m)
            parts.Add((Tr.T("смешанная (безнал)", "аралаш (накт. эмес)", "mixed (non-cash part)", "karışık (nakitsiz kısmı)", "aralash (naqdsiz qismi)"), server.MixedCard));
        if (server.DebtPrepaymentsNonCash is > 0m)
            parts.Add((Tr.T("предоплата долга (безнал)", "карыз алдын ала (накт. эмес)", "debt prepayment (non-cash)", "borç ön ödemesi (nakitsiz)", "qarz oldindan (naqdsiz)"), server.DebtPrepaymentsNonCash.Value));
        var rest = nonCash - parts.Sum(p => p.Amount);
        if (parts.Count > 0 && rest > 0.005m)
            parts.Add((Tr.T("прочий безнал", "башка накталай эмес", "other non-cash", "diğer nakitsiz", "boshqa naqdsiz"), rest));
        if (parts.Count < 2)
            return;
        foreach (var (label, amount) in parts)
            lines.Add($"    {label}: {Money(amount)}");
    }
}
