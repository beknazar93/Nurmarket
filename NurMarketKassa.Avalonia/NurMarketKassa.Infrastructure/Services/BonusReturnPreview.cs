using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-11-29 (ответ Умара 29.11, уже в бою): баллы при возврате сервер считает сам — списанные при покупке возвращаются клиенту (движение ret_redeem, bonus_redeemed × f),
/// начисленные за чек снимаются (ret_earn, earn × f, не больше текущего баланса); f = вернули денег / итог чека до этого возврата, последний возврат забирает остаток.
/// Для показа кассиру сервер кладёт в GET pos/sales/{id}/ необязательное поле <c>bonus_return_preview</c>:
/// <c>bonus_return_left</c> / <c>bonus_revert_left</c> — сколько вернётся / снимется, если вернуть весь остаток чека, и
/// <c>bonus_return_per_som</c> / <c>bonus_revert_per_som</c> — на 1 сом возврата (касса умножает сумму возврата на per_som).
/// Касса баллы при возврате САМА не двигает (иначе двойное движение) — здесь только показ подсказки «≈». Нет поля (старый сервер, чек без клиента) — подсказки нет.</summary>
public sealed record BonusReturnPreview(decimal? ReturnLeft, decimal? RevertLeft, decimal ReturnPerSom, decimal RevertPerSom)
{
    public const string FieldName = "bonus_return_preview";

    /// <summary>null — поля нет или оно не объект (подсказки нет). Пропавшие числа внутри — 0 (эта часть подсказки не показывается).</summary>
    public static BonusReturnPreview? TryParse(JsonElement sale)
    {
        if (sale.ValueKind != JsonValueKind.Object || !sale.TryGetProperty(FieldName, out var p) || p.ValueKind != JsonValueKind.Object)
            return null;
        var returnLeft = Num(p, "bonus_return_left");
        var revertLeft = Num(p, "bonus_revert_left");
        var returnPer = Num(p, "bonus_return_per_som");
        var revertPer = Num(p, "bonus_revert_per_som");
        if (returnLeft is null && revertLeft is null && returnPer is null && revertPer is null)
            return null;
        return new BonusReturnPreview(returnLeft, revertLeft, Math.Max(0m, returnPer ?? 0m), Math.Max(0m, revertPer ?? 0m));
    }

    /// <summary>Сколько баллов вернётся клиенту (Give) и сколько начисленных снимется (Take) при возврате на сумму <paramref name="amount"/> (сомы): сумма × per_som,
    /// не больше «left» (весь остаток чека), округление до сотых.</summary>
    public (decimal Give, decimal Take) ForAmount(decimal amount)
    {
        if (amount <= 0m)
            return (0m, 0m);
        return (Part(amount, ReturnPerSom, ReturnLeft), Part(amount, RevertPerSom, RevertLeft));
    }

    private static decimal Part(decimal amount, decimal perSom, decimal? left)
    {
        var value = Math.Round(amount * perSom, 2, MidpointRounding.AwayFromZero);
        if (left is { } cap)
            value = Math.Min(value, Math.Max(0m, cap));
        return value;
    }

    /// <summary>Подсказка на 5 языках: «Вернётся клиенту: ≈ N баллов; снимется начисленных: ≈ M». Показывается только та часть, что больше нуля; обе нули — null (подсказки нет).</summary>
    public static string? HintText((decimal Give, decimal Take) points)
    {
        var parts = new List<string>();
        if (points.Give >= 0.005m)
        {
            var n = MoneyText.Weight(points.Give, "0.##");
            parts.Add(Tr.T($"Вернётся клиенту: ≈ {n} баллов", $"Кардарга кайтарылат: ≈ {n} бонус", $"Returned to the client: ≈ {n} points",
                $"Müşteriye iade edilecek: ≈ {n} puan", $"Mijozga qaytariladi: ≈ {n} ball"));
        }
        if (points.Take >= 0.005m)
        {
            var m = MoneyText.Weight(points.Take, "0.##");
            parts.Add(Tr.T($"снимется начисленных: ≈ {m}", $"эсептелгени алынат: ≈ {m}", $"earned points removed: ≈ {m}",
                $"kazanılan puan düşülecek: ≈ {m}", $"hisoblangan ballar olinadi: ≈ {m}"));
        }
        if (parts.Count == 0)
            return null;
        var text = string.Join("; ", parts);
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    private static decimal? Num(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v))
            return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetDecimal(out var d) => d,
            JsonValueKind.String when decimal.TryParse(v.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) => d,
            _ => null,
        };
    }
}
