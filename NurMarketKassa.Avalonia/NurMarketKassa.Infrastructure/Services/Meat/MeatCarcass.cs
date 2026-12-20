using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>Зона схемы туши (ТЗ «Мясной отдел», М5): мякоть, мясо на кости, кости-жир-потери.</summary>
public enum MeatZone
{
    Pulp,
    OnBone,
    BonesFatLoss,
}

/// <param name="Kg">Вес части в кг (с сервера).</param>
public sealed record MeatCarcassPart(string Name, decimal Kg, MeatZone Zone);

/// <summary>2026-12-20 (ТЗ «Мясной отдел», М4/М5): цифры одной туши так, как их прислал сервер (GET api/main/carcasses/): закупка, продано, остаток, потери при разделке, прибыль и части.
/// Касса их не пересчитывает. Любое число может быть null — сервер его не прислал (или у пользователя нет права видеть закупку).
/// <c>ExpensesTotal</c> (2026-12-20) — расходы туши (разделка, доставка, expenses_total); null — сервер не прислал, затраты тогда = одна закупка.</summary>
public sealed record MeatCarcassFigures(
    string Id,
    string Number,
    string Label,
    DateTime? Date,
    bool IsOpen,
    decimal? WeightKg,
    decimal? PurchaseSum,
    decimal? SoldKg,
    decimal? SoldRevenue,
    decimal? SoldCost,
    decimal? LeftKg,
    decimal? LossKg,
    decimal? LossCost,
    decimal? LossPercent,
    decimal? Profit,
    IReadOnlyList<MeatCarcassPart> Parts,
    decimal? ExpensesTotal = null)
{
    public string Title => Label.Length > 0 && Label != Number ? $"{Number} · {Label}" : Number;
}

/// <summary>2026-12-20: разбор ответа GET api/main/carcasses/ для отчёта. Точная форма вложенных полей у сервера не подтверждена (в плане: <c>number, label, status, purchase, sold{kg,revenue,cost}, left,
/// loss{kg,cost,percent}, expenses_total, profit, parts[]</c>), поэтому разбор терпим: число или объект, несколько вероятных имён, лишнее пропускается.</summary>
public static class MeatCarcassParser
{
    public static IReadOnlyList<MeatCarcassFigures> Parse(JsonElement root)
    {
        var array = root;
        if (root.ValueKind == JsonValueKind.Object)
        {
            array = default;
            foreach (var name in new[] { "results", "data", "items", "carcasses" })
                if (root.TryGetProperty(name, out var inner) && inner.ValueKind == JsonValueKind.Array)
                {
                    array = inner;
                    break;
                }
        }
        if (array.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<MeatCarcassFigures>();
        foreach (var el in array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
        {
            var id = Str(el, "id", "uuid", "carcass_id");
            if (id is null)
                continue;
            var number = Str(el, "number", "batch_number", "lot_number", "lot", "code", "doc_number", "name") ?? id;
            var label = Str(el, "label", "title", "name") ?? "";

            var purchaseNum = Num(el, "purchase_sum", "purchase_total");
            decimal? weight = Num(el, "weight", "weight_kg", "initial_weight", "start_weight", "total_weight");
            if (el.TryGetProperty("purchase", out var purchase))
            {
                if (purchase.ValueKind == JsonValueKind.Object)
                {
                    purchaseNum ??= Num(purchase, "total", "sum", "cost", "amount");
                    weight ??= Num(purchase, "kg", "weight", "weight_kg");
                }
                else
                    purchaseNum ??= Num(el, "purchase");
            }

            decimal? soldKg = null, soldRevenue = null, soldCost = null;
            if (el.TryGetProperty("sold", out var sold))
            {
                if (sold.ValueKind == JsonValueKind.Object)
                {
                    soldKg = Num(sold, "kg", "weight", "qty");
                    soldRevenue = Num(sold, "revenue", "sum", "amount");
                    soldCost = Num(sold, "cost", "purchase");
                }
                else
                    soldKg = Num(el, "sold");
            }

            decimal? leftKg = null;
            if (el.TryGetProperty("left", out var left))
                leftKg = left.ValueKind == JsonValueKind.Object ? Num(left, "kg", "weight", "qty") : Num(el, "left");
            leftKg ??= Num(el, "remaining_weight", "remaining", "weight_left", "rest_weight", "left_kg");

            decimal? lossKg = null, lossCost = null, lossPercent = null;
            if (el.TryGetProperty("loss", out var loss))
            {
                if (loss.ValueKind == JsonValueKind.Object)
                {
                    lossKg = Num(loss, "kg", "weight");
                    lossCost = Num(loss, "cost", "sum", "amount");
                    lossPercent = Num(loss, "percent", "pct");
                }
                else
                    lossKg = Num(el, "loss");
            }

            var profit = Num(el, "profit", "net_profit");
            // 2026-12-20: расходы туши (разделка, доставка) — expenses_total; запасной вариант — expenses числом или списком [{name, amount}]. Не прислал — null («без учёта расходов» в полосе).
            var expensesTotal = Num(el, "expenses_total", "expenses_sum", "expenses_amount");
            if (expensesTotal is null && el.TryGetProperty("expenses", out var expenses))
            {
                if (expenses.ValueKind == JsonValueKind.Array)
                    expensesTotal = expenses.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Sum(e => Num(e, "amount", "sum", "total") ?? 0m);
                else
                    expensesTotal = Num(el, "expenses");
            }
            var closed = Flag(el, "closed") || Flag(el, "is_closed") || (el.TryGetProperty("closed_at", out var closedAt) && closedAt.ValueKind == JsonValueKind.String)
                         || (Str(el, "status") is { } st && st.ToLowerInvariant() is "closed" or "done" or "finished" or "written_off" or "sold");
            var open = !closed && (leftKg is null || leftKg > 0m);

            list.Add(new MeatCarcassFigures(id, number, label, Date(el, "arrived_at", "received_at", "date", "created_at"), open, weight, purchaseNum,
                soldKg, soldRevenue, soldCost, leftKg, lossKg, lossCost, lossPercent, profit, Parts(el), expensesTotal));
        }
        return list;
    }

    private static List<MeatCarcassPart> Parts(JsonElement carcass)
    {
        var parts = new List<MeatCarcassPart>();
        if (!carcass.TryGetProperty("parts", out var array) || array.ValueKind != JsonValueKind.Array)
            return parts;
        foreach (var p in array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
        {
            var kg = Num(p, "qty", "kg", "weight", "weight_kg", "quantity", "sold_kg");
            if (kg is not > 0m)
                continue;
            string? name = Str(p, "name", "title", "product_name");
            if (name is null && p.TryGetProperty("product", out var product) && product.ValueKind == JsonValueKind.Object)
                name = Str(product, "name", "title");
            name ??= Str(p, "product", "product_id") ?? "?";
            var hint = Str(p, "zone", "kind", "type", "category");
            parts.Add(new MeatCarcassPart(name, kg.Value, MeatZones.Classify(name, hint)));
        }
        return parts;
    }

    private static string? Str(JsonElement o, params string[] names)
    {
        foreach (var n in names)
            if (o.TryGetProperty(n, out var v))
            {
                var text = v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null };
                if (!string.IsNullOrWhiteSpace(text))
                    return text.Trim();
            }
        return null;
    }

    private static decimal? Num(JsonElement o, params string[] names)
    {
        foreach (var n in names)
            if (o.TryGetProperty(n, out var v))
            {
                if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d))
                    return d;
                if (v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var s))
                    return s;
            }
        return null;
    }

    private static bool Flag(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static DateTime? Date(JsonElement o, params string[] names)
    {
        foreach (var n in names)
            if (Str(o, n) is { } text && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d))
                return d.ToLocalTime();
        return null;
    }
}

/// <summary>2026-12-20: к какой зоне схемы относится часть. Подсказка сервера (zone/kind/type) важнее, иначе — по названию («на кости», «рёбра», «жир», «обрезь» и т. п.); не опознано — мякоть.
/// Это отнесение для картинки, деньги от него не зависят; под схемой окно пишет, что зоны определены по названиям частей.</summary>
public static class MeatZones
{
    private static readonly string[] Boneless = ["без кост", "сөөксүз", "suyaksiz", "kemiksiz", "boneless"];
    private static readonly string[] BoneIn = ["на кост", "ребр", "рёбр", "голяш", "рульк", "грудин", "сөөктүү", "suyakli", "kemikli", "shank", "knuckle", "ribs", "bone-in", "bone_in", "on_bone", "onbone"];
    private static readonly string[] BonesFat = ["кост", "жир", "сало", "обрез", "отход", "потер", "шкур", "сөөк", "bone", "trim", "waste", "scrap", "loss", "suyak", "kemik"];
    // 2026-12-20: «жир»/«май»/«fat» — только слово целиком (с окончанием): «жир», «жира», «fatty»; внутри чужого слова не считается
    private static readonly string[] FatWords = ["жир", "май", "fat", "yog'", "yağ", "yog"];
    private static readonly string[] Pulp = ["мякот", "мяк", "pulp", "fillet"];
    // 2026-12-20: «мякоть без жира», «нежирная» — это мякоть, а не жир; проверяется раньше слова «жир».
    private static readonly string[] Lean = ["без жир", "нежирн", "не жир", "обезжир", "майсыз", "yog'siz", "yagsiz", "yağsız", "lean", "fat-free", "fat free", "fatfree", "no fat", "without fat"];

    public static MeatZone Classify(string? name, string? hint)
    {
        if (Match(hint) is { } byHint)
            return byHint;
        return Match(name) ?? MeatZone.Pulp;
    }

    private static bool StartsWord(string text, string prefix)
    {
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            var edge = i == text.Length || !(char.IsLetterOrDigit(text[i]) || text[i] == '\'' || text[i] == '’');
            if (!edge)
                continue;
            if (i > start && text.AsSpan(start, i - start).StartsWith(prefix, StringComparison.Ordinal))
                return true;
            start = i + 1;
        }
        return false;
    }

    private static MeatZone? Match(string? text)
    {
        var t = (text ?? "").Trim().ToLowerInvariant();
        if (t.Length == 0)
            return null;
        if (Boneless.Any(t.Contains))
            return MeatZone.Pulp;
        if (BoneIn.Any(t.Contains))
            return MeatZone.OnBone;
        if (Lean.Any(t.Contains))
            return MeatZone.Pulp;
        if (BonesFat.Any(t.Contains) || FatWords.Any(w => StartsWord(t, w)))
            return MeatZone.BonesFatLoss;
        if (Pulp.Any(t.Contains))
            return MeatZone.Pulp;
        return null;
    }
}

/// <summary>Зона схемы: вес и доля от веса туши (0…1).</summary>
public sealed record MeatSchemeZone(MeatZone Zone, decimal Kg, decimal Share);

/// <param name="HasParts">false — части ещё не внесены: схему не рисуем, показываем общий вес и «части ещё не внесены».</param>
/// <param name="LossDerived">«Кости, жир, потери» посчитаны как остаток от веса туши (сервер потери не прислал).</param>
public sealed record MeatScheme(decimal TotalKg, IReadOnlyList<MeatSchemeZone> Zones, bool HasParts, bool LossDerived);

/// <summary>2026-12-20 (ТЗ М5): доли зон схемы по весу частей, присланных сервером. «Кости, жир, потери» = части-кости/жир + потери сервера (<c>loss.kg</c>); сервер потери не прислал, но вес туши известен — остаток
/// (вес туши − части) и отметка <see cref="MeatScheme.LossDerived"/>. Сумма долей не больше 1 (перебор частей над весом туши нормируется по сумме зон). Нет частей с весом — <see cref="MeatScheme.HasParts"/> = false.</summary>
public static class MeatSchemeBuilder
{
    public static MeatScheme Build(MeatCarcassFigures carcass)
    {
        var pulp = carcass.Parts.Where(p => p.Zone == MeatZone.Pulp).Sum(p => p.Kg);
        var onBone = carcass.Parts.Where(p => p.Zone == MeatZone.OnBone).Sum(p => p.Kg);
        var bones = carcass.Parts.Where(p => p.Zone == MeatZone.BonesFatLoss).Sum(p => p.Kg);
        var partsKg = pulp + onBone + bones;
        var weight = carcass.WeightKg is > 0m ? carcass.WeightKg.Value : 0m;
        if (partsKg <= 0m)
            return new MeatScheme(weight, [], HasParts: false, LossDerived: false);

        var derived = false;
        decimal loss;
        if (carcass.LossKg is { } serverLoss && serverLoss >= 0m)
            loss = serverLoss;
        else if (weight > partsKg)
        {
            loss = weight - partsKg;
            derived = true;
        }
        else
            loss = 0m;

        var lossZone = bones + loss;
        var sum = pulp + onBone + lossZone;
        var total = weight > 0m ? weight : sum;
        var denom = Math.Max(total, sum);
        MeatSchemeZone Zone(MeatZone zone, decimal kg) => new(zone, kg, denom > 0m ? Math.Round(kg / denom, 6) : 0m);
        return new MeatScheme(total, [Zone(MeatZone.Pulp, pulp), Zone(MeatZone.OnBone, onBone), Zone(MeatZone.BonesFatLoss, lossZone)], HasParts: true, LossDerived: derived);
    }

    /// <summary>Доли по длине силуэта: у зоны с малой долей полоса не меньше <paramref name="minShare"/> (иначе 2 % превратились бы в невидимую щель), остальное делится по весу; сумма — 1.
    /// Настоящие проценты в подписях остаются точными, это только ширина куска на рисунке.</summary>
    public static IReadOnlyList<double> VisualFractions(IReadOnlyList<decimal> shares, double minShare = 0.08)
    {
        if (shares.Count == 0)
            return [];
        var raw = shares.Select(s => Math.Max((double)s, minShare)).ToList();
        var sum = raw.Sum();
        return raw.Select(r => r / sum).ToList();
    }

    public static string ZoneTitle(MeatZone zone) => zone switch
    {
        MeatZone.Pulp => Tr.T("Мякоть", "Сөөксүз эт", "Boneless meat", "Etli kısım", "Go'sht (suyaksiz)"),
        MeatZone.OnBone => Tr.T("На кости", "Сөөктүү эт", "On the bone", "Kemikli et", "Suyakli go'sht"),
        _ => Tr.T("Кости, жир, потери", "Сөөк, май, жоготуу", "Bones, fat, losses", "Kemik, yağ, kayıp", "Suyak, yog', yo'qotish"),
    };
}

/// <summary>2026-12-20 (ТЗ М4): список туш с цифрами сервера для отчёта. Модуль «Учёт мяса по тушам» выключен / сервер ответил 403 / ответа нет — null (блок «Туши» не показываем, ошибок нет).</summary>
public static class MeatCarcassSource
{
    /// <summary>Только для тестов: вместо запроса к серверу.</summary>
    internal static Func<CancellationToken, Task<JsonElement>>? LoadOverride { get; set; }

    public static async Task<IReadOnlyList<MeatCarcassFigures>?> LoadAsync(CancellationToken ct)
    {
        if (!ServerCarcasses.IsAvailable)
            return null;
        try
        {
            JsonElement response;
            if (LoadOverride is { } load)
                response = await load(ct).ConfigureAwait(false);
            else
            {
                var api = (ServerCarcasses.ApiProvider ?? CompanyModules.ApiProvider ?? ServerAddons.ApiProvider ?? ServerLoyalty.ApiProvider)?.Invoke();
                if (api is null || string.IsNullOrEmpty(api.AccessToken))
                    return null;
                response = await api.RequestAsync(HttpMethod.Get, ServerCarcasses.Path, null, null, ct, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            }
            return MeatCarcassParser.Parse(response);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or IOException or TaskCanceledException or JsonException)
        {
            PosLogger.Log($"«Мясной отдел»: туши с сервера не получены ({(ex is ApiException a ? "HTTP " + a.StatusCode : ex.GetType().Name)}) — блок «Туши» скрыт.", "WARNING");
            return null;
        }
    }
}
