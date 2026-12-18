using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-17 (аудит 16–17.12, «Сумма чека на сервере другая»): откуда взялась разница между итогом окна оплаты и итогом серверной корзины.
/// Сравнивает строки кассы (как их считает правило сервера: цена 2 знака × количество 3 знака, весовая — вниз до шага весов, минус скидка строки) со строками, которые отдал сервер,
/// и называет строку и разницу. Если сервер строк не отдал (или их число другое) — называет разницу и что считала касса (подытог, скидки). Полная разбивка — для журнала.
/// Только объяснение: суммы чека и решение «проводить / не проводить» не меняет.
/// </summary>
public static class CheckoutTotalExplainer
{
    /// <summary>Строка, на которой касса и сервер разошлись: <see cref="Kassa"/> — сумма строки по кассе, <see cref="Server"/> — по серверу.</summary>
    public sealed record LineDiff(int Index, string Name, decimal Kassa, decimal Server)
    {
        public decimal Difference => Server - Kassa;
    }

    public sealed record Explanation(IReadOnlyList<LineDiff> Lines, bool ServerHasLines, bool LineCountDiffers, string CashierText, string LogText);

    /// <summary>Допуск сравнения строк — полкопейки.</summary>
    private const decimal Tolerance = 0.005m;

    /// <summary>Сумма строки кассы так, как её считает сервер: (цена × количество) — для весовой вниз до шага весов, иначе половина вверх — минус скидка строки.
    /// <paramref name="gross"/> — то же без вычета скидки.</summary>
    public static decimal ExpectedLine(JsonElement it, out decimal gross)
    {
        var qty = CartDisplayHelper.LineQuantity(it);
        var price = CartDisplayHelper.UnitPrice(it);
        var exact = WeighedAmount.Gross(it, qty, price);
        var discount = QuantityRules.RoundMoney(QuantityRules.ToMoneyDecimal(CartDisplayHelper.EffectiveLineDiscount(it)));
        var weighed = CartDisplayHelper.LineIsWeightProduct(it) && WeighedAmount.Of(it) is null && exact > 0m;
        gross = weighed && QuantityRules.WeightLineFloorEnabled()
            ? QuantityRules.WeighedLineDiscountCap(exact)
            : QuantityRules.RoundMoney(exact);
        return gross - discount;
    }

    /// <summary>Сумма строки в ответе сервера (line_total и близкие поля); null — сервер строку не посчитал.</summary>
    private static decimal? ServerLine(JsonElement it)
    {
        foreach (var key in new[] { "line_total", "line_total_amount", "line_amount", "total_price", "line_sum" })
            if (it.TryGetProperty(key, out var v) && JsonNumericReader.TryToDouble(v, out var d) && double.IsFinite(d))
                return QuantityRules.ToMoneyDecimal(d);
        return null;
    }

    private static decimal? ServerNumber(JsonElement root, params string[] keys)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var key in keys)
            if (root.TryGetProperty(key, out var v) && JsonNumericReader.TryToDouble(v, out var d) && double.IsFinite(d))
                return QuantityRules.ToMoneyDecimal(d);
        return null;
    }

    private static string Inv(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Сравнить чек кассы (до переноса на сервер) с корзиной сервера. Любой из JSON может быть пустым — тогда объяснение строится по тому, что есть.</summary>
    public static Explanation Explain(JsonElement kassaCart, JsonElement serverCart, decimal kassaTotal, decimal serverTotal)
    {
        var kassaItems = CartDisplayHelper.EnumerateItems(kassaCart).ToList();
        var serverItems = CartDisplayHelper.EnumerateItems(serverCart).ToList();
        var log = new StringBuilder();
        log.Append($"касса (окно оплаты) {Inv(kassaTotal)}, сервер {Inv(serverTotal)}, разница {Inv(serverTotal - kassaTotal)}; строк: касса {kassaItems.Count}, сервер {serverItems.Count}.");

        var diffs = new List<LineDiff>();
        var serverHasLines = serverItems.Count > 0 && serverItems.Any(i => ServerLine(i) is not null);
        var countDiffers = kassaItems.Count != serverItems.Count;
        for (var i = 0; i < kassaItems.Count; i++)
        {
            var net = ExpectedLine(kassaItems[i], out var gross);
            var name = CartDisplayHelper.ItemName(kassaItems[i]);
            var qty = CartDisplayHelper.LineQuantity(kassaItems[i]);
            var price = CartDisplayHelper.UnitPrice(kassaItems[i]);
            log.Append($"\n  #{i + 1} «{name}»: {qty.ToString("0.###", CultureInfo.InvariantCulture)} × {price.ToString("0.00##", CultureInfo.InvariantCulture)}"
                       + $" → строка по правилу сервера {Inv(gross)}, скидка строки {Inv(gross - net)}, к оплате {Inv(net)}"
                       + (CartDisplayHelper.LineIsWeightProduct(kassaItems[i]) ? " (весовая)" : ""));
            if (countDiffers || i >= serverItems.Count)
                continue;
            if (ServerLine(serverItems[i]) is not { } server)
                continue;
            log.Append($"; сервер: {Inv(server)}");
            // line_total сервера бывает до скидки строки и после неё — совпадение с любым из двух значений разницей не считается.
            if (Math.Abs(server - net) <= Tolerance || Math.Abs(server - gross) <= Tolerance)
                continue;
            diffs.Add(new LineDiff(i + 1, name, net, server));
            log.Append(" ← РАЗНИЦА");
        }

        var totals = CartTotalsCalculator.Calculate(kassaCart);
        var serverSubtotal = ServerNumber(serverCart, "subtotal", "items_total", "lines_total");
        var serverDiscount = ServerNumber(serverCart, "discount_total", "total_discount");
        log.Append($"\n  касса: подытог {Inv(totals.SubtotalExact)}, скидки строк {Inv(totals.LineDiscountsExact)}, скидка чека {Inv((decimal)totals.OrderDiscount)}, итог {Inv((decimal)totals.TotalDue)}");
        log.Append($"\n  сервер: подытог {(serverSubtotal is { } ss ? Inv(ss) : "—")}, скидки {(serverDiscount is { } sd ? Inv(sd) : "—")}, итог {Inv(serverTotal)}");

        var text = BuildCashierText(diffs, serverHasLines, countDiffers, kassaItems.Count, serverItems.Count, totals, serverSubtotal, serverDiscount);
        return new Explanation(diffs, serverHasLines, countDiffers, text, log.ToString());
    }

    /// <summary>Вариант для вызова из оплаты: JSON приходит текстом (снимок чека кассы), ошибки разбора не пробрасываются — тогда без разбора по строкам.</summary>
    public static Explanation Explain(string? kassaCartJson, JsonElement serverCart, decimal kassaTotal, decimal serverTotal)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(kassaCartJson))
            {
                using var doc = JsonDocument.Parse(kassaCartJson);
                return Explain(doc.RootElement, serverCart, kassaTotal, serverTotal);
            }
        }
        catch (JsonException)
        {
            // снимок кассы не прочитался — объясняем без строк кассы
        }
        return Explain(default(JsonElement), serverCart, kassaTotal, serverTotal);
    }

    private static string BuildCashierText(IReadOnlyList<LineDiff> diffs, bool serverHasLines, bool countDiffers, int kassaCount, int serverCount,
        CartTotalsCalculator.CartTotals totals, decimal? serverSubtotal, decimal? serverDiscount)
    {
        if (diffs.Count > 0)
        {
            string Part(LineDiff d) => Tr.T(
                $"«{d.Name}» — касса {Inv(d.Kassa)}, сервер {Inv(d.Server)} ({Signed(d.Difference)})",
                $"«{d.Name}» — касса {Inv(d.Kassa)}, сервер {Inv(d.Server)} ({Signed(d.Difference)})",
                $"“{d.Name}” — till {Inv(d.Kassa)}, server {Inv(d.Server)} ({Signed(d.Difference)})",
                $"«{d.Name}» — kasa {Inv(d.Kassa)}, sunucu {Inv(d.Server)} ({Signed(d.Difference)})",
                $"«{d.Name}» — kassa {Inv(d.Kassa)}, server {Inv(d.Server)} ({Signed(d.Difference)})");
            var shown = string.Join("; ", diffs.Take(3).Select(Part));
            var more = diffs.Count > 3 ? Tr.T($" и ещё строк: {diffs.Count - 3}", $" жана дагы саптар: {diffs.Count - 3}", $" and {diffs.Count - 3} more lines", $" ve {diffs.Count - 3} satır daha", $" va yana qatorlar: {diffs.Count - 3}") : "";
            return Tr.T("Расходятся строки: ", "Саптар дал келбейт: ", "Lines differ: ", "Satırlar farklı: ", "Qatorlar farq qiladi: ") + shown + more + ".";
        }

        var kassaPart = Tr.T(
            $"Касса считала: подытог {Inv(totals.SubtotalExact)}, скидки строк {Inv(totals.LineDiscountsExact)}, скидка чека {Inv((decimal)totals.OrderDiscount)}.",
            $"Касса эсептеди: аралык жыйынтык {Inv(totals.SubtotalExact)}, саптардын арзандатуулары {Inv(totals.LineDiscountsExact)}, чектин арзандатуусу {Inv((decimal)totals.OrderDiscount)}.",
            $"The till calculated: subtotal {Inv(totals.SubtotalExact)}, line discounts {Inv(totals.LineDiscountsExact)}, receipt discount {Inv((decimal)totals.OrderDiscount)}.",
            $"Kasa hesapladı: ara toplam {Inv(totals.SubtotalExact)}, satır indirimleri {Inv(totals.LineDiscountsExact)}, fiş indirimi {Inv((decimal)totals.OrderDiscount)}.",
            $"Kassa hisobladi: oraliq jami {Inv(totals.SubtotalExact)}, qator chegirmalari {Inv(totals.LineDiscountsExact)}, chek chegirmasi {Inv((decimal)totals.OrderDiscount)}.");
        var serverPart = serverSubtotal is null && serverDiscount is null
            ? ""
            : " " + Tr.T(
                $"Сервер: подытог {(serverSubtotal is { } a ? Inv(a) : "—")}, скидки {(serverDiscount is { } b ? Inv(b) : "—")}.",
                $"Сервер: аралык жыйынтык {(serverSubtotal is { } a2 ? Inv(a2) : "—")}, арзандатуулар {(serverDiscount is { } b2 ? Inv(b2) : "—")}.",
                $"Server: subtotal {(serverSubtotal is { } a3 ? Inv(a3) : "—")}, discounts {(serverDiscount is { } b3 ? Inv(b3) : "—")}.",
                $"Sunucu: ara toplam {(serverSubtotal is { } a4 ? Inv(a4) : "—")}, indirimler {(serverDiscount is { } b4 ? Inv(b4) : "—")}.",
                $"Server: oraliq jami {(serverSubtotal is { } a5 ? Inv(a5) : "—")}, chegirmalar {(serverDiscount is { } b5 ? Inv(b5) : "—")}.");
        var head = !serverHasLines
            ? Tr.T("Сервер сумм по строкам не прислал.", "Сервер саптар боюнча суммаларды жиберген жок.", "The server did not send line amounts.", "Sunucu satır tutarlarını göndermedi.", "Server qator summalarini yubormadi.")
            : countDiffers
                ? Tr.T($"Число строк другое: касса {kassaCount}, сервер {serverCount} (сервер мог объединить одинаковые).",
                    $"Саптардын саны башка: касса {kassaCount}, сервер {serverCount} (сервер бирдей саптарды бириктирип койгон болушу мүмкүн).",
                    $"The number of lines differs: till {kassaCount}, server {serverCount} (the server may have merged identical lines).",
                    $"Satır sayısı farklı: kasa {kassaCount}, sunucu {serverCount} (sunucu aynı satırları birleştirmiş olabilir).",
                    $"Qatorlar soni boshqa: kassa {kassaCount}, server {serverCount} (server bir xil qatorlarni birlashtirgan bo'lishi mumkin).")
                : Tr.T("Суммы строк совпали — разница в скидках или акциях.", "Саптардын суммалары дал келди — айырма арзандатууларда же акцияларда.", "Line amounts match — the difference is in discounts or promotions.", "Satır tutarları aynı — fark indirimlerde veya kampanyalarda.", "Qator summalari mos — farq chegirma yoki aksiyalarda.");
        return head + " " + kassaPart + serverPart;
    }

    private static string Signed(decimal v) => (v < 0 ? "−" : "+") + Math.Abs(v).ToString("0.00", CultureInfo.InvariantCulture);
}
