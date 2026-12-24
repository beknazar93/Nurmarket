using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-21 (ответ Умара 21.12, признак pos_lines_index): сопоставление строк ответа сервера (pos/quote/ lines[], pos/checkout/ items[], 409 total_mismatch lines[]) со строками
/// ЗАПРОСА — не по порядку (порядок ответа может отличаться). Сначала по номеру строки запроса: indexes (все строки, слитые сервером в одну) или index (первая). Номер принимается,
/// только если строка запроса подходит: тот же товар (сверяются, когда оба id — UUID), тот же вариант и та же упаковка штук (sale_package), если сервер прислал эти поля.
/// Иначе — по товару + вариант + упаковка, из подходящих — с той же ценой, затем с тем же количеством. Одна строка запроса — не больше чем одной строке ответа.
/// В одном чеке бывают пачка и штуки того же товара — по одному товару их не различить, поэтому упаковка входит в ключ.
/// Ответ на повтор ключа (replayed: true) относится к телу ПЕРВОГО запроса — номерам не верим (trustIndex = false). Ответ 409 total_mismatch — тоже (номера тела pos/checkout/,
/// где «Расход» выброшен, а одинаковые строки склеены).
/// </summary>
public static class ServerLineMatcher
{
    /// <summary>Строка запроса: товар (null — «Доп. услуга»), вариант, упаковка штук (sale_package), цена за единицу, количество, название.</summary>
    public sealed record RequestLine(string? Product, string? Variant, string? SalePackage, decimal Price, decimal Qty, string? Name);

    /// <summary>Строка ответа <see cref="Server"/> (номер <see cref="ServerPosition"/> в массиве ответа) и строки запроса, которые ей соответствуют (по возрастанию).</summary>
    public sealed record Match(int ServerPosition, JsonElement Server, IReadOnlyList<int> Lines);

    private const decimal PriceTolerance = 0.005m;
    private const decimal QtyTolerance = 0.0005m;

    /// <summary>Строка чека кассы (запрос pos/quote/ идёт без склейки — номер строки запроса = номер строки чека).</summary>
    public static RequestLine FromCartLine(JsonElement it) => new(
        CartDisplayHelper.IsCustomLine(it) ? null : Norm(CartDisplayHelper.TryProductId(it)),
        Norm(CartDisplayHelper.ServerVariantId(it)),
        Norm(CartDisplayHelper.SalePackageId(it)),
        ToDec(CartDisplayHelper.UnitPrice(it)),
        ToDec(CartDisplayHelper.LineQuantity(it)),
        CartDisplayHelper.ItemName(it));

    /// <summary>Строка тела pos/checkout/ (<see cref="QuickCheckoutBody.TryBuild"/>, одинаковые строки чека там уже склеены).</summary>
    public static RequestLine FromBodyLine(JsonObject line) => new(
        line["custom"] is JsonValue c && c.TryGetValue<bool>(out var custom) && custom ? null : NodeText(line["product"]),
        NodeText(line["variant"]),
        NodeText(line[QuickCheckoutBody.SalePackageField]),
        NodeNumber(line["price"]),
        NodeNumber(line["qty"]),
        NodeText(line["name"]));

    /// <summary>Ответ pos/checkout/ — повтор прежней продажи по ключу (replayed: true): его index/indexes относятся к телу первого запроса.</summary>
    public static bool IsReplayed(JsonElement response) =>
        response.ValueKind == JsonValueKind.Object && response.TryGetProperty("replayed", out var r) && r.ValueKind == JsonValueKind.True;

    /// <param name="variantMissing">2026-12-22 (ответ Умара #0010a): номера строк запроса из предупреждений <c>variant_missing</c> ответа pos/checkout/ (офлайн-чек, вариант на сервере
    /// не найден — списано с товара, в строке variant = null). Такие строки сверяются без требования варианта. null — предупреждений не знаем: вариант null в ответе принимается мягко.</param>
    /// <param name="indexFallback">2026-12-22 (проверка Fable В-1): ответ 409 total_mismatch, номерам не верим (<paramref name="trustIndex"/> = false), но строку без поля товара
    /// по ключу не узнать — тогда, если в запросе нет «Расхода» (строки с минусом) и одинаковых строк (номера тела = номера чека), берём номер, как было до 1.18.15.</param>
    public static List<Match> Map(IReadOnlyList<RequestLine> request, JsonElement serverLines, bool trustIndex, IReadOnlyCollection<int>? variantMissing = null, bool indexFallback = false) =>
        serverLines.ValueKind == JsonValueKind.Array ? Map(request, serverLines.EnumerateArray().ToList(), trustIndex, variantMissing, indexFallback) : new List<Match>();

    public static List<Match> Map(IReadOnlyList<RequestLine> request, IReadOnlyList<JsonElement> server, bool trustIndex, IReadOnlyCollection<int>? variantMissing = null, bool indexFallback = false)
    {
        var result = new List<Match>();
        if (request.Count == 0 || server.Count == 0)
            return result;
        var used = new bool[request.Count];
        var pending = new List<int>();
        for (var s = 0; s < server.Count; s++)
        {
            var sl = server[s];
            if (sl.ValueKind != JsonValueKind.Object)
                continue;
            if (trustIndex && TryByIndex(s, sl, request, used, server.Count, result))
                continue;
            pending.Add(s);
        }

        // 2026-12-22 (ответ Умара #0010a): строки с variant = null (сервер списал с товара) — после строк с явным вариантом, чтобы не забрали строку чужого варианта.
        foreach (var s in pending.OrderBy(s => VariantNull(server[s]) ? 1 : 0).ToList())
        {
            var sl = server[s];
            var candidates = Enumerable.Range(0, request.Count).Where(i => !used[i] && Fits(sl, request[i], byIndex: false, VariantMissingOk(variantMissing, i))).ToList();
            if (candidates.Count == 0)
                continue; // строку не узнали — никому её не отдаём
            pending.Remove(s);
            var price = Number(sl, "price", "unit_price");
            var qty = Number(sl, "qty", "quantity");
            var name = Field(sl, "name").Value;
            var (variantKnown, variant) = Field(sl, "variant");
            var anchor = candidates
                .OrderByDescending(i => variantKnown && Same(request[i].Variant, variant)) // 2026-12-22: точное совпадение варианта (если сервер его прислал) — первым
                .ThenByDescending(i => price is { } p && Math.Abs(request[i].Price - p) <= PriceTolerance)
                .ThenByDescending(i => qty is { } q && Math.Abs(request[i].Qty - q) <= QtyTolerance)
                .ThenByDescending(i => name is not null && string.Equals(request[i].Name, name, StringComparison.OrdinalIgnoreCase))
                .First();
            var lines = new List<int> { anchor };
            Extend(lines, sl, request, used, server.Count);
            result.Add(Take(s, sl, lines, used));
        }

        // 2026-12-22 (проверка Fable В-1): 409 без поля товара в строках — по ключу не сопоставилось; номер тела = номер чека, только если «Расход» не выброшен и склеивать нечего.
        if (!trustIndex && indexFallback && pending.Count > 0 && IndexSafe(request))
            foreach (var s in pending)
                TryByIndex(s, server[s], request, used, server.Count, result);

        result.Sort((a, b) => a.ServerPosition.CompareTo(b.ServerPosition));
        return result;
    }

    private static bool TryByIndex(int s, JsonElement sl, IReadOnlyList<RequestLine> request, bool[] used, int serverCount, List<Match> result)
    {
        if (Indexes(sl, out var many) is not { Count: > 0 } idx
            || !idx.All(i => i >= 0 && i < request.Count && !used[i] && Fits(sl, request[i], byIndex: true, variantMissingOk: true)))
            return false;
        var lines = new List<int>(idx);
        if (!many)
            Extend(lines, sl, request, used, serverCount); // старый ответ без indexes: сервер склеил одинаковые строки, index — первая из них
        result.Add(Take(s, sl, lines, used));
        return true;
    }

    /// <summary>2026-12-22 (В-1): номер тела pos/checkout/ совпадает с номером строки чека — нет «Расхода» (строка без товара с минусом) и нет одинаковых строк (их сервер склеивает).</summary>
    private static bool IndexSafe(IReadOnlyList<RequestLine> request)
    {
        if (request.Any(r => r.Product is null && r.Price < 0))
            return false;
        for (var a = 0; a < request.Count; a++)
            for (var b = a + 1; b < request.Count; b++)
                if (SameKey(request[a], request[b]))
                    return false;
        return true;
    }

    /// <summary>2026-12-22: в строке ответа поле variant есть и равно null.</summary>
    private static bool VariantNull(JsonElement sl) => sl.ValueKind == JsonValueKind.Object && Field(sl, "variant") is (true, null);

    private static bool VariantMissingOk(IReadOnlyCollection<int>? variantMissing, int i) => variantMissing is null || variantMissing.Contains(i);

    private static Match Take(int position, JsonElement sl, List<int> lines, bool[] used)
    {
        lines.Sort();
        foreach (var i in lines)
            used[i] = true;
        return new Match(position, sl, lines);
    }

    /// <summary>Сервер склеил одинаковые строки запроса (товар + вариант + упаковка + цена): добираем такие же свободные строки, пока не наберётся количество строки ответа.
    /// Количества в ответе нет — добираем, только если строк в ответе меньше, чем в запросе (как раньше).</summary>
    private static void Extend(List<int> lines, JsonElement sl, IReadOnlyList<RequestLine> request, bool[] used, int serverCount)
    {
        var first = request[lines[0]];
        if (first.Product is null)
            return;
        var qty = Number(sl, "qty", "quantity");
        if (qty is null && serverCount >= request.Count)
            return;
        var sum = lines.Sum(i => request[i].Qty);
        for (var j = 0; j < request.Count; j++)
        {
            if (qty is { } q && sum + QtyTolerance >= q)
                break;
            if (used[j] || lines.Contains(j) || !SameKey(request[j], first))
                continue;
            lines.Add(j);
            sum += request[j].Qty;
        }
    }

    private static bool Fits(JsonElement sl, RequestLine r, bool byIndex, bool variantMissingOk)
    {
        var (productKnown, product) = Field(sl, "product", "product_id");
        // «Доп. услуга». 2026-12-21 (проверка Fable И-2): по номеру — строка без товара (как раньше); по ключу — только если сервер явно сказал «без товара»
        // (custom: true или поле товара есть и равно null): иначе неопознанная строка без поля товара отдала бы свою скидку «Доп. услуге».
        if (r.Product is null)
            return product is null && (byIndex || productKnown || (sl.TryGetProperty("custom", out var c) && c.ValueKind == JsonValueKind.True));
        if (product is null)
            return byIndex && !productKnown; // поля товара нет — по номеру верим (старый ответ), по ключу не узнать
        if (!Same(product, r.Product) && (!byIndex || (Guid.TryParse(product, out _) && Guid.TryParse(r.Product, out _))))
            return false;
        var (variantKnown, variant) = Field(sl, "variant");
        // 2026-12-22 (проверка Fable В-2, ответ Умара #0010a): variant ответа — строка-UUID или null. null при варианте в строке запроса — сервер списал с товара
        // (variant_missing, офлайн-чек): по номеру не отвергаем, по ключу — если строка в предупреждениях variant_missing (или предупреждений не знаем).
        // Не UUID (неожиданный формат, например название «XL») по номеру тоже не отвергаем — сверяем только UUID с UUID.
        if (variantKnown && !Same(variant, r.Variant)
            && !(variant is null && (byIndex || variantMissingOk))
            && !(byIndex && variant is not null && r.Variant is not null && !(Guid.TryParse(variant, out _) && Guid.TryParse(r.Variant, out _))))
            return false;
        var (packKnown, pack) = Field(sl, QuickCheckoutBody.SalePackageField);
        return !packKnown || Same(pack, r.SalePackage);
    }

    private static List<int>? Indexes(JsonElement sl, out bool many)
    {
        many = false;
        if (sl.TryGetProperty("indexes", out var arr) && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0)
        {
            var list = new List<int>();
            foreach (var e in arr.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Number || !e.TryGetInt32(out var i))
                    return null;
                if (!list.Contains(i))
                    list.Add(i);
            }
            many = true;
            return list;
        }
        return sl.TryGetProperty("index", out var ie) && ie.ValueKind == JsonValueKind.Number && ie.TryGetInt32(out var one) ? new List<int> { one } : null;
    }

    /// <summary>Поле строки ответа: строка, число или объект с id. Known — поле есть (даже null).</summary>
    private static (bool Known, string? Value) Field(JsonElement o, params string[] names)
    {
        var known = false;
        foreach (var name in names)
        {
            if (!o.TryGetProperty(name, out var v))
                continue;
            known = true;
            var value = v.ValueKind switch
            {
                JsonValueKind.String => Norm(v.GetString()),
                JsonValueKind.Number => v.GetRawText(),
                JsonValueKind.Object => v.TryGetProperty("id", out var id) && id.ValueKind is JsonValueKind.String or JsonValueKind.Number ? Norm(id.ToString()) : null,
                _ => null,
            };
            if (value is not null)
                return (true, value);
        }
        return (known, null);
    }

    private static decimal? Number(JsonElement o, params string[] names)
    {
        foreach (var name in names)
        {
            if (!o.TryGetProperty(name, out var v))
                continue;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d))
                return d;
            if (v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var s))
                return s;
        }
        return null;
    }

    private static bool SameKey(RequestLine a, RequestLine b) =>
        a.Product is not null && Same(a.Product, b.Product) && Same(a.Variant, b.Variant) && Same(a.SalePackage, b.SalePackage)
        && Math.Abs(a.Price - b.Price) <= PriceTolerance;

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string? Norm(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static decimal ToDec(double v) => double.IsFinite(v) && Math.Abs(v) < 1e15 ? (decimal)Math.Round(v, 6) : 0m;

    private static string? NodeText(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? Norm(s) : null;

    private static decimal NodeNumber(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d
        : n is JsonValue w && w.TryGetValue<double>(out var x) ? ToDec(x)
        : 0m;
}
