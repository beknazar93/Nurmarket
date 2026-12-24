using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NurMarketKassa.Services;

/// <summary>2026-12-05 (строгий режим сервера, negative_price): строки с минусом («Расход», зачёт Trade-in — «Доп. услуга» с ценой ниже нуля) сервер от кассы больше не принимает
/// (pos/checkout/, custom-item, массовое добавление). Онлайн их сумма уходит скидкой на чек <c>order_discount_total</c> вместе с уже стоящей скидкой чека; на экране и в чеке кассира
/// строка остаётся как была. Инвариант: в одном запросе либо строка с минусом, либо скидка вместо неё — никогда обе. Чек, где минус не меньше суммы товаров, не отправляется.</summary>
public static class ExpenseLines
{
    /// <summary>Строка с минусом: «Доп. услуга» с отрицательной ценой.</summary>
    public static bool IsExpense(JsonElement item) => CartDisplayHelper.IsCustomLine(item) && CartDisplayHelper.UnitPrice(item) < 0;

    public static bool Has(JsonElement cart) => cart.ValueKind == JsonValueKind.Object && CartDisplayHelper.EnumerateItems(cart).Any(IsExpense);

    public static bool Has(string? cartJson) => Read(cartJson, Has);

    /// <summary>В чеке есть минус и итог из-за него не больше нуля — такой чек сервер не примет ни строкой, ни скидкой.</summary>
    public static bool IsUnpayable(JsonElement cart) => Has(cart) && CartTotalsCalculator.Calculate(cart).RawTotalMoney < 0.005m;

    /// <summary>Есть минус, и его можно передать скидкой на чек (итог чека больше нуля).</summary>
    public static bool IsConvertible(JsonElement cart) => Has(cart) && CartTotalsCalculator.Calculate(cart).RawTotalMoney >= 0.005m;

    /// <summary>Скидка на чек, заменяющая строки с минусом И уже стоящую скидку чека: (сумма товаров без минуса и без скидки чека) − (итог, который видит кассир).</summary>
    public static decimal CombinedOrderDiscount(JsonElement cart)
    {
        var items = new JsonArray();
        foreach (var it in CartDisplayHelper.EnumerateItems(cart))
            if (!IsExpense(it))
                items.Add(JsonNode.Parse(it.GetRawText()));
        using var positive = JsonDocument.Parse(new JsonObject { ["items"] = items }.ToJsonString());
        var gross = CartTotalsCalculator.Calculate(positive.RootElement).TotalDueMoney;
        var due = CartTotalsCalculator.Calculate(cart).TotalDueMoney;
        return Math.Max(0m, QuantityRules.RoundMoney(gross - due));
    }

    /// <summary>Итог серверной корзины разошёлся с итогом чека кассира больше чем на копейку (например, скидка легла дважды или не легла). false — сервер итога не прислал или он сходится.</summary>
    public static bool ServerTotalDiffers(JsonElement serverCart, double expected, out double serverTotal)
    {
        serverTotal = 0;
        if (serverCart.ValueKind != JsonValueKind.Object || !serverCart.TryGetProperty("total", out var t) || !JsonNumericReader.TryToDouble(t, out serverTotal))
            return false;
        return Math.Abs(serverTotal - expected) > 0.01 + 1e-6;
    }

    public static string UnpayableText() => Tr.T(
        "Чек не проведён: «Расход» или зачёт Trade-in не меньше суммы товаров (итог 0 или меньше). Добавьте товар или уменьшите сумму расхода или зачёта.",
        "Чек өткөрүлгөн жок: «Чыгаша» же Trade-in эсебинен чегерүү товарлардын суммасынан кем эмес (жыйынтык 0 же андан аз). Товар кошуңуз же чыгаша же чегерүү суммасын азайтыңыз.",
        "The receipt was not recorded: the “Expense” or Trade-in credit is not smaller than the goods (total 0 or less). Add a product or reduce the expense or credit.",
        "Fiş kaydedilmedi: «Gider» veya Trade-in mahsubu ürün tutarından küçük değil (toplam 0 veya daha az). Ürün ekleyin veya gider ya da mahsup tutarını azaltın.",
        "Chek o'tkazilmadi: «Xarajat» yoki Trade-in hisobi tovarlar summasidan kam emas (jami 0 yoki undan kam). Tovar qo'shing yoki xarajat yoki hisob summasini kamaytiring.");

    public static string ServerTotalDiffersText(double server, double expected)
    {
        var s = server.ToString("0.00", CultureInfo.InvariantCulture);
        var e = expected.ToString("0.00", CultureInfo.InvariantCulture);
        return Tr.T(
            $"Продажа НЕ проведена: сервер насчитал {s} сом, а по чеку с «Расходом» должно быть {e} сом. Чек остаётся в кассе — проверьте скидки и повторите.",
            $"Сатуу ӨТКӨРҮЛГӨН ЖОК: сервер {s} сом эсептеди, ал эми «Чыгашасы» бар чек боюнча {e} сом болушу керек. Чек кассада калат — арзандатууларды текшерип, кайталаңыз.",
            $"The sale was NOT recorded: the server calculated {s} som, but the receipt with an “Expense” line should be {e} som. The receipt stays in the till — check the discounts and retry.",
            $"Satış KAYDEDİLMEDİ: sunucu {s} som hesapladı, «Gider» satırlı fişe göre {e} som olmalı. Fiş kasada kalır — indirimleri kontrol edip tekrarlayın.",
            $"Sotuv O'TKAZILMADI: server {s} so'm hisobladi, «Xarajat» qatorli chek bo'yicha esa {e} so'm bo'lishi kerak. Chek kassada qoladi — chegirmalarni tekshirib, takrorlang.");
    }

    private static bool Read(string? cartJson, Func<JsonElement, bool> test)
    {
        if (string.IsNullOrWhiteSpace(cartJson))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(cartJson);
            return test(doc.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
